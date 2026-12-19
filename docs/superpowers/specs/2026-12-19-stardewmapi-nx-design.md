# StardewMAPI-nx — System Design

Date: 2026-12-19
Status: Approved direction (user directive), early scaffolding phase
License: MIT (see `LICENSE`, third-party notices in `THIRD_PARTY_NOTICES.md`)

## 1. Intent

StardewMAPI-nx is a Windows/Linux CLI utility and build toolchain that turns a
user's own desktop copy of **Stardew Valley 1.6.15.x** (Steam, GOG, or any
equivalent local install) together with a folder of **SMAPI 4.x mods** into a
self-contained **Nintendo Switch homebrew NRO** with the mods compiled in
ahead of time (AOT).

The Switch is an ARM64 Horizon OS console with no JIT-friendly managed runtime
and no public MonoGame Switch backend. The official Switch build of Stardew
Valley is compiled to native C++ by Sickhead's BRUTE and therefore cannot load
managed SMAPI mods. StardewMAPI-nx deliberately does **not** touch the official
Switch title, BRUTE, or any NDA/leaked SDK. Instead it ports the desktop .NET
game to homebrew using open components:

- **Mono** runtime ported to devkitA64 (`mono-nx` / `mono-nx` fork patterns),
  with **static AOT + LLVM** compilation of game, engine, SMAPI shim and mods
  (no runtime JIT, no interpreter in the default profile);
- **MonoGame DesktopVK** (Vulkan + SDL2 + FFAudio) with a Switch homebrew
  Vulkan driver (Mesa NVK static `libvulkan.a` + `VK_NN_vi_surface` WSI);
- **devkitPro / libnx** for the NRO launcher, input, filesystem and packaging.

Switch-specific presentation assets (controller button glyphs, UI prompts) can
optionally be overlaid from the user's own Switch game dump. The utility never
ships or downloads game files.

## 2. Goals

1. Validate a user-provided game directory without license/DRM checks and
   detect its version/assembly layout.
2. Discover, validate and order SMAPI mods (manifests, dependencies, versions,
   content packs) exactly like SMAPI's loader, with clear diagnostics.
3. Statically analyze mod DLLs for AOT feasibility (Harmony patches, dynamic
   code, reflection, P/Invoke, unsupported platform APIs) and report
   compatibility.
4. Apply SMAPI's and mods' Harmony patches offline to IL before AOT, then
   compile everything into a single NRO with mods baked in.
5. Render with **Vulkan** (`MonoGame DesktopVK` + Mesa NVK) as the default
   renderer; keep an OpenGL/Mesa fallback selectable for bring-up/debug.
6. Integrate the `Switch-Smapi` fork as a git submodule and consume it as an
   **embedded plugin** (API compatibility shim, mod loading metadata, offline
   patch contributions), not as an Atmosphere `exefs/subsdk9` module.
7. Produce an SD-card payload (`switch/*.nro`, content, metadata, optional
   Switch assets) and a reproducible build plan/report.
8. Provide a low-friction test loop using the NeXium emulator on Windows, with
   hardware validation on CFW Switch.

## 3. Non-goals

- Loading arbitrary mods at runtime on the official Switch game (impossible on
  the BRUTE-compiled 1.6.15.13 without a managed runtime and native ABI bridge).
- Redistributing game assets, NROs containing game content, or proprietary SDK
  files.
- Supporting mods that fundamentally need desktop-only Win32/DirectX/Steam APIs
  or arbitrary runtime code generation.
- Dynamically adding mods to an already-built NRO (no JIT: adding a mod means
  rebuilding the NRO).

## 4. Approaches considered

| Approach | Verdict |
|---|---|
| Inject Mono/SMAPI into the official BRUTE `main` NSO | Rejected: no managed types/metadata, no `rtld`, no runtime; needs complete native ABI bridge and reverse engineering of 124 MB ARM64 code. |
| Rebuild the official Switch title using leaked/NintendoSDK + BRUTE | Rejected: BRUTE and console MonoGame are private; leaked SDK is unlawful; NDA SDK cannot be used and does not include BRUTE; publishing game binaries is unlawful. |
| Native C++ mod host / overlay for individual mods | Useful niche, not general SMAPI mod compatibility. |
| **PC Stardew under Mono AOT + MonoGame Vulkan as homebrew NRO with offline-baked mods** | **Chosen.** Proven pattern (`mono-nx`, `terrabuilder-nx` for Terraria/tModLoader); open toolchain; preserves real SMAPI mods; AOT avoids the no-JIT limitation. |

## 5. Architecture

```
┌─────────────────────────────── Windows / Linux host ───────────────────────────────┐
│  stardewmapi-nx CLI (.NET 11)                                                      │
│  ├─ Core           game discovery/validation, manifest/dependency resolution       │
│  ├─ Analyzer       Cecil-based mod compatibility scan (Harmony/PInvoke/Reflection) │
│  ├─ Plugins        IGameBuildPlugin host                                           │
│  │   └─ SwitchSmapi  adapter over submodule external/Switch-Smapi                  │
│  └─ Build pipeline (Docker/WSL, pinned devkitPro image)                            │
│       prepare → patch (offline Harmony IL) → aot (Mono AOT+LLVM) → link → package  │
└────────────────────────────────────────────────────────────────────────────────────┘
                                    │ outputs
                                    ▼
        SD payload: /switch/StardewMAPI-nx.nro + /stardew/Content + metadata
                                    │
                       NeXium emulator (dev test loop)
                                    │
                        Switch CFW hardware (release)
```

Runtime stack inside the NRO:

```
launcher (libnx) → Mono runtime (AOT modules) → Stardew Valley.dll (IL→AOT)
  ├─ MonoGame DesktopVK → Vulkan → Mesa NVK (libvulkan.a) → NVN/GPU
  ├─ SDL2 (input/video/window) + FFAudio (sound)
  ├─ SMAPI 4.5.2 embedded compat layer (StardewModdingAPI.dll + CoreInterfaces)
  └─ mods (IL→AOT, Harmony patches pre-applied)
```

### Embedded Switch-Smapi plugin

`external/Switch-Smapi` is a git submodule pinned to the maintained fork
`https://github.com/DreadLord025/Switch-Smapi`. In this project it is treated
as a plugin providing:

- `StardewModdingAPI.dll` (SMAPI 4.5.2 public API compat shim),
  `SMAPI.Toolkit.CoreInterfaces.dll`, Harmony/JSON dependencies;
- manifest/semantic-version rules and mod-loading semantics;
- offline patch contributions/scripts used by the patch stage.

Atmosphere-specific pieces (`exefs/subsdk9`, `main.npdm`, exefs patch
generator, IPS patch generation, SD logger bootstrap) are **not** used in the
embedded build; the adapter reports them as inactive and points to the
corresponding host replacements (launcher, Mono log redirection, etc.).

### Renderer choice

The official Switch game uses NVN through MonoGame's Switch backend. NVN is
proprietary and unavailable to homebrew. Our default is **Vulkan**:

- MonoGame 3.8.5+ `DesktopVK` backend (SDL2 + Vulkan + FFAudio);
- Switch homebrew Vulkan via Mesa NVK static `libvulkan.a` (`mesa-switch`,
  `nvk-switch` forks) with `VK_NN_vi_surface`;
- Mesa OpenGL/GLES remains an optional bring-up fallback; deko3d is the
  long-term performance path if a custom MonoGame backend is written.

## 6. Mod baking pipeline

1. **prepare** — validate game files, copy content/assembly references to the
   workspace, merge mod roots, optional Switch asset overlay; produce a
   deterministic `build-plan.json` and `modlist.json`.
2. **patch** — stub desktop-only APIs (Steamworks/Galaxy/paths), apply SMAPI's
   built-in Harmony patches and mod Harmony patches offline via Mono.Cecil,
   reject/flag unsupported mods, apply any generated compatibility patches.
3. **aot** — run mono-nx AOT/LLVM toolchain inside a pinned devkitPro Docker
   image; produce ARM64 objects + AOT module registration header.
4. **link** — link launcher, Mono runtime (AOT), MonoGame DesktopVK, NVK
   Vulkan, SDL2/FFAudio, AOT modules into `StardewMAPI-nx.nro`.
5. **package** — assemble the SD payload and reports; never include game files
   in the repository or release archives.

## 7. Constraints and risks

- **No JIT:** Harmony's runtime detours and Reflection.Emit do not work
  dynamically. Offline IL patching must cover common attribute patches;
  programmatic patches and `Content Patcher`-style runtime patching need
  special handling or will be flagged unsupported.
- **Mono AOT reflection/generics:** metadata preservation and generic
  instantiation coverage are required; some mods may fail at runtime and must
  be tested.
- **MonoGame DesktopVK on Switch homebrew:** requires a native port of
  SDL2/Vulkan WSI/FAudio and NVK integration; highest technical risk.
- **NVK runtime shader compilation (NAK):** initial pipeline compilation may
  hitch; 2D Stardew shader set is small.
- **Emulator limits:** NeXium is early; NRO/hardware differences possible.
- **Legal:** users must supply their own legally obtained game files. The
  repository contains only code/scripts/docs. The Switch-Smapi fork is
  integrated via submodule (MIT); upstream notices live in
  `THIRD_PARTY_NOTICES.md`.

## 8. Success criteria for the first milestone

- CLI validates a real Stardew Steam folder and a folder of real SMAPI mods,
  reports dependency order and compatibility analysis.
- Vulkan hello-world NRO (MonoGame or SDL2+Vulkan) boots in NeXium.
- Vanilla desktop Stardew boots under Mono AOT on Switch/NeXium with Vulkan.
- A trivial C# SMAPI mod is baked offline, loads, logs via SMAPI, and runs
  without interpreter.
