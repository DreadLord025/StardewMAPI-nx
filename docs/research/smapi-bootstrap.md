# SMAPI embedded bootstrap for the Switch/AOT NRO (`StardewMAPI.Nx.Host` + generated `BakedMods.dll`)

> **SD root update (2026-12-21, `work/sd-data-root`):** all SD runtime paths moved from `sdmc:/stardew/...`
> to `sdmc:/switch/StardewMAPI-nx/...` (POSIX `/switch/StardewMAPI-nx/...`), next to the NRO/NSP. Paths below
> were mechanically updated; earlier run logs and code excerpts that still show `sdmc/stardew/...` host mount
> paths or `stardew/...` payload-relative paths refer to the previous layout.

Status: **Managed bootstrap implemented and host-verified** (new `src/StardewMAPI.Nx.Host` project builds 0 warnings / 0 errors against the real no-JIT `StardewModdingAPI.dll`; `StardewMAPI.Nx.Baking` emits the executable bootstrap + host sources by default; `stardewmapi-nx-baking` and `stage_bake.sh` produce a `BakedMods.dll` whose PE entry point is `StardewMAPI.Nx.Baked.BakedModBootstrap::Main`; 76/76 Baking tests, 714/714 solution tests; real NPCMapLocations 3.5.2 bake compiles 0 warnings / 0 errors; ILLink and single-module AOT keep the entry point and host types). **Not yet linked/booted in an NRO and not executed under mono-nx/Switch hardware** — the extras link is still blocked by the CALL26 `.text` budget (`docs/research/mod-bake-stage.md` §5.1), and `smapi-internal/` + mod data files still have to be copied to the SD card.

Date: 2026-12-20
Scope: new `src/StardewMAPI.Nx.Host/` project (Switch `IPlatformHost` + bootstrap), `StardewMAPI.Nx.Baking` bootstrap emission (`EnableBootstrap` / `BootstrapClassName`, CLI `--bootstrap` / `--no-bootstrap` / `--bootstrap-class`), `scripts/stage_bake.sh` (bootstrap verification, `bake.json.bootstrap`, `default_assembly` documentation, `smapi-internal/` staging), tests in `tests/StardewMAPI.Nx.Baking.Tests/`, and this document + integration status updates in `mod-bake-stage.md` / `smapi-nojit-implementation.md`. `src/native/*`, `.sln`, READMEs, `ARCHITECTURE.md` and the plan were not modified; the `external/Switch-Smapi` submodule is unchanged (`c3eaa12`); no game or mod files were copied into the repository; no SD/MTP access; no commit/push.

---

## 0. TL;DR

- **Startup chain now exists in managed code without touching `src/native/main.c`:** `mono_jit_exec` runs the entry assembly selected by `aot_config.ini` `default_assembly`. For mod builds that is `/BakedMods.dll`, whose generated `Main` calls `StardewMAPI.Nx.Host.SwitchHostBootstrap.Run(new GeneratedBakedModCatalog(), args)` → `StardewModdingAPI.Hosting.EmbeddedEntry.Run(host, catalog)` (`external/Switch-Smapi/.../Hosting/EmbeddedEntry.cs:15-34`).
- `EmbeddedEntry.Run` applies the host, registers generated `GetApi<T>` proxies and the Harmony patch plan, configures the `0Harmony` bridge, and calls `SCore.RunEmbedded(host, catalog)` (`SCore.cs:354-362`). `SCore.RunEmbedded` constructs `SCore` and calls `RunInteractively()` (`SCore.cs:238-347`), which creates SMAPI's `SGameRunner` (a subclass of the game's `GameRunner`, `SGameRunner.cs:15`), sets `GameRunner.instance = this.Game` (`SCore.cs:296`) and calls `this.Game.Run()` (`SCore.cs:327`) — the full SMAPI-hosted game loop. **`StardewValley.Program.Main` is not called**; the desktop SMAPI `Program.Start` does the same `new SCore(...).RunInteractively()` call (`Program.cs:233-234`, compiled out under `SMAPI_NO_JIT` at `Program.cs:1`).
- Exit path: when the game loop ends, `SCore.Dispose(bool)` disposes mods/components and calls `PlatformHost.Current.Exit(exitCode)` instead of `Environment.Exit` under `SMAPI_NO_JIT` (`SCore.cs:427-433`); `Exit` records the code (no `Environment.Exit`), `RunEmbedded`/`EmbeddedEntry.Run` return, `SwitchHostBootstrap.Run` returns the recorded code from `Main`, and `main.c:191-198` resumes (`mono_jit_cleanup`, `romfsExit`, `application_terminate`).
- **Host** (`src/StardewMAPI.Nx.Host/`): `SwitchPlatformHost : IPlatformHost` implements the documented SD layout (`sdmc:/switch/StardewMAPI-nx`, `sdmc:/switch/StardewMAPI-nx/Content`, `sdmc:/switch/StardewMAPI-nx/smapi-internal`, `sdmc:/switch/StardewMAPI-nx/home/.local/share/StardewValley`, `sdmc:/switch/StardewMAPI-nx/logs`, `sdmc:/switch/StardewMAPI-nx/Mods`, `sdmc:/switch/StardewMAPI-nx/home/.local/share/StardewValley/Saves`), `WriteToConsole = false`, `ListenForConsoleInput = false`, console `LogSink`, and `ExitCallback`/`HostExitState`. Optional `GamePadStateProvider`/`Rumble` are left as the interface defaults (`null`), so the project references **only** the no-JIT `StardewModdingAPI.dll` (no MonoGame/game DLLs).
- **Baking** embeds the host sources as manifest resources and emits `BakedModBootstrap.g.cs` + `SwitchHostPaths.cs` + `SwitchPlatformHost.cs` + `SwitchHostBootstrap.cs` into the catalog output; `BakedMods.csproj` becomes `<OutputType>Exe</OutputType>` with those compile items; `baked-catalog.json` records `bootstrap { entryType, entryPoint, defaultAssembly: "/BakedMods.dll", entrySourceFile, hostSources }`. `--no-bootstrap` / `BakingOptions.EnableBootstrap = false` restores the previous `Library` output.
- **`stage_bake.sh`** requires the bootstrap (fails with exit 1 if `BakedModBootstrap.g.cs` / `baking-result.json:bootstrapSourcePath` is absent), records `bake.json.bootstrap` (including `defaultAssembly`, `linkEnv.DEFAULT_ASSEMBLY`, `smapiInternal`), logs `next stage_link env: DEFAULT_ASSEMBLY=/BakedMods.dll`, and stages SMAPI's internal files to `<bake>/smapi-internal/` (`config.json`, `metadata.json`, `blacklist.json`, 16 `i18n/*.json`; 19 files) for copying to `sdmc:/switch/StardewMAPI-nx/smapi-internal`.
- **Verification:** `dotnet test` solution **714 passed / 0 failed** (12 projects; Baking 76 = 65 + 11 new bootstrap tests); real NPCMapLocations bake `BakedMods.dll` 26,624 B (was 17,920 B) with PE entry point token `0x06000057` → `BakedModBootstrap::Main`, compile **0 warnings / 0 errors**; ILLink extras trim **105 DLLs, 21,957,120 B, 341 warnings / 0 errors** with the trimmed `BakedMods.dll` entry point `0x06000061` → `BakedModBootstrap::Main` and all `StardewMAPI.Nx.Host.*` types retained; single-module `mono-aot-cross` **2765/2765 methods**, object 4,308,136 B, `.text` 1,138,712 B (+22,624 B over the old 2,702-method catalog module).
- **Remaining blocker:** the extras NRO still does not link: AOT `.text` becomes ~149,057,192 B (previous 149,034,568 B + 22,624 B), still >128 MiB CALL26 window (`mod-bake-stage.md` §5.1); no NRO was produced and no in-game/mono-nx test was possible. See §7.

---

## 1. Startup chain (`EmbeddedEntry.Run` → `SCore.RunEmbedded` → `SGameRunner.Run`)

Fork sources (`external/Switch-Smapi` @ `c3eaa12`):

| Step | Code | Behaviour |
|---|---|---|
| 1 | `src/native/main.c:160-191` | `default_assembly` from `aot_config.ini` → `mono_domain_assembly_open` → `mono_jit_exec(domain, assembly, 1, monoargs)`; managed `Main` is invoked by the runtime (`monoargs[0]` = assembly name, e.g. `/BakedMods.dll`). The launcher already logs `stardewmapi-nx: managed Main returned` (`main.c:192`) after `mono_jit_exec` returns. |
| 2 | generated `BakedModBootstrap.Main(string[] args)` (`BakedModBootstrap.g.cs`, compiled into `BakedMods.dll`) | `return global::StardewMAPI.Nx.Host.SwitchHostBootstrap.Run(new global::<ns>.<Catalog>(), args);` |
| 3 | `SwitchHostBootstrap.Run(catalog, args)` (`SwitchHostBootstrap.cs`) | Creates `HostExitState`, `SwitchPlatformHost.CreateDefault(exitState.RequestExit)` (SD paths + console `LogSink`), calls `EmbeddedEntry.Run(host, catalog)`; returns `exitState.ExitCode ?? 0`, or on exception reports through the sink + `Console.Error` and returns the recorded non-zero code or `1`. |
| 4 | `EmbeddedEntry.Run(host, catalog)` (`Hosting/EmbeddedEntry.cs:15-34`) | `PlatformHost.Apply(host)`; `HarmonyPlanRegistry.SetDiagnosticSink(host.LogSink)`; registers `IBakedProxyProvider.RegisterInterfaceProxies()` (`BakedApiProxyRegistry.Register`); loads `IBakedHarmonyPlanProvider.HarmonyPlanJson` into `HarmonyPlanRegistry.LoadFromJson`; `HarmonyRuntimeIntegration.ConfigureBridge(host.LogSink)` (reflective bridge to the `0Harmony` stub facade); `SCore.RunEmbedded(host, catalog)`. |
| 5 | `SCore.RunEmbedded(host, catalog)` (`Framework/SCore.cs:349-363`) | `PlatformHost.Apply(host)` again; `using SCore core = new(host.ModsPath, host.WriteToConsole, overrideDeveloperMode: null, modCatalog: catalog)`; `core.RunInteractively()`. |
| 6 | `SCore` constructor (`SCore.cs:192-234`) | `VerifyPath(ModsPath)` / `VerifyPath(Constants.LogDir)` create the directories if missing (`SCore.cs:2010-2028`, errors go to `host.LogSink`); `PurgeNormalLogs()`; `ReloadSettings()` (reads `smapi-internal/config.json` if present else `SConfig.CreateNoJitDefaults()`, `SCore.cs:1476-1509`); `LogManager` (file log `sdmc:/switch/StardewMAPI-nx/logs/SMAPI-latest.txt` + mirror of every formatted line to `host.LogSink`, `Monitor.cs:132-134,174-177`); platform check. |
| 7 | `SCore.RunInteractively()` (`SCore.cs:238-347`) | Creates `SMultiplayer`, `SGame.CreateContentManagerImpl`, `SGameRunner` (`SGameRunner.cs:80-100` sets `Game1.graphics.GraphicsProfile = HiDef`), `GameRunner.instance = this.Game`; sets `StardewValley.Program.releaseBuild = true`; calls `this.Game.Run()` (`SCore.cs:326-327`) — the game's XNA loop on SMAPI's `SGameRunner`, whose `CreateGameInstance` returns `SGame` (`SGameRunner.cs:105-123`) and whose `Update`/`OnExiting` route into SMAPI hooks. It does **not** call `StardewValley.Program.Main`. |
| 8 | `SCore` mod loading (`SMAPI_NO_JIT`) | `InitializeBeforeFirstAssetLoaded` (`SCore.cs:441-580`) builds `IModMetadata` from `IBakedModCatalog.Mods` (`ReadBakedModManifests`, `SCore.cs:2780-2796`), skips filesystem scan/blacklist/manifest reading, validates with `validateFilesExist: false`, resolves dependencies and loads mods via `TryLoadMod`/`TryLoadModEntry` using `Activator.CreateInstance(entry.ModType)`; the first asset load triggers it through `SGame`/content manager. `LogManager.HandleMarkerFiles()` only reads/checks marker files in `InternalFilesPath` (`LogManager.cs:214-250`). |
| 9 | Exit | `SCore.Dispose(bool)` (`SCore.cs:382-434`) disposes mods, core components, `LogManager`, then calls `PlatformHost.Current.Exit(exitCode)` (`SCore.cs:430`; no `Environment.Exit` under `SMAPI_NO_JIT`). `LogManager.PressAnyKeyToExit` also calls `PlatformHost.Current.Exit(0)` (`LogManager.cs:177-180`). `Exit` is therefore non-terminating: control returns to `RunInteractively`/`RunEmbedded`/`EmbeddedEntry.Run`/`SwitchHostBootstrap.Run`/`Main`, and `Main`'s return value becomes the `mono_jit_exec` return (`main.c` does not use it, it logs and cleans up). |

Design consequence: **no launcher C change and no GamePatcher pass is needed to run the catalog** — the launcher already takes `default_assembly` from `aot_config.ini` (`main.c:160-168`), and `stage_link.sh` forwards `DEFAULT_ASSEMBLY` to the Makefile (`scripts/stage_link.sh:348-356`), which rewrites the template's `default_assembly = …` line (`src/native/Makefile:270-289`). The only build-side requirement is to compile `BakedMods.dll` as an Exe (entry point token) and select `/BakedMods.dll` as `default_assembly` (see §4.3 for the staged-overlay trap).

---

## 2. Host implementation (`src/StardewMAPI.Nx.Host/`)

| File | Contents |
|---|---|
| `StardewMAPI.Nx.Host.csproj` | net8.0 library, nullable, `TreatWarningsAsErrors=true`, XML docs; single `StardewModdingAPI` reference with `HintPath=$(SmapiAssemblyPath)` (default `external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll`, override `-p:SmapiAssemblyPath=` or `STARDEWMAPI_NX_SMAPI_DLL`), `Private=false`; a `ValidateNoJitSmapiReference` target gives a build hint if the no-JIT DLL is missing. No MonoGame/game references. |
| `SwitchHostPaths.cs` | `SwitchHostPaths` constants (`GamePath`, `ContentPath`, `InternalFilesPath`, `DataPath`, `LogDir`, `ModsPath`, `SavesPath`) and `ModDirectory(folderName)` → `sdmc:/switch/StardewMAPI-nx/Mods/<folder>`. |
| `SwitchPlatformHost.cs` | `SwitchPlatformHost : IPlatformHost` (sealed record with `init` overrides for every path, `WriteToConsole`, `ListenForConsoleInput`, `LogSink`, `ExitCallback`; explicit `IPlatformHost.Exit` forwards to `ExitCallback`), `CreateDefault(exitCallback, logSink)`, and `SwitchHostLog.CreateConsoleSink()` / `CreateWriterSink(TextWriter)` (write line + flush; console/IO failures are swallowed so SMAPI logging can never fail the game). |
| `SwitchHostBootstrap.cs` | `HostExitState` (thread-safe `ExitCode` + `RequestExit`; most recent request wins) and `SwitchHostBootstrap.Run(IBakedModCatalog, string[]?)` (default host) / `Run(IBakedModCatalog, SwitchPlatformHost, HostExitState, string[]?)` (explicit host, used by tests). Exception escaping `EmbeddedEntry.Run` is logged through `host.LogSink` and `Console.Error`; returns a recorded non-zero exit code or `1`. |

### 2.1 Host property table

| `IPlatformHost` member | Value | Rationale / consumer |
|---|---|---|
| `GamePath` | `sdmc:/switch/StardewMAPI-nx` | SD game root; launcher creates `sdmc:/switch/StardewMAPI-nx`, `sdmc:/switch/StardewMAPI-nx/logs`, `sdmc:/switch/StardewMAPI-nx/home/...` (`main.c:55-66`). `Constants.GamePath`/`ContentCoordinator`/`BaseContentManager` combine it with relative roots. |
| `ContentPath` | `sdmc:/switch/StardewMAPI-nx/Content` | Game content root (`Constants.ContentPath`, `SCore.cs:1934`). |
| `InternalFilesPath` | `sdmc:/switch/StardewMAPI-nx/smapi-internal` | `smapi-internal/{config.json,metadata.json,blacklist.json,i18n/*.json}`; `Constants.ApiConfigPath`/`ApiMetadataPath`/`ReadTranslationFiles(Path.Combine(InternalFilesPath, "i18n"))` (`SCore.cs:2498`), crash/update markers. Same as the fork `PlatformHostSettings` default. |
| `DataPath` | `sdmc:/switch/StardewMAPI-nx/home/.local/share/StardewValley` | Launcher sets `HOME=/switch/StardewMAPI-nx/home`, `XDG_DATA_HOME=/switch/StardewMAPI-nx/home/.local/share` (`main.c:77-95`); cwd `sdmc:/switch/StardewMAPI-nx` (`main.c:185`); managed `LocalApplicationData` is `/switch/StardewMAPI-nx/home/.local/share` → game folder `…/StardewValley` (observed ErrorLogs path `sdmc:/switch/StardewMAPI-nx/home/.local/share/StardewValley/ErrorLogs/...` in `vanilla-nro-bringup-v2.md`). Used by `helper.Data` global data (`DataHelper.cs:165-168`: `<DataPath>/.smapi/mod-data/<id>/<key>.json`). |
| `LogDir` | `sdmc:/switch/StardewMAPI-nx/logs` | SMAPI log directory (created by `main.c`), unchanged by the launcher-log change: SMAPI writes `SMAPI-latest.txt`/`SMAPI-crash.txt` here and `PurgeNormalLogs()` enumerates and purges top-level `SMAPI-*` files (`SCore.cs:2686-2734`). The launcher's own stdout/stderr log no longer lives here: `aot_config.ini` `file_io_redirect = sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log` (a new dated file per run in the `logs/launcher/` subdirectory, expanded at start-up; `main.c` creates `logs/launcher`). `PurgeNormalLogs()` only enumerates top-level files of `LogDir`, so the subdirectory is never stat'ed — this fixes the hardware mods-NSP crash where stat'ing the open, redirected top-level `logs/launcher.log` threw `IOException` and aborted SMAPI bootstrap before the game window (see `native-launcher.md` §9). |
| `ModsPath` | `sdmc:/switch/StardewMAPI-nx/Mods` | Matches `BakingOptions.HostModsPath` default (`sdmc:/switch/StardewMAPI-nx/Mods`), so `BakedModEntry.DirectoryPath = sdmc:/switch/StardewMAPI-nx/Mods/<folder>` is under the host mods root; `SCore` passes it to `new SCore(host.ModsPath, …)` and `VerifyPath` creates it. |
| `SavesPath` | `sdmc:/switch/StardewMAPI-nx/home/.local/share/StardewValley/Saves` | The game's saves directory under the same app-data folder. |
| `WriteToConsole` | `false` | No terminal; file logging + `LogSink` are used instead. |
| `ListenForConsoleInput` | `false` | No console input thread in the no-JIT engine (`SCore.cs:585-601`); `SConfig` forces it off too. |
| `LogSink` | `line => Console.Out.WriteLine(line); Console.Out.Flush()` (with exception swallowing); injectable for tests | `Monitor` mirrors every fully formatted log line (`[HH:mm:ss LEVEL source] message`, and `""` for `Newline()`, `Monitor.cs:132-134,174-177`) to the sink. Under the launcher, managed stdout is redirected to the per-run dated launcher log (`sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log`, hardware config) or the emulator log (`svc_io_redirect`); with `file_io_redirect` that log receives both launcher and SMAPI lines. Failures are swallowed. |
| `Exit(int exitCode)` | `ExitCallback?.Invoke(exitCode)` → `HostExitState.RequestExit` (last request wins) | Never calls `Environment.Exit`; `SCore.Dispose(bool)` calls it and returns (`SCore.cs:427-433`); `Main` returns the code. Last-wins makes a crash path (`PressAnyKeyToExit()` → `Exit(0)`, then `Dispose(isError: true)` → `Exit(1)`) report `1`. |
| `GamePadStateProvider` / `Rumble` | not overridden → interface defaults (`null`) | Host source never mentions `Microsoft.Xna.Framework.Input.GamePadState`, so only `StardewModdingAPI.dll` is referenced; `SInputState` falls back to MonoGame input (`SInputState.cs`), `PlatformHost.GetGamePadState`/`Rumble` are no-ops. |

### 2.2 Compile-time verification of the host

The standalone project builds against the **real no-JIT** `StardewModdingAPI.dll` (1,036,288 B, `4.5.2.0`) with 0 warnings / 0 errors:

```
StardewMAPI.Nx.Host -> src\StardewMAPI.Nx.Host\bin\Release\net8.0\StardewMAPI.Nx.Host.dll (12,800 B)
Сборка успешно завершена. Предупреждений: 0, Ошибок: 0
```

PE probe (`System.Reflection.Metadata`): `StardewMAPI.Nx.Host.dll` has **no entry point token** (it is a library), references only `StardewModdingAPI 4.5.2.0`, `System.Collections`, `System.Console`, `System.Runtime`, `System.Threading`, and contains `StardewMAPI.Nx.Host.{HostExitState, SwitchHostBootstrap, SwitchHostLog, SwitchHostPaths, SwitchPlatformHost}`. The project is not added to `StardewMAPI-nx.sln` (coordinator adds projects); note it needs the external no-JIT SMAPI build output (`SmapiAssemblyPath`).

The same three `.cs` files are embedded as resources into `StardewMAPI.Nx.Baking` (`StardewMAPI.Nx.Baking.csproj`) and emitted verbatim (LF-normalized) into the generated catalog directory, so the generated project compiles them against the same SMAPI reference as the catalog (stub SMAPI in tests, real no-JIT SMAPI in real bakes).

---

## 3. Baking integration (`StardewMAPI.Nx.Baking`)

### 3.1 Options and CLI

| `BakingOptions` | Default | CLI flag | Meaning |
|---|---|---|---|
| `EnableBootstrap` | `true` | `--bootstrap` / `--no-bootstrap` | Emit `BakedModBootstrap.g.cs` + the three host sources, add them as `Compile` items and build the project as `Exe` (entry point `Main`). `false` restores the previous `Library` catalog-only output exactly. |
| `BootstrapClassName` | `BakedModBootstrap` | `--bootstrap-class <name>` | Class name of the generated entry point (in `BakingOptions.Namespace`). Validated as a C# identifier (`INVALID_BOOTSTRAP_CLASS`) and must differ from `CatalogClassName` (`BOOTSTRAP_CLASS_CONFLICT`). |

`Generate` now runs step 6 (`Internal/BootstrapIntegration.Run`) after proxy generation; errors `INVALID_BOOTSTRAP_CLASS`, `BOOTSTRAP_CLASS_CONFLICT`, `BOOTSTRAP_HOST_SOURCE_MISSING` fail the bake without writing files. CLI summary prints `Bootstrap: <entryType>::Main -> BakedModBootstrap.g.cs (default_assembly = /<ProjectName>.dll)`.

### 3.2 Generated files / project / manifest

Order of generated files (manifest `generatedFiles` and `BakingResult.FilesWritten`): `BakedModCatalog.g.cs`, optional `GeneratedApiProxies.g.cs` + `api-proxies.json`, `BakedModBootstrap.g.cs`, `SwitchHostPaths.cs`, `SwitchPlatformHost.cs`, `SwitchHostBootstrap.cs`, `<ProjectName>.csproj`, optional `patch-plan.json`, `baked-catalog.json`.

`BakedModBootstrap.g.cs` (default names):

```csharp
// <auto-generated/>
// Generated by StardewMAPI.Nx.Baking (stardewmapi-nx-baking). Do not edit this file manually.
#nullable enable

namespace StardewMAPI.Nx.Baked;

/// <summary>The managed entry point of the baked host image.</summary>
/// <remarks> ... </remarks>
[global::System.CodeDom.Compiler.GeneratedCodeAttribute("StardewMAPI.Nx.Baking", "0.1.0")]
public static class BakedModBootstrap
{
    /// <summary>Run the no-JIT SMAPI engine embedded with the generated baked mod catalog.</summary>
    /// <param name="args">The command-line arguments passed by the launcher (unused).</param>
    /// <returns>The process exit code reported by SMAPI (<c>0</c> on a normal exit).</returns>
    public static int Main(string[] args)
    {
        return global::StardewMAPI.Nx.Host.SwitchHostBootstrap.Run(new global::StardewMAPI.Nx.Baked.GeneratedBakedModCatalog(), args);
    }
}
```

`BakedMods.csproj` (when bootstrap enabled): `<OutputType>Exe</OutputType>` (previously `Library`) and `<Compile Include="BakedModBootstrap.g.cs" />`, `<Compile Include="SwitchHostPaths.cs" />`, `<Compile Include="SwitchPlatformHost.cs" />`, `<Compile Include="SwitchHostBootstrap.cs" />`; no extra references (`StardewModdingAPI` + mod entry DLLs + proxy references as before). Desktop `dotnet build` with `OutputType=Exe` also emits `BakedMods.exe`/`.deps.json`/`.runtimeconfig.json` in `bin/<Config>/<TFM>/`; `stage_bake.sh` copies only `BakedMods.dll` into `aot-inputs/`.

`baked-catalog.json` gains (omitted when `EnableBootstrap=false` because of `WhenWritingNull`):

```json
"bootstrap": {
  "entryType": "StardewMAPI.Nx.Baked.BakedModBootstrap",
  "entryPoint": "Main",
  "defaultAssembly": "/BakedMods.dll",
  "entrySourceFile": "BakedModBootstrap.g.cs",
  "hostSources": ["SwitchHostPaths.cs", "SwitchPlatformHost.cs", "SwitchHostBootstrap.cs"]
}
```

`BakedCatalogGenerationResult.BootstrapSources` (`IReadOnlyList<BakedGeneratedSource>`), `BakingResult.BootstrapSourcePath` and `BakingResult.HostSourcePaths` expose the emitted files; `BakedCatalogBootstrapRecord` is the manifest record.

---

## 4. `stage_bake.sh` integration and SD staging

### 4.1 Bootstrap verification and manifest

After the baking CLI runs, `stage_bake.sh`:
- requires `catalog/BakedModBootstrap.g.cs` and `baking-result.json` `bootstrapSourcePath` (exit 1 with rebuild hint otherwise);
- reads the manifest's `bootstrap` record (via `python3`) and verifies each host source file exists under `catalog/`; logs `Baked bootstrap: <entryType>::<entryPoint> default_assembly=/BakedMods.dll hostSources=...`;
- keeps the AOT input list unchanged in names: `BakedMods.dll` is the first `aot-inputs/` file (role `baked-catalog`, sourceKind `baking`) and is now the bootstrap entry assembly (26,624 B instead of 17,920 B; 14 inputs / 3,525,904 B instead of 3,517,200 B);
- writes `bake.json.bootstrap`:

```json
"bootstrap": {
  "enabled": true,
  "entryType": "StardewMAPI.Nx.Baked.BakedModBootstrap",
  "entryPoint": "Main",
  "defaultAssembly": "/BakedMods.dll",
  "entrySource": "catalog/BakedModBootstrap.g.cs",
  "hostSources": ["catalog/SwitchHostPaths.cs", "catalog/SwitchPlatformHost.cs", "catalog/SwitchHostBootstrap.cs"],
  "assembly": "catalog/bin/Release/net8.0/BakedMods.dll",
  "aotInput": "aot-inputs/BakedMods.dll",
  "smapiInternal": { "dir": "smapi-internal", "hostPath": "sdmc:/switch/StardewMAPI-nx/smapi-internal", "status": "staged", "configSource": "…/SMAPI.config.json", "i18nSource": "…/i18n", "fileCount": 19, "files": [ … ] },
  "linkEnv": { "DEFAULT_ASSEMBLY": "/BakedMods.dll" }
}
```

`paths.bootstrapSource` = `catalog/BakedModBootstrap.g.cs`, `paths.smapiInternal` = `smapi-internal`; final log prints `bootstrap: entry=… default_assembly=/BakedMods.dll`, `smapi-internal: … (status=staged)`, and `next stage_link env: DEFAULT_ASSEMBLY=/BakedMods.dll`. `--no-compile` leaves `bootstrap.enabled = true` with `assembly = null`, `aotInput = null` (13 inputs; bootstrap sources are still generated) and adds a note. The `--no-bootstrap` flag is not exposed by `stage_bake.sh` (the bootstrap is mandatory for a bootable mod image).

### 4.2 SMAPI internal files (`smapi-internal/`)

What the no-JIT SMAPI reads from `InternalFilesPath` (`sdmc:/switch/StardewMAPI-nx/smapi-internal` on device):

| File | No-JIT behaviour | Source staged by `stage_bake.sh` |
|---|---|---|
| `config.json` | `SCore.ReloadSettings` (`SCore.cs:1476-1509`): if present, deserialized (`SConfig`); else `SConfig.CreateNoJitDefaults()`. Forced off regardless: `FixHarmony`, `CheckForUpdates`, `CheckForBlacklistUpdates`, `CheckContentIntegrity`, `ListenForConsoleInput`, `EnableConfigMenu`, `RewriteMods`, `ParanoidWarnings`. Optional `config.user.json` and `<Mods>/SMAPI-config.json` overlays are populated/read if present (`SCore.cs:1492-1496`). | `<smapi-dir>/SMAPI.config.json` → `config.json` (6,859 B) |
| `i18n/*.json` | `ReloadTranslations` reads `Path.Combine(Constants.InternalFilesPath, "i18n")` (`SCore.cs:2496-2506`); if empty/errors → logs `SMAPI couldn't load some core translations…` warning. | `<smapi-dir>/i18n/*.json` (16 files), fallback `<repo>/external/Switch-Smapi/upstream/SMAPI/src/SMAPI/i18n` |
| `metadata.json` | Optional via `LoadModDatabaseForNoJit` (`SCore.cs:2757-2775`): present → `toolkit.GetModDatabase`; absent → debug log + empty `ModDatabase`. | `<smapi-dir>/SMAPI.metadata.json` → `metadata.json` (46,068 B) |
| `blacklist.json` | Not read in no-JIT (`InitializeBeforeFirstAssetLoaded` blacklist/loose-file scan is in the `#else` desktop branch, `SCore.cs:454-498`); staged for completeness/SMAPI layout parity. | `<smapi-dir>/SMAPI.blacklist.json` → `blacklist.json` (1,837 B) |
| `StardewModdingAPI.crash.marker`, `StardewModdingAPI.update.marker` | `LogManager.HandleMarkerFiles` (`LogManager.cs:214-250`) checks/reads them; no-JIT does not delete them (`#if !SMAPI_NO_JIT` guards the delete/rewrite blocks). Not staged. | — |

New option `--smapi-internal-dir PATH` (env `STARDEWMAPI_NX_SMAPI_INTERNAL_DIR`): use an existing directory containing `config.json`, optional `metadata.json`/`blacklist.json`, `i18n/`. Default staging derives from the SMAPI directory (`SMAPI.*.json`, `i18n`). Staged counts/hashes are in `bake.json.bootstrap.smapiInternal.files`; status is `staged` (config + i18n), `partial`, or `missing` (warnings + note). Real run: 19 files copied (`config.json` `ae2e83af…`, `metadata.json` `0c46ee7e…`, `blacklist.json` `07e010fb…`, 16 `i18n` files).

`stage_bake.sh` copies nothing to the SD card; the packaging/payload step must copy:
1. `<bake>/smapi-internal/` → `sdmc:/switch/StardewMAPI-nx/smapi-internal/` (launcher creates `sdmc:/switch/StardewMAPI-nx`, `sdmc:/switch/StardewMAPI-nx/logs`, `sdmc:/switch/StardewMAPI-nx/home/...`; `SCore.VerifyPath` creates `Mods` and `logs`; `smapi-internal` itself is only read);
2. each baked mod's data files (`manifest.json`, `i18n/`, `assets/`/content, optional `config.json`) → its `BakedModEntry.DirectoryPath` / `bake.json.mods[].hostDirectory` (e.g. `sdmc:/switch/StardewMAPI-nx/Mods/NPCMapLocations`); the mod DLLs are AOT-compiled into the image (from `aot-inputs`) and do not need to be on the SD card for the catalog path.

### 4.3 Selecting the bootstrap as `default_assembly`

- For mod builds link with `DEFAULT_ASSEMBLY=/BakedMods.dll` (the value of `bake.json.bootstrap.defaultAssembly`): `stage_link.sh` forwards it to `src/native/Makefile`, which rewrites the template `src/native/aot_config.ini` line `default_assembly = /Stardew Valley.dll` (`Makefile:270-289`). The launcher then loads `/BakedMods.dll` from RomFS, `mono_jit_exec` calls `BakedModBootstrap.Main`.
- **Trap:** the Makefile *keeps* a staged `romfs/aot_config.ini` (from `prepare/overlay/romfs` or patch RomFS) unchanged and only applies `DEFAULT_ASSEMBLY` when generating the config from the template. The bring-up prepare overlay contains `aot_config.ini` with `default_assembly = /Stardew Valley.dll`; either remove/replace that overlay file (`default_assembly = /BakedMods.dll`) or build from a workdir without it before relying on the `DEFAULT_ASSEMBLY` env. The game-only (no-mod) NRO continues to use `/Stardew Valley.dll` and is unaffected.
- Expected flow after this: `stage_bake.sh` → `stage_aot.sh --extra-assemblies-dir <bake>/aot-inputs` → `stage_link.sh` with `DEFAULT_ASSEMBLY=/BakedMods.dll` → copy `smapi-internal/` + mod data dirs to SD.

---

## 5. Verification evidence (host Windows, 2026-12-20)

All scratch work is outside the repo under `C:\Users\DreadLord\AppData\Local\Temp\opencode\smapi-boot\` (game/mod copies and build outputs only; nothing from game/mod dirs is in the repository).

### 5.1 Tests and builds

| Command | Result |
|---|---|
| `dotnet build src\StardewMAPI.Nx.Baking\Cli\StardewMAPI.Nx.Baking.Cli.csproj -c Release` | 0 warnings / 0 errors |
| `dotnet build src\StardewMAPI.Nx.Host\StardewMAPI.Nx.Host.csproj -c Release` | 0 warnings / 0 errors (real no-JIT SMAPI) |
| `dotnet test tests\StardewMAPI.Nx.Baking.Tests\StardewMAPI.Nx.Baking.Tests.csproj -c Release` | **76 passed / 0 failed** (65 existing + 11 new bootstrap tests: `Generate_DefaultOptions_EmitBootstrapAndHostSources`, `Generate_BootstrapDisabled_KeepsCatalogOnlyLibraryOutput`, `Generate_CustomBootstrapClassNameAndProjectName_UsesConfiguredValues`, `Generate_InvalidBootstrapClassName_Fails` ×2, `Generate_BootstrapOutput_IsDeterministic`, `BuildAsync_Bootstrap_CompilesExecutableEntryPointAndRunsEmbeddedEntry`, `Host_DefaultProperties_MatchSwitchSdLayout`, `SwitchHostBootstrap_ExplicitHost_CapturesExitCodeAndReportsFailureWithoutThrowing`, `Cli_Generate_NoBootstrap_OmitsBootstrapFiles`, `Cli_Generate_BootstrapClassAndProjectName_EmitExecutableBootstrap`) |
| `dotnet test StardewMAPI-nx.sln -c Release --no-build` | **714 passed / 0 failed** across 12 projects: SwitchAssets 61, Analyzer 11, Core 98, Xnb 70, NativeStubs 70, ContentReaders 64, Patcher 25, Packaging 29, GamePatcher 104, Cli 53, Proxies 53, **Baking 76** (was 703: +11). |
| `dotnet build StardewMAPI-nx.sln -c Release` | **0 warnings / 0 errors** (65 projects). An earlier run hit a transient `MSB3027`/`MSB3021` copy lock on the unrelated `tools/mtp-tool/bin/Release/net11.0/mtp-tool.exe` (another process was launching `mtp-tool.exe`); the rerun succeeded cleanly. |

Test coverage details (`BootstrapTests.cs`):
- generated files/order, manifest `bootstrap` record, source contents (`Main`, `SwitchHostBootstrap.Run(...)`, host paths/consts, `EmbeddedEntry.Run(host, catalog)`), project `<OutputType>Exe</OutputType>` + compile items, `--no-bootstrap` (`Library`, no bootstrap files, no `bootstrap` JSON), custom class/project names (`EntryType`, `/MyHostImage.dll`), diagnostic codes, deterministic repeated writes;
- compile against extended `StubSmapi` (`Hosting/IPlatformHost`, recording `Hosting/EmbeddedEntry`): the compiled `BakedModBootstrapTest.dll` loads, `Assembly.EntryPoint.Name == "Main"` (`DeclaringType` = `BakedModBootstrap`), `Main` calls `EmbeddedEntry.Run` once with a `SwitchPlatformHost` (all seven paths, flags `false`, non-null `LogSink`) and the generated catalog (3 mods); `host.Exit(7)` → `Main` returns 7; `Exit(0)` then `Exit(1)` → 1; exception from `EmbeddedEntry.Run` → returns 1; explicit overload returns recorded code/0/1 and logs `SMAPI bootstrap failed: System.InvalidOperationException: boom` to the host sink; `SwitchHostLog.CreateWriterSink` writes lines and swallows a throwing writer; `SwitchHostPaths.ModDirectory`; CLI flags end-to-end.

### 5.2 Real NPCMapLocations 3.5.2 bake

Mod copy (`manifest.json`, `NPCMapLocations.dll`, `assets/`, `i18n/`) under `…\smapi-boot\mods\NPCMapLocations`; command:

```
dotnet src\StardewMAPI.Nx.Baking\Cli\bin\Release\net11.0\stardewmapi-nx-baking.dll generate ^
  --mods …\smapi-boot\mods --output …\smapi-boot\npcml-out ^
  --smapi-dll …\external\Switch-Smapi\upstream\SMAPI\src\SMAPI\bin\Release\StardewModdingAPI.dll ^
  --game-dir "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" --compile --json …\smapi-boot\npcml-result.json
```

Exit 0; 1 mod (`Bouhm.NPCMapLocations` → `NPCMapLocations.ModEntry`), 3 proxies, **compile 0 warnings / 0 errors**. Files in `npcml-out/`: `BakedModCatalog.g.cs` 2,476 B, `GeneratedApiProxies.g.cs` 28,158 B, `api-proxies.json` 35,278 B, `BakedModBootstrap.g.cs` 1,214 B, `SwitchHostPaths.cs` 2,833 B, `SwitchPlatformHost.cs` 5,208 B, `SwitchHostBootstrap.cs` 6,284 B, `BakedMods.csproj` 3,215 B, `baked-catalog.json` 3,344 B, `bin/Release/net8.0/BakedMods.dll` **26,624 B** (+ `BakedMods.exe` 151,552 B desktop apphost, `.pdb`, `.deps.json`, `.runtimeconfig.json`); emitted host sources are byte-identical (LF-normalized) to `src/StardewMAPI.Nx.Host/*.cs`.

PE probe (`…\smapi-boot\probe`, `System.Reflection.Metadata`):

```
FILE BakedMods.dll bytes=26624 corFlags=ILOnly entryPointToken=0x06000057
  ENTRYPOINT StardewMAPI.Nx.Baked.BakedModBootstrap::Main rva=0x393E
  REFS NPCMapLocations 3.5.2.0; SMAPI.Toolkit 4.5.2.0; SMAPI.Toolkit.CoreInterfaces 4.5.2.0; Stardew Valley 1.6.15.24356; StardewModdingAPI 4.5.2.0; System.Collections 8.0.0.0; System.Collections.Concurrent 8.0.0.0; System.Console 8.0.0.0; System.Runtime 8.0.0.0; System.Threading 8.0.0.0
  TYPES StardewMAPI.Nx.Baked.BakedModBootstrap; StardewMAPI.Nx.Baked.GeneratedBakedModCatalog; StardewMAPI.Nx.Host.HostExitState; StardewMAPI.Nx.Host.SwitchHostBootstrap; StardewMAPI.Nx.Host.SwitchHostLog; StardewMAPI.Nx.Host.SwitchHostPaths; StardewMAPI.Nx.Host.SwitchPlatformHost
```

The pre-bootstrap `npcml-bake\out\bin\Release\net8.0\BakedMods.dll` (17,920 B) has `entryPointToken=0x00000000` (`<none>`). `System.Console 8.0.0.0` is the only new reference (from the console `LogSink`).

### 5.3 `stage_bake.sh` real run

`bash scripts/stage_bake.sh --workdir …\smapi-boot\work --game-dir <copied patch game/managed> --smapi-dll <repo no-JIT SMAPI> --baking-cli <repo Release CLI> --patcher-cli <repo Release CLI> --build-harmony --clean` → **exit 0** (`bash -n` exit 0; `--version` / `--help` OK):

- 1 mod, Patcher plan 0 entries → passthrough; baking compile 0 warnings / 0 errors; `BakedMods.dll` 26,624 B SHA-256 `17fdb3a36c1935f8d72bca53a71b2b789cb936959e0a4314df824f2ae4f5d1c9`; `aot-inputs/` **14 files, 3,525,904 B** (`BakedMods.dll` first, then SMAPI core 4, dependency closure 7, `0Harmony.dll`, `NPCMapLocations.dll`); `smapi-internal/` **19 files, status `staged`**; `bake.json` validated (PowerShell `ConvertFrom-Json`), `bootstrap` fields as §4.1; final log lines include `bootstrap: entry=StardewMAPI.Nx.Baked.BakedModBootstrap::Main default_assembly=/BakedMods.dll`, `smapi-internal: … (status=staged)`, `next stage_aot: --extra-assemblies-dir …/aot-inputs`, `next stage_link env: DEFAULT_ASSEMBLY=/BakedMods.dll`.
- `aot-inputs\BakedMods.dll` PE probe: `entryPointToken=0x06000057`, `BakedModBootstrap::Main`.
- `--no-compile` run (provided empty patch plan, separate `--output-dir …/bake-nocompile --clean`): exit 0, 13 inputs (3,499,280 B), `bootstrap.enabled=true`, `assembly=null`, `aotInput=null`, `defaultAssembly=/BakedMods.dll`.
- `--dry-run`: prints the bootstrap/default_assembly/smapi-internal plan, writes nothing.

### 5.4 ILLink and AOT of the bootstrap module

- **ILLink** (toolchain container `stardewmapi-nx-toolchain:20260219-rel3`, scratch `/exp`: 14 game roots + 14 extras incl. new `BakedMods.dll`, same flags as `stage_aot.sh` with extras: `--trim-mode link --disable-opt ipconstprop`, `-a` per assembly): **exit 0, 105 DLLs, 21,957,120 B** (+9,216 B vs the previous 21,947,904 B), **341 warnings / 0 errors** (same warning count). Trimmed `BakedMods.dll` 26,624 B, **entry point preserved**: `entryPointToken=0x06000061 → StardewMAPI.Nx.Baked.BakedModBootstrap::Main` (`rva=0x3A42`), all `StardewMAPI.Nx.Host.*` types present; references retargeted by ILLink to `System.Private.CoreLib 9.0.0.0`, `System.Console 9.0.0.0`, `System.Collections.Concurrent 9.0.0.0` plus mod/SMAPI/toolkit/game refs.
- **AOT** (`mono-aot-cross --aot=full,static,direct-icalls,direct-pinvoke,ntrampolines=65536`, same `--path`s as `stage_aot.sh`) of the trimmed `BakedMods.dll`: **exit 0, `Compiled: 2765/2765`** (was 2,702/2,702), object **4,308,136 B** (was 4,229,112 B, +79,024 B), ELF `.text` section **0x115c18 = 1,138,712 B** (was 1,116,088 B, **+22,624 B**), `mono_aot_module_BakedMods_info` linked symbol emitted.

---

## 6. Files changed

| Area | Files |
|---|---|
| New host project | `src/StardewMAPI.Nx.Host/{StardewMAPI.Nx.Host.csproj, SwitchHostPaths.cs, SwitchPlatformHost.cs, SwitchHostBootstrap.cs}` |
| Baking | `src/StardewMAPI.Nx.Baking/{StardewMAPI.Nx.Baking.csproj, BakingOptions.cs, BakingResult.cs, BakedCatalogManifest.cs, BakedCatalogProjectBuilder.cs, BakedCatalogBuilder.cs, BakedModCatalogGenerator.cs, Cli/Program.cs}`, new `Internal/BootstrapIntegration.cs` |
| Scripts | `scripts/stage_bake.sh` (bootstrap verify/manifest, `default_assembly` logging/notes, `--smapi-internal-dir`, `smapi-internal/` staging, dry-run/help/header) |
| Tests | `tests/StardewMAPI.Nx.Baking.Tests/{Fixtures/StubSmapi/Contract.cs, BootstrapTests.cs (new), GeneratorTests.cs, HarmonyPlanTests.cs, ApiProxyTests.cs, CompileAndRunTests.cs, CliTests.cs}` (file-list/count expectations updated for the bootstrap output) |
| Docs | this file (new), `docs/research/mod-bake-stage.md` (integration status), `docs/research/smapi-nojit-implementation.md` (integration status) |

Not modified: `src/native/*`, `.sln`, READMEs, `ARCHITECTURE.md`, plan, `external/Switch-Smapi` (read-only @ `c3eaa12`), other `src/`/`tests/` projects, `stage_aot.sh`/`stage_link.sh`/`stage_patch.sh`.

---

## 7. Remaining gaps / not verified

1. **No linking extras NRO (CALL26 `.text` budget).** The extras module set is still 105 trimmed DLLs; AOT `.text` estimate becomes 149,034,568 + 22,624 = **149,057,192 B** (ELF `.text` ~159.8 MB), still ~26 MB beyond the ±128 MiB `R_AARCH64_CALL26` reach documented in `mod-bake-stage.md` §5.1. The parallel minimal-set/linker-layout work (see `docs/research/mod-bake-stage.md` / in-progress `mod-link` scratch) had no linkable configuration at the time of writing; no full extras AOT/link run was repeated here to avoid duplicating it. The bootstrap adds only +22,624 B `.text` / +9,216 B trimmed, so it does not change the link-budget verdict. Full `stage_aot.sh`/`stage_link.sh`/boot with the bootstrap is **not verified**.
2. **In-game/mono-nx behaviour untested.** `EmbeddedEntry.Run` → `SCore.RunEmbedded` → `SGameRunner.Run` has never executed under mono-nx/Switch/NeXium. Key unknowns: AOT/trim metadata for `Activator.CreateInstance(NPCMapLocations.ModEntry)` and mod reflection/Json.NET; `HarmonyRuntimeIntegration.ConfigureBridge` finding `0Harmony` via `Type.GetType("HarmonyLib.HarmonyRuntimeBridge, 0Harmony")`/`AppDomain.GetAssemblies()` under AOT; `Console.Out` output on the launcher's redirected stdout (sink swallows failures, SMAPI file log still written); `SCore.RunInteractively`'s `AppDomain.CurrentDomain.UnhandledException` handler; `SGameRunner` construction under the AOT game assembly.
3. **`sdmc:` path semantics on mono-nx.** The host uses `sdmc:/switch/StardewMAPI-nx/...` host paths (per the fork's `PlatformHostSettings` defaults, Baking's `HostModsPath` default, `BakedModEntry.DirectoryPath`, and the task brief). The launcher notes that .NET Unix `Path.GetFullPath` treats `sdmc:/...` as a relative path (first character is not `/`) (`main.c:36-43`). SMAPI calls `Directory.Exists/CreateDirectory/File.Exists` on `ModsPath`/`LogDir`/`InternalFilesPath`/`DataPath`/`SavesPath` (`VerifyPath`, `ReloadSettings`, `HandleMarkerFiles`, `DataHelper`, log file manager) — whether mono-nx's `System.IO` normalizes/opens `sdmc:/switch/StardewMAPI-nx/...` correctly (newlib `devoptab` vs `Path.GetFullPath` prefixing cwd `sdmc:/switch/StardewMAPI-nx`) is unverified. If it fails, the fallback is POSIX-rooted `/switch/StardewMAPI-nx/...` for both `SwitchHostPaths` and `BakingOptions.HostModsPath` (newlib resolves device-less rooted paths on the cwd device `sdmc:`, as `HOME=/switch/StardewMAPI-nx/home` already does); that would require a coordinated change in Baking catalog `DirectoryPath` values.
4. **SD card payload not produced by this stage.** `smapi-internal/` (19 files) must be copied to `sdmc:/switch/StardewMAPI-nx/smapi-internal/`; mod data directories (`manifest.json`, `i18n/`, `assets/`, config/data — e.g. NPCMapLocations `assets/{buildings.png,data.json}`, `i18n/*.json`) must be copied to `sdmc:/switch/StardewMAPI-nx/Mods/<folder>` (see `bake.json.mods[].hostDirectory`). Content packs have `ModType: null` but also need their data files staged. If `config.json` is absent SMAPI falls back to `SConfig.CreateNoJitDefaults()`; if `i18n/` is absent SMAPI logs a core-translation warning.
5. **`default_assembly` overlay trap.** A staged `romfs/aot_config.ini` from `prepare/overlay/romfs` (with `default_assembly = /Stardew Valley.dll`) is kept by `src/native/Makefile` and ignores `DEFAULT_ASSEMBLY`; mod builds must remove/replace that overlay or edit its `default_assembly` to `/BakedMods.dll` (see §4.3). `stage_bake.sh` only records/logs the required value (`bake.json.bootstrap.defaultAssembly` / `linkEnv.DEFAULT_ASSEMBLY`).
6. **Host project in the solution / CI artifact dependency.** `src/StardewMAPI.Nx.Host/StardewMAPI.Nx.Host.csproj` is not in `StardewMAPI-nx.sln` (another coordinator owns `.sln`) and requires the external no-JIT SMAPI build output at `SmapiAssemblyPath` (default `external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll`, not tracked in the submodule). `tests/StardewMAPI.Nx.Baking.Tests` does not reference the Host project; it compiles the same embedded sources against `Fixtures/StubSmapi` instead, so solution tests do not need the real SMAPI DLL.
7. **`--no-compile` bootstrap.** With `--no-compile`, sources exist but `BakedMods.dll` is absent from `aot-inputs/`; a link with `DEFAULT_ASSEMBLY=/BakedMods.dll` would then fail to load the assembly until compiled.
8. **`0Harmony` bridge / runtime patch diagnostics** and `HarmonyPatchStatus` behaviour are exercised only by the fork's host probes (`harmony-stub-facade.md`), not on device; `0Harmony.dll` remains an `aot-inputs` extra (74,752 B).
