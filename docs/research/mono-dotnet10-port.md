# .NET 10 LTS libnx/Mono port — rebase, build and hello boot validation

**Date:** 2026-12-21 / 2026-12-22
**Scope:** validate the .NET 10 LTS rebase of exelix11's `libnx` dotnet_runtime port (deep-dive item 4 in
`mono-nx-deep-dive.md`): create the branch, resolve conflicts, build a Release SDK with devkitA64 in
Docker, boot a hello NRO in NeXium, test the BCL patch and LLVM AOT compiler, and list what
StardewMAPI-nx has to change. No game/SMAPI AOT build, no NSP, no real hardware, no push; only this
doc was added to the repo.

> **Update 2026-12-22 — the port is now implemented behind an opt-in (`work/dotnet10-runtime`).**
> The full game + SMAPI + NPC Map Locations managed pipeline runs on .NET 10 in Docker:
> `scripts/docker/build_release_sdk_image.sh --release net10` builds
> `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` (base `:20260219-rel3` + `sdk-release-net10`
> tarball SHA-256 `b38c0abf…f24830` + the two shared CoreLib ILLink XMLs that the published tarball
> omits, vendored in `scripts/aot-trim/dotnet10-illink/`); `stage_aot.sh` / `src/native/Makefile`
> auto-detect the net10 layout (TFM `net10.0`, 3 ILLink `-x` XMLs, separate brotli archives);
> `src/native/stubs/bcl_native_stubs.c` gains 3 weak `CryptoNative_*` stubs
> (`GetDefaultSignatureAlgorithms`, `SslSetClientSigalgs`, `SslSetSigalgs`) for the net10
> `System.Net.Security` P/Invokes. Production mod config `stage_aot.sh --extra-library-trim
> --aot-dedup --llvm` → `stage_link.sh`: **84 trimmed DLLs, 85 modules, 149,252/150,060 methods,
> NRO 147,102,828 B (net9 145,237,472 B, +1.28 %), CALL26 headroom 61,247,512 B ≈ 58.4 MiB
> (net9 59.5 MiB), status ok**; `patch-bcl` applied unchanged to the net10 `System.Private.Xml.dll`
> (`verified=True`). The net10 hello NRO boots in NeXium (`Runtime: 10.0.16` path already proven;
> rebuilt with the repo scripts, `DEDUP_HELLO_OK checksum=5410`). **Default flipped to .NET 10 on
> 2026-12-23** (the repo image/SDK/TFM defaults now point at the net10 SDK; v9.0.23 remained
> verified unchanged and is the opt-in legacy release via `--release v9023` / `MONO_NX_TFM=net9.0`).
> Still pending: NeXium/hardware boot of the full net10 NRO (in progress on the flipped default). Commands, numbers, files and the remaining checklist are in
> `docs/research/dotnet10-status.md`; §6 items 1–3 and 5 below are implemented there, item 4
> (`native/hello`) remains optional and item 6 (launcher preload hook) turned out unnecessary (the
> `assembly.c` `assemblies_path` fallback is in `libnx-net10`).

---

## 0. Verdict

- **.NET 10 LTS works for the libnx Mono port.** A complete Release SDK builds from source
  (runtime, CoreLib, 171 framework DLLs, Release ILLink, non-LLVM and LLVM `mono-aot-cross`), a
  `net10.0` hello app trims, AOT-compiles, links and **boots in NeXium 0.1.0** printing
  `Runtime: 10.0.16` and terminating cleanly, and our existing GamePatcher `patch-bcl` applies
  cleanly to the .NET 10 Release `System.Private.Xml.dll` (`Applied, verified=True`).
- **No .NET 10 libnx port existed before this work**: exelix11 `libnx` is 9.0.3-era, JohnUzoka's
  `terrabuilder-nx` fork is still `289cdaa5` + 7 fixes (net9.0 toolchain, dotnet SDK 9.0.102, no
  .NET 10 artifacts). The branch created here is the first .NET 10 libnx branch known to us.
- **Rebase cost matched the deep dive** (18 conflict files, all build glue/shims) **but the real
  porting work was 8 non-conflict breakages** found by compiling and booting: sockets API changes,
  minipal host/target split, `mono.proj` libclang/offsets properties, ILLink XML layout change, and a
  genuine .NET 10 behavior change (CoreLib's AOT module now references other framework assemblies → early
  AOT dependency load without a preload hook → deadlock in the Resolving-event fallback). All fixed in
  the branch; none needs a redesign.
- **Benefit unchanged from the deep dive**: .NET 10 is LTS (net9.0 EOL 2026-11-10), brings BCL/Mono
  fixes, and keeps Mono full AOT working. Not a perf/size lever by itself: native `libmonosgen`
  `.text` is unchanged (2,378,884 B vs rel-3 2,384,388 B), Release BCL is 16.64 MB (171 DLLs) + CoreLib
  4.98 MB vs rel-3 Debug 18.62 MB (168 DLLs) + 5.57 MB (−10.6 % overall; +5.7 % vs net9 *Release*).
  The hello NRO drops 61.46 MB (rel-3) → 56.34 MB, mostly because of Release BCL/AOT.
- **Recommendation:** adopt .NET 10 as the next platform step after the Release + LLVM SDK work; it
  needs a mechanical SDK-path update in `scripts/stage_aot.sh`, `src/native/Makefile`,
  `scripts/docker/Containerfile.toolchain` and `native/hello`, then the full game/SMAPI AOT + NeXium +
  hardware validation that this doc did not run.

---

## 1. Repos and state (checked 2026-12-22)

| Repo | Finding |
| --- | --- |
| `exelix11/dotnet_runtime` | branches: `libnx` @ `289cdaa5` (unchanged, 9.0.3-era), `main` frozen; no .NET 10 work |
| `JohnUzoka/dotnet_runtime` | only `terrabuilder-nx` @ `7f043851` (`289cdaa5` + 7 commits, still 9.0.3-based) |
| `JohnUzoka/terrabuilder-nx` | `toolchain.lock.json`: runtime commit `7f043851`, mono-nx SDK rel-3, `dotnet_sdk: 9.0.102`, Containerfile `dotnet-install --channel 9.0 --version 9.0.102`; all scripts (`compile_terraria_aot.py`, `tmod/build_tmod_corelib_aot.py`, `tmod/runtime/assemble.py`, `terrabuilder_pkg/toolchain.py`, `release_bcl/verify_artifact.py`) use `net9.0-libnx-*-arm64`, `Mono.Linker/Debug/net9.0`, `lib_net9.0`. Its 2026-11-01 prebuilt toolchain bundle is **not** .NET 10. |
| upstream `dotnet/runtime` | base chosen: **`v10.0.16`** (`e90aefe1c`, 2026-12-08, release/10.0 LTS). Branch tip `release/10.0` was `77a1a81571` (2026-12-17), 34 commits ahead of v10.0.16; `global.json` SDK 10.0.115, Arcade 10.0.0-beta.26561.107, Mono LLVM pin 19.1.0-alpha.1.25461.1 |

Working clone: `C:\Users\DreadLord\Downloads\Nintendo\dotnet_runtime-net10` (own copy; the other agent's
`dotnet_runtime` clone was not touched). Branch **`libnx-net10`** @ **`3d5179750`**, based on `v10.0.16`:

| Commit | Content |
| --- | --- |
| `4e8c5a8f5` | 3-way merge of `libnx` (`289cdaa5`, base `c97d3a41`) onto `v10.0.16`; 18 conflict files resolved |
| `45d9eb013` … `2372da25b` | 7 cherry-picked `terrabuilder-nx` commits (applied cleanly): switch-table codeman AOT alias, sockets `#if DEBUG` guard, fake-mmap absolute alignment, TLS NULL destructor semantics, interpreter unwind ×2, `SystemNative_Rename`/fchmod fix |
| `548fff7bc` | `mono-coop-managed-allocator` (sgen critical region off under coop suspend + LLVM alloc barrier), `mono-aot-alc-resolve` (reverted later), newlib strftime fix in `mono-log-libnx.c` |
| `1a8c66811` | fixes found by building/booting: sockets, minipal host/target, `mono.proj` libclang + offsets re-run, `assembly.c` `assemblies_path` fallback, ALC patch reverted |
| `3d5179750` | `libnx-net10/` build recipe (Dockerfile, `build_target.sh`, `build_aot.sh`, `gather_sdk.sh`, `rebuild_runtime.sh`, `hello_net10.sh`, README with full details) |

Final diff vs `v10.0.16`: **110 files, +3157/−247** (103 code/props files + 7 recipe files).

---

## 2. Rebase: the 18 conflicts (as predicted) and how they were resolved

| File | Upstream .NET 10 change | Resolution |
| --- | --- | --- |
| `Directory.Build.props` (2) | host/target OS properties split into new `eng/OSArch.props` and `eng/RuntimeIdentifier.props` | take upstream imports; add `_hostOS=libnx`, `TargetsLibnx`, `TargetsUnix` libnx term in the two new props files |
| `eng/common/cross/toolchain.cmake` | added `loongarch64`, `NOT OPENBSD` | libnx arm64 branch (devkitA64, `-DSWITCH`, `-O2`) auto-merged; added `OR LIBNX` to the compiler-target list |
| `eng/native/configureplatform.cmake` | emscripten check now `emscripten OR browser` | libnx block + upstream emscripten/browser block |
| `Microsoft.NETCore.App.Runtime.props` | `PublishReadyToRun` block moved into per-flavor `*.Runtime.{Mono,CoreCLR,NativeAOT}.sfxproj` | take upstream; libnx added to the CoreCLR crossgen-disable list in `Microsoft.NETCore.App.Runtime.CoreCLR.sfxproj` (Mono sfxproj already sets false) |
| `Common.Tests.csproj`, `System.Net.NameResolution.csproj`, `System.Net.Sockets.csproj` (2), `System.Security.Cryptography.csproj` | new TFMs (`wasi`, `wasi` group for sockets), `SYSTEM_SECURITY_CRYPTOGRAPHY` define | upstream TFMs + `$(NetCoreAppCurrent)-libnx`; see §3 for Sockets item groups |
| `RuntimeMetrics.cs` | new `!IsWasi()` | `!IsOSPlatform("libnx") &&` upstream condition |
| `CoreLib.Shared.projitems` | added `EnableLibraryImportGenerator` | keep + libnx in `UseMinimalGlobalizationData` |
| `mono.proj` (2) | `MonoUseCrossTool` lines; wasi perf-tracing group became `Browser or Wasi` | keep upstream + libnx `BuildMonoAOTCrossCompiler`/perf-tracing/`TARGET_BUILD_ARCH=arm64` groups |
| `mono-threads-posix.c` | uses `mono_valloc` for the memory-barrier page | `#if HOST_LIBNX` `__libnx_aligned_alloc` branch + upstream `mono_valloc` else |
| `apphost/static/CMakeLists.txt` (2) | `NOT ANDROID/BROWSER/APPLE` lists changed | upstream + `AND NOT CLR_CMAKE_TARGET_LIBNX` |
| `System.Native/CMakeLists.txt` | `${MINIPAL_SOURCES}` removed (minipal is a separate target), wasi if/else | take upstream `if (CLR_CMAKE_TARGET_WASI)`, keep auto-merged libnx `elseif` branch |
| `pal_networking.c` (5) | `#if defined(CMSG_SPACE)`, `__HAIKU__`, `HAVE_NET_IF_H` guards | Haiku + libnx `#elif`s; libnx `DISABLE_IPV6` buffer-size code inside the upstream `CMSG_SPACE` guard; upstream `sendto` fallback kept; `#if TARGET_LIBNX` → `#elif HAVE_NET_IF_H` → `#else` |
| `pal_threading.c` | `TryGetUInt32OSThreadId` now `minipal_get_current_thread_id()` | take upstream; add `TARGET_LIBNX` to `src/native/minipal/thread.h` (`threadGetCurHandle`, no `_Thread_local` cache, no `pthread_setname_np`) |
| `pal_time.c` | — | `#if defined(HAVE_GETRUSAGE) && !defined(HOST_BROWSER) && !defined(TARGET_LIBNX)` |
| `configure.cmake` | wasi/browser split, `unset(HAVE_GETNAMEINFO)` for wasi | libnx branch `set(HAVE_FORK 0)` between wasi and browser |
| `offsets-tool.py` | **moved** to `src/mono/mono/offsets/offsets-tool.py` and now imports `clang.cindex` from the libclang NuGet package instead of the vendored `tools/offsets-tool/clang/` | git rename-detected and auto-merged; both libnx hunks (`LIBNX_DEFINES`, `aarch64-none-elf` + `devkitA64` sysroot target) landed in the new file; `mono.proj` already points at the new path |

All 8 added libnx files (`mono-mmap-libnx.c`, `mono-log-libnx.c`, `mono-codeman-libnx.c/.h`,
`mono-threads-libnx.c`, `SocketAsyncEngine.Libnx.cs`, `Environment.Libnx.cs`, `pal_process_libnx.c`)
merged untouched; all mono TLS/SGen/AOT/arm64/coop-suspend hunks, `src/mono/CMakeLists.txt` libnx
branches, `mono.proj` `TargetsLibnx` properties (`MonoAotAbi=aarch64-none-elf`, offsets prefix/sysroot),
`monoaotcross.proj` `+libnx+` target and `eng/build.sh --os libnx` auto-merged.

---

## 3. What .NET 10 broke beyond the conflicts (found by building and booting)

1. **`System.Net.Sockets` net10.0-libnx compile errors** (10 errors):
   - upstream moved `UnixDomainSocketEndPoint.Unix.cs` into the unix-only item group and libnx
     excludes it → missing `s_nativePathLength/Offset/AddressSize`, `CreateSocketAddressForSerialize`.
     Fix: libnx group compiles `SocketAsyncEngine.Libnx.cs` + `UnixDomainSocketEndPoint.Unix.cs` +
     `$(CommonPath)Interop\Unix\System.Native\Interop.SocketEvent.cs` (libnx's `SocketAsyncEngine.Libnx.cs`
     and `SocketAsyncContext.Unix.cs` need `Interop.Sys.SocketEvents/SocketEvent`).
   - `SocketAsyncContext.Unix.cs` now calls the static `SocketAsyncEngine.UnregisterSocket(this)`;
     the libnx engine has `void UnregisterSocket(IntPtr handle)` against its own handle→context map.
     Fix (`#if TARGET_LIBNX`): `_asyncEngine!.UnregisterSocket(_socket.DangerousGetHandle())`.
   - `SR.net_sockets_handle_already_used` was removed upstream → literal
     `"Handle is already used by another Socket."` in `SocketAsyncEngine.Libnx.cs`.
2. **minipal compiled on the Linux host for a libnx target.** The host `mono-aot-cross` build for
   `AOT_TARGET_TRIPLE=aarch64-none-elf` defines `TARGET_LIBNX` (src/mono/CMakeLists target system)
   but compiles `src/native/minipal` with host clang: `random.c` `#include <switch.h>` failed, and
   `.NET 10` also added `minipal_objects` to the aot-cross build. Fix: libnx code in
   `minipal/random.c` and `minipal/thread.h` requires `TARGET_LIBNX && __SWITCH__` (true only for
   devkitA64 target compiles, also true for the System.Native target build because toolchain.cmake
   adds `-D__SWITCH__`). `minipal/thread.h` `#include <switch.h>` and `threadGetCurHandle` branch
   are guarded the same way; `__linux__` branch handles the host.
3. **`mono.proj` libclang package path empty for libnx.** `_LibclangPackageReferencePathPropertyName`
   was in an `ItemGroup Condition="'$(MonoUseCrossTool)' == 'true'"` at static evaluation, but on
   libnx `MonoUseCrossTool=true` is set *inside* the `BuildMonoCross` target → item missing →
   `--libclang="/tools/libclang.so"`, `PYTHONPATH=\tools\bindings\python` →
   `ModuleNotFoundError: No module named 'clang'`. Fix: condition also `or '$(TargetsLibnx)' == 'true'`.
4. **Offsets tool re-run in the host cross-compiler phase.** .NET 10 dropped the .NET 9
   `and !Exists('$(MonoAotOffsetsFile)')` condition on the offsets `Exec`; the host cross-compiler
   build runs with `ROOTFS_DIR=` (no sysroot) and on libnx runs the offsets tool with an empty
   `--sysroot` → "Sysroot dir for device not set.". Fix: run the tool only when the offsets file is
   missing, `MonoGenerateOffsetsOSGroups` is set, or `MonoAotCMakeSysroot` is non-empty (the offsets
   phase generates `artifacts/obj/mono/libnx.arm64.Release/cross/offsets-aarch64-none-elf.h`, 13,210 B,
   with `TARGET_ARM64`+`TARGET_LIBNX`).
5. **CMake clang toolchain needs LLVM binutils.** The aot-cross host build uses `compiler=clang`
   (clang-19) and `eng/native/configuretools.cmake` looks for `llvm-ar-19`/`llvm-nm-19`/…: add
   Debian `llvm-19` + symlinks `llvm-ar`, `llvm-nm`, `llvm-ranlib`, `llvm-strings`, `llvm-link`,
   `llvm-objdump`, `llvm-readelf`, `llvm-objcopy` → `/usr/bin/llvm-<tool>-19`.
6. **ILLink XML layout changed.** `src/mono/System.Private.CoreLib/src/ILLink/ILLink.LinkAttributes.xml`
   no longer exists; .NET 10 CoreLib's ILLink inputs are `mono/.../ILLink.Descriptors.xml` +
   `src/libraries/System.Private.CoreLib/src/ILLink/ILLink.Descriptors.Shared.xml` +
   `ILLink.LinkAttributes.Shared.xml` (plus optional substitutions). Our `stage_aot.sh`
   (`-x ILLink.Descriptors.xml -x ILLink.LinkAttributes.xml`) must pass these three.
7. **CoreLib's AOT module now references other framework assemblies → early-load deadlock.**
   In .NET 9 the AOT-compiled `System.Private.CoreLib` object's image table contains only
   `System.Private.CoreLib` (verified by AOT-compiling the rel-3 CoreLib: 0 external images). In
   .NET 10 it also references `System.Runtime.Serialization.Formatters` and
   `System.Diagnostics.DiagnosticSource`. `load_aot_module()` eagerly loads every image-table entry
   (`!mono_opt_aot_lazy_assembly_load`, unchanged default) during `mono_init()`'s corlib load. At
   that point no assembly preload hook is installed (`mono_domain_assembly_preload` is only installed
   later in `mono_runtime_init_checked()`), so `netcore_load_reference()` falls through the
   preload-hook step and reaches the managed `Resolving` event → `mono_class_get_assembly_load_context_class()`
   → `mono_class_from_name_checked(corlib, "System.Runtime.Loader", "AssemblyLoadContext")` →
   `mono_image_init_name_cache()` → `mono_image_lock(corlib)` → spin forever at libnx `mutexLock`
   (NeXium: `STUCK: CPU looping at PC 0x100e2b8f0`, stack `main → mono_jit_init → mini_init →
   mono_init_internal → load_in_path → … → load_aot_module → load_image → netcore_load_reference →
   mono_class_from_name_checked → mono_image_init_name_cache → pthread_mutex_lock`).
   Fix in `src/mono/mono/metadata/assembly.c` (`#if defined(TARGET_LIBNX)`): after the preload hook
   returns NULL, probe `assemblies_path` for `<name>.dll` with `load_in_path()` (same fallback
   `mono_assembly_load_corlib()` already uses). The hello trace then shows
   `Assembly found in assemblies_path: 'System.Runtime.Serialization.Formatters'` and boot proceeds.
   A launcher-side `mono_install_assembly_preload_hook` before `mono_jit_init` would be an
   alternative, but the runtime fix keeps existing mono-nx launchers unchanged.
8. **`mono-aot-alc-resolve` (terrabuilder patch) reverted.** It was first suspected for the deadlock,
   but the deadlock persisted without it (the real cause is #7). Reverted to keep loader behaviour
   identical to exelix's `libnx`; re-evaluate separately for custom-ALC mods. The other
   terrabuilder patch (`mono-coop-managed-allocator`) and our strftime fix remain.
9. Minor: `native/hello/global.json` pins SDK `9.0.102` → needs `10.0.115`; `native/hello/App/App.csproj`
   must target `net10.0`.

---

## 4. Build: image, commands, time/disk, artifacts

Docker image (`libnx-net10/Dockerfile`, built in 43 s): `stardewmapi-nx-toolchain:20260219-rel3`
(devkitA64 20260219, cmake 3.31.6, mono-nx rel-3 ICU at `/opt/mono-nx-sdk/icu/libnx`) +
`clang-19 lld-19 libclang-19-dev llvm-19` + .NET SDK **10.0.115** (`/usr/local/dotnet-10`,
`DOTNET_ROOT`). Source is `git archive HEAD` extracted to `/build/dotnet_runtime` (LF; do not bind-mount
the Windows CRLF checkout).

| Step | Command (see `libnx-net10/` scripts in the clone) | Time |
| --- | --- | --- |
| 1 target build | `ROOTFS_DIR=/opt/devkitpro ./build.sh -c Release --subset mono.runtime+mono.corelib+libs.native+libs.sfx --cross -a arm64 --os libnx` | ~19 min cold (20-core box, shared with other builds; incremental 6 s runtime / 2.5 min libs) |
| 2 offsets | `ROOTFS_DIR=/opt/devkitpro ./build.sh -c Release -s mono.aotcross /p:MonoGenerateOffsetsOSGroups=libnx` | 7 s (+2.8 min NuGet restore of LLVM/libclang packages first time) |
| 3 host aot-cross | `ROOTFS_DIR= ./build.sh -c Release -s mono /p:AotHostArchitecture=x64 /p:AotHostOs=linux /p:MonoCrossAOTTargetOS=libnx /p:SkipMonoCrossJitConfigure=true /p:BuildMonoAOTCrossCompilerOnly=true /p:BuildMonoAOTCrossCompiler=true` | 34 s |
| 4 LLVM aot-cross | same + `/p:MonoAOTEnableLLVM=true /p:Compiler=clang-19` | 30 s (incremental, replaces `mono-aot-cross` in the same output dir) |

Resources: `/build` 5.8 GB (source+artifacts 2.9 GB, NuGet 2.4 GB, staged SDK 368 MB); container 15 GB
RAM / 20 cores; CMAKE_BUILD_PARALLEL_LEVEL=4. No OOM.

| Artifact (Release) | Size |
| --- | --- |
| framework `bin/runtime/net10.0-libnx-Release-arm64` | **171 DLLs, 16,640,512 B** (+3 vs net9: `System.Linq.AsyncEnumerable`, `System.Net.ServerSentEvents`, `System.Threading.AccessControl`; plus 171 `.pdb`, 110 `.xml`, 7 `.a` copies) |
| `System.Private.CoreLib.dll` (`bin/mono/libnx.arm64.Release`) | **4,983,296 B** (rel-3 5,572,096) |
| `System.Private.Xml.dll` | 3,101,184 B (rel-3 3,985,920; terrabuilder net9 Release 3,088,896) |
| `System.Text.Json` / `System.Text.RegularExpressions` | 638,976 / 374,784 B (rel-3 823,296 / 487,936) |
| `libmonosgen-2.0.a` | **50,941,294 B**, 285 objects, Σ `.text` **2,378,884 B** (rel-3 Debug 49,575,808 B, 277 objects, 2,384,388 B; terrabuilder net9 Release 50,399,152 B, 2.25 MB `.text`) |
| mono components | debugger-stub, diagnostics_tracing-stub, hot_reload-stub, marshal-ilgen-static (same names as rel-3) |
| `bin/native/net10.0-libnx-Release-arm64` | `libSystem.Native.a` 681,310; `libSystem.Globalization.Native.a` 626,098; `libSystem.IO.Compression.Native.a` 44,016; **new**: `libbrotlienc.a` 8,591,974; `libbrotlidec.a` 500,790; `libbrotlicommon.a` 178,068; `libz.a` 1,485,616 (same 7 `.a` are also copied into the runtime dir by the build) |
| zlib | `obj/mono/libnx.arm64.Release/_deps/fetchzlibng-build/libz.a` 1,205,712 B |
| `illink.dll` | `bin/Mono.Linker/Release/net10.0/illink.dll` 748,544 B |
| `mono-aot-cross` | non-LLVM `linux.x64.Release/cross/linux-x64/libnx-arm64/mono-aot-cross` **3,619,472 B** (`Mono JIT compiler version 10.0.16.0`, arm64, `LLVM: supported, not enabled.`, Suspend cooperative, GC sgen); LLVM build: `mono-aot-cross` **16,685,544 B** (`LLVM: yes(1900)`), `opt` 60,531,280, `llc` 60,548,136, `libc++.so.1` 1,401,400, `libc++abi.so.1` 305,288 (+ `.dbg` 16,095,936) |
| staged SDK (`gather_sdk.sh`) | `/build/sdk` 368 MB → tar.gz **127,659,627 B**, sha256 `b38c0abfaf1c79211c74188ccee32bc3ba4596a8c949c25c44c10c1257f24830` (same tree as rel-3 SDK layout but `net10.0-libnx-Release-arm64`, `Mono.Linker/Release/net10.0`, `mono/libnx.arm64.Release`, `linux.x64.Release`, plus the LLVM aot-compiler files) |

Toolchain `mono-aot-cross` still requires the rel-3 ICU 77 libraries/data: `System.Globalization.Native`
links against `/opt/mono-nx-sdk/icu/libnx/lib/libicu{uc,i18n,data}.a`; hello prints
`ICU initialized successfully` / `CLDR version: 47.0.0.0` with `icudt77l.dat`.
`System.Private.CoreLib.dll` in `mono/libnx.arm64.Release` is the only DLL there (same as rel-3);
`bin/runtime` holds the other 171.

---

## 5. Validation evidence

### 5.1 Hello NRO (net10.0) — boot in NeXium 0.1.0

Built with `libnx-net10/hello_net10.sh` (copy of `native/hello`; `App.csproj` `net10.0`,
`global.json` 10.0.115; ILLink Release `illink.dll` with the three net10 XMLs; AOT with the LLVM-enabled
binary without `--llvm`, i.e. non-LLVM backend; link adds the brotli/zlib archives):

- ILLink: **7 trimmed DLLs, 1,900,032 B** (`hello`, `System.Collections.Concurrent`, `System.Console`,
  `System.Diagnostics.DiagnosticSource`, `System.Private.CoreLib`, `System.Runtime`,
  `System.Runtime.Serialization.Formatters`).
- AOT: 7/7 modules (CoreLib + 6), 7 `mono_aot_module_*_info` symbols.
- Link: `hello.elf` 81,995,456 B; `aarch64-none-elf-size`: `text 22,213,975  data 306,960  bss 513,672`.
- **`hello.nro` 56,337,892 B** (NRO body 22,544,440 B at `0x1580038` + RomFS 33,793,452 B) — rel-3
  net9 hello was 61,464,708 B (body 27,258,880 + RomFS 34,189,388), i.e. **−5.13 MB**.
- NeXium (`nexium.exe <hello.nro>`, `NEXIUM_DATA_ROOT` isolated, `NEXIUM_DIAG=lite`,
  `NEXIUM_LOG_LEVEL=debug`): `Booting NRO` → `Starting emulation loop` → managed output in
  `sdmc/switch/StardewMAPI-nx/hello-log.txt`:
  `Hello from StardewMAPI-nx Mono AOT!`, `HELLO_AOT_NX_MARKER`, `Are we on switch? True`,
  **`Runtime: 10.0.16`**, `Sum of squares 1..10 = 385`, `hello-aot: managed Main returned`,
  `Terminating application`. No `Boot failed`, no `STUCK` error, no exception. One benign
  `[stuck-cpu #1]` warning during managed Main (`mono_type_create_from_typespec_checked`,
  resolved on next sample — not a stall).
- Enabling `runtime_logging = true` shows the full trace: `AOT: module System.Private.CoreLib wants
  to load image 1: System.Runtime.Serialization.Formatters` → `Assembly found in assemblies_path:
  'System.Runtime.Serialization.Formatters'` (the §3.7 fix) → continues to `mono_jit_exec`.
- First boot attempts deadlocked before the fix (§3.7); with the assembly.c fallback removed the
  `STUCK` dump was at `mutexLock` (libnx `mutex.c:39`) with frames `load_image` →
  `netcore_load_reference` → `mono_class_from_name_checked` → `mono_image_init_name_cache` →
  `mono_os_mutex_lock` → `pthread_mutex_lock`.

### 5.2 BCL patch (`patch-bcl`) on .NET 10 `System.Private.Xml.dll`

Existing prebuilt `StardewMAPI.Nx.GamePatcher.Cli.dll` (`patch-bcl --input <net10 Release
System.Private.Xml.dll> --output …`): **`Status: Applied, verified=True`**, output 3,104,256 B,
SHA-256 `491b4cf7…87c7`. Every edit matched on the first try: `WriteStructMethod` `DeclaredOnly`
62 → 60 at both sites; `AddObjectsIntoTargetCollection` → `ResolveAddMethod(Type, List<object>)`;
`WriteLiteralStructMethod` → `ResolveAddMethod(Type)` + `GetExistingCollection`/`IsReadOnlyPropertyMember`;
perf caches (`GetMemberValue`, `GetShouldSerializeMethodCached`, `GetDefaultConstructor`,
`ResolveAddMethod` Add-method cache, `GetMemberInfoCached`, `TypeScope.GetSettableMembers/GetAllMembers`).
**No BCL patch re-port is needed for net10**; only the SDK path in `stage_aot.sh` changes.

### 5.3 LLVM AOT with the .NET 10 compiler

`mono-aot-cross` 10.0.16.0 LLVM build on `hello.dll` (`--llvm` + `opt` + `llc`, 4 s, `Compiled:
1320/1320`): main object `.text` 17,980 B + sidecar `.text.*` 385,768 B = **403,748 B** vs plain
727,372 B (**−44.5 %**; small module). Not linked/booted as LLVM NRO here (link script for
`.mono_llvm_rodata` + sidecars was not exercised on .NET 10; object-level compatibility only).

### 5.4 Not validated here

- Full Stardew/SMAPI/ModContent ILLink → AOT → link → NRO build and NeXium boot on the net10 SDK.
- Real Switch hardware.
- Interpreter / Mono JIT (not built or tested; coop suspend and `MONO_ARCH_DISABLE_HW_TRAPS` kept as in
  `libnx`).
- ILLink Release behavior on the game roots/extras (`--disable-opt ipconstprop` workaround was for
  the Debug net9 ILLink assert; Release ILLink has no Debug asserts — expect it can be dropped, unverified).
- Offsets `--validate-outfile` diff vs the committed `libnx` offsets (libnx has no pre-generated
  `offsets-aarch64-none-elf.h` in tree; generated at build time).

---

## 6. What StardewMAPI-nx must change for a .NET 10 SDK

Nothing in the game/SMAPI managed pipeline or BCL patch logic; the changes are SDK paths/layout and
native link inputs (all mechanical; none applied here, since this task was doc-only):

1. **`scripts/stage_aot.sh`**
   - Default SDK component paths (`Release`/`net10.0`): `ILLINK_DLL=…/Mono.Linker/Release/net10.0/illink.dll`,
     `MONO_DLL_DIR=…/mono/libnx.arm64.Release`, `RUNTIME_DLL_DIR=…/runtime/net10.0-libnx-Release-arm64`,
     `MONO_AOT_CROSS=…/mono/linux.x64.Release/cross/linux-x64/libnx-arm64/mono-aot-cross`.
   - Find fallbacks: `-path '*/runtime/net9.0-libnx*/System.Collections.dll'` → `net*-libnx*` (or
     `net10.0-libnx*`) at lines ~734/825.
   - ILLink XMLs (lines ~795-796, 834-835, 1612, 1803, 2954): replace
     `ILLink.LinkAttributes.xml` (no longer exists) with `src/libraries/System.Private.CoreLib/src/ILLink/ILLink.LinkAttributes.Shared.xml`
     and also pass `src/libraries/System.Private.CoreLib/src/ILLink/ILLink.Descriptors.Shared.xml`
     alongside `src/mono/System.Private.CoreLib/src/ILLink/ILLink.Descriptors.xml` (hello trimmed fine
     with `-x` those three; manifest `descriptors` list must match).
   - BCL patch target `BCL_PATCH_TARGET`: the SDK's net10 Release `System.Private.Xml.dll` (the
     auto-discovery path also hardcodes `net9.0-libnx-Debug`).
   - Optional: drop `--disable-opt ipconstprop` for Release ILLink (untested on game extras).
2. **`src/native/Makefile`** (lines ~96-110, 243-250): `MONO_INC_DIR`, `NATIVE_LIB_DIR`, `MONO_LIB_DIR`,
   `ZLIB_LIB` SDK paths → Release/net10.0; the link must now include the separate brotli/zlib archives
   from `bin/native/net10.0-libnx-Release-arm64` (`libbrotlienc.a`, `libbrotlidec.a`,
   `libbrotlicommon.a`, `libz.a`); `libSystem.IO.Compression.Native.a` is 44 KB instead of 5.9 MB.
   Same four archives exist in `bin/runtime/net10.0-libnx-Release-arm64` if staging only that folder.
   Mono component/sgen/native lib names are unchanged.
3. **`scripts/docker/Containerfile.toolchain`**: install/extract the .NET 10 SDK (`mono-nx-sdk-net10-linux-x64-release.tar.gz`,
   127,659,627 B, sha256 `b38c0abf…f24830`; or rebuild with `libnx-net10/` scripts), update the
   `test -f …/Mono.Linker/Debug/net9.0/illink.dll` + `chmod +x …/linux.x64.Debug/…/mono-aot-cross`
   checks to `Release/net10.0`/`Release` paths, keep dotnet 11 (or add 10.0.115) to run `illink.dll`
   (it targets net10.0; a 10.0.115 runtime is what we ran it on). `icudt77l.dat` stays.
4. **`native/hello/`**: `global.json` SDK `10.0.115`, `App/App.csproj` `net10.0`, `build.sh` SDK
   paths (`net10.0`, `Release`, `linux.x64.Release`, new ILLink XMLs, brotli/zlib libs) — the working
   version is `libnx-net10/hello_net10.sh` in the clone.
5. **`scripts/README.md` / docs** line "`.NET 9 SDK` only for mono-nx ILLink (`illink.dll` targets
   `net9.0`)" → net10.0; `CliApplication.cs`/`SystemPrivateXmlBclPatch.cs` comments mention the net9 SDK
   path (text only).
6. **`native/shared/core.c` / `src/native/shared/core.c`**: no change required thanks to the
   `assembly.c` `assemblies_path` fallback (§3.7); a launcher-installed preload hook would be the
   alternative if upstream ever rejects the loader change.

Trimmed-DLL footprint note: net10 Release keeps more framework DLLs (171 vs 168) and is +5.7 %
larger than net9 *Release* (16.64 + 4.98 MB vs 14.89 + 5.57 MB) but −10.6 % vs rel-3 Debug; trimmed
output size for the same roots is determined by ILLink reachability (hello: 7 trimmed DLLs 1.90 MB;
RomFS 33,793,452 B vs rel-3 34,189,388 B for the same 7 files). Expect game `.text`/NRO to move only by
the Release-BCL delta already anticipated, not by .NET 10 itself (unmeasured on the game).

---

## 7. Verdict and next steps

**Does .NET 10 LTS work for our port? Yes** — the branch builds a full Release SDK (including LLVM
`mono-aot-cross`), boots a net10 hello NRO on NeXium, and needs no changes to the BCL patch.

**Benefit:** supported LTS platform (net9.0 out of support since 2026-11-10; .NET 10 LTS to Nov 2028),
~250 Mono fixes on release/10.0 since the 9.0.3-era base (mostly WASM/mobile, a few AOT/GC/marshal),
BCL fixes/features, and a foundation for any later .NET 11 work. Mono remains maintained in the 10.0
branch (Android can opt into CoreCLR; 11 makes CoreCLR default there), no arm64 full-AOT breakthrough.
Expected runtime/FPS effect: none by itself; Release BCL is the lever already planned separately.

**Next steps (in order):**
1. Wire the .NET 10 SDK into our toolchain (`stage_aot.sh`, `Makefile`, `Containerfile.toolchain`,
   `native/hello`) and run `native/hello` in CI to keep the paths honest.
2. Run the full `stage_patch → stage_bake → stage_aot → stage_link` pipeline on the net10 SDK for
   vanilla + the 81-module mod set; record `.text`/`.rodata`/CALL26 headroom/NRO vs the net9 numbers
   and verify the BCL-patched `System.Private.Xml.dll` survives ILLink+AOT.
3. Boot the game NRO in NeXium and on the Switch V2 (save/load, mod load, NetworkTransport sockets
   path, GC stability) — the sockets changes (`SocketAsyncContext`/`Libnx` engine) and the CoreLib
   preload fallback are the behavioral deltas to watch.
4. Decide on the reverted `mono-aot-alc-resolve` patch (custom-ALC mods) with a .NET 10-specific fix
   if needed, and on dropping `--disable-opt ipconstprop`.

**Blockers remaining:** none architectural; the SDK paths in our repo are not updated yet (doc-only
task), and game/hardware validation is pending.

---

## 8. Artifacts, clone and scratch

- Clone: `C:\Users\DreadLord\Downloads\Nintendo\dotnet_runtime-net10`, branch `libnx-net10`
  @ `3d517975063c2f0ef9ba5beb3a73a25500339fd5`; `libnx-net10/README.md` + scripts in the tree.
- Scratch `C:\Users\DreadLord\AppData\Local\Temp\opencode\net10-build\`:
  `mono-nx-sdk-net10-linux-x64-release.tar.gz` (127,659,627 B, sha256 `b38c0abf…f24830`),
  `hello-net10.nro` (56,337,892 B, sha256 `1206b01a…d0d5f` — the fixed build that booted;
  identical size/hash as `/build/hello/out/hello.nro` in the container), `System.Private.Xml.net10.dll` (3,101,184 B),
  `System.Private.Xml.net10.patched.dll` (3,104,256 B), Dockerfile/scripts, logs
  (`hello*.log`, `offsets.log`, `cross*.log`, `llvm.log`, `rt*.log`, `boot2.txt`), `nexium-data*/`.
- Docker: image `net10-mono-build:local`; container `mono-net10` (volume `net10-build`, `/build` 5.8 GB)
  still holds `/build/dotnet_runtime` (artifacts) and `/build/sdk` for follow-up work; remove with
  `docker rm -f mono-net10; docker volume rm net10-build` when done.
- Reproduce: `docker build -t net10-mono-build:local net10-build/`; run the four commands of
  `libnx-net10/README.md` inside `/build/dotnet_runtime` (source from `git archive HEAD` of the clone),
  then `gather_sdk.sh` and `hello_net10.sh`.

## 9. Sources (accessed 2026-12-21/22)

- `dotnet/runtime` v10.0.16 (`e90aefe1c`) tree in `dotnet_runtime-net10`; exelix11 `dotnet_runtime`
  `libnx` (`289cdaa5`, base `c97d3a41`); `JohnUzoka/dotnet_runtime` `terrabuilder-nx` (`7f043851`);
  `terrabuilder-nx` `toolchain.lock.json`, `scripts/toolchain/Containerfile`,
  `scripts/release_bcl/build_*.sh`, `native/patches/*`.
- Upstream differences confirmed in-tree: `git show 289cdaa5:…` vs `v10.0.16` for
  `assembly.c` (`netcore_load_reference` identical), `aot-runtime.c` (`mono_opt_aot_lazy_assembly_load`
  default FALSE since 9.0.3), `options-def.h`, `System.Net.Sockets.csproj`,
  `System.Runtime.Loader/src/System.Runtime.Loader.csproj` (partial facade forwarding to CoreLib),
  `src/mono/System.Private.CoreLib/src/ILLink/` (no `ILLink.LinkAttributes.xml`),
  `src/libraries/System.Private.CoreLib/src/ILLink/` (new shared XMLs).
- Measurements from the container `mono-net10` (logs above), NeXium log
  `nexium-data\logs\nexium-20261221-235759.log`, `hello-log.txt`,
  and the rel-3 SDK at `/opt/mono-nx-sdk` (CoreLib AOT object comparison, libmonosgen `.text` sum).
