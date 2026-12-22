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
The standalone `stardewmapi-nx nsp` command, `build --nsp`, `doctor` NSP checks and the built-in
NSP zip are described in §6 (2026-12-21).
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
  ├─ 3 bake      scripts/stage_bake.sh      (only when mod folders are present and --no-bake is not set)
  ├─ 4 aot       scripts/stage_aot.sh       --game-dir <work>/build/patch/game/managed [--extra-assemblies-dir <work>/build/bake/aot-inputs]
  ├─ 5 link      scripts/stage_link.sh      --version <v> [+ DEFAULT_ASSEMBLY=/BakedMods.dll when baked, hook env]
  └─ 6 package   scripts/stage_package.sh   --nro <work>/build/link/StardewMAPI-nx.nro --out-dir <out> [--zip]
                                              [--bake-dir <work>/build/bake --mods-dir <work>/build/prepare/mods]
     └─ 7 nsp    scripts/stage_nsp.sh       [only with --nsp] --workdir <work> --out-dir <out> --version <v> --keys <path>
                                              [--content-dir <dir> | --no-content] [--title-id <id> --title <t> --author <a>
                                              --icon <jpg> --key-generation <n> --link-dir <dir> --user-content <dir> ...]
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
| `--workdir`, `--output` / `--out-dir` / `-o` | Work/cache root and output dir (manifest, package manifest, `sdcard/`, zip). |
| `--monogame-dll` | Compatibility `MonoGame.Framework.dll` for patch/bake/ContentReaders generation (default `native/monogame-compat/out/MonoGame.Framework.dll` when present). |
| `--content-readers` | Explicit `ContentReaders.dll` (forwarded to patch; no generation). |
| `--no-content-readers` | Disable generation and the patch `--content-readers` argument. |
| `--content-readers-cli` | Override `stardewmapi-nx-content-readers.dll` (a `.dll` runs via `dotnet`, `.sh` via bash, anything else directly; used by tests). |
| `--smapi-dll` / `--smapi-dir` | No-JIT SMAPI for bake (default repo `external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release`). |
| `--build-harmony` | Forwarded to `stage_bake.sh`. |
| `--no-bake` | Skip bake/extras even with mods present. |
| `--fresh` | Run prepare with `--clean` even when `prepare.json` exists. |
| `--aot-mode <fast\|optimized>` | AOT profile for the `aot` stage: `fast` (default) leaves `stage_aot.sh` on standard Mono AOT; `optimized` appends `--llvm --aot-dedup` (LLVM 19 AOT + Mono generic-instance dedup; much slower compile, smaller/faster code; the default Release SDK image bundles LLVM). Recorded as `AotMode` in `build-plan.json` / `build-manifest.json`; warns when the aot stage is skipped. |
| `--from-stage <prepare\|patch\|bake\|aot\|link\|package\|nsp>` | Skip all earlier stages. |
| `--skip <stage[,stage...]>` | Skip named stages (repeatable). |
| `--version <value>` | Version string for stage manifests/package (default CLI version `0.1.0`). |
| `--zip` | Forward `--zip` to `stage_package.sh`; with `--nsp` (or the `nsp` command) also create `StardewMAPI-nx-<version>-nsp.zip` with the built-in zip writer (§6). |
| `--nsp` | build: append the `nsp` stage after `package`. |
| `--content-root [ROOT]` / `--no-content-root` | build/plan: pass `--content-root ROOT` to `stage_patch.sh` (default ROOT `romfs:/Content`; implied by `--nsp` / `--from-stage nsp`) or disable it even with `--nsp`; plain NRO/SD builds omit it by default (§6.6). |
| `--keys <path>`, `--content-dir <dir>`, `--no-content`, `--user-content <dir>`, `--link-dir <dir>`, `--title-id <hex>`, `--title <name>`, `--author <name>`, `--icon <path>`, `--key-generation <n>`, `--hacbrewpack <path>`, `--hactool <path>`, `--no-mod-data` | NSP stage inputs forwarded to `stage_nsp.sh` (§6). |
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
| `2` | Argument parse error (e.g. invalid `--from-stage`/`--skip`, conflicting `--docker`/`--no-docker`). |
| `3` | Missing prerequisite before/at start: tool DLL, stage script, SMAPI, ContentReaders CLI, Docker host `bash` could not start. |
| other | The failing stage's exit code is propagated (e.g. `7` from a failing script); check failure always surfaces as `1`. |

---

## 2. `build-manifest.json`

Written to `<output>/build-manifest.json` (and `build-plan.json` is kept next to it). Real
excerpt from `build --from-stage package --version 0.1.0-cli-e2e` (paths abbreviated):

```json
{
  "Schema": "stardewmapi-nx.build/1",
  "Generator": "stardewmapi-nx",
  "GeneratorVersion": "0.1.0",
  "Command": "build",
  "Success": true,
  "DryRun": false,
  "Version": "0.1.0-cli-e2e",
  "Workdir": "C:\\...\\e2e\\work",
  "OutputDir": "C:\\...\\e2e\\out",
  "RepoRoot": "C:\\...\\StardewMAPI-nx",
  "GameDir": null,
  "ModsRoots": [],
  "ModsPresent": false,
  "Bake": false,
  "MonogameDll": "C:\\...\\native\\monogame-compat\\out\\MonoGame.Framework.dll",
  "Smapi": "C:\\...\\external\\Switch-Smapi\\upstream\\SMAPI\\src\\SMAPI\\bin\\Release",
  "DockerImage": null,
  "Warnings": ["[GAME_PATH_NOT_PROVIDED] ...", "[OVERLAY_NOT_FOUND] ..."],
  "Errors": [],
  "ContentReaders": { "Mode": "skipped", "Path": null, "SkipReason": "patch stage skipped", "Command": [] },
  "Stages": [
    { "Name": "prepare", "Order": 1, "Status": "skipped", "SkipReason": "skipped by --from-stage package", "Script": "scripts/stage_prepare.sh", "Docker": false },
    { "Name": "patch", "Order": 2, "Status": "skipped", "SkipReason": "skipped by --from-stage package" },
    { "Name": "bake", "Order": 3, "Status": "skipped", "SkipReason": "skipped by --from-stage package" },
    { "Name": "aot", "Order": 4, "Status": "skipped", "SkipReason": "skipped by --from-stage package" },
    { "Name": "link", "Order": 5, "Status": "skipped", "SkipReason": "skipped by --from-stage package" },
    {
      "Name": "package", "Order": 6, "Status": "completed", "Script": "scripts/stage_package.sh",
      "Arguments": ["--workdir", "...", "--nro", "...\\build\\link\\StardewMAPI-nx.nro", "--out-dir", "...\\out", "--version", "0.1.0-cli-e2e"],
      "Command": ["C:\\...\\bash.exe", "C:\\...\\scripts\\stage_package.sh", "..."],
      "Log": "C:\\...\\e2e\\work\\logs\\package.log",
      "DurationMs": 7018, "ExitCode": 0,
      "StartedAt": "2026-12-20T12:50:20.3400909+00:00", "FinishedAt": "2026-12-20T12:50:27.3587115+00:00"
    }
  ],
  "Artifacts": [
    { "Name": "prepare-manifest", "Path": "...\\work\\build\\prepare\\prepare.json", "Bytes": 30, "Sha256": "0fcfc90d..." },
    { "Name": "nro", "Path": "...\\work\\build\\link\\StardewMAPI-nx.nro", "Bytes": 64, "Sha256": "ef2a0757..." },
    { "Name": "package-manifest", "Path": "...\\out\\package-manifest.json", "Bytes": 1039, "Sha256": "bdc986c4..." },
    { "Name": "sdcard-nro", "Path": "...\\out\\sdcard\\switch\\StardewMAPI-nx.nro", "Bytes": 64, "Sha256": "ef2a0757..." },
    { "Name": "sdcard-version", "Path": "...\\out\\sdcard\\stardew\\version.json", "Bytes": 952, "Sha256": "01307f42..." }
  ],
  "StartedAt": "2026-12-20T12:50:20.2460736+00:00",
  "FinishedAt": "2026-12-20T12:50:27.3816499+00:00",
  "DurationMs": 7135
}
```

Stage statuses: `planned` (dry-run), `skipped` (with `SkipReason`), `completed`, `failed`
(with `ExitCode`, `Error`, `Tail` and `Log`; remaining stages become `skipped` with
`"not run: stage '<name>' failed"`). Artifact names: `content-readers`, `prepare-manifest`,
`patch-manifest`, `game-patch-report`, `bake-manifest`, `aot-manifest`, `link-manifest`, `nro`,
`package-manifest`, `sdcard-nro`, `sdcard-version`, `nsp`, `nsp-manifest`, `nsp-zip`, `zip` (only when the file exists).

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
  package-manifest.json              same additions + zip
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

All commands run on the Windows host (DevKitPro MSYS2 bash on `PATH`) on 2026-12-20.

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
  `doctor` NSP checks and the built-in NSP zip. The GamePatcher `nsp-content-root` pass /
  `stage_patch.sh --content-root` is still a separate follow-up (another agent); the CLI does not add
  flags for it (the path is generic).
- **Hardware copy is outside the CLI.** Deploy `sdcard/` with `tools/mtp-tool` (or copy to the
  SD root); the CLI performs no MTP/SD operations.
- **Full real pipeline not executed end-to-end from the CLI in this change.** The real runs
  covered the orchestrator with `--from-stage package` + real `stage_package.sh` and real
  `stage_package.sh` with real bake/NRO artifacts; prepare/patch/bake/aot/link arguments match
  the documented bring-up-v5 commands and are covered by the fake-script orchestration tests.
- **`stage_package.sh --zip` needs `zip` on the host PATH** (absent in the current check environment,
  so the SD-package zip branch is not exercised by a real run; existing script behaviour unchanged).
  The NSP zip (`nsp --zip`, `build --nsp --zip`) uses `System.IO.Compression.ZipFile` and has no
  external `zip` dependency.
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
  [--title-id <hex>] [--title <name>] [--author <name>] [--icon <jpg>] [--key-generation <n>]
  [--hacbrewpack <path>] [--hactool <path>] [--no-mod-data] [--version <v>]
  [--zip] [--dry-run] [--json [<file>]] [--docker|--no-docker] [--docker-image <img>]
  [--scripts-dir <dir>]
```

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
  will run in the same invocation** (it is about to create it); explicit `--content-dir` and
  `--from-stage`/`--skip prepare` runs are validated immediately.
- **Icon:** default `<repo>/scripts/nsp/icon-256.jpg` (not passed, stage resolves); explicit
  `--icon` missing → `NSP_ICON_NOT_FOUND` (exit 1). Other preflight codes: `NSP_TITLE_ID_INVALID`,
  `NSP_KEY_GENERATION_INVALID`, `NSP_LINK_DIR_NOT_FOUND`, `NSP_USER_CONTENT_NOT_FOUND`,
  `NSP_HACBREWPACK_NOT_FOUND`, `NSP_HACTOOL_NOT_FOUND` (exit 1); missing stage script /
  Docker repo / `--scripts-dir` with Docker → exit 3 (`STAGE_SCRIPT_NOT_FOUND`,
  `DOCKER_REPO_REQUIRED`, `DOCKER_SCRIPTS_UNSUPPORTED`, `SCRIPTS_DIR_NOT_FOUND`).
- **Arguments:** `--workdir`, `--out-dir`, `--version` (default CLI version), `--keys`, `--no-content`
  or `--content-dir`, `--user-content` (repeatable), `--link-dir`, `--icon` (only when explicit),
  `--title`, `--author`, `--title-id` (normalized lower-case, default `0100535444570000`),
  `--key-generation` (default 1), `--hacbrewpack`/`--hactool` (explicit option or env),
  `--no-mod-data` (only when requested). Stage defaults handle link/prepare/patch/bake dirs and the
  default icon.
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
  If the stage exits 0 but no NSP exists, the CLI reports an error (exit 1). Artifacts: `nsp`,
  `nsp-manifest`, and `nsp-zip` when `--zip` was used.
- **`--zip`:** creates `<output>/StardewMAPI-nx-<version>-nsp.zip` containing the NSP and
  `nsp-manifest.json`, using `System.IO.Compression.ZipFile` (stdlib; no external `zip` needed).
  The archive path, byte size and SHA-256 are reported in the JSON result/artifacts.

### 6.2 `build --nsp`

- `--nsp` (or `--from-stage nsp`) appends an `nsp` stage at order 7, after `package`; without it the
  plan/manifest keep the existing 6 stages. `--skip nsp` skips it; `--from-stage nsp` runs only the
  NSP stage (link inputs must already exist); everything before `nsp` (including `bake`/`package`
  when mods are present) runs first otherwise.
- The NSP stage receives the same arguments as §6.1 (plus `--workdir`, `--out-dir <output>`,
  `--version`), uses the same preflight and key hygiene, and is Docker-wrapped on non-Linux hosts
  (output dir mounted at `/nsp-out` when outside the workdir).
- Failures stop the pipeline and propagate the stage exit code (log tail printed/recorded as for
  other stages); preflight failures abort before any stage.
- `build-manifest.json` additions: top-level `ContentRoot` (effective `stage_patch.sh
  --content-root`, null when disabled) and the `Nsp` object (`Requested`, `Status`, `TitleId`,
  `NoContent`, `ContentRoot`, `PatchContentRootMode`, `NspPath`, `Bytes`, `Sha256`,
  `ManifestPath`, `ZipPath`, `ZipBytes`, `ZipSha256`) plus the `nsp` stage record and
  `nsp` / `nsp-manifest` / `nsp-zip` artifacts (path, bytes, SHA-256); `PatchContentRootMode` is
  read from `patch.json` `contentRoot.mode` (§6.6). If the
  stage exits 0 without producing the NSP: `[NSP_NOT_PRODUCED]` error, exit 1. With `--zip`:
  `StardewMAPI-nx-<version>-nsp.zip` is created via stdlib (zip error: `[NSP_ZIP_FAILED]`, exit 1);
  the SD-package zip is still requested from `stage_package.sh` via the forwarded `--zip`.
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
- **SD-package zip** remains `stage_package.sh --zip` (requires `zip` on the host PATH); only the
  NSP zip uses the built-in zip writer.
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
| (neither) | With `--nsp` or `--from-stage nsp` the effective root defaults to `romfs:/Content`; without them it is disabled (null). |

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
    and `stage_nsp.sh` expects `romfs` for embedded Content);
  - when the patch stage is skipped in this invocation (`--from-stage nsp`, `--from-stage aot|link|package|nsp`,
    `--skip patch`), the existing `patch.json` is checked: missing/unrecorded →
    `[NSP_CONTENT_ROOT_NOT_RECORDED]`; mode other than `romfs` → `[NSP_CONTENT_ROOT_NOT_ROMFS]`.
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

**`--from-stage` / `--skip patch` flows:** `--from-stage patch --nsp` (and later stages) passes the
default `--content-root romfs:/Content` to the patch stage when it runs. `--from-stage nsp` and
`--skip patch` do not run `stage_patch`, so the previously produced `patch.json`/ELF determines
the result: the CLI records the effective root and reads/warns on the existing `patch.json`
(`PatchContentRootMode`), and `stage_nsp.sh` warns when the mode is not `romfs`. To apply the pass
after a skip, rerun with `--from-stage patch --nsp` (or omit `--skip patch`).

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

**Verification (2026-12-21):**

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
embedded (by design of the script, kept as a CLI warning); `--skip patch` relies on a previously
produced `patch.json` (the CLI warns when it is missing or not `romfs`).
