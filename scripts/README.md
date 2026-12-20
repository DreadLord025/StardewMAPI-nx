# StardewMAPI-nx build scripts

Bash scaffolding for the offline `prepare → patch → bake → aot → link → package` pipeline (plus `nsp` packaging of the linked runtime + Content into an installable homebrew NSP), plus PowerShell/bash wrappers for the .NET CLI in `tools/`.

**Design document:** [docs/research/toolchain-layout.md](../docs/research/toolchain-layout.md) — pins, stage contracts, work-directory layout, CLI integration and Windows/WSL/Docker notes.

> **No game files in this repository.** Game Content, assemblies, mods and the SD payload are copied only into an external work directory (default `~/.cache/stardewmapi-nx`). Scripts refuse a work/output directory inside the repo unless the matching `STARDEWMAPI_NX_ALLOW_*` override is set.

## Status

| Script | Status |
| --- | --- |
| `scripts/common.sh` | Helpers (`log`, `warn`, `die`, `require`, `sha256`, path/workdir helpers) |
| `scripts/stage_prepare.sh` | Implemented; validates args, copies Content/assemblies/mods/overlay, writes `prepare.json` |
| `scripts/stage_patch.sh` | v2: game IL patching via `StardewMAPI.Nx.GamePatcher.Cli` (`Stardew Valley.dll` + optional `Newtonsoft.Json.dll`), optional MonoGame 3.8.6.1 Native swap (`--monogame-dll`), mod Harmony patching via `StardewMAPI.Nx.Patcher.Cli` (only when mod DLLs exist), P/Invoke stub generation via `stardewmapi-nx-native-stubs`; exit 3 with build instructions when a required CLI DLL is missing |
| `scripts/stage_bake.sh` | Implemented (host-side, container-compatible): discovers prepared mods (`manifest.json` `EntryDll` + mod `*.dll`, skips content packs), runs `StardewMAPI.Nx.Patcher.Cli plan` → `patch-plan.json`/`patch-plan-full.json`, runs `Patcher apply` into `<bake>/patched-game` only when the plan has ≥1 supported non-dynamic patch (else passthrough copy), runs `stardewmapi-nx-baking generate` against the no-JIT `StardewModdingAPI.dll` (`--compile`, 3 proxies / `BakedMods.dll` on NPCMapLocations 3.5.2), collects `<bake>/aot-inputs/` (BakedMods, no-JIT SMAPI + dependency closure, 0Harmony facade, managed mod DLLs; `--minimal-aot-inputs` collects the minimal runtime set only), patches `aot-inputs/Newtonsoft.Json.dll` with GamePatcher `disable-newtonsoft-dynamic-delegates` by default (`--patch-newtonsoft` requires the GamePatcher CLI; `--no-patch-newtonsoft` skips it; report `newtonsoft-patch.json`, `bake.json.newtonsoftPatch`) and writes `bake.json` (`stardewmapi-nx.bake/1`); exit 3 when tools/CLIs/SMAPI/game inputs are missing |
| `scripts/stage_aot.sh` | Baseline mono-nx flow inside the toolchain image: ILLink trim → `mono-aot-cross` → header/manifest/RomFS; default trampoline pool `ntrampolines=65536` (`AOT_TRAMPOLINES`, `AOT_TRAMPOLINE_OPTIONS`); `--extra-assemblies-dir` / `AOT_EXTRA_DIRS` adds managed extra roots from `<bake>/aot-inputs` (dedupe by file name, native skipped, `inputs[].source=extra`, recorded in `inputFilter.extra`/`extraAssemblies`), adds `--disable-opt ipconstprop` only on extra runs (mono-nx SDK Debug ILLink assert workaround), AOT's extra modules after non-extra modules; `--extra-library-trim` / `AOT_EXTRA_LIBRARY_TRIM=1` trims SMAPI-core extras by reachability (`scripts/aot-trim/mod-extras-roots.xml`, which roots `EmbeddedEntry.Run` and keeps the reflection-only Harmony plan bridge types `HarmonyPlanRegistry`/`HarmonyPatchPlanEntry`/`HarmonyPatchKind`/`HarmonyPatchStatus`/`HarmonyRuntimePatchResult`, + `mod-extras-substitutions.xml` + `mod-extras-library.txt`) so the baked extras AOT fits the CALL26 `.text` budget and links with GNU ld; a `ContentReaders.dll` in the game managed dir is auto-selected as a game root; Stardew-specific descriptors/MVID checks/LLVM are TODO; exit 3 if SDK/devkitA64/dotnet are missing |
| `scripts/stage_link.sh` | Implemented: verifies devkitPro/SDK/AOT inputs (incl. AOT RomFS `icudt77l.dat`), stages RomFS, builds the `src/native` launcher (compile + static link with the AOT method-table script and checked-in BCL stubs + `nacptool`/`elf2nro`), auto-adds `<patch>/native-stubs/pinvoke_stubs.c` (and `-I`) when present, forwards hook env vars (`EXTRA_SOURCES`, `EXTRA_LDFLAGS`, `EXTRA_LIBS`, `MGRUNTIME_*`, `VULKAN_*`, ...), validates `NRO0` and writes `link-manifest.json`; validated end-to-end with `hello.dll` (NeXium boot) and the full vanilla Stardew 1.6.15 AOT set (225,352,060 B NRO, 0 undefined) |
| `scripts/stage_package.sh` | Implemented; assembles `sdcard/` (`switch/StardewMAPI-nx.nro`, `stardew/Content`, `stardew/mods-builtin.json`, mods, metadata), optional `--zip`. Baked-mod mode (`<bake>/bake.json` present): stages `stardew/smapi-internal/` from `<bake>/smapi-internal`, stages mod folders as data only (compiled `*.dll`/`*.pdb` stay in the AOT RomFS) and derives `mods-builtin.json` from `bake.json` |
| `scripts/stage_nsp.sh` | Implemented (unsigned homebrew NSP, needs sys-patch/sigpatches): `elf2nso` + `npdmtool` + `nacptool` + `hacbrewpack` + `hactool` verification; embeds link `romfs/` + Content (+ overlays, optional `smapi-internal/`/`Mods/` data) in the Program NCA RomFS; publishes `<out>/StardewMAPI-nx-<version>.nsp` + `nsp-manifest.json`; keys read-only (`--keys`/`STARDEWMAPI_NX_PROD_KEYS`, never copied or printed). Validated: 678,531,800 B NSP from bringup-v5 link + 3,561 Content files, hactool NPDM/IVFC GOOD |
| `scripts/build_hacbrewpack.sh` | Implemented: builds pinned hacBrewPack v3.05 (`745b16ec…`, tarball SHA-256 verified) into `<workdir>/toolchain/hacbrewpack` inside the toolchain image (host with Docker re-execs itself; `--source-dir` for offline builds) |
| `scripts/docker/Containerfile.toolchain` | Pinned devkitA64 20260219 + .NET SDK 11.0.101 + .NET SDK 9.0.102 + SHA-256-verified mono-nx SDK `rel-3` + hacbrewpack v3.05 (pinned commit/tarball, GPL-2.0) at `/opt/devkitpro/tools/bin/hacbrewpack` |
| `tools/stardewmapi-nx.sh`, `tools/stardewmapi-nx.ps1` | Launch the .NET 11 CLI (built `stardewmapi-nx.dll` or `dotnet run`), forwarding all arguments |

## Prerequisites

- Linux or WSL2 (recommended) with Docker or Podman; Docker Desktop on Windows works too.
- **.NET 11 SDK** (`11.0.101` per `global.json`) for the CLI and the Patcher / GamePatcher / NativeStubs CLIs (`src/StardewMAPI.Nx.{Patcher,GamePatcher,NativeStubs}/Cli` all target `net11.0`).
- **.NET 9 SDK** only for mono-nx ILLink (`illink.dll` targets `net9.0`); it is already installed inside the toolchain image.
- A legal desktop Stardew Valley install (`Stardew Valley.dll`, `MonoGame.Framework.dll`, `Content/`).
- Optional: a mods folder and/or a local Switch assets overlay (`assets/switch` or `--overlay`).

## Build the toolchain image

```sh
docker build --platform linux/amd64 \
  -f scripts/docker/Containerfile.toolchain \
  -t stardewmapi-nx-toolchain:20260219-rel3 scripts/docker
```

Pins (verified 2026-12-19; also readable in `common.sh` and the Containerfile):

- base image `docker.io/devkitpro/devkita64:20260219@sha256:1fc388c3a0d34bd2045a6dadcb1020e069d5f876a187fd705de14b4440c00282`
- mono-nx SDK `rel-3` `mono-nx-sdk-linux-x64.zip` SHA-256 `3248d136503e50af337b0ba373771d471fb48a85bf777b5010e570f47de2c098`
- .NET SDKs `11.0.101` (CLI/Patcher) and `9.0.102` (ILLink); installed at `/usr/local/dotnet`
- image env: `MONO_NX_SDK=/opt/mono-nx-sdk`, `DEVKITPRO=/opt/devkitpro`

`--platform linux/amd64` is required on arm64 hosts: the bundled `mono-aot-cross` is a Linux x86-64 binary. The base image and the derived image have no `ENTRYPOINT`; invoke stages as `/bin/bash /repo/scripts/stage_<name>.sh --workdir /workdir`.

## Quick start (WSL/Linux host, Docker for AOT/link)

```sh
REPO="$PWD"
WORKDIR="${XDG_CACHE_HOME:-$HOME/.cache}/stardewmapi-nx"
VERSION="$(git describe --tags --always --dirty 2>/dev/null || echo 0.0.0-dev)"

# 1. prepare (host)
bash scripts/stage_prepare.sh \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --overlay "$REPO/assets/switch" \
  --workdir "$WORKDIR" --version "$VERSION"

# 2. patch (host; build the CLIs first)
dotnet build src/StardewMAPI.Nx.GamePatcher/Cli/StardewMAPI.Nx.GamePatcher.Cli.csproj -c Release
dotnet build src/StardewMAPI.Nx.NativeStubs/Cli/StardewMAPI.Nx.NativeStubs.Cli.csproj -c Release
dotnet build src/StardewMAPI.Nx.Patcher/Cli/StardewMAPI.Nx.Patcher.Cli.csproj -c Release
bash scripts/stage_patch.sh --workdir "$WORKDIR" \
  --monogame-dll "/path/to/mgruntime/MonoGame.Framework.dll"

# 3. bake (host; needs the no-JIT SMAPI build + 0Harmony facade; NPCMapLocations is a pure SMAPI mod)
dotnet build src/StardewMAPI.Nx.Baking/Cli/StardewMAPI.Nx.Baking.Cli.csproj -c Release
dotnet build external/Switch-Smapi/upstream/SMAPI/src/0Harmony/0Harmony.csproj -c Release
bash scripts/stage_bake.sh --workdir "$WORKDIR" \
  --smapi-dll "$REPO/external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll" \
  --build-harmony --minimal-aot-inputs

# 4. aot (toolchain image; repo read-only, workdir rw; extras from stage_bake)
#    --extra-library-trim trims SMAPI-core extras by reachability so the extras
#    AOT fits the +/-128 MiB CALL26 .text budget (docs/research/mods-link-budget.md)
docker run --rm --platform linux/amd64 \
  -v "$REPO:/repo:ro" -v "$WORKDIR:/workdir" \
  -e STARDEWMAPI_NX_WORKDIR=/workdir \
  stardewmapi-nx-toolchain:20260219-rel3 \
  /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir \
    --extra-assemblies-dir /workdir/build/bake/aot-inputs --extra-library-trim

# 5. link (native launcher src/native; needs the stage_aot output)
docker run --rm --platform linux/amd64 \
  -v "$REPO:/repo:ro" -v "$WORKDIR:/workdir" \
  -e STARDEWMAPI_NX_WORKDIR=/workdir \
  stardewmapi-nx-toolchain:20260219-rel3 \
  /bin/bash /repo/scripts/stage_link.sh --workdir /workdir --version "$VERSION"

# 6. package (host; output is forced outside the repo by default)
bash scripts/stage_package.sh --workdir "$WORKDIR" --out-dir "$WORKDIR/out" --version "$VERSION" --zip

# 7. nsp (toolchain image; keys mounted read-only, output outside the repo).
#    Needs hacbrewpack at /opt/devkitpro/tools/bin/hacbrewpack (rebuilt image) or
#    in <workdir>/toolchain/hacbrewpack (scripts/build_hacbrewpack.sh).
#    hacbrewpack reads prod.keys in place: the file is never copied or printed.
docker run --rm --platform linux/amd64 \
  -v "$REPO:/repo:ro" -v "$WORKDIR:/workdir" -v "/path/to/keys-dir:/keys:ro" \
  -e STARDEWMAPI_NX_WORKDIR=/workdir \
  stardewmapi-nx-toolchain:20260219-rel3 \
  /bin/bash /repo/scripts/stage_nsp.sh --workdir /workdir --keys /keys/prod.keys
```

Or run the whole chain from the CLI (optionally generates `ContentReaders.dll`, logs every stage and writes `build-manifest.json`; see [docs/research/cli-build-pipeline.md](../docs/research/cli-build-pipeline.md)):

```sh
tools/stardewmapi-nx.sh build \
  --game-dir "/path/to/Stardew Valley" \
  --mods-dir "/path/to/Mods" \
  --monogame-dll native/monogame-compat/out/MonoGame.Framework.dll \
  --inputs-dir "$WORKDIR/link-inputs" \
  --workdir "$WORKDIR" --output "$WORKDIR/out" --version "$VERSION" --dry-run
```

Every script supports `-h`/`--help`. Use `--dry-run` on `stage_patch.sh`, `stage_bake.sh`, `stage_aot.sh`, `stage_link.sh` and `stage_nsp.sh` to print commands after preflight checks; `stage_bake.sh --version` prints the script version (with a value, `--version VER` records it in `bake.json`).

## Stage details

### `stage_prepare.sh`

```sh
scripts/stage_prepare.sh --game-dir PATH [--content-dir PATH] [--assemblies-dir PATH]
    [--mods-dir PATH] [--overlay PATH | --allow-missing-overlay]
    [--workdir PATH] [--version VER] [--clean]
```

- Validates `Content/` is non-empty and `Stardew Valley.dll` + `MonoGame.Framework.dll` exist (`STARDEWMAPI_NX_REQUIRED_ASSEMBLIES` overrides the comma-separated list).
- Copies Content, top-level `*.dll`/`*.json`/`*.exe`/`*.config`, mods and overlay into `<workdir>/build/prepare/`.
- Auto-uses `<game-dir>/Mods` when `--mods-dir` is omitted and that directory exists.
- Overlay default: `<repo>/assets/switch` (override with `--overlay` or `STARDEWMAPI_NX_OVERLAY_DIR`). Proposed overlay subdirs: `sdcard/`, `romfs/`, `content/`, `managed/`, `native/`.

### `stage_patch.sh`

```sh
scripts/stage_patch.sh --workdir PATH [options]
    [--patcher-dll PATH] [--gamepatcher-dll PATH] [--nativestubs-dll PATH]
    [--monogame-dll PATH] [--content-readers PATH] [--nativestubs-policy PATH] [--dotnet PATH]
    [--dry-run] [--clean]
```

Runs the three offline .NET CLIs over `<prepare>/game/managed`. Each CLI DLL is located in `src/StardewMAPI.Nx.{GamePatcher,NativeStubs,Patcher}/Cli/bin/{Release,Debug}/*/`, then `<workdir>/toolchain/{gamepatcher,native-stubs,patcher}/`, or via `--gamepatcher-dll`/`--patcher-dll`/`--nativestubs-dll` and `STARDEWMAPI_NX_{GAMEPATCHER,NATIVESTUBS,PATCHER}_DLL`. The NativeStubs CLI assembly is `stardewmapi-nx-native-stubs.dll` (project `StardewMAPI.Nx.NativeStubs.Cli.csproj`); the Patcher CLI is the mod Harmony patcher.

```text
dotnet StardewMAPI.Nx.GamePatcher.Cli.dll apply \
  --game-dir <prepare>/game/managed --output-dir <patch>/gamepatcher-output \
  --json <patch>/game-patch-report.json
dotnet stardewmapi-nx-native-stubs.dll generate \
  --game-dir <patch>/game/managed --output-dir <patch>/native-stubs [--policy <file>]
# only when mod DLLs are staged under <prepare>/mods:
dotnet StardewMAPI.Nx.Patcher.Cli.dll apply --mod <mod.dll ...> \
  --target-dir <patch>/game/managed --output-dir <patch>/patcher-output \
  --report <patch>/patch-application-report.json
```

- **Game IL patching** (`StardewMAPI.Nx.GamePatcher.Cli`, 10 passes, multi-assembly): patches `Stardew Valley.dll` and the optional `Newtonsoft.Json.dll` companion when present into `gamepatcher-output/`, then overlays them onto a copy of the prepared managed set at `patch/game/managed/` (unmodified assemblies are carried through unchanged). The directory report is `patch/game-patch-report.json`; stdout/stderr is `patch/gamepatcher.log`. A run that does not produce `gamepatcher-output/Stardew Valley.dll` fails the stage.
- **MonoGame swap** (optional): `--monogame-dll` / `STARDEWMAPI_NX_MONOGAME_DLL` copies a mgruntime-built MonoGame 3.8.6.1 Native `MonoGame.Framework.dll` over the desktop 3.8.0.1641 file in `patch/game/managed/`. When unset the desktop MonoGame is kept and a warning is logged (`monogame.mode: skipped`); `patch.json` records `monogame.mode` (`replaced`/`skipped`), source, original/installed bytes and SHA-256.
- **ContentReaders activation** (optional): `--content-readers` / `STARDEWMAPI_NX_CONTENT_READERS` passes a `ContentReaders.dll` (output of `stardewmapi-nx-content-readers`, see [`docs/research/content-readers.md`](../docs/research/content-readers.md)) to GamePatcher's `apply` command line (`--content-readers`), which enables the `register-baked-content-readers` pass (inserts `ContentReaderRegistration.Register()` into `StardewValley.Game1::.ctor` and adds the `ContentReaders` assembly reference), and copies the DLL into `patch/game/managed/ContentReaders.dll` so the AOT stage compiles it into the game NRO; `patch.json` records `contentReaders.mode` (`installed`/`skipped`), source, installed bytes and SHA-256. With `ContentReaders` registered, the XNB reader table resolves all 333 primary reader strings from the generated `AddTypeCreator` registrations instead of the reflection path, which removes the specific-trampoline consumption seen in bring-up v3.
- **Mod patching** (`StardewMAPI.Nx.Patcher.Cli`): invoked only when `<prepare>/mods` contains DLLs (`mode: patcher-cli`); it now targets the game-patched `patch/game/managed` set so Harmony patches layer on top of the game IL patches, and its outputs are overlaid after them. With no mod DLLs the mod patcher is skipped (`mode: passthrough-no-mods`, report/log unchanged) and any `<prepare>/overlay/managed` files are merged last.
- **Native stubs** (`stardewmapi-nx-native-stubs generate`): scans the final `patch/game/managed` and writes `patch/native-stubs/{pinvoke_stubs.c,pinvoke_stubs.h,pinvoke-report.json}` plus `patch/native-stubs.log`; `patch.json` records sizes/SHA-256 and `stubCount`/`stubLibraryCount`. When the MonoGame swap is active the script writes `patch/native-stubs-policy.json` (`realLibraries` = tool defaults + `mgruntime`) and passes it as `--policy`, so the 172 `mgruntime` P/Invokes of the mgruntime MonoGame stay un-stubbed and resolve against `libmgruntime.a` at link time. `--nativestubs-policy` / `STARDEWMAPI_NX_NATIVESTUBS_POLICY` overrides the policy file.
- **Outputs:** `patch/game/managed/` (plus `ContentReaders.dll` when `--content-readers` is set), `patch/gamepatcher-output/`, `patch/game-patch-report.json`, `patch/gamepatcher.log`, `patch/patcher-output/`, `patch/patch-application-report.json`, `patch/patcher.log` (mod patcher only), `patch/native-stubs/`, `patch/native-stubs.log`, `patch/native-stubs-policy.json` (MonoGame swap only), `patch/patch.json` (`schema: stardewmapi-nx.patch/2`; existing keys kept, adds `gamePatcherDll`, `nativeStubsDll`, `gamePatchedAssemblyCount`, `gamePatcherReport`, `gamePatcherLog`, `gamePatcherOutputs[]`, `monogame`, `contentReaders`, `stardewValleyDll`, `monogameDll`, `nativeStubs` with policy/hashes/counts, plus the existing `mode`/`patcherDll`/`modDllCount`/`patchedTargetOutputs`/`managedDllCount`/`patcherReport`/`patcherLog`/`managedDir`/`overlayManagedMerged`/`notes`).
- **Exit codes:** `0` success (or `--dry-run`), `1` runtime/user error or a CLI failure, `3` a required Patcher, GamePatcher or NativeStubs CLI DLL is missing (build hints are printed). Native stubs are required rather than optional because the generated stubs are a link-time precondition for the AOT objects.
- Validated on the vanilla desktop game 1.6.15.24356: `Stardew Valley.dll` 9/9 main passes applied (output SHA-256 `98340d0f…a6e`, 5,390,848 B), Newtonsoft slot skipped (absent), MonoGame swapped 2,183,168 B → 762,368 B (`0883d1a2…2b95`), 2,963 stubs from 11 libraries (176 real-library symbols = 172 `mgruntime` + 4 game-side). See [docs/research/vanilla-nro-bringup.md](../docs/research/vanilla-nro-bringup.md).

### `stage_bake.sh`

```sh
scripts/stage_bake.sh --workdir PATH [options]
    [--prepare-dir PATH] [--patch-dir PATH] [--mods-dir PATH] [--game-dir PATH]
    [--smapi-dir PATH | --smapi-dll PATH] [--monogame-dll PATH] [--patch-plan PATH]
    [--output-dir PATH] [--baking-cli PATH] [--patcher-cli PATH] [--gamepatcher-dll PATH]
    [--harmony-dll PATH] [--patch-newtonsoft | --no-patch-newtonsoft]
    [--build-harmony] [--no-compile] [--minimal-aot-inputs] [--dotnet PATH] [--dry-run] [--clean]
    [--version[=VERSION]] [-h | --help]
```

Host-side stage (also runs in the toolchain image) that bakes the prepared mods into a managed catalog and collects the extra managed assemblies for the AOT stage: `patch → bake → aot`. All inputs/outputs live under `<workdir>/build/` (override with `--prepare-dir`, `--patch-dir`, `--output-dir`; default `<workdir>/build/bake`), outside the repo. Requires `python3`, the .NET 11 SDK (`dotnet`), the built Baking and Patcher CLIs, the no-JIT SMAPI build and (when needed) the AOT-safe `0Harmony` facade.

- **Defaults and discovery.** `--mods-dir` defaults to `<prepare>/mods`. Every `manifest.json` is parsed: assembly mods contribute their `EntryDll` plus any other `*.dll` under non-content-pack mod folders; content packs contribute no DLLs (their folders are skipped). `--game-dir` defaults to `<patch>/game/managed` when present, else `<prepare>/game/managed`; it must contain `Stardew Valley.dll` and is only read (the patcher's outputs go to `<bake>/patched-game`). `--smapi-dll`/`--smapi-dir` (env `STARDEWMAPI_NX_SMAPI_DLL`/`STARDEWMAPI_NX_SMAPI_DIR`, default repo `external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll`) must contain `StardewModdingAPI.dll` (verified to expose `StardewModdingAPI.Hosting.IBakedModCatalog`/`EmbeddedEntry`, i.e. the `-p:SMAPI_NO_JIT=true` build) plus siblings `SMAPI.Toolkit.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`, `Newtonsoft.Json.dll`. `--monogame-dll` (env `STARDEWMAPI_NX_BAKE_MONOGAME_DLL`, then `STARDEWMAPI_NX_MONOGAME_DLL`) overrides the MonoGame reference (e.g. `native/monogame-compat/out/MonoGame.Framework.dll`); by default the game directory's patched `MonoGame.Framework.dll` is used.
- **Steps.** (a) discover mod DLLs; (b) run `StardewMAPI.Nx.Patcher.Cli plan <mod dlls> --json <bake>/patch-plan.json --full-json <bake>/patch-plan-full.json` (or use a provided `--patch-plan`, or write an empty plan when there are no mod DLLs); (c) when the plan has ≥1 supported non-dynamic attribute patch (`kind` prefix/postfix/finalizer and `status` != unsupported), copy the game managed set to `<bake>/patched-game/` and run `StardewMAPI.Nx.Patcher.Cli apply --mod <mod dlls> --target-dir <game-dir> --output-dir <bake>/patched-game --report <bake>/patch-application-report.json`; otherwise `<bake>/patched-game/` is a passthrough copy and Patcher apply is not run (NPCMapLocations has 0 patches → passthrough); (d) run `stardewmapi-nx-baking generate --mods <mods-dir> --output <bake>/catalog --smapi-dll <no-JIT StardewModdingAPI.dll> --game-dir <aotGameDir> [--monogame-dll <dll>] --patch-plan <bake>/patch-plan.json --compile --json <bake>/baking-result.json` (`--no-compile` omits `--compile` and therefore `BakedMods.dll`); (e) copy the extra managed AOT inputs into `<bake>/aot-inputs/`: `BakedMods.dll`, the no-JIT SMAPI core (`StardewModdingAPI.dll`, `SMAPI.Toolkit.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`, `Newtonsoft.Json.dll`), its non-game runtime dependency closure from the SMAPI bin folder (`Mono.Cecil.dll`, `Mono.Cecil.Pdb.dll`, `Pathoschild.Http.Client.dll`, `TMXTile.dll`, `Markdig.dll`, `System.Net.Http.Formatting.dll`, `Newtonsoft.Json.Bson.dll`), `0Harmony.dll` (facade discovery: `--harmony-dll`/`STARDEWMAPI_NX_HARMONY_DLL`, `<smapi-dir>/0Harmony.dll`, repo `external/Switch-Smapi/upstream/SMAPI/src/0Harmony/bin/Release/0Harmony.dll`; `--build-harmony` runs `dotnet build .../0Harmony.csproj -c Release`; missing facade warns, or fails exit 3 when a mod DLL references `0Harmony`/`HarmonyLib`) and every mod DLL. Duplicates are deduped by file name (earlier role wins; SMAPI's `Newtonsoft.Json.dll`/facade beat mod copies), game-assembly duplicates are skipped, native mod DLLs are skipped by a PE CLI-header check; (f) patch `<bake>/aot-inputs/Newtonsoft.Json.dll` with `StardewMAPI.Nx.GamePatcher.Cli apply --game-dir <bake>/aot-inputs/Newtonsoft.Json.dll --output-dir <bake>/.stage_bake-newtonsoft-out --pass disable-newtonsoft-dynamic-delegates --json <bake>/newtonsoft-patch.json` (default on when the GamePatcher CLI is found via `--gamepatcher-dll`/`STARDEWMAPI_NX_GAMEPATCHER_DLL`/repo `src/StardewMAPI.Nx.GamePatcher/Cli/bin/Release/...`; `--patch-newtonsoft` makes a missing CLI exit 3, `--no-patch-newtonsoft` disables, a missing CLI otherwise warns and records `mode: "skipped"`). The patched DLL is copied over the staged file only after the report shows the pass `Applied` (or `Skipped` for an already-patched input), `output.verified: true` and a matching output SHA-256; the `aotInputs` file entry's bytes/SHA-256 are updated to the patched copy and `newtonsoft-patch.json`/`.log` are kept. The no-JIT SMAPI/Newtonsoft path therefore no longer depends on `RuntimeFeature.IsDynamicCodeCompiled` (see `docs/research/aot-runtime-hazards.md` mitigation addendum).
- **Minimal AOT inputs (`--minimal-aot-inputs`).** Collects only the minimal runtime set into `<bake>/aot-inputs/`: `BakedMods.dll`, the no-JIT SMAPI core (`StardewModdingAPI.dll`, `SMAPI.Toolkit.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`, `Newtonsoft.Json.dll`), `TMXTile.dll` (required by `SCore`'s TMX format registration), `0Harmony.dll` (when found/built) and the mod DLLs. The other optional SMAPI dependencies (`Mono.Cecil.dll`, `Mono.Cecil.Pdb.dll`, `Pathoschild.Http.Client.dll`, `Markdig.dll`, `System.Net.Http.Formatting.dll`, `Newtonsoft.Json.Bson.dll`) are logged as excluded and not copied; pair with `stage_aot.sh --extra-library-trim`. Verified on NPCMapLocations 3.5.2: 8 inputs / 2,246,056 B (unpatched Newtonsoft), `BakedMods.dll` 26,624 B (bootstrap Exe), `aotInputs.mode: "minimal"`, `excludedOptional` lists the 6 DLLs. With the default Newtonsoft patch the staged copy is 708,096 B SHA-256 `84608be2…7ae1` (from stock 723,368 B `a28c251d…e05b`), 8 inputs / 2,231,808 B, and `newtonsoftPatch` records `mode: "applied"`, `status: "Applied"`, `verified: true`. The default remains the full dependency closure.
- **Outputs** under `<bake>/`: `patch-plan.json`, `patch-plan-full.json` (when generated), `patcher-plan.log`, `patched-game/` (always a complete managed set), `patch-application-report.json` + `patcher-apply.log` (only when apply ran), `harmony-build.log` (`--build-harmony`), `newtonsoft-patch.json` + `newtonsoft-patch.log` (when the Newtonsoft patch ran), `catalog/` (`BakedModCatalog.g.cs`, `GeneratedApiProxies.g.cs`, `api-proxies.json`, `BakedMods.csproj`, `baked-catalog.json`, `bin/Release/net8.0/BakedMods.dll`), `baking-result.json`, `baking.log`, `mods.json`, `aot-inputs/*.dll`, `bake.json`.
- **Manifest (`stardewmapi-nx.bake/1`).** `schema`, `status`, `generatedAt`, `version`, `paths`, `tools` (dotnet/CLIs including `gamePatcherCli`/SMAPI/MonoGame), `mods[]` (discovery + baked fields: `uniqueId`, `name`, `version`, `directory`, `hostDirectory`, `entryType`, `entryDll`, hashes, `dlls[]`), `modCount`/`assemblyModCount`/`contentPackCount`/`modDllCount`, `patcherPlan` (source/path/counts: `attributePatchCount`, `appliedCount`, `skippedCount`, `unsupportedCount`, `supportedNonDynamicCount`, `transpilerCount`, `dynamicCallCount`), `patchApplication` (mode `applied`/`passthrough`, reason, ran, report/log, applied/skipped/unsupported/dynamicCalls, `targetAssembliesWritten`, `patchedGameDiffers`), `baking` (mode, cli, log, result file, success, catalog files, assembly bytes/SHA-256, mod counts, `proxies` {interfaces, requests, sourceHash}, compile, filesWritten, diagnostics), `newtonsoftPatch` (`pass`, `mode` (`applied`/`already-patched`/`disabled`/`skipped`), `status`, `reason`, `gamePatcherCli`, `inputSha256`, `outputSha256`, `outputBytes`, `verified`, `report`, `log`), `aotInputs` (`dir`, `mode` (`full`/`minimal`), `count`, `totalBytes`, `files[]` with name/role/sourceKind/source/bytes/sha256, `skipped` {duplicates, gameDuplicates, nonManaged}, `missing`, `excludedOptional`, `harmony` {found, built, source}), `gameDir` (resolved input), **`aotGameDir`** (downstream AOT directory: `<bake>/patched-game` when mod patches changed a game assembly, otherwise `gameDir`), `patchedGame` summary, `files[]` (every output file with bytes + SHA-256 except `aot-inputs/` and `patched-game/`, which are listed/summarized separately) and `notes`. JSON is written via `python3` and validated before/after rename.
- **Exit codes:** `0` success / `--dry-run` / `--version` / `--help`; `1` invalid input, malformed JSON or a Patcher/baking/GamePatcher CLI failure (the CLI exit code is propagated); `3` missing dotnet/python3, Baking/Patcher CLI, GamePatcher CLI for an explicit `--patch-newtonsoft`, no-JIT SMAPI (or siblings), explicit MonoGame/harmony/plan file, or prepare/mods/game directories.
- **Validated on NPCMapLocations 3.5.2 (2026-12-20, temp workdir).** 1 assembly mod / 1 DLL; Patcher plan 0 patches / 0 dynamic calls → passthrough copy of 243 game DLLs (0 differing); baking 3 proxies / 3 requests, `BakedMods.dll` 17,920 B SHA-256 `999eefb1…29dd` (0 warnings/0 errors); 14 AOT inputs / 3,517,200 B (BakedMods, SMAPI + 7 dependency DLLs, `0Harmony.dll` 74,752 B, `NPCMapLocations.dll` 161,792 B SHA-256 `5198a381…b5cb`); `--no-compile` + provided plan → 13 inputs without `BakedMods.dll`; provided 1-patch plan exercised the Patcher apply path (0 applied targets, `mode: applied`, `aotGameDir` unchanged); dry-run wrote nothing; missing Baking CLI exit 3. The next stage is `stage_aot.sh --extra-assemblies-dir <bake>/aot-inputs` (plus `--game-dir <aotGameDir>` if `patchedGameDiffers`). **Newtonsoft patch (2026-12-20 follow-up):** `--game-dir <bringup-v5 10-pass patch/game/managed with ContentReaders.dll>` + `--minimal-aot-inputs --clean` → 8 inputs / 2,231,808 B, `newtonsoftPatch` `mode: "applied"`, `status: "Applied"`, `verified: true`, `inputSha256 a28c251d…e05b` → `outputSha256 84608be2…7ae1` (708,096 B, 5 edits), `aotInputs.files[Newtonsoft.Json.dll].sha256` updated, `newtonsoft-patch.json`/`.log` written, `BakedMods.dll` 27,648 B `adb16cc1…0715`; the patched copy loaded with the trimmed SMAPI + 0Harmony facade in a desktop .NET probe (plan JSON `LoadFromJson` 2 entries, `CheckRuntimePatch` AlreadyApplied/Skipped/NotPlanned, facade reflection fallback outcomes 0/1/3, `JsonConvert` round-trip). `--no-patch-newtonsoft` and missing-CLI skip paths exercised in dry-run/script logic. See [docs/research/mod-bake-stage.md](../docs/research/mod-bake-stage.md) and the mitigation addendum in [docs/research/aot-runtime-hazards.md](../docs/research/aot-runtime-hazards.md).

### `stage_aot.sh`

```sh
# inside toolchain image: raw game folder (mounted read-only) or patched managed dir
/repo/scripts/stage_aot.sh --workdir /workdir --game-dir /game [--dry-run]
/repo/scripts/stage_aot.sh --workdir /workdir [--assemblies-dir PATH] [--aot-dir PATH]
    [--assemblies NAME,...] [--exclude NAME,...] [--dry-run]
/repo/scripts/stage_aot.sh --workdir /workdir \
    --extra-assemblies-dir /workdir/build/bake/aot-inputs [--extra-assemblies-dir PATH ...] \
    [--extra-library-trim]
/repo/scripts/stage_aot.sh --workdir /workdir [--gamepatcher-dll PATH] [--bcl-patch | --no-bcl-patch] [--dry-run]
```

Environment: `MONO_NX_SDK` (default `<workdir>/toolchain/mono-nx-sdk`, then `/opt/mono-nx-sdk`), `GAME_DIR` (raw game folder source), `GAME_ASSEMBLIES` (default `<patch>/game/managed`), `AOT_ASSEMBLIES`, `AOT_EXCLUDE`, `AOT_EXTRA_DIRS` (comma-separated extra managed DLL directories, same as repeated `--extra-assemblies-dir`), `AOT_EXTRA_LIBRARY_TRIM=1` (same as `--extra-library-trim`), `AOT_BCL_PATCH` (`1` = `--bcl-patch`, `0` = `--no-bcl-patch`, unset = auto), `STARDEWMAPI_NX_GAMEPATCHER_DLL` (same as `--gamepatcher-dll`), `AOT_FLAGS` (default `full,static,direct-icalls,direct-pinvoke`), `AOT_TRAMPOLINES` (type 0 pool size → `ntrampolines=<N>`; default `65536`; set empty to omit it and use mono's 4096 default), `AOT_TRAMPOLINE_OPTIONS` (extra comma-separated pool sizes, e.g. `nrgctx-trampolines=8192,nimt-trampolines=1024`), `AOT_TOOL_PREFIX` (`aarch64-none-elf-`), `MONO_AOT_CROSS`, `DOTNET`.

- **Input source and filtering.** `--game-dir PATH` (or `GAME_DIR`) points at the desktop game folder; `--assemblies-dir PATH` (or `GAME_ASSEMBLIES`, default `<patch>/game/managed`) points at a prepared/patched folder. Precedence: `--game-dir` > `--assemblies-dir` > `GAME_DIR` > `GAME_ASSEMBLIES` > `<patch>/game/managed` (`--game-dir` and `--assemblies-dir` together is an error). Unless explicit roots are given, top-level `*.dll` files are auto-filtered with an embedded `python3` PE/metadata inspector:
  - a DLL is kept only when its PE optional-header data directory 14 (CLI header) is non-zero; native DLLs (e.g. `GalaxyCSharpGlue.dll`, `SDL2.dll`, `steam_api64.dll`) are skipped as non-managed;
  - files whose name exists in the mono-nx SDK CoreLib dir or `net9.0-libnx` framework dir are .NET BCL/runtime assemblies (all 165 managed .NET 6 runtime DLLs in the desktop game folder) and are skipped; a known-runtime fallback list (`mscorlib`, `netstandard`, `WindowsBase`, `System.*`, `Microsoft.CSharp`, `Microsoft.VisualBasic*`, `Microsoft.Win32.*`, `api-ms-win-*`, `hostfxr`, `hostpolicy`, `coreclr`, `clrjit`, `mscordaccore*`, `msquic`, `ucrtbase`, …) catches the rest. Third-party game libraries under those prefixes (`System.Data.HashFunction.*`, `Microsoft.Extensions.*`) are kept because they are not in the SDK BCL and the game references them;
  - `CPExtBmFont.dll` is excluded by default with a warning (`MonoGame.Framework.Content.Pipeline` is a Content Pipeline build-time assembly not shipped with the game);
  - `AOT_EXCLUDE`/`--exclude` adds user exclusions.
  The selected managed DLLs are copied (SHA-256 verified) to `<aot-dir>/inputs/`; raw `.NET 6` runtime DLLs are never staged, so ILLink `-d` and `mono-aot-cross --path` resolve the SDK CoreLib/net9.0 BCL. Explicit `--assemblies`/`AOT_ASSEMBLIES` names bypass the automatic filter (non-managed DLLs are still rejected with a clear error; `--exclude` still applies). Full skip lists go to `logs/input-filter.log`, `input-filter.tsv` and `aot-manifest.json`.
- **Extra assembly roots (`--extra-assemblies-dir`, repeatable; `AOT_EXTRA_DIRS`).** Each directory's top-level `*.dll` files are scanned with the same PE/CLI inspector; managed DLLs are appended to the roots (after the game roots), deduped by file name against game roots and earlier extras (game roots win, case-insensitive), user `--exclude` still applies, native DLLs are skipped and recorded as `extraNonManaged`/`extraDuplicate`. Extras are staged into `inputs/`, passed to ILLink as `-a` roots (with the extras directory already reachable through `-d inputs`), and recorded in `input-filter.tsv` as `extra`; the manifest lists them in `inputFilter.extra`, `inputFilter.extraAssemblies` (`dirs`, `count`, `names`, `sources`), `inputFilter.skipped.extraNonManaged`/`extraDuplicate`, `trimRoots[].source: "extra"` and `inputs[].source: "extra"` (game inputs keep `source: "game-input"`). `inputFilter.selected`/`selectedCount` are the total ILLink roots (game + extra); `selectedCount` without extras is unchanged.
  - **Extra library trim (`--extra-library-trim`; `AOT_EXTRA_LIBRARY_TRIM=1`).** Replaces the "root every extra" behaviour for the SMAPI runtime: extra DLLs listed in `scripts/aot-trim/mod-extras-library.txt` (`StardewModdingAPI.dll`, `SMAPI.Toolkit.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`, `Newtonsoft.Json.dll`, `TMXTile.dll`, `0Harmony.dll` and the optional SMAPI dependencies) are staged into `inputs/` (resolvable via `-d inputs`, still AOT-compiled when they survive trimming) but are **not** passed to ILLink as `-a` roots; only the remaining extras (`BakedMods.dll`, mod DLLs) stay `-a` roots. ILLink additionally gets `-x scripts/aot-trim/mod-extras-roots.xml` (roots `StardewModdingAPI.Hosting.EmbeddedEntry.Run` and keeps `preserve="all"` the reflection-only Harmony plan bridge types `StardewModdingAPI.Hosting.HarmonyPlanRegistry`, `HarmonyPatchPlanEntry`, `HarmonyPatchKind`, `HarmonyPatchStatus`, `HarmonyRuntimePatchResult` used by the 0Harmony facade via `Type.GetType`/`GetMethods`/`GetProperty` and by Newtonsoft `List<HarmonyPatchPlanEntry>` deserialization) and `--substitutions scripts/aot-trim/mod-extras-substitutions.xml` (stubs Newtonsoft.Json's `DataSetConverter`/`DataTableConverter`/`XmlNodeConverter` and `DynamicUtils/BinderWrapper.Init`, so `System.Data.Common`, `System.Private.Xml.Linq`, `Microsoft.CSharp`, `System.Net.Quic` and most of `System.ComponentModel.TypeConverter`/`System.Net.Http` are unreachable). Unreachable SMAPI subsystems (offline rewriters/Mono.Cecil, update checks/Pathoschild.Http.Client + Markdig, HTTP/3) and unreferenced optional deps (e.g. `0Harmony.dll` when no mod uses Harmony; a mod root referencing `0Harmony`/`HarmonyLib` keeps the facade) drop out of the trimmed/AOT output. Game roots from `--game-dir`/`--assemblies-dir` are selected before the extras and are unaffected: a `ContentReaders.dll` placed in `<patch>/game/managed` by `stage_patch.sh --content-readers` is auto-selected as a 15th game root and AOT-compiled. Requires ≥1 extra directory and `StardewModdingAPI.dll` among the extras (warns/no-op without extras; exit 1 without SMAPI). Manifest: `illink.descriptors` adds `mod-extras-roots.xml`, `illink.substitutions` `["mod-extras-substitutions.xml"]`, `illink.extraLibraryTrim: true`, `inputFilter.extraAssemblies.roots`/`library`, `trimRoots[].root`, and a note. Default (option off) behaviour is unchanged.
- **BCL patch (`--gamepatcher-dll PATH`; `STARDEWMAPI_NX_GAMEPATCHER_DLL`; `--bcl-patch`/`--no-bcl-patch`; `AOT_BCL_PATCH=1/0`).** Before ILLink the stage patches the SDK's .NET 9 `System.Private.Xml.dll` (`<sdk>/dotnet_runtime/artifacts/bin/runtime/net9.0-libnx-Debug-arm64/System.Private.Xml.dll`) with `dotnet <StardewMAPI.Nx.GamePatcher.Cli.dll> patch-bcl --input <sdk dll> --output <aot-dir>/bcl/System.Private.Xml.dll`: writer `ReflectionXmlSerializationWriter.WriteStructMethod` drops `BindingFlags.DeclaredOnly` on the `ShouldSerialize{Name}` lookups (62 → 60) and reader `ReflectionXmlSerializationReader.AddObjectsIntoTargetCollection` uses a new `ResolveAddMethod(Type, List<object>)` helper instead of `targetCollectionType.GetMethod("Add")`. This fixes the Stardew 1.6 save writer NRE (`Item.ShouldSerializeparentSheetIndex`) and reader `AmbiguousMatchException` (`NetDictionary`-derived members) under reflection-only `XmlSerializer`; see [docs/research/xml-save-crash.md](../docs/research/xml-save-crash.md). The CLI is resolved from `--gamepatcher-dll` → `STARDEWMAPI_NX_GAMEPATCHER_DLL` → `<repo>/src/StardewMAPI.Nx.GamePatcher/Cli/bin/Release/net11.0/StardewMAPI.Nx.GamePatcher.Cli.dll` (inside the container `/repo/src/...` when the repo is mounted at `/repo`). Mode: default **auto** patches when the CLI (and SDK DLL) are found, otherwise warns and records `status: "skipped"` (hello/framework smoke runs without GamePatcher keep working and `--no-bcl-patch` skips explicitly); `--bcl-patch`/`AOT_BCL_PATCH=1` requires the patch and exits **3** when the CLI or SDK target is missing (an explicit `--gamepatcher-dll`/env path that does not exist also exits 3 in auto mode); a `patch-bcl` failure, a missing output or an unrecognized report exits **1**; the CLI is verified before installing. The SDK DLL is backed up to `<aot-dir>/bcl/System.Private.Xml.sdk-orig.dll`, the patched output is installed over the SDK file used by ILLink (`-d <SDK framework dir>`), the installed SHA-256 is checked, and the original is restored by an `EXIT` trap when the stage finishes (so a custom `--sdk` directory must be writable; Docker runs are ephemeral). An SDK whose `System.Private.Xml.dll` already contains the fix reports `AlreadyPatched` and is left untouched. Logs: `BCL patch CLI: ...`, `BCL patch: running ...`, `BCL patch applied: <sdk dll> (<original sha> -> <patched sha>; backup ...)`, `BCL patch already present ...`, `BCL patch: restored original SDK ...`, or `BCL patch: skipped (...)`; the CLI output is kept in `logs/bcl-patch.log`. `--dry-run` validates the CLI (exits 3 if required and missing) and prints the planned `patch-bcl` command or the skip reason without touching the SDK. Manifest: `bclPatch` object `{ status: "applied"|"already-patched"|"skipped", cli, cliSha256, originalSha256, patchedSha256, reason }` (`null`s when not applicable); `inputs[System.Private.Xml.dll].rawSha256` records the patched SDK SHA-256 that was fed to ILLink and a note summarizes the outcome.
- **Flags and trampoline pools.** Default base flags `full,static,direct-icalls,direct-pinvoke` (no `interp`). `AOT_FLAGS` overrides; `interp` without `full` is rejected (mono-aot-cross silently emits a 0/0 empty stub), and `direct-icalls`/`direct-pinvoke` without `static` is rejected. `mono-aot-cross` trampoline pool options (`ntrampolines=`, `nrgctx-trampolines=`, `nimt-trampolines=`, `ngsharedvt-trampolines=`, `nftnptr-arg-trampolines=`, `nrgctx-fetch-trampolines=`, `nunbox-arbitrary-trampolines=`) are validated up front (positive integer `1..1048576`, known pool name; exit 1 on bad values — `mono-aot-cross` parses them with `atoi()` and would silently use 0). The specific pool defaults to `ntrampolines=65536` via `AOT_TRAMPOLINES` (the Stardew reflection XNB content load exhausts mono's 4096 after 8 Data XNBs; `AOT_TRAMPOLINES=` explicitly disables the automatic option); `AOT_TRAMPOLINE_OPTIONS` and inline tokens in `AOT_FLAGS` set/override the other pools. The default can be overridden by any explicit source; two explicit sources with different values for the same pool fail with exit 1. Pool options are appended once, in canonical order, after the non-trampoline base flags: `--aot=$EFFECTIVE_FLAGS,outfile=...,tool-prefix=...` (default effective string: `full,static,direct-icalls,direct-pinvoke,ntrampolines=65536`). Logs print `AOT flags`, `AOT trampoline pools (--aot): <pool> [<source>]` and `AOT flags effective`. When extra roots are present, ILLink also runs with `--disable-opt ipconstprop` (logged as `ILLink extra args`, recorded in `illink.extraArgs` and `notes`): the mono-nx SDK's Debug ILLink 9.0.0 aborts with `Debug.Fail("Invalid IL or a bug in the scanner")` at `MethodBodyScanner.Scan`'s ret stack check on valid IL in SMAPI/SMAPI.Toolkit/System.Net.Http.Formatting after `ipconstprop` rewrites; disabling that optimization avoids the Debug-only assert without changing link semantics. Runs without extras keep the default ILLink options.
- **AOT flow.** Runs ILLink with the SDK's `illink.dll`, both ILLink XML files, `--trim-mode link` and `System.Resources.UseSystemResourceKeys=true`; records warning totals and counts per IL code in the manifest. Then runs `mono-aot-cross` for every trimmed DLL, **CoreLib first**, in a deterministic order: CoreLib, then non-extra (game/framework) trimmed modules sorted C-locale, then extra trimmed modules sorted C-locale (without extras this is the previous CoreLib + C-locale sort), with `--path=<trimmed> --path=<SDK CoreLib dir> --path=<SDK net9.0 framework dir> --aot=$EFFECTIVE_FLAGS,outfile=<pending>,tool-prefix=aarch64-none-elf-` (one `--path=` per directory; the SDK CoreLib/framework dirs are also located with `find` fallbacks under `$MONO_NX_SDK`). Each log's `Compiled: X/Y` line is parsed (`skipped = Y - X`); an assembly with IL bodies (non-zero MethodDef RVA) that reports 0 compiled methods fails the stage (catches the empty-object trap). `.pending` → `.o`; `.text` size is read with `aarch64-none-elf-size`.
- **MVID/SHA-256 binding.** The manifest records raw, trimmed and RomFS sizes, SHA-256 and MVID (parsed from the PE CLI header → `BSJB` metadata root → `#GUID` stream) for every input. After copying trimmed DLLs to `romfs/`, every DLL's SHA-256 and MVID are compared with the AOT-compiled trimmed copy; mismatches fail, missing MVIDs warn and fall back to SHA-256.
- **Outputs** under `<workdir>/build/aot/`: `inputs/`, `trimmed/`, `obj/*.o`, `romfs/` (trimmed DLLs + `icudt77l.dat`), `mono_aot_modules.h` (`STATIC_MONO_SYM(...)` lines with CoreLib first), `aot-modules.txt` (unique `mono_aot_module_*_info` symbols, CoreLib first), `aot-modules.tsv`, `aot-inputs.tsv`, `input-filter.tsv`, `logs/` (`illink.log`, `illink-warnings.tsv`, `input-filter.log`, per-module `*.log`/`*.symbols`), `aot-manifest.json`.
- **Manifest (`stardewmapi-nx.aot/1`).** Existing keys `schema`, `status`, `generatedAt`, `sdk`, `gameAssemblies`, `aotFlags`, `toolPrefix`, `trimRoots`, `modules`, `symbols`, `header`, `romfs`, `icuData`, `notes` are kept, plus `inputMode`, `inputsDir`, `flags`, `tools` (mono-aot-cross/dotnet/gcc/python versions, illink DLL SHA-256), `paths`, `inputFilter` (selected + skipped lists/counts + `extra`/`extraAssemblies`), `illink` (`warnings`, `warningsByCode`, `errors`, `extraArgs`, `outputDllCount`, `outputBytes`, `millis`), `bclPatch` (`status`, `cli`, `cliSha256`, `originalSha256`, `patchedSha256`, `reason`), `inputs[]` (per assembly: `name`, `source`/`rawSource` (`game-input`, `extra`, `sdk-corelib`, `sdk-framework`), `rawSource`/`rawPath`/`rawBytes`/`rawSha256`/`rawMvid`, `trimmedPath`/`trimmedBytes`/`trimmedSha256`/`trimmedMvid`, `compiled`/`total`/`skipped`, `object`/`objectSha256`/`objectBytes`/`textBytes`, `primarySymbol`, `log`/`symbolsFile`, `aotMillis`, `status`, `romfsMvid`, `mvidMatchesRomfs`, `sha256MatchesRomfs`), `totals` (method counts, byte totals incl. `extraInputRoots`, `extraInputBytes`, `extraCompiledMethods`, `extraTotalMethods`, `extraObjectBytes`, `extraTextBytes`, `.text` total, timings) and `mvidValidation`. `aotFlags` is the **effective** `--aot=` options string (trampoline pools included); `aotFlagsRaw` and `flags.raw` keep the raw `AOT_FLAGS`, `flags.list` its tokens, `flags.effective`/`effectiveList` the effective options, and the `trampolines` section records `options`, `poolSizes`, `poolSources` (`default`/`AOT_TRAMPOLINES`/`AOT_TRAMPOLINE_OPTIONS`/`AOT_FLAGS`), `monoDefaults`, `cliDefaultSpecificTrampolines`, `maxPoolSize` and the `env` inputs; `notes[0]` summarizes the pools and their cost.
- **Result.** Validated end-to-end in the toolchain image on the desktop Stardew Valley 1.6.15 game folder: 243 DLLs scanned → 14 roots selected (63 non-managed, 165 runtime, 1 default-excluded), ILLink 71 DLLs/15.91 MiB (159 warnings), 71/71 trimmed DLLs AOT-compiled (CoreLib 35,020/35,565; `Stardew Valley.dll` 46,281/46,304; 231,963/232,780 methods total, 817 skipped; 340.61 MiB objects, `.text` 92.63 MiB; 124.8 s total, 91.9 s AOT), 71/71 MVID and SHA-256 matches with RomFS. Backward-compatible smoke (`--assemblies System.Collections.dll`) still gives 5 trimmed DLLs → 5 objects. **Trampolines (2026-12-20):** with the compat-DLL patched managed set and staged Content, the default `ntrampolines=65536` AOT (231,833/232,629 compiled, 71 modules, objects 364,064,336 B, `.text` 98,317,600 B) links to a 227,162,332 B NRO (SHA-256 `5f153efd…`) and NeXium 0.1.0 boots past the old `Ran out of trampolines of type 0 … (limit 4096)` abort at `Data/Weapons.xnb`, opening 51 Content XNBs through `Characters/Farmer/pants.xnb` before the known GPU OOM (`addr=0x4c`, SGen assertion); 4608 is the smallest tested value that works (4096 fails at `Weapons.xnb`), and 5120/6144/8192/16384/32768/65536 all pass, with specific-pool cost +124 B objects / +28 B `.text` / +16 B `.bss` per trampoline. `hello.dll` e2e (7 modules) still links without hooks (63,184,580 B NRO, SHA-256 `9a9a7f69…`) and boots with managed output + `Terminating application`. **Extra roots (2026-12-20):** `--extra-assemblies-dir <bake>/aot-inputs` with NPCMapLocations 3.5.2 + 13 SMAPI/baking/harmony DLLs selects 14 game + 14 extra roots (28; extra non-managed=0, duplicate=0), trims to 105 DLLs (91 non-extra + 14 extra; 341 ILLink warnings, 0 errors), AOT-compiles 105/105 (368,701/369,520 methods, 819 skipped; extras 79,828/79,847; objects 566,444,456 B, `.text` 149,034,568 B; extras `.text` 29,412,592 B; 105/105 MVID+SHA matched; CoreLib first, extras last), and records the new manifest fields. **Link budget caveat:** that 105-module AOT does **not** link with the current `src/native/aot-method-tables.ld` layout — `R_AARCH64_CALL26 relocation truncated to fit against '.text'` on `0Harmony.o:(.data.rel.ro+0x0)` because ELF `.text` (baseline 109,050,928 B with ~24.2 MB CALL26 headroom) would grow by ~50.7 MB to ~159.8 MB, beyond the ±128 MiB CALL26 window; the no-extras 71-module run is unchanged (231,833/232,629, `.text` 98,317,600 B) and links to a 227,162,332 B NRO (SHA-256 `a80f7c0a…`) that boots past the earlier `pants.xnb` OOM to the title/main loop in NeXium 0.1.0. **Extra library trim result (2026-12-20 follow-up):** `stage_bake.sh --minimal-aot-inputs` (8 inputs / 2,246,056 B) + `stage_aot.sh --extra-assemblies-dir <bake>/aot-inputs --extra-library-trim` trims 21 staged roots to **81 DLLs** (206 ILLink warnings, 0 errors), AOT-compiles 81/81 (**281,988/282,786 methods**, objects 450,076,944 B, **`.text` 121,296,128 B**), links with the stock GNU ld hooks to **`StardewMAPI-nx.nro` 265,459,488 B SHA-256 `629d52f2071584599c18d656c135bb60c0ca4f4914ce01394a7d432c7709797a`** (ELF `.text` 132,030,608 B, `.mono_aot_method_tables` 1,213,908 B ending at `0x7f162c4` (957,756 B = 0.91 MiB below 128 MiB), `nm -u` 0, 81 module symbols, RomFS 83 files/49,258,519 B) and boots in NeXium 0.1.0 (80 s: 3,600 presents at 60 Hz, 0 error lines, no `ErrorLogs/`, Data/* XNBs opened). **Mitigation re-stage (2026-12-20):** with `ContentReaders.dll` in the game managed dir (15 game roots incl. ContentReaders + 8 extras = 23 staged; 2 extra `-a` roots + 6 reference libraries), the Harmony keep in `mod-extras-roots.xml`, and the patched `Newtonsoft.Json.dll` (`84608be2…7ae1`), ILLink produces **82 DLLs** / 17,540,096 B / 206 warnings / 0 errors (trimmed `StardewModdingAPI.dll` 648,192 B keeps `Entries`/`Count*`/`Reset`/`TryGetEntry`/`CheckRuntimePatch` and all 13 `HarmonyPatchPlanEntry` init setters + both ctors; trimmed `Newtonsoft.Json.dll` 345,600 B); AOT compiles **82/82 modules, 285,732/286,530 methods** (objects 455,804,688 B, **`.text` 122,776,960 B**; `ContentReaders.dll` 3,739/3,739, 1,478,448 B `.text`; SMAPI +17,680 B; Newtonsoft −15,776 B); link exit 0 → **`StardewMAPI-nx.nro` 268,237,676 B SHA-256 `147a40dad7ea54bc7e362b2883a9f48fb19abf7b330398e046836891fa18511e`** (ELF 427,131,128 B, `.text` 133,518,480 B (`0x7f55490`), `.mono_aot_method_tables` 1,228,300 B at `0x7f58d00` ending `0x8084f0c`; measured max `R_AARCH64_CALL26` displacement 132,839,568 B = 126.69 MiB, **1,378,156 B below the 128 MiB limit**, 0 out-of-range, `nm -u` 0, 82 module symbols, RomFS 84 files / 49,435,671 B; NRO is 197,780 B under NeXium's 256 MiB loader cap). Patched-NeXium boot (60 s): `presented=300…1800` at 60 Hz, 83 Content opens, 0 error lines, no `ErrorLogs/`. A full 105-module AOT can also be linked with `ld.lld` if AOT method tables are placed inside executable `.text` (thunks apply) and the GNU-only libnx switch.specs flags/TLS phdr/READONLY script syntax are adapted, but that NRO is 325,190,424 B, above NeXium 0.1.0's fixed 256 MiB loader code region; see [docs/research/mods-link-budget.md](../docs/research/mods-link-budget.md). See [docs/research/mod-bake-stage.md](../docs/research/mod-bake-stage.md) and [docs/research/aot-trampolines.md](../docs/research/aot-trampolines.md), [docs/research/aot-stage-hardening.md](../docs/research/aot-stage-hardening.md), [docs/research/stardew-aot-spike.md](../docs/research/stardew-aot-spike.md). **BCL patch (2026-12-20):** the default auto mode patches the SDK net9.0-libnx `System.Private.Xml.dll` before ILLink with `StardewMAPI.Nx.GamePatcher.Cli patch-bcl` (writer `ShouldSerialize` BindingFlags 62 -> 60, reader `ResolveAddMethod`), installs it over the SDK DLL for ILLink and restores the original on exit; the unified vanilla build (`stage_patch` 11 passes applied + `stage_aot` auto BCL patch, 72 modules, 235,603/236,399 methods, `.text` 104,222,256 B, `bclPatch.status: applied`, `85ba52b7... -> 4d887053...`) links to `StardewMAPI-nx.nro` 234,922,704 B SHA-256 `f9ad8d51203b157ad0009c019d5f108cf1f4bc6079ef7b2c0d43a9f78a27b4c6` (ELF 371,782,632 B, RomFS 75 files/47,549,819 B) and boots in NeXium 0.1.0 to 60 Hz presents with `mg-audio:` and `switch-saves:` launcher log lines, 0 error lines and no `ErrorLogs/`; see [docs/research/xml-save-crash.md](../docs/research/xml-save-crash.md).
- Exits **3** if the SDK files, dotnet, python3, devkitA64 (`aarch64-none-elf-gcc`/`as`) or input directory are missing; **1** on invalid input/flags, empty selection, ILLink/`mono-aot-cross` failure, the 0-compiled trap or a trimmed/RomFS validation mismatch.
- **Still TODO:** Stardew/MonoGame/XmlSerializer ILLink descriptors and rooting policy, object `image_table` MVID validation, LLVM mode, resolving the ~2,988 `direct-pinvoke` symbols before linking, the 23 skipped `Stardew Valley.dll` methods, and the launcher macro/layout.

### `stage_link.sh`

```sh
# inside toolchain image
/repo/scripts/stage_link.sh --workdir /workdir [--native-dir PATH] [--out-dir PATH]
    [--aot-dir PATH] [--prepare-dir PATH] [--patch-dir PATH] [--sdk PATH]
    [--title TITLE] [--author AUTHOR] [--version VER] [--icon PATH] [--dry-run] [--clean]
```

- Verifies `/opt/devkitpro` (or `DEVKITPRO`), `aarch64-none-elf-gcc`, `elf2nro`, SDK, complete `aot-manifest.json`, AOT objects (`obj/*.o`), `mono_aot_modules.h`, and the AOT RomFS (`romfs/` incl. `icudt77l.dat`). Missing toolchain/SDK/AOT output or native Makefile exits **3** with the exact missing path; a manifest whose status is not `complete` exits **1**.
- Stages `<link>/romfs` from AOT romfs → patch romfs → prepare `overlay/romfs`, then runs `make -C <native-dir>` (default `<repo>/src/native`, override `--native-dir` / `STARDEWMAPI_NX_NATIVE_DIR`) with `TARGET`, `APP_TITLE`, `APP_AUTHOR`, `APP_VERSION`, `MONO_NX_SDK`, `MONO_NX_ROOT`, `AOT_DIR`, `AOT_OBJECTS`, `AOT_HEADER`, `ROMFS_DIR`/`ROMFS`, `OVERLAY_DIR`, `NATIVE_OVERLAY_DIR`, `OUT_DIR`, `BUILD_DIR`, optional `ICON`. Optional launcher hooks are forwarded from the environment when set: `DEFAULT_ASSEMBLY`, `LAUNCHER_LOG`, `EXTRA_SOURCES`, `EXTRA_CFLAGS`, `EXTRA_LDFLAGS`, `EXTRA_LIBS`, `MGRUNTIME_LIB_DIR`, `MGRUNTIME_INCLUDE_DIR`, `VULKAN_LIB_DIR`, `VULKAN_HEADERS_DIR` (see [`src/native/README.md`](../src/native/README.md)).
- **Patch-stage P/Invoke stubs (automatic):** when `<patch>/native-stubs/pinvoke_stubs.c` exists (output of `stage_patch.sh` v2) the script appends it to the forwarded `EXTRA_SOURCES` (caller-provided `EXTRA_SOURCES` are kept; no duplicate if already listed) and appends `-I<patch>/native-stubs` to `EXTRA_CFLAGS` for `pinvoke_stubs.h`. It logs `Patch-stage P/Invoke stubs: … (auto-added to EXTRA_SOURCES; -I…)`. `STARDEWMAPI_NX_PINVOKE_STUBS=0` disables this auto-detection. Without a patch stage (e.g. hello smoke) nothing is added.
- `src/native/Makefile` compiles `main.c` + `shared/` (mono-nx helpers, `-Wall -Wextra -Wpedantic` warning-clean) against `AOT_HEADER`, links the AOT objects + mono-nx static runtime (`libmonosgen-2.0.a`, four component stubs, `libSystem.IO.Compression.Native.a`/`libSystem.Globalization.Native.a`/`libSystem.Native.a`, ICU, `libz.a`) + libnx inside `-Wl,--start-group ... --end-group`, then runs `nacptool --create` and `elf2nro --nacp=... --romfsdir=<romfs> [--icon=...]`. Two workarounds are built in and on by default: `AOT_METHOD_TABLES=1` generates `$(BUILD_DIR)/aot-method-tables.specs` from `src/native/aot-method-tables.specs` + `aot-method-tables.ld` and passes `-specs=` after `switch.specs` (AOT method tables placed in `.mono_aot_method_tables` before `.rodata`, keeping `R_AARCH64_CALL26` in range for large AOT sets; binutils 2.45 needs the wrapper so `-T aot-method-tables.ld` precedes `-T switch.ld`), and `BCL_NATIVE_STUBS=1` compiles `src/native/stubs/bcl_native_stubs.c` (weak zero-return stubs for the 105 BCL-native symbols the mono-nx rel-3 archives do not define: 86 `CryptoNative_*`, 17 `NetSecurityNative_*`, `eglGetProcAddress`, `gnu_get_libc_version`; unused ones dropped by `--gc-sections`). Set either variable to `0` to disable it.
- Launcher config: an `aot_config.ini` staged by the overlay (`overlay/romfs/aot_config.ini`) is kept; otherwise the Makefile installs `overlay/native/aot_config.ini` or the default `src/native/aot_config.ini` (`default_assembly = /Stardew Valley.dll`, `file_io_redirect = sdmc:/stardew/logs/launcher.log`, `exit_process_on_end = true`). `DEFAULT_ASSEMBLY=/hello.dll` and `LAUNCHER_LOG=...` rewrite those two lines in the generated config. The launcher sets `HOME=/stardew/home`, `XDG_DATA_HOME`/`XDG_CONFIG_HOME`/`XDG_CACHE_HOME` under it and `TMPDIR=/stardew/tmp` (created on `sdmc:`) before Mono starts, registers `mono_set_assemblies_path("romfs:/")`, and moves the cwd to `sdmc:/stardew` just before `mono_jit_exec` so `Environment.GetFolderPath`/`Program.WriteLog` work on the Debug mono-nx CoreLib (details in [`src/native/README.md`](../src/native/README.md)).
- Expects `$OUT_DIR/StardewMAPI-nx.nro` (`HOMEBREW` at 0x0, `NRO0` at offset `0x10`; offset 0 accepted with a warning) plus `StardewMAPI-nx.elf`/`StardewMAPI-nx.map`; writes `build.log` and `link-manifest.json` (`stardewmapi-nx.link/1`: `aotObjects`, `romfsFiles`, `romfsBytes`, `nroMagicOffset`, NRO/ELF/map bytes + SHA-256, AOT manifest SHA-256).
- Full vanilla link (only documented env vars + repo files; no temp scripts):

  ```sh
  MGRUNTIME_LIB_DIR=/inputs/mgruntime \
  MGRUNTIME_INCLUDE_DIR=/inputs/mgruntime/include \
  VULKAN_LIB_DIR=/inputs/turbo/lib \
  VULKAN_HEADERS_DIR=/inputs/vulkan-headers \
  DEFAULT_ASSEMBLY="/Stardew Valley.dll" \
  LAUNCHER_LOG="sdmc:/stardew/logs/launcher.log" \
  EXTRA_SOURCES="/inputs/turbo/stubs/switch_elf_stubs.c" \
    /repo/scripts/stage_link.sh --workdir /workdir --version 0.1.0-bringup-v2
  ```

  Output with the retained vanilla AOT set (71 objects, AOT manifest `be9154ca…`): `StardewMAPI-nx.nro` **225,352,060 B** SHA-256 `4fca0b245fcbc7216a25c95372785b898b63dfbbef36f93bd3d0d6cc67483088`, ELF 360,079,976 B, RomFS 73 files/47,367,348 B, `nm -u` **0** undefined, 71 `mono_aot_module_*_info`, 86+17 weak `CryptoNative_*`/`NetSecurityNative_*` + weak `eglGetProcAddress`/`gnu_get_libc_version`, `.mono_aot_method_tables` 1,002,484 B in the R-only segment before `.rodata`, 0 warning/error lines in `build.log`. See [docs/research/vanilla-nro-bringup-v2.md](../docs/research/vanilla-nro-bringup-v2.md).
- Validated end-to-end in `stardewmapi-nx-toolchain:20260219-rel3` with `hello.dll` (stage_aot 7 modules → stage_link 61,464,260 B NRO → NeXium 0.1.0 boot: managed output + `stardewmapi-nx: managed Main returned` + `Terminating application`; re-validated with the method-table script and BCL stubs enabled, 0 weak stub symbols kept, `.mono_aot_method_tables` 140,784 B) and with the full vanilla Stardew Valley AOT set (boot reaches the game's `Program.handleException` → `Program.WriteLog` error log; first remaining failure is the `GameRunner..ctor` MonoGame-API JIT exception). Older details: [docs/research/native-launcher.md](../docs/research/native-launcher.md). The pinned base image command works without the combined image when the mono-nx SDK is available at `<workdir>/toolchain/mono-nx-sdk` or `MONO_NX_SDK`:
  `docker run --rm --platform linux/amd64 -v "$PWD:/repo:ro" -v "$WORKDIR:/workdir" -e STARDEWMAPI_NX_WORKDIR=/workdir docker.io/devkitpro/devkita64:20260219@sha256:1fc388c3a0d34bd2045a6dadcb1020e069d5f876a187fd705de14b4440c00282 /bin/bash /repo/scripts/stage_link.sh --workdir /workdir`

### `stage_package.sh`

```sh
scripts/stage_package.sh --workdir PATH [--out-dir PATH] [--nro PATH] [--version VER]
    [--bake-dir PATH] [--user-content PATH ...] [--user-mods PATH ...]
    [--mods-dir PATH ...] [--zip | --no-zip]
```

Assembles `<out-dir>/sdcard/`:

```text
switch/StardewMAPI-nx.nro
stardew/Content/...            # prepared Content, overlay/content, patch/content-overlay, --user-content
stardew/mods-builtin.json      # overlay manifest, or derived from <bake>/bake.json in baked-mod mode, or placeholder
stardew/Mods/...               # prepared mods / --mods-dir / --user-mods (see below)
stardew/smapi-internal/...     # <bake>/smapi-internal when present (config.json, metadata.json, blacklist.json, i18n/*.json)
stardew/version.json           # generated metadata/hashes
...                            # any other overlay/sdcard files
```

- **Baked-mod mode** (`<bake-dir>/bake.json` exists; `--bake-dir` defaults to `<workdir>/build/bake`): mod folders are staged as **data only** — `manifest.json`, `assets/`, `i18n/`, content and config files are copied and compiled `*.dll`/`*.pdb` are excluded because the mod assemblies are AOT-compiled into the NRO RomFS (SMAPI's `BakedModEntry.DirectoryPath` is `sdmc:/stardew/Mods/<folder>`). The data source is the first `--mods-dir` when supplied, otherwise `<prepare>/mods`. `<bake>/smapi-internal` is copied to `stardew/smapi-internal` (host `InternalFilesPath` = `sdmc:/stardew/smapi-internal`). Without an overlay manifest, `stardew/mods-builtin.json` is generated from `bake.json` (requires `python3`; fields `uniqueId`, `name`, `version`, `entryDll`, `entryDllSha256`, `orderIndex`, `contentPack`, `contentPackFor`, `hostDirectory`); a missing `smapi-internal` warns.
- **Vanilla mode** (no `bake.json`): unchanged — `<prepare>/mods` and `--mods-dir` data dirs are copied (data-only for `--mods-dir`), `--user-mods` copies folders raw including DLLs, and `mods-builtin.json` falls back to a clearly marked placeholder.
- **Metadata:** `version.json` and `package-manifest.json` now also record `modStaging` (`baked-data-only`/`vanilla-raw`), `builtinMods.source` (`overlay`/`bake.json`/`placeholder`), `smapiInternal` (`{path, files, bytes}` or `null`) and `bakeManifestSha256` (or `null`); notes describe the baked layout.
- Also writes `<out-dir>/package-manifest.json`; `--zip` creates `<out-dir>/StardewMAPI-nx-<version>.zip` (requires `zip`). Refuses an out-dir inside the repo unless `STARDEWMAPI_NX_ALLOW_OUT_IN_REPO=1`. The NRO input must have `NRO0` at offset `0x10` (offset 0 accepted with a warning). Naming matches the sibling `StardewMAPI.Nx.Packaging` layout (`stardew/mods-builtin.json`, `stardew/version.json`); the script additionally stages `stardew/Mods/` when mod folders are supplied.

### `stage_nsp.sh`

```sh
# inside toolchain image (repo read-only, workdir rw, keys read-only)
/repo/scripts/stage_nsp.sh --workdir /workdir --keys /keys/prod.keys [options]

scripts/stage_nsp.sh --workdir PATH [options]
    [--link-dir PATH] [--prepare-dir PATH] [--patch-dir PATH] [--bake-dir PATH]
    [--content-dir PATH] [--no-content] [--user-content PATH ...]
    [--smapi-internal-dir PATH] [--mods-dir PATH] [--no-mod-data]
    [--keys PATH] [--title-id HEX] [--title NAME] [--author AUTHOR]
    [--version VERSION] [--icon PATH] [--key-generation 1..32]
    [--hacbrewpack PATH] [--hactool PATH] [--out-dir PATH]
    [--keep-work] [--dry-run] [--clean] [-h | --help]
```

Packages the link stage into a single installable **unsigned homebrew NSP** (PFS0 with Program + Control + Meta NCAs, no ticket, no cert, `--nologo`; installing/launching requires ES/FS/loader signature patches such as the UltraNX sys-patch module). Full design and evidence: [docs/research/nsp-packaging.md](../docs/research/nsp-packaging.md) and [docs/research/nsp-implementation.md](../docs/research/nsp-implementation.md).

- **Inputs.** `--link-dir` (default `<workdir>/build/link`): `StardewMAPI-nx.elf`, `romfs/`, `build/StardewMAPI-nx.nacp`, optional `link-manifest.json` (title/author/version defaults). `--content-dir` (default `<prepare-dir>/game/Content`, required unless `--no-content`) must contain `ContentHashes.json`; Content overlays merge in `stage_package.sh` order: `prepare/game/Content` → `<prepare>/overlay/content` → `<patch>/content-overlay` → repeated `--user-content`. Optional mod data: `<bake>/smapi-internal/` (or `--smapi-internal-dir`) is embedded at `romfs:/smapi-internal/`, and non-DLL/non-PDB files from `<prepare>/mods/` (or `--mods-dir`) at `romfs:/Mods/<folder>/`; `--no-mod-data` skips both. These embedded data trees are dormant for now (SMAPI still reads SD `/stardew/smapi-internal` and `/stardew/Mods`; the launcher only mirrors `ContentHashes.json`).
- **Keys (`--keys` / `STARDEWMAPI_NX_PROD_KEYS` / `STARDEWMAPI_NX_KEYS` / `~/.switch/prod.keys`).** Required; a path inside the repo is refused. Only **key names** are checked and logged: `header_key` (or `header_kek_source` + `header_key_source`) and `key_area_key_application_XX` for `--key-generation N` (default 1 → `_00`; or the `key_area_key_application_source` + `aes_kek_generation_source` + `aes_key_generation_source` derivation triple). The key file is read in place by hacbrewpack and nowhere copied; missing/unreadable/missing-name exits **1** with a hint. `hactool` is always called with `--disablekeywarns` (hactool 1.4.0 otherwise echoes unknown-key values).
- **Staging (`<workdir>/build/nsp`).** `elf2nso <elf> exefs/main` (NSO0); `npdmtool npdm.json exefs/main.npdm` from `<repo>/scripts/nsp/npdm.json` with `--title-id` substituted (Application, pool 0, 3 cores `highest_cpu_id 2`, 1 MiB stack, FS permissions all, service `*`, syscalls 0x00–0x78, `allow_debug`); `nacptool --create <title> <author> <version> control.nacp --titleid=<id>` (falls back to the link NACP if `nacptool` is absent); icon copied as `control/icon_AmericanEnglish.dat` (default `<repo>/scripts/nsp/icon-256.jpg`, a generated 256×256 no-EXIF JPEG; `--icon` overrides; non-256×256 is rejected, EXIF warns). RomFS = link `romfs/` + `Content/` + optional `smapi-internal/`/`Mods/`. Title id is validated as 16 hex digits in `0100000000000000`–`01ffffffffffffff` (default `0100535444570000`); free space is preflighted (~2.5× staged tree under the workdir, ~1.5× for the output). A leftover `*.svc-bak` in the link RomFS only warns.
- **Packaging + verification.** `hacbrewpack -k <keys> --exefsdir … --romfsdir … --controldir … --nologo --keygeneration N --titleid <id> --nspdir … --ncadir … --tempdir … --backupdir …`; then a python3 PFS0 check (exactly 3 `.nca` entries incl. `.cnmt.nca`, header + entry sizes == file size) and, when `hactool` is found (it is in the toolchain image), extraction + `hactool --disablekeywarns -k <keys> -t nca -i/-y` on every NCA: NCA3 magic, title id, NPDM Signature `(GOOD)`, IVFC levels 0–5 `(GOOD)`, Hash Table `(GOOD)`; `Fixed-Key Signature (FAIL)` / ACID `Signature (FAIL)` are expected for the self-signed NSP. Missing hactool warns and records `validation.status: "skipped"`.
- **Outputs.** `<out-dir>/StardewMAPI-nx-<version>.nsp` (raw hacbrewpack `<title-id>.nsp` is published under the same `StardewMAPI-nx-<version>.*` naming as `stage_package.sh`), `<out-dir>/nsp-manifest.json` (same as `<workdir>/build/nsp/nsp-manifest.json`, schema `stardewmapi-nx.nsp/1`: `titleId`, `title`, `author`, `version`, `keyGeneration`, `keys.namesUsed` (names only), `content` {embedded, files, bytes, `contentHashesJsonSha256`}, `modData`, `romfs`, `nsp` {path, bytes, sha256}, `pfs0`, `ncas` (role/bytes), `inputs` hashes (ELF, NACP, link/prepare/bake manifests, icon), `tools` (hacbrewpack version/sha256, elf2nso/npdmtool/nacptool/hactool sha256), `validation`, `timings`, `installHint`). No key material is written. `--keep-work` keeps `npdm.json`, `exefs/`, `control/`, `romfs/`, `nca/`, `temp/`, `backup/`, `out/`, `hacbrewpack.log`; otherwise only `validation/` logs and the manifest remain.
- **Tooling.** `hacbrewpack` is looked up via `--hacbrewpack`, `STARDEWMAPI_NX_HACBREWPACK`, `PATH`, `<workdir>/toolchain/hacbrewpack`, `/opt/devkitpro/tools/bin/hacbrewpack`; missing → exit **3** with build instructions. The updated `scripts/docker/Containerfile.toolchain` builds hacBrewPack v3.05 (`rlaphoenix/hacBrewPack` commit `745b16ecfc9ce055743067d200572204cb2aac6c`, tarball SHA-256 `73e1d7473ec7a744f2b39425392bad6de64d725f8bbbe6671f7c5ed2d1eb6817`, GPL-2.0) into `/opt/devkitpro/tools/bin/hacbrewpack`; for the existing image `scripts/build_hacbrewpack.sh --workdir <workdir>` builds the same source into `<workdir>/toolchain/hacbrewpack`.
- **Exit codes.** `0` success (or `--dry-run`); `1` invalid input, missing/invalid keys, tool failure or failed validation; `3` missing `elf2nso`/`npdmtool`/`python3`/`hacbrewpack`.
- **Validated end-to-end (2026-12-20, toolchain image, bringup-v5 link + 3,561 Content files):** `StardewMAPI-nx-0.1.0-bringup-v5-hw2.nsp` 678,531,800 B, SHA-256 `3d966dd34aed94d4803f3f78200291afa38b269f3b4075fedb6212cdbe9e077b`; 118 s stage build (hacbrewpack 37 s), hactool validation passed (Program 678,409,728 B / Control 117,760 B / Meta 4,096 B; NPDM Signature GOOD, IVFC levels 0–5 GOOD, Title ID `0100535444570000`). NCA names/hash vary per run because hacbrewpack signs the NPDM/NCA header with a fresh RSA keypair each build. `--no-content` smoke: 115,577,560 B, 19 s, validation passed. `--dry-run`, missing-keys (exit 1) and missing-content (exit 1) paths checked.
- **Not yet wired:** the NSP currently embeds Content but the game still resolves Content from SD (`/stardew/Content`) until the GamePatcher `nsp-content-root` pass + `stage_patch.sh --content-root romfs:/Content` lands (the launcher `main.c` mirror + host `ContentPath` fixes are in the tree but the link ELF used for the e2e NSP predates them); CLI `nsp` stage/doctor/`build --nsp`; launcher mirroring of `smapi-internal/` + `Mods/`; `.nsz`.

### `build_hacbrewpack.sh`

```sh
# inside the toolchain image (repo read-only, workdir rw)
/repo/scripts/build_hacbrewpack.sh --workdir /workdir [--out PATH] [--source-dir PATH] [--force] [--dry-run]
# on a host with Docker (re-executes itself in the toolchain image)
scripts/build_hacbrewpack.sh --workdir "$WORKDIR"
```

Builds hacBrewPack v3.05 from the pinned commit `745b16ecfc9ce055743067d200572204cb2aac6c` (`https://github.com/rlaphoenix/hacBrewPack/archive/745b16ecfc9ce055743067d200572204cb2aac6c.tar.gz`, SHA-256 `73e1d7473ec7a744f2b39425392bad6de64d725f8bbbe6671f7c5ed2d1eb6817`; `--source-dir` accepts an existing checkout/tree of that version) with `gcc`/`make` and installs `<workdir>/toolchain/hacbrewpack` (392,120 B, SHA-256 `c1845e2d3161c16e5781363004ad32154c6478d5ae3ff18fd7d0c55933aaafea` for this image). GPL-2.0 build tooling; not redistributed by this repo. Already-present output is kept unless `--force`. Exit `0` success, `1` checksum/build failure, `3` missing gcc/make/curl/tar/docker.

## CLI wrappers

```sh
tools/stardewmapi-nx.sh --help
tools/stardewmapi-nx.sh build --game-dir "/path/to/Stardew Valley" --mods-dir "/path/to/Mods" --workdir ./work --output ./dist
tools/stardewmapi-nx.sh build --game-dir "/path/to/Stardew Valley" --mods-dir "/path/to/Mods" --workdir ./work --output ./dist --dry-run --json -
```

```powershell
.\tools\stardewmapi-nx.ps1 --version
.\tools\stardewmapi-nx.ps1 doctor --game "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley"
```

- **`build` is the pipeline orchestrator:** it runs `stage_prepare.sh` (skipped when `<workdir>/build/prepare/prepare.json` exists; `--fresh` reruns with `--clean`) → `stage_patch.sh` (`--clean`, `--monogame-dll`, `--content-readers`, `--gamepatcher-dll`/`--patcher-dll`/`--nativestubs-dll`) → `stage_bake.sh` (only when mods are present and `--no-bake` is not set; adds `--minimal-aot-inputs`) → `stage_aot.sh --game-dir <patch>/game/managed [--gamepatcher-dll <cli>] [--extra-assemblies-dir <bake>/aot-inputs --extra-library-trim]` (the GamePatcher path is passed as `/repo/<relative>` for Docker-wrapped stages and omitted when it is outside the repository) → `stage_link.sh` (`DEFAULT_ASSEMBLY=/BakedMods.dll` when baked) → `stage_package.sh --nro <link>/StardewMAPI-nx.nro --out-dir <output> [--zip] [--bake-dir ... --mods-dir ...]` through `bash`. ContentReaders.dll is generated automatically (into `<workdir>/build/content-readers`) unless `--content-readers` or `--no-content-readers` is given. `--inputs-dir` supplies the `stage_link.sh` `MGRUNTIME_*`/`VULKAN_*`/`EXTRA_SOURCES` hook paths; on Windows/macOS `aot`/`link` run in Docker (`--docker-image`, default `stardewmapi-nx-toolchain:20260219-rel3`) unless `--no-docker`. Logs go to `<workdir>/logs/<stage>.log`, failures stop the pipeline with the log tail and propagate the stage exit code, and `<output>/build-manifest.json` records stages, durations, logs and key artifact SHA-256 hashes. `--dry-run` prints the planned commands. Full reference: [docs/research/cli-build-pipeline.md](../docs/research/cli-build-pipeline.md).
- Wrappers export `STARDEWMAPI_NX_ROOT` (CLI) and `STARDEWMAPI_NX_REPO_ROOT` (scripts), preserve the caller's cwd, forward all arguments and exit with the CLI's code.
- Built DLL search: `src/StardewMAPI.Nx.Cli/bin/{Release,Debug}/*/stardewmapi-nx.dll` (plus `publish/` and project-name fallback). If none exists, they run `dotnet run --project src/StardewMAPI.Nx.Cli/StardewMAPI.Nx.Cli.csproj --configuration Release -- <args>`.
- Overrides: `STARDEWMAPI_NX_CLI_DLL`, `STARDEWMAPI_NX_CLI_PROJECT`, `STARDEWMAPI_NX_CONFIGURATION`, `STARDEWMAPI_NX_USE_DOTNET_RUN=1`, `STARDEWMAPI_NX_DOTNET` / `DOTNET`.

## Environment variables (most useful)

| Variable | Purpose |
| --- | --- |
| `STARDEWMAPI_NX_WORKDIR` | Work/cache root (default `~/.cache/stardewmapi-nx`); must be outside repo |
| `STARDEWMAPI_NX_BUILD_DIR` / `STARDEWMAPI_NX_TOOLCHAIN_DIR` / `STARDEWMAPI_NX_OUT_DIR` | Override `<workdir>/build`, `<workdir>/toolchain`, `<workdir>/dist` |
| `MONO_NX_SDK` | Extracted mono-nx SDK (fallback `<workdir>/toolchain/mono-nx-sdk`, then `/opt/mono-nx-sdk`) |
| `GAME_ASSEMBLIES` | AOT input directory (default `<workdir>/build/patch/game/managed`) |
| `AOT_ASSEMBLIES`, `AOT_EXCLUDE`, `AOT_EXTRA_DIRS`, `AOT_EXTRA_LIBRARY_TRIM`, `AOT_BCL_PATCH`, `AOT_FLAGS`, `AOT_TRAMPOLINES`, `AOT_TRAMPOLINE_OPTIONS`, `AOT_TOOL_PREFIX`, `MONO_AOT_CROSS` | AOT module selection/extra root dirs/extra library trim/BCL patch mode (`1`/`0`, unset auto)/flags/trampoline pools/compiler overrides |
| `DEVKITPRO` | devkitPro root (sourced from `/etc/profile.d/devkit-env.sh` in the image) |
| `DOTNET` | dotnet executable for patch/bake/AOT stages |
| `STARDEWMAPI_NX_PATCHER_DLL` | Explicit `StardewMAPI.Nx.Patcher.Cli.dll` path (mod Harmony patcher used by `stage_patch.sh` and `stage_bake.sh`) |
| `STARDEWMAPI_NX_GAMEPATCHER_DLL`, `STARDEWMAPI_NX_NATIVESTUBS_DLL` | Explicit `StardewMAPI.Nx.GamePatcher.Cli.dll` / `stardewmapi-nx-native-stubs.dll` paths (`stage_patch.sh` and the `stage_aot.sh` BCL patch) |
| `STARDEWMAPI_NX_BAKING_DLL` | Explicit `stardewmapi-nx-baking.dll` path for `stage_bake.sh` |
| `STARDEWMAPI_NX_SMAPI_DLL`, `STARDEWMAPI_NX_SMAPI_DIR` | No-JIT `StardewModdingAPI.dll` (or its directory) for `stage_bake.sh`; default repo `external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll` |
| `STARDEWMAPI_NX_HARMONY_DLL` | Explicit AOT-safe `0Harmony.dll` facade path for `stage_bake.sh` |
| `STARDEWMAPI_NX_BAKE_MONOGAME_DLL` | Explicit `MonoGame.Framework.dll` reference override for `stage_bake.sh` (falls back to `STARDEWMAPI_NX_MONOGAME_DLL`) |
| `STARDEWMAPI_NX_MONOGAME_DLL`, `STARDEWMAPI_NX_CONTENT_READERS`, `STARDEWMAPI_NX_NATIVESTUBS_POLICY` | Optional MonoGame.Framework.dll swap, ContentReaders.dll activation, and native-stubs policy override |
| `STARDEWMAPI_NX_NATIVE_DIR` | Native launcher dir containing `Makefile` (default `<repo>/src/native`) |
| `STARDEWMAPI_NX_PINVOKE_STUBS` | `stage_link.sh`: set `0` to stop auto-adding `<patch>/native-stubs/pinvoke_stubs.c` (+ `-I`) to `EXTRA_SOURCES`/`EXTRA_CFLAGS` |
| `STARDEWMAPI_NX_OVERLAY_DIR` | Default overlay dir (default `<repo>/assets/switch`) |
| `STARDEWMAPI_NX_PROD_KEYS`, `STARDEWMAPI_NX_KEYS` | `stage_nsp.sh`: read-only `prod.keys` path when `--keys` is omitted (then `~/.switch/prod.keys`); the file is never copied into the repo/workdir and values are never logged |
| `STARDEWMAPI_NX_HACBREWPACK`, `STARDEWMAPI_NX_HACTOOL` | `stage_nsp.sh`: explicit `hacbrewpack` / `hactool` binaries (also `--hacbrewpack` / `--hactool`; defaults: PATH, `<workdir>/toolchain/hacbrewpack`, `/opt/devkitpro/tools/bin/…`) |
| `STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO=1`, `STARDEWMAPI_NX_ALLOW_OUT_IN_REPO=1` | Opt out of repo-output guards (not recommended) |

Full table with defaults: [docs/research/toolchain-layout.md §5.4](../docs/research/toolchain-layout.md#54-environment-variables).

## Exit codes

- `0` — success (or `--dry-run`).
- `1` — invalid input, file error, or a child tool failed (ILLink, `mono-aot-cross`, patcher, baker, make, non-NRO input; `stage_nsp.sh`: missing/unreadable `prod.keys`, missing key names, missing Content, hacbrewpack failure or failed PFS0/hactool validation).
- `2` — usage error (Patcher/Baking CLI; `common.sh` direct-execution guard).
- `3` — scaffold/unavailable prerequisite: missing mono-nx SDK/dotnet/devkitA64/python3, missing Patcher/Baking CLI DLL, missing no-JIT SMAPI build/toolkit/Newtonsoft siblings, missing AOT stage, missing native launcher, or (`stage_nsp.sh` / `build_hacbrewpack.sh`) missing `elf2nso`/`npdmtool`/`python3`/`hacbrewpack`/gcc/make/curl/tar/docker.

## Windows / WSL notes

- Prefer WSL2 + Docker Desktop WSL integration; keep the workdir in the Linux filesystem (`~/.cache/stardewmapi-nx`, not `/mnt/c`).
- Native Windows: run the PowerShell wrapper for the CLI and let the CLI call Docker for Linux stages; mount game/mods/output paths explicitly and never pass `C:\...` paths to Linux scripts.
- Git Bash/MSYS is fine for `bash -n` and light host stages, but path conversion can break Docker mounts (`/c/...` vs Windows paths); use `cygpath -m` + `MSYS_NO_PATHCONV=1` when calling Docker from Git Bash.
- On Linux with rootful Docker, add `--user "$(id -u):$(id -g)" -e HOME=/tmp` to `docker run` so `/workdir` files are not root-owned; Docker Desktop and rootless engines already map ownership.

## Checks used during scaffolding

```sh
# POSIX shell syntax (Git Bash/MSYS, WSL or Linux)
for f in scripts/*.sh tools/*.sh; do bash -n "$f"; done

# PowerShell parse check (Windows PowerShell 5.1+)
$errors = $null; $tokens = $null
[System.Management.Automation.Language.Parser]::ParseFile((Resolve-Path 'tools\stardewmapi-nx.ps1'), [ref]$tokens, [ref]$errors) | Out-Null
if ($errors.Count) { $errors | ForEach-Object Message } else { 'PS parse OK' }

# Image build
docker build --platform linux/amd64 -f scripts/docker/Containerfile.toolchain -t stardewmapi-nx-toolchain:20260219-rel3 scripts/docker

# Stage scripts (bash -n) — includes stage_bake.sh
for f in scripts/*.sh tools/*.sh; do bash -n "$f"; done
```
