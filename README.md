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
> **Early preview — development state as of 2026-12-21 (`main` @ `eb12b2f`).** The host builder/CLI, the WPF GUI, the analyzer gates and the vanilla Mono AOT runtime are real and usable, but the port is not finished.
>
> **Works today:** `stardewmapi-nx` host CLI with the `build` orchestrator, NSP commands (`nsp`, `build --nsp`, default `--content-root romfs:/Content`), NSP doctor checks and built-in NSP `--zip`; a Windows WPF single-entry GUI (`StardewMAPI.nx.Builder`) backed by a tested Core library (status-colored log); a unified vanilla AOT NRO that boots on a real Switch V2 to the title screen and into a new farm; audio fixed and verified on hardware; display Design C v2 (720p default physical output with 1920×1080 logical layout, Fullscreen HD fixed, Full HD selectable) NeXium-verified; save writing **and loading** fixed in the pipeline (GamePatcher pass + `patch-bcl` with 4 correctness edits covering writer + reader R1/R2/R3 and 7 metadata-cache performance edits, ~407k→~4k lookups, byte-identical output, `eb12b2f`; desktop probe loads both real saves; real-hardware round-trip and timing pending), an opt-in zlib save writer pass (`compress-saves-zlib` / `--zlib-saves`, default off) and an opt-in `save-timing` diagnostic pass; official Switch saves imported read-only by the launcher with zlib-compressed main saves inflated (the game's `SaveGame.TryReadSaveFile` also auto-detects zlib via `Ionic.Zlib`); rumble fixed in SDL2/HID (`sdl2-rumble.patch` + `monogame-rumble.patch`, NeXium docked + handheld PASS); managed PNG decoder `StardewMAPI.Nx.ModContent` + GamePatcher pass `use-managed-mod-content-images` + `stage_bake` wiring; mods end-to-end baked, linked and NeXium-booted (NPCMapLocations 3.5.2, `Loaded 1 mods`, 60 Hz, 0 errors); Harmony plan-contract M0 fixes; analyzer compatibility gates and a deterministic Markdown/text/JSON report; unsigned homebrew NSP packaging with embedded Content (RomFS `TitleContainer` devoptab fix landed); all SD runtime data under `/switch/StardewMAPI-nx/`.
>
> **Still in progress / known broken:** real-hardware validation of save load/save and save/load timing, display v2 (720p/Full HD + docked scaling), rumble feel and in-game mod UI/PNG decoding is pending; the zlib save writer is opt-in and not yet hardware-validated; final NSP and mods NRO/NSP rebuilds after the SD-path migration + compatibility/perf fixes and NSP install/launch on hardware are pending; mods run on NeXium only so far; transpilers/dynamic Harmony are designed (M0 plan-contract fixes landed) but not implemented; the WPF GUI is compile-verified headless only and disables Full mod AOT options until the CLI supports them; OSK and release polish remain. See [Status](#status) and [Roadmap](#roadmap).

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

**Foundation forks:** the improvements to the Mono runtime foundation are published as forks that keep upstream history and credit: [`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx) (constrained-heap split, unbuffered dated logs, INI fixes, `CONFIGURATION=Release` build, `patches/runtime/`; `master` = `switch-improvements` @ `18b0df1`) and [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime) (`libnx` unchanged from `exelix11/dotnet_runtime`; `FORK_NOTES.md` on `fork-docs`; .NET 9.0.23/Release and .NET 10 LTS branches pending validation). Details and credits: [docs/FORKS.md](docs/FORKS.md).

---

<a id="status"></a>

## Status

> **Current stage:** Phase 2 (runtime bring-up) and Phase 3 (offline SMAPI baking) are active; the vanilla runtime is past first hardware bring-up; the save-load/writer BCL fixes plus opt-in zlib save writer, rumble driver patch, managed PNG mod-content decoder, mods end-to-end AOT/link/NeXium boot (NPCMapLocations), plan-contract M0 fixes, NSP content-root + RomFS `TitleContainer` fix, WPF GUI (status-colored log), display v2, analyzer gates/report and the `/switch/StardewMAPI-nx/` SD layout migration have landed, while real-hardware validation (load/save, display v2, rumble), in-game mod UI, final NSP/mods rebuilds, NSP hardware install and transpiler/dynamic-Harmony implementation remain open.

### What works today

| Area | State | Notes |
| --- | --- | --- |
| **Host builder and CLI** | ✅ Working | .NET 11 solution (`StardewMAPI-nx.sln`), `stardewmapi-nx` CLI, 14 test projects (1,285 passing documented before `c19f680`; `Gui.Core` is now **180** and GamePatcher **169**). Latest documented per-project counts: CLI **117**, Analyzer **47**, `Gui.Core` **180**, GamePatcher **169**, ModContent **312**, Baking **78**, Patcher **34**. `build` runs the real stage chain (with optional `--nsp` as stage 7; `--nsp` defaults patch to `--content-root romfs:/Content`, overridable with `--content-root [ROOT]` / `--no-content-root`); `nsp` runs NSP packaging; `doctor` includes NSP + `nsp-content-root` checks; per-stage logs, `build-manifest.json` and Docker-wrapped `aot`/`link`/`nsp` on Windows/macOS. `.gitattributes` enforces LF for `*.sh`/`*.patch` (fixes Docker CRLF failures); CI fixes: `EnableWindowsTargeting` for WPF, cross-platform GUI path handling (`d87f750`), and a checked-in `MonoGame.Framework` reference stub fallback for ModContent when the compat DLL is absent. GitHub Actions workflow defined in `.github/workflows/ci.yml` (solution build/test + script checks); no game files or hardware in CI. |
| **Vanilla AOT NRO on hardware** | ✅ Working; new unified NRO pending hardware validation | Boots on a real **Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4, handheld 1280×720)** to the title screen and into a new farm: graphics, gamepad/D-pad input, menus and scripted NPC dialogues work. Current unified vanilla NRO (hw4 AOT + rumble libs, 72 modules): **234,924,240 B**, SHA-256 `947e4463…0bb6bc`; NeXium boot: 60 Hz at 1280×720, audio + `mg-rumble:` lines, 0 errors, no `ErrorLogs/`. Earlier save-load-fix NRO `hw4`: 234,920,144 B, SHA-256 `91cfe3df…9b3304`. Real-hardware test (load/save, display 720p/Full HD, rumble) pending. |
| **Analyzer gates and report** | ✅ Implemented; NPCMapLocations now Green/Bakeable | Compatibility gates (`GateVerdict` Pass/Warn/Fail/Unknown, `ModKind`, `BakeDecision`; gates `input`, `mod-entry`, `manifest`, `framework`, `dependencies`, `dynamic-code`, `harmony`, `native`, `unsupported-api`, `api-proxy`, `content`, `assets`, `runtime`) with actionable recommendations. Deterministic Markdown/text/JSON user report (schema `stardewmapi-nx.analyzer-report/1`; standalone `stardewmapi-nx-analyzer analyze` or `scan` with `--report` and `--format`, 47 tests). `MOD_CONTENT_PNG_UNSUPPORTED` is retired: PNG mod content now emits Info `MOD_CONTENT_PNG_MANAGED_DECODER` (managed decoder assumed), mislabeled/non-PNG image assets emit Error `MOD_CONTENT_NON_PNG_IMAGE_UNSUPPORTED`, and cross-platform manifest `EntryDll` validation adds `ENTRY_DLL_OUTSIDE_MOD`. NPCMapLocations 3.5.2 now reports **Pass / Green / Bakeable** (findings 0 errors, 0 warnings, Info only). |
| **Audio** | ✅ Fixed, verified on hardware | Root cause was in MonoGame's FAudio backend: `MGA_Buffer_InitializeXact` never filled the `FAudioBuffer`, so every XACT wave-bank sound mixed silence. `native/mgruntime/patches/monogame-faudio-xact.patch` fills it (and fixes ADPCM duration + adds `mg-audio:` diagnostics); `sdl2-audio.patch` adds a 1024-frame device period and puts the SDL mixer on core 2. First non-zero mix verified in NeXium; title music/SFX verified on hardware. |
| **UI/world scaling and window modes** | ✅ Design C v2 merged; NeXium-verified, hardware visual check pending | Design C (`577949c`) renders Stardew at a fixed **1920×1080 logical layout** while the physical Vulkan output is independent: default output is now **1280×720** (scaled viewport 0.6667) and **1920×1080 (Full HD) is selectable** in Fullscreen options. Native `MGG_GraphicsDevice_SetOutputResolution` + compat `SwitchDisplay`/`DisplayModeCollection` (`monogame-switch.patch`, `monogame-stardew-compat.patch`) fix the previously broken **Fullscreen + HD** combo and keep Windowed/Borderless at 720p output. NeXium 4-combo matrix (Windowed, Borderless, Fullscreen HD, Fullscreen Full HD) passes at 60 Hz with 0 errors, plus `mg-smoke2` PASS; rebuild `native/mgruntime` + `native/monogame-compat` and relink for the new libs/DLL. Hardware visual test (all four modes, live 1280↔1920 switch, `startup_preferences`) and docked/VI scaling are still pending. |
| **Save writing and loading** | ✅ Fixed in pipeline; hardware round-trip + timing pending | The save-write crash and save-load failure were real .NET 9/10 BCL reflection `XmlSerializer` bugs, not AOT dynamic delegates. Fixed by GamePatcher pass `add-item-should-serialize-overrides` (46 concrete `Item` types) and an extended `patch-bcl` on the SDK `System.Private.Xml.dll` (4 edits: writer `ShouldSerialize` lookup; reader R1 `AddObjectsIntoTargetCollection`; reader R2 `ResolveAddMethod(Type)` for `WriteLiteralStructMethod` add-only properties like `Farm.Animals`; reader R3 existing-collection seeding/get-only-property skip + short-branch widening for `GameLocation.objects`/`LibraryMuseum.museumPieces`). `patch-bcl` also adds 7 metadata-cache performance edits (reflection serializer member/constructor/add-method/type-scope lookups, ~407k→~4k lookups on the real saves, byte-identical output, `eb12b2f`); `stage_aot.sh` applies `patch-bcl` automatically in its default `auto` mode (`bclPatch` in `aot-manifest.json`). An opt-in diagnostic `save-timing` pass (`--save-timing`) prints `save-timing: <label> t=<ms>ms` to `launcher.log`. Desktop reflection-only probe: both real saves load end to end (new + official, 80/83 locations); new save serializes XML identically to the dynamic serializer, perf-patched run byte-identical. `hw4` NRO built (234,920,144 B, `91cfe3df…`); real-hardware load → save → reload round-trip and timing are pending. |
| **Official Switch save import** | ✅ Hardware import verified; zlib inflater safe path | The launcher opens the official title's save data **read-only**, mirrors it to SD, and copies `SaveGameInfo` + the main save into the game's saves folder (first import wins; console data is never written). Hardware run confirmed the read-only mount and import. Official Switch 1.6.15.13 zlib-compresses the main save file (`78 9C`); `switch_saves.c` detects RFC 1950 zlib and inflates it (64 MiB cap, raw fallback, only XML output promoted). The game's own `SaveGame.TryReadSaveFile` also auto-detects a `0x78` first byte and wraps the stream in `Ionic.Zlib.ZlibStream(Decompress)`, so the hw3 failure was the reader bugs, not the zlib file; the launcher inflater stays as the safe path (hw3 always imported plain XML). Host-tested against real official files, link-tested and NeXium-booted; hardware re-test with the fixed reader pending. An opt-in zlib save *writer* pass (`compress-saves-zlib` / `stage_patch.sh --zlib-saves`, `deb9530`; ~90 KB main saves, GamePatcher 169 tests) writes the official format but is default off until hardware validation. Fallback folder: `sdmc:/switch/StardewMAPI-nx/saves-import/`. |
| **NSP packaging and CLI** | 🟡 Host NSP with content-root + RomFS stream fix built and statically verified; final rebuild + hardware pending | `scripts/stage_nsp.sh` builds an unsigned homebrew NSP with embedded Content via hacbrewpack v3.05 (`elf2nso` → `npdmtool` → `nacptool` → RomFS → `hacbrewpack` → PFS0/hactool validation). CLI wiring: `stardewmapi-nx nsp`, `build --nsp` (stage 7 after `package`), `--from-stage nsp`, `doctor` checks (`nsp-files`, `nsp-toolchain`, `nsp-hacbrewpack`, `nsp-keys`, `nsp-content`, `nsp-output`, `nsp-content-root`), `--no-content` smoke NSP and built-in `--zip` (stdlib `ZipFile`). Content-root chain: GamePatcher's `nsp-content-root` pass (13th pass; `GameRunner..ctor` selects `STARDEWMAPI_NX_CONTENT_ROOT` or `Content`; `LocalizedContentManager.GetContentRoot()` returns `/switch/StardewMAPI-nx/Content`), `stage_patch.sh --content-root [ROOT]` (default `romfs:/Content`), launcher mirroring of `romfs:/Content/ContentHashes.json`, `romfs:/smapi-internal` and `romfs:/Mods` to SD (user configs kept), Baking `/switch/StardewMAPI-nx/Mods` paths and `contentRoot` in `nsp-manifest.json`. RomFS stream fix (`4f53613`): MonoGame compat `TitleContainer.OpenStream`/`OpenStreamNoException` accept devoptab/absolute paths (`romfs:/...`, `sdmc:/...`) via `MG.OpenRead`/`PlatformOpenStreamDirect`; new compat DLL 768,512 B `daf83eba…`; a host NSP with the official Switch icon (from the user's own NSP) was built and statically verified (`3dce0294…`), and the mods NSP is `109105a9…` (690,424,024 B). CLI tests: 117; real CLI NSP runs remain dry-run/fake-script verified. Remaining: final NSP rebuild with the `/switch/StardewMAPI-nx/` paths + performance fixes, hardware DBI install/launch with SD Content removed, optional `.nsz`. |
| **Mods baking, proxies, Harmony** | 🟡 End-to-end baked, linked and NeXium-booted; hardware + final rebuild pending | No-JIT SMAPI fork, offline Patcher (prefix/postfix/finalizer), GamePatcher passes (16; gated `nsp-content-root` via `--content-root`, `use-managed-mod-content-images` via `--mod-content-images`, opt-in `compress-saves-zlib` via `--zlib-saves`, opt-in diagnostic `save-timing` via `--save-timing`), `Baking` (`BakedModCatalog.g.cs`, `BakedMods.csproj`, executable bootstrap, apply-derived plan embedded), `Proxies` (`GetApi<T>` proxies), `ContentReaders` (333/333 XNB reader strings; DXT1/3/5 font atlases) and the AOT-safe `0Harmony` stub facade all work on the host. Plan-contract M0 fixed (`e25224f`: apply-derived plan, UniqueID owners, nested `+`, deterministic; Patcher 34 / Baking 78 tests). Managed PNG decoder `StardewMAPI.Nx.ModContent` (312 tests; byte-identical to Skia on 71/71 cases) + pass `use-managed-mod-content-images` + `stage_bake` auto-stage/patch; NPCMapLocations 3.5.2 analyzes Green/Bakeable (47 tests). Mods e2e landed (`a3998b4`): ILLink always keeps parameter names (`--keep-metadata parametername`), SMAPI.Toolkit metadata roots kept, `SkiaSharp.dll` excluded by default in mod builds when the ModContent helper is staged, `stage_bake.sh` BOM removed; mods NRO 266,351,552 B `86b942dc…` (81 modules, 280,273/281,070 methods, `.text` 121,500,256 B, 2.53 MiB CALL26 headroom), mods NSP 690,424,024 B `109105a9…`. NeXium boot: `Loading assembly /BakedMods.dll`, SMAPI 4.5.2 no-JIT, `Loaded 1 mods`, NPCMapLocations loaded on title, 60 Hz, 0 errors. In-game mod UI/PNG decode on hardware and final artifacts rebuild remain pending. |
| **Transpilers / dynamic Harmony** | 📐 Design delivered; M0 plan contract fixed, implementation pending | [`docs/research/transpiler-harmony.md`](docs/research/transpiler-harmony.md) specifies an offline build-time transpiler host with real Harmony 2.3.3 (isolated ALC, `CodeInstruction`/`ILGenerator` capture back to Cecil IL), link-time facade surface, EH-aware injection and a static site evaluator for dynamic `Harmony.Patch`/`PatchProcessor` calls. M0 plan-contract fixes landed (`e25224f`; see [`plan-contract-fixes.md`](docs/research/plan-contract-fixes.md)); transpiler/EH implementation milestones M1–M5 remain pending, and the current Patcher handles attribute prefix/postfix/finalizer only. |
| **Rumble** | ✅ Fixed; NeXium-verified, hardware feel pending | Stock devkitPro SDL2 Switch joystick driver broke rumble (handheld pads never got a HID handle, amplitudes/frequencies were out of range, caps reported 0, only 1 handle). `native/mgruntime/patches/sdl2-rumble.patch` fixes handheld/No1 style candidate sets, requests 2 handles (fallback 1), maps amplitude 0..1 and fixed 160/320 Hz, reports caps and re-inits lazily; `monogame-rumble.patch` adds `mg-rumble:` diagnostics; `build.sh` wires both. Rebuilt `libmgruntime.a` 10,411,160 B (`79f6d7e2…`). NeXium `mg-smoke2` docked (No1/FullKey) and handheld (Handheld/Handheld) PASS with HID IPC cmd 203/0/206 rc=0; real-controller feel/tuning test pending. |
| **GUI / single entry point** | ✅ Implemented (Windows WPF); headless-verified | `StardewMAPI.nx.Builder` (`src/StardewMAPI.Nx.Gui`, `net11.0-windows`, built-in WPF only, no NuGet; `EnableWindowsTargeting` for Linux CI) + testable `src/StardewMAPI.Nx.Gui.Core` (180 tests; cross-platform path handling fixed in `d87f750`; log left/top-aligned with status-colored lines — green ok / yellow warn / red error+stack / white info — via `LogClassifier`, 93 tests, `c19f680`). Single-window form for game/mods/`prod.keys`/output/title/icon/version, NSP vs SD package, minimal AOT, `--zip`, Docker mode and advanced overrides; 15-check preflight/doctor with fix hints; runs `stardewmapi-nx build`, streams the live log, shows stage chips (`prepare → patch → bake → aot → link → package → nsp`), supports cancel, reads `build-manifest.json` and saves settings to `%APPDATA%\StardewMAPI-nx\gui-settings.json`. WPF app is compile-verified headless only (interactive UI not exercised). The CLI advertises `--content-root`/`--no-content-root`, so the GUI's content-root field/capability check works and NSP builds inherit the `romfs:/Content` default; **Full** mod AOT stays disabled until the CLI advertises full AOT inputs. Keys contents are never displayed, logged, copied or persisted. |
| **On-screen keyboard (OSK)** | ❌ Not implemented | In-game text input works; the system software keyboard is not wired up (low priority). |

### Verified baseline

- **Reference hardware:** Nintendo Switch V2 (Mariko), HOS 23.6.0, CFW UltraNX 3.1 R4 (Atmosphere-based), handheld 1280×720; official Stardew Valley 1.6.15.13 (Global `0100E65002BB8000`, Japan `01009DF004CBC000`).
- **Current unified vanilla NRO:** 234,924,240 B, SHA-256 `947e4463af88c44ffd5c7b6584546be0f0681665a8a289072b7528ef830bb6bc`, built from the hw4 AOT set (72 modules, 235,615/236,411 methods, BCL patch 4 edits) + rumble `libmgruntime.a`; NeXium boot: 60 Hz at 1280×720, audio + `mg-rumble:` lines, 0 errors, no `ErrorLogs/`. Real-hardware validation (load/save, display 720p/Full HD, rumble) pending.
- **Save-load-fix NRO (`hw4`):** 234,920,144 B, SHA-256 `91cfe3df…9b3304`; desktop reflection-only probe loaded both the new plain-XML save and the imported official save end to end; hardware round-trip pending.
- **Mods NRO / NSP (`a3998b4`):** NPCMapLocations 3.5.2 mods NRO 266,351,552 B, SHA-256 `86b942dc…` (81 modules, 280,273/281,070 methods, `.text` 121,500,256 B, 2.53 MiB CALL26 headroom); mods NSP 690,424,024 B, SHA-256 `109105a9…`; NeXium boot: `Loaded 1 mods`, NPCMapLocations loaded on title, 60 Hz, 0 errors.
- **NSP compat / host NSP (`4f53613`):** MonoGame compat DLL 768,512 B `daf83eba…` (TitleContainer devoptab/absolute paths); host NSP with the official Switch icon `3dce0294…`, statically verified; final rebuild + hardware launch pending.
- **Save/import evidence:** earlier hardware `launcher.log` shows `mg-audio:` startup, `switch-saves:` read-only mount/import of the official save and 1920×1080 depth targets; the hw3 load failure was caused by the reflection-reader bugs (now fixed in the BCL patch), not the zlib file.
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
        P6["stage_nsp<br/>via nsp / build --nsp (after package)<br/>elf2nso · npdmtool · nacptool · RomFS+Content<br/>hacbrewpack → unsigned NSP (+ stdlib zip)"]
        P0 --> P1 --> P2 --> P3 --> P4 --> P5
        P5 --> P6
    end

    G --> P0
    M --> P0
    S -.-> P0
    K -.-> P6
    P5 --> O1["SD payload<br/>NRO + Content + mods"]
    P6 --> O2["Homebrew NSP<br/>(+ optional -nsp.zip)"]
```

| Stage | What it does | Main outputs |
| --- | --- | --- |
| **`stage_prepare.sh`** | Validates the game directory (`Content/`, `Stardew Valley.dll`, `MonoGame.Framework.dll`), copies Content/assemblies/mods/overlay into a work directory outside the repo. | `prepare.json`, staged `game/`, `mods/`, `overlay/` |
| **`stage_patch.sh`** | Runs `GamePatcher` offline IL passes on `Stardew Valley.dll` (+ optional `Newtonsoft.Json.dll`), optionally swaps in the MonoGame 3.8.6.1 compatibility DLL and `ContentReaders.dll` (`--content-readers`), runs the mod Harmony `Patcher` when mod DLLs exist, and generates P/Invoke stubs (`NativeStubs`). Passes include desktop-service stubs (`stub-sdk`, clipboard, process kill, keyboard, local multiplayer, deep cloner, screenshots), controller glyph switching, LZ4/Newtonsoft dynamic-code removal, `register-baked-content-readers`, `add-item-should-serialize-overrides`, the gated `nsp-content-root` pass (`--content-root [ROOT]`, default `romfs:/Content`, recorded in `patch.json`), the opt-in `compress-saves-zlib` pass (`--zlib-saves`, `zlibSaves` in `patch.json`) and the opt-in diagnostic `save-timing` pass (`--save-timing`, `saveTiming` in `patch.json`). | `patch/game/managed/`, `game-patch-report.json`, `native-stubs/pinvoke_stubs.c`, `patch.json` |
| **`stage_bake.sh`** | Host-side (when mods are present): plans/applies supported mod Harmony patches, re-derives the baked plan from the apply report (`Patcher apply --plan-out/--full-plan-out`, manifest UniqueID owners via `--mods-dir`, nested `+` names, deterministic), generates and compiles `BakedMods.dll` (catalog + API proxies + executable bootstrap), stages no-JIT `StardewModdingAPI.dll` + closure, `StardewMAPI.Nx.ModContent.dll`, `0Harmony` facade and mod DLLs into `aot-inputs/`, patches `StardewModdingAPI.dll` with `use-managed-mod-content-images` (auto-detected helper or `--mod-content-images`) and patches `Newtonsoft.Json.dll` dynamic delegates by default; `modContentImagesPatch`/`newtonsoftPatch` in `bake.json`. `--minimal-aot-inputs` keeps the runtime set small. | `catalog/`, `BakedMods.dll`, `aot-inputs/`, `bake.json`, `smapi-internal/` |
| **`stage_aot.sh`** | Auto-patches the SDK net9.0-libnx `System.Private.Xml.dll` via `GamePatcher.Cli patch-bcl` (11 edits: 4 correctness writer + reader R1/R2/R3 plus 7 metadata-cache performance edits; unless disabled), trims with ILLink, raises mono trampoline pools (e.g. `ntrampolines=65536`, `nimt-trampolines=65536`), compiles every module with `mono-aot-cross` (`full,static,direct-icalls,direct-pinvoke`), validates trimmed↔RomFS MVID/SHA-256. Supports extra mod roots and `--extra-library-trim` to fit the AOT `.text` budget. | AOT objects, `romfs/` (trimmed DLLs + `icudt77l.dat`), `mono_aot_modules.h`, `aot-manifest.json` |
| **`stage_link.sh`** | Builds the native launcher (`src/native`) and statically links AOT objects, mono-nx runtime, ICU, libnx, libmgruntime/SDL2/FAudio (with display v2 + rumble patches), NVK `libvulkan.a`, P/Invoke stubs, BCL-native stubs and the AOT method-table linker script. | `StardewMAPI-nx.elf`, `StardewMAPI-nx.nro`, `.map`, `.nacp`, `link-manifest.json` |
| **`stage_package.sh`** | Assembles `sdcard/` (`switch/StardewMAPI-nx.nro`, `switch/StardewMAPI-nx/Content`, `mods-builtin.json`, optional zip; SD layout below). In baked-mod mode stages `smapi-internal/`, data-only mod folders (DLLs stay AOT-compiled in RomFS) and a `mods-builtin.json` derived from `bake.json`. The SD-package zip (`--zip`) still requires `zip` on the host PATH. | `sdcard/`, `package-manifest.json`, optional `.zip` |
| **`stage_nsp.sh`** | Run by `stardewmapi-nx nsp` or `build --nsp` (always after `package`, or via `--from-stage nsp`, or directly): builds an unsigned homebrew NSP with embedded `Content/` at RomFS `/Content`, optional `smapi-internal/` and mod data, validates with PFS0 parser + `hactool`, writes `nsp-manifest.json`. Keys are mounted read-only and only key names are logged. The CLI adds Docker wrapping, preflight, optional built-in NSP zip and artifact reporting. | `StardewMAPI-nx-<version>.nsp`, `nsp-manifest.json`, optional `StardewMAPI-nx-<version>-nsp.zip` |

`stardewmapi-nx build` orchestrates `prepare → patch → [bake] → aot → link → package`; with `--nsp` it appends an `nsp` stage at order 7 after `package`, and `stardewmapi-nx nsp` runs only the NSP stage (wrapped in the toolchain container by default on Windows/macOS, with `prod.keys` mounted read-only). Host stages run through bash (on Windows, Git for Windows/MSYS2 bash — the WSL `System32` stub is skipped); `aot`, `link` and `nsp` are wrapped in the pinned toolchain container by default on Windows/macOS. Every stage logs to `<workdir>/logs/<stage>.log`; the run writes `<output>/build-manifest.json` (stage statuses, durations, args, logs, artifact SHA-256s, and the `Nsp` summary when requested). `--zip` forwards to `stage_package.sh` and, for `nsp`/`build --nsp`, also creates `<output>/StardewMAPI-nx-<version>-nsp.zip` (NSP + `nsp-manifest.json`) using the stdlib `ZipFile` writer — no external `zip` needed for the NSP archive.

### CLI (`stardewmapi-nx`)

| Command | Purpose |
| --- | --- |
| `doctor` | Probe .NET, Docker/WSL, toolchain image, stage scripts, submodule, NeXium, test NROs, `mtp-tool`, optional game path; NSP checks (`nsp-files`, `nsp-toolchain`, `nsp-hacbrewpack`, `nsp-keys`, `nsp-content`, `nsp-output`, `nsp-content-root`) via `--workdir`, `--keys`, `--content-dir`, `--output`. |
| `game inspect` / `inspect` | Validate a desktop game install and scan mod manifests. |
| `mods inspect`, `mods validate` | Scan mod folders, resolve dependencies/load order, analyze mod DLLs. |
| `analyze` | Static Mono.Cecil analysis with compatibility gates (`GateVerdict` Pass/Warn/Fail/Unknown, `ModKind`, `BakeDecision`, 13 gates), Harmony/dynamic/native/API-proxy/content checks and recommendations. The standalone `stardewmapi-nx-analyzer` (`analyze` or `scan`, `--report <path-or->`, `--format markdown/text/json`) writes the deterministic user report (`stardewmapi-nx.analyzer-report/1`). |
| `plugin list` / `plugin probe` | Inspect the built-in `Switch-Smapi` embedded plugin and mark Atmosphere-only pieces inactive. |
| `plan` | Read-only build plan (resolution + analysis + plugin contributions). |
| `build` | Run the real offline pipeline: `--game-dir`, `--mods-dir`, `--workdir`, `--output`, `--overlay`, `--monogame-dll`, `--content-readers`/`--no-content-readers`, `--smapi-dll`/`--smapi-dir`, `--build-harmony`, `--no-bake`, `--fresh`, `--from-stage <stage>` (prepare, patch, bake, aot, link, package or nsp), `--skip`, `--inputs-dir`, `--docker`/`--no-docker`, `--docker-image`, `--zip`, `--dry-run`, `--json`, `--content-root [ROOT]` / `--no-content-root`. With `--nsp`: `--keys`, `--content-dir`/`--no-content`, `--user-content`, `--link-dir`, `--title-id`, `--title`, `--author`, `--icon`, `--key-generation`, `--hacbrewpack`, `--hactool`, `--no-mod-data`. `--nsp` defaults the patch content-root to `romfs:/Content`. |
| `nsp` | Run only the NSP stage (`scripts/stage_nsp.sh`) on existing link outputs + Content; same NSP options plus `--content-dir`/`--no-content`, `--zip`, `--dry-run`, `--json`. |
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

- **Launcher (`src/native/`)**: libnx NRO entry. Creates the SD runtime tree under `sdmc:/switch/StardewMAPI-nx/`, sets `HOME=/switch/StardewMAPI-nx/home`, `XDG_*` under it and `TMPDIR=/switch/StardewMAPI-nx/tmp`, initializes RomFS and mono-nx (`aot_config.ini`, ICU, unbuffered `sdmc:/switch/StardewMAPI-nx/logs/launcher.log`, constrained-heap split in `shared/heap.c`), registers AOT modules (CoreLib first), optionally mirrors `romfs:/Content/ContentHashes.json` (setting `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content`), `romfs:/smapi-internal` and `romfs:/Mods` to SD for NSP builds, runs the read-only save import, opens the configured entry assembly (`/Stardew Valley.dll`, or `/BakedMods.dll` for baked mods) under `MONO_AOT_MODE_FULL`, then `chdir("sdmc:/switch/StardewMAPI-nx")`, `mono_jit_exec` and exits cleanly to hbmenu.
- **Native runtime patches (`native/mgruntime/patches/`)**:

  | Patch | Purpose |
  | --- | --- |
  | `sdl2-vulkan.patch` | Switch SDL2 driver: Vulkan WSI window support, fixed 1920×1080 virtual display, `SetWindowResizable` hook, no undock 1280×720 reset. |
  | `sdl2-audio.patch` | 1024-frame audio device period, SDL mixer on core 2, bounded-wait audio changes. |
  | `sdl2-rumble.patch` | Switch SDL2 joystick HID vibration: handheld/No1 style candidates, 2 handles (fallback 1), amplitude 0..1, 160/320 Hz, capability reporting, lazy re-init on style changes, `mg-rumble:` logs. |
  | `monogame-switch.patch` | MonoGame DesktopVK Native/SDL adaptation for Switch (`"mgruntime"` dlshim, Switch controller mapping, `SDL_GetDesktopDisplayMode` as `CurrentDisplayMode`, Design C v2 `SetOutputResolution`/viewport scaling). |
  | `monogame-rumble.patch` | `mg-rumble:` diagnostics for `MGP_GamePad_GetCaps`/`MGP_GamePad_SetVibration`. |
  | `monogame-buffer-sync.patch` | VMA flush for non-coherent CPU→GPU buffers and safe in-flight buffer discard (fixes torn/flickering sprites on NVK). |
  | `monogame-vma-errors.patch` | VMA error checks/diagnostics, staging cleanup, fewer memory leaks. |
  | `monogame-faudio-xact.patch` | Fills `FAudioBuffer` in `MGA_Buffer_InitializeXact` (XACT music/SFX), correct ADPCM duration, `mg-audio:` diagnostics. |

- **MonoGame managed compatibility (`native/monogame-compat/`)**: builds a MonoGame 3.8.6.1-based `MonoGame.Framework.dll` with the legacy 3.8.0.1641 API surface Stardew 1.6.15 references (96 types / 454 members), display Design C v2, and the NSP RomFS stream fix (`TitleContainer.OpenStream`/`OpenStreamNoException` accept devoptab/absolute paths such as `romfs:/...` and `sdmc:/...` via `MG.OpenRead`/`PlatformOpenStreamDirect`; compat DLL 768,512 B `daf83eba…`) in `patches/monogame-stardew-compat.patch`.
- **No-JIT SMAPI (`external/Switch-Smapi`, embedded plugin)**: SMAPI 4.5.2 fork with `SMAPI_NO_JIT` build mode, `IPlatformHost`/`IBakedModCatalog`/`EmbeddedEntry.Run`, `HarmonyPlanRegistry`, and an AOT-safe `0Harmony` stub facade. The host adapter (`src/StardewMAPI.Nx.Host`) implements POSIX-rooted SD paths under `/switch/StardewMAPI-nx/...` and leaves optional gamepad/rumble hooks unset. Atmosphere `exefs/subsdk9`, `main.npdm` patching, IPS generation and the SD logger bootstrap are inactive here.
- **Offline mod pipeline**: analyzer compatibility gates + report (fail/warn/pass per gate, bake decisions) → `Patcher` (attribute prefix/postfix/finalizer, `__state`, ref/out args, `__instance`/`__result`/`__N`/`___field`; transpilers, dynamic `Harmony.Patch` calls, instance patches and EH-bearing targets unsupported) → `Baking` catalog/proxies/bootstrap + apply-derived plan → `0Harmony` facade + `HarmonyPlanRegistry` + patched `Newtonsoft.Json` → AOT. `ContentReaders` maps all 333 XNB reader strings (323 registrations + 10 pre-registered) and decodes DXT1/3/5 font atlases. Managed PNG mod content: `StardewMAPI.Nx.ModContent.dll` (all PNG color types/depths/filters/Adam7/tRNS/DEFLATE, premultiplied `Color[]` matching Skia) is staged and `StardewModdingAPI.dll` is patched by `stage_bake.sh` (`use-managed-mod-content-images`), so NPCMapLocations' `assets/buildings.png` no longer needs `libSkiaSharp`; the Analyzer gate update makes NPCMapLocations 3.5.2 Green/Bakeable (`MOD_CONTENT_PNG_MANAGED_DECODER` Info, non-PNG errors), and the on-device mod run is pending. Transpilers/dynamic Harmony have a design (`docs/research/transpiler-harmony.md`) with M0 plan-contract fixes landed; M1–M5 implementation pending.
- **XNB/content tooling (`StardewMAPI.Nx.Xnb`, `StardewMAPI.Nx.SwitchAssets`)**: XNB v5 parser (LZX/LZ4), reader/effect audit, PC-vs-Switch Content diff and optional overlay planner.

### SD-card and save layout

All runtime data lives in one SD folder, `/switch/StardewMAPI-nx/` (`sdmc:/switch/StardewMAPI-nx/`, POSIX `/switch/StardewMAPI-nx/...`), next to the NRO/NSP file. The launcher sets `HOME=/switch/StardewMAPI-nx/home` with `XDG_*` under it, `TMPDIR=/switch/StardewMAPI-nx/tmp`, and `chdir("sdmc:/switch/StardewMAPI-nx")` before `mono_jit_exec`. Nothing is read or written under `sdmc:/stardew/`; **no legacy `/stardew` migration is implemented** (the user removed the old ported data). Official console saves are still imported read-only from NAND at each boot into the new `Saves` path.

```text
sd root (sdmc:)
├── switch/
│   ├── StardewMAPI-nx.nro          # packaged NRO (sdcard/switch/StardewMAPI-nx.nro), sibling of the data folder
│   └── StardewMAPI-nx/
│       ├── Content/                # SD Content for NRO/SD mode; NSP mode mirrors only Content/ContentHashes.json here (Content stays in romfs:/Content)
│       ├── Mods/<folder>/          # mod data files (manifest, assets, i18n); DLLs are AOT-compiled; NSP mirrors romfs:/Mods here
│       ├── smapi-internal/         # SMAPI config/metadata/blacklist/i18n; NSP mirrors romfs:/smapi-internal here
│       ├── logs/launcher.log       # launcher/runtime log (and SMAPI-latest.txt)
│       ├── tmp/                    # TMPDIR
│       ├── official-save-data/     # read-only mirror of the official title's save data (switch_saves.c)
│       ├── saves-import/           # optional fallback folder for official saves (e.g. DBI/JKSV backups)
│       ├── mods-builtin.json       # packaged mod manifest (stage_package.sh)
│       ├── version.json            # package metadata (stage_package.sh)
│       └── home/
│           ├── .config/StardewValley/
│           │   ├── Saves/          # game saves: <farm>_<id>/{SaveGameInfo, <farm>_<id>}
│           │   └── startup_preferences
│           ├── .local/share/StardewValley/ErrorLogs/
│           └── .cache/
```

**Official Switch save import.** Before Mono starts, `src/native/switch_saves.c` enumerates the console's user save data for Stardew (`0100E65002BB8000` Global, `01009DF004CBC000` Japan), opens it read-only, mirrors it to `sdmc:/switch/StardewMAPI-nx/official-save-data/`, and imports folders containing `SaveGameInfo` into `sdmc:/switch/StardewMAPI-nx/home/.config/StardewValley/Saves/`. The official Switch 1.6.15.13 main save file is zlib-compressed (`78 9C`); the importer detects RFC 1950 zlib, streams it into a buffer capped at 64 MiB, promotes only validated XML (`SaveGameInfo` + main save), and falls back to a raw copy on any inflate/format failure. Existing saves are kept (first import wins); the console save data is never written, and export back to the console is not implemented. The game's own `SaveGame.TryReadSaveFile` also auto-detects a `0x78` first byte and wraps the stream in `Ionic.Zlib.ZlibStream(Decompress)` (the hw3 load failure was the reflection-reader bugs, not the zlib file); the launcher inflater remains as the safe path. A zlib save *writer* pass merged opt-in (`deb9530`: `compress-saves-zlib` / `--zlib-saves`, ~90 KB saves instead of ~3 MB, default off until hardware validation).

**NSP content-root work.** The content-root chain has landed (`e1c66f2`, CLI wiring `c6e1423`): GamePatcher's `nsp-content-root` pass rewrites `GameRunner..ctor` to select the content root from `STARDEWMAPI_NX_CONTENT_ROOT` (else `Content`) and makes `LocalizedContentManager.GetContentRoot()` return `/switch/StardewMAPI-nx/Content`; `stage_patch.sh --content-root [ROOT]` (default `romfs:/Content`) enables the pass and records `contentRoot` in `patch.json`; `stage_nsp.sh` embeds `Content/` at `romfs:/Content` and records `contentRoot` in `nsp-manifest.json`. `build --nsp` defaults the patch stage to `--content-root romfs:/Content` (override with `--content-root [ROOT]` or opt out with `--no-content-root`), and `doctor` adds an `nsp-content-root` check. The launcher detects `romfs:/Content/ContentHashes.json`, sets `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content` and mirrors `ContentHashes.json`, `romfs:/smapi-internal` and `romfs:/Mods` to SD under `sdmc:/switch/StardewMAPI-nx/` (keeping existing user configs such as `config.json`; SD-only files untouched), and Baking generates `/switch/StardewMAPI-nx/Mods/<folder>` paths. MonoGame compat `TitleContainer.OpenStream`/`OpenStreamNoException` now allow devoptab/absolute paths (`romfs:/...`, `sdmc:/...`) via `MG.OpenRead`/`PlatformOpenStreamDirect` (`4f53613`; new compat DLL 768,512 B `daf83eba…`), fixing the NSP RomFS Content load error; an NSP with the official Switch icon (256×256 JPEG from the user's own NSP) was built and statically verified (`3dce0294…`). The mods NSP with embedded Content was similarly built (`109105a9…`, 690,424,024 B) and its mods NRO booted in NeXium with NPCMapLocations. Remaining: final NSP/mods rebuild with the new `/switch/StardewMAPI-nx/` paths + performance fixes, and hardware install/launch via DBI with SD Content removed.

---

<a id="layout"></a>

## Repository layout

```text
StardewMAPI-nx/
├── README.md · README.ru.md · README.uk.md · README.zh.md
├── LICENSE · THIRD_PARTY_NOTICES.md · global.json · StardewMAPI-nx.sln
├── .gitattributes                       # LF for *.sh / *.patch (Docker bash/patch)
├── src/
│   ├── StardewMAPI.Nx.Cli/              # `stardewmapi-nx` CLI + real build orchestrator
│   ├── StardewMAPI.Nx.Core/             # game discovery/validation, mod graph, manifest parsing
│   ├── StardewMAPI.Nx.Analyzer/ (+ .Cli) # Cecil static analysis, compatibility gates + report
│   ├── StardewMAPI.Nx.Patcher/ (+ .Cli)  # offline Harmony scanner/plan/IL applier
│   ├── StardewMAPI.Nx.GamePatcher/ (+ .Cli) # game/Newtonsoft IL passes + BCL patch-bcl
│   ├── StardewMAPI.Nx.Baking/ (+ .Cli)  # BakedMods catalog, proxies integration, bootstrap, host sources
│   ├── StardewMAPI.Nx.Proxies/ (+ .Cli) # GetApi<T> scanner + reflection proxy generator
│   ├── StardewMAPI.Nx.ContentReaders/ (+ .Cli) # XNB reader activation + DXT decoders (ContentReaders.dll)
│   ├── StardewMAPI.Nx.ModContent/       # managed PNG mod-content decoder helper (net8.0, no SkiaSharp)
│   ├── StardewMAPI.Nx.Xnb/ (+ .Cli)     # XNB v5/LZX/LZ4 parser, content/effect audit
│   ├── StardewMAPI.Nx.NativeStubs/ (+ .Cli) # P/Invoke scanner + C stub generator
│   ├── StardewMAPI.Nx.Packaging/        # SD payload / NRO packaging helpers
│   ├── StardewMAPI.Nx.SwitchAssets/ (+ .Cli) # PC-vs-Switch Content diff + overlay planning
│   ├── StardewMAPI.Nx.Gui/              # WPF single-entry builder app (StardewMAPI.nx.Builder, Windows)
│   ├── StardewMAPI.Nx.Gui.Core/         # testable GUI logic: preflight, args, log/stage parsing, settings
│   ├── MonoGame.Framework.Reference/    # CI fallback Color reference stub for ModContent
│   ├── StardewMAPI.Nx.Plugins.Abstractions/ · StardewMAPI.Nx.Plugins.SwitchSmapi/ # plugin host + adapter
│   ├── StardewMAPI.Nx.Host/             # Switch AOT platform host (not in .sln; needs real no-JIT SMAPI)
│   └── native/                          # native launcher: main.c, switch_saves.c, Makefile, aot_config.ini, shared/, stubs/
├── tests/                               # 14 xUnit test projects (+ fixtures/StubSmapi, no game files)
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
| `src/` | .NET 11 host libraries and CLIs: `Cli`, `Core`, `Analyzer`, `Patcher`, `GamePatcher`, `Baking`, `Proxies`, `ContentReaders`, `ModContent` (net8.0 managed PNG helper), `Xnb`, `NativeStubs`, `Packaging`, `SwitchAssets`, `Plugins.*`, `Host`, `Gui` / `Gui.Core` (WPF builder + testable core), `MonoGame.Framework.Reference` (CI stub), plus `src/native/` (Switch launcher). |
| `tests/` | 14 xUnit test projects for the libraries/CLIs, ModContent, GUI Core, generated-code and runtime probes, and fixtures (no game files). |
| `scripts/` | Canonical stage scripts (`stage_prepare`, `stage_patch`, `stage_bake`, `stage_aot`, `stage_link`, `stage_package`, `stage_nsp`), `common.sh`, `build_hacbrewpack.sh`, `aot-trim/`, `docker/Containerfile.toolchain`, `nsp/`. |
| `native/` | Native/runtime bring-up components: `mgruntime` (DesktopVK + patched SDL2 + FAudio), `monogame-compat`, `hello`, `smoke`, `vk-smoke`, `xml-probe`. |
| `external/` | Git submodule `Switch-Smapi` (SMAPI 4.5.2 no-JIT fork + `0Harmony` facade, pinned `c3eaa12`). |
| `tools/` | CLI launch wrappers (`stardewmapi-nx.sh`/`.ps1`) and `mtp-tool` (Windows Switch MTP copy/delete helper, including `delete-dir` recursive file-by-file delete). |
| `docs/` | `ARCHITECTURE.md`, `research/` notes and evidence, `plans/` checklist/bring-up log, `superpowers/specs/` design spec. |

---

<a id="requirements"></a>

## Requirements

**Reference hardware:** Nintendo Switch V2 (Mariko), firmware HOS 23.6.0, CFW UltraNX 3.1 R4 (Atmosphere 1.12.3-based), handheld 1280×720; Stardew Valley 1.6.15.13 (Global `0100E65002BB8000` / Japan `01009DF004CBC000`). Development/testing also uses the **NeXium** emulator on Windows with the user's own dumps.

| Requirement | Details |
| --- | --- |
| **.NET 11 SDK** | `11.0.101` per `global.json` (`rollForward: latestFeature`). Used for the CLI, libraries, tests and the host CLIs. .NET 9 SDK (`9.0.102`) exists only inside the toolchain image for mono-nx ILLink. |
| **Windows GUI (optional)** | The WPF builder `StardewMAPI.nx.Builder` targets `net11.0-windows` and needs Windows + the .NET 11 SDK; the CLI and toolchain work on Windows and Linux. |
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

> **Experimental.** The host tooling, WPF GUI and vanilla NRO path work, but the port is still early preview: you build host CLIs/libraries, build the toolchain image, provide local link inputs, and run Docker on Windows/macOS. Hardware validation is pending for save load/save incl. the opt-in zlib writer, display Design C v2, rumble feel and in-game mod UI/PNG decoding; final NSP/mods rebuilds after the SD-path migration and NSP hardware install remain.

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

The solution now includes the WPF app `StardewMAPI.Nx.Gui` (Windows-only) and `StardewMAPI.Nx.Gui.Core` (+ its 180 tests). On non-Windows hosts, build/test the GUI Core project explicitly if the WPF app cannot restore/build there.

### 2. Build and run the WPF GUI (Windows; optional)

`StardewMAPI.nx.Builder` is a single-window .NET 11 WPF app (`src/StardewMAPI.Nx.Gui`, built-in WPF only, no NuGet packages) over `src/StardewMAPI.Nx.Gui.Core`. Build the solution/CLI first so the CLI DLL and helper tool CLIs exist:

```powershell
dotnet build src\StardewMAPI.Nx.Gui\StardewMAPI.Nx.Gui.csproj -c Release --nologo
dotnet test tests\StardewMAPI.Nx.Gui.Core.Tests -c Release --nologo
.\src\StardewMAPI.Nx.Gui\bin\Release\net11.0-windows\StardewMAPI.nx.Builder.exe
```

What it does:

- **Form/options:** game folder, optional mods folder, `prod.keys` path (contents checked for required key names only; never displayed, logged, copied or persisted), output and work folders, NSP vs SD package/NRO, title ID/name/author, version, icon (default `scripts/nsp/icon-256.jpg`), bake mods, ContentReaders, `--zip`, `--fresh`, start stage (`--from-stage prepare|patch|bake|aot|link|package|nsp`), minimal mod AOT, Docker Auto/Force/Disable, advanced `--inputs-dir`/image/CLI DLL/repo overrides.
- **Preflight ("Doctor"):** 15 read-only checks with OK/WARN/FAIL/SKIP and concrete fix hints — repo root + stage scripts, .NET 11, CLI DLL + capability detection via `build --help`, NSP support, content-root support, Docker + pinned toolchain image, built patch/bake tool CLIs, compat MonoGame DLL, no-JIT SMAPI DLL, game folder, mods folder, `prod.keys` (names only, outside repo), icon + `npdm.json`, writable output/work dirs, `zip` on PATH when requested.
- **Build runner:** starts `dotnet <stardewmapi-nx.dll> build ...` with `STARDEWMAPI_NX_ROOT` set, streams stdout/stderr live, parses `info: stage '<name>':` / failure lines into stage chips (`prepare → patch → bake → aot → link → package → nsp`), disables Build while running, **Cancel** kills the process tree, reads `<output>/build-manifest.json` on success and lists artifacts / enables **Open output folder**.
- **Settings:** saved to `%APPDATA%\StardewMAPI-nx\gui-settings.json` (form values only).
- **Status/limits:** the WPF app compiles and `Gui.Core` has 180 unit tests (headless; 93 `LogClassifier` tests); interactive UI launch/click-through has not been verified in this headless environment. The CLI now advertises `--content-root`/`--no-content-root` (the GUI's content-root field and NSP default apply), while **Full** mod AOT options remain disabled until the CLI advertises full AOT inputs (the current CLI uses minimal AOT inputs).

### 3. Build the pinned toolchain image

```bash
docker build --platform linux/amd64 \
  -f scripts/docker/Containerfile.toolchain \
  -t stardewmapi-nx-toolchain:20260219-rel3 scripts/docker
```

The image has no entrypoint; stages are invoked as `/bin/bash /repo/scripts/stage_<name>.sh --workdir /workdir`. `hacbrewpack` is built from the pinned v3.05 source inside the image; if you use an older image, `bash scripts/build_hacbrewpack.sh --workdir "$WORKDIR"` builds it into `<workdir>/toolchain/hacbrewpack`.

### 4. Build a vanilla or modded NRO with the CLI orchestrator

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

- Built helper CLIs are auto-discovered under `src/*/Cli/bin/{Release,Debug}/` (build the solution first; it now includes the `ModContent` PNG decoder and its `MonoGame.Framework` reference fallback). The compatibility MonoGame DLL defaults to `native/monogame-compat/out/MonoGame.Framework.dll` (build `native/monogame-compat/build.sh` if missing); `ContentReaders.dll` is generated automatically unless `--content-readers` or `--no-content-readers` is passed.
- On Windows/macOS, `aot`, `link` and `nsp` run in Docker (`--docker-image stardewmapi-nx-toolchain:20260219-rel3`); on Linux they run on the host when the toolchain is installed (`--docker`/`--no-docker` overrides). `stage_aot.sh` applies the BCL `patch-bcl` fix automatically (`--bcl-patch`/`--no-bcl-patch` in the script; `bclPatch` in `aot-manifest.json`).
- `stage_bake.sh` needs the no-JIT `StardewModdingAPI.dll` (built from `external/Switch-Smapi` with `-p:SMAPI_NO_JIT=true`; `--build-harmony` builds the `0Harmony` facade) and is enabled automatically when `--mods-dir` is given. It auto-detects `StardewMAPI.Nx.ModContent.dll`, stages it into `aot-inputs/` and patches `StardewModdingAPI.dll` with `use-managed-mod-content-images` (or pass `--mod-content-images PATH`); it also embeds the apply-derived Harmony plan (`--plan-out`/`--full-plan-out`, `--mods-dir` owners).
- Outputs: NRO at `<workdir>/build/link/StardewMAPI-nx.nro`, SD payload at `<output>/sdcard/`, `build-manifest.json`/`package-manifest.json` in `<output>`, stage logs in `<workdir>/logs/`. Add `--nsp --keys <prod.keys>` to run `stage_nsp.sh` as stage 7 after `package` (see below).
- For stage-by-stage manual runs, exact options and environment variables, see [`scripts/README.md`](scripts/README.md) and [`docs/research/cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) (including §6 for the NSP CLI).

### 5. Build an unsigned homebrew NSP (experimental)

`stardewmapi-nx nsp` packages the linked outputs (`<workdir>/build/link`: `StardewMAPI-nx.elf`, `romfs/`, `StardewMAPI.nx.nacp`) and `Content/` through `scripts/stage_nsp.sh`. `build --nsp` appends the same stage after `package`; `--from-stage nsp` runs only the NSP stage on an existing workdir.

```bash
# Full build + NSP in one command (add --zip for SD and NSP zips)
dotnet run --project src/StardewMAPI.Nx.Cli -- build \
  --game-dir "/path/to/Stardew Valley" \
  --workdir "$WORKDIR" --output "$WORKDIR/out" --version "$VERSION" \
  --nsp --keys "/path/to/prod.keys" --zip

# NSP only, from an existing link stage; --dry-run prints the Docker-wrapped command
dotnet run --project src/StardewMAPI.Nx.Cli -- nsp \
  --workdir "$WORKDIR" --output "$WORKDIR/out" --keys "/path/to/prod.keys" \
  --version "$VERSION" --zip

# Structure-only smoke NSP (no game Content; --no-content)
dotnet run --project src/StardewMAPI.Nx.Cli -- nsp \
  --workdir "$WORKDIR" --output "$WORKDIR/out" --keys "/path/to/prod.keys" \
  --no-content --dry-run --json -
```

- **Outputs:** `<output>/StardewMAPI-nx-<version>.nsp` + `nsp-manifest.json` (default title id `0100535444570000`, default icon `scripts/nsp/icon-256.jpg`, default Content `<workdir>/build/prepare/game/Content`; log `<workdir>/logs/nsp.log`). A host NSP built with the official Switch icon (256×256 JPEG from the user's own NSP via `--icon`) is `3dce0294…`; the default icon remains `scripts/nsp/icon-256.jpg`. `--zip` additionally writes `<output>/StardewMAPI-nx-<version>-nsp.zip` containing the NSP + `nsp-manifest.json` using the stdlib `ZipFile` writer; the SD-package zip (`stage_package.sh --zip`) still needs `zip` on the host PATH.
- **Keys:** `--keys` (or `STARDEWMAPI_NX_PROD_KEYS` / `STARDEWMAPI_NX_KEYS` / `~/.switch/prod.keys`) must be outside the repo; the path is mounted read-only (`/keys/prod.keys:ro` in Docker), contents are never read by the CLI or stored in manifests, and only key names are checked/logged.
- **Content root:** `build --nsp` defaults `stage_patch.sh` to `--content-root romfs:/Content` so the game reads Content from the NSP RomFS; override with `--content-root [ROOT]` (custom roots warn when embedded Content expects `romfs`) or opt out with `--no-content-root` (warns `[NSP_CONTENT_ROOT_DISABLED]`). `--content-root` is also available on plain NRO builds; `--content-root` and `--no-content-root` are mutually exclusive. `build-manifest.json` records `ContentRoot`; `plan --nsp` records the default.
- **Doctor NSP checks:** `stardewmapi-nx doctor --workdir "$WORKDIR" --keys "/path/to/prod.keys" [--content-dir <dir>] [--output <dir>]` reports `nsp-files`, `nsp-toolchain`, `nsp-hacbrewpack`, `nsp-keys`, `nsp-content`, `nsp-output` and `nsp-content-root` (reads `<workdir>/build/patch/patch.json`: OK when `contentRoot.mode=romfs`, WARN otherwise; read-only OK/WARN/SKIP, never fatal).
- **Docker:** on Windows/macOS `nsp` wraps `stage_nsp.sh` in `stardewmapi-nx-toolchain:20260219-rel3` by default (`--no-docker` for host). The image built from `Containerfile.toolchain` includes hacbrewpack v3.05; with an older image, run `bash scripts/build_hacbrewpack.sh --workdir "$WORKDIR"` once so `<workdir>/toolchain/hacbrewpack` is present.
- **Current limitation:** the content-root chain and RomFS `TitleContainer` fix are in place; a host NSP with embedded Content and the official Switch icon was built and statically verified (`3dce0294…`), and the earlier e2e NSP was 678,531,800 B with hactool NPDM/IVFC GOOD. Still pending: a final NSP rebuild with the new `/switch/StardewMAPI-nx/` paths + performance fixes, a real CLI-driven in-container NSP build, and DBI install/launch on hardware with SD Content removed. The CLI options were verified by dry-run/fake-script tests and doctor checks (117 CLI tests). Direct `docker run ... stage_nsp.sh` usage remains documented in [`scripts/README.md`](scripts/README.md).

### 6. Deploy and run

**NRO (current tested path):**

1. Copy the SD payload (`<output>/sdcard/` → SD root) with `tools/mtp-tool` (including `mtp-tool delete-dir` for recursive file-by-file deletes; DBI aborts folder deletes) or a card reader. The packaged layout puts the NRO at `/switch/StardewMAPI-nx.nro` and all runtime data under `/switch/StardewMAPI-nx/` (`Content/`, `Mods/`, `smapi-internal/`, `logs/`, `tmp/`, `home/`, ...). Keep `/switch/StardewMAPI-nx/Content/` (3,561 files, ~561 MB) on the SD card for NRO builds.
2. On the Switch, launch it from **hbmenu in title-takeover / full-memory mode** (hold **R** while selecting hbmenu / the title takeover option). The NRO needs the full application memory profile; applet mode is not sufficient.
3. Moderate first launch: Content loads from SD, the launcher sets up `/switch/StardewMAPI-nx/home`, the save import runs, and the game starts at the title screen. Logs: `sdmc:/switch/StardewMAPI-nx/logs/launcher.log`; game errors: `sdmc:/switch/StardewMAPI-nx/home/.local/share/StardewValley/ErrorLogs/`. No legacy `/stardew` migration is implemented.
4. Remove test builds/logs from the SD card when done. For the NeXium dev loop, delete the stale cached `<homebrew_dir>/<name>.nro` before each boot (`<NEXIUM_DATA_ROOT>/NRO/<name>.nro` for the patched binary, `%APPDATA%\NeXium\NRO\<name>.nro` for stock 0.1.0) or an old RomFS copy will be served.

**NSP (experimental):**

1. On the CFW Switch, open **DBI** and use its MTP responder: `5: SD Card install` or `6: NAND install`, then drop the `.nsp` into the DBI Explorer window (or copy it to the SD card and install from DBI → Browse SD Card). UltraNX 3.1 R4 ships signature patches (`sys-patch`); an unsigned homebrew NSP requires signature patches to launch. Do not install on a non-CFW console.
2. The installed title launches from the home menu as a full Application. Verify `launcher.log` for the `NSP romfs Content detected` / `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content` lines; saves/logs stay on SD under `/switch/StardewMAPI-nx/home/...` and `/switch/StardewMAPI-nx/logs/`.

**CLI quick examples:**

```bash
# Read-only inspection
stardewmapi-nx doctor --game "<path-to-Stardew-Valley>"
stardewmapi-nx game inspect --path "<path-to-Stardew-Valley>" --mods "<path-to-Mods>" --json
stardewmapi-nx mods validate --mods "<path-to-Mods>"
stardewmapi-nx analyze --mods "<path-to-Mods>" --assembly "<mod.dll>" --json
stardewmapi-nx plugin probe switch-smapi --switch-smapi-bin "<dir-with-compat-dlls>"
stardewmapi-nx plan --game "<path-to-Stardew-Valley>" --mods "<path-to-Mods>" --renderer vulkan --json

# Standalone analyzer report (Markdown/text/JSON: stardewmapi-nx.analyzer-report/1)
dotnet run --project src/StardewMAPI.Nx.Analyzer.Cli -- analyze "<mod.dll>" --report "<out>/mod-report.md" --format markdown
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

1. **Hardware validation batch** — boot the current unified NRO (`947e4463…`, hw4 AOT + rumble libs) on the Switch V2 and validate: load the new plain-XML save and the imported official save, re-save and reload (`ErrorLogs`/`launcher.log`); display Design C v2 across Windowed/Borderless/Fullscreen HD/Full HD (720p/1080p output, live 1280↔1920 switch, `startup_preferences`); rumble feel on handheld Joy-Cons and docked Pro Controller. Save-load BCL fix (4 correctness edits; desktop probe loads both real saves), save/load performance BCL metadata caches (7 edits, ~407k→~4k lookups, byte-identical output, `eb12b2f`; opt-in `save-timing` diagnostic pass ready) and rumble SDL2 HID fix are merged; hardware validation (including save/load timing) is pending. The zlib-compressed save **writer** pass merged opt-in (`deb9530`: `compress-saves-zlib` / `--zlib-saves`, ~90 KB saves, default off; the reader already auto-detects zlib) and needs hardware validation.
2. **Rumble feel tuning** — confirm actuator feel on hardware (NeXium validates IPC cmd 203/0/206 only); tune amplitude (0..1) / fixed 160/320 Hz mapping if needed; verify undock/re-dock and controller swaps trigger lazy re-init. GameCube ERM motors are out of scope; Stardew's direct `GamePad.SetVibration` path works without the SMAPI `Rumble` host hook.
3. **Mods end-to-end on device** — the mods e2e chain landed (`a3998b4`): managed PNG decoder `StardewMAPI.Nx.ModContent` (312 tests; byte-identical to Skia on 71/71 cases), `use-managed-mod-content-images` pass, ILLink parameter-name metadata + SMAPI.Toolkit metadata roots, default `SkiaSharp.dll` exclusion when the ModContent helper is staged, `stage_bake` BOM removal. NPCMapLocations 3.5.2 mods NRO (266,351,552 B `86b942dc…`; 81 modules, 2.53 MiB CALL26 headroom) booted in NeXium (`Loaded 1 mods`, NPCMapLocations on title, 60 Hz, 0 errors) and the mods NSP was built (690,424,024 B `109105a9…`). Next: hardware boot, verify in-game mod UI/PNG decoding (map overlay), then a Harmony-using mod; rebuild final artifacts after the SD-path migration; keep an ILLink preserve descriptor for TMXTile serialized types for TMX mods.
4. **NSP end-to-end** — `nsp`, `build --nsp`, content-root pass + CLI wiring, launcher mirrors, `nsp-content-root` doctor check and the RomFS `TitleContainer` devoptab fix (`4f53613`, compat DLL 768,512 B `daf83eba…`) have landed; a host NSP with official Switch icon was built and statically verified (`3dce0294…`). Remaining: final NSP rebuild with the new `/switch/StardewMAPI-nx/` paths + performance fixes, a real CLI-driven in-container NSP build, then DBI install + home-menu launch on hardware with SD Content removed. Optional `.nsz`.
5. **Transpilers / dynamic Harmony / EH targets** — design delivered in [`docs/research/transpiler-harmony.md`](docs/research/transpiler-harmony.md); M0 plan-contract fixes landed (`e25224f`; see [`plan-contract-fixes.md`](docs/research/plan-contract-fixes.md)): apply-derived plan embedded after `Patcher apply`, `Owner` = manifest UniqueID (`ModOwnerResolver --mods-dir`), nested type `+` normalization and deterministic ordering (Patcher 34 / Baking 78 tests). Implementation milestones M1–M5 (offline transpiler host with real Harmony 2.3.3, EH-aware injector, facade surface, dynamic site evaluator) remain pending; the current Patcher handles attribute prefix/postfix/finalizer only.
6. **GUI polish** — the WPF builder (`StardewMAPI.nx.Builder`) and Core are in `main` (CI fixed with `EnableWindowsTargeting`); the log view is left/top-aligned and status-colored via `LogClassifier` (`c19f680`, 93 classifier tests / 180 `Gui.Core` tests). Verify the interactive UI on a Windows desktop, optionally prefill `ContentRoot` with `romfs:/Content` for NSP output / add a `--no-content-root` toggle, and enable **Full** mod AOT options once the CLI advertises them.
7. **Remaining runtime hardening** — the delegate/reflection audit is complete ([`docs/research/aot-delegate-sites.md`](docs/research/aot-delegate-sites.md)): no game IL/BCL fix is needed for the five delegate registries (`TokenParser`, `GameStateQuery`, `Event`, `ItemQueryResolver`, `TriggerActionManager`), `StaticDelegateBuilder` or BmFont; residual risks are mod-path `TMXTile` trimmed members (TMX mods), the latent generic `GeneratedApiProxyRuntime.InvokeMethod`, exotic Newtonsoft generics, netcode/multiplayer-only `NetRefTypes` generics and 23 skipped generic wrappers. Remaining work: **system on-screen keyboard** (in-game typing works); NeXium visual verification is limited (NVK compute texture upload unsupported there), so visual/FPS checks require hardware; docked/VI scaling checks; release checkpoint/artifacts, Containerfile rebuild and a final docs pass after pending fixes.

**Known limitations by design:**

- No JIT/interpreter: mods relying on `Reflection.Emit`, dynamic Harmony patches, unsupported desktop APIs or native desktop libraries are flagged/rejected; changing mods requires rebuilding.
- Only a curated subset of SMAPI/Harmony patterns is supported: static attribute prefix/postfix/finalizer via `Patcher` (transpilers, dynamic `Harmony.Patch` and instance/EH targets are designed or gated but not implemented). NPCMapLocations 3.5.2 (pure SMAPI, no Harmony) is the first real test subject; its PNG loading is handled by the managed decoder, it analyzes Green/Bakeable, and the mods NRO booted in NeXium with `Loaded 1 mods` (in-game UI/hardware pending). The managed decoder supports PNG only (non-PNG data in a `.png` is rejected with SMAPI's invalid-PNG error).
- The analyzer gates are static IL heuristics (no data-flow/reflection discovery); a passing mod can still fail later in bake/compile/runtime, and the analyzer CLI exit code stays 0 on Fail/Warn — inspect the report/verdict.
- The WPF GUI is Windows-only and currently compile-verified headless (no interactive UI automation); `--content-root` is supported by the CLI (optional; `--nsp` defaults to `romfs:/Content`), while Full mod AOT inputs stay disabled until CLI flags exist.
- NSP files contain game content built from the user's own copy and are not release artifacts; the content-root pass, CLI wiring and RomFS `TitleContainer` fix exist, and an NSP with embedded Content was built and statically verified, but a final rebuild with the `/switch/StardewMAPI-nx/` paths and a hardware install/launch test are pending.
- The AOT delegate/reflection audit finds no fix needed for the default single-player path; mod-path residuals (`TMXTile` trimmed model members for TMX mods, generic API proxy calls, exotic Newtonsoft generics) and multiplayer netcode generics remain documented risks.
- The official Switch build uses sgen XML serializers; our port uses the reflection serializer path and therefore needs the BCL `System.Private.Xml.dll` fix (now 4 correctness edits writer + reader R1/R2/R3 plus 7 metadata-cache performance edits) for full save/load support. Hardware round-trip/timing of the fixed loader, the opt-in zlib save writer and the `save-timing` diagnostic are still pending.

---

<a id="docs"></a>

## Documentation

**Project docs**

- [Architecture](docs/ARCHITECTURE.md) — components, pipeline, runtime stack, constraints.
- [Initial plan & bring-up log](docs/plans/2026-12-19-initial-plan.md) — phase checklist and latest verified hardware results.
- [System design](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) — goals, non-goals, constraints.
- [Third-party notices](THIRD_PARTY_NOTICES.md) — licenses and upstream links.
- [Forks and upstream projects](docs/FORKS.md) — our published foundation forks (`DreadLord025/mono-nx`, `DreadLord025/dotnet_runtime`), what changed and why, and credits.
- [Build scripts README](scripts/README.md) — every stage script, option, manifest and exit code.
- [WPF GUI README](src/StardewMAPI.Nx.Gui/README.md) — `StardewMAPI.nx.Builder` form, preflight checks, build runner and settings.
- [Native launcher README](src/native/README.md) · [mgruntime README](native/mgruntime/README.md) · [monogame-compat README](native/monogame-compat/README.md) · [mtp-tool README](tools/mtp-tool/README.md)

**Research notes (`docs/research/`) — key documents**

- **Runtime bring-up:** [`vanilla-nro-bringup-v5.md`](docs/research/vanilla-nro-bringup-v5.md) (title-screen render loop, ContentReaders, DXT fonts) · [`vanilla-nro-bringup-v4.md`](docs/research/vanilla-nro-bringup-v4.md) · [`aot-trampolines.md`](docs/research/aot-trampolines.md) · [`aot-stage-hardening.md`](docs/research/aot-stage-hardening.md) · [`stardew-aot-spike.md`](docs/research/stardew-aot-spike.md)
- **Hardware defects:** [`hw-defect-audio.md`](docs/research/hw-defect-audio.md) · [`hw-defect-ui-scaling.md`](docs/research/hw-defect-ui-scaling.md) (v1 UI/world scale + v2 Design C 720p default/Full HD selectable) · [`hw-defect-rumble.md`](docs/research/hw-defect-rumble.md) (SDL2 Switch HID vibration root cause + fix; NeXium docked/handheld PASS, hardware feel pending) · [`aot-runtime-hazards.md`](docs/research/aot-runtime-hazards.md) · [`aot-delegate-sites.md`](docs/research/aot-delegate-sites.md) (delegate/reflection audit: default single-player path needs no fix; mod-path TMX/proxy residuals)
- **Saves:** [`xml-save-crash.md`](docs/research/xml-save-crash.md) (writer NRE + BCL `patch-bcl` + §7 addendum) · [`xml-load-crash.md`](docs/research/xml-load-crash.md) (load failure: reader R2/R3 AmbiguousMatch + collection materialization bugs, 4-edit BCL patch, desktop probe, hw4 NRO, zlib reader/writer analysis) · [`switch-save-compat.md`](docs/research/switch-save-compat.md) (official save layout, read-only import, zlib inflate addendum) · [`zlib-saves.md`](docs/research/zlib-saves.md) (`compress-saves-zlib` / `--zlib-saves` opt-in writer, ~90 KB saves, default off pending hardware) · [`save-load-performance.md`](docs/research/save-load-performance.md) (BCL metadata-cache perf patch 7 edits, ~407k→~4k lookups, opt-in `save-timing` pass; hardware timing pending) · [`xmlserializer-aot.md`](docs/research/xmlserializer-aot.md)
- **Analyzer, mods and SMAPI:** [`analyzer-gates.md`](docs/research/analyzer-gates.md) (gates, bake decisions, Markdown/text/JSON report; NPCMapLocations Green/Bakeable, PNG Info + non-PNG image errors) · [`mod-content-images.md`](docs/research/mod-content-images.md) (managed PNG decoder `StardewMAPI.Nx.ModContent`, Skia parity, `use-managed-mod-content-images` pass + `stage_bake` wiring) · [`plan-contract-fixes.md`](docs/research/plan-contract-fixes.md) (apply-derived Harmony plan, manifest UniqueID owners, nested `+` names) · [`transpiler-harmony.md`](docs/research/transpiler-harmony.md) (design for offline transpilers, dynamic Harmony, EH targets; M0 landed, M1–M5 pending) · [`mod-bake-stage.md`](docs/research/mod-bake-stage.md) · [`baked-mod-catalog.md`](docs/research/baked-mod-catalog.md) · [`mods-link-budget.md`](docs/research/mods-link-budget.md) (81-module mods NRO, ILLink parameter names / SMAPI.Toolkit metadata roots, SkiaSharp default exclusion, NeXium boot) · [`getapi-proxies.md`](docs/research/getapi-proxies.md) · [`harmony-stub-facade.md`](docs/research/harmony-stub-facade.md) · [`smapi-nojit-implementation.md`](docs/research/smapi-nojit-implementation.md) · [`smapi-bootstrap.md`](docs/research/smapi-bootstrap.md) · [`real-mod-test-subject.md`](docs/research/real-mod-test-subject.md)
- **Patching and content:** [`game-patcher-v2.md`](docs/research/game-patcher-v2.md) · [`content-readers.md`](docs/research/content-readers.md) · [`native-stubs.md`](docs/research/native-stubs.md) · [`xnb-effects-audit.md`](docs/research/xnb-effects-audit.md) · [`switch-assets-input.md`](docs/research/switch-assets-input.md)
- **Rendering and platform:** [`monogame-mgruntime-build.md`](docs/research/monogame-mgruntime-build.md) · [`monogame-managed-compat.md`](docs/research/monogame-managed-compat.md) · [`monogame-smoke-ladder.md`](docs/research/monogame-smoke-ladder.md) · [`monogame-vulkan.md`](docs/research/monogame-vulkan.md) · [`vk-smoke-nro.md`](docs/research/vk-smoke-nro.md) · [`hello-aot-nro.md`](docs/research/hello-aot-nro.md) · [`native-launcher.md`](docs/research/native-launcher.md) · [`mono-nx.md`](docs/research/mono-nx.md) · [`nexium.md`](docs/research/nexium.md) · [`nexium-memory.md`](docs/research/nexium-memory.md)
- **Packaging and pipeline:** [`nsp-packaging.md`](docs/research/nsp-packaging.md) · [`nsp-implementation.md`](docs/research/nsp-implementation.md) · [`nsp-romfs-stream-fix.md`](docs/research/nsp-romfs-stream-fix.md) (TitleContainer devoptab/romfs path fix, compat DLL `daf83eba…`, host NSP `3dce0294…` with official icon) · [`cli-build-pipeline.md`](docs/research/cli-build-pipeline.md) (build orchestrator; §6 NSP CLI, `build --nsp`, doctor NSP checks, `--zip`) · [`toolchain-layout.md`](docs/research/toolchain-layout.md) · [`ci.md`](docs/research/ci.md) (CI workflow; WPF/ModContent fixes noted in commits `7b7e9da`/`7ff5787`)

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
- **exelix11 (mono-nx, dotnet_runtime libnx port) and JohnUzoka (mono-nx / terrabuilder-nx)** — for proving .NET games can run on Switch homebrew through Mono AOT; our published foundation forks are [`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx) (fork of [exelix11/mono-nx](https://github.com/exelix11/mono-nx), branch `switch-improvements`/`master` @ `18b0df1`) and [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime) (fork of [exelix11/dotnet_runtime](https://github.com/exelix11/dotnet_runtime), libnx branch unchanged, `FORK_NOTES.md` on `fork-docs` @ `3c10796a7`); see [docs/FORKS.md](docs/FORKS.md).
- **StardewModders (mod-reference-assemblies)** — for publishable reference assemblies.
- **NeXium emulator developers** — for the open-source Switch emulator used in the dev loop.
- **rlaphoenix (hacBrewPack)** and **SciresM (hactool)** — for NSP packaging and validation tooling.
- All mod authors, testers and contributors in the Stardew Valley and Switch homebrew communities.

The **Switch-Smapi fork** at [`external/Switch-Smapi`](external/Switch-Smapi) is pinned to [`DreadLord025/Switch-Smapi`](https://github.com/DreadLord025/Switch-Smapi) (`c3eaa12`) and used as an embedded plugin (SMAPI 4.5.2 no-JIT compatibility layer, `0Harmony` facade, mod semantics), not as an Atmosphere bootstrap.

**Disclaimer:** Stardew Valley is a trademark of its respective owners. Nintendo Switch is a trademark of Nintendo. StardewMAPI-nx is **not affiliated with, sponsored by, or endorsed by** ConcernedApe, the SMAPI team, Sickhead Games, Nintendo, or devkitPro. The tool does not include or support proprietary SDKs, leaked software, game files, or license bypassing. You must supply your own legally obtained game copy; distribution of game files or rebuilt game binaries is not permitted.
