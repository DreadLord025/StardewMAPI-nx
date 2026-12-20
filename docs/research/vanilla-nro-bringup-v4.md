# Vanilla Stardew Valley NRO bring-up v4: NeXium GPU OOM root cause (newlib-heap exhaustion), VMA error hardening, staging cleanup, launcher log tail, constrained-heap split

**Status (2026-12-20): the `VK_ERROR_OUT_OF_DEVICE_MEMORY` at `Characters/Farmer/pants.xnb` is not a GPU/VRAM budget — it is exhaustion of the 768 MB libnx/newlib half of NeXium's 1.5 GiB guest heap. NVK's Horizon backend allocates all device memory with `memalign()` from the newlib heap, and MonoGame's XACT wave-bank import keeps 466.2 MiB of native FAudio copies there too, so the heap is ~740 MB full by the time the 10.5 MB staging upload runs. On real hardware the same split is 1574 + 1570 MB (3.1 GiB heap), i.e. ~830 MB more newlib headroom at the same point — the OOM is NeXium-specific in practice, but hardware confirmation is still pending. mgruntime is now hardened (`patches/monogame-vma-errors.patch`): failed VMA creates log size/usage + `vmaCalculateStatistics`/`vmaGetHeapBudgets` totals and abort cleanly, `VK_CHECK_RESULT` prints the VkResult name + function with newline + `fflush` and aborts (no longer compiled out under `NDEBUG`), and `MGG_Texture_SetData` reclaims completed transfer staging buffers before each upload (`MGVK_CleanupPendingTransfers`, previously only at `Present`/destroy). That staging fix alone gets the 50/50 build past `pants.xnb`, all `Fonts`/`Data`/`Minigames` XNBs and the first presented frame, to a clean OOM at the first swapchain recreation (`vkCreateSwapchainKHR` → `VK_ERROR_OUT_OF_HOST_MEMORY`, NVK `memalign(8,847,360)` fails with 721.5 MB live). A constrained-heap split in `src/native/shared/heap.c` (libnx 2/3 = 1024 MB, mono 1/3 = 512 MB when the heap is ≤ 2 GiB; hardware's 3.1 GiB heap keeps 50/50 = 1574/1570 MB) then carries the vanilla game all the way into its **title-screen render loop** in NeXium (60 Hz, ~660 `mw3d` draws/s, 1,781–4,962 frames presented over 45–100 s, 0 errors/asserts); the title screen itself renders as a uniform dark frame only because NeXium 0.1.0 skips NVK's compute-based texture upload (same limitation as mg-smoke2 rung 2). The launcher's `launcher.log` is now unbuffered (`src/native/shared/io_util.c`), so the complete log tail including fatal lines survives `abort()`/`svcExitProcess`. mg-smoke2 rebuilt with the hardened `libmgruntime.a` still PASSes in NeXium (600 draws, 300 presents, 0 error lines). No game files were added to the repo, no SD card/MTP path was touched, `scripts/stage_aot.sh`, `src/*`, `.sln` were not edited by this task, and no commit/push was made.**

All scratch work is under `C:\Users\DreadLord\AppData\Local\Temp\opencode\bringup-v4\` (workdir copied from `bringup-v3`; `bringup-v3` was only read).

---

## 1. Repository changes

| File | Change |
| --- | --- |
| `native/mgruntime/patches/monogame-vma-errors.patch` | **New** (12,909 B, SHA-256 `a2800c58f49b06d667739580c61e823de502888b9955dee96a4cb12fbd298350`). Applied after `monogame-switch.patch` + `monogame-buffer-sync.patch`. See §3.1. |
| `native/mgruntime/build.sh` | Applies `monogame-vma-errors.patch` (included in `MG_PATCH_HASH`), adds `MGRUNTIME_VMA_TRACE=1` (host → container env, `-DMGRUNTIME_VMA_TRACE=1` on `MGG_Vulkan.cpp`). |
| `native/mgruntime/README.md` | New status bullet, outputs table (new `libmgruntime.a` / `mg-smoke2.nro` sizes+hashes), `MGRUNTIME_VMA_TRACE` row, patch list/layout entry. |
| `src/native/shared/io_util.c` | `io_stdio_to_file()`: `setvbuf(file_log_handle, NULL, _IONBF, 0)` + comment — unbuffered `launcher.log` (complete tail on abrupt exit). |
| `src/native/shared/heap.c` | Constrained-heap split: `newlib_size = (size <= 0x80000000) ? (size * 2) / 3 : size / 2` + comment. NeXium 1.5 GiB → 1024 MB libnx / 512 MB mono; hardware ~3.14 GiB → unchanged 50/50 (1574/1570 MB). |
| `src/native/README.md` | Documents the two `shared/` deltas ("Bring-up v4") and the v4 link result. |
| `docs/research/vanilla-nro-bringup-v4.md` | This file. |

Untouched by this task: `scripts/stage_aot.sh`, `scripts/*`, `src/*`, `StardewMAPI-nx.sln`. (During this task other agents also modified `scripts/stage_aot.sh`, `scripts/stage_patch.sh`, `scripts/README.md` and added `scripts/stage_bake.sh`; those are not part of this work.)

### Build outputs (final clean build: host `bash native/mgruntime/build.sh` → exit 0, warm cache)

| Artifact | Bytes | SHA-256 |
| --- | ---: | --- |
| `native/mgruntime/out/libmgruntime.a` | 10,378,494 | `d5cf996d6ba789ad3babb084a7b1a7d65b9b5cc3bf3c3c2df765a0e00dbc796b` |
| `native/mgruntime/out/libSDL2.a` | 9,493,806 | `b2e6f37eb60037dfbdd7705b080e22a80aeadb8d84782cf32bde87db8fc271a2` (unchanged) |
| `native/mgruntime/out/libFAudio.a` | 1,771,018 | `5ce9607cc69140e201fea22332c5c2e637a9cb698a08920c3b5822165804e88b` (unchanged) |
| `native/mgruntime/out/mg-smoke2.nro` | 77,723,956 | `0cfe5e931c29e65c784a0e737b1cb4254649e4b191aff5c383569c56b0f48379` |
| `native/mgruntime/build/smoke/mg-smoke2.elf` | 122,208,024 (text 42,535,862 / data 740,008 / bss 656,600) | `9ff059923b36077e0f5ae1eceb1aaf946a574574f0cc393a01ca69bdc2ae0fe2` |

Compile warnings: no new warnings from the added code (the remaining `MGG_Vulkan.cpp` warnings are the upstream ones: unused `ToUsage`/`usage`, `memset` on non-trivial structs, sign-compare, and the VMA header's unused debug variables). Launcher/shared compile: 0 warning lines in the link `build.log`.

---

## 2. Root-cause analysis of the `vmaCreateBuffer` OOM

### 2.1 NeXium guest memory budget vs hardware

| | NeXium 0.1.0 (NRO boot) | Real Switch (full-memory / title takeover, mg-smoke hardware log) |
| --- | --- | --- |
| Source of heap size | env `OverrideHeap`: fixed **1.5 GiB** at `0x400000000` (`nexium-kernel/src/boot.rs`: `heap_size: 1536 * 1024 * 1024`; `Mapping heap @ 0x400000000 (size 0x60000000)`; `svcGetInfo type=5 -> 0x60000000`) | `svcGetInfo(InfoType_TotalMemorySize)` − `UsedMemorySize` → ~3.14 GiB |
| Split by `src/native/shared/heap.c` | **768 MB libnx/newlib** (`0x400000000–0x430000000`) + **768 MB mono** (`0x430000000–0x460000000`) | **1574 MB libnx/newlib** + **1570 MB mono** (`monogame-mgruntime-build.md` §6.2 hardware log) |
| `svcSetHeapSize` above it | rejected: `size > kernel.heap_size` → `LimitReached` (`nexium-kernel/src/kernel/svc.rs:3141`); no env/setting to raise it (`nexium.md` §8) | n/a |

`svcGetInfo type=6` (total) is `0x80000000` (2 GiB) for an NRO in NeXium; by NeXium's `used_non_system_memory` formula `type=7` is code region `0x10000000` + stack `0x1000000` + `heap_committed` 0 = `0x11000000` (272 MiB). NVK's `vkGetPhysicalDeviceMemoryProperties` reports a single heap of **1536 MiB** (`DEVICE_LOCAL`) in NeXium (observed with the VMA trace, §2.4). None of these reported numbers constrain `malloc()` in the newlib heap — the 768 MB split does.

### 2.2 Where NVK/VMA device memory actually comes from

- NVK's Horizon backend (`mesa-switch/src/nouveau/horizon/nouveau_horizon_memory.c`, `nouveau_horizon_memory_create`): allocates the backing store with **`memalign(align_B, size_B)` from the process heap (newlib)**, then registers it with `nvMapCreate(map, addr, size_B, …)`; failure after one `bo_cache_trim` retry returns `NOUVEAU_HORIZON_ERROR_OUT_OF_DEVICE_MEMORY`.
- NeXium's nvmap emulation is **metadata only** (`nexium-nvdrv/src/lib.rs`, `nvmap_ioctl` 0x0101 create, 0x0104 alloc, 0x0105 free: stores id/size/address/align, no host allocation), and `nvhost-as-gpu:AllocSpace` / `MapBufferEx` only track GPU VA and CPU-address mappings. The log confirms it: every `nvmap:Alloc addr=0x40…` lies inside the **libnx heap** (`0x400000000–0x430000000`), e.g. the 10.8 MB pants texture image mapped at `cpu_addr=0x4064e0000`.
- Therefore in NeXium **all VMA blocks, texture images, staging buffers, uniform buffers, swapchain scanout images and NVK internal buffers consume the libnx/newlib half of the guest heap**. (On hardware the same `memalign` path also uses the newlib heap — just 1574 MB of it.)

### 2.3 Allocation profile at the original OOM (`pants.xnb`)

Method: a temp-only malloc interposer (`bringup-v4/scripts/diag_malloc_trace.c`, not in the repo) linked via `--wrap=malloc/calloc/realloc/memalign/free` with the v3 AOT set + 50/50 heap + `svc_io_redirect` overlay. It logged every ≥ 64 KiB allocation/failure with caller address (`bringup-v4/boot/nexium-diag-svc.log`).

| Caller (symbolized) | What it is | Count | Bytes live at failure |
| --- | --- | ---: | ---: |
| `MGA_Buffer_InitializeXact` (`native/monogame/faudio/MGA_faudio.cpp:467`) | Native copy of every XACT wave-bank sound (`malloc(length)` + `memcpy`), retained by FAudio for the SoundEffect lifetime | 218 | **466.2 MiB** |
| `nouveau_horizon_memory_create` (NVK) | All GPU memory (VMA blocks + NVK internal + WSI) | 51–52 | **187.9–188.2 MiB** |
| `io_load_file` (`src/native/shared/io_util.c`) | ICU data `icudt77l.dat` | 1 | 30.4 MiB |
| `mono_file_map_fileio` | Mono file-mapped assemblies/metadata | 19 | 13.7 MiB |
| `monoeg_g_calloc` 4.6 MiB, `monoeg_malloc` 1.4 MiB, `MGA_*` 1.4 MiB, `dn_allocator_alloc` 1.0 + 0.9 MiB, `ZSTD_createDCtx_internal` 0.5 MiB, startup 0.1 MiB | Mono/System.Native/zstd/internal | — | ~10 MiB |
| **Total tracked live (≥ 64 KiB)** | | | **739.5 MB of 768 MB** |

Corroboration from the NeXium log (`bringup-v3/boot/nexium-run4-ntramp-flush.log`): the newlib heap break reached `0x42ffb0000`, **0.3 MB below the libnx heap end `0x430000000`** (last `nvmap:Alloc` `addr+size`); 51 `nvmap:Create` = 187.94 MiB total (9×64 KiB, 32×256 KiB, 3×3.75 MiB, 4 MiB, 4.0625 MiB, 3×32 MiB, 1×64 MiB — the 32/64 MB entries are VMA blocks, see §2.4), 0 `nvmap:Free`.

The wave banks (`Content/XACT/Wave Bank.xwb` 460,453,688 B + `Wave Bank(1.4).xwb` 37,258,692 B = 474.7 MiB; 218 sounds) are read by MonoGame's non-streaming `WaveBank` (`reader.ReadBytes(info.FileLength)` per sound → temporary managed `byte[]` in the mono heap), and each `new SoundEffect(...)` calls `MGA_Buffer_InitializeXact`, which `malloc`s and copies the wave data **again** into the newlib heap. That native copy (466.2 MiB) is the single largest newlib consumer and stays live for the whole boot.

**First failure mechanism (v3, reproduced):** `MGG_Texture_SetData` for `Characters/Farmer/pants.xnb` (10,559,488 B RGBA) calls `MGVK_BufferCreate(..., VMA_MEMORY_USAGE_CPU_ONLY)` → `vmaCreateBuffer` → VMA needs a new staging block (`memalign` of 32 MB; VMA's preferred block is 256 MB, first blocks 1/8 = 32 MB) on a heap with ≲ 28 MB free/fragmented → `memalign` returns NULL → NVK `NOUVEAU_HORIZON_ERROR_OUT_OF_DEVICE_MEMORY` → VMA returns `VK_ERROR_OUT_OF_DEVICE_MEMORY` (`0xfffffffe`). With `assert()` compiled out (NDEBUG) and `VK_CHECK_RESULT`'s `fprintf` lacking a newline, the old code continued into `vmaMapMemory(allocator, NULL, …)` → null-deref at offset `0x4c` → SGen assertion / null-pc.

### 2.4 VMA / staging profile after the staging cleanup fix

Method: `MGRUNTIME_VMA_TRACE=1` build (switches off, logs every heap/memory type, `vmaCreateImage`/`vmaCreateBuffer` and every freed staging buffer to stderr) with the svc-log overlay (`bringup-v4/boot/nexium-trace-svc.log`).

- NVK memory properties: `memoryHeap[0] size=1536 MiB flags=0x1` (DEVICE_LOCAL); `memoryType[0] flags=0xb` (DEVICE_LOCAL | HOST_VISIBLE | HOST_CACHED), `memoryType[1] flags=0x7` (DEVICE_LOCAL | HOST_VISIBLE | HOST_COHERENT). VMA `GPU_ONLY` images land in type 0; `CPU_ONLY` staging in type 1; `CPU_TO_GPU` buffers in type 0/1.
- VMA blocks (actual `nvmap:Create` sizes): **32 + 32 + 64 + 32 MB = 160 MB** (memType 0: 32 MB `id=10`, 64 MB `id=22`, 32 MB `id=24`; memType 1: 32 MB `id=12`). These sizes follow VMA's `AllocatePage` rules: `m_PreferredBlockSize` = 256 MB (heap > 1 GiB) shrunk to 1/8 = 32 MB for the first block, `>= size*2` shrinking for later blocks (64 MB for a 32 MB allocation), and halving on failed `vkAllocateMemory` (128 → 64 → 32 MB; see the failed `memalign` sizes below).
- **Textures/images**: 56 `vmaCreateImage` calls = **63.2 MiB** by the first swapchain recreation (4× 2×2 dummy textures, ~5 render targets such as 3× 1280×720 fmt=129 and 1280×720 fmt=37, the ~47 content textures loaded from 73 opened `.xnb` files — 1.28 MiB on disk, largest content texture 1920×1376 10.31 MiB). All of `Content/*.xnb` is 57.19 MiB across 3,550 files, 1,019 of them Texture2D per `xnb-effects-audit.md`.
- **Staging buffers**: 56 `vmaCreateBuffer(CPU_ONLY)` calls = **45.0 MiB cumulatively** (largest 10.08 MiB). Before the fix every one stayed alive until the first `Present` (all 56 pending); with the `SetData` cleanup trace shows `pending=0` and the same block offset reused each time.
- **Per-frame uniform buffers**: 3 × `vmaCreateBuffer size=33554432 usage=0x10 (UNIFORM_BUFFER) vmaUsage=3 (CPU_TO_GPU)` = **96 MiB** — MonoGame's 32 MB per-swapchain-frame uniform buffer (`frame.uniforms`, `MGVK_Buffer_Create(..., 32*1024*1024, true)`), one per frame slot. Together with the 63.2 MiB images this fills the 160 MB VMA blocks.
- NVK internal `nvmap` buffers (outside VMA): 256 KiB × 9 (2.25 MiB), 64 KiB × 10, 4.06 MiB + 4 MiB, plus 3× 3.93 MiB WSI swapchain scanout images (freed at swapchain recreation) → ~30 MiB; total `nvmap:Create` at that point = 28 creates, 3 frees.

### 2.5 The next failure after the staging fix: swapchain recreation OOM

With the staged cleanup in place (still 50/50 heap, trace + malloc tracer, `bringup-v4/boot/nexium-trace-mt.log`):

- The boot passes `Characters/Farmer/pants.xnb`, loads `Fonts/SmallFont`, `tinyFont`, `StringsFromCSFiles`, `Data/Furniture`, `Boots`, `hats`, `Mannequins`, `Trinkets`, `AdditionalWallpaperFlooring`, `Strings/Tools`, `Weapons`, `LooseSprites/PlayerStatusList`, `Data/AudioChanges`, `Minigames/Clouds`, `TitleButtons` and writes `home/.config/StardewValley/startup_preferences` (8,650 B). It presents frame #0/#1 (`ordered present falling back to guest bytes`) and then resizes the swapchain (ZCULL planes for 1920×1080 then 1280×720 in the split run).
- `MGVK_RecreateSwapChain` frees the old scanout images (`nvmap:Free handle=19/20/21`, 3×3,932,160 B = 11.8 MB returned to newlib) and calls `vkCreateSwapchainKHR`, which returns **`VK_ERROR_OUT_OF_HOST_MEMORY` (0xffffffff)** at `MGG_Vulkan.cpp:2097` (`VK_CHECK_RESULT(res)`).
- malloc trace at that instant: tracked live = **721,485,220 B** (max 733.3 MB earlier); before the new scanout images can even create an `nvmap` handle, NVK's `nouveau_horizon_memory_create` fails twice on `memalign(8,847,360)` (initial attempt + retry after `bo_cache_trim`; caller `0x10641dd84`/`0x10641de60`) — an 8.8 MB aligned block no longer exists in the fragmented 768 MB heap (also VMA's block-growth attempts for 128/64/32 MB failed at `06:43:38.774`). No `nvmap:Create` for the new swapchain images follows; the game never recovers.

### 2.6 NeXium-specific vs hardware

- **NeXium-specific**: the same 50/50 split on hardware gives libnx **1574 MB** instead of 768 MB. At the equivalent point hardware has ~740 MB used → **~830 MB headroom** (and the swapchain recreation needs only ~12 MB + structs). The 466 MiB FAudio copy + 160 MB VMA + ~30 MB WSI/NVK + 30 MB ICU + ~25 MB mono/misc fit comfortably in 1574 MB.
- Full-content projection: the remaining ~970 Texture2D XNBs (all RGBA8) add to the 63.2 MiB of images seen so far; Content outside the XACT wave banks is only ~61 MiB on disk, and the 73 XNB files loaded by title-screen time were 1.28 MiB on disk → 63.2 MiB of GPU images (compression ratio ~35× for the big tile sheets), so full content is plausibly a few hundred MB more of GPU memory, not gigabytes. On hardware `466 (FAudio) + 160 (VMA blocks at title screen) + ~65 (WSI/nvmap/NVK internal + ICU + mono maps + misc)` ≈ **0.7 GB of the 1574 MB newlib half** at title-screen time; adding the remaining textures (estimate +0.2–0.4 GB) gives ~**0.9–1.1 GB of 1574 MB** → should fit with ~0.4–0.6 GB headroom, but it is not verified and should be confirmed on hardware (the 2/3 split also gives hardware ~2.1 GB libnx / ~1.05 GB mono if preferred).
- One hardware difference to watch: NVK reports the heap from `os_get_gpu_heap_size(...)`; in NeXium `vkGetPhysicalDeviceMemoryProperties` shows `1536 MiB`, while hardware reports far more than 1 GiB. VMA then uses its `preferredLargeHeapBlockSize` (256 MB) instead of the `heap/8` path, growing blocks via the 1/8-first-block and halving fallbacks (32 → 64 → 128 → 256 MB), which can reserve larger chunks per memory type; the `bo_cache` (default cap 128 MB, max entry 32 MB) also holds freed blocks in the newlib heap. Both are worth watching in a hardware `launcher.log`/heap measurement.

---

## 3. Hardening and fixes

### 3.1 `native/mgruntime/patches/monogame-vma-errors.patch` (`MGG_Vulkan.cpp`)

1. **`#include <stdlib.h>`** for `abort()`; new **`MGVK_ResultName(VkResult)`** returning symbolic names for the common results (`VK_ERROR_OUT_OF_HOST_MEMORY`, `VK_ERROR_OUT_OF_DEVICE_MEMORY`, …).
2. **`VK_CHECK_RESULT`**: now prints `Fatal : VkResult is <hex> (<name>) in <file>:<line> (<func>\n`, calls `fflush(stderr)` and `abort()`. Previously it printed no newline (staying in the line-buffered/block-buffered stream on abort) and `assert(_vkr == VK_SUCCESS)` compiled out under `-DNDEBUG`, so callers continued into NULL allocations.
3. **`MGVK_LogVmaFailure(device, operation, result, sizeBytes, usage)`**: on a failed `vmaCreateBuffer`/`vmaCreateImage`, prints the operation, VkResult + name, requested size (dec/hex) and usage flags, then `vmaCalculateStatistics()` totals (`blocks`, `blockBytes`, `allocations`, `allocationBytes`), per-memory-type stats with non-zero usage, `vkGetPhysicalDeviceMemoryProperties` heap sizes and `vmaGetHeapBudgets()` per-heap stats (`blocks`, `blockBytes`, `usage`, `budget`), then `fflush(stderr)`.
4. **`MGVK_BufferCreate`** now returns `VkResult`, initialises `buffer->buffer`/`allocation` to `VK_NULL_HANDLE` and `dataSize/actualSize = sizeInBytes`, reports failures through `MGVK_LogVmaFailure`, and never sets a dangling allocation. All callers check it and abort with context after logging:
   - `MGG_Buffer_Create`/`MGVK_Buffer_Create` (vertex/index/uniform buffers),
   - `MGG_Texture_SetData` (logs texture dimensions/format/level/dataBytes),
   - `MGG_Texture_GetData` (same).
5. **`mggCreateImage`** checks `vmaCreateImage`, logs VMA failure stats + image parameters (extent/format/mips/layers/usage), flushes and aborts.
6. **Staging memory reclaim**: `MGG_Texture_SetData` calls `MGVK_CleanupPendingTransfers(device)` under `device->transferMutex` before creating its staging buffer, freeing every completed transfer's staging buffer + command buffer + fence. Previously `MGVK_CleanupPendingTransfers` ran only in `MGG_GraphicsDevice_Present` and after `vkDeviceWaitIdle` in `Destroy`, so during a long content load (no `Present` between uploads) every texture's staging buffer stayed alive until the first presented frame. Trace: 56 staging buffers / 45.0 MiB were all live before the fix; now `pending=0` at every upload and VMA reuses the same offset.
7. **Optional trace (`#ifdef MGRUNTIME_VMA_TRACE`)**: dumps memory heaps/types after `vmaCreateAllocator`, each `vmaCreateImage` (dims, format, mips, layers, allocation size/offset/memType), each `vmaCreateBuffer` (size, usage, VmaMemoryUsage, allocation size/offset/memType), each `MGG_Texture_SetData` (texture dims, region, bytes, pending count) and each freed staging buffer in `MGVK_WaitPendingTransfers`/`MGVK_CleanupPendingTransfers`. Off by default; enabled with `MGRUNTIME_VMA_TRACE=1 bash native/mgruntime/build.sh`.

### 3.2 Launcher log flush (`src/native/shared/io_util.c`)

`io_stdio_to_file()` sets `setvbuf(file_log_handle, NULL, _IONBF, 0)` right after `fopen()` (with a comment noting the mono-nx copy delta). The 1 KiB buffered stream previously dropped the last partial block on any exit that does not flush stdio (`__libnx_exit`/`svcExitProcess`, `abort()`, `g_error()`), which hid the failure text on the primary NRO in v3. Verified: `launcher.log` now contains the full log through the final `Fatal : VkResult is …` line (1,868 B on the 50/50 OOM run, 2,039 B on the 2/3 run) instead of a 1,024 B truncated mid-line file. `io_debugf()` already writes through `svcOutputDebugString` (when not svc-redirected) and `printf("%s\n")` (line-buffered → flushed per line), so hard-failure/abort messages reach the svc debug log too.

### 3.3 Constrained-heap split (`src/native/shared/heap.c`)

`newlib_size = (size <= 0x80000000) ? (size * 2) / 3 : size / 2`:

| Guest heap | libnx/newlib | mono | Notes |
| --- | ---: | ---: | --- |
| NeXium `OverrideHeap` 1.5 GiB (`0x60000000`) | **1024 MB** (`0x400000000–0x440000000`) | **512 MB** (`0x440000000–0x460000000`) | Reaches title-screen loop (§4.3); mono heap was sufficient for the entire startup (466 MiB wave-bank import included) |
| Hardware full memory ~3.14 GiB (`> 0x80000000`) | ~1574 MB | ~1570 MB | **Unchanged** from the previously hardware-verified 50/50 layout |

Rationale: the newlib heap hosts all NVK GPU memory + the 466 MiB native XACT copies + ICU; the mono heap only holds managed state (the wave-bank `byte[]` arrays are transient). The threshold keeps hardware behavior identical while fixing constrained heaps (NeXium's 1.5 GiB, applet-sized heaps). Hardware re-test pending.

---

## 4. NeXium verification

All runs: isolated `NEXIUM_DATA_ROOT`, `NEXIUM_DIAG=lite`, `NEXIUM_LOG_LEVEL=debug`, previous `launcher.log`/`ErrorLogs` archived, `%APPDATA%\NeXium\NRO\StardewMAPI-nx.nro` removed before/after, `nexium.exe` killed after the run, no leftover processes. Harness: `bringup-v4/scripts/boot_nexium_v4.ps1`. Workdir: `bringup-v4/work` = v3 `ntrampolines=65536` AOT (71 objects, `Stardew Valley.dll` 46,265/46,288) + v3 patch native-stubs (`pinvoke_stubs.c`), linked with the repo `scripts/stage_link.sh` + the v3 turbo NVK `libvulkan.a` / Vulkan-Headers inputs.

### 4.1 mg-smoke2 regression — PASS

`out/mg-smoke2.nro` (`0cfe5e93…f48379`, built by `bash native/mgruntime/build.sh` with the new `libmgruntime.a`) in a fresh data root (`bringup-v4/nexium-smoke-data`):

- SD log `sdmc/switch/StardewMAPI-nx/mg-smoke2.log` 3,035 B: full trace ending `mg-smoke2: 300 frames drawn, calling Exit()`, `INPUT: summary: no gamepad or keyboard input events observed`, `mg-smoke2: PASSED managed Main end rc=0`, `mg-smoke2: managed Main returned`, `Terminating application`.
- Emulator log (`bringup-v4/boot/nexium-smoke2.log`, 426,665 B): `mw3d draws=600`, `clears=301`, `mw3d`/`fb`: `rb=3 deq=301 q=300 submit=300 drain=300`, `gpfifo_submits=318`, two `shader translated: … all ops covered` lines (SpriteEffect/BasicEffect), `ordered present … `, **0 error lines** (`[ERROR]`, `Fatal :`, `Assertion`, `Unhandled`, `panicked`: none; only the benign `bundle cache loaded: 0 records, 0 failed`).
- Runtime ~12.5 s to `PASSED`.

### 4.2 Hardened build, 50/50 heap: clean OOM message + complete `launcher.log`

NRO: 227,166,460 B, SHA-256 `de45f0bcf4aa8e2c8adc82c4ab070ff67e37cdbd6ae43356d1ef2615b3d021f9` (AOT ntramp + clean `libmgruntime.a` `d5cf996d…` + `io_util.c` fix, `file_io_redirect = sdmc:/stardew/logs/launcher.log` overlay). Run `bringup-v4/boot/nexium-final.log` (420,092 B), `launcher-final.log` (1,868 B; also `prev-launcher-split.log`):

- 0 undefined symbols, 71 AOT modules, 105 weak BCL stubs, `.text` 179,131,231 B, `.mono_aot_method_tables` 1,002,612 B before `.rodata`, `GameRunner__ctor` at `0xe27220`, link `build.log` 19,733 B with **0 warning/error lines**.
- Boot passes the old failure point and much more: `Characters/Farmer/pants.xnb`, `Fonts/SmallFont.xnb`, `Data/Furniture.xnb`, `Minigames/TitleButtons.xnb`, `startup_preferences` (07:07:17–19); 28 `nvmap:Create`, 3 `nvmap:Free`; **0** `null-deref`, `null-pc`, `sgen-alloc` assertion, `Assertion at`; exit through `svcExitProcess x0=0x0 lr=0x1067b0a0c`; `Emulation complete: 24703000000 cycles, 7129 SVCs`.
- `launcher.log` ends (complete, flushed through `abort()`):

```text
[nvk] ZCULL: plane of 65504 bytes for depth 1280x720 (align 1024)
Fatal : VkResult is ffffffff (VK_ERROR_OUT_OF_HOST_MEMORY) in /work/build/src/MonoGame-3.8.6.1/native/monogame/vulkan/MGG_Vulkan.cpp:2097 (MGVK_RecreateSwapChain)
```

(line 2097 is `VK_CHECK_RESULT(res)` after `vkCreateSwapchainKHR` in `MGVK_RecreateSwapChain`; `0xffffffff` = −1 = `VK_ERROR_OUT_OF_HOST_MEMORY`; the clean message replaces v3's unlogged `VkResult is fffffffe` + null-deref + SGen assertion).

### 4.3 Constrained-heap split: title-screen render loop

NRO: final repo state (AOT ntramp + `libmgruntime.a` `d5cf996d…` + `io_util.c` + adaptive `heap.c`), 227,166,460 B, SHA-256 `2a4bc674c11ae5d75b9fdb11ea7b393046034d8557c4817f84c19d7193570a3c`; ELF 361,925,544 B (text 179,131,231 / data 634,680 / bss 3,659,320), 0 undefined, 71 modules, `.text` 0x6800470, link `build.log` 0 warning/error lines.

- First proven with an unconditional 2/3 split NRO (`link-split`, `bbafa598…`, 100 s run, `bringup-v4/boot/nexium-split.log` 3,461,312 B): after `Data/AdditionalLanguages.xnb` (07:12:01, i.e. ~14 s in), the game enters its render loop for the remaining ~83 s: `mw3d draws` 490 on the first counter line (07:12:02.556, includes startup draws) → 55,925 (`+600…+840/s`), `clears` `+120/s`, `[fb] deq=4962 q=4959 submit=4959 drain=4959` (60 Hz presents), **0 error/assert/fault lines**, no `ErrorLogs` directory. Snapshot check (`NEXIUM_SNAPSHOT_DIR`, 1280×720 BMPs over 42 s): frames are a uniform `(5,3,4)` dark colour — the title screen is drawn but its textures are invisible because NeXium 0.1.0 skips NVK's compute-based buffer→image texture upload (`compute-unsupported program=0xed80`, same limitation as mg-smoke2 rung 2; the 600–840 draws/s and present stream show the title screen loop is actually running).
- Final adaptive-split NRO (repo state, 45 s run, `bringup-v4/boot/nexium-final-title.log` 1,512,320 B): `libnx heap 1024 MB` / `mono heap 512 MB` in `launcher.log` (2,039 B); 07:25:30 `Data/AdditionalLanguages.xnb`, then continuous 60 Hz loop: `mw3d draws=20739 (+660/s)`, `clears=3550 (+120/s)`, `deq=1781 q=1778 submit=1778 drain=1778`; **0 errors/asserts/faults**; killed by the harness after 45 s (game was still running).

So in NeXium 0.1.0 the vanilla NRO now boots through `GameRunner..ctor`, content load, first present, swapchain resize and runs the title screen at 60 Hz with the constrained-heap split; the only visible defect (dark title screen) is NeXium's texture-upload compute skip, not a game failure.

---

## 5. Mitigation experiments and results

| # | Experiment | Result |
| --- | --- | --- |
| 1 | v3 baseline 50/50, old mgruntime | OOM at `pants.xnb` staging `vmaCreateBuffer` (`fffffffe`), null-deref, SGen assertion, heap break 0.3 MB below end |
| 2 | Staging cleanup (`MGVK_CleanupPendingTransfers` in `SetData`, permanent patch) 50/50 | **Gets past `pants.xnb`**: all `Fonts`/`Data`/`Minigames` XNBs, `startup_preferences`, first present, swapchain resize; next OOM at `vkCreateSwapchainKHR` (`VK_ERROR_OUT_OF_HOST_MEMORY`; `memalign(8,847,360)` fails at 721.5 MB live). Freed/avoided ~45 MiB of staging in the traced boot; VMA reuses the staging block |
| 3 | Heap split 1024 MB libnx / 512 MB mono (2/3, `heap.c`; adopted for `size <= 2 GiB`) | **Reaches the title-screen render loop** (60 Hz, 1,781–4,962 frames presented, 0 errors, 45–100 s runs); no mono-heap failure with 512 MB |
| 4 | Full-content subset/Content trimming | Not needed (experiment 3 got to the title loop); skipped |
| 5 | Reduce FAudio XACT native copies (466 MiB) | Not changed (MonoGame's `WaveBank`/`MGA_Buffer_InitializeXact` semantics; candidate next step, see §6) |
| 6 | NeXium heap cap / env | None exists: `OverrideHeap` 1.5 GiB is fixed in `nexium-kernel/src/boot.rs`; `svcSetHeapSize` > heap_size fails `LimitReached`; no env/setting (`nexium.md` §8) |

Note: the 128/64/32 MB `memalign` failures at `06:43:31`/`06:43:38` in the malloc trace are VMA's block-growth attempts (preferred 256 MB → 1/8 first-block, then halving fallback on failure), and `8,847,360` is NVK's scanout image allocation for the new 1280×720 swapchain; the `nvmap` handle is only created after `memalign` succeeds, which is why no `nvmap:Create` appears for the failed swapchain images.

---

## 6. Recommended next steps

1. **Hardware validation on 3.1 GB (priority).** Deploy the final NRO (or a build with the 50/50 split first, to validate the unchanged hardware layout) with the staged Content and read `sdmc:/stardew/logs/launcher.log`. Expected: newlib 1574 MB is enough through the title screen (~740 MB used at swapchain recreation, ~830 MB headroom); watch for (a) newlib heap pressure as the remaining ~946 Texture2D XNBs load, (b) VMA 256 MB block growth on hardware's larger reported heap, (c) the FAudio 466 MiB native XACT copies. If hardware newlib runs tight, the 2/3 rule or a 60/40 split can be evaluated.
2. **Reduce the 466 MiB native XACT copy (biggest win for both NeXium and hardware).** `MGA_Buffer_InitializeXact` duplicates the wave-bank data into `malloc`ed buffers while the non-streaming `WaveBank` also reads each sound into managed `byte[]` first. Options: patch MonoGame native/managed (compat DLL) to keep a single copy (e.g. hand FAudio the pinned managed buffer if the managed `SoundEffect` retains it, or use streaming `WaveBank`/`SoundEffect` loading for the large bank), or avoid the native copy for PCM data that FAudio can reference. Removing/mostly removing it frees ~466 MiB of newlib heap (would let even 768 MB newlib run).
3. **Texture memory lifetime / upload path.** (a) `MGG_Texture_SetData` still allocates a fresh staging buffer per upload and frees the previous one only when its fence is signaled; a small ring/pool of persistent staging buffers (or waiting/cleanup before large uploads) would avoid VMA block growth. (b) Check whether Stardew's `GameContentManager`/`ContentManager` disposes transient `Texture2D`s (`Texture2D.Dispose` → `MGG_Texture_Destroy`) — deferred textures (`destroyTextures`) are only freed in `MGVK_DestroyFrameResources` at `Present`; the title screen holds every loaded texture live (63.2 MiB images at that point). (c) The 3 × 32 MB `frame.uniforms` uniform buffers (96 MiB) are large for the actual uniform traffic — consider sizing them from `device->limits.minUniformBufferRange`/actual dynamic uniform usage or sharing one buffer.
4. **VMA allocator sizing.** Consider setting `allocatorInfo.preferredLargeHeapBlockSize` (e.g. 16–32 MB) and/or enabling `VK_EXT_memory_budget` + `VMA_ALLOCATOR_CREATE_EXT_MEMORY_BUDGET_BIT` so VMA can use `vmaGetHeapBudgets`/budget-aware block sizes and report budget in the OOM log; this also bounds hardware's 256 MB block growth.
5. **NeXium.** No way to raise the 1.5 GiB `OverrideHeap` in 0.1.0; for future NeXium versions a larger NRO heap or a working `svcSetHeapSize` above 1.5 GiB would remove the constraint. Also note NeXium's compute-upload skip makes texture-based screens (the title screen) appear uniform dark while the game logic runs; hardware (or a NeXium build with the compute path) is needed for visual verification.
6. **Trampolines (from v3, still open for the default pipeline).** The successful runs here use the retained `ntrampolines=65536` AOT variant (`scripts/run_stage_aot_ntramp.ps1`-style temp AOT); the default `ntrampolines=4096` still aborts after 8 Data XNBs. The AOT-stage owner should add `ntrampolines=<N>` to the pipeline (v3 doc §4.1).
7. **Still ahead (not reached).** Full title-screen/gameplay verification on hardware, `XmlSerializer` save generation / `Expression.Compile` risks (v3 §4.4), effect overlay verification in `CraneGame`, and the remaining 23 skipped `Stardew Valley.dll` methods.

---

## 7. Evidence trail, verification commands and cleanup

| Item | Path / value |
| --- | --- |
| Final hardened `libmgruntime.a` | `native/mgruntime/out/libmgruntime.a`, 10,378,494 B, `d5cf996d…796b` |
| Final `mg-smoke2.nro` / ELF | 77,723,956 B `0cfe5e93…f48379` / 122,208,024 B `9ff05992…0fe2` |
| Clean host build log | `bringup-v4/logs/mgruntime-build-final.log` (`bash native/mgruntime/build.sh` exit 0) |
| mg-smoke2 NeXium run | `bringup-v4/boot/nexium-smoke2.log` (426,665 B), `launcher-smoke2.log` (3,035 B): PASS, 600 `mw3d` draws, 301 clears, 300 queued/presented, 0 error lines |
| Hardened 50/50 NRO | 227,166,460 B `de45f0bc…021f9`; `bringup-v4/boot/nexium-final.log` (420,092 B), `launcher-final.log` / `prev-launcher-split.log` (1,868 B) ending in `Fatal : VkResult is ffffffff (VK_ERROR_OUT_OF_HOST_MEMORY) … MGG_Vulkan.cpp:2097 (MGVK_RecreateSwapChain)` |
| Final adaptive-split NRO | 227,166,460 B `2a4bc674…70a3c`; `bringup-v4/boot/nexium-final-title.log` (1,512,320 B): title-screen loop, 20,739 draws / 3,550 clears / 1,781 presents, 0 errors |
| Split 100 s run + snapshots | `bringup-v4/boot/nexium-split.log` (3,461,312 B; `deq=4962 q=4959`), `bringup-v4/snaps/*.bmp` (uniform `(5,3,4)` frame) |
| VMA trace run | `bringup-v4/boot/nexium-trace-svc.log` (477,770 B), NRO `b646cad7…` (trace build) |
| malloc-trace runs | `bringup-v4/boot/nexium-diag-svc.log` (554,947 B, v3-style pre-fix profile: 466.2 MiB FAudio / 188.2 MiB NVK / 30.4 MiB ICU / 13.7 MiB mono maps / 739.5 MB live), `nexium-trace-mt.log` (680,886 B, post-fix: max live 733.3 MB, swapchain OOM at 721.5 MB live, `memalign-fail 8,847,360`) |
| Scratches | `bringup-v4/{inputs,work,nexium-data,nexium-smoke-data,scripts,logs,boot,snaps,patchwork}`; `scripts/` contains `boot_nexium_v4.ps1`, `run_stage_link.ps1`, `diag_malloc_trace.c` (temp, not in repo), `test_patch.sh`, `symbolize*.sh`, `verify_final.sh`, `make_baseline.sh`, `find_os_get*.sh`, `disasm_*` |
| Analysis scripts | `bringup-v4/{analyze1.py,analyze2.py,analyze_mtrace.py,analyze_mtrace2.py,analyze_trace.py,analyze_timeline.py,analyze_vma_trace.py,content_opened.py,xnb_texture_total.py}` |
| Cleanup | `Get-Process nexium` empty after every harness run; `%APPDATA%\NeXium\NRO\StardewMAPI-nx.nro` and `mg-smoke2.nro` removed after each run (`mg-smoke.nro` was pre-existing from earlier mgruntim runs and was left); no SD card / MTP access; no commit/push; `git status` shows only the files in §1 (plus other agents' `scripts/*` edits) |

Reproduce the NeXium checks:

```powershell
# mg-smoke2 regression (remove %APPDATA%\NeXium\NRO\mg-smoke2.nro before/after)
powershell -File bringup-v4/scripts/boot_nexium_v4.ps1 `
  -Nro C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\native\mgruntime\out\mg-smoke2.nro `
  -Tag smoke2 -DataRoot ...\bringup-v4\nexium-smoke-data -WaitSeconds 45 `
  -LauncherLogRel 'sdmc\switch\StardewMAPI-nx\mg-smoke2.log' -DonePattern 'PASSED managed Main end rc=0'

# vanilla NRO with the retained ntrampolines=65536 AOT + final libs
powershell -File bringup-v4/scripts/run_stage_link.ps1 -Tag final -OutName link-final `
  -PrepareDir /workdir/build/prepare -Plain -Version 0.1.0-bringup-v4
powershell -File bringup-v4/scripts/boot_nexium_v4.ps1 -Nro ...\link-final\StardewMAPI-nx.nro -Tag final-title -WaitSeconds 45 -NoFailPattern
```

(When using the harness from a pipeline, do not pipe its output through `Select-Object -First N`: that terminates the harness before its cleanup/kill steps; redirect to a file or let it finish.)
