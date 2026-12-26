# Frame gap attribution, SGen matrix, AOT flags and CPU/threading evaluation (feat/fps-cpu)

Date: 2026-12-26. Branch `feat/fps-cpu` (from `main` `ce76313`). Scope: the bp40 hardware
profile (28-mod pack, "Stardew Valley сборка 2": title 60 fps, farm ~50 fps, avg 19.9 ms,
33–43 ms max frames with 6–7 ms max update/draw). Inputs: `fpslogs2/launcher-20261226-100503.log`
(the per-second `fps-profile:`/`fps-profile-max:` pairs), `docs/research/fps-optimization-research.md`
(research, merged on main), `gc-tuning.md`, `fps-hotpaths*.md`, `hw2-fps-load-analysis.md`,
`mc patch-plan` of the bp40 build (`work/build/patch/patch-plan.json`).

This branch ships **diagnostics + config matrix + build-flag pass-through**; it intentionally
does **not** ship a mutating parallel world update (evaluation in §4). No game logic, save or
render behaviour changes in release builds.

> **Integrated on `feat/perf-integrate`** (see [`fps-integration.md`](fps-integration.md)): this
> branch's `fps-profile` v3 and runtime-gated `mg-profile` v2 are the managed/native profile formats
> kept in the merge; the render branch's on-disk `VkPipelineCache`, `MGRUNTIME_PRESENT_MODE` /
> `MGRUNTIME_SWAPCHAIN_IMAGES` knobs and `pacing` section (`intervalMax`, `slow20/30/40`, `pipeUs`/
> `pipeMaxUs`) are appended to the same `mg-profile:` line after `max`. The launcher also checks the
> SD flag file `/switch/StardewMAPI-nx/mgruntime-profile.flag` and sets `MGRUNTIME_PROFILE=1` when
> present, so the runtime profiler can be enabled without editing `aot_config.ini`; the active
> `env = MONO_GC_PARAMS=nursery-size=16m,minor=simple-par` line is unchanged.

---

## 1. What the bp40 farm windows say (per frame, three steady windows)

| quantity | value | where it comes from |
|---|---:|---|
| frame period `avg` | **19.9 ms** (50–52 frames/s) | `fps-profile: avg=` (interval between `Frame()` calls = end of `Game1.Draw` to end of next `Game1.Draw` = fixed-timestep tick period) |
| `update` | 5.70 ms | `Game1.Update` (287 ms/s) |
| `draw` | 5.17 ms | `Game1.Draw` **without** `EndDraw`/`Present` (259 ms/s) |
| measured game work | **10.9 ms** | update + draw |
| **outside Update/Draw** | **9.0 ms** | `avg − update − draw` |
| worst frame / worst update / worst draw | 33.3–42.9 ms / 5.5–7.2 ms / 5.0–5.9 ms | `fps-profile-max:` |
| `gc` in those windows | g0 +1 per ~1–2 s, g1 delta 0 | `fps-profile: gc=` |
| allocation | ~16 MB per g0 (16m nursery) | `allocDelta=` jumps on g0 windows |

Update split: `upd.loc` 5.0 ms (`loc.upd` 2.6 = `obj.upd` 1.6 + `tf.upd` 0.16 + 0.85 other;
`loc.upd2` 1.4; other 1.0) + 0.7 ms outside `UpdateLocations`.
Draw split: `world` 3.7 ms (`loc.draw` 1.1 [incl. `obj.draw` 0.7], `tile` 0.63, `loc.above` 0.22
[incl. `tf.draw` 0.1], `loc.floor` 0.18, `loc.water` 0.09, `loc.front` 0.04) + ~1.4 ms outside
`DrawWorld` (screen-buffer blit, HUD, weather, menus).

### 1.1 Why the 9 ms is not idle spin

`StardewValley.GameRunner : Microsoft.Xna.Framework.Game`; `GameRunner.Initialize()` sets
`IsFixedTimeStep = true` (target 16.667 ms) and `SynchronizeWithVerticalRetrace = true`. The
compat `Game.Tick()` (decompiled from `native/monogame-compat/out/MonoGame.Framework.dll`) has the
busy-spin retry loop but **no sleep branch on Switch** (`#if WINDOWS ... #elif DESKTOPGL||ANDROID||IOS`),
so a tick that finishes before 16.667 ms is padded to exactly 16.667 ms by spinning on core 0.
`FpsProfile.Frame()` is called **inside `Game1.Draw`**; `EndDraw()`/`Platform.Present()` run after
`Game1.Draw` returns. With a fixed timestep the padded tick period can never exceed 16.667 ms
unless the real work exceeds it, so `avg = 19.9 ms` means the whole tick (Update + Draw +
`EndDraw`/Present + `PollEvents` + `Threading.Run` + `GameRunner` wrappers) really takes ~19.9 ms
and the 33.3/42.9 ms frames are ticks that missed one or two vblanks
(`42.5 ms = 2 × 16.67 + 9.2 ms` = two missed vblanks plus normal work).

Candidates for the 9 ms, in the order the new instrumentation discriminates them:
1. `MGG_GraphicsDevice_Present` CPU (`vkEndCommandBuffer`, mapped flush, `vkQueueSubmit`,
   `vkQueuePresentKHR`, NX-FPS publish, transfer cleanup, `MGVK_PrepareFrame`: descriptor-cache
   sweep, deferred destroys, `vkResetCommandBuffer`/`vkBeginCommandBuffer`);
2. blocking inside Present: `vkAcquireNextImageKHR` (swapchain full / FIFO / WSI), `vkWaitForFences`,
   `vkQueuePresentKHR` (GPU back-pressure; swapchain = 3 images, FIFO only on Switch WSI, no MAILBOX);
3. first-use `vkCreateGraphicsPipelines` (7–59 ms hitches reported for NVK/NAK) — lands inside a
   draw slot or Present depending on where the state is created;
4. GC stop-the-world pause (minor g0 with `simple-par`, or major g1);
5. `GameRunner.Update`/`Draw` overhead outside `Game1.Update`/`Draw` (4 × `GamePad.GetState`,
   `GameStateQuery.Update()`, viewport save/restore) or `PollEvents`/SDL pump/`Threading.Run`;
6. thread scheduling/preemption (main is `0x2C`, mask 0x7 after `ce76313`).

### 1.2 GC attribution from the bp40 log

* g0 fires ~once per 1–2 s (16 MiB nursery, ~16 MB allocated per g0 → ~16 MB/s). Worst frames do
  **not** correlate with g0 windows: window 12472 (g0 not yet advanced) max frame 42.9 ms, window
  12475 (g0 +1) max 42.5 ms, window 12478 (no g0) max 33.3 ms; max update/draw in the g0 window
  (7.2 / 5.0 ms) is within the range of the non-g0 windows (5.5–5.9 / 5.3–5.9 ms). A minor pause is
  either < 1 ms or hidden in the unmeasured gap; either way it is not the 9 ms.
* g1/g2 did not advance in the steady farm windows (only during load/warp); major-GC knobs
  (`no-lazy-sweep`, `major=marksweep-conc-par`) therefore have no steady-state target yet.
* The 1 Hz `fps-profile` print itself (`Console.WriteLine` × 2 → async log writer) is ~0.2–3 ms once
  per second and is excluded from the new `gap` measurement (`lastDrawEnd` is sampled after `Print`).

---

## 2. Changes in this branch

### 2.1 `fps-profile` v3: gap + GameRunner slots + per-window GC delta (GamePatcher)

`src/StardewMAPI.Nx.GamePatcher/Patching/Passes/FpsProfilePass.cs` (opt-in pass, already enabled by
the CLI `--fps-profile` diagnostic builds):

* **New slots 20/21 `runner.upd` / `runner.draw`**: wrap `StardewValley.GameRunner.Update(GameTime)`
  and `Draw(GameTime)` (the MonoGame `Game` callbacks that call `Game1.Instance_Update/Draw`).
  `runner.* − update/draw` = GameRunner wrapper overhead; `avg − runner.upd − runner.draw` = time
  purely outside the GameRunner callbacks (EndDraw/Present + PollEvents + fixed-timestep spin).
* **`gap`**: recorded at `Begin(0)` (= entry of `Game1.Update`): `now − lastDrawEnd`, where
  `lastDrawEnd = Stopwatch.GetTimestamp()` at the very end of `Frame()` (after a possible print).
  Average line: mean gap per frame; **max line: worst single gap of the window** — this is the
  number that should show the 25–35 ms gap of a 42 ms frame directly.
* **`gcDelta=g0/g1/g2`** on the max line: `GC.CollectionCount` delta of the window (the avg line's
  `gc=` stays cumulative), so the worst frame/gap of a window can be matched with collections.
* Still no `GC.GetTotalMemory`; `allocDelta` unchanged. Helper executes on host in tests.

New line shape (fields after `avg=` and after `tf.upd=` are new):

```
fps-profile: frames=50 avg=20023us gap=9100us update=5725us draw=5167us world=3736us ... tf.upd=165us runner.upd=5900us runner.draw=5300us gc=162/26/26 allocDelta=16141kB
fps-profile-max: frame=42878us gap=31000us update=5942us draw=5903us world=3874us ... tf.upd=120us runner.upd=6100us runner.draw=6050us gcDelta=1/0/0
```

Updated: pass doc comment/definition/detail, `GamePatchCatalog`, `GamePatcherApplyOptions`,
`CliApplication --help`, `scripts/stage_patch.sh` header/usage, `FpsProfilePassTests` (fixture now
also has `StardewValley.GameRunner::Update/Draw`; regexes assert the new fields; 17 method edits +
5 call-site edits = 22 changes). Host apply on the real 1.6.15.24356 `Stardew Valley.dll`:
`Applied`, 17 methods + 11 wrapped call sites, `verified=True` (output SHA-256 `2c930c96…`, 5,403,136 bytes).

### 2.2 `mg-profile` v2: runtime-gated native profiler with present-path timers and maxima

`native/mgruntime/patches/monogame-hotpath-perf.patch` (MGG_Profile.h/.cpp + MGG_Vulkan.cpp):

* **Runtime-enabled**: the profiler is now compiled into every `libmgruntime.a` and switched on by
  the env var `MGRUNTIME_PROFILE` (any value except `0`; `-DMGRUNTIME_PROFILE=1` still forces it on).
  When off, `MGP_PROF_NOW()` is a flag check returning 0 (no `clock_gettime`), `MGP_PROF_ADD`/`TIME`
  are one predictable branch — no `#ifdef` around the hook blocks any more. Set it in
  `src/native/aot_config.ini`: `diagnostic: env = MGRUNTIME_PROFILE=1;MONO_GC_PARAMS=…` (comment
  line present in the file, uncomment to activate). No second library variant is needed.
* **New timers (µs)**: `acquire` (`vkAcquireNextImageKHR`), `prepare` (`MGVK_PrepareFrame` after
  `MGVK_TryAcquireSwap`: descriptor-cache sweep + deferred destroys + command-buffer reset/begin),
  `nxfps` (`MGG_SwitchFps_OnPresent`), `xfer` (`MGVK_CleanupPendingTransfers`), `pipe`
  (`vkCreateGraphicsPipelines` total), `total` (whole `MGG_GraphicsDevice_Present` incl. mutex
  locks, submit/present, publish, cleanup and next-frame acquire). Existing `endCB`, `flush`,
  `submit`, `present`, `wait` (fence wait in `MGVK_TryAcquireSwap`) are unchanged in meaning.
* **`swap=<n>`**: swapchain image count (expect 3; FIFO-only WSI on Switch).
* **`max …` section**: largest single occurrence per window for `endCB flush submit present wait
  acquire prepare nxfps xfer pipe total` — vblank-multiple hitches show here, not in averages.
  The `cpu …` section stays per-frame average over the window. All counters/timers reset per window.
* Line (one per ≥ 1 s window, existing fields kept):

```
mg-profile: frames=50 interval=20023us swap=3 | cpu endCB=40 flush=30 submit=210 present=350 wait=5 acquire=8800 prepare=120 nxfps=8 xfer=6 total=9600us | draws=612 (...) ... | texUp=0 texBytes=0 | max endCB=95 flush=60 submit=450 present=700 wait=20 acquire=24000 prepare=180 nxfps=15 xfer=10 pipe=0 total=27500us
```

* Rebuilt `native/mgruntime/out/libmgruntime.a`: **10,627,966 bytes**, SHA-256
  `25355619aab3cc301ccbba68aa0457ddee7413d91e24d100855ce4fde8ad48c6` (baseline was 10,554,030 bytes,
  `96e4f0b4…`, +73,936 bytes of profiler code, 165 exported symbols vs 159). Rebuild: `MGRUNTIME_BUILD_SMOKE=0
  bash native/mgruntime/build.sh` (toolchain image `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`).
  A rebuild of `libSDL2.a`/`libFAudio.a` is byte-identical; only `libmgruntime.a` changes.
* Host smoke check `native/mgruntime/smoke/mg_profile_smoke.{cpp,sh}` compiles `MGG_Profile.cpp`
  with the host g++ inside the toolchain image and asserts: off without env + macro probes ignored,
  on with `MGRUNTIME_PROFILE=1`, one line per window, exact average/max/swap/counter values, no
  second line for the next window. Output: `PASS mg_profile_smoke`.

### 2.3 SGen matrix + diagnostics in `aot_config.ini` + config check

`src/native/aot_config.ini`: the active line is unchanged (`MONO_GC_PARAMS=nursery-size=16m,minor=simple-par`).
The comment block now documents the bp40 baseline and a one-line-per-boot A/B matrix:

| line | what it changes | expectation / risk |
|---|---|---|
| `nursery-size=16m,minor=simple-par` (primary) | 16 MiB static nursery, parallel minor (3 SGen workers), allowance floor 64 MiB | ~1 g0/s, +12 MiB; current baseline |
| `nursery-size=32m,minor=simple-par` | 32 MiB nursery, allowance floor 128 MiB, +16 MiB | g0 ~0.5/s, pause per minor grows; only test if g0 lands on slow frames |
| `nursery-size=16m,minor=simple-par,remset-copy-clear-par` | parallel remset copy/clear in minor (requires `simple-par`) | shorter minor pauses, low risk; needs ≥16m nursery (kept) |
| `nursery-size=16m,minor=simple-par,no-lazy-sweep` | major blocks swept in GC instead of lazily on allocation | only if `g1`/alloc-time hitches correlate; +heap/time |
| `mode=pause:12` | preset: dynamic nursery (0.5–32 MiB), `simple-par`, concurrent major; cannot combine with `nursery-size=`/`minor=` | adaptive; more variable heap; pause target 12 ms |
| `nursery-size=16m,minor=simple-par,major=marksweep-conc-par` | parallel concurrent major marking (up to 3 workers) | last resort: marking threads compete with the game on 3 cores; g1 rare in bp40 steady windows |
| diagnostic `MGRUNTIME_PROFILE=1;MONO_GC_PARAMS=…` | enables the native `mg-profile` line (§2.2) | diagnostic build; off by default |
| diagnostic `MONO_GC_PARAMS=…;MONO_GC_DEBUG=1` | SGen prints one `GC_MINOR/GC_MAJOR: … time X ms, stw Y ms` line per collection to stderr → launcher log | unbuffered SD writes (one line/s in world, noisy during load); one diagnostic boot only |

`tests/native/aot_config_gc_check.sh` now validates every `;   candidate:` / `;   diagnostic:
env = …` comment line as a full `;`-separated env string with the SGen rules (unknown option,
`mode=`+`minor=`, `simple-par` < 16m, `remset-copy-clear-par` without `simple-par`, power-of-two
nursery, …) and asserts exactly one active `env =` line. Run (docker toolchain image):
`bash tests/native/aot_config_gc_check.sh` → `ALL PASS` (7 candidate/diagnostic lines); negative
test with `remset-copy-clear-par` without `simple-par` fails as expected.

SGen workers: with `minor=simple-par` SGen creates 3 workers (`mono_cpu_count()`), ordinary `0x3B`
threads on mask `0x7`, idle outside collections (shared pool max(3,1,1)); they are only active
while the mutator threads are stopped for a minor, so they cannot steal CPU from the main loop and
no affinity change is needed or possible without touching mono-nx. Core 2 audio (`0x2A/0x2B`)
preempts them briefly, which is harmless for a STW pause.

### 2.4 LLVM/runtime flag pass-through

* `src/StardewMAPI.Nx.Cli/BuildOrchestrator.cs`: `MONO_INLINELIMIT` added to
  `DockerForwardedVariables` so the AOT stage can A/B the Mono inliner limit (default 30) without
  editing scripts: `MONO_INLINELIMIT=60 stardewmapi-nx build …` (optimized/LLVM mode).
* `AOT_FLAGS` was already forwarded; `stage_aot.sh` passes non-trampoline tokens through to
  `mono-aot-cross --aot=…`, so `llvmllc=` / `llvmopts=` work without code changes, e.g.
  `AOT_FLAGS="full,static,direct-icalls,direct-pinvoke,nodebug,llvmllc=-mcpu=cortex-a57"` (no comma
  inside the value; a space-separated multi-flag value is untested through the docker `-e` path —
  A/B one flag at a time first). Defaults unchanged; nothing is enabled by default.
  Expectation (research §4.1): low-single-digit % on the 10.9 ms managed work, not a fix for the gap;
  gate on NRO size / CALL26 headroom + `update`/`draw` p50/p99 on the same route.
* Release native runtime / `-O3` runtime build lives in the mono-nx SDK image, not in this repo
  (`dotnet_runtime` fork); this branch does not rebuild the runtime.

---

## 3. Recommended next hardware test (one diagnostic build, one boot)

Build with the normal CLI in diagnostic mode (it always passes `--fps-profile` to GamePatcher) and
the rebuilt `libmgruntime.a` (10,627,966 B, `25355619…`), `MONO_GC_PARAMS` unchanged, plus the
runtime profiler enabled in `src/native/aot_config.ini`:

```ini
env = MGRUNTIME_PROFILE=1;MONO_GC_PARAMS=nursery-size=16m,minor=simple-par
```

Same save/route/camera as bp40 (~in-game farm, 30–60 s). Confirm in the launcher log: no
`Warning: In environment variable`, both `fps-profile:`/`fps-profile-max:` and `mg-profile:` lines
appear once per second.

Decision table (per steady farm window):

| observation | conclusion → next step |
|---|---|
| `mg-profile cpu total` small (< 2 ms) and `max total` small, but `fps-profile` `gap` avg ≈ 9 ms | time is not in Present CPU: compare `avg − runner.upd − runner.draw` (outside GameRunner: Tick busy-spin/PollEvents) and `runner.upd − update` / `runner.draw − draw` (GameRunner head/tail) |
| `mg-profile cpu acquire` or `max acquire` / `present` / `wait` large (≈ 5–30 ms) | blocking in WSI/GPU: FIFO queue/full swapchain or slow GPU frames → A/B `IMMEDIATE` (swapInterval 0) + software 60 Hz pacer, `MESA_VK_ENABLE_SUBMIT_THREAD=1` on this archive, `NVK_SWITCH_PERF_LOG=1`; check `swap=` value |
| `max pipe` large with `pipeCreate` > 0 on slow frames | pipeline-creation hitching → persist/prewarm `VkPipelineCache` (research 3.3) |
| `mg-profile cpu total` large (≈ 6–9 ms, e.g. `endCB`/`flush`/`submit`/`present`/`prepare` dominate) | native present/draw recording is the CPU cost → attack the biggest named timer (`prepare` = descriptor caches/destroy/begin CB; `submit`/`present` = NVK IPC/WSI) |
| slow window has `gcDelta=1/0/0` and `max gap` ≫ normal | minor GC pause → run the matrix: `32m` → `+remset-copy-clear-par` → `no-lazy-sweep` → `mode=pause:12` → (only if g1) `major=marksweep-conc-par`; one boot each; one extra boot with `MONO_GC_DEBUG=1` for the `stw` times |
| `runner.upd − update` or `runner.draw − draw` > 0.5 ms | GameRunner wrapper/input polling; inspect `GamePad.GetState` / `GameStateQuery.Update` |

Then, independent of the gap result: AOT A/B on the same route — `llvmllc=-mcpu=cortex-a57`,
`llvmllc=-O3`, `MONO_INLINELIMIT=60`; compare `update`/`draw` p50/p99 and NRO size.

---

## 4. Parallel update / worker pilot evaluation (not shipped)

Priorities in `fps-optimization-research.md` §6 put parallelization last for this profile
(net ceiling < 0.5–1 ms before sync). Concrete findings from the bp40 data and the real 1.6.15 IL:

* `obj.upd` (1.6 ms/frame) is the `foreach (Object o in objects.Values) o.updateWhenCurrentLocation(time)`
  loop in `GameLocation.UpdateWhenCurrentLocation`. The base `Object.updateWhenCurrentLocation`
  IL (1337 bytes) is already a tight fast path for inert objects (a `Location` null check, five
  field/NetBool checks, `QualifiedItemId` string switch, `IsTextSign()`); decompilation shows the
  only work an inert object does is those reads, so a read-only "update prep" pass has nothing to
  hoist, and a no-op early-out would only save the `get_Location` call. Non-inert paths touch
  shared state (`location.sharedLights.AddLight`, `Game1.random`, `chest.mutex.Update`,
  `GetMachineData()`/`GameStateQuery.CheckConditions`) and 16 overrides (Chest, Furniture,
  FishTankFurniture, Torch, CrabPot, Workbench, IndoorPot, Mannequin, …) add NetEvent `Poll()`
  calls, `Game1.playSound`, `Game1.currentLocation.temporarySprites` and mutexes.
* Mod compatibility: the bp40 patch plan (`patch-plan.json`) contains a Harmony postfix by SVE
  (`StardewValleyExpanded.GameLocationWoodsEffectPatch2:Postfix`) on **`GameLocation.UpdateWhenCurrentLocation`**
  and `SpaceCore.Dungeons.GameUpdateDungeonsPatch:Postfix` on **`Game1.UpdateLocations`**
  (plus prefixes on `GameLocation.drawWater` and 5 `SpriteBatch.Draw` overloads from SpaceCore).
  Running per-location or per-object updates on workers would execute those mod callbacks off the
  main thread.
* `loc.upd2` (1.4 ms/frame) is `updateEvenIfFarmerIsntHere` over ~80 locations: `netAudio.Update()`
  + three `NetEvent.Poll()` calls + `updateCharacters` (NPC.update with `Game1.random`, path
  finding) + temporary sprites/buildings/animals. Empty locations only do the four polls and a
  flag reset (cannot be skipped safely); the cost is NPCs/sprites/buildings, which are not
  independent (shared RNG, static caches, events).
* Closure allocations in `UpdateWhenCurrentLocation` (4 lambdas, ~0.5–1 kB/frame) are < 0.1 % of
  the 16 MB/s allocation rate and not worth an IL rewrite on their own.
* The fixed-timestep busy-spin (`Game.Tick` retry loop on Switch) only runs when work < 16.667 ms;
  sleeping instead of spinning frees core 0/power but cannot raise FPS and risks 1 ms sleep
  overshoot (jitter), so it is left unchanged.
* Observation for a later pass (not changed): SpaceCore prefixes 5 `SpriteBatch.Draw` overloads and
  hashes `Texture2D.Name` in `packOverrides.TryGetValue` per sprite with a source rect; cheap per
  call but runs for every draw (~1–2 k/frame).

If a parallel pilot is still wanted after the gap is fixed: the only defensible shape is a
persistent 2-worker fork-join pool (cores 1 and 2, `stmapi_thread_pin`, `0x3B` or lower priority,
`Volatile`/`Interlocked` hand-off, per-worker buffers, no allocations) driving a read-only
exceptionally well-isolated phase (e.g. building ordered draw-command arrays for xTile layers),
with a 1-vs-2-worker hash of the ordered command stream. None of the Update loops in 1.6.15 meet
the "provably read-only / no mods" bar today.

---

## 5. Files changed and verification

| path | change |
|---|---|
| `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/FpsProfilePass.cs` | v3: slots 20/21 `runner.upd`/`runner.draw`, `gap` avg/max, `gcDelta` on max line; doc/definition/detail text |
| `src/StardewMAPI.Nx.GamePatcher/{GamePatchCatalog.cs,Models/GamePatcherApplyOptions.cs,Cli/CliApplication.cs}` | fps-profile line format/help text |
| `scripts/stage_patch.sh` | fps-profile header/usage text |
| `tests/StardewMAPI.Nx.GamePatcher.Tests/FpsProfilePassTests.cs` | fixture `GameRunner.Update/Draw`, 22 changes / 17 method edits, regexes for `gap`, `runner.*`, `gcDelta` |
| `native/mgruntime/patches/monogame-hotpath-perf.patch` | runtime-gated profiler (`MGRUNTIME_PROFILE`), present-path timers + maxima, `swap=`, `pipe` timer |
| `native/mgruntime/smoke/mg_profile_smoke.{cpp,sh}` | host smoke check for the profiler (new) |
| `src/native/aot_config.ini` | GC A/B matrix, `MGRUNTIME_PROFILE=1` and `MONO_GC_DEBUG=1` diagnostic comment lines, updated rationale (active line unchanged) |
| `tests/native/aot_config_gc_check.sh` | validates every candidate/diagnostic comment line as an env string; requires `remset-copy-clear-par` with `simple-par`; exactly one active env line |
| `src/StardewMAPI.Nx.Cli/BuildOrchestrator.cs` | forward `MONO_INLINELIMIT` into the toolchain container |

Verification on host:
* `dotnet build StardewMAPI-nx.sln -c Release` — 0 warnings, 0 errors.
* `dotnet test StardewMAPI-nx.sln -c Release --no-build` — all 15 test projects green
  (GamePatcher 205 incl. FpsProfile 6; Cli 214; …), exit code 0.
* GamePatcher CLI on the real 1.6.15.24356 DLL with `--pass fps-profile`: `Applied`, 17 methods + 11
  call sites, `verified=True`.
* `bash tests/native/aot_config_gc_check.sh` (toolchain image): `ALL PASS` (active env + 7 matrix lines).
* `bash smoke/mg_profile_smoke.sh` (toolchain image, host g++): `PASS mg_profile_smoke`.
* `MGRUNTIME_BUILD_SMOKE=0 bash native/mgruntime/build.sh` (toolchain image
  `…:20260219-rel3-sdk-net10`): `libmgruntime.a` 10,627,966 B, SHA-256 `25355619…`.

Not done here: no hardware/NSP run (coordinator), no mgruntime smoke NRO, no SMAPI submodule change
(no submodule edit was needed), no mono-nx/dotnet_runtime fork edit.
