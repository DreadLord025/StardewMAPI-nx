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
