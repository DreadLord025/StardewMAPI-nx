# Render path: frame-gap accounting, native pacing profiler, on-disk pipeline cache and present knobs

Date: 2026-12-26
Author: `wt-fps-render` subagent (branch `feat/fps-render`, from `main` `ce76313`)
Scope: generic, low-risk render-path work for the ~50 FPS / 19.9 ms in-game problem measured on bp40
(28-mod pack): `native/mgruntime` Vulkan runtime, `MonoGame.Framework` compat layer and the opt-in
`fps-profile` GamePatcher pass. Complements [`fps-optimization-research.md`](fps-optimization-research.md)
on main (priorities 1-3 and 8) and [`fps-hotpaths.md`](fps-hotpaths.md) /
[`fps-hotpaths-phase2.md`](fps-hotpaths-phase2.md) (the profilers and phase-1/2 hot-path patches).

Status: implemented, built and host-tested; **no console run by this agent** (the coordinator does the
hardware A/B with the artifacts listed in §6). No game logic, save data or mod-specific code was touched.

> **Integrated on `feat/perf-integrate`** (see [`fps-integration.md`](fps-integration.md)): the native
> profiler patch was rebased onto `monogame-hotpath-perf.patch` v2 — `MGG_Profile.{h,cpp}` is now always
> compiled into `libmgruntime.a` and runtime-gated by `MGRUNTIME_PROFILE` (or the SD flag file
> `/switch/StardewMAPI-nx/mgruntime-profile.flag`); the line keeps v2's `cpu` and `max` timer sections and
> appends `| pacing intervalMax=..us slow20=.. slow30=.. slow40=.. acquire=.. prepare=.. presentAll=..us
> pipeUs=.. pipeMaxUs=..` after `max`. Managed `fps-profile` is v3 from [`fps-cpu-gc-threading.md`](fps-cpu-gc-threading.md):
> `gap` = end of `Game1.Draw` (after `Frame()`) to the next `Game1.Update` entry (mean per frame on the
> average line, worst single gap on the max line), `runner.upd`/`runner.draw` slots, `updCalls` at the end
> of the average line (`... allocDelta=..kB updCalls=..`), `gcDelta` at the end of the max line; the
> `avg - update - draw` formulas in the text below describe the earlier v2 gap slot and are superseded.
> The built artifacts and hashes are in `fps-integration.md` §3.

---

## 0. TL;DR

* **The next measurement is the point.** Baseline bp40 steady farm windows: `avg=19.5 ms`, `update=5.6 ms/frame`,
  `draw=4.9 ms/frame`, `max frame=33-43 ms` while `max update=5.5-7.2 ms` and `max draw=5.0-5.9 ms`; the loading
  screen (CPU work 12.1 ms/frame, tiny draw work) also averages ~20.9 ms/frame. So **~9 ms/frame is spent outside
  `Game1.Update`/`Game1.Draw`**, in both scenes, and the 33-43 ms worst frames are vblank multiples.
* **Implemented in this branch**
  1. **Native `mg-profile:` pacing section + profiler fixes** (`native/mgruntime/patches/monogame-profile-pacing.patch`):
     `interval`, `intervalMax`, `slow20/slow30/slow40` (frame intervals >= 20/30/40 ms), `acquire`
     (`vkAcquireNextImageKHR`), `prepare` (`MGVK_PrepareFrame`), `presentAll` (whole `Present` up to
     `vkQueuePresentKHR`), `pipeUs`/`pipeMaxUs` (`vkCreateGraphicsPipelines` time), plus the argument-shift fix
     (`flush = T2-T1`, `submit = T3-T2`, `present = T4-T3`; previously `flush` reported flush+submit and
     `submit` reported present, `present` was always 0). **Build-time only**: normal builds compile all profiler
     macros out (zero overhead); turn it on with `MGRUNTIME_PROFILE=1 bash native/mgruntime/build.sh`.
  2. **On-disk `VkPipelineCache`** (same patch): MonoGame only kept an in-memory cache, so every launch re-ran
     NAK's SPIR-V -> SM50 compile (7-60 ms per pipeline on NVK/Switch) when a blend/effect/target state was first
     used. The cache blob is now persisted (`sdmc:/switch/StardewMAPI-nx/vk_pipeline_cache.bin` by default on
     Switch, `MGRUNTIME_PIPELINE_CACHE=<path>|0`), validated by a header (magic/version/vendor/device/driver/
     `pipelineCacheUUID`) so driver updates invalidate it, saved atomically (temp + rename, throttled) only after
     new pipelines were compiled, loaded as `initialData` with an empty-cache fallback, and Mesa's duplicate
     on-disk shader cache is disabled (`MESA_SHADER_CACHE_DISABLE=1`, unless already set) while it is active.
  3. **Present/pacing runtime A/B knobs** (same patch, defaults unchanged): `MGRUNTIME_PRESENT_MODE=fifo|immediate|mailbox`
     and `MGRUNTIME_SWAPCHAIN_IMAGES=N` read from the environment, i.e. settable from the SD card's
     `aot_config.ini` `[mono] env = ...` line **without rebuilding anything**; the swapchain creation now logs the
     chosen/offered present modes and image count (`mg-display: native swapchain presentMode=... supported=... images=...`).
  4. **`fps-profile` gap accounting** (`FpsProfilePass`, opt-in `--fps-profile`): new per-frame `gap` slot
     (frame period minus the `Game1.Update` and `Game1.Draw` bodies accumulated between two `Frame()` calls) and
     `updCalls` (number of `Game1.Update` calls per window: `updCalls > frames` exposes fixed-timestep catch-up
     double updates). Printed as `... allocDelta=..kB gap=..us updCalls=..` (average line) and
     `... tf.upd=..us gap=..us` (max line = worst single-frame gap).
  5. `native/mgruntime/build.sh` now defaults to the available `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`
     image (the old `-v9023` default is not present locally).
* **Not changed**: present mode and image count defaults (no behaviour change without env), frame pacing logic in
  `Game.Tick`, `SpriteBatch` equal-depth tie-break order (observable, research says do not do it blindly), xTile
  static geometry cache (larger GamePatcher/xTile job, still the main follow-up for `world`/`tile` CPU), managed
  per-flush compat micro-opts (measured budget too small without hardware `mg-profile` draw counts).
* **How to decide next**: run the profile `libmgruntime.a` (artifact in §6) with `--fps-profile` build and read
  `mg-profile:` + `fps-profile:`/`fps-profile-max:` lines as in §4. If `acquire`/`presentAll`/`prepare` are small
  and `wait` is small, the ~9 ms is CPU outside Update/Draw (fixed-step spin + SMAPI/mod handlers + logging); if
  `acquire` or `present` is ~8-9 ms, it is FIFO/vblank blocking and the IMMEDIATE + fixed-step pacer A/B (one
  `aot_config.ini` edit) is the direct test; `pipeUs/pipeMaxUs > 0` in steady play means pipeline-compile hitches
  (the persistent cache should remove them on the 2nd launch).

---

## 1. What the hardware logs already say

From `%TEMP%\opencode\fpslogs2\launcher-20261226-100503.log` (bp40; recomputed with PowerShell):

| Region | frames | avg | update/frame | draw/frame | max frame | max update | max draw |
|---|---:|---:|---:|---:|---:|---:|---:|
| title (steady) | 60-61 | 16.66 ms | ~0.2 ms | ~0.8 ms | - | - | - |
| loading screen (`upd.loc2` dominated) | 48 | 20.87 ms | 9.33 ms | 2.82 ms | 291 ms (load hitch) | 14.8 ms | 12.4 ms |
| farm steady, last 3 windows | 50-52 | 19.49-20.02 ms | 5.56-5.73 ms | 4.90-5.17 ms | 33.3-42.9 ms | 5.5-7.2 ms | 5.0-5.9 ms |

Facts used for the design:

* `Update + Draw` is 10.4-12.1 ms/frame in both slow scenes, yet both sit at `work + ~9 ms`; the title screen
  (work ~1 ms) hits the 16.67 ms fixed timestep exactly. So the gap is not proportional to game work.
* `fps-profile` slot values are **window totals** in microseconds (divide by `frames` for a per-frame mean);
  `avg` is the mean `Frame()` interval. The phase-1 doc's "per frame" wording was wrong; `hw2-fps-load-analysis.md`
  already used window totals. The pass docs/help were corrected while adding `gap`.
* The deployed bp40 build has no native profiler, so there is no measurement yet of `vkQueueSubmit` /
  `vkQueuePresentKHR` / `vkAcquireNextImageKHR` / `MGVK_PrepareFrame` / `vkCreateGraphicsPipelines` time.
* `Game.Tick()` on the Native platform is a **busy-spin** to `TargetElapsedTime = 16.6667 ms` (`IsFixedTimeStep=true`,
  `SynchronizeWithVerticalRetrace=true` set in `GameRunner.Initialize`; no `Thread.Sleep` branch for `NATIVE`). So
  100 % core-0 usage in the logs does not tell busy work from spin.
* SMAPI wraps `Game1.Update` (`SCore.OnPlayerInstanceUpdating` -> `runUpdate()`): the `UpdateTicking`/`UpdateTicked`
  mod event handlers and SMAPI's per-tick input/loader work run **outside** the timed `Game1.Update` body, i.e.
  they land in the gap (on the loading screen only the unvalidated SMAPI events run).
* `MGG_GraphicsDevice_Present` does: `vkEndCommandBuffer` -> deferred mapped flush -> `vkQueueSubmit` ->
  `vkQueuePresentKHR` -> `MGG_SwitchFps_OnPresent` -> cleanup transfers -> rotate buffers -> `++frame` ->
  `MGVK_PrepareFrame` (wait fence of the slot used 3 frames ago, `vkAcquireNextImageKHR(UINT64_MAX)`,
  `MGVK_ProcessDescriptorCaches`, `MGVK_DestroyFrameResources`, reset/begin command buffer).
* First profiler patch bug found while reading `MGG_Vulkan.cpp`: `MGG_Profile_Present(profT1 - profT0,
  profT3 - profT2, profT4 - profT3, 0)` passed the wrong intervals. Fixed in this branch.

---

## 2. Implemented changes

### 2.1 `native/mgruntime/patches/monogame-profile-pacing.patch` (new, 29,549 B)

Applied last in `native/mgruntime/build.sh` (after `monogame-vorbis-and-depth-clear.patch`); touches
`native/monogame/vulkan/MGG_Vulkan.cpp`, `MGG_Profile.h`, `MGG_Profile.cpp`.

**Profiler (`-DMGRUNTIME_PROFILE=1` builds only).** New line format (existing fields kept, one section appended):

```
mg-profile: frames=52 interval=19487us | cpu endCB=7 flush=103 submit=95 present=0 wait=2us | draws=... bindVB=... ... | mappedWrites=... mappedFlushes=... discards=... bufCreates=... | passes=... clears=... setTargets=... viewports=... scissors=... pipeCreate=0 | texUp=0 texBytes=0 | pacing intervalMax=42878us slow20=0 slow30=2 slow40=0 acquire=8123 prepare=8150 presentAll=905us pipeUs=0 pipeMaxUs=0
```

| Field | Meaning (per frame average in the window unless noted) |
|---|---|
| `cpu endCB`, `flush`, `submit`, `present`, `wait` | µs in `vkEndCommandBuffer`, `MGVK_FlushPendingBufferWrites`, `vkQueueSubmit`, `vkQueuePresentKHR`, `vkWaitForFences`. `flush`/`submit` now report their own intervals (previously shifted). |
| `pacing intervalMax` | longest interval between two `Present` profile points in the window (µs) = worst frame period incl. everything between presents. |
| `pacing slow20/slow30/slow40` | number of frames in the window whose interval was >= 20 / 30 / 40 ms. On a 60 Hz panel `slow30`/`slow40` count missed-vblank doubles. |
| `pacing acquire` | µs in `vkAcquireNextImageKHR` (inside `MGVK_TryAcquireSwap`). A FIFO swapchain blocks here until an image is free. |
| `pacing prepare` | µs in `MGVK_PrepareFrame`: fence wait + acquire + descriptor-cache housekeeping + frame-resource destroy + command-buffer reset/begin. |
| `pacing presentAll` | µs from `MGG_GraphicsDevice_Present` entry to the profile point (covers end-command-buffer, flush, `vkQueueSubmit`, `vkQueuePresentKHR`). |
| `pipeUs` / `pipeMaxUs` | total and worst single `vkCreateGraphicsPipelines` time in the window (µs); `pipeCreate` is the count. |
| `pipeCreate` | number of `vkCreateGraphicsPipelines` calls (existed before). |

For reference, definitions of the older counters remain in `fps-hotpaths.md` §5.2. **How to turn the profiler on
and off**: it is a build-time switch only — `MGRUNTIME_PROFILE=1 bash native/mgruntime/build.sh` (host or
container); normal builds pass no `-DMGRUNTIME_PROFILE` and every `MGP_PROF_*` macro expands to nothing, so there
is zero runtime overhead in release `libmgruntime.a`. A profile build prints one line per second to stdout
(launcher log) and mirrors it with `svcOutputDebugString` (NeXium/nxlink).

**On-disk `VkPipelineCache`** (default on for `__SWITCH__`, opt-in on desktop):

* `MGG_GraphicsSystem_Create` decides once whether persistence is active (env `MGRUNTIME_PIPELINE_CACHE`: unset ->
  `sdmc:/switch/StardewMAPI-nx/vk_pipeline_cache.bin` on Switch, disabled elsewhere; `<path>` -> that path;
  `0|off|false` -> disabled) and, if active, sets `MESA_SHADER_CACHE_DISABLE=1` with overwrite 0 **before** the
  instance/device is created (so Mesa/NVK does not keep a second on-disk shader cache with the same NAK output).
* `MGG_GraphicsDevice_Create` loads the file (`MGVK_PreparePipelineCache`): header
  `{magic "STMP", version 1, vendorID, deviceID, driverVersion, pipelineCacheUUID[16]}` + raw cache blob
  (up to 64 MiB). Mismatching header/UUID or a truncated file is discarded with a log line; a valid blob is passed
  as `VkPipelineCacheCreateInfo::pInitialData`; if the driver rejects it, the code retries with an empty cache.
* `MGVK_CreatePipeline` marks the cache dirty after a successful `vkCreateGraphicsPipelines`.
  `MGVK_SavePipelineCache` runs at the end of `Present` only while dirty and at most once every 2 s, and with
  `force=true` in `MGG_GraphicsDevice_Destroy`. Write path: temp file `*.tmp` -> `rename`; if rename over an
  existing file fails (some FAT/devoptab paths), remove target + rename; last resort direct overwrite.
* Log lines: `mg-display: native pipeline cache loaded=N bytes path=...` /
  `mg-display: native pipeline cache not found path=... (will be created)` /
  `mg-display: native pipeline cache stale/incompatible path=... (discarded)` /
  `mg-display: native pipeline cache seed rejected (VkResult X), using empty cache` /
  `mg-display: native pipeline cache saved=N bytes ok=1 path=...`.
* Header validation means a Mesa/NVK update (new `pipelineCacheUUID`/driverVersion) automatically invalidates old
  blobs; the cache contains only NAK's compiled shader/pipeline binaries, no game data.

**Present / swapchain knobs and log.** During `MGVK_RecreateSwapChain`:

* present modes offered by the surface are collected (`fifo`, `fifo_relaxed`, `mailbox`, `immediate`); the default
  selection is unchanged (FIFO, or IMMEDIATE when `syncInterval == 0` and offered);
* `MGRUNTIME_PRESENT_MODE=fifo|immediate|mailbox` overrides it; unsupported requests fall back to FIFO;
* `MGRUNTIME_SWAPCHAIN_IMAGES=N` overrides the requested `minImageCount` (clamped to surface min/max limits);
* one log line per swapchain creation:
  `mg-display: native swapchain presentMode=fifo(2) requested=default supported=fifo,immediate images=3 minImageCount=3 syncInterval=1`.

On the Switch WSI (Mesa `wsi_common_switch`) only FIFO and IMMEDIATE are offered (see
`fps-optimization-research.md` §3.1); `mailbox` is accepted as a knob for other drivers/experiments.

### 2.2 `FpsProfilePass` (`src/StardewMAPI.Nx.GamePatcher/Patching/Passes/FpsProfilePass.cs`)

* 21-slot helper (`acc/beg/max = new long[21]`): the 20 existing slots plus slot 20 `gap`.
* `End(0)` accumulates `workUpd += elapsed` and `updCalls++`; `End(1)` accumulates `workDraw += elapsed`.
  `Frame()` computes `gap = delta - workUpd - workDraw`, adds it to `acc[20]` and keeps the max in `max[20]`,
  then zeroes both accumulators. Multiple `Update` calls between two frames are therefore all subtracted from the
  gap and counted in `updCalls`.
* Output: average line ends with ` allocDelta=<n>kB gap=<us>us updCalls=<n>`; max line ends with
  ` gap=<us>us` (worst single-frame gap in the window). Existing fields and their order are unchanged.
* `updCalls > frames` in a window means the fixed-timestep catch-up loop ran two `Game1.Update` calls for one
  `Game1.Draw` (a research-§3.2 hypothesis-2 discriminator).
* XML docs, pass description/detail, CLI `--help`, `GamePatchCatalog`, `GamePatcherApplyOptions` and
  `scripts/stage_patch.sh` text updated; the wrong "averages per frame" wording for slot values was corrected
  (slot values are window totals; `avg` is the mean frame period).
* Tests (`tests/StardewMAPI.Nx.GamePatcher.Tests/FpsProfilePassTests.cs`): regexes include `gap=` /
  `updCalls=`; the executed-helper test asserts `gap == frames*avg - update - draw` within rounding,
  `gap > 100 ms` for the synthetic idle loop, `updCalls == frames`, and max-line format `... tf.upd=..us gap=..us`.

### 2.3 `native/mgruntime/build.sh`

* new patch in the hash list, apply sequence and echo line;
* default toolchain image `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` (was the removed `-v9023`);
* header documents the profiler, the new runtime env knobs and the patch list.

---

## 3. Verification performed (host)

| Check | Result |
|---|---|
| `MGRUNTIME_BUILD_SMOKE=0 bash native/mgruntime/build.sh` (default image, clean re-stage) | **PASS**, 12 sources, `out/libmgruntime.a` **10,719,654 B**, sha256 `55a5d0d919fb6b413c443e7ad4c9a1a709fb16972312ff30a2d6ad6ae30b1646`, 159 exported API symbols, no new warnings beyond the pre-existing VMA/switch warnings |
| `MGRUNTIME_PROFILE=1 MGRUNTIME_BUILD_SMOKE=0 bash native/mgruntime/build.sh` | **PASS**, `out/libmgruntime-profile.a` **10,767,966 B**, sha256 `8fab5b56e7ac0aed85c3c1e252c05d55aeb848d944dcd37cc91b7c0ef4b07aef`, 164 exported symbols (+5 `MGG_Profile_*`), `MGG_Profile.cpp` compiled with the new pacing section |
| `mg-smoke2.nro` rebuild: `MGRUNTIME_PROFILE=1 MGRUNTIME_BUILD_SMOKE=1 MGRUNTIME_TOOLCHAIN_IMAGE=stardewmapi-nx-toolchain:20260219-rel3 bash native/mgruntime/build.sh` | **PASS**, `out/mg-smoke2.nro` 77,744,452 B, sha256 `934782579208282dc09b70370666f2dc3e331c13959d79fbb06ffa963351c503`; **NeXium run PASS** (see §3.1) |
| `MONOGAME_COMPAT_CLEAN_SRC=1 bash native/monogame-compat/build.sh` (unchanged compat, baseline check) | **PASS**, `out/MonoGame.Framework.dll` 791,040 B, sha256 `12646f67d18183d18299f624f210ddb0fd2e2af1f67b3315898d0269a4144be3` (this worktree path) |
| `dotnet build StardewMAPI-nx.sln -c Release` | **PASS**, 0 warnings, 0 errors |
| `dotnet test tests/StardewMAPI.Nx.GamePatcher.Tests -c Release` | **205/205 pass** (incl. the updated `FpsProfilePassTests`) |
| `GamePatcher.Cli apply --pass fps-profile` on real `Stardew Valley.dll` 1.6.15.24356 | **Applied**, 15/15 methods + 5 wrappers, `verified=True`, output 5,402,624 B sha256 `aa7edf2f931af1fa6e73eed54f93188743970e4fc8876eac690f268531c9ee9b`; `ilspycmd -t StardewMAPI.Nx.Diagnostics.FpsProfile` shows `workUpd/workDraw/updCalls`, `gap = delta - workUpd - workDraw`, `gap=`/`updCalls=` appended to the lines, counters reset in `Print` |
| Full solution test run `dotnet test StardewMAPI-nx.sln -c Release --no-build` | **PASS**, 15 test assemblies, **1695 passed, 0 failed, 0 skipped** (incl. `GamePatcher.Tests` 205/205) |

### 3.1 Smoke NRO in NeXium.0 (profile build)

`smoke/build_smoke.sh` expects the mono-nx SDK layout of the `:20260219-rel3` image (`Mono.Linker/Debug/net9.0/illink.dll`);
the net10 image ships `Mono.Linker/Release/net10.0/illink.dll`, so the smoke NRO build fails there with
`missing input: .../Debug/net9.0/illink.dll`. The smoke NRO was therefore built with `:20260219-rel3`
(`libmgruntime.a` and the Stardew NSP chain only need the compiler, which exists in the net10 image; see §3).

NeXium run of the rebuilt `mg-smoke2.nro` (profile lib, default 3-image FIFO swapchain, 300 frames, `PASSED managed Main end rc=0`):

```
# first launch (no cache file yet):
mg-display: native pipeline cache not found path=sdmc:/switch/StardewMAPI-nx/vk_pipeline_cache.bin (will be created)
mg-display: native swapchain presentMode=fifo(2) requested=default supported=fifo,immediate images=3 minImageCount=3 syncInterval=1
mg-display: native pipeline cache saved=13486 bytes ok=1 path=sdmc:/switch/StardewMAPI-nx/vk_pipeline_cache.bin
mg-profile: frames=60 interval=16858us | cpu endCB=10 flush=14 submit=97 present=158 wait=2us | draws=120 ... pipeCreate=6 ... | pacing intervalMax=40792us slow20=2 slow30=2 slow40=1 acquire=946 prepare=1481 presentAll=312us pipeUs=108281 pipeMaxUs=102649
mg-profile: frames=61 interval=16663us | ... pipeCreate=0 ... | pacing intervalMax=17617us slow20=0 slow30=0 slow40=0 acquire=21 prepare=39 presentAll=174us pipeUs=0 pipeMaxUs=0
# second launch (cache file present):
mg-display: native pipeline cache loaded=13486 bytes path=sdmc:/switch/StardewMAPI-nx/vk_pipeline_cache.bin
mg-profile: frames=61 ... pipeCreate=6 ... | pacing ... acquire=820 prepare=974 presentAll=301us pipeUs=11010 pipeMaxUs=10649
mg-profile: frames=61 ... pipeCreate=0 ... | pacing intervalMax=18361us slow20=0 slow30=0 slow40=0 acquire=21 prepare=42 presentAll=167us pipeUs=0 pipeMaxUs=0
```

Reading: the new `pacing` fields render and are plausible (`acquire`/`prepare` are small and `interval` is 16.66 ms
under NeXium's 60 Hz pacer); the 6 smoke pipelines compile in **108.3 ms** total (worst 102.6 ms) without the cache
and **11.0 ms** (worst 10.6 ms) with the on-disk cache loaded — a 10x reduction of the pipeline-creation phase
already in this simple smoke, confirming the cache file load/save/validation path and the `vkCreateGraphicsPipelines`
timing. (`presentAll` includes NeXium's emulated `vkQueuePresentKHR`; absolute numbers are not hardware numbers.)
The log copy is kept at `%TEMP%\opencode\fpsrender-nexium-smoke2.log` (scratch, not committed).

---

## 4. How to read the diagnostic build on hardware

Build a diagnostic NSP that has **both** profilers (keeps release flags otherwise):

```sh
# 1. profile libmgruntime.a
MGRUNTIME_PROFILE=1 MGRUNTIME_BUILD_SMOKE=0 bash native/mgruntime/build.sh
# 2. patch + AOT + link + package as usual, with --fps-profile; point the link at the profile libmgruntime.a
```

Walk to the farm, stand still ~5 s, walk ~10 s, read
`sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-*.log` (or `grep -E 'fps-profile|mg-profile|mg-display: native pipeline'`).

| Observation | Interpretation | Next A/B |
|---|---|---|
| `mg-profile: acquire` ≈ 8-9 ms/frame (or `presentAll` large) and `fps-profile` `gap` ≈ 9 ms/frame | the main thread blocks in the FIFO/WSI present path: with 10.9 ms CPU work it misses the vblank on ~20 % of frames | `MGRUNTIME_PRESENT_MODE=immediate` via `aot_config.ini` `[mono] env` (the game's fixed-step spin becomes the 60 Hz pacer); compare `slow30/slow40`, `intervalMax`, `avg`, visible tearing |
| `acquire`/`prepare`/`presentAll` all small (< 1 ms) yet `gap` ≈ 9 ms and `slow30/slow40` > 0 | gap is CPU outside `Update`/`Draw`: SMAPI/mod `UpdateTicked` handlers (outside the timed `Game1.Update` body), SDL event pump, fixed-step spin, logging, GC | check `updCalls` vs `frames`; correlate `gap` max with `gc` deltas; A/B mod handlers or `STARDEWMAPI_XNB_PREFETCH`? (no); inspect `fps-profile` gap on title vs world |
| `pacing prepare` large, `wait` small | fence wait is fine; time is in `MGVK_ProcessDescriptorCaches` / command-buffer reset / begin | report; candidates: descriptor-cache housekeeping simplification |
| `pacing pipeUs/pipeMaxUs > 0` in steady play (and `pipeCreate` > 0) | a pipeline was compiled mid-game (7-60 ms hitch) | first launch fills `vk_pipeline_cache.bin`; 2nd launch should show `pipeCreate=0`, `pipeUs=0` and `mg-display: native pipeline cache loaded=N` |
| `flush`/`submit` large (several ms) | NVK CPU submit/upload cost | A/B `MESA_VK_ENABLE_SUBMIT_THREAD=1` (Mesa 26.2.3 hook), `NVK_SWITCH_FAST_*=0` isolation, `NVK_SWITCH_PERF_LOG=1` |
| `updCalls > frames` | fixed-timestep catch-up ran 2 Updates for 1 Draw | confirms research hypothesis 2; consider a variable-step + pacer or catch-up cap as a separate, measured change (changes simulation pacing under load) |

Expected steady-state numbers if pacing is healthy: `interval ≈ 16667 µs`, `intervalMax` < ~18 ms, `slow20 = slow30 =
slow40 = 0`, `gap` average ≈ spin + small overhead (title: ~14 ms spin; in game at 60 fps: ~5-6 ms spin), `pipeUs = 0`
on the 2nd launch, `draws` = real SpriteBatch flush count (worth recording once: tells how much texture-switch /
state consolidation could win).

### 4.1 Hardware A/B matrix without rebuilding managed code

Every knob below is read from the process environment; the launcher exports `[mono] env = KEY=VALUE;KEY=VALUE` from
`sdmc:/switch/StardewMAPI-nx/aot_config.ini` (or the overlay used by the build) before `mono_jit_init`, so an A/B is
one text edit + reboot (no re-AOT/-link). One change per boot:

| Run | `[mono] env = ...` | What it tests |
|---|---|---|
| baseline | unchanged (`MONO_GC_PARAMS=nursery-size=16m,minor=simple-par`) | reference with profile lib (pipeline cache now on by default: compare 1st boot vs 2nd boot logs for `pipeCreate`) |
| pipeline cache off | `...;MGRUNTIME_PIPELINE_CACHE=0` | confirms the on-disk cache effect (2nd boot `pipeCreate=0` vs hitches) |
| immediate present | `...;MGRUNTIME_PRESENT_MODE=immediate` | FIFO/vblank blocking vs fixed-step-paced present (watch for tearing; WSI offers only fifo/immediate) |
| immediate + submit thread | `...;MGRUNTIME_PRESENT_MODE=immediate;MESA_VK_ENABLE_SUBMIT_THREAD=1` | NVK submit-thread effect on `submit`/`gap` |
| swapchain images | `...;MGRUNTIME_SWAPCHAIN_IMAGES=2` (or 4) | frames-in-flight / latency phase (research: cadence is vblank-bound, do not expect free FPS) |
| GC variants (research #4) | `MONO_GC_PARAMS=nursery-size=32m,minor=simple-par` etc. | correlates `gap` max with `gc` deltas |

The swapchain log line (`mg-display: native swapchain presentMode=... requested=... supported=... images=N`) confirms
which mode actually got applied (`requested=immediate` with `presentMode=fifo` would mean unsupported).

---

## 5. Risks and limitations

* **Pipeline cache**: the blob is driver-generated data (NAK SM50 binaries); it is validated by vendor/device/
  driverVersion/`pipelineCacheUUID` and rejected on mismatch, and `vkCreatePipelineCache` rejection falls back to an
  empty cache. Saving happens on the main thread inside `Present` at most every 2 s only when new pipelines appeared
  (load/title phases), adding at most a few small SD writes; the log line for each save is also an SD write. If
  needed, disable with `MGRUNTIME_PIPELINE_CACHE=0`. `MESA_SHADER_CACHE_DISABLE=1` is set only when our cache is
  active and respects a user-provided value. Cache files live under the existing SD app dir and are regenerated.
* **Profiler build**: `MGRUNTIME_PROFILE=1` adds the five `MGG_Profile_*` exports and a 1 Hz line to stdout/debug
  output; ~5 timers per frame (`clock_gettime`) and one `snprintf` per second — diagnostic only, not for release
  (`MGRUNTIME_PROFILE` unset compiles everything out; verified 159 vs 164 exported symbols).
* **Present/image-count knobs**: default behaviour is unchanged; `immediate` needs visual verification on hardware
  (tearing) and may need the game's fixed-step pacer to hold 60 Hz; `mailbox` is not offered by the Switch WSI and
  falls back to FIFO (logged).
* **`fps-profile` gap**: the `Print` of a window happens inside `Frame()` after `lastFrame = now`, so its own
  ~2-5 ms SD log write appears in the **next** window's first-frame `gap` (and can dominate `gap` max once per
  window); `test` builds (`--fps-profile`) are diagnostic only and must not be shipped as release. `gap` includes
  SMAPI/mod handlers outside `Game1.Update`/`Game1.Draw`, so it is an upper bound for "present + pacing".
* **Not implemented here (follow-ups, in priority order)**: (a) xTile static tile-layer geometry cache / fewer
  `SpriteBatch` flushes (main CPU follow-up for `world`/`tile` once `draws` is measured); (b) pipeline prewarm at
  load/title for the very first launch (needs the game's effect/state list; persistence already covers launches
  2..n); (c) managed compat `DrawSpriteBatch` fast path / equal-depth texture tie-break (only if `draws` shows
  texture-switch churn; tie-break changes equal-depth order and was explicitly not done blindly); (d) fixed-timestep
  catch-up policy change if `updCalls > frames` shows up on hardware; (e) newer turbo-switch-vulkan driver archive
  A/B.

---

## 6. Artifacts built in this worktree (git-ignored outputs)

| File | Size (bytes) | SHA-256 |
|---|---:|---|
| `native/mgruntime/out/libmgruntime.a` (default, patched; rebuilt twice → identical) | 10,719,654 | `55a5d0d919fb6b413c443e7ad4c9a1a709fb16972312ff30a2d6ad6ae30b1646` |
| `native/mgruntime/out/libmgruntime-profile.a` (`MGRUNTIME_PROFILE=1`) | 10,767,966 | `8fab5b56e7ac0aed85c3c1e252c05d55aeb848d944dcd37cc91b7c0ef4b07aef` |
| `native/mgruntime/out/mg-smoke2.nro` (profile lib, built in `:20260219-rel3`) | 77,744,452 | `934782579208282dc09b70370666f2dc3e331c13959d79fbb06ffa963351c503` |
| `native/mgruntime/patches/monogame-profile-pacing.patch` | 29,549 | `0f7bdce00cf94ca4c2f8482b812c31f589e6c376037ffacad1d3f6776c59a35f` |
| `native/monogame-compat/out/MonoGame.Framework.dll` (unchanged compat sources, rebuilt to verify) | 791,040 | `12646f67d18183d18299f624f210ddb0fd2e2af1f67b3315898d0269a4144be3` |

Outputs are git-ignored; pass `out/libmgruntime-profile.a` to the link stage for the diagnostic NSP, or
`out/libmgruntime.a` for the normal build. (`out/mg-smoke2.nro` was last built with the profile lib in the
`:20260219-rel3` image.)

---

## 7. Files changed (branch `feat/fps-render`)

| Path | Change |
|---|---|
| `native/mgruntime/patches/monogame-profile-pacing.patch` | **new**: profiler pacing timers/stats + argument fix, on-disk `VkPipelineCache`, `MGRUNTIME_PRESENT_MODE` / `MGRUNTIME_SWAPCHAIN_IMAGES` knobs + swapchain log |
| `native/mgruntime/build.sh` | apply + hash + echo the new patch; default image `...-rel3-sdk-net10`; header docs for profiler/knobs |
| `native/mgruntime/README.md` | env table (build-time `MGRUNTIME_PROFILE`, runtime knobs), patch table row, default image |
| `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/FpsProfilePass.cs` | 21-slot helper: `gap` slot + `updCalls`; docs/detail/definition text; window-total wording |
| `src/StardewMAPI.Nx.GamePatcher/GamePatchCatalog.cs`, `Models/GamePatcherApplyOptions.cs`, `Cli/CliApplication.cs` | `gap=` / `updCalls=` / window-total documentation |
| `scripts/stage_patch.sh` | `--fps-profile` help/header text for `gap=`/`updCalls=` |
| `tests/StardewMAPI.Nx.GamePatcher.Tests/FpsProfilePassTests.cs` | regexes + gap/updCalls behavior assertions |
| `docs/research/fps-render-path.md` | this report |
