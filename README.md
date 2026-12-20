**English** | [Русский](README.ru.md) | [Українська](README.uk.md) | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**An offline AOT mod baker and runtime port that turns your own desktop copy of Stardew Valley 1.6.15.x and SMAPI mods into a Nintendo Switch homebrew build (NRO, with an experimental NSP packaging path).**

[![Status](https://img.shields.io/badge/status-early%20preview-F59E0B?style=for-the-badge)](#status)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux-3B82F6?style=for-the-badge)](#requirements)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew-E11D48?style=for-the-badge)](#architecture)
[![.NET](https://img.shields.io/badge/.NET-11-7C3AED?style=for-the-badge)](#requirements)
[![Toolchain](https://img.shields.io/badge/toolchain-Docker%20%7C%20WSL2-0EA5E9?style=for-the-badge)](#requirements)

</div>

> [!IMPORTANT]
> **Early preview — development state as of 2026-12-21 (`main` @ `bf78187`).** The host builder/CLI and the vanilla Mono AOT runtime are real and usable, but the port is not finished.
>
> **Works today:** `stardewmapi-nx` host CLI and the `build` orchestrator; a unified vanilla AOT NRO boots on a real Switch V2 to the title screen and into a new farm; audio is fixed and verified on hardware; UI/world scaling is fixed for 3 of 4 display modes; saving works with the .NET 9/BCL reflection `XmlSerializer` writer bug fixed (GamePatcher pass + automatic `patch-bcl` in `stage_aot.sh`); official Switch saves are imported read-only by the launcher and zlib-compressed main save files are inflated; unsigned homebrew NSP packaging is prototyped; mod baking, API proxies and the `0Harmony` facade are host-tested and an 82-module mod NRO boots in NeXium.
>
> **Still in progress / known broken:** save **loading** fails for all saves (fix in progress); Fullscreen + HD mode and the planned 720p default render are still landing; rumble is silent (fix in progress); on-device mod execution, NSP content-root loading and NSP install/launch on hardware are pending; the single-entry GUI builder is not in `main` yet. See [Status](#status) and [Roadmap](#roadmap).

---

## Contents

- [Overview](#overview)
- [Status](#status)
- [Architecture](#architecture)
- [Repository layout](#layout)
- [Requirements](#requirements)
- [Building and running](#building)
- [Legal and ownership](#legal)
- [Roadmap and known limitations](#roadmap)
- [Documentation](#docs)
- [License](#license)
- [Credits and disclaimer](#credits)

---

<a id="overview"></a>

## Overview

**StardewMAPI-nx** takes a user-owned desktop **Stardew Valley 1.6.15.x** installation (Steam, GOG, or an equivalent local copy) and a folder of **SMAPI mods**, and builds a self-contained **Nintendo Switch homebrew** image with the game and supported mods compiled ahead of time (Mono AOT + LLVM) for ARM64 Horizon OS.

The pipeline runs **offline on a Windows or Linux host**. No game files, mod binaries, console keys or dumps are distributed with this repository; every input stays on the user's machine.

| It is | It is not |
| --- | --- |
| An offline AOT builder for your own desktop game and SMAPI mods | A mod loader for the official Switch eShop game |
| A homebrew build on open components (`mono-nx`, MonoGame DesktopVK, Mesa NVK, SDL2, FAudio, libnx) | A distributor of Stardew Valley, mods, console keys, or game dumps |
| An ahead-of-time pipeline for ARM64 Horizon OS (no JIT, no interpreter) | A JIT runtime; changing the mod set always means rebuilding |
| An independent research/homebrew project | Affiliated with or endorsed by ConcernedApe, SMAPI, Nintendo, or devkitPro |

**Pipeline in one line:** your game + your mods → offline IL patching + Harmony baking → Mono AOT + LLVM → Vulkan-linked Switch NRO (or unsigned homebrew NSP) → SD-card payload.

---

<a id="status"></a>

## Status

> **Current stage:** Phase 2 (runtime bring-up) and Phase 3 (offline SMAPI baking) are active; the vanilla runtime is past first hardware bring-up, while save loading, one display mode, rumble and end-to-end mods/NSP remain open.

### What works today

| Area | State | Notes |
| --- | --- | --- |
| **Host builder and CLI** | ✅ Working | .NET 11 solution (`StardewMAPI-nx.sln`), `stardewmapi-nx` CLI, 12 test projects (700+ tests). `build` runs the real stage chain with per-stage logs, `build-manifest.json` and Docker-wrapped AOT/link on Windows/macOS. CI (GitHub Actions) builds/tests on Linux and checks scripts; no game files or hardware in CI. |
| **Vanilla AOT NRO on hardware** | ✅ Working | Boots on a real **Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4, handheld 1280×720)** to the title screen and into a new farm: graphics, gamepad/D-pad input, menus and scripted NPC dialogues work. The unified vanilla NRO (`StardewMAPI-nx-vanilla-unified.nro`, 234,922,704 B, SHA-256 `f9ad8d51…a27b4c6`) is the current baseline. |
| **Audio** | ✅ Fixed, verified on hardware | Root cause was in MonoGame's FAudio backend: `MGA_Buffer_InitializeXact` never filled the `FAudioBuffer`, so every XACT wave-bank sound mixed silence. `native/mgruntime/patches/monogame-faudio-xact.patch` fills it (and fixes ADPCM duration + adds `mg-audio:` diagnostics); `sdl2-audio.patch` adds a 1024-frame device period and puts the SDL mixer on core 2. First non-zero mix verified in NeXium; title music/SFX verified on hardware. |
| **UI/world scaling and window modes** | 🟡 3 of 4 modes fixed | The 1920×1080 virtual-display fix is merged (`sdl2-vulkan.patch`, `monogame-switch.patch`, `monogame-stardew-compat.patch`): Stardew renders at 1920×1080 logical pixels so UI and world have the intended proportions. Hardware results: **Windowed Full HD, Windowed HD and Fullscreen Full HD** are correct; **Fullscreen HD is still broken**. User decision: default render **720p**, with Full HD selectable — this 720p default is still being implemented. |
| **Save writing** | ✅ Fixed in pipeline | The first-save crash was a real .NET 9 BCL reflection `XmlSerializer` bug (`ReflectionXmlSerializationWriter.WriteStructMethod` looked up `ShouldSerialize*` with `DeclaredOnly`; `Item.ShouldSerializeparentSheetIndex` is inherited). Fixed by GamePatcher pass `add-item-should-serialize-overrides` (46 concrete `Item` types) **and** `patch-bcl` on the SDK `System.Private.Xml.dll` (writer flags 62→60, reader `ResolveAddMethod`). `stage_aot.sh` applies the BCL patch automatically in its default `auto` mode and records it in `aot-manifest.json` (`bclPatch`). Desktop probe: 19/19 items serialize and round-trip, XML identical to the dynamic serializer. |
| **Save loading** | ❌ Broken; fix in progress | The unified NRO hardware test showed **save loading fails for all saves**; the root cause is under investigation (the save-load reflection/`SaveGame` path on mono-nx). The BCL reader `AmbiguousMatchException` patch is in the pipeline, but full save loading is not yet validated on hardware. |
| **Official Switch save import** | ✅ Hardware import verified; zlib addendum pending hardware re-test | The launcher opens the official title's save data **read-only**, mirrors it to SD, and copies `SaveGameInfo` + the main save into the game's saves folder (first import wins; console data is never written). Hardware run confirmed the read-only mount and import. Official Switch 1.6.15.13 zlib-compresses the main save file (`78 9C`) while `SaveGameInfo` stays plain XML; `switch_saves.c` now detects RFC 1950 zlib and inflates it (64 MiB cap, raw fallback, only XML output promoted). Host-tested against the real official files, link-tested and NeXium-booted; hardware re-test pending. Fallback folder: `sdmc:/switch/StardewMAPI-nx/saves-import/`. |
| **NSP packaging** | 🟡 Prototype host-verified | `scripts/stage_nsp.sh` builds an unsigned homebrew NSP with embedded Content via hacbrewpack v3.05 (`elf2nso` → `npdmtool` → `nacptool` → RomFS → `hacbrewpack` → PFS0/hactool validation). End-to-end host build: 678,531,800 B NSP, NPDM/IVFC GOOD; intended for DBI install on a CFW console with signature patches (not yet installed/launched on hardware). Still pending: game `nsp-content-root` IL pass + `--content-root`, CLI `nsp`/`build --nsp` wiring, RomFS `smapi-internal`/`Mods` alignment, hardware install/launch. |
| **Mods baking, proxies, Harmony** | 🟡 Host-tested; on-device run pending | No-JIT SMAPI fork, offline Patcher (prefix/postfix/finalizer), GamePatcher passes (12), `Baking` (`BakedModCatalog.g.cs`, `BakedMods.csproj`, executable bootstrap), `Proxies` (`GetApi<T>` proxies), `ContentReaders` (333/333 XNB reader strings; DXT1/3/5 font atlases) and the AOT-safe `0Harmony` stub facade all work on the host. NPCMapLocations 3.5.2 is baked end-to-end. Extras + ContentReaders AOT links to an **82-module NRO** (268,237,676 B, SHA-256 `147a40da…511e`) that boots in NeXium (patched-heap binary) at 60 Hz with 0 errors. Mods actually loading and running on hardware are not yet validated; the link budget is tight. |
| **Rumble** | ❌ Silent; fix in progress | Switch/SDL2 rumble is inactive (the stock SDL2 Switch driver reports no rumble capability, and the SMAPI host leaves the rumble hook unset). A native rumble bridge is being worked on. |
| **GUI / single entry point** | ⏳ In progress | A convenient end-user GUI/entry point (pick game, mods, keys, options; run preflight; show stage progress; emit one NSP/SD package) is a stated requirement and is being worked on, but is not in `main` yet. The CLI is the current entry point. |
| **On-screen keyboard (OSK)** | ❌ Not implemented | In-game text input works; the system software keyboard is not wired up (low priority). |

### Verified baseline

- **Reference hardware:** Nintendo Switch V2 (Mariko), HOS 23.6.0, CFW UltraNX 3.1 R4 (Atmosphere-based), handheld 1280×720; official Stardew Valley 1.6.15.13 (Global `0100E65002BB8000`, Japan `01009DF004CBC000`).
- **Unified vanilla NRO:** 72 AOT modules, 235,603/236,399 methods, AOT `.text` 104,222,256 B, BCL patch applied, NRO 234,922,704 B; boots in NeXium at 60 Hz with 0 errors and was hardware-tested on the Switch V2.
- **Save/import evidence:** hardware `launcher.log` shows `mg-audio:` startup, `switch-saves:` read-only mount/import of the official save and 1920×1080 depth targets; save loading still fails in the same run.
- **Dev loop:** NeXium 0.1.0 on Windows (NRO-only, no keys/firmware; delete stale `<homebrew_dir>/<name>.nro` before each boot), and real hardware via MTP (`tools/mtp-tool`).

---

<a id="architecture"></a>

## Architecture

StardewMAPI-nx has an **offline host build** (`.NET 11` on Windows/Linux) and a **homebrew runtime** linked into the NRO/NSP.

### Build pipeline

```mermaid
flowchart LR
    subgraph Inputs["User-owned inputs"]
        G["Desktop game<br/>Stardew Valley 1.6.15.x"]
        M["SMAPI mods"]
        S["Optional Switch asset overlay"]
        K["prod.keys<br/>(NSP only, never copied)"]
    end

    subgraph Host["Host pipeline — stardewmapi-nx CLI / scripts/stage_*.sh"]
        P0["stage_prepare<br/>validate · stage · prepare.json"]
        P1["stage_patch<br/>GamePatcher IL · compat MonoGame<br/>ContentReaders · mod Harmony · P/Invoke stubs"]
        P2["stage_bake<br/>Harmony plan/apply · BakedMods + proxies + bootstrap<br/>no-JIT SMAPI · 0Harmony · patched Newtonsoft"]
        P3["stage_aot<br/>auto BCL patch · ILLink trim · trampoline pools<br/>mono-aot-cross · RomFS"]
        P4["stage_link<br/>src/native launcher · Mono runtime · mgruntime/SDL2/FAudio<br/>NVK Vulkan · stubs · ELF → NRO"]
        P5["stage_package<br/>sdcard/ layout · smapi-internal · mod data · zip"]
        P6["stage_nsp<br/>elf2nso · npdmtool · nacptool · RomFS+Content<br/>hacbrewpack → unsigned NSP"]
        P0 --> P1 --> P2 --> P3 --> P4 --> P5
        P4 --> P6
    end

    G --> P0
    M --> P0
    S -.-> P0
    K -.-> P6
    P5 --> O1["SD payload<br/>NRO + Content + mods"]
    P6 --> O2["Homebrew NSP<br/>(experimental)"]
```

| Stage | What it does | Main outputs |
| --- | --- | --- |
| **`stage_prepare.sh`** | Validates the game directory (`Content/`, `Stardew Valley.dll`, `MonoGame.Framework.dll`), copies Content/assemblies/mods/overlay into a work directory outside the repo. | `prepare.json`, staged `game/`, `mods/`, `overlay/` |
| **`stage_patch.sh`** | Runs `GamePatcher` offline IL passes on `Stardew Valley.dll` (+ optional `Newtonsoft.Json.dll`), optionally swaps in the MonoGame 3.8.6.1 compatibility DLL and `ContentReaders.dll` (`--content-readers`), runs the mod Harmony `Patcher` when mod DLLs exist, and generates P/Invoke stubs (`NativeStubs`). Passes include desktop-service stubs (`stub-sdk`, clipboard, process kill, keyboard, local multiplayer, deep cloner, screenshots), controller glyph switching, LZ4/Newtonsoft dynamic-code removal, `register-baked-content-readers`, and `add-item-should-serialize-overrides`. | `patch/game/managed/`, `game-patch-report.json`, `native-stubs/pinvoke_stubs.c`, `patch.json` |
| **`stage_bake.sh`** | Host-side (when mods are present): plans/applies supported mod Harmony patches, generates and compiles `BakedMods.dll` (catalog + API proxies + executable bootstrap), stages no-JIT `StardewModdingAPI.dll` + closure, `0Harmony` facade and mod DLLs into `aot-inputs/`, and patches `Newtonsoft.Json.dll` dynamic delegates by default. `--minimal-aot-inputs` keeps the runtime set small. | `catalog/`, `BakedMods.dll`, `aot-inputs/`, `bake.json`, `smapi-internal/` |
| **`stage_aot.sh`** | Auto-patches the SDK net9.0-libnx `System.Private.Xml.dll` via `GamePatcher.Cli patch-bcl` (unless disabled), trims with ILLink, raises mono trampoline pools (e.g. `ntrampolines=65536`, `nimt-trampolines=65536`), compiles every module with `mono-aot-cross` (`full,static,direct-icalls,direct-pinvoke`), validates trimmed↔RomFS MVID/SHA-256. Supports extra mod roots and `--extra-library-trim` to fit the AOT `.text` budget. | AOT objects, `romfs/` (trimmed DLLs + `icudt77l.dat`), `mono_aot_modules.h`, `aot-manifest.json` |
| **`stage_link.sh`** | Builds the native launcher (`src/native`) and statically links AOT objects, mono-nx runtime, ICU, libnx, libmgruntime/SDL2/FAudio, NVK `libvulkan.a`, P/Invoke stubs, BCL-native stubs and the AOT method-table linker script. | `StardewMAPI-nx.elf`, `StardewMAPI-nx.nro`, `.map`, `.nacp`, `link-manifest.json` |
| **`stage_package.sh`** | Assembles `sdcard/` (`switch/StardewMAPI-nx.nro`, `stardew/Content`, `mods-builtin.json`, optional zip; SD layout below). In baked-mod mode stages `smapi-internal/`, data-only mod folders (DLLs stay AOT-compiled in RomFS) and a `mods-builtin.json` derived from `bake.json`. | `sdcard/`, `package-manifest.json`, optional `.zip` |
| **`stage_nsp.sh`** | Separate stage (not yet called by the CLI): builds an unsigned homebrew NSP with embedded `Content/` at RomFS `/Content`, optional `smapi-internal/` and mod data, validates with PFS0 parser + `hactool`, writes `nsp-manifest.json`. Keys are mounted read-only and only key names are logged. | `StardewMAPI-nx-<version>.nsp`, `nsp-manifest.json` |

`stardewmapi-nx build` orchestrates `prepare → patch → [bake] → aot → link → package` (the `nsp` stage is still invoked separately). Host stages run through bash (on Windows, Git for Windows/MSYS2 bash — the WSL `System32` stub is skipped); `aot` and `link` are wrapped in the pinned toolchain container by default on Windows/macOS. Every stage logs to `<workdir>/logs/<stage>.log`; the run writes `<output>/build-manifest.json` (stage statuses, durations, args, logs, artifact SHA-256s).

### CLI (`stardewmapi-nx`)

| Command | Purpose |
| --- | --- |
| `doctor` | Probe .NET, Docker/WSL, toolchain image, stage scripts, submodule, NeXium, test NROs, `mtp-tool`, optional game path. |
| `game inspect` / `inspect` | Validate a desktop game install and scan mod manifests. |
| `mods inspect`, `mods validate` | Scan mod folders, resolve dependencies/load order, analyze mod DLLs. |
| `analyze` | Static Mono.Cecil analysis: Harmony usage, dynamic code/`Reflection.Emit`, P/Invoke, unsupported desktop APIs, compatibility (Green/Amber/Red). |
| `plugin list` / `plugin probe` | Inspect the built-in `Switch-Smapi` embedded plugin and mark Atmosphere-only pieces inactive. |
| `plan` | Read-only build plan (resolution + analysis + plugin contributions). |
| `build` | Run the real offline pipeline (see options below): `--game-dir`, `--mods-dir`, `--workdir`, `--output`, `--overlay`, `--monogame-dll`, `--content-readers`/`--no-content-readers`, `--smapi-dll`/`--smapi-dir`, `--build-harmony`, `--no-bake`, `--fresh`, `--from-stage`, `--skip`, `--inputs-dir`, `--docker`/`--no-docker`, `--docker-image`, `--zip`, `--dry-run`, `--json`. |
| `version`, `help` | Version and usage information. |

Auto ContentReaders: when the patch stage runs and no explicit `--content-readers`/`--no-content-readers` is given, the CLI runs `stardewmapi-nx-content-readers generate … --compile` first and passes the result to `stage_patch.sh`.

### Runtime stack

```mermaid
flowchart TB
    NRO["NRO entry (libnx) — src/native/main.c<br/>romfsInit · AOT modules · mono_jit_exec (MONO_AOT_MODE_FULL)"]
    SAVES["switch_saves.c<br/>read-only official save import + zlib inflate"]
    NRO --> SAVES --> MONO
    MONO["mono-nx Mono runtime — static AOT, no JIT"]
    MONO --> GAME["Stardew Valley.dll (AOT, GamePatcher-patched)<br/>+ ContentReaders.dll + BCL System.Private.Xml patched"]
    MONO --> HOST["No-JIT SMAPI host (mod builds)<br/>BakedModBootstrap.Main → SwitchPlatformHost → EmbeddedEntry.Run → SCore.RunEmbedded"]
    HOST --> MODS["Baked mods (AOT): BakedMods, mod DLLs, 0Harmony facade, patched Newtonsoft"]
    GAME --> MG["MonoGame DesktopVK — libmgruntime.a + patched SDL2 + FAudio"]
    MG --> NVK["Mesa NVK — static libvulkan.a, VK_NN_vi_surface"]
    NVK --> GPU["Tegra X1 GPU via Horizon OS"]
    GAME --> SD["sdmc: storage — Content, saves, logs, mods"]
    HOST --> SD
```

- **Launcher (`src/native/`)**: libnx NRO entry. Creates SD directories, sets POSIX-rooted `HOME`/`XDG_*`/`TMPDIR`, initializes RomFS and mono-nx (`aot_config.ini`, ICU, unbuffered `sdmc:/stardew/logs/launcher.log`, constrained-heap split in `shared/heap.c`), registers AOT modules (CoreLib first), optionally mirrors `romfs:/Content/ContentHashes.json` and sets `STARDEWMAPI_NX_CONTENT_ROOT` for NSP builds, runs the read-only save import, opens the configured entry assembly (`/Stardew Valley.dll`, or `/BakedMods.dll` for baked mods) under `MONO_AOT_MODE_FULL`, then exits cleanly to hbmenu.
- **Native runtime patches (`native/mgruntime/patches/`)**:

  | Patch | Purpose |
  | --- | --- |
  | `sdl2-vulkan.patch` | Switch SDL2 driver: Vulkan WSI window support, fixed 1920×1080 virtual display, `SetWindowResizable` hook, no undock 1280×720 reset. |
  | `sdl2-audio.patch` | 1024-frame audio device period, SDL mixer on core 2, bounded-wait audio changes. |
  | `monogame-switch.patch` | MonoGame DesktopVK Native/SDL adaptation for Switch (`"mgruntime"` dlshim, Switch controller mapping, `SDL_GetDesktopDisplayMode` as `CurrentDisplayMode`). |
  | `monogame-buffer-sync.patch` | VMA flush for non-coherent CPU→GPU buffers and safe in-flight buffer discard (fixes torn/flickering sprites on NVK). |
  | `monogame-vma-errors.patch` | VMA error checks/diagnostics, staging cleanup, fewer memory leaks. |
  | `monogame-faudio-xact.patch` | Fills `FAudioBuffer` in `MGA_Buffer_InitializeXact` (XACT music/SFX), correct ADPCM duration, `mg-audio:` diagnostics. |

- **MonoGame managed compatibility (`native/monogame-compat/`)**: builds a MonoGame 3.8.6.1-based `MonoGame.Framework.dll` with the legacy 3.8.0.1641 API surface Stardew 1.6.15 references (96 types / 454 members), plus the display fix in `patches/monogame-stardew-compat.patch`.
- **No-JIT SMAPI (`external/Switch-Smapi`, embedded plugin)**: SMAPI 4.5.2 fork with `SMAPI_NO_JIT` build mode, `IPlatformHost`/`IBakedModCatalog`/`EmbeddedEntry.Run`, `HarmonyPlanRegistry`, and an AOT-safe `0Harmony` stub facade. The host adapter (`src/StardewMAPI.Nx.Host`) implements POSIX-rooted SD paths and leaves optional gamepad/rumble hooks unset. Atmosphere `exefs/subsdk9`, `main.npdm` patching, IPS generation and the SD logger bootstrap are inactive here.
- **Offline mod pipeline**: analyzer → `Patcher` (attribute prefix/postfix/finalizer, `__state`, ref/out args, `__instance`/`__result`/`__N`/`___field`; transpilers, dynamic `Harmony.Patch` calls, instance patches and EH-bearing targets unsupported) → `Baking` catalog/proxies/bootstrap → `0Harmony` facade + `HarmonyPlanRegistry` + patched `Newtonsoft.Json` → AOT. `ContentReaders` maps all 333 XNB reader strings (323 registrations + 10 pre-registered) and decodes DXT1/3/5 font atlases.
- **XNB/content tooling (`StardewMAPI.Nx.Xnb`, `StardewMAPI.Nx.SwitchAssets`)**: XNB v5 parser (LZX/LZ4), reader/effect audit, PC-vs-Switch Content diff and optional overlay planner.

### SD-card and save layout

Managed paths are POSIX-rooted under `/stardew/...`; the launcher moves the current directory to `sdmc:/stardew` after loading RomFS assemblies, so these resolve on the SD card:

```text
sd root (sdmc:)
├── switch/
│   ├── StardewMAPI-nx.nro          # packaged layout (stage_package.sh: sdcard/switch/StardewMAPI-nx.nro)
│   └── StardewMAPI-nx/
│       ├── StardewMAPI-nx.nro      # NRO deployment path used in hardware tests
│       └── saves-import/           # optional fallback folder for official saves (e.g. DBI/JKSV backups)
└── stardew/
    ├── Content/                    # game Content (NRO/SD mode; NSP mode also mirrors ContentHashes.json here)
    ├── Mods/<folder>/              # mod data files (manifest, assets, i18n); DLLs are AOT-compiled
    ├── smapi-internal/             # SMAPI config/metadata/blacklist/i18n for baked-mod builds
    ├── logs/launcher.log           # launcher/runtime log (hardware config)
    ├── official-save-data/         # read-only mirror of the official title's save data
    └── home/
        ├── .config/StardewValley/
        │   ├── Saves/              # game saves: <farm>_<id>/{SaveGameInfo, <farm>_<id>}
        │   └── startup_preferences
        └── .local/share/StardewValley/ErrorLogs/
```

**Official Switch save import.** Before Mono starts, `src/native/switch_saves.c` enumerates the console's user save data for Stardew (`0100E65002BB8000` Global, `01009DF004CBC000` Japan), opens it read-only, mirrors it to `sdmc:/stardew/official-save-data/`, and imports folders containing `SaveGameInfo`. The official Switch 1.6.15.13 main save file is zlib-compressed (`78 9C`); the importer detects RFC 1950 zlib, streams it into a buffer capped at 64 MiB, promotes only validated XML (`SaveGameInfo` + main save), and falls back to a raw copy on any inflate/format failure. Existing saves are kept (first import wins); the console save data is never written, and export back to the console is not implemented.

**NSP content-root work.** `stage_nsp.sh` embeds `Content/` into the Program NCA at `romfs:/Content`; the launcher detects `romfs:/Content/ContentHashes.json`, sets `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content` and mirrors the manifest to SD. The SMAPI host paths are POSIX-rooted and probe RomFS for Content. Still pending for a self-contained NSP: the GamePatcher `nsp-content-root` IL pass and `stage_patch.sh --content-root romfs:/Content` so the game itself loads Content from RomFS (not SD), aligning `BakingOptions.HostModsPath`/`BakedModEntry.DirectoryPath` to `/stardew/Mods`, ROMFS mod-data mirroring, CLI `nsp` integration and a real DBI install/launch test.

---

<a id="layout"></a>

## Repository layout

```text
StardewMAPI-nx/
├── README.md · README.ru.md · README.uk.md · README.zh.md
├── LICENSE · THIRD_PARTY_NOTICES.md · global.json · StardewMAPI-nx.sln
├── src/
│   ├── StardewMAPI.Nx.Cli/              # `stardewmapi-nx` CLI + real build orchestrator
│   ├── StardewMAPI.Nx.Core/             # game discovery/validation, mod graph, manifest parsing
│   ├── StardewMAPI.Nx.Analyzer/ (+ .Cli) # Cecil static AOT-compatibility analysis
│   ├── StardewMAPI.Nx.Patcher/ (+ .Cli)  # offline Harmony scanner/plan/IL applier
│   ├── StardewMAPI.Nx.GamePatcher/ (+ .Cli) # game/Newtonsoft IL passes + BCL patch-bcl
│   ├── StardewMAPI.Nx.Baking/ (+ .Cli)  # BakedMods catalog, proxies integration, bootstrap, host sources
│   ├── StardewMAPI.Nx.Proxies/ (+ .Cli) # GetApi<T> scanner + reflection proxy generator
│   ├── StardewMAPI.Nx.ContentReaders/ (+ .Cli) # XNB reader activation + DXT decoders (ContentReaders.dll)
│   ├── StardewMAPI.Nx.Xnb/ (+ .Cli)     # XNB v5/LZX/LZ4 parser, content/effect audit
│   ├── StardewMAPI.Nx.NativeStubs/ (+ .Cli) # P/Invoke scanner + C stub generator
│   ├── StardewMAPI.Nx.Packaging/        # SD payload / NRO packaging helpers
│   ├── StardewMAPI.Nx.SwitchAssets/ (+ .Cli) # PC-vs-Switch Content diff + overlay planning
│   ├── StardewMAPI.Nx.Plugins.Abstractions/ · StardewMAPI.Nx.Plugins.SwitchSmapi/ # plugin host + adapter
│   ├── StardewMAPI.Nx.Host/             # Switch AOT platform host (not in .sln; needs real no-JIT SMAPI)
│   └── native/                          # native launcher: main.c, switch_saves.c, Makefile, aot_config.ini, shared/, stubs/
├── tests/                               # 12 xUnit test projects (+ fixtures/StubSmapi, no game files)
├── scripts/                             # stage_{prepare,patch,bake,aot,link,package,nsp}.sh, build_hacbrewpack.sh,
│                                        # common.sh, aot-trim/, docker/Containerfile.toolchain, nsp/
├── native/                              # mgruntime (DesktopVK+SDL2+FAudio), monogame-compat, smoke, vk-smoke, hello, xml-probe
├── external/Switch-Smapi/               # git submodule — SMAPI 4.5.2 no-JIT fork + 0Harmony facade (pinned c3eaa12)
├── tools/                               # stardewmapi-nx.{sh,ps1} wrappers, mtp-tool (Windows Switch MTP helper)
├── docs/
│   ├── ARCHITECTURE.md                  # architecture and component responsibilities
│   ├── research/                        # research notes and evidence (indexed in README Documentation)
│   ├── plans/2026-12-19-initial-plan.md # implementation checklist and bring-up log
│   └── superpowers/specs/               # design specification
└── .github/workflows/ci.yml             # Linux build/test, script syntax and --help smoke, submodule check
```

| Path | Contents |
| --- | --- |
| `src/` | .NET 11 host libraries and CLIs: `Cli`, `Core`, `Analyzer`, `Patcher`, `GamePatcher`, `Baking`, `Proxies`, `ContentReaders`, `Xnb`, `NativeStubs`, `Packaging`, `SwitchAssets`, `Plugins.*`, `Host`, plus `src/native/` (Switch launcher). |
| `tests/` | 12 xUnit test projects for the libraries/CLIs, generated-code and runtime probes, and fixtures (no game files). |
| `scripts/` | Canonical stage scripts (`stage_prepare`, `stage_patch`, `stage_bake`, `stage_aot`, `stage_link`, `stage_package`, `stage_nsp`), `common.sh`, `build_hacbrewpack.sh`, `aot-trim/`, `docker/Containerfile.toolchain`, `nsp/`. |
| `native/` | Native/runtime bring-up components: `mgruntime` (DesktopVK + patched SDL2 + FAudio), `monogame-compat`, `hello`, `smoke`, `vk-smoke`, `xml-probe`. |
| `external/` | Git submodule `Switch-Smapi` (SMAPI 4.5.2 no-JIT fork + `0Harmony` facade, pinned `c3eaa12`). |
| `tools/` | CLI launch wrappers (`stardewmapi-nx.sh`/`.ps1`) and `mtp-tool` (Windows Switch MTP copy/delete helper). |
| `docs/` | `ARCHITECTURE.md`, `research/` notes and evidence, `plans/` checklist/bring-up log, `superpowers/specs/` design spec. |

---

<a id="requirements"></a>

## Requirements

**Reference hardware:** Nintendo Switch V2 (Mariko), firmware HOS 23.6.0, CFW UltraNX 3.1 R4 (Atmosphere 1.12.3-based), handheld 1280×720; Stardew Valley 1.6.15.13 (Global `0100E65002BB8000` / Japan `01009DF004CBC000`). Development/testing also uses the **NeXium** emulator on Windows with the user's own dumps.

| Requirement | Details |
| --- | --- |
| **.NET 11 SDK** | `11.0.101` per `global.json` (`rollForward: latestFeature`). Used for the CLI, libraries, tests and the host CLIs. .NET 9 SDK (`9.0.102`) exists only inside the toolchain image for mono-nx ILLink. |
| **Git + submodule** | Clone with `--recurse-submodules` or run `git submodule update --init --recursive` inside `external/Switch-Smapi`. |
| **Bash on the host** | Host stages (`prepare`, `patch`, `bake`, `package`) are bash scripts. On Windows use Git for Windows/MSYS2 (the CLI skips the WSL `System32` stub) or set `STARDEWMAPI_NX_BASH`. Python 3 is needed for `stage_bake.sh` / baked `mods-builtin.json`. |
| **Docker toolchain** | Docker Desktop/Engine with `linux/amd64` containers. Build `stardewmapi-nx-toolchain:20260219-rel3` from `scripts/docker/Containerfile.toolchain`: devkitA64 20260219 + devkitPro toolchain, .NET SDK 11.0.101 + 9.0.102, SHA-256-pinned mono-nx SDK `rel-3`, hacbrewpack v3.05. Used for `aot`, `link`, `nsp` (and optionally `bake`). |
| **Your own game and mods** | A legally obtained desktop Stardew Valley `1.6.15.x` install (`Stardew Valley.dll`, `MonoGame.Framework.dll`, `Content/`) and the mods you want to bake. No DRM/license checks. |
| **Link inputs (developer bring-up)** | `--inputs-dir` layout: `mgruntime/{libmgruntime.a,libSDL2.a,libFAudio.a,include/}` (built by `native/mgruntime/build.sh`), `turbo/{lib/libvulkan.a,stubs/switch_elf_stubs.c}` (Mesa NVK Switch WSI from turbo-switch-vulkan v2.0) and `vulkan-headers/`. These built artifacts are local and not committed. |
| **`prod.keys` (NSP only)** | User-supplied Switch console `prod.keys` (read-only mount), outside the repository; only key names are checked/logged. Never committed, copied or printed. |
| **Optional hardware / emulator** | A CFW Switch (hbmenu title takeover, DBI for NSP install) for hardware validation; NeXium 0.1.0 on Windows for the fast NRO dev loop (no keys/firmware). `tools/mtp-tool` (Windows) copies/deletes files over the Switch MTP device unattended. |

---

<a id="building"></a>

## Building and running

> **Experimental.** The host tooling and vanilla NRO path work, but the end-user flow is still developer-oriented: you build host CLIs/libraries, build the toolchain image, provide local link inputs, and run Docker on Windows/macOS. The planned GUI and `build --nsp` wiring are not in `main` yet.

### 1. Host build and tests

```bash
git clone --recurse-submodules https://github.com/DreadLord025/StardewMAPI-nx.git
cd StardewMAPI-nx
git submodule update --init --recursive

dotnet build StardewMAPI-nx.sln --configuration Release
dotnet test StardewMAPI-nx.sln --configuration Release --no-build

# Probe your machine, game install and tools
dotnet run --project src/StardewMAPI.Nx.Cli -- doctor
dotnet run --project src/StardewMAPI.Nx.Cli -- game inspect \
  --path "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley"
```

`src/StardewMAPI.Nx.Host` is intentionally outside the solution; build it explicitly only when the real no-JIT `StardewModdingAPI.dll` exists:

```bash
dotnet build src/StardewMAPI.Nx.Host/StardewMAPI.Nx.Host.csproj -c Release
```

### 2. Build the pinned toolchain image

```bash
docker build --platform linux/amd64 \
  -f scripts/docker/Containerfile.toolchain \
  -t stardewmapi-nx-toolchain:20260219-rel3 scripts/docker
```

The image has no entrypoint; stages are invoked as `/bin/bash /repo/scripts/stage_<name>.sh --workdir /workdir`. `hacbrewpack` is built from the pinned v3.05 source inside the image; if you use an older image, `bash scripts/build_hacbrewpack.sh --workdir "$WORKDIR"` builds it into `<workdir>/toolchain/hacbrewpack`.

### 3. Build a vanilla or modded NRO with the CLI orchestrator

Example (bash on Windows/WSL/Linux; `$WORKDIR` is outside the repository):

```bash
REPO="$PWD"
WORKDIR="${XDG_CACHE_HOME:-$HOME/.cache}/stardewmapi-nx"
VERSION="0.1.0-dev"

# Read-only plan first: validates tools/game/mods and prints stage commands
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --inputs-dir "$WORKDIR/link-inputs" \
  --workdir "$WORKDIR" \
  --output "$WORKDIR/out" \
  --version "$VERSION" \
  --dry-run

# Real run: prepare -> patch -> [bake] -> aot -> link -> package
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --inputs-dir "$WORKDIR/link-inputs" \
  --workdir "$WORKDIR" \
  --output "$WORKDIR/out" \
  --version "$VERSION" \
  --zip
```

Key points:

- Built helper CLIs are auto-discovered under `src/*/Cli/bin/{Release,Debug}/` (build the solution first). The compatibility MonoGame DLL defaults to `native/monogame-compat/out/MonoGame.Framework.dll` (build `native/monogame-compat/build.sh` if missing); `ContentReaders.dll` is generated automatically unless `--content-readers` or `--no-content-readers` is passed.
- On Windows/macOS, `aot` and `link` run in Docker (`--docker-image stardewmapi-nx-toolchain:20260219-rel3`); on Linux they run on the host when the toolchain is installed (`--docker`/`--no-docker` overrides). `stage_aot.sh` applies the BCL `patch-bcl` fix automatically (`--bcl-patch`/`--no-bcl-patch` in the script; `bclPatch` in `aot-manifest.json`).
- `stage_bake.sh` needs the no-JIT `StardewModdingAPI.dll` (built from `external/Switch-Smapi` with `-p:SMAPI_NO_JIT=true`; `--build-harmony` builds the `0Harmony` facade) and is enabled automatically when `--mods-dir` is given.
- Outputs: NRO at `<workdir>/build/link/StardewMAPI-nx.nro`, SD payload at `<output>/sdcard/`, `build-manifest.json`/`package-manifest.json` in `<output>`, stage logs in `<workdir>/logs/`.
- For stage-by-stage manual runs, exact options and environment variables, see [`scripts/README.md`](scripts/README.md) and [`docs/research/cli-build-pipeline.md`](docs/research/cli-build-pipeline.md). `stage_nsp.sh` is currently run separately (see below).

### 4. Build an unsigned homebrew NSP (experimental)

```bash
# Once: make hacbrewpack available inside the container workdir (or rebuild the image)
bash scripts/build_hacbrewpack.sh --workdir "$WORKDIR"

docker run --rm --platform linux/amd64 \
  -v "$REPO:/repo:ro" -v "$WORKDIR:/workdir" -v "/path/to/keys-dir:/keys:ro" \
  -e STARDEWMAPI_NX_WORKDIR=/workdir \
  stardewmapi-nx-toolchain:20260219-rel3 \
  /bin/bash /repo/scripts/stage_nsp.sh --workdir /workdir --keys /keys/prod.keys \
    --version "$VERSION" --out-dir /workdir/dist
```

This produces `<out-dir>/StardewMAPI-nx-<version>.nsp` + `nsp-manifest.json` (default title id `0100535444570000`, default icon `scripts/nsp/icon-256.jpg`). `--no-content` builds a small structure/debug NSP; `--keys` must point outside the repo (`--help` lists all options). **Current limitation:** the NSP embeds Content at `romfs:/Content`, but the game still resolves Content from `/stardew/Content` until the `nsp-content-root` patch is wired and the NRO relinked, so the NSP is a packaging prototype, not yet a standalone install.

### 5. Deploy and run

**NRO (current tested path):**

1. Copy the SD payload (`<output>/sdcard/` → SD root) with `tools/mtp-tool` or a card reader. The packaged layout puts the NRO at `/switch/StardewMAPI-nx.nro` and data under `/stardew/...`; hardware test builds have also been run from **`/switch/StardewMAPI-nx/StardewMAPI-nx.nro`**. Keep `stardew/Content/` (3,561 files, ~561 MB) on the SD card.
2. On the Switch, launch it from **hbmenu in title-takeover / full-memory mode** (hold **R** while selecting hbmenu / the title takeover option). The NRO needs the full application memory profile; applet mode is not sufficient.
3. Moderate first launch: Content loads from SD, the launcher sets up `/stardew/home`, the save import runs, and the game starts at the title screen. Logs: `sdmc:/stardew/logs/launcher.log`; game errors: `sdmc:/stardew/home/.local/share/StardewValley/ErrorLogs/`.
4. Remove test builds/logs from the SD card when done. For the NeXium dev loop, delete the stale cached `<homebrew_dir>/<name>.nro` before each boot (`<NEXIUM_DATA_ROOT>/NRO/<name>.nro` for the patched binary, `%APPDATA%\NeXium\NRO\<name>.nro` for stock 0.1.0) or an old RomFS copy will be served.

**NSP (experimental):**

1. On the CFW Switch, open **DBI** and use its MTP responder: `5: SD Card install` or `6: NAND install`, then drop the `.nsp` into the DBI Explorer window (or copy it to the SD card and install from DBI → Browse SD Card). UltraNX 3.1 R4 ships signature patches (`sys-patch`); an unsigned homebrew NSP requires signature patches to launch. Do not install on a non-CFW console.
2. The installed title launches from the home menu as a full Application. Once the content-root pass lands, verify `launcher.log` for the RomFS Content line; saves/logs stay on SD under `/stardew/home/...` and `/stardew/logs/`.

**CLI quick examples:**

```bash
# Read-only inspection
stardewmapi-nx doctor --game "<path-to-Stardew-Valley>"
stardewmapi-nx game inspect --path "<path-to-Stardew-Valley>" --mods "<path-to-Mods>" --json
stardewmapi-nx mods validate --mods "<path-to-Mods>"
stardewmapi-nx analyze --mods "<path-to-Mods>" --assembly "<mod.dll>" --json
stardewmapi-nx plugin probe switch-smapi --switch-smapi-bin "<dir-with-compat-dlls>"
stardewmapi-nx plan --game "<path-to-Stardew-Valley>" --mods "<path-to-Mods>" --renderer vulkan --json
```

---

<a id="legal"></a>

## Legal and ownership

- **No proprietary material in this repository.** StardewMAPI-nx does not include or distribute Stardew Valley game files/assets, mod binaries, Nintendo SDKs, Sickhead BRUTE, NVN, console keys (`prod.keys`/`title.keys`), firmware, or game/NSP dumps. `.gitignore` blocks dumps, keys, NSPs, NROs and build outputs.
- **User-supplied inputs only.** You must supply your own legally obtained desktop Stardew Valley 1.6.15.x copy, your own mods, any Switch asset overlay from your own dump, and — for NSP packaging — your own `prod.keys` (stored outside the repository and mounted read-only). The tool performs no DRM or license checks.
- **Personal use.** Built NROs/NSPs contain your game content and remain your responsibility; do not redistribute them. The project is for lawful personal use with a game you own.
- **Homebrew environment required for NSP.** Unsigned NSPs only launch on a CFW/homebrew-enabled console (tested baseline: UltraNX 3.1 R4 with signature patches); `prod.keys` are used only to build/verify the NSP container and are never copied or printed.
- **Licenses.** Original code and docs are MIT (see [`LICENSE`](LICENSE)). Third-party components keep their licenses: the vendored upstream SMAPI snapshot in the submodule is LGPL-3.0, `0Harmony`/Harmony is MIT, mono-nx helpers are MIT, inih is BSD-3-Clause, hacbrewpack is GPL-2.0, and others are listed in [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md). This is not legal advice.
- **No official-game modification.** The project builds a separate homebrew executable from the desktop game; it does not modify, inject into, or load mods into the official Switch title.

---

<a id="roadmap"></a>

## Roadmap and known limitations

**In progress / next:**

1. **Save loading** — save loading currently fails for all saves on the unified NRO (hardware-confirmed). Find and fix the remaining reflection `XmlSerializer`/`SaveGame` load-path failure, then verify new game → save → exit → load → re-save on hardware, including the full `Farmer`/`GameLocation` graph. Also: zlib-compressed save output and save-time speed improvements.
2. **Display finishing** — fix **Fullscreen HD** (currently broken) so all four modes work; implement the chosen **720p default render** with Full HD selectable; validate docked/undocked VI scaling and visual quality on hardware.
3. **Rumble** — implement the Switch HID/SDL rumble bridge (and SMAPI host hook); currently silent. Validate Joy-Con input/rumble behavior.
4. **NSP end-to-end** — GamePatcher `nsp-content-root` pass + `stage_patch.sh --content-root romfs:/Content`, launcher/ROMFS handling for `smapi-internal` and mod data, align `BakingOptions.HostModsPath`/`BakedModEntry.DirectoryPath` to `/stardew/Mods`, CLI `nsp` stage/doctor/`build --nsp`, relink an NSP where the game reads Content from RomFS without SD Content, then DBI install + home-menu launch on hardware. Optional `.nsz`.
5. **On-device mods** — the 82-module extras NRO boots in NeXium but mods loading/running on hardware is unvalidated (SMAPI host paths, `smapi-internal`, mod data on SD, `BakedMods.dll` entry). Validate NPCMapLocations 3.5.2 on device, then a Harmony-using mod; widen `Patcher` beyond attribute prefix/postfix/finalizer to transpilers, dynamic `Harmony.Patch` and instance/EH targets. The link budget is tight (1.31 MiB CALL26 headroom, 0.19 MiB below NeXium's 256 MiB loader cap for the 82-module NRO), so more mods will need trimming or budget work.
6. **GUI / single entry point** — one user-facing app to select game, mods, `prod.keys`, title id/name/icon and options, run preflight/doctor, show stage progress/logs, and produce a single NSP or SD package with manifest.
7. **Remaining runtime hardening** — save-game `Delegate.CreateDelegate`/`MakeGenericMethod` sites, BmFont `XmlSerializer`, runtime reflection details from `aot-runtime-hazards.md`; **system on-screen keyboard** (in-game typing works); NeXium visual verification is limited (NVK compute texture upload unsupported there), so visual/FPS checks require hardware; docked/VI scaling checks; release versioning/docs and broader CI.

**Known limitations by design:**

- No JIT/interpreter: mods relying on `Reflection.Emit`, dynamic Harmony patches, unsupported desktop APIs or native desktop libraries are flagged/rejected; changing mods requires rebuilding.
- Only a curated subset of SMAPI/Harmony patterns is supported; NPCMapLocations 3.5.2 (pure SMAPI, no Harmony) is the first real test subject.
- NRO/NSP files contain game content built from the user's own copy and are not release artifacts.
- The official Switch build uses sgen XML serializers; our port uses the reflection serializer path and therefore needs the BCL `System.Private.Xml.dll` fix for full save/load support.

---

<a id="docs"></a>

## Documentation

**Project docs**

- [Architecture](docs/ARCHITECTURE.md) — components, pipeline, runtime stack, constraints.
- [Initial plan & bring-up log](docs/plans/2026-12-19-initial-plan.md) — phase checklist and latest verified hardware results.
- [System design](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) — goals, non-goals, constraints.
- [Third-party notices](THIRD_PARTY_NOTICES.md) — licenses and upstream links.
- [Build scripts README](scripts/README.md) — every stage script, option, manifest and exit code.
- [Native launcher README](src/native/README.md) · [mgruntime README](native/mgruntime/README.md) · [monogame-compat README](native/monogame-compat/README.md) · [mtp-tool README](tools/mtp-tool/README.md)

**Research notes (`docs/research/`) — key documents**

- **Runtime bring-up:** [`vanilla-nro-bringup-v5.md`](docs/research/vanilla-nro-bringup-v5.md) (title-screen render loop, ContentReaders, DXT fonts) · [`vanilla-nro-bringup-v4.md`](docs/research/vanilla-nro-bringup-v4.md) · [`aot-trampolines.md`](docs/research/aot-trampolines.md) · [`aot-stage-hardening.md`](docs/research/aot-stage-hardening.md) · [`stardew-aot-spike.md`](docs/research/stardew-aot-spike.md)
- **Hardware defects:** [`hw-defect-audio.md`](docs/research/hw-defect-audio.md) · [`hw-defect-ui-scaling.md`](docs/research/hw-defect-ui-scaling.md) · [`aot-runtime-hazards.md`](docs/research/aot-runtime-hazards.md)
- **Saves:** [`xml-save-crash.md`](docs/research/xml-save-crash.md) (writer NRE + reader AmbiguousMatch + BCL patch + automatic `patch-bcl`) · [`switch-save-compat.md`](docs/research/switch-save-compat.md) (official save layout, read-only import, zlib inflate addendum) · [`xmlserializer-aot.md`](docs/research/xmlserializer-aot.md)
- **Mods and SMAPI:** [`mod-bake-stage.md`](docs/research/mod-bake-stage.md) · [`baked-mod-catalog.md`](docs/research/baked-mod-catalog.md) · [`mods-link-budget.md`](docs/research/mods-link-budget.md) · [`getapi-proxies.md`](docs/research/getapi-proxies.md) · [`harmony-stub-facade.md`](docs/research/harmony-stub-facade.md) · [`smapi-nojit-implementation.md`](docs/research/smapi-nojit-implementation.md) · [`smapi-bootstrap.md`](docs/research/smapi-bootstrap.md) · [`real-mod-test-subject.md`](docs/research/real-mod-test-subject.md)
- **Patching and content:** [`game-patcher-v2.md`](docs/research/game-patcher-v2.md) · [`content-readers.md`](docs/research/content-readers.md) · [`native-stubs.md`](docs/research/native-stubs.md) · [`xnb-effects-audit.md`](docs/research/xnb-effects-audit.md) · [`switch-assets-input.md`](docs/research/switch-assets-input.md)
- **Rendering and platform:** [`monogame-mgruntime-build.md`](docs/research/monogame-mgruntime-build.md) · [`monogame-managed-compat.md`](docs/research/monogame-managed-compat.md) · [`monogame-smoke-ladder.md`](docs/research/monogame-smoke-ladder.md) · [`monogame-vulkan.md`](docs/research/monogame-vulkan.md) · [`vk-smoke-nro.md`](docs/research/vk-smoke-nro.md) · [`hello-aot-nro.md`](docs/research/hello-aot-nro.md) · [`native-launcher.md`](docs/research/native-launcher.md) · [`mono-nx.md`](docs/research/mono-nx.md) · [`nexium.md`](docs/research/nexium.md) · [`nexium-memory.md`](docs/research/nexium-memory.md)
- **Packaging and pipeline:** [`nsp-packaging.md`](docs/research/nsp-packaging.md) · [`nsp-implementation.md`](docs/research/nsp-implementation.md) · [`cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) · [`toolchain-layout.md`](docs/research/toolchain-layout.md) · [`ci.md`](docs/research/ci.md)

---

<a id="license"></a>

## License

StardewMAPI-nx is released under the **[MIT License](LICENSE)** (Copyright © 2026 DreadLord025).

The MIT license covers **this repository's original code and documentation only**. Third-party components keep their own licenses — notably, vendored upstream SMAPI sources in the submodule are LGPL-3.0. See [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) before distributing built binaries. This is not legal advice.

The license does **not** grant any rights to Stardew Valley, third-party mods, Nintendo software, console keys, or game dumps. You must supply your own legally obtained game copy.

---

<a id="credits"></a>

## Credits, acknowledgements and disclaimer

**Special thanks to all original authors:**

- **Eric "ConcernedApe" Barone** and the Stardew Valley team — for creating Stardew Valley.
- **Pathoschild and the SMAPI contributors** — for SMAPI, its toolkit, documentation and modding ecosystem.
- **jackson-72811** — for the original Switch-Smapi project that started this port.
- **Sickhead Games** — for MonoGame console ports and BRUTE (the official Switch build uses BRUTE; this project does not use their proprietary tools).
- **The MonoGame team** — for MonoGame and the DesktopVK/Vulkan backend.
- **Atmosphere-NX and UltraNX (redraz)** — for the CFW/homebrew ecosystem used for hardware validation.
- **devkitPro, libnx, switch-tools, Mesa / NVK, SDL2 and FAudio contributors** — for the open homebrew toolchain.
- **Andreas Pardeike (pardeike) and the Harmony / MonoMod contributors** — for Harmony and runtime patching.
- **exelix11 (mono-nx) and JohnUzoka (mono-nx / terrabuilder-nx)** — for proving .NET games can run on Switch homebrew through Mono AOT.
- **StardewModders (mod-reference-assemblies)** — for publishable reference assemblies.
- **NeXium emulator developers** — for the open-source Switch emulator used in the dev loop.
- **rlaphoenix (hacBrewPack)** and **SciresM (hactool)** — for NSP packaging and validation tooling.
- All mod authors, testers and contributors in the Stardew Valley and Switch homebrew communities.

The **Switch-Smapi fork** at [`external/Switch-Smapi`](external/Switch-Smapi) is pinned to [`DreadLord025/Switch-Smapi`](https://github.com/DreadLord025/Switch-Smapi) (`c3eaa12`) and used as an embedded plugin (SMAPI 4.5.2 no-JIT compatibility layer, `0Harmony` facade, mod semantics), not as an Atmosphere bootstrap.

**Disclaimer:** Stardew Valley is a trademark of its respective owners. Nintendo Switch is a trademark of Nintendo. StardewMAPI-nx is **not affiliated with, sponsored by, or endorsed by** ConcernedApe, the SMAPI team, Sickhead Games, Nintendo, or devkitPro. The tool does not include or support proprietary SDKs, leaked software, game files, or license bypassing. You must supply your own legally obtained game copy; distribution of game files or rebuilt game binaries is not permitted.
