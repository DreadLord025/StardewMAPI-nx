# ContentPatcher enablement track: CP 2.9.0 + one tiny CP pack through prepare → bake → AOT → link → NSP (2026-12-23)

Branch `work/cp-track` (base `main` @ a8031f5). Host: Windows (Git Bash + .NET 11 SDK); toolchain builds in
Docker image `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`. Switch hardware not used (user unavailable).
Scratch workdir (outside the repo): `build-final/cptrack/work`; mod set `build-final/cptrack/mods-root`;
logs `build-final/logs/cpt_*.log`; stage wrapper scripts `build-final/cptrack/{host_stage,docker_stage,run_stage}.sh`;
outputs `build-final/cptrack/out`.

Related: [`bigpack-analysis.md`](bigpack-analysis.md) (CP is the highest-value unlock: 56 of 69 content packs need
ContentPatcher, 18 need CP alone), [`bigpack-stress-test.md`](bigpack-stress-test.md) (bake at scale),
[`mod-content-images.md`](mod-content-images.md) (managed PNG decoder for `ModContentManager`),
[`call26-mitigation.md`](call26-mitigation.md), [`mods-link-budget.md`](mods-link-budget.md),
[`aot-runtime-hazards.md`](aot-runtime-hazards.md).

## 0. TL;DR

- **Pipeline: no blockers hit, no code changes needed.** The current `main` pipeline (prepare → content-readers →
  patch → bake → AOT → link → NSP) builds ContentPatcher 2.9.0 + a CP-only content pack
  (`[CP] Ilucie's Legendary Fish` 2.0.1) cleanly: bake 0 errors/0 warnings, 0 Harmony patches/dynamic Harmony calls,
  `ContentPatcher.dll` publicized and baked as `ContentPatcher.ModEntry`; AOT 87 modules (86 + `aot-instances`) in
  19.8 min, AOT `.text` 65.1 MB, CALL26 ok (~55 MiB headroom); link NRO 153,052,304 B (CALL26 colocated headroom
  ~116 MiB); NSP `build-final/cptrack/out/StardewMAPI-nx-1.00-cp.nsp` 709,199,064 B, 3 NCAs verified. The only repo
  change on `work/cp-track` is this document.
- **AOT-archaeology good news for CP's reflection:** `--aot=full` compiled CP's reflective generics in reference-type
  shared form (`_T_REF_` symbols for `ApplyPatchesToAsset<T>`, `GetConstructorForDictionary<TKey,TValue>`,
  `GetConstructorForList<T>`, §4.1), and all SMAPI/Newtonsoft members CP reads by reflection survive
  `--extra-library-trim` ILLink (§4.2). Static evidence only — hardware run required.
- **Runtime is the remaining risk, and it is all about CP's own reflection under no-JIT**, not our pipeline:
  1. `PatchManager.OnAssetRequested` resolves the private generic `ApplyPatchesToAsset<T>` with
     `GetMethod(...).MakeGenericMethod(e.DataType).Invoke(...)` on **every asset request CP patches**. `T` is the
     game's content-load type (`Dictionary<string,ObjectData>`, `Texture2D`, …), so the generic instantiations are
     data-driven. Whether Mono LLVM full-AOT's reference-type generic sharing serves these `MakeGenericMethod`
     calls is only provable at runtime (AOT object symbols are checked in §4.1; hardware test in §9).
  2. `EditData.KeyValueEditorFactory` does the same for `GetConstructorForDictionary<TKey,TValue>` /
     `GetConstructorForList<T>` — hit by our pack's 6 `EditData` patches on typed 1.6 data
     (`Data/Objects`, `Data/Locations`, `Data/SpecialOrders`, `Data/Fish`, `Data/FishPondData`, `Data/AquariumFish`).
  3. `EditDataPatch.Edit` uses `Activator.CreateInstance(Type)` and `MemberInfoExtensions.GetValue/SetValue` to
     instantiate/edit game data model entries (e.g. new `ObjectData` in `Data/Objects`).
  4. `TokenParser` reads private field `Newtonsoft.Json.Linq.JProperty._name` in its static ctor (throws if
     missing) and injects token proxies with `FieldInfo.SetValue` — hit by our pack's `{{i18n:...}}` tokens inside
     JSON entries. **Verified in the ILLink-trimmed `Newtonsoft.Json.dll` that `JProperty._name` survives** (§4.2).
  5. `EditDataPatch.CreateJsonSerializer` reads private `SCore.Toolkit` via reflection. **Verified in the
     ILLink-trimmed `StardewModdingAPI.dll`/`SMAPI.Toolkit.dll` that the field and `ModToolkit.JsonHelper` /
     `JsonHelper.GetSerializer` survive** (§4.2).
  6. `IModContentHelper.Load<T>` through CP's generic load path (`LoadPatch.Load`) and the patched SMAPI
     `ModContentManager.LoadRawImageData` → managed PNG decoder (the NPCMapLocations path, already hardware-tested).
- First hardware run must confirm CP logs `Loaded`, content pack recognised, `ContentPatcher` logs patches, and the
  fish/objects appear; see the checklist in §8.

## 1. Mod set used

`build-final/cptrack/mods-root` (2 mods, 24 files, 784,625 B; 60,126 B of content-pack data):

| Folder | UniqueID / Version | Files | Role |
|---|---|---|---|
| `ContentPatcher` | `Pathoschild.ContentPatcher` 2.9.0 (manifest `MinimumApiVersion` 4.1.10) | `ContentPatcher.dll` 723,968 B, `manifest.json`, `config.json` | framework (1 assembly mod, internal `ModEntry`) |
| `[CP] Ilucie's Legendary Fish` | `ilucie.legendaryfish` 2.0.1, `ContentPackFor: Pathoschild.ContentPatcher`, no dependencies | `content.json` (8 changes), 6 `data/*.json`, 10 `assets/*.png` (3–3.3 KB each), 3 `i18n/*.json` | CP-only content pack, 60,126 B |

Why this pack: it is the smallest CP-only pack in the big pack (no dependencies at all) that still exercises the
full CP feature set on a tiny footprint: `Load` with `{{TargetWithoutPath}}` (10 PNG targets: 5 `Mods/ilucie.*`
fish sprites + 5 `Aquarium*` sprites), `Include` of 6 data files producing 9 `EditData` patches on typed 1.6 data
(`Data/Objects`, `Data/Locations` ×5, `Data/SpecialOrders`, `Data/Fish`, `Data/FishPondData`, `Data/AquariumFish`),
and `{{i18n:...}}` tokens inside `Objects.json`/`SpecialOrders.json`. It does **not** use `ModConvention`,
conditions/tokens beyond `TargetWithoutPath`/`i18n`, maps, or `EditImage`.
`NPCMapLocations` was left out on purpose (already hardware-proven; keeps AOT small).

Analyzer on the source `ContentPatcher.dll` (`stardewmapi-nx-analyzer analyze`, report in
`build-final/cptrack/cp-analyze.{json,md}`): **Amber, 0 errors / 5 warnings / 18 info**. Warnings:
`USES_CONTENT_PATCHER`, `USES_PYTK`, `USES_SPACECORE` (all three are string/type-name false positives from CP's own
integration code), `REFLECTION_CREATE_DELEGATE` (1: `ModConvention.ConventionWrapper.TryWrapMethod`),
`REFLECTION_MAKE_GENERIC` (4: `PatchManager.OnAssetRequested`, `KeyValueEditorFactory.TryGetConstructorWithoutCache`
×2 (`GetConstructorForDictionary`/`GetConstructorForList`), `Commands.ExportCommand.LoadAsset`). 0 Harmony patches,
0 dynamic Harmony calls, 0 Reflection.Emit, 0 P/Invoke. Info: 18 `API_PROXY_REQUEST` (CP's own optional integration
interfaces: Automate, BetterGameMenu, BetterSprinklers(+Plus), BushBloomMod, CustomBush, CustomFarmingRedux,
ExtraMachineConfig, GMCM, IconicFramework, LineSprinklers, PFM, Profiler, SimpleSprinkler, SpaceCore, StardewAccess,
TrainStation, SMAPI's own GMCM) + `INFO_FILE_IO`.

## 2. Pipeline results and timings

| Stage | Result | Time |
|---|---|---|
| prepare (`--version 1.00-cp --allow-missing-overlay --clean`) | OK. Content 3,561 files / 561,626,710 B; 243 managed game DLLs + 4 runtime/config; 2 mod manifests (1 assembly, 1 content pack); overlay warn expected | 23.0 s |
| content-readers (`--compile`) | OK. 333 reader strings (323 registered, 10 pre-registered, 0 unmapped); 332 type names; `ContentReaders.dll` 178,688 B `4002a415…` | 6.7 s |
| patch (`--monogame-dll … --content-readers … --content-root --json-saves --save-timing --switch-osk --fps-profile --clean`) | OK `rc=0`. 1 mod assembly; GamePatcher 17 passes applied / 1 skipped (`disable-newtonsoft-dynamic-delegates`, runs in bake); Mod Patcher: 0 patches, 0 dynamic calls; SaveSerialization generated from 19 assemblies (game + CP): 282 types / 7,781 members, 0 errors, 785 warnings, `SaveSerialization.dll` 1,552,896 B `e3a79667…`; NativeStubs 2,963 stubs / 11 libs (`pinvoke_stubs.c` 454,174 B); 245 managed DLLs installed | 39.3 s |
| bake (`--clean`, `--publicize-entry-types` is passed by `stage_bake.sh` by default) | OK `rc=0`. 2 mods (1 assembly + 1 content pack), 2 entry types resolved (`Pathoschild.ContentPatcher -> ContentPatcher.ModEntry`; `ilucie.legendaryfish -> content pack`); patch plan 0 entries; baking 0 errors / **0 warnings**; `BakedMods.dll` 45,568 B; 18 API proxies (18 requests) emitted in `GeneratedApiProxies.g.cs` (77 KB); Newtonsoft patch applied+verified (708,096 B `84608be2…`); SMAPI `use-managed-mod-content-images` applied+verified (934,400 B `5c0a312c…`); **aot-inputs 14 files / 3,837,800 B** (full mode; 0Harmony not added — no mod references it); `ContentPatcher.dll` publicized in place 723,968 → 623,104 B (`47eca87f…`, see §3) | 152.8 s |
| AOT (docker, `--extra-assemblies-dir …/aot-inputs --extra-library-trim --llvm --aot-dedup`) | OK `rc=0`. 86 roots+extras → 86 trimmed DLLs + `aot-instances` = 87 modules (LLVM, 174 objects); 159,347/160,163 methods; AOT `.text` 65,057,112 B (CP 1,712,348 B); CALL26 estimate ok (headroom ~55 MiB) | 1190.7 s (19.8 min; AOT 1071.8 s, dedup pool 391.6 s, ILLink 23.8 s) |
| link (docker, `--version 1.00-cp --clean`) | OK `rc=0`. NRO 153,052,304 B `eec4cbec…`; ELF `.text` 76,911,952 B; CALL26 colocated, 174,707 entries, max displacement 12,574,372 B, 0 veneers, headroom 121,643,356 B (~116 MiB) ok | 191.1 s |
| NSP (docker, `--version 1.00-cp --keys … --user-content glyph-overlay`) | OK `rc=0`. `out/StardewMAPI-nx-1.00-cp.nsp` 709,199,064 B `5fe36731…`; 3 NCAs verified by hactool; RomFS 3,691 files / 658,454,481 B incl. mod data 23 files / 60,657 B at `romfs:/Mods` | 528.6 s (build 513 s, hacbrewpack 319 s) |

Host stages ran on `work/main` binaries built from the worktree (`dotnet build StardewMAPI-nx.sln -c Release`, 26 s);
`native/monogame-compat/out/MonoGame.Framework.dll` and the SMAPI no-JIT build were taken from the main repo
(same commit lineage). The Docker AOT started only after the other agent's `lz4test` link/NSP containers exited
(heavy builds serial).

## 3. Bake details

- `aot-inputs` (14 files, full mode): `BakedMods.dll` 45,568; `ContentPatcher.dll` 623,104 (mod-entry root);
  SMAPI core `StardewModdingAPI.dll` 934,400 (patched), `SMAPI.Toolkit.dll` 157,184,
  `SMAPI.Toolkit.CoreInterfaces.dll` 13,824, `Newtonsoft.Json.dll` 708,096 (patched); SMAPI optional deps
  `Mono.Cecil.dll` 361,472, `Mono.Cecil.Pdb.dll` 90,112, `Pathoschild.Http.Client.dll` 59,904, `TMXTile.dll` 52,224,
  `Markdig.dll` 481,280, `System.Net.Http.Formatting.dll` 189,360, `Newtonsoft.Json.Bson.dll` 97,720;
  `StardewMAPI.Nx.ModContent.dll` 23,552. 0Harmony facade absent (CP has no Harmony references).
- `baked-catalog.json`: 2 mods, host directories `/switch/StardewMAPI-nx/Mods/ContentPatcher` and
  `/switch/StardewMAPI-nx/Mods/[CP] Ilucie's Legendary Fish`; `BakedModCatalog.g.cs` references
  `typeof(global::ContentPatcher.ModEntry)` for CP and `ModType: null` for the content pack.
- `ContentPatcher.ModEntry` is `internal` in the shipped DLL; `stage_bake.sh` passes `--publicize-entry-types`
  (already the default on `main`), `EntryTypeResolver.PublicizeIfNeeded` rewrites `prepare/mods/ContentPatcher/ContentPatcher.dll`
  in place making the entry type public. Size 723,968 → 623,104 B: the rewrite drops the embedded portable PDB debug
  directory (~100 KB, `.pdb`/`MPDB` strings present in the original only); IL unchanged. `baked-catalog.json`
  `hash` is the pre-publicization hash (`dc855def…`), `bake.json` entry SHA-256 is the rewritten file (`47eca87f…`).
- API proxies: all 18 are CP's own optional integration interfaces discovered by the `GetApi<T>` scanner in
  `Pathoschild.Stardew.Common.Integrations.BaseIntegration.GetValidatedApi` (generic wrappers). None is requested by
  the content pack; with those mods absent SMAPI's `GetApi<T>` returns `null` / the integration reports "not
  installed" as on desktop. The generated proxies exist only so those calls do not need runtime interface discovery.
- Content pack under `prepare/mods/[CP] Ilucie's Legendary Fish/` has no DLLs; `stage_nsp.sh` embeds its 20 non-DLL
  files (plus CP's `manifest.json` + `config.json`) at `romfs:/Mods/` (22 files) and the launcher mirrors
  `romfs:/Mods` → `sdmc:/switch/StardewMAPI-nx/Mods/` at startup, which is where SMAPI/CP read manifests, `content.json`,
  `data/*.json`, `assets/*.png` and `i18n/*.json` from (the catalog's `DirectoryPath` is the SD path).

## 4. AOT

AOT ran inside `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` (mono-nx SDK 10.0.16 + LLVM 19, `.NET 10` BCL) with
`--extra-assemblies-dir /workdir/build/bake/aot-inputs --extra-library-trim --llvm --aot-dedup`; log
`build-final/logs/cpt_aot.log`; manifest `work/build/aot/aot-manifest.json`. **Result: `rc=0`, 6,508 s wall (1190.7 s).**

| Metric | Value |
|---|---|
| Input roots / filter | 29 game roots selected from 245 scanned (63 non-managed, 165 runtime skipped, 2 default-excluded: `CPExtBmFont.dll`, `SkiaSharp.dll`); 14 extra roots (0 duplicate); `--extra-library-trim` `-a` roots = `BakedMods.dll`, `ContentPatcher.dll`; 12 reference libraries trimmed by reachability (`StardewModdingAPI`, `SMAPI.Toolkit`, `SMAPI.Toolkit.CoreInterfaces`, `Newtonsoft.Json`, `TMXTile`, `StardewMAPI.Nx.ModContent`, `Mono.Cecil`, `Mono.Cecil.Pdb`, `Pathoschild.Http.Client`, `Markdig`, `System.Net.Http.Formatting`, `Newtonsoft.Json.Bson`); 0Harmony absent |
| ILLink | 86 DLLs produced in 23.8 s (warnings 249: IL2075=90, IL2026=77, IL2060=14, IL2067=14, IL2070=13, IL2072=12, IL2057=11, IL2090=5, IL2080=3, IL2091=3, IL2046=2, IL2055/2059/2062/2077/2100=1; no trim errors) |
| AOT modules | **86 DLL modules + `aot-instances` = 87 main objects + 87 LLVM sidecars** (0 failed; 0 digit-name fallback) |
| Methods | 159,347 compiled / 160,163 (816 skipped): per-module 109,291/110,078 (787 skipped) + dedup pool 50,056/50,085 (29 skipped, 56,316 added) |
| Module .text | **65,057,112 B**: game+BCL modules 50,929,700 B + extras 4,109,708 B + dedup container 14,127,412 B (main 683,896 + LLVM 13,443,516) |
| Largest extra modules | `ContentPatcher.dll` **1,712,348 B** .text (4,021/4,026 methods, 20.8 s), `StardewModdingAPI.dll` 1,249,316 B (3,186/3,187, 14.7 s), `Newtonsoft.Json.dll` 910,856 B (2,803, 11.5 s), `BakedMods.dll` 70,124 B (223) |
| AOT time | 1,071,765 ms (~17.9 min): per-module compiles incl. `Stardew Valley.dll` and CoreLib; **dedup pool 391,562 ms**; ILLink 23.8 s; total stage wall 1190.7 s (~19.8 min) |
| Trimmed input size | 18,911,744 B (86 files) staged to RomFS; MVID/SHA-256 validation 86/86 matched, 0 missing |
| Objects | 89,059,152 B main + 211,217,416 B LLVM sidecars |
| CALL26 budget (estimate) | AOT .text 65,057,112 B, estimated ELF .text 75,657,112 B + method tables 717,061 B, estimated headroom **57,843,555 B (~55.2 MiB)** of 134,217,728 B, `status ok` |

Scale note: the trimmed import closure is still 86 modules for a 2-mod set (the game roots pull the same SMAPI/BCL
closure as the `lz4test` 1-mod build, 85 modules, which took 855–2,823 s depending on host load); CP adds only
1.7 MB .text over that baseline. Big-pack (137 mods) would add ~60 mod DLLs, mostly small .text, still inside the
co-located CALL26 table (no 128 MiB window limit).

### 4.1 Hazard #1/#2 under AOT: `MakeGenericMethod` targets are emitted as `_T_REF_` shared code

`--aot=full` compiled the open generic reflection targets in **both** reference-type gshared (`_T_REF_`) and
valuetype gsharedvt (`_GSHAREDVT`) forms inside `obj/ContentPatcher.o` / `obj/ContentPatcher-llvm.o` (their exported
method symbols appear in the LLVM sidecar's `info_*` table):

- `ContentPatcher_Framework_PatchManager_ApplyPatchesToAsset_T_REF_StardewModdingAPI_Events_AssetRequestedEventArgs_ContentPatcher_Framework_Patches_LoadPatch___ContentPatcher_Framework_Patches_IPatch__`
  (+ `_T_GSHAREDVT_` variant; nested `<>c__25_1<T>` / `<>c__DisplayClass25_0<T>` closures likewise `_T_REF_`)
- `ContentPatcher_Framework_Patches_EditData_KeyValueEditorFactory_GetConstructorForDictionary_TKey_REF_TValue_REF`
  and `..._GetConstructorForList_TValue_REF` (+ `_GSHAREDVT` variants and their `<>c__3_2` / `<>c__4_1` closures)

All game content types CP passes to `MakeGenericMethod` are reference types (`Dictionary<string,ObjectData>`,
`Dictionary<string,GameLocationData>`, `Texture2D`, …), so Mono's runtime `MakeGenericMethod` should map them onto
the compiled `_T_REF_` AOT code via rgctx (no JIT needed). This is static evidence that hazard #1/#2 is **likely to
work**; it is not a runtime proof (no Switch hardware/NeMo): the hardware test in §9 is still required. The AOT
also keeps the `GetMethod("ApplyPatchesToAsset", ...)` lookup valid because `ContentPatcher.dll` is a root (all
methods kept, see §4.2/§7.2).

### 4.2 ILLink-trimmed members reached by CP reflection (checked on `work/build/aot/trimmed/`)

See table in §7.2: `JProperty._name`, `SCore.Toolkit`, `SCore.get_Instance`, `ModToolkit.get_JsonHelper`,
`JsonHelper.GetSerializer` and all CP reflection targets are present after trimming.

## 5. Link

`stage_link.sh --workdir /workdir --version 1.00-cp --clean` in the toolchain image with the launcher env
(`MGRUNTIME_LIB_DIR=/inputs/mgruntime`, `MGRUNTIME_INCLUDE_DIR=/inputs/mgruntime/include`,
`VULKAN_LIB_DIR=/inputs/turbo/lib`, `VULKAN_HEADERS_DIR=/inputs/vulkan-headers`, `DEFAULT_ASSEMBLY=/BakedMods.dll`,
`LAUNCHER_LOG=sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log`,
`EXTRA_SOURCES=/inputs/turbo/stubs/switch_elf_stubs.c`; the patch-stage `pinvoke_stubs.c` is auto-added).
Log `build-final/logs/cpt_link.log`. **Result: `rc=0`, 191.1 s (3.2 min).**

| Metric | Value |
|---|---|
| NRO | `work/build/link/StardewMAPI-nx.nro` **153,052,304 B**, sha256 `eec4cbec2436dba942898b44babf61d5c969e0d9e9e10154043c27d5078f4551` |
| ELF | 231,476,832 B; `.text` 76,911,952 B (vs AOT estimate 75,657,112 B) |
| CALL26 layout | `colocated`, method tables 698,828 B @ 14,815,672 (end 66,445,184), entries 174,707, max displacement 12,574,372 B, veneer targets 0, linker veneers 0, **headroom 121,643,356 B (~116 MiB)**, status ok |
| RomFS | 86 trimmed DLLs + `aot_config.ini` + `icudt77l.dat` (31,895,376 B) |

## 6. NSP

`stage_nsp.sh --workdir /workdir --out-dir /nsp-out --version 1.00-cp --keys /keys/prod.keys --user-content
/nsp-input/user-content-0` (glyph overlay `build-final/glyph-overlay` mounted read-only; `hacbrewpack` v3.05 copied
to `work/toolchain/hacbrewpack`; no `--lz4-xnb`). Log `build-final/logs/cpt_nsp.log`. **Result: `rc=0`, 528.6 s (8.8 min).**

| Metric | Value |
|---|---|
| NSP | `build-final/cptrack/out/StardewMAPI-nx-1.00-cp.nsp` **709,199,064 B**, sha256 `5fe367315db9c0c2771f2b4ff7394d1f59ba1657a9e39bd58d5d92d34ff0f688` (+ `nsp-manifest.json`) |
| Validation | PFS0 ok; hactool verified all 3 NCAs (program 708,995,072 B, control 199,680 B, meta 4,096 B) |
| Title ID / version | `0100535444570000` / `1.00-cp`; unsigned homebrew NSP (needs ES/FS signature patches as before) |
| RomFS | 3,691 files / 658,454,481 B: link RomFS (86 DLLs + `aot_config.ini` + `icudt77l.dat`) + Content 3,561 files / 607,470,439 B (with glyph overlay) + `smapi-internal` 19 files / 113,480 B + **mod data 23 files / 60,657 B** under `romfs:/Mods` (CP `manifest.json` + `config.json`; pack `manifest.json`, `content.json`, `data/*` ×6, `assets/*` ×10, `i18n/*` ×3) |
| Timings | build 513 s (hacbrewpack 319 s); stage wall 528.6 s |

The launcher mirrors `romfs:/Mods` → `sdmc:/switch/StardewMAPI-nx/Mods` and `romfs:/smapi-internal` →
`sdmc:/switch/StardewMAPI-nx/smapi-internal` on startup; those SD copies are where SMAPI/CP read the content pack
from. The NSP is ready for the hardware run in §9 (not installed/tested here: no Switch available).

## 7. Static AOT-audit of ContentPatcher 2.9.0 runtime

Tooling: `build-final/cptrack/audit` (Cecil call-site scan, `cp-reflection-audit.txt`), `build-final/cptrack/dump`
(IL dumps in `build-final/cptrack/cp-il-*.txt`), `build-final/cptrack/check` (member presence in the ILLink-trimmed
DLLs), plus the analyzer report. Line numbers are IL offsets in CP 2.9.0.

### 7.1 Reflection / dynamic-generic sites that can run in our scenario

| # | Site | Mechanism | When it runs | AOT risk | Evidence / status |
|---|---|---|---|---|---|
| 1 | `PatchManager.OnAssetRequested` | `typeof(PatchManager).GetMethod("ApplyPatchesToAsset", NonPublic|Instance)` → `MakeGenericMethod(e.DataType)` → `MethodBase.Invoke` | Every `AssetRequested` event where CP has load/EditData patches (each patched asset load) | **High**: `T` = `IAssetInfo.DataType` = the game's `Load<T>` type (`Dictionary<string,ObjectData>`, `Texture2D`, …). AOT has no static `ApplyPatchesToAsset<T>` instantiation; relies on Mono reference-type generic sharing for an uninstantiated generic method | IL `cp-il-OnAssetRequested.txt` (12 lines), analyzer `REFLECTION_MAKE_GENERIC`; `_T_REF_` AOT symbol present (§4.1) |
| 2 | `EditData.KeyValueEditorFactory.TryGetConstructorWithoutCache` | `GetMethod("GetConstructorForDictionary"|"GetConstructorForList", NonPublic|Instance)` → `MakeGenericMethod(keyType,valueType)` → `Invoke` (cached in `CachedConstructors`) | First `EditData` on a typed `Dictionary<K,V>` / `List<T>` asset | **High**: key/value types are runtime data-model types (`<string,ObjectData>`, `<string,GameLocationData>`, `<string,SpecialOrderData>`, …) — hit by all 6 includes of our pack | IL `cp-il-misc1.txt`, `cp-il-misc3.txt`; analyzer `REFLECTION_MAKE_GENERIC` ×2; `_TKey_REF_TValue_REF` / `_TValue_REF` AOT symbols present (§4.1) |
| 3 | `EditDataPatch.Edit<T>` | `Activator.CreateInstance(Type)` for new dictionary/list entries; `Sickhead.Engine.Util.MemberInfoExtensions.GetValue/SetValue` (`ModelKeyValueEditor`) | Adding entries to typed data (`Data/Objects` new fish keys) | Medium: reflection activation/field-set on game model types; game assemblies are ILLink roots and fully AOT-compiled, and `Activator.CreateInstance` for a public parameterless ctor is supported by Mono AOT | IL `cp-il-misc4.txt`; our pack adds new `Data/Objects` keys |
| 4 | `TokenParser..cctor` | `typeof(JProperty).GetField("_name", NonPublic|Instance)`; throws `InvalidOperationException("Failed to initialize token parser: required field 'JProperty._name' not found")` if missing | First use of `TokenParser` (any content pack token parse; our pack has `{{TargetWithoutPath}}` + `{{i18n:…}}`) | Medium (trimming): Newtonsoft.Json is library-trimmed by `--extra-library-trim` | **Verified**: `JProperty::_name : String (private)` present in trimmed `Newtonsoft.Json.dll` (269 types) — §4.2 |
| 5 | `TokenParser.TryInjectJsonProxyFields` / `TryInjectJsonProxyField` | `FieldInfo.SetValue` into CP's `TokenizableProxy` fields (`key`/`value`) via cached `FieldInfo` | Parsing JSON values that contain tokens (our `Objects.json`/`SpecialOrders.json` `{{i18n:…}}`) | Low: CP is a root (not trimmed); proxy types are CP's own; `SetValue` on string fields is supported | IL `cp-il-jsonproxy.txt` |
| 6 | `EditDataPatch.CreateJsonSerializer` (static ctor) | `typeof(SCore).GetField("Toolkit", NonPublic|Instance)` → `GetValue` → cast `ModToolkit` → `JsonHelper.GetSerializer()`; throws `"Can't access SMAPI's toolkit instance."` if null | Static init of `EditDataPatch` (any EditData patch) | Medium (trimming): StardewModdingAPI/SMAPI.Toolkit are library-trimmed | **Verified**: `SCore::Toolkit : ModToolkit (private)`, `SCore::get_Instance`, `ModToolkit::get_JsonHelper`, `JsonHelper::GetSerializer` present in trimmed DLLs — §4.2 |
| 7 | `LoadPatch.Load<T>` / `EditImagePatch.LoadSourceImage` | `IContentPack.ModContent.Load<T>(string)` (interface generic call) and `<IRawTextureData>` | `Load` patches (`assets/*.png` in our pack) | Medium: generic virtual/interface dispatch over ref types through SMAPI's `ModContentManager`; the `.png` path is patched to the managed decoder (hardware-proven with NPCMapLocations) | IL `cp-il-load.txt`; `mod-content-images.md` |
| 8 | `ModEntry.Entry` (PyTK check) | `typeof(Constants).GetProperty("ExecutionPath")` only when `Platonymous.Toolkit` < 1.24 is installed | Not run (PyTK absent) | None in this set | IL `cp-il-misc1.txt` |
| 9 | `ConventionWrapper.TryCreate/TryWrapMethod` | `Type.GetMethods()` + `Delegate.CreateDelegate(type, obj, name)` + `helper.Reflection.GetField/SetValue` | Only when a mod calls `IContentPatcherAPI.RegisterValueProviderByConvention` (creates `ConventionValueProvider`) and a pack uses that token | None in this set: no other mod, our pack does not use `ModConvention` | `ConventionValueProvider::.ctor` called only from `ContentPatcherAPI.RegisterValueProviderByConvention`; analyzer `REFLECTION_CREATE_DELEGATE` ×1 |
| 10 | `Commands` (`ExportCommand.LoadAsset`, `DumpCommand`, `ReloadCommand`, `SummaryCommand`), `DebugOverlay`, `ItemRepository.TryLoad` | console-command / debug-overlay code (`MakeGenericMethod`, `Activator.CreateInstance<T>`, `IReflectionHelper`) | Only on `patch …` console commands or debug overlay toggle | None at normal runtime | analyzer + audit |

Not present in CP: `System.Reflection.Emit` (`DynamicMethod`/`ILGenerator`/`AssemblyBuilder`), P/Invoke, Harmony
attributes/dynamic Harmony calls, `Expression.Compile`, `Marshal.GetFunctionPointerForDelegate`, `unsafe` pointers.

### 7.2 SMAPI / Newtonsoft members CP reaches by reflection (trimmed-DLL check)

`stage_aot.sh --extra-library-trim` ILLink-trims `scripts/aot-trim/mod-extras-library.txt` (SMAPI core, SMAPI.Toolkit,
Newtonsoft.Json, ModContent, optional deps); `BakedMods.dll` + `ContentPatcher.dll` stay roots; game roots are
full roots. Checked with `build-final/cptrack/check` on `work/build/aot/trimmed/*.dll` (just after ILLink):

| DLL | Member | Present | Consumer |
|---|---|---|---|
| `Newtonsoft.Json.dll` (269 types) | `Newtonsoft.Json.Linq.JProperty::_name : String (private)` | yes | `TokenParser..cctor` |
| `Newtonsoft.Json.dll` | `JProperty::_content`, `get_Name`, `get_Value`, `set_Value`, `JProperty..ctor` | yes | token parser, JSON proxy injection |
| `StardewModdingAPI.dll` (407 types) | `SCore::Toolkit : ModToolkit (private)` | yes | `EditDataPatch.CreateJsonSerializer` |
| `StardewModdingAPI.dll` | `SCore::get_Instance`, `SCore::<Instance>k__BackingField` | yes | same |
| `SMAPI.Toolkit.dll` (49 types) | `ModToolkit::get_JsonHelper`, `JsonHelper::GetSerializer`, `JsonHelper::Deserialize/Serialize/ReadJsonFileIfExists`, settings ctor | yes | same + mod config / content.json parsing |
| `ContentPatcher.dll` (trimmed root, 585 types) | `PatchManager::ApplyPatchesToAsset`, `PatchManager::OnAssetRequested`, `KeyValueEditorFactory::GetConstructorForDictionary`, `GetConstructorForList`, `TokenParser::.cctor`, `EditDataPatch::CreateJsonSerializer`, `ModEntry::Entry` | yes | all CP reflection targets kept (root) |

## 8. Expected runtime flow (what to watch in the launcher/SMAPI log)

1. Launcher mirrors `romfs:/Mods` → `sdmc:/switch/StardewMAPI-nx/Mods/` (`ContentPatcher/{manifest.json,config.json}`,
   `[CP] Ilucie's Legendary Fish/{manifest.json,content.json,data/*,assets/*,i18n/*}`) and `romfs:/smapi-internal`.
2. `BakedModBootstrap.Main` → `SwitchHostBootstrap.Run` → `EmbeddedEntry.Run(host, catalog)`; SMAPI reads the 2 baked
   manifests (no folder scan, no `Assembly.Load`), creates the `ContentPack` object for `ilucie.legendaryfish` from
   the catalog path (SMAPI `SCore.TryLoadMod`: `mod.IsContentPack` branch), and instantiates
   `ContentPatcher.ModEntry` via `Activator.CreateInstance(typeof(ModEntry))`.
3. CP `Entry`: `ReadConfig<ModConfig>()` (creates `config.json` defaults if missing), registers `UpdateTicked` +
   `LocaleChanged`; later hooks `GameLaunched`/`SaveLoaded`/`AssetRequested` etc.
4. First update tick/load stage: CP `Initialize` → `GetContentPacks()` (`ContentPacks.GetOwned()` →
   `ModRegistry.GetAll(assemblyMods:false).Where(p => p.IsContentPack && mod.HasId(p.Manifest.ContentPackFor.UniqueID))`)
   finds Ilucie; CP reads `content.json` via `IContentPack.ReadJsonFile`/`IContentPack.ModContent.Load<string>` (Newtonsoft),
   parses `Format` 2.0.0, includes the 6 `data/*.json` files, builds 10 `Load` patches (Texture2D) and 9 `EditData` patches
   (`Data/Objects`, `Data/Locations`, `Data/SpecialOrders`, `Data/Fish`, `Data/FishPondData`, `Data/AquariumFish`).
   Expected CP log: `Content Patcher 2.9.0 loaded`, per-pack `Loaded content pack …` with patch counts, no
   `InvalidOperationException: Failed to initialize token parser` / `Can't access SMAPI's toolkit instance`.
5. Game loads `Data/Objects` (`Dictionary<string,ObjectData>`), `Data/Locations`, `Data/Fish`, `Data/AquariumFish`, …:
   `GameContentManager.LoadExact<T>` → `IAssetInfo{DataType=typeof(T)}` → `AssetRequested` → CP `OnAssetRequested` →
   `MakeGenericMethod(e.DataType)` → `ApplyPatchesToAsset<T>` → `e.Edit(...)` → SMAPI `ApplyEditorsCore` →
   `EditDataPatch.Edit` → `KeyValueEditorFactory` (`MakeGenericMethod` for `Dictionary<string,ObjectData>` …) →
   `Activator.CreateInstance(typeof(ObjectData))` + `MemberInfoExtensions.SetValue`; then `{{i18n:…}}` token values
   from `i18n/default.json`; SMAPI log lines `Content Patcher edited Data/Objects (for the '…' content pack).`
6. Fish sprite loads `Mods/ilucie.legendaryfish/DaughterOfCrimsonfish` (Texture2D): CP `Load` patch → `e.LoadFrom`
   → `LoadPatch.Load<T>` → `IContentPack.ModContent.Load<Texture2D>("assets/DaughterOfCrimsonfish.png")` → patched
   `ModContentManager.LoadRawImageData` → managed PNG decoder. Aquarium sprites `AquariumDaughterOfCrimsonfish` etc.
   are loaded as extra assets with no game reference; the 5 fish objects (from `Data/Objects` + `Data/Fish` +
   `Data/FishPondData` + `Data/SpecialOrders` + `Data/Locations` conditions) should appear in the collections menu /
   be catchable depending on where Locations.json adds them.
7. On save load, CP recomputes tokens; no save fields are added by CP (`SaveSerialization` scan included CP.dll; CP
   stores nothing in the save besides standard mod data), so a new/loaded save should save normally.

## 9. Hardware test checklist

1. Install `build-final/cptrack/out/StardewMAPI-nx-1.00-cp.nsp` (DBI MTP → `5: SD Card install`; SYS patches as usual).
   Boot to title, load a new/existing farm save (existing final2 save format is compatible).
2. Launcher/SMAPI log (`sdmc:/switch/StardewMAPI-nx/logs/launcher/…`, `SMAPI-latest`):
   - `[SMAPI] Using baked mod catalog (2 entries).`; `Content Patcher` and `Ilucie's Legendary Fish Family` listed
     under `[SMAPI] Loading mods…` (the content pack line has `[content pack]`); `Mods loaded and ready!` if debug
     logging is on; **no** `Failed: …`, no `ExecutionEngineException` / `Attempting to JIT compile method`, no
     `InvalidOperationException` from `TokenParser` or `CreateJsonSerializer`.
   - CP lines: `Content Patcher loaded content pack … (8 changes)` (5 Load entries expand to 10 targets, 9 EditData),
     `Patched …`/`edited Data/Objects` lines (SMAPI logs `Content Patcher edited Data/Objects (for the 'Ilucie's
     Legendary Fish Family' content pack)`), and **no** `Mod crashed when editing asset`.
3. Verify in game: `Data/Objects` entries exist (debug `patch summary`/`patch export Data/Objects` console command if
   input available; or use CJB-style check not available — simplest: collections/fish menu or catching). At minimum the
   log must show 9 successful CP edits and 10 asset loads with no errors, and startup time/memory must stay near the
   final2 baseline (single small pack: +1 content pack, negligible heap).
4. Confirm the 5 new fish sprites render (aquarium/special order) and `Data/SpecialOrders` shows the Qi challenge
   entry (the pack's SpecialOrders.json adds a `legendaryfish_QiChallenge`).
5. Save + reload the same day, quit and reload; confirm no CP errors on locale/asset invalidation and save stays valid.
6. If step 2 fails with `ExecutionEngineException`/`Attempting to JIT compile method` or a crash in
   `PatchManager.OnAssetRequested` / `KeyValueEditorFactory`, the blocker is CP's `MakeGenericMethod` under no-JIT
   (see §10).

## 10. Blockers / remaining work (ranked)

1. **CP reflection-generated generics under Mono full AOT (hardware unknown).** `ApplyPatchesToAsset<T>`,
   `GetConstructorForDictionary<TKey,TValue>`, `GetConstructorForList<T>` are instantiated via
   `MakeGenericMethod` with runtime game types. They are always reference types, so Mono's reference-type generic
   sharing (`rgctx`) may serve them if LLVM full AOT emits shared code for the open generic methods; this must be
   confirmed on hardware (log check above) or by a targeted AOT experiment. If it fails, options (in order of
   preference):
   - (a) bake-time CP patch (GamePatcher pass or post-publicize Cecil pass in Baking) that replaces the reflective
     dispatch with a closed set of statically referenced instantiations — for `ApplyPatchesToAsset<T>`, instantiate
     for the game's `Load<T>` types collected by content-readers/analyzer; for `KeyValueEditorFactory`, instantiate
     `GetConstructorForDictionary<string, TValue>`/`GetConstructorForList<TValue>` for the game-data model types.
     The set must be derived per pack of actual CP targets; a static helper `.cctor` that touches each
     `ApplyPatchesToAsset<Dictionary<string,ObjectData>>` keeps the AOT method tables populated.
   - (b) an AOT-side "generic instance" root file (a generated C# method in BakedMods that references the required
     instantiations) — requires knowing the T set at bake time (bake already has CP's content.json? no, content packs
     are runtime data; a fixed superset of Stardew 1.6 data types could be generated from `Stardew Valley.dll` +
     `StardewValley.GameData.dll`).
   - (c) per-pack static analysis in Baking to derive the types CP will ask for and inject roots.
2. **Content pack `ContentPackFor` → `GetOwned()` flow, `AssetRequested` edit pipeline and `ModContent.Load<T>`
   through CP generics** have never run on Switch hardware (previous hardware tests only loaded NPCMapLocations, which
   does one `LoadFrom` of a PNG through static generics). Verify per §9.
3. **Memory/load impact of 56 real CP packs** (2,350 changes, 11k PNGs) is unmeasured; this track only proves the
   plumbing with one 60 KB pack. Next: add a medium pack (e.g. `[CP] Animated Fish` 91 changes + SpaceCore dependency
   — needs SpaceCore, not in this set; or `[CP] PC's Tilesheets` 3 Load/EditData, 476 KB) and measure load time/heap.
4. **`{{i18n:...}}` token injection** uses `FieldInfo.SetValue` on CP proxy fields (works for roots); locale switch
   (ru/de) re-evaluates tokens from `i18n/*.json` — include a locale switch in hardware test if time allows.
5. Canvas of non-CP-only packs: 18 packs need CP alone and are the immediate target once §9 passes; the other 38
   CP packs additionally need SpaceCore (18), Custom Companions, MEEP, Item Extensions, BETAS, East Scarp, RSV, etc.
   Frameworks are separate tracks (see `bigpack-analysis.md` §6/§7).

## 11. Artifacts & commands

- Build scripts: `build-final/cptrack/host_stage.sh {prepare|cr|patch|bake}`, `build-final/cptrack/docker_stage.sh {aot|link|nsp}`,
  `build-final/cptrack/run_stage.sh <name> <cmd…>` (timing wrapper → `build-final/logs/cpt_<name>.log`).
- Logs: `build-final/logs/cpt_{prepare,cr,patch,bake,aot,link,nsp}.log`.
- Audit helpers/results: `build-final/cptrack/{cp-analyze.json,cp-analyze.md,cp-reflection-audit.txt,cp-il-*.txt}`;
  tools `build-final/cptrack/{audit,dump,check}`.
- Outputs: `build-final/cptrack/work/build/{prepare,content-readers,patch,save-serialization,bake,aot,link,nsp}`;
  `build-final/cptrack/out/StardewMAPI-nx-1.00-cp.nsp` (+ `nsp-manifest.json`).

Key commands (Git Bash; `$REPO` = worktree, `$BASE` = `build-final`):

```bash
# host stages
bash scripts/stage_prepare.sh --game-dir "C:/Program Files (x86)/Steam/steamapps/common/Stardew Valley" \
  --mods-dir "$BASE/cptrack/mods-root" --workdir "$BASE/cptrack/work" --version 1.00-cp --clean --allow-missing-overlay
dotnet src/StardewMAPI.Nx.ContentReaders/Cli/bin/Release/net11.0/stardewmapi-nx-content-readers.dll generate \
  --game-dir "<Steam SV>" --monogame-dll "$MAIN/native/monogame-compat/out/MonoGame.Framework.dll" \
  --output "$BASE/cptrack/work/build/content-readers" --compile
bash scripts/stage_patch.sh --workdir "$BASE/cptrack/work" --monogame-dll "$MAIN/native/monogame-compat/out/MonoGame.Framework.dll" \
  --content-readers "$BASE/cptrack/work/build/content-readers/ContentReaders.dll" --content-root --json-saves \
  --save-timing --switch-osk --fps-profile --clean
bash scripts/stage_bake.sh --workdir "$BASE/cptrack/work" --smapi-dir "$MAIN/external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release" \
  --harmony-dll "$MAIN/external/Switch-Smapi/upstream/SMAPI/src/0Harmony/bin/Release/0Harmony.dll" \
  --mod-content-images "$REPO/src/StardewMAPI.Nx.ModContent/bin/Release/net8.0/StardewMAPI.Nx.ModContent.dll" --clean
# docker stages (mounts: worktree→/repo:ro, cptrack/work→/workdir, inputs→/inputs:ro; link env: MGRUNTIME_LIB_DIR=/inputs/mgruntime,
# MGRUNTIME_INCLUDE_DIR=/inputs/mgruntime/include, VULKAN_LIB_DIR=/inputs/turbo/lib, VULKAN_HEADERS_DIR=/inputs/vulkan-headers,
# DEFAULT_ASSEMBLY=/BakedMods.dll, LAUNCHER_LOG=..., EXTRA_SOURCES=/inputs/turbo/stubs/switch_elf_stubs.c)
docker run --rm --platform linux/amd64 ... stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 \
  /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir --extra-assemblies-dir /workdir/build/bake/aot-inputs \
  --extra-library-trim --llvm --aot-dedup
docker run --rm ... /bin/bash /repo/scripts/stage_link.sh --workdir /workdir --version 1.00-cp --clean
docker run --rm ... /bin/bash /repo/scripts/stage_nsp.sh --workdir /workdir --out-dir /nsp-out --version 1.00-cp \
  --keys /keys/prod.keys --user-content /nsp-input/user-content-0
```

## Hardware verification (Switch V2, 2026-12-23)

NSP `StardewMAPI-nx-1.00-cp.nsp` (709,199,064 B, sha256 `5fe36731…`) was installed and
run on hardware: logs `build-final/hw-logs5/launcher/launcher-20261223-125031.log` and
`build-final/hw-logs5/smapi/SMAPI-latest.txt`. User created a new save (the large vanilla
farm was intentionally not loaded with CP), played for several in-game days, saved,
returned to title and loaded; no crash, stable 60 fps (`fps-profile` avg ≈16.65 ms).

SMAPI log evidence:

- `Using baked mod catalog (2 entries).`
- `Content Patcher 2.9.0 by Pathoschild` loaded; `Ilucie's Legendary Fish Family 2.0.1`
  loaded as a content pack (`for Content Patcher`); `Found mod-provided API
  (ContentPatcher.Framework.ContentPatcherAPI).`
- CP edited `Data/Objects`, `Data/Locations`, `Data/Fish`, `Data/SpecialOrders` (logged
  when the game requests them; `FishPondData`/`AquariumFish` remain lazy). Asset
  invalidation/propagation lines (`Invalidated 1 asset names (Data/Objects)`, etc.)
  confirm the `AssetRequested` → CP → `EditData` pipeline runs under AOT.
- `SaveGame.Save() completed without exceptions.`; `Context: loaded save 'fpf_457699834',
  starting spring 1 Y1, locale set to ru-RU`; no JIT/ExecutionEngine/CP exceptions in the
  launcher log.
- After `Disconnected: ClosedGame` there is `SMAPI: exception during shutdown:
  NullReferenceException` — this is pre-existing and identical in the LZ4 build without
  CP (`launcher-20261223-124247.log`); the process then exits cleanly (`managed Main
  returned`, `Terminating application`). It happens only after the game window has
  already closed.

What remains untested on hardware: the remaining CP content (fish pond / aquarium data
edits when those UIs are first opened), a large saved farm with CP, and scaling to a
full ContentPatcher pack set (56 CP packs in the 137-mod pack).
