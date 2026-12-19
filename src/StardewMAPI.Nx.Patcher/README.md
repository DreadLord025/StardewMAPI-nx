# StardewMAPI.Nx.Patcher (prototype)

Offline Harmony patch scanner/patcher prototype for the no-JIT Switch target.
It scans mod assemblies with Mono.Cecil, finds attribute patches and dynamic
`Harmony` calls, applies a supported subset of static prefix/postfix patches to
target assemblies before Mono AOT, and writes a JSON report.

> Prototype with explicit limitations. See "Supported subset" and "Limitations"
> below. The CLI project lives in `Cli/` so every file for this component stays
> under `src/StardewMAPI.Nx.Patcher/`.

## Projects

- `StardewMAPI.Nx.Patcher.csproj` - scanner, applier, report models (net11.0).
- `Cli/StardewMAPI.Nx.Patcher.Cli.csproj` - CLI (assembly name `StardewMAPI.Nx.Patcher.Cli`).
- `tests/StardewMAPI.Nx.Patcher.Tests` - NUnit tests with synthetic
  `FixtureTarget` / `FixtureMod` projects built through Cecil (compile-time
  `Lib.Harmony.Ref` attributes).

## CLI

```text
StardewMAPI.Nx.Patcher.Cli scan <mod.dll...> [--json <out.json>]
StardewMAPI.Nx.Patcher.Cli apply --mod <dll...> --target-dir <dir> --output-dir <dir> [--report <out.json>]
```

- `scan` writes the `PatchScanResult` JSON when `--json` is given, otherwise
  prints it to stdout.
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
(`__instance`, `__result`, `___field`, `__0`..), and `OriginalInstructions`
(the patch method's IL instruction listing).

If a mod directory does not ship `0Harmony.dll` (e.g. reference-only builds),
the resolver supplies an in-memory Harmony enum stub so Cecil can decode
custom attribute blobs.

## Patcher prototype (supported subset)

Supported static prefix/postfix patch methods only:

- Prefix: returns `void` (always runs original) or `bool` (`false` skips the
  original and remaining lower-priority prefixes; the skip path returns the
  result local, default/whatever `ref __result` set).
- Postfix: returns `void`. Injected before **every** `ret` in the target method
  (multiple return points handled). Postfixes run on all return paths,
  including the prefix-skip return path (matches Harmony 2.3 behaviour checked
  against a live Harmony 2.3.3 probe).
- Patch parameters may be any subset of:
  - `__instance` (instance target; for value-type targets pass `ref T`),
  - `__result` (non-void target; by value or `ref`),
  - original target parameters by name (case-sensitive, then case-insensitive),
  - `__0`, `__1`, ... positional target parameters,
  - `___fieldName` (instance or static field, including private fields; by value
    or `ref`; walks the target's base-type chain),
- Patch method return value / parameters are validated against target types
  before any IL is modified.
- Multiple patches for the same target method are applied in deterministic
  order: priority descending, then source assembly/type/method. Prefix blocks
  preserve that order; postfix calls are chained in that order at each return.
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

Skipped/Unsupported (reported with reason, never applied):

- Transpilers and finalizers (`unsupported`).
- Instance patch methods, generic patch methods/types, unsupported prefix/
  postfix return types (`unsupported`).
- Unsupported Harmony arguments (`__state`, `__args`, unknown `__*`), missing
  injected fields, incompatible parameter types (`unsupported`).
- Target method/type/assembly not found, ambiguous overloads, target with no IL
  body (`skipped`).
- Generic target methods/types, targets with exception handlers, unsupported
  target return types (`unsupported`).
- Dynamic Harmony calls are listed separately in `report.dynamicCalls` and are
  never applied.

## Limitations (prototype)

- Transpilers, finalizers, `__state`/`__args`/`__originalMethod`, reverse
  patches, and dynamic `Harmony.Patch`/`Unpatch` calls are not executed offline.
- No exception-handler-aware rewriting (targets with EH are skipped); no
  `try/finally` or `leave` retargeting needed because of that.
- Patch edit order/semantics are a simplified model: higher numeric priority
  first, postfixes always chained in that order at each return.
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
