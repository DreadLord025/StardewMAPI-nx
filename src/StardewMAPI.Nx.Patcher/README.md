# StardewMAPI.Nx.Patcher (prototype v2)

Offline Harmony patch scanner/patcher prototype for the no-JIT Switch target.
It scans mod assemblies with Mono.Cecil, finds attribute and convention-named patches and dynamic
`Harmony` calls, applies a supported subset of static prefix/postfix/finalizer
patches to target assemblies before Mono AOT, exports a Harmony patch plan in
the SMAPI no-JIT `HarmonyPlanRegistry` JSON contract, and writes a JSON report.

> Prototype with explicit limitations. See "Supported subset" and "Limitations"
> below. The CLI project lives in `Cli/` so every file for this component stays
> under `src/StardewMAPI.Nx.Patcher/`.

## Projects

- `StardewMAPI.Nx.Patcher.csproj` - scanner, applier, plan builder, report models (net11.0).
- `Cli/StardewMAPI.Nx.Patcher.Cli.csproj` - CLI (assembly name `StardewMAPI.Nx.Patcher.Cli`).
- `../StardewMAPI.Nx.CecilIl` - shared Mono.Cecil `IlVerifier`/`IlFormatting` (also used by GamePatcher).
- `../StardewMAPI.Nx.TranspilerHost` - out-of-process offline transpiler worker (net8.0 exe,
  `Lib.Harmony` 2.3.3): executes `[HarmonyTranspiler]` chains with real Harmony on the build host and
  returns normalized IL. Built automatically in the solution; the CLI looks for
  `StardewMAPI.Nx.TranspilerHost.dll` next to itself (or `--transpiler-host` /
  `STARDEWMAPI_NX_TRANSPILER_HOST`). Requires the .NET 8 runtime on the builder (Harmony 2.3.3's
  MonoMod `CecilILGenerator` does not work on .NET 9+ where `LocalBuilder` is abstract).
- `tests/StardewMAPI.Nx.Patcher.Tests` - NUnit tests with synthetic
  `FixtureTarget` / `FixtureMod` projects (compile-time `Lib.Harmony.Ref`
  attributes), including reflection execution of patched targets, plus
  `FixtureTargetTranspiler`/`FixtureModTranspiler` (net8.0 transpiler fixtures) and
  `FixtureEhTarget`/`FixtureEhMod` (exception-handler targets).

## CLI

```text
StardewMAPI.Nx.Patcher.Cli scan <mod.dll...> [--json <out.json>]
StardewMAPI.Nx.Patcher.Cli plan <mod.dll...> [--json <out.json>] [--full-json <out.json>] [--mods-dir <dir>]
StardewMAPI.Nx.Patcher.Cli apply --mod <dll...> --target-dir <dir> --output-dir <dir> [--report <out.json>]
    [--mods-dir <dir>] [--plan-out <out.json>] [--full-plan-out <out.json>]
    [--transpilers] [--no-transpilers] [--transpiler-host <dll>] [--transpiler-timeout <seconds>]
```

- `scan` writes the `PatchScanResult` JSON when `--json` is given, otherwise
  prints it to stdout.
- `plan` exports the scan result in the `HarmonyPatchPlanEntry` JSON shape
  expected by SMAPI no-JIT `HarmonyPlanRegistry.LoadFromJson` (a JSON array,
  camelCase field names, camelCase string enums such as `"prefix"`,
  `"applied"`). When `--json` is omitted the array is printed to stdout.
  `--full-json` additionally writes the full plan object `{ "entries": [...],
  "dynamicCalls": [...] }` so unsupported/not-planned dynamic Harmony calls are
  listed alongside the registry entries. Scan-only export marks patches that are
  known to be unsupported offline (transpilers, instance patch methods, invalid
  return types) as `unsupported` and all other patches as `skipped` (nothing has
  been applied in a scan-only run).
- `apply` scans the mods, applies patches to target assemblies found under
  `--target-dir`, and writes patched copies of modified target assemblies to
  `--output-dir`. The report defaults to
  `<output-dir>/patch-application-report.json`. `--transpilers` opts in to
  executing `[HarmonyTranspiler]` chains at build time in the offline worker
  (off by default; without it transpilers stay `unsupported`). The worker runs
  once per target method with `--transpiler-timeout` seconds (default 30),
  `--transpiler-host` overrides the worker DLL path, and a failing/timed-out
  chain is reported `unsupported` with the worker's reason while other patch
  kinds on the same target still apply. Applied transpiler entries carry a
  `transpilerRun` diagnostics object in the report.
- Exit codes: `0` success, `1` IO/processing errors (also listed in
  `report.errors`), `2` usage error.

## Scanner

Detects, by attribute full name (so any Harmony reference/shim works):

- `[HarmonyPatch]` variants on types and methods: `typeof(T)` target, `TypeName`
  string target (the two-string `(typeName, methodName[, MethodType])`
  constructor, and a single string containing `.`/`+`/`,`/`` ` ``), method name,
  parameter types, `MethodType`, plus multiple attributes merged (type then
  method). Method-level `[HarmonyPatch]` without a class-level attribute works.
- `[HarmonyPrefix]`, `[HarmonyPostfix]`, `[HarmonyTranspiler]`,
  `[HarmonyFinalizer]`, `[HarmonyPatchCategory]`, `[HarmonyPriority]`.
- Dynamic calls to `HarmonyLib.Harmony.Patch`, `PatchAll`,
  `PatchAllUncategorized`, `PatchCategory`, `Unpatch`, `UnpatchAll`,
  `UnpatchCategory` (recorded with offset, call site, and nearest
  `ldstr`/`ldtoken` target hint; never applied offline).

`HarmonyPatchInfo` records source assembly/path/type/method, static flag, patch
kind, priority (default 400), category, target type name / assembly /
assembly-qualified name, target method name and `MethodType`, target parameter
types, patch parameter names/types/return type, special argument names
(`__instance`, `__result`, `__state`, `__exception`, `___field`, `__0`..), and
`OriginalInstructions` (the patch method's IL instruction listing).

If a mod directory does not ship `0Harmony.dll` (e.g. reference-only builds),
the resolver supplies an in-memory Harmony enum stub so Cecil can decode
custom attribute blobs.

## Patcher (supported subset)

Supported static prefix/postfix/finalizer patch methods only:

- **Prefix**: returns `void` (always runs original) or `bool`. Mirrors Harmony's
  `__runOriginal` model: a bool prefix result is stored in a run-original local
  (initialized `true`); prefixes whose `PrefixAffectsOriginal` is true (bool
  return, `out`/byref parameter, or a non-value-type parameter other than
  `__instance`/`__originalMethod`/`__state`) are skipped once it is `false`,
  while non-affecting prefixes still run; after all prefixes the original body
  is skipped when it is `false`. Postfixes/finalizers still run on the skip path
  and see `__runOriginal == false`; the skip path returns the result local
  (default or whatever `ref __result` set).
- **Postfix**: returns `void`, or a pass-through value whose return type equals
  its first parameter type (Harmony `AddPostfixes`: that first parameter receives
  the current `__result`, the return value replaces it). Injected before
  **every** `ret` in the target method (multiple return points handled) and once
  on the prefix-skip path. Void postfixes run before pass-through postfixes
  regardless of priority, preserving each group's sorted order (Harmony
  `AddPostfixes(false)` then `AddPostfixes(true)`).
- **Finalizer**: static method returning `System.Exception` (null suppresses the
  exception, non-null replaces/rethrows it) or `void` (swallows). The target
  body (prefixes, original, postfixes) is wrapped in a `try`/`catch
  System.Exception` region; finalizers run after the postfixes on the normal
  path (with `__exception = null`) and after catching an exception on the error
  path. Multiple finalizers run in sorted order, each seeing the previous
  exception; a `ref Exception __exception` finalizer can replace/suppress the
  exception directly. When an exception is suppressed the method returns the
  current/default result local. Finalizer parameters may include
  `__exception` (by value as `Exception`/`object`, or `ref Exception`),
  `__state`, `__result`, `__instance`, original target parameters, `__N`
  positionals and `___field`.
- **`__state`**: one `__state` local is created **per patch declaring type**
  (Harmony `MethodPatcher`: `privateVars[fix.DeclaringType]`), shared by that
  class's prefix/postfix/finalizer methods; different patch classes get
  independent state locals. A prefix may declare `__state` by value (reads the
  current state) or `ref`/`out` (writes it); postfixes and finalizers may
  declare `__state` by value or `ref`. Within one patch class the first state
  declaration (prefixes, then postfixes, then finalizers) defines the local type
  and other state parameters in the same class must match it exactly, otherwise
  that patch is reported `unsupported` with a reason. The local is
  default-initialized before prefixes run.
- Patch parameters may be any subset of:
  - `__instance` (instance target; on a `static` target Harmony passes `null`;
    for value-type targets pass `ref T`, `T` by value, or `object`; class
    targets also accept `ref T`),
  - `__result` (non-void target; by value or `ref`),
  - `__state` (prefix/postfix/finalizer as above),
  - `__exception` (finalizers only; by value or `ref Exception`),
  - `__args` (`object[]` snapshot created at method entry, boxed arguments;
    after every patch call that declares `__args`, elements are written back
    into by-value and byref/out argument slots),
  - `__runOriginal` (bool; reads the current run-original flag),
  - `__originalMethod` (`MethodBase`/`MemberInfo`/`object`; `ldtoken` +
    `MethodBase.GetMethodFromHandle`),
  - original target parameters by name (case-sensitive, then case-insensitive),
    including `[HarmonyArgument]` renames on the parameter, patch method or
    patch class (`GetArgumentIndex`: parameter attribute, method attribute
    `NewName`, type attribute `NewName`, then name), by value or `ref`/`out` (a
    `ref`/`out` patch parameter bound to a by-value target argument receives the
    address of the argument slot; a byref target argument and a `ref` patch
    parameter share the caller's reference),
  - `__0`, `__1`, ... positional target parameters (by value or `ref`/`out`),
  - `___fieldName` (instance or static field, including private fields; by value
    or `ref`; walks the target's base-type chain) and `___N` (the N-th declared
    field of the target's declaring type, Harmony `DeclaredField(type, index)`),
- Patch discovery: a class-level Harmony attribute (`[HarmonyPatch]`, ...) plus
  either a role attribute (`[HarmonyPrefix]`/`[HarmonyPostfix]`/
  `[HarmonyTranspiler]`/`[HarmonyFinalizer]`) or Harmony's conventional method
  name (`Prefix`/`Postfix`/`Transpiler`/`Finalizer`, exact case). Role selection
  follows Harmony `AttributePatch.GetPatchType`: fixed order Prefix, Postfix,
  Transpiler, Finalizer, first role whose name equals the method name or whose
  role attribute is present. `[HarmonyPatch(string)]` is always a method name;
  only `[HarmonyPatch(string typeName, string methodName)]` sets a type name.
  Plan entries record `discovery: "attribute"` or `"convention"`.
- Patch method return value / parameters are validated against target types
  before any IL is modified. Patch kinds declared on the same method and
  multiple `[HarmonyPatch]` attributes are merged; priority follows Harmony
  (`HarmonyMethod.Merge`: max of class and method priorities when both are set).
- Ordering: per patch kind and target, patches are ordered by Harmony's
  `PatchSorter` model: priority descending (registration tie-break is
  deterministic: source assembly/type/method), then the `[HarmonyBefore]`/
  `[HarmonyAfter]` owner dependency graph (cycles are culled from the least
  important waiting patch). Owner IDs are the manifest UniqueID mapped with
  `--mods-dir` / `PatchApplyOptions.ModsDirectory`, or manifests found next to
  the mod assemblies, falling back to the assembly simple name. Plan entries
  carry `before`/`after`. Prefix blocks preserve that order; postfixes are
  chained in that order (void group before pass-through group); finalizers are
  chained in that order in the wrapping epilogue.
- Target resolution: target assembly by `TargetAssembly` name, or search all
  target assemblies for the type; target type by normalized full name; target
  method by name / `MethodType` (`Normal`, `Getter`, `Setter`, `Constructor`,
  `StaticConstructor`) and optional parameter type list. Inherited methods are
  resolved within the same module only.
- Output safety: each target assembly is rewritten in memory; patches are
  validated before IL mutation; rewritten file is written to a temp file in the
  output directory, sanity-read with Cecil, then atomically moved into place.
  If an assembly fails, none of its patches are reported as applied and no
  patched file is written. Applied entries carry `outputAssemblyPath`, target
  signature, reason, and warnings (non-public patch methods/types).

### Plan export (`HarmonyPlanRegistry` contract)

`HarmonyPlanBuilder` (library API) and the CLI `plan` command convert scan
results or application reports into the SMAPI no-JIT patch-plan shape without
referencing SMAPI:

- `HarmonyPlanBuilder.FromScan(PatchScanResult, modIdResolver?)` - one
  `HarmonyPatchPlanEntry` per attribute patch plus a `HarmonyPlanDynamicCall`
  per dynamic call. Known-unsupported patches are `Unsupported`; the rest are
  `Skipped` (no target was resolved or patched). Target strings come from
  `[HarmonyPatch]` metadata (parameter types only when supplied via
  `argumentTypes`).
- `HarmonyPlanBuilder.FromReport(PatchApplicationReport, modIdResolver?)` - same
  entries with derived `Applied`/`Skipped`/`Unsupported` statuses, resolved
  target signatures such as `Type::Method(System.Int32)`, and reasons.
- Entries carry `modId`, `owner`, `target`, `targetAssembly`, `kind`,
  `patchMethod`, `priority`, `before`, `after`, `category`, `discovery`,
  `status`, `reason` (camelCase JSON, camelCase string enum values). Extra
  diagnostic fields (`targetType`, `targetMethod`, `targetParameters`,
  `arguments`) are emitted too and ignored by `HarmonyPlanRegistry`. By default
  `modId`/`owner` are the source assembly simple name; pass a resolver to map
  assemblies to manifest UniqueIDs.
- Dynamic Harmony calls are listed in `HarmonyPatchPlan.DynamicCalls` (and in
  `--full-json` output) with `modId`, `sourceType`, `sourceMethod`, `api`,
  `targetHint`, `status: "unsupported"` and a reason; they are never planned as
  applied.
- `HarmonyPlanJson` provides the camelCase serializer/deserializer and file
  writers (`SerializeRegistry`, `SerializePlan`, `WriteRegistryFile`,
  `WritePlanFile`).

Skipped/Unsupported (reported with reason, never applied):

- Transpilers without `--transpilers` (`unsupported`). With `--transpilers`, transpilers with
  invalid signatures (non-static, generic, non-`IEnumerable<CodeInstruction>` return,
  non-Harmony parameter types, assembly not on disk) are `unsupported` up front; valid chains
  run in the worker and are either `applied` (with `transpilerRun` diagnostics) or
  `unsupported` with the worker/import error (throwing transpiler, timeout, unsupported
  parameter binding, dynamic-method operand, malformed blocks, undefined/duplicate label,
  unresolvable operand, IL verification failure).
- Instance patch methods, generic patch methods/types, unsupported prefix/
  postfix/finalizer return types (`unsupported`: prefix not void/bool, postfix
  not void and without a first parameter equal to the return type, finalizer not
  void/`System.Exception`; pass-through postfix on a void target or with a
  return type different from the target's return type).
- Unsupported Harmony arguments (`__resultRef`, unknown `__*`, `__exception`
  outside finalizers, `__instance` of value type on a static target, `object&`
  struct `__instance`), missing injected fields/indices, incompatible parameter
  types, incompatible `__state` types within one patch class (`unsupported`).
  Target byref/pointer returns remain unsupported.
- Target method/type/assembly not found, ambiguous overloads, target with no IL
  body (`skipped`).
- Generic target methods/types, unsupported target return types (`unsupported`).
  Targets with existing exception handlers are supported by the EH-aware
  injector; only a `ret` inside a finally/fault/filter region is rejected when
  postfix/finalizer injection has to rewrite returns.
- Dynamic Harmony calls are listed separately in `report.dynamicCalls` (and the
  plan's `dynamicCalls`) and are never applied.

## Limitations (prototype v2)

- Transpilers run offline only when `--transpilers` is passed and the
  `StardewMAPI.Nx.TranspilerHost.dll` worker + .NET 8 runtime are available. The
  worker imports the transpiled IL before prefix/postfix/finalizer injection;
  a failing chain leaves the original body untouched and is reported
  `unsupported` (degraded mode). `calli`/`CallSite`, dynamic methods
  (`CodeInstruction.CallClosure` with a captured closure), open generic
  operands and transpilers depending on initialized game/mod runtime state are
  not supported. The no-JIT `0Harmony` facade still lacks the transpiler API
  surface (`CodeInstruction`, `CodeMatcher`, `Transpilers`, …), so baked mods
  that contain transpiler method bodies still need the facade surface +
  `0Harmony` version retarget before they link/AOT-compile.
- Dynamic `Harmony.Patch`/`Unpatch` calls are reported/planned as unsupported,
  never executed offline.
- Targets with existing exception handlers (try/catch/finally/filter, nested,
  sequential) are patched by the EH-aware injector: original `ret`s are
  rewritten in place, postfixes run at a single method-end epilogue outside the
  original regions (or inside one outer try/catch when finalizers exist), and
  prefixes are injected at method entry. A `ret` inside a finally/fault/filter
  region is rejected when returns must be rewritten. Handler tables are
  preserved and an outer finalizer handler is appended; Mono AOT acceptance of
  the emitted tables is covered by synthetic fixtures on the host, not yet by a
  hardware run.
- Instance patch methods are rejected: Harmony requires static patch methods
  (real Harmony throws `ArgumentException: Patch method … must be static`); the
  offline patcher only emits calls to static patch methods. Instance targets
  patched by static methods (with `__instance`) are supported.
- `__state` follows Harmony's per-patch-class model (same class shares one
  local; different classes are independent), so cross-class state sharing that
  relies on the old shared-local Patcher behavior no longer works (Harmony
  itself does not share state across classes). `__resultRef`/byref returns,
  `__result` typed `object` boxing for value-type targets, reverse patches,
  `[HarmonyTargetMethod(s)]`/`[HarmonyPatchAll]`/`[HarmonyPrepare]`/
  `[HarmonyCleanup]`, `argumentVariations` and generic targets remain
  unsupported/ignored.
- A finalizer throwing an exception is not wrapped separately; its exception
  propagates instead of being caught/filtered by the remaining finalizers.
- Ordering follows Harmony's `PatchSorter` (priority + `[HarmonyBefore]`/
  `[HarmonyAfter]` owner graph), but the registration tie-break is deterministic
  (source assembly/type/method) instead of runtime `PatchAll` call order, and
  before/after owner IDs resolve from manifest UniqueIDs / assembly simple names
  rather than the runtime `new Harmony(id)` literal when no manifest maps the
  assembly. Equal-priority patches can therefore order differently than a
  specific runtime load order.
- Scan-only plan export cannot know resolved target signatures, applied status
  or per-patch plan validation results; use `HarmonyPlanBuilder.FromReport` with
  an `apply` report for `Applied` entries and resolved targets. `modId`/`owner`
  default to the assembly simple name unless a resolver is supplied.
- Patch methods/types that are non-public produce a warning only; the prototype
  does not widen visibility or emit `InternalsVisibleTo`, so runtime access
  checks may fail if the runtime enforces them (Mono AOT policy must be handled
  by the pipeline, e.g. making patch members public in the baked mod copy).
- Inheritance targets across assemblies, generic targets, byref/pointer returns
  and `object&` struct `__instance` copy-back are not covered.
- Strong-named target assemblies are rewritten without re-signing; PDBs are not
  rewritten/copied (stale PDBs next to patched targets may not match).
- Only target assemblies with at least one applied patch are written to the
  output directory; untouched targets are not copied.
- Scanner: single-string `[HarmonyPatch("...")]` is always a method name
  (Harmony `HarmonyPatch(string methodName)`); only the two-string
  `(string typeName, string methodName[, MethodType])` form sets a type name.
  `argumentVariations` are ignored with a warning. `OriginalInstructions` is
  the patch method's emitted IL. `[HarmonyPrepare]`/`[HarmonyCleanup]`/
  `[HarmonyTargetMethod(s)]`/`[HarmonyPatchAll]` and reverse patches are not
  scanned.
