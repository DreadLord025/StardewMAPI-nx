# StardewMAPI.Nx.Patcher (prototype v2)

Offline Harmony patch scanner/patcher prototype for the no-JIT Switch target.
It scans mod assemblies with Mono.Cecil, finds attribute patches and dynamic
`Harmony` calls, applies a supported subset of static prefix/postfix/finalizer
patches to target assemblies before Mono AOT, exports a Harmony patch plan in
the SMAPI no-JIT `HarmonyPlanRegistry` JSON contract, and writes a JSON report.

> Prototype with explicit limitations. See "Supported subset" and "Limitations"
> below. The CLI project lives in `Cli/` so every file for this component stays
> under `src/StardewMAPI.Nx.Patcher/`.

## Projects

- `StardewMAPI.Nx.Patcher.csproj` - scanner, applier, plan builder, report models (net11.0).
- `Cli/StardewMAPI.Nx.Patcher.Cli.csproj` - CLI (assembly name `StardewMAPI.Nx.Patcher.Cli`).
- `tests/StardewMAPI.Nx.Patcher.Tests` - NUnit tests with synthetic
  `FixtureTarget` / `FixtureMod` projects (compile-time `Lib.Harmony.Ref`
  attributes), including reflection execution of patched targets.

## CLI

```text
StardewMAPI.Nx.Patcher.Cli scan <mod.dll...> [--json <out.json>]
StardewMAPI.Nx.Patcher.Cli plan <mod.dll...> [--json <out.json>] [--full-json <out.json>]
StardewMAPI.Nx.Patcher.Cli apply --mod <dll...> --target-dir <dir> --output-dir <dir> [--report <out.json>]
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
  `<output-dir>/patch-application-report.json`.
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

- **Prefix**: returns `void` (always runs original) or `bool` (`false` skips the
  original and remaining lower-priority prefixes; the skip path returns the
  result local, default/whatever `ref __result` set).
- **Postfix**: returns `void`. Injected before **every** `ret` in the target
  method (multiple return points handled). Postfixes run on all return paths,
  including the prefix-skip return path (matches Harmony 2.3 behaviour checked
  against a live Harmony 2.3.3 probe).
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
- **`__state`**: a single `__state` local is created per patched target method.
  A prefix may declare `__state` by value (reads the current state) or
  `ref`/`out` (writes it); postfixes and finalizers may declare `__state` by
  value or `ref`. Multiple prefixes run in priority order and the last one that
  runs wins; a bool prefix that returns `false` still passes its state to the
  postfix (and finalizer). The state type is taken from the first prefix
  declaring `__state` (or the first consumer when no prefix does); by-ref
  parameters must match it exactly and by-value parameters must be assignable
  from it, otherwise that patch is reported `unsupported` with a reason. A
  state local is zero-initialized when no prefix writes it.
- Patch parameters may be any subset of:
  - `__instance` (instance target; for value-type targets pass `ref T`),
  - `__result` (non-void target; by value or `ref`),
  - `__state` (prefix/postfix/finalizer as above),
  - `__exception` (finalizers only; by value or `ref Exception`),
  - original target parameters by name (case-sensitive, then case-insensitive),
    by value or `ref`/`out` (a `ref`/`out` patch parameter bound to a by-value
    target argument receives the address of the argument slot; a byref target
    argument and a `ref` patch parameter share the caller's reference),
  - `__0`, `__1`, ... positional target parameters (by value or `ref`/`out`),
  - `___fieldName` (instance or static field, including private fields; by value
    or `ref`; walks the target's base-type chain),
- Patch method return value / parameters are validated against target types
  before any IL is modified. Patch kinds declared on the same method and
  multiple `[HarmonyPatch]` attributes are merged.
- Multiple patches for the same target method are applied in deterministic
  order: priority descending, then source assembly/type/method. Prefix blocks
  preserve that order; postfixes are chained in that order at each return path;
  finalizers are chained in that order in the wrapping epilogue.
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

- Transpilers (`unsupported`).
- Instance patch methods, generic patch methods/types, unsupported prefix/
  postfix/finalizer return types (`unsupported`).
- Unsupported Harmony arguments (`__args`, `__originalMethod`, `__returnRef`,
  unknown `__*`, `__exception` outside finalizers), missing injected fields,
  incompatible parameter types, incompatible `__state` types (`unsupported`).
- Target method/type/assembly not found, ambiguous overloads, target with no IL
  body (`skipped`).
- Generic target methods/types, targets with exception handlers, unsupported
  target return types (`unsupported`).
- Dynamic Harmony calls are listed separately in `report.dynamicCalls` (and the
  plan's `dynamicCalls`) and are never applied.

## Limitations (prototype v2)

- Transpilers are not executed offline. Dynamic `Harmony.Patch`/`Unpatch` calls
  are reported/planned as unsupported, never executed offline.
- Targets with existing exception handlers are rejected (including when the
  only patch is a finalizer); no EH merging/cloning is attempted. Finalizers add
  a single wrapping catch handler only to targets without existing EH.
- Instance patch methods are rejected: Harmony instantiates non-static patch
  classes at runtime; the offline patcher only emits calls to static patch
  methods. Instance targets patched by static methods (with `__instance`) are
  supported.
- `__state` is one shared local per target method (first prefix/first consumer
  defines its type; incompatible patches from the same group are rejected), not
  a separate state per prefix. `__args`, `__originalMethod`, `__returnRef`,
  runtime `__runOriginal` mutation, and reverse patches are not supported.
- A finalizer throwing an exception is not wrapped separately; its exception
  propagates instead of being caught/filtered by the remaining finalizers.
- Patch edit order/semantics are a simplified model: higher numeric priority
  first, postfixes always chained in that order at each return; `[HarmonyBefore]`
  / `[HarmonyAfter]` are not scanned (`before`/`after` plan arrays are empty).
- Scan-only plan export cannot know resolved target signatures, applied status
  or per-patch plan validation results; use `HarmonyPlanBuilder.FromReport` with
  an `apply` report for `Applied` entries and resolved targets. `modId`/`owner`
  default to the assembly simple name unless a resolver is supplied.
- Patch methods/types that are non-public produce a warning only; the prototype
  does not widen visibility or emit `InternalsVisibleTo`, so runtime access
  checks may fail if the runtime enforces them (Mono AOT policy must be handled
  by the pipeline, e.g. making patch members public in the baked mod copy).
- Inheritance targets across assemblies, generic targets, byref/pointer returns,
  byref value-type `__instance` subtleties are not covered.
- Strong-named target assemblies are rewritten without re-signing; PDBs are not
  rewritten/copied (stale PDBs next to patched targets may not match).
- Only target assemblies with at least one applied patch are written to the
  output directory; untouched targets are not copied.
- Scanner: single-string `[HarmonyPatch("...")]` is interpreted as a `TypeName`
  when it looks like a type name (contains `.`, `+`, `,`, or `` ` ``), otherwise
  as a method name (Harmony 2.3 semantics). `argumentVariations` are ignored
  with a warning. `OriginalInstructions` is the patch method's emitted IL.
