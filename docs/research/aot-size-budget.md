# AOT size budget: where the bytes go and levers for 40-100 mod builds

Status: research (2026-12-21). Prototype measurements only; no repository source/script changes,
no commits. Scratch: `%TEMP%\opencode\aot-size-research\`. Existing artifacts under
`%TEMP%\opencode\final-builds\` were read only.

Question: future custom builds may carry 40-100 mods. What is the AOT `.text` / NRO size today,
what makes it that big, and which levers actually shrink it or fit more mods? Numbers below
separate **measured** results from **projections** (projections are marked "est.").

---

## 0. TL;DR

| Lever | Measured / estimated effect | Effort / risk |
|---|---|---|
| **Mono AOT dedup** (`dedup-skip` + one `dedup-include=aot-instances.dll` pass) | Measured on 29 of 81 modules (65.7% of AOT `.text`): `.text` 79.82 MB -> 44.20 MB (**-44.6%**), compiled methods 191,672 -> 102,999. Full-build est.: **AOT `.text` 121.5 MB -> ~56-60 MB**, ELF `.text` 132.2 MB -> ~70 MB, CALL26 headroom 2.5 MB -> ~60 MB. | Script changes in `stage_aot.sh` + launcher header entry; runtime code already present in `libmonosgen`; needs NeXium/hardware e2e boot test. Upstream .NET 8+ iOS/MAUI feature. |
| **`nodebug` AOT flag** (`--aot=...,nodebug`) | Measured on 9 modules: `.rodata` 28.75 MB -> 15.60 MB (**-45.7%**), `.text` unchanged, object size -38%, compile time -30-45%. Full-build est.: **AOT `.rodata` 71.5 MB -> ~39 MB (-32 MB)**; NRO 266.4 -> ~234 MB. | One token added to AOT flags. Stack traces lose file/line, EH/unwind/method names remain. Needs e2e boot/exception test. |
| **Dedup + nodebug** | Est. full build: AOT `.text` ~58 MB, AOT `.rodata` ~16 MB, NRO **266.4 -> ~150 MB**, ELF `.text` ~70 MB -> **~60 MB CALL26 headroom** (fits roughly 75-120 typical mods by CALL26, est.). | Both of the above. |
| **Lower trampoline pools** | Measured exact pool sizes in `System.Private.CoreLib.o`: 6.08 MB of `.text`, of which `nimt-trampolines=65536` is **3.67 MB** (`nrgctx` 0.46 MB, `gsharedvt` 0.11 MB, `ntrampolines` 1.84 MB). | Runtime exhaustion risk; must find pool minima on device (e.g. `nimt` can likely drop by >3 MB). |
| **More trimming/substitutions** | Net stack modules `Net.Http`+`Quic`+`Net.Security`+`Threading.Channels` = 8.80 MB baseline `.text`; `Data.Common` 1.11 MB; `TypeConverter` growth 1.25 MB. Much cheaper after dedup (their own methods are small; most of their text is duplicated generic instances). | ILLink substitutions/feature switches; moderate risk per feature. |
| `-Os`, LTO, `--gc-sections`, `--icf`, `--strip-debug`, `no-opt`, dropping `direct-*` | **No meaningful `.text` effect.** AOT objects are assembled directly by `aarch64-none-elf-as` from Mono-generated assembly as monolithic `.text`/`.rodata` per module; GCC `-Os`/LTO never run on them; ld.bfd has no ICF and `--gc-sections` is already on in `switch.specs`. | Not useful. |
| LLD thunks / layout (from `mods-link-budget.md`) | Removes the +/-128 MiB CALL26 structural limit but not code size; with dedup + nodebug the 105-module full-extras NRO est. drops from 325 MB to ~180-200 MB, i.e. potentially fits NeXium's 256 MiB loader region even without a NeXium change. | Needed only if 100+ large code mods exhaust the ~60 MB CALL26 headroom. |

The single most important finding: the current 121.5 MB of AOT `.text` is dominated by **value-type
generic instances that `--aot=full` duplicates in every module that references them** (e.g. a 9.7 KB
`System.Net.Quic.dll` with 40 real methods compiles 2,677 methods = 1.09 MB `.text`). Mono AOT
dedup (shipped in .NET 8 for iOS/MAUI) collapses those into one shared `aot-instances` module.

---

## 1. Sources and method

Read-only inputs (current final builds, 2026-12-21):

- `%TEMP%\opencode\final-builds\mods\work\build\aot\{aot-manifest.json,obj\*.o,trimmed\*.dll,logs\*}`
- `%TEMP%\opencode\final-builds\vanilla\work\build\aot\{aot-manifest.json,obj\*.o}`
- `%TEMP%\opencode\final-builds\mods\work\build\link\StardewMAPI-nx.{map,elf}` (+ vanilla map)
- `%TEMP%\opencode\final-builds\out\...\*.nro` (NRO headers)
- `%TEMP%\opencode\final-builds\logs\stage_aot_{mods,vanilla}.log`, `stage_link_*.log`,
  `inspect_link_mods.txt`
- docs: `mods-link-budget.md`, `stardew-aot-spike.md`

Tools/scripts written in scratch (`%TEMP%\opencode\aot-size-research\`):

- `analyze.py` - ELF section parser for AOT `.o` files and GNU ld map attribution.
- `syms.py`, `gaps.py`, `pools.py`, `plt_sum.py` - `.text` symbol sizes, gaps (trampoline pools), AOT PLT.
- `matrix.sh` / `dedup_sub2.sh` / `dedup_big.sh` / `dedup_skip_batch.sh` / `dedup29.sh` -
  `mono-aot-cross` flag and dedup experiments inside `stardewmapi-nx-toolchain:20260219-rel3`
  (single-module compiles and small-subset runs; no full 81-module rebuild was run).
- `refs\` - small `System.Reflection.Metadata` tool listing trimmed-DLL assembly references.
- `aot-compiler.c`, `aot-runtime.c` - upstream dotnet/runtime mono sources, used to confirm option
  and dedup semantics.

Reproduce one flag variant (inside the toolchain image, `/data` = read-only final-builds AOT dir):

```sh
SDK=/opt/mono-nx-sdk/dotnet_runtime
AOT=$SDK/artifacts/bin/mono/linux.x64.Debug/cross/linux-x64/libnx-arm64/mono-aot-cross
$AOT --path=/data/trimmed --path=$SDK/artifacts/bin/mono/libnx.arm64.Debug \
  --path=$SDK/artifacts/bin/runtime/net9.0-libnx-Debug-arm64 \
  --aot="full,static,direct-icalls,direct-pinvoke,nodebug,outfile=/work/x.o,tool-prefix=aarch64-none-elf-" \
  /data/trimmed/NPCMapLocations.dll
```

Absolute compile times in this report were taken while another build was running on the same host
(roughly 2x slower than the `stage_aot_*.log` baseline); relative sizes are exact.

---

## 2. Current size composition (mods build, NPCMapLocations 3.5.2, 81 modules)

### 2.1 NRO / ELF / RomFS

Mods NRO `266,352,624 B` (`out\StardewMAPI-nx-0.1.0-mods-romfs-sdroot.nro`), NRO header fields:
image size `0xCEDC000` = 216,907,776 B, text segment `0x7E1B000` (132,230,144 B), ro segment
`0x5005000` (83,906,560 B), data `0xBC000` (770,048 B); remainder after header is RomFS
+ alignment = 49,444,832 B (RomFS content 49,422,558 B / 83 files).

| Component | Bytes | Share of NRO |
|---|---:|---:|
| ELF `.text` (section; map sum 132,070,604) | 132,228,368 | 49.6% |
| ELF `.rodata` | 81,397,376 | 30.6% |
| ELF `.mono_aot_method_tables` | 1,202,788 | 0.5% |
| ELF `.data.rel.ro` + `.data` + `.bss` (bss not stored in NRO) | 5,815,488 | - |
| RomFS: `icudt77l.dat` | 31,895,376 | 12.0% |
| RomFS: 83 trimmed DLLs (metadata; `romfsDllBytes` 17,526,272 from manifest) | 17,527,182 | 6.6% |
| RomFS: `aot_config.ini` | 910 | - |
| Header/padding | ~28,000 | - |
| **NRO total** | **266,352,624** | 100% |

Vanilla NRO (`235,255,288 B`): 72 modules, AOT `.text` 104,230,392 B (manifest), ELF `.text` map
sum 114.8 MB, ELF `.rodata` map sum 69.3 MB (`SkiaSharp.dll` 2.43 MB `.text` included). ELF files
themselves are 422.9 MB (mods) / 371.7 MB (vanilla) because of ~200 MB of non-allocated
`.debug_*`/`.symtab`/`.rela` sections that are not in the NRO.

### 2.2 ELF segmentation by source (GNU ld map, mods build)

| Category | `.text` (B) | share | `.rodata` (B) | share |
|---|---:|---:|---:|---:|
| AOT objects (81 modules) | 121,501,096 | 92.00% | 71,511,920 | 87.86% |
| Vulkan turbo (`libvulkan.a`, expat, zstd) | 5,142,864 | 3.89% | 8,026,676 | 9.86% |
| `libmonosgen-2.0.a` + mono component stubs | 2,102,672 | 1.59% | 139,889 | 0.17% |
| ICU (`libicui18n.a`, `libicuuc.a`) | 1,573,672 | 1.19% | 370,270 | 0.45% |
| MonoGame runtime / SDL2 / FAudio | 1,242,980 | 0.94% | 363,054 | 0.45% |
| libc/libg/libstdc++/portlibs | 259,152 | 0.20% | 42,820 | 0.05% |
| libnx / launcher / System.*.Native / extra stubs | ~247,000 | 0.19% | ~940,000 | 1.15% |
| **Map total** (inspect `.text` = 132,228,368 incl. fill/align) | **132,070,604** | 100% | **81,389,000** | 100% |

Other sections (mods map): `.data.rel.ro` 507,392 B (Vulkan 376,816 / ICU 106,920 / MG 12,336),
`.data` 238,976 B (AOT 183,072), `.bss` 5,067,145 B (AOT 4,858,040, not in NRO file).
Non-AOT native code is ~10.6 MB `.text` + ~9.9 MB `.rodata`: fixed cost (Vulkan alone 13.2 MB).

### 2.3 AOT `.text` by ownership (mods build, manifest)

| Group | Modules | `.text` (B) | Share of AOT `.text` | Compiled methods |
|---|---:|---:|---:|---:|
| Game/third-party roots (14 root DLLs: `Stardew Valley`, `MonoGame.Framework`, `xTile`, `Lidgren.Network`, `StardewValley.GameData`, `GalaxyCSharp`, `Steamworks.NET`, `System.Data.HashFunction.Core`, `System.Data.HashFunction.xxHash`, `System.Data.HashFunction.Interfaces`, `TextCopy`, `BmFont`, `Microsoft.Extensions.DependencyInjection.Abstractions`, `ContentReaders`) | 14 | 40,400,048 | 33.2% | 89,754 |
| BCL/framework (`System.*`/`mscorlib`/`netstandard`/`Microsoft.Win32.*`, 59 modules incl. `CoreLib`) | 59 | 67,610,584 | 55.6% | 155,113 |
| SMAPI + mods extras (8 files, `extraTextBytes`) | 8 | 13,496,312 | 11.1% | 35,413 |
| **Total** (module sum 121,506,944; `totals.textBytes` from `size -A` 121,501,096; 5,848 B rounding) | **81** | **121,506,944** | 100% | **280,280 / 281,072** |

Largest single modules (`.rodata`/`.data.rel.ro` from the AOT `.o` section parse, baseline with
debug info; compiled = `compiled/total` from manifest):

| Module | `.text` (B) | `.rodata` (B) | `.data.rel.ro` | compiled | bytes/method |
|---|---:|---:|---:|---:|---:|
| `Stardew Valley.dll` | 25,037,384 | 11,029,602 | 201,956 | 46,469 / 46,492 | 539 |
| `System.Private.CoreLib.dll` | 20,447,056 | 8,853,558 | 163,144 | 36,582 / 37,127 | 559 |
| `System.Private.Xml.dll` | 5,848,320 | 3,464,392 | 62,168 | 14,901 / 14,901 | 393 |
| `StardewModdingAPI.dll` | 4,778,768 | 2,815,585 | 56,768 | 12,885 / 12,887 | 371 |
| `System.Text.RegularExpressions.dll` | 4,621,752 | 3,112,675 | 44,272 | 10,339 / 10,347 | 447 |
| `System.Linq.Expressions.dll` | 4,580,664 | 2,515,284 | 59,308 | 13,260 / 13,260 | 345 |
| `MonoGame.Framework.dll` | 4,123,440 | 2,374,611 | 52,928 | 12,280 / 12,358 | 336 |
| `System.Net.Http.dll` | 4,010,544 | 2,480,629 | 39,704 | 9,642 / 9,643 | 416 |
| `Newtonsoft.Json.dll` | 2,512,120 | 1,656,077 | 28,752 | 6,950 / 6,950 | 361 |
| `System.Net.Security.dll` | 2,471,856 | 1,685,554 | 25,836 | 6,189 / 6,189 | 399 |
| `NPCMapLocations.dll` | 2,147,376 | 1,464,981 | 24,436 | 5,722 / 5,722 | 375 |
| `System.Runtime.Numerics.dll` | 2,080,248 | 1,528,347 | 20,528 | 4,752 / 4,794 | 438 |
| `System.Linq.dll` | 1,923,352 | 1,464,257 | 19,108 | 4,621 / 4,629 | 416 |
| `System.Diagnostics.DiagnosticSource.dll` | 1,829,368 | 1,296,903 | 20,660 | 4,874 / 4,958 | 375 |
| `System.Private.Uri.dll` | 1,813,208 | 1,330,378 | 18,288 | 4,045 / 4,045 | 448 |
| `System.Net.Sockets.dll` | 1,747,344 | 1,253,042 | 17,876 | 4,642 / 4,642 | 376 |
| `System.Net.Primitives.dll` | 1,694,800 | 1,263,552 | 17,112 | 4,277 / 4,283 | 396 |
| `System.Collections.dll` | 1,628,288 | 1,246,442 | 16,596 | 4,165 / 4,165 | 391 |
| `System.Security.Cryptography.dll` | 1,624,576 | 1,176,874 | 16,672 | 4,408 / 4,408 | 369 |
| `System.Formats.Asn1.dll` | 1,593,864 | 1,205,259 | 16,188 | 3,938 / 3,938 | 405 |
| `SMAPI.Toolkit.dll` | 1,574,656 | 1,173,019 | 22,192 | 3,767 / 3,767 | 418 |
| `ContentReaders.dll` | 1,478,448 | 1,099,666 | 16,184 | 3,739 / 3,739 | 395 |
| `StardewValley.GameData.dll` | 1,440,464 | 1,041,115 | 15,640 | 3,958 / 3,958 | 364 |
| `Lidgren.Network.dll` | 1,423,424 | 1,042,474 | 15,064 | 3,550 / 3,550 | 401 |
| `xTile.dll` | 1,350,904 | 1,031,267 | 14,244 | 3,442 / 3,442 | 396 |
| `System.ComponentModel.TypeConverter.dll` | 1,271,544 | 949,637 | 13,044 | 3,202 / 3,202 | 397 |
| `System.Collections.Immutable.dll` | 1,261,600 | (see manifest) | - | 3,248 / 3,248 | 388 |
| `System.Net.NameResolution.dll` | 1,240,776 | 613,273 (nodebug) | - | 3,178 / 3,178 | 390 |
| `System.Collections.Concurrent.dll` | 1,225,104 | - | - | 2,968 / 2,968 | 413 |
| `System.Threading.Channels.dll` | 1,224,024 | 605,963 (nodebug) | - | 3,018 / 3,018 | 406 |
| `System.Data.HashFunction.Core.dll` | 1,219,744 | - | - | 3,080 / 3,080 | 396 |
| `TextCopy.dll` | 1,205,056 | - | - | 2,998 / 2,998 | 402 |
| `StardewMAPI.Nx.ModContent.dll` | 1,139,264 | - | - | 2,714 / 2,714 | 420 |
| `BakedMods.dll` | 1,138,088 | - | - | 2,766 / 2,766 | 411 |
| `System.Data.HashFunction.xxHash.dll` | 1,122,768 | - | - | 2,681 / 2,681 | 419 |
| `System.Data.Common.dll` | 1,110,208 | - | - | 2,729 / 2,729 | 407 |
| `System.Console.dll` | 1,107,552 | - | - | 2,770 / 2,770 | 400 |
| `System.Net.Quic.dll` | 1,089,736 | - | - | 2,677 / 2,677 | 407 |
| `GalaxyCSharp.dll` | 976,536 | - | - | 3,278 / 3,278 | 298 |
| `Steamworks.NET.dll` | 964,704 | - | - | 3,975 / 3,975 | 243 |
| `TMXTile.dll` | 205,504 | - | - | 604 / 604 | 340 |
| **All 81 modules** | **121,501,096** | **71,511,920** | **1,202,668** | **280,275 / 281,072** | **434** |

Small modules (`Microsoft.Win32.Primitives`, `System.Reflection.Emit*`, `System.Xml.*`,
`System.Runtime`, `netstandard`, etc., 30 modules) compile 0/0 methods and have a 32 B `.text`.

### 2.4 Vanilla vs mods

| Contribution to mods-build `.text` | Bytes |
|---|---:|
| Vanilla total (72 modules, includes `SkiaSharp.dll`) | 104,230,392 |
| minus `SkiaSharp.dll` (default-excluded in mod builds) | -2,432,200 |
| plus modules present only in the mods build: SMAPI stack `StardewModdingAPI` 4,778,768 + `Newtonsoft.Json` 2,512,120 + `NPCMapLocations` 2,147,376 + `SMAPI.Toolkit` 1,574,656 + `StardewMAPI.Nx.ModContent` 1,139,264 + `BakedMods` 1,138,088 + `TMXTile` 205,504 + `SMAPI.Toolkit.CoreInterfaces` 536 (= 13,496,312 extras) + BCL-only `System.Collections.Immutable` 1,261,600 + `System.Data.Common` 1,110,208 + `System.Net.Quic` 1,089,736 (= 16,957,856) | +16,957,856 |
| plus growth on shared modules (largest: `TypeConverter` +1,252,728; `Linq.Expressions` +547,632; `Net.Http` +392,080; `CoreLib` +220,872; `Linq` +86,720; `ObjectModel` +62,304; `Xml` +47,736; `Stardew Valley` +34,688; `Regex` +30,488; rest ~75,000) | +2,750,928 |
| plus `System.Buffers.dll` (32 B, vanilla only) | -32 |
| **Mods total** | **121,501,096** |

So the first mod (NPCMapLocations) adds ~19.7 MB `.text` versus a vanilla-minus-SkiaSharp build:
13.50 MB SMAPI/mod extras, 3.46 MB BCL modules pulled in only by the mod set, 2.75 MB growth of
shared BCL code. `ContentReaders.dll` is in both builds (game root via `--content-readers`).

### 2.5 What dominates: duplicated generic instances, PLT, trampoline pools

1. **`--aot=full` inflates every module with value-type generic instances it references.**
   `Compiled` counts exceed metadata method counts by 2-10x, and each module carries its own copy:
   - `System.Net.Quic.dll` trimmed = **9,728 B**, 11 types, 40 methods -> AOT compiles **2,677**
     methods = **1,089,736 B `.text`**; 40 own methods are 14,440 B, the other 2,637 are
     `System.SpanHelpers.*`, `System.Runtime.Intrinsics.Scalar<T>.*`, `uint.TryConvert...`,
     `System.Enum.*`, `System.ReadOnlySpan<T>.*` etc.
   - `System.Data.Common.dll` trimmed 19,456 B, 15 types, 93 methods -> 2,729 compiled, 1.11 MB.
   - `System.Threading.Channels.dll` trimmed 30,720 B, 129 methods -> 3,018 compiled, 1.22 MB.
   - `System.ComponentModel.TypeConverter.dll` trimmed 107,008 B, 522 methods -> 3,202 compiled, 1.27 MB
     (vanilla: 58 methods / 18 KB).
   - `TextCopy.dll` (29 KB desktop, 21.5 KB trimmed, 99 metadata methods) -> 2,998 compiled, 1.21 MB.
   - `NPCMapLocations.dll` (649 metadata methods) -> 5,722 compiled, 2.15 MB.
   - `Stardew Valley.dll` (18,414 metadata methods) -> 46,469 compiled, 25.04 MB.
   Sum over the 81 objects: 280,275 compiled methods vs 281,072 "total" (already including
   inflated instances), i.e. there is ~1.7x more code than the game's own IL.
2. **Trampoline pools inside `System.Private.CoreLib.o` `.text`** (zero-size label range
   `0xd50310..0x131c370`, measured): 6,078,464 B total (see section 7).
3. **AOT PLT** (`mono_aot_<module>_plt`, inside `.text`): 2,697,080 B over 81 modules
   (2.22% of AOT `.text`; largest: `Stardew Valley` 531,600; `CoreLib` 408,540; `Xml` 184,000;
   `SMAPI` 136,060; `Regex` 132,980; `Linq.Expressions` 127,400; `Net.Http` 117,680).
4. **AOT `.rodata` = 59% of AOT `.text`** (71.5 MB): method/class info, GOT data, exception/unwind
   tables, strings, and (until `nodebug`) the per-method debug info blob. In
   `NPCMapLocations.o` the `.rodata` blob is 1,271,821 B + tables 193,160 B; 581,152 B of the blob
   (40%) is sequence-point/line-number debug data.
5. **Method size distribution** (CoreLib `.text`, 61,169 sized symbols, sum 14.38 MB; the remainder
   of the 20.45 MB section is the trampoline pool region): median 80 B, mean 235 B, p90 472 B,
   p99 2,660 B; <=64 B: 26,863 syms/0.72 MB; 65-128: 12,433/1.17 MB; 129-256: 9,526/1.77 MB;
   257-512: 6,790/2.40 MB; 513-1024: 3,181/2.26 MB; 1025-4096: 2,141/3.98 MB; >4096: 235/2.07 MB.
   Largest: `mono_aot_corlib_plt` 408,540; `OpCodes..cctor` 16,348; `SpanHelpers.*<T>` 12-16 KB
   each; `NPCMapLocations` largest own methods 6-27 KB (`ModEntry.Entry` 6,180 B,
   `GenericModConfigMenuIntegration.Register` 26,324 B, `ModMapPage.DrawMarkers` 6,256 B).
   Whole-build average is 434 B/compiled method.

---

## 3. `mono-aot-cross` flag and toolchain experiments

`mono-aot-cross` (Mono 9.0.3.0 cross, non-LLVM) supports these `--aot=` options relevant to size
(from its own option table and `aot-compiler.c`): `full`, `static`, `direct-icalls`, `direct-pinvoke`,
`no-direct-calls`, `nodebug`, `no-opt`, `no-write-symbols`, `dedup-skip`, `dedup-include=<asm>`,
`ntrampolines=`, `nrgctx-trampolines=`, `nimt-trampolines=`, `ngsharedvt-trampolines=`,
`nftnptr-arg-trampolines=`, `nrgctx-fetch-trampolines=`, `nunbox-arbitrary-trampolines=`,
`threads=`, `mcpu=`, `mattr=`, `compile-in-child`, `temp-path=`. LLVM options fail: the SDK is
non-LLVM. `--optimize=`/`-O` is not accepted (cross runtime only supports `--aot`).

### 3.1 Flag matrix (measured; `full,static,direct-icalls,direct-pinvoke` = baseline)

`NPCMapLocations.dll`:

| Variant | compiled | `.text` B | `.rodata` B | object B | wall |
|---|---:|---:|---:|---:|---:|
| baseline | 5722/5722 | 2,147,376 | 1,464,981 | 8,838,040 | 5.8 s |
| + `nodebug` | 5722/5722 | 2,147,376 | **883,829** | 5,415,704 | 3.2 s |
| + `no-opt` | 5722/5722 | 2,147,376 | 1,464,981 | 8,838,040 | 3.8 s |
| + `nodebug,no-opt` | 5722/5722 | 2,147,376 | 883,829 | 5,415,704 | 2.2 s |
| `full,static` (no direct-*) | 5722/5722 | 2,147,496 | 1,464,997 | 8,779,920 | 4.2 s |
| `full,static,direct-pinvoke` | 5722/5722 | 2,147,496 | 1,464,997 | 8,779,920 | 3.2 s |
| `full,static,direct-icalls` | 5722/5722 | 2,147,376 | 1,464,981 | 8,838,040 | 3.3 s |
| + `no-write-symbols` | 5722/5722 | 2,147,376 | 1,464,981 | 7,234,144 | 4.0 s |
| + `threads=4` | 5722/5722 | 2,147,456 | 1,465,029 | 8,838,168 | 3.3 s |

`System.ComponentModel.TypeConverter.dll`: baseline 1,271,544 / 949,637; `no-opt` identical
(4,909,336 B object); `full,static` +120 B `.text`.

### 3.2 `nodebug` (rodata / object / time only; `.text` byte-identical)

`nodebug` skips `mono_debug_serialize_debug_info` in `emit_exception_debug_info`
(`aot-compiler.c` ~L7750). The per-method sequence-point/source-position blob in `.rodata` and the
assembler `.debug_*` sections disappear; exception clauses, unwind info, GC maps, method names and
class info are unchanged. Measured (compiled with the same flags plus/minus `nodebug`):

| Module | `.text` B (both) | `.rodata` baseline | `.rodata` nodebug | saved | % | object B | wall s |
|---|---:|---:|---:|---:|---:|---:|---|
| `NPCMapLocations.dll` | 2,147,376 | 1,464,981 | 883,829 | 581,152 | 39.7% | 8,838,040 -> 5,415,704 | 5.8 -> 3.2 |
| `System.Private.Xml.dll` | 5,853,488 | 3,466,846 | 1,758,382 | 1,708,464 | 49.3% | 21,773,528 -> 13,461,296 | 11.8 -> 6.5 |
| `StardewModdingAPI.dll` | 4,778,768 | 2,815,585 | 1,765,825 | 1,049,760 | 37.3% | 20,426,072 -> 12,242,328 | 9.4 -> 9.1 |
| `Newtonsoft.Json.dll` | 2,512,120 | 1,656,077 | 968,725 | 687,352 | 41.5% | 9,818,320 -> 6,136,536 | 7.8 -> 5.0 |
| `System.ComponentModel.TypeConverter.dll` | 1,271,544 | 949,637 | 577,221 | 372,416 | 39.2% | 4,909,336 -> 3,170,520 | 2.8 -> 4.2 |
| `Stardew Valley.dll` | 25,038,064 | 11,030,186 | 5,307,018 | 5,723,168 | 51.9% | 81,891,864 -> 52,556,768 | 58 -> 39 |
| `MonoGame.Framework.dll` | 4,123,440 | 2,374,611 | 1,360,251 | 1,014,360 | 42.7% | 16,128,136 -> 9,752,232 | 7.9 -> 7.0 |
| `System.Linq.Expressions.dll` | 4,580,664 | 2,515,284 | 1,546,172 | 969,112 | 38.5% | 18,090,512 -> 11,020,080 | 12.8 -> 6.3 |
| `System.Net.Http.dll` | 4,010,544 | 2,480,629 | 1,437,093 | 1,043,536 | 42.1% | 15,710,976 -> 9,880,336 | 6.6 -> 8.0 |
| **9-module total** | | **28,753,836** | **15,604,516** | **13,149,320** | **45.7%** | | |

Full-build projection: 71.51 MB AOT `.rodata` x 0.457 = **~32.7 MB saved** (range 26-33 MB from
the 37-52% per-module ratios) -> AOT `.rodata` ~38.8 MB; NRO 266.35 MB -> **~234 MB**; `.text` and
CALL26 headroom unchanged. Build time and object size drop by ~30-45%.

Risk: stack traces lose source file/line numbers (method names/offsets still resolve; EH and
unwind are unaffected). The Harmony path in this port is a baked facade + reflection bridge and
does not read AOT line tables. Needs one e2e boot + forced-exception check.

### 3.3 Compiler/linker options that do NOT help

- **GCC `-Os` / `-O2` / `-flto`**: AOT code generation is done by Mono's JIT backend inside
  `mono-aot-cross`; the tool emits assembly and invokes `aarch64-none-elf-as` directly
  (`Executing the native assembler: "aarch64-none-elf-as" -o .../X.o.pending /tmp/mono_aot_*`).
  No GCC/C flags apply to AOT objects; LTO is inapplicable (objects are already machine code).
- **`--gc-sections`**: already passed by `libnx/switch.specs`; each AOT `.o` has one monolithic
  `.text` and one `.rodata`, fully referenced, so nothing is collected from AOT objects.
- **ICF (`--icf=all`)**: GNU ld.bfd 2.45 (the only linker in the image; no gold, no lld) has no
  ICF. Even with lld/gold, whole-section folding can only merge the identical 32 B stub `.text`
  of zero-method facade modules (negligible).
- **`--strip-debug` / `-s` / `--no-write-symbols`**: NRO is built from PT_LOAD segments, so
  `.debug_*`/`.symtab`/`.strtab` never reach the NRO; only ELF size, link time and disk change.
  `no-write-symbols` cut a 2.15 MB `.text` object 8.84 -> 7.23 MB with zero `.text`/`.rodata` change.
- **`no-opt`**: zero effect (identical sizes/bytes).
- **Dropping `direct-icalls`/`direct-pinvoke`** (`full,static`): +120 B `.text` on
  `NPCMapLocations`/`TypeConverter` (slightly larger, not smaller); also would need the non-direct
  icall/pinvoke runtime paths. Not useful.
- **`threads=N`**: no size effect (minor nondeterminism, +80 B); could shorten build time.
- **`mcpu=`/`mattr=`**: only `native`/`generic` and feature toggles, not a size lever.

### 3.4 Mono AOT dedup (`dedup-skip` / `dedup-include=aot-instances.dll`) - measured

Mono has an AOT dedup pass for exactly the generic-instance duplication above (upstream .NET 8
feature, used by iOS/MAUI; `aot-runtime.c` contains `mono_aot_can_dedup`, `find_aot_method`,
`container_amodule`/`load_container_amodule` and `libmonosgen-2.0.a` in the mono-nx SDK contains
all of them). Semantics (confirmed in `aot-compiler.c` and by prototype):

- Dedupable methods = inflated generic instances that are not already fully shared
  (`!mono_method_is_generic_sharable_full`), non-private instantiations, plus some wrappers.
- **Pass 1**: compile every trimmed DLL with `dedup-skip` as usual. Dedupable methods are not
  emitted; callers keep GOT/PLT references.
- **Pass 2**: one `mono-aot-cross` invocation with **all** trimmed DLLs **plus an empty
  `aot-instances.dll`**, flags `...,dedup-include=aot-instances.dll`, no `outfile=` (outputs are
  written next to the inputs as `<input>.o`; only `aot-instances.dll.o` is actually emitted).
  Normal assemblies are scanned in DEDUP_COLLECT phase (methods compiled in memory, object
  discarded); the last assembly (`aot-instances.dll`) is DEDUP_EMIT and emits every collected
  method once, with the module flag `MONO_AOT_FILE_FLAG_EAGER_LOAD`.
- **Runtime**: the launcher must call `mono_aot_register_module(&mono_aot_module_aot_instances_info)`.
  `mono_aot_register_module` records the EAGER_LOAD module name as `container_assm_name`; when a
  skipped method is first needed, `find_aot_method` looks it up by method hash in that container
  module (a fake `MonoAssembly/MonoImage` is created; `aot-instances.dll` need not exist on
  RomFS).
- `aot-instances.dll` was generated with `dotnet <sdk>/Roslyn/bincore/csc.dll -nostdlib+
  -noconfig -target:library -out:aot-instances.dll empty.cs` (2,560 B, 0 methods). The toolchain
  image has `dotnet` and Roslyn at `/usr/local/dotnet/sdk/{9.0.102,11.0.101}/Roslyn/bincore/csc.dll`.

Prototype results (`nodebug` in both passes):

**A. 8 small BCL modules** (`Net.Quic`, `Data.Common`, `Net.NetworkInformation`,
`Threading.Channels`, `Net.NameResolution`, `ObjectModel`, `Collections.Specialized`,
`Collections.NonGeneric`):

| | `.text` B | `.rodata` B |
|---|---:|---:|
| baseline (individual, nodebug) | 4,782,944 | 2,326,325 |
| pass 1 dedup-skip total (8 objects) | 309,664 | 104,851 |
| pass 2 `aot-instances.dll.o` (3,172 compiled / 3,207 added) | 1,241,776 | 616,477 |
| **combined** | **1,551,440 (-67.6%)** | **721,328 (-69.0%)** |

Per module pass 1: `Net.Quic` 1,089,736 -> 3,808; `Data.Common` 1,110,208 -> 31,896;
`Threading.Channels` 1,224,024 -> 99,016; `Net.NameResolution` 1,240,776 -> 62,864;
`ObjectModel` 63,192 -> 58,112; `Specialized` 14,992 -> 14,568; `NonGeneric` 37,456 -> 36,840;
`NetworkInformation` 2,560 -> 2,560.

**B. 29 modules** (6 large: `Stardew Valley`, `StardewModdingAPI`, `System.Private.Xml`,
`NPCMapLocations`, `Newtonsoft.Json`, `System.Linq.Expressions`; plus 23 game/BCL modules listed in
section 2.3). These 29 modules are 79,824,600 B `.text` and 47,418,291 B `.rodata` (debug) of the
81-module build (65.7% / 66.3%).

| | `.text` B | `.rodata` B | compiled methods |
|---|---:|---:|---:|
| baseline (manifest / nodebug measured) | 79,824,600 | 47,418,291 (debug); ~26.4 MB with nodebug (est.) | 191,672 |
| pass 1 dedup-skip (nodebug) | 31,149,360 | 5,380,755 | 63,528 |
| pass 2 `aot-instances.dll.o` (39,471 compiled, 44,408 added) | 13,046,056 | 4,898,771 | 39,471 |
| **combined (dedup + nodebug)** | **44,195,416 (-44.6%)** | **10,279,526 (-78% vs debug baseline; -61% vs nodebug baseline)** | **102,999 (-46%)** |

Per-module pass 1 (dedup-skip, nodebug), baseline -> skip `.text` / skip `.rodata`:

| Module | baseline `.text` | dedup-skip `.text` | dedup-skip `.rodata` | compiled (baseline -> skip) |
|---|---:|---:|---:|---|
| `Stardew Valley.dll` | 25,037,384 | 16,370,488 | 2,149,515 | 46,470 -> 19,690 |
| `StardewModdingAPI.dll` | 4,778,768 | 1,238,696 | 326,122 | 12,885 -> 3,179 |
| `System.Private.Xml.dll` | 5,848,320 | 3,398,872 | 607,668 | 14,905 -> 8,968 |
| `NPCMapLocations.dll` | 2,147,376 | 264,480 | 64,967 | 5,722 -> 775 |
| `Newtonsoft.Json.dll` | 2,512,120 | 995,752 | 238,880 | 6,950 -> 2,835 |
| `System.Linq.Expressions.dll` | 4,580,664 | 1,485,424 | 384,672 | 13,260 -> 4,838 |
| `MonoGame.Framework.dll` | 4,123,440 | 2,006,240 | 391,307 | 12,280 -> 6,656 |
| `System.ComponentModel.TypeConverter.dll` | 1,271,544 | 177,888 | 38,081 | 3,202 -> 518 |
| `System.Net.Security.dll` | 2,471,856 | 729,792 | 179,358 | 6,189 -> 1,813 |
| `System.Net.Sockets.dll` | 1,747,344 | 381,824 | 93,159 | 4,642 -> 1,070 |
| `System.Net.Primitives.dll` | 1,694,800 | 135,336 | 33,338 | 4,277 -> 354 |
| `System.Private.Uri.dll` | 1,813,208 | 165,360 | 29,937 | 4,045 -> 285 |
| `System.Security.Cryptography.dll` | 1,624,576 | 319,640 | 77,168 | 4,408 -> 1,037 |
| `System.Collections.dll` | 1,628,288 | 180,104 | 77,447 | 4,165 -> 552 |
| `System.Runtime.Numerics.dll` | 2,080,248 | 425,904 | 104,446 | 4,752 -> 750 |
| `System.Collections.Concurrent.dll` | 1,225,104 | 111,328 | 40,341 | 2,968 -> 291 |
| `TextCopy.dll` | 1,205,056 | 101,528 | 31,776 | 2,998 -> 300 |
| `System.Data.HashFunction.Core.dll` | 1,219,744 | 92,032 | 28,712 | 3,080 -> 297 |
| `System.Data.HashFunction.xxHash.dll` | 1,122,768 | 37,416 | 6,409 | 2,681 -> 46 |
| `GalaxyCSharp.dll` | 976,536 | 931,480 | 145,085 | 3,278 -> 3,165 |
| `Steamworks.NET.dll` | 964,704 | 780,816 | 170,150 | 3,975 -> 3,518 |
| `xTile.dll` | 1,350,904 | 108,984 | 19,059 | 3,442 -> 374 |
| `StardewValley.GameData.dll` | 1,440,464 | 63,152 | 19,672 | 3,958 -> 521 |
| `Lidgren.Network.dll` | 1,423,424 | 267,008 | 43,716 | 3,550 -> 737 |
| `ContentReaders.dll` | 1,478,448 | 149,376 | 32,550 | 3,739 -> 347 |
| `StardewMAPI.Nx.ModContent.dll` | 1,139,264 | 42,832 | 6,443 | 2,714 -> 42 |
| `BakedMods.dll` | 1,138,088 | 48,360 | 8,099 | 2,766 -> 109 |
| `SMAPI.Toolkit.dll` | 1,574,656 | 74,440 | 18,719 | 3,767 -> 233 |
| `TMXTile.dll` | 205,504 | 64,808 | 13,959 | 604 -> 228 |

Notes: the 6-module large subgroup alone saves only 21.5% `.text` (unique pool 11.49 MB vs
21.15 MB removed); the small/facade-heavy modules are where dedup is most dramatic (78.8% of
their `.text` removed). The unique `aot-instances` pool grew only 11.49 -> 13.05 MB when going
from 6 to 29 modules, i.e. duplication shared across modules is nearly free.

Collect/emit pass took 27 s for the 29 modules (plus 28 s pass 1 for the 6 large + ~23 s pass 1
for the 23 others), roughly equal to the baseline individual compile time of the same modules
under the same host load (collect skips assembler and object emission, pass 1 compiles far fewer
methods).

**Full-build projection (est.)**:

- Remaining 52 modules: 41,676,496 B `.text` (largest: `CoreLib` 20.45 MB, `Regex` 4.62 MB,
  `Net.Http` 4.01 MB, `Linq` 1.92 MB, `DiagnosticSource` 1.83 MB, `Asn1` 1.59 MB, then 1-1.3 MB
  modules). Four already measured among them lose 92-99.6% in pass 1 (`Quic`, `Data.Common`,
  `Channels`, `NameResolution`, 4.66 MB -> 0.20 MB); the rest are estimated to leave ~8-11 MB
  dedup-skip text, plus ~2-4 MB of new unique instances in `aot-instances`.
- **AOT `.text`: ~56-60 MB** (measured 29-module 44.20 MB + remaining ~12-15 MB) vs 121.50 MB,
  **-52% (est.)**.
- **AOT `.rodata` (with nodebug): ~15-17 MB** vs 71.51 MB, **-77% (est.)**.
- Method tables `.data.rel.ro`: ~1.20 MB -> ~0.45 MB (est., method count 280k -> ~155k).
- ELF `.text` ≈ 10.57 MB native + 58 MB AOT + tables ≈ **~69-72 MB** -> CALL26 max displacement
  ~70 MB -> **~60 MB headroom** below 128 MiB (vs 2.53 MiB now). Caveat: the 128 MiB limit is on
  the distance from method tables (placed after `.text`) to the farthest method; 60 MB headroom
  holds as long as method tables stay right after `.text` as in `aot-method-tables.ld`.
- NRO image ≈ 10.57 native text + 58 AOT text + 9.9 native rodata + 16 AOT rodata + tables +
  data ≈ **~96-105 MB**; + RomFS 49.4 MB -> **NRO ~146-155 MB** (vs 266.35 MB).

**Caveats/risks**: not yet tested end-to-end on NeXium/hardware. Upstream feature is production
on iOS/MAUI (.NET 8+) and the runtime symbols are present in `libmonosgen-2.0.a`, but our build
is a Debug mono-nx static-AOT image; the launcher must register `aot-instances` (EAGER_LOAD).
`stage_aot.sh`'s `Compiled: X/Y` checks still pass for `dedup-skip` modules (counts are non-zero,
just smaller), and pass 2 must be parsed separately. Any mod using value-type generics benefits
transparently; `aot-instances.dll` is not needed in RomFS.

---

## 4. Trimming / configuration levers (what remains, and how much)

Current `--minimal-aot-inputs` + `--extra-library-trim` already drop optional SMAPI deps
(`Mono.Cecil*`, `Pathoschild.Http.Client`, `Markdig`, `System.Net.Http.Formatting`,
`Newtonsoft.Json.Bson`, ...), substitute Newtonsoft DataSet/DataTable/XmlNode/dynamic, and drop
`0Harmony.dll` when no mod references it. Remaining opportunities (TRX `.text` in the current
mods build; post-dedup cost is much smaller because most of each module is duplicated generic
instances - compare the dedup-skip numbers in section 3.4):

| Candidate | Modules affected | current `.text` | post-dedup cost (measured/est.) | Risk / verification |
|---|---|---:|---:|---|
| Stub `System.Private.Xml` HTTP download path (`XmlUrlResolver`/`XmlDownloadManager` -> `HttpClient`) | `System.Net.Http` 4,010,544; `System.Net.Quic` 1,089,736; `System.Net.Security` 2,471,856; `System.Threading.Channels` 1,224,024 (**8.80 MB**) | 8.80 MB | ~1-2 MB (own methods; instances shared) | URL-based schema/XInclude fetch unsupported; save/config XmlSerializer unaffected; verify `Net.Security`/`Asn1` drop |
| Stub Newtonsoft `BinaryConverter` SqlBinary branch | `System.Data.Common` 1,110,208 | 1.11 MB | ~32 KB own + shared pool | JSON binary-of-SqlBinary unsupported (already niche) |
| System.Linq.Expressions feature switches `CanCompileToIL=false`, `CanEmitObjectArrayDelegate=false`, `CanCreateArbitraryDelegates=false`, `RuntimeFeature.IsDynamicCodeSupported=false` (ILLink `--feature`) | `System.Linq.Expressions` 4,580,664 (+ callers) | up to 4.58 MB | est. 0.5-1.5 MB (MAUI blog: -4.3% from DynamicCodeSupported alone; no-JIT runtime cannot compile expressions anyway) | verify Newtonsoft/SMAPI paths; aligns with existing AOT hazards (`Expression.Compile` unsupported) |
| Stub Newtonsoft `TypeDescriptor.GetConverter` / TypeConverter uses | `System.ComponentModel.TypeConverter` 1,271,544 | 1.27 MB | ~0.18 MB own | config/JSON conversion of exotic types |
| Remove multiplayer/Lidgren/Steam/Galaxy if not wanted | `Lidgren.Network` 1.42 MB, `Steamworks.NET` 0.96, `GalaxyCSharp` 0.98, `Net.Sockets`/`Net.NameResolution`/`DiagnosticSource` | up to ~4-6 MB | ~1.7 MB own | breaks MP/Steam/Galaxy code paths; not recommended for general builds |
| `--minimal-aot-inputs` (already default for CLI mod builds) | excludes 6 optional SMAPI DLLs | 0 B AOT | 0 | none (TMXTile kept) |
| `--extra-library-trim` (already default) | drops `0Harmony`, Cecil, Markdig, etc. | already not compiled | - | none for configs using supported JSON subset |
| Content-only mods (CP/AT/maps/assets, no DLL) | - | **0 AOT** | 0 | only RomFS/data size and load time |

SkiaSharp (`2,432,200` `.text` + ~2.7 MB `.rodata` + 9.87 MB object) is already default-excluded
in mod builds when the ModContent helper is staged; mods referencing SkiaSharp remain unsupported
(analyzer gate `SKIASHARP_REFERENCE`). ICU data `icudt77l.dat` is 31.9 MB of the 49.4 MB RomFS:
subsetting ICU data or invariant-globalization would cut NRO/NSP size (NRO file includes RomFS),
but does nothing for CALL26 or AOT code; not evaluated here.

---

## 5. Trampoline pool cost (in `System.Private.CoreLib.o` `.text`)

Measured from the existing `System.Private.CoreLib.o` (zero-size labels between `.text` offset
0x0d50310 and 0x131c370; each pool entry is 28 B except IMT 56 B):

| Pool option (stage_aot default) | Symbol range | bytes |
|---|---|---:|
| `ntrampolines=65536` | `specific_trampolines` 0xd50310..0xf10310 | 1,835,008 |
| `nrgctx-trampolines=16384` | `static_rgctx_trampolines` 0xf10320..0xf80320 | 458,752 |
| `nimt-trampolines=65536` | `imt_trampolines` 0xf80330..0x1300330 | **3,670,016** |
| `ngsharedvt-trampolines=4096` | `gsharedvt_arg_trampolines` 0x1300340..0x131c340 | 114,688 |
| `nftnptr-arg-trampolines=2048` | `ftnptr_arg_trampolines` (start == end) | 0 (not emitted) |
| `nunbox-arbitrary-trampolines=4096` | `unbox_arbitrary_trampolines` (start == end) | 0 (not emitted) |
| **Total** | | **6,078,464** |

The pools are fixed `.text` in CoreLib and therefore consume CALL26 headroom and NRO size
directly. `ntrampolines=65536` was raised because mono's default 4096 was exhausted during
reflection XNB content load (comment in `stage_aot.sh`). The other three large pools were set
defensively; `nimt-trampolines=65536` alone is 3.67 MB (56 B/entry) and is almost certainly
massively over-provisioned. Lowering `nimt` to e.g. 1024-4096 saves ~3.4-3.6 MB; tuning `nrgctx`
and `gsharedvt` down saves up to another ~0.57 MB; `ntrampolines` could likely be tuned below
65536 as well (every 4096 entries = 114,688 B). Runtime pool-exhaustion behaviour must be
verified on device/NeXium (instrument allocation counters or bisect the pool size while loading
content/saves). This stacks with dedup + nodebug.

---

## 6. Per-mod AOT cost and capacity for 40-100 mods

Measured anchor: `NPCMapLocations 3.5.2` (`NPCMapLocations.dll` 130,048 B, 63 types, 649
metadata methods, 5,722 compiled):

- Current pipeline (pre-dedup): 2,147,376 B `.text` (375 B/method), 1,464,981 B `.rodata`
  (883,829 with nodebug), 24,436 B `.data.rel.ro`, 8.84 MB object, ~1-6 s AOT. That is ~1.8% of
  the 121.5 MB AOT `.text` budget for one small mod; the fixed SMAPI host stack (SMAPI 4.78 +
  Newtonsoft 2.51 + Toolkit 1.57 + ModContent 1.14 + BakedMods 1.14 + TMXTile 0.21 MB) adds
  13.50 MB once, plus 2.75 MB BCL growth.
- After dedup + nodebug: 264,480 B own `.text` (775 compiled methods) + 64,967 B own `.rodata`
  + its unique contribution to `aot-instances` (mostly shared with game/BCL; worst case ~1.9 MB
  if every dedupable instance were new, typically far less). Typical incremental cost per
  additional mod: **~0.3-0.8 MB `.text` + ~0.05-0.15 MB `.rodata` + ~0.01 MB tables** (est.).

Capacity estimates (current pipeline vs dedup+nodebug; **estimates** pending a full build):

| Build | `.text` | ELF `.text` | CALL26 headroom | NRO bytes | Typical code mods that fit |
|---|---:|---:|---:|---:|---|
| Current (81 modules, NPCMapLocations) | 121.5 MB | 132.2 MB | 2.53 MiB | 266.35 MB (2.0 MiB under NeXium 256 MiB) | **~0-1** (both CALL26 and NeXium cap bind) |
| + `nodebug` only | 121.5 MB | 132.2 MB | 2.53 MiB | ~234 MB | ~1-2 (CALL26 binds) |
| + dedup + nodebug | ~58 MB | ~70 MB | ~60 MB | ~150 MB | **~75-120 typical mods by CALL26** (60 MB / 0.5-0.8 MB); NRO ~150 + 0.5-1 MB/mod = ~170-250 MB at 40-100 mods; NeXium 256 MiB cap may bind near 100 heavy mods, hardware/NSP has no such constant |
| + dedup + nodebug + LLD thunks (if needed) | ~58 MB + mods | no CALL26 limit | n/a | same | up to NSP/hardware memory limits (100 code mods est. +50-90 MB NRO; NSP ExeFS compressed) |
| Any number of content-only mods (CP/AT/assets) | 0 | 0 | 0 | RomFS data only | unbounded by AOT; only NSP size/RAM/load time |

Important nuance: 40-100 mods means 40-100 separate mod DLLs, each of which is a root assembly
(ILLink keeps all members) and each adds its own methods + unique generic instances. Mods that
pull extra frameworks (Harmony facade, Pathoschild.Http, Mono.Cecil, Newtonsoft extensions,
SkiaSharp) add those modules' cost once each (e.g. SkiaSharp +2.4 MB `.text`). Ordering: extras are
AOT-compiled after game roots (CoreLib first); with dedup the `aot-instances` module must also be
registered. Analyzer gates already exist for `SKIASHARP_REFERENCE`; a similar gate for mods that
need trimmed features (Xml URL download, JSON DataSet/Xml/dynamic/SqlBinary, dynamic
Expression.Compile) prevents surprises with `--extra-library-trim`.

Practical guidance for users (until a dedup build ships): with the current pipeline there is
essentially **no room for more code mods** (1.99 MiB NRO margin, 2.53 MiB CALL26 margin);
content-only mods work unchanged. After dedup+nodebug the CALL26 budget supports roughly 75-120
typical code mods; for 100 heavy code mods expect ~+50-90 MB NRO (still under NeXium's 256 MiB
only if mods are small and no large frameworks are added; a NeXium `code_size` bump or LLD
thunks covers the top end).

---

## 7. Recommended repo changes (ranked, for the coordinator)

Not applied here (research scope: only this document was created). Exact patch sketches:

1. **`nodebug` in default AOT flags** (trivial, low risk, ~-32 MB NRO):
   - `scripts/stage_aot.sh`: default `AOT_FLAGS="full,static,direct-icalls,direct-pinvoke,nodebug"`
     (update usage/header text; `AOT_FLAGS` override remains possible). Also update
     `scripts/README.md` note. No other pipeline change.
   - Expected: `.text` unchanged, AOT `.rodata` -45%, object size -38%, build time -30-45%,
     NRO -32 MB. Verify with one NeXium boot + an intentional exception/shutdown stack trace
     (expect `at Type.Method(...)` without file:line; no `TypeLoad`/`MissingMethod` errors).

2. **Mono AOT dedup in `stage_aot.sh`** (biggest lever; medium effort, needs e2e verification):
   - Generate `<aot-dir>/dedup-inputs/aot-instances.dll` (2.5 KB, empty): `dotnet <sdk>/Roslyn/bincore/csc.dll -nologo -nostdlib+ -noconfig -target:library -out:.../aot-instances.dll empty.cs`
     (SDK has Roslyn under `/usr/local/dotnet/sdk/*/Roslyn/bincore/csc.dll`; or commit a tiny
     generated DLL under `scripts/aot-trim/` if generating is undesirable).
   - Pass 1 (existing loop): append `,dedup-skip` to `AOT_EFFECTIVE_FLAGS` (or to each
     `--aot=` argument) for every trimmed module; keep object naming/log parsing unchanged
     (`Compiled: X/Y` still non-zero).
   - Pass 2 (after the loop, before header/manifest): copy `trimmed/*.dll` + `aot-instances.dll`
     into a writable `<aot-dir>/dedup-inputs/` dir; run one
     `mono-aot-cross --path=<dedup-inputs> --path=<CoreLib> --path=<framework>
     --aot=<flags without dedup-skip>,dedup-include=aot-instances.dll,tool-prefix=... <all trimmed dlls> aot-instances.dll`
     with **no `outfile=`** and cwd `<dedup-inputs>`; expect `<dedup-inputs>/aot-instances.dll.o`,
     log `Adding N dedup-ed methods.` + `Compiled: X/Y` + `Linking symbol:
     'mono_aot_module_aot_instances_info'`. Move it to `build/aot/obj/aot-instances.dll.o`
     (no spaces in name). Delete `dedup-inputs` if desired.
   - Registration: append `mono_aot_module_aot_instances_info` to `aot-modules.txt` /
     `mono_aot_modules.h` (after CoreLib is fine; all `mono_aot_register_module` calls happen at
     startup; the EAGER_LOAD flag is read from module info). Do not add `aot-instances.dll` to
     RomFS or to the MVID/SHA trim validation list (runtime uses a fake assembly for the
     container module). Record `aot-instances.dll.o` as module `aot-instances` in
     `aot-manifest.json` totals so the budget reflects it.
   - Expected: AOT `.text` 121.5 -> ~56-60 MB (est.), AOT `.rodata` with nodebug 71.5 -> ~16 MB,
     NRO 266 -> ~150 MB, CALL26 headroom 2.5 -> ~60 MB; build time roughly unchanged.
   - Verification plan: full stage on NPCMapLocations first (it has value-type generics in
     BakedMods/SMAPI/game), check link `nm -u` 0, then NeXium boot to `presented` loop + load a
     mod + exercise save/load and a value-type generic path (e.g. `List<int>`/`Span<int>`
     operations, JSON config load, XNB content load). Then test a second mod with heavier
     value-type generics (e.g. Harmony-using or data-structure heavy mod).

3. **Tune trampoline pools** (small effort, up to ~-4.2 MB `.text`):
   - `stage_aot.sh` defaults: lower `nimt-trampolines=65536` first (each 1024 entries = 57,344 B;
     1024 saves ~3.61 MB), then `nrgctx-trampolines` (16384 -> smaller saves up to 0.46 MB),
     `ngsharedvt-trampolines` (4096 -> smaller, up to 0.11 MB). Measure actual runtime pool usage
     (or bisect on device/NeXium with content load + saves + mods); keep `ntrampolines=65536`
     unless a lower value is proven (4096 was exhausted during XNB load).

4. **Optional trimming/follow-ups** (test each with ILLink + AOT on the affected module):
   - Stub `System.Private.Xml` HTTP download path -> drop Net.Http/Quic/Security/Channels
     (8.80 MB current `.text`, much less after dedup).
   - Stub Newtonsoft `BinaryConverter` SqlBinary branch -> drop `System.Data.Common`.
   - Add ILLink feature switches for `System.Linq.Expressions` and `RuntimeFeature.IsDynamicCodeSupported`.
   - Evaluate ICU data subsetting for NRO/NSP size (RomFS, not CALL26).

5. **Only if needed beyond dedup (large tiers)**: LLD + thunks (removes CALL26 limit) and/or
   NeXium `code_size` bump for emulator; both already documented in `mods-link-budget.md`.

---

## 8. Limits, open questions, interaction with LLVM AOT research

- **Measured vs projected**: dedup and `nodebug` effects on the 29-module subset (65.7% of AOT
  `.text`) are measured directly with the real toolchain and trimmed DLLs. Full-build `.text`/NRO
  numbers are extrapolations; a full stage run is needed for exact totals and hashes.
- **Not verified at runtime**: both `nodebug` and dedup need NeXium + hardware verification
  (exception handling, stack traces, value-type generic code resolved from `aot-instances`,
  Harmony facade, save/load). The dedup runtime code exists in `libmonosgen-2.0.a`
  (`mono_aot_can_dedup`, `container_amodule`, `find_aot_method`, `load_container_amodule`) and is
  upstream production on iOS/MAUI, but mono-nx is a Debug static-AOT build.
- **CALL26 limit is structural**: no codegen flag changes it; only smaller `.text` (dedup,
  pool tuning, trimming) or a linker/layout change (LLD thunks, already prototyped in
  `mods-link-budget.md`) changes the displacement budget. `nodebug` does not help CALL26 at all.
- **NeXium 256 MiB loader cap** is an emulator constant (`BootConfig::new` `code_size`), not a
  hardware/NSP limit; NRO includes RomFS (ICU data 31.9 MB), so RomFS size counts toward the
  emulator cap. Dedup+nodebug drops the NRO well under it.
- **LLVM AOT research (separate doc)**: LLVM is unavailable in mono-nx SDK rel-3 so it is not an
  option for current builds; conceptually LLVM changes per-method code size (could reduce `.text`
  per method, affecting NRO and CALL26) but would not remove cross-module duplication (dedup is
  orthogonal and still needed) nor the CALL26 range/layout issue. `nodebug` and dedup are both
  codegen-agnostic AOT module features and would compose with LLVM if a future SDK ships it.
- **Scratch artifacts**: all prototype objects/logs are under
  `%TEMP%\opencode\aot-size-research\` (`dedup_sub\`, `dedup_big\`, `dedup29\`, `dedup_batch\`,
  `exp\keep\`, `exp\dedup\`, `*.log`, `*.py`, `*.sh`). No repository tracked files changed except
  adding this document.

---

## 9. Implementation addendum (branch `work/aot-dedup`, 2026-12-21)

Implemented the two measured wins (`nodebug` default, opt-in Mono AOT dedup) on an isolated
branch from `main` @ `29f4c53`; scratch: `%TEMP%\opencode\aot-dedup\`.

### 9.1 What changed

| File | Change |
|---|---|
| `scripts/stage_aot.sh` | Default `AOT_FLAGS` is now `full,static,direct-icalls,direct-pinvoke,nodebug` (user `AOT_FLAGS` override unchanged; `AOT_FLAGS=full,static,direct-icalls,direct-pinvoke` keeps debug line info). New `--aot-dedup` / `--no-aot-dedup` and `AOT_DEDUP=1/0` (default off): pass 1 adds `dedup-skip` to every per-module `--aot=`; pass 2 generates an empty `aot-instances.dll` with the SDK Roslyn csc (`<dotnet>/sdk/*/Roslyn/bincore/csc.dll -nologo -nostdlib+ -noconfig -target:library`, 2,560 B, 0 methods, 0 refs, validated through the embedded PE scanner), copies `trimmed/*.dll` + `aot-instances.dll` into `<aot-dir>/dedup-inputs/`, runs one `mono-aot-cross` over all trimmed DLLs + `aot-instances.dll` with `dedup-include=aot-instances.dll` and no `outfile=`, moves the emitted `<dedup-inputs>/aot-instances.dll.o` to `obj/aot-instances.dll.o`, appends `mono_aot_module_aot_instances_info` last to `aot-modules.txt`/`mono_aot_modules.h` (CoreLib stays first), removes `dedup-inputs/`. `dedup-skip`/`dedup-include` tokens in `AOT_FLAGS` are rejected. Manifest: `flags.nodebug`, `dedup` object (`enabled`, `status`, `containerAssembly`, `pass1Flags`, `pass2Flags`, `generatedContainer`, `module`), and new totals (`aotObjectCount`, `module*`/`dedup*` method/byte fields; `objectBytes`/`textBytes`/`compiledMethods`/`totalMethods` include the dedup module when enabled). `--dry-run` prints the dedup plan; logs: `AOT dedup: enabled ...`, `AOT dedup: generating empty container ...`, `AOT dedup: pooled pass ...`, `AOT dedup pool: ...`, final `dedup:` line. |
| `scripts/stage_link.sh` | If `mono_aot_modules.h` contains `mono_aot_module_aot_instances_info`, requires `obj/aot-instances.dll.o`, logs the dedup container, writes `"aotDedup": true/false` to `link-manifest.json` and adds a dedup note (aot-instances not in RomFS). |
| `src/native/Makefile`, `src/native/main.c` | Documented/linked `obj/aot-instances.dll.o` like any AOT object (wildcard + `aot-method-tables.ld`); `check-inputs` fails if the header registers the dedup symbol but the object is missing. `main.c` comment documents that `mono_aot_register_module()` reads the EAGER_LOAD container info from the header entry. No behaviour change for non-dedup builds. |
| `src/StardewMAPI.Nx.Cli/BuildOrchestrator.cs` | `AOT_DEDUP` added to `DockerForwardedVariables` so `AOT_DEDUP=1` reaches `stage_aot.sh` in the container. |
| `scripts/README.md` | `stage_aot.sh` usage/environment/flags/dedup/outputs/manifest/result notes. |

### 9.2 End-to-end verification (NeXium + small fixture)

Fixture in `%TEMP%\opencode\aot-dedup\e2e\src`: `hello.dll` (console exe, `DllImport("__Internal")`
console helpers as in `native/hello`) + `DedupLib.dll` (classlib). Both call value-type generic
code (`DedupLib.Gen.MaxOf<int>/<short>`, `FindIndex<int>`, `Pair<int>/<long>.Max`,
`List<int>`/`Dictionary<int,string>`/LINQ/`Span<int>.IndexOf`/`Array.Sort`), DedupLib also calls
its own instantiations, and `Gen.ThrowDepth` throws/catches `InvalidOperationException` to test
exception stack traces. Built with `.NET SDK 9.0.102` (`hello.dll` 9,216 B, `DedupLib.dll`
6,656 B); trimmed to 11 DLLs by stage_aot's ILLink on both roots.

Commands (inside `stardewmapi-nx-toolchain:20260219-rel3`, repo worktree mounted read-only):

```sh
# a) debug flags (no nodebug, no dedup)
AOT_FLAGS=full,static,direct-icalls,direct-pinvoke \
  /repo/scripts/stage_aot.sh --workdir /work/work-debug --assemblies-dir /work/e2e/out --no-bcl-patch
# b) default (nodebug, no dedup)
/repo/scripts/stage_aot.sh --workdir /work/work-base --assemblies-dir /work/e2e/out --no-bcl-patch
# c) dedup + nodebug
/repo/scripts/stage_aot.sh --workdir /work/work-dedup --assemblies-dir /work/e2e/out --no-bcl-patch --aot-dedup

# link each workdir with the native launcher (prepare overlay aot_config.ini: default_assembly=/hello.dll)
/repo/scripts/stage_link.sh --workdir /work/work-<x> --version 0.1.0-aot-<x> --clean
# boot: NeXium 0.1.0 (nexium-patched-dynarmic.exe), fresh NEXIUM_DATA_ROOT, 40 s wait
```

| Variant | modules | compiled/total | objects (B) | AOT `.text` (B) | AOT `.rodata` (B) | ELF `.text` (B) | method tables (B) | ELF (B) | NRO (B) |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| a) debug (`AOT_FLAGS` without nodebug) | 11 | 38,869 / 39,318 | 75,937,568 | 21,273,072 | 10,919,679 | 25,423,296 | 165,496 | 83,901,528 | 72,633,260 |
| b) default `nodebug` | 11 | 38,869 / 39,318 | 55,524,360 | **21,273,072** (identical) | **6,689,567 (-38.7%)** | 25,423,296 | 165,496 | 83,901,528 | **68,402,076 (-4,231,184)** |
| c) `--aot-dedup` + `nodebug` | 11 + 1 dedup | 14,941 (+8,863 pool) / 15,320 (+8,876) | 41,219,944 | **15,556,560 (-26.9%)** | **3,719,274 (-44.4% vs b; -65.9% vs a)** | **19,706,752** | **104,360** | 74,491,832 | **59,657,116 (-8,744,960)** |

Dedup pass detail (c): `aot-instances.dll.o` added 9,846 methods, compiled 8,863/8,876 (skipped
13), object 8,867,856 B, `.text` 3,707,312 B, symbol `mono_aot_module_aot_instances_info`;
per-module pass 1 shrank `hello.dll` 1,053,944 -> 9,544 B `.text` (22 compiled vs 2,755),
`DedupLib.dll` 967,208 -> 15,632 B (26 vs 2,520), `CoreLib` 14,867,856 -> 11,311,408 B
(13,502 vs 22,039 compiled), `System.Console` 951,416 -> 19,808 B,
`System.Collections.Concurrent` 990,728 -> 59,368 B, `System.Linq` 1,099,232 -> 149,440 B.
Symbol check on the objects: matched generic-instance symbols (`Gen.MaxOf/FindIndex`, `SpanHelpers`,
`Scalar<T>`, `List<T>`): debug/default `hello.o` 1,300 syms / 559,156 B, `DedupLib.o` 1,267 /
546,056 B; dedup `hello.o` 0, `DedupLib.o` 5 / 1,864 B, `aot-instances.dll.o` 3,820 syms /
1,762,152 B. Note the `-26.9%` here is lower than the `-44.6%` on the 29-module Stardew subset
because `CoreLib` is ~70% of this tiny fixture and keeps its own unique generic instances.

Link/ELF: both variants `nm -u` 0 strong undefined symbols, dedup ELF has 12
`mono_aot_module_*_info` symbols including `mono_aot_module_aot_instances_info`; `link-manifest`
`aotObjects` 11/12, `aotDedup` false/true; RomFS 13 files / 34,383,424 B identical except no
`aot-instances.dll` is staged.

NeXium 0.1.0 boot (fresh isolated data roots, 40 s wait; both exit via `svcExitProcess` right after
`managed Main returned` / `Terminating application`): all three NROs print identical managed output,
including `sumInts=35 sumLongs=100 maxInt=11 maxShort=5 pairInt=8 pairLong=100 idx=3 linqSum=32
direct=5159 spanSearch=2 joined=1=one|2=two|3=three described=[3] 4,5,6 sortedFirst=0
sortedLast=63`, `DEDUP_HELLO_OK checksum=5518`, and the caught exception stack trace with method
names `at DedupLib.Gen.ThrowDepth(Int32 depth)` (x5) and `at Hello.Program.Main()`; 0 error lines
in the NeXium log. **The dedup NRO exercised the runtime container path** (`hello.o`/`DedupLib.o`
have no code for these generic instances; they ran from `aot-instances.dll.o` resolved via the
registered EAGER_LOAD module). Stack traces: no `file:line` in any variant (PDBs are not staged to
RomFS), so `nodebug` did not change trace content beyond removing the unused debug blob; exception
handling/messages/traces with method names are intact.

### 9.3 Other checks

- `bash -n scripts/stage_aot.sh scripts/stage_link.sh` exit 0; `stage_aot.sh --help` exit 0 and
  lists `--aot-dedup`/`--no-aot-dedup`/`AOT_DEDUP`/`nodebug` default.
- `AOT_DEDUP=bad` -> exit 1 `AOT_DEDUP must be 1 or 0`; `AOT_FLAGS=...,dedup-skip` -> exit 1
  `must not contain 'dedup-skip'`; `AOT_DEDUP=1 ... --dry-run` exit 0, prints the dedup plan
  without creating the workdir.
- Non-dedup path backward compatible: `dedup: {enabled: false}`, `flags.nodebug: true`,
  `aotObjectCount == modulesOk`, objects/header/manifest otherwise as before; 11/11 MVID+SHA
  matched.
- Dedup manifest: `dedup.enabled: true`, `status: ok`, generated container sha256/mvid/0
  methodDefs/`romfsRequired: false`, module `primarySymbol: mono_aot_module_aot_instances_info`,
  `eagerLoad: true`; totals `aotObjectCount: 12`, `moduleTextBytes: 11,849,248`,
  `dedupTextBytes: 3,707,312`, `textBytes: 15,556,560`, `dedupAddedMethods: 9,846`.

### 9.4 Recommendation and remaining work

- **Recommendation**: after the full Stardew mods build + real Switch hardware validation pass, make
  `--aot-dedup` the default for mod builds (projected full-build effect in section 3.4: AOT `.text`
  121.5 MB -> ~56-60 MB, NRO 266 MB -> ~150 MB; with `nodebug` already default the NRO estimate is
  ~146-155 MB). It is currently **opt-in** (`--aot-dedup` / `AOT_DEDUP=1`); flipping the default is
  a one-line change in `stage_aot.sh` (`AOT_DEDUP_ENABLED` default value).
- **Still to verify**: (1) real Switch hardware boot with dedup enabled (NeXium confirms the
  runtime path; hardware is the target); (2) a full 81-module mods build (not run here - the
  projection is from the 29-module subset) including SMAPI/Newtonsoft/mod code and save load;
  (3) a value-type-generic-heavy mod (e.g. Harmony-using or data-structure-heavy) on hardware;
  (4) LLVM integration interaction: pass 2 assumes one mono-aot-cross process over all trimmed
  DLLs and default `<input>.o` naming; if LLVM AOT changes object/sidecar naming, emit the dedup
  container as `obj/aot-instances.dll.o` (plus sidecars) like the other modules;
  (5) `nimt-trampolines` stays at 65,536 (3.67 MB CoreLib `.text`): lowering it to 4096/8192
  would save ~3.5 MB `.text` but needs real-hardware validation through New Game/world creation
  (the 512 default was exhausted on hardware before).
- **Risks**: dedup relies on the runtime resolving skipped methods from the EAGER_LOAD container
  module; upstream .NET 8+ uses this on iOS/MAUI and the mono-nx `libmonosgen` contains the code,
  but a failure would show as an AOT/TypeLoad/MissingMethod error at first use of a value-type
  generic instance (NeXium test exercised many, including exceptions; hardware still pending).
  `nodebug` only removes per-method debug/sequence-point data; stack traces retain method names
  (file/line were already absent from RomFS-only runs). AOT PLT (2.70 MB across the full build)
  and the fixed native costs (Vulkan 13.2 MB, ICU data 31.9 MB RomFS) are unchanged.

### 9.5 Merge with LLVM AOT (`main` @ `7fafb22`, 2026-12-21)

LLVM AOT (`scripts/fetch_llvm_aot.sh`, `stage_aot.sh --llvm`/`AOT_LLVM=1`, `*-llvm.o` sidecars,
`aot-method-tables-llvm.ld`, manifest `llvm` block) is now merged with `nodebug` + `--aot-dedup`
on `work/aot-dedup`. All four combinations are supported and were validated on the same 11-module
fixture (`hello.dll` + `DedupLib.dll`, LLVM 19.1.0 compiler component cached under
`%TEMP%\opencode\llvm-aot\work\toolchain\llvm-aot-compiler`):

| Combo (all default `nodebug`) | objects | compiled methods | AOT `.text` B | ELF `.text` B | method tables B | ELF B | NRO B | NeXium boot |
|---|---|---:|---:|---:|---:|---:|---:|---|
| standard (`AOT_FLAGS` debug, no nodebug) | 11 main | 38,869 / 39,318 | 21,273,072 | 25,423,296 | 165,496 | 83,901,528 | 72,633,260 | PASS checksum 5518 |
| standard (`nodebug` default) | 11 main | 38,869 / 39,318 | 21,273,072 | 25,423,296 | 165,496 | 83,901,528 | 68,402,076 | PASS checksum 5518 |
| `--aot-dedup` | 12 main (11 + aot-instances) | 14,941 + 8,863 pool | 15,556,560 | 19,706,752 | 104,360 | 74,491,832 | 59,657,116 | PASS checksum 5518 |
| `--llvm` | 11 main + 11 sidecars | 38,897 / 39,346 | 18,338,440 (main 8,739,992 + llvm 9,598,448) | 22,488,768 | 165,636 | 87,466,768 | 64,334,764 | PASS checksum 5518 |
| `--llvm --aot-dedup` | 12 main + 12 sidecars | 14,997 + 8,864 pool | **13,965,896** (main 8,591,544 + llvm 5,374,352; module 11,205,368 + dedup pool 2,760,528 = main 132,744 + llvm 2,627,784) | **18,116,288** | **104,580** | 76,614,928 | **57,457,580** | PASS checksum 5518 |

LLVM + dedup implementation notes:

- Pass 1 runs `${AOT_PASS1_FLAGS}` (includes `nodebug`, and `dedup-skip` when dedup is on) through
  the LLVM-enabled `mono-aot-cross --llvm` (`LD_LIBRARY_PATH=$LLVM_AOT_DIR`, `llvm-path=`,
  `llvm-outfile=<obj>-llvm.o.pending`, `temp-path=`), so each trimmed module still emits
  `<module>.o` + `<module>-llvm.o`; `nodebug` is accepted by the LLVM compiler.
- Pass 2 (`--aot-dedup` + `--llvm`): generates the empty `aot-instances.dll` as before, copies
  `trimmed/*.dll` + container to `dedup-inputs/`, and runs one LLVM `mono-aot-cross --llvm` over
  all of them with `dedup-include=aot-instances.dll` and **explicit** `outfile=`,
  `llvm-outfile=` and `temp-path=` (needed because LLVM mode always names a sidecar). mono
  reorders the dedup-include assembly last, so the emitted pair is `aot-instances.dll.o` +
  `aot-instances.dll-llvm.o` (added 9,842 methods, compiled 8,864/8,877, main object 2,673,360 B +
  sidecar 12,300,160 B, `.text` 2,760,528 B = main 132,744 + LLVM 2,627,784). Both are moved to
  `obj/`; the sidecar symbol check mirrors the per-module LLVM check
  (`mono_aot_module_aot_instances_info` in the sidecar, `mono_aot_aot_instancesjit_code_start` in
  the main object). `aot-instances.dll` is still not staged to RomFS.
- Link: `stage_link.sh` classifies `*-llvm.o` as sidecars (12 main + 12 sidecars in LLVM+dedup),
  pairs every main object with its sidecar including `aot-instances.dll.o` <-> `
  aot-instances.dll-llvm.o`, requires `obj/aot-instances.dll.o` when the header registers the dedup
  symbol, and writes both `"aotDedup": true` and `"llvm": {"enabled": true, "backend": "llvm",
  "sidecars": 12, "sidecarBytes": 25,927,040}` to `link-manifest.json`. `src/native/Makefile`
  concatenates `aot-method-tables.ld + aot-method-tables-llvm.ld` when sidecars exist; the
  `*-llvm.o` pattern covers `aot-instances.dll-llvm.o` too (ELF `.mono_llvm_rodata` 2,669,624 B,
  flags 0x3 = SHF_WRITE|SHF_ALLOC, before `.data.rel.ro`; `.text` 18,116,288 B; 0 strong
  undefined symbols; 12 module symbols). Non-LLVM links keep the original ld script and are
  byte-identical: relinking the pre-merge standard and dedup workdirs with the merged
  `stage_link.sh` reproduced NRO sha256 `1c27c653...` (68,402,076 B) and `66f52825...` (59,657,116 B).
- Manifest (`--llvm --aot-dedup`): both blocks present; `dedup.backend: "llvm"`,
  `dedup.module.llvmObject/llvmObjectBytes/llvmObjectSha256/mainTextBytes/llvmTextBytes`,
  `llvm.dedup` (`sidecar`, bytes, text), totals `dedupLlvmObjectBytes`, `dedupMainTextBytes`,
  `dedupLlvmTextBytes`, `llvmSidecars: 12`, `llvmObjectBytes: 25,927,040`,
  `llvmMainTextBytes: 8,591,544`, `llvmTextBytes: 5,374,352`,
  `textBytes = moduleTextBytes + dedupTextBytes = llvmMainTextBytes + llvmTextBytes = 13,965,896`,
  `aotObjectCount: 12`, header still 12 symbols (CoreLib first, dedup container last).
- Dry-run: all four combos (`std`, `--llvm`, `--aot-dedup`, `--llvm --aot-dedup`) exit 0 and print
  consistent planned pass-1/pass-2 commands (LLVM+dedup dry-run shows `--llvm`, `llvm-outfile=`,
  `outfile=` and the LLVM container sidecar).
- Regression test: `tests/native/aot_dedup_check.sh` PASS after merge; with
  `STARDEWMAPI_NX_LLVM_AOT_DIR=<llvm-aot-compiler>` it also runs stage_aot `--llvm --aot-dedup`
  and asserts the combined manifest/object/sidecar/header contract (`AOT-LLVM-DEDUP-CHECK: PASS`,
  12 sidecars, fixture variant `.text` 13,929,032 B).
- Build time (not a priority): LLVM+dedup fixture stage 108 s AOT (CoreLib 50.6 s + pooled pass
  45.1 s) vs ~25 s standard; standard+dedup ~16 s.
- Remaining risks: full-game (81-module mods) LLVM+dedup build and real Switch hardware boot/save
  validation are still pending; LLVM sidecar objects are large on disk (25.9 MB sidecars for this
  fixture; not in NRO except `.text`/`.mono_llvm_rodata`), and `aot-instances.dll-llvm.o` itself is
  12.3 MB; external compiler component is the terrabuilder LLVM 19.1.0 bundle (see
  `docs/research/mono-llvm-aot.md`). AOT PLT and trampoline-pool costs are unchanged by either
  feature.
