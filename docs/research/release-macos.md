# macOS release bundle (`dist/stardewmapi-nx-macos-arm64`, `dist/stardewmapi-nx-macos-x64`)

Status: **implemented 2026-12-25, integrated with the Linux release architecture; cross-platform
GUI updated 2026-12-25.** Build script: `scripts/build_release_macos.sh`; cross-platform GUI:
`src/StardewMAPI.Nx.Gui.Avalonia` (Avalonia 11, plain `net11.0`) + shared `Gui.Core`; argument
dispatch: `Gui.Core/CliDispatch.cs` + `Gui.Avalonia/Program.cs`; payload extraction/bootstrap:
`Gui.Core/EmbeddedRuntime.cs` + `UserDataPaths.cs` (and the CLI's `EmbeddedRuntime.cs` +
`RuntimeBootstrap.cs` + `UserDataPaths.cs` for direct CLI publishes); provisioning:
`src/StardewMAPI.Nx.Cli/ToolProvisioner.cs` + `MacOsProvisioning.cs` + `WindowsProvisioning.cs` +
`ProvisionCommand.cs`, GUI policy in `Gui.Core/Provisioning.cs`.

## What the single binary contains

`stardewmapi-nx-macos-arm64` and `stardewmapi-nx-macos-x64` are self-contained single-file
publishes of `src/StardewMAPI.Nx.Gui.Avalonia` (`osx-arm64` / `osx-x64`) with one embedded zip
resource, `StardewMAPI.Nx.release-payload.zip`, whose entries form the same repo-like runtime tree
as the Windows bundle (`scripts/build_release.ps1`, see `release-bundle.md`). With no arguments
the binary opens the Avalonia Builder GUI; with CLI arguments it delegates to the plain CLI
binary bundled under `bin/`:

| Payload path | Source | Used by |
| --- | --- | --- |
| `bin/stardewmapi-nx` | plain self-contained single-file publish of `src/StardewMAPI.Nx.Cli` for the same arch (no embedded payload; arch-specific, each arch has its own payload zip) | GUI CLI dispatch (`Program.RunCliAsync`), CLI `provision`/`doctor`/`build`, capability probe, mods scan (`repo bin exe`) |
| `scripts/**` | repo `scripts/` (stage scripts, `common.sh`, Python helpers, `aot-trim/`, `docker/`, `nsp/`; no `__pycache__`) | CLI stage wrappers invoke `scripts/stage_*.sh` via bash; stage scripts use the Docker/NSP helpers |
| `src/StardewMAPI.Nx.{GamePatcher,Patcher,NativeStubs,Baking,ContentReaders,SaveSerialization}/Cli/bin/Release` | solution Release build outputs (full `net11.0` folders) | `BuildOrchestrator.ResolveTools`, stage scripts |
| `src/StardewMAPI.Nx.ModContent/bin/Release/net8.0` | solution Release build | `stage_bake.sh` (managed PNG decode helper) |
| `src/StardewMAPI.Nx.Xnb/Cli/bin/Release`, `src/StardewMAPI.Nx.TranspilerHost/bin/Release/net8.0`, `src/StardewMAPI.Nx.JitShim/bin/Release/net8.0` | solution Release build (optional; copied when present) | `stage_package.sh` / `stage_nsp.sh` / `stage_patch.sh` / `stage_bake.sh` |
| `src/native/**` | repo `src/native/` (launcher C sources, Makefile, ld scripts) | `stage_link.sh` |
| `native/monogame-compat/out/MonoGame.Framework.dll` (+ `.sha256`, `effects/**`) | gitignored build output (`native/monogame-compat/build.sh`) | `BuildOrchestrator.ResolveMonogameDll`, `stage_patch.sh` |
| `external/Switch-Smapi/**` | tracked source snapshot + built no-JIT SMAPI outputs (`upstream/SMAPI/src/SMAPI/bin/Release`, `0Harmony`, optional managed SDK folders/sdk/) | `BuildOrchestrator.ResolveSmapi`, `stage_bake.sh`, `stage_patch.sh` |
| `inputs/**` | `--inputs-dir` / `$INPUTS_DIR` / `<repo>/inputs` / `<repo>/../build-final/inputs` | `stage_link.sh` (`MGRUNTIME_*`, `VULKAN_*`), `stage_aot.sh` |
| `assets/**` | repo `assets/` when `assets/switch` exists | `stage_prepare.sh` default overlay |

Each arch gets its own payload zip because `bin/stardewmapi-nx` is an arch-specific native apphost
(like the Windows payload's `bin/stardewmapi-nx.exe`).

## How to build

```bash
bash scripts/build_release_macos.sh --inputs-dir /path/to/inputs
# optional: --arch arm64|x64|both  --out-dir DIR  --skip-build  --skip-verify  --help
# env: INPUTS_DIR, DOTNET, SMAPI_DIR (Switch-Smapi root with no-JIT build outputs),
#      MONOGAME_DLL (default native/monogame-compat/out/MonoGame.Framework.dll)
```

The script (bash 3.2 compatible, ASCII, LF):

1. `dotnet build StardewMAPI-nx.sln -c Release` (skip with `--skip-build`).
2. Assembles the runtime payload from the worktree (same layout as `build_release.ps1`).
   `external/Switch-Smapi` must contain the source snapshot and the no-JIT SMAPI build outputs;
   `SMAPI_DIR` points at another checkout that has them. The gitignored
   `native/monogame-compat/out/MonoGame.Framework.dll` must be built first (or passed via
   `MONOGAME_DLL`). Link inputs are resolved from `--inputs-dir`, `$INPUTS_DIR`, `<repo>/inputs`
   or the relative fallback `<repo>/../build-final/inputs`; a missing directory prints a warning
   and leaves `payload/inputs` empty. No personal absolute path is baked in.
3. Per arch, publishes the plain self-contained CLI (same publish settings as before, without a
   payload) and copies `stardewmapi-nx` to `payload/bin/stardewmapi-nx` (`chmod +x`), then zips
   the payload with `python3`/`python` (sorted entries, fixed timestamps, deflate level 9) or
   PowerShell `ZipFile` on a Windows host without Python. `Gui.Core.EmbeddedRuntime` marks
   `bin/*` and `*.sh` executable on Unix after extraction, so the zip's forced `0644` attributes
   do not matter.
4. Publishes the Avalonia GUI per arch:
   `dotnet publish src/StardewMAPI.Nx.Gui.Avalonia/StardewMAPI.Nx.Gui.Avalonia.csproj -c Release -r osx-<arch> --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:NoWarn=IL3000 -p:StardewMapiEmbeddedPayload=<zip> -o <stage>`
   and copies `StardewMAPI.Nx.Gui.Avalonia` to `dist/stardewmapi-nx-macos-<arch>` (`chmod +x`).
   The conditional `EmbeddedResource` lives in
   `src/StardewMAPI.Nx.Gui.Avalonia/StardewMAPI.Nx.Gui.Avalonia.csproj` and uses the same logical
   name as the WPF Builder (`StardewMAPI.Nx.release-payload.zip`).
5. On macOS hosts: ad-hoc signs the output (`codesign --force --sign - <binary>` + `verify`) and
   runs the headless check `<binary> --extract-runtime <temp dir>` (exit 0, marker `.extracted`,
   `scripts/stage_prepare.sh`, `native/monogame-compat/out/MonoGame.Framework.dll`,
   `bin/stardewmapi-nx`). On Linux/Windows hosts codesign and the headless run are skipped with a
   note; the script checks that the binary exists and is not tiny.
6. Prints file, size in bytes and SHA-256 for every artifact.

Cross-publishing works from Windows (Git Bash) and Linux; runtime packs for `osx-arm64`/`osx-x64`
are restored from NuGet. Because the payload zip uses fixed timestamps and the publishes are
deterministic, repeated builds from the same tree produce the same bytes.

## Runtime bootstrap and argument dispatch in the release binary

The macOS release binary is now the Avalonia GUI (`Gui.Avalonia/Program.cs`); the full dispatch
table is in `release-linux.md` ("Runtime bootstrap and argument dispatch in the release binary").
In short: no arguments -> extract the payload (unless `STARDEWMAPI_NX_ROOT` is set), set
`STARDEWMAPI_NX_ROOT` and open the Builder window; `--extract-runtime <dir>` -> extract and print
`<dir>/<hash12>/` (exit `0`/`1`/`2`); `--help`/`-h`/`help` and `version`/`--version`/`-V`
(alone) -> printed in-process without extraction; any other arguments -> extract the payload
with the `runtime:` lines on stderr, locate `bin/stardewmapi-nx`, spawn it with inherited stdio,
`STARDEWMAPI_NX_ROOT=<extracted root>` and `STARDEWMAPI_NX_PROVISION=1` (unless already set),
forward Ctrl+C (kill process tree) and return its exit code.

Extraction uses `Gui.Core.EmbeddedRuntime` (same atomic temp dir + `.extracted` marker + rename
scheme, path-traversal rejection and hash-named cache dir as before). Cache roots
(`Gui.Core.UserDataPaths`): macOS `~/Library/Application Support/StardewMAPI-nx/runtime/<hash12>`,
Linux `${XDG_DATA_HOME:-~/.local/share}/StardewMAPI-nx/runtime/<hash12>` (absolute
`XDG_DATA_HOME` only), Windows `%LOCALAPPDATA%\StardewMAPI-nx\runtime\<hash12>`. On Unix the
extractor restores execute bits and marks `*.sh` and `bin/*` executable (macOS zip payloads carry
fixed `0644` attributes, so the bundled CLI and scripts are made executable after extraction).
An existing target without the marker is replaced. The CLI's `RuntimeBootstrap` /
`EmbeddedRuntime` / `UserDataPaths` remain for direct CLI publishes and source checkouts.

The `Gui.Avalonia` project is plain `net11.0` with Avalonia 11 NuGet packages (no WPF/windows
target), part of `StardewMAPI-nx.sln` and built on Linux CI. It reuses `Gui.Core` for settings,
build arguments, capabilities, preflight, mod scan, stage progress, log classification, process
running and provisioning policy; its fields/buttons and provisioning flow are described in
`release-linux.md` ("Avalonia GUI (cross-platform Builder)").

## Automatic tool provisioning

`ToolProvisioner` (partial class: Linux executor in `ToolProvisioner.cs`, macOS planner/executor
and plan types in `MacOsProvisioning.cs`) runs before `doctor` and `build` in release binaries
that carry an embedded payload (or with `STARDEWMAPI_NX_PROVISION=1`), and explicitly via the
`provision` command (alias `setup`, handled by `ProvisionCommand.cs`). It never runs for `--help`,
`--version`, `plan`, `build --dry-run`, or when `STARDEWMAPI_NX_NO_PROVISION=1`. A source
checkout (`dotnet run`) is off unless `STARDEWMAPI_NX_PROVISION=1`. Provisioning logs always go
to stderr (`[provision] ...` / `provision: ...`), keeping JSON stdout clean.

Portable per-user layout (no admin rights; all resolved by `UserDataPaths`):

| Platform | Support root | Tools | Downloads |
| --- | --- | --- | --- |
| macOS | `~/Library/Application Support/StardewMAPI-nx` | `.../tools` (`dotnet/`, `python/`) | `.../downloads` |
| Linux | `${XDG_DATA_HOME:-~/.local/share}/StardewMAPI-nx` | `.../tools` (`tools/downloads` cache) | `.../tools/downloads` |
| Windows | `%LOCALAPPDATA%\StardewMAPI-nx` | `.../tools` | `.../downloads` |

Steps (each logged as `[provision] <Tool>: MISSING - <reason>`, followed by what will happen,
where it is stored / how to remove it, and the exact download or commands):

1. **.NET SDK 11.0.101** (pin from `global.json`; `dotnet --version` must be 11.x). On macOS a
   missing SDK is downloaded from
   `https://builds.dotnet.microsoft.com/dotnet/Sdk/11.0.101/dotnet-sdk-11.0.101-osx-<arch>.tar.gz`
   (arm64 201,069,458 B / x64 210,524,664 B, SHA-512 verified against the value in
   `builds.dotnet.microsoft.com/dotnet/release-metadata/11.0/releases.json`), unpacked to
   `tools/dotnet`, and exposed via `STARDEWMAPI_NX_DOTNET`, `DOTNET`, `DOTNET_ROOT` and `PATH`
   (plus `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `DOTNET_NOLOGO=1`) so host stage scripts and
   `BuildOrchestrator` pick it up (`stage_aot.sh --dotnet $DOTNET`, wrappers use `DOTNET`).
2. **Python 3** (`python3 --version`). On macOS a missing interpreter is downloaded from
   python-build-standalone release `20261215` (`cpython-3.12.16+20261215-<aarch64|x86_64>-apple-darwin-install_only.tar.gz`,
   SHA-256 verified against the release's `SHA256SUMS`; ~22 MB), unpacked to `tools/python` and
   exposed via `STARDEWMAPI_NX_PYTHON` and `PATH=<tools>/python/bin:...`.
3. **Container runtime** (`docker --version` + `docker info`). On macOS without a reachable daemon:
   - Homebrew present: runs `brew install docker colima` for the missing packages and
     `colima start --cpu 4 --memory 8` (or plain `colima start` for an existing Colima profile).
     Command discovery also checks `/opt/homebrew/bin`, `/usr/local/bin` and
     `/Applications/Docker.app/Contents/Resources/bin`, and directories are prepended to `PATH`.
   - Homebrew missing: nothing is downloaded; the log prints the Homebrew install command, then
     `brew install colima docker && colima start --cpu 4 --memory 8`, and the Docker Desktop
     `.dmg` URL (`https://desktop.docker.com/mac/main/arm64/Docker.dmg` or `.../amd64/Docker.dmg`),
     and continues with the other checks.
   All child processes get `NONINTERACTIVE=1`, `CI=1`, `HOMEBREW_NO_AUTO_UPDATE=1` etc.,
   stdin is closed, and every command has a bounded timeout (brew 20 min, colima 10 min).
4. **Toolchain image** `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` (`docker image inspect`).
   When missing and the runtime script is available, runs
   `bash <runtime root>/scripts/docker/build_release_sdk_image.sh` (cwd = runtime root, 60 min
   timeout; downloads/verifies the pinned mono-nx SDK itself). Skipped with a log line when the
   container runtime is unavailable.
5. **Runtime payload files** (stage scripts, `scripts/docker/build_release_sdk_image.sh`,
   `MonoGame.Framework.dll`, SMAPI `bin/Release/StardewModdingAPI.dll`, `inputs/mgruntime`).
   Missing files are reported with their expected location and a manual repair hint (they are
   not downloadable); this is informational for a release binary and fails `provision` in an
   incomplete source checkout.

Every step is idempotent: cached archives are re-verified before use (a corrupt cached archive is
deleted and downloaded again), existing complete tools are reused, and `.provisioned` markers are
written into tool directories. Downloads stream to `<file>.part` (30 min timeout) and are moved
into place after completion.

Log sample (`provision` on a host without the image; doctor/build print the same lines under
`Tool provisioning`):

```
[provision] .NET SDK 11.0.101: MISSING - dotnet not found on PATH
[provision]   It will be downloaded and configured automatically now (on doctor/build/provision).
[provision]   Stored in: /Users/alice/Library/Application Support/StardewMAPI-nx/tools/dotnet (portable SDK; delete this directory to undo)
[provision]   Download: https://builds.dotnet.microsoft.com/dotnet/Sdk/11.0.101/dotnet-sdk-11.0.101-osx-arm64.tar.gz (191.8 MB, SHA-512 verified)
[provision]   Downloading .NET SDK 11.0.101 ...
[provision]   downloaded 10% (19/191 MB)
...
[provision]   Verifying SHA-512 ...
[provision]   Verified SHA-512 17157f56307df068...
[provision]   Extracting to /Users/alice/Library/Application Support/StardewMAPI-nx/tools/dotnet ...
[provision]   Installed .NET SDK 11.0.101 at /Users/alice/Library/Application Support/StardewMAPI-nx/tools/dotnet
[provision] Container runtime (Colima + Docker CLI): MISSING - docker CLI not found
[provision]   It will be installed and configured automatically now (on doctor/build/provision).
[provision]   Stored in: Homebrew packages (docker CLI, colima, lima) and the Colima VM disk in ~/.colima and ~/.lima; remove with 'brew uninstall colima docker' and 'colima delete'
[provision]   Plan: /opt/homebrew/bin/brew install docker colima
[provision]   Plan: colima start --cpu 4 --memory 8
[provision]   > /opt/homebrew/bin/brew install docker colima
[provision]   > colima start --cpu 4 --memory 8
[provision] Container runtime (Colima + Docker CLI): installed and configured (/opt/homebrew/bin)
[provision] Toolchain image: MISSING - image stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 not found
[provision]   ...
[provision]   > bash /Users/alice/Library/Application Support/StardewMAPI-nx/runtime/<hash>/scripts/docker/build_release_sdk_image.sh
[provision] Toolchain image: installed and configured (...)
[provision] Runtime payload files: present (9/9 present in .../runtime/<hash>)
[provision] all 5 items ready
```

`provision` exits 0 when every step is `present` or `provisioned` (image `skipped` only counts
when the container step already failed/needs manual action), 1 otherwise; `--json` prints a
document `{success, supportDir, toolsDir, steps[], log[]}` on stdout.

## Usage on macOS

```bash
chmod +x stardewmapi-nx-macos-arm64
./stardewmapi-nx-macos-arm64               # opens the Builder GUI (Run preflight / Build provision tools)
./stardewmapi-nx-macos-arm64 doctor        # CLI: extracts runtime + provisions, then checks
./stardewmapi-nx-macos-arm64 provision     # explicit provisioning only
./stardewmapi-nx-macos-arm64 build --game-dir ".../Stardew Valley" --mods-dir ".../Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

In the GUI, **Run preflight** runs the CLI `provision` first (streaming its `provision:` lines),
then refreshes the preflight rows with the newly provisioned tools applied to the GUI process
environment; **Build** runs the bundled CLI `build` with `STARDEWMAPI_NX_PROVISION=1` so its
auto-provision hook downloads/configures missing portable tools (same `~/Library/Application
Support/StardewMAPI-nx/{runtime,tools,downloads}` layout) before the stages; **Cancel build**
kills the process tree; **Open output folder**, **Open stage logs** and **Copy output path** use
the system file manager and clipboard. `STARDEWMAPI_NX_NO_PROVISION=1` disables provisioning.

- The extracted runtime lives in `~/Library/Application Support/StardewMAPI-nx/runtime/<hash12>`;
  old hash directories are not removed automatically when a new binary is used.
- `.NET 8` runtime: the optional offline transpiler host (`TranspilerHost`, `net8.0`) still needs
  a .NET 8 runtime on the host; without it transpilers are disabled with the usual warning. The
  portable .NET 11 SDK does not include .NET 8.
- Docker Desktop/Colima must share the workdir, inputs dir and runtime root with the VM. Colima
  mounts `$HOME` by default; Docker Desktop shares `/Users`, so keep `--workdir`, `--out-dir`,
  `--inputs-dir` and the game/mods paths under `/Users`. With Colima the first `docker run` after
  `colima start` may take a while.

## Tests and verification performed (2026-12-25)

- `dotnet build StardewMAPI-nx.sln -c Release` (0 warnings) and
  `dotnet test StardewMAPI-nx.sln -c Release --no-build`: green, including 33 new tests in
  `tests/StardewMAPI.Nx.Cli.Tests/MacOsReleaseProvisioningTests.cs` (macOS cache/tool paths,
  extraction/reuse/marker/stale-dir replacement/traversal rejection for `../`, backslash, absolute
  entries, hidden `--extract-runtime` exit codes, bootstrap skipping for help/version, plan
  contents for arm64/x64, brew/colima variants, manual Docker Desktop instructions, portable env
  application, command failure handling, hash mismatch cleanup, cached-archive re-verification,
  auto-provision gate, help text for `provision`/`setup`, doctor default emulator path). No test
  downloads anything or starts real processes (fake `IProvisionHost`).
- `bash scripts/build_release_macos.sh --inputs-dir ../build-final/inputs` (cross-publish from
  Windows Git Bash): exit 0, payload zip 91,835,854 bytes, both binaries produced, codesign and
  headless check skipped with notes. Measured artifacts (2026-12-25, local inputs from
  `build-final/inputs`, `Switch-Smapi` snapshot + no-JIT outputs copied from the main checkout):

  | Artifact | Size | SHA-256 |
  | --- | --- | --- |
  | `dist/stardewmapi-nx-macos-arm64` | 131,786,255 bytes (125.7 MB) | `85cea0dc33c32753fc2e68ed647ba9330a215d22a9fa6b8e66e31595655c8670` |
  | `dist/stardewmapi-nx-macos-x64` | 135,129,023 bytes (128.9 MB) | `a35ffb8bef5c7651a64c5416b3e30cdca1ba5755d88de98a059d6c004f7c6716` |

  The hashes change when the payload contents change (stage scripts, tool DLLs, SMAPI outputs,
  inputs); the payload zip itself is written with fixed timestamps.
- Embedded payload in a single-file publish was verified on the Windows host with the same
  csproj property and the real small test payload: `--help`/`--version` did not extract,
  `--extract-runtime <dir>` exited 0 and produced `<hash12>/.extracted` + files, a second call
  reused the extraction, `provision` extracted automatically and printed the log lines above,
  `doctor --json` kept valid JSON on stdout with `runtime:`/`[provision]` lines on stderr,
  `build --dry-run` did not provision, `STARDEWMAPI_NX_NO_PROVISION=1` disabled it and an explicit
  `STARDEWMAPI_NX_ROOT` skipped extraction.
- Pinned download URLs were checked with HTTP HEAD: .NET SDK 11.0.101 osx-arm64/osx-x64 tar.gz
  (200, 201,069,458 / 210,524,664 bytes) with SHA-512 from Microsoft's `releases.json`;
  python-build-standalone 20261215 aarch64/x86_64 install_only (200, 22,885,300 / 22,417,057
  bytes) with SHA-256 from its `SHA256SUMS`; Docker Desktop `.dmg` arm64/amd64 (200). No large
  archive was downloaded during development.
- Re-verified after adding the cross-platform Avalonia GUI and Windows provisioning (2026-12-25,
  Git Bash on Windows host): `bash scripts/build_release_macos.sh` (cross-publish, both arches):
  exit 0, payload zips 123,052,689 bytes (osx-arm64) and 125,540,514 bytes (osx-x64), binaries
  built with the Avalonia GUI + embedded payload:
  `dist/stardewmapi-nx-macos-arm64` 172,641,260 bytes (164.6 MB), SHA-256
  `3aaec99e092a308eded31a3d24643397074facf502179b3e701bfbfbab2cb38c`;
  `dist/stardewmapi-nx-macos-x64` 178,726,684 bytes (170.4 MB), SHA-256
  `59cc9e65dcbd53fc6225f9440ca602c49802a24bd5422e10fc527c4a796d8730`.
  Codesign and the headless `--extract-runtime` check were skipped with the usual note because
  this is not a macOS host; the Linux-side headless checks (extraction, version, provision
  --dry-run through the bundled CLI) passed for the shared dispatch code. The macOS binaries
  were not executed on macOS, and the GUI window was not opened. Solution build 0
  warnings/0 errors; all test projects green (Gui.Core 237, Cli 214).

## Known limits and risks

- **GUI not run on a real macOS host.** The macOS binaries cross-publish cleanly and use the same
  dispatch/GUI code verified headlessly for Linux in the toolchain container, but neither
  `--extract-runtime` nor the Avalonia window (display, file pickers, clipboard, codesign) was
  executed on macOS here.

- **Signing / Gatekeeper.** The binaries are only ad-hoc signed (`codesign --force --sign -`) on
  macOS hosts; with a quarantine attribute (browser download) Gatekeeper blocks them until
  `xattr -d com.apple.quarantine <binary>`. Proper Developer ID signing and notarization are out
  of scope (need an Apple Developer certificate).
- **Container runtime auto-install on macOS is best effort.** It relies on Homebrew (brew install
  colima docker + colima start, a ~GB Colima/Lima VM, and `linux/amd64` emulation on Apple
  Silicon, which is slow for AOT/link). Without Homebrew nothing is installed automatically:
  Docker Desktop needs GUI/admin steps that are only printed. Deep links into Colima/Docker
  contexts and Homebrew-installed docker CLI next to Docker Desktop are not specially handled.
- **First-run .NET single-file extraction.** With `IncludeNativeLibrariesForSelfExtract=true` the
  .NET runtime itself extracts to `~/.net/stardewmapi-nx/<hash>` on first start; the embedded
  payload (~92 MB) then extracts to `~/Library/Application Support/StardewMAPI-nx/runtime/<hash12>`.
- **`doctor` is developer-oriented** (same as on Windows): in the extracted runtime the
  Switch-Smapi source-files check expects generated/build files that the snapshot does not carry,
  so it reports FAIL for that row; `build` does not use `doctor`. `provision` reports the payload
  files it actually needs.
- **Payload contents** follow the Windows bundle: a missing `inputs/` directory only warns and
  leaves the link inputs absent (link stage fails later); `assets/switch` is optional; managed
  Switch-Smapi SDK artifacts are only present when built in `external/Switch-Smapi`.
- **macOS 3.2 bash / BSD userland.** The build script avoids bash 4 features and GNU-only flags;
  it was executed on Linux-like Git Bash on Windows, not yet on a real macOS host (codesign,
  `--extract-runtime` run and `shasum` path are untested on macOS itself).
- **Auto-provision gating.** Only release binaries with an embedded payload auto-provision on
  `doctor`/`build`; `dotnet run` from a checkout uses `provision` explicitly (or
  `STARDEWMAPI_NX_PROVISION=1`).

## Integration notes (unified with the Linux branch)

The two release branches were merged by keeping the Linux generic architecture as the base and
porting the macOS pieces into it:

- `ReleasePayloadBootstrap.cs` was removed; its job is covered by `EmbeddedRuntime.cs`
  (`HasPayload`, `OpenPayload`, `EnsureExtracted`, `.extracted` marker, `--extract-runtime`),
  `RuntimeBootstrap.cs` (`TryHandleExtractRuntime`, `EnsureEmbeddedRuntime`, `ShouldBootstrap`)
  and `UserDataPaths.cs` (macOS `~/Library/Application Support/StardewMAPI-nx`,
  Linux `${XDG_DATA_HOME:-~/.local/share}/StardewMAPI-nx`, Windows
  `%LOCALAPPDATA%\StardewMAPI-nx`; `runtime/`, `tools/`, `downloads/`).
- The unified catalog in `ProvisionPlanner.cs` pins the macOS `osx-arm64`/`osx-x64` .NET SDK
  (SHA-512) and python-build-standalone (SHA-256) archives, plus the Homebrew/Docker Desktop
  constants. Linux keeps the portable rootless Podman bundle; macOS has no portable Podman and
  uses existing docker/podman/colima, Homebrew `brew install docker colima` + `colima start`, or
  Docker Desktop `.dmg` manual instructions.
- The macOS planner/executor lives in `MacOsProvisioning.cs` as macOS-prefixed plan types
  (`MacOsProvisionProbe`, `MacOsProvisionStep`, `MacOsProvisionContext`,
  `MacOsProvisionPlanner`, `IMacOsProvisionHost`, `MacOsSystemProvisionHost`) plus methods on
  the single partial `ToolProvisioner`; `ToolProvisioner.RunAsync` dispatches to it on macOS.
- `ProvisionCommand.cs` is the single implementation for the `provision`/`setup` command and the
  `doctor`/`build` auto-provision hook; logs go to stderr. `--no-provision` and
  `STARDEWMAPI_NX_NO_PROVISION=1` disable the hook, `STARDEWMAPI_NX_PROVISION=1` forces it in a
  source checkout.
- `DoctorCommand.cs` keeps the portable Linux-branch NeXium lookup (`--emulator` → `NEXIUM_PATH`
  → `<repo>/tools/nexium` → `<data>/tools/nexium` → `PATH`), no hardcoded personal paths.
- Tests: `ReleaseLinuxTests.cs` (Linux paths/planner/installer/CLI) and
  `MacOsReleaseProvisioningTests.cs` (macOS paths/catalog/plan/executor/CLI) both run against
  the unified classes; the 29 macOS test methods (33 cases) are retained and adapted to the
  unified APIs.
- Re-verified after integration (2026-12-25, Git Bash on Windows): `dotnet build` 0 warnings,
  `dotnet test StardewMAPI-nx.sln -c Release --no-build` all 15 test projects green (202 CLI
  tests); `scripts/build_release_macos.sh` produced `stardewmapi-nx-macos-arm64` (130,500,207 B,
  SHA-256 `713e8b1ee25c5425db7819defc1ca0777011f3bd4ec6f8aba8dd022c23e62ccc`) and
  `stardewmapi-nx-macos-x64` (133,835,471 B, SHA-256
  `55c9bf6a0d88542b35d8e6bbaf9bb1ed3116abe49b07ada85ee35bc038a9ff2f`); `build_release_linux.sh`
  produced `stardewmapi-nx-linux-x64` with the unified CLI and passed headless extraction +
  `provision --dry-run` in the toolchain container.
- The toolchain image name is taken from `BuildOrchestrator.DefaultDockerImage`.
