**English** | [Русский](README.ru.md) | [Українська](README.uk.md) | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**An offline homebrew builder that turns your own desktop copy of Stardew Valley and your SMAPI mods into a self-contained Nintendo Switch application — compiled ahead of time, no JIT, on an open Vulkan stack.**

[![Status](https://img.shields.io/badge/status-early%20preview-F59E0B?style=for-the-badge)](#roadmap)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux%20%7C%20macOS-3B82F6?style=for-the-badge)](#quick-start)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#how-it-works)

</div>

StardewMAPI-nx is an independent research and homebrew project for personal use. It never touches the official eShop title and ships no game files, mod binaries or console keys: you supply your own legally owned desktop game, your mods and your console. Builds are SMAPI-only: the game and the supported mod set are compiled together into one image.

<a id="features"></a>

## What it gives you

### Mods without a JIT: baking and ahead-of-time compilation

A Switch homebrew application has no JIT and no interpreter, so the game and its mods must be compiled ahead of time. The builder analyzes each mod statically, applies supported Harmony patches and API proxies at build time, bakes the mod set together with a no-JIT SMAPI into the image, and compiles everything for the console's CPU. Modules are compiled with LLVM for the best native code; if Mono's LLVM backend cannot compile a particular module, that module automatically falls back to the standard Mono AOT backend — it is still fully ahead-of-time, with no JIT. Mods then run at native speed — the trade-off is that changing the mod set means rebuilding.

### Graphics: Vulkan through Mesa NVK

The desktop game renders through MonoGame, whose native Vulkan backend fits a static ahead-of-time build well; the homebrew SDL2 port only offers OpenGL ES, which would mean swapping the renderer. Mesa's open NVK driver gives the console a real Vulkan implementation that presents through the system display surface, so the game keeps its desktop rendering path on fully open-source components, with no proprietary graphics API.

### Display: docked, handheld and Full HD

The game draws its UI on a fixed logical canvas, while the real output adapts to how the console is used: 1080p when docked, 720p in handheld, with Full HD also selectable in the game. Dock and handheld changes are detected at runtime and the output follows; the system compositor does the final scaling when needed. The result is a sharp picture on a TV and consistent UI scaling in every window mode.

### Saves: a typed format and official save import

The original save path is reflection-based XML, which is slow without a JIT. The builder instead generates a typed serializer for the save model, including mod-added types, and stores saves as compressed JSON with staged parallel decoding: reading the data, applying changes and writing are separate steps, and the heaviest parts are decoded in parallel. Saves load and write noticeably faster while staying readable. Existing XML saves still load, and the load-menu summary stays XML. Official Switch saves are imported read-only at launch from the console's save data or a backup folder; the console is never written to, and export back is not implemented.

### Faster loading and frame times

Assets are prefetched and decompressed in the background while the title screen is up, decoded payloads are cached and reused, and the heaviest load steps are spread over the console's idle cores. Common content files can be recompressed offline to LZ4 (off by default): it trades a roughly 20% larger content package for much faster decoding, cutting XNB decode time by about 18% and first load by about 8%, while reload and gameplay stay within noise. On the frame side, the sprite batch and rendering runtime hot paths were tuned (cached descriptors and buffers, batched uploads, fewer per-draw allocations), with an optional built-in FPS counter and frame profiler for measuring the result.

### Switch integration

- **System keyboard:** every in-game text field opens the Switch's own on-screen keyboard instead of the desktop-style overlay.
- **Controller glyphs:** prompts show Switch button glyphs with labels remapped to the console's physical layout; the artwork already exists in the desktop content, and an optional overlay can be built from your own dump.
- **Audio and rumble:** XACT music and sound run through FAudio on SDL2, and HD rumble uses the console's HID vibration.

### GUI and CLI

The same offline pipeline has two front ends: a cross-platform command-line tool (`stardewmapi-nx`) with environment checks, static mod analysis, a read-only build plan and one-command builds; and a Windows desktop builder app with the same options, pre-flight checks and a live, status-coloured log.

### SD card layout

All runtime data lives in one folder next to the NRO, `/switch/StardewMAPI-nx/`: saves and configuration in `home/`, mods and SMAPI data from the build, launcher logs, temporary files and imported official saves. Nothing is scattered elsewhere on the card, and data from older layouts is not migrated.

<a id="how-it-works"></a>

## How it works

1. **Prepare** — validate the desktop game folder and the mods, then copy your inputs into a work directory outside the repository.
2. **Patch** — rewrite the game's IL for the console: stub desktop services, point text input at the system keyboard, pick Switch glyphs, register baked content readers, select the content root, and swap in the compatible MonoGame build.
3. **Bake** — analyze the mods, apply supported Harmony patches offline, generate API proxies and a baked mod catalog, and assemble no-JIT SMAPI, the managed mod content decoder and the mods into one entry assembly.
4. **AOT** — trim unused code and compile the game, runtime, SMAPI and mods ahead of time for the console's CPU; the hot code can use the LLVM backend and generic deduplication to shrink the result.
5. **Link** — link the native launcher, Mono runtime, graphics/audio libraries and compiled objects into the homebrew NRO. An optional packaging stage assembles an unsigned homebrew NSP with embedded content and icon.

Every stage runs offline; the heavy stages run inside a containerised toolchain, so the host only needs the CLI and Docker. On the console a small native launcher prepares the environment, imports the official save if requested, and starts the precompiled runtime.

<a id="quick-start"></a>

## Quick start

**Requirements:** Windows, Linux or macOS host (Docker for the Linux toolchain), the .NET SDK, Git with submodules, your own desktop copy of Stardew Valley 1.6.x, your mods, and `prod.keys` from your own console for an NSP build only. The single-file Linux and macOS releases provision their own tools (see [Linux](#linux) and [macOS](#macos)).

```bash
# One-time: build the toolchain image, then build a modded NSP
# (drop --nsp/--keys for an SD card NRO package)
bash scripts/docker/build_release_sdk_image.sh
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

- `stardewmapi-nx doctor` checks that the host is ready, and `--help` lists every option.
- Windows GUI: build `src/StardewMAPI.Nx.Gui/StardewMAPI.Nx.Gui.csproj` and run `StardewMAPI.nx.Builder.exe` from the output folder.
- Deploy: install the `.nsp` with DBI over MTP on a CFW console, or copy `sdcard/` (the NRO and the `/switch/StardewMAPI-nx/` folder) to the SD card and launch the NRO from hbmenu in full-memory/title-takeover mode. Runtime logs are written to `/switch/StardewMAPI-nx/logs/`.

<a id="linux"></a>

### Linux

Download the single-file Linux release binary `stardewmapi-nx-linux-x64` (no separate .NET or payload files needed), then run:

```bash
chmod +x stardewmapi-nx-linux-x64
./stardewmapi-nx-linux-x64 doctor
./stardewmapi-nx-linux-x64 build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

- The binary carries the whole build pipeline inside itself and extracts it on first use into `~/.local/share/StardewMAPI-nx/` (`$XDG_DATA_HOME/StardewMAPI-nx/` when set); later runs reuse the extracted copy.
- On the first `doctor`/`build` (and for `./stardewmapi-nx-linux-x64 provision`), missing host tools are detected and installed automatically into `~/.local/share/StardewMAPI-nx/tools/`: portable .NET SDK 11.0.101, Python 3, a rootless container runtime (existing Docker/Podman, or portable Podman when none is installed) and the `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` image (built with `scripts/docker/build_release_sdk_image.sh`). The log shows what is missing, what is being downloaded/built, where it is installed and its checksum; no sudo is needed and the installed directories can simply be deleted to undo. `--no-provision` or `STARDEWMAPI_NX_NO_PROVISION=1` skips this step; when provisioning cannot finish, `doctor` still prints its check table and `build` stops with the provisioning exit code.
- You still supply the user-specific inputs: your own Stardew Valley folder, your mods, `prod.keys` for an NSP build, and a container runtime that can actually run containers for the `aot`/`link`/`nsp` stages (or `--no-docker` with a native toolchain). If the portable rootless runtime cannot start on the machine, the log prints exact manual install instructions instead of waiting for input.

<a id="macos"></a>

### macOS

The single-file macOS build needs no pre-installed .NET SDK, Python or Docker. Download `stardewmapi-nx-macos-arm64` (Apple Silicon) or `stardewmapi-nx-macos-x64` (Intel), then:

```bash
chmod +x stardewmapi-nx-macos-arm64
xattr -d com.apple.quarantine stardewmapi-nx-macos-arm64   # only if Gatekeeper blocks the ad-hoc signed binary
./stardewmapi-nx-macos-arm64 doctor
./stardewmapi-nx-macos-arm64 build \
  --game-dir "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley" \
  --mods-dir "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

- On the first `doctor` or `build` the binary extracts its embedded runtime to `~/Library/Application Support/StardewMAPI-nx/runtime/<hash>/` and downloads missing portable tools into `~/Library/Application Support/StardewMAPI-nx/` (delete that folder to undo): the pinned .NET 11 SDK, Python 3 (only when `python3` is missing), Colima + the Docker CLI via Homebrew when no Docker daemon is reachable, and the `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` image. The log states what is missing, that it is installed automatically now, and where it is stored.
- Steps that need admin rights or a GUI (for example no Homebrew: Docker Desktop `.dmg`) print the exact commands/URL and the remaining checks continue. Run `./stardewmapi-nx-macos-arm64 provision` (`setup`) any time to provision explicitly; `STARDEWMAPI_NX_NO_PROVISION=1` disables it.
- You only supply your own game folder, mods and `prod.keys` for NSP output. Build the bundles from a checkout with `bash scripts/build_release_macos.sh`; details in [`docs/research/release-macos.md`](docs/research/release-macos.md).

<a id="roadmap"></a>

## Roadmap

- **Loading and framerate:** keep splitting load work over idle cores and tuning frame hot paths for larger mod sets.
- **Mods at scale:** dozens of code mods, transpilers and dynamic Harmony patches.
- **Display and polish:** dock/undock checks at runtime, GUI polish, final rebuilds and release.
- **Runtime foundation:** move from the validated .NET generation to the current .NET LTS (both forks already carry a preview port).

<a id="credits"></a>

## Acknowledgements

**Special thanks to all original authors:**

- **Eric "ConcernedApe" Barone** and the Stardew Valley team — for creating Stardew Valley.
- **Pathoschild and the SMAPI contributors** — for SMAPI, its toolkit, documentation and modding ecosystem.
- **jackson-72811** — for the original Switch-Smapi project that started this port.
- **Sickhead Games** — for MonoGame console ports and BRUTE (the official Switch build uses BRUTE; this project does not use their proprietary tools).
- **The MonoGame team** — for MonoGame and the DesktopVK/Vulkan backend.
- **Atmosphere-NX and UltraNX (redraz)** — for the CFW/homebrew ecosystem used for hardware validation.
- **devkitPro, libnx, switch-tools, Mesa / NVK, SDL2 and FAudio contributors** — for the open homebrew toolchain.
- **Andreas Pardeike (pardeike) and the Harmony / MonoMod contributors** — for Harmony and runtime patching.
- **exelix11 (mono-nx, dotnet_runtime libnx port) and JohnUzoka (mono-nx / terrabuilder-nx)** — for proving .NET games can run on Switch homebrew through Mono AOT; our improvements to the foundation are published as forks of their work ([`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx), [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime)), see [`docs/FORKS.md`](docs/FORKS.md).
- **pixelomer and zxkzxx** — for independent mono-nx LLVM AOT and release-build work and a Stardew-on-Switch port.
- **StardewModders, the NeXium emulator developers, rlaphoenix (hacBrewPack) and SciresM (hactool)** — for reference assemblies, the open-source Switch emulator used in the dev loop, and NSP packaging and validation tooling.
- All mod authors, testers and contributors in the Stardew Valley and Switch homebrew communities.

The **Switch-Smapi fork** in [`external/Switch-Smapi`](external/Switch-Smapi) is embedded as a plugin (SMAPI no-JIT compatibility layer, `0Harmony` facade, mod semantics), not as an Atmosphere bootstrap.

<a id="docs"></a>

## Documentation

- [Architecture](docs/ARCHITECTURE.md) — components, pipeline, runtime stack, constraints.
- [Forks and upstream projects](docs/FORKS.md) — published foundation forks, what changed, upstream links.
- [Third-party notices](THIRD_PARTY_NOTICES.md) — licenses and upstream links.
- [Build scripts README](scripts/README.md) and [GUI README](src/StardewMAPI.Nx.Gui/README.md) — stages, options, manifests and exit codes; builder form, preflight checks and settings.
- [System design](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) and [bring-up log](docs/plans/2026-12-19-initial-plan.md) — the original direction and the hardware record.
- Research notes in [`docs/research/`](docs/research/):
  - **Runtime, build and rendering:** [`monogame-vulkan.md`](docs/research/monogame-vulkan.md) · [`native-launcher.md`](docs/research/native-launcher.md) · [`mono-llvm-aot.md`](docs/research/mono-llvm-aot.md) · [`nsp-packaging.md`](docs/research/nsp-packaging.md)
  - **Mods and SMAPI:** [`smapi-nojit-implementation.md`](docs/research/smapi-nojit-implementation.md) · [`mod-bake-stage.md`](docs/research/mod-bake-stage.md) · [`transpiler-harmony.md`](docs/research/transpiler-harmony.md) · [`analyzer-gates.md`](docs/research/analyzer-gates.md) · [`mod-content-images.md`](docs/research/mod-content-images.md)
  - **Saves, loading and performance:** [`save-format-design.md`](docs/research/save-format-design.md) · [`save-load-performance.md`](docs/research/save-load-performance.md) · [`switch-save-compat.md`](docs/research/switch-save-compat.md) · [`asset-load-perf.md`](docs/research/asset-load-perf.md) · [`multicore-parallelism.md`](docs/research/multicore-parallelism.md) · [`fps-hotpaths.md`](docs/research/fps-hotpaths.md)
  - **Switch features:** [`docked-display.md`](docs/research/docked-display.md) · [`switch-osk.md`](docs/research/switch-osk.md) · [`switch-glyphs-overlay.md`](docs/research/switch-glyphs-overlay.md) · [`fps-counter.md`](docs/research/fps-counter.md)

<a id="license"></a>

## License and legal

- **Project license:** [MIT](LICENSE) (Copyright © 2026 DreadLord025). Third-party components keep their own licenses — see [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) and [`docs/FORKS.md`](docs/FORKS.md).
- **No proprietary material:** this repository and its releases contain no Stardew Valley game files or assets, no mod binaries, no Nintendo SDKs, no Sickhead BRUTE, no console keys (`prod.keys`/`title.keys`), no firmware and no dumps. You must own the game and supply your own inputs and keys; keys are read-only and never stored in the repository.
- **Homebrew only:** unsigned NSPs need a CFW/homebrew-enabled console with signature patches. The project is for lawful personal use with a game you own, not for piracy or redistribution of game content. Stardew Valley and Nintendo Switch are trademarks of their respective owners; this project is not affiliated with or endorsed by ConcernedApe, SMAPI, Sickhead Games, Nintendo or devkitPro.
