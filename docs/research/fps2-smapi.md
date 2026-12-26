# SMAPI per-Update overhead: instrumentation + fast update paths (`feat/fps2-smapi`)

Date: 2026-12-26. Branch `feat/fps2-smapi` from `main` `9904248`.
Submodule `external/Switch-Smapi`: branch `feat/fps2-smapi`, commits `58d4864` + `8a47d9f`
(parent `a17b9d6`; `8a47d9f` charges `runner.pre` only to the first split-screen instance).
No hardware run was available to this agent: the per-Update split is delivered as a runtime-gated
profiler in the SMAPI fork (enabled on bp42 with a flag file), and the optimizations below target
the concrete costs found by reading the hot path. Exact ms saved must be read from bp42's
`smapi-profile:` lines (with `smapi-legacy-update.flag` for the A/B).

## 1. Evidence (bp41 log)

`fpslogs3/launcher-20261226-215329.log`, `fps-profile` v3 average lines, farm steady windows
(74-78, 81; `frames` 51-57, `updCalls` 60-61):

| quantity | per Update (farm) | per Update (title, windows 3-6/9/10/12/14) |
|---|---:|---:|
| `update` (`Game1.Update` base body) | 4.2-4.3 ms | 0.13-0.30 ms |
| `runner.upd - update` (SMAPI + `GameRunner.Update` wrapper) | **5.7-6.9 ms** (~350-410 ms/s at ~60 updates/s) | 0.29-0.38 ms |

`fps-profile` wraps the method bodies of `StardewValley.GameRunner.Update` and
`StardewValley.Game1.Update` (GamePatcher `fps-profile` pass). SMAPI replaces both via overrides:

* `SGameRunner.Update` (override) -> `SCore.OnGameUpdating` -> `base.Update` (`GameRunner.Update`
  patched body) -> `game.Instance_Update` -> `SGame.Update` (override) -> `SCore.OnPlayerInstanceUpdating`
  -> `instance.RunBaseUpdate` (`Game1.Update` patched body).
* Therefore `runner.upd - update` = `GameRunner.Update` outer code (pre/post) + `SGame.Update` wrapper
  + `OnPlayerInstanceUpdating` outside `Game1.Update` (input, watchers, pre/tick events, mod handler
  time, crash timer) + `GameRunner.Update` post code. SMAPI code outside `base.Update`
  (`SGameRunner.Update` wrapper, `OnGameUpdating` prefix/suffix) is in `gap`/`avg`, not in `runner.upd`.

Decompiled `GameRunner.Update` (`fpscpu/GameRunner.cs:268-380`): `GameStateQuery.Update()` (only
compares `Game1.ticks >= NextClearCacheTick`), `activeNewDayProcesses` loop (empty on farm),
`while (startButtonState.Count < 4)` + 4x `GamePad.GetState(PlayerIndex.One..Four).IsButtonDown(Start)`,
single `gameInstances` iteration (`LoadInstance`, `IsLocalCoopJoinable`/`IsStartDown`, debug timer),
`game.Instance_Update`, `SaveInstance`, `gameInstancesToRemove`, `base.Update(gameTime)`.
`Game.Update` iterates `_updateables.ForEachFilteredItem(UpdateAction, gameTime)`; neither Stardew nor
SMAPI adds `GameComponent`s, so that list is expected empty (the profiler's `runner.pre - pad4est`
shows what is left).

## 2. Instrumentation: `UpdateProfiler` (SMAPI fork, runtime-gated)

`external/Switch-Smapi/upstream/SMAPI/src/SMAPI/Framework/UpdateProfiler.cs`, enabled by
`STARDEWMAPI_SMAPI_PROFILE=1` (any non-empty value except `0`). When disabled every probe is a static
`Enabled` bool check. On the Switch SD card, create the empty file
`/switch/StardewMAPI-nx/smapi-profile.flag` (launcher `main.c` exports `STARDEWMAPI_SMAPI_PROFILE=1`;
a `[mono] env = STARDEWMAPI_SMAPI_PROFILE=...` line in `aot_config.ini` is applied later and wins).

Output to stdout (launcher log), two lines per second:

```
smapi-profile: ticks=N window=1000ms total=..us | og.pre=..us runner.pre=..us sgame=..us runner.post=..us og.post=..us |
  opi=..us (pre=.. cmd=.. input=.. special=.. watch.upd=.. watch.snap=.. watch.reset=.. pre.save=.. pre.win=.. pre.in=..
  pre.menu=.. pre.world=.. pre.game=.. tick.pre=.. apply=.. update=.. tick.post=.. tail=.. other=..us) |
  ev.raise=..us ev.handlers=..us ev.lp=..us ev.overhead=..us | pad4est=..us | gc=g0/g1/g2 |
  max total=.. opi=.. update=.. watch.upd=.. watch.snap=.. input=.. ev.raise=..us
smapi-profile-events: UpdateTicking r=60 h=240 us=.. hus=.. lp=.. | UpdateTicked r=60 h=260 us=.. hus=.. lp=.. | ...
```

All slot values are **totals in microseconds over the window**; divide by `ticks` for the per-Update
mean. `r` = raises, `h` = handler invocations, `us` = raise time incl. handlers, `hus` = handler
time only, `lp` = time in `LoadingProgress.Event`.

Slot map (all in `SCore`/`SGame`/`SGameRunner`/`ManagedEvent`):

| slot | boundary |
|---|---|
| `total` (`OgTotal`) | `SGameRunner.Update` whole (entry -> exit); `OgTotal` = `og.pre + runner.pre + sgame + runner.post + og.post` |
| `og.pre` | `SCore.OnGameUpdating`: `DeprecationManager.PrintQueued`, `IsInitialized` check, `IsExiting`, raw command queue parse, up to `RunBaseUpdate` |
| `runner.pre` | `GameRunner.Update` body from entry to `game.Instance_Update` = `RunnerOuterPre - og.pre` (GameStateQuery.Update, 4x `GamePad.GetState`, LoadInstance, coop checks) |
| `sgame` | `SGame.Update` body: first-tick check + `OnUpdating` (= `OnPlayerInstanceUpdating`) + `PlayerId = Game1.player?.UniqueMultiplayerID` |
| `runner.post` | `GameRunner.Update` after `game.Instance_Update` = `RunnerOuterPost - og.post` (SaveInstance, base.Update components) |
| `og.post` | `SCore.OnGameUpdating`: `UpdateCrashTimer.Reset` + finally tick counters |
| `opi` | `SCore.OnPlayerInstanceUpdating` whole (wrapper); sub-slots below plus `other` = unaccounted glue |
| `pre` | `JustReturnedToTitle` reapply block |
| `cmd` | `ScreenCommandQueue` check/execute |
| `input` | `inputState.TrueUpdate()` |
| `special` | `Game1.currentLoader` sync loop, `Game1.gameMode == loadingMode` / `Context.IsSaving()` branches, context update (`IsWorldReady`/AfterLoadTimer) |
| `watch.upd` / `watch.snap` / `watch.reset` | `Watchers.Update()` / `WatcherSnapshot.Update(Watchers)` / `Watchers.Reset()` |
| `pre.save` | save created/loaded, locale, load/return-to-title events |
| `pre.win` | window size event check/raise |
| `pre.in` | chat check, cursor moved, mouse wheel, button changed/pressed/released events |
| `pre.menu` | active menu change check/raise |
| `pre.world` | location list, buildings/debris/large terrain/NPC/objects/chests/terrain/furniture, time changed, warped, skills, inventory |
| `pre.game` | GameLaunched, preloaded stage, additional languages |
| `tick.pre` | `UnvalidatedUpdateTicking`, `UpdateTicking`, `OneSecondUpdateTicking` (1/60) raises |
| `apply` | `Input.ApplyOverrides()` |
| `update` | `instance.RunBaseUpdate(gameTime)` = patched `Game1.Update` body (matches `fps-profile` `update`) |
| `tick.post` | `UnvalidatedUpdateTicked`, `UpdateTicked`, `OneSecondUpdateTicked` raises |
| `tail` | `UpdateCrashTimer.Reset()` |
| `ev.raise` / `ev.handlers` / `ev.lp` / `ev.overhead` | all `ManagedEvent.Raise` totals: whole raise / handler delegate calls / `LoadingProgress.Event` / `ev.raise - ev.handlers - ev.lp` (Push/TryPop, try/catch, profiler bookkeeping, argument evaluation) |
| `pad4est` | diagnostic-only extra timing of 4x `GamePad.GetState(0..3)` per Update (run before `RunnerEnter`, so not charged to `total`); estimates the 4 game calls in `GameRunner.Update` |
| `gc` | `GC.CollectionCount(0/1/2)` delta of the window |
| `max ...` | worst single occurrence per listed slot |

Per-second print runs in `RunnerExit` after `runner.post` is recorded, so it is not charged to any
slot. `total` should track `fps-profile`'s `runner.upd - update` plus `og.pre + og.post` (which are
outside `base.Update` and therefore in the fps-profile `gap`). `update` should match the fps-profile
`update` slot (sanity check for the profiler itself).

## 3. Concrete costs found in the code (what the profiler splits)

1. **`LoadingProgress.Event` per handler per event** (`Framework/Events/ManagedEvent.cs`,
   `Hosting/LoadingProgress.cs`): every `ManagedEvent.Raise` called
   `LoadingProgress.Event(EventName, i+1, count, SourceMod?.DisplayName)` for each handler. With
   `STARDEWMAPI_NX_LOADING_PROGRESS` (stage_bake's `-p:StardewMapiModContentPath`) that built
   `"GAME EVENT " + eventName` / `eventName + " " + modName` **before** `LoadingScreen.Progress`
   checked `_active`, i.e. one new string + concat per handler per event for the entire run, although
   the loading screen is only active during startup. With the 28-mod pack this is per tick on every
   `UpdateTicking`/`UpdateTicked` handler (plus input/menu/world events when they fire).
2. **Watchers ran twice** (`Framework/WatcherCore.cs`): `LocationsWatcher` is in the `Watchers` list
   (`WatcherCore.cs:78`) and was updated/reset again after the loop (`:108`, `:117`). Every tick
   `WorldLocationsTracker.Update()` and `Reset()` walked all tracked locations (with SVE, 100+
   `LocationTracker`s, each with 7 watchers and chest watchers) twice.
3. **`PlayerTracker` LINQ/allocations every tick** (`Framework/StateTracking/PlayerTracker.cs`):
   `GetInventory()` (`Player.Items.Where(n => n != null).Distinct().ToDictionary(...)`) was called in
   `Update()` and again in `TryGetInventoryChanges()` (via `PlayerSnapshot.Update`), plus
   `TryGetInventoryChanges` built two `HashSet<Item>` and `PreviousInventory.Keys.Union(current.Keys)`,
   and `SnapshotItemListDiff.TryGetChanges` did `stackSizes.Where(...).ToArray()`, `.Any()`,
   `added.ToArray()`, `removed.ToArray()`, `sizesChanged.Select(...).ToArray()` on every tick even when
   nothing changed (the common case). ~4 dictionaries + sets + arrays + iterators per tick.
4. **Per-location watcher/snapshot overhead** (`Framework/StateTracking/LocationTracker.cs`,
   `WorldLocationsTracker.cs`, `Snapshots/*.cs`): `LocationTracker.Update()` called `Update()` on 7
   event-driven watchers (`NetCollectionWatcher`/`NetDictionaryWatcher.Update` only does
   `AssertNotDisposed()`), called `UpdateChestWatcherList` even with empty added/removed, and
   `ChestTracker.Update` ran its loops unconditionally. `LocationTracker.IsChanged` and
   `WorldLocationsTracker.IsChanged` used LINQ `.Any(...)` over lists/dictionaries;
   `GetLocationsWhoseBuildingsChanged` checked all 7 watchers per location via `watcher.IsChanged`
   although it only consumes `BuildingsWatcher`; `Reset()` used a `yield` iterator (`GetWatchers`);
   `WorldLocationsSnapshot.Update` iterated `IEnumerable` (boxed dictionary enumerator);
   `SnapshotListDiff.Update` cleared/AddRange'd 7 lists per location per tick even when unchanged.
5. **`SInputState.TrueUpdate` allocations** (`Framework/Input/SInputState.cs`): per tick allocated a
   new `HashSet<SButton>` from `keyboard.Concat(mouse).Concat(controller)` (3 iterator state machines
   + 2 `Concat` enumerators), a new `Dictionary<SButton, SButtonState>` in `DeriveStates`, and
   `IsAnyDown` used LINQ `Any`. The three builders' `GetPressedButtons()` are `yield` iterators.
6. **Closure allocations in the update chain** (`SGame.Update`, `SGameRunner.Update`):
   `() => base.Update(gameTime)` created a display class + `Action` twice per Update, captured by
   `OnUpdating`/`OnGameUpdating` (`Action<..., Action>`).
7. **Small per-tick LINQ/duplicate lookups** (`SCore.OnPlayerInstanceUpdating`,
   `DeprecationManager.PrintQueued`): `this.ScreenCommandQueue.Value.Any()` evaluated `Value` twice
   and used LINQ `Any`; `QueuedWarnings.Any()` on an `IList` every `OnGameUpdating`.
8. **Not in the SMAPI fork (measured, not changed here)**: mod handler execution time (`ev.handlers`
   minus `ev.overhead`), and `GameRunner.Update` outer code (`runner.pre`, `pad4est`,
   `GameStateQuery.Update`, `LoadInstance`/`SaveInstance`, `base.Update` components). If `pad4est`
   or `runner.pre` is a large share on bp42, that needs a game-side/GamePatcher or MonoGame change,
   not SMAPI.

## 4. Changes

Submodule `external/Switch-Smapi` (`58d4864` + `8a47d9f`, 21 files):

* `Framework/UpdateProfiler.cs` (new): slots, `RunnerEnter/SGameEnter/SGameExit/RunnerExit`,
  `MeasureGamePads`, `EndEvent`, one-second window print + top-16 event line, `gc` delta.
* `Framework/UpdateTuning.cs` (new): `FastUpdate` kill switch (`STARDEWMAPI_SMAPI_FAST_UPDATE=0`
  restores the legacy paths).
* `Framework/SGameRunner.cs`, `Framework/SGame.cs`, `Framework/SCore.cs`: profiler boundaries;
  `OnUpdating`/`OnGameUpdating` take `GameTime` directly (`Action<GameTime>` /
  `Action<SGame, GameTime>`) and call new internal `RunBaseUpdate(GameTime) => base.Update(gameTime)`,
  removing the per-tick closure/delegate; `ScreenCommandQueue.Value` read once + `Count > 0`.
* `Framework/Events/ManagedEvent.cs`: `LoadingProgress.Event` timing + `EndEvent` attribution
  (incl. the `Action` overload); `handler.SourceMod!` removes the CS8604 warning.
* `Hosting/LoadingProgress.cs`: `Event` returns immediately when `!LoadingScreen.IsActive` before
  building the label string.
* `Framework/Deprecations/DeprecationManager.cs`: `QueuedWarnings.Count == 0`.
* `Framework/Input/SInputState.cs`, `IInputStateBuilder.cs`, `KeyboardStateBuilder.cs`,
  `MouseStateBuilder.cs`, `GamePadStateBuilder.cs`: `CollectPressedButtons(ISet<SButton>)` on the
  builders; `TrueUpdate` fast path reuses `ReallyDownBuffer`/`PressedButtonsBuffer` and swaps two
  button-state dictionaries (`DeriveStatesFast`); legacy body kept as `TrueUpdateLegacy` under the
  kill switch; `IsAnyDown` loop.
* `Framework/WatcherCore.cs`: removed the duplicate `LocationsWatcher.Update()`/`Reset()` (it is
  already in `Watchers`).
* `Framework/StateTracking/PlayerTracker.cs`: reusable `PreviousInventory`/`CurrentInventory`
  dictionaries (`CollectInventory` loop, buffer swap on `Reset`), fast `TryGetInventoryChanges`
  comparing the two dictionaries and allocating arrays only when something changed; legacy LINQ path
  kept under the kill switch.
* `Framework/SnapshotItemListDiff.cs`: `TryGetChanges` without LINQ; scans `stackSizes` for changed
  stack sizes, returns `false` with no allocation when unchanged, fills arrays only on change.
* `Framework/StateTracking/LocationTracker.cs`: `IsChanged` loop; `ChestWatchers` concrete
  `Dictionary`; fast `Update` skips the 7 event-driven watcher `Update()` calls and calls
  `UpdateChestWatcherList` only when `ObjectsWatcher.IsChanged`; concrete chest loops.
* `Framework/StateTracking/ChestTracker.cs`: `Update` early-outs when `InventoryWatcher.IsChanged`
  is false (Added/Removed/StackSizes already up to date).
* `Framework/StateTracking/WorldLocationsTracker.cs`: concrete `LocationDict.Values` loops,
  `LocationTrackers` internal view, loop `IsChanged`, `GetLocationsWhoseBuildingsChanged` checks
  `BuildingsWatcher.IsChanged` only, `Reset` without `yield` iterator.
* `Framework/SnapshotListDiff.cs`: early-out when unchanged and both lists already empty.
* `Framework/StateTracking/Snapshots/WorldLocationsSnapshot.cs`: iterate concrete
  `LocationTrackers`.

Main repo:

* `src/native/main.c`: launcher flag files `/switch/StardewMAPI-nx/smapi-profile.flag`
  (`STARDEWMAPI_SMAPI_PROFILE=1`) and `/switch/StardewMAPI-nx/smapi-legacy-update.flag`
  (`STARDEWMAPI_SMAPI_FAST_UPDATE=0`); `aot_config.ini` `[mono] env` still wins (applied later).
  Syntax-checked with `aarch64-none-elf-gcc -fsyntax-only -std=gnu17 -Wall -Wextra -Wpedantic`
  (dummy `mono_aot_modules.h`; rc=0). `aot_config.ini` active env line unchanged.
* `docs/research/fps2-smapi.md`: this report.

## 5. Risks / behavior notes

* Fast paths are selected at static init from `STARDEWMAPI_SMAPI_FAST_UPDATE` (default on). Setting
  the env var to `0` (or the SD `smapi-legacy-update.flag`) restores the exact legacy bodies for
  `SInputState.TrueUpdate` and `PlayerTracker.Update/Reset/TryGetInventoryChanges`. Other changes
  are mechanical (loops/early-outs) with no switch; all preserve public SMAPI API and event
  semantics.
* `SInputState` fast path reuses buffers/dictionaries; `ButtonStates` still exposes the same
  `IDictionary<SButton, SButtonState>` view for the current tick (`ButtonsChangedEventArgs`'s lazy
  lookup reads the current dictionary as before). Override handling order and `DeriveState` logic
  are unchanged.
* `PlayerTracker` fast path compares `PreviousInventory` vs the inventory collected in `Update()`;
  `Reset()` swaps buffers and marks the current buffer stale, and `TryGetInventoryChanges()` refills
  it if called between `Reset()` and the next `Update()`. Added/removed array order follows
  dictionary iteration instead of `HashSet` order (order was never guaranteed).
* Removing the duplicate `LocationsWatcher.Update()/Reset()` changes behavior only on a tick where
  the location list changed: previously the second pass re-created the freshly added
  `LocationTracker` and re-recorded its location as removed; now it is updated once.
* `LocationTracker.Update` fast path skips `Update()` on the 7 event-driven watchers (their `Update`
  only checks disposal) and `ChestTracker.Update` early-outs when the inventory watcher reports no
  slot changes; stack-size changes are still detected in `TryGetInventoryChanges` via `StackSizes`.
* `SnapshotItemListDiff.TryGetChanges` output arrays/order match the LINQ version (changed stack
  sizes enumerated from `stackSizes` in dictionary order).
* AOT/trimming: `UpdateProfiler` uses only `Stopwatch.GetTimestamp`, `Console.WriteLine`,
  `StringBuilder`, `GC.CollectionCount`, `Environment.GetEnvironmentVariable`, `GamePad.GetState`
  (all already used by the Switch build/game). Reachable from `SGameRunner.Update`/`SCore`, so kept
  by the extra-library trim. No new P/Invoke, no game patch, no MonoGame/libmgruntime change.
* If `STARDEWMAPI_SMAPI_PROFILE` is enabled, `MeasureGamePads` adds 4 extra `GamePad.GetState` calls
  per Update (diagnostic only); disable the flag for normal runs.

## 6. Rebuild / verify

SMAPI no-JIT build (Docker, Linux paths, matches how the current bin was produced):

```bash
docker run --rm \
  -v "<repo>:/work" \
  -v "<user>/.nuget/packages:/root/.nuget/packages" \
  -v "C:/Program Files (x86)/Steam/steamapps/common/Stardew Valley:/game:ro" \
  -v "<repo>/src/StardewMAPI.Nx.ModContent/bin/Release/net6.0:/modcontent:ro" \
  -w /work --entrypoint /bin/bash stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 -c \
  "dotnet build external/Switch-Smapi/upstream/SMAPI/src/SMAPI/SMAPI.csproj -c Release \
     -p:GamePath=/game -p:CopyToGameFolder=false -p:SMAPI_NO_JIT=true \
     -p:StardewMapiModContentPath=/modcontent/StardewMAPI.Nx.ModContent.dll -t:Rebuild"
```

(Windows local build works too: `dotnet build ... -p:GamePath="C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" -p:CopyToGameFolder=false -p:SMAPI_NO_JIT=true -p:StardewMapiModContentPath="<repo>\src\StardewMAPI.Nx.ModContent\bin\Release\net6.0\StardewMAPI.Nx.ModContent.dll" -t:Rebuild`; its embedded PDB differs in size from the Linux build, IL is the same. The worktree needs `native/monogame-compat/out/MonoGame.Framework.dll` copied from main for the solution build.)

Built here (Docker): `external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll`
1,054,208 B, SHA-256 `b22ac90beb36e2a6739b403e01f373a38378bcdee8ca598f26a0fd8b75ea2790`
(0 errors, 13 baseline warnings; the pre-existing CS8604 warning in `ManagedEvent.cs` is gone).
`SMAPI.Toolkit.dll` / `SMAPI.Toolkit.CoreInterfaces.dll` unchanged.

Solution: `dotnet build StardewMAPI-nx.sln -c Release` -> 0 warnings, 0 errors;
`dotnet test StardewMAPI-nx.sln -c Release --no-build` -> 15 test assemblies, 1706 tests, 0 failed
(Core 110, NativeStubs 70, Xnb 91, SwitchAssets 65, Analyzer 56, ContentReaders 64, Packaging 32,
SaveSerialization 24, ModContent 322, Gui.Core 237, GamePatcher 211, Proxies 60, Baking 84,
Patcher 66, Cli 214).

### What the coordinator must copy/rebuild for bp42

1. Submodule commit `8a47d9f` (with `58d4864`) is already fetched into the main checkout's
   submodule repo as branch `feat/fps2-smapi` (`git -C external/Switch-Smapi checkout feat/fps2-smapi`
   or merge it into the submodule `main`), and the parent branch's gitlink points at it.
2. Rebuild `StardewModdingAPI.dll` with the command above (the DLL is git-ignored; the build in this
   worktree is at `external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/`). `stage_bake.sh`
   picks it from that default path (or `--smapi-dir`), patches it into `aot-inputs`, and
   `stage_aot.sh`/`stage_link.sh` recompile/trim/link it into the NRO - so the **bake -> aot -> link
   -> package (NRO/NSP)** stages must be re-run. No `0Harmony`, `SMAPI.Toolkit`, MonoGame,
   `libmgruntime.a`, or GamePatcher pass changes are needed.
3. `src/native/main.c` changed (two SD flag files): `stage_link.sh` compiles the launcher into the
   NRO, so the link stage picks it up; no separate `stage_prepare`/`patch` change.
4. Optional on SD for bp42: create empty `/switch/StardewMAPI-nx/smapi-profile.flag` (profiler lines)
   and, for the A/B, `/switch/StardewMAPI-nx/smapi-legacy-update.flag` (legacy paths) - remove the
   legacy flag for the fast path. `mgruntime-profile.flag` still works independently.

## 7. Expected effect (to be confirmed on bp42)

Estimates only (no Switch hardware here; per-Update times on the A72 are dominated by call/allocation
costs on Mono AOT):

* `LoadingProgress.Event` early-out: removes one string concat + call per handler per event; with
  tens to ~200 handler invocations per tick across `UpdateTicking`/`UpdateTicked` this is the largest
  single SMAPI-side saving (order of 0.2-1+ ms/Update on the 28-mod pack; `ev.lp`/`lp=` in bp42 gives
  the exact number).
* Watchers: removing the duplicate `WorldLocationsTracker` update/reset + skipping 7 no-op watcher
  updates per location + `PlayerTracker`/`SnapshotItemListDiff` allocation-free paths: order of
  0.2-1+ ms/Update depending on tracked locations/chests (`watch.upd`/`watch.snap`/`watch.reset`
  in bp42).
* `SInputState` allocation-free update + closure removal: order of 0.05-0.3 ms/Update.
* Remaining `runner.upd - update` after these is expected to be mostly `ev.handlers` (mod code) and
  `ev.overhead`; `runner.pre`/`pad4est` tells whether the 4x `GamePad.GetState` or other
  `GameRunner.Update` outer code is worth a game-side patch.

On bp42, compare `smapi-profile: total` to `fps-profile` `runner.upd - update` (should be close,
difference = `og.pre + og.post` plus boundary placement) and use the per-event line to rank mod
handler cost per event; run once with `smapi-legacy-update.flag` and once without for the A/B.
