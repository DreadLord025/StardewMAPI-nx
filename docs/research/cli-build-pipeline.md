# CLI build pipeline (`stardewmapi-nx build`) and SD mod/SMAPI staging

**Status (2026-12-20).** `stardewmapi-nx build` is now a real orchestrator for the canonical
`scripts/stage_*.sh` pipeline (`prepare → patch → [bake] → aot → link → package`) instead of a
scaffold writer; `plan` and `build --dry-run` stay read-only. `scripts/stage_package.sh` stages
the baked-mod SD payload (`stardew/smapi-internal/`, data-only `stardew/Mods/<folder>/`,
`mods-builtin.json` derived from `bake.json`, updated `version.json`/`package-manifest.json`).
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
  ├─ 2 patch     scripts/stage_patch.sh     --clean --monogame-dll <compat> --content-readers <dll> --{gamepatcher,patcher,nativestubs}-dll ...
  ├─ 3 bake      scripts/stage_bake.sh      (only when mod folders are present and --no-bake is not set)
  ├─ 4 aot       scripts/stage_aot.sh       --game-dir <work>/build/patch/game/managed [--extra-assemblies-dir <work>/build/bake/aot-inputs]
  ├─ 5 link      scripts/stage_link.sh      --version <v> [+ DEFAULT_ASSEMBLY=/BakedMods.dll when baked, hook env]
  └─ 6 package   scripts/stage_package.sh   --nro <work>/build/link/StardewMAPI-nx.nro --out-dir <out> [--zip]
                                              [--bake-dir <work>/build/bake --mods-dir <work>/build/prepare/mods]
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
| `--from-stage <prepare\|patch\|bake\|aot\|link\|package>` | Skip all earlier stages. |
| `--skip <stage[,stage...]>` | Skip named stages (repeatable). |
| `--version <value>` | Version string for stage manifests/package (default CLI version `0.1.0`). |
| `--zip` | Forward `--zip` to `stage_package.sh`. |
| `--inputs-dir <dir>` | Link inputs directory (layout: `mgruntime/{lib*.a,include}`, `turbo/{lib,stubs/switch_elf_stubs.c}`, `vulkan-headers`). Mounted at `/inputs:ro` in Docker; sets `MGRUNTIME_LIB_DIR`, `MGRUNTIME_INCLUDE_DIR`, `VULKAN_LIB_DIR`, `VULKAN_HEADERS_DIR`, `EXTRA_SOURCES`, `LAUNCHER_LOG`, `DEFAULT_ASSEMBLY`. |
| `--docker` / `--no-docker` | Force/disable Docker wrapping of `aot`/`link`. Default (`auto`): Docker on non-Linux hosts when using the repo `scripts/` directory, host bash otherwise. |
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
`LAUNCHER_LOG` (host env wins if set). For baked builds `DEFAULT_ASSEMBLY=/BakedMods.dll` is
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
`package-manifest`, `sdcard-nro`, `sdcard-version`, `zip` (only when the file exists).

---

## 3. `stage_package.sh`: mods and SMAPI staging

New options: `--bake-dir PATH` (default `<workdir>/build/bake`), `--mods-dir PATH` (repeatable;
data-only mod folders). Existing `--user-mods` keeps the raw copy (including DLLs).

**Baked-mod mode** is detected by `<bake-dir>/bake.json`:

```text
<out>/sdcard/
  switch/StardewMAPI-nx.nro
  stardew/Content/...                prepared Content + overlays
  stardew/smapi-internal/...         <bake>/smapi-internal (config.json, metadata.json,
                                     blacklist.json, i18n/*.json) — host InternalFilesPath
  stardew/Mods/<folder>/...          mod DATA only: manifest.json, assets/, i18n/, content,
                                     config/data; compiled *.dll and *.pdb are excluded because
                                     the mod assemblies are AOT-compiled into the NRO RomFS
                                     (BakedModEntry.DirectoryPath = sdmc:/stardew/Mods/<folder>)
  stardew/mods-builtin.json          overlay manifest if supplied, else generated from bake.json
  stardew/version.json               + modStaging, builtinMods.source, smapiInternal,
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
| Real `stage_package.sh` with real `smapi-boot/work/build/bake` (19 `smapi-internal` files/113,480 B, real NPCMapLocations 3.5.2 mod data, real `bake.json`) + real `bringup-v5` NRO (`234,897,104 B`, SHA-256 `18d79caa27c44f4f17c63bdea2faa7b7fb1fe938142fdbdbb1e2252b1d9ed8cd`) | exit 0 in 12.5 s; `stardew/smapi-internal/` 19 files; `stardew/Mods/NPCMapLocations/{manifest.json,assets/*,i18n/*}` (no DLLs); `mods-builtin.json` `status: baked`, `Bouhm.NPCMapLocations` → `sdmc:/stardew/Mods/NPCMapLocations`; `version.json`/`package-manifest.json` valid JSON with `modStaging: baked-data-only`, `smapiInternal`, `bakeManifestSha256 3c760418…`; NRO sha matches |
| Minimal fixture `stage_package.sh` (baked: 2 mod folders, 2 smapi-internal files; vanilla: same without bake; baked `--mods-dir` override) | all exit 0; baked staged 0 `*.dll`/`*.pdb` under `Mods`, vanilla kept `NPCMapLocations.dll`, placeholder vs `bake.json` builtin manifest, JSON validated (`JSON OK`) |

Not run on hardware/SD; no MTP access.

---

## 5. Limitations / next steps

- **NSP distribution stage not wired here.** `build` ends at `stage_package.sh` (SD layout +
  optional zip). The separate NSP work (`scripts/stage_nsp.sh`, `scripts/nsp/`) is not invoked
  by the CLI yet; add a stage after `package` when its contract is settled.
- **Hardware copy is outside the CLI.** Deploy `sdcard/` with `tools/mtp-tool` (or copy to the
  SD root); the CLI performs no MTP/SD operations.
- **Full real pipeline not executed end-to-end from the CLI in this change.** The real runs
  covered the orchestrator with `--from-stage package` + real `stage_package.sh` and real
  `stage_package.sh` with real bake/NRO artifacts; prepare/patch/bake/aot/link arguments match
  the documented bring-up-v5 commands and are covered by the fake-script orchestration tests.
- **`--zip` needs `zip` on the host PATH** (absent in the current check environment, so the
  zip branch was not exercised by a real run; existing script behaviour unchanged).
- **Docker wrapping** requires Docker and the `stardewmapi-nx-toolchain:20260219-rel3` image;
  only `<workdir>` and `--inputs-dir` are mounted/translated. Link still requires the launcher
  hooks (`MGRUNTIME_*`, `VULKAN_*`, `EXTRA_SOURCES`) — supply `--inputs-dir` with the
  `mgruntime/`, `turbo/`, `vulkan-headers/` layout (e.g. `bringup-v5/inputs`) or container-visible
  hook env variables.
- **`bake` needs `python3`** on the host (already required by `stage_bake.sh`); `stage_package.sh`
  falls back to a placeholder `mods-builtin.json` with a warning when `python3` is unavailable.
- **Compatibility:** `build --dry-run` keeps the previous JSON shape (`Writes`/`Plan`) and adds
  `Manifest`; non-dry-run `build` no longer writes `stages/*.sh` wrappers or `switch-smapi/`
  contribution copies (it executes the canonical scripts instead). `plan` is unchanged except
  `--version <value>` now overrides the planned version.
