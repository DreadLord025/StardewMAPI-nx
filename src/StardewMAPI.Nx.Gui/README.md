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
  (`--docker`/`--no-docker`).
- **NSP metadata (NSP output only)**: `prod.keys` path (contents are checked for the required
  key names `header_key` and `key_area_key_application_00` and never displayed, logged, copied
  or persisted), title ID (default `0100535444570000`), title name, author, icon (default repo
  `scripts/nsp/icon-256.jpg`), optional content root (enabled only when the CLI advertises
  `--content-root`). Disabled fields are skipped for SD-package builds.
- **Advanced**: `--inputs-dir`, `--docker-image` (hint shows the current default
  `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`), CLI DLL override, repo root override.
- **Preflight (Doctor)** — read-only, no heavy operations: repo root + stage scripts, .NET 11
  runtime, CLI DLL + capability detection via `build --help` (NSP, keys, title/author/icon,
  content-root, json-saves, aot-mode, full mod AOT), NSP support, content-root support,
  `--json-saves` support when the option is checked, AOT mode support + LLVM notes when
  `Optimized` is selected, Docker + toolchain image (`docker image inspect` only; the fix hint
  points at `scripts/docker/build_release_sdk_image.sh` for the default image), built
  patch/bake tool CLIs (including the SaveSerialization generator only when JSON saves are
  enabled), compat `MonoGame.Framework.dll`, Switch-Smapi no-JIT `StardewModdingAPI.dll`, game
  folder, mods folder, `prod.keys` (names only, outside repo), icon (256x256 JPEG) +
  `scripts/nsp/npdm.json`, writable output/work folders, `zip` on PATH when `--zip` is
  requested. Each check shows OK / WARN / FAIL / SKIP with a concrete fix hint; failing rows
  are tinted, and the panel is refreshed on startup and by **Run Preflight (Doctor)**.
- **Capability banner**: when a selected option (NSP, Full mod AOT, Optimized AOT, content
  root, JSON saves) is not advertised by the installed CLI, an orange notice explains what is
  unsupported and what to do; the banner also updates immediately when the option changes.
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
  with an explanation.
- The GUI projects (`StardewMAPI.Nx.Gui`, `StardewMAPI.Nx.Gui.Core`) and tests are part of
  `StardewMAPI-nx.sln`.
