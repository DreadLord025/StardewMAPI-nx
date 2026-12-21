# Baked mod catalog generator (`StardewMAPI.Nx.Baking`)

> **SD root update (2026-12-21, `work/sd-data-root`):** all SD runtime paths moved from `sdmc:/stardew/...`
> to `sdmc:/switch/StardewMAPI-nx/...` (POSIX `/switch/StardewMAPI-nx/...`), next to the NRO/NSP. Paths below
> were mechanically updated; earlier run logs and code excerpts that still show `sdmc/stardew/...` host mount
> paths or `stardew/...` payload-relative paths refer to the previous layout.

Status: **Implemented and host-verified (65/65 xUnit tests, CLI end-to-end, generated catalog compiles with 0 warnings/0 errors against both the stub contract and the real no-JIT `StardewModdingAPI.dll` 4.5.2.0; `GetApi<T>` proxy generation from `StardewMAPI.Nx.Proxies` is integrated and verified end-to-end on real NPCMapLocations 3.5.2 — 3 generated proxies, compiled `BakedMods.dll`, runtime-loaded and forwarding through `BakedApiProxyRegistry`).** Not yet wired into the Switch launcher/NRO build or run under mono-nx/Switch hardware.

Date: 2026-12-20
Scope: host-side baker that turns a resolved mod set (Core discovery/dependency resolver or an explicit mod list) into the C# source + project + manifest consumed by the SMAPI 4.5.2 no-JIT hosting contract from [`smapi-nojit-implementation.md`](smapi-nojit-implementation.md) §3 (`external/Switch-Smapi` @ `076ffda`). Touches `src/StardewMAPI.Nx.Baking/` (library + nested `Cli/`), `tests/StardewMAPI.Nx.Baking.Tests/`, `src/StardewMAPI.Nx.Proxies/` (one-line keyword-namespace fix in `Internal/CSharpTypeRenderer.cs`) + one regression test in `tests/StardewMAPI.Nx.Proxies.Tests/`, and this doc plus `getapi-proxies.md`/`real-mod-test-subject.md`; `.sln`/READMEs/other projects untouched.

---

## 0. TL;DR

- **Library** `src/StardewMAPI.Nx.Baking/StardewMAPI.Nx.Baking.csproj` (net11.0, Mono.Cecil 0.11.6, references `StardewMAPI.Nx.Core` and `StardewMAPI.Nx.Proxies`; XML docs + `TreatWarningsAsErrors=true`, 0 warnings).
- **Generation** (`BakedModCatalogGenerator`): resolves specs from `BakingOptions.ModRoots` via Core `ModDiscovery` + `DependencyResolver` (or uses explicit `BakingOptions.Mods` in the given order), locates each assembly mod's `StardewModdingAPI.Mod` subclass with Cecil, hashes the entry DLL (`sha256`), validates/normalizes an optional `patch-plan.json`, scans/generates `GetApi<T>` proxies through `StardewMAPI.Nx.Proxies` (`ApiProxyScanner`/`ApiProxyGenerator`) when `EnableApiProxies` (default `true`), and renders a deterministic `BakedModCatalog.g.cs` implementing `IBakedModCatalog` (+ optional `IBakedProxyProvider` / `IBakedHarmonyPlanProvider`) with direct `typeof(global::<EntryType>)` roots and manifest data as `StardewModdingAPI.Toolkit.Serialization.Models.Manifest` constructor arguments.
- **Project emission + compile** (`BakedCatalogProjectBuilder`): emits `BakedMods.csproj` (default TFM `net8.0`, `HintPath` references with `Private=false` for the no-JIT `StardewModdingAPI.dll`, auto-resolved sibling `SMAPI.Toolkit.dll` / `SMAPI.Toolkit.CoreInterfaces.dll` / `Newtonsoft.Json.dll`, each mod entry DLL, optional extra references, and the game/contract references required by generated proxies) and can invoke `dotnet build` with output capture and cancellation.
- **Proxies integration** (`Internal/ApiProxyIntegration`): scans every assembly-mod entry DLL + the no-JIT `StardewModdingAPI.dll` (+ `ProxySearchDirectories`, game dir, MonoGame override), maps proxy diagnostics to `API_PROXY_*`, emits `GeneratedApiProxies.g.cs` + `api-proxies.json`, adds the proxy source as a `Compile` item and required references to the emitted project, makes `GeneratedBakedModCatalog.RegisterInterfaceProxies()` delegate to `new global::<ns>.GeneratedApiProxyRegistry().RegisterInterfaceProxies()`, and records an `apiProxies` summary (with `sourceHash`) in `baked-catalog.json`. Disabled with `--no-api-proxies` / `EnableApiProxies = false` (old catalog-only output).
- **Builder** (`BakedCatalogBuilder.Generate` / `BuildAsync` / `Build`): writes `BakedModCatalog.g.cs`, optional `GeneratedApiProxies.g.cs` + `api-proxies.json`, `<ProjectName>.csproj`, optional `patch-plan.json`, and `baked-catalog.json`; optional compile produces the catalog assembly path in `BakingResult.Compile.AssemblyPath`.
- **CLI** `src/StardewMAPI.Nx.Baking/Cli/StardewMAPI.Nx.Baking.Cli.csproj` (assembly `stardewmapi-nx-baking`): `generate --mods <dir> [...] --output <dir> [--smapi-dll <path>] [--patch-plan <json>] [--compile] [--json <out>] [--api-proxies|--no-api-proxies] [--game-dir <dir>] [--monogame-dll <path>] [--search-dir <dir>]...`, exit codes `0`/`1`/`2`.
- **Tests** `tests/StardewMAPI.Nx.Baking.Tests`: xUnit 2.9.3 / runner 3.1.5 / Test.Sdk 18.13.0, **65 tests**; self-contained stub `StardewModdingAPI` contract assembly (net8.0) mirroring the fork signatures (including `IModRegistry.GetApi<T>`, `Mod.GetApi`, `NoJitInterfaceProxyFactory`, `BakedApiProxyRegistry`) plus compiled fixture mod assemblies (normal, abstract-base chain, no entry, two entries, private ctor, GMCM-like consumer, shared-contract consumer, game-typed consumer).
- **Verification**: `dotnet test` → **65 passed / 0 failed**; `StardewMAPI.Nx.Proxies.Tests` → **53 passed / 0 failed**; CLI run on fixture mods → exit 0, compile succeeded; generated project compiled against the **real no-JIT `StardewModdingAPI.dll`** built from `external/Switch-Smapi/upstream/SMAPI` with `-p:SMAPI_NO_JIT=true` → **0 warnings / 0 errors**; real NPCMapLocations 3.5.2 bake → exit 0, 3 proxies, `BakedMods.dll` compiled 0 warnings/0 errors and runtime-loaded in a net8.0 probe (catalog entry + `RegisterInterfaceProxies()` + forwarding verified).

---

## 1. Contract consumed (from `external/Switch-Smapi` @ `076ffda`)

Source inspected: `upstream/SMAPI/src/SMAPI/Hosting/{IBakedModCatalog,BakedApiProxyRegistry,HarmonyPlanRegistry,EmbeddedEntry}.cs`, `SMAPI.Toolkit/Serialization/Models/Manifest*.cs`, `SMAPI.Toolkit.CoreInterfaces/IManifest*.cs`, `SMAPI/SemanticVersion.cs`, and the no-JIT branches of `Framework/SCore.cs`.

| Contract member | Exact shape | How the generated catalog satisfies it |
|---|---|---|
| `IBakedModCatalog` | `IReadOnlyList<BakedModEntry> Mods { get; }` | `Mods` property initialized with `new BakedModEntry[] { ... }` in bake-time load order. |
| `BakedModEntry` | `sealed record BakedModEntry(IManifest Manifest, string DirectoryPath, Type? ModType)`; `IsContentPack => ModType is null` | Positional constructor call with `Manifest:`, `DirectoryPath:` (host SD path), `ModType:` (`typeof(global::Ns.Entry)` for assembly mods, `null` for content packs). |
| `Manifest` (`[JsonConstructor]`) | `(string uniqueId, string name, string author, string description, ISemanticVersion version, ISemanticVersion? minimumApiVersion, ISemanticVersion? minimumGameVersion, string? entryDll, IManifestContentPackFor? contentPackFor, IManifestDependency[]? dependencies, string[]? updateKeys)` | Generated named-argument constructor call; `version`/`minimum*` use `new global::StardewModdingAPI.SemanticVersion("...")`; empty dependencies/updateKeys emit `null` (constructor normalizes to `[]`). |
| `ManifestContentPackFor` | `(string uniqueId, ISemanticVersion? minimumVersion)` | Emitted for content packs as `contentPackFor:`; `null` for assembly mods. |
| `ManifestDependency` | `(string uniqueId, ISemanticVersion? minimumVersion, bool required = true)` (+ `string?` overload) | Named args `uniqueId:`, `minimumVersion:` (null emitted as `(global::StardewModdingAPI.ISemanticVersion?)null` to avoid overload ambiguity), `@required:`. |
| `IBakedProxyProvider` | `void RegisterInterfaceProxies()` | Emitted when `EnableProxyProvider` (default `true`); body is empty unless `BakingOptions.ProxyRegistrations` supplies `(InterfaceType, ProxyType)` pairs, which emit `BakedApiProxyRegistry.Register(typeof(global::Iface), (instance, sourceModId, targetModId) => new global::Proxy(instance, sourceModId, targetModId))`. |
| `IBakedHarmonyPlanProvider` | `string HarmonyPlanJson { get; }` | Emitted when `EnableHarmonyPlanProvider` (default `true`); `"[]"` when no plan, otherwise the normalized `patch-plan.json` array embedded as a C# verbatim string literal (`@"..."`). |
| `EmbeddedEntry.Run(host, catalog)` | Casts catalog to the two optional interfaces, calls `RegisterInterfaceProxies()` and `HarmonyPlanRegistry.LoadFromJson(HarmonyPlanJson)`, then `SCore.RunEmbedded(host, catalog)`. | No host changes required; generated class is a `public sealed` parameterless class implementing all three interfaces. |
| No-JIT `SCore.TryLoadModEntry` | Requires `ModType` concrete `Mod` subclass; creates via `Activator.CreateInstance(Type)` | Baker requires a public concrete `StardewModdingAPI.Mod` subclass with a public parameterless constructor (else bake error). |

`DirectoryPath` is a **host path** (`sdmc:/switch/StardewMAPI-nx/Mods/<folder>` by default, configurable via `HostModsPath` / per-mod `HostDirectory`). It is the data directory SMAPI resolves `helper.Data`/translations/content packs against; assembly DLLs are not expected there. `Directory` in `baked-catalog.json` records the build-time source path so a packaging step can copy mod data files to the matching host directory.

---

## 2. Library layout and API

| File | Public surface / role |
|---|---|
| `StardewMAPI.Nx.Baking.csproj` | net11.0 library, `Mono.Cecil` 0.11.6, `ProjectReference` Core + Proxies, excludes `Cli/**`, `GenerateDocumentationFile=true`, `TreatWarningsAsErrors=true`. |
| `BakingOptions.cs` | `record BakingOptions`: `ModRoots`, `Mods`, `OutputDirectory`, `Namespace` (`StardewMAPI.Nx.Baked`), `CatalogClassName` (`GeneratedBakedModCatalog`), `ProjectName` (`BakedMods`), `TargetFramework` (`net8.0`), `SmapiAssemblyPath`, `AdditionalReferences`, `PatchPlanPath`, `EnableProxyProvider`, `EnableHarmonyPlanProvider`, `ProxyRegistrations`, `EnableApiProxies` (`true`), `GameDirectory`, `MonoGameAssemblyPath`, `ProxySearchDirectories`, `HostModsPath` (`sdmc:/switch/StardewMAPI-nx/Mods`), `Compile`, `Configuration` (`Release`). |
| `BakedModSpec.cs` | `record BakedModSpec` (UniqueID, Name, Author, Version, Description, Directory, ManifestPath, EntryDll, EntryDllPath, EntryType, MinimumApiVersion, MinimumGameVersion, ContentPackFor, ContentPackForMinimumVersion, Dependencies (`BakedModDependency`), UpdateKeys, HostDirectory; computed `IsContentPack`), `FromManifest`, `FromCandidate`, `FromLoadedMod`; `BakedModDependency`, `BakedProxyRegistration`. |
| `BakedCatalogManifest.cs` | `record BakedCatalogManifest` (`Schema = "stardewmapi-nx.baked-catalog/1"`, `Namespace`, `CatalogClass`, `Mods`, `PatchPlanPath`, `PatchPlanEntryCount`, `ApiProxies`, `GeneratedFiles`) and `BakedCatalogModRecord` (`uniqueId`, `name`, `version`, `directory`, `hostDirectory`, `isContentPack`, `entryType`, `assemblyName`, `entryDll`, `hash`, `contentPackFor`). |
| `BakedApiProxySummary.cs` | `BakedCatalogApiProxySummary` (`sourceFile`, `reportFile`, `namespace`, `registryClass`, `requestCount`, `interfaces`, `sourceHash`) and `BakedCatalogApiProxyRecord` (`interface`, `interfaceType`, `proxyType`, `declaringAssembly`, `requestedBy`, `requestedUniqueIds`, `memberCount`). |
| `BakingResult.cs` | `BakedResolvedMod`, `BakedCatalogGenerationResult` (in-memory source/manifest/patch plan/diagnostics + `ApiProxySource`, `ApiProxyGeneration`, `ApiProxyReferences`), `BakedCatalogCompileResult` (`Success`, `ExitCode`, `Output`, `AssemblyPath`), `BakingResult` (`Success`, `OutputDirectory`, `FilesWritten`, `Diagnostics`, `Manifest`, `CatalogSourcePath`, `ProjectPath`, `ManifestPath`, `PatchPlanPath`, `ApiProxySourcePath`, `ApiProxyReportPath`, `Compile`, `HasErrors`). |
| `BakingDiagnostic.cs` | `BakingDiagnostic` (Severity/Code/Message/ModId), `BakingSeverity { Info, Warning, Error }`. Stable codes include `NO_MODS`, `MOD_DISCOVERY`, `MOD_RESOLUTION`, `MOD_INVALID`, `MOD_INVALID_VERSION`, `MOD_NONSTANDARD_VERSION`, `DUPLICATE_MOD_ID`, `ENTRY_DLL_NOT_FOUND`, `ENTRY_DLL_INVALID`, `ENTRY_DLL_OUTSIDE_MOD`, `ENTRY_TYPE_NOT_FOUND`, `ENTRY_TYPE_AMBIGUOUS`, `ENTRY_TYPE_NOT_PUBLIC`, `ENTRY_TYPE_NO_DEFAULT_CTOR`, `HARMONY_PLAN_INVALID`, `HARMONY_PLAN_NOT_FOUND`, `SMAPI_ASSEMBLY_NOT_FOUND`, `SMAPI_ASSEMBLY_REQUIRED`, `SMAPI_REFERENCE_OMITTED`, `OUTPUT_REQUIRED`, `OUTPUT_WRITE_FAILED`, `COMPILE_FAILED`, `HOST_DIRECTORY_COLLISION`, and `API_PROXY_*` (see §7). |
| `BakingJson.cs` | Source-generated JSON (`BakingJsonContext` with `[JsonSerializable]` for `BakedCatalogManifest` and `BakingResult`; camelCase, indented, `WhenWritingNull`, `\n` line endings). `SerializeManifest`, `DeserializeManifest`, `SerializeResult`. No reflection serializer. |
| `Internal/CSharpText.cs` | Identifier/namespace/type rendering with keyword escaping (`@`), C# literal/verbatim literal quoting, XML escaping, host path normalization, file-component sanitization. |
| `Internal/EntryTypeResolver.cs` | Cecil scan: concrete `Mod` subclasses (walking base chains across same-assembly intermediate classes and the `StardewModdingAPI` assembly reference), explicit `EntryType` validation, public type + public parameterless ctor checks, ambiguity/missing diagnostics. |
| `Internal/BakedModSetResolver.cs` | Explicit mods win (with `MOD_ROOTS_IGNORED` warning if roots also given); otherwise `ModDiscovery.Discover` → `DependencyResolver.Resolve` and maps errors/warnings to diagnostics. Discovery/resolution errors fail the bake. |
| `Internal/HarmonyPlanValidator.cs` | Shape validation + normalization of patch-plan JSON (see §5). |
| `Internal/ApiProxyIntegration.cs` | Proxy step: option validation, `ApiProxyScanner.Scan` over mod entry DLLs + no-JIT SMAPI DLL, `ApiProxyGenerator.Generate`, `API_PROXY_*` diagnostic mapping, game/declaring-assembly reference resolution, `apiProxies` summary + `sourceHash`, game-reference skip/error policy (see §7). |
| `BakedCatalogSourceWriter.cs` | Deterministic `BakedModCatalog.g.cs` emitter (internal; `BakedCatalogFiles` name constants including `GeneratedApiProxies.g.cs`); `RegisterInterfaceProxies()` delegates to `GeneratedApiProxyRegistry` when proxies were generated. |
| `BakedModCatalogGenerator.cs` | `static BakedCatalogGenerationResult Generate(BakingOptions, CancellationToken = default)` — in-memory pipeline (option validation → spec resolution → entry resolution/hash → host directories → patch plan → proxies → manifest + source). |
| `BakedCatalogProjectBuilder.cs` | `GetProjectFileName`, `RenderProject` (includes `GeneratedApiProxies.g.cs` compile item + proxy references), `GetExpectedAssemblyPath`, `CompileAsync` (`dotnet build` captured stdout/stderr, kill on cancellation). |
| `BakedCatalogBuilder.cs` | `Generate` (write files only when generation has no errors; writes `GeneratedApiProxies.g.cs` + `api-proxies.json` when proxies exist), `BuildAsync` (generate + optional compile), `Build` (sync wrapper). |
| `Cli/Program.cs` + `Cli/StardewMAPI.Nx.Baking.Cli.csproj` | `stardewmapi-nx-baking generate ...` incl. `--api-proxies`/`--no-api-proxies`, `--game-dir`, `--monogame-dll`, `--search-dir`; `Program.RunAsync(args, output, error, ct)` is testable in-process. |

### Load order, entry type and host directory rules

- **ModRoots path**: Core `ModDiscovery.Discover` (validated manifests, deterministic folder scan) then `DependencyResolver.Resolve` → dependency-first load order (alphabetical UniqueID among ready mods; a content pack's `ContentPackFor` target is treated as a required dependency by Core, so the parent framework mod must be present or resolution fails).
- **Explicit `Mods`**: order is preserved as the caller's resolved order; duplicate UniqueIDs (case-insensitive), missing Name/Author/Version, invalid semantic versions and `EntryDll`/`ContentPackFor` exclusivity are validated.
- **Content packs**: `ModType: null`, `entryDll: null`, `contentPackFor` populated; an explicit `EntryType` on a content pack is ignored with `CONTENT_PACK_ENTRY_TYPE_IGNORED`.
- **Entry type resolution**: scans the entry DLL with Cecil for concrete `Mod` subclasses. 0 → `ENTRY_TYPE_NOT_FOUND`; >1 → `ENTRY_TYPE_AMBIGUOUS` (mirrors upstream SMAPI's "multiple subclasses" error); non-public or no public parameterless ctor → `ENTRY_TYPE_NOT_PUBLIC` / `ENTRY_TYPE_NO_DEFAULT_CTOR`; corrupt DLL → `ENTRY_DLL_INVALID`; EntryDll escaping the mod directory → `ENTRY_DLL_OUTSIDE_MOD`. Explicit `BakedModSpec.EntryType` bypasses scanning but is validated with the same rules. Nested types are emitted with `.` and keyword identifiers escaped.
- **Host directories**: `HostDirectory` override if set; else `HostModsPath.TrimEnd('/') + "/" + <source folder leaf>` (sanitized for path separators/control chars only, spaces preserved). If two mods collide, colliding derived entries fall back to `HostModsPath + "/" + sanitized(UniqueID)` with a `HOST_DIRECTORY_COLLISION` warning; explicit duplicate `HostDirectory` values are an error. A final pass guarantees uniqueness.
- **Determinism**: no timestamps, no absolute build paths in `BakedModCatalog.g.cs`; mod order comes from the resolver (or explicit list); UTF-8 no BOM, `\n` line endings; the same inputs (even cloned to another directory with the same folder names) produce byte-identical C#. `baked-catalog.json` intentionally records the build-time `directory`, so it differs across machine paths; `hash` is lowercase SHA-256 of the entry DLL bytes.
- **Versions**: validated with Core `SemanticVersion`; standard 3-part versions emit `new StardewModdingAPI.SemanticVersion("x.y.z")`. Because `StardewModdingAPI.SemanticVersion(string)` rejects non-standard 4-part versions, a 4-part version emits the numeric constructor `(major, minor, patch, prerelease, build)` and a `MOD_NONSTANDARD_VERSION` warning noting the 4th part is dropped.

---

## 3. Generated files

| File | Content |
|---|---|
| `BakedModCatalog.g.cs` | `// <auto-generated/>` header, `#nullable enable`, file-scoped namespace, `[GeneratedCode("StardewMAPI.Nx.Baking", "0.1.0")] public sealed class <CatalogClassName> : IBakedModCatalog[, IBakedProxyProvider][, IBakedHarmonyPlanProvider]`, `Mods` array of `BakedModEntry`, `HarmonyPlanJson` verbatim literal, `RegisterInterfaceProxies()` (delegates to `new global::<ns>.GeneratedApiProxyRegistry().RegisterInterfaceProxies()` when proxies exist). |
| `GeneratedApiProxies.g.cs` | Present when at least one `GetApi<T>` interface was planned; deterministic `StardewMAPI.Nx.Proxies` output: `GeneratedApiProxyDiagnostics`, `GeneratedApiProxyRuntime`, `GeneratedApiProxyRegistry : IBakedProxyProvider` and one explicit-interface proxy class per requested interface. |
| `api-proxies.json` | Present with `GeneratedApiProxies.g.cs`; `ProxiesJson` generation result (`stardewmapi-nx.api-proxies/1`: scan report, plan, diagnostics, `sourcePath`, `reportPath`, `filesWritten`). Like `baked-catalog.json`, it records build-machine absolute paths. |
| `<ProjectName>.csproj` (default `BakedMods.csproj`) | `OutputType=Library`, `TargetFramework` (default `net8.0`), `LangVersion=latest`, `Nullable=enable`, `ImplicitUsings=disable`, `EnableDefaultCompileItems=false`, `GenerateAssemblyInfo=false`, `Deterministic=true`, `AssemblyName=<ProjectName>`, `RootNamespace=<Namespace>`, `TreatWarningsAsErrors=true`; `<Compile Include="BakedModCatalog.g.cs" />` (+ `GeneratedApiProxies.g.cs` when present); `Reference` items with `HintPath` + `Private=false` for `StardewModdingAPI`, sibling `SMAPI.Toolkit.dll` / `SMAPI.Toolkit.CoreInterfaces.dll` / `Newtonsoft.Json.dll` when present next to it, `AdditionalReferences`, each mod entry DLL, and proxy-required references (game assemblies / interface-declaring contract assemblies). |
| `patch-plan.json` | Present when `PatchPlanPath` is supplied; normalized registry-shaped JSON array (entries only, `\n` line endings, trailing newline). |
| `baked-catalog.json` | Source-generated JSON manifest (`schema`, `namespace`, `catalogClass`, `mods` with `uniqueId`/`name`/`version`/`directory`/`hostDirectory`/`isContentPack`/`entryType`/`assemblyName`/`entryDll`/`hash`/`contentPackFor`, `patchPlanPath`, `patchPlanEntryCount`, optional `apiProxies` summary, `generatedFiles`). |

`BakedCatalogBuilder.Generate` writes nothing when generation has any `Error` diagnostic. `BuildAsync` returns `Success = compile.Success` when `Compile` is set and adds a `COMPILE_FAILED` diagnostic on failure.

---

## 4. Project emission and compilation

- `BakedCatalogProjectBuilder.RenderProject(options, generation)` throws `InvalidOperationException` for an unsuccessful generation result; references are deduplicated by path (case-insensitive on Windows) and by simple assembly name.
- `CompileAsync(projectPath, targetFramework, assemblyName, configuration, ct)` runs `dotnet build <project> -c <configuration> -nologo -v:minimal` with redirected stdout/stderr, `CancellationToken` support (`WaitForExitAsync`, kills the process tree on cancellation) and returns `ExitCode`, normalized combined `Output`, and `AssemblyPath` at `bin/<Configuration>/<TFM>/<AssemblyName>.dll` when exit code is 0 and the file exists.
- **TFM choice**: the generated project defaults to `net8.0` because the host has .NET SDK 11.0.101 with `Microsoft.NETCore.App.Ref` 8.0.31/10.0.12/11.0.1 installed in `C:\Program Files\dotnet\packs` (no local net6.0 targeting pack; NuGet cache has 6.0.36 but offline ref-pack resolution is not guaranteed). A `net8.0` project references the `net6.0` no-JIT `StardewModdingAPI.dll` cleanly; pass `--tfm net6.0`/`TargetFramework = "net6.0"` in environments with the net6.0 pack. Fixture mods and the stub contract also target `net8.0`.

---

## 5. Harmony plan integration

`BakedCatalogBuilder` does **not** depend on `StardewMAPI.Nx.Patcher`. `HarmonyPlanValidator` reads the file and accepts:

- a top-level JSON array of entries (registry shape, e.g. Patcher's `HarmonyPlanJson.SerializeRegistry` output);
- a top-level object with an `entries` array (case-insensitive key; e.g. the full Patcher `HarmonyPatchPlan` `{ "entries": [...], "dynamicCalls": [...] }`); `dynamicCalls` and other extra fields are ignored;
- PascalCase or camelCase property names; unknown fields (such as Patcher's `targetType`, `targetMethod`, `targetParameters`, `arguments`) are tolerated and preserved in the copied entries;
- `kind` as string `prefix|postfix|transpiler|finalizer` (case-insensitive) or integer `0..3`; `status` as `applied|skipped|unsupported` or `0..2`; `priority` as an integer; `before`/`after` as string arrays; string fields may be `null`; comments/trailing commas tolerated.

On success the entries array is normalized (indented JSON, relaxed escaping, `\n`) and used both for the copied `patch-plan.json` and the emitted `HarmonyPlanJson` verbatim literal; the manifest records `patchPlanPath: "patch-plan.json"` and `patchPlanEntryCount`. Invalid JSON, wrong field types, unknown enum strings/numbers, a non-array/non-object root, or an object without `entries` produce `HARMONY_PLAN_INVALID` errors and fail the bake without writing files. This matches `HarmonyPlanRegistry.LoadFromJson`'s `List<HarmonyPatchPlanEntry>`/`StringEnumConverter` behavior.

---

## 6. CLI

```
stardewmapi-nx-baking generate --mods <dir> [--mods <dir>...] --output <dir>
    [--smapi-dll <path>] [--patch-plan <json>] [--compile] [--json <out>]
    [--reference <path>]... [--namespace <name>] [--catalog-class <name>]
    [--project-name <name>] [--tfm <tfm>] [--host-mods-path <path>] [--configuration <name>]
    [--api-proxies | --no-api-proxies] [--game-dir <dir>] [--monogame-dll <path>]
    [--search-dir <dir>]...
```

Exit codes: `0` success (and compile success when `--compile`), `1` baking/compilation/IO error (including missing mod roots), `2` usage error. `--compile` without `--smapi-dll` fails with `SMAPI_ASSEMBLY_REQUIRED`. Proxy generation is on by default (`--api-proxies` explicitly enables, `--no-api-proxies` disables). Human summary lists the status, output directory, mod count split (assembly mods vs content packs), each resolved entry type (or content-pack target), patch plan entry count, an `API proxies: N interfaces, M requests -> GeneratedApiProxies.g.cs` section with each interface/proxy class/member count when proxies were generated, written files, compile result/output, and warnings/errors (warnings/errors go to stderr).

### 6.1 Exact CLI run on fixture mods (stub contract, with `--compile`)

Workspace `C:\Users\DreadLord\AppData\Local\Temp\opencode\baking-verify` contains `mods/` with three mod folders built from the test fixture assemblies (`Zulu Core` `z.core` v2.1.0 → `FixtureModZulu.dll`; `Alpha Mod` `a.alpha` v1.4.0 → `FixtureModAlpha.dll`, required dependency `z.core >= 2.0.0`; `Pack` `b.pack` v1.0.0 content pack for `z.core >= 2.0.0`, optional dependency `a.alpha`) and a one-entry PascalCase `patch-plan.json`.

```powershell
dotnet src\StardewMAPI.Nx.Baking\Cli\bin\Debug\net11.0\stardewmapi-nx-baking.dll generate `
  --mods C:\Users\DreadLord\AppData\Local\Temp\opencode\baking-verify\mods `
  --output C:\Users\DreadLord\AppData\Local\Temp\opencode\baking-verify\out `
  --smapi-dll C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\tests\StardewMAPI.Nx.Baking.Tests\bin\Debug\net11.0\StardewModdingAPI.dll `
  --patch-plan C:\Users\DreadLord\AppData\Local\Temp\opencode\baking-verify\patch-plan.json `
  --compile --json C:\Users\DreadLord\AppData\Local\Temp\opencode\baking-verify\result.json
```

Output (exit code `0`):

```
Baked catalog: succeeded
Output: C:\Users\DreadLord\AppData\Local\Temp\opencode\baking-verify\out
Mods: 3 (2 assembly mods, 1 content pack)
Entry types resolved:
  z.core -> FixtureModZulu.ModEntry (FixtureModZulu)
  a.alpha -> FixtureModAlpha.ModEntry (FixtureModAlpha)
  b.pack -> (content pack for z.core)
Patch plan: 1 entry -> patch-plan.json
Files written:
  C:\Users\DreadLord\AppData\Local\Temp\opencode\baking-verify\out\BakedModCatalog.g.cs
  C:\Users\DreadLord\AppData\Local\Temp\opencode\baking-verify\out\BakedMods.csproj
  C:\Users\DreadLord\AppData\Local\Temp\opencode\baking-verify\out\patch-plan.json
  C:\Users\DreadLord\AppData\Local\Temp\opencode\baking-verify\out\baked-catalog.json
Compile: succeeded -> C:\Users\DreadLord\AppData\Local\Temp\opencode\baking-verify\out\bin\Release\net8.0\BakedMods.dll
Compile output:
  Определение проектов для восстановления...
    Восстановлен C:\Users\DreadLord\AppData\Local\Temp\opencode\baking-verify\out\BakedMods.csproj (за 14 мс).
    BakedMods -> C:\Users\DreadLord\AppData\Local\Temp\opencode\baking-verify\out\bin\Release\net8.0\BakedMods.dll
  
  Сборка успешно завершена.
      Предупреждений: 0
      Ошибок: 0
  
  Прошло времени 00:00:00.20
```

### 6.2 Generated source (full `BakedModCatalog.g.cs` from that run)

```csharp
// <auto-generated/>
// Generated by StardewMAPI.Nx.Baking (stardewmapi-nx-baking). Do not edit this file manually.
#nullable enable

namespace StardewMAPI.Nx.Baked;

/// <summary>The static baked mod catalog consumed by the no-JIT SMAPI hosting contract.</summary>
/// <remarks>
/// Every assembly mod entry references its <c>Mod</c> entry type directly so the AOT compiler keeps the type
/// reachable; SMAPI creates it with <c>Activator.CreateInstance(Type)</c> and never calls <c>Assembly.Load</c>.
/// </remarks>
[global::System.CodeDom.Compiler.GeneratedCodeAttribute("StardewMAPI.Nx.Baking", "0.1.0")]
public sealed class GeneratedBakedModCatalog
    : global::StardewModdingAPI.Hosting.IBakedModCatalog,
      global::StardewModdingAPI.Hosting.IBakedProxyProvider,
      global::StardewModdingAPI.Hosting.IBakedHarmonyPlanProvider
{
    /// <summary>All baked mods in bake-time load order (manifests with dependencies resolved).</summary>
    public global::System.Collections.Generic.IReadOnlyList<global::StardewModdingAPI.Hosting.BakedModEntry> Mods { get; } =
        new global::StardewModdingAPI.Hosting.BakedModEntry[]
        {
        new global::StardewModdingAPI.Hosting.BakedModEntry(
            Manifest: new global::StardewModdingAPI.Toolkit.Serialization.Models.Manifest(
                uniqueId: "z.core",
                name: "Zulu Core",
                author: "Baking Verify",
                description: "Framework/core fixture mod",
                version: new global::StardewModdingAPI.SemanticVersion("2.1.0"),
                minimumApiVersion: null,
                minimumGameVersion: null,
                entryDll: "FixtureModZulu.dll",
                contentPackFor: null,
                dependencies: null,
                updateKeys: new string[] { "Nexus:1234" }),
            DirectoryPath: "sdmc:/switch/StardewMAPI-nx/Mods/Zulu Core",
            ModType: typeof(global::FixtureModZulu.ModEntry)),
        new global::StardewModdingAPI.Hosting.BakedModEntry(
            Manifest: new global::StardewModdingAPI.Toolkit.Serialization.Models.Manifest(
                uniqueId: "a.alpha",
                name: "Alpha Mod",
                author: "Baking Verify",
                description: "Dependent fixture mod",
                version: new global::StardewModdingAPI.SemanticVersion("1.4.0"),
                minimumApiVersion: null,
                minimumGameVersion: null,
                entryDll: "FixtureModAlpha.dll",
                contentPackFor: null,
                dependencies: new global::StardewModdingAPI.IManifestDependency[]
                {
                    new global::StardewModdingAPI.Toolkit.Serialization.Models.ManifestDependency(
                        uniqueId: "z.core",
                        minimumVersion: new global::StardewModdingAPI.SemanticVersion("2.0.0"),
                        @required: true)
                },
                updateKeys: null),
            DirectoryPath: "sdmc:/switch/StardewMAPI-nx/Mods/Alpha Mod",
            ModType: typeof(global::FixtureModAlpha.ModEntry)),
        new global::StardewModdingAPI.Hosting.BakedModEntry(
            Manifest: new global::StardewModdingAPI.Toolkit.Serialization.Models.Manifest(
                uniqueId: "b.pack",
                name: "Fixture Pack",
                author: "Baking Verify",
                description: "Content pack fixture",
                version: new global::StardewModdingAPI.SemanticVersion("1.0.0"),
                minimumApiVersion: null,
                minimumGameVersion: null,
                entryDll: null,
                contentPackFor: new global::StardewModdingAPI.Toolkit.Serialization.Models.ManifestContentPackFor(
                    uniqueId: "z.core",
                    minimumVersion: new global::StardewModdingAPI.SemanticVersion("2.0.0")),
                dependencies: new global::StardewModdingAPI.IManifestDependency[]
                {
                    new global::StardewModdingAPI.Toolkit.Serialization.Models.ManifestDependency(
                        uniqueId: "a.alpha",
                        minimumVersion: (global::StardewModdingAPI.ISemanticVersion?)null,
                        @required: false)
                },
                updateKeys: null),
            DirectoryPath: "sdmc:/switch/StardewMAPI-nx/Mods/Pack",
            ModType: null)
        };

    /// <summary>The embedded Harmony patch plan JSON (registry-shaped array) applied offline.</summary>
    public string HarmonyPlanJson => @"[
  {
    ""ModId"": ""a.alpha"",
    ""Owner"": ""a.alpha"",
    ""Target"": ""StardewValley.Game1::Update(Microsoft.Xna.Framework.GameTime)"",
    ""TargetAssembly"": ""Stardew Valley"",
    ""Kind"": ""Prefix"",
    ""PatchMethod"": ""FixtureModAlpha.Patches:Update_Prefix"",
    ""Priority"": 500,
    ""Before"": [
      ""z.core""
    ],
    ""After"": [],
    ""Category"": null,
    ""Discovery"": ""attribute"",
    ""Status"": ""Applied"",
    ""Reason"": null
  }
]";

    /// <summary>Registers the build-time generated <c>GetApi&lt;T&gt;</c> interface proxy factories.</summary>
    public void RegisterInterfaceProxies()
    {
        // No interface proxies were registered by the baker.
    }
}
```

### 6.3 Generated project excerpt (`BakedMods.csproj` from the stub run)

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <OutputType>Library</OutputType>
    <TargetFramework>net8.0</TargetFramework>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
    <GenerateDocumentationFile>false</GenerateDocumentationFile>
    <Deterministic>true</Deterministic>
    <AssemblyName>BakedMods</AssemblyName>
    <RootNamespace>StardewMAPI.Nx.Baked</RootNamespace>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>

  <ItemGroup>
    <Compile Include="BakedModCatalog.g.cs" />
  </ItemGroup>

  <ItemGroup>
    <Reference Include="StardewModdingAPI">
      <HintPath>...\StardewMAPI.Nx.Baking.Tests\bin\Debug\net11.0\StardewModdingAPI.dll</HintPath>
      <Private>false</Private>
    </Reference>
    <Reference Include="FixtureModZulu">
      <HintPath>...\baking-verify\mods\Zulu Core\FixtureModZulu.dll</HintPath>
      <Private>false</Private>
    </Reference>
    <Reference Include="FixtureModAlpha">
      <HintPath>...\baking-verify\mods\Alpha Mod\FixtureModAlpha.dll</HintPath>
      <Private>false</Private>
    </Reference>
  </ItemGroup>

</Project>
```

### 6.4 Generated manifest excerpt (`baked-catalog.json`)

```json
{
  "schema": "stardewmapi-nx.baked-catalog/1",
  "namespace": "StardewMAPI.Nx.Baked",
  "catalogClass": "GeneratedBakedModCatalog",
  "mods": [
    {
      "uniqueId": "z.core",
      "name": "Zulu Core",
      "version": "2.1.0",
      "directory": "C:\\Users\\DreadLord\\AppData\\Local\\Temp\\opencode\\baking-verify\\mods\\Zulu Core",
      "hostDirectory": "sdmc:/switch/StardewMAPI-nx/Mods/Zulu Core",
      "isContentPack": false,
      "entryType": "FixtureModZulu.ModEntry",
      "assemblyName": "FixtureModZulu",
      "entryDll": "FixtureModZulu.dll",
      "hash": "018e971be2cff1db627f1201739c49647b0de47b9d5927aa177e0273818c8c88"
    },
    {
      "uniqueId": "b.pack",
      "name": "Fixture Pack",
      "version": "1.0.0",
      "directory": "C:\\Users\\DreadLord\\AppData\\Local\\Temp\\opencode\\baking-verify\\mods\\Pack",
      "hostDirectory": "sdmc:/switch/StardewMAPI-nx/Mods/Pack",
      "isContentPack": true,
      "contentPackFor": "z.core"
    }
  ],
  "patchPlanPath": "patch-plan.json",
  "patchPlanEntryCount": 1,
  "generatedFiles": [
    "BakedModCatalog.g.cs",
    "BakedMods.csproj",
    "patch-plan.json",
    "baked-catalog.json"
  ]
}
```

(Second mod `a.alpha` elided here for brevity; the real file contains all three mods in load order `z.core`, `a.alpha`, `b.pack`.)

---

## 7. Proxies integration

`StardewMAPI.Nx.Baking` references `StardewMAPI.Nx.Proxies` and runs the proxy scan/generation as step 5 of `BakedModCatalogGenerator.Generate` (after mod resolution and Harmony plan validation, before manifest/source emission). This implements the wiring contract from [`getapi-proxies.md`](getapi-proxies.md) §8.

### 7.1 New options and CLI flags

| `BakingOptions` property | Default | CLI flag | Meaning |
|---|---|---|---|
| `EnableApiProxies` | `true` | `--api-proxies` / `--no-api-proxies` | Scan mods + SMAPI for `GetApi<T>` calls, generate `GeneratedApiProxies.g.cs` + `api-proxies.json`, add them to the emitted project and delegate `RegisterInterfaceProxies()`. `false` restores the exact pre-integration catalog-only output. |
| `GameDirectory` | `null` | `--game-dir <dir>` | Directory with `Stardew Valley.dll`, `StardewValley.GameData.dll`, `MonoGame.Framework.dll`, `xTile.dll`, `BmFont.dll`; used as a scan search directory and to reference the game assemblies from the emitted project. |
| `MonoGameAssemblyPath` | `null` | `--monogame-dll <path>` | Explicit `MonoGame.Framework.dll` override (replaces the copy in `GameDirectory`). |
| `ProxySearchDirectories` | `[]` | `--search-dir <dir>` (repeatable) | Extra scan search directories for shared contract assemblies; an assembly found there that declares a proxied interface is also referenced by the emitted project. |

### 7.2 Pipeline behavior

1. **Skip guards.** With `EnableApiProxies = false` the proxy step returns immediately (no scan, no diagnostics, no files, catalog source unchanged). With `EnableApiProxies = true` and `EnableProxyProvider = false` → warning `API_PROXY_PROVIDER_DISABLED`, proxies skipped. Without `SmapiAssemblyPath` → warning `API_PROXIES_SMAPI_REQUIRED`, proxies skipped (the catalog still generates; `--compile` without `--smapi-dll` already fails earlier with `SMAPI_ASSEMBLY_REQUIRED`).
2. **Scan inputs.** Every assembly-mod entry DLL in bake-time load order plus the no-JIT `StardewModdingAPI.dll` (which has its own `GetApi<IGenericModConfigMenuApi>` call site in `GenericModConfigMenuIntegration.cs:93`). The scanner's search path is the input directories (mod directories + SMAPI directory) plus `ProxySearchDirectories`, `GameDirectory` and the directory of `MonoGameAssemblyPath`.
3. **Diagnostics.** `ApiProxyScanner.Scan` + `ApiProxyGenerator.Generate` diagnostics are mapped 1:1 to `BakingDiagnostic` with code `API_PROXY_<ProxyCode>` (for example `API_PROXY_INTERFACE_NOT_RESOLVED`, `API_PROXY_SEARCH_DIRECTORY_NOT_FOUND`, `API_PROXY_UNSUPPORTED_MEMBER`, `API_PROXY_DUPLICATE_INTERFACE_NAME`), severity preserved, `ModId` resolved from the diagnostic's assembly when it is a baked mod, and the interface name prefixed to the message when present. Any mapped `Error` fails the bake (no files written, consistent with the rest of the generator). The step adds `API_PROXY_GAME_DIRECTORY_INVALID`, `API_PROXY_GAME_DIRECTORY_NOT_FOUND`, `API_PROXY_MONOGAME_INVALID_PATH`, `API_PROXY_MONOGAME_NOT_FOUND`, `API_PROXY_GAME_REFERENCES_MISSING`, `API_PROXY_CLASS_NAME_CONFLICT` and `API_PROXY_REFERENCE_NOT_FOUND`.
4. **No requests / no interfaces.** If the plan has zero interfaces (for example fixture mods with no `GetApi` calls), no proxy source/summary is produced and the generated files, csproj, catalog source and manifest are unchanged from the pre-proxy behavior. When `Namespace` equals the catalog namespace and `CatalogClassName` equals `GeneratedApiProxyRegistry`, generation fails with `API_PROXY_CLASS_NAME_CONFLICT`.
5. **Game references.** All existing known game DLLs in `GameDirectory` are referenced (`Stardew Valley.dll` → `Stardew Valley`, `StardewValley.GameData.dll`, `xTile.dll`, `BmFont.dll`, `MonoGame.Framework.dll`; `MonoGameAssemblyPath` replaces MonoGame). The *required* set is derived from the rendered proxy plan types: `global::StardewValley.*` needs `Stardew Valley.dll` + `StardewValley.GameData.dll` + `MonoGame.Framework.dll`; `global::StardewValley.GameData.*` needs `StardewValley.GameData.dll`; `global::Microsoft.Xna.Framework*` needs `MonoGame.Framework.dll`; `global::xTile.*` needs `xTile.dll`; `global::BmFont.*` needs `BmFont.dll`. Missing required game assemblies: with `Compile = true` → **Error** `API_PROXY_GAME_REFERENCES_MISSING` (fail with a hint for `--game-dir`/`--monogame-dll`); without `Compile` → **Warning** `API_PROXY_GAME_REFERENCES_MISSING` and proxies are skipped (catalog-only output stays compilable). A configured but non-existent `GameDirectory` yields warning `API_PROXY_GAME_DIRECTORY_NOT_FOUND`.
6. **Interface-declaring assemblies.** If a plan entry's `DeclaringAssembly` is not already referenced (SMAPI, a mod assembly, `AdditionalReferences` by file name, or a game reference), the assembly is located in the candidate directories (mod directories, SMAPI directory, `GameDirectory`, MonoGame directory, existing `ProxySearchDirectories`) by `<Name>.dll/.exe`, then by `AdditionalReferences` file name, then by an assembly-name metadata scan; it is added to `BakedCatalogGenerationResult.ApiProxyReferences` and the csproj. Not found → Error `API_PROXY_REFERENCE_NOT_FOUND`.
7. **Generated catalog.** When proxies exist, `RegisterInterfaceProxies()` emits `new global::<ProxyNamespace>.GeneratedApiProxyRegistry().RegisterInterfaceProxies();` (in addition to any manual `BakedProxyRegistration` calls). This avoids the `CSharpText.RenderFullName` limitation for closed generic interfaces noted in `getapi-proxies.md` §8.
8. **Files.** `GeneratedApiProxies.g.cs` (source from `ApiProxyGenerator`) and `api-proxies.json` (`ProxiesJson.SerializeGenerationResult` with `sourcePath`/`reportPath`/`filesWritten` set) are written after `BakedModCatalog.g.cs` and before the project file; both are listed in `baked-catalog.json.generatedFiles` and `BakingResult.FilesWritten` (`BakingResult.ApiProxySourcePath` / `ApiProxyReportPath`). `BakedMods.csproj` gains `<Compile Include="GeneratedApiProxies.g.cs" />` and the proxy references.
9. **Manifest summary.** `baked-catalog.json` gains `apiProxies`: `sourceFile`, `reportFile`, `namespace`, `registryClass`, `requestCount`, `interfaces` (each with `interface`, `interfaceType`, `proxyType`, `declaringAssembly`, `requestedBy`, `requestedUniqueIds`, `memberCount`) and `sourceHash` (lowercase SHA-256 of the `GeneratedApiProxies.g.cs` UTF-8 bytes). `apiProxies` is omitted when no proxies were generated.
10. **Determinism.** `GeneratedApiProxies.g.cs` is deterministic (no timestamps/paths), and `sourceHash`/the summary records are stable across runs and cloned mod roots. `BakedMods.csproj` and `api-proxies.json` contain absolute build paths by design (like `baked-catalog.json`).

### 7.3 Stub contract and fixtures extended

`Fixtures/StubSmapi/Contract.cs` now also mirrors the fork's `IModRegistry.GetApi<T>`, `IModHelper.ModRegistry`, `IModInfo`/`IMod`/`Mod.GetApi()`/`GetApi(IModInfo)`, `IMonitor`/`LogLevel`, `IInterfaceProxyFactory` and `NoJitInterfaceProxyFactory` (direct cast → `BakedApiProxyRegistry.TryCreate` → warn + `null!`). New fixture projects: `FixtureModConsumer` (mod-embedded GMCM-like `IGenericModConfigMenuApi` with 3 members and a `GetApi<IGenericModConfigMenuApi>("spacechase0.GenericModConfigMenu")` call), `FixtureContracts` + `FixtureModSharedConsumer` (interface in a separate contract assembly found via search dir), `FixtureModGameConsumer` (interface using a `StardewValley.Menus.FakeMenu` stand-in type to exercise game-reference rules).

### 7.4 Tests added

| Test | Coverage |
|---|---|
| `ApiProxyTests.Generate_ConsumerMod_GeneratesProxyFilesManifestAndCatalogDelegation` | Generated proxy source/catalog delegation, csproj compile item + refs, manifest `apiProxies` summary incl. `sourceHash`, `api-proxies.json` content. |
| `ApiProxyTests.Generate_ConsumerMod_WithApiProxiesDisabled_KeepsCatalogOnlyOutput` | `EnableApiProxies = false` → 3 files, empty registration comment, no `apiProxies`. |
| `ApiProxyTests.Generate_ConsumerMod_WithoutSmapiReference_WarnsAndSkipsProxies` | `API_PROXIES_SMAPI_REQUIRED` warning, skipped proxies. |
| `ApiProxyTests.Generate_WithInvalidProxySearchDirectory_WarnsAndContinues` | `API_PROXY_SEARCH_DIRECTORY_NOT_FOUND` warning mapped from scanner. |
| `ApiProxyTests.Generate_SharedContractMod_WithoutSearchDirectory_FailsWithInterfaceNotResolved` | `API_PROXY_INTERFACE_NOT_RESOLVED` error + `ModId`, no files. |
| `ApiProxyTests.Generate_SharedContractMod_WithSearchDirectory_GeneratesProxyReferenceAndCompiles` | `--search-dir` resolution, `FixtureContracts` reference, compile 0 warnings/errors. |
| `ApiProxyTests.Generate_GameConsumer_WithoutGameDirectory_WarnsAndSkipsProxies` | `API_PROXY_GAME_REFERENCES_MISSING` warning + skip. |
| `ApiProxyTests.Generate_GameConsumer_WithCompileAndMissingGameReferences_Fails` | Same with `Compile = true` → Error, bake fails. |
| `ApiProxyTests.Generate_GameConsumer_WithGameDirectory_AddsGameReferencesAndMonoGameOverride` | Game refs added from `GameDirectory`; `MonoGameAssemblyPath` replaces the game dir MonoGame reference. |
| `ApiProxyTests.Generate_ConsumerMod_ProxySourceAndManifestHashAreDeterministic` | Same inputs/cloned roots/repeated writes → identical proxy source, catalog source, project and manifest; stable `sourceHash`. |
| `ApiProxyTests.BuildAsync_ConsumerMod_CompilesAndRegistersForwardingProxyAtRuntime` | Compiles `BakedMods.dll`, loads it, checks catalog entry, calls `RegisterInterfaceProxies()`, `BakedApiProxyRegistry.TryCreate<IGenericModConfigMenuApi>` and forwarding of `Register`/`AddBoolOption`/`AddSectionTitle` (incl. optional defaults). |
| `ApiProxyTests.NoJitInterfaceProxyFactory_UsesDirectCastForMatchingInterfaceAndBakedProxyOtherwise` | Stub `NoJitInterfaceProxyFactory`: direct cast pass-through, baked proxy fallback, warning + `null` for unregistered interfaces. |
| `CliTests.Cli_Generate_NoApiProxies_SkipsProxyFiles` | `--no-api-proxies` CLI end-to-end. |
| `CliTests.Cli_Generate_ApiProxiesWithSearchDirectory_GeneratesProxyFilesAndSummary` | `--api-proxies --search-dir` CLI end-to-end, summary + csproj ref. |
| `ModelsAndJsonTests.ManifestJson_WithApiProxies_RoundTripsSummary` | Source-generated JSON round-trip of `apiProxies`. |

The stub-backed runtime tests live in the `BakedApiProxyRegistry` xUnit collection (`DisableParallelization = true`) together with `CompileAndRunTests` so the process-wide static registry is never raced.

### 7.5 Real NPCMapLocations 3.5.2 bake (temp workspace `C:\Users\DreadLord\AppData\Local\Temp\opencode\npcml-bake`)

Mod copy: `mods\NPCMapLocations\` (manifest, `NPCMapLocations.dll` SHA-256 `5198a381238f10e991da70a9a06e730541711c9945e6d866b35d8dca5921b5cb` — identical to the desktop original, which was not modified, plus `assets\` and `i18n\`).

```powershell
dotnet src\StardewMAPI.Nx.Baking\Cli\bin\Release\net11.0\stardewmapi-nx-baking.dll generate `
  --mods C:\Users\DreadLord\AppData\Local\Temp\opencode\npcml-bake\mods `
  --output C:\Users\DreadLord\AppData\Local\Temp\opencode\npcml-bake\out `
  --smapi-dll C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\external\Switch-Smapi\upstream\SMAPI\src\SMAPI\bin\Release\StardewModdingAPI.dll `
  --game-dir "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" `
  --compile --json C:\Users\DreadLord\AppData\Local\Temp\opencode\npcml-bake\result.json
```

Exit code `0`; output files:

| File | Size | Notes |
|---|---|---|
| `BakedModCatalog.g.cs` | 2,476 B | `Bouhm.NPCMapLocations` v3.5.2 → `NPCMapLocations.ModEntry`, `DirectoryPath: "sdmc:/switch/StardewMAPI-nx/Mods/NPCMapLocations"`, `RegisterInterfaceProxies()` → `new global::StardewMAPI.Nx.Baked.GeneratedApiProxyRegistry().RegisterInterfaceProxies();` |
| `GeneratedApiProxies.g.cs` | 28,158 B (361 lines) | 3 proxy classes + registry + runtime + diagnostics; `sourceHash a6e1db87b03c8d41d0fd6dfbbb5a8e6e9834dd6d654440b9f1aa5c7d0fe99bee` |
| `api-proxies.json` | 35,254 B | scan report (3 requests), plan (3 interfaces), diagnostics (0) |
| `BakedMods.csproj` | 3,028 B | compile items for both `.g.cs`; 10 references |
| `baked-catalog.json` | 2,915 B | catalog mod hash + `apiProxies` summary |
| `bin\Release\net8.0\BakedMods.dll` | 17,920 B | SHA-256 `2ce220ea30589471d90f8654a095627928b3bcc3914c8dd72f825940aa925655`; compiled with **0 warnings / 0 errors** |

Generated proxies (3 interfaces, 3 requests):

| Interface | Declaring assembly | Requested by / unique ID | Members |
|---|---|---|---|
| `Bouhm.Shared.Integrations.BetterGameMenu.IBetterGameMenuApi` | `NPCMapLocations` | `NPCMapLocations` / `leclair.bettergamemenu` | 1 (`RegisterImplementation` with `IClickableMenu`) |
| `Bouhm.Shared.Integrations.GenericModConfigMenu.IGenericModConfigMenuApi` | `NPCMapLocations` | `NPCMapLocations` / `spacechase0.GenericModConfigMenu` | 10 |
| `StardewModdingAPI.Integrations.GenericModConfigMenu.IGenericModConfigMenuApi` | `StardewModdingAPI` | `StardewModdingAPI` / `spacechase0.GenericModConfigMenu` | 5 |

The first two are NPCMapLocations's interfaces (the "both proxies" target); the third comes from scanning the real no-JIT `StardewModdingAPI.dll` itself (its own GMCM integration `GetApi` call, `GenericModConfigMenuIntegration.cs:93`), as planned in `getapi-proxies.md` §7.3/§8. `BakedMods.csproj` references `StardewModdingAPI`, `SMAPI.Toolkit`, `SMAPI.Toolkit.CoreInterfaces`, `Newtonsoft.Json`, `NPCMapLocations`, `Stardew Valley`, `StardewValley.GameData`, `xTile`, `BmFont` and `MonoGame.Framework` (all `Private=false`). The installed game's **MonoGame 3.8.0.1641** compiled cleanly, so the compatible 3.8.6.1 build was not needed.

**Determinism check.** A second bake into `out2` produced byte-identical `BakedModCatalog.g.cs` (`76982fe3…`), `GeneratedApiProxies.g.cs` (`a6e1db87…`), `BakedMods.csproj` (`ace75de1…`) and `baked-catalog.json` (`8fb55609…`). The compiled `BakedMods.dll` hashes differ between `out`/`out2` because the SDK MVID includes the compile-time source path even with `Deterministic=true`.

**Cecil inspection of compiled `BakedMods.dll`** (Mono.Cecil 0.11.6, temp inspector project):

```text
GeneratedApiProxy_Bouhm_Shared_Integrations_BetterGameMenu_IBetterGameMenuApi
  implements Bouhm.Shared.Integrations.BetterGameMenu.IBetterGameMenuApi (5 methods)
GeneratedApiProxy_Bouhm_Shared_Integrations_GenericModConfigMenu_IGenericModConfigMenuApi
  implements Bouhm.Shared.Integrations.GenericModConfigMenu.IGenericModConfigMenuApi (14 methods)
GeneratedApiProxy_StardewModdingAPI_Integrations_GenericModConfigMenu_IGenericModConfigMenuApi
  implements StardewModdingAPI.Integrations.GenericModConfigMenu.IGenericModConfigMenuApi (9 methods)
GeneratedBakedModCatalog.RegisterInterfaceProxies:
  newobj StardewMAPI.Nx.Baked.GeneratedApiProxyRegistry::.ctor()
  call   StardewMAPI.Nx.Baked.GeneratedApiProxyRegistry::RegisterInterfaceProxies()
GeneratedApiProxyRegistry.RegisterInterfaceProxies:
  3 × ldtoken <interface> + BakedApiProxyRegistry.Register(Type, Func<object,string,string,object>)
```

**Runtime probe** (net8.0 console referencing the compiled `BakedMods.dll` + real no-JIT `StardewModdingAPI.dll` + `SMAPI.Toolkit(.CoreInterfaces).dll` + `Newtonsoft.Json.dll` + `NPCMapLocations.dll` + game/MonoGame DLLs, all copied locally):

```text
Mods=1
Mod=Bouhm.NPCMapLocations Version=3.5.2 EntryDll=NPCMapLocations.dll Dir=sdmc:/switch/StardewMAPI-nx/Mods/NPCMapLocations ModType=NPCMapLocations.ModEntry ModTypeAssembly=NPCMapLocations
HarmonyPlanJson=[]
ProxyRegistryCount=3
TryCreateNPCMapGmcm=True ProxyType=StardewMAPI.Nx.Baked.GeneratedApiProxy_Bouhm_Shared_Integrations_GenericModConfigMenu_IGenericModConfigMenuApi
FakeRegisterCalls=1 LastMod=Bouhm.NPCMapLocations
TryCreateSmapiGmcm=True ProxyType=StardewMAPI.Nx.Baked.GeneratedApiProxy_StardewModdingAPI_Integrations_GenericModConfigMenu_IGenericModConfigMenuApi
FakeSmapiRegisterCalls=1
TryCreateBetterGameMenu=True ProxyType=StardewMAPI.Nx.Baked.GeneratedApiProxy_Bouhm_Shared_Integrations_BetterGameMenu_IBetterGameMenuApi
PROBE_EXIT=0
```

The probe constructs `GeneratedBakedModCatalog` from the compiled assembly, checks the single `BakedModEntry`, calls `RegisterInterfaceProxies()` without exception (3 registrations), and creates all three proxies through `BakedApiProxyRegistry.TryCreate<T>` with fake providers that only expose matching public methods; calling `Register` on the NPCMapLocations GMCM proxy and the SMAPI GMCM proxy forwards to those fake providers. This runs on the Windows .NET 8 runtime, not mono-nx/Switch and without booting the game.

### 7.6 Proxies keyword-namespace fix

Enabling the proxy step exposed that `StardewMAPI.Nx.Proxies`'s `CSharpTypeRenderer.RenderNamespace` rejected C# keyword segments (`Custom.event.Ns`) even though its contract says "with keyword escaping" (the escaping line was unreachable because `IsValidIdentifier` rejects keywords). That broke the existing `Generate_CustomNamespaceAndKeywordClass_EscapeIdentifiers` Baking test as soon as the scanner validated the namespace. Fixed in one line (accept `Keywords.Contains(segment)` and escape it with `@`) and covered by `Proxies.Tests.GeneratorTests.Generate_KeywordNamespaceSegments_AreEscaped`; `StardewMAPI.Nx.Proxies.Tests` → **53 passed / 0 failed**.

---

## 8. Verification evidence

### 8.1 Build

```powershell
dotnet build src\StardewMAPI.Nx.Baking\Cli\StardewMAPI.Nx.Baking.Cli.csproj -nologo -v:minimal
# StardewMAPI.Nx.Core -> ...\StardewMAPI.Nx.Core.dll
# StardewMAPI.Nx.Proxies -> ...\StardewMAPI.Nx.Proxies.dll
# StardewMAPI.Nx.Baking -> ...\StardewMAPI.Nx.Baking.dll
# StardewMAPI.Nx.Baking.Cli -> ...\stardewmapi-nx-baking.dll
# Предупреждений: 0
# Ошибок: 0
```

### 8.2 Tests (65 passed / 0 failed)

```powershell
dotnet test tests\StardewMAPI.Nx.Baking.Tests\StardewMAPI.Nx.Baking.Tests.csproj -nologo --logger "console;verbosity=minimal"
# Пройден! : не пройдено 0, пройдено 65, пропущено 0, всего 65, длительность 10 s. - StardewMAPI.Nx.Baking.Tests.dll (net11.0)
```

| Test class | Coverage |
|---|---|
| `GeneratorTests` (14) | root discovery + dependency order + content pack; explicit mods + explicit entry type; empty root warning/empty catalog; no mods; missing root; no-SMAPI warning + project reference omission; compile without SMAPI error; missing SMAPI DLL; invalid options; host directory collision; 4-part version warning; output required; render project failure guard; duplicate IDs. |
| `EntryTypeResolutionTests` (9) | no `Mod` subclass; two subclasses; private default ctor; explicit type missing; explicit type derived through an abstract intermediate base; corrupt DLL; manifest `EntryDll` missing; explicit spec missing file; entry DLL outside mod directory. |
| `HarmonyPlanTests` (9) | PascalCase array copy/normalize/embed; camelCase plan object with `dynamicCalls` extraction; numeric enum values; empty array; invalid kind (no files written); malformed JSON; object without `entries`; missing file; wrong field types (>=3 errors). |
| `ModelsAndJsonTests` (9) | manifest JSON round-trip stability; **manifest JSON with `apiProxies` summary round-trip**; source-generated result JSON with string severities; `FromLoadedMod` content pack/assembly mapping; `FromManifest` dependency flags/versions; content pack entry type ignored; proxy registrations emitted; invalid proxy registration; keyword namespace/class escaping. |
| `DeterminismTests` (3) | same inputs identical source + manifest; cloned mods root identical source independent of build path; repeated output writes byte-identical. |
| `CompileAndRunTests` (3) | **emitted project compiled with `dotnet build` against the stub contract (net8.0), loaded in-process, and the catalog instance inspected via `IBakedModCatalog`/`IBakedHarmonyPlanProvider`/`IBakedProxyProvider` (3 entries, entry types, dependency/min-version/required flags, content pack `ModType == null` and `ContentPackFor`, update keys, embedded plan JSON, proxy registration no-op)**; compile failure path (`net99.0` → `COMPILE_FAILED`, files still written); expected output path layout. |
| `CliTests` (6) | generate e2e summary + files + `--json` report; `--compile` e2e (exit 0, compiled assembly exists); missing root exit 1 + failure report; usage errors exit 2 / help exit 0; **`--no-api-proxies` skips proxy files; `--api-proxies --search-dir` writes proxy files + summary + csproj reference**. |
| `ApiProxyTests` (12) | proxy generation/disable/warnings/errors/shared-contract/game-reference/determinism/compiled-runtime/`NoJitInterfaceProxyFactory` — listed in §7.4. |

Fixtures (`tests/StardewMAPI.Nx.Baking.Tests/Fixtures/`): `StubSmapi` (assembly `StardewModdingAPI`, net8.0) mirrors the contract signatures copied from the fork (`IManifest`, `ISemanticVersion`, `SemanticVersion`, `Mod`/`IModHelper`/`IModRegistry.GetApi<T>`/`IMod`/`IModInfo`, `Manifest`/`ManifestDependency`/`ManifestContentPackFor`, `BakedModEntry`, `IBakedModCatalog`/`IBakedProxyProvider`/`IBakedHarmonyPlanProvider`, `BakedApiProxyRegistry`, `IMonitor`/`LogLevel`, `NoJitInterfaceProxyFactory`); `FixtureModAlpha`, `FixtureModZulu` (derives from `Mod` through an abstract intermediate base), `FixtureModNoEntry`, `FixtureModMulti`, `FixtureModPrivateCtor`, plus (proxies) `FixtureModConsumer`, `FixtureContracts` + `FixtureModSharedConsumer`, `FixtureModGameConsumer`. The fixture mods were compiled against the stub contract, not the real SMAPI DLL.

### 8.3 Real no-JIT `StardewModdingAPI.dll` build

```powershell
dotnet build external\Switch-Smapi\upstream\SMAPI\src\SMAPI\SMAPI.csproj -c Release `
  -p:GamePath="C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" `
  -p:CopyToGameFolder=false -p:SMAPI_NO_JIT=true -t:Rebuild -nologo -v:minimal
# SMAPI.Toolkit -> ...\SMAPI.Toolkit\bin\Release\net6.0\SMAPI.Toolkit.dll
# SMAPI -> ...\SMAPI\src\SMAPI\bin\Release\StardewModdingAPI.dll
# Предупреждений: 13
# Ошибок: 0
```

Matches `smapi-nojit-implementation.md` §4.1 (13 pre-existing warnings). No source files in the submodule changed (`git -C external/Switch-Smapi status --short` empty; `bin`/`obj` ignored).

### 8.4 Generated project compiled against the real no-JIT SMAPI DLL

```powershell
dotnet src\StardewMAPI.Nx.Baking\Cli\bin\Debug\net11.0\stardewmapi-nx-baking.dll generate `
  --mods C:\Users\DreadLord\AppData\Local\Temp\opencode\baking-verify\mods `
  --output C:\Users\DreadLord\AppData\Local\Temp\opencode\baking-verify\out-real `
  --smapi-dll C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\external\Switch-Smapi\upstream\SMAPI\src\SMAPI\bin\Release\StardewModdingAPI.dll `
  --patch-plan C:\Users\DreadLord\AppData\Local\Temp\opencode\baking-verify\patch-plan.json `
  --compile --project-name BakedModsRealSmapi
```

Result: exit `0`:

```
Baked catalog: succeeded
...
Compile: succeeded -> C:\Users\DreadLord\AppData\Local\Temp\opencode\baking-verify\out-real\bin\Release\net8.0\BakedModsRealSmapi.dll
Compile output:
  ...
  Сборка успешно завершена.
      Предупреждений: 0
      Ошибок: 0
```

The emitted `BakedModsRealSmapi.csproj` referenced `StardewModdingAPI.dll`, the auto-resolved sibling `SMAPI.Toolkit.dll`, `SMAPI.Toolkit.CoreInterfaces.dll` and `Newtonsoft.Json.dll` from the SMAPI `bin\Release` directory plus the two fixture mod DLLs (all `Private=false`). This proves the generated `BakedModCatalog.g.cs` compiles with `TreatWarningsAsErrors=true` against the **real** no-JIT 4.5.2.0 contract, not only the stub. Caveat: the fixture mod DLLs were compiled against the stub `StardewModdingAPI` (1.0.0.0); the .NET Core compiler unified the assembly by name, so real mods compiled against the true SMAPI DLL should be used in the actual pipeline. The real-mod catalog (NPCMapLocations) **was** loaded at runtime against the real no-JIT SMAPI DLL and game assemblies in the §7.5 probe; full game boot under mono-nx is still pending.

---

## 9. Limitations and next steps

1. **Host/NRO integration is not done here.** `EmbeddedEntry.Run(host, new GeneratedBakedModCatalog())` must still be called from the libnx launcher after Mono/game/SD initialization; the generated assembly, mod assemblies and their entry types must be linked/AOT-compiled (with `typeof(...)` roots and metadata preserved for `Activator.CreateInstance`, Json.NET and reflection helpers), and `smapi-internal/config.json`/`i18n/` shipped. The NRO/ILLink step is outside this project.
2. **Mod data files / SD layout.** `DirectoryPath` is a logical `sdmc:` host path; this tool does not copy mod non-DLL files (`manifest.json`, `i18n/`, content, config defaults) or the DLLs. A packaging step must map each mod's source `directory` to its `hostDirectory` from `baked-catalog.json` (and ship content-pack files at the same path). Host directories derive from source folder leaf names; colliding leaf names fall back to sanitized `UniqueID` with a warning.
3. **Content pack runtime.** Content packs are emitted as `BakedModEntry` with `ModType = null` and a `ContentPackFor` manifest; SMAPI's `ContentPack` construction from `DirectoryPath` and the pack's files on SD still need end-to-end verification under no-JIT (and Core's resolver requires the parent framework mod to be in the baked set).
4. **`GetApi<T>` proxies.** Integrated: call-site scan, Cecil proxy generation, `GeneratedApiProxies.g.cs`/`api-proxies.json` emission, csproj compile item + references, `GeneratedBakedModCatalog.RegisterInterfaceProxies()` delegation and `baked-catalog.json.apiProxies` summary (§7). Remaining limits: (a) the generated sink `GeneratedApiProxyDiagnostics.Sink` is not wired in Baking (the host bootstrap must set it to `PlatformHost.Current.LogSink` as described in `getapi-proxies.md` §8.4); (b) proxies were executed on the Windows .NET 8 runtime, not under mono-nx full-AOT (reflection `MethodInfo.Invoke`/`MakeGenericMethod` metadata preservation remains an AOT/packaging task); (c) a provider with an explicit interface implementation or consumer-local copies of non-BCL parameter types still relies on reflection member matching (`getapi-proxies.md` §9); (d) two consumers declaring the same interface full name in different assemblies fail with `API_PROXY_DUPLICATE_INTERFACE_NAME`; (e) scanning the SMAPI DLL also generates SMAPI's own GMCM proxy (3 interfaces for the single-mod NPCMapLocations bake).
5. **Harmony plan.** Validation, normalization, copy and embedding (`IBakedHarmonyPlanProvider.HarmonyPlanJson`) are implemented; offline IL application and the stub `0Harmony` facade (M3) are separate work. The Patcher project is not referenced, so the two sides share only the JSON contract (tests cover both Patcher v2 shapes: registry array and `{ entries, dynamicCalls }`).
6. **Target framework.** Default generated TFM is `net8.0` (available local ref pack; verified against the net6.0 SMAPI DLL). `--tfm net6.0` is supported but was not tested on this host because no net6.0 targeting pack is installed in `C:\Program Files\dotnet\packs`.
7. **Manifest fidelity.** `ExtraFields` from unknown `manifest.json` properties are not carried into the generated `Manifest` (the public constructor does not accept them). Dependent mods that read another mod's custom manifest fields via `IManifest.ExtraFields` would not see them; a future revision can populate the get-only `ExtraFields` dictionary after construction or emit an `IManifest` implementation.
8. **Non-standard 4-part versions.** `StardewModdingAPI.SemanticVersion(string)` throws for 4-part versions; the baker emits the numeric constructor and drops the 4th component with `MOD_NONSTANDARD_VERSION`. Standard 3-part versions are emitted verbatim (canonicalized).
9. **DLL identity/version checks.** The baker hashes entry DLLs for the manifest but does not verify strong names/versions or references between mods; duplicate mod assembly simple names are deduplicated in the emitted project by first occurrence (a duplicate-name mod would need renaming or merging). No signature/trust validation.
10. **Solution/CI wiring.** Per scope, `.sln`, READMEs and other projects were not modified; the new library/CLI/tests are built and tested directly and are not yet part of `StardewMAPI-nx.sln` or CI.
11. **Determinism caveat.** `BakedModCatalog.g.cs` and the csproj content (modulo absolute HintPaths) are deterministic; `baked-catalog.json` contains build-time `directory` paths and DLL hashes, so it changes with checkout location and any mod DLL rebuild. `BakedMods.csproj` contains absolute `HintPath`s by design (build-machine local), so it is not byte-stable across machines.
12. **Real-SMAPI runtime.** The NPCMapLocations catalog + proxies were loaded and exercised against the real no-JIT SMAPI DLL and game assemblies in a net8.0 process (§7.5), including `BakedApiProxyRegistry.TryCreate<T>` + forwarding with fake providers; a full SMAPI/game boot under mono-nx (generics, `Activator.CreateInstance` metadata, Json.NET G11 patch, real GMCM/BetterGameMenu providers) remains an M2/M5 runtime check.
13. **Proxy faithful-match limits.** The scanner resolves proxy interfaces and their base interfaces through its strict resolver (input dirs + `ProxySearchDirectories` + `GameDirectory`/MonoGame dir); a shared contract assembly that is neither next to a mod/SMAPI nor supplied with `--search-dir`/`--game-dir` fails with `API_PROXY_INTERFACE_NOT_RESOLVED` (error, no files), and a game-typed proxy without `--game-dir` warns and skips (or errors when `--compile`). Interface-declaring assemblies are looked up by file name first and by assembly-name metadata scan second; a renamed contract DLL far from the search dirs fails with `API_PROXY_REFERENCE_NOT_FOUND`.
14. **`api-proxies.json` path content.** Like `baked-catalog.json`, `api-proxies.json` records absolute input/output paths (`report.assemblies[].path`, `sourcePath`, `reportPath`, `filesWritten`), so it is not byte-stable across machines/output directories; `GeneratedApiProxies.g.cs`, the catalog source, the csproj and the manifest summary are deterministic for the same inputs.
15. **`MonoGameAssemblyPath` file name.** The emitted csproj derives the `Reference Include` from the override file name (`MonoGame.Framework` for `MonoGame.Framework.dll`); pointing it at a differently named file of a different assembly would need an `AdditionalReferences` entry.

---

## 10. Files added / changed

- `src/StardewMAPI.Nx.Baking/StardewMAPI.Nx.Baking.csproj` (added `StardewMAPI.Nx.Proxies` ProjectReference)
- `src/StardewMAPI.Nx.Baking/BakingOptions.cs`, `BakedModSpec.cs`, `BakedCatalogManifest.cs`, `BakedApiProxySummary.cs` (new), `BakingResult.cs`, `BakingDiagnostic.cs`, `BakingJson.cs`, `BakedCatalogSourceWriter.cs`, `BakedModCatalogGenerator.cs`, `BakedCatalogProjectBuilder.cs`, `BakedCatalogBuilder.cs`
- `src/StardewMAPI.Nx.Baking/Internal/CSharpText.cs`, `EntryTypeResolver.cs`, `BakedModSetResolver.cs`, `HarmonyPlanValidator.cs`, `ApiProxyIntegration.cs` (new)
- `src/StardewMAPI.Nx.Baking/Cli/StardewMAPI.Nx.Baking.Cli.csproj`, `Cli/Program.cs`
- `src/StardewMAPI.Nx.Proxies/Internal/CSharpTypeRenderer.cs` (keyword namespace segment fix)
- `tests/StardewMAPI.Nx.Baking.Tests/StardewMAPI.Nx.Baking.Tests.csproj`
- `tests/StardewMAPI.Nx.Baking.Tests/{GeneratorTests,EntryTypeResolutionTests,HarmonyPlanTests,ModelsAndJsonTests,DeterminismTests,CompileAndRunTests,CliTests,ApiProxyTests}.cs`
- `tests/StardewMAPI.Nx.Baking.Tests/TestHelpers/{TempDirectory,BakingTestData,BakedApiProxyRegistryCollection}.cs`
- `tests/StardewMAPI.Nx.Baking.Tests/Fixtures/StubSmapi/{StubSmapi.csproj,Contract.cs}`
- `tests/StardewMAPI.Nx.Baking.Tests/Fixtures/FixtureModAlpha/*`, `FixtureModZulu/*`, `FixtureModNoEntry/*`, `FixtureModMulti/*`, `FixtureModPrivateCtor/*`, `FixtureModConsumer/*`, `FixtureContracts/*`, `FixtureModSharedConsumer/*`, `FixtureModGameConsumer/*`
- `tests/StardewMAPI.Nx.Proxies.Tests/GeneratorTests.cs` (keyword namespace regression test)
- `docs/research/baked-mod-catalog.md` (this file), `docs/research/getapi-proxies.md`, `docs/research/real-mod-test-subject.md`
