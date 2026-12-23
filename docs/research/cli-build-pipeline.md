# CLI build pipeline (`stardewmapi-nx build`) and SD mod/SMAPI staging

> **SD root update (2026-12-21, `work/sd-data-root`):** all SD runtime paths moved from `sdmc:/stardew/...`
> to `sdmc:/switch/StardewMAPI-nx/...` (POSIX `/switch/StardewMAPI-nx/...`), next to the NRO/NSP. Paths below
> were mechanically updated; earlier run logs and code excerpts that still show `sdmc/stardew/...` host mount
> paths or `stardew/...` payload-relative paths refer to the previous layout.

**Status (2026-12-21).** `stardewmapi-nx build` is now a real orchestrator for the canonical
`scripts/stage_*.sh` pipeline (`prepare → patch → [bake] → aot → link → package`, plus an optional
`nsp` stage with `--nsp`); `plan` and `build --dry-run` stay read-only. `scripts/stage_package.sh` stages
the baked-mod SD payload (`switch/StardewMAPI-nx/smapi-internal/`, data-only `switch/StardewMAPI-nx/Mods/<folder>/`,
`mods-builtin.json` derived from `bake.json`, updated `version.json`/`package-manifest.json`).
The standalone `stardewmapi-nx nsp` command, `build --nsp` and the `doctor` NSP checks are
described in §6 (2026-12-21). The 2026-12-22 CLI cleanup (fixed author `DreadLord025`, default
version `1.00`, removal of `--zip`/`--from-stage`/`--skip`/`--author`, `--full-aot-inputs`) is
described in §7.
Scope: `src/StardewMAPI.Nx.Cli/`, `tests/StardewMAPI.Nx.Cli.Tests/`, `scripts/stage_package.sh`,
`scripts/README.md` (package + CLI sections), this document. No other scripts, projects, `.sln`
or root READMEs were modified; no game or mod files were added to the repository.

---

## 1. Pipeline

```text
stardewmapi-nx build --game-dir <game> [--mods-dir <mods>] --workdir <work> --output <out>
  │
  ├─ plan (existing): game/mod inspect + validation + analysis + plugin contributions → build-plan.json
  │
  ├─ content-readers (preparatory tool step, only when patch will run, not --no-content-readers
  │                   and no explicit --content-readers):
  │    bash [dotnet] stardewmapi-nx-content-readers.dll generate \
  │      --game-dir <game> --monogame-dll <compat> --output <work>/build/content-readers --compile
  │
  ├─ 1 prepare   scripts/stage_prepare.sh   (skipped when <work>/build/prepare/prepare.json exists; --fresh adds --clean)
  ├─ 2 patch     scripts/stage_patch.sh     --clean [--content-root [ROOT]] --monogame-dll <compat>
  │                                           --content-readers <dll> --{gamepatcher,patcher,nativestubs}-dll ...
  ├─ 3 bake      scripts/stage_bake.sh      (only when mod folders are present and --no-bake is not set;
  │                                           --minimal-aot-inputs by default, omitted with --full-aot-inputs)
  ├─ 4 aot       scripts/stage_aot.sh       --game-dir <work>/build/patch/game/managed [--extra-assemblies-dir <work>/build/bake/aot-inputs]
  ├─ 5 link      scripts/stage_link.sh      --version <v> [+ DEFAULT_ASSEMBLY=/BakedMods.dll when baked, hook env]
  └─ 6 package   scripts/stage_package.sh   --nro <work>/build/link/StardewMAPI-nx.nro --out-dir <out>
                                              [--bake-dir <work>/build/bake --mods-dir <work>/build/prepare/mods]
     └─ 7 nsp    scripts/stage_nsp.sh       [only with --nsp] --workdir <work> --out-dir <out> --version <v> --keys <path>
                                              --author DreadLord025 [--content-dir <dir> | --no-content]
                                              [--title-id <id> --title <t> --icon <jpg> --key-generation <n>
                                               --link-dir <dir> --user-content <dir> ...]
```

Host stages run through `bash` (resolved from `PATH` on Windows — skipping the `System32` WSL
stub — then Git for Windows locations, or `STARDEWMAPI_NX_BASH`). Each stage's combined
stdout/stderr is written to `<workdir>/logs/<stage>.log`; the first failure stops the pipeline,
prints the log tail and returns the stage's exit code. `<output>/build-manifest.json` records
the stages (status, arguments, argv, environment, duration, exit code, log path, tail on
failure), the ContentReaders step and key artifacts with byte counts and SHA-256.

### Options added to `build` (and accepted by `plan`)

| Option | Behaviour |
| --- | --- |
| `--game-dir` / `--game` / `--path` | Stardew Valley install (alias added: `--game-dir`). Required when prepare runs; dry-run tolerates it missing. |
| `--mods-dir` / `--mods` | Mods root (repeatable; default `<game>/Mods` when present). Mods present + no `--no-bake` enables bake + AOT extras + baked package staging. |
| `--workdir`, `--output` / `--out-dir` / `-o` | Work/cache root and output dir (manifest, package manifest, `sdcard/`). |
| `--monogame-dll` | Compatibility `MonoGame.Framework.dll` for patch/bake/ContentReaders generation (default `native/monogame-compat/out/MonoGame.Framework.dll` when present). |
| `--content-readers` | Explicit `ContentReaders.dll` (forwarded to patch; no generation). |
| `--no-content-readers` | Disable generation and the patch `--content-readers` argument. |
| `--content-readers-cli` | Override `stardewmapi-nx-content-readers.dll` (a `.dll` runs via `dotnet`, `.sh` via bash, anything else directly; used by tests). |
| `--smapi-dll` / `--smapi-dir` | No-JIT SMAPI for bake (default repo `external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release`). |
| `--build-harmony` | Forwarded to `stage_bake.sh`. |
| `--no-bake` | Skip bake/extras even with mods present. |
| `--fresh` | Run prepare with `--clean` even when `prepare.json` exists. |
| `--full-aot-inputs` / `--minimal-aot-inputs` | Bake AOT input set (mutually exclusive; parse error exit 2): default / `--minimal-aot-inputs` passes `--minimal-aot-inputs` to `stage_bake.sh` (minimal runtime set, 8 inputs on the NPCMapLocations fixture); `--full-aot-inputs` **omits** it so the full SMAPI dependency closure is staged (14 inputs, §7). The `aot` stage keeps `--extra-library-trim`. |
| `--aot-mode <fast\|optimized>` | AOT profile for the `aot` stage: `fast` (default) leaves `stage_aot.sh` on standard Mono AOT; `optimized` appends `--llvm --aot-dedup` (LLVM 19 AOT + Mono generic-instance dedup; much slower compile, smaller/faster code; the default Release SDK image bundles LLVM). Recorded as `AotMode` in `build-plan.json` / `build-manifest.json`. |
| `--version <value>` | Version string for stage manifests/package (default `1.00`; `--version` overrides). |
| `--nsp` | build: append the `nsp` stage after `package`. |
| `--lz4-xnb` / `--lz4-xnb-categories <list>` | Opt-in (default **off**) offline XNB transcode: `build` forwards `--lz4-xnb` (and `--lz4-xnb-categories LIST` when given) to `stage_package.sh` and, with `--nsp`, to `stage_nsp.sh`; `nsp --lz4-xnb` forwards it to `stage_nsp.sh`; the planned `package` stage args in `plan` include it. `--lz4-xnb-categories` without `--lz4-xnb` is a parse error (exit 2). Recorded as `Lz4Xnb` / `Lz4XnbCategories` in `build-plan.json` and `build-manifest.json`. Rewrites LZX XNB payloads as raw-LZ4 (`flags 0x81 -> 0x41`) so the Switch runtime decodes them with the compat `Lz4BlockDecoder` instead of LZX; faster asset loading, larger Content. |
| `--content-root [ROOT]` / `--no-content-root` | build/plan: pass `--content-root ROOT` to `stage_patch.sh` (default ROOT `romfs:/Content`; implied by `--nsp`) or disable it even with `--nsp`; plain NRO/SD builds omit it by default (§6.6). |
| `--keys <path>`, `--content-dir <dir>`, `--no-content`, `--user-content <dir>`, `--link-dir <dir>`, `--title-id <hex>`, `--title <name>`, `--icon <path>`, `--key-generation <n>`, `--hacbrewpack <path>`, `--hactool <path>`, `--no-mod-data` | NSP stage inputs forwarded to `stage_nsp.sh` (§6). The NSP author is always `DreadLord025` (passed as `--author DreadLord025`; there is no `--author` CLI option). |
| `--inputs-dir <dir>` | Link inputs directory (layout: `mgruntime/{lib*.a,include}`, `turbo/{lib,stubs/switch_elf_stubs.c}`, `vulkan-headers`). Mounted at `/inputs:ro` in Docker; sets `MGRUNTIME_LIB_DIR`, `MGRUNTIME_INCLUDE_DIR`, `VULKAN_LIB_DIR`, `VULKAN_HEADERS_DIR`, `EXTRA_SOURCES`, `LAUNCHER_LOG`, `DEFAULT_ASSEMBLY`. |
| `--docker` / `--no-docker` | Force/disable Docker wrapping of `aot`/`link`/`nsp`. Default (`auto`): Docker on non-Linux hosts when using the repo `scripts/` directory, host bash otherwise. |
| `--docker-image <image>` | Toolchain image (default `stardewmapi-nx-toolchain:20260219-rel3`). |
| `--scripts-dir <dir>` | Override `scripts/` (host mode / tests). |
| `--patcher-dll`, `--gamepatcher-dll`, `--nativestubs-dll`, `--baking-dll` | Explicit built CLI DLLs (default: newest under `src/*/Cli/bin/{Release,Debug}/*/`, env `STARDEWMAPI_NX_*_DLL`). |

`STARDEWMAPI_NX_BUILD_DIR` is honoured for `<workdir>/build` (stages and CLI compute the same
stage paths); `STARDEWMAPI_NX_BASH` overrides the bash executable.

### ContentReaders auto generation

When the patch stage will run and neither `--content-readers` nor `--no-content-readers` is
set, the CLI runs the discovered `stardewmapi-nx-content-readers.dll` (built by the solution)
as:

```text
dotnet <repo>/src/StardewMAPI.Nx.ContentReaders/Cli/bin/Release/net11.0/stardewmapi-nx-content-readers.dll \
  generate --game-dir <game> --monogame-dll <compat> --output <work>/build/content-readers --compile
```

The expected output `<work>/build/content-readers/ContentReaders.dll` is passed to
`stage_patch.sh --content-readers`; the step logs to `<workdir>/logs/content-readers.log`, is
recorded under `ContentReaders` in `build-manifest.json` (`Mode` `generated`/`explicit`/`skipped`,
`Path`, `Sha256`, `Bytes`, `Command`, `SkipReason`, `Error`) and its non-zero exit code stops
the build before any stage runs. Missing game dir (exit 1), missing compat MonoGame or
ContentReaders CLI (exit 3) are preflight errors.

### Tool discovery and preflight errors

Built CLIs are discovered as the newest DLL under
`src/StardewMAPI.Nx.{GamePatcher,Patcher,NativeStubs,Baking,ContentReaders}/Cli/bin/{Release,Debug}/*/<assembly>`
(`StardewMAPI.Nx.GamePatcher.Cli.dll`, `StardewMAPI.Nx.Patcher.Cli.dll`,
`stardewmapi-nx-native-stubs.dll`, `stardewmapi-nx-baking.dll`,
`stardewmapi-nx-content-readers.dll`). Missing required tools/scripts/SMAPI fail before any
stage runs with exit code **3** (missing game dir: exit **1**); the errors are listed in
`build-manifest.json`. Only stages that are not skipped are validated.

### Docker wrapping (`aot` / `link`)

`stage_aot.sh`/`stage_link.sh` do not re-exec Docker themselves (they exit 3 with instructions
when devkitPro/SDK are absent). On Windows/macOS the CLI therefore wraps them by default:

```text
docker run --rm --platform linux/amd64 \
  -v <repo>:/repo:ro -v <workdir>:/workdir [-v <inputs-dir>:/inputs:ro] \
  -e STARDEWMAPI_NX_WORKDIR=/workdir [-e DEFAULT_ASSEMBLY=/BakedMods.dll ...] \
  <image> /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir \
    --game-dir /workdir/build/patch/game/managed [--extra-assemblies-dir /workdir/build/bake/aot-inputs]
```

Host paths under `<workdir>` and `--inputs-dir` are translated to `/workdir` and `/inputs`.
Forwarded environment: `AOT_FLAGS`, `AOT_TRAMPOLINES`, `AOT_TRAMPOLINE_OPTIONS`,
`AOT_ASSEMBLIES`, `AOT_EXCLUDE`, `AOT_EXTRA_DIRS`, `AOT_EXTRA_LIBRARY_TRIM`,
`STARDEWMAPI_NX_JOBS`, `STARDEWMAPI_NX_PINVOKE_STUBS` and the link hooks (`DEFAULT_ASSEMBLY`,
`LAUNCHER_LOG`, `EXTRA_SOURCES`, `EXTRA_CFLAGS`, `EXTRA_LDFLAGS`, `EXTRA_LIBS`,
`MGRUNTIME_LIB_DIR`, `MGRUNTIME_INCLUDE_DIR`, `VULKAN_LIB_DIR`, `VULKAN_HEADERS_DIR`).
With `--inputs-dir`, the hook variables are mapped to `/inputs/...` (host paths when not using
Docker) and take precedence over stray host hook variables except `DEFAULT_ASSEMBLY` /
`LAUNCHER_LOG` (host env wins if set). When the CLI supplies the default (with `--inputs-dir`),
`LAUNCHER_LOG` is the dated template `sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log`,
which the launcher expands at start-up (a fixed path without `%` is used unchanged; `%` tokens
pass through `stage_link.sh`/`sed` intact). For baked builds `DEFAULT_ASSEMBLY=/BakedMods.dll` is
added unless already set; for vanilla `--inputs-dir` links it is `/Stardew Valley.dll`.
`--scripts-dir` is host-mode only (Docker always runs `/repo/scripts/stage_*.sh`).

### Exit codes

| Code | Meaning |
| --- | --- |
| `0` | All planned stages completed (or `--dry-run` with a valid plan). |
| `2` | Argument parse error (e.g. `--full-aot-inputs` together with `--minimal-aot-inputs`, conflicting `--docker`/`--no-docker`, removed options such as `--from-stage`/`--skip`/`--zip`/`--author`, conflicting `--content-root`/`--no-content-root`). |
| `3` | Missing prerequisite before/at start: tool DLL, stage script, SMAPI, ContentReaders CLI, Docker host `bash` could not start. |
| other | The failing stage's exit code is propagated (e.g. `7` from a failing script); check failure always surfaces as `1`. |

---

## 2. `build-manifest.json`

Written to `<output>/build-manifest.json` (and `build-plan.json` is kept next to it). Real
dry-run excerpt from `build --workdir <prepared work> --output <out> --mods-dir <prepare>/mods
--no-docker --no-content-readers --full-aot-inputs --dry-run --json -` on 2026-12-22 (paths abbreviated):

```json
{
  "Schema": "stardewmapi-nx.build/1",
  "Generator": "stardewmapi-nx",
  "GeneratorVersion": "1.00",
  "Command": "build",
  "Success": true,
  "DryRun": true,
  "Version": "1.00",
  "Workdir": "C:\\...\\work",
  "OutputDir": "C:\\...\\out",
  "Bake": true,
  "DockerImage": null,
  "Warnings": ["[GAME_PATH_NOT_PROVIDED] ...", "[OVERLAY_NOT_FOUND] ..."],
  "Errors": [],
  "ContentReaders": { "Mode": "skipped", "Path": null, "SkipReason": "disabled by --no-content-readers", "Command": [] },
  "Stages": [
    { "Name": "prepare", "Order": 1, "Status": "skipped", "SkipReason": "prepare stage already present (use --fresh to rerun)", "Arguments": ["--mods-dir", "...\\mods", "--workdir", "...\\work", "--version", "1.00"] },
    { "Name": "patch", "Order": 2, "Status": "planned", "Arguments": ["--workdir", "...\\work", "--clean", "--gamepatcher-dll", "...", "--patcher-dll", "...", "--nativestubs-dll", "..."] },
    { "Name": "bake", "Order": 3, "Status": "planned", "Arguments": ["--workdir", "...\\work", "--clean", "--smapi-dir", "..."] },
    { "Name": "aot", "Order": 4, "Status": "planned", "Arguments": ["--workdir", "...\\work", "--game-dir", "...\\work\\build\\patch\\game\\managed", "--gamepatcher-dll", "...", "--extra-assemblies-dir", "...\\work\\build\\bake\\aot-inputs", "--extra-library-trim"] },
    { "Name": "link", "Order": 5, "Status": "planned", "Arguments": ["--workdir", "...\\work", "--version", "1.00"] },
    { "Name": "package", "Order": 6, "Status": "planned", "Arguments": ["--workdir", "...\\work", "--nro", "...\\work\\build\\link\\StardewMAPI-nx.nro", "--out-dir", "...\\out", "--version", "1.00", "--bake-dir", "...\\work\\build\\bake", "--mods-dir", "...\\work\\build\\prepare\\mods"] }
  ],
  "Artifacts": [],
  "DurationMs": 0
}
```

(With the default minimal mode or `--minimal-aot-inputs`, the `bake` arguments also end with
`--minimal-aot-inputs`; `--full-aot-inputs` omits it.)

Stage statuses: `planned` (dry-run), `skipped` (with `SkipReason`), `completed`, `failed`
(with `ExitCode`, `Error`, `Tail` and `Log`; remaining stages become `skipped` with
`"not run: stage '<name>' failed"`). Artifact names: `content-readers`, `prepare-manifest`,
`patch-manifest`, `game-patch-report`, `bake-manifest`, `aot-manifest`, `link-manifest`, `nro`,
`package-manifest`, `sdcard-nro`, `sdcard-version`, `nsp`, `nsp-manifest` (only when the file exists).
There is no `nsp-zip`/`zip` artifact (the zip mechanisms were removed; §7).

---

## 3. `stage_package.sh`: mods and SMAPI staging

New options: `--bake-dir PATH` (default `<workdir>/build/bake`), `--mods-dir PATH` (repeatable;
data-only mod folders). Existing `--user-mods` keeps the raw copy (including DLLs).

**Baked-mod mode** is detected by `<bake-dir>/bake.json`:

```text
<out>/sdcard/
  switch/StardewMAPI-nx.nro
  switch/StardewMAPI-nx/Content/...                prepared Content + overlays
  switch/StardewMAPI-nx/smapi-internal/...         <bake>/smapi-internal (config.json, metadata.json,
                                     blacklist.json, i18n/*.json) — host InternalFilesPath
  switch/StardewMAPI-nx/Mods/<folder>/...          mod DATA only: manifest.json, assets/, i18n/, content,
                                     config/data; compiled *.dll and *.pdb are excluded because
                                     the mod assemblies are AOT-compiled into the NRO RomFS
                                     (BakedModEntry.DirectoryPath = sdmc:/switch/StardewMAPI-nx/Mods/<folder>)
  switch/StardewMAPI-nx/mods-builtin.json          overlay manifest if supplied, else generated from bake.json
  switch/StardewMAPI-nx/version.json               + modStaging, builtinMods.source, smapiInternal,
                                       bakeManifestSha256, baked-layout note
  package-manifest.json              same additions
```

- Mod data source: the first `--mods-dir` when given, otherwise `<prepare>/mods` (the CLI
  passes `--mods-dir <workdir>/build/prepare/mods` and `--bake-dir <workdir>/build/bake` when
  mods are baked). `--user-mods` is still merged raw afterwards.
- `mods-builtin.json` generated from `bake.json` (requires `python3`, available wherever
  `stage_bake.sh` runs; otherwise a placeholder + warning): `schemaVersion: 1`,
  `status: "baked"`, `source: "bake.json"`, `mods[]` with `uniqueId`, `name`, `version`,
  `entryDll`, `entryDllSha256`, `orderIndex`, `flags`, `contentPack`, `contentPackFor`,
  `contentPacks`, `hostDirectory`.
- Missing `<bake>/smapi-internal` in baked mode warns and records `smapiInternal: null`.

**Vanilla mode** (no `bake.json`): unchanged raw copy of `<prepare>/mods` and `--user-mods`
(including DLLs), `--mods-dir` still data-only, placeholder `mods-builtin.json`,
`modStaging: "vanilla-raw"`, `smapiInternal: null`.

---

## 4. Verification

All commands run on the Windows host (DevKitPro MSYS2 bash on `PATH`) on 2026-12-20 (historical:
this run predates the 2026-12-22 cleanup in §7 — `--from-stage`/`--skip`/`--zip` mentioned below
no longer exist; see §7 for the current suite and contract).

| Check | Result |
| --- | --- |
| `dotnet build StardewMAPI-nx.sln -c Release` | **0 warnings, 0 errors** (18.3 s) |
| `dotnet test tests/StardewMAPI.Nx.Cli.Tests/StardewMAPI.Nx.Cli.Tests.csproj -c Release` | **69 passed / 0 failed** (53 existing — 2 scaffold tests replaced by dry-run variants — plus 18 new orchestration/discovery tests: fake `stage_*.sh` scripts record order/args/env, content-readers stub, failure propagation, manifest, Docker/inputs env, bash discovery, `--fresh`/`--from-stage`/`--skip`) |
| `bash -n scripts/*.sh` | clean |
| Real `build --dry-run --json -` with the Steam game dir (default options) | exit 0; 6 planned stages; discovered `GamePatcher`/`Patcher`/`NativeStubs` CLI DLLs, compat MonoGame DLL and ContentReaders CLI command; `aot`/`link` wrapped in `docker run … stardewmapi-nx-toolchain:20260219-rel3 /bin/bash /repo/scripts/stage_*.sh` with `/workdir` paths; no output/work dirs created |
| Real `build --from-stage package --workdir <minimal> --output <out> --version 0.1.0-cli-e2e` (runs the real `stage_package.sh`) | exit 0 in 7.1 s; `build-manifest.json` + `build-plan.json`; 5 artifacts with hashes; `package` stage completed, earlier stages skipped by `--from-stage`; NRO/version JSON valid |
| Real `stage_package.sh` with real `smapi-boot/work/build/bake` (19 `smapi-internal` files/113,480 B, real NPCMapLocations 3.5.2 mod data, real `bake.json`) + real `bringup-v5` NRO (`234,897,104 B`, SHA-256 `18d79caa27c44f4f17c63bdea2faa7b7fb1fe938142fdbdbb1e2252b1d9ed8cd`) | exit 0 in 12.5 s; `switch/StardewMAPI-nx/smapi-internal/` 19 files; `switch/StardewMAPI-nx/Mods/NPCMapLocations/{manifest.json,assets/*,i18n/*}` (no DLLs); `mods-builtin.json` `status: baked`, `Bouhm.NPCMapLocations` → `sdmc:/switch/StardewMAPI-nx/Mods/NPCMapLocations`; `version.json`/`package-manifest.json` valid JSON with `modStaging: baked-data-only`, `smapiInternal`, `bakeManifestSha256 3c760418…`; NRO sha matches |
| Minimal fixture `stage_package.sh` (baked: 2 mod folders, 2 smapi-internal files; vanilla: same without bake; baked `--mods-dir` override) | all exit 0; baked staged 0 `*.dll`/`*.pdb` under `Mods`, vanilla kept `NPCMapLocations.dll`, placeholder vs `bake.json` builtin manifest, JSON validated (`JSON OK`) |

Not run on hardware/SD; no MTP access.

---

## 5. Limitations / next steps

- **NSP distribution stage:** wired in §6 (2026-12-21) — `stardewmapi-nx nsp`, `build --nsp`,
  `doctor` NSP checks; content-root wiring is in §6.6. (The built-in NSP zip and the SD-package
  `--zip` were removed in §7.)
- **Hardware copy is outside the CLI.** Deploy `sdcard/` with `tools/mtp-tool` (or copy to the
  SD root); the CLI performs no MTP/SD operations.
- **Full real pipeline not executed end-to-end from the CLI in the 2026-12-20 change.** The real
  runs covered the orchestrator with the since-removed `--from-stage package` + real `stage_package.sh`
  and real `stage_package.sh` with real bake/NRO artifacts; prepare/patch/bake/aot/link arguments
  match the documented bring-up-v5 commands and are covered by the fake-script orchestration tests.
- **Zip mechanisms removed (2026-12-22, §7):** `stage_package.sh --zip`, the CLI `--zip`
  option/artifacts and the NSP `-nsp.zip` writer no longer exist.
- **Docker wrapping** requires Docker and the `stardewmapi-nx-toolchain:20260219-rel3` image;
  `<workdir>`, `--inputs-dir` and the NSP stage's extra mounts (output dir, `prod.keys`, explicit
  content/icon/link/tool paths; §6) are mounted/translated. Link still requires the launcher
  hooks (`MGRUNTIME_*`, `VULKAN_*`, `EXTRA_SOURCES`) — supply `--inputs-dir` with the
  `mgruntime/`, `turbo/`, `vulkan-headers/` layout (e.g. `bringup-v5/inputs`) or container-visible
  hook env variables.
- **`bake` needs `python3`** on the host (already required by `stage_bake.sh`); `stage_package.sh`
  falls back to a placeholder `mods-builtin.json` with a warning when `python3` is unavailable.
- **Compatibility:** `build --dry-run` keeps the previous JSON shape (`Writes`/`Plan`) and adds
  `Manifest`; non-dry-run `build` no longer writes `stages/*.sh` wrappers or `switch-smapi/`
  contribution copies (it executes the canonical scripts instead). `plan` is unchanged except
  `--version <value>` now overrides the planned version.

---

## 6. Addendum (2026-12-21): NSP stage, `build --nsp`, `doctor` NSP checks and `--zip`

**Scope:** `src/StardewMAPI.Nx.Cli/`, `tests/StardewMAPI.Nx.Cli.Tests/`, this document. No
`scripts/*`, `stage_nsp.sh`, GamePatcher/Baking/Host or other docs were modified. No keys or game
files were added to the repo; no SD/MTP access.

### 6.1 `stardewmapi-nx nsp`

Runs `scripts/stage_nsp.sh` (directly, or wrapped in the toolchain Docker image on non-Linux hosts
by default) and publishes `<output>/StardewMAPI-nx-<version>.nsp` + `nsp-manifest.json` (written by
the stage script). Log: `<workdir>/logs/nsp.log`.

```text
stardewmapi-nx nsp --workdir <work> --output <out> --keys <prod.keys> [options]
  [--content-dir <dir> | --no-content] [--user-content <dir> ...] [--link-dir <dir>]
  [--title-id <hex>] [--title <name>] [--icon <jpg>] [--key-generation <n>]
  [--hacbrewpack <path>] [--hactool <path>] [--no-mod-data] [--version <v>]
  [--dry-run] [--json [<file>]] [--docker|--no-docker] [--docker-image <img>]
  [--scripts-dir <dir>]
```

The author is always `DreadLord025` (passed as `--author DreadLord025`; there is no `--author`
option). `--version` defaults to `1.00` (CLI constant).

- **Output default:** `--output` → `$STARDEWMAPI_NX_OUT_DIR` → `<workdir>/dist` (the stage script's
  own default), always passed as `--out-dir`. Output inside the repo is refused by preflight
  (`NSP_OUTPUT_IN_REPO`, exit 1) unless `STARDEWMAPI_NX_ALLOW_OUT_IN_REPO=1`.
- **Keys:** `--keys` → `$STARDEWMAPI_NX_PROD_KEYS` → `$STARDEWMAPI_NX_KEYS` → `~/.switch/prod.keys`.
  Only the resolved path is passed to the stage (or `/keys/prod.keys` in Docker); the CLI never
  reads key contents and stores no key path in manifests. Missing/unreadable keys →
  `NSP_KEYS_NOT_FOUND` (exit 1); a key path inside the repo → `NSP_KEYS_IN_REPO` (exit 1).
- **Content:** default `<workdir>/build/prepare/game/Content`; `--content-dir` overrides;
  `--no-content` passes `--no-content` (structure-only smoke NSP). Existing directory without
  `ContentHashes.json` → `NSP_CONTENT_INVALID` (exit 1); missing dir → `NSP_CONTENT_NOT_FOUND`
  (exit 1). **In `build --nsp`, the default Content dir is not validated when the `prepare` stage
  will run in the same invocation** (it is about to create it); explicit `--content-dir` and runs
  where `prepare.json` already exists (prepare skipped) are validated immediately.
- **Icon:** default `<repo>/scripts/nsp/icon-256.jpg` (not passed, stage resolves); explicit
  `--icon` missing → `NSP_ICON_NOT_FOUND` (exit 1). Other preflight codes: `NSP_TITLE_ID_INVALID`,
  `NSP_KEY_GENERATION_INVALID`, `NSP_LINK_DIR_NOT_FOUND`, `NSP_USER_CONTENT_NOT_FOUND`,
  `NSP_HACBREWPACK_NOT_FOUND`, `NSP_HACTOOL_NOT_FOUND` (exit 1); missing stage script /
  Docker repo / `--scripts-dir` with Docker → exit 3 (`STAGE_SCRIPT_NOT_FOUND`,
  `DOCKER_REPO_REQUIRED`, `DOCKER_SCRIPTS_UNSUPPORTED`, `SCRIPTS_DIR_NOT_FOUND`).
- **Arguments:** `--workdir`, `--out-dir`, `--version` (default `1.00`), `--keys`, `--no-content`
  or `--content-dir`, `--user-content` (repeatable), `--link-dir`, `--icon` (only when explicit),
  `--title`, `--author DreadLord025` (always), `--title-id` (normalized lower-case, default `0100535444570000`),
  `--key-generation` (default 1), `--hacbrewpack`/`--hactool` (explicit option or env),
  `--no-mod-data` (only when requested). Stage defaults handle link/prepare/patch/bake dirs and the
  default icon (`scripts/nsp/icon-256.jpg`).
- **Docker wrapping:** `nsp` is handled like `aot`/`link` (`ShouldUseDocker`: auto on non-Linux
  hosts when using the repo `scripts/`, `--docker` forces, `--no-docker` disables). Container argv:
  `-v <repo>:/repo:ro -v <workdir>:/workdir` plus extra read-only/read-write mounts for paths
  outside repo/workdir:
  - output dir → `/nsp-out` (rw) when outside `<workdir>`; `--out-dir` translated;
  - `prod.keys` file → `/keys/prod.keys:ro`, passed as `--keys /keys/prod.keys`;
  - explicit `--content-dir` → `/nsp-input/content:ro`;
  - explicit `--icon` → `/nsp-input/icon<ext>:ro`, `--link-dir` → `/nsp-input/link:ro`,
    `--user-content` dirs → `/nsp-input/user-content-<n>:ro`, `--hacbrewpack`/`--hactool` →
    `/nsp-input/hacbrewpack|hactool:ro`;
  - `-e STARDEWMAPI_NX_WORKDIR=/workdir`, image, `/bin/bash /repo/scripts/stage_nsp.sh`.
  Paths under repo/workdir are translated to `/repo/...` and `/workdir/...` (only absolute
  arguments are translated; flags/values are untouched).
- **Exit codes / output:** stage exit code is propagated (0/1/3, other failures as returned);
  process start failure = 3; preflight failure = highest error code; `--dry-run` prints the planned
  command and writes nothing (exit 0); `--json [<file>]` emits `NspResultDocument`
  (`Success`, `DryRun`, `Workdir`, `OutputDir`, `PackageVersion`, `TitleId`, `NoContent`, `Command`,
  `Docker`, `Log`, `ExitCode`, `Error`, `Tail`, `Artifacts[]`, `Warnings[]`, `Errors[]`).
  If the stage exits 0 but no NSP exists, the CLI reports an error (exit 1). Artifacts: `nsp`
  and `nsp-manifest` (the `--zip` NSP archive option was removed in §7).

### 6.2 `build --nsp`

- `--nsp` appends an `nsp` stage at order 7, after `package`; without it the
  plan/manifest keep the existing 6 stages. Everything before `nsp` (including `bake`/`package`
  when mods are present) runs first; `prepare` is skipped only when `prepare.json` already exists
  (`--fresh` reruns it). `--from-stage`/`--skip` do not exist (§7).
- The NSP stage receives the same arguments as §6.1 (plus `--workdir`, `--out-dir <output>`,
  `--version`), uses the same preflight and key hygiene, and is Docker-wrapped on non-Linux hosts
  (output dir mounted at `/nsp-out` when outside the workdir).
- Failures stop the pipeline and propagate the stage exit code (log tail printed/recorded as for
  other stages); preflight failures abort before any stage.
- `build-manifest.json` additions: top-level `ContentRoot` (effective `stage_patch.sh
  --content-root`, null when disabled) and the `Nsp` object (`Requested`, `Status`, `TitleId`,
  `NoContent`, `ContentRoot`, `PatchContentRootMode`, `NspPath`, `Bytes`, `Sha256`,
  `ManifestPath`) plus the `nsp` stage record and `nsp` / `nsp-manifest` artifacts (path, bytes,
  SHA-256); `PatchContentRootMode` is read from `patch.json` `contentRoot.mode` (§6.6). If the
  stage exits 0 without producing the NSP: `[NSP_NOT_PRODUCED]` error, exit 1. (`ZipPath`,
  `ZipBytes`, `ZipSha256`, the `nsp-zip`/`zip` artifacts and `--zip` were removed in §7.)
- `--dry-run` lists the planned `nsp` stage/command (including Docker mounts) in the manifest,
  writes nothing and tolerates missing preflight inputs as warnings.

### 6.3 `doctor` NSP checks

New read-only checks (ok/warn/skipped, never fatal; existing checks unchanged):

| Id | Title | Checks |
| --- | --- | --- |
| `nsp-files` | NSP packaging files | `scripts/stage_nsp.sh`, `scripts/nsp/npdm.json`, `scripts/nsp/icon-256.jpg`, `scripts/build_hacbrewpack.sh` present. |
| `nsp-toolchain` | NSP toolchain tools | `elf2nso`/`npdmtool` on host PATH (or DEVKITPRO/devkitPro dirs); when absent, probes the `stardewmapi-nx-toolchain:20260219-rel3` Docker image. Optional `nacptool`/`hactool` reported. |
| `nsp-hacbrewpack` | hacbrewpack (NSP) | explicit `--hacbrewpack`/`STARDEWMAPI_NX_HACBREWPACK` → PATH → `<workdir>/toolchain/hacbrewpack` → `/opt/devkitpro/tools/bin/hacbrewpack` (Windows `C:\devkitPro\tools\bin`). Hint: `scripts/build_hacbrewpack.sh` or rebuild the toolchain image. |
| `nsp-keys` | NSP prod.keys | resolves path; checks exists/readable, outside repo, and required key **names** only (`header_key` or `header_kek_source`+`header_key_source`; `key_area_key_application_00` or the three derivation sources). Values are never read into output/logs. |
| `nsp-content` | NSP Content dir | `--content-dir` or `<workdir>/build/prepare/game/Content`: `ContentHashes.json` present and recursive file count vs 3,561 expected (1.6.15). `skipped` before prepare ran; `warn` when prepare exists but Content is missing/incomplete. |
| `nsp-content-root` | NSP content-root | `<workdir>/build/patch/patch.json` `contentRoot.mode`: `ok` when `romfs`, `warn` when another mode (e.g. `skipped`/`custom`) or the `contentRoot` block is missing/unreadable, `skipped` when `patch.json` does not exist yet (§6.6). |
| `nsp-output` | NSP output dir | `--output`/`$STARDEWMAPI_NX_OUT_DIR`/`<workdir>/dist`: outside repo (warn inside unless `STARDEWMAPI_NX_ALLOW_OUT_IN_REPO=1`) and writability probe (temp file created/deleted in the nearest existing dir). |

New doctor options: `--workdir`, `--keys`, `--content-dir`, `--output` (plus `STARDEWMAPI_NX_PROD_KEYS`
etc. env fallbacks). `--help` (general, `build`, `doctor`, new `nsp` topic) documents all NSP options.

### 6.4 Verification (2026-12-21, Windows host)

| Check | Result |
| --- | --- |
| `dotnet build StardewMAPI-nx.sln -c Release --nologo -v q` | **0 warnings, 0 errors** (44.5 s; whole solution built clean) |
| `dotnet test tests\StardewMAPI.Nx.Cli.Tests\StardewMAPI.Nx.Cli.Tests.csproj -c Release --nologo` | **117 passed / 0 failed** after §6.6 (was 101 before: 70 existing + 31 NSP tests + 16 content-root tests; details in §6.6) |
| Real `nsp --no-content --keys <temp> --dry-run --json -` | exit 0; Docker-wrapped command with `/workdir`, `/nsp-out`, `/keys/prod.keys:ro` mounts and translated args; no dirs created |
| Real `build --nsp --no-content --keys <temp> --dry-run --json -` | exit 0; 7 stages (`nsp` planned, Docker true); same container argv/mounts; `Nsp.Requested=true`, `Status=planned` |
| Real `doctor --workdir <temp> --keys <temp> --output <temp>` | new rows render: `nsp-files OK 4/4`, `nsp-toolchain OK (Docker image provides elf2nso/npdmtool)`, `nsp-hacbrewpack WARN`, `nsp-keys OK`, `nsp-content SKIPPED`, `nsp-output OK`; exit 0 (no FAIL) |
| `nsp <invalid>` / preflight error paths | covered by tests: missing keys/content/icon → exit 1; missing `stage_nsp.sh` → exit 3; keys/output inside repo → preflight error |

Not executed here: a real in-container `stage_nsp.sh` run from the CLI (NSP build is handled
serially by the coordinator; the CLI side is verified by dry-run Docker argv and fake-script
execution) or a hardware install test (see §6.6 for the later content-root wiring).

### 6.5 Remaining gaps

- **`stage_patch.sh --content-root` / GamePatcher `nsp-content-root`**: merged on main `ada1b78`
  and wired through the CLI in §6.6 (`build --nsp` defaults to `--content-root romfs:/Content`).
  Remaining: relink/e2e NSP with Content-in-RomFS + hardware install test (separate step).
- **Zip removed (2026-12-22, §7):** `stage_package.sh --zip`, the CLI `--zip` option and the
  built-in NSP zip writer no longer exist.
- **NSP Content default during `build --nsp`** is validated by the stage script itself at run time
  when `prepare` runs in the same invocation; if `prepare` succeeds but produces no Content, the
  `nsp` stage fails with its own exit 1 and log tail.
- **`STARDEWMAPI_NX_BUILD_DIR` + Docker:** NSP default stage dirs inside the container derive from
  `/workdir/build` (same existing limitation as `aot`/`link`); pass explicit
  `--content-dir`/`--link-dir` or mount paths outside the workdir to override.
- **No hardware/SD/MTP** work and no real NSP build were performed in this CLI change.

### 6.6 Content-root wiring (2026-12-21, main `ada1b78`)

`scripts/stage_patch.sh` now accepts `--content-root [ROOT]` (default ROOT `romfs:/Content`;
enables the GamePatcher `nsp-content-root` pass, writes `patch.json` `contentRoot { mode, root }`
where `mode` is `romfs` for `romfs:*` roots and `custom` otherwise, `skipped` when omitted), and
`scripts/stage_nsp.sh` records `patch.json` `contentRoot` into `nsp-manifest.json` (`contentRoot`)
and warns when Content is embedded but `patch.json` `contentRoot.mode != "romfs"`.
**An NSP with embedded Content needs the `nsp-content-root` pass**: the launcher sets
`STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content` and the patched `GameRunner..ctor` reads that root
(falling back to `"Content"` on NRO/SD builds) while `LocalizedContentManager.GetContentRoot()`
returns `/switch/StardewMAPI-nx/Content` for the SD `ContentHashes.json` mirror. A plain NRO/SD build must not
enable it.

**CLI options** (`build` and `plan`):

| Option | Behaviour |
| --- | --- |
| `--content-root [ROOT]` | Optional value (same parsing as stage_patch: `--content-root` alone → `romfs:/Content`; `--content-root ROOT` or `--content-root=ROOT` → ROOT). Passes `--content-root ROOT` to `stage_patch.sh`. Works with or without `--nsp` (explicit opt-in for custom roots). |
| `--no-content-root` | Disables the pass (no `--content-root` argument), even with `--nsp`. Mutually exclusive with `--content-root` (parse error, exit 2). |
| (neither) | With `--nsp` the effective root defaults to `romfs:/Content`; without it, it is disabled (null). |

Effective root = `--no-content-root` → null; else explicit `--content-root` value; else
`romfs:/Content` when NSP is requested; else null. Values are validated before running (mirrors
`stage_patch.sh`: non-empty, no whitespace/control characters, ≤ 255 chars → `[CONTENT_ROOT_INVALID]`,
exit 1; dry-run reports it as a warning). The value is not path-translated for Docker (it is an
in-game root such as `romfs:/Content`, not a host path).

**Recording / preflight / warnings:**

- `build-plan.json`: `Plan.ContentRoot` (effective root or null); the planned `patch` stage
  arguments/command include `--content-root <root>` when enabled (`plan --nsp` records the default).
- `build-manifest.json`: top-level `ContentRoot`; `Nsp.ContentRoot` (same) and
  `Nsp.PatchContentRootMode` (read from `<workdir>/build/patch/patch.json` after the run; null when
  patch.json/block is absent). Planned patch arguments include `--content-root <root>` in
  `--dry-run`.
- **Plan-time warnings** (when the `nsp` stage will run and Content is embedded):
  - `--no-content-root` with `--nsp` → `[NSP_CONTENT_ROOT_DISABLED]`;
  - custom root not under `romfs:` → `[NSP_CONTENT_ROOT_CUSTOM]` (stage_patch would record `custom`
    and `stage_nsp.sh` expects `romfs` for embedded Content).
- **Post-run check** (`build --nsp` after the `nsp` stage completes, without `--no-content`): reads
  `patch.json` `contentRoot.mode`; records it in `Nsp.PatchContentRootMode`; if it is not `romfs`
  and no plan-time content-root warning was already emitted, adds `[NSP_CONTENT_ROOT_NOT_ROMFS]`
  (or `[NSP_CONTENT_ROOT_NOT_RECORDED]`) as a warning (not an error; `stage_nsp.sh` also warns in
  `logs/nsp.log`). `--no-content` skips the warning.
- **Standalone `nsp`**: before running, checks `<workdir>/build/patch/patch.json` when Content is
  embedded and adds the same warning to its result (JSON `Warnings` / human output); it never runs
  `stage_patch`.
- **`doctor`**: new `nsp-content-root` check reads `<workdir>/build/patch/patch.json`:
  `skipped` when absent, `ok` when `contentRoot.mode == "romfs"`, `warn` with hint otherwise
  (missing block/unreadable or mode `skipped`/`custom`).

**Patch-stage flow:** `build` always runs `stage_patch` in order (prepare is the only stage skipped
automatically, when `prepare.json` already exists), so `--nsp` passes the default
`--content-root romfs:/Content` to the patch stage and the post-run check reads the
`patch.json` that stage produced. Standalone `nsp` never runs `stage_patch`; it checks the
existing `patch.json` and warns when the pass is missing or not `romfs`. The former
`--from-stage`/`--skip` flows were removed on 2026-12-22 (§7).

**Usage:**

```text
# NSP build: content-root defaults to romfs:/Content and is passed to stage_patch
stardewmapi-nx build --game-dir <game> --workdir <work> --output <out> --nsp --keys <prod.keys> --dry-run

# custom root (stage_patch records mode=custom unless it starts with romfs:; stage_nsp warns)
stardewmapi-nx build --game-dir <game> --workdir <work> --output <out> --nsp --content-root romfs:/AltContent --keys <prod.keys>

# plain NRO/SD build with the pass explicitly enabled
stardewmapi-nx build --game-dir <game> --workdir <work> --output <out> --content-root romfs:/Content

# NSP with Content embedded but without patching the ELF (explicit opt-out)
stardewmapi-nx build --game-dir <game> --workdir <work> --output <out> --nsp --no-content-root --keys <prod.keys>
```

**Verification (2026-12-21; historical — some flags named here were removed on 2026-12-22, see §7):**

| Check | Result |
| --- | --- |
| `dotnet build src\StardewMAPI.Nx.Cli\StardewMAPI.Nx.Cli.csproj -c Release --nologo` | **0 warnings, 0 errors** |
| `dotnet test tests\StardewMAPI.Nx.Cli.Tests\StardewMAPI.Nx.Cli.Tests.csproj -c Release --nologo` | **117 passed / 0 failed** (101 existing + 16 new: default/custom/disabled content-root pass-through, plain build omits it, explicit opt-in, `--from-stage patch --nsp`, dry-run manifest, `--from-stage nsp` patch.json warnings and mode recording, missing patch.json warning, invalid root preflight, standalone `nsp` patch.json warnings, doctor `nsp-content-root`, `ResolveContentRoot`/`ValidateContentRoot`/`PatchContentRoot` unit checks, parser optional-value/conflicts, `plan` recording + patch stage args, `StageScripts` args, help/GUI flag detection) |
| Real `build --nsp --content-root /custom/Content --dry-run --json -` | exit 0; planned patch stage arguments include `--content-root /custom/Content`; `Manifest.ContentRoot=/custom/Content`; `[NSP_CONTENT_ROOT_CUSTOM]` warning |
| Real `build --nsp --no-content --dry-run --json -` (no content-root flag) | planned `patch` command includes `--content-root romfs:/Content`; `ContentRoot=romfs:/Content`; `Nsp.ContentRoot=romfs:/Content` |
| Help/GUI | `build --help` advertises `--content-root` / `--no-content-root` (matches `StardewMAPI.Nx.Gui.Core` `CliCapabilities.HasFlag("--content-root")`); `plan --help`, general `--help` and the `nsp` topic updated |

**GUI (`StardewMAPI.Nx.Gui.Core`):** `BuildArguments` already emits `--content-root <value>` when
the user supplies a content root and `CliCapabilities.ParseBuildHelp` detects `--content-root`;
that check now passes against the updated `build --help`. Because the CLI defaults the root to
`romfs:/Content` for `--nsp` even when the flag is absent, GUI NSP builds get the pass without
GUI changes. Follow-up (outside CLI scope): optionally prefill `GuiSettings.ContentRoot` with
`romfs:/Content` when NSP output is selected (or label the field default) and add a
`--no-content-root` toggle if the GUI needs to override; `Preflight.CheckContentRoot` currently
reports "Supported by the CLI (optional; e.g. romfs:/Content)".

**Remaining gaps:** no real `stage_patch`/`stage_aot`/`stage_link`/`stage_nsp` end-to-end or
hardware install test was run in this change (dry-run + fake-script tests only); custom roots not
under `romfs:` produce `patch.json` mode `custom`, which `stage_nsp.sh` warns about when Content is
embedded (by design of the script, kept as a CLI warning); standalone `nsp` relies on a previously
produced `patch.json` (the CLI warns when it is missing or not `romfs`).

---

## 7. Addendum (2026-12-22): CLI cleanup — fixed author, default version `1.00`, no zip/from-stage, Full AOT inputs

**Scope:** `src/StardewMAPI.Nx.Cli/`, `src/StardewMAPI.Nx.Packaging/`,
`scripts/stage_{prepare,patch,bake,link,package,nsp}.sh` (author/version defaults; zip and
git-describe fallbacks removed), `tests/StardewMAPI.Nx.Cli.Tests/`,
`tests/StardewMAPI.Nx.Packaging.Tests/`, `scripts/README.md`, this document. No
`src/StardewMAPI.Nx.Gui/**` changes. No game/mod files were added to the repository.

### 7.1 CLI contract (current)

| Area | Behaviour |
| --- | --- |
| Removed options | `--author`, `--zip`, `--from-stage <stage>`, `--skip <stage[,...]>` — rejected with `Unknown option '...'` / exit **2** on `build`, `plan` (and `nsp` where `--zip`/`--author` were accepted). |
| Author | Always `DreadLord025`: the CLI always passes `--author DreadLord025` to `stage_nsp.sh`; NSP results print `DreadLord025`; `stage_link.sh`/`stage_nsp.sh` default `AUTHOR=DreadLord025`; `stage_link.sh` writes `"author": "DreadLord025"` into `link-manifest.json`; Packaging metadata has no author field. |
| Version | Default `1.00`: `CliInfo.Version = "1.00"` (CLI default for `build`/`plan`/`nsp`/`version` output); `stage_prepare.sh`, `stage_bake.sh`, `stage_package.sh`, `stage_link.sh` and `stage_nsp.sh` fall back to `1.00` when `--version`/manifest/env are unspecified; `SdPayloadBuilder.DefaultToolVersion = "1.00"` (`--tool-version` overrides). The `git describe` / `0.0.0-dev` fallbacks were removed. `--version <value>` still overrides in the CLI and stage scripts. |
| Zip | Removed everywhere: CLI `--zip` (`build`, `nsp`), the stdlib `CreateNspZip` writer, `nsp-zip` artifact and `ZipPath`/`ZipBytes`/`ZipSha256` manifest fields; `stage_package.sh --zip/--no-zip`, the `zip -r` branch and the `zip` manifest field. |
| Stage skipping | Removed: `build` always plans/executes `prepare → patch → [bake] → aot → link → package [→ nsp]` in order; no `--from-stage`/`--skip` planning or execution and no `AOT_MODE_IGNORED` warning. The automatic prepare skip (existing `prepare.json`; `--fresh` reruns with `--clean`) and bake skip (no mods supplied or `--no-bake`) remain. `--dry-run` still plans without writing or executing. |
| AOT inputs | Added `--full-aot-inputs` and `--minimal-aot-inputs` (mutually exclusive: both together → exit **2**, `Options '--full-aot-inputs' and '--minimal-aot-inputs' are mutually exclusive.`). Default = minimal: `BuildOrchestrator` appends `--minimal-aot-inputs` to `stage_bake.sh`; `--full-aot-inputs` **omits** it (full SMAPI dependency closure). `stage_aot.sh` keeps `--extra-library-trim` when baked. |
| NSP icon | Default unchanged: `<repo>/scripts/nsp/icon-256.jpg` (not passed; stage_nsp resolves it); `--icon <path>` kept. |

Real CLI checks (`src/StardewMAPI.Nx.Cli/bin/Release/net11.0/stardewmapi-nx.dll`, prepared workdir
with `prepare.json` + `build/prepare/mods`, `--no-docker --no-content-readers --dry-run --json -`):
exit 0, `Version=1.00`, stages `prepare` skipped ("prepare stage already present"), `patch`/`bake`/
`aot`/`link`/`package` planned; `--full-aot-inputs` → bake arguments have no `--minimal-aot-inputs`;
`--minimal-aot-inputs` → bake arguments end with `--minimal-aot-inputs`; aot arguments include
`--extra-assemblies-dir <work>/build/bake/aot-inputs --extra-library-trim`; no output/work files
written. `--from-stage link`, `--skip package`, `--zip`, `--author X` (build and nsp) each return
exit 2 `Unknown option`; both AOT flags together return exit 2 `mutually exclusive`.

### 7.2 Full vs minimal `stage_bake.sh` measurement (2026-12-22)

Commands (Git Bash; scratch under `C:/Users/DreadLord/AppData/Local/Temp/opencode/cli-full-bake`):

```sh
bash scripts/stage_bake.sh \
  --prepare-dir C:/Users/DreadLord/Downloads/Nintendo/build-final/final/work/build/prepare \
  --output-dir C:/Users/DreadLord/AppData/Local/Temp/opencode/cli-full-bake/measure-minimal \
  --clean --minimal-aot-inputs
bash scripts/stage_bake.sh \
  --prepare-dir C:/Users/DreadLord/Downloads/Nintendo/build-final/final/work/build/prepare \
  --output-dir C:/Users/DreadLord/AppData/Local/Temp/opencode/cli-full-bake/measure-full \
  --clean
```

Both exited 0 with the same mod (NPCMapLocations 3.5.2, 1 assembly mod): Newtonsoft patch
`Applied`/verified (708,096 B `84608be2c7a4…7ae1`), ModContent patch `Applied`/verified
(934,400 B `5c0a312cd8fa…b32`), `BakedMods.dll` 27,648 B `4237e86c7736…`.

| Mode | `bake.json.aotInputs.mode` | aot-inputs files | aot-inputs bytes |
| --- | --- | ---: | ---: |
| minimal (`--minimal-aot-inputs`) | `minimal` | 8 | 2,078,720 |
| full (stage_bake default; CLI `--full-aot-inputs`) | `full` | 14 | 3,358,568 |
| difference (6 optional SMAPI deps) | | +6 | +1,279,848 |

Files in minimal: `BakedMods.dll` 27,648; `StardewModdingAPI.dll` 934,400;
`SMAPI.Toolkit.dll` 157,184; `SMAPI.Toolkit.CoreInterfaces.dll` 13,824; `Newtonsoft.Json.dll`
708,096; `TMXTile.dll` 52,224; `StardewMAPI.Nx.ModContent.dll` 23,552; `NPCMapLocations.dll`
161,792.

Extra DLLs only in full (`smapi-dependency` role):

| DLL | Bytes |
| --- | ---: |
| `Markdig.dll` | 481,280 |
| `Mono.Cecil.dll` | 361,472 |
| `System.Net.Http.Formatting.dll` | 189,360 |
| `Newtonsoft.Json.Bson.dll` | 97,720 |
| `Mono.Cecil.Pdb.dll` | 90,112 |
| `Pathoschild.Http.Client.dll` | 59,904 |
| **Total** | **1,279,848** |

**Recommendation: keep the CLI default minimal.** The Full set is safe to expose (it is a
documented opt-in and the CLI keeps `stage_aot.sh --extra-library-trim`), but it should not be
the default for the general CLI:
- The minimal + trim mods pipeline already runs close to the linker/NRO ceilings: 81 modules,
  AOT `.text` 121,296,128 B, NRO 265,459,488 B (later 266,351,552 B) with 0.91–2.53 MiB CALL26
  headroom and only a few MiB below NeXium 0.1.0's 256 MiB loader cap (`mods-link-budget.md` §1, §8).
- The full dependency closure was the old default and produced the 105-module set: 368,701/369,520
  methods, AOT `.text` 149,034,568 B → GNU ld `R_AARCH64_CALL26` overflow; LLD links it only at
  325,190,424 B, above NeXium's 256 MiB cap (`mods-link-budget.md` §1, §4.3).
- The six extras add +1,279,848 B of inputs and root optional SMAPI subsystems (Mono.Cecil offline
  rewriter, Markdig/Http.Client update checks, Newtonsoft Bson/Formatting). With `--extra-library-trim`
  ILLink drops unreferenced reference libraries, so for a typical mod like NPCMapLocations Full and
  Minimal trim to nearly the same module set; Full helps only mods that actually reference those
  optional SMAPI dependencies, and in that case it grows the AOT/link output toward the CALL26 and
  NeXium limits. There is no measured performance gain to justify making it the CLI default.
- If the GUI defaults to Full and passes `--full-aot-inputs`, keep the CLI default minimal and
  treat Full as the opt-in path; watch `aot-manifest.json` `budget` / `link-manifest.json` `call26`
  headroom for mods that reference optional SMAPI deps.

### 7.3 Verification (2026-12-22)

| Check | Result |
| --- | --- |
| `dotnet build StardewMAPI-nx.sln -c Release --nologo` | **0 warnings, 0 errors** |
| `dotnet test tests/StardewMAPI.Nx.Cli.Tests/StardewMAPI.Nx.Cli.Tests.csproj -c Release --no-build` | **126 passed / 0 failed** (adds removed-option, `--full-aot-inputs`/`--minimal-aot-inputs`, default author/version and help assertions) |
| `dotnet test tests/StardewMAPI.Nx.Packaging.Tests/StardewMAPI.Nx.Packaging.Tests.csproj -c Release --no-build` | **32 passed / 0 failed** (adds default `ToolVersion == "1.00"`) |
| `bash -n scripts/stage_prepare.sh scripts/stage_bake.sh scripts/stage_link.sh scripts/stage_package.sh scripts/stage_nsp.sh` | clean |
| Real CLI dry-run (`--full-aot-inputs`, `--minimal-aot-inputs`) and removed-option checks | see §7.1 |
| Real `stage_bake.sh` minimal vs full in scratch | both exit 0; numbers in §7.2 |

Note: `dotnet test StardewMAPI-nx.sln -c Release --no-build` still reports one pre-existing,
unrelated failure in `StardewMAPI.Nx.Proxies.Tests.GeneratorTests.Generate_SourceIsDeterministic`
(generated source contains CRLF on this Windows checkout); it is outside this change and was not
modified. Out-of-scope docs (`docs/ARCHITECTURE.md`, `README*.md`) still mention the removed
`--zip`/`--from-stage`/`--author` options and the GUI Full-AOT state.
