# SMAPI 4.5.2 no-JIT / Switch AOT engine adaptation (M1–M2 slice)

Status: **Implemented and host-verified (compile + IL scan + 70-check contract probe); not yet run under mono-nx/Switch hardware.** Branch `nojit/switch-aot`, commit `076ffda42c79f4c0575ee2d65f11f87eeb59cc7c`, pushed to `https://github.com/DreadLord025/Switch-Smapi.git` (verified with `git ls-remote`); the only main-repo change is this file.

Date: 2026-12-19
Scope: bounded M1–M2 engine-side slice of `docs/research/smapi-aot.md` §5 (host abstraction, no-JIT guards, baked mod catalog contract, offline Harmony plan registry, AOT-safe `RawLoad`/`ApplyEditors`/`ReflectedProperty` fixes). Build/test performed on Windows; no Switch/mono-nx runtime execution was possible in this environment.

---

## 0. TL;DR

- The vendored **SMAPI 4.5.2 engine** (`Switch-Smapi-Fork/upstream/SMAPI/src/SMAPI`, net6.0) now builds in two modes with one MSBuild property:
  - desktop (default): `dotnet build ...` — unchanged, **17 warnings / 0 errors** (same as pre-change baseline);
  - no-JIT/Switch AOT: `dotnet build ... -p:SMAPI_NO_JIT=true` — **13 warnings / 0 errors**, `OutputType` becomes `Library`, and `0Harmony`, `Pintail`, `MonoMod.Common`, `System.Reflection.Emit` and `ColorfulConsoleWriter` are dropped from compilation.
- The no-JIT `StardewModdingAPI.dll` (assembly `StardewModdingAPI`, version `4.5.2.0`) IL scan shows **0 occurrences** of `DefineDynamicAssembly`, `Assembly.Load`, `Assembly.LoadFrom`, `UnsafeLoadFrom`, `GetFunctionPointer`, `MakeGenericMethod`, `Reflection.Emit`, `GetDelegateForFunctionPointer`, `GetFunctionPointerForDelegate`, `HarmonyLib`, `MonoMod`, `Pintail`, `Console::*`, `Environment.Exit`, `Microsoft.Win32`, `Process.Start`, `GetCurrentProcess`, `System.Linq.Expressions` or `DynamicMethod`. The single remaining `MakeGenericType` call is dead offline-rewriter code (`ReplaceReferencesRewriter.cs:359`, never reached at runtime).
- New public hosting contracts live in `StardewModdingAPI.Hosting`: `IPlatformHost`/`PlatformHostSettings`/`PlatformHost`, `IBakedModCatalog`/`BakedModEntry` + optional `IBakedProxyProvider`/`IBakedHarmonyPlanProvider`, `BakedApiProxyRegistry`, `HarmonyPlanRegistry`/`HarmonyPatchPlanEntry`, and the `EmbeddedEntry.Run(host, catalog)` entry point.
- A host-side contract probe (outside the repo, `net8.0` referencing the built no-JIT DLL) passes **70/70 checks** (assembly identity/references, host defaults & hooks, catalog lookup, proxy registry, Harmony plan parsing for PascalCase and camelCase `patch-plan.json` JSON with string enums, `CheckRuntimePatch` outcomes, diagnostics, build-shape checks).
- Existing fork solution (`SwitchSMAPI.sln`) still builds: **403 warnings / 0 errors**, identical to baseline.

---

## 1. Build switch

| Property / symbol | Effect |
|---|---|
| `-p:SMAPI_NO_JIT=true` (MSBuild property) | Adds `SMAPI_NO_JIT;SMAPI_FOR_SWITCH` to `DefineConstants` (`upstream/SMAPI/build/common.targets`). Suppresses `SMAPI_FOR_WINDOWS` on Windows so registry/Win32 code isn't compiled into the Switch image. |
| `upstream/SMAPI/src/SMAPI/SMAPI.csproj` | Under `SMAPI_NO_JIT=true`: `OutputType=Library` (no desktop `Main`), removes `PackageReference`s `MonoMod.Common`, `Pintail`, `System.Reflection.Emit`; removes the `0Harmony.dll` `Reference`; removes `Compile` of `SMAPI.Internal\ConsoleWriting\ColorfulConsoleWriter.cs`. Any leftover use of those APIs therefore fails at compile time. |
| Build command | `dotnet build upstream/SMAPI/src/SMAPI/SMAPI.csproj -c Release -p:GamePath="<Stardew Valley dir>" -p:CopyToGameFolder=false -p:SMAPI_NO_JIT=true -t:Rebuild` |
| Output | `upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll` (assembly `StardewModdingAPI`, version `4.5.2.0`, library; `Program` type absent) |

Desktop builds without the property take the original code paths and dependency set (`0Harmony`, Pintail, MonoMod, `System.Reflection.Emit`, `ColorfulConsoleWriter`, `Program.Main`).

---

## 2. What was implemented

### 2.1 Host abstraction and no-JIT entry point (`StardewModdingAPI.Hosting`)

New files under `upstream/SMAPI/src/SMAPI/Hosting/`:

| File | Symbols / behaviour |
|---|---|
| `IPlatformHost.cs` | `IPlatformHost`: `GamePath`, `ContentPath`, `InternalFilesPath`, `DataPath`, `LogDir`, `ModsPath`, `SavesPath`; `WriteToConsole` (default `false`), `ListenForConsoleInput` (default `false`), `LogSink` (default `null`), `Exit(int exitCode)` (default no-op returning control to the launcher), optional `GamePadStateProvider` (`Func<int, GamePadState?>?`) and `Rumble` (`Action<int, float, float>?`). |
| `PlatformHostSettings.cs` | Immutable `record` implementing `IPlatformHost` with the documented Switch SD layout defaults: `GamePath = "sdmc:/stardew"`, derived `ContentPath = "<GamePath>/Content"` and `InternalFilesPath = "<GamePath>/smapi-internal"` (joined with `/`, not `Path.Combine`, so the result is identical on Windows/POSIX), `DataPath = "sdmc:/stardew/data"`, `LogDir = "sdmc:/stardew/logs"`, `ModsPath = "sdmc:/stardew/Mods"`, `SavesPath = "sdmc:/stardew/Saves"`, `LogSink`, `ExitCallback`, `GamePadStateProvider`, `Rumble`. |
| `PlatformHost.cs` | Ambient accessor: `Current`, `Apply(IPlatformHost)`, `Reset()`, `GetGamePadState(int playerIndex = 0)`, `Rumble(int playerIndex, float leftMotor, float rightMotor)`. |
| `EmbeddedEntry.cs` (`#if SMAPI_NO_JIT`) | Public entry point `EmbeddedEntry.Run(IPlatformHost host, IBakedModCatalog catalog)`: applies the host, wires the Harmony diagnostic sink to `host.LogSink`, calls `IBakedProxyProvider.RegisterInterfaceProxies()` and `HarmonyPlanRegistry.LoadFromJson(IBakedHarmonyPlanProvider.HarmonyPlanJson)` when the catalog implements them, then calls `SCore.RunEmbedded(host, catalog)`. |

Path/host wiring in existing engine files (all guarded by `#if SMAPI_NO_JIT` so desktop is unchanged):

| File | Change |
|---|---|
| `Constants.cs` | `EarlyConstants.GamePath`/`InternalFilesPath`, `Constants.GamePath`/`ContentPath`/`DataPath`/`LogDir`/`SavesPath`/`InternalFilesPath`/`DefaultModsPath` become getters over `PlatformHost.Current` in no-JIT builds instead of `Assembly.Location`/`Environment.GetFolderPath`/static initializers. |
| `GamePlatform.cs`, `SMAPI.Toolkit/Utilities/Platform.cs` | Appended `Switch = 4` (`GamePlatform.Switch = Platform.Switch`) without changing existing numeric values; the fork's compat shim already used `4`. |
| `SMAPI.Toolkit/Framework/LowLevelEnvironmentUtility.cs` | No-JIT `DetectPlatform()` returns `"Switch"`; friendly name `"Nintendo Switch (AOT, no-JIT)"`. Under `SMAPI_NO_JIT`, the `[DllImport("libc")] uname` extern, `Process`-based Android probe and `IsRunningMac()` are compiled out. |
| `Framework/SCore.cs` | Optional `IBakedModCatalog? modCatalog = null` constructor parameter (stored in `ModCatalog`); `public static SCore.RunEmbedded(IPlatformHost, IBakedModCatalog)` under no-JIT; `Dispose(bool)` calls `PlatformHost.Current.Exit(exitCode)` instead of `Environment.Exit`; `VerifyPath` writes errors to `host.LogSink`; `UpdateWindowTitles` skips `Game.Window.Title`; console input thread and `Harmony.DEBUG` block are compiled out; `CheckForUpdatesAsync`, `LogContentIntegrityIssues` task and `AppDomain.AssemblyResolve` subscription are not invoked; `ReloadSettings` falls back to `SConfig.CreateNoJitDefaults()` if `config.json` is absent and forces `FixHarmony`, `CheckForUpdates`, `CheckForBlacklistUpdates`, `CheckContentIntegrity`, `ListenForConsoleInput`, `EnableConfigMenu`, `RewriteMods`, `ParanoidWarnings` to `false`. |
| `Framework/Logging/LogManager.cs`, `Framework/Logging/NullConsoleWriter.cs` | No-JIT uses `NullConsoleWriter` instead of `ColorfulConsoleWriter` (which is excluded from compilation); no `Console.Title`, no colour setup, `RunConsoleInputLoop` returns immediately, `PressAnyKeyToExit` calls `PlatformHost.Current.Exit(0)` without `Console.ReadKey`/`Thread.Sleep`/`Environment.Exit`; marker-file prompts skip `Console.ReadKey`. File logging is unchanged (`LogFileManager` → `sdmc:/stardew/logs/SMAPI-latest.txt`). |
| `Framework/Monitor.cs` | No-JIT `Newline()` skips `Console.WriteLine`; every formatted log line is mirrored to `PlatformHost.Current.LogSink` after being written to the log file. |
| `Framework/Models/SConfig.cs` | `SConfig.CreateNoJitDefaults()` under `SMAPI_NO_JIT` (all desktop-only features disabled; `ConsoleColorScheme = None`). |
| `Framework/Input/SInputState.cs` | No-JIT `TrueUpdate()` reads `PlatformHost.GetGamePadState(0) ?? base.GetGamePadState()`; `PlatformHost.Rumble(...)` is the public rumble hook. |
| `Framework/ModHelpers/ReflectionHelper.cs` | `typeof(Program).Namespace` → `typeof(Mod).Namespace` (same `"StardewModdingAPI"` value; `Program` no longer exists in no-JIT builds). |

### 2.2 Runtime dynamic code disabled / replaced

| Area | Desktop behaviour (symbol off) | No-JIT behaviour (`SMAPI_NO_JIT`) |
|---|---|---|
| `Framework/Reflection/InterfaceProxyFactory.cs` | Unchanged (Pintail `ProxyManager` + `AssemblyBuilder.DefineDynamicAssembly`). | Whole file compiled out. `Framework/Reflection/NoJitInterfaceProxyFactory.cs` is used instead: direct cast `instance is TInterface`, then `BakedApiProxyRegistry.TryCreate<TInterface>(...)`, else logs a clear warning (`no baked proxy was generated ... runtime proxy generation is disabled in this no-JIT build`) and returns `null` to `ModRegistryHelper.GetApi<T>`. |
| `SCore.RunInteractively` Harmony hotfix (`SCore.cs:287-288`) | `MiniMonoModHotfix.Apply()` when `Settings.FixHarmony`. | `MiniMonoModHotfix.cs` compiled out (`#if !SMAPI_NO_JIT`); call site compiled out; `FixHarmony` forced `false`. |
| `MiniMonoModHotfix.cs` | Unchanged. | Whole file compiled out. |
| `Program.cs` | Desktop `Main` / `AssemblyResolve` / `Assembly.LoadFrom` / `Console` / `Environment.Exit`. | Whole file compiled out; no entry point; replaced by `EmbeddedEntry.Run`. |
| `Framework/ModLoading/AssemblyLoader.cs` | Unchanged (Cecil rewrite + `Assembly.Load(bytes)` / `Assembly.UnsafeLoadFrom`). | `Load(...)` throws `NotSupportedException` with a diagnostic naming the mod/assembly and pointing to `IBakedModCatalog`; the `Assembly.Load`/`UnsafeLoadFrom` statements are not compiled. The loader is never constructed by `SCore.LoadMods` in no-JIT builds. |
| `SCore.LoadMods` / `TryLoadMod` / `TryLoadModEntry` | Filesystem scan → `ReadManifests` → `AssemblyLoader.Load` → `DefinedTypes` scan → `Assembly.CreateInstance`. | `InitializeBeforeFirstAssetLoaded` skips blacklist/loose-file scans and `ReadManifests`; builds `IModMetadata` from `ModCatalog.Mods` (`ReadBakedModManifests`), runs `ModResolver.ValidateManifests(..., validateFilesExist: false)` and the normal dependency ordering; `TryLoadMod` resolves the `BakedModEntry` by manifest `UniqueID`, uses `entry.ModType.Assembly` for `ModRegistry.TrackAssemblies`, and `TryLoadModEntry` instantiates via `Activator.CreateInstance(entry.ModType)` after checking it is a concrete `Mod` subclass (no `Assembly.Load`, no `DefinedTypes` scan). Missing catalog entries fail the mod with a clear reason. Metadata database (`metadata.json`) is optional; an empty `ModDatabase` is used if absent. `HarmonyPlanRegistry.GetSummary()` is logged at startup. |
| `Framework/Commands/HarmonySummaryCommand.cs` | Live `Harmony.GetAllPatchedMethods()` / `GetPatchInfo`. | `using HarmonyLib` and live Harmony code compiled out; `GetAllPatches()` groups `HarmonyPlanRegistry.Entries` with `Status == Applied` by target/owner/kind and prints them as pre-applied offline patches. |
| `Framework/ContentManagers/BaseContentManager.cs` `RawLoad<T>` | `MakeGenericMethod(ContentManager.Load)` + `MethodHandle.GetFunctionPointer()` + `Activator.CreateInstance(typeof(Func<string,T>), this, pointer)` proxy cache. | Mirrors `ContentManager.Load<T>` directly: `LoadedAssets` lookup with key `assetName.Name.Replace('\\','/')`, then protected `ReadAsset<T>(assetName.Name, recordDisposableObject: null)`, then stores in `LoadedAssets`; uncached path keeps `ReadAsset<T>` with disposable tracking. `BaseLoadProxyCache` field is compiled out. |
| `Framework/ContentManagers/GameContentManager.cs` `ApplyEditors<T>` | Special actual-type case uses `GetMethod(nameof(ApplyEditors)).MakeGenericMethod(actualType).Invoke(...)`. | Shared non-generic `ApplyEditorsCore(info, asset, ops, expectedType)`; `ApplyEditors<T>` delegates with `typeof(T)`; special actual-type case recurses with `actualType` under no-JIT; type validation uses `expectedType.IsInstanceOfType(asset.Data)` instead of `is not T` (desktop path preserved via `#if`). |
| `Framework/Reflection/ReflectedProperty.cs` | `Delegate.CreateDelegate` for getter/setter, now wrapped in `try/catch (ArgumentException or NotSupportedException)` falling back to `PropertyInfo.GetValue/SetValue`. | Delegate creation compiled out; `GetValue`/`SetValue` always call `PropertyInfo.GetValue/SetValue` on the stored target (static-aware). |
| `GenericModConfigMenuIntegration.cs` | `new InterfaceProxyFactory()`. | `new NoJitInterfaceProxyFactory(monitor)` (and `EnableConfigMenu` is forced `false`). |

`ModContentManager.LoadRawImageData` (SkiaSharp PNG decode, `libSkiaSharp` P/Invoke) was **not** changed in this slice — it is a native-P/Invoke blocker, not a dynamic-code one; see §5.

### 2.3 Baked API proxy registry

`Hosting/BakedApiProxyRegistry.cs`:

```csharp
BakedApiProxyRegistry.Register(Type interfaceType, Func<object, string, string, object?> factory);
bool BakedApiProxyRegistry.TryCreate<TInterface>(object instance, string sourceModId, string targetModId, out TInterface? proxy) where TInterface : class;
int  BakedApiProxyRegistry.Count;
void BakedApiProxyRegistry.Clear();
```

The generated catalog (or its `RegisterInterfaceProxies()` method) registers one factory per interface `T` found at `GetApi<T>` call sites. No runtime type generation is involved; `TryCreate` only invokes the registered delegate and casts.

### 2.4 Offline Harmony facade plan

`Hosting/HarmonyPlanRegistry.cs` defines the AOT-safe contract consumed by the future stub `0Harmony` facade and diagnostics:

- Enums: `HarmonyPatchKind { Prefix, Postfix, Transpiler, Finalizer }`, `HarmonyPatchStatus { Applied, Skipped, Unsupported }`, `HarmonyRuntimePatchResult { AlreadyApplied, Skipped, Unsupported, NotPlanned }`.
- `HarmonyPatchPlanEntry` record: `ModId`, `Owner`, `Target`, `TargetAssembly`, `Kind`, `PatchMethod`, `Priority` (default 400), `Before`, `After`, `Category`, `Discovery`, `Status` (default `Applied`), `Reason`; `EffectiveOwner` falls back from `Owner` to `ModId`. It mirrors the `patch-plan.json` entry shape in `smapi-aot.md` §4.4; Json.NET binds both PascalCase and the report's camelCase keys and parses string enum names (`"prefix"`, `"applied"`, etc.) via `StringEnumConverter`.
- Static `HarmonyPlanRegistry`:
  - `Entries`, `CountApplied`, `CountUnsupported`, `CountSkipped`;
  - `Load(IEnumerable<HarmonyPatchPlanEntry>)`, `LoadFromJson(string? json)`, `Reset()`, `SetDiagnosticSink(Action<string>?)`;
  - `TryGetEntry(owner, target, kind, out entry, patchMethod = null)` (case-sensitive target; empty owner matches any owner; exact patch-method match preferred);
  - `CheckRuntimePatch(owner, target, kind, patchMethod = null)` → `AlreadyApplied` / `Skipped` / `Unsupported` / `NotPlanned`;
  - `GetSummary()` → e.g. `"Pre-applied 17 Harmony patches from 4 mods; 1 unsupported."` or `"No Harmony patches are pre-applied in this no-JIT build."`.
- Malformed plan JSON is reported to the diagnostic sink (`<harmony-plan> Failed to parse the baked Harmony patch plan...`) and results in an empty plan instead of crashing startup.
- How the baker feeds it: the generated catalog implements `IBakedHarmonyPlanProvider.HarmonyPlanJson` (the `patch-plan.json` JSON array embedded in the generated source or payload); `EmbeddedEntry.Run` calls `HarmonyPlanRegistry.LoadFromJson(...)`. The runtime facade is expected to call `CheckRuntimePatch(...)` from `Harmony.Patch`/`PatchAll` stubs (or rewritten call sites): `AlreadyApplied` → no-op + debug log; `Skipped`/`Unsupported`/`NotPlanned` → warning with the mod/owner/target and `entry.Reason`. `SCore` logs `GetSummary()` at startup; `HarmonySummaryCommand` reads `Entries`.
- The full IL applier and the `0Harmony` stub facade are M3 work (not in this branch).

---

## 3. Baked-mod catalog contract expected from `StardewMAPI-nx`

The host/baker should generate a C# class (for example `BakedModCatalog.g.cs` compiled into the host/launcher assembly) referencing the **no-JIT** `StardewModdingAPI.dll` (4.5.2.0), `SMAPI.Toolkit.dll` and `SMAPI.Toolkit.CoreInterfaces.dll`. Direct `typeof(...)` references to every mod entry class are the AOT roots; runtime uses `Activator.CreateInstance(Type)`, never `Assembly.Load`.

```csharp
public sealed class GeneratedBakedModCatalog : IBakedModCatalog, IBakedProxyProvider, IBakedHarmonyPlanProvider
{
    public IReadOnlyList<BakedModEntry> Mods { get; } = new BakedModEntry[]
    {
        // assembly mod: ModType is the concrete public Mod subclass (public parameterless ctor)
        new BakedModEntry(
            Manifest: new Manifest(
                uniqueId: "Author.Mod",
                name: "Mod",
                author: "Author",
                description: "...",
                version: new SemanticVersion("1.0.0"),
                minimumApiVersion: null,
                minimumGameVersion: null,
                entryDll: "Mod.dll",
                contentPackFor: null,
                dependencies: new IManifestDependency[] { new ManifestDependency("Author.Other", "1.0.0", required: true) },
                updateKeys: new[] { "Nexus:1234" }
            ),
            DirectoryPath: "sdmc:/stardew/Mods/Mod",   // writable copy of manifest.json/i18n/content/etc. (no DLL needed)
            ModType: typeof(Author.Mod.ModEntry)
        ),
        // content pack: ModType is null; content files live under DirectoryPath
        new BakedModEntry(
            Manifest: new Manifest(
                uniqueId: "Author.Pack", name: "Pack", author: "Author", description: "..." ,
                version: new SemanticVersion("1.0.0"),
                minimumApiVersion: null, minimumGameVersion: null, entryDll: null,
                contentPackFor: new ManifestContentPackFor("Author.Mod", null),
                dependencies: null, updateKeys: null
            ),
            DirectoryPath: "sdmc:/stardew/Mods/Pack",
            ModType: null
        ),
    };

    public string HarmonyPlanJson => /* the patch-plan JSON array, see HarmonyPatchPlanEntry */ "[]";

    public void RegisterInterfaceProxies()
    {
        BakedApiProxyRegistry.Register(
            typeof(IGenericModConfigMenuApi),
            (instance, sourceModId, targetModId) => new GeneratedProxy_IGenericModConfigMenuApi(instance)
        );
        // ... one registration per GetApi<T> interface discovered by the baker
    }
}
```

Contract notes:

- `BakedModEntry(IManifest Manifest, string DirectoryPath, Type? ModType)` (positional record): `UniqueId` = `Manifest.UniqueID`, `IsContentPack` = `ModType is null`.
- `IBakedModCatalog` has only `IReadOnlyList<BakedModEntry> Mods { get; }` (bake-time load order). `BakedModCatalogExtensions.GetEntry(catalog, uniqueId)` does case-insensitive, whitespace-trimmed lookup by manifest `UniqueID`; `BakedModCatalog(IReadOnlyList<BakedModEntry>)` is a ready-made simple implementation.
- `IBakedProxyProvider.RegisterInterfaceProxies()` and `IBakedHarmonyPlanProvider.HarmonyPlanJson` are optional interfaces implemented by the generated catalog; `EmbeddedEntry.Run` invokes them before starting `SCore`.
- `Manifest` public constructor used above is `[JsonConstructor]` in `SMAPI.Toolkit.Serialization.Models.Manifest`:
  `Manifest(string uniqueId, string name, string author, string description, ISemanticVersion version, ISemanticVersion? minimumApiVersion, ISemanticVersion? minimumGameVersion, string? entryDll, IManifestContentPackFor? contentPackFor, IManifestDependency[]? dependencies, string[]? updateKeys)`.
  (`ManifestContentPackFor(string uniqueId, ISemanticVersion? minimumVersion)`, `ManifestDependency(string uniqueId, ISemanticVersion? minimumVersion, bool required = true)`.)
  Alternatively the baker can generate `IManifest` implementations or deserialize manifests with `JsonHelper` if it prefers; only `IBakedModCatalog.Mods`/`BakedModEntry` is fixed here.
- `DirectoryPath` must be the **host path** of the mod's data directory on SD (manifest, `i18n/`, config/data, content pack files), not the source path. `helper.Data`, translations and `ModContentHelper` resolve relative to it; assembly DLLs do not need to exist there. SMAPI still calls `ModResolver.ValidateManifests(..., validateFilesExist: false)` and `ProcessDependencies`/load-order overrides at runtime, so the catalog should contain validated manifests in dependency-sorted bake order.
- `HarmonyPlanJson` may be camelCase or PascalCase; enum fields accept `"prefix"|"postfix"|"transpiler"|"finalizer"` and `"applied"|"skipped"|"unsupported"` (or numbers). Unknown fields are ignored; missing fields use defaults (`Priority = 400`, `Status = Applied`).
- Host startup:
  ```csharp
  var host = new PlatformHostSettings
  {
      // defaults: sdmc:/stardew, sdmc:/stardew/{Content,data,logs,Mods,Saves,smapi-internal}
      LogSink = line => /* debug output / in-game console */,
      ExitCallback = code => /* return to libnx launcher */,
      GamePadStateProvider = idx => /* optional */ null,
      Rumble = (idx, left, right) => /* optional */ { }
  };
  StardewModdingAPI.Hosting.EmbeddedEntry.Run(host, new GeneratedBakedModCatalog());
  ```
  `InternalFilesPath` should contain SMAPI's `config.json` and `i18n/` (and optionally `metadata.json`/`blacklist.json`); if `config.json` is missing, `SConfig.CreateNoJitDefaults()` is used. `EmbeddedEntry.Run` must be called on the Mono-attached main thread after the runtime, game assembly, content path and `sdmc:` are available.
- The no-JIT `StardewModdingAPI.dll` must be the one built with `-p:SMAPI_NO_JIT=true`; it exposes `StardewModdingAPI.Hosting.*` and not `Program`/`InterfaceProxyFactory`.

---

## 4. Build and verification evidence

Host: Windows, .NET SDK 11.0.101 (also 8/10 installed), game references from the desktop install `C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley` (compile-time only; `CopyToGameFolder=false` was always passed so the game folder was not modified).

### 4.1 No-JIT build

```powershell
dotnet build upstream/SMAPI/src/SMAPI/SMAPI.csproj -c Release `
  -p:GamePath="C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" `
  -p:CopyToGameFolder=false -p:SMAPI_NO_JIT=true -t:Rebuild
```

Result (exit 0):

```
SMAPI.Toolkit.CoreInterfaces -> ...\upstream\SMAPI\src\SMAPI.Toolkit.CoreInterfaces\bin\Release\net6.0\SMAPI.Toolkit.CoreInterfaces.dll
SMAPI.Toolkit -> ...\upstream\SMAPI\src\SMAPI.Toolkit\bin\Release\net6.0\SMAPI.Toolkit.dll
SMAPI -> ...\upstream\SMAPI\src\SMAPI\bin\Release\StardewModdingAPI.dll
  Предупреждений: 13
  Ошибок: 0
```

(13 warnings = pre-existing upstream warnings: `CS0108` ×1 in `Stats_1615_Facade.cs`, `CS8618` ×1 in `SMAPI.Toolkit`, `IL2026` ×11 in `SMAPI.Toolkit`; **no warnings from files added/changed in this work**.)

### 4.2 Desktop build (symbol off)

```powershell
dotnet build upstream/SMAPI/src/SMAPI/SMAPI.csproj -c Release `
  -p:GamePath="C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" `
  -p:CopyToGameFolder=false -t:Rebuild
```

Result (exit 0): `Предупреждений: 17`, `Ошибок: 0` — identical to the pre-change baseline (17 warnings / 0 errors; same warning set: `CS0108`, `CS0618` from `InterfaceProxyFactory` obsolete Pintail ctor, `CS8618`, `IL2026`, `NETSDK1138`).

### 4.3 Existing fork solution

```powershell
dotnet build src/managed/SwitchSMAPI.sln -c Release `
  -p:StardewSwitchDump="C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" -t:Rebuild
```

Result (exit 0): `Предупреждений: 403`, `Ошибок: 0` — identical to baseline before changes.

### 4.4 IL scan of no-JIT `StardewModdingAPI.dll`

Generated with `ilspycmd -il upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll` (ILSpy 11.2.0.10050) and searched with PowerShell `Select-String`. Occurrence counts for the whole IL dump:

| Pattern | Count |
|---|---:|
| `DefineDynamicAssembly` | 0 |
| `Assembly::Load(` | 0 |
| `Assembly::LoadFrom` | 0 |
| `UnsafeLoadFrom` | 0 |
| `GetFunctionPointer` | 0 |
| `MakeGenericMethod` | 0 |
| `MakeGenericType` | 1 (`IL_0167: callvirt ... System.Type::MakeGenericType` in offline `ReplaceReferencesRewriter`; unreachable at runtime in no-JIT) |
| `Reflection.Emit` | 0 |
| `GetDelegateForFunctionPointer` / `GetFunctionPointerForDelegate` | 0 |
| `HarmonyLib` / `MonoMod` / `Pintail` | 0 |
| `DynamicMethod` / `System.Linq.Expressions` | 0 |
| `Console::` / `Console::ReadKey` / `Console::Title` / `Console::ReadLine` | 0 |
| `Environment::Exit` | 0 |
| `Microsoft.Win32` / `Process::Start` / `GetCurrentProcess` | 0 |
| `ColorfulConsoleWriter` | 0 |

### 4.5 Contract probe (70/70)

Probe project (temporary, outside the repo): `C:\Users\DreadLord\AppData\Local\Temp\opencode\smapi-nojit-probe` (`net8.0` console app referencing the rebuilt no-JIT `StardewModdingAPI.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`, `Newtonsoft.Json.dll` and the game's `MonoGame.Framework.dll`). Command: `dotnet run --project <probe>\Probe.csproj -c Release`. Result: exit 0, `70 PASS / 0 FAIL`, `ALL PROBE CHECKS PASSED`.

Checks covered:

- **Assembly metadata** (`System.Reflection.Metadata`): name `StardewModdingAPI`, version `4.5.2.0`; no references to `0Harmony`, `MonoMod.Common`, `Pintail`, `System.Reflection.Emit`; references include `SMAPI.Toolkit.CoreInterfaces`, `SMAPI.Toolkit`, `Newtonsoft.Json`, `Mono.Cecil`, `Stardew Valley`, `MonoGame.Framework`, `xTile`, `BmFont`, `TMXTile`, `SkiaSharp`, `Pathoschild.Http.Client`, BCL assemblies.
- **`PlatformHostSettings`/`IPlatformHost`**: all `sdmc:/stardew/...` defaults; derived `ContentPath`/`InternalFilesPath` for default and custom `GamePath`; `WriteToConsole`/`ListenForConsoleInput` false; `LogSink`/input/rumble null by default; `Exit` callback receives code; `PlatformHost.Apply`/`Reset`; log sink invocation; `GetGamePadState` host provider (and null fallback); `Rumble(2, 0.25f, 0.75f)` forwarded.
- **`BakedModCatalog`/`BakedModEntry`/`GetEntry`**: assembly mod vs content pack detection, case-insensitive + trimmed ID lookup, null/missing handling.
- **`BakedApiProxyRegistry`**: empty initially, `Register`/`TryCreate` for a test interface returns a working proxy with source/target IDs, `Clear`.
- **`HarmonyPlanRegistry`**: `LoadFromJson` parsed PascalCase JSON and report-style camelCase JSON; lowercase string enums; defaults for missing fields (`Priority = 400`, empty lists); counts; `GetSummary()` exact strings; `CheckRuntimePatch` → `AlreadyApplied` (with and without `patchMethod`), `Unsupported`, `Skipped`, `NotPlanned` (unknown owner and kind mismatch); `TryGetEntry` with owner and with empty owner; malformed JSON clears the plan and sends diagnostic to the sink; `Load(IEnumerable<...>)`; `Reset`.
- **No-JIT build shape**: `EmbeddedEntry` exists; `StardewModdingAPI.Program`, `Framework.Reflection.InterfaceProxyFactory` and `MonoMod.Utils.MiniMonoModHotfix` are absent; `Framework.Reflection.NoJitInterfaceProxyFactory` is present.

### 4.6 Not verified in this environment

- No mono-nx/Switch/NeXium execution of the no-JIT engine: the actual `GameRunner`/`SGameRunner` boot, `SCore.RunEmbedded` end-to-end with a baked `SampleMod`, and `GetApi<T>` direct-cast path were not run (requires the NRO toolchain + game-side patches + MonoGame DesktopVK). Verification here is host compile, IL scan and contract-level probes.
- `Newtonsoft.Json` deserialization in the probe ran on the desktop .NET 8 JIT, not on mono-nx AOT; the G11 offline patch (`JsonTypeReflector.get_ReflectionDelegateFactory` → `LateBoundReflectionDelegateFactory`) is still required for the Switch build and was not applied in this branch.

---

## 5. What remains (M3+ / follow-ups)

1. **Offline Harmony applier v1 + stub `0Harmony` facade (M3)** — Cecil discovery/applier (attribute/`PatchAll`/manual `Patch`, prefix/postfix/finalizer, transpiler host executor), generated plan feeding `IBakedHarmonyPlanProvider`/`HarmonyPlanRegistry`, and an AOT-safe `0Harmony` assembly whose `Patch`/`PatchAll`/`Unpatch*` call `HarmonyPlanRegistry.CheckRuntimePatch` and log diagnostics as no-ops. Not started here (contract only).
2. **Generated `GetApi<T>` proxies (M4)** — baker-side call-site scan + Cecil proxy generation + `RegisterInterfaceProxies()` registration; the registry and `NoJitInterfaceProxyFactory` lookup are ready. GMCM integration is already wired to `NoJitInterfaceProxyFactory` (and `EnableConfigMenu` is forced off until proxies exist).
3. **Managed PNG decoder** — `ModContentManager.LoadRawImageData` still uses `SkiaSharp` (`SKBitmap.Decode`/`SKPMColor.PreMultiply`), an unresolved native P/Invoke dependency (`libSkiaSharp`); M2 exit criterion in `smapi-aot.md` not implemented in this slice.
4. **Game-side offline patches G1–G14** (`smapi-aot.md` §5.4) — `LocalMultiplayer.Initialize`, `GameRunner.AddGameInstance`/`SetInstanceDefaults`, exit lambda, `KeyboardInput.Initialize`, `takeMapScreenshot`, `Program.get_sdk`, LZ4 compression, clipboard, `XmlSerializer` mode, Newtonsoft.Json G11, MonoGame static/Vulkan bindings, no-op stubs for Steamworks/GalaxyCSharp/SkiaSharp/TextCopy — all outside the SMAPI engine and still required for an actual no-JIT boot.
5. **`StardewMAPI-nx` host integration** — bump `external/Switch-Smapi` to the new branch/commit (coordinator action), add the host/generated-catalog project referencing the no-JIT `StardewModdingAPI.dll`, generate `BakedModCatalog.g.cs` (+ embedded `patch-plan.json` + proxies), call `EmbeddedEntry.Run` from the libnx launcher after Mono/game initialization, and ship `smapi-internal/config.json`/`i18n/` in the payload. **Status 2026-12-20:** the managed side is now implemented in the main repo — `src/StardewMAPI.Nx.Host` (`SwitchPlatformHost : IPlatformHost` + `SwitchHostBootstrap`) implements `IPlatformHost` for the SD layout with `LogSink`/`Exit`, `StardewMAPI.Nx.Baking` emits `BakedModBootstrap.g.cs` + the embedded host sources into an `Exe` `BakedMods.dll` whose `Main` calls `EmbeddedEntry.Run(host, catalog)`, `stage_bake.sh` records `bootstrap.defaultAssembly = /BakedMods.dll` and stages `smapi-internal/`; no `main.c` change is needed because `default_assembly` selects the entry assembly. Still open: link with `DEFAULT_ASSEMBLY=/BakedMods.dll` (CALL26 budget §5.1; fix/remove a staged `overlay/romfs/aot_config.ini`), copy `smapi-internal/` and mod data directories to the SD card, and run under mono-nx (see [`smapi-bootstrap.md`](smapi-bootstrap.md)).
6. **Runtime blockers to verify on mono-nx** — `RuntimeFeature.IsDynamicCodeSupported`, Mono `XmlSerializer` mode, AOT metadata preservation for reflection/Json.NET/`Activator.CreateInstance`, generic instantiations (`Dictionary<,>`, `List<>`, `Action<>`/`Func<>` signatures used by event args and helpers), `System.Diagnostics.StackTrace` attribution, `Path.Combine`/`GetFullPath` semantics on `sdmc:` paths, and Mono's `System.IO`/threading/GC behaviour with SD writes.
7. **Dead/offline code left in the no-JIT assembly (documented, not executed at runtime)**:
   - `ReplaceReferencesRewriter.cs:359` still calls `Type.MakeGenericType` (one IL hit) — offline rewriter path only, reached solely from `AssemblyLoader`/`InstructionMetadata`, which no-JIT `SCore` never instantiates (`AssemblyLoader.Load` throws `NotSupportedException`). If desired, the Cecil rewriter code can be excluded from no-JIT builds in a later cleanup.
   - `AssemblyLoader` constructor/rewriter code and `Constants.ConfigureAssemblyResolver` (which uses `Assembly.Location`) still compile; they are not called in no-JIT mode.
   - `ModContentManager` SkiaSharp calls (see item 3); `SConfig`/`ConsoleColor` keep a `System.Console` type reference for the `ConsoleColorSchemes` enum dictionary even though no `Console.*` call is emitted.
   - `SMAPI.Toolkit` retains HTTP/Markdig/HtmlAgilityPack/Registry packages at compile time; the no-JIT `StardewModdingAPI.dll` still references `Pathoschild.Http.Client`/`System.Net.Http` because the update-check classes compile, although `CheckForUpdatesAsync` is never called and settings force updates off. Trimming/excluding network update code is a later NRO-size cleanup.
8. **Minor behavioral notes for reviewers**
   - `Upstream` desktop behaviour is preserved by `#if` guards; the shared non-generic `GameContentManager.ApplyEditorsCore` uses `expectedType.IsInstanceOfType(asset.Data)` in place of `asset.Data is not T` (equivalent for non-null data; both builds validated by compile only, no desktop game test run).
   - `SCore.TryLoadMod`/`TryLoadModEntry` no-JIT requires the catalog's `ModType` to be a public concrete `Mod` subclass with a public parameterless constructor (`Activator.CreateInstance`).
   - `PlatformHostSettings` derived `ContentPath`/`InternalFilesPath` use string concatenation with `/` rather than `Path.Combine`, so `sdmc:` paths don't acquire `\` on Windows hosts.
   - The no-JIT build's `StardewModdingAPI.dll` is `OutputType=Library`; do not expect `StardewModdingAPI.exe`/`Main`.

---

## 6. Repository / commit details

| Item | Value |
|---|---|
| Fork clone (main branch, untouched) | `C:\Users\DreadLord\Downloads\Nintendo\Switch-Smapi-Fork` (`main` @ `3f30b3c`) |
| Worktree | `C:\Users\DreadLord\Downloads\Nintendo\Switch-Smapi-NoJit` |
| Branch | `nojit/switch-aot` |
| Commit | `076ffda42c79f4c0575ee2d65f11f87eeb59cc7c` — `no-jit: add Switch AOT host, baked mod catalog and no-JIT engine guards` |
| Push | `git push -u origin nojit/switch-aot` → `* [new branch] nojit/switch-aot -> nojit/switch-aot`; `git ls-remote origin refs/heads/nojit/switch-aot` = `076ffda42c79f4c0575ee2d65f11f87eeb59cc7c` |
| Changed files (30) | 21 modified + 9 added under `upstream/SMAPI/`; 1,382 insertions, 19 deletions (see commit stat) |
| New files | `upstream/SMAPI/src/SMAPI/Hosting/{IPlatformHost,PlatformHostSettings,PlatformHost,IBakedModCatalog,BakedApiProxyRegistry,HarmonyPlanRegistry,EmbeddedEntry}.cs`; `Framework/Reflection/NoJitInterfaceProxyFactory.cs`; `Framework/Logging/NullConsoleWriter.cs` |
| Main repo | Only this file added (`docs/research/smapi-nojit-implementation.md`); `external/Switch-Smapi` submodule not touched (still pinned `3f30b3c`); coordinator updates it after merge/branch review. |
| License / attribution | Upstream SMAPI 4.5.2 remains LGPL-3.0 / fork MIT; no code copied from terrabuilder-nx. Upstream notice/attribution unchanged in `THIRD_PARTY_NOTICES.md` / repo LICENSE files. |

---

## 7. Integration status (2026-12-20): managed bootstrap wired

The managed caller side of `EmbeddedEntry.Run(host, catalog)` now exists in the main repo (details and evidence in [`smapi-bootstrap.md`](smapi-bootstrap.md)):

- `src/StardewMAPI.Nx.Host/` implements `IPlatformHost` for the Switch SD layout (`SwitchPlatformHost`: `sdmc:/stardew`, `Content`, `smapi-internal`, `home/.local/share/StardewValley`, `logs`, `Mods`, `home/.local/share/StardewValley/Saves`; `WriteToConsole=false`, `ListenForConsoleInput=false`, console `LogSink`, `ExitCallback`/`HostExitState` without `Environment.Exit`; optional `GamePadStateProvider`/`Rumble` left as the interface defaults) and `SwitchHostBootstrap.Run(...)`, which creates the host, calls `EmbeddedEntry.Run(host, catalog)` and returns the exit code recorded through `IPlatformHost.Exit` to managed `Main`/`mono_jit_exec`. The project compiles against the real no-JIT `StardewModdingAPI.dll` with 0 warnings / 0 errors and references no game/MonoGame DLLs.
- `StardewMAPI.Nx.Baking` embeds those three host sources and emits `BakedModBootstrap.g.cs` + `SwitchHostPaths.cs` + `SwitchPlatformHost.cs` + `SwitchHostBootstrap.cs` by default (`EnableBootstrap = true`, CLI `--bootstrap`/`--no-bootstrap`/`--bootstrap-class`), builds the project as `Exe` and records `bootstrap { entryType, entryPoint: "Main", defaultAssembly: "/BakedMods.dll", entrySourceFile, hostSources }` in `baked-catalog.json`. `scripts/stage_bake.sh` verifies the bootstrap, logs/records `DEFAULT_ASSEMBLY=/BakedMods.dll` for `stage_link.sh` (the launcher Makefile rewrites `aot_config.ini` `default_assembly` only when generating from the template; a staged overlay `aot_config.ini` is kept unchanged), and stages `smapi-internal/` (`config.json`, `metadata.json`, `blacklist.json`, `i18n/*.json`) for `sdmc:/stardew/smapi-internal`.
- Verified host-side: 11 new bootstrap tests (76/76 Baking tests, 714/714 solution tests); real NPCMapLocations 3.5.2 bake compiles 0 warnings/0 errors to an Exe `BakedMods.dll` (26,624 B, PE entry point `0x06000057` → `BakedModBootstrap::Main`); ILLink keeps the entry point (`0x06000061`) and host types (105 DLLs, 21,957,120 B, 341 warnings / 0 errors); the trimmed `BakedMods.dll` AOT-compiles 2,765/2,765 methods (`.text` +22,624 B vs the old catalog module).
- Still not verified / open: the extras NRO still does not link because of the CALL26 `.text` budget (`mod-bake-stage.md` §5.1; AOT `.text` estimate 149,057,192 B), so there was no mono-nx/NeXium boot with SMAPI, no mod `Entry` execution and no device check of `Console.Out`/`System.IO` on `sdmc:/stardew/...` paths; `smapi-internal/` and mod data directories are staged in the bake output but not copied to an SD card; `0Harmony.dll` remains an AOT extra. The `SCore.RunEmbedded` → `RunInteractively` → `SGameRunner.Run` path is the desktop SMAPI `RunInteractively` flow (creates `SGameRunner`, sets `GameRunner.instance`, runs `Game.Run()`), not a call to `StardewValley.Program.Main`.
