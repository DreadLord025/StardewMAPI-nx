# StardewMAPI-nx — Architecture

**Status:** early scaffolding (Phase 0) — design intent, not an implemented system
**Last updated:** 2026-12-19
**Related documents:** [README](../README.md) · [System design](superpowers/specs/2026-12-19-stardewmapi-nx-design.md) · [Initial plan](plans/2026-12-19-initial-plan.md) · [Third-party notices](../THIRD_PARTY_NOTICES.md)

> **Read this first.** StardewMAPI-nx is in early development. The .NET projects, CLI, build scripts, and runtime bring-up described here are **planned**; the repository currently contains documentation, configuration, and the `external/Switch-Smapi` submodule. Component names, file formats, and output paths below are targets and may change as implementation proceeds.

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
│   ├── StardewMAPI.Nx.Cli/              # command-line host (planned)
│   ├── StardewMAPI.Nx.Core/             # game discovery, validation, mod resolution (planned)
│   ├── StardewMAPI.Nx.Analyzer/         # static IL compatibility analysis (planned)
│   └── StardewMAPI.Nx.Plugins.*/        # plugin abstractions/host + SwitchSmapi adapter (planned)
├── tests/                               # unit and integration tests (planned)
├── docs/
│   ├── ARCHITECTURE.md                  # this document
│   ├── research/                        # toolchain/runtime/asset research notes (planned)
│   ├── plans/                           # implementation plans
│   └── superpowers/specs/               # design specifications
├── scripts/                             # host and build wrapper scripts (planned)
├── tools/                               # toolchain helpers and packaging utilities (planned)
└── external/
    └── Switch-Smapi/                    # git submodule — embedded plugin
```

### Component responsibilities

| Component | Responsibility (planned) | Depends on |
| --- | --- | --- |
| **`StardewMAPI.Nx.Cli`** | Parse commands (`doctor`, `game inspect`, `mods validate`, `build`, `plugin probe`), present diagnostics, orchestrate Core/Analyzer/Plugins and external toolchain steps. | Core, Analyzer, Plugins, tool invocations |
| **`StardewMAPI.Nx.Core`** | Game location/validation for Steam, GOG, or arbitrary paths; manifest and semantic-version handling; mod dependency graph and load order; build-plan and `modlist.json` models; workspace/output path policy. | Filesystem, JSON, Mono.Cecil (shared with Analyzer) |
| **`StardewMAPI.Nx.Analyzer`** | Mono.Cecil-based static inspection of mod and game assemblies; detect Harmony usage, reflection, `Reflection.Emit`, P/Invoke, dynamic loading, desktop-only APIs; classify compatibility and produce actionable diagnostics. | Mono.Cecil |
| **`StardewMAPI.Nx.Plugins.*`** | Host contract for build plugins (`IGameBuildPlugin` model), plugin discovery/probing, and the **`SwitchSmapi` adapter** over `external/Switch-Smapi`; declare contributions and explicitly mark Atmosphere-only pieces inactive. | Core, submodule assets |
| **`external/Switch-Smapi`** | Git submodule pinned to [DreadLord025/Switch-Smapi](https://github.com/DreadLord025/Switch-Smapi). Supplies the SMAPI 4.5.2 compatibility shim, toolkit interfaces, manifest/load semantics, and offline patch contributions. | Upstream SMAPI snapshot and fork assets |
| **`scripts/` and `tools/`** | Build wrappers, pinned toolchain invocation, packaging helpers, environment checks. | Docker/WSL2, devkitA64, mono-nx |
| **`tests/`** | Unit tests for Core/Analyzer/Plugins/CLI plus integration tests against fixture inputs (no real game files committed). | Test framework (to be chosen) |

The host is written in **C# on .NET 11**. `global.json` currently pins SDK `11.0.101` with `rollForward: latestFeature`; `src/Directory.Build.props` applies common first-party settings (nullable, implicit usings, deterministic builds) and does not override the submodule's own build configuration.

---

## 4. Build pipeline

The offline pipeline is planned as five stages: **prepare → patch → aot → link → package**.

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

`external/Switch-Smapi` is a git submodule pinned to the maintained fork [`DreadLord025/Switch-Smapi`](https://github.com/DreadLord025/Switch-Smapi) (currently `c76f385d1ca50df28c3776aecb0c34fe7c41b5b4`). In StardewMAPI-nx it is consumed as an **embedded build plugin**.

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

- MonoGame 3.8.5+ `DesktopVK` (SDL2 + Vulkan + FAudio).
- Switch homebrew Vulkan through Mesa NVK (`libvulkan.a`) with `VK_NN_vi_surface` window-system integration.
- The exact Mesa/NVK Switch fork and pin remain an open decision (see §9).

---

## 7. Planned CLI surface

All commands below are **planned and not implemented**. Options are provisional.

| Command | Role | Expected boundary |
| --- | --- | --- |
| `stardewmapi-nx doctor` | Check .NET SDK, Docker/WSL2, toolchain image, submodule, and optional inputs | Read-only host/toolchain probing |
| `stardewmapi-nx game inspect --game <path>` | Validate a local desktop game directory; report version and assembly layout | Read-only; no license/DRM check |
| `stardewmapi-nx mods validate --mods <path>` | Validate manifests, dependencies, versions, and load order | Read-only; emits diagnostics/report |
| `stardewmapi-nx build --game <path> --mods <path> --output <dir> --renderer vulkan` | Run prepare → patch → aot → link → package | Writes only to workspace/output directory |
| `stardewmapi-nx plugin probe` | Inspect the embedded Switch-Smapi plugin, its assets, and inactive Atmosphere pieces | Read-only inspection |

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

These are intentionally unresolved at scaffolding time and should be recorded in `docs/research/`:

1. **mono-nx fork/pin** — base `exelix11/mono-nx` vs. LLVM-helper fork (`pixelomer/mono-nx`), toolchain container pin, and required runtime patches.
2. **Mesa/NVK Switch integration** — which fork (`nxvk`, `mesa-switch`, `nvk-switch`, or a project-maintained build), pinned Mesa version, `libvulkan.a` packaging, and `VK_NN_vi_surface` WSI details.
3. **MonoGame DesktopVK adaptation** — native ABI, SDL2/FAudio/Horizon shims, and how `libmgruntime` is built and linked.
4. **Offline Harmony scope** — supported patch forms, IL verification strategy, handling of async/iterator/state-machine targets, and how `PatchAll`/manual patches are discovered.
5. **Desktop service stubs** — Steamworks/Galaxy replacement behavior, save paths on `sdmc:`, and filesystem case/path assumptions.
6. **Content and asset pipeline** — how desktop content files are staged, whether any preprocessing is needed, and how optional Switch glyphs are overlaid.
7. **SD payload layout and metadata formats** — exact `build-plan.json` / `modlist.json` schemas and final runtime paths.
8. **Test loop** — emulator setup, hardware test matrix, and automated checks for NRO boot/render/input/audio.

---

## 10. Milestones and verification gates

No milestone below is verified yet. Each gate should be checked with concrete commands/output before being marked complete.

| Milestone | Exit criteria (planned) |
| --- | --- |
| **Phase 0 — Scaffolding** | Repository, submodule, design/plan, documentation, and notices in place. |
| **Phase 1 — Host builder MVP** | CLI validates a real Steam game folder and real SMAPI mods; reports dependency order and compatibility analysis; emits a deterministic build plan and `modlist.json`; unit/integration tests cover core flows. |
| **Phase 2 — Runtime bring-up** | A minimal Mono AOT hello-world NRO boots; a DesktopVK/NVK smoke NRO clears the screen, draws a sprite, reads input, and plays audio; vanilla desktop Stardew reaches the title screen under Mono AOT. |
| **Phase 3 — Offline SMAPI baking** | A no-JIT SMAPI layer and offline Harmony pipeline build a trivial C# test mod, which loads, logs through SMAPI, and runs without an interpreter; then validate a curated set of real mods. |
| **Phase 4 — Assets and polish** | Optional user-supplied Switch glyph overlay works; Joy-Con input mapping (and rumble if supported) is validated; packaging, release docs, and CI are in place. |

---

## 11. Related documents

- [README](../README.md) — project overview, requirements, and planned CLI.
- [System design](superpowers/specs/2026-12-19-stardewmapi-nx-design.md) — approved direction and constraints.
- [Initial plan](plans/2026-12-19-initial-plan.md) — phase checklist and task breakdown.
- [Third-party notices](../THIRD_PARTY_NOTICES.md) — component licenses, links, and verification status.
- [Switch-Smapi](https://github.com/DreadLord025/Switch-Smapi) — embedded plugin upstream repository.
