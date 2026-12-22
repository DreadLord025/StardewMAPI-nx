# StardewMAPI-nx Builder (WPF GUI)

Single-window .NET 11 WPF entry point for end users: pick the game folder, mods folder,
`prod.keys`, output folder and options, run the preflight ("Doctor") checks, press **Build**,
and watch the existing CLI (`stardewmapi-nx build ...`) stream its log and stage progress.
No scripts, Docker commands or shell needed from the user.

- `src/StardewMAPI.Nx.Gui/` — WPF app (`StardewMAPI.nx.Builder.exe`, `net11.0-windows`, built-in WPF only, no third-party NuGet packages).
- `src/StardewMAPI.Nx.Gui.Core/` — headless, testable logic library (`net11.0`, no NuGet packages): settings, CLI discovery/capabilities, argument builder, preflight checks, process runner, stage-progress parser, build-manifest reader.
- `tests/StardewMAPI.Nx.Gui.Core.Tests/` — xUnit tests for Core.

## Build & run

```powershell
dotnet build src\StardewMAPI.Nx.Gui\StardewMAPI.Nx.Gui.csproj -c Release --nologo
dotnet test tests\StardewMAPI.Nx.Gui.Core.Tests -c Release --nologo
.\src\StardewMAPI.Nx.Gui\bin\Release\net11.0-windows\StardewMAPI.nx.Builder.exe
```

The GUI starts the CLI as `dotnet <stardewmapi-nx.dll> build ...` with
`STARDEWMAPI_NX_ROOT` set to the detected repo root. The CLI DLL is auto-discovered under
`src\StardewMAPI.Nx.Cli\bin\{Release,Debug}\net11.0\stardewmapi-nx.dll` (or set an override
under **Advanced**). Build the repo solution/CLI first so that DLL and the patch/bake tool CLIs exist.

## What it does

- **Folders**: game folder (validated for `Stardew Valley.exe`, `Stardew Valley.dll`,
  `MonoGame.Framework.dll`, `Content/`), optional mods folder (SMAPI mods; builds are
  SMAPI-only — there is no vanilla build path), output folder, work/cache folder.
- **Output format**: single-file NSP (install from the home menu) or SD package (NRO +
  `sdcard/` layout, optional zip), and the version string (used by both).
- **Build profile (AOT & saves)**:
  - **AOT mode** — `Fast` (default, standard Mono AOT) or `Optimized` (LLVM AOT +
    Mono generic-instance dedup). `Optimized` passes `--aot-mode optimized` to the CLI, which
    runs `stage_aot.sh --llvm --aot-dedup`: the AOT stage takes much longer and produces
    smaller, faster code. Needs a CLI that advertises `--aot-mode` and an LLVM-enabled AOT
    toolchain; the default Release SDK toolchain image (`…-sdk-v9023`) bundles LLVM 19.
  - **Fast JSON saves** (`--json-saves`): generates `SaveSerialization.dll` before patch and
    switches the main save to the typed `SJ01` + zlib JSON format (legacy XML/zlib saves still
    load, `SaveGameInfo` stays XML).
- **Build options**: bake mods when present (`--no-bake` when unchecked), ContentReaders
  generation (`--no-content-readers` when unchecked), `--zip` (SD-card zip; with NSP also
  `StardewMAPI-nx-<version>-nsp.zip` on CLIs that support it), `--fresh`, mod AOT inputs
  (Minimal = CLI default; Full is blocked unless the CLI advertises full AOT inputs), start
  from stage (`--from-stage prepare|patch|bake|aot|link|package|nsp`), Docker Auto/Force/Disable
  (`--docker`/`--no-docker`), optional content root (`--content-root`, enabled only when the
  CLI advertises it; NSP builds already default to `romfs:/Content`).
- **NSP metadata (NSP output only)**: `prod.keys` path (contents are checked for the required
  key names `header_key` and `key_area_key_application_00` and never displayed, logged, copied
  or persisted), title ID (default `0100535444570000`), title name, author, icon (default repo
  `scripts/nsp/icon-256.jpg`). Disabled fields are skipped for SD-package builds.
- **Advanced**: `--inputs-dir`, `--docker-image` (hint shows the current default
  `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`), CLI DLL override, repo root override.
- **Preflight (Doctor)** — read-only, no heavy operations: repo root + stage scripts (a bad
  repo override warns and names the auto-detected repo), .NET 11 runtime, CLI DLL + capability
  detection via `build --help` (NSP, keys, title/author/icon, content-root, json-saves,
  aot-mode, full mod AOT), NSP support, NSP title-ID validity (`nsp-title`), content-root
  support, `--json-saves` support when the option is checked, AOT mode support + LLVM notes
  when `Optimized` is selected, mod AOT inputs (`mod-aot`: Minimal OK; Full fails when the CLI
  lacks `--full-aot-inputs`, or warns when no mods folder is set), Docker + toolchain image
  (`docker image inspect` only; the fix hint points at
  `scripts/docker/build_release_sdk_image.sh` for the default image), built patch/bake tool
  CLIs (the SaveSerialization generator is only required when JSON saves are enabled, the
  ContentReaders tool only when generation is enabled), compat `MonoGame.Framework.dll`,
  Switch-Smapi no-JIT `StardewModdingAPI.dll` (skipped when `--no-bake` disables baking), game
  folder, mods folder, `prod.keys` (names only, outside repo), icon (256x256 JPEG) +
  `scripts/nsp/npdm.json`, link inputs folder when `--inputs-dir` is set, writable
  output/work folders, `zip` on PATH when `--zip` is requested. Each check shows
  OK / WARN / FAIL / SKIP with a concrete fix hint; failing rows are tinted.
- **Automatic preflight refresh** — every preflight-relevant control edit re-runs the checks
  without pressing **Run Preflight (Doctor)**: folder/file pickers refresh immediately after
  the dialog closes, checkboxes/dropdowns immediately, typed paths after a 600 ms debounce.
  One serialized worker checks the latest snapshot and discards reports superseded by newer
  edits, so rapid typing does not flood or race the checks; rows, summary counts, the
  capability banner, dependent enable states and action buttons update together. Editing
  Title name, Author, Version or Fresh prepare does not re-run preflight (no check depends on
  them; values are still persisted and forwarded to the build). **Run Preflight (Doctor)**
  forces a detailed rerun logged to the build log.
- **Capability banner**: when a selected option (NSP, Full mod AOT, Optimized AOT, content
  root, JSON saves) is not advertised by the installed CLI, an orange notice explains what is
  unsupported and what to do; the banner updates immediately when the option changes (and
  whenever preflight re-detects the CLI capabilities).
- **Build runner**: streams stdout/stderr live into a left-aligned colored log view
  (green = success/OK, yellow = warning/skipped/unsupported, red = error/exception/failed/stack
  frames, white = neutral info; classified by `LogClassifier` in Core; last 5000 lines kept,
  selectable/copyable, auto-scrolls), parses
  `info: stage '<name>':` / `error: stage '<name>' failed ...` into stage chips
  (prepare → patch → bake → aot → link → package → nsp), disables Build/Preflight while running,
  shows an indeterminate busy bar + elapsed seconds in the status bar, and **Cancel** kills the
  whole process tree. On success it reads `<output>/build-manifest.json` and lists the
  output files/artifacts; on failure it shows the exit code and the failed stage/errors.
  Log toolbar: **Clear**, **Copy log** (clipboard), **Save log…** (.log/.txt file).
- **Output/log shortcuts**: **Open output folder**, **Open stage logs folder**
  (`<work folder>\logs`), **Copy output path**.
- **Settings**: saved automatically on close (and before preflight/build) to
  `%APPDATA%\StardewMAPI-nx\gui-settings.json` (form values only, never key contents). Older
  saved defaults are migrated on load (previously persisted base image tag
  `stardewmapi-nx-toolchain:20260219-rel3` becomes the current Release SDK default; missing or
  null fields fall back to defaults). The window clamps itself to the desktop work area so it
  fits 1080p at 125–150 % scaling; all controls have tooltips.

## Dependencies on the CLI

- NSP output is wired behind capability detection of `build --help`: the GUI passes `--nsp`,
  `--keys`, `--title-id`, `--title`, `--author`, `--icon` only when the CLI advertises them. With a
  CLI without `build --nsp` the preflight reports a FAIL with a fix hint and the app shows a
  warning banner; SD package (NRO) output keeps working.
- `--keys` fallback: the selected `prod.keys` path is also exported as `STARDEWMAPI_NX_PROD_KEYS`.
- `--content-root` stays disabled until the CLI advertises it.
- `--json-saves` is detected from `build --help`; if requested on a CLI without it, preflight
  fails and the build is blocked with an explanation.
- `--aot-mode optimized` (Fast vs Optimized selector) is detected from `build --help`
  (`--aot-mode`). The CLI maps it to `stage_aot.sh --llvm --aot-dedup` and records `AotMode` in
  `build-plan.json` / `build-manifest.json`. Without that flag Optimized is blocked in the
  banner, preflight and argument validation.
- `--full-aot-inputs` (Full mod AOT) is detected (`--full-aot-inputs` / `--full-mod-aot` /
  `--no-minimal-aot-inputs`); the current CLI always uses minimal AOT inputs, so Full is blocked
  with an explanation (banner, `mod-aot` preflight FAIL with mods and argument validation).
- The GUI projects (`StardewMAPI.Nx.Gui`, `StardewMAPI.Nx.Gui.Core`) and tests are part of
  `StardewMAPI-nx.sln`.

## Control wiring (audit)

Every control's value flows through `CaptureSettings()` -> `GuiSettings` (persisted to
`gui-settings.json`) -> `PreflightRequest` (preflight) and `BuildRequest` ->
`BuildArguments.Build` (CLI arguments). All preflight-relevant controls refresh preflight on
change; pickers call the same handler immediately after the dialog closes.

| Control | Setting | Preflight check(s) / effect | CLI argument / env |
| --- | --- | --- | --- |
| Game folder text/picker | `GameDir` | `game` (FAIL when empty/missing, OK when valid) | `--game-dir` (omitted when empty and prepare skipped) |
| Mods folder text/picker | `ModsDir` | `mods`, `smapi`, `mod-aot` (mods present) | `--mods-dir` |
| Output folder text/picker | `OutputDir` | `output` | `--out-dir` |
| Work / cache folder text/picker | `WorkDir` | `output` (work writable) | `--workdir` |
| Output type combo | `OutputKind` | NSP checks (`nsp-support`, `nsp-title`, `keys`, `icon`) or skipped for SD; enables/disables NSP fields | `--nsp` for NSP, omitted for SD |
| Version text | `Version` | none (not preflight-relevant) | `--version` |
| AOT mode combo | `AotMode` | `aot-mode` (capability + LLVM notes) | `--aot-mode optimized` for Optimized, omitted for Fast |
| Fast JSON saves check | `JsonSaves` | `json-saves`, `tools` (SaveSerialization generator) | `--json-saves` |
| Bake mods check | `BakeMods` | `smapi` (skipped when unchecked with mods) | `--no-bake` when unchecked and mods present |
| ContentReaders check | `GenerateContentReaders` | `tools` (ContentReaders tool required only when checked) | `--no-content-readers` when unchecked |
| Zip check | `Zip` | `zip` (tool on PATH) | `--zip` |
| Fresh prepare check | `Fresh` | none (not preflight-relevant) | `--fresh` |
| Mod AOT inputs combo | `ModAot` | `mod-aot` (FAIL when Full is unsupported with mods, WARN without mods) | `--full-aot-inputs` when Full and supported; blocked otherwise |
| Start from stage combo | `FromStage` | skips `game`/`tools`/`smapi` etc. for later stages | `--from-stage <stage>` |
| Docker combo | `Docker` | `docker` (skipped when Disabled), `aot-mode` LLVM notes | `--docker` / `--no-docker` |
| Content root text | `ContentRoot` | `content-root` (value shown, capability gated) | `--content-root <value>` when the CLI supports it, else warning |
| prod.keys text/picker | `KeysFile` | `keys` (NSP only; names only, outside repo) | `--keys <path>` (when supported) + env `STARDEWMAPI_NX_PROD_KEYS` |
| Title ID text | `TitleId` | `nsp-title` (valid 16-hex homebrew range; NSP only) | `--title-id <hex>` (NSP, when supported) |
| Title name text | `TitleName` | none | `--title <name>` (or `--title-name` on older CLIs), NSP |
| Author text | `Author` | none | `--author <name>`, NSP |
| Icon text/picker | `IconPath` | `icon` (256x256 JPEG + `npdm.json`; NSP only) | `--icon <resolved path>`, NSP |
| Link inputs text/picker | `InputsDir` | `inputs-dir` (FAIL when set and missing) | `--inputs-dir <dir>` |
| Docker image text | `DockerImage` | `docker` (image inspect), `aot-mode` LLVM notes | `--docker-image <image>` (omitted when empty) |
| CLI DLL override text/picker | `CliDll` | `cli` + all capability-dependent checks | not a CLI argument; selects the DLL run by the GUI |
| Repo root override text/picker | `RepoRoot` | `repo` (WARN + auto-detected fallback when invalid) + all repo-dependent checks | not an argument; sets env `STARDEWMAPI_NX_ROOT` for the build |

Buttons: **Run Preflight (Doctor)** forces a logged preflight rerun; **Build** validates,
probes capabilities, streams the CLI and reports the manifest; **Cancel** kills the process
tree; **Open output folder** / **Open stage logs folder** / **Copy output path** reflect the
current folders; **Clear / Copy log / Save log...** act on the bounded log buffer. The
Save/Copy actions for files (`Save log...`, picker dialogs) are OS dialogs and are not
exercised by the automated UIA smoke script.
