**English** | [Русский](README.ru.md) | [Українська](README.uk.md) | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**An offline homebrew builder that turns your own desktop copy of Stardew Valley and your SMAPI mods into a self-contained Nintendo Switch application — compiled ahead of time, no JIT required.**

[![Status](https://img.shields.io/badge/status-stable-22C55E?style=for-the-badge)](#roadmap)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux%20%7C%20macOS-3B82F6?style=for-the-badge)](#quick-start)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#how-it-works)

</div>

StardewMAPI-nx is an independent homebrew project for personal use. It never touches the official eShop title and ships no game files, mod binaries or console keys: you point it at your own Stardew Valley 1.6.x install, your mods and (for NSP output) your `prod.keys`.

> **Status: stable, v1.1.3-hotfix.** Verified on a real Switch V2 (HOS 23.6.0, Atmosphère/UltraNX) with SMAPI, Content Patcher, Harmony mods, SVE, FTM, JSON saves and the system FPS counter.

<a id="features"></a>

## What it gives you

- **Mods without a JIT.** A Switch homebrew app has no JIT or interpreter, so the game, runtime, SMAPI and mods are compiled ahead of time. The builder statically analyzes each mod, applies supported Harmony patches and transpilers offline, generates API proxies, bakes a mod catalog and embeds a no-JIT SMAPI compatibility layer with a `0Harmony` facade.
- **Vulkan graphics through Mesa NVK.** The runtime is MonoGame DesktopVK on the static NVK Vulkan driver (`turbo-switch-vulkan`), with patched SDL2 and FAudio for audio, input and HD rumble.
- **Docked and handheld.** Fixed logical canvas with 1080p output when docked, 720p in handheld, and Full HD selectable in game options.
- **Saves that fit a console.** A generated typed JSON serializer replaces reflection-based XML for the main save (legacy XML/zlib saves still load), and existing Switch saves can be imported from the console on first launch.
- **Fast loading and smooth framerate.** See the highlights below.
- **Switch integration:** the real system on-screen keyboard for every text field, Switch controller glyphs, system FPS counter in Status Monitor / Horizon OC (via SaltyNX NX-FPS), and an optional SD file `managed.env` for runtime tuning without rebuilding.
- **GUI and CLI everywhere.** Single-file releases for Windows (WPF Builder), Linux and macOS (Avalonia Builder + the same binary as CLI) with embedded runtime payload and automatic provisioning of missing host tools.

### Performance and loading highlights (1.1.3-hotfix)

- **LLVM AOT + generic deduplication** on .NET 10 LTS: smaller and faster compiled code.
- **NPC update LOD:** NPCs, monsters and other characters in locations you are not currently in update at a reduced rate with scaled movement speed.
- **SMAPI hot paths:** dirty-tracked watchers, incremental inventory/chest snapshots, leaner event raising, and throttling of identical repeated mod errors so an outdated mod cannot flood the log or stall frames.
- **Loading:** background XNB prefetch and payload cache, lazy tilesheet probing (no full texture loads while building maps), generic idle content-cache eviction, optional LZX→LZ4 transcode, and typed JSON saves.
- **Rendering:** fast SpriteBatch sort/flush path, dedicated sprite vertex buffer, cached sampler/matrix state, xTile draw and tile-bounds caches.

### GUI and CLI

- **Windows:** `StardewMAPI.nx.Builder.exe` — single-file WPF Builder.
- **Linux:** `stardewmapi-nx-linux-x64` — single-file Avalonia Builder; CLI subcommands (`doctor`, `build`, `provision`, `plan`, `--help`, `--version`) work with the same binary.
- **macOS:** `stardewmapi-nx-macos-arm64` / `stardewmapi-nx-macos-x64` — same GUI/CLI binary, ad-hoc signed.
- On first run the binary extracts its runtime payload to the per-user data folder; **Run Preflight / Build** (or `provision`) downloads and configures missing portable tools (.NET SDK, Python, container runtime where possible) and builds the toolchain image `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`.
- Performance diagnostics (`fps-profile` + `save-timing` log lines) are **off by default in GUI builds** (checkbox “Performance logging”); the CLI exposes `--perf-logging` / `--no-perf-logging`.

### SD card layout

All runtime data lives under `/switch/StardewMAPI-nx/` on the SD card: `home/` (saves and config), `Mods/` and `smapi-internal/` (mod data mirrored from the NSP on first launch), `logs/` (launcher and SMAPI logs), `save-backups/`, and optional `managed.env`. The NSP itself installs as a normal homebrew application (signature patches required).

<a id="how-it-works"></a>

## How it works

1. **Prepare** — validate the desktop game folder and mods, copy inputs into a work directory outside the repository.
2. **Patch** — rewrite the game's IL for the console: stub desktop services, wire the system keyboard and glyphs, register baked content readers, tune the content cache, enable JSON saves.
3. **Bake** — analyze mods, apply supported Harmony patches/transpilers offline, generate API proxies and the baked mod catalog, assemble no-JIT SMAPI and managed content helpers.
4. **AOT** — trim unused code and compile the game, runtime, SMAPI and mods ahead of time for the console CPU; the hot path can use LLVM and generic deduplication.
5. **Link** — link the native launcher, Mono runtime, graphics/audio libraries and compiled objects into the homebrew NRO.
6. **Package** — produce an SD-card package (NRO + data) or an unsigned homebrew NSP with embedded content and mods.

Heavy stages run inside a containerised toolchain, so the host only needs the CLI and Docker. On the console a small native launcher prepares the environment, mirrors embedded data to the SD card and starts the managed game.

<a id="quick-start"></a>

## Quick start: step by step

### What you need on every platform

- **Host OS:** Windows 10/11 x64, Linux x64, or macOS arm64 (Apple Silicon) or x64 (Intel).
- **Your own desktop copy of Stardew Valley 1.6.x:** the install folder with `Stardew Valley.dll`, `MonoGame.Framework.dll` and `Content/` (a full Windows install also has `Stardew Valley.exe`; preflight only warns if it is missing). No game files are bundled or downloaded.
- **SMAPI mods (optional):** a folder whose subfolders are mods, each with a `manifest.json` (a single mod folder also works). Leave the Mods folder empty to build without mods. Supported: **SMAPI, Content Patcher, Harmony mods, SVE, FTM, JSON saves and the system FPS counter**.
- **`prod.keys` (NSP output only):** your own console keys, stored outside the repository. Only the path is stored; the file is read-only and its contents are never shown, logged, copied or persisted.
- **Host tools:** `bash` (Git Bash on Windows), a container runtime (Docker or Podman) with the toolchain image `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`, Python 3.12 and .NET SDK 11.0.101. **Run preflight** in the GUI or `provision` in the CLI downloads and configures missing portable tools automatically (.NET SDK, Python, a container runtime where possible, and the toolchain image via `scripts/docker/build_release_sdk_image.sh`). On Windows, Git Bash is the one host tool `provision` cannot install; it logs how to install Git for Windows.
- **Release binaries:** <https://github.com/DreadLord025/StardewMAPI-nx/releases>.
- **First run:** the binary extracts its embedded runtime payload into the per-user data folder and reuses it afterwards: `%LOCALAPPDATA%\StardewMAPI-nx\runtime\<hash>` on Windows, `$XDG_DATA_HOME/StardewMAPI-nx/runtime/<hash>` (absolute `XDG_DATA_HOME` only) or `~/.local/share/StardewMAPI-nx/runtime/<hash>` on Linux, and `~/Library/Application Support/StardewMAPI-nx/runtime/<hash>` on macOS. Delete that folder to undo; old hash folders are not cleaned up automatically.

### Windows

#### Windows — GUI (recommended)

1. **Download** `StardewMAPI.nx.Builder.exe` from the [releases page](https://github.com/DreadLord025/StardewMAPI-nx/releases) into any folder.
2. **Start it** with a double-click. The exe is unsigned, so SmartScreen may warn on first launch. With no arguments it opens the Builder window and extracts the embedded runtime to `%LOCALAPPDATA%\StardewMAPI-nx\runtime\<hash>`.
3. **Fill in the left settings sheet:**
   - **Folders:** *Stardew Valley game folder* — the desktop install with `Stardew Valley.exe`, `Stardew Valley.dll`, `MonoGame.Framework.dll` and `Content/`; *Mods folder (optional)* — subfolders are SMAPI mods with `manifest.json`; choosing a folder scans the mods and writes the result to the build log, leave it empty to build without mods; *Output folder* and *Work / cache folder* — keep both outside the repository (the work folder is reused between builds unless *Fresh prepare* is checked).
   - **Output:** *Output type* — `Single-file NSP (install from the home menu)` or `SD package (NRO + sdcard/ layout)`; *Version string* — default `1.00`, recorded in manifests, the file name and the NACP.
   - **Build profile:** *AOT mode* — `Fast` (default, standard Mono AOT, shorter build) or `Optimized` (LLVM AOT + Mono generic dedup: the AOT stage takes much longer and produces smaller, faster code); *Fast JSON saves* (`--json-saves`) — **on by default** (typed `SJ01` + zlib JSON main save; legacy XML/zlib saves still load, `SaveGameInfo` stays XML).
   - **Mods** (enabled once a Mods folder is selected): *Mod AOT inputs* — `Full` (default, all mod assemblies) or `Minimal` (trimmed set).
   - **Build options:** *Generate ContentReaders.dll automatically*; *Fresh prepare* (re-run prepare from scratch, `--fresh`); *Transcode XNB LZX → LZ4* (off by default; faster asset decoding on the Switch, larger NSP); *Performance logging* (off by default; enables `--fps-profile` and `--save-timing` lines in the launcher log); *Docker (aot / link / nsp stages)* — `Auto`, `Force Docker`, `Disable Docker`; *Content root* (optional, e.g. `romfs:/Content`; NSP builds already default to it).
   - **NSP metadata** (NSP output only): *prod.keys* — path only, the contents are never shown, logged, copied or stored; *Title ID* — default `0100535444570000` (homebrew range); *Title name*; *Icon* — 256×256 JPEG (default bundled `scripts/nsp/icon-256.jpg`). The author is always `DreadLord025` (there is no author field).
   - **Advanced** (under *Show advanced options*): *Link inputs folder*, *Docker image*, *CLI DLL override*, *Repository root override*.
4. **Click Run preflight.** When tools are missing it runs provisioning first, then checks everything and lists OK / WARN / FAIL / SKIP rows with `Fix:` hints; fix FAIL rows and re-run. On Windows:
   - .NET SDK 11.0.101 and Python 3.12.16 are installed portably into `%LOCALAPPDATA%\StardewMAPI-nx\tools`.
   - If Docker is missing, the Docker Desktop installer is downloaded to `%LOCALAPPDATA%\StardewMAPI-nx\downloads` and run with `install --quiet --accept-license` — this needs administrator rights. Start Docker Desktop afterwards (sometimes after a sign-out or reboot). Without admin rights the log prints the installer path and manual steps.
   - When Docker is reachable and the image is missing, `bash scripts/docker/build_release_sdk_image.sh` builds `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` (requires Git Bash `bash` on `PATH`).
5. **Click Build.** The right panel shows stage chips (`prepare → patch → [bake] → aot → link → package [→ nsp]`; `bake` appears when a Mods folder is set) and streams the live log. Use **Cancel build**, **Open output folder**, **Open stage logs** and **Copy output path** as needed.
6. **Collect the result:** NSP builds write `<output>\StardewMAPI-nx-<version>.nsp` plus `nsp-manifest.json`; SD builds write `<output>\sdcard\`; both write `<output>\build-manifest.json` (and keep `build-plan.json`). Per-stage logs are in `<workdir>\logs\<stage>.log`.
7. **Install on the Switch** — see [Installing on the Switch](#install-switch).

#### Windows — CLI

`StardewMAPI.nx.Builder.exe` is the GUI; the CLI binary `stardewmapi-nx.exe` lives inside its embedded runtime payload. Extract it once and call it from PowerShell:

```powershell
# Extract the runtime payload; the runtime lands in <dir>\<hash12>\
.\StardewMAPI.nx.Builder.exe --extract-runtime "$env:LOCALAPPDATA\StardewMAPI-nx\runtime-manual"

# Locate the bundled CLI: <dir>\<hash12>\bin\stardewmapi-nx.exe
$cli = Get-ChildItem "$env:LOCALAPPDATA\StardewMAPI-nx\runtime-manual" -Directory |
  ForEach-Object { Join-Path $_.FullName "bin\stardewmapi-nx.exe" } |
  Select-Object -First 1
& $cli --version
```

Then run the CLI with `& $cli ...`. `provision` works directly; set `STARDEWMAPI_NX_PROVISION=1` if you also want `doctor`/`build` to auto-provision missing tools like the GUI does:

```powershell
$env:STARDEWMAPI_NX_PROVISION = "1"   # optional: auto-provision before doctor/build
& $cli provision --dry-run            # show what is missing / would be installed, change nothing
& $cli provision                      # download and configure missing tools + build the toolchain image

& $cli doctor --game "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" --mods "C:\Mods"
& $cli game inspect --path "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" --mods "C:\Mods"
& $cli mods validate --mods "C:\Mods" --json -

# Build a modded NSP (drop --nsp --keys for an SD-card package)
& $cli build `
  --game-dir "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" `
  --mods-dir "C:\Mods" `
  --workdir "$env:USERPROFILE\.cache\stardewmapi-nx" `
  --out-dir "$env:USERPROFILE\.cache\stardewmapi-nx\out" `
  --json-saves --nsp --keys "$env:USERPROFILE\.switch\prod.keys" --aot-mode optimized
```

From a source checkout, use the PowerShell wrapper or `dotnet run` instead:

```powershell
.\tools\stardewmapi-nx.ps1 build --game-dir "..." --mods-dir "..." --workdir "..." --out-dir "..." --json-saves --dry-run
dotnet run --project src\StardewMAPI.Nx.Cli -- build --game-dir "..." --mods-dir "..." --workdir "..." --out-dir "..."
```

A source checkout needs the .NET 11 SDK and the host tools (`bash`, Python, Docker + toolchain image); automatic provisioning is on for release binaries and can be enabled for a checkout with `STARDEWMAPI_NX_PROVISION=1`.

### Linux

#### Linux — GUI

1. **Download** `stardewmapi-nx-linux-x64` from the [releases page](https://github.com/DreadLord025/StardewMAPI-nx/releases).
2. **Make it executable and start it:**
   ```bash
   chmod +x stardewmapi-nx-linux-x64
   ./stardewmapi-nx-linux-x64
   ```
   With no arguments it opens the Builder window (Avalonia) and extracts the embedded runtime to `$XDG_DATA_HOME/StardewMAPI-nx/runtime/<hash>` (absolute `XDG_DATA_HOME` only) or `~/.local/share/StardewMAPI-nx/runtime/<hash>`.
3. **Fill in the left settings sheet:**
   - **Folders:** *Stardew Valley game folder* — the desktop install with `Stardew Valley.dll`, `MonoGame.Framework.dll` and `Content/`; *Mods folder (optional)* — subfolders are SMAPI mods with `manifest.json`; choosing a folder scans the mods and writes the result to the build log, leave it empty to build without mods; *Output folder* and *Work / cache folder* — keep both outside the repository (the work folder is reused between builds unless *Fresh prepare* is checked).
   - **Output:** *Output type* — `Single-file NSP (install from the home menu)` or `SD package (NRO + sdcard/ layout)`; *Version string* — default `1.00`, recorded in manifests, the file name and the NACP.
   - **Build profile:** *AOT mode* — `Fast` (default, standard Mono AOT, shorter build) or `Optimized` (LLVM AOT + Mono generic dedup: the AOT stage takes much longer and produces smaller, faster code); *Fast JSON saves* (`--json-saves`) — **on by default** (typed `SJ01` + zlib JSON main save; legacy XML/zlib saves still load, `SaveGameInfo` stays XML).
   - **Mods** (enabled once a Mods folder is selected): *Mod AOT inputs* — `Full` (default, all mod assemblies) or `Minimal` (trimmed set).
   - **Build options:** *Generate ContentReaders.dll automatically*; *Fresh prepare* (re-run prepare from scratch, `--fresh`); *Transcode XNB LZX → LZ4* (off by default; faster asset decoding on the Switch, larger NSP); *Performance logging* (off by default; enables `--fps-profile` and `--save-timing` lines in the launcher log); *Docker (aot / link / nsp stages)* — `Auto`, `Force Docker`, `Disable Docker`; *Content root* (optional, e.g. `romfs:/Content`; NSP builds already default to it).
   - **NSP metadata** (NSP output only): *prod.keys* — path only, the contents are never shown, logged, copied or stored; *Title ID* — default `0100535444570000` (homebrew range); *Title name*; *Icon* — 256×256 JPEG (default bundled `scripts/nsp/icon-256.jpg`). The author is always `DreadLord025` (there is no author field).
   - **Advanced** (under *Show advanced options*): *Link inputs folder*, *Docker image*, *CLI DLL override*, *Repository root override*.
4. **Click Run preflight.** When tools are missing it runs provisioning first, then checks everything and lists OK / WARN / FAIL / SKIP rows with `Fix:` hints; fix FAIL rows and re-run. On Linux:
   - .NET SDK 11.0.101 and Python 3.12.16 are installed portably into `$XDG_DATA_HOME/StardewMAPI-nx/tools` (or `~/.local/share/StardewMAPI-nx/tools`).
   - An existing Docker or Podman is used; if neither is available, portable rootless Podman 6.2.1 is installed under `<data>/tools/podman` with no sudo needed. If it cannot run on the machine, the log prints manual steps and preflight reports the failure.
   - The toolchain image `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` is built via `scripts/docker/build_release_sdk_image.sh` when missing.
5. **Click Build.** The right panel shows stage chips (`prepare → patch → [bake] → aot → link → package [→ nsp]`; `bake` appears when a Mods folder is set) and streams the live log. Use **Cancel build**, **Open output folder**, **Open stage logs** and **Copy output path** as needed.
6. **Collect the result:** NSP builds write `<output>/StardewMAPI-nx-<version>.nsp` plus `nsp-manifest.json`; SD builds write `<output>/sdcard/`; both write `<output>/build-manifest.json` (and keep `build-plan.json`). Per-stage logs are in `<workdir>/logs/<stage>.log`.
7. **Install on the Switch** — see [Installing on the Switch](#install-switch).

#### Linux — CLI

The same binary is both GUI and CLI: no arguments opens the Builder, any arguments run the CLI (delegated to the bundled `bin/stardewmapi-nx`). `--help` and `--version` are answered in-process without extracting the runtime.

```bash
chmod +x stardewmapi-nx-linux-x64
./stardewmapi-nx-linux-x64 --version
./stardewmapi-nx-linux-x64 provision --dry-run     # show what is missing / would be installed
./stardewmapi-nx-linux-x64 provision               # download/configure missing tools + build the toolchain image

./stardewmapi-nx-linux-x64 doctor --game "$HOME/Stardew Valley" --mods "$HOME/Stardew Mods"
./stardewmapi-nx-linux-x64 game inspect --path "$HOME/Stardew Valley" --mods "$HOME/Stardew Mods"
./stardewmapi-nx-linux-x64 mods validate --mods "$HOME/Stardew Mods" --json -

# Modded NSP
./stardewmapi-nx-linux-x64 build \
  --game-dir "$HOME/Stardew Valley" \
  --mods-dir "$HOME/Stardew Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --nsp --keys "$HOME/.switch/prod.keys" --aot-mode optimized

# SD-card package instead: same command without --nsp --keys
./stardewmapi-nx-linux-x64 build \
  --game-dir "$HOME/Stardew Valley" \
  --mods-dir "$HOME/Stardew Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --aot-mode optimized
```

Add `--dry-run` to print the planned stages without writing anything; `--help` or `build --help` lists every option. From a source checkout, use `tools/stardewmapi-nx.sh` or `dotnet run --project src/StardewMAPI.Nx.Cli -- ...`.

### macOS

#### macOS — GUI

1. **Download** `stardewmapi-nx-macos-arm64` (Apple Silicon) or `stardewmapi-nx-macos-x64` (Intel) from the [releases page](https://github.com/DreadLord025/StardewMAPI-nx/releases).
2. **Make it executable and start it:**
   ```bash
   chmod +x stardewmapi-nx-macos-arm64
   ./stardewmapi-nx-macos-arm64
   ```
   The release is ad-hoc signed. If Gatekeeper blocks it, right-click the binary → **Open** (confirm once), or remove the quarantine attribute: `xattr -dr com.apple.quarantine stardewmapi-nx-macos-arm64`. With no arguments it opens the Builder window (Avalonia) and extracts the embedded runtime to `~/Library/Application Support/StardewMAPI-nx/runtime/<hash>`.
3. **Fill in the left settings sheet:**
   - **Folders:** *Stardew Valley game folder* — the desktop install with `Stardew Valley.dll`, `MonoGame.Framework.dll` and `Content/`; *Mods folder (optional)* — subfolders are SMAPI mods with `manifest.json`; choosing a folder scans the mods and writes the result to the build log, leave it empty to build without mods; *Output folder* and *Work / cache folder* — keep both outside the repository and under `/Users` so Docker Desktop / Colima can mount them (the work folder is reused between builds unless *Fresh prepare* is checked).
   - **Output:** *Output type* — `Single-file NSP (install from the home menu)` or `SD package (NRO + sdcard/ layout)`; *Version string* — default `1.00`, recorded in manifests, the file name and the NACP.
   - **Build profile:** *AOT mode* — `Fast` (default, standard Mono AOT, shorter build) or `Optimized` (LLVM AOT + Mono generic dedup: the AOT stage takes much longer and produces smaller, faster code); *Fast JSON saves* (`--json-saves`) — **on by default** (typed `SJ01` + zlib JSON main save; legacy XML/zlib saves still load, `SaveGameInfo` stays XML).
   - **Mods** (enabled once a Mods folder is selected): *Mod AOT inputs* — `Full` (default, all mod assemblies) or `Minimal` (trimmed set).
   - **Build options:** *Generate ContentReaders.dll automatically*; *Fresh prepare* (re-run prepare from scratch, `--fresh`); *Transcode XNB LZX → LZ4* (off by default; faster asset decoding on the Switch, larger NSP); *Performance logging* (off by default; enables `--fps-profile` and `--save-timing` lines in the launcher log); *Docker (aot / link / nsp stages)* — `Auto`, `Force Docker`, `Disable Docker`; *Content root* (optional, e.g. `romfs:/Content`; NSP builds already default to it).
   - **NSP metadata** (NSP output only): *prod.keys* — path only, the contents are never shown, logged, copied or stored; *Title ID* — default `0100535444570000` (homebrew range); *Title name*; *Icon* — 256×256 JPEG (default bundled `scripts/nsp/icon-256.jpg`). The author is always `DreadLord025` (there is no author field).
   - **Advanced** (under *Show advanced options*): *Link inputs folder*, *Docker image*, *CLI DLL override*, *Repository root override*.
4. **Click Run preflight.** When tools are missing it runs provisioning first, then checks everything and lists OK / WARN / FAIL / SKIP rows with `Fix:` hints; fix FAIL rows and re-run. On macOS:
   - .NET SDK 11.0.101 and Python 3.12.16 are installed portably into `~/Library/Application Support/StardewMAPI-nx/tools`.
   - An existing `docker`, `podman` or `colima` is used. With Homebrew, missing `docker`/`colima` are installed via `brew install docker colima` and started with `colima start --cpu 4 --memory 8`. Without Homebrew the log prints the Homebrew command and the Docker Desktop `.dmg` link (no automatic administrator install). Start the container runtime before building.
   - The toolchain image `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` is built via `scripts/docker/build_release_sdk_image.sh` when missing.
5. **Click Build.** The right panel shows stage chips (`prepare → patch → [bake] → aot → link → package [→ nsp]`; `bake` appears when a Mods folder is set) and streams the live log. Use **Cancel build**, **Open output folder**, **Open stage logs** and **Copy output path** as needed.
6. **Collect the result:** NSP builds write `<output>/StardewMAPI-nx-<version>.nsp` plus `nsp-manifest.json`; SD builds write `<output>/sdcard/`; both write `<output>/build-manifest.json` (and keep `build-plan.json`). Per-stage logs are in `<workdir>/logs/<stage>.log`.
7. **Install on the Switch** — see [Installing on the Switch](#install-switch).

#### macOS — CLI

The same binary is both GUI and CLI: no arguments opens the Builder, any arguments run the CLI (delegated to the bundled `bin/stardewmapi-nx`). Use `stardewmapi-nx-macos-arm64` on Apple Silicon or `stardewmapi-nx-macos-x64` on Intel; `--help` and `--version` are answered in-process without extracting the runtime.

```bash
chmod +x stardewmapi-nx-macos-arm64
./stardewmapi-nx-macos-arm64 --version
./stardewmapi-nx-macos-arm64 provision --dry-run     # show what is missing / would be installed
./stardewmapi-nx-macos-arm64 provision               # download/configure missing tools + build the toolchain image

./stardewmapi-nx-macos-arm64 doctor --game "$HOME/Stardew Valley" --mods "$HOME/Stardew Mods"
./stardewmapi-nx-macos-arm64 game inspect --path "$HOME/Stardew Valley" --mods "$HOME/Stardew Mods"
./stardewmapi-nx-macos-arm64 mods validate --mods "$HOME/Stardew Mods" --json -

# Modded NSP
./stardewmapi-nx-macos-arm64 build \
  --game-dir "$HOME/Stardew Valley" \
  --mods-dir "$HOME/Stardew Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --nsp --keys "$HOME/.switch/prod.keys" --aot-mode optimized

# SD-card package instead: same command without --nsp --keys
./stardewmapi-nx-macos-arm64 build \
  --game-dir "$HOME/Stardew Valley" \
  --mods-dir "$HOME/Stardew Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --json-saves --aot-mode optimized
```

Add `--dry-run` to print the planned stages without writing anything; `--help` or `build --help` lists every option. From a source checkout, use `tools/stardewmapi-nx.sh` or `dotnet run --project src/StardewMAPI.Nx.Cli -- ...`.

### CLI options, results and exit codes (all platforms)

The CLI help (`--help`, `build --help`, `provision --help`, ...) lists the options and defaults. Common options:

| Option | Meaning |
| --- | --- |
| `--game-dir <dir>` (aliases `--game`, `--path`) | Stardew Valley install folder. |
| `--mods-dir <dir>` (alias `--mods`) | Mod root folder; `build`/`plan` accept one root (multiple roots fail with `MULTIPLE_MODS_ROOTS`); baked when present. |
| `--workdir <dir>` | Work/cache directory for the stages (default `~/.cache/stardewmapi-nx`). |
| `--out-dir <dir>` (aliases `--output`, `-o`) | Output directory for `build-manifest.json`, `nsp-manifest.json`, the `.nsp` or `sdcard/` (default: `STARDEWMAPI_NX_OUT_DIR` or `<workdir>/dist`). |
| `--nsp` / `--keys <path>` | Run the NSP packaging stage; `prod.keys` path (read-only, never copied or printed). |
| `--json-saves` | Generate `SaveSerialization.dll` and switch the main save to typed JSON (`SJ01` + zlib). |
| `--no-bake` | Skip the bake stage even when mods are present. |
| `--aot-mode fast\|optimized` | AOT profile: `fast` (default) or `optimized` (LLVM AOT + generic dedup; slower build, smaller/faster code). |
| `--lz4-xnb` | Transcode XNB payloads LZX → raw LZ4 at package/NSP time (off by default). |
| `--perf-logging` / `--no-perf-logging` | Force or disable stage_patch performance diagnostics (`--fps-profile` + `--save-timing`); the CLI help notes these are on by default for direct CLI builds, while GUI builds pass `--no-perf-logging` unless *Performance logging* is enabled. |
| `--docker` / `--no-docker` | Force or disable Docker wrapping of the aot/link/nsp stages (default: auto - Docker on Windows/macOS, and on Linux without both devkitPro and mono-nx SDK). |
| `--fresh` | Re-run prepare from scratch (`stage_prepare.sh --clean`). |
| `--json`, `--dry-run`, `--help`, `--version` | JSON output, print the plan without writing anything, help, version. |

**Results:** `<output>/StardewMAPI-nx-<version>.nsp` + `nsp-manifest.json`, or `<output>/sdcard/`; `<output>/build-manifest.json` and `build-plan.json`; stage logs in `<workdir>/logs/<stage>.log`.

**Exit codes:** `0` success; `1` error / invalid input (including download, checksum, extract or image-build failure and failed validation); `2` usage error (bad arguments or unknown command); `3` missing prerequisite or manual action required (for example a Docker daemon that is not running); a failing build stage propagates its own non-zero exit code.

<a id="install-switch"></a>

### Installing on the Switch (all platforms)

**Option A — single-file NSP.** On a CFW console with signature patches (sys-patch/sigpatches), install `<output>/StardewMAPI-nx-<version>.nsp` with DBI over MTP, then launch the new homebrew application from the home menu. The NSP installs like a normal homebrew app and embeds Content, Mods and `smapi-internal` in its RomFS.

**Option B — SD-card package.** Copy the contents of `<output>/sdcard/` to the root of the SD card so that you get `/switch/StardewMAPI-nx.nro` and `/switch/StardewMAPI-nx/...`, then launch `/switch/StardewMAPI-nx.nro` from hbmenu.

**First launch and runtime data (both options):**

- On first launch the launcher mirrors embedded data into `/switch/StardewMAPI-nx/` where needed: for NSP builds, the embedded `Mods/` and `smapi-internal/` are copied from the NSP RomFS to the SD card (later runs skip the copy when the embedded tree is unchanged), and `Content/ContentHashes.json` is mirrored to `/switch/StardewMAPI-nx/Content/` while the Content itself is read from RomFS. SD packages already carry `Content/`, `Mods/` and `smapi-internal/` under `/switch/StardewMAPI-nx/`.
- Existing Switch saves from the console's official save data are imported on first launch.
- Data and saves live in `/switch/StardewMAPI-nx/home/`; logs in `/switch/StardewMAPI-nx/logs/`, with one launcher log per run at `logs/launcher/launcher-*.log`; SMAPI save backups in `/switch/StardewMAPI-nx/save-backups/`.
- Optional `/switch/StardewMAPI-nx/managed.env` (one `KEY=VALUE` per line) overrides runtime tuning without rebuilding.

<a id="roadmap"></a>

## Roadmap

The project is stable at 1.1.3-hotfix. Future work is incremental: larger mod collections and more dynamic Harmony/transpiler patterns, further loading and frame-time tuning, and general polish.

<a id="credits"></a>

## Acknowledgements

Special thanks to all original authors:

- **Eric "ConcernedApe" Barone** and the Stardew Valley team — for the game.
- **Pathoschild and the SMAPI contributors** — for SMAPI, its toolkit and modding ecosystem.
- **jackson-72811** — for the original Switch-Smapi project that started this port.
- **Sickhead Games** and **The MonoGame team** — for MonoGame and its console/Vulkan backends.
- **Atmosphere-NX and UltraNX (redraz)** — for the CFW/homebrew ecosystem used for hardware validation.
- **devkitPro, libnx, switch-tools, Mesa / NVK, SDL2 and FAudio contributors** — for the open homebrew toolchain.
- **Andreas Pardeike and the Harmony / MonoMod contributors** — for Harmony and runtime patching.
- **exelix11 and JohnUzoka** — for mono-nx / dotnet_runtime; **pixelomer and zxkzxx** — for independent mono-nx LLVM AOT work and Stardew-on-Switch research.
- **masagrator** — for SaltyNX and the NX-FPS shared-block protocol.
- **StardewModders, NeXium emulator developers, rlaphoenix (hacBrewPack) and SciresM (hactool)** — for reference assemblies, emulator tooling and NSP packaging.
- All mod authors, testers and contributors in the Stardew Valley and Switch homebrew communities.

The Switch-Smapi fork in `external/Switch-Smapi` is embedded as a plugin (SMAPI no-JIT compatibility layer, `0Harmony` facade, mod semantics), not as an Atmosphère system module.

<a id="docs"></a>

## Documentation

- [Architecture](docs/ARCHITECTURE.md) — components, pipeline, runtime stack, constraints.
- [Forks and upstream projects](docs/FORKS.md) — published foundation forks, changes, upstream links.
- [Third-party notices](THIRD_PARTY_NOTICES.md) — licenses and upstream links.
- [Build scripts README](scripts/README.md) and [GUI README](src/StardewMAPI.Nx.Gui/README.md) — stages, options, manifests and exit codes.
- [System design](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) and [bring-up log](docs/plans/2026-12-19-initial-plan.md).
- Research and performance notes in [`docs/research/`](docs/research/).

<a id="license"></a>

## License and legal

- **Project license:** [MIT](LICENSE) (Copyright © 2026 DreadLord025). Third-party components keep their own licenses — see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) and [docs/FORKS.md](docs/FORKS.md).
- **No proprietary material:** this repository and its releases contain no Stardew Valley game files or assets, no mod binaries, no Nintendo SDKs, no Sickhead BRUTE, no console keys (`prod.keys`) and no title keys.
- **Homebrew only:** unsigned NSPs need a CFW/homebrew-enabled console with signature patches. The project is for lawful personal use with a game you own, not for piracy or redistribution of game content.
