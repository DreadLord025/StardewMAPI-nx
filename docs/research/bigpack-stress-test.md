# Big-pack stress test: offline pipeline on a real 137-mod pack (2026-12-23)

Branch `work/bigpack-stress` (base `main` @ 6fe4852). Host: Windows (Git Bash + .NET 11 SDK);
Switch hardware not used. Purpose: run `prepare -> content-readers -> patch (+json-saves) -> bake`
end-to-end on a real large mod pack to find scale bugs/limits in the build pipeline (not runtime
compatibility of individual mods). Scratch workdir (outside the repo):
`build-final/bigpack/work` (copies/logs under `build-final/bigpack/logs`, scripts in `build-final/bigpack/*.sh`).

Analyzer report for the same pack: `build-final/pack-analysis.json` (55 assemblies: 11 Green, 2 Amber,
38 Red, 4 Unknown; 159 Harmony patches, 311 dynamic calls, 18 Reflection.Emit, 1 P/Invoke, 2 unsupported
APIs, 238 errors). Runtime compatibility is covered by the sibling `work/bigpack-analysis` doc; this
doc is about the build pipeline at scale.

## 1. Pack measured stats

Source: `C:\Users\DreadLord\Downloads\StardewValley 2.0 by Bohan патч 1.1\Mods`.

| Metric | Measured |
|---|---|
| Size / files under `Mods/` | 613 MB, 16,046 files |
| `manifest.json` | 137 (89 at depth 1, 48 nested inside grouping folders, e.g. `Stardew Valley Expanded\[CP] ...`, `[NPC] Eli and Dylan\NovaNPCTest`) |
| `content.json` | 63 |
| DLLs | 72 managed mod/dependency DLLs (task brief said 381 incl. bundled libs — the staged tree has 72; none matched the bundled-framework skip list) |
| Mods root files | 0 (nothing loose in `Mods/`) |
| Manifests that are not strict JSON | 55/137: `/* ... */` header comments (ModManifestBuilder), `//` comments, trailing commas, UTF-8 BOM (3 files) — all valid for SMAPI (Newtonsoft.Json) |
| Manifest quirks | 2-part versions (`Version: "7.3"`, `MinimumApiVersion: "4.1"`, `Version: "4.0"`, `ContentPackFor.MinimumVersion: "1.0"`); missing `Author` (`VisitMountVapius`); `UniqueId` casing instead of `UniqueID` (SMAPI's own `Console Commands`, `Save Backup`); one mod nested inside another mod folder (`[CP] Sophia Dialogue Expansion/DynamicShader`, `Nook.DynamicShader`) |

Discovery divergence: `stage_bake.sh`'s Python discovery walks **all** 137 manifests; the C# baking
discovery (`ModDiscovery`) stops descending once a folder has a manifest (SMAPI behaviour), so it bakes
**136** mods (68 assembly + 68 content packs; `Nook.DynamicShader` is not baked as its own mod). After the
case-insensitive key fix the Python counts are `mods=137 assembly=68 contentPacks=69 dlls=72`.

## 2. Stage results and timings (host times; run in a warmed workdir / cold `--clean`)

| Stage | Command | Result | Time |
|---|---|---|---|
| prepare | `stage_prepare.sh --game-dir <Steam SV> --mods-dir <pack>/Mods --workdir work --version 1.00 --clean --allow-missing-overlay` | OK. Content 561,626,710 B / 3,561 files; 243 managed game DLLs + 4 runtime/config; 137 mod manifests; overlay warn (expected) | 137.4 s |
| content-readers | `stardewmapi-nx-content-readers.dll generate --game-dir <Steam SV> --monogame-dll native/monogame-compat/out/MonoGame.Framework.dll --output work/build/content-readers --compile` | OK. 333 distinct reader strings (323 registered, 10 pre-registered, 0 unmapped); 332 type names; `ContentReaders.dll` 178,688 B | 10.5 s |
| save-json (standalone) | `stardewmapi-nx-save-json.dll generate --game <prepare>/game/managed/Stardew Valley.dll --ref-dir <same> --out work/build/save-serialization --tfm net9.0 --mods-dir <prepare>/mods` | OK after fixes. 72 mod DLLs scanned, 88 assemblies loaded (game + 65 mod+ref), 2 duplicate assembly identities skipped (`SpaceCore.Content.Engine`, `SpaceCore.Content.Parser`), 202 duplicate types skipped, 0 errors, 826 warnings. 316 types / 9,358 members, `GeneratedSaveJson.g.cs` 7.66 MB, `SaveSerialization.dll` 1,793,536 B | 17.7 s |
| patch | `stage_patch.sh --workdir work --monogame-dll native/monogame-compat/out/MonoGame.Framework.dll --content-readers work/build/content-readers/ContentReaders.dll --content-root --json-saves --save-timing --switch-osk --fps-profile --clean` | OK, `rc=0`. GamePatcher: 3 targeted, 2 present (Stardew Valley.dll 5,408,768 B; xTile.dll 49,664 B), 17 passes applied / 1 skipped (`disable-newtonsoft-dynamic-delegates`: `Newtonsoft.Json` is not in prepare/game/managed — it is patched later in bake on aot-inputs). Mod Patcher: 72 mod DLLs -> 154 applied, 11 skipped, 31 unsupported, 473 dynamic calls, 2 target assemblies written (`Stardew Valley.dll`, `MonoGame.Framework.dll`), 0 errors. NativeStubs: 2,963 stubs / 11 libraries (`pinvoke_stubs.c` 454,174 B). Patched managed set 245 DLLs; ContentReaders.dll + SaveSerialization.dll installed | 74.8 s (first run before fixes: 80.8 s, failed in save-json) |
| bake (full) | `stage_bake.sh --workdir work --smapi-dir <main repo SMAPI no-JIT bin/Release> --harmony-dll <0Harmony facade> --mod-content-images <ModContent.dll> --clean` | OK, `rc=0` (after fixes). 137 mods (68 assembly + 69 content packs per stage discovery), 72 mod DLLs. Patcher plan 196 entries (154 applied / 11 skipped / 31 unsupported), 27 transpilers, 473 dynamic calls. Baking compiled `BakedMods.dll` 546,816 B. Newtonsoft patch applied+verified (708,096 B), ModContent patch applied+verified (934,400 B), 0Harmony included (mods reference it). aot-inputs: **84 files, 17,903,464 B**. 0 errors, 184 warnings (163 `MOD_RESOLUTION` optional dependency not installed; 21 `API_PROXY_DUPLICATE_INTERFACE_NAME`). 79 API proxy interfaces generated (117 `GetApi<T>` requests, 68 assemblies, 23 providers) | 394.5 s (~6.6 min; repeated runs 333-349 s) |
| bake (minimal) | same + `--minimal-aot-inputs --output-dir work/build/bake-minimal` | OK. aot-inputs: **78 files, 16,623,616 B** (excludes 6 optional SMAPI deps: Mono.Cecil, Mono.Cecil.Pdb, Pathoschild.Http.Client, Markdig, System.Net.Http.Formatting, Newtonsoft.Json.Bson; keeps TMXTile, 0Harmony, ModContent, BakedMods, 4 SMAPI core) | 349.0 s |

Bake time breakdown (from file timestamps, consistent across runs): mods discovery ~1 s; Patcher
plan+apply inside bake ~31-35 s (plan ~21 s, apply ~10 s); baking CLI generate + `dotnet build` of
BakedMods ~14-18 s; **remaining ~285-300 s is aot-inputs staging + GamePatcher patches + manifest
hashing** (file-by-file `cp`/`sha256sum`/`sha256sum`/`stat` process spawns on Windows for 84 files,
~3 spawns per file; this is the dominant bake bottleneck on this host, see §7).

## 3. Bake results per mod

From `work/build/bake/{bake.json,baking.log,catalog/baked-catalog.json}` after fixes:

- **136/137 mods baked** (all 68 assembly mods + 68 content packs); the 137th (`Nook.DynamicShader`) is
  nested inside another mod folder and intentionally not a separate mod for `ModDiscovery`.
- **0 failed**, 0 errors. 184 warnings: 163 `MOD_RESOLUTION` (optional dependencies not installed —
  mostly `ReMapping.Vlgor`'s optional recolour/expansion list, SVE/Ridgeside optional packs), 21
  `API_PROXY_DUPLICATE_INTERFACE_NAME` (skipped proxies, see §5).
- **20 mod entry DLLs were rewritten in place** (only the entry type visibility changed; IL identical):
  `NovaNPCTest`, `BETAS`, `BirbCore`, `ContentPatcher`, `CrossModCompatibilityTokens`, `CustomBush`,
  `EastScarp`, `ExpandedPreconditionsUtility`, `ExperienceBars`, `ExtraMachineConfig`, `FastAnimations`,
  `GenericModConfigMenu`, `LocationPreload`, `LookupAnything`, `ObjectColorStackSizeFix`, `PenPals`,
  `SpaceCore`, `StardewUI`, `TractorMod`, `VisitMountVapius`. These are the real-world "`internal
  class ModEntry : Mod`" shape (Pathoschild's mods, SpaceCore, GMCM, ...). 52 DLLs unchanged.
- `BiggerBackpack.dll` needed cross-mod base resolution (`BiggerBackpack.ModEntry :
  StardewHack.HackWithConfig<,>` in `StardewHack.dll`) — resolved once all mod folders + game dir are
  search dirs.
- `0Harmony` facade included in aot-inputs because mods reference `0Harmony`/`HarmonyLib`.
- `StardewModdingAPI.dll` patched with `use-managed-mod-content-images`; `Newtonsoft.Json.dll` patched
  with `disable-newtonsoft-dynamic-delegates`; both verified.

## 4. aot-inputs inventory (full = 84 files, 17.90 MB; minimal = 78 files, 16.62 MB)

| Role | Count | Notes |
|---|---|---|
| baked-catalog | 1 | `BakedMods.dll` 546,816 B (bootstrap `BakedModBootstrap.Main`, `DEFAULT_ASSEMBLY=/BakedMods.dll`) |
| smapi | 4 | `StardewModdingAPI.dll` (patched, 934,400 B), `SMAPI.Toolkit.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`, `Newtonsoft.Json.dll` (patched, 708,096 B) |
| smapi-dependency (full) | 7 | Mono.Cecil, Mono.Cecil.Pdb, Pathoschild.Http.Client, TMXTile, Markdig, System.Net.Http.Formatting, Newtonsoft.Json.Bson — minimal keeps only TMXTile (1) |
| modcontent-images | 1 | `StardewMAPI.Nx.ModContent.dll` 23,552 B |
| harmony | 1 | `0Harmony.dll` 74,752 B (facade) |
| mod-entry | 68 | entry DLLs, incl. 20 publicized copies |
| mod-dependency | 2 | `SpaceCore.Content.Engine.dll`, `SpaceCore.Content.Parser.dll` (same file names as duplicate identities skipped by the Patcher/SaveSerialization scan? both added as dependency of SpaceCore) |
| skipped | 2 | duplicate-name entries skipped (`SpaceCore.Content.Engine.dll`, `SpaceCore.Content.Parser.dll` duplicates listed in `aotInputs.skipped.duplicates`); 0 game duplicates, 0 non-managed, 0 missing |

Catalog outputs: `BakedModCatalog.g.cs` 395,052 B, `GeneratedApiProxies.g.cs` 491,670 B (LF-normalized),
`BakedMods.csproj` 19,097 B, `baked-catalog.json` 108,728 B, `api-proxies.json` ~830 KB,
`patch-plan.json` 136,369 B; `baking-result.json` 2.49 MB (dominated by scan report/proxy report).

## 5. Bugs found and fixed (all on `work/bigpack-stress`)

### SaveSerialization generator (`src/StardewMAPI.Nx.SaveSerialization/SaveJsonGenerator.cs`)
The `--json-saves` generation aborted the whole patch stage on real mod graphs. Each failure was
reproduced in sequence on the pack:
1. `Struct type 'ConvenientInventory.TypedChests.DresserFakeChest' ... has no public parameterless
   constructor` (mod class deriving `Chest`, only `ctor(StorageFurniture)`).
   Fix: derived-type scan skips non-constructible concrete types with a warning.
2. `Type 'StardewModdingAPI.PatchMapMode' is not defined` (mod member typed from SMAPI's assembly,
   which is not in the scan set). Fix: unresolved member types are skipped with a warning.
3. `Struct type 'StardewValley.BellsAndWhistles.ParrotUpgradePerch.Parrot' ... has no public
   parameterless constructor` (private game class inside a mod `List<Parrot>`). Fix: non-constructible
   concrete classes are rejected during `ClassifyCore`, so members, collection elements and generic
   arguments are all skipped with a warning (the previous check only covered direct member types).
4. Generated source failed to compile with CS0122 for private/internal types (`BundleDictionary`,
   `WarpHarp`, `GoalFishCaughtContext.BogusFishTank`, `ShowQueenOfSauceIcon`). Fix: non-public types
   (including non-public declaring chain) are rejected at classification and skipped as derived types
   with a warning.
5. `KeyValuePair<string,int>` was classified as a framework **enum** (CS0030 in generated code):
   the "unresolved System value type = enum" fallback also matched generic framework structs. Fix:
   only non-generic `System.*` value types map to enums; framework generic value types are rejected
   and the member skipped with a warning.
6. Emit-time warnings (skipped members/derived types) were collected *before* `Emit()` and were never
   reported. Fix: warnings collected after `Emit`, sorted ordinal for deterministic output.
Tests: `SaveJsonGeneratorTests` +5 (`NonConstructibleDerivedModType...`, `UnresolvedMemberType...`,
`CollectionOfNonConstructibleType...`, `NonPublicDerivedAndMemberTypes...`,
`FrameworkGenericValueTypeMember...` → 10 tests total, all pass).
Result on pack: 826 warnings, 0 errors: 176 non-constructible members, 4 unresolved member types,
623 read-only (in-place fillable, e.g. `Name`/`DisplayName`/`BaseName` inherited from `Item`),
7 non-constructible derived types, 14 non-public derived types, 2 aggregate duplicate warnings
(2 duplicate assembly identities, 202 duplicate type names).

### Core manifest/version parsing (`src/StardewMAPI.Nx.Core/SemanticVersion.cs`, `ModManifestParser.cs`)
- `SemanticVersion` required 3 numeric parts; SMAPI accepts `major.minor` (patch optional) and a
  4th non-standard part. 18 manifests (`SpaceCore` `MinimumApiVersion: "4.1"`, `BiggerBackpack`
  `Version: "7.3"`, many `[CP]`/`[FTM]` packs) were rejected as invalid -> `SpaceCore` skipped ->
  transitive skip of ~90 dependent mods. Fix: accept 2-part versions.
- `ModManifestParser` required `Author`; SMAPI does not. Fix: Author optional (empty string).
- `BakedModCatalogGenerator` also rejected "has no Author". Fix: removed.
Tests: `SemanticVersionTests` (+2-part theory), `ModManifestParserTests` (missing Author allowed,
2-part version) — 101 Core tests pass.

### Baking entry types & proxies
- `Internal/EntryTypeResolver.cs`:
  - Accept non-public `Mod` subclasses when `--publicize-entry-types` is on: `PublicizeIfNeeded`
    rewrites the entry DLL in place making the entry type (and declaring chain) public (IL untouched).
    `Activator.CreateInstance(Type)` works for internal types with a public parameterless ctor
    (verified on `ContentPatcher.ModEntry`); the only blocker was C# CS0122 in the generated catalog.
  - Cecil resolver now gets extra search directories (game dir, MonoGame/ref dirs, every mod folder
    and DLL subfolder) so cross-mod base classes (`BiggerBackpack.ModEntry : StardewHack.HackWithConfig`)
    and game/`MonoGame.Framework`/`StardewValley.GameData` references resolve during read/write.
  - `BakingOptions.PublicizeEntryTypes` + CLI `--publicize-entry-types` (default off); `stage_bake.sh`
    passes it for both the real bake and dry-run.
  Tests: `EntryTypeResolutionTests` theory (internal entry fails `ENTRY_TYPE_NOT_PUBLIC` without the
  flag, succeeds + rewritten DLL has public entry type with the flag).
- `src/StardewMAPI.Nx.Proxies/Internal/ProxyAnalysis.cs`:
  - `GetApi<T>()` with a generic-parameter argument (`GetApi<TApi>()` in generic wrappers in
    LookupAnything, TractorMod, ExperienceBars, GenericModConfigMenu, CustomBush, SpaceCore,
    UIInfoSuite2Alt, JsonAssets) was reported as `INTERFACE_NOT_RESOLVED` for `TApi`/`TInterface`/`T`.
    Fix: skip requests whose type argument contains a generic parameter. Test added in
    `ScannerTests.Scan_GetApiWithGenericParameterArgument_IsSkippedWithoutDiagnostic`.
  - Duplicate interface names across assemblies: (a) requested copies (`IContentPatcherAPI` in
    ContentPatcher/EMP/SwordAndSorcery; `IGenericModConfigMenuApi` in 5 mods; ...), and (b) copies
    nobody requested but still ambiguous in the emitted project (`ItemExtensions.IApi` declared in both
    FarmTypeManager and ItemExtensions; `Leclair.Stardew.BetterCrafting.IBetterCrafting` in
    BetterCrafting and ExtraMachineConfig) -> CS0433 in `GeneratedApiProxies.g.cs`.
    Fix: build an owner map of every interface definition per loaded assembly; duplicate full names
    are reported as **warning** `DUPLICATE_INTERFACE_NAME` and that proxy is skipped (21 warnings).
    **Policy change / question**: previously this was a hard error; for real packs it is common
    (embedded API interface copies) and blocked the whole bake. Skipping means consumers that request
    their own embedded copy get `null` from `GetApi<T>`. Alternative: generate one proxy per
    consumer copy via a reference-assembly alias, or unify assemblies — needs a product decision.
- `src/StardewMAPI.Nx.Proxies/ApiProxyGenerator.cs`: normalize generated source `\r\n` -> `\n`.
  `ProxySourceWriter.cs` uses C# raw string literals, so on a Windows checkout with `core.autocrlf=true`
  the emitted source contained CRLF and `GeneratorTests.Generate_SourceIsDeterministic` failed on
  Windows only. Fixed (all 54 Proxies tests pass now).

### `scripts/stage_bake.sh` Python mod discovery
- Used strict `json.load` for manifests: 55/137 manifests (comments/trailing commas) failed, leaving
  `uniqueId`/`name`/`version`/`entryDll` empty and misclassifying content packs as assembly mods
  (earlier counts `assembly=102 contentPacks=35`; wrong mods.json and wrong DLL kind/`modUniqueId`
  attribution). Fix: `strip_json_noise()` (strips `//`, `/* */` comments and trailing commas outside
  strings) before `json.loads`, keeping strict errors for truly broken JSON.
- Manifest keys were read case-sensitively (`UniqueID`, `EntryDll`, `ContentPackFor`), so SMAPI's own
  `Console Commands`/`Save Backup` (`UniqueId`) and `[CP] Aquatic Sea Fish` lost their uniqueId and
  entryDll. Fix: lowercase key map for top-level and `ContentPackFor` keys.
- Result: dry-run now reports `mods=137 assembly=68 contentPacks=69 dlls=72`, 0 manifest parse warnings.

### Other observations (not fixed)
- `stage_bake.sh` passes no `--transpilers` to the Patcher: 27 transpilers (from `BETAS`,
  `ConvenientInventory`, `SunberryVillage`, `DynamicShader`, ...) are reported unsupported at plan/apply
  (31 unsupported entries total). The Patcher CLI supports opt-in `--transpilers` + TranspilerHost;
  the stage script has no pass-through flag yet (build gap, not a bug).
- 3 `SunberryVillage` patches declare `__instance` as `ref NPC` (`StardewValley.NPC&`) and are rejected
  as incompatible with target type `NPC`; Harmony accepts `ref __instance` (can replace instance).
  Patcher does not support by-ref `__instance` yet — recorded as unsupported, not fixed (affects
  instance-replacement semantics).
- `stage_patch`'s GamePatcher run logs `disable-newtonsoft-dynamic-delegates: Skipped (Newtonsoft.Json
  not found in prepare/game/managed)`. Expected in this layout (Newtonsoft comes from SMAPI and is
  patched on `aot-inputs/Newtonsoft.Json.dll` in stage_bake), but the stage report could say so.
- SaveSerialization skips mod save members/types it cannot construct or access (e.g. `NetFields`,
  `NetEvent0`, non-public types). This keeps generation working but means a JSON save will not
  round-trip those members of mod classes; XML saves still use the game serializer.
- Publicizing rewrites `prepare/mods` entry DLLs in place (a build artifact tree; source pack
  untouched). Strong-named mod assemblies would lose their signature (none seen in this pack; .NET
  does not verify strong names by default). `baked-catalog.json` `hash` is computed before rewriting.

## 6. AOT / link estimate (step 5 was intentionally not run)

- Not run: `stage_aot.sh`/`stage_link.sh`/`stage_nsp.sh`. With CALL26 co-location the 128 MiB
  `.text` limit is removed, so total image size is the only linker limit.
- Extra AOT modules: 84 (full) / 78 (minimal) managed DLLs, 17.9 MB / 16.6 MB of PE bytes, plus the
  game managed set (`patched-game`: 245 DLLs, of which StageLog reports 17 managed scanned for P/Invoke
  and ~30-40 are real game/runtime assemblies). Expect ~110-130 AOT input modules vs ~30 for a
  no-mod build; expect AOT time to grow roughly with total IL size (many of the mod DLLs are large:
  `DynamicShader.dll` 1.04 MB, `BetterCrafting.dll` 1.04 MB, `ContentPatcher.dll` 623 KB, ...), so
  expect **tens of minutes to hours** for `stage_aot` on the container, and LLVM/objdump peak memory
  proportional to the largest module; not measured here.
- `BakedMods.dll` (546 KB) now references 20 publicized mod entry types; `GeneratedApiProxies.g.cs`
  (491 KB, 79 proxy classes) and `GeneratedApiProxies.g.cs` comments/skip behavior are part of the
  BakedMods module's AOT size. `SaveSerialization.dll` (1.79 MB, 316 types / 9,358 members) is a game
  root assembly for stage_aot (not in aot-inputs) and is the largest generated module; its AOT `.text`
  size is unmeasured (previously estimated 3-4.5 MB in `save-format-implementation.md`).

## 7. Optimization list for baking large packs (ranked)

1. **aot-inputs staging process-spawn storm (biggest measured win, ~285-300 s of 333-395 s bake).**
   `aot_add_file` calls `cp`, `sha256sum` (src), `sha256sum` (dst), `stat` per file (~84 files) on
   Windows/MSYS. Copy + hash both sides + size in one `python3` helper (one process for all files), or
   verify with a single `cmp -s` and reuse the source hash. Expected bake time drop from ~6 min to
   ~70-90 s on this host.
2. Patcher plan+apply runs twice (once in `stage_patch`, again inside `stage_bake`) and the plan/apply
   takes ~32-35 s at 72 mod DLLs (196 attribute patches, 473 dynamic calls scanned by Cecil). Reuse the
   stage_patch `patch-application-report.json` as `--patch-plan` for bake (or `--patch-plan <report>`)
   to skip the re-scan/re-apply.
3. `baking-result.json` is 2.49 MB and `api-proxies.json` 830 KB (full scan report + plan embedded);
   fine for host tooling, but avoid re-parsing them with Python per stage (2.5 MB JSON parse ~10-20 s
   on Windows) where a small summary file would do.
4. API proxy generation scanned 68 assemblies for `GetApi<T>` in one pass (fast, ~1-2 s), but emits
   `GeneratedApiProxies.g.cs` 491 KB for 79 interfaces; compile time of BakedMods is ~14 s including
   `dotnet build` startup. For bigger packs consider splitting proxy file or emitting only proxies for
   consumers that can bind (skip duplicate-owned interfaces before rendering, now done).
5. `stage_prepare` copies 613 MB / 16k files in 137 s (mostly Windows file copy); nothing to fix, but
   content-pack assets dominate and could be hardlinked/robocopy'd in the toolchain container.
6. SaveSerialization generation 17.7 s + C# compile 7.66 MB source; warnings 826 are emitted one per
   line into `generate.log` and re-printed by `stage_patch` `tee`. Deduplicate/aggregate the
   "Skipping read-only scalar member" warnings (623 lines, mostly inherited `Item.Name`/`DisplayName`)
   to keep logs small.

## 8. Remaining blockers / risks for large packs

1. **Transpilers are not executed by the stage pipeline** (27 in this pack; 31 unsupported patches).
   These mods will be missing transpiler behavior at runtime even though everything builds.
2. **`__instance` by-ref patches** (3 in SunberryVillage) unsupported.
3. **API proxy duplicates**: 21 interfaces skipped with warning (IContentPatcherAPI, IGenericModConfigMenuApi copies, IBetterGameMenuApi, ...). Mods that call `GetApi<T>` on their own embedded interface
   copy get `null`. Needs a design decision (aliasing reference assemblies vs one proxy per copy).
4. **Internal entry types now require in-place publicization** (20 DLLs in this pack). Default is off
   (`ENTRY_TYPE_NOT_PUBLIC`); `stage_bake.sh` enables `--publicize-entry-types`. If signed mods appear,
   check strong-name verification on mono-nx.
5. **SaveSerialization is lossy for mod save classes** that use non-public types or types from
   assemblies outside the scan (SMAPI enums etc.) — 20+ skipped members/types on this pack. Only
   affects `--json-saves`; consider loading `StardewModdingAPI.dll` as a reference-only assembly in the
   generator to at least map SMAPI enums (e.g. `PatchMapMode`) instead of skipping them.
6. **Nested mods**: pack contains a mod inside another mod folder; C# discovery (SMAPI-like) ignores
   it, Python discovery counts it. Not a failure, but the two discovery paths should agree or the
   divergence should be logged.
7. **Manifest leniency**: C# `ModManifestParser` now accepts comments/trailing commas/BOM/2-part
   versions/optional Author, matching SMAPI; it still does not enforce SMAPI's slug rule for
   `UniqueID` (it only rejects whitespace/commas). Consider tightening or documenting.
8. AOT/link for 84 extra modules was not run; total-size and time/memory budget is still unvalidated
   on real hardware/container.

## 9. Commands used (reproducible)

Scripts in `build-final/bigpack/`: `run_stage.sh` (wrapper: `name cmd...`, logs to `logs/<name>.log`,
prints `rc`/elapsed), `run-bake-full.sh` (stage_bake with SMAPI/0Harmony/ModContent paths),
`run-timings-1.sh` (prepare/content-readers/save-json timings), `summarize_bake.py`, `manifest_survey.py`.

```
# junction needed for solution build/tests only (remove before commit)
New-Item -ItemType Junction -Path external\Switch-Smapi -Target <main>\external\Switch-Smapi
dotnet build StardewMAPI-nx.sln -c Release
dotnet test  StardewMAPI-nx.sln -c Release --no-build   # 15 projects, all green (see logs/dotnet-test2.log)
```

## 10. Full pipeline build of the 137-mod pack (2026-12-23, main after P0/M1/M4/transpiler-stage wiring)

Built `StardewMAPI-nx-1.00-bigpack.nsp` with the current pipeline (all 137 mods: 68 code +
69 content packs), `--json-saves --save-timing --switch-osk --fps-profile`, glyph overlay,
Full AOT inputs, `--extra-library-trim --llvm --aot-dedup`:

| Stage | Result |
|---|---|
| prepare | 137 manifests, 72 mod DLLs, 3,561 content files; 613 MB pack |
| patch | Applied 758, Skipped 39, Unsupported 126, Dynamic calls 474; 2 target assemblies patched; NativeStubs scan over patched game + 72 mod DLLs (313 DLLs) generates stubs incl. `psapi!EmptyWorkingSet` for StardewStabilizer |
| bake | 137 mods, 105 API proxies (219 requests), `BakedMods.dll` 1,728,000 B (`5bf3d2d2…`), aot-inputs 84 files / 19,084,648 B, 0 errors |
| AOT | 172 trimmed DLLs; 171 LLVM modules (+ `aot-instances` dedup) and 2 standard-backend fallbacks (`0Harmony`, `BetterCrafting` LLVM ERROR); 268,459/269,395 methods, `.text` 102,530,884 B (main 26,119,504 + LLVM 76,411,380); ILLink 35.3 s (722 warnings); AOT 1,806,970 ms |
| link | NRO 214,990,908 B (`704e8ab7…`); ELF `.text` 114,865,168 B; CALL26 colocated: 293,695 entries, max displacement 19,486,240 B (~18.6 MiB), 0 veneers, headroom 114,731,488 B (~109 MiB) ok |
| NSP | `StardewMAPI-nx-1.00-bigpack.nsp` 1,378,885,336 B (`24bd9091…`), Content 3,561 f / 607,470,439 B, RomFS 19,722 f / 1,301,120,959 B (mod data 15,967 f / 627,254,495 B), validation passed (2,094 s incl. hacbrewpack 874 s) |

Pipeline fixes discovered while building the pack to completion:

- **patcher short-branch overflow** (`0190906`): postfix injection before `ret` shifted a
  short branch past `sbyte` range in `Farmer::ShowSitting` (124→129 B); Cecil wrote a
  wrapped displacement, producing a null-operand branch that crashed ILLink
  (`UnreachableBlocksOptimizer` NRE). `MethodInjector.Emit` now widens all short branches
  after injection (`Br_S`→`Br`, …, `Leave_S`→`Leave`); test `ShortBranchWideningTests`.
- **LLVM per-module fallback** (`a71f2a8`): `BetterCrafting` LLVM IR had blocks without
  terminators (`%NOTINITED_BB4`) in 4 try/catch prefix/postfix methods → `opt` abort;
  the module is retried with the standard Mono AOT backend (see
  `docs/research/mono-llvm-aot.md` §11).
- **assembly-name alias** (`bd80559`): mod `StardewHighPriority.dll` has assembly identity
  `StardewPriority`; `stage_aot.sh` now extracts assembly simple names and exposes
  aliases in `aot/aliases` (`--path` for mono-aot-cross) and `romfs/`.
- **0Harmony facade API surface** (submodule `4700d98`): added `CodeInstruction`,
  `CodeInstructionExtensions`, `CodeMatch`, `CodeMatcher`, `Transpilers`,
  `GeneralExtensions`, `AccessTools.FieldRef`/`FieldRefAccess` so transpiler-referencing
  mods resolve IL tokens under AOT.
- **NativeStubs over mod DLLs** (`ec7c44e`, `f20af20`): the scan set is the patched game
  managed set plus all mod DLLs (with `*.deps.json` copied so .NET runtime assemblies stay
  skipped); without it `StardewStabilizer`'s `psapi!EmptyWorkingSet` was undefined at link.
- **transpiler pipeline** (`df903b2`, merge of `work/transpiler-pipeline`): offline
  transpiler host auto-enabled with `--probe-dir <smapi>` and `--transpilers`; 73
  transpilers apply across 18 mods on the pack; `stage_bake` reuses the stage_patch plan
  instead of re-applying patches twice. This build predates that merge (applied 758, no
  transpilers); the next rebuild should apply 831 patches (73 transpilers).

The built NSP is on the SD card (`switch/StardewMAPI-nx/StardewMAPI-nx-1.00-bigpack.nsp`)
for hardware testing; runtime behaviour of the full pack (many mods are still Red/partially
supported by the analyzer) is untested.
