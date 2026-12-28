**English** | [Русский](README.ru.md) | [Українська](README.uk.md) | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**An offline homebrew builder that turns your own desktop copy of Stardew Valley and your SMAPI mods into a self-contained Nintendo Switch application — compiled ahead of time, no JIT required.**

[![Status](https://img.shields.io/badge/status-stable-22C55E?style=for-the-badge)](#roadmap)
[![Version](https://img.shields.io/badge/version-1.1.1-hotfix-3B82F6?style=for-the-badge)](https://github.com/DreadLord025/StardewMAPI-nx/releases/tag/v1.1.1-hotfix)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux%20%7C%20macOS-3B82F6?style=for-the-badge)](#quick-start)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#how-it-works)

</div>

StardewMAPI-nx is an independent homebrew project for personal use. It never touches the official eShop title and ships no game files, mod binaries or console keys: you point it at your own Stardew Valley 1.6.x install, your mods and (for NSP output) your `prod.keys`.

> **Status: stable, v1.1.1-hotfix.** Verified on a real Switch V2 (HOS 23.6.0, Atmosphère/UltraNX) with a 28-mod pack — including SMAPI, Content Patcher, Harmony mods, SVE, FTM, JSON saves and the system FPS counter.

<a id="features"></a>

## What it gives you

- **Mods without a JIT.** A Switch homebrew app has no JIT or interpreter, so the game, runtime, SMAPI and mods are compiled ahead of time. The builder statically analyzes each mod, applies supported Harmony patches and transpilers offline, generates API proxies, bakes a mod catalog and embeds a no-JIT SMAPI compatibility layer with a `0Harmony` facade.
- **Vulkan graphics through Mesa NVK.** The runtime is MonoGame DesktopVK on the static NVK Vulkan driver (`turbo-switch-vulkan`), with patched SDL2 and FAudio for audio, input and HD rumble.
- **Docked and handheld.** Fixed logical canvas with 1080p output when docked, 720p in handheld, and Full HD selectable in game options.
- **Saves that fit a console.** A generated typed JSON serializer replaces reflection-based XML for the main save (legacy XML/zlib saves still load), and existing Switch saves can be imported from the console on first launch.
- **Fast loading and smooth framerate.** See the highlights below.
- **Switch integration:** the real system on-screen keyboard for every text field, Switch controller glyphs, system FPS counter in Status Monitor / Horizon OC (via SaltyNX NX-FPS), and an optional SD file `managed.env` for runtime tuning without rebuilding.
- **GUI and CLI everywhere.** Single-file releases for Windows (WPF Builder), Linux and macOS (Avalonia Builder + the same binary as CLI) with embedded runtime payload and automatic provisioning of missing host tools.

### Performance and loading highlights (1.1.1-hotfix)

- **LLVM AOT + generic deduplication** on .NET 10 LTS: smaller and faster compiled code.
- **NPC update LOD:** NPCs, monsters and other characters in locations you are not currently in update at a reduced rate with scaled movement speed.
- **SMAPI hot paths:** dirty-tracked watchers, incremental inventory/chest snapshots, leaner event raising, and throttling of identical repeated mod errors so an outdated mod cannot flood the log or stall frames.
- **Loading:** background XNB prefetch and payload cache, lazy tilesheet probing (no full texture loads while building maps), generic idle content-cache eviction, optional LZX→LZ4 transcode, and typed JSON saves.
- **Rendering:** fast SpriteBatch sort/flush path, dedicated sprite vertex buffer, cached sampler/matrix state, xTile draw and tile-bounds caches.
- **Measured result on the 28-mod pack (stock clocks):** farm gameplay ~58–60 FPS (previously ~38), farm load ~24 s (previously ~45 s), noticeably lower memory use.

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

## Quick start

**Requirements:** Windows, Linux or macOS host (Docker for the Linux toolchain), Git with submodules, your own desktop Stardew Valley 1.6.x copy, your mods, and `prod.keys` for NSP builds (never copied into the repository or logs).

```bash
# Build a modded NSP (drop --nsp/--keys for an SD-card NRO package)
bash scripts/docker/build_release_sdk_image.sh
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

Or download a release binary for your OS and use the Builder GUI (or run the same binary with CLI arguments).

- `stardewmapi-nx doctor` checks that the host is ready; `--help` lists every option.
- Deploy the NSP with DBI over MTP on a CFW console, or copy `sdcard/` (NRO and `/switch/StardewMAPI-nx/`) to the SD card and launch from the home menu / hbmenu.
- Release binaries and notes: <https://github.com/DreadLord025/StardewMAPI-nx/releases>.

<a id="roadmap"></a>

## Roadmap

The project is stable at 1.1.1-hotfix. Future work is incremental: larger mod packs and more dynamic Harmony/transpiler patterns, further loading and frame-time tuning, and general polish.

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
