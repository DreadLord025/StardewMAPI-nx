# StardewMAPI-nx Builder (WPF GUI)

Single-window .NET 11 WPF entry point for end users: pick the game folder, mods folder,
`prod.keys`, output folder and options, run the preflight checks, press **Build**, and watch the
CLI (`stardewmapi-nx build ...`) stream its log and stage progress. No scripts, Docker commands
or shell needed from the user.

- `src/StardewMAPI.Nx.Gui/` — WPF app (`StardewMAPI.nx.Builder.exe`, `net11.0-windows`, built-in WPF only, no third-party NuGet packages).
- `src/StardewMAPI.Nx.Gui.Core/` — headless, testable logic library (`net11.0`, no NuGet packages): settings, CLI discovery/capabilities, argument builder, preflight checks, mod scanning, theme resolution, process runner, stage-progress parser, build-manifest reader.
- `tests/StardewMAPI.Nx.Gui.Core.Tests/` — xUnit tests for Core.

## Build & run

```powershell
dotnet build src\StardewMAPI.Nx.Gui\StardewMAPI.Nx.Gui.csproj -c Release --nologo
dotnet test tests\StardewMAPI.Nx.Gui.Core.Tests\StardewMAPI.Nx.Gui.Core.Tests.csproj -c Release --nologo
.\src\StardewMAPI.Nx.Gui\bin\Release\net11.0-windows\StardewMAPI.nx.Builder.exe
```

The GUI starts the CLI as `dotnet <stardewmapi-nx.dll> build ...` with
`STARDEWMAPI_NX_ROOT` set to the detected repo root. The CLI DLL is auto-discovered under
`src\StardewMAPI.Nx.Cli\bin\{Release,Debug}\net11.0\stardewmapi-nx.dll` (or set an override
under **Advanced**). Build the repo solution/CLI first so that DLL and the patch/bake tool CLIs exist.

## Release bundle (single exe)

`scripts\build_release.ps1` publishes `dist\StardewMAPI.nx.Builder.exe`: a self-contained
single-file `win-x64` GUI with the CLI, scripts, tool DLLs, native launcher sources, MonoGame
compat DLL, no-JIT SMAPI outputs and link inputs embedded as a zip payload. On startup the exe
extracts the payload to `%LOCALAPPDATA%\StardewMAPI-nx\runtime\<sha256[0..12]>` (reused on later
runs), sets `STARDEWMAPI_NX_ROOT` to it and runs the bundled `bin\stardewmapi-nx.exe` directly
instead of `dotnet <dll>`; a valid configured repo root / CLI override under **Advanced** still
wins. `--extract-runtime <dir>` extracts the payload headlessly and exits (used by the build
script to verify the bundle).

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build_release.ps1
# -> dist\StardewMAPI.nx.Builder.exe (~186 MB)
```

End users still need Windows 10/11 x64, Docker Desktop with the toolchain image
(`stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`), Git Bash (or WSL) + Python 3, the .NET 11
runtime/SDK for the host stage tools (.NET 8 optional for offline transpilers), a Stardew Valley
PC install, and `prod.keys` for NSP output. Details, payload layout, prerequisites and known
limits: [`docs/research/release-bundle.md`](../../docs/research/release-bundle.md).

## Design

The UI is a two-pane build workbench under a slim pine header band carrying the pixel chicken
extracted from the PC game (`Assets/chicken.ico`, also the window/exe icon via
`ApplicationIcon`):

- **Left**: one scrollable settings sheet with ruled sections — Folders, Output, Build profile,
  Mods, Build options, NSP metadata — followed by a pinned action dock (`Run preflight`,
  prominent `Build`, and compact Cancel / Open output / Open stage logs / Copy path buttons).
  Advanced overrides (link inputs, Docker image, CLI DLL, repo root) are collapsed behind
  *Show advanced options*.
- **Right**: capability notice banner, preflight list with status pills and fix hints, stage
  progress chips (`prepare → patch → bake → aot → link → package → nsp`), and the live build log
  in a dark terminal panel with an empty-state placeholder and Clear / Copy log / Save log… tools.
- **Themes**: `System`, `Light` and `Dark` (header selector, persisted). `System` follows
  `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme` and
  reacts to Windows theme changes while running; the native title bar is matched to Dark on
  Windows 10 1809+/Windows 11. Light ("field notes") uses a warm parchment canvas, cream
  surfaces, pine-green accent and harvest-amber warnings; Dark ("night greenhouse") uses deep
  pine-charcoal surfaces, pale linen text and a sprout-green accent. Both palettes live in
  `Themes/Light.xaml` / `Themes/Dark.xaml` and are swapped by `ThemeManager`; shared control
  styles, fonts and the terminal palette are in `Themes/Styles.xaml`.
- **Type**: Bahnschrift for headings and the Build action, Segoe UI Variable Text for forms,
  Cascadia Mono for the build log.
- **Tokens**: the palettes are the single source of truth for every colour (`WindowBackgroundBrush`,
  `SurfaceBrush`, `AccentBrush`, `OkBrush`/`WarnBrush`/`FailBrush` + tints, stage chip tokens,
  scrollbar and header-input tokens, etc.); XAML references them with `DynamicResource` so theme
  switches repaint the whole window without restarting.

## What it does

- **Folders**: game folder (validated for `Stardew Valley.exe`, `Stardew Valley.dll`,
  `MonoGame.Framework.dll`, `Content/`), optional mods folder (SMAPI mods; leave empty for a
  build without mods), output folder, work/cache folder.
- **Output**: single-file NSP (install from the home menu) or SD package (NRO + `sdcard/`
  layout), and the version string (default **`1.00`**, editable, used by both).
- **Build profile (AOT & saves)**:
  - **AOT mode** — `Fast` (default, standard Mono AOT) or `Optimized` (LLVM AOT +
    Mono generic-instance dedup). `Optimized` passes `--aot-mode optimized` to the CLI, which
    runs `stage_aot.sh --llvm --aot-dedup`: the AOT stage takes much longer and produces
    smaller, faster code. Needs a CLI that advertises `--aot-mode` and an LLVM-enabled AOT
    toolchain; the default .NET 10 LTS Release SDK toolchain image (`…-sdk-net10`) bundles LLVM 19.
  - **Fast JSON saves** (`--json-saves`): **on by default** (persisted afterwards). Generates
    `SaveSerialization.dll` before patch and switches the main save to the typed `SJ01` + zlib
    JSON format (legacy XML/zlib saves still load, `SaveGameInfo` stays XML).
- **Mods** (visible but disabled until a Mods folder is selected):
  - **Mod AOT inputs** — `Full` (default) passes `--full-aot-inputs`; `Minimal` passes
    `--minimal-aot-inputs`. Both are first-class CLI options and neither is gated by capability
    detection or preflight. Without a Mods folder no flag is passed and baking is skipped.
  - **Mod scan** — choosing or changing the Mods folder debounces ~600 ms, then scans it with
    the CLI (`dotnet <cli> mods validate --mods <dir> --json -`) so verdicts come from the real
    manifest/dependency/assembly analysis. The build log receives a concise summary
    (`mods scan (CLI analysis): found N mod(s) … — X ok, Y warn, Z unsupported`) followed by one
    line per mod: `Pass|Warn|Fail  Name Version by Author — short reason` (e.g. `compatible
    (2 Harmony patches)`, `caution: 2 warning(s)`, `will not work: 1 error issue(s), 2
    unsupported API(s)`, `content pack — needs its framework mod …`, skipped-module reasons
    from `mods validate`). If the CLI is missing or its JSON is unusable the scan falls back to
    the built-in manifest check (`mods scan (manifest check): …`). Clearing the Mods folder
    logs nothing. The scan is **not** run at startup, so the log stays empty.
- **Build options**: ContentReaders generation (`--no-content-readers` when unchecked),
  `--fresh`, **Transcode XNB LZX → LZ4** (`--lz4-xnb`, **off by default**, persisted; forwarded
  to `stage_package.sh` / `stage_nsp.sh` to rewrite LZX XNB payloads as raw LZ4 — faster asset
  decoding on the Switch, larger NSP; enabled only when the CLI advertises `--lz4-xnb`),
  Docker Auto/Force/Disable (`--docker`/`--no-docker`), optional content root
  (`--content-root`, enabled only when the CLI advertises it; NSP builds already default to
  `romfs:/Content`).
- **NSP metadata (NSP output only)**: `prod.keys` path (contents are checked for the required
  key names `header_key` and `key_area_key_application_00` and never displayed, logged, copied
  or persisted), title ID (default `0100535444570000`), title name (always editable; used for
  NSP), icon (default repo `scripts/nsp/icon-256.jpg`). **There is no Author field**: the NACP
  author is fixed to `DreadLord025` by the CLI and no `--author` flag is sent. There is no
  "start from stage" control (`--from-stage` is gone; every build runs
  prepare → patch → [bake] → aot → link → package [→ nsp]), no "Create zip" option (`--zip` is
  gone), and no "Bake mods" checkbox (`--no-bake` is gone; mods are baked whenever a Mods
  folder is set). Disabled fields are skipped for SD-package builds.
- **Advanced**: `--inputs-dir`, `--docker-image` (default hint
  `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`), CLI DLL override, repo root override.
- **Preflight (Doctor)** — read-only, no heavy operations and never creates output/work directories (a missing path is probed through its nearest existing parent): repo root + stage scripts (a bad
  repo override warns and names the auto-detected repo; `stage_nsp.sh` is required for NSP output and `stage_bake.sh` when a mods folder with mods is selected), .NET 11 runtime and SDK (`dotnet --list-runtimes` + `dotnet --list-sdks`, `STARDEWMAPI_NX_DOTNET` → `DOTNET` → `dotnet`), CLI DLL + capability
  detection via `build --help` (NSP, keys, title/icon, content-root, json-saves, aot-mode,
  lz4-xnb, perf-logging, full/minimal mod AOT; a failed probe is reported as a probe failure
  instead of false "flag unsupported" errors), NSP support, NSP title-ID validity (`nsp-title`), content-root
  support, `--json-saves` support when checked, `--lz4-xnb` support when checked, performance logging (`perf-logging`: warns when an older CLI cannot disable it), AOT mode support + LLVM notes when `Optimized`
  is selected, mod AOT inputs (`mod-aot`: always OK — Full or Minimal; without mods it
  notes that no flag is passed), Docker + toolchain image (`docker image inspect` only; daemon-unreachable is distinguished from a missing image; the engine is resolved from `DOCKER` → `STARDEWMAPI_NX_ENGINE` → `docker`; Auto uses Docker on Windows/macOS and on Linux unless a complete native devkitPro + mono-nx toolchain is present, Force always fails when the engine/daemon is missing; the fix
  hint points at `scripts/docker/build_release_sdk_image.sh` for the default image), built
  patch/bake tool CLIs (the SaveSerialization generator is only required when JSON saves are
  enabled, the ContentReaders tool only when generation is enabled), compat
  `MonoGame.Framework.dll`, Switch-Smapi no-JIT `StardewModdingAPI.dll` (required only when the mods folder actually contains mods), game folder, mods
  folder, `prod.keys` (names only, outside repo), icon (256x256 JPEG) + `scripts/nsp/npdm.json`,
  link inputs folder when `--inputs-dir` is set, output/work folders (writable and outside the repository; paths inside the repo fail for both output kinds). Each check shows
  OK / WARN / FAIL / SKIP with a concrete fix hint; failing and warning rows are tinted.
- **Automatic preflight refresh & quiet startup** — the preflight panel is filled by a quiet
  first run (no log lines, no "Running preflight…" status takeover, no settings write). The log
  is completely empty at startup: nothing is logged until the user edits a field, picks a Mods
  folder, runs preflight manually, or presses Build. A failed settings load is reported in the
  status bar, not the log. After the first edit, preflight-relevant changes re-run the checks
  without pressing **Run preflight** (pickers immediately, checkboxes/dropdowns immediately,
  typed paths after a 600 ms debounce); one serialized worker checks the latest snapshot and
  discards superseded reports. Editing Title name, Version or Fresh prepare does not re-run
  preflight. **Run preflight** forces a detailed rerun logged to the build log.
- **Capability banner**: when a selected option (NSP, Optimized AOT, content root, JSON saves)
  is not advertised by the installed CLI, a notice explains what is unsupported and what to do;
  the banner updates immediately when the option changes and whenever preflight re-detects the
  CLI capabilities.
- **Build runner**: streams stdout/stderr live into the left-aligned colored log view
  (green = success/OK, yellow = warning/skipped/unsupported, red = error/exception/failed/stack
  frames, neutral = info; classified by `LogClassifier` in Core; last 5000 lines kept,
  selectable/copyable, auto-scrolls), parses `info: stage '<name>':` / `error: stage '<name>'
  failed ...` into stage chips (prepare → patch → bake → aot → link → package → nsp), disables
  Build/Preflight while running (the busy gate is claimed synchronously, so a double click
  during the capability probe or during manual provisioning cannot start a second build),
  shows an indeterminate busy bar + elapsed seconds in the status bar, and **Cancel** kills the
  whole process tree. Pressing **Build** with missing/invalid inputs validates the paths/files
  (game/mods folder, prod.keys, icon, output/work folders) before the CLI (and its auto-provisioner)
  starts, logs one `error:` line per problem and shows a warning dialog without starting the CLI.
  On success it reads
  `<output>/build-manifest.json` and lists the output files/artifacts; on failure it shows the
  exit code and the failed stage/errors (a non-stage failure such as SaveSerialization after
  prepare does not mark the previous stage as failed). After a build finishes the preflight panel
  is refreshed quietly. Log toolbar: **Clear**, **Copy log** (clipboard),
  **Save log…** (.log/.txt file).
- **Output/log shortcuts**: **Open output folder**, **Open stage logs folder**
  (`<work folder>\logs`), **Copy output path**.
- **Settings**: saved automatically on close (and after preflight/theme edits) to
  `%APPDATA%\StardewMAPI-nx\gui-settings.json` (form values only, never key contents). Saves use
  a unique temp file, flush to disk and replace atomically (two instances cannot collide); a
  failed save is reported in the status bar and closing with unsaved changes asks before
  discarding them. A malformed settings file is backed up as `gui-settings.json.corrupt-<utc>-*`
  before defaults are used. Older
  saved defaults are migrated on load: the old base image tag and the old `.NET 9`
  `…-sdk-v9023` default become the current `.NET 10 LTS` Release SDK default, the old default
  version `0.1.0` becomes `1.00`, and removed fields (`author`,
  `bakeMods`, `zip`, `fromStage`) are ignored and dropped on the next save; missing or null
  fields fall back to defaults (JSON saves on, Theme System, Mod AOT Full). The window clamps
  itself to the desktop work area so it fits 1080p at 125–150 % scaling; all controls have
  tooltips.

## Dependencies on the CLI

- NSP output is wired behind capability detection of `build --help`: the GUI passes `--nsp`,
  `--keys`, `--title-id`, `--title`, `--icon` only when the CLI advertises them. With a CLI
  without `build --nsp` the preflight reports a FAIL with a fix hint and the app shows a notice
  banner; SD package (NRO) output keeps working. `--author` is never passed (the CLI fixes the
  author to `DreadLord025`).
- `--keys` fallback: the selected `prod.keys` path is also exported as `STARDEWMAPI_NX_PROD_KEYS`.
- `--content-root` stays disabled until the CLI advertises it.
- `--json-saves` is detected from `build --help`; if requested on a CLI without it, preflight
  fails and the build is blocked with an explanation.
- `--aot-mode optimized` (Fast vs Optimized selector) is detected from `build --help`
  (`--aot-mode`). Without that flag Optimized is blocked in the banner, preflight and argument
  validation.
- `--full-aot-inputs` / `--minimal-aot-inputs` are baseline build flags: the GUI always sends
  the selected one when a Mods folder is set, and `mod-aot` preflight never fails for either.
- `mods validate --mods <dir> --json -` powers the Mods-folder scan (with manifest fallback).
- The GUI projects (`StardewMAPI.Nx.Gui`, `StardewMAPI.Nx.Gui.Core`) and tests are part of
  `StardewMAPI-nx.sln`.

## Control wiring (audit)

Every control's value flows through `CaptureSettings()` -> `GuiSettings` (persisted to
`gui-settings.json`) -> `PreflightRequest` (preflight) and `BuildRequest` ->
`BuildArguments.Build` (CLI arguments). All preflight-relevant controls refresh preflight on
change; pickers call the same handler immediately after the dialog closes.

| Control | Setting | Preflight check(s) / effect | CLI argument / env |
| --- | --- | --- | --- |
| Game folder text/picker | `GameDir` | `game` (FAIL when empty/missing, OK when valid) | `--game-dir` |
| Mods folder text/picker | `ModsDir` | `mods`, `smapi`, `mod-aot`; enables the Mods section; triggers the mod scan log | `--mods-dir` |
| Output folder text/picker | `OutputDir` | `output` | `--out-dir` |
| Work / cache folder text/picker | `WorkDir` | `output` (work writable) | `--workdir` |
| Output type combo | `OutputKind` | NSP checks (`nsp-support`, `nsp-title`, `keys`, `icon`) or skipped for SD; enables/disables NSP fields | `--nsp` for NSP, omitted for SD |
| Version text | `Version` | none (not preflight-relevant) | `--version` (default `1.00`) |
| AOT mode combo | `AotMode` | `aot-mode` (capability + LLVM notes) | `--aot-mode optimized` for Optimized, omitted for Fast |
| Fast JSON saves check | `JsonSaves` | `json-saves`, `tools` (SaveSerialization generator) | `--json-saves` (on by default) |
| ContentReaders check | `GenerateContentReaders` | `tools` (ContentReaders tool required only when checked) | `--no-content-readers` when unchecked |
| Fresh prepare check | `Fresh` | none (not preflight-relevant) | `--fresh` |
| Mod AOT inputs combo | `ModAot` (disabled without a Mods folder) | `mod-aot` (always OK: Full or Minimal) | `--full-aot-inputs` (Full, default) or `--minimal-aot-inputs` (Minimal), only when a Mods folder is set |
| Docker combo | `Docker` | `docker` (skipped when Disabled), `aot-mode` LLVM notes | `--docker` / `--no-docker` |
| Content root text | `ContentRoot` | `content-root` (value shown, capability gated) | `--content-root <value>` when the CLI supports it, else warning |
| prod.keys text/picker | `KeysFile` | `keys` (NSP only; names only, outside repo) | `--keys <path>` (when supported) + env `STARDEWMAPI_NX_PROD_KEYS` |
| Title ID text | `TitleId` | `nsp-title` (valid 16-hex homebrew range; NSP only) | `--title-id <hex>` (NSP, when supported) |
| Title name text | `TitleName` | none | `--title <name>` (or `--title-name` on older CLIs), NSP |
| Icon text/picker | `IconPath` | `icon` (256x256 JPEG + `npdm.json`; NSP only) | `--icon <resolved path>`, NSP |
| Theme combo (header) | `Theme` | none; swaps Light/Dark palette, follows Windows when `System` | not a CLI argument |
| Link inputs text/picker | `InputsDir` | `inputs-dir` (FAIL when set and missing) | `--inputs-dir <dir>` |
| Docker image text | `DockerImage` | `docker` (image inspect), `aot-mode` LLVM notes | `--docker-image <image>` (omitted when empty) |
| CLI DLL override text/picker | `CliDll` | `cli` + all capability-dependent checks; also used for the mod scan | not a CLI argument; selects the DLL run by the GUI |
| Repo root override text/picker | `RepoRoot` | `repo` (WARN + auto-detected fallback when invalid) + all repo-dependent checks; also used to find the CLI for the mod scan | not an argument; sets env `STARDEWMAPI_NX_ROOT` for the build |

Buttons: **Run preflight** forces a logged preflight rerun; **Build** validates, probes
capabilities, streams the CLI and reports the manifest; **Cancel** kills the process tree;
**Open output folder** / **Open stage logs** / **Copy output path** reflect the current folders;
**Clear / Copy log / Save log…** act on the bounded log buffer. Removed controls (no longer in
the UI, settings or CLI arguments): Author, Bake mods, Create zip, Start from stage.

## Tests

`tests/StardewMAPI.Nx.Gui.Core.Tests` covers settings defaults/migration/theme persistence,
theme resolution, CLI discovery and capability parsing, argument building (no `--author`,
`--zip`, `--from-stage` or `--no-bake`; Full/Minimal mod AOT flags), preflight
(including `mod-aot` never failing for Full and no `zip` check), log classification, stage
progress, manifest reading, and mod scanning (manifest checks plus CLI `mods validate --json`
parsing, enrichment and fallback).

A UI Automation smoke (`UIAutomationClient`) was run against the built exe on Windows: it
confirms the empty startup log, `1.00`/System/JSON-saves-On/Full-AOT defaults, absence of the
removed controls, disabled Mods section until a Mods folder is set, the mod-scan log lines
(Pass/Warn/Fail with name, version, author, reason), Mod AOT switching, Light/Dark/System theme
persistence, and Build logging input errors before showing the validation dialog.
