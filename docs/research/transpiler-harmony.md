# Transpilers, dynamic Harmony, instance patches and EH targets — offline design

Status: **design proposal only (2026-12-21); no code changed.** Target: plan item
`Transpiler/dynamic-Harmony support + instance patches/EH targets` in
[`docs/plans/2026-12-19-initial-plan.md`](../plans/2026-12-19-initial-plan.md) line 91.

Repository state used: main `e4628d3`; submodule `external/Switch-Smapi` at `c3eaa12`
(`nojit/harmony-facade`). Other agents are editing the Analyzer in the shared tree, so
Analyzer line numbers are "as read on 2026-12-21" and may move. All host probes were run
outside the repository in
`C:\Users\DreadLord\AppData\Local\Temp\opencode\transpiler-design\`; nothing in the
repository (including `external/Switch-Smapi`) was modified. The installed desktop game
(`C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley`, the user's own copy) was
read-only analysed.

Related documents: [`harmony-stub-facade.md`](harmony-stub-facade.md),
[`smapi-nojit-implementation.md`](smapi-nojit-implementation.md),
[`smapi-aot.md`](smapi-aot.md) §4, [`baked-mod-catalog.md`](baked-mod-catalog.md),
[`real-mod-test-subject.md`](real-mod-test-subject.md),
[`aot-runtime-hazards.md`](aot-runtime-hazards.md),
[`mods-link-budget.md`](mods-link-budget.md).

---

## Implementation status (M1/M2 slice landed 2026-12-22, branch `work/transpiler-m1`)

Status: **partial implementation of the design below**: the offline transpiler host worker, the
Patcher-side client/importer/integration behind an opt-in `--transpilers` flag, the EH-aware
injector slice and (branch `work/harmony-m1`, 2026-12-23) the M1 Harmony semantics are implemented
and tested on the host. Branch `work/dynamic-harmony-m4` (2026-12-23) adds a static site evaluator
for dynamic `Harmony.Patch` / `PatchProcessor.Patch` call sites (M4 slice, see below). Facade
transpiler surface (M3), the rest of M4 (attribute reachability/categories,
`[HarmonyTargetMethod(s)]`/`[HarmonyPrepare]`/`[HarmonyPatchAll]`, `MethodType.Enumerator`/`Async`),
Analyzer gates / bake wiring / real-mod validation (M5) are **not** implemented yet (the bake wiring
and real-pack validation landed separately in the `work/transpiler-pipeline` section below; Analyzer
gates remain open). Branch
`work/transpiler-m1` is based on `14f5e9e` (commits `32f449b`, `00a5144`, `896fccb`, `66243df`, plus
the docs commit); nothing was pushed or merged into `main`.

### M2/M3 pipeline enablement landed (branch `work/transpiler-pipeline`, 2026-12-23, base `a71f2a8`)

Status: **offline transpiler execution is wired through the stage pipeline and validated on the 137-mod
pack and on a 3-mod stage_patch→stage_bake subset**. M2 host/importer/Cecil-back-conversion works on
real mod transpilers; M3 facade surface is present in the submodule (`4700d98`: `CodeInstruction`,
`CodeInstructionExtensions`, `CodeMatch`, `CodeMatcher`, `Transpilers`, `GeneralExtensions`,
`AccessTools.FieldRef`), but no AOT/link run with transpiler mods was done in this branch (the
`stage_aot` build of the big pack is a separate job). Analyzer gates (M5) are still static: the
`HARMONY_TRANSPILER_UNSUPPORTED` rule does not yet look at the offline-host outcome.

What changed:

| Area | Files | Change |
|---|---|---|
| Cecil importer (real IL) | `src/StardewMAPI.Nx.Patcher/Patching/CecilTypeResolver.cs` | Type names containing `<`/`>` that are not generic instantiations (Roslyn closure types `StardewValley.X/<>c`, `Outer/<>c__DisplayClassN_M`) are resolved by literal name before generic-argument parsing. Fixed 9 `malformed generic type name` import failures on the pack (BETAS, CustomBush). |
| Host dependency probing | `Patching/PatchApplier.cs`, `Models/PatchApplicationReport.cs`, `Cli/Program.cs` | New `PatchApplyOptions.TranspilerProbeDirectories` / `apply --probe-dir <dir>` (repeatable) passed to the worker's `probeDirectories`. Scripts pass the SMAPI build directory so mod transpilers referencing `StardewModdingAPI` types load (fixed 31 pack transpilers throwing `FileNotFoundException: StardewModdingAPI` or failing type load). |
| Host worker | `src/StardewMAPI.Nx.TranspilerHost/TranspilerRunner.cs` | Transpiler type lookup falls back to companion/probe assemblies; a type that cannot load now reports the real reflection error (e.g. missing dependency); `TargetInvocationException` messages append the inner-exception chain (so `TypeInitializationException` shows its cause). |
| Host discovery | `Patching/TranspilerHostClient.cs` | Worker lookup also walks up from the Patcher binary directory to `src/StardewMAPI.Nx.TranspilerHost/bin/{Release,Debug}/net8.0/` (in addition to explicit path / `STARDEWMAPI_NX_TRANSPILER_HOST` / next to the Patcher). |
| Report/CLI output | `Models/PatchApplicationReport.cs`, `Cli/Program.cs` | `transpilersEnabled`, `transpilerAppliedCount`, `transpilerSkippedCount`, `transpilerUnsupportedCount` in `patch-application-report.json`; `apply` prints a `Transpilers: enabled (applied: N, skipped: N, unsupported: N)` line. |
| `stage_patch.sh` | `scripts/stage_patch.sh` | `--transpilers` / `--no-transpilers` / `--transpiler-host PATH` / `--smapi-dir PATH`, env `STARDEWMAPI_NX_TRANSPILERS` (`auto` default: enabled when the worker DLL and the .NET 8 runtime exist) and `STARDEWMAPI_NX_TRANSPILER_HOST`. Patcher apply now also gets `--mods-dir <prepare>/mods --plan-out <patch>/patch-plan.json --full-plan-out <patch>/patch-plan-full.json` and, when enabled, `--transpilers --transpiler-host <dll> --probe-dir <smapi-dir>`. `patch.json.transpilers` records `mode`, `hostDll`, `probeDir`, `appliedCount`, `skippedCount`, `unsupportedCount`, `disabledReason`; `patcherPlan`/`patcherPlanFull` name the plan files. |
| `stage_bake.sh` | `scripts/stage_bake.sh` | `--transpilers` / `--no-transpilers` / `--transpiler-host PATH` with the same auto default; plan stats count transpiler entries (`PLAN_TRANSPILERS_APPLIED`, applied transpilers included in `supported`), apply runs when supported patches or (transpilers enabled) transpiler entries exist, and `apply` gets `--transpilers --transpiler-host <dll> --probe-dir <smapi-dir>`. **Patch-stage reuse:** when `stage_patch.sh` already applied the mod patches to `<patch>/game/managed` and the transpiler mode matches, `stage_bake.sh` copies the patch-stage `patch-plan.json`/`patch-plan-full.json`/`patch-application-report.json` instead of re-running Patcher plan/apply over the already-patched game (`patcherPlan.source: "patch-stage"`, `patchApplication.mode: "reused-patch-stage"`, `reusedFromPatchStage: true`, `transpilersApplied`). This also stops the previous double application of every prefix/postfix/finalizer (the bake output used to call each prefix twice) and keeps applied transpilers `applied` in the baked plan. `bake.json.patcherPlan` gains `transpilersAppliedCount`, `transpilersMode`, `transpilerHost`, `transpilerDisabledReason`. |
| CLI | `src/StardewMAPI.Nx.Cli/{ArgumentParser,BuildOrchestrator,HelpText}.cs` | `stardewmapi-nx build --transpilers` / `--no-transpilers` forwarded to both `stage_patch.sh` and `stage_bake.sh`; default (neither flag) leaves the auto behaviour to the scripts. GUI needs no change (it inherits the auto default). |

Real pack evidence (host, 2026-12-23). Inputs: scratch copies of `build-final/bigpack/work/build/prepare/mods`
(72 mod DLLs, 137 manifests) and `.../patch/game/managed` (game-patched managed set), SMAPI probe dir =
main repo `external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release`; Patcher CLI
`apply --mod <72 dlls> --target-dir <managed> --output-dir <scratch> --report <json> --mods-dir <mods> --probe-dir <smapi> --plan-out/--full-plan-out`.
Logs: `build-final/logs/trans_apply_out3.log`, plans/reports in `build-final/transpiler/`.

| Plan entries (`patch-plan-full.json`) | Before (no `--transpilers`; big pack bake plan) | After (`--transpilers`, probe dir) |
|---|---|---|
| total entries | 923 | 923 |
| applied | 758 (prefix 279, postfix 468, finalizer 11, transpiler 0) | **831** (prefix 279, postfix 468, finalizer 11, **transpiler 73**) |
| skipped | 39 (transpiler 0) | 47 (transpiler 8: targets absent in this game DLL — Polyamory/HugsAndKisses/CJB/TractorMod etc.) |
| unsupported | 126 (transpiler 118, prefix 2, postfix 6) | **45** (transpiler **37**, prefix 2, postfix 6) |
| dynamic calls | 474 | 474 |

73 transpiler entries applied across 18 mods: BETAS 11, MMAP 9, RidgesideVillage 7, SpaceCore 6,
SVE 5, Sword & Sorcery 5, ExtraMachineConfig 5, CustomBush 4, CompactSearchableShopMenu 4,
BetterCrafting 3, ConvenientInventory 3, DynamicShader 3, ItemExtensions 2, SunberryVillage 2,
BinningSkill 1, JsonAssets 1, FixBohan 1, VisitMountVapius 1. Applied entries carry
`transpilerRun` diagnostics (`hostPath`, `harmonyVersion 2.3.3.0`, `runtime 8.0.31`, per-step
instruction counts, `instructionsBefore/After`, `exceptionHandlers`, `newLocals`, `durationMs`).
Patched targets written: `Stardew Valley.dll` (and `MonoGame.Framework.dll` unchanged copy).

Remaining 37 unsupported transpiler entries (target body left untouched, other patch kinds on the
same target still applied = degraded mode; each has the worker stage + exception in `reason`):

| Cause | Count | Mods / patches | Classification |
|---|---|---|---|
| `NullReferenceException` inside the transpiler | 23 | UIInfoSuite2Alt 3, SpaceCore 4, Sword & Sorcery 4, MiscMapActionsProperties 4, BETAS 3 (CropHarvested/ExperienceGained/ForagePicked), ItemExtensions 3, EscasModdingPlugins 1, ConvenientInventory 1 | Transpilers read mod static state (`ModEntry.MonitorObject`, SpaceCore `Log.Trace`, etc.) that only exists after the mod entry point ran; the offline worker invokes the transpiler method statically without running mod initialization. |
| `CodeMatcher` pattern not found (`InvalidOperationException`) / `ArgumentOutOfRangeException` | 10 | CompactSearchableShopMenu 5, ExtraMachineConfig 1 (TooltipPatcher, invoked as a chained transpiler on ConvenientInventory's target), MiscMapActionsProperties 1, PenPals 1, Sword & Sorcery 1, ConvenientInventory 1 | Transpilers match IL of an older game build (e.g. CompactSearchableShopMenu matches `ldarg.0; ldfld tabButtons; callvirt get_Count; ldc.i4.0; ble.s` while 1.6.15.24356 emits `ble`); real Harmony would throw the same exception, and these mods catch/disable the feature. |
| `IlVerifier` rejects transpiled IL | 2 | JsonAssets `HoeDirtPatcher:Transpile_DayUpdate`, SpaceCore `HoeDirtPatcher:Transpile_DayUpdate` | Transpiler replaces `HoeDirt::destroyCrop(bool)` (1 arg) with its own instance `DestroyCrop(Vector2,bool,GameLocation)` (3 args) — a stale signature that would produce invalid IL under real Harmony too; the importer rolls back. |
| `TypeInitializationException` (`StardewModdingAPI.Constants` → `Game1` cctor) | 1 | BETAS `ForgeUsed:Transpiler` | The transpiler reads `Constants.Platform`; on the big-pack patched game `Game1` cctor runs `SaveSerializer.GetSerializer`, which calls `SpaceCore.Patches.SaveGamePatcher.Before_GetSerializer` (private in the raw mod DLL, publicized only at bake) → `MethodAccessException`. Artifact of running against the patched big-pack game + raw mods; a clean game or publicized mods would get past the cctor. |
| Harmony `MethodType.Enumerator` | 1 | BETAS `RelationshipChanged:newDayAfterFade_Transpiler` | Not implemented offline (`[HarmonyPatch(..., MethodType.Enumerator)]` state-machine `MoveNext` target). |

Stage script evidence (mini subset: BETAS, CustomBush, SpaceCore — `build-final/transpiler/mini/`,
logs `build-final/logs/trans_patch_mini3.log`, `trans_bake_mini2.log`, `trans_bake_mini3.log`):
`stage_patch.sh --transpilers --smapi-dir <SMAPI>` → `Applied: 170, Skipped: 11, Unsupported: 6`,
`Transpilers: enabled (applied: 26, skipped: 6, unsupported: 5)`, `patch.json.transpilers.mode =
"enabled"`, `appliedCount 26`; `stage_bake.sh --transpilers` reused the patch-stage results
(`patchApplication.mode "reused-patch-stage"`, `patcherPlan.transpilersAppliedCount 26`,
`patch-plan-full.json`: 26 transpiler `applied`), compiled `BakedMods.dll` and wrote `bake.json`
(rc=0). Dry-run checks: `--no-transpilers` disables (`Offline transpilers: disabled`), auto mode
disables with a warning when `STARDEWMAPI_NX_TRANSPILER_HOST` points nowhere, explicit `--transpilers`
with a missing host exits non-zero. Earlier mini run before patch-stage reuse showed the bake step
re-applying on the already-patched game (26 → 1 transpiler applied), which is why the reuse path was
added. Full-pack stage runs were not repeated here (machine busy with `stage_aot`); the direct
Patcher CLI run above is the full-pack evidence and the mini run covers the script wiring.

Tests: `Resolver_ResolvesCompilerGeneratedNestedTypeWithAngleBrackets` (importer type resolver),
`Cli_Apply_WithTranspilers_WritesReportAndAppliedPlan` (now also asserts `transpilersEnabled`,
`transpilerAppliedCount`, `transpilerUnsupportedCount` and passes `--probe-dir`),
`Cli_Apply_TranspilerOptionValidation` (`--probe-dir` validation), `Build_TranspilerFlags_ForwardedToPatchAndBake`
(CLI forwarding). `dotnet build StardewMAPI-nx.sln -c Release`: 0 warnings, 0 errors; `dotnet test
StardewMAPI-nx.sln -c Release --no-build`: 15/15 assemblies green (1545 tests, incl. Patcher 61, CLI 133).

Remaining gaps / risks (M2/M3/M5):

- **Mod initialization is not run offline**: 23/37 failures are transpilers that read mod static
  state set in the mod entry point or `Apply(harmony, monitor)` (loggers, cached instances). Running
  mod entry points in the worker (fake SMAPI host) is the only general fix; until then those targets
  keep the other patch kinds but lose transpiler behavior. Prefer not to paper over with null-logger
  shims (mod-specific).
- **Analyzer parity**: `stardewmapi-nx analyze` still reports `HARMONY_TRANSPILER_UNSUPPORTED`
  (41 on the pack) because the rule is static; it should become Amber/Info ("transpiler executed
  offline; see apply report") and the apply report's `unsupported` reasons should be the gate.
  `DYNAMIC_HARMONY_CALL` errors that only exist because a resolved dynamic patch carries a
  transpiler would clear the same way.
- **M3 AOT/link**: the submodule facade has the transpiler surface (`4700d98`), but no
  `stage_aot`/`stage_link` run has yet compiled the transpiler method bodies of these 18 mods (the
  transpiler bodies are ordinary mod code and now resolve facade types; `IlGenerator`/`OpCode`
  references need the ILLink trim/substitution policy check). `.text` growth for 18 mods is not yet
  measured.
- **MethodType.Enumerator/Async** targets remain unsupported (BETAS 1).
- **Host runtime prerequisites**: worker is net8.0 + Lib.Harmony 2.3.3; the .NET 8 runtime must be
  installed for offline transpilers (scripts auto-disable with a warning when absent; Patcher apply
  reports transpilers unsupported with the host error).
- **SMAPI/Game static state on the patched big pack**: transpilers touching `StardewModdingAPI.Constants`
  trigger the game's static cctor, which on this patched game calls publicization-dependent mod hooks
  (see the `ForgeUsed` row); running Patcher apply against a publicized mod set or a clean game DLL
  would avoid it, or the worker could map `Constants` to a stub. Not changed here.
- **Patch-stage reuse for `stage_bake.sh`** assumes `stage_patch.sh` (new version) wrote
  `patch-plan.json`/`patch-plan-full.json`; directories produced by older patch stages fall back to
  the previous re-plan/re-apply path (double application of prefixes remains for those). If the
  transpiler mode differs between the stages, bake warns and falls back.

### M4 dynamic Harmony site evaluator (branch `work/dynamic-harmony-m4`, 2026-12-23)

Status: **static/offline evaluator for dynamic `<Harmony.Patch>` / simple `PatchProcessor` chains
implemented** in the Patcher and reused by the Analyzer for dynamic-call reporting parity, with
synthetic fixtures + reflection execution. Not covered: reachability/categories/conditional
registration, `[HarmonyTargetMethod(s)]`/`[HarmonyPrepare]`/`[HarmonyPatchAll]`, `Harmony.ReversePatch`
application, `PatchClassProcessor` (`[HarmonyPatch]` classes are still collected unconditionally as
before), `MethodType.Enumerator`/`Async`, and dynamic transpiler execution is still routed through the
existing `--transpilers` host path only when the host is enabled.

| Area | Files | Behaviour |
|---|---|---|
| Static site evaluator | `Scanning/HarmonySiteEvaluator.cs` (new) | Small abstract interpreter over the mod method body (basic-block CFG with branch/loop joins; values that differ across branches degrade to unknown). Models `AccessTools.Method`/`DeclaredMethod`/`PropertyGetter`/`PropertySetter`/`DeclaredProperty*`/`Constructor`/`DeclaredConstructor`/`TypeByName`, `System.Type.GetMethod`/`GetTypeFromHandle`/`GetType`/`get_Assembly`, `Assembly.GetType`, `MethodBase.GetMethodFromHandle`, `ldtoken`/`ldftn`, `new HarmonyMethod(Type, name, Type[])`, `new HarmonyMethod(MethodInfo|Delegate[, priority, before, after, debug])`, default ctor + `stfld` on `priority`/`before`/`after`/`category`/`method`/`declaringType`/`methodName`, `new Harmony("id")`, `Harmony.CreateProcessor(target).AddPrefix/AddPostfix/AddTranspiler/AddFinalizer(...).Patch()`, local variables, static readonly fields initialized in the cctor (including generic helper-returned `MethodInfo`), one-time instance fields of the exact `this` type initialized in a constructor (`this.GetType()` is only resolved when the type is sealed/internal with no derived types), and same-module helper methods with constant/generic-substituted arguments (bounded recursion depth). |
| Site classification + scanner integration | `Scanning/HarmonySiteEvaluator.cs`, `Scanning/HarmonyScanner.cs`, `Models/HarmonyPatchInfo.cs`, `Models/HarmonyDynamicCallInfo.cs` | Each `Harmony.Patch` site resolves `target, prefix, postfix, transpiler, finalizer` and produces concrete `HarmonyPatchInfo` entries with `discovery: "dynamic"`, the patch method's own `[HarmonyPriority]`/`[HarmonyBefore]`/`[HarmonyAfter]`/`[HarmonyPatchCategory]` attributes when no explicit `HarmonyMethod` fields override them, and the literal Harmony owner ID when known. `HarmonyDynamicCallInfo` carries `Resolved`/`Supported`/`OwnerId`/`ResolvedTarget`/`ResolvedPatchCount`/`Reason`; `HarmonyScanner` also detects `ReversePatch`/`UnpatchSelf` and `PatchProcessor.Patch`. Resolved sites are added to `AssemblyScanResult.Patches` like attribute patches; unresolved sites keep a specific reason (loop over `GetTypes()`, runtime string, branch merge, unknown field, `this.GetType()` on a public non-sealed type, missing/ambiguous patch method, `ReversePatch`, extraction call). |
| Plan/applier | `Patching/PatchApplier.cs`, `Planning/HarmonyPlanBuilder.cs` | Dynamic entries flow through the same validation/injection path as attribute patches: prefix/postfix/finalizer apply; a resolved transpiler entry stays `unsupported` unless `--transpilers` (never marked applied). `HarmonyPatchInfo` carries `TargetParameterTypesSpecified`/`TargetDeclaredOnly` so explicit empty parameter arrays and `AccessTools.DeclaredMethod` are honoured. Plan `Discovery` is `dynamic`; `Owner` uses the literal `new Harmony("id")` when present, else the mod ID; resolved sites are removed from the plan's unsupported `dynamicCalls` list (unresolved sites stay there with reasons). |
| Analyzer parity | `Internal/ModScanSession.cs`, `Models/DynamicHarmonyCall.cs`, `Reporting/ModReportWriter.cs`, `StardewMAPI.Nx.Analyzer.csproj` | The Analyzer references the Patcher library and calls `HarmonySiteEvaluator.EvaluateCallSites` for the assembly; each `DynamicHarmonyCall` gets `Resolved`/`Supported`/`Resolution`. Fully resolved sites are informational only; unresolved sites keep the previous `DYNAMIC_HARMONY_CALL` classification; resolved sites that contain an unsupported kind (for example a dynamic transpiler) stay an Error with the evaluator's "resolved statically … but not fully applicable offline" reason. Text reports annotate each dynamic call with `[resolved]` / `[resolved, partially unsupported]` / `[unresolved]` and the reason. |

Tests/evidence (host, 2026-12-23): new fixtures `FixtureM4Mod` (10 dynamic entries covering inline prefix/postfix/finalizer, locals + explicit priority/before/after + `stfld`, static readonly target fields + generic helper, `PatchProcessor` chain, prefix+transpiler, and 4 unresolved patterns) on `FixtureTarget.DynamicTargets` + `M4DynamicHarmonyTests` (scan/plan/apply classifications, plan/report fields, reflection execution of every resolved patch kind, evaluator API classification); new Analyzer fixture `DynamicHarmonyFixture` + `DynamicHarmonyTests` (resolved vs unresolved parity). Real pack (`Stardew Valley 2.0 by Bohan` Mods, 67 assemblies): `stardewmapi-nx analyze` **19 Green / 18 Amber / 30 Red / 0 Unknown** (was 14/14/39; errors 85→74): `DYNAMIC_HARMONY_CALL` errors 32→21 (warnings 5), `HARMONY_TRANSPILER_UNSUPPORTED` 41 unchanged. Patcher `plan` on all pack DLLs: 474 dynamic call sites (426 resolved into 460 dynamic plan entries, 352 sites fully supported, 48 unresolved = 26 `Patch`, 15 `PatchAll`, 5 `Unpatch`, 1 `UnpatchAll`, 1 `ReversePatch`); `apply` with `--mods-dir` on the pack code assemblies against the desktop `Stardew Valley.dll` copy: 758 applied / 40 skipped / 125 unsupported; the apply-derived plan has 460 dynamic entries (364 applied, 15 skipped, 81 unsupported — mostly transpilers plus a few target/patch-argument misses). 28 of the 39 mods with dynamic calls gained resolved entries; 11 of the 31 mods previously flagged `DYNAMIC_HARMONY_CALL` Error lost that error completely (CustomCompanions, CustomTokens, ConvenientInventory, LivestockBazaar, MailFrameworkMod, MappingExtensionsAndExtraProperties, ObjectColorStackSizeFix, PeliQ, showFishInWater, SwordAndSorcerySMAPI, Unlockable Bundles). Remaining dynamic blockers: 20 mods still have a `DYNAMIC_HARMONY_CALL` error — 11 only because the resolved dynamic patch set includes a transpiler (ExtraMachineConfig, ItemExtensions, RidgesideVillage, SVE, PenPals, CustomBush, CompactSearchableShopMenu, UIInfoSuite2Alt, JsonAssets, SunberryVillage, MMAP) and the rest because of unresolved patterns (SpaceCore 13, BETAS 4, BetterCrafting 3, FarmTypeManager 2, EMP/BetterJunimos/StardewHack/StardewUI/VanillaPlusProfessions 1 each, plus the unresolved `ReversePatch` in MMAP). |

```text
dotnet build StardewMAPI-nx.sln -c Release        # 0 warnings, 0 errors
dotnet test StardewMAPI-nx.sln -c Release --no-build  # all test assemblies green (Patcher 59, Analyzer 55, ...)
```

### M1 Harmony semantics landed (branch `work/harmony-m1`) 

Status: **M1 semantics list implemented** in the Patcher/applier (and Analyzer rules kept consistent),
with synthetic fixtures + reflection execution; M2/M3/M4/M5 remain as listed below.

| Area | Files | Behaviour (Harmony 2.3.3 reference) |
|---|---|---|
| Conventional method names | `Scanning/HarmonyScanner.cs`, `Models/HarmonyPatchInfo.cs`, `Planning/HarmonyPlanBuilder.cs` | In a class with class-level Harmony attributes (`[HarmonyPatch]`), methods named exactly `Prefix`/`Postfix`/`Transpiler`/`Finalizer` are scanned as patches with the class-level target/priority/category and `hasRoleAttribute=false`/`discovery: "convention"`. Role selection follows `AttributePatch.GetPatchType` (fixed order Prefix, Postfix, Transpiler, Finalizer; name or role attribute wins in that order). `[HarmonyPatch(string)]` is always a method name (`HarmonyPatch(string methodName)`); only the two-string ctor sets a type name; priority merges as Harmony `HarmonyMethod.Merge` (max of class/method). |
| Pass-through postfix return | `Patching/MethodInjector.cs`, `Planning/HarmonyPatchRules.cs` | Non-void postfix whose return type equals its first parameter type: first parameter receives the current `__result`, the return value replaces it (`MethodPatcher.AddPostfixes`, `EmitCallParameter(allowFirsParamPassthrough: true)`). Void postfixes run before pass-through postfixes regardless of priority, each group in sorted order; pass-through is rejected on void targets or when the return type differs from the target's. |
| `__runOriginal` and prefix model | `Patching/MethodInjector.cs` | One bool local initialized true; bool prefix results are stored there; prefixes whose `PrefixAffectsOriginal` is true (bool return or `out`/byref/non-value-type parameter except `__instance`/`__originalMethod`/`__state`) are guarded and skipped once false; non-affecting prefixes still run; after all prefixes the original body is skipped when false; postfixes/finalizers still run and read `__runOriginal` (`MethodPatcher.AddPrefixes`/`CreateReplacement`). Result/state locals are default-initialized so the skip path returns a well-defined value. |
| `__args` | `Patching/MethodInjector.cs` | `object[]` local created at entry (boxed value types, deref byrefs, `out` params default-initialized), passed to patches declaring `object[] __args`; after each such patch call all target arguments are written back from the array into by-value/`ref`/`out` slots (`PrepareArgumentArray`/`RestoreArgumentArray`). |
| `__originalMethod`, `___N`, `[HarmonyArgument]`, `__instance` variants | `Patching/MethodInjector.cs`, `Patching/TypeCompat.cs` | `__originalMethod`: `ldtoken` + `MethodBase.GetMethodFromHandle`. `___N`: declared field at index N of the target's declaring type. `[HarmonyArgument]` on parameter/method/class (`GetArgumentIndex`): parameter attribute, then method `NewName`, then class `NewName`, then name. `__instance` on static targets emits `ldnull` (value-type `__instance` rejected); by-value struct `__instance` (`ldarg.0; ldobj T`), `object` boxes, struct `ref T` and class `ref T` (`ldarga 0`) supported; `object&` struct copy-back unsupported. |
| Per-class `__state` | `Patching/MethodInjector.cs`, `Patching/PatchApplier.cs` | One state local per patch declaring type (`MethodPatcher.cs:137-147`), shared by that class's prefix/postfix/finalizer; first `__state` declaration of the class (prefixes→postfixes→finalizers) defines the element type, other declarations in the same class must match exactly or that patch is `unsupported`; different classes are independent. |
| `[HarmonyBefore]`/`[HarmonyAfter]` + dependency graph sorter | `Scanning/HarmonyScanner.cs`, `Patching/HarmonyPatchSorter.cs`, `Patching/PatchApplier.cs`, `Planning/HarmonyPlanBuilder.cs`, `Patching/PatchApplicationReport.cs`, `Cli/Program.cs` | Attributes scanned on class/method (method overrides class; last wins), exported to plan `before`/`after`. Per-kind ordering ports `PatchSorter`: priority descending then `before`/`after` owner dependency graph with cycle culling; deterministic registration tie-break = source assembly/type/method. Owner = manifest UniqueID (`--mods-dir` / `PatchApplyOptions.ModsDirectory` / manifests next to mod assemblies) else assembly simple name. `apply --mods-dir` now also feeds the applier ordering. |
| Analyzer consistency | `Internal/HarmonyScanner.cs`, `Models/HarmonyPatchInfo.cs`, `Internal/ModScanSession.cs`, `Reporting/ModReportWriter.cs` | Convention-named methods are recognised in classes with class-level Harmony attributes; `HARMONY_NON_ATTRIBUTE_PATCH` is no longer emitted; pass-through postfix returns are accepted (`HARMONY_PATCH_RETURN_TYPE_UNSUPPORTED` no longer emitted for them); `__args`/`__runOriginal`/`__originalMethod` are in the supported argument set; report wording `patch(es)` instead of `attribute patch(es)`. |

Tests/evidence (host, 2026-12-23): new fixtures `FixtureM1Target`/`FixtureM1Mod`/`FixtureM1Mod2`
(`AFixtureM1Mod.dll`) + `M1SemanticsTests` (scan/apply classifications and plan fields, IL shape,
reflection execution of every M1 semantic), existing FixtureMod state fixtures restructured to
same-class per-class state (`StateSharedPatch`/`StateSkipPatch`/`StateConflictingPatch`/
`FinalizerStatePatch`), `TypeNameOnlyPrefixPatch` updated to the Harmony single-string method-name
semantics; Analyzer GateWarn/GateFail fixtures + tests updated. `dotnet build StardewMAPI-nx.sln -c
Release` 0 warnings/0 errors; Patcher tests 55/55; Analyzer tests 54/54 (full-suite result below).

Real pack (`Stardew Valley 2.0 by Bohan` Mods, 67 code assemblies): `stardewmapi-nx analyze`
**14 Green / 14 Amber / 39 Red / 0 Unknown** (was 13/11/43/0 after P0), errors 85 (was 340):
`HARMONY_NON_ATTRIBUTE_PATCH` 254→0, `HARMONY_PATCH_RETURN_TYPE_UNSUPPORTED` 1→0, remaining
`HARMONY_TRANSPILER_UNSUPPORTED` 41, `DYNAMIC_HARMONY_CALL` 32, `DYNAMIC_CODE` 6,
`UNSUPPORTED_PROCESS_START` 3, `HARMONY_FACADE_MEMBER_UNSUPPORTED` 1, `UNSUPPORTED_WIN32` 1,
`DYNAMIC_DLR_UNSUPPORTED` 1. Patcher CLI `plan` on pack mods: BinningSkill 5 patches (5
convention, 1 transpiler unsupported), EastScarp 8 (2 convention, 0 unsupported), Sword & Sorcery
121 (121 convention, 10 transpilers unsupported).

### What landed

| Area | Files | Notes |
|---|---|---|
| Transpiler host worker (net8.0 exe, `PackageReference Lib.Harmony 2.3.3` from the NuGet cache, MIT) | `src/StardewMAPI.Nx.TranspilerHost/{Program,TranspilerProtocol,TranspilerRunner,IlSerializer}.cs` | One process per target method; `TranspilerJobLoadContext` (custom ALC probing explicit dirs, mapping any `0Harmony`/`Lib.Harmony` request — 2.2.2.0, 2.3.3.0, … — to the real 2.3.3 in the default context, keeping TPA/platform assemblies in the default context); target and transpiler resolution by name + friendly parameter type names + metadata-token tie-break; chain invocation mirrors Harmony's `CodeTranspiler.GetResult` (parameters bound by type: `ILGenerator`, `MethodBase`, `IEnumerable<CodeInstruction>`-compatible; `null` return keeps the previous list; result materialized with a 50 000-instruction cap; exceptions carry stage/transpiler); serializer normalizes opcode value, operand kinds (`null`, `int32`, `int64`, `single`, `double`, `string`, `label`, `labels`, `local`, `arg`, `type`, `method`, `field`), labels, `ExceptionBlock` markers and locals; operands carry Cecil-style friendly type names + simple assembly hint, member module/token, parameter list and generic method arguments; dynamic methods (`DynamicMethod`/dynamic assembly/`CodeInstruction.CallClosure` captured closure), open generic operands and unsupported operand types are rejected with a reason. |
| Patcher host client | `src/StardewMAPI.Nx.Patcher/Patching/TranspilerHostClient.cs` (DTOs + process host) | `PatchApplyOptions.EnableTranspilers` (default **false**), `TranspilerHostPath`, `TranspilerTimeoutSeconds` (default 30). Spawns `dotnet <StardewMAPI.Nx.TranspilerHost.dll> --job … --result …` via `DOTNET_HOST_PATH`/`dotnet`, passes job/result JSON through a temp directory, kills the process tree on timeout, parses the result and returns structured diagnostics. Host path lookup: explicit option → `STARDEWMAPI_NX_TRANSPILER_HOST` → next to the Patcher assembly. Mod transpiler code never runs inside the Patcher process. |
| Cecil importer + operand resolver | `src/StardewMAPI.Nx.Patcher/Patching/{TranspilerIlImporter,CecilTypeResolver}.cs` | Opcode value → `OpCode`; short branches widened to long forms; operand translation with opcode `OperandType` validation; labels → `Instruction` (undefined/duplicate-owner labels rejected); new locals appended from operand type descriptors (unused index gaps filled with `System.Object`); arg slot 0 maps to `ThisParameter`; `ExceptionBlock` markers → `ExceptionHandler`s (multi-catch clauses share `TryEnd` at the first handler start; finally/fault `TryEnd` = own handler start; filter handler starts at the following `BeginCatchBlock`; empty/inverted ranges, missing catch types, unterminated blocks rejected; clauses ordered innermost-first, then `TryStart`, then source order — matching Roslyn); trailing `nop` anchor when a handler ends on the last instruction; the body is committed and checked with the shared `IlVerifier`, and **any failure restores the snapshot**. `CecilTypeResolver` resolves friendly type names (nested `/`, generic instantiations, arrays/byref/pointer), methods/fields on generic-instance types with signature substitution and generic method instances; module lookup uses known modules + the Patcher resolver (worker assembly hints; CoreLib/facades fall back to scanning known modules). |
| Shared IL verifier | new `src/StardewMAPI.Nx.CecilIl/` (`IlVerifier.cs` + `IlFormatting.cs` moved out of GamePatcher, `InternalsVisibleTo` GamePatcher/Patcher + tests); `StardewMAPI.Nx.GamePatcher.csproj` references it with a global `<Using>` | No behavior change in GamePatcher; Patcher uses it for transpiler output validation. |
| Patcher integration | `Patching/{PatchApplier,MethodInjector}.cs`, `Models/PatchApplicationReport.cs`, `Cli/Program.cs` | Opt-in `apply --transpilers` (also `--no-transpilers`, `--transpiler-host <dll>`, `--transpiler-timeout <seconds>`); default behavior unchanged (transpilers stay `unsupported` with the old message + a `--transpilers` hint). With the flag: up-front transpiler signature validation (static, non-generic, `IEnumerable<CodeInstruction>`-compatible return, parameters `IEnumerable<CodeInstruction>`-compatible/`ILGenerator`/`MethodBase`, assembly on disk); per target the sorted transpiler chain runs first in one worker job on the **on-disk** target assembly (Patcher invariant), the result is imported, then prefix/postfix/finalizer injection runs on the rewritten body (EH-aware path automatically when the imported body has handlers). Failure policy: worker error/timeout/import rejection → that target's transpilers are `unsupported` with a reason naming the stage/transpiler, the body is untouched and other kinds on the same target still apply (degraded mode); a later injection throw clears applied transpilers and fails the target context as before. Applied transpiler entries carry `TranspilerRun` diagnostics (host, hostPath, harmonyVersion, runtime, instructionsBefore/After, exceptionHandlers, newLocals, durationMs, steps); `HarmonyPlanBuilder.FromReport` / `--plan-out`/`--full-plan-out` mark applied transpilers `applied`, scan-only plans still mark them `unsupported`. |
| EH-aware injector (M1 slice) | `MethodInjector.EmitForExceptionHandlers`, `ValidateTargetForInjection`; `PatchApplier.TryFindTargetMethod` no longer rejects EH targets | Targets with existing exception handlers (9.9 % of game methods, 37.5 % of large ones) are now supported for prefix/postfix/finalizer injection: original `ret`s are rewritten **in place** (`stloc result; leave epilogue` without finalizers; `stloc result; postfix…; leave afterTry` with finalizers), postfixes run once at a single method-end epilogue outside all original regions (no finalizers) or inside one outer `try/catch System.Exception` wrapping the whole body including original handlers (finalizers; fresh `nop` as outer `TryStart`; defensive `leave afterTry` when the last original instruction can fall through; outer handler appended after existing handlers = Roslyn innermost-first order); prefix blocks stay at method entry before the first original instruction; branches/switch targets on the old first instruction are redirected to the prefix start only when not inside a protected region (or when `leave`) — prefix blocks keep branching to the original body; bool-prefix skip paths run postfixes exactly once; handlers with `HandlerEnd == null` are anchored at `afterTry`; `ValidateTargetForInjection` rejects only targets with a `ret` inside a finally/fault/filter region when postfix/finalizer return rewriting is needed (0 such methods in the measured game DLL). Non-EH targets keep the previous injectors unchanged. |

### Implementation finding that changes §3.2 (worker runtime)

The design said to re-verify the worker on net11. **Lib.Harmony 2.3.3 cannot run on .NET 9+**: since
.NET 9 `System.Reflection.Emit.LocalBuilder` is abstract, and MonoMod's `CecilILGenerator.DeclareLocal`
(used by `PatchProcessor.GetOriginalInstructions` for any method with locals) throws
`MemberAccessException: Cannot create an instance of System.Reflection.Emit.LocalBuilder because it is
an abstract class` (verified on .NET 11.0.1). The worker therefore targets **`net8.0`**
(`RollForward=LatestPatch`, runtime guard rejecting non-8.x runtimes) and is started by the net11
Patcher as `dotnet StardewMAPI.Nx.TranspilerHost.dll`; the .NET 8 runtime (8.0.31 present on this
machine) is a builder prerequisite. Assemblies loaded by the worker must be loadable on .NET 8: the
synthetic fixtures target net8.0, real mods (net472/netstandard2.0) and the game (net472) are
compatible. `PatchProcessor.CreateILGenerator(m)` + `GetOriginalInstructions(m, generator)` (instead of
the `out ILGenerator` overload, which returned null in a probe) are used.

### Tests and evidence (host)

New fixtures: `tests/StardewMAPI.Nx.Patcher.Tests/Fixtures/FixtureTargetTranspiler` +
`FixtureModTranspiler` (net8.0; 16 transpiler patches + 2 prefix/postfix: linear replacement,
`CodeMatcher` insert, `DefineLabel`+`DeclareLocal`+short branch+new `ret`, chained transpilers
(priority 600→300 with a `List<CodeInstruction>` parameter), try/finally preservation, `AccessTools`
helper call, `LoadField` static field operand, generic-instance operand (`List<int>.get_Count`
`callvirt`→`call`), null return, throwing transpiler + prefix on the same target (degraded mode), bad
parameter (Patcher validation), malformed block markers, undefined label, `DynamicMethod` captured
closure operand, env-gated hanging transpiler for the timeout kill test) and `FixtureEhTarget` +
`FixtureEhMod` (14 patches over try/catch, try/finally with loop, nested try/finally in try/catch,
returns inside try, two sequential try/finally, filter clause, bool-prefix skip path + postfix,
finalizer returning a replacement exception, bool prefix + postfix + void swallowing finalizer).
New tests: `TranspilerImporterTests` (7), `TranspilerTests` (7: default-off unchanged, applied/
unsupported outcomes + diagnostics, reflection execution of the patched assembly, CLI `--transpilers`
+ plan output, missing host path, option validation, timeout kill), `EhAwareInjectorTests` (3:
handler structure/order, reflection execution of every EH shape, report round-trip). Existing
`FixtureMod` tests were updated because `Probe.EhTarget` is now patched (37 applied / 3 skipped /
6 unsupported instead of 36/3/7).

```text
dotnet build StardewMAPI-nx.sln -c Debug                 # 0 warnings, 0 errors (~10 s)
dotnet test tests/StardewMAPI.Nx.Patcher.Tests -c Debug  # 51/51 passed (~24 s)
dotnet test StardewMAPI-nx.sln -c Debug --no-build       # 14/14 test assemblies green, 1417 passed, 0 failed
```

(In the full-solution run, 1417 tests passed across Xnb 70, Core 98, Analyzer 47, SwitchAssets 61,
NativeStubs 70, Packaging 29, ContentReaders 64, ModContent 312, Gui.Core 182, GamePatcher 179,
Proxies 53, Baking 78, Cli 123 and Patcher 51. On Windows checkouts with `core.autocrlf=true` some
pre-existing generator tests that assert `\n` in generated source fail because the generator's
verbatim string literals pick up CRLF; this is a checkout line-ending artifact, not related to this
change — the worktree used LF sources like main.)

### Not implemented yet (vs design milestones) and limitations

- **M0 remaining**: no Harmony dependency-graph issues remain (the `[HarmonyBefore]`/`[HarmonyAfter]`
  scan and `PatchSorter` port landed on `work/harmony-m1`); plan export from report / manifest owner
  mapping / `/`→`+` normalization were already in the branch base.
- **M1 semantics remaining**: the M1 list from the previous slice (`__state` per class, `__instance`
  on static targets → `null`, by-value struct `__instance`, conventional method names,
  `[HarmonyPatch(string)]`, pass-through postfix return, `__args`/`__runOriginal`/`__originalMethod`/
  `___N`/`[HarmonyArgument]`) landed on `work/harmony-m1`. Not covered: `object&` struct
  `__instance` box copy-back, `__resultRef`/byref target returns, `__result` typed `object` boxing
  for value-type targets, `argumentVariations`; EH handler tables of good order are preserved and a
  new outer finalizer handler is appended; pre-existing out-of-order handler tables are not
  re-sorted. The EH-aware injector is covered by synthetic fixtures + reflection execution on .NET;
  Mono AOT acceptance (nested/filter handler tables on device/NeXium) is not yet measured.
- **M2 remaining**: `stage_bake.sh` / `scripts/README.md` wiring (build or locate
  `StardewMAPI.Nx.TranspilerHost.dll` + `0Harmony.dll`, pass `--transpilers`, bake the report-derived
  plan — `--plan-out` already exists); `IlVerifier` is run on transpiler imports but not on the
  injected EH result in Patcher; no real-game-IL smoke run in this slice (tests use synthetic
  fixtures); one worker process per target group (no batching/parallelism); PDBs are not rewritten.
- **M3 (not started)**: the `0Harmony` facade has no `CodeInstruction`/`CodeMatcher`/`Transpilers`/
  `Code`/`ExceptionBlock` surface and no `0Harmony` 2.3.x→2.2.2.0 reference retarget. A baked
  transpiler mod still contains its transpiler method body referencing those types, so **link/AOT of
  transpiler mods fails until M3 lands** even though the transpiler ran at build time.
- **M4 remaining (dynamic site evaluation landed on `work/dynamic-harmony-m4`)**: static site
  resolution for `Harmony.Patch` and simple `PatchProcessor` chains is implemented (see the M4
  section above). Not covered: attribute class reachability/categories/conditional registration,
  `[HarmonyTargetMethod(s)]`/`[HarmonyPrepare]`/`[HarmonyPatchAll]`, `MethodType.Enumerator`/`Async`,
  `Harmony.ReversePatch`/`PatchClassProcessor` application, and dynamic transpilers beyond routing
  the resolved entry to the existing `--transpilers` host path. The evaluator rejects loops over
  runtime types (`GetTypes()`), runtime string arguments, branch-merged values, `this.GetType()` on
  public non-sealed types, unknown fields/collections and missing/ambiguous patch methods instead
  of guessing.
- **M5 (not started)**: Analyzer gates (`HARMONY_TRANSPILER_UNSUPPORTED`, `DYNAMIC_HARMONY_CALL`,
  instance-patch message, new transpiler-host warnings), user docs in scripts/README, real-mod
  validation (no Harmony-using real mod in the repo), AOT/link-budget measurement, hardware run.
- **Slice limits**: untrusted build-time code runs in a separate worker process with a per-target
  timeout, output cap and no OS sandbox (same trust as MSBuild tasks; `--transpilers` is opt-in);
  worker static state is fresh (transpilers depending on initialized game/mod state fail visibly);
  operand kinds `calli`/`CallSite`, dynamic methods, open generic operands and generic-parameter
  type operands are rejected; probe directories are the target dirs, mod dirs, Patcher base dir and
  worker dir (other assemblies fail resolution with a clear diagnostic); the worker needs the .NET 8
  runtime on the builder; the Patcher pre-validates transpiler signatures, so the worker's own
  parameter-binding diagnostics only appear for gaps in that validation; `HarmonyPlanBuilder.FromScan`
  still reports transpilers `unsupported` (scan-only runs cannot claim them applied).

---

## 0. TL;DR

1. **How the no-JIT runtime applies patches today (verified).** It does not. `EmbeddedEntry.Run`
   only loads the plan (`IBakedHarmonyPlanProvider.HarmonyPlanJson` → `HarmonyPlanRegistry.LoadFromJson`,
   `EmbeddedEntry.cs:27-28`) and wires the `0Harmony` bridge (`:31`). The Patcher bakes all IL
   edits offline as **direct static `call`s** inside the target method body
   (`MethodInjector.cs:552-553`, `:585-586`, `:601-602`, `:633-634`); no delegates and no
   runtime detours exist. At runtime the stub facade only confirms/logs plan outcomes
   (`HarmonyRuntimePatcher.cs:34-48`, `:57-63`). Everything below keeps that model: transpilers,
   dynamic patches and EH targets are all **resolved and baked at build time**; the plan JSON
   exists for runtime diagnostics (`AlreadyApplied`/`Skipped`/`Unsupported`/`NotPlanned`).
2. **Transpilers are feasible under full AOT only by executing them at build time on the host**
   (option a). Runtime emulation (b) is impossible without an IL interpreter/JIT; a
   pattern-matching subset (c) is not a general solution. The recommended implementation is an
   out-of-process worker using **real Harmony 2.3.3** on the builder (.NET 11 worker process,
   `0Harmony` 2.3.3 redirected for mods compiled against 2.2.2.0/2.3.3.0), fed the target
   method's original IL via `PatchProcessor.GetOriginalInstructions(MethodBase, out ILGenerator)`,
   then converting the returned `List<CodeInstruction>` back to Cecil IL (opcodes, tokens,
   labels, locals, `ExceptionBlock`s). A probe on this machine already ran real `CodeMatcher`/
   `ILGenerator` transpilers against a fixture method with a `finally` region, including a mod
   compiled against real Harmony 2.2.2 redirected to 2.3.3, and read real game methods
   (`GameLocation::draw`, `Game1::_update`, …) with real Harmony on .NET 8 (§3, §7).
3. **"Instance patches" are not a Harmony 2.x feature.** Both real Harmony 2.2.2 and 2.3.3
   throw `ArgumentException("Patch method … must be static")` for non-static
   prefix/postfix/transpiler/finalizer methods (`AttributePatch.cs:39` in 2.2.2, `:38` in 2.3.3;
   probe confirmed). The Patcher's rejection is correct; what is wrong is the reason text and
   README ("Harmony instantiates non-static patch classes"), and the Analyzer message. There is
   no per-object-instance detour in Harmony; per-instance behavior is expressed with `__instance`
   inside a method-level patch. Real instance-related gaps to fix are: `__instance` on a static
   target must pass `null` instead of being rejected (`MethodPatcher.cs:604-608`), `__state` is
   per patch *class* in Harmony (`MethodPatcher.cs:172`) but one shared local in the Patcher,
   and `[HarmonyTargetMethod]`/`[HarmonyTargetMethods]`/`[HarmonyPatchAll]` are ignored.
4. **EH targets are common and currently all rejected.** In the installed desktop
   `Stardew Valley.dll` 1.6.15.24356 (6,268,416 B, SHA-256 `7f1e5b8e…`), **1,749 of 17,741
   methods with IL (9.9 %)** have exception handlers, **388 of 1,035 methods with ≥200
   instructions (37.5 %)**, and the heavily patched `Game1::_update`, `Game1::drawHUD`,
   `GameLocation::draw`, `Farmer::draw`, `InventoryPage::draw`, `ShopMenu::draw` all have
   `finally` regions (from `foreach`). Zero methods in the whole assembly contain a `ret` inside
   a protected region, which makes an EH-aware epilogue rewrite practical (`PatchApplier.cs:614-619`
   is the blanket rejection; `MethodInjector.EmitWithFinalizers` already adds a catch handler
   when no existing EH exists).
5. **Fix the plan contract before adding capabilities.** Today `stage_bake.sh` embeds the
   *scan-only* `patch-plan.json` in the baked catalog even after `Patcher apply` ran
   (`stage_bake.sh:1436`, `:1549-1550`, `:1613-1619`, `:1683`): every supported patch is
   recorded with status `skipped` (`HarmonyPlanBuilder.ClassifyScanOnly`, `:89-105`), `Owner` is
   the assembly simple name (`:114-119`, CLI has no `--mods-dir`/UniqueID resolver), and nested
   target types use Cecil `/` while the facade's reflection target string uses `+`
   (`HarmonyRuntimePatcher.cs:90-110`). Runtime checks therefore report `NotPlanned`/`Skipped`
   even for patches that were actually applied. These cheap fixes (owner = manifest UniqueID /
   resolved Harmony ID, export plan from the apply report, reflection-compatible type names,
   `[HarmonyBefore]`/`[HarmonyAfter]`) should land first (M0).
6. **Dynamic / programmatic Harmony (`harmony.Patch(...)`, `PatchProcessor`) matters at least as
   much as transpilers.** The Stardew wiki explicitly recommends the code API over
   `[HarmonyPatch]`+`PatchAll`, and real open-source mods use manual
   `harmony.Patch(AccessTools.Method(...), transpiler: new HarmonyMethod(...))` in `Entry`.
   The Patcher only records a "dynamic call" diagnostic and does not even detect
   `PatchProcessor.Add*`/`Patch`; the runtime facade does route `Patch`/`PatchProcessor` to
   `HarmonyPlanRegistry`, but every such patch is missing from the plan unless baked offline.
   Design: a static constant/site evaluator over the call site IL that produces normal
   offline patch entries (`discovery: "manual:…"`), plus attribute reachability/category rules.
7. **Facade needs transpiler type surface for link, not for execution.** A baked transpiler mod
   still contains its transpiler method body and helper methods referencing
   `HarmonyLib.CodeInstruction`/`CodeMatcher`/`Transpilers`; mod assemblies are full AOT roots,
   so link/AOT-compile fails until the stub `0Harmony` exposes a reflection-emit-free API
   surface for those types (bodies may throw `NotSupportedException`; they are never called at
   runtime). If mods reference `0Harmony 2.3.3.0`, a Cecil reference-retarget pass to the
   2.2.2.0 facade is needed (the host redirect probe does not help under static linking).
8. **Ordering and rough effort** (one engineer/agent; see §6.5): M0 contract fixes 1–2 d →
   M1 EH-aware injector + semantics fixes 2–4 d → M2 transpiler host worker + Cecil
   back-conversion 4–7 d → M3 facade transpiler surface + version retarget 3–5 d → M4 dynamic
   patch site resolver + attribute completeness 4–7 d → M5 Analyzer gates/docs/real-mod
   validation 1–3 d. Total ≈ 15–25 engineer-days. M2/M3 and M4 are mostly parallelizable on
   non-overlapping files.

---

## 1. What exists today (as-is mechanism and real-Harmony baseline)

### 1.1 Offline Patcher pipeline (`src/StardewMAPI.Nx.Patcher`, net11.0 + Mono.Cecil 0.11.6)

| Stage | What it actually does | Evidence |
|---|---|---|
| Scan attributes | By full attribute name: `[HarmonyPatch]` ctors (type/typeName/method/MethodType/argumentTypes), `[HarmonyPrefix/Postfix/Transpiler/Finalizer]`, `[HarmonyPatchCategory]`, `[HarmonyPriority]`. A method is a patch only if a role **attribute** is present; conventional names (`Prefix`, `Postfix`, …) are not recognized. `[HarmonyBefore]`/`[HarmonyAfter]`, `[HarmonyArgument]`, `[HarmonyPrepare]`, `[HarmonyCleanup]`, `[HarmonyTargetMethod(s)]`, `[HarmonyPatchAll]`, `[HarmonyReversePatch]` are not read. `argumentVariations` is ignored with a warning. | `Scanning/HarmonyScanner.cs:39-45`, `:299-311`, `:351-478`, `:515-525`, `:644-671` |
| Scan dynamic calls | Only `call`/`callvirt` on `HarmonyLib.Harmony` whose name is one of `Patch, PatchAll, PatchAllUncategorized, PatchCategory, Unpatch, UnpatchAll, UnpatchCategory`; recorded with offset, nearest `ldstr`/`ldtoken` hint (≤16 instructions back), `Supported=false`. `PatchProcessor.Add*`/`Patch`, `CreateProcessor`, `CreateClassProcessor`, `PatchClassProcessor.Patch`, `Harmony.ReversePatch`, `UnpatchSelf` are **not detected at all**. | `HarmonyScanner.cs:47-56`, `:204-286` |
| Resolve + apply | Static prefix/postfix/finalizer only. Transpilers are rejected in `ValidatePatchMethodBasic`; non-static patch methods and generic patch methods/types are rejected; returns checked (prefix `void`/`bool`, postfix `void`, finalizer `void`/`Exception`); target types with generic parameters, byref/pointer returns, or **any existing exception handler** are rejected; target generic methods/types rejected; target resolution walks base types only within the same module. | `Patching/PatchApplier.cs:15-22`, `:305-361`, `:575-623`, `:646-660`; `Patching/MethodInjector.cs:39-250` |
| Emit | Direct `call` to the static patch method, inserted inline. `__state` = **one** local for the whole target (first prefix / first consumer defines the type); `__instance`, `__result`, `__exception`, `___field` (by name only), `__0..` and original parameter names by value/`ref`/`out`; unknown `__*` names rejected (`__args`, `__runOriginal`, `__originalMethod`, `__resultRef`). Without finalizers: prefix blocks prepended at index 0, postfix blocks inserted before each `ret` (branches to `ret` redirected). With finalizers: whole body wrapped in one `try`/`catch System.Exception`, rets become `leave afterTry`, finalizers run after the catch on the merged path. | `MethodInjector.cs:154-249`, `:286-321`, `:328-390`, `:399-519`, `:537-647`, `:719-737` |
| Ordering | Per target: priority descending, then source assembly/type/method ordinal, then kind. `before`/`after` are not scanned and never emitted. | `PatchApplier.cs:729-858`; `Planning/HarmonyPlanBuilder.cs:107-133` |
| Plan export | `FromScan` marks transpilers, instance patch methods and bad return types `Unsupported`, everything else `Skipped` (never `Applied`); `FromReport` derives `Applied`/`Skipped`/`Unsupported` and resolved target signatures. `modId`/`owner` = optional resolver result else source assembly simple name. Target strings are built from Cecil full names (`/` for nested types). Dynamic calls go to `HarmonyPatchPlan.DynamicCalls` (only in `--full-json`, never in the registry array). | `HarmonyPlanBuilder.cs:21-105`, `:107-144`, `:178-179`; `Models/HarmonyPlanModels.cs:36-123` |
| CLI | `scan`, `plan` (scan-only), `apply` (writes report; no plan output). No `--mods-dir`, no manifest UniqueID mapping, no `FromReport` export, no transpiler host. | `Cli/Program.cs:19-48`; tests `PatcherCliTests.cs:54-88` (expects 46 entries: 3 unsupported, 43 skipped) |
| Bake wiring | `stage_bake.sh` runs `Patcher plan <mods> --json patch-plan.json --full-json …`; if the scan plan has ≥1 supported non-dynamic entry (`prefix`/`postfix`/`finalizer`, status ≠ unsupported) it copies the game managed set and runs `Patcher apply --report patch-application-report.json`; it then passes the **scan-only** `patch-plan.json` to Baking (`generate --patch-plan`). `PLAN_APPLIED` from a scan plan is always 0; applied patches are reported as `skipped` in the embedded plan. Transpilers keep `PLAN_SUPPORTED = 0` and are never applied. | `scripts/stage_bake.sh:1436`, `:1542-1596`, `:1610-1672`, `:1677-1685`; `docs/research/mod-bake-stage.md:67`; `scripts/README.md` line 16 |

### 1.2 Runtime side: stub `0Harmony` facade + `HarmonyPlanRegistry` + `EmbeddedEntry`

- `EmbeddedEntry.Run(host, catalog)` (`external/Switch-Smapi/upstream/SMAPI/src/SMAPI/Hosting/EmbeddedEntry.cs:15-34`)
  applies the host, sets the plan diagnostic sink, calls `RegisterInterfaceProxies()`, loads
  `IBakedHarmonyPlanProvider.HarmonyPlanJson` with `HarmonyPlanRegistry.LoadFromJson`, calls
  `HarmonyRuntimeIntegration.ConfigureBridge(host.LogSink)`, then `SCore.RunEmbedded`.
- `HarmonyPlanRegistry` (`Hosting/HarmonyPlanRegistry.cs`) indexes entries by
  `(EffectiveOwner, Target, Kind)`. `TryGetEntry` (`:255-300`) requires **exact, case-sensitive
  target**, owner exact match unless owner is empty, and `patchMethod` exact match preferred,
  then `EndsWith` suffix, then **falls back to `matches[0]`**; with no `patchMethod` it prefers
  an `Applied` entry. `CheckRuntimePatch` (`:308-320`) maps `Status` →
  `AlreadyApplied`/`Skipped`/`Unsupported`/`NotPlanned`. `LoadFromJson` (`:215-235`) uses
  Json.NET `List<HarmonyPatchPlanEntry>` + `StringEnumConverter`; unknown JSON fields are
  ignored.
- Facade (pinned `c3eaa12`):
  - `Harmony.PatchAll()`/`PatchAll(Assembly)`/`PatchCategory`/`PatchAllUncategorized` discover
    patch classes with reflection and route every request through the bridge
    (`0Harmony/Harmony.cs:37-96`, `HarmonyRuntimePatcher.cs:232-313`).
  - `Harmony.Patch(original, prefix, postfix, transpiler, finalizer)` builds a `PatchProcessor`
    and `Patch()` checks each collected patch via `HandleManualPatch`
    (`Harmony.cs:130-138`; `PatchTypes.cs:284-296`; `HarmonyRuntimePatcher.cs:57-63`).
  - `HarmonyRuntimeBridge.CheckPatch(owner, target, kind, patchMethod)` returns the registry
    outcome; `HarmonyRuntimeBridge` (`HarmonyRuntimeBridge.cs:93-135`) is wired by
    `HarmonyRuntimeIntegration.ConfigureBridge` (`HarmonyRuntimeIntegration.cs:56-95`, `:123-129`).
  - Target string = `Namespace.Type::Method(ParamType1,…)` built from reflection
    `declaringType.FullName` (`+` nested) and `ParameterType.FullName`; patch method =
    `Declaring.Type:Method` (`HarmonyRuntimePatcher.cs:90-110`). Kind strings are lowercase
    `prefix`/`postfix`/`transpiler`/`finalizer`.
  - No patch is ever applied at runtime; outcomes only change log text
    (`HarmonyRuntimePatcher.cs:34-48`).
  - Missing types/APIs (`harmony-stub-facade.md` §5 table lines 166-181): `CodeInstruction`,
    `CodeMatcher`, `Transpilers`, `Code`, `CodeMatch`, `CodeInstructionExtensions`, `Code`,
    `SymbolExtensions`, `ExceptionBlock`, `ExceptionBlockType`, `HarmonyException.GetInstructions*`,
    `AccessTools.FieldRefAccess`/`MethodDelegate`/`MakeDeepCopy`, `PatchProcessor.CreateILGenerator`/
    `GetOriginalInstructions`/`GetCurrentInstructions`/`ReadMethodBody`, reverse patching (no-op).
  - Facade identity is `0Harmony, Version=2.2.2.0`; mods compiled against Lib.Harmony 2.3.3
    reference `0Harmony, Version=2.3.3.0` and need a redirect/retarget
    (`harmony-stub-facade.md:189`; host redirect probe §7.2).
- Trimming note: ILLink descriptor now keeps `HarmonyPlanRegistry`, `HarmonyPatchPlanEntry`, enums
  (`aot-runtime-hazards.md:604-628`, `:690`, `:714`; `scripts/aot-trim/mod-extras-roots.xml`), so
  the plan bridge survives the extras trim; the facade itself is only kept when a mod root references
  `0Harmony`.

### 1.3 Real Harmony baseline (2.2.2 bundled + 2.3.3 NuGet, decompiled and probed)

Decompiled sources used for line references (scratch, from the actual binaries):
`C:\Users\DreadLord\AppData\Local\Temp\opencode\harmony-real-src\HarmonyLib` (real bundled
`external/Switch-Smapi/upstream/SMAPI/build/0Harmony.dll`, `0Harmony, Version=2.2.2.0`,
241,152 B, refs `MonoMod.Common 22.6.3.1` + `Mono.Cecil 0.11.4.0` + `System.Text.Json 5.0.0.0`) and
`…\harmony233-src\HarmonyLib` (`Lib.Harmony 2.3.3` net8.0 `0Harmony.dll`,
`0Harmony, Version=2.3.3.0`, self-contained apart from BCL + `System.Text.Json 8.0.0`).

| Semantic | Real Harmony 2.2.2 / 2.3.3 | Source |
|---|---|---|
| Patch methods | Prefix/postfix/transpiler/finalizer **must be static**; non-static throws `ArgumentException("Patch method … must be static")`. Patch classes may be static or not, public or private. `[HarmonyPrepare]`/`[HarmonyCleanup]`/`[HarmonyTargetMethod(s)]` are also invoked statically (`Invoke(null, …)`). | 2.2.2 `AttributePatch.cs:36-40`; 2.3.3 `AttributePatch.cs:35-39`; `PatchClassProcessor.cs:300`, `:342` (2.2.2) |
| Manual patch with a Delegate | `new HarmonyMethod(Delegate)` stores `Delegate.Method` only (target is discarded), so an instance delegate does not produce a working instance patch. | 2.3.3 `HarmonyMethod.cs:80-83` |
| Patch roles | Attribute `[HarmonyPrefix/Postfix/Transpiler/Finalizer]` **or** method name exactly `Prefix`/`Postfix`/`Transpiler`/`Finalizer` (ReversePatch only by attribute/name; `GetPatchType` checks name or `HarmonyLib.Harmony<Type>` attribute). | `AttributePatch.cs:19-25`, `:56-78` (2.2.2) |
| `PatchAll` / categories | `PatchAll(assembly)` patches every class processor regardless of category; `PatchAllUncategorized(assembly)` only classes with empty category; `PatchCategory(assembly, cat)` only classes with matching category. | 2.3.3 `Harmony.cs:70-152`; 2.2.2 `Harmony.cs` |
| Target resolution | Attribute targets use `AccessTools.DeclaredMethod`/`DeclaredProperty.GetGetMethod/GetSetMethod`/`DeclaredConstructor` (declared on the named type only; `MethodType.Enumerator` → `AccessTools.EnumeratorMoveNext` reads the state-machine attribute/IL). `[HarmonyTargetMethods]` and `[HarmonyPatchAll]` replace attribute targets. | `PatchTools.cs:50-100` (2.2.2); `HarmonyMethod.cs` `GetOriginalMethod`; `PatchClassProcessor.cs:214-250` |
| `[HarmonyPrepare]` | Runs per class/per target; returning `false` skips applying the class's patches for that target. | `PatchClassProcessor.cs:82`, `:187` (2.2.2) |
| Ordering | `PatchSorter`: priority (`PriorityComparer`, higher first) then `before`/`after` owner dependency graph (`node.AddBeforeDependency`/`AddAfterDependency`), ties by index; cycles are culled from the least important patch. | `PatchSorter.cs:29-36`, `:133-134`, `:170`, `:199`; `PatchInfoSerialization.cs:103` |
| `__state` | One local **per patch declaring type** (`privateVars[fix.DeclaringType.AssemblyQualifiedName]`), shared by that class's prefix/postfix/finalizer. | `MethodPatcher.cs:164-172` (2.2.2); 2.3.3 `:137-144` |
| `EmitCallParameter` | `__instance`: `ldnull` for static targets, `ldarg.0`/`ldobj`/`ldarga` for instance/struct targets; `__originalMethod` (`ldtoken` + `GetMethodFromHandle`), `__runOriginal` (bool local), `__args` (`object[]` local, restored after calls), `___field`/`___N` index form, `__state`, `__result` (by value/`ref`, `ref object` boxes), `__exception` (finalizers only), 2.3.3 `__resultRef` for by-ref returns. | `MethodPatcher.cs:569-720` (2.2.2); 2.3.3 `:705-722` |
| Return conventions | Prefix `void`/`bool`; postfix `void` or a pass-through value (return type must equal first parameter type, first parameter removed from binding); finalizer `void`/`Exception`; non-void finalizer return replaces `__exception`. | `MethodPatcher.cs:885-970`, `:972-1050` (2.2.2) |
| Transpiler engine | `MethodCopier` → `MethodBodyReader` reads IL into `ILInstruction`s; `CodeTranspiler.GetResult` converts to `List<CodeInstruction>` (labels defined on an `ILGenerator` from `DynamicMethodDefinition`), calls each transpiler with parameters matched by type (`ILGenerator`, `MethodBase`, any `IEnumerable<CodeInstruction>`/`List<CodeInstruction>`), chains outputs; **if a transpiler returns `null`, the previous instruction list is kept**; exceptions propagate. Short jumps are replaced with long forms before emission. | `CodeTranspiler.cs:266-330`; `MethodBodyReader.cs:253-400` |
| `ExceptionBlock` | `CodeInstruction.blocks` list of `ExceptionBlock { blockType: BeginExceptionBlock / BeginCatchBlock / BeginExceptFilterBlock / BeginFaultBlock / BeginFinallyBlock / EndExceptionBlock, catchType }`. `ParseExceptions` puts `BeginExceptionBlock` on the first try instruction, `EndExceptionBlock` on the **last** instruction of the handler, and the handler-begin block on the handler start instruction. | `ExceptionBlock.cs`, `ExceptionBlockType.cs`, `MethodBodyReader.cs:226-251`; `Emitter.cs` `MarkBlockBefore/After` |
| Transpiler APIs | 2.2.2/2.3.3: `CodeInstruction` (+ static `Call(Type|string|Expression)`, `CallClosure<T>`, `LoadField/StoreField/LoadLocal/StoreLocal/LoadArgument/StoreArgument`, `Clone`), `CodeMatcher` (60/62 public members), `CodeInstructionExtensions` (30/32 public static), `Transpilers.MethodReplacer/Manipulator/DebugLogger`, `Code` static factory, `CodeMatch`; 2.3.3 adds `CodeInstructionsExtensions`, `RefResult`, `AccessToolsExtensions`. There is **no `EmitDelegate`** in 2.2.2 or 2.3.3. `CodeInstruction.CallClosure` with a captured closure emits a `DynamicMethodDefinition` and returns `OpCodes.Call` to the generated `DynamicMethod`. | `CodeInstruction.cs:152-200`; `Transpilers.cs`; `CodeMatcher.cs` |

Host probes (details §7) confirmed that all of this works on a normal desktop .NET 8/11 host.

---

## 2. Gap audit

### 2.1 Facade surface vs real Harmony 2.2.2/2.3.3

Legend: **behavioral** = changes what a mod does at runtime; **diagnostic** = only wrong
diagnostics/plan checks; **link** = mod cannot bind/AOT-compile without the type.

| # | Area | State in stub facade (`c3eaa12`) | Real Harmony / impact | Kind |
|---|---|---|---|---|
| F1 | `CodeInstruction`, `ExceptionBlock`, `ExceptionBlockType`, `CodeMatcher`, `CodeMatch`, `Code`, `Transpilers`, `CodeInstructionExtensions`, `CollectionExtensions`, `MethodBaseExtensions`, `SymbolExtensions`, 2.3.3 `CodeInstructionsExtensions` | Absent (`harmony-stub-facade.md:168`, §8 item 1) | Transpiler mods reference these types in method signatures/bodies and helper classes; mod assemblies are full AOT roots, so link/AOT fails. | **link** |
| F2 | `HarmonyException.GetInstructions*`, `GetErrorOffset/Index` | Absent (`harmony-stub-facade.md:169`) | Only used when Harmony reports a transpiler failure; rare. | link |
| F3 | `AccessTools.FieldRefAccess`/`StructFieldRefAccess`/`StaticFieldRefAccess`, `AccessTools.MethodDelegate`, `HarmonyDelegate<T>`, `MakeDeepCopy` | Absent (`:170-172`) | Some mods use `FieldRefAccess`/`MethodDelegate` in non-patch code or helper libraries (dynamic methods on desktop). Runtime fails to bind. | **behavioral/link** |
| F4 | `PatchProcessor.CreateILGenerator`/`GetOriginalInstructions`/`GetCurrentInstructions`/`ReadMethodBody`; `ReversePatch`/`ReversePatcher`/`[HarmonyReversePatch]` | Absent / no-op + diagnostic (`:173-174`) | Mods using reverse patches to call original code (common companion to transpilers) break. | behavioral |
| F5 | `PatchAll` attribute discovery | Discovers by attributes (class must have Harmony attributes), ignores `[HarmonyPrepare]`/`[HarmonyCleanup]`/`[HarmonyTargetMethod(s)]`/`[HarmonyPatchAll]`, `PatchAll` includes categorized classes, `PatchCategory`/`Uncategorized` filter (`HarmonyRuntimePatcher.cs:232-313`) | Only diagnostics/outcome matching are affected (no runtime detour either way). Target string for `[HarmonyTargetMethod]` classes is wrong → `NotPlanned`. | diagnostic |
| F6 | `GetPatchInfo`, `GetPatchedMethods`, `GetAllPatchedMethods`, `HasAnyPatches` | Empty (except `HasAnyPatches` bridge), `Harmony.cs:218-245`, `PatchTypes.cs:321-331` | Some mods query other patches to detect conflicts; Harmony summary uses registry directly. Optional plan-backed query. | behavioral (minor) |
| F7 | `Harmony.Patch`/`PatchProcessor.Patch()` return values | Returns `original`/non-null even when outcome is `NotPlanned`/`Unsupported`; diagnostics only | Matches Harmony's success shape; mods cannot detect failure. Keep; document. | diagnostic |
| F8 | `0Harmony` version identity | Facade 2.2.2.0; 2.3.x-compiled mods reference 2.3.3.0 | Strict binding fails without redirect/retarget (`harmony-stub-facade.md:189`). ALC redirect verified on host probe, but static AOT linking needs a Cecil reference rewrite to 2.2.2.0 (or a facade/version strategy). | **link** |
| F9 | Harmony 1.x (`HarmonyInstance`), `[HarmonyDelegate]` execution, patch factories | Not implemented | Out of scope (Harmony 3 docs describe factories; 2.2.2/2.3.3 decompiled code has none). | — |

### 2.2 Offline Patcher gaps vs real Harmony

| # | Gap | Evidence | Impact | Milestone |
|---|---|---|---|---|
| P1 | **Transpilers rejected** (`unsupported` in plan, never applied; `PLAN_SUPPORTED=0` in `stage_bake.sh`) | `PatchApplier.cs:312-317`; `HarmonyPlanBuilder.cs:93-94`; probe/tests `PatchApplierTests.cs:433` | Any mod with a transpiler is effectively un-bakeable (Red in Analyzer: `HARMONY_TRANSPILER_UNSUPPORTED`, `ModScanSession.cs:1144-1153`). | M2–M3 |
| P2 | **Targets with any existing exception handler rejected** | `PatchApplier.cs:614-619` | Blocks 9.9 % of game methods, 37.5 % of big methods, including `Game1::_update`, `GameLocation::draw`, `Farmer::draw`, `ShopMenu::draw`, `InventoryPage::draw` (all `finally`). | M1 |
| P3 | **Programmatic/manual patches not baked** | Scanner records only 7 `Harmony.*` names (`HarmonyScanner.cs:47-56`, `:204-254`); `HarmonyPlanBuilder.ToDynamicCall` emits them only as `dynamicCalls` with status unsupported; `PatchProcessor.Add*`/`Patch`, `CreateProcessor`, `CreateClassProcessor`, `PatchClassProcessor.Patch`, `Harmony.ReversePatch` are not even detected. Analyzer flags any `Patch` call as Error (`DYNAMIC_HARMONY_CALL`, `ModScanSession.cs:721-734`). | Every `harmony.Patch(original, prefix/postfix/transpiler/finalizer: new HarmonyMethod(...))` call is silently absent from the baked IL. This is the pattern recommended by the Stardew wiki. | M4 |
| P4 | **"Instance patch methods" rejected** with wrong reason | `PatchApplier.cs:319-323`; README lines 190-193; Analyzer `HARMONY_INSTANCE_PATCH_UNSUPPORTED` (`ModScanSession.cs:1166-1174`) | Behavior matches real Harmony (which throws), but the message/README claim Harmony instantiates non-static patch classes (false). Should be a hard error citing Harmony's static requirement; not an "unsupported feature". | M0/M1 |
| P5 | **Attribute reachability & categories ignored** | Patcher applies every `[HarmonyPatch]` class regardless of whether any `PatchAll`/`PatchCategory`/`PatchAllUncategorized`/`PatchClassProcessor` call exists or which category it selects; conditional registration not flagged. | Wrong patches applied (e.g., canceled/disabled categories), or attribute classes never registered by the mod get applied. | M4 |
| P6 | **`[HarmonyTargetMethod]`/`[HarmonyTargetMethods]`/`[HarmonyPatchAll]` ignored** | `HarmonyScanner.cs` never reads them; `PatchApplier` resolves from `[HarmonyPatch]` attrs (`:476-624`) | Wrong target (or skipped) for classes whose target is computed by a target-method method; common in framework mods patching multiple overloads. | M4 |
| P7 | **`[HarmonyPrepare]`/`[HarmonyCleanup]` ignored** | Not scanned | Harmony skips patches when `Prepare` returns false; offline applies them unconditionally. | M4 |
| P8 | **`[HarmonyBefore]`/`[HarmonyAfter]` not scanned; plan `before`/`after` always empty; ordering lacks dependency graph** | `HarmonyScanner.cs:644-671`; `PatchApplier.cs:829-858`; `HarmonyPlanBuilder.cs:107-133`; Harmony `PatchSorter.cs:133-134`, `:199` | Cross-mod ordering diverges; `PatchSorter` tie-break/cycle handling missing. | M0/M1 |
| P9 | **Conventional method names not recognized** | Patcher requires role attributes (`HarmonyScanner.cs:299-311`); real Harmony and the facade accept methods named `Prefix`/`Postfix`/`Transpiler`/`Finalizer` (`AttributePatch.cs:56-78`; facade `HarmonyRuntimePatcher.cs:336-343`); Analyzer currently raises `HARMONY_NON_ATTRIBUTE_PATCH` Error (`ModScanSession.cs:1134-1142`). | Mods using convention are silently skipped offline; Analyzer wrongly blocks what Harmony supports. | M1/M4 |
| P10 | **`[HarmonyPatch(string)]` parsing diverges** | Patcher treats a single dotted/`+`/`,`/`` ` `` string as a type name (`HarmonyScanner.cs:394-440`, `:638-642`); real Harmony `HarmonyPatch(string methodName)` always sets `methodName`, and `(string typeName, string methodName)` is the only string-type form (`HarmonyPatch.cs` ctors in decompile). Fixture `TypeNameOnlyPrefixPatch` (`FixtureMod/Patches.cs:84-89`) encodes the divergent behavior. | Explicit-interface implementation method names (contain `.`) combined with class-level declaring type get mis-targeted as a type name. | M1 |
| P11 | **Unsupported patch arguments/returns** | Patcher supports `__instance`, `__result`, `__state`, `__exception` (finalizer), `___field` (by name), `__0..`, named args (`MethodInjector.cs:39-250`). Rejects `__args`, `__runOriginal`, `__originalMethod`, `__resultRef`, `___0` index fields, `[HarmonyArgument]` renames, `argumentVariations` (warning only), postfix pass-through return value, by-ref target returns, and `__instance` on a static target. | Real Harmony supports all of these (`MethodPatcher.cs:569-720`, `:933-970`; 2.3.3 `:705-722`); mods using them are `unsupported`. | M1/M4 |
| P12 | **`__state` and prefix/finalizer semantics differ** | Patcher: one shared `__state` local per target, first prefix defines type (`MethodInjector.cs:286-321`); fixture `StateHighPriorityPrefix`/`StateLowPriorityPrefix`/`StatePostfix` (different classes) relies on cross-class state (`V2Patches.cs:6-51`). Harmony: one state local per patch class (`MethodPatcher.cs:164-172`). Patcher: bool prefix false skips all lower-priority prefixes; Harmony skips only subsequent prefixes where `PrefixAffectsOriginal` is true (`MethodPatcher.cs:885-930`). Patcher: finalizer exceptions are not wrapped and rethrow uses `throw ex` vs Harmony's per-finalizer guard/rethrow (`MethodPatcher.cs:972-1050`; documented README limitation). | Behavioral mismatch in multi-class patch groups, `__state`-reading postfixes from other classes, prefix chains. | M1 (fixtures updated) |
| P13 | **Generic targets / `Enumerator` / `Async`** | Patcher rejects generic methods/types (`PatchApplier.cs:600-605`), `SupportedMethodTypes` excludes `Enumerator`/`Async` (`:15-22`, `:353-357`). | Patching iterator/coroutine `MoveNext` and open generic definitions is common in overhauls; unsupported (honest limitation for v1). | out of scope v1 |
| P14 | **Target/type resolution limitations** | Only types/methods in the target module; inherited methods only within same module (`PatchApplier.cs:626-663`); string type lookup by full name; no `TypeByName` across assemblies; no `[HarmonyArgument]`. | Some targets skipped; attribute targets in Harmony are declared-only anyway, manual `AccessTools.Method` base walk can differ. | M4 (partial) |
| P15 | **Plan contract bugs** | (a) scan-only plan embedded after apply → statuses `skipped`; (b) owner = assembly simple name, not manifest UniqueID / Harmony ID; (c) nested type names Cecil `/` vs reflection `+` in `target`/`patchMethod`; (d) CLI lacks `--mods-dir` and `FromReport` export; (e) `stage_bake.sh` treats transpilers as 0 supported patches. | Runtime `CheckRuntimePatch` returns `Skipped`/`NotPlanned` for patches that are applied; `HarmonySummaryCommand` shows 0 applied; users cannot distinguish real failures from false negatives. | **M0** |
| P16 | **Reverse patches, `[HarmonyDelegate]`, Harmony 1.x** | Not scanned/planned; facade no-op. | Mods using reverse patches (to call originals from transpilers/patches) remain broken. | out of scope v1 (possible follow-up: clone original body IL into stand-in with Cecil) |
| P17 | **Non-public patch methods/types** | Applied with a warning only (`MethodInjector.AddAccessibilityWarnings` call at `:259`; README "prototype does not widen visibility"). | Mono generally allows cross-assembly calls to non-public members when full metadata is present at JIT/AOT? Unverified on mono-nx AOT; keep warning + hardware check. | M5 verification |

### 2.3 Contract mismatches (exact evidence)

- **Owner mismatch.** Facade sends `owner = harmony.Id` (`HarmonyRuntimePatcher.cs:34-38`, `:57-62`);
  `HarmonyPlanRegistry.TryGetEntry` needs `EffectiveOwner == owner` (case-sensitive; empty owner
  only if the facade sent empty, which it never does). Patcher CLI plan/apply emit
  `ModId = Owner = assembly simple name` (`HarmonyPlanBuilder.cs:114-119`; `stage_bake.sh`
  invokes `Patcher plan`/`apply` without any manifest mapping). A mod with manifest UniqueID
  `Bouhm.NPCMapLocations` and assembly `NPCMapLocations.dll` (or `new Harmony("Author.ModId")`)
  never gets `AlreadyApplied`. **Fix:** resolve manifest UniqueID from sibling `manifest.json`
  (EntryDll → UniqueID) and, for manual patch sites, the statically evaluated Harmony ID
  literal; emit that as `ModId`/`Owner`.
- **Target/patch-method string format.** Patcher resolved targets use Cecil names
  (`PatchApplier.cs:461`: `declaringType.FullName`, `/` for nested); the facade uses reflection
  names (`HarmonyRuntimePatcher.cs:90-102`, `:107-110`: `+` for nested). The real game assembly
  contains 932 nested types (e.g. `StardewValley.Event/DefaultCommands`), so nested targets
  (including compiler-generated nested patch targets) will never match. **Fix:** canonicalize
  `/` → `+` in plan output (both scan and report plans, and patch method strings).
- **Scan-only plan vs report.** `stage_bake.sh:1550` writes the scan plan; after apply
  (`:1613-1664`) it does not regenerate it; Baking embeds that plan (`:1683`). `FromScan` never
  emits `Applied` (`HarmonyPlanBuilder.cs:89-105`). Even for patches Patcher applied, the
  runtime registry says `Skipped`. Also `patch-plan-full.json` is not embedded (registry array
  only), so `dynamicCalls` never reach the baked catalog. **Fix:** after apply, run
  `Patcher export-plan --report patch-application-report.json --scan patch-plan-full.json --json
  patch-plan.json` (or `apply --plan-out`), and pass the report-derived plan to Baking;
  `Patcher plan` should emit `Skipped` entries that `apply` later flips to `Applied`.
- **`TryGetEntry` patch-method fallback.** If `patchMethod` is given and no exact/suffix match
  exists, `matches[0]` is returned (`HarmonyPlanRegistry.cs:286-292`). Two patches for the same
  owner/target/kind with different patch methods can therefore report `AlreadyApplied` for the
  wrong one. Keeping exact `Declaring.Type:Method` strings (with `+`) avoids this; optionally
  tighten the registry. Not required for the design.

### 2.4 What real Stardew mods use (honest distribution)

No statistically valid census is available here; the following is qualitative evidence from
primary docs and open-source mods:

- Most Stardew mods are **Content Patcher content packs** (JSON assets, no code) or pure
  **SMAPI-API mods** — the first real test subject, NPCMapLocations 3.5.2, is of this kind: 0
  Harmony patches, 0 dynamic calls, 0 `0Harmony` references (`real-mod-test-subject.md:27-37`).
- Among code mods that do patch game code with Harmony, the **Stardew Valley wiki Modder Guide
  (Harmony)** recommends: *"Use the code API instead of annotations like `[HarmonyPatch]` (see
  Why should I avoid Harmony annotations and PatchAll?)"* and *"Don't use transpile patches
  unless you have no choice"*. That means **programmatic `harmony.Patch(...)` in `Entry`** is the
  recommended pattern, not a niche one: e.g. `jokthefoo/StardewMods/BiggerMachines/HarmonyPatches.cs`
  (`harmony.Patch(AccessTools.DeclaredMethod(typeof(GameLocation), nameof(GameLocation.draw)),
  transpiler: new HarmonyMethod(typeof(HarmonyPatches), nameof(GameLocation_draw_transpiler)))`),
  `zombifier/My_Stardew_Mods/CustomTapperFramework/HarmonyPatcher.cs`
  (`harmony.Patch(original: AccessTools.Method(typeof(Crop), nameof(Crop.harvest)), transpiler: …)`),
  and the Modding Wiki transpiler tutorial's `Entry` example. Attribute `[HarmonyPatch]` +
  `PatchAll()` is also widespread (especially older/tutorial mods, framework mods like SpaceCore
  which emits "Found 1 transpiler targets, expected 2" diagnostics).
- **Transpilers are a smaller but real subset**, concentrated in QoL/UI/overhaul/framework mods
  that must change code in the middle of large methods: e.g. DaLion's Professions mod
  (`UtilityPickFarmEventPatcher.cs`: `[HarmonyTranspiler] static IEnumerable<CodeInstruction>
  UtilityPickFarmEventTranspiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator,
  MethodBase original)` with a custom `ILHelper`, `generator.DefineLabel()`,
  `new CodeInstruction(OpCodes.Brfalse_S, label)`, `typeof(Game1).RequireField(...)`) and the
  Stardew Modding Wiki transpiler tutorial (CodeMatcher, `AccessTools.Method`, labels). Common
  ingredients: `CodeMatcher`, `CodeInstruction` construction, `ILGenerator.DefineLabel`/
  `DeclareLocal`, `AccessTools.*`, `Transpilers.MethodReplacer`/`Manipulator`, helper methods in
  the mod, loops/branches, and manual `Harmony.Patch` or `[HarmonyTranspiler]` attributes.
- Practical conclusion: to move the needle on real mods, **M4 (programmatic `Patch`/`PatchProcessor`)
  has the broadest reach**, **M1 (EH targets + semantics)** unlocks many prefixes/postfixes on
  draw/update methods, and **M2–M3 (transpilers)** unlock the long tail of QoL/overhaul mods.
  None of these should be skipped; order in §6.5.

---

## 3. Transpiler feasibility under full AOT

### 3.1 Options

| Option | Feasibility | Verdict |
|---|---|---|
| **(a) Execute transpilers at build time on the host** (desktop .NET, real Harmony + `CodeInstruction`), capture the resulting instruction list, convert to Cecil IL and bake it into the target assembly before AOT | Fully feasible; validated by probes (§7.2–7.4) on fixture methods with `finally`/`switch`/labels/new locals and by reading real game methods (`GameLocation::draw`, `Game1::_update`, …) with real Harmony. Needs a real dotnet host on the builder machine (already required: Patcher/Baking run on the host .NET 11 SDK). | **Recommended** |
| (b) Runtime AOT-friendly transpiler emulation | Not feasible without an IL interpreter and runtime IL→native compilation. Mono-nx has no JIT/interpreter (full AOT; `interp` off in `stage_aot.sh` flags `full,static,direct-icalls,direct-pinvoke`); Harmony's transpiler contract itself is `System.Reflection.Emit.ILGenerator`/`CodeInstruction`/`DynamicMethod`, and the output must become native code. | **No** |
| (c) Recognized-subset / pattern matching only (e.g., only `Transpilers.MethodReplacer`/`Manipulator` call patterns, or static evaluation of simple LINQ transforms) | Covers only a tiny fraction (no `CodeMatcher`, no helper libraries, no `ILGenerator` labels/locals, no loops); massive effort for near-zero general coverage; risky silent misapplication. Could still be used as an *optimization* for a few known shapes, but not as the primary mechanism. | Not a general solution |

### 3.2 Recommended architecture: out-of-process transpiler host + Cecil back-conversion

```
Patcher apply (net11, Cecil)
  │  1. scan + resolve targets + sort patches (Harmony-equivalent order)
  │  2. for each target method with ≥1 transpiler:
  │       write job.json (temp dir) ──► dotnet StardewMAPI.Nx.TranspilerHost.dll --job job.json --result result.json
  │                                         (new process per target method; timeout; kill on timeout)
  │                                         worker: load target + mod assemblies in isolated ALC,
  │                                         real Harmony 2.3.3, GetOriginalInstructions, run chain,
  │                                         serialize normalized instructions/locals/blocks/labels
  │  3. import result into Cecil MethodBody (replace instructions, EH table, append locals)
  │  4. EH-aware prefix/postfix/finalizer injection on the transpiled body
  │  5. IlVerifier + write/re-read + atomic replace (existing transactional output)
  ▼
patched-game/<target>.dll → Baking → AOT → NRO
```

**Worker process and assembly loading**

- New project `src/StardewMAPI.Nx.TranspilerHost/` (`net11.0` console; `PackageReference
  Lib.Harmony 2.3.3` — restores the self-contained net8.0 `0Harmony.dll` which only references
  BCL + `System.Text.Json 8.0.0`; runs on the .NET 11 runtime). Probe ran the equivalent on
  .NET 8; re-verify on net11 during implementation. Out-of-process is chosen over in-process
  ALCs because mod transpiler code is arbitrary user code: a crash, `Environment.Exit`,
  stack overflow or infinite loop in one transpiler must not take down the builder; a per-target
  worker also keeps static state from leaking between targets and lets the parent enforce a
  timeout by killing the process.
- One `AssemblyLoadContext` per worker job (process only handles one target anyway): resolve
  from explicit probe directories (`target dir`, each mod dir, SMAPI dir, game managed dir,
  worker base dir); map **any** `0Harmony` request (2.2.2.0, 2.3.3.0, …) to the single real
  Harmony 2.3.3 assembly loaded in the default context. That gives mods and worker the same
  `HarmonyLib.CodeInstruction` type identity. Probe §7.2 verified a mod compiled against the
  bundled real 2.2.2.0 runs its transpiler against 2.3.3.0 via this redirect.
- The target assembly loaded by the worker is the **staged input file** Patcher was given
  (`<bake>/patched-game/Stardew Valley.dll` or `patch/game/managed/Stardew Valley.dll` — already
  containing GamePatcher passes). The worker reads the method's original IL via real Harmony:
  `PatchProcessor.GetOriginalInstructions(MethodBase original, out ILGenerator generator)`
  (`PatchProcessor.cs:295-313` in both versions; internally `MethodCopier.GetInstructions` →
  `MethodBodyReader`, which declares the original locals in the generator and parses exception
  clauses into `blocks`). The probe read real `Stardew Valley.dll` methods this way
  (see §7.4) — loading the game assembly for reflection on a desktop .NET host works without
  initializing game state.
- Patcher invariant: worker always reads the on-disk target file, never Patcher's in-memory
  mutated module. `ApplyRun` groups patches per target method and mutates in memory only; files
  are written in `WriteOutputs` at the end. To keep the invariant explicit, run the worker for a
  target before any in-memory rewrite and never transpile the same `MethodDefinition` twice.

**Invoking the transpiler chain on the host** (mirrors `CodeTranspiler.GetResult`, 2.2.2
`CodeTranspiler.cs:266-330`):

1. Resolve each transpiler `MethodInfo` by metadata token (from mod assembly path + type +
   method name + signature); verify static, non-generic, and parameter types match one of the
   documented shapes.
2. Call `PatchProcessor.GetOriginalInstructions(target, out generator)` once per target.
   Harmony uses one `ILGenerator` for the whole chain; labels and new locals created by earlier
   transpilers stay valid for later ones.
3. For each transpiler in sorted order:
   - Convert the current instruction list to the transpiler's expected parameter type exactly as
     Harmony does (`CodeTranspiler.ConvertToGeneralInstructions`, `:266-276`): if the transpiler
     parameter is `IEnumerable<CodeInstruction>` pass the list as-is; otherwise Harmony deep-copies
     each instruction into the requested list element type (e.g. `List<CodeInstruction>`), using
     `MakeDeepCopy`; our worker can do the same (or pass a `List<CodeInstruction>` when the
     parameter is assignable from it, which covers the common `List<CodeInstruction>` case;
     generic exotic element types are rejected). **The probe passed a `List<CodeInstruction>` to a
     `List<CodeInstruction>`-typed transpiler directly and an `IEnumerable<CodeInstruction>` to
     the standard one; both worked.**
   - Build the parameter array by type, in declaration order (`GetTranspilerCallParameters`,
     `:278-296`): parameter type assignable from `ILGenerator` → generator; assignable from
     `MethodBase` → target; `IEnumerable<CodeInstruction>`-shaped → instruction list. Any other
     parameter type (e.g. `MethodInfo`, `Harmony`, extra args) is not a Harmony transpiler
     parameter → reject with a clear reason.
   - `result = transpiler.Invoke(null, args)`; if it is `IEnumerable`, convert to
     `List<CodeInstruction>` (element must be `CodeInstruction`, cap count); if `null`, keep the
     previous list (Harmony semantics: `if (transpiler.Invoke(...) is IEnumerable enumerable)
     instructions = enumerable;`, `:312`); if it throws, capture exception + stack, do not
     retry, mark the transpiler failed (worker exits non-zero with structured error).
   - Optional ILGenerator label/local usage is allowed (probe: `DeclareLocal(typeof(int))`,
     `DefineLabel()`, `Brfalse`, `AddLabels`, `CodeMatcher.Insert` all worked and the new
     `LocalBuilder`/`Label` appeared in operands/blocks).
4. Note: `PatchProcessor.GetOriginalInstructions` requires the target `MethodBase` to have
   reflection-resolvable IL; methods without bodies are already rejected by the Patcher. The
   target type/method is addressed by metadata token + assembly-qualified name + parameter type
   names; the worker resolves it with `Assembly.GetType` + `GetMethods(BindingFlags…)` and
   verifies token/signature match.

**Normalized result format (worker → Patcher)** — JSON (`stardewmapi-nx.transpiler-result/1`):

```jsonc
{
  "schema": "stardewmapi-nx.transpiler-result/1",
  "success": true,
  "steps": [
    { "transpiler": "Bouhm.Example.Patches:Draw_Transpiler", "before": 657, "after": 671, "returnedNull": false }
  ],
  "locals": [ { "index": 178, "type": "System.Int32" } ],          // new locals (index ≥ original local count)
  "instructions": [
    { "opcode": "ldc.i4", "operand": { "kind": "int32", "value": 7 } },
    { "opcode": "call",
      "operand": { "kind": "method", "moduleMvid": "…", "token": 100000123,
                   "genericTypeArgs": [], "genericMethodArgs": [] } },
    { "opcode": "ldloc", "operand": { "kind": "local", "index": 178, "type": "System.Int32" } },
    { "opcode": "brfalse", "operand": { "kind": "label", "id": 12 }, "labels": [13], "blocks": [] },
    { "opcode": "endfinally", "blocks": [ { "type": "endExceptionBlock" } ] }
  ]
}
```

Operand kinds carried from host reflection objects to stable identifiers:

| `CodeInstruction.operand` on host | Serialized as | Patcher import |
|---|---|---|
| `null`, `sbyte`/`byte`/`short`/`int`/`long`/`float`/`double`, `string` | primitive value + type tag | Cecil `Instruction.Create(opCode, value)` |
| `Label` (branch) / `Label[]`/`List<Label>` (`switch`) | label ids | map label id → first Cecil instruction carrying that label; `Instruction[]` for `switch`; `Label` operand of `switch` becomes `Instruction[]` |
| `Label` in `CodeInstruction.labels` | `labels: [ids]` | attach to the corresponding Cecil instruction; a label on no instruction or on multiple instructions is an error |
| `MethodBase`/`MethodInfo`/`ConstructorInfo` | `{kind:"method", moduleMvid, token, genericTypeArgs?, genericMethodArgs?}` | resolve `(moduleMvid, token)` against a Cecil module cache loaded from the same files (target, mods, game, SMAPI, BCL search dirs), import into target module with `ImportReference`; build `GenericInstanceType`/`GenericInstanceMethod` from type names when present |
| `FieldInfo` | `{kind:"field", moduleMvid, token, genericTypeArgs?}` | same token cache → `ImportReference` |
| `Type` (`ldtoken`/`box`/`newarr`/`castclass`/`isinst`/`newobj` ctor `.ctor` etc.) | `{kind:"type", assemblyQualifiedName}` (+ MVID/token for generic definitions) | resolve via Cecil `IAssemblyResolver` search dirs → `ImportReference`; reconstruct arrays/byref/pointer/generic instances |
| `LocalBuilder` (`ldloc`/`stloc`/`ldloca`) | `{kind:"local", index, type}` | existing local (index < original count) or appended `VariableDefinition` (type from operand; unused index gaps filled with `System.Object` placeholders) |
| `ParameterInfo`/`int` for `ldarg`/`ldarga`/`starg` | `{kind:"arg", index}` | map to `body.ThisParameter` (index 0 on instance) or `method.Parameters[index - (static?0:1)]` (`ParameterDefinition` operand) |
| `CallSite`/`ICallSiteGenerator` (`calli`), `SignatureHelper` | `{kind:"unsupported", …}` | reject target with `unsupported` reason |
| `DynamicMethod` / `MethodInfo` whose module is dynamic (`CodeInstruction.CallClosure` with a captured closure, Harmony 2.2.2 `CodeInstruction.cs:152-200`) | `{kind:"dynamicMethod", name}` | reject that transpiler with a reason naming `CallClosure`/captured lambda; static method-group `CallClosure` already yields a plain `Call` to the static method and is accepted |

**Opcode mapping:** build a `Dictionary<ushort, OpCode>` from `Mono.Cecil.Cil.OpCodes` public
static fields once; look up by `OpCode.Value`. Harmony normalizes short branches to long forms
before emission (`MethodBodyReader.cs:253-400`); do the same for any `_S` branch/leave in the
converted list, then call `SimplifyMacros()`/`OptimizeMacros()` at the end (Cecil) so offsets
fit. Macro opcodes (`ldarg.0`, `ldloc.1`, `ldc.i4.1`, …) map directly.

**Exception blocks (`CodeInstruction.blocks` → Cecil `ExceptionHandler`s):** mirror
`Emitter.MarkBlockBefore/MarkBlockAfter` semantics: `BeginExceptionBlock` opens a try at the
current instruction; `BeginCatchBlock(catchType)` closes the try and starts a catch handler
(`TryEnd`/previous handler end = current instruction, exclusive); repeated `BeginCatchBlock`
chains multiple catches; `BeginFinallyBlock`/`BeginFaultBlock`/`BeginExceptFilterBlock` start
finally/fault/filter regions (`FilterStart` = current instruction); `EndExceptionBlock` is placed
on the **last instruction of the handler** and closes the handler (`HandlerEnd` = instruction
after it). Validate: block stack nesting, every opened block closed, non-empty try/handler
ranges, filter range non-empty, EH regions inside the method, catch types resolvable, no
partial overlap. A transpiler that produces malformed blocks is rejected (never emitted).
`Harmony` uses only `BeginExceptionBlock`/`BeginCatchBlock`/`BeginFinallyBlock` in ordinary
mods; `fault` exists in game IL (20 clauses measured), `filter` does not occur in the measured
`Stardew Valley.dll` (0 clauses) but must be round-tripped if a transpiler preserves it.

**Back-conversion validation and transactional behavior**

- Run the existing lightweight `IlVerifier` (`src/StardewMAPI.Nx.GamePatcher/Patching/IlVerifier.cs:23`,
  internal, Cecil-only: branch targets, EH boundaries, local/arg indices, evaluation-stack
  consistency) on every modified method. Extract it (and `IlFormatting`) into a shared internal
  source/new tiny project referenced by GamePatcher and Patcher instead of duplicating.
- Snapshot the target `MethodBody` (instructions, variables, exception handlers, `InitLocals`)
  before a group is applied; on import/verification failure restore the snapshot and report the
  patches of that target as `unsupported`/`skipped` (consistent with existing atomic
  per-target write). Policy for a failed transpiler in a group with working
  prefix/postfix/finalizer patches: mark the transpiler entry `unsupported` with the worker
  error and still apply the other kinds (degraded target, clearly reported), matching the
  current per-patch rejection behavior (`PatchApplier.ProcessPatches:241-303`). Document that
  Harmony itself would fail the whole replacement on a throwing transpiler; the offline
  degraded mode is a deliberate choice for build usability and must be visible in
  `patch-plan.json`/report.
- PDBs are not rewritten (existing limitation).

**Host execution caveats and limits**

- Transpiler and helper methods run as **untrusted build-time code**. Mitigations: separate
  process, per-target timeout (default 30 s, `--transpiler-timeout`), output size caps (e.g.
  50k instructions, 64 MB result JSON), temp working directory, kill on timeout, no network
  policy beyond the builder's own environment (document as "same trust as MSBuild tasks";
  `--no-transpilers` opt-out).
- Host static state is fresh: mod static constructors may run on first type/method access (e.g.
  `AccessTools` calls, `ModEntry` static fields); game static state (`Game1.player`, config
  values) is not initialized. Transpilers that depend on runtime game/mod state may throw or
  produce wrong IL; they fail visibly. Typical transpilers (CodeMatcher/pattern matching,
  `AccessTools.Method(typeof(...), …)`, `Game1` type tokens) only need metadata and work.
- Assemblies loaded for reflection: `Stardew Valley.dll` references 33 assemblies (MonoGame,
  xTile, BmFont, SkiaSharp, StardewValley.GameData, …). The probe loaded it on .NET 8 with a
  probing handler over the game directory and read methods fine; no native library was needed
  for reflection/IL reading. ALC probing must include the game dir, each mod dir, SMAPI dir and
  worker dir; resolution failures become structured diagnostics naming the missing assembly.
- Generic targets are rejected before the worker (Patcher limitation P13), so the worker only
  deals with non-generic target methods/types; transpiler-emitted generic method/field
  references (e.g. `List<int>.Add`) are handled via token + generic argument list.

### 3.3 Coverage matrix for real transpiler constructs

| Construct | Host worker v1 | Notes |
|---|---|---|
| `CodeMatcher` (Start/End/MatchStartForward/MatchEndForward/Advance/Insert/Remove/Set*/WithLabels/AddLabels/ThrowIfInvalid/…) | Yes (real Harmony code on host) | All 60/62 public members exist on host. |
| Direct `List<CodeInstruction>` LINQ transforms, `instructions.Select/Where/ToList`, `yield` iterators | Yes | Result enumerated and capped. |
| `new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(X), nameof(X.M)))`, `CodeInstruction.Call(typeof(X), "M", new[]{…})`, `LoadField`/`StoreField`/`LoadLocal`/`StoreLocal`/`LoadArgument`/`StoreArgument` | Yes | Operand tokens + type names; `AccessTools.Method` runs on host against loaded game/mod/SMAPI assemblies. |
| `Transpilers.MethodReplacer`, `Manipulator`, `DebugLogger` | Yes, but `DebugLogger` output is rejected | `DebugLogger` inserts `call FileLog.Debug(string)` (`Transpilers.cs`); the facade has no `FileLog`, so the importer rejects results whose operands reference Harmony types absent from the facade surface (§3.3 hazard note). |
| `ILGenerator.DefineLabel()` + branches + new locals via `DeclareLocal(Type)` | Yes | Labels serialized by id; locals appended; probe verified. |
| `CodeInstruction.Call(Expression<Action>)` / `Call<T>` / `Call(LambdaExpression)` | Yes on host (`SymbolExtensions.GetMethodInfo`), emits plain `Call` | No fixture probe, but it is a pure `MethodInfo` extraction. |
| `CodeInstruction.CallClosure<T>(static method group)` | Yes | Real Harmony returns `new CodeInstruction(OpCodes.Call, closure.Method)` for static + null target (`CodeInstruction.cs:154-157`). |
| `CodeInstruction.CallClosure<T>(captured closure)` / any `DynamicMethod` operand | **No** (reject with reason) | Real Harmony emits `DynamicMethodDefinition.Generate()` returning a `DynamicMethod`; no Cecil equivalent. |
| Chained transpilers (multiple mods/layers, priority/before/after order) | Yes | One list/generator, applied in sorted order; probe chain ran two transpilers. |
| Transpilers preserving original `try`/`finally` regions (the common case) | Yes | Blocks round-trip (probe: `BeginExceptionBlock`/`BeginFinallyBlock`/`EndExceptionBlock` preserved). |
| Transpilers inserting/editing `ExceptionBlock`s (adding try/catch/finally, wrapping regions) | Yes if structurally valid | Block stack conversion + validation; malformed output rejected. |
| Transpilers emitting `calli`/`CallSite`/function pointers | No | Reject. |
| Transpilers throwing / infinite loops | Reported as worker error/timeout; target transpiler `unsupported` | Process killed on timeout. |
| Transpilers depending on runtime game/mod state | Not guaranteed (fresh host state) | Fails or misbehaves visibly; documented. |
| Transpilers referencing `HarmonyLib` members not in the worker's real 2.3.3 | No (host MissingMethod/TypeLoad) | Real 2.3.3 is the reference; mods compiled against 2.2.2 work for the shared surface (probed). |
| Transpilers whose helper methods use `DynamicMethod`/Expression trees/reflection on host | Yes (host has JIT) | Only emitted *operands* must be non-dynamic. |

**`Transpilers.DebugLogger` / `FileLog` hazard.** Real `DebugLogger` inserts a call to
`HarmonyLib.FileLog.Debug(string)`; the stub facade has no `FileLog`. Because the transpiler
result becomes target IL, a baked `DebugLogger` call would reference `HarmonyLib.FileLog` in
`Stardew Valley.dll` → link failure. The worker/importer should detect calls to
`HarmonyLib.FileLog.*` in the result (or the importer should reject any operand whose declaring
type is in `0Harmony` that is not present in the facade surface) and either reject or wrap as a
no-op/removal; simplest v1: reject with a clear reason ("DebugLogger emits HarmonyLib.FileLog
which the no-JIT facade does not provide").

### 3.4 Facade changes needed for baked transpiler mods (link-time only)

Baked transpiler mods are AOT roots; the AOT compiler compiles every method of the mod
assembly, including transpiler methods and their helper methods. They reference:

- `HarmonyLib.CodeInstruction` (fields `opcode` (`System.Reflection.Emit.OpCode`), `operand`,
  `labels` (`List<Label>`), `blocks` (`List<ExceptionBlock>`); ctors; `Clone`; static `Call`,
  `LoadField`, `StoreField`, `LoadLocal`, `StoreLocal`, `LoadArgument`, `StoreArgument`;
  `CallClosure` static signature),
- `HarmonyLib.ExceptionBlock`, `ExceptionBlockType`,
- `HarmonyLib.CodeMatcher` (all public members used by mods), `CodeMatch`,
  `CodeInstructionExtensions`, `CollectionExtensions`, `MethodBaseExtensions`,
  `HarmonyLib.Transpilers` (`MethodReplacer`, `Manipulator`, `DebugLogger` extension methods),
  `HarmonyLib.Code` (static factory properties/methods),
- optionally `SymbolExtensions`/`Expression`-based overloads, 2.3.3 `CodeInstructionsExtensions`,
  `RefResult`.

Proposed approach (in the `Switch-Smapi` fork, `upstream/SMAPI/src/0Harmony/`):

1. Add a **data-only, reflection-emit-free** subset: `CodeInstruction`, `ExceptionBlock`,
   `ExceptionBlockType`, `CodeMatch`, `CodeMatcher`, `Transpilers`, `Code`, extensions — field
   shapes and method signatures matching real 2.2.2 (plus 2.3.3 additions where cheap). Bodies
   are simple data operations where trivial (`Clone`, `ToString`, `CodeInstruction.Call(Type,…)`
   can even resolve via `AccessTools` and return a `CodeInstruction(OpCodes.Call, method)` without
   emit) and `throw new NotSupportedException("… is only available at build time …")` otherwise.
   `OpCode`/`OpCodes` are BCL data constants; `ILGenerator` only appears as a **method
   parameter/type reference** (BCL type; never instantiated). No `DynamicMethod`, no
   `AssemblyBuilder`, no `MakeGeneric*`, no `Expression.Compile`, no `CreateDelegate`.
   **Policy update needed:** the current facade IL scan requires zero `Reflection.Emit`
   occurrences (`harmony-stub-facade.md` §7.2; §8 item 1 notes the policy decision). The scan
   should be redefined to forbid *dynamic-code APIs* (`ILGenerator.Emit`, `DynamicMethod`,
   `AssemblyBuilder`, `TypeBuilder`, `MakeGeneric*`, `Expression.Compile`, `CreateDelegate`,
   `GetFunctionPointer`, `.Compile(`, `Invoke` on generated code) while allowing `OpCode`/
   `OpCodes` data types and `ILGenerator` as a signature type.
   `CodeInstruction.Call(Expression<…>)` overloads reference `System.Linq.Expressions` in
   metadata; decide whether to include those signature overloads (scan exception for type
   references only) or detect mod usage and emit an actionable unsupported reason. The safer
   default is to include `System.Linq.Expressions` type references (expression-tree
   construction is data-only; bodies throw/never execute) and document it, or omit only if
   real-mod scanning shows negligible use.
2. Add an **API parity probe** (host test): compare facade public types/members against the
   real 2.2.2/2.3.3 `0Harmony.dll` for the transpiler namespace, and a link probe: compile a
   sample transpiler mod against real Harmony 2.3.3, run the offline Patcher, then AOT-compile
   the mod assembly together with the facade in the toolchain to prove every referenced member
   exists (this is the actual acceptance gate; reflection-only test is insufficient).
3. **Version reference retarget:** add a Patcher pass (or Baking pre-pass) rewriting a mod
   assembly's `0Harmony` assembly reference from 2.3.3.0 (or other 2.3.x) to 2.2.2.0 when it is
   compiled against the facade identity, and write the rewritten mod DLL to the patched output
   directory (Baking/catalog must reference the rewritten copy). `0Harmony` is unsigned
   (`PublicKeyToken=null`), so only the version field changes; probe §7.2 shows the API surface
   is compatible for transpiler constructs. Without this, static/AOT binding of 2.3.3-compiled
   mods fails (`harmony-stub-facade.md:189`; a host `AssemblyLoadContext.Resolving` redirect
   does not exist under static AOT). Keep `[HarmonyPatchCategory]` etc. already in the facade.
4. Optional (size/safety): rewrite transpiler method bodies in the baked mod copy to a minimal
   `ldnull; ret`/`throw` after the host has executed them, so an accidental runtime call cannot
   reach stub bodies; *not sufficient alone* because helper methods remain and still need the
   surface, so treat as optional hardening, not a replacement for (1).

### 3.5 Licensing / redistribution check

- **Harmony** (`Lib.Harmony` 2.3.3): `LICENSE` in the NuGet package is **MIT License,
  Copyright (c) 2017 Andreas Pardeike**; bundled SMAPI `0Harmony.dll` 2.2.2.0 is the same
  project. MIT permits use/redistribution with notice.
- **MonoMod.Common** (only needed by the 2.2.2.0 bundled binary, not by 2.3.3 net8.0):
  NuGet nuspec says `<license type="expression">MIT</license>`; package cache
  `monomod.common/22.3.5.1` has no `LICENSE` file, only nuspec metadata.
- The host worker would take a NuGet dependency on `Lib.Harmony 2.3.3` (MIT) + BCL
  `System.Text.Json 8.0.0` (MIT); add the Harmony notice to `THIRD_PARTY_NOTICES.md` and
  `LICENSE` inventory like other tools. The worker processes user-supplied mod DLLs at build
  time; no Harmony code is redistributed inside the NRO (the NRO uses the existing stub facade).
- If the builder must stay offline-restore, vendor the two MIT packages or reference the
  already-present NuGet cache; document in `scripts/README.md` build prerequisites.

---

## 4. Dynamic Harmony / programmatic patches

### 4.1 Runtime facade behavior (already implemented, keep)

- `Harmony.Patch(original, prefix, postfix, transpiler, finalizer)` →
  `PatchProcessor.Add*` → `Patch()` → per patch `HandleManualPatch` →
  `HarmonyRuntimeBridge.CheckPatch(owner = harmony.Id, target = FormatMethod(original), kind,
  patchMethod = FormatPatchMethod(HarmonyMethod.method))` (`Harmony.cs:130-138`;
  `PatchTypes.cs:284-296`; `HarmonyRuntimePatcher.cs:57-63`). Returns `original as MethodInfo`.
- `PatchProcessor` created directly (`harmony.CreateProcessor(original)` / `new
  PatchProcessor(harmony, original)`) and `PatchClassProcessor.Patch()` work the same way
  (`PatchTypes.cs:201-296`, `:390-397`).
- Therefore, if the offline plan contains an `Applied` entry with matching
  `(owner, target, kind, patchMethod)` strings, runtime `harmony.Patch(...)` logs
  `already applied offline; skipped runtime patch` and the offline-baked patch runs. No facade
  change is needed for the call itself; the work is entirely in the offline Patcher (plus plan
  string/owner alignment).

### 4.2 Offline static site resolver (no mod code execution at scan time)

Running `Entry()` on the host to observe `harmony.Patch` calls is not viable (it needs a SMAPI
host, config files, event subscriptions and has side effects). Instead, add a static
constant/site evaluator in the Patcher (new `Scanning/HarmonySiteEvaluator.cs`, shared with the
Analyzer):

**Evaluated call sites**

- `Patch` overload: `callvirt HarmonyLib.Harmony::Patch(MethodBase, HarmonyMethod, HarmonyMethod,
  HarmonyMethod, HarmonyMethod)` (the 2.2.2/2.3.3 5-parameter overload used by named arguments);
  also `HarmonyExtensions`/static helper wrappers if trivially inlinable.
- `PatchProcessor`: `Harmony.CreateProcessor(MethodBase)` / `new PatchProcessor(Harmony,
  MethodBase)` tracked through locals/stack, then `AddPrefix`/`AddPostfix`/`AddTranspiler`/
  `AddFinalizer` (`HarmonyMethod` and `MethodInfo` overloads, including `2.3.x` implicit
  `MethodInfo`→`HarmonyMethod`/`Delegate` conversions? `Delegate`-based patches are rejected as
  instance targets; static `ldftn` + `newobj HarmonyMethod(MethodInfo)` is supported) and
  `.Patch()`.
- `new PatchClassProcessor(harmony, typeof(P)).Patch()` / `harmony.CreateClassProcessor(typeof(P)).Patch()`
  → add class `P` as a reachable patch class (same as a single-class `PatchAll`).
- `Harmony.ReversePatch(MethodBase, HarmonyMethod, MethodInfo)` / `ReversePatcher.Patch` /
  `[HarmonyReversePatch]` → record unsupported with reason (out of scope v1).
- `Unpatch*` / `UnpatchSelf` / `UnpatchCategory` → record diagnostics; do not remove a patch
  that may already be baked (document that runtime unpatch is not representable; offline
  `Unpatch` immediately after `Patch` in the same linear flow can be honored by skipping the
  patch entry, optional).

**Evaluation model** (intentionally small and auditable; bail out → `unsupported` with the
instruction/offset where evaluation failed):

- Linear instruction walk with an abstract stack of `KnownValue`s (int/string/Type token/
  MethodBase token/MethodInfo token/HarmonyMethod descriptor/Harmony owner/array/unknown) and a
  local-variable map; follow unconditional branches within the method only if the whole method
  is still structured/simple; **any conditional branch or unsupported opcode invalidates the
  affected values** (call site becomes `conditional` warning or unresolved). No loops, no
  calls to arbitrary mod helpers except one-level inlining of `static readonly` fields
  initialized in `.cctor` with a single `ldsfld`/`ldstr`/`newobj` pattern and trivial helper
  methods whose body is a single `return <evaluable>`.
- Supported producers:
  - `ldtoken<Method>` (+ `MethodBase.GetMethodFromHandle(RuntimeMethodHandle[, RuntimeTypeHandle])`)
    → target method token; `ldtoken<Type>` → type;
  - `typeof(T)` (ldtoken + `Type.GetTypeFromHandle`) for `Type` operands;
  - string constants (`ldstr`, const fields, `static readonly` string fields constant in
    `.cctor`); `ModManifest.UniqueID` is an instance property → not constant (fallback below);
  - `AccessTools.Method(Type, string[, Type[] params][, Type[] generics])` /
    `DeclaredMethod` / `AccessTools.Method("Type:Name"[, …])` / `PropertyGetter` /
    `PropertySetter` / `Constructor` / `DeclaredConstructor` (with constant args) → MethodBase
    token resolved in Cecil metadata over target assemblies + SMAPI + mod assemblies;
  - `Type.GetMethod(string[, BindingFlags][, Type[]])`, `Type.GetProperty(name).GetGetMethod()/
    GetSetMethod()`, `Type.GetConstructor(Type[])` with constant arguments;
  - `new HarmonyMethod(MethodInfo)` / `new HarmonyMethod(Type, string[, Type[]])` /
    `new HarmonyMethod(Delegate)` (static method group only: `ldftn` + `newobj`),
    `HarmonyMethod.op_Implicit(MethodInfo)` / `op_Implicit(Delegate)`, object initializer
    `new HarmonyMethod(...) { priority = 500, before = new[]{"A"}, after = …, debug = … }`
    (stfld on fields); `HarmonyMethod` returned by trivial helper inlined one level;
  - `new Harmony(string)` / `ldstr` owner; field/local tracking for the `Harmony` instance and
    `PatchProcessor` objects.
- **Owner resolution:** if the `Harmony` ctor argument is a constant string → that string is
  the owner (`Owner` = `ModId` = that string for entries from that call site, `ModId` remains
  manifest UniqueID? The registry `EffectiveOwner` uses `Owner`; `HasAnyPatches` checks both
  `EffectiveOwner` and `ModId`). If not constant (e.g., `ModManifest.UniqueID`, a static
  `ModEntry.ModId` field not statically resolvable) → use the manifest `UniqueID` from the
  sibling `manifest.json` `EntryDll` mapping (stage_bake passes `--mods-dir`), and emit a
  warning if a different constant Harmony id is also seen in the assembly (possible owner
  mismatch at runtime; diagnostics will show `NotPlanned`, still visibly logged). For
  attribute patches, owner = manifest UniqueID by default unless a single constant
  `new Harmony("id").PatchAll()` call site is found for that assembly (then use that id, or
  emit both? The registry index key is one owner per entry; choose the constant id when the
  only PatchAll call uses it, manifest UniqueID otherwise; if multiple different ids, emit
  entries for each owner? The registry can hold duplicate entries per owner; Patcher plan can
  emit one entry per (patch, owner) discovered, or mark `owner` manifest id and record a
  warning. Recommend: one entry per distinct discovered owner for that patch; if owners are
  unknown, manifest UniqueID).
- **Patch method resolution:** resolve `MethodInfo` tokens in the mod assembly (or other mod
  assemblies if called with external patch method) → verify static, non-generic, build the same
  `HarmonyPatchInfo` as attribute discovery (kind = prefix/postfix/transpiler/finalizer, owner,
  priority/before/after from `HarmonyMethod` fields or attributes imported by
  `new HarmonyMethod(MethodInfo)`), `Discovery = "manual:Harmony.Patch"` /
  `"manual:PatchProcessor"` / `"manual:PatchClassProcessor"`. If `HarmonyMethod` has
  `declaringType` + `methodName` instead of `method`, resolve via `AccessTools` semantics
  (declared method).
- **Target formatting:** resolved MethodBase token → declaring type (Cecil full name with
  `/`→`+`) and parameter type full names; constructors `.ctor`/`.cctor`, getters/setters
  `get_`/`set_` naturally from method name; matches the facade's reflection format.
- **`[HarmonyTargetMethod]` / `[HarmonyTargetMethods]`:** evaluate the target method method
  (`static MethodBase TargetMethod()`) with the same evaluator; support single `return
  AccessTools.Method(...)` / `=>` expression and array/`new[]`/`new List<MethodBase>{…}`
  initializers (multiple targets → expand to one patch entry per target); `yield return`
  iterators and runtime-dependent targets → class `unsupported` with reason.
- **`[HarmonyPrepare]`:** if present, evaluate trivial constant bodies (`static bool
  Prepare() => true/false;`, `return false;`); constant `false` → class/target patches
  `skipped`; non-constant → `unsupported` with reason (do not silently apply).
  `[HarmonyCleanup]` can be ignored with an `Info` diagnostic (post-patch cleanup side effects
  do not affect the baked IL).
- **`[HarmonyArgument]`:** map patch parameter names: attributes on parameters
  (`[HarmonyArgument("originalName")]`, `[HarmonyArgument(index)]`,
  `[HarmonyArgument("originalName", "newName")]`, `[HarmonyArgument(index, "name")]`, see
  `HarmonyArgument.cs` 2.2.2) and class/method-level attributes; carry a rename table into
  `MethodInjector.TryCreatePlan` so a patch parameter named `newName` binds to target
  parameter `originalName`/index (instead of failing name lookup).
- **Reachability / categories (attribute patches):**
  - Collect registration sites: `PatchAll()` (no arg → calling assembly),
    `PatchAll(Assembly)` (resolve `typeof(X).Assembly`,
    `Assembly.GetExecutingAssembly()`, `Assembly.GetCallingAssembly()`,
    `Assembly.GetAssembly(typeof(X))`; unknown → this assembly + warning),
    `PatchAllUncategorized[(Assembly)]`, `PatchCategory([Assembly,] string)`,
    `CreateClassProcessor(typeof(P)).Patch()`, `new PatchClassProcessor(h, typeof(P)).Patch()`.
    (Overloads are resolved by name + static check on `HarmonyLib.Harmony` /
    `PatchClassProcessor`; note 2.2.2 has `PatchAll()`/`PatchAll(Assembly)` only, facade adds
    `PatchAll(Type)` convenience.)
  - If an assembly has attribute patch classes but **no** registration call in the mod
    assembly at all: Harmony would not apply them. Default: mark them `skipped` with reason
    `"no PatchAll/PatchCategory/CreateClassProcessor registration call found"`; provide an
    explicit `--assume-patchall` opt-in for mods whose registration happens through reflection
    or another assembly. (Current behavior applies everything; this is a behavior change —
    flag in release notes and verify with real mods.)
  - Category filter per assembly: `PatchAll*` → all classes; `PatchAllUncategorized` →
    uncategorized only; `PatchCategory(c)` → category `c`; `CreateClassProcessor(P)` → `P`
    regardless of category. A class matched by any reachable call is applied; others are
    `skipped` with reason (`category "x" not registered` / `no matching PatchAll call`).
  - Conditional registration: if a registration call site is not in a straight-line prefix of
    the method (conditional branch/loop/try before or around it), record `Warning:
    registration call is conditional; patch baked assuming it runs` and an extra diagnostic
    field `conditional: true`; still apply (offline IL cannot wait for a runtime condition;
    runtime gate is optional M4+ and not planned).
- **Conventional method names:** treat methods named exactly `Prefix`/`Postfix`/`Transpiler`/
  `Finalizer` (and `[HarmonyPrefix]` etc.) in classes with Harmony metadata as patches, per
  Harmony's `GetPatchType` (`AttributePatch.cs:56-78`).
- **`[HarmonyPatch(string)]` fix:** single string sets `MethodName` always (remove
  `LooksLikeTypeName` heuristic); two strings `(typeName, methodName[, MethodType])` set
  declaring type by `TypeByName` semantics; update `TypeNameOnlyPrefixPatch` fixture to use
  `[HarmonyPatch("FixtureTarget.Calculator", "Subtract")]` and add a regression fixture for a
  dotted method name (explicit interface implementation) to prove no misclassification.
- **Overload resolution:** keep current unambiguous/argumentTypes matching; emit `skipped`
  reason naming the candidates when ambiguous (matches Harmony's `AmbiguousMatch` failure);
  optionally support `MethodType.Enumerator` via `<MethodName>d__*` nested type `MoveNext`
  heuristic (same as Harmony's `AccessTools.EnumeratorMoveNext`) in a later step.

### 4.3 Attribute-plan completeness summary

Covered by M1/M4 above: reachability, categories, `[HarmonyTargetMethod(s)]`,
`[HarmonyPrepare]`, conventional names, single-string semantics, `[HarmonyBefore]`/`[HarmonyAfter]`
(scan from type + method attributes; merge into `HarmonyPatchInfo.Before/After` and plan),
`[HarmonyArgument]`, `argumentVariations` (`Ref`/`Out`/`Pointer` applied to `argumentTypes` for
overload resolution, currently ignored with a warning), `MethodType.Enumerator`/`Async`
(unsupported → clear reason), generic targets (unsupported v1 → clear reason; consider open
generic definition patching later), `[HarmonyPatchAll]` class attribute (apply to all declared
methods/ctors/properties of `declaringType`, or reject with reason if too large; preferred v1:
reject with reason).

### 4.4 Runtime handling of unsupported dynamic targets

Unchanged facade behavior is already the right policy: `NotPlanned`/`Unsupported` results log
`<harmony> [owner] … runtime Harmony patch is not supported in this no-JIT build (…)` and do
nothing (`HarmonyRuntimePatcher.cs:34-47`). Additions:

- Include the evaluated/unresolved status in the offline report and Analyzer gate so users
  see it before flashing the NRO (Analyzer `DYNAMIC_HARMONY_CALL` should become
  outcome-aware; see §6.7).
- Optional escape hatch: `patch-plan-extra.json` (hand-written registry entries) merged into
  the plan for mods whose `Harmony.Patch` is generated dynamically but whose target/patch
  methods are known to the user; `HarmonyPlanValidator` already accepts an entries array. This
  is a documented workaround, not a resolver feature.
- Runtime `Unpatch*`: stays a diagnostic no-op; document that patches are immutable once baked.
  (Generated per-patch enable flags are possible later via a runtime gate, as sketched in
  `smapi-aot.md` §4.6, but not part of this milestone.)

### 4.5 Plan / report representation

- Dynamic call sites that are resolved become normal entries (kind/priority/before/after/
  category/owner/target/patchMethod/status; `discovery` = `manual:…`). Unresolved call sites
  remain in the full plan `dynamicCalls` with `api`, `sourceType`, `sourceMethod`,
  `targetHint`, `status: "unsupported"`, `reason` including the evaluator's failing step and IL
  offset. Add `ownerId`/`resolvedTarget`/`resolvedPatchMethod`/`siteIlOffset` optional fields
  to `HarmonyPlanDynamicCall` for tooling.
- `HarmonyPatchInfo` gains: `Before`, `After`, `OwnerId` (nullable), `Discovery`, `Reachable`,
  `Conditional`, `Registration` (e.g. `attribute+PatchAll`, `manual:Harmony.Patch`),
  `ArgumentMappings`, `TargetResolution` (`attribute`/`targetMethod`/`targetMethods`).

---

## 5. Instance patches and EH targets

### 5.1 "Instance patches" — what is real, what to change

Evidence (Harmony 2.2.2 `AttributePatch.cs:36-40`, 2.3.3 `AttributePatch.cs:35-39`;
`MethodPatcher` invokes every patch with `emitter.Emit(OpCodes.Call, fix)` at `:895`, `:937`,
`:983`; Harmony 3 docs "Patches need to be static"; probe §7.2):

- Prefix/postfix/transpiler/finalizer patch methods **must be static** in real Harmony 2.x.
  Non-static throws `ArgumentException("Patch method … must be static")` at patch-registration
  time, so the whole patch class fails. A `[HarmonyPatch]`-annotated patch class can be a
  non-static class with static patch methods (fields/helper methods can be static). There is no
  per-object-instance patching in Harmony: detours are per-method; per-instance behavior is a
  runtime `if` on `__instance` inside a static patch.
- Therefore:
  1. Keep rejecting non-static patch methods, but classify them as a hard error
     (`unsupported` with reason `"Harmony requires static patch methods (real Harmony throws
     ArgumentException: Patch method … must be static); make the method static and pass state
     via __instance/__state/static fields"`), fix `Patcher/README.md:190-193` and
     `stage_bake.sh`/`mod-bake-stage.md:268`, and update the Analyzer message
     (`HARMONY_INSTANCE_PATCH_UNSUPPORTED`, `ModScanSession.cs:1166-1174`; keep severity Error
     with accurate text).
  2. **`__instance` on a static target:** real Harmony passes `null` (`MethodPatcher.cs:602-608`)
     instead of failing. Change `MethodInjector.cs:46-51` to bind `ldnull` (unless patch
     parameter is a value-type/`ref struct` form that cannot accept null → reject only those).
  3. **`__state` per patch class:** allocate one state local per distinct patch *declaring
     type* (`MethodPatcher.cs:164-172`); a postfix/finalizer reads the state of its own class's
     prefix. Existing fixtures `StateHighPriorityPrefix`/`StateLowPriorityPrefix`/
     `StateReadPrefix`/`StatePostfix`/`StateSkip*` are in different classes and currently assert
     the shared-local behavior (`V2Patches.cs:6-73`, `PatchApplierTests.cs` expectations);
     update them to one class per state group (and add a negative fixture asserting another
     class's postfix sees `default`). State type per class: first prefix/first consumer in that
     class; incompatible types within the class rejected as today.
  4. **`[HarmonyTargetMethod]` / `[HarmonyTargetMethods]` / `[HarmonyPatchAll]`:** resolve target
     method(s) through the site evaluator (§4.2). For manual `Patch(MethodBase original, …)`,
     `original` is evaluated statically; a `MethodInfo` target can be a virtual base or
     override — patching the declaring method body affects all virtual dispatches to that body
     (same as Harmony). Document that `m_o` "patch one object instance" is not a Harmony
     concept; `__instance` guards are the equivalent and work because the patch is injected
     into the method body with `ldarg.0`.
  5. **`__instance` value-type targets:** Patcher requires `ref T __instance` for struct
     targets (`TypeCompat.IsInstanceCompatible`); Harmony supports both by-value (`ldarg.0;
     ldobj`) and `ref` (`ldarg.0`) for structs (`MethodPatcher.cs:610-625`). Add by-value
     struct support (`ldarg.0; ldobj T`), keeping `ref T` as `ldarg.0`.

### 5.2 EH-aware injection (`Prefix`/`Postfix`/`Finalizer` on targets with exception handlers)

Current rejection (`PatchApplier.cs:614-619`) exists because:

- `MethodInjector.EmitWithoutFinalizers` inserts postfix blocks **before** `ret`
  (`:375-387`). If the `ret` is an EH boundary anchor (`TryEnd`/`HandlerEnd`/`FilterStart` =
  that instruction), inserting before it places the block inside the region; branches/leaves
  originally targeting `ret` get redirected to the block (`RedirectBranchTargets`), which can
  turn a `leave` into a jump **inside** a protected/handler region (invalid IL).
- `EmitWithFinalizers` (`:399-519`) wraps `[first instruction, handlerStart)` in an outer
  `try/catch` and turns every `ret` into `leave afterTry`. Existing `try`/`finally`/`catch`
  clauses nested inside that outer try are mostly legal, but the current code never dealt with
  anchors, filters, `endfinally`, or handler table ordering.

**Design: in-place `ret` replacement + a single method-end epilogue, always.** This unifies
the no-EH and EH paths (and is still correct for methods without EH):

1. **Locals.** If any prefix returns `bool`, any patch uses `__result`, any postfix exists, or
   finalizers exist on a non-void target, allocate one `__result` local of the return type
   (zero-initialized through `InitLocals = true`). Allocate per-class `__state` locals and one
   `__exception` local only when finalizers exist. Do not allocate when no patch needs them.
2. **Rewrite each original `ret` in place** (mutate the existing `Instruction` object and
   insert the rest after it, so every EH anchor and branch operand that references the old
   `ret` now references the first instruction of the replacement at the same position; never
   use `RedirectBranchTargets` for rets):
   - Reject only if the `ret` is inside a `finally`/`fault` handler (cannot `leave` out of
     finally; 0 such methods in the measured game assembly). `ret` inside a `try` or
     `catch`/filter handler is supported: it becomes `leave epilogue` (or `leave afterTry` with
     finalizers), which is legal out of try/catch handlers.
   - **No finalizers:** `stloc result` (non-void) then `leave epilogue` (void: `leave epilogue`
     only). If the method has no EH and no postfix/finalizer/prefix-skip returning early, no
     rewrite is needed at all.
   - **With finalizers:** the first instruction of the replacement is the postfix block (for
     non-void: `stloc result;` then postfix binding loads/calls; void: bindings/calls only),
     ending with `leave afterTry`. This matches the existing `EmitWithFinalizers` behavior
     (postfixes inside the outer try so finalizers see postfix exceptions) without inserting
     before the old `ret`.
3. **Prefix blocks:** insert at method entry (before the old first instruction), in reverse
   order as today so execution order is sorted order. Redirect branches that target the old
   first instruction to the prefix start (EH anchors are not touched; the old first instruction
   stays the `TryStart` of any original try, so prefixes execute before the original try, same
   as Harmony). `bool` prefix false path: run postfixes (use the skip-path postfix copy as
   today; result local already holds prefix's `ref __result` value or default) then jump to
   `epilogue` (no finalizers) or `leave afterTry` (finalizers). When finalizers exist, insert a
   fresh `nop` as the very first instruction and use it as the outer `TryStart` (prefixes
   inside the outer try; original first instruction keeps its own original EH anchors).
4. **Epilogue (no finalizers):** append `nop` (`epilogue`) after the last original instruction
   (outside all original EH regions), then the postfix blocks (each: load bindings with result
   local, state, args, fields; `call`), then `ldloc result; ret` (non-void) or `ret` (void).
   All normal-path and prefix-skip-path jumps land here. Postfixes therefore execute outside
   the original try/catch/finally regions (Harmony-equivalent: postfixes run after the copied
   body's EH completes; exceptions thrown by postfixes are not caught by the target's own
   handlers, but are still caught by the finalizer wrapper when finalizers exist because the
   wrapper encloses the epilogue? — No: with finalizers the epilogue-after-try is the finalizer
   code; postfixes stay inside the outer try at each ret as in step 2).
5. **Finalizer wrapper (with finalizers):**
   - `outerTryStart` = first `nop`/prefix instruction; `handlerStart` = new instruction after
     the last original instruction; append `handlerStart: stloc exception; leave afterTry;`
     then `afterTry: nop;` then finalizer calls in sorted order (bindings: `__exception`,
     `__result`, `__state`, `__instance`, args, fields), finalizer return/void/`ref Exception`
     handling exactly as today (`MethodInjector.cs:472-507`), then `if (exception != null)
     ldloc exception; throw; else return result`.
   - Add `ExceptionHandler { Catch, TryStart = outerTryStart, TryEnd = handlerStart,
     HandlerStart = handlerStart, HandlerEnd = afterTry, CatchType = System.Exception }`.
   - Defensive: if the instruction before `handlerStart` can fall through (normally the last
     original instruction is a rewritten `leave`/`throw`/`endfinally`), append `leave afterTry`
     so the outer try cannot fall into its handler.
   - Original rets are `... leave afterTry` (step 2), prefix-skip paths `... leave afterTry`;
     original inner handlers keep their own `endfinally`/`leave` and remain entirely inside
     `[outerTryStart, handlerStart)` (proper nesting). A `ret` inside an original catch handler
     becomes `leave afterTry` which exits both the inner handler and the outer try (legal).
   - Normal-path finalizers run after `afterTry` with `exception == null`; catch-path runs with
     the caught exception. This mirrors the existing simplified model (finalizer exceptions are
     not wrapped individually; `throw ex` loses original stack trace — optional improvement:
     `rethrow` when possible, as Harmony does, see `MethodPatcher.cs:216-250`).
6. **Handler table normalization:** order clauses deterministically by try-start index (and
   stable for ties), validate with `IlVerifier` (branch targets in method, EH boundary order,
   nesting/non-overlap, stack consistency), then Cecil write + re-read + (on hardware) Mono
   behavior test with a synthetic nested try/catch/finally fixture. Cecil writes clauses in
   list order; check both our order and Mono's expectations during M1 tests.
7. **Prefix/postfix/finalizer bindings on EH targets** are unchanged (they are locals,
   arguments, fields, result, state, exception). Note that `__instance`/`___field` in prefixes
   before a constructor's base call retains the existing verifier risk (constructor targets are
   currently allowed; keep as existing behavior, mention in limitations).

**Case study (real game shapes):** `GameLocation.draw(SpriteBatch)` has 657 instructions and
multiple try/finally regions; `Game1::_update` 1,507 instructions, one try/finally; both have
their `ret` after all handlers end. With the epilogue rewrite, prefix insertion at index 0 is
outside all regions, every `ret` → `stloc result; leave epilogue`, postfixes run at the
epilogue, and a finalizer wrapper nests the whole body inside one outer try/catch. No method
in the measured game assembly has a `ret` inside a protected region, so the common case needs
only steps 2–5.

### 5.3 Transpiler-produced EH

If the target originally had no EH but a transpiler inserts `ExceptionBlock`s, the group
emitter must check `body.HasExceptionHandlers` **after** transpiler import and use the same
EH-aware path. Block conversion/validation is in §3.2; `IlVerifier` runs after both import and
injection.

### 5.4 Plan representation for EH / instance patches

No registry schema change is required: `HarmonyPlanRegistry`/`HarmonyPlanValidator` ignore
unknown JSON fields. Add optional diagnostic fields to the Patcher entry model (tolerated by
both):

```jsonc
{
  "modId": "Author.Mod", "owner": "Author.Mod",
  "target": "StardewValley.GameLocation::draw(Microsoft.Xna.Framework.Graphics.SpriteBatch)",
  "targetAssembly": "Stardew Valley",
  "kind": "transpiler", "patchMethod": "Author.Mod.Patches:Draw_Transpiler",
  "priority": 400, "before": [], "after": ["Other.Mod"], "category": null,
  "discovery": "manual:Harmony.Patch",
  "status": "applied", "reason": null,
  "targetHadExceptionHandlers": true,
  "transpilerRun": { "chainIndex": 0, "instructionsBefore": 657, "instructionsAfter": 671,
                     "exceptionHandlersAfter": 5, "host": "harmony-2.3.3", "durationMs": 14 },
  "conditional": false, "registration": "manual:Harmony.Patch@Author.Mod.ModEntry:Entry IL_0042"
}
```

`discovery` should carry `attribute+PatchAll`, `attribute+PatchCategory:<cat>`,
`attribute+PatchClassProcessor`, `manual:Harmony.Patch`, `manual:PatchProcessor`,
`manual:PatchClassProcessor`.

---

## 6. Implementation plan

### 6.1 Files / projects to change

| Project | Change | New files (suggested) |
|---|---|---|
| `src/StardewMAPI.Nx.Patcher` (net11.0) | M0: plan-from-report CLI export, `--mods-dir` manifest UniqueID mapping, reflection-compatible target/patchMethod names (`/`→`+`), owner resolution, `[HarmonyBefore]`/`[HarmonyAfter]` scan + plan fields, Harmony-compatible sorter. M1: EH-aware injector (unify epilogue), `__instance` static→null, by-value struct `__instance`, per-class `__state`, conventional names, `[HarmonyPatch(string)]` fix, pass-through postfix, `__args`/`__runOriginal`/`__originalMethod` (if in scope M4; see below), `__resultRef` reject reason. M2: transpiler worker client + import + snapshot/rollback. M4: site evaluator, reachability/categories, `[HarmonyTargetMethod(s)]`/`Prepare`, `[HarmonyArgument]`, nested target fixes. | `Scanning/HarmonySiteEvaluator.cs`, `Models/HarmonySiteModels.cs`, `Patching/TranspilerHostClient.cs`, `Patching/TranspilerIlImporter.cs`, `Patching/EhAwareMethodInjector.cs` (or refactor `MethodInjector.cs`), `Planning/HarmonyPatchSorter.cs`, `Patching/CecilModuleCache.cs`, `Scanning/ManifestModIdResolver.cs`; link/extract `IlVerifier.cs` + `IlFormatting.cs` |
| `src/StardewMAPI.Nx.Patcher/Cli` | `plan --mods-dir`, `apply --mods-dir --transpiler-host --transpiler-timeout --no-transpilers --plan-out <json>`, new `export-plan --report <report> --scan <full-plan> --json <plan>`; help text. | — |
| `src/StardewMAPI.Nx.TranspilerHost` (new, net11.0 console + `Lib.Harmony 2.3.3`) | Worker: job/result JSON, per-job ALC + probe dirs + `0Harmony` redirect, `PatchProcessor.GetOriginalInstructions`, transpiler parameter binding/chain invocation, normalized serializer (tokens/labels/locals/blocks), timeouts/caps/errors. | `Program.cs`, `TranspilerJob.cs`, `TranspilerResult.cs`, `HarmonyHost.cs`, `IlSerializer.cs`, `TranspilerHost.csproj` |
| `external/Switch-Smapi` fork `upstream/SMAPI/src/0Harmony` (separate commit, coordinator submodule bump) | M3: reflection-emit-free `CodeInstruction`/`ExceptionBlock`/`ExceptionBlockType`/`CodeMatch`/`CodeMatcher`/`Transpilers`/`Code`/extensions; update scan policy; API parity probe. Optional: plan-backed `GetPatchInfo`; runtime discovery for `[HarmonyTargetMethod]` only for diagnostics. | `CodeInstruction.cs`, `ExceptionBlock.cs`, `CodeMatcher.cs`, `Transpilers.cs`, `Code.cs`, `CodeInstructionExtensions.cs`, etc. |
| `src/StardewMAPI.Nx.Baking` | No schema change required. Verify it embeds the **report-derived** plan; optionally record per-kind counts in `baked-catalog.json`. If mod DLLs are rewritten (2.3.3→2.2.2 `0Harmony` ref; optional transpiler body strip), reference rewritten copies (Patcher output dir) from the generated `BakedMods.csproj`. | — |
| `src/StardewMAPI.Nx.Analyzer` (+ `.Cli`) | M5: reference Patcher (or shared resolver); replace `HARMONY_TRANSPILER_UNSUPPORTED` with outcome-aware gate; accurate static-only message; conventional names downgraded; `DYNAMIC_HARMONY_CALL` becomes resolved/unresolved; add `[HarmonyPrepare]`/`[HarmonyTargetMethod]`/reverse-patch/unresolved messages. | `Internal/HarmonyGateEvaluator.cs` (or reuse Patcher public API) |
| `scripts/stage_bake.sh`, `scripts/README.md`, `scripts/aot-trim/mod-extras-roots.xml` | Pass `--mods-dir`; count transpilers/manual patches as supported; run `Patcher apply` with transpiler host + `--plan-out patch-plan.json` (or `export-plan`); pass report-derived plan to Baking; build/find worker DLL; AOT keeps mod roots (already) and facade surface (rooted when mod references it); link budget re-measure. | — |
| Tests `tests/StardewMAPI.Nx.Patcher.Tests`, new `tests/StardewMAPI.Nx.TranspilerHost.Tests` (or drive worker from Patcher tests) | New fixtures: EH targets (`try/catch/finally/filter`, nested, switch), semantics fixtures, transpiler mods compiled against real Harmony 2.2.2 + 2.3.3 (Lib.Harmony.Ref 2.3.3 already used by `FixtureMod`; add a 2.2.2 reference fixture via cached/bundled DLL), manual Patch/PatchProcessor/PatchClassProcessor mods, TargetMethod/Prepare/category/Before/After/nested-type fixtures, differential real-Harmony harness. | `Fixtures/FixtureModEh`, `Fixtures/FixtureModTranspiler`, worker tests |
| `docs/research/*`, `docs/plans/…` | Implementation agents update `harmony-stub-facade.md`/`mod-bake-stage.md`/`real-mod-test-subject.md`/this doc status; tick plan item. | — |

### 6.2 Schema additions

- `HarmonyPatchPlanEntry` (Patcher): fields above (`discovery` values, `before`/`after`
  populated, optional `targetHadExceptionHandlers`, `transpilerRun`, `conditional`,
  `registration`, `ownerKnown`). No change to SMAPI `HarmonyPlanRegistry` record required;
  registry and `HarmonyPlanValidator` already ignore extra fields (verified in
  `HarmonyPlanValidator.cs:142-190` and `HarmonyPlanRegistry.cs:223-235`).
- `HarmonyPatchPlan` (full plan): add `owners[]`, `dynamicCalls[]` extensions
  (`resolvedTarget`, `resolvedPatchMethod`, `ownerId`, `siteIlOffset`, `evaluationFailure`),
  `transpilerRuns[]` (per target: chain, host version, durations, instruction counts,
  exception-handler counts, status).
- `PatchApplicationReport` (Patcher): keep `Applied/Skipped/Unsupported/DynamicCalls/Errors`;
  add `TranspilerHostRuns`/`Warnings` as needed; `GeneratedAtUtc` stays report-only (not in
  plan).
- Worker job/result schemas: `stardewmapi-nx.transpiler-job/1`,
  `stardewmapi-nx.transpiler-result/1` (§3.2).

### 6.3 Determinism

- No timestamps/paths in plan entries; sort entries deterministically (target assembly, target
  string, kind order prefix/postfix/transpiler/finalizer, priority desc, owner, patchMethod);
  sort `dynamicCalls` by source type/method/offset. Existing `SerializeRegistry` already emits
  deterministic JSON for a given list; make the list order deterministic.
- Worker job ordering follows the sorted patch order; one job per target; JSON integer/float
  round-trip with invariant culture; result instruction list is fully deterministic for a
  deterministic transpiler. Worker duration is diagnostic only (report/full plan, not registry
  array if it would make `patch-plan.json` non-reproducible; keep durations out of the embedded
  plan or set `DurationMs` only in the apply report).
- IL output: existing Patcher preserves assembly MVID/timestamps behavior (Cecil writes without
  touching MVID); new locals/EH order deterministic; `patch-plan.json` normalized by
  `HarmonyPlanValidator` with `\n` and indentation (baked-mod-catalog.md §5).

### 6.4 Test strategy

1. **Unit tests (Patcher):**
   - EH-aware injection on synthetic targets compiled from C# fixtures: try/catch, try/finally,
     nested try/catch/finally, multiple return points, `switch`, loops where ret is after
     handlers; prefix/postfix/finalizer combinations; exception thrown in original/prefix/
     postfix and finalizer replacement/suppression; reflection execution of the patched
     assembly (existing `PatchApplierTests.Apply_PatchedTargetIl_ExecutesViaReflection`
     pattern). Assert `IlVerifier` clean + Cecil re-read.
   - Semantics: `__state` per patch class (including cross-class postfix sees default),
     `__instance` static → null, struct `__instance` by value/ref, conventional names,
     single-string `[HarmonyPatch]`, dotted method name, `[HarmonyBefore]/[HarmonyAfter]`
     ordering + cycle, per-target sorter.
   - Plan/contract: report-derived plan statuses (`applied` for actually applied patches),
     owner = manifest UniqueID / evaluated Harmony literal, nested type `+` target/patch string,
     round-trip through `HarmonyPlanJson`; ideally validate against the real SMAPI
     `HarmonyPlanRegistry.LoadFromJson`/`CheckRuntimePatch` in a host contract probe (reuse
     `harmony-probe` pattern; test project cannot reference SMAPI no-JIT DLL directly? it can
     copy/ref the built DLL in probe, as `getapi-proxies` tests did against real SMAPI).
2. **Site evaluator tests:** fixtures compiled against real Harmony 2.3.3 (and 2.2.2 via bundled
   DLL) using:
   - `harmony.Patch(AccessTools.Method(...), prefix: new HarmonyMethod(typeof(P), nameof(P.Prefix)))`,
     named/positional args, `postfix`, `transpiler`, `finalizer`, implicit conversions,
     `new HarmonyMethod(...) { priority = 500, before = ... }`, const helper / one-level helper;
   - `var p = harmony.CreateProcessor(original).AddPrefix(...).AddPostfix(...).Patch();`,
     `new PatchProcessor(harmony, original)...Patch()`;
   - `harmony.CreateClassProcessor(typeof(P)).Patch()`;
   - negative fixtures: runtime string-built target, `AccessTools.Method` with non-constant
     name, delegate/instance patch method, unresolved `HarmonyTargetMethod` iterator,
     `Prepare` non-constant → `unsupported` with actionable reasons (never silently applied).
3. **Transpiler worker tests (host, outside AOT):**
   - `CodeMatcher` + `ILGenerator.DefineLabel/DeclareLocal` + `AccessTools.Method` helper call
     (probe already prototyped this — turn into test);
   - chained transpilers, `List<CodeInstruction>` param, `Transpilers.MethodReplacer`/
     `Manipulator`, `CodeInstruction.Call(Type, name)`, `LoadField`, `CallClosure` static
     (accepted) vs captured closure (rejected with reason), throwing transpiler (error),
     timeout/infinite loop (worker killed, report), output with EH blocks preserved/inserted/
     malformed (rejected), labels on no instruction (rejected), transpiler emitting
     `HarmonyLib.FileLog` (rejected), `DebugLogger`.
   - Differential test: on host, apply the same prefix/postfix/finalizer fixtures with **real
     Harmony** (in-memory detour on a desktop-loaded copy) and with the offline Patcher (Cecil
     → load in collectable ALC); invoke both and compare results/exceptions across a matrix
     (including EH targets when real Harmony can patch them on desktop). For transpilers,
     execute the offline-transpiled target (Cecil-written DLL loaded in a new ALC on desktop
     .NET) and assert behavior, and compare the worker's transpiled instruction list against
     real Harmony's own patched method output where practical.
4. **Real game IL smoke (host, read-only, no game files committed):** run Patcher apply on
   temp copies of the installed `Stardew Valley.dll` with a synthetic prefix/postfix/transpiler
   mod targeting e.g. `GameLocation::draw` (finally regions) and `Game1::_update`; assert
   `IlVerifier` clean, assembly writes/re-reads, and method token/IL shape changed; do not
   execute the game. (Scratch probe `eh-scan`/`RunnerGame` already showed the target methods
   can be read on host.)
5. **AOT/link integration (toolchain image, serial):** bake a transpiler fixture mod + facade
   surface → `stage_aot.sh --extra-assemblies-dir --extra-library-trim` → `stage_link.sh`;
   confirm the mod's transpiler method body links/AOT-compiles (facade parity), the target IL
   contains the transpiled result, `.text` delta and CALL26 margin (currently 1.31 MiB,
   `mods-link-budget.md:449-454`) are recorded; NeXium boot with the mod executing the patched
   method.
6. **Real mod validation (blocked until a Harmony-using real mod is available):** repository
   only has NPCMapLocations (no Harmony; `real-mod-test-subject.md:34-37`, follow-ups
   `:60-62`). Need 1–2 real open-source or user-provided mods: one attribute/prefix-postfix
   mod, one manual-`harmony.Patch` mod, one transpiler mod (e.g. small QoL mod), each baked
   with Analyzer green → plan → AOT → hardware. Do not download mods into the repo; keep
   validation workspace under `%TEMP%`.

### 6.5 Ordering, dependencies, rough effort

| Milestone | Content | Depends on | Effort (rough) |
|---|---|---|---|
| **M0** Contract fixes | reflection-compatible target/patchMethod strings (`/`→`+`); manifest UniqueID → modId/owner (`--mods-dir`); report-derived plan export + `stage_bake.sh` wiring; `[HarmonyBefore]`/`[HarmonyAfter]` scan/plan + sorter; accurate static-only instance message + README fixes; `__state` decision noted (or fixed in M1) | — | 1–2 d |
| **M1** EH-aware injection + semantics | in-place ret replacement + epilogue injector, finalizer wrapper with existing EH, handler order/validation, `IlVerifier` reuse; `__instance` static→null, struct by value, per-class `__state`, conventional names, `[HarmonyPatch(string)]` fix, pass-through postfix, `__args`/`__runOriginal`/`__originalMethod`/`___0`/`[HarmonyArgument]` (split: args can slip to M4) | M0 | 2–4 d |
| **M2** Transpiler host + back-conversion | worker project + protocol; `PatchApplier` integration, snapshot/rollback, sorter chain; operand/token/label/local/EH conversion; policy for failed transpilers; tests + real-IL smoke | M0 (uses sorter/EH-aware post-injection from M1 for full combos) | 4–7 d |
| **M3** Facade transpiler surface + version retarget | stub API surface in `0Harmony` (separate fork branch/commit + submodule bump), scan-policy update, API-parity + link probes; Cecil `0Harmony` 2.3.x→2.2.2.0 ref retarget for modifiers; optional body strip | M2 for e2e fixture; can start in parallel | 3–5 d |
| **M4** Dynamic Harmony resolver + attribute completeness | site evaluator for `Harmony.Patch`/`PatchProcessor`/`PatchClassProcessor`; owner/target/HarmonyMethod resolution; reachability/categories/conditional; `TargetMethod(s)`/`Prepare`; `[HarmonyArgument]`/`argumentVariations`; plan/diagnostics; tests | M0; reuses M1 binder + M2 transpiler routing (resolved manual transpiler → host) | 4–7 d |
| **M5** Analyzer gates, docs, validation | outcome-aware gates, messages, user docs, real-mod validation + AOT/link/Nexium run, update plan/research docs | M0–M4 | 1–3 d |

Parallelization: M2 and M3 are a natural pair; M4 touches mostly new scanner/evaluator files
(disjoint from injector/worker) and can run concurrently after M0 with a second agent, as long
as both coordinate on `HarmonyPatchInfo`/`HarmonyPlanBuilder` (shared files) — sequence those
edits or assign one owner.

### 6.6 Risks / blockers

- **No Harmony-using real mod on disk** (only NPCMapLocations); real-mod acceptance (M5) is
  blocked until a mod is supplied. Synthetic fixtures + real-Harmony differential tests cover
  logic in the meantime.
- **Host game assembly loading** works on this Windows .NET 8 host; Linux/CI container path
  probed only in principle. ALC probing must tolerate case-insensitive/case-sensitive file
  systems and missing optional assemblies; failures must be clear diagnostics, not crashes.
- **Untrusted code execution** at build time (transpilers/helper static constructors); process
  isolation + timeout + size caps + opt-out; cannot fully sandbox without OS containers.
- **Host object graph → Cecil token mapping edge cases**: dynamic methods/closures, `calli`,
  generic method definitions on generic types, mods with duplicate/different assembly
  identities, transpilers emitting references to assemblies not present in probe dirs. Reject
  with reasons rather than emit bad IL; iterate on real-mod coverage.
- **EH handler table acceptance by Mono AOT** (ordering/nesting, filter/fault); only synthetic
  fixtures + the real game's Finally/Catch/Fault shapes can be tested before hardware; monitor
  `IlVerifier` + runtime.
- **Facade stub surface completeness**: missing any member used in a transpiler method body
  breaks AOT compile of that mod; API-parity + link probe required; `OpCode`/`ILGenerator`
  type references require redefining the facade IL scan policy (dynamic-code APIs forbidden,
  data/type references allowed).
- **AOT/CALL26 budget**: currently 1.31 MiB headroom on the trimmed NPCMapLocations extras set
  (`mods-link-budget.md:449-454`); transpiler/facade/mod code growth can exceed it. Measure per
  milestone; mitigations: minimal stub surface, ILLink where legal (mods are roots), lower
  trampoline pools if hardware allows, LLD path (already researched, mods-link-budget §4).
- **Harmony 2.3.3 vs 2.2.2 differences**: worker uses 2.3.3; a 2.2.2-compiled transpiler that
  hits a removed/renamed member fails on host; fallback to real 2.2.2 would need
  `MonoMod.Common 22.6.3.1` + `Mono.Cecil 0.11.4` (not currently in NuGet cache; bundled
  `0Harmony.dll` is). Document; add conditional second worker flavor only if real mods require.
- **Semantics drift found while implementing** (per-class `__state` vs fixtures, reachability
  defaults, skip-prefix rules): existing tests encode prototype behavior
  (`PatchApplierTests.cs:59-62`, `V2Patches.cs:6-73`, `PatcherCliTests.cs:72-84`); update tests
  alongside fixes and call out user-visible changes in release notes.
- **`stage_bake.sh` plan/filters**: `PLAN_SUPPORTED` currently only counts
  prefix/postfix/finalizer non-unsupported entries; must include transpilers and manual
  patches and must not treat a scan-plan `skipped` as "not supported".

### 6.7 Analyzer gates and user documentation

Current gates (as read `ModScanSession.cs:1125-1220`, `:721-734`):

| Current issue | Current | Proposed |
|---|---|---|
| `HARMONY_TRANSPILER_UNSUPPORTED` (Error) | Blocks every transpiler mod | Replace with `HARMONY_TRANSPILER_OFFLINE_EXECUTION` (Info/Warning: "transpiler will be executed at build time by the offline host; verify result") and make the **apply report** authoritative (`Unsupported` reasons fail/degrade); optionally scan the transpiler body for known-unsupported constructs (captured `CallClosure`, `FileLog`, unknown Harmony members) → Warning/Error. |
| `DYNAMIC_HARMONY_CALL` (Error) | Blocks every `harmony.Patch`/`PatchAll` call | Outcome-aware using the same evaluator: resolved `Patch`/`PatchProcessor`/`PatchAll` sites → Info (`HARMONY_MANUAL_PATCH_OFFLINE`, target resolved); unresolved → Error (`HARMONY_DYNAMIC_CALL_UNRESOLVED`) with failing reason; unresolved `Unpatch*`/`ReversePatch` → Error/Warning. |
| `HARMONY_INSTANCE_PATCH_UNSUPPORTED` (Error) | Text says offline Patcher only emits static | Keep Error; reword: "Harmony requires static patch methods — real Harmony throws ArgumentException 'Patch method … must be static'; use `__instance`/`__state`/static fields." |
| `HARMONY_NON_ATTRIBUTE_PATCH` (Error) | Convention-only methods blocked | Info/remove once Patcher supports conventional names. |
| `HARMONY_REVERSE_PATCH_UNSUPPORTED` (Error) | Correct | Keep Error with the existing remediation. |
| `HARMONY_PATCH_ARGUMENT_UNSUPPORTED` (Error) | List `__instance/__result/__state/__exception/__0..N/___field` | Update to the M1/M4 supported set (`__args`, `__runOriginal`, `__originalMethod`, `[HarmonyArgument]`, pass-through postfix, by-value struct `__instance`, `___N` index). |
| `HARMONY_PATCH_RETURN_TYPE_UNSUPPORTED` (Error) | Postfix only void | Allow pass-through postfix return type == first parameter type. |
| (new) `HARMONY_PREPARE_DYNAMIC`, `HARMONY_TARGETMETHOD_UNRESOLVED`, `HARMONY_PATCH_NOT_REACHABLE` | — | Warning for conditional/unresolved `Prepare`/`TargetMethod`, Info/Skipped for attribute classes with no registration call; `HARMONY_PATCH_NOT_REACHABLE` Info when default skip policy is on. |
| (new) `HARMONY_TRANSPILER_HOST_UNTRUSTED` | — | Info/Warning reminding that mod transpiler code runs on the build machine in a worker process with timeout; `--no-transpilers` opt-out. |

User docs: update `src/StardewMAPI.Nx.Patcher/README.md` (supported subset, plan export,
EH/transpiler/dynamic tables), `scripts/README.md` (`stage_bake.sh` flags, worker prerequisite,
plan-from-report), `THIRD_PARTY_NOTICES.md` (Lib.Harmony MIT), `docs/research/harmony-stub-facade.md`
(facade surface update), `docs/research/mod-bake-stage.md` (new counts/behavior), and this doc's
status after implementation. Users should see one plain line per unsupported patch in
`patcher-plan.log`/plan `reason` with a remediation hint; `HarmonySummaryCommand` should show
applied counts consistent with the report-derived plan.

### 6.8 Explicitly out of scope / impossible under full AOT

- Runtime detours/JIT, runtime transpilers, runtime `Harmony.Patch` targets not statically
  resolvable (computed from config/game state/reflection/strings), patches on dynamically
  loaded or generated assemblies, runtime assembly loading.
- Runtime unpatching/enabling/disabling (baked IL is immutable); optional runtime gate for
  statically discovered conditional patches is not in this milestone.
- Reverse patches (`ReversePatcher`/`[HarmonyReversePatch]`); Harmony 1.x; `[HarmonyDelegate]`
  execution; `AccessTools.FieldRefAccess`/`MethodDelegate` in the facade; generic patch
  methods/types; open generic target patching; closed generic targets; `MethodType.Enumerator`/
  `Async` (could be added later via state-machine heuristic); `[HarmonyPatchAll]` expansion.
- Transpiler `CallClosure` with captured closures/`DynamicMethod` operands, `calli`/`CallSite`
  operands, transpilers depending on initialized runtime game/mod state.
- Patching BCL/runtime assemblies not AOT-compiled by the toolchain (only game/SMAPI/mod
  assemblies that are build inputs can be rewritten offline).
- Host sandboxing beyond separate process + timeout/size limits (OS-level sandboxing not
  planned).

---

## 7. Evidence appendix (probes run for this design, 2026-12-21)

All probes are outside the repo under
`C:\Users\DreadLord\AppData\Local\Temp\opencode\transpiler-design\`; no game files were copied
into the repository; no shared-tree builds were run.

### 7.1 `eh-scan` — Cecil scan of the installed desktop game assembly

Input: `C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Stardew Valley.dll`
(6,268,416 B, `Stardew Valley, Version=1.6.15.24356`, SHA-256
`7f1e5b8e58d2758b78570ba771bbeb03d33522f62188bf6c32edf0cf626deaee`).

```text
types=1886 (nested=932) methods=18367 withBody=17741
withExceptionHandlers=1749 (9,9% of body methods) handlerClauses=2643 kinds=[Finally=2361, Fault=20, Catch=262]
withSwitch=637 withEhAndSwitch=134
big(>=200 insns)=1035 bigWithEh=388 (37,5%)
methodsWithRetInsideProtectedRegion=0
StardewValley.Crop::harvest | body=1038 insns | eh=none
StardewValley.Farmer::draw | body=494 insns | eh=Finally
StardewValley.Farmer::Update | body=806 insns | eh=none
StardewValley.Game1::loadForNewGame | body=311 insns | eh=Finally
StardewValley.Game1::_update | body=1507 insns | eh=Finally
StardewValley.Game1::drawHUD | body=1244 insns | eh=Finally
StardewValley.Game1::drawMouseCursor | body=377 insns | eh=Finally
StardewValley.GameLocation::draw | body=657 insns | eh=Finally
StardewValley.NPC::draw | body=338 insns | eh=none
StardewValley.Object::draw | body=1315 / 316 insns | eh=none
StardewValley.Utility::pickFarmEvent | body=12 insns | eh=none
StardewValley.TerrainFeatures.Tree::draw | body=590 insns | eh=Finally
StardewValley.Menus.InventoryPage::draw | body=953 insns | eh=Finally
StardewValley.Menus.ShopMenu::draw | body=1107 insns | eh=Finally
```

(Nested types in Cecil appear as `StardewValley.Event/DefaultCommands`, confirming the `/` vs
reflection `+` plan-string mismatch.)

### 7.2 `probe` — real Harmony transpiler execution on a fixture target (.NET 8)

Fixtures: `GameLike.Target.Compute(int)` (List foreach → `finally`, `switch`, `continue`) and
`Add(int,int)`; `ProbeMod233` compiled against real `Lib.Harmony 2.3.3` net8.0 `0Harmony.dll`
(SHA-256 `4b5f44764316c833a3b1d184ba6f1df275c86a181cc595ec403a01049d1d6fb5`);
`ProbeMod222` compiled against the bundled real 0Harmony 2.2.2.0
(SHA-256 `4c5497325157c3855c45119098f34eff6009613db0e2e9c245a7ff46bc45da89`); Runner references
real 2.3.3 and redirects any `0Harmony` request via `AssemblyLoadContext.Default.Resolving`.

```text
Harmony loaded: 0Harmony, Version=2.3.3.0, Culture=neutral, PublicKeyToken=null @ …\Runner\bin\Release\net8.0\0Harmony.dll
--- mod@2.3.3 on Target.Compute
original: count=55 labels=9 blocks=[17:BeginExceptionBlock(Object),49:BeginFinallyBlock(Object),52:EndExceptionBlock(Object)]
  operandTypes=[RuntimeConstructorInfo:1,RuntimeMethodInfo:8,Label:9,LocalBuilder:3,SByte:2,RuntimeType:1]
transpiler1 Compute_Transpiler(IEnumerable`1 instructions, ILGenerator generator)
after t1: count=66 labels=10 blocks=[17:BeginExceptionBlock(Object),49:BeginFinallyBlock(Object),52:EndExceptionBlock(Object)]
  operandTypes=[RuntimeConstructorInfo:1,RuntimeMethodInfo:10,Label:10,LocalBuilder:8,SByte:2,RuntimeType:1,Int32:1,CodeInstruction:1]
transpiler2 Compute_Transpiler2(List`1 instructions)
after t2: count=66 labels=10 blocks=[17:BeginExceptionBlock(Object),49:BeginFinallyBlock(Object),52:EndExceptionBlock(Object)]
--- mod@2.3.3 on Target.Add
original: count=8 labels=0 blocks=[]  head=[ldarg.0 | ldarg.1 | ldarg.2 | add | stfld Target::Last | ldarg.0 | ldfld Target::Last | ret]
after t1: count=10 labels=0 blocks=[] head=[ldc.i4 7 | call static System.Void ProbeMod.Log::Touch(System.Int32 x) | ldarg.0 | …]
mod222 refs 0Harmony: 0Harmony, Version=2.2.2.0, Culture=neutral, PublicKeyToken=null
--- mod@2.2.2 -> redirected to 2.3.3 on Target.Compute
transpiler1 Compute_Transpiler222(IEnumerable`1 instructions, ILGenerator generator)
after t1: count=57 labels=9 blocks=[17:BeginExceptionBlock(Object),49:BeginFinallyBlock(Object),52:EndExceptionBlock(Object)]
BadInstancePatch: ArgumentException: Patch method System.Void ProbeMod.BadInstancePatch::Prefix() must be static
```

What it proves: real Harmony 2.3.3 runs on the .NET host; `GetOriginalInstructions` yields
`CodeInstruction`s with labels, locals, reflection operands and `ExceptionBlock`s;
`CodeMatcher` + `DefineLabel` + `DeclareLocal` + `AccessTools.Method` transpilers execute and
chain; a mod compiled against real 2.2.2.0 runs against 2.3.3.0 through the ALC redirect; a
non-static patch method is rejected by real Harmony with `must be static`.

### 7.3 `RunnerGame` — real game assembly methods read with real Harmony (.NET 8)

```text
loaded Stardew Valley, Version=1.6.15.24356, Culture=neutral, PublicKeyToken=null; refs=33
StardewValley.Crop::harvest: harvest(Int32,Int32,HoeDirt,JunimoHarvester,Boolean) -> insns=1038 labels=98 blocks=[]
StardewValley.GameLocation::draw: draw(SpriteBatch) -> insns=657 labels=74 blocks=[12:BeginExceptionBlock,21:BeginFinallyBlock,24:EndExceptionBlock,34:BeginExceptionBlock,43:BeginFinallyBlock,46:EndExceptionBlock,86:BeginExceptionBlock,104:BeginFinallyBlock,107:EndExceptionBlock,115:BeginExceptionBlock …]
StardewValley.Game1::_update: _update(GameTime) -> insns=1507 labels=267 blocks=[237:BeginExceptionBlock,255:BeginFinallyBlock,258:EndExceptionBlock]
StardewValley.Utility::pickFarmEvent: pickFarmEvent() -> insns=12 labels=1 blocks=[]
StardewValley.Farmer::draw: draw(SpriteBatch) -> insns=494 labels=49 blocks=[480:BeginExceptionBlock,489:BeginFinallyBlock,492:EndExceptionBlock]
```

No game method was executed; this is reflection/IL reading only. It shows the host worker can
address real game targets with real Harmony, and confirms the EH block distribution (`finally`
regions inside the hot draw/update methods).

### 7.4 Reference facts checked directly

- Harmony 2.3.3 NuGet `LICENSE`: `MIT License, Copyright (c) 2017 Andreas Pardeike`;
  `monomod.common` nuspec: `<license type="expression">MIT</license>`.
- Bundled real `0Harmony.dll` 2.2.2.0 assembly references include `MonoMod.Common 22.6.3.1`,
  `Mono.Cecil 0.11.4.0`, `System.Text.Json 5.0.0.0`; Lib.Harmony 2.3.3 net8.0 references only
  BCL + `System.Text.Json 8.0.0.0` (easier host engine).
- Real Harmony source lines cited above were read from the scratch decompiles of those exact
  binaries (`harmony-real-src` = 2.2.2.0; `harmony233-src` = 2.3.3.0).

### 7.5 Verification of this document

No build/test was run in the shared repository for this task (only this new file was created).
Probe commands/outputs are as recorded in §7.1–7.3. The design's recommended path is validated
at the "feasibility probe" level; the implementation milestones define the acceptance tests
(§6.4) that still have to be written and run.
