# Analyzer compatibility gates + user report

**Date:** 2026-12-21 (updated: managed PNG mod-content gate + cross-platform manifest `EntryDll` paths; 2026-12-23: big-pack P0 parser/analyzer/proxy compatibility fixes)
**Scope:** `src/StardewMAPI.Nx.Analyzer/` (library), `src/StardewMAPI.Nx.Analyzer.Cli/` (CLI),
`src/StardewMAPI.Nx.Core/` manifest parser, `src/StardewMAPI.Nx.Proxies/` generic `GetApi<T>`
expansion, `tests/StardewMAPI.Nx.{Analyzer,Core,Proxies}.Tests/` and this report. No other project,
docs, scripts, or game/mod files were modified. Mod files stay out of the repository; the real
example below was run against a temporary copy.

## 0. Big-pack P0 compatibility follow-up (2026-12-23)

Driven by `docs/research/bigpack-analysis.md` (137-mod pack, 68 code mods + 69 content packs). All five
P0 items are implemented with unit tests; no runtime behaviour changed.

- **Manifest parser (F1).** `SemanticVersion` now accepts SMAPI's optional patch part (`4.1`, `7.3`,
  `1.19` -> major.minor.0, no warning) for `Version`, `MinimumApiVersion`, `MinimumGameVersion`,
  `ContentPackFor.MinimumVersion` and `Dependencies[].MinimumVersion`; `Author` is optional
  (`ModManifest.Author` becomes `""`), matching `SMAPI.Toolkit/Framework/ManifestValidator.cs`
  (only Name, Version and UniqueID are required). 2-part versions are rejected only if major.minor
  itself is missing/invalid; 4-part versions keep their warning. Real pack `mods validate`: 62
  skipped/62 errors -> 0 skipped/0 errors (136 discovered = 67 code mods + 69 content packs).
- **`0Harmony` resolution (F2).** `ModAssemblyResolver` falls back to an in-memory metadata-only
  `0Harmony` stub (`HarmonyStubFactory`: Harmony enums + attribute classes/constructors) when a mod
  references `0Harmony`/`HarmonyLib`/`Lib.Harmony`/`Harmony` without shipping it, so Cecil can
  decode `[HarmonyPatch]` attribute blobs and custom Harmony attributes. The real `0Harmony.dll` is
  still probed first (mod folder/search dirs/mod-set index). 5 `ANALYSIS_FAILED` assemblies now get
  full verdicts (patch total 159 -> 392, dynamic calls 311 -> 470).
- **Mod entry rule (F3).** `ModTypes`/entry selection now follows SMAPI
  `Framework/SCore.cs::TryLoadModEntry` (`DefinedTypes.Where(typeof(Mod).IsAssignableFrom && !IsAbstract)`):
  any concrete non-abstract, non-generic `Mod` subclass counts regardless of visibility (internal
  entry classes are valid); `ModTypeInfo.IsGeneric` records generic types and nested-in-generic
  types. `NO_PUBLIC_MOD_TYPE` is retired; zero concrete Mod subclasses emit `NO_MOD_TYPE`, and
  multiple concrete Mod subclasses (including internal ones) emit `MULTIPLE_MOD_TYPES`.
- **`DYNAMIC_CODE` split (F4).** `DYNAMIC_CODE` (Error) is now emitted only for real runtime
  reflection-emit usage: `DynamicMethod`, `TypeBuilder`, `AssemblyBuilder`, other
  `System.Reflection.Emit` builder types (MethodBuilder/ModuleBuilder/...), the
  `System.Reflection.Emit`/`Lightweight` assemblies, or `ILGenerator.Emit*` calls. Reference-only
  use of `OpCode`/`OpCodes`/`OperandType`/`ILGenerator`/`Label`/`LocalBuilder`
  (`ILGeneration`/`Primitives`) emits new Warning `DYNAMIC_CODE_ILGENERATION_ONLY` (needs the M3
  0Harmony stub surface to link, but does not require rewrite of runtime emit). `UsesReflectionEmit`
  is narrowed to real emit; `UsesReflectionEmitTypeReferences` records any Reflection.Emit* reference.
  Real pack: 28 `DYNAMIC_CODE` -> 6 Errors + 22 Warnings.
- **Cross-mod API proxy resolution (F5).** `ModAssemblyResolver` probes the mod folder, explicit
  `AnalyzerOptions.SearchDirectories`, and an auto-discovered mod-set DLL index
  (`ModSetAssemblyIndex`: nearest mod folder -> highest sibling/mod-set root -> deterministic
  DLL-name map, cached per `ModAnalyzer` instance); `MISSING_ASSEMBLY_DEPENDENCY` treats mod-set
  assemblies as available. Generic `GetApi<T>` calls whose `T` is a generic parameter (e.g.
  `BaseIntegration<TApi>.GetValidatedApi`, `SpaceShared.ModExtensions.GetApi<TInterface>`) are
  expanded by `GetApiGenericResolver` through closed generic instantiations of the owning
  type/method in the same module (transitive generic parameters followed) into concrete requests.
  The same expansion is implemented in `StardewMAPI.Nx.Proxies` (`GenericGetApiResolver`) so
  `ApiProxyScanner` generates proxies for generic-helper call sites too. Real pack: 19
  `API_PROXY_INTERFACE_UNRESOLVED` / 15 mods -> 0; `API_PROXY_INTERFACE_NOT_PUBLIC` 0.
- **Measured pack result** (`analyze --mods <pack> --json`): 55 assemblies 11G/2A/38R/4U,
  159 patches / 311 dynamic / 18 emit / 238 errors -> **67 assemblies 13G/11A/43R/0U**, 392
  patch methods, 470 dynamic calls, 6 real-emit assemblies, 340 errors / 98 warnings (from the
  merged 67-assembly baseline 11G/2A/54R, 402 errors / 90 warnings). Remaining errors are the
  plan's P1/P2/P3 blockers: `HARMONY_NON_ATTRIBUTE_PATCH` 254, `HARMONY_TRANSPILER_UNSUPPORTED` 41,
  `DYNAMIC_HARMONY_CALL` 32, real `DYNAMIC_CODE` 6, `UNSUPPORTED_PROCESS_START` 3,
  `HARMONY_PATCH_RETURN_TYPE_UNSUPPORTED` 1, `HARMONY_FACADE_MEMBER_UNSUPPORTED` 1,
  `DYNAMIC_DLR_UNSUPPORTED` 1, `UNSUPPORTED_WIN32` 1. Amber (11): BiggerBackpack, BirbCore,
  ContentPatcher, CrossModCompatibilityTokens, ExperienceBars, FastAnimations, GenericModConfigMenu,
  HappyBirthday, LookupAnything, StardustCore, TractorMod. Green (13): prior 11 plus
  ExpandedPreconditionsUtility and LocationPreload. Note 3 mods expected Red in the analysis
  projection (BiggerBackpack, BirbCore, CrossModCompatibilityTokens) are Amber because F3/F4/F5 clear
  their error codes; BiggerBackpack still depends on StardewHack's runtime emit and BirbCore's
  runtime-generated patches remain real runtime risks (see §6).

## 1. What changed vs. the original analyzer

The original analyzer (11 tests) did a static Cecil pass per mod DLL and produced:

- Mod type / `Entry(IModHelper)` checks, manifest `EntryDll` match checks (`MOD_*`, `ENTRY_DLL_MISMATCH`,
  `NO_MOD_TYPE`, `NO_PUBLIC_MOD_TYPE`, `MULTIPLE_MOD_TYPES`, `NO_ENTRY_METHOD`, `NOT_SMAPI_MOD`).
- `Reflection.Emit` / `DynamicMethod` / `TypeBuilder` / `AssemblyBuilder` usage (`DYNAMIC_CODE`).
- Attribute `[HarmonyPatch]` discovery and direct `HarmonyLib.Harmony.Patch/PatchAll/Unpatch*` call
  detection (`DYNAMIC_HARMONY_CALL` — every call was an Error).
- Desktop-only APIs/P/Invokes (`System.Windows.Forms`, Registry, WMI, Windows services, DirectX,
  Steamworks, `Process.Start`, Win32 P/Invokes) and `PINVOKE_IMPORT` warnings.
- Content Patcher / SpaceCore / PyTK string/type/assembly markers (`USES_*` warnings).
- Informational async/thread/file I/O/socket/HTTP/static-constructor notes.
- Verdict `CompatibilityLevel` = `Green` (no Warning/Error), `Amber` (any Warning), `Red` (any Error),
  `Unknown` (not a mod or analysis failed). Informational issues never degraded the verdict.

What it did **not** do (the gap this change closes):

- No structured findings (no gate, no recommendation) and only a single per-DLL verdict.
- No decision-oriented verdict or "what can be baked" classification; content-only manifests were
  reported as `Unknown` synthetic rows.
- Harmony output was just patch discovery: transpilers, reverse patches, instance/generic patches,
  invalid return types, unsupported special arguments, convention-only patch methods and
  `AccessTools` members missing from the no-JIT facade were not gated; `PatchAll` was flagged exactly
  like manual `Harmony.Patch`.
- No framework/platform check (`.NETFramework`, older `net*`, Windows TFM), no SMAPI
  `MinimumApiVersion` check against the bundled SMAPI 4.5.2, no missing-assembly/Gate-contract
  dependency check, no `0Harmony 2.3.3` version caveat, no `Microsoft.CSharp`/DLR or MonoMod check.
- No `GetApi<T>` request inventory or proxy-resolution check.
- No `ModContent` asset-load check (the known SkiaSharp PNG blocker / TMX trim risk), and no
  large-folder/asset heuristic.
- No user report (Markdown/text/JSON) and no `--report`/`--format` CLI options.

**Follow-up (2026-12-21, after `dff16bf`).** The managed PNG mod-content decoder + GamePatcher
pass `use-managed-mod-content-images` landed (`docs/research/mod-content-images.md`).
`MOD_CONTENT_PNG_UNSUPPORTED` is retired: a literal `.png` `ModContent.Load` now emits Info
`MOD_CONTENT_PNG_MANAGED_DECODER` (gate `content`), with non-PNG file contents / non-PNG image
extensions still Error `MOD_CONTENT_NON_PNG_IMAGE_UNSUPPORTED`. Direct SkiaSharp P/Invoke in a mod
remains `UNSUPPORTED_SKIASHARP` Error (`native`). NPCMapLocations 3.5.2 is now
`Pass`/`Green`/`Bakeable` (see §4). Manifest `EntryDll` paths now normalize both `\` and `/` and
reject absolute/traversal paths with `ENTRY_DLL_OUTSIDE_MOD` on Windows and Linux.

## 2. Gate model

Every finding is an `AnalysisIssue`:

```csharp
public sealed record AnalysisIssue(
    IssueSeverity Severity,   // Info | Warning | Error
    string Code,              // stable machine-readable code
    string Message,           // human-readable reason
    string? Recommendation,   // actionable fix/next step
    string? Gate);            // gate id below
```

Verdicts are computed deterministically:

| Severity in a gate | Gate verdict | Mod `CompatibilityLevel` |
|---|---|---|
| any Error | `fail` | `Red` |
| any Warning (no Error) | `warn` | `Amber` |
| Info only / no findings | `pass` | `Green` |

`ModAnalysisReport.Verdict` maps `Green→Pass`, `Amber→Warn`, `Red→Fail`, `Unknown→Unknown`.
Per-mod `Kind` (`ModKind`): `SmapiCodeMod`, `ContentPack`, `AssetOnly`, `NonModAssembly`, `Unknown`.
`BakeDecision`:

| Kind / verdict | Bake decision |
|---|---|
| `SmapiCodeMod` + Pass | `Bakeable` |
| `SmapiCodeMod` + Warn | `BakeableWithWarnings` |
| `SmapiCodeMod` + Fail (or content pack/asset folder with Error) | `Blocked` |
| `ContentPack` (no Error) | `ContentPack` (catalogued without AOT compilation, needs framework mod) |
| `AssetOnly` (no Error) | `NoCode` |
| `NonModAssembly` | `NotAMod` |
| failed analysis / unknown | `Unknown` (or `Blocked` if an Error was recorded) |

Gate ids (fixed report order): `input`, `mod-entry`, `manifest`, `framework`, `dependencies`,
`dynamic-code`, `harmony`, `native`, `unsupported-api`, `api-proxy`, `content`, `assets`, `runtime`.
Issue ordering is severity descending, then gate, code, message, recommendation (ordinal), so output
does not depend on metadata/IL enumeration order. API proxy requests and reports are sorted by
interface/target/caller/offset and display name/path respectively.

### 2.1 Gate definitions and finding codes

#### `input`, `mod-entry`, `manifest`

Unchanged core behaviour, now with gate + recommendation fields:

| Code | Severity | Notes |
|---|---|---|
| `INVALID_PATH`, `FILE_NOT_FOUND`, `ANALYSIS_FAILED` | Error (`input`) | bad/missing/corrupt DLL or manifest |
| `IL_SCAN_INCOMPLETE`, `MOD_FOLDER_UNREADABLE` | Warning | best-effort scan failure |
| `NO_MOD_TYPE` | Error (`mod-entry`) | references SMAPI but no `Mod` subclass, or only abstract/generic `Mod` subclasses (no concrete entry class) |
| `NOT_SMAPI_MOD` | Warning | non-SMAPI assembly (verdict stays `Unknown`) |
| `MULTIPLE_MOD_TYPES` | Error | SMAPI requires exactly one concrete (non-abstract, non-generic) `Mod` subclass in `DefinedTypes`; visibility is ignored (internal entry classes are valid) |
| `NO_ENTRY_METHOD` | Warning | no `public void Entry(IModHelper)` |
| `MANIFEST_INVALID`, `MANIFEST_UNREADABLE`, `ENTRY_DLL_MISMATCH`, `MANIFEST_NO_ENTRY_DLL` | Warning in `Analyze(dll)`; Error for invalid/unreadable in `AnalyzeManifest` | manifest issues |
| `ENTRY_DLL_NOT_FOUND`, `ENTRY_DLL_OUTSIDE_MOD`, `ENTRY_DLL_INVALID_PATH` | Error (`mod-entry`) | manifest `EntryDll` cannot be used |
| `CONTENT_PACK_REQUIRES_FRAMEWORK` | Info (`content`) | manifest has `ContentPackFor` and no `EntryDll`; content packs are data-only, loaded by their framework at runtime and not AOT-compiled, so the pack itself is Green/Pass (Green unless the folder scan adds a real warning/error) |
| `CONTENT_PACK_FRAMEWORK_UNSUPPORTED` | retired | Content Patcher / SpaceCore / PyTK content packs are no longer marked Red; framework compatibility is analyzed on the framework code mod |
| `ASSET_ONLY_MOD` | Warning (`content`) | manifest has neither `EntryDll` nor `ContentPackFor` |

`ModAnalyzer.AnalyzeManifest(manifestPath)` handles manifest-only folders (used by CLI `scan`): it
classifies content packs/asset-only folders, checks the entry DLL path (exists, inside the mod
folder), and delegates code mods to `Analyze(entryDll)`.

#### `framework`

| Code | Severity | Rule |
|---|---|---|
| `TARGET_FRAMEWORK_UNSUPPORTED` | Error | `TargetFrameworkAttribute` starts `.NETFramework` (Switch runtime is .NET 9 BCL + SMAPI 4.5.2 / net6.0+) |
| `TARGET_FRAMEWORK_LEGACY` | Warning | `.NETStandard`, or `.NETCoreApp` major < 6 |
| `TARGET_FRAMEWORK_UNKNOWN` | Warning | missing/unparseable target framework |
| `TARGET_PLATFORM_WINDOWS` | Error | `TargetPlatformAttribute` starts `Windows` |
| `SMAPI_VERSION_UNSUPPORTED` | Error | manifest `MinimumApiVersion` > `4.5.2.0` (no-JIT SMAPI is 4.5.2.0; SMAPI's manifest validation would skip the mod) |
| `MANIFEST_MINIMUM_API_INVALID` | Warning | `MinimumApiVersion` is not a semantic version |

#### `dependencies`

| Code | Severity | Rule |
|---|---|---|
| `MISSING_ASSEMBLY_DEPENDENCY` | Warning | referenced assembly is not in the mod folder (recursive `*.dll` check), not in the auto-discovered mod-set DLL index (sibling mods under the same mod-set root), and not in the known BCL/SMAPI/game runtime allowlist (`System*`, `mscorlib`, `netstandard`, `StardewModdingAPI*`, `SwitchSMAPI*`, `SMAPI.Toolkit*`, `Stardew Valley`, `StardewValley.GameData*`, `MonoGame.Framework*`, `xTile`, `BmFont`, `TMXTile`, `Newtonsoft.Json`, `0Harmony`, `Pathoschild.*`) |
| `HARMONY_REFERENCE_VERSION` | Warning | references `0Harmony` with version > `2.2.2.0` (e.g. Lib.Harmony 2.3.3). The stub facade is 2.2.2.0 and strict binding needs a reference rewrite/redirect, which the baker does not automate yet (`harmony-stub-facade.md` §6/§9) |
| `USES_CONTENT_PATCHER` / `USES_SPACECORE` / `USES_PYTK` | Warning (`content`) | assembly/type/string markers; runtime content patching / framework not in the offline build |
| `MANIFEST_UNSUPPORTED_DEPENDENCY` | Info (`content`) | manifest dependency names Content Patcher / SpaceCore / PyTK (kept Info so existing clean-manifest test semantics stay `Green`) |

`Microsoft.CSharp`/MonoMod are reported by the `dynamic-code` gate and skipped here to avoid
duplicates; unsupported API assemblies (WinForms/Registry/DirectX/Steamworks/...) are reported by
`unsupported-api`/`native`.

#### `dynamic-code`

| Code | Severity | Rule |
|---|---|---|
| `DYNAMIC_CODE` | Error / Info | Error for runtime type generation the build cannot handle: `TypeBuilder`, `AssemblyBuilder`, other `System.Reflection.Emit` builder types (MethodBuilder/ModuleBuilder/ConstructorBuilder/...), or `ILGenerator.Emit*`/Reflection.Emit references without `DynamicMethod` (the `aot-jit-shim` pass only rewrites `DynamicMethod`/`Expression.Compile`). Info when only `DynamicMethod`/`ILGenerator` lightweight IL generation is used: rewritten to the AOT-safe `StardewMAPI.Nx.JitShim` interpreter by GamePatcher pass `aot-jit-shim` |
| `DYNAMIC_CODE_ILGENERATION_ONLY` | Warning | references only `System.Reflection.Emit.ILGeneration`/`Primitives` metadata types (`OpCode`, `OpCodes`, `OperandType`, `ILGenerator`, `Label`, `LocalBuilder`) with no real emit; typical of Harmony transpiler bodies. Not an Error (does not turn the verdict Red), but the mod still needs the M3 `0Harmony` stub surface (`CodeInstruction`/`CodeMatcher`/`Transpilers`) to link in the AOT build |
| `DYNAMIC_DLR_UNSUPPORTED` | Error | `Microsoft.CSharp` reference / `Microsoft.CSharp.*` type: C# `dynamic` runtime binder is not linked in the trimmed build |
| `DYNAMIC_DLR_TYPE` | Warning | `System.Dynamic.*` / `System.Runtime.CompilerServices.CallSite*` without `Microsoft.CSharp` (suppressed when `DYNAMIC_DLR_UNSUPPORTED` is already reported) |
| `UNSUPPORTED_MONOMOD` | Error | reference to `MonoMod`/`MonoMod.*` (runtime detours need JIT/emit) |
| `REFLECTION_CREATE_DELEGATE` | Warning | call to `Delegate`/`MulticastDelegate`/`MethodInfo`/`MethodBase`/`DynamicMethod.CreateDelegate`; AOT-compatible only when the target method is compiled (static/non-generic/rooted) |
| `REFLECTION_MAKE_GENERIC` | Warning | `MethodInfo/MethodBase/MethodBuilder.MakeGenericMethod` or `Type/TypeBuilder/GenericTypeParameterBuilder.MakeGenericType`; only statically referenced instantiations are AOT-compiled |
| `INFO_EXPRESSION_COMPILE` | Info | `Expression.Compile/CompileToMethod/CompileDynamic`; mono-nx has no JIT and falls back to the managed `System.Linq.Expressions` interpreter (`aot-runtime-hazards.md` §2.2), so this is advisory, not an Error |

#### `harmony`

Aligned with `StardewMAPI.Nx.Patcher` v2 (`Patcher/README.md`) and the stub `0Harmony` facade
(`harmony-stub-facade.md`):

| Code | Severity | Rule |
|---|---|---|
| `HARMONY_TRANSPILER_UNSUPPORTED` | Info | `[HarmonyTranspiler]` (or inherited/derived attribute, e.g. custom attribute deriving `HarmonyTranspiler`); `stage_patch.sh`/`stage_bake.sh` execute transpilers offline at build time through `StardewMAPI.Nx.TranspilerHost` (default auto-enabled when the host and .NET 8 runtime are present), so this is advisory, not a blocker |
| `HARMONY_REVERSE_PATCH_UNSUPPORTED` | Error | `[HarmonyReversePatch]`; facade no-op returning `null`, Patcher has no support |
| `HARMONY_NON_ATTRIBUTE_PATCH` | Error | method named exactly `Prefix`/`Postfix`/`Transpiler`/`Finalizer` in a `[HarmonyPatch]` class with no role attribute; the stub discovers it by convention but the offline Patcher only scans attributed methods |
| `HARMONY_INSTANCE_PATCH_UNSUPPORTED` | Error | non-static patch method; Patcher only emits calls to static patch methods (`__instance` is supported) |
| `HARMONY_GENERIC_PATCH_UNSUPPORTED` | Error | generic patch method or patch class declared on a generic type |
| `HARMONY_PATCH_RETURN_TYPE_UNSUPPORTED` | Error | prefix not `void`/`bool`, postfix not `void`, finalizer not `void`/`System.Exception` |
| `HARMONY_PATCH_ARGUMENT_UNSUPPORTED` | Error | special args other than `__instance`, `__result`, `__state`, `__exception` (finalizers only), `__0`..`__N`, `___field` (e.g. `__args`, `__originalMethod`, `__returnRef`, `__runOriginal`, unknown `__*`); target params by plain name are accepted unchecked |
| `HARMONY_PATCH_TARGET_UNKNOWN` | Warning | no target type parsed from `[HarmonyPatch]` |
| `HARMONY_FACADE_MEMBER_UNSUPPORTED` | Error | calls to `HarmonyLib.AccessTools.FieldRefAccess`/`StructFieldRefAccess`/`StaticFieldRefAccess`/`MethodDelegate`/`MakeDeepCopy`, which the no-JIT facade does not implement |
| `DYNAMIC_HARMONY_CALL` | per call | `HarmonyLib.Harmony.PatchAll`/`PatchAllUncategorized`/`PatchCategory`: **Info** when attribute patches exist (stub routes to `HarmonyPlanRegistry`, Patcher applies attributes offline) else Warning; manual `Patch` resolved to supported offline entries (including transpiler entries executed by the offline transpiler host): **Info**; unresolved `Patch` (analyzer lacks game/target context or the Patcher cannot resolve it): **Warning** (runtime call is a logged no-op; the build-time Patcher may still resolve/apply it); `ReversePatch`: **Error**; resolved entry with an unsupported patch method: **Error**; `Unpatch*`: **Warning** (facade logs a no-op; offline patches stay active). Info issues respect `IncludeInformationalIssues` |

Finalizers: static attribute `[HarmonyFinalizer]` methods returning `void` or `System.Exception`
are **supported** by Patcher v2 (target body wrapped in try/catch; `__exception` by value or
`ref Exception` allowed in finalizers only) and are **not** flagged. Invalid finalizer return types,
instance/generic finalizers or `__exception` outside finalizers are flagged by the rules above.
Dynamic calls are still recorded in `DynamicHarmonyCalls` and reported per call site (caller type,
method, IL offset) regardless of the finding severity skipped when Info issues are disabled.

#### `native`, `unsupported-api`

| Code | Severity | Rule |
|---|---|---|
| `UNSUPPORTED_WIN32`, `UNSUPPORTED_STEAMWORKS`, `UNSUPPORTED_DIRECTX`, `UNSUPPORTED_SKIASHARP` | Error (`native` when P/Invoke, else `unsupported-api`) | P/Invoke module classification (`libSkiaSharp` = SkiaSharp, stubbed native imports) or assembly/type references |
| `UNSUPPORTED_WINFORMS`, `UNSUPPORTED_REGISTRY`, `UNSUPPORTED_SYSTEM_MANAGEMENT`, `UNSUPPORTED_SERVICE_PROCESS` | Error (`unsupported-api`) | desktop-only APIs |
| `UNSUPPORTED_PROCESS_START` | Info (`unsupported-api`) | `Process.Start`: GamePatcher's `patch-bcl` replaces `System.Diagnostics.Process` with a harmless shim (`Start` returns false/null); optional launch features do nothing but the mod loads |
| `PINVOKE_IMPORT` | Warning (`native`) | other native P/Invoke; the pipeline does not ship arbitrary native libraries |
| `SKIASHARP_REFERENCE` | Warning (`native`) | `SkiaSharp` assembly/type reference; direct SkiaSharp usage in a mod is still unsupported |
| `MOD_CONTENT_PNG_MANAGED_DECODER` | Info (`content`) | `IModContentHelper.Load` / `ModContentHelper.Load` with a literal/const/static-readonly `*.png` path. PNG is supported: GamePatcher pass `use-managed-mod-content-images` (wired by `stage_bake.sh`) rewrites SMAPI's `ModContentManager.LoadRawImageData` to decode with the managed `StardewMAPI.Nx.ModContent.dll` (no SkiaSharp/libSkiaSharp; `mod-content-images.md`). The analyzer sniffs the file's first 16 bytes in the mod folder and notes whether the PNG signature was verified |
| `MOD_CONTENT_NON_PNG_IMAGE_UNSUPPORTED` | Error (`content`) | (a) a literal `*.png` `ModContent.Load` whose file in the mod folder is not PNG (header sniffed: JPEG/WebP/BMP/GIF/TIFF/ICO/other non-PNG data), or (b) a literal load with a non-PNG image extension (`.jpg`, `.jpeg`, `.webp`, `.bmp`, `.gif`, `.tif`, `.tiff`, `.ico`). The managed decoder supports PNG only; desktop SkiaSharp may sniff some other formats, but the Switch build fails |
| `MOD_CONTENT_TMX_TRIM_RISK` | Warning (`content`) | `ModContent.Load` with a literal `*.tmx` path; `TMXTile` is a trimmed reference library with serialization IL2026 warnings (`aot-runtime-hazards.md` §3.4). Unchanged follow-up; tilesheet PNGs loaded through `LoadExact<Texture2D>` are covered by the managed decoder (`mod-content-images.md` §1.3) |

Other `GetApi`-adjacent API note: `AssetRequested` events and `ModContentManager.RawLoad`/
`ApplyEditors` are implemented in the no-JIT SMAPI engine (`BaseContentManager.cs`,
`GameContentManager.cs` `SMAPI_NO_JIT` branches), so the analyzer does not flag `AssetRequested`.

#### `api-proxy`

Mirrors the request-site portion of `StardewMAPI.Nx.Proxies` (`ProxyAnalysis.ScanRequests` /
`ResolveInterface`):

- Call site: generic method named `GetApi` with exactly one generic argument and one `string`
  parameter, declared in namespace `StardewModdingAPI` / `StardewModdingAPI.*`.
- Target UniqueID: preceding `ldstr`, `const` field, or `static readonly` field assigned a `ldstr` in
  the declaring type's `.cctor` (same lookback as Proxies; dynamic IDs are `null`).
- Interface resolution uses an isolated resolver that probes only the mod directory first, then
  explicit `AnalyzerOptions.SearchDirectories`, then the auto-discovered mod-set DLL index (sibling
  mod folders under the same mod-set root); it never probes the process working directory or host
  probing paths, so results are deterministic in-process. Unresolved Harmony references fall back to
  the in-memory `0Harmony` metadata stub (`HarmonyStubFactory`).
- If `GetApi<T>` has a generic parameter as `T` (a generic integration helper such as
  `BaseIntegration<TApi>.GetValidatedApi` or `SpaceShared.ModExtensions.GetApi<TInterface>`),
  `GetApiGenericResolver` finds the closed generic instantiations of the owning type/method in the
  same module (following nested generic parameters) and records one request per concrete interface;
  if no concrete instantiation is found the generic request remains unresolved.

| Code | Severity | Rule |
|---|---|---|
| `API_PROXY_INTERFACE_UNRESOLVED` | Error (`api-proxy`) | interface definition not found in the mod folder, `SearchDirectories`, or the mod-set DLL index (Proxies: `INTERFACE_NOT_RESOLVED`); generic-helper `GetApi<TApi>` calls with no concrete instantiation remain unresolved |
| `API_PROXY_NOT_AN_INTERFACE` | Error | requested type is not an interface (Proxies: `NOT_AN_INTERFACE`) |
| `API_PROXY_INTERFACE_NOT_PUBLIC` | Error | interface is not effectively public (Proxies: `INTERFACE_NOT_PUBLIC`; SMAPI `GetApi<T>` also requires public) |
| `API_PROXY_REQUEST` | Info | valid request; proxy can be generated; handled automatically by Proxies/Baking (`--api-proxies`) |

Member-shape validation (pointer/ref-return/static-abstract members, generic arity, rendering) stays
in Proxies/Baking and is not duplicated by the analyzer; a request the analyzer marks valid can
still fail proxy generation later.

#### `content`, `assets`, `runtime`

- `content`: content pack classification and unsupported frameworks/dependencies above, `USES_*`
  markers, PNG managed-decoder Info / non-PNG image Error / TMX Warning. Large content heuristics
  live in `assets`.
- `assets`: recursive folder scan (`ModFolderInfo`: file count, total bytes, largest file relative
  path/bytes, top-level `content.json`). Heuristic thresholds: single file > **64 MiB**
  (`LARGE_MOD_FILE`), total folder > **256 MiB** (`LARGE_MOD_DATA`), both Warning. These are
  practical staging/guest-heap review thresholds, not hard pipeline limits.
- `runtime`: additive Info issues (static constructor, async, threads, file I/O, sockets, HTTP).
  Controlled by `AnalyzerOptions.IncludeInformationalIssues` (default `true`; CLI `analyze` in the
  main `stardewmapi-nx` tool passes `--verbose` to enable them; the standalone analyzer CLI always
  uses the default).

## 3. User report

### Library

- `StardewMAPI.Nx.Analyzer.Reporting.ModReportBuilder.Build(reports)` → `ModSetReport`
  (`schema = stardewmapi-nx.analyzer-report/1`): sorted mods, verdict counts, overall verdict
  (`Fail` if any mod fails, else `Warn` if any warns, else `Pass` if any passes, else `Unknown`),
  bake-decision lists (`BakeableMods`, `BakeableWithWarningsMods`, `BlockedMods`, `NoCodeMods`,
  `NotModAssemblies`), deterministic `NextSteps`, and the full per-mod reports.
- `ModReportWriter.Render(report|reports, ReportFormat.Markdown|Text|Json)`: deterministic output
  (LF line endings, no timestamps); `TryParseFormat` (`markdown`/`md`, `text`/`txt`, `json`) and
  `InferFormat` (`.json` → Json, `.txt`/`.log` → Text, else Markdown).
- Report content: mods scanned + counts; summary table (kind, verdict, bake decision, target
  framework, Harmony attr/dyn counts, API proxy count, E/W/I); per-mod details (assembly, manifest,
  entry, folder size, all 13 gate results, Harmony patches with static/role/generic/signature info
  and dynamic call sites, API proxy request table with resolution/visibility/status, findings with
  gate + reason + recommendation); bake decisions ("what can be baked / what cannot"); next steps.
- JSON contains the full `ModSetReport` including `ModAnalysisReport` fields plus computed
  `Verdict`, `BakeDecision`, `Gates`, and `ApiProxyRequest.ProxySupported`.

### CLI (`stardewmapi-nx-analyzer`)

```text
stardewmapi-nx-analyzer analyze <dll> [<dll> ...] [--json <out>] [--report <out>] [--format markdown|text|json] [--no-folder]
stardewmapi-nx-analyzer scan <mods-dir> [--json <out>] [--report <out>] [--format markdown|text|json] [--no-folder]
```

- `--report <out>` writes the user report (creates parent directories, UTF-8 no BOM, LF). `-`
  prints only the report to stdout. `--format` overrides format inference from the report extension.
- Existing `--json` behaviour is unchanged; `--json -` and `--report -` cannot both target stdout
  (exit 2). When `--json -` is used together with `--report <file>`, the JSON stays pure on stdout
  and the report file is still written.
- Exit codes are unchanged: `0` analysis completed **even when mods fail the gate** (inspect the
  report/verdicts), `1` runtime/file error/nothing to scan, `2` invalid command line. `--format`
  without `--report`, invalid formats, missing option values, and unknown options exit 2.
- `scan` uses `ModAnalyzer.AnalyzeManifest` for each `manifest.json` (sorted), so content packs and
  asset-only folders appear in the table/report as `ContentPack`/`AssetOnly` rows rather than
  `Unknown`.
- `Program.Main` delegates to public `AnalyzerCli.Run(args, stdout, stderr)` so tests invoke the
  real CLI in-process and check files/stdout/stderr/exit codes.

## 4. Real example: NPCMapLocations 3.5.2 (temp copy)

Copy: `C:\Users\DreadLord\Desktop\NPCMapLocations` -> temp copy
`C:\Users\DreadLord\AppData\Local\Temp\opencode\analyzer-gates\NPCMapLocations` (SHA-256 of the
copied DLL `5198A381238F10E991DA70A9A06E730541711C9945E6D866B35D8DCA5921B5CB`, identical to the
untouched desktop original; nothing was written to the desktop folder or committed).

Commands (Markdown, text, and JSON reports):

```powershell
$exe = 'src\StardewMAPI.Nx.Analyzer.Cli\bin\Release\net11.0\stardewmapi-nx-analyzer.dll'
$dll = 'C:\Users\DreadLord\AppData\Local\Temp\opencode\analyzer-gates\NPCMapLocations\NPCMapLocations.dll'
dotnet $exe analyze $dll --report C:\Users\DreadLord\AppData\Local\Temp\opencode\analyzer-gates\npcml-report.md
dotnet $exe analyze $dll --report C:\Users\DreadLord\AppData\Local\Temp\opencode\analyzer-gates\npcml-report.txt
dotnet $exe analyze $dll --report C:\Users\DreadLord\AppData\Local\Temp\opencode\analyzer-gates\npcml-report.json
```

Result (all three exit 0):

- CLI table row: `Green | NPCMapLocations | 1 | yes | 0/0 | 0/0/5`.
- Report files: Markdown **5,144 B**, text **4,469 B**, JSON **9,215 B**.
- Report verdicts: `OverallVerdict = Pass` (pass 1, warn 0, fail 0, unknown 0);
  `Verdict = Pass` (`CompatibilityLevel = Green`), `BakeDecision = Bakeable`,
  `BakeableMods = ["NPC Map Locations 3.5.2 [Bouhm.NPCMapLocations]"]`, `BlockedMods = []`.
- Findings: **0 Error / 0 Warning / 5 Info** (Markdown/text/JSON agree).

**Interpretation - blocker resolved by the managed PNG decoder.** Before `dff16bf` the analyzer
reported `MOD_CONTENT_PNG_UNSUPPORTED` (Error, `native`) because `NPCMapLocations` calls
`helper.ModContent.Load<Texture2D>("assets/buildings.png")` inside its `AssetRequested` handler
(IL: `ldstr "assets/buildings.png"` -> `IModContentHelper::Load<Texture2D>(string)`) and desktop
SMAPI decoded PNG with SkiaSharp (`libSkiaSharp`, whose 901 P/Invokes are stubbed on Switch). The
managed decoder + GamePatcher pass `use-managed-mod-content-images` and `stage_bake.sh` helper
wiring (`StardewMAPI.Nx.ModContent.dll`) now make PNG assets work on Switch
(`mod-content-images.md`). The gate therefore emits Info `MOD_CONTENT_PNG_MANAGED_DECODER` (gate
`content`) instead of an Error; the report notes `PNG signature verified in the mod folder`. No
errors or warnings remain:

- `framework`: `.NETCoreApp,Version=v6.0` pass; `MinimumApiVersion 4.1.10` <= SMAPI 4.5.2 pass.
- `dependencies`: refs (`StardewModdingAPI`, `SMAPI.Toolkit.CoreInterfaces`, `Stardew Valley`,
  `StardewValley.GameData`, `MonoGame.Framework`, `xTile`, `Newtonsoft.Json`, `System.*`) are all
  known runtime assemblies; no missing dependency; no `0Harmony` reference.
- `harmony`: 0 attribute patches, 0 dynamic calls (pure SMAPI mod).
- `native`: pass (no direct SkiaSharp P/Invoke or other native import in the mod; PNG decoding is
  inside SMAPI and handled by the managed helper).
- `api-proxy`: 2 `GetApi<T>` requests, both resolved public interfaces declared in
  `NPCMapLocations.dll`:
  `Bouhm.Shared.Integrations.BetterGameMenu.IBetterGameMenuApi` -> `leclair.bettergamemenu`
  (`BetterGameMenuIntegration.Register` IL_0008) and
  `Bouhm.Shared.Integrations.GenericModConfigMenu.IGenericModConfigMenuApi` ->
  `spacechase0.GenericModConfigMenu` (`GenericModConfigMenuIntegration..ctor` IL_0016). Matches
  the `stardewmapi-nx-proxies` scan in `real-mod-test-subject.md`.
- `content`: pass with Info `MOD_CONTENT_PNG_MANAGED_DECODER`; no TMX load, no non-PNG image load,
  no Content Patcher/SpaceCore/PyTK markers.
- `assets`: 20 files, 274.5 KiB, largest `NPCMapLocations.dll` 158 KiB - no warning.
- `dynamic-code`, `unsupported-api`: pass (no dynamic code / unsupported APIs).
- Info: 2 `API_PROXY_REQUEST`, `MOD_CONTENT_PNG_MANAGED_DECODER`, `INFO_FILE_IO`,
  `INFO_STATIC_CONSTRUCTOR`.

### Full generated Markdown report (verbatim)

```markdown
# StardewMAPI-nx mod compatibility report

- **Schema:** `stardewmapi-nx.analyzer-report/1`
- **Overall verdict:** **PASS**
- **Mods scanned:** 1 (pass 1, warn 0, fail 0, unknown 0)

## Summary

| Mod | Kind | Verdict | Bake decision | Target framework | Harmony attr/dyn | API proxies | Findings E/W/I |
| --- | --- | --- | --- | --- | --- | --- | --- |
| NPC Map Locations 3.5.2 [Bouhm.NPCMapLocations] | SmapiCodeMod | Pass | Bakeable | .NETCoreApp,Version=v6.0 | 0/0 | 2 | 0/0/5 |

## Mods scanned

### NPC Map Locations 3.5.2 [Bouhm.NPCMapLocations] - PASS

- **Assembly:** `NPCMapLocations` (`C:\Users\DreadLord\AppData\Local\Temp\opencode\analyzer-gates\NPCMapLocations\NPCMapLocations.dll`)
- **Kind:** SmapiCodeMod
- **Verdict:** Pass (`CompatibilityLevel`: Green)
- **Bake decision:** Bakeable
- **Target framework:** `.NETCoreApp,Version=v6.0`
- **Entry:** `NPCMapLocations.ModEntry` - Entry(IModHelper) found
- **Manifest:** NPC Map Locations 3.5.2 by Bouhm; UniqueID `Bouhm.NPCMapLocations`; EntryDll `NPCMapLocations.dll` (matches); MinimumApiVersion `4.1.10`; dependencies: none
- **Folder:** 20 file(s), 274.5 KiB; largest `NPCMapLocations.dll` (158 KiB)
- **Gates:** input: pass; mod-entry: pass; manifest: pass; framework: pass; dependencies: pass; dynamic-code: pass; harmony: pass; native: pass; unsupported-api: pass; api-proxy: pass (API_PROXY_REQUEST); content: pass (MOD_CONTENT_PNG_MANAGED_DECODER); assets: pass; runtime: pass (INFO_FILE_IO, INFO_STATIC_CONSTRUCTOR)
- **Harmony patches:** 0 attribute patch(es) (prefix 0, postfix 0, finalizer 0, transpiler 0, reverse 0); 0 dynamic call(s)
  _No Harmony attributes or Harmony.Patch* calls detected._
- **API proxy requests (2):**

  | Requested interface | Target mod | Caller | Declaring assembly | Status |
  | --- | --- | --- | --- | --- |
  | `Bouhm.Shared.Integrations.BetterGameMenu.IBetterGameMenuApi` | `leclair.bettergamemenu` | `NPCMapLocations.Framework.BetterGameMenuIntegration.Register @ IL_0008` | `NPCMapLocations` | resolved public interface (proxy supported) |
  | `Bouhm.Shared.Integrations.GenericModConfigMenu.IGenericModConfigMenuApi` | `spacechase0.GenericModConfigMenu` | `NPCMapLocations.Framework.GenericModConfigMenuIntegration..ctor @ IL_0016` | `NPCMapLocations` | resolved public interface (proxy supported) |

- **Findings (5):**
  - **[info] `API_PROXY_REQUEST`** (gate `api-proxy`): GetApi<Bouhm.Shared.Integrations.BetterGameMenu.IBetterGameMenuApi>('leclair.bettergamemenu') in NPCMapLocations.Framework.BetterGameMenuIntegration.Register at IL_0008 requests a public interface from 'NPCMapLocations'; a baked proxy can be generated.
    - Recommendation: Handled automatically by StardewMAPI.Nx.Proxies/Baking (--api-proxies); when the provider mod is absent GetApi<T> returns null at runtime.
  - **[info] `API_PROXY_REQUEST`** (gate `api-proxy`): GetApi<Bouhm.Shared.Integrations.GenericModConfigMenu.IGenericModConfigMenuApi>('spacechase0.GenericModConfigMenu') in NPCMapLocations.Framework.GenericModConfigMenuIntegration..ctor at IL_0016 requests a public interface from 'NPCMapLocations'; a baked proxy can be generated.
    - Recommendation: Handled automatically by StardewMAPI.Nx.Proxies/Baking (--api-proxies); when the provider mod is absent GetApi<T> returns null at runtime.
  - **[info] `MOD_CONTENT_PNG_MANAGED_DECODER`** (gate `content`): Loads PNG mod content 'assets/buildings.png' through IModContentHelper.Load; SMAPI's ModContentManager.LoadRawImageData is rewritten by GamePatcher pass use-managed-mod-content-images to decode PNGs with StardewMAPI.Nx.ModContent.dll (managed, no SkiaSharp/libSkiaSharp). PNG signature verified in the mod folder.
    - Recommendation: No action needed for PNG assets: the bake stage (stage_bake.sh) patches StardewModdingAPI.dll and stages StardewMAPI.Nx.ModContent.dll when the helper is built (or pass --mod-content-images). Non-PNG formats (JPEG/WebP/BMP/GIF) inside a .png file are not decoded.
  - **[info] `INFO_FILE_IO`** (gate `runtime`): Uses System.IO APIs; Switch file paths must be redirected to the SD card or emulated paths.
    - Recommendation: Resolve files through SMAPI helpers (Helper.Data, ModContent, config) rather than hard-coded desktop paths.
  - **[info] `INFO_STATIC_CONSTRUCTOR`** (gate `runtime`): Mod type 'NPCMapLocations.ModEntry' has a static constructor (.cctor); it runs when the type is first accessed.
    - Recommendation: Keep static constructors deterministic and free of AOT-unsafe reflection/dynamic code.

## Bake decisions

- **Bakeable:** NPC Map Locations 3.5.2 [Bouhm.NPCMapLocations]
- **Bakeable with warnings:** none
- **Blocked:** none
- **No code (content packs / asset-only):** none
- **Not SMAPI mods:** none

## Next steps

1. All mods passed compatibility gates; run `stardewmapi-nx plan` / `build` to bake the catalog, API proxies and Harmony patch plan.
2. Bake 2 GetApi<T> request(s) with StardewMAPI.Nx.Proxies (automatic in `stardewmapi-nx-baking` / build); unresolved or non-public interfaces block proxy generation.
3. After baking and deploying, check the Switch/SMAPI log for runtime errors and missing APIs.
```

(Paths in the example point to the temporary copy; nothing from the mod was copied into the repo.
The text and JSON reports were generated from the same copy: JSON `OverallVerdict` is `"Pass"`,
`Counts` is `{ Pass: 1, Warn: 0, Fail: 0, Unknown: 0 }`, `BakeableMods` contains
`NPC Map Locations 3.5.2 [Bouhm.NPCMapLocations]`, and `Mods[0].Issues` has the same 5 Info entries
including `MOD_CONTENT_PNG_MANAGED_DECODER`.)

## 5. Tests and verification

Fixtures: existing `TestModFixture` (rich), `CleanModFixture`, `FixtureStubs`, `HarmonyStub`,
`StardewModdingAPI.Stub` (extended with `IModRegistry.GetApi<T>`/`IModHelper.ModRegistry`,
`IModContentHelper.Load<T>`/`IModHelper.ModContent` and a `Texture2D` stand-in), plus new
`GateContracts`, `GateWarnFixture` (resolved local `GetApi<T>`, `Expression.Compile`,
`Delegate.CreateDelegate`, `MakeGenericType/MakeGenericMethod`, valid static prefix/postfix/finalizer
including supported special args), `GateFailFixture` (dynamic/`Microsoft.CSharp`, unresolved and
non-public `GetApi<T>`, transpiler, convention-only postfix, instance postfix, invalid prefix return,
`__args`, reverse patch, `libSkiaSharp` P/Invoke, `AccessTools.FieldRefAccess`, non-PNG image paths
`assets/photo.jpg`/`assets/anim.webp`) and `PngModFixture`
(`ModContent.Load<Texture2D>("assets/buildings.png")`). Cecil-mutated copies of `CleanModFixture`
cover `.NETFramework`/`.NETStandard`/Windows TFM, `0Harmony 2.3.3` reference version, and an added
missing assembly reference. Sparse files cover the large-asset thresholds. Manifest `EntryDll`
path theory covers `..\Escape.dll`, `../Escape.dll`, `..\sub\..\Escape.dll`, `/tmp/Escape.dll`,
`C:\Escape.dll`, `\\server\share\Escape.dll` (all `ENTRY_DLL_OUTSIDE_MOD` on every host). PNG tests
cover verified/unverified PNG Info and mislabeled JPEG/WebP/BMP/GIF/non-PNG data blocked.
Reports/CLI cover Markdown/text/JSON, stdout `-`, format inference, `scan` with content
packs/asset-only folders, and every usage error.

Verification (2026-12-21, Release):

```text
dotnet test tests\StardewMAPI.Nx.Analyzer.Tests -c Release --nologo
  Passed! - Failed: 0, Passed: 47, Skipped: 0, Total: 47
  (11 pre-existing analyzer tests + 36 gate/report/CLI/PNG/path cases)

dotnet build src\StardewMAPI.Nx.Analyzer\StardewMAPI.Nx.Analyzer.csproj -c Release --nologo
  0 Warning(s), 0 Error(s)

dotnet build src\StardewMAPI.Nx.Analyzer.Cli\StardewMAPI.Nx.Analyzer.Cli.csproj -c Release --nologo
  0 Warning(s), 0 Error(s)

dotnet test tests\StardewMAPI.Nx.Cli.Tests -c Release --nologo
  Passed! - Failed: 0, Passed: 117, Skipped: 0, Total: 117   (existing CLI tests unaffected)
```

## 6. Limitations / known gaps

- **Static IL only.** No data-flow, string concatenation, or reflection-driven discovery (only
  literal/`const`/`static readonly` strings are read for `GetApi` IDs and ModContent paths;
  dynamic target IDs/paths are `null`/not flagged). Calls hidden behind helpers/wrappers or
  reflection are not seen.
- **Harmony target validation stays in Patcher.** The analyzer validates patch kinds, staticness,
  genericness, return types, special argument names, convention-only methods, reverse patches,
  missing facade `AccessTools` members and dynamic calls. It does **not** resolve target types or
  validate target existence/overloads, target exception handlers, generic targets, `__state` type
  consistency across patches, or injected `___field`/`__instance`/`__result` compatibility against
  the game DLLs — `Patcher apply` remains authoritative and may mark an analyzer-valid patch
  `unsupported`/`skipped`. `[HarmonyPrepare]`/`[HarmonyCleanup]`/`[HarmonyTargetMethod(s)]`,
  `[HarmonyBefore]`/`[HarmonyAfter]`, `HarmonyDelegate<T>` and facade-omitted helper types
  (`CodeInstruction`/`CodeMatcher`/`Transpilers`/`ExceptionBlock`) are not individually flagged
  except through the transpiler/type checks they accompany.
- **Harmony 2.3.3 binding.** `HARMONY_REFERENCE_VERSION` is only a Warning because the mono-nx
  static-link binding behavior is unverified and the baker has no automatic reference rewrite;
  mods compiled against `Lib.Harmony 2.3.3` may need a manual recompile against the 2.2.2.0 facade
  or a baker redirect before they load.
- **API proxy gate is request-level.** Resolution probes the mod folder, explicit
  `AnalyzerOptions.SearchDirectories` and the auto-discovered mod-set DLL index (no game/SMAPI
  reference directories here); member-shape failures (`UNSUPPORTED_INTERFACE_SHAPE`, ref returns,
  generic arity, static abstract members, rendering) are left to `StardewMAPI.Nx.Proxies`/Baking.
  `StardewMAPI.Nx.Proxies` (`ApiProxyScanner`) implements the same generic-helper expansion
  (`GenericGetApiResolver`), and Baking already searches every input mod directory.
- **Mod-set indexing heuristic.** `ModSetAssemblyIndex` walks up from the analyzed assembly's mod
  folder while ancestors contain other sibling mod branches (`manifest.json` within depth 2), then
  indexes all `*.dll` by file name under that root. Duplicate DLL names resolve deterministically to
  the first sorted path; assemblies outside any sibling-mod tree are only resolved from their own
  folder/`SearchDirectories`. Harmony references without a real `0Harmony.dll` use the metadata-only
  stub, so Harmony facade member validation still relies on name-based checks.
- **Runtime assembly allowlist is heuristic.** Any game-directory assembly not in the known list
  yields `MISSING_ASSEMBLY_DEPENDENCY` (Warning) even if present in the real game folder; local
  dependency probing is recursive under the mod folder only. Native P/Invokes into non-Windows,
  non-DirectX, non-Steam, non-Skia libraries are only `PINVOKE_IMPORT` warnings (no symbol-level
  check against the stub/link set).
- **Content/asset checks are heuristics.** ModContent checks only see direct
  `IModContentHelper.Load` literals (literal/`const`/`static readonly` string immediately before the
  call); XNB `.fnt`/`.json`/`.tbin` paths and dynamically built paths are not verified. Large-file
  thresholds (64 MiB / 256 MiB) are review heuristics, not enforced pipeline limits. Folder scanning
  is recursive and can be slow on very large mod folders.
- **ModContent PNG gate assumptions.** `MOD_CONTENT_PNG_MANAGED_DECODER` (Info) assumes the normal
  bake pipeline runs `stage_bake.sh` with the helper built (auto-detected
  `src/StardewMAPI.Nx.ModContent/bin/{Release,Debug}/net8.0/StardewMAPI.Nx.ModContent.dll`, or
  `--mod-content-images`) so `StardewModdingAPI.dll` is patched by `use-managed-mod-content-images`;
  if the helper is missing, `stage_bake.sh` only warns and records `mode = skipped`, leaving SMAPI on
  the stubbed SkiaSharp path despite the analyzer Info. The analyzer sniffs only the first 16 bytes
  of literal `*.png` files located inside the mod folder: missing/outside/unreadable files still
  produce Info with an "unverified" note; files whose magic bytes are JPEG/WebP/BMP/GIF/TIFF/ICO or
  any other non-PNG data, and literal non-PNG image extensions (`.jpg`, `.jpeg`, `.webp`, `.bmp`,
  `.gif`, `.tif`, `.tiff`, `.ico`), are Error `MOD_CONTENT_NON_PNG_IMAGE_UNSUPPORTED` because the
  managed decoder supports PNG only (desktop SkiaSharp may sniff some other formats); dynamic paths
  are not seen. TMX stays a Warning/follow-up (`MOD_CONTENT_TMX_TRIM_RISK`; tilesheet PNGs loaded
  through `LoadExact<Texture2D>` are covered by the managed decoder). Direct SkiaSharp use inside a
  mod remains `SKIASHARP_REFERENCE` (Warning) and `libSkiaSharp` P/Invoke `UNSUPPORTED_SKIASHARP`
  (Error, `native`); only SMAPI's own `LoadRawImageData` path is rewritten.
- **Manifest `EntryDll` paths.** Both `\` and `/` are normalized to the host separator and absolute
  paths (leading `/`, `X:\`, UNC) are rejected as `ENTRY_DLL_OUTSIDE_MOD` on every platform;
  backslash-containing names inside the mod folder resolve to their subdirectory. `EntryDll`
  matching in manifest diagnostics compares normalized file names.
- **Verdict/exit-code semantics.** `CompatibilityLevel`/`GateVerdict` reflect static findings only;
  a passing mod (`Bakeable`) can still fail at bake/compile/runtime (e.g. proxy shapes, Patcher
  target resolution, AOT coverage). The analyzer CLI keeps exit code 0 on Fail/Warn; callers must
  inspect the report/verdict.
- **Report format.** Deterministic by design: no timestamp/tool version, LF endings, ASCII-only
  rendering (dashes/arrows are `-`/`->`). JSON includes computed `Verdict`/`BakeDecision`/`Gates`
  on each report; those properties are read-only and recomputed from findings on deserialization.
