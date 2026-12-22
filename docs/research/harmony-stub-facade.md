# AOT-safe `0Harmony` stub facade + SMAPI no-JIT bridge (M3 slice)

Status: **Implemented and host-verified** (facade build, IL scan, 264-check contract probe, standalone fallback probe, real-Harmony-compiled sample mods, SMAPI no-JIT + desktop builds); **not yet run under mono-nx/Switch hardware**. Branch `nojit/harmony-facade`, commit `c3eaa124fbe970b65d178d325b573b72cbbe072b`, pushed to `https://github.com/DreadLord025/Switch-Smapi.git` (verified with `git ls-remote`). The only main-repo change is this file.

Date: 2026-12-20
Scope: M3 part of `docs/research/smapi-aot.md` §4.6 / §5.3 item 3 and `docs/research/smapi-nojit-implementation.md` §5 item 1: an AOT-safe `0Harmony` assembly exposing the HarmonyLib public API subset used by SMAPI mods, with zero dynamic-code generation, backed by `StardewModdingAPI.Hosting.HarmonyPlanRegistry`. The offline Cecil patch applier, transpiler host executor and `patch-plan.json` generator remain separate M3 work (not in this branch).

---

## 0. TL;DR

- New project `upstream/SMAPI/src/0Harmony/0Harmony.csproj` (net6.0, nullable enabled, XML docs) builds **`0Harmony.dll`** with the exact identity of the real bundled `upstream/SMAPI/build/0Harmony.dll`: **`0Harmony, Version=2.2.2.0, Culture=neutral, PublicKeyToken=null`** (the real bundled DLL is unsigned, so no strong-name/delay-sign caveat; the facade is unsigned too). It is listed in `upstream/SMAPI/src/SMAPI.slnx` and builds standalone with `dotnet build upstream/SMAPI/src/0Harmony/0Harmony.csproj -c Release`.
- The facade implements the Harmony 2.2.2 public API subset (plus Harmony 2.3.x additions such as `HarmonyPatchCategory`, `HarmonyMethod.category`, `PatchCategory`, `PatchAllUncategorized`, `UnpatchCategory`, `PatchClassProcessor.Unpatch`, implicit `MethodInfo`/`Delegate` → `HarmonyMethod` conversions) **without a single dynamic-code API**: attributes/enums/`Priority`/`HarmonyException`, `HarmonyMethod` (+`HarmonyMethodExtensions`), `Harmony` (+`PatchProcessor`, `PatchClassProcessor`, `ReversePatcher`, `Patches`, `Patch`), `AccessTools` (reflection member lookup helpers) and `Traverse`.
- Every runtime `PatchAll`/`Patch` call discovers the requested patches with plain reflection and routes each request through `HarmonyLib.HarmonyRuntimeBridge` (settable delegates) or a reflection fallback to SMAPI's `HarmonyPlanRegistry.CheckRuntimePatch`; it then logs a diagnostic and **never installs a detour**. `AlreadyApplied` → "already applied offline; skipped runtime patch"; `Skipped`/`Unsupported`/`NotPlanned` → "runtime Harmony patch is not supported in this no-JIT build (outcome)". `Unpatch*`/`ReversePatch`/category-unpatch log "not supported in this no-JIT build" and no-op. `Patch` returns the original `MethodInfo` (non-null success semantics for methods), constructors return `null`.
- New SMAPI no-JIT hook `upstream/SMAPI/src/SMAPI/Hosting/HarmonyRuntimeIntegration.cs` (`#if SMAPI_NO_JIT`) uses pure reflection to install the bridge delegates on `HarmonyLib.HarmonyRuntimeBridge, 0Harmony` (if the facade assembly is loaded) without creating a compile-time reference cycle. `EmbeddedEntry.Run` calls `HarmonyRuntimeIntegration.ConfigureBridge(host.LogSink)` after loading the baked plan.
- Facade IL scan (`ilspycmd -il`): **0** occurrences of `DefineDynamicAssembly`, `AssemblyBuilder`, `DynamicMethod`, `Reflection.Emit`, `LambdaExpression`, `System.Linq.Expressions`, `.Compile(`, `MakeGenericMethod`, `MakeGenericType`, `CreateDelegate`, `GetFunctionPointer`, `GetDelegateForFunctionPointer`, `GetFunctionPointerForDelegate`, `ILGenerator`, `OpCodes`, `TypeBuilder`, `Assembly.Load`, `LoadFrom`, `Emit(`, `DynamicInvoke`, `DispatchProxy`, `FormatterServices`. Assembly references are BCL-only: `System.Runtime`, `System.Collections`, `System.Diagnostics.StackTrace`, `System.Runtime.InteropServices.RuntimeInformation`, `System.Threading`.
- Verification on the host (.NET SDK 11.0.101, net6 targeting pack present): facade build **0 warnings / 0 errors**; no-JIT SMAPI rebuild **13 warnings / 0 errors** (same baseline); desktop SMAPI rebuild **17 warnings / 0 errors** (unchanged baseline); contract probe **264 PASS / 0 FAIL**; standalone no-bridge/no-SMAPI probe **PASSED**; sample mod compiled against real bundled `0Harmony` 2.2.2.0 runs against the facade **5/5 checks PASS**; sample mod compiled against real `Lib.Harmony` 2.3.3 (references `0Harmony 2.3.3.0`) works against the facade with a host binding redirect **3/3 checks PASS** (without a redirect .NET 8 throws `FileNotFoundException` — see §6 identity caveat).
- Not verified: execution under mono-nx/Switch AOT (reflection fallback / bridge delegate creation / `Assembly.GetCallingAssembly` / `StackTrace` / attribute reflection under AOT), and the offline baker's target-string convention is documented but the baker does not exist yet.

---

## 1. Repository / commit details

| Item | Value |
|---|---|
| Fork clone (main, untouched) | `C:\Users\DreadLord\Downloads\Nintendo\Switch-Smapi-Fork` (`main` @ `076ffda`) |
| Worktree | `C:\Users\DreadLord\Downloads\Nintendo\Switch-Smapi-Harmony` |
| Branch | `nojit/harmony-facade` (based on `076ffda`) |
| Commit | `c3eaa124fbe970b65d178d325b573b72cbbe072b` — `nojit: add AOT-safe 0Harmony stub facade and host plan bridge` |
| Push | `git push -u origin nojit/harmony-facade` → `* [new branch]`; `git ls-remote origin refs/heads/nojit/harmony-facade` = `c3eaa124fbe970b65d178d325b573b72cbbe072b` |
| Changed files (12) | 10 new + 2 modified; 4,391 insertions, 0 deletions |
| New files | `upstream/SMAPI/src/0Harmony/0Harmony.csproj`, `Attributes.cs`, `HarmonyMethod.cs`, `HarmonyRuntimeBridge.cs`, `HarmonyRuntimePatcher.cs`, `Harmony.cs`, `PatchTypes.cs`, `AccessTools.cs`, `Traverse.cs`; `upstream/SMAPI/src/SMAPI/Hosting/HarmonyRuntimeIntegration.cs` |
| Modified files | `upstream/SMAPI/src/SMAPI/Hosting/EmbeddedEntry.cs` (+3 lines: `HarmonyRuntimeIntegration.ConfigureBridge(host.LogSink)` after plan load); `upstream/SMAPI/src/SMAPI.slnx` (+1 line: `<Project Path="0Harmony/0Harmony.csproj" />`) |
| Main repo | Only this file (`docs/research/harmony-stub-facade.md`); no submodule bump, no other files. |
| License / attribution | Harmony is MIT; the facade is an original reimplementation of the public API shape (no Harmony/MonoMod source copied, no MonoMod dependency, no terrabuilder-nx code). |

---

## 2. Facade project and API surface

Project: `upstream/SMAPI/src/0Harmony/0Harmony.csproj` — `net6.0`, `AssemblyName=0Harmony`, `RootNamespace=HarmonyLib`, `Nullable=enable`, `GenerateDocumentationFile=true`, `Version=2.2.2`, `AssemblyVersion=2.2.2.0`, `FileVersion=2.2.2.0`, `InformationalVersion=2.2.2-nojit-stub-facade`, `Deterministic=true`. No `PackageReference`s. It does not reference SMAPI (the bridge is set by SMAPI through reflection, avoiding a cycle); SMAPI does not reference it.

### 2.1 Attributes, enums, exception (`Attributes.cs`)

- `HarmonyAttribute` (public field `info = new HarmonyMethod()`).
- `HarmonyPatch : HarmonyAttribute` — all 20 real ctors of 2.2.2/2.3.3: `()`, `(Type)`, `(Type, Type[])`, `(Type, string)`, `(Type, string, params Type[])`, `(Type, string, Type[], ArgumentType[])`, `(Type, MethodType)`, `(Type, MethodType, params Type[])`, `(Type, MethodType, Type[], ArgumentType[])`, `(Type, string, MethodType)`, `(string)`, `(string, params Type[])`, `(string, Type[], ArgumentType[])`, `(string, MethodType)`, `(MethodType)`, `(MethodType, params Type[])`, `(MethodType, Type[], ArgumentType[])`, `(Type[])`, `(Type[], ArgumentType[])`, `(string typeName, string methodName, MethodType = Normal)`. `ArgumentType.Ref`/`Out` apply `MakeByRefType()`, `Pointer` applies `MakePointerType()`; too many `argumentVariations` throws `ArgumentException` like real Harmony. Parameter names match real Harmony so named-argument attribute usage binds. (Real `HarmonyPatch` exposes only the `info` field and ctors; there are no `methodType`/`argumentTypes`/`category`/`priority` properties on it in 2.2.2/2.3.3, so the facade matches that.)
- Role/metadata attributes: `HarmonyPrefix`, `HarmonyPostfix`, `HarmonyTranspiler`, `HarmonyFinalizer`, `HarmonyPrepare`, `HarmonyCleanup`, `HarmonyTargetMethod`, `HarmonyTargetMethods`, `HarmonyPatchCategory` (2.3.x, `ActionTargets.Class`), `HarmonyPriority(int)`, `HarmonyBefore(params string[])`, `HarmonyAfter(params string[])`, `HarmonyDebug`, `HarmonyDelegate` (all 20 real ctors incl. `MethodDispatchType`), `HarmonyReversePatch`, `HarmonyPatchAll`, `HarmonyArgument` (properties `OriginalName`, `Index`, `NewName`).
- Enums: `MethodType { Normal, Getter, Setter, Constructor, StaticConstructor, Enumerator }`, `ArgumentType { Normal, Ref, Out, Pointer }`, `HarmonyPatchType { All, Prefix, Postfix, Transpiler, Finalizer, ReversePatch }`, `HarmonyReversePatchType { Original, Snapshot }`, `MethodDispatchType { VirtualCall, Call }`.
- `Priority` constants: `Last=0, VeryLow=100, Low=200, LowerThanNormal=300, Normal=400, HigherThanNormal=500, High=600, VeryHigh=700, First=800`.
- `HarmonyException : Exception` — `[Serializable]`, public `()`, `(string)`, `(string, Exception)`, protected serialization ctor. Real Harmony's `GetInstructions()` / `GetInstructionsWithOffsets()` / `GetErrorOffset()` / `GetErrorIndex()` are **not** implemented (they expose `CodeInstruction`; see §5).

### 2.2 `HarmonyMethod` + `HarmonyMethodExtensions` (`HarmonyMethod.cs`)

- Public **fields** matching the real layout/binary references: `method`, `category` (2.3.x), `declaringType`, `methodName`, `methodType`, `argumentTypes`, `priority = -1`, `before`, `after`, `reversePatchType`, `debug`, `nonVirtualDelegate`.
- Ctors: `()`, `(MethodInfo)`, `(HarmonyMethod)` (copy ctor; facade addition), `(Delegate)`, `(MethodInfo, int priority = -1, string[] before = null, string[] after = null, bool? debug = null)`, `(Delegate, int priority = -1, ...)`, `(Type methodType, string methodName, Type[] argumentTypes = null)`. `(MethodInfo)`/`(Delegate)` import Harmony annotations declared on the method (`HarmonyPatch`, `HarmonyPriority`, `HarmonyBefore`, `HarmonyAfter`, `HarmonyDebug`, …) via `HarmonyMethodExtensions.GetFromMethod`. `(Type, string, Type[])` resolves the method through `AccessTools.Method` and throws `ArgumentException` on miss, like real Harmony (it sets only `method`, not `declaringType`/`methodName`, matching real behavior).
- Implicit operators `MethodInfo → HarmonyMethod` and `Delegate → HarmonyMethod` (2.3.x), null-safe.
- `HarmonyFields()` returns all public instance fields except `method` (incl. `category`); `Merge(List<HarmonyMethod>)` merges non-null fields in order and skips `priority == -1` (real semantics); `ToString()` → `HarmonyMethod[field=value, ...]`.
- `HarmonyMethodExtensions`: `CopyTo`, `Clone`, `Merge(master, detail)`, `GetFromType`, `GetMergedFromType`, `GetFromMethod`, `GetMergedFromMethod`. Attribute data is read by reflecting an `info` field of type `HarmonyMethod` on any attribute instance (no `Traverse` dependency, no dynamic code).

### 2.3 `Harmony` (`Harmony.cs`)

- `public static bool DEBUG`; `Harmony(string id)` (throws `ArgumentException("id cannot be null or empty")`), `string Id { get; private set; }`.
- Discovery: `PatchAll()`, `PatchAll(Assembly)`, `PatchAll(Type)` (assembly of the type; facade convenience — real Harmony 2.2.2/2.3.3 has only `PatchAll()`/`PatchAll(Assembly)`), `PatchAllUncategorized()`, `PatchAllUncategorized(Assembly)`, `PatchCategory(string)`, `PatchCategory(Assembly, string)`. The parameterless overloads use `[MethodImpl(NoInlining)] Assembly.GetCallingAssembly()` with a `StackTrace` fallback if the runtime reports the facade assembly.
- Manual: `CreateProcessor(MethodBase)` → `PatchProcessor`, `CreateClassProcessor(Type)` → `PatchClassProcessor`, `CreateReversePatcher(MethodBase, HarmonyMethod)` → `ReversePatcher`, `Patch(MethodBase original, HarmonyMethod prefix = null, postfix = null, transpiler = null, finalizer = null)` → returns `original as MethodInfo` (never installs anything; a constructor target returns `null`), `static ReversePatch(...)` → logs unsupported, returns `null`.
- Unpatch: `UnpatchAll(string harmonyID = null)`, `Unpatch(MethodBase, HarmonyPatchType type, string harmonyID = "*")`, `Unpatch(MethodBase, MethodInfo)`, plus facade additions `Unpatch(MethodBase, HarmonyMethod?)` and `Unpatch(MethodBase, MethodType?)` (requested in the brief; real overloads are `HarmonyPatchType`/`MethodInfo`). All are void, log a "<harmony> [...] runtime unpatching is not supported in this no-JIT build (...)` diagnostic and change nothing. `UnpatchCategory(string)`, `UnpatchCategory(Assembly, string)` likewise.
- Queries: `HasAnyPatches(string harmonyID)` → bridge/reflection check against the plan's applied entries; `GetPatchInfo(MethodBase)` → shared empty `Patches`; `GetPatchedMethods()` / `GetAllPatchedMethods()` → empty (facade does not track plan-applied patches as `MethodBase`); `GetOriginalMethod(MethodInfo)` → identity (null-checked); `GetMethodFromStackframe` / `GetOriginalMethodFromStackframe` → `frame.GetMethod()`; `VersionInfo(out Version currentVersion)` → assembly version `2.2.2.0`, empty dictionary (no live Harmony instances tracked).

### 2.4 Patch types (`PatchTypes.cs`)

- `Patch` (`index`, `owner`, `priority`, `before`, `after`, `debug` public readonly fields; `PatchMethod` property; both real ctors; `GetMethod`, `Equals`, `CompareTo` priority-descending-then-index, `GetHashCode`), `Patches` (readonly `Prefixes`/`Postfixes`/`Transpilers`/`Finalizers`, computed `Owners`, both ctors; no System.Text.Json converter attribute in the facade).
- `PatchProcessor`: both ctors, `AddPrefix`/`AddPostfix`/`AddTranspiler`/`AddFinalizer` (both `HarmonyMethod?` and `MethodInfo?` overloads), `Patch()` (routes each collected patch through `HandleManualPatch` and returns `original as MethodInfo`), `Unpatch(HarmonyPatchType, string)`, `Unpatch(MethodInfo?)`, `static GetPatchInfo`, `static GetAllPatchedMethods`, `static VersionInfo`, `static GetSortedPatchMethods` (priority-descending, then index → patch methods).
- `PatchClassProcessor`: ctor, `string? Category { get; set; }`, `Patch()` (discovers the type's attribute patches, routes each to the bridge; returns an empty list because no replacement methods exist), `Unpatch()` (2.3.x, logs unsupported).
- `ReversePatcher`: ctor, `Patch(HarmonyReversePatchType = Original)` → logs unsupported, returns `null`.

### 2.5 Runtime patch discovery and target strings (`HarmonyRuntimePatcher.cs`)

- A class is considered a patch class when it has any Harmony attribute with Harmony metadata (`HarmonyPatch`, `HarmonyPatchCategory`, …) on the class (same rule as real `PatchClassProcessor`), is not an open generic definition, and either the class or the method has `[HarmonyPatch]`. Methods are patch methods when marked `[HarmonyPrefix]`/`[HarmonyPostfix]`/`[HarmonyTranspiler]`/`[HarmonyFinalizer]` or conventionally named exactly `Prefix`/`Postfix`/`Transpiler`/`Finalizer`; `[HarmonyPrepare]`/`[HarmonyCleanup]`/`[HarmonyTargetMethod]`/`[HarmonyTargetMethods]` are ignored. Class-level and method-level attribute data are merged with `HarmonyMethod.Merge`; `HarmonyPatchCategory` defines the category; `PatchAllUncategorized` excludes categorized classes; `PatchCategory`/`PatchAllUncategorized(Assembly)` filter on the merged category. Method-only `[HarmonyPatch]` inside a category-only class is supported.
- Kind strings passed to the bridge: `"prefix"`, `"postfix"`, `"transpiler"`, `"finalizer"`.
- Target format: `Namespace.Type::Method(ParamType1,ParamType2)` — e.g. `StardewValley.Game1::Update(Microsoft.Xna.Framework.GameTime)`, `Type::get_Value()`, `Type::set_Value(System.Int32)`, `Type::.ctor(System.Int32)`, `Type::.cctor()`. Targets resolved from attributes use `AccessTools.Method` / `PropertyGetter` / `PropertySetter` / `Constructor` / `DeclaredConstructor(static)`; if lookup fails a deterministic fallback string is produced from the attribute data so the plan lookup still reports `NotPlanned`. `MethodType.Enumerator` falls back to a string (no IL reading). Method-level annotations on the patch method itself override class-level ones for the target.
- Patch method format: `Declaring.Type:Method` — e.g. `Author.Mod.Patches:Update_Prefix` (matches the `patch-plan.json` example in `smapi-aot.md` §4.4).
- Target string matching is exact against `HarmonyPatchPlanEntry.Target` (the plan registry's semantics). The baker must therefore format targets the same way (documented in §4); this is a contract point for M3 applier work.

### 2.6 Diagnostics

All diagnostics go to `HarmonyRuntimeBridge.Report`, which always appends to the bounded `RecentDiagnostics` buffer (128 entries) and forwards to the configured `LogDiagnostic` sink (sink exceptions are swallowed). Text shapes:

- Applied: `<harmony> [owner] <operation>: <kind> <patchMethod> on <target> is already applied offline; skipped runtime patch.`
- Not applied: `<harmony> [owner] <operation>: runtime Harmony patch is not supported in this no-JIT build (<Skipped|Unsupported|NotPlanned>); <kind> <patchMethod> on <target> was not applied.`
- Unpatch: `<harmony> [owner] <operation>: runtime unpatching is not supported in this no-JIT build (<detail>); patches are applied offline and cannot be removed at runtime.`
- Reverse/unsupported: `<harmony> [owner] <operation>: reverse patching ... is not supported in this no-JIT build.`

---

## 3. Bridge contract and SMAPI host hook

### 3.1 Facade side — `HarmonyLib.HarmonyRuntimeBridge` (`HarmonyRuntimeBridge.cs`)

Public static members (plain BCL delegate types so the host can wire them by reflection):

```csharp
public static class HarmonyRuntimeBridge
{
    // (owner, target, kind, patchMethod) -> outcome code (HarmonyRuntimePatchOutcome constants)
    public static Func<string, string, string, string?, int>? CheckPatch { get; set; }
    public static Action<string>? LogDiagnostic { get; set; }
    public static Func<string, bool>? HasAnyPatches { get; set; }
    public static bool IsConfigured { get; }
    public static IReadOnlyList<string> RecentDiagnostics { get; }
    public static void ClearDiagnostics();
    public static void Reset();   // clears delegates, diagnostics and the reflection fallback cache
}

public static class HarmonyRuntimePatchOutcome
{
    public const int AlreadyApplied = 0;  // mirrors StardewModdingAPI.Hosting.HarmonyRuntimePatchResult
    public const int Skipped        = 1;
    public const int Unsupported    = 2;
    public const int NotPlanned     = 3;
    public static string Describe(int outcome);
}
```

- `kind` is lowercase (`prefix`/`postfix`/`transpiler`/`finalizer`); `patchMethod` is `Declaring.Type:Method` or `null`; `target` is `Namespace.Type::Method(ParamTypes)`.
- If `CheckPatch` is `null`, the facade falls back to **reflection lookup** of `StardewModdingAPI.Hosting.HarmonyPlanRegistry` (`Type.GetType("StardewModdingAPI.Hosting.HarmonyPlanRegistry, StardewModdingAPI", throwOnError: false)`, then a scan of `AppDomain.CurrentDomain.GetAssemblies()` for `StardewModdingAPI`), finds the 4-parameter static `CheckRuntimePatch(string, string, HarmonyPatchKind, string)` method, creates the enum value with `Enum.Parse(parameterType, kind, ignoreCase: true)`, invokes it and converts the result to `int`. `HasAnyPatches` fallback reflectively reads `HarmonyPlanRegistry.Entries`, `EffectiveOwner`/`Owner`/`ModId` and `Status` (case-insensitive owner match, `Applied` only). No `Reflection.Emit`, no `MakeGenericMethod`; the method/property lookups are cached and cleared by `Reset()`.
- If neither the bridge nor a loaded plan registry is available, every check returns `NotPlanned` and a diagnostic is recorded (no exception). A bridge/fallback exception is caught and treated as `NotPlanned`.
- `HasAnyPatches` uses the bridge delegate when set, else the reflection fallback; empty/`null` owner returns `false`.

### 3.2 SMAPI side — `StardewModdingAPI.Hosting.HarmonyRuntimeIntegration` (`#if SMAPI_NO_JIT`)

New file `upstream/SMAPI/src/SMAPI/Hosting/HarmonyRuntimeIntegration.cs`:

- Constants `FacadeAssemblyName = "0Harmony"`, `BridgeTypeName = "HarmonyLib.HarmonyRuntimeBridge"`.
- `bool ConfigureBridge(Action<string>? logSink)`: stores the log sink; locates the bridge type via `Type.GetType("HarmonyLib.HarmonyRuntimeBridge, 0Harmony", throwOnError: false)` then loaded-assembly scan; sets the facade's `CheckPatch`/`LogDiagnostic`/`HasAnyPatches` static properties (via `PropertyInfo.SetValue`) to `new Func<...>(...)`/`new Action<string>(...)` delegates pointing at the methods below; returns `false` (not an error) when the facade isn't loaded; catches reflection errors and returns `false`. `IsConfigured` exposes the result.
- `void ResetBridge()`: clears the sink/flag and invokes the facade's static `Reset()` via reflection (tests/re-init).
- `int CheckPatch(string owner, string target, string kind, string? patchMethod)`: `Enum.TryParse<HarmonyPatchKind>(kind, ignoreCase: true)` → `(int)HarmonyPlanRegistry.CheckRuntimePatch(owner, target, parsedKind, patchMethod)`; invalid kind → `NotPlanned` (3).
- `bool HasAnyPatches(string owner)`: scans `HarmonyPlanRegistry.Entries` for an `Applied` entry whose `EffectiveOwner` or `ModId` equals the owner (case-insensitive).
- `void LogDiagnostic(string message)`: forwards to the stored `logSink` (exceptions swallowed).

`EmbeddedEntry.Run` now calls `HarmonyRuntimeIntegration.ConfigureBridge(host.LogSink)` right after `HarmonyPlanRegistry.LoadFromJson(...)` and before `SCore.RunEmbedded(...)`. `HarmonyPlanRegistry.SetDiagnosticSink(host.LogSink)` is unchanged; facade diagnostics use the separate `LogDiagnostic` sink so plan-parsing diagnostics (`<harmony-plan> ...`) and facade diagnostics (`<harmony> ...`) are both delivered to the host `LogSink`.

The SMAPI no-JIT assembly still has **no compile-time reference to 0Harmony**: metadata assembly references contain no `0Harmony`/`Reflection.Emit`/`MonoMod`/`Pintail`; the only new IL hits are string literals (`HarmonyLib` 3 lines, `0Harmony` 4 lines across the new integration type and the pre-existing HarmonySummaryCommand literal). Dynamic-code IL scan counters are unchanged (`DefineDynamicAssembly` 0, `Reflection.Emit` 0, `DynamicMethod` 0, `MakeGenericMethod` 0, `GetFunctionPointer` 0, `System.Linq.Expressions` 0, `MakeGenericType` 1 — the pre-existing dead offline `ReplaceReferencesRewriter` call).

---

## 4. `AccessTools` and `Traverse` (pure-reflection helpers usable outside patching)

### 4.1 `AccessTools` (`AccessTools.cs`)

Implemented (all reflection-based, null-on-miss like real Harmony where applicable): `all`/`allDeclared` flags; `AllAssemblies`, `AllTypes`, `TypeByName` (full name then `Type.GetType` then full-name/simple-name scan), `GetTypesFromAssembly` (tolerates `ReflectionTypeLoadException`/`NotSupportedException`); `FindIncludingBaseTypes`, `FindIncludingInnerTypes`; `Method`/`DeclaredMethod` (Type and `"TypeFullName:Member"` string overloads, `params` overload selection, base-type walk, `AmbiguousMatchException` retry with parameterless signature like real); `MethodNamed` aliases (facade convenience — not in real 2.2.2/2.3.3); `Property`, `PropertyGetter`, `PropertySetter`, `DeclaredProperty`, `DeclaredPropertyGetter`, `DeclaredPropertySetter` (Type and string overloads); `Field`, `DeclaredField` (string, `"TypeFullName:Member"` and index overloads); `Constructor`, `DeclaredConstructor`, `GetDeclaredConstructors`; `GetDeclaredMethods`/`Properties`/`Fields`; `GetMethodNames`/`GetFieldNames`/`GetPropertyNames` (Type and instance overloads); `GetReturnedType`, `Inner`, `FirstInner`, `FirstMethod`, `FirstConstructor`, `FirstProperty`, `EnumeratorMoveNext` (compiler-generated `<MethodName>d__*` nested-type heuristic instead of IL reading); `GetTypes(object[])`, `ActualParameters`; `GetUnderlyingType`, `IsDeclaredMember`, `GetDeclaredMember`; `ThrowMissingMemberException` (`MissingMemberException` with available fields/properties), `GetDefaultValue`, `CreateInstance(Type)`/`CreateInstance<T>()` (parameterless ctor incl. non-public; throws `MissingMethodException` instead of using `FormatterServices.GetUninitializedObject`), `IsStruct/IsClass/IsValue/IsInteger/IsFloatingPoint/IsNumber/IsVoid/IsOfNullableType`, `IsStatic` (MemberInfo/Type/PropertyInfo/EventInfo), `CombinedHashCode`, `RethrowException`, `IsMonoRuntime`/`IsNetFrameworkRuntime`/`IsNetCoreRuntime`.

AOT-safe limits:

- `Method(..., Type[] generics)` / `DeclaredMethod(..., Type[] generics)` **throw `NotSupportedException`** when `generics` is non-null and non-empty because real Harmony calls `MakeGenericMethod` (forbidden by the IL scan); `generics == null` (or empty) works and returns the generic method definition when matched. Mods must avoid constructing closed generic methods via `AccessTools` at runtime.
- Lookups return `null` on miss (matching real Harmony); `ThrowMissingMemberException`, `Method` ambiguity (`AmbiguousMatchException`), `HarmonyMethod(Type, string)` (`ArgumentException`) and malformed `Type:Member` strings (`ArgumentException`) throw like real Harmony.
- `TypeByName` scans loaded assemblies (needs preserved metadata; no dynamic assembly loading).
- Not implemented: `FieldRefAccess`/`StructFieldRefAccess`/`StaticFieldRefAccess` and their delegate types (require `DynamicMethod`/ref-emit), `MethodDelegate`/`HarmonyDelegate<DelegateType>` (needs `Delegate.CreateDelegate`; none used), `MakeDeepCopy`, `FindIncludingBaseTypes`/`Inner` extras beyond those listed. Mods using field-ref accessors must use `FieldInfo.GetValue/SetValue`, `Traverse`, or reflection in their baked code.

### 4.2 `Traverse` / `Traverse<T>` (`Traverse.cs`)

Pure-reflection `Traverse`: `Create(Type)`, `Create<T>()`, `Create(object)`, `CreateWithType(string)`, `Traverse(Type)`, `Traverse(object)`, `GetValue()`, `GetValue<T>()`, `GetValue(params object[])`, `GetValue<T>(params object[])`, `SetValue(object)`, `GetValueType()`, `Type(string)`, `Field(string)`, `Field<T>(string)`, `Fields()`, `Property(string, object[] index = null)`, `Property<T>(string, object[] index = null)`, `Properties()`, `Method(string, params object[] arguments)`, `Method(string, Type[] paramTypes, object[] arguments = null)`, `Methods()`, `FieldExists()`, `PropertyExists()`, `MethodExists()`, `TypeExists()`, `IterateFields` (3 overloads), `IterateProperties` (3 overloads), `ToString()`; `Traverse<T>` (`Value` get/set, ctor). Missing members resolve to an empty traverse (`GetValue()` null, `*Exists()` false) like real Harmony; `SetValue` on a method throws `Exception`. Instance/static fields, properties (with indexers), private methods, overload matching by runtime arguments, chained access, and type-mode static access are supported. `Traverse.Method` skips generic method definitions and has no `MakeGenericMethod` path.

---

## 5. Unsupported APIs / known gaps in the facade

| Area | Status | Reason / impact |
|---|---|---|
| `CodeInstruction`, `CodeMatcher`, `Transpilers`, `Code`, `SymbolExtensions`, `ExceptionBlock`, `Transpiler` helpers | **Not implemented** | They require `System.Reflection.Emit.OpCode`/`ILGenerator` types; the brief requires **zero** `Reflection.Emit` hits in the facade IL scan. Transpilers are executed by the offline baker on the host; however, a baked mod's transpiler method body still references `CodeInstruction`/`CodeMatcher`/`Transpilers` in its IL metadata, so those mods will not bind/AOT-link until reflection-emit-free stub types for these APIs are added (future M3 work; the transpiler method itself is never called at runtime). |
| `HarmonyException.GetInstructions*` / `GetErrorOffset` / `GetErrorIndex` | Not implemented | Depend on `CodeInstruction`. Standard constructors/message are available. |
| `AccessTools.FieldRefAccess` / `StructFieldRefAccess` / `StaticFieldRefAccess` and delegate types | Not implemented | Real implementation generates dynamic methods (`DynamicMethodDefinition`). |
| `AccessTools.MethodDelegate`, `HarmonyDelegate<DelegateType>` | Not implemented | Real implementation uses `Delegate.CreateDelegate`; excluded to keep the IL scan at zero `CreateDelegate`. (`[HarmonyDelegate]` attribute type exists.) |
| `AccessTools.MakeDeepCopy` | Not implemented | Rarely used outside patching; uses `Traverse` internals. |
| `PatchProcessor.CreateILGenerator`, `GetOriginalInstructions`, `GetCurrentInstructions`, `ReadMethodBody` | Not implemented | Require `ILGenerator`/IL reading (Reflection.Emit). |
| `Harmony.ReversePatch`, `ReversePatcher.Patch`, `[HarmonyReversePatch]` execution | No-op + diagnostic + `null` | Reverse patching requires IL generation. |
| `PatchProcessor`/`PatchClassProcessor`/`Harmony.Patch` actual patching | No-op + bridge check; `Patch` returns original `MethodInfo`; `PatchClassProcessor.Patch()` returns empty list | Patches must be pre-applied offline; the facade only confirms/diagnoses. |
| Runtime `Unpatch*` / `UnpatchCategory` | No-op + diagnostic | Patches are baked into the IL; no runtime gate (optional M4 dispatcher not implemented). |
| `Harmony.GetPatchedMethods()`, `GetAllPatchedMethods()`, `GetPatchInfo()` | Always empty | The facade does not map plan entries back to `MethodBase`/`Patch` objects; `HasAnyPatches` and the bridge/diagnostics are the plan-aware queries. |
| `[HarmonyPrepare]`/`[HarmonyCleanup]`/`[HarmonyTargetMethod]`/`[HarmonyTargetMethods]`/`[HarmonyPatchAll]` execution, patch factories returning `HarmonyMethod`/`MethodInfo`, dynamic/custom `ArgumentType` binder | Ignored at runtime | Offline baker / call-site scanner must resolve these; the facade only reads static attribute metadata for target formatting. |
| Harmony 1.x (`HarmonyInstance`, old `Patch` overloads) | Not implemented | Out of scope per `smapi-aot.md` §4.2; SMAPI's `HarmonyDetector` already flags `0Harmony` references. |
| `HarmonyPatch` named properties (`methodType`, `argumentTypes`, `category`, `priority`) | Not present (matches real 2.2.2/2.3.3: only `info` + ctors) | Checked against decompiled real `0Harmony.dll`; mods use ctors/attributes. |
| Facade-only extras (not in real Harmony 2.2.2/2.3.3) | `Harmony.PatchAll(Type)`, `Harmony.Unpatch(MethodBase, HarmonyMethod?)`, `Harmony.Unpatch(MethodBase, MethodType?)`, `HarmonyMethod(HarmonyMethod)` copy ctor, `AccessTools.MethodNamed`, `Patches()` parameterless ctor | Supersets requested by the brief; harmless for binary compatibility, but `Unpatch(original, null)` becomes ambiguous in source compiled against the facade. |

> **LLVM AOT + assembly name starting with a digit (2026-12-22, resolved):** LLVM AOT names static-link
> method symbols `<assembly>_<type>_<method>` (no `mono_aot_` prefix) and GNU as rejects symbols that start
> with a digit, so a module named `0Harmony.dll` failed to assemble under `--llvm`. `stage_bake.sh` only
> ships the facade in `aot-inputs` when a mod DLL references `0Harmony`/`HarmonyLib` (`bake.json`
> `harmony.included`; commit `e4482cc`), so non-Harmony builds (e.g. NPCMapLocations) never pull it in.
> For Harmony-using mods, `scripts/stage_aot.sh` now compiles any module whose file name starts with a
> digit with the **standard Mono AOT backend** (no `-llvm.o` sidecar, `aotBackend=mono` +
> `llvmFallbackReason` in `aot-manifest.json`, listed in `llvm.fallbackModules` and
> `aot-llvm-fallback.tsv`; an LLVM compile failing with the same GNU-as error is retried with the
> standard backend), keeps the LLVM dedup pool over all modules (dedup-ed methods are `aot_instances_*`),
> and `scripts/stage_link.sh` links and validates the mixed set against `llvm.fallbackModules`. Verified
> with a 10-module fixture (`stage_aot --llvm --aot-dedup` + `stage_link` + NeXium boot; see
> `docs/research/harmony-llvm-modscale.md`); a full-game build with a real Harmony-using mod is still
> pending. Non-LLVM AOT was never affected.

---

## 6. Assembly identity and version/binding caveat

- Real bundled `upstream/SMAPI/build/0Harmony.dll`: `0Harmony, Version=2.2.2.0, Culture=neutral, PublicKeyToken=null` (unsigned, 0 public key bytes).
- Facade `0Harmony.dll`: identical identity — `0Harmony, Version=2.2.2.0, Culture=neutral, PublicKeyToken=null`, FileVersion `2.2.2.0`, 74,752 bytes, IL dump 15,549 lines, references only `System.Runtime 6.0.0.0`, `System.Collections 6.0.0.0`, `System.Diagnostics.StackTrace 6.0.0.0`, `System.Runtime.InteropServices.RuntimeInformation 6.0.0.0`, `System.Threading 6.0.0.0`. No strong-name/delay-sign issue: the real assembly is also unsigned.
- **Version caveat:** the `Lib.Harmony 2.3.3` NuGet package ships `0Harmony.dll` with `AssemblyVersion 2.3.3.0` (also unsigned), so mods compiled against Lib.Harmony 2.3.3 reference `0Harmony, Version=2.3.3.0`. On .NET 8 a precompiled 2.3.3 mod **fails to bind** to the 2.2.2.0 facade (`FileNotFoundException: Could not load file or assembly '0Harmony, Version=2.3.3.0, ...'`); adding a host `AssemblyLoadContext.Default.Resolving` handler that returns the loaded 2.2.2.0 facade for simple name `0Harmony` makes the 2.3.3-compiled sample work (verified, §7.4), and compiling the mod source directly against the facade works. Under mono-nx AOT/static linking the resolver behaviour is unverified: the M3 baker/linker must either compile/link mods against the facade (ignoring the 2.3.3.0 reference or rewriting it with Cecil), or supply an equivalent redirect. Mods compiled against the bundled real 0Harmony 2.2.2.0 bind with no redirect.

---

## 7. Verification (host Windows, .NET SDK 11.0.101; no Switch execution)

### 7.1 Builds

```powershell
# facade
dotnet build upstream/SMAPI/src/0Harmony/0Harmony.csproj -c Release -t:Rebuild
# -> 0Harmony -> ...\upstream\SMAPI\src\0Harmony\bin\Release\0Harmony.dll
#    Предупреждений: 0 / Ошибок: 0

# no-JIT SMAPI (with the new HarmonyRuntimeIntegration hook)
dotnet build upstream/SMAPI/src/SMAPI/SMAPI.csproj -c Release `
  -p:GamePath="C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" `
  -p:CopyToGameFolder=false -p:SMAPI_NO_JIT=true -t:Rebuild
# -> SMAPI -> ...\SMAPI\bin\Release\StardewModdingAPI.dll
#    Предупреждений: 13 / Ошибок: 0   (identical to the pre-change baseline)

# desktop SMAPI (symbol off; confirms the guarded hook changes nothing)
dotnet build upstream/SMAPI/src/SMAPI/SMAPI.csproj -c Release `
  -p:GamePath="C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" `
  -p:CopyToGameFolder=false -t:Rebuild
# -> Предупреждений: 17 / Ошибок: 0   (identical to the pre-change baseline)

dotnet sln upstream/SMAPI/src/SMAPI.slnx list
# -> lists 0Harmony\0Harmony.csproj first (solution parses the added project)
```

### 7.2 Facade IL scan (`ilspycmd -il` on the built `0Harmony.dll`)

| Pattern | Count | Pattern | Count |
|---|---:|---|---:|
| `DefineDynamicAssembly` | 0 | `MakeGenericType` | 0 |
| `AssemblyBuilder` | 0 | `CreateDelegate` | 0 |
| `DynamicMethod` | 0 | `GetFunctionPointer` | 0 |
| `Reflection.Emit` | 0 | `GetDelegateForFunctionPointer` | 0 |
| `LambdaExpression` | 0 | `GetFunctionPointerForDelegate` | 0 |
| `System.Linq.Expressions` | 0 | `ILGenerator` / `OpCodes` / `TypeBuilder` | 0 / 0 / 0 |
| `.Compile(` | 0 | `Assembly.Load` / `LoadFrom` / `UnsafeLoadFrom` | 0 / 0 / 0 |
| `MakeGenericMethod` | 0 | `Emit(` / `DynamicInvoke` / `DispatchProxy` / `FormatterServices` | 0 / 0 / 0 / 0 |

### 7.3 Contract probe (264/264)

Temporary project (outside the repo): `C:\Users\DreadLord\AppData\Local\Temp\opencode\harmony-probe` (`net8.0` console app referencing the built facade `0Harmony.dll`, the rebuilt no-JIT `StardewModdingAPI.dll`, `Newtonsoft.Json.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`). Command: `dotnet run --project <probe>\Probe.csproj -c Release`. Output: `TOTAL: 264 PASS / 0 FAIL`, `ALL PROBE CHECKS PASSED`.

Coverage:

- **Identity/references:** name `0Harmony`, version `2.2.2.0`, unsigned, no references to `System.Reflection.Emit`, `System.Linq.Expressions`, `StardewModdingAPI` or `MonoMod.Common`; bridge and `HarmonyException` types present.
- **Attributes/enums:** all `HarmonyPatch` ctors + `ArgumentType` Ref/Out/Pointer + error cases; `HarmonyPriority`/`Before`/`After`/`Debug`/`PatchCategory`/`Delegate`/`Argument`/`ReversePatch`; `Priority` values; enum value names; fixture attribute reading via `HarmonyMethodExtensions.GetFromType`/`GetMergedFromType` (5 info attributes merged: declaringType, methodName, argumentTypes, priority, before, after, category) and `GetFromMethod` ignoring role-only attributes.
- **`HarmonyMethod`:** defaults, `(MethodInfo)` + method attribute import, `(Type, string, Type[])` resolution/`ArgumentException`, static `Merge` (priority `-1` skipped, later fields override, category combined), copy ctor, `Clone`, `CopyTo` (excludes `method`), extension `Merge`, `ToString`, `HarmonyFields` contents, implicit `MethodInfo`/`Delegate` conversions, `(Delegate)` and `(Delegate, priority, before)` ctors.
- **Fake bridge:** `PatchAll()` discovers exactly the 7 fixture patches in the calling assembly (prefix/postfix, getter, setter by conventional name, constructor `.ctor(int)`, overloaded method, method-level `[HarmonyPatch]` in category-only class; `Prepare`/`Cleanup` ignored) with exact target/kind/patch-method strings; `PatchCategory("tools")` (1) and `PatchCategory(Assembly,"cat")` (2); `PatchAllUncategorized()` / `(Assembly)` (3); manual `Patch` (4 kinds, return = original, implicit `MethodInfo` prefix); `PatchProcessor.Add*/Patch`; `PatchClassProcessor.Patch`; outcomes `AlreadyApplied`/`NotPlanned`/`Unsupported`/`Skipped` diagnostic text; all `Unpatch*`/`UnpatchCategory`/`PatchProcessor.Unpatch`/`PatchClassProcessor.Unpatch` diagnostics (11); `ReversePatch`/`CreateReversePatcher` returning null + diagnostics; empty query APIs; `Patch` metadata/sort; `HasAnyPatches` via delegate; `RecentDiagnostics`/`ClearDiagnostics`/`Reset`.
- **Reflection fallback + SMAPI bridge:** after `HarmonyRuntimeBridge.Reset()` with **no bridge delegates**, `HarmonyPlanRegistry.Load(plan)` + `new Harmony("Mod.Reflect").PatchAll()` produces 7 diagnostics from the reflection fallback (1 `already applied offline`, 1 `(Unsupported)`, 1 `(Skipped)`, 4 `(NotPlanned)`), and `HasAnyPatches("Mod.Reflect")` is true / unknown false. Then `HarmonyRuntimeIntegration.ConfigureBridge(log.Add)` returns `true`, sets `IsConfigured`, `HarmonyRuntimeIntegration.CheckPatch` maps prefix/postfix/getter-postfix/unknown-target/invalid-kind to `AlreadyApplied`/`Unsupported`/`Skipped`/`NotPlanned`/`NotPlanned`, `PatchAll()` forwards 7 diagnostics to the SMAPI log sink, `HasAnyPatches` delegate works, and `ResetBridge()` clears the facade bridge without clearing the plan (3 entries remain).
- **Standalone no-bridge/no-SMAPI probe** (`harmony-probe-standalone`, references only the facade): `new Harmony("standalone.mod").Patch(...)` returns the original, does not throw, records 1 diagnostic containing `NotPlanned` and `no-JIT` — `STANDALONE PROBE PASSED`.
- **`AccessTools`:** method lookup (public/private/static/inherited/private-inherited, overload selection, `AmbiguousMatchException` + rethrow, null on miss, `"Type:Member"` strings, malformed string `ArgumentException`, `MethodNamed`, generic definition found, non-empty `generics` → `NotSupportedException`, `DeclaredMethod` declared-only, `IsDeclaredMember`/`GetDeclaredMember`); property/property-getter/setter/declared variants; fields (private/static/inherited/declared-only/`"Type:Member"`/index/null); constructors (including static cctor, `GetDeclaredConstructors`, `FirstConstructor`); `FirstMethod`/`FirstProperty`/`Inner`/`FirstInner`/`GetReturnedType`; `TypeByName` full/simple/miss; `AllTypes`/`AllAssemblies`/`GetTypesFromAssembly`; names helpers; `GetTypes`/`ActualParameters` (mixed assignable types); type predicates; `IsStatic`; `GetDefaultValue`; `CreateInstance(Type/T)`; `CombinedHashCode`; `FindIncludingBaseTypes`/`InnerTypes`; `ThrowMissingMemberException` → `MissingMemberException` with available-members text.
- **`Traverse`:** private field read/write, property read/write, method invoke (overload by runtime args, explicit parameter types, private, static via `Create(Type)`/`Create<T>()`), chained field access, missing member → empty traverse/default, `*Exists`, `GetValueType`, `Fields/Properties/Methods`, `ToString`, `Traverse<T>.Value` get/set, `SetValue` on method throws, `IterateFields`.

### 7.4 Sample mod compatibility (compiled against the **real** Harmony binaries, run against the facade)

Temporary projects (outside the repo) under `C:\Users\DreadLord\AppData\Local\Temp\opencode\`:

- `harmony-sample-mod-real222` (net6.0 class library compiled against the **real bundled `upstream/SMAPI/build/0Harmony.dll` 2.2.2.0**, `Private=false`): uses `[HarmonyPatch(typeof(GameLike), nameof(GameLike.Add))]`, `[HarmonyPriority]`, `[HarmonyPrefix]`, `[HarmonyPostfix]`, `new Harmony("sample.mod.222").PatchAll()`, `AccessTools.Method(...)`, manual `harmony.Patch(original, prefix: new HarmonyMethod(...), postfix: new HarmonyMethod(...))`, `HarmonyMethod.Merge`, `Traverse.Create(...).Field<int>("counter").Value`, `Traverse.Method("Secret").GetValue<string>()`.
- `harmony-sample-mod-real233` (net6.0, compiled against the **real `Lib.Harmony 2.3.3` NuGet `0Harmony.dll` 2.3.3.0**, `Private=false`): uses `[HarmonyPatchCategory]`, `harmony.PatchCategory("sample")`, `harmony.PatchAllUncategorized(assembly)`, implicit `MethodInfo` → `HarmonyMethod` in `harmony.Patch(original, postfix: postfix)`, `HarmonyMethod.category`, `Clone()`.
- `harmony-sample-host` (net8.0 console app referencing the facade `0Harmony.dll` 2.2.2.0 + both sample mod projects; mods' `0Harmony` references are not copied). It installs a fake `CheckPatch` bridge and an `AssemblyLoadContext.Default.Resolving` simple-name redirect for `0Harmony` (needed only for the 2.3.3-compiled mod).

`dotnet run --project <sample-host>\SampleHost.csproj -c Release` output:

```
mod(compiled against real 0Harmony 2.2.2.0): Add|Add|10|hidden|700
  call: sample.mod.222|SampleMod222.GameLike::Add(System.Int32,System.Int32)|prefix|SampleMod222.AddPatch:Prefix
  call: sample.mod.222|SampleMod222.GameLike::Add(System.Int32,System.Int32)|postfix|SampleMod222.AddPatch:Postfix
  call: sample.mod.222|SampleMod222.GameLike::Add(System.Int32,System.Int32)|prefix|SampleMod222.AddPatch:Prefix
  call: sample.mod.222|SampleMod222.GameLike::Add(System.Int32,System.Int32)|postfix|SampleMod222.AddPatch:Postfix
PASS: sample mod 2.2.2 result
PASS: sample mod 2.2.2 produces 4 bridge calls (2 PatchAll + 2 manual Patch)
PASS: sample mod 2.2.2 PatchAll prefix call
PASS: sample mod 2.2.2 PatchAll postfix call
PASS: sample mod 2.2.2 diagnostics
mod(compiled against Lib.Harmony 2.3.3): Compute|500|sample
  call: sample.mod.233|SampleMod233.GameLike233::Compute(System.Int32)|postfix|SampleMod233.ComputePatch:Postfix
  call: sample.mod.233|SampleMod233.GameLike233::Compute(System.Int32)|postfix|SampleMod233.ComputePatch:Postfix
PASS: sample mod 2.3.3 result
PASS: sample mod 2.3.3 produces 2 bridge calls (PatchCategory + manual Patch; Compute is categorized)
PASS: sample mod 2.3.3 postfix call
SAMPLE MOD HOST CHECKS PASSED
```

Notes: (a) without the `Resolving` redirect the 2.3.3 sample throws `FileNotFoundException: Could not load file or assembly '0Harmony, Version=2.3.3.0, ...'` on .NET 8, while the 2.2.2 sample binds natively with no redirect — see §6; (b) both sample sources also compile cleanly **directly against the facade** (`harmony-sample-mod-facade222`: 0 errors, 1 pre-existing probe-fixture warning CS0414; `harmony-sample-mod-facade233`: 0 warnings / 0 errors), proving source compatibility for these 2.2.2 and 2.3.x patterns.

### 7.5 SMAPI no-JIT IL scan after the hook

`ilspycmd -il` on the rebuilt no-JIT `StardewModdingAPI.dll` (144,096 IL lines): `DefineDynamicAssembly 0`, `AssemblyBuilder 0`, `DynamicMethod 0`, `Reflection.Emit 0`, `GetFunctionPointer 0`, `MakeGenericMethod 0`, `MakeGenericType 1` (pre-existing dead offline `ReplaceReferencesRewriter`), `GetDelegateForFunctionPointer 0`, `GetFunctionPointerForDelegate 0`, `System.Linq.Expressions 0`, `LambdaExpression 0`, `MonoMod 0`, `Pintail 0`, `Assembly::Load( 0`, `UnsafeLoadFrom 0`, `Console:: 0`, `Environment::Exit 0`. `HarmonyLib` = 3 and `0Harmony` = 4 lines: only `const string`/`ldstr` literals (`"0Harmony"`, `"HarmonyLib.HarmonyRuntimeBridge"`, `"HarmonyLib.HarmonyRuntimeBridge, 0Harmony"` plus the pre-existing `"0Harmony"` literal in the Harmony summary code); metadata references contain no `0Harmony`, `System.Reflection.Emit`, `MonoMod` or `Pintail` (assembly still `StardewModdingAPI 4.5.2.0`). `LoadFrom` string hits are unrelated method names (`LoadFromJson`, `AssetRequestedEventArgs.LoadFrom`, lambdas).

### 7.6 Not verified in this environment

- No mono-nx/Switch/NeXium execution: reflection fallback (`Type.GetType` assembly-qualified lookup, `AppDomain.CurrentDomain.GetAssemblies`, `Enum.Parse`, `MethodInfo.Invoke` on the registry, `PropertyInfo.SetValue` on the facade bridge), `Assembly.GetCallingAssembly()`/`StackTrace` fallback, attribute reflection in `PatchAll` and `Assembly.GetTypes()` over AOT images, and `HarmonyRuntimeIntegration.ConfigureBridge` under `SMAPI_NO_JIT` AOT were exercised only on desktop .NET 8. Trimming must be disabled/preserved so the facade's public members and mod attributes/metadata survive.
- The offline baker/patch-plan generator does not exist yet; target-string formatting (`Type::Method(Params)`, `Declaring.Type:Method`) and category/owner fields are a contract the baker must follow for `AlreadyApplied` to match. Until then, runtime checks report `NotPlanned` for every patch (never silently ignore) and the mod's patches still need the offline applier to function.

---

## 8. Remaining gaps / follow-ups

1. **Transpiler-support types without Reflection.Emit** — add `CodeInstruction`/`ExceptionBlock`/`Transpilers` (and a subset of `CodeMatcher`) that use only non-dynamic members (`System.Reflection.Emit.OpCode` is a BCL struct, but the current strict "zero `Reflection.Emit`" IL scan needs a policy decision before adding it) so baked mods whose transpiler method bodies reference these types can link; transpiler execution stays in the offline host executor.
2. **Baker target-format alignment** — generate `patch-plan.json` targets as `Namespace.Type::Method(ParamTypeFullName,...)` and patch methods as `Declaring.Type:Method` (kind lowercase/string enum), statuses `applied`/`skipped`/`unsupported`; test against the probe fixtures.
3. **Mono AOT verification** — test the bridge setup, reflection fallback, `PatchAll()` calling-assembly detection and attribute discovery under mono-nx; if `Assembly.GetCallingAssembly()`/`StackTrace` are unreliable, the baker can rewrite `PatchAll()` call sites to `PatchAll(typeof(ModEntry).Assembly)`.
4. **2.3.x version binding** — decide whether the AOT linker/baker rewrites mod `0Harmony` references to the facade identity/version or recompiles mod sources against the facade; the 2.2.2.0 facade cannot satisfy a `0Harmony, Version=2.3.3.0` reference on strict .NET Core-style binding without a redirect.
5. **Optional runtime patch gate (M4)** — for statically discovered conditional patches, `Patch`/`Unpatch` could flip per-patch enable flags in generated dispatchers; v1 logs unsupported unpatch only.
6. **Plan-backed query APIs** — `GetPatchedMethods`/`GetPatchInfo` currently return empty; if mods need plan-derived patch info, the bridge can be extended with a query delegate.
