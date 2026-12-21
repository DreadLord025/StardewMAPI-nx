# StardewMAPI-nx — Architecture

**Status:** early preview — Phase 2 (runtime bring-up) and Phase 3 (offline SMAPI baking) active
**Last updated:** 2026-12-21 (`main` @ `eb12b2f`)
**Related documents:** [README](../README.md) · [Initial plan](plans/2026-12-19-initial-plan.md) · [System design](superpowers/specs/2026-12-19-stardewmapi-nx-design.md) · [Third-party notices](../THIRD_PARTY_NOTICES.md) · [Research notes](research/)

> **Read this first.** The host tooling under `src/` and `scripts/` is implemented and runs the real pipeline; the CLI (`build`, `nsp`, `build --nsp` with default `--content-root romfs:/Content`, NSP doctor checks, built-in NSP zip), the WPF single-entry GUI (`StardewMAPI.nx.Builder`, status-colored log), analyzer compatibility gates/report (managed PNG Info + non-PNG errors, NPCMapLocations Green/Bakeable), the NSP content-root GamePatcher pass + `stage_patch.sh --content-root` + launcher mod-data mirror + RomFS `TitleContainer` devoptab fix (`4f53613`), display Design C v2 (720p default output with 1920×1080 logical layout, Fullscreen+HD fixed, Full HD selectable), the save-load BCL reader fix (4 correctness edits) + BCL metadata-cache performance patch (7 edits, ~407k→~4k lookups, `eb12b2f`) + opt-in `compress-saves-zlib` writer pass (`deb9530`) + opt-in `save-timing` diagnostic pass, the SDL2/HID rumble patch, the managed PNG mod-content decoder (`StardewMAPI.Nx.ModContent`) + `use-managed-mod-content-images` pass, mods e2e (`a3998b4`: NPCMapLocations mods NRO booted in NeXium, `Loaded 1 mods`), Harmony plan-contract M0 fixes and the `/switch/StardewMAPI-nx/` SD layout migration (`80732eb`) are in `main`. The vanilla AOT build boots on a real Nintendo Switch V2 to the title screen and into a farm. The port is **not finished**: the unified NRO (`947e4463…`) still needs a real-hardware validation run (load/save round-trip, display v2 visuals, rumble feel), the zlib save writer is opt-in and save/load timing is not yet hardware-measured, in-game mod UI/PNG decoding is not yet hardware-verified, final NSP/mods rebuilds after the SD-path migration + NSP hardware install are pending, and transpilers/dynamic Harmony are designed with M0 landed but M1–M5 not implemented. Component names, file formats and output paths can still change.

---

## 1. Purpose and scope

StardewMAPI-nx is an **offline AOT mod baker and runtime port**. It takes two user-owned inputs:

1. A desktop copy of **Stardew Valley 1.6.15.x** (Steam, GOG, or any equivalent local install).
2. A set of **SMAPI mods** (and optionally a Switch asset overlay from the user's own dump).

…and produces a self-contained **Nintendo Switch homebrew build** with the game, supported mods and offline Harmony patches compiled ahead of time for ARM64 Horizon OS: an NRO for the SD card, plus an experimental unsigned homebrew NSP packaging path.

### Goals

- Validate a user-provided desktop game directory **without license or DRM checks**, including its version (`1.6.15.x`) and managed assembly layout.
- Discover, validate and order SMAPI mods (manifests, dependencies, content packs) with clear diagnostics.
- Statically analyze mod DLLs for AOT feasibility: Harmony usage, reflection, dynamic code, P/Invoke, unsupported desktop APIs.
- Apply supported Harmony patches and desktop-service workarounds **offline** to IL before compilation.
- Compile the game, MonoGame compatibility layer, SMAPI no-JIT layer and baked mods with **Mono AOT + LLVM** (`mono-aot-cross`) and link a homebrew NRO with a Vulkan renderer path.
- Consume the `Switch-Smapi` fork as an **embedded plugin** (no-JIT SMAPI engine, `0Harmony` facade, mod semantics), not as an Atmosphere bootstrap for the official game.
- Produce a deterministic build plan, stage manifests with hashes, and an SD-card payload; never distribute game files with the repository or release archives.

### Non-goals

- Loading mods at runtime into the **official** Switch title. StardewMAPI-nx targets a homebrew build from the desktop game and open components.
- Using the official Switch game build, Sickhead BRUTE, NintendoSDK, NVN, or any leaked or NDA-restricted SDK.
- Redistributing Stardew Valley assets, NROs/NSPs containing game content, console keys, or Switch dumps.
- Supporting mods that require desktop-only Win32/DirectX/Steam APIs, arbitrary runtime code generation, or native libraries that cannot be statically linked for Horizon.
- Dynamically adding mods to an already-built image. Without JIT, changing the mod set means rebuilding.

---

## 2. System context

The system is split into an **offline host-side build** and a **homebrew runtime** shipped inside the NRO/NSP.

```mermaid
flowchart TB
    subgraph INPUT["User-owned inputs"]
        GAME["Desktop game - Stardew Valley 1.6.15.x"]
        MODS["SMAPI mods"]
        ASSETS["Optional Switch assets overlay"]
        KEYS["prod.keys (NSP only, read-only, never copied)"]
    end

    subgraph HOST["Host toolchain - Windows / Linux (.NET 11 + Docker toolchain)"]
        CLI["StardewMAPI.Nx.Cli (stardewmapi-nx build / nsp)"]
        LIBS["Core - Analyzer - Patcher - GamePatcher - Baking - Proxies - ContentReaders - Xnb - NativeStubs - Packaging - SwitchAssets - Gui / Gui.Core"]
        SCRIPTS["scripts/stage_*.sh"]
        CLI --> LIBS
        CLI --> SCRIPTS
        SCRIPTS --> PREP["prepare"] --> PATCH["patch"] --> BAKE["bake (mods)"] --> AOT["aot"] --> LINK["link"] --> PKG["package (SD payload)"] --> NSP["nsp (stage_nsp)"]
    end

    GAME --> PREP
    MODS --> PREP
    ASSETS -.-> PREP
    KEYS -.-> NSP
    PKG --> OUT["Local SD payload: NRO + Content + mod data"]
    NSP --> OUTNSP["Unsigned homebrew NSP (+ optional -nsp.zip)"]
    OUT --> TEST["CFW Switch (hardware) - NeXium emulator (dev loop)"]
```

### Inputs and boundaries

| Input | Provided by | Handling |
| --- | --- | --- |
| Desktop `Stardew Valley 1.6.15.x` | User | Read from a local path; validated for version/layout; game files are copied only into a work directory outside the repo, never committed or published. |
| SMAPI mods | User | Validated, analyzed, baked/staged; each mod remains subject to its author's license. |
| Switch asset overlay | User, optional | Overlaid only from the user's own dump; never part of this repository. |
| `prod.keys` (NSP only) | User | Mounted read-only, path must be outside the repo; only key names are checked/logged. Never copied, printed or committed. |
| Open-source toolchain | Pinned Docker image / local build artifacts | Pinned devkitA64 20260219 + mono-nx SDK `rel-3` + hacbrewpack v3.05; mgruntime and NVK link inputs are built locally and not committed. Licenses tracked in [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md). |

### Upstream projects and forks

StardewMAPI-nx builds on the Mono runtime port to the Switch homebrew toolchain and on open homebrew components. Our improvements to the foundation are published as proper GitHub forks that keep the original authors' history, attribution and licenses intact (details, branch/commit state and credits: [`docs/FORKS.md`](FORKS.md)):

- [`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx) — fork of [`exelix11/mono-nx`](https://github.com/exelix11/mono-nx) (MIT); `master` = `switch-improvements` @ `18b0df1` (6 commits on upstream): constrained-heap split (2/3 libnx on ≤ 2 GiB heaps), unbuffered file log and non-truncating `io_debugf`, `strftime` templates + collision suffix for `file_io_redirect`, INI fixes (`enable_debug_server`, `runtime_logging`), `CONFIGURATION=Debug|Release` build, `patches/runtime/`. `src/native/shared/` in this repository carries the same launcher fixes.
- [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime) — fork of [`exelix11/dotnet_runtime`](https://github.com/exelix11/dotnet_runtime) (which forks [`dotnet/runtime`](https://github.com/dotnet/runtime), MIT); default `libnx` @ `289cdaa5` is unchanged from upstream, `fork-docs` @ `3c10796a7` adds `FORK_NOTES.md` only (runtime fixes from JohnUzoka/terrabuilder-nx + the newlib `strftime` fix, Release / .NET 9.0.23 / .NET 10 LTS status, LLVM AOT recipe, caveats and credits). The `libnx-v9.0.23` and `libnx-net10` branches are pending validation.
- Related upstream work and credits: [`JohnUzoka/terrabuilder-nx`](https://github.com/JohnUzoka/terrabuilder-nx) and [`JohnUzoka/dotnet_runtime`](https://github.com/JohnUzoka/dotnet_runtime/tree/terrabuilder-nx) (universal libnx runtime fixes, Release BCL build, LLVM AOT cross-compiler recipes), [`pixelomer/mono-nx`](https://github.com/pixelomer/mono-nx) (independent mono-nx LLVM AOT helpers; .NET 10 CoreCLR/RyuJIT + NativeAOT on Horizon, context only), [`zxkzxx/mono-nx`](https://github.com/zxkzxx/mono-nx) (Release SDK build, ARM64 JIT experiments; independent Stardew-on-Switch port confirming the constrained-heap ratio). Full third-party license list: [`THIRD_PARTY_NOTICES.md`](../THIRD_PARTY_NOTICES.md); full credits: [README → Credits and disclaimer](../README.md#credits).

### SD-card payload layout

All runtime data lives in one SD folder, `/switch/StardewMAPI-nx/` (`sdmc:/switch/StardewMAPI-nx/`, POSIX `/switch/StardewMAPI-nx/...`), next to the NRO/NSP file (`sdmc:/switch/StardewMAPI-nx.nro`). The launcher sets `HOME=/switch/StardewMAPI-nx/home` with `XDG_*` under it, `TMPDIR=/switch/StardewMAPI-nx/tmp`, and `chdir("sdmc:/switch/StardewMAPI-nx")` before `mono_jit_exec`. Nothing is read or written under `sdmc:/stardew/`; no legacy `/stardew` migration is implemented.

```text
sd root (sdmc:)
├── switch/
│   ├── StardewMAPI-nx.nro          # packaged NRO (stage_package.sh: sdcard/switch/StardewMAPI-nx.nro), sibling of the data folder
│   └── StardewMAPI-nx/
│       ├── Content/                # SD Content for NRO/SD mode; NSP mode mirrors only Content/ContentHashes.json (Content stays in romfs:/Content)
│       ├── Mods/<folder>/          # mod data files (manifest, assets, i18n); DLLs are AOT-compiled; NSP mirrors romfs:/Mods
│       ├── smapi-internal/         # SMAPI config.json, metadata.json, blacklist.json, i18n/; NSP mirrors romfs:/smapi-internal
│       ├── logs/launcher.log       # launcher/runtime log (hardware aot_config.ini; plus SMAPI-latest.txt)
│       ├── tmp/                    # TMPDIR
│       ├── official-save-data/     # read-only mirror of the official title's save data (switch_saves.c)
│       ├── saves-import/           # fallback folder for official saves (DBI/JKSV backups)
│       ├── mods-builtin.json       # packaged mod manifest (stage_package.sh)
│       ├── version.json            # package metadata (stage_package.sh)
│       └── home/
│           ├── .config/StardewValley/
│           │   ├── Saves/<farm>_<id>/  # SaveGameInfo + main save file (<farm>_<id>)
│           │   └── startup_preferences
│           ├── .local/share/StardewValley/ErrorLogs/
│           └── .cache/
```

The generated SD payload is local and contains the user's game content; it is not a release artifact.

---

## 3. Repository and component layout

```text
StardewMAPI-nx/
├── README.md · README.ru.md · README.uk.md · README.zh.md
├── LICENSE · THIRD_PARTY_NOTICES.md
├── .gitattributes                       # LF for *.sh / *.patch (Docker bash/patch)
├── global.json                          # .NET 11 SDK pin (11.0.101, latestFeature)
├── StardewMAPI-nx.sln
├── src/
│   ├── Directory.Build.props            # shared settings for first-party projects (v0.1.0)
│   ├── StardewMAPI.Nx.Cli/              # command-line host + real build orchestrator
│   ├── StardewMAPI.Nx.Core/             # game/mod discovery, dependency graph, inspection models
│   ├── StardewMAPI.Nx.Analyzer/ (+ .Cli) # gates, compatibility analysis + deterministic user report
│   ├── StardewMAPI.Nx.Patcher/ (+ .Cli) # offline Harmony scanner/plan/IL applier
│   ├── StardewMAPI.Nx.GamePatcher/ (+ .Cli) # game/Newtonsoft IL passes + BCL patch-bcl
│   ├── StardewMAPI.Nx.Baking/ (+ .Cli)  # baked catalog, proxies integration, bootstrap, host sources
│   ├── StardewMAPI.Nx.Proxies/ (+ .Cli) # GetApi<T> scanner + reflection proxy generator
│   ├── StardewMAPI.Nx.ContentReaders/ (+ .Cli) # generated XNB reader activation (ContentReaders.dll)
│   ├── StardewMAPI.Nx.ModContent/       # managed PNG mod-content decoder helper (net8.0, no SkiaSharp)
│   ├── StardewMAPI.Nx.Xnb/ (+ .Cli)     # XNB v5/LZX/LZ4 parser, content/effect audit
│   ├── StardewMAPI.Nx.NativeStubs/ (+ .Cli) # P/Invoke scanner + C stub generator
│   ├── StardewMAPI.Nx.Packaging/        # SD payload / NRO packaging helpers
│   ├── StardewMAPI.Nx.SwitchAssets/ (+ .Cli) # PC-vs-Switch Content diff / overlay planner
│   ├── StardewMAPI.Nx.Gui/              # WPF builder app (StardewMAPI.nx.Builder, net11.0-windows)
│   ├── StardewMAPI.Nx.Gui.Core/         # testable GUI logic: preflight/doctor, args, log/stage parsing, settings
│   ├── MonoGame.Framework.Reference/    # checked-in Color reference stub for CI when compat DLL is absent
│   ├── StardewMAPI.Nx.Plugins.Abstractions/ · StardewMAPI.Nx.Plugins.SwitchSmapi/ # plugin host + adapter
│   ├── StardewMAPI.Nx.Host/             # Switch AOT platform host (intentionally outside .sln)
│   └── native/                          # launcher: main.c, switch_saves.c, Makefile, aot_config.ini, shared/, stubs/
├── tests/                               # 14 xUnit test projects (fixtures only, no game files)
├── scripts/                             # stage_{prepare,patch,bake,aot,link,package,nsp}.sh, build_hacbrewpack.sh,
│                                        # common.sh, aot-trim/, nsp/, docker/Containerfile.toolchain
├── native/                              # mgruntime, monogame-compat, hello, smoke, vk-smoke, xml-probe
├── external/Switch-Smapi/               # git submodule - SMAPI 4.5.2 no-JIT fork + 0Harmony facade (c3eaa12)
├── tools/                               # stardewmapi-nx.{sh,ps1} wrappers, mtp-tool (Windows MTP helper)
├── docs/
│   ├── ARCHITECTURE.md                  # this document
│   ├── research/                        # research notes and evidence
│   ├── plans/                           # implementation plan + bring-up log
│   └── superpowers/specs/               # design specification
└── .github/workflows/ci.yml             # Linux build/test, script syntax/--help smoke, submodule check
```

### Component responsibilities

| Component | Responsibility | Current state |
| --- | --- | --- |
| **`StardewMAPI.Nx.Cli`** | Commands `doctor`, `game inspect`, `mods inspect`, `mods validate`, `analyze`, `plugin list/probe`, `plan`, `build`, `nsp`, `version`, `help`. `build` orchestrates `prepare → patch → [bake] → aot → link → package` via bash and, with `--nsp`, appends `stage_nsp.sh` as stage 7 after `package`; `nsp` runs only the NSP stage. `--nsp` defaults the patch content-root to `romfs:/Content`; `--content-root [ROOT]` / `--no-content-root` override it (with plan/post-run warnings `[NSP_CONTENT_ROOT_CUSTOM]`, `[NSP_CONTENT_ROOT_DISABLED]`, `[NSP_CONTENT_ROOT_NOT_ROMFS]`, `[NSP_CONTENT_ROOT_NOT_RECORDED]`). `doctor` adds NSP checks (`nsp-files`, `nsp-toolchain`, `nsp-hacbrewpack`, `nsp-keys`, `nsp-content`, `nsp-output`, `nsp-content-root`). Auto-generates `ContentReaders.dll`, wraps `aot`/`link`/`nsp` in Docker on Windows/macOS (mounting `prod.keys` read-only), writes `build-manifest.json` and stage logs; `--zip` for NSP uses the stdlib `ZipFile` writer (`StardewMAPI-nx-<version>-nsp.zip` with NSP + `nsp-manifest.json`). Exit codes 0/1/2/3 + propagated stage codes. | Implemented (117 tests; content-root wiring verified by dry-run/fake-script tests; full real in-container CLI NSP run pending) |
| **`StardewMAPI.Nx.Core`** | Game discovery/validation (Steam, GOG, arbitrary path), semantic versions, manifests, mod discovery/dependency graph/load order, inspection/build-plan models. | Implemented (98 tests) |
| **`StardewMAPI.Nx.Analyzer`** | Mono.Cecil static inspection of mod assemblies plus compatibility gates: findings carry `Gate`/`Recommendation`, verdicts `GateVerdict` (Pass/Warn/Fail/Unknown), `ModKind` (`SmapiCodeMod`, `ContentPack`, `AssetOnly`, `NonModAssembly`, `Unknown`), `BakeDecision` (Bakeable / BakeableWithWarnings / Blocked / ContentPack / NoCode / NotAMod / Unknown), `GateResult`/`AnalysisGates`, `ApiProxyRequest`, `ModFolderInfo`; 13 gates in fixed order (`input`, `mod-entry`, `manifest`, `framework`, `dependencies`, `dynamic-code`, `harmony`, `native`, `unsupported-api`, `api-proxy`, `content`, `assets`, `runtime`). Deterministic user report (`ModSetReport`, schema `stardewmapi-nx.analyzer-report/1`) rendered as Markdown/text/JSON via `stardewmapi-nx-analyzer` (`analyze` or `scan`, `--report <path>` or `-`, `--format markdown/text/json`); recursive folder scan and ContentPack/AssetOnly classification. On committed `main`, PNG mod content emits Info `MOD_CONTENT_PNG_MANAGED_DECODER` (gate `content`) and mislabeled/non-PNG image assets emit Error `MOD_CONTENT_NON_PNG_IMAGE_UNSUPPORTED` (`MOD_CONTENT_PNG_UNSUPPORTED` retired); cross-platform manifest `EntryDll` validation adds `ENTRY_DLL_OUTSIDE_MOD`. NPCMapLocations 3.5.2 now reports **Pass / Green / Bakeable** (0 errors, 0 warnings, Info only). | Implemented (47 tests; `docs/research/analyzer-gates.md`) |
| **`StardewMAPI.Nx.Patcher`** | Offline Harmony scanner/planner/applier: prefix/postfix/finalizer, `__state`, ref/out args, `__instance`/`__result`/`__N`/`___field`, dynamic-call detection, `patch-plan.json` export matching `HarmonyPlanRegistry`; JSON reports with skip/unsupported reasons. Plan contract M0 fixed (`e25224f`): `apply --plan-out/--full-plan-out` writes an apply-derived plan, `--mods-dir` maps assembly names to manifest `UniqueID` via `ModOwnerResolver`, nested type names normalize `/`→`+`, entries/dynamic calls sort deterministically. Transpilers, dynamic `Harmony.Patch`, instance patches and EH targets remain unimplemented; design in `docs/research/transpiler-harmony.md`. | Implemented (34 tests); transpiler/dynamic-Harmony M1–M5 pending |
| **`StardewMAPI.Nx.GamePatcher`** | Offline IL passes on desktop `Stardew Valley.dll` (+ optional `Newtonsoft.Json.dll`, `StardewModdingAPI.dll` for mod-content images): `disable-local-multiplayer-init`, `disable-deepcloner`, `disable-keyboard-dispatcher`, `disable-process-kill`, `stub-sdk`, `disable-clipboard`, `switch-controller-glyphs` (+576 band), `noop-screenshot`, `disable-lz4-compression`, `disable-newtonsoft-dynamic-delegates`, `register-baked-content-readers` (gated by `--content-readers`), `add-item-should-serialize-overrides`, `nsp-content-root` (gated by `--content-root [ROOT]`), `use-managed-mod-content-images` (gated by `--mod-content-images PATH`; rewrites SMAPI `ModContentManager.LoadRawImageData` to `StardewMAPI.Nx.ModContent.ModContentImages.LoadRawImageData`), opt-in `compress-saves-zlib` (gated by `--zlib-saves`; zlib-compresses the main save in `getSaveEnumerator`) and opt-in diagnostic `save-timing` (gated by `--save-timing`; injects `StardewMAPI.Nx.Diagnostics.SaveTiming.Mark(string)` calls). Multi-assembly apply, Cecil source-first resolver (`--reference-dir`), IL verifier, atomic output, JSON reports; CLI `patch-bcl` patches the SDK `System.Private.Xml.dll` with 11 edits (4 correctness: writer `ShouldSerialize` flags; reader R1 `AddObjectsIntoTargetCollection`, R2 `ResolveAddMethod(Type)` in `WriteLiteralStructMethod`, R3 `GetExistingCollection`/`IsReadOnlyPropertyMember` + short-branch widening; plus 7 metadata-cache performance edits). | Implemented (16 passes; 169 tests; real-DLL proofs for `nsp-content-root`, patched SMAPI, `compress-saves-zlib` and BCL perf caches) |
| **`StardewMAPI.Nx.Baking`** | Generates `BakedModCatalog.g.cs`, `GeneratedApiProxies.g.cs`, `BakedMods.csproj` as an executable with `BakedModBootstrap.Main` + embedded `StardewMAPI.Nx.Host` sources, `baked-catalog.json`; integrates `Proxies`; canonicalizes embedded Harmony plans (`/`→`+`, idempotent); CLI `stardewmapi-nx-baking`. NPCMapLocations 3.5.2 baked end-to-end (3 proxies, `BakedMods.dll` 26–27 KB including bootstrap). | Implemented (78 tests) |
| **`StardewMAPI.Nx.Proxies`** | `GetApi<T>` scanner + reflection proxy generator (`GeneratedApiProxies.g.cs`, `BakedApiProxyRegistry`); null provider returns default; CLI `stardewmapi-nx-proxies`. | Implemented (53 tests) |
| **`StardewMAPI.Nx.ContentReaders`** | Scans XNB reader strings and emits `ContentReaders.dll` with exact-key `ContentTypeReaderManager.AddTypeCreator` registrations; baked replacements for internal MonoGame readers; DXT1/3/5 decode (`BakedDxt`) for SpriteFont atlases. 333 reader strings (323 registered + 10 pre-registered, 0 unmapped); 10 real XNBs load on desktop. | Implemented (64 tests; 176,640 B DLL) |
| **`StardewMAPI.Nx.ModContent`** (+ `MonoGame.Framework.Reference`) | Managed PNG decoder helper (`net8.0`, 23,552 B DLL, no SkiaSharp/P/Invoke): all color types/depths, filters, Adam7, tRNS, DEFLATE; premultiplied `Color[]` matching Skia (byte-identical on 71/71 parity cases incl. real `buildings.png`); exposes `ModContentImages.LoadRawImageData` matching SMAPI's error text. Staged into `aot-inputs` and referenced by the patched SMAPI; ILLink-rooted (`ModContentManager.LoadRawImageData`). `MonoGame.Framework.Reference` is a checked-in `Color` stub used only when the compat DLL is absent (CI). Limits: PNG only, stricter CRC/Adler checks, no streaming, >64 M pixels rejected. | Implemented (312 tests; AOT compile verified; mods NRO booted in NeXium, hardware UI pending) |
| **`StardewMAPI.Nx.Xnb`** | XNB v5 parser with managed LZX + LZ4, reader/Texture2D/MGFX inspection, content scanner (`xnb scan/inspect`); PC Content audit: 3,550 files, 57 primary reader types, 1,019 textures all `Color`, 2 effects; Vulkan MGFX v11 rebuild of `ShadowRemove` effect verified offline. | Implemented (70 tests) |
| **`StardewMAPI.Nx.NativeStubs`** | Scans game/third-party assemblies for P/Invoke imports and emits deterministic C11 `pinvoke_stubs.c/h`; after compat MonoGame swap: 2,963 stubs from 11 libraries. | Implemented (70 tests) |
| **`StardewMAPI.Nx.Packaging`** | SD-card payload and NRO/metadata packaging helpers (+ CLI). | Implemented (29 tests) |
| **`StardewMAPI.Nx.SwitchAssets`** | PC-vs-Switch Content diff, XNB header inspection, NSP PFS0 listing (no keys), optional overlay planner/copier. | Implemented (61 tests) |
| **`StardewMAPI.Nx.Gui`** | WPF single-window end-user builder `StardewMAPI.nx.Builder` (`src/StardewMAPI.Nx.Gui`, `net11.0-windows`, built-in WPF only, no NuGet; `EnableWindowsTargeting` makes Linux CI restore/build work). Form for game/mods/`prod.keys` path/output/work, NSP vs SD package, title/icon/version, bake/ContentReaders/`--zip`/`--fresh`/`--from-stage`, minimal AOT, Docker mode and advanced overrides; 15-check preflight/doctor with fix hints; runs `stardewmapi-nx build` with live left/top-aligned status-colored log (green ok / yellow warn / red error+stack / white info via `LogClassifier`, `c19f680`), stage chips, cancel (process tree), `build-manifest.json` artifact listing and settings at `%APPDATA%\StardewMAPI-nx\gui-settings.json`. Keys are checked by name only and never displayed/logged/copied/persisted. Capability-gated: NSP/`--keys`/`--content-root`/Full AOT options follow `build --help`; `--content-root` works (NSP defaults to `romfs:/Content`), while Full mod AOT stays disabled. | Implemented; compile-verified headless only (interactive UI pending); in `.sln` |
| **`StardewMAPI.Nx.Gui.Core`** | Headless GUI logic: CLI discovery/capability detection, build argument builder, 15-check preflight with fix hints, process runner with cancel/kill tree, stage-progress parser, manifest reader, settings; cross-platform path handling fixed in `d87f750` (Windows paths on Linux CI, segment-built repo paths). | Implemented (180 tests; 93 `LogClassifier` tests in `c19f680`) |
| **`StardewMAPI.Nx.Plugins.*`** | `IGameBuildPlugin` host contract, plugin registration/probing; `SwitchSmapi` adapter over the submodule, marking Atmosphere-only pieces inactive. | Implemented |
| **`StardewMAPI.Nx.Host`** | `SwitchPlatformHost : IPlatformHost` with POSIX-rooted `/switch/StardewMAPI-nx/...` paths, ContentRomFS probe/`STARDEWMAPI_NX_CONTENT_ROOT`, console log sink, exit capture; optional gamepad/rumble hooks left null. Compiled into tests via embedded sources; standalone build needs real no-JIT SMAPI DLL (outside `.sln`). | Implemented |
| **`external/Switch-Smapi`** | Git submodule pinned to `DreadLord025/Switch-Smapi` `c3eaa12`: SMAPI 4.5.2 no-JIT engine slice (`IPlatformHost`, `IBakedModCatalog`/`EmbeddedEntry.Run`, `SMAPI_NO_JIT`, `HarmonyPlanRegistry`), AOT-safe `0Harmony` stub facade, compat shim and tooling. | Submodule |
| **`scripts/`** | Stage scripts, pinned toolchain container, hacbrewpack build, NSP templates, ILLink trim roots/substitutions/library list. | Implemented; `stage_nsp.sh` host-verified + CLI-wired; NSP with embedded Content built (final rebuild pending) |
| **`src/native/` + `native/`** | Product launcher (`main.c`, `switch_saves.c`, `shared/`, `stubs/bcl_native_stubs.c`, linker scripts) and native bring-up components (`mgruntime`, `monogame-compat`, `hello`, `smoke`, `vk-smoke`, `xml-probe`). | Working on hardware (vanilla) |
| **`tests/`** | 14 xUnit projects covering libraries, CLIs, GUI Core, ModContent, generated code/runtime probes and fixtures; latest documented per-project counts: Core 98, Analyzer 47, Packaging 29, SwitchAssets 61, Patcher 34, GamePatcher 169, Baking 78, ContentReaders 64, ModContent 312, NativeStubs 70, Xnb 70, Proxies 53, CLI 117, Gui.Core 180. | 14 test projects in `.sln` |

---

## 4. Build pipeline

The host pipeline is **`prepare → patch → bake (when mods) → aot → link → package`**, with an optional **`nsp`** stage (`stage_nsp.sh`) after `package` — run by `stardewmapi-nx build --nsp` or standalone via `stardewmapi-nx nsp` (or `--from-stage nsp`). All scripts write only into a work directory outside the repository (override guards exist for deliberate exceptions) and are also runnable inside the pinned toolchain container.

```mermaid
flowchart LR
    A["stage_prepare<br/>validate · stage"] --> B["stage_patch<br/>GamePatcher · compat MonoGame<br/>ContentReaders · mod Patcher · stubs"]
    B --> C["stage_bake (mods)<br/>Harmony plan/apply · Baking<br/>no-JIT SMAPI · 0Harmony · Newtonsoft"]
    C --> D["stage_aot<br/>auto BCL patch · ILLink<br/>mono-aot-cross · RomFS"]
    D --> E["stage_link<br/>launcher + runtime + libs<br/>ELF → NRO"]
    E --> F["stage_package<br/>sdcard/ layout · manifests · optional SD zip"]
    F --> G["stage_nsp (nsp / build --nsp)<br/>NSO + NPDM + NACP + RomFS+Content<br/>hacbrewpack → NSP (+ optional -nsp.zip)"]
```

### Stages

| Stage | Responsibilities | Outputs | Status |
| --- | --- | --- | --- |
| **`stage_prepare.sh`** | Validate arguments and game inputs (`Content/` non-empty, `Stardew Valley.dll`, `MonoGame.Framework.dll`); copy Content, managed assemblies, mods and overlay into `<workdir>/build/prepare/`. | `prepare.json`, `game/`, `mods/`, `overlay/` | Implemented |
| **`stage_patch.sh`** | Run `GamePatcher.Cli apply` (16 catalog passes; gated `register-baked-content-readers` via `--content-readers`, `nsp-content-root` via `--content-root [ROOT]` default `romfs:/Content`, opt-in `compress-saves-zlib` via `--zlib-saves`, and opt-in diagnostic `save-timing` via `--save-timing`), optional MonoGame 3.8.6.1 compat DLL swap (`--monogame-dll`), mod Harmony `Patcher` when mod DLLs exist, and `stardewmapi-nx-native-stubs generate` over the final managed set; `patch.json` records `contentReaders`, `contentRoot`, `zlibSaves` and `saveTiming` blocks. | `patch/game/managed/`, `game-patch-report.json`, `patcher-output/`, `native-stubs/`, `patch.json` | Implemented |
| **`stage_bake.sh`** | Discover mod DLLs, run `Patcher plan`/`apply`, re-derive the baked plan from the apply report (`--plan-out`/`--full-plan-out`, `--mods-dir` owners; `patcherPlan.derivedFromApply`), run `stardewmapi-nx-baking generate --compile` (catalog + API proxies + executable bootstrap + canonicalized plan), stage no-JIT SMAPI + dependency closure + `0Harmony` facade + mod DLLs into `aot-inputs/`, auto-detect `StardewMAPI.Nx.ModContent.dll` (or `--mod-content-images PATH`), stage it and patch `StardewModdingAPI.dll` with `use-managed-mod-content-images` (`modContentImagesPatch` in `bake.json`), stage `smapi-internal/` (19 files), patch staged `Newtonsoft.Json.dll` with `disable-newtonsoft-dynamic-delegates` by default, and strip UTF-8 BOM from generated sources (`a3998b4`). `--minimal-aot-inputs` excludes optional SMAPI deps for the tight link budget. | `catalog/`, `BakedMods.dll`, `aot-inputs/` (incl. ModContent + patched SMAPI), `smapi-internal/`, `bake.json` | Implemented; NPCMapLocations 3.5.2 baked and NeXium-booted (`a3998b4`, `Loaded 1 mods`) |
| **`stage_aot.sh`** | Auto-apply `GamePatcher.Cli patch-bcl` to the SDK net9.0-libnx `System.Private.Xml.dll` before ILLink (4 correctness edits writer + reader R1/R2/R3 plus 7 metadata-cache performance edits; mode `auto`/`--bcl-patch`/`--no-bcl-patch`; backup and restore on exit; `bclPatch` in manifest). Run ILLink (`--trim-mode link`, always `--keep-metadata parametername`, extra `--disable-opt ipconstprop` only with extras; in mod builds with the ModContent helper staged, default-excludes `SkiaSharp.dll` from game roots), compile every trimmed module with `mono-aot-cross` (CoreLib first; default `full,static,direct-icalls,direct-pinvoke`; trampoline pools incl. `ntrampolines=65536`, `nimt-trampolines=65536`, `nrgctx-trampolines=16384`, etc.), bind MVID/SHA-256 trimmed↔RomFS. Supports `--extra-assemblies-dir` and `--extra-library-trim` (reachability roots/substitutions in `scripts/aot-trim/`, incl. rooted `ModContentManager.LoadRawImageData` and `StardewMAPI.Nx.ModContent.dll`). | AOT objects, `trimmed/`, `romfs/` (+ `icudt77l.dat`), `mono_aot_modules.h`, `aot-manifest.json` | Implemented; mods e2e linked (mods NRO 266,351,552 B `86b942dc…`, 81 modules, 2.53 MiB CALL26 headroom) |
| **`stage_link.sh`** | Stage link RomFS, build `src/native` with `make` (launcher + `shared/` + `switch_saves.c`, AOT method-table linker script/specs, 105 weak BCL-native stubs, P/Invoke stubs auto-added), statically link AOT objects + mono-nx runtime + ICU + libnx + mgruntime/SDL2/FAudio + NVK `libvulkan.a` via hook env vars (`MGRUNTIME_*`, `VULKAN_*`, `EXTRA_*`, `DEFAULT_ASSEMBLY`, `LAUNCHER_LOG`), run `nacptool` + `elf2nro`, validate NRO and write manifest. | `StardewMAPI-nx.nro`, `.elf`, `.map`, `.nacp`, `link-manifest.json` | Implemented; hardware-verified vanilla + NeXium-booted mods NRO |
| **`stage_package.sh`** | Assemble `sdcard/` (`switch/StardewMAPI-nx.nro`, `switch/StardewMAPI-nx/Content`, `mods-builtin.json`, optional zip). Baked-mod mode (when `bake.json` exists): stages `smapi-internal/`, data-only mod folders (no DLL/PDB), `mods-builtin.json` from `bake.json`, updated `version.json`/`package-manifest.json`. The SD zip still requires `zip` on the host PATH. | `sdcard/`, `package-manifest.json`, optional `.zip` | Implemented |
| **`stage_nsp.sh`** | Invoked by `stardewmapi-nx nsp` / `build --nsp` (stage 7 after package, or `--from-stage nsp`) or directly: `elf2nso` → `npdmtool` (pinned NPDM template) → `nacptool` + icon → RomFS = link RomFS + Content (+ overlays + optional `smapi-internal/`/`Mods/` data) → `hacbrewpack` → PFS0 structure check → `hactool` NCA/NPDM/IVFC validation → manifest; keys read-only, names only. Reads `patch.json` `contentRoot` into `nsp-manifest.json` and warns when embedded Content has no `contentRoot.mode=romfs`; records SD mirror paths for `smapi-internal`/`Mods`. CLI adds Docker wrapping (with `/nsp-out` and `/keys/prod.keys:ro` mounts), preflight, `--no-content` smoke, built-in NSP `--zip` (stdlib `ZipFile`) and artifact reporting. | `StardewMAPI-nx-<version>.nsp`, `nsp-manifest.json`, optional `StardewMAPI-nx-<version>-nsp.zip` | Implemented; host NSP with content-root + RomFS `TitleContainer` fix (`4f53613`, compat DLL 768,512 B `daf83eba…`) built and statically verified (`3dce0294…` with official Switch icon); earlier e2e NSP 678,531,800 B hactool GOOD; mods NSP `109105a9…` (690,424,024 B); CLI path verified by dry-run/fake-script tests + doctor checks; final rebuild with `/switch/StardewMAPI-nx/` paths, real in-container CLI NSP run and hardware install pending |

### Offline patching and baking notes

- **No JIT / no interpreter** in the default runtime profile (`mono-aot-cross` full/static/direct-icalls/direct-pinvoke; `interp` is rejected). Harmony cannot install runtime detours on-device.
- **Analyzer gates and report:** mods are classified statically before baking (`GateVerdict` Pass/Warn/Fail/Unknown, `ModKind`, `BakeDecision`; 13 gates including framework, dependencies, dynamic-code, harmony, native, unsupported-api, api-proxy, content, assets). The deterministic Markdown/text/JSON report uses schema `stardewmapi-nx.analyzer-report/1` (47 tests). PNG mod content emits Info `MOD_CONTENT_PNG_MANAGED_DECODER` (managed decoder assumed), mislabeled/non-PNG image assets emit Error `MOD_CONTENT_NON_PNG_IMAGE_UNSUPPORTED` (`MOD_CONTENT_PNG_UNSUPPORTED` retired), and cross-platform manifest `EntryDll` validation adds `ENTRY_DLL_OUTSIDE_MOD`; NPCMapLocations 3.5.2 now reports **Pass / Green / Bakeable** (0 errors, 0 warnings, Info only). Gates are static IL heuristics (no data-flow/reflection discovery; Harmony targets are validated by `Patcher apply`).
- **Managed PNG mod content:** `StardewMAPI.Nx.ModContent` (net8.0, no SkiaSharp/P/Invoke) decodes PNG (all color types/depths, filters, Adam7, tRNS, DEFLATE) to premultiplied `Color[]` matching Skia (312 tests; byte-identical on 71/71 parity cases incl. the real `NPCMapLocations` `assets/buildings.png`). `GamePatcher` pass `use-managed-mod-content-images` rewrites the no-JIT SMAPI 4.5.2 `ModContentManager.LoadRawImageData` body (81 → 10 instructions) to call `ModContentImages.LoadRawImageData`, adding the `StardewMAPI.Nx.ModContent` reference; `stage_bake.sh` stages the helper into `aot-inputs/`, patches `StardewModdingAPI.dll` (`modContentImagesPatch`, verified 931,328 B output / idempotent) and `mod-extras-roots.xml` roots the private method for `--extra-library-trim`. Host/desktop/interop, AOT compile and link are verified; NPCMapLocations 3.5.2 mods NRO booted in NeXium (`Loaded 1 mods`, 60 Hz, 0 errors, `a3998b4`); hardware in-game UI/PNG decode pending. `stage_aot.sh` default-excludes `SkiaSharp.dll` from game roots in mod builds when the ModContent helper is staged. Limits: PNG only (non-PNG in `.png` rejected), stricter CRC/Adler checks, no streaming; 901 `libSkiaSharp` stubs remain otherwise. TMX map parsing is unchanged (mod-local tilesheet PNGs flow through this path too).
- **GamePatcher** rewrites the desktop `Stardew Valley.dll` before AOT: stubs SDK/Steamworks/Galaxy, keyboard/clipboard/process-kill/screenshots/local multiplayer/deep cloner, selects controller glyph band, removes LZ4 compression and Newtonsoft dynamic delegate paths, registers baked content readers, adds the 46 `Item` `ShouldSerializeparentSheetIndex` overrides and selects the NSP content root (`SdContentRoot` `/switch/StardewMAPI-nx/Content`); the opt-in `compress-saves-zlib` pass compresses the main save in `getSaveEnumerator`.
- **Save XML fix requires both layers:** the GamePatcher override pass fixes save writing with the stock BCL; the `patch-bcl` IL patch on the SDK `System.Private.Xml.dll` now has 4 edits — writer (`DeclaredOnly` removed on both `ShouldSerialize` lookups) and reader R1 (`AddObjectsIntoTargetCollection` `ResolveAddMethod(Type, List<object>)`), R2 (`WriteLiteralStructMethod` `ResolveAddMethod(Type)` for add-only `NetDictionary` properties like `Farm.Animals`), R3 (`GetExistingCollection`/`IsReadOnlyPropertyMember` so ctor-less/get-only collections such as `GameLocation.objects` and `LibraryMuseum.museumPieces` are populated in place and setters skipped, with short-branch widening). Writer + reader fixes apply to all types including mod-defined items. `stage_aot.sh` applies `patch-bcl` automatically and restores the SDK DLL on exit. The desktop reflection-only probe loads both real saves (new + official, 80/83 locations); hw4 NRO built (`91cfe3df…`); real-hardware round-trip pending. The same `patch-bcl` adds 7 metadata-cache performance edits (`eb12b2f`: reflection serializer member/constructor/add-method/type-scope lookups, ~407k→~4k lookups on the real saves, byte-identical output); `--save-timing` enables an opt-in diagnostic pass injecting `StardewMAPI.Nx.Diagnostics.SaveTiming.Mark(string)` calls that print `save-timing: <label> t=<ms>ms` to stdout (`launcher.log`). `SaveGame.TryReadSaveFile` auto-detects `0x78` zlib via `Ionic.Zlib.ZlibStream(Decompress)`. The opt-in `compress-saves-zlib` pass (`deb9530`, `--zlib-saves`) compresses the main save in `getSaveEnumerator` with `Ionic.Zlib.ZlibStream.CompressBuffer` (~90 KB main saves, official format); real-DLL apply/verify/idempotency + desktop probe pass, default off pending hardware.
- **Offline Harmony plan contract (M0) and transpiler design:** `Patcher apply` now supports `--plan-out`/`--full-plan-out` and `--mods-dir`: `stage_bake.sh` embeds the apply-derived plan (not scan-only), `Owner`/`ModId` come from the manifest `UniqueID` via `ModOwnerResolver`, nested type names canonicalize Cecil `/` to reflection `+`, unsupported entries get best-effort resolved signatures and sorting is deterministic (byte-identical repeated plans); `Baking` validates/canonicalizes embedded plans (Patcher 34 / Baking 78 tests; `plan-contract-fixes.md`). Transpilers, dynamic `Harmony.Patch`/`PatchProcessor` calls, instance patches and EH-bearing targets remain unimplemented; `transpiler-harmony.md` specifies an offline build-time transpiler host with real Harmony 2.3.3 (isolated ALC, `CodeInstruction`/`ILGenerator` capture back to Cecil IL), link-time facade surface, EH-aware injector and static dynamic-site evaluator; implementation milestones M1–M5 are pending.
- **NSP content-root pass + mod-data mirror:** `GamePatcher`'s 13th pass `nsp-content-root` (gated like `register-baked-content-readers`) rewrites `GameRunner..ctor` to select `STARDEWMAPI_NX_CONTENT_ROOT` when non-empty (else `"Content"`, the SD layout) and replaces `LocalizedContentManager.GetContentRoot()` with `"/switch/StardewMAPI-nx/Content"`; real-DLL proof on 1.6.15.24356 is verified and idempotent. `stage_patch.sh --content-root [ROOT]` (default `romfs:/Content`) enables it and records `contentRoot` in `patch.json`. The CLI is wired (`c6e1423`): `build --nsp` defaults the patch stage to `--content-root romfs:/Content`; `--content-root [ROOT]` and `--no-content-root` override it; `plan`/`build-manifest.json` record `ContentRoot`; `doctor` adds `nsp-content-root` (reads `patch.json` `contentRoot.mode`); warnings cover custom/disabled/missing modes. The launcher mirrors `romfs:/Content/ContentHashes.json` (setting `STARDEWMAPI_NX_CONTENT_ROOT`), `romfs:/smapi-internal` and `romfs:/Mods` to SD (existing user config files are never overwritten; SD-only files are untouched; no-ops for NRO/SD mode). Baking defaults `HostModsPath`/`BakedModEntry.DirectoryPath` to `/switch/StardewMAPI-nx/Mods`. Remaining: final NSP/mods rebuild with the `/switch/StardewMAPI-nx/` paths + performance fixes, a real CLI-driven in-container NSP build, and hardware DBI install/launch with SD Content removed.
- **NSP RomFS content fix (`4f53613`):** on hardware an NSP with Content in RomFS failed at the first asset load (`TitleContainer.OpenStream requires a relative path: romfs:/Content/...`). The MonoGame compat patch now lets `TitleContainer.OpenStream`/`OpenStreamNoException` accept devoptab/absolute paths (`romfs:/...`, `sdmc:/...`) via `MG.OpenRead`/`PlatformOpenStreamDirect`; compat DLL 768,512 B (`daf83eba…`). A host NSP with embedded Content and the official Switch icon (`icon_AmericanEnglish.dat`, 256×256 JPEG 90,062 B `ff757b7a…`, from the user's own NSP) was rebuilt and statically verified (`3dce0294…`); hardware launch pending.
- **Mods e2e (`a3998b4`):** ILLink always runs with `--keep-metadata parametername` (fixes `SConfig` JSON parameter names), SMAPI.Toolkit metadata roots (`MetadataModel`/`ModDataModel`/`ModWarning`/`ModDataField`) are kept, `SkiaSharp.dll` is excluded by default in mod builds when the ModContent helper is staged, and `stage_bake.sh` strips its BOM. NPCMapLocations 3.5.2 mods NRO 266,351,552 B `86b942dc…` (81 modules, 280,273/281,070 methods, `.text` 121,500,256 B, 2.53 MiB CALL26 headroom); mods NSP 690,424,024 B `109105a9…`. NeXium boot: `Loading assembly /BakedMods.dll`, SMAPI 4.5.2 no-JIT, `Loaded 1 mods`, NPCMapLocations loaded on title, 60 Hz, 0 errors. In-game mod UI/PNG decode on hardware and final artifacts rebuild pending.
- **Tooling hygiene:** `.gitattributes` forces LF for `*.sh`/`*.patch` (fixes CRLF shell failures inside the Linux toolchain container); CI fixes add `EnableWindowsTargeting` for the WPF GUI and a checked-in `MonoGame.Framework.Reference` stub fallback for `ModContent` when the compat DLL output is absent; `mtp-tool delete-dir` deletes directories file-by-file (DBI aborts folder deletes, `cf24d81`).
- **Mods link budget:** the AArch64 `CALL26` relocation is ±128 MiB and the AOT method tables sit in `.mono_aot_method_tables` before `.rodata`. The full 105-module extras set does not link; `stage_bake --minimal-aot-inputs` + `stage_aot --extra-library-trim` produced an 82-module (extras + ContentReaders) NRO of 268,237,676 B with 1.31 MiB measured CALL26 headroom and only 0.19 MiB below NeXium 0.1.0's 256 MiB loader cap. The later mods e2e set (`a3998b4`) links an 81-module mods NRO at 266,351,552 B (`86b942dc…`; 280,273/281,070 methods; `.text` 121,500,256 B; 2.53 MiB CALL26 headroom) with ILLink parameter-name metadata, SMAPI.Toolkit metadata roots and default `SkiaSharp.dll` exclusion. Adding modules will require further trimming or lower trampoline pools.
- **Determinism/workspace policy:** user inputs are read-only; all outputs live in the local work/output dirs. Manifests record inputs, hashes, MVIDs, flags, plugin/tool versions and timings. `.gitignore` excludes dumps, keys, NRO/NSP/ELF artifacts and build outputs.

---

## 5. Embedded Switch-Smapi plugin boundary

`external/Switch-Smapi` is pinned to [`DreadLord025/Switch-Smapi`](https://github.com/DreadLord025/Switch-Smapi) (`c3eaa12`), which carries the SMAPI 4.5.2 no-JIT fork work on `main`.

```mermaid
flowchart LR
    HOST["Plugins.* host"] --> CONTRACT["IGameBuildPlugin contract"]
    CONTRACT --> ADAPTER["SwitchSmapi adapter"]
    ADAPTER --> SUB["external/Switch-Smapi submodule"]
    SUB --> ENGINE["No-JIT SMAPI engine: IPlatformHost, IBakedModCatalog, EmbeddedEntry.Run, SMAPI_NO_JIT"]
    SUB --> HARMONY["0Harmony stub facade: Harmony 2.2.2.0 API surface, zero dynamic code, HarmonyPlanRegistry bridge"]
    SUB --> SHIM["SMAPI.Toolkit + compatibility shim assets"]
    ADAPTER -.->|reports inactive| OFF["Atmosphere-only pieces: exefs/subsdk9, main.npdm, IPS patches, SD logger bootstrap"]
```

**Consumed by the build:** no-JIT `StardewModdingAPI.dll`, `SMAPI.Toolkit.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`, `0Harmony.dll` facade, manifest/version/load-order semantics, and the `HarmonyPlanRegistry` plan format. `BakedMods.dll` is compiled as an executable whose `BakedModBootstrap.Main` calls `StardewMAPI.Nx.Host.SwitchHostBootstrap.Run` → `EmbeddedEntry.Run(host, catalog)` → `SCore.RunEmbedded` → `SGameRunner.Run()`.

**Explicitly inactive:** Atmosphere `exefs/subsdk9` bootstrap, `main.npdm` permission patching, exefs/IPS patch generation for the official title, SD-card logger bootstrap. The fork's standalone Atmosphere packaging remains in its own repository.

---

## 6. Runtime architecture

```mermaid
flowchart TB
    LAUNCH["src/native launcher (libnx NRO entry)<br/>romfsInit · env · AOT modules · MONO_AOT_MODE_FULL"] --> SAVES["switch_saves.c<br/>read-only official save import + zlib inflate"]
    SAVES --> MONO["mono-nx Mono runtime - static AOT, no JIT/interpreter"]
    MONO --> GAME["Stardew Valley.dll (AOT, patched)<br/>+ ContentReaders.dll + patched System.Private.Xml.dll"]
    MONO --> SMAPI["No-JIT SMAPI host (mod builds)<br/>BakedModBootstrap.Main → EmbeddedEntry.Run → SCore.RunEmbedded"]
    SMAPI --> MODS["Baked mods (AOT): BakedMods, mod DLLs, proxies, 0Harmony facade, patched Newtonsoft.Json"]
    GAME --> MG["MonoGame DesktopVK - libmgruntime.a + patched SDL2 + FAudio"]
    MG --> VK["Mesa NVK - static libvulkan.a, VK_NN_vi_surface WSI"]
    VK --> GPU["Tegra X1 GPU via Horizon OS"]
    MG --> AUDIO["SDL2 audio (1024-frame period, core 2 mixer) + FAudio/XACT"]
    MONO --> FS["sdmc: storage - Content, saves, logs, mods"]
    SMAPI --> FS
```

### Runtime layers

| Layer | Implementation | Notes |
| --- | --- | --- |
| **Launcher / platform** | `src/native/main.c`, `switch_saves.c`, `Makefile`, `aot_config.ini` (derived from exelix11/mono-nx, MIT; fork fixes in DreadLord025/mono-nx — see docs/FORKS.md) | libnx NRO entry; no Atmosphere injection. Sets `HOME=/switch/StardewMAPI-nx/home`, `XDG_*`, `TMPDIR=/switch/StardewMAPI-nx/tmp`; creates the SD runtime tree; registers AOT modules (CoreLib first); opens entry assembly from RomFS; mirrors `romfs:/Content/ContentHashes.json`, `romfs:/smapi-internal` and `romfs:/Mods` to SD for NSP builds; `chdir("sdmc:/switch/StardewMAPI-nx")` before `mono_jit_exec`; applet-exit returns to hbmenu. Hardware config logs to `sdmc:/switch/StardewMAPI-nx/logs/launcher.log`. |
| **Managed runtime** | mono-nx SDK `rel-3`, Mono AOT (`mono-aot-cross`), static modules | `MONO_AOT_MODE_FULL`, no JIT/interpreter. 2/3–1/3 libnx/mono heap split for ≤2 GiB heaps (NeXium); 50/50 on hardware (~3.1 GiB). Trampoline pools raised to cover XNB/reflection and runtime demand. Launcher-side fixes (constrained-heap 2/3 split, unbuffered/dated file logs) are published in the DreadLord025/mono-nx fork; runtime fixes and the .NET 9.0.23 / .NET 10 LTS plans are listed in DreadLord025/dotnet_runtime FORK_NOTES.md (see docs/FORKS.md). |
| **Game logic** | Desktop `Stardew Valley.dll` 1.6.15.x + `StardewValley.GameData`, `xTile`, `BmFont`, `MonoGame.Framework` (compat 3.8.6.1), `Newtonsoft.Json`, etc. | Patched offline by GamePatcher; AOT-compiled (72 modules / 235,603 of 236,399 methods in unified vanilla build). Desktop services stubbed; P/Invokes covered by generated stubs + 105 weak BCL-native stubs. |
| **Content loading** | `ContentReaders.dll` generated by `StardewMAPI.Nx.ContentReaders` | 333 XNB reader strings registered via `ContentTypeReaderManager.AddTypeCreator`; baked replacements for MonoGame internal leaf readers; DXT1/3/5 decoding for 23 SpriteFont atlases (Tegra/NVK has no BC texture compression). |
| **SMAPI compatibility** | No-JIT `StardewModdingAPI.dll` + toolkit DLLs from `Switch-Smapi`; `StardewMAPI.Nx.Host` | Embedded mode only; `SMAPI_NO_JIT` removes dynamic code paths; `PlatformHost` supplies SD paths, console logging, exit callback; optional gamepad/rumble hooks are currently unset. |
| **Baked mods** | `BakedMods.dll` (catalog + API proxies + bootstrap) + mod DLLs + `StardewMAPI.Nx.ModContent.dll` + patched `StardewModdingAPI.dll` + `0Harmony.dll` facade + patched `Newtonsoft.Json.dll` | Harmony plans pre-applied offline and embedded from the apply report (`HarmonyPlanRegistry` with `+` nested names / UniqueID owners), runtime `Harmony` calls checked against the plan; `0Harmony` kept only when a mod references it; proxies cover `GetApi<T>`; SMAPI PNG decoding redirected to the managed helper. NPCMapLocations 3.5.2 is the first baked subject (mods NRO booted in NeXium, `Loaded 1 mods`, `a3998b4`; hardware UI pending). |
| **Graphics** | MonoGame **DesktopVK** backend (`native/mgruntime`: `libmgruntime.a` + patched `libSDL2.a` + `libFAudio.a`) + Mesa **NVK** (`libvulkan.a`, `VK_NN_vi_surface`, `turbo-switch-vulkan` v2.0) | Vulkan only; no proprietary NVN. Design C v2: fixed 1920×1080 logical layout, physical swapchain output independent (default 1280×720, Full HD selectable via `MGG_GraphicsDevice_SetOutputResolution` + compat `SwitchDisplay`/`DisplayModeCollection`); VI layer scales to the panel/output. |
| **Audio / input** | SDL2 (video, window, gamepad, audio) + FAudio (XACT music/SFX) | Switch controller mapping registered at SDL init; XACT bug and SDL period/core fixed and hardware-verified; `sdl2-rumble.patch` fixes handheld/No1 vibration handles, 2 handles, amplitude 0..1, 160/320 Hz, caps and lazy re-init (NeXium docked/handheld PASS); `monogame-rumble.patch` adds `mg-rumble:` diagnostics. Hardware feel test pending. |
| **Storage / saves** | `sdmc:` via libnx/libnx fs; POSIX-rooted managed paths `/switch/StardewMAPI-nx/...` | All runtime data under `sdmc:/switch/StardewMAPI-nx/`: Content, saves (`/switch/StardewMAPI-nx/home/.config/StardewValley/Saves`), `startup_preferences`, `ErrorLogs`, `home/.cache`, `tmp`, logs, mods, SMAPI internal, official save mirror, `saves-import`. |

### Native and compatibility patches

| Patch / component | Location | Effect |
| --- | --- | --- |
| `sdl2-vulkan.patch` | `native/mgruntime/patches/` | Switch SDL2 Vulkan WSI window path; fixed 1920×1080 virtual display; `SWITCH_SetWindowResizable` no-op hook so `AllowUserResizing` works; removes undock 1280×720 reset. |
| `sdl2-audio.patch` | `native/mgruntime/patches/` | 1024-frame audio period on Switch, SDL mixer thread on core 2 (`0x2A`/`0x2B`), bounded-wait audio changes, device-open log. |
| `sdl2-rumble.patch` | `native/mgruntime/patches/` | Switch SDL2 joystick HID vibration: style candidates (handheld `No1`/`Handheld` etc.), 2 handles with 1-handle fallback, amplitude 0..1 / fixed 160/320 Hz, capability reporting, lazy re-init on style change, `mg-rumble:` logs. |
| `monogame-switch.patch` | `native/mgruntime/patches/` | MonoGame Native/SDL adaptation: `"mgruntime"` dlshim, Switch controller mapping (`SDL_GameControllerAddMapping` with runtime GUID), `GraphicsAdapter.CurrentDisplayMode` from `SDL_GetDesktopDisplayMode` on Switch; Design C v2 adds `MGG_GraphicsDevice_SetOutputResolution` (logical 1920×1080 backbuffer, independent physical swapchain extent, scaled viewport/scissor) with `mg-display:` diagnostics. |
| `monogame-rumble.patch` | `native/mgruntime/patches/` | `mg-rumble:` diagnostics around `MGP_GamePad_GetCaps` (`hasRumble`) and `MGP_GamePad_SetVibration` (one-shot GetCaps, logged non-zero sends); `build.sh` wires both rumble patches (rebuilt `libmgruntime.a` 10,411,160 B, `79f6d7e2…`). |
| `monogame-buffer-sync.patch` | `native/mgruntime/patches/` | `vmaFlushAllocation` after CPU writes to NVK non-coherent CPU→GPU buffers, frame-stamped draw buffers, safe discard reuse — fixes torn/flickering sprites. |
| `monogame-vma-errors.patch` | `native/mgruntime/patches/` | Symbolic VMA failure checks/flush/abort, staging transfer cleanup, heap-budget logging. |
| `monogame-faudio-xact.patch` | `native/mgruntime/patches/` | Fills `FAudioBuffer` in `MGA_Buffer_InitializeXact` (XACT music/SFX), correct ADPCM duration, `mg-audio:` diagnostics. |
| `monogame-stardew-compat.patch` | `native/monogame-compat/patches/` | Restores the 3.8.0.1641 managed API surface Stardew references; v2 adds `STARDEWMAPI_NX` display support (`SwitchDisplay`/`DisplayModeCollection`, `ApplyOutputResolution`, 720p default output with Full HD selectable, 1920×1080 logical client bounds); `TitleContainer.OpenStream`/`OpenStreamNoException` accept devoptab/absolute paths (`romfs:/...`, `sdmc:/...`) via `MG.OpenRead`/`PlatformOpenStreamDirect` (`4f53613`; compat DLL 768,512 B `daf83eba…`). |
| `StardewMAPI.Nx.ContentReaders` | generated DLL | Registers all XNB reader strings, replaces internal MonoGame readers, decodes DXT1/3/5 font atlases. |
| `SystemPrivateXmlBclPatch` (`patch-bcl`) | `GamePatcher` / `stage_aot.sh` | Patches .NET 9 SDK `System.Private.Xml.dll` with 4 correctness edits — writer `ShouldSerialize` lookups drop `DeclaredOnly`; reader R1 `ResolveAddMethod(Type, List<object>)` in `AddObjectsIntoTargetCollection`; R2 `ResolveAddMethod(Type)` in `WriteLiteralStructMethod` for add-only `NetDictionary` properties; R3 `GetExistingCollection`/`IsReadOnlyPropertyMember` (populate ctor-less/get-only collections in place, skip setter, widen short branches) — plus 7 metadata-cache performance edits (static caches for reflection serializer member/constructor/add-method/type-scope lookups, `eb12b2f`). Fixes save writer NRE, loader `AmbiguousMatchException` on `NetLongDictionary`/`NetDictionary`, and collection materialization failures (`GameLocation.objects`, `LibraryMuseum.museumPieces`); idempotent, restored after AOT. |

### Hardware-verified behavior and open defects

- **Verified on Switch V2 (v1 display build):** unified vanilla NRO boots to title and into a farm; gamepad input; **audio works** (XACT/FAudio fix; title music/SFX); **UI/world scaling correct in Windowed Full HD, Windowed HD and Fullscreen Full HD** (Design C v2 fixes the remaining Fullscreen HD combo and sets 720p default output with Full HD selectable; NeXium-verified, hardware visual test pending); official Switch save data read-only mount + import works. `launcher.log` shows `mg-audio:` lines, `switch-saves:` lines and 1920×1080 depth targets.
- **Current unified vanilla NRO (NeXium):** 234,924,240 B, SHA-256 `947e4463…0bb6bc`, built from the hw4 AOT set (72 modules, 235,615/236,411 methods, 4-edit BCL patch) + rebuilt rumble `libmgruntime.a`; NeXium boot at 60 Hz / 1280×720 with audio and `mg-rumble:` lines, 0 errors, no `ErrorLogs/`. Real-hardware validation (load/save round-trip, display 720p/Full HD, rumble feel) is pending. The hw4 NRO before rumble libs is 234,920,144 B, `91cfe3df…9b3304`.
- **Save-load fix:** desktop reflection-only probe loads both real saves end to end (new plain XML + imported official save, 80/83 locations) with `SystemPrivateXmlBclPatch` (4 correctness edits; the same patch adds 7 metadata-cache perf edits, `eb12b2f`); the hw4/current NROs carry the correctness fix and boot in NeXium; real-hardware loading, re-save and timing are still to be verified. `SaveGame.TryReadSaveFile` auto-detects zlib (`0x78`) and uses `Ionic.Zlib.ZlibStream(Decompress)`, so the hw3 failure was the reader bugs, not the compressed official save. The zlib save *writer* pass merged opt-in (`deb9530`: `compress-saves-zlib` / `--zlib-saves`, ~90 KB main saves, official format; GamePatcher 169 tests) and is default off until hardware validation.
- **Open:** real-hardware validation batch (save load → re-save → reload, display Design C v2 across all four modes / 1280↔1920 switch / `startup_preferences` / docked VI scaling, rumble feel and tuning); validate the opt-in zlib save writer (`--zlib-saves`) and measure save/load timing with the opt-in `--save-timing` pass (perf cache patch `eb12b2f` landed, host-verified); in-game mod UI/PNG decode on hardware + final mods artifacts rebuild; final NSP rebuild with `/switch/StardewMAPI-nx/` paths + hardware install/launch; transpiler/dynamic-Harmony M1–M5 implementation; system on-screen keyboard absent (in-game typing works); GUI interactive verification; release polish.
- **Official Switch save import:** `switch_saves.c` enumerates `FsSaveDataSpaceId_User` (All→User), matches `0100E65002BB8000` / `01009DF004CBC000`, opens read-only, mirrors to `/switch/StardewMAPI-nx/official-save-data/`, scans mirror + `/switch/StardewMAPI-nx/saves-import/` for `SaveGameInfo` directories, and stages `.import-<name>` → rename into `Saves/` (first import wins). Since commit `bf78187`, the main save file (zlib `78 9C` on official 1.6.15.13) is RFC-1950 detected and streamed-inflated (64 MiB cap, XML-magic validation, raw fallback); only `SaveGameInfo` + main save are promoted, `_old`/temp backups are skipped. The game's `SaveGame.TryReadSaveFile` also auto-detects `0x78` zlib via `Ionic.Zlib`, so the launcher inflater stays as the safe path. Host, link and NeXium tests pass; hardware re-test with the fixed reader is pending. Nothing ever writes console save data; export back to console is not implemented.
- **NSP content-root work:** the pass, stage flag, mirrors and CLI wiring have landed (`e1c66f2`, `c6e1423`): `GameRunner..ctor` selects `STARDEWMAPI_NX_CONTENT_ROOT` (else `"Content"`), `GetContentRoot()` returns `/switch/StardewMAPI-nx/Content`; `stage_patch.sh --content-root [ROOT]` (default `romfs:/Content`) records `contentRoot` in `patch.json`; `stage_nsp.sh` records `contentRoot` in `nsp-manifest.json` and warns if embedded Content lacks the pass; `main.c` mirrors `romfs:/Content/ContentHashes.json` (setting `STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content`) plus `romfs:/smapi-internal` and `romfs:/Mods` to SD, preserving user config files and never deleting SD-only files; `SwitchHostPaths` resolves Content via env → `romfs:/Content/ContentHashes.json` probe → `/switch/StardewMAPI-nx/Content`; Baking uses `/switch/StardewMAPI-nx/Mods`. CLI: `build --nsp` defaults the patch content-root to `romfs:/Content`; `--content-root [ROOT]` / `--no-content-root` override; `doctor` checks `nsp-files`/`nsp-toolchain`/`nsp-hacbrewpack`/`nsp-keys`/`nsp-content`/`nsp-output`/`nsp-content-root`; NSP `--zip` uses stdlib `ZipFile` (`StardewMAPI-nx-<version>-nsp.zip`). RomFS stream fix (`4f53613`): `TitleContainer.OpenStream`/`OpenStreamNoException` accept devoptab/absolute paths (`romfs:/...`, `sdmc:/...`) via `MG.OpenRead`/`PlatformOpenStreamDirect`; compat DLL 768,512 B `daf83eba…`; host NSP with embedded Content + official Switch icon statically verified (`3dce0294…`). Still pending: final NSP/mods rebuild with the `/switch/StardewMAPI-nx/` paths + performance fixes, a real CLI-driven in-container NSP build, and hardware DBI install/launch test. Optional `.nsz`.

---

## 7. CLI surface

Implemented in `src/StardewMAPI.Nx.Cli` (AssemblyName `stardewmapi-nx`, .NET 11; wrappers `tools/stardewmapi-nx.sh` / `.ps1`).

| Command | Role | Status |
| --- | --- | --- |
| `doctor` | Probe .NET, Docker/WSL, pinned toolchain image, stage scripts, submodule, NeXium, native test NROs, mtp-tool, optional game path; NSP checks `nsp-files`, `nsp-toolchain`, `nsp-hacbrewpack`, `nsp-keys`, `nsp-content`, `nsp-output`, `nsp-content-root` (`--workdir`, `--keys`, `--content-dir`, `--output`). | Implemented |
| `game inspect` / `inspect` | Validate game directory via Core; version, file checks, mod manifest scan. | Implemented |
| `mods inspect` | Scan mod roots for `manifest.json` and counts. | Implemented |
| `mods validate` | Dependency graph, version mismatches, cycles, warnings; optional analysis. | Implemented |
| `analyze` | Static Mono.Cecil analysis with compatibility gates, bake decisions and recommendations; standalone `stardewmapi-nx-analyzer` (`analyze` or `scan`, `--report <path-or->`, `--format markdown/text/json`) writes the deterministic report (`stardewmapi-nx.analyzer-report/1`, exit 0 even on Fail/Warn). | Implemented (Analyzer 47 tests) |
| `plugin list` / `plugin probe` | Inspect/probe embedded Switch-Smapi plugin and inactive Atmosphere pieces. | Implemented |
| `plan` | Read-only build plan with plugin contributions, resolution and analysis summary. | Implemented |
| `build` | Real orchestrator (`prepare → patch → [bake] → aot → link → package [→ nsp]`) with stage logs, `build-manifest.json`, Docker wrapping of `aot`/`link`/`nsp`, ContentReaders auto-generation; dry-run stays read-only. `--nsp` appends `stage_nsp.sh` as stage 7 after `package` and defaults the patch content-root to `romfs:/Content`; `--content-root [ROOT]` / `--no-content-root` override (plan/build-manifest record `ContentRoot`; warnings for custom/disabled/not-romfs/not-recorded modes). NSP options `--keys`, `--content-dir`/`--no-content`, `--user-content`, `--link-dir`, `--title-id`, `--title`, `--author`, `--icon`, `--key-generation`, `--hacbrewpack`, `--hactool`, `--no-mod-data`; `--from-stage` accepts `nsp`. `--zip` creates the SD package zip and, for NSP, `StardewMAPI-nx-<version>-nsp.zip` via stdlib `ZipFile`. No SD/MTP copies. | Implemented (117 CLI tests; real in-container CLI NSP run pending) |
| `nsp` | Run only `scripts/stage_nsp.sh` on existing link outputs + Content; same NSP options plus `--zip`, `--dry-run`, `--json`; Docker-wrapped by default on Windows/macOS (`prod.keys` mounted read-only, output at `/nsp-out`). Standalone `nsp` warns when existing `patch.json` lacks `contentRoot.mode=romfs`. | Implemented (dry-run/fake-script/preflight tested; stage host e2e verified separately) |
| `version` / `help` | Version and usage. | Implemented |

### Helper CLIs and tools

- `stardewmapi-nx-baking`, `stardewmapi-nx-proxies`, `stardewmapi-nx-content-readers`, `stardewmapi-nx-native-stubs`, `StardewMAPI.Nx.GamePatcher.Cli` (incl. `patch-bcl`), `StardewMAPI.Nx.Patcher.Cli`, `stardewmapi-nx-analyzer` (gates + Markdown/text/JSON report), plus Packaging/SwitchAssets/Xnb CLIs.
- `StardewMAPI.nx.Builder` (Windows WPF GUI at `src/StardewMAPI.Nx.Gui`, backed by `StardewMAPI.Nx.Gui.Core`; 180 Core tests incl. 93 `LogClassifier` tests in `c19f680`) — single-window wrapper around `stardewmapi-nx build` with preflight/doctor, capability detection and live stage progress.
- `scripts/stage_*.sh` (stage contracts in [`scripts/README.md`](../scripts/README.md)), `scripts/build_hacbrewpack.sh`.
- `tools/mtp-tool` (Windows `IFileOperation` helper for prompt-free Switch MTP copy/delete, incl. recursive `delete-dir`) and CLI launch wrappers.

---

## 8. Constraints, risks and mitigations

| Risk / constraint | Impact | Current mitigation / state |
| --- | --- | --- |
| **No JIT/interpreter on Horizon** | Harmony runtime detours, `Reflection.Emit`, runtime codegen cannot work. | Offline IL rewriting; `SMAPI_NO_JIT`; `0Harmony` facade + `HarmonyPlanRegistry`; analyzer gates. |
| **Harmony coverage is incomplete** | Programmatic/dynamic patches, transpilers, instance patches, EH targets unsupported. | Attribute prefix/postfix/finalizer support with explicit skip/unsupported reports. Plan-contract M0 fixed (`Patcher apply --plan-out/--full-plan-out`, manifest UniqueID owners, nested `+`, deterministic; Patcher 34 / Baking 78 tests; `plan-contract-fixes.md`). Offline transpiler-host design delivered (`transpiler-harmony.md`); M1–M5 implementation pending. |
| **Mod content images (SkiaSharp)** | Mods loading PNG mod content (e.g. NPCMapLocations `assets/buildings.png`) previously failed because `libSkiaSharp` P/Invokes are stubbed. | Managed PNG decoder `StardewMAPI.Nx.ModContent` (312 tests; byte-identical to Skia 71/71) + GamePatcher `use-managed-mod-content-images` pass + `stage_bake` auto-stage/patch address the blocker on the host (AOT compile verified); Analyzer gate updated (`MOD_CONTENT_PNG_MANAGED_DECODER` Info, non-PNG `MOD_CONTENT_NON_PNG_IMAGE_UNSUPPORTED`), NPCMapLocations Green/Bakeable. Mods NRO booted in NeXium (`a3998b4`, `Loaded 1 mods`); hardware in-game UI/PNG decode pending. `SkiaSharp.dll` is excluded by default when the ModContent helper is staged; PNG only; TMXTile trimmed members remain a TMX-mod residual; 901 `libSkiaSharp` stubs remain otherwise. |
| **Reflection `XmlSerializer` on mono-nx** | .NET 9/10 BCL reflection writer/reader bugs crash saves/loads. | GamePatcher item overrides + `patch-bcl` (4 correctness edits writer + reader R1/R2/R3 + 7 metadata-cache perf edits serialization-cache, `eb12b2f`) fix save writing and loading and speed up the reflection serializer; desktop probe loads both real saves; hw4/current NROs boot in NeXium. **Hardware load/save round-trip and timing pending**; opt-in `compress-saves-zlib` writer merged (`deb9530`, ~90 KB saves) but default off and not hardware-validated; BCL metadata-cache perf patch (7 edits, `eb12b2f`) host-verified, with opt-in `--save-timing` for hardware measurements. |
| **AOT runtime hazards** | `Delegate.CreateDelegate` registries (TokenParser/GameStateQuery/Event/ItemQueryResolver), `MakeGenericMethod` in save reader, BmFont `XmlSerializer`, data-driven activation. | Inventory in `aot-runtime-hazards.md`; mitigation addendum keeps Harmony bridge types and patches Newtonsoft; delegate/reflection re-audit in `aot-delegate-sites.md` finds **no fix needed for the default single-player path** (5 registries, `StaticDelegateBuilder`, BmFont, 23 skipped generic wrappers all covered). Residual mod-path risks: trimmed `TMXTile` model members for TMX mods, latent generic API-proxy `MakeGenericMethod`, exotic Newtonsoft generics; multiplayer `NetRefTypes` generics unsupported. Save/load reader remains the active blocker. |
| **Link budget (`CALL26` ±128 MiB, loader caps)** | Large mod sets can fail to link or exceed NeXium's 256 MiB code region. | AOT method tables before `.rodata`; `--minimal-aot-inputs` + `--extra-library-trim`; later mods e2e set links an 81-module mods NRO at 266,351,552 B (`86b942dc…`, 2.53 MiB CALL26 headroom, `a3998b4`) with `SkiaSharp.dll` excluded by default when the ModContent helper is staged. LLD exploration done; further mods need trimming/budget work. |
| **Reflection/trampoline/trimming gaps** | Missing AOT code or metadata fails only at runtime; Debug ILLink assert with extras. | Trampoline pools raised; MVID/SHA-256 validation; `--disable-opt ipconstprop` workaround with extras; ILLink `--keep-metadata parametername` + SMAPI.Toolkit metadata roots + default `SkiaSharp.dll` exclusion (mods e2e); ContentReaders; keep-all descriptors for Harmony types. |
| **Display / VI scaling** | Wrong UI/world scale, broken window toggle, Fullscreen HD broken. | Design C v2 (`577949c`) merged and NeXium-verified (4-combo matrix: Windowed/Borderless/Fullscreen HD/Fullscreen Full HD, 60 Hz, 0 errors; `mg-smoke2` PASS): fixed 1920×1080 logical layout, 720p default physical output, Fullscreen HD fixed, Full HD selectable. Rebuild mgruntime libs + compat DLL and relink; hardware visual test + docked/undocked scaling still pending. |
| **Audio/rumble on Switch** | In-game silence; rumble inactive. | XACT FAudio fix + SDL2 period/core fix hardware-verified. `sdl2-rumble.patch` + `monogame-rumble.patch` fix handheld/No1 vibration handles, 2 handles, amplitude 0..1, 160/320 Hz, caps and lazy re-init; rebuilt `libmgruntime.a` 10,411,160 B (`79f6d7e2…`); NeXium `mg-smoke2` docked + handheld PASS (HID IPC cmd 203/0/206 rc=0). Real-controller feel/tuning pending. |
| **NSP packaging / content root** | Unsigned NSP needs CFW signature patches; the final `/switch/StardewMAPI-nx/` NSP is not yet rebuilt/tested on hardware. | Stage host-verified (hactool GOOD); CLI-wired (`nsp`, `build --nsp`, doctor checks incl. `nsp-content-root`, built-in NSP `--zip`, 117 CLI tests); content-root pass + `stage_patch.sh --content-root` + launcher mod-data mirror + `/switch/StardewMAPI-nx/Mods` alignment + RomFS `TitleContainer` devoptab fix (`4f53613`, compat DLL 768,512 B `daf83eba…`) landed; host NSP with official Switch icon statically verified (`3dce0294…`), mods NSP `109105a9…`. Pending: final NSP/mods rebuild with the new SD paths + performance fixes, real CLI-driven in-container NSP build, hardware DBI test. Keys are read-only and never stored. |
| **Emulator vs. hardware differences** | NeXium lacks NVK compute texture upload (textures invisible), 1.5 GiB heap, 256 MiB NRO loader cap, no real save-data/FS. | Treat NeXium as a fast boot/log dev loop; require hardware validation for visual, input, audio, saves and NSP milestones. |
| **Legal / redistribution** | Game assets, keys, dumps must not leak. | User-supplied inputs only; work/output dirs outside repo; `.gitignore`; third-party notices; NRO/NSP contain game content and are never release artifacts. |

---

## 9. Open work

See [README → Roadmap](../README.md#roadmap) and the [initial plan](plans/2026-12-19-initial-plan.md) for the live checklist. Highest-priority items:

1. **Real-hardware validation batch (current unified NRO `947e4463…`):** load the new plain-XML save and imported official save, re-save/reload (`ErrorLogs`/`launcher.log`); verify display Design C v2 across Windowed/Borderless/Fullscreen HD/Full HD (720p/1080p, live 1280↔1920 switch, `startup_preferences`) and docked/undocked VI scaling; verify rumble feel on handheld Joy-Cons/docked Pro Controller. Also: validate the opt-in zlib save writer (`--zlib-saves`) and measure save/load timing with the opt-in `--save-timing` pass (perf cache patch `eb12b2f` landed, host-verified).
2. **Rumble tuning:** confirm actuator feel on hardware; tune amplitude/frequency mapping if needed; verify undock/redock/controller swaps. GameCube ERM out of scope; SMAPI `Rumble` host hook unused by Stardew's direct `GamePad.SetVibration` path.
3. **On-device mods:** mods e2e landed (`a3998b4`): NPCMapLocations 3.5.2 mods NRO (266,351,552 B `86b942dc…`, 81 modules, 2.53 MiB CALL26 headroom) booted in NeXium (`Loaded 1 mods`, 60 Hz, 0 errors) and mods NSP `109105a9…`; validate in-game mod UI/PNG decoding and NSP on hardware, rebuild final artifacts after the SD-path migration, then a Harmony-using mod; keep the link budget in check; add a TMXTile preserve descriptor for TMX mods.
4. **NSP end-to-end:** content-root pass, launcher mirrors and RomFS `TitleContainer` fix (`4f53613`) landed; host NSP with official icon statically verified (`3dce0294…`). Remaining: final rebuild with the `/switch/StardewMAPI-nx/` paths + performance fixes, real CLI-driven in-container NSP build, DBI install/launch on hardware with SD Content removed. Optional `.nsz`.
5. **Transpilers / dynamic Harmony / EH targets:** M0 plan-contract fixes landed (`e25224f`: apply-derived plan, UniqueID owners, nested `+`, deterministic; Patcher 34 / Baking 78 tests); implement M1–M5 of `transpiler-harmony.md` (offline transpiler host with real Harmony 2.3.3, EH-aware injector, facade surface, dynamic site evaluator).
6. **GUI polish:** log view is left/top-aligned and status-colored via `LogClassifier` (`c19f680`; 93 classifier tests / 180 Gui.Core tests); verify the WPF app interactively on Windows (CI fixed with `EnableWindowsTargeting` + cross-platform path handling `d87f750`); optionally prefill `ContentRoot` with `romfs:/Content` for NSP / add a `--no-content-root` toggle, and enable Full mod AOT options once the CLI supports them.
7. **Remaining hardening:** delegate/reflection audit complete (`aot-delegate-sites.md`: no game IL/BCL fix for the default single-player path; mod-path `TMXTile`/generic-proxy/Newtonsoft and netcode generics remain documented residuals), system OSK, docked/VI scaling checks, release checkpoint/artifacts, Containerfile rebuild and final docs pass.

---

## 10. Related documents

- [README](../README.md) — overview, current status, build/run instructions, documentation index.
- [Initial plan](plans/2026-12-19-initial-plan.md) — phase checklist and bring-up log with hardware results.
- [System design](superpowers/specs/2026-12-19-stardewmapi-nx-design.md) — approved direction and constraints.
- [Third-party notices](../THIRD_PARTY_NOTICES.md) — component licenses, links, verification status.
- [Research notes](research/) — detailed evidence: [`vanilla-nro-bringup-v5.md`](research/vanilla-nro-bringup-v5.md), [`hw-defect-audio.md`](research/hw-defect-audio.md), [`hw-defect-ui-scaling.md`](research/hw-defect-ui-scaling.md), [`hw-defect-rumble.md`](research/hw-defect-rumble.md), [`xml-save-crash.md`](research/xml-save-crash.md), [`xml-load-crash.md`](research/xml-load-crash.md), [`switch-save-compat.md`](research/switch-save-compat.md), [`zlib-saves.md`](research/zlib-saves.md), [`save-load-performance.md`](research/save-load-performance.md), [`analyzer-gates.md`](research/analyzer-gates.md), [`mod-content-images.md`](research/mod-content-images.md), [`plan-contract-fixes.md`](research/plan-contract-fixes.md), [`transpiler-harmony.md`](research/transpiler-harmony.md), [`nsp-implementation.md`](research/nsp-implementation.md), [`nsp-romfs-stream-fix.md`](research/nsp-romfs-stream-fix.md), [`cli-build-pipeline.md`](research/cli-build-pipeline.md), [`mod-bake-stage.md`](research/mod-bake-stage.md), [`mods-link-budget.md`](research/mods-link-budget.md), [`aot-runtime-hazards.md`](research/aot-runtime-hazards.md), [`aot-delegate-sites.md`](research/aot-delegate-sites.md), [`native-launcher.md`](research/native-launcher.md), [`ci.md`](research/ci.md).
- [Build scripts README](../scripts/README.md) — stage contracts, options, manifests, exit codes.
- [WPF GUI README](../src/StardewMAPI.Nx.Gui/README.md) — builder app, preflight checks, build runner, settings.
