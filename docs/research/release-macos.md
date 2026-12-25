# macOS release bundle (`dist/stardewmapi-nx-macos-arm64`, `dist/stardewmapi-nx-macos-x64`)

Status: **implemented 2026-12-25.** Build script: `scripts/build_release_macos.sh`; CLI bootstrap:
`src/StardewMAPI.Nx.Cli/ReleasePayloadBootstrap.cs` + `CliApplication.cs`; provisioning:
`src/StardewMAPI.Nx.Cli/ToolProvisioner.cs` + `ProvisionCommand.cs`.

## What the single binary contains

`stardewmapi-nx-macos-arm64` and `stardewmapi-nx-macos-x64` are self-contained single-file
publishes of `src/StardewMAPI.Nx.Cli` (`osx-arm64` / `osx-x64`) with one embedded zip resource,
`StardewMAPI.Nx.release-payload.zip`, whose entries form the same repo-like runtime tree as the
Windows bundle (`scripts/build_release.ps1`, see `release-bundle.md`):

| Payload path | Source | Used by |
| --- | --- | --- |
| `scripts/**` | repo `scripts/` (stage scripts, `common.sh`, Python helpers, `aot-trim/`, `docker/`, `nsp/`; no `__pycache__`) | CLI stage wrappers invoke `scripts/stage_*.sh` via bash; stage scripts use the Docker/NSP helpers |
| `src/StardewMAPI.Nx.{GamePatcher,Patcher,NativeStubs,Baking,ContentReaders,SaveSerialization}/Cli/bin/Release` | solution Release build outputs (full `net11.0` folders) | `BuildOrchestrator.ResolveTools`, stage scripts |
| `src/StardewMAPI.Nx.ModContent/bin/Release/net8.0` | solution Release build | `stage_bake.sh` (managed PNG decode helper) |
| `src/StardewMAPI.Nx.Xnb/Cli/bin/Release`, `src/StardewMAPI.Nx.TranspilerHost/bin/Release/net8.0`, `src/StardewMAPI.Nx.JitShim/bin/Release/net8.0` | solution Release build (optional; copied when present) | `stage_package.sh` / `stage_nsp.sh` / `stage_patch.sh` / `stage_bake.sh` |
| `src/native/**` | repo `src/native/` (launcher C sources, Makefile, ld scripts) | `stage_link.sh` |
| `native/monogame-compat/out/MonoGame.Framework.dll` (+ `.sha256`, `effects/**`) | gitignored build output (`native/monogame-compat/build.sh`) | `BuildOrchestrator.ResolveMonogameDll`, `stage_patch.sh` |
| `external/Switch-Smapi/**` | tracked source snapshot + built no-JIT SMAPI outputs (`upstream/SMAPI/src/SMAPI/bin/Release`, `0Harmony`, optional managed SDK folders/sdk/) | `BuildOrchestrator.ResolveSmapi`, `stage_bake.sh`, `stage_patch.sh` |
| `inputs/**` | `--inputs-dir` / `$INPUTS_DIR` / `<repo>/inputs` / `<repo>/../build-final/inputs` | `stage_link.sh` (`MGRUNTIME_*`, `VULKAN_*`), `stage_aot.sh` |
| `assets/**` | repo `assets/` when `assets/switch` exists | `stage_prepare.sh` default overlay |

Unlike the Windows payload there is no `bin/stardewmapi-nx.exe`: the macOS CLI entry point is the
outer binary itself (the GUI does not exist on macOS), and the payload zip is shared by both arches,
so it carries no arch-specific executable.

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
3. Zips the payload with `python3`/`python` (sorted entries, fixed timestamps, deflate level 9) or
   PowerShell `ZipFile` on a Windows host without Python.
4. Publishes the CLI per arch:
   `dotnet publish src/StardewMAPI.Nx.Cli/StardewMAPI.Nx.Cli.csproj -c Release -r osx-<arch> --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:NoWarn=IL3000 -p:StardewMapiEmbeddedPayload=<zip> -o <stage>`
   and copies the single `stardewmapi-nx` output to `dist/stardewmapi-nx-macos-<arch>` (`chmod +x`).
   The conditional `EmbeddedResource` lives in `src/StardewMAPI.Nx.Cli/StardewMAPI.Nx.Cli.csproj`
   and uses the same logical name as the GUI (`StardewMAPI.Nx.release-payload.zip`).
5. On macOS hosts: ad-hoc signs the output (`codesign --force --sign - <binary>` + `verify`) and
   runs the headless check `<binary> --extract-runtime <temp dir>` (exit 0, marker `.extracted`,
   `scripts/stage_prepare.sh`, `native/monogame-compat/out/MonoGame.Framework.dll`). On
   Linux/Windows hosts codesign and the headless run are skipped with a note; the script checks
   that the binary exists and is not tiny.
6. Prints file, size in bytes and SHA-256 for every artifact.

Cross-publishing works from Windows (Git Bash) and Linux; runtime packs for `osx-arm64`/`osx-x64`
are restored from NuGet. Because the payload zip uses fixed timestamps and the publishes are
deterministic, repeated builds from the same tree produce the same bytes.

## Runtime bootstrap in the CLI

`ReleasePayloadBootstrap` mirrors `Gui.Core/EmbeddedRuntime.cs` (same zip layout, marker and
path-traversal rejection):

- `ResolveRuntimeCacheRoot()`: macOS `~/Library/Application Support/StardewMAPI-nx/runtime`,
  Windows `%LOCALAPPDATA%\StardewMAPI-nx\runtime`, Linux
  `${XDG_CACHE_HOME:-~/.cache}/stardewmapi-nx/runtime`.
- `EnsureExtracted(Stream payload, string cacheRoot, Action<string> log)` hashes the zip
  (SHA-256), reuses `<cacheRoot>/<hash12>/` when `.extracted` exists, otherwise extracts into
  `<target>.tmp-<guid>`, writes `.extracted` (with the full hash) and renames to `<hash12>`.
  Entries with absolute paths, `..` segments or `\` traversal are rejected with
  `InvalidDataException` and the temp directory is removed. Extracted `.sh` files get `+x` on
  Unix. An existing target without the marker is replaced.
- `CliApplication.ExecuteAsync` (before argument parsing, so it also covers hidden/early paths):
  - `--extract-runtime <dir>` extracts into `<dir>/<hash12>/` and exits `0` (ok), `1` (no
    embedded payload / extraction error), `2` (missing directory argument). Nothing else runs.
  - `TryApplyEmbeddedRuntime`: when the CLI assembly embeds the payload, `STARDEWMAPI_NX_ROOT` is
    not already set and the invocation is not help/version (including `<cmd> --help`), the payload
    is extracted to the cache root and `STARDEWMAPI_NX_ROOT` is set to the extracted root. Progress
    lines (`runtime: ...`) go to stderr so `--json` stdout stays parseable. An explicit
    `STARDEWMAPI_NX_ROOT` always wins and skips extraction. `--help`/`--version` never extract.

## Automatic tool provisioning

`ToolProvisioner` runs before `doctor` and `build` in release binaries that carry an embedded
payload, and explicitly via the new `provision` command (alias `setup`). It never runs for
`--help`, `--version`, `plan`, `build --dry-run`, or when `STARDEWMAPI_NX_NO_PROVISION=1`; in a
source checkout (`dotnet run`) it is off unless `STARDEWMAPI_NX_PROVISION=1`. This keeps
`dotnet test` and dev-checkout behavior unchanged.

Portable per-user layout (no admin rights):

| Platform | Support root | Tools | Downloads |
| --- | --- | --- | --- |
| macOS | `~/Library/Application Support/StardewMAPI-nx` | `.../tools` (`dotnet/`, `python/`) | `.../downloads` |
| Linux | `${XDG_DATA_HOME:-~/.local/share}/stardewmapi-nx` | `.../tools` | `.../downloads` |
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
./stardewmapi-nx-macos-arm64 doctor        # extracts runtime + provisions, then checks
./stardewmapi-nx-macos-arm64 provision     # explicit provisioning only
./stardewmapi-nx-macos-arm64 build --game-dir ".../Stardew Valley" --mods-dir ".../Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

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

## Known limits and risks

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

## Integration notes for the Linux branch

- `ReleasePayloadBootstrap.cs` is the CLI counterpart of `Gui.Core/EmbeddedRuntime.cs`; its
  public surface (`PayloadResourceName`, `MarkerFileName`, `HasEmbeddedPayload`,
  `FindPayloadResourceName`, `OpenEmbeddedPayload`, `EnsureExtracted`, `ResolveRuntimeCacheRoot`)
  was named to match the Windows helper so the Linux release script can publish the CLI with
  `-p:StardewMapiEmbeddedPayload=<zip>` and get extraction for free.
- Shared CLI files touched (keep both sides' edits):
  - `src/StardewMAPI.Nx.Cli/StardewMAPI.Nx.Cli.csproj` — conditional `EmbeddedResource`
    `StardewMAPI.Nx.release-payload.zip` (same pattern as the GUI csproj).
  - `src/StardewMAPI.Nx.Cli/CliApplication.cs` — hidden `--extract-runtime` handling and
    `TryApplyEmbeddedRuntime` before parsing, `provision`/`setup` dispatch, `AutoProvisionAsync`
    before `doctor`/`build`.
  - `src/StardewMAPI.Nx.Cli/ArgumentParser.cs` — `"provision" or "setup" => ParseSimple(rest, VersionOptions, "provision")`
    and `setup` help-topic alias.
  - `src/StardewMAPI.Nx.Cli/HelpText.cs` — `provision` command line, environment variables,
    `Provision` topic.
  - `src/StardewMAPI.Nx.Cli/DoctorCommand.cs` — `DefaultEmulatorPath` is now `""` (portable;
    `NEXIUM_PATH`/`--emulator`), removal of the hardcoded `C:\Users\DreadLord\...` path.
- New CLI files: `ReleasePayloadBootstrap.cs`, `ToolProvisioner.cs` (probe/plan/executor,
  `IProvisionHost`, `SystemProvisionHost`, `ProvisionCatalog` pins), `ProvisionCommand.cs`.
- Linux differences to reconcile when merging: Linux runtime cache root is
  `${XDG_CACHE_HOME:-~/.cache}/stardewmapi-nx/runtime` and tools root is
  `${XDG_DATA_HOME:-~/.local/share}/stardewmapi-nx/tools` here; the Linux branch may prefer
  `~/.stardewmapi-nx/tools` or `~/.local/state`. On non-macOS platforms `ProvisionPlanner` only
  emits manual instructions for missing .NET/Python/Docker; Linux portable downloads (if any)
  and the exact auto-provision gate (embedded payload only vs always) should be taken from the
  Linux side. The toolchain image name is taken from `BuildOrchestrator.DefaultDockerImage`.
