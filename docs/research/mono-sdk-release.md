# mono-nx Release SDK (v9.0.23 + runtime fixes + LLVM AOT) — build, artifacts and validation

> **Update 2026-12-23:** this `.NET 9` v9.0.23 Release SDK is now the **legacy opt-in** release
> (`build_release_sdk_image.sh --release v9023`; image `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`).
> The repository default is the **.NET 10 LTS** `sdk-release-net10` SDK (image
> `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10`, see `docs/research/dotnet10-status.md`).
> Everything below documents the v9.0.23 build/validation as performed in December 2026.

**Date:** 2026-12-21
**Scope:** deliver the Release mono-nx SDK foundation upgrade requested after `mono-nx-deep-dive.md`: rebase the
`libnx` dotnet_runtime port onto upstream **v9.0.23** servicing (0 conflicts predicted), absorb the terrabuilder-nx
runtime fixes, build a **Release** configuration SDK (Release BCL, `-DNDEBUG` runtime, LLVM 19-enabled `mono-aot-cross`),
package it, and validate it against our pipeline (hello AOT+link+NeXium boot, `stage_aot.sh` smoke, representative
module AOT). Work was done on clones/branches only; the only file added to this repo is this document. No push.

**Artifacts (not in the repo):**

| Artifact | Location |
| --- | --- |
| Release SDK zip (119,094,436 B, 492 files) | published: `https://github.com/DreadLord025/mono-nx/releases/download/sdk-release-v9023/mono-nx-sdk-linux-x64-release.zip`; local copies in scratch `…\Temp\opencode\sdk-release\out\mono-nx-sdk-linux-x64-release.zip` and `…\sdk-release\toolchain-ctx\` |
| SHA-256 / per-file manifest | `SHA256SUMS`, `mono-nx-sdk-linux-x64-release.files.sha256` on the release page (local copy: `…\Temp\opencode\sdk-release\logs\` / `out\`); the former `…\Nintendo\mono-nx-sdk-release\` folder was removed after publishing |
| Evidence logs (build, probe, hello, NeXium, trials) | scratch `C:\Users\DreadLord\AppData\Local\Temp\opencode\sdk-release\{logs,out,integration}\` |
| Toolchain image with the SDK already installed | Docker tag `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023` (5.56 GB; rebuilt from `scripts/docker/Containerfile.release-sdk` by `scripts/docker/build_release_sdk_image.sh`; image ID recorded in §9.4) |
| Overlay Dockerfile for that image | `scripts/docker/Containerfile.release-sdk` + `scripts/docker/build_release_sdk_image.sh` in the repo (originally prototyped in `…\sdk-release\toolchain-ctx\Dockerfile.release-sdk`) |
| Rebased dotnet_runtime clone / branch / tag | `C:\Users\DreadLord\Downloads\Nintendo\dotnet_runtime-v9023`, branch `libnx-v9.0.23` @ `4ccf7cb0dec725094c2b55ea9300c075a4ec1867`, annotated tag `sdk-release-v9023` |
| mono-nx fork (prototype) branch with the reproducible build scripts | `C:\Users\DreadLord\Downloads\Nintendo\mono-nx`, branch `foundation-proto` @ `1592bdd` (on top of `f85bda6`) |

**Zip SHA-256:** `e195962ae57bb8e2f69b272b33805430e3a9b691d1f56948681d1ef60553ca26`.

**Verdict:** the Release SDK is a drop-in replacement for rel-3 in `stage_aot.sh` (verified, no script change needed
thanks to its find fallbacks) and gives a measurable **−9.7 % NRO / −13.3 % ELF `.text` / −21 % AOT object bytes** on
the hello-world proof, plus a Release BCL that is **−18.4 %** smaller, a Release runtime archive (`-O3 -O2`, no
checked build, `checked_build_init` gone, `.text` −1.1 %), all 7 terrabuilder-nx runtime fixes, the two extra
terrabuilder patches (coop managed allocator, AOT ALC resolve) and an **LLVM 19.1.0-enabled `mono-aot-cross`**
(`Mono 9.0.23.0`, `LLVM: yes(1900)`). Recommend switching the toolchain image to it; the coordinator only needs the
SDK overlay (or image tag) + a `MONO_NX_CONFIG` path change in `src/native/Makefile` (and optionally explicit
`Release` paths in `stage_aot.sh`). Remaining work: real Switch hardware run (not done here) and the LLVM link/boot
path already owned by `work/llvm-aot`.

---

## 1. Clone, branches and commits

| Repo | Location | Branch / tag | Head | Notes |
| --- | --- | --- | --- | --- |
| exelix11/dotnet_runtime fork | `…\Nintendo\dotnet_runtime-v9023` (copy of the existing blobless clone, full working tree 1.16 GB) | `libnx-v9.0.23` (from `libnx` @ `289cdaa5d`), tag `sdk-release-v9023` → `102fb0f54…` (annotated) | `4ccf7cb0dec725094c2b55ea9300c075a4ec1867` | untouched original clone remains at `…\Nintendo\dotnet_runtime` (`libnx` @ `289cdaa5d`) |
| upstream v9.0.23 | in the same repo (`v9.0.23` = `9d2830390d962a3d36a049497d764036c6786837`, released 2026-11-10) | merged into `libnx-v9.0.23` | merge commit `ff4638a6f` (parents `289cdaa5d`, `9d2830390d`) | fetched with `git fetch --filter=blob:none --shallow-since=2025-02-01 https://github.com/dotnet/runtime.git refs/tags/v9.0.23:refs/tags/v9.0.23` to connect histories (merge-base = `c97d3a41`, the port base from 2025-02-11) |
| JohnUzoka/dotnet_runtime `terrabuilder-nx` | fetched as `juz/terrabuilder-nx` (`7f043851e`) = `289cdaa5d` + 7 commits | 7 commits cherry-picked with `-x` | `1db9a29f0` … `6ff6f7d04` | applied over the v9.0.23 merge with **0 conflicts** |
| extra patches | `…\terrabuilder-nx\native\patches\mono-coop-managed-allocator.patch`, `mono-aot-alc-resolve.patch`; `…\mono-nx\patches\runtime\0002-mono-log-libnx-strftime-portable.patch` | 3 commits | `1209e9536`, `e840c0eba`, `4ccf7cb0d` | applied cleanly |
| mono-nx (exelix11/mono-nx fork) | `…\Nintendo\mono-nx` | `foundation-proto` | `1592bdd` (on `f85bda6`) | `LLVM=1` build support, extra runtime patches, `gather_sdk.sh` LLVM packaging, Dockerfile/workflow `clang-19 lld-19 llvm` |

### 1.1 v9.0.23 rebase — result

- `git merge --no-ff v9.0.23` into `libnx` → **clean, 0 conflicts**; merge commit `ff4638a6f`. Upstream delta brought in:
  **631 files changed, +37,842 / −6,705** (of which `src/mono` 84 files +791/−1,146; `src/libraries` 313 files
  +30,267/−3,307; `src/native` 37 files +665/−112; `src/mono/mono` 42 files, `mini`+`sgen` 22 files).
- Port integrity verified programmatically (`…\sdk-release\scripts\verify_rebase.py`):
  - Post-merge diff vs `v9.0.23` = **97 files** (8 added, 89 modified) — identical to the pre-merge port diff
    (`c97d3a41..289cdaa5d`, 97 files, +2,557/−240). The 10 port-modified files that upstream also touched
    (`eng/native/configurecompiler.cmake`, `src/mono/CMakeLists.txt`, `src/mono/mono.proj`, `class-init.c`, `icall.c`,
    `mini-arm64.c`, `mini-runtime.c`, `apphost/static/CMakeLists.txt`, `ds-ipc-pal-socket.c`, `pal_io.c`) auto-merged.
  - All 8 libnx-added files are **byte-identical** to `289cdaa5d` (SocketAsyncEngine.Libnx.cs, Environment.Libnx.cs,
    mono-codeman-libnx.c/.h, mono-log-libnx.c, mono-mmap-libnx.c, mono-threads-libnx.c, pal_process_libnx.c).
  - Every added/removed line of the original port diff is still present (multiset check) in all 89 modified files
    (`ALL PORT HUNKS PRESERVED`).
- After the 7 cherry-picks + 3 patches the branch diff vs `v9.0.23` is **101 files, +2,730 / −243** (the 4 extra files
  are `interp.c`, `aot-runtime.c`, `sgen-client-mono.h`, `mini-llvm.c`).
- Build-level sanity: the rebased tree builds (`global.json` now pins .NET SDK **9.0.121**; the image's 9.0.102/11.0.101
  would roll-forward to 11 → installed 9.0.121 with `dotnet-install.sh`), offsets header generates for libnx
  (`offsets-aarch64-none-elf.h`), runtime/CoreLib/libs/ILLink/LLVM cross-compiler all build and the hello NRO reports
  **`Runtime: 9.0.23`** (rel-3: `9.0.3`).

### 1.2 Runtime fixes: what was absorbed and why (applicability to StardewMAPI-nx)

All 7 commits from `terrabuilder-nx` were cherry-picked (`git cherry-pick -x 289cdaa5d..juz/terrabuilder-nx`, clean):

| New commit | Upstream (JohnUzoka) | Change | Applicability here |
| --- | --- | --- | --- |
| `1db9a29f0` | `bc5dc4de4` | `mini-runtime.c`: AOT-only switch tables are data (`mono_mem_manager_alloc`), skip `mono_codeman_enable_write_ex/disable_write_ex` for them | **High / correctness**: full-AOT `switch` tables otherwise pass a heap pointer as code; on Horizon it aborts. terrabuilder needed it since build 36. |
| `26cf05075` | `a55de59b7` | `SocketAsyncEngine.Libnx.cs`: `#if DEBUG` around `Logging`/`Console.WriteLine` (System.Console is only referenced in Debug) | **Required**: Release build blocker (also `patches/runtime/0001` of the prototype, now redundant). |
| `b250f87df` | `87f725bb1` | `mono-mmap-libnx.c`: `mono_valloc_aligned` aligns to the absolute address, not a page-index stride (SGen 16 MB nursery aborted at startup with "not aligned to 1000000" when heap_start is only 4 MB aligned as in mono-nx `heap.c`) | **High / correctness**: GC nursery alignment; our launcher `heap.c` aligns the Mono half to 4 MB. |
| `cf48e4ceb` | `3e86b285a` | `mono-tls.c`: bitmap tracks only non-NULL values; `mono_native_tls_set_value(key, NULL)` clears the bit so destructors do not run for cleared keys (thread_info_key NULL at thread exit) | **High / correctness**: managed thread exit/`unregister_thread` assert. Complements exelix's `289cdaa5d`. |
| `0b8c4b1ee`, `86a279583` | `bbd90e01b`, `b8a2fe0c2` | `interp.c`: restore `stack_pointer`/pop `data_stack` when unwinding across compiled/interp boundaries | **Low for us** (we use full AOT, no interpreter) — carried along, harmless, helps if interpreter mode is ever used. |
| `6ff6f7d04` | `7f043851e` | `pal_io.c` `SystemNative_Rename`: Horizon `rename()` returns `EEXIST` when target exists → POSIX overwrite for regular files via sibling temp + rename + unlink (restore on failure); `CopyFile` ignores `fchmod` `ENOSYS` | **High / correctness for saves**: `File.Move(overwrite)` / atomic save rotation and `File.Copy` on SD. |
| `1209e9536` | (our `0002`) | `mono-log-libnx.c`: numeric `strftime` specifiers (`%Y-%m-%d %H:%M:%S`) + epoch fallback, newlib lacks `%F/%T` | Low (log format only), included. |
| `e840c0eba` | terrabuilder `mono-coop-managed-allocator.patch` | `sgen-client-mono.h`: disable `MANAGED_ALLOCATOR_CAN_USE_CRITICAL_REGION` when `ENABLE_COOP_SUSPEND`; `mini-llvm.c`: `OP_MEMORY_BARRIER` in the alloc wrapper emits `dmb ishst` instead of a full fence | **High / correctness + perf**: our runtime is built with `GC_SUSPEND=coop`; terrabuilder refuses to build its Release runtime without it. |
| `4ccf7cb0d` | terrabuilder `mono-aot-alc-resolve.patch` | `aot-runtime.c` `load_image`: resolve references in `mono_assembly_get_alc(amodule->assembly)` with `requesting_assembly` set instead of the ambient ALC | **Medium / correctness**: AOT-only mode aborts when a module in a custom ALC (mods via `AssemblyLoadContext`) references assemblies only that ALC provides. |

Not included (deliberately): zxkzxx/mono-nx JIT RW/RX patches and 64 MB `jitCreate` pool — needed only for a Mono JIT
hybrid, not for full static AOT. `mono-nx/patches/runtime/0001` is superseded by `26cf05075`.

---

## 2. Release build (from source, our rebased fork)

Build image: `mono-nx-build:v9023` = `FROM stardewmapi-nx-toolchain:20260219-rel3` + `cpio gettext liblttng-ust-dev
libkrb5-dev liblldb-dev lldb libunwind-dev llvm clang clang-19 lld-19 libclang-dev` + `libclang.so` symlink + .NET SDK
9.0.121 at `/opt/dotnet9` (`…\sdk-release\scripts\Containerfile.monobuild`). Build container `mono-build-v9023`
(source copied with `docker cp` to `/build/runtime-source`, ICU from rel-3 at `/build/icu/libnx`; `NUGET_PACKAGES=/build/nuget-packages`).

Steps (scripts in `…\sdk-release\scripts\`, logs in `…\sdk-release\logs\` and `…\mono-nx-sdk-release\evidence\`):

1. `step1_build.sh` — `./build.sh -c Release --subset mono.runtime+mono.corelib+libs.native+libs.sfx --cross -a arm64 --os libnx`
   with `ROOTFS_DIR=/opt/devkitpro` → **5 min 57 s**, 0 warnings/errors.
2. `step2_build.sh` / `step2b_build.sh` — offsets + host LLVM cross-compiler:
   - `./build.sh -c Release -s mono.aotcross /p:MonoGenerateOffsetsOSGroups=libnx` (ROOTFS_DIR=devkitpro). This runs
     `llvm-init.proj` and restores the pinned **Mono LLVM packages `19.1.0-alpha.1.26505.5`** (Sdk 987 MB, Tools 168 MB)
     into `artifacts/obj/mono/{libnx.arm64.Release,linux.x64.Release}/llvm/x64/`; generated
     `artifacts/obj/mono/libnx.arm64.Release/cross/offsets-aarch64-none-elf.h`.
   - `ROOTFS_DIR= ./build.sh -c Release -s mono /p:AotHostArchitecture=x64 /p:AotHostOS=linux /p:MonoCrossAOTTargetOS=libnx
     /p:SkipMonoCrossJitConfigure=true /p:BuildMonoAOTCrossCompilerOnly=true /p:MonoAOTEnableLLVM=true /p:Compiler=clang-19`
     → **5 min 10 s**.
   - **Gotcha found and fixed:** the first attempt failed in CMake with `Unable to find toolchain executable. Name:
     'ar', Prefix: 'llvm-'` — with `Compiler=clang-19`, `configuretools.cmake` needs the unversioned `llvm-ar`, which
     comes from the Debian `llvm` package (14); `clang-19`/`lld-19`/`libclang-dev` alone do not provide it. Installing
     `llvm` fixed it (added to the build Containerfile and to mono-nx `Dockerfile`). `clang-19`, `lld-19`, `llvm` are
     all from bookworm/main (`1:19.1.7-3~deb12u1`, `1:14.0-55.7~deb12u1`).
   - Output dir `artifacts/bin/mono/linux.x64.Release/cross/linux-x64/libnx-arm64/` already contains
     `mono-aot-cross`, `mono-aot-cross.dbg`, `opt`, `llc`, `libc++.so.1`, `libc++abi.so.1` (driver copies them).
3. `gather_sdk.sh` from mono-nx `foundation-proto` @ `1592bdd` with `CONFIGURATION=Release`
   (`ICU_NX_INSTALL_DIR=/build/icu/libnx MONO_NX_ROOT=/build/runtime-source`) → `sdk_build-release/` (349 MB) and
   `mono-nx-sdk-linux-x64-release.zip` (119,094,436 B). The staged tree drops `mono-aot-cross.dbg`, chmods
   `mono-aot-cross/opt/llc` and asserts `LLVM: +yes` in `mono-aot-cross --version` (the assertion initially had a
   wrong grep pattern that printed a false warning; fixed in `1592bdd`).

### 2.1 Release vs Debug evidence (rel-3 SDK vs new SDK, measured inside the container)

`probe_release.py` / `probe_checked.sh` on the two `libmonosgen-2.0.a` archives (277 objects each):

| Property | rel-3 "Debug" | new **Release** | Delta |
| --- | --- | --- | --- |
| `DW_AT_producer` (largest obj) | `… -g -g -g -O2 -std=gnu11 …` | `… -g -g -O3 -O2 -std=gnu11 …` (`CMAKE_C_FLAGS_RELEASE` = `-O3 -DNDEBUG`, last `-O` wins) | Release flags |
| archive bytes | 49,575,808 | 50,498,224 | +1.9 % (debug info) |
| Σ `.text` (277 objs) | 2,384,388 | 2,358,712 | **−25,676 B (−1.08 %)** |
| Σ `.rodata` | 408,860 | 385,719 | −5.7 % |
| Σ ALLOC (`sh_flags & ALLOC`, incl. NOBITS) | 3,243,556 | 3,196,947 | −1.4 % |
| `checked_build_init` symbol | present | **absent** | `ENABLE_CHECKED_BUILD` dropped |
| `g_assert` strings | 136 | 133 | checked/assert hooks removed |

Managed outputs:

| Item | rel-3 Debug | new Release | Delta |
| --- | --- | --- | --- |
| framework DLLs (168) | 18,624,512 B | 15,199,744 B | **−3,424,768 B (−18.39 %)** |
| `System.Private.Xml.dll` / `/System.Text.Json.dll` / `/System.Text.RegularExpressions.dll` | 3,985,920 / 823,296 / 487,936 | 3,095,040 / 607,232 / 358,912 | −22.4 % / −26.2 % / −26.4 % |
| `System.Private.CoreLib.dll` | 5,572,096 (`ddcbdd24…`) | **4,788,224** (`5206f8c0…`) | −14.1 % (rel-3 shipped Debug-IL CoreLib; terrabuilder kept Debug CoreLib, we did not) |
| UTF-16 `assert` hits in `System.Private.Xml.dll` | 2 | 0 | asserts gone |
| `illink.dll` | 799,232 | 722,944 | −9.5 % |
| `libSystem.Native.a` / `libSystem.Globalization.Native.a` | 759 KB / 470 KB | 692,056 B / 624,842 B | Release |
| `libSystem.IO.Compression.Native.a` | 5.9 MB | 9,323,778 B | larger archive (v9.0.23 Brotli 1.1.1 + Release debug info); final hello ELF is still smaller |

LLVM cross-compiler: `mono-aot-cross --version` → `Mono JIT compiler version 9.0.23.0 (42.42.42.42424)`,
`Architecture: arm64`, `Interpreter: yes`, **`LLVM: yes(1900)`**, `Suspend: cooperative`, `GC: sgen (concurrent by default)`;
`opt`/`llc` → `LLVM version 19.1.0 Optimized build` (60,531,344 / 60,548,200 B; Windows host is x86-64 ELF, runs in
Debian 12 userland like rel-3's). Note the LLVM package version differs from terrabuilder's 9.0.3-era bundle
(`19.1.0-alpha.1.24575.1` → **`19.1.0-alpha.1.26505.5`**), from our v9.0.23 `eng/Versions.props`/NuGet restore.

---

## 3. SDK artifact: layout, hashes, checksums

Staged dir 349 MB / zip 119,094,436 B / 492 files. Layout is the rel-3 layout with `Release` in place of `Debug`:

```text
icu/libnx/{include,lib/libicu*.a,share/icu/77.1/icudt77l.dat}          (ICU 77.1 reused from rel-3: identical mono-nx icu build, same headers/libs/data; not rebuilt)
dotnet_runtime/artifacts/bin/mono/libnx.arm64.Release/{include/mono-2.0, System.Private.CoreLib.dll}
dotnet_runtime/artifacts/bin/runtime/net9.0-libnx-Release-arm64/*.dll  (168 DLLs, 15,199,744 B)
dotnet_runtime/artifacts/bin/Mono.Linker/Release/net9.0/               (illink.dll 722,944 B, Cecil, deps)
dotnet_runtime/artifacts/bin/mono/linux.x64.Release/cross/linux-x64/libnx-arm64/
      mono-aot-cross 16,662,280 B + opt 60,531,344 B + llc 60,548,200 B + libc++.so.1 1,401,400 B + libc++abi.so.1 305,288 B   (aot-compiler/, 137 MB)
dotnet_runtime/artifacts/bin/native/net9.0-libnx-Release-arm64/{libSystem.Native.a, libSystem.Globalization.Native.a, libSystem.IO.Compression.Native.a}
dotnet_runtime/artifacts/obj/mono/libnx.arm64.Release/out/lib/libmonosgen-2.0.a (50,498,224 B) + libmono-component-*-static.a, libmono-profiler-aot.a
dotnet_runtime/artifacts/obj/mono/libnx.arm64.Release/_deps/fetchzlibng-build/libz.a (1,235,300 B)
dotnet_runtime/src/mono/System.Private.CoreLib/src/ILLink/{ILLink.Descriptors.xml, ILLink.LinkAttributes.xml}
```

Key SHA-256s (full 492-file list in `mono-nx-sdk-linux-x64-release.files.sha256`):

| File | Bytes | SHA-256 |
| --- | ---: | --- |
| zip | 119,094,436 | `e195962ae57bb8e2f69b272b33805430e3a9b691d1f56948681d1ef60553ca26` |
| `mono-aot-cross` | 16,662,280 | `c38d837e89521095ca3e7d2214aa6ed199e73b93b03d70a8496c23568ccbc9ed` |
| `opt` | 60,531,344 | `5cf1da6bf33fb9a6a11754a89263876981c5dc7f581cfd53acdfa86a41335b86` |
| `llc` | 60,548,200 | `f1234f632a02e7a200e59be2853df512629054a54779ea55d23032efaa072e61` |
| `libc++.so.1` | 1,401,400 | `ab96bf49573d9615a984c677fbdd482d969ac9606f94184f0ba33f97f3340e2d` |
| `libc++abi.so.1` | 305,288 | `27ef88531f4380ad203938937c64f807954b663e77b38a38403314648e1d5939` |
| `libmonosgen-2.0.a` | 50,498,224 | `988f095a5205b03474c124aaa32b33c0e473f3e81918a1f7e5375e4baad69f77` |
| `System.Private.CoreLib.dll` | 4,788,224 | `5206f8c009850c0f274bbcf49ed2b94990bda092844a831d170d430409679101` |
| `System.Private.Xml.dll` | 3,095,040 | `e5d831fdb01150dc73ab423f1d760f63bafb572c2c1297982f04203d8e0e64e1` |
| `illink.dll` | 722,944 | `732f00a5c87b9a3daa06e03922af170483c1643f7f697a390d7e6aa9fce66726` |
| `libSystem.Native.a` | 692,056 | `6b4de9a7f615346a2f35d0042ab31d71a757c66f08d75502de8880bc34de7b0c` |

Every staged key file was re-hashed against the build-tree original (`match=yes` for all; `evidence\sdk_verify.log`).
No `Debug` configuration paths exist in the staged tree (only `System.Diagnostics.Debug.dll`).

---

## 4. Integration

> **Follow-up (implemented on branch `work/release-sdk-integration`):** the defaults and scripts below are now in
> the main pipeline — see **§9** for the exact files, defaults, usage and validation evidence. The original
> hand-over notes in §4.1–§4.2 are kept for history.

### 4.1 Toolchain image (prototype overlay)

`stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023` = rel-3 image with `/opt/mono-nx-sdk` replaced by the Release SDK
(see `…\sdk-release\toolchain-ctx\Dockerfile.release-sdk`, which verifies the zip SHA-256 and tests paths/exec bits).
Options for the coordinator:

- **Use the local image tag directly** (`STARDEWMAPI_NX_TOOLCHAIN_IMAGE=stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`),
  or rebuild it with the overlay Dockerfile and the zip in the build context;
- **Or fold into `scripts/docker/Containerfile.toolchain`**: bump `ARG MONO_NX_SDK_URL` / `MONO_NX_SDK_SHA256` to the
  hosted zip / `e195962a…` (once uploaded) and change the install block:
  ```dockerfile
  chmod +x "${MONO_NX_SDK}/dotnet_runtime/artifacts/bin/mono/linux.x64.Release/cross/linux-x64/libnx-arm64/"{mono-aot-cross,opt,llc}; \
  test -f "${MONO_NX_SDK}/dotnet_runtime/artifacts/bin/Mono.Linker/Release/net9.0/illink.dll"; \
  test -f "${MONO_NX_SDK}/dotnet_runtime/src/mono/System.Private.CoreLib/src/ILLink/ILLink.Descriptors.xml"; \
  ```
  and the `STARDEWMAPI_NX_TOOLCHAIN_IMAGE` ENV/LABEL. No new image dependencies: `opt`/`llc`/`libc++` are plain
  x86-64 ELF binaries run from the SDK dir; `mono-aot-cross` just needs `LD_LIBRARY_PATH=<aot-compiler dir>` for
  `libc++.so.1`/`libc++abi.so.1` when invoked with `--llvm`.

### 4.2 Pipeline scripts (minimal changes; coordinator owns these files — not modified here)

1. `scripts/common.sh:23-24` — if the zip is hosted: new `STARDEWMAPI_NX_MONO_NX_SDK_URL_DEFAULT` / `…SHA256_DEFAULT`
   (for a local image layer only the SHA-256 checks in the Containerfile need to match).
2. `src/native/Makefile:95-99` — **required** (it is the only place that reads the runtime paths for the link):
   ```make
   MONO_NX_CONFIG ?= Release
   MONO_INC_DIR := $(MONO_NX_ROOT)/artifacts/bin/mono/libnx.arm64.$(MONO_NX_CONFIG)/include/mono-2.0
   NATIVE_LIB_DIR := $(MONO_NX_ROOT)/artifacts/bin/native/net9.0-libnx-$(MONO_NX_CONFIG)-arm64
   MONO_LIB_DIR := $(MONO_NX_ROOT)/artifacts/obj/mono/libnx.arm64.$(MONO_NX_CONFIG)/out/lib
   ZLIB_LIB := $(MONO_NX_ROOT)/artifacts/obj/mono/libnx.arm64.$(MONO_NX_CONFIG)/_deps/fetchzlibng-build/libz.a
   ```
   (Same path names, only `Debug` → `$(MONO_NX_CONFIG)`. `stage_link.sh` passes `MONO_NX_SDK`/`MONO_NX_ROOT` only.)
3. `scripts/stage_aot.sh:659-663` — works **unchanged** today thanks to the find fallbacks (verified end-to-end in
   §5.2); for explicitness and to avoid alphabetic-first ambiguity if a mixed tree ever exists, replace the literal
   `Debug` with `${MONO_NX_CONFIG:-Release}`:
   `Mono.Linker/$C/net9.0/illink.dll`, `mono/libnx.arm64.$C`, `runtime/net9.0-libnx-$C-arm64`,
   `mono/linux.x64.$C/cross/linux-x64/libnx-arm64/mono-aot-cross`.
   LLVM (`--llvm`, other agent): `aot-compiler` is the same `…/libnx-arm64/` dir (`mono-aot-cross` + `opt` + `llc` +
   `libc++*.so`); pass `llvm-path=<dir>/`, per-module `llvm-outfile=`/`temp-path=`, `LD_LIBRARY_PATH=<dir>`.
4. Demo scripts `native/hello/build.sh`, `native/xml-probe/build.sh` also hardcode `.Debug` (not product scripts).
   `native/hello` was validated with a `Release`-path copy (`…\sdk-release\hello-src\build_release.sh`).
5. `THIRD_PARTY_NOTICES.md`: the image/SDK now ships LLVM 19.1 tools (`opt`, `llc`, `libc++.so.1`, `libc++abi.so.1`,
   Apache-2.0 WITH LLVM-exception; from Microsoft's `runtime.linux-x64.Microsoft.NETCore.Runtime.Mono.LLVM.{Sdk,Tools}`
   19.1.0-alpha.1.26505.5 NuGet packages) and our own dotnet_runtime build (MIT). Add the LLVM notice + fork commit
   pin (`4ccf7cb0d`).

---

## 5. Validation

### 5.1 Hello-world AOT + link + NeXium boot (Release SDK vs rel-3 SDK, same sources/flags)

Built from a fresh extraction of the zip into `/opt/mono-nx-sdk` in a clean container (`mono-sdk-validate`, no other
preinstalled SDK) with `native/hello/build.sh` logic and the `Release` path segments
(`…\sdk-release\hello-src\build_release.sh`); baseline = the same hello sources built on rel-3
(`stardewmapi-nx-toolchain:20260219-rel3`, log `evidence\hello_rel3.log`). Flags unchanged:
`--aot=full,static,direct-icalls,direct-pinvoke`.

| Metric | rel-3 Debug | new Release | Delta |
| --- | ---: | ---: | ---: |
| trimmed DLLs (7) | 2,292,224 B | 1,849,344 B | −19.3 % |
| trimmed `System.Private.CoreLib.dll` | 2,136,576 | 1,706,496 | −20.1 % |
| AOT objects total | 48,261,496 | 38,109,496 | **−21.0 %** |
| AOT `System.Private.CoreLib.dll.o` | 31,813,256 | 29,515,688 | −7.2 % |
| AOT `hello.dll.o` (1241 methods compiled) | 3,584,240 | 1,671,400 | −53.4 % (Release BCL changes reachable set) |
| ELF `.text` | 16,911,488 (`0x1020c80`) | 14,664,768 (`0xdfc040`) | **−2,246,720 B (−13.3 %)** |
| ELF `.rodata` | `0x903df0` (9,453,552) | `0x5e1ef0` (6,168,304) | −3,285,248 B (−34.8 %) |
| ELF bytes | 87,490,000 | 80,472,120 | −8.0 % |
| **NRO bytes** | **61,465,060** | **55,476,196** | **−5,988,864 B (−9.74 %)** |

NeXium boot of `hello-release.nro` (`evidence\nexium-hello-release-v9023.log`; SD log `hello-release-log-sdmc.txt`):

```text
NRO: magic=0x304f524e … size=21712896 … romfs (33746860 bytes) …
OutputDebugString: libnx heap: 0x400000000-0x430000000 (768 MB)
OutputDebugString: mono heap: 0x430000000-0x460000000 (768 MB)
OutputDebugString: ICU initialized successfully. Default converter: UTF-8
OutputDebugString: hello-aot: registering AOT modules / mono_jit_init / Loading assembly /hello.dll / mono_jit_exec
Hello from StardewMAPI-nx Mono AOT!
HELLO_AOT_NX_MARKER
Are we on switch? True
Runtime: 9.0.23
Sum of squares 1..10 = 385
hello-aot: managed Main returned
Terminating application
mono_nx_jit_force_dispose enter / finished
```

Result: **PASS** (no crash, no `svcBreak`, no missing symbol/MVID error, all managed output correct, runtime version
9.0.23). Note on exit: with the in-repo `aot_config.ini` (`exit_process_on_end = true`) the app leaves via the libnx
applet-exit path, which NeXium 0.1.0 acknowledges but never finishes (`_appletInfiniteSleepLoop`); the emulator then
shows a no-SVC watchdog spin after `mono_nx_jit_force_dispose finished`. **The rel-3 baseline NRO run on this machine
behaves identically** (`evidence\nexium-hello-rel3-baseline.log`), so this is NeXium's known applet-exit limitation
(see the comment in `native/hello/aot_config.ini`), not a Release-SDK regression. Hardware boot was not run here.

### 5.2 Our `stage_aot.sh` against the Release SDK (pipeline integration proof)

Inside the rebuilt toolchain image `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023` (repo scripts mounted read-only,
unmodified main @ `f9564b4`), input = the SDK's own `System.Collections.dll`:

```sh
docker run --rm --platform linux/amd64 \
  -v "C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx:/repo:ro" -v "<wd-smoke>:/workdir" \
  -e STARDEWMAPI_NX_WORKDIR=/workdir stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023 \
  /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir --assemblies-dir /workdir/in \
  --assemblies System.Collections.dll --aot-dir /workdir/build/aot
```

rc=0 (`evidence\stage_aot_smoke.log`): the script's find fallbacks located `Mono.Linker/Release/net9.0/illink.dll`,
`mono/libnx.arm64.Release`, `runtime/net9.0-libnx-Release-arm64`, `linux.x64.Release/.../mono-aot-cross`; ILLink produced
5 DLLs (12.6 s); the automatic BCL `System.Private.Xml.dll` patch applied to the **Release** DLL and was restored after
(`e5d831fd… -> 4f248310…`); AOT compiled 31,343/31,769 methods in 46.7 s; objects 60,088,944 B, `.text` 17,467,680 B;
RomFS 5/5 SHA-256 + MVID matched; `aot-manifest.json` and `mono_aot_modules.h` written; ICU staged (31,895,376 B).
`stage_link.sh`/`src/native/Makefile` were not run against the Release tree (the Makefile `Release` change in §4.2 is
required); the hello link in §5.1 used the same libraries and link order as the Makefile.

### 5.3 Representative module AOT with the new LLVM compiler

Trimmed 81-module set from `llvm-aot-research\trimmed` (BCL-patched `System.Private.Xml.dll`), same effective
`--aot=` flags as `stage_aot.sh` (`full,static,direct-icalls,direct-pinvoke` + 7 trampoline pools). Wall times include
the 20-core container under load from other builds, treat as ±.

| Module | Compiler | `.text` main + LLVM sidecar | `.text` total | vs rel-3 | Wall |
| --- | --- | --- | ---: | ---: | ---: |
| `System.Private.Xml.dll` (14,905 methods) | rel-3 Debug (non-LLVM) | 5,853,488 | 5,853,488 | — | 4.1 s |
| | new Release (non-LLVM, same trimmed input) | 5,853,488 | 5,853,488 | 0 % (same IL in → same code; host compiler 3.2 s) | 3.2 s |
| | new Release **LLVM** (`--llvm`) | 337,448 + 4,383,132 | **4,720,580** | **−19.4 %** | 2 m 45.5 s |
| `ContentReaders.dll` (3,739 methods) | rel-3 Debug (non-LLVM) | 1,478,448 | 1,478,448 | — | 1.3 s |
| | new Release (non-LLVM) | 1,478,448 | 1,478,448 | 0 % | 0.8 s |
| | new Release **LLVM** (`--llvm`) | 55,352 + 1,080,752 | **1,136,104** | **−23.2 %** | 26.6 s |

Both LLVM compiles exited 0 with `Executing opt: …/opt -f -disable-tail-calls -passes="default<O2>,place-safepoints"
-spp-all-backedges` and `Executing llc: …/llc -enable-implicit-null-checks -disable-fault-maps -march=aarch64 …
-enable-mono-eh-frame -mono-eh-frame-symbol=mono_aot_<Name>_eh_frame -disable-tail-calls -relocation-model=static
-filetype=obj` (`evidence\trial_rel3.log`, `evidence\trial_release.log`). Sizes match `mono-llvm-aot.md` §4.1 to the
byte (same LLVM pass pipeline), so the new LLVM compiler in the Release SDK reproduces the measured
`−19…−23 % .text` numbers. (The Release BCL's own benefit is what §5.1/§5.2 show: trimmed+AOT'd against the Release
BCL gives −19…−21 % bytes; compiling a pre-trimmed Debug-BCL assembly is identical IL, hence identical code.)
Non-LLVM Release output object bytes differ by 8 B only due to build-id timestamps.

---

## 6. Remaining risks / not verified

- **Real Switch hardware not run.** NeXium boot passes; the hardware-only paths are the applet-exit (`exit_process_on_end=true`),
  POSIX rename overwrite on the SD filesystem (fix now included), TLS destructor at thread exit, and OpenGL/heap
  behaviour. Run the 81-module AOT/NRO build + hardware smoke before shipping.
- **LLVM link/boot not exercised here** (owned by `work/llvm-aot`): the LLVM compiler exists only in the SDK and was
  used to produce sidecar objects for two modules (§5.3); linking LLVM objects (`mono_llvm_rodata` block, extended ELF
  section numbering) and booting are the other agent's prototype. The LLVM package version in v9.0.23
  (`19.1.0-alpha.1.26505.5`) differs from terrabuilder's 9.0.3 bundle (`.24575.1`); the emitted code sizes match, but
  sidecar-level link/boot must be confirmed against this compiler.
- **Runtime fixes/BCL changes are correctness + modest perf, not free FPS.** Native `.text` only −1.08 %; Release BCL
  −18.4 % bytes and −13 % ELF `.text` on hello; the save/load bottleneck (native reflection metadata search) is
  unchanged by Release/LLVM. The coop managed-allocator fix changes allocation-barrier code; benchmark GC/alloc-heavy
  scenes on hardware. terrabuilder built this combination and reported it hardware-validated for Terraria/tModLoader,
  but not for Stardew/SMAPI specifically.
- **Managed API surface**: servicing-only rebase (net9.0, no API churn); CoreLib is now Release IL and 14 % smaller —
  trims to fewer methods (observed 0/0 `System.Runtime`, hello method set changed); our `stage_aot` BCL patch applied to
  the Release `System.Private.Xml.dll` cleanly (hash `4f248310…`) and manifest MVID checks passed for the smoke set,
  but the full 81-module trimmed set and the XML save/load crash regression tests must be re-run against the Release BCL.
- **.NET 9 is EOL** (2026-11-10); v9.0.23 is the final servicing release. This SDK is the final .NET 9 stopgap; the
  .NET 10 LTS rebase (18 trivial conflict files, per deep dive) remains the next platform step.
- **Build-env gotchas** (documented in §2): needs .NET SDK 9.0.121 (new `global.json`), `llvm` package for `llvm-ar`,
  `clang-19`/`lld-19`, ~2 GB LLVM NuGet packages, ~5 GB build artifacts (we used ~10 GB in a throwaway container).
- **ICU not rebuilt**: reused rel-3 ICU 77.1 artifacts (same `icu/build_icu.sh` output); the `icu/build_icu.sh`
  `-with-cross-build=` typo and the 31.9 MB `icudt77l.dat` size remain as in rel-3.
- **Provenance**: LLVM tools come from Microsoft's pinned NuGet packages; the SDK is built from our own pinned fork
  commit + patches. Add LLVM + dotnet_runtime notices to `THIRD_PARTY_NOTICES.md` when shipping; the terrabuilder-nx
  binaries were not used in the artifact.

---

## 7. Recommendation

Switch `stardewmapi-nx-toolchain` to `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023` (or rebuild the rel-3 image with
the overlay Dockerfile and the Release zip). It is a drop-in for `stage_aot.sh` as verified, needs the one-line
`MONO_NX_CONFIG` change in `src/native/Makefile` for `stage_link.sh`, brings **LLVM AOT** into the same SDK with no
separate toolchain component, removes the Debug BCL/checked-build overhead, and includes the save/load-adjacent
runtime fixes (`rename` overwrite, `fchmod ENOSYS`) and the v9.0.23 security/BCL servicing. Keep rel-3 tagged for
rollback; gate the production switch on the 81-module build + one hardware run.

## 8. Reproduce

- Rebase: `git -C …\Nintendo\dotnet_runtime-v9023 log --oneline v9.0.23..libnx-v9.0.23`; verification
  `python …\sdk-release\scripts\verify_rebase.py` (expects the clone path).
- Build: `docker run -d --name mono-build-v9023 mono-nx-build:v9023 sleep infinity`; copy source/ICU; run
  `/scripts/step1_build.sh`, `/scripts/step2_build.sh` (then `/scripts/step2b_build.sh` after installing `llvm`),
  `/scripts/probe_release.py`, `/scripts/verify_sdk.sh`, `gather_sdk.sh` (from mono-nx `foundation-proto` @ `1592bdd`).
- Validate: `boot.ps1 -Nro <hello-release.nro> -Tag release-v9023`; `stage_aot.sh` command in §5.2;
  `/work/trial_mod.sh` with `MODE=rel3|release|release-llvm` and `MOD=<dll>`.
- Scratch scripts/logs: `C:\Users\DreadLord\AppData\Local\Temp\opencode\sdk-release\{scripts,logs,out,hello-src,toolchain-ctx,integration}`.

---

## 9. Integration into the main pipeline (follow-up, branch `work/release-sdk-integration`)

The Release SDK is now the **default** of the stage scripts, the native launcher Makefile and the CLI/GUI; the
legacy rel-3 Debug SDK stays supported by auto-detection.

### 9.1 What changed (files)

| File | Change |
| --- | --- |
| `scripts/common.sh` | `STARDEWMAPI_NX_TOOLCHAIN_IMAGE_DEFAULT` → `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`; new `STARDEWMAPI_NX_TOOLCHAIN_BASE_IMAGE_DEFAULT` (`…:20260219-rel3`); `STARDEWMAPI_NX_MONO_NX_SDK_URL_DEFAULT` → `https://github.com/DreadLord025/mono-nx/releases/download/sdk-release-v9023/mono-nx-sdk-linux-x64-release.zip`, `…_SHA256_DEFAULT` → `e195962a…`, `…_ZIP_DEFAULT`; new helper `mono_nx_sdk_config_for <sdk>`: `MONO_NX_CONFIG=Release|Debug` override, else `Release` when the SDK has `runtime/net9.0-libnx-Release-arm64` + `mono/libnx.arm64.Release`, else `Debug` (`auto`/unset = detect) |
| `scripts/stage_aot.sh` | SDK component paths resolve `$SDK_CONFIG` (Release by default, Debug for rel-3) with the old `find` fallbacks kept; `--llvm` prefers the **LLVM compiler bundled in the SDK** next to `mono-aot-cross` (opt/llc/libc++.so.1/libc++abi.so.1), then `<workdir>/toolchain/llvm-aot-compiler`, then `/opt/llvm-aot-compiler` (legacy rel-3 flow via `fetch_llvm_aot.sh`); explicit `--llvm-aot-dir`/`AOT_LLVM_DIR`/`LLVM_AOT_DIR` still win; logs `mono-nx SDK: <dir> (Release\|Debug configuration)` and `LLVM AOT: enabled (… [bundled in SDK] …)`; missing-toolchain hints now point at `scripts/docker/build_release_sdk_image.sh` and the published Release zip; usage/header updated (`MONO_NX_CONFIG`) |
| `scripts/stage_link.sh` | Resolves `SDK_CONFIG` via `mono_nx_sdk_config_for`, passes `MONO_NX_CONFIG=$SDK_CONFIG` to the Makefile, logs `mono-nx SDK: <dir> (<cfg> configuration)`, records `"sdkConfig": "Release"` in `link-manifest.json`; usage/header/hints updated |
| `src/native/Makefile` | `MONO_NX_CONFIG ?= auto` → `MONO_NX_SDK_CONFIG` (`Release` when `…/obj/mono/libnx.arm64.Release/out/lib/libmonosgen-2.0.a` exists, else `Debug`); `MONO_INC_DIR`, `NATIVE_LIB_DIR`, `MONO_LIB_DIR`, `ZLIB_LIB` use `$(MONO_NX_SDK_CONFIG)`; explicit `MONO_NX_CONFIG=Release\|Debug` from `stage_link.sh`/caller overrides |
| `scripts/docker/Containerfile.release-sdk` (new) | `ARG BASE_IMAGE=stardewmapi-nx-toolchain:20260219-rel3` → `FROM ${BASE_IMAGE}`; `COPY mono-nx-sdk-linux-x64-release.zip`; verifies SHA-256 (`e195962a…`), replaces `/opt/mono-nx-sdk`, chmods `mono-aot-cross/opt/llc`, tests the Release layout, sets `ENV STARDEWMAPI_NX_TOOLCHAIN_IMAGE=stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023` + labels |
| `scripts/docker/build_release_sdk_image.sh` (new) | One-command builder: resolves the SDK zip (`--sdk-zip` → `MONO_NX_SDK_RELEASE_ZIP` → `<repo>/../mono-nx-sdk-release/<zip>` → download `--sdk-url`/`STARDEWMAPI_NX_MONO_NX_SDK_URL`/pinned URL into `~/.cache/stardewmapi-nx/downloads`), verifies SHA-256 (`--sha256`/`STARDEWMAPI_NX_MONO_NX_SDK_SHA256`), builds the base image when missing, skips if the target image exists (`--force` rebuilds), runs `docker build -f Containerfile.release-sdk` with the zip's directory as context, then verifies the image (`mono-aot-cross --version` → `9.0.23.0` + `LLVM: yes`, Release files present). `--image`, `--base-image`, `--download-dir`, `--no-build-base`, `--dry-run`, `-h` |
| `scripts/docker/Containerfile.toolchain` | Header note: this is the **base** (legacy rel-3 Debug SDK) layer that `Containerfile.release-sdk` derives from; behaviour unchanged |
| `src/StardewMAPI.Nx.Cli/BuildOrchestrator.cs`, `src/StardewMAPI.Nx.Gui.Core/GuiSettings.cs` | `DefaultDockerImage` → `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023` (CLI `--docker-image`, GUI settings defaults and `doctor` use it) |
| `src/StardewMAPI.Nx.Cli/DoctorCommand.cs`, `HelpText.cs` | toolchain image list/help text → new tag; rebuild hint → `bash scripts/docker/build_release_sdk_image.sh` |
| `native/hello/build.sh`, `native/xml-probe/build.sh`, `native/mgruntime/smoke/build_smoke.sh` | `MONO_NX_CONFIG` auto-detect (Release/Debug) for all SDK paths; image default → new tag (`mgruntime`/`monogame-compat` builder wrappers: image default → new tag) |
| `scripts/stage_nsp.sh`, `scripts/build_hacbrewpack.sh`, `scripts/fetch_llvm_aot.sh` | comments/usage updated: new default tag; `fetch_llvm_aot.sh` documented as legacy rel-3 only (Release SDK bundles the LLVM compiler) |
| `tests/native/aot_dedup_check.sh` | default image → new tag; LLVM checks (`--llvm --dry-run`, `--llvm --aot-dedup`) now run automatically when the image's SDK bundles the LLVM compiler (`[bundled in SDK]`), `/llvm` mount still supported for the legacy image |
| `scripts/README.md`, `THIRD_PARTY_NOTICES.md`, this document | defaults/usage/pins updated; LLVM 19.1 notice + fork pins + SDK provenance added (upstream `v9.0.23`, terrabuilder-nx runtime-fix commits, `DreadLord025/mono-nx` `foundation-proto` @ `1592bdd`, NuGet LLVM `19.1.0-alpha.1.26505.5`, ICU) |

Root `README*.md` and `native/*/README.md` were not touched (README docs agent / out of scope); they still mention
the old rel-3 image tag in historical examples.

### 9.2 Usage

```sh
# Image (once, or after changing the SDK zip):
bash scripts/docker/build_release_sdk_image.sh            # downloads the pinned zip if no local copy;
                                                          # --sdk-zip PATH for an offline copy, --force to rebuild
# SDK opt-out / override:
MONO_NX_SDK=/path/to/extracted/sdk  bash scripts/stage_aot.sh ...   # Release or Debug (rel-3) auto-detected
MONO_NX_CONFIG=Debug                bash scripts/stage_aot.sh ...   # force the legacy layout

# AOT / link in the default image (unchanged invocations):
docker run --rm --platform linux/amd64 -v "$PWD:/repo:ro" -v "$WORKDIR:/workdir" \
  -e STARDEWMAPI_NX_WORKDIR=/workdir stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023 \
  /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir [--llvm] [--aot-dedup]
# LLVM is now zero-setup: `--llvm` uses /opt/mono-nx-sdk/.../linux.x64.Release/cross/linux-x64/libnx-arm64
# (mono-aot-cross + opt + llc + libc++*.so); no fetch_llvm_aot.sh needed.
```

### 9.3 Validation (all in the new image, no full game build)

- **`tests/native/aot_dedup_check.sh`** (fixture hello.dll + DedupLib.dll, 11 trimmed DLLs), default image →
  **PASS** (`…\sdk-release\integration\aot-check.log`):
  - std/nodebug `.text` 18,059,072 B, `.rodata` 4,466,624 B; debug flags `.text` 18,059,072 B, `.rodata` 6,568,264 B (−32 % rodata with nodebug); dedup+nodebug `.text` **15,102,544 B**;
  - `LLVM AOT compiler: SDK-bundled /opt/mono-nx-sdk/…/linux.x64.Release/cross/linux-x64/libnx-arm64`; `--llvm --dry-run` **PASS**;
  - `--llvm --aot-dedup`: `.text` **13,640,352 B** (main 8,324,664 + LLVM 5,315,688), 12 main + 12 sidecars incl. `aot-instances.dll[-llvm].o` **PASS**.
- **`stage_aot.sh --dry-run` combos** in the new image (fixture inputs, `--no-bcl-patch`): std, `--llvm`, `--aot-dedup`, `--llvm --aot-dedup` all rc=0; every log shows `mono-nx SDK: /opt/mono-nx-sdk (Release configuration)`, Release CoreLib/framework paths, and for LLVM `LLVM AOT: enabled (compiler=…/linux.x64.Release/cross/linux-x64/libnx-arm64/mono-aot-cross [bundled in SDK]; Mono JIT compiler version 9.0.23.0 …)` (`…\integration\dry-combos.log`).
- **stage_link + NeXium** for the same fixture workdirs (new image, `src/native` Makefile with `MONO_NX_CONFIG=Release`; logs `…\integration\link-fixtures.log`): all three link rc=0, `link-manifest.json` has `"sdkConfig": "Release"`:

  | Combo | AOT objects | NRO bytes | ELF bytes | NeXium managed output | Exit |
  | --- | ---: | ---: | ---: | --- | --- |
  | std (nodebug) | 11 | 62,414,236 | 78,415,848 | `joined=1=one\|2=two stack=InvalidOperationException:boom\|… DEDUP_HELLO_OK checksum=5410` | clean (`svcExitProcess`, `Emulation complete`) |
  | `--aot-dedup` | 12 (incl. `aot-instances.dll.o`) | 58,273,180 | 73,882,152 | identical | clean |
  | `--llvm --aot-dedup` | 12 main + 12 LLVM sidecars | 56,343,964 | 75,107,816 | identical | clean |

  Boot logs: `…\integration\nexium\boot\{nexium,launcher}-work-{base,dedup,both}.log`.
- **`native/hello/build.sh`** in the new image (Release auto-detected, unchanged flags): rc=0, 7 trimmed DLLs, `out/hello.nro` **55,476,228 B**; NeXium boot prints `HELLO_AOT_NX_MARKER`, `Are we on switch? True`, **`Runtime: 9.0.23`**, `Sum of squares 1..10 = 385`, `managed Main returned`, `Terminating application` (`…\integration\hello-build.log`, `…\integration\nexium\boot\hello-pipeline-*.log`; the post-exit NeXium spin is the known `exit_process_on_end=true` applet-exit behaviour also seen on rel-3).
- **Legacy rel-3 Debug image** with the updated scripts: std and `--aot-dedup` dry-runs rc=0 and logs `Debug configuration` + Debug paths; `--llvm` without a component exits 3 with the explanatory hint (the Release SDK bundles the compiler) — backward compatible.
- **.NET**: `dotnet build StardewMAPI-nx.sln -c Release` → **0 warnings, 0 errors** (worktree with `external/Switch-Smapi` submodule initialized); `tests\StardewMAPI.Nx.Cli.Tests` **117/117 passed**; `tests\StardewMAPI.Nx.Gui.Core.Tests` **180/180 passed** (`…\integration\solution-build.log`, `test-*.log`).
- **Image build script**: `scripts/docker/build_release_sdk_image.sh --force` (no local zip) downloaded the published release asset `…/DreadLord025/mono-nx/releases/download/sdk-release-v9023/mono-nx-sdk-linux-x64-release.zip`, verified SHA-256 `e195962a…`, built and verified the image: `Mono JIT compiler version 9.0.23.0`, `LLVM: yes(1900)`, `Release SDK layout OK` → rc=0 (`…\integration\image-build-download.log`). Current image ID `sha256:a43069148cb9d91c7c53b188accc757915368ec8067f47f9c2c72a9fd203160f` (5.56 GB).

### 9.4 Remaining risks / follow-ups

- **Full 81-module Release/LLVM/dedup build + hardware run still pending** (coordinator): only the fixture and
  hello NROs were built here. Expect changes vs rel-3 in trimmed sets/method counts (Release CoreLib trims
  differently), in the BCL-patched `System.Private.Xml.dll` path (patch applied/restored cleanly on the Release DLL
  in the earlier smoke) and in mod-build extras; measure `.text`/CALL26/NRO and run one hardware pass.
- **Release ILLink**: stage_aot still passes `--disable-opt ipconstprop` on extra/mod runs (a workaround for the
  Debug ILLink 9.0.0 assert); harmless with the Release ILLink but worth re-evaluating during the full mods build.
- **Layout detection** relies on `artifacts/bin/runtime/net9.0-libnx-Release-arm64` + `mono/libnx.arm64.Release`
  (common.sh), `obj/mono/libnx.arm64.Release/out/lib/libmonosgen-2.0.a` (Makefile `auto`) and `$MONO_NX_CONFIG` to
  force Debug; a mixed SDK tree containing both configs defaults to Release.
- **Root READMEs / native READMEs** still show the rel-3 tag in examples (docs agent); `docs/research/*` historical
  logs also keep the old tag.
- **`native/hello` with `--llvm`** is not added to its build.sh (LLVM is covered through `stage_aot.sh`/`stage_link.sh`
  fixtures); `native/mgruntime` cached artifacts were not rebuilt against the Release SDK (the image change only
  affects freshly built native libs; the smoke path auto-detects the config).
- **SDK zip hosting** depends on the `DreadLord025/mono-nx` `sdk-release-v9023` release staying available (URL is
  configurable via `STARDEWMAPI_NX_MONO_NX_SDK_URL` / `--sdk-url`; SHA-256 is pinned in `common.sh` and the Containerfile;
  the former `…\Nintendo\mono-nx-sdk-release\` local folder was removed after publishing, scratch copies remain in
  `…\Temp\opencode\sdk-release\out\` and the Docker image).
- Image ID changes on rebuild (timestamps in layers); the tag is the stable reference. The base rel-3 image
  (`stardewmapi-nx-toolchain:20260219-rel3`, 4.83 GB) must exist or be buildable from `scripts/docker/Containerfile.toolchain`
  when the Release image is rebuilt (the script builds it automatically if missing and Docker has network access).
