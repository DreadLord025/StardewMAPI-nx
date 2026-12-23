# Mono LLVM AOT for the Switch build — feasibility, cost and expected benefit

**Date:** 2026-12-21
**Scope:** can we use Mono's LLVM AOT backend (`--aot=llvm` + `mono-aot-cross --llvm`) for StardewMAPI-nx, what does
the current SDK have, how do we get an LLVM-enabled `mono-aot-cross`, what does it change for size/time/performance?
Research only: no repository code was edited except this new file; no commits/pushes; no game AOT/NSP build.
All scratch work is under `C:\Users\DreadLord\AppData\Local\Temp\opencode\llvm-aot-research\`.
Conventions: "rel-3 SDK" = mono-nx SDK rel-3 extracted at `/opt/mono-nx-sdk` in
`stardewmapi-nx-toolchain:20260219-rel3`; "tb bundle" = terrabuilder-nx prebuilt toolchain
`terrabuilder-toolchain-2026-11-01.tar.xz`; **[inference]/[estimate]/[unverified]** mark anything not directly measured.

---

## 0. TL;DR / recommendation

1. **The rel-3 SDK has no LLVM AOT.** Verified inside the container: `mono-aot-cross --version` prints
   `LLVM: supported, not enabled.`; `--aot=llvm` fails with `Mono Warning: --llvm not enabled in this runtime.` /
   `--aot=llvm requires a runtime compiled with llvm support.`; no `*llvm*` files in `/opt/mono-nx-sdk`; the image
   has no clang/opt/llc/lld/llvm tools; `libmonosgen-2.0.a` contains only `llvmonly-runtime.c.obj` and the LLVM
   *runtime helper* stubs (48 `llvm` symbols, 0 undefined) — the target runtime is already built with the LLVM
   helper code (`mono_llvm_cpp_catch_exception`, `mono_llvm_cpp_throw_exception`, `mono_aot_init_llvm_method`,
   `mono_llvm_start/stop_native_unwind`, `mono_unwind_decode_llvm_mono_fde`), just no LLVM code generator.
2. **An LLVM-enabled compiler is obtainable and works against our rel-3 assemblies.** The terrabuilder prebuilt
   toolchain bundle (pinned release asset, SHA-256 verified below) contains a 5-file `aot-compiler/` component
   (141,351,456 B): `mono-aot-cross` (`Mono 9.0.3.0`, `Architecture: arm64`, **`LLVM: yes(1900)`**, `Suspend:
   cooperative`), `opt` + `llc` (**LLVM 19.1.0**, AArch64 target registered) and `libc++.so.1` + `libc++abi.so.1`.
   It compiled SDK/trimmed Stardew assemblies with our exact current `--aot=` flags in a plain rel-3 container
   (`rc=0`, no clang needed at compile time).
3. **Effect on code size is positive (smaller, not larger).** Measured with the same flags
   (`full,static,direct-icalls,direct-pinvoke` + all 7 current trampoline pools):
   - `System.Collections.dll` (SDK Debug, 11,108 methods): `.text` 4,139,800 → 3,520,144 B (**−15.0 %**), loadable-ish
     sections 7.69 → 5.86 MB (**−23.8 %**), wall 7.4 → 106.8 s (14.4×).
   - Trimmed Stardew modules (from the current 81-module set, `final-builds/mods`):
     `ContentReaders.dll` 1,478,448 → 1,136,104 B (**−23.2 %**), 2.2 → 25.9 s;
     `StardewModdingAPI.dll` 4,778,768 → 3,852,372 B (**−19.4 %**), 27.7 → 84.9 s;
     `System.Private.Xml.dll` 5,853,488 → 4,720,580 B (**−19.4 %**), 9.9 → 103.3 s.
   - Corroborated by terrabuilder's tModLoader data: LLVM code 29.8 MiB vs 43.1 MiB non-LLVM (−30.9 %), NRO
     1,059,922,182 → 1,034,653,958 B, median fps 42.9 vs 34.1 in the run before.
   - **[estimate]** If the large Stardew modules shrink similarly (~15–20 %), the 81-module `.text` (121.5 MB) could
     drop by ~10–20 MB: CALL26 headroom grows from 2.53 MiB to roughly 12–22 MiB and the NRO (266.35 MB, only
     2.08 MB under NeXium's 256 MiB cap) drops by a similar amount. `MONO_INLINELIMIT=60` gives back ~0.5 MB/MB
     (terrabuilder: +5 MB NRO), so default 30 is the size-friendliest.
4. **Cost:** LLVM AOT is 3–14× slower to compile per module (single-threaded `opt`/`llc`), needs its own temp dir
   per module and both objects linked (main `.o` + `-llvm.o` sidecar, 11–19 % more object bytes on disk,
   7k–29k sections, extended ELF section numbering for big modules). No runtime change is needed (rel-3
   `libmonosgen-2.0.a` already defines everything LLVM objects import; `aot-compiler.c`/`aot-runtime.h` are
   byte-identical to the rel-3-era `libnx` branch, `MONO_AOT_FILE_VERSION 186`).
5. **Recommendation:** **pursue as a targeted, opt-in optimization, not as an all-modules switch and not as the
   first priority.**
   - Do it first as a smoke test (hello-sized NRO, then `System.Private.Xml`/`Stardew Valley` module) using the
     extracted tb `aot-compiler`; measure real `.text`/CALL26/NRO and save-load/fps deltas.
   - For a shipped toolchain, build the LLVM `mono-aot-cross` ourselves in a derived image layer from the MIT
     `JohnUzoka/dotnet_runtime` fork (recipe in §4B; uses Microsoft's pinned LLVM 19.1 NuGet packages, no LLVM
     source build/tablegen) or vendor it with LLVM's Apache-2.0-with-LLVM-exception notice; do not silently rely on
     the terrabuilder bundle (its repo has no license; see `mono-nx.md` §7).
   - Immediate cheap simulation of the benefit: LLVM-compile only the top `.text` consumers
     (`Stardew Valley`, `System.Private.CoreLib`, `System.Private.Xml`, `MonoGame.Framework`,
     `System.Text.RegularExpressions`, `System.Linq.Expressions`) — this is where most of the CALL26/NRO budget sits.
   - Before spending the build time, note that save/load (60 s load / 20–30 s save on hardware) is dominated by
     **native runtime reflection metadata searches** (`mono` C code in `libmonosgen-2.0.a`), which LLVM AOT does
     not change; the BCL reflection-cache patch (`save-load-performance.md`) and a Release runtime build
     (`-O3 -DNDEBUG`, see §7) attack that more directly. LLVM AOT helps managed compute (XML parse/write loops,
     string handling, game logic) and is the strongest lever for CALL26/NRO headroom after trimming.

---

## 1. Verified current SDK / toolchain state (commands and outputs)

All commands were run read-only in `stardewmapi-nx-toolchain:20260219-rel3` via
`docker run --rm --entrypoint /bin/bash -v <scratch>/scripts:/scripts:ro ... /scripts/<script>.sh`.
Logs: `llvm-aot-research\logs\inspect_sdk.clean.txt`, `inspect_sdk2.clean.txt`, `inspect_aotc.clean.txt`,
`trial_sc*.clean.txt`, `trial_mod_*.out.txt`.

### 1.1 `mono-aot-cross` (rel-3 SDK)

| Check | Output |
| --- | --- |
| path | `/opt/mono-nx-sdk/dotnet_runtime/artifacts/bin/mono/linux.x64.Debug/cross/linux-x64/libnx-arm64/mono-aot-cross` (5,628,192 B; `.dbg` 7,575,224 B alongside) |
| `--version` | `Mono JIT compiler version 9.0.3.0 (42.42.42.42424)` … `Architecture: arm64` … `Interpreter: yes` / **`LLVM: supported, not enabled.`** |
| ELF | x86-64 PIE; `.comment`: `GCC: (Debian 12.2.0-14+deb12u1) 12.2.0`, `Debian clang version 14.0.6`; `ldd` only libm/libc (no LLVM libs linked) |
| `--help` | no `llvm-path`/`llvmopts`/`llvmllc` options; `--llvm, --nollvm` switch listed as generic; `--help-devel` lists `--llvmonly` |
| `strings` | 79 `llvm` strings, including `--aot=llvm requires a runtime compiled with llvm support.`, `--aot=llvmonly requires a runtime compiled with llvm support.`, `Mono Warning: --llvm not enabled in this runtime.`, `llvm-path=`, `llvmopts=`, `llvmllc=`, `llvm-outfile=`, `temp-path=`, `llvmonly-runtime.c` |
| `.comment` / debug paths | `/mono-nx/dotnet_runtime/...` (built by mono-nx's Dockerfile against `exelix11/dotnet_runtime` branch `libnx`) |

### 1.2 Live behavior of `--aot=llvm` with the rel-3 compiler

Using the SDK framework assembly `System.Collections.dll` (`--path=<SDK CoreLib dir> --path=<SDK net9.0-libnx framework dir>`):

```text
# plain (works)
mono-aot-cross --path=... --aot=full,static,direct-icalls,direct-pinvoke,outfile=/tmp/sc.o,tool-prefix=aarch64-none-elf- System.Collections.dll
rc=0  Compiled: 11108/11108  object 17,235,248 B

# with llvm in --aot= (fails)
mono-aot-cross --llvm --aot=llvm,full,static,...,llvm-path=...,llvm-outfile=... System.Collections.dll
rc=1
Mono Warning: --llvm not enabled in this runtime.
--aot=llvm requires a runtime compiled with llvm support.
AOT of image .../System.Collections.dll failed.

# with only the --llvm CLI switch (rc=0 but silently non-LLVM)
mono-aot-cross --llvm --aot=full,static,...,llvm-path=...,llvm-outfile=... System.Collections.dll
rc=0  Mono Warning: --llvm not enabled in this runtime.   Compiled: 11108/11108  object 17,235,248 B (byte-identical size)
```

The gating is a compile-time `#if !defined(ENABLE_LLVM)` check in `mono/mini/aot-compiler.c`
(`aot_printerrf (acfg, "--aot=llvm requires a runtime compiled with llvm support.\n")`; fetched from
`JohnUzoka/dotnet_runtime` @ `terrabuilder-nx`, lines 14996–15002). `--aot=llvm` therefore requires an **LLVM-enabled
host `mono-aot-cross`**; it is not a target-runtime switch.

### 1.3 What the rel-3 SDK *does* contain

- `/opt/mono-nx-sdk` size 228 MB. Files matching `*llvm*` (case-insensitive): **none**. No `llvm/` dir, no `opt`,
  no `llc`, no `libLLVM*`. `dotnet_runtime/src` ships only `src/mono/System.Private.CoreLib` (ILLink XMLs), not Mono
  sources; no `config.h`/`config.log`/build logs in the SDK.
- `artifacts/obj/mono/libnx.arm64.Debug/out/lib/libmonosgen-2.0.a` (49,575,808 B, 277 members): members matching
  `llvm` = only `llvmonly-runtime.c.obj` (247,016 B). `nm -g --defined-only | grep -i llvm` = **48 defined, 0
  undefined**, all of them runtime helpers/stubs (`mini_llvm_init`, `mini_llvm_init_method`,
  `mini_llvmonly_*`, `mono_llvm_cpp_catch_exception`, `mono_llvm_cpp_throw_exception`,
  `mono_llvm_start_native_unwind`, `mono_llvm_stop_native_unwind`, `mono_unwind_decode_llvm_mono_fde`,
  `mono_aot_init_llvm_method`, `mono_set_use_llvm`, `mono_use_llvm`, …). There is no `mini-llvm.c.obj` /
  `mini-llvm-cpp.cpp.obj` / `llvm-jit.cpp.obj`; `ENABLE_LLVM` was off, while `llvm-runtime.cpp` (the C++ EH
  helpers) is compiled in (`ENABLE_LLVM_RUNTIME` or equivalent).
- SDK `mono-aot-cross` build hints: `mono-nx:build_mono.sh` / `gather_sdk.sh` build the Debug configuration and copy
  `artifacts/bin/mono/linux.x64.Debug/cross/linux-x64/libnx-arm64/` — `build_mono.sh` builds the host cross compiler
  with `BuildMonoAOTCrossCompiler=true` and **no** `/p:MonoAOTEnableLLVM=true` (fetched from
  `exelix11/mono-nx` master @ `285b277d`). That is why rel-3 has no LLVM.

### 1.4 Container image tools (rel-3 image)

- No `clang*`, `llvm-config`, `lld`, `ld.lld`, `llc`, `opt`, `llvm-objcopy/strip/ar/nm/objdump/link/lto*` on PATH.
- Installed LLVM-related Debian packages: `libllvm14 1:14.0.6-12`, `libclang1-14`, `libclang-cpp14` (shared runtime
  libs only, e.g. `/usr/lib/x86_64-linux-gnu/libLLVM-14.so.1`, `/usr/lib/llvm-14/lib/libclang.so.1` — no headers/tools).
- `devkitA64`: `aarch64-none-elf-gcc (devkitA64) 15.2.0`, `GNU ld (GNU Binutils) 2.45.1`; GCC LTO programs present
  (`lto1`, `lto-wrapper`, `liblto_plugin.so`, `aarch64-none-elf-lto-dump`); no `ld.lld`/gold wrappers.
- Debian 12 bookworm `apt-get update && apt-cache policy clang-19 lld-19` → **`clang-19 1:19.1.7-3~deb12u1` and
  `lld-19 1:19.1.7-3~deb12u1` are installable from `bookworm/main`** (verified 2026-12-21), so the terrabuilder
  `apt-get install clang-19 lld-19` step works on this base without extra repositories.
- `libnx/switch.specs` already passes `--gc-sections -pie -z text -z now …`; repo `src/native/Makefile` uses
  `aot-method-tables.specs` + `aot-method-tables.ld`.

---

## 2. How Mono LLVM AOT works (source evidence, Mono 9.0.3 / dotnet_runtime fork)

Sources fetched 2026-12-21 from `JohnUzoka/dotnet_runtime` branch `terrabuilder-nx` @
`7f043851e69466ca756ace3ab4299d372cda8063` (files under `llvm-aot-research\src\dotnet_runtime\`):

- **Pipeline** (`src/mono/mono/mini/aot-compiler.c`, `compile_llvm_file`, lines 10713–10900):
  1. `mono-aot-cross --llvm` emits LLVM bitcode (`temp.bc`) for methods the LLVM backend supports and assembles
     the usual Mono-backend code for the rest (`temp.s` → main object `NAME.dll.o`, contains
     `mono_aot_<prefix>jit_code_start/end`, `method_addresses`).
  2. `opt -f -disable-tail-calls -passes="default<O2>,place-safepoints" -spp-all-backedges -o temp.opt.bc temp.bc`
     (for `LLVM_API_VERSION >= 1600`; the runtime's LLVM is API 1900). `llvmopts=<args>` is prepended to these args.
  3. `llc -enable-implicit-null-checks -disable-fault-maps -march=aarch64 -asm-verbose=false -disable-gnu-eh-frame
     -enable-mono-eh-frame -mono-eh-frame-symbol=mono_aot_<Module>_eh_frame -disable-tail-calls
     -relocation-model=static -filetype=obj -o NAME.dll-llvm.o temp.opt.bc`
     (`-relocation-model=static` is chosen because our AOT uses `static`; `llvmllc=<args>` is appended after
     `-filetype=obj`, e.g. `-mcpu=cortex-a57`). The sidecar `-llvm.o` holds the LLVM-compiled functions (one
     `.text.<method>` section each), `mono_aot_module_<Name>_info`, `mono_aot_file_info`, `image_table`
     (`.rodata`) and the EH frame.
- **Options**: `--aot=llvm` selects LLVM where possible; `llvmonly` (LLVM only, experimental, needs clang + gsharedvt
  + runtime support) is **not** needed here; `llvm-path=<dir>/`, `llvm-outfile=<sidecar>`, `temp-path=<dir>` (writes
  fixed names `temp.s/.bc/.opt.bc/.o`, so each module needs its own dir), `llvmopts=`, `llvmllc=` are passed in the
  single comma-separated `--aot=` string (or via the `--llvm` CLI option). `--aot=llvm` is incompatible with
  `soft-debug` (`The 'soft-debug' option is not supported when compiling with LLVM.`); `direct-extern-calls`
  requires `llvm` + `static` (not used by us).
- **LLVM version and fork**: the fork pins LLVM **19.1.0-alpha.1.24575.1** via
  `eng/Versions.props` (`runtimelinuxx64MicrosoftNETCoreRuntimeMonoLLVMSdkVersion` /
  `…MonoLLVMToolsVersion`, same in `exelix11/dotnet_runtime` `libnx` and `JohnUzoka`'s branch) and restores NuGet
  packages `runtime.linux-x64.Microsoft.NETCore.Runtime.Mono.LLVM.{Sdk,Tools}` in `src/mono/llvm/llvm-init.proj`.
  The LLVM is Microsoft's `dotnet/llvm-project` fork (Mono calling conventions, EH tables), **prebuilt** —
  `llvm-init.proj` only copies NuGet tools; nothing builds LLVM/tablegen from source, so there are no
  cross-compile/tablegen problems for libnx. The C++ glue (`mini-llvm-cpp.cpp`) is compiled with the host clang;
  terrabuilder's `build_llvm_cross.sh` notes *"LLVM 19's bundled libc++ headers need clang >= 19 (clang-14 fails in
  mini-llvm-cpp.cpp)"* and passes `/p:Compiler=clang-19`.
- **Build properties** (terrabuilder `scripts/release_bcl/build_llvm_cross.sh`): after the offsets step
  `ROOTFS_DIR=/opt/devkitpro ./build.sh -s mono.aotcross /p:MonoGenerateOffsetsOSGroups=libnx`, the host cross
  compiler is built with
  `./build.sh -s mono /p:AotHostArchitecture=x64 /p:AotHostOS=linux /p:MonoCrossAOTTargetOS=libnx /p:SkipMonoCrossJitConfigure=true /p:BuildMonoAOTCrossCompilerOnly=true /p:MonoAOTEnableLLVM=true /p:Compiler=clang-19`
  (with `ROOTFS_DIR` unset). Output: `artifacts/bin/mono/linux.x64.Debug/cross/linux-x64/libnx-arm64/{mono-aot-cross,opt,llc}` + `libc++.so.1`,`libc++abi.so.1`.
  The upstream PR dotnet/runtime#92644 (2023-09-26) mentions `/p:MonoEnableLLVM=true` as well for some host
  configurations; terrabuilder's validated recipe sets only `MonoAOTEnableLLVM=true` (+ `Compiler=clang-19`).
- **Target runtime**: no LLVM-enabled target runtime is required for `--aot=llvm` in static mode. `aot-runtime.c`'s
  `mono_aot_init_llvm_method` is compiled unconditionally (lines 4901–4910; AOT-disabled stub at 6571–6577), and
  terrabuilder's hardware-validated `runtime` component is a plain Release `libmonosgen-2.0.a` (built by
  `build_runtime_release.sh` without any LLVM property) that runs LLVM-AOT'd `Terraria`, `FNA` and
  `System.Private.CoreLib`. pixelomer's separate fork additionally sets `/p:MonoEnableLLVMRuntime=true` when
  building its runtime + cross compiler (see §4C).

---

## 3. Obtaining an LLVM-enabled compiler

### 3A. Prebuilt: tb bundle `aot-compiler` (verified, usable now)

- Asset: `https://github.com/JohnUzoka/terrabuilder-nx/releases/download/toolchain-2026-11-01/terrabuilder-toolchain-2026-11-01.tar.xz`
  — 287,313,340 B (274 MiB), SHA-256 `952ef74b0e346e635c10bf58dde64ab66235eeb78ce1dc670d06dfc749802a87`
  (GitHub release asset + re-hashed locally: matches; 1.56 GB unpacked; manifest `created_at 2026-11-01T04:18:57Z`,
  built from source by `scripts/toolchain/build_from_source.py`, lock SHA-256 `d430e033…`).
- Extracting only `toolchain/aot-compiler/` + `toolchain/notices/` + `toolchain/manifest.json` (17.7 s with Windows
  bsdtar) gives the manifest's `aot-compiler` component (5 files, **141,351,456 B**, digest
  `5331a8bce8aa60b4c5a3b76bd8b45d28d9353045d666fa005f53a3ee252c5d5a`):

| File | Bytes | SHA-256 | Notes |
| --- | ---: | --- | --- |
| `mono-aot-cross` | 18,565,352 | `0c8cb50d7bba1aa9cd6caa06ea8643a11c3b1cbeca390996073385c5c1bdf97f` | `Mono JIT compiler version 9.0.3.0 (42.42.42.42424)`, `Architecture: arm64`, `LLVM: yes(1900)`, `Suspend: cooperative`, `GC: sgen (concurrent by default)`; `.comment`: `Linker: Debian LLD 19.1.7`, `Debian clang version 19.1.7`, `GCC 12.2.0`; needs `libc++.so.1`/`libc++abi.so.1` via `LD_LIBRARY_PATH=<aot-compiler>` |
| `opt` | 60,531,280 | `ac8785bb358d424dd181050bbffcae34e73bcacdd849737b59c032c35439597a` | `LLVM version 19.1.0`, Optimized build, targets include `aarch64`, `arm64` |
| `llc` | 60,548,136 | `7c4173be37b39f1dc2caea6494e64297ff8164708c04e5cb5d97590c5fa94abb` | `LLVM version 19.1.0`; `-O` default `-O2`; `--mcpu`, `--mattr`, `--relocation-model`, `--filetype` |
| `libc++.so.1` | 1,401,400 | `9233ff02fd30aba191b9a936eeb351d78682616fce2db29c08bbd1c3a581ca9c` | runtime dep of all three tools |
| `libc++abi.so.1` | 305,288 | `80bef63649f325c706768ecf9f29598429c712721b58c990117e86c826dbe534` | runtime dep |

  All three executables are x86-64 ELF PIE and run unchanged inside the rel-3 image (Debian 12 userland).
- Provenance/licence: `notices/THIRD_PARTY_NOTICES.md` lists "LLVM tools … Apache-2.0 WITH LLVM-exception …
  Toolchain bundle includes `llc`, `opt`, and LLVM-enabled `mono-aot-cross` for local AOT" and dotnet/runtime (Mono)
  MIT; `notices/licenses/LLVM-LICENSE.txt`, `dotnet-runtime-LICENSE.txt` are in the bundle. Note the terrabuilder-nx
  *repository* has no LICENSE (`mono-nx.md` §7): the binaries themselves are built from MIT/Apache sources, but
  redistributing them in our own toolchain should either rebuild from our own pinned recipe (§3B) or be treated as an
  external optional component with the notices above. Using the extracted component locally for experiments is fine.
- Compatibility with the rel-3 runtime/assemblies (verified):
  - `aot-compiler.c` (505,375 B) and `aot-runtime.h` (11,856 B) are **byte-identical** between
    `exelix11/dotnet_runtime` `libnx` @ `d75fa786b88e` (the commit made 14:56 UTC 2026-08-16, two minutes before
    mono-nx rel-3's commit `1b8accc4` at 14:58 UTC — rel-3's likely source revision **[inference]**) and
    `JohnUzoka/dotnet_runtime` `terrabuilder-nx` @ `7f043851`; `MONO_AOT_FILE_VERSION` = **186** in both.
  - `JohnUzoka/dotnet_runtime:terrabuilder-nx` = `exelix11:libnx` @ `289cdaa5d2` (2026-09-11) + 7 runtime fixes
    (compare API: ahead 7, behind 0; commits 2026-09-27…09-30: switch-table memory, sockets console, fake-mmap
    alignment, TLS destructor semantics, interpreter unwinding ×2, System.Native rename/fchmod). None touches
    `aot-compiler.c`/`aot-runtime.h`.
  - Undefined-symbol check on the three LLVM-compiled Stardew modules: besides the module's own symbols
    (`mono_aot_<Module>*`, defined in the main object/sidecar), **no** `mono_*`/`llvm*`/`mini_*` import is missing
    from the rel-3 `libmonosgen-2.0.a`. The target runtime needs no rebuild for LLVM AOT objects.
  - Not yet verified: actual link + boot of an LLVM-AOT NRO against the rel-3 runtime (see §8 next experiments).

### 3B. Build it ourselves (clean-room recipe; derived image layer)

Not executed here (disk/time; the tb bundle already provided the tools). Ingredients from terrabuilder's
`scripts/toolchain/Containerfile`, `scripts/release_bcl/build_llvm_cross.sh`, `docs/BUILDING.md` §2–3.5 and
pixelomer's `eng/libnx/build.py` (fetched 2026-12-21):

1. **Base image**: `stardewmapi-nx-toolchain:20260219-rel3` (already has devkitA64 20260219, .NET SDK 9.0.102 at
   `/usr/local/dotnet`, git, curl, python3, ninja-build/cmake) or the raw `devkitpro/devkita64:20260219`. Add the
   mono-nx/devkitPro Dockerfile build deps (terrabuilder's Containerfile): `cpio build-essential gettext
   liblttng-ust-dev libkrb5-dev libunwind8-dev liblldb-dev tzdata clang-19 lld-19` (clang-19/lld-19 confirmed
   available from bookworm/main: `1:19.1.7-3~deb12u1`); `.NET SDK 9.0.102` pinned (not the .NET 11 SDK).
2. **Source**: `git clone --filter=blob:none -b terrabuilder-nx https://github.com/JohnUzoka/dotnet_runtime.git`
   and check out **`7f043851e69466ca756ace3ab4299d372cda8063`** (or `exelix11/dotnet_runtime` `libnx` @
   `d75fa786b88e`/`289cdaa5d2` for exact rel-3 lineage); apply `native/patches/mono-coop-managed-allocator.patch`
   and `native/patches/mono-aot-alc-resolve.patch` if using the terrabuilder fork (see `toolchain.lock.json`).
   Repo is large (~1 GB+ working tree; clone with `--filter=blob:none`).
3. **Offsets step** (Switch toolchain): `ROOTFS_DIR=/opt/devkitpro ./build.sh -s mono.aotcross
   /p:MonoGenerateOffsetsOSGroups=libnx` (needs `libclang.so` symlinked to `/usr/local/lib/libclang.so`, as
   mono-nx's Dockerfile does; terrabuilder relies on the image's `libclang-dev`).
4. **LLVM packages**: restored automatically by `src/mono/llvm/llvm-init.proj` (or run it explicitly:
   `dotnet.sh msbuild src/mono/llvm/llvm-init.proj -restore -t:Build /p:Configuration=Release /p:TargetOS=linux
   /p:TargetArchitecture=x64 /p:BuildArchitecture=x64 /p:AotHostArchitecture=x64 /p:AotHostOS=linux`) →
   `runtime.linux-x64.Microsoft.NETCore.Runtime.Mono.LLVM.Sdk` + `.Tools` version
   **`19.1.0-alpha.1.24575.1`** (≈1 GB for the SDK package alone per terrabuilder BUILDING.md). Network to
   nuget.org required.
5. **Host cross compiler**: unset `ROOTFS_DIR`, then
   `./build.sh -s mono /p:AotHostArchitecture=x64 /p:AotHostOS=linux /p:MonoCrossAOTTargetOS=libnx
   /p:SkipMonoCrossJitConfigure=true /p:BuildMonoAOTCrossCompilerOnly=true /p:MonoAOTEnableLLVM=true
   /p:Compiler=clang-19`
   → `artifacts/bin/mono/linux.x64.Debug/cross/linux-x64/libnx-arm64/{mono-aot-cross,opt,llc}` (+ `libc++.so.1`,
   `libc++abi.so.1`, terrabuilder's build stages them next to the three tools; copy from the LLVM package/`ldd` if
   missing). Verify `mono-aot-cross --version` contains `LLVM: yes(1900)`.
6. **Image/component packaging**: copy the 5 files to a toolchain component dir (e.g. `/opt/mono-nx-llvm/` or
   `toolchain/aot-compiler/`), record SHA-256s, add LLVM license + dotnet/runtime notice to
   `THIRD_PARTY_NOTICES.md`, and update `scripts/docker/Containerfile.toolchain` (ARGs for fork commit + bundle
   hash) or build a separate derived image `stardewmapi-nx-toolchain-llvm` so the current image stays untouched.
   Optionally add a `dotnet`/runtime build step with `/p:MonoEnableLLVMRuntime=true` if the runtime is ever rebuilt
   from source (pixelomer sets it; not required for rel-3, §2).

**Effort/risk**: terrabuilder's BUILDING.md says a full from-source toolchain takes "several hours" and ~30 GB
(runtime/BCL/Mesa/LLVM/NuGet); the LLVM cross-compiler step alone is ~3.4 GB of build output + ~1 GB LLVM SDK
NuGet package, and **[estimate]** 15–45 min on 8–20 cores (not measured here). Risks: NuGet package availability
for the alpha LLVM version, `clang-19`/libc++ header mismatch (mitigated by `Compiler=clang-19`), offsets step's
libclang path, and the fork's `--filter=blob:none` clone size. No LLVM/tablegen cross-build risk because LLVM is
consumed as prebuilt NuGet binaries. `mono-aot-cross` itself is x86-64 PIE linked against LLVM 19 statically plus
`libc++.so.1` (shipped together).

### 3C. Other Switch Mono+LLVM projects found

- **`pixelomer/mono-nx`** ("mono-nx with LLVM helpers", MIT, created 2026-09-13, pushed 2026-09-14, 0 releases,
  README states it is AI-assisted/GPT-6 Astra and not human-audited). It builds a Linux x64 LLVM cross compiler
  from `pixelomer/dotnet-runtime` branch `horizon-net9-mono` @ `53a63db1e7ea8bf965024a17f949494fc55db9c6`
  (`runtime.lock.json`: `"llvm": true`), `python3 build.py --aot-example`, then `./gather_sdk.sh`. Its
  `notes/LLVM.md` documents `mono-aot-cross --llvm --optimize=aggressive-inlining ... --aot=full,static,direct-icalls,direct-pinvoke,tool-prefix=...,llvm-outfile=...,llvm-path=...`,
  linking both ordinary and LLVM objects; its `eng/libnx/build.py` uses `MonoEnableLLVMRuntime=true` for the
  runtime and cross compiler, `MonoLibClang=<...>/libclang.so` for offsets, `MonoAOTEnableLLVM=true` for the host
  compiler and asserts `LLVM:\s+yes` in `--version`. No prebuilt binaries; useful as a second reference recipe.
  Not used here.
- `exelix11/mono-nx` upstream has no releases after rel-3 (rel-1 2026-07-03, rel-2/rel-3 2026-08-15/16; latest
  commits 2026-09-12 are docs only; 0 issues/PRs mention llvm) and its build scripts never enable LLVM.
- terrabuilder-nx is the only project found with **published, LLVM-enabled Switch Mono prebuilt tools** and
  hardware-tested LLVM AOT NROs (vanilla Terraria LLVM-compiles `Terraria` + `FNA`; tModLoader builds LLVM-compile
  `tModLoader.dll`, FNA and mod assemblies; framework CoreLib/Regex/Concurrent are LLVM-precompiled).

---

## 4. Measured results

### 4.1 Trial: LLVM vs non-LLVM with our flags (this research, rel-3 image + tb `aot-compiler`)

Command shape (identical `--aot=` flags for both backends, `--path=<trimmed|SDK CoreLib dir> --path=<SDK framework dir>`):

```sh
# non-LLVM (rel-3 SDK compiler)
mono-aot-cross --path=... --aot="full,static,direct-icalls,direct-pinvoke,ntrampolines=65536,nrgctx-trampolines=16384,nimt-trampolines=65536,ngsharedvt-trampolines=4096,nftnptr-arg-trampolines=2048,nrgctx-fetch-trampolines=2048,nunbox-arbitrary-trampolines=4096,outfile=NAME.o,tool-prefix=aarch64-none-elf-" NAME.dll
# LLVM (tb aot-compiler)
LD_LIBRARY_PATH=/aotc /aotc/mono-aot-cross --llvm --path=... \
  --aot="full,static,direct-icalls,direct-pinvoke,ntrampolines=65536,...,outfile=NAME.o,llvm-path=/aotc/,llvm-outfile=NAME-llvm.o,temp-path=TMPDIR,tool-prefix=aarch64-none-elf-" NAME.dll
```

| Module (source) | Backend | Methods compiled | Wall | `.text` (B) | Δ `.text` | `.rodata` (B) | Object(s) on disk (B) | Sections | Notes |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| `System.Collections.dll` (SDK Debug framework) | non-LLVM | 11,108/11,108 | 7.4 s (JIT 2.7 + gen 0.8 + asm 3.7 s) | 4,139,800 | — | 3,395,329 | 17,235,248 | 20 | `.data.rel.ro` 44,984; `.bss` 108,896; loadable 7,689,633 |
| | LLVM | 11,109/11,109 | 106.8 s (JIT 11.9 + gen 5.1 + link/asm 88.5 s) | 3,520,144 (main 489,096 + sidecar 3,031,048) | **−15.0 %** | 2,176,713 | 19,335,296 (4,260,520 + 15,074,776) | 20 + 20,549 | `.data.rel.ro` 44,988; `.bss` 120,543; loadable 5,863,028 (**−23.8 %**) |
| `ContentReaders.dll` (trimmed, current 81-module set) | non-LLVM | 3,739/3,739 | 2.2 s (872 + 203 + 1,103 ms) | 1,478,448 | — | — | 5,722,840 | — | — |
| | LLVM | 3,740/3,740 | 25.9 s (1,503 + 953 + 22,341 ms) | 1,136,104 (55,352 + 1,080,752) | **−23.2 %** | 583,456 | 6,349,864 (1,031,040 + 5,318,824) | 20 + 7,382 | 1 temp dir, opt/llc once |
| `StardewModdingAPI.dll` (trimmed) | non-LLVM | 12,885/12,887 | 27.7 s (2,032 + 828 + 24,858 ms) | 4,778,768 | — | — | 20,426,072 | — | — |
| | LLVM | 12,911/12,913 | 84.9 s (4,035 + 5,016 + 74,293 ms) | 3,852,372 (440,280 + 3,412,092) | **−19.4 %** | 1,557,807 | 23,728,512 (5,900,152 + 17,838,360) | 20 + 24,600 | +26 methods vs non-LLVM |
| `System.Private.Xml.dll` (trimmed, BCL-patched) | non-LLVM | 14,905/14,905 | 9.9 s (3,112 + 1,548 + 5,244 ms) | 5,853,488 | — | — | 21,773,528 | — | — |
| | LLVM | 14,906/14,906 | 103.3 s (4,383 + 4,853 + 92,567 ms) | 4,720,580 (337,448 + 4,383,132) | **−19.4 %** | 1,378,833 | 25,948,024 (5,372,856 + 20,575,168) | 20 + 28,913 | extended ELF section numbering |

All four LLVM compiles exited `rc=0`, emitted `Executing opt: ...`/`Executing llc: ...` and
`Linking symbol: 'mono_aot_module_<Name>_info'` (symbol lives in the `-llvm.o` sidecar; main object defines
`mono_aot_<prefix>jit_code_start/end`, `method_addresses`). Exact commands used:
`llvm-aot-research\scripts\trial_llvm.sh`, `trial_summary.sh`, `trial_mod_llvm.sh`.

Observations:
- Compiled-method counts are equal or slightly higher under LLVM (SMAPI 12,885 → 12,911, +26), so the method
  table (`.data.rel.ro`) and CALL26 table stay about the same size.
- Object files on disk are 11–19 % larger (sidecar has one `.text.<method>`/`.rela.text.<method>` pair per method),
  but the loadable sections (which is what the NRO carries) are smaller.
- Non-LLVM AOT has a single `.text` per module, so linker `--gc-sections` cannot drop individual AOT methods;
  LLVM's per-method sections allow it in principle (method tables keep all AOT methods reachable, though).

### 4.2 Corroborating terrabuilder measurements (fetched docs, 2026-11-01)

- `tModLoader.dll` LLVM: 60,127/60,155 methods, `opt`+`llc` 25.6 min, whole build 38 min, LLVM object 124.6 MB,
  NRO 1,059,922,182 → 1,034,653,958 B (−25.3 MB); LLVM code 29.8 MiB vs 43.1 MiB non-LLVM (−30.9 %); CALL26
  projection 110.8 MiB (17 MiB headroom) → 97.4 MiB (31 MiB headroom). Non-LLVM AOT of the same module ≈ 2.5 min;
  one earlier LLVM run reported ≥55 min (32-bit ms counter wrap). Machine: 15 GB RAM, run alone
  (`docs/tmodloader-optimization-runbook.md` §1, `README.md`).
- `MONO_INLINELIMIT=60` vs default 30 on tModLoader LLVM: code 25.7 → 26.6 MB, Fargo's Souls 9.1 → 9.6 MB, NRO
  +5 MB; "AOT failures unchanged (28 in tModLoader.dll, 49 in FNA)" (runbook § inline limit 60).
- Hardware frame pacing (tModLoader, Fargo's Souls): first LLVM build run 39 median 42.9 fps vs 34.1 fps in run 38
  (p10 33.5, p90 60); later with more patches ~55 fps median (v16 run 42). LLVM inliner rejects methods containing a
  `throw` (runbook: `Tilemap.get_Item` required moving the throw to a `NoInlining` helper before it inlined).
- Prebuilt LLVM framework AOT (tb bundle `framework-aot.json`, Release runtime, `full,interp,static`): CoreLib
  75,232/75,890 methods, object 40,712,040 B + sidecar; log `JIT 52.8 s + Generation 11.0 s + Assembly/Link 1,595.5 s`
  (≈26.5 min); `System.Text.RegularExpressions` 17,318/17,396 methods, 6,582,504 B object, link 297 s; both with
  `ntrampolines=65536,nimt-trampolines=8192,ngsharedvt-trampolines=4096,nunbox-arbitrary-trampolines=2048` for CoreLib.
- What LLVM does **not** change: the C runtime (`libmonosgen-2.0.a`: reflection, GC, marshaling, type loading) is
  compiled by GCC, not by Mono AOT; save/load's 60 s/20–30 s cost is dominated by native reflection metadata
  searches (`save-load-performance.md` §2.3). LLVM AOT affects only AOT-compiled managed methods (game logic, XML
  reader/writer managed loops, string/collection code, math).

### 4.3 Projection for our build (estimates; confirm by experiment)

Current state (from `mods-link-budget.md` §8, 81-module mod set): AOT `.text` 121,500,256 B, ELF `.text`
132,227,472 B, `.mono_aot_method_tables` 1,202,780 B, max CALL26 displacement 131,560,280 B, **headroom
2,657,448 B (2.53 MiB)**, NRO 266,351,552 B (2,083,904 B under NeXium's 268,435,456 B cap). Vanilla 72 modules
(`aot-trampolines.md` §9): AOT `.text` 104,216,376 B, NRO 234,897,104 B.

Using the measured −15…−23 % `.text` reduction on the 3 trimmed modules, and −20 % assumed for the others
**[estimate]**:

| Module(s) | `.text` now (B) | LLVM @ −20 % (B) | Saving |
| --- | ---: | ---: | ---: |
| `ContentReaders.dll` (measured −23.2 %) | 1,478,448 | 1,136,104 | 342,344 |
| `StardewModdingAPI.dll` (measured −19.4 %) | 4,778,768 | 3,852,372 | 926,396 |
| `System.Private.Xml.dll` (measured −19.4 %) | 5,853,488 | 4,720,580 | 1,132,908 |
| `Stardew Valley.dll` | 25,038,064 | ~20,030,000 | ~5,000,000 |
| `System.Private.CoreLib.dll` | 20,447,056 | ~16,360,000 | ~4,090,000 |
| `System.Text.RegularExpressions.dll` | 4,621,752 | ~3,700,000 | ~920,000 |
| `System.Linq.Expressions.dll` | 4,580,664 | ~3,660,000 | ~920,000 |
| `MonoGame.Framework.dll` | 4,123,440 | ~3,300,000 | ~820,000 |
| `System.Net.Http.dll` | 4,010,544 | ~3,210,000 | ~800,000 |
| **Subtotal (9 modules)** | **74,932,224** | **~60,000,000** | **~14,900,000** |

- If those 9 modules were LLVM-compiled, CALL26 headroom would grow from 2.53 MiB to roughly 16–17 MiB and the
  NRO would drop by ~15 MB (266.35 → ~251 MB, ~17 MB under the NeXium cap) — enough to drop the `SkiaSharp`
  exclusion or add several mods; with `MONO_INLINELIMIT=60` some of the saving returns (+5 MB NRO on tModLoader).
- Compile-time cost: measured throughput 144–152 methods/s on the 12–15k-method modules (104 methods/s on the cold
  System.Collections run), terrabuilder 39–47 methods/s on tModLoader/CoreLib-sized modules. Per module:
  ContentReaders 26 s, SMAPI 85 s, System.Private.Xml 103 s; **[estimate]** `Stardew Valley.dll` (46,470 methods)
  ~6–10 min, `System.Private.CoreLib.dll` (36,582 methods, ldc) ~6–13 min, top 9 modules ~20–35 min sequential
  (parallelizable across modules with separate `temp-path`, watch RAM), all 81 modules ~30–90 min with `--jobs 3`.

---

## 5. Compatibility with our pipeline and integration changes needed (not implemented here)

1. **`scripts/stage_aot.sh`**: for each module in an LLVM set (e.g. new `AOT_LLVM_MODULES` / `--llvm-modules`),
   run the `aot-compiler/mono-aot-cross --llvm` with `LD_LIBRARY_PATH=<aot-compiler>`, `--aot=...` + `llvm-path=<dir>/,llvm-outfile=<name>-llvm.o,temp-path=<workdir>/aot/tmp/llvm-<name>,tool-prefix=aarch64-none-elf-`.
   Store both `NAME.o` and `NAME-llvm.o` (+ hashes) in the manifest; keep non-LLVM path unchanged.
   Current `PATH_FLAGS=(--path="$TRIMMED_DIR" --path="$MONO_DLL_DIR" --path="$RUNTIME_DLL_DIR")` and effective
   flags (`full,static,direct-icalls,direct-pinvoke` + 7 pool options) are already in the right shape (verified).
2. **Symbol discovery**: in LLVM mode `mono_aot_module_*_info`, `mono_aot_file_info`, `image_table` live in the
   `-llvm.o` sidecar; the main object defines `mono_aot_<prefix>jit_code_start` (`mono_aot_corlibjit_code_start`
   for CoreLib). The MVID/`image_table` validation must read the sidecar; module registration header is unchanged
   (same symbol name, from `nm` on the sidecar).
3. **Linker script (`src/native/aot-method-tables.ld`)**: LLVM output keeps absolute pointers in `.rodata`
   (relocation model `static`, PIE NRO must relocate them at load time). terrabuilder appends to its script:

   ```ld
   SECTIONS
   {
       .mono_llvm_rodata : ALIGN(16)
       {
           *-llvm.o(.data .data.*)        /* writable input first -> ld marks output SHF_WRITE */
           *-llvm.o(.rodata .rodata.*)
       } :data
   }
   INSERT BEFORE .data.rel.ro;
   ```

   Our GNU ld 2.45.1 + `aot-method-tables.ld`/specs is the same toolchain family terrabuilder links LLVM objects
   with (GNU ld, no LLD needed). `--gc-sections` (already in `switch.specs`) sees LLVM `.text.<method>` sections.
4. **`stage_link.sh` / Makefile / ELF verifiers**: link each `NAME.o` followed by `NAME-llvm.o`; handle ELF
   extended section numbering (`e_shnum == 0`, `SHN_XINDEX`; big modules exceed 65,279 sections); CALL26
   relocation targets for LLVM methods are undefined in the main object and resolve to sidecar symbols
   (terrabuilder's `verify_native_llvm.py` resolves them through the linked ELF symtab and checks they land in
   `.text`); expect `.rodata` to be split with the new writable `.mono_llvm_rodata`.
5. **Trampoline pools**: unchanged — CoreLib still emits all pool banks (validated: all 7 options accepted in LLVM
   compiles); LLVM CoreLib uses the same `ntrampolines=...`/`nimt-...`/etc. options.
6. **Launcher**: no change (`mono_aot_register_module` with the same `mono_aot_module_*_info` pointer value).
7. **Toolchain image**: add the 5-file `aot-compiler` (141 MB) or build it in a derived image; update
   `THIRD_PARTY_NOTICES.md` (LLVM Apache-2.0 WITH LLVM-exception, dotnet/runtime MIT fork) and image labels.

---

## 6. Alternative LLVM-related opportunities for size/perf

| Option | State / evidence | Verdict |
| --- | --- | --- |
| **LLD** (`ld.lld`) | Already evaluated in `mods-link-budget.md` §4: image has no LLD; Debian 12 `lld` = 14.0.6; needed `switch-lld.specs`/`switch-lld.ld` (TLS phdr, `(READONLY)` removal, method tables moved into executable `.text` output so LLD's range-extension thunks apply to `R_AARCH64_CALL26` data words); 105-module link succeeded (NRO 325,190,424 B) but NeXium 0.1.0's 256 MiB loader cap blocked boot; trimmed 81-module set links/boots with GNU ld and does not need LLD. | Not needed; LLVM AOT shrinks code instead. Revisit only for >128 MiB `.text` sets and only if NeXium cap is raised. |
| **GCC LTO** | devkitA64 GCC 15.2.0 ships `lto1`/`lto-wrapper`/`liblto_plugin.so`; but `libmonosgen-2.0.a`, ICU, MonoGame static libs are prebuilt without LTO IR; only our launcher/`mgruntime` C sources could use it. | Marginal; not researched further. |
| **`--gc-sections`** | Already on via `libnx/switch.specs`; non-LLVM AOT objects have one `.text` so no per-method GC; LLVM sidecars have per-method `.text.<method>` sections (code size 20,537 text sections for System.Collections) but method table relocs keep them live. | No extra size win expected beyond existing behaviour. |
| **LLVM objcopy/strip on AOT objects** | `llvm-objcopy`/`llvm-strip` not in image (GNU `aarch64-none-elf-objcopy/strip` are); `.debug*` (4.48 MB of the 17.2 MB plain System.Collections object) and `.symtab` are non-ALLOC and not loaded into the ELF/NRO by the linker. | Stripping only shrinks build-dir/disk/cache, not the NRO; low value. |
| **LLVM bitcode / cross-module LTO** | Mono uses `.bc` only as a per-module temp file (`temp-path` fixed names `temp.bc`/`temp.opt.bc`), immediately consumed by `opt`/`llc`; no option to keep/save bitcode or link modules together. | Not available. |
| **LLVM codegen flags** | Default pipeline `default<O2>,place-safepoints` + llc `-O2`; `llvmopts=` prepended to `opt` args, `llvmllc=` appended to `llc` args; `-march=aarch64` (no `-mcpu`; runtime uses `-mtune=cortex-a57 -march=armv8-a+crc+crypto`); `MONO_INLINELIMIT` env (default 30; terrabuilder 60); `opt` supports `--Os/--Oz` (careful: `-passes=` in `llvmopts` would be duplicated/prepended before the built-in `-passes=`). | Candidates for a follow-up flag experiment: `llvmllc=-mcpu=cortex-a57`, `llvmllc=-O3`, size-vs-speed `llvmopts`/inline limit on one module (e.g. `System.Private.Xml.dll`). Untested here beyond defaults. |
| **Release native runtime** | rel-3 runtime is Debug (`-O2`, `ENABLE_CHECKED_BUILD`, Debug BCL); terrabuilder built Release (`-O3 -DNDEBUG`) and pixelomer Release. Not LLVM, but attacks the native reflection/GC cost behind the 60 s save load. | Complementary; strongly relevant to save/load (`save-load-performance.md` + `xml-load-crash.md` BCL patch first). |

---

## 7. Risks, limitations, open questions

- **Untested end-to-end**: no LLVM-AOT NRO has been linked/booted against the rel-3 runtime yet (only object-level
  compatibility checks in §3A/§4.1). Next step: hello or small smoke NRO with `aot-compiler`, then one game module.
- **Runtime behavior differences**: LLVM inliner rejects methods with `throw` (terrabuilder needed a `NoInlining`
  helper to inline `Tilemap.get_Item`); LLVM-compiled code generates `mono-eh-frame` unwind tables
  (`mono_aot_<Module>_eh_frame` symbol) — exception paths in Stardew/SMAPI must be exercised; `MONO_AOT_MODE_FULL`
  with no interpreter fallback makes any LLVM/backend failure visible at runtime.
- **Method count drift +26** (SMAPI) between backends; why is not investigated (possibly extra wrappers/LD
  instantiations). Verify no method disappears from the table that Stardew needs.
- **Build cost/RAM**: LLVM compile is 3–14× slower; big modules (`Stardew Valley.dll`, `CoreLib`) may take several
  minutes each and substantial RAM (terrabuilder: 15 GB machine had to run tModLoader alone; our container has
  ~15.5 GB). Parallelism should be limited for the big modules.
- **Tooling work**: sidecar symbol/MVID discovery, extended section numbering, `.mono_llvm_rodata` ld-script block,
  link/ELF verifier updates, manifest fields — a medium-sized, testable change to `stage_aot.sh`/`stage_link.sh`/
  `src/native/aot-method-tables.ld`.
- **Provenance/licence**: tb bundle is a convenient stopgap but comes from a repo with no LICENSE; shipping build
  should rebuild from source (§3B) and add LLVM + dotnet-runtime notices.
- **What it won't fix**: reflection metadata searches (native), GC pauses, GPU OOM, trampoline pool exhaustion
  (though smaller `.text` means pool costs are relatively cheaper against the CALL26 budget). `SkiaSharp` exclusion
  in mods may become unnecessary if `.text` drops.

### Suggested next experiments (in order)

1. Link + boot a tiny LLVM-AOT NRO (`native/hello` trimmed set or 2–3 SDK assemblies) with the tb `aot-compiler`
   + rel-3 runtime in NeXium: confirm registration, exceptions/try-catch, `MONO_AOT_MODE_FULL`, trampoline pools.
2. LLVM-compile `System.Private.Xml.dll` (already measured `.text` −19.4 %) and `Stardew Valley.dll` from the
   current trimmed set; record wall/RSS/`.text`/CALL26 headroom/NRO; link with the `.mono_llvm_rodata` block and GNU ld.
3. Rebuild that NRO for NeXium/hardware: compare `NX_FPS` frame pacing, save/load timing (`save-timing` pass), and
   the 81-module default boot.
4. Flag sweep on one module: `MONO_INLINELIMIT` 30 vs 60, `llvmllc=-mcpu=cortex-a57`, `llvmllc=-O3`,
   size-oriented `opt` options; record `.text`/time.
5. From-source LLVM `mono-aot-cross` build (§3B) in a separate derived image; pin hashes and record build time/disk.
6. Decide the module policy (top `.text` modules only vs all, vanilla vs mods) based on 2–4.

---

## 8. Sources (accessed 2026-12-21)

| Source | What it gave |
| --- | --- |
| `exelix11/mono-nx` GitHub releases API / repo (`master` @ `285b277d`): `build_mono.sh`, `gather_sdk.sh`, `Dockerfile`, `notes/aot.md`, `notes/writeup*.md` (cloned/fetched 2026-12-21) | rel-1 2026-07-03, rel-2 2026-08-15, rel-3 2026-08-16; SDK built Debug/non-LLVM (`MonoAOTEnableLLVM` never set); 0 issues/PRs mention llvm |
| `stardewmapi-nx-toolchain:20260219-rel3` container inspection (`llvm-aot-research/scripts/inspect_sdk*.sh`, `inspect_aotc.sh`, `trial_*.sh`) | §1, §4.1, §4.2 facts and outputs |
| `JohnUzoka/terrabuilder-nx` release `toolchain-2026-11-01` asset (downloaded, SHA-256 re-verified) + `manifest.json` + `THIRD_PARTY_NOTICES.md` | §3A file table, component digest, notices |
| `terrabuilder-nx` `main` raw files: `scripts/release_bcl/build_llvm_cross.sh`, `scripts/toolchain/Containerfile`, `scripts/toolchain/build_from_source.py`, `scripts/build_framework_aot.py`, `scripts/release_bcl/build_runtime_release.sh`, `docs/BUILDING.md`, `docs/tmodloader-optimization-runbook.md`, `README.md`, `toolchain.lock.json`, `terrabuilder_pkg/cli.py`, `docs/porting-fna-games.md`, `scripts/compile_terraria_aot.py`, `scripts/release_bcl/verify_native_llvm.py`, `native/patches/*` (raw.githubusercontent.com, saved under `llvm-aot-research/src/terra/`) | §2, §3B, §4.2, §5 |
| `JohnUzoka/dotnet_runtime` branch `terrabuilder-nx` @ `7f043851e69466ca756ace3ab4299d372cda8063`: `src/mono/mono/mini/{aot-compiler.c,aot-runtime.c,aot-runtime.h,CMakeLists.txt,llvm-runtime.cpp,mini-runtime.c}`, `src/mono/llvm/llvm-init.proj`, `eng/Versions.props` (raw files saved under `llvm-aot-research/src/dotnet_runtime/`) | §2: opt/llc command lines, `ENABLE_LLVM`/`ENABLE_LLVM_RUNTIME`, LLVM 19.1.0-alpha.1.24575.1 pin, `MONO_AOT_FILE_VERSION 186` |
| `exelix11/dotnet_runtime` `libnx`: commits `289cdaa5d2` (2026-09-11), `d75fa786b8` (2026-08-16 14:56Z), raw `aot-compiler.c`/`aot-runtime.h`/`eng/Versions.props`; GitHub compare `exelix11:libnx…JohnUzoka:terrabuilder-nx` (ahead 7, behind 0) | §3A lineage/compatibility |
| `pixelomer/mono-nx` (MIT, 2026-09-13/14): `README.md`, `notes/LLVM.md`, `build.py`, `runtime.lock.json`; `pixelomer/dotnet-runtime` `horizon-net9-mono` @ `53a63db1` `eng/libnx/build.py` (raw files under `llvm-aot-research/src/pixelomer-mono-nx/`) | §3C alternative recipe (`MonoEnableLLVMRuntime`, `MonoLibClang`, `llvm-init.proj`, `--optimize=aggressive-inlining` example) |
| Web: `https://github.com/dotnet/dotnet/blob/main/src/runtime/docs/design/mono/llvm.md` (Mono LLVM design doc), `https://github.com/dotnet/runtime/blob/main/docs/design/mono/aot.md`, `https://www.mono-project.com/docs/advanced/mono-llvm` (SciMark 609 → 851), `https://github.com/dotnet/runtime/pull/92644` (2023-09-26: `MonoAOTEnableLLVM`/`MonoEnableLLVM`/`MonoBundleLLVMOptimizer`), `https://www.mono-project.com/docs/advanced/runtime/docs/llvm-backend/` | §2 background, LLVM backend notes (about 99 % of mscorlib methods), `--aot=llvm` description ("slower to compile but most likely result in a performance improvement") |
| Repo docs: `docs/research/mono-nx.md`, `aot-trampolines.md`, `mods-link-budget.md`, `stardew-aot-spike.md`, `save-load-performance.md`; `scripts/stage_aot.sh`; `src/native/Makefile`, `aot-method-tables.ld`; `scripts/docker/Containerfile.toolchain` | budget numbers, pipeline integration points, save/load root cause |

Key URLs:

- mono-nx rel-3 SDK: `https://github.com/exelix11/mono-nx/releases/download/rel-3/mono-nx-sdk-linux-x64.zip` (SHA-256 `3248d136…c098`)
- tb bundle: `https://github.com/JohnUzoka/terrabuilder-nx/releases/download/toolchain-2026-11-01/terrabuilder-toolchain-2026-11-01.tar.xz` (SHA-256 `952ef74b…02a87`)
- terrabuilder LLVM build script: `https://github.com/JohnUzoka/terrabuilder-nx/blob/main/scripts/release_bcl/build_llvm_cross.sh`
- terrabuilder source-build lock: `https://github.com/JohnUzoka/terrabuilder-nx/blob/main/toolchain.lock.json`
- pixelomer LLVM notes: `https://github.com/pixelomer/mono-nx/blob/main/notes/LLVM.md`; `https://github.com/pixelomer/dotnet-runtime/blob/horizon-net9-mono/eng/libnx/build.py`
- `dotnet/runtime` LLVM design doc: `https://github.com/dotnet/dotnet/blob/main/src/runtime/docs/design/mono/llvm.md`

---

## 9. Scratch layout (outside the repo)

`C:\Users\DreadLord\AppData\Local\Temp\opencode\llvm-aot-research\`:

- `scripts/` — `inspect_sdk.sh`, `inspect_sdk2.sh` (§1), `inspect_aotc.sh` (§3A), `trial_llvm.sh` + `trial_summary.sh`
  (System.Collections), `trial_mod_llvm.sh` (trimmed modules), `llvm_symbols_check.sh` (§3A)
- `logs/` — raw/clean outputs: `inspect_sdk*.clean.txt`, `inspect_aotc.clean.txt`, `trial_sc*.clean.txt`,
  `trial_mod_*.out.txt`, `tb_tar_list.txt`, GitHub release/commit/compare JSON
- `bundle/terrabuilder-toolchain-2026-11-01.tar.xz` (287,313,340 B, verified SHA-256)
- `extract/toolchain/{aot-compiler,framework-aot,notices,manifest.json}` (aot-compiler 141 MB; framework-aot JSON/logs)
- `trimmed/` — copy of the 81 trimmed DLLs from `final-builds/mods/work/build/aot/trimmed` (SHA-256s match the manifest)
- `out-sc/`, `out-mod/` — trial objects (plain/LLVM for System.Collections; main + sidecar for ContentReaders,
  StardewModdingAPI, System.Private.Xml) and logs
- `src/terra/`, `src/mono-nx/`, `src/dotnet_runtime/`, `src/pixelomer-mono-nx/` — fetched raw sources/docs

No game files, keys or binaries were added to the repository; only this document was created.

---

## 10. Implementation addendum — opt-in LLVM AOT path (2026-12-21)

User decision: build time is not a concern; the GUI/CLI should offer a choice between **fast (standard AOT)** and
**optimized (LLVM AOT)** builds. The opt-in LLVM path is implemented on branch **`work/llvm-aot`** (base `main` @
`3e64662`) and verified end-to-end on a hello-size NRO; standard AOT remains the default and is unchanged
(same commands, objects, manifest keys, ld script and logs apart from one informational `LLVM AOT: disabled` line).
Scratch: `C:\Users\DreadLord\AppData\Local\Temp\opencode\llvm-aot\` (`work/`, `logs/`, `boot/`, `scripts/`).

### 10.1 Files

| File | Change |
| --- | --- |
| `scripts/fetch_llvm_aot.sh` (new) | Downloads the pinned terrabuilder-nx `toolchain-2026-11-01` bundle (287,313,340 B, SHA-256 `952ef74b0e346e635c10bf58dde64ab66235eeb78ce1dc670d06dfc749802a87`) into `<workdir>/.cache/llvm-aot/`, extracts only `toolchain/aot-compiler` + `toolchain/notices`, SHA-256-verifies the 5 files, runs `mono-aot-cross --version` (requires `LLVM: yes`) and installs `<workdir>/toolchain/llvm-aot-compiler/{mono-aot-cross,opt,llc,libc++.so.1,libc++abi.so.1,notices/,llvm-aot-compiler.json}`. Options `--archive`, `--check`, `--force`, `--dry-run`, `--out`, `--workdir`; nothing is committed to the repo |
| `scripts/stage_aot.sh` | `--llvm` / `AOT_LLVM=1` (plus `--no-llvm`), `--llvm-aot-dir PATH` / `AOT_LLVM_DIR` (default `<workdir>/toolchain/llvm-aot-compiler`, then `/opt/llvm-aot-compiler`). Validates the 5-file component + `LLVM: yes` (exit 3 with fetch instructions when missing/incomplete/non-LLVM), runs `env LD_LIBRARY_PATH=<dir>… <dir>/mono-aot-cross --llvm --path=… --aot=<effective flags>,outfile=…,llvm-path=<dir>/,llvm-outfile=<module>-llvm.o.pending,temp-path=<aot>/tmp/llvm-<module>,tool-prefix=…` per module, requires both main + sidecar objects, validates the sidecar's single `mono_aot_module_*_info` against the log and `mono_aot_<prefix>jit_code_start` (`corlib` for CoreLib) in the main object, removes temp dirs after success, records per-module `llvmObject*`/`mainTextBytes`/`llvmTextBytes` and top-level `llvm` + `totals.llvm*` in `aot-manifest.json` (LLVM mode only) and `aot-llvm.tsv`; logs compile times and `.text` split |
| `scripts/stage_link.sh` | Splits `obj/*.o` into main objects and `*-llvm.o` sidecars; reads the manifest's `"backend": "llvm"` marker and enforces a 1:1 sidecar/main mapping (missing sidecar, count mismatch, or stray sidecar in a non-LLVM manifest fail with exit 1 and a re-run message); passes the whole `obj/` directory to the Makefile; logs/records `llvm: {enabled, backend, sidecars, sidecarBytes}` in `link-manifest.json` (LLVM mode only) |
| `src/native/Makefile`, `src/native/aot-method-tables-llvm.ld` (new) | When `AOT_OBJECTS` contains any `*-llvm.o`, concatenates `aot-method-tables.ld` + `aot-method-tables-llvm.ld` into `$(BUILD_DIR)/aot-method-tables.ld` and points the specs wrapper at it; the appended block puts `*-llvm.o(.data .data.*)` then `*-llvm.o(.rodata .rodata.*)` in `.mono_llvm_rodata :data` before `.data.rel.ro` (writable, PIE-relocatable; LLVM's `.rodata` holds absolute pointers). Non-LLVM links keep the original script byte-for-byte and add no section. `check-inputs` rejects an orphan sidecar |
| `scripts/README.md`, `src/native/README.md`, `THIRD_PARTY_NOTICES.md` | Documented usage/manifest/ld-script behaviour; added the LLVM tools / dotnet-runtime fork notice row (LLVM Apache-2.0 WITH LLVM-exception; Mono MIT; component not vendored; notices copied next to tools) |

### 10.2 Usage (inside the toolchain image; no image rebuild needed)

```sh
# once per workdir: fetch + verify the LLVM aot-compiler component (<workdir>/toolchain/llvm-aot-compiler)
/repo/scripts/fetch_llvm_aot.sh --workdir /workdir
# optional offline: --archive /path/to/terrabuilder-toolchain-2026-11-01.tar.xz

# opt-in LLVM AOT stage (add --llvm to the normal stage_aot invocation; everything else unchanged)
/repo/scripts/stage_aot.sh --workdir /workdir --llvm [--llvm-aot-dir PATH] [--dry-run]
# env equivalent: AOT_LLVM=1 (AOT_LLVM_DIR for the component directory)

# link as usual; stage_link.sh detects the LLVM manifest and links main + sidecar objects
/repo/scripts/stage_link.sh --workdir /workdir --version <ver>
```

`fetch_llvm_aot.sh --check` verifies an existing installation or archive. The target runtime (`libmonosgen-2.0.a`),
launcher, `mono_aot_modules.h`/registration and `stage_nsp.sh` need no changes.

### 10.3 Smoke verification (hello.dll, 7 modules; toolchain image `stardewmapi-nx-toolchain:20260219-rel3`)

Built `native/hello/App` (`net9.0`, hello.dll 5.5 KB) in the container, ran
`stage_aot.sh --assemblies-dir … --assemblies hello.dll --aot-dir /scratch/work/build/aot-hello-{std,llvm}` in
standard and `--llvm` modes (default flags `full,static,direct-icalls,direct-pinvoke` + all 7 trampoline pools),
then `stage_link.sh` with `DEFAULT_ASSEMBLY=/hello.dll`, `LAUNCHER_LOG=sdmc:/switch/StardewMAPI-nx/hello-{std,llvm}.log`:

| Step | Standard AOT | LLVM AOT (`--llvm`) |
| --- | --- | --- |
| AOT compiled methods | 32,841 / 33,287 (446 skipped) | 32,857 / 33,303 (446 skipped) |
| Per-module `.text` (B) | CoreLib 14,762,048; Collections.Concurrent 972,888; Console 933,576; DiagnosticSource 1,324,560; Formatters 192; Runtime 32; hello 913,040 | CoreLib 13,215,888 (main 8,287,400 + llvm 4,928,488); Concurrent 764,188; Console 728,192; DiagnosticSource 1,066,816; Formatters 760; Runtime 608; hello 704,468 |
| AOT `.text` total (B) | 18,906,336 | **16,480,920** (main 8,531,424 + LLVM 7,949,496; **−12.8 %**) |
| Objects (B) | 66,771,056 | main 32,931,768 + 7 sidecars 38,717,320 = 71,649,088 on disk (sidecars are `.text.<method>`/`.rela.*` heavy; smaller in the ELF) |
| AOT time (7 modules) | 18,692 ms (CoreLib 13,457 ms) | 171,870 ms (CoreLib 124,403 ms; hello 9,565 ms; ~9.2×) |
| ELF size / `.text` | 94,798,264 B / 23,056,448 B | 84,503,480 B / **20,636,224 B (−10.5 %)** |
| ELF extra section | — | `.mono_llvm_rodata` 0x4774b8 (4,681,400 B) in the RW `PT_LOAD` before `.data.rel.ro`; no RWX segment |
| Undefined strong symbols / module symbols | 0 / 7 | 0 / 7 |
| **NRO** | **68,273,556 B** SHA-256 `f3e74672f3b716b29caec4ebb3a8c2dd9a7b02bb6f81017a37b035b9cc92c9e5` | **61,965,732 B (−6,307,824 B, −9.24 %)** SHA-256 `35fd2548767272e79cc14bf9643f8db32c44c353c5d33ed03c9f538e59ddf29e` |

**NeXium boot (patched dynarmic, fresh data root `llvm-aot\nexium-data`, debug log, 40 s harness):** both NROs print
identically in the launcher log (`sdmc:/switch/StardewMAPI-nx/hello-{std,llvm}.log`) and as `OutputDebugString`:
`stardewmapi-nx: registering AOT modules` → `Hello from StardewMAPI-nx Mono AOT!` → `HELLO_AOT_NX_MARKER` →
`Are we on switch? True` → `Runtime: 9.0.3` → `Sum of squares 1..10 = 385` → `managed Main returned` →
`Terminating application` → `mono_nx_jit_force_dispose finished`; no `Fatal`/`PANIC`/assert/`null-deref`/trampoline
lines (logs: `llvm-aot\boot\nexium-hello-{std,llvm}.log`, `launcher-hello-{std,llvm}.log`). As with earlier hello
runs, NeXium keeps the guest in the applet-exit loop and the harness stops its own PID after 40 s.
Implementation notes: the LLVM NRO really executes LLVM-compiled code — method-table evidence on the objects:
`hello.o` has 2,398 `R_AARCH64_CALL26` entries, 2,373 of them target symbols defined in `hello-llvm.o`
(e.g. `hello_Program__Main__string__`); CoreLib 26,059 → 19,630 in `System.Private.CoreLib-llvm.o`; Console
2,532 → 2,490; Concurrent 2,584 → 2,475; DiagnosticSource 3,734 → 3,446.

Checks exercised: `fetch_llvm_aot.sh` cached-archive verify + extract + stamp JSON (`--check`, `--force`); `stage_aot.sh`
standard and `--llvm` full runs, `--dry-run` / `AOT_LLVM=1` / `--llvm-aot-dir` paths; missing component exit 3
(`LLVM AOT compiler component is missing or incomplete … missing: mono-aot-cross opt llc libc++.so.1 libc++abi.so.1`),
wrong directory (SDK cross dir) exit 3, bad `AOT_LLVM=bogus` exit 1; `stage_link.sh` standard + LLVM links,
missing sidecar exit 1 (`AOT object/sidecar count mismatch: 7 main object(s) vs 6 LLVM sidecar(s)`), stray sidecar
in a standard AOT dir exit 1; standard manifest has no `llvm` key and no `aot-llvm.tsv`.

### 10.4 Remaining risks / not yet verified

1. **Full-game LLVM AOT not run yet** (coordinator / after the final-builds agent finishes; heavy: **[estimate]**
   30–90 min with 3 parallel jobs for the 81-module set; CoreLib 36,582 methods and `Stardew Valley.dll` 46,470
   methods dominate, measured throughput ~144–152 methods/s on 12–15k-method modules and ~47/s on terrabuilder's
   Release CoreLib). The LLVM hello smoke is 33k methods total and took 172 s.
2. **Runtime behaviour paths not exercised by hello**: managed exceptions/try-catch through LLVM EH frames
   (`mono_aot_<Module>_eh_frame`, rel-3 runtime has `mono_unwind_decode_llvm_mono_fde`/`mono_llvm_*` helpers),
   reflection-invoked methods, generic sharing/trampolines under load, SMAPI/mod paths, save/load XML. Only
   `MONO_AOT_MODE_FULL` entry/exit and console/string/loop code ran natively.
3. **Large-module ELF/object handling**: the hello smoke's CoreLib sidecar already has 37,740 ELF section
   headers (hello 4,726; Console 4,954; Concurrent 4,929; earlier trials: System.Collections 20,549, SMAPI 24,600,
   System.Private.Xml 28,913). The real trimmed CoreLib (36,582 methods vs hello's 21,845) and the Stardew modules
   will have more and may cross 65,279 section headers (ELF extended section numbering, `e_shnum == 0`/`SHN_XINDEX`);
   `stage_aot.sh` only uses `size -A`/`nm` on objects (both handle extended numbering) and the linked ELF merges
   sections into a handful. A future `image_table` MVID parser should read the sidecar (not the main object).
4. **Link budget / PIE**: `.mono_llvm_rodata` is writable data (4.68 MB for the 7-module hello; expected ~20–30 MB
   for the full game), adding RW data content (not `.text`, so no CALL26 cost). LLVM `.text` savings should free
   CALL26 headroom (earlier per-module measurements −15…−23 %), but the full-game `.mono_llvm_rodata` placement and
   NRO size must be measured at link time.
5. **Method count / skipped methods**: LLVM compiled slightly more methods than standard (e.g. SMAPI +26,
   hello +16, CoreLib +2); skipped counts matched in hello (369 CoreLib, 77 DiagnosticSource). The 23 skipped
   `Stardew Valley.dll` methods concern standard AOT; check LLVM's own skip list on the full game.
6. **Licensing/provenance**: the shipped toolchain should either keep fetching the pinned bundle with the
   installed `notices/` (external tool, not vendored; terrabuilder-nx repo has no LICENSE) or build the component
   ourselves with the §3B clean-room recipe and pin the resulting hashes; `THIRD_PARTY_NOTICES.md` now lists the
   component.
7. **`stage_nsp.sh`/packaging**: untested with an LLVM AOT NRO (it packages the link `romfs/` + NRO; no
   sidecar/object dependency expected).
8. **NRO size / performance measurement on the full game** is the actual acceptance test for the "optimized"
   build mode (save/load timing, fps, CALL26 headroom, NeXium 256 MiB cap).

### 10.5 GUI / CLI integration (implemented on branch `work/gui-polish`, 2026-12-22)

- **CLI (`src/StardewMAPI.Nx.Cli`)**: `build`/`plan` accept `--aot-mode <fast|optimized>` (default `fast`;
  invalid values exit 2). In `BuildOrchestrator` the `aot` stage appends `--llvm --aot-dedup` when
  `optimized` is selected and warns (`AOT_MODE_IGNORED`) when the aot stage is skipped; `AotMode` is
  recorded in `build-plan.json` and `build-manifest.json` and shown in plan/dry-run/build output. Help text
  documents the flag. No separate fetch step was added because the default Release SDK image bundles the
  LLVM compiler (the legacy Debug SDK / host toolchain path still needs `scripts/fetch_llvm_aot.sh`, noted
  in help/preflight text).
- **GUI (`src/StardewMAPI.Nx.Gui.Core` / `StardewMAPI.Nx.Gui`)**: `AotMode { Fast, Optimized }` in
  `GuiSettings.cs` (default `Fast`, persisted as a JSON string enum), mapped to `--aot-mode optimized` in
  `BuildArguments.cs` behind the `CliCapabilities.SupportsAotMode` gate (`--aot-mode` in `build --help`),
  with a preflight check (`aot-mode`) and cap banner/preflight failure when the installed CLI lacks the
  flag. The WPF window offers **AOT mode: Fast — standard Mono AOT** vs **Optimized — LLVM AOT +
  generic-instance dedup** in the **Build profile (AOT & saves)** group.
- **Plan/manifest surfacing**: `BuildPlanDto.AotMode` / `BuildManifestDto.AotMode`; the GUI prints
  manifest stages/artifacts as before. `aot-manifest.json.llvm` / `link-manifest.json.llvm` remain
  available for deeper inspection under the work folder.

### 10.6 Suggested next experiment

Full-game validation run (when the final-builds work settles):
`fetch_llvm_aot.sh --workdir <workdir>` → `stage_aot.sh --workdir <workdir> --llvm --real-args` →
`stage_link.sh` → inspect `.text`/CALL26 headroom/`.mono_llvm_rodata`/NRO size → NeXium boot to 60 Hz and hardware
save/load + fps comparison against the standard NRO (archive the per-module `logs/*.log` `JIT/Generation/Assembly+Link`
times and `aot-llvm.tsv` for the report). If build time needs trimming, a selective `--llvm-modules` list
(top `.text` consumers) can be added on top of the current all-module `--llvm` switch.

## 11. Per-module LLVM fallback (hybrid AOT, implemented 2026-12-23)

`stage_aot.sh --llvm` compiles every module with the LLVM backend, but a single module can
fail inside Mono's LLVM IR generator/optimizer. The failure is in the compiler, not in the
module's IL:

- Example: `BetterCrafting.dll` in the 137-mod pack. `mono-aot-cross --llvm` emits LLVM IR
  where basic blocks have no terminator (`label %NOTINITED_BB4`); `opt -f
  -disable-tail-calls -passes=default<O2>,place-safepoints -spp-all-backedges` then aborts:
  `Basic Block in function 'BetterCrafting_..._ActivateKitchen_Prefix_...' does not have
  terminator! label %NOTINITED_BB4` followed by `LLVM ERROR: Broken module found,
  compilation aborted!`.
- The four affected methods all contain a try/catch (`ActivateKitchen_Prefix`,
  `Torch_Patches::checkForAction_Prefix`, `Utility_Patches::TrashItem__Postfix`,
  `Workbench_Patches::checkForAction_Prefix`). A Cecil dump shows valid IL (normal `leave`
  out of try/catch to the shared `ret`), and the patcher does not modify mod assemblies, so
  this is a Mono LLVM backend codegen bug rather than invalid metadata.
- The standard Mono AOT backend compiles the same trimmed DLL cleanly (5167/5190 methods;
  23 skipped only because the optional `Pintail` dependency is absent from the pack).

Handling (the same mechanism already used for `0Harmony.dll`, whose metadata name starts
with a digit and whose LLVM-generated method symbols GNU as rejects):

1. `stage_aot.sh` tries LLVM as usual for each module.
2. If `mono-aot-cross --llvm` fails and the log contains `LLVM ERROR:` (or the known
   GNU-as digit-symbol error), only that module is retried with the standard
   `$MONO_AOT_CROSS` backend, main object only (no `-llvm.o` sidecar), and recorded in
   `aot-llvm-fallback.tsv` / `aot-manifest.json.llvm.fallbackModules` with the reason (the
   first `LLVM ERROR:` line, truncated to 160 chars).
3. `stage_link.sh` accepts the mixed object set: fallback modules must have no LLVM
   sidecar and only their main object is linked; every other module keeps LLVM + dedup. The
   dedup pool pass still compiles all trimmed modules with LLVM (dedup instances live in
   the `aot-instances` container).
4. The fallback is logged as `WARN: LLVM AOT failed for <module> (...); retrying with the
   standard Mono AOT backend` and `LLVM fallback: ...`, and the stage summary lists the
   fallback modules separately (`LLVM fallback (standard Mono AOT backend): ...`).

Properties and cost: the fallback module is still fully AOT-compiled (no JIT, no
interpreter); only its code quality is lower than LLVM (standard Mono AOT codegen instead
of LLVM -O2). It keeps the build deterministic and unblocks modules without rebuilding the
mono-nx SDK. Fixing the IR generator itself would require changing and rebuilding the Mono
LLVM backend in `dotnet_runtime`; the per-module fallback is the pragmatic fix unless a
specific module proves hot enough to justify a runtime change.

Measured on the 137-mod pack (2026-12-23, `--llvm --aot-dedup --extra-library-trim`,
LLVM 19.1.0): 172 trimmed DLLs; 171 compiled with LLVM (plus the `aot-instances` dedup
container) and 2 with the standard backend (`0Harmony` digit-name fallback and
`BetterCrafting` LLVM ERROR fallback: 5167/5190 methods, object 4,297,032 B, .text
1,886,144 B); totals 268,459/269,395 methods, `.text` 102,530,884 B (main 26,119,504 B +
LLVM 76,411,380 B), AOT time 1,806,970 ms including ILLink 35,283 ms.
