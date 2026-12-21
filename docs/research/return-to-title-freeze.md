# Return-to-title freeze: SMAPI asset propagation copies 186 unmodified core textures

Status (2026-12-22): **root-caused and fixed** on branch `work/asset-propagation-perf`
(base main `dee0f7e`); host-verified only. The fix is a small SMAPI source patch in the
`Switch-Smapi` submodule (branch `work/asset-propagation-perf` @ `6ca17d3a…`, base `c3eaa12`)
plus the rebuilt no-JIT `StardewModdingAPI.dll`. A real AOT/NSP rebuild and hardware re-test are
the remaining steps (other agents own the full build).

The freeze was not a GC pause, a GPU driver hang or the game's own cleanup: in a non-English
locale, SMAPI's `OnReturningToTitleScreen` invalidates every cached asset, and
`CoreAssetPropagator.Propagate` then re-loads **186–188 core textures** from XNB and runs
`Texture2D.CopyFromTexture` (`GetData` readback + `SetData` upload, ~95 MiB of RGBA32 pixels)
into already-identical cached textures. With only NPC Map Locations installed (it edits no core
asset), the hardware log shows an **~11 s** gap between `Context: returning to title` and the
`Invalidated 382 asset names … / Propagated 228 core assets …` report, twice in a row.
Classifying an asset as "needs propagation" only when a mod can actually have changed it
(loaded with mod operations, current `AssetRequested` operations, or `AssetReady` in use) makes
propagation near-zero cost for this setup while keeping propagation unchanged for mods that edit
assets.

---

## 1. Symptom (real hardware, standard Release + JSON NSP `e152df40…`)

Log: `%TEMP%\opencode\json-hw1\SMAPI-latest.txt` (same content in
`launcher-20261222-002712.log`). Only mod: **NPC Map Locations 3.5.2** (`Bouhm.NPCMapLocations`);
locale **ru-RU** (`SMAPI-latest.txt:23,26-27,48`).

| time | log line | line |
| --- | --- | --- |
| 22:29:14 | `setGameMode( 'titleScreenGameMode (0)' )` | 54 |
| 22:29:15 | `Context: returning to title` | 56 |
| **22:29:26** | `Invalidated 382 asset names (…).` / `Propagated 228 core assets (…).` | 57–58 |
| 22:29:26 | `Disconnected: ExitedToMainMenu` | 59 |
| 22:31:38 | `setGameMode( 'titleScreenGameMode (0)' )` (new save) | 81 |
| 22:31:39 | `Context: returning to title` | 83 |
| **22:31:50** | `Invalidated 395 asset names (…).` / `Propagated 225 core assets (…).` | 84–85 |
| 22:31:50 | `Disconnected: ExitedToMainMenu` | 86 |

* **~11 s per return to title** (22:29:15→22:29:26 and 22:31:39→22:31:50, ±1 s from
  one-second log timestamps), while the music keeps playing (game thread blocked, audio thread
  independent). No error/warning lines; the 398 `ExecutionEngineException` errors of the earlier
  broken build (`docs/research/smapi-aot-propagatetexture.md` §1) are gone.
* The `Context: returning to title` line is written *before* SMAPI runs its return-to-title
  content cleanup (`SCore.OnLoadStageChanged(ReturningToTitle)` → `OnReturningToTitle` →
  `ContentCore.OnReturningToTitleScreen`, `SCore.cs:1291-1294,1575-1580` at base `c3eaa12`).
  The `Invalidated …` lines are written *after* `InvalidateCache` has called
  `CoreAssets.Propagate` and it has returned (`ContentCoordinator.cs:451-475`). So the whole
  11 s sits inside SMAPI's `InvalidateCache`, before `base.CleanupReturningToTitle()` even runs.
* Both bursts start within the same second as `setGameMode(titleScreenGameMode)`; no stall is
  visible anywhere else in the log (save load, save, gameplay).

### 1.1 What the numbers contain (from the same log)

Counts by category (parsed from lines 57–58 and 84–85 `texture-sizes` probe, see §4):

| run | invalidated | propagated | propagated textures | propagated non-textures (`Data`/`Fonts`/`Strings`) |
| --- | --- | --- | --- | --- |
| 1 (line 57–58) | 382 (Animals 3, Buildings 1, Characters 87, Data 52, Fonts 7, LooseSprites 25, Maps 129, Minigames 3, Mods 2, Portraits 39, Strings 15, TerrainFeatures 3, TileSheets 16) | 228 | **186** (Animals 3, Buildings 1, Characters 47, LooseSprites 25, Maps 49, Minigames 3, Portraits 39, TerrainFeatures 3, TileSheets 16) | 42 (34 Data, 6 Fonts, 2 Strings) |
| 2 (line 84–85) | 395 | 225 | **188** | 37 (31 Data, 4 Fonts, 2 Strings) |

The 49 `Maps/*` entries in "propagated" are tilesheet **textures** (`Maps/townInterior.ru-RU`,
`Maps/springobjects`, …), not `Map` assets: with `ignoreWorld=true` on the title screen
`PropagateMap` returns `false` for every map.

Texture payload (XNB headers read with the repo's `StardewMAPI.Nx.Xnb.XnbDocument` against the
desktop `Content/` copy of the same 1.6.15 assets):

| run | textures | pixels | RGBA32 pixel data | XNB on disk | XNB decompressed | surface formats |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | 186 | 24,940,928 | **95.1 MiB** (99.8 MB) | 3.6 MiB | 95.2 MiB | `Color` (0) ×186 |
| 2 | 188 | 24,950,584 | 95.2 MiB | 3.6 MiB | 95.2 MiB | `Color` (0) ×188 |

Largest textures: `Characters/Farmer/pants` 1920×1376 (2,641,920 px, 10.08 MiB RGBA32),
`TileSheets/animations` 640×3328 (8.12 MiB), `LooseSprites/Cursors` and `Cursors.ru-RU` 704×2256
(6.06 MiB each), `LooseSprites/ControllerMaps(.ru-RU)` 841×1152 (3.70 MiB each),
`TileSheets/furniture.ru-RU` 512×1488 (2.91 MiB), `Maps/spring_town.ru-RU` 512×1152 (2.25 MiB),
`Maps/townInterior.ru-RU` 512×1088 (2.12 MiB), `Maps/island_tilesheet_1` 512×1040 (2.03 MiB),
`Minigames/Clouds` 512×1002 (1.96 MiB). Full list: `texture-sizes-186.tsv` / `-188.tsv`.

Non-texture propagated assets are tiny: 42 assets = 966,878 B of XNB on disk (944 KiB; 2 Strings,
4–6 Fonts, 31–34 `Data` assets), so the texture path is ~186 of the 228 "propagated" entries and
effectively all of the 11 s (~59 ms per texture).

## 2. Root cause

Line numbers below are for the submodule base commit `c3eaa12` unless marked *patched*.

1. **Only non-English locales invalidate on return to title.**
   `ContentCoordinator.OnReturningToTitleScreen()` (`ContentCoordinator.cs:244-274`) runs
   `if (LocalizedContentManager.CurrentLanguageCode != LanguageCode.en)
   this.InvalidateCache((contentManager, _, _) => contentManager is GameContentManager);`
   (lines 268–269). The comment there explains why: the game clears
   `LocalizedContentManager.localizedAssetNames` after returning to title, which would desync
   SMAPI's localized cache; SMAPI removes affected cached assets so they reload normally and
   propagates changes so later mod invalidations still find cached assets. In English the
   invalidation (and therefore this freeze) does not run at all.
2. **Location invalidation keeps textures cached and marks them for in-place propagation.**
   `ContentCoordinator.InvalidateCache` (`:384-481`) walks every cached asset of every
   `GameContentManager` (main, temporary, generated). For each match it records
   `invalidatedAssets[assetName] = asset.GetType()`, and removes only **non-textures** from the
   cache: `if (asset is not Texture2D) contentManager.InvalidateCache(assetName, dispose);`
   (lines 400–401, "will edit in place"). It then clears the tick cache for those names
   (`:444-445`), raises `AssetsInvalidated` (`:448`), calls
   `this.CoreAssets.Propagate(contentManagers, invalidatedAssets, ignoreWorld:
   Context.IsWorldFullyUnloaded, out propagated, out updatedWarpRoutes)` (`:451-457`) and logs
   `Invalidated N asset names (…)` + `Propagated M core assets (…)` (`:459-475`). This is why the
   `Invalidated` timestamp is after the stall.
3. **`Propagate` re-loads and copies every cached texture unconditionally.**
   `CoreAssetPropagator.Propagate` (`CoreAssetPropagator.cs:84-122`) dispatches every `Texture2D`
   asset to `PropagateTexture` (`:194-285`). For each content manager where the asset is cached
   (`contentManager.IsLoaded(name)`), it:
   * loads a **fresh** texture through the disposable manager with `useCache: false`
     (`:223-230` → `GameContentManagerForAssetPropagation.LoadExact`, which bypasses the cache
     and reads/decodes the XNB from RomFS, creating and uploading a new GPU texture), then
   * fetches the already-cached texture (`contentManager.LoadLocalized<Texture2D>(name,
     currentLanguage, useCache: true)`) and calls
     `texture.CopyFromTexture(newTexture.Value)` (`:240-241`), then disposes the fresh texture
     (`:247-248`).
   In the compat MonoGame build `CopyFromTexture` is the exact 3.8.0.1641 body
   (`native/monogame-compat/patches/monogame-stardew-compat.patch:938`):
   `new Color[other.width * other.height]` → `other.GetData(data)` (GPU→CPU readback) →
   `SetData(data)` (CPU→GPU upload; `MGG_Texture_SetData` allocates a Vulkan staging buffer and
   calls `MGVK_CleanupPendingTransfers`, see `native/mgruntime/README.md:41,148`).
   `PropagateTexture` returns `changed = true` for every copied texture, so all 186–188 textures
   are listed under `Propagated`.
   With no mod edits the fresh texture is the same vanilla XNB as the cached one, so this copies
   vanilla over identical vanilla: per texture one XNB read + LZX decode + GPU upload + GPU
   readback + 95 MiB-total managed `Color[]` allocations + GPU upload + dispose. On Switch CPU/Vulkan
   that is ~59 ms per texture → ~11 s for 186.
4. **Why it appeared only after the `CopyFromTexture` fix.**
   Before `docs/research/smapi-aot-propagatetexture.md` (main `7fafb22` era), the compat
   `MonoGame.Framework.dll` lacked `Texture2D.CopyFromTexture`, so `mono-aot-cross` skipped
   `PropagateTexture`; every call threw `ExecutionEngineException` immediately and SMAPI logged
   one error per asset (398 error lines, ~3 s of exception formatting/logging) without copying
   anything ("Propagated 36/42 core assets" were Data/Fonts/Strings only). Restoring
   `CopyFromTexture` made the copy actually execute; the cost moved from 398 fast exceptions to
   186 full readback+upload cycles.
5. **Why a read-only mod triggers it.** `OnReturningToTitleScreen` invalidates *all* cached
   assets regardless of which mods are installed. NPC Map Locations registers
   `helper.Events.Content.AssetRequested += OnAssetRequested` but its handler only calls
   `e.LoadFrom(...)` for its own `Mods/Bouhm.NPCMapLocations/Locations` and `…/NPCs` dictionaries
   (decompiled `NPCMapLocations/ModEntry.cs:87,108-114`); the log has no `NPC Map Locations
   edited …` lines and it loads only those two `Mods/…` assets (`SMAPI-latest.txt:49-50,76-77,
   108-109`). It edits no core texture or Data asset, yet gets the full propagation bill.

## 3. Fix

Branch/worktree: parent branch `work/asset-propagation-perf` (base main `dee0f7e`);
submodule `external/Switch-Smapi` branch `work/asset-propagation-perf` @
`6ca17d3a53b94ab7926e6a9af7045d26def1f733` (base `c3eaa12`). Five files, +364/−17:

| file (submodule `upstream/SMAPI/src/SMAPI/…`) | change |
| --- | --- |
| `Framework/ContentManagers/GameContentManager.cs:128-130` | In `LoadExact`, when `GetAssetOperations(info)` returns non-null operations (mod load or edit ops actually applied), call `Coordinator.TrackAssetLoadedWithModEdits(assetName)`. |
| `Framework/ContentCoordinator.cs:62-69,136-138,170,506-528` | Track `AssetsLoadedWithModEdits` (case-insensitive set of `assetName.Name`) and sticky `AssetReadyWasUsed`; new ctor parameter `Func<bool> hasAssetReadyListeners`; pass `this` to `CoreAssetPropagator`; log fix at `:479` (`propagatedKeys.Length > 0` instead of `propagated.Count > 0`, so "Propagated 0 core assets." is logged without `()` when nothing propagated). |
| `Framework/SCore.cs:1454-1462,1627-1641` | Pass `hasAssetReadyListeners: () => this.EventManager.AssetReady.HasListeners` into `ContentCoordinator`; in `OnAssetLoaded`, call `this.ContentCore.MarkAssetReadyUsed()` before raising `AssetReady`. |
| `Metadata/CoreAssetPropagator.cs:99-121,139-208` | New coordinator field/ctor parameter. In `Propagate`, dispatch an asset only if `this.ShouldPropagate(assetName, assetType)` is true. New `ShouldPropagate` (instance) → `CanPropagateChanges` (internal static, unit-tested) → `HasAssetRequestOperations`. |
| `SMAPI.Tests/Core/CoreAssetPropagatorTests.cs` | 8 NUnit tests / 9 cases for `CanPropagateChanges`. |

### 3.1 Decision (`CoreAssetPropagator.CanPropagateChanges`, patched lines 171-208)

An invalidated asset is propagated if **any** of these holds:

1. `wasAssetReadyUsed` — any mod listens to `AssetReady` now or an `AssetReady` handler has been
   raised since startup. `AssetReady` handlers receive the loaded asset object and may modify it
   in place, so SMAPI cannot prove a cached copy matches a fresh load; behavior stays exactly as
   upstream (conservative, slow for such mod sets).
2. `wasLoadedWithModEdits` — the asset was loaded with non-empty `AssetRequested` load/edit
   operations (`GameContentManager.LoadExact` recorded it). Even if the mod has since stopped
   editing it, propagation reloads the now-vanilla asset and copies it over the cached copy,
   restoring vanilla (same as upstream).
3. `hasAssetRequestOperations(assetName, assetType)` — `ContentCoordinator.GetAssetOperations`
   (re-queried after `InvalidateCache` cleared the tick cache for the invalidated names) returns
   load/edit operations now for the exact asset name.
4. For a non-localized asset name in a non-English locale: the same check for the localized
   variant (`BaseName + "." + currentLocale`, e.g. `Characters/Abigail.ru-RU`) and for the
   `BaseName + "_international"` variant. This mirrors `LoadLocalized`/`PropagateTexture`, which
   can replace a base-key cached texture/asset with a localized or `_international` mod variant.

Otherwise the cached copy was loaded unmodified and no mod wants to change it now, so a fresh
load would be identical vanilla → **skip** (leave `propagatedAssets[assetName] = false`).
`HasAssetRequestOperations` builds `new AssetInfo(assetName.LocaleCode, assetName, assetType,
DisposableContentManager.AssertAndNormalizeAssetName)` and returns
`Coordinator.GetAssetOperations(info) is not null` — the same query shape `LoadExact` uses.

Everything outside the dispatch is unchanged: `InvalidateCache` still evicts non-texture entries,
clears tick-cached operations, raises `AssetsInvalidated`, and writes the `Invalidated …` report;
texture cache entries are untouched (and are already correct vanilla when skipped).

### 3.2 Behavior in the hardware scenario (NPC Map Locations only, ru-RU, return to title)

* `WasAssetReadyUsed()` = false (no `AssetReady` listener; NPCMapLocations only subscribes
  `AssetRequested`).
* No core texture/Data/Font/String/Map asset was ever loaded with `AssetRequested` operations, and
  the handler returns none now (for the base name or the `.ru-RU` / `_international` candidates).
  All are skipped → **no `PropagateTexture`, no `CopyFromTexture`, no XNB reload, no
  `PropagateOther` Data/Font reloads**.
* The only two assets that pass the gate are `Mods/Bouhm.NPCMapLocations/Locations.ru-RU` and
  `…/NPCs.ru-RU` (they were loaded via `AssetRequested.LoadFrom`, so tracked as edited). They are
  dictionaries; `PropagateOther` returns `false` for them (no reload). Net: 0 core assets
  propagated, log shows `Propagated 0 core assets.`
* Remaining work on the return-to-title path: `InvalidateCache`'s scan of 382 cache entries,
  dictionary removals for non-textures, the `AssetsInvalidated` event (no listeners), the gate
  (382 × up to 3 cheap handler calls; see §4.2) and formatting the two report strings.

### 3.3 Correctness for mods that edit assets

| scenario | cached copy loaded with mod ops? | current ops? | propagated? | result |
| --- | --- | --- | --- | --- |
| no mod edit (vanilla / NPC Map Locations only) | no | no | **no** | cached vanilla stays; identical to upstream result, minus the copy |
| Content Patcher / mod `Edit` or `Load` on a texture or Data asset, still active | yes | yes | **yes** | upstream path: fresh load + `CopyFromTexture` into all managers / `PropagateOther` |
| mod adds an edit now (`AssetRequested`), asset previously vanilla | no | yes | **yes** | fresh edited load copied in place |
| mod removes its edit before invalidation | yes | no | **yes** | fresh vanilla copied in place → edit reverted correctly |
| mod starts/stops providing localized (`*.ru-RU`) or `_international` variant | tracked when loaded | candidate check | **yes** | localized variant reloaded/copied as upstream |
| any mod subscribed to `AssetReady` | — | — | **always yes** | identical to upstream (optimization deliberately disabled) |
| mod only provides its own `Mods/<id>/…` virtual assets (NPCMapLocations) | yes (own assets) | own assets only | own assets gate-true, `PropagateOther` false; core assets **no** | no core reload/copy |

### 3.4 Alternatives considered

* **(b)/(c) Optimize `Texture2D.CopyFromTexture`** (reuse buffer, GPU blit, compare hashes, skip
  identical references): rejected as the primary fix. Even a zero-cost copy still leaves the
  fresh XNB load (95 MiB LZX decompress + GPU create/upload) and the `GetData` readback of all
  186 textures; a pixel/hash comparison needs the same `GetData` readback. A GPU-to-GPU blit has
  no MonoGame API and needs compat + mgruntime changes and a new AOT build for every consumer.
  (The `Color[]` allocation can still be trimmed separately if a mod-heavy setup with many
  *edited* textures proves slow.)
* **SMAPI config switch / global disable of core propagation**: would silently break mods that
  edit textures/Data unless the user tunes it; no existing `SConfig` field for propagation.
* **Early-out when `AssetRequested.HasListeners == false`**: does not fire in the target setup —
  NPCMapLocations does subscribe to `AssetRequested` (for its own two assets).
* **Remove/restrict `OnReturningToTitleScreen` invalidation**: upstream comment (`:246-267`)
  explains it is needed for non-English localized-cache consistency; changing it is riskier than
  gating propagation.
* **GamePatcher IL rewrite of SMAPI** (like `use-managed-mod-content-images`): possible, but the
  fork source is ours and rebuilding the no-JIT DLL is a 9 s `dotnet build`; a source patch with
  unit tests is simpler to review and maintain. `stage_bake.sh` and the GamePatcher pass work
  unchanged (§5).

## 4. Verification (host; no AOT/NSP build, no hardware run)

Scratch: `%TEMP%\opencode\propagation-perf\`; worktree:
`%TEMP%\opencode\wt-propagation-perf` (branch `work/asset-propagation-perf`).

### 4.1 Builds and hashes

Command (worktree, .NET SDK 11.0.101, game at the default Steam path):

```bash
dotnet build external/Switch-Smapi/upstream/SMAPI/src/SMAPI/SMAPI.csproj -c Release \
  -p:GamePath="C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" \
  -p:CopyToGameFolder=false -p:SMAPI_NO_JIT=true -t:Rebuild
```

| artifact | size | SHA-256 | notes |
| --- | --- | --- | --- |
| worktree no-JIT SMAPI, patched source (clean rebuild) | 1,040,384 B | `56ae78505ff9f30d45862e004a79b4eba93220a902580bb318a073e4e92cfb37` | MVID `c97a652e-a37d-4689-b563-ad763c1bf82a`; deterministic across clean rebuilds; copy at `propagation-perf\StardewModdingAPI.nojit.patched.dll` |
| same + GamePatcher `use-managed-mod-content-images` (what `stage_bake.sh` produces) | 934,400 B | `6ae8744e920a0971e5980791de41f3c41e7f5ee0afcc8ba52a2c999d5db72abd` | MVID unchanged, `verified=True`, pass `Applied` (81→10 instr); `propagation-perf\gp-out2\StardewModdingAPI.dll`, report `game-patch-report.json` |
| worktree no-JIT SMAPI, *unmodified* `c3eaa12` source (same SDK) | 1,038,848 B | `936430bde8d842470c32c663365c214dc4ca4f246023ab9f5cce290f9c7c083` | baseline before the patch |
| prebuilt DLL currently in main's `external/Switch-Smapi/…/bin/Release` | 1,036,288 B | `a82cce6e2af27891bbee174e78f958b0f4258901c53bf9397fa538025db89a3e` | **stale vs `c3eaa12`**: built 00:31:34, commit `c3eaa12` is 00:38:44; decompiled `EmbeddedEntry.Run` lacks `HarmonyRuntimeIntegration.ConfigureBridge(host.LogSink)`. Any rebuild from the submodule changes this hash regardless of this fix. |
| main checkout no-JIT SMAPI after merging `6ca17d3` (same source + SDK 11.0.101) | 1,040,384 B | `507a0e01a2670ee311781c2e7d9775bc6c17f035c966da3a67b6a1cbb2334722` | rebuilt in the main repo path; same size/MVID-affecting inputs but path-dependent deterministic hash vs the worktree build (`56ae7850…`); contains `CanPropagateChanges`/`ShouldPropagate`; supersedes the stale prebuilt DLL row above |
| current main `final-builds` `aot-inputs/StardewModdingAPI.dll` (stale prebuilt + GamePatcher) | 931,328 B | `44d9695e67f501b1c06695483c9d83582c621c6a8b4e525f55943b62638676b9` | historical; superseded by `6ae8744e…` after rebuild + bake |

### 4.2 Host tests

* **SMAPI unit tests** (`SMAPI.Tests/Core/CoreAssetPropagatorTests.cs`, 8 tests / 9 cases): all pass
  (`dotnet test SMAPI.Tests/SMAPI.Tests.csproj -c Release -p:GamePath=… -p:CopyToGameFolder=false
  --filter FullyQualifiedName~CoreAssetPropagatorTests` → 9 passed). Covers: unmodified asset
  skipped in ru with base + `.ru-RU` + `_international` checks; English only checks the base name;
  current `AssetRequested` ops propagate; loaded-with-mod-edit propagates with no current ops;
  `AssetReady` used propagates; localized/`_international` variant edit propagates; localized asset
  name checked exactly (no duplicate suffix); benign mod that only edits
  `Mods/Bouhm.NPCMapLocations/*` does not propagate core texture/Data assets.
* **Full `SMAPI.Tests`**: 1245 passed, 0 failed, 6 skipped (584/532 ms). (`SMAPI.Tests` is compiled
  against the desktop SMAPI build because `SMAPI_NO_JIT` removes `InterfaceProxyFactory` used by
  `InterfaceProxyTests`; after the test run the no-JIT DLL was clean-rebuilt and its hash
  re-verified as `56ae7850…`.)
* **Gate replay probe against the rebuilt no-JIT DLL**
  (`propagation-perf\gate-probe\`, result `gate-probe-result.txt`): replays the 382 invalidated
  asset names from `SMAPI-latest.txt:57` through the compiled `CoreAssetPropagator.CanPropagateChanges`
  (reflection) with a simulated NPCMapLocations handler:
  * scenario 1 — handler ops only for `Mods/Bouhm.NPCMapLocations/*`: gate-true for **2** assets
    (`Mods/Bouhm.NPCMapLocations/Locations.ru-RU`, `…/NPCs.ru-RU`); both are non-texture, so
    `PropagateOther` returns false; **0 of 186 textures propagated**.
  * scenario 2 — same + a mod editing `Characters/Abigail`: gate-true for **3** (the 2 mod assets +
    `Characters/Abigail`), i.e. the edited texture is still propagated and unedited ones are not.
  * host timing: 382 names × 100 = 30.5 ms → **0.305 ms per return-to-title** on the host
    (reflection included).
* **IL check** (`propagation-perf\decompiled-CoreAssetPropagator.cs`, `ilspycmd -t
  StardewModdingAPI.Metadata.CoreAssetPropagator`): `Propagate` calls `ShouldPropagate(assetName,
  type)` before the Texture2D/Map/other dispatch; `CanPropagateChanges` has the
  `AssetReady`/loaded-with-edits/operations/candidate checks; `HasAssetRequestOperations` calls
  `Coordinator.GetAssetOperations`.
* **RefCheck** (`native/monogame-compat/verify-refs.sh --extra-ref <patched DLL>`): patched SMAPI
  39 MonoGame type refs / 105 member refs, **0 missing**; all 5 assemblies 135 / 559 refs, 0
  missing.
* **GamePatcher pass**: `StardewMAPI.Nx.GamePatcher.Cli apply --game-dir <patched SMAPI>
  --output-dir out --pass use-managed-mod-content-images --mod-content-images
  StardewMAPI.Nx.ModContent.dll --reference-dir <final-builds patch/game/managed> --reference-dir
  native/monogame-compat/out` → `Passes: 1 applied`, `ModContentManager.LoadRawImageData` 81→10
  instr, output `6ae8744e…` 934,400 B `verified=True` (`propagation-perf\gp-pass.log`). The pass
  and `stage_bake.sh` need no changes.

### 4.3 Expected impact

Per non-English return to title, removed: 186–188 fresh XNB loads (3.6 MiB compressed → 95.2 MiB
decompressed), 186–188 ephemeral GPU texture create/upload+dispose, 186–188 GPU→CPU readbacks
(95.1 MiB), 186–188 `Color[]` allocations (~95 MiB LOH) and 186–188 staging uploads (95.1 MiB),
plus 34–31 Data and 6–4 Font reloads. Replaced by: cache scan, 2 `Mods/…` gate checks, ~1,100
cheap `AssetRequested` handler invocations and two report strings — measured 0.3 ms for the gate
on the host; the remaining Switch cost is the pre-existing invalidation scan + log formatting,
expected well under 1 s (not measurable on this host). The 11 s stall should disappear; the
hardware run in §5.3 is the confirmation. English locale never ran this path and is unchanged.

## 5. Integration / rebuild steps

1. **Submodule commit.** `external/Switch-Smapi` branch `work/asset-propagation-perf` @
   `6ca17d3a53b94ab7926e6a9af7045d26def1f733` (base `c3eaa12`). It currently exists only in the
   worktree's submodule clone (`.git/worktrees/wt-propagation-perf/modules/external/Switch-Smapi`)
   and is not pushed. Either:
   * push `work/asset-propagation-perf` to `https://github.com/DreadLord025/Switch-Smapi.git`,
     then `git -C external/Switch-Smapi fetch origin work/asset-propagation-perf` and check out /
     merge it into the submodule's main branch; or
   * apply the exported patch to `external/Switch-Smapi` and commit:
     `git -C external/Switch-Smapi am <repo>/…/switch-smapi-6ca17d3.patch`
     (patch: `%TEMP%\opencode\propagation-perf\switch-smapi-6ca17d3.patch`, 57,910 B, SHA-256
     `0e451d2c6c3da2dacce78d9372626b01b6be43cb52767f771692eb57cc7c67cc`, 5 files).
   Then bump the gitlink on main (parent branch `work/asset-propagation-perf` already contains that
   gitlink commit). `stage_bake.sh` / `.gitmodules` need no changes.
2. **Rebuild no-JIT SMAPI** (same command as `scripts/stage_bake.sh:212-213` / §4.1):
   `dotnet build external/Switch-Smapi/upstream/SMAPI/src/SMAPI/SMAPI.csproj -c Release
   -p:GamePath="<Stardew Valley>" -p:CopyToGameFolder=false -p:SMAPI_NO_JIT=true -t:Rebuild`.
   Expect `external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll`
   1,040,384 B (worktree rebuild: SHA-256 `56ae7850…`; main checkout rebuild: `507a0e01…`;
   the deterministic hash includes the source root path, so another SDK/path may differ — just
   verify `StardewModdingAPI.Hosting.EmbeddedEntry/IBakedModCatalog` are present and the
   `CanPropagateChanges`/`ShouldPropagate` methods are in the DLL). Optional:
   `bash native/monogame-compat/verify-refs.sh` (0 missing).
3. **Normal mods build** (`stage_bake.sh` unchanged): it reads the default SMAPI DLL path
   (`stage_bake.sh:468-475`), checks no-JIT Hosting types (`:494`), copies SMAPI + siblings into
   `<bake>/aot-inputs/`, then runs GamePatcher `use-managed-mod-content-images` on
   `aot-inputs/StardewModdingAPI.dll` (`:2064-2170`). Expect `bake.json.modContentImagesPatch`
   = applied, `verified: true`, patched `aot-inputs/StardewModdingAPI.dll` 934,400 B SHA-256
   `6ae8744e…` (helper `StardewMAPI.Nx.ModContent.dll` SHA-256 `01895ee5…` as before).
   Then `stage_aot.sh --bcl-patch --extra-assemblies-dir <bake>/aot-inputs
   --extra-library-trim` → `stage_link.sh` → `stage_nsp.sh` / `stage_package.sh` (other agents).
   Check `aot/logs/StardewModdingAPI.log`: 0 `Unable to compile method` lines (previous build
   compiled 12,886/12,887; the patched DLL adds the new methods, so expect the count to grow
   accordingly) and `aot-manifest.json` / RomFS contain the new SMAPI DLL. No new reflection,
   generics over value types, or dynamic code was added (the gate is direct calls + `Func<>`
   delegates over reference types + `HashSet<string>`).
4. **Deploy + hardware test** (real SWITCH V2; SD layout `/switch/StardewMAPI-nx/`):
   * Set the game language to a non-English locale (ru-RU as in the failing log).
   * Load a save, play briefly, return to title. Expect: no ~5–10 s freeze, music continues;
     in `SMAPI-latest.txt` the gap between `Context: returning to title` and the next SMAPI line
     is ≪1 s (was ~11 s), the report is `Invalidated N asset names (…).` followed by
     `Propagated 0 core assets.` (no `()`; our log fix), **0** `An error occurred while
     propagating`, **0** `Attempting to JIT`.
   * Return to title a second time (new save or reload + return) and confirm the same.
   * Reload the save / enter a few maps: title, portraits, cursors, tilesheets and world render
     as before (textures stayed in cache, untouched vanilla), and save load time is unchanged.
   * Optional mod-edit regression: with a mod that edits a texture and/or Data through
     `AssetRequested` (Content Patcher or a tiny test mod editing e.g. `Characters/Abigail` and
     `Data/Objects`), return to title → log should show `Propagated 2 core assets
     (Characters/Abigail, Data/Objects).` (plus its own `Mods/…` entries if any) and the edit is
     still applied after reloading; unedited textures stay skipped.
   * English locale: no `Invalidated …` on return to title before or after (unchanged).
5. **Docs**: `docs/research/smapi-aot-propagatetexture.md` remains the record of the earlier
   `CopyFromTexture` AOT hazard; its line "SMAPI DLL, SMAPI source/submodule … unchanged" is
   superseded by this patch.

## 6. Risks / limitations

* **Direct in-place texture mutation outside SMAPI events.** A mod that loads a shared
  `Texture2D` through `helper.GameContent.Load`, mutates it with `SetData`, and then calls
  `InvalidateCache` (no `AssetRequested` ops) would previously have had the cached texture
  overwritten by a fresh load; with this gate it is skipped and the mutated pixels remain.
  SMAPI's contract is to edit assets through `AssetRequested` (or `AssetReady`), which this fix
  still supports; misbehaving mods are the only gap. Not fixable without paying the readback or
  a content hash.
* **`AssetReady` users disable the optimization.** Any mod subscribed to `AssetReady` (even
  read-only) makes every invalidation propagate all assets as upstream → the ~11 s return-to-title
  remains for such mod sets. Correctness is preserved; can be refined later by tracking whether
  the handler actually mutates assets.
* **Sticky edited-asset tracking.** `AssetsLoadedWithModEdits` is never cleared, so an asset once
  loaded with mod ops keeps being propagated on later invalidations even after the mod stops
  editing it (correct, small cost proportional to edited assets only).
* **Localized variant heuristic.** Candidate ops are checked for the current locale and
  `_international`. A base-key cached texture that upstream would refresh from a vanilla localized
  file after a runtime language change (no mods involved) is not copied; the cache key for
  localized loads is the localized name, so this is a theoretical edge case only.
* **Extra `AssetRequested` handler calls.** Skipped assets now invoke handlers (up to 3 names each)
  where upstream would have invoked them while loading the fresh texture; NPCMapLocations-style
  handlers are cheap, but a pathological handler doing heavy work per call would notice. This is
  the same handler contract SMAPI already invokes for every load.
* **Stale prebuilt DLL.** Main's submodule `bin/Release/StardewModdingAPI.dll` predates `c3eaa12`;
  the coordinator must push/merge the submodule commit, rebuild SMAPI, and re-run `stage_bake.sh`
  so `aot-inputs/StardewModdingAPI.dll` becomes `6ae8744e…` (old `44d9695e…` is stale).
* **AOT.** No new AOT hazards are expected (no reflection/emit/closed value-type generics), but
  the rebuilt SMAPI has not been through `stage_aot.sh` here; check
  `aot/logs/StardewModdingAPI.log` for `Unable to compile method` as part of the rebuild.

## 7. Files / scratch index

| item | path |
| --- | --- |
| Parent branch / worktree | `work/asset-propagation-perf` @ `%TEMP%\opencode\wt-propagation-perf` (base main `dee0f7e`) |
| Submodule branch / commit | `external/Switch-Smapi` `work/asset-propagation-perf` @ `6ca17d3a53b94ab7926e6a9af7045d26def1f733` (base `c3eaa12`) |
| Changed in submodule commit | `upstream/SMAPI/src/SMAPI/Framework/ContentCoordinator.cs`, `Framework/ContentManagers/GameContentManager.cs`, `Framework/SCore.cs`, `Metadata/CoreAssetPropagator.cs`, `SMAPI.Tests/Core/CoreAssetPropagatorTests.cs` |
| Exported submodule patch | `%TEMP%\opencode\propagation-perf\switch-smapi-6ca17d3.patch` (57,910 B, SHA-256 `0e451d2c…c67cc`) |
| Rebuilt no-JIT SMAPI DLL | `%TEMP%\opencode\wt-propagation-perf\external\Switch-Smapi\upstream\SMAPI\src\SMAPI\bin\Release\StardewModdingAPI.dll` = `propagation-perf\StardewModdingAPI.nojit.patched.dll` (1,040,384 B, `56ae7850…`) |
| GamePatcher output | `propagation-perf\gp-out2\StardewModdingAPI.dll` (934,400 B, `6ae8744e…`), `game-patch-report.json`, `gp-pass.log` |
| Hardware log (read-only input) | `%TEMP%\opencode\json-hw1\SMAPI-latest.txt` (lines 54–59, 81–86), `launcher-20261222-002712.log` |
| Texture size report | `propagation-perf\texture-sizes\` (probe), `texture-sizes-186.tsv`, `texture-sizes-188.tsv` |
| Gate replay probe | `propagation-perf\gate-probe\`, result `gate-probe-result.txt` |
| Decompiled IL evidence | `propagation-perf\decompiled-CoreAssetPropagator.cs` |
| NPCMapLocations decompile | `propagation-perf\npc\` (`NPCMapLocations/ModEntry.cs:87,108-114`) |
