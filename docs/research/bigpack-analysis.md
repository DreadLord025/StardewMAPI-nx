# Big real mod pack compatibility analysis — Stardew Valley 2.0 by Bohan (patch 1.1)

**Date:** 2026-12-23
**Branch:** `work/bigpack-analysis` (base `main` @ `6fe4852`)
**Scope:** analysis + roadmap only. No source-code edits (one read-only helper script added:
`tools/bigpack-analysis/pack_stats.py`). The pack itself was never modified or committed.

**Inputs**

| Input | Path |
| --- | --- |
| Mod pack | `C:\Users\DreadLord\Downloads\StardewValley 2.0 by Bohan патч 1.1\Mods` (read-only) |
| Analyzer CLI | `src\StardewMAPI.Nx.Cli\bin\Release\net11.0\stardewmapi-nx.dll` (built from `6fe4852`) |
| Previous report | `build-final\pack-analysis.json` |
| Scratch (not committed) | `%TEMP%\opencode\bigpack-scratch\` (`analysis.json`, `analysis_extra.json`, `res_*.json`, `validate.json`, `inspect.json`, `manifests2.json`, `final_code.json`, table/stat dumps) |

**Related docs:** [`analyzer-gates.md`](analyzer-gates.md),
[`transpiler-harmony.md`](transpiler-harmony.md),
[`harmony-llvm-modscale.md`](harmony-llvm-modscale.md),
[`call26-mitigation.md`](call26-mitigation.md),
[`mod-test-matrix.md`](mod-test-matrix.md),
[`hw2-fps-load-analysis.md`](hw2-fps-load-analysis.md),
[`dotnet10-status.md`](dotnet10-status.md),
[`mod-bake-stage.md`](mod-bake-stage.md), [`baked-mod-catalog.md`](baked-mod-catalog.md).

---

## 0. TL;DR

1. **Measured pack (differs from the prompt's figures):** 16,046 files, **642,578,863 B (612.8 MiB)**,
   **137** `manifest.json` (68 code mods + 69 content packs), **72** DLLs (14.3 MiB, no bundled
   `0Harmony.dll`), **63** `content.json`. The 381-DLL / 64-content.json / 705 MB numbers were not
   reproduced. One manifest (`[CP] Sophia Dialogue Expansion\DynamicShader`) is nested inside a
   content-pack folder; SMAPI's one-level scan ignores it and so does our CLI (136 discovered).
2. **The `analyze --mods` baseline is deterministic:** re-running it reproduces
   `build-final/pack-analysis.json` exactly (Summary/Reports/Warnings/Errors SHA-256 equal):
   55 assemblies, **11 Green, 2 Amber, 38 Red, 4 Unknown**, 159 attribute patches, 311 dynamic
   Harmony calls, 18 Reflection.Emit, 1 P/Invoke, 2 unsupported APIs, 238 errors, 61 warnings.
3. **That 55-assembly view is incomplete, for three fixable reasons** (all verified):
   - **Our manifest parser is stricter than SMAPI.** It rejects 2-part versions (`"4.1"`, `"7.3"`,
     `"1.19"`) and a missing `Author`; SMAPI accepts them
     (`SemanticVersionReader.TryParse` makes the patch part optional; `ManifestValidator` requires
     only Name/Version/UniqueID). `mods validate` therefore rejects **22 manifests** (12 code + 10
     content packs) and cascade-skips **40 more** ("Missing required dependency 'spacechase0.SpaceCore'").
     `SpaceCore` itself is rejected.
   - **The analyzer cannot resolve `0Harmony`** (the pack ships none; SMAPI provides it). 5
     assemblies fail with `ANALYSIS_FAILED: Failed to resolve assembly '0Harmony, Version=2.2.2.0'`
     (BETAS, ConvenientInventory, SocializingSkill, SunberryVillage, SpaceCore). Putting the
     `0Harmony.dll` 2.2.2.0 facade beside a copy of each DLL makes them analyze: they contain
     **41 + 55 + 8 + 30 + 90 = 224 Harmony patch methods**, 28 transpilers and 66 dynamic calls.
     The true totals jump from 159 → **392** patch methods and 311 → **470** dynamic calls.
   - **12 code mods are skipped** by `analyze --mods` because of the parser strictness; they analyze
     fine via `analyze --assembly` (11 Red + SpaceCore, which still needs the 0Harmony facade).
4. **True code-assembly picture (67 of 68 code mods analyzed; the 68th is the nested dead mod):**
   **11 Green, 2 Amber, 54 Red**. The original 4 Unknown are all Red once `0Harmony` resolves.
   Main blockers by error volume:
   `HARMONY_NON_ATTRIBUTE_PATCH` 254 (11 mods, conventional `Prefix`/`Postfix`/`Transpiler`
   names — M1), `HARMONY_TRANSPILER_UNSUPPORTED` 41 (8 mods — M2/M3),
   `DYNAMIC_HARMONY_CALL` 32 (31 mods — M4), `DYNAMIC_CODE` 28 (but **only 6 mods really emit**;
   22 only reference `System.Reflection.Emit.ILGeneration/Primitives` for transpiler bodies),
   `NO_PUBLIC_MOD_TYPE` 20 (**false positive**: real SMAPI selects any concrete `Mod` subclass,
   `DefinedTypes.Where(IsAssignableFrom(typeof(Mod)) && !IsAbstract)` — internal entry classes work),
   `API_PROXY_INTERFACE_UNRESOLVED` 19 (15 mods — mostly a search-path/static-scan limitation).
5. **Content packs:** all **69** content packs are framework packs — **56 Content Patcher**, 7 Farm
   Type Manager, 6 Custom Companions — so **no content pack can run without a working framework**.
   Only 18 CP packs require CP alone; 18 also require SpaceCore; the rest need Custom Companions,
   MEEP, Item Extensions, BETAS, East Scarp, Ridgeside, SVE CP, etc. None of M1–M5 unlocks
   Content Patcher.
6. **Content Patcher is the surprise near-unlock:** CP 2.9.0 has **0 Harmony patches, 0 dynamic
   Harmony calls, no Reflection.Emit, no P/Invoke**. Its only errors are the false-positive
   `NO_PUBLIC_MOD_TYPE` and one generic `GetApi<TApi>` proxy resolution (`BaseIntegration`). Its
   real risks are AOT reflection (`MakeGenericMethod` ×4, `CreateDelegate`), 56 packs/2,350 changes
   of runtime load, and memory/time. A dedicated **CP enablement track** is the highest-value item
   in this pack (worth up to 18 CP-only packs immediately, 56 with more frameworks).
7. **Unlock projection (analyzer-gate model, see §3.2):** today 11G/2A → after analyzer fixes
   13G/8A/46R → +M1 14G/11A/42R → +M4 19G/17A/36R (M2/M3 alone adds 0 complete mods because every
   transpiler mod also has another blocker) → +M3 + "ILGeneration-only DYNAMIC_CODE is benign"
   **26G/31A/10R**. Residual hard Red: 6 real-emit mods (BETAS, BetterCrafting, LuckSkill,
   SinZsEventTester, StardewUI, StardewHack), PerfectionHandbook (DLR), StardewStabilizer (Win32),
   ConsoleCommands (Process.Start), and SpaceCore (Process.Start only).
8. **Runnable today with baked SMAPI (Green, 11):** AutoAnimalDoors, ESBarberShop, Event Lookup
   (`EventTable`), HealthBars by Bohan, NPC Map Locations, Save Backup, Stardew CPU Affinity,
   Stardew High Priority, Texture Cache Purge, To-Dew, Zoom Level — plus `StardustCore` (Amber,
   standalone). Caveats: Save Backup duplicates SMAPI's built-in (`SMAPI.SaveBackup`), CPU
   Affinity / High Priority are "Windows only" by description (`Process.ProcessorAffinity` /
   `PriorityClass` are not gated by the analyzer), and Happy Birthday (Amber) **requires
   ContentPatcher 2.9.0** in its manifest so it is not runnable without CP.
9. **Scale risk is not CALL26 any more** (co-located tables removed the window limit). All 67 code
   entry DLLs total 14.25 MiB → roughly 22–24 MiB AOT `.text` (1.55–1.67× DLL size, NPCMapLocations
   anchor 251 KB/150 KB); link/AOT size is comfortable. The real risks with 100+ mods are
   **compatibility** (this report), **NRO/RomFS size** (the pack's 613 MiB content), **build time**
   (LLVM AOT), and **Switch RAM / load time** (11,022 PNGs 234 MiB compressed, 143 OGG 200 MiB,
   940 TMX 68 MiB, 2,350 CP changes; hw2 baseline already shows +85 MB heap after one load with a
   single mod, a 1,592 MB configured mono heap, ~10 s clean loads and 60 fps at 16.3 ms base).

---

## 1. Pack composition

### 1.1 Measured inventory

Reproduce: `python tools/bigpack-analysis/pack_stats.py --pack "<Mods>"` (and the PowerShell
counts in §5).

| Metric | Value |
| --- | ---: |
| Files | 16,046 |
| Bytes | 642,578,863 (612.8 MiB) |
| `manifest.json` | 137 |
| Code mods (EntryDll) | 68 (67 loadable; 1 nested inside a content pack → ignored by SMAPI) |
| Content packs (`ContentPackFor`) | 69 |
| DLLs | 72 (14.3 MiB; 68 entry DLLs 14.25 MiB + 4 helper: `SpaceCore.Content.Engine/Parser.dll` ×2 each) |
| `0Harmony.dll` in pack | 0 (SMAPI provides it) |
| `content.json` | 63 (56 CP + 7 FTM; the 6 CC packs have companion data, no content.json) |
| i18n `ru/default/en/uk.json` | 177 |
| MinimumApiVersion values | 41 manifests omit it; highest `4.5.2` (SaveBackup), `4.4` (2), `4.3.2` (5) — all ≤ no-JIT SMAPI 4.5.2 |

Top-level folders: 107 under `Mods`; 18 of them are containers without their own manifest that hold
several manifests (`Stardew Valley Expanded`, `Ridgeside Village`, `East Scarp REMASTERED`,
`Sword & Sorcery`, `Sunberry Village`, `Visit Mount Vapius`, `Frontier Farm`,
`Immersive Farm 2 Remastered`, `Always Raining in the Valley SBV`, `[CP] Ranch Expansion`,
`[NPC] Eli and Dylan`, `[NPC] Metalcore Goes Cottagecore`, `[NPC] Ripley`, `BetterJunimos`,
`BinningSkill`, `LuckSkill`, `SocializingSkill`, `Vanilla Plus Professions`).

### 1.2 Code mods vs content packs

- **68 code-mod manifests** → 67 analyzed (table §2.3). 1 nested/dead (`[CP] Sophia Dialogue
  Expansion\DynamicShader`, 1.0 MiB DLL; SMAPI's `ModScanner` treats a folder with a manifest as a
  mod and does not recurse, so it is never loaded on PC either; remove it).
- **69 content-pack manifests**: **56 Content Patcher**, **7 Farm Type Manager**, **6 Custom
  Companions** (0 asset-only packs).
- Pack hygiene: the `ConsoleCommands` and `SaveBackup` folders carry SMAPI's own built-in
  manifests (same UniqueIDs `SMAPI.ConsoleCommands` / `SMAPI.SaveBackup`; versions 4.5.2 / 4.2.1;
  `source: SMAPI/src/SMAPI.Mods.*`). Nothing in the bake pipeline references them, so they are
  redundant copies; `ConsoleCommands` is Red (`Process.Start`), `SaveBackup` is Green only because
  this copy is an ordinary SMAPI mod. Drop both from any Switch set.
- Non-runtime junk: 1 PSD (18.1 MiB, `[CP] DaisyNiko's Tilesheets\assets\Panorama\panorama-new.psd`),
  9 XCF (1.4 MiB), 7 PDB (0.3 MiB), 227 FTM `.save` state files (1.0 MiB), 7 `.mgfxo` (0.3 MiB
  shader cache for DynamicShader).

### 1.3 Framework dependency graph (manifest `Dependencies`, 352 edges; 194 inside pack, 167 to
outside mods, all outside ones optional; 0 missing required)

Reverse dependencies (required / optional dependents):

| Target | Req | Opt | Who depends on it (required) |
| --- | ---: | ---: | --- |
| `spacechase0.SpaceCore` | 26 | 2 | Bear Family, Binning Skill, East Scarp Locations/NPCs, Fish of Stardew, Json Assets, Luck Skill, RSV code, RSV CC, RSV CP, SocializingSkill, SnS CP, SnS code, Vanilla Plus Professions, Visit Mount Vapius CP, Animated East Scarp Fish, Animated Fish (+SVE), Animated Food, Animated Furniture, Animated Mining, Animated RSV Fish, Animated Slime Eggs, Cornucopia Artisan Machines/More Crops, Metalcore Goes Cottagecore |
| `Pathoschild.ContentPatcher` | 11 req + **56 `ContentPackFor`** | 13 | Binning Skill, CMCT, FTM, Frontier Farm, Happy Birthday, IF2R, Luck Skill, [CP] Luck Skill, RSV code, SocializingSkill, Sunberry code |
| `PeacefulEnd.CustomCompanions` | 6 (+ **6 `ContentPackFor`**) | 0 | ARV, RSV CP, Sunberry CP, Eli & Dylan, Metalcore, Ripley |
| `FlashShifter.StardewValleyExpandedCP` | 5 | 10 | Frontier Farm, IF2R, Animated Fish SVE, Seasonal Outfits SVE, Sophia Dialogue Expansion |
| `Lemurkat.EastScarp` | 5 | 1 | East Scarp NPCs, SnS CP, Animated East Scarp Fish, Eli & Dylan, Metalcore |
| `DecidedlyHuman.MappingExtensionsAndExtraProperties` | 4 | 0 | Bear Family, East Scarp NPCs, SnS CP, Metalcore |
| `mistyspring.ItemExtensions` | 3 | 1 | Fish of Stardew, Sunberry CP, Visit Mount Vapius CP |
| `focustense.StardewUI` | 3 | 0 | Livestock Bazaar, Pen Pals, Perfection Handbook |
| `Rafseazz.RidgesideVillage` | 3 | 0 | RSV CP, Animated RSV Fish, RSV Seasonal Outfits |
| `Spiderbuttons.BETAS` | 3 | 0 | Bear Family, Eli & Dylan, Metalcore |
| `spacechase0.GenericModConfigMenu` | 1 | 14 | Bear Family (optional for 14 others) |
| `selph.ExtraMachineConfig` | 1 | 0 | Cornucopia Artisan Machines |
| `DLX.Bundles` | 2 | 0 | Always Raining in the Valley, Visit Mount Vapius |
| `drbirbdev.BirbCore` | 2 | 0 | Binning Skill, SocializingSkill |
| `Esca.EMP` | 2 | 0 | [CP] VPP Data, Visit Mount Vapius CP |
| `skellady.SBVCP` | 2 | 1 | ARV, Ripley |
| `bcmpinc.StardewHack` | 1 | 0 | Bigger Backpack |
| `Omegasis.StardustCore` | 1 | 0 | Happy Birthday |
| `Omegasis.HappyBirthday` | 1 | 0 | Happy Birthday Russian Translation |
| `hawkfalcon.BetterJunimos` | 1 | 0 | [CP] Better Junimos Config Wizard |
| `drbirbdev.BinningSkill` / `SocializingSkill` | 1 / 1 | 0 | [CP] BinningSkill / [CP] SocializingSkill |
| `Esca.FarmTypeManager` | 1 (+ **7 `ContentPackFor`**) | 0 | Sunberry CP (FTM itself requires CP) |
| `KCC.SnS` | 1 | 0 | SnS CP |
| `FlashShifter.SVECode` | 1 | 0 | SVE CP |
| `FlashShifter.SVE-FTM` | 1 | 0 | Stardew Valley Expanded |

Code mods that *call* `GetApi`/reference the frameworks (analyzer `UsesContentPatcher` /
`UsesSpaceCore`): 21 CP mentions, 18 SpaceCore mentions — the dependency graph is wider than the
manifest edges because many integrations are optional `GetApi` calls.

### 1.4 Content / asset volume

| Extension | Files | Size |
| --- | ---: | ---: |
| `.png` | 11,022 | 234.0 MiB |
| `.ogg` | 143 | 199.9 MiB |
| `.tmx` | 940 | 68.3 MiB |
| `.json` | 2,988 | 61.1 MiB |
| `.psd` | 1 | 18.1 MiB |
| `.dll` | 72 | 14.3 MiB |
| `.tbin` | 469 | 12.3 MiB |
| `.xcf` | 9 | 1.4 MiB |
| `.xnb` | 55 | <0.1 MiB |
| `.save` (FTM state) | 227 | 1.0 MiB |

- Top folders (MiB): Stardew Valley Expanded 125.9, Sword & Sorcery 83.3, Ridgeside Village 74.5,
  East Scarp REMASTERED 57.7 (top 4 = 341.4 MiB = 55.7 %), [CP] Seasonal Cute Characters 33.8,
  Bear Family Custom NPCs 28.3, [NPC] Eli and Dylan 25.2, [CP] DaisyNiko's Tilesheets 24.5,
  Sunberry Village 22.7, Visit Mount Vapius 15.7, Always Raining in the Valley SBV 14.1,
  [CP] Seasonal Outfits - SVE 12.3, [CP] HxW Tilesheets 11.7, WU-Bear Family portrait 10.1.
- Content packs: 63 `content.json` = 3,397,535 B (3.3 MiB). CP `Format` distribution: 2.0/2.0.0
  (31), 2.4.0 (12), 2.3/2.3.0 (5), 2.5→2.6 (5), 2.8→2.9 (2), 1.23.0 (1), none (7 FTM packs).
  CP top-level `Changes`: **2,350** entries (EditData 779, Include 520, EditImage 517, Load 366,
  EditMap 168) — i.e. ~1,830 real operations + 520 dynamic includes. Packages are flat (no pack uses
  `Include` at top level; conditionals/Includes are inside `Changes`).
- **18 CP-only packs** (required deps = CP only, so they are the first benefit of a working CP):
  Additional Special Orders, Aquatic Sea Fish, DaisyNiko's Tilesheets, East Scarp TileSheet Fixes,
  Fancy Crops and Foraging Retexture, HxW Tilesheets, Ilucie's Legendary Fish Family, Jas
  expansion, Lumisteria Tilesheets - Indoor, Lumisteria Tilesheets - Outdoor, Marnie Immersive,
  Part of a Saloon Breakfast, Penny Expanded Patch for SVE, PlatinumCats' Tilesheets, Remapping,
  Seasonal Cute Characters, SmolHooman's Wild Critter Tweaks, [CP] Luck Skill.
- 18 CP packs **also require SpaceCore** (East Scarp Locations/NPCs, Visit Mount Vapius, Animated
  Fish/Food/Furniture/Mining/RSV/ES/Slime, Cornucopia Artisan Machines/More Crops, Bear Family,
  Fish of Stardew, RSV CP, SnS CP, Metalcore). Others require Custom Companions (6), East Scarp (5),
  MEEP (4), BETAS (3), Item Extensions (3), RSV (3), SBVCP (2), DLX.Bundles (2), EMP (2), GMCM (1),
  ExtraMachineConfig (1), Better Junimos (1), BinningSkill (1), PeliQ (1), Happy Birthday (1).
- The 7 FTM packs need Farm Type Manager (which itself requires CP); 6 CC packs need Custom
  Companions (RSV CC also requires SpaceCore; the rest depend only on CC or on other packs).

### 1.5 Green/Amber mods — runnable today with baked SMAPI

| Mod (assembly) | Version | Verdict | Harmony / dynamic / emit | Notes |
| --- | --- | --- | --- | --- |
| AutoAnimalDoors | 4.2.0 | Green | 0 / 0 / no | pure SMAPI events |
| East Scarp: Barber Shop (`ESBarberShop`) | 3.0.9 | Green | 0 / 0 / no | standalone part of East Scarp; no manifest deps |
| Event Lookup (`EventTable`) | 0.2.9 | Green | 0 / 0 / no | console/menu event lookup |
| HealthBars by Bohan (`HealthBarsPlus`) | 1.0.0 | Green | 0 / 0 / no | pack-author mod |
| NPC Map Locations (`NPCMapLocations`) | 3.5.0 | Green | 0 / 0 / no | the existing hardware baseline |
| Save Backup (`SaveBackup`) | 4.2.1 | Green | 0 / 0 / no | **duplicate of SMAPI built-in** `SMAPI.SaveBackup` — drop |
| Stardew CPU Affinity (`StardewAffinity`) | 1.0.0 | Green | 0 / 0 / no | **"Windows only"** (`Process.ProcessorAffinity`, not analyzer-gated) — drop on Switch |
| Stardew High Priority (`StardewPriority`) | 1.2.0 | Green | 0 / 0 / no | **"Windows only"** (`Process.PriorityClass`) — drop on Switch |
| Texture Cache Purge (`TextureCachePurge`) | 1.2.0 | Green | 0 / 0 / no | optional GMCM integration |
| To-Dew (`ToDew`) | 2.6.3 | Green | 0 / 0 / no | in-game to-do list |
| Zoom Level (`ZoomLevel`) | 4.5.1 | Green | 0 / 0 / no | optional GMCM integration |
| Happy Birthday (`HappyBirthday`) | 3.21.4 | Amber | 0 / 0 / no | warnings: mentions CP, `StardustCore` ref not beside it; **manifest requires CP 2.9.0 + StardustCore** → not truly runnable without CP |
| StardustCore | 3.1.1 | Amber | 0 / 0 / no | warning: mentions SpaceCore; framework for Happy Birthday only |

So the **clean Switch-runnable set today is 9 mods**: the 8 non-builtin, non-Windows Green mods +
`StardustCore` (the 2 Amber pair is only useful once CP works). Everything else in the pack is Red
(54) and no content pack can load without a framework. Note the analyzer verdict does not check
manifest dependency availability or runtime behaviour (see Happy Birthday above).

### 1.6 Manifest/parser findings (our CLI vs real SMAPI)

`mods validate` on the untouched pack: 136 discovered, **49 code mods loaded + 25 content packs
loaded = 74**, **62 skipped**, 189 warnings, 62 errors, exit 1.

- **22 skips are "Invalid mod"** because our `Core/SemanticVersion.cs:129` requires 3 numeric
  parts and `Core/ModManifestParser.cs:115` requires `Author`. Real SMAPI:
  `SMAPI.Toolkit/.../SemanticVersionReader.cs` parses major.minor then an *optional* `.patch` (so
  `4.1`, `7.3`, `1.19`, `1.1`, `1.4`, `1.12` are valid), and `ManifestValidator.cs` only requires
  Name, Version (≠ 0.0.0) and UniqueID — `Author` is not required.
  - 12 code mods: BiggerBackpack (7.3), CustomBush (4.1), ExperienceBars (4.1), GenericModConfigMenu
    (4.1), JsonAssets (4.1), LivestockBazaar (4.4), MiscMapActionsProperties (4.3), NovaNPCTest
    (3.18), PerfectionHandbook (4.4), **SpaceCore (4.1)**, StardewHack (7.4),
    VisitMountVapius\VisitMountVapius (missing Author).
  - 10 content packs: [CP] Aquatic Sea Fish (1.1), [CP] DaisyNiko's Tilesheets (1.12),
    [CP] Event Lookup Locations (1.4), [CP] RSV Seasonal Outfits (CPF 1.9), [FTM] Frontier Farm
    (CPF 1.19), [FTM] Immersive Farm 2 (CPF 1.19), [FTM] Ridgeside Village (CPF 1.8),
    [FTM] Stardew Valley Expanded (CPF 1.19), [FTM] Sunberry Village (3.0 / CPF 1.8),
    East Scarp FTM (2.5).
- **40 skips are cascade** from SpaceCore being rejected: 32 of the 40 skip reasons name
  `spacechase0.SpaceCore` (direct or chained, plus RSV/Animated/Sunberry/SVE/Always Raining chains). Fixing the parser would make all 136
  discovered mods load (62 skipped → 0) — a one-file, zero-risk win.
- Other manifest warnings (189 in validate): 2-part `Dependencies[].MinimumVersion` (BiggerBackpack,
  StardewHack), duplicate dependency entries (`LemurKat.EastScarpe.CP`, `minervamaga.CP.eemieMapRecolour`,
  `Fellowclown.Patches`), 0 invalid JSON. 55 manifests use JSONC comments (`/* ... */` from
  ModManifestBuilder) — the SMAPI-style parser handles them; our `mods validate`/`analyze` handles
  them; simple `json.loads` does not (the helper script strips comments).

---

## 2. Code-assembly analysis (67 code assemblies)

### 2.1 What was re-run and how the numbers were merged

| Run | Command | Result |
| --- | --- | --- |
| A. Baseline 55 | `stardewmapi-nx analyze --mods "<pack>\Mods" --json analysis.json` (4.1 s) | identical to `build-final/pack-analysis.json`: **55** (11G/2A/38R/4U), patches 159, dynamic 311, emit 18, P/Invoke 1, unsupported 2, errors 238, warnings 61, info 75; 28 manifest warnings; 0 errors |
| B. 12 skipped code mods | `stardewmapi-nx analyze --assembly ...` for the 12 parser-rejected DLLs → `analysis_extra.json` | 11 Red + 1 Unknown (SpaceCore `ANALYSIS_FAILED`: `0Harmony 2.2.2.0` unresolved) |
| C. 5 `0Harmony`-failed | copied DLL (+ `0Harmony.dll` 2.2.2.0 facade from `external/Switch-Smapi/upstream/SMAPI/build/0Harmony.dll`) into scratch and ran `analyze --assembly` → `res_*.json` | BETAS, ConvenientInventory, SocializingSkill, SunberryVillage, SpaceCore now analyze fully |

Merged: **67 assemblies** (A with the 4 Unknowns replaced by C + B with SpaceCore replaced by C).
Only the nested `DynamicShader.dll` has no report.

**Merged totals (67):** Green 11, Amber 2, **Red 54**, Unknown 0.
Harmony patch methods **392** = Prefix 124, Postfix 226, Transpiler 41, Finalizer 1 (14 mods;
254 of them convention-named only). Dynamic Harmony calls **470** = `Patch` 450, `PatchAll` 14,
`Unpatch` 4, `UnpatchAll` 1, `ReversePatch` 1 (38 mods). Reflection.Emit 28 assemblies
(DynamicMethod 5, TypeBuilder 1, AssemblyBuilder 2). P/Invoke imports 1. Unsupported APIs 4.

Error codes across the 67 (this is the blocker inventory):

| Error code | Issues | Mods | Meaning |
| --- | ---: | ---: | --- |
| `HARMONY_NON_ATTRIBUTE_PATCH` | 254 | 11 | patch method found only by conventional name (`Prefix`/`Postfix`/`Transpiler`/`Finalizer`) in a `[HarmonyPatch]` class; Patcher scans role attributes only |
| `HARMONY_TRANSPILER_UNSUPPORTED` | 41 | 8 | `[HarmonyTranspiler]`/conventional transpiler; Patcher never runs transpilers (M2 host is opt-in and facade lacks the type surface, M3) |
| `DYNAMIC_HARMONY_CALL` | 32 | 31 | manual `Harmony.Patch` (450 calls) / `ReversePatch` (1) — not baked offline |
| `DYNAMIC_CODE` | 28 | 28 | Reflection.Emit reference: **6 real emit**, **22 ILGeneration/Primitives-only** (transpiler bodies) |
| `NO_PUBLIC_MOD_TYPE` | 20 | 20 | **false positive** — SMAPI allows non-public concrete `Mod` subclasses |
| `API_PROXY_INTERFACE_UNRESOLVED` | 19 | 15 | `GetApi<T>` interface not found beside the mod (dependency mod or generic base helper) |
| `UNSUPPORTED_PROCESS_START` | 3 | 3 | ConsoleCommands, PerfectionHandbook, SpaceCore |
| `NO_MOD_TYPE` | 1 | 1 | BiggerBackpack (references SMAPI, defines no `Mod` subclass; it relies on StardewHack's rewrite pipeline) |
| `DYNAMIC_DLR_UNSUPPORTED` | 1 | 1 | PerfectionHandbook (`Microsoft.CSharp` / `dynamic`) |
| `HARMONY_PATCH_RETURN_TYPE_UNSUPPORTED` | 1 | 1 | SpaceCore (pass-through postfix return — M1) |
| `UNSUPPORTED_WIN32` | 1 | 1 | StardewStabilizer (`psapi.dll!EmptyWorkingSet`) |
| `HARMONY_FACADE_MEMBER_UNSUPPORTED` | 1 | 1 | UIInfoSuite2Alt (`AccessTools.FieldRefAccess`) |

Warnings 90 (`USES_CONTENT_PATCHER` 21, `USES_SPACECORE` 18, `MISSING_ASSEMBLY_DEPENDENCY` 15,
`REFLECTION_CREATE_DELEGATE` 11, `REFLECTION_MAKE_GENERIC` 7, `HARMONY_PATCH_TARGET_UNKNOWN` 6,
`DYNAMIC_HARMONY_CALL` 5, `USES_PYTK` 5, `SKIASHARP_REFERENCE` 1, `MOD_CONTENT_TMX_TRIM_RISK` 1);
Info 83 (`MOD_CONTENT_PNG_MANAGED_DECODER` 54, `MANIFEST_UNSUPPORTED_DEPENDENCY` 29).

### 2.2 Root-cause grouping

**A. Harmony convention names (`HARMONY_NON_ATTRIBUTE_PATCH`, 254 / 11 mods)** — Sword and Sorcery
121, SpaceCore 86, SVE 20, SocializingSkill 8, BinningSkill 5, VisitMountVapius 4, NovaNPCTest 3,
East Scarp 2, FixBohan 2, MultipleMiniObelisks 2, BETAS 1. Real Harmony discovers these by name
(`GetPatchType`); the Patcher does not yet (M1 semantics, listed "remaining" in
`transpiler-harmony.md`).

**B. Transpilers (`HARMONY_TRANSPILER_UNSUPPORTED`, 41 / 8 mods)** — BETAS 17, Sword and Sorcery 10,
ConvenientInventory 5, SpaceCore 4, SunberryVillage 2, BinningSkill 1, FixBohan 1, VisitMountVapius 1.
Targets include heavy methods (`NPC.draw`, `NPC.DrawBreathing`, `Inventory.WriteXml/ReadXml`,
`IClickableMenu.drawHoverText`, `InventoryMenu.draw/rightClick`, `Toolbar.draw`, `Crop.harvest`,
`Farmer.gainExperience`, `Game1._newDayAfterFade`, `ShopMenu.tryToPurchaseItem`, `Object` methods,
`GameLocation.CheckGarbage`). **Every one of these 8 mods also has another blocker** (real emit, M4
dynamic, M1 conventions, false-positive analyzer errors), so M2/M3 alone flips no complete mod.

**C. Manual `Harmony.Patch` (`DYNAMIC_HARMONY_CALL`, 32 / 31 mods)** — the largest *unlock* class:
Big patterns are ItemExtensions 51 calls, ExtraMachineConfig 53, RidgesideVillage 42, SVE 28+28,
MiscMapActionsProperties 66+ReversePatch, Unlockable Bundles 21, CompactSearchableShopMenu 20,
UIInfoSuite2Alt 18, BetterCrafting 13, CustomBush 12, CustomCompanions 12, MEEP 10, EMP 9, FTM 8,
JsonAssets 8, MailFrameworkMod 3, PenPals 3, Sunberry 3, CustomTokens 1, BetterJunimos 1,
ObjectColorStackSizeFix 1, PeliQ 1, showFishInWater 1, VanillaPlusProfessions 1, StardewHack 1,
SpaceCore 51+2, ConvenientInventory 1, BETAS 5, Sword and Sorcery 2, StardewUI 2, LivestockBazaar 2.
`PatchAll` (14 calls) is Info when the assembly has attribute patches (the stub routes to the
offline plan) and Warning in the 2 mods with no attribute patch methods at all (BirbCore,
JsonAssets: their patches are generated at runtime from framework metadata, so offline they would
apply nothing — see §3.3).

**D. `DYNAMIC_CODE` (28 mods) — two very different things:**
- **Real runtime IL generation (6 mods)**: BETAS (DynamicMethod), BetterCrafting
  (DynamicMethod + AssemblyBuilder), LuckSkill (DynamicMethod), SinZsEventTester (DynamicMethod),
  StardewUI (DynamicMethod), StardewHack (TypeBuilder + AssemblyBuilder). Hard/impossible under
  full AOT without an offline emit reimplementation.
- **Type-reference only (22 mods)**: only reference `System.Reflection.Emit.ILGeneration` and/or
  `System.Reflection.Primitives` (OpCode/ILGenerator/ExceptionBlock/OperandType) inside transpiler
  code — BinningSkill, BiggerBackpack, BirbCore, CompactSearchableShopMenu, ConvenientInventory,
  CrossModCompatibilityTokens, CustomBush, EMP, ExtraMachineConfig, FixBohan, ItemExtensions,
  JsonAssets, MiscMapActionsProperties, PenPals, RidgesideVillage, SpaceCore, SVE, SunberryVillage,
  SwordAndSorcery, UIInfoSuite2Alt, VanillaPlusProfessions, VisitMountVapius. They do not emit;
  they need the M3 facade surface to link (so the transpiler method body compiles in AOT), and the
  analyzer should stop calling them dynamic code.

**E. Analyzer-only false positives / resolution limits**
- `NO_PUBLIC_MOD_TYPE` 20 mods: BETAS, BirbCore, ContentPatcher, CrossModCompatibilityTokens,
  CustomBush, EastScarp, ExpandedPreconditionsUtility, ExperienceBars, ExtraMachineConfig,
  FastAnimations, GenericModConfigMenu, LocationPreload, LookupAnything, ObjectColorStackSizeFix,
  PenPals, SpaceCore, StardewUI, TractorMod, VisitMountVapius, NovaNPCTest.
  Real SMAPI (`Session/SCore.cs::TryLoadModEntry`) selects `DefinedTypes.Where(type =>
  typeof(Mod).IsAssignableFrom(type) && !type.IsAbstract).Take(2)` — visibility is irrelevant, and
  the no-JIT build uses the baked catalog's `ModType`. Proof: ContentPatcher's own `ModEntry` is
  `IsPublic: false` and works on PC. `MULTIPLE_MOD_TYPES` has the same visibility bug.
- `API_PROXY_INTERFACE_UNRESOLVED` 19 / 15 mods: the interface lives in the *dependency mod's*
  assembly (e.g. `ContentPatcher.IContentPatcherAPI` in CP.dll, `SpaceShared.APIs.*` in SpaceCore,
  GMCM API interface in GMCM) or is reached through a generic helper (`GetApi<TApi>('(dynamic target
  id)')` in Pathoschild.Stardew.Common `BaseIntegration`, SpaceShared.ModExtensions, Leclair
  BaseAPIIntegration, UIInfoSuite2Alt ApiManager). The analyzer only probes the mod's own folder.
  Explicit-ID sites (CrossModCompatibilityTokens, FarmTypeManager, JsonAssets, SpaceCore,
  ExperienceBars, GenericModConfigMenu, SwordAndSorcery ×5) become resolvable with a cross-mod
  search dir; the generic-helper ones need call-site generic instantiation resolution or an explicit
  pass/allow.
- `ANALYSIS_FAILED` 5 (all `0Harmony` unresolved) — fixed by shipping/probing the 0Harmony facade.
- `MISSING_ASSEMBLY_DEPENDENCY` 15 warnings are all "assembly of another mod in the pack is not
  beside this one" (ContentPatcher, Pintail, StardewHack, BirbCore, SpaceCore,
  StardustCore) — expected in a multi-mod pack, resolved at bake time by `--mods-dir`/catalog.

**F. Hard platform / mod-specific blockers** — Process.Start (ConsoleCommands, PerfectionHandbook,
SpaceCore), DLR (PerfectionHandbook), Win32 `psapi` P/Invoke (StardewStabilizer),
`AccessTools.FieldRefAccess` facade member (UIInfoSuite2Alt), BiggerBackpack (no Mod type; depends
on StardewHack runtime IL), StardewUI (SkiaSharp reference + DynamicMethod; required by PenPals,
LivestockBazaar, PerfectionHandbook).

### 2.3 Per-mod table (67 code assemblies, merged)

Legend: **Harmony patch methods** = analyzer's `HarmonyPatches` (role attributes + conventional
names), `Px` Prefix / `Po` Postfix / `T` Transpiler / `Fi` Finalizer. **Dynamic** = `Patch`,
`PatchAll`, `Unpatch`/`UnpatchAll`, `ReversePatch` calls. **Emit** = `DM` DynamicMethod, `TB`
TypeBuilder, `AB` AssemblyBuilder, `ILGen ref` = only `Reflection.Emit.ILGeneration/Primitives` type
references. **Errors** short codes: NAP `HARMONY_NON_ATTRIBUTE_PATCH`, TR
`HARMONY_TRANSPILER_UNSUPPORTED`, DYN `DYNAMIC_HARMONY_CALL`, DC `DYNAMIC_CODE`, NPUB
`NO_PUBLIC_MOD_TYPE`, API `API_PROXY_INTERFACE_UNRESOLVED`, NOMOD `NO_MOD_TYPE`, PROC
`UNSUPPORTED_PROCESS_START`, DLR `DYNAMIC_DLR_UNSUPPORTED`, WIN32 `UNSUPPORTED_WIN32`, FAC
`HARMONY_FACADE_MEMBER_UNSUPPORTED`, RET `HARMONY_PATCH_RETURN_TYPE_UNSUPPORTED`.
**Scan source**: blank = `analyze --mods` (55-scan set), `extra` = parser-rejected → analyzed with
`--assembly`, `0H` = needed `0Harmony.dll` 2.2.2.0 beside the DLL (4 were Unknown in the 55 report,
SpaceCore was `extra`+failed).

| Assembly | Verdict | Harmony patch methods (Px/Po/T/Fi) | Dynamic Harmony calls | Reflection.Emit | P/Inv | Unsupp. API | Errors (code×n) | Required manifest deps | Scan source |
|---|---|---|---|---|---:|---:|---|---|---|
| AutoAnimalDoors | Green | — | — | — | — | — | — | — |  |
| BETAS | Red | 41 (P5/P19/T17) | 7 (Patch:5, PatchAll:1, UnpatchAll:1) | DM | — | — | TR×17, DC, DYN, NAP, NPUB | — | 0H |
| BetterCrafting | Red | — | 15 (Patch:13, Unpatch:2) | DM+AB | — | — | API, DC, DYN | — |  |
| BetterJunimos | Red | — | 1 (Patch:1) | — | — | — | DYN | — |  |
| BiggerBackpack | Red | — | — | ILGen ref | — | — | DC, NOMOD | SHack | extra |
| BinningSkill | Red | 5 (P1/P3/T1) | — | ILGen ref | — | — | NAP×5, DC, TR | Birb, CP, SC |  |
| BirbCore | Red | — | 1 (PatchAll:1) | ILGen ref | — | — | DC, NPUB | — |  |
| CompactSearchableShopMenu | Red | — | 20 (Patch:20) | ILGen ref | — | — | DC, DYN | — |  |
| ConsoleCommands | Red | — | — | — | — | 1 | PROC | — |  |
| ContentPatcher | Red | — | — | — | — | — | API, NPUB | — |  |
| ConvenientInventory | Red | 55 (P17/P33/T5) | 2 (Patch:1, PatchAll:1) | ILGen ref | — | — | TR×5, DC, DYN | — | 0H |
| CrossModCompatibilityTokens | Red | — | — | ILGen ref | — | — | API, DC, NPUB | CP |  |
| CustomBush | Red | — | 12 (Patch:12) | ILGen ref | — | — | API, DC, DYN, NPUB | — | extra |
| CustomCompanions | Red | — | 12 (Patch:12) | — | — | — | DYN | — |  |
| CustomTokens | Red | — | 1 (Patch:1) | — | — | — | DYN | — |  |
| EastScarp | Red | 8 (P4/P4) | 1 (PatchAll:1) | — | — | — | NAP×2, NPUB | — |  |
| EMP | Red | — | 9 (Patch:9) | ILGen ref | — | — | DC, DYN | — |  |
| ESBarberShop | Green | — | — | — | — | — | — | — |  |
| EventTable | Green | — | — | — | — | — | — | — |  |
| ExpandedPreconditionsUtility | Red | — | — | — | — | — | API, NPUB | — |  |
| ExperienceBars | Red | — | — | — | — | — | API, NPUB | — | extra |
| ExtraMachineConfig | Red | — | 53 (Patch:53) | ILGen ref | — | — | DC, DYN, NPUB | — |  |
| FarmTypeManager | Red | — | 8 (Patch:8) | — | — | — | API, DYN | CP |  |
| FastAnimations | Red | — | — | — | — | — | API, NPUB | — |  |
| FixBohan | Red | 2 (T1/F1) | 1 (PatchAll:1) | ILGen ref | — | — | NAP×2, DC, TR | — |  |
| GenericModConfigMenu | Red | — | — | — | — | — | API, NPUB | — | extra |
| HappyBirthday | Amber | — | — | — | — | — | — | Stardust, CP |  |
| HealthBarsPlus | Green | — | — | — | — | — | — | — |  |
| ItemExtensions | Red | — | 51 (Patch:51) | ILGen ref | — | — | DC, DYN | — |  |
| JsonAssets | Red | — | 9 (Patch:8, PatchAll:1) | ILGen ref | — | — | API, DC, DYN | SC | extra |
| LivestockBazaar | Red | — | 2 (Patch:2) | — | — | — | DYN | SUI | extra |
| LocationPreload | Red | — | — | — | — | — | NPUB | — |  |
| LookupAnything | Red | — | — | — | — | — | API, NPUB | — |  |
| LuckSkill | Red | 1 (P1) | 1 (PatchAll:1) | DM | — | — | DC | moonslime.LuckSkill.CP, CP, SC |  |
| MailFrameworkMod | Red | — | 3 (Patch:3) | — | — | — | DYN | — |  |
| MappingExtensionsAndExtraProperties | Red | — | 10 (Patch:10) | — | — | — | DYN | — |  |
| MiscMapActionsProperties | Red | — | 67 (Patch:66, ReversePatch:1) | ILGen ref | — | — | DYN×2, DC | — | extra |
| MultipleMiniObelisks | Red | 2 (P2) | 1 (PatchAll:1) | — | — | — | NAP×2 | — |  |
| NovaNPCTest | Red | 3 (P2/P1) | 1 (PatchAll:1) | — | — | — | NAP×3, NPUB | — | extra |
| NPCMapLocations | Green | — | — | — | — | — | — | — |  |
| ObjectColorStackSizeFix | Red | — | 1 (Patch:1) | — | — | — | DYN, NPUB | — |  |
| PeliQ | Red | — | 2 (Patch:2) | — | — | — | DYN | — |  |
| PenPals | Red | — | 3 (Patch:3) | ILGen ref | — | — | DC, DYN, NPUB | SUI |  |
| PerfectionHandbook | Red | — | — | — | — | 1 | DLR, PROC | SUI | extra |
| RidgesideVillage | Red | — | 42 (Patch:42) | ILGen ref | — | — | DC, DYN | CP, SC |  |
| SaveBackup | Green | — | — | — | — | — | — | — |  |
| showFishInWater | Red | — | 1 (Patch:1) | — | — | — | DYN | — |  |
| SinZsEventTester | Red | — | — | DM | — | — | DC | — |  |
| SocializingSkill | Red | 8 (P2/P6) | — | — | — | — | NAP×8 | Birb, CP, SC | 0H |
| SpaceCore | Red | 90 (P31/P55/T4) | 54 (Patch:51, PatchAll:1, Unpatch:2) | ILGen ref | — | 1 | NAP×86, TR×4, API, DC, DYN, RET, NPUB, PROC | — | 0H |
| StardewAffinity | Green | — | — | — | — | — | — | — |  |
| StardewHack | Red | — | 1 (Patch:1) | TB+AB | — | — | DC, DYN | — | extra |
| StardewPriority | Green | — | — | — | — | — | — | — |  |
| StardewStabilizer | Red | — | — | — | 1 | 1 | WIN32 | — |  |
| StardewUI | Red | — | 2 (Patch:2) | DM | — | — | DC, DYN, NPUB | — |  |
| StardewValleyExpanded | Red | 20 (P3/P17) | 29 (Patch:28, PatchAll:1) | ILGen ref | — | — | NAP×20, DC, DYN | — |  |
| StardustCore | Amber | — | — | — | — | — | — | — |  |
| SunberryVillage | Red | 30 (P19/P9/T2) | 3 (Patch:2, PatchAll:1) | ILGen ref | — | — | TR×2, DC, DYN | CP | 0H |
| SwordAndSorcerySMAPI | Red | 121 (P36/P75/T10) | 3 (Patch:2, PatchAll:1) | ILGen ref | — | — | NAP×121, TR×10, API×5, DC, DYN | SC |  |
| TextureCachePurge | Green | — | — | — | — | — | — | — |  |
| ToDew | Green | — | — | — | — | — | — | — |  |
| TractorMod | Red | — | — | — | — | — | API, NPUB | — |  |
| UIInfoSuite2Alt | Red | — | 18 (Patch:18) | ILGen ref | — | — | API, DC, DYN, FAC | — |  |
| Unlockable Bundles | Red | — | 21 (Patch:21) | — | — | — | DYN | — |  |
| VanillaPlusProfessions | Red | — | 1 (Patch:1) | ILGen ref | — | — | DC, DYN | SC |  |
| VisitMountVapius | Red | 6 (P2/P3/T1) | 1 (PatchAll:1) | ILGen ref | — | — | NAP×4, DC, TR, NPUB | — | extra |
| ZoomLevel | Green | — | — | — | — | — | — | — |  |

Unlisted source notes: 12 `extra` assemblies are the parser-rejected code mods (BiggerBackpack,
CustomBush, ExperienceBars, GenericModConfigMenu, JsonAssets, LivestockBazaar, MiscMapActionsProperties,
NovaNPCTest, PerfectionHandbook, SpaceCore, StardewHack, VisitMountVapius). The 4 `0H` + SpaceCore
were `Unknown/ANALYSIS_FAILED` without the 0Harmony facade.

### 2.4 Harmony usage patterns (who uses what)

- **14 mods** declare Harmony patch methods (392 methods): BETAS (41), BinningSkill (5),
  ConvenientInventory (55), EastScarp (8), FixBohan (2), LuckSkill (1), MultipleMiniObelisks (2),
  NovaNPCTest (3), SocializingSkill (8), SpaceCore (90), SVE (20), SunberryVillage (30), Sword and
  Sorcery (121), VisitMountVapius (6).
- **38 mods** call Harmony programmatically (470 calls: `Patch` 450, `PatchAll` 14, `Unpatch` 4,
  `UnpatchAll` 1, `ReversePatch` 1): 31 mods get a `DYNAMIC_HARMONY_CALL` Error (manual `Patch`,
  plus `ReversePatch` in MiscMapActionsProperties); 7 are `PatchAll`-only (BirbCore, EastScarp,
  FixBohan, LuckSkill, MultipleMiniObelisks, VisitMountVapius, NovaNPCTest). `PatchAll` is Info in
  the 12 mods that have attribute patch classes (collected offline) and Warning only in BirbCore
  and JsonAssets, which have 0 attribute patch methods by static scan: their patching goes through
  a shared framework's `PatchAll` after runtime-created patch classes, so offline it would apply
  nothing.
- **27 mods** use no Harmony at all (0 patch methods, 0 dynamic calls); **21 mods** have no Harmony,
  no Reflection.Emit and no unsupported API (pure SMAPI API mods) — the natural test pool once
  analyzer noise is fixed (see §4.1).
- **14 mods use attribute patches, 38 call Harmony programmatically, 12 do both**; dynamic calls
  dominate call sites (450 vs 392 patch methods, of which ~138 have explicit role attributes and
  254 are convention-named). All 41 flagged transpiler methods are declarative (role attribute or
  conventional name); the analyzer does not report whether any of the 450 manual `Patch` calls
  passes a `transpiler:` argument — the M4 evaluator must handle that too. Only SpaceCore and
  Sword and Sorcery mix manual `Patch` with a large attribute/convention patch set.
- **Transpilers**: 8 mods, 41 transpiler methods, listed in §2.2-B.
- **Finalizers**: 1 (FixBohan).
- **Reflection helpers**: `REFLECTION_CREATE_DELEGATE` 11 mods, `REFLECTION_MAKE_GENERIC` 7 mods
  (warnings: AOT can bind only compiled/static targets — to verify at runtime on the Switch).

---

## 3. Gap analysis vs the plan's remaining features

### 3.1 What each fix / milestone clears

| # | Item | Kind | Issues cleared | Mods touched | Notes |
| --- | --- | --- | --- | --- | --- |
| F1 | SMAPI-compatible manifest parsing: optional patch part (1–4 numeric parts, prerelease/build), `Author` not required; keep 3-part warning as info | Bug fix (≈0.5–1 d) | 62 validate skips (22 invalid + 40 cascade), 28 analyze warnings | 22 manifests (12 code, 10 content packs) + 40 cascade | Verified against `SMAPI.Toolkit/SemanticVersionReader.cs` + `ManifestValidator.cs`; makes SpaceCore and 136/136 loadable |
| F2 | Analyzer probes the 0Harmony 2.2.2.0 facade (and SMAPI/game refs) for assembly resolution | Bug fix (≈0.5 d) | 5 `ANALYSIS_FAILED` | 5 | Verified: patches 159→392, dynamic 311→470, Unknown 4→Red |
| F3 | `NO_PUBLIC_MOD_TYPE` / `MULTIPLE_MOD_TYPES` follow SMAPI's real rule (all concrete `Mod` subclasses in `DefinedTypes`, visibility ignored) | Gate fix (≈0.25 d) | 20 | 20 | CP's internal `ModEntry` proves it; cite `SCore.cs::TryLoadModEntry` |
| F4 | `DYNAMIC_CODE` split: real emit (DM/TB/AB) vs `ILGeneration/Primitives` type reference only; the latter becomes Info/Warning conditional on M3 | Gate fix (≈0.5–1 d) | 22 of 28 `DYNAMIC_CODE` | 22 | Only 6 mods really emit |
| F5 | `api-proxy` resolution across all mod dirs (`--mods-dir` search path) + generic call-site handling for `GetApi<TApi>(dynamic id)` helpers | Feature (≈1–2 d) | 19 `API_PROXY_INTERFACE_UNRESOLVED` | 15 | Explicit-ID sites resolve if CP/SpaceCore/GMCM interfaces are in search path; generic-helper sites need instantiation-site inference or explicit policy |
| **M1 remaining** | Conventional method names (254 errors!), pass-through postfix return (SpaceCore 1), `__args`/`__runOriginal`/`__originalMethod`/`___N`/`[HarmonyArgument]`, per-class `__state`, `__instance` on static→null; facade `FieldRefAccess` (UIInfoSuite2Alt 1) is separate facade work | Plan M1 semantics (2–4 d per §6.5) | 254 NAP + 1 RET (+1 FAC if done) | 11 + SpaceCore + UIInfoSuite2Alt | EH-aware injector already landed (M1 slice); listed as remaining in `transpiler-harmony.md` |
| **M2 rem + M3** | Transpiler host bake wiring (`stage_bake.sh`/`--transpilers`, report-derived plan), `IlVerifier` on EH results, real-game-IL smoke; stub `0Harmony` `CodeInstruction`/`CodeMatcher`/`Transpilers`/`Code`/`ExceptionBlock` surface + `0Harmony` 2.3.x→2.2.2.0 Cecil retarget + scan-policy update | Plan M2/M3 (4–7 d + 3–5 d) | 41 TR | 8 | Required to link any transpiler mod and any `ILGen ref` mod |
| **M4** | Static site evaluator for `Harmony.Patch` / `PatchProcessor` / `PatchClassProcessor` / `ReversePatch`, owner/target/`HarmonyMethod` resolution, reachability/categories, `[HarmonyTargetMethod(s)]`/`[HarmonyPrepare]`/`[HarmonyArgument]`, manual transpiler routing to the host | Plan M4 (4–7 d) | 32 DYN errors (31 mods); `PatchAll` sites re-classified by reachability (14 calls; BirbCore, JsonAssets already Warning) | 31 | Largest single unlock after analyzer fixes; also needed for SpaceCore (51 Patch), FTM (8), CC (12), MEEP (10), ItemExtensions (51), EMC (53), RSV (42), SVE (28), SnS (2) |
| **CP track** (new) | ContentPatcher enablement: bake CP + 1 tiny CP pack → AOT → link → hardware; AOT-audit `MakeGenericMethod`/`CreateDelegate`; measure memory/time with N packs; content-pack catalog/validation (56 CP `content.json`) | New track (3–7 d + unknown) | CP's `API` + `NPUB` (F3/F5) are the only gate errors | CP + 56 CP packs | Not covered by M1–M5. Highest value/effort in the pack |

Rough effort numbers for M1/M2/M3/M4 are from `transpiler-harmony.md` §6.5 (15–25 engineer-days
total for M0–M5); F1–F5 and the CP track are this analysis's estimates.

### 3.2 Unlock projection (analyzer-gate model)

Model: a mod reaches Green/Amber when every Error code it has is in the "cleared" set (warnings →
Amber, none → Green). This ignores manifest-dependency availability, runtime behaviour, and whether
a transpiler/dynamic site actually resolves — treat it as an upper bound on "no longer gated Red".

| Stage | Cleared | Green | Amber | Red | Total unblocked (G+A) |
| --- | --- | ---: | ---: | ---: | ---: |
| S0 today (67 analyzed) | — | 11 | 2 | 54 | 13 |
| S1 + analyzer fixes (F1–F5) | NPUB, API, ANALYSIS_FAILED, NOMOD | 13 | 8 | 46 | 21 |
| S2 + M1 semantics | + NAP, RET, FAC, ARG, TARGET_UNKNOWN | 14 | 11 | 42 | 25 |
| S3 + M2/M3 transpilers | + TR | 14 | 11 | 42 | 25 |
| S4 + M4 dynamic | + DYN | 19 | 17 | 36 | 36 |
| S5 + M3 linked & ILGen-only DYNAMIC_CODE benign | + `DYNAMIC_CODE` for type-ref-only mods | **26** | **31** | **10** | **57** |

Alternative orderings: S1+M4 only = 18G/14A/35R (43); S1+M1+M4 = S4 (36); S1+M23 = S1 (25).

Newly unblocked per stage:
- **S1 (analyzer fixes only)**: Green adds ExpandedPreconditionsUtility, LocationPreload; Amber
  keeps HappyBirthday and StardustCore and adds ContentPatcher, ExperienceBars, FastAnimations,
  GenericModConfigMenu, LookupAnything, TractorMod. (ContentPatcher Amber here is on the analyzer's
  own warnings only — see §3.3 for the real CP blockers.)
- **S2 (+M1)**: Green adds NovaNPCTest; Amber adds EastScarp, MultipleMiniObelisks, SocializingSkill.
- **S3 (+M2/M3)**: nothing newly complete (every transpiler mod still has DYN/DC/NAP/NPUB).
- **S4 (+M4)**: Green adds LivestockBazaar, MailFrameworkMod, MEEP, ObjectColorStackSizeFix, PeliQ;
  Amber adds BetterJunimos, CustomCompanions, CustomTokens, FarmTypeManager, Unlockable Bundles,
  showFishInWater.
- **S5 (+M3/ILGen split)**: Amber adds BiggerBackpack (still NOMOD/real StardewHack emit in
  reality — ignore), BinningSkill, BirbCore (PatchAll runtime-generated attrs), ContentPatcher,
  CrossModCompatibilityTokens, CustomBush, EMP, ItemExtensions, JsonAssets, MiscMapActionsProperties,
  RidgesideVillage, SVE, SunberryVillage, SwordAndSorcerySMAPI, UIInfoSuite2Alt (needs facade
  `FieldRefAccess`), VanillaPlusProfessions. Green adds CompactSearchableShopMenu, ConvenientInventory,
  ExtraMachineConfig, FixBohan, VisitMountVapius, PenPals (needs StardewUI at runtime).
- **Residual Red after S5 (10)**: BETAS, BetterCrafting, LuckSkill, SinZsEventTester, StardewHack,
  StardewUI (real emit), ConsoleCommands (Process.Start), PerfectionHandbook (DLR + Process.Start),
  StardewStabilizer (Win32), SpaceCore (Process.Start only — everything else cleared by S5).

Caveats on "Amber/Green" in S1–S5: several mods' manifests require frameworks that are not yet
working — e.g. SocializingSkill/BinningSkill/LuckSkill require SpaceCore (+BirbCore/CP),
HappyBirthday requires CP, LivestockBazaar/PenPals require StardewUI, FarmTypeManager requires CP,
SVE CP pack requires SVE code, RSV CP requires SpaceCore. The analyzer model does not see that.

### 3.3 Framework-by-framework: what it takes

| Framework / mod | Gate errors (after F1–F5) | Real blockers beyond gates | Effort / verdict |
| --- | --- | --- | --- |
| **Content Patcher 2.9.0** | none (only `API` + `NPUB` false positive → Amber) | 0 Harmony, 0 dynamic, no emit, no P/Invoke. Needs: CP runs under baked SMAPI/normal mod pipeline; `MakeGenericMethod` ×4 + `CreateDelegate` ×1 (`ModConvention.ConventionWrapper.TryWrapMethod`) AOT-safe (reflection over mod methods for tokens); 56 packs' JSONC `content.json` + Include files; massive asset load (11k PNG, 940 TMX, 2,350 changes); `UsesPyTK`/`UsesSpaceCore` are string-only warnings | **Highest value: 18 CP-only packs immediately, 56 with other frameworks.** 3–7 d spike + unknown runtime risk. Do first |
| **SpaceCore 1.28.4** | NAP×86, TR×4, DYN (51 Patch), RET×1, PROC×1 | 90 attribute patches (55 postfix/31 prefix/4 transpiler), 51 manual patches, console `Process.Start`, heavy reflection/net-field code; requires M1 + M2 + M3 + M4 + Process.Start audit + real-mod validation of 90 patches | 5–10 d + high risk. **#1 dependency (26 req)** — unlocks RSV, SnS, MtVapius, Cornucopia, Animated packs, East Scarp content, Json Assets |
| **Farm Type Manager 1.26.1** | DYN×1 (8 Patch), API (CP API) | 8 manual patches; needs CP for its API (`ModEntry.EnableContentPatcher`); 7 FTM content packs + `[FTM]` files | M4 + F5 + CP → 1–3 d; Amber |
| **Custom Companions 5.1.0** | DYN×1 (12 Patch) | 12 manual patches; optional CP/JsonAssets | M4 → 1–2 d; unlocks 6 CC packs |
| **MEEP 2.5.1** | DYN×1 (10 Patch) | 10 manual patches; optional SpaceCore | M4 → 1–2 d |
| **Item Extensions 1.16.0** | DYN×1 (51 Patch), DC (ILGen ref) | 51 manual patches; M3 for linking | M4 + M3 → 2–3 d |
| **EMP 1.7.2** | DYN×1 (9 Patch), DC | 9 manual patches | M4 + M3 → 1–2 d |
| **ExtraMachineConfig 1.18.0** | DYN×1 (53 Patch), DC, NPUB | 53 manual patches; no deps | M4 + M3 → 2–3 d |
| **Ridgeside Village 2.5.17** | DYN×1 (42 Patch), DC | 42 manual patches; requires CP + SpaceCore in manifest; 74.5 MiB content | M4 + SpaceCore + CP; big |
| **Stardew Valley Expanded 1.15.11** | NAP×20, DYN (28 Patch), DC | 20 convention patches + 28 manual; 126 MiB content | M1 + M4 + M3; big |
| **Sword & Sorcery 2.3.10** | NAP×121, TR×10, DYN (2 Patch), API×5, DC | required SpaceCore; 83 MiB | M1 + M4 + M2/M3 + SpaceCore; very large |
| **Sunberry Village 1.1.2** | TR×2, DYN (2 Patch), DC | requires CP | M2/M3 + M4 + CP |
| **East Scarp 3.0.9** | NAP×2, NPUB | 8 patch methods listed, 2 convention-named (NAP); 1 `PatchAll` reported as Info because 6 attribute patches are scanned offline — verify the dynamic-vs-attribute mix on the real mod | M1 + verify; its CP packs need CP (+SpaceCore) |
| **SocializingSkill 2.1.1** | NAP×8 | all 8 patches are convention-named; manifest requires BirbCore+CP+SpaceCore | M1 + SpaceCore/BirbCore/CP |
| **BinningSkill 2.1.0** | NAP×5, TR×1, DC | requires BirbCore+CP+SpaceCore | M1+M2/M3+SpaceCore |
| **FixBohan** | NAP×2, TR×1, DC | transpiler + finalizer + 2 convention patches | M1+M2/M3+M3 facade |
| **VisitMountVapius 1.3.4** | NAP×4, TR×1, NPUB, DC | manifest lacks Author (F1) | M1+M2/M3+M3 facade |
| **NovaNPCTest 1.4.4** | NAP×3, NPUB | 3 convention patches | M1 → Green (S2) |
| **MultipleMiniObelisks 3.0.0** | NAP×2 | 2 convention patches | M1 → Amber |
| **BetterCrafting 2.18.0** | DYN (13 Patch), DC (DM+AB), API | real Reflection.Emit (DynamicMethod/AssemblyBuilder) | not feasible without offline emit emulation |
| **LuckSkill 1.5.0** | DC (DM) | DynamicMethod + requires CP + SpaceCore | hard (real emit); low value vs SpaceCore |
| **SinZsEventTester 0.1.13** | DC (DM) | DynamicMethod | hard |
| **BETAS 3.3.3** | TR×17, DYN (5 Patch), DC (DM), NAP×1, NPUB | 17 transpilers + DynamicMethod | hard |
| **StardewHack 7.4** | DC (TB+AB), DYN (1) | TypeBuilder+AssemblyBuilder runtime IL rewriting; BiggerBackpack depends on it | not feasible |
| **BiggerBackpack 7.3** | DC, NOMOD | depends on StardewHack; no Mod subclass | not feasible |
| **StardewUI 0.6.4** | DYN (2), DC (DM), NPUB | DynamicMethod + `SKIASHARP_REFERENCE` (direct SkiaSharp usage unsupported; native libSkiaSharp stubbed) | not feasible near-term; blocks PenPals, LivestockBazaar, PerfectionHandbook |
| **UIInfoSuite2Alt 2.9.3** | DYN (18), DC, API, FAC (`FieldRefAccess`) | 18 manual patches + facade `FieldRefAccess` | M4 + implement/rewrite FieldRefAccess; medium |
| **LookupAnything / FastAnimations / ExperienceBars / GMCM / TractorMod** | API, NPUB | pure SMAPI/reflection mods (0 Harmony) | F3+F5 → Amber; prime medium-pack candidates |
| **ConsoleCommands** | PROC | SMAPI built-in copy; `Process.Start` in spawn command | drop from pack (SMAPI ships its own) |
| **PerfectionHandbook** | DLR, PROC | `dynamic` binder + `Process.Start`; requires StardewUI | not feasible |
| **StardewStabilizer** | WIN32 | `psapi!EmptyWorkingSet` | not feasible on Switch (drop) |
| **BirbCore 1.1.0** | DC (ILGen ref), NPUB | `PatchAll` with no attribute patch methods (runtime-generated attributes — likely runtime reflection/emit based patching); supports BinningSkill/SocializingSkill | verify after M1; medium risk |
| **JsonAssets 1.11.11** | API, DC, DYN (8 Patch + PatchAll), NPUB | requires SpaceCore; legacy JSON asset framework | SpaceCore-dependent |
| **PenPals / LivestockBazaar** | DYN, DC/NPUB | require StardewUI | blocked by StardewUI |
| **VanillaPlusProfessions 1.1.1** | DYN (1), DC | requires SpaceCore | SpaceCore-dependent |
| **CustomBush / CustomCompanions / CustomTokens / MailFrameworkMod / MEEP / PeliQ / ObjectColorStackSizeFix / Unlockable Bundles / showFishInWater / BetterJunimos** | DYN (1–12 each) | small manual-patch mods | M4 → Green/Amber; medium-pack candidates |

### 3.4 What is realistically achievable vs not

- **Achievable now (days, low risk):** parser compatibility (F1), 0Harmony resolution (F2),
  `NO_PUBLIC_MOD_TYPE` rule (F3), `DYNAMIC_CODE` split (F4), proxy search path (F5). These change
  no runtime behaviour and together move the analyzer picture from 11G/2A/38R/4U(55) to
  13G/8A/46R(67) with a faithful inventory.
- **Achievable with planned M1–M5 (≈15–25 engineer-days per the design doc):** conventional
  Harmony names + binder semantics (M1), transpiler host wiring (M2 remainder), facade transpiler
  surface + 0Harmony retarget (M3), manual `Harmony.Patch` site evaluator (M4), analyzer/validation
  (M5). This turns most non-emitting code mods into candidates (S5: 57 of 67 non-Red), including
  SpaceCore's gate inventory, FTM, CustomCompanions, MEEP, EMP, ItemExtensions, ExtraMachineConfig
  and the big overhauls' gate lists.
- **Achievable but new work (highest priority): the Content Patcher track.** Nothing in M1–M5
  makes CP work; CP is a pure SMAPI-API mod with zero Harmony. Its gate errors are analyzer noise,
  so the real work is empirical: bake CP + a tiny CP pack, AOT, link, boot on NeXium/Switch, verify
  reflection (`MakeGenericMethod`/`CreateDelegate`) and asset-editing paths, then measure load/RAM.
  This unlocks up to 18 CP-only packs immediately and is a prerequisite for 56.
- **Not achievable on a no-JIT runtime without a new offline transpiler/emulator:**
  - Runtime `Reflection.Emit` (DynamicMethod/TypeBuilder/AssemblyBuilder): BETAS, BetterCrafting,
    LuckSkill, SinZsEventTester, StardewHack, StardewUI (**6 mods**). Their generated IL has no
    static equivalent; the only route would be an offline reimplementation of each mod's intent
    (out of scope). StardewHack (and therefore BiggerBackpack) falls here.
  - C# `dynamic` / DLR binder (PerfectionHandbook), Win32 `psapi` P/Invoke (StardewStabilizer),
    `Process.Start` (ConsoleCommands, PerfectionHandbook, SpaceCore's console path).
  - StardewUI's SkiaSharp-based rendering (`SKIASHARP_REFERENCE`; native SkiaSharp is stubbed and
    direct SkiaSharp use is unsupported per `analyzer-gates.md`) → PenPals, LivestockBazaar,
    PerfectionHandbook stay blocked even if their Harmony issues were fixed.
- **Not in the original plan but implied by this pack:** content-framework runtime validation
  (CP, then FTM/CC), a real-mod hardware test ladder (the M5 "no real Harmony mod on disk" blocker
  is resolved — this pack provides 14 attribute-patch mods, 8 transpiler mods, 31 manual-patch mods).

---

## 4. Practical recommendation

### 4.1 Test subsets for hardware

**Subset A — "runnable today" (9 mods, no code changes).**
`AutoAnimalDoors`, `East Scarp REMASTERED\ESBarberShop`, `EventLookup`, `HealthBars by Bohan`,
`NPCMapLocations`, `TextureCachePurge`, `ToDew`, `ZoomLevel`, `StardustCore`.
Do **not** include: `SaveBackup` and `ConsoleCommands` (duplicates of SMAPI built-ins), `Stardew
Affinity`/`Stardew High Priority` (Windows-only `Process.ProcessorAffinity`/`PriorityClass`,
analyzer-Green but expected to be unsupported/no-op on Switch), `HappyBirthday` (requires CP) or
`Fix Bohan`/`StardewStabilizer` (author's Windows utilities). No content packs in this subset.
Suggested next Switch run: replace the NPCMapLocations-only baseline with this 9-mod subset on the
same save/route as HW run 2 (expect the same ~10 s clean load after the P0 log fixes, 60 fps
16.3 ms base; watch the new mods' logs for exceptions, optional GMCM not present is normal).

**Subset B — "medium pack" (~28 mods) after the P0 fixes (F1–F5) and M1/M4.**
Start from Subset A (9 mods; it already excludes the built-in duplicates and Windows-only
utilities), then add only mods whose manifest-required deps are also in the set:

- after F1–F5 (S1 Amber, no Harmony): `ExpandedPreconditionsUtility`, `LocationPreload`,
  `LookupAnything`, `FastAnimations`, `ExperienceBars`, `GenericModConfigMenu`, `TractorMod`
  (+7; note GMCM is optional for many, and `ExperienceBars`/`LookupAnything` mention SpaceCore
  only in optional integrations).
- after M1: `MultipleMiniObelisks`, `NovaNPCTest` (+2).
- after M4 (manual-patch mods with no required framework): `BetterJunimos`, `CustomCompanions`,
  `CustomTokens`, `MailFrameworkMod`, `MappingExtensionsAndExtraProperties`, `PeliQ`,
  `ObjectColorStackSizeFix`, `showFishInWater`, `Unlockable Bundles`, `CompactSearchableShopMenu`
  (+10).

Total = **28 code mods** (9 + 7 + 2 + 10), 0 content packs, 0 transpilers, 0 real emit.
Keep `ContentPatcher`,
`SpaceCore`, `StardewUI`, `FarmTypeManager`, `SocializingSkill`/`BinningSkill`/`LuckSkill`
(require SpaceCore/CP/BirbCore), `HappyBirthday` (requires CP), `PenPals`/`LivestockBazaar`
(require StardewUI) and the heavy overhauls (SVE, RSV, SnS, Sunberry, East Scarp, Visit Mount
Vapius) for later subsets.

**Subset C — content packs.** Only after the CP track: start with **1–2 of the 18 CP-only packs**
(lightest: `Remapping`, `[CP] Sophia Dialogue Expansion`, `[CP] Part of a Saloon Breakfast`,
`[CP] HxW Tilesheets`, `DaisyNiko's Tilesheets`), one at a time, and measure load time
and heap growth. Add SpaceCore-dependent CP packs only after SpaceCore.

Subsets and the reasons they were chosen are also the natural inputs for an updated
`mod-test-matrix` "real mod" row: the pack supplies real attribute Harmony (M1/M3 fixtures),
manual `Patch` (M4), transpilers (M2/M3), and method-convention patch classes.

### 4.2 Performance / memory risks with 100+ mods

- **Linker/AOT size: no longer the gate.** `call26-mitigation.md` §5: co-located method tables
  removed the 128 MiB CALL26 window limit (only a single module > ~116 MiB `.text` fails).
  `harmony-llvm-modscale.md` §4.2: 100 mods at 0.5 MB avg `.text` ≈ 121 MB ELF ("tight" under the
  old model) / 0.8 MB "won't link" — both link now; 100 × 1.5 MB ≈ 210 MB is fine for CALL26.
  This pack: 68 entry DLLs = 14.25 MiB → ~22–24 MiB AOT `.text` at the NPCMapLocations ratio
  (251 KB `.text` / 150 KB DLL = 1.67×; conservative 1.55× = 22.1 MiB). A full 67-mod build is
  therefore around `60.4 + 23 ≈ 83 MB` AOT `.text` → ELF ~94 MB, well inside the fixed stack.
  Remember optional AOT extras each cost like a module: bundled libs (the pack's `SpaceCore.Content.*`
  helpers, `SpaceCore.Content.Parser/Engine` ×2 are tiny at 28 KB), `Newtonsoft.Json`/`0Harmony`
  copies dedupe by file name (`harmony-llvm-modscale.md` §6.3 caveat: dedup by file name keeps the
  first of two same-named DLLs).
- **Build time:** LLVM AOT is the long pole (measured 647 s for the 82-module NPCMapLocations set,
  dedup pass 230 s; `.NET 10` full-game build ~27 min on 20 cores). 67 code mods (many with real
  patch targets) will add module count and new methods to AOT; budget hours per full build, and
  use `--aot-mode fast`/incremental splits for iteration. SaveSerialization scales linearly
  (`harmony-llvm-modscale.md` §5; +1.3 MB @ 50 save-data mods, +2.6 MB @ 100) — this pack has few
  save-data subclasses compared with synthetic sets.
- **NRO/RomFS size:** content is 612.8 MiB on disk (PNG 234, OGG 200, TMX 68, JSON 61, tbin 12).
  If packaged into the NSP RomFS, the NSP grows by roughly the content size (minus what's not
  shipped); SD `Mods` avoids NSP growth but keeps the same I/O. NRO itself ≈ `.text` + `.rodata`
  + `.data` + RomFS; NeXium 0.1.0's 256 MiB loader cap is an emulator constant (hardware/NSP has
  no such cap), so an all-mods NSP cannot be tested in NeXium — test on hardware.
- **Load time:** HW run 2 baseline (vanilla + NPCMapLocations): clean load ~10.5–11 s after P0 log
  fixes, reload ~10 s (was 22.7 s because of 13,237 unbuffered SD `save-timing` marks ≈ 2.7 ms
  each); `xml.deserialize` 3.9–5.0 s, `addlocations` 1.8–2.2 s, `characters` 2.9–3.3 s. With
  content packs, load time grows with CP token/condition evaluation (2,350 changes, 520 dynamic
  includes, 56 packs) and thousands of new/edited maps and sprites; SVE/RSV/ES/SnS alone add
  hundreds of maps, NPCs and music tracks. Measure per pack.
- **Memory (the real ceiling):** HW run 2 shows the managed heap grew **+85 MB in one window after
  load1** with a single mod, the configured mono heap is **1,592 MB**, and `GC.GetTotalMemory`
  heap walks cost 41–75 ms at ~100 MB arenas (the 1 Hz stall). 11,022 PNGs (234 MiB compressed;
  decoded `Texture2D` is larger) plus 199.9 MiB OGG (streamed or cached) plus 68 MiB TMX/12 MiB
  tbin map data and CP's token cache are the memory risk; expect heavy GC and possible OOM with
  the whole content set. A 100+ mod set is only feasible with a lean content selection and
  monitoring of the `fps-profile`/heap trend; keep the P0 GC knobs from `hw2-fps-load-analysis.md`
  §6 (nursery-size 16–32 MB, `minor=simple-par`) as A/B options.
- **Startup/mod-load overhead:** 100+ mods → SMAPI manifest read, assembly load, migrated
  catalog, each mod's `Entry` and `AssetRequested` handlers; bake/catalog/proxies are linear and
  fast (`harmony-llvm-modscale.md` §6: plan 0.28 s, catalog+proxies 2.13 s for 100 synthetic mods),
  so host-side tooling is not a concern.

### 4.3 Prioritized roadmap

Order = value/effort for this pack specifically (P0 = days, no runtime risk; P3 = weeks, high risk).

| Priority | Item | Effort | Risk | Unlocks (this pack) |
| --- | --- | --- | --- | --- |
| **P0** | F1 manifest parser: SMAPI-compatible semver (optional patch, prerelease/build) + `Author` not required | 0.5–1 d | Low | 22 manifests accepted; 40 cascade skips gone; `mods validate` 62→0 errors; SpaceCore loadable; analyze covers 67 DLLs |
| **P0** | F2 analyzer resolves `0Harmony` 2.2.2.0 facade (and SMAPI/game refs) for analysis | 0.5 d | Low | 5 assemblies analyzed faithfully; patch count 159→392, dynamic 311→470; removes the 4 Unknown |
| **P0** | F3 `NO_PUBLIC_MOD_TYPE` / `MULTIPLE_MOD_TYPES` use SMAPI's real rule (ignore visibility; count concrete `Mod` subclasses) | 0.25 d | Low | 20 errors cleared; 13 mods move to Green/Amber in S1 |
| **P0** | F4 split `DYNAMIC_CODE`: real emit (DM/TB/AB) vs `ILGeneration/Primitives` type refs (info/warn conditional on M3) | 0.5–1 d | Low | 22 of 28 DC flags stop being hard blockers; only 6 real-emit mods remain |
| **P0** | F5 `api-proxy` resolves across all mod dirs (`--mods-dir` at bake) + generic `GetApi<TApi>` call-site handling | 1–2 d | Low–Med | 19 API errors / 15 mods (at least the 8 explicit-ID sites); required for CP |
| **P1** | **ContentPatcher enablement spike**: bake CP + 1 CP-only pack → AOT → link → NeXium/Switch; audit `MakeGenericMethod`/`CreateDelegate`; measure load/RAM | 3–7 d + unknown | Med–High (unknown AOT reflection failures; memory) | CP + up to 18 CP-only packs; prerequisite for 56 CP packs and for FTM/HappyBirthday |
| **P1** | M1 semantics remaining: conventional patch names (254 errors), pass-through postfix return, `__args`/`__runOriginal`/`__originalMethod`/`___N`/`[HarmonyArgument]`, per-class `__state`, `__instance` static→null | 2–4 d | Low–Med | 254 NAP errors / 11 mods; +NovaNPCTest, MultipleMiniObelisks, SocializingSkill, EastScarp in model; real-patcher fidelity |
| **P1** | M4 manual `Harmony.Patch`/`PatchProcessor` site evaluator + attribute completeness (`TargetMethod(s)`, `Prepare`, categories, reachability) | 4–7 d | Med–High (static analysis coverage) | 32 DYN errors / 31 mods; +11 mods Green/Amber in S4; needed by almost every framework |
| **P2** | M2 remainder (bake wiring `--transpilers`, report plan, game-IL smoke) + M3 facade transpiler surface (`CodeInstruction`/`CodeMatcher`/`Transpilers`/`Code`/`ExceptionBlock`) + `0Harmony` 2.3.x→2.2.2.0 retarget | 4–7 d + 3–5 d | Med–High (facade API parity; linking) | 41 TR errors / 8 mods; lets `ILGen ref` mods link; required for SpaceCore/SnS/ConvenientInventory/BETAS/Sunberry/VisitMountVapius/FixBohan/BinningSkill |
| **P2** | Hardware test of Subset B (~28 code mods) on the new net10 build after P0/P1 | 1–2 d + slot | Low–Med | first real-mod validation of M1/M4 patcher paths; data for M5 gates |
| **P2** | M5 analyzer gates/messages/doc updates (outcome-aware transpiler/dynamic gates; real-mod validation) | 1–3 d | Low | keeps reports honest as M1–M4 land |
| **P3** | SpaceCore track: Process.Start audit + verify 90 attribute patches / 51 manual / 4 transpilers on AOT | 5–10 d + unknown | High | SpaceCore + 26 required dependents (RSV, SnS, MtVapius, Cornucopia, Animated series, East Scarp contents, Json Assets) |
| **P3** | Framework spikes after M4: FTM (CP API), Custom Companions, MEEP, EMP, Item Extensions, ExtraMachineConfig | 1–3 d each | Med | 7 FTM + 6 CC + EMP/MEEP/IE-dependent CP packs |
| **P3** | Content packs in waves: CP-only → CP+CC → CP+MEEP/BETAS/EMP/IE → CP+SpaceCore → SVE/RSV/SnS full overhauls | per wave | Med–High (RAM/load) | 56 CP packs total |
| **Not planned** | Runtime Reflection.Emit/DLR/Win32/Process.Start; StardewHack, StardewUI/SkiaSharp, BiggerBackpack, PerfectionHandbook, StardewStabilizer; drop ConsoleCommands/SaveBackup duplicates | — | — | 6 real-emit mods + 3 platform mods + StardewUI-dependent trio are out of scope |

Suggested immediate sequence: land P0 (F1–F5) as one small "real-pack fidelity" change with unit
tests (parser accepts 2-part versions/omitted Author; resolver finds 0Harmony; gates match SMAPI
rules; DC split), then run the CP spike and M1/M4 in parallel (disjoint files per
`transpiler-harmony.md` §6.5), using Subset B as the hardware validation set.

---

## 5. Evidence — commands and recomputed counts

All commands run from the worktree on 2026-12-23 with the Release CLI built from `6fe4852`
(`C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\src\StardewMAPI.Nx.Cli\bin\Release\net11.0\stardewmapi-nx.dll`).

```powershell
$cli  = "...\stardewmapi-nx.dll"
$pack = "C:\Users\DreadLord\Downloads\StardewValley 2.0 by Bohan патч 1.1\Mods"
$s    = "C:\Users\DreadLord\AppData\Local\Temp\opencode\bigpack-scratch"

# 1) baseline analyze (4.10 s wall, exit 0)
dotnet $cli analyze --mods $pack --json "$s\analysis.json" --no-color

# 2) inspect / validate
dotnet $cli mods inspect  --path $pack --json | Out-File "$s\inspect.json" -Encoding utf8
dotnet $cli mods validate --mods $pack --json "$s\validate.json" --no-color   # exit 1

# 3) 12 code mods skipped by the manifest parser (analyze --assembly)
dotnet $cli analyze --assembly "$pack\BiggerBackpack\BiggerBackpack.dll" ... `
  --json "$s\analysis_extra.json" --no-color
#   -> 12 assemblies: 11 Red + SpaceCore Unknown (ANALYSIS_FAILED: 0Harmony 2.2.2.0)

# 4) 5 assemblies with 0Harmony 2.2.2.0 facade beside a scratch copy (DLL copied, pack untouched)
copy "$pack\SpaceCore\SpaceCore.dll" "$s\res\SpaceCore\"; copy "...\SMAPI\build\0Harmony.dll" "$s\res\SpaceCore\"
dotnet $cli analyze --assembly "$s\res\SpaceCore\SpaceCore.dll" --json "$s\res_SpaceCore.json" --no-color
#   -> SpaceCore Red (90 patches, 54 dynamic, 4 transpilers, ILGen ref, Process.Start)
#   same for BETAS, ConvenientInventory, SocializingSkill, SunberryVillage

# 5) helper (read-only): inventory + dependency counts + merged table
python tools\bigpack-analysis\pack_stats.py --pack $pack `
  --analysis "$s\analysis.json" --analysis "$s\analysis_extra.json" `
  --analysis "$s\res_SpaceCore.json" ... --table
```

Recomputed outputs (most relevant):

```text
analyze --mods:  55 assembly(ies) analyzed; informational issues excluded  [4.10 s]
  NEW == OLD (build-final/pack-analysis.json): Summary/Reports/Warnings/Errors SHA-256 equal
  Summary: Total 55, Green 11, Amber 2, Red 38, Unknown 4,
           HarmonyPatches 159, DynamicHarmonyCalls 311, ReflectionEmit 18, PInvokeImports 1,
           UnsupportedApis 2, Errors 238, Warnings 61, Info 75; analyze Warnings 28, Errors 0

mods validate: 1 root, 136 mods discovered; loaded 49 code + 25 content packs = 74;
  skipped 62, warnings 189, errors 62, exit 1
  skipped breakdown: 22 "Invalid mod" (11 MinimumApiVersion, 5 Version, 5 ContentPackFor.MinimumVersion,
  1 Author) + 40 cascade (32 name spacechase0.SpaceCore, directly or via a chain)

pack: 16046 files, 642578863 bytes (612.8 MiB); 137 manifest.json; 68 code-mod + 69 content-pack;
  72 DLL (14.3 MiB); 63 content.json (56 CP + 7 FTM); 177 i18n ru/default/en/uk.json
  nested manifest not discovered by one-level scan: [CP] Sophia Dialogue Expansion\DynamicShader
  content packs: ContentPatcher 56, FarmTypeManager 7, CustomCompanions 6
  CP-only packs 18; CP packs also requiring SpaceCore 18
  dependency edges: 194 inside pack, 167 outside (optional only); 0 missing required

merged 67 code assemblies: Green 11, Amber 2, Red 54, Unknown 0
  Harmony patch methods 392 {Prefix 124, Postfix 226, Transpiler 41, Finalizer 1}; 254 convention-only in 11 mods
  dynamic Harmony calls 470 {Patch 450, PatchAll 14, Unpatch 4, UnpatchAll 1, ReversePatch 1}; 38 mods
  Reflection.Emit 28 (DM 5, TB 1, AB 2; 6 real-emit mods, 22 ILGeneration-only)
  errors: NAP 254, TR 41, DYN 32, DC 28, NPUB 20, API 19, PROC 3, NOMOD 1, DLR 1, RET 1, WIN32 1, FAC 1
  warnings: USES_CP 21, USES_SC 18, MISSING_ASM 15, CREATE_DELEGATE 11, MAKE_GENERIC 7,
            TARGET_UNKNOWN 6, DYN 5, USES_PYTK 5, SKIASHARP 1, TMX_TRIM 1
  info: PNG_MANAGED_DECODER 54, MANIFEST_UNSUPPORTED_DEPENDENCY 29

schema check (real SMAPI, external/Switch-Smapi submodule):
  SMAPI.Toolkit/Framework/ModScanning/ModScanner.cs  GetModFolders recurses only while IsModSearchFolder
  SMAPI/Framework/SCore.cs:2431 TryLoadModEntry  DefinedTypes.Where(IsAssignableFrom(typeof(Mod)) && !IsAbstract)
  SMAPI.Toolkit/.../SemanticVersionReader.cs     optional ".patch"; ManifestValidator requires Name/Version/UniqueID only
  SMAPI/src/SMAPI.Mods.{ConsoleCommands,SaveBackup}/manifest.json  UniqueIds SMAPI.ConsoleCommands / SMAPI.SaveBackup
```

Notes on reproducibility:
- The helper script (`tools/bigpack-analysis/pack_stats.py`) does the inventory/dependency/merged
  table work; the `res_*.json` resolved runs require a scratch copy of the 5 DLLs with the built
  `0Harmony.dll` (2.2.2.0) next to them (or a future analyzer resolver fix, P0/F2).
- Scratch artifacts under `%TEMP%\opencode\bigpack-scratch\` are not committed and can be deleted.
- The three parser-rejected content-pack types (`[CP] Aquatic Sea Fish` uses `"UniqueId"` and
  `Version "1.1"`; `[FTM] …` use 2-part `ContentPackFor.MinimumVersion`) are all SMAPI-valid and
  will load once F1 is fixed.
