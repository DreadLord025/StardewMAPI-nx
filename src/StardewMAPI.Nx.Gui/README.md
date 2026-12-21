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

- **Inputs**: game folder (validated for `Stardew Valley.exe`, `Stardew Valley.dll`,
  `MonoGame.Framework.dll`, `Content/`), optional mods folder, `prod.keys` (path only; contents are
  checked for the required key names `header_key` and `key_area_key_application_00` and never
  displayed, logged, copied or persisted), output folder, work/cache folder, output type
  (single-file NSP or SD package/NRO), title ID/name/author, version, icon (default repo
  `scripts/nsp/icon-256.jpg`), optional content root (enabled only when the CLI advertises
  `--content-root`).
- **Options**: bake mods when present (`--no-bake` when unchecked), ContentReaders generation
  (`--no-content-readers` when unchecked), `--zip` (SD-card zip; with NSP also
  `StardewMAPI-nx-<version>-nsp.zip` on CLIs that support it), `--fresh`, start from stage
  (`--from-stage prepare|patch|bake|aot|link|package|nsp`), mod AOT inputs (Minimal = CLI default;
  Full is blocked unless the CLI advertises full AOT inputs), Docker Auto/Force/Disable
  (`--docker`/`--no-docker`), advanced `--inputs-dir`, `--docker-image`, CLI DLL and repo overrides.
- **Preflight (Doctor)** — read-only, no heavy operations: repo root + stage scripts, .NET 11
  runtime, CLI DLL + capability detection via `build --help`, NSP support, content-root support,
  Docker + pinned toolchain image (`docker image inspect` only), built patch/bake tool CLIs,
  compat `MonoGame.Framework.dll`, Switch-Smapi no-JIT `StardewModdingAPI.dll`, game folder,
  mods folder, `prod.keys` (names only, outside repo), icon (256x256 JPEG) + `scripts/nsp/npdm.json`,
  writable output/work folders, `zip` on PATH when `--zip` is requested. Each check shows
  OK / WARN / FAIL / SKIP with a concrete fix hint.
- **Build runner**: streams stdout/stderr live into a left-top aligned colored log view
  (green = success/OK, yellow = warning/skipped/unsupported, red = error/exception/failed/stack
  frames, white = neutral info; classified by `LogClassifier` in Core; last 5000 lines kept,
  selectable/copyable, auto-scrolls), parses
  `info: stage '<name>':` / `error: stage '<name>' failed ...` into stage chips
  (prepare → patch → bake → aot → link → package → nsp), disables Build while running, **Cancel**
  kills the whole process tree. On success it reads `<output>/build-manifest.json` and lists the
  output files/artifacts and enables **Open output folder**; on failure it shows the exit code and
  the failed stage/errors.
- **Settings**: saved automatically to `%APPDATA%\StardewMAPI-nx\gui-settings.json` (form values
  only, never key contents).

## Dependencies on the CLI

- NSP output is wired behind capability detection of `build --help`: the GUI passes `--nsp`,
  `--keys`, `--title-id`, `--title`, `--author`, `--icon` only when the CLI advertises them. With a
  CLI without `build --nsp` the preflight reports a FAIL with a fix hint and the app shows a
  warning banner; SD package (NRO) output keeps working.
- `--keys` fallback: the selected `prod.keys` path is also exported as `STARDEWMAPI_NX_PROD_KEYS`.
- `--content-root` stays disabled until the CLI advertises it.
- `--full-aot-inputs` (Full mod AOT) is detected (`--full-aot-inputs` / `--full-mod-aot` /
  `--no-minimal-aot-inputs`); the current CLI always uses minimal AOT inputs, so Full is blocked
  with an explanation.
- The GUI is not added to `StardewMAPI-nx.sln` here (coordinator adds it).
