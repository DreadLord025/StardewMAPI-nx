# HorizonOC Status Monitor FPS counter: how it works and why our NSP shows no FPS

> **Update 2026-12-28 (v1.1.0, stable): the FPS counter is fixed and verified on hardware.** The final
> publisher (`MGG_SwitchFps.cpp` in `native/mgruntime/patches/monogame-salty-fps.patch`) no longer opens a
> `SaltySD` session at all: SaltyNX Core already maps the 0x1000 shared-memory page (NX-FPS block at offset 4)
> into the game process and never unmaps it, so the publisher scans the process's `MemType_SharedMem` mappings
> for magic `0x465053` and writes FPS / FPSavg / FPSticks / frameNumber / pluginActive directly. Calling
> `svcConnectToNamedPort("SaltySD")` from the game fails with `0x10801` (Kernel/LimitReached) because
> Atmosphère's shared Application resource-limit group grants a single raw kernel session
> (`SessionCountMax = 1`), which SaltyNX Core's injection session consumes; the named-port design described
> below is kept as historical context. Verified on real Switch V2 (HOS 23.6.0): the launcher log prints
> `mg-display: SaltyNX NX-FPS block attached (API=3 Vulkan, mapped block at ... offset 0x4)` and Horizon OC /
> Status Monitor shows the game's FPS (~58-60 in farm gameplay).


Date: 2026-12-21
Author: research subagent (Tier C)
Scope: Horizon OC's status monitor (ppkantorski's `Status-Monitor-Overlay` fork, plus the
older masagrator `Status-Monitor-Overlay` / `Status-Monitor-Deux` lineage), SaltyNX
(sysmodule + injected `Core`/NX-FPS), our launcher/NSP (`0100535444570000`) and the
MonoGame DesktopVK / NVK Vulkan runtime (`native/mgruntime`).
Status: fix implemented on branch `work/fps-counter`; compile + NeXium smoke verified,
**not yet tested on real Switch hardware** (see §8).

---

## 0. TL;DR

* Status Monitor does **not** read FPS from `vi`/`nvdrv`/the display pipeline. It reads the
  `NxFpsSharedBlock` (magic `0x465053` = `"FPS\0"`) out of the **SaltyNX sysmodule's shared
  memory** (named ports `SaltySD`/`InjectServ`). No magic block with `pluginActive` being set
  every frame → no "game running" → FPS shows nothing / `n/d`.
* Normally SaltyNX's injected `Core` fills that block by **patching imported Vulkan/NVN/EGL
  functions** in the game (`SaltySDCore_ReplaceImport("vkQueuePresentKHR", ...)` etc.), which
  requires the game's main NSO to have dynamic symbols/relocations for those functions.
* Our NSP statically links NVK `libvulkan.a` (after `monogame-switch.patch` removed volk/dlopen);
  its linked EXE has **`.dynsym` = 3 null entries, `.dynstr` = 1 byte, `.plt` size 0,
  `DT_RELASZ` = 0** (RELR only). `ReplaceImport` has nothing to patch and
  `FindSymbolBuiltin("vkQueuePresentKHR")` returns 0, so NX-FPS never hooks our present path,
  `pluginActive` stays `false`, and Status Monitor never reports FPS.
* Not the cause: title ID (passes SaltyNX's retail-game filter), NPDM/NACP
  (`allow_debug: true`, `application_type: 1`, services `*` already), applet/application mode
  (installed NSP is an Application), display/present path (NVK `VK_NN_vi_surface` →
  `nwindowQueueBuffer` → VI works; the game is visible).
* Fix: publish the same `NxFpsSharedBlock` from the Vulkan runtime
  (`MGG_SwitchFps.cpp`, hooked after `vkQueuePresentKHR` in `MGG_GraphicsDevice_Present`).
  It connects to SaltyNX's `SaltySD` service exactly like the overlay does, maps the shared
  memory, finds (or allocates through the service) the NX-FPS block and writes
  `FPS`/`FPSavg`/`FPSticks`/`frameNumber`/`pluginActive` from the present cadence. It is
  inert when SaltyNX is not running.

---

## 1. How the FPS counter works

### 1.1 Sources read (2026-12-21)

| Component | Repository / commit | Relevant files |
|---|---|---|
| Horizon OC 2.5.1 release | <https://github.com/Horizon-OC/Horizon-OC/releases/tag/2.5.1> | release note: `horizon-oc-monitor` deprecated, replaced by ppkantorski's `Status-Monitor-Overlay` fork, bundled with hOC |
| Horizon OC status monitor | <https://github.com/ppkantorski/Status-Monitor-Overlay> @ `2b5f616` | `source/Utils.hpp` (`NxFpsSharedBlock`, `CheckIfGameRunning` L1395-1490, `FPSCounter` L2548-2570, reads L2089-2110), `README.md` L53-54 |
| Status Monitor Overlay (old) | <https://github.com/masagrator/Status-Monitor-Overlay> (archived) | `source/Utils.cpp`, `include/Utils.hpp` |
| Status Monitor Deux | <https://github.com/masagrator/Status-Monitor-Deux> @ `23a9711` | `source/Utils.cpp` (`searchSharedMemoryBlock` L272-283, `CheckIfGameRunning` L285-303, reads L494-523, `LoadSharedMemory` L667-694, `CheckPort` L696-717) |
| SaltyNX (sysmodule + Core) | <https://github.com/masagrator/SaltyNX> @ `eb78f4b` (`version.mk` 2.1.5) | `saltysd_proc/source/main.c`, `hijack.c`, `service.c`; `saltysd_core/source/NX-FPS.cpp`, `NX-FPS-Common.hpp`, `api/Vulkan.cpp`, `saltysd_dynamic.c`, `saltysd_ipc.cpp`, `main.c` |
| NX-FPS (original plugin) | <https://github.com/masagrator/NX-FPS> (archived) | README: magic `0x465053`, `FPS` at +4, `FPSavg` at +5, `pluginActive` at +9, `SharedMemory` discovery via `InjectServ`/`SaltySD` |

### 1.2 The data the overlay reads

`NxFpsSharedBlock` (packed, 310 bytes in SaltyNX 1.9.0+, first 174 bytes are the legacy
struct every Status Monitor reads; `static_assert(sizeof==310)` in
`saltysd_core/source/NX-FPS-Common.hpp`, `static_assert(sizeof==174)` in Status Monitor Deux):

| Offset | Size | Field | Meaning |
|---:|---:|---|---|
| 0 | 4 | `MAGIC` | `0x465053` (`"\0FPS"`) |
| 4 | 1 | `FPS` | pushed frames in the last second (PFPS) |
| 5 | 4 | `FPSavg` | `19.2e6 / EMA(frame delta)` (float, unaligned) |
| 9 | 1 | `pluginActive` | set `true` on every presented frame |
| 14 | 1 | `API` | 1 = NVN, 2 = EGL, 3 = Vulkan |
| 15 | 40 | `FPSticks[10]` | last 10 frame deltas in system ticks (19.2 MHz) |
| 55-158 | - | buffer/refresh-rate/display-sync fields | written by FPSLocker/ReverseNX helpers, zero is fine |
| 60 | 48 | `renderCalls[8]` | resolution candidates (optional) |
| 108 | 48 | `viewportCalls[8]` | resolution candidates (optional) |
| 165 | 8 | `frameNumber` | incremented per presented frame |
| 173 | 1 | `expectedSetBuffers` | -1 (not used here) |

How Status Monitor decides that a game is running (both masagrator SMO/SMD and the pp fork):

1. `pmdmntGetApplicationProcessId(&PID)` must succeed (an Application is running — our NSP
   qualifies; it is launched from the home menu as an Application).
2. It maps SaltyNX's shared memory (see 1.3), scans the 0x1000-byte page every 4 bytes for
   `0x465053`, sets every candidate's `pluginActive = false`, waits 100 ms, then expects at
   least one candidate to have `pluginActive == true` again. Only then `GameRunning = true`
   and the FPS/PFPS values are read.
3. FPS display value: `FPSavg_old = 19.2e6 / (sum(FPSticks) / 10)`; if `FPSavg_old` is within
   ±0.25 of the integer `FPS` (PFPS), the integer is shown, otherwise `FPSavg_old`.
   The FPS Counter mode refreshes at the configured rate (31 Hz default).
   HorizonOC's pp fork additionally hides data while the app is out of focus (pdm play events)
   and validates all magic blocks, not only the first one.

### 1.3 How clients reach SaltyNX's shared memory

SaltyNX's `saltysd_proc` (the sysmodule) creates a 0x1000-byte `SharedMemory` at init
(`main.c` L433-435) and serves two named ports in a loop (`main.c` L415-418, L486-494):

* `InjectServ` — liveness ping only (accept + close).
* `SaltySD` — service thread (`service.c`, `serviceThread` L1214+); clients connect with
  `svcConnectToNamedPort("SaltySD")` and send CMIF requests (`SFCI_MAGIC`, command id,
  payload). Commands used for FPS (`handleService` enum, `service.c` L37-68):

| Cmd | Name | Request | Response |
|---:|---|---|---|
| 6 | `CheckIfSharedMemoryAvailable` | `u64 size` | `u64 result`, `u64 offset`; reserves `[offset, offset+size)` in the 0x1000 page (clears `shmem+4..` when this is the first reservation; 4-byte aligns the next offset) |
| 7 | `GetSharedMemoryHandle` | — | handle copy of the shared memory object |
| 0 | `EndSession` | — | ends the session (sysmodule closes it) |

The overlay does: connect → cmd 7 → (optional `GetDisplayRefreshRate`, cmd 10) → cmd 0 →
`shmemLoadRemote(handle, 0x1000, Perm_Rw)` + `shmemMap` (e.g. Status Monitor Deux
`LoadSharedMemory` L683-694). No PID check is done for commands 0/6/7 (only LoadELF/Memcpy/
GetBID/SD commands are restricted to Core's PID, `service.c` L77-81, L157-161, L345-349).

### 1.4 How NX-FPS normally fills the block (injected Core)

* `saltysd_proc` main loop watches for a new highest PID (`main.c` L444-483) and calls
  `hijack_pid(max)` (`hijack.c`). Injection is attempted with `svcDebugActiveProcess(pid)`
  (needs the target NPDM `allow_debug`), reads the `CreateProcess` event and **skips**
  (a) system titles `program_id <= 0x010000000000FFFF`, (b) homebrew-style titles
  `program_id > 0x01FFFFFFFFFFFFFF || (program_id & 0x1F00) != 0`, (c) titles in
  `/SaltySD/exceptions.txt`, (d) `hbloader` title-replacement (hijack.c L168-222).
* For accepted titles it redirects the first thread to `saltysnx_bootstrap.elf`, which asks
  the service (cmd 1 `LoadELF`, PID-restricted) to load `saltysnx_core.elf` into the process
  and jumps into it. Core reserves 1 byte at shared-memory offset 0 (`saltysd_core/source/
  main.c` L558-569), maps the shared memory, then calls `NX_FPS(&_sharedmemory, ...)`.
* `NX_FPS()` (`saltysd_core/source/NX-FPS.cpp`) calls cmd 6 for `sizeof(NxFpsSharedBlock)`
  (310 B), writes `MAGIC = 0x465053` at the returned offset, and installs hooks with
  `SaltySDCore_ReplaceImport(name, hook)` for NVN (`nvnBootstrapLoader`), EGL
  (`eglSwapBuffers`, `eglGetProcAddress`, ...) and Vulkan:
  `vkQueuePresentKHR`, `_ZN11NvSwapchain15QueuePresentKHREP9VkQueue_TPK16VkPresentInfoKHR`,
  `vkGetInstanceProcAddr`, `vkGetDeviceProcAddr`, `vkCreateSwapchainKHR`,
  `vkCmdSetViewport*`, `vkCreateDevice`, ... (`NX-FPS.cpp` L57-78).
* `SaltySDCore_ReplaceImport` → `SaltySDCore_ReplaceModuleImport(base, name, newfunc, ...)`
  (`saltysd_dynamic.c` L188-330) walks the main module's `DT_SYMTAB`/`DT_STRTAB` and
  **`DT_RELA` relocations**, and rewrites the relocation whose symbol name matches. The
  original function pointer is taken from `SaltySDCore_FindSymbolBuiltin(name)` (i.e. the
  symbol must be present in the main module's `.dynsym`). If `DT_RELA` is missing or the
  symbol is not in `.dynsym`, nothing is hooked.
* When the hook runs (`api/Vulkan.cpp` `Common::QueuePresent`): before/after calling the
  original present it calls `NX_FPS_Math::PreFrame()` / `PostFrame()`, which updates
  `FPSticks`, `FPSavg`, `FPS`, `frameNumber`, and sets `pluginActive = true` (PostFrame,
  `NX-FPS-Common.hpp` L232-330). That is exactly what Status Monitor waits for.

---

## 2. Why our NSP shows no FPS

Direct inspection of the linked game EXE used for the installed NSP
(`.../final-builds/vanilla/work/build/link/StardewMAPI-nx.elf`, same link as the NSP build):

```
$ readelf -S -W StardewMAPI-nx.elf | grep -E '\.plt|rela|dynsym|relr'
  [ 3] .plt              PROGBITS   0000000006da5068 6db5068 000000 00  AX
  [ 6] .relr.dyn         RELR       0000000006da6018 6db6018 002c10 08   A
  [ 8] .dynsym           DYNSYM     0000000006da8c40 6db8c40 000048 18   A
  [ 9] .dynstr           STRTAB     0000000006da8c88 6db8c88 000001 00   A
$ readelf --dyn-syms -W StardewMAPI-nx.elf | grep -c vk   # 0 matches
$ readelf -s -W StardewMAPI-nx.elf | grep vkQueuePresentKHR
  ... 000000000690adc0 16 FUNC GLOBAL DEFAULT 1 vkQueuePresentKHR   # local strong symbol
```

* `.dynsym` has 3 null entries (0x48 bytes), `.dynstr` is 1 byte, `.plt` is empty and
  `DT_RELASZ == 0` — the binary only has `.relr.dyn`. There are **no named dynamic
  symbols and no dynamic relocations**, so `SaltySDCore_ReplaceModuleImport` returns at
  `if (rela == NULL || symtab == NULL || strtab == NULL)` before touching anything, and
  `FindSymbolBuiltin("vkQueuePresentKHR")` returns 0 (and would return 0 for every hooked
  name).
* This is a consequence of the Switch Vulkan design in this repo: `native/mgruntime`
  links the loaderless NVK `libvulkan.a` statically and calls all `vk*` entry points
  directly (`patches/monogame-switch.patch` disables volk/dlopen; `SDL_switchvulkan.c`
  uses direct `vkGetInstanceProcAddr`/`vkCreateViSurfaceNN`). Retail NVN/EGL/Vulkan games
  import those functions through their NSO import table, which is what NX-FPS patches.
* Therefore even when SaltyNX injects Core into our process and `NX_FPS()` writes the
  `MAGIC` at its reserved offset, `PostFrame()` never runs: `pluginActive` stays `false`
  (or is never re-set within the overlay's 100 ms window), Status Monitor's
  `CheckIfGameRunning` keeps `GameRunning = false`, and FPS shows nothing / `n/d`.
  The SaltyNX-injected ReverseNX/FPSLocker features likewise have nothing to bind to.

Root cause ruled out on the way:

* **Title ID** `0100535444570000` (`scripts/nsp/npdm.json`): `> 0x010000000000FFFF`,
  `< 0x01FFFFFFFFFFFFFF`, and `(tid & 0x1F00) == 0`, so SaltyNX's hijack filter accepts it
  as a retail-style application.
* **NPDM/NACP** (`scripts/nsp/npdm.json`): `application_type: 1` (Application),
  `debug_flags.allow_debug: true`, full syscall mask through `0x78`, `service_access: ["*"]`
  — SaltyNX can debug it and our process may use `svcConnectToNamedPort`, `svcMapSharedMemory`,
  `svcSendSyncRequest`, etc. Nothing extra is needed in NPDM/NACP.
* **Application vs applet**: installed from the home menu as an Application; `pmdmnt`
  reports it as the application process (same as official games).
* **Display path**: frames are presented through NVK's `VK_NN_vi_surface` WSI on
  `nwindowGetDefault()` → `nwindowQueueBuffer` → VI layer; the game is visible and paced,
  so the problem is not a bypassed presentation path. (And Status Monitor never looks at
  VI/nvdrv for FPS anyway.)
* **Title database/whitelist**: neither Status Monitor nor SaltyNX keeps one for FPS.

---

## 3. Fix options

* **A. Make NX-FPS's import hooks bind** (export dynamic symbols / force NVK calls through
  PLT so `ReplaceImport` finds `vkQueuePresentKHR`, `vkGetInstanceProcAddr`, ... in
  `.dynsym`/`.rela.dyn`). Rejected: requires changing link flags of the 200 MB AOT PIE
  (static PIE with RELR only, custom `switch.ld`/AOT method-table linker scripts, libnx
  `--gc-sections`), would need `-rdynamic`/dynamic-list plus confirming GCC emits
  `R_AARCH64_JUMP_SLOT` relocations for the hooked names and that `ReplaceImport`'s
  addend rewrite is valid for our layout; risk is high and it only helps when SaltyNX's
  Core injection succeeded.
* **B. Publish the NX-FPS block ourselves from the Vulkan present path** (chosen). This is
  the same data contract the overlay reads; it works whether or not SaltyNX's Core was
  injected into the process (if Core created the block we find its `MAGIC`; if not, we
  reserve a block with the service's own command 6), it needs no NPDM/NACP change, does not
  touch frame pacing, and it is a no-op when SaltyNX is not installed.

---

## 4. Implementation (branch `work/fps-counter`)

Files changed/added:

* `native/mgruntime/patches/monogame-salty-fps.patch` (new)
  * `native/monogame/vulkan/MGG_Vulkan.cpp`: declares
    `extern "C" void MGG_SwitchFps_OnPresent(void);` in the `__SWITCH__` branch and calls it
    right after `res = vkQueuePresentKHR(device->queue, &presentInfo);` when
    `res == VK_SUCCESS || res == VK_SUBOPTIMAL_KHR` (inside `MGG_GraphicsDevice_Present`).
  * adds `native/monogame/vulkan/MGG_SwitchFps.cpp` (280 lines, C++17, libnx only).
* `native/mgruntime/build.sh`:
  * adds `monogame-salty-fps.patch` to `MG_PATCH_HASH`, to the patch application list and to
    the log line (applied after the five existing MonoGame patches);
  * adds `-isystem "$DEVKITPRO/libnx/include"` to `MGRUNTIME_FLAGS`;
  * adds `vulkan/MGG_SwitchFps.cpp` to `MGRUNTIME_SRCS`.

`MGG_SwitchFps_OnPresent()` behaviour:

1. **Attach** (lazily, retried at most once per second):
   `svcConnectToNamedPort("SaltySD")` → CMIF cmd 7 `GetSharedMemoryHandle` (handle copy) →
   `shmemLoadRemote` + `shmemMap` 0x1000 `Perm_Rw` → scan the page every 4 bytes for
   `0x465053` and pick the **last** matching block (SaltyNX never clears the magic on game
   exit, so a stale block can linger at a lower offset; the live/current block is the
   highest one). If no magic exists, send cmd 6 `CheckIfSharedMemoryAvailable` with
   `size = 310`, zero the returned offset region, write `MAGIC`, `expectedSetBuffers = -1`.
   Then cmd 0 `EndSession` + close the port; the mapping stays alive for the process
   lifetime. Sets `API = 3` (Vulkan).
2. **Per presented frame** (only `MGG_GraphicsDevice_Present` calls it; no threads, no
   locks): uses `armGetSystemTick()` (19.2 MHz):
   * first frame after attach: starts the 1 s PFPS window counts frame 1, sets
     `pluginActive = 1`, increments `frameNumber`;
   * later frames: `delta = now - prev` (min 1 tick, clamped to 2 s for load hitches);
     first measured delta primes all 10 `FPSticks` slots (so the overlay's 10-sample average
     is valid from the first frame), then `FPSticks[itr] = delta`, `itr = (itr+1) % 10`,
     `frameAvg = (frameAvg*9 + delta)/10`, `FPSavg = 19.2e6 / frameAvg`;
   * PFPS window mirrors NX-FPS: when `now - windowStart > 1 s`,
     `FPS = framesInWindow - 1` (clamped to 255); `windowStart += 1 s` and
     `framesInWindow = 1` (or reset to `now`/0 after a >2 s gap);
   * increments `frameNumber`, sets `pluginActive = 1` every frame.
3. **Inert without SaltyNX**: if the `SaltySD` named port does not exist, `attach()` returns
   `nullptr` and is retried once per second (one failed `svcConnectToNamedPort` per second);
   nothing is written, no threads are created.
4. **IPC compatibility**: the service is built with SaltyNX's old `ipc.h`; our client uses
   libnx 4.x `serviceDispatchImpl`/`cmifMakeRequest`/`cmifParseResponse` which emit the
   identical wire format (`SFCI`/`SFCO` 16-byte CMIF headers, raw payload at +16, HIPC copy
   handles in the special header). Only commands 0/6/7 are used — all allowed for any
   client (same ones the overlay uses).
5. **Cost**: one 4 KB shared-memory mapping, one handle copy, no allocations, a few stores
   per frame in `MGG_GraphicsDevice_Present` (only when a block exists).
6. **Diagnostic log line (`monogame-salty-fps-log.patch`)**: the first successful attach prints
   `mg-display: SaltyNX NX-FPS block attached (API=3 Vulkan)` to the launcher log; when SaltyNX
   is absent the first failure prints `mg-display: SaltyNX NX-FPS not available ...` once.
   `scripts/stage_link.sh` fails the link if the ELF lacks `MGG_SwitchFps_OnPresent` (stale
   `libmgruntime.a`) or, when `patch.json` enables the `switch-osk` pass, `stmapi_show_keyboard`
   (system keyboard), so CLI/GUI builds cannot silently ship without the system FPS hook/OSK.

NPDM/NACP, launcher (`src/native`), SD layout and frame pacing are unchanged.

---

## 5. Build and integration

Rebuild the runtime on branch `work/fps-counter` (Docker image
`stardewmapi-nx-toolchain:20260219-rel3`; SDL2/FAudio are taken from the cached build):

```sh
bash native/mgruntime/build.sh          # restages MonoGame (patch hash changed), rebuilds libmgruntime.a + mg-smoke2.nro
```

The final NSP is built by the packaging agents from the updated `libmgruntime.a`; the
runtime archive in the working tree is gitignored, so copy the rebuilt one (or rebuild in
place) before the game link / NSP build:

```sh
cp "$TEMP/opencode/fps-counter/out/libmgruntime.a" native/mgruntime/out/libmgruntime.a
# then the normal chain: scripts/stage_link.sh ... && scripts/stage_nsp.sh ...
```

`scripts/stage_link.sh` links `native/mgruntime/out/libmgruntime.a` when `MGRUNTIME_LIB_DIR`
points there (same as before); no changes to `stage_link.sh`, `stage_nsp.sh`,
`scripts/nsp/npdm.json` or the launcher are required. `scripts/stage_link.sh` does not need
extra flags: `MGG_SwitchFps.cpp` is compiled into `libmgruntime.a` and its libnx symbols
(`svcConnectToNamedPort`, `svcSendSyncRequest`, `svcCloseHandle`, `shmemLoadRemote`,
`shmemMap`, `shmemUnmap`) resolve from `-lnx` in the final link group.

Outputs kept in scratch `out/` (not committed; the runtime outputs are gitignored and the
NSP builders consume them):

| File | Bytes | SHA-256 |
|---|---:|---|
| `out/libmgruntime.a` | 10,466,784 | `b03dc52c4c23c3441b15f7493c9c3ebca64f476f33611b337bb097a2f1771bc1` |
| `out/mg-smoke2.nro` | 77,736,260 | `d21ca5f96938a421516bab911706605d0fc51e145074acec19580843e9c4be18` |
| `out/monogame-salty-fps.patch` | 11,618 | `94328edf127ec9efcde6204d12974d5322df16dc1e2e66d403b9c04b3db633f5` |

(Previous `libmgruntime.a` for reference: 10,411,160 B; the new archive has 11 objects and
157 exported `MGG_/MGP_/MGM_/MGA_/MGI_` API symbols, same count as before.)

---

## 6. Verification performed

* **Patch apply**: `bash native/mgruntime/build.sh` restaged MonoGame and applied all six
  patches cleanly (`patching file native/monogame/vulkan/MGG_Vulkan.cpp`,
  `patching file native/monogame/vulkan/MGG_SwitchFps.cpp`, 0 rejects/fuzz).
* **Compile, 0 warnings**: `MGG_SwitchFps.cpp.err` is 0 bytes with `-Wall -Wextra
  -Wno-unused-parameter -Wno-missing-field-initializers`; build log has no `warning:` /
  `error:` lines for the build. The `static_assert`s on `sizeof(NxFpsSharedBlock) == 310`
  and all field offsets (0, 4, 5, 9, 14, 15, 165, 173) compile on the target.
* **Symbols**: `MGG_SwitchFps_OnPresent` is defined (`T`) in `MGG_SwitchFps.o` and
  `mg-smoke2.elf`; undefined references are only `memcpy/memset` + libnx
  `svcConnectToNamedPort`, `svcSendSyncRequest`, `svcCloseHandle`, `shmemLoadRemote`,
  `shmemMap`, `shmemUnmap`. `MGG_GraphicsDevice_Present` calls it (call site present in the
  linked ELF).
* **Root-cause check repeated on the linked smoke ELF**: `.dynsym` 0x48 bytes (3 null
  entries), `.plt` size 0, `DT_RELASZ = 0`, only `.relr.dyn` — same as the game ELF, so the
  diagnosis applies to the runtime build as a whole.
* **NeXium 0.1.0 smoke** (Dynarmic backend, `NEXIUM_DATA_ROOT` in scratch, `mg-smoke2.nro`
  = new `d21ca5f9...`): `300 frames drawn`, `PASSED managed Main end rc=0`, clean exit, 0
  error lines (`%TEMP%\opencode\fps-counter\nexium-smoke\nexium-dynarmic2.log`). NeXium has no SaltyNX service,
  so this proves the publisher's absent-SaltyNX path (failed named-port connect, retry, no
  writes) does not disturb rendering or shutdown.
  Note: an earlier run with `-CpuBackend rustarmic` crashed inside NAK (NVK's Rust shader
  compiler) during pipeline creation before the first present (`PC`/`LR` in `nak_rs::*`,
  stack at `0x7fffff630`); the same NRO passes with Dynarmic, so that is a rustarmic
  emulator limitation, not this change.
* **Not verified here**: real Switch + SaltyNX + HorizonOC/Status Monitor (no hardware/SD
  access from this agent). See §7.

---

## 7. Hardware test steps (user, Switch V2 / HOS 23.6.0 / UltraNX 3.1 R4)

1. Rebuild/link the NSP with the updated `libmgruntime.a` (see §5) and install it; keep
   SaltyNX installed (`sdmc:/SaltySD` + `atmosphere/contents/...` from a SaltyNX release,
   e.g. 2.1.x).
2. In the status monitor (HorizonOC's bundled ppkantorski Status Monitor, or Status Monitor
   Overlay/Deux) make sure the FPS element/mode is enabled: Full/Mini mode → `Y` →
   Elements → enable `FPS` (and `PFPS`), or open the `FPS Counter` / `FPS Graph` mode
   directly. Confirm the monitor shows the SaltyNX version in its menu (proves SaltyNX is
   connected to the overlay).
3. Launch our NSP from the home menu (Application). Wait for the game to render frames.
4. Open the overlay (`L` + `D-pad Down` + `R-stick` press for Default Ultrahand/Tesla setup)
   and check the FPS Counter / Game section: expected `~60.0` (handheld/docked at 60 Hz,
   with PFPS 59/60), stable like an official 60 FPS game.
5. Sanity: launch an official game to confirm its FPS still displays; close our NSP and
   confirm the overlay goes back to `n/d` (the app process disappears).
6. If it still shows `n/d`:
   * confirm `sdmc:/SaltySD/flags/disable.flag` does not exist and
     `sdmc:/SaltySD/exceptions.txt` does not list `0100535444570000`;
   * confirm the monitor is the version bundled with the current HorizonOC (FPS requires
     SaltyNX; check the SaltyNX version shown in the monitor menu);
   * check SaltyNX's log (`sdmc:/SaltySD/saltynx.log` or `sdmc:/SaltySD/logs/`) for
     `SaltySD: size: 310` / `NX-FPS` lines — a `size: 310` request from the game process
     means the publisher's attach path ran. The overlay only needs `pluginActive` to be set
     within 100 ms of its probe, i.e. at least one presented frame while the game is
     actively rendering.

---

## 8. Risks / notes

* The publisher relies on SaltyNX's `SaltySD` service ABI (commands 0/6/7 and the
  `NxFpsSharedBlock` layout) as published in SaltyNX 1.9.0+ (2.1.5 read here). Both old
  Status Monitor Overlay and the newer pp fork read the same leading 174 bytes, so the
  layout is compatible with both.
* If SaltyNX later changes `NxFpsSharedBlock` offsets or the service protocol, update
  `MGG_SwitchFps.cpp` (offsets are guarded by `static_assert`s).
* Our dump of `libmgruntime.a`/`mg-smoke2.nro` lives in scratch `out/` only; the branch
  contains source + build-script changes so `bash native/mgruntime/build.sh` reproduces it.
