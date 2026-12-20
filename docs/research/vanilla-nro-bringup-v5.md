# Vanilla Stardew Valley bring-up v5: ContentReaders + DXT3 font atlases + 60 fps render loop in NeXium

**Status (2026-12-20).** The full vanilla pipeline now reaches the Stardew Valley title-screen render
loop in NeXium 0.1.0 — both with a memory-patched NeXium (1632+1632 MB heap, Dynarmic) and with the
**stock** NeXium 0.1.0 binary (1.5 GiB heap split 1024 MB libnx / 512 MB mono by `src/native/shared/heap.c`).
Pipeline: `stage_patch.sh --content-readers` (compat MonoGame 3.8.6.1 + 10 GamePatcher passes incl.
`register-baked-content-readers` + 2,963 native stubs) -> `stage_aot.sh` (15 roots, 72 trimmed/AOT
modules, 235,556/236,352 methods, `ntrampolines=65536` default) -> `stage_link.sh` ->
**`StardewMAPI-nx.nro` 229,931,816 B, SHA-256 `f4effed37e0c6dbdb3a3528647167054ad815913f2def21877150ce46f2c07d5`**
(version `0.1.0-bringup-v5`). Boot evidence: 13,200 frames presented at 60 Hz over 240 s (plus 3,000
frames in a 70 s injected-input run) with **0 error lines, 0 null-derefs, 0 assertions, no `ErrorLogs/`**;
NVK shader cache and `startup_preferences` (8,650 B) written; first frame captured (`present-0.bmp`,
1280x720, black). Two bugs were found and fixed along the way: (1) **all 23 SpriteFont XNBs embed Dxt3
textures** (the XNB scanner only counts primary Texture2D payloads), so `BakedTexture2DReader` now decodes
Dxt1/Dxt3/Dxt5 to `Color` (`BakedDxt`, byte-parity with MonoGame's `DxtUtil`); (2) a **stale NeXium
homebrew NRO copy** (`<homebrew_dir>/<name>.nro`) makes `romfsInit` serve the previous run's trimmed
DLLs, producing `Failed to load AOT module 'ContentReaders' ... doesn't match assembly`; the harness must
delete it before each boot.

---

## 1. Pipeline changes for v5

### 1.1 `BakedTexture2DReader`: DXT1/DXT3/DXT5 support (`src/StardewMAPI.Nx.ContentReaders`)

First v5 boot (old `ContentReaders.dll` b8fcf29d…) loaded through `Data/Weapons.xnb` (no trampoline abort:
the `AddTypeCreator` fast path works on device) and then aborted in `Characters/Farmer`-era content load:

```text
System.NotSupportedException: BakedTexture2DReader supports only SurfaceFormat.Color (the format used by
Stardew Valley content); the XNB requests Dxt3.
   at StardewMAPI.Nx.ContentReaders.Generated.BakedTexture2DReader.Read(ContentReader input, Texture2D existingInstance)
```

Root cause: the XNB scanner (`StardewMAPI.Nx.Xnb`) counts only the **primary** Texture2D payload (1,019
files, all `Color`); a `SpriteFont` XNB has `SpriteFontReader` as its primary reader and embeds its atlas
as a nested `Texture2D` object (`reader table [2] Texture2DReader`). A quick probe over
`Content/Fonts/*.xnb` decoded the font payloads: **23 SpriteFont XNBs (SmallFont*, SpriteFont1*,
tinyFont) embed `Dxt3` atlases** (e.g. `SmallFont.xnb` 256x260 level 1, `SpriteFont1.zh-CN.xnb`
2048x2236); only the four CJK shared-resource font files (`Chinese/Japanese/Korean/Russian.xnb`) start
with a null texture index.

Fix (generator `GeneratedSourceWriter.AppendBakedTexture2DReader` + `ContentReadersGenerator`):

* `BakedTexture2DReader` accepts `SurfaceFormat.Color`, `Dxt1`, `Dxt3`, `Dxt5`; any other format still
  throws a clear `NotSupportedException` (message lists the four supported formats).
* DXT levels are decoded to `SurfaceFormat.Color` (RGBA8) by a new generated `BakedDxt` helper
  (`DecompressDxt1/3/5`, `ConvertRgb565ToRgb888`) that mirrors MonoGame's internal `DxtUtil` (MonoGame
  Foundation, Ms-PL). The Switch Vulkan backend (NVK on Tegra) has no BC texture compression, so fonts are
  always decoded. `Texture2D` is created with `levelCount > 1` mipmaps as before and each level is
  `SetData(level, null, levelData, 0, levelData.Length)`.
* The generator warning now only fires for formats other than Color/Dxt1/Dxt3/Dxt5.
* Test `Generate_TextureFormats_ColorAndDxtAreSupported_OthersWarn` replaces the old Color-only test
  (Dxt1/3/5 produce no warning and emit `BakedDxt.DecompressDxt1/3/5`; `Bgra4444` warns).

Parity check (temp `dxtprobe`, x64): `BakedDxt.DecompressDxt1/3/5` vs MonoGame compat DLL's internal
`Microsoft.Xna.Framework.Graphics.DxtUtil.DecompressDxtN(byte[], int, int)` (invoked via reflection) on
random block data for sizes 4x4, 13x7, 256x260, 512x272, 1024x1108, 2048x2236, 3 trials each
(54 comparisons): **all byte-identical (`DXT PARITY RESULT: PASS`)**.

Regenerated `ContentReaders.dll` (CLI `generate --game-dir … --scan-report xnb-scan.json --monogame-dll
native/monogame-compat/out/MonoGame.Framework.dll --compile`): **176,640 B, SHA-256
`f5387c8f0810dea3ddad6168c7fe6a37c81fc912416d4e79f8ca2f599ba62022`** (0 warnings/0 errors); 333 reader
strings (323 registered, 10 pre-registered, 0 unmapped), 332 type names. `ContentReaders.Tests`: 64 pass.

### 1.2 `scripts/stage_patch.sh`: `--content-readers PATH`

New option / `STARDEWMAPI_NX_CONTENT_READERS` env:

* passes `--content-readers <path>` to `StardewMAPI.Nx.GamePatcher.Cli apply` (enables the
  `register-baked-content-readers` pass), and
* copies the DLL into `<patch>/game/managed/ContentReaders.dll` so `stage_aot.sh` picks it up as an
  ordinary game root (the auto-filter selects any managed non-runtime DLL in the managed dir).
* `patch.json` gains `contentReaders` (`mode`: `installed`/`skipped`, `source`, `installedSha256`,
  `installedBytes`) + a note; dry-run logs the action. `bash -n` clean; `scripts/README.md` updated.

Real run (`bringup-v5/work`, `--clean`, compat MonoGame DLL 766,976 B `497b6c59…`, ContentReaders.dll
`f5387c8f…`):

* `patch.json`: `schema stardewmapi-nx.patch/2`, `mode passthrough-no-mods`, `monogame.mode replaced`,
  `contentReaders.mode installed` (`f5387c8f…`, 176,640 B), `managedDllCount 244`.
* `game-patch-report.json`: `passesApplied 10 / skipped 1 / unsupported 0`; `Stardew Valley.dll`
  **5,390,848 B SHA-256 `013d50cf4318834922a71d75f3de3f41954fbe43ef615f6f8d423695aeb27592`** (MVID
  `aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf`, `verified=True`); `Game1::.ctor` 50 -> 51 instructions:
  `IL_005f call InstanceGame::.ctor()` -> `IL_0064 call ContentReaderRegistration::Register()`; assembly
  reference `ContentReaders, Version=0.1.0.0` added. Newtonsoft companion absent (skipped).
* native stubs: 2,963 stubs / 11 libraries, `pinvoke_stubs.c` 454,174 B
  `ae797433f6d91aa8d74242b57aa917e120225603bcdb6947a2b20bf899d406c3` (same size as v3; the scan set now
  also contains `ContentReaders.dll`, which has no P/Invokes).

### 1.3 `stage_aot.sh` + `stage_link.sh` (no script changes for v5)

`stage_aot.sh --workdir /workdir` (default flags, `ntrampolines=65536`):

| Item | Value |
| --- | ---: |
| Input filter | 244 scanned, **15 selected** (14 game + `ContentReaders.dll`), 63 non-managed, 165 runtime, 1 default-excluded |
| Trimmed / AOT modules | **72 / 72** (0 failed, MVID+SHA 72/72) |
| Methods | **235,556 / 236,352** (skipped 796) |
| `ContentReaders.dll` module | 3,723 / 3,723 methods, object 5,705,504 B, `.text` 1,475,392 B |
| `Stardew Valley.dll` module | 46,265 / 46,288, object 81,678,216 B, `.text` 24,997,800 B |
| `MonoGame.Framework.dll` module | 12,237 / 12,315 (skipped 78), object 16,080,272 B, `.text` 4,115,368 B |
| Objects / `.text` (AOT) | 369,770,096 B / 99,793,016 B |
| AOT time / ILLink | 93.5 s / 15.6 s |
| Manifest | `aotFlags full,static,direct-icalls,direct-pinvoke,ntrampolines=65536`; `SHA-256 3324cb68…7833` |

`stage_link.sh` (repo-only hooks, `MGRUNTIME_LIB_DIR`/`VULKAN_*` from the v3 inputs copy):

| Artifact | Bytes | SHA-256 |
| --- | ---: | --- |
| `StardewMAPI-nx.nro` | **229,931,816** | **`f4effed37e0c6dbdb3a3528647167054ad815913f2def21877150ce46f2c07d5`** |
| `StardewMAPI-nx.elf` | 366,015,904 | `13c527f0c6a21b07a74530105a619e21bb7f4f95cce0e6792a97b34a377e35bc` |
| `StardewMAPI-nx.map` | 17,523,173 | `eb81c12284466fdbfa7dff49afd43273b40af968c63289684aa1a0b2552fa5d0` |
| `link-manifest.json` | — | `aotObjects 72`, `romfsFiles 74`, `romfsBytes 47,547,927`, `nroMagicOffset 16` |

NRO layout check (`nro_inspect` style parse of the NRO): RomFS header at file offset `0xadee038`
(`fileDataOff 0x200`, `fileMetaOff 0x2d58980`); file table entry `ContentReaders.dll` data offset
`0x3000` (file `0xadf1238`) size 176,640, `#GUID` stream `48a696eb a3f2954b 82929dee 415bef4a` =
MVID `eb96a648-f2a3-4b95-8292-9dee415bef4a`; AOT module info `assembly_name "ContentReaders"`,
`assembly_guid "EB96A648-F2A3-4B95-8292-9DEE415BEF4A"` (match).

Note: ILLink rewrites the MVID of assemblies it modifies (`ContentReaders.dll` raw MVID
`09f01ee2-9918-4f48-bbe7-b9372e1c7741` -> trimmed `eb96a648-…`); AOT and RomFS both come from the same
trimmed file, so they agree. `ContentReaders.dll` trimmed size equals raw (176,640 B) with hash
`05ae5b1672f9db866596d906d6cd9b4a797d82e875fbbd0c33e5bb8c415e356a`.

---

## 2. NeXium boots

Harness: `bringup-v5/scripts/boot_v5.ps1` (patched binary, isolated `NEXIUM_DATA_ROOT` =
`bringup-v5/nexium-data` with the v3 536 MB `sdmc/stardew/Content` tree, `APPDATA=<root>/appdata`,
`NEXIUM_DIAG=lite`, `NEXIUM_LOG_LEVEL=debug`, `NEXIUM_CPU_BACKEND=dynarmic`, own PID only killed) and
`boot_stock_v5.ps1` (copied from v3: stock `C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe`,
deletes `%APPDATA%\NeXium\NRO\StardewMAPI-nx.nro` before/after). The patched binary is the
`nexium-mem` build (heap `0xCC000000`, `svcGetInfo(6)/(7)` like applications; `docs/research/nexium-memory.md`).

### 2.1 Run log summary

| Run | Binary / heap split | NRO | Outcome |
| --- | --- | --- | --- |
| run1 | patched, 2176+1088 MB (pre-final heap.c 2/3 split) | old `ContentReaders.dll` (b8fcf29d) | passed Data/* (no trampoline abort), then `NotSupportedException … requests Dxt3` -> DXT support added |
| run2 / 2b–2d | patched, 1632+1632 MB | new NRO `f4effed3…` | `Failed to load AOT module 'ContentReaders' … doesn't match assembly` (stale `<root>/NRO/StardewMAPI-nx.nro` from run1 served by guest `romfsInit`; diagnosed with temporary `MONO_LOG_MASK=aot,asm` in a diagnostic link) |
| **run3** | patched, **1632+1632 MB** | `f4effed3…` | **240 s: no error lines, `presented=300 … 13200` (60 Hz)**, no `ErrorLogs/`, `startup_preferences` 8,650 B, NVK shader cache written |
| run4-frames | patched, 1632+1632 MB | `f4effed3…` | 50 s: `presented=2100`; `present-0.bmp` 1280x720 (first guest-frame fallback present, black) |
| run5-input | patched, 1632+1632 MB, `NEXIUM_HID_INJECT` | `f4effed3…` | 70 s: `presented=3000`; injected A, A, B (200 ms each) + stick movements; 0 errors, no `ErrorLogs/` |
| stock-run1 | **stock 0.1.0**, 1536 MB heap -> **1024 libnx / 512 mono** | `f4effed3…` | 75 s: `presented=3600` (60 Hz), **0 error/exception lines**, no `ErrorLogs/` |

Timeline (run3): `mono_jit_init` 08:51:17.749 -> `mono_jit_exec` 08:51:18.106 -> SDL/Vulkan init
08:51:21.216 -> first presents around 08:51:31 -> `presented=300` at 08:51:36.774 -> steady 300 per 5 s.
Heap lines: `libnx heap: 0x400000000-0x466000000 (1632 MB)` / `mono heap: 0x466000000-0x4cc000000
(1632 MB)` (patched); `libnx heap: 0x400000000-0x440000000 (1024 MB)` / `mono heap:
0x440000000-0x460000000 (512 MB)` (stock).

Note: `aot_config.ini` copied from the v3 prepare overlay has `svc_io_redirect = true` (stdout/stderr ->
`svcOutputDebugString`) and no `file_io_redirect`, so **no `launcher.log` is created** and launcher
messages appear in the NeXium log (`enabled print to svc redirection`, `stardewmapi-nx: ...`). The
`launcher.log` unbuffered-write fix from bring-up v4 remains in `src/native/shared/io_util.c` for the
`file_io_redirect` configuration.

### 2.3 Hardware-configuration NRO (`file_io_redirect`)

Re-linking the same AOT with the temporary `prepare/overlay/romfs/aot_config.ini` moved aside lets
`stage_link.sh` install the repo template `src/native/aot_config.ini` (`file_io_redirect =
sdmc:/stardew/logs/launcher.log`, `exit_process_on_end = true`):

| Artifact | Bytes | SHA-256 |
| --- | ---: | --- |
| `StardewMAPI-nx-vanilla-hw.nro` | **229,932,752** | **`899d7709b026173f8971488b7704aefab1180ffd22a8eee08ab2023872035435`** |

Run6 (patched NeXium, 45 s): no error lines, `presented=1500` (60 Hz), and `sdmc:/stardew/logs/launcher.log`
is created (**2,040 B**, complete: `--- starting log ---`, heap lines 1632+1632 MB, ICU/CLDR,
`registering AOT modules`, `managed HOME=/stardew/home`, `mono_jit_init`, `Loading assembly /Stardew
Valley.dll`, `mono_jit_exec`, SDL gamepad mapping, Vulkan/NVK init lines) — the v4 unbuffered log fix
keeps the entire log on disk. This is the NRO to copy to a Switch SD card
(`bringup-v5/StardewMAPI-nx-vanilla-hw.nro`, not in the repository).

### 2.2 Traps found

1. **Stale NeXium homebrew NRO copy (critical for emulator testing).** NeXium finds `romfs` for the
   guest through the NRO copy in `homebrew_dir` (`<NEXIUM_DATA_ROOT>/NRO/<name>.nro` for the patched
   binary; `%APPDATA%\NeXium\NRO\<name>.nro` for stock 0.1.0). The file is copied once and **not
   refreshed** when a different NRO with the same name is loaded: the ELF/AOT part comes from the given
   NRO while `romfs:/` still serves the previous NRO's trimmed DLLs. With `ContentReaders.dll` changed,
   the AOT module (new MVID) vs the stale trimmed DLL (old MVID) -> `g_error` in aot-only mode:
   `Failed to load AOT module 'ContentReaders' while running in aot-only mode: doesn't match assembly.`
   Fix: delete `<homebrew_dir>/<name>.nro` before every boot (both harnesses now do; the stock harness
   already did in v3). Other assemblies (identical raw content) matched, which is why only ContentReaders
   failed.
2. **XNB scanner blind spot.** Primary-reader-only texture inventory misses nested textures in
   SpriteFont XNBs (23 Dxt3 atlases). `StardewMAPI.Nx.ContentReaders` now decodes DXT1/3/5 regardless of
   what the scan reports; the XNB scanner itself is unchanged (audit note only).
3. **ILLink MVID rewrite.** Do not mix trimmed outputs from different AOT runs; `stage_aot.sh` already
   validates trimmed vs RomFS MVID/SHA-256 and AOTs the trimmed files.

---

## 3. What is still open

* **No visual confirmation in NeXium** (textures invisible because NeXium skips NVK's compute texture
  upload meta shader, an emulator limitation): the boot reaches a steady 60 Hz present loop with game
  state files written and accepts injected input without errors, but the title screen itself and
  rendering correctness need a real Switch test (`tools/mtp-tool copy
  bringup-v5/StardewMAPI-nx-vanilla-hw.nro switch/StardewMAPI-nx StardewMAPI-nx.nro`, launch via hbmenu
  title takeover, read `sdmc:/stardew/logs/launcher.log` or `ErrorLogs/`, then delete the NRO/logs from
  the SD card). Use the hardware-configuration NRO (`file_io_redirect`, §2.3); the `svc_io_redirect`
  variant (`f4effed3…`) only logs into the emulator console.
* **Hardware memory**: the OOM at `pants.xnb` is a NeXium 1.5 GiB heap artefact (`newlib` half too small
  for 466 MiB FAudio XACT copies + NVK memory); hardware has ~3.1 GiB total (1574 MB newlib / 1570 MB
  mono with the 50/50 split) so it should fit, but the FAudio copy remains the biggest consumer in both
  cases (`docs/research/vanilla-nro-bringup-v4.md`).
* **Mods end-to-end**: `stage_bake.sh` + `stage_aot.sh --extra-assemblies-dir` produce 105 modules for
  NPCMapLocations, but the extras NRO does not link yet (CALL26 relocation truncated: 149 MB `.text` vs
  the ~128 MiB window; `docs/research/mod-bake-stage.md`) and the launcher does not call
  `StardewModdingAPI.Hosting.EmbeddedEntry.Run(host, catalog)` yet. Harmony patches, effect overlay
  (`ShadowRemoveMG3.8.0.xnb`), save/load (`XmlSerializer` works per `docs/research/xmlserializer-aot.md`),
  resize/swapchain-on-hardware, and the FPS/visual check on real hardware remain.

---

## 4. Artifacts and commands

Temp root `C:\Users\DreadLord\AppData\Local\Temp\opencode\bringup-v5\`:

* `cr-out/` — regenerated `ContentReaders.dll` (176,640 B, `f5387c8f…`), `GeneratedContentReaders.g.cs`
  (157,578 B), `ContentReaders.csproj`, `content-readers.json`.
* `work/build/{prepare,patch,aot,link}` — pipeline outputs (`patch/patch.json`, `patch/game-patch-report.json`,
  `aot/aot-manifest.json`, `link/link-manifest.json`, `link/StardewMAPI-nx.nro`).
* `inputs/` — copy of the v3 inputs (mgruntime libs + turbo lib + vulkan headers).
* `nexium-data/` — isolated data root (Content tree + `NRO/StardewMAPI-nx.nro` cache + appdata).
* `boot/` — `nexium-run1-cr-tramp65536.log`, `nexium-run2{,-b,-c,-d}*.log`, `nexium-run3-cr-dxt.log`
  (8.86 MB), `nexium-run4-frames.log`, `nexium-run5-input.log`, `present-0.png`; `boot-stock/nexium-stock-run1.log`.
* `logs/` — `stage_patch*.log`, `stage_aot_default*.log`, `stage_link*.log`.
* `scripts/` — `boot_v5.ps1`, `boot_stock_v5.ps1`; `xnb-scan.json`; `fontprobe/`, `dxtprobe/`, `mvidprobe/`.

Key commands:

```powershell
# patch (ContentReaders wired into GamePatcher + managed set)
bash scripts/stage_patch.sh --workdir "$v5/work" \
  --gamepatcher-dll "$repo/src/StardewMAPI.Nx.GamePatcher/Cli/bin/Release/net11.0/StardewMAPI.Nx.GamePatcher.Cli.dll" \
  --patcher-dll "$repo/src/StardewMAPI.Nx.Patcher/Cli/bin/Release/net11.0/StardewMAPI.Nx.Patcher.Cli.dll" \
  --nativestubs-dll "$repo/src/StardewMAPI.Nx.NativeStubs/Cli/bin/Release/net11.0/stardewmapi-nx-native-stubs.dll" \
  --monogame-dll "$repo/native/monogame-compat/out/MonoGame.Framework.dll" \
  --content-readers "$v5/cr-out/ContentReaders.dll" --clean

# AOT (Docker, default flags incl. ntrampolines=65536)
docker run --rm --platform linux/amd64 -v "${repo}:/repo:ro" -v "${v5}/work:/workdir" \
  -e STARDEWMAPI_NX_WORKDIR=/workdir stardewmapi-nx-toolchain:20260219-rel3 \
  /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir

# link (same env as bring-up v2/v3)
docker run --rm --platform linux/amd64 -v "${repo}:/repo:ro" -v "${v5}/work:/workdir" -v "${v5}/inputs:/inputs:ro" \
  -e STARDEWMAPI_NX_WORKDIR=/workdir -e MGRUNTIME_LIB_DIR=/inputs/mgruntime \
  -e MGRUNTIME_INCLUDE_DIR=/inputs/mgruntime/include -e VULKAN_LIB_DIR=/inputs/turbo/lib \
  -e VULKAN_HEADERS_DIR=/inputs/vulkan-headers -e "DEFAULT_ASSEMBLY=/Stardew Valley.dll" \
  -e "LAUNCHER_LOG=sdmc:/stardew/logs/launcher.log" -e "EXTRA_SOURCES=/inputs/turbo/stubs/switch_elf_stubs.c" \
  stardewmapi-nx-toolchain:20260219-rel3 /bin/bash /repo/scripts/stage_link.sh --workdir /workdir --version 0.1.0-bringup-v5
```

Tests at commit time: whole solution **703 tests pass** (`dotnet test StardewMAPI-nx.sln -c Release
--no-build`: Analyzer 11, SwitchAssets 61, Xnb 70, Core 98, NativeStubs 70, Patcher 25, Packaging 29,
ContentReaders 64, GamePatcher 104, Cli 53, Baking 65, Proxies 53), `dotnet build` 0 warnings / 0 errors.
No SD card or MTP access was performed during v5.
