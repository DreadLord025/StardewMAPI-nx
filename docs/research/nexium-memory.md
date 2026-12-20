# NeXium guest memory limits and the emulator side of the `VK_ERROR_OUT_OF_DEVICE_MEMORY` at `pants.xnb`

Date: 2026-12-20. Scope: the emulator side of the vanilla Stardew boot OOM recorded in
`docs/research/vanilla-nro-bringup-v3.md` (lines 180-190): the source of NeXium's guest memory
limits, how nvmap/nvhost/NVK memory is accounted, runtime knobs, newer upstream code, and a
rebuilt, memory-patched binary tested with isolated data roots.

**Status: root cause identified and confirmed by rebuild.** The OOM is not a host GPU, fastmem or
nvmap limit. It is the guest's own **libnx/newlib heap half (768 MiB)**, one half of NeXium's
hard-coded 1.5 GiB NRO heap. The guest NVK driver (turbo-switch-vulkan / mesa-switch) `memalign()`s
every GPU allocation from the libnx/newlib heap, so nvmap/NVK memory has no separate budget: it must
fit inside that 768 MiB alongside all other `malloc` users (SDL, FAudio, Mesa/NAK, libnx). In the v3
log the newlib heap break climbs to `0x42ffb0000`, **320 KiB below the `0x430000000` heap top**,
after 51 nvmap handles (187.9 MiB, 0 frees) and 96 live AllocSpace mapping ranges (287.3 MiB VA);
the next ~10.3 MiB staging buffer fails in `memalign` and NVK maps that to
`VK_ERROR_OUT_OF_DEVICE_MEMORY` (`0xfffffffe`). There is **no env var, `app.json` field or CLI flag**
to change the heap. A two-file kernel patch (`nexium-kernel/src/boot.rs`,
`nexium-kernel/src/kernel/svc.rs`, heap `0x60000000` -> `0xCC000000`, NRO total memory
`0x80000000` -> `0xCD500000`, GetInfo 6/7 like applications) was built and verified: the same v3 NRO
now passes `pants.xnb`, compiles shaders and presents a frame under **Dynarmic** (the default CPU
backend) with zero fatal/error lines; the libnx heap is observed to reach `0x43b680000`
(950.5 MiB, i.e. stock 768 MiB can never suffice). Under **Rustarmic** the patch also clears the OOM
but the run then dies in `nak_rs` shader scheduling with unbounded stack recursion
(`SP=0x7fffff5a0`) - a Rustarmic-only divergence that does not occur with Dynarmic and is not a
memory limit. The user's binary (`B62FF63F...EA2D`) and `%APPDATA%\NeXium` were not modified.

---

## 1. Summary table (limit -> source -> configurable? -> evidence)

All NeXium line numbers are for the NeXium source at `main` HEAD `b3cb82e7` (code identical to
`d6eb909303` except three CI commits, see section 5). Guest-driver line numbers are the
`mesa-switch` checkout at `4a04094393` (provenance in section 3.2).

| Limit / reported value | Where it comes from | Configurable in stock NeXium? | Evidence |
|---|---|---|---|
| **NRO guest heap = 1536 MiB** (`0x60000000`) | `nexium-kernel/src/boot.rs:23` (`BootConfig::new`, `heap_size: 1536 * 1024 * 1024`); mapped at `boot.rs:268-275`; stored in `kernel.heap_size` (`boot.rs:327-337`, `kernel/mod.rs:385-386`); exported to the guest as the `OverrideHeap` env entry (`boot.rs:362-367` -> `nexium-loader/src/env.rs:91-95,141`) | **No.** Not in `AppSettings` (`nexium-gui/src/app_settings.rs`), not read from any env var in `boot.rs`/`kernel/mod.rs`, no CLI parser (`nexium-gui/src/main.rs:219` only takes `args().nth(1)`), all 5 `BootConfig::new` callers (`nexium-runner/src/boot.rs:974-977`, `debug_boot.rs:29-39`, `debug_continue.rs:27`, `nexium-core/examples/boot_nro.rs:14`, `svc_test.rs:9`) leave `heap_size` untouched and only set `cpu_backend`/argv | v3 run log line 51 `Mapping heap @ 0x400000000 (size 0x60000000)`; rebuilt baseline `baseline-v3.log`; guest prints `libnx heap ... (768 MB)` / `mono heap ... (768 MB)` |
| **Heap split used by our launcher**: libnx/newlib 768 MiB + Mono 768 MiB | Guest code, not NeXium: `native/shared/heap.c:26-29` takes `envGetHeapOverrideAddr()/Size()` when `envHasHeapOverride()`, then `heap.c:51-56` splits the size in half (`newlib_size = size / 2`, Mono gets the aligned rest) | Guest-side (`heap.c`), but the total is the NeXium constant above | Log lines `libnx heap: 0x400000000-0x430000000 (768 MB)` / `mono heap: 0x430000000-0x460000000 (768 MB)`; hardware (1574 MB / 1570 MB) in `docs/research/monogame-mgruntime-build.md:423-424` |
| `svcSetHeapSize` limit = `kernel.heap_size` (above it: `LimitReached`); 2 MiB alignment (`0x20_0000`); `< 8 GiB` (`MAIN_MEMORY_SIZE_MAX = 0x2_0000_0000`, else `InvalidSize`) | `nexium-kernel/src/kernel/svc.rs:3120-3173` (`3126-3127` constants, `3137-3140` invalid, `3141-3148` `size > kernel.heap_size` -> `LimitReached`, `3149-3160` `resize_committed`) | Follows the boot `heap_size` only | `svc.rs:3142-3145` warning text; unit tests `heap_size_tests` (`svc.rs:3176-3268`) pass with patch |
| `svcGetInfo(5)` heap size = `kernel.heap_size` | `svc.rs:15015` | follows boot `heap_size` | `svcGetInfo type=5 -> 0x60000000` (stock), `-> 0xcc000000` (patched) |
| **`svcGetInfo(6)` TotalMemorySize for an NRO = 2 GiB (`0x80000000`)** | `svc.rs:15016-15022`: `if kernel.is_application { reported_total_memory } else { 0x80_000_000 }`; `Kernel::new` default `total_memory: 0x8000_0000` (`kernel/mod.rs:399`) with `is_application: false` (`mod.rs:395`) | **No** (hard-coded for non-applications). Application containers get `0xCD50_0000` (3285 MiB) at `boot.rs:658` | `svcGetInfo type=6 -> 0x80000000` at v3 log lines 725, 758; guest NVK reads it via `os_get_total_physical_memory` |
| **`svcGetInfo(7)` UsedMemorySize for an NRO = 1 GiB (`0x40000000`)** | `svc.rs:15023-15029` hard-coded for non-applications (applications: `used_non_system_memory + system_resource_size`, `svc.rs:14965-14967`) | **No** | source only (the launcher uses `OverrideHeap`, never queries 7 on the stock path) |
| `svcGetInfo(21)/(22)` free/used memory | `svc.rs:15065-15067` = `reported_total_memory(kernel) - system_resource_size` / `used_non_system_memory` (so 21 = 2 GiB for stock NROs, 22 = code+stack+heap_committed) | follows `total_memory` | source |
| **Main thread stack = 16 MiB** (`0x1000000`); stack base `direct_base + 0x8_0000_0000` | `boot.rs:24` (`stack_size`), `boot.rs:221`, mapped `boot.rs:277-284`, initial `SP = stack_base + stack_size - 0x20` (`boot.rs:377`) | **No** | source; guest fault addresses during the Rustarmic stack experiment sit just below the region (`0x800000000..0x801000000`) |
| Code region >= 256 MiB | `boot.rs:22`, `boot.rs:230` (`max(image_size aligned, config.code_size)`) | No | log `NRO image size 0xaeee000, code region size 0x10000000` |
| Guest bases: code `direct_base + 0x1_0000_0000`, heap `+0x4_0000_0000`, stack `+0x8_0000_0000`, env `+0x10_0000_0000` | `boot.rs:219-222` | No | log `Mapping heap @ 0x400000000` (direct_base = 0 without NCE) |
| Fastmem arena = 1 TiB reserved VA (`ARENA_MAX_BITS = 40`), falls back to 64 GiB min (`ARENA_MIN_BITS = 36`); **not committed RAM** | `nexium-memory/src/fastmem.rs:4-5,20-22,801-848`; direct mode only with `NEXIUM_NCE` (`fastmem.rs:26-38`; `boot.rs:211-218,443-446`) - NCE is an aarch64-host backend, not available on Windows x86_64 | `NEXIUM_NO_FASTMEM_ARENA` disables the arena; `NEXIUM_NCE` only on aarch64 hosts | log `fastmem: reserved 1024GB arena at ... (bits=40, write-watch=true)`; `Map`/`resize_committed` commit pages (`address_space.rs:373-393,644-691`) |
| **GPU VA space** (`nvhost-as-gpu` AllocSpace): big pages `[0x4_0000_0000, 0x20_0000_0000)` = 112 GiB (64 KiB); small pages `[0x0400_0000, 0x4_0000_0000)` = ~15.9 GiB (4 KiB) | `nexium-nvdrv/src/gpu/mod.rs:2077` (`BIG_VA_BASE`), `2129-2136` (allocators), `2333-2350` (`alloc_va`); ioctl `nexium-nvdrv/src/lib.rs:4577-4691` | No env knob; no byte limit beyond VA range | v3: 97 AllocSpace calls, 1 x 4 GiB VA reservation + 96 small (287.3 MiB VA), never rejected |
| **nvmap size limit: none** | `nexium-nvdrv/src/lib.rs:4244-4421`: `nvmap:Create` (`4249-4288`) only rounds to 4 KiB and records `size`/`id`; `nvmap:Alloc` (`4304-4340`) only records the *guest-supplied* CPU address + align; `nvmap:Free` (`4341-4373`); no accounting or cap anywhere | No knob | 51 creates / 0 frees in v3; host side never involved at this layer |
| NVK `VkMemoryHeap.size` (guest-reported sysmem heap) = 50 % of TotalMemorySize (heuristic for 1-4 GiB) | Guest: `mesa-switch/src/nouveau/vulkan/nvk_physical_device.c:1674-1681` -> `os_get_gpu_heap_size(0, ...)` (`src/util/os_misc.h:162-188`); `nvk_physical_device.c:1720-1747` (sysmem heap declared DEVICE_LOCAL on Tegra), `1959-1965` (reported size); `os_get_total_physical_memory` -> `svcGetInfo(TotalMemorySize)` (`src/util/os_misc.c:427-428`) | Indirectly via `svcGetInfo(6)`: stock = 1024 MiB, patched = 1642 MiB | **Not enforced**: `nvk_device_memory.c:300-311` allocates, `375-376` only does `heap->used += size`; no `heap->used + size > heap->size` check exists |
| `VkPhysicalDeviceMemoryBudgetPropertiesEXT` budget = 90 % of available (times `heap_memory_percent`) | `nvk_physical_device.c:1975-2011`; `available` = `os_get_available_system_memory` = free bytes of the newlib heap (`nvk_physical_device.c:1561-1571`; `os_misc.c:489-519`) | No | source |
| **Effective NVK/nvmap memory ceiling = libnx/newlib heap** (768 MiB stock, 1632 MiB patched) minus all other newlib users | `nouveau_horizon_memory.c:595-647`: `identity->cpu_addr = memalign(align_B, size_B)` (`:600`), retry once after BO-cache trim (`:601-609`), then `NOUVEAU_HORIZON_ERROR_OUT_OF_DEVICE_MEMORY`; mapped to `VK_ERROR_OUT_OF_DEVICE_MEMORY` at `nvkmd/switch/nvkmd_switch_dev.c:107-130,804-811` | Only via NeXium's heap size (or by making the guest split differently) | log: nvmap:Alloc addresses reach `0x42ffb0000` = 320 KiB below `0x430000000`; failed allocation logged no nvmap/AllocSpace entry |
| Guest BO cache (keeps freed nvmap backing) = 128 MiB cap, 256 entries, max entry 32 MiB | `mesa-switch/src/nouveau/horizon/nouveau_horizon_private.h:45-48`, `nouveau_horizon_memory.c:405-417` (`debug_get_num_option("NOUVEAU_HORIZON_BO_CACHE_MB", 128)`) | Guest env only (NeXium does not pass host env to guest) | source |
| Host GPU heap (not the limit) | RTX 4070 Vulkan device-local heap 8,334,082,048 B | `app.json.gpu_device`; no memory cap in NeXium (host `[vram]` lines are informational, `nexium-gpu/src/gpu_health.rs`) | v3 log lines 872-875 `heap=8334082048`; patched Dynarmic run `[vram] heap0 vram used=1039 MiB budget=7180 MiB size=7948 MiB` |

---

## 2. Guest memory model in NeXium (code path)

1. **Boot config** - `BootConfig::new` (`nexium-kernel/src/boot.rs:18-30`):

   ```rust
   code_size: 256 * 1024 * 1024,
   heap_size: 1536 * 1024 * 1024,   // boot.rs:23  (0x60000000)  <-- the limit
   stack_size: 16 * 1024 * 1024,    // boot.rs:24
   ```

   The GUI/runner chain (`nexium-runner/src/boot.rs:974-978`) calls `BootConfig::new(&cur_nro_path)`
   and only overrides `loader_path`, `argv_override` and `cpu_backend`. Nothing that reads
   `app.json`, CLI arguments or environment variables touches `heap_size` / `stack_size` /
   `total_memory` (`boot.rs` reads no environment variables at all; `kernel/mod.rs` reads only
   `NEXIUM_SYNCPT_DEBUG`, `NEXIUM_THREAD_STACK_SCAN`, `NEXIUM_THREAD_ARG_SCAN`,
   `NEXIUM_FENCE_PROFILE`, `NEXIUM_FENCE_SIGNAL_FIX` - none memory sizing).
2. **NRO layout** (`BootContext::new_nro`, `boot.rs:204-402`): code `direct_base + 0x1_0000_0000`,
   heap `+0x4_0000_0000`, stack `+0x8_0000_0000`, env `+0x10_0000_0000` (`boot.rs:219-222`).
   `code_size = max(align_up(image_size), 256 MiB)` (`boot.rs:229-235`); heap mapped RW at
   `boot.rs:268-275`; stack mapped at `boot.rs:277-284`.
3. **Kernel state** - `Kernel::new(... heap_base, config.heap_size, stack_base, config.stack_size ...)`
   (`boot.rs:327-337`; fields `kernel/mod.rs:385-399`). `is_application: false`, `total_memory: 0x8000_0000`
   (2 GiB) are the `Kernel::new` defaults (`mod.rs:395,399`); only the application path sets
   `kernel.total_memory = 0xCD50_0000` (`boot.rs:658`) and uses `heap_size = 0xCC00_0000`
   (`boot.rs:474`).
4. **OverrideHeap env entry** - `EnvBlockBuilder::with_heap(heap_base, config.heap_size)`
   (`boot.rs:362-367`) writes `EntryType::OverrideHeap = 3` with value `(heap_base, heap_size)`
   (`nexium-loader/src/env.rs:3-19,91-95,141`). libnx/our launcher uses it directly
   (`native/shared/heap.c:26-29`), which is why stock runs show 1.5 GiB = 768 MiB + 768 MiB even
   though `svcGetInfo(6)` says 2 GiB.
5. **GetInfo/SVC** - `svc_get_info` (`svc.rs:14982-15117`) returns `heap_size` for type 5
   (`:15015`), hard-coded `0x80_000_000` / `0x40_000_000` for types 6/7 on non-applications
   (`:15016-15029`), `stack_size` for 10, and `reported_total_memory`/`used_non_system_memory` for
   21/22 (`:15065-15067`, helpers `:14965-14980`). `svc_set_heap_size` (`svc.rs:3120-3173`) enforces
   the 2 MiB alignment, `< 8 GiB`, and `size <= kernel.heap_size` (else `LimitReached` =
   `1 | (132 << 9)` = `0x10801`), then `address_space.resize_committed`
   (`nexium-memory/src/address_space.rs:644-691`).
   With `OverrideHeap` present the launcher never calls `svcSetHeapSize`, so the 1.5 GiB cap is
   reached through the env value, not through a failed SVC.
6. **Fastmem/address space** - 1 TiB VA arena reserved at startup (`fastmem.rs:4-5,801-848`);
   `AddressSpace::map` commits pages in the arena (`address_space.rs:373-393,644-691`). The heap
   region sits at offset `0x4_0000_0000` and the stack at `0x8_0000_0000`, i.e. there is 16 GiB of
   guest VA between the heap base and the stack base - raising `heap_size` up to ~16 GiB needs no
   relayout. The 1 TiB reservation is VA only, not RAM.

### What the v3 log shows (stock binary 0.1.0, Dynarmic)

From `C:\Users\DreadLord\AppData\Local\Temp\opencode\bringup-v3\boot\nexium-run5-ntramp-v2lib.log`
(identical in run3/run4 and in our rebuilt baseline `nexium-mem\baseline-v3.log`):

* line 51: `Mapping heap @ 0x400000000 (size 0x60000000)`; lines 351/354: `libnx heap: 0x400000000-0x430000000 (768 MB)`,
  `mono heap: 0x430000000-0x460000000 (768 MB)`.
* lines 725/758: `svcGetInfo type=6 -> 0x80000000` (2 GiB) - emitted right after NVK creates its
  nvdrv device (`nvhost-as-gpu:AllocAsEx`, `GetVARegions`), consistent with
  `os_get_total_physical_memory` in the guest driver.
* `nvmap:Create` 51 times, total **187.9 MiB**, `nvmap:Free` **0** times; `nvhost-as-gpu:AllocSpace`
  97 times (one 65,536-page 4 GiB VA reservation + 96 small live ranges totalling **287.3 MiB VA**);
  `MapBufferEx` 98 times.
* `nvmap:Alloc` addresses live inside the libnx heap (`0x405620000` ...). The last two are
  `id=50 addr=0x42ff20000`, `id=51 addr=0x42ff70000` (size `0x40000` -> end `0x42ffb0000`): the
  newlib heap break is **320 KiB below the `0x430000000` heap end** when the ~10.3 MiB staging
  buffer (`0xa14000`) is requested.
* line 2199: `Fatal : VkResult is fffffffe in .../MGG_Vulkan.cpp:1226` (= `-2`,
  `VK_ERROR_OUT_OF_DEVICE_MEMORY`); no nvmap/AllocSpace entry precedes it; then the NULL-allocation
  null-derefs and Rustarmic/Dynarmic continuation that v3 already analysed.

Our rebuilt baseline (same 1.5 GiB heap, isolation patch, Rustarmic) reproduces the same failure
byte-for-byte in behaviour: `baseline-v3.log` has 51 creates / 187.9 MiB / 0 frees, last alloc
`0x42ff70000`, 96 live AllocSpace = 287.3 MiB VA, one `Fatal : VkResult is fffffffe` at
`MGG_Vulkan.cpp:1226`, null-deref `addr=0x4c`, `Emulation complete: 17333873219 cycles, 5809 SVCs`.

---

## 3. GPU / nvmap / NVK accounting and the exact OOM path

### 3.1 NeXium's nvdrv is bookkeeping only

`nexium-nvdrv/src/lib.rs` emulates the high-level `/dev/nvmap`, `/dev/nvhost-as-gpu`,
`/dev/nvhost-gpu`, `/dev/nvhost-ctrl*` ioctls; there is no NVIF/nvkm emulation and no GPU memory
pool of NeXium's own:

* `nvmap_ioctl` (`lib.rs:4244-4421`): `Create` (`0x0101`, `:4249-4288`) returns a synthetic id and
  4 KiB-aligned size; `Alloc` (`0x0104`, `:4304-4340`) stores the **guest-provided** CPU address;
  `Free` (`0x0105`, `:4341-4373`) drops the handle; `Param` (`0x0109`, `:4374-4403`) reports size /
  64 KiB alignment / kind. There is no cap or failure path for size.
* `nvhost_as_gpu_ioctl` (`lib.rs:4577-5170`): `AllocSpace` (`0x4102`, `:4586-4691`) only reserves
  GPU VA via `GpuContext::alloc_va` (`gpu/mod.rs:2333-2350`) from 128 GiB big-page / ~15.9 GiB
  small-page allocators (`gpu/mod.rs:2077,2129-2136`); `MapBufferEx` (`0x4106`, from `:4723`) records
  mappings. No byte budget.
* `nvhost_ctrl_gpu_ioctl` (`lib.rs:4423-4575`) reports a fake GM20B (`GetCharacteristics` ->
  `GM20B`, `:4447-4499`) and ZCULL/TPC/active-slot values; `nvhost_ctrl_ioctl` (`:5772-6082`) does
  syncpoints/events. Unknown ioctls log once and return fake success (`log_unknown_ioctl`,
  `:1879-1895`).

Host GPU memory is only allocated lazily when nvdrv translates GPU work into Vulkan/wgpu resources
in `nexium-gpu`; `[vram]` lines come from `nexium-gpu/src/gpu_health.rs` (reads the host
`VkPhysicalDeviceMemoryProperties` and `VK_EXT_memory_budget`; informational only).

### 3.2 Guest NVK (turbo-switch-vulkan / mesa-switch) - the real consumer

Provenance: `docs/research/monogame-vulkan.md:311` identifies the linked driver as
`kkozhelin/turbo-switch-vulkan` release `v2.0` ("26.2.3 (patched `danfromtico/mesa-switch`)");
the available source checkout is `C:\Users\DreadLord\AppData\Local\Temp\opencode\mesa-switch`
(`danfromtico/mesa-switch`, sparse checkout `src/nouveau`, `src/util`, `src/vulkan/wsi`, HEAD
`4a04094393d9e0521cf30c377086e339767c3a0f` 2026-12-02, slightly later than v2.0). The log strings
(`[nvk] c186 ...`, `NVK_SWITCH_*`, `GM20B`) match this port; exact line numbers in the v2.0 archive
may differ by a few lines.

Allocation path for a Vulkan memory request:

1. `vmaCreateBuffer` (MonoGame `MGG_Vulkan.cpp:1215-1226`) -> `vkAllocateMemory` ->
   `nvk_AllocateMemory`/`nvk_allocate_memory` (`nvk_device_memory.c`) -> `nvkmd_dev_alloc_mem`
   (`nvk_device_memory.c:300-311`) -> `nvkmd_switch_dev_alloc_mem_impl`
   (`nvkmd/switch/nvkmd_switch_dev.c:762-848`) -> `nouveau_horizon_memory_create`
   (`:804-811`).
2. `nouveau_horizon_memory_create` (`nouveau_horizon_memory.c:595-647`):
   `identity->cpu_addr = memalign(align_B, size_B)` (`:600`) - i.e. **`malloc` from the newlib
   heap** (the libnx half). On failure it trims the guest BO cache and retries once (`:601-609`),
   then returns `NOUVEAU_HORIZON_ERROR_OUT_OF_DEVICE_MEMORY` (`:608`) - **before** `nvMapCreate`
   (`:611`) and before any nvdrv ioctl, which is why the v3 log shows no nvmap/AllocSpace entry for
   the failed allocation.
3. `nvkmd_switch_status_result` (`nvkmd_switch_dev.c:107-130`) maps that error (and `NO_SPACE`) to
   `VK_ERROR_OUT_OF_DEVICE_MEMORY` (`:120-122`).
4. `MGG_Vulkan.cpp:1226` prints `Fatal : VkResult is fffffffe` (invisible without the stderr flush
   wrapper because of the missing newline and line buffering, as v3 documented) and continues with
   a NULL allocation.

Why the reported heap size never triggers: in `nvk_device_memory.c` the only heap accounting is
`p_atomic_add(&heap->used, mem->mem->size_B)` (`:375-376`) and the matching subtract on free
(`:442-443`); there is no comparison against `heap->size`. `VkMemoryHeap.size` itself is
`os_get_gpu_heap_size(...)` = 50 % of `os_get_total_physical_memory` (heuristic for 1-4 GiB,
`os_misc.h:162-188`), which on Switch is `svcGetInfo(InfoType_TotalMemorySize)` (`os_misc.c:427-428`):
stock NeXium NRO -> 2 GiB total -> 1024 MiB reported heap; patched -> 3285 MiB -> 1642 MiB. The
"available" side (`nvk_physical_device.c:1561-1571`, `os_misc.c:489-519`) is computed from
`fake_heap_start/fake_heap_end` (the newlib heap) and `mallinfo()` - i.e. free bytes of the 768 MiB
(patched: 1632 MiB) libnx heap. The BO cache (`nouveau_horizon_private.h:45-48`) holds up to 128 MiB
of recycled allocations inside the same heap.

### 3.3 Quantified coexistence

* Guest heap 1.5 GiB = **768 MiB libnx/newlib + 768 MiB Mono**. Every nvmap/NVK allocation lives in
  the 768 MiB libnx half (its CPU address is a newlib `memalign` result: `0x405620000`...). So the
  amount of nvmap/NVK memory that can coexist with a given Mono heap is `<= 768 MiB - (all other
  newlib allocations)` (SDL, FAudio, libnx, Mesa/NIR/NAK, BO cache). No separate nvmap budget exists.
* At the stock failure point: 51 nvmap handles (187.9 MiB Create bytes, 0 freed), 96 live small
  AllocSpace ranges (287.3 MiB VA; 255.4 MiB mapped), and the newlib break at `0x42ffb0000` - only
  **320 KiB** left before `0x430000000`. The next allocation needed **10.3 MiB**
  (`0xa14000` = 10,559,488 B data + alignment). Fragmentation below the break is possible too, but
  the top-of-heap evidence alone shows exhaustion.
* With the heap patch (libnx half 1632 MiB) the guest allocated **120** nvmap handles (400.0 MiB
  total, 7 frees), **186** live AllocSpace ranges (553.3 MiB VA) and the newlib break reached
  `0x43b680000` = **950.5 MiB** into the libnx heap - **184 MiB past the stock 768 MiB heap top**.
  This proves the stock 1.5 GiB heap cannot boot this NRO even with a zero-sized Mono heap; the
  libnx half alone needs > 950 MiB by the time NAK finishes shader compilation.
* Host side: 1.04 GiB host VRAM used of a 7.76 GiB heap (`[vram] heap0 vram used=1039 MiB
  budget=7180 MiB size=7948 MiB`), 31 GB host RAM, 1 TiB arena VA reservation only. Not limiting.

---

## 4. Runtime knobs (all sources)

**CLI**: `nexium.exe <path>` only (`nexium-gui/src/main.rs:219`, `std::env::args().nth(1)`); no
flags, no headless mode, no memory options.

**`app.json`** (`AppSettings` in `nexium-gui/src/app_settings.rs`): no memory-size, heap, stack,
nvmap or GPU-budget fields. GPU-related fields are `gpu_backend`, `gpu_device`, `async_gpu`,
`gpu_pipeline`, `async_shaders`, `astc_decode`, `astc_recompression`, `resident_vb`, `resident_cbuf`,
`cbuf_writethrough`, `fermi_lazy_drain`, `async_smallrt_wb`, etc. - all host/render behavior.

**Environment variables**: 720 distinct `"NEXIUM_*"` literals exist in the workspace sources
(complete list in the appendix). **None changes the guest heap, total memory, stack, nvmap or NVK
heap.** The ones relevant to memory/CPU/GPU budgeting or diagnostics:

| Variable | Default / behavior | Where |
|---|---|---|
| `NEXIUM_CPU_BACKEND` | `dynarmic` or `rustarmic`; default Dynarmic when compiled in (`nexium-cpu/src/lib.rs:225-237`) | `nexium-cpu/src/lib.rs`, runner |
| `NEXIUM_SINGLECORE`, `NEXIUM_CPU_CORES`, `NEXIUM_CPU_SLICE` | guest core count / slice | `nexium-kernel/src/kernel/svc.rs` |
| `NEXIUM_STRICT_NULL` | forces strict null faults on Dynarmic too (Rustarmic is always strict, `nexium-runner/src/boot.rs:1014-1017`) | runner |
| `NEXIUM_NO_FASTMEM_ARENA` | disables the 1 TiB arena (`fastmem.rs:807-813`) | `nexium-memory` |
| `NEXIUM_DYNARMIC_NO_FASTMEM`, `NEXIUM_RUSTARMIC_FASTMEM=0` | disable CPU fastmem paths (`nexium-cpu/src/dynarmic.rs:221`, `rustarmic.rs:228,252,347`) | `nexium-cpu` |
| `NEXIUM_NCE` | direct-mapped arena mode for the NCE backend (aarch64 host only; not usable on x86_64 Windows) | `fastmem.rs:26-38`, `boot.rs:211-218,443-446` |
| `NEXIUM_LOCKSTEP_FASTMEM`, `NEXIUM_WATCH_WRITE_MEMO`, `NEXIUM_WATCH_WRITE_LIMIT`, `NEXIUM_HOST_WRITE_WATCH_LIMIT`, `NEXIUM_SOFT_WRITE_WATCH`, `NEXIUM_NO_WRITE_WATCH` | watch/write-tracking debug | `nexium-memory`, `nexium-cpu` |
| `NEXIUM_RESIDENT_VB_MB` (256), `NEXIUM_RESIDENT_VB` | host resident vertex-cache size | `nexium-gpu/src/renderer.rs:666-699` |
| `NEXIUM_CBUF_POOL_MB` (128, clamp 16..2048), `NEXIUM_CBUF_POOL` | host constant-buffer pool size | `nexium-gpu/src/cbuf_pool.rs:14-25` |
| `NEXIUM_RT_CACHE_BUDGET_MB` (2048) | host render-target cache budget | `nexium-gpu/src/rt_cache.rs:4570-4576` |
| `NEXIUM_MIRROR_MAX_MB` (256), `NEXIUM_INPUT_CACHE_MB` | host mirror/snapshot caches | `nexium-nvdrv/src/gpu/vk_dispatch.rs:2761-2767,2579-2585` |
| `NEXIUM_UPLOAD_ARENA` | `0/false/off/no` disables the upload arena | `nexium-gpu/src/renderer.rs:4234-4240` |
| `NEXIUM_JIT_CACHE_MB` | Rustarmic JIT code cache (default `CODE_CACHE_DEFAULT_MB`, clamp 16..max) | `nexium-cpu/src/rustarmic.rs:350-356` |
| `NEXIUM_ROMFS_CACHE_MIB` | loader block cache | `nexium-loader/src/block_cache.rs:51-57` |
| `NEXIUM_GPU_MEMORY_PROFILE`, `NEXIUM_MEMO_CENSUS`, `NEXIUM_CPU_ENV_MEMO`, `NEXIUM_RT_STATS*`, `NEXIUM_NVDRV_PROFILE` | profiling/logging only | `nexium-gpu`, `nexium-nvdrv`, `nexium-cpu` |
| `NEXIUM_DIAG=lite`, `NEXIUM_LOG_LEVEL=debug`, `NEXIUM_LOG_TRACE_TARGETS` | enable guest `OutputDebugString` + kernel debug logs (needed to see heap lines) | `nexium-gui`, `nexium-common` |
| `NEXIUM_PRESENT_DUMP=1`, `NEXIUM_PRESENT_DUMP_EVERY=N` | BMP present dumps to **`%APPDATA%` env var** + `\NeXium\logs\present-<seq>.bmp` (`svc.rs:12818-12845`) - override `APPDATA` to a temp dir for isolation | kernel/svc |
| `NEXIUM_SNAPSHOT_DIR`, `NEXIUM_SNAPSHOT_EVERY_MS` | periodic BMP snapshots to an explicit dir | `nexium-gpu/src/presentation.rs:200,219` |
| `NEXIUM_HID_INJECT`, `NEXIUM_TEST_AUTOPRESS_A`, `NEXIUM_FPS_LOG`, `NEXIUM_FAST_EXIT`, `NEXIUM_DATA_ROOT`, `WGPU_BACKEND` | as in `docs/research/nexium.md` | - |

---

## 5. Newer code, branches and releases

* Forge `https://git.mythrax-rs.org/nexium-emu/nexium` and GitHub mirror
  `https://github.com/nexium-emu/nexium` both have `main` HEAD
  `b3cb82e706c9197e1935bae082f35e1aa9d210bf` (2026-11-08 "ci: use self-hosted runners").
  `git diff d6eb909303..HEAD --stat` (the user's 0.1.0 binary commit, 2026-10-31) touches only
  `.github/scripts/build-appimage.sh`, `.github/workflows/ci.yml`, `nexium-ps5/tools/setup-stack.sh`:
  **no code or memory changes on main since the user's binary.**
* No tags in the clone; forge API `repos/nexium-emu/nexium/releases` -> `[]`; GitHub API
  `repos/nexium-emu/nexium/releases` -> `[]`. **No prebuilt newer Windows binary** is published on
  either host (the 0.1.0 zip was distributed elsewhere, e.g. Ko-fi/Discord per README).
* Other branches: forge `feat/nx2-support` (`7bcd0a1`) and `ps5-port` (`df618cb`); the GitHub mirror
  has many unmerged `collecting-*` branches. `feat/nx2-support` keeps the NRO `heap_size:
  1536 * 1024 * 1024` unchanged; its memory-layout work (`nexium_common::memory_layout`,
  `APPLICATION_POOL_SIZE`) applies to Switch 2 **application containers** only. Nothing there raises
  the NRO heap.
* History: `26b4cf117f81874a665ff5cfefd8d45582dcd8a9` (2026-06-09 "fix(kernel): NRO sizing, heap,
  applet, fs cache") raised `heap_size` from `256 * 1024 * 1024` to `1536 * 1024 * 1024`. The
  1.5 GiB NRO heap has been the shipped value since then; this research's `nexium.md` note
  ("no setting or env var to raise it") is confirmed, but the practical limit is the 768 MiB
  libnx/newlib half, not the Mono half.

---

## 6. Rebuild feasibility and patched build

### 6.1 What a Windows build needs

README (`README.md:44-58`) + CI (`.github/workflows/ci.yml:58-88`): Rust 1.85+, a C/C++ toolchain
with CMake and Ninja (SDL3 is built from source via the `sdl3` crate; Dynarmic is C++), the
`rustarmic` git submodule (`git submodule update --init` -> `9299d314da`, 2026-10-24), and Boost
headers for Dynarmic (`BOOST_ROOT`; CI checks `Boost_INCLUDE_DIR` at `ci.yml:58-70`).

On this machine: Rust 1.100.0 / cargo 1.100 (`stable-x86_64-pc-windows-msvc`), MSVC BuildTools 18
(`14.51.36231`) + Windows SDK 10.0.26100, native CMake 4.0.2 (`C:\Program Files\CMake\bin`), Ninja
1.13.2 (VS-bundled), 20 logical cores, 31 GB RAM, 167 GB free disk. Boost is not installed
(`C:\boost` absent); `boost_1_86_0` (207.9 MiB zip) was downloaded from archives.boost.io into temp.

**Gotcha**: the DevKitPro MSYS2 `cmake.exe`/`git.exe` directory is first in this shell's PATH. With
it, `opusic-sys`'s CMake build fails (`The source directory "/home/.../out/build/C:/.../opus"
does not exist`, `cmake-0.1.58/src/lib.rs:1132`). Cargo must be run with a clean PATH that puts
`C:\Program Files\CMake\bin` (and optionally VS CMake/Ninja) first and drops the MSYS2 directory.

### 6.2 The memory patch (2 files; full diff in `...\nexium-mem\patch-memory.diff`)

```diff
diff --git a/nexium-kernel/src/boot.rs b/nexium-kernel/src/boot.rs
index 5ac1aa1..0e6c1f2 100644
--- a/nexium-kernel/src/boot.rs
+++ b/nexium-kernel/src/boot.rs
@@ -20,7 +20,13 @@ impl BootConfig {
         Self {
             nro_path: nro_path.to_string(),
             code_size: 256 * 1024 * 1024,
-            heap_size: 1536 * 1024 * 1024,
+            // Full-memory application-sized heap (0xCC00_0000 = 3264 MiB, the same
+            // budget the application path below uses) instead of 1.5 GiB. The size
+            // is exported to libnx as the OverrideHeap env entry and split by the
+            // guest (e.g. half newlib / half Mono heap), so homebrew that allocates
+            // GPU memory from newlib (NVK's memalign backend) needs hardware-like
+            // halves (~1.6 GiB) rather than 768 MiB.
+            heap_size: 0xCC00_0000,
             stack_size: 16 * 1024 * 1024,
             loader_path: None,
             argv_override: None,
@@ -338,6 +344,11 @@ impl BootContext {
         kernel.address_space_end = direct_base + (1u64 << 39).min(nexium_memory::fastmem::arena_size());
         kernel.nro_mmap = Some(nro.mmap_arc());
         kernel.nro_romfs_range = nro.romfs_range();
+        // Report the same application memory pool as the application path below
+        // (0xCD50_0000 = 3285 MiB) instead of the 2 GiB Kernel::new default, so
+        // svcGetInfo(TotalMemorySize) matches the enlarged heap and the guest sees
+        // hardware-like memory (NVK sizes its reported sysmem heap from it).
+        kernel.total_memory = 0xCD50_0000;
         add_installed_firmware(&mut kernel.system_romfs);
         kernel.homebrew_dir = resolve_homebrew_dir(&config.nro_path);
         log::info!("homebrew_dir = {:?}", kernel.homebrew_dir);
diff --git a/nexium-kernel/src/kernel/svc.rs b/nexium-kernel/src/kernel/svc.rs
index 9bb3b12..44cea6c 100644
--- a/nexium-kernel/src/kernel/svc.rs
+++ b/nexium-kernel/src/kernel/svc.rs
@@ -15013,20 +15013,11 @@ fn svc_get_info(kernel: &mut Kernel) -> u32 {
         3 => kernel.alias_size,
         4 => kernel.heap_base,
         5 => kernel.heap_size,
-        6 => {
-            if kernel.is_application {
-                reported_total_memory(kernel)
-            } else {
-                0x80_000_000
-            }
-        }
-        7 => {
-            if kernel.is_application {
-                used_non_system_memory(kernel) + kernel.system_resource_size
-            } else {
-                0x40_000_000
-            }
-        }
+        // Report the same accounting for homebrew NROs as for applications: the
+        // old non-application constants (2 GiB total / 1 GiB used) disagreed
+        // with the actual heap budget and the sampled used memory.
+        6 => reported_total_memory(kernel),
+        7 => used_non_system_memory(kernel) + kernel.system_resource_size,
         8 => 0,
         9 => kernel.stack_base,
         10 => kernel.stack_size,
```

Rationale: `0xCC00_0000` (3264 MiB) is the heap budget NeXium already gives full-memory
applications (`boot.rs:474`), and `0xCD50_0000` (3285 MiB) is the application `total_memory`
(`boot.rs:658`). With the guest split this yields 1632 MiB libnx + 1632 MiB Mono (hardware measured
1574 + 1570 MB). GetInfo 6/7 for NROs now report the real pool/sample instead of the inconsistent
2 GiB / 1 GiB constants. The comments in the actual diff are longer; see `patch-memory.diff`.

**Test-only isolation patch** (`...\nexium-mem\patch-isolation.diff`, NOT part of the memory fix):
in `resolve_homebrew_dir` (`boot.rs:837-839`) replace
`directories::BaseDirs::new().map(|d| d.config_dir().join("NeXium").join("NRO"))` with
`Some(nexium_common::paths::nro_dir())` so isolated runs migrate NROs into
`<NEXIUM_DATA_ROOT>\NRO` and never touch `%APPDATA%\NeXium\NRO` (the stock code creates and copies
into the real `%APPDATA%\NeXium\NRO` even with `NEXIUM_DATA_ROOT` set; the v3 script worked around
that by deleting `%APPDATA%\NeXium\NRO\StardewMAPI-nx.nro` afterwards).

### 6.3 Build commands actually used (temp clone `...\nexium-mem\repo`, HEAD `b3cb82e`)

```powershell
$repo = 'C:\Users\DreadLord\AppData\Local\Temp\opencode\nexium-mem\repo'
Set-Location $repo
# submodule
& 'C:\Program Files\Git\cmd\git.exe' submodule update --init
# clean PATH (native CMake first, no DevKitPro MSYS2), faster-than-release profile for the test binary
$env:PATH = 'C:\Users\DreadLord\.cargo\bin;C:\Program Files\CMake\bin;C:\Program Files\Git\cmd;' +
  'C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja;' +
  'C:\Windows\system32;C:\Windows;C:\Windows\System32\Wbem;C:\Windows\System32\WindowsPowerShell\v1.0'
$env:CARGO_PROFILE_RELEASE_LTO = 'false'; $env:CARGO_PROFILE_RELEASE_CODEGEN_UNITS = '16'; $env:CARGO_PROFILE_RELEASE_DEBUG = '0'
# 1) baseline (isolation patch only), Rustarmic-only: 3m12s
cargo build --release -p nexium-gui --bin nexium --no-default-features --features backend-rustarmic
# 2) + memory patch, Rustarmic-only: 41s
cargo build --release -p nexium-gui --bin nexium --no-default-features --features backend-rustarmic
# 3) + memory patch, Dynarmic-only (needs Boost): 4m04s
$env:BOOST_ROOT = 'C:\Users\DreadLord\AppData\Local\Temp\opencode\nexium-mem\boost\boost_1_86_0'
cargo build --release -p nexium-gui --bin nexium --no-default-features --features backend-dynarmic
# unit tests for the touched SVC paths
cargo test -p nexium-kernel --no-default-features --features backend-rustarmic --lib -- process_info_tests heap_size_tests
# -> 6 passed; 0 failed (process_memory_info_excludes_system_resources_from_non_system_usage,
#    heap_size_tests::{valid..., heap_limit..., invalid...}, program_id_info..., current_process_info...)
```

The official CI build is `cargo build --release -p nexium-gui --bin nexium` (both backends, LTO
`thin`, codegen-units 1; `.github/workflows/ci.yml:86-88`). That full configuration was **not**
run here (time); the two single-backend binaries built above total ~4 min incremental each and are
functionally complete for testing. Binaries: `...\nexium-mem\nexium-patched-rustarmic.exe`
(68,918,272 B), `...\nexium-mem\nexium-patched-dynarmic.exe` (71,936,000 B). The user's
`C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe` was never launched or modified
(SHA-256 still `B62FF63F95744F6788E86C3C425D46601241890B6D34B9702695199457B0EA2D`).

### 6.4 Test results (isolated `NEXIUM_DATA_ROOT` + `APPDATA` in temp)

Helper: `...\nexium-mem\run_nexium.ps1` (sets `NEXIUM_DATA_ROOT`, `APPDATA=<root>\appdata`,
`NEXIUM_DIAG=lite`, `NEXIUM_LOG_LEVEL=debug`, `NEXIUM_CPU_BACKEND`, optional extra env; polls the
log, kills `nexium.exe`). `hello.nro` = `native\hello\out\hello.nro`; the v3 NRO =
`bringup-v3\work-ntramp\build\link-ntramp-v2lib\StardewMAPI-nx.nro` (227,162,332 B) with a copy of
`bringup-v3\nexium-data` as the SD root (read-only source; never modified).

| Run | Binary / heap | Result |
|---|---|---|
| `baseline-hello.log` | rebuilt baseline, Rustarmic, 1.5 GiB | `Mapping heap @ 0x400000000 (size 0x60000000)`; `svcGetInfo type=5 -> 0x60000000`; `libnx heap: 0x400000000-0x430000000 (768 MB)`, `mono heap: 0x430000000-0x460000000 (768 MB)`; hello completes |
| `patched-hello.log` | patched, Rustarmic, `0xCC000000` | `Mapping heap @ 0x400000000 (size 0xcc000000)`; `svcGetInfo type=5 -> 0xcc000000`; `libnx heap: 0x400000000-0x466000000 (1632 MB)`, `mono heap: 0x466000000-0x4cc000000 (1632 MB)`; hello completes |
| `patched-dynarmic-hello.log` | patched, Dynarmic | same 1632/1632; `CPU: Dynarmic (C++)` |
| `baseline-v3.log` | rebuilt baseline, Rustarmic, 1.5 GiB | **reproduces the v3 OOM**: 51 nvmap creates (187.9 MiB, 0 frees), last alloc `0x42ff70000`, 96 live AllocSpace (287.3 MiB VA), `Fatal : VkResult is fffffffe ... MGG_Vulkan.cpp:1226`, null-deref `0x4c`, 17,333,873,219 cycles / 5809 SVCs |
| `patched-v3.log` | patched, Rustarmic, `0xCC000000` | **OOM gone** (0 Fatal lines; 120 nvmap creates = 400.0 MiB, 7 frees; 186 live AllocSpace = 553.3 MiB VA; alloc addresses reach `0x43b680000` = 950.5 MiB into the 1632 MiB libnx heap); proceeds past `pants.xnb`, loads `AdditionalLanguages.xnb`, writes NVK shader cache, creates 1920x1080 ZCULL planes; then `CPU EXCEPTION 0xe` at PC `0x1064ad390` (`nak_rs::reg_tracker::RegTracker<...>::new_with::<...generate_dep_graph::{closure#1}>` <- `nak_rs::opt_instr_sched_postpass::sched_buffer`), `SP=0x7fffff5a0` (2.6 KiB below `stack_base=0x800000000`), 7812 SVCs |
| `patched-heapstack-v3.log` | patched + `stack_size` 64 MiB (experiment, reverted) | same fault PC/LR and **same absolute SP `0x7fffff5a0`** after consuming the whole 64 MiB stack -> unbounded recursion/stack exhaustion in the guest NAK pass under Rustarmic; raising the stack does not help |
| `patched-dynarmic-v3.log` | patched, **Dynarmic** | no Fatal / no exception in 150 s; same 120 creates / 950.5 MiB heap peak; NVK shader cache written (06:11:54), `[vram] heap0 vram used=1039 MiB budget=7180 MiB size=7948 MiB`; guest continues submitting GPU work (`EventWaitAsync syncpt=2 ... Success`, syncpt to 15,500+) until killed - **the Rustarmic stack fault does not happen with Dynarmic** |
| `patched-dynarmic-v3-dump.log` (`NEXIUM_PRESENT_DUMP=1`, `EVERY=120`) | patched, Dynarmic | first present dumped (`present-0.bmp`, 1280x720, fully black) at 06:19:03; then IGBP slot 1/2 requests and a disconnect/reconnect at 1920x1080; no error lines; still running at 75 s. In the observation window the game did **not** reach interactive gameplay (post-first-present stall / 1080p reinit is a separate guest/WSI issue, not memory) |

Symbolization used the link ELF
`bringup-v3\work-ntramp\build\link-ntramp-v2lib\StardewMAPI-nx.elf` with
`aarch64-none-elf-addr2line` (devkitA64).

Interpretation of the Rustarmic result: the same shader compilation path succeeds under Dynarmic
(NAK cache files written, 0 errors), so the runaway recursion in `nak_rs::opt_instr_sched_postpass`
is a **Rustarmic execution divergence** (or at least Rustarmic-only), not a guest or NeXium memory
limit. Do not use the Rustarmic-only build for this NRO; the default/user backend is Dynarmic.

---

## 7. Recommended way to run NeXium for heavy Stardew boot

1. **Stock binary (no rebuild):** no env/config/CLI change can raise the guest heap. With 1.5 GiB
   the libnx/newlib half is 768 MiB, and the v3 NRO demonstrably needs > 950 MiB on that side alone
   (section 3.3). Stock NeXium can only work if the guest stops putting GPU memory into newlib
   (e.g. cut XACT banks / free staging buffers / fewer live textures - the mgruntime/Mono side) or
   if the launcher split is changed, which still cannot fit because 768 MiB Mono + >950 MiB libnx
   needs a total heap > 1.7 GiB. **A rebuilt binary is required for full Stardew boot.**
2. **Patched binary (recommended):** apply `patch-memory.diff` (plus `patch-isolation.diff` for
   safe isolated testing), build with **Dynarmic** (either both backends like CI, or
   `--no-default-features --features backend-dynarmic`), run with:
   `NEXIUM_DATA_ROOT=<temp root>`, `APPDATA=<temp root>\appdata` if using `NEXIUM_PRESENT_DUMP`,
   `NEXIUM_DIAG=lite`, `NEXIUM_LOG_LEVEL=debug`, `NEXIUM_CPU_BACKEND=dynarmic` (or omit if Dynarmic
   is the default). The patched Dynarmic binary in `...\nexium-mem\nexium-patched-dynarmic.exe` is
   ready to use for this (LTO-off test build; rebuild release-equivalent with the CI command if the
   binary is to be kept).
3. **Upstream proposal:** make the NRO heap configurable (e.g. `NEXIUM_NRO_HEAP_MB` or an
   `app.json` field) and/or default NRO boots to the same memory pool as applications
   (`heap_size = 0xCC00_0000`, `total_memory = 0xCD50_0000`); report GetInfo 6/7 like applications;
   make `resolve_homebrew_dir` honour `NEXIUM_DATA_ROOT`.

**Risks / caveats**

* The patched build commits 3.26 GiB of guest address space inside the 1 TiB fastmem arena
  (`AddressSpace::map` -> `fastmem::commit`); physical pages are committed on demand. Host has
  31 GB RAM; heap base + `0xCC000000` ends at `0x4CC000000`, far below `stack_base = 0x800000000`
  (16 GiB headroom), so values above ~16 GiB would collide with the stack and need a layout change.
* Changing GetInfo 6/7 for all non-application NROs changes what other homebrew sees
  (2 GiB/1 GiB -> 3285 MiB/actual used). The libnx default path without `OverrideHeap` still fits:
  `size = total - used - 2 MiB` = `0xCD500000 - 0x11000000 - 0x200000 = 0xBC300000` (3011 MiB) <=
  `0xCC000000`. If upstream is conservative, gate the change behind an option.
* Rustarmic-only builds hit the NAK infinite-recursion stack fault after the OOM is cleared; use
  Dynarmic (the default). `NEXIUM_CPU_BACKEND=rustarmic` should not be used for this NRO.
* The guest-driver analysis uses `danfromtico/mesa-switch` @ `4a04094` (2026-12-02) because the
  exact `turbo-switch-vulkan v2.0` archive source is not on disk; it is the same code base (v2.0 =
  Mesa 26.2.3 patched mesa-switch, `monogame-vulkan.md:311`) and the v3 log behaviour matches the
  `memalign`-failure path exactly.
* Our rebuild used `LTO=false`, `codegen-units=16`, `debug=0` overrides for speed; the shipped CI
  profile is `lto = "thin"`, `codegen-units = 1` (Cargo.toml). The full CI configuration was not
  built here.
* The patched Dynarmic run reaches first present and keeps running, but does not reach interactive
  gameplay in the 75-150 s observation window (guest stalls/reinits IGBP at 1920x1080 after frame
  0). That is independent of the memory fix and needs its own investigation.
* Do not run the stock binary against an NRO from an arbitrary folder without expecting
  `%APPDATA%\NeXium\NRO` to be created/modified (stock `resolve_homebrew_dir`, `boot.rs:837-875`).
  The isolation patch removes that side effect.

---

## 8. Exact commands and artifacts (all under `C:\Users\DreadLord\AppData\Local\Temp\opencode\nexium-mem\`)

* `repo\` - clone of `https://git.mythrax-rs.org/nexium-emu/nexium` at `b3cb82e7`, submodule
  `rustarmic` at `9299d314da`, with the isolation + memory patches applied in the working tree
  (`git diff` -> `patch-all.diff`); `patch-memory.diff` and `patch-isolation.diff` are the clean
  splits.
* `build-rustarmic.log` (baseline build, 3m12s), `build-patched.log` (41s),
  `build-patched-stack.log` (43s), `build-dynarmic.log` (4m04s), `test-kernel.log` (6 tests pass).
* Binaries: `nexium-patched-rustarmic.exe` (memory patch only, Rustarmic),
  `nexium-patched-heapstack-rustarmic.exe` (memory + 64 MiB stack experiment),
  `nexium-patched-dynarmic.exe` (memory patch, Dynarmic). `repo\target\release\nexium.exe` is
  currently the Dynarmic-only patched build (subsequent test build went to `target\debug`).
* `run_nexium.ps1` - launch/poll/kill helper (isolated `NEXIUM_DATA_ROOT` and `APPDATA`).
* Logs: `baseline-hello.log`, `patched-hello.log`, `patched-dynarmic-hello.log`,
  `baseline-v3.log`, `patched-v3.log`, `patched-heapstack-v3.log`, `patched-dynarmic-v3.log`,
  `patched-dynarmic-v3-dump.log`; dump image `data-v3e\appdata\NeXium\logs\present-0.bmp`
  (copy `present-0.png`).
* Data roots: `data-hello`, `data-hello-patched`, `data-hello-dyn`, `data-v3` (baseline),
  `data-v3b` (patched rustarmic), `data-v3c` (heap+stack), `data-v3d` (patched dynarmic),
  `data-v3e` (patched dynarmic + present dump). Sources: `native\hello\out\hello.nro` from the
  repo and `bringup-v3\nexium-data` (copied, read-only source); v3 NRO read directly from
  `bringup-v3\work-ntramp\build\link-ntramp-v2lib\StardewMAPI-nx.nro` (read-only).
* Boost 1.86 source zip for Dynarmic: `boost\boost_1_86_0.zip` (from
  `https://archives.boost.io/release/1.86.0/source/boost_1_86_0.zip`) extracted to
  `boost\boost_1_86_0`; `BOOST_ROOT` points there.
* `mesa-switch\` - read-only reference checkout (`danfromtico/mesa-switch` @ `4a04094`, sparse
  `src/nouveau`, `src/util`, `src/vulkan/wsi`; we added `src/util` to its sparse checkout, no
  source changes).

Checks that the user's setup was not touched: `nexium.exe` SHA-256
`B62FF63F95744F6788E86C3C425D46601241890B6D34B9702695199457B0EA2D` unchanged; real
`%APPDATA%\NeXium\NRO` still empty and `%APPDATA%\NeXium\logs` still only the two pre-existing logs
(`nexium-20261219-180014.log`, `nexium-20261220-044511.log`); the user's binary was never executed
during this research (baseline reproduced with a rebuilt binary from the same source commit).

---

## Appendix A - all `NEXIUM_*` environment variable names in the workspace sources (720)

Extracted from `*.rs` string literals in the workspace crates (nexium-gui/core/common/runner/kernel/
nvdrv/gpu/memory/loader/cpu/shader/spirv/cmif); generated at HEAD `b3cb82e7`. Names only; see
section 4 for the memory/CPU/GPU-relevant ones.

```text
NEXIUM_20XX_MIRROR_TICS, NEXIUM_ALIAS_DUMP, NEXIUM_ANNOUNCE_TITLE, NEXIUM_APPLET_EXIT_ON_RESULT,
NEXIUM_ARBITER_TRACE, NEXIUM_ASTC_DECODE, NEXIUM_ASTC_RECOMPRESSION, NEXIUM_ASYNC_BARRIER_SEGMENTS,
NEXIUM_ASYNC_GPU, NEXIUM_ASYNC_GPU_DEFER_SMALLRT, NEXIUM_ASYNC_GPU_PROFILE, NEXIUM_ASYNC_GPU_QUEUE_DEPTH,
NEXIUM_ASYNC_NVDEC, NEXIUM_ASYNC_PRESENT_PIPELINE, NEXIUM_ASYNC_RENDER, NEXIUM_ASYNC_SEMREL,
NEXIUM_ASYNC_SHADERS, NEXIUM_ASYNC_SMALLRT_WB, NEXIUM_ATLAS_BIND_STATS, NEXIUM_AUDIO_DEBUG,
NEXIUM_AUDIO_EFFECT_TRACE, NEXIUM_AUDIO_PATH_TRACE, NEXIUM_AUDIO_RATE, NEXIUM_AUDIO_TEST_TONE,
NEXIUM_AUDIO_TRACE, NEXIUM_AUDIO_WORKBUF, NEXIUM_BARRIER_SEGMENT_PRIMITIVES, NEXIUM_BARRIER_SPAN_REUSE,
NEXIUM_BENCH_DATA_LAST, NEXIUM_BENCH_EXTRA_REGIONS, NEXIUM_BENCH_FRESH, NEXIUM_BIND_TRACE_FS,
NEXIUM_BQ_WAIT_PROFILE, NEXIUM_BQ_WAIT_PROFILE_AFTER_MS, NEXIUM_BRX_TRACE, NEXIUM_BULK_COMPUTE_UPLOAD,
NEXIUM_CBDATA_NARROW_DIRTY, NEXIUM_CBUF_ANY32_RESOLVE, NEXIUM_CBUF_BARRIER_SYNC, NEXIUM_CBUF_BATCH_ARENA,
NEXIUM_CBUF_BIND_TRACE, NEXIUM_CBUF_COMPUTE_OVERLAY, NEXIUM_CBUF_CONCAT_CACHE, NEXIUM_CBUF_DYNAMIC,
NEXIUM_CBUF_FRESH_READ, NEXIUM_CBUF_PAGE_PATCH, NEXIUM_CBUF_PAGE_SNAPSHOTS, NEXIUM_CBUF_PLAN_ASSEMBLY,
NEXIUM_CBUF_POOL, NEXIUM_CBUF_POOL_MB, NEXIUM_CBUF_POOL_SCATTER, NEXIUM_CBUF_RECHECK,
NEXIUM_CBUF_RESOLVE_WINDOWS, NEXIUM_CBUF_SCATTER, NEXIUM_CBUF_STRADDLE, NEXIUM_CBUF_UPLOAD_WATCH,
NEXIUM_CBUF_WATCH, NEXIUM_CBUF_WATCH_BIND, NEXIUM_CBUF_WATCH_FS, NEXIUM_CBUF_WATCH_INACTIVE,
NEXIUM_CBUF_WATCH_LIMIT, NEXIUM_CBUF_WRITETHROUGH, NEXIUM_CLEAR_PROFILE, NEXIUM_CLEAR_SLOT_COUNT,
NEXIUM_CLEAR_SNAPSHOT_LAZY, NEXIUM_CLEAR_TRACE, NEXIUM_CLEAR_TRACE_RT_VA, NEXIUM_COMPUTE_ALIAS,
NEXIUM_COMPUTE_ALIAS_ALIGNMENT, NEXIUM_COMPUTE_ALIAS_TRACE, NEXIUM_COMPUTE_BATCH,
NEXIUM_COMPUTE_BATCH_GRACE_US, NEXIUM_COMPUTE_CODE_DUMP_SIZE, NEXIUM_COMPUTE_CPU_ALLOW,
NEXIUM_COMPUTE_CPU_LIMIT, NEXIUM_COMPUTE_CPU_TRACE, NEXIUM_COMPUTE_DBG, NEXIUM_COMPUTE_DUMP_INVOCATIONS,
NEXIUM_COMPUTE_DUMP_PROGRAM, NEXIUM_COMPUTE_GRAPHICS_PROFILE, NEXIUM_COMPUTE_IMAGE_WATCH,
NEXIUM_COMPUTE_INDIRECT_FRONTEND_CACHE, NEXIUM_COMPUTE_INDIRECT_FRONTEND_CACHE_PROFILE,
NEXIUM_COMPUTE_INTERLUDE, NEXIUM_COMPUTE_LANDING, NEXIUM_COMPUTE_LAUNCH_DUMP, NEXIUM_COMPUTE_OFFLOAD,
NEXIUM_COMPUTE_OVERLAY, NEXIUM_COMPUTE_POOL_PROFILE, NEXIUM_COMPUTE_RAW_EVICT_ON_FULL,
NEXIUM_COMPUTE_READBACK_TRACE, NEXIUM_COMPUTE_RECOMPILER_TRACE, NEXIUM_COMPUTE_RESOURCE_TRACE,
NEXIUM_COMPUTE_SETTLE_LOCKED_WAIT, NEXIUM_COMPUTE_SETTLE_READY, NEXIUM_COMPUTE_SNAPSHOT_CACHE,
NEXIUM_COMPUTE_STAGE_PROFILE, NEXIUM_COMPUTE_STORAGE_ALIAS, NEXIUM_COMPUTE_SUBMIT_TRACE,
NEXIUM_COMPUTE_SYNC_TRACE, NEXIUM_COMPUTE_TARGET_FAST, NEXIUM_COMPUTE_TEX_TRACE,
NEXIUM_COMPUTE_TYPED_TEXEL_OVERLAY, NEXIUM_COMPUTE_UPLOAD_TRACE, NEXIUM_CONDVAR_TRACE,
NEXIUM_CONDVAR_TRACE_FILTER, NEXIUM_CONDWAIT_BACKTRACE, NEXIUM_CONTENT_DIR, NEXIUM_CONTIGUOUS_BENCH_CASE,
NEXIUM_CONTIGUOUS_BENCH_LOOPS, NEXIUM_CORE_PARK, NEXIUM_CORE_STATUS, NEXIUM_CPU_BACKEND, NEXIUM_CPU_CORES,
NEXIUM_CPU_ENV_MEMO, NEXIUM_CPU_POLL_WATCH, NEXIUM_CPU_POLL_WATCH_MAX, NEXIUM_CPU_RT_WB_ASYNC,
NEXIUM_CPU_RT_WB_MODE, NEXIUM_CPU_RT_WB_TRACE, NEXIUM_CPU_SLICE, NEXIUM_CUBE_OVERLAY, NEXIUM_CUBE_RT_SYNC,
NEXIUM_CUBE_RT_SYNC_TRACE, NEXIUM_CUBE_SCAN_TRACE, NEXIUM_DATA_ROOT, NEXIUM_DEBUG_BOOT_LOG,
NEXIUM_DEBUG_RUNNER_SECONDS, NEXIUM_DECODE_WRITE_WATCH_SWEEP, NEXIUM_DEFER_COMPUTE_DRAW_RESOLVE,
NEXIUM_DEFERRED_RAW_PIN, NEXIUM_DEPTH_ARRAY_TRACE, NEXIUM_DEPTH_CLIP_CTL, NEXIUM_DEPTH_SHARE,
NEXIUM_DEPTH_TARGET_TRACE, NEXIUM_DEPTH_TARGET_TRACE_LIMIT, NEXIUM_DESCRIPTOR_CACHE, NEXIUM_DIAG,
NEXIUM_DIRECT_GUEST_READ, NEXIUM_DISABLE_NEW_FS_OPS, NEXIUM_DMA_DEFER, NEXIUM_DMA_NARROW_RESOLVE,
NEXIUM_DMA_SEMAPHORE_TRACE, NEXIUM_DMA_TRACE, NEXIUM_DMA_TRACE_CPU, NEXIUM_DMA_TRACE_GPU, NEXIUM_DOCKED,
NEXIUM_DRAW_DERIVED_CACHE, NEXIUM_DRAW_EVENT_BATCH, NEXIUM_DRAW_EVENT_BATCH_MAX,
NEXIUM_DRAW_TEMPLATE_MEMO_ENTRIES, NEXIUM_DRAW_TEMPLATE_PROBE, NEXIUM_DRAW_TEMPLATE_PROBE_CAPACITY,
NEXIUM_DRAW_TEMPLATE_REUSE, NEXIUM_DRAW_TEXTURE_LOG, NEXIUM_DRAW_TRACE, NEXIUM_DRAW_TRACE_ATTR_LIMIT,
NEXIUM_DRAW_TRACE_CBUF_FULL, NEXIUM_DRAW_TRACE_CBUF_MAX, NEXIUM_DRAW_TRACE_CBUF_READS,
NEXIUM_DRAW_TRACE_DUMP_TIC, NEXIUM_DRAW_TRACE_END, NEXIUM_DRAW_TRACE_FS, NEXIUM_DRAW_TRACE_HEIGHT,
NEXIUM_DRAW_TRACE_MIN_V, NEXIUM_DRAW_TRACE_OP_END, NEXIUM_DRAW_TRACE_OP_START, NEXIUM_DRAW_TRACE_RT,
NEXIUM_DRAW_TRACE_RT_VA, NEXIUM_DRAW_TRACE_SAMPLED_RT, NEXIUM_DRAW_TRACE_START, NEXIUM_DRAW_TRACE_TRIGGER_FILE,
NEXIUM_DRAW_TRACE_WIDTH, NEXIUM_DSET_POOL_RECYCLE, NEXIUM_DSET_REUSE, NEXIUM_DUMMY_VIEW_MEMO,
NEXIUM_DUMP_COMPUTE_SASS, NEXIUM_DUMP_DIR, NEXIUM_DUMP_FS, NEXIUM_DUMP_FS_RT, NEXIUM_DUMP_GS,
NEXIUM_DUMP_SHADERS, NEXIUM_DUMP_SPIRV, NEXIUM_DUMP_VOLUME_TEX, NEXIUM_DUMP_VS, NEXIUM_DUSK_QUAD_DBG,
NEXIUM_DYNARMIC_CACHE_PROFILE, NEXIUM_DYNARMIC_EXACT_RETIRED, NEXIUM_DYNARMIC_INIT_TIMING_CHILD,
NEXIUM_DYNARMIC_KHASH_MAP, NEXIUM_DYNARMIC_NO_FASTMEM, NEXIUM_DYNARMIC_SHARED_PAGE_TABLE,
NEXIUM_EAGER_CLEAR_RESOLVE, NEXIUM_EAGER_SMALL_RT_WRITEBACK, NEXIUM_EAGER_SUBMIT_FENCE,
NEXIUM_ENTRY_BEGIN_EVENTS, NEXIUM_ENTRY_MIRROR, NEXIUM_ENTRY_TRACE, NEXIUM_EXACT_COMPUTE_BARRIER,
NEXIUM_EXIT_GUARD, NEXIUM_EXIT_TRACE, NEXIUM_EXPERIMENTAL_GPU_SCHEDULING, NEXIUM_FAST_EXIT,
NEXIUM_FAST_GPU_TIME, NEXIUM_FASTMEM_ALIAS_TEST_CHILD, NEXIUM_FAULT_CONTEXT, NEXIUM_FENCE_PROFILE,
NEXIUM_FENCE_SIGNAL_FIX, NEXIUM_FERMI_ASYNC_BLIT, NEXIUM_FERMI_LAZY_DRAIN, NEXIUM_FERMI_ORDERED_EXACT,
NEXIUM_FERMI_ORDERED_REGION, NEXIUM_FERMI_RT_SNAPSHOT_LEASE, NEXIUM_FERMI_TRACE_VA, NEXIUM_FFMPEG,
NEXIUM_FONT_SSBO_DBG, NEXIUM_FONT_SSBO_LIMIT, NEXIUM_FONT_TEX_PROBE, NEXIUM_FONT_TEX_PROBE_END,
NEXIUM_FONT_TEX_PROBE_START, NEXIUM_FONT_TEX_PROBE_TIC, NEXIUM_FORCE_GATE, NEXIUM_FORCE_PITCH, NEXIUM_FPS_LOG,
NEXIUM_FRAG_2X, NEXIUM_FRAME_PRESENT_CACHE, NEXIUM_FRAME_QUEUE_TRACE, NEXIUM_FRAME_SLOT_PREWAIT,
NEXIUM_FRAME_SLOT_RETIRE_FIX, NEXIUM_FS_COLOR_ALPHA_ONE, NEXIUM_FS_COLOR_ATTR, NEXIUM_FS_COLOR_LOC,
NEXIUM_FS_COLOR_SCALE, NEXIUM_FS_DEBUG_OUTPUT_LOC, NEXIUM_FS_DEBUG_RT, NEXIUM_FS_DEBUG_TARGET,
NEXIUM_FS_FORCE_OUTPUT_LOC, NEXIUM_FS_FORCE_OUTPUT_VALUE, NEXIUM_FS_FORCE_SAMPLE_LOD, NEXIUM_FS_IR_OCT_NORMAL,
NEXIUM_FS_IR_VALUES, NEXIUM_FS_OFFLOCK_READ_KIB, NEXIUM_FS_QUERY_LOD_SLOT, NEXIUM_FS_SAMPLE_COMPONENT,
NEXIUM_FS_SAMPLE_SLOT, NEXIUM_FS_SOLID, NEXIUM_FS_TEXCOORD_SLOT, NEXIUM_FS_TRACE, NEXIUM_FS_TRACE_FILTER,
NEXIUM_GIT_HASH, NEXIUM_GPFIFO_TRACE, NEXIUM_GPU_ACCURACY, NEXIUM_GPU_MEMORY_PROFILE,
NEXIUM_GPU_METHOD_PROFILE, NEXIUM_GPU_PIPELINE, NEXIUM_GPU_READ_FAIL_VA, NEXIUM_GPU_SAMPLER,
NEXIUM_GPU_SAMPLER_THREAD, NEXIUM_GPU_TIMESTAMPS, NEXIUM_GPU_WATCHDOG, NEXIUM_GRADE_DISCOVER,
NEXIUM_GRADE_DISCOVER_LIMIT, NEXIUM_GRAPHICS_SSBO_CLOBBER_TRACE, NEXIUM_GRAPHICS_SSBO_WATCH,
NEXIUM_GRAPHICS_SSBO_WATCH_LIMIT, NEXIUM_GRAPHICS_SSBO_WRITEBACK, NEXIUM_GRAPHICS_SSBO_WRITEBACK_SYNC,
NEXIUM_GRAPHICS_STORAGE_RESIDENCY, NEXIUM_GRAPHICS_STORAGE_TRACE, NEXIUM_GROUP_TEXTURE_MEMO,
NEXIUM_GUEST_PROBE, NEXIUM_GUEST_PROBE_DUMP, NEXIUM_GUEST_PROBE_MEM, NEXIUM_GUEST_PROBE_POKE,
NEXIUM_GUEST_PROBE_SVC, NEXIUM_GUEST_PROBE_THREAD_SNAPSHOT, NEXIUM_GUI_PROFILE,
NEXIUM_HEARTBEAT_THREAD_SNAPSHOT, NEXIUM_HID_INJECT, NEXIUM_HID_INJECT_EXCLUSIVE, NEXIUM_HID_MOTION_TRACE,
NEXIUM_HID_TRACE, NEXIUM_HOS_PREEMPT_ORDER, NEXIUM_HOS_TIMESLICE, NEXIUM_HOST_VSYNC,
NEXIUM_HOST_WRITE_BACKTRACE, NEXIUM_HOST_WRITE_WATCH, NEXIUM_HOST_WRITE_WATCH_LIMIT,
NEXIUM_HOT_TEXTURE_BINDINGS, NEXIUM_IGBP_DEQUEUE_BLOCKING, NEXIUM_INLINE_GRAPHICS_CLEARS,
NEXIUM_INPUT_CACHE_MB, NEXIUM_INPUT_CACHE_PROFILE, NEXIUM_INPUT_IDLE_KICKS, NEXIUM_INPUT_IDLE_ON_REBUILD,
NEXIUM_INPUT_INVAL_MAX_CANDIDATES, NEXIUM_INPUT_INVAL_MAX_PAGES, NEXIUM_INPUT_MIRROR,
NEXIUM_INPUT_MULTI_SEGMENT, NEXIUM_INPUT_SWEEP_ALL, NEXIUM_INPUT_SWEEP_INCREMENTAL, NEXIUM_INVAL_FAST_REJECT,
NEXIUM_IOCTL_PROFILE, NEXIUM_IPC_TRACE, NEXIUM_IPC_TRACE_FILTER, NEXIUM_IPC_TRACE_LIMIT, NEXIUM_JIT_CACHE_MB,
NEXIUM_JUMBO_DBG, NEXIUM_KC_BARRIER_BACKTRACE, NEXIUM_KC_BARRIER_DISABLE, NEXIUM_KC_BARRIER_TRACE,
NEXIUM_KC_RESOLVE_TRACE, NEXIUM_KEPLER_INLINE_SOFT_FLUSH, NEXIUM_KICK_RATE_PROFILE, NEXIUM_KICK_STAGE_PROFILE,
NEXIUM_KICK_TIMELINE, NEXIUM_KICKOFF_PROFILE, NEXIUM_LEGACY_COLOR_ATTACH, NEXIUM_LEGACY_GFX,
NEXIUM_LEGACY_GUI_UPLOAD, NEXIUM_LEGACY_PRESENT, NEXIUM_LM3_PATH, NEXIUM_LOCKSTEP, NEXIUM_LOCKSTEP_BENIGN,
NEXIUM_LOCKSTEP_DIR, NEXIUM_LOCKSTEP_DYN_RUN, NEXIUM_LOCKSTEP_FASTMEM, NEXIUM_LOCKSTEP_FUZZ_CASES,
NEXIUM_LOCKSTEP_KEEP_REPRO, NEXIUM_LOCKSTEP_MAX_REPORTS, NEXIUM_LOCKSTEP_MULTICORE, NEXIUM_LOCKSTEP_ON_DIVERGE,
NEXIUM_LOCKSTEP_REPLAY, NEXIUM_LOCKSTEP_SAMPLE, NEXIUM_LOCKSTEP_SLICE, NEXIUM_LOCKSTEP_START, NEXIUM_LOG_LEVEL,
NEXIUM_LOG_TRACE_TARGETS, NEXIUM_M3D_PASSIVE_BULK, NEXIUM_MARK_DRAWN_WATCH, NEXIUM_MASK_MRT_FS_TEXTURE,
NEXIUM_MEMO_CENSUS, NEXIUM_MENU_CBUF_DBG, NEXIUM_MENU_DRAW_COLOR_ONLY, NEXIUM_MENU_DRAW_DBG,
NEXIUM_MENU_DRAW_FS, NEXIUM_MENU_DRAW_LIMIT, NEXIUM_MENU_DRAW_NVMAP, NEXIUM_MENU_DRAW_START,
NEXIUM_MIP_UPLOAD_STATS, NEXIUM_MIRROR_MAX_MB, NEXIUM_MIRROR_PRECISE_OBSERVED, NEXIUM_MIRROR_SWEEP_PER_ENTRY,
NEXIUM_MME_BATCH_REFRESH, NEXIUM_MME_FAST_LLE, NEXIUM_MME_FORENSICS, NEXIUM_MME_FULL_CODE, NEXIUM_MME_HLE,
NEXIUM_MME_LLE_PROFILE, NEXIUM_MME_PARAM_TRACE, NEXIUM_MME_SLICE_DISPATCH, NEXIUM_MME_TRACE, NEXIUM_MODE_TRACE,
NEXIUM_MODS_DIR, NEXIUM_MOVIE_DRAW_TRACE, NEXIUM_MOVIE_DRAW_TRACE_ALL, NEXIUM_MOVIE_DRAW_TRACE_ALL_LIMIT,
NEXIUM_MOVIE_DRAW_TRACE_LIMIT, NEXIUM_MOVIE_DRAW_TRACE_START, NEXIUM_MUTEX_SIM_FIRST_SEED,
NEXIUM_MUTEX_SIM_SEEDS, NEXIUM_MUTEX_SIM_STEPS, NEXIUM_MW3D_SYNC_DBG, NEXIUM_NCE, NEXIUM_NIFM_ONLINE,
NEXIUM_NO_ALIAS_CONTENT_TIEBREAK, NEXIUM_NO_BLEND, NEXIUM_NO_BLEND_FS, NEXIUM_NO_BUNDLE_CACHE,
NEXIUM_NO_COMPUTE_CPU, NEXIUM_NO_CULL, NEXIUM_NO_DEPTH, NEXIUM_NO_DEPTH_AS_COLOR, NEXIUM_NO_DEPTH_SELF_SAMPLE,
NEXIUM_NO_DEPTH_TEXTURES, NEXIUM_NO_DMA_BLOCK_STAGE, NEXIUM_NO_DRAW_DERIVED_CACHE, NEXIUM_NO_DUAL_VS,
NEXIUM_NO_F2D_SRC_STAGE, NEXIUM_NO_FASTMEM_ARENA, NEXIUM_NO_FULL_SSBO_CACHE, NEXIUM_NO_GAMEPAD,
NEXIUM_NO_IDLE_SKIP, NEXIUM_NO_INSTANCING, NEXIUM_NO_KIL, NEXIUM_NO_KIL_TEX_ID, NEXIUM_NO_LAYERED_LUT,
NEXIUM_NO_LAZY_COMPUTE, NEXIUM_NO_MONITORED_WAIT, NEXIUM_NO_MWAITX, NEXIUM_NO_PB_CONTINUE_SYNC,
NEXIUM_NO_RT_ALIAS_SYNC, NEXIUM_NO_RT_REGION_SYNC, NEXIUM_NO_RT_RESOLVE, NEXIUM_NO_SEM_ACQUIRE,
NEXIUM_NO_SEMREL_TIMELINE, NEXIUM_NO_SMALL_RT_WB_NVMAPS, NEXIUM_NO_STRUCT_EXIT, NEXIUM_NO_SVC_EXIT,
NEXIUM_NO_TEX_SRGB, NEXIUM_NO_UMWAIT, NEXIUM_NO_VIRTUAL_PRESENT_DMA, NEXIUM_NO_VIRTUAL_RT_DMA,
NEXIUM_NO_WRITE_WATCH, NEXIUM_NULL_PROBE_CONTINUE, NEXIUM_NVDRV_PROFILE, NEXIUM_PATCH_DUMP_DIR,
NEXIUM_PB_ANOMALY_DUMP, NEXIUM_PB_DUMP_WORDS, NEXIUM_PB_FRAME_TRACE, NEXIUM_PB_SMALL_ENTRY_TRACE,
NEXIUM_PC_TRACE, NEXIUM_PC_TRACE_DELAY_SECONDS, NEXIUM_PC_TRACE_INTERVAL_MS, NEXIUM_PC_TRACE_MAX,
NEXIUM_PC_TRACE_READ_REG, NEXIUM_PC_UNTIL, NEXIUM_PC_UNTIL_MAX, NEXIUM_PC_UNTIL_MEM, NEXIUM_PC_UNTIL_STRINGS,
NEXIUM_PC_UNTIL_VIDEO, NEXIUM_PC_UNTIL_VIDEO_MAX, NEXIUM_PIPELINE_BUILD_LOCKED, NEXIUM_PIPELINE_DBG,
NEXIUM_PIPELINE_PREWARM, NEXIUM_PITCH_ORACLE_PAGE, NEXIUM_PITCH_RT_WB_MAX_PIXELS, NEXIUM_PLAIN_BURST,
NEXIUM_PREDICT_RT_BOUNDARY, NEXIUM_PREP_KICKS_IN_FLIGHT, NEXIUM_PREP_PROFILE, NEXIUM_PREP_TEXTURE_REPEAT,
NEXIUM_PREPARED_PACKET_BATCHES, NEXIUM_PRESENT_CPU_ONLY, NEXIUM_PRESENT_DUMP, NEXIUM_PRESENT_DUMP_EVERY,
NEXIUM_PRESENT_INFLIGHT, NEXIUM_PRESENT_KEYS, NEXIUM_PRESENT_PROBE_HEIGHT, NEXIUM_PRESENT_PROBE_NVMAP,
NEXIUM_PRESENT_PROBE_WIDTH, NEXIUM_PRESENT_PROFILE, NEXIUM_PRESENT_RATE_PROFILE, NEXIUM_PRESENT_RELEASE,
NEXIUM_PRESENT_STRICT_CPU, NEXIUM_PRESENT_SUBWINDOW_CROP, NEXIUM_PROBE_SHADE, NEXIUM_PROBE_SHADE_COUNT,
NEXIUM_PROBE_SHADE_DIR, NEXIUM_PROBE_SHADE_EVERY, NEXIUM_PROBE_SHADE_FS, NEXIUM_PROBE_SHADE_VS, NEXIUM_PROFILE,
NEXIUM_PROFILE_IOCTL, NEXIUM_PROFILE_IPC_CMD, NEXIUM_RAW_COUNTER_REPORTS, NEXIUM_RAW_RT_SIZE,
NEXIUM_RAW_RT_TARGET, NEXIUM_READBACK_IDLE_FIX, NEXIUM_RECORD_BIND_DEDUP, NEXIUM_RECORD_STAGE_PROFILE,
NEXIUM_RECORD_STATE_DEDUP, NEXIUM_RECORD_TIMER_GATING, NEXIUM_RECYCLE_DRAW_VECS, NEXIUM_RENDER_DEFERRED_DROP,
NEXIUM_RENDER_ENABLE_SKIP_TRACE, NEXIUM_RENDER_ENABLE_SKIP_TRACE_LIMIT,
NEXIUM_RENDER_ENABLE_SKIP_TRACE_TRIGGER_FILE, NEXIUM_RENDER_ENV_MEMO, NEXIUM_RENDER_FRAME_SLOTS,
NEXIUM_RENDER_GATHER_GRACE_US, NEXIUM_RENDER_GATHER_WAIT_PROFILE, NEXIUM_RENDER_MAX_GROUPS_PER_SUBMISSION,
NEXIUM_RENDER_PENDING_GROUP_BUDGET, NEXIUM_RENDER_PENDING_SNAPSHOT_MIB, NEXIUM_RENDER_PRECISE_GATHER,
NEXIUM_RENDER_PROFILE, NEXIUM_RENDER_QUEUE_DEPTH, NEXIUM_RENDER_TEMPLATE_REPEAT,
NEXIUM_RENDER_TEMPLATE_REPEAT_WAYS, NEXIUM_RENDERDOC_CAPTURE_FRAMES, NEXIUM_RENDERDOC_CAPTURE_PRESENT,
NEXIUM_RENDERDOC_TRIGGER_FILE, NEXIUM_RESIDENT_CBUF, NEXIUM_RESIDENT_CBUF_SPARSE_FILL,
NEXIUM_RESIDENT_CBUF_TRACE, NEXIUM_RESIDENT_INDEX_TRUST, NEXIUM_RESIDENT_VB, NEXIUM_RESIDENT_VB_FORCE_FALLBACK,
NEXIUM_RESIDENT_VB_MB, NEXIUM_RESIDENT_VB_TOUCH_INTERVAL, NEXIUM_RESOLVED_MIP_PROFILE,
NEXIUM_RESOLVED_RT_MIP_MEMO, NEXIUM_RETAINED_SSBO, NEXIUM_RETAINED_SSBO_PROFILE, NEXIUM_RING_TELEMETRY,
NEXIUM_ROMFS_CACHE_MIB, NEXIUM_RT_ALIAS_DBG, NEXIUM_RT_ALIAS_FS, NEXIUM_RT_ALIAS_INDEXED_LOOKUP,
NEXIUM_RT_ALIAS_INDEXED_LOOKUP_PROFILE, NEXIUM_RT_ALIAS_INDEXED_LOOKUP_SHADOW, NEXIUM_RT_ALIAS_LIMIT,
NEXIUM_RT_ALIAS_META_DBG, NEXIUM_RT_ALIAS_RESIZE_SYNC, NEXIUM_RT_ALIAS_SCALE_BLIT,
NEXIUM_RT_ALIAS_SCALE_BLIT_LINEAR, NEXIUM_RT_ALIAS_SYNC_DBG, NEXIUM_RT_ALIAS_UNIQUE, NEXIUM_RT_CACHE_BUDGET_MB,
NEXIUM_RT_CACHE_DUMP, NEXIUM_RT_DUMP, NEXIUM_RT_EVICT_TRACE, NEXIUM_RT_FORMAT_BIND_DBG, NEXIUM_RT_FORMAT_DBG,
NEXIUM_RT_FORMAT_NVMAPS, NEXIUM_RT_INVALIDATE_TRACE, NEXIUM_RT_INVALIDATION_PRELUDE, NEXIUM_RT_METHOD_TRACE,
NEXIUM_RT_MIP_MEMO, NEXIUM_RT_MIP_TRACE, NEXIUM_RT_MIP_UPDATE_IN_PLACE, NEXIUM_RT_PIXELS, NEXIUM_RT_PIXELS_H,
NEXIUM_RT_PIXELS_W, NEXIUM_RT_PREFLIGHT_DBG, NEXIUM_RT_REGION_OFFSET_SYNC, NEXIUM_RT_SMALL_ALLOC_PROFILE,
NEXIUM_RT_STAMP_DBG, NEXIUM_RT_STAMP_END, NEXIUM_RT_STAMP_NVMAPS, NEXIUM_RT_STAMP_START, NEXIUM_RT_STATS,
NEXIUM_RT_STATS_DEPTH, NEXIUM_RT_STATS_DEPTH_VA, NEXIUM_RT_STATS_DIMS, NEXIUM_RT_STATS_KEYS,
NEXIUM_RT_STATS_MAX, NEXIUM_RT_STATS_NVMAPS, NEXIUM_RT_STATS_PERIOD, NEXIUM_RT_STATS_RAW_DIR,
NEXIUM_RT_STATS_START, NEXIUM_RT_STATS_VOLUMES, NEXIUM_RT_WB_DUMP_DIR, NEXIUM_RT_WB_TRACE_TARGET,
NEXIUM_RUMBLE_HID, NEXIUM_RUMBLE_RAW, NEXIUM_RUMBLE_TRACE, NEXIUM_RUSTARMIC_FASTMEM, NEXIUM_RUSTARMIC_LINK,
NEXIUM_RUSTARMIC_MULTIBLOCK, NEXIUM_RUSTARMIC_RWX, NEXIUM_SEMREL_TIMELINE, NEXIUM_SEMREL_VERIFY,
NEXIUM_SHADER_FAIL_SW_FALLBACK, NEXIUM_SHADER_MAP_DBG, NEXIUM_SHADER_MODULE_DBG, NEXIUM_SHADER_PANIC,
NEXIUM_SIGNED_VIEWPORT_NVMAPS, NEXIUM_SINGLECORE, NEXIUM_SKIP_CONST_ATTR, NEXIUM_SKIP_DRAW_VS,
NEXIUM_SKIP_DRAW_VS_FILE, NEXIUM_SKIP_UNUSED_SSBO_DESCRIPTORS, NEXIUM_SMALL_RT_GATE_TRACE,
NEXIUM_SMALL_RT_WB_MAX_PIXELS, NEXIUM_SNAPSHOT_DIR, NEXIUM_SNAPSHOT_EVERY_MS, NEXIUM_SOFT_WRITE_WATCH,
NEXIUM_SPARSE_TEXTURE_DESCRIPTORS, NEXIUM_SPH_MEMO, NEXIUM_SPIN_YIELD, NEXIUM_SPIRV_FTZ, NEXIUM_SPIRV_PHI_DBG,
NEXIUM_SPIRV_SIGNED_ZERO_PRESERVE, NEXIUM_SSBO_DBG, NEXIUM_SSBO_INVAL_FILTER, NEXIUM_SSBO_READ_WATCH,
NEXIUM_SSBO_REFRESH_US, NEXIUM_SSBO_WATCH_CACHE, NEXIUM_SSBO_WATCH_SERIAL, NEXIUM_STREAM_DRAW_LIMIT,
NEXIUM_STREAM_PREPARED, NEXIUM_STREAM_REBAR, NEXIUM_STRICT_COND_RENDER, NEXIUM_STRICT_NULL, NEXIUM_STUCK_DIAG,
NEXIUM_SUBMIT_TRACE, NEXIUM_SVC_TRACE, NEXIUM_SVC_TRACE_SKIP, NEXIUM_SYNC_PREP_THREAD,
NEXIUM_SYNC_RO_MAP_FAKE_OK, NEXIUM_SYNC_SHADERS, NEXIUM_SYNCPT_DEBUG, NEXIUM_SYNCPT_ESCAPE,
NEXIUM_SYNTHETIC_COUNTER_STEP, NEXIUM_TEMPLATE_HANDLE_WATCH, NEXIUM_TEST_ALLOW_NO_WRITE_WATCH,
NEXIUM_TEST_AUTOPRESS_A, NEXIUM_TEST_BASE_DNSP, NEXIUM_TEST_DIRECT_CHILD, NEXIUM_TEST_FALLBACK_CHILD,
NEXIUM_TEST_GPU, NEXIUM_TEST_GS_DUMP, NEXIUM_TEST_UPDATE_DNSP, NEXIUM_TEX_2X, NEXIUM_TEX_AVG,
NEXIUM_TEX_BIND_LOG, NEXIUM_TEX_CACHE_DBG, NEXIUM_TEX_FORCE_LINEAR, NEXIUM_TEX_FORCE_RB_SWAP,
NEXIUM_TEX_FORCE_REFRESH, NEXIUM_TEX_FORCE_REFRESH_VA, NEXIUM_TEX_GEN_GATING, NEXIUM_TEX_LAYER_OVERRIDE,
NEXIUM_TEX_MEMO_BYPASS_VA, NEXIUM_TEX_UV_OVERRIDE, NEXIUM_TEX_V_FLIP_SLOTS, NEXIUM_TEXDBG, NEXIUM_TEXDUMP,
NEXIUM_TEXDUMP_IMG, NEXIUM_TEXDUMP_VA, NEXIUM_TEXLAY_MEMO, NEXIUM_TEXLAY_MEMO_COMBOS, NEXIUM_TEXLAY_MEMO_TRACE,
NEXIUM_TEXTURE_PROBE_INTERVAL, NEXIUM_TEXTURE_UPDATE_IN_PLACE, NEXIUM_TEXTURE_WATCH_MEMO, NEXIUM_TEXTYPE_DBG,
NEXIUM_THREAD_ARG_SCAN, NEXIUM_THREAD_MODEL_FIRST_SEED, NEXIUM_THREAD_MODEL_SEEDS, NEXIUM_THREAD_MODEL_STEPS,
NEXIUM_THREAD_SNAPSHOT_MS, NEXIUM_THREAD_SNAPSHOT_PERIOD, NEXIUM_THREAD_STACK_SCAN, NEXIUM_TIC_CPU_TRACE,
NEXIUM_TIC_CPU_TRACE_SPAN, NEXIUM_TIC_INVALIDATE_CLEAR, NEXIUM_TIC_PLAN_MEMO, NEXIUM_TIC_PLAN_TRACE,
NEXIUM_TIC_POOL_SCAN, NEXIUM_TIC_POOL_SCAN_LIMIT, NEXIUM_TIC_SRGB_LOG, NEXIUM_TIC_VIDEO_BACKING_TRACE,
NEXIUM_TIMING_FORENSICS, NEXIUM_TIMING_FORENSICS_AFTER_SECONDS, NEXIUM_TRACK_GLOBAL_DBG,
NEXIUM_UNKNOWN_METHOD_TRACE, NEXIUM_UNLOCKED, NEXIUM_UNSIGNED_VIEWPORT, NEXIUM_UPLOAD_ARENA,
NEXIUM_UPLOAD_CONTENT_CACHE, NEXIUM_VERTEX_INPUT_TRACE, NEXIUM_VERTEX_INPUT_TRACE_LIMIT,
NEXIUM_VERTEX_STORE_OFFLOAD, NEXIUM_VERTEX_STORE_TEST_SASS, NEXIUM_VIBRATION_TRACE, NEXIUM_VIDEO_DMA_TRACE,
NEXIUM_VIDEO_FFMPEG, NEXIUM_VIDEO_TRACE, NEXIUM_VIEWPORT_TRACE, NEXIUM_VIRTUAL_RT_DMA, NEXIUM_VK_SYNCVAL,
NEXIUM_VK_VALIDATION, NEXIUM_VOLUME_DBG, NEXIUM_VOLUME_FROM_GUEST, NEXIUM_VOLUME_IDENTITY,
NEXIUM_VOLUME_PARTIAL, NEXIUM_VOLUME_PIXELS, NEXIUM_VOLUME_PIXELS_LAYERS, NEXIUM_VOLUME_SRC_RIGHT,
NEXIUM_VOLUME_YFLIP, NEXIUM_VOLUME_ZFLIP, NEXIUM_VPEN_DBG, NEXIUM_VS_CBUF, NEXIUM_VS_TEX_BIND,
NEXIUM_VS_TEX_BIND_FS, NEXIUM_VS_TEX_BIND_LIMIT, NEXIUM_VS_TEX_BIND_STATS, NEXIUM_VS_TEX_STAGE_REMAP,
NEXIUM_VS_Z_REMAP, NEXIUM_VSYNC, NEXIUM_VTX_DBG, NEXIUM_VTX_DBG_ADDR, NEXIUM_VTX_DBG_MIN_VERTS, NEXIUM_WATCH_,
NEXIUM_WATCH_ARM_DELAY_MS, NEXIUM_WATCH_INLINE, NEXIUM_WATCH_PAGE_PROTECT, NEXIUM_WATCH_WRITE_CPU,
NEXIUM_WATCH_WRITE_GPU, NEXIUM_WATCH_WRITE_KEEP, NEXIUM_WATCH_WRITE_LIMIT, NEXIUM_WATCH_WRITE_REGS,
NEXIUM_WATCH_WRITE_VALUE, NEXIUM_WATCH_WRITE_VALUE_MAX, NEXIUM_WATCH_WRITE_VALUE_MIN,
NEXIUM_WATCH_WRITE_VALUE_NE, NEXIUM_WATER_FORENSICS, NEXIUM_WATER_NO_ZTEST, NEXIUM_WIN_CACHE_AFFINITY,
NEXIUM_WIN_CORE0_CPUSET_MASK, NEXIUM_WIN_GPU_SUBMIT_CPUSET_MASK, NEXIUM_WIN_PREP_CPUSET_MASK,
NEXIUM_WRITE_WATCH_MEMO, NEXIUM_X11, NEXIUM_ZERO_DRAW_TRACE, NEXIUM_ZERO_VIEWPORT_HW, NEXIUM_ZETA_DBG
```
