# Mod bake stage: `scripts/stage_bake.sh` + `stage_aot.sh --extra-assemblies-dir`

> **SD root update (2026-12-21, `work/sd-data-root`):** all SD runtime paths moved from `sdmc:/stardew/...`
> to `sdmc:/switch/StardewMAPI-nx/...` (POSIX `/switch/StardewMAPI-nx/...`), next to the NRO/NSP. Paths below
> were mechanically updated; earlier run logs and code excerpts that still show `sdmc/stardew/...` host mount
> paths or `stardew/...` payload-relative paths refer to the previous layout.

Status: **Implemented and host/AOT-verified; full extras link/boot blocked by the ±128 MiB CALL26 AOT `.text` budget — RESOLVED for the trimmed pipeline (see §8 and `docs/research/mods-link-budget.md`): 81 modules / 121,296,128 B AOT `.text` link with stock GNU ld (NRO 265,459,488 B, boots in NeXium 0.1.0 to 60 Hz with 0 errors).** The managed bootstrap is now implemented too: `StardewMAPI.Nx.Host` implements the Switch `IPlatformHost`, `StardewMAPI.Nx.Baking` emits `BakedModBootstrap.g.cs` + the embedded host sources into an **Exe** `BakedMods.dll` (entry point `BakedModBootstrap::Main` → `EmbeddedEntry.Run(host, catalog)`), and `scripts/stage_bake.sh` records `bake.json.bootstrap.defaultAssembly = /BakedMods.dll`, logs the `DEFAULT_ASSEMBLY` for `stage_link.sh`, and stages `smapi-internal/` (19 files) — see [`smapi-bootstrap.md`](smapi-bootstrap.md).
`scripts/stage_bake.sh` (new, host-side, container-compatible) discovers prepared mods, runs the offline Patcher plan/apply path, bakes the no-JIT SMAPI catalog (`StardewMAPI.Nx.Baking`), collects the extra managed AOT inputs and writes `bake.json` — verified on **NPCMapLocations 3.5.2** (1 assembly mod, 0 Harmony patches → passthrough, 3 API proxies, `BakedMods.dll` 17,920 B before / **26,624 B** with the executable bootstrap, 14 AOT inputs / 3,517,200 B before / **3,525,904 B** after; dry-run wrote nothing; `--no-compile`, provided plan, synthetic Patcher-apply path and missing-CLI exit 3 tested).
`scripts/stage_aot.sh` gained repeatable `--extra-assemblies-dir PATH` (env `AOT_EXTRA_DIRS`): dedupe by file name, native skip, `source: "extra"` in `inputs[]`, `inputFilter.extra`/`extraAssemblies`, `trimRoots[].source`, deterministic module order (CoreLib → non-extra sorted → extra sorted), MVID/SHA validation and an ILLink `--disable-opt ipconstprop` workaround for the mono-nx SDK Debug ILLink assert. In `stardewmapi-nx-toolchain:20260219-rel3` the 28-root set (14 game + 14 extra) trims to **105 DLLs** (341 warnings, 0 errors) and AOT-compiles **105/105 modules**, **368,701/369,520 methods** (819 skipped; extras 79,828/79,847), objects **566,444,456 B**, `.text` **149,034,568 B** (extras `.text` 29,412,592 B), 105/105 MVID+SHA matches; with the bootstrap added the ILLink-only run stays 105 DLLs / 341 warnings / 0 errors at 21,957,120 B and the `BakedMods.dll` module AOT-compiles 2,765/2,765 methods (+22,624 B `.text`).
**Blocker found:** that 105-module AOT **does not link** — `stage_link.sh` fails with `R_AARCH64_CALL26 relocation truncated to fit against '.text'` (`0Harmony.o:(.data.rel.ro+0x0)` etc.) because ELF `.text` would grow from the 71-module baseline 109,050,928 B by ~50.7 MB to ~159.8 MB, outside the ±128 MiB CALL26 reach (`src/native/aot-method-tables.ld` only moves the method tables before `.rodata`). The no-extras flow is unchanged (71 modules, 231,833/232,629 methods, objects 364,064,336 B, `.text` 98,317,600 B → NRO 227,162,332 B, SHA-256 `a80f7c0a…`, 0 undefined symbols); that game-only NRO boots in NeXium 0.1.0 past the earlier `Characters/Farmer/pants.xnb` GPU OOM to the title/main loop (80 Content opens, 1920×1080 swapchain, no errors within the 45 s run; the game keeps running and the harness kills it). Baked mods are now wired into a managed bootstrap, but they still do not run in an NRO because the extras NRO cannot link yet and the SD payload (`smapi-internal/`, mod data directories) has not been staged.

Date: 2026-12-20
Scope: new `scripts/stage_bake.sh`; `scripts/stage_aot.sh` extras extension; `scripts/README.md` updates; this document. No other repo files were modified (`native/*`, `src/*`, `scripts/stage_patch.sh`, `scripts/stage_link.sh` untouched). No game files were copied into the repository, no SD/MTP path was touched and no commit/push was made. All scratch work is under `C:\Users\DreadLord\AppData\Local\Temp\opencode\mod-bake\` (retained prepared/patch/inputs/Content copies from `bringup-v3` were copied read-only into this scratch; the original temp dirs were not modified).

---

## 1. Pipeline position

```text
stage_prepare.sh          stage_patch.sh            stage_bake.sh (new)            stage_aot.sh                    stage_link.sh
Data/Mods/overlay   →     game IL patch +     →     discover mods                 14 game roots + extras     →    launcher + AOT objects
→ build/prepare           MonoGame swap +           Patcher plan (patch-plan)     (--extra-assemblies-dir)         → build/link/NRO
                          NativeStubs +             Patcher apply (if any)        ILLink trim → mono-aot-cross
                          mods Patcher              baking generate --compile     header/manifest/RomFS
                          → build/patch             → build/bake/catalog          → build/aot
                                                    → build/bake/aot-inputs
```

- `stage_bake.sh` reads `<prepare>/mods` and `<patch>/game/managed` (or `<prepare>/game/managed`), writes only under `<workdir>/build/bake/` (override `--output-dir`). The original game/patch directory is never modified.
- `stage_aot.sh --extra-assemblies-dir <bake>/aot-inputs` adds the bake outputs to the 14 game roots. `stage_link.sh` needs no changes: it links `aot/obj/*.o` and stages `aot/romfs/` (including the extra trimmed DLLs) automatically. `bake.json.aotGameDir` records the directory downstream AOT should use (`<bake>/patched-game` only when Patcher apply actually changed a game assembly; otherwise the resolved game directory).

---

## 2. `scripts/stage_bake.sh`

### 2.1 Usage and options

```sh
scripts/stage_bake.sh --workdir PATH [options]
    [--prepare-dir PATH] [--patch-dir PATH] [--mods-dir PATH] [--game-dir PATH]
    [--smapi-dir PATH | --smapi-dll PATH] [--monogame-dll PATH] [--patch-plan PATH]
    [--output-dir PATH] [--baking-cli PATH] [--patcher-cli PATH] [--harmony-dll PATH]
    [--build-harmony] [--no-compile] [--dotnet PATH] [--dry-run] [--clean]
    [--version[=VERSION]] [-h | --help]
```

| Option / env | Default | Meaning |
|---|---|---|
| `--prepare-dir` | `<workdir>/build/prepare` | prepare stage (mods, fallback game dir, `prepare.json` version) |
| `--patch-dir` | `<workdir>/build/patch` | patch stage (`game/managed` preferred game dir) |
| `--mods-dir` | `<prepare>/mods` | prepared mods root |
| `--game-dir` | `<patch>/game/managed` if present, else `<prepare>/game/managed` | managed game dir for references; must contain `Stardew Valley.dll`; Patcher apply's `--target-dir` |
| `--smapi-dll` / `--smapi-dir` (env `STARDEWMAPI_NX_SMAPI_DLL` / `STARDEWMAPI_NX_SMAPI_DIR`) | repo `external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll` | no-JIT SMAPI build; siblings `SMAPI.Toolkit.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`, `Newtonsoft.Json.dll` required; DLL checked for `IBakedModCatalog`/`EmbeddedEntry` |
| `--monogame-dll` (env `STARDEWMAPI_NX_BAKE_MONOGAME_DLL`, then `STARDEWMAPI_NX_MONOGAME_DLL`) | game dir's `MonoGame.Framework.dll` | optional reference override (e.g. `native/monogame-compat/out/MonoGame.Framework.dll`) |
| `--patch-plan PATH` | generated | use this plan JSON (array or `{entries:[...]}`) instead of running Patcher plan |
| `--output-dir` | `<workdir>/build/bake` | bake stage output (must be outside repo) |
| `--baking-cli` (env `STARDEWMAPI_NX_BAKING_DLL`) | `src/StardewMAPI.Nx.Baking/Cli/bin/Release/net11.0/stardewmapi-nx-baking.dll` (glob fallbacks) | Baking CLI DLL |
| `--patcher-cli` (env `STARDEWMAPI_NX_PATCHER_DLL`) | `src/StardewMAPI.Nx.Patcher/Cli/bin/Release/net11.0/StardewMAPI.Nx.Patcher.Cli.dll` (glob fallbacks) | Patcher CLI DLL (only needed when plan must be generated or apply must run) |
| `--harmony-dll` (env `STARDEWMAPI_NX_HARMONY_DLL`) | `<smapi-dir>/0Harmony.dll`, repo `external/Switch-Smapi/upstream/SMAPI/src/0Harmony/bin/Release/0Harmony.dll` | AOT-safe `0Harmony` facade |
| `--build-harmony` | off | `dotnet build external/Switch-Smapi/upstream/SMAPI/src/0Harmony/0Harmony.csproj -c Release` before baking (`harmony-build.log`) |
| `--no-compile` | compile on | omit `--compile` (no `BakedMods.dll`, absent from `aot-inputs`) |
| `--dry-run` | off | validate prerequisites and print planned commands; writes nothing (verified: fresh `--output-dir` not created) |
| `--clean` | off | remove the bake output directory first |
| `--version` / `--version VER` | — | print `stage_bake.sh 1.0.0 (stardewmapi-nx)` and exit, or record `VER` in `bake.json` when a value follows |

Exit codes: `0` success / `--dry-run` / `--version` / `--help`; `1` invalid input, malformed JSON or a Patcher/baking CLI failure (CLI exit code propagated); `3` missing `dotnet`/`python3`, Baking or Patcher CLI, no-JIT SMAPI (or sibling DLLs / non-no-JIT build), explicit MonoGame/harmony/plan file, or missing prepare/mods/game directories.

### 2.2 Steps

1. **Discover mods** (`python3`): walks `mods-dir` for `manifest.json` files (sorted), parses `UniqueID`/`Name`/`Version`/`Author`/`EntryDll`/`ContentPackFor`; validates `EntryDll` stays inside its mod directory and exists; content-pack folders (no `EntryDll`, has `ContentPackFor`) contribute no DLLs; collects any other `*.dll` under non-content-pack mod folders recursively (skipping nested manifest dirs); loose `*.dll` outside mod folders are recorded as `loose`. Emits `mods.json`.
2. **Patcher plan**: if `--patch-plan` is given, copies it to `<bake>/patch-plan.json`; else with ≥1 mod DLL runs `StardewMAPI.Nx.Patcher.Cli plan <mod dlls> --json <bake>/patch-plan.json --full-json <bake>/patch-plan-full.json` (`patcher-plan.log`); with no mod DLLs writes an empty `[]` plan/full plan. Counts parsed from the plan JSON: `entries`, `applied`, `skipped`, `unsupported`, supported non-dynamic (kind `prefix`/`postfix`/`finalizer`, status != `unsupported`), `transpilers`, `dynamicCalls`. Handles camelCase/PascalCase keys, numeric/string enums and both registry-array and full-object shapes.
3. **Patch application (or passthrough)**: always copies the complete game managed set to `<bake>/patched-game/`. If supported non-dynamic patches ≥ 1, runs `StardewMAPI.Nx.Patcher.Cli apply --mod <mod dlls> --target-dir <game-dir> --output-dir <bake>/patched-game --report <bake>/patch-application-report.json` (`patcher-apply.log`), parses the report (`applied`/`skipped`/`unsupported`/`dynamicCalls`/`targetAssembliesWritten`/`errors`) and compares SHA-256 of every written target against the original to set `patchedGameDiffers`. Otherwise `patchApplication.mode = "passthrough"` and Patcher apply is not invoked (Patcher CLI not required for a provided plan with 0 supported patches). `aotGameDir = <bake>/patched-game` iff any applied target differs from the game dir, else the resolved `gameDir`.
4. **Baking** (`stardewmapi-nx-baking generate`): `--mods <mods-dir> --output <bake>/catalog --smapi-dll <no-JIT StardewModdingAPI.dll> --game-dir <aotGameDir> --patch-plan <bake>/patch-plan.json --json <bake>/baking-result.json [--monogame-dll <dll>] [--compile]` (`baking.log`). Validates `baking-result.json` + `baked-catalog.json` JSON; locates `BakedMods.dll` (`catalog/bin/Release/net8.0/BakedMods.dll`, `find` fallback). With the bootstrap enabled by default the catalog also contains `BakedModBootstrap.g.cs`, `SwitchHostPaths.cs`, `SwitchPlatformHost.cs`, `SwitchHostBootstrap.cs`; `BakedMods.csproj` is an `Exe` whose entry point `BakedModBootstrap.Main` calls `SwitchHostBootstrap.Run(new GeneratedBakedModCatalog(), args)` → `EmbeddedEntry.Run(host, catalog)`; `stage_bake.sh` requires `BakedModBootstrap.g.cs` + `baking-result.json:bootstrapSourcePath` and verifies every host source exists (exit 1 otherwise).
5. **SMAPI internal files staging**: copies `SMAPI.config.json` → `smapi-internal/config.json`, `SMAPI.metadata.json` → `metadata.json`, `SMAPI.blacklist.json` → `blacklist.json` and `i18n/*.json` (from `<smapi-dir>/i18n`, fallback repo `external/Switch-Smapi/upstream/SMAPI/src/SMAPI/i18n`; `--smapi-internal-dir PATH` override) into `<bake>/smapi-internal/` with SHA-256 records for copying to `sdmc:/switch/StardewMAPI-nx/smapi-internal` (see [`smapi-bootstrap.md`](smapi-bootstrap.md) §4.2).
6. **Collect AOT extra inputs** into `<bake>/aot-inputs/` (copy + SHA-256 verify, dedupe by lowercase file name, skip game-assembly duplicates and non-managed mod DLLs by a PE CLI-header check):
   - `BakedMods.dll` (`baked-catalog`, when compiled; it is the executable bootstrap entry assembly with PE entry point `BakedModBootstrap::Main`);
   - SMAPI core (`smapi`): `StardewModdingAPI.dll`, `SMAPI.Toolkit.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`, `Newtonsoft.Json.dll`;
   - SMAPI runtime dependency closure from the SMAPI bin folder (`smapi-dependency`, copied when present): `Mono.Cecil.dll`, `Mono.Cecil.Pdb.dll`, `Pathoschild.Http.Client.dll`, `TMXTile.dll`, `Markdig.dll`, `System.Net.Http.Formatting.dll`, `Newtonsoft.Json.Bson.dll` (the non-game, non-BCL references of the no-JIT `StardewModdingAPI.dll`/`SMAPI.Toolkit.dll`; game assemblies and BCL DLLs are not copied; `HtmlAgilityPack.dll`/`VdfConverter.dll`/`Mono.Cecil.Mdb.dll`/`Mono.Cecil.Rocks.dll` are not referenced and not copied);
   - `0Harmony.dll` (`harmony`, if found/built; missing warns + hint, or exit 3 when a mod DLL contains `0Harmony`/`HarmonyLib`);
   - mod DLLs (`mod-entry` for manifest `EntryDll`, `mod-dependency` otherwise; game-name duplicates skipped as `gameDuplicate`, native/bad-mod DLLs as `nonManaged`, repeated names as `duplicates`).
7. **Manifest** `<bake>/bake.json` (`stardewmapi-nx.bake/1`): `status`, `generatedAt`, `version` (from `--version VER`, else `prepare.json` version, else `STARDEWMAPI_NX_VERSION`/git describe/`0.0.0-dev`), `stageVersion`, paths (`workdir`, `outputDir`, `prepareDir`, `patchDir`, `modsDir`, `gameDir`, `gameDirMode`, `aotGameDir`, `patchedGameDir`, `paths` incl. `bootstrapSource`/`smapiInternal`), `tools` (dotnet, CLIs, `smapi` {dir, dll, bytes, sha256}, `monogame`), `mods[]` (discovery fields + `dlls[]` bytes/sha + baked `hostDirectory`/`entryType`/`assemblyName`/`bakedHash`), counts, `patcherPlan`, `patchApplication`, `baking` (mode, success, files, assembly bytes/sha256, mod counts, `proxies` {interfaces, requests, sourceHash}, compile, filesWritten, diagnostics), `bootstrap` (enabled, entryType, entryPoint, `defaultAssembly` = `/BakedMods.dll`, entrySource, hostSources, assembly, aotInput, `smapiInternal` {dir, hostPath, status, configSource, i18nSource, fileCount, files[]}, `linkEnv.DEFAULT_ASSEMBLY`), `aotInputs` (count, totalBytes, files[] name/role/sourceKind/source/bytes/sha256, skipped, missing, harmony {found, path, built, source}), `patchedGame` summary, `files[]` (all outputs with bytes + SHA-256 except `aot-inputs/`/`patched-game/`) and `notes`. The manifest is generated by `python3`, validated before rename and validated again after.

### 2.3 Outputs (NPCMapLocations 3.5.2 run)

Workdir: `C:\Users\DreadLord\AppData\Local\Temp\opencode\mod-bake\work`; prepared/patch stages copied from the retained `bringup-v3` workspace (same game + compat-MonoGame patched set; `prepare/overlay/romfs/aot_config.ini` kept `svc_io_redirect = true`), with `prepare/mods/NPCMapLocations` replaced by a copy of the desktop mod (manifest, `NPCMapLocations.dll`, `assets/`, `i18n/`). `stage_prepare.sh` / `stage_patch.sh` were not re-run.

- Discovery: 1 mod (`Bouhm.NPCMapLocations` "NPC Map Locations" 3.5.2, `NPCMapLocations.dll` 161,792 B SHA-256 `5198a381238f10e991da70a9a06e730541711c9945e6d866b35d8dca5921b5cb`, host directory `sdmc:/switch/StardewMAPI-nx/Mods/NPCMapLocations`, entry type `NPCMapLocations.ModEntry`), 0 content packs, 1 mod DLL.
- Patcher plan: **0 attribute patches, 0 dynamic Harmony calls** (`patch-plan.json` = `[]`, 2 B; `patch-plan-full.json` 44 B) → **passthrough**; `patched-game/` = 243 DLLs, 0 differing from `<patch>/game/managed`; `aotGameDir` = `<patch>/game/managed`.
- Baking (`--compile`, exit 0, 0 warnings/0 errors; 3 proxies / 3 requests: NPCMapLocations GMCM 10 members, NPCMapLocations BetterGameMenu 1 member, SMAPI GMCM 5 members):

| File (under `<bake>/`) | Bytes | SHA-256 |
|---|---:|---|
| `catalog/BakedModCatalog.g.cs` | 2,477 | `3c62cb070b929b57b7477d81f5178e08f262bac1dec36120d20dde1aa2b5434f` |
| `catalog/GeneratedApiProxies.g.cs` | 28,158 | `a6e1db87b03c8d41d0fd6dfbbb5a8e6e9834dd6d654440b9f1aa5c7d0fe99bee` (matches the earlier baking doc `sourceHash`) |
| `catalog/api-proxies.json` | 35,358 | `70aa98268fa4ed3a1654e0fa3752720e63671d21257cfbe73a7a19ed39a28fbb` |
| `catalog/BakedMods.csproj` | 3,170 | `f8f0b8795928bcdc8da7dc3bb6000fc504abe33294ab02057c2b41c9a652d718` |
| `catalog/baked-catalog.json` | 2,996 | `283725ff25f033f552e4430352e03a4308309a0f783e2d62fe76cbea2cc76d4a` |
| `catalog/bin/Release/net8.0/BakedMods.dll` | 17,920 | `999eefb183f56f00b23de42ff0954dc832e7f40504ce0e5ad6db3bd7e66329dd` |
| `patch-plan.json` / `patch-plan-full.json` | 2 / 44 | `4f53cda1…` / `a2e8a4b5…` |
| `mods.json` | 1,511 | `2aabd53d…` |
| `baking-result.json` / `baking.log` / `patcher-plan.log` / `harmony-build.log` | 6,729 / 2,253 / 336 / 458 | in `bake.json.files[]` |
| `bake.json` (`stardewmapi-nx.bake/1`) | 16,998 | validated with Python `json.load` and PowerShell `ConvertFrom-Json` |

(`BakedMods.dll` SHA-256 differs from the earlier `npcml-bake` doc value `2ce220ea…` because the SDK MVID embeds the compile-time source path, as noted in `baked-mod-catalog.md` §7.5.)

`aot-inputs/` — **14 files, 3,517,200 B**:

| File | Role | Bytes | SHA-256 (from `bake.json`) |
|---|---|---:|---|
| `BakedMods.dll` | baked-catalog | 17,920 | `999eefb183f56f00b23de42ff0954dc832e7f40504ce0e5ad6db3bd7e66329dd` |
| `StardewModdingAPI.dll` (no-JIT) | smapi | 1,036,288 | `a82cce6e2af27891bbee174e78f958b0f4258901c53bf9397fa538025db89a3e` |
| `SMAPI.Toolkit.dll` | smapi | 157,184 | `7c4b25319c75fdb079df7b85bb3019b9050fba02c5a526c1f146470394b1217f` |
| `SMAPI.Toolkit.CoreInterfaces.dll` | smapi | 13,824 | `c275a66a777028e60c8bf015e5131dff037ac341c1b8c95771443a1321a32ac8` |
| `Newtonsoft.Json.dll` | smapi | 723,368 | `a28c251dfe36d881e9e2462e171441b8b0ec156fe3f452602c9149b1b9efe05b` |
| `Mono.Cecil.dll` | smapi-dependency | 361,472 | `831dca77470d85cb6ffbea3072daa7a3df5b7c9fcfd9c3f43674a9be99d4bfcf` |
| `Mono.Cecil.Pdb.dll` | smapi-dependency | 90,112 | `a332332633fbcb20e8d50e49b4db7bd1557721417122cf0c5f4c42f2332391d0` |
| `Pathoschild.Http.Client.dll` | smapi-dependency | 59,904 | `b56344e04c86857c01459471c244570d39177ed7ad9f2de682b7c7fa2d1858c0` |
| `TMXTile.dll` | smapi-dependency | 52,224 | `e71ff780e56da8dfb9f8fcd169a9f56d6556538374e8b080709ca0b0772e0167` |
| `Markdig.dll` | smapi-dependency | 481,280 | `469997fbd3988d6c7665cf23c9bceb635e504f02dabd6ef7bff674a47a3c0a71` |
| `System.Net.Http.Formatting.dll` | smapi-dependency | 189,360 | `61fb9dfd0bf26b6a5be8a2aac62611c0034330fad2fac7ab112a146129f125d1` |
| `Newtonsoft.Json.Bson.dll` | smapi-dependency | 97,720 | `f3c56166d7f90296bbe6b03f64335623c3165ed25948288f1f316fa74dd8327f` |
| `0Harmony.dll` (facade, `--build-harmony`) | harmony | 74,752 | `fdf06cc813ea2062a4b1836f5ddf545cccb95eaa3ce780329099c432d6150d51` |
| `NPCMapLocations.dll` | mod-entry | 161,792 | `5198a381238f10e991da70a9a06e730541711c9945e6d866b35d8dca5921b5cb` |

Additional `stage_bake.sh` checks:

- `--dry-run` with a fresh `--output-dir`: exit 0, directory not created.
- `--baking-cli` pointing to a missing DLL: exit 3 with build hint.
- `--no-compile --patch-plan <bake>/patch-plan.json` into a separate output dir: exit 0, catalog sources generated without `BakedMods.dll`, 13 AOT inputs (no `BakedMods.dll`), `baking.mode = "generate-only"`, `baking.compile.requested = false`.
- Provided one-entry plan (`patcher-plan-smoke/applied-sample.json`, prefix/status applied): parsed as `entries=1 applied=1 supportedNonDynamic=1`; Patcher apply ran on the copied `patched-game/` (NPCMapLocations has no patches → report 0 applied / 0 written), `patchApplication.mode = "applied"`, `ran = true`, `patchedGameDiffers = false`, `aotGameDir` stayed the original game dir. The branch where a real patch modifies a game DLL (`patchedGameDiffers = true` → `aotGameDir = patched-game`) was not exercised (no Harmony-using test mod).
- `--build-harmony`: built the facade (`0Harmony.dll` 74,752 B, 0 warnings/0 errors) into `external/Switch-Smapi/upstream/SMAPI/src/0Harmony/bin/Release/` and copied it to `aot-inputs`.

### 2.4 Bootstrap + SMAPI internal staging (2026-12-20 integration)

`stardewmapi-nx-baking` now emits the executable bootstrap by default (`--no-bootstrap` restores the catalog-only `Library` output), and `stage_bake.sh` verifies/records it. Details and fork citations are in [`smapi-bootstrap.md`](smapi-bootstrap.md). Re-run of the NPCMapLocations 3.5.2 flow in scratch `C:\Users\DreadLord\AppData\Local\Temp\opencode\smapi-boot\work` (exit 0):

- `catalog/` adds `BakedModBootstrap.g.cs` (1,214 B), `SwitchHostPaths.cs` (2,833 B), `SwitchPlatformHost.cs` (5,208 B), `SwitchHostBootstrap.cs` (6,284 B); `BakedMods.csproj` becomes `<OutputType>Exe</OutputType>`; `baked-catalog.json` adds `bootstrap { entryType: StardewMAPI.Nx.Baked.BakedModBootstrap, entryPoint: Main, defaultAssembly: /BakedMods.dll, entrySourceFile, hostSources[] }`.
- `BakedMods.dll` **26,624 B** (was 17,920 B), SHA-256 `17fdb3a3…`, compile **0 warnings / 0 errors**; PE entry point token `0x06000057` → `StardewMAPI.Nx.Baked.BakedModBootstrap::Main` (`rva=0x393E`), new reference `System.Console 8.0.0.0`; the old library catalog DLL has `entryPointToken=0`. `aot-inputs/` = **14 files, 3,525,904 B** (`BakedMods.dll` still role `baked-catalog`, first file).
- `smapi-internal/` = **19 files** (`config.json` 6,859 B `ae2e83af…` from `SMAPI.config.json`, `metadata.json` 46,068 B `0c46ee7e…`, `blacklist.json` 1,837 B `07e010fb…`, 16 `i18n/*.json` from `<smapi-dir>/i18n`), status `staged`; new `--smapi-internal-dir PATH` / `STARDEWMAPI_NX_SMAPI_INTERNAL_DIR` override; warnings when config/i18n sources are missing. Copy this directory to `sdmc:/switch/StardewMAPI-nx/smapi-internal` on the SD card (`SCore.ReloadSettings` falls back to `SConfig.CreateNoJitDefaults()` without `config.json`; `ReloadTranslations` logs a warning without `i18n/`; `metadata.json` is optional via `LoadModDatabaseForNoJit`).
- `bake.json` adds `bootstrap` (incl. `linkEnv.DEFAULT_ASSEMBLY = "/BakedMods.dll"`, `assembly`, `aotInput`, `smapiInternal.files[]`), `paths.bootstrapSource`, `paths.smapiInternal`; final logs print `bootstrap: entry=… default_assembly=/BakedMods.dll`, `smapi-internal: … (status=staged)`, `next stage_link env: DEFAULT_ASSEMBLY=/BakedMods.dll`; dry-run prints the same plan. `--no-compile` run: exit 0, 13 inputs (3,499,280 B), `bootstrap.enabled=true`, `assembly=null`, `aotInput=null`.
- ILLink (extras flags, scratch `/exp`): 105 DLLs, **21,957,120 B** (+9,216 B), 341 warnings / 0 errors; trimmed `BakedMods.dll` keeps entry point `0x06000061` → `BakedModBootstrap::Main` and all `StardewMAPI.Nx.Host.*` types. Single-module AOT: **2,765/2,765 methods**, object 4,308,136 B (+79,024 B), `.text` 1,138,712 B (+22,624 B).
- To link a mod NRO: `DEFAULT_ASSEMBLY=/BakedMods.dll` for `stage_link.sh` (Makefile rewrites template `default_assembly`; a staged `romfs/aot_config.ini` overlay is kept unchanged — update/remove it). `src/native/main.c` needed no change.
- Tests: `tests/StardewMAPI.Nx.Baking.Tests` 76 passed (65 + 11 bootstrap tests); full solution 714 passed / 0 failed.

---

## 3. `scripts/stage_aot.sh` — extra managed roots

### 3.1 Contract

- `--extra-assemblies-dir PATH` (repeatable) / `AOT_EXTRA_DIRS` (comma-separated): each directory must exist (else exit 3) and its top-level `*.dll` files are scanned with the same `python_pe_scan` inspector as the game dir. Managed DLLs are appended after the game roots; native DLLs are skipped (`extraNonManaged`); a file name already selected (case-insensitive) is skipped as `extraDuplicate` with the existing root kept (game roots win); `--exclude`/`AOT_EXCLUDE` still applies (`userExcluded`). Without extras none of this runs and selection/trim/AOT output is identical to the previous script (verified: `System.Collections.dll` smoke 5 modules, 34,336/34,787 methods, `.text` 14,997,768 B; 71-module game AOT identical to the retained baseline manifest). Extra edge test (a directory with duplicate `BmFont.dll`, native `libSkiaSharp.dll` and `NPCMapLocations.dll` via `AOT_EXTRA_DIRS`): 15 game+extra roots selected, `Extra roots: 1 selected, skipped non-managed=1 duplicate=1`.
- Extras are staged into `<aot>/inputs/` (SHA-256 verified) and passed to ILLink as `-a` roots with `-d inputs` (so extra and game references resolve). `input-filter.tsv` gets category `extra`; manifest additions:
  - `inputs[].source` (alias of `rawSource`) is `"extra"` for extra roots, `"game-input"` / `"sdk-corelib"` / `"sdk-framework"` otherwise; extra inputs carry `rawPath: inputs/<name>`, raw/trimmed bytes, SHA-256, MVID.
  - `trimRoots[]` includes game + extra roots with `"source"` (`game-input`/`extra`).
  - `inputFilter.extra` (names), `inputFilter.extraAssemblies` (`dirs[]`, `count`, `names[]`, `sources[]`), `inputFilter.skipped.extraNonManaged`/`extraDuplicate`, `inputFilter.counts` additions; `selected`/`selectedCount` = total ILLink roots (14 game + N extra).
  - `totals`: `inputRoots`, `gameInputRoots`, `extraInputRoots`, `extraInputBytes`, `extraCompiledMethods`, `extraTotalMethods`, `extraSkippedMethods`, `extraObjectBytes`, `extraTextBytes`; existing totals kept.
  - `illink.extraArgs` (e.g. `["--disable-opt","ipconstprop"]`) and `notes` entries for the extra roots, the ILLink workaround and the CALL26 budget.
- **Module order** (registration header / `aot-modules.txt` / compile order): `System.Private.CoreLib.dll` first, then non-extra (game/framework) trimmed modules sorted `LC_ALL=C`, then extra trimmed modules sorted `LC_ALL=C`. Without extras this equals the old CoreLib + C-locale sort. Verified: header symbol 1 = `mono_aot_module_System_Private_CoreLib_info`, last 14 = `0Harmony … TMXTile` in C order.
- MVID/SHA-256 binding covers extras like game modules (all 105 matched trimmed↔RomFS).

### 3.2 ILLink Debug assert workaround (`--disable-opt ipconstprop`)

With extras staged, the mono-nx SDK's Debug `illink.dll` 9.0.0 aborts while marking:

```text
Process terminated. Assertion failed.
Invalid IL or a bug in the scanner
  at Mono.Linker.Dataflow.ReflectionMethodBodyScanner.WarnAboutInvalidILInMethod(MethodBody, Int32) ...:85
  at Mono.Linker.Dataflow.MethodBodyScanner.Scan(MethodIL, InterproceduralState&) ...:652
  at Mono.Linker.Dataflow.ReflectionMethodBodyScanner.Scan(...) ...:74
  ...
  at Mono.Linker.Steps.MarkStep.MarkMethodBody(...)
```

Evidence (all in `stardewmapi-nx-toolchain:20260219-rel3`, full `-d inputs` search path):

| Root | Stock ILLink | `--disable-opt ipconstprop` | `--disable-opt substitutefeatureguards` / `unusedtypechecks` | All optimizations disabled |
|---|---|---|---|---|
| 28 roots (14 game + 14 extra) | abort 134 (`Invalid IL…`) | — | — | — |
| `SMAPI.Toolkit.dll` single root | abort 134 | **OK (55 DLLs)** | single disables still abort 134 | OK (55 DLLs) |
| `StardewModdingAPI.dll` single root | abort 134 | OK (72 DLLs) | — | — |
| `System.Net.Http.Formatting.dll` single root | abort 134 | OK (47 DLLs) | — | — |
| `Pathoschild.Http.Client.dll`, `Markdig.dll`, `Mono.Cecil.dll`, `Newtonsoft.Json.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`, `TMXTile.dll` single roots | OK | OK | — | — |

So the trigger is the `ipconstprop` optimization (interprocedural constant propagation on return values) after it rewrites call sites in valid IL; disabling it globally is the minimal change that avoids the Debug-only `Debug.Fail` (in a Release ILLink `Debug.Fail` would be compiled out). `stage_aot.sh` adds `--disable-opt ipconstprop` **only when `EXTRA_DIRS_RESOLVED` is non-empty**; logs `ILLink extra args (extras present): --disable-opt ipconstprop`, records `illink.extraArgs`, and documents it in `notes`. Without extras the ILLink command is unchanged. (This slightly reduces constant propagation; `ipconstprop` is not a semantic transformation.)

---

## 4. AOT results with extras (28 roots)

Toolchain: `stardewmapi-nx-toolchain:20260219-rel3`; command:
`/repo/scripts/stage_aot.sh --workdir /workdir --extra-assemblies-dir /workdir/build/bake/aot-inputs`
(log `logs/aot.log`, manifest `logs/aot-extras-manifest.json`).

- Inputs: 243 game DLLs scanned → 14 game roots (63 non-managed, 165 runtime/BCL, 1 default-excluded `CPExtBmFont.dll`); extras: 14 selected, 0 non-managed, 0 duplicate; total 28 roots.
- ILLink: 105 output DLLs, **341 warnings, 0 errors**, 21,947,904 B, 18,370 ms (`extraArgs: ["--disable-opt","ipconstprop"]`). 105 = 71 baseline-equivalent + 14 extra + **20 additional framework modules** pulled by SMAPI/Toolkit/Newtonsoft/Formatting (e.g. `System.Private.DataContractSerialization`, `System.Data.Common`, `Microsoft.CSharp`, `System.Private.Xml.Linq`, `System.Reflection.Metadata`, `System.Collections.Immutable`, `System.IO.Compression`, `System.Drawing.Primitives`, `System.Net.Quic`, plus small facades) — added non-extra modules total 16,135,896 B `.text`; existing modules grew by 5,168,480 B (e.g. `System.ComponentModel.TypeConverter` 18,816 → 1,679,952, `System.Diagnostics.TraceSource` 10,568 → 1,126,120, `System.Linq.Expressions` +606,736, `System.Private.Xml` +506,816, `System.Net.Http` +486,688, `System.Private.CoreLib` +397,992).
- AOT: **105 modules** (71 game/framework-equivalent + 34 new), **368,701/369,520 methods compiled** (819 skipped; extra inputs 79,828/79,847, skipped 19), objects **566,444,456 B**, `.text` **149,034,568 B**, AOT 143,980 ms, stage 189,671 ms; 105/105 RomFS MVID + SHA-256 matched; CoreLib first.

Extra-root modules (source `"extra"`):

| Module | Compiled/Total | Skipped | Object bytes | `.text` bytes |
|---|---:|---:|---:|---:|
| `0Harmony.dll` | 3,163/3,163 | 0 | 4,731,560 | 1,242,600 |
| `BakedMods.dll` | 2,702/2,702 | 0 | 4,229,112 | 1,116,088 |
| `Markdig.dll` | 6,968/6,968 | 0 | 11,214,760 | 3,188,872 |
| `Mono.Cecil.Pdb.dll` | 3,757/3,757 | 0 | 5,553,936 | 1,409,064 |
| `Mono.Cecil.dll` | 10,248/10,259 | 11 | 13,274,832 | 3,191,664 |
| `NPCMapLocations.dll` | 5,728/5,728 | 0 | 8,844,488 | 2,148,456 |
| `Newtonsoft.Json.Bson.dll` | 5,017/5,017 | 0 | 7,893,400 | 1,909,960 |
| `Newtonsoft.Json.dll` | 11,610/11,614 | 4 | 16,685,952 | 4,112,336 |
| `Pathoschild.Http.Client.dll` | 3,629/3,629 | 0 | 5,650,824 | 1,400,072 |
| `SMAPI.Toolkit.CoreInterfaces.dll` | 5/5 | 0 | 10,600 | 536 |
| `SMAPI.Toolkit.dll` | 4,971/4,971 | 0 | 7,664,768 | 1,914,936 |
| `StardewModdingAPI.dll` | 16,323/16,327 | 4 | 25,503,928 | 5,771,608 |
| `System.Net.Http.Formatting.dll` | 4,816/4,816 | 0 | 7,121,080 | 1,727,624 |
| `TMXTile.dll` | 891/891 | 0 | 1,116,792 | 278,776 |
| **Extra totals** | **79,828/79,847** | **19** | **119,496,032** | **29,412,592** |

Comparison to the retained 71-module baseline (`trampolines/work/build/aot/aot-manifest.json`): baseline 231,833/232,629 compiled, objects 364,064,336 B, `.text` 98,317,600 B. With extras: +136,868 compiled methods, +202,380,120 B objects, +50,716,968 B `.text`.

Minimal 7-extra variant (ILLink only; `0Harmony`, `BakedMods`, `NPCMapLocations`, `Newtonsoft.Json`, SMAPI core 3, no optional SMAPI deps): 94 output DLLs (71 baseline + 23), 19.8 MB trimmed (vs 15.48 MB baseline / 21.95 MB full); removes `Markdig`, `Mono.Cecil*`, `Newtonsoft.Json.Bson`, `Pathoschild.Http.Client`, `System.Net.Http.Formatting`, `TMXTile`, `System.Private.DataContractSerialization` and 3 tiny facades. This subset was not AOT/link-tested; at the full run's ~7.8× trimmed→`.text` delta ratio it would still add ~33 MB `.text`, over the ~24 MB CALL26 headroom (section 5).

---

## 5. Link + boot end-to-end

### 5.1 Full extras link — blocked by the CALL26 budget

`stage_link.sh` (repo hooks: `MGRUNTIME_LIB_DIR=/inputs/mgruntime`, `MGRUNTIME_INCLUDE_DIR=/inputs/mgruntime/include`, `VULKAN_LIB_DIR=/inputs/turbo/lib`, `VULKAN_HEADERS_DIR=/inputs/vulkan-headers`, `DEFAULT_ASSEMBLY=/Stardew Valley.dll`, `EXTRA_SOURCES=/inputs/turbo/stubs/switch_elf_stubs.c`) over the 105-module AOT fails in the link step (`logs/link-extras-fail.log`):

```text
/workdir/build/aot/obj/0Harmony.o:(.data.rel.ro+0x0): relocation truncated to fit: R_AARCH64_CALL26 against `.text'
... (0x4, 0x8, ...; additional relocation overflows omitted)
collect2: error: ld returned 1 exit status
```

Cause: the AArch64 `CALL26` relocation is ±128 MiB. `src/native/aot-method-tables.ld` moves the AOT method tables (`.data.rel.ro`) into `.mono_aot_method_tables` right before `.rodata`, which worked for the 71-module baseline because ELF `.text` was 109,050,928 B (`0x67ff830`) with ~24.2 MB headroom to the 128 MiB limit. With 105 modules the AOT `.text` alone is 149,034,568 B (+50.7 MB over the 98,317,600 B baseline), so ELF `.text` would be ~159.8 MB and even the relocated method tables (after `.text`) are >128 MiB from early methods. **No NRO with the full baked/mod AOT set could be produced**, so no boot of an extras NRO was possible.

Possible fixes (not in this task's scope; all outside the files this task was allowed to touch or require trimming):
1. Reduce AOT `.text` by ≥~26 MB (ELF budget): trim SMAPI/Newtonsoft unused code with ILLink descriptors or custom roots (no-JIT SMAPI still contains offline rewriters/Mono.Cecil references, update checks, commands, Markdig/Pathoschild/Http.Formatting code), drop or link-time exclude the optional SMAPI dependency closure (Mono.Cecil/Pdb, Markdig, Formatting, Bson, Pathoschild, TMXTile ≈ 13.1 MB `.text` plus framework bloat), and/or trim game/framework BCL usage; note the minimal 7-extra ILLink trim still looks over budget.
2. Change the link layout in `src/native` (not touched here): place `.mono_aot_method_tables` near the middle of `.text`/use veneers/long-branch stubs, split AOT objects across multiple images/overlays, or use LLVM/other codegen; `aot-method-tables.ld` alone cannot solve a >128 MiB `.text` span.

### 5.2 No-extras regression (surface-identical AOT → link → NRO → NeXium boot)

After saving the extras manifest/logs, `stage_aot.sh --workdir /workdir` (no extras) produced byte-identical metrics to the retained baseline: 71 modules, 231,833/232,629 compiled (796 skipped), objects 364,064,336 B, `.text` 98,317,600 B, ILLink 13,492 ms, AOT 95,048 ms, no `ILLink extra args`. `stage_link.sh --version 0.1.0-mod-bake` succeeded (`logs/link.log`):

| Artifact (`work/build/link/`) | Bytes | SHA-256 |
|---|---:|---|
| `StardewMAPI-nx.nro` | 227,162,332 | `a80f7c0ad1b148b50ecb57b67c77e1ca50b188a11aa1485613f914d76a068937` |
| `StardewMAPI-nx.elf` | 361,914,168 | `e214cb60eb5eed85a85e649c7f4fafab552af48f21fc7feb8142e52e543947cf` |
| `StardewMAPI-nx.map` | 17,521,891 | `6226a04b1466af1a3fe110a05818ff095e3461ef16b3b62daf1fea6e7bc68304` |

`link-manifest.json`: `aotObjects 71`, `romfsFiles 73`, `romfsBytes 47,371,287`, `nroMagicOffset 16`, AOT manifest SHA-256 `ecdb82cc…`; ELF `.text` `0x67ff830` (109,050,928 B), `.mono_aot_method_tables` at `0x68024f0` size `0xf4c74` (1,002,612 B) before `.rodata`; `aarch64-none-elf-nm -u` **0** undefined symbols; 71 `mono_aot_module_*_info` symbols; NRO header `HOMEBREW` + `NRO0` at 0x10.

Boot: isolated copy of the retained `nexium-data` (3,561 files / 561,627,419 B Content) + `scripts/boot_nexium_v3.ps1` harness (`NEXIUM_DATA_ROOT=<scratch>/nexium-data`, `NEXIUM_DIAG=lite`, `NEXIUM_LOG_LEVEL=debug`, `svc_io_redirect = true` overlay so managed stdout/stderr goes to the emulator log; **no `launcher.log`** is created in this mode). Result (`boot/nexium-gameonly.log`, 1,496,631 B / 9,773 lines; harness wait 45 s, process still alive → killed):

- `mono_jit_exec` → Vulkan/NVK device up (`NVIDIA Tegra X1 (GM20B) (NVK GM20B)`), `libnx heap: 0x400000000-0x440000000 (1024 MB)`, `mono heap: 0x440000000-0x460000000 (512 MB)` (current `src/native` heap split; earlier `vanilla-nro-bringup-v3.md` runs logged 768 MB + 768 MB — this is the likely reason the previous GPU OOM did not recur, not proven here).
- **80 `Content/` file opens** (vs 51 XNBs before the old `Characters/Farmer/pants.xnb` OOM): all `Data/*` files, `LooseSprites`, `Maps`, `TileSheets`, `Characters/Farmer/{hairstyles,shirts,pants,hats,accessories}.xnb`, `TileSheets/ChairTiles.xnb`, `LooseSprites/font_{bold,colored}.xnb`, `TileSheets/Projectiles.xnb`, `Fonts/{SpriteFont1,SmallFont,tinyFont}.xnb`, `Strings/StringsFromCSFiles.xnb`, `Data/{Furniture,Boots,hats,Mannequins,Trinkets,AdditionalWallpaperFlooring}.xnb`, `Strings/{Tools,Weapons}.xnb`, `LooseSprites/PlayerStatusList.xnb`, `Data/AudioChanges.xnb`, `Minigames/{Clouds,TitleButtons}.xnb`, `Data/AdditionalLanguages.xnb`.
- `IGBP::Connect` / `SetPreallocatedBuffer` created the 1920×1080 swapchain (3 buffers), `startup_preferences` was read/written, then the emulator kept running in the title/main loop with GPU pushes; `stuck-cpu` warnings (1,572) reflect the idle/present spin. **0 `[ERROR]` lines, no `null-deref`/`Fatal`/SGen assertion, no `ErrorLogs` directory**, no `Emulation complete` (game never exited; killed by harness). The game-only NRO is functionally healthy in NeXium.

### 5.3 Runtime wiring status: managed bootstrap done, link still blocks

`src/native/main.c` (unchanged) opens the `aot_config.ini` `default_assembly` and calls `mono_jit_exec` on it; it does not hard-code `Stardew Valley.dll`. The missing `EmbeddedEntry.Run(host, catalog)` call is now supplied in managed code: for mod builds set `default_assembly = /BakedMods.dll` (`DEFAULT_ASSEMBLY=/BakedMods.dll` env for `stage_link.sh` when building from the template config; a staged `prepare/overlay/romfs/aot_config.ini` is kept unchanged by `src/native/Makefile` and must be updated/removed). `BakedMods.dll` is an Exe whose generated `BakedModBootstrap.Main` calls `StardewMAPI.Nx.Host.SwitchHostBootstrap.Run(new GeneratedBakedModCatalog(), args)` → `StardewModdingAPI.Hosting.EmbeddedEntry.Run(host, catalog)` → `SCore.RunEmbedded` → `SGameRunner.Run()` (the game's `GameRunner` subclass), so the game's `Program.Main` is not invoked. `Exit` records the code and returns through `Main` to the launcher (`main.c` logs `managed Main returned`). The `BakedMods.dll` entry point is preserved by ILLink (`0x06000061` → `BakedModBootstrap::Main`) and AOT (2,765/2,765 methods). Still required before mods can actually load in a booted NRO: (1) an extras NRO that links (the CALL26 `.text` budget below), (2) `smapi-internal/` copied to `sdmc:/switch/StardewMAPI-nx/smapi-internal`, and (3) mod data directories copied to `sdmc:/switch/StardewMAPI-nx/Mods/<folder>` (see [`smapi-bootstrap.md`](smapi-bootstrap.md) §4.2, §7). None of this has been run on mono-nx/NeXium/hardware yet; the `sdmc:`-prefixed path semantics of `System.IO` on mono-nx remain to be verified (`smapi-bootstrap.md` §7.3).

---

## 6. Gaps and next steps

1. **AOT CALL26 budget (blocking extras NRO):** 105-module `.text` 149 MB exceeds the ±128 MiB link window; see §5.1. The bootstrap adds +22,624 B `.text` (module `.text` 1,138,712 B, 2,765/2,765 methods; total estimate 149,057,192 B), so it does not change the verdict. Options: trim SMAPI unused code/optional dependency closure with ILLink descriptors (the biggest wins are `StardewModdingAPI` 5.77 MB, `Newtonsoft.Json` 4.11 MB, `Mono.Cecil` 3.19 MB, `Markdig` 3.19 MB, `System.Net.Http.Formatting` 1.73 MB, `Pathoschild` 1.40 MB, `Mono.Cecil.Pdb` 1.41 MB, `Newtonsoft.Json.Bson` 1.91 MB, plus pulled framework deltas), keep optional DLLs in RomFS without AOT only if the runtime never reaches them (not safe for static AOT), or change the `src/native` linker layout/veneers/multi-image approach. The minimal 7-extra ILLink-only measurement (19.8 MB trimmed vs 15.48 MB baseline) suggests trimming is required even without the optional closure.
2. **Launcher/SMAPI bootstrap (managed side done):** `StardewMAPI.Nx.Host` (`SwitchPlatformHost : IPlatformHost` with the `sdmc:/switch/StardewMAPI-nx` layout, `WriteToConsole=false`, `LogSink` → `Console.Out`+flush with swallowed failures, `ExitCallback`/`HostExitState`, no `Environment.Exit`) + generated `BakedModBootstrap.Main` (`BakingOptions.EnableBootstrap` default true) + `BakedMods.dll` Exe are implemented and host-verified; `stage_bake.sh` records `bootstrap.defaultAssembly = /BakedMods.dll` and logs `DEFAULT_ASSEMBLY`. Left: link with `DEFAULT_ASSEMBLY=/BakedMods.dll` (and fix/remove a staged `overlay/romfs/aot_config.ini` whose `default_assembly` is `/Stardew Valley.dll`), copy `smapi-internal/` to `sdmc:/switch/StardewMAPI-nx/smapi-internal`, and verify on mono-nx/NeXium/hardware (`smapi-bootstrap.md` §7).
3. **Mod data staging:** `stage_bake.sh` copies SMAPI internal files (`smapi-internal/`) and DLLs only; `BakedModCatalog` `DirectoryPath` values are host paths (`sdmc:/switch/StardewMAPI-nx/Mods/<folder>`). `manifest.json`, `assets/`, `i18n/`, config/data files must be copied to those SD directories by packaging/payload staging (not done here; `bake.json.mods[].hostDirectory`/`directory` records the mapping). Content packs are resolved by the baker and have `ModType: null` but no data files are staged. `smapi-internal/` (config.json, metadata.json, blacklist.json, i18n/*.json) is staged under `<bake>/smapi-internal/` and also still needs copying to the SD card.
4. **Harmony-using mods:** Patcher `plan`/`apply` supports static attribute `prefix`/`postfix`/`finalizer` only; transpilers, dynamic `Harmony.Patch*` calls and instance patch methods are unsupported and recorded as such; `0Harmony.dll` facade is required (missing → warning, or exit 3 if a mod references it) and the 2.3.3 binding caveat from `harmony-stub-facade.md` remains. The real-patch `patchedGameDiffers → aotGameDir=patched-game` path was not exercised with a real Harmony mod (only a synthetic plan with no applied targets). A second test subject with Harmony patches is still needed.
5. **ILLink Debug assert:** `--disable-opt ipconstprop` is a workaround; a Release/newer ILLink or a patched SDK toolchain would avoid the Debug-only abort and keep constant propagation. It also slightly increases trimmed output size.
6. **Stage_bake manifest/plan validation:** `plan` for scan-only Patcher output marks supported attribute patches `skipped` (reason "plan built from scan results only"); `stage_bake.sh` treats `prefix`/`postfix`/`finalizer` with status != `unsupported` as applicable and then relies on `Patcher apply`'s report for applied counts. If a provided plan is from a previous apply, apply is re-run on the mods/game copy; this is documented in `bake.json`.
7. **Byte-identical AOT check for extras:** two full extras AOT runs produced identical totals/method counts/object/text sizes; per-module logs are under `work/build/aot/logs/` (not all copied to `logs/`).

---

## 7. Verification summary and scratch layout

Commands run (all evidence under `C:\Users\DreadLord\AppData\Local\Temp\opencode\mod-bake\`):

- `bash -n scripts/stage_bake.sh` (exit 0), `bash -n scripts/stage_aot.sh` (exit 0); `scripts/stage_bake.sh --version` → `stage_bake.sh 1.0.0 (stardewmapi-nx)`; `--help` OK.
- `stage_bake.sh` dry-run (fresh output dir not created), missing `--baking-cli` (exit 3), real NPCMapLocations run (exit 0; `bake.json` valid JSON/PowerShell), `--no-compile --patch-plan` run (13 inputs, no `BakedMods.dll`), provided 1-patch plan + apply path (exit 0).
- `stage_aot.sh` no-extras smoke (`System.Collections.dll`: 5 modules, 34,336/34,787 methods, `.text` 14,997,768 B, exit 0); extras edge dry-run (`AOT_EXTRA_DIRS`: 1 selected, 1 non-managed, 1 duplicate); full extras run (exit 0; 105 modules, 368,701/369,520 methods, `.text` 149,034,568 B; manifest `illink.extraArgs`, `inputs[].source`, `inputFilter.extra`/`extraAssemblies`, `trimRoots` extras verified) twice with identical totals.
- `stage_link.sh` full extras (exit 2, CALL26 truncation; `logs/link-extras-fail.log`); no-extras run (exit 0, NRO 227,162,332 B `a80f7c0a…`, ELF 361,914,168 B `e214cb60…`, `nm -u` 0, 71 module symbols, `.mono_aot_method_tables` 1,002,612 B).
- NeXium 0.1.0 boot of the no-extras NRO (`boot/nexium-gameonly.log`): 80 Content opens, 0 errors, no `ErrorLogs`, no `Emulation complete` within 45 s (title/main loop; harness killed the process); no `nexium` process left running; `%APPDATA%\NeXium\NRO\StardewMAPI-nx.nro` removed by the harness.
- Bootstrap integration (scratch `…\opencode\smapi-boot\`, see [`smapi-bootstrap.md`](smapi-bootstrap.md) §5): `StardewMAPI.Nx.Host` Release build 0 warnings/0 errors against real no-JIT SMAPI; NPCMapLocations bake compile 0 warnings/0 errors with `BakedMods.dll` 26,624 B, PE entry point `0x06000057 → BakedModBootstrap::Main`; `stage_bake.sh` real run exit 0 (14 inputs / 3,525,904 B, `smapi-internal/` 19 files `staged`, `bake.json.bootstrap.defaultAssembly=/BakedMods.dll`), `--no-compile` exit 0 (13 inputs), dry-run OK, `bash -n` OK; ILLink 105 DLLs / 21,957,120 B / 341 warnings / 0 errors with trimmed entry point `0x06000061 → BakedModBootstrap::Main` and host types kept; single-module AOT 2,765/2,765 methods, object 4,308,136 B, `.text` 1,138,712 B; `tests\StardewMAPI.Nx.Baking.Tests` 76 passed, `dotnet test StardewMAPI-nx.sln -c Release --no-build` **714 passed / 0 failed** (12 projects; host bootstrap adds 11 tests), `dotnet build StardewMAPI-nx.sln -c Release` **0 warnings / 0 errors**.

Scratch layout: `work/` (`build/prepare`, `build/patch`, `build/bake` {`catalog`, `aot-inputs`, `patched-game`, `bake.json`, plans/logs}, `build/aot`, `build/aot-smoke`, `build/link`), `logs/` (`bake-npcml.json`, `aot-extras.log`, `aot-extras-manifest.json`, `aot-gameonly.log`, `link.log`, `link-extras-fail.log`, edge-test logs), `boot/` (`nexium-gameonly.log`), `inputs/` (copied `mgruntime`, `turbo`, `vulkan-headers`), `nexium-data/` (copied isolated data root), `work/tools/ilcheck` etc. diagnostic artefacts (not repo files). Repository changes: `scripts/stage_bake.sh` (new), `scripts/stage_aot.sh`, `scripts/README.md`, `docs/research/mod-bake-stage.md` (this file).

---

## 8. Follow-up (2026-12-20): CALL26 budget resolved by trimming (and LLD evaluation)

Full detail, commands and budget arithmetic are in [`mods-link-budget.md`](mods-link-budget.md); summary:

- **`scripts/stage_bake.sh --minimal-aot-inputs`** collects only the minimal runtime set into `aot-inputs/`: `BakedMods.dll`, SMAPI core 4 (`StardewModdingAPI.dll`, `SMAPI.Toolkit.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`, `Newtonsoft.Json.dll`), `TMXTile.dll` (required by `SCore`'s TMX format registration), `0Harmony.dll`, mod DLLs. NPCMapLocations 3.5.2: 8 inputs / 2,246,056 B (fresh bootstrap `BakedMods.dll` 26,624 B); the six optional SMAPI deps (`Mono.Cecil*`, `Pathoschild.Http.Client`, `Markdig`, `System.Net.Http.Formatting`, `Newtonsoft.Json.Bson`) are excluded/logged; `bake.json.aotInputs.mode = "minimal"`, `excludedOptional[]`. Default stays the full closure.
- **`scripts/stage_aot.sh --extra-library-trim`** (env `AOT_EXTRA_LIBRARY_TRIM=1`) stages the SMAPI core/deps listed in `scripts/aot-trim/mod-extras-library.txt` as reference libraries (not `-a` roots; only `BakedMods.dll` + mod DLLs stay roots) and adds `-x scripts/aot-trim/mod-extras-roots.xml` (roots `StardewModdingAPI.Hosting.EmbeddedEntry.Run`) plus `--substitutions scripts/aot-trim/mod-extras-substitutions.xml` (stubs Newtonsoft.Json `DataSet`/`DataTable`/`XmlNode`/dynamic converters so `System.Data.Common`, `System.Private.Xml.Linq`, `Microsoft.CSharp`, `System.Net.Quic`, most of `System.ComponentModel.TypeConverter`/`System.Net.Http` drop). Trimmed run: 22 staged roots → **81 outputs**, 17,362,944 B trimmed, 206 warnings / 0 errors; AOT **81/81 modules, 281,988/282,786 methods**, objects **450,076,944 B**, `.text` **121,296,128 B** (`0Harmony.dll` and the optional deps dropped; 7 surviving extra modules). Manifest adds `illink.descriptors`/`substitutions`/`extraLibraryTrim`, `inputFilter.extraAssemblies.roots`/`library`, `trimRoots[].root`.
- **Link + boot (stock GNU ld, stock `src/native`, no `stage_link.sh` change):** NRO **265,459,488 B** SHA-256 `629d52f2071584599c18d656c135bb60c0ca4f4914ce01394a7d432c7709797a`, ELF `.text` 132,030,608 B, `.mono_aot_method_tables` 1,213,908 B at `0x7dedcf0` ending `0x7f162c4` (957,756 B = 0.91 MiB below 128 MiB), `nm -u` 0, 81 module symbols, RomFS 83 files/49,258,519 B. NeXium 0.1.0 boot (`boot/nexium-trim-81.log`, 80 s): 82 Content opens, `presented=3600` at 60 Hz, 0 `[ERROR]` lines, no `ErrorLogs/`. Extra modules are registered (default launch `/Stardew Valley.dll` from the staged overlay `aot_config.ini`).
- **Bootstrap entry:** a second link with `default_assembly = /BakedMods.dll` (265,460,144 B SHA-256 `b0fe9b3e…`) runs `BakedModBootstrap.Main → SwitchHostBootstrap.Run → EmbeddedEntry.Run → SCore..ctor` on the trimmed AOT with no AOT/TypeLoad/MissingMethod error, then hits a Debug CoreLib assert `PathInternal.IsDirectorySeparator(fullPath[0])` in `Directory.CreateDirectory` from `SCore.VerifyPath` (`sdmc:` path handling — bootstrap/host task, independent of trimming).
- **LLD evaluation (Lead follow-up):** `stardewmapi-nx-toolchain:20260219-rel3` has no `ld.lld` (Debian 12, devkitA64 GCC 15.2/binutils 2.45); a temp derived image with `apt-get install lld` gives LLD 14.0.6. Unmodified LLD also fails CALL26 because LLD inserts thunks only for `SHF_EXECINSTR` output sections and mono's CALL26 relocations sit in `.data.rel.ro`. With a scratch native-dir copy that (a) drops GNU-only libnx `switch.specs` flags, (b) adds `tls PT_TLS FLAGS(6)` + `.tdata`/`.tbss` `:data :tls`, (c) drops `(READONLY)` and (d) places the AOT `.data.rel.ro*` inputs inside executable `.text` (thunks apply), LLD 14 links the **full 105-module extras set**: ELF 557,353,240 B, `.text` 162,220,504 B, 0 strong undefined (1,846 `nm -u` lines: 12 weak + 1,836 local hidden UND), 105 module symbols, NRO **325,190,424 B** SHA-256 `e0bc1a85…`. Boot fails in NeXium 0.1.0's NRO loader (`Failed to write NRO data: Unmapped { va: 0x10FD38000, len: 0x38E8318 }`) because `nexium-kernel/src/boot.rs` `BootConfig::new` hard-codes `code_size: 256 * 1024 * 1024` and the NRO file is 325 MB; a NeXium build with code_size ≥ ~326 MiB (or the trimmed set) is needed. Mono LLVM AOT is unavailable: SDK rel-3 has no LLVM files and `mono-aot-cross --aot=llvm` reports `--aot=llvm requires a runtime compiled with llvm support.`
- **Remaining:** launcher/bootstrap `sdmc:` path handling (`SCore.VerifyPath` → `Directory.CreateDirectory` Debug assert) and overlay `aot_config.ini` default assembly; CALL26 margin is 0.91 MiB with the current default trampoline pools (additional default pools cost ~4.4 MB vs `ntrampolines=65536` only); trimmed Newtonsoft features (DataSet/DataTable, XDocument, `dynamic`) are stubbed. Scratch for this follow-up: `C:\Users\DreadLord\AppData\Local\Temp\opencode\mod-link\` (`work/`, `work-full/`, `native-lld*/`, `logs/`, `boot/`, `exp/`). Repository changes: `scripts/stage_aot.sh`, `scripts/stage_bake.sh`, `scripts/aot-trim/*`, `scripts/README.md`, `docs/research/mods-link-budget.md`, `docs/research/mod-bake-stage.md`.