# Mods AOT link budget: fitting the baked-extras set in the ±128 MiB CALL26 window

Status: **Resolved for the in-scope pipeline.** `stage_bake.sh --minimal-aot-inputs` +
`stage_aot.sh --extra-library-trim` trim the NPCMapLocations 3.5.2 + no-JIT SMAPI extras set from
105 modules / 149.03 MB AOT `.text` to **81 modules / 121,296,128 B AOT `.text`**, which links with
the stock GNU ld `src/native` hooks to **`StardewMAPI-nx.nro` 265,459,488 B (SHA-256
`629d52f2071584599c18d656c135bb60c0ca4f4914ce01394a7d432c7709797a`)** and boots in NeXium 0.1.0
to the 60 Hz present loop with 0 errors. The full 105-module set also links with `ld.lld` (after
linker-script adaptations that put the AOT method tables in executable `.text` so LLD's
range-extension thunks apply), producing a 325,190,424 B NRO, but that NRO exceeds NeXium 0.1.0's
fixed 256 MiB NRO loader code region (an emulator loader limit, not a link defect). Mono LLVM AOT
is not available in the mono-nx SDK rel-3.

Date: 2026-12-20
Scope: `scripts/stage_bake.sh` (`--minimal-aot-inputs`), `scripts/stage_aot.sh`
(`--extra-library-trim` / `AOT_EXTRA_LIBRARY_TRIM=1`), new descriptor/config files under
`scripts/aot-trim/`, `scripts/README.md`, this document and a follow-up section in
`docs/research/mod-bake-stage.md`. No `src/*`, `.sln`, root README or plan changes; no
commit/push; no game files in the repo; no SD/MTP. All scratch work is under
`C:\Users\DreadLord\AppData\Local\Temp\opencode\mod-link\` (retained `mod-bake` workdirs were only
read/copied); the LLD experiment used a temporary derived Docker image and a copy of `src/native`
under the scratch dir, never the repository.

---

## 1. Budget arithmetic

The mono AOT method tables (`.data.rel.ro`) hold one `R_AARCH64_CALL26` branch word per method.
`src/native/aot-method-tables.ld` moves them to `.mono_aot_method_tables` right before `.rodata`
(after `.text`), so the farthest call is from the last table entry to a method near `.text` start.
With `.text` at address 0 the condition is:

```text
ELF .text size + gap + .mono_aot_method_tables size <= 128 MiB = 134,217,728 B
```

| Set | Roots (game+extra) | Trimmed / AOT modules | Compiled/total methods | Objects (B) | AOT `.text` (B) | ELF `.text` (B) | `.mono_aot_method_tables` | Tables end / margin to 128 MiB | NRO (B) |
|---|---:|---:|---:|---:|---:|---:|---|---:|---:|
| Baseline, no extras | 14+0 | 71 | 231,833 / 232,629 | 364,064,336 | 98,317,600 | 109,050,928 (`0x67ff830`) | 1,002,612 B @ `0x68024f0` | `0x68f7164` / 24,154,780 B | 227,162,332 (`a80f7c0a…`) |
| Full extras (before) | 14+14 (28) | 105 | 368,701 / 369,520 | 566,444,456 | 149,034,568 | ~159.8 MB (GNU link fails) | ~1.6 MB (would follow `.text`) | > 128 MiB → 0 | — (GNU); 325,190,424 via LLD (`e0bc1a85…`, boot blocked by NeXium 256 MiB cap) |
| **Minimal + trim (now)** | **14+8 (22)** | **81** | **281,988 / 282,786** | **450,076,944** | **121,296,128** | **132,030,608 (`0x7dea090`)** | **1,213,908 B @ `0x7dedcf0`** | **`0x7f162c4` / 957,756 B (0.91 MiB)** | **265,459,488 (`629d52f2071584599c18d656c135bb60c0ca4f4914ce01394a7d432c7709797a`)** |

The trimmed NRO (265,459,488 B) is also just under NeXium 0.1.0's 256 MiB (268,435,456 B) NRO loader
code region; the full-extras LLD NRO (325,190,424 B) is not.

Note: the trimmed run uses the current `stage_aot.sh` default trampoline pools
(`ntrampolines=65536, nrgctx-trampolines=16384, nimt-trampolines=65536, ngsharedvt-trampolines=4096,
nftnptr-arg-trampolines=2048, nrgctx-fetch-trampolines=2048, nunbox-arbitrary-trampolines=4096`).
A scratch AOT of the same 82-module trimmed set with only `ntrampolines=65536` measured
`.text` 118,096,504 B, so the additional default pools cost ~4.4 MB of the 0.91 MiB remaining
CALL26 margin. If more headroom is needed, lowering `AOT_TRAMPOLINE_OPTIONS`/pool defaults is the
first lever (runtime pool minima not tested here).

---

## 2. What was trimmed and why

### 2.1 `stage_bake.sh --minimal-aot-inputs`

Collects only the minimal runtime set into `<bake>/aot-inputs/` (8 files / 2,246,056 B for
NPCMapLocations 3.5.2; fresh bootstrap `BakedMods.dll` 26,624 B):

`BakedMods.dll`, `StardewModdingAPI.dll`, `SMAPI.Toolkit.dll`,
`SMAPI.Toolkit.CoreInterfaces.dll`, `Newtonsoft.Json.dll`, `TMXTile.dll`, `0Harmony.dll`,
`NPCMapLocations.dll`.

Excluded (logged and recorded in `bake.json.aotInputs.excludedOptional`): `Mono.Cecil.dll`,
`Mono.Cecil.Pdb.dll`, `Pathoschild.Http.Client.dll`, `Markdig.dll`,
`System.Net.Http.Formatting.dll`, `Newtonsoft.Json.Bson.dll`. `TMXTile.dll` stays because
`SCore.InitializeBeforeFirstAssetLoaded` registers `new TMXTile.TMXFormat(...)` at runtime.
Default mode remains the full dependency closure (`aotInputs.mode: "full"`).

### 2.2 `stage_aot.sh --extra-library-trim`

Rooting every extra assembly (`-a`) keeps all their code and pulls 20 additional framework modules
(`System.Data.Common`, `System.Private.Xml.Linq`, `Microsoft.CSharp`, `System.Net.Quic`, …), so
trimming needs reachability from the real entries. With the option:

- **Reference libraries, not roots**: extra DLLs listed in `scripts/aot-trim/mod-extras-library.txt`
  (`StardewModdingAPI.dll`, `SMAPI.Toolkit.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`,
  `Newtonsoft.Json.dll`, `TMXTile.dll`, `0Harmony.dll` + the six optional SMAPI deps) are staged
  into `inputs/` so ILLink resolves them through `-d inputs`, but are not passed with `-a`. Only
  `BakedMods.dll` and mod DLLs stay `-a` root assemblies (all members kept). ILLink keeps the
  reachable members of the referenced libraries, AOT-compiles the survivors and stages them to
  RomFS. Unreferenced libraries drop out entirely (for NPCMapLocations: `0Harmony.dll` is not
  referenced by SMAPI or the mod, so it is dropped; a Harmony-using mod root would mark it and
  keep the needed facade members).
- **Root descriptor** `scripts/aot-trim/mod-extras-roots.xml`: `-x` root for
  `StardewModdingAPI.Hosting.EmbeddedEntry.Run`, the only managed entry into the no-JIT SMAPI
  runtime. This makes SMAPI's unreachable subsystems (offline rewriters → `Mono.Cecil*`,
  update checks → `Pathoschild.Http.Client` + `Markdig`, web client paths) drop without touching
  SMAPI sources.
- **Body substitutions** `scripts/aot-trim/mod-extras-substitutions.xml` (`--substitutions`, ILLink
  `body="stub"`): stubs Newtonsoft.Json 13's optional converters/platform glue that otherwise keep
  heavy dependencies alive from reachable serializer code:
  `Utilities.DynamicUtils/BinderWrapper.Init()` (stops `Type.GetType("Microsoft.CSharp...")` from
  marking `Microsoft.CSharp`), `DataSetConverter`/`DataTableConverter`
  (`CanConvert`/`ReadJson`/`WriteJson`/`CreateRow`/`GetColumnDataType` → drops `System.Data.Common`,
  most of `System.ComponentModel.TypeConverter`, `System.Drawing.Primitives`), and
  `XmlNodeConverter` (`CanConvert`/`IsXObject`/`WrapXml`/`ReadJson`/`WriteJson` → drops
  `System.Private.Xml.Linq`, the `System.Xml.Linq` wrappers, and the `System.Private.Xml` →
  `XmlDownloadManager` → `HttpClient` → `System.Net.Quic` chain). `BinaryConverter`'s `SqlBinary`
  branch is left intact (a tiny `System.Data.Common` of 18,432 B trimmed / ~0.1 MB `.text`
  remains). POCO/primitive/collection/enum/`byte[]` JSON serialization is unchanged; JSON↔DataSet,
  XML-node and `dynamic` serialization are not supported (not used by SMAPI host/mod configs).
- Manifest additions: `illink.descriptors` + `mod-extras-roots.xml`, `illink.substitutions`,
  `illink.extraLibraryTrim`, `inputFilter.extraAssemblies.roots`/`library`, `trimRoots[].root`,
  notes. Dry-run prints `-x`/`--substitutions` and omits `-a` for reference libraries.
  Without the option, every extra remains an `-a` root and the ILLink command is unchanged.

### 2.3 Trimmed result (NPCMapLocations 3.5.2, fresh bake with bootstrap)

- Staged roots: 22 (14 game + 8 extra: roots `BakedMods.dll`, `NPCMapLocations.dll`; reference
  libraries `0Harmony.dll`, `Newtonsoft.Json.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`,
  `SMAPI.Toolkit.dll`, `StardewModdingAPI.dll`, `TMXTile.dll`).
- ILLink: **81 output DLLs**, 17,362,944 B trimmed, **206 warnings, 0 errors**, 18,051 ms.
  Omitted: `0Harmony.dll`, `Mono.Cecil*`, `Markdig`, `Pathoschild.Http.Client`,
  `System.Net.Http.Formatting`, `Newtonsoft.Json.Bson`, `System.Private.DataContractSerialization`,
  `Microsoft.CSharp`, `System.Private.Xml.Linq`, `System.Drawing.Primitives`, `System.IO.Compression`,
  `System.Reflection.Metadata` and small facades; `System.Data.Common` shrank to 18,432 B,
  `System.Net.Quic` to 9,216 B, `System.ComponentModel.TypeConverter` to 103,936 B,
  `System.Private.Xml` to 1,652,736 B, `System.Net.Http` to 663,040 B.
- Surviving extra modules (`.text` B): `StardewModdingAPI.dll` 4,762,288 / `Newtonsoft.Json.dll`
  2,527,760 / `NPCMapLocations.dll` 2,147,376 / `SMAPI.Toolkit.dll` 1,556,064 / `BakedMods.dll`
  1,137,160 / `TMXTile.dll` 205,504 / `SMAPI.Toolkit.CoreInterfaces.dll` 536 → 12,336,688 B total;
  the other 74 modules are the game/framework set (AOT `.text` 121,296,128 B total).
- MVID/SHA-256: 81/81 matched with RomFS; CoreLib first; ILLink took 18.1 s, AOT 141.6 s, stage
  189.3 s.

Per-module `.text` of the largest modules: `Stardew Valley.dll` 25,032,472; `System.Private.CoreLib`
20,451,120; `System.Private.Xml` 5,846,592; `StardewModdingAPI` 4,762,288; `System.Text.RegularExpressions`
4,621,752; `System.Linq.Expressions` 4,580,664; `MonoGame.Framework` 4,121,912; `System.Net.Http`
4,010,544; `Newtonsoft.Json` 2,527,760; `NPCMapLocations` 2,147,376; `SMAPI.Toolkit` 1,556,064;
`TMXTile` 205,504.

---

## 3. Link + boot (trimmed set, stock GNU ld)

### 3.1 Commands

```sh
# 1. bake minimal runtime set (host; .NET 11 SDK + built Baking/Patcher CLIs + no-JIT SMAPI)
bash scripts/stage_bake.sh --workdir "$WORKDIR" --minimal-aot-inputs

# 2. AOT trim (toolchain image; repo read-only)
docker run --rm --platform linux/amd64 \
  -v "$REPO:/repo:ro" -v "$WORKDIR:/workdir" -e STARDEWMAPI_NX_WORKDIR=/workdir \
  stardewmapi-nx-toolchain:20260219-rel3 \
  /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir \
    --extra-assemblies-dir /workdir/build/bake/aot-inputs --extra-library-trim

# 3. link with the stock repo hooks (no src/native or stage_link changes)
docker run --rm --platform linux/amd64 \
  -v "$REPO:/repo:ro" -v "$WORKDIR:/workdir" -v "$INPUTS:/inputs:ro" \
  -e STARDEWMAPI_NX_WORKDIR=/workdir \
  -e MGRUNTIME_LIB_DIR=/inputs/mgruntime -e MGRUNTIME_INCLUDE_DIR=/inputs/mgruntime/include \
  -e VULKAN_LIB_DIR=/inputs/turbo/lib -e VULKAN_HEADERS_DIR=/inputs/vulkan-headers \
  -e "DEFAULT_ASSEMBLY=/BakedMods.dll" -e "LAUNCHER_LOG=sdmc:/stardew/logs/launcher.log" \
  -e "EXTRA_SOURCES=/inputs/turbo/stubs/switch_elf_stubs.c" \
  stardewmapi-nx-toolchain:20260219-rel3 \
  /bin/bash /repo/scripts/stage_link.sh --workdir /workdir --version 0.1.0-mod-link-trim
```

(The test `prepare/overlay/romfs/aot_config.ini` pins `default_assembly = /Stardew Valley.dll`; the
Makefile keeps a staged `aot_config.ini` and does not rewrite it with `DEFAULT_ASSEMBLY`.)

### 3.2 Artifacts (`work/build/link/`)

| Artifact | Bytes | SHA-256 |
|---|---:|---|
| `StardewMAPI-nx.nro` | **265,459,488** | **`629d52f2071584599c18d656c135bb60c0ca4f4914ce01394a7d432c7709797a`** |
| `StardewMAPI-nx.elf` | 422,978,920 | `71a7ba445e782e1991c90ee8b241fbd776b9a0494a7d0c84b8087a6af4842115` |
| `StardewMAPI-nx.map` | 17,535,426 | `7c5429900bb79bfac833e3ce602281ad458cdea818cd688140f082bf60325035` |
| `link-manifest.json` | — | `aotObjects 81`, `romfsFiles 83`, `romfsBytes 49,258,519`, `nroMagicOffset 16`, AOT manifest SHA-256 `5c311a82…` |

ELF: `.text` 132,030,608 B (`0x7dea090`), `.mono_aot_method_tables` 1,213,908 B at `0x7dedcf0`
(ends `0x7f162c4`, 957,756 B = 0.91 MiB below `0x8000000`), `.rodata` 80,836,832 B (`0x4d178e0`), `.data`
239,344 B, `.bss` 5,003,784 B; `aarch64-none-elf-nm -u` **0**; 81
`mono_aot_module_*_info` symbols; 3 PT_LOAD (`0x7dea100` RX / `0x4f8243c` R / `0xbb720` filesz
`0x581680` memsz RW). NRO header: text `0x7DEB000`, ro `0x4F83000`, data `0xBC000`, bss `0x4C6000`
(consistent; `NRO0` at 0x10).

### 3.3 Boot (NeXium 0.1.0 stock, isolated `NEXIUM_DATA_ROOT`, stale NRO copy deleted)

`boot/nexium-trim-81.log` (2,734,030 B / 17,616 lines; harness wait 80 s, process alive →
killed; `%APPDATA%\NeXium\NRO\StardewMAPI-nx.nro` removed by the harness):

- `stardewmapi-nx: registering AOT modules`, `Loading assembly /Stardew Valley.dll`,
  `mono_jit_exec` (default from the staged overlay `aot_config.ini`), `libnx heap` 1024 MB /
  `mono heap` 512 MB.
- **82 `Content/` file opens** (28 under `Content/Data/`, includes `Data/Objects.xnb`,
  `Data/BigCraftables.xnb`, `Data/Crops.xnb`, `Data/Characters.xnb`, XACT audio, …).
- **`presented=3600`** at 60 Hz over the 80 s run (300 per 5 s from 0:19), **0 `[ERROR]` lines, no
  `Fatal`/`PANIC`/`Assertion failed`/`doesn't match assembly`/`Failed to load AOT`, no `ErrorLogs/`**
  directory created, no `Emulation complete` (game kept running; harness killed its own PID).
  The extras AOT modules are registered and present in RomFS; the game ran from `/Stardew Valley.dll`.

### 3.4 Bootstrap entry (`DEFAULT_ASSEMBLY=/BakedMods.dll`) on the trimmed set

Linking a second NRO from a prepare overlay without `overlay/romfs/aot_config.ini` lets
`src/native/Makefile` generate `aot_config.ini` from the repo template with
`default_assembly = /BakedMods.dll` (NRO 265,460,144 B, SHA-256
`b0fe9b3e19a1bb139e7b4a125eb9e6be021cabe9acf86d10c67738e7948ff488`). Boot (`boot/launcher-trim-bootstrap.log`)
shows the AOT-compiled bootstrap actually executes on the trimmed set: `Loading assembly
/BakedMods.dll` → `BakedModBootstrap.Main` → `SwitchHostBootstrap.Run` → `EmbeddedEntry.Run` →
`SCore.RunEmbedded` → `SCore..ctor` with no AOT/TypeLoad/MissingMethod error, then stops at a
Debug CoreLib assert in `SCore.VerifyPath`:

```text
Process terminated. Assertion failed.
PathInternal.IsDirectorySeparator(fullPath[0])
   at System.IO.FileSystem.CreateDirectory(String , UnixFileMode )
   at System.IO.Directory.CreateDirectory(String )
   at StardewModdingAPI.Framework.SCore.VerifyPath(String )
   at StardewModdingAPI.Framework.SCore..ctor(...)
   at StardewModdingAPI.Framework.SCore.RunEmbedded(...)
   at StardewModdingAPI.Hosting.EmbeddedEntry.Run(...)
```

That is a path-handling issue for `sdmc:/...` paths in the Debug mono-nx CoreLib/SMAPI host
bootstrap, independent of the trim (the whole trimmed SMAPI/Toolkit/Newtonsoft AOT chain loaded and
ran up to that call). The default-assembly `/Stardew Valley.dll` NRO above is the clean boot result.

---

## 4. LLVM / LLD evaluation (Lead follow-up)

### 4.1 Tools available

- `stardewmapi-nx-toolchain:20260219-rel3` is Debian 12 (bookworm) + devkitA64 GCC 15.2.0 /
  GNU binutils 2.45.1; it has **no `ld.lld`/clang/llvm** (`ld.bfd`, `ld.gold` only).
- A scratch derived image with `apt-get install -y --no-install-recommends lld` provides
  **Debian LLD 14.0.6** (`/usr/bin/ld.lld`); `aarch64-none-elf-gcc -fuse-ld=lld` invokes it from
  PATH (verified with a wrapper log). Debian 12 main only has lld 14; bookworm-backports had no
  lld package, and official LLVM 19/20 Linux-X64 tarballs are 1.5–1.9 GB (not downloaded).
- `mono-nx` SDK rel-3 has **no LLVM**: no `*llvm*` files under `/opt/mono-nx-sdk`,
  `libmonosgen-2.0.a` only contains the `llvmonly-runtime` stubs, and
  `mono-aot-cross --aot=llvm,... BakedMods.dll` fails immediately with
  `--aot=llvm requires a runtime compiled with llvm support.` Mono LLVM AOT is therefore not an
  option here (and LLVM codegen would not by itself lift the ±128 MiB CALL26/BL range anyway —
  the linker layout/thunks do).

### 4.2 Why plain `ld.lld` does not fix CALL26 by itself

LLD's AArch64 range-extension thunks exist, but `ThunkCreator::createThunks` only visits output
sections with `SHF_ALLOC | SHF_EXECINSTR` (lld/ELF/Relocations.cpp `forEachInputSectionDescription`).
Mono's `R_AARCH64_CALL26` relocations are **data** words in `.data.rel.ro` method tables, so
unmodified LLD reports the same out-of-range error as GNU ld:

```text
ld.lld: error: /workdir/build/aot/obj/BmFont.o:(.data.rel.ro+0x0): relocation R_AARCH64_CALL26
  out of range: -157468856 is not in [-134217728, 134217727]
```

### 4.3 LLD 14 link of the **full 105-module extras set** (scratch native-dir copy)

Adaptations needed for LLD 14 (all in a scratch copy of `src/native`, not in the repo):

1. libnx `switch.specs` passes GNU-only flags LLD 14 rejects: `--spare-dynamic-tags=0`,
   `--nx-module-name`, `--require-defined=main`, `-z nodynamic-undefined-weak`,
   `-z pack-relative-relocs`. A local `switch-lld.specs` was used:
   `-T <switch.ld> -pie --no-dynamic-linker --gc-sections -z text -z now --build-id=sha1` and
   `crti%O%s crtbegin%O%s` (no `--require-defined=main`).
2. `libmgruntime.a(MGI.o)` carries `SHF_TLS` `.tbss.*` sections and TLS symbols; with
   `--gc-sections` LLD fatals `... has an STT_TLS symbol but doesn't have an SHF_TLS section`
   unless a PT_TLS program header exists. The local `switch-lld.ld` copy of
   `/opt/devkitpro/libnx/switch.ld` adds `tls PT_TLS FLAGS(6);` to `PHDRS` and places `.tdata` and
   `.tbss` in `:data :tls`.
3. `aot-method-tables.ld`'s `(READONLY)` section attribute is not understood by LLD 14
   (`symbol not found: READONLY`) — the section attribute must be dropped.
4. To make LLD's thunks cover the method-table CALL26 relocations, the AOT objects'
   `.data.rel.ro`/`.data.rel.ro.local*`/`.data.rel.ro.*` inputs are collected at the end of the
   executable `.text` output section (`*/aot/obj/*.o(...)` inside the `.text` block of
   `switch-lld.ld`) and the separate `aot-method-tables.ld` is disabled (empty). The output
   `.text` is `SHF_ALLOC|SHF_EXECINSTR`, so LLD inserts thunk sections for out-of-range CALL26
   entries; the method table entries become `bl` words to thunks that branch on to the methods.

Result with `EXTRA_LDFLAGS=-fuse-ld=lld` on the retained 105-object extras AOT dir:

| Artifact | Value |
|---|---|
| Link | exit 0, `[native] built .../StardewMAPI-nx.elf` (105 AOT objects) |
| ELF | 557,353,240 B; `.text` 162,220,504 B (`0x9ab49d8`, WAX — includes method tables + thunks); `.rodata` 101,213,504 B (`0x6086540`); `.data` 131,280 B; `.bss` 5,139,464 B; 5 program headers incl. `TLS` (0x30/0x540); 105 `mono_aot_module_*_info` symbols |
| Undefined symbols | **0 strong undefined** (no `GLOBAL UND`); 12 weak undefined + 1,836 local hidden `UND` (`nvk_*` weak-resolved-to-0 symbols; `nm -u` prints 1,846 lines, LLD leaves them in `.symtab` where GNU ld strips them) |
| NRO | **325,190,424 B**, SHA-256 `e0bc1a853a8040a13a2a43f968e16ad03fbd24ad332893591338891811a96397`; `NRO0` at 0x10; header text `0x9AB5000`, ro `0x6283000`, data `0x589000`, **bss 0** (LLD materialised the 5 MB `.bss` hole into data file bytes because `.main.tls` follows `.bss` with file data) |
| Boot (NeXium 0.1.0 stock, isolated data root) | **fails in the emulator NRO loader, not in the ELF**: `Boot failed: Failed to write NRO data: Unmapped { va: 0x10FD38000, len: 0x38E8318 }` |

Boot-failure cause (nexium source `nexium-kernel/src/boot.rs`): `BootConfig::new` hard-codes
`code_size: 256 * 1024 * 1024`; the loader maps `code_size` and writes the whole NRO file (NRO
image + RomFS) at `code_base` split at `data_offset` (`0xFD38000`). For the LLD NRO the image
(`total_memory_size` = text+ro+data+bss = `0x102C1000` = 271,323,136 B) is already > 256 MiB and
the remaining file (`59,671,320 B`) does not fit the `code_rw` region (`0x589000`). A NeXium build
with `code_size` ≥ ~326 MiB (one constant in `BootConfig::new`, or ~271 MiB + file remainder) would
be needed; the heap-patched binaries in the retained `nexium-mem` scratch only raise `heap_size`.
A local rebuild of `nexium-runner` with `code_size: 512 * 1024 * 1024` was attempted (backed-up
`boot.rs`, cargo `-p nexium-runner`) but failed in the native CMake build scripts of
`opusic-sys`/`dynarmic-sys` (`ninja`/MSVC shell mismatch in this environment); `boot.rs` was
restored. No repository file depends on LLD.

### 4.4 What a coordinator would need to change to adopt LLD (not applied)

With the stock repo link (`src/native/Makefile` + `stage_link.sh`) only the trimmed 81-module NRO
links and boots; LLD is not required and is worse for NeXium because of the 256 MiB loader cap.
If the project ever wants the full 105-module AOT linked, the changes would be:

- `scripts/docker/Containerfile.toolchain` (or a derived image): `apt-get install lld` (or a
  newer LLVM toolchain).
- `src/native/Makefile`: option to use `-fuse-ld=lld` (or `LD=lld`) and a lld-compatible specs
  file instead of `$(DEVKITPRO)/libnx/switch.specs`.
- A repo copy of `switch.ld` (`switch-lld.ld`) with the PT_TLS phdr (`tls PT_TLS FLAGS(6);` plus
  `.tdata`/`.tbss` `:data :tls`) and AOT `.data.rel.ro` inputs placed inside `.text`; a vetted
  replacement for `aot-method-tables.ld` (no `(READONLY)`); disable the old table-only script.
- NeXium: `code_size` ≥ ~326 MiB in `BootConfig::new` for the emulator boot (or trim the AOT set).

---

## 5. Remaining blockers / notes

1. **Launcher/bootstrap path wiring** remains a separate task: with the bootstrap commit
   (`BakedModBootstrap.Main -> SwitchHostBootstrap.Run -> EmbeddedEntry.Run`), the trimmed
   `DEFAULT_ASSEMBLY=/BakedMods.dll` NRO reaches `SCore..ctor` and stops at the Debug CoreLib
   `Directory.CreateDirectory`/`PathInternal.IsDirectorySeparator(fullPath[0])` assert for
   `sdmc:` paths (see §3.4); the stock `/Stardew Valley.dll` launch path boots the game to 60 Hz
   with 0 errors. `aot_config.ini` staged by the prepare overlay also still pins
   `/Stardew Valley.dll`, so `DEFAULT_ASSEMBLY=/BakedMods.dll` is ignored unless the overlay ini is
   removed or edited.
2. **CALL26 margin is 0.91 MiB** on the trimmed set with the current default trampoline pools
   (§1). Adding more mods (bigger `BakedMods.dll`/mod DLLs or extra framework modules) will need
   either further trimming, fewer trampoline pools, or the LLD/layout path.
3. **Trimmed features**: JSON↔`DataSet`/`DataTable`, JSON↔XML (`XDocument`/`XmlElement`) and
   `dynamic` (`Microsoft.CSharp`) Newtonsoft.Json converters are stubbed; SMAPI's unreachable
   offline rewriter/update-check code is dropped (only `EmbeddedEntry.Run` + mod call sites are
   roots). If a mod calls `JsonConvert.DeserializeXNode`/`SerializeXNode` or serializes
   `DataSet`/`dynamic` objects, the stub returns default/`null` (or `CanConvert` false) instead of
   working — add the descriptor/substitution adjustments if such a mod appears.
4. **`0Harmony.dll` is dropped when no mod root references it**; a Harmony-using mod marks the
   facade through its `-a` root and keeps the needed parts (the facade is in the ROMFS only if
   ILLink keeps it).
5. **LLD 14 vs newer**: only Debian 12's lld 14 was tested; newer LLD keeps the same
   executable-section-only thunk rule and the TLS/output-section requirements, so the script
   adaptations (not the LLD version) are what matter. Repro of the LLD experiment is in
   `mod-link\native-lld2\` (scratch) with `EXTRA_LDFLAGS=-fuse-ld=lld`.
6. **No SD/MTP, no commit/push**, no game files in the repository.

---

## 6. Verification summary

- `bash -n scripts/stage_aot.sh scripts/stage_bake.sh` → exit 0; XML descriptors parse
  (`mod-extras-roots.xml`, `mod-extras-substitutions.xml`).
- `stage_bake.sh --minimal-aot-inputs --dry-run` → exit 0 (logs mode minimal); real run on
  NPCMapLocations 3.5.2 → exit 0, 8 AOT inputs / 2,246,056 B, `BakedMods.dll` 26,624 B
  SHA-256 `63b04f27…ede4`, `bake.json.aotInputs.mode = "minimal"`, `excludedOptional` = 6 DLLs,
  `bootstrap.defaultAssembly = /BakedMods.dll`, JSON validated.
- `stage_aot.sh` dry-run with `--extra-library-trim` → exit 0; `-x mod-extras-roots.xml`,
  `--substitutions mod-extras-substitutions.xml`, `-a` only for 14 game + `BakedMods.dll` +
  `NPCMapLocations.dll`; library-trim without extras → warning + exit 0; with extras lacking
  `StardewModdingAPI.dll` → exit 1 with clear error; without the option `-a` covers all extras and
  no descriptor/substitution is added.
- Real `stage_aot.sh --extra-assemblies-dir <bake>/aot-inputs --extra-library-trim` → exit 0:
  81 trimmed/AOT modules, 281,988/282,786 methods, objects 450,076,944 B, `.text` 121,296,128 B,
  ILLink 81 DLLs/17,362,944 B/206 warnings/0 errors, 81/81 MVID+SHA matched, manifest fields as
  above.
- `stage_link.sh` (stock `src/native`, GNU ld, hooks per §3.1) → exit 0, NRO 265,459,488 B
  `629d52f2071584599c18d656c135bb60c0ca4f4914ce01394a7d432c7709797a`, ELF `.text` 132,030,608 B, method tables 1,213,908 B ending 957,756 B before
  128 MiB, `nm -u` 0, 81 `mono_aot_module_*_info`.
- NeXium 0.1.0 boot (`boot/nexium-trim-81.log`): 82 Content opens, `presented=3600` at 60 Hz in
  80 s, 0 error lines, no `ErrorLogs/`, no stale-NRO `doesn't match assembly` error.
- Bootstrap NRO (`b0fe9b3e…`): reaches `EmbeddedEntry.Run` → `SCore..ctor` on the trimmed AOT and
  stops at the `sdmc:` `Directory.CreateDirectory` Debug assert (§3.4).
- LLD experiment: 105-object link exit 0 → NRO 325,190,424 B `e0bc1a85…` (0 strong undefined,
  105 module symbols); NeXium boot fails at its 256 MiB loader cap (`Boot failed: Failed to write
  NRO data: Unmapped { va: 0x10FD38000, len: 0x38E8318 }`).
- Scratch: `C:\Users\DreadLord\AppData\Local\Temp\opencode\mod-link\` (`work/` bake-minimal-new +
  aot + link, `work-full/` retained 105-object AOT + `link-lld5`, `native-lld/` + `native-lld2/` LLD
  script copies, `nexium-data/`, `boot/`, `logs/`, `exp/` ILLink/AOT measurement scratch).
  Repository changes: `scripts/stage_aot.sh`, `scripts/stage_bake.sh`,
  `scripts/aot-trim/{mod-extras-roots.xml,mod-extras-substitutions.xml,mod-extras-library.txt}`,
  `scripts/README.md`, `docs/research/mods-link-budget.md`, `docs/research/mod-bake-stage.md`.

---

## 7. Mitigation re-stage (2026-12-20): ContentReaders + Harmony keep + patched Newtonsoft

Status: **verified end-to-end (ILLink → AOT → link → NeXium boot).** Follow-up to
`docs/research/aot-runtime-hazards.md` (SS1.4 snapshot caveat, SS5.4 Harmony trim finding, SS5.6
Newtonsoft gap). Scratch: `C:\Users\DreadLord\AppData\Local\Temp\opencode\hazard-fix\` (`work/`,
`inputs/` copied from `bringup-v5/inputs`, `nexium-data/` copied from `mod-link/nexium-data`,
`illink-test/`, `probe/`, `boot/`).

### 7.1 What changed

- **`scripts/aot-trim/mod-extras-roots.xml`** — the `EmbeddedEntry.Run` root descriptor now also
  keeps (`preserve="all"`) the five reflection-only Harmony plan bridge types:
  `StardewModdingAPI.Hosting.HarmonyPlanRegistry`, `HarmonyPatchPlanEntry`, `HarmonyPatchKind`,
  `HarmonyPatchStatus`, `HarmonyRuntimePatchResult`. Descriptor-only fix: no SMAPI source or
  `stage_aot.sh` flag change. Trimmed `StardewModdingAPI.dll` grows 642,048 → 648,192 B and keeps
  `Entries`, `CountApplied/CountUnsupported/CountSkipped`, `Reset`, `TryGetEntry`,
  `CheckRuntimePatch`, the `<>c__DisplayClass17_0` closure, all 13 `HarmonyPatchPlanEntry` init
  setters + `get_EffectiveOwner`/`Target`/`PatchMethod`/`Kind` etc. + parameterless/copy ctors +
  record members, and the full enum fields. ILLink warnings stay 206, errors 0; SMAPI AOT `.text`
  +17,680 B (4,762,288 → 4,779,968 B, compiled 12,886/12,888).
- **`scripts/stage_bake.sh`** — new `--patch-newtonsoft`, `--no-patch-newtonsoft`,
  `--gamepatcher-dll PATH` / `STARDEWMAPI_NX_GAMEPATCHER_DLL`. Default is on when the GamePatcher
  CLI is found (the CLI orchestrator calls `stage_bake.sh` without extra flags, so this closes the
  gap on the default path). The pass runs single-file on `<bake>/aot-inputs/Newtonsoft.Json.dll`
  (`apply --game-dir ... --output-dir <bake>/.stage_bake-newtonsoft-out --pass
  disable-newtonsoft-dynamic-delegates --json <bake>/newtonsoft-patch.json`); the staged copy is
  replaced only after the report shows the pass `Applied` (or `Skipped` for an already-patched
  input), `output.verified: true` and a matching SHA-256; `aotInputs` bytes/SHA-256 are updated and
  `bake.json.newtonsoftPatch` + `tools.gamePatcherCli` + `newtonsoft-patch.{json,log}` are written.
  Missing GamePatcher CLI warns and records `mode: "skipped"` (exit 3 only for an explicit
  `--patch-newtonsoft`). No filename/order change: still 8 inputs in `--minimal-aot-inputs` mode.
- **`ContentReaders.dll`** — no script change needed: a `ContentReaders.dll` in the game managed dir
  (`stage_patch.sh --content-readers` / the CLI orchestrator) is auto-selected by `stage_aot.sh` as
  a 15th game root (15 game + 8 extra = 23 staged roots; 2 extra `-a` roots + 6 reference
  libraries), trimmed/rooted intact (`trimRoots[].root: true`), AOT-compiled and staged to RomFS.
  `stage_bake.sh`'s default `--game-dir` is `<patch>/game/managed` (contains it).
- **`scripts/stage_aot.sh` / `scripts/README.md`** — header/usage/manifest-note text updated for the
  Harmony keep and the Newtonsoft patch; no AOT flags/trampoline/selection changes.

### 7.2 Bake + trim + AOT

| Step | Result |
|---|---|
| `stage_bake.sh --minimal-aot-inputs --clean` (bringup-v5 10-pass `patch/game/managed`, NPCMapLocations 3.5.2) | 8 inputs / 2,231,808 B; `newtonsoftPatch`: `mode: "applied"`, `status: "Applied"`, `verified: true`, input `a28c251d…e05b` 723,368 B → output `84608be2…7ae1` 708,096 B (5 edits); `BakedMods.dll` 27,648 B `adb16cc1…0715`; `bake.json` + `newtonsoft-patch.json` validated |
| `stage_aot.sh --extra-assemblies-dir <bake>/aot-inputs --extra-library-trim` | 244 DLLs scanned → **23 selected** (15 game incl. `ContentReaders.dll` + 8 extra); ILLink **82 DLLs / 17,540,096 B / 206 warnings / 0 errors** (27.3 s); AOT **82/82 modules, 285,732/286,530 methods** (798 skipped), objects **455,804,688 B**, **`.text` 122,776,960 B** (180.3 s); 82/82 MVID + SHA-256 matched to RomFS |
| Per-module changes vs the 81-module set (§2.3) | `ContentReaders.dll` **new** 1,478,448 B `.text` (3,739/3,739; trimmed 176,640 B); `StardewModdingAPI` 4,762,288 → 4,779,968 (+17,680; 12,886/12,888; trimmed 648,192 B); `Newtonsoft.Json` 2,527,760 → 2,511,984 (−15,776; 6,947/6,947; trimmed 345,600 B from patched input 708,096 B); `BakedMods` 1,137,160 → 1,138,088 (+928; 2,766/2,766; 27,648 B); `Stardew Valley` +16; `System.Private.CoreLib` −464 |

`0Harmony.dll` is still omitted from the 82-module set because NPCMapLocations does not reference
it; an ILLink-only test with a synthetic mod root referencing `HarmonyLib.Harmony`/`PatchAll`
(17 roots) produced 83 DLLs including `0Harmony.dll` (18,040,832 B total, 219 warnings, 0 errors)
with `HarmonyRuntimeBridge`/`HarmonyPlanReflectionFallback` kept. The patched Newtonsoft +
trimmed SMAPI + `0Harmony.dll` were also loaded together in a desktop .NET probe: `JsonConvert`
round-trip OK (the patched `JsonTypeReflector.get_DynamicCodeGeneration()` returns false and
`get_ReflectionDelegateFactory()` returns `LateBoundReflectionDelegateFactory`), a 2-entry
`HarmonyPlanRegistry.LoadFromJson` plan parsed (`Before`/`After` `IReadOnlyList<string>` included),
`CheckRuntimePatch` returned `AlreadyApplied`/`Skipped`/`NotPlanned`, and the 0Harmony facade
reflection fallback returned 0/1/3 with `HasAnyPatches` true/false.

### 7.3 Link + boot

| Artifact | Value |
|---|---|
| Link (`stage_link.sh` stock GNU ld hooks, `DEFAULT_ASSEMBLY=/BakedMods.dll`, overlay `aot_config.ini` pins `/Stardew Valley.dll`) | exit 0; `aotObjects 82`, `romfsFiles 84`, `romfsBytes 49,435,671`, AOT manifest SHA-256 `7a7ca62c…2d2` |
| `StardewMAPI-nx.nro` | **268,237,676 B**, SHA-256 `147a40dad7ea54bc7e362b2883a9f48fb19abf7b330398e046836891fa18511e`; `nm -u` 0, 82 `mono_aot_module_*_info` |
| `StardewMAPI-nx.elf` / `.map` | 427,131,128 B `d2c01c96…8a30` / 17,541,854 B `1c2452e7…7e89`; `.text` 133,518,480 B (`0x7f55490`); `.mono_aot_method_tables` 1,229,324 B (`0x12c20c`) at `0x7f58d00`, ends `0x8084f0c`; `.rodata` 81,934,880 B (`0x4e23a20`); 3 PT_LOAD |
| CALL26 range | tables end 544,524 B past the nominal `0x8000000` boundary, but the maximum displacement over all BL-encoded words in `.mono_aot_method_tables` (307,300 words; includes non-call data words, so this is an upper bound for every real `R_AARCH64_CALL26` entry) is **132,839,568 B = 126.686 MiB** (first table entry `0x7f58d00` → 0xa9470, the first AOT method; the native launcher `.text` prefix is 693,360 B), leaving **1,378,156 B (1.31 MiB)** below the ±128 MiB limit; GNU ld exit 0 confirms 0 out-of-range relocations. |
| NeXium boot (patched `nexium-patched-dynarmic.exe`, 1632+1632 MB heap, isolated data root, stale `<root>/NRO/*.nro` deleted, 60 s) | NRO image size `0xd57f000` (223,866,880 B) fits the 256 MiB code region; `presented=300 … 1800` steady at 60 Hz, **83 Content opens**, **0 error lines**, no `ErrorLogs/`, no AOT/trampoline failure |

Caveats:
- The NRO is only **197,780 B (0.19 MiB)** below NeXium 0.1.0's fixed 268,435,456 B (256 MiB)
  NRO loader region; the CALL26 headroom is 1.31 MiB (measured, not the naive `0x8000000 −
  tables_end` which is now negative). Adding another module/mod will need lowering the default
  trampoline pools (`AOT_TRAMPOLINE_OPTIONS`/defaults) or further trimming.
- `BakedMods.dll` in this run is 27,648 B (`adb16cc1…0715`, 2,766 methods, +928 B `.text`) vs
  26,624 B in §2.3; it was re-baked by the current built baking CLI, not changed by this scope.
- The CLI orchestrator (`src/StardewMAPI.Nx.Cli/BuildOrchestrator.cs`, out of scope here) still
  calls `stage_bake.sh` without `--minimal-aot-inputs` and `stage_aot.sh` without
  `--extra-library-trim`, so its path stages the full extras closure; the 82-module budget result
  applies to the `--minimal-aot-inputs` + `--extra-library-trim` script flow. Its AOT command does
  pass `--game-dir <patch>/game/managed`, so ContentReaders is included there too.

---

## 8. Mods e2e (2026-12-21): ILLink parameter names, SMAPI.Toolkit metadata keep, default SkiaSharp exclusion

Status: **landed in the shared tree and validated end-to-end** with NPCMapLocations 3.5.2 on the current
pipeline (bake with the managed PNG decoder helper + patched SMAPI → AOT with extras → link with
`DEFAULT_ASSEMBLY=/BakedMods.dll` → NeXium boot → NSP with embedded Content + mod data). Scratch:
`C:\Users\DreadLord\AppData\Local\Temp\opencode\mods-e2e\` (`EVIDENCE.md`, `logs\`, `out\`).

### 8.1 What changed (repo files)

| File | Change |
|---|---|
| `scripts/stage_aot.sh` | ILLink always runs with `--keep-metadata parametername` (`ILLINK_EXTRA_ARGS=(--keep-metadata parametername)`, plus `--disable-opt ipconstprop` when extras are present); logs `ILLink extra args: …`, manifest `illink.extraArgs` + note updated. Default-excludes `SkiaSharp.dll` from the game roots in **mod builds** whose `--extra-assemblies-dir`/`AOT_EXTRA_DIRS` extras contain `StardewMAPI.Nx.ModContent.dll` (helper staged by `stage_bake.sh` when `use-managed-mod-content-images` patched SMAPI): recorded in `inputFilter.skipped.defaultExcluded` with a warning, skipped only by the auto filter (explicit `--assemblies`/`AOT_ASSEMBLIES` still includes it; vanilla builds and bakes without the helper keep it; `--exclude SkiaSharp.dll` still works and lands in `userExcluded`). Header/usage/notes text updated (incl. SMAPI.Toolkit metadata keep in the root-descriptor description). |
| `scripts/aot-trim/mod-extras-roots.xml` | New `<assembly fullname="SMAPI.Toolkit">` block keeping `MetadataModel`, `ModDataModel`, `ModWarning`, `ModDataField` with `preserve="all"` (same style as the Harmony keep) + comment. |
| `scripts/stage_bake.sh` | UTF-8 BOM removed from line 1 (the shebang now works when the script is executed directly; `bash -n` clean). |
| `scripts/README.md` | Filtering bullet for the default `SkiaSharp.dll` exclusion, `--extra-library-trim` descriptor description, ILLink `--keep-metadata parametername` note, and a "Mods e2e (2026-12-21)" result sentence. |

No CLI/`src/` changes were needed: `BuildOrchestrator` already passes `--minimal-aot-inputs` to
`stage_bake.sh` and `--extra-assemblies-dir <bake>/aot-inputs --extra-library-trim` to `stage_aot.sh` for mod
builds, so the SkiaSharp default applies to the orchestrator path automatically (vanilla builds pass neither
extras nor the helper and keep SkiaSharp).

### 8.2 Why (root causes found on the real boot)

1. **ILLink parameter-name removal.** The mono-nx SDK's ILLink removes parameter names from trimmed metadata
   unless `--keep-metadata parametername` is passed, so trimmed `SConfig`'s constructor parameters became
   `P_0…P_22`. Newtonsoft.Json's `DefaultContractResolver.CreateConstructorParameters` matches JSON members to
   constructor parameters by name, so SMAPI failed at startup in `SCore.ReloadSettings()`:
   `JsonSerializationException: A member with the name '' already exists on 'StardewModdingAPI.Framework.Models.SConfig'`.
   With the option, trimmed `SConfig(bool developerMode, bool? checkForUpdates, …)` keeps its names and the config
   loads. (Metadata only, no IL change; trimmed DLLs grow slightly: SMAPI 647,680 → 659,968 B in run 3.)
2. **`ModDataModel..ctor` trimmed.** After (1), SMAPI logged one non-fatal warning
   (`Couldn't load SMAPI's internal metadata file; continuing without compatibility records … Unable to find a
   constructor to use for type StardewModdingAPI.Toolkit.Framework.ModData.ModDataModel`): `SMAPI.Toolkit.dll`
   is a reference library, `ModDataModel..ctor(string id, string? formerIds, ModWarning suppressWarnings, bool
   ignoreDependencies)` is not statically called and was trimmed. Keeping the four `ModData.*` types with
   `preserve="all"` (and keeping parameter names for the ctor match) makes `smapi-internal/metadata.json` load:
   trimmed `SMAPI.Toolkit.dll` 38,400 → 43,520 B, +58 AOT methods, +18,872 B `.text`; zero SMAPI warnings in the
   boot log beyond the three config/terminal notices.
3. **SkiaSharp `.text` / loader-cap cost.** `SkiaSharp.dll` (game root, 2.44 MB `.text`, 9.87 MB object) is
   dead code once `noop-screenshot` (game `takeMapScreenshot`) and `use-managed-mod-content-images` (SMAPI
   `LoadRawImageData`) are applied, but it was still AOT-compiled. Its default exclusion in mod builds is what
   brings the NRO under NeXium's 256 MiB loader region and restores CALL26 headroom.

### 8.3 Results (NPCMapLocations 3.5.2, `modContentImagesPatch` Applied SMAPI 931,328 B `44d9695e…`)

| Run | SkiaSharp | Param names | Metadata keep | Modules | Methods | `.text` | Max CALL26 disp / headroom | NRO bytes | Note |
|---|---|---|---|---|---:|---|---|---|---:|---|
| 1 (old default) | in | no | no | 83 | 288,503/289,301 | 123,922,192 B | 133,982,880 B (127.776 MiB) / 234,848 B | 270,306,876 `be9b9ff4…` | **1,871,420 B over the 268,435,456 B NeXium cap** |
| 2 | `--exclude SkiaSharp.dll` | no | no | 81 | 280,215/281,012 | 121,481,384 B | 131,539,800 B (125.446 MiB) / 2,677,928 B | 265,948,096 `dc7f446d…` | boot fails: `SConfig` `''` member collision |
| 3 | `--exclude SkiaSharp.dll` | yes | no | 81 | 280,215/281,012 | 121,481,384 B | 131,539,800 B / 2,677,928 B | 266,312,640 `6a2a6c81…` | boots 60 Hz, mod loaded; `ModDataModel` metadata warning |
| **4 (new default)** | **default-excluded** | **yes** | **yes** | **81** | **280,273/281,070** | **121,500,256 B** | **131,560,280 B (125.466 MiB) / 2,657,448 B** | **266,351,552 `86b942dc…`** | **boots 60 Hz, 0 errors, 0 metadata warning** |

Final link: ELF 422,858,976 B `b17f8fae…`, `.text` 132,227,472 B, `.mono_aot_method_tables` 1,202,780 B,
`nm -u` 0, 81 module symbols, RomFS 83 files / 49,421,487 B, generated `aot_config.ini` `default_assembly =
/BakedMods.dll`; NRO **266,351,552 B** `86b942dc94226aedecd6facd4f070cf3e085b566ff9dc9db8903b32afa5632a5`
is 2,083,904 B under the NeXium 256 MiB cap and CALL26 headroom is 2,657,448 B (2.53 MiB).
Final module `.text`: CoreLib 20,447,056; Stardew Valley 25,037,384; StardewModdingAPI 4,778,768;
Newtonsoft 2,512,120; NPCMapLocations 2,147,376; ContentReaders 1,478,448; StardewMAPI.Nx.ModContent 1,139,264;
BakedMods 1,138,088; SMAPI.Toolkit 1,574,656; TMXTile 205,504; `0Harmony.dll` dropped (not referenced).
NeXium boot (isolated data root, 100 s): `presented=300 → 3900` at 60 Hz, 0 error lines, no `ErrorLogs/`,
80 Content opens, 36 `Mods/` opens, 36 `smapi-internal/` opens; `SMAPI 4.5.2 … on Nintendo Switch (AOT, no-JIT)`,
`Using baked mod catalog (1 entry).`, `Loaded 1 mods: NPC Map Locations 3.5.2 by Bouhm`, `Mods loaded and ready!`.
`assets/buildings.png` is decoded lazily when the map menu opens (not exercised in NeXium; hardware test).
NSP with embedded Content + `smapi-internal/` + `Mods/NPCMapLocations` data: `StardewMAPI-nx-0.1.0-mods-e2e.nsp`
690,424,024 B `109105a9…2ef94` (RomFS 3,682 files / 611,280,977 B; hactool GOOD; file-list parity 3,682/3,682).

### 8.4 Dry-run evidence (no AOT run)

- Vanilla (`--game-dir <244-DLL managed dir> --dry-run`): 15 roots selected **incl. `SkiaSharp.dll`**,
  `default-excluded=1` (`CPExtBmFont.dll` only), ILLink extra args `--keep-metadata parametername`.
- Mod build (`--extra-assemblies-dir <bake>/aot-inputs --extra-library-trim --dry-run`): 23 roots selected
  **without `SkiaSharp.dll`**, `default-excluded=2`, warning `excluding SkiaSharp.dll by default …`, ILLink
  extra args `--keep-metadata parametername --disable-opt ipconstprop`, `-x mod-extras-roots.xml` present.
- Mod build with the helper removed from the extras: `SkiaSharp.dll` stays selected (`default-excluded=1`).
- Explicit `--assemblies "Stardew Valley.dll,SkiaSharp.dll,…"` with extras: `SkiaSharp.dll` is a root again.
- `bash -n scripts/stage_aot.sh`, `bash -n scripts/stage_bake.sh`, `scripts/stage_aot.sh --help` (exit 0),
  `./scripts/stage_bake.sh --help` (exit 0, no shebang error), `scripts/aot-trim/mod-extras-roots.xml` parses.

### 8.5 Notes / limits

- Mods that call SkiaSharp directly (`SKIASHARP_REFERENCE` analyzer warning) are still unsupported: with the
  default exclusion their code is missing from the AOT image; include it explicitly in an
  `--assemblies`/`AOT_ASSEMBLIES` list to restore `SkiaSharp.dll`. The default only triggers when the bake
  staged `StardewMAPI.Nx.ModContent.dll` (SMAPI patched).
- The 901 zero-returning `libSkiaSharp` P/Invoke stubs in `pinvoke_stubs.c` (generated by `stage_patch.sh`
  from the managed set) are unchanged; they are unreferenced once `SkiaSharp.dll` is not AOT-compiled and are
  dropped by the link.
- `stage_bake.sh` had a UTF-8 BOM (bash printed a line-1 `#!/usr/bin/env` error when run directly); removed.
