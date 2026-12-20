# Vanilla Stardew Valley NRO bring-up v3: compat MonoGame DLL + HOME + Content — GameRunner boots, XNB reflection load works, first failure is AOT trampoline exhaustion; after raising it, GPU OOM at texture upload

**Status (2026-12-20): the compat-DLL NRO links with the current repo scripts/`src/native` only (225,442,684 B, 0 undefined symbols, 71 AOT modules) and boots in NeXium 0.1.0 far past `GameRunner..ctor`: NVK/SDL init, XACT banks (460 MB `Wave Bank.xwb`), `ContentHashes.json` and the XNB content loads all work through the reflection reader path (`AddTypeCreator` not needed yet) — but the default AOT set aborts after 8 Data XNBs with `Ran out of trampolines of type 0 in 'romfs:/System.Private.CoreLib.dll' (limit 4096)` (`MONO_AOT_TRAMP_SPECIFIC`, `g_error`→abort). A diagnostic re-AOT with `ntrampolines=65536` passes that wall, loads all `Data/*` + `LooseSprites`/`Maps`/`TileSheets`/`Characters/Farmer` textures, and then dies on `Characters/Farmer/pants.xnb` texture upload: `vmaCreateBuffer` returns `0xfffffffe` (`VK_ERROR_OUT_OF_DEVICE_MEMORY`) in `MGVK_BufferCreate` (`MGG_Vulkan.cpp:1226`), the unchecked NULL allocation crashes `MGG_Texture_SetData` in `VmaAllocator_T::Map` (null-deref at 0x4c) with follow-on SGen/heap corruption. Both failures reproduce independently of the `ad616ac` buffer-sync `libmgruntime.a` (same result with the v2 baseline `81c091c0…`).**

No game files were copied into the repository, no SD card / MTP path was touched, no commit/push was made, and `src/*`, `scripts/*`, `native/mgruntime` were only read/copied. The only repository change is this file. All scratch work is under `C:\Users\DreadLord\AppData\Local\Temp\opencode\bringup-v3\`.

---

## 1. Compat-DLL NRO (built, verified)

### 1.1 Inputs copied to temp at start

| Input | Bytes | SHA-256 |
| --- | ---: | --- |
| `native/mgruntime/out/libmgruntime.a` (current build, commit `ad616ac`; build tree has `vmaFlushAllocation` in `MGG_Texture_SetData` etc.) | 10,348,718 | `da307a49c3e83ff84b27c913524b83d4119c41701cac78139d9212ce5d1b19d4` |
| `native/mgruntime/out/libSDL2.a` | 9,493,806 | `b2e6f37eb60037dfbdd7705b080e22a80aeadb8d84782cf32bde87db8fc271a2` |
| `native/mgruntime/out/libFAudio.a` | 1,771,018 | `5ce9607cc69140e201fea22332c5c2e637a9cb698a08920c3b5822165804e88b` |
| `vanilla-e2e/inputs/turbo/lib/libvulkan.a` (turbo-switch-vulkan NVK) | 123,225,474 | `0490c8780d04253e03c2af5cc14465680f60d9e2fab00ccbba3cbb2a92fc75a8` |
| `vanilla-e2e/inputs/turbo/stubs/switch_elf_stubs.c` | 1,156 | `b3f8860a949b5e311720b9591f06d8f051abe06c668cf06dc791e8dd5ca69d5f` |
| `bringup-v2/inputs/vulkan-headers/include/` (Vulkan-Headers 1.3.296) | 44 files | — |
| `bringup-v2/inputs/cli/{gamepatcher,patcher,native-stubs}/` | — | Release CLIs from `vanilla-e2e` inputs |
| v2 baseline `libmgruntime.a` (only for the run5 isolation check) | 10,344,758 | `81c091c0c1daad8436e1a762f96c032750fe1dd9d193563e9310cfee84993877` |
| `native/monogame-compat/out/MonoGame.Framework.dll` (compat) | 766,976 | `497b6c590c80095e09ed6a0af2b947822b5c597761889f5abc09dcee695e5d4d` |

Repo HEAD during the run was `54a76a0` + `ad616ac` + `7145db6` (other agents committed the compat DLL, link/HOME work, and the mgruntime VMA-flush work while this task ran). `stage_patch.sh` was re-run fresh against `native/monogame-compat/out/MonoGame.Framework.dll`; everything else was read-only.

### 1.2 Patch stage (fresh, compat DLL)

```powershell
bash scripts/stage_patch.sh --workdir "C:/Users/DreadLord/AppData/Local/Temp/opencode/bringup-v3/work" \
  --gamepatcher-dll ".../inputs/cli/gamepatcher/StardewMAPI.Nx.GamePatcher.Cli.dll" \
  --patcher-dll ".../inputs/cli/patcher/StardewMAPI.Nx.Patcher.Cli.dll" \
  --nativestubs-dll ".../inputs/cli/native-stubs/stardewmapi-nx-native-stubs.dll" \
  --monogame-dll "C:/Users/DreadLord/Downloads/Nintendo/StardewMAPI-nx/native/monogame-compat/out/MonoGame.Framework.dll" --clean
```

Exit 0 (`logs/stage_patch.log`): `patch.json` schema `stardewmapi-nx.patch/2`, `monogame.mode = "replaced"`, `game-patch-report.json` `passesApplied 9 / skipped 1 / unsupported 0` (Newtonsoft companion absent), native stubs 2,963 stubs / 11 libraries. Outputs:
- `patch/game/managed/Stardew Valley.dll` 5,390,848 B `98340d0fe587dd1c45f9bd4d0d6378c9293f3b5709a63dec8454616a22335a6e`
- `patch/game/managed/MonoGame.Framework.dll` 766,976 B `497b6c59…5d4d`
- `patch/native-stubs/pinvoke_stubs.c` 454,174 B `a892757ae201fdc21a29b39336af7d11d3082d01e6b30ed5e08e692527c61d79`

All three match the retained compat AOT workdir (`mg-compat/aot-work/build/{aot/inputs,patch/native-stubs}`) byte-for-byte, so its AOT set was reused unchanged instead of a second 130 s AOT:

- `mg-compat/aot-work/build/aot/aot-manifest.json` (copied to `bringup-v3/work/build/aot`, SHA-256 `635d36210e0b79a9402702226c6644fa84d3a64d074295d9b91a33ca22c3db10`): `inputs[MonoGame.Framework.dll].rawSha256 = 497b6c59…`, `inputs[Stardew Valley.dll].rawSha256 = 98340d0f…`; 71 modules, 231,833 / 232,629 compiled (796 skipped); `Stardew Valley.dll` **46,265 / 46,288 (skipped 23)**, `MonoGame.Framework.dll` 12,237 / 12,315 (skipped 78); 0 `Unable to compile method` / `Could not load signature` / `Could not resolve` lines in `logs/Stardew_Valley.log`; 71/71 RomFS MVID + SHA-256 matched.

### 1.3 Link (current repo scripts + `src/native`, repo-only hooks)

```powershell
docker run --rm --platform linux/amd64 `
  -v "C:/Users/DreadLord/Downloads/Nintendo/StardewMAPI-nx:/repo:ro" `
  -v ".../bringup-v3/work:/workdir" -v ".../bringup-v3/inputs:/inputs:ro" `
  -e STARDEWMAPI_NX_WORKDIR=/workdir `
  -e MGRUNTIME_LIB_DIR=/inputs/mgruntime -e MGRUNTIME_INCLUDE_DIR=/inputs/mgruntime/include `
  -e VULKAN_LIB_DIR=/inputs/turbo/lib -e VULKAN_HEADERS_DIR=/inputs/vulkan-headers `
  -e "DEFAULT_ASSEMBLY=/Stardew Valley.dll" -e "LAUNCHER_LOG=sdmc:/stardew/logs/launcher.log" `
  -e "EXTRA_SOURCES=/inputs/turbo/stubs/switch_elf_stubs.c" `
  stardewmapi-nx-toolchain:20260219-rel3 `
  /bin/bash /repo/scripts/stage_link.sh --workdir /workdir --version 0.1.0-bringup-v3
```

Exit 0 (`logs/stage_link.log`). No `EXTRA_LDFLAGS`, no temp linker script/stubs: `stage_link.sh` auto-added `<patch>/native-stubs/pinvoke_stubs.c` (-I), the Makefile added `aot-method-tables.specs` and `stubs/bcl_native_stubs.c`.

| Artifact (`work/build/link/`) | Bytes | SHA-256 |
| --- | ---: | --- |
| `StardewMAPI-nx.nro` | **225,442,684** | **`f546c9b104407a066c1706d5b4604ccb83616ba46edbc214294f16937685a894`** |
| `StardewMAPI-nx.elf` | 360,193,696 | `bb9c0755180aa28bf00c902321db8f4bde0a5da191fd2c3e9490f9376a928e30` |
| `StardewMAPI-nx.map` | 17,521,938 | `f8af5417f3fe43cef5db94f33d84d4cbd332039db7a4b0d66298af1be895524a` |
| `build.log` | 19,184 | `f93c19fd26c7f9110b3df56510305773e0ed304a50a96378597590ac8da20695` |
| `link-manifest.json` | 1,602 | `stardewmapi-nx.link/1`, `aotObjects 71`, `romfsFiles 73`, `romfsBytes 47,371,956`, `nroMagicOffset 16` |

Verification (`logs/verify_link.log`, `logs/verify_sections.log`, host checks):
- NRO header bytes: `20 00 00 14 f0 00 00 00 48 4f 4d 45 42 52 45 57 4e 52 4f 30 …` → `HOMEBREW` at 0x8, `NRO0` at 0x10. NeXium loader: `NRO: magic=0x304f524e, version=0, size=178049024, file_offset=16`, `text=[0x80,0x665c080) ro=[0x665c000,0xa931000) data=[0xa931000,0xa9cd000)`, `romfs (47377220 bytes) at file offset 0xa9d1038`.
- `aarch64-none-elf-nm -u StardewMAPI-nx.elf` → **0** undefined symbols; **71** `mono_aot_module_*_info`; **105** weak (`W`) BCL stubs kept (`CryptoNative_SslCreate` 0xa7ae0, `NetSecurityNative_EnsureGssInitialized`, `eglGetProcAddress`, `gnu_get_libc_version`).
- `GameRunner..ctor` is real AOT code: `0000000000e271d0 t StardewValley_GameRunner__ctor` (plus `plt_…` at 0x2211678).
- Sections: `.text` 0x0 size **0x665b7f0** (107,346,928 B = 102.37 MiB); `.mono_aot_method_tables` 0x665e4f0 size 0xf4c74 (1,002,612 B, R-only) before `.rodata` 0x6753180 size 0x409e0a0 (67,755,680 B); `.data.rel.ro` 0xa931080 size 0x7bf68; `size`: text 177,406,087 / data 634,680 / bss 2,676,280. CALL26 headroom ≈ 26.87 MB (25.6 MiB).
- `build.log`: **0** warning/error lines (only the known `dlshim disabled…` `#pragma message` note, 2 lines).
- RomFS `aot_config.ini`: `default_assembly = /Stardew Valley.dll`, `file_io_redirect = sdmc:/stardew/logs/launcher.log`, `exit_process_on_end = true` (template, unchanged).

---

## 2. Content staging + optional effect overlay

Staged into the isolated NeXium data root `<bringup-v3>/nexium-data/sdmc/stardew/Content` from `C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Content` (read-only source): **3,561 files, 561,626,710 B**, tree diff 0. Pre-created `sdmc/stardew/{home/.local/share, home/.config, home/.cache, logs, tmp}` and `sdmc/switch/StardewMAPI-nx` (the launcher also `mkdir`s them). The game opened all content at `/stardew//Content/...` (i.e. `sdmc:/stardew/Content`) and `ContentHashes.json` at `/stardew/Content/ContentHashes.json` — **no content-path staging issue**.

Optional overlay (rebuilt quickly from the `xnb-effects-audit.md` §4.3 recipe, temp only):
- `dotnet <native/mgruntime/.cache/tools/mgfxc/.../mgfxc.dll> ShadowRemove.fx ShadowRemove.vk.mgfxo /Profile:Vulkan` → **1,275 B**, MGFX **v11, profile 80**, 0 cbuffers, 1 PS (`4d 47 46 58 0b 50 8e 09 9c fa …`). (Audit saw 1,345 B; the difference is the embedded debug/source string — same PS-only effect, not functional.)
- Wrapped as uncompressed XNB (platform `w`, v5, flags 0x01, reader `…EffectReader, MonoGame.Framework, Version=3.8.3.1, …`): **1,416 B**, MD5 `679B9853B423A1BFAE9725E59B65C887`, SHA-256 `bd427b0a…`; overlaid at `Content/Effects/ShadowRemoveMG3.8.0.xnb` and `ContentHashes.json` MD5 updated (`6B7EB462…` → `679B9853…`). **Not exercised at boot** (`CraneGame` is not constructed during the startup sequence reached).

---

## 3. NeXium 0.1.0 boots

Harness `scripts/boot_nexium_v3.ps1`: isolated `NEXIUM_DATA_ROOT=<bringup-v3>/nexium-data`, `NEXIUM_DIAG=lite`, `NEXIUM_LOG_LEVEL=debug`, keeps the staged Content, archives the previous `launcher.log`/`ErrorLogs`, deletes old `logs/nexium-*.log`, starts `C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe <nro>`, polls the newest emulator log + `launcher.log`, then kills the emulator; `%APPDATA%\NeXium\NRO\StardewMAPI-nx.nro` is removed before/after. All runs: no `nexium` processes left after the harness.

### 3.1 Run 1 — primary NRO (`f546c9b1…`, file-redirect config)

Boot timeline (`boot/nexium-run1.log`, 258,824 B; `boot/launcher-run1.log`):
- 03:46:08 `mono_jit_exec`; 03:46:12 Vulkan/NVK device up (`Selected GPU: NVIDIA Tegra X1 (GM20B) (NVK GM20B)`); 03:46:13–16 XACT banks + `ContentHashes.json`; 03:46:16.6–17.3 the first 8 Data XNBs; 03:46:17.303 `svcExitProcess - terminating process (x0=0x0 lr=0x10660bdbc)`; `Emulation complete: 15413000000 cycles, 4166 SVCs` (~13.6 s).
- **No `ExecutionEngineException`**, no `--- Unhandled exception ---`, **no `ErrorLogs/` directory created**, no `Debug.Fail`. `GameRunner..ctor` and `Game.Run()` execute.
- Symbolizing `lr=0x10660bdbc` (subtract NeXium's `0x100000000` base): `0x660bdbc = __libnx_exit + 0x1c` — the exit is a clean `exit()`/`abort()` through libnx, not an unhandled managed exception.

Content/XACT files opened before exit (24 `IFileSystem.OpenFile` lines; every `/stardew//Content/...` path resolved on `sdmc`):
`XACT/FarmerSounds.xgs`, `XACT/Wave Bank.xwb` (460 MB), `XACT/Wave Bank(1.4).xwb`, `XACT/Sound Bank.xsb`, `ContentHashes.json` (×2), then `Data/BigCraftables.xnb`, `Data/Objects.xnb`, `Data/Crops.xnb`, `Data/Characters.xnb`, `Data/Pants.xnb`, `Data/Shirts.xnb`, `Data/Tools.xnb`, `Data/Weapons.xnb`.

`boot/launcher-run1.log` is only **1,024 B** and stops mid-line (`Found 2 Vulkan instance exten`): `io_stdio_to_file` (`src/native/shared/io_util.c`) redirects stdout/stderr through `fwrite` onto a default-buffered `FILE*` (1 KiB), and the libnx exit path (`__libnx_exit`) does not flush it, so everything after the first full block (Vulkan init, content, any error text) was lost. That is why the first failure is invisible on the primary NRO.

### 3.2 Run 2 — same AOT + code, `svc_io_redirect` config (log capture only)

Temp-only overlay `work/build/prepare/overlay/romfs/aot_config.ini` replaces `file_io_redirect` with `svc_io_redirect = true` (same `DEFAULT_ASSEMBLY`, `exit_process_on_end = true`); relinked to `work/build/link-svc/StardewMAPI-nx.nro` (225,442,012 B, SHA-256 `b3951744c48d1d0bfc74f780aa4d1c8cc2c2164cbb9da3bb495cc94f3d076218`). Stdout/stderr then goes line-by-line to `svcOutputDebugString` in the NeXium log (`boot/nexium-run2-svc.log`, 261,541 B).

Exact last lines (`OutputDebugString:` entries after `mono_jit_exec`, 03:56:33–03:56:45):

```text
OutputDebugString: stardewmapi-nx: mono_jit_exec
OutputDebugString: Switch GameController mapping 000038f853776974636820436f6e7400: updated (0)
OutputDebugString: Found 15 Vulkan instance extensions.
... (NVK init) ...
OutputDebugString: Selected GPU: NVIDIA Tegra X1 (GM20B) (NVK GM20B)
OutputDebugString: Supported Vulkan API version: 1.4.354
OutputDebugString: [nvk] c186 per-part measurement and draw improvements: available (NVK_SWITCH_DRAW) (clock 19200000 Hz)
OutputDebugString: [nvk] set 4 by differences (port): available (NVK_SWITCH_DYN_UBO_DELTA)
OutputDebugString: [nvk] ZCULL: plane of 65504 bytes for depth 1280x720 (align 1024)
OutputDebugString: [nvk] ZCULL: plane of 65504 bytes for depth 1280x720 (align 1024)
OutputDebugString: [nvk] ZCULL: plane of 65504 bytes for depth 1280x720 (align 1024)
OutputDebugString: Ran out of trampolines of type 0 in 'romfs:/System.Private.CoreLib.dll' (limit 4096)
```

```
[03:56:45.522] [ INFO] [nexium_kernel::kernel::svc] svcExitProcess - terminating process (x0=0x0 lr=0x10660bdbc)
```

**Diagnosis (first remaining failure, default AOT flags): Mono AOT specific-trampoline table exhausted.**
- The message is `g_error()` in Mono's `mono/mini/aot-runtime.c`, function `get_numerous_trampoline()`:
  ```c
  if (amodule->trampoline_index [tramp_type] == amodule->info.num_trampolines [tramp_type]) {
      g_error ("Ran out of trampolines of type %d in '%s' (limit %d)%s\n",
               tramp_type, image ? image->name : MONO_ASSEMBLY_CORLIB_NAME,
               amodule->info.num_trampolines [tramp_type], MONOTOUCH_TRAMPOLINES_ERROR);
  }
  ```
  `g_error` → `abort()` → libnx `_exit` → `__libnx_exit` (matches `lr=__libnx_exit+0x1c`, and the message went into the unflushed file buffer in run 1, so the primary NRO's own log never shows it).
- Type 0 is `MONO_AOT_TRAMP_SPECIFIC = 0` (`mono/mini/aot-runtime.h`); all runtime-created specific trampolines (`mono_aot_create_specific_trampoline` → `get_numerous_trampoline (MONO_AOT_TRAMP_SPECIFIC, 2, …)`, i.e. `mono_create_jump_trampoline` / `mono_create_jit_trampoline` / delegate invoke trampolines) share one fixed pool in the CoreLib AOT image, default `ntrampolines=4096` (`mono-aot-cross` supports `ntrampolines=<value>` among `--aot=` options).
- What consumed 4,096 of them during the 4.4 s reflection-driven content load (03:46:16.4–17.3): the XNB reader path is the only dynamic activity. `ContentTypeReaderManager.LoadAssetReaders` (`MonoGame-3.8.6.1/MonoGame.Framework/Content/ContentTypeReaderManager.cs:138-243`) resolves each XNA/3.8.0.1641-qualified reader string with `PrepareType` → `Type.GetType` → `GetDefaultConstructor().Invoke(null)`, and `ReflectiveReader<T>` (`Content/ContentReaders/ReflectiveReader.cs:52-186`) builds `Action<object,object>`/`Func<object,object>`/`ReadElement` closures inside a generic class plus per-member `PropertyInfo.SetValue`/`FieldInfo.SetValue`/`ConstructorInfo.Invoke` calls. NeXium stack samples (`stuck-cpu` PCs, symbolized against the ELF) during the last second show exactly that path: `string_Equals`, `minipal_convert_utf8_to_utf16`, `ContentReader_ReadObject<__T_REF>`, `DictionaryReader<,>.Read`, `BinaryReader.InternalRead`, `mono_reflection_parse_type_checked`, `mono_metadata_generic_inst_hash`, `mono_custom_attrs_from_index_checked`, plus `Debug.Assert(bool,string,string)` (passing; Debug CoreLib assertions are active) — the abort happens in the 8th Data XNB (`Data/Weapons.xnb`, 03:46:17.288).
- Important positive result: **the reflection XNB reader activation itself worked** for every file loaded up to the abort — no `ContentLoadException`, no `Type.GetType` null, no `ExecutionEngineException`, no `ErrorLogs`. The audit's "0 pre-registered reader strings" risk materialized only as trampoline pressure, not as a load error.

### 3.3 Diagnostic run 3/4/5 — `ntrampolines=65536` (temp-only AOT variant)

To test the diagnosis and expose the next failure, the same patched managed set was re-AOT'd with `AOT_FLAGS=full,static,direct-icalls,direct-pinvoke,ntrampolines=65536` (`scripts/run_stage_aot_ntramp.ps1`, exit 0; `stage_aot.sh --workdir /workdir --aot-dir /workdir/build/aot-ntramp`; moved under `work-ntramp/build/aot` so the `*/aot/obj/*.o` linker-script pattern matches — a variant directory named `aot-ntramp/obj` does **not** match and fails with the CALL26 relocation truncation).

AOT result: 231,833 / 232,629 compiled (same 796 skips, `Stardew Valley.dll` 46,265/46,288), 71/71 RomFS MVID+SHA, objects 364,064,336 B (+7,618,560), AOT `.text` 98,317,600 B (+1,720,320), AOT 82.5 s, ILLink 12.3 s. Linked with the same repo-only hooks + the `svc_io_redirect` overlay → `work-ntramp/build/link/StardewMAPI-nx.nro`: **227,162,332 B, SHA-256 `f8d0492170d35ab6c6e93cedd9024766cb7988609e439d6dfd59b628cb5ef570`** (ELF 361,914,016 B, 0 undefined, 71 modules, `.text` 0x67ff7f0 = 109,050,864 B = 104.0 MiB, `.mono_aot_method_tables` 0xf4c74 before `.rodata`, 0 link warnings; NeXium loader `size=179769344`, romfs 47,376,548 B at 0xab75038).

Run 3 (`boot/nexium-run3-ntramp.log`, 353,732 B) passed the trampoline wall and went much further — every `Data/*` file and many textures loaded via the reflection path:
`Data/{BigCraftables, Objects, Crops, Characters, Pants, Shirts, Tools, Weapons, Achievements, Buildings, FarmAnimals, FloorsAndPaths, FruitTrees, Locations, LocationContexts, Pets, NPCGiftTastes, CraftingRecipes, CookingRecipes, JukeboxTracks}.xnb`, `LooseSprites/{Concessions, birds, daybg, nightbg, shadow, Cursors, Cursors2, Cursors_1_6, Giftbox, ControllerMaps}.xnb`, `LooseSprites/Lighting/*`, `Maps/{MenuTiles, MenuTilesUncolored, springobjects}.xnb`, `TileSheets/{animations, Objects_2, bobbers, crops, emotes, debris, Craftables, rain, BuffsIcons, weapons}.xnb`, `Characters/Farmer/{hairstyles, shirts}.xnb`, then `Characters/Farmer/pants.xnb` (79,734 B).

**Next failure (GPU out-of-memory on the `Characters/Farmer/pants.xnb` staging upload, 04:11:39.436):**

```text
[04:11:39.397] nvhost-as-gpu:AllocSpace pages=165 page_size=0x10000 ... size=0xa50000   (texture image allocation OK)
[04:11:39.436] [ERROR] [nexium_cpu::dynarmic] [null-deref] addr=0x4c size=1 val=0x0 pc=0x10622ac20 lr=0x10622ac30 sp=0x800ffee00 x0=0x403ec2d80 x1=0x0 x2=0x800ffee88 x3=0x0 x4=0x0 x5=0x0
[04:11:39.438] [ERROR] [nexium_cpu::dynarmic] [null-deref] addr=0x4c size=1 val=0x0 pc=0x106220664 lr=0x1062207ac sp=0x800ffeda0 x0=0x80 x1=0x0 x2=0x0 x3=0xa14000 x4=0x800ffedd8 x5=0x0
[04:11:39.438] [ERROR] [nexium_cpu::dynarmic] [null-deref] addr=0x4c size=1 val=0x0 pc=0x10622ac58 lr=0x10622ac64 sp=0x800ffee00 x0=0x403ec2d80 x1=0x0 x2=0x0 x3=0x0 x4=0x0 x5=0x0
[04:11:39.438] [ERROR] [nexium_runner::boot] [null-pc] PC entered null page (0x0) — likely null function pointer / corrupted vtable
[04:11:39.439] [ERROR] [nexium_runner::boot] [null-pc] handle=Some(257) lr=0x1040cb710 sp=0x800fff4d0 ... BLR X16 (target was null)
[04:11:39.439] [ INFO] [nexium_runner::boot] Emulation complete: 21958000000 cycles, 5895 SVCs
```

Symbolized (ntramp ELF, offsets after subtracting NeXium's `0x100000000` base):
- `0x622ac20` = `MGG_Texture_SetData+0x90` (`lr=0x622ac30`): return after `bl 0x6220320 <VmaAllocator_T::Map>`; faulting instruction in `Map` is `ldrb w6,[x1,#76]` = `[0 + 0x4c]` with `x1 = 0` → **`buffer.allocation == NULL`** (`x0=allocator=0x403ec2d80`, `x2=&dest`).
- `0x6220664` = `VmaAllocator_T::GetFlushOrInvalidateRange+0x34` ← `FlushOrInvalidateAllocation+0x2c` with the same NULL allocation (`x3=0xa14000` = `dataBytes`).
- `0x622ac58` = `MGG_Texture_SetData+0xc8` (`Unmap` on the NULL allocation).
- `0x40cb710` = `Dictionary<,>.TryInsert<__TKey_REF,__TValue_REF>+0x160` ← `Dictionary<,>.set_Item+0x40` — the null-pc is a downstream effect: NeXium's `cpu memory null policy: legacy continue (dynarmic)` skips the faulting reads, so `MGG_Texture_SetData` continues with an unwritten `dest` (`memcpy(dest, data, 0xa14000)`) and the heap/stack state is corrupted.

Run 4 (`work-ntramp/build/link-ntramp-flush`, NRO 227,162,332 B `915a93c3…`, linked with a temp `EXTRA_SOURCES` wrapper `scripts/diag_fprintf.c` that flushes after every `fprintf`) exposed the hidden VkResult:

```text
[04:26:43.924] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: Fatal : VkResult is fffffffe in /work/build/src/MonoGame-3.8.6.1/native/monogame/vulkan/MGG_Vulkan.cpp:1226
[04:26:43.926] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: * Assertion at /mono-nx/dotnet_runtime/src/mono/mono/sgen/sgen-alloc.c:409, condition `*p == NULL' not met
```

`0xfffffffe` = **-2 = `VK_ERROR_OUT_OF_DEVICE_MEMORY`**; `MGG_Vulkan.cpp:1226` is `VK_CHECK_RESULT(res)` inside `MGVK_BufferCreate` (the staging `vmaCreateBuffer(..., VMA_MEMORY_USAGE_CPU_ONLY, ...)`, line 1215–1226 of the build tree). Disassembly of `MGVK_BufferCreate.isra.0` confirms: `bl vmaCreateBuffer; cbnz w0, 0x622ab58` → `fprintf(stderr, "Fatal : VkResult is %x in %s:%d")` and return; the `assert(_vkr == VK_SUCCESS)` is compiled out (NDEBUG) and the `fprintf` has no newline while stderr is `_IOLBF`, so the message stays in the newlib buffer (invisible without the flush wrapper). `MGVK_BufferCreate` returns `void`; `MGG_Texture_SetData` (`MGG_Vulkan.cpp:5553-5582` in the build tree) does not check `buffer.allocation` and calls `vmaMapMemory(device->allocator, NULL, &dest)` three instructions later.

Run 5 isolation (`work-ntramp/build/link-ntramp-v2lib`, NRO 227,162,332 B `7126d07e…`, same AOT + diag fprintf + svc overlay, but linked against the **v2 baseline** `libmgruntime.a` `81c091c0…`, 10,344,758 B, which has no `vmaFlushAllocation` in `MGG_Texture_SetData`) reproduces the identical result:
`Fatal : VkResult is fffffffe in .../MGG_Vulkan.cpp:1226`, null-deref at `0x4c`, `* Assertion at .../sgen-alloc.c:409, condition '*p == NULL' not met`, 22.07B cycles. So the OOM is **not** caused by the `ad616ac` buffer-sync `libmgruntime.a`; it is a guest/GPU memory exhaustion (or NVK allocation-limit) issue plus missing error handling in `MGVK_BufferCreate`/`MGG_Texture_SetData`.

Memory accounting from run 3 (`boot/nexium-run3-ntramp.log`):
- `nvhost-as-gpu:AllocSpace` before the failure: 97 calls, of which 1 is a 65,536-page (4 GiB) GPU-VA reservation at 04:11:32.381; the other **96 allocations total 4,597 pages × 64 KiB = 287.3 MB, with 0 frees** (`nvmap:Alloc` 51, `MapBufferEx` 98). The last successful allocation is the `Characters/Farmer/pants.xnb` texture image (`pages=165`, `size=0xa50000` = 10,813,440 B) at 04:11:39.397; the very next ~10.3 MB staging `vmaCreateBuffer` returns `VK_ERROR_OUT_OF_DEVICE_MEMORY` with no nvmap/AllocSpace entry (fails before the nvdrv allocation).
- Register evidence: the upload's `dataBytes` is `0xa14000` = 10,559,488 B (fits a 2048×1289×4 RGBA sheet; `x3` at the flush call and `w26` in the disassembly).
- Guest memory split: `libnx heap: 0x400000000-0x430000000 (768 MB)`, `mono heap: 0x430000000-0x460000000 (768 MB)`. The managed heap already holds the XACT wave banks (`Wave Bank.xwb` 460 MB + `Wave Bank(1.4).xwb` 37 MB, loaded in-memory by MonoGame's `WaveBank`) plus all Data/GameData objects; the libnx heap backs the 287 MB of nvmap/GPU buffers plus SDL/FAudio/Mono native data. Exact heap occupancy per side was not instrumented; the ~300 MB GPU allocation total + 500 MB of managed audio makes guest-memory exhaustion the leading explanation, with an NVK/VMA allocation limit as the alternative.
- Follow-on `* Assertion at .../sgen-alloc.c:409, condition '*p == NULL' not met` is Mono SGen's fatal allocator/corruption assertion (the usual cause is heap corruption); here it follows the skipped null-derefs and the 10.5 MB `memcpy` into the unwritten `dest`. In run 3 (no fprintf wrapper) the same continuation ended earlier as a null-pc in `Dictionary<,>.TryInsert`.

---

## 4. Prioritized next steps

1. **Trampoline exhaustion (first failure; blocks the default pipeline).**
   - Raise the specific-trampoline pool in the AOT stage: add `ntrampolines=<N>` to `AOT_FLAGS` (e.g. `full,static,direct-icalls,direct-pinvoke,ntrampolines=16384` or `32768`; 65536 verified: +7.6 MB objects, +1.72 MB `.text`, NRO 227,162,332 B, 0 undefined, `.text` 104.0 MiB, ~24 MiB CALL26 headroom). This is a one-line pipeline config change (owner: `scripts/stage_aot.sh` consumers / pipeline) and unblocks the next content loads.
   - Reduce consumption structurally with the `xnb-effects-audit.md` plan: generate `ContentTypeReaderManager.AddTypeCreator(exactReaderString, () => new …Reader())` for the 333 distinct reader strings (removes `Type.GetType` + reflection-ctor), and revisit `ReflectiveReader<T>` (delegate/`PropertyInfo.SetValue` closures) — e.g. a generated direct reader or GamePatcher rewrite — so specific trampolines are not burned per GameData member. Also make sure the AOT workdir path ends in `/aot` (`aot-method-tables.ld` matches `*/aot/obj/*.o`; a path like `aot-ntramp/obj/` silently misses the section move and fails with CALL26 truncation).
2. **GPU/guest OOM at texture upload (second failure, after raising trampolines).**
   - Root-cause the `VK_ERROR_OUT_OF_DEVICE_MEMORY` at the ~10.3 MB staging buffer: instrument/measure guest heap usage (libnx 768 MB vs mono 768 MB) and the 287 MB of live nvmap/GPU allocations; check whether NeXium's nvdrv keeps freed nvmap buffers (0 frees logged) and whether NVK's heap/advertised budget caps the ~300 MB.
   - Likely fixes: (a) cut managed memory held by the XACT banks during bring-up (the 460 MB `Wave Bank.xwb` + 37 MB `Wave Bank(1.4).xwb` are loaded whole by MonoGame `WaveBank`; stream/replace or stage a reduced bank for bring-up), (b) free/reuse staging buffers promptly (`MGVK_WaitPendingTransfers` / pool staging allocations in `MGG_Texture_SetData`) and check `KHR` memory budget, (c) if the limit is the fixed 768+768 MB split, adjust the launcher heap split / NeXium memory config for testing, (d) verify with a smaller content subset to distinguish managed-heap pressure from GPU-heap pressure.
   - Harden mgruntime error handling (owner: `native/mgruntime`): make `MGVK_BufferCreate` return the `VkResult`/bool, check it in `MGG_Texture_SetData` (and `MGG_Texture_GetData`, buffer paths), abort cleanly/log to a flushed stderr (`\n` at end or `fflush`), and never call `vmaMapMemory`/`vmaUnmapMemory` with a NULL allocation.
3. **Diagnostics/observability.**
   - `src/native/shared/io_util.c`: `io_stdio_to_file` uses a default-buffered `FILE*` and the libnx `__libnx_exit` path does not flush it, losing the last partial 1 KiB block of `launcher.log` on every abort/exit (`managed Main returned`/`Terminating application` would also be lost on a clean exit). Use `setvbuf(file_log_handle, NULL, _IONBF, 0)` (or flush in `io_stdio_finish`/before `svcExitProcess`/in `fatal_error`). Workaround used here: temp `svc_io_redirect = true` overlay (full stdout/stderr in the NeXium log).
   - Keep `assert()` enabled (or add an explicit error path) around `VK_CHECK_RESULT` so a failed Vulkan allocation does not continue silently.
4. **Still ahead (not reached in this run).** `XmlSerializer` save generation / `NetrefTypes` generic instantiations / `Expression.Compile` (`System.Xml.Serialization` DLL had 0 compiled methods in the AOT manifest, so `BmFont.XmlSourceReader`/save serializers remain a later risk); the remaining 23 skipped `Stardew Valley.dll` methods (baseline, non-MonoGame); effect overlay verification in `CraneGame` (rebuilt XNB staged, needs a gameplay run); `OggStreamSoundEffect`; full-content boot past `Game1.LoadContent`; hardware validation.

---

## 5. Verification summary, evidence and cleanup

Commands run (all reproducible from the listed paths):
- `stage_patch.sh` (compat DLL, fresh) → exit 0; `patch.json` JSON valid; managed hashes/pinvoke_stubs.c match the retained compat AOT inputs.
- `stage_link.sh` (repo HEAD `7145db6`, repo mounted `/repo:ro`) → exit 0; NRO 225,442,684 B `f546c9b1…`; header `HOMEBREW`/`NRO0`; `nm -u` 0; 71 modules; 105 weak stubs; `GameRunner__ctor` at 0xe271d0; `.mono_aot_method_tables` 1,002,612 B before `.rodata`; `build.log` 0 warning/error lines; loader-line check in NeXium.
- Content copy: 3,561 files / 561,626,710 B, tree diff 0; overlay XNB 1,416 B (MGFX v11 profile 80), `ContentHashes.json` parses and entry updated.
- NeXium boots: run1 primary (13.6 s, `svcExitProcess x0=0x0`, no ErrorLogs); run2 svc-log variant (same AOT, captures `Ran out of trampolines of type 0 in 'romfs:/System.Private.CoreLib.dll' (limit 4096)`); run3 ntramp variant (all Data + texture sheets, null-deref at `MGG_Texture_SetData`/`VmaAllocator_T::Map`); run4 ntramp + temp fprintf-flush wrapper (`Fatal : VkResult is fffffffe … MGG_Vulkan.cpp:1226`, SGen assertion); run5 ntramp + v2 baseline `libmgruntime.a` (same `fffffffe` OOM → pre-existing, not the `ad616ac` patch).
- Cleanup verified: `Get-Process nexium` empty; `%APPDATA%\NeXium\NRO\StardewMAPI-nx.nro` absent; `docker ps` empty; no SD card / MTP access; `git status` shows only this new doc (other agents' commits already landed).

Scratch layout (`C:\Users\DreadLord\AppData\Local\Temp\opencode\bringup-v3\`): `inputs/` (mgruntime, mgruntime-v2, turbo, vulkan-headers, cli), `work/` (`prepare/` with managed set + svc-log overlay, `patch/` fresh compat patch, `aot/` retained compat AOT copy, `link/` primary NRO, `link-svc/`), `work-ntramp/` (`aot/` ntrampolines=65536 AOT, `link/`, `link-ntramp-flush/`, `link-ntramp-v2lib/`), `nexium-data/` (staged Content + isolated data root), `boot/` (emulator logs `nexium-run{1,2-svc,3-ntramp,4-ntramp-flush,5-ntramp-v2lib}.log`, `launcher-run1.log`), `effect/` (reconstructed `.fx`, `.mgfxo`, wrapper XNB, original XNB backup), `logs/` (all stage/link/verify logs), `scripts/` (harness, link scripts, `verify_link.sh`, `lookup_symbols*.sh`, `disasm_tex*.sh`, `diag_fprintf.c`).
