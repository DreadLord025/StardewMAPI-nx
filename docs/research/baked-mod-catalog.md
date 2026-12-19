# Baked mod catalog generator (`StardewMAPI.Nx.Baking`)

Status: **Implemented and host-verified (50/50 xUnit tests, CLI end-to-end, generated catalog compiles with 0 warnings/0 errors against both the stub contract and the real no-JIT `StardewModdingAPI.dll` 4.5.2.0).** Not yet wired into the Switch launcher/NRO build or run under mono-nx/Switch hardware.

Date: 2026-12-20
Scope: host-side baker that turns a resolved mod set (Core discovery/dependency resolver or an explicit mod list) into the C# source + project + manifest consumed by the SMAPI 4.5.2 no-JIT hosting contract from [`smapi-nojit-implementation.md`](smapi-nojit-implementation.md) §3 (`external/Switch-Smapi` @ `076ffda`). Creates only `src/StardewMAPI.Nx.Baking/` (library + nested `Cli/`), `tests/StardewMAPI.Nx.Baking.Tests/` and this document; `.sln`/READMEs/other projects untouched.

---

## 0. TL;DR

- **Library** `src/StardewMAPI.Nx.Baking/StardewMAPI.Nx.Baking.csproj` (net11.0, Mono.Cecil 0.11.6, references `StardewMAPI.Nx.Core`; XML docs + `TreatWarningsAsErrors=true`, 0 warnings).
- **Generation** (`BakedModCatalogGenerator`): resolves specs from `BakingOptions.ModRoots` via Core `ModDiscovery` + `DependencyResolver` (or uses explicit `BakingOptions.Mods` in the given order), locates each assembly mod's `StardewModdingAPI.Mod` subclass with Cecil, hashes the entry DLL (`sha256`), validates/normalizes an optional `patch-plan.json`, and renders a deterministic `BakedModCatalog.g.cs` implementing `IBakedModCatalog` (+ optional `IBakedProxyProvider` / `IBakedHarmonyPlanProvider`) with direct `typeof(global::<EntryType>)` roots and manifest data as `StardewModdingAPI.Toolkit.Serialization.Models.Manifest` constructor arguments.
- **Project emission + compile** (`BakedCatalogProjectBuilder`): emits `BakedMods.csproj` (default TFM `net8.0`, `HintPath` references with `Private=false` for the no-JIT `StardewModdingAPI.dll`, auto-resolved sibling `SMAPI.Toolkit.dll` / `SMAPI.Toolkit.CoreInterfaces.dll` / `Newtonsoft.Json.dll`, each mod entry DLL and optional extra references) and can invoke `dotnet build` with output capture and cancellation.
- **Builder** (`BakedCatalogBuilder.Generate` / `BuildAsync` / `Build`): writes `BakedModCatalog.g.cs`, `<ProjectName>.csproj`, optional `patch-plan.json`, and `baked-catalog.json`; optional compile produces the catalog assembly path in `BakingResult.Compile.AssemblyPath`.
- **CLI** `src/StardewMAPI.Nx.Baking/Cli/StardewMAPI.Nx.Baking.Cli.csproj` (assembly `stardewmapi-nx-baking`): `generate --mods <dir> [...] --output <dir> [--smapi-dll <path>] [--patch-plan <json>] [--compile] [--json <out>]`, exit codes `0`/`1`/`2`.
- **Tests** `tests/StardewMAPI.Nx.Baking.Tests`: xUnit 2.9.3 / runner 3.1.5 / Test.Sdk 18.13.0, 50 tests; self-contained stub `StardewModdingAPI` contract assembly (net8.0) mirroring the fork signatures plus compiled fixture mod assemblies (normal, abstract-base chain, no entry, two entries, private ctor).
- **Verification**: `dotnet test` → **50 passed / 0 failed**; CLI run on fixture mods → exit 0, compile succeeded; generated project compiled against the **real no-JIT `StardewModdingAPI.dll`** built from `external/Switch-Smapi/upstream/SMAPI` with `-p:SMAPI_NO_JIT=true` → **0 warnings / 0 errors**.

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

`DirectoryPath` is a **host path** (`sdmc:/stardew/Mods/<folder>` by default, configurable via `HostModsPath` / per-mod `HostDirectory`). It is the data directory SMAPI resolves `helper.Data`/translations/content packs against; assembly DLLs are not expected there. `Directory` in `baked-catalog.json` records the build-time source path so a packaging step can copy mod data files to the matching host directory.

---

## 2. Library layout and API

| File | Public surface / role |
|---|---|
| `StardewMAPI.Nx.Baking.csproj` | net11.0 library, `Mono.Cecil` 0.11.6, `ProjectReference` Core, excludes `Cli/**`, `GenerateDocumentationFile=true`, `TreatWarningsAsErrors=true`. |
| `BakingOptions.cs` | `record BakingOptions`: `ModRoots`, `Mods`, `OutputDirectory`, `Namespace` (`StardewMAPI.Nx.Baked`), `CatalogClassName` (`GeneratedBakedModCatalog`), `ProjectName` (`BakedMods`), `TargetFramework` (`net8.0`), `SmapiAssemblyPath`, `AdditionalReferences`, `PatchPlanPath`, `EnableProxyProvider`, `EnableHarmonyPlanProvider`, `ProxyRegistrations`, `HostModsPath` (`sdmc:/stardew/Mods`), `Compile`, `Configuration` (`Release`). |
| `BakedModSpec.cs` | `record BakedModSpec` (UniqueID, Name, Author, Version, Description, Directory, ManifestPath, EntryDll, EntryDllPath, EntryType, MinimumApiVersion, MinimumGameVersion, ContentPackFor, ContentPackForMinimumVersion, Dependencies (`BakedModDependency`), UpdateKeys, HostDirectory; computed `IsContentPack`), `FromManifest`, `FromCandidate`, `FromLoadedMod`; `BakedModDependency`, `BakedProxyRegistration`. |
| `BakedCatalogManifest.cs` | `record BakedCatalogManifest` (`Schema = "stardewmapi-nx.baked-catalog/1"`, `Namespace`, `CatalogClass`, `Mods`, `PatchPlanPath`, `PatchPlanEntryCount`, `GeneratedFiles`) and `BakedCatalogModRecord` (`uniqueId`, `name`, `version`, `directory`, `hostDirectory`, `isContentPack`, `entryType`, `assemblyName`, `entryDll`, `hash`, `contentPackFor`). |
| `BakingResult.cs` | `BakedResolvedMod`, `BakedCatalogGenerationResult` (in-memory source/manifest/patch plan/diagnostics), `BakedCatalogCompileResult` (`Success`, `ExitCode`, `Output`, `AssemblyPath`), `BakingResult` (`Success`, `OutputDirectory`, `FilesWritten`, `Diagnostics`, `Manifest`, `CatalogSourcePath`, `ProjectPath`, `ManifestPath`, `PatchPlanPath`, `Compile`, `HasErrors`). |
| `BakingDiagnostic.cs` | `BakingDiagnostic` (Severity/Code/Message/ModId), `BakingSeverity { Info, Warning, Error }`. Stable codes include `NO_MODS`, `MOD_DISCOVERY`, `MOD_RESOLUTION`, `MOD_INVALID`, `MOD_INVALID_VERSION`, `MOD_NONSTANDARD_VERSION`, `DUPLICATE_MOD_ID`, `ENTRY_DLL_NOT_FOUND`, `ENTRY_DLL_INVALID`, `ENTRY_DLL_OUTSIDE_MOD`, `ENTRY_TYPE_NOT_FOUND`, `ENTRY_TYPE_AMBIGUOUS`, `ENTRY_TYPE_NOT_PUBLIC`, `ENTRY_TYPE_NO_DEFAULT_CTOR`, `HARMONY_PLAN_INVALID`, `HARMONY_PLAN_NOT_FOUND`, `SMAPI_ASSEMBLY_NOT_FOUND`, `SMAPI_ASSEMBLY_REQUIRED`, `SMAPI_REFERENCE_OMITTED`, `OUTPUT_REQUIRED`, `OUTPUT_WRITE_FAILED`, `COMPILE_FAILED`, `HOST_DIRECTORY_COLLISION`. |
| `BakingJson.cs` | Source-generated JSON (`BakingJsonContext` with `[JsonSerializable]` for `BakedCatalogManifest` and `BakingResult`; camelCase, indented, `WhenWritingNull`, `\n` line endings). `SerializeManifest`, `DeserializeManifest`, `SerializeResult`. No reflection serializer. |
| `Internal/CSharpText.cs` | Identifier/namespace/type rendering with keyword escaping (`@`), C# literal/verbatim literal quoting, XML escaping, host path normalization, file-component sanitization. |
| `Internal/EntryTypeResolver.cs` | Cecil scan: concrete `Mod` subclasses (walking base chains across same-assembly intermediate classes and the `StardewModdingAPI` assembly reference), explicit `EntryType` validation, public type + public parameterless ctor checks, ambiguity/missing diagnostics. |
| `Internal/BakedModSetResolver.cs` | Explicit mods win (with `MOD_ROOTS_IGNORED` warning if roots also given); otherwise `ModDiscovery.Discover` → `DependencyResolver.Resolve` and maps errors/warnings to diagnostics. Discovery/resolution errors fail the bake. |
| `Internal/HarmonyPlanValidator.cs` | Shape validation + normalization of patch-plan JSON (see §5). |
| `BakedCatalogSourceWriter.cs` | Deterministic `BakedModCatalog.g.cs` emitter (internal; `BakedCatalogFiles` name constants). |
| `BakedModCatalogGenerator.cs` | `static BakedCatalogGenerationResult Generate(BakingOptions, CancellationToken = default)` — in-memory pipeline (option validation → spec resolution → entry resolution/hash → host directories → patch plan → manifest + source). |
| `BakedCatalogProjectBuilder.cs` | `GetProjectFileName`, `RenderProject`, `GetExpectedAssemblyPath`, `CompileAsync` (`dotnet build`, captured stdout/stderr, kill on cancellation). |
| `BakedCatalogBuilder.cs` | `Generate` (write files only when generation has no errors), `BuildAsync` (generate + optional compile), `Build` (sync wrapper). |
| `Cli/Program.cs` + `Cli/StardewMAPI.Nx.Baking.Cli.csproj` | `stardewmapi-nx-baking generate ...`; `Program.RunAsync(args, output, error, ct)` is testable in-process. |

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
| `BakedModCatalog.g.cs` | `// <auto-generated/>` header, `#nullable enable`, file-scoped namespace, `[GeneratedCode("StardewMAPI.Nx.Baking", "0.1.0")] public sealed class <CatalogClassName> : IBakedModCatalog[, IBakedProxyProvider][, IBakedHarmonyPlanProvider]`, `Mods` array of `BakedModEntry`, `HarmonyPlanJson` verbatim literal, `RegisterInterfaceProxies()`. |
| `<ProjectName>.csproj` (default `BakedMods.csproj`) | `OutputType=Library`, `TargetFramework` (default `net8.0`), `LangVersion=latest`, `Nullable=enable`, `ImplicitUsings=disable`, `EnableDefaultCompileItems=false`, `GenerateAssemblyInfo=false`, `Deterministic=true`, `AssemblyName=<ProjectName>`, `RootNamespace=<Namespace>`, `TreatWarningsAsErrors=true`; `<Compile Include="BakedModCatalog.g.cs" />`; `Reference` items with `HintPath` + `Private=false` for `StardewModdingAPI`, sibling `SMAPI.Toolkit.dll` / `SMAPI.Toolkit.CoreInterfaces.dll` / `Newtonsoft.Json.dll` when present next to it, `AdditionalReferences`, and each mod entry DLL. |
| `patch-plan.json` | Present when `PatchPlanPath` is supplied; normalized registry-shaped JSON array (entries only, `\n` line endings, trailing newline). |
| `baked-catalog.json` | Source-generated JSON manifest (`schema`, `namespace`, `catalogClass`, `mods` with `uniqueId`/`name`/`version`/`directory`/`hostDirectory`/`isContentPack`/`entryType`/`assemblyName`/`entryDll`/`hash`/`contentPackFor`, `patchPlanPath`, `patchPlanEntryCount`, `generatedFiles`). |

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
```

Exit codes: `0` success (and compile success when `--compile`), `1` baking/compilation/IO error (including missing mod roots), `2` usage error. `--compile` without `--smapi-dll` fails with `SMAPI_ASSEMBLY_REQUIRED`. Human summary lists the status, output directory, mod count split (assembly mods vs content packs), each resolved entry type (or content-pack target), patch plan entry count, written files, compile result/output, and warnings/errors (warnings/errors go to stderr).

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
            DirectoryPath: "sdmc:/stardew/Mods/Zulu Core",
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
            DirectoryPath: "sdmc:/stardew/Mods/Alpha Mod",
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
            DirectoryPath: "sdmc:/stardew/Mods/Pack",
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
      "hostDirectory": "sdmc:/stardew/Mods/Zulu Core",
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
      "hostDirectory": "sdmc:/stardew/Mods/Pack",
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

## 7. Verification evidence

### 7.1 Build

```powershell
dotnet build src\StardewMAPI.Nx.Baking\Cli\StardewMAPI.Nx.Baking.Cli.csproj -nologo -v:minimal
# StardewMAPI.Nx.Core -> ...\StardewMAPI.Nx.Core.dll
# StardewMAPI.Nx.Baking -> ...\StardewMAPI.Nx.Baking.dll
# StardewMAPI.Nx.Baking.Cli -> ...\stardewmapi-nx-baking.dll
# Предупреждений: 0
# Ошибок: 0
```

### 7.2 Tests (50 passed / 0 failed)

```powershell
dotnet test tests\StardewMAPI.Nx.Baking.Tests\StardewMAPI.Nx.Baking.Tests.csproj -nologo --logger "console;verbosity=minimal"
# Пройден! : не пройдено 0, пройдено 50, пропущено 0, всего 50, длительность 3 s. - StardewMAPI.Nx.Baking.Tests.dll (net11.0)
```

| Test class | Coverage |
|---|---|
| `GeneratorTests` (14) | root discovery + dependency order + content pack; explicit mods + explicit entry type; empty root warning/empty catalog; no mods; missing root; no-SMAPI warning + project reference omission; compile without SMAPI error; missing SMAPI DLL; invalid options; host directory collision; 4-part version warning; output required; render project failure guard; duplicate IDs. |
| `EntryTypeResolutionTests` (9) | no `Mod` subclass; two subclasses; private default ctor; explicit type missing; explicit type derived through an abstract intermediate base; corrupt DLL; manifest `EntryDll` missing; explicit spec missing file; entry DLL outside mod directory. |
| `HarmonyPlanTests` (9) | PascalCase array copy/normalize/embed; camelCase plan object with `dynamicCalls` extraction; numeric enum values; empty array; invalid kind (no files written); malformed JSON; object without `entries`; missing file; wrong field types (>=3 errors). |
| `ModelsAndJsonTests` (8) | manifest JSON round-trip stability; source-generated result JSON with string severities; `FromLoadedMod` content pack/assembly mapping; `FromManifest` dependency flags/versions; content pack entry type ignored; proxy registrations emitted; invalid proxy registration; keyword namespace/class escaping. |
| `DeterminismTests` (3) | same inputs identical source + manifest; cloned mods root identical source independent of build path; repeated output writes byte-identical. |
| `CompileAndRunTests` (3) | **emitted project compiled with `dotnet build` against the stub contract (net8.0), loaded in-process, and the catalog instance inspected via `IBakedModCatalog`/`IBakedHarmonyPlanProvider`/`IBakedProxyProvider` (3 entries, entry types, dependency/min-version/required flags, content pack `ModType == null` and `ContentPackFor`, update keys, embedded plan JSON, proxy registration no-op)**; compile failure path (`net99.0` → `COMPILE_FAILED`, files still written); expected output path layout. |
| `CliTests` (4) | generate e2e summary + files + `--json` report; `--compile` e2e (exit 0, compiled assembly exists); missing root exit 1 + failure report; usage errors exit 2 / help exit 0. |

Fixtures (`tests/StardewMAPI.Nx.Baking.Tests/Fixtures/`): `StubSmapi` (assembly `StardewModdingAPI`, net8.0) mirrors the contract signatures copied from the fork (`IManifest`, `ISemanticVersion`, `SemanticVersion`, `Mod`/`IModHelper`, `Manifest`/`ManifestDependency`/`ManifestContentPackFor`, `BakedModEntry`, `IBakedModCatalog`/`IBakedProxyProvider`/`IBakedHarmonyPlanProvider`, `BakedApiProxyRegistry`); `FixtureModAlpha`, `FixtureModZulu` (derives from `Mod` through an abstract intermediate base), `FixtureModNoEntry`, `FixtureModMulti`, `FixtureModPrivateCtor`. The fixture mods were compiled against the stub contract, not the real SMAPI DLL.

### 7.3 Real no-JIT `StardewModdingAPI.dll` build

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

### 7.4 Generated project compiled against the real no-JIT SMAPI DLL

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

The emitted `BakedModsRealSmapi.csproj` referenced `StardewModdingAPI.dll`, the auto-resolved sibling `SMAPI.Toolkit.dll`, `SMAPI.Toolkit.CoreInterfaces.dll` and `Newtonsoft.Json.dll` from the SMAPI `bin\Release` directory plus the two fixture mod DLLs (all `Private=false`). This proves the generated `BakedModCatalog.g.cs` compiles with `TreatWarningsAsErrors=true` against the **real** no-JIT 4.5.2.0 contract, not only the stub. Caveat: the fixture mod DLLs were compiled against the stub `StardewModdingAPI` (1.0.0.0); the .NET Core compiler unified the assembly by name, so real mods compiled against the true SMAPI DLL should be used in the actual pipeline. The compiled real-SMAPI catalog was not executed (it would require the real SMAPI assembly graph and game references at runtime); runtime semantics were exercised with the stub contract in `CompileAndRunTests`.

---

## 8. Limitations and next steps

1. **Host/NRO integration is not done here.** `EmbeddedEntry.Run(host, new GeneratedBakedModCatalog())` must still be called from the libnx launcher after Mono/game/SD initialization; the generated assembly, mod assemblies and their entry types must be linked/AOT-compiled (with `typeof(...)` roots and metadata preserved for `Activator.CreateInstance`, Json.NET and reflection helpers), and `smapi-internal/config.json`/`i18n/` shipped. The NRO/ILLink step is outside this project.
2. **Mod data files / SD layout.** `DirectoryPath` is a logical `sdmc:` host path; this tool does not copy mod non-DLL files (`manifest.json`, `i18n/`, content, config defaults) or the DLLs. A packaging step must map each mod's source `directory` to its `hostDirectory` from `baked-catalog.json` (and ship content-pack files at the same path). Host directories derive from source folder leaf names; colliding leaf names fall back to sanitized `UniqueID` with a warning.
3. **Content pack runtime.** Content packs are emitted as `BakedModEntry` with `ModType = null` and a `ContentPackFor` manifest; SMAPI's `ContentPack` construction from `DirectoryPath` and the pack's files on SD still need end-to-end verification under no-JIT (and Core's resolver requires the parent framework mod to be in the baked set).
4. **`GetApi<T>` proxies (M4).** Only an optional `ProxyRegistrations` list is emitted into `RegisterInterfaceProxies()`; there is no call-site scan or Cecil proxy generation yet, and no compile test with real proxy types (assumed constructor `(object instance, string sourceModId, string targetModId)`). With no registrations, `NoJitInterfaceProxyFactory` returns `null` unless the API object directly implements `TInterface`.
5. **Harmony plan.** Validation, normalization, copy and embedding (`IBakedHarmonyPlanProvider.HarmonyPlanJson`) are implemented; offline IL application and the stub `0Harmony` facade (M3) are separate work. The Patcher project is not referenced, so the two sides share only the JSON contract (tests cover both Patcher v2 shapes: registry array and `{ entries, dynamicCalls }`).
6. **Target framework.** Default generated TFM is `net8.0` (available local ref pack; verified against the net6.0 SMAPI DLL). `--tfm net6.0` is supported but was not tested on this host because no net6.0 targeting pack is installed in `C:\Program Files\dotnet\packs`.
7. **Manifest fidelity.** `ExtraFields` from unknown `manifest.json` properties are not carried into the generated `Manifest` (the public constructor does not accept them). Dependent mods that read another mod's custom manifest fields via `IManifest.ExtraFields` would not see them; a future revision can populate the get-only `ExtraFields` dictionary after construction or emit an `IManifest` implementation.
8. **Non-standard 4-part versions.** `StardewModdingAPI.SemanticVersion(string)` throws for 4-part versions; the baker emits the numeric constructor and drops the 4th component with `MOD_NONSTANDARD_VERSION`. Standard 3-part versions are emitted verbatim (canonicalized).
9. **DLL identity/version checks.** The baker hashes entry DLLs for the manifest but does not verify strong names/versions or references between mods; duplicate mod assembly simple names are deduplicated in the emitted project by first occurrence (a duplicate-name mod would need renaming or merging). No signature/trust validation.
10. **Solution/CI wiring.** Per scope, `.sln`, READMEs and other projects were not modified; the new library/CLI/tests are built and tested directly and are not yet part of `StardewMAPI-nx.sln` or CI.
11. **Determinism caveat.** `BakedModCatalog.g.cs` and the csproj content (modulo absolute HintPaths) are deterministic; `baked-catalog.json` contains build-time `directory` paths and DLL hashes, so it changes with checkout location and any mod DLL rebuild. `BakedMods.csproj` contains absolute `HintPath`s by design (build-machine local), so it is not byte-stable across machines.
12. **Real-SMAPI runtime.** The generated catalog compiled against the real no-JIT SMAPI DLL but was not loaded against it; that plus mono-nx AOT behavior (generics, `Activator.CreateInstance` metadata, Json.NET G11 patch) remain M2/M5 runtime checks.

---

## 9. Files added

- `src/StardewMAPI.Nx.Baking/StardewMAPI.Nx.Baking.csproj`
- `src/StardewMAPI.Nx.Baking/BakingOptions.cs`, `BakedModSpec.cs`, `BakedCatalogManifest.cs`, `BakingResult.cs`, `BakingDiagnostic.cs`, `BakingJson.cs`, `BakedCatalogSourceWriter.cs`, `BakedModCatalogGenerator.cs`, `BakedCatalogProjectBuilder.cs`, `BakedCatalogBuilder.cs`
- `src/StardewMAPI.Nx.Baking/Internal/CSharpText.cs`, `EntryTypeResolver.cs`, `BakedModSetResolver.cs`, `HarmonyPlanValidator.cs`
- `src/StardewMAPI.Nx.Baking/Cli/StardewMAPI.Nx.Baking.Cli.csproj`, `Cli/Program.cs`
- `tests/StardewMAPI.Nx.Baking.Tests/StardewMAPI.Nx.Baking.Tests.csproj`
- `tests/StardewMAPI.Nx.Baking.Tests/{GeneratorTests,EntryTypeResolutionTests,HarmonyPlanTests,ModelsAndJsonTests,DeterminismTests,CompileAndRunTests,CliTests}.cs`
- `tests/StardewMAPI.Nx.Baking.Tests/TestHelpers/{TempDirectory,BakingTestData}.cs`
- `tests/StardewMAPI.Nx.Baking.Tests/Fixtures/StubSmapi/{StubSmapi.csproj,Contract.cs}`
- `tests/StardewMAPI.Nx.Baking.Tests/Fixtures/FixtureModAlpha/*`, `FixtureModZulu/*`, `FixtureModNoEntry/*`, `FixtureModMulti/*`, `FixtureModPrivateCtor/*`
- `docs/research/baked-mod-catalog.md` (this file)
