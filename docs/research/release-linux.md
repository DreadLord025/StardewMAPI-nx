# Linux release bundle (`dist/stardewmapi-nx-linux-<rid>`)

Status: **implemented 2026-12-25; cross-platform GUI updated 2026-12-25.** Build script:
`scripts/build_release_linux.sh`; cross-platform GUI: `src/StardewMAPI.Nx.Gui.Avalonia` (Avalonia
11, plain `net11.0`) sharing `src/StardewMAPI.Nx.Gui.Core`; argument dispatch:
`Gui.Core/CliDispatch.cs` + `Gui.Avalonia/Program.cs`; payload bootstrap:
`Gui.Core/EmbeddedRuntime.cs` + `UserDataPaths.cs` (and the CLI's `RuntimeBootstrap.cs` /
`EmbeddedRuntime.cs` / `UserDataPaths.cs` for direct CLI releases); automatic provisioning:
`ProvisionPlanner.cs` (pure planner/catalog) + `ToolProvisioner.cs` (Linux/macOS)
+ `WindowsProvisioning.cs` (Windows) + `SafeTarExtractor.cs`; provisioning from the GUI:
`Gui.Core/Provisioning.cs` (`ProvisioningPolicy`, `ProvisionedTools`).

## What the single binary contains

`stardewmapi-nx-linux-<rid>` is `src/StardewMAPI.Nx.Gui.Avalonia` published self-contained
single-file for `linux-x64` (or `linux-arm64`) with one embedded zip resource,
`StardewMAPI.Nx.release-payload.zip`, whose entries form the same repo-like runtime tree as the
Windows GUI bundle (`docs/research/release-bundle.md`). With no arguments the binary opens the
Avalonia Builder GUI; with CLI arguments it delegates to the plain CLI binary bundled in the
payload under `bin/`:

| Payload path | Source | Used by |
| --- | --- | --- |
| `bin/stardewmapi-nx` | plain self-contained single-file publish of `src/StardewMAPI.Nx.Cli` for the same RID (no embedded payload; arch-specific, so each RID gets its own payload zip) | GUI CLI dispatch (`Program.RunCliAsync`), CLI `provision`/`doctor`/`build`, capability probe, mods scan (`CliLocator.FindCliDll` fallback, `repo bin exe`) |
| `scripts/**` | repo `scripts/` (stage scripts, `common.sh`, Python helpers, `aot-trim/`, `docker/`, `nsp/`; no `__pycache__`) | CLI stage wrappers, `provision` image build (`scripts/docker/build_release_sdk_image.sh`) |
| `src/StardewMAPI.Nx.{GamePatcher,Patcher,NativeStubs,Baking,ContentReaders,SaveSerialization}/Cli/bin/Release/**` | solution Release build outputs | `BuildOrchestrator.ResolveTools`, stage scripts |
| `src/StardewMAPI.Nx.ModContent/bin/Release/net8.0/**` | solution Release build | `stage_bake.sh` (managed PNG decode helper) |
| `src/StardewMAPI.Nx.Xnb/Cli/bin/Release/**`, `src/StardewMAPI.Nx.TranspilerHost/bin/Release/net8.0/**`, `src/StardewMAPI.Nx.JitShim/bin/Release/net8.0/**` | solution Release build (optional, copied when present) | `stage_package.sh` / `stage_nsp.sh` (XNB LZ4), `stage_patch.sh` / `stage_bake.sh` (offline transpilers, JIT shim) |
| `src/native/**` | repo `src/native/` | `stage_link.sh` (`NATIVE_DIR` default) |
| `native/monogame-compat/out/MonoGame.Framework.dll` (+ `.sha256`) | gitignored build output | `BuildOrchestrator.ResolveMonogameDll`, `stage_patch.sh` |
| `native/monogame-compat/effects/**` | repo (optional) | `stage_package.sh` / `stage_nsp.sh` effect overlay |
| `external/Switch-Smapi/**` | tracked source snapshot of the submodule + no-JIT SMAPI build outputs (`upstream/SMAPI/src/SMAPI/bin/Release`, `upstream/SMAPI/src/0Harmony/bin/Release`, `upstream/SMAPI/build/0Harmony.dll|.xml`), plus `sdk/` or `src/{managed,compat}/**/bin/Release/netstandard2.0` when present | `BuildOrchestrator.ResolveSmapi`, `stage_bake.sh`, `stage_patch.sh`, switch-smapi plugin validation |
| `inputs/**` | `--inputs-dir` / `$INPUTS_DIR`, else `<repo>/inputs`, else `<repo>/../build-final/inputs` | `stage_link.sh` hooks, `stage_aot.sh`; also CLI `build` fallback (`<repoRoot>/inputs`) |
| `assets/**` | repo `assets/` when present | `stage_prepare.sh` default overlay (`assets/switch`) |

Each RID gets its own payload zip because `bin/stardewmapi-nx` is a native apphost for that RID
(the zip is built inside the per-RID loop after publishing that RID's plain CLI).

## How to build

```bash
bash scripts/build_release_linux.sh
# optional: --rids "linux-x64 linux-arm64" --inputs-dir <dir> --out-dir <dir>
#           --switch-smapi-dir <dir> --switch-smapi-artifact-dir <dir>
```

The script (bash, ASCII only, executable) is portable between Linux and Git Bash on Windows:

1. `dotnet build StardewMAPI-nx.sln -c Release`.
2. Assembles the payload in a temp directory from this checkout. Required inputs:
   - `native/monogame-compat/out/MonoGame.Framework.dll` (build `native/monogame-compat` first);
   - `external/Switch-Smapi` with the no-JIT SMAPI build outputs (Git submodule +
     `-p:SMAPI_NO_JIT=true` build). An override is available through
     `--switch-smapi-dir`/`SWITCH_SMAPI_DIR` and `--switch-smapi-artifact-dir`/`SWITCH_SMAPI_ARTIFACT_DIR`;
     there is **no** machine-specific fallback path. When the checkout is not its own git repo
     (e.g. a copied tree) the working tree is copied without `.git`/`obj`.
   - Link inputs: `--inputs-dir`, `$INPUTS_DIR`, `<repo>/inputs`, else the sibling
     `<repo>/../build-final/inputs` (resolved relative to the repository root).
3. Per RID, publishes the plain self-contained CLI
   (`dotnet publish src/StardewMAPI.Nx.Cli/StardewMAPI.Nx.Cli.csproj -c Release -r <rid>
   --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
   -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:NoWarn=IL3000`) into
   `payload/bin/stardewmapi-nx` (`chmod +x`) and zips the payload (`zip -r -y` when available,
   else `python3` `zipfile` fallback, needed on Git Bash which ships no `zip`). Unix permissions
   and symlinks are preserved.
4. Publishes the Avalonia GUI per RID: `dotnet publish
   src/StardewMAPI.Nx.Gui.Avalonia/StardewMAPI.Nx.Gui.Avalonia.csproj -c Release -r <rid>
   --self-contained true -p:PublishSingleFile=true
   -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
   -p:DebugType=none -p:NoWarn=IL3000 -p:StardewMapiEmbeddedPayload=<zip>` (the conditional
   `EmbeddedResource` lives in `StardewMAPI.Nx.Gui.Avalonia.csproj`, same logical name
   `StardewMAPI.Nx.release-payload.zip`) and copies `StardewMAPI.Nx.Gui.Avalonia` to
   `dist/stardewmapi-nx-linux-<rid>`.
5. Verifies each binary headlessly (skipped with `STARDEWMAPI_NX_RELEASE_SKIP_VERIFY=1`):
   - `<binary> --extract-runtime <dir>` must exit 0, print the extracted root
     (`<dir>/<hash12>/`) and contain `.extracted`, `bin/stardewmapi-nx`,
     `scripts/stage_patch.sh`, `scripts/docker/build_release_sdk_image.sh`, the Patcher CLI DLL,
     the MonoGame compat DLL, no-JIT SMAPI outputs and (when link inputs were packaged)
     `inputs/mgruntime`;
   - `version` exits 0 and extracts nothing (handled in-process before Avalonia starts);
   - `provision --dry-run` with an isolated `XDG_DATA_HOME` is dispatched to the bundled CLI:
     the GUI binary extracts the runtime into `$XDG_DATA_HOME/StardewMAPI-nx/runtime/<hash12>`,
     spawns `bin/stardewmapi-nx provision --dry-run`, prints the provisioning plan and exits 0;
     a second run must log `runtime: reusing extracted payload` and keep one cache directory.
   On Linux the binary runs natively when host and RID match; on a non-Linux host (Git Bash) the
   script runs it through Docker with `STARDEWMAPI_NX_RELEASE_VERIFY_IMAGE` (default
   `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`, `--platform linux/amd64`).
6. Prints path, size and SHA-256 per RID.

Measured on 2026-12-25 (Git Bash on Windows host, `--rids linux-x64`, Avalonia GUI build, inputs
from `../build-final/inputs`, copied local `external/Switch-Smapi` + MonoGame compat DLL):

| Item | Value |
| --- | --- |
| Payload zip | 133 MB (139,631,317 bytes) |
| `dist/stardewmapi-nx-linux-x64` | 187,828,510 bytes (179 MB) |
| SHA-256 | `073b1ad37eaaee47d3b10677daffc06e1fb84c610d45e41bd0b9b3b5fe11a127` |
| Verification | `--extract-runtime`, `version` (no extraction), `provision --dry-run` runtime extraction into `XDG_DATA_HOME` + reuse all passed through Docker with `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` |

Earlier CLI-only builds measured 146,515,769 bytes with a 99 MB payload without `bin/`; the
current build embeds the GUI (Avalonia/Skia native libraries, ~48 MB) and the per-RID plain CLI in
the payload.

Like the Windows bundle, the exe hash changes between local builds because the payload zip stores
file timestamps. Use the hash printed by the script for a given artifact.

## Runtime bootstrap and argument dispatch in the release binary

`src/StardewMAPI.Nx.Gui.Avalonia/Program.cs` dispatches on the arguments before Avalonia is
started (`CliDispatch.Classify` in Gui.Core):

| Arguments | Mode | Behaviour |
| --- | --- | --- |
| none | `Gui` | Extracts the embedded payload (unless `STARDEWMAPI_NX_ROOT` is already set) into `<data root>/runtime/<hash12>`, sets `STARDEWMAPI_NX_ROOT`, records the `runtime:` lines for the build log and opens the Avalonia Builder window. |
| `--extract-runtime <dir>` (anywhere in the args) | `ExtractRuntime` | Handled in the GUI assembly without Avalonia: extracts to `<dir>/<hash12>/`, prints that root on stdout, logs to stderr, exits `0` ok / `1` extraction error / `2` missing directory or no embedded payload. |
| `--help`, `-h`, `help` (alone) | `Help` | Prints the general help (GUI usage, CLI commands, provisioning note) in-process; extracts nothing. |
| `version`, `--version`, `-V` (alone) | `Version` | Prints `stardewmapi-nx 1.00` in-process; extracts nothing. |
| any other arguments (`doctor`, `build ...`, `provision`, `plan`, `setup`, `help <topic>`, `version --json`, `build --help`, ...) | `Cli` | Extracts the payload if `STARDEWMAPI_NX_ROOT` is unset (same `runtime:` stderr lines as the old CLI bootstrap), locates `bin/stardewmapi-nx` under the runtime root (or a repo-built CLI DLL in a development checkout), spawns it with inherited stdio, `STARDEWMAPI_NX_ROOT=<root>` and `STARDEWMAPI_NX_PROVISION=1` (unless the user already set it), forwards Ctrl+C by killing the process tree, and returns the CLI exit code. |

Extraction uses `Gui.Core.EmbeddedRuntime` (same atomic scheme: temp dir + `.extracted` marker +
rename, path-traversal rejection, hash-named cache dir). On Unix it also restores execute bits
and marks `*.sh` and `bin/*` executable, so a payload zip built on Windows (no mode bits) runs
the bundled CLI and stage scripts. Cache locations (`Gui.Core.UserDataPaths`, identical to the
CLI's `UserDataPaths`): Linux `$XDG_DATA_HOME/StardewMAPI-nx/runtime/<hash12>` (absolute
`XDG_DATA_HOME` only) or `~/.local/share/StardewMAPI-nx/runtime/<hash12>`; macOS
`~/Library/Application Support/StardewMAPI-nx/runtime/<hash12>`; Windows
`%LOCALAPPDATA%\StardewMAPI-nx\runtime\<hash12>`. An explicit `STARDEWMAPI_NX_ROOT` always wins
and skips extraction. Log lines: `runtime: extracting embedded payload (...) to ...`,
`runtime: extracted payload to ...`, `runtime: reusing extracted payload ...`,
`runtime: using ... as STARDEWMAPI_NX_ROOT (cache root: ...; delete it to undo)`.

Development builds (`dotnet run`) have no embedded payload: set `STARDEWMAPI_NX_ROOT` to the
checkout and the GUI finds the repo-built CLI (`src/StardewMAPI.Nx.Cli/bin/Release/net11.0/stardewmapi-nx.dll`).

## Avalonia GUI (cross-platform Builder)

`src/StardewMAPI.Nx.Gui.Avalonia` (net11.0, Avalonia 11.3: `Avalonia`, `Avalonia.Desktop`,
`Avalonia.Themes.Fluent`; no WPF, no Windows target) is part of `StardewMAPI-nx.sln` and reuses
all shared logic from `Gui.Core`: `GuiSettings`/`SettingsStore` (same JSON settings file),
`BuildRequest`/`BuildArguments`, `CliCapabilities`, `CliLocator`/`RepoLocator`, `PreflightChecker`/
`PreflightRefresh`, `ModScanner`, `StageProgressParser`, `LogClassifier`, `BuildProcessRunner`,
`BuildManifestReader`, `ThemeSupport` (via `Palette.IsDark`) and `ProvisioningPolicy`/
`ProvisionedTools`. The window is built in C# (no XAML): header with the pixel chicken icon, title
and theme selector (System/Light/Dark, follows the system theme variant); left settings sheet
and pinned action dock; right preflight panel, stage chips, log header and live log terminal;
status bar with busy bar and elapsed text. `MainWindow.cs` follows the WPF `MainWindow.xaml.cs`
flow (settings load/save, debounced auto preflight, mod scan, build runner, stage parser, manifest
reporting, log classifier, output/log folder actions, clipboard copy, save log).

Fields/sections mirror the WPF Builder: Folders (game dir, mods dir, output folder, work/cache
folder), Output (output type NSP/SD, version string), Build profile (AOT mode Fast/Optimized,
Fast JSON saves), Mods (Mod AOT inputs Full/Minimal), Build options (Generate ContentReaders,
Fresh prepare, opt-in XNB LZX -> LZ4 `--lz4-xnb` default off, Docker mode Auto/Force/Disable,
Content root), NSP metadata (prod.keys, title ID, title name, 256x256 JPEG icon), Advanced
overrides toggle (link inputs folder, Docker image, CLI DLL/binary override, repository root).
Buttons: **Run preflight**, **Build**, **Cancel build** (kills the process tree via
`BuildProcessRunner` cancellation), **Open output folder**, **Open stage logs**, **Copy output
path**; log tools Clear / Copy log / Save log...; preflight rows with OK/WARN/FAIL/SKIP badges,
detail and `Fix:` hints; stage chips prepare · patch · bake · aot · link · package (+ nsp).

Provisioning in the GUI (shared policy in `Gui.Core`): **Run preflight** first runs the CLI
`provision --no-color` and streams its `provision:` lines into the log, then runs
`PreflightChecker.Check`; afterwards `ProvisionedTools.ApplyToProcess(<data>/tools)` prepends the
provisioned tool dirs (dotnet, python, engine shim, podman) to this process's PATH and sets
`DOTNET_ROOT`/`DOTNET`/`STARDEWMAPI_NX_DOTNET`/`STARDEWMAPI_NX_PYTHON`/`DOCKER` so the refreshed
preflight sees them. **Build** runs the bundled CLI `build ...` with
`STARDEWMAPI_NX_PROVISION=1`, whose own auto-provision hook logs what is missing/downloaded/
installed before the stages; **Cancel** kills the tree. `STARDEWMAPI_NX_NO_PROVISION=1` skips
provisioning (logged). The initial quiet preflight and debounced refreshes on edits stay
read-only and never provision. The Avalonia GUI is shipped for Linux and macOS; the Windows WPF
GUI (`docs/research/release-bundle.md`) uses the same provisioning policy.

The CLI's own `RuntimeBootstrap` (used when the CLI project is published directly or run from a
source checkout) is unchanged: `--extract-runtime <dir>`, payload extraction via
`Cli/EmbeddedRuntime.cs`, `runtime:` stderr lines, `STARDEWMAPI_NX_ROOT` override, no-op for
development builds.

## Automatic tool provisioning

Runs automatically before `doctor` (with container checks) and before a real `build` (container
checks skipped with `--no-docker` / skipped entirely for `--dry-run`) in release binaries with an
embedded payload — or in a source checkout when `STARDEWMAPI_NX_PROVISION=1` — and directly via
`stardewmapi-nx provision` (alias `setup`, implemented in `ProvisionCommand.cs`). `--no-provision`
(doctor/build) or `STARDEWMAPI_NX_NO_PROVISION=1` disables the automatic hook. On macOS
`ToolProvisioner` delegates to the macOS planner/executor in `MacOsProvisioning.cs`
(`~/Library/Application Support/StardewMAPI-nx/{runtime,tools,downloads}`; portable .NET SDK and
Python, docker/podman/colima detection, Homebrew `brew install docker colima` + `colima start`,
or Docker Desktop `.dmg` manual instructions). On Windows `ToolProvisioner` runs the Windows
branch in `WindowsProvisioning.cs`: portable .NET SDK 11.0.101 zip and portable Python
(python-build-standalone) into `%LOCALAPPDATA%\StardewMAPI-nx\tools\`, Docker Desktop installer
downloaded to `%LOCALAPPDATA%\StardewMAPI-nx\downloads\Docker Desktop Installer.exe` and
installed silently (`install --quiet --accept-license`, needs administrator rights; otherwise
manual instructions + exit 3), and the toolchain image built with
`scripts/docker/build_release_sdk_image.sh` under Git Bash when Docker is ready (see
`docs/research/release-bundle.md`). Both GUIs run `provision` before a manual preflight and let
`build` auto-provision (`STARDEWMAPI_NX_PROVISION=1` is added to the build/preflight child
environment so the bundled plain CLI, which has no embedded payload, also provisions). Every log
line goes to stderr (`provision: ...` on Linux and Windows, `[provision] ...` on macOS), so
`--json` output on stdout stays valid.

Each run is idempotent and cached: installed tools are detected under
`<data root>/tools/...` first, then on `PATH`; nothing is re-downloaded when present.

| Tool | Missing detection | Source (pinned) | Installed to (portable per-user dir) | Exposed to stages |
| --- | --- | --- | --- | --- |
| `.NET SDK 11.0.101` | provisioned `tools/dotnet/11.0.101/dotnet --version`, else `dotnet --version` on PATH; must report `11.x` | `https://builds.dotnet.microsoft.com/dotnet/Sdk/11.0.101/dotnet-sdk-11.0.101-<rid>.tar.gz` (SHA-512 pinned per RID; same version as `global.json`) | `<data>/tools/dotnet/11.0.101/` | `DOTNET`, `STARDEWMAPI_NX_DOTNET`, `DOTNET_ROOT`, `PATH`, telemetry off |
| `Python 3` (>= 3.8) | provisioned `tools/python/3.12.16/python/bin/python3 --version`, else `python3 --version` | python-build-standalone 20261215 `cpython-3.12.16+20261215-<arch>-unknown-linux-gnu-install_only.tar.gz` (SHA-256 pinned) | `<data>/tools/python/3.12.16/` (archive root `python/`) | `STARDEWMAPI_NX_PYTHON`, `PATH` (`.../python/bin`) |
| Container engine | provisioned `tools/podman/6.2.1/podman-linux-<arch>/usr/local/bin/podman`, else `docker`, else `podman`; `--version` + `info` must succeed | when no engine: portable rootless Podman 6.2.1 from `mgoltzsche/podman-static` (`podman-linux-<arch>.tar.gz`, SHA-256 pinned) | `<data>/tools/podman/6.2.1/` | podman path added to `PATH`; `<data>/tools/engine/bin/docker` shim, `DOCKER=<shim>`, `STARDEWMAPI_NX_ENGINE=<podman>`; for the portable bundle `<data>/tools/engine/conf/{containers.conf,storage.conf}` redirect helpers (`conmon_path`, `helper_binaries_dir`, `fuse-overlayfs` mount program) and storage (`~/.local/share/containers/storage`, XDG_DATA_HOME aware) away from `/usr`; the shim exports `XDG_RUNTIME_DIR`, `CONTAINERS_CONF_OVERRIDE`, `CONTAINERS_STORAGE_CONF` and prepends the bundle `usr/local/bin` to `PATH` |
| Toolchain image | `<engine> image inspect stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` | none (built locally) | container engine image store (not under `<data>`); remove with `docker rmi`/`podman rmi` | built by `bash scripts/docker/build_release_sdk_image.sh` with `DOCKER=<engine or shim>`, `STARDEWMAPI_NX_REPO_ROOT=<repo root>`, cwd = repo root |

Notes:

- `<data>` = `$XDG_DATA_HOME/StardewMAPI-nx` or `~/.local/share/StardewMAPI-nx` on Linux,
  `~/Library/Application Support/StardewMAPI-nx` on macOS. On Linux downloads are
  cached in `<data>/tools/downloads/<file>` only until checksum verification and extraction
  succeed, then removed; extraction is staged in `<data>/tools/.staging` and promoted by rename.
  (The macOS executor uses `<data>/downloads/<file>`.)
  Every archive is checksum-verified (SHA-512 for .NET, SHA-256 for Python/Podman) and extracted
  with the managed `SafeTarExtractor` (rejects absolute/`..` paths and symlink/hardlink targets
  that escape the destination, preserves permissions and in-root symlinks).
- Log lines state what is missing, that it is downloaded/configured automatically now, the
  portable install dir ("delete it to undo") and the source + checksum, then download progress
  percentages, checksum verification, install and registration.
- Timeouts: downloads `STARDEWMAPI_NX_PROVISION_TIMEOUT_SEC` (default 900 s), image build
  `STARDEWMAPI_NX_PROVISION_IMAGE_TIMEOUT_SEC` (default 3600 s); engine probes 8-20 s. Image build
  output is streamed with an `  [image]` indent. Nothing is interactive.
- Engine edge cases:
  - Docker/Podman CLI present but `info` fails/times out (daemon not running, no permission):
    manual instructions are logged (start the daemon, `docker` group, or `--no-docker`) and the
    exit code is 3; no download is attempted.
  - No engine at all: portable rootless Podman is downloaded and probed (`podman --version`,
    `podman info`). If it cannot run on the machine (user namespaces/AppArmor/fuse restrictions,
    missing subordinate UID/GID mappings) the archive stays installed for inspection, manual
    instructions are logged and the exit code is 3. `STARDEWMAPI_NX_NO_PORTABLE_ENGINE=1` skips
    the attempt.
  - Image build failure or timeout: logs the script error and exits 1.
- Exit codes: `0` all required tools ready; `1` download/checksum/extract/image-build failure;
  `3` manual action required. `doctor` logs provisioning failures but still prints its table
  (exit code then reflects FAIL rows); `build` aborts with the provisioning exit code.
- `provision --dry-run` prints the exact plan/log lines without downloading or building anything.

Sample (release binary in the toolchain container, `XDG_DATA_HOME=/tmp/xdg-test`, `provision --dry-run`):

```
runtime: extracting embedded payload (99 MB) to /tmp/xdg-test/StardewMAPI-nx/runtime/cd5b497602a8 ...
runtime: extracted payload to /tmp/xdg-test/StardewMAPI-nx/runtime/cd5b497602a8
runtime: using /tmp/xdg-test/StardewMAPI-nx/runtime/cd5b497602a8 as STARDEWMAPI_NX_ROOT (cache root: /tmp/xdg-test/StardewMAPI-nx/runtime; delete it to undo)
provision: ok: bash found
provision: ok: .NET SDK 11.0.101 (/usr/local/dotnet/dotnet)
provision: ok: Python 3.11.2 (/usr/bin/python3)
provision: missing: container engine (neither docker nor podman found; the aot/link/nsp stages run in stardewmapi-nx-toolchain:20260219-rel3-sdk-net10)
provision: portable rootless Podman 6.2.1 will now be downloaded and configured automatically (no sudo needed)
provision: install dir: /tmp/xdg-test/StardewMAPI-nx/tools/podman/6.2.1 (portable per-user dir; delete it to undo)
provision: source: https://github.com/mgoltzsche/podman-static/releases/download/v6.2.1/podman-linux-amd64.tar.gz (sha256 e95435d3...)
provision: missing: Toolchain image stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 (not present in the portable Podman image store)
provision: after portable Podman is ready, Toolchain image ... will be built automatically with scripts/docker/build_release_sdk_image.sh
provision: dry-run: no downloads, installs or image builds were performed.
```

Sample of a real `provision` run in the toolchain container with `dotnet` removed from `PATH`
(full log in the verification notes below):

```
provision: missing: .NET SDK 11.0.101 (dotnet not found on PATH); host stages run the tool DLLs with dotnet
provision: .NET SDK 11.0.101 will now be downloaded and configured automatically (no sudo needed)
provision: install dir: /tmp/e2e/StardewMAPI-nx/tools/dotnet/11.0.101 (portable per-user dir; delete it to undo)
provision: source: https://builds.dotnet.microsoft.com/dotnet/Sdk/11.0.101/dotnet-sdk-11.0.101-linux-x64.tar.gz (sha512 295c0ef8...)
provision: downloading .NET SDK 11.0.101: 10% (20.2 / 201.7 MB)
...
provision: verifying sha512: dotnet-sdk-11.0.101-linux-x64.tar.gz
provision: extracting .NET SDK 11.0.101 to /tmp/e2e/StardewMAPI-nx/tools/dotnet/11.0.101 ...
provision: installed: .NET SDK 11.0.101 -> /tmp/e2e/StardewMAPI-nx/tools/dotnet/11.0.101 (delete this directory to undo)
provision: configured: dotnet -> /tmp/e2e/StardewMAPI-nx/tools/dotnet/11.0.101/dotnet
...
provision: checking portable rootless Podman: /tmp/e2e/StardewMAPI-nx/tools/podman/6.2.1/podman-linux-amd64/usr/local/bin/podman
provision: podman version 6.2.1
provision: portable Podman is not usable on this machine (Error: cannot re-exec process)
provision: manual action required: the portable rootless Podman engine could not be used on this machine
...
provision: finished; manual action required (exit code 3)
```

The second run in the same container reported `ok: .NET SDK 11.0.101
(/tmp/e2e/StardewMAPI-nx/tools/dotnet/11.0.101/dotnet)` without downloading again.

## Prerequisites that still need the user

The release binary bundles the CLI and the pipeline payload, and provisions the portable host
tools, but never bundles or downloads user-owned data:

- Linux x86_64 (or aarch64) with glibc; `chmod +x stardewmapi-nx-linux-x64`.
- Your own desktop copy of Stardew Valley 1.6.x (`--game-dir`), your mods (`--mods-dir`), and
  `prod.keys` from your own console for NSP output (`--keys`). None of these are embedded.
- A container runtime that can actually run containers for the `aot`/`link`/`nsp` stages, or a
  native toolchain with `--no-docker`.
- `assets/switch` overlay for a real prepare stage unless the working directory already has
  `build/prepare/prepare.json` (same as the Windows bundle).
- The container image build downloads the toolchain base image and the mono-nx SDK (~hundreds of
  MB) and needs network access; no interactive prompts are answered.

## Verification performed (2026-12-25)

- `dotnet build StardewMAPI-nx.sln -c Release` and `dotnet test StardewMAPI-nx.sln -c Release
  --no-build`: 0 warnings, all test projects pass; new `ReleaseLinuxTests` cover
  embedded-payload extraction/reuse/traversal rejection, `--extract-runtime` argument handling,
  XDG/`XDG_DATA_HOME`/LOCALAPPDATA path resolution, pure provisioner planning (missing-tool
  log text, portable install dirs, arm64 archives/checksums, daemon-not-running and
  no-portable-engine manual paths, container-not-needed), `SafeTarExtractor` traversal/symlink
  safety, checksum-verified install with a fake downloader and cache/idempotency, parser wiring
  (`provision`, `--no-provision`) and the personal-path-free NeXium default lookup.
- `bash scripts/build_release_linux.sh --rids linux-x64` under Git Bash (Windows host): exit 0;
  payload zip 99 MB; binary 146,515,769 bytes, SHA-256
  `b9af9fd60f534cfca91511242e649967fe556d04ac11c2d7bd6122ee0a41477e`; headless
  `--extract-runtime`, isolated-`XDG_DATA_HOME` `provision --dry-run` (extract + reuse) all
  passed through Docker with `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`.
- Inside that container: `version`, `--help` work; `provision --dry-run` prints the plan above.
- Real `provision` run in the container with `PATH=/usr/sbin:/usr/bin:/sbin:/bin` (no `dotnet`):
  downloaded the official .NET SDK 11.0.101 tarball (201.7 MB), verified its pinned SHA-512,
  extracted it to `/tmp/e2e/StardewMAPI-nx/tools/dotnet/11.0.101`, and
  `tools/dotnet/11.0.101/dotnet --version` printed `11.0.101`; the download cache was emptied and
  `.provisioned` recorded the checksum + version. Portable Podman 6.2.1 (33.8 MB) was downloaded,
  SHA-256 verified, extracted to `tools/podman/6.2.1`, `podman version 6.2.1` ran, and the generated
  helper/storage overrides moved `podman info` past the previous conmon/crun errors to the nested
  container's own limit (`Error: cannot re-exec process`); the provisioner logged manual
  instructions and exited 3. A second run reused both cached installs (no re-download) and again
  exited 3 with the same manual-action lines. The toolchain image build was not reached because
  the nested container has no usable engine.
- Re-verified after integrating `feat/release-macos` (2026-12-25, Git Bash on Windows):
  `dotnet build` 0 warnings; `dotnet test StardewMAPI-nx.sln -c Release --no-build` all 15 test
  projects green (202 CLI tests, including the adapted macOS tests and new unified catalog/path
  tests). `bash scripts/build_release_linux.sh --rids linux-x64` -> payload zip 104,482,710 bytes,
  `dist/stardewmapi-nx-linux-x64` 146,592,094 bytes (139 MB), SHA-256
  `942f64034e60f6be02ae3d160f9e07f0a0fed7242d78db1ae533996677fd8118`; headless extraction,
  isolated-`XDG_DATA_HOME` runtime extraction and `provision --dry-run` reuse all passed in the
  toolchain container. `scripts/build_release_macos.sh` produced `stardewmapi-nx-macos-arm64`
  (130,500,207 B) and `stardewmapi-nx-macos-x64` (133,835,471 B).
- Re-verified after adding the cross-platform Avalonia GUI and Windows provisioning (2026-12-25,
  Git Bash on Windows host): solution build 0 warnings/0 errors; all test projects green
  (`Gui.Core.Tests` 237 incl. new provisioning policy/provisioned-tool discovery/CLI dispatch
  tests; `Cli.Tests` 214 incl. new `WindowsReleaseProvisioningTests` for the Windows plan/log
  lines, zip archive install, Docker Desktop installer download/logging and plan execution);
  `bash scripts/build_release_linux.sh --rids linux-x64` -> payload zip 139,631,317 bytes (133 MB),
  `dist/stardewmapi-nx-linux-x64` 187,828,510 bytes (179 MB), SHA-256
  `073b1ad37eaaee47d3b10677daffc06e1fb84c610d45e41bd0b9b3b5fe11a127`; headless `--extract-runtime`
  (now also checks `bin/stardewmapi-nx`), `version` (in-process, no extraction) and
  `provision --dry-run` (GUI binary extracts the payload into `XDG_DATA_HOME/StardewMAPI-nx/runtime`,
  delegates to `bin/stardewmapi-nx`, reuses the cache on the second run) all passed inside the
  `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` container. The GUI window itself was not
  launched in a real Linux display session on this Windows host (no X11/Wayland display).

## Known limits and risks

- **GUI window not validated on a real Linux display here.** Verification on this Windows host
  covers the headless dispatch paths in the toolchain container (`--extract-runtime`, `version`,
  `provision --dry-run`); opening the Avalonia window (layout, theme switching, file pickers,
  clipboard, opening folders) needs a Linux desktop session with X11/Wayland.
- **WPF-style path pickers and fonts.** The Avalonia GUI uses the Fluent theme and system fonts
  (falls back through `Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, Liberation Mono`); Linux
  distributions without a monospace font get the default fallback for the log view.

- **Portable rootless Podman is best-effort.** The static bundle (`mgoltzsche/podman-static`)
  needs unprivileged user namespaces, `/dev/fuse` or `fuse-overlayfs`, and (for multi-UID images
  without `--userns=keep-id`) subordinate UID/GID mappings (`/etc/subuid`, `newuidmap`). Many
  hardened distributions (e.g. Ubuntu 24.04 AppArmor userns restrictions, containers without
  `/dev/fuse`) reject it; the provisioner then logs clear manual install instructions and exits 3.
  It is not a replacement for a distro-installed Docker/Podman and cannot install setuid helpers
  without root.
- **Image build is heavy and runs during `doctor`.** With a working engine and a missing
  toolchain image, `doctor` triggers `scripts/docker/build_release_sdk_image.sh` (large image
  download/build, bounded by 1 hour). Use `--no-provision` or `STARDEWMAPI_NX_NO_PROVISION=1` to
  skip provisioning in read-only/offline contexts.
- **Checksums are pinned to the current release URLs.** If upstream re-publishes an asset at the
  same URL the download is rejected with a checksum mismatch (logged with expected/actual hash);
  bump `ProvisionCatalog` when updating pinned versions. `.NET SDK 11.0.101` must stay in sync
  with `global.json`.
- **No system package integration.** Provisioned tools live only in the per-user data dir and are
  exposed via environment/PATH for the CLI and its children; they are not added to shell profiles.
  `DOTNET_ROOT`/`DOTNET` are set to the provisioned SDK only when the system `dotnet` is missing
  or not 11.x.
- **Python is only provisioned when `python3` is missing or < 3.8.** A present but broken
  `python3` is not replaced.
- **No arm64 verification on this machine.** `linux-arm64` publishing was checked separately
  (`dotnet publish ... -r linux-arm64` produced `stardewmapi-nx`); its payload/verification path
  is identical but was not executed natively or under emulation.
- **Docker shim for Podman.** The CLI's Docker-wrapped stages and the image build script use a
  generated `tools/engine/bin/docker` shell shim that `exec`s Podman; features Docker-specific
  beyond `run -v -e --rm --platform` / `image inspect` / `build --platform` are not emulated.
- **`doctor` remains developer-oriented** in the extracted runtime (see
  `docs/research/release-bundle.md`): the Switch-Smapi source-check list expects generated files
  that are not part of the payload, and native test NROs / `mtp-tool` stay skipped.
- **File ownership with Docker Desktop bind mounts.** Container-run verification writes files
  into the temp stage dir as root; Docker Desktop maps them to the host user on Windows/macOS,
  but on native Linux root-owned files in the temp dir are removed by the script's cleanup only
  when permissions allow (verification there runs natively, not in Docker).
