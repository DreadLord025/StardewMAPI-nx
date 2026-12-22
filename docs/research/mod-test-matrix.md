# Synthetic mod test matrix (M1-M5) - host validation of the mod pipeline

**Date:** 2026-12-22
**Status:** host-side matrix implemented and passing (**141/141 checks**, full solution **1433 tests / 0 failed**);
no Switch hardware / NeXium / full AOT / NSP build was run (see §8 checklist for the on-device pass).
**Branch:** `work/modtest-matrix` (base `main` @ `0ddc670`); commits `a81cdf3` (fixtures + probe + fixes),
`11729c1` (runner + `bake.json` env fix) and the docs commit.
**Related:** [`real-mod-test-subject.md`](real-mod-test-subject.md) (NPCMapLocations 3.5.2),
[`harmony-stub-facade.md`](harmony-stub-facade.md), [`plan-contract-fixes.md`](plan-contract-fixes.md),
[`baked-mod-catalog.md`](baked-mod-catalog.md), [`mod-bake-stage.md`](mod-bake-stage.md),
[`transpiler-harmony.md`](transpiler-harmony.md).

---

## 0. TL;DR

| Item | Result |
|---|---|
| Matrix runner | `tools/mod-test-matrix/run-matrix.sh` (bash/Git Bash; compiles C# mod fixtures on the fly into a temp workspace, never commits mod binaries) |
| Probe | `tools/mod-test-matrix/probes/MatrixProbe` (net11.0 console): real `HarmonyPlanRegistry` lookups, baked catalog load/proxy registration, AOT-safe `0Harmony` facade binding, execution of the Patcher-patched synthetic target, SaveSerialization round-trip |
| Fixtures | `tools/mod-test-matrix/fixtures/` M1 trivial, M2 content mod + framework + content pack, M3 Harmony mod + synthetic target (compiled against `Lib.Harmony.Ref` 2.3.3 and a facade-2.2.2 variant), M4 custom `GameLocation` + custom data, M5 bad manifest / missing dependency / unsafe APIs / bundled framework DLLs / nested helper DLL / duplicate assembly names |
| Matrix result (main 6-mod set + M5 edge cases) | **141 passed, 0 failed** (`C:\Users\DreadLord\AppData\Local\Temp\modtest-run\results.tsv`, logs under `...\logs\`) |
| Bugs found and fixed | 5 (duplicate bake assembly names, bundled framework DLLs claimed as mod owners, bundled framework DLLs scanned by `stage_bake`/`stage_patch` + real 0Harmony shadowing the facade + empty `bake.json` under a foreign `python3`, missing save-json framework skip names) - see §5 |
| Tests added | `tests/StardewMAPI.Nx.Baking.Tests/DuplicateAssemblyNameTests.cs` (2 tests), `tests/StardewMAPI.Nx.Patcher.Tests/PlanContractTests.cs` `ModOwnerResolver_IgnoresBundledFrameworkAssemblies` (1 test); script-level behaviour covered by the matrix checks |
| Full solution | `dotnet build StardewMAPI-nx.sln -c Release`: **0 warnings / 0 errors**; `dotnet test StardewMAPI-nx.sln -c Release --no-build`: **1433 passed / 0 failed** across 15 test projects |

---

## 1. Matrix overview

| ID | Scenario | What it covers | Result |
|---|---|---|---|
| **M1** | Trivial SMAPI mod (`Matrix.M1.Trivial`, entry DLL `MatrixM1Trivial.dll`) | `Mod` entry, `Entry(IModHelper)`, `GameLaunched` / `SaveLoaded` / `DayStarted` hooks, `ModConfig` + `ReadConfig`, i18n lookup, optional GMCM via `GetApi<IGenericModConfigMenuApi>("spacechase0.GenericModConfigMenu")` (6-member interface copy) | PASS - analyzer Green + `API_PROXY_REQUEST`; bake generates 2 proxies (mod interface 6 members + SMAPI's own GMCM interface 5 members) and compiles; catalog probe creates the generated proxy for the M1 interface |
| **M2** | Content-only (`Matrix.M2.Content`, `Matrix.M2.Framework`, content pack `Matrix.M2.ContentPack` with `content.json` + `assets/pack.png`) | `AssetRequested` (`Edit` `Data/Objects`, `LoadFrom` + `Edit` custom asset `M2/CustomAsset`), `ContentPacks.GetOwned()`, manifest `ContentPackFor` + content pack classification/cataloguing | PASS - both code mods Green; content pack Amber `CONTENT_PACK_REQUIRES_FRAMEWORK`; bake catalogs 6 mods (5 assembly + 1 content pack, `ModType: null`, `contentPackFor: Matrix.M2.Framework`) without AOT-compiling the pack; pack without framework fails bake (`MOD_RESOLUTION`) |
| **M3** | Harmony attribute mod (`Matrix.M3.Harmony`, entry DLL `MatrixHarmony.dll`, compiled against `Lib.Harmony.Ref` 2.3.3) patching synthetic `MatrixTarget.dll` | 12 attribute patches on 6 targets: prefix (void + `bool` skip), postfix, finalizer (`Exception`-returning + ref `__result`), `__state` (`out`/value), `__result` (ref), target `ref`/`out` params (`RefTarget(int, out int)`), `__instance`, private `___bonus` field, positional `__0`, nested target `MatrixGame.Outer+Inner::Sum(int)`, `PatchAll()` dynamic call; manifest `UniqueID` != assembly name | PASS - plan/apply 12/12 applied; apply-derived plan has `owner=Matrix.M3.Harmony`, resolved signatures, `Outer+Inner`; real `HarmonyPlanRegistry` resolves all 12 `AlreadyApplied` by UniqueID (`NotPlanned` for assembly name); patched target executes with expected semantics (16/16 values); facade replay: 12 bridge calls with redirect / 12 calls for 2.2.2-facade-compiled variant, 0 calls without redirect for 2.3.3 (known limitation §7) |
| **M4** | Custom save type (`Matrix.M4.SaveCustom`: `MatrixCustomLocation : StardewValley.GameLocation`, `MatrixLocationData`) | `stardewmapi-nx-save-json generate --mods-dir`, generated `SaveSerialization.dll` compile, host round-trip (SJ01 container, uncompressed + zlib) | PASS - generator scans 5 mod assemblies, emits 284 types (vs 282 game-only), generated DLL compiles (0 warnings), round-trip restores `MatrixCustomLocation` + `Marker`/`Counter`/`Data` (Seed/Label/Tags/Counters) for both `compress=false` (2,828 B) and `compress=true` (1,315 B) |
| **M5** | Broken / edge cases | bad manifest, missing dependency, P/Invoke + `Reflection.Emit`, bundled framework DLLs (`0Harmony.dll` real 2.2.2, `StardewModdingAPI.dll`, `Newtonsoft.Json.dll`, `SkiaSharp.dll`), nested `libs/MatrixNestedHelper.dll` with a custom `GameLocation`, duplicate assembly name `SharedMod.dll` in two mods, content pack without framework | PASS with documented gaps §7 (analyzer Green for missing manifest dependency; bake does not enforce analyzer gates; duplicate assembly names rejected in bake, save-json keeps first identity with warning) |

Pipeline coverage per row: analyzer CLI → Patcher CLI (`plan` / `apply` / apply-derived plan) → Baking CLI
(catalog + proxies + compile) → catalog probe → `scripts/stage_bake.sh` (discovery, plan/apply, patched-game,
bake, AOT inputs, smapi-internal, `bake.json`) → `scripts/stage_patch.sh --json-saves --save-timing` (GamePatcher
12 passes applied on a private copy of the desktop game managed set, SaveSerialization generation, Patcher apply,
mod-patched target overlay) → patched-target probe, save round-trip probe.

Out of scope / covered elsewhere: 40-100 mod scaling (separate branch); real NPCMapLocations 3.5.2 bake
(`real-mod-test-subject.md`); transpilers (`--transpilers` opt-in patcher flag, separate branch); full AOT / link / NSP.

---

## 2. How to run

Requirements: desktop Stardew Valley 1.6.15 install (`STARDEWMAPI_NX_GAME_DIR`, default Steam path), .NET 11 SDK,
`python3`, bash (Git Bash on Windows), initialized `external/Switch-Smapi` submodule. The runner builds the
no-JIT SMAPI (`SMAPI_NO_JIT=true -t:Rebuild`) and the 0Harmony facade automatically if their outputs are missing.

```bash
tools/mod-test-matrix/run-matrix.sh --workdir /c/Users/DreadLord/AppData/Local/Temp/modtest-run
# or: STARDEWMAPI_NX_GAME_DIR="/path/to/Stardew Valley" tools/mod-test-matrix/run-matrix.sh
```

What the runner does (all under `--workdir`, nothing committed, installed game never modified):

1. builds the solution CLIs if missing, no-JIT SMAPI + 0Harmony facade if missing, `MatrixProbe`, and 14 fixture
   projects (`net6.0`; SMAPI refs from the no-JIT build; game refs `Stardew Valley.dll` /
   `StardewValley.GameData.dll` / `MonoGame.Framework.dll`; M3 uses `Lib.Harmony.Ref 2.3.3`, M3Facade references
   the facade `0Harmony.dll`, M3Target is a plain class library);
2. stages a 6-mod "good" set (`M1_Trivial`, `M2_Content`, `M2_Framework`, `M2_ContentPack`, `M3_Harmony`,
   `M4_SaveCustom`) and 7 edge folders (`bad_manifest`, `missing_dep`, `unsafe`, `bundled`, `nested`, `dup`,
   `contentpack_alone`);
3. copies the installed game `*.dll` (243 files) into `<workdir>/stage/build/prepare/game/managed`, adds
   `MatrixTarget.dll`, copies the mods + a minimal `prepare.json`;
4. runs analyzer, Patcher plan/apply, probes, save-json, Baking, `stage_bake.sh`, `stage_patch.sh --json-saves
   --save-timing`, edge-case bakes/stage runs; writes `results.tsv` + `logs/*.log` and exits 1 if any check fails.

`tools/mod-test-matrix/probes/MatrixProbe/Program.cs` commands (also usable standalone):
`refs <dll...>`, `patched-target <dll> --search-dir D`, `plan <plan.json> <owner> <forbiddenOwner>`,
`catalog <BakedMods.dll> <smapiDir> --search-dir ... --expect-*`, `facade <0Harmony.dll> <mod.dll> --search-dir ...
[--redirect] [--plan plan.json] [--expect-calls N]`, `save-roundtrip <SaveSerialization.dll> <gameDir> --mod <dll>`.

---

## 3. Recorded results (workdir `C:\Users\DreadLord\AppData\Local\Temp\modtest-run`, 2026-12-22)

### 3.1 Summary counts

```
Mod test matrix summary: 141 passed, 0 failed (of 141 checks)
sections: build 1 | analyzer main 9 | M3 25 | M4 9 | baking 15 | stage_bake 17 | stage_patch 16 | M5 edge 49
```

### 3.2 Analyzer scan (`logs/analyze-main.log`)

```
Compatibility | Assembly          | Mods | Entry | Harmony attr/dyn | Issues E/W/I
Green         | MatrixM1Trivial   | 1    | yes   | 0/0              | 0/0/1   (API_PROXY_REQUEST GMCM)
Amber         | M2_ContentPack    | 0    | no    | 0/0              | 0/1/0   (CONTENT_PACK_REQUIRES_FRAMEWORK)
Green         | MatrixM2Content   | 1    | yes   | 0/0              | 0/0/0
Green         | MatrixM2Framework | 1    | yes   | 0/0              | 0/0/0
Amber         | MatrixHarmony     | 1    | yes   | 12/1             | 0/2/1   (HARMONY_REFERENCE_VERSION 0Harmony 2.3.3.0,
                                                                         MISSING_ASSEMBLY_DEPENDENCY MatrixTarget (synthetic),
                                                                         Info DYNAMIC_HARMONY_CALL Harmony.PatchAll)
Green         | MatrixSaveCustom  | 1    | yes   | 0/0              | 0/0/0
```

### 3.3 Patcher plan/apply (M3)

* `plan` (scan-only): 12 attribute patches, all `skipped`, 1 dynamic call (`PatchAll`,
  `MatrixHarmony.ModEntry.Entry`), `Mod owners: MatrixHarmony -> Matrix.M3.Harmony`; nested scan target uses
  `MatrixGame.Outer+Inner::Sum()`.
* `apply --mods-dir`: `Applied: 12, Skipped: 0, Unsupported: 0, Dynamic calls: 1`, one target assembly written
  (`MatrixTarget.dll`); apply-derived plan: 12 entries `applied`, `owner`/`modId` = `Matrix.M3.Harmony`, resolved
  targets e.g. `MatrixGame.FarmProbe::RefTarget(System.Int32,System.Int32&)`,
  `MatrixGame.Outer+Inner::Sum(System.Int32)`, finalizer `MatrixGame.FarmProbe::Throwing(System.Int32)`.
* `MatrixProbe plan` against the real `HarmonyPlanRegistry.cs`: all 12 entries return `AlreadyApplied` for owner
  `Matrix.M3.Harmony` and `NotPlanned` for `MatrixHarmony`; `Entries=12 applied=12 bad=0`.
* `MatrixProbe patched-target`: all 16 expected values OK, e.g. `Score(3)=42`, `Skipped(4)=111` (orig not called),
  `RefTarget(5)=66` with `out doubled=30`, `Throwing(7)=1107` (exception suppressed by finalizer),
  `Throwing(-3)=2`, `Branch(-2)=0`, `Branch(1)=8`, `Outer+Inner.Sum(4)=28`.

### 3.4 0Harmony facade binding (M3)

| Mod build | Probe | Bridge calls | Notes |
|---|---|---|---|
| `Lib.Harmony.Ref 2.3.3` (`0Harmony@2.3.3.0`) | no redirect | **0** | Strict .NET binding: `[HarmonyPatch]` attribute discovery throws internally and is swallowed -> `PatchAll` silently registers nothing (exit 0, `calls=0 ownerCalls=0 diagnostic=0`). Known limitation §7.1 |
| `Lib.Harmony.Ref 2.3.3` | host `Resolving` redirect -> facade | **12** | `calls=12 ownerCalls=12 nestedCalls=1 slashTargets=0 diagnostics=12`; every call returns `AlreadyApplied` against the embedded plan |
| compiled against facade `0Harmony 2.2.2.0` | no redirect | **12** | same 12 calls, nested target `MatrixGame.Outer+Inner::Sum(System.Int32)` matches the plan string |

### 3.5 Baking CLI (`logs/bake-main.log`, `logs/probe-catalog-main.log`)

```
Mods: 6 (5 assembly mods, 1 content pack)
  Matrix.M1.Trivial -> Matrix.Trivial.ModEntry (MatrixM1Trivial)
  Matrix.M2.Content -> Matrix.Content.ModEntry (MatrixM2Content)
  Matrix.M2.Framework -> Matrix.Framework.ModEntry (MatrixM2Framework)
  Matrix.M2.ContentPack -> (content pack for Matrix.M2.Framework)
  Matrix.M3.Harmony -> MatrixHarmony.ModEntry (MatrixHarmony)
  Matrix.M4.SaveCustom -> Matrix.SaveCustom.ModEntry (MatrixSaveCustom)
Patch plan: 12 entries -> patch-plan.json
API proxies: 2 interfaces, 2 requests -> GeneratedApiProxies.g.cs
Compile: succeeded -> .../BakedMods.dll
```

Catalog host probe: `catalog: mods=6 contentPacks=1 bad=0 proxies=2`;
`catalog-proxy: interface=Matrix.Trivial.IGenericModConfigMenuApi target=spacechase0.GenericModConfigMenu created=True`;
`catalog-plan: entries=12 applied=12 slashTargets=0 summary="Pre-applied 12 Harmony patches from 1 mod."`.
`baked-catalog.json`: host directories `/switch/StardewMAPI-nx/Mods/<folder>`; content pack has
`isContentPack: true`, `contentPackFor: Matrix.M2.Framework`, no `entryType`/`entryDll`.

### 3.6 SaveSerialization (`M4`, main 6-mod set)

`stardewmapi-nx-save-json generate --game <game>/Stardew Valley.dll --ref-dir <game> --mods-dir <mods> --out logs/savegen --tfm net9.0`:
`Scanned 5 mod assembly(ies)`, `284 types, 7813 members` (282 game types + `MatrixCustomLocation` + `MatrixLocationData`),
0 warnings/0 errors, `SaveSerialization.dll` 1,561,600 B. Round-trip probe:

```
save-roundtrip: compress=False bytes=2828 magic=True flag=True location=Matrix.SaveCustom.MatrixCustomLocation marker=True counter=True data=True ok=True
save-roundtrip: compress=True bytes=1315 magic=True flag=True location=Matrix.SaveCustom.MatrixCustomLocation marker=True counter=True data=True ok=True
```

### 3.7 `scripts/stage_bake.sh` (main set, `MatrixTarget.dll` in the game copy)

```
[stage_bake] mods: 6 (5 assembly, 1 content packs), mod DLLs: 5
[stage_bake] patch plan: source=generated derivedFromApply=1 entries=12 applied=12 skipped=0 unsupported=0 supportedNonDynamic=12 dynamic=1
[stage_bake] patch application: mode=applied ran=1 patchedGameDiffers=1 aotGameDir=.../bake/patched-game
[stage_bake] baking: mode=compile catalog=.../bake/catalog assembly=catalog/bin/Release/net8.0/BakedMods.dll
[stage_bake] bootstrap: entry=StardewMAPI.Nx.Baked.BakedModBootstrap::Main default_assembly=/BakedMods.dll
[stage_bake] smapi-internal: .../bake/smapi-internal (status=staged)
[stage_bake] aot inputs: 19 file(s) in .../bake/aot-inputs (mode=full, 3320680 B)
```

`bake.json`: `status=complete`, `modCount=6` (5 assembly, 1 content pack), `patcherPlan.source=generated`,
`derivedFromApply=true`, `appliedCount=12`, `patchApplication.mode=applied`, `baking.mode=compile`,
`bootstrap.defaultAssembly=/BakedMods.dll`, `aotInputs.count=19`, `aotInputs.harmony.included=true`.
AOT inputs include `BakedMods.dll`, no-JIT SMAPI + deps, `StardewMAPI.Nx.ModContent.dll`, the **74752 B AOT-safe
`0Harmony.dll` facade**, and the 5 mod entry DLLs; `MatrixTarget.dll` is not an AOT input (it is part of the game
copy and patched into `patched-game`). The stage's patched target executes identically in the probe and the stage's
catalog loads with `mods=6 proxies=2 plan applied=12`.

### 3.8 `scripts/stage_patch.sh --json-saves --save-timing` (main set)

```
Generating SaveSerialization.dll ...   Scanned 5 mod assembly(ies)   Built .../SaveSerialization.dll (1561600 bytes)
Passes overall: 12 applied, 1 skipped, 0 unsupported   ([Applied] json-saves, [Applied] save-timing, ...)
Running managed mod patcher CLI on the game-patched managed set...   Applied: 12, Skipped: 0, Unsupported: 0, Dynamic calls: 1
Patched managed set: .../patch/game/managed (245 DLLs, 1 game-patched, 1 mod-patched target(s))
```

`patch.json`: `mode=patcher-cli`, `modDllCount=5`, `gamePatchedAssemblyCount=1`, `patchedTargetOutputs=1`,
`jsonSaves.mode=enabled`, `jsonSaves.saveSerialization.mode=generated`, `saveTiming.mode=enabled`,
`managedDllCount=245`. `patch-application-report.json` lists `.../patcher-output/MatrixTarget.dll` as written target.
`stage_patch`'s installed `SaveSerialization.dll` passes the same round-trip probe and its patched
`MatrixTarget.dll` passes the patched-target probe.

### 3.9 M5 edge outcomes

| Edge case | Analyzer | Bake CLI | Save-json / Stage |
|---|---|---|---|
| Bad manifest (truncated JSON) | Red, `MANIFEST_INVALID` | exit 1, `MOD_RESOLUTION` (invalid mod skipped) | - |
| Missing required dependency (`Matrix.NotInstalled` >= 2.0.0) | **Green** (gap §7.2) | exit 1, `MOD_RESOLUTION: ... Missing required dependency 'Matrix.NotInstalled' (minimum version 2.0.0).` | - |
| Unsafe APIs (`kernel32.dll!GetTickCount` P/Invoke + `DynamicMethod` emit) | Red, `DYNAMIC_CODE`, `UNSUPPORTED_WIN32` | **exit 0** (gap §7.2: bake does not consult analyzer gates) | - |
| Bundled framework DLLs (`0Harmony.dll` real 2.2.2, `StardewModdingAPI.dll`, `Newtonsoft.Json.dll`, `SkiaSharp.dll` next to entry DLL) | Green (1 mod) | exit 0, 1 mod, csproj references only `MatrixM5Bundled` | save-json: `Scanned 1 mod assembly(ies)`, `Skipped DLL candidates: framework/game file name=4`; Patcher plan with explicit bundled DLLs: owners map only `MatrixM5Bundled -> Matrix.M5.Bundled` (no `0Harmony -> Matrix...`); `stage_bake` (no-compile): `mods=1 ... dlls=1`, 4 skip log lines, **no** `0Harmony.dll` AOT input, plan `entries=0, dynamicCalls=0` (no false `Unpatch` calls); `stage_patch --dry-run`: 4 skip lines, `Mod assemblies to patch: 1` |
| Nested `libs/MatrixNestedHelper.dll` with `NestedCustomLocation : GameLocation` | Green (host mod) | - | save-json: `Scanned 2 mod assembly(ies)`, generated source includes `NestedCustomLocation` and csproj references `MatrixNestedHelper`; `stage_bake`: helper collected as `mod-dependency` AOT input |
| Duplicate assembly name (`DupA/SharedMod.dll`, `DupB/SharedMod.dll`, different content, both `ModEntry`) | both scanned | exit 1 `DUPLICATE_ASSEMBLY_NAME` naming `Matrix.M5.DupB` + `Matrix.M5.DupA` (fixed §5.1) | save-json exit 0: `Scanned 2 mod assembly(ies)`, `Skipped 1 duplicate mod assembly load(s) ... SharedMod`, `Assemblies: 19 loaded, 1 duplicate identity skipped` (first wins, warning) |
| Content pack without framework | Amber `CONTENT_PACK_REQUIRES_FRAMEWORK` | exit 1, `MOD_RESOLUTION: ... Missing required dependency 'Matrix.M2.Framework'` | - |

---

## 4. Tool and fixture layout

```
tools/mod-test-matrix/
  run-matrix.sh                      # driver (141 checks, results.tsv + logs in --workdir)
  README.md                          # short usage pointer
  fixtures/
    M1_Trivial/                      # ModEntry.cs (events, ModConfig, GMCM request), manifest.json, i18n/default.json
    M2_Content/                      # AssetRequested Edit(Data/Objects) + LoadFrom/Edit(M2/CustomAsset)
    M2_Framework/                    # ContentPacks.GetOwned() + AssetRequested (content pack framework)
    M2_ContentPack/                  # manifest.json ContentPackFor Matrix.M2.Framework, content.json, assets/pack.png
    M3_Target/Targets.cs             # synthetic game-like class (private field, ref/out, throwing path, nested Outer.Inner)
    M3_Harmony/                      # Patches.cs (12 attributes), ModEntry.cs (PatchAll), manifest.json
    M4_SaveCustom/                   # MatrixCustomLocation : GameLocation, MatrixLocationData, ModEntry.cs
    M5_Unsafe/, M5_MissingDep/, M5_BadManifest/, M5_Bundled/, M5_Nested/, M5_NestedHelper/, M5_DupA/, M5_DupB/
  probes/MatrixProbe/
    MatrixProbe.csproj               # net11.0; links real SMAPI HarmonyPlanRegistry.cs from the submodule
    Program.cs                       # refs / patched-target / plan / catalog / facade / save-roundtrip
```

Fixtures contain only sources and manifests; compiled DLLs, the copied game managed set, generated
`SaveSerialization.dll`, `BakedMods.dll`, patched targets and all logs live under the temp `--workdir`.

---

## 5. Bugs found and fixed

### 5.1 Duplicate entry assembly names silently bound both mods to the first DLL (Baking)

*Symptom:* two mods with different `UniqueID`s and different `EntryDll`s that happen to have the same assembly
simple name (`SharedMod.dll`) baked with exit 0: `BakedMods.csproj` contained a single
`<Reference Include="SharedMod">` (deduplicated by include name) while `BakedModCatalog.g.cs` emitted
`typeof(global::SharedMod.ModEntry)` for both entries. At runtime/AOT the second mod was instantiated from the
first mod's assembly (wrong `ModEntry` / wrong manifest association).
*Fix:* `src/StardewMAPI.Nx.Baking/BakedModCatalogGenerator.cs` tracks the claimed entry assembly names in
`ResolveMods` and emits `DUPLICATE_ASSEMBLY_NAME` (error naming both mods and DLL paths) instead of producing a
catalog. *Test:* `tests/StardewMAPI.Nx.Baking.Tests/DuplicateAssemblyNameTests.cs` (duplicate fails; single-mod
control still bakes). *Before/after in matrix:* E43/E44; before the fix the 2-mod `dup` case baked successfully
(and the stage would have silently mis-bound DupB).

### 5.2 Bundled framework DLLs were claimed as mod dependencies (Patcher owner resolution)

*Symptom:* with `0Harmony.dll` (real 2.2.2), `StardewModdingAPI.dll`, `Newtonsoft.Json.dll` and `SkiaSharp.dll`
bundled in a mod folder, `Patcher plan --mods-dir` printed
`Mod owners: 0Harmony -> Matrix.M5.Bundled, StardewModdingAPI -> Matrix.M5.Bundled, ...`, and the bundled real
`0Harmony.dll` produced 4 false dynamic Harmony calls (`Harmony.Unpatch` closures) attributed to the mod's UniqueID.
*Fix:* `src/StardewMAPI.Nx.Patcher/Planning/ModOwnerResolver.cs` - a `FrameworkAssemblyNames` set skips known
framework files (by file stem or assembly name) when collecting dependency claims (entry DLLs are unaffected).
*Test:* `PlanContractTests.ModOwnerResolver_IgnoresBundledFrameworkAssemblies` (bundled framework names are not in
`OwnersByAssembly`, entry still maps to the UniqueID). *Matrix:* E23-E25.

### 5.3 `stage_bake.sh` / `stage_patch.sh` passed bundled framework DLLs to the Patcher and AOT inputs; real `0Harmony.dll` could shadow the facade

*Symptom:* the mod discovery in `stage_bake.sh` and `stage_patch.sh` collected every `*.dll` under a mod folder
(including mod-bundled copies of SMAPI/0Harmony/Newtonsoft/SkiaSharp) as mod DLLs: they were passed to
`Patcher plan/apply --mod`, counted as mod DLLs, could trigger `mods_need_harmony` (adding the facade + AOT input
for a non-Harmony mod), and real `0Harmony.dll` emitted false `Unpatch` dynamic calls. In addition
`resolve_harmony_dll` took the first existing candidate, so a SMAPI `bin/Release/0Harmony.dll` holding the real
bundled Harmony shadowed the AOT-safe facade (`src/0Harmony/bin/Release/0Harmony.dll`) with only a warning.
*Fix (scripts/stage_bake.sh):* `FRAMEWORK_DLL_NAMES` filter in the discovery Python; skipped files are recorded in
`mods.json.skippedFrameworkDlls` and logged (`Bundled framework DLL skipped (not a mod assembly): ...`) and are not
passed to the Patcher, not added to AOT inputs and not scanned by the harmony-reference probe.
`resolve_harmony_dll` now prefers the first candidate that exposes `HarmonyRuntimeBridge` (fallback to a non-facade
candidate only when no facade exists). *Fix (scripts/stage_patch.sh):* the mod DLL collection skips the same
framework file names (logs `Skipping bundled framework DLL: ...`). *Matrix:* E26-E34 (bundled mod: `mods=1`,
`dlls=1`, no `0Harmony.dll` AOT input, plan `dynamicCalls=0`, stage_patch dry-run `Mod assemblies to patch: 1`).
A manual dry-run with a real `0Harmony.dll` placed in the SMAPI bin directory confirmed the facade is still chosen.

### 5.4 `stage_bake.sh` wrote an all-default `bake.json` when `python3` did not inherit exported variables

*Symptom (found by matrix checks SB12/SB13 on this host):* the stage exited 0 and logged everything correctly, but
`bake.json` contained `"schema": ""`, `"status": ""`, `"modCount": 0`, `bootstrap.enabled=false`, `aotInputs.count=0`
- every field default. Cause: the manifest writer reads ~80 exported `BAKE_*` variables with `os.environ`, but on
Windows Git Bash a `python3` from another MSYS2 tree (here DevKitPro's `python3` 3.15, first in PATH) starts with
only 7 environment variables (`HOME`, `MSYSTEM`, `PATH`, `SYSTEMDRIVE`, `SYSTEMROOT`, `TERM`, `WINDIR`); bash's
`env`/`printenv` and a Windows Python see the exports, that Python does not.
*Fix:* `scripts/stage_bake.sh` dumps the environment with bash's own `env -0` to
`<output>/.stage_bake-env.dump` (removed after the write) and the manifest writer loads that NUL-separated dump into
`ENV_DUMP` (falling back to `os.environ`). *Matrix:* SB12 verifies `bootstrap.defaultAssembly=/BakedMods.dll`,
`patcherPlan.derivedFromApply=true`, `patchApplication.mode=applied`, 6 mods; SB13 verifies the 19 AOT inputs
including `0Harmony.dll` and all 5 mod entries and excluding `MatrixTarget.dll`.

### 5.5 SaveSerialization CLI framework skip list was incomplete (minor)

*Symptom:* mod-bundled `MonoMod.Common.dll`, `HtmlAgilityPack.dll`, `Pintail.dll`, `VdfConverter.dll` were not in
the CLI's `skipNames`, so they could be scanned/referenced as mod assemblies (unlike SMAPI's equal-sized skip logic
in `stage_bake.sh`).
*Fix:* `src/StardewMAPI.Nx.SaveSerialization/Cli/Program.cs` adds those names to `skipNames`. *Matrix:* E19-E22
(`Skipped DLL candidates: framework/game file name=4` for the bundled mod; generated csproj references only the mod
entry). Note: main already contains the duplicate-same-file-name handling (distinct paths are both scanned;
generator dedupes by assembly identity with a warning), which the `dup` edge case now verifies.

---

## 6. Tests and full solution status

New permanent tests:

* `tests/StardewMAPI.Nx.Baking.Tests/DuplicateAssemblyNameTests.cs`:
  `Generate_TwoModsWithSameEntryAssemblyName_FailsWithDuplicateAssemblyNameDiagnostic`,
  `Generate_SingleModWithEntryAssembly_StillBakes` - 2 passed.
* `tests/StardewMAPI.Nx.Patcher.Tests/PlanContractTests.cs`:
  `ModOwnerResolver_IgnoresBundledFrameworkAssemblies` - 1 passed.
* Script fixes are verified by the matrix (`SB12`, `SB13`, `E26`-`E34`) and `bash -n scripts/stage_bake.sh
  scripts/stage_patch.sh tools/mod-test-matrix/run-matrix.sh`.

Commands and outputs (worktree, 2026-12-22):

```
dotnet build StardewMAPI-nx.sln -c Release    -> 0 warnings / 0 errors
dotnet test StardewMAPI-nx.sln -c Release --no-build
  Core 98, Packaging 29, SwitchAssets 61, Xnb 77, ContentReaders 64, NativeStubs 70, Analyzer 47,
  ModContent 312, SaveSerialization 5, Gui.Core 189, Patcher 35, GamePatcher 186, Proxies 53,
  Baking 80, Cli 127  ->  1433 passed, 0 failed (15 projects)
```

(Note: the worktree was initially checked out with CRLF due to the host's `core.autocrlf=true`; two pre-existing
line-ending-sensitive tests in ContentReaders/Proxies failed until tracked sources were normalized to LF. This is a
checkout artifact, not a code change.)

---

## 7. Remaining gaps and limitations

1. **Harmony 2.3.3 reference vs facade 2.2.2.0 (known limitation, unchanged).** Mods compiled against
   `Lib.Harmony.Ref 2.3.3` reference `0Harmony, Version=2.3.3.0`. On strict .NET binding the facade's
   `type.IsDefined(typeof(HarmonyPatch))` throws `FileNotFoundException`, which `HarmonyPatchDiscovery` swallows:
   `PatchAll()` returns normally with **0 bridge calls** and no diagnostic (matrix M3.21). With a host
   `AssemblyLoadContext.Resolving` redirect (or when the mod is compiled against the 2.2.2.0 facade) all 12 calls
   match the plan (M3.22-M3.25). mono-nx/AOT static linking behaviour is unverified; the analyzer warns
   `HARMONY_REFERENCE_VERSION`. A build-time reference rewrite or facade version bump is still open
   (`harmony-stub-facade.md` §6).
2. **Analyzer does not resolve manifest dependencies against the scanned mod set.** `scan` of a single folder with
   a mod requiring `Matrix.NotInstalled` reports **Green** (M5 E6); the bake fails with `MOD_RESOLUTION`. The
   dependencies gate only checks bundled assembly references and a denylist of unsupported frameworks. A folder-scan
   cross-check using `Core.DependencyResolver` (or a warning listing missing required `UniqueID`s) would close the
   gap.
3. **Bake does not enforce analyzer gates.** A mod with P/Invoke + `DynamicMethod` (analyzer Red) still bakes with
   exit 0 (E13); `stage_bake.sh` does not call the analyzer. Users must run `stardewmapi-nx-analyzer scan` first
   (the analyzer report's bake decision is advisory).
4. **Content packs are catalogued, not executed or staged.** `M2_ContentPack` enters `BakedMods` with
   `ModType: null` and `contentPackFor`; the bake stage does not copy pack data files (`content.json`, `assets/`)
   to the SD layout and SMAPI runtime content-pack handling (framework mod calling `ContentPacks.GetOwned()` and
   applying edits) is not exercised on device here. The content pack fixture targets a minimal framework mod; real
   frameworks (Content Patcher, SpaceCore, ...) remain unsupported.
5. **Synthetic target instead of a real game method.** M3 patches `MatrixTarget.dll` (`MatrixGame.FarmProbe`,
   `MatrixGame.Outer+Inner`) rather than a method in `Stardew Valley.dll`, so the analyzer legitimately warns
   `MISSING_ASSEMBLY_DEPENDENCY` for `MatrixTarget` (it is part of the patched game copy, not next to the mod).
   Real-game-method patching is covered by existing Patcher/Baking tests and NPCMapLocations; a real Harmony mod
   (with 2.2.2 reference or redirected 2.3.x) is still the next real-world subject.
6. **No runtime execution of M1/M2 under SMAPI on host or device.** The matrix validates compile/bake/catalog
   load/proxy creation and plan binding; it does not boot `EmbeddedEntry.Run` with the game to run `GameLaunched` /
   `SaveLoaded` / `DayStarted`, `ReadConfig`/`WriteConfig`, `AssetRequested` edits, or to observe GMCM being absent
   (`GetApi` -> null -> mod continues). That is the hardware/NeXium row (§8).
7. **Duplicate assembly names in save serialization.** Bake rejects them (5.1), but `--mods-dir` keeps first
   assembly identity and continues with a warning (`Assemblies: 19 loaded, 1 duplicate identity skipped`); a custom
   location in the skipped second mod would not be serialized. The generated csproj can reference only one
   assembly per simple name.
8. **Framework DLL skip lists are duplicated** across `scripts/stage_bake.sh`, `scripts/stage_patch.sh`, the
   Patcher `ModOwnerResolver`, the save-json CLI and `stage_patch`'s regex; they must be kept in sync (a bundled
   framework not in the list is still treated as a mod dependency).
9. **`stage_patch.sh` mod Patcher apply does not pass `--mods-dir`** (report only, no plan export), so its
   `patcher.log` lacks the `Mod owners:` mapping that `stage_bake.sh` logs; no plan is embedded from this stage.
10. **Scaling (40-100 mods)** is not part of this matrix (covered by the separate harmony/LLVM mod-scale branch).
11. **Host-only evidence.** All results are from Windows .NET 11 host tools, desktop .NET runtime probes and the
    installed 1.6.15 desktop game DLLs; no Switch, NeXium or mono-nx execution. The full AOT/link/NSP pipeline was
    not run.

---

## 8. Checklist for the final hardware build / on-device pass

Build-time (host, before packaging):

- [ ] Re-run `tools/mod-test-matrix/run-matrix.sh` on the release commit (expect `141 passed, 0 failed`) and
      `dotnet test StardewMAPI-nx.sln -c Release` (expect 0 failed).
- [ ] Run the analyzer on the actual mod set; confirm every mod is Green (or Amber with accepted reason) and
      remember bake does not enforce these gates.
- [ ] `stage_bake.sh` with the real mod set: check `bake.json` (`status=complete`, `patcherPlan.derivedFromApply`,
      `bootstrap.defaultAssembly=/BakedMods.dll`, `aotInputs.harmony.included` only if a mod references
      `0Harmony`/`HarmonyLib`), the embedded plan entries are `applied` with manifest `UniqueID` owners, and
      `aot-inputs/0Harmony.dll` is the 74752 B facade (not the real 241,152 B Harmony).
- [ ] Verify `0Harmony` links under the per-module LLVM fallback (digit-named assembly) and that no mod ships its
      own `0Harmony.dll`/`StardewModdingAPI.dll` (stage discovery now skips those copies).
- [ ] For any Harmony mod compiled against Lib.Harmony 2.3.x: decide the redirect strategy before AOT (prefer
      compiling/retargeting against the 2.2.2.0 facade, or verify mono-nx binds `0Harmony 2.3.3.0` to the facade at
      runtime); log `PatchAll` bridge diagnostics and confirm no `NotPlanned`/silent 0-patch startup.
- [ ] Copy mod data files (`manifest.json`, `assets/`, `i18n/`, `content.json`, config) to
      `sdmc:/switch/StardewMAPI-nx/Mods/<folder>` matching `bake.json.mods[].hostDirectory`, and
      `smapi-internal/` to `sdmc:/switch/StardewMAPI-nx/smapi-internal` (M1 `i18n/default.json` must be present
      for `Helper.Translation.Get("greeting")`).
- [ ] If `--json-saves` is used: check `patch.json.jsonSaves.saveSerialization.mode=generated` and generated
      `SaveSerialization.dll` includes custom mod types (e.g. `MatrixCustomLocation`) when a mod defines save-graph
      subclasses; otherwise pass a prebuilt DLL.

On device (NeXium first, then real Switch):

- [ ] **M1:** SMAPI log shows `Matrix.M1.Trivial` loaded from `/switch/StardewMAPI-nx/Mods/M1_Trivial`, entry log
      line (`M1 entry: enabled=... count=3`), `GameLaunched` runs with GMCM absent (`GetApi` returns null, no
      exception, "GMCM not installed; continuing"), `SaveLoaded` logs the i18n greeting, `DayStarted` logs the
      greeting `GreetingCount` times; `config.json` read/write works.
- [ ] **M2:** content mod edit on `Data/Objects` (wood price +1) and custom asset `M2/CustomAsset` load/edit are
      visible; content pack is discovered by the framework (`ContentPacks.GetOwned()`), `content.json` EditData /
      Load entries take effect, `assets/pack.png` is loaded through the managed PNG decoder (no SkiaSharp native
      call); content pack without its framework is refused/loaded consistently with SMAPI.
- [ ] **M3:** all 12 patches take effect at runtime (e.g. `Score`, `Skipped`, `RefTarget`, `Throwing`, `Branch`,
      nested `Outer+Inner.Sum` values from §3.3); log shows 12 `already applied offline` bridge diagnostics and
      no `NotPlanned`/`Unsupported`/runtime detour errors; verify a prefix skip, ref/out arg and finalizer
      suppression in game-visible behaviour.
- [ ] **M4 / saves:** save + reload round-trip with a custom `GameLocation` subclass and custom data in a location:
      no `SaveJsonFormatException`, location type/fields restored after reload, `SaveGameInfo` still XML; legacy
      XML and zlib-XML saves still load; `save-timing`/`json-saves` passes behave on device (same as existing
      hardware save checklist).
- [ ] **M5:** a broken manifest / missing dependency / unsupported mod is skipped or reported cleanly (no crash,
      log names the reason); a mod with bundled framework DLLs loads and does not pull a second SMAPI/Harmony.
- [ ] Clean SD test artifacts from `/switch/StardewMAPI-nx/` after the run; record logs/hashes in the hardware
      evidence doc.

---

## 9. Files added / changed

| Path | Change |
|---|---|
| `tools/mod-test-matrix/run-matrix.sh` | new: 141-check host matrix driver |
| `tools/mod-test-matrix/README.md` | new: short pointer/usage |
| `tools/mod-test-matrix/fixtures/**` | new: M1-M5 fixture sources/manifests (no binaries) |
| `tools/mod-test-matrix/probes/MatrixProbe/*` | new: runtime probe project |
| `src/StardewMAPI.Nx.Baking/BakedModCatalogGenerator.cs` | `DUPLICATE_ASSEMBLY_NAME` guard |
| `src/StardewMAPI.Nx.Patcher/Planning/ModOwnerResolver.cs` | ignore bundled framework assembly names in dependency claims |
| `src/StardewMAPI.Nx.SaveSerialization/Cli/Program.cs` | skip list additions (`MonoMod.Common`, `HtmlAgilityPack`, `Pintail`, `VdfConverter`) |
| `scripts/stage_bake.sh` | discovery skips bundled framework DLLs (`skippedFrameworkDlls` in `mods.json`); facade-preferred Harmony discovery; `bake.json` env dump workaround |
| `scripts/stage_patch.sh` | mod DLL collection skips bundled framework DLLs |
| `tests/StardewMAPI.Nx.Baking.Tests/DuplicateAssemblyNameTests.cs` | new tests |
| `tests/StardewMAPI.Nx.Patcher.Tests/PlanContractTests.cs` | new `ModOwnerResolver_IgnoresBundledFrameworkAssemblies` test |
| `docs/research/mod-test-matrix.md` | this document |
