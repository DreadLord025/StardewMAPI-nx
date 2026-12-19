# mono-nx and terrabuilder-nx — research report

**Date:** 2026-12-19
**Scope:** Building .NET applications/games as Nintendo Switch homebrew NROs with mono-nx
(Mono static AOT, optional LLVM AOT, interpreter) and reusing terrabuilder-nx's build-pipeline
patterns for a C# builder (StardewMAPI-nx).

## Sources examined

All repositories were cloned shallow into
`C:\Users\DreadLord\AppData\Local\Temp\opencode\mono-nx-research\` on 2026-12-19.

| Local clone | Upstream | Revision inspected | Notes |
| --- | --- | --- | --- |
| `exelix11-mono-nx` | <https://github.com/exelix11/mono-nx> | `master` @ `285b277de16711344126cd90c2a21cfbd0d5d714` (2026-09-13, "Update README.md") | Original port; MIT |
| `johnuzoka-mono-nx` | <https://github.com/JohnUzoka/mono-nx> | branch `fna-support` @ `8be547c1038d9d8994d7f6092e241c2279d3b655` (2026-09-16, "Stub additional Win32 libraries for legacy Terraria UI") | Fork of exelix11's repo; `fna-support` is `master` + 1 commit, 186 added lines in `native/shared/dl_shim.c` and new `native/shared/dl_shim_stubs.c` (SDL3 / FNA3D / FAudio / SteamAPI / kernel32 / user32 / shell32 / nfd stubs). MIT |
| `johnuzoka-terrabuilder-nx` | <https://github.com/JohnUzoka/terrabuilder-nx> | `main` @ `2ecd862560b69cb66b119f8130e0f0d4192ec85b` (2026-11-05, merge of PR #11) | CLI + scripts + docs + `toolchain.lock.json`; **no LICENSE file** (see §7) |

Release metadata was read from the GitHub REST API (`/repos/<owner>/<repo>/releases`) on 2026-12-19;
asset digests below are GitHub-provided `sha256:` digests and cross-check with the pins in the repos.

> Convention in this report: paths written as `mono-nx:path` are relative to the exelix11 mono-nx
> repository; `mono-nx-fork:path` to JohnUzoka/mono-nx; `terrabuilder:path` to terrabuilder-nx.
> Everything is from source inspection unless marked **[inference]** or **[unverified]**.

---

## 0. Executive summary (what matters for StardewMAPI-nx)

1. **Two viable ways to produce a Switch NRO from .NET assemblies exist in these repos:**
   - **exelix11 mono-nx AOT demo** (`mono-nx:native/aot/`): `dotnet build` → `illink` trim → `mono-aot-cross`
     per DLL with `--aot=full,static,direct-icalls,direct-pinvoke,...` → generated `mono_symbols.h`
     registering each `mono_aot_module_*_info` → link with Mono + ICU static libs → `elf2nro`.
     Runtime mode `MONO_AOT_MODE_FULL`. Framework DLLs come from the SDK and are trimmed with the app.
   - **terrabuilder-nx pipeline** (`terrabuilder:scripts/compile_terraria_aot.py`, `scripts/native/link_nro.py`):
     staged game/DLL set → per-assembly `mono-aot-cross --aot=full,interp,static,...` (optionally `--llvm`)
     → `mono_aot_modules.h` → `main.c` compiled against it → link with prebuilt Release Mono runtime,
     prebuilt **framework AOT** objects (CoreLib + Regex + Concurrent), ICU, portlibs → `elf2nro`.
     Runtime mode `MONO_AOT_MODE_INTERP` = AOT + interpreter fallback, **no JIT**.
2. **Everything renderer-agnostic can be lifted from terrabuilder's prebuilt toolchain**
   (`sdk`, `runtime`, `aot-compiler`, `framework-aot`, `dotnet`, `cecil`, `facades`, `mono-nx-native`,
   `notices`). Its `mesa` and `native-deps` components are OpenGL/FNA3D/FAudio specific and do **not**
   cover Vulkan/NVK or MonoGame DesktopVK; those must be built separately.
3. **Pinned prerequisites (exact):**
   - Build image: `docker.io/devkitpro/devkita64:20260219` digest
     `sha256:1fc388c3a0d34bd2045a6dadcb1020e069d5f876a187fd705de14b4440c00282`.
   - exelix11 mono-nx SDK (also terrabuilder's `sdk` component):
     `https://github.com/exelix11/mono-nx/releases/download/rel-3/mono-nx-sdk-linux-x64.zip`
     71,924,144 bytes, SHA-256 `3248d136503e50af337b0ba373771d471fb48a85bf777b5010e570f47de2c098`.
   - terrabuilder prebuilt toolchain:
     `https://github.com/JohnUzoka/terrabuilder-nx/releases/download/toolchain-2026-11-01/terrabuilder-toolchain-2026-11-01.tar.xz`
     287,313,340 bytes (274 MiB), SHA-256 `952ef74b0e346e635c10bf58dde64ab66235eeb78ce1dc670d06dfc749802a87`.
   - Mono runtime source: `JohnUzoka/dotnet_runtime` branch `terrabuilder-nx` @ `7f043851e69466ca756ace3ab4299d372cda8063`
     + 2 patches; or exelix11/dotnet_runtime branch `libnx` if rebuilding from scratch.
4. **No JIT, ever.** Horizon homebrew has W^X and the libnx JIT API maps RW and RX at different addresses;
   Mono's JIT is not supported (only its code manager was bent enough to emit P/Invoke trampolines for the
   interpreter). Dynamic code (Reflection.Emit, dynamic delegates, runtime Harmony generation) must be
   eliminated offline (IL rewrite) or routed to the interpreter — and even the interpreter is not proven
   to handle everything here.
5. **AOT constraints to design around:** every AOT assembly needs its original DLL on disk (ROMFS) for
   metadata; AOT objects bind to the exact MVID of the DLL they were compiled from; ARM64 AOT method
   tables are `BL` instructions with ±128 MiB reach, so the linker script moves method tables next to
   `.text` and large module sets need LLVM/trimming/fewer AOT modules; CoreLib's AOT image holds the
   global trampoline pools and its prebuilt pool sizes can be exceeded ("Ran out of trampolines").
6. **terrabuilder-nx is the blueprint for our C# builder** (stage keys/stamps, content-addressed caching,
   `.pending` atomic outputs, `.heavy.lock` serialization, toolchain manifest/verify/pack/bundle, container
   mount aliases, C# tool-cache builds via `dotnet msbuild -restore`, offline Cecil patchers that verify
   method shapes, hook scan → IL lowering before AOT, MVID validation before link, ELF/NRO self-checks).
   **But terrabuilder-nx publishes no license** — reuse architecture/ideas, do not copy its files into our
   MIT repo without permission.

---

## 1. Source repositories and pinned revisions

| Role | Repo / branch / commit | Used as |
| --- | --- | --- |
| Mono port (original) | `exelix11/mono-nx` `master` @ `285b277d` (2026-09-13) | Host launcher `native/shared`, `native/interpreter`, `native/aot`, `notes/`, `Dockerfile`, `gather_sdk.sh`, `icu/` |
| Mono port (fork) | `JohnUzoka/mono-nx` `fna-support` @ `8be547c1` (2026-09-16) | terrabuilder `mono-nx-native` component (mounted at `/mono-nx/native`); adds FNA/SDL3/Win-stub dl-shim tables |
| .NET runtime fork | `JohnUzoka/dotnet_runtime` branch `terrabuilder-nx` @ `7f043851e69466ca756ace3ab4299d372cda8063` (+ `mono-coop-managed-allocator.patch`, `mono-aot-alc-resolve.patch`) | Release CoreLib/framework, Release runtime, LLVM `mono-aot-cross` built from source by terrabuilder |
| .NET runtime fork (terrabuilder's validated tmod runtime) | commit `1951b2f6811085f8d7fa5977feb67feb4954c0ab` (child of `7f043851`; `TMOD_RUNTIME_COMMIT` in `terrabuilder:terrabuilder_pkg/cli.py`) | `tmod-runtime` optional component (tModLoader path only) |
| .NET runtime fork (upstream) | `exelix11/dotnet_runtime` branch `libnx` | Used by mono-nx's own `build_mono.sh`; prebuilt SDK (rel-3) was built from it |
| Builder | `JohnUzoka/terrabuilder-nx` `main` @ `2ecd8625` (2026-11-05) | CLI, scripts, docs, lock file |

exelix11's `README.md` states the port is at proof-of-concept stage and **not actively maintained**;
terrabuilder-nx is where the active hardening (Release runtime, LLVM AOT, verifiers) lives.

---

## 2. Exact build requirements

### 2.1 Host requirements

From `terrabuilder:docs/BUILDING.md` §0 and `terrabuilder:README.md`:

- **Linux or WSL2** with Podman (preferred) or Docker. Docker must work without `sudo`; Ubuntu **snap**
  Docker cannot read builder folders (`terrabuilder:terrabuilder_pkg/containers.py` `SNAP_DOCKER`).
- macOS is unsupported by terrabuilder (parts of the build run Linux x86-64 programs outside containers).
- Disk:
  - prebuilt toolchain route: 1.85 GB (274 MiB download + 1.56 GB unpacked) + devkitPro build image ≈ 2.8 GB;
  - from-source toolchain: ~30 GB measured (dotnet runtime checkout/build ~3.5 GB, LLVM cross build ~3.4 GB,
    NuGet ~3.9 GB, images ~6 GB, baselines 5–10 GB, 2–3 GB per build variant).
- RAM: ~15 GB machine used in the runbook; LLVM-AOT of `tModLoader.dll` (60,155 methods) took 25.6 min for
  `opt`+`llc` and produced a 124.6 MB LLVM object — "needs the build machine's memory to itself"
  (`terrabuilder:docs/tmodloader-optimization-runbook.md` §1, `README.md`). **[inference]** Stardew Valley +
  MonoGame + SMAPI mods will be smaller, but LLVM-AOT of large modded assemblies is the dominant cost.
- Host Python 3 (stdlib only) for terrabuilder's CLI; `xz` and `flock` on the host (toolchain pack/unpack,
  heavy lock). The host CLI is **not** Windows-native (uses `fcntl`, `grp`, `os.getuid`, `/proc/meminfo`).
- exelix11 mono-nx from-source build requires devkitA64, CMake ≥ 3.20, libclang, dotnet-sdk-9.0 (the repo's
  `Dockerfile` provides them).

### 2.2 Pinned container images

| Image | Tag | Digest | Defined in | Purpose |
| --- | --- | --- | --- | --- |
| devkitPro devkitA64 | `devkitpro/devkita64:20260219` | `docker.io/devkitpro/devkita64@sha256:1fc388c3a0d34bd2045a6dadcb1020e069d5f876a187fd705de14b4440c00282` | `terrabuilder:terrabuilder_pkg/containers.py` (`BUILD_IMAGE_TAG`, `BUILD_IMAGE`); `terrabuilder:scripts/toolchain/Containerfile`; `mono-nx:Dockerfile` | **Every** CLI build container runs in this published image unchanged: launcher compile, AOT compile, link, C# tool builds, ROMFS packing. Contains devkitA64 (GCC 15.2.0, binutils), libnx, Switch portlibs (SDL2, SDL2_image, mesa 20.1.0-5, openal, freetype, …), python3, cmake ≥ 3.20. |
| devkitPro devkitA64 (older) | `devkitpro/devkita64:20250728` | not digest-pinned in repo | `terrabuilder:scripts/mesa/Containerfile` | Builds terrabuilder's Mesa 20.1.0-rc3 libs (devkitA64 r28/GCC 15.1/libnx 4.9.0) because "newer toolchains build a Mesa that runs ~2x slower on the GPU" (`scripts/mesa/Containerfile` comment). |
| toolchain builder (from-source only) | `localhost/terrabuilder-toolchain:local` | local build | `terrabuilder:scripts/toolchain/Containerfile` | `FROM docker.io/devkitpro/devkita64:20260219` + mono-nx's dotnet build deps + `clang-19 lld-19` + dotnet SDK **9.0.102** pinned (vs mono-nx's floating `--channel 9.0`). Used to build Release CoreLib/framework, Release Mono runtime, LLVM `mono-aot-cross`. |
| LLVM image (from-source only) | `localhost/monobuild-llvm:local` | local build | `terrabuilder:docs/BUILDING.md` §2 | `FROM localhost/monobuild:local` + `clang-19 lld-19` (LLVM 19's libc++ headers need clang ≥ 19). |
| Mesa image (from-source only) | `localhost/mesabuild-r28:local` | local build | `terrabuilder:scripts/mesa/Containerfile` | devkitA64 20250728 + python3-mako/bison/flex/pkg-config + meson 0.59.4. |

`mono-nx:Dockerfile` (equivalent env for exelix's own builds): `FROM devkitpro/devkita64:20260219`, adds
`cpio build-essential python3 curl git lldb llvm liblldb-dev libunwind8 libunwind8-dev gettext libicu-dev
liblttng-ust-dev libssl-dev libkrb5-dev ninja-build tzdata clang libclang-dev`, installs CMake 3.22.1 to
`/opt/cmake`, installs dotnet via `dotnet-install.sh --channel 9.0`, symlinks libclang for `offsets-tool.py`,
`WORKDIR /mono-nx`, entrypoint sources `/mono-nx/env.sh` then bash.
Note the devkitPro image's own `ENTRYPOINT` drops into an interactive bash and **ignores args** — every
scripted call must pass `--entrypoint /bin/bash` (or `/usr/bin/python3`, `sh`), as terrabuilder does
(`docs/BUILDING.md` §3.1, `terrabuilder_pkg/cli.py` `aot_stage`, `native_stage`, `scripts/launcher/build_launcher.py`).

### 2.3 Prebuilt artifact URLs and checksums

| Artifact | URL | Size | SHA-256 | Source of pin |
| --- | --- | --- | --- | --- |
| mono-nx SDK (rel-3, "AOT Improvements", 2026-08-16) | `https://github.com/exelix11/mono-nx/releases/download/rel-3/mono-nx-sdk-linux-x64.zip` | 71,924,144 B (68.6 MiB) | `3248d136503e50af337b0ba373771d471fb48a85bf777b5010e570f47de2c098` | `terrabuilder:toolchain.lock.json` `mono_nx_sdk`; GitHub release digest |
| mono-nx sd_files (rel-3) | `https://github.com/exelix11/mono-nx/releases/download/rel-3/sd_files.zip` | 50,127,559 B | `0df7a0ade0a367cddd190c932de7c09bb4d4bec085598bfda58e2d92eec4f625` | GitHub release digest |
| mono-nx SDK (rel-2) | `https://github.com/exelix11/mono-nx/releases/download/rel-2/mono-nx-sdk-linux-x64.zip` | 71,931,351 B | `890831bdda200eed4416cdc8dc6bc1cdb736eeecee004203d045382a19af19c0` | GitHub release digest |
| mono-nx SDK (rel-1) | `https://github.com/exelix11/mono-nx/releases/download/rel-1/mono-nx-sdk-linux-x64.zip` | 71,779,035 B | `e1a1d5236af8d4d0f28ce5ade8e8a291dbc375c3425d60bb443ca5e7f68b1dc3` | GitHub release digest |
| terrabuilder prebuilt toolchain (2026-11-01) | `https://github.com/JohnUzoka/terrabuilder-nx/releases/download/toolchain-2026-11-01/terrabuilder-toolchain-2026-11-01.tar.xz` | 287,313,340 B (274 MiB) | `952ef74b0e346e635c10bf58dde64ab66235eeb78ce1dc670d06dfc749802a87` | `terrabuilder:terrabuilder_pkg/cli.py` `TOOLCHAIN_BUNDLE`; GitHub digest |
| terrabuilder launchers (`builder` tag) | `https://github.com/JohnUzoka/terrabuilder-nx/releases/download/builder/terrabuilder.cmd` | 3,459 B | `93036c2cddd5cc1775d3845fcd5110e0766148dfec5a884601f80859ff257be0` | GitHub digest (README links `/releases/tag/launchers`; API currently lists tag `builder`) |
| | `https://github.com/JohnUzoka/terrabuilder-nx/releases/download/builder/terrabuilder.sh` | 2,930 B | `921d957fe107a36121ff11b9c9f16b591a6f6458d25289cdb0c5c1e8d1ed12cf` | GitHub digest |
| tModLoader 2026.7.3.0 zip (tmod path only) | `https://github.com/tModLoader/tModLoader/releases/download/v2026.07.3.0/tModLoader.zip` | 941 files | `6f51610f4b0f167d1620d0e8c83264ba14e047421e97d9f8053eb40e3d764e1a` (`tModLoader.dll`: `d530e508b2841e66d880ce279a609624b5ab66ce8093eedfa04f47c3d12d485c`) | `terrabuilder_pkg/cli.py` `TMOD_RELEASE` |
| Mono.Cecil 0.11.5 nupkg | `https://api.nuget.org/v3-flatcontainer/mono.cecil/0.11.5/mono.cecil.0.11.5.nupkg` | — | `9cf1706f35b4f209c28da7417608bed7a307621b0f0179c52258af78bc4668d0` | `toolchain.lock.json` `cecil` |
| Mesa 20.1.0-rc3 tarball | `https://archive.mesa3d.org/older-versions/20.x/mesa-20.1.0-rc3.tar.xz` | — | `c90b75ea34302ebde9b81b87c5642fa864c40fe9c4ad34ce0793170c1413168d` | `toolchain.lock.json` `mesa` |

The mono-nx SDK is produced by `mono-nx:gather_sdk.sh`, which copies out of a dotnet_runtime build tree:
`icu/libnx/{include,lib,share/icu/77.1/icudt77l.dat}`; `dotnet_runtime/artifacts/bin/mono/libnx.arm64.Debug/{include/mono-2.0,*.dll}`;
`artifacts/bin/runtime/net9.0-libnx-Debug-arm64/*.dll`; `artifacts/bin/Mono.Linker/Debug/net9.0/` (illink);
`artifacts/bin/mono/linux.x64.Debug/cross/linux-x64/libnx-arm64/` (the Debug, non-LLVM `mono-aot-cross`);
`artifacts/bin/native/net9.0-libnx-Debug-arm64/*.a` (System.Native / System.Globalization.Native /
System.IO.Compression.Native); `artifacts/obj/mono/libnx.arm64.Debug/out/lib/*.a` (libmonosgen-2.0 + components);
`artifacts/obj/mono/libnx.arm64.Debug/_deps/fetchzlibng-build/libz.a`; and the two ILLink XML files.
`gather_sdk.sh` warns: "i don't think this will work across dkp toolchain updates so you should use the pinned
version in the dockerfile". The SDK is a **Debug** configuration build (Mono's `Debug` gives `-O2` runtime,
`ENABLE_CHECKED_BUILD`, and Debug BCL). terrabuilder's from-source toolchain upgrades the *runtime*,
*aot-compiler*, *CoreLib/framework* and `framework-aot` components to Release builds while keeping the rel-3
SDK for ICU, native libs, zlib and linker helpers.

### 2.4 Pinned sources / components (from-source lock)

From `terrabuilder:toolchain.lock.json` and `docs/BUILDING.md` §1:

| Component | Pin |
| --- | --- |
| dotnet SDK | `9.0.102` (installed via `dotnet-install.sh --version 9.0.102 --install-dir <toolchain>/dotnet --no-path`) |
| dotnet_runtime fork | `https://github.com/JohnUzoka/dotnet_runtime` branch `terrabuilder-nx` commit `7f043851e69466ca756ace3ab4299d372cda8063`; apply `native/patches/mono-coop-managed-allocator.patch` and `native/patches/mono-aot-alc-resolve.patch`. (Upstreamed, do not re-apply: `mono-switch-table-data-memory.patch`, `runtime-release-sockets-console.patch`.) |
| mono-nx fork | `https://github.com/JohnUzoka/mono-nx` branch `fna-support` commit `8be547c1038d9d8994d7f6092e241c2279d3b655` |
| FNA3D | `https://github.com/FNA-XNA/FNA3D.git` commit `2c616bf8efd8bfbce288cb1fc7ca3677064c51d9` (static, `-DBUILD_SHARED_LIBS=OFF -DBUILD_SDL3=OFF -DTRAQACING_SUPPORT=OFF`, OpenGL backend, devkitPro `Switch.cmake`; built by `scripts/build_native_deps.sh`, `dl_shim_FNA3D.c` generated by `scripts/gen_dl_shim.sh` from `nm` of `libFNA3D.a`) |
| FAudio | `https://github.com/FNA-XNA/FAudio.git` commit `41bfee955aa98c03ddb6f26e62a99afdf3c04237` (static) |
| MojoShader | `https://github.com/icculus/mojoshader` commit `ad5dff84830c2863c841f4b1f4e3df78c705b383` (transitively pinned by FNA3D's submodule) |
| Mesa | tarball above + devkitPro patches `switch-mesa-20.1.0-5.patch`, `gl_XML.py.patch`, `glX_XML.py.patch` (from `devkitPro/pacman-packages` `switch/mesa`) + local `native/patches/mesa-20.1.0-switch-glthread.patch` and `mesa-20.1.0-switch-gpu-wait.patch` (swapchain depth 4, GPU-side wait on release fence) |
| Facades (retained, byte-pinned) | `toolchain-artifacts/facades/{mscorlib.dll (49152 B, sha256 6938922a2fea87ba15c0f270e1518d5809c6e5b3d440ed8bee57c18ae4ec0e3b), System.IO.Packaging.dll (141584 B, 599e8748ad88b891cfe992391fd62f507d63af2abacf5aee23bac3d8298f4d5e), System.Security.Permissions.dll (114448 B, ec27c1eea2ddd18929b07fc6094dd374ce38bc25d110a21dcc77b6373346f4ea)}` — build-52 runtime-romfs type-forwarding facades, copied unchanged, not regenerated |

ICU is **77.1** (`icudt77l.dat`); exelix's `icu/build_icu.sh` downloads `icu4c-77_1-src.tgz`, builds host ICU,
applies `icu/libnx.patch`, cross-builds static with `--disable-renaming --disable-shared --enable-static
--disable-dyload --with-data-packaging=archive --disable-icuio --disable-extras --disable-tests --disable-samples
--disable-tools`.

### 2.5 Toolchain directory layout (the interface every script consumes)

`terrabuilder:terrabuilder_pkg/toolchain.py` defines the schema (`terrabuilder-toolchain/1`) and the
components. A toolchain is `<workdir>/toolchain`, mounted read-only at `/toolchain`; `manifest.json`
records every file (bytes, exec bit, sha256 or symlink target), empty dirs, per-component digest, origin,
provenance, `lock_sha256`.

Required components (`COMPONENTS`):

| Component | Required files (validation) | Content |
| --- | --- | --- |
| `sdk` | `dotnet_runtime/artifacts/bin/mono/linux.x64.Debug/cross/linux-x64/libnx-arm64/mono-aot-cross`; `.../bin/native/net9.0-libnx-Debug-arm64/libSystem.Native.a`; `icu/libnx/lib/libicuuc.a`; `icu/libnx/share/icu/77.1/icudt77l.dat` | exelix rel-3 SDK zip extracted as-is (Debug non-LLVM cross compiler, Debug native libs, Debug BCL, ICU 77.1, `Mono.Linker/` with `Mono.Cecil.dll`) |
| `mono-nx-native` | `shared/core.c` | JohnUzoka/mono-nx `native/` tree (sources only) |
| `native-deps` | `lib/libFNA3D.a`, `lib/libFAudio.a`, `lib/libmojoshader.a` | static FNA3D/FAudio/MojoShader + headers |
| `mesa` | `lib/libEGL.a`, `lib/libglapi.a` | patched Mesa 20.1.0 build |
| `runtime` | `lib/libmonosgen-2.0.a`, `lib/libmono-component-{debugger,diagnostics_tracing-stub,hot_reload-stub,marshal-ilgen}-static.a`, `corelib/System.Private.CoreLib.dll`, `framework/System.Runtime.dll` | **Release** Mono runtime + Release CoreLib + Release shared framework (443 files: 168 dll, 168 pdb, 107 xml) |
| `aot-compiler` | `mono-aot-cross`, `opt`, `llc`, `libc++.so.1`, `libc++abi.so.1` | LLVM-enabled Linux x64 cross compiler built from the fork (`MonoAOTEnableLLVM=true`, `Compiler=clang-19`), empty RUNPATH |
| `framework-aot` | `framework-aot.json` | prebuilt LLVM AOT objects for `System.Private.CoreLib` (enlarged trampoline pools), `System.Text.RegularExpressions`, `System.Collections.Concurrent`, with commands/hashes/logs |
| `facades` | `mscorlib.dll`, `System.IO.Packaging.dll`, `System.Security.Permissions.dll` | retained build-52 facades |
| `cecil` | `Mono.Cecil.dll` | from mono.cecil 0.11.5 nupkg (`lib/netstandard2.0/*.dll`) |
| `dotnet` | `dotnet` | .NET SDK 9.0.102 |
| `notices` | `THIRD_PARTY_NOTICES.md` | plus `CREDITS.md`, `licenses/` |

Optional component: `tmod-runtime` (tModLoader path only; §6.6) holding the validated Release runtime from
`1951b2f`, Release framework/CoreLib, an LLVM `mono-aot-cross` + symlinked `opt/llc/libc++`, `corelib-aot/`,
`framework-aot/` (with `System.Linq` reuse), a patched `System.Reflection.Metadata.dll` (memory mapping off),
and notices (`terrabuilder:scripts/tmod/runtime/README.md`, `component-files.json`).

**Container path aliases** (`toolchain.py` `ALIASES`, `Toolchain.mounts()`):

```text
<toolchain>            -> /toolchain      (ro)
<toolchain>/sdk        -> /mono-nx        (ro)
<toolchain>/mono-nx-native -> /mono-nx/native (ro)   # mount point dir created in sdk/ host side for Podman
<toolchain>/native-deps    -> /fna-install    (ro)
<workdir>              -> /build          (rw)
<repo>                 -> /work           (ro)
-w /mono-nx             # BUILD_WORKDIR: keeps GCC debug-info paths identical to earlier builds
```

`COMPONENTS`/`OPTIONAL_COMPONENTS`/`manifest.json` + `load()` (quick presence/size check) + `verify()`
(rehash everything, detect extra/missing/changed files, recompute component digests) are directly reusable
concepts. `./terrabuilder toolchain --bundle` downloads the pinned xz, checks the top-level SHA-256, unpacks
into `toolchain.bundle/`, `verify()`s it, then swap-renames into `<workdir>/toolchain` keeping `toolchain.bak`;
`toolchain pack` writes the release asset from a verified toolchain with deterministic tar metadata.

### 2.6 Build-time environment variables and compiler flags

From `mono-nx:native/interpreter/Makefile`, `mono-nx:native/aot/Makefile`, `terrabuilder:scripts/launcher/build_launcher.py`,
`scripts/native/compile_main.sh`:

- Toolchain env: `DEVKITPRO` (`/opt/devkitpro`), `PORTLIBS`/`LIBNX`, `MONO_NX_ROOT` (= dotnet_runtime checkout),
  `ICU_NX_INSTALL_DIR` (`icu/libnx` in mono-nx; `/mono-nx/icu/libnx` in container), `ROOTFS_DIR=$DEVKITPRO`
  (needed so dotnet's build system detects the cross rootfs), `TOPDIR` (link_nro sets it for the linker specs).
- Switch compile flags: `-march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE -g -O2 -ffunction-sections`,
  `-D__SWITCH__`, `-DU_DISABLE_RENAMING=1`, include `mono-2.0`, `icu/libnx/include`, libnx/portlibs/SDL2 includes.
- Launcher defines used by terrabuilder:
  `-DMONO_NX_USE_AOT=1 -DMONO_NX_GL_COMPAT=1 -DMONO_NX_USE_ROMFS=1 -DDLSHIM_SDL2=1 -DDLSHIM_SDL2_IMAGE=1
  -DDLSHIM_OPENGL=1 -DDLSHIM_FNA3D=1 -DDLSHIM_FNA=1 -DDLSHIM_STUBS=1 -DDLSHIM_SDL3=1` plus per-build
  `-DMONO_NX_EMBEDDED_BCL=1 -DMONO_NX_FATAL_DIAG=1` and optional `MONO_NX_GC_STATS`, `MONO_NX_PROFILER`,
  `MONO_NX_PHASE_TIMING`, `MONO_NX_GPU_TIMING`, `MONO_NX_AUDIO_DIAG`, `MONO_NX_SWKBD`, `MONO_NX_NIFM`.
- Linker flags: `-specs=/opt/devkitpro/libnx/switch.specs -g <arch flags> -fPIE -Wl,-Map,<map>
  -specs=/work/native/interpreter/aot-method-tables.specs -L/toolchain/mesa/lib` plus `-Wl,--wrap=...`.

---

## 3. Runtime architecture (launcher, ROMFS/SD layout, config)

### 3.1 Boot flow (terrabuilder `native/interpreter/source/main.c`, 447 lines)

1. `setenv` platform knobs before anything: `FNA_PLATFORM_BACKEND=SDL2`, `FNA3D_FORCE_DRIVER=OpenGL`,
   OpenGL compat-profile vars (`MONO_NX_GL_COMPAT`), `XDG_DATA_HOME=/switch/terraria`,
   `XDG_CONFIG_HOME=/switch/terraria/config`, `HOME=/switch`, `FNA_NX_TITLE_LOCATION=romfs:/`,
   `FNA_NX_CONTENT_LOCATION=romfs:/Content`. (Game-specific; a Stardew launcher would set its own paths.)
2. `application_initialize("/mono/config.ini")` (mono-nx `native/shared/core.c`): parses INI, rejects applet
   mode if `force_full_application=true` (shows error applet), optional console init, `csrngInitialize()`,
   stdio redirection (`file_io_redirect` / `udp_io_redirect` / `svc_io_redirect`), `heap_debug()`, loads ICU
   data via `udata_setCommonData`, `mono_set_dirs(assembly_dir, config_dir)`, optional debug server.
3. terrabuilder launcher: NIFM request (network reachability in Application mode), `romfsInit()` **before**
   any assembly path is set, `mono_set_assemblies_path("romfs:/mono/lib_net9.0;romfs:/")`.
4. `MONO_NX_USE_AOT`: define `REGISTER_AOT_MODULE(symbol)` → `extern void *symbol; mono_aot_register_module(symbol);`,
   `#include "mono_aot_modules.h"`; then `mono_jit_set_aot_mode(MONO_AOT_MODE_INTERP)`.
   Otherwise `mono_jit_set_aot_mode(MONO_AOT_MODE_INTERP_ONLY)`. Full JIT is never enabled.
5. `mono_interp_opt = INTERP_INLINE | INTERP_CPROP | INTERP_BBLOCKS | INTERP_SIMD | INTERP_SSA | INTERP_PRECISE_GC`
   (omits super-instructions and tiering — implicated in a Switch crash; `main.c` comment).
6. `nx_runtime_register_capabilities()` → `mono_runtime_register_appctx_properties` sets
   `System.Diagnostics.Tracing.EventSource.IsSupported=false` (no EventPipe on libnx).
7. `application_configure_mono()` registers dlshim fallback, unhandled exception hook; then (terrabuilder)
   `MONO_NX_FATAL_DIAG` replaces Mono's trace log handler so fatal errors flush to the log and abort with
   `diagAbortWithResult(MAKERESULT(Module_HomebrewLoader, 0x5d))` → Atmosphère crash report (result `2347-0093`).
8. `apply_gc_params_file()`: optional SD file `/mono/gc_params.txt` (one line) → `MONO_GC_PARAMS`.
   tMod variant additionally sets a default `max-heap-size = region-160m, soft-heap-limit = region-416m,
   no-lazy-sweep,no-concurrent-sweep` from the fake-mmap region size (`mono_nx_mono_heap_bytes()`).
9. `mono_jit_init("embedded_mono")`; `nx_input_register()`; `romfsInit()` (if not embedded BCL);
   `chdir("romfs:/")`.
10. AOT path: `mono_domain_assembly_open(domain, launch_dll)`; resolve entrypoint token with
    `mono_image_get_entry_point`; inside `mono_threads_enter_gc_unsafe_region()` call the internal
    `mono_aot_get_method_from_token(image, token, &err)`; log `NX_AOT entrypoint resolved to native code`
    or fatal. (The embedding APIs return in GC-safe mode; the internal lookup requires GC-unsafe.)
11. `chdir("sdmc:/")`, create save dirs under `/switch/...`; `mono_jit_exec(domain, assembly, 1, args)`;
    cleanup; `application_terminate()` (calls `mono_nx_jit_force_dispose`, `mono_nx_fakemmap_release`, and
    `exit_process_on_end` → `application_force_exit()`).

exelix11's own demo launchers are simpler: interpreter `main.c` uses `MONO_AOT_MODE_INTERP_ONLY`,
`chdir` to the DLL's directory, `mono_jit_exec`; AOT demo `main.c` uses `MONO_AOT_MODE_FULL`,
`romfsInit()`, `chdir("romfs:/")`, `#include "mono_symbols.h"`, `mono_aot_register_module` per symbol,
`application_initialize("romfs:/aot_config.ini")`.

### 3.2 Filesystem layout

**ROMFS (read-only, embedded in NRO via `elf2nro --romfsdir=`)** — terrabuilder vanilla
(`scripts/pack_terraria_romfs.py` `assemble_cli_romfs`):

```text
/                          game assemblies (patched Terraria.exe, FNA.dll, ReLogic.dll, NxCrypto.dll, ...)
                           Release framework *.dll facades (all 168, except System.Private.CoreLib)
                           retained facades mscorlib.dll, System.IO.Packaging.dll, System.Security.Permissions.dll
                           legacy System.Windows.Forms.dll / System.Drawing.dll if present in game dir
                           gamecontrollerdb.txt
/Content/...               game assets
/mono/lib_net9.0/System.Private.CoreLib.dll   (the Release CoreLib; first entry of assembly search path)
```

**SD card (read before RomFS is mounted, identical layout for every mono-nx NRO):**

```text
/switch/<Name>.nro         the NRO (terrabuilder: switch/Terraria.nro, switch/tmodloader.nro)
/mono/config.ini           launcher config (read at /mono/config.ini)
/mono/etc/icudt77l.dat     ICU 77.1 data, loaded by the launcher via udata_setCommonData
/mono/log.txt              log (if file_io_redirect)
```

For exelix11's interpreter release, `sd_files/` additionally holds `mono/mono_nx.nro`,
`mono/lib_net9.0/*.dll` (Debug CoreLib), `mono/framework_net9.0/*.dll`, and the user DLLs under
`switch/`; hbmenu file associations (`config/nx-hbmenu/fileassoc/mono.cfg`) let `.dll`/`.exe` files on the
SD card launch with the interpreter NRO.

**Config file** (`mono-nx:native/shared/core.c` `handle_ini_line`, `terrabuilder:scripts/pack_terraria_romfs.py`
`write_external_config`):

```ini
[mono]
logging = true                 ; mononx launcher logging (io_debugf)
runtime_logging = false        ; Mono internal trace ("all"/"debug"), verbose
icu = /mono/etc/icudt77l.dat   ; required
assembly_dir = "/mono/lib_net9.0;/mono/framework_net9.0;/"   ; mono_set_dirs
config_dir = /mono/etc         ; required
default_assembly = Terraria.exe
;enable_debug_server = true    ; Mono soft debugger on 0.0.0.0:55555 (mono-debug VSCode ext.)

[nx]
;svc_io_redirect = true
;udp_io_redirect = 192.168.1.4 ; port 9999, listen with nc -ulp 9999
file_io_redirect = /mono/log.txt
exit_process_on_end = true
force_console_init = true      ; comment out when SDL2/OpenGL is used (console must be disposed first)
force_full_application = true
```

`aot_config.ini` for the AOT demo uses `assembly_dir = /`, `config_dir = /`, `default_assembly = /program.dll`,
`icu = romfs:/icudt77l.dat`.

### 3.3 P/Invoke resolution: the dl shim

There is no dynamic linker on Switch homebrew. `mono_dl_fallback_register(dlshim_loadLibrary,
dlshim_getSymbol, dlshim_closeLibrary, NULL)` (`native/shared/core.c`) fakes `dlopen`/`dlsym`:

- `dlshim_loadLibrary` compares the requested name against registered library names and returns a fake handle
  (`0xABC00000 | id`): core `libnx`, `__Internal`, `libSystem.Native`, `libSystem.Globalization.Native`,
  `libSystem.IO.Compression.Native`; optional compile-time-gated ones `SDL2`, `SDL2_image`, `cimgui`,
  `libEGL.dll`, `glad`, `openal32.dll` (exelix) and `SDL3`, `FNA3D`, `FAudio` + Win32/Steam stubs
  (`DLSHIM_SDL3`, `DLSHIM_FNA3D`, `DLSHIM_FNA`, `DLSHIM_STUBS` in JohnUzoka fork).
- `dlshim_getSymbol` calls `getsym_<Lib>(name)`; each `getsym_*` is a generated table
  `SYM_RESOLVE(SymbolName)` → `if (strcmp(name, "SymbolName") == 0) { extern void *SymbolName(); return
  (void*)SymbolName; }` (`dl_shim_base.h`). Static precedence is resolved by the linker, so the symbol must
  be linked into the NRO.
- `dl_shim_dotnet.c` (15 KB) lists the `System.Native` / `Globalization.Native` / `Compression.Native`
  exports the BCL P/Invokes; `dl_shim_libnx.c` exposes `padConfigureInput`, `padUpdate`,
  `padInitializeWithMask`, `appletMainLoop`, `nwindowGetDefault`, `extensionPadStateSize` to managed code.
- **Adding a native library** = build it static for libnx, add `dl_shim_<lib>.c` with `getsym_<lib>` (can be
  generated from `nm` of the archive: `terrabuilder:scripts/gen_dl_shim.sh`), register the name in
  `dl_shim.c` (`REGISTER_LIBRARY`, `CHECK_LIB_NAME`, `CHECK_LIB_SYMBOL`) behind a `-DDLSHIM_*` define, add the
  sources to the Makefile/build and the `.a` to the link line. Stub libraries can map every symbol to a
  `static long generic_stub() { return 0; }` (JohnUzoka `dl_shim_stubs.c`).
- **Alternative:** AOT with `direct-pinvoke` (exelix `build_aot.sh`: `--aot=full,static,direct-icalls,
  direct-pinvoke,tool-prefix=aarch64-none-elf-`) and compile the launcher with `-DDLSHIM_DISABLE=1`.
  P/Invokes become direct calls to statically linked symbols; faster and lets `--gc-sections` drop unused
  libs, but **any** P/Invoke referenced in managed code (even never executed) must exist in the link or the
  link fails (exelix `build_aot.sh` comment). terrabuilder's vanilla/tmod path does **not** use
  `direct-pinvoke`; it keeps the dl shim.

---

## 4. Mono static AOT and LLVM AOT (how it works here)

### 4.1 Runtime modes

| Mode | Call | Behaviour | Used by |
| --- | --- | --- | --- |
| Interpreter only | `mono_jit_set_aot_mode(MONO_AOT_MODE_INTERP_ONLY)` | All IL interpreted. Still emits P/Invoke trampolines dynamically via libnx JIT API. No AOT objects needed. | exelix `native/interpreter`; the distributed `mono_nx.nro` |
| AOT + interpreter fallback | `mono_jit_set_aot_mode(MONO_AOT_MODE_INTERP)` | Registered AOT modules run native; methods without native code (or failing AOT) are interpreted. No full JIT. | **terrabuilder launcher (`MONO_NX_USE_AOT`)** |
| Full AOT (no fallback) | `mono_jit_set_aot_mode(MONO_AOT_MODE_FULL)` | Only AOT code; a method missing from AOT fails. | exelix `native/aot` demo |

`MONO_AOT_MODE_INTERP` is why terrabuilder can AOT only a selected module set (CoreLib + `Terraria.exe`, `FNA`,
`ReLogic`, `Newtonsoft.Json`, `NxCrypto`, `NxInputDiag` + optional extras) and leave the rest of the framework
to the interpreter. The generated AOT code is built with the `interp` AOT option so interpreted callers can
call native code and AOT'd code has interpreter entry paths. **[inference from Mono option names/docs — the
repos use the flag but do not explain it.]**

`interp` note from `terrabuilder:native/interpreter/source/main.c`: after `mono_jit_init`, the launcher resolves
the entry token through `mono_aot_get_method_from_token` and logs whether it resolved to native code before
calling `mono_jit_exec`. Under pure `MONO_AOT_MODE_FULL` (exelix demo) this step is unnecessary.

### 4.2 Compiling one assembly with `mono-aot-cross`

Canonical command shape (`terrabuilder:scripts/compile_terraria_aot.py` `compile_module`, non-LLVM):

```sh
stdbuf -oL -eL \
  /mono-nx/dotnet_runtime/artifacts/bin/mono/linux.x64.Debug/cross/linux-x64/libnx-arm64/mono-aot-cross \
  --path=/toolchain/runtime/corelib \
  --path=/build/vanilla/romfs \
  --path=/toolchain/runtime/framework \
  --path=/build/.../dependencies \
  --aot=full,interp,static,outfile=/build/.../Terraria.exe.o,tool-prefix=aarch64-none-elf- \
  /build/vanilla/romfs/Terraria.exe
```

Rules extracted from the scripts:

- `--path=<dir>` may be repeated; **each flag takes exactly one directory** — a colon-separated string makes
  corlib resolution abort (`compile_terraria_aot.py` line 408). The reference set is: CoreLib directory,
  staged game directory, framework directory, extracted dependency directory, plus `--reference-dir` extras.
- `--aot=` options used:
  - exelix demo: `full,static,direct-icalls,direct-pinvoke,tool-prefix=aarch64-none-elf-` (no `interp`;
    dlshim disabled).
  - terrabuilder vanilla: `full,interp,static,outfile=...,tool-prefix=aarch64-none-elf-`; optional
    `--optimize=-inline` per module (`--no-inline-assembly NAME`) to work around a Terraria `SetDisplayMode`
    compiler crash.
  - CoreLib adds trampoline pool sizes (§4.6).
  - `full` = compile all methods; `static` = emit a static-linkable relocatable object (vs. dynamic library);
    `interp` = usable from interpreter; `outfile`/`tool-prefix` as shown.
- `tool-prefix=aarch64-none-elf-` makes the compiler invoke devkitA64 `as`/`ld`/`nm` — so
  `/opt/devkitpro/devkitA64/bin` must be on `PATH` (the scripts set it explicitly in container `-e PATH=...`
  / `os.environ["PATH"]`).
- The compiler prints a `Compiled: <n>/<m>` summary line; scripts require exactly one and record it
  (`method_counts`).
- Output objects are written to `*.pending` then renamed, and inputs are re-hashed after compile ("input
  changed during compilation").
- **Every assembly listed in a module's AOT `image_table` must be present** (by name + MVID) among the
  staged assemblies, CoreLib, framework or runtime-metadata directories; `compile_terraria_aot.py`
  `validate_runtime_metadata` parses the ELF `.rodata` `image_table` symbol from each object and checks each
  dependency's MVID against the actual DLL bytes (`pe_mvid`). The runtime abort message for a mismatch is
  `Failed to load AOT module '<X>' ... doesn't match assembly` (README).
- AOT output contains code only; **the original DLL must still be loaded at runtime from ROMFS for metadata**.
  Mono also checks GUIDs/MVIDs between AOT module and loaded assembly.

### 4.3 LLVM AOT mode

When a module is named in `--llvm-module` (`terrabuilder` vanilla CLI list: `Terraria`, `FNA`; tmod list:
`tModLoader.dll`, `FNA.dll`, `System.Text.RegularExpressions.dll`, `System.Collections.Concurrent.dll`):

```sh
LD_LIBRARY_PATH=/toolchain/aot-compiler \
stdbuf -oL -eL /toolchain/aot-compiler/mono-aot-cross --llvm \
  --path=... \
  --aot=full,interp,static,outfile=<out>/NAME.dll.o,\
llvm-path=/toolchain/aot-compiler/,llvm-outfile=<out>/NAME.dll-llvm.o,\
temp-path=<out>/tmp/llvm-NAME.dll,tool-prefix=aarch64-none-elf-[,llvmopts=...,llvmllc=...] \
  <input>/NAME.dll
```

- Produces **two objects**: the main object `NAME.dll.o` (regular code/tables) and the LLVM sidecar
  `NAME.dll-llvm.o` which holds the exported module info symbol `mono_aot_module_*_info`, `mono_aot_file_info`
  and `image_table` (in `.rodata`); `nm` on the sidecar is what yields the registration symbol
  (`compile_terraria_aot.py` `inspect_object(..., symbol_object=llvm_pending)`). The main object must define
  `mono_aot_<prefix>jit_code_start` where `<prefix>` is `corlib` for CoreLib, else the module name.
- Each LLVM module needs its **own `temp-path`** (LLVM mode writes fixed `temp.s/.bc/.opt.bc/.o` names;
  parallel compiles sharing one dir clobber each other).
- `llvm-path` must end with `/`. `aot-compiler/` contains `mono-aot-cross` (LLVM-enabled, RUNPATH empty),
  `opt`, `llc`, `libc++.so.1`, `libc++abi.so.1` — hence `LD_LIBRARY_PATH` is required.
- Extra LLVM flags via `--llvm-aot-extra` (passed as extra comma-separated `--aot` options), e.g.
  `llvmopts=-mtriple=aarch64-none-elf -mcpu=cortex-a57,llvmllc=-mcpu=cortex-a57`.
- `MONO_INLINELIMIT` env var controls LLVM inline limit (Mono LLVM default 30; terrabuilder tmod builds use
  60 for `tModLoader.dll` and mod assemblies; `TMOD_AOT_INLINE_LIMIT`).
- The LLVM cross compiler is built from the same dotnet_runtime fork with
  `./build.sh -s mono /p:AotHostArchitecture=x64 /p:AotHostOS=linux /p:MonoCrossAOTTargetOS=libnx
  /p:SkipMonoCrossJitConfigure=true /p:BuildMonoAOTCrossCompilerOnly=true /p:MonoAOTEnableLLVM=true
  /p:Compiler=clang-19` after the offsets step `ROOTFS_DIR=/opt/devkitpro ./build.sh -s mono.aotcross
  /p:MonoGenerateOffsetsOSGroups=libnx` (`terrabuilder:scripts/release_bcl/build_llvm_cross.sh`).
- Costs measured in terrabuilder (`tmodloader-optimization-runbook.md`): `tModLoader.dll` LLVM: 60,127/60,155
  methods compiled, `opt`+`llc` 25.6 min, whole build 38 min, LLVM object 124.6 MB, NRO shrank 1,059,922,182 →
  1,034,653,958 bytes; non-LLVM code 43.1 MiB vs LLVM 29.8 MiB; LLVM methods have no local symbols in the ELF
  (map lists `.text.<method>` sections).
- Branch reach: ARM64 AOT method tables are `BL` instructions to method code, ±128 MiB. Projected for one
  tmod set: ~110.8 MiB used (17 MiB headroom) non-LLVM, ~97.4 MiB (31 MiB headroom) with LLVM `tModLoader.dll`.

### 4.4 AOT module registration header and symbol rules

- Generated header (`<aot-out>/mono_aot_modules.h`) is **plain lines with no include guard** and no includes:

  ```c
  /* Generated only after all AArch64 objects passed verification. */
  REGISTER_AOT_MODULE(mono_aot_module_System_Private_CoreLib_info);
  REGISTER_AOT_MODULE(mono_aot_module_Terraria_info);
  ...
  ```

  (vanilla: symbols are the exact `nm` matches `^[0-9a-f]+\s+[BDR]\s+(mono_aot_module_[A-Za-z0-9_]+_info)$`; tmod
  script writes `mono_aot_module_<name with '.'→'_'>_info` directly.)
- The launcher (`native/interpreter/source/main.c` lines 285-298) defines the macro before including it:

  ```c
  #define REGISTER_AOT_MODULE(symbol) do { extern void *symbol; mono_aot_register_module(symbol); } while (0)
  #include "mono_aot_modules.h"
  #undef REGISTER_AOT_MODULE
  ```

  The symbol is a data object containing a **pointer to `MonoAotFileInfo`**, so its *value* (not address) is
  passed: "symbol_registration": "value, not address" in the manifest. exelix's AOT demo is equivalent:

  ```c
  #define STATIC_MONO_SYM(x) do { extern void* x; mono_aot_register_module(x); } while(0)
  #include "mono_symbols.h"      // generated by grep 'Linking symbol:' mono_aot.log | sed ...
  ```

- **Registration order:** CoreLib first, then game modules, then other framework modules
  (`compile_terraria_aot.py` comment; tmod: `['System.Private.CoreLib', *compiled]`).
- The exported module symbol is discovered by `nm -g --defined-only` on the main object (non-LLVM) or on the
  `-llvm.o` sidecar (LLVM). CoreLib has a special code-range prefix `corlib`
  (`mono_aot_corlibjit_code_start`) — scripts avoid deriving CoreLib's symbol by string-formatting; treat
  CoreLib's module symbol as whatever `nm` reports (`build_framework_aot.py` comment: "CoreLib's own AOT module
  is registered under the special 'corlib' prefix, not one derived from its name"). **[The tmod script's
  hardcoded `mono_aot_module_System_Private_CoreLib_info` shows the exported info symbol in practice follows
  the assembly name; the safest recipe is nm-discovery + a uniqueness check.]**
- `compile_terraria_aot.py` requires exactly one exported module symbol per object, records it, rejects
  duplicate symbols across modules, and refuses a stale header: `link_nro.py` recomputes the expected header
  text from the manifest and requires exact equality.
- Also exported per module: `mono_aot_<prefix>jit_code_start` / `jit_code_end`, `method_addresses`,
  `mono_aot_file_info` (verified by `scripts/release_bcl/verify_native_llvm.py`).

### 4.5 Linker script and specs (`aot-method-tables`)

`terrabuilder:native/interpreter/aot-method-tables.ld`:

```ld
/* Mono ARM64 AOT encodes method addresses as link-time CALL26 displacements.
 * Placing these tables after all AOT metadata exceeds their +/-128 MiB range
 * for Terraria. Only AOT input tables move; code remains RX and tables remain R.
 * The build verifier rejects any table relocation other than R_AARCH64_CALL26.
 */
SECTIONS
{
    .mono_aot_method_tables (READONLY) : ALIGN(8)
    {
        *.dll.o(.data.rel.ro)
        *.exe.o(.data.rel.ro)
    } :rodata
}
INSERT BEFORE .rodata;
```

`native/interpreter/aot-method-tables.specs`:

```
%rename link mono_nx_original_link

*link:
-T %:getenv(TOPDIR /aot-method-tables.ld) %(mono_nx_original_link)
```

- `link_nro.py` sets `TOPDIR=<out dir>` in the environment, copies `aot-method-tables.ld` into the output dir
  (so `%:getenv(TOPDIR ...)` resolves), and passes `-specs=.../aot-method-tables.specs` in `ldflags`.
- When any linked object ends with `-llvm.o`, the script **appends** a second section block to the copied ld
  script:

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

  because Mono's LLVM output keeps absolute pointers in `.rodata`, and a PIE NRO must relocate them at load
  time (so they must sit in the writable data segment). Tmod's `build_tmod_modset_nro.py` appends the same
  block.
- Result: AOT method tables are read-only (section flags `SHF_ALLOC`, inside an `R` `PT_LOAD`, verified by
  `verify_native_llvm.py`: `table['sh_flags'] == 2`, segment `p_flags == 4`, no segment with `p_flags & 7 == 7`);
  no RWX segments at all.

### 4.6 Link line (`terrabuilder:native/interpreter/link-arguments.json`)

The vanilla link is data-driven. `link_nro.py` builds:

```
aarch64-none-elf-gcc <ldflags> <extra_objects> [-Wl,--wrap=<w> ...] main.o <launcher_objects> \
    <library_dirs> <libraries> -o mono_nx_fna.elf
elf2nro mono_nx_fna.elf mono_nx_fna.nro --nacp=<generated nacp> --romfsdir=<romfs>
```

- `ldflags`: `-specs=/opt/devkitpro/libnx/switch.specs -g -march=armv8-a+crc+crypto -mtune=cortex-a57
  -mtp=soft -fPIE -Wl,-Map,@MAP@ -Wl,--wrap=SDL_PollEvent -Wl,--wrap=FNA3D_SwapBuffers
  -specs=/work/native/interpreter/aot-method-tables.specs -L/toolchain/mesa/lib`
- `extra_objects`: `nx_gpu_timing.o`, `nx_audio.o`, `nx_profiler.o` (only those present in launcher manifest).
- `launcher_objects` (order): `core.o dl_shim.o dl_shim_dotnet.o dl_shim_libnx.o dl_shim_stubs.o heap.o
  io_shims.o io_util.o ini.o dl_shim_FAudio.o dl_shim_FNA3D.o dl_shim_SDL3.o nx_input.o dl_shim_SDL2.o
  dl_shim_SDL2_image.o dl_shim_opengl.o`.
- `libraries` starts with `@AOT@`, which expands to the AOT objects **sorted by file name**, with each module's
  `-llvm.o` sidecar inserted immediately after its `*.o` (the native verifier maps tables to modules by object
  name order). Then: SDK Debug native libs `libSystem.IO.Compression.Native.a`,
  `libSystem.Globalization.Native.a`, `libSystem.Native.a`; `libicui18n.a libicuuc.a libicudata.a`;
  `/toolchain/runtime/lib/libmonosgen-2.0.a`, `libmono-component-debugger-static.a`,
  `-diagnostics_tracing-stub-static.a`, `-hot_reload-stub-static.a`, `-marshal-ilgen-static.a`; SDK
  `libz.a`; `-pthread`; portlibs (`-lSDL2_image -lSDL2 -lEGL -lstdc++ -lglapi -ldrm_nouveau -lnx -lpthread
  -lpng16 -lz -lm -ljpeg -lwebp -lglad ...`); `/fna-install/lib/libFNA3D.a libmojoshader.a libFAudio.a`;
  `-lnx -lm -lstdc++`.
- Note: terrabuilder's `Makefile` in `native/interpreter/` is older/parallel; the CLI uses `link_nro.py` +
  `link-arguments.json`. A StardewMAPI builder would write its own `link-arguments.json`-like file (no
  FNA3D/FAudio/Mesa-EGL if using Vulkan/NVK; keep Mono, ICU, SDL2, portlibs, libnx).
- NACP: `link_nro.py` writes a 0x4000-byte NACp (title/author for 16 languages, version at 0x3060) and
  packages with `elf2nro --nacp= --romfsdir=`. The tmod path patches a base NACP and adds an icon
  (`scripts/tmod/launcher/native_assets.py`).
- Linker `--wrap`: `SDL_PollEvent`, `FNA3D_SwapBuffers` always (diagnostics/input hook); behaviour wraps
  (`SDL_StartTextInput`, `SDL_StopTextInput`, `SDL_SetThreadPriority`, `SDL_OpenAudioDevice`, `audrenWaitFrame`,
  `SDL_PauseAudioDevice`, `SDL_CloseAudioDevice`, `nwindowDequeueBuffer`, `nwindowQueueBuffer`,
  `nwindowSetSwapInterval`, `nwindowConfigureBuffer`) and optional `pthread_create` (profiler)
  are listed in `terrabuilder_pkg/cli.py` `BEHAVIOR_WRAPS`/`DIAGNOSTIC_WRAPS`/`profile_wraps()`.

### 4.7 Framework AOT and CoreLib trampoline pools

- CoreLib and the framework are **not** compiled per vanilla build. The toolchain's `framework-aot` component
  holds LLVM-compiled objects for `System.Private.CoreLib`, `System.Text.RegularExpressions`,
  `System.Collections.Concurrent` (`scripts/build_framework_aot.py`, schema `terrabuilder-framework-aot/1`,
  `aot_options: ["full","interp","static"]`, records commands, hashes, `nm` logs, method counts, optimizations).
- `compile_terraria_aot.py --framework-aot <dir>` refuses a build whose CoreLib or those framework assemblies
  do not match the recorded SHA-256/MVID, and requires the toolchain objects' SHA-256s.
- **Trampoline pools live in CoreLib's AOT image** (`scripts/tmod/build_tmod_corelib_aot.py` docstring: "All
  of Mono's 'numerous' trampoline pools live in CoreLib's AOT image"; hardware log: `Ran out of trampolines of
  type 1 ... (limit 4096)` static RGCTX). Pool sizes:
  - vanilla `build_framework_aot.py` `CORELIB_AOT_EXTRA`:
    `full,interp,static,ntrampolines=65536,nimt-trampolines=8192,ngsharedvt-trampolines=4096,nunbox-arbitrary-trampolines=2048,`
  - tmod `build_tmod_corelib_aot.py` `POOLS`:
    `ntrampolines=65536,nrgctx-trampolines=65536,nimt-trampolines=16384,ngsharedvt-trampolines=8192,nunbox-arbitrary-trampolines=4096`
  - `compile_terraria_aot.py` can also AOT extra framework DLLs per build with `--extra-module NAME`
    (must exist at ROMFS root, e.g. `System.Linq.dll`), and the tmod runtime ships a reused non-LLVM
    `System.Linq` object.
- If a build needs bigger pools, rebuild CoreLib's AOT object with larger `--aot` numbers (recipes:
  `scripts/build_framework_aot.py` for the toolchain component, `scripts/tmod/build_tmod_corelib_aot.py`,
  `scripts/rebuild_corelib_aot.py` which patches a single pool bank in an existing object by rebuilding the
  struct from runtime ABI declarations; `native/tests/test_corelib_trampoline_pool.py` checks pool capacity).

### 4.8 Checks built into the pipeline (numbers, not screenshots)

| Check | Where | What |
| --- | --- | --- |
| Method table shape | `compile_terraria_aot.py` `inspect_method_table` | Each object has exactly one `.data.rel.ro` table, every 4-byte entry is an ARM64 `BL` (`insn & 0xfc000000 == 0x94000000`), relocations are `R_AARCH64_CALL26` (283) only, unrelocated entries are same-section sentinels to table offset 0, unique per entry |
| Module symbol | `inspect_object` | exactly one `mono_aot_module_*_info` of type B/D/R via `nm -g --defined-only` (sidecar in LLVM mode) |
| LLVM main object | `compile_module` | defines `T mono_aot_<prefix>jit_code_start` |
| Method counts | `method_counts` | exactly one `Compiled: n/m`, `0 < n <= m` |
| MVID/image_table | `read_aot_dependencies`, `validate_runtime_metadata`, `verify_aot_dependencies.py` | parses `image_table` string/version records from object `.rodata`, checks every dependency name/MVID against staged, CoreLib, framework, runtime-metadata providers |
| Inputs unchanged | `compile_terraria_aot.py`, `compile_one` (tmod) | re-hash every input before/after compile |
| Header exactness | `link_nro.py` `aot_inputs` | manifest `status == complete`, header text equals `HEADER_TEXT + REGISTER_AOT_MODULE(...)` lines, every object/llvm object sha256 matches, ROMFS CoreLib/module bytes equal AOT inputs, unique object file names |
| Launcher objects | `link_nro.py` | every object's sha256 matches `launcher-build.json` |
| ELF hygiene | `scripts/release_bcl/verify_native_llvm.py`, `verify_artifact.py` | `.mono_aot_method_tables` is `SHF_ALLOC` (flags 2) inside an `R` (4) `PT_LOAD`; no `PT_LOAD` with `p_flags & 7 == 7` (no RWX); `mono_aot_module_*` pointer equals `mono_aot_file_info`; every table CALL26 resolves into `.text`; fallback sentinels; ROMFS contents unchanged except expected swaps |
| Trampoline pools | `native/tests/test_corelib_trampoline_pool.py` | inspects pool bank sizes in CoreLib objects against runtime ABI declarations |
| Runtime fixes | `terrabuilder:native/tests/` | host regressions for switch-table, fake-mmap alignment + TLS destructor semantics, EventSource capability, nx input latch (Python harnesses compile the real runtime `.c` files against stubs) |

### 4.9 Step-by-step recipe: compile an arbitrary assembly set (game + deps) to a NRO

This combines exelix11's documented AOT flow (`mono-nx:notes/aot.md`, `native/aot/`) and terrabuilder's
hardened flow. Paths in `<>` are ours to choose.

**0. Decide the module policy.**
   - *AOT+interp (terrabuilder style)*: AOT CoreLib + game exe + hot libraries; leave most framework DLLs
     interpreted. Runtime mode `MONO_AOT_MODE_INTERP`. Less coverage, much less AOT time/size, branch-reach safe,
     and reflection/late-bound paths can still run under the interpreter.
   - *Full AOT (exelix style)*: `dotnet build` → `illink` trim → AOT every trimmed DLL → `MONO_AOT_MODE_FULL`.
     Smallest/fastest runtime; trimming + no interpreter means reflection, generic instantiations, dynamic
     code must be eliminated. (exelix `native/aot/build_aot.sh`.)

**1. Build managed inputs on the host** with the .NET SDK (9.0 for mono-nx's net9.0 libnx BCL; README of
   mono-nx: "normal dotnet 9.0 sdk for linux or windows"). Example csproj settings
   (`mono-nx:managed/example/example.csproj`): `net9.0`, `OutputType exe`, `ImplicitUsings`, `Nullable`,
   optional `<SupportedPlatform Include="libnx" />`. Keep only dependencies that exist in the net9.0 libnx
   framework or ship as assemblies you stage yourself; no .NET Framework/WinForms/Unity.

**2. Stage the ROMFS** (see §3.2): all game/third-party DLLs (patched as needed by offline IL tools), the
   Release framework DLLs + retained facades from the toolchain, `mono/lib_net9.0/System.Private.CoreLib.dll`,
   assets, `gamecontrollerdb.txt`. The staged assemblies must be **the exact bytes** the AOT step compiles and
   the runtime loads (MVID binding).

**3. (Full-AOT style only) Trim with illink** (`mono-nx:native/aot/build_aot.sh`):

```sh
dotnet $MONO_NX_ROOT/artifacts/bin/Mono.Linker/Debug/net9.0/illink.dll \
  -x $MONO_NX_ROOT/src/mono/System.Private.CoreLib/src/ILLink/ILLink.Descriptors.xml \
  -x $MONO_NX_ROOT/src/mono/System.Private.CoreLib/src/ILLink/ILLink.LinkAttributes.xml \
  --feature System.Resources.UseSystemResourceKeys true \
  -d $LIB_ROOT -d $FRAMEWORK_ROOT --trim-mode link \
  -a managed/bin/Debug/net9.0/program.dll
```

   The two `-x` XML files are critical (they keep types Mono assumes exist, e.g. `NullReferenceException`);
   `--feature System.Resources.UseSystemResourceKeys true` fixes exception-message resource access. Output
   goes to `output/*.dll`, which becomes both the AOT input and the runtime metadata copy in ROMFS.

**4. AOT-compile each managed module** (inside the devkitA64 image with toolchain mounted; §4.2/§4.3), one
   command per assembly, parallel ≤ 3 (`--jobs 3`), each module its own `temp-path`/`outfile`. Record command,
   log, `Compiled: n/m`, object SHA-256, exported symbol, method-table stats into `build-manifest.json`
   (status `incomplete` until everything passes).

**5. Validate and emit the registration header** `mono_aot_modules.h` with `REGISTER_AOT_MODULE(<symbol>);`
   lines (CoreLib first, then game modules, then other framework modules), only after every object passed
   parsing and MVID validation. No header on failure (delete stale header first).

**6. Compile the launcher `main.c`** against the header directory with `-DMONO_NX_USE_AOT=1 -DMONO_NX_USE_ROMFS=1
   -DMONO_NX_EMBEDDED_BCL=1 -DMONO_NX_FATAL_DIAG=1`, `-I<aot out dir>` (see `scripts/native/compile_main.sh`).

**7. Link** with `aot-method-tables.specs`/`ld`, `TOPDIR=<out>`, `@AOT@` objects (with `-llvm.o` sidecars),
   launcher objects, Mono/ICU/native/portlibs archives; then generate NACP and run `elf2nro --nacp --romfsdir`.

**8. Package the SD payload**: `config.ini` and `mono/etc/icudt77l.dat` (copied from the toolchain
   `sdk/icu/libnx/share/icu/77.1/icudt77l.dat`), the NRO under `sdcard/switch/`, and a receipt/manifest.

**9. Verify** (ELF/NRO checks above), then install: copy `sdcard/` contents to the SD root; launch hbmenu in
   **full application mode** (hold R on a game); logs at `sd:/mono/log.txt` (append-only).

---

## 5. Interpreter vs AOT: requirements, limits, gotchas

### 5.1 What each mode requires

| | Interpreter only (`MONO_AOT_MODE_INTERP_ONLY`) | AOT + interpreter (`MONO_AOT_MODE_INTERP`) | Full AOT (`MONO_AOT_MODE_FULL`) |
| --- | --- | --- | --- |
| Runtime libs | mono-nx interpreter NRO + SDK Debug libs + ICU | launcher + Release `libmonosgen-2.0.a` + components + SDK native libs/ICU | same as middle |
| Managed inputs | DLLs on SD/ROMFS, framework + CoreLib DLLs | AOT objects + all DLLs (metadata) | AOT objects + all DLLs |
| Extra tools | none | mono-aot-cross (LLVM optional), linker script, header | illink + mono-aot-cross |
| P/Invoke | dlshim statically linked tables (or direct-pinvoke AOT) | same | same (direct-pinvoke recommended) |
| Performance | slowest | native for AOT'd modules, interpreted fallback | native only |

### 5.2 Verified working (exelix README + notes + terrabuilder status)

- BCL basics (`List`, `StringBuilder`, …), threads/async, filesystem APIs, sockets and **http-only**
  `HttpClient`, P/Invoke to statically linked libs, xharness unit tests, SDL2 + imgui, OpenTK (via generated
  reflection/delegate glue), FNA games (Terraria vanilla ~48–53 fps handheld Color lighting, ~60 fps White
  lighting; tModLoader experimental ~33–55 fps depending on mods; audio, save/load, joining multiplayer).
- Mono AOT and interpreter "seem rather stable"; AOT with LLVM gives measurable speedups.
- `System.Security.Cryptography` abstract types build and some managed classes (RijndaelManaged/AesManaged)
  are usable via acryptohashnet-like managed code; native crypto is missing.

### 5.3 Known limitations and workarounds

**JIT / dynamic code**
- No full JIT: Horizon W^X; libnx `jitCreate` gives separate `rw_addr`/`rx_addr`; kernel limits JIT regions
  (10 CodeRegion resources) and mono allocates one per code manager instance; Mono's code manager assumes
  RWX. Only P/Invoke trampolines are emitted dynamically, through the libnx JIT API
  (`mono-codeman.c`/`mono-codeman.h` patched: `mono_codeman_enable_write_ex`/`disable_write_ex`).
- exelix's interpreter needs that JIT API (`jitCreate`, `jitTransitionToWritable/Executable`) for P/Invoke
  trampolines — an interpreter build is not JIT-free in the strictest sense, though it runs on hardware.
- Reflection.Emit, `DynamicMethod`, `AssemblyBuilder`, dynamic delegates, runtime-generated Harmony patches
  are not supported by AOT. (Whether Mono's interpreter executes `DynamicMethod` IL is **[unverified]** here;
  exelix's porting notes only say AOT "uses reflection and dynamic delegates, both of which are not supported
  by the AOT compiler" and that they wrote a code generator for OpenTK.)
- `direct-pinvoke` AOT avoids dlshim's slow fake `dlopen` (measurably improved frame times) and lets the
  linker strip unused libs, but any managed P/Invoke referencing a symbol absent from the link fails at link
  time even if never called.

**Reflection / generics (AOT)**
- AOT only compiles statically reachable methods. Assemblies still need their DLLs for metadata (AOT objects
  carry code, not metadata). Reflection lookups work against metadata, but invoking a method that was not
  AOT-compiled works only if the interpreter fallback is enabled (`MONO_AOT_MODE_INTERP`) or if the method was
  compiled (e.g. `full` compiles all methods of the AOT'd assembly, not of assemblies never passed to
  `mono-aot-cross`).
- Generic instantiations not seen at AOT time (e.g. `List<YourModType>` created via `MakeGenericType`) are
  not in the AOT image; the interpreter fallback (gsharedvt) handles them at interpreter speed. Trampoline
  pools in CoreLib can be exhausted if generic/RGCTX demand is high ("Ran out of trampolines … limit 4096").
- Custom `AssemblyLoadContext` mod loading works only with `mono-aot-alc-resolve.patch` (resolves AOT
  `image_table` references in the ALC that loaded the module, not the ambient ALC).
- "any other OS-dependant API that was not mentioned previously will likely not work because it was not
  explicitly implemented. Examples are `Console.Read`, `Console.Clear`, `Process`, `WinForms`, Unity and many
  more" (README). `System.Diagnostics.Process` is unsupported (`PlatformNotSupportedException` observed in
  tModLoader Host & Play).
- `System.Diagnostics.Tracing.EventSource` is disabled at runtime (`System.Diagnostics.Tracing.EventSource.IsSupported=false`;
  launcher registers the AppContext property; no native EventPipe).
- Note `System.Resources.UseSystemResourceKeys=true` workaround: in interpreter builds some complex
  programs still hit an unrecoverable exception from resource access without it; illink `--feature` handles it
  in AOT builds.

**Networking / security**
- Sockets (TCP/UDP) and `HttpClient` over plain HTTP work **on real hardware**; in emulators `sendmsg`/
  `recvmsg` are missing and networking aborts (exelix notes). The PAL replaces `SocketAsyncEngine` on libnx
  with a `poll`-based implementation (`SocketAsyncEngine.Libnx.cs`); terrabuilder's fork has a `DEBUG` guard fix
  in that file.
- No TLS/HTTPS: no OpenSSL port; `System.Net.Security` / `System.Security` largely unavailable (libnx has an
  SSL service; not implemented). Cryptography native libs absent.
- In Application mode, Horizon may need an active NIFM request for BSD sockets to reach the network;
  terrabuilder launcher creates and submits one asynchronously, non-fatal, at startup (`nx_net_nifm_init`,
  disable with `-DMONO_NX_NIFM=0`).

**Threading, memory, GC**
- pthreads are incomplete: `pthread_kill` unsupported → Mono switched to **cooperative suspend**; Mono's TLS
  slots exceed libnx's reduced 12 TLS keys (firmware 21.0 TLS change) → the fork implements a fake TLS
  multiplexer over one slot (`mono-tls.c`; destructor semantics approximated). The terrabuilder fork's
  `mono-coop-managed-allocator.patch` disables SGen's managed-allocator critical region under cooperative
  suspend (a running thread is never interrupted → flag never observed).
- `mmap` does not exist. mono-nx steals memory from the libnx/newlib heap before newlib gets it
  (`native/shared/heap.c` `__libnx_initheap`): 50/50 split, mono side 4 MB-aligned, passed to
  `mono_nx_fakemmap_init` (fake mmap with bitmap page allocator, `mono-mmap-libnx.c`). Mesa/OpenGL fails to
  init in applet mode because of the split; use **title takeover / full application mode**. tModLoader's
  variant overrides `heap.o` with `scripts/tmod/launcher/heap_split.c` (`libnx_heap_permille` = 625, optional
  `mesa_guard` 4 guard pages, `nv_transfermem_mb` = 64).
- `exit_process_on_end = true` is required: libnx `threadCreate` maps thread stacks from the heap and only
  `threadClose` unmaps them; Mono uses `pthread_exit` so stacks leak, leaving heap holes that crash the *next*
  homebrew in the same hbmenu process. `application_force_exit()` sets `__nx_applet_exit_mode = 1` and
  `exit(0)`. Managed `Environment.Exit` calls `mono_nx_exit` → same.
- SGen options: optional `/mono/gc_params.txt` → `MONO_GC_PARAMS`; tmod default sets `max-heap-size`,
  `soft-heap-limit`, `no-lazy-sweep,no-concurrent-sweep` because SGen does not know the fake-mmap region end
  (without a cap SGen grows a third past the last major collection; autosave OOM at ~390 MB collectable in
  run 43). `/mono/gc_params.txt` overrides.
- `force_full_application = true` makes the NRO refuse applet mode (album icon) with an error applet; full
  application mode has all system memory.

**Filesystem and paths**
- libnx paths are device-rooted: `sdmc:/`, `romfs:/`. POSIX code around paths breaks (exelix patched the
  managed `Path` class and file access). Native mono (dll loader) needs `/`-rooted paths that resolve against
  the current working directory's device → launchers `chdir("romfs:/")` before `mono_domain_assembly_open` and
  cannot mix devices in native mono paths. terrabuilder loads from ROMFS with `/`- or `romfs:/`-prefixed
  `mono_set_assemblies_path` entries, then `chdir("sdmc:/")` for managed saves with `HOME=/switch`,
  `XDG_DATA_HOME=/switch/...`.
- Polling `fopen` on `/mono/log.txt` works because cwd is `sdmc:/`; the config/ICU are read from SD before
  RomFS is mounted.
- `assembly_dir` config is only a fallback search path for interpreter mode; AOT builds set
  `mono_set_assemblies_path("romfs:/mono/lib_net9.0;romfs:/")` in the launcher.

**Debugging / diagnostics**
- `enable_debug_server = true` starts Mono's software debugger (TCP 55555, VSCode `ms-vscode.mono-debug`);
  managed-only, cannot break into native code or catch native exceptions. Needs `libmono-component-debugger-static.a`
  (terrabuilder links it).
- `MONO_NX_FATAL_DIAG`: fatal Mono errors flush to `/mono/log.txt` and abort (`diagAbortWithResult`) so
  Atmosphère writes a crash report (result 2347-0093; cause is in the log).
- `MONO_NX_GC_STATS`, `MONO_NX_PHASE_TIMING`, `MONO_NX_GPU_TIMING`, `MONO_NX_AUDIO_DIAG`, `nx_profiler.c`
  (400 Hz main-thread sampler writing `/mono/prof.bin`), `frame_stats.c` — opt-in profiles.
- `TERRABUILDER` releases/Release builds omit diagnostics and OpenAL (`dl_shim_openal.o`, `-lopenal` dropped).

---

## 6. terrabuilder-nx: stages, scripts, and reusable patterns for a C# builder

### 6.1 Repository layout (roles)

| Path (terrabuilder:…) | Role |
| --- | --- |
| `terrabuilder`, `terrabuilder.cmd`, `terrabuilder.sh`, `scripts/launch.sh`, `scripts/windows/launch.sh` | entrypoints; launchers copy user folders into the repo checkout under WSL/Linux, run `./terrabuilder`, copy `Output/` back |
| `terrabuilder_pkg/cli.py` (1236 lines) | constants/pins, `toolchain` subcommand (bundle/pack/verify/from-source), `doctor`, `build` (vanilla 5 stages, tmod pipeline), stamps/caching, bundle download/unpack/swap |
| `terrabuilder_pkg/installer.py`, `ui.py` | guided wizard (finds game/tmod/mods, `.tmod` checks, curated mods, git mods, license detection, logs) |
| `terrabuilder_pkg/toolchain.py` | manifest schema, components, `load`/`verify`, `Toolchain.mounts()` aliases, component digests |
| `terrabuilder_pkg/containers.py` | `BUILD_IMAGE`/`BUILD_IMAGE_TAG`/`BUILD_WORKDIR`, engine discovery, `engine_status`, `user_args` (rootless podman `--userns=keep-id`; rootful Docker `--user uid:gid`), snap-docker detection |
| `terrabuilder_pkg/curated_tmod_mods.json`, `patches/` | curated mods pinned to upstream commits, license metadata, recorded source patches |
| `native/` | launcher overlay: `interpreter/{source/main.c, Makefile, link-arguments.json, aot-method-tables.ld, aot-method-tables.specs}`, `shared/{nx_input.c, nx_audio.c, nx_gpu_timing.c, nx_profiler.c, dl_shim_FNA3D.c, dl_shim_FAudio.c, dl_shim_SDL3.c, dl_shim_fna.h, nx_runtime_config.h, nx_input_latch.h}`, `patches/` (runtime + mesa + mono), `tests/`, `gamecontrollerdb.txt` |
| `managed/nx_crypto`, `managed/nx_input_diag` | small helper assemblies built for the Switch |
| `scripts/patch_vanilla/`, `patch_fna/`, `fna_suppress_gc/`, `fna_shared_audio/` | C# Mono.Cecil IL patchers + csproj + `run.py` wrapper |
| `scripts/compile_terraria_aot.py`, `scripts/prepare_aot/` | prepare/inventory + AOT compile + verify + emit header |
| `scripts/build_framework_aot.py`, `scripts/rebuild_corelib_aot.py`, `scripts/release_bcl/*` | toolchain component builders & verifiers (from-source) |
| `scripts/launcher/build_launcher.py` | compiles launcher objects in devkitA64 image, writes `launcher-build.json` (per-object sha256, argv, link order) |
| `scripts/native/link_nro.py`, `compile_main.sh` | compile `main.o`, link, package NRO, verify hashes |
| `scripts/pack_terraria_romfs.py` | ROMFS assembly (game payload + runtime facades + facades + CoreLib) and `write_external_config` (config.ini) |
| `scripts/tmod/*` | tModLoader port: `base_dlls.py`, `base_romfs.py`, `tmod_file.py`, `prepare_modset.py`, `build_tmod_modset_nro.py`, `verify_aot_dependencies.py`, `aot_dependencies.py`, `patchers/`, `nxfix/`, `hook_scan/`, `offline_hooks/`, `il_lowering/`, `mod_tuning/`, `launcher/{main_tmod.c, heap_split.c, mesa_guard.c, frame_stats.c, link-arguments.txt, native_assets.py}`, `runtime/{assemble.py, component-files.json, README.md, patches/}` |
| `scripts/toolchain/Containerfile`, `build_from_source.py` | from-source toolchain build (idempotent steps, lock-driven) |
| `scripts/mesa/`, `scripts/release_bcl/`, `scripts/toolchain/` | component recipes (§2.4) |
| `toolchain.lock.json`, `toolchain-artifacts/facades/` | pins + retained byte-pinned facades |
| `tools/` (runtime) | `<workdir>/tools/<name>-<digest>` C# tool build cache |
| `Output/<target>[-profile]/sdcard/`, `receipt.json` | final payload mirroring SD root and build receipt |
| `docs/` | architecture, BUILDING, porting-fna-games, testing, tmodloader-optimization-runbook |
| `tests/` | host tests for containers, mod sources, toolchain bundle/facades |

### 6.2 Stage pipeline: stamps, keys, atomic outputs, locks

Vanilla build (`cli.py` `build_vanilla`) runs 5 cached stages + packaging:

| Stage | Script | Output under `<workdir>` | Cache key (`stamps/vanilla/<stage>.json`) |
| --- | --- | --- | --- |
| patch | `scripts/patch_vanilla/run.py` | `patch/<hash>/` | `Terraria.exe`/`FNA.dll` sha256, tool source hashes, toolchain `cecil`+`dotnet` digests, `image_id(BUILD_IMAGE)` |
| romfs | `scripts/pack_terraria_romfs.py` (`assemble_cli_romfs`) | `vanilla/romfs/` | patched tree hash, game payload tree hash, script/controller-db hashes, toolchain `runtime`+`facades` digests |
| aot | `scripts/compile_terraria_aot.py` (in container) | `vanilla/aot/` | romfs tree hash, AOT script/prepare-tool hashes, toolchain `sdk`,`runtime`,`aot-compiler`,`framework-aot`,`cecil`,`dotnet` digests, image ID, `llvm_modules` |
| launcher | `scripts/launcher/build_launcher.py` | `vanilla/launcher-<profile>/` | profile, script hash, `native/` tree hash, toolchain `sdk`,`mono-nx-native`,`native-deps`, image ID |
| native | `scripts/native/link_nro.py` (in container) | `vanilla/native-<profile>/` | romfs hash, aot `build-manifest.json`+`mono_aot_modules.h` hashes, launcher manifest hash, `native/` tree, link script hashes, profile, wraps, defines, toolchain `sdk`,`mono-nx-native`,`runtime`,`mesa`,`native-deps`,`framework-aot`, image ID |

Mechanics worth copying verbatim (as ideas):

- `stage_cached(name, stamp, key, outputs)`: stamp JSON equals key and all outputs exist → "cached"; else log
  exactly which key fields changed, **delete the stamp before rebuilding** so an interrupted rebuild is never
  mistaken for complete. `write_stamp` after success.
- `write_json` / `publish_file`: write `<name>.pending`, then `os.replace`/rename.
- `tree_hash(root, files)`: sha256 over sorted `relpath\0sha256\0` pairs.
- `image_id(image)`: `podman/docker image inspect --format {{.Id}}` included in keys so a refreshed tag
  rebuilds.
- `file_lock(workdir/.vanilla.lock)` (fcntl.flock) serializes builds in one workdir; `HEAVY_LOCK`
  (`~/.cache/terrabuilder/.heavy.lock`, run via `flock <lock> <cmd>`, `heavy=True` in `run()`) serializes
  container-heavy stages across the user's builds to bound RAM.
- `container_mounts(workdir, tc)` = `-v <workdir>:/build -v <repo>:/work:ro <tc.mounts()> -w /mono-nx`.
- Receipts: `receipt.json` in the output dir records NRO sha256/bytes, stage hashes, SD runtime manifest,
  toolchain summary (`origin`, `created_at`, `manifest_sha256`, component digests).
- `build` prints every command (`+ ...`) so any stage can be re-run by hand; guided build logs to
  `Output/logs/`.

### 6.3 Toolchain bundle lifecycle

- `TOOLCHAIN_BUNDLE = {url, sha256, bytes}` in `cli.py`; `download_pinned(url, expected_sha256, dest)` for
  any download (also `TMOD_RELEASE`).
- `install_toolchain_bundle`: optional replace; download; unpack xz tar into `<workdir>/toolchain.bundle`
  with `filter="data"`; `tclib.verify(staging/toolchain)` (rehash every file, symlink targets, empty dirs,
  component digests, no extra top-level entries); `swap_toolchain` (rename old to `toolchain.bak`).
- `pack_toolchain`: requires `verify` clean; writes GNU-format tar with `mtime` from `manifest.created_at`,
  mode 0755/0644 from `exec`, symlinks, empty dirs; regex-free deterministic ordering.
- `set_up_from_bundle` also pulls the build image by digest.
- `machine_checks`/`doctor`: container engine + report, image present, toolchain loads, disk > 15 GiB, RAM,
  optional tmod-runtime presence.

### 6.4 Container invocation pattern

Every container call is a direct `podman|docker run` with explicit args (no docker-compose, no `-it`):

```python
[eng, "run", "--rm", *user_args(eng), "--entrypoint", "/usr/bin/python3",
 "-e", "PATH=/opt/devkitpro/devkitA64/bin:/opt/devkitpro/tools/bin:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin",
 *container_mounts(workdir, tc), BUILD_IMAGE,
 "/work/scripts/compile_terraria_aot.py", "--game-dir", "/build/vanilla/romfs", ...]
```

- `--entrypoint /usr/bin/python3` (or `sh`, `/bin/bash`) to bypass the devkitPro image ENTRYPOINT.
- `user_args(eng)`: Podman → `--userns=keep-id`; Docker rootless → nothing; Docker rootful → `--user uid:gid`.
- `-w /mono-nx` keeps GCC debug-info paths stable.
- `image_id()` ensures the image is present and reports friendly errors (snap, WSL integration off, permission
  denied, daemon not running).
- Network: the CLI does not pass `--network`; `patch_vanilla/run.py` describes its build as without network
  access (default bridge/none not shown — **[unverified]** whether `--network=none` is used; `run.py` builds
  C# tools inside with `dotnet` which needs no restore).
- `DOTNET_CLI_HOME`, `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1`,
  `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`, `DOTNET_NOLOGO=1` set for tool builds; `TMPDIR` pointed into
  the stage dir (`container-tmp` / `output/tmp`); `LD_LIBRARY_PATH=<aot-compiler>` for LLVM compiles.

### 6.5 C# tool build pattern (reusable in our .NET 11 builder)

From `scripts/tmod/base_dlls.py` `tool_digest`/`build_tool`/`dotnet_env` and `docs/BUILDING.md`:

- Tools (`patch_vanilla`, `patch_fna`, `prepare_aot`, `nxfix`, `hook_scan`, `offline_hooks`, `il_lowering`,
  `mod_tuning`, `metadata_io`, …) are C# projects built once into `<workdir>/tools/<name>-<digest>/` where
  digest = sha256 over the tool's source files (excluding `bin/`, `obj/`).
- Build command: `<toolchain>/dotnet/dotnet msbuild <project> -restore -t:Build -p:Configuration=Release
  -p:OutDir=<partial>/ -nologo -v:q -p:CecilPath=<toolchain>/cecil/Mono.Cecil.dll [...]` — **`dotnet msbuild`
  rather than `dotnet build`** because `dotnet build` creates an empty `metadata/` directory inside the
  toolchain root, after which `toolchain verify` fails. Output goes to `.partial` then rename; project sources
  are copied to a staging dir first (`PathMap=staging=/_/repo/<rel>` for deterministic paths).
- `dotnet_env` sets `DOTNET_ROOT=<dotnet parent>`, `DOTNET_CLI_HOME=<tools>/dotnet-home`,
  `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`, telemetry off.
- For our C# builder, the equivalent is `dotnet publish`/`msbuild` of patcher tools against Mono.Cecil
  (and MonoMod.Cil if needed) + invoking them as `dotnet <dll> <args>` inside the container (or on host).

### 6.6 Offline IL patching / hook lowering (the part most relevant for SMAPI/Harmony)

terrabuilder's approach to "no JIT + mods" — directly analogous to SMAPI mods + Harmony:

1. **Patch stage** (`scripts/patch_vanilla/run.py` + `scripts/patch_vanilla/*.cs`): builds `NxCrypto` and
   `NxInputDiag` and the `PatchVanilla` tool inside the build image with the toolchain dotnet + Cecil, runs it
   on a **copy** of the game dir, writes patched DLLs + `patch_vanilla_receipt.json`. Every patch checks the
   expected method/IL shape before rewriting and fails if the input changed (`README.md`: "Each patch checks
   the expected method shapes before rewriting; the patch list is in `scripts/patch_vanilla/README.md`").
   Patches include: redirect `AesCBC` transforms to `NxCrypto`, disable Windows/perf/WeGame code, AOT-inlining
   flags, FNA root `romfs:/`, `SuppressGCTransition` on hot FNA3D P/Invokes, shared FAudio engine, etc.
2. **tModLoader patch stage** (`scripts/tmod/base_dlls.py`): `CHAIN_TOOLS` each built via `build_tool`;
   console patchers (`scripts/tmod/patchers/patcher_*`: autoload, cctor, fna, monolaunch, title), `nxfix`
   (Terraria-specific gameplay/IL fixes; refuses to run on its own previous output via a stock-reference
   check expecting 9 invalid `ResetColor` pops), FNA shared-audio + `romfs:/` patch, `NxCrypto` build. Output
   `tmod/dlls-<key>/` keyed on release hash + tool digests + sources + toolchain dotnet/cecil.
3. **Hook scan** (`scripts/tmod/hook_scan/`): Cecil-based scanner reads `TerrariaHooks.dll`, `tModLoader.dll`,
   `mod.dll`s, emits `hook-inventory.json`: every hook registration, whether it can be resolved/converted,
   `UNSUPPORTED_TARGET` (generic/vararg/ref-returning methods, generic parameters, detours on value-type
   methods), `missing_members`. Mods with unsupported registrations are refused **before** building (Calamity
   refused: 3 of its hook registrations cannot be resolved without running the mod).
4. **Prepare modset** (`scripts/tmod/prepare_modset.py`): stages `.tmod` packages (loader version check
   2023.3.85 ≤ v ≤ 2026.7), tunes (`mod_tuning`: clears Debug `DisableOptimizations`, banner timer), runs hook
   scan, lowers hooks (`offline_hooks`: rewrites `HookGen`-style On_/IL_ hook registrations into explicit
   detours/IL edits with Cecil; `il_lowering`: lowers MonoMod `ILContext` manipulators into static edits with
   slot binding rules; runs the manipulator through a collectible `AssemblyLoadContext` on the host to record
   its IL edits, then emits them as Cecil edits in the target). No assembly is changed after AOT compilation;
   materialized methods are rescanned before final hook identities are baked.
5. **AOT + link** (`scripts/tmod/build_tmod_modset_nro.py`): per-variant compile of `tModLoader.dll`, `FNA.dll`,
   mod assemblies + `extra_aot` (`NxCrypto`, `NVorbis`, `MP3Sharp`, `ReLogic`, `System.Linq`,
   `System.Text.RegularExpressions`, `System.Collections.Concurrent`), LLVM for `llvm_modules`, `MONO_INLINELIMIT=60`
   via `aot_inline_limits`, reuse of framework AOT objects whose `compiler_input_sha256` matches, header, launcher
   patching (`main_tmod.c`, `heap_split.c`, `nx_input.c` with `MONO_NX_SWKBD`, `--wrap=SDL_GameControllerGetButton`,
   `--wrap=SDL_PollEvent`), link with `link-arguments.txt`, NACP+icon, SD payload with `.tmod`s matching the AOT
   modules, `verify_aot_dependencies.py` MVID check, receipt.
6. `Terrabuilder`'s `docs/porting-fna-games.md` §4 gives the generic checklist: inventory runtime-referenced
   modules including reflection/mod loading; apply only necessary IL changes to staged copies and fail when
   expected source methods/IL changed; AOT each staged assembly; apply LLVM selectively; bind object to
   assembly identity and verify MVID before linking; confirm launcher registers every AOT module and reaches
   entrypoint; test reflection and late-bound paths explicitly.

### 6.7 Suggested mapping to StardewMAPI-nx's C# builder

| terrabuilder stage/pattern | Our equivalent (C# host, .NET 11) | Notes |
| --- | --- | --- |
| `containers.py` (engine, digest-pinned image, rootless user mapping) | `IContainerEngine` abstraction: detect Docker/Podman (Windows: Docker Desktop with WSL2; or `wsl -d <distro> docker`) | Windows host cannot use `os.getuid`/`--userns`; Docker Desktop bind mounts must use paths shared with the VM; pass `-w /mono-nx`; image digest pinned |
| `toolchain.py` manifest/verify + `toolchain --bundle/verify/pack` | `ToolchainManifest` + per-component SHA-256 + `verify` + download/unpack with pinned top-level SHA-256 | Reuse the pinned upstream artifacts (§2.3) as *downloads*, or vendor a terrabuilder-style bundle we host ourselves; note licensing of terrabuilder bundle contents |
| `stage_cached`/`write_stamp`/`.pending`/`flock`/`image_id` | Content-addressed stage cache under `<workdir>/stamps/<stage>.json`; atomic writes; named mutex/file lock; container image ID in key | Deterministic outputs matter: Mono AOT objects are *not* reproducible (random 16-byte AOT ID, uninitialized padding) so don't key on AOT object hashes across machines |
| `patch_vanilla`/`patch_fna`/`tmod/nxfix`/`hook_scan`/`offline_hooks`/`il_lowering` | SMAPI analyzer + Harmony patch scanner/lowerer + Stardew/MonoGame platform IL patchers (Cecil), each verifying expected signatures/IL and emitting a receipt | The hard part of our project; terrabuilder shows the pattern (verify shapes, refuse or list unsupported, bake hooks offline) but its patchers are Terraria-specific |
| `compile_terraria_aot.py` + `PrepareAot.cs` | AOT stage runner: inventory assemblies, MVID/hash manifest, run `mono-aot-cross` (LLVM selectively), parse ELF tables & `image_table`, emit header | Could be reimplemented in C#; the Python script is a precise spec of checks |
| `build_framework_aot.py` / `framework-aot` component | Prebuilt CoreLib (+selected framework) AOT objects; reuse when input SHA/MVID match; rebuild CoreLib pools if needed | Decide whether to ship our own `framework-aot` bundle (CoreLib AOT for net9.0 libnx) |
| `link_nro.py` + `compile_main.sh` + `aot-method-tables.{ld,specs}` + `link-arguments.json` | Link stage with our own launcher (`main.c` for Stardew: Vulkan/NVK/SDL2 env, assembly paths, save dirs, NIFM, GC params) and our own link-arguments JSON | The specs/ld trick and `@AOT@` ordering are directly reusable; remove FNA3D/FAudio/Mesa-EGL, add NVK/Vulkan/MonoGame native pieces |
| `pack_terraria_romfs.py` `write_external_config` | SD payload writer: `config.ini` + `icudt77l.dat` + NRO | Our config.ini needs our `default_assembly`, `assembly_dir`, save paths |
| `receipt.json`, `native-build.json`, `launcher-build.json`, `build-manifest.json` | Build receipts with NRO sha256, object hashes, toolchain digests, per-mod MVIDs | Needed for hardware test reproducibility (terrabuilder's `docs/testing.md` reporting checklist) |
| `installer.py` guided wizard / `doctor` | `stardewmapi-nx doctor`, later guided build | `machine_checks` list is a ready checklist: engine, image, toolchain, disk, RAM |

### 6.8 Windows-host notes (terrabuilder is Linux/WSL-first)

- terrabuilder's host code uses `fcntl.flock` (`file_lock`), `flock` binary (`heavy=True`), `grp`, `os.getuid`,
  `/proc/meminfo`, `xz`, `tarfile` symlink handling (Podman/Docker bind mounts need POSIX symlinks), and WSL
  path translation in `terrabuilder.cmd`. A Windows C# host must either run the whole pipeline inside WSL/Docker
  and keep the host a thin CLI, or implement: Windows named locks, `docker` CLI calls with Docker Desktop
  bind-mount syntax, POSIX path mapping to `/build`, and container-side `--user` handling (rootless vs rootful).
- Docker Desktop bind mounts of `C:\...` paths work for `-v` when the drive is shared; output files are then
  owned by the container user (`containers.user_args` logic matters less for Docker Desktop which maps the
  invoking user, but `--user` may still be needed).
- The devkitPro image is Linux x86-64 only; no arm64 host images are referenced by these repos.

---

## 7. Licenses and restrictions

| Work | License | Evidence |
| --- | --- | --- |
| `exelix11/mono-nx` | **MIT** ("Copyright (c) 2025 exelix") | `mono-nx:LICENSE` |
| `JohnUzoka/mono-nx` (`fna-support`) | **MIT** (fork keeps exelix's LICENSE) | `johnuzoka-mono-nx:LICENSE` |
| `JohnUzoka/dotnet_runtime` fork | MIT (dotnet/runtime is MIT); fork has no separate license file seen; patches are under dotnet/runtime's MIT | `terrabuilder:THIRD_PARTY_NOTICES.md` row "dotnet/runtime (Mono)" |
| `exelix11/dotnet_runtime` (`libnx` branch) | MIT (fork of dotnet/runtime) | mono-nx README; not separately checked |
| `JohnUzoka/terrabuilder-nx` **repo itself** | **No LICENSE file, no SPDX header** — default copyright (all rights reserved) for its own code/docs/scripts | `Test-Path LICENSE` = False; `git ls-files` has only `licenses/*` (third-party texts) and `THIRD_PARTY_NOTICES.md` |
| Third-party components listed by terrabuilder | FNA Ms-PL; FNA3D/FAudio/MojoShader Zlib; SDL2 Zlib; Mesa MIT; libdrm MIT; libnx ISC; ICU Unicode-3.0; LLVM Apache-2.0 WITH LLVM-exception; Mono.Cecil MIT; MonoMod MIT; tModLoader MIT; zlib Zlib; libpng libpng; libjpeg-turbo BSD-3/IJG/Zlib; libwebp BSD-3; glad MIT; devkitA64 GCC GPL-3.0-or-later WITH GCC-exception-3.1 (compiler not distributed), newlib BSD-style | `terrabuilder:THIRD_PARTY_NOTICES.md`; texts in `terrabuilder:licenses/` (includes `GPL-3.0.txt`, `GCC-Runtime-Library-Exception.txt`, `mono-nx-LICENSE.txt`, …) |

**Restrictions / obligations to respect:**

1. **Do not copy terrabuilder-nx source, docs, or scripts into StardewMAPI-nx** (MIT) without the author's
   permission. Reuse architecture, interfaces, naming, and facts; re-implement code (the Python scripts and C#
   patchers included). If we want to depend on it, ask for a license or keep it as an external optional tool.
2. mono-nx and the mono-nx fork are MIT: copying requires copyright + permission notice. exelix's README asks:
   "this is an unsupported port, do NOT open issues on the real dotnet/runtime".
3. Distribution of built NROs or toolchain bundles must ship notices/licenses for linked components: Mono/BCL
   (MIT), ICU (Unicode-3.0 — notice required), libnx (ISC), SDL2 (Zlib), Mesa (MIT), LLVM (Apache-2.0 with
   exception), FNA/FNA3D/FAudio/MojoShader (Ms-PL / Zlib), zlib/libpng/libjpeg-turbo/libwebp/glad. The
   terrabuilder toolchain bundle carries `notices/THIRD_PARTY_NOTICES.md`, `CREDITS.md`, `licenses/`; a bundle
   we publish must include the analogous set for whatever we ship.
4. Game files, mods, saves, and user logs must stay out of the repository and release assets (terrabuilder
   `.gitignore` blocks `*.nro *.nso *.nacp *.elf *.dll *.exe *.xnb *.o *.a icudt*.dat`, game folders, logs;
   README: "This repository contains no game files", packages from `Mods/` only go into the user's own build).
5. The `toolchain-artifacts/facades/*.dll` are build-52 dotnet/runtime outputs (MIT) — if we redistribute
   anything from the terrabuilder bundle, include the MIT notice for dotnet/runtime.
6. Homebrew legal position (Nintendo, Atmosphère, homebrew NROs) is the same as our README states; nothing in
   these repos grants rights to Nintendo IP, console keys, or game data. Not legal advice.

---

## 8. Reusable paths / URLs quick reference

**Upstream repositories**

- <https://github.com/exelix11/mono-nx> (MIT; master `285b277d`)
- <https://github.com/JohnUzoka/mono-nx> (MIT; `fna-support` `8be547c1`)
- <https://github.com/JohnUzoka/terrabuilder-nx> (no license; `main` `2ecd8625`)
- <https://github.com/exelix11/dotnet_runtime> branch `libnx`; <https://github.com/JohnUzoka/dotnet_runtime> branch `terrabuilder-nx` (`7f043851`)

**Prebuilt artifacts**

- mono-nx SDK rel-3: `https://github.com/exelix11/mono-nx/releases/download/rel-3/mono-nx-sdk-linux-x64.zip`
  — SHA-256 `3248d136503e50af337b0ba373771d471fb48a85bf777b5010e570f47de2c098`, 71,924,144 B
- exelix rel-3 SD demo pack: `sd_files.zip` — `0df7a0ade0a367cddd190c932de7c09bb4d4bec085598bfda58e2d92eec4f625`
- terrabuilder toolchain 2026-11-01: `https://github.com/JohnUzoka/terrabuilder-nx/releases/download/toolchain-2026-11-01/terrabuilder-toolchain-2026-11-01.tar.xz`
  — SHA-256 `952ef74b0e346e635c10bf58dde64ab66235eeb78ce1dc670d06dfc749802a87`, 287,313,340 B
- Build image: `docker.io/devkitpro/devkita64:20260219@sha256:1fc388c3a0d34bd2045a6dadcb1020e069d5f876a187fd705de14b4440c00282`

**Key files (for re-reading)**

- `mono-nx:README.md`, `Dockerfile`, `env.sh`, `build_mono.sh`, `gather_sdk.sh`, `copy_sd_files.sh`, `github_actions_build.sh`
- `mono-nx:notes/writeup.md` (porting, interpreter, JIT/W^X, networking, paths, cooperative suspend),
  `notes/writeup-part2.md` (TLS slots, fake mmap, AOT/direct-pinvoke, process-exit/thread stacks, debugger),
  `notes/aot.md` (AOT build steps, `STATIC_MONO_SYM`, size), `notes/interpreter.md`
- `mono-nx:native/aot/{Makefile, build_aot.sh, source/main.c, romfs/aot_config.ini}`
- `mono-nx:native/interpreter/{Makefile, source/main.c}`
- `mono-nx:native/shared/{core.c, core.h, heap.c, dl_shim.c, dl_shim_base.h, dl_shim_dotnet.c, dl_shim_libnx.c, io_util.c, io_shims.c}`
- `mono-nx:icu/build_icu.sh`, `sd_files/mono/config.ini`, `managed/managed_build.sh`, `managed/example/example.csproj`
- `mono-nx-fork:native/shared/{dl_shim.c, dl_shim_stubs.c}`
- `terrabuilder:README.md`, `docs/architecture.md`, `docs/BUILDING.md`, `docs/porting-fna-games.md`, `docs/testing.md`,
  `docs/tmodloader-optimization-runbook.md`, `THIRD_PARTY_NOTICES.md`, `toolchain.lock.json`
- `terrabuilder:terrabuilder_pkg/{cli.py, toolchain.py, containers.py, installer.py}`
- `terrabuilder:scripts/compile_terraria_aot.py`, `scripts/prepare_aot/PrepareAot.cs`, `scripts/build_framework_aot.py`,
  `scripts/rebuild_corelib_aot.py`, `scripts/tmod/build_tmod_corelib_aot.py`
- `terrabuilder:scripts/native/{link_nro.py, compile_main.sh}`, `scripts/launcher/build_launcher.py`
- `terrabuilder:native/interpreter/{link-arguments.json, aot-method-tables.ld, aot-method-tables.specs, source/main.c}`
- `terrabuilder:native/shared/{nx_input.c, nx_audio.c, nx_profiler.c, nx_gpu_timing.c, nx_runtime_config.h, dl_shim_FNA3D.c, dl_shim_FAudio.c, dl_shim_SDL3.c}`
- `terrabuilder:native/patches/{mono-aot-alc-resolve.patch, mono-coop-managed-allocator.patch, mono-switch-table-data-memory.patch, runtime-release-sockets-console.patch, mesa-20.1.0-switch-glthread.patch, mesa-20.1.0-switch-gpu-wait.patch}`
- `terrabuilder:scripts/pack_terraria_romfs.py`, `scripts/build_native_deps.sh`, `scripts/gen_dl_shim.sh`
- `terrabuilder:scripts/release_bcl/{build_release_managed.sh, build_runtime_release.sh, build_llvm_cross.sh, verify_artifact.py, verify_native_llvm.py, build_v72.py, dwarf_layouts.py}`
- `terrabuilder:scripts/toolchain/{Containerfile, build_from_source.py}`, `scripts/mesa/{Containerfile, build_mesa.sh}`
- `terrabuilder:scripts/tmod/runtime/{README.md, assemble.py, component-files.json}`,
  `scripts/tmod/build_tmod_modset_nro.py`, `scripts/tmod/launcher/{link-arguments.txt, heap_split.c, main_tmod.c}`,
  `scripts/tmod/verify_aot_dependencies.py`, `scripts/tmod/hook_scan/Program.cs`, `scripts/tmod/il_lowering/Program.cs`,
  `scripts/tmod/offline_hooks/Program.cs`, `scripts/tmod/prepare_modset.py`
- `terrabuilder:scripts/patch_vanilla/{README.md, run.py, *.cs}`, `scripts/tmod/base_dlls.py`
- `terrabuilder:native/tests/*` (host regressions)

---

## 9. Risks, gaps, and things not verified

1. **License of terrabuilder-nx.** No LICENSE in the repo; only third-party notices. Cannot copy its code into
   our MIT repository. Mitigation: clean-room reimplementation from this spec; contact the author for a
   license if direct reuse is desired.
2. **Toolchain bundle provenance/size.** The prebuilt terrabuilder toolchain (274 MiB) contains `tmod-runtime`
   built from `1951b2f` (no coop-managed-allocator patch) plus `runtime`/`aot-compiler`/`framework-aot` built
   from `7f043851`+2 patches. Mixing `tmod-runtime` and the normal `runtime` in one NRO is not done by the
   scripts; pick one runtime consistently (for Stardew, the from-source `runtime` + `aot-compiler` +
   `framework-aot` components are the consistent set).
3. **Prebuilt framework-aot is fixed.** Only CoreLib, `System.Text.RegularExpressions`,
   `System.Collections.Concurrent` are AOT'd with the recorded pool sizes; everything else is interpreter
   fallback unless added with `--extra-module`/rebuild. A heavily generic/modded Stardew could exhaust
   CoreLib trampoline pools → rebuild CoreLib AOT with larger pools (`build_framework_aot.py`/
   `rebuild_corelib_aot.py` pattern) and re-verify.
4. **±128 MiB CALL26 reach.** Large AOT module sets (mods!) can exceed it even with the linker script; LLVM
   shrinks code ~30%, trimming shrinks further, or leave modules interpreted. Numbers known only for Terraria
   (~110.8 MiB non-LLVM, 97.4 MiB LLVM). No solution in these repos for exceeding 128 MiB other than reducing
   code.
5. **LLVM AOT cost.** Hours for tens of thousands of methods and high RAM (15 GB machine, run alone); no
   reprocessing shortcuts except selective `--llvm-module` policy and reuse of framework objects. Stardew +
   MonoGame + SMAPI/mods sizes are unmeasured here.
6. **No interpreter-free answer to Reflection.Emit / dynamic Harmony patches.** terrabuilder solves its mod
   set with an offline hook scanner/lowering pipeline specific to tModLoader's `TerrariaHooks`/MonoMod hooks;
   SMAPI's Harmony (Prefix/Postfix/Transpiler/Finalizer, runtime patching by attribute or `harmony.Patch`)
   would need an analogous offline analysis/lowering — a substantial project risk not covered by these repos.
   Whether `MONO_AOT_MODE_INTERP` can interpret `DynamicMethod`/Reflection.Emit IL is unconfirmed.
7. **Render/graphics stack mismatch.** terrabuilder's toolchain targets OpenGL via Mesa 20.1 + FNA3D; it has
   no Vulkan/NVK, no MonoGame DesktopVK, no libvulkan. Its Mesa is built with a deliberately older devkitA64
   (20250728) because newer toolchains produced ~2x slower GPU code — any NVK/Vulkan work should check the same
   issue. The `mesa` and `native-deps` toolchain components are not reusable for a Vulkan path; `sdk`,
   `runtime`, `aot-compiler`, `framework-aot`, `dotnet`, `cecil`, `facades`, `mono-nx-native`, `notices` are.
8. **from-source toolchain build is unverified end-to-end.** terrabuilder docs state: "A clean-machine
   from-source toolchain build has not been run end to end" (written 2026-10/11). Rely on the prebuilt bundle
   or the individual recipes; budget time for surprises if building our own from the lock.
9. **Windows host.** terrabuilder's CLI does not run on Windows natively (WSL2 launchers). Our .NET 11 host
   needs its own container-engine/path/locking layer; Docker Desktop/WSL2 volume performance and file ownership
   are the practical risks; devkitA64 image is x86-64 Linux only.
10. **Mono AOT outputs are not reproducible** (random 16-byte AOT ID, padding); only launcher objects were made
    byte-identical by pinning image/workdir. Do not key caches on AOT object bytes across rebuilds.
11. **Firmware/libnx coupling.** The prebuilt SDK/runtime were built against devkitA64 20260219 (GCC 15.2,
    libnx 4.12); mono-nx's fake TLS/fake mmap hacks depend on libnx internals (heap init symbol override
    `__libnx_initheap`, TLS slot count after firmware 21.0). Toolchain upgrades likely require rebuilding the
    mono/dotnet side (exelix: "I don't think it will work across toolchain updates").
12. **Applet mode / memory.** NROs with split heap and Mesa fail in applet mode; every build forces full
    application mode (title takeover). Testing requires Atmosphère + hbmenu; emulators diverge (networking
    aborts, memory caps, IPC `OutOfResource` after ~20,000 GPU mappings in Ryujinx).
13. **`mono_runtime_logging`/stdio redirection conflicts.** `force_console_init` and SDL2/OpenGL cannot
    coexist (console must be disposed first); logging to `/mono/log.txt` appends across launches.
14. **DevkitPro image ENTRYPOINT ignores args** unless `--entrypoint` is overridden; forgetting this produces
    silent no-op containers.
15. **Unverified in this research:** exact `mono_aot_register_module` ABI beyond "value is a pointer to
    `MonoAotFileInfo`"; precise semantics of the `interp` AOT option; whether `MONO_INTERP_OPT` excludes
    super-instructions because of a specific crash; DynamicMethod/Reflection.Emit under interpreter; the
    terrabuilder `launchers` vs `builder` release tag naming (README links `launchers`, API lists `builder`);
    whether the CLI passes `--network=none` to containers; the contents of the prebuilt bundle's
    `manifest.json` (we did not download the 274 MiB asset).

---

## 10. How to reproduce this research

```powershell
$root = "C:\Users\DreadLord\AppData\Local\Temp\opencode\mono-nx-research"
New-Item -ItemType Directory -Force -Path $root | Out-Null
git clone --depth 1 https://github.com/exelix11/mono-nx "$root\exelix11-mono-nx"
git clone --depth 1 https://github.com/JohnUzoka/mono-nx "$root\johnuzoka-mono-nx"
git -C "$root\johnuzoka-mono-nx" fetch --depth 1 origin fna-support
git -C "$root\johnuzoka-mono-nx" checkout -b fna-support FETCH_HEAD
git clone --depth 1 https://github.com/JohnUzoka/terrabuilder-nx "$root\johnuzoka-terrabuilder-nx"
```

Release asset digests come from `https://api.github.com/repos/<owner>/<repo>/releases` (field `digest`).
