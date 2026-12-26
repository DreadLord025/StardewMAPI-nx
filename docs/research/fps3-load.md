# fps3: device load time (title + new game / old save) - where it goes and the lazy tilesheet probe fix

Date: 2026-12-27. Branch `feat/fps3-load` (base `main` `762939c`). Hardware evidence: bp41
(`launcher-20261226-215329.log` = new SVE Grandpa's Farm game, `launcher-20261226-213110.log` = old
save, 28-mod pack, `--json-saves --lz4-xnb --fps-profile --save-timing`). Host-only work (no Docker
AOT, no console run): the on-device A/B is build `bp43`.

**Status:** implemented + host-verified (GamePatcher pass + ModContent helper + `stage_bake` wiring;
GamePatcher.Tests 228/228, ModContent.Tests 331/331). No hardware run yet.

---

## 1. Where the time goes on real hardware (bp41 logs)

### 1.1 Title (`LOADING STARDEW VALLEY`)

| phase | new game log | old save log | what runs |
|---|---:|---:|---|
| SMAPI bootstrap -> mods done (`STARTING MODS` 17/18) | 0.0 -> 6.2 s | 0.0 -> 6.5 s | 18 mods, Harmony patches/transpilers, baked catalog |
| game content (`Instance_LoadContent` 8.1 s, `xnb-prefetch` `batchMs=917`, 223 XNBs / 246 tilesheets / 39.75 MB out) | 6.2 -> 8.2 s | 6.5 -> 8.5 s | vanilla XNB prefetch + title assets |
| **Content Patcher first-tick init** (`GameLoop.UpdateTicked` #1 -> `ScreenManager.Initialize`: read 9 CP content packs, parse ~4.7k patch entries / 7.9 MB JSON in the SVE pack alone, tokenize, evaluate context, `Requested cache invalidation for all assets matching a predicate`) | **8.2 -> 37.6 s (29.4 s)** | 8.5 -> 38.3 s (29.8 s) | one CP handler blocks the main thread; no asset loads in between (only `mem:` lines) |
| invalidation + remaining events -> title ready (`hide`) | 37.6 -> 39.6 s | 38.3 -> 40.2 s | `AssetsInvalidated` handlers, CP edited Data/Items/Maps |
| **total `hide elapsed`** | **39.6 s** | **40.2 s** | assets=109, managedMB=210, newlib 429 MB |

The old-save log shows the same 39-40 s title; the title cost is dominated by CP's own first-tick
content-pack parse/tokenize/evaluate (single-threaded, ~190 MB managed allocation: managedMB 76 -> 266).
No generic low-risk change was made for this phase in fps3 (see section 6); it is a mod-internal
(Content Patcher) cost, not SMAPI/asset-pipeline overhead.

### 1.2 New game / farm (`LOADING FARM`)

New game log: `load.newgame.begin` t=1798314885612 -> hide at ~t=1798314930078 = **44.6 s**:

| phase (save-timing marks) | ms | share |
|---|---:|---:|
| `load.newgame.farm` (`new Farm` + `gm.ctor` 2068, of which `gm.loadmap.mapload` 1665; `loadobjects.paths` 322) | 2,151 | 4.8 % |
| **`load.newgame.addlocations`** (`gm.create` 40,387: `gm.loadmap.mapload` **37,785** / 212 locations, `loadobjects.paths` 778) | **40,390** | **90.8 %** |
| after `addlocations.end` -> `load.newgame.pathcache.begin` (NPC data reload + SVE `Characters/*`/`Portraits/*` loads) | 1,481 | 3.3 % |
| `pathcache` 19 + `season_graphics` 34 | 53 | 0.1 % |
| hide (managedMB 575, newlib 977 MB) | - | - |

Inside `addlocations` the 212 `gm.loadmap.mapload` calls split sharply:

| map kind | n | total | avg |
|---|---:|---:|---:|
| maps with no Content Patcher map load patch (vanilla romfs XNB) | 32 | 164 ms | 5 ms |
| maps loaded/edited through CP (`Load` replacement, custom location, `EditMap` source) | 176 | 37,501 ms | 213 ms |

Distribution for CP maps: p50 39 ms, p75 147 ms, p90 415 ms, p95 744 ms, p99 2,046 ms, max 3,738 ms
(`Maps/Custom_HighlandsCavernPrison` 3.7 s, `Maps/Custom_ForbiddenMaze` 3.3 s, `Maps/spring_town/Town`
2.0 s, `Maps/Custom_Highlands` 2.0 s, ...; the 8 maps >= 1 s alone take 16.6 s).

**Correlation with tilesheet textures loaded inside the map-load window** (CP `loaded asset` lines
matched to PNG files in the pack):

| PNG bytes loaded in the `mapload` window | windows | total | avg |
|---|---:|---:|---:|
| 0 | 152 | 9,787 ms | 64 ms |
| < 0.1 MB | 27 | 3,326 ms | 123 ms |
| 0.1 - 0.4 MB | 21 | 8,014 ms | 382 ms |
| 0.4 - 1 MB | 8 | 8,065 ms | 1,008 ms |
| >= 1 MB | 4 | 8,593 ms | 2,148 ms |

Least-squares fit `time(ms) = 59 + 1378 * MB_PNG`: **18.3 MB of tilesheet PNGs in 60 of 212 windows
(~25.2 s)** are decoded + uploaded during `addlocations`; the remaining 152 windows are ~59 ms each
(~12.5 s) of map read/parse + CP edit work (this intercept also contains ~113 vanilla-XNB tilesheet
loads that are not counted as PNG). Asset counter confirms it: `LOADING FARM` did 515 - 109 = 406
asset loads = 212 maps + ~194 tilesheet textures (81 CP PNG tilesheets + ~113 vanilla XNB tilesheets)
and newlib grew +517 MB (437 -> 695 -> 954 MB) during `addlocations`.

### 1.3 Old save (`launcher-20261226-213110.log`)

| phase | ms |
|---|---:|
| `load.file.read` | 44 |
| `load.xml.deserialize` (JSON save codec: decode + inflate) | 4,971 |
| gap `load.task.end` -> `load.newgame.begin` (SMAPI `Load_LoadForNewGame` sync + CP context update) | 3,176 |
| `load.newgame` total (of which `addlocations` 39,677; `gm.loadmap.mapload` 39,032 / 216) | 41,990 |
| `load.locations` (`characters` 3,288: `npc.reloadsprite` 3,264 / 39 NPCs, `npc.schedule` 2,957) | 3,847 |
| `LOADING FARM` hide elapsed (assets=552) | 47.6 s |
| `getLoadEnumerator` exit (`load.begin` -> `load.done`) | 55.4 s |

The old save has the same `addlocations` bottleneck as a new game (39.7 s of 47.6 s), so the fix
below applies to both save loading and new-game creation.

---

## 2. Root cause: SMAPI eagerly loads every tilesheet to test existence

The bp41 build already has the xTile lazy tilesheet pass (`xtile-draw-cache`: `XnaDisplayDevice.LoadTileSheet`
no longer calls `ContentManager.Load<Texture2D>`), so the game's `loadMap` / `updateSeasonalTileSheets`
are free (save-timing `gm.loadmap.season`/`tilesheets` sum to a few ms). The remaining texture loads
come from **SMAPI itself outside xTile**:

`StardewModdingAPI.Framework.ContentManagers.ModContentManager.FixTilesheetPaths`
(no-JIT SMAPI source `upstream/SMAPI/src/SMAPI/Framework/ContentManagers/ModContentManager.cs`, called
from `LoadMapFile` after every `.tbin`/`.tmx` load through a mod content manager) resolves each map
tilesheet. For a tilesheet not found in the content pack folder it calls
`TryGetTilesheetAssetName`, whose "does the game content have it?" probe is:

```csharp
AssetName contentKey = this.Coordinator.ParseAssetName(this.GetContentKeyForTilesheetImageSource(relativePath), allowLocales: false);
try
{
    this.GameContentManager.LoadLocalized<Texture2D>(contentKey, this.GameContentManager.Language, useCache: true);
    assetName = contentKey;
    return true;
}
catch { ... }
```

That `LoadLocalized<Texture2D>` is a full load through the content pipeline (upstream SMAPI comment:
"no need to bypass cache here, since we're not storing the asset"): for a CP `Load` tilesheet it reads
the PNG from the mod folder, runs the managed PNG decoder (`ModContentImages`), uploads the texture
and caches it; for a vanilla tilesheet it decodes the XNB and uploads it. It runs for **every** map
loaded via `ModContentManager`:

* Content Patcher map `Load` replacements / custom location maps (SVE / Grandpa's Farm maps, 176 maps
  in `addlocations`) and their tilesheets (`Maps/spring_z_extras`, `Maps/Custom_...` tilesheets);
* Content Patcher `EditMap` `FromFile` source maps (their tilesheets are probed too);
* the farm map itself (`Maps/Farm`, 6 tilesheets, 1.2 MB PNG in the first window).

So the xTile lazy pass saved the *vanilla* map sheets, but every modded map still uploaded all of its
tilesheets eagerly at map load - ~194 textures, 18.3 MB PNG (hundreds of MB uncompressed/GPU) during
`addlocations` while the player has visited none of these locations. The probe is a pure existence
check; the loaded texture is not even used by the probe.

Other findings from the logs (not changed here):

* `LOADING FARM` post-`addlocations` 1.48 s = NPC `reloaddata` + SVE `Characters/*`/`Portraits/*` PNG
  loads (`npc.reloaddata` marks themselves are <1 ms each; the texture loads dominate).
* Old save `npc.reloadsprite` 3.26 s / 39 NPCs = `Characters/<name>` + `Portraits/<name>` loads.
* `load.xml.deserialize` 4.97 s for the old save (JSON save codec), and the 3.18 s gap before
  `load.newgame.begin` (SMAPI load task sync + CP context update).
* Remaining `addlocations` map work after removing the texture loads (~12.5 s est.): SD reads of
  mod `.tbin`/`.tmx` maps (mods are mirrored to SD), map parse (xTile Tbin / TMXTile TMX), CP
  `EditMap` patch application. Parallel map prefetch during the 29 s CP title init was considered and
  not done in fps3 (thread-safety of TMXTile/xTile static state + memory for 176 pre-parsed maps);
  see section 6.

---

## 3. Implemented fix: `smapi-lazy-tilesheet-probe` pass (generic, default in `stage_bake`)

Upstream SMAPI's own code already has the right primitive:
`GameContentManager.DoesAssetExist<Texture2D>(IAssetName)` checks the vanilla content file
(`base.DoesAssetExist`), managed asset keys and content-pipeline load operations
(`GetAssetOperations(info).LoadOperations.Count > 0`, i.e. Content Patcher loaders) **without
decoding/uploading any texture**. The fix makes `TryGetTilesheetAssetName` use it first.

### 3.1 Files

| path | change |
|---|---|
| `src/StardewMAPI.Nx.ModContent/TilesheetLookup.cs` | new helper `TilesheetLookup.LazyExistsEnabled()`: runtime kill switch for the patched probe (`STARDEWMAPI_SMAPI_LAZY_TILESHEETS=0`/`false`/`off` restores the eager `LoadLocalized` probe; default on) |
| `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/SmapiLazyTilesheetProbePass.cs` | new opt-in pass on `StardewModdingAPI.dll`; inserts inside the existing `try` block of `ModContentManager.TryGetTilesheetAssetName`, before `GameContentManager.LoadLocalized<Texture2D>(contentKey, Language, true)`:<br>`if (TilesheetLookup.LazyExistsEnabled() && GameContentManager.DoesAssetExist<Texture2D>(contentKey)) { assetName = contentKey; return true; }`<br>and keeps the original `LoadLocalized` probe + `catch (object)` as the fallback |
| `src/StardewMAPI.Nx.GamePatcher/GamePatchCatalog.cs`, `GamePatcher.cs` | catalog id `smapi-lazy-tilesheet-probe`, `TilesheetLookup` names, registered after `use-managed-mod-content-images`; `SelectSingleAssemblyPasses` now also excludes `IOptInPatchPass` passes for declared target assemblies unless their option is enabled (consistent with `IOptInPatchPass` docs; explicit `--pass` still selects) |
| `scripts/stage_bake.sh` | `apply_modcontent_patch` now applies `--pass use-managed-mod-content-images smapi-lazy-tilesheet-probe` to `aot-inputs/StardewModdingAPI.dll` and verifies both passes in `modcontent-patch.json` (each `Applied`, or `Skipped` with "Already patched"); notes/help updated |
| tests | new `SmapiLazyTilesheetProbePassTests` (9 tests: fixture apply/idempotency/IL shape, patched runtime behaviour with a fake game content manager: fast path, fallback, exception inside original try/catch, rethrow with vanilla file, kill switch, real no-JIT `StardewModdingAPI.dll` apply + idempotency when present), fixture mirror `TryGetTilesheetAssetName` + `FakeGameContentManager` + `Texture2D` stub, fixture `TilesheetLookup`; new `TilesheetLookupTests` in ModContent.Tests; pass-count/list expectations updated (25 passes listed, opt-in pass not in default fixture scans) |

### 3.2 Semantics

* **Fast path (asset exists):** `DoesAssetExist<Texture2D>(contentKey)` -> `assetName = contentKey; return true;`
  exactly what the old probe returned, but no PNG/XNB decode, no texture upload, no cache entry.
  The texture is loaded later by the patched lazy xTile device (`XnaDisplayDevice.DrawTile` ->
  `LoadTileSheetTexture` -> `Load<Texture2D>` through SMAPI/CP) when the location is actually drawn, or
  at `Game1.Draw` entry for the current map (`ContentCacheTuning.Tick` -> `PreloadTileSheets`).
* **Fallback (asset not found by `DoesAssetExist`):** the original `LoadLocalized<Texture2D>` probe runs
  unchanged inside the original `try/catch`, so localized-only tilesheets (the neutral key is checked
  first; a localized variant still resolves through `LoadLocalized`) and legacy loaders that do not
  register a load operation behave exactly as before.
* **Exceptions:** the inserted probe is inside the original `try` block (`handler.TryStart` is moved to
  the first inserted instruction); a throwing `DoesAssetExist` ends in the same
  catch -> `GetContentFolderFileExists` -> rethrow-or-"not found" path as before.
* **Kill switch:** `STARDEWMAPI_SMAPI_LAZY_TILESHEETS=0` (also `false`/`off`, any case) in
  `aot_config.ini` `[mono] env` makes `LazyExistsEnabled()` false, so the patched method runs the
  original `LoadLocalized` probe (A/B without rebuilding).
* **Not mod-specific:** no mod names, no Content Patcher fork, no game-assembly logic changes; SMAPI
  no-JIT 4.5.2 method shape is validated (handler count/type, argument sequence, AssetName local,
  bool result local) and unknown IL returns `Unsupported` without writing output.

### 3.3 Host verification

```text
# GamePatcher.Tests (Release): 228 passed / 0 failed
# ModContent.Tests (Release):  331 passed / 0 failed
# new pass on fixture StardewModdingAPI.dll: Applied, 66 -> 79 instructions, verified, idempotent skip
# new pass on real no-JIT StardewModdingAPI.dll (1,054,208 B):
#   Applied, 94 -> 107 instructions, verified, output sha256 b22ac90b... (deterministic across
#   desktop and aot-inputs/compat reference dirs), second apply = Skipped "Already patched"
# new pass on bp42 aot-inputs/StardewModdingAPI.dll (already PNG-helper patched):
#   use-managed-mod-content-images = Skipped (Already patched), smapi-lazy-tilesheet-probe = Applied,
#   output 946,688 B, sha256 54a2e899..., verified=true
```

Decompiled patched `ModContentManager.TryGetTilesheetAssetName`:

```csharp
AssetName contentKey = Coordinator.ParseAssetName(GetContentKeyForTilesheetImageSource(relativePath), allowLocales: false);
try
{
    if (TilesheetLookup.LazyExistsEnabled() && GameContentManager.DoesAssetExist<Texture2D>(contentKey))
    {
        assetName = contentKey;
        return true;
    }
    GameContentManager.LoadLocalized<Texture2D>(contentKey, GameContentManager.Language, useCache: true);
    assetName = contentKey;
    return true;
}
catch
{
    if (GetContentFolderFileExists(contentKey.Name)) throw;
}
assetName = null;
error = "The tilesheet couldn't be found relative to either the map file or the game's content folder.";
return false;
```

---

## 4. Expected hardware effect (estimates; confirm with bp43)

| metric | bp41 | expected after | basis |
|---|---:|---:|---|
| `LOADING FARM` new game (SVE) | 44.6 s | **~17-19 s** | -25.2 s PNG tilesheet decode/upload during `addlocations` (fit 1378 ms/MB x 18.3 MB) - ~1-2 s vanilla XNB tilesheets (in the 59 ms/window intercept); remaining ~12.5 s map work + 2.15 s farm + 1.5 s NPC data |
| `LOADING FARM` old save | 47.6 s | **~20-22 s** | same `addlocations` (39.7 s -> ~13 s); JSON 4.97 s + gap 3.18 s + locations 3.85 s unchanged |
| `addlocations` newlib growth | +517 MB (437 -> 954 MB) | **~+50-150 MB** (+ NVK slab rounding) | 194 GPU tilesheet uploads removed; maps are managed heap (`Map` objects remain, as in the memory-content-cache doc's "what cannot be freed generically") |
| newlib at farm ready | 977 MB | **~550-700 MB** (est.) | bp41 base 437 + maps/NVK slabs |
| `LOADING FARM` asset counter | 515 (406 in farm phase) | **~220** (~212 maps + a few) | 194 tilesheet asset loads removed |
| `LOADING STARDEW VALLEY` | 39.6 s | 39.6 s (not addressed) | CP first-tick parse 29.4 s |

Note: the current location's tilesheets (farm: 5 CP tilesheets ~1.2 MB PNG) are still loaded for the
first draw, now through `ContentCacheTuning.Tick` at `Game1.Draw` entry (before `LoadingScreen.Hide`) or
the lazy xTile `DrawTile` path - so the farm is complete when it appears, the work merely disappears
for the other ~211 locations. First visit of any other location pays its tilesheets lazily (PNG decode
+ upload at `Draw` entry via `ContentCacheTuning`'s map-change preload).

---

## 5. Risks and rollback

* **Existence check semantics:** `DoesAssetExist` returns true when a content-pipeline load operation
  exists (Content Patcher `Load` with an existing `FromFile`, or another mod's loader). If such a
  loader would fail at load time, the failure now happens at first draw of that location instead of at
  map load (the map itself still loads). For CP `Load` patches CP validates `FromFile` at patch update,
  so this is not expected in practice.
* **Localized tilesheets:** the neutral key is checked first; if it does not exist the original
  `LoadLocalized` probe still runs and resolves localized variants, so localization behaviour is kept.
* **Timing of CP tilesheet edits:** Content Patcher `EditImage`/tokens for a tilesheet are now
  evaluated at first draw instead of at map load. Conditions depending on time/season could in
  principle differ between world creation and first visit; this is the same semantic the bp41 xTile
  lazy pass already introduced for vanilla tilesheet textures.
* **Thread safety / game logic:** no new threads, no game-assembly edits, no save format changes; the
  only change is which SMAPI call performs the existence probe.
* **Rollback:** runtime kill switch `STARDEWMAPI_SMAPI_LAZY_TILESHEETS=0` in `aot_config.ini`
  `[mono] env` (no rebuild); build-time rollback: omit `smapi-lazy-tilesheet-probe` from the
  `stage_bake.sh` `--pass` list (reverts to the bp42 probe), or drop the commit.

---

## 6. Not done / next candidates (from the bp41 numbers)

1. **Title CP init 29.4 s** (`ScreenManager.Initialize`: ~4.7k patches, 7.9 MB JSON, ~190 MB managed
   allocation). Generic levers would be SMAPI `JsonHelper`/Newtonsoft AOT deserialization speed or GC
   tuning; both are CP-internal-heavy and need a profiler or a mod-level experiment. No change in fps3.
2. **Remaining `addlocations` map work ~12.5 s** (mod map SD reads + xTile Tbin / TMXTile TMX parse +
   CP edit patches). A generic worker-thread map prefetch during the 29 s title wait would need
   thread-safety proof for `FormatManager`/TMXTile and memory for 176 pre-parsed maps; not attempted.
3. **Old-save `load.xml.deserialize` 4.97 s** (JSON save decode), 3.18 s gap before
   `load.newgame.begin`, `npc.reloadsprite` 3.26 s (39 NPC sprite/portrait texture loads), new-game
   post-`addlocations` 1.48 s (NPC data + SVE character/portrait loads).
4. **Parallelizing tilesheet PNG decode** (managed inflate is single-threaded) for the lazy first-visit
   loads; after this fix it only affects the current map at load and newly visited locations.

---

## 7. bp43 test plan / artifacts needed

1. Build bp43 from `feat/fps3-load` (merge/cherry-pick; QA must rebuild `StardewMAPI.Nx.ModContent.dll`
   and the GamePatcher CLI before `stage_bake` - `stage_bake.sh` picks the built DLLs itself). No
   compat MonoGame / xTile / SaveSerialization rebuild is required by this branch.
2. Build artifacts to check:
   * `build/bake/modcontent-patch.json` contains two passes:
     `use-managed-mod-content-images` (Applied or Skipped "Already patched") and
     `smapi-lazy-tilesheet-probe` (`Applied` on the first build; `output.verified=true`);
   * `build/bake/modcontent-patch.log` / `bake.json` notes mention both passes;
   * `build/aot/aot.log`: `StardewMAPI.Nx.ModContent.TilesheetLookup` compiled (it is in the already
     rooted ModContent helper assembly; no "Unable to compile" lines for SMAPI's
     `ModContentManager.TryGetTilesheetAssetName` or `TilesheetLookup`).
3. On console (same 28-mod pack, new SVE Grandpa's Farm game and the old save):
   * launcher log `[loading-screen] hide title='LOADING FARM' elapsed=...s assets=...`: expect
     new game **~17-19 s** (was 44.6 s), old save **~20-22 s** (was 47.6 s), `assets` ~220 (was 515/552);
     `LOADING STARDEW VALLEY` unchanged ~39.6 s.
   * `save-timing` aggregate: `load.newgame.addlocations` 40.4 s -> ~13 s; `gm.loadmap.mapload` sum
     37.8 s -> ~10-12 s; no map window with >0.5 s PNG tilesheet decode.
   * `mem: newlib used=` during/after `addlocations`: expect no +517 MB jump (2 fewer ~256 MB NVK
     slabs); farm-ready newlib ~550-700 MB instead of 977 MB.
   * CP `loaded asset 'Maps/...'` lines during `addlocations`: only maps, no tilesheet textures.
   * game health: no `tilesheet couldn't be found` / `Can't apply load` errors; title -> new game ->
     farm renders with all tilesheets; warp to Town/Forest/Beach/interior maps and verify tilesheets
     load lazily (`content-cache: map-change ...` lines, `xnb-prefetch` unchanged); old save loads and
     plays; save a game.
   * A/B (optional): add `STARDEWMAPI_SMAPI_LAZY_TILESHEETS=0` to `aot_config.ini` `[mono] env` on a
     copy of the same package -> `LOADING FARM` must return to ~44.6 s / 515 assets.
4. Kill switch for a quick rollback: `STARDEWMAPI_SMAPI_LAZY_TILESHEETS=0` in `aot_config.ini`
   `[mono] env` (keeps `smapi-lazy-tilesheet-probe` compiled in, restores the bp42 eager probe).
