# Plan-contract fixes — apply-derived plan embedding, manifest UniqueID owners, nested type names

Status: **implemented and verified (2026-12-21)**; no submodule change required.
Scope: plan item M0 of [`transpiler-harmony.md`](transpiler-harmony.md) §0.5 / §2.3 (P15): the
plan-contract bugs found in the offline Harmony plan flow (Patcher → `stage_bake.sh` → Baking →
no-JIT 0Harmony facade / `HarmonyPlanRegistry`).

Repository state: main `64ccc49` (shared working tree, uncommitted changes listed in §8),
submodule `external/Switch-Smapi` at `c3eaa12` (**not modified**). Scratch/evidence:
`C:\Users\DreadLord\AppData\Local\Temp\opencode\plan-contract\`.

Related documents: [`transpiler-harmony.md`](transpiler-harmony.md) §1.1, §2.3, §7;
[`baked-mod-catalog.md`](baked-mod-catalog.md) §5; [`mod-bake-stage.md`](mod-bake-stage.md);
[`harmony-stub-facade.md`](harmony-stub-facade.md).

---

## 0. TL;DR

| # | Root cause (before) | Fix |
|---|---|---|
| 1 | `stage_bake.sh` ran `Patcher apply` but kept embedding the **scan-only** `patch-plan.json` (`FromScan` never emits `Applied`); every supported patch was recorded `skipped` in the baked catalog, so runtime `CheckRuntimePatch` returned `NotPlanned`/`Skipped` for patches that were actually injected into the game IL. | `Patcher apply` gained `--plan-out <registry.json>` / `--full-plan-out <full.json>` which write `HarmonyPlanBuilder.FromReport(report, resolver)` (applied/skipped/unsupported + resolved targets + owners). `stage_bake.sh` passes both flags for generated plans and reloads plan counts from the apply-derived `patch-plan-full.json` before baking/`bake.json`; `bake.json.patcherPlan.derivedFromApply` records it. Plan-only (`PLAN_SUPPORTED == 0`) and `--patch-plan` flows keep their old behaviour (scan-only stays `skipped`; provided plan is copied verbatim). |
| 2 | `Owner` / `ModId` was the source assembly simple name (`FixtureMod`), but the facade sends `owner = Harmony.Id` (normally `ModManifest.UniqueID`). Registry lookup is exact owner match, so a mod whose assembly name differs from its UniqueID never matched. | New `ModOwnerResolver`: scans `manifest.json` recursively (`UniqueID`, `EntryDll`); maps the entry DLL's assembly name (and other DLLs in the same mod folder, when not ambiguous) to the UniqueID. CLI `plan` / `apply` accept `--mods-dir <mods>` and feed the resolver to `HarmonyPlanBuilder`; both `ModId` and `Owner` (registry key = `EffectiveOwner`) are the manifest UniqueID. Unmapped assemblies (no manifest / ambiguous claims) fall back to the assembly simple name. |
| 3 | Resolved targets/patch methods were exported with Mono.Cecil full names (`ContractTarget.Outer/Inner`), while the facade formats runtime targets from reflection (`ContractTarget.Outer+Inner`). Exact target match failed for nested types. | New `HarmonyTypeNames` canonicalizes `/` → `+` at the export boundary: `PatchApplier` resolved targets (`ResolvedTargetType`, `ResolvedTargetMethod`), `HarmonyPlanBuilder` (`target`, `patchMethod`, `targetType`, `targetParameters`, dynamic-call `sourceType`/`targetHint`). Baking's `HarmonyPlanValidator.Normalize` also canonicalizes `target`, `patchMethod`, `targetType`, `targetParameters` on the copied/embedded plan, so even an older `/`-spelled plan is repaired before embedding. |
| 4 | Adjacent: entries rejected before target resolution (e.g. transpilers) carried an unresolved scan target without parameter types, so even an apply-derived plan reported `NotPlanned` instead of `Unsupported`; plan entry order depended on report grouping (`applied` then `skipped` then `unsupported`). | `PatchApplier.ProcessPatches` best-effort resolves the target signature for `Unsupported` entries (status and `OutputAssemblyPath=null` unchanged; never injected). `HarmonyPlanBuilder.FromScan`/`FromReport` sort entries and dynamic calls deterministically (owner, patch method, kind, target, status; two apply runs produce byte-identical plan JSON). |

No `external/Switch-Smapi` change is needed: the facade's reflection format (`+`) is the canonical
one and Patcher/Baking now emit it. See §7 for submodule notes/caveats.

---

## 1. Root causes in detail

1. **Scan-only plan embedded after apply.** `Patcher plan` only scans attributes
   (`HarmonyPlanBuilder.FromScan`): `ClassifyScanOnly` marks transpilers / instance patch methods /
   bad return types `Unsupported` and everything else `Skipped` with reason *"not applied: plan
   built from scan results only"*. `Patcher apply` wrote only `patch-application-report.json`.
   `scripts/stage_bake.sh` ran `plan` → `apply` → `baking generate --patch-plan patch-plan.json`,
   so the catalog embedded the scan-only array. The report-derived plan API
   (`HarmonyPlanBuilder.FromReport`) existed but was never wired to the CLI or the stage.
2. **Owner = assembly simple name.** The CLI had no manifest awareness; `ResolveModId` fell back
   to `info.SourceAssembly`. The runtime facade (`HarmonyRuntimePatcher.HandlePatch`) sends
   `owner = harmony.Id`; `HarmonyPlanRegistry.TryGetEntry` indexes by `(EffectiveOwner, Target, Kind)`
   with an exact, case-sensitive owner match (empty owner matches any). Mismatch → `NotPlanned`.
3. **Nested type separators.** `PatchApplier` built `ResolvedTargetMethod` from Cecil
   `declaringType.FullName` and `ParameterType.FullName` (`Outer/Inner`); the scanner stored
   `[HarmonyPatch(typeof(Outer.Inner))]` as `ContractTarget.Outer/Inner`. `HarmonyTargetFormatter`
   in the facade uses reflection `Type.FullName` (`Outer+Inner`). Registry target comparison is
   exact → nested targets never matched. Target strings also carry parameter types, so nested
   parameter types (`TakesInner(Outer/Inner)`) had the same problem.
4. **Unsupported entries without resolved signature.** `PatchApplier.ProcessPatches` rejected
   transpilers / instance methods / bad returns *before* `TryResolvePatch`, so the report/plan kept
   the scan target `Type::Method()` (empty parameter list) instead of the resolved
   `Type::Method(System.Int32,System.Int32)`. Runtime lookup therefore returned `NotPlanned`, not
   `Unsupported`. Scan-only plans also have no resolved overloads (documented: scan-only entries
   with attribute-supplied parameter lists can only report `Skipped` for the scan-shaped target).
5. **Ordering.** `FromReport` emitted entries grouped by status (applied → skipped → unsupported),
   which differs from scan order and from a second run's report order; plan bytes were not stable.

---

## 2. Patcher changes

| File | Change |
|---|---|
| `src/StardewMAPI.Nx.Patcher/Planning/HarmonyTypeNames.cs` (new) | `NormalizeTypeName`, `NormalizeTarget`, `NormalizePatchMethod`: `/` → `+`. Target (`Type::Method(P1,P2)`) and patch-method (`Type:Method`) syntax has no other `/`, so one replacement canonicalizes the declaring type and nested parameter types. |
| `src/StardewMAPI.Nx.Patcher/Planning/ModOwnerResolver.cs` (new) | `FromModsDirectory(dir)` / `FromManifestFiles(paths)` → assembly simple name → manifest `UniqueID`. Rules: recursive `manifest.json` discovery (case-insensitive `UniqueID`/`EntryDll`, comments/trailing commas tolerated); nested manifest directories are separate mods; the manifest `EntryDll` claims its assembly first (actual assembly name via `AssemblyName.GetAssemblyName`, file stem fallback); other DLLs in the same mod folder claim only if no entry DLL claims the name; a name claimed by more than one mod is left unmapped (fallback to assembly name); unreadable/native DLLs are ignored. `Resolve`, `TryGetOwner`, `AsModIdResolver()`, `OwnersByAssembly`. |
| `src/StardewMAPI.Nx.Patcher/Planning/HarmonyPlanBuilder.cs` | `BuildEntry` normalizes `target`, `patchMethod`, `targetType`, `targetParameters` and `FormatScanTarget`; `ToDynamicCall` normalizes `sourceType`/`targetHint`. `FromScan` and `FromReport` share `SortEntries` (ModId, Owner, PatchMethod, Kind, Target, Status) and `SortDynamicCalls` (ModId, SourceType, SourceMethod, Api, TargetHint) for deterministic output. `FromScan` still never emits `Applied`. |
| `src/StardewMAPI.Nx.Patcher/Patching/PatchApplier.cs` | `ResolvedTargetType` / `ResolvedTargetMethod` use `HarmonyTypeNames` (nested declaring and parameter types). `Unsupported` entries rejected by `ValidatePatchMethodBasic` get a best-effort `TryResolvePatch` for the report signature (`ResolvedTargetType`/`ResolvedTargetMethod`/`TargetAssemblyPath`) while `OutputAssemblyPath` stays `null`, the original rejection `Reason` is kept, and the patch is still never injected. |
| `src/StardewMAPI.Nx.Patcher/Cli/Program.cs` | `plan`: new `--mods-dir <dir>` (resolver → `FromScan`). `apply`: new `--mods-dir <dir>`, `--plan-out <out.json>` (registry array), `--full-plan-out <out.json>` (full plan object). With either plan-out flag the report is converted by `HarmonyPlanBuilder.FromReport(report, resolver?.AsModIdResolver())`; resolved owners are logged (`Mod owners: Assembly -> UniqueID`). Usage text updated. |

CLI contract after the fix:

```
plan <mod.dll...> [--json <out.json>] [--full-json <out.json>] [--mods-dir <dir>]
apply --mod <dll...> --target-dir <dir> --output-dir <dir> [--report <out.json>]
      [--mods-dir <dir>] [--plan-out <out.json>] [--full-plan-out <out.json>]
```

`--mods-dir` is optional everywhere: without it (or for assemblies not covered by a manifest)
owners fall back to the assembly simple name, preserving previous CLI behaviour and tests.

---

## 3. Baking changes

`src/StardewMAPI.Nx.Baking/Internal/HarmonyPlanValidator.cs`: `Normalize` now writes each entry
through `WriteCanonicalEntry`, which rewrites string values of `target`, `patchMethod`, `targetType`
and each string element of `targetParameters` with `/` → `+` (case-insensitive key match, original
key casing/order preserved, unknown fields and all other fields — `reason`, `owner`, `modId`,
`before`, `after`, `category`, `discovery`, `arguments` — copied verbatim). Existing plans that
already use `+` are unchanged (idempotent). The canonicalized array is what is copied to
`catalog/patch-plan.json`, embedded in `BakedModCatalog.g.cs` (`IBakedHarmonyPlanProvider.HarmonyPlanJson`)
and counted by `patchPlanEntryCount`.

---

## 4. `scripts/stage_bake.sh` changes

* Step (b) `Patcher plan` command gets `--mods-dir "$MODS_DIR"`.
* Step (c), when a **generated** plan has `PLAN_SUPPORTED > 0`: `Patcher apply` is invoked with
  `--mods-dir "$MODS_DIR" --plan-out "$OUTPUT_DIR/patch-plan.json" --full-plan-out "$OUTPUT_DIR/patch-plan-full.json"`.
  After the report is parsed and the written targets are hashed, the script validates both
  apply-derived files, sets `PLAN_FULL_REL="patch-plan-full.json"`, reloads `PLAN_*` counts from
  `patch-plan-full.json` and sets `PLAN_DERIVED_FROM_APPLY=1` (log:
  `Patch plan re-derived from apply report: entries=… applied=… skipped=… unsupported=…`).
  `APPLY_REASON` keeps the pre-apply supported count (`_plan_supported_before_apply`).
* `--patch-plan` (provided) flow: apply still runs with `--mods-dir` but **without** `--plan-out`;
  the provided `patch-plan.json` is kept as-is (log: `Provided patch plan kept as-is …`),
  `PLAN_DERIVED_FROM_APPLY=0`.
* Plan-only / no supported patches: apply does not run; `patch-plan.json` stays the scan-only
  array (entries `skipped`/`unsupported`), `PLAN_DERIVED_FROM_APPLY=0`.
* `bake.json`: `patcherPlan.derivedFromApply` (bool); `patchApplication.command` shows
  `--mods-dir <mods-dir>` and, when derived, `--plan-out … --full-plan-out …`; the plan note is
  selected from the actual flow (apply-derived / scan-only / provided / empty). Final log line
  prints `derivedFromApply=$PLAN_DERIVED_FROM_APPLY`.
* Dry-run prints the new `plan`/`apply` commands and the re-export explanation.
* Header/help comments updated (outputs, step 2–3).

Artifacts: no new files; `patch-plan.json` / `patch-plan-full.json` are re-derived in place and
`patcher-apply.log` captures the apply + plan-export stdout.

---

## 5. Schema / before-after examples

Fixture: `PlanContractMod.dll` (assembly name ≠ manifest `UniqueID` `Author.PlanContract`, manifest
`EntryDll: PlanContractMod.dll`) with nested targets (`ContractTarget.Outer+Inner`,
`ContractTarget.Outer+Deep+Deeper`), a nested patch type
(`PlanContractMod.PatchContainer+NestedPrefixPatchInNestedType`), a nested parameter type
(`ContractTarget.Outer::TakesInner(ContractTarget.Outer+Inner)`), a missing target and a
transpiler; plus a manifest-only `PlainMod` (`Author.PlainMod`, no Harmony patches). Produced by
the pre-fix Patcher (built from `git archive HEAD` in scratch) vs the fixed Patcher.

**Before** — scan-only plan that `stage_bake.sh` embedded after `Patcher apply` (apply injected 7
patches; plan still says 8 skipped / 1 unsupported, owner = assembly, `/` nested names):

```json
{
  "modId": "PlanContractMod",
  "owner": "PlanContractMod",
  "target": "ContractTarget.Outer/Inner::NestedAdd()",
  "targetAssembly": "PlanContractTarget",
  "kind": "prefix",
  "patchMethod": "PlanContractMod.NestedPrefixPatch:Prefix",
  "priority": 400,
  "before": [],
  "after": [],
  "discovery": "attribute",
  "status": "skipped",
  "reason": "not applied: plan built from scan results only; build the plan from a patch application report to record applied patches",
  "targetType": "ContractTarget.Outer/Inner",
  "targetMethod": "NestedAdd",
  "targetParameters": [],
  "arguments": [ "a" ]
}
```

**After** — apply-derived plan written by `Patcher apply --plan-out … --mods-dir …` and embedded
by Baking (7 applied / 1 skipped / 1 unsupported):

```json
{
  "modId": "Author.PlanContract",
  "owner": "Author.PlanContract",
  "target": "ContractTarget.Outer+Inner::NestedAdd(System.Int32,System.Int32)",
  "targetAssembly": "PlanContractTarget",
  "kind": "prefix",
  "patchMethod": "PlanContractMod.NestedPrefixPatch:Prefix",
  "priority": 400,
  "before": [],
  "after": [],
  "discovery": "attribute",
  "status": "applied",
  "targetType": "ContractTarget.Outer+Inner",
  "targetMethod": "NestedAdd",
  "targetParameters": [],
  "arguments": [ "a" ]
}
```

Nested patch type: `"patchMethod": "PlanContractMod.PatchContainer+NestedPrefixPatchInNestedType:Prefix"`.
Nested parameter type: `"target": "ContractTarget.Outer::TakesInner(ContractTarget.Outer+Inner)"`,
`"targetParameters": [ "ContractTarget.Outer+Inner" ]` (from explicit `[HarmonyPatch(..., new[] { typeof(Outer.Inner) })]`;
`targetParameters` remains the attribute-supplied list only).
Transpiler: `"status": "unsupported"`, `"target": "ContractTarget.Outer::OuterAdd(System.Int32,System.Int32)"`
(resolved signature now recorded; previously `Outer::OuterAdd()`).
Missing target: `"status": "skipped"`, `"target": "ContractTarget.Outer::NoSuchMethod()"` (unresolved, attribute-supplied parameter list).

**Plan-only mode** (`Patcher plan` without apply; what stage_bake embeds when no apply runs):
same owners (`Author.PlanContract`) and `+` names, but all supported patches `skipped` and targets
carry the attribute-supplied parameter list (`ContractTarget.Outer+Inner::NestedAdd()`,
`ContractTarget.Outer::TakesInner(ContractTarget.Outer+Inner)`). This is honest: nothing was
applied, and a scan-only plan cannot resolve overloads.

`bake.json` excerpt from the real stage run (§6.3):

```json
"patcherPlan": {
  "source": "generated",
  "derivedFromApply": true,
  "path": "patch-plan.json",
  "fullPath": "patch-plan-full.json",
  "log": "patcher-plan.log",
  "attributePatchCount": 6,
  "appliedCount": 5,
  "skippedCount": 0,
  "unsupportedCount": 1,
  "supportedNonDynamicCount": 5,
  "transpilerCount": 1,
  "dynamicCallCount": 0
},
"patchApplication": {
  "mode": "applied", "ran": true, "applicablePatches": 5,
  "applied": 5, "skipped": 0, "unsupported": 1, "patchedGameDiffers": true,
  "command": "StardewMAPI.Nx.Patcher.Cli apply --mod <mod dlls> --target-dir <game-dir> --output-dir <output-dir>/patched-game --report <output-dir>/patch-application-report.json --mods-dir <mods-dir> --plan-out <output-dir>/patch-plan.json --full-plan-out <output-dir>/patch-plan-full.json"
}
```

`notes[4]`: `"patch-plan.json was re-derived from patch-application-report.json after Patcher apply: applied entries carry status applied, owner = mod manifest UniqueID and reflection-style type names (Outer+Inner), so the embedded HarmonyPlanRegistry reports AlreadyApplied for them."`

---

## 6. Verification and evidence

### 6.1 Unit tests

* `dotnet test tests\StardewMAPI.Nx.Patcher.Tests\StardewMAPI.Nx.Patcher.Tests.csproj -c Release --nologo`
  → **34 passed, 0 failed** (25 before; 9 new in `PlanContractTests.cs`, plus 1 updated assertion in
  `PatchApplierTests.Apply_TranspilerPatch…` for the resolved unsupported signature).
* `dotnet test tests\StardewMAPI.Nx.Baking.Tests\StardewMAPI.Nx.Baking.Tests.csproj -c Release --nologo`
  → **78 passed, 0 failed** (77 before; 1 new nested-name/canonicalization test).
* `bash -n scripts/stage_bake.sh` → exit 0 (Git Bash).

New Patcher fixtures under `tests/StardewMAPI.Nx.Patcher.Tests/Fixtures/`:
`PlanContractTarget` (`ContractTarget.Outer`, `Outer+Inner`, `Outer+Deep+Deeper`, `Outer.TakesInner(Inner)`)
and `PlanContractMod` (7 static patches: nested prefix/postfix/string-prefix, deep prefix, outer
finalizer, nested patch type prefix, `TakesInner` prefix with explicit nested `argumentTypes`;
1 transpiler; 1 missing-target skip).

`tests/StardewMAPI.Nx.Patcher.Tests/PlanContractTests.cs` links the **actual**
`external/Switch-Smapi/upstream/SMAPI/src/SMAPI/Hosting/HarmonyPlanRegistry.cs` (plus
`Newtonsoft.Json` 13.0.3, already in the NuGet cache) and asserts through the real registry
(`HarmonyPlanRegistry.Reset/LoadFromJson/CheckRuntimePatch/TryGetEntry/CountApplied/GetSummary`):

| Case | Request | Result |
|---|---|---|
| top-level + finalizer | `Author.PlanContract`, `ContractTarget.Outer::OuterAdd(System.Int32,System.Int32)`, `finalizer` | `AlreadyApplied` |
| nested target (`Outer+Inner`) prefix/postfix/string-prefix, with and without `patchMethod` | `ContractTarget.Outer+Inner::NestedAdd(System.Int32,System.Int32)` | `AlreadyApplied` |
| double-nested target | `ContractTarget.Outer+Deep+Deeper::DeepValue(System.Int32)` | `AlreadyApplied` |
| nested patch type | patch method `PlanContractMod.PatchContainer+NestedPrefixPatchInNestedType:Prefix` | `AlreadyApplied`; `TryGetEntry` returns that exact entry |
| nested parameter type | `ContractTarget.Outer::TakesInner(ContractTarget.Outer+Inner)` | `AlreadyApplied` |
| owner = assembly simple name | `PlanContractMod` | `NotPlanned` |
| skipped missing target | `ContractTarget.Outer::NoSuchMethod()` | `Skipped` |
| transpiler | `OuterAdd` + `transpiler` | `Unsupported` |
| non-patch mod (`Author.PlainMod`) / unknown target | any | `NotPlanned`; no entries for that owner |
| scan-only plan (plan without apply) | scan-shaped target `…::NestedAdd()` | `Skipped`; resolved target `…(System.Int32,System.Int32)` → `NotPlanned` |

Also covered: resolver maps multiple assemblies per mod (`PlanContractMod`, `PlanContractTarget` →
`Author.PlanContract`), unrelated/unknown assembly fallback, ambiguous assembly claims left
unmapped, `--mods-dir` omitted → assembly-name owners, missing `--mods-dir` → exit 1, invalid
option combinations → exit 2, deterministic plan JSON across repeated apply runs.

Baking test (`HarmonyPlanTests.Generate_WithCecilNestedTypeNames_CanonicalizesPlanAndEmbeddedJsonForRuntimeLookup`):
a plan with `StardewValley.Event/DefaultCommands::DoThing(System.Int32,StardewValley.Event/Inner)`,
`Author.Nested.Patches/Container:Prefix`, `targetType`/`targetParameters` with `/` and a second
already-`+` entry → copied `patch-plan.json` and the `HarmonyPlanJson` verbatim literal extracted
from `BakedModCatalog.g.cs` contain `+` names, no `/`, preserve unknown diagnostic fields and are
idempotent for `+` input. (The real-registry assertions for the embedded JSON shape live in
`PlanContractTests`; linking `Newtonsoft.Json` into Baking.Tests was avoided because its DLL in the
test output directory would be auto-added as a sibling reference to `StubSmapi` and break three
unrelated `<Private>false</Private>` count assertions.)

### 6.2 Host probe against the real built SMAPI registry + 0Harmony facade

Scratch: `C:\Users\DreadLord\AppData\Local\Temp\opencode\plan-contract\probe\` (`dotnet run -c Release`).
It loads the built `external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll`
and `external/Switch-Smapi/upstream/SMAPI/src/0Harmony/bin/Release/0Harmony.dll`, calls
`HarmonyPlanRegistry.LoadFromJson(<plan>)`, wires `HarmonyRuntimeBridge.CheckPatch/LogDiagnostic`
to `HarmonyPlanRegistry.CheckRuntimePatch` (the same wiring as
`HarmonyRuntimeIntegration.ConfigureBridge`; the prebuilt SMAPI DLL in the submodule bin folder is
older than `HarmonyRuntimeIntegration.cs`, see §7), and calls the real facade
`new HarmonyLib.Harmony(owner).PatchAll(PlanContractMod.dll)` / `(PlanContractEntry.dll)`.
Targets are computed by reflection (`Type.FullName`, `+`) in the probe, not copied from the plan.

| Embedded plan | Registry summary | `CheckRuntimePatch` (13 cases) | Facade `PatchAll` diagnostics |
|---|---|---|---|
| **Before**: pre-fix scan-only plan (`old/patch-plan.json`) | `Pre-applied 0 Harmony patches from 0 mods; 8 skipped; 1 unsupported.` | all 13 `NotPlanned` (even `Author.PlanContract` + reflection target) | 9 `NotPlanned`, **0 already-applied** |
| **Plan-only**: new scan-only plan (`new/scan-plan.json`) | `Pre-applied 0 …; 8 skipped; 1 unsupported.` | `Skipped` for explicit-arg/missing-target scan targets; `NotPlanned` for resolved targets | 2 `Skipped`, 7 `NotPlanned`, 0 already-applied |
| **After**: apply-derived plan (`new/patch-plan.json`) | `Pre-applied 7 Harmony patches from 1 mod; 1 skipped; 1 unsupported.` | 7 `AlreadyApplied` (nested prefix/postfix/string-prefix, deep nested, outer finalizer, nested patch type, nested parameter type), 1 `Skipped`, 1 `Unsupported`, assembly-name owner `NotPlanned`, non-patch owner `NotPlanned`, Cecil `/` spelling `NotPlanned` | 7 `is already applied offline; skipped runtime patch`, 1 `Unsupported`, 1 `Skipped`; wrong-owner `Harmony("PlanContractMod")` → 9 `NotPlanned` |
| **stage_bake run**: `HarmonyPlanJson` extracted from `BakedModCatalog.g.cs` | `Pre-applied 5 Harmony patches from 1 mod; 1 unsupported.` | nested prefix/postfix, deep nested, finalizer, nested patch type → `AlreadyApplied`; transpiler → `Unsupported`; assembly-name owner / non-patch owner → `NotPlanned` | real `Harmony("Author.PlanContractEntry").PatchAll(PlanContractEntry.dll)`: 5 already-applied, 1 `Unsupported` |

Full probe output: `C:\Users\DreadLord\AppData\Local\Temp\opencode\plan-contract\probe-output.txt`.

### 6.3 `scripts/stage_bake.sh` runs (Git Bash, scratch workdir)

Fixture built in scratch: `PlanContractEntry.dll` (SMAPI stub `Mod` entry + 5 supported
prefix/postfix/finalizer patches + 1 transpiler), manifest `UniqueID: Author.PlanContractEntry`,
`EntryDll: PlanContractEntry.dll`; fake game dir with `Stardew Valley.dll` (a dummy managed
assembly) + `PlanContractTarget.dll`; SMAPI = built no-JIT output; `--no-compile
--no-patch-newtonsoft`; 0Harmony facade explicit.

* `--dry-run`: exit 0; prints `Patcher plan … --mods-dir …`, `apply … --mods-dir … --plan-out …
  --full-plan-out …` and the apply-derived explanation; nothing written.
* Real run (Harmony fixture): exit 0.
  `Planned 6 attribute patch(es) (applied: 0, skipped: 5, unsupported: 1)` → `Applied: 5, Skipped: 0,
  Unsupported: 1, Target assemblies written: 1` → `Patch plan re-derived from apply report:
  entries=6 applied=5 skipped=0 unsupported=1 supportedNonDynamic=5 transpilers=1 dynamic=0` →
  `PatchedGameDiffers=1` → `baking: Patch plan: 6 entries -> patch-plan.json` → final log
  `patch plan: source=generated derivedFromApply=1 entries=6 applied=5 skipped=0 unsupported=1 …`.
  `catalog/patch-plan.json` and `BakedModCatalog.g.cs.HarmonyPlanJson`: 6 entries, 5 `applied`,
  owner `Author.PlanContractEntry`, nested targets `ContractTarget.Outer+Inner::NestedAdd(System.Int32,System.Int32)`
  and `ContractTarget.Outer+Deep+Deeper::DeepValue(System.Int32)`, no `/` in targets; `bake.json`
  as shown in §5.
* Real run (no-patch mod `PlainEntry`, no Harmony attributes): exit 0; `Planned 0 attribute
  patch(es)` → `Patch application passthrough: … passthrough copy` (apply not run) →
  `patch plan: source=generated derivedFromApply=0 entries=0 …` / `patch application:
  mode=passthrough ran=0 patchedGameDiffers=0`; `baked-catalog.json` + `bake.json` written.

Environment note (pre-existing, not changed): on this Windows host Git Bash resolves `python3` to
DevKitPro's MSYS2 Python 3.15, which does not see `export`ed variables from Git Bash, so the
`bake.json` writer sees empty `BAKE_*` env with that interpreter; native Windows Python emits CRLF
on stdout, which breaks the `$(...)` count parsing. The runs above used a scratch `python3` shim
(native Windows Python with LF + forward-slash stdout) in `plan-contract/pybin/`; on Linux/container
(and WSL) Python behaves normally. No script change was made for this host quirk.

---

## 7. Submodule (`external/Switch-Smapi`) notes — no change required

* **No submodule edit or commit.** The facade's reflection naming (`+`) is canonical; Patcher and
  Baking canonicalize to it. `StardewModdingAPI/Hosting/HarmonyPlanRegistry.cs` and
  `0Harmony/HarmonyRuntimePatcher.cs` are untouched.
* Pre-existing caveat (documented in `transpiler-harmony.md` §2.3): `HarmonyPlanRegistry.TryGetEntry`
  with a non-empty `patchMethod` falls back to `matches[0]` when no exact/suffix match exists, so a
  wrong patch method for the right `(owner, target, kind)` still resolves to the first entry. With
  the canonical `+` patch-method strings exact matches now hit first; tightening the registry is
  optional and belongs to the submodule (`HarmonyPlanRegistry.cs:287-292`).
* Observation: the prebuilt `external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll`
  on this machine predates `HarmonyRuntimeIntegration.cs` (no `HarmonyRuntimeIntegration` type in
  the DLL; `EmbeddedEntry.Run` in that binary also predates the bridge wiring). The submodule
  headers/source at `c3eaa12` do contain it. Rebuilding the no-JIT SMAPI DLL is a build-step
  follow-up for whoever runs hardware bakes (not a source change, and not done here to avoid
  touching shared build outputs).
* Facade target/patch-method formats confirmed by the probe: `Namespace.Type::Method(ParamType1,…)`
  with reflection `FullName` (`+` for nested types, including parameter types) and
  `Declaring.Type:Method` with `+` for nested patch types.

---

## 8. Remaining gaps / follow-ups (not in this change)

1. **Constructed generic parameter/declaring types**: reflection `Type.FullName` for a constructed
   generic includes assembly-qualified arguments (`List`1[[System.Int32, System.Private.CoreLib, …]]`),
   while Cecil emits `List`1<System.Int32>`. `/`→`+` fixes nested types only; generic instance
   parameters/declaring types still won't match. Needs assembly-qualification formatting (or a
   runtime-side normalization) — separate item.
2. **Scan-only plans** cannot resolve target overloads; their targets use attribute-supplied
   parameter lists (`Type::Method()` unless `argumentTypes` was given). They are only embedded when
   no `Patcher apply` runs (0 supported patches), where `Skipped`/`NotPlanned` diagnostics are
   accurate. Unresolved skipped entries in apply-derived plans (target method/type missing) keep
   the same attribute-supplied form.
3. **Owner resolution** maps assembly → manifest `UniqueID`. A mod that constructs
   `new Harmony("<other id>")` and patches manually is still not matched (manual patch sites /
   static Harmony-ID literal evaluation is M4 in `transpiler-harmony.md`); attribute patches are
   assumed to be registered with the mod's UniqueID.
4. **`--patch-plan` (provided)**: stage_bake keeps the user-provided plan verbatim even if
   `Patcher apply` runs; apply outcomes are only in `patch-application-report.json` (documented in
   `bake.json.notes` and the log). A user-supplied plan that should be embedded as applied must
   already carry `applied` statuses or be produced by `apply --plan-out`.
5. **Transpilers/dynamic Harmony/EH targets** remain unsupported/unplanned (separate milestones).
6. **`targetParameters`** remains the `[HarmonyPatch(..., argumentTypes)]`-supplied list (empty when
   omitted), matching its documented meaning; the resolved parameter types are in `target`.

---

## 9. Files changed (uncommitted; shared tree)

Modified:
* `scripts/stage_bake.sh`
* `src/StardewMAPI.Nx.Patcher/Cli/Program.cs`
* `src/StardewMAPI.Nx.Patcher/Patching/PatchApplier.cs`
* `src/StardewMAPI.Nx.Patcher/Planning/HarmonyPlanBuilder.cs`
* `src/StardewMAPI.Nx.Baking/Internal/HarmonyPlanValidator.cs`
* `tests/StardewMAPI.Nx.Patcher.Tests/PatchApplierTests.cs`
* `tests/StardewMAPI.Nx.Patcher.Tests/StardewMAPI.Nx.Patcher.Tests.csproj` (links `HarmonyPlanRegistry.cs`, `Newtonsoft.Json` 13.0.3)
* `tests/StardewMAPI.Nx.Baking.Tests/HarmonyPlanTests.cs`

Added:
* `src/StardewMAPI.Nx.Patcher/Planning/HarmonyTypeNames.cs`
* `src/StardewMAPI.Nx.Patcher/Planning/ModOwnerResolver.cs`
* `tests/StardewMAPI.Nx.Patcher.Tests/PlanContractTests.cs`
* `tests/StardewMAPI.Nx.Patcher.Tests/Fixtures/PlanContractTarget/{PlanContractTarget.csproj,Targets.cs}`
* `tests/StardewMAPI.Nx.Patcher.Tests/Fixtures/PlanContractMod/{PlanContractMod.csproj,Patches.cs}`
* `docs/research/plan-contract-fixes.md` (this file)

Not touched: `src/StardewMAPI.Nx.GamePatcher/*`, `src/StardewMAPI.Nx.Cli/*`, `src/native/*`,
READMEs, `docs/plans/*`, other docs, `external/Switch-Smapi`.
