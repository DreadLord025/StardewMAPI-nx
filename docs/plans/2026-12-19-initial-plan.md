# StardewMAPI-nx — Implementation Plan (initial)

Date: 2026-12-19
Owner: Lead + parallel subagents

## Phase 0 — Scaffolding (done 2026-12-19)

- [x] Clone repo, add `external/Switch-Smapi` submodule (pinned to fork commit c76f385; updated to 3f30b3c with multilingual README).
- [x] Design doc (`docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md`).
- [x] Root build config: `global.json` (.NET 11.0.101), `.gitignore`, `src/Directory.Build.props`.
- [x] Solution `StardewMAPI-nx.sln` referencing all projects.
- [x] Research reports: NeXium usage, mono-nx AOT, MonoGame Vulkan/NVK, SMAPI AOT,
      Switch assets/input, toolchain layout (parallel agents) — in `docs/research/`.
- [x] Core library + tests (parallel agent) — 98 tests.
- [x] Analyzer library/CLI + tests (parallel agent) — 11 tests.
- [x] Plugin abstractions + SwitchSmapi plugin + CLI (parallel agent) — builds clean.
- [x] Build scripts + wrappers (parallel agent) — `scripts/`, `tools/`, toolchain image built.
- [x] Multilingual README (EN/RU/UK/ZH), architecture, third-party notices (parallel agent).
- [x] Packaging library + tests (28 tests), SwitchAssets library/CLI + tests (61 tests), Patcher prototype + tests (19 tests).
- [x] Integrate agents' work, build solution (0 warnings, 0 errors), run tests (217 passing), fix cross-project APIs.

## Phase 1 — Host builder MVP (done 2026-12-19)

- [x] `stardewmapi-nx doctor` covers .NET, Docker/WSL2, pinned toolchain images, canonical stage scripts, submodule, NeXium emulator, native test NROs and mtp-tool.
- [x] `game inspect` on real Steam install (reports version `1.6.15.24356` from `Stardew Valley.deps.json` and file checks via Core).
- [x] `mods validate` on real mod set + dependency graph + JSON report (Core `DependencyResolver` through the CLI).
- [x] `analyze` integrates Analyzer into CLI (`analyze`, `mods validate`, `plan`/`build` analysis summary + `MOD_COMPATIBILITY_RED` warnings).
- [x] `plan`/`build --dry-run` emits build plan with plugin contributions, mod resolution and analysis summary; `build` writes thin `stages/*.sh` wrappers around canonical `scripts/stage_*.sh` (`--workdir`, `--overlay`, `--zip`, Patcher DLL resolution).
- [x] Tests for all core flows: 255 passing (Core 98, Analyzer 11, Packaging 29, SwitchAssets 61, Patcher 19, CLI 37).

## Phase 2 — Runtime bring-up (Switch homebrew)

- [x] Minimal Mono AOT NRO ("hello world") boots in NeXium and on real hardware — `native/hello`, verified in NeXium 0.1.0 and on Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4) (`docs/research/hello-aot-nro.md`): 61.5 MB NRO, `MONO_AOT_MODE_FULL`, managed output logged to `/switch/StardewMAPI-nx/hello-log.txt`, clean applet-exit back to hbmenu.
- [x] Raw Vulkan NVK `VK_NN_vi_surface` smoke NRO (`native/vk-smoke`: 1280x720 RGBA8, FIFO, 3 swapchain images, 300 frames presented) — PASS in NeXium 0.1.0 and **VERIFIED PASS on real Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4)** (clean return to hbmenu; `docs/research/vk-smoke-nro.md` §4.2).
- [x] MonoGame DesktopVK `mgruntime` + patched SDL2 (Vulkan WSI) + FAudio built for devkitA64 (`native/mgruntime`); `mg-smoke.nro` (MonoGame `GraphicsDevice.Clear` CornflowerBlue via Mono AOT + NVK) PASSes in NeXium: 1280×720, 300 frames at 60.2 Hz, clean applet exit; deployed to SD `/switch/StardewMAPI-nx/mg-smoke.nro` for hardware test (`docs/research/monogame-mgruntime-build.md`).
- [x] Hardware validation of `mg-smoke.nro` on Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4): solid CornflowerBlue 1280×720 ~5 s, 300 frames, clean return to the menu (`sdmc:/switch/StardewMAPI-nx/mg-smoke.log`: `PASSED managed Main end rc=0`).
- [x] MonoGame smoke ladder rung 2 (`mg-smoke2.nro`, 77,719,860 B): `SpriteBatch`/`SpriteEffect` + `BasicEffect` gradient quad (`mw3d draws=600`, 300 frames, shaders translated all ops covered), gamepad `SDL_GameControllerAddMapping` Switch labels (10 injected events: A/B/X/Y/stick/Enter, PLUS early exit), FAudio 440 Hz tone (SDL 48 kHz stereo, period 1024 via `nx_audio_wrap.c`, mixer core 2, `sdl2-audio.patch`), 27/27 pixel snapshots; NeXium PASS; deployed `/switch/StardewMAPI-nx/mg-smoke2.nro` for hardware (`docs/research/monogame-smoke-ladder.md`).
- [x] `mg-smoke2` hardware run 1: gamepad works (10 stick events via Switch mapping), FAudio 440 Hz beep audible; sprites/gradient torn + flickering → fixed `native/mgruntime/patches/monogame-buffer-sync.patch` (vmaFlushAllocation after CPU writes to NVK non-coherent CPU_TO_GPU buffers; frame-stamped draw buffers; 4-frame discard age); new NRO 77,723,956 B on SD for retest.
- [x] Hardware retest of fixed `mg-smoke2.nro` — **PASS**: 4 steady corner sprites, correct gradient rectangle, movable centre sprite, audible 440 Hz beep, 50 input events (A/B/X/Y, LB/RB, LT/RT, D-pad, left/right sticks, stick clicks), `PASSED managed Main end rc=0`; SD payload removed.
- [x] XNB content/effects audit + tool (`StardewMAPI.Nx.Xnb`, 70 tests): all 3,550 XNB parsed (LZX/LZ4), 57 primary reader types, 1,019 Textures all `Color`, 0 Sound/Song/Video, 0 primary readers pre-registered in MonoGame 3.8.6.1; live `Effects/ShadowRemoveMG3.8.0.xnb` rebuilt as PS-only Vulkan MGFX v11 XNB (1,486 B, `loadableByDesktopVk3861=True`) with overlay + `ContentHashes.json` refresh plan; `OggStreamSoundEffect` API drift flagged (`docs/research/xnb-effects-audit.md`).
- [x] `stage_patch.sh` v2 (GamePatcher 9/9 + MonoGame swap + NativeStubs 2,963 stubs + mod patcher) and **full vanilla pipeline linked**: `prepare → patch → aot (71 DLLs, 231,775/232,595 methods, `.text` 96.53 MB) → link` → `StardewMAPI-nx.nro` 225,352,060 B; NeXium boot reaches managed `Main`. First failures: `GameRunner..ctor` JIT attempt in aot-only mode (13 APIs of MonoGame 3.8.0.1641 missing in 3.8.6.1 managed) + `Environment.GetFolderPath` Debug.Fail in `Program.WriteLog`; link needed temp method-table linker script + 105 BCL-native stubs (`docs/research/vanilla-nro-bringup.md`).
- [x] Link workarounds + launcher HOME fix in repo: `src/native/aot-method-tables.ld`/`.specs`, `src/native/stubs/bcl_native_stubs.c` (105 weak stubs), `stage_link.sh` auto `pinvoke_stubs.c`; launcher `HOME=/stardew/home`+XDG+TMPDIR, `mono_set_assemblies_path("romfs:/")`, `chdir("sdmc:/stardew")`; repo-only vanilla link 225,352,060 B (0 undefined); NeXium boot passes `Program.WriteLog` (game writes `ErrorLogs/NullPlayer_*.txt`) (`docs/research/vanilla-nro-bringup-v2.md`).
- [x] MonoGame managed 3.8.0.1641 API compatibility (`native/monogame-compat`, compat DLL 766,976 B SHA-256 `497b6c59…5d4d`): 0 missing types/members for 96 types/454 members (restored `CueDefinition`, `OggStreamSoundEffect`, `AudioCategory` class, `Game.Exiting` event, `SpriteBatch.TextureTuckAmount`, `SoundEffect.FromStream(Stream,bool)`, `GameWindow.GetDisplayBounds`, `SoundBank.AddCue/GetCueDefinition`, etc.); AOT `Stardew Valley.dll` 46,265/46,288 (skipped 47→23), `GameRunner..ctor` compiled; totals 231,833/232,629, `.text` 96.60 MB (`docs/research/monogame-managed-compat.md`).
- [x] Vanilla bring-up v3: compat MonoGame DLL + HOME fix + Content in `sdmc:/stardew/Content` → boot passes `GameRunner..ctor`, NVK/SDL init, XACT wave banks, `ContentHashes.json`, XNB loading via reflection readers; hits `Ran out of trampolines of type 0 (limit 4096)` at `Data/Weapons.xnb`. Diagnostic `ntrampolines=65536` passes and loads ~all content until `VK_ERROR_OUT_OF_DEVICE_MEMORY` at `Characters/Farmer/pants.xnb` texture upload (96 live GPU allocs = 287 MB, 0 frees; 768+768 MB guest heap with 460+37 MB wave banks) (`docs/research/vanilla-nro-bringup-v3.md`).
- [x] AOT trampolines: `scripts/stage_aot.sh` adds `AOT_TRAMPOLINES` → `ntrampolines=<N>` (default 65536; minimal working value 4608 in bracket 4096–4608) and `AOT_TRAMPOLINE_OPTIONS` for other mono pools (`nrgctx-trampolines`, `nimt-trampolines`, …), validated before work + recorded in `aot-manifest.json` (`trampolines`, `flags.effective`, `aotFlagsRaw`); cost +28 B `.text`/trampoline; vanilla boot with 65536 loads all 51 XNBs (Data/*, LooseSprites, Maps, TileSheets, Farmer pants) then hits the GPU OOM; hello e2e and framework smoke OK (`docs/research/aot-trampolines.md`).
- [x] ContentReaders activation: `src/StardewMAPI.Nx.ContentReaders` (+ CLI) maps all 333 XNB reader strings (323 registered via `ContentTypeReaderManager.AddTypeCreator` — 317 closed-generic MonoGame readers, 4 baked replacements for internal leaf readers, 2 direct `xTile`/`BmFont` — plus 10 pre-registered; 0 unmapped), compiles `ContentReaders.dll` (173,568 B, SHA-256 `b8fcf29d…8210`, deterministic), desktop probe confirms 333/333 exact keys and loads 10 real XNBs (incl. `Data/Weapons.xnb`); GamePatcher pass `register-baked-content-readers` (`--content-readers`) inserts `ContentReaderRegistration.Register()` into `Game1::.ctor` + assembly reference (real apply verified; 104 GamePatcher tests, 64 ContentReaders tests); on-device AOT/NeXium e2e still pending (`docs/research/content-readers.md`).
- [x] `XmlSerializer` under mono-nx full AOT: `native/xml-probe` (22 AOT modules, NRO 96,736,440 B) → WORKS; `IsDynamicCodeSupported=false` routes BCL `XmlSerializer` to `ReflectionOnly` reader/writer, 8/10 Stardew-shaped patterns pass in NeXium with byte-identical XML to desktop .NET 9 (2 expected `IDictionary` BCL failures); no workaround needed; optional ILLink feature trim W1 saves ~9.4 MB (`docs/research/xmlserializer-aot.md`).
- [ ] Device memory OOM at texture upload: root-cause (guest memory budget/heap split/wave-bank managed memory/staging reuse) + harden `MGVK_BufferCreate`/`MGG_Texture_SetData` error handling and log flushing.
- [ ] Stardew DesktopVK integration: rebuilt `ShadowRemove` effect overlay verification, resize, runtime blockers (`NetRefTypes` generics, remaining 23 skips; `XmlSerializer` cleared by the probe), ContentReaders AOT/NeXium e2e boot with reduced trampoline demand.
- [x] Stardew managed AOT compile spike with mono-nx SDK rel-3 — `Stardew Valley.dll` 53,976/53,999 methods in 28.5 s (91.1 MiB object); raw 14/15 DLLs compile (`CPExtBmFont` needs `MonoGame.Framework.Content.Pipeline`); ILLink-trimmed set 72 DLLs → 71/72 compiled in 86.8 s, `.text` 92.63 MiB (near 128 MiB `CALL26` reach); 2,988 undefined direct-pinvoke symbols to stub (Galaxy 1,117, SkiaSharp 901, steam_api64 921, …); report `docs/research/stardew-aot-spike.md`.
- [x] Hardened `scripts/stage_aot.sh` — verified end-to-end in `stardewmapi-nx-toolchain:20260219-rel3` on the real game folder: 243 DLLs scanned → 14 managed inputs → ILLink 71 trimmed (159 warnings, 0 errors) → 71/71 AOT-compiled (231,963/232,780 methods, 817 skipped, `.text` 92.63 MiB, 124.8 s total); 71/71 MVID+SHA validated trimmed↔RomFS, CoreLib first (`docs/research/aot-stage-hardening.md`).
- [x] `StardewMAPI.Nx.NativeStubs` — P/Invoke scanner + `pinvoke_stubs.c/h` generator: 15 managed game DLLs → 2,980 import sites / 2,974 unique symbols / 19 libraries → 2,969 stubs + 5 real-linked (`SDL_GetClipboardText`, `SDL_SetClipboardText`, `eglGetProcAddress`, `gnu_get_libc_version`, `uname`), 3 collisions, 789 warnings (PointerReturn 702); compiled in devkitA64 GCC 15.2 (`-std=c11 -Wall -Wextra -Wpedantic -Werror`, 0 warnings; 2,969 defined `T` symbols); 70 tests (`docs/research/native-stubs.md`).
- [x] Native launcher (`src/native`: `Makefile`, `main.c`, `aot_config.ini`, `shared/`) + real `scripts/stage_link.sh`; e2e in the toolchain image: `stage_aot.sh` (hello.dll → 7 trimmed DLLs → 7/7 AOT, 32,841/33,287 methods) → `stage_link.sh` → `StardewMAPI-nx.nro` 61,464,260 B (0 undefined symbols, 7 `mono_aot_module_*_info`, `HOMEBREW`+`NRO0`@0x10) → boots in NeXium (`Hello from StardewMAPI-nx Mono AOT!`, `stardewmapi-nx: managed Main returned`, `Terminating application`); hooks ready for mgruntime/Vulkan/stub libs (`docs/research/native-launcher.md`).
- [ ] Desktop Stardew under Mono AOT (vanilla, no mods) to title screen in NeXium (needs `mgruntime`, game IL patches, stubs).
- [ ] Stub Steamworks/Galaxy; paths/saves on SD; 60 fps/audio/input checks.

## Phase 3 — SMAPI offline baking

- [x] SMAPI 4.5.2 no-JIT engine slice (branch `nojit/switch-aot`, merged to fork `main` as `076ffda`): `IPlatformHost`, `IBakedModCatalog`/`EmbeddedEntry.Run`, `SMAPI_NO_JIT` build mode (dynamic code paths compiled out), `HarmonyPlanRegistry`, AOT-safe `RawLoad`/`ApplyEditors`; host build + IL scan + 70-check contract probe (`docs/research/smapi-nojit-implementation.md`).
- [x] Offline Harmony scanner/applier v2 (`StardewMAPI.Nx.Patcher`): prefix/postfix, `__state`, finalizers, `ref`/`out` args, `__instance`/`__result`/`__N`/`___field`, dynamic-call detection, `plan` export (`patch-plan.json`) verified against SMAPI `HarmonyPlanRegistry.LoadFromJson` (25 tests).
- [x] Stub `0Harmony` facade (Switch-Smapi `c3eaa12`): AOT-safe Harmony 2.2.2.0 API surface (attributes, `HarmonyMethod`, `Harmony`, `PatchProcessor`, `PatchClassProcessor`, `AccessTools`, `Traverse`), zero dynamic-code IL, bridge to `HarmonyPlanRegistry` configured by `EmbeddedEntry.Run`; 264/264 contract checks, sample mods compiled against real Harmony 2.2.2/2.3.3 (2.3.3 needs ref retarget/redirect; transpiler types omitted) (`docs/research/harmony-stub-facade.md`).
- [x] `StardewMAPI.Nx.Proxies` — `GetApi<T>` scanner + reflection proxy generator (`GeneratedApiProxies.g.cs`, `BakedApiProxyRegistry.Register`, diagnostics sink; null provider → defaults); 52 tests; NPCMapLocations 3.5.2 → 2 requests (`IGenericModConfigMenuApi` 10 members, `IBetterGameMenuApi` 1 member), proxies compile against the real no-JIT `StardewModdingAPI.dll` (`docs/research/getapi-proxies.md`).
- [ ] Transpiler/dynamic-Harmony support + instance patches/EH targets.
- [ ] First real-mod validation subject recorded: **NPCMapLocations 3.5.2** (Bouhm, pure SMAPI, no Harmony; analyzer Green; `docs/research/real-mod-test-subject.md`).
- [x] `StardewMAPI.Nx.Baking` — generates `BakedModCatalog.g.cs` + `BakedMods.csproj` for SMAPI no-JIT from resolved mods (Core graph, Cecil entry types, deterministic, SHA-256); integrated `Proxies` (`GeneratedApiProxies.g.cs` in `BakedMods.csproj`, `RegisterInterfaceProxies()` → `GeneratedApiProxyRegistry`; `--api-proxies/--no-api-proxies`, `--game-dir`, `--monogame-dll`, `--search-dir`); compiled against the real no-JIT `StardewModdingAPI.dll`; **NPCMapLocations 3.5.2 baked end-to-end** (`BakedMods.dll` 17,920 B, 0 warnings, 3 interfaces/3 requests, runtime probe OK); 65 tests (`docs/research/baked-mod-catalog.md`).
- [x] Offline game IL patches via `StardewMAPI.Nx.GamePatcher` — 8 passes (`disable-local-multiplayer-init`, `disable-deepcloner`, `disable-keyboard-dispatcher`, `disable-process-kill`, `stub-sdk`, `disable-clipboard`, `switch-controller-glyphs`, `noop-screenshot`) applied and IL-verified on the real 1.6.15.24356 `Stardew Valley.dll` (55 tests; `docs/research/game-patcher.md`). Remaining AOT blockers (Newtonsoft, XmlSerializer, `MakeGenericMethod`, LZ4, native stubs) tracked in that report.
- [x] GamePatcher v2 — multi-assembly `apply` (`Stardew Valley.dll` + companion `Newtonsoft.Json.dll`), `disable-lz4-compression` (7 edits: `Program..cctor`→`NullNetCompression`, `LZ4NetCompression` bodies, LWJGL P/Invoke stubs → 0, `liblwjgl_lz4` ref removed), `disable-newtonsoft-dynamic-delegates` (5 edits: `LateBoundReflectionDelegateFactory` + `ReflectionValueProvider`; applied to Newtonsoft 13.0.4 net6.0 + netstandard2.0), module-wide `DeepClone<T>` scan; reflection inventory (`MakeGenericMethod` 6, `MakeGenericType` 5, `Delegate.CreateDelegate` 10, `XmlSerializer` 8 sites); 93 tests (`docs/research/game-patcher-v2.md`).
- [ ] Analyzer compatibility gates + user report.
- [ ] Trivial test mod baked and running (Entry + event + config).
- [ ] Real mod set (content-only, Harmony attribute patches), then broader testing.

## Phase 4 — Switch assets & polish

- [ ] Extract Switch controller glyphs/UI from user's own NSP; overlay pipeline.
- [ ] Joy-Con input mapping + rumble if supported.
- [ ] Packaging, release, docs, CI.

## Parallel agents (launched 2026-12-19)

1. NeXium emulator research → `docs/research/nexium.md`
2. mono-nx/terrabuilder toolchain research → `docs/research/mono-nx.md`
3. MonoGame Vulkan/NVK research → `docs/research/monogame-vulkan.md`
4. SMAPI AOT/no-JIT research → `docs/research/smapi-aot.md`
5. Switch assets/input research → `docs/research/switch-assets-input.md`
6. Core library + tests → `src/StardewMAPI.Nx.Core`, `tests/StardewMAPI.Nx.Core.Tests`
7. Analyzer → `src/StardewMAPI.Nx.Analyzer`, `.Analyzer.Cli`, tests
8. Plugins + CLI → `src/StardewMAPI.Nx.Plugins.*`, `src/StardewMAPI.Nx.Cli`
9. Build scripts → `scripts/`, `tools/`, `docs/research/toolchain-layout.md`
10. README multilingual + notices + architecture
