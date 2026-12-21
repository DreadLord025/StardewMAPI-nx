**English** | [Русский](README.ru.md) | [Українська](README.uk.md) | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**An offline builder that turns your own desktop copy of Stardew Valley 1.6.15.x and SMAPI mods into a Nintendo Switch homebrew NSP/NRO — Mono AOT, MonoGame Vulkan/NVK, mono-nx.**

[![Status](https://img.shields.io/badge/status-early%20preview-F59E0B?style=for-the-badge)](#status)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux-3B82F6?style=for-the-badge)](#quick-start)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#how-it-works)
[![.NET](https://img.shields.io/badge/.NET-11-7C3AED?style=for-the-badge)](#quick-start)
[![Toolchain](https://img.shields.io/badge/toolchain-Docker%20%7C%20WSL2-0EA5E9?style=for-the-badge)](#quick-start)

</div>

StardewMAPI-nx builds a self-contained Switch homebrew application from your own desktop Stardew Valley and SMAPI mods, keeping the game's native performance (full Mono AOT, no JIT or interpreter) while adding SMAPI mod support. It is an independent research/homebrew project for personal use: no game files, mod binaries or console keys are distributed or committed, and nothing is loaded into the official eShop title.

---

<a id="roadmap"></a><a id="status"></a>

## Status

### Working / implemented

- **Host pipeline and tools:** `stardewmapi-nx` CLI (`prepare → patch → bake → aot → link → package`, optional `nsp` stage), WPF GUI (`StardewMAPI.nx.Builder`) with preflight checks and status-colored live log.
- **SMAPI-only NSP:** embedded `Content`, `Mods` and `smapi-internal` in RomFS, official Switch icon, content-root + `TitleContainer` devoptab fixes; SMAPI 4.5.2 no-JIT, baked API proxies, offline Harmony plan, managed PNG mod-content decoder.
- **Mods on hardware:** `NPCMapLocations 3.5.2` loads and its map markers/PNG decoding work on Switch hardware.
- **Runtime:** audio (XACT/FAudio), display Design C (720p default output, Full HD selectable), rumble (SDL2 HID), per-run dated launcher logs under `logs/launcher/`.
- **Saves:** load/save fixes and official NAND save read-only import with zlib inflate; save/load performance BCL metadata caches (hardware: first load ~34 s → reload ~27 s, save ~6.5 s; still improving); official Switch-save compatibility; opt-in zlib save writer (`--zlib-saves`).
- **AOT/build options:** optional LLVM AOT (`--llvm`) and Mono AOT dedup + `nodebug` (fixture-verified); compat `Texture2D.CopyFromTexture` SMAPI fix; FPS counter via SaltyNX `NxFpsSharedBlock` writer merged (hardware check pending).
- **Foundation forks published:** `DreadLord025/mono-nx` and `DreadLord025/dotnet_runtime` (see [Forks and credits](#forks)).
- **Test loop:** NeXium 0.1.0 on Windows for fast NRO boots and Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4) hardware validation.

### In progress / planned

- **Generated typed JSON internal save format** for faster save/load (official XML import and existing XML/zlib saves stay readable); design/prototype stage.
- **FPS counter hardware validation** (HorizonOC Status Monitor); **full-game LLVM + dedup validation**.
- **Runtime foundation:** Release mono-nx SDK + .NET 9.0.23 servicing, then the .NET 10 LTS port (see `DreadLord025/dotnet_runtime` `FORK_NOTES.md`).
- **Mods:** more on-device mod tests, larger mod sets, transpilers and dynamic Harmony.
- **Polish:** GUI polish, system on-screen keyboard (OSK), docked/VI scaling, final NSP/mod rebuilds, release. Items not yet hardware-tested are marked as such above.

---

<a id="how-it-works"></a>

## How it works

1. **Pipeline (`prepare → patch → bake → aot → link → package/nsp`):** all stages run offline; `aot`, `link` and `nsp` use the pinned Docker toolchain image.
2. **Offline SMAPI:** a baked no-JIT SMAPI 4.5.2 build plus the analyzer compatibility gates, offline Harmony patching (attribute prefix/postfix/finalizer), generated `GetApi<T>` proxies and a single `BakedMods.dll` bootstrap; no runtime JIT or dynamic code. Transpilers and dynamic Harmony are not yet supported.
3. **Runtime stack:** mono-nx Mono AOT (no interpreter), MonoGame DesktopVK + Mesa NVK (Vulkan), SDL2 + FAudio, and the native libnx launcher. Managed PNG mod content is decoded by `StardewMAPI.Nx.ModContent` instead of SkiaSharp.
4. **NSP RomFS:** embeds `Content`, `Mods` and `smapi-internal`; the launcher mirrors only `ContentHashes.json` (plus mod data) to SD and sets `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content`.
5. **SD layout:** all runtime data lives under `sdmc:/switch/StardewMAPI-nx/` — `home/` (saves, config, `ErrorLogs`), `logs/launcher/`, `tmp/`, `Content/ContentHashes.json`, `Mods/`, `smapi-internal/`, `official-save-data/`, `saves-import/` — next to `sdmc:/switch/StardewMAPI-nx.nro`. Old `sdmc:/stardew/` data is not migrated.
6. **Saves:** the official Switch save is imported read-only from NAND at boot (zlib inflated if needed); the game's own saves use the same `home/.config/StardewValley/Saves` folder.
7. **Builds are SMAPI-only:** there is no vanilla build path. One image contains the baked mod set; changing mods means rebuilding.
8. **Outputs:** `<out>/StardewMAPI-nx-<version>.nsp` with `--nsp`, `<out>/sdcard/` (NRO + `/switch/StardewMAPI-nx/` payload) otherwise, `build-manifest.json`, and per-stage logs under `<workdir>/logs/`.
9. **Hardware requirements:** a modded Switch (CFW with signature patches, e.g. UltraNX/sys-patch), DBI or MTP for install (`tools/mtp-tool`), your own game/mod inputs and user-supplied `prod.keys` (never stored in the repo).
10. **Mod expectations:** static SMAPI mods without runtime code generation; the analyzer gates flag unsupported APIs/patterns, and a changed mod set or game version requires a rebuild.

---

<a id="quick-start"></a>

## Quick start

**Requirements:** Windows or Linux host; .NET 11 SDK (`11.0.101`); Docker (toolchain image `stardewmapi-nx-toolchain:20260219-rel3`); Git with submodules (`--recurse-submodules`); desktop Stardew Valley 1.6.15.x; your mods; `prod.keys` for NSP only.

```bash
# Build the pinned toolchain image (once)
docker build --platform linux/amd64 \
  -f scripts/docker/Containerfile.toolchain \
  -t stardewmapi-nx-toolchain:20260219-rel3 scripts/docker

# Build a modded NSP (or omit --nsp/--keys for the SD NRO package)
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --workdir "$HOME/.cache/stardewmapi-nx" \
  --out-dir "$HOME/.cache/stardewmapi-nx/out" \
  --nsp --keys "/path/to/prod.keys"
```

- `stardewmapi-nx doctor` checks the host, toolchain image, scripts, submodule and NSP inputs; `build --dry-run` prints the stage plan without building.
- GUI (Windows): `dotnet build src\StardewMAPI.Nx.Gui\StardewMAPI.Nx.Gui.csproj -c Release`, then run `StardewMAPI.nx.Builder.exe` from `src\StardewMAPI.Nx.Gui\bin\Release\net11.0-windows\`.
- Optional smaller/faster AOT (script level): `scripts/fetch_llvm_aot.sh --workdir <work>` then add `--llvm` and/or `--aot-dedup` to `scripts/stage_aot.sh`.
- Deploy: install the `.nsp` with DBI (MTP) on a CFW console, or copy `sdcard/` (`switch/StardewMAPI-nx.nro` + `switch/StardewMAPI-nx/`) to the SD card and launch the NRO from hbmenu in full-memory/title-takeover mode. Runtime logs are written under `/switch/StardewMAPI-nx/logs/launcher/`.
- Full option reference: [`docs/research/cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) and [`scripts/README.md`](scripts/README.md).

---

<a id="versions"></a>

## Versions

| Component | Version |
| --- | --- |
| Desktop game / Switch save format | Stardew Valley `1.6.15.24356` (desktop) / `1.6.15.13` (official Switch saves: `0100E65002BB8000`, Japan `01009DF004CBC000`) |
| SMAPI | `4.5.2` (Switch-Smapi no-JIT fork, pinned `c3eaa12`) |
| Host / build SDKs | .NET SDK `11.0.101` (host + CLI), .NET `9.0.102` (ILLink inside the toolchain image) |
| Game runtime | .NET 9 BCL, Mono `9.0.3.0` via mono-nx SDK `rel-3` + `DreadLord025/mono-nx` @ `18b0df1` |
| Optional LLVM AOT | LLVM `19.1.0` (`mono-aot-cross` LLVM backend, pinned terrabuilder bundle) |
| MonoGame | compat assembly `3.8.3.1` (built from source `3.8.6.1`, legacy `3.8.0.1641` API surface) |
| Graphics / audio | SDL2 `2.28.5` (devkitPro fork, Vulkan WSI patch), FAudio (SDL2 backend, static), Mesa NVK `26.2.3` (`turbo-switch-vulkan` v2.0, `VK_NN_vi_surface`) |
| Switch toolchain | libnx `4.12.0`, devkitA64 GCC `15.2.0` (`devkitpro/devkita64:20260219`), hactool `1.4.0` |
| NSP packaging | hacBrewPack `3.05` (hacbrewpack) |
| Test mod | `NPCMapLocations 3.5.2` |

---

<a id="credits"></a><a id="forks"></a>

## Forks and credits

Our improvements to the Mono runtime foundation are published as forks that keep upstream history and credit:

- [`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx) — fork of [exelix11/mono-nx](https://github.com/exelix11/mono-nx), branch `switch-improvements` @ `18b0df1` (also `master`).
- [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime) — fork of [exelix11/dotnet_runtime](https://github.com/exelix11/dotnet_runtime), `FORK_NOTES.md` on `fork-docs` @ `3c10796a7` (`libnx` unchanged).

The `mono-nx` fork carries the constrained-heap split, unbuffered/dated file logs, `file_io_redirect` templates, INI fixes, the `Debug|Release` build and `patches/runtime/`; `dotnet_runtime` documents the runtime fixes and the .NET 9.0.23 / .NET 10 LTS plans.

Thanks to **exelix11** (mono-nx, dotnet_runtime libnx port), **JohnUzoka** (terrabuilder-nx), **pixelomer**, **zxkzxx**, **dotnet/Mono**, **MonoGame**, **devkitPro/libnx**, **SDL2/FAudio**, **Mesa/NVK**, **hacBrewPack**, and all Stardew Valley, SMAPI, Harmony and homebrew contributors. Full credits and upstream links: [`docs/FORKS.md`](docs/FORKS.md); third-party licenses: [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

---

<a id="docs"></a>

## Documentation

- [Architecture](docs/ARCHITECTURE.md) — components, pipeline, runtime stack, constraints.
- [Forks and upstream projects](docs/FORKS.md) — published forks, what changed, credits.
- [Third-party notices](THIRD_PARTY_NOTICES.md) — licenses and upstream links.
- [Build scripts README](scripts/README.md) — every stage script, option, manifest and exit code.
- [WPF GUI README](src/StardewMAPI.Nx.Gui/README.md) — builder form, preflight checks, runner and settings.
- Research notes (`docs/research/`):
  - **Pipeline and build:** [`cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) · [`toolchain-layout.md`](docs/research/toolchain-layout.md) · [`mono-nx.md`](docs/research/mono-nx.md) · [`mono-llvm-aot.md`](docs/research/mono-llvm-aot.md) · [`aot-size-budget.md`](docs/research/aot-size-budget.md) · [`native-launcher.md`](docs/research/native-launcher.md)
  - **Mods and SMAPI:** [`smapi-nojit-implementation.md`](docs/research/smapi-nojit-implementation.md) · [`mod-bake-stage.md`](docs/research/mod-bake-stage.md) · [`baked-mod-catalog.md`](docs/research/baked-mod-catalog.md) · [`mod-content-images.md`](docs/research/mod-content-images.md) · [`mods-link-budget.md`](docs/research/mods-link-budget.md) · [`transpiler-harmony.md`](docs/research/transpiler-harmony.md) · [`analyzer-gates.md`](docs/research/analyzer-gates.md) · [`smapi-aot-propagatetexture.md`](docs/research/smapi-aot-propagatetexture.md)
  - **NSP, saves and hardware:** [`nsp-packaging.md`](docs/research/nsp-packaging.md) · [`nsp-implementation.md`](docs/research/nsp-implementation.md) · [`nsp-romfs-stream-fix.md`](docs/research/nsp-romfs-stream-fix.md) · [`switch-save-compat.md`](docs/research/switch-save-compat.md) · [`xml-save-crash.md`](docs/research/xml-save-crash.md) · [`xml-load-crash.md`](docs/research/xml-load-crash.md) · [`zlib-saves.md`](docs/research/zlib-saves.md) · [`save-load-performance.md`](docs/research/save-load-performance.md) · [`save-format-design.md`](docs/research/save-format-design.md) · [`fps-counter.md`](docs/research/fps-counter.md) · [`hw-defect-audio.md`](docs/research/hw-defect-audio.md) · [`hw-defect-ui-scaling.md`](docs/research/hw-defect-ui-scaling.md) · [`hw-defect-rumble.md`](docs/research/hw-defect-rumble.md)
- [Initial plan and bring-up log](docs/plans/2026-12-19-initial-plan.md) — raw checklist and hardware log.

---

<a id="license"></a>

## License and legal

- **Project license:** [MIT](LICENSE) (Copyright © 2026 DreadLord025). Third-party components keep their own licenses — see [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) and [`docs/FORKS.md`](docs/FORKS.md).
- **No proprietary material:** this repository and its releases contain no Stardew Valley game files/assets, mod binaries, Nintendo SDKs, Sickhead BRUTE, console keys (`prod.keys`/`title.keys`), firmware or dumps. You must own the game and supply your own inputs and keys (keys are read-only and never stored in the repo).
- **Homebrew only:** unsigned NSPs require a CFW/homebrew-enabled console with signature patches (tested baseline: UltraNX 3.1 R4 / sys-patch); the project is for lawful personal use with a game you own, not for piracy or redistribution of game content. It is not affiliated with or endorsed by ConcernedApe, SMAPI, Nintendo or devkitPro.
