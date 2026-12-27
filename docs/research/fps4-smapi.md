# SMAPI watcher + event-raise optimization (`feat/fps4-smapi`)

Date: 2026-12-27. Branch `feat/fps4-smapi` from `main` `249f976`.
Submodule `external/Switch-Smapi`: branch `feat/fps4-smapi`, commit `f9369a6` (parent `8a47d9f`).
No hardware run was available to this agent; numbers below are from the bp42 log and the
expected effect comes from removing the measured work. Confirm on bp43 with `smapi-profile.flag`.

## 1. bp42 breakdown (`fpslogs4/launcher-20261227-025929.log`)

`smapi-profile:` average lines, farm gameplay (`ticks >= 55`, `update` 2.5-7 ms/tick; 19 windows):

| slot | us/tick (avg) | min-max | ms/s at 60 ticks |
|---|---:|---:|---:|
| `watch.snap` | **1399** | 14-1702 | ~84 |
| `watch.upd` | **641** | 49-800 | ~38 |
| `watch.reset` | **540** | 4-841 | ~32 |
| **watchers total** | **~2580** | | **~155** |
| `tick.post` (UpdateTicked raise + mod code) | 653 | 38-859 | ~39 |
| `ev.raise` / `ev.handlers` | 888 / 785 | | ~53 / ~47 |
| `ev.lp` (`LoadingProgress.Event`) | 29 | 13-32 | ~1.8 |
| `ev.overhead` (`ev.raise - ev.handlers - ev.lp`) | 73 | 32-81 | ~4.4 |
| `pre.world` | 124 | | ~7.4 |
| `pre.in` | 76 | | ~4.5 |
| `input` | 62 | | ~3.7 |
| `tick.pre` | 32 | | ~1.9 |
| `runner.pre` (`GameRunner.Update` outside SMAPI) | 22 | | ~1.3 |
| `pad4est` (4x `GamePad.GetState` estimate) | 12 | | ~0.7 |
| `update` (`Game1.Update`) | 5158 | 3288-6411 | ~309 |
| `total` (`SGameRunner.Update`) | 8772 | | ~526 |

`smapi-profile-events:` top events: `GameLoop.UpdateTicked` r=60 h=660 (mod handlers ~0.79 ms/tick),
`Display.RenderedWorld` r=60 h=120 (~3 ms/s), `Display.RenderingStep`/`RenderedStep` r=660 h=660 each
(~2.2-2.5 ms/s each), `Input.ButtonsChanged` (~2 ms/s), `GameLoop.UpdateTicking` (~1.6-2 ms/s), etc.

**Profiler bug in bp42:** `og.post` ≈ total and `runner.post` ≈ -total in every line. In
`SCore.OnGameUpdatingImpl` the `profilePost` timestamp was taken before `this.Game.RunBaseUpdate(gameTime)`
instead of before `UpdateCrashTimer.Reset`. Fixed in `f9369a6`; in bp43 `og.post` is again tiny and
`runner.post` is positive (`runner.pre/post/og.pre/post/total` were still correct in bp42).

### 1.1 Why watchers cost ~2.6 ms/tick

The 58d4864 fast paths still walked **every tracked location and every watcher every tick**:

* `WorldLocationsTracker.Update()` looped all `LocationTracker`s (SVE has 100+ loaded locations),
  each `LocationTracker.Update()` called `ObjectsWatcher.IsChanged` and looped all chest trackers;
  `LocationTracker.Reset()` looped 7 watchers + all chests, and `ChestTracker.Reset()` rewrote the
  `StackSizes` dictionary of **every item of every chest every tick** (`foreach StackSizes.Keys:
  StackSizes[item] = item.Stack`), while `WatcherCore` reset every location each tick.
* `WorldLocationsSnapshot.Update()` called `LocationSnapshot.Update()` for every location: 7
  `SnapshotListDiff.Update(ICollectionWatcher)` calls (each evaluated `watcher.IsChanged`,
  `watcher.Removed` and `watcher.Added` via interface dispatch before the early-out), `ChestItems.Clear()`
  and `TryGetInventoryChanges` for every chest, which called `SnapshotItemListDiff.TryGetChanges`
  and scanned the chest's `StackSizes` (`IDictionary` -> boxed enumerator) to detect stack-size changes
  every tick. It also ran `GetMissingLocations()` (a full dictionary scan with `ObjectReferenceComparer`)
  every tick even when no location was added or removed.
* `PlayerTracker.Update()` rebuilt the inventory dictionary (`Clear` + 36 `ContainsKey`/inserts) every
  tick and `TryGetInventoryChanges()` compared all keys twice (~70 dictionary lookups) every tick even
  when the inventory had not changed.
* `SCore` pre-world events iterated all `state.Locations.Locations` snapshots every tick even when
  nothing changed.

## 2. Changes (submodule `f9369a6`, 16 files)

### 2.1 Dirty-tracked locations/chests/snapshots (fast path, default)

* `NetCollectionWatcher`/`NetDictionaryWatcher`: new optional `onChanged` callback invoked from the
  net field `OnValueAdded`/`OnValueRemoved` handlers (constructor + `WatcherFactory` overloads).
* `InventoryWatcher`: optional `onChanged` callback invoked from `OnSlotChanged`/`OnInventoryReplaced`;
  `WatcherFactory.ForInventory` returns the concrete `InventoryWatcher` and takes `onChanged`.
* `LocationTracker`: `Owner`, `IsDirty`, `IsDetached`, `MarkDirty()`. All 7 net watchers and every
  `ChestTracker` created by the tracker receive `MarkDirty` (only when `FastUpdate` is on; legacy has
  `onChanged == null`). `MarkDirty` registers the tracker once in the owner's `DirtyTrackers` list;
  `Reset()` clears `IsDirty`; `Dispose()` sets `IsDetached` and detaches from the owner.
* `WorldLocationsTracker`: keeps `DirtyTrackers` and `LocationsVersion` (incremented on tracked
  location add/remove). `Update()` fast path polls the list watchers, updates only dirty trackers,
  processes location list changes, and checks `BuildingsWatcher.IsChanged` only on dirty trackers
  (`GetDirtyLocationsWithBuildingsChanged`). `Reset()` resets only dirty trackers and clears the list.
  New/added locations are marked dirty so their snapshot gets created. Legacy `UpdateLegacy()`,
  `GetLocationsWhoseBuildingsChanged()` and full `Reset()` are kept for `STARDEWMAPI_SMAPI_FAST_UPDATE=0`.
* `ChestTracker`: concrete `Dictionary<Item,int> StackSizes`; subscribes to each tracked item's
  `Item.stack.fieldChangeVisibleEvent` (single cached `FieldChange<NetInt,int>` delegate + map from
  `NetInt` to `Item`) to flag stack-only changes (`StackDirty`) without polling; `HasPending` flag;
  `Update()` returns immediately when the inventory watcher has no slot changes; `Reset()` updates
  only `StackDirty`/`Added` stacks, unsubscribes removed items, and does nothing when `!HasPending`;
  `TryGetInventoryChanges()` scans only `StackDirty` for quantity changes and allocates arrays only
  when something actually changed; `Dispose()` unsubscribes all stack fields.
* `LocationSnapshot`: `Order`/`Stamp`/`IsActive`/`HasChanges`, concrete `Dictionary` `ChestItems`,
  `Update()` skips unchanged watcher lists via `SnapshotListDiff.Clear()` (no eager `Removed`/`Added`
  interface calls) and only asks pending chest trackers; `Clear()` resets diffs/chests without
  consulting watchers.
* `WorldLocationsSnapshot`: fast `UpdateFast()` refreshes only dirty trackers' snapshots, removes
  missing snapshots only when `LocationsVersion` changed (no per-tick dictionary scan), clears
  previously changed snapshots that were not refreshed this tick via `LocationSnapshot.Clear()`,
  maintains `ChangedLocations` (active snapshots in stable creation order) and exposes it internally.
  Legacy full-walk `Update()` is kept under `UpdateTuning.FastUpdate == false`.
* `SnapshotListDiff`: new `Clear()`; `Update(ICollectionWatcher<T>)` checks `IsChanged` once and calls
  `Clear()` instead of re-reading `Removed`/`Added` when unchanged.
* `ComparableListWatcher.Update()`: reusable `CurrentSet` swapped with `LastValues` (no `HashSet` +
  LINQ allocations for active mine/volcano lists).
* `SCore`: pre-world per-location events now iterate `state.Locations.ChangedLocations` in fast mode
  through a shared `RaiseLocationChangedEvents(LocationSnapshot, EventManager)` helper; legacy mode
  still iterates all `Locations`. `WorldLocationsTracker.IsLocationListChanged` uses `Count`.

### 2.2 Incremental player inventory

* `PlayerTracker`: subscribes to `Player.Items` (`Inventory.OnSlotChanged` / `OnInventoryReplaced`)
  and to each baseline item's `Item.stack.fieldChangeVisibleEvent`; any of these sets
  `InventoryHasChanges`. `Update()` polls only `LocationWatcher` (the 6 skill `NetValueWatcher`s are
  event-driven and their `Update()` only checks disposal), rebinds if the `Inventory` instance was
  replaced, and re-collects (`CollectInventory` index loop, no LINQ/enumerator allocation) only when
  marked dirty. `TryGetInventoryChanges()` returns `false` immediately when nothing changed; otherwise
  it compares the previous baseline with the collected inventory (same added/removed/quantity-changed
  semantics as before). `Reset()` swaps buffers, clears the dirty flag and aligns item subscriptions
  with the new baseline; `Dispose()` unsubscribes. Legacy dictionary path kept under the kill switch.

### 2.3 Event raising + profiler

* `LoadingProgress`: new `ActiveCached` property (when active rechecks through `Active`; when inactive
  refreshes at most every 250 ms). `ManagedEvent.Raise` checks it once per raise and only calls
  `LoadingProgress.Event` (and evaluates `SourceMod.DisplayName`) while a loading session is active,
  removing the per-handler cross-assembly call during gameplay (bp42: `ev.lp` ~29 us/tick, ~1800 raises/s).
* `ManagedEvent.Raise`: single `bool profile = UpdateProfiler.Enabled` check per raise; Stopwatch
  reads only when profiling is on; `LoadingProgress.Event` call skipped per handler when inactive;
  profile bucket cached per `ManagedEvent` (`ProfileStat`) so no string dictionary lookup per raise;
  handler/loading ticks accumulated locally and reported via `UpdateProfiler.EndEvent(stat, ...)`.
  Priority sorting, cached handler arrays, add/remove during raise, error isolation and the
  `HeuristicModsRunningCode` Push/TryPop stack are unchanged.
* `UpdateProfiler`: `GetEventStat`, `AddTicks`, `EndEvent(stat, ...)`; `SCore` `profilePost` now starts
  after `RunBaseUpdate` (fixes bp42 `og.post`/`runner.post` attribution).

## 3. Kill switch / compatibility

* `STARDEWMAPI_SMAPI_FAST_UPDATE=0` (or SD flag `/switch/StardewMAPI-nx/smapi-legacy-update.flag`)
  keeps the legacy behavior for the structural changes: `WorldLocationsTracker.UpdateLegacy()`/
  full `Reset()`, `WorldLocationsSnapshot` full-walk `Update()`, full `LocationTracker` watcher
  `Update()`, legacy `ChestTracker` stack scan/`Reset()` (no stack-event subscriptions, `HasPending`
  always true), legacy `PlayerTracker` dictionary collection/compare (no inventory/stack subscriptions)
  and legacy `SCore` per-location loop over all snapshots. Callbacks are not registered in legacy
  mode, and `ComparableListWatcher` legacy branch is kept.
* Fast paths preserve mod-visible events: `InventoryChanged` (added/removed/quantity changed),
  `ChestInventoryChanged`, `ObjectListChanged`/`BuildingListChanged`/`TerrainFeatureListChanged`/etc.
  with per-location events raised only for snapshots with `IsChanged` (same as before, unchanged
  snapshots would have raised nothing), `LocationListChanged`, `Warped`, `CursorMoved`,
  `ButtonsChanged` etc. Location snapshot order for per-location events is preserved by `Order`.
* Risk areas to watch on bp43: stack-field subscriptions rely on `Item.stack.fieldChangeVisibleEvent`
  firing for stack changes (it does whenever a `NetInt` has a visible-change subscriber; same mechanism
  as `NetValueWatcher`), and `Player.Items` replacement rebinds subscriptions. If any inventory/chest
  stack change is missed or duplicated, run the same build with `smapi-legacy-update.flag` to compare
  against the known-good path. `DirtyTrackers` entries for removed/disposed trackers are skipped via
  `IsDetached` and dropped on the next `Reset`. `WorldLocationsSnapshot.ChangedLocations` list is sorted
  only when more than one location changes in a tick. `UpdateProfiler` remains diagnostic-only;
  `MeasureGamePads` still adds 4 extra `GamePad.GetState` calls per Update while profiling is enabled.

## 4. Build / verify

SMAPI no-JIT build (Docker, same command as `fps2-smapi.md`): 0 errors, 13 baseline warnings.
Artifacts produced here:
`external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll`
1,064,448 B, SHA-256 `9078ca9dcc3b16f0a8f66e744ce5ed200630a9bcdb93f38524ba3d1bcfe198e9`
(`SMAPI.Toolkit.dll` / `CoreInterfaces.dll` unchanged).

Host solution: `dotnet build StardewMAPI-nx.sln -c Release` -> 0 warnings, 0 errors.
`dotnet test StardewMAPI-nx.sln -c Release --no-build` -> 15 test assemblies, 1743 tests, 0 failed
(GamePatcher 230, ModContent 331, Cli 214, Patcher 75, ...). Note for a fresh worktree: building the
solution first leaves the `FixtureStardewModdingApi` ProjectReference built in Debug in
`tests/StardewMAPI.Nx.GamePatcher.Tests` (pre-existing solution/fixture configuration quirk, so 6
`SmapiLazyTilesheetProbePassTests` fail against the Debug fixture); running
`dotnet build tests/StardewMAPI.Nx.GamePatcher.Tests/StardewMAPI.Nx.GamePatcher.Tests.csproj -c Release`
before `dotnet test --no-build` builds the Release fixture and all 1743 tests pass. This is unrelated
to the SMAPI submodule changes (tested identical on the 249f976 source).

### bp43 artifacts

1. Submodule commit `f9369a6` (already fetched into the main checkout's submodule repo as branch
   `feat/fps4-smapi`; parent gitlink points at it). `git -C external/Switch-Smapi checkout
   feat/fps4-smapi` or merge into the submodule `main`.
2. Rebuild/copy `StardewModdingAPI.dll` from the path above (SHA-256 `9078ca9d...`, 1,064,448 B) and
   re-run **bake -> aot -> link -> package**; no `main.c` change this round (flags
   `smapi-profile.flag` / `smapi-legacy-update.flag` already in `main` `249f976`), no MonoGame /
   `libmgruntime.a` / GamePatcher pass changes.
3. For bp43 keep `/switch/StardewMAPI-nx/smapi-profile.flag`; A/B with `smapi-legacy-update.flag`.

## 5. Expected effect per tick (to be confirmed on bp43)

* Watchers (bp42 ~2.58 ms/tick): on a farm tick with no location/chest/inventory changes the fast
  path does: 8 root watchers, 3 location-list watchers, 0 dirty locations (just the list checks + the
  `BuildingIndoors` loop), `PlayerTracker` reference/flag checks, sparse snapshot updates and resets.
  Expected **~0.05-0.25 ms/tick** (saving ~2.3-2.5 ms/tick); ticks with changes scale with the number
  of changed locations/items rather than the ~100+ tracked locations and all chest items. Target
  < 0.5-1.0 ms/tick total is comfortably met for steady gameplay.
* Event raising: `ev.lp` ~29 us/tick -> ~1-2 us/tick (no per-handler `LoadingProgress.Event` calls when
  loading screen inactive); `ev.overhead` ~73 us/tick -> expected ~35-50 us/tick with the lighter
  profiler probes/cached stat; mod handler time (`ev.handlers` ~0.79 ms/tick on `UpdateTicked`) is
  unchanged.
* `pre.world` (~124 us/tick) drops because `SCore` iterates only `ChangedLocations` (empty on most ticks).
* Combined expected saving **~2.3-2.6 ms/tick** on the bp42 farm profile (total `smapi-profile` ~8.8 ->
  ~6.2-6.5 ms/tick, of which `Game1.Update` is ~5.2 ms), i.e. ~30% of the measured SMAPI+update tick.
  If bp43 shows `watch.upd`/`watch.snap`/`watch.reset` still above ~0.2 ms/tick, check how many
  locations are dirty per tick (frequent object/NPC/terrain changes in the current SVE location) and
  whether `BuildingIndoors` or chest-slot events dominate.
