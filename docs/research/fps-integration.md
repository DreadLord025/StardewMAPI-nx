# FPS / memory diagnostic integration (`feat/perf-integrate`)

Date: 2026-12-26. Branch `feat/perf-integrate` (from `main` `aeb5c26`): merges `feat/fps-render`
(`a83c20e`), `feat/fps-cpu` (`16bd993`) and `feat/fps-mem` (`6773ced`). This file is the entry point
for the combined hardware diagnostic build (bp41) and cross-references the three detailed reports:

* [`fps-render-path.md`](fps-render-path.md) — native `mg-profile:` pacing section, on-disk
  `VkPipelineCache`, `MGRUNTIME_PRESENT_MODE` / `MGRUNTIME_SWAPCHAIN_IMAGES` A/B knobs.
* [`fps-cpu-gc-threading.md`](fps-cpu-gc-threading.md) — managed `fps-profile` v3 (`gap`, `runner.*`,
  `updCalls`, `gcDelta`), runtime-gated `mg-profile` v2 (`cpu`/`max` sections), SGen GC matrix, AOT
  flags (`MONO_INLINELIMIT`), `tests/native/aot_config_gc_check.sh`.
* [`memory-content-cache.md`](memory-content-cache.md) — lazy xTile tilesheets (draw-time load +
  seasonal fallback), compat MonoGame `ContentEviction` / `ContentManager.SelectIdleAssets` /
  `EvictUnreferencedAssets`, `content-cache` GamePatcher pass + `ContentCacheTuning` (log lines
  `content-cache:`), launcher newlib heap probe `stmapi_mem_newlib_used_mb/_total_mb`.

## 1. Unified managed `fps-profile` v3 (`--fps-profile`, diagnostic opt-in)

17 game-loop methods (`Game1.Update/Draw/DrawWorld/...`, `GameLocation.*`, `GameRunner.Update/Draw`,
5 call-site wrappers) and one helper type `StardewMAPI.Nx.Diagnostics.FpsProfile`.

```
fps-profile: frames=60 avg=16800us gap=4200us update=4300us draw=12100us world=..us ... tile=3100us obj.draw=900us
  tf.draw=1200us obj.upd=500us tf.upd=700us runner.upd=4500us runner.draw=12300us gc=3/0/0 allocDelta=123kB updCalls=60
fps-profile-max: frame=34000us gap=31000us update=9000us draw=15000us ... runner.upd=9100us runner.draw=15300us gcDelta=1/0/0
```

* `gap` = time from the end of `Game1.Draw` (after `Frame()`) to the entry of the next `Game1.Update`
  (`Begin(0)`): rest of `GameRunner.Draw`, `EndDraw`/present, SDL event poll, fixed-timestep wait and
  the head of `GameRunner.Update`. Average line = mean per frame; max line = worst single gap.
* Average-line slot values are window totals in microseconds (divide by `frames`); `avg` and `gap`
  are per-frame means. Max line = worst single value of the window (worst frame / worst gap / worst
  single call per per-call slot).
* `runner.upd` / `runner.draw` wrap `GameRunner.Update/Draw` (which contain `update`/`draw`), so
  `avg - runner.upd - runner.draw` is time outside the GameRunner callbacks and
  `(runner.upd - update) + (runner.draw - draw)` is the GameRunner wrapper overhead.
* `updCalls` (end of average line) = completed `Game1.Update` calls in the window (`End(0)` calls):
  `updCalls > frames` exposes fixed-timestep catch-up running two Updates for one Draw.
* `gcDelta` (end of max line) = `GC.CollectionCount(0/1/2)` delta of the window.
* `allocDelta` = `GC.GetTotalAllocatedBytes(false)` delta in KiB (O(1) cached counter, no
  `GC.GetTotalMemory` heap walk); `gc` = cumulative collection counts.

## 2. Unified native `mg-profile:` (always compiled into `libmgruntime.a`, runtime-gated)

`MGG_Profile.{h,cpp}` is compiled into every `libmgruntime.a`. It is off unless the environment
variable `MGRUNTIME_PROFILE` is non-empty and not `0`; when enabled it prints one line per second:

```
mg-profile: frames=N interval=Nus swap=N | cpu endCB=.. flush=.. submit=.. present=.. wait=.. acquire=.. prepare=.. nxfps=.. xfer=.. total=..us | draws=.. (draw=.. indexed=.. inst=..) bindVB=.. ... | mappedWrites=.. ... | passes=.. ... | texUp=.. texBytes=.. | max endCB=.. flush=.. submit=.. present=.. wait=.. acquire=.. prepare=.. nxfps=.. xfer=.. pipe=.. total=..us | pacing intervalMax=..us slow20=.. slow30=.. slow40=.. acquire=.. prepare=.. presentAll=..us pipeUs=.. pipeMaxUs=..
```

* `cpu`: per-frame averages of the present path (`endCB`, mapped `flush`, `submit`, `present` =
  `vkQueuePresentKHR`, `wait` = fence wait, `acquire` = `vkAcquireNextImageKHR`, `prepare` =
  `MGVK_PrepareFrame` after the swap acquire, `nxfps`, `xfer` = transfer cleanup, `total` = whole
  `MGG_GraphicsDevice_Present` up to the profiler point).
* `max`: worst single occurrence of each timer in the window (`pipe` = worst
  `vkCreateGraphicsPipelines` call); `swap` = swapchain image count.
* `pacing`: frame-interval statistics between consecutive presents (`intervalMax`), slow-frame
  counts (`slow20`/`slow30`/`slow40` = intervals >= 20/30/40 ms), `acquire`/`prepare`/`presentAll`
  averages and `pipeUs`/`pipeMaxUs` = total/worst `vkCreateGraphicsPipelines` time.
* Pair with `fps-profile`: if `acquire`/`prepare`/`presentAll` are small but `gap` is large, the gap is
  CPU outside `Game1.Update`/`Game1.Draw` (fixed-step spin, SMAPI/mod handlers, event poll, logging,
  GC); if `acquire`/`presentAll` are multi-millisecond, it is FIFO/vblank present blocking.
* `MGG_Profile.h` also declares 7 exported `MGG_Profile_*` symbols (`Add`, `AddTimer`,
  `EnabledSlow`, `Flag`, `NowNs`, `Present`, `SetSwapchainImages`).
* Build-time `MGRUNTIME_PROFILE=1 bash native/mgruntime/build.sh` forces it on by default
  (`-DMGRUNTIME_PROFILE=1`) and also emits `out/libmgruntime-profile.a`; not needed for diagnostics.

### 2.1 Enabling `mg-profile` on hardware without rebuilding

Either:

1. **SD flag file** (no config edit): create an empty file
   `/switch/StardewMAPI-nx/mgruntime-profile.flag` on the SD card (i.e.
   `sdmc:/switch/StardewMAPI-nx/mgruntime-profile.flag`). `src/native/main.c`
   `launcher_set_managed_env()` checks it with `access()` and exports `MGRUNTIME_PROFILE=1` before
   `mono_jit_init` (logged as `stardewmapi-nx: /switch/StardewMAPI-nx/mgruntime-profile.flag present,
   MGRUNTIME_PROFILE=1 (mg-profile enabled)`). Remove the file to disable. A
   `[mono] env = MGRUNTIME_PROFILE=...` in `aot_config.ini` is applied later and takes precedence.
2. **`aot_config.ini`** `[mono] env = MGRUNTIME_PROFILE=1;MONO_GC_PARAMS=...` (the active `env =` line
   stays the GC primary one; documented candidate/diagnostic lines are validated by
   `tests/native/aot_config_gc_check.sh`).

### 2.2 Native display logs

* `mg-display: native pipeline cache loaded=<n> bytes path=...` / `not found path=... (will be
  created)` / `stale/incompatible ... (discarded)` / `saved=<n> bytes ok=1 path=...` /
  `seed rejected ...` — on-disk `VkPipelineCache` (`MGRUNTIME_PIPELINE_CACHE`, Switch default
  `sdmc:/switch/StardewMAPI-nx/vk_pipeline_cache.bin`, `0` disables).
* `mg-display: native swapchain presentMode=fifo(0) requested=default supported=fifo,immediate
  images=3 minImageCount=3 syncInterval=1` — chosen/offered present modes and image count;
  `MGRUNTIME_PRESENT_MODE=fifo|immediate|mailbox`, `MGRUNTIME_SWAPCHAIN_IMAGES=N` override them
  without a rebuild.

### 2.3 Content cache diagnostics (`content-cache` pass, default GamePatcher pass)

`content-cache:` lines from `ContentCacheTuning` (map-change release/preload, sweep start/evicted/
restored counts, newlib `used/total` MB); `STARDEWMAPI_CONTENT_CACHE=0` disables the sweeps;
`STARDEWMAPI_CONTENT_CACHE_LOG=0` silences the lines; other knobs in
[`memory-content-cache.md`](memory-content-cache.md) §8.

## 3. Integration build artifacts (host-verified, no console run)

| Artifact | Size | SHA-256 |
|---|---:|---|
| `native/mgruntime/out/libmgruntime.a` (default, unified profile) | 10,798,022 B | `32f8831aed183f6a9a987bf80b0a4bd0edcfee29b7421cb4e5c1941746990676` |
| `native/mgruntime/out/libmgruntime-profile.a` (`MGRUNTIME_PROFILE=1` build) | 10,797,182 B | `dbb276349ee11ffddd18811216e3bebbdcf5329e31b697a5491b6945dc1ec8c3` |
| `native/mgruntime/out/libSDL2.a` | 9,526,540 B | `e94fa0ed9376e7949b0564e7cd2aa9de90167b1bb9cd31fdd12de4112c43c007` |
| `native/mgruntime/out/libFAudio.a` | 1,771,018 B | `74bb741df49443160a803599a81e0193ca8af9389c224cd670b76ebb2771f684` |
| `native/monogame-compat/out/MonoGame.Framework.dll` | 793,088 B | `d2e4d1449ee3195f9480e4d82c55290b9630865dd1f3198edd63aaf850149bde` |

* `libmgruntime.a`: 165 exported API symbols per `build.sh` (`T (MGG_|MGP_|MGM_|MGA_|MGI_)`), 7
  `MGG_Profile_*`; deterministic rebuild (two default builds gave the same SHA-256).
* Patches apply cleanly in `build.sh` order (`hotpath-perf.patch` v2 then
  `monogame-profile-pacing.patch` regenerated on top of it); host smoke
  `native/mgruntime/smoke/mg_profile_smoke.sh` PASS (checks `cpu`, `max` and `pacing` sections).
* `MonoGame.Framework.dll` rebuilt clean (`MONOGAME_COMPAT_CLEAN_SRC=1`) with
  `monogame-content-eviction.patch`; compat build reports the upstream 29 + 2 baseline warnings, not
  a Release-solution warning.
* Solution `dotnet build StardewMAPI-nx.sln -c Release`: 0 warnings, 0 errors. `dotnet test -c Release
  --no-build`: 15 test assemblies, 1706 tests, all green (GamePatcher 211, ModContent 322, Cli 214).
* `aot_config.ini`: active `env = MONO_GC_PARAMS=nursery-size=16m,minor=simple-par` unchanged;
  `tests/native/aot_config_gc_check.sh` PASS (8 comment-matrix env lines validate); `main.c`
  syntax-checked with `aarch64-none-elf-gcc -Wall -Wextra -Wpedantic`.
