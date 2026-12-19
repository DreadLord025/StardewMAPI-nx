# Stardew Valley 1.6.15 desktop assemblies — Mono AOT compile feasibility spike (Phase 2)

**Date:** 2026-12-19  
**status: 14 of 15 game/third-party managed DLLs AOT-compiled raw (the 15th, `CPExtBmFont.dll`, fails on a missing `MonoGame.Framework.Content.Pipeline` reference); `Stardew Valley.dll`: OK — 53,976/53,999 methods compiled in 28.5 s, 91.1 MiB object (26.3 MiB `.text`); 71 of 72 ILLink-trimmed DLLs AOT-compiled (trimmed `Stardew Valley.dll`: 46,281/46,304 in 19.6 s, 78.0 MiB object; full trimmed set 86.8 s single-threaded, 340.6 MiB objects).**

This spike only answers **compile-time feasibility** with the mono-nx SDK rel-3 toolchain (`mono-aot-cross`, Debug, non-LLVM) inside
`stardewmapi-nx-toolchain:20260219-rel3`. No NRO was linked or run. Runtime blockers (Reflection.Emit/LocalMultiplayer,
MonoGame `FuncLoader`, `XmlSerializer` dynamic mode, Newtonsoft `Expression.Compile`, etc.) are unchanged and are covered in
[smapi-aot.md](smapi-aot.md); this report records what the AOT compiler itself accepts, what it rejects, sizes, times and
link-time hazards.

Scratch work (container scripts, copied DLLs, logs, objects, `results.jsonl`) is kept outside the repo in
`C:\Users\DreadLord\AppData\Local\Temp\opencode\stardew-aot\`; no game files and no binaries were written to the repo.

---

## 1. Environment and inputs

| Item | Value |
|---|---|
| Image | `stardewmapi-nx-toolchain:20260219-rel3` (`linux/amd64`, devkitPro `devkita64:20260219` base, mono-nx SDK rel-3 at `/opt/mono-nx-sdk`, .NET SDK 9.0.102 + 11.0.101) |
| `mono-aot-cross` | `/opt/mono-nx-sdk/dotnet_runtime/artifacts/bin/mono/linux.x64.Debug/cross/linux-x64/libnx-arm64/mono-aot-cross` — `Mono JIT compiler version 9.0.3.0 (42.42.42.42424)`, Architecture arm64, Debug, non-LLVM |
| BCL dirs | CoreLib dir `/opt/mono-nx-sdk/dotnet_runtime/artifacts/bin/mono/libnx.arm64.Debug` (only `System.Private.CoreLib.dll`, 5,572,096 B, + `include/mono-2.0`); framework dir `/opt/mono-nx-sdk/dotnet_runtime/artifacts/bin/runtime/net9.0-libnx-Debug-arm64` (168 DLLs, 18,624,512 B = 17.76 MiB) |
| ILLink | `/opt/mono-nx-sdk/dotnet_runtime/artifacts/bin/Mono.Linker/Debug/net9.0/illink.dll` (net9.0 runtimeconfig with `rollForward: Major`; `dotnet` on PATH reports 11.0.101, runs it fine) |
| ILLink XML | `.../src/mono/System.Private.CoreLib/src/ILLink/ILLink.Descriptors.xml` (25,785 B), `ILLink.LinkAttributes.xml` (745 B) |
| Container resources | 20 CPUs, 15,545 MiB RAM, Debian 12 |
| Tool prefix | `aarch64-none-elf-` from `/opt/devkitpro/devkitA64/bin` (sourced via `. /opt/devkitpro/devkita64.sh`) |
| Game input (read-only) | `C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley` (desktop 1.6.15.24356, .NET 6.0.32 self-contained win-x64) |

### 1.1 Game folder managed-assembly inventory

Whole folder: **243 `*.dll` files, 104.2 MiB** (109,298,320 B; includes native `SDL2.dll`/`soft_oal.dll`/`libSkiaSharp.dll`/`Galaxy64.dll`/`steam_api64.dll`/`liblwjgl_lz4.dll`/`coreclr.dll`/`api-ms-win-*` etc.) + **13 non-DLL files** (20,921,317 B: `Stardew Valley.exe`, `createdump.exe`,
`libSDL2-2.0.so.0`/`.dylib`, `libopenal.so.1`/`.dylib`, `Stardew Valley.deps.json`/`.runtimeconfig.json`, `*.xml` docs, licence texts) + `Content/` directory.

Breakdown of the DLLs:

- **15 game/third-party managed DLLs (9.64 MiB / 10,106,616 B)** — the actual AOT candidates (see table below; copied to `work/game/`).
- **1 native DLL misleadingly named `GalaxyCSharpGlue.dll`** (1,916,416 B, not managed — no CLI metadata). See §5.1: it makes ILLink abort if treated as a root.
- **227 remaining `.NET 6` self-contained runtime / native DLLs** (incl. `.NET 6` `System.Private.CoreLib.dll` 10,637,576 B, `mscorlib.dll`, `netstandard.dll`, `System.*.dll`, `api-ms-win-*.dll`, `hostfxr/hostpolicy/coreclr/clrjit`). These are the desktop runtime, **not** part of the mono-nx image, and must not be staged as AOT inputs.

Metadata read with a small `System.Reflection.Metadata` tool (`work/tools/refs`):

| Assembly | File bytes | Meta methods | Types | P/Invokes | MVID |
|---|---:|---:|---:|---:|---|
| `Stardew Valley.dll` (1.6.15.24356) | 6,268,416 | 18,367 | 1,887 | 9 | `aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf` |
| `MonoGame.Framework.dll` (3.8.0.1641) | 2,183,168 | 7,337 | 1,071 | 7 | `af03ff27-8004-4ec3-9394-92bbc1e4274f` |
| `SkiaSharp.dll` (2.80.0.0) | 414,072 | 4,462 | 330 | 907 | `e7b6c983-81cb-4a8e-829e-6b3a57b8f35b` |
| `GalaxyCSharp.dll` (3.133.7.0) | 397,312 | 3,422 | 381 | 1,121 | `ac08f7f6-1174-4401-ae15-47f6b91af5c5` |
| `Steamworks.NET.dll` (20.0.0.0) | 365,568 | 2,953 | 487 | 921 | `ddcceed2-43cf-4719-bb28-973d7552e745` |
| `Lidgren.Network.dll` (2012.1.7.0) | 161,792 | 734 | 71 | 0 | `9348be27-bb7a-4362-a4dc-4bf451103be5` |
| `StardewValley.GameData.dll` (1.6.15.24356) | 96,768 | 539 | 170 | 0 | `0be194ee-7ecf-49ef-a4ab-adcf27f5d263` |
| `xTile.dll` (1.0.0.0) | 67,072 | 380 | 35 | 0 | `026ad2ed-1b60-401d-884b-8c4c0694a44a` |
| `Microsoft.Extensions.DependencyInjection.Abstractions.dll` (5.0.0.0) | 44,416 | 186 | 40 | 0 | `1ba52dc0-b103-422e-ba91-ad87a1aa9fe3` |
| `TextCopy.dll` (1.0.0.0) | 29,696 | 99 | 26 | 15 | `4eacbb75-1cf5-48a9-b4ce-3860f7ee9979` |
| `System.Data.HashFunction.Core.dll` (1.8.2.2) | 29,184 | 138 | 26 | 0 | `1e2a4e28-44b3-47d7-8c1d-7b180f6de04c` |
| `BmFont.dll` (1.0.0.0) | 19,968 | 96 | 10 | 0 | `1b046086-a470-41a2-a93e-165d302f44e5` |
| `System.Data.HashFunction.xxHash.dll` (1.8.2.2) | 12,288 | 26 | 10 | 0 | `0f4a45a7-137c-44bc-923b-fce11c4ef230` |
| `CPExtBmFont.dll` (1.0.0.0) | 11,776 | 6 | 3 | 0 | `261f9576-383a-49ac-a2f6-776686571c84` |
| `System.Data.HashFunction.Interfaces.dll` (1.0.0.2) | 5,120 | 4 | 3 | 0 | `dc1920ca-0a9e-4284-8ab8-6f8073e1c0b4` |

`Stardew Valley.dll` assembly references (names only, in metadata order): `System.Runtime, MonoGame.Framework, System.Collections,
System.Runtime.InteropServices, System.Xml.XmlSerializer, System.Linq.Expressions, System.Collections.Concurrent, xTile,
StardewValley.GameData, System.Xml.ReaderWriter, System.Linq, System.Diagnostics.Process, System.Text.RegularExpressions,
System.Threading.Thread, System.ComponentModel, SkiaSharp, System.Reflection.Emit.Lightweight, System.Reflection.Emit,
System.Reflection.Emit.ILGeneration, System.Diagnostics.StackTrace, Steamworks.NET, GalaxyCSharp, Lidgren.Network,
System.Net.Primitives, System.Data.HashFunction.Interfaces, BmFont, System.Threading,
System.Runtime.InteropServices.RuntimeInformation, TextCopy, System.Reflection.Primitives, System.Net.NameResolution,
System.Console, System.Data.HashFunction.xxHash`. It does **not** reference `CPExtBmFont`/`MonoGame.Framework.Content.Pipeline`.

---

## 2. Exact commands

All container calls were issued from PowerShell (no MSYS path conversion involved), mounting the scratch root at `/work`:

```powershell
docker run --rm --platform linux/amd64 --entrypoint /bin/bash `
  -v 'C:\Users\DreadLord\AppData\Local\Temp\opencode\stardew-aot:/work' -w /work `
  stardewmapi-nx-toolchain:20260219-rel3 /work/scripts/<script>.sh
```

`--entrypoint /bin/bash` is required (the image's default CMD is `/bin/bash`, and image ENTRYPOINT drops to interactive bash otherwise).
Each compile is wrapped by `work/scripts/aot_run.py` (one Python process per compile, `subprocess` + `start_new_session`, 900–1800 s
timeout with process-group kill, `resource.getrusage(RUSAGE_CHILDREN).ru_maxrss` for peak RSS, JSON line appended to `work/results.jsonl`).

Canonical `mono-aot-cross` invocation used for raw AOT (run inside the container):

```bash
. /opt/devkitpro/devkita64.sh
export PATH="$DEVKITPRO/devkitA64/bin:$DEVKITPRO/tools/bin:$PATH"
SDK=/opt/mono-nx-sdk/dotnet_runtime
AOT="$SDK/artifacts/bin/mono/linux.x64.Debug/cross/linux-x64/libnx-arm64/mono-aot-cross"
CORE="$SDK/artifacts/bin/mono/libnx.arm64.Debug"
FW="$SDK/artifacts/bin/runtime/net9.0-libnx-Debug-arm64"
GAME=/work/work/game
"$AOT" --path="$GAME" --path="$CORE" --path="$FW" \
  --aot="full,static,direct-icalls,direct-pinvoke,outfile=$OUT/$name.o,tool-prefix=aarch64-none-elf-" \
  "$GAME/$name"
```

`--path` takes exactly one directory per flag (three flags above; same shape as `native/hello/build.sh` and terrabuilder).
`GAME` held only the 18 copied files (15 managed game DLLs + `mscorlib.dll`/`netstandard.dll` facades from the game folder +
native `GalaxyCSharpGlue.dll`; the native one was never passed to `mono-aot-cross`).

ILLink invocation (same shape as `scripts/stage_aot.sh`):

```bash
dotnet "$SDK/artifacts/bin/Mono.Linker/Debug/net9.0/illink.dll" \
  -x "$SDK/src/mono/System.Private.CoreLib/src/ILLink/ILLink.Descriptors.xml" \
  -x "$SDK/src/mono/System.Private.CoreLib/src/ILLink/ILLink.LinkAttributes.xml" \
  --feature System.Resources.UseSystemResourceKeys true \
  -d "$BASE/game" -d "$CORE" -d "$FW" --trim-mode link -out "$BASE/out-all2" \
  -a "$BASE/game/<each managed DLL>"
```

Scripts kept in `C:\Users\DreadLord\AppData\Local\Temp\opencode\stardew-aot\scripts\`: `aot_run.py`, `sanity.sh`, `raw_small.sh`,
`variants_stardew.sh`, `probe.sh`, `illink.sh`, `illink2.sh`, `aot_trimmed.sh`, `analyze_objs.sh`, `analyze_sections.py`,
`analyze_trimmed.py`, `check_table.py`, `inspect_sdk.sh`, `aot_help.sh`.

---

## 3. Baseline sanity check (SDK framework assemblies)

| Assembly | `--aot` flags | Compiled | Wall | Peak RSS | Object |
|---|---|---:|---:|---:|---:|
| `System.Runtime.dll` (FW, 34,304 B, facade) | `full,static,direct-icalls,direct-pinvoke` | 0/0 | 0.12 s | 11.4 MiB | 4,344 B |
| `System.Collections.Concurrent.dll` (FW, 100,864 B) | `full,static,direct-icalls,direct-pinvoke` | 7,827/7,827 | 7.54 s | 87.4 MiB | 12,379,576 B (11.81 MiB) |

The toolchain works as documented; `aarch64-none-elf-as` is invoked and the `Linking symbol:` line is emitted. Note the demo
baseline in [hello-aot-nro.md](hello-aot-nro.md) built its 7 trimmed DLLs (incl. CoreLib) and linked the NRO in about **1 minute** total.

---

## 4. Raw (untrimmed) AOT — 15 game/third-party managed assemblies

Flags: `full,static,direct-icalls,direct-pinvoke,tool-prefix=aarch64-none-elf-`; paths `game`, CoreLib dir, SDK net9.0 framework dir.
Sizes are MiB (1 MiB = 1,048,576 B); times are wall seconds incl. assembler; RSS is peak `ru_maxrss` of the `mono-aot-cross` child.
"Compiled" is the `Compiled: n/m` line (= number of `.data.rel.ro` `R_AARCH64_CALL26` method-table slots / targets; with `full`
`m` includes generic instantiations, so it is larger than the metadata method count).

| Assembly | DLL B | Meta methods | Compiled | Wall s | RSS MiB | Object B (MiB) | `.text` MiB | `.rodata` MiB | Result |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|
| `Stardew Valley.dll` | 6,268,416 | 18,367 | **53,976/53,999** | **28.52** | 598.2 | 95,493,672 (91.07) | 26.28 | 12.66 | **OK** |
| `MonoGame.Framework.dll` | 2,183,168 | 7,337 | 18,898/18,994 | 49.10 | 171.1 | 27,052,824 (25.80) | 6.56 | 4.14 | OK |
| `SkiaSharp.dll` | 414,072 | 4,462 | 12,551/12,552 | 26.24 | 112.9 | 16,628,824 (15.86) | 3.85 | 2.69 | OK |
| `StardewValley.GameData.dll` | 96,768 | 539 | 10,034/10,034 | 14.02 | 114.8 | 15,288,168 (14.58) | 3.47 | 2.81 | OK |
| `xTile.dll` | 67,072 | 380 | 9,438/9,438 | 9.36 | 115.1 | 14,506,152 (13.83) | 3.37 | 2.74 | OK |
| `Lidgren.Network.dll` | 161,792 | 734 | 7,744/7,744 | 10.41 | 91.5 | 12,048,696 (11.49) | 2.86 | 2.33 | OK |
| `System.Data.HashFunction.Core.dll` | 29,184 | 138 | 7,467/7,467 | 13.38 | 84.8 | 11,724,912 (11.18) | 2.71 | 2.25 | OK |
| `TextCopy.dll` | 29,696 | 99 | 7,389/7,389 | 18.12 | 84.0 | 11,681,368 (11.14) | 2.70 | 2.26 | OK |
| `System.Data.HashFunction.xxHash.dll` | 12,288 | 26 | 6,870/6,870 | 5.24 | 79.9 | 10,937,072 (10.43) | 2.57 | 2.18 | OK |
| `Steamworks.NET.dll` | 365,568 | 2,953 | 3,985/3,985 | 6.79 | 39.0 | 4,609,264 (4.40) | 0.92 | 0.43 | OK |
| `GalaxyCSharp.dll` | 397,312 | 3,422 | 3,283/3,283 | 5.85 | 37.9 | 4,224,928 (4.03) | 0.93 | 0.21 | OK |
| `Microsoft.Extensions.DependencyInjection.Abstractions.dll` | 44,416 | 186 | 206/206 | 0.17 | 13.1 | 267,320 (0.25) | 0.05 | 0.03 | OK |
| `BmFont.dll` | 19,968 | 96 | 99/99 | 0.20 | 14.3 | 67,664 (0.06) | 0.01 | 0.00 | OK |
| `System.Data.HashFunction.Interfaces.dll` | 5,120 | 4 | 0/0 | 0.13 | 11.4 | 4,536 (0.00) | 0.00 | 0.00 | OK (facade-like, no IL bodies compiled) |
| `CPExtBmFont.dll` | 11,776 | 6 | — | 0.07 | 11.4 | 0 (—) | — | — | **FAIL** (missing reference, see below) |
| **Total (14 OK)** | | | | **187.53 s** | max 598.2 | **224,535,400 (214.13)** | **56.28** | **34.71** | |

Totals of the 14 raw objects: loadable sections **92.82 MiB** (`.text` 56.28, `.rodata` 34.71, `.data.rel.ro` 0.59, `.data`/`.bss` 1.25);
non-loadable: `.debug_info` 49.11, `.debug_frame` 5.85, `.debug_line` 1.62, `.rela.*` 41.75, `.symtab`/`.strtab` 24.20 MiB.

`CPExtBmFont.dll` failure (verbatim excerpt):

```
Failed to load method 0x6000001 from '/work/work/game/CPExtBmFont.dll' due to Could not load file or assembly
'MonoGame.Framework.Content.Pipeline, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null' or one of its dependencies..
Run with MONO_LOG_LEVEL=debug for more information.
AOT of image /work/work/game/CPExtBmFont.dll failed.
```

`MonoGame.Framework.Content.Pipeline` is a Content Pipeline (build-time) assembly not shipped in the game folder; nothing at
runtime references `CPExtBmFont.dll` (it is absent from `Stardew Valley.dll`'s references). **Exclude `CPExtBmFont.dll`** from
AOT/ROMFS (or stub `MonoGame.Framework.Content.Pipeline`).

**Key observation:** `--aot=full` compiles every reachable generic instantiation inside the module, which is why tiny assemblies
(e.g. `TextCopy.dll`, 29 KB, 99 metadata methods) compile 7,389 targets and produce 11–15 MiB objects. `Stardew Valley.dll`
alone is 53,999 targets / 91.07 MiB object, with 23 targets (0.04%) not compiled (`Compiled: 53976/53999`). The same 23-skip
ratio appears in other assemblies (MonoGame 4 of 18,994 skipped, SkiaSharp 1, Linq 11, etc.); the compiler still exits 0 and the
object is valid. The skipped methods are not listed in the log even with `verbose` or `print-skipped`; under `MONO_AOT_MODE_FULL`
they would have no native code, so track this as a residual risk (verify/locate them in the next stage). `mono-aot-cross` does
**not** reject the game's Reflection.Emit/LambdaExpression/DeepCloner code at compile time; those remain runtime blockers.

---

## 5. `Stardew Valley.dll` and flag variants

### 5.1 Flag matrix (same input, paths `game`/`CORE`/`FW`, `tool-prefix=aarch64-none-elf-`, `outfile=…`)

| Variant (`--aot=` flags) | Compiled | Wall s | RSS MiB | Object B (MiB) | Notes |
|---|---:|---:|---:|---:|---|
| `full,static,direct-icalls,direct-pinvoke` | 53,976/53,999 | 28.5 (25.6 on rerun) | 598.2 | 95,493,672 (91.07) | **chosen / hello-style flags**; `.data.rel.ro` = 59,238 entries (53,976 `R_AARCH64_CALL26` relocs + 5,262 unrelocated sentinel entries) |
| `full,static,direct-icalls,direct-pinvoke,verbose` | 53,976/53,999 | 25.55 | 598.1 | 95,493,672 (91.07) | identical; log stays 7 lines — no extra warnings/diagnostics |
| `full,static,interp` | 57,234/57,319 | 26.97 | 613.3 | 97,508,656 (92.99) | terrabuilder-style; adds 7,331 interp-entry methods, +2.0 MiB |
| `static` (no `full`) | 17,718/17,741 | 11.61 | 275.3 | 40,222,760 (38.36) | only the assembly's own IL bodies (~metadata method count); **no generic instantiations** — likely insufficient for no-JIT runtime without `full` |
| `static,interp,direct-icalls,direct-pinvoke` (no `full`) | **0/0** | 0.27 | 22.6 | 144,576 (0.14) | **trap**: with `interp` and no `full`, nothing is compiled; object is an empty stub |

Other probe evidence:
- Without `static`: `The 'direct-pinvoke' flag, 'direct-pinvokes', and 'direct-pinvoke-lists' AOT options also require the 'static' AOT option.` (so `static` is mandatory with `direct-pinvoke`/`direct-icalls`).
- `--aot=static` (no `full`) on `xTile.dll`: 356/356 compiled, object 427,208 B (vs 14,506,152 B with `full`) — same pattern.
- `mono-aot-cross` exit code is 0 for successful compiles and 1 for `CPExtBmFont.dll`-style load failures; wall time is dominated by the compiler JIT/generation + `aarch64-none-elf-as` (e.g. Stardew: `JIT time: 8036 ms, Generation time: 4012 ms, Assembly+Link time: 15272 ms`).

Registration symbol for the game module (space is percent-encoded `_20_` by Mono):

```
Linking symbol: 'mono_aot_module_Stardew_20_Valley_info'   (D, in .data.rel.ro)
```

Method table shape matches the terrabuilder contract: `.data.rel.ro` is the only method table, entries are ARM64 `BL`
(`R_AARCH64_CALL26` relocations), e.g. `Stardew Valley.dll.o`: 53,976 CALL26 / 5,262 other entries; `MonoGame.Framework.dll.o`:
18,898 CALL26 / 2,055 other entries.

### 5.2 Link-time native symbol inventory (with `direct-pinvoke`)

Unique undefined symbols across the 14 raw objects: **2,988**. Because `direct-pinvoke` makes every referenced P/Invoke a
direct call, **all** of them must resolve at link time even if never executed:

| Category | Unique symbols | Examples / source |
|---|---:|---|
| `GalaxyCSharpGlue` | 1,117 | `CSharp_GalaxyfApi_*` (from `GalaxyCSharp.dll`) |
| `libSkiaSharp` | 901 | `sk_*`, `gr_*` (from `SkiaSharp.dll`) |
| `steam_api64` | 896 + 25 | `SteamAPI_*` (896) plus `SteamClient`, `SteamEncryptedAppTicket_*`, `SteamGameServer*`, `SteamInternal_*` (25) |
| Win32 / loader (`user32`/`imm32`/`ole32`/clipboard/kernel32) | 18 | `CallWindowProc`, `SetWindowLong`, `ImmGetContext`, `ImmAssociateContext`, `CoInitializeEx`, `CoUninitialize`, `GetClipboardData`, `OpenClipboard`, `CloseClipboard`, `EmptyClipboard`, `SetClipboardData`, `GlobalLock`/`GlobalSize`/`GlobalUnlock`, `IsClipboardFormatAvailable`, `GetProcAddress`, `LoadLibraryW`, `LoadLibrary` |
| `SDL2` (clipboard) | 2 | `SDL_GetClipboardText`, `SDL_SetClipboardText` (`NativeClipboard.WindowsSdlClipboard` in `Stardew Valley.dll`) |
| `liblwjgl_lz4` | 3 | `Java_org_lwjgl_util_lz4_LZ4_LZ4_1compressBound`, `..._nLZ4_1compress_1default`, `..._nLZ4_1decompress_1safe` |
| Objective-C runtime | 3 | `objc_getClass`, `objc_msgSend`, `sel_registerName` |
| libc/dl/SWIG misc | 9 | `dlopen`, `dlsym`, `eglGetProcAddress`, `gnu_get_libc_version`, `uname`, `CustomExceptionRegisterCallback`, `SWIGRegisterExceptionArgumentCallbacks_GalaxyInstance`, `SWIGRegisterExceptionCallbacks_GalaxyInstance`, `SWIGRegisterStringCallback_GalaxyInstance` |
| Mono runtime (resolved by `libmonosgen-2.0.a`) | 14 | `mono_create_corlib_exception_0/1/2`, `mono_gc_wbarrier_range_copy`, `mono_gsharedvt_value_copy`, `mono_marshal_clear_last_error`, `mono_marshal_get_type_object`, `mono_marshal_set_last_error`, `mono_monitor_enter_fast`, `mono_monitor_enter_v4_fast`, `mono_threads_detach_coop`, `mono_threads_enter_gc_safe_region_unbalanced`, `mono_threads_exit_gc_safe_region_unbalanced`, `mini_init_method_rgctx` |

(Full sorted list: `work/logs/raw-undefined-symbols.txt`.) MonoGame's own SDL/OpenAL calls do not show up here because
MonoGame 3.8.0 binds them dynamically through `FuncLoader`/`Marshal.GetDelegateForFunctionPointer` — still a runtime blocker
(see smapi-aot.md), just not an AOT-compile/link-time symbol. The three big groups (Galaxy/Steam/Skia) plus TextCopy/Win32 and
LWJGL LZ4 are exactly the libraries that smapi-aot.md §3.2 says must be patched out or stubbed; when stubbed/removed, those
~2,939 undefined symbols disappear before linking.

---

## 6. ILLink trimming experiment

Inputs staged in `work/illink/game`: the 15 managed game/third-party DLLs (10,106,616 B), with `.NET 6` `mscorlib.dll`/`netstandard.dll`
removed and native `GalaxyCSharpGlue.dll` removed; `-d` = game, CoreLib dir (5,572,096 B), SDK framework dir (18,624,512 B);
total input 34,303,224 B (32.71 MiB). Two roots configurations:

| Run | Roots | Exit | Output | Notes |
|---|---|---|---:|---|
| naive (mirrors `stage_aot.sh` over a raw game dir) | every `*.dll` in `game/` incl. native `GalaxyCSharpGlue.dll` | **134 (abort)** | 0 DLL | `ILLink: error IL1012` + `Unhandled exception. System.BadImageFormatException: Format of the executable (.exe) or library (.dll) is invalid.` at `Mono.Cecil.PE.ImageReader.ReadOptionalHeaders` ← `RootAssemblyInput.LoadAssemblyFile` |
| all managed roots (15 DLLs, incl. `CPExtBmFont.dll`) | `-a` for each managed game DLL | 0 | **72 DLLs, 16,695,296 B (15.92 MiB)**, 159 warnings | 2.05× smaller than the raw inputs (48.7% of bytes); includes trimmed CoreLib (3,115,520 B), trimmed `Stardew Valley.dll` (5,391,360 B), `MonoGame.Framework.dll` (1,985,024 B), `System.Private.Xml.dll` (1,580,032 B), etc. |
| all managed except `CPExtBmFont.dll` | 14 roots | 0 | 71 DLLs, 16,690,688 B | differs only by the `CPExtBmFont.dll` copy (5,120 B) |
| single root `Stardew Valley.dll` | `-a game/Stardew Valley.dll` | 0 | 58 DLLs, 14,839,296 B (14.15 MiB), 96 warnings | closure from the game only; drops some framework assemblies |

Warning categories (all-roots run): IL2075 74, IL2026 27, IL2070 17, IL2057 10, IL2060 8, IL2072 5, IL2080 3, IL2067 3, IL2091 2,
IL2077 2, IL2046 2, plus 1 each IL2100/IL2090/IL2087/IL2062 (159 total; `ILLink.LinkAttributes.xml(10,4): warning IL2100: XML
contains unsupported wildcard for assembly 'fullname' attribute`). None are errors, but they identify code that trimming will
silently break without extra descriptors/roots:

- `StardewValley.SaveSerialization.Vector2Writer.InitCallbacks` (IL2046), `BmFont.FontLoader.Parse` → `XmlSerializer` (IL2026)
- `Netcode.NetRefTypes.GetType` (`Assembly.GetType`), `Netcode.NetRefTypes.ReadType` (`Type.MakeGenericType`),
  `Netcode.NetRefBase<T,TSelf>.createType` (`Activator.CreateInstance(Type)`), `Netcode.Validation.NetFieldValidator.ValidateNetFields`
- `Force.DeepCloner.*` (`MakeGenericMethod`, `Expression.Property`, reflection helpers)
- `Microsoft.Xna.Framework.Content.ContentTypeReaderManager.LoadAssetReaders` (`Type.GetType`), `ContentExtensions.GetDefaultConstructor`
- `Lidgren.Network.NetBuffer.ReadAllFields/WriteAllFields/ReadAllProperties/WriteAllProperties`
- `StardewValley.Buildings.Building.createIndoors`, `ObjToStr.Format`, `TextCopy.BlazorClipboard` (`MakeGenericMethod`), `Galaxy.Api.*` SWIG callbacks

### 6.1 AOT of the ILLink-trimmed set (71 of 72 compiled)

Paths: `--path=out-all2 --path=CORE --path=FW`; flags `full,static,direct-icalls,direct-pinvoke`. CoreLib ran first (trimmed
`System.Private.CoreLib.dll`, new MVID — the trimmed BCL must therefore be the one shipped in ROMFS/runtime). **Total 86.81 s
single-threaded, 340.6 MiB (357,158,608 B) of objects, peak RSS 531 MiB.** The only failure is again `CPExtBmFont.dll` (same
missing `MonoGame.Framework.Content.Pipeline` reference). Non-trivial modules:

| Trimmed assembly | Compiled | Wall s | RSS MiB | Object MiB | `.text` MiB |
|---|---:|---:|---:|---:|---:|
| `Stardew Valley.dll` | 46,281/46,304 | 19.63 | 531.2 | 77.97 | 23.86 |
| `System.Private.CoreLib.dll` | 35,020/35,565 | 11.15 | 362.7 | 48.59 | 13.36 |
| `System.Private.Xml.dll` | 14,232/14,232 | 4.88 | 148.3 | 20.32 | 5.51 |
| `MonoGame.Framework.dll` | 13,214/13,310 | 3.73 | 121.1 | 17.01 | 4.65 |
| `System.Text.RegularExpressions.dll` | 10,165/10,173 | 4.23 | 113.1 | 16.94 | 4.37 |
| `System.Linq.Expressions.dll` | 11,741/11,741 | 3.63 | 111.4 | 15.12 | 3.84 |
| `System.Net.Http.dll` | 8,683/8,684 | 3.18 | 97.5 | 13.36 | 3.44 |
| `System.Net.Security.dll` | 6,067/6,067 | 2.42 | 66.4 | 9.27 | 2.34 |
| `SkiaSharp.dll` | 8,231/8,232 | 2.07 | 75.9 | 9.36 | 2.31 |
| `System.Runtime.Numerics.dll` | 4,702/4,744 | 1.77 | 54.3 | 7.23 | 1.97 |
| `System.Linq.dll` | 4,398/4,409 | 1.72 | 52.3 | 6.67 | 1.76 |
| `System.Diagnostics.DiagnosticSource.dll` | 4,835/4,919 | 1.72 | 52.5 | 6.92 | 1.74 |
| `System.Private.Uri.dll` | 3,992/3,992 | 1.57 | 49.5 | 6.16 | 1.72 |
| `System.Net.Sockets.dll` | 4,576/4,576 | 1.57 | 50.5 | 6.52 | 1.66 |
| `System.Net.Primitives.dll` | 4,236/4,242 | 1.57 | 48.0 | 6.12 | 1.61 |
| `System.Collections.dll` | 4,099/4,099 | 1.57 | 48.5 | 6.02 | — |
| `System.Formats.Asn1.dll` | 3,889/3,889 | 1.57 | 46.1 | 5.75 | — |
| `System.Security.Cryptography.dll` | 4,344/4,344 | 1.52 | 47.1 | 6.16 | — |
| `StardewValley.GameData.dll` | 3,935/3,935 | 1.47 | 43.4 | 5.47 | — |
| `xTile.dll` | 3,409/3,409 | 1.37 | 42.2 | 4.87 | — |
| `Lidgren.Network.dll` | 3,522/3,522 | 1.32 | 43.0 | 5.02 | — |
| `TextCopy.dll` | 2,975/2,975 | 1.22 | 37.4 | 4.47 | — |
| `System.Data.HashFunction.Core.dll` | 3,057/3,057 | 1.22 | 38.3 | 4.53 | — |
| `System.Threading.Channels.dll` | 2,990/2,990 | 1.22 | 37.8 | 4.47 | — |
| `System.Collections.Concurrent.dll` | 2,921/2,921 | 1.17 | 37.5 | 4.41 | — |
| `System.Net.NameResolution.dll` | 3,151/3,151 | 1.17 | 38.7 | 4.57 | — |
| `System.Data.HashFunction.xxHash.dll` | 2,661/2,661 | 1.12 | 35.4 | 4.02 | — |
| `System.Console.dll` | 2,729/2,729 | 1.07 | 35.2 | 4.00 | — |
| `Steamworks.NET.dll` | 3,959/3,959 | 1.02 | 38.8 | 4.37 | — |
| `GalaxyCSharp.dll` | 3,270/3,270 | 0.82 | 37.7 | 4.01 | — |
| remaining 41 modules (facades/small framework) | 0/0 … 131/131 | ≤0.2 each | 11.2–11.6 | 0.00–0.13 each | — |
| `CPExtBmFont.dll` | — | 0.03 | 11.5 | 0 (no object) | **FAIL** (same missing reference) |

Totals of the 71 trimmed objects: **`.text` 92.63 MiB, `.rodata` 55.23 MiB, `.data.rel.ro` 0.96 MiB, `.data`/`.bss` 2.45 MiB
→ 151.28 MiB loadable**, 340.6 MiB of object files. Trimmed `Stardew Valley.dll.o`: 50,290 table entries, 46,281 `R_AARCH64_CALL26`
relocs, 4,009 other entries; `.text` 23.86 MiB, `.rodata` 10.49 MiB.

Trimming effect on the game module alone: 53,976 → 46,281 compiled targets (−14.2%), 91.07 → 77.97 MiB object (−14.4%),
28.5 → 19.6 s (−31%), 598 → 531 MiB peak RSS. On the whole set, trimming lets the full closure fit in 72 ROMFS DLLs / 15.9 MiB
and 86.8 s of non-LLVM AOT instead of an unbounded untrimmed framework.

---

## 7. Size, reach and time budgets

- **±128 MiB `BL` reach for AOT method tables** (see mono-nx.md §4.5): the trimmed 71-object set has **92.63 MiB of `.text`**.
  Adding Mono runtime + launcher `.text` (hello's entire NRO `.text` for 7 modules was 16.4 MB; runtime/launcher is a few MiB)
  lands around ~97–105 MiB, i.e. inside 128 MiB with roughly **20–30 MiB headroom** for the base game — comparable to
  terrabuilder's tModLoader projection (~110.8 MiB, 17 MiB headroom) and consistent with "non-LLVM base game is feasible;
  mods/extra modules will need LLVM or a smaller module set". The untrimmed raw game set alone already has 56.28 MiB `.text`
  plus non-trimmed CoreLib/framework, so **trimming (or leaving framework interpreted) is required** to stay in reach.
  Use the terrabuilder-style linker script placing `.mono_aot_method_tables` next to `.text` (`aot-method-tables.ld` / `.specs`).
- **Object size vs metadata size**: AOT objects are ~15–22× the trimmed DLL bytes (72 DLLs = 15.9 MiB → 340.6 MiB objects,
  151.3 MiB loadable). Most of each `.o` file is `.debug_*` + `.rela.*` + symbol tables; the final ELF only takes the loadable
  sections.
- **Time estimate**: raw non-LLVM AOT of the 14 game modules = **187.5 s single-threaded** (sum; largest `MonoGame.Framework.dll`
  49.1 s, `Stardew Valley.dll` 28.5 s). Trimmed full 72-module set = **86.8 s single-threaded** (~30 s with 3 parallel jobs;
  the SDK has 20 cores available). LLVM is **not available** in rel-3 (`mono-aot-cross` is the Debug non-LLVM build); LLVM AOT
  would need terrabuilder's `aot-compiler` component (mono-nx.md §4.3) and is untested here.

---

## 8. Blockers and concrete next steps for `scripts/stage_aot.sh` / the game AOT pipeline

1. **Sanitize `GAME_ASSEMBLIES` before ILLink/AOT.**
   - Reject native DLLs (any PE without CLI metadata): `GalaxyCSharpGlue.dll` (1.9 MB native) is in the game folder and makes
     ILLink abort with `IL1012` / `BadImageFormatException` (exit 134) if rooted. Add a managed-PE check or an explicit allow-list.
   - Exclude `CPExtBmFont.dll` (needs absent `MonoGame.Framework.Content.Pipeline`; AOT fails with "Could not load file or
     assembly"). It is a Content Pipeline extension, not referenced by the game.
   - Do not stage the 227 `.NET 6` runtime/native DLLs from the self-contained publish folder (`System.Private.CoreLib.dll`
     6.0 10.6 MB, `mscorlib`, `netstandard`, `api-ms-win-*`, hostfxr/coreclr, …). The AOT/reference set must be the 14 managed
     game/third-party DLLs + the mono-nx SDK `net9.0-libnx` BCL. In particular, do not put the game directory ahead of the SDK
     CoreLib/framework dirs in `--path`/`-d` if it contains a `.NET 6` `System.Private.CoreLib.dll`/facades (search-order
     shadowing / MVID mismatch). The pipeline's `stage_prepare.sh` currently copies top-level `*.dll`; `stage_aot.sh` must
     filter, or `prepare` must stage only the game's managed assemblies.
2. **Keep the AOT flag contract.** For no-interpreter FULL AOT use `full,static,direct-icalls,direct-pinvoke` (matches
   `native/hello/build.sh` and the `stage_aot.sh` default; verified on all 14 game modules). If the project ever experiments
   with `interp`, note `static,interp,...` **without `full` compiles 0/0** (silent empty object) — `full` is mandatory with
   `interp`. `direct-pinvoke`/`direct-icalls` require `static`.
3. **Ship trimmed inputs, MVID-bound.** ILLink's all-root trim gives 72 DLLs / 15.9 MiB and 71/72 AOT OK. Trimmed assemblies
   have new MVIDs; the ROMFS DLLs must be the exact trimmed bytes that were AOT-compiled, and CoreLib's AOT object is the
   trimmed CoreLib. `stage_aot.sh` TODO "MVID/assembly identity binding" should be implemented (parse `.rodata` `image_table`
   from each object, compare names+MVIDs against the staged/ROMFS DLLs — terrabuilder's `validate_runtime_metadata` pattern;
   `mono_aot_module_<Assembly>_info` symbol discovery via `nm`/`Linking symbol:`; register CoreLib first: `mono_aot_module_System_Private_CoreLib_info`,
   then game modules, e.g. `mono_aot_module_Stardew_20_Valley_info`).
4. **Write Stardew/MonoGame/XmlSerializer trimming descriptors before trusting trim.** The ILLink run completes with 159
   warnings (IL2075/IL2026/IL2070/IL2057/IL2060) on the very reflection paths the game needs: `Netcode.NetRefTypes` (assembly-
   qualified `Type.GetType`, `MakeGenericType`), `Netcode.NetRefBase<T,TSelf>.createType` (`Activator.CreateInstance`),
   `BmFont.FontLoader.Parse`/save `XmlSerializer`, `Force.DeepCloner`, `MonoGame ContentTypeReaderManager.LoadAssetReaders` /
   `ContentExtensions.GetDefaultConstructor`, `Lidgren.NetBuffer.ReadAllFields/Properties`, `Building.createIndoors`,
   `ObjToStr.Format`. Either add linker XML `-x` descriptors to keep these types/members (and all save/data model types), or
   defer trimming for the game/serialization assemblies (keep whole) and trim only the framework. Otherwise the AOT build will
   succeed while runtime reflection fails with missing metadata. Also note FULL AOT needs every framework assembly that can
   load at runtime in the trimmed set (runtime `Assembly.Load`/dynamic `Type.GetType` targets are outside the static closure).
5. **Resolve the direct-pinvoke symbol wall before linking** (or keep the dl-shim path). Raw objects reference 2,988 unique
   native symbols: GalaxyCSharpGlue 1,117, libSkiaSharp 901, steam_api64 896 + 25, Win32/loader 18, Mono runtime 14, SDL2
   clipboard 2, LWJGL LZ4 3, Objective-C 3, libc/dl/SWIG misc 9. With `direct-pinvoke` the link fails unless all exist; stub/rewrite
   `Steamworks.NET`, `GalaxyCSharp`, `SkiaSharp`, TextCopy/clipboard, `LWJGL.LZ4` (and patch `Program.get_sdk`,
   `Game1.takeMapScreenshot`, `DesktopClipboard`, `KeyboardInput`, `Program..cctor` LZ4 as in smapi-aot.md §3.1–3.2) **before**
   AOT so the stub methods have no P/Invokes and no dead dependencies. Alternative: drop `direct-pinvoke`/`direct-icalls` and
   use the dl-shim (terrabuilder style) — still no interpreter, but unresolved libraries only fail when called.
6. **Watch the 23 skipped methods in `Stardew Valley.dll`** (`Compiled: 53976/53999`; trimmed 46,281/46,304). Exit code is 0
   and no warning is emitted even with `verbose`/`print-skipped`. Decide whether to accept or surface them (e.g. a later check
   comparing compiled count to method table entries and/or testing those methods); they have no native code under
   `MONO_AOT_MODE_FULL`.
7. **±128 MiB reach**: base-game trimmed `.text` 92.63 MiB (Stardew 23.86, CoreLib 13.36, Xml 5.51, MonoGame 4.65, Regex 4.37,
   Linq.Expressions 3.84, Net.Http 3.44, …) leaves ~20–30 MiB for runtime/launcher and any mods before `CALL26` tables go out
   of range. Plan the linker script now (`aot-method-tables.ld` + specs), measure the actual final `.text` at link time, and
   budget LLVM AOT (`aot-compiler` toolchain component, not in rel-3) or fewer AOT modules (AOT+interp mode / module policy)
   for modded builds.
8. **Runtime blockers are untouched by this spike.** `mono-aot-cross` happily compiles Stardew's Reflection.Emit, `DynamicMethod`,
   `LambdaExpression.Compile`, `Force.DeepCloner`, `MakeGenericMethod`, MonoGame `FuncLoader` and `XmlSerializer` code — they
   will compile and then fail (or silently misbehave) at runtime under `MONO_AOT_MODE_FULL` unless the smapi-aot.md patches
   (LocalMultiplayer no-op, KeyboardInput no-op, DeepCloner removal, XmlSerializer reflection mode/pregen, Json.NET LateBound,
   DesktopVK/MonoGame static binding, offline Harmony) are applied before AOT.

---

## 9. Artifacts retained (outside the repo)

`C:\Users\DreadLord\AppData\Local\Temp\opencode\stardew-aot\`:

- `scripts/` — all container scripts and the measurement wrapper (`aot_run.py`; `results.jsonl` schema)
- `work/game/` — 18 copied game files (15 managed game DLLs + 2 facades + native `GalaxyCSharpGlue.dll`); game folder untouched
- `work/logs/` — every `mono-aot-cross` log (`raw-*.log`, `trim-*.log`, `stardew-*.log`, `raw-undefined-symbols.txt`)
- `work/out/raw/` — 14 raw AOT objects + `probe/`
- `work/out/trimmed/` — 71 trimmed AOT objects
- `work/out/variants/` — 4 flag-variant objects for `Stardew Valley.dll`
- `work/illink/` — staged game dir, ILLink logs (`illink-all.log`, `illink-all2.log`, `illink-stardew.log`) and outputs (`out-all2/` 72 DLLs, `out-stardew/` 58 DLLs)
- `work/results.jsonl` — every run with command, rc, wall time, peak RSS, object bytes
- `work/tools/refs/` — small `System.Reflection.Metadata` inspector used for the inventory (§1.1)

All containers from this spike used `--rm` and completed; no processes were left running. Only this file was added to the repo.
