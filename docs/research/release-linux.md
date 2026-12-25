# Linux release bundle (`dist/stardewmapi-nx-linux-<rid>`)

Status: **implemented 2026-12-25.** Build script: `scripts/build_release_linux.sh`; CLI bootstrap:
`src/StardewMAPI.Nx.Cli/RuntimeBootstrap.cs` + `EmbeddedRuntime.cs` + `UserDataPaths.cs`;
automatic provisioning: `ProvisionPlanner.cs` (pure planner/catalog) + `ToolProvisioner.cs`
(probe/download/extract/install) + `SafeTarExtractor.cs`; CLI wiring in `CliApplication.cs`,
`ArgumentParser.cs`, `HelpText.cs`.

## What the single binary contains

`stardewmapi-nx-linux-<rid>` is `src/StardewMAPI.Nx.Cli` published self-contained single-file for
`linux-x64` (or `linux-arm64`) with one embedded zip resource,
`StardewMAPI.Nx.release-payload.zip`, whose entries form the same repo-like runtime tree as the
Windows GUI bundle (`docs/research/release-bundle.md`):

| Payload path | Source | Used by |
| --- | --- | --- |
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

The payload intentionally does not duplicate the CLI binary under `bin/` (the Linux CLI runs
directly from the single-file exe).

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
3. Zips the payload (`zip -r -y` when available, else `python3` `zipfile` fallback, needed on
   Git Bash which ships no `zip`). Unix permissions and symlinks are preserved.
4. Publishes the CLI per RID: `dotnet publish src/StardewMAPI.Nx.Cli/StardewMAPI.Nx.Cli.csproj -c
   Release -r <rid> --self-contained true -p:PublishSingleFile=true
   -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
   -p:DebugType=none -p:NoWarn=IL3000 -p:StardewMapiEmbeddedPayload=<zip>` (the conditional
   `EmbeddedResource` lives in `StardewMAPI.Nx.Cli.csproj`) and copies
   `dist/stardewmapi-nx-linux-<rid>`.
5. Verifies each binary headlessly (skipped with `STARDEWMAPI_NX_RELEASE_SKIP_VERIFY=1`):
   - `<binary> --extract-runtime <dir>` must exit 0, print the extracted root
     (`<dir>/<hash12>/`) and contain `.extracted`, `scripts/stage_patch.sh`,
     `scripts/docker/build_release_sdk_image.sh`, the Patcher CLI DLL, the MonoGame compat DLL,
     no-JIT SMAPI outputs and (when link inputs were packaged) `inputs/mgruntime`;
   - `version` exits 0 and extracts nothing;
   - `provision --dry-run` with an isolated `XDG_DATA_HOME` extracts the runtime into
     `$XDG_DATA_HOME/StardewMAPI-nx/runtime/<hash12>`, prints the provisioning plan and exits 0;
     a second run must log `runtime: reusing extracted payload` and keep one cache directory.
   On Linux the binary runs natively when host and RID match; on a non-Linux host (Git Bash) the
   script runs it through Docker with `STARDEWMAPI_NX_RELEASE_VERIFY_IMAGE` (default
   `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`, `--platform linux/amd64`).
6. Prints path, size and SHA-256 per RID.

Measured on 2026-12-25 (Git Bash on Windows host, `--rids linux-x64`, inputs from
`../build-final/inputs`, copied local `external/Switch-Smapi` + MonoGame compat DLL):

| Item | Value |
| --- | --- |
| Payload zip | 99 MB (104,476,437 bytes) |
| `dist/stardewmapi-nx-linux-x64` | 146,515,769 bytes (139 MB) |
| SHA-256 | `b9af9fd60f534cfca91511242e649967fe556d04ac11c2d7bd6122ee0a41477e` |
| `linux-arm64` publish check | same command works from Windows (`stardewmapi-nx`, 38,915,302 bytes without payload, 16 s) |

Like the Windows bundle, the exe hash changes between local builds because the payload zip stores
file timestamps. Use the hash printed by the script for a given artifact.

## Runtime bootstrap in the CLI

- Hidden switch `--extract-runtime <dir>` (handled before argument parsing, on every platform):
  extracts the payload to `<dir>/<hash12>/`, prints that root on stdout and exits (`0` ok, `1`
  extraction error, `2` missing directory argument or a build without an embedded payload). Logs
  go to stderr. Used by `build_release_linux.sh` for headless verification.
- Every command except `help`/`version` first calls `RuntimeBootstrap.EnsureEmbeddedRuntime`:
  when the assembly embeds `StardewMAPI.Nx.release-payload.zip` it extracts the payload with the
  same atomic scheme as the GUI (`EmbeddedRuntime`: temp dir + `.extracted` marker + rename; zip
  entries escaping the target are rejected with `InvalidDataException`; Unix execute bits stored
  in the zip are restored) into
  `$XDG_DATA_HOME/StardewMAPI-nx/runtime/<first 12 hex chars of payload SHA-256>` or
  `~/.local/share/StardewMAPI-nx/runtime/<hash12>` when `XDG_DATA_HOME` is unset, empty, relative
  or not absolute (per the XDG spec). On macOS the same code uses
  `~/Library/Application Support/StardewMAPI-nx/runtime/<hash12>`; on Windows it falls back to
  `%LOCALAPPDATA%\StardewMAPI-nx` (all resolved by `UserDataPaths`).
  It then sets `STARDEWMAPI_NX_ROOT` to the extracted directory so `doctor`/`build`/`plan` use it
  as the repo root. An explicit `STARDEWMAPI_NX_ROOT` in the environment always wins and skips
  extraction. Log lines (stderr): `runtime: extracting embedded payload (...) to ...`,
  `runtime: extracted payload to ...`, `runtime: reusing extracted payload ...`,
  `runtime: using ... as STARDEWMAPI_NX_ROOT (cache root: ...; delete it to undo)`.
- Development builds (`dotnet run`/`dotnet test`) have no embedded payload and are unchanged, as
  is the Windows GUI release (payload embedded in the GUI exe, not the CLI).

## Automatic tool provisioning

Runs automatically before `doctor` (with container checks) and before a real `build` (container
checks skipped with `--no-docker` / skipped entirely for `--dry-run`) in release binaries with an
embedded payload — or in a source checkout when `STARDEWMAPI_NX_PROVISION=1` — and directly via
`stardewmapi-nx provision` (alias `setup`, implemented in `ProvisionCommand.cs`). `--no-provision`
(doctor/build) or `STARDEWMAPI_NX_NO_PROVISION=1` disables the automatic hook. On macOS
`ToolProvisioner` delegates to the macOS planner/executor in `MacOsProvisioning.cs`
(`~/Library/Application Support/StardewMAPI-nx/{runtime,tools,downloads}`; portable .NET SDK and
Python, docker/podman/colima detection, Homebrew `brew install docker colima` + `colima start`,
or Docker Desktop `.dmg` manual instructions). On Windows `provision`/the hook is a no-op
("implemented for Linux and macOS only"), so Windows behaviour and tests are unchanged. Every log
line goes to stderr (`provision: ...` on Linux, `[provision] ...` on macOS), so `--json` output on
stdout stays valid.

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

## Known limits and risks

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
