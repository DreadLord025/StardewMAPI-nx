# mono-nx deep dive — foundation, runtime build, .NET 10/11 and upgrade verdict

**Date:** 2026-12-21
**Scope:** exelix11/mono-nx, its `dotnet_runtime` fork (`libnx` branch), the SDK release rel-3 and the forks/ecosystem around
it. Question answered: **is it worth upgrading the game's foundation (Release vs Debug runtime build, LLVM AOT, .NET 9 → 10/11,
runtime/AOT fixes) before building further on top, and what gives the most runtime/resource benefit?** Maintenance and
compile time are explicitly *not* constraints; FPS, load/save time, memory/GC, NRO/code size and stability are.
Read-only research + tiny host-side measurements; no full mono/Release rebuild, no game AOT/NSP build, no pushes.
Scratch: `C:\Users\DreadLord\AppData\Local\Temp\opencode\mono-nx-research\` (extracted SDK, extracted terrabuilder toolchain
runtime/aot-compiler, probe scripts, `rebase_test.py`). Companion docs: `mono-nx.md` (inventory/toolchain layout),
`mono-llvm-aot.md` (LLVM feasibility + measured `.text` deltas), `save-load-performance.md`, `mods-link-budget.md`.

---

## 0. Verdict (benefit-first, evidence-based)

| # | Foundation change | Runtime / resource benefit (measured or estimated) | Evidence quality | Verdict |
| --- | --- | --- | --- | --- |
| **1** | **LLVM AOT-enabled `mono-aot-cross` in the SDK** (cross-compiler only; no target runtime change) | **Largest measured lever.** `.text` −15.0 % (`System.Collections`), −19.4 % (`StardewModdingAPI`, `System.Private.Xml`), −23.2 % (`ContentReaders`) on our modules (`mono-llvm-aot.md` §0.3). terrabuilder tModLoader: LLVM code 29.8 MiB vs 43.1 MiB non-LLVM (`tModLoader.dll`), hardware fps 42.9 vs 34.1 in that run, NRO 1.06 GB → 1.03 GB (`terrabuilder:docs/tmodloader-optimization-runbook.md`). Estimated for us: −10…20 MB `.text`, CALL26 headroom 2.53 → ~12–22 MiB, NRO 266 → ~251 MB. Runtime-compatible with rel-3 (no runtime rebuild needed; link/boot still to be proven by the LLVM prototype). | measured on our assemblies + terrabuilder hardware data | **DO FIRST (foundation: ship an LLVM-enabled SDK; make `--llvm` the default of an "optimized/full" build profile, opt-in for big modules)** |
| **2** | **Release SDK**: Release managed BCL/framework + Release `libmonosgen-2.0.a` + Release `mono-aot-cross`/ILLink, plus the 7 terrabuilder-nx runtime fixes and our launcher fixes | Managed framework DLLs **−20.1 %** (168 DLLs: 18.62 MB → 14.89 MB; `System.Private.Xml` −22.5 %, `System.Text.Json` −26.4 %, `Regex` −26.4 %), Debug asserts removed from BCL → smaller/faster BCL AOT code (XML save/load, JSON, regex, LINQ), smaller NRO (est. low single-digit MB). **Native runtime is already `-O2` in rel-3 Debug**: measured `.text` 2.27 MB (Debug) vs 2.25 MB (Release) = **−0.9 %**, so do *not* expect a "Debug → Release 2–5×" native speedup. Release additionally drops `_DEBUG`/`ENABLE_CHECKED_BUILD` and defines `NDEBUG` (runtime checks out of sgen/threads/metadata); expected native gain ~0–5 % (unmeasured). Also carries essential correctness fixes (POSIX rename-over-existing for saves, fake-mmap 16 MB alignment, TLS destructor semantics, AOT switch-table aliasing). Prebuilt, source-built Release components already exist in terrabuilder-nx toolchain → cheap to adopt. | measured (flags, sizes) on rel-3 SDK vs terrabuilder toolchain | **DO (second; low cost, real but modest perf gain, 20 % BCL size cut, correctness)** |
| **3** | **Rebase `libnx` from 9.0.3-era base to `v9.0.23`** (final .NET 9 servicing, 2026-11-10) | 0 conflicts measured (89/89 files apply cleanly: 79 untouched, 10 auto-merge). Buys ~20 months of BCL/Mono security & bug fixes while staying on net9.0. No perf claim. | measured (`rebase_test.py`, 3-way merge) | **DO (cheap security stopgap; can be done in the same pass as 2)** |
| **4** | **.NET 9 → .NET 10 LTS rebase of the `libnx` port** | Feasible: 8 added files unchanged, 70/89 modified files apply cleanly, **18 files with trivial conflicts** (1–5 hunks, almost all build glue: csproj/props/cmake/configureplatform/toolchain.cmake/`mono.proj`, plus `pal_networking.c`/`pal_time.c`/`mono-threads-posix.c`), 1 file moved (`offsets-tool.py`). Runtime payoff for our workload is **modest (est. 0–10 %, unmeasured)**: Mono in 10.0 branch got 267 commits since our base (102 wasm/browser, 28 interp, 20 aot, 12 sgen/gc, 3 arm64) — incremental bug fixes, no arm64 full-AOT/GC breakthrough; .NET 10 perf work (JIT stack alloc, GC write barriers, NativeAOT) is CoreCLR, not Mono. Value = LTS/support (.NET 9 EOL 2026-11-10), BCL fixes/features, security. | measured rebase cost; upstream commit/classification + release-notes review | **DO NEXT (planned platform refresh after 1–3; not an FPS/size lever)** |
| **5** | **.NET 11** | 60/89 clean, 28 conflict files; Mono presence continues in `v11.0.1` tree (175 `mono/mini` sources) but Android defaults to CoreCLR (Mono opt-out via `UseMonoRuntime=true`) and browser CoreCLR is opt-in preview; Mono gets no new non-WASM perf focus. | measured rebase cost; release notes | **NOT NOW** (only after 10 is shipped and validated) |
| **6** | Optional: Mono JIT for dynamically loaded mod code, sgen GC params, trimmed ICU data, runtime-config toggles | zxkzxx/SVPC-NX runs Stardew 1.6.15 + SMAPI on mono-nx with "hybrid BCL AOT + ARM64 JIT" (~40 FPS general / 30–35 fps cluttered farm on Switch Lite, 64 MB JIT cache, 66/34 native/managed split). 64 MB JIT pool needs libnx `jitCreate` (title-takeover/application). Trimmed ICU data saves ~30 MB romfs (rel-3 ships full 31.9 MB `icudt77l.dat`). GC params need measurement before adoption. | third-party reports; sizes measured | **EXPERIMENTAL / only if thin-mod dynamic code becomes a requirement; ICU trim is a cheap size win if locales allow** |

**What would *not* help as hoped**

- **Release runtime alone will not fix save/load.** rel-3 `libmonosgen-2.0.a` is already compiled at `-O2` with GCC 15.2 (proved
  from DWARF producer strings, §2). Our 60 s load / 20–30 s save bottleneck is native reflection-metadata searching in that
  already-`-O2` C code (`save-load-performance.md` §2–3), not managed BCL IL. The already-implemented BCL reflection-cache patch
  is the right lever; LLVM AOT and .NET 10 do not change native metadata searches either.
- **.NET 10/11 are not a performance portal for Mono full-AOT on arm64.** Mono's .NET 10/11 changes are mostly WASM/mobile
  correctness fixes; the big runtime features (stack allocation, Arm64 GC write-barrier defaults, runtime async, NativeAOT
  interface dispatch, R2R comparer specialization) are CoreCLR/NativeAOT-only.

**Recommended foundation order:** (1) LLVM-enabled AOT compiler in the SDK and in the build profile → (2) Release SDK +
correctness fixes (terrabuilder-nx 7 commits + our launcher fixes, prototype already in `mono-nx` branch `foundation-proto`)
→ (3) merge `v9.0.23` servicing (0 conflicts) → (4) .NET 10 LTS rebase with full validation → (5) optional experiments
(JIT, GC tuning, ICU trim). Items 1–2 are where the FPS/NRO/BCL-size gains actually live; 3–4 are about support, security and BCL
correctness, not FPS.

---

## 1. Clones, commits and ecosystem map

| Repo / location | Revision | Notes |
| --- | --- | --- |
| `C:\Users\DreadLord\Downloads\Nintendo\mono-nx` (exelix11/mono-nx, MIT) | `master` @ `285b277de16711344126cd90c2a21cfbd0d5d714` (2026-09-13); tag `rel-3` → `fec057748af9121d5cf363e772e817908d57c191` (2026-08-16) | Cloned full (2 MB pack). 4 commits after rel-3 are docs only (writeup-part2, README). Local prototype branch `foundation-proto` @ `f85bda6` (not pushed) — §7. |
| `C:\Users\DreadLord\Downloads\Nintendo\dotnet_runtime` (exelix11/dotnet_runtime, fork of dotnet/runtime) | `libnx` @ `289cdaa5d288809891e3e2fbac82cd6e0cdcfcd7` (2026-09-11, "Restore lost TLS destructor bitmap check"); base (parent of the 2025-05-20 port commit) = `c97d3a415dfcf6cbf099a31747dad98ce7c13279` (2025-02-11, release/9.0 merge #112453) | Blobless shallow/sparse clone. **The libnx branch is .NET 9.0.3-era** (`global.json` SDK 9.0.102, Arcade 9.0.0-beta.25077.4; rel-3 `mono-aot-cross --version` = `9.0.3.0`). 16 libnx commits on top of the base (§1.2). |
| exelix11/dotnet_runtime other branches | `main` @ `130f8c044f` (2025-05-17, frozen at fork time); `release/10.0-preview4` @ `d154e4793a`; plus inherited upstream branches/tags (`v10.0.0-preview.*`, `v9.0.x`, …) | **No .NET 10/11 Mono work exists in exelix11's fork.** The `v10*` tags/branches in the fork are upstream tags inherited when he forked; `libnx` was never rebased past 9.0.3-era release/9.0. |
| `C:\Users\DreadLord\Downloads\Nintendo\terrabuilder-nx` (JohnUzoka/terrabuilder-nx, no license — read-only reference) | `main` @ `2ecd8625` (2026-11-05) | Active hardening: `scripts/release_bcl/{build_runtime_release.sh,build_release_managed.sh,build_llvm_cross.sh}`; pins below. |
| JohnUzoka/dotnet_runtime `terrabuilder-nx` | `7f043851e69466ca756ace3ab4299d372cda8063` = `libnx` `289cdaa5d2` **+ 7 commits** (files: `SocketAsyncEngine.Libnx.cs`, `interp.c`, `mini-runtime.c`, `mono-mmap-libnx.c`, `mono-tls.c`, `pal_io.c`) | Still .NET 9.0.3-era; universal fixes (list §7.2). |
| JohnUzoka/mono-nx `fna-support` | `8be547c1` = exelix master + 5 dl-shim commits (FNA3D/FAudio/SDL3/Win32 stubs) | `mono-nx-native/shared` in terrabuilder toolchain. |
| Other mono-nx forks (API, 6 forks, 0 PRs, 0 issues) | `zxkzxx/mono-nx` @ `b9b9a50` (2026-12-15) — **Release SDK build + ARM64 JIT RW/RX patches**; `SonicOrcaModding`, `szczuru` (AOT script tweaks), `ursusworks`, `Unreal-3D` | `zxkzxx`: `Build mono-nx SDK in Release mode`, `patch_jit.py` (64 MB single `jitCreate` pool, `nx_jit_rw_to_rx`, mini.c/mini-runtime.c switch-table RW→RX, icache invalidate, TLS null guard). |
| Upstream dotnet/runtime (checked via API/raw) | releases `v10.0.16` (2026-12-08), `v11.0.1`; `v9.0.23` (2026-11-10, last 9.0); heads: `release/10.0` `77a1a81571` (2026-12-17), `release/11.0` `ed5c2bc797` (2026-12-21) | `src/mono` still present in `v10.0.16` and `v11.0.1` (175 `mono/mini` files). Mono runtime packs still shipped in .NET 10 (`Microsoft.NETCore.App.Runtime.Mono.{android-*,ios-*,browser-wasm,…}` in `10.0.0.md`). |
| `C:\Users\DreadLord\Downloads\Nintendo\dotnet-core-notes` | dotnet/core `release-notes/10.0`, `release-notes/11.0` (shallow sparse) | Release-notes review for Mono mentions. |
| Third-party Horizon .NET runtimes (context) | `pixelomer/dotnet-runtime` (2026-09-14): `main` = **.NET 10.0.12 CoreCLR/RyuJIT + NativeAOT**, `horizon-net9-mono` = .NET 9 Mono interp/AOT/**LLVM**, `horizon-net9-nativeaot`; `pixelomer/mono-nx` `main` @ `d97ac0ba` = "mono-nx with LLVM helpers" (adds `build_llvm.sh`, `notes/LLVM.md`, `libnx-llvm`); `YingFengTingYu/NativeAOT_libnx` (.NET 11 NativeAOT for libnx, 2026-12-19, 0 stars); `zxkzxx/SVPC-NX` (Stardew 1.6.15 + SMAPI port on mono-nx, Release SDK + hybrid BCL AOT + ARM64 JIT) | Proof that .NET 10 and 11 can run on Horizon via CoreCLR/RyuJIT or NativeAOT (not Mono full AOT), and that a Mono+LLVM SDK has been built independently by pixelomer. pixelomer's work is AI-assisted and self-declared unaudited; SVPC-NX is a competing Stardew port (Release 1.0.1, 2026-12-20) whose README reports ~40 FPS general / 30–35 fps cluttered farm on Switch Lite and a 66/34 native/managed heap split (same ratio as our verified heap fix). |

### 1.1 mono-nx repository inventory (master @ `285b277`)

- `native/shared/` — launcher core used by interpreter and AOT: `core.c/.h` (INI config, heap debug, ICU init, dlshim registration,
  unhandled-exception hook, fatal error applet/console, debug server, `mono_nx_exit`), `heap.c` (`__libnx_initheap` override:
  50/50 newlib/mono split), `io_util.c/.h` (stdio redirect to svc/UDP/file, ICU data load, `io_debugf`), `io_shims.c` (`pread`/`pwrite`),
  `dl_shim*.c` (static symbol tables for libnx, SDL2, OpenGL, OpenAL, .NET native, cimgui), `third_party/{ini,cimgui}`.
- `native/interpreter/` (interpreter NRO: `mono_nx.nro`), `native/aot/` (`main.c` + `build_aot.sh` + `run` example),
  `notes/` (port write-up parts 1/2, `aot.md`, `interpreter.md`, `testing.md`), `managed/` demos + `managed_build.sh`,
  `icu/` (`build_icu.sh`, `libnx.patch`, `icudt_wasm.json`), `Dockerfile`, `env.sh`, `build_mono.sh`, `gather_sdk.sh`,
  `copy_sd_files.sh`, `github_actions_build.sh`, `.github/workflows/build.yml` (workflow_dispatch only), `sd_files/`.
- Release `rel-3` assets: `mono-nx-sdk-linux-x64.zip` (71,924,144 B; SHA-256 `3248d136…de2c098` — matches our pin) and
  `sd_files.zip` (50,127,559 B). `rel-2` "Crash fixes", `rel-1` "21.0 support, SDK builds". 80 stars, 6 forks, 0 open issues, 0 PRs.
- README states "proof-of-concept stage", "don't plan active development".

### 1.2 The `libnx` port in `dotnet_runtime` (base `c97d3a41` → `289cdaa5`, 16 commits)

`git diff --stat` across the port: **97 files (8 added, 89 modified), +2557 / −240 lines** (GitHub compare API).

New files: `mono-mmap-libnx.c` (331; fake single-buffer 64 KB-page mmap replacing `mwpm`, single-bit page table carved from
the end of the heap), `mono-log-libnx.c` (129; syslog replacement writing `.//mono.log`), `mono-codeman-libnx.c/.h` (167+29; libnx
`jitCreate`-style code memory with RW/RX aliases for AOT trampolines), `mono-threads-libnx.c` (60), `SocketAsyncEngine.Libnx.cs` (455),
`Environment.Libnx.cs` (12), `pal_process_libnx.c` (137).

Commit list (API, newest first): `289cdaa5` Restore lost TLS destructor bitmap check (Sep 11 2026); `d75fa786` Fix null deref when
compiling static AOT with direct-pinvoke/icalls and no dlshim; `8a84f98a` Enable software debugger, hook Environment.Exit();
`0f4bc522` Hopefully fix gc crashes; `d3245c72` Avoid calling malloc too early; `3bf4ccc8` fake mmap implementation for mono_valloc;
`9e20b060` Rename nx_jit symbols; `cc525412` Build System.Security.Cryptography for libnx; `7aec7662` fix offsets-tool to not
hardcode dkp toolchain version; `04eced5c` Fix warnings, remove pthread TLS logging code, use printf for syslog; `105098ca`
Workaround libnx TLS limits with a fake TLS implementation; `56ade169` Run common tests on libnx; `c8c819e1` Try to support newlib
paths (Assembly.Load from "sdmc:/…"); `94aedc7f` Set correct core count; `e2a44a4d` Add mono libnx to vscode cpp config;
`d5abea1b` switch/libnx port (2025-05-20).

Key configure changes: `CLR_CMAKE_HOST_OS/TargetOS = libnx` in `configureplatform.cmake`/`configurecompiler.cmake`/`Directory.Build.props`;
`src/mono/CMakeLists.txt` maps AOT target triple `aarch64-none-elf` → TARGET_SYSTEM_NAME `libnx`, `HOST_LIBNX`, `TARGET_LIBNX`,
`ENABLE_COOP_SUSPEND`, `MONO_ARCH_DISABLE_HW_TRAPS=1`, `DISABLE_SHARED_LIBS/EXECUTABLES`, `EGLIB_SEARCHSEP=";"`;
`eng/common/cross/toolchain.cmake` libnx branch (devkitA64 `aarch64-none-elf` toolchain, `-march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE`, and **`add_compile_options(-g -Wall -O2 -ffunction-sections)`**);
`mono.proj` `TargetsLibnx` properties (`MonoAotAbi=aarch64-none-elf`, offsets-tool prefix, coop suspend); System.Native/pal_* newlib
shims (`pal_io.c`, `pal_networking.c`, `pal_time.c`, `pal_runtimeinformation.c`, `pal_threading.c`, `pal_memory.c`, `pal_console.c`,
`minipal/random.c`), `Path.Unix.cs`/`PathInternal.Unix.cs`, `System.Private.CoreLib.Shared.projitems`, `System.Net.Sockets`
libnx target framework, etc.

### 1.3 SDK rel-3 layout (extracted: 489 files, 226.7 MB)

```
icu/libnx/{include,lib/libicuuc.a 31.2MB, lib/libicui18n.a 68.3MB, share/icu/77.1/icudt77l.dat 31.9MB}
dotnet_runtime/artifacts/bin/mono/libnx.arm64.Debug/{include/mono-2.0, System.Private.CoreLib.dll 5,572,096 B}
dotnet_runtime/artifacts/bin/runtime/net9.0-libnx-Debug-arm64/           (168 DLLs, 18,624,512 B total)
dotnet_runtime/artifacts/bin/Mono.Linker/Debug/net9.0/                     (illink.dll 799,232 B)
dotnet_runtime/artifacts/bin/mono/linux.x64.Debug/cross/linux-x64/libnx-arm64/
      mono-aot-cross 5,628,192 B + mono-aot-cross.dbg 7,575,224 B  (no opt/llc/libc++, LLVM not enabled)
dotnet_runtime/artifacts/bin/native/net9.0-libnx-Debug-arm64/{libSystem.Native.a 759KB,
      libSystem.IO.Compression.Native.a 5.9MB, libSystem.Globalization.Native.a 470KB}
dotnet_runtime/artifacts/obj/mono/libnx.arm64.Debug/out/lib/libmonosgen-2.0.a 49,575,808 B + mono-component-* (debugger 2.2MB …)
dotnet_runtime/artifacts/obj/mono/libnx.arm64.Debug/_deps/fetchzlibng-build/libz.a
dotnet_runtime/src/mono/System.Private.CoreLib/src/ILLink/{ILLink.Descriptors.xml, ILLink.LinkAttributes.xml}
```

`gather_sdk.sh` stages exactly `.Debug` paths; `copy_sd_files.sh` copies `libnx.arm64.Debug` + `net9.0-libnx-Debug-arm64`.
The build is reproducible in principle (`Dockerfile` pins `devkitpro/devkita64:20260219` + dotnet 9.0 channel + cmake 3.22.1;
`build.yml` workflow_dispatch runs the whole thing), but the CI workflow has no inputs/tests and publishes artifacts without a
checksum. `README` estimates: from-source toolchain ~30 GB disk, ~15 GB RAM, LLVM-AOT of tModLoader 60k methods 25.6 min
(`mono-nx.md` §2.1).

---

## 2. Release vs Debug — what rel-3 actually is, and what a Release SDK would change

### 2.1 Evidence from the shipped binaries (rel-3 SDK vs terrabuilder toolchain, unpacked in scratch)

`libmonosgen-2.0.a` (devkitA64 GCC 15.2.0, 277 objects in both configs):

| | rel-3 "Debug" | terrabuilder "Release" | delta |
| --- | --- | --- | --- |
| DWARF `DW_AT_producer` (sgen-marksweep / icall) | `… -g -g -g -O2 -std=gnu11 -fno-strict-aliasing -fwrapv -fvisibility=hidden -fPIE -ffunction-sections -ffp-contract=off` | `… -g -g -O3 -O2 -std=gnu11 …` | both end in **`-O2`** (GCC: last `-O` wins) |
| archive size | 49,575,808 B | 50,399,152 B | +1.7 % (debug-info dominated) |
| Σ `.text` over 277 objects | 2.27 MB | 2.25 MB | **−0.9 %** |
| Σ `.rodata` / `.debug*` | 0.39 MB / 20.30 MB | 0.37 MB / 20.80 MB | −5 % / +2 % |
| `mono-aot-cross` (host) | 5.63 MB + 7.58 MB `.dbg` (non-LLVM) | 18.57 MB (LLVM 19 linked in) + `opt` 60.5 MB + `llc` 60.5 MB + libc++ | — |
| managed framework (168 DLLs) | 18,624,512 B | 14,886,400 B | **−20.1 %** |
| `System.Private.CoreLib.dll` | 5,572,096 B, sha256 `ddcbdd24…` | 5,572,096 B, sha256 `498ec928…` | same size, different IL |
| `System.Private.Xml.dll` | 3,985,920 B; has `Debug.Assert`/assert strings | 3,088,896 B; none | **−22.5 %** |
| `System.Text.Json.dll` / `System.Text.RegularExpressions.dll` | 823,296 / 487,936 B | 606,208 / 358,912 B | −26.4 % / −26.4 % |

Why Debug is still `-O2`: `eng/common/cross/toolchain.cmake` libnx branch adds `-g -Wall -O2 -ffunction-sections` after CMake's
config flags, so `CMAKE_C_FLAGS_RELEASE`'s `-O3` is overridden by `-O2` and Debug's plain `-g` is upgraded to `-O2`.
`mono.proj` (lines 420, 521–522): `-DCMAKE_BUILD_TYPE=$(Configuration)`, Release appends `-DNDEBUG`, Debug `-D_DEBUG`.
Debug also enables `ENABLE_CHECKED_BUILD` + `ENABLE_CHECKED_BUILD_PRIVATE_TYPES` (`src/mono/CMakeLists.txt` 810–815, checked-build
hooks in threads/GC/metadata); Release does not. `_MonoMinimal` (dropping debugger_agent/log_dest/assert_messages) is applied
only to WASM/WASI (`mono.proj` 565–574), **not** to libnx, so a libnx Release runtime keeps all features. Managed libraries
are built with the source configuration (Debug IL carries `Debug.Assert` and no Roslyn optimizations).

### 2.2 What each Release component buys

- **Release `libmonosgen-2.0.a`**: `-O2` already present; Release adds `-DNDEBUG`, drops `_DEBUG`/`ENABLE_CHECKED_BUILD`. `.text` is
  0.9 % smaller. Expected runtime gain 0–5 % (unmeasured, mostly GC/thread/metadata check removal). Do not expect more.
- **Release `mono-aot-cross` / ILLink**: host-side compile time, host asserts; generated AOT code should be equivalent apart
  from the managed input. Compile time is not a constraint for us anyway.
- **Release managed CoreLib + framework**: 20 % smaller DLLs (less IL, no asserts), optimized IL for BCL hot paths. This is the
  real runtime piece: XML serializer (save/load), JSON, regex, LINQ, collections compiled from optimized IL → smaller AOT objects
  and faster managed loops. Our save/load wall time is dominated by native reflection metadata searches (unchanged), but the
  remaining managed XML/parser/string work benefits.
- **terrabuilder-nx branch runtime fixes** (all present in their Release tree, still 9.0.3-based): POSIX `rename()` overwrite
  semantics (Horizon returns `EEXIST` when destination exists → temp+rename fallback in `SystemNative_Rename`; directly relevant to
  save rotation), `fchmod` `ENOSYS` ignored in `CopyFile`, fake-mmap alignment fixed to absolute addresses (SGen's 16 MB nursery was
  broken by page-index alignment), emulated TLS NULL-value destructor semantics, AOT-only switch-table codeman aliasing fix,
  interpreter unwind fixes, `#if DEBUG` guard for `SocketAsyncEngine.Libnx.cs` (Release build blocker). These are correctness
  fixes that matter regardless of configuration.
- terrabuilder's `scripts/release_bcl/build_release_managed.sh` comment confirms the same conclusion we measured: the
  "hardware-proven Debug-config (-O2) libmonosgen" is kept when rebuilding managed assemblies Release-only; their prebuilt toolchain
  nevertheless ships a Release `libmonosgen-2.0.a` (50.4 MB) plus Release CoreLib/framework, Release ILLink and an LLVM 19
  `mono-aot-cross`.

### 2.3 Verdict on Release

Adopt it (it is nearly free: terrabuilder's prebuilt toolchain already contains a Release runtime/BCL; building our own is
`CONFIGURATION=Release` + the two patches, prototype in §7.3). Expect: smaller NRO (a few MB), a few % on managed BCL-heavy work,
correctness fixes, and a faster build; **not** a step-change in FPS or save/load time.

---

## 3. .NET 9 → 10/11 feasibility and value

### 3.1 What the repos actually say (user clarification checked)

- exelix11/dotnet_runtime is a fork of dotnet/runtime. Its `libnx` branch is based on **release/9.0 @ 2025-02-11** (`global.json`
  9.0.102, `mono-aot-cross` reports 9.0.3.0) and only ever received the 16 libnx commits (§1.2). Its `main` is frozen at
  2025-05-17; the `v10*` branches/tags in the fork are upstream refs inherited at fork time. **No .NET 10/11 Mono port exists in
  exelix11's fork, in JohnUzoka's fork (`terrabuilder-nx` = libnx + 7 fixes, still 9.0.3), or in any other fork.**
- Upstream dotnet/runtime is at **v10.0.16** (2026-12-08, LTS) and **v11.0.1** (GA 2026-11-10, STS); v9.0.23 (2026-11-10) was the
  final .NET 9 servicing release. .NET 9 is out of support since 2026-11-10.
- `src/mono` is still in upstream `v10.0.16` and `v11.0.1`. .NET 10 still ships Mono runtime packs for android/ios/tvos/browser-wasm/
  iossimulator. Mono is being de-emphasised: .NET 10 lets Android opt into CoreCLR (`<UseMonoRuntime>false</UseMonoRuntime>`);
  .NET 11 preview notes say Android uses CoreCLR by default with `UseMonoRuntime=true` to opt out, and browser CoreCLR is opt-in
  (with "AOT and native build paths still require the Mono runtime" as of Preview 5). Mono changes in the .NET 10 and 11 release
  notes are a handful of one-line bug fixes (finalizer `UnhandledException` hook, custom-attribute `MonoClass` lookup, signal-handler
  restore, wasm unmanaged-call fixes).
- Mono commit activity since our base (2025-02-11, touching `src/mono`):
  - `release/10.0`: **267 commits** — wasm/browser 102, interp 28, aot 20, sgen/gc 12, reflection/metadata 11, debugger 5, threading 5,
    marshal/interop 5, arm64/arch 3, security 2. Representative non-wasm fixes: SizeConst array marshalling overflow (#137215),
    interp finally-OSR locals (#135842), gc descriptor for large static valuetypes (#136861), sgen LOS card scanning (#125213),
    sgen major-collection condition (#120532), AOT gsharedvt generic constraints (#131735), AOT typeload cleanup (#129804),
    AOT symbol max size (#120295), AOT local buffer overflow (#119202), arm64 SeqPointInfo allocation (#118542), DllImportResolver
    search path (#129862), compressed interface bitmap usable (#119953).
  - `release/11.0`: **615 commits** (includes main development since Feb 2025) — wasm/browser 268, aot 41, interp 36, reflection 19,
    threading 18, marshal 18, sgen/gc 16, arm64 12, debugger 9, security 4.
  - Assessment: real maintenance and bug fixes, **no step-change for arm64 full-AOT, generic sharing, or SGen GC**; the
    performance headlines of .NET 10/11 ("stack allocation", "Arm64 GC write-barrier defaults −8…20 % GC pause", "runtime async",
    "NativeAOT interface dispatch", "R2R default comparer 20×") are CoreCLR/NativeAOT features that Mono full AOT on Switch does not use.

### 3.2 Rebase cost measured (`rebase_test.py`, 3-way merge of every modified libnx file against upstream at the target)

Method: `git merge-file -p --diff3 <upstream> <base c97d3a41> <libnx 289cdaa5>` for each of the 89 modified files (8 added files
have no upstream counterpart); upstream files fetched from `raw.githubusercontent.com/dotnet/runtime/<sha>/<path>`.

| Target | port files clean | of which upstream unchanged | upstream changed, auto-merged | conflict files | notes |
| --- | --- | --- | --- | --- | --- |
| `release/9.0` `v9.0.23` (9d2830390d) | **89 / 89** | 79 | 10 | **0** | cheapest option: ~20 months of servicing fixes, stays net9.0 |
| `release/10.0` 77a1a81571 (2026-12-17) | 70 / 89 | 29 | 41 | **18** (1–5 hunks each) | `pal_networking.c` (5), `Directory.Build.props` (2), `System.Net.Sockets.csproj` (2), `mono.proj` (2), `apphost/static/CMakeLists.txt` (2), `toolchain.cmake`, `configureplatform.cmake`, `Microsoft.NETCore.App.Runtime.props`, `Common.Tests.csproj`, `RuntimeMetrics.cs`, `System.Net.NameResolution.csproj`, `System.Private.CoreLib.Shared.projitems`, `System.Security.Cryptography.csproj`, `mono-threads-posix.c`, `System.Native/CMakeLists.txt`, `pal_threading.c`, `pal_time.c`, `configure.cmake`; `offsets-tool.py` no longer exists upstream (moved/removed) |
| `release/11.0` ed5c2bc797 (2026-12-21) | 60 / 89 | 17 | 43 | **28** | adds conflicts in `pal_io.c` (4), `System.Net.Sockets.csproj` (3), `System.Native/CMakeLists.txt` (2), `libs/CMakeLists.txt` (2), `pal_threading.c` (2), `CoreLib.Shared.projitems` (2), `PortableRuntimeIdentifierGraph.json`, `System.Net.Http/Security.csproj`, `OperatingSystem.cs`, `pal_utilities.h`, `System.Globalization.Native/CMakeLists.txt`, `pal_memory.c`, `StructABI.csproj`, … |

All 8 added libnx files (mmap, log, codeman, threads, SocketAsyncEngine.Libnx.cs, Environment.Libnx.cs, pal_process_libnx.c) are
new and untouched upstream. The conflicts are concentrated in build glue (`csproj`/`props`/`cmake`/`configureplatform`) plus a
few newlib-shim edits whose context moved; none requires redesigning the port. Expected porting work for a 10.0 rebase:
mechanical conflict resolution + adjust moved `offsets-tool.py` + re-run the full libnx test suite (`56ade169 Run common tests on libnx`)
+ re-validate our game/SMAPI AOT pipeline; days, not months. **Effort is not the blocker; payoff is.**

### 3.3 What .NET 10/11 would and would not give us

Would give: LTS support and security cadence after .NET 9 EOL; ~250–600 Mono fixes (most WASM/mobile, a few relevant: marshalling
overflow, GC descriptors, sgen card scanning, AOT edge cases, arm64 SeqPointInfo); BCL improvements shared by Mono in .NET 10/11
(e.g. `ZipArchive` memory/parallel extraction, `GZipStream` concatenated-stream handling ~35 % faster, `System.Text.Json` features
(it was never the save path), X509 PKCS#12 options, new APIs, C# 14/15); the option to target `net10.0` in our own tooling
(our builder already uses .NET 11 SDK host-side).
Would not give (for our workload): a faster Mono runtime/GC on arm64 full AOT; a smaller AOT image from Mono improvements worth
the upgrade on its own; a fix for the native reflection-search save/load bottleneck.
Ecosystem note: .NET 10/11 on Horizon exists via **CoreCLR/RyuJIT/NativeAOT** (`pixelomer/dotnet-runtime` main = .NET 10.0.12
CoreCLR/RyuJIT + NativeAOT; `YingFengTingYu/NativeAOT_libnx` = .NET 11 NativeAOT), but neither is a drop-in replacement for Mono
full AOT with unmodified game DLLs, `Assembly.Load` of mods, reflection-heavy XML/`XmlSerializer` and Harmony patching —
NativeAOT requires full static analysis, CoreCLR needs JIT/RWX code memory and a much larger runtime. Mono remains the right
runtime for StardewMAPI-nx for now.

### 3.4 Verdict

- Do **v9.0.23 servicing merge now** (0 conflicts; security/BCL fixes; zero API churn).
- Do **.NET 10 LTS** as the next planned platform step after LLVM+Release: feasible, 18 trivial conflict files, gives LTS and
  long-term BCL/security value; do not sell it internally as a performance upgrade (estimate ≤0–10 % on managed code, unmeasured;
  expected NRO size change small and can go either way; must be validated on hardware).
- **Skip .NET 11** until 10 is shipped and validated (more churn, Mono moving behind CoreCLR on mobile/WASM, 28 conflict files).

---

## 4. LLVM AOT and how it plugs into mono-nx's build (coordinated with `mono-llvm-aot.md`)

- rel-3 SDK: `mono-aot-cross --version` = `Mono JIT compiler version 9.0.3.0`, `LLVM: supported, not enabled`; `--aot=llvm` fails
  ("--llvm not enabled in this runtime"); no `opt`/`llc`/`libc++` in the SDK. The target runtime `libmonosgen-2.0.a` already defines
  the LLVM helper stubs LLVM-compiled objects need (other agent verified), so **no target runtime rebuild is needed**; the link
  and boot with LLVM objects is still unproven (the LLVM agent is prototyping it in `work/llvm-aot`).
- An LLVM-enabled compiler was built by terrabuilder from `JohnUzoka/dotnet_runtime` `terrabuilder-nx` @ 7f043851 (9.0.3-based):
  `scripts/release_bcl/build_llvm_cross.sh` does step 1 `ROOTFS_DIR=$DEVKITPRO ./build.sh -s mono.aotcross
  /p:MonoGenerateOffsetsOSGroups=libnx` (offsets header with the Switch toolchain) and step 2 `unset ROOTFS_DIR; ./build.sh -s mono
  /p:AotHostArchitecture=x64 /p:AotHostOS=linux /p:MonoCrossAOTTargetOS=libnx /p:SkipMonoCrossJitConfigure=true
  /p:BuildMonoAOTCrossCompilerOnly=true /p:MonoAOTEnableLLVM=true /p:Compiler=clang-19` (LLVM 19's libc++ headers need clang ≥ 19;
  the image adds clang-19 to the mono-nx Dockerfile base). Result: `aot-compiler/` = `mono-aot-cross` 18.57 MB (LLVM 1900),
  `opt` + `llc` (LLVM 19.1.0, 60.5 MB each), `libc++.so.1`, `libc++abi.so.1` (141,351,456 B total).
- What mono-nx itself needs for LLVM support:
  1. `Dockerfile`/toolchain image: add clang-19 (LLVM 19 headers/libs; the terrabuilder image is `localhost/monobuild:local` + `clang-19 lld-19`).
  2. `build_mono.sh`: add an LLVM step (or `LLVM=1` flag) that runs the offsets step and the `MonoAOTEnableLLVM=true`
     cross-compiler build above; `gather_sdk.sh` would collect `opt`, `llc`, `libc++.so.1`, `libc++abi.so.1` next to the LLVM
     `mono-aot-cross` (SDK grows by ~141 MB compressed less).
  3. Our AOT stage: pass `--llvm`, `llvm-path=<aot-compiler>`, `llvm-outfile=<mod>-llvm.o`, `temp-path=…` per module and link the
     `-llvm.o` sidecar together with the regular `.o` (mono-llvm-aot.md §4 has the exact command shape); trampoline pool sizes stay
     as today (LLVM AOT emits the same trampoline layout).
  4. Independent confirmation that this is ordinary work: `pixelomer/mono-nx` (`main` "mono-nx with LLVM helpers") adds
     `build_llvm.sh` + `notes/LLVM.md` and a `libnx-llvm` branch; terrabuilder already ships the 5-file `aot-compiler/` component.
- Benefit (from `mono-llvm-aot.md`, measured): `.text` −15.0 % (`System.Collections`), −19.4 % (`StardewModdingAPI`,
  `System.Private.Xml`), −23.2 % (`ContentReaders`), compile 4–12× slower (irrelevant per user), tModLoader LLVM code −31 % and
  hardware fps 42.9 vs 34.1 in terrabuilder's run; estimated −10…20 MB `.text`, CALL26 headroom 2.53 → ~12–22 MiB, NRO 266 → ~251 MB.
  No target runtime rebuild → can be shipped as an SDK change and switched on per module (top consumers first, or every module
  in an "optimized" profile since build time is not a concern).

---

## 5. Universal improvements in mono-nx (launcher, scripts, runtime) — inventory

### 5.1 Already local in StardewMAPI-nx (validated; should live in our mono-nx fork)

- `native/shared/heap.c`: constrained-heap split — `size <= 0x80000000` → libnx gets 2/3 (newlib), mono 1/3; full-memory heap keeps
  50/50. Fixes OpenGL/swapchain OOM in applet mode / heap-override / emulator (rel-3 release notes themselves say OpenGL stopped
  working in applet mode because "half of the heap is now used for the mono managed heap"). Independently, zxkzxx/SVPC-NX reports the
  same 66/34 split.
- `native/shared/io_util.c`: `setvbuf(file_log_handle, NULL, _IONBF, 0)` so abnormal exits (svcExitProcess/abort/g_error) do not lose
  the tail of the redirected log file.
- `src/native/shared/log_path.c/h` (ours): per-run dated launcher logs (`logs/launcher/launcher-YYYYMMDD-HHMMSS.log`) with native
  strftime expansion — the same newlib `%F/%T` gap that breaks `mono-log-libnx.c` (patch in §7).

### 5.2 Upstream/terrabuilder runtime fixes to absorb

From JohnUzoka/dotnet_runtime `terrabuilder-nx` (7 commits over `libnx` 289cdaa5): Release sockets-console `#if DEBUG` guard;
`SystemNative_Rename` POSIX overwrite semantics on libnx (temp+rename, dirs rejected); `fchmod` `ENOSYS` ignored in `CopyFile`;
`mono-mmap-libnx.c` absolute-address alignment for `mono_valloc_aligned` (16 MB SGen nursery); emulated TLS NULL-value destructor
semantics (`mono_native_tls_set_value` clears the bitmap bit on NULL; destructor loop matches POSIX); `mini-runtime.c` skip codeman
write aliasing for AOT-only switch tables (`code_allocated` flag); interpreter `interp.c` stack pointer/data stack unwind across
nested compiled/interp boundaries. From zxkzxx/mono-nx (`patch_jit.py`): Release SDK build, `mono-tls.c` NULL destructor guard
(exelix already restored the bitmap check in 289cdaa5), single 64 MB libnx `jitCreate` pool with RW/RX address translation for
`mini-arm64.c` `create_thunk`/`arm_patch_full` and `mini.c`/`mini-runtime.c` switch tables — needed only if Mono JIT is to be used
(SVPC-NX's hybrid AOT+JIT), not for pure full AOT.

### 5.3 Launcher/script defects found while reading upstream master (fixed in our prototype branch)

- `native/shared/core.c`: `enable_debug_server` was parsed with `pconfig->enable_debug_server = inf_dup_unquote(value)` — a `char*`
  assigned to `bool` (any value, even `false`, enables the debugger server, and leaks). Fix: `strcmp(value, "true") == 0`.
- `native/shared/core.c`: the `runtime_logging` test is a separate `if` followed by `if (logging) … else if (…)`, so the known key
  `runtime_logging` falls into the final `else return 0;` (inih treats that as an error; `INI_STOP_ON_FIRST_ERROR` defaults to 0 so
  parsing continues, but `ini_parse` returns a positive error line and the setting is misreported). Fix: join the `else if` chain.
- `native/shared/io_util.c` `io_debugf`: fixed 512-byte stack buffer truncates mono exception stack traces; fix: two-pass
  `vsnprintf` into heap when `needed >= sizeof(buffer)`.
- `build_mono.sh`/`gather_sdk.sh`/`copy_sd_files.sh` hardcode `.Debug` paths; `build.yml` has no configuration input; Release build
  fails in `SocketAsyncEngine.Libnx.cs` (Console not referenced in Release) — needs the `#if DEBUG` patch.
- `mono-log-libnx.c` (dotnet_runtime): `strftime(..., MONO_STRFTIME_F " " MONO_STRFTIME_T, …)` prints literal `%F %T` on newlib;
  also `logFileName = ".//mono.log"` (FIXME) is cwd-relative (works on sd root only if cwd is root).
- `icu/build_icu.sh`: `-with-cross-build=` (single dash) vs autoconf's `--with-cross-build`; trimmed-ICU steps remain commented out
  ("barely tested"); rel-3 ships the full 31.9 MB `icudt77l.dat`. Trimming ICU data (or invariant mode) is the single cheapest
  NRO/romfs size win (~30 MB) if game localizations permit.
- `notes/aot.md` is stale: still says hello NRO ≈ 60 MB (half ICU) and recommends `direct-pinvoke` "not currently done", while
  rel-3 AOT already uses `direct-pinvoke`/`direct-icalls`; `build_aot.sh`/`aot_config.ini` have no Release/LLVM switch.
- `copy_sd_files.sh`/`gather_sdk.sh` no checksums/manifests; workflow uploads artifacts without digests.
- Minor: `core.c` `mono_nx_exit(int code)` ignores `code`; `application_initialize` leaks already-parsed strings on fatal paths;
  `io_util.c` `io_strdup` doesn't handle `malloc` failure. Not important for our game.

### 5.4 Local prototype branch in the cloned fork (not pushed)

`C:\Users\DreadLord\Downloads\Nintendo\mono-nx`, branch `foundation-proto` @ `f85bda6` (based on `285b277`):

- `native/shared/heap.c`: constrained-heap 2/3 split (from §5.1, hardware-verified in our project).
- `native/shared/io_util.c`: unbuffered file log + dynamic `io_debugf` buffer.
- `native/shared/core.c`: `enable_debug_server` bool parse; `runtime_logging` else-if chain.
- `build_mono.sh`: `CONFIGURATION=${CONFIGURATION:-Debug}` (`-c "$CONFIGURATION"` on all three dotnet build invocations); when
  Release, applies `patches/runtime/0001-release-build-sockets-console.patch`; applies `0002-mono-log-libnx-strftime-portable.patch`
  idempotently. `gather_sdk.sh`: all paths parameterised by `$CONFIGURATION`, Release staged to `sdk_build-release` /
  `mono-nx-sdk-linux-x64-release.zip`. `copy_sd_files.sh`: `$CONFIGURATION` paths. `.github/workflows/build.yml`: `configuration`
  input passed into the container as `-e CONFIGURATION`.
- `patches/runtime/`: `0001-release-build-sockets-console.patch` (Release build blocker, from terrabuilder-nx a55de59b7),
  `0002-mono-log-libnx-strftime-portable.patch` (numeric strftime specifiers + epoch fallback for `mono-log-libnx.c`).

Validation done (container `devkitpro/devkita64:latest`, scripts mounted read-only):
`bash -n` OK for `build_mono.sh`, `gather_sdk.sh`, `copy_sd_files.sh`, `github_actions_build.sh`; both patches `git apply --check`
clean against `dotnet_runtime` `libnx` 289cdaa5; `aarch64-none-elf-gcc -std=gnu11 -fsyntax-only -Wall -Wextra` clean for
`core.c` and `heap.c` (only pre-existing unused-parameter warnings in `core.c`) and for `io_util.c` with `-DU_HAVE_CHAR16_T=0`
(the SDK's ICU headers otherwise need newlib `uchar.h`, which devkitA64 lacks — our project's build passes whatever flags its
Makefile uses). Full `CONFIGURATION=Release` mono build was **not** run here (hours, ~30 GB); terrabuilder's prebuilt Release
runtime/BCL/LLVM compiler is the evidence that the paths in `gather_sdk.sh` (`libnx.arm64.Release`, `net9.0-libnx-Release-arm64`,
`Mono.Linker/Release/net9.0`, `linux.x64.Release/cross/...`) exist and work (zxkzxx's fork uses the same names).

### 5.5 Fork plan

A local fork `DreadLord025/mono-nx` is worthwhile only as a thin patch queue on top of exelix11 master (or on JohnUzoka's
`terrabuilder-nx` tip for the runtime side): our launcher fixes (heap split, unbuffered log, timed log path, ini fixes, dynamic
debug buffer) + `CONFIGURATION=Release` scripts + `patches/runtime/` + LLVM `aot-compiler` packaging + the terrabuilder-nx 7
runtime commits. Upstream candidates for exelix11/mono-nx (small, generic): heap split on constrained heaps, unbuffered log,
`io_debugf` dynamic buffer, ini fixes, `CONFIGURATION` support, Release `#if DEBUG` socket fix, strftime fix. LLVM compiler build
step would be a larger PR; pixelomer independently did the same (`build_llvm.sh`), so upstreaming is optional.

---

## 6. Open questions / not verified

- Whether LLVM AOT objects from the terrabuilder compiler link and boot against rel-3 `libmonosgen-2.0.a` on hardware (the LLVM
  agent is prototyping; link+boot untested as of `mono-llvm-aot.md`).
- Hardware-measured FPS/load/save delta of a full Release SDK vs rel-3 Debug (managed BCL part is the only expected real gain;
  our estimate is a few % on managed code, unmeasured).
- Whether `ENABLE_CHECKED_BUILD` removal in a Release `libmonosgen` gives measurable GC/thread gains (0–5 % estimate).
- .NET 10 LTS runtime delta on our modules: not measured (would need building the rebased fork and AOT-ing the game).
- Whether any .NET 10/11 BCL change improves `XmlSerializer` save/load beyond what our reflection-cache patch already did
  (release notes show no System.Xml perf headline).
- Exact .NET 10/11 status of `offsets-tool.py` (moved upstream) and any new `pal_*` newlib gaps introduced in 10/11 (the 18/28
  conflict files list is a lower bound on porting work; new libnx code may also be needed for new PAL APIs).
- GC tuning (`MONO_GC_PARAMS` via config.ini/env, nursery size, major collection thresholds) and trimmed ICU data: feasible on the
  current runtime without rebuild; untested here.

---

## 7. How to reproduce the key numbers

Scratch dir `S = C:\Users\DreadLord\AppData\Local\Temp\opencode\mono-nx-research`:

- Downloads (verified SHA-256 against `mono-nx.md`): `mono-nx-sdk-linux-x64-rel3.zip` (rel-3 SDK), `terrabuilder-toolchain-2026-11-01.tar.xz`
  (extracted subset `tb/toolchain/{runtime,aot-compiler,framework-aot,manifest.json,sdk/dotnet_runtime/artifacts/{obj/mono,bin/mono,bin/native}}`).
- `probe.sh`, `probe2.sh`, `probe3.sh`, `probe4.py`, `probe5.sh`, `probe6.sh` — run in `devkitpro/devkita64:latest` with `-v S:/w:ro`:
  reads `DW_AT_producer` from archive objects (need `ar x` into `/tmp`; objects are `*.obj`), sums ELF sections, lists DLL sizes,
  strings counts.
- `rebase_test.py` (run with `C:\Users\DreadLord\AppData\Local\Programs\Python\Python315\python.exe`): 3-way merge of the libnx diff
  onto `release/10.0` / `release/11.0` / `v9.0.23` (`v9.0.23` commit `9d2830390d962a3d36a049497d764036c6786837`); outputs the
  conflict tables in §3.2.
- `validate_fork.sh`, `validate_native.sh` — bash syntax, `git apply --check` of the prototype patches, cross `-fsyntax-only` of
  `native/shared/*.c` against SDK headers.
- API queries: `repos/exelix11/mono-nx/{releases,forks,branches,issues,pulls}`, `repos/exelix11/dotnet_runtime/{branches,commits,compare}`,
  `repos/dotnet/runtime/{releases,tags,branches,compare}` (2026-12-21).
