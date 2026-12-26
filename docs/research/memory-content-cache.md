# Memory: lazy tilesheets + generic content-cache eviction (`feat/fps-mem`)

Date: 2026-12-26. Branch `feat/fps-mem` (base `main` `ce76313`; references
`docs/research/fps-optimization-research.md`, merged on main as `2bcac1b`). Target: the
lightweight **28-mod pack** ("Stardew Valley сборка 2"), hardware build `bp40`
(newlib 1362 / 1490 MB used at farm end, managed ~718 MB). The 137-mod bigpack is not a required
target; it currently does not fit in the 3.1 GB app heap.

**Status:** implemented + host-verified (GamePatcher on real `Stardew Valley.dll` / `xTile.dll`,
real compat `MonoGame.Framework.dll` rebuilt in the pinned container, new unit/IL tests green).
No AOT/link build and no hardware run in this task; the on-device A/B is one `[mono] env` line
(`STARDEWMAPI_CONTENT_CACHE=0`) away and is described in §8.

> **Integrated on `feat/perf-integrate`** (see [`fps-integration.md`](fps-integration.md)): the
> `content-cache` pass, `ContentCacheTuning`, compat `ContentEviction` patch and xTile lazy tilesheet
> pass are merged together with the FPS render/CPU diagnostics; compat `MonoGame.Framework.dll` was
> rebuilt clean with `MONOGAME_COMPAT_CLEAN_SRC=1` (`793,088 B`, sha256
> `d2e4d1449ee3195f9480e4d82c55290b9630865dd1f3198edd63aaf850149bde`). `content-cache:` lines,
> `mg-profile:` and `fps-profile:`/`fps-profile-max:` appear in the same launcher log; enable the
> native profiler with the SD flag file `/switch/StardewMAPI-nx/mgruntime-profile.flag`.

---

## 1. Where the memory goes (evidence)

Hardware log: `%TEMP%\opencode\fpslogs2\launcher-20261226-100503.log` (bp40, 28 mods, new game).

| point | newlib (`mem: newlib used=`) | managed (`managedMB=`) |
|---|---:|---:|
| heap split (`libnx heap` / `mono heap` lines) | 1490 MB | 1678 MB |
| title ready (`elapsed=39.5s assets=109`) | 437 MB | 209 MB |
| `load.newgame.begin` | 445 MB | 342 MB |
| end of `load.newgame.addlocations` (56.5 s) | **1220 MB** (+775) | (grows during the same loop) |
| `hide LOADING FARM` (`elapsed=68.0s assets=725`) | 1223 MB | **718 MB** |
| farm ready (30 s later) | **1362 MB** (91 % of 1490; free 20 MB) | 718 MB |

`load.newgame.addlocations` = 56.5 s of the 60.4 s new-game load; `load.newgame.farm` 3.4 s,
`load.locations` 6.4 s. Newlib grows in ~257 MB steps during `addlocations`
(446 → 704 → 706 → 963 → 1220 MB, jumps right after assets #23, #326 and #449) — consistent with
the NVK/VMA GPU memory coming from the newlib heap in large slabs that only become reclaimable
when empty. The 28-mod pack ends with **~128 MB newlib headroom**; the 137-mod pack exhausted both
heaps during world creation.

### 1.1 Why world creation uploads every tilesheet

Decompiled desktop `Stardew Valley.dll` 1.6.15.24356 + `xTile.dll` 1.0.0.0:

* `Game1.loadForNewGame` → `AddLocations()` creates every `Data/Locations` entry with
  `CreateOnLoad` (79 locations in vanilla) → `new GameLocation(mapPath, name)` → `reloadMap()` →
  `GameLocation.loadMap` (line ~1941):
  `getMapLoader().Load<Map>(mapPath)` → `updateSeasonalTileSheets(map)` → `map.LoadTileSheets(Game1.mapDisplayDevice)`.
* `GameLocation.updateSeasonalTileSheets` (line ~16442) runs for every outdoor location:
  `map.DisposeTileSheets` → per sheet `tileSheet.ImageSource = GetSeasonalTilesheetName(...)` +
  `Game1.mapDisplayDevice.LoadTileSheet(tileSheet)` in try/catch (reverts the name when the
  seasonal asset fails) → `map.LoadTileSheets`. It is also called from
  `Game1.setGraphicsForSeason` for **every** location on load and on each season change.
* `xTile.Map.LoadTileSheets(displayDevice)` loops **all** sheets → `XnaDisplayDevice.LoadTileSheet(sheet)`
  → `m_contentManager.Load<Texture2D>(sheet.ImageSource)` (`m_contentManager` = `Game1.content`,
  i.e. SMAPI's `GameContentManager`) and stores it in `m_tileSheetTextures[sheet]`.
  `XnaDisplayDevice.DrawTile` already had a lazy miss path (`TryGetValue` → `LoadTileSheet` → indexer),
  but nothing reached it for non-current locations because `loadMap`/`updateSeasonalTileSheets`
  loaded everything eagerly.
* The loaded `Texture2D` stays in `ContentManager.loadedAssets` **and** in
  `m_tileSheetTextures` forever (`Game1.content` is not unloaded on return to title; SMAPI's
  `ContentCache` wraps the very same `LoadedAssets` dictionary, and SMAPI keeps only weak
  `Disposable` references). Vanilla has 48 distinct tilesheet assets / 246 `LoadTileSheet` calls for
  79 locations (28 MB decompressed XNB, `asset-load-perf.md` §3.1); the mod pack adds many larger
  mod/CP tilesheets (bp40 log: 616 `OnAssetLoaded` events during farm load, `MAPS/ZGRANDPASFARM_CANOPYSHADOW`,
  `MAPS/HIGHLANDSCAVERN_*`, `MAPS/CUSTOM_FORBIDDENMAZE`, ...).

So at the moment the farm appears, textures for ~80 never-visited locations are resident on the
GPU. That is the largest part of the 775 MB newlib growth in `addlocations` and the reason the
28-mod pack sits at 91 % newlib usage before the player has moved once.

### 1.2 What cannot be freed generically

* `xTile.Map` objects (Tbin parsed layers/tiles) for all locations and `xTileContent` cache:
  managed heap, referenced by `GameLocation.map` from every live location and by game code that
  touches `location.map` directly (`Game1.DrawWorld`, `SaveGame`, mods). Not touched here.
* Anything a game object or a mod holds a strong reference to (textures in `Game1`, NPC sprites,
  `Data/*` dictionaries, CP token data, mod caches). The evictor below never disposes such assets;
  it restores their cache entry instead (weak-reference test).
* Native mgruntime caches (XACT wave banks, Ogg PCM buffers): already lazy/LRU
  (`monogame-audio-lazy.patch`).

### 1.3 Notes from `docs/research/fps-optimization-research.md`

* §1.3 "Unbounded texture caches without invalidation" and "Global `GC.Collect` / heap-walk metrics
  in frame code" — the evictor must be bounded and must not run a GC per frame; this implementation
  runs a sweep only on an explicit trigger (newlib pressure or released-sheet count) with a
  cooldown, only in the playing mode, and logs the cost (`content-cache: sweep ... ms=`).
* "Texture/graphics resource creation on workers" — all loads/evictions/preloads stay on the main
  thread (Draw entry).
* §3.8 `RenderTargetUsage.DiscardContents` for the lightmap, §4.2 SGen parameters
  (`nursery-size=32m`, `remset-copy-clear-par`, `no-lazy-sweep`, ...) are orthogonal to the memory
  ceiling and not changed here (`aot_config.ini` stays `nursery-size=16m,minor=simple-par`).

---

## 2. Implemented design

Three cooperating pieces, all generic (no mod names, no mod-specific hacks):

### 2.1 xTile: lazy tilesheet loading + helpers (`xtile-draw-cache` pass, `xTile.dll`)

`src/StardewMAPI.Nx.GamePatcher/Patching/Passes/XtileDrawCachePass.cs` (extended; same pass id):

* `XnaDisplayDevice.LoadTileSheet(TileSheet)` no longer calls `ContentManager.Load<Texture2D>`
  (it removes an existing binding for the sheet and clears the one-entry `_lastTileSheet` cache).
  All `Map.LoadTileSheets(displayDevice)` callers (`loadMap`, `updateSeasonalTileSheets`,
  `ApplyMapOverride`, `setGraphicsForSeason`, warp preloads, minigames, ...) become cheap.
* `DrawTile` keeps the per-tile `_lastTileSheet`/`_lastTexture` cache and on a dictionary miss calls
  the new private `LoadTileSheetTexture(sheet)`:
  * `TryLoadTexture(string)` = `m_contentManager.Load<Texture2D>(source)` in try/catch returning
    `null` on failure;
  * on failure retries `GetSeasonalAlternative(source, season)` for `spring_`, `summer_`, `fall_`,
    `winter_` (same file name, first 7 characters of the file name replaced), and on success
    rewrites `sheet.ImageSource` to the name that loaded — the deferred equivalent of the
    `updateSeasonalTileSheets` try/revert fallback (authored seasonal maps keep working when a
    seasonal variant is missing);
  * stores the texture in `m_tileSheetTextures` and returns it; when every candidate fails it
    returns `null` without storing and `DrawTile` skips the tile (`tex != null && !tex.IsDisposed`)
    instead of throwing inside `DrawWorld`;
  * `DisposeTileSheet` keeps removing the binding and clearing the `_lastTileSheet` cache.
* New public helpers for the cache tuner: `PreloadTileSheets(Map)` (load every unbound sheet of a
  map) and `GetLoadedTileSheets()` (snapshot of bound `TileSheet`s).
* IL uses only existing assembly references (`System.Runtime` non-generic `IList`/`ICollection`/
  `IDictionary` for collection access; no new assembly reference, no `[DllImport]`).

Effect: a location's tilesheets are uploaded on first need, not at world creation; world creation
no longer touches any location tilesheet except the current location's.

### 2.2 Compat MonoGame: safe idle texture eviction (`monogame-content-eviction.patch`)

`native/monogame-compat/patches/monogame-content-eviction.patch` (15,215 B, applied last in
`build.sh`):

* `Content/ContentEviction.cs`: main-thread disposal queue (`EnqueueFinalized`, `Pump`,
  `HasPendingDisposals`). `Platform/Native/Texture.Native.cs` `Dispose(bool disposing)` now queues
  the texture when called from the GC finalizer (`disposing == false`) instead of calling
  `MGG_Texture_Destroy` on the finalizer thread, because that native function pushes into the
  graphics device's deferred-destroy queue (`destroyTextures`, later drained by the render thread),
  which is not thread-safe. Explicit `Dispose()` still releases immediately on the calling thread;
  `Pump()` calls `Dispose()` for queued textures on the main thread.
* `Content/ContentManager.Eviction.cs` (partial `ContentManager`):
  * `LoadedAssetCount`;
  * `SelectIdleAssets(Type assetType, ICollection<string> protectedNames, IList<string> extraCandidates, int maxCandidates, out int scanned)` —
    first the explicit candidates (e.g. tilesheets released by a map change), then idle cache
    entries of `assetType` that are not protected and were already cached during the previous sweep
    (FIFO/LRU approximation). Keys that survived the last weak-reference test are skipped so
    permanently referenced assets cannot starve the scan (`_evictionReferenced`, cleared when a
    full pass only sees referenced entries);
  * `EvictUnreferencedAssets(IList<string> assetKeys, Type assetType)` — removes the candidate
    entries from `loadedAssets`/`disposableAssets` (`PrepareEviction`, `NoInlining`), runs one
    blocking `GC.Collect()` (`CollectForEviction`, `NoInlining`), then restores every entry whose
    weak reference is still alive (`weak.IsAlive`/`Target` — an external strong reference exists)
    and counts the rest as evicted. For evicted textures it waits for finalizers and pumps the
    main-thread disposal queue. A cache miss later reloads the asset through the normal pipeline.
* Callers must not hold candidate objects in their own frames while the GC runs — selection and
  eviction are therefore two calls, and `ContentCacheTuning` calls them separately.
* SMAPI compatibility: in the no-JIT SMAPI build `BaseContentManager` wraps `this.LoadedAssets`
  (the same dictionary) as its `ContentCache`, and `GameContentManager.LoadExact` on a cache miss
  runs the normal `RawLoad` → `ReadAsset` → CP loaders/editors → `TrackAsset` path. SMAPI keeps
  only weak `Disposable` references. Evicting from `loadedAssets` therefore evicts SMAPI's cache
  too, and the next `Load<Texture2D>` reloads via Content Patcher/SMAPI exactly like a cold load.

### 2.3 `StardewMAPI.Nx.ModContent.ContentCacheTuning` + `content-cache` GamePatcher pass

* `src/StardewMAPI.Nx.ModContent/ContentCacheTuning.cs` (new, in the already linked/AOT-compiled
  ModContent helper assembly; references xTile through the new compile-time stub
  `src/xTile.Reference` — assembly identity `xTile 1.0.0.0`, real patched xTile.dll at AOT/runtime):
  * `Tick(xTile.Map currentMap, IDisplayDevice device, ContentManager content, int gameMode)`,
    wrapped in try/catch (never throws):
    1. `ContentEviction.Pump()` every call (drains finalized textures queued by the GC finalizer).
    2. On a map change (`!ReferenceEquals(currentMap, _lastMap)`): computes `TileSheet`s and
       normalized `ImageSource` names of the current map, calls `xdev.DisposeTileSheet(sheet)` for
       every sheet bound by the `XnaDisplayDevice` that is not one of the current map's sheets
       (which also clears the one-entry draw cache), remembers the asset names that are not used
       by the current map (`ReleasedNames`), then calls `xdev.PreloadTileSheets(currentMap)` so the
       current location's sheets are bound before any `SpriteBatch` work starts.
    3. While `gameMode == 3` (playing): if `Environment.TickCount64 >= _nextSweepAt` and either the
       newlib probe reports used ≥ threshold % of the libnx heap or `ReleasedNames.Count >= release
       trigger`, it runs `content.SelectIdleAssets(typeof(Texture2D), protectedNames, releasedNames,
       maxCandidates, out scanned)` followed by `content.EvictUnreferencedAssets(candidates,
       typeof(Texture2D))`, logs one `content-cache: sweep ...` line (trigger, newlib used/total,
       evicted, scanned, cached count, elapsed ms, next interval), clears the released lists,
       resets the interval on progress (`base`) or doubles it on an empty sweep (max 120 s).
    * Logs `content-cache: map-change releasedSheets=... newCandidates=... pending=... totalReleased=... maps=...`
      when a map change produced new candidates.
  * Env knobs (read once): `STARDEWMAPI_CONTENT_CACHE=0` (kill switch), `STARDEWMAPI_CONTENT_CACHE_LOG=0`
    (silence logs), `STARDEWMAPI_CONTENT_CACHE_PCT` (pressure threshold, default 78 %),
    `STARDEWMAPI_CONTENT_CACHE_MAX` (idle candidates per sweep, default 24),
    `STARDEWMAPI_CONTENT_CACHE_RELEASE` (released sheets that trigger a sweep without pressure,
    default 24), `STARDEWMAPI_CONTENT_CACHE_INTERVAL_MS` (base cooldown, default 6000).
  * Native pressure probe: `[DllImport("mgruntime", EntryPoint = "stmapi_mem_newlib_used_mb")]` /
    `stmapi_mem_newlib_total_mb`. If the symbols are missing (desktop host, emulator, stubbed
    policy) the probe is disabled once and sweeps only run on the release-count trigger.
* `src/native/main.c`: exports `stmapi_mem_newlib_used_mb()` (`mallinfo().uordblks >> 20`) and
  `stmapi_mem_newlib_total_mb()` (`fake_heap_end - fake_heap_start` of the newlib region, 1490 MB
  at the 47 % split) next to `stmapi_thread_pin`.
* `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/ContentCachePass.cs` (pass id `content-cache`,
  default-on, main assembly): adds `StardewMAPI.Nx.Diagnostics.ContentCacheHook.Tick()` to
  `Stardew Valley.dll`:
  ```csharp
  GameLocation location = Game1.currentLocation;
  if (location == null) return;
  StardewMAPI.Nx.ModContent.ContentCacheTuning.Tick(location.map, Game1.mapDisplayDevice, Game1.content, Game1.gameMode);
  ```
  and inserts `call ContentCacheHook.Tick()` at the entry of `Game1.Draw(GameTime)` (before
  `LoadingScreen.Hide()` and the original draw). Running at Draw entry means a warp completed in
  the previous `Update` is seen before the new location is rendered: old sheets are released and
  the new map's sheets are preloaded there (no texture load inside `DrawWorld`'s SpriteBatch
  blocks in the normal warp flow).

The pass adds the same `StardewMAPI.Nx.ModContent 0.1.0.0` assembly reference that the existing
`loading-screen` pass already uses; no new assembly, no new AOT root, no SMAPI submodule change.

---

## 3. Safety analysis

* **Never disposes a referenced texture.** Eviction only happens when the object was collected by
  a full GC after the cache and device dropped their references. Any remaining reference (game
  object, mod field, current map's `XnaDisplayDevice` entry, a stack local) keeps the object alive
  and the cache entry is restored unchanged. This is the core contract; the selection/GC split and
  `NoInlining` ensure our own frames cannot pin candidates.
* **No native calls on the GC finalizer thread.** The only native destroy path for GC'd textures
  (`MGG_Texture_Destroy`) is now reached from `ContentEviction.Pump()` on the main thread.
* **Broken/missing tilesheets never crash the render loop.** `TryLoadTexture` swallows load
  failures; the seasonal fallback keeps the authored spring/summer/fall/winter name working when a
  seasonal variant is missing (previously handled by `updateSeasonalTileSheets` try/catch); a sheet
  that cannot load at all is skipped like a disposed texture. Note: the original
  `Game1.log.Error("Location ... failed to load seasonal asset name ...")` line is no longer
  emitted at load time, and a location with a completely missing base tilesheet is now created and
  rendered with that sheet invisible instead of failing at location creation.
* **Current location.** Its sheets are kept bound (`_lastSheet` set equality) and preloaded first;
  a shared `Map` object (xTileContent cache) keeps its sheets. Old `Map` instances replaced by
  `reloadMap`/`updateSeasonalTileSheets` are released and reloaded lazily on the next draw.
  `updateSeasonalTileSheets`/`setGraphicsForSeason` now only rename `ImageSource`; the seasonal
  variant loads on the next draw (at most a one-off first-draw load per sheet).
* **SMAPI/Content Patcher.** The cache is SMAPI's cache; a cache miss re-runs CP loaders/editors
  through `RawLoad`. `localizedAssetNames` only stores strings; localized tilesheet keys
  (`Maps/foo.ru-RU`) are covered by the weak test and reload through the same localized path.
* **Mods.** A mod that replaced `Game1.mapDisplayDevice` with a non-`XnaDisplayDevice` device is
  simply skipped (no eviction/preload; the xTile lazy patch only affects `XnaDisplayDevice`). A mod
  that keeps a `Texture2D` reference keeps the asset in the cache (weak test). Not covered: a mod
  that subclasses `XnaDisplayDevice` and reads `m_tileSheetTextures[sheet]` right after calling
  `LoadTileSheet` without drawing — none known in the 28-mod pack; the device's public contract
  (drawing) is unchanged.
* **GC cost.** One blocking major collection per sweep. Sweeps run only in playing mode, at most
  once per interval, and back off on empty sweeps; nothing runs inside `Update`/per-tile loops.
  The research doc's "no `GC.Collect` in frame code" guidance is respected in the sense that there
  is no unconditional/periodic collection: without pressure and fewer than 24 released sheets per
  interval no GC happens at all.
* **Kill switch / rollback.** `STARDEWMAPI_CONTENT_CACHE=0` turns the tuner off (keeps xTile lazy
  loading; device entries are no longer evicted/preloaded and no sweep runs, `Pump()` still works).
  `STARDEWMAPI_CONTENT_CACHE_LOG=0` silences the `content-cache:` lines.

---

## 4. Expected effect (estimates, to confirm on hardware)

| point (bp40, new game, 28 mods) | before | expected after | why |
|---|---:|---:|---|
| newlib growth during `load.newgame.addlocations` (56.5 s) | 445 → 1220 MB (+775) | near 445–550 MB (no location tilesheets; current map's sheets only) | every `GameLocation.loadMap`/`updateSeasonalTileSheets` no longer calls `ContentManager.Load<Texture2D>` |
| newlib at farm ready | 1362 MB (91 %, 128 MB free) | **estimate ~700–850 MB** (~47–57 %, ~640–790 MB free) | only FarmHouse/Farm (+Shed/etc.) tilesheets loaded; no non-current location sheets |
| managed heap at farm ready | 718 MB | ~unchanged (718 MB) | maps/tiles/objects are still loaded for all locations |
| `addlocations` wall time | 56.5 s | lower (est. several seconds; not measured) | LZX decode, CP image edits and GPU uploads for ~79 locations' tilesheets disappear from the load; first visit of a location pays them at Draw entry instead |
| steady play | all visited locations' sheets stay resident | current location bound; idle unreferenced tilesheets evicted from the cache under newlib pressure (≥78 %) or after 24 released sheets | `content-cache: sweep` lines report evicted counts and ms |

If NVK's GPU slabs really are ~256 MB chunks that only return to newlib when empty (the 257 MB
steps in the log), the farm-start saving is quantised to whole slabs (2–3 slabs ≈ 510–770 MB) and
per-sweep `mem:` changes may lag behind `evicted=` counts. The first hardware run's `mem:` lines
and `content-cache: sweep`/`map-change` lines settle both questions.

Combined with the earlier lazy Ogg/XACT audio work this leaves the 28-mod pack far from the newlib
ceiling; the 137-mod bigpack still needs managed-heap work (map/CP caches) and is not solved by
this change.

---

## 5. Files changed

| path | change |
|---|---|
| `native/monogame-compat/patches/monogame-content-eviction.patch` | new patch (15,215 B, SHA-256 `9ee044c87633981d12e351b622266d92fd2747c2c362266e35eea16e71db9354`): `Content/ContentEviction.cs`, `Content/ContentManager.Eviction.cs`, `Platform/Native/Texture.Native.cs` |
| `native/monogame-compat/build.sh` | applies the new patch after `monogame-audio-lazy.patch` (hash includes it) |
| `native/monogame-compat/README.md` | new patch row + new artifact SHA-256 |
| `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/XtileDrawCachePass.cs` | lazy `LoadTileSheet`, draw-time `LoadTileSheetTexture` + seasonal fallback, `PreloadTileSheets`, `GetLoadedTileSheets` |
| `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/ContentCachePass.cs` | new `content-cache` pass (`ContentCacheHook.Tick()` + call at `Game1.Draw` entry) |
| `src/StardewMAPI.Nx.GamePatcher/GamePatchCatalog.cs`, `GamePatcher.cs` | `ContentCacheId`, `ContentCacheHookTypeName`, `ContentCacheTuningTypeName`; pass registered after `xtile-draw-cache` |
| `src/StardewMAPI.Nx.ModContent/ContentCacheTuning.cs` | new runtime tuner (map-change eviction/preload, pressure/release sweep, env knobs, logs) |
| `src/StardewMAPI.Nx.ModContent/StardewMAPI.Nx.ModContent.csproj`, `src/xTile.Reference/*` | compile-time xTile 1.0.0.0 stub project |
| `src/native/main.c`, `src/native/README.md` | `stmapi_mem_newlib_used_mb()` / `stmapi_mem_newlib_total_mb()` launcher symbols |
| `scripts/stage_patch.sh` | patch.json notes for the extended xTile pass and the content-cache pass |
| tests | `XtileDrawCachePassTests` (lazy/fallback/preload/eviction execution on the synthetic xTile fixture), `XtileLazyRealDllTests` (real desktop `xTile.dll`), `ContentCachePassTests` (fixture + real desktop `Stardew Valley.dll`), `ContentCacheTuningTests` (eviction algorithm on the rebuilt compat `ContentManager`, deferred disposal queue, `Tick` map-change/preload/sweep logs), pass-count/order expectations updated for the new default pass |
| `docs/research/memory-content-cache.md` | this report |

---

## 6. Build and test results (host, 2026-12-26)

```text
# compat MonoGame (pinned container, clean source)
MONOGAME_COMPAT_CLEAN_SRC=1 MGRUNTIME_BUILD_SMOKE=0 bash native/monogame-compat/build.sh
  build ok: 0 errors, 31 unique warnings (upstream baseline: 29)
  out/MonoGame.Framework.dll  793088 bytes  sha256 d2e4d1449ee3195f9480e4d82c55290b9630865dd1f3198edd63aaf850149bde

# ModContent (net8.0 / net6.0)
dotnet build src/StardewMAPI.Nx.ModContent/StardewMAPI.Nx.ModContent.csproj -c Release
  bin/Release/net8.0/StardewMAPI.Nx.ModContent.dll  43520 bytes  sha256 07b1b9cfbfcaea47d7bafb1f4434b832425b88030e256e6072c8c8d23e24f6fb

# solution + tests (Release)
dotnet build StardewMAPI-nx.sln -c Release           0 warnings, 0 errors
GamePatcher.Tests   211 passed / 0 failed  (incl. real Stardew Valley.dll + real xTile.dll tests)
ModContent.Tests    322 passed / 0 failed  (317 + 5 new)
Cli.Tests           214 passed / 0 failed
ContentReaders.Tests 64 passed / 0 failed
NativeStubs.Tests    70 passed / 0 failed

# native syntax check (toolchain image, devkitA64, -Wall -Wextra -fsyntax-only)
src/native/main.c   OK (mono_aot_modules.h stubbed; real link happens in stage_link)

# real game directory, default pass set (GamePatcher.Cli apply --game-dir <Steam>):
Stardew Valley.dll  passes applied incl. content-cache, verified=True,
  Game1.Draw 62 -> 63 instructions, sha256 8a512fa63675b7b0106998dd424568f71dcd74122dac7d35363e85329228c7bf (this run)
xTile.dll           xtile-draw-cache applied, verified=True,
  DrawTile 67 -> 80, LoadTileSheet 12 -> 9, DisposeTileSheet 6 -> 9, sha256 76647d41f022bbc47f2e90e5bef7cdcf88f7aec7505caed354b2ce0acb49149a (this run)
```

Artifact hashes are path-dependent for container-built compat MonoGame (see its README); the
committed patch/build script reproduce them.

---

## 7. Integration steps (coordinator)

1. Merge/cherry-pick `feat/fps-mem` (do not push).
2. Rebuild compat MonoGame (`bash native/monogame-compat/build.sh`, expect 793,088 B, SHA-256
   `d2e4d144…9bde`) and pass it to `stage_patch.sh --monogame-dll <new>` as usual.
3. Build `StardewMAPI.Nx.ModContent.csproj -c Release` (new `ContentCacheTuning`; stage_bake copies
   `bin/Release/net8.0/StardewMAPI.Nx.ModContent.dll` into `aot-inputs` and SMAPI links against it).
   `src/xTile.Reference` is only a compile-time stub (its `xTile.dll` must not be staged; the
   patched game `xTile.dll` is the real one).
4. `stage_patch.sh --content-readers …` as usual: GamePatcher now also applies `content-cache`
   (main `Stardew Valley.dll`) and the extended `xtile-draw-cache` (xTile.dll).
5. `stage_aot.sh` / `stage_link.sh` / `stage_package.sh`: the launcher `main.o` now defines
   `stmapi_mem_newlib_used_mb` / `stmapi_mem_newlib_total_mb`; the generated `native-stubs-policy`
   must keep `mgruntime` real-linked (the default `--monogame-dll` policy does; if `mgruntime` is
   stubbed, the probe is disabled at runtime and sweeps still run on the release trigger). Check
   the AOT log that `ContentCacheHook`/`ContentCacheTuning` compile without `Unable to compile`
   lines.

---

## 8. Hardware test plan

1. **First boot, feature on (defaults):** new game with the 28-mod pack, same route as bp40.
   Launcher log checks:
   * no `Fake heap Failed to allocate`, no VMA `VK_ERROR_OUT_OF_DEVICE_MEMORY`, no new exceptions
     in `SMAPI-latest.txt`/`ErrorLogs`;
   * `content-cache: map-change releasedSheets=... newCandidates=...` lines appear once
     non-current locations have been visited (the first map change after load);
   * `mem: newlib used=` at `LOADING FARM` end and ~30 s after: expect ~700–850 MB instead of
     1362 MB (bp40). `managedMB=` at farm end should stay ≈718 MB;
   * `content-cache: sweep trigger=... newlib=... evicted=... ms=...` lines: `evicted>0` after
     visiting other locations and returning/exploring, `ms=` is the GC+dispose cost of a sweep.
2. **Visual/behaviour checks (the risky paths):**
   * warp between FarmHouse, Farm, Town, Forest, Beach, Mine entrance, a SVE/custom location and
     back — every tilesheet must render (first draw after a cache-hit or reload);
   * sleep to a new season (or debug season change): outdoor tilesheets switch to the new season
     variant; no missing sheets;
   * enter the mines and go down several floors (new `MineShaft` maps), play an event/festival
     (temporary location), change wallpaper/flooring (new tilesheet added at runtime),
     MovieTheater/Sunroom if reachable; broken/absent seasonal sheets should not crash;
   * return to title and load the save again (map change from stale state, `xTileContent` recreated).
3. **A/B (no rebuild of AOT needed):** add `;STARDEWMAPI_CONTENT_CACHE=0` to the `[mono] env` line
   in `aot_config.ini` (or overlay `aot_config.ini`), repack RomFS/NSP, same save/route:
   * with the kill switch the xTile lazy loading still applies (AddLocations still loads no
     tilesheets) but tilesheets are never evicted from the device/cache and no sweeps/GCs run —
     this isolates the eviction/sweep cost (expected: +GC free gameplay, higher newlib after
     exploring many locations).
   * For the full pre-branch baseline use the previous NSP.
4. **Tuning if needed:** if `sweep ... ms=` shows noticeable hitches, raise
   `STARDEWMAPI_CONTENT_CACHE_INTERVAL_MS` (e.g. 15000) or lower `MAX`; if newlib still grows too
   high while exploring, lower `PCT` (e.g. 70) or `RELEASE` (e.g. 12); if revisiting locations
   reloads too often (first-visit hitch), raise `RELEASE` or `PCT`. `STARDEWMAPI_CONTENT_CACHE_LOG=1`
   is the default; set `0` for release runs if the stderr lines are unwanted.
5. **Regression metrics:** `fps-profile` window averages/max around warps (first draw of a revisited
   evicted map now includes XNB decode + GPU upload at Draw entry), `addlocations` duration,
   `mem:` curve, `SMAPI-latest.txt` errors.

---

## 9. Limitations / future work

* Game-held references cannot be freed; the managed heap (~718 MB at farm end for 28 mods) is
  untouched. The 137-mod pack needs separate managed-memory work (map/CP caches, `xTile.Map`
  unloading).
* Only `Texture2D` cache entries are evicted; dictionaries/fonts/effects/maps are not.
* "Idle" is approximate: selection is FIFO over the dictionary plus explicit released names; there
  is no per-asset last-use timestamp (SMAPI's cache-hit path writes `LoadedAssets` directly, so
  MonoGame never sees hits).
* After eviction a revisited tilesheet is re-read from disk (localized XNB, CP loaders/editors run
  again) — if that reload hitch matters, keep more sheets protected by raising the triggers.
* The seasonal-mismatch error log of `updateSeasonalTileSheets` is not reproduced at load time.
* Raw `mem:` drop depends on NVK/VMA returning freed blocks/slabs to newlib; the primary win is
  avoiding new slabs during world creation.
