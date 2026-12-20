**English** | [Русский](README.ru.md) | [Українська](README.uk.md) | [中文](README.zh.md)

<div align="center">

# StardewMAPI-nx

**An offline AOT mod baker and runtime port that turns your own desktop copy of Stardew Valley 1.6.15.x and SMAPI mods into a Nintendo Switch homebrew NRO.**

[![Status](https://img.shields.io/badge/status-early%20preview-F59E0B?style=for-the-badge)](#status)
[![License](https://img.shields.io/badge/license-MIT-22C55E?style=for-the-badge)](LICENSE)
[![Host](https://img.shields.io/badge/host-Windows%20%7C%20Linux-3B82F6?style=for-the-badge)](#requirements)
[![Target](https://img.shields.io/badge/target-Switch%20homebrew%20NRO-E11D48?style=for-the-badge)](#how-it-works)
[![.NET](https://img.shields.io/badge/.NET-11-7C3AED?style=for-the-badge)](#requirements)
[![Toolchain](https://img.shields.io/badge/toolchain-Docker%20%7C%20WSL2-0EA5E9?style=for-the-badge)](#requirements)

</div>

> [!IMPORTANT]
> **Early preview — host tooling implemented; runtime bring-up in progress.** The solution builds with 0 warnings and **714 passing tests** across `Core` (98), `Analyzer` (11), `Packaging` (29), `SwitchAssets` (61), `Patcher` (25), `GamePatcher` (104), `Baking` (76), `ContentReaders` (64), `NativeStubs` (70), `Xnb` (70), `Proxies` (53) and the `stardewmapi-nx` CLI (53). Host-side commands (`doctor`, `game inspect`, `mods inspect`, `mods validate`, `analyze`, `plugin list|probe`, `plan`, `build` scaffold, `version`) work. The **Mono AOT hello-world NRO** (`native/hello`) is built and verified booting in NeXium under `MONO_AOT_MODE_FULL` and on a real Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4). The **raw Vulkan NVK smoke NRO** (`native/vk-smoke`, `VK_NN_vi_surface`, 1280×720 RGBA8, FIFO, 3 swapchain images) presents 300 frames and PASSes in NeXium and **on a real Switch V2** (verified on hardware: clean return to hbmenu). The **MonoGame DesktopVK smoke NRO** (`mg-smoke.nro` — `libmgruntime.a`, patched SDL2 Vulkan WSI, FAudio, NVK) clears 300 frames at 60 Hz and PASSes in NeXium and **on a real Switch V2** (verified on hardware: solid CornflowerBlue ~5 s, clean return to the menu). The MonoGame DesktopVK / NVK renderer, the Stardew AOT build and real Stardew NRO generation are **not finished yet**; full `build` currently generates a build plan and stage skeletons, not a playable NRO.

---

## Contents

- [Overview](#overview)
- [Status & roadmap](#status)
- [How it works](#how-it-works)
- [Switch-Smapi embedded plugin](#switch-smapi)
- [Requirements](#requirements)
- [Planned CLI](#planned-cli)
- [Repository layout](#layout)
- [Getting started](#getting-started)
- [License](#license)
- [Documentation](#docs)
- [Credits & disclaimer](#credits)

---

<a id="overview"></a>

## Overview

**StardewMAPI-nx** is an open-source toolchain that aims to take a user's own desktop copy of **Stardew Valley 1.6.15.x** (Steam, GOG, or any equivalent local install) together with a folder of **SMAPI mods**, and build a self-contained **Nintendo Switch homebrew NRO** with the mods compiled in ahead of time (AOT).

The game and mods are processed **offline on a Windows or Linux host**. Switch-specific presentation assets (for example controller button glyphs) can optionally be overlaid from the user's own Switch dump. No game files are distributed with this repository.

| It is | It is not |
| --- | --- |
| An offline AOT builder for your own desktop game and SMAPI mods | A mod loader for the official Switch eShop game |
| A homebrew NRO built on open components (`mono-nx`, MonoGame DesktopVK, Mesa NVK, SDL2, FAudio, libnx) | A distributor of Stardew Valley, mods, console keys, or game dumps |
| An ahead-of-time pipeline (Mono AOT + LLVM) for ARM64 Horizon OS | A JIT-based runtime; adding or changing mods means rebuilding the NRO |
| A homebrew project built on open tools that does not use the official Switch title | Affiliated with or endorsed by ConcernedApe, SMAPI, Nintendo, or devkitPro |

> **Pipeline in one line:** your game + your mods → offline Harmony IL rewriting → Mono AOT + LLVM → Vulkan-linked NRO → SD-card payload.

---

<a id="status"></a>

## Status & roadmap

> **Current stage:** Phase 1 — host tooling implemented (early preview); Phase 2 — Mono AOT hello-world NRO boots in NeXium, renderer/game bring-up in progress.

| Phase | Scope | Status |
| --- | --- | --- |
| **0 — Scaffolding** | Repository setup, `external/Switch-Smapi` submodule, design/plan, documentation, CI | **Done** |
| **1 — Host builder MVP** | Game validation, mod graph, analyzer, offline Harmony patcher prototype, plugin host, CLI, packaging, Switch asset diff, tests | **Implemented** (CLI covers `game inspect`, `mods inspect`, `mods validate`, `analyze`, `plan`, `build` scaffold; runtime stage wiring in progress) |
| **2 — Runtime bring-up** | Mono AOT hello-world NRO, DesktopVK + NVK renderer, vanilla game boot | **In progress** (libnx smoke NRO and Mono AOT hello-world NRO boot in NeXium; Mono AOT hello-world verified on real Switch V2 hardware; raw Vulkan NVK smoke NRO PASSes in NeXium and on real Switch V2 hardware; Stardew managed AOT compile spike passed — `Stardew Valley.dll` 53,976/53,999 methods in 28.5 s, trimmed set 71/72 DLLs (see `docs/research/stardew-aot-spike.md`); `stage_aot.sh` hardened end-to-end (14 game inputs → 71 trimmed → 71/71 AOT, 231,963/232,780 methods, 124.8 s); MonoGame DesktopVK `mgruntime` built (`libmgruntime.a`, patched `libSDL2.a` with Vulkan WSI, `libFAudio.a`) and `mg-smoke.nro` (MonoGame clear-screen via Mono AOT + NVK) PASSes in NeXium — 300 frames CornflowerBlue at 60 Hz; **verified on real Switch V2 hardware** — clean return to the menu; native launcher + `stage_link.sh` verified end-to-end (`stage_aot` hello → NRO 61.5 MB → NeXium boot); XNB content audit (3,550 files, 57 reader types; all 1,019 textures `Color`) + rebuilt Vulkan `ShadowRemove` effect XNB (1,486 B, offline-verified) (`docs/research/xnb-effects-audit.md`); **full vanilla pipeline linked**: `stage_patch` v2 (GamePatcher 9/9 + MonoGame swap + NativeStubs 2,963 stubs) → `stage_aot` (71 DLLs, 231,775/232,595 methods, `.text` 96.5 MiB) → `stage_link` → `StardewMAPI-nx.nro` 225,352,060 B; NeXium boot reaches managed `Main`, first failure `GameRunner..ctor` JIT attempt (13 MonoGame API gaps) + `GetFolderPath` Debug.Fail (`docs/research/vanilla-nro-bringup.md`); fixes in progress; **MonoGame smoke ladder rung 2 PASSes in NeXium** — `SpriteBatch`/`SpriteEffect` + `BasicEffect` (`mw3d draws=600`), gamepad via SDL mapping, FAudio tone, 27/27 pixel snapshots (`mg-smoke2.nro` 77.7 MB on SD for hardware test); link workarounds (`.mono_aot_method_tables` linker script/specs + 105 weak BCL-native stubs) + launcher HOME fix integrated — repo-only vanilla link 225,352,060 B (0 undefined), NeXium passes `Program.WriteLog` and the game writes `ErrorLogs/NullPlayer_*.txt` (first failure was `GameRunner..ctor` JIT); **MonoGame managed compat DLL built** (`native/monogame-compat`: 0 missing types/members vs Stardew references, 96 types/454 members; AOT `Stardew Valley.dll` 46,265/46,288, skipped 47→23, `GameRunner..ctor` compiled; totals 231,833/232,629, `.text` 96.60 MB); `mg-smoke2` hardware run 1 confirmed gamepad (10 stick events) and the FAudio beep but showed torn/flickering sprites — fixed in `native/mgruntime/patches/monogame-buffer-sync.patch` (missing VMA flush for NVK non-coherent mapped dynamic buffers + in-flight discard reuse; new NRO **verified PASS on hardware**: steady sprites + gradient quad, movable square, audible beep, 50 input events); **vanilla bring-up v3** (compat DLL + HOME + `sdmc:/stardew/Content`): boot passes `GameRunner..ctor`, NVK/SDL init, XACT wave banks, `ContentHashes.json`, XNB loading from SD through reflection readers, then aborts on `Ran out of trampolines of type 0 ... (limit 4096)` at `Data/Weapons.xnb`; diagnostic `ntrampolines=65536` loads all `Data/*`, `LooseSprites`, `Maps`, `Lighting`, `Cursors`, `TileSheets`, `Characters/Farmer` and hits `VK_ERROR_OUT_OF_DEVICE_MEMORY` at `Characters/Farmer/pants.xnb` texture upload (NeXium guest memory; 96 live GPU allocs = 287 MB, 0 frees) (`docs/research/vanilla-nro-bringup-v3.md`); `stage_aot.sh` adds AOT trampoline pools (`ntrampolines`, default 65536, min working 4608; `AOT_TRAMPOLINE_OPTIONS` for other pools): boot with 65536 loads all 51 XNBs (`Data/*`, `LooseSprites`, `Maps`, `TileSheets`, `Characters/Farmer/{hairstyles,shirts,pants}`) then hits the GPU OOM; +28 B `.text`/trampoline, NRO +1.72 MB vs 4096; `docs/research/aot-trampolines.md`); **ContentReaders**: `StardewMAPI.Nx.ContentReaders` emits `ContentReaders.dll` (176,640 B, SHA-256 `f5387c8f…2022`; original Color-only build was 173,568 B `b8fcf29d…8210`; Dxt1/3/5 font-atlas decoding added in v5) registering all 333 XNB reader strings via `ContentTypeReaderManager.AddTypeCreator` (323 registered — 317 MonoGame closed-generic, 4 baked replacements for internal readers, 2 direct `xTile`/`BmFont` — plus 10 already pre-registered; 0 unmapped; 333/333 exact keys verified in a desktop probe; 10 real XNBs load through generated readers) and GamePatcher pass `register-baked-content-readers` inserts `ContentReaderRegistration.Register()` into `Game1::.ctor` (`--content-readers`; real apply verified); on-device AOT/NeXium e2e pending (`docs/research/content-readers.md`); **`XmlSerializer` probe**: `native/xml-probe` (22 AOT modules, NRO 96,736,440 B) PASSes in NeXium — mono-nx full AOT reports `IsDynamicCodeSupported=false`, so the BCL `XmlSerializer` takes its `ReflectionOnly` reader/writer path and produces byte-identical XML to desktop .NET 9 for all Stardew-shaped patterns (8/10 pass; 2 expected `IDictionary` BCL failures); no workaround needed (`docs/research/xmlserializer-aot.md`); **NeXium memory root cause** (`docs/research/nexium-memory.md`): the `VK_ERROR_OUT_OF_DEVICE_MEMORY` is the guest libnx/newlib heap half (768 MiB of NeXium's hard-coded 1.5 GiB NRO heap) — NVK `memalign()`s every GPU allocation from it, and no env/config/CLI knob exists; a rebuilt memory-patched NeXium (heap `0xCC000000`, 1632+1632 MiB split) passes `pants.xnb`, compiles shaders and presents the first frame under Dynarmic (heap peak 950.5 MiB; Rustarmic diverges in `nak_rs`; stock binary and user `%APPDATA%\NeXium` untouched; hardware ~3.1 GB heap split 1574+1570 MB is unaffected); **Vanilla bring-up v5 — title-screen render loop reached**: `stage_patch --content-readers` (compat MonoGame + 10 passes incl. `register-baked-content-readers`; Stardew Valley.dll 5,390,848 B `013d50cf…`) → `stage_aot` (15 roots, 72 modules incl. `ContentReaders.dll` 3,723/3,723, 235,556/236,352 methods, `ntrampolines=65536`) → `stage_link` → **NRO 229,931,816 B SHA-256 `f4effed3…c07d5`**; the first boot exposed 23 Dxt3 SpriteFont atlases → `BakedTexture2DReader` now decodes Dxt1/3/5 (`BakedDxt`, parity vs MonoGame `DxtUtil` PASS; `ContentReaders.dll` 176,640 B `f5387c8f…2022`); in NeXium 0.1.0 (patched 1632+1632 MB and **stock** 1024+512 MB heap split) the NRO runs a steady **60 Hz present loop for 4+ minutes** (13,200 frames, 0 errors, no `ErrorLogs/`, 3,000 frames in an injected-input run) — textures invisible in NeXium (no NVK compute texture upload); hardware test pending (`docs/research/vanilla-nro-bringup-v5.md`); OOM v4: libnx/newlib 768 MB half exhausted by 466 MiB FAudio XACT copies + NVK; mgruntime VMA error checks/staging cleanup + unbuffered `launcher.log` + heap split 2/3–1/3 for ≤2 GiB heaps (`docs/research/vanilla-nro-bringup-v4.md`); **hardware runs (Switch V2 Mariko, HOS 23.6.0, UltraNX 3.1 R4, full-memory title takeover)**: vanilla NRO boots to the **title screen with graphics**, gamepad input works; run 1 crashed at world creation -> `Ran out of trampolines of type 2 ... (limit 512)` (IMT pool) -> `stage_aot.sh` now raises defaults for all mono trampoline pools (nimt 65536, nrgctx 16384, gsharedvt 4096, etc.); **hw2 NRO 234,897,104 B** enters the farm (world creation works, scripted NPC dialogues work). Open hardware defects: first save crashes in `System.Xml.Serialization.ReflectionXmlSerializationWriter.WriteStructMethod` NRE (reflection-only XmlSerializer, `WriteDerivedTypes` -> `Inventory.WriteXml`/`Serialize<Item>`), **no audio in game** (FAudio/XACT path; mg-smoke2 beep works on hardware, Horizon OS sounds work), **UI and world ~1.5x zoomed** (auto `uiScale=-1`; game sees 1920x1080 instead of the 1280x720 handheld panel; windowed toggle = small unscaled rectangle) — fixes in progress; `docs/research/xml-save-crash.md`, `hw-defect-audio.md`, `hw-defect-ui-scaling.md`, `switch-save-compat.md` |
| **3 — Offline SMAPI baking** | No-JIT SMAPI layer, offline Harmony patch application, test mods | **In progress** — SMAPI 4.5.2 no-JIT layer merged (`nojit/switch-aot` → `076ffda`: `IPlatformHost`, baked-mod catalog contract, dynamic code disabled under `SMAPI_NO_JIT`, `HarmonyPlanRegistry`); `GamePatcher` offline game IL patcher implemented (8 passes verified on 1.6.15.24356, 55 tests); `Patcher` v2 adds `__state`, finalizers, ref/out args and `patch-plan.json` export matching `HarmonyPlanRegistry` (25 tests); `Baking` generates `BakedModCatalog.g.cs` + csproj against the no-JIT contract (50 tests, compile verified against the real no-JIT SMAPI DLL); `0Harmony` stub facade added in the fork (`c3eaa12`: Harmony 2.2.2.0 API surface, reflection-only `AccessTools`/`Traverse`, zero dynamic code, runtime patches routed to `HarmonyPlanRegistry`; 264/264 contract checks); `GamePatcher` v2 adds `disable-lz4-compression` (`NullNetCompression`), `disable-newtonsoft-dynamic-delegates` (late-bound factory) and multi-assembly apply (104 tests); `Proxies` scans `GetApi<T>` calls and generates reflection proxies registered via `BakedApiProxyRegistry` (52 tests; NPCMapLocations GMCM + BetterGameMenu proxies compile against the real no-JIT SMAPI DLL); `Baking` now integrates `Proxies` (`GeneratedApiProxies.g.cs` in `BakedMods.csproj`, `RegisterInterfaceProxies()` → `GeneratedApiProxyRegistry`) and **NPCMapLocations 3.5.2 was baked end-to-end** (`BakedMods.dll` 17,920 B, 0 warnings; 3 interfaces / 3 requests; runtime probe `TryCreate` forwarding OK); new GamePatcher pass `register-baked-content-readers` (`--content-readers`, verified on the real assembly: `Game1::.ctor` +1 call, `ContentReaders` assembly reference) and `ContentReaders` reader activation (333/333 XNB reader strings, `ContentReaders.dll` 173,568 B); transpilers/dynamic calls next; **`stage_bake.sh` + `stage_aot.sh --extra-assemblies-dir`** (mod bake stage: Patcher `plan`/`apply`, `stardewmapi-nx-baking generate`, AOT inputs incl. no-JIT SMAPI + `0Harmony` facade + mod DLLs): NPCMapLocations 3.5.2 bake → 14 AOT inputs (3,517,200 B), `BakedMods.dll` 17,920 B `999eefb1…`; extras AOT 28 roots → 105 modules, 368,701/369,520 methods, `.text` 149,034,568 B — **extras NRO does not link yet** (CALL26 relocation truncated, `.text` beyond the ~128 MiB window); launcher does not call `EmbeddedEntry.Run(host, catalog)` yet; ILLink Debug assert worked around with `--disable-opt ipconstprop` only when extras are present (`docs/research/mod-bake-stage.md`); **mods link budget done** (`mods-link-budget.md`): `stage_bake.sh --minimal-aot-inputs` + `stage_aot.sh --extra-library-trim` -> 81 AOT modules, extras **NRO 265,459,488 B** links (ELF `.text` 132,030,608 B, 0.91 MiB CALL26 margin, 0 undefined) and boots in NeXium (60 Hz, 0 errors); LLD eval (fails CALL26 out of the box; with native tweaks links 105 modules but NeXium loader caps code_size at 256 MiB; mono LLVM AOT unavailable); `EmbeddedEntry.Run` bootstrap reaches `SCore..ctor` (needs POSIX host paths); **NSP packaging research** (`nsp-packaging.md`): single unsigned homebrew NSP with embedded Content builds with hacbrewpack/prod.keys (prototype 677,697,240 B `32451f0b…`), installs via DBI, runs as full Application; content-root change set designed; CI fixed (Host project out of `.sln`, CI green); `docs/research/ci.md` |
| **4 — Assets & polish** | Optional Switch glyph overlay, input mapping, packaging, CI, hardware validation | Planned |

**What exists today:** .NET 11 solution with `StardewMAPI.Nx.Core` (98 tests), `Analyzer` (11), `Packaging` (29), `SwitchAssets` (61), `Patcher` (25 tests: `__state`, finalizers, ref/out args, `patch-plan.json` export for `HarmonyPlanRegistry`), `GamePatcher` (104 tests: 10 offline IL passes verified on the real 1.6.15.24356 game assembly: multi-assembly apply, LZ4→`NullNetCompression`, Newtonsoft→late-bound factory, `register-baked-content-readers`), `ContentReaders` (64 tests: XNB reader-activation generator + GamePatcher pass — 333/333 reader strings mapped, `ContentReaders.dll` 173,568 B, 10 real XNBs load on desktop; `register-baked-content-readers` GamePatcher pass), `Baking` (65 tests: generates `BakedModCatalog.g.cs` + `GeneratedApiProxies.g.cs` + csproj compiled against the SMAPI no-JIT contract; NPCMapLocations 3.5.2 baked end-to-end with 3 API proxies), `NativeStubs` (70 tests: P/Invoke scanner + `pinvoke_stubs.c/h` generator — 2,974 unique game symbols, 2,969 C stubs compiled clean by devkitA64 GCC), `Xnb` (70 tests: XNB v5 + LZX/LZ4 parser, 3,550-file content scanner, reader/MGFX audit; rebuilt Vulkan `ShadowRemove` effect XNB verified), `Proxies` (53 tests: `GetApi<T>` scanner + reflection proxy generator — NPCMapLocations 2 API proxies compile against the real no-JIT SMAPI DLL), plugins + `stardewmapi-nx` CLI with 53 tests (`doctor`, `game inspect`, `mods inspect`, `mods validate`, `analyze`, `plugin list|probe`, `plan`, `build` scaffold, `version`), a buildable libnx smoke NRO, a Mono AOT hello-world NRO verified booting in NeXium and on a real Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4) (`native/hello`, 61.5 MB, no JIT/interpreter), a raw Vulkan NVK smoke NRO (`native/vk-smoke`, `VK_NN_vi_surface`, 300 frames presented) passing in NeXium and verified on real Switch V2 hardware, research reports in `docs/research/`, CI, and the `Switch-Smapi` submodule. The vanilla **StardewMAPI-nx.nro/hw2** (234,897,104 B) boots on **real Switch V2 hardware** to the title screen and into a new farm (graphics, input, dialogues); the extras NRO with NPCMapLocations/SMAPI links (265,459,488 B); single-file NSP packaging is prototyped (677 MB NSP with embedded Content); **what does not exist yet:** working audio, correct UI/world scaling, save writing (XmlSerializer NRE fix in progress), official Switch save import, mods running end-to-end, a finished `build` command. See the [initial plan](docs/plans/2026-12-19-initial-plan.md).

---

<a id="how-it-works"></a>

## How it works

The planned builder is a .NET 11 host application. It validates the inputs on the host, runs static analysis, applies supported Harmony patches to IL offline, and drives a pinned devkitA64 toolchain (via Docker Desktop or WSL2) to produce the NRO and SD-card payload.

```mermaid
flowchart LR
    subgraph Inputs["Inputs (supplied by the user)"]
        G["Desktop game<br/>Stardew Valley 1.6.15.x"]
        M["SMAPI mods"]
        S["Optional: assets from<br/>your own Switch dump"]
    end

    subgraph Host["Offline build on Windows / Linux (.NET 11)"]
        V["Discover &<br/>validate game"] --> A["Validate mods &<br/>dependencies"] --> X["Static compatibility<br/>analysis"] --> P["Offline Harmony<br/>IL rewriting"]
        P --> C["Mono AOT + LLVM"] --> L["Link NRO<br/>Vulkan / NVK"] --> K["Package SD layout"]
    end

    G --> V
    M --> A
    S -.->|optional overlay| K
    L --> O["Homebrew NRO<br/>StardewMAPI-nx.nro"]
    K --> D["SD-card payload"]
```

| Stage | What it is planned to do | Planned output |
| --- | --- | --- |
| **Discover & validate** | Locate a desktop `Stardew Valley 1.6.15.x` install from Steam, GOG, or any local path; validate its version, files, and managed assemblies. No DRM or license check is performed. | Validated game manifest |
| **Validate mods** | Scan SMAPI mods, validate `manifest.json` files, dependencies, versions, and load order, and report clear diagnostics. | Resolved mod list |
| **Analyze** | Statically inspect mod DLLs with Mono.Cecil for Harmony patches, reflection, dynamic code, P/Invoke, and desktop-only APIs; report AOT feasibility and blockers. | Compatibility report |
| **Patch offline** | Stub unsupported desktop-only APIs where possible and apply supported SMAPI/mod Harmony patches to IL before compilation. | Patched IL / assemblies |
| **AOT compile** | Compile the game, MonoGame, the SMAPI compatibility layer, and mods with **Mono AOT + LLVM** for ARM64. | ARM64 objects + AOT registration |
| **Link** | Link the libnx launcher, Mono runtime, MonoGame DesktopVK, Mesa NVK Vulkan, SDL2, FAudio, and AOT modules. | `StardewMAPI-nx.nro` |
| **Package** | Assemble the SD-card layout, metadata, and build reports. Game files are never committed or shipped in release archives. | SD payload + reports |

**Rendering target.** The default path is **Vulkan**: MonoGame's `DesktopVK` backend (SDL2 + Vulkan + FAudio) paired with a Switch homebrew Vulkan driver from **Mesa NVK** (static `libvulkan.a` with `VK_NN_vi_surface`). The implementation does not use proprietary NVN, the official Switch title, Sickhead BRUTE, or NintendoSDK. An OpenGL/Mesa bring-up fallback may be explored later.

**AOT constraint.** Horizon homebrew has no practical JIT runtime for this workload, so the default profile is static AOT with no interpreter. Mods that rely on runtime code generation (`Reflection.Emit`), arbitrary dynamic Harmony patches, desktop-only native libraries, or unsupported OS APIs will be flagged as incompatible instead of being silently miscompiled.

---

<a id="switch-smapi"></a>

## Switch-Smapi embedded plugin

[`Switch-Smapi`](https://github.com/DreadLord025/Switch-Smapi) is integrated as a git submodule at [`external/Switch-Smapi`](external/Switch-Smapi) and treated as an **embedded plugin** in the build pipeline. It is no longer used as an Atmosphere `exefs/subsdk9` bootstrap for the official game.

| Consumed by StardewMAPI-nx | Left inactive in this pipeline |
| --- | --- |
| SMAPI 4.5.2 public API compatibility shim (`StardewModdingAPI.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`) | Atmosphere `exefs/subsdk9` bootstrap module |
| Manifest, semantic-version, and mod-loading semantics | `main.npdm` permission patching |
| Harmony/JSON dependency assets and offline patch contributions | IPS/exefs patch generation and SD-card logger bootstrap |

The adapter is expected to report Atmosphere-only pieces as inactive and point to their host-side replacements (libnx launcher, Mono log redirection, and so on). The fork's standalone Atmosphere packaging remains available in its own repository; StardewMAPI-nx itself does not modify or load into the official Switch game.

---

<a id="requirements"></a>

## Requirements

**Reference hardware & test setup:** Nintendo Switch V2 (Mariko), firmware **HOS 23.6.0**, CFW **UltraNX 3.1 R4** (Atmosphere 1.12.3 based), **Stardew Valley 1.6.15.13** (Global `0100E65002BB8000` / Japan `01009DF004CBC000`). The development test loop uses the **NeXium** emulator on Windows with the user's own dumps.

Target requirements for developing and (eventually) running the builder:

| Requirement | Details |
| --- | --- |
| **.NET 11 SDK** | Required for the planned C# host, libraries, and tests. `global.json` currently pins SDK `11.0.101` with feature-band roll-forward. |
| **Git** | Needed to clone the repository and initialize the `external/Switch-Smapi` submodule. |
| **Docker Desktop or WSL2** | Intended runtime for the Linux devkitA64 / mono-nx AOT toolchain container used by full NRO builds. |
| **Python 3** | Optional — for helper scripts and tooling where convenient. |
| **Your own game and mods** | A legally obtained desktop Stardew Valley `1.6.15.x` installation and the SMAPI mods you want to bake. |
| **Optional testing targets** | A CFW Nintendo Switch for hardware validation; emulator-based bring-up is a planned development loop. |

---

<a id="planned-cli"></a>

## CLI

The `stardewmapi-nx` CLI is implemented in `src/StardewMAPI.Nx.Cli` and runs on .NET 11:

```bash
stardewmapi-nx doctor
stardewmapi-nx game inspect --path "<path-to-Stardew-Valley>" --mods "<path-to-Mods>" --json
stardewmapi-nx mods inspect --mods "<path-to-Mods>"
stardewmapi-nx mods validate --mods "<path-to-Mods>" [--game "<path-to-Stardew-Valley>"] [--json]
stardewmapi-nx analyze --mods "<path-to-Mods>" [--assembly <mod.dll>] [--json]
stardewmapi-nx plugin list
stardewmapi-nx plugin probe switch-smapi --switch-smapi-bin "<dir-with-compat-dlls>"
stardewmapi-nx plan --game "<path-to-Stardew-Valley>" --mods "<path-to-Mods>" --renderer vulkan [--json]
stardewmapi-nx build --game "<path-to-Stardew-Valley>" --mods "<path-to-Mods>" --output ./stardewmapi-workspace --renderer vulkan [--dry-run]
```

| Command | Purpose | Status |
| --- | --- | --- |
| `doctor` | Check .NET, Docker/WSL2, pinned toolchain images, canonical stage scripts, submodule, NeXium emulator, native test NROs, mtp-tool, optional game path | Implemented |
| `game inspect` / `inspect` | Validate a desktop game directory, version and files; scan mod manifests (Core `StardewNxInspector`) | Implemented |
| `mods inspect` | Scan mod roots for `manifest.json`, count mods/content packs (Core `ModDiscovery`) | Implemented |
| `mods validate` | Resolve the mod dependency graph: missing required dependencies, version mismatches, cycles, warnings; optional analysis | Implemented |
| `analyze` | Static Cecil analysis of mod DLLs: Harmony usage, dynamic code, P/Invoke, unsupported desktop APIs, compatibility level (JSON report) | Implemented |
| `plugin list` / `plugin probe` | Inspect and probe the built-in `Switch-Smapi` embedded plugin | Implemented |
| `plan` | Read-only build plan with Core dependency resolution and Analyzer summary (`--json`) | Implemented |
| `build` | Generate `build-plan.json` (mods/analysis summary, `--workdir`, `--overlay`, `--zip`, patcher DLL) and thin `stages/*.sh` wrappers that call the canonical `scripts/stage_{prepare,patch,aot,link,package}.sh` | Implemented scaffold; AOT/link toolchain stages in progress |
| `version`, `help` | Version and usage information (includes Core/Analyzer library versions) | Implemented |

Modes are baked at build time: changing mods always means generating a new NRO.

---

<a id="layout"></a>

## Repository layout

Current layout (see [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) for responsibilities):

```text
StardewMAPI-nx/
├── README.md · README.ru.md · README.uk.md · README.zh.md
├── LICENSE                              # MIT
├── THIRD_PARTY_NOTICES.md
├── global.json                          # .NET 11 SDK pin
├── StardewMAPI-nx.sln
├── src/
│   ├── Directory.Build.props
│   ├── StardewMAPI.Nx.Cli/              # command-line host (stardewmapi-nx)
│   ├── StardewMAPI.Nx.Core/             # game discovery, validation, mod resolution
│   ├── StardewMAPI.Nx.Analyzer/         # static IL compatibility analysis (+ Analyzer.Cli)
│   ├── StardewMAPI.Nx.Packaging/        # SD payload / NRO packaging (+ Cli)
│   ├── StardewMAPI.Nx.SwitchAssets/     # Switch asset diff / overlay planning (+ Cli)
│   ├── StardewMAPI.Nx.Patcher/          # offline Harmony scanner/patcher prototype (+ Cli)
│   └── StardewMAPI.Nx.Plugins.*/        # plugin host + SwitchSmapi adapter
├── tests/                               # xUnit / NUnit test projects
├── docs/
│   ├── ARCHITECTURE.md                  # detailed architecture
│   ├── research/                        # toolchain and runtime research
│   ├── plans/
│   └── superpowers/specs/
├── scripts/                             # stage scripts (prepare/patch/aot/link/package) + toolchain container
├── tools/                               # CLI launch wrappers (bash/PowerShell)
├── native/                              # Switch homebrew sources (smoke NRO, Mono AOT hello NRO, future launcher)
└── external/
    └── Switch-Smapi/                    # git submodule — embedded plugin
```

---

<a id="getting-started"></a>

## Getting started

```bash
# Clone with the embedded Switch-Smapi submodule
git clone --recurse-submodules https://github.com/DreadLord025/StardewMAPI-nx.git
cd StardewMAPI-nx
git submodule update --init --recursive

# Build and test the .NET 11 solution
dotnet build StardewMAPI-nx.sln --configuration Release
dotnet test StardewMAPI-nx.sln --configuration Release --no-build

# Try the CLI
dotnet run --project src/StardewMAPI.Nx.Cli -- doctor
dotnet run --project src/StardewMAPI.Nx.Cli -- game inspect --path "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley"
```

The smoke NRO in `native/smoke` can be built with Docker and run in NeXium:

```bash
bash native/smoke/build.sh
"C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe" native/smoke/out/stardewmapi-smoke.nro
```

The Mono AOT hello-world NRO in `native/hello` builds in the pinned toolchain image and boots in NeXium and on a real Switch V2 (verified; see `docs/research/hello-aot-nro.md`):

```bash
bash native/hello/build.sh
```

The raw Vulkan NVK smoke NRO in `native/vk-smoke` (`VK_NN_vi_surface`) builds in the devkitA64 image and PASSes in NeXium (see `docs/research/vk-smoke-nro.md`):

```bash
bash native/vk-smoke/build.sh
```

Full Stardew NRO generation (Mono AOT + MonoGame DesktopVK/NVK) is still being brought up — see `docs/research/` and `docs/plans/`.

---

<a id="license"></a>

## License

StardewMAPI-nx is released under the **[MIT License](LICENSE)** (Copyright © 2026 DreadLord025).

**Why MIT?**

- **Permissive and familiar.** Anyone can study, modify, and redistribute the builder and runtime patches, with only attribution and license-notice obligations.
- **Fits the homebrew stack.** It sits comfortably alongside the open-source components this project builds on (`mono-nx`, MonoGame, Mesa/NVK, SDL2, FAudio, libnx) and the MIT-licensed Switch-Smapi fork.
- **Simple for contributors.** A short, well-understood license keeps contribution and experimentation straightforward.

The MIT license covers **this repository's original code and documentation only**. Third-party components keep their own licenses — notably, vendored upstream SMAPI sources in the submodule are LGPL-3.0. See [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) before distributing built binaries. This is not legal advice.

The license does **not** grant any rights to Stardew Valley, third-party mods, Nintendo software, console keys, or game dumps. You must supply your own legally obtained game copy.

---

<a id="docs"></a>

## Documentation

- [Architecture](docs/ARCHITECTURE.md) — build pipeline, runtime stack, embedded plugin boundary, and risks.
- [Third-party notices](THIRD_PARTY_NOTICES.md) — components, license status, and upstream links.
- [System design](docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md) — goals, non-goals, and constraints.
- [Initial plan](docs/plans/2026-12-19-initial-plan.md) — phase-by-phase implementation checklist.
- [Research notes](docs/research/) — planned toolchain, runtime, and asset research.
- [Switch-Smapi](https://github.com/DreadLord025/Switch-Smapi) — the embedded compatibility plugin fork.

---

<a id="credits"></a>

## Credits, acknowledgements & disclaimer

StardewMAPI-nx exists because of the work of many people and communities. **Special thanks to all original authors:**

- **Eric "ConcernedApe" Barone** and the Stardew Valley team — for creating Stardew Valley.
- **Pathoschild and the SMAPI contributors** — for the original Stardew Modding API, its toolkit, documentation and modding ecosystem.
- **jackson-72811** — for the original Switch-Smapi project that started this port.
- **Sickhead Games** — for MonoGame console ports and BRUTE (the official Switch build of Stardew Valley is compiled with BRUTE; this project does not use their proprietary tools).
- **The MonoGame team** — for the open-source framework and the DesktopVK/Vulkan backend.
- **The Atmosphere-NX team and UltraNX (redraz)** — for the custom firmware and homebrew ecosystem that make this research possible.
- **devkitPro, libnx, switch-tools, Mesa / NVK, SDL2 and FAudio contributors** — for the open homebrew toolchain.
- **Andreas Pardeike (pardeike) and the Harmony / MonoMod contributors** — for runtime patching.
- **exelix11 (mono-nx) and JohnUzoka (mono-nx / terrabuilder-nx)** — for proving .NET games can run on Switch homebrew through Mono AOT.
- **StardewModders (mod-reference-assemblies)** — for publishable reference assemblies used in builds.
- **NeXium emulator developers** — for the open-source Switch emulator used in our testing loop.
- All mod authors, testers and contributors in the Stardew Valley and Nintendo Switch homebrew communities.

The **Switch-Smapi fork** integrated here as a git submodule was originally created for Nintendo Switch V2 (Mariko) on HOS 23.6.0 / UltraNX 3.1 R4 and has been reworked specifically for StardewMAPI-nx as an embedded plugin (SMAPI 4.5.2 compatibility layer and mod semantics, no longer an Atmosphere-only bootstrap).

**Disclaimer:** Stardew Valley is a trademark of its respective owners. Nintendo Switch is a trademark of Nintendo. StardewMAPI-nx is **not affiliated with, sponsored by, or endorsed by** ConcernedApe, the SMAPI team, Sickhead Games, Nintendo, or devkitPro. The tool does not include or support proprietary SDKs, leaked software, game files, or license bypassing. You must supply your own legally obtained game copy; distribution of game files or rebuilt game binaries is not permitted.
