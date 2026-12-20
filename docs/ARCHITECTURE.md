# StardewMAPI-nx — Architecture

**Status:** Phase 0 complete; Phase 1 host tooling implemented (early preview); Phase 2 runtime bring-up in progress
**Last updated:** 2026-12-19
**Related documents:** [README](../README.md) · [System design](superpowers/specs/2026-12-19-stardewmapi-nx-design.md) · [Initial plan](plans/2026-12-19-initial-plan.md) · [Third-party notices](../THIRD_PARTY_NOTICES.md)

> **Read this first.** The host-side tooling described in this document **is implemented** under `src/` and `tests/` (`Core`, `Analyzer`, `Packaging`, `SwitchAssets`, `Patcher` prototype, plugins, `stardewmapi-nx` CLI) and the build stages live in `scripts/`; the pinned toolchain image builds and the `aot` baseline is smoke-tested. The **runtime bring-up** (Mono AOT game build, MonoGame DesktopVK/NVK renderer, bootable Stardew NRO) is still in progress — `build` currently generates the build plan and stage inputs, not a playable NRO. Component names, file formats, and output paths below may still change as implementation proceeds.

---

## 1. Purpose and scope

StardewMAPI-nx is an offline AOT mod baker and runtime port. Its intended job is to take two user-owned inputs:

1. A desktop copy of **Stardew Valley 1.6.15.x** (Steam, GOG, or any equivalent local install).
2. A set of **SMAPI mods**.

…and produce a self-contained **Nintendo Switch homebrew NRO** with the game, mods, and supported Harmony patches compiled ahead of time for ARM64 Horizon OS.

### Goals

- Discover and validate a user-provided desktop game directory **without license or DRM checks**, identifying its version and managed assembly layout.
- Discover, validate, and order SMAPI mods — manifests, dependencies, versions, and content packs — with clear diagnostics.
- Statically analyze mod DLLs for AOT feasibility: Harmony usage, reflection, dynamic code, P/Invoke, and unsupported desktop APIs.
- Apply supported SMAPI and mod Harmony patches **offline** to IL before compilation.
- Compile the game, MonoGame, the SMAPI compatibility layer, and mods with **Mono AOT + LLVM** and link a homebrew NRO using a **Vulkan** renderer path.
- Consume the `Switch-Smapi` fork as an **embedded plugin** (compatibility shim and supporting assets), not as an Atmosphere bootstrap for the official game.
- Produce a deterministic build plan, reports, and an SD-card payload; never distribute game files with the repository or release archives.

### Non-goals

- Loading mods at runtime into the **official** Switch title. StardewMAPI-nx targets a homebrew NRO built from the desktop game and open components.
- Using the official Switch game build, Sickhead BRUTE, NintendoSDK, or any leaked or NDA-restricted SDK.
- Redistributing Stardew Valley assets, NROs containing game content, console keys, or Switch dumps.
- Supporting mods that require desktop-only Win32/DirectX/Steam APIs, arbitrary runtime code generation, or native libraries that cannot be statically linked for Horizon.
- Dynamically adding mods to an already-built NRO. Without JIT, changing the mod set means rebuilding the NRO.

---

## 2. System context

The system is split into an **offline host-side build** and a **homebrew runtime** shipped inside the NRO.

```mermaid
flowchart TB
    subgraph INPUT["User-owned inputs"]
        GAME["Desktop game<br/>Stardew Valley 1.6.15.x"]
        MODS["SMAPI mods"]
        ASSETS["Optional Switch assets<br/>from user's own dump"]
    end

    subgraph HOST["Host toolchain — Windows / Linux (.NET 11)"]
        CLI["StardewMAPI.Nx.Cli"]
        CORE["StardewMAPI.Nx.Core<br/>game validation · manifests · dependency graph"]
        ANA["StardewMAPI.Nx.Analyzer<br/>Cecil static compatibility scan"]
        PLUG["Plugins.* host + SwitchSmapi adapter"]

        CLI --> CORE
        CORE --> ANA
        ANA --> PLUG

        subgraph BUILD["Offline build pipeline — Docker Desktop or WSL2, pinned devkitA64 image"]
            direction LR
            PREP["prepare<br/>workspace · build-plan.json · modlist.json"] --> PATCH["patch<br/>offline Harmony IL rewriting"]
            PATCH --> AOT["aot<br/>Mono AOT + LLVM → ARM64 objects"]
            AOT --> LINK["link<br/>libnx · Mono · DesktopVK · NVK · SDL2 · FAudio"]
            LINK --> PKG["package<br/>SD layout · reports"]
        end

        CORE --> PREP
        PLUG --> PATCH
        ANA --> PKG
    end

    GAME --> CORE
    MODS --> CORE
    ASSETS -.->|optional overlay| PREP
    PKG --> OUT["Local SD-card payload<br/>/switch/StardewMAPI-nx.nro · /stardew/Content · metadata"]
    OUT --> TEST["Optional validation targets<br/>emulator dev loop · CFW Switch hardware"]
```

### Inputs and boundaries

| Input | Provided by | Handling |
| --- | --- | --- |
| Desktop `Stardew Valley 1.6.15.x` | User | Read from the user's local path; validated for version/layout; game files are copied only into a local workspace/SD payload, never committed or published. |
| SMAPI mods | User | Validated, analyzed, and staged; each mod remains subject to its author's license. |
| Switch-specific presentation assets | User, optional | Overlaid only from the user's own dump; never part of this repository. |
| Open-source toolchain | Upstream projects / Docker image | Pinned and invoked during local builds; licenses tracked in [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md). |

### Planned SD-card payload

The exact final paths are still subject to change. The current target layout is:

```text
sdcard/
├── switch/
│   └── StardewMAPI-nx.nro        # self-contained homebrew launcher + AOT modules
└── stardew/
    ├── Content/                  # content derived from the user's own desktop install
    └── <metadata>                # build/mod metadata (final filenames TBD)
```

The payload is generated **locally for the user's own SD card**. It is not a release artifact to upload, because it contains the user's game content.

---

## 3. Repository and component layout

```text
StardewMAPI-nx/
├── README.md · README.ru.md · README.uk.md · README.zh.md
├── LICENSE                              # MIT
├── THIRD_PARTY_NOTICES.md
├── global.json                          # .NET 11 SDK pin (11.0.101, feature-band roll-forward)
├── src/
│   ├── Directory.Build.props            # shared settings for first-party projects
│   ├── StardewMAPI.Nx.Cli/              # command-line host (stardewmapi-nx)
│   ├── StardewMAPI.Nx.Core/             # game discovery, validation, mod resolution
│   ├── StardewMAPI.Nx.Analyzer/         # static IL compatibility analysis (+ Analyzer.Cli)
│   ├── StardewMAPI.Nx.Packaging/        # SD payload / NRO packaging helpers (+ Cli)
│   ├── StardewMAPI.Nx.SwitchAssets/     # Switch asset diff / overlay planning (+ Cli)
│   ├── StardewMAPI.Nx.Patcher/          # offline Harmony scanner/patcher prototype (+ Cli)
│   └── StardewMAPI.Nx.Plugins.*/        # plugin abstractions/host + SwitchSmapi adapter
├── tests/                               # xUnit / NUnit test projects (no real game files committed)
├── docs/
│   ├── ARCHITECTURE.md                  # this document
│   ├── research/                        # toolchain/runtime/asset research notes
│   ├── plans/                           # implementation plans
│   └── superpowers/specs/               # design specifications
├── scripts/                             # stage scripts (prepare/patch/aot/link/package) + toolchain container
├── tools/                               # CLI launch wrappers (bash/PowerShell)
├── native/                              # native Switch homebrew sources (libnx smoke NRO, future hello/launcher)
└── external/
    └── Switch-Smapi/                    # git submodule — embedded plugin
```

### Component responsibilities

| Component | Responsibility | Depends on |
| --- | --- | --- |
| **`StardewMAPI.Nx.Cli`** | Parse commands (`doctor`, `game inspect`, `mods inspect`, `mods validate`, `analyze`, `plan`, `build`, `plugin list/probe`, `version`), present diagnostics, orchestrate Core/Analyzer/Plugins and external toolchain steps. | Core, Analyzer, Plugins, tool invocations |
| **`StardewMAPI.Nx.Core`** | Game location/validation for Steam, GOG, or arbitrary paths; semantic-version handling; manifest parsing; mod discovery, dependency graph and deterministic load order; inspection/build-plan models. | Filesystem, JSON |
| **`StardewMAPI.Nx.Analyzer`** | Mono.Cecil-based static inspection of mod assemblies; detect Harmony attribute/dynamic calls, reflection / `Reflection.Emit`, P/Invoke, dynamic loading, desktop-only APIs, Content Patcher/SpaceCore/PyTK heuristics; classify compatibility and produce JSON reports (with `Analyzer.Cli`). | Mono.Cecil |
| **`StardewMAPI.Nx.Packaging`** | SD-card payload assembly and NRO/metadata packaging helpers (with `Packaging.Cli`). | Filesystem, JSON |
| **`StardewMAPI.Nx.SwitchAssets`** | PC-vs-Switch Content diff, XNB header inspection, NSP PFS0 listing (no keys), optional overlay planner/copier (with `SwitchAssets.Cli`). | Filesystem, JSON |
| **`StardewMAPI.Nx.Patcher`** | Offline Harmony scanner and IL patcher: prefix/postfix injection (bool prefix skip path; postfix runs on all returns), `__state`, finalizers (`try/catch` wrap, `Exception`/`void`/`ref Exception` chain), `ref`/`out` args, `__instance`/`__result`/`__N`/`___field`, dynamic-call detection, `plan` export matching SMAPI no-JIT `HarmonyPlanRegistry` (`patch-plan.json`), JSON reports with explicit skipped/unsupported reasons (`Patcher.Cli`). Transpilers, dynamic `Harmony.Patch` calls, instance patches and targets with existing EH remain unsupported. | Mono.Cecil |
| **`StardewMAPI.Nx.Baking`** | Generates the SMAPI no-JIT baked mod catalog: `BakedModCatalog.g.cs` implementing `IBakedModCatalog`/`IBakedProxyProvider`/`IBakedHarmonyPlanProvider` from resolved mods (Core discovery/load order, Cecil entry-type resolution, deterministic output, SHA-256), integrates `Proxies` (`GeneratedApiProxies.g.cs` compiled into `BakedMods.csproj`; `RegisterInterfaceProxies()` → `GeneratedApiProxyRegistry`; options `--api-proxies/--no-api-proxies`, `--game-dir`, `--monogame-dll`, `--search-dir`), emits `BakedMods.csproj` (compiles against the no-JIT `StardewModdingAPI.dll`), `baked-catalog.json` manifest and validates/copies `patch-plan.json`; CLI `stardewmapi-nx-baking` (65 tests). **NPCMapLocations 3.5.2 baked end-to-end**: `BakedMods.dll` 17,920 B (0 warnings), 3 interfaces / 3 requests (NPCMapLocations GMCM 10 + BetterGameMenu 1 + SMAPI GMCM 5), runtime probe `RegisterInterfaceProxies()` → `ProxyRegistryCount=3`, `TryCreate` forwarding OK. | Core, Mono.Cecil, Proxies, dotnet |
| **`StardewMAPI.Nx.Proxies`** | `GetApi<T>` scanner + reflection proxy source generator for SMAPI no-JIT: scans mod assemblies for `GetApi<T>` requests (and provider APIs), emits `GeneratedApiProxies.g.cs` (proxy classes implementing the requested interface copies, forwarding methods/properties/indexers/events/out-ref params to the provider object; `GeneratedApiProxyRegistry` calling `BakedApiProxyRegistry.Register`, diagnostics sink; null provider → defaults + diagnostic) + `api-proxies.json`; CLI `stardewmapi-nx-proxies` (53 tests). NPCMapLocations 3.5.2: 2 requests (`IGenericModConfigMenuApi` 10 members, `IBetterGameMenuApi` 1 member), generated proxies compile against the real no-JIT `StardewModdingAPI.dll`; [`getapi-proxies.md`](research/getapi-proxies.md). | Mono.Cecil, .NET |
| **`StardewMAPI.Nx.Xnb`** | XNB v5 parser with managed LZX + LZ4 decompression, reader-table/Texture2D/MGFX inspection and content scanner (`xnb scan`/`xnb inspect`): 3,550 PC Content files parsed (0 failures), 57 primary reader types, 1,019 Textures (all `Color`), 2 `EffectReader`; audit of MonoGame 3.8.6.1 DesktopVK compatibility + verified rebuild recipe for the live `Effects/ShadowRemoveMG3.8.0.xnb` as a Vulkan MGFX v11 XNB (1,486 B) (70 tests; [`xnb-effects-audit.md`](research/xnb-effects-audit.md)). | .NET |
| **`StardewMAPI.Nx.ContentReaders`** | Generates baked XNB content reader activation for MonoGame 3.8.6.1 on AOT: scans all XNB reader strings and emits `ContentReaders.dll` with exact-key `ContentTypeReaderManager.AddTypeCreator` registrations (closed-generic `DictionaryReader<,>`/`ListReader<T>`/`ReflectiveReader<T>`/…, baked replacements for MonoGame internal leaf readers, direct `xTile`/`BmFont` readers) + CLI `stardewmapi-nx-content-readers`; PC content: 333 reader strings / 332 type names / 6,584 entries → **333 mapped, 0 unmapped** (323 registered + 10 pre-registered), `ContentReaders.dll` 173,568 B SHA-256 `b8fcf29d…8210`, 333/333 exact keys verified + 10 real XNBs load on desktop; 64 tests ([`content-readers.md`](research/content-readers.md)). | Xnb, Mono.Cecil (CLI), dotnet |
| **`StardewMAPI.Nx.NativeStubs`** | Scans managed game/third-party assemblies for P/Invoke imports (PE CLI filter, policy for real-linked/excluded libs, collisions/warnings) and generates deterministic C11 `pinvoke_stubs.c/h` for static `direct-pinvoke` linking (1.6.15.24356: 15 assemblies → 2,980 import sites / 2,974 unique symbols / 19 libraries → 2,969 stubs + 5 real-linked; compiled clean by devkitA64 GCC 15.2 `-Wall -Wextra -Wpedantic -Werror`); CLI `stardewmapi-nx-native-stubs` (70 tests; [`native-stubs.md`](research/native-stubs.md)). | Mono.Cecil, C11 |
| **`StardewMAPI.Nx.GamePatcher`** | Offline IL patch passes for the desktop `Stardew Valley.dll` (1.6.15.x) and companion assemblies (`Newtonsoft.Json.dll`): `disable-local-multiplayer-init`, `disable-deepcloner` (module-wide `DeepClone<T>` scan), `disable-keyboard-dispatcher`, `disable-process-kill`, `stub-sdk` (`NullSDKHelper`), `disable-clipboard`, `switch-controller-glyphs` (+576 band), `noop-screenshot`, `disable-lz4-compression` (`Program..cctor`→`NullNetCompression`, LZ4 P/Invoke stubs, `liblwjgl_lz4` ref removed), `disable-newtonsoft-dynamic-delegates` (`LateBoundReflectionDelegateFactory`/`ReflectionValueProvider`); `ScanAssemblies`/`ApplyAssemblies` multi-assembly apply; IL verifier (CFG stack simulation), atomic output, JSON reports (with `GamePatcher.Cli`). `register-baked-content-readers` (gated by `--content-readers`; inserts `ContentReaderRegistration.Register()` into `Game1::.ctor` + `ContentReaders` assembly reference; real apply verified). 10 passes verified on 1.6.15.24356 / Newtonsoft 13.0.4 (104 tests; [`game-patcher-v2.md`](research/game-patcher-v2.md), [`content-readers.md`](research/content-readers.md)). | Mono.Cecil |
| **`StardewMAPI.Nx.Plugins.*`** | Host contract for build plugins (`IGameBuildPlugin`), plugin registration/probing, and the **`SwitchSmapi` adapter** over `external/Switch-Smapi`; declares contributions and explicitly marks Atmosphere-only pieces inactive. | Core, submodule assets |
| **`external/Switch-Smapi`** | Git submodule pinned to [DreadLord025/Switch-Smapi](https://github.com/DreadLord025/Switch-Smapi). Supplies the SMAPI 4.5.2 compatibility shim, toolkit interfaces, manifest/load semantics, and offline patch contributions. Fork `main` also carries the SMAPI 4.5.2 no-JIT engine slice (`IPlatformHost`, `IBakedModCatalog`, `HarmonyPlanRegistry`, `SMAPI_NO_JIT` build mode) and the AOT-safe `0Harmony` stub facade (`upstream/SMAPI/src/0Harmony`). | Upstream SMAPI snapshot and fork assets |
| **`scripts/` and `tools/`** | Pinned toolchain container, stage scripts (`prepare`, `patch`, `aot`, `link`, `package`), packaging helpers, CLI wrappers. | Docker/WSL2, devkitA64, mono-nx |
| **`tests/`** | xUnit/NUnit unit tests for Core, Analyzer, Packaging, SwitchAssets, Patcher and CLI against fixture inputs (no real game files committed). | xUnit, NUnit |
| **`native/` and `src/native/`** | Native homebrew sources: libnx smoke NRO (`native/smoke`), verified Mono AOT hello-world NRO (`native/hello`), raw Vulkan NVK smoke NRO (`native/vk-smoke`: `VK_NN_vi_surface` swapchain clear/present), MonoGame DesktopVK runtime (`native/mgruntime`), and the product launcher (`src/native`: `Makefile`, `main.c`, `aot_config.ini`, `shared/` mono-nx helpers) consumed by `scripts/stage_link.sh`. | devkitA64, libnx, mono-nx, turbo-switch-vulkan (NVK), Vulkan-Headers |

The host is written in **C# on .NET 11**. `global.json` currently pins SDK `11.0.101` with `rollForward: latestFeature`; `src/Directory.Build.props` applies common first-party settings (nullable, implicit usings, deterministic builds) and does not override the submodule's own build configuration.

---

## 4. Build pipeline

The offline pipeline is five stages: **prepare → patch → aot → link → package**. `scripts/` implements all five stages against the pinned toolchain image (`scripts/docker/Containerfile.toolchain`); `prepare`, `patch` and `package` are smoke-tested on the host, `aot` is a working baseline inside the toolchain image (ILLink → `mono-aot-cross` → module header/manifest/RomFS), and `link` is still a placeholder that expects a future `src/native/Makefile`. Stardew-specific AOT descriptors, MVID checks and LLVM AOT remain to be added.

```mermaid
flowchart LR
    A["prepare<br/>validate · stage · plan"] --> B["patch<br/>offline Harmony IL rewriting"]
    B --> C["aot<br/>Mono AOT + LLVM"]
    C --> D["link<br/>ARM64 NRO"]
    D --> E["package<br/>SD layout + reports"]
```

### Stage details

| Stage | Responsibilities | Planned outputs | Key failure modes to report |
| --- | --- | --- | --- |
| **1. Prepare** | Validate the game directory and version; resolve and order mods; copy only what is needed into an isolated workspace; optionally overlay Switch assets from the user's own dump; evaluate plugin contributions; write a deterministic build plan. | Workspace, `build-plan.json`, `modlist.json` | Missing/unsupported game version, malformed manifests, missing or circular dependencies, unsupported mods, conflicting content files. |
| **2. Patch** | Stub unsupported desktop-only APIs where a safe shim exists (for example Steamworks/Galaxy or desktop path assumptions); apply SMAPI's built-in Harmony patches and supported mod Harmony patches offline to IL; flag mods that depend on runtime detours or dynamic code. | Patched assemblies/IL in the workspace (original install untouched) | Unresolved Harmony targets, unsupported patch forms, IL rewrite verification failures, desktop-only P/Invokes. |
| **3. AOT** | Invoke the pinned devkitA64 + mono-nx AOT toolchain (inside Docker Desktop or WSL2) with LLVM; compile game, MonoGame, SMAPI compatibility layer, and mods into ARM64 objects; generate AOT module registration data and preserve required metadata. | ARM64 object files, AOT registration output | Missing generic instantiations, reflection metadata gaps, compiler/linker errors, unsupported IL constructs. |
| **4. Link** | Link the libnx launcher/NRO entry, Mono runtime with AOT modules, MonoGame DesktopVK, Mesa NVK static Vulkan (`libvulkan.a`), SDL2, FAudio, and generated AOT objects. The planned default renderer is Vulkan. | `StardewMAPI-nx.nro` | Undefined symbols, static library conflicts, GPU/WSI integration issues, size/memory budget issues. |
| **5. Package** | Assemble the SD-card layout, metadata, and reproducible build report; verify that no repository or release archive contains game files. | SD payload, build report/manifest | Missing assets, path mismatches, leftover proprietary files in tracked outputs. |

### Offline patching notes

Because the default runtime profile has **no JIT and no interpreter**, Harmony cannot install runtime detours the way it does on desktop .NET. Offline IL rewriting must:

- Cover common **attribute-declared Harmony patches** and statically discoverable patch registrations first.
- Resolve patch targets against the exact desktop game assembly version being built.
- Validate rewritten IL and record what changed for diagnostics.
- Reject or explicitly flag programmatic patches, runtime-generated methods, `Reflection.Emit`, and mods whose patching behavior cannot be determined statically.
- Be honest about coverage: analysis predicts feasibility, but runtime behavior still requires testing.

### Determinism and workspace policy

- User inputs are treated as **read-only**; all copying, patching, compilation, and packaging happen in a local workspace/output directory.
- The build plan should record input identities, hashes, versions, plugin contributions, and stage options so a build can be audited and, eventually, reproduced with the same pinned toolchain.
- Repository outputs ignore build artifacts, NROs, dumps, keys, and local workspaces (see `.gitignore`).

---

## 5. Embedded Switch-Smapi plugin boundary

`external/Switch-Smapi` is a git submodule pinned to the maintained fork [`DreadLord025/Switch-Smapi`](https://github.com/DreadLord025/Switch-Smapi) (currently `c3eaa12`, includes the SMAPI no-JIT engine slice + `0Harmony` stub facade). In StardewMAPI-nx it is consumed as an **embedded build plugin**.

```mermaid
flowchart LR
    HOST["Plugins.* host"] --> CONTRACT["IGameBuildPlugin contract"]
    CONTRACT --> ADAPTER["SwitchSmapi adapter"]
    ADAPTER --> SUB["external/Switch-Smapi<br/>git submodule"]
    SUB --> SHIM["SMAPI 4.5.2 compat shim<br/>StardewModdingAPI.dll · CoreInterfaces"]
    SUB --> RULES["Manifest · semantic version · load-order semantics"]
    SUB --> PATCH["Offline patch contributions / scripts"]
    ADAPTER -.->|reports inactive| OFF["Atmosphere-only pieces<br/>exefs/subsdk9 · main.npdm · IPS patches · SD logger"]
```

### Consumed by the embedded build

- `StardewModdingAPI.dll` — SMAPI 4.5.2 public API compatibility shim.
- `SMAPI.Toolkit.CoreInterfaces.dll` — upstream manifest/version interfaces.
- Harmony and JSON dependency assets, where required by the embedded runtime.
- Manifest, semantic-version, and mod-loading rules consistent with SMAPI semantics.
- Offline patch contributions/scripts used by the **patch** stage.

### Explicitly inactive in this pipeline

- Atmosphere `exefs/subsdk9` bootstrap and `main.npdm` permission patching.
- exefs/IPS patch generation for the official title.
- SD-card logger bootstrap from the Atmosphere module.

The adapter is expected to expose these inactive pieces (for example through `plugin probe`) instead of silently ignoring them, and to point to their host-side replacements: the libnx NRO launcher, Mono log redirection, and the host build pipeline. The fork's standalone Atmosphere packaging remains in its own repository and is not part of StardewMAPI-nx's output.

---

## 6. Runtime architecture

The NRO runs the desktop game logic under a Mono runtime compiled for ARM64 Horizon, with the mod set fixed at build time.

```mermaid
flowchart TB
    LAUNCH["libnx launcher / NRO entry"] --> MONO["mono-nx Mono runtime<br/>static AOT modules · no JIT in default profile"]
    MONO --> GAME["Stardew Valley.dll (AOT)<br/>desktop 1.6.15.x game logic"]
    MONO --> SMAPI["Embedded SMAPI compatibility layer<br/>StardewModdingAPI.dll + SMAPI.Toolkit.CoreInterfaces.dll"]
    SMAPI --> MODS["Baked mods (AOT)<br/>Harmony patches pre-applied"]
    GAME --> MG["MonoGame DesktopVK"]
    MG --> VK["Mesa NVK — static libvulkan.a<br/>VK_NN_vi_surface WSI"]
    VK --> GPU["Tegra X1 GPU via Horizon OS"]
    MG --> SDL["SDL2 — video / window / input"]
    MG --> FA["FAudio — audio output"]
    MONO --> FS["sdmc: storage<br/>content · saves · logs"]
```

### Runtime layers

| Layer | Intended implementation | Notes |
| --- | --- | --- |
| **Launcher / platform** | libnx NRO entry, filesystem, input, Horizon services | Built with devkitA64; no Atmosphere bootstrap injection. |
| **Managed runtime** | [mono-nx](https://github.com/exelix11/mono-nx) Mono port with static AOT modules | Default profile: **no JIT, no interpreter**; AOT + LLVM output is linked into the NRO. |
| **Game logic** | Desktop `Stardew Valley 1.6.15.x` assemblies, AOT-compiled | Desktop-only platform calls are stubbed or replaced during the patch/prepare stages. |
| **SMAPI compatibility** | Embedded `StardewModdingAPI` shim + toolkit interfaces from Switch-Smapi | Provides the SMAPI 4.5.2 public API surface and load/event semantics needed by baked mods. |
| **Baked mods** | Mod assemblies AOT-compiled with supported Harmony patches applied offline | Content packs and runtime-patching mods need separate handling and are flagged when unsupported. |
| **Graphics** | MonoGame **DesktopVK** backend + **Mesa NVK** (`libvulkan.a`, `VK_NN_vi_surface`) | Vulkan is the default target; no proprietary NVN. OpenGL/Mesa may be explored as a bring-up fallback; deko3d is only a possible long-term custom-backend option. |
| **Audio / input** | SDL2 (video, window, input) + FAudio (audio) | Native ports/adaptations for Horizon are part of the highest-risk bring-up work. |
| **Storage** | `sdmc:` for content, saves, and logs | Final directory layout is TBD; logs need a host-side redirection path because the Atmosphere SD logger is inactive. |

### Renderer choice

The official Switch build uses NVN through a proprietary console backend, which is unavailable to homebrew. StardewMAPI-nx instead targets **Vulkan**:

- MonoGame 3.8.5+ `DesktopVK` (SDL2 + Vulkan + FAudio); pinned study at `v3.8.6.1` in [`monogame-vulkan.md`](research/monogame-vulkan.md).
- Switch homebrew Vulkan through Mesa NVK (`libvulkan.a`) with `VK_NN_vi_surface` window-system integration — `danfromtico/mesa-switch` WSI (Mesa 26.3.1) and prebuilt `kkozhelin/turbo-switch-vulkan` v2.0 are the candidates evaluated in the research.
- The final fork/pin decision is recorded in §9. NeXium 0.1.0 runs the raw NVK `VK_NN_vi_surface` smoke NRO to PASS and the same NRO was verified PASS on real Switch V2 hardware (300 frames, clean applet exit); docked/undocked transition and the full MonoGame frame path are still to be validated on hardware.

---

## 7. CLI surface

Implemented in `src/StardewMAPI.Nx.Cli` (AssemblyName `stardewmapi-nx`, .NET 11):

| Command | Role | Status |
| --- | --- | --- |
| `stardewmapi-nx doctor` | Check .NET SDK, Docker/WSL2, pinned toolchain images, canonical stage scripts, submodule, plugin readiness, NeXium emulator, native test NROs, mtp-tool and optional game path | Implemented (read-only host probing) |
| `stardewmapi-nx game inspect --path <dir> [--mods <dir>] [--json]` | Validate a desktop game directory via Core; report version, file checks and mod manifests | Implemented (read-only; no license/DRM check) |
| `stardewmapi-nx mods inspect --mods <dir> [--json]` | Scan mod roots for manifests and counts via Core `ModDiscovery` | Implemented |
| `stardewmapi-nx mods validate --mods <dir> [--game <dir>] [--skip-analyze] [--json]` | Resolve the dependency graph (missing/version/cycles/warnings) and analyze mod DLLs | Implemented (exit 1 on dependency errors) |
| `stardewmapi-nx analyze --mods <dir> [--assembly <dll>] [--verbose] [--json]` | Static Cecil compatibility analysis of mod assemblies | Implemented (exit 0 on completion, 1 on I/O errors, 2 usage) |
| `stardewmapi-nx plugin list` / `plugin probe switch-smapi` | Inspect and probe the embedded Switch-Smapi plugin, its artifacts and inactive Atmosphere pieces | Implemented (read-only) |
| `stardewmapi-nx plan --game <dir> --mods <dir> [--renderer vulkan] [--json]` | Read-only build plan with plugin contributions, Core resolution and Analyzer summary | Implemented |
| `stardewmapi-nx build --game <dir> --mods <dir> --output <dir> --renderer vulkan [--workdir <dir>] [--overlay <dir>] [--zip] [--dry-run]` | Write `build-plan.json` (mods/analysis summary, workdir/overlay/zip/patcher options), Switch-Smapi config, patch plan and thin `stages/*.sh` wrappers that invoke the canonical `scripts/stage_{prepare,patch,aot,link,package}.sh` | Implemented scaffold; real AOT/link toolchain execution still in progress |
| `stardewmapi-nx version` / `help [command]` | Version (incl. library versions) and usage | Implemented |

---

## 8. Constraints, risks, and mitigations

| Risk / constraint | Impact | Planned mitigation |
| --- | --- | --- |
| **No JIT on Horizon** | Harmony runtime detours, `Reflection.Emit`, and runtime code generation cannot work in the default profile. | Offline IL rewriting before AOT; static analyzer gates; flag or reject mods that require runtime code generation. |
| **Harmony coverage is incomplete by nature** | Many SMAPI mods use programmatic or dynamic patches that are hard to rewrite statically. | Start with attribute-declared patches and statically discoverable patterns; publish clear compatibility reports; do not promise universal mod support. |
| **Mono AOT reflection and generics** | Missing metadata or generic instantiations can fail only at runtime. | Preserve required metadata, track generic instantiations, build a fixture/test matrix, test representative mods on target. |
| **MonoGame DesktopVK on Switch homebrew** | Highest technical risk: SDL2/Vulkan WSI/FAudio native adaptation and NVK integration. | De-risk incrementally: mono AOT hello-world NRO → Vulkan clear/sprite/input/audio smoke NRO → vanilla desktop game to title screen → mods. |
| **NVK maturity and shader compilation** | NVK on Tegra is experimental; pipeline compilation may hitch or render incorrectly. | Keep the initial 2D shader set small, log GPU/driver output, validate on hardware, and treat OpenGL as a possible bring-up fallback. |
| **Emulator vs. hardware differences** | An emulator-only success may not reflect CFW hardware behavior. | Treat emulator runs as a fast dev loop and require hardware validation for milestones. |
| **Runtime-patching mods (e.g. content patchers)** | Mods that rewrite assets or code at runtime are incompatible with a static build unless their results are precomputed. | Analyzer flags dynamic asset/code patching; support may be limited to pre-baked content or clearly marked unsupported. |
| **Legal and redistribution boundaries** | Game assets, keys, and dumps must not leak into the repo or releases. | User-supplied inputs only; local payload generation; `.gitignore` for dumps/keys; third-party notices and license review. |

---

## 9. Open decisions and research topics

Research notes now live in [`docs/research/`](research/):

1. **mono-nx fork/pin** → [`mono-nx.md`](research/mono-nx.md): build image `devkitpro/devkita64:20260219`, ahead-of-time SDK `exelix11/mono-nx` release `rel-3` (SHA-256 pinned in `scripts/common.sh`); terrabuilder-nx used for architectural ideas only (no license — no files copied).
2. **Mesa/NVK Switch integration** → [`monogame-vulkan.md`](research/monogame-vulkan.md): `danfromtico/mesa-switch` (Mesa 26.3.1 WSI with `VK_NN_vi_surface`) and prebuilt `kkozhelin/turbo-switch-vulkan` v2.0 (`libvulkan.a`); `jhuz0/nvk-switch` 25.0.7 inspected. NeXium 0.1.0 runs a raw NVK `VK_NN_vi_surface` NRO to PASS, and the same NRO was verified PASS on real Switch V2 hardware (`native/vk-smoke`; [`vk-smoke-nro.md`](research/vk-smoke-nro.md)); [`nexium.md`](research/nexium.md).
3. **MonoGame DesktopVK adaptation** → [`monogame-vulkan.md`](research/monogame-vulkan.md): MonoGame `v3.8.6.1` `libmgruntime.a` (SDL2 + Vulkan + FAudio), no-loader `volkInitializeCustom`, SDL2 Vulkan WSI patch, `"mgruntime"` dlshim, MGFX Vulkan shader profile; DesktopGL path is the lower-risk fallback.
4. **Offline Harmony scope** → [`smapi-aot.md`](research/smapi-aot.md) and `src/StardewMAPI.Nx.Patcher/README.md`: attribute prefix/postfix prototype implemented; transpilers, finalizers, `__state`, dynamic `Patch` calls, and game IL patches are designed but not yet implemented.
5. **Desktop service stubs** → [`smapi-aot.md`](research/smapi-aot.md): neutralize `LocalMultiplayer`/`KeyboardInput.Initialize`/`Process.Kill`/`Program.get_sdk`/Steamworks/Galaxy/SkiaSharp at the IL level before AOT.
6. **Content and asset pipeline** → [`switch-assets-input.md`](research/switch-assets-input.md): PC `Content/` is 3,550 XNB v5 files (HiDef+LZX); Switch controller glyphs already exist in `LooseSprites/ControllerMaps.xnb` (Switch band at rows 576–863); `SwitchAssets` tool implements diff/plan/overlay.
7. **SD payload layout and metadata formats** → [`toolchain-layout.md`](research/toolchain-layout.md) and `scripts/stage_package.sh`: `sdcard/switch/StardewMAPI-nx.nro`, `sdcard/stardew/Content`, `ModsBuiltin.json`, `Mods/`, `metadata/`.
8. **Test loop** → [`nexium.md`](research/nexium.md): NeXium is positional-only (`nexium.exe <file.nro>`), GUI stays open (kill after), data root isolated via `NEXIUM_DATA_ROOT`, input via `NEXIUM_HID_INJECT`, debug output via `NEXIUM_DIAG=lite` + `NEXIUM_LOG_LEVEL=debug`; no keys/firmware needed for NROs; guest heap capped at 1.5 GiB.

---

## 10. Milestones and verification gates

Each gate is checked with concrete commands/output before being marked complete.

| Milestone | Exit criteria | Status |
| --- | --- | --- |
| **Phase 0 — Scaffolding** | Repository, submodule, design/plan, documentation, and notices in place. | **Done** — CI green on `main`. |
| **Phase 1 — Host builder MVP** | CLI validates a real Steam game folder and real SMAPI mods; reports dependency order and compatibility analysis; emits a deterministic build plan and `modlist.json`; unit/integration tests cover core flows. | **Done** — Core (98 tests), Analyzer (11), Packaging (29), SwitchAssets (61), Patcher prototype (19), CLI with 53 tests; `game inspect` validated on the real Steam install (`1.6.15.24356`); `mods inspect`/`mods validate`/`analyze`/`plan`/`build` scaffold wired to Core + Analyzer; deterministic `build-plan.json` with mod/analysis summary and thin `stages/*.sh` wrappers that invoke the canonical `scripts/stage_*.sh`; `doctor` checks toolchain images, stage scripts, NeXium, native test NROs and mtp-tool. |
| **Phase 2 — Runtime bring-up** | A minimal Mono AOT hello-world NRO boots; a DesktopVK/NVK smoke NRO clears the screen, draws a sprite, reads input, and plays audio; vanilla desktop Stardew reaches the title screen under Mono AOT. | **In progress** — libnx smoke NRO booted in NeXium (`native/smoke`, `StardewMAPI-nx smoke OK`); **Mono AOT hello-world NRO builds and boots in NeXium and on a real Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4)** (`native/hello`, 61.5 MB, `MONO_AOT_MODE_FULL`; hardware run logs to `/switch/StardewMAPI-nx/hello-log.txt` and exits cleanly via applet exit; see [`hello-aot-nro.md`](research/hello-aot-nro.md)); **raw Vulkan NVK smoke NRO PASSes in NeXium and is VERIFIED on real Switch V2 hardware** (`native/vk-smoke`, `VK_NN_vi_surface`, 1280×720 RGBA8, FIFO, 3 swapchain images, 300 frames presented, `PASS`, clean applet exit to hbmenu; after fixing a libnx `ConsoleSwRenderer_drawChar` Data Abort caused by stdout writes after `consoleExit`; see [`vk-smoke-nro.md`](research/vk-smoke-nro.md)); toolchain image built and `aot` baseline smoke-tested; **desktop game managed AOT compile spike passed** — `Stardew Valley.dll` 53,976/53,999 methods in 28.5 s (91.1 MiB object), 14/15 raw game DLLs compile, ILLink-trimmed set 72 DLLs → 71/72 AOT-compiled in 86.8 s (`.text` 92.63 MiB, ~20–30 MiB headroom before the 128 MiB `CALL26` limit; 2,988 undefined direct-pinvoke symbols to stub; see [`stardew-aot-spike.md`](research/stardew-aot-spike.md)); **`scripts/stage_aot.sh` hardened and verified end-to-end** in the toolchain image on the real game folder (243 DLLs scanned → 14 managed inputs → ILLink 71 trimmed → 71/71 AOT-compiled, 231,963/232,780 methods, 817 skipped, `.text` 92.63 MiB, 124.8 s total; 71/71 MVID+SHA-256 validated between trimmed/RomFS, CoreLib registered first; see [`aot-stage-hardening.md`](research/aot-stage-hardening.md)); **MonoGame DesktopVK `mgruntime` built** (`libmgruntime.a` 10.3 MB / 173 API symbols, patched `libSDL2.a` with Vulkan WSI, `libFAudio.a`; MonoGame v3.8.6.1, devkitPro/SDL 2.28.5, turbo NVK) and the **MonoGame Mono-AOT smoke NRO (`mg-smoke.nro`, 75.25 MB) PASSes in NeXium** — 1280×720, 300 frames CornflowerBlue at 60.2 Hz, `PASSED managed Main end rc=0` ([`monogame-mgruntime-build.md`](research/monogame-mgruntime-build.md)); **verified PASS on real Switch V2 hardware** — solid CornflowerBlue ~5 s, clean return to the console menu, `PASSED managed Main end rc=0` ([`monogame-mgruntime-build.md`](research/monogame-mgruntime-build.md) §6.2); **native launcher (`src/native`: `Makefile`, `main.c`, `aot_config.ini`, `shared/`) + real `scripts/stage_link.sh` implemented and verified end-to-end** — `stage_aot.sh` on hello.dll (7 trimmed DLLs → 7/7 AOT, 32,841/33,287 methods) → `stage_link.sh` → `StardewMAPI-nx.nro` 61,464,260 B (0 undefined symbols, 7 `mono_aot_module_*_info`) → boots in NeXium (`Hello from StardewMAPI-nx Mono AOT!`, `stardewmapi-nx: managed Main returned`, `Terminating application`); Makefile hooks for `MGRUNTIME_LIB_DIR`/`VULKAN_LIB_DIR`/`EXTRA_SOURCES`/`EXTRA_LIBS` ready for the game link ([`native-launcher.md`](research/native-launcher.md)); **XNB content audit** — 3,550 files parsed, 57 reader types, all 1,019 textures `Color`, no Sound/Song/Video XNBs, 0 primary readers pre-registered in MonoGame 3.8.6.1 (reflection/AOT reader activation needed), 1 live effect `Effects/ShadowRemoveMG3.8.0.xnb` rebuilt as PS-only Vulkan MGFX v11 XNB (1,486 B, `loadableByDesktopVk3861=True`) ([`xnb-effects-audit.md`](research/xnb-effects-audit.md)); **full vanilla pipeline linked end-to-end**: `stage_patch.sh` v2 (GamePatcher 9/9 main passes + MonoGame `3.8.0.1641` → mgruntime `3.8.6.1` swap + NativeStubs 2,963 stubs) → `stage_aot.sh` (14 roots → 71 trimmed DLLs, 231,775/232,595 methods, `.text` 96.53 MB, 140 s) → `stage_link.sh` with method-table linker script + 105 BCL-native stubs (temp workarounds) → **`StardewMAPI-nx.nro` 225,352,060 B** (SHA-256 `6f5313e4…61e11`, 0 undefined); NeXium boot reaches launcher/ICU/AOT registration/`mono_jit_init`/`mono_jit_exec`/managed `Main`; first failures: `GameRunner..ctor` skipped by `mono-aot-cross` (13 APIs of MonoGame 3.8.0.1641 missing in 3.8.6.1 managed: `Game.Exiting`, `GameWindow.GetDisplayIndex/CenterOnDisplay`, `Texture2D.ActualWidth/ActualHeight/SetImageSize`, `Cue.Volume/Pitch/IsPitchBeingControlledByRPC`, `CueDefinition`, `SoundBank.Exists`, `AudioEngine.GetReverbSettings/GetCategoryIndex`) → `ExecutionEngineException` JIT attempt in aot-only mode, hidden by `Program.WriteLog` → `Environment.GetFolderPath` Debug.Fail (no `/etc/passwd`); fixes planned ([`vanilla-nro-bringup.md`](research/vanilla-nro-bringup.md)); **MonoGame smoke ladder rung 2**: `mg-smoke2.nro` (77,719,860 B) draws with `SpriteBatch`/`SpriteEffect` + `BasicEffect` (`mw3d draws=600`, 300 frames, `PASSED managed Main end rc=0`), reads gamepad via `SDL_GameControllerAddMapping` Switch mapping (`Switch Controller`, 10 injected input events), plays a 440 Hz FAudio tone (SDL audio period 1024, mixer on core 2 via `nx_audio_wrap.c`; `sdl2-audio.patch`), 27/27 pixel snapshots verified in NeXium; deployed to SD for hardware test ([`monogame-smoke-ladder.md`](research/monogame-smoke-ladder.md)); **link workarounds + managed home environment integrated into the repository**: `src/native/aot-method-tables.ld`/`.specs` place `.mono_aot_method_tables` R-only before `.rodata` (CALL26 reach), `src/native/stubs/bcl_native_stubs.c` provides 105 weak zero-return BCL-native stubs (`CryptoNative_*`, `NetSecurityNative_*`, `eglGetProcAddress`, `gnu_get_libc_version`), `scripts/stage_link.sh` auto-adds `<patch>/native-stubs/pinvoke_stubs.c`; launcher sets `HOME=/stardew/home` (+ XDG/TMPDIR) on `sdmc:`, `mono_set_assemblies_path("romfs:/")` and `chdir("sdmc:/stardew")`; repo-only vanilla link → `StardewMAPI-nx.nro` 225,352,060 B (SHA-256 `4fca0b24…3088`, 0 undefined); NeXium passes `Program.WriteLog` and the game writes `ErrorLogs/NullPlayer_*.txt`; first remaining failure was the `GameRunner..ctor` JIT skip; **MonoGame managed compat DLL built** (`native/monogame-compat`, 766,976 B, SHA-256 `497b6c59…5d4d`: restores `CueDefinition`, `OggStreamSoundEffect`, `AudioCategory` class, `Game.Exiting`, `SpriteBatch.TextureTuckAmount` and 24 missing members → **0 missing types / 0 kind mismatches / 0 missing members** for 96 types / 454 members referenced by Stardew 1.6.15.24356; AOT: `Stardew Valley.dll` 46,265/46,288, skipped 47→23, **`GameRunner..ctor` compiled**, totals 231,833/232,629, `.text` 96.60 MB, CALL26 headroom ≈25.6 MiB; link 225,442,684 B; NeXium boot reaches SDL/Vulkan device init on NVK ([`monogame-managed-compat.md`](research/monogame-managed-compat.md))); `mg-smoke2` hardware run 1: gamepad (10 stick events) and FAudio beep confirmed, sprites/gradient torn & flickering on NVK → root cause fixed in `native/mgruntime/patches/monogame-buffer-sync.patch` (MGG_Vulkan `MGVK_BufferCopyAndFlush`/`MGG_Texture_SetData` missing `vmaFlushAllocation` for NVK non-coherent `CPU_TO_GPU` memory + `MGVK_BufferDiscard` reusing in-flight buffers; new NRO **verified PASS on hardware**: steady corner sprites + correct gradient rectangle, movable centre square, audible 440 Hz beep, 50 input events (A/B/X/Y, triggers, shoulders, D-pad, sticks, stick clicks), `PASSED managed Main end rc=0` ([`monogame-smoke-ladder.md`](research/monogame-smoke-ladder.md) §10.8); **vanilla bring-up v3** (compat MonoGame DLL + `src/native` HOME fix + Content staged in `sdmc:/stardew/Content`): `StardewMAPI-nx.nro` 225,442,684 B boots past `GameRunner..ctor`, NVK/SDL init, XACT wave banks (460 MB), `ContentHashes.json`, XNB loading from SD through the reflection reader path, then aborts at `Data/Weapons.xnb` with `Ran out of trampolines of type 0 in 'romfs:/System.Private.CoreLib.dll' (limit 4096)`; diagnostic `ntrampolines=65536` (NRO 227,162,332 B) loads all `Data/*`, `LooseSprites`, `Maps/MenuTiles*`, `Lighting`, `Cursors*`, `TileSheets/*`, `Characters/Farmer/{hairstyles,shirts}`, then `vmaCreateBuffer` → `VK_ERROR_OUT_OF_DEVICE_MEMORY` at `Characters/Farmer/pants.xnb` (96 live GPU allocs = 287.3 MB, 0 frees; guest heap 768+768 MB holds 460+37 MB wave banks; unchecked NULL → follow-on null-derefs) ([`vanilla-nro-bringup-v3.md`](research/vanilla-nro-bringup-v3.md)); **AOT trampoline pools**: `stage_aot.sh` adds `AOT_TRAMPOLINES` (`ntrampolines`, default 65536, minimal working 4608 in the bracket 4096–4608) and `AOT_TRAMPOLINE_OPTIONS` for other mono pools, validated + recorded in `aot-manifest.json` (`trampolines`); with 65536 the vanilla boot loads all 51 XNBs listed above (including `pants.xnb`) before the GPU OOM; cost +28 B linked `.text` / +124 B AOT object per specific trampoline (NRO +1,719,648 B vs 4096) ([`aot-trampolines.md`](research/aot-trampolines.md)); **ContentReaders** (`StardewMAPI.Nx.ContentReaders`, 64 tests): 333/333 XNB reader strings mapped (323 `AddTypeCreator` registrations + 10 pre-registered), `ContentReaders.dll` 173,568 B SHA-256 `b8fcf29d…8210`, 333/333 exact keys + 10 real XNBs load on desktop; GamePatcher pass `register-baked-content-readers` (`--content-readers`) inserts `ContentReaderRegistration.Register()` into `Game1::.ctor` + assembly reference (real apply verified; GamePatcher 104 tests); on-device AOT/NeXium e2e pending ([`content-readers.md`](research/content-readers.md)); **`XmlSerializer` under mono-nx full AOT WORKS** (`native/xml-probe`, 22 AOT modules, 119,734,336 B objects, NRO 96,736,440 B SHA-256 `3AA0219E…5F0F`): `IsDynamicCodeSupported=false` → BCL `XmlSerializer` selects `ReflectionOnly` reader/writer path, all Stardew-shaped patterns pass in NeXium (8/10; 2 expected `IDictionary` BCL failures) with XML byte-identical to desktop .NET 9; no workaround needed ([`xmlserializer-aot.md`](research/xmlserializer-aot.md)); **NeXium memory root cause** ([`nexium-memory.md`](research/nexium-memory.md)): the `VK_ERROR_OUT_OF_DEVICE_MEMORY` at `pants.xnb` is the guest libnx/newlib heap half (768 MiB of NeXium's hard-coded 1.5 GiB NRO heap) — NVK `memalign()`s GPU allocations from it; no env/config/CLI knob exists; a kernel-patched rebuild (heap `0xCC000000`, 1632+1632 MiB, `patch-memory.diff`) passes `pants.xnb`, compiles shaders and presents the first frame under Dynarmic (heap peak 950.5 MiB; Rustarmic diverges in `nak_rs`); stock binary and `%APPDATA%\NeXium` untouched; hardware split ~3.1 GB (1574+1570 MB); **Vanilla bring-up v5 — title-screen render loop reached** ([`vanilla-nro-bringup-v5.md`](research/vanilla-nro-bringup-v5.md)): `stage_patch --content-readers` (compat MonoGame + 10 passes incl. `register-baked-content-readers`; `Stardew Valley.dll` 5,390,848 B `013d50cf…`) → `stage_aot` (15 roots, 72 modules incl. `ContentReaders.dll` 3,723/3,723; 235,556/236,352 methods; `ntrampolines=65536`) → `stage_link` → **`StardewMAPI-nx.nro` 229,931,816 B SHA-256 `f4effed37e0c6dbdb3a3528647167054ad815913f2def21877150ce46f2c07d5`**; first boot exposed 23 Dxt3 SpriteFont atlases (XNB scanner counts primary Texture2D only) → `BakedTexture2DReader` decodes Dxt1/3/5 via generated `BakedDxt` (byte parity with MonoGame `DxtUtil`: 54/54 comparisons; `ContentReaders.dll` 176,640 B `f5387c8f…2022`); NeXium 0.1.0 patched (1632+1632 MB) and **stock** (1024+512 MB via `heap.c` 2/3–1/3 split for ≤2 GiB heaps) both run a steady **60 Hz present loop for 4+ minutes** (13,200 frames, 0 errors, no `ErrorLogs/`; 3,000 frames with injected A/A/B + sticks; textures invisible in NeXium — no NVK compute texture upload); stale `<homebrew_dir>/<name>.nro` cache trap diagnosed (delete before boot); OOM v4 ([`vanilla-nro-bringup-v4.md`](research/vanilla-nro-bringup-v4.md)): 768 MB newlib half exhausted by 466 MiB FAudio XACT copies + NVK, mgruntime VMA error checks + `MGG_Texture_SetData` pending-transfer cleanup, unbuffered `launcher.log`, 2/3–1/3 heap split for ≤2 GiB; **real hardware runs** (Switch V2, HOS 23.6.0, UltraNX 3.1 R4): vanilla NRO reaches the title screen and (after raising all AOT trampoline pool defaults: `nimt-trampolines=65536` etc., hw2 NRO 234,897,104 B) enters a new farm in-game with working graphics, input and scripted dialogues; open hardware defects: save-time `ReflectionXmlSerializationWriter.WriteStructMethod` NRE (reflection-only XmlSerializer), no audio (FAudio/XACT), UI+world ~1.5x zoom (display-mode 1920x1080 vs 1280x720 panel) — fixes in progress. |
| **Phase 3 — Offline SMAPI baking** | A no-JIT SMAPI layer and offline Harmony pipeline build a trivial C# test mod, which loads, logs through SMAPI, and runs without an interpreter; then validate a curated set of real mods. | **In progress** — Patcher prototype (prefix/postfix) exists; SMAPI 4.5.2 no-JIT engine slice merged in the fork (`nojit/switch-aot` → `076ffda`): `IPlatformHost`, `IBakedModCatalog`/`EmbeddedEntry.Run`, `SMAPI_NO_JIT` build mode removing dynamic code paths, `HarmonyPlanRegistry`, AOT-safe `RawLoad`/`ApplyEditors` (host build + IL scan + 70-check probe; see [`smapi-nojit-implementation.md`](research/smapi-nojit-implementation.md)). `GamePatcher` offline game IL patcher implemented — v2: 10 passes verified on the real 1.6.15.24356 assembly plus multi-assembly apply and `disable-lz4-compression` / `disable-newtonsoft-dynamic-delegates` (93 tests; [`game-patcher.md`](research/game-patcher.md), [`game-patcher-v2.md`](research/game-patcher-v2.md)); `Patcher` v2 adds `__state`, finalizers, ref/out args and `HarmonyPlanRegistry` plan export (25 tests); `Baking` generates `BakedModCatalog.g.cs` + `BakedMods.csproj` from resolved mods (50 tests; compiled against the real no-JIT `StardewModdingAPI.dll`; [`baked-mod-catalog.md`](research/baked-mod-catalog.md)); `0Harmony` stub facade implemented in the fork (`c3eaa12`: Harmony 2.2.2.0 API surface, pure-reflection `AccessTools`/`Traverse`, zero dynamic-code IL, runtime patch calls routed to `HarmonyPlanRegistry` by `HarmonyRuntimeIntegration`, bridge configured in `EmbeddedEntry.Run`; 264/264 contract probe + real-Harmony-compiled sample mods; [`harmony-stub-facade.md`](research/harmony-stub-facade.md)); `Proxies` scans `GetApi<T>` calls and generates reflection proxies registered via `BakedApiProxyRegistry` (53 tests; NPCMapLocations GMCM + BetterGameMenu proxies compile against the real no-JIT SMAPI DLL; [`getapi-proxies.md`](research/getapi-proxies.md)); `Baking` integrates `Proxies` and **NPCMapLocations 3.5.2 was baked end-to-end** (`BakedMods.dll` 17,920 B, 3 interfaces/3 requests, runtime probe forwarding OK; [`baked-mod-catalog.md`](research/baked-mod-catalog.md) §7); **`stage_bake.sh` + `stage_aot.sh --extra-assemblies-dir`** (mod bake stage; [`mod-bake-stage.md`](research/mod-bake-stage.md)): NPCMapLocations 3.5.2 → 14 AOT inputs (3,517,200 B; no-JIT SMAPI + `0Harmony.dll` 74,752 B + `BakedMods.dll` 17,920 B `999eefb1…`); extras AOT 28 roots → 105 modules, 368,701/369,520 methods, `.text` 149,034,568 B — the extras NRO does not link yet (CALL26 relocation truncated beyond the ~128 MiB window); launcher does not call `EmbeddedEntry.Run(host, catalog)` yet; ILLink Debug assert worked around with `--disable-opt ipconstprop` only when extras are present. **mods link budget** ([`mods-link-budget.md`](research/mods-link-budget.md)): `stage_bake.sh --minimal-aot-inputs` + `stage_aot.sh --extra-library-trim` -> 81 AOT modules, extras **NRO 265,459,488 B** links with stock GNU ld (ELF `.text` 132,030,608 B, 0.91 MiB CALL26 margin) and boots in NeXium (60 Hz, 0 errors); LLD evaluation (CALL26 needs native tweaks; 105-module NRO 325 MB exceeds NeXium loader code_size 256 MiB; mono LLVM AOT unavailable); `EmbeddedEntry.Run` bootstrap reaches `SCore..ctor` (needs POSIX host paths); **NSP packaging research** ([`nsp-packaging.md`](research/nsp-packaging.md)): single unsigned homebrew NSP with embedded Content via hacbrewpack + prod.keys (prototype 677,697,240 B `32451f0b…`), DBI install, runs as full Application, content-root change set designed; CI fixed (`docs/research/ci.md`, Host project standalone). transpilers/dynamic Harmony calls remain. |
| **Phase 4 — Assets and polish** | Optional user-supplied Switch glyph overlay works; Joy-Con input mapping (and rumble if supported) is validated; packaging, release docs, and CI are in place. | **Planned** — `SwitchAssets` diff/overlay tool implemented; input/SDL mapping and rumble research in [`switch-assets-input.md`](research/switch-assets-input.md). |

---

## 11. Related documents

- [README](../README.md) — project overview, requirements, and CLI.
- [System design](superpowers/specs/2026-12-19-stardewmapi-nx-design.md) — approved direction and constraints.
- [Initial plan](plans/2026-12-19-initial-plan.md) — phase checklist and task breakdown.
- [Third-party notices](../THIRD_PARTY_NOTICES.md) — component licenses, links, and verification status.
- Research: [mono-nx](research/mono-nx.md) · [MonoGame Vulkan](research/monogame-vulkan.md) · [SMAPI AOT](research/smapi-aot.md) · [Switch assets & input](research/switch-assets-input.md) · [Switch-Smapi embedded](research/switch-smapi-embedded.md) · [NeXium](research/nexium.md) · [Toolchain layout](research/toolchain-layout.md) · [Smoke NRO](research/smoke-nro.md)
- [Switch-Smapi](https://github.com/DreadLord025/Switch-Smapi) — embedded plugin upstream repository.
