# CI (`.github/workflows/ci.yml`)

Status: **green-fix applied 2026-12-20.** Workflow file: `.github/workflows/ci.yml`. Runs on every push to any branch and on pull requests targeting `main`, on `ubuntu-latest` with the .NET 11 SDK.

## Jobs and steps

### `build-and-test` — ".NET 11 build & test"

| Step | Command | What it proves |
| --- | --- | --- |
| Checkout | `actions/checkout@v4` with `submodules: recursive` | `external/Switch-Smapi` and its `upstream/SMAPI` tree are present. |
| Setup .NET 11 | `actions/setup-dotnet@v4`, `11.0.x` | The SDK used by the solution is installed. |
| Restore | `dotnet restore StardewMAPI-nx.sln` | NuGet graph resolves on a clean machine. |
| Build | `dotnet build StardewMAPI-nx.sln --configuration Release --no-restore` | Every project in the solution compiles with zero warnings (`TreatWarningsAsErrors` in the projects) without restore side effects. |
| Test | `dotnet test StardewMAPI-nx.sln --configuration Release --no-build --verbosity normal` | All test projects in the solution pass. Currently 12 test projects, 714 tests. |
| Shell script syntax | `bash -n` over `scripts/*.sh`, `tools/*.sh`, `native/*/build.sh`, `native/*/verify-refs.sh`, `native/*/smoke/*.sh` | Shell scripts parse under bash. |
| Script usage smoke | `bash <script> --help` for `scripts/stage_*.sh` and `tools/stardewmapi-nx.sh` | Each stage script's usage path runs and exits 0 without a devkitPro/Docker environment. |

### `submodule-check` — "Verify Switch-Smapi submodule"

Checks out submodules and asserts `external/Switch-Smapi/src/compat/StardewModdingAPI/StardewModdingAPI.csproj` and `external/Switch-Smapi/upstream/SMAPI/src/SMAPI/IModHelper.cs` exist, so a broken submodule pointer fails fast.

## What CI does and does not verify

Verified in CI (no game files, no hardware, no network services beyond NuGet):

- All client-side libraries and tools in `StardewMAPI-nx.sln` compile in Release: Core, Analyzer (+CLI), Packaging (+CLI), SwitchAssets (+CLI), Patcher (+CLI), GamePatcher (+CLI), Baking (+CLI), Proxies (+CLI), ContentReaders (+CLI), Xnb (+CLI), NativeStubs (+CLI), Cli, Plugins.Abstractions, Plugins.SwitchSmapi, `tools/mtp-tool` (Windows COM interop source compiles on Linux; it is only executed on Windows), plus all fixture projects.
- The baked-mod bootstrap host sources (`src/StardewMAPI.Nx.Host/*.cs`) are compiled and tested through `tests/StardewMAPI.Nx.Baking.Tests` against the `tests/StardewMAPI.Nx.Baking.Tests/Fixtures/StubSmapi` fixture (the Baking project embeds the same sources into the generated `BakedMods` project). This includes the bootstrap tests added with the host.

Not verified in CI (requires proprietary game files or hardware):

- Compiling `src/StardewMAPI.Nx.Host/StardewMAPI.Nx.Host.csproj` standalone against the real no-JIT `StardewModdingAPI.dll` (`SMAPI_NO_JIT=true`). Building that DLL requires `-p:GamePath="<Stardew Valley>"` (the desktop game's managed DLLs, not in the repository), and the output DLL is not tracked.
- Real mod baking against the game, `stage_*` pipeline runs (`stage_prepare`/`stage_patch`/`stage_bake`/`stage_link`/`stage_package`), devkitPro/Docker/native NRO builds, and anything on Switch hardware or NeXium. These are local/hardware checks documented in `docs/research/`.

## The 2026-12-20 build failure and fix

Run for `69e3c9a` (and `9f9f2df`, `a68020b`) failed at the Build step:

```
src/StardewMAPI.Nx.Host/StardewMAPI.Nx.Host.csproj(27,5): error : No-JIT StardewModdingAPI.dll was not found at '.../external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll'...
```

Cause: commit `9f9f2df` added `StardewMAPI.Nx.Host` to `StardewMAPI-nx.sln`. That project is a standalone developer compile-check against the real no-JIT SMAPI DLL; a clean checkout/CI runner does not have that DLL, and the project's `ValidateNoJitSmapiReference` target intentionally errors when it is missing. Everything else in the solution (including `mtp-tool`) built fine; the single reported error was this project.

Fix: removed `StardewMAPI.Nx.Host` from `StardewMAPI-nx.sln` (project entry + `ProjectConfigurationPlatforms` lines) and documented in the csproj that it is intentionally out of the solution. No build behavior was weakened: on a machine that has the no-JIT DLL, build it explicitly with

```
dotnet build src/StardewMAPI.Nx.Host/StardewMAPI.Nx.Host.csproj -c Release
```

(or pass `-p:SmapiAssemblyPath=<path>` / `STARDEWMAPI_NX_SMAPI_DLL`). On a clean checkout the missing-DLL error/hint is still raised, because the project is not silently stubbed.

Also added two cheap script checks to the workflow: the `bash -n` glob now covers every first-level `native/*/build.sh`, `native/*/verify-refs.sh` and `native/*/smoke/*.sh` script (previously only `native/smoke/build.sh`), and a new "Script usage smoke (`--help`)" step runs each stage script's `--help` (all exit 0 without devkitPro/Docker). No new tests were added: the existing 714 unit tests already cover the libraries, and the host sources are covered via the StubSmapi fixture.

## Recommended test policy

- **Unit tests in existing `tests/StardewMAPI.Nx.*.Tests` projects must stay CI-safe:** no game files, no devkitPro/Docker, no network, no hardware, no Windows-only runtime assumption (they run on Linux). Fixture inputs live under the test project's `Fixtures/` folder.
- **Game-file-dependent or hardware-dependent checks stay local/scripts:** baking real mods against the game, pipeline stage scripts, ILLink/AOT, NRO boot on Switch/NeXium. Do not put them in `ci.yml`; record their results in `docs/research/`.
- **Prefer a test in an existing test project over a new project/solution entry:** `.sln` changes affect CI build time and can break it if the project needs external DLLs not present on a runner.
- **Workflow additions should be deterministic and fast:** syntax checks, `--help` smoke checks, unit tests. Avoid formatting/lint gates and network-dependent checks that produce noise rather than signal.
