# Release bundle (`dist/StardewMAPI.nx.Builder.exe`)

Status: **implemented 2026-12-25.** Build script: `scripts/build_release.ps1`; GUI bootstrap:
`src/StardewMAPI.Nx.Gui/App.xaml.cs` + `src/StardewMAPI.Nx.Gui.Core/EmbeddedRuntime.cs` +
`CliLocator.ResolveInvocation` in `CliDiscovery.cs`; CLI fallback for bundled link inputs in
`BuildOrchestrator.CreatePlan`.

## What the single exe contains

`StardewMAPI.nx.Builder.exe` is the WPF Builder GUI published self-contained for `win-x64` with
one embedded zip resource, `StardewMAPI.Nx.release-payload.zip`, whose entries form a repo-like
runtime tree:

| Payload path | Source | Used by |
| --- | --- | --- |
| `bin/stardewmapi-nx.exe` | self-contained single-file publish of `src/StardewMAPI.Nx.Cli` (includes Windows automatic provisioning, `provision`/`setup`) | GUI "Run preflight" provisioning, build launch, capability probe, mods scan (`CliLocator` finds it when no CLI DLL exists and runs it directly instead of `dotnet <dll>`) |
| `scripts/**` | repo `scripts/` (stage scripts, `common.sh`, Python helpers, `aot-trim/`, `docker/`, `nsp/` incl. icon + `npdm.json`; no `__pycache__`) | CLI stage wrappers invoke `scripts/stage_*.sh` via bash; `stage_nsp.sh`/`stage_package.sh` read `scripts/nsp/*` and `scripts/aot-trim/*` |
| `src/StardewMAPI.Nx.GamePatcher/Cli/bin/Release`, `.../Patcher/Cli/bin/Release`, `.../NativeStubs/Cli/bin/Release`, `.../Baking/Cli/bin/Release`, `.../ContentReaders/Cli/bin/Release`, `.../SaveSerialization/Cli/bin/Release` | solution Release build outputs (full `net11.0` folders) | `BuildOrchestrator.ResolveTools`, stage scripts, GUI preflight (`CheckBuildTools`) |
| `src/StardewMAPI.Nx.ModContent/bin/Release/net8.0` | solution Release build | `stage_bake.sh` (managed PNG decode helper) |
| `src/StardewMAPI.Nx.Xnb/Cli/bin/Release`, `src/StardewMAPI.Nx.TranspilerHost/bin/Release/net8.0`, `src/StardewMAPI.Nx.JitShim/bin/Release/net8.0` | solution Release build (optional; copied when present) | `stage_package.sh` / `stage_nsp.sh` (XNB LZ4), `stage_patch.sh` / `stage_bake.sh` (offline transpilers, JIT shim) |
| `src/native/**` | repo `src/native/` (launcher C sources, Makefile, ld scripts) | `stage_link.sh` (`NATIVE_DIR` default) |
| `native/monogame-compat/out/MonoGame.Framework.dll` | gitignored build output (`native/monogame-compat/build.sh`) | `BuildOrchestrator.ResolveMonogameDll`, `stage_patch.sh`, GUI preflight |
| `native/monogame-compat/effects/**` | repo (optional) | `stage_package.sh` / `stage_nsp.sh` effect overlay |
| `external/Switch-Smapi/**` | tracked source snapshot of the submodule (README, `upstream/README.md`, `upstream/SMAPI` sources, `src/`), plus built `upstream/SMAPI/src/SMAPI/bin/Release/**` (no-JIT `StardewModdingAPI.dll` + dependencies + `i18n`), `upstream/SMAPI/src/0Harmony/bin/Release/**`, `upstream/SMAPI/build/0Harmony.dll`, and optional `sdk/` or `src/{managed,compat}/**/bin/Release/netstandard2.0` when they exist | `BuildOrchestrator.ResolveSmapi`, `stage_bake.sh` (SMAPI dir, i18n, Harmony facade), `stage_patch.sh` (SMAPI probe), switch-smapi plugin validation (`build`/`plan`) |
| `inputs/**` | `-InputsDir` (default: dev-machine `build-final\inputs`, else `<repo>\inputs`) | `stage_link.sh` via `MGRUNTIME_LIB_DIR`, `MGRUNTIME_INCLUDE_DIR`, `VULKAN_LIB_DIR`, `VULKAN_HEADERS_DIR`, `EXTRA_SOURCES`; also `stage_aot.sh` (mgruntime headers) |
| `assets/**` | repo `assets/` when present | `stage_prepare.sh` default overlay (`assets/switch`) |

`inputs/` is also the fallback for the CLI `build` option: when `--inputs-dir` is empty and
`<repoRoot>/inputs` exists, the plan uses `<repoRoot>/inputs` (Docker mounts it as `/inputs:ro`).

## How to build

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build_release.ps1
# optional: -InputsDir <dir>  -OutDir <dir>
```

The script (PowerShell 5.1 compatible, ASCII only):

1. `dotnet build StardewMAPI-nx.sln -c Release`.
2. Publishes the CLI: `dotnet publish src/StardewMAPI.Nx.Cli/StardewMAPI.Nx.Cli.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:NoWarn=IL3000`.
   (`IL3000` is suppressed because the Patcher library reads `Assembly.Location` with
   empty-string fallbacks; the pipeline itself runs the Patcher/Baking DLLs through `dotnet`.)
3. Assembles the payload in a temp directory from the worktree. SMAPI no-JIT build outputs and
   the Switch-Smapi source snapshot are taken from `external/Switch-Smapi` when present; on this
   dev machine they fall back to `C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\external\Switch-Smapi`
   with a warning (smoke-test path only).
4. Zips the payload (`System.IO.Compression.ZipFile`, optimal).
5. Publishes the GUI with the zip embedded as `StardewMAPI.Nx.release-payload.zip` (conditional
   `EmbeddedResource` in `StardewMAPI.Nx.Gui.csproj` via `-p:StardewMapiEmbeddedPayload=<zip>`),
   self-contained `win-x64`, single file, and removes any extra files from the output folder.
6. Verifies the bundle headlessly: `StardewMAPI.nx.Builder.exe --extract-runtime <temp dir>` must
   exit 0 and produce a cache dir with `.extracted` and `bin\stardewmapi-nx.exe`.
7. Prints the exe path, size and SHA-256.

Measured on 2026-12-25 (dev machine, inputs from `build-final\inputs`):

| Item | Value |
| --- | --- |
| Payload zip | 120.2 MB (includes the updated plain CLI with Windows provisioning) |
| `dist/StardewMAPI.nx.Builder.exe` | 193,806,006 bytes (184.8 MB) |
| SHA-256 | `1def135c42704c2511d3fd4a5dec5cbe6a9b05393a3287366ba1b20f258c88df` |

(Earlier build before the GUI/provisioning round: payload zip 121.5 MB, exe 195,086,703 bytes,
SHA-256 `8293e2081e22d857c47ff87f0124bb5da69fbb142dde6e387fd86502bafd488b`.)

The exe hash changes between local builds even with unchanged sources: the payload zip stores file
timestamps, so each rebuild embeds a slightly different zip. Use the hash printed by the script
for a given artifact.

### WPF single-file note (.NET 11)

Publishing the GUI with the usual in-memory single-file settings (`PublishSingleFile` +
`IncludeNativeLibrariesForSelfExtract`) crashes at startup on .NET 11.0.101 with
`BadImageFormatException: DirectWriteForwarder.dll` when `System.Windows.Application` is
initialized: in the .NET 11 WindowsDesktop runtime pack `DirectWriteForwarder.dll` is listed as a
managed asset and gets bundled, but it is a mixed-mode assembly and cannot load from the bundle.
The same minimal WPF app works on net8.0/net10.0 with the usual settings. The release script
therefore publishes the GUI with `-p:IncludeAllContentForSelfExtract=true` (the SDK's
extract-all-on-startup single-file mode; warning `NETSDK1244` is suppressed with
`NoWarn`). The output is still one exe; the .NET runtime files are extracted to
`%TEMP%\.net\StardewMAPI.nx.Builder\<bundle hash>` on first start. Revisit when .NET 11 WPF
supports in-memory single-file again.

## Runtime bootstrap in the GUI

- `EmbeddedRuntime.EnsureExtracted(Stream? payload, string cacheRoot, Action<string>? log)`
  computes the payload SHA-256, extracts the zip to a temp sibling directory, writes the
  `.extracted` marker and renames the directory to `<cacheRoot>\<first 12 hex chars of hash>`.
  An existing directory with the marker is reused; a directory without the marker is replaced.
  Zip entries that would escape the target (absolute paths, `..` segments, `\` variants) are
  rejected with `InvalidDataException` and the temp directory is removed.
- `App.OnStartup` (before settings/theme/main window): when the assembly embeds
  `StardewMAPI.Nx.release-payload.zip`, it extracts into
  `%LOCALAPPDATA%\StardewMAPI-nx\runtime` and sets `STARDEWMAPI_NX_ROOT` to the extracted
  directory. The build log shows the extraction/reuse line on startup. A valid configured
  `RepoRoot` setting still wins (the GUI falls back to the environment root when the setting is
  empty or not a checkout). Development builds without the embedded payload are unchanged.
- `--extract-runtime <dir>` is a hidden startup argument: extract the payload into `<dir>` and
  exit without showing a window (`0` ok, `1` extraction error, `2` missing directory argument).
  The extracted runtime is `<dir>\<hash12>\`.
- `CliLocator.ResolveInvocation(cliPath)` returns `CliInvocation(FileName, PrefixArguments)`:
  a `.dll` path runs as `dotnet <path>`; anything else (Windows `.exe`, or the extensionless
  Linux/macOS `bin/stardewmapi-nx`) is run directly (`PrefixArguments` empty).
  `ProbeCapabilities`, `ModScanner.ScanWithCli` and `MainWindow.StartBuildAsync` use it, so the
  bundled `bin\stardewmapi-nx.exe` (or a configured binary under Advanced) works without a
  `dotnet` CLI host; a configured `.dll` and all repo-build layouts keep the old `dotnet <dll>`
  behaviour. `FindCliDll` falls back to `<repoRoot>\bin\stardewmapi-nx.exe` (and
  `<repoRoot>/bin/stardewmapi-nx` on Linux/macOS) when no CLI DLL exists; preflight reports it
  as `repo bin exe`.

## Automatic provisioning from the WPF GUI

Both GUIs share the provisioning rules in `Gui.Core/Provisioning.cs`
(`ProvisioningPolicy.PlanManualPreflight`, `ProvisioningPolicy.ApplyAutoProvisionEnvironment`,
`ProvisionedTools.Discover/ApplyToProcess`) and the tool layout resolver
`Gui.Core/UserDataPaths.cs` (`%LOCALAPPDATA%\StardewMAPI-nx` on Windows).

- **Run preflight** (`BtnPreflight_Click` → `MainWindow.RunPreflightLoopAsync` with
  `logDetails: true`) first runs the CLI `provision --no-color` command and streams every
  `provision:` line into the build log, then runs `PreflightChecker.Check`. Lines state what is
  missing (`provision: missing: ...`), that it will be downloaded and configured automatically,
  the portable install directory ("delete it to undo"), the source URL + checksum, download
  progress, checksum verification and install/configured locations. Skipped (logged) when
  `STARDEWMAPI_NX_NO_PROVISION=1` or when no CLI is found. After provisioning finishes,
  `ProvisionedTools.ApplyToProcess(<data>/tools)` prepends the provisioned tool dirs to this
  process's `PATH` and sets `DOTNET_ROOT`/`DOTNET`/`STARDEWMAPI_NX_DOTNET`/`STARDEWMAPI_NX_PYTHON`/
  `DOCKER`, so the immediately following preflight rows see the installed tools (the CLI child
  cannot change its parent's environment). The initial quiet preflight and debounced refreshes
  during typing never provision; they stay read-only.
- **Build** (`StartBuildAsync`) adds `STARDEWMAPI_NX_PROVISION=1` to the child environment
  (`ProvisioningPolicy.ApplyAutoProvisionEnvironment`) unless the user already set that variable,
  because the bundled plain CLI has no embedded payload of its own and would otherwise skip the
  CLI auto-provision hook. The log prints a `note:` before the build explaining that missing host
  tools are downloaded and configured automatically; the CLI then prints its `provision:` lines
  (including `[image]` lines for the toolchain image build) before the first stage. The CLI still
  honours `STARDEWMAPI_NX_NO_PROVISION=1` first.
- **Windows provisioning in the CLI** (`ToolProvisioner` Windows branch in
  `WindowsProvisioning.cs`, `ProvisionPlanner` Windows branches, pinned entries in
  `ProvisionCatalog`): portable .NET SDK 11.0.101 zip
  (`dotnet-sdk-11.0.101-win-x64.zip`, SHA-512 pinned) to
  `%LOCALAPPDATA%\StardewMAPI-nx\tools\dotnet\11.0.101`; portable Python 3.12.16
  (python-build-standalone `x86_64-pc-windows-msvc-install_only.tar.gz`, SHA-256 pinned) to
  `tools\python\3.12.16\python` with a `python3.exe` copy so Git Bash stage scripts find
  `python3`; when `docker` is missing, the official Docker Desktop installer is downloaded to
  `%LOCALAPPDATA%\StardewMAPI-nx\downloads\Docker Desktop Installer.exe` (SHA-256 logged after
  download) and installed with `install --quiet --accept-license`; without administrator rights
  the installer step logs manual instructions (run the installer as administrator, start Docker
  Desktop, re-run `provision`) and exits 3, and the toolchain image step is skipped until Docker
  is reachable. With Docker ready, `scripts/docker/build_release_sdk_image.sh` runs under Git
  Bash (`bash` must be on PATH; otherwise the provisioner logs how to install Git for Windows).
  Tools installed under `tools\` never need admin rights and can be deleted to undo.
- `provision --dry-run` prints the exact plan lines without downloading/installing; on the
  Windows dev host it reported bash, .NET SDK 11.0.101, Python 3 and Docker + the toolchain image
  as present and "nothing to do".

## Prerequisites for end users

The exe bundles the GUI, the CLI and the managed/pipeline inputs, not the build host tools:

- Windows 10/11 x64.
- **Git Bash** (or WSL `bash`) on `PATH`: host stages are bash scripts, and the toolchain image
  build runs `bash scripts/docker/build_release_sdk_image.sh`. This is the one host tool the
  provisioner cannot install automatically (it logs how to install Git for Windows).
- **Docker Desktop** (Linux containers) with the toolchain image
  `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` built (`bash scripts/docker/build_release_sdk_image.sh`,
  see `scripts/docker/`); the `aot`, `link` and `nsp` stages run inside that image. When Docker is
  missing, `provision` (run by **Run preflight** / **Build**) downloads the official installer to
  `%LOCALAPPDATA%\StardewMAPI-nx\downloads\Docker Desktop Installer.exe` and attempts
  `install --quiet --accept-license`; if that needs admin rights it logs the installer path and
  manual steps instead. When Docker is running and the image is missing, it builds the image.
- **Python 3** and **.NET 11 runtime/SDK**: host stages are bash scripts plus Python helpers
  (`mod_scan.py`, `pe_debug_restore.py`, `refresh_content_hashes.py`) and execute the
  Patcher/Baking/GamePatcher/... tool DLLs via `dotnet`; the GUI preflight checks for
  `Microsoft.NETCore.App 11.x`. If missing, `provision` downloads a portable Python 3.12.16 and
  .NET SDK 11.0.101 into `%LOCALAPPDATA%\StardewMAPI-nx\tools\` (delete the directory to undo;
  the DLLs are found via `STARDEWMAPI_NX_DOTNET`/`DOTNET_ROOT`/`STARDEWMAPI_NX_PYTHON` and PATH
  for the CLI's children). The .NET 8 runtime is optional and only enables the offline transpiler
  host (`src/StardewMAPI.Nx.TranspilerHost`); without it transpilers are disabled with a warning.
- Stardew Valley PC install, mods folder, and `prod.keys` for NSP output (never bundled).
- For a real prepare stage: a Switch assets overlay at `assets\switch` (inside the extracted
  runtime or via `STARDEWMAPI_NX_OVERLAY_DIR`), unless the working directory already has
  `build\prepare\prepare.json`. The GUI does not pass `--allow-missing-overlay`; the release
  script copies the worktree `assets/` directory when it exists.

## Known limits

- **Windows provisioning needs admin rights for Docker Desktop only.** Portable .NET SDK
  11.0.101 (zip, SHA-512 pinned) and Python 3.12.16 (python-build-standalone, SHA-256 pinned)
  install per-user under `%LOCALAPPDATA%\StardewMAPI-nx\tools` without elevation. The Docker
  Desktop installer is downloaded to `%LOCALAPPDATA%\StardewMAPI-nx\downloads\Docker Desktop
  Installer.exe` (no upstream checksum; SHA-256 is computed and logged) and its silent install
  `install --quiet --accept-license` needs administrator approval: without it the installer
  fails, the provisioner logs the exact installer path plus manual instructions ("run as
  administrator, start Docker Desktop, re-run provision") and exits 3, and the toolchain image
  step stays pending until Docker is reachable. Even after a successful install Docker Desktop
  usually has to be started (sometimes after a sign-out/reboot). The toolchain image build runs
  through Git Bash (`bash` on PATH) with `scripts/docker/build_release_sdk_image.sh`. These
  Windows install/download paths were covered by pure planner tests, zip-archive install tests
  with a fake downloader and Docker installer download/log tests, but not by a real download or
  elevated install on the dev host (where `provision --dry-run` reported bash, .NET 11, Python 3,
  Docker and the toolchain image as already present).
- **Switch-Smapi managed SDK artifacts.** `stardewmapi-nx build` validates the embedded
  switch-smapi plugin. The payload always carries the upstream SMAPI source snapshot and
  `0Harmony.dll`, but `SwitchSMAPI.dll`, the netstandard2.0 compat `StardewModdingAPI.dll`,
  `SMAPI.Toolkit.CoreInterfaces.dll`, `Newtonsoft.Json.dll` and `Microsoft.CSharp.dll` are only
  present if the developer built `external/Switch-Smapi/src/managed/SwitchSMAPI.sln` (needs game
  reference assemblies) and the script could copy them (`sdk/` or `bin/Release/netstandard2.0`).
  Without them the plugin reports `DEGRADED` and `build` / `plan` print
  `SWITCH_SMAPI_ARTIFACT_MISSING` warnings, but the plan still succeeds and the stage scripts
  use the no-JIT SMAPI build outputs directly.
- **`doctor` is developer-oriented.** In the extracted runtime it reports OK for the repo root,
  stage scripts, NSP files, Docker/image and .NET, but `Switch-Smapi source files` fails (the
  tracked snapshot is included, yet doctor's list also expects generated/build files and the
  native test NROs / `mtp-tool` stay skipped). `build` does not use `doctor`.
- **CI workflow template.** `.github/workflows/release.yml` checks out submodules, installs
  .NET 11, runs `scripts/build_release.ps1` and uploads the exe (attaching it to the release
  for `v*` tags). A stock hosted runner has neither the no-JIT SMAPI build outputs nor the
  `inputs/` payload, so the script stops with a clear error unless those are provided on the
  runner (self-hosted runner or preparatory steps); the dev-machine fallback paths only exist
  on the author's machine.
- **No code signing.** The exe is unsigned; Windows SmartScreen may warn on first download.
- **First start cost.** The extract-all .NET 11 single-file host unpacks the WPF runtime on
  first launch and the GUI extracts the ~120 MB payload zip into
  `%LOCALAPPDATA%\StardewMAPI-nx\runtime\<hash12>` (reused afterwards; old hash directories are
  not cleaned up automatically).
- **Overlay and keys** are user-supplied; nothing game-derived or secret is embedded.

## Verification performed (2026-12-25)

- `dotnet build StardewMAPI-nx.sln -c Release` and `dotnet test StardewMAPI-nx.sln -c Release --no-build`:
  0 warnings, all 15 test projects pass (includes new `ReleaseBundleTests` for
  `EmbeddedRuntime` extraction/reuse/traversal rejection and `CliLocator` exe invocation,
  bundled exe discovery, preflight and mods scan).
- `scripts/build_release.ps1`: exit 0, payload zip 121.5 MB, exe 186.0 MB (hash above),
  headless `--extract-runtime` exit 0, extracted tree has `bin\stardewmapi-nx.exe`, `scripts`,
  tool DLLs, `src/native`, MonoGame compat DLL, SMAPI `bin/Release` + 0Harmony, `inputs/{mgruntime,turbo,vulkan-headers}`.
- Extracted runtime with `STARDEWMAPI_NX_ROOT=<extracted>`: `stardewmapi-nx.exe --help`,
  `version` and `build --help` exit 0; `doctor` recognizes the payload root (14 ok / 3 warn /
  1 fail as described above); `build --game-dir <Steam Stardew Valley> --allow-missing-overlay --dry-run`
  exits 0 with the switch-smapi plugin `DEGRADED` and all stages planned against `/repo`,
  `/inputs` and the payload tool DLLs.
- Launching `dist\StardewMAPI.nx.Builder.exe` normally opened the window (“StardewMAPI-nx
  Builder”) and extracted the payload into `%LOCALAPPDATA%\StardewMAPI-nx\runtime\<hash12>`.
- Re-verified after adding Windows provisioning and the shared GUI provisioning policy
  (2026-12-25, Windows host): `dotnet build StardewMAPI-nx.sln -c Release` 0 warnings / 0 errors;
  all test projects green (`Gui.Core.Tests` 237 incl. `ProvisioningPolicy` skip/enable decisions,
  `ProvisionedTools` discovery for Unix/Windows layouts, `CliDispatch`, `UserDataPaths` and the
  Avalonia csproj guard; `Cli.Tests` 214 incl. `WindowsReleaseProvisioningTests` for the Windows
  plan/log lines, `.zip` .NET SDK archive install, Docker Desktop installer download + SHA-256
  logging, reuses and plan execution); `provision --dry-run` on the Windows host reported bash,
  .NET SDK 11.0.101, Python 3, Docker and the toolchain image as present ("nothing to do");
  `scripts/build_release.ps1` exit 0 with the updated CLI in `payload\bin\stardewmapi-nx.exe`:
  payload zip 120.2 MB, `dist\StardewMAPI.nx.Builder.exe` 193,806,006 bytes (184.8 MB), SHA-256
  `1def135c42704c2511d3fd4a5dec5cbe6a9b05393a3287366ba1b20f258c88df`; headless
  `--extract-runtime` exit 0 and the extracted tree contains `bin\stardewmapi-nx.exe` plus the
  stage scripts/tool DLLs/SMAPI/MonoGame/inputs as before. The script now publishes the WPF GUI
  into a temp stage and copies only the exe into `dist\`, so it no longer deletes the Linux/macOS
  bundles from `dist\`. The WPF window was not re-opened interactively in this round; its
  "Run preflight runs CLI provision first, then refreshes preflight" and "Build sets
  STARDEWMAPI_NX_PROVISION=1" paths were verified by the shared Gui.Core tests and by the
  extracted CLI's `provision --dry-run`/`version`/`build --help` runs.
