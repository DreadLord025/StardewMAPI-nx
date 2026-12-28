# Forks and upstream projects

StardewMAPI-nx builds on the Mono runtime port to the Switch homebrew toolchain and on a set of open homebrew
components. Our improvements to the foundation are published as proper GitHub forks that keep the original authors'
history, attribution and licenses intact.

This page lists the forks, what changed and why, how they relate to this repository, the SDK releases we publish, and
the credits/upstream links.

---

## Our published forks and releases

| Fork / release | Upstream | Branch / commit / tag | What it contains |
| --- | --- | --- | --- |
| [`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx) | [`exelix11/mono-nx`](https://github.com/exelix11/mono-nx) (MIT) `master` @ `285b277` | `master` @ `31c37ea` (11 commits on top of upstream; the only branch) | Fork README and notes; constrained-heap split; unbuffered file log and non-truncating `io_debugf`; `strftime` templates + collision suffix for `file_io_redirect` (`log_path.c/.h`); INI fixes (`enable_debug_server`, `runtime_logging`); `CONFIGURATION=Debug|Release` and `LLVM=1` (LLVM 19 AOT compiler) build support; `patches/runtime/0001..0004` for `dotnet_runtime`; Dockerfile/workflow updates; README sections for both SDK releases and their full-game hardware validation. |
| **Release [`sdk-release-v9023`](https://github.com/DreadLord025/mono-nx/releases/tag/sdk-release-v9023)** (on `DreadLord025/mono-nx`) | — | tag `sdk-release-v9023` → `675bcfb`; built from `DreadLord025/dotnet_runtime` `libnx-v9.0.23` @ `4ccf7cb0d` | `.NET 9.0.23` Release + LLVM 19 SDK. Assets: `mono-nx-sdk-linux-x64-release.zip` (119,094,436 B, SHA-256 `e195962a…`), `SHA256SUMS`, `mono-nx-sdk-linux-x64-release.files.sha256`. |
| **Release [`sdk-release-net10`](https://github.com/DreadLord025/mono-nx/releases/tag/sdk-release-net10)** (on `DreadLord025/mono-nx`) | — | tag `sdk-release-net10` → `675bcfb`; built from `DreadLord025/dotnet_runtime` `libnx-net10` @ `3d5179750` | **Default** (2026-12-23). `.NET 10.0.16` LTS Release + LLVM 19 SDK. Assets: `mono-nx-sdk-net10-linux-x64-release.tar.gz` (127,659,627 B, SHA-256 `b38c0abf…`), `SHA256SUMS`. |
| [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime) | [`exelix11/dotnet_runtime`](https://github.com/exelix11/dotnet_runtime) (which forks [`dotnet/runtime`](https://github.com/dotnet/runtime), MIT) | `libnx` @ `4c1e33df9f` (default; upstream runtime + fork `README.md` and `FORK_NOTES.md` only); `libnx-v9.0.23` @ `4ccf7cb0d` (annotated tag `sdk-release-v9023`, tag `v9.0.23` = `9d2830390`); `libnx-net10` @ `3d5179750` (annotated tag `sdk-release-net10`, tag `v10.0.16` = `e90aefe1c`) | Fork README (purpose, branches, SDKs, validation, pros/cons, credits). `libnx-v9.0.23`: .NET **v9.0.23** servicing merge (0 conflicts) + 7 runtime fixes from JohnUzoka/terrabuilder-nx + 3 patches. `libnx-net10`: .NET **10.0.16** LTS libnx port (18 conflict files resolved + 7 terrabuilder fixes + coop allocator/strftime + .NET 10 build/boot fixes + `libnx-net10/` build recipe). `FORK_NOTES.md`: port architecture, fixes, SDK validation, .NET 10 port, LLVM recipe, limitations, credits. |

### Release SDK `sdk-release-v9023` (.NET 9.0.23, legacy opt-in — `build_release_sdk_image.sh --release v9023`)

- **Release page:** <https://github.com/DreadLord025/mono-nx/releases/tag/sdk-release-v9023>
- **Assets:**
  - `mono-nx-sdk-linux-x64-release.zip` — 119,094,436 B, 492 files, SHA-256
    `e195962ae57bb8e2f69b272b33805430e3a9b691d1f56948681d1ef60553ca26` (GitHub asset digest
    `sha256:e195962a…` verified). Download URL:
    `https://github.com/DreadLord025/mono-nx/releases/download/sdk-release-v9023/mono-nx-sdk-linux-x64-release.zip`
  - `SHA256SUMS` (101 B, `e195962a…  mono-nx-sdk-linux-x64-release.zip`),
    `mono-nx-sdk-linux-x64-release.files.sha256` (73,920 B, per-file checksums).
- **Source:** runtime from `DreadLord025/dotnet_runtime` branch `libnx-v9.0.23` @ `4ccf7cb0d` (tag `sdk-release-v9023`);
  scripts from `DreadLord025/mono-nx` (`CONFIGURATION=Release LLVM=1 ./build_mono.sh`, `CONFIGURATION=Release ./gather_sdk.sh`).
- **Contents:** rel-3 layout with `Release` paths — ICU 77.1 (`icudt77l.dat`), `System.Private.CoreLib.dll` + Mono
  headers, 168 framework DLLs (Release), `Mono.Linker/Release/net9.0`, native static libs, Release
  `libmonosgen-2.0.a` (9.0.23), zlib, and `linux.x64.Release/cross/linux-x64/libnx-arm64/` with `mono-aot-cross`
  (Mono 9.0.23.0, `LLVM: yes(1900)`, cooperative suspend), `opt` + `llc` (LLVM 19.1.0), `libc++.so.1`, `libc++abi.so.1`.
- **Validation** (details: [`docs/research/mono-sdk-release.md`](research/mono-sdk-release.md)):
  - release rebase conflict-free (post-merge port diff still the 97 libnx port files; all 8 added files byte-identical);
  - drop-in for `stage_aot.sh` (smoke rc=0; ILLink, BCL patch applied to Release `System.Private.Xml.dll`, AOT
    31,343/31,769 methods);
  - hello-world AOT + link + NeXium boot vs rel-3 SDK: NRO 61,465,060 → 55,476,196 B (**−9.74 %**), ELF `.text` **−13.3 %**,
    AOT objects **−21.0 %**, Release framework DLLs −18.39 %; runtime reports `9.0.23`;
  - LLVM `--aot=llvm` module trials: `.text` −19.4 % (`System.Private.Xml`), −23.2 % (`ContentReaders`);
  - **validated downstream on real Switch V2** (default toolchain of this repo, `MONO_NX_CONFIG=auto`): full
    82-module Stardew Valley 1.6.15 + SMAPI 4.5.2 + NPCMapLocations build with LLVM AOT + Mono AOT dedup — AOT
    `.text` 60,233,244 B vs 102,417,784 B for the standard AOT build (−41 %), ELF `.text` 70,903,696 B vs
    113,086,544 B, NRO 144,694,928 B vs 202,124,944 B, CALL26 headroom 65,494,504 B vs 21,798,656 B; NeXium 60 Hz
    with `Loaded 1 mods`; hardware first load 15 s / reload 10.5 s / save ~0.7 s, 60 FPS in farm vegetation (range
    38.9–67.9 observed) and JSON `SJ01` save/load working. Details: `docs/research/mono-sdk-release.md`,
    `docs/research/save-format-implementation.md`, `final-builds` evidence in the working notes. `stage_link.sh`
    auto-detects Release (`MONO_NX_CONFIG=auto`).
  - The `.NET 10 LTS` branch (`libnx-net10`) is the repo default (2026-12-23): full game/SMAPI Docker
  build validated (NRO 147,102,828 B, CALL26 headroom 58.4 MiB); hardware validation in progress
  (`docs/research/dotnet10-status.md`). The details below are the SDK/branch record.
    validation are still pending.

### Release SDK `sdk-release-net10` (.NET 10 LTS)

- **Release page:** <https://github.com/DreadLord025/mono-nx/releases/tag/sdk-release-net10>
- **Assets:**
  - `mono-nx-sdk-net10-linux-x64-release.tar.gz` — 127,659,627 B, SHA-256
    `b38c0abfaf1c79211c74188ccee32bc3ba4596a8c949c25c44c10c1257f24830` (GitHub asset digest `sha256:b38c0abf…`
    verified). Download URL:
    `https://github.com/DreadLord025/mono-nx/releases/download/sdk-release-net10/mono-nx-sdk-net10-linux-x64-release.tar.gz`
  - `SHA256SUMS` (109 B, `b38c0abf…  mono-nx-sdk-net10-linux-x64-release.tar.gz`).
- **Source:** runtime from `DreadLord025/dotnet_runtime` branch `libnx-net10` @ `3d5179750` (annotated tag
  `sdk-release-net10`), built with the `libnx-net10/` recipe in that branch (Docker: rel-3 image + `clang-19 lld-19
  libclang-19-dev llvm-19` + .NET SDK 10.0.115).
- **Contents:** rel-3 layout with `net10.0` / `Release` paths — ICU 77.1 (`icudt77l.dat`), `mono/libnx.arm64.Release/`
  (`System.Private.CoreLib.dll` 4,983,296 B + Mono headers), `runtime/net10.0-libnx-Release-arm64/` (171 framework
  DLLs, 16,640,512 B), `Mono.Linker/Release/net10.0/illink.dll`, native static libs (`libSystem.Native.a`,
  `libSystem.Globalization.Native.a`, `libSystem.IO.Compression.Native.a` 44 KB + separate `libbrotlienc.a`,
  `libbrotlidec.a`, `libbrotlicommon.a`, `libz.a`), `libmonosgen-2.0.a` (50,941,294 B) + mono component libs, and
  `linux.x64.Release/cross/linux-x64/libnx-arm64/` with LLVM-enabled `mono-aot-cross` (Mono 10.0.16.0,
  `LLVM: yes(1900)`), `opt` + `llc` (LLVM 19.1), `libc++.so.1`, `libc++abi.so.1`.
- **Validation** (details: [`docs/research/mono-dotnet10-port.md`](research/mono-dotnet10-port.md)):
  - `net10.0` hello NRO (56,337,892 B) builds (ILLink + AOT 7/7 modules + link) and boots in NeXium 0.1.0:
    `Are we on switch? True`, **`Runtime: 10.0.16`**, clean exit;
  - `patch-bcl` on the .NET 10 Release `System.Private.Xml.dll`: `Status: Applied, verified=True` (no BCL patch
    re-port needed);
  - LLVM `--aot=llvm` on `hello.dll`: `Compiled: 1320/1320`, object `.text` 403,748 B vs 727,372 B plain (−44.5 %,
    object-level only);
  - `libmonosgen-2.0.a` `.text` 2,378,884 B (rel-3 2,384,388 B) — .NET 10 is an LTS/BCL step, not a native speed lever;
  - **not yet run:** full Stardew/SMAPI/ModContent ILLink → AOT → link → NRO build and NeXium boot on net10, real Switch
    hardware, interpreter/Mono JIT, ILLink Release on game roots, LLVM sidecar link/boot, custom-ALC
    (`mono-aot-alc-resolve` is reverted on `libnx-net10`). Consumer path changes are listed in the research doc §6
    (`stage_aot.sh`, `src/native/Makefile`, `Containerfile.toolchain`, `native/mgruntime/smoke`).

### `DreadLord025/mono-nx` — fork of `exelix11/mono-nx`

- **URL:** <https://github.com/DreadLord025/mono-nx>
- **PR-ready branch:** `master` — compare against upstream:
  <https://github.com/exelix11/mono-nx/compare/master...DreadLord025:mono-nx:master>. The former
  `switch-improvements` branch pointed to the same commit and was deleted; `master` is the only branch.
- **Commits (oldest first):**
  1. `dd43c83` `native: give libnx 2/3 of constrained heaps (<= 2 GiB)` — full-memory heaps (~3.1 GiB) keep the upstream
     50/50 split; constrained heaps (`<= 2 GiB`: applet mode, hbmenu heap override, emulators) give newlib/libnx 2/3
     and Mono 1/3 so native graphics/audio memory (Mesa/NVK, FAudio, SDL) fits.
  2. `6a01c27` `native: unbuffered file log and non-truncating io_debugf` — `setvbuf(_IONBF)` on the redirected log so
     the tail survives `svcExitProcess`/`abort`/`g_error`; `io_debugf` grows to a heap buffer instead of truncating
     at 512 bytes.
  3. `9f95af9` `native: fix INI parsing for enable_debug_server and runtime_logging` — bool parse for
     `enable_debug_server`; `runtime_logging` joined to the `else if` chain.
  4. `1d3006a` `native: strftime templates and collision suffix for file_io_redirect` — `file_io_redirect` accepts
     `strftime` tokens (e.g. `/mono/logs/mono-%Y%m%d-%H%M%S.log`), collision suffix `-2`, `-3`, ...; adds
     `native/shared/log_path.c/.h`; documents the option in both `config.ini` templates.
  5. `756b460` `build: CONFIGURATION=Debug|Release support and runtime patches` — `CONFIGURATION` passed to every
     dotnet `build.sh` call, artifact paths, Makefiles, `build_aot.sh`, workflow input; SDK staging to
     `sdk_build-release/` / `mono-nx-sdk-linux-x64-release.zip`; adds `patches/runtime/0001-release-build-sockets-console.patch`
     (Release `SocketAsyncEngine.Libnx.cs` `#if DEBUG` guard, from JohnUzoka/terrabuilder-nx) and
     `patches/runtime/0002-mono-log-libnx-strftime-portable.patch` (newlib `strftime` has no `%F`/`%T`).
  6. `18b0df1` `docs: fork README and launcher/build/AOT notes` — fork README and `notes/launcher.md`, `notes/build.md`,
     refreshed `notes/aot.md`, `notes/interpreter.md`, `notes/testing.md`.
  7. `1083f72` `build: LLVM=1 host AOT compiler build, patches 0003/0004, clang-19/lld-19/llvm` — `LLVM=1` builds the
     host `mono-aot-cross` with `MonoAOTEnableLLVM=true /p:Compiler=clang-19`; `gather_sdk.sh` stages `opt`, `llc`,
     `libc++.so.1`, `libc++abi.so.1` and checks `LLVM: yes`; patches `0003-sgen-llvm-coop-managed-allocator.patch`
     and `0004-aot-alc-resolve.patch` (from terrabuilder-nx); Dockerfile installs `clang-19 lld-19 llvm`; workflow
     `llvm` input; patches already committed in the checkout are skipped.
  8. `2a6a804` `docs: document LLVM=1 build, patches 0003/0004 and the sdk-release-v9023 SDK` — README Release SDK
     section + LLVM rows, `notes/build.md` LLVM/tested-recipe sections, `notes/aot.md` update.
  9. `675bcfb` `Update README title to remove fork mention` — README title tweak (contributed on the fork).
  10. `deadfb7` `docs(readme): add the .NET 10 LTS SDK release (sdk-release-net10)` — README section for the .NET 10
      LTS SDK release + `dotnet_runtime` branch list; `master` and `switch-improvements` both pointed here.
  11. `31c37ea` `docs(readme): record full-game LLVM AOT + dedup hardware validation; master is the single branch` —
      README validation numbers for `sdk-release-v9023`, removed `switch-improvements` wording.
- **How it relates to this repo:** `src/native/shared/` in StardewMAPI-nx (`heap.c`, `io_util.c`, `core.c`,
  `log_path.c/.h`) carries the same launcher fixes; `src/native/aot_config.ini` uses a dated `file_io_redirect`
  template. The fork is the upstreamable, generalized home of those changes (plus the Release/LLVM build and the
  runtime patch queue). The upstream `notes/writeup*.md` remain in the fork, marked as historical upstream docs.

### `DreadLord025/dotnet_runtime` — fork of `exelix11/dotnet_runtime`

- **URL:** <https://github.com/DreadLord025/dotnet_runtime>
- **Default branch `libnx`** @ `4c1e33df9f` - upstream `exelix11/dotnet_runtime` `libnx` @ `289cdaa5` (the .NET
  9.0.3-era Mono port: base `release/9.0` @ 2025-02-11 `c97d3a41` + 16 libnx commits) plus the fork `README.md` and
  `FORK_NOTES.md` only (docs; no runtime code differs from upstream). The former `fork-docs` branch was merged into
  `libnx` and deleted; never rewritten.
- **`libnx-v9.0.23`** @ `4ccf7cb0d` (annotated tag **`sdk-release-v9023`** → `102fb0f54` → commit `4ccf7cb0d`;
  upstream tag `v9.0.23` = `9d2830390` also pushed for provenance) — the validated base of the Release SDK:
  - merge of upstream `dotnet/runtime` `v9.0.23` (servicing, 2026-11-10; 0 conflicts, merge commit `ff4638a6f`; 631
    files from upstream; `global.json` SDK 9.0.121);
  - 7 runtime fixes cherry-picked with `-x` from `JohnUzoka/dotnet_runtime` `terrabuilder-nx` (John Uzoka):
    `1db9a29f0` AOT-only switch tables skip codeman write aliasing (`mini-runtime.c`), `26cf05075` Release
    `SocketAsyncEngine.Libnx.cs` `#if DEBUG` guard, `b250f87df` fake-mmap absolute-address alignment
    (`mono-mmap-libnx.c`), `cf48e4ceb` emulated TLS NULL-value destructor semantics (`mono-tls.c`), `0b8c4b1ee` +
    `86a279583` interpreter unwind across compiled/interp boundaries (`interp.c`), `6ff6f7d04` POSIX `rename()`
    overwrite semantics + ignore `fchmod` `ENOSYS` in `File.Copy` (`pal_io.c`);
  - 3 extra patches: `1209e9536` newlib `strftime` numeric format (`mono-log-libnx.c`), `e840c0eba`
    cooperative-suspend managed allocator + LLVM `dmb ishst` store-store barrier (`sgen-client-mono.h`,
    `mini-llvm.c`; from terrabuilder's `mono-coop-managed-allocator.patch`), `4ccf7cb0d` AOT module assembly
    references resolve in the loading ALC (`aot-runtime.c`; from terrabuilder's `mono-aot-alc-resolve.patch`).
  - diff vs `v9.0.23`: 101 files, +2,730 / −243; 11 commits ahead of `libnx`.
- **`libnx-net10`** @ `3d5179750` (annotated tag **`sdk-release-net10`** → tag object `1e82b91c9…` → commit
  `3d5179750`; upstream tag `v10.0.16` = `e90aefe1c` pushed for provenance) — the **.NET 10 LTS** libnx port, 11
  commits ahead of `v10.0.16`, diff vs `v10.0.16`: 110 files, +3,157 / −247 (103 code/props + 7 recipe files):
  - `4e8c5a8f5` 3-way merge of the 9.0.3-era `libnx` port (`289cdaa5`, base `c97d3a41`) onto `v10.0.16` (18 conflict
    files resolved: `Directory.Build.props` → `OSArch.props`/`RuntimeIdentifier.props`, `toolchain.cmake`,
    `configureplatform.cmake`, `Microsoft.NETCore.App.Runtime.*.sfxproj`, sockets/NameResolution/Crypto csproj,
    `RuntimeMetrics.cs`, `CoreLib.Shared.projitems`, `mono.proj`, `mono-threads-posix.c`, `apphost/static`,
    `System.Native/CMakeLists.txt`, `pal_networking.c`, `pal_threading.c`, `pal_time.c`, `configure.cmake`; moved
    `offsets-tool.py` auto-merged);
  - 7 runtime fixes cherry-picked from JohnUzoka/terrabuilder-nx (`45d9eb013`..`2372da25b`: AOT-only switch-table
    codeman aliasing, Release sockets `#if DEBUG` guard, fake-mmap absolute alignment, emulated TLS NULL-value
    destructor semantics, interpreter unwind ×2, POSIX `rename()` overwrite + `fchmod` `ENOSYS`);
  - `548fff7bc` cooperative-suspend managed allocator + LLVM `dmb ishst` barrier + newlib `strftime` numeric format;
  - `1a8c66811` .NET 10 portability/build/boot fixes: `System.Net.Sockets` 10.0 API/item-group changes
    (`UnixDomainSocketEndPoint.Unix.cs`, `Interop.SocketEvent.cs`, `SocketAsyncContext` `UnregisterSocket` call,
    literal error string), minipal host/target split (`TARGET_LIBNX && __SWITCH__` guards in `random.c`/`thread.h`),
    `mono.proj` libclang package path + offsets-tool re-run condition, `assembly.c` `assemblies_path` fallback (fixes
    the early AOT dependency-load deadlock on `mono_image_lock(corlib)`); `mono-aot-alc-resolve` reverted on net10;
  - `3d5179750` `libnx-net10/` build recipe (Dockerfile, `build_target.sh`, `build_aot.sh`, `gather_sdk.sh`,
    `rebuild_runtime.sh`, `hello_net10.sh`, README).
- **Fork `README.md`** (added in `24349c06`): replaces the upstream README on the default branch with the fork
  overview - why the fork exists, the 3-branch map, the two prebuilt SDK releases (sources, assets, SHA-256),
  what changed and the benefit, real-hardware validation results, pros/cons/caveats, quick usage, related repos and
  credits.
- **`FORK_NOTES.md`** lives on the default `libnx` branch (added in `4c1e33df9f`): branch map, what the `libnx` port
  is (8 added files, build glue, outputs, build commands), runtime fixes tables, Release builds, .NET 9.0.23
  servicing, .NET 10 LTS (`libnx-net10`) details/validation, LLVM AOT recipe, `sdk-release-v9023` and
  `sdk-release-net10` SDK details/validation, supported configurations, what works / does not work, port caveats,
  migration notes, credits and license.
- **Fork branches (3):** `libnx` (default, upstream + fork README/`FORK_NOTES.md`), `libnx-v9.0.23`, `libnx-net10`.
  The former `fork-docs` branch was merged into `libnx`; no pending branches remain.
- **How it relates to this repo:** `src/native/Makefile` links against the Release SDK paths (`MONO_NX_CONFIG=auto`
  defaults to `Release`; `MONO_NX_TFM=auto` defaults to `net10.0` when present); the default toolchain
  image installs the `.NET 10 LTS` `sdk-release-net10` SDK; the `.NET 9` v9.0.23 SDK
  (`sdk-release-v9023`) stays available as the legacy opt-in (`build_release_sdk_image.sh --release v9023`).
  `docs/research/mono-dotnet10-port.md` §6. `mono-nx`'s
  `patches/runtime/0001..0004` are the same fixes for a plain `libnx` checkout (0001 Release sockets guard, 0002
  strftime, 0003 coop managed allocator, 0004 AOT ALC resolve — 0004 is not used on `libnx-net10`, where that patch is
  reverted); `build_mono.sh` skips patches already committed in the checkout.

---

## Credits and upstream links

The full third-party license list is in [`THIRD_PARTY_NOTICES.md`](../THIRD_PARTY_NOTICES.md); this section names
the projects and people behind the foundation we forked or borrowed from.

| Project / person | Link | Role / credit |
| --- | --- | --- |
| **exelix11** — `mono-nx`, `dotnet_runtime` (`libnx`) | <https://github.com/exelix11/mono-nx>, <https://github.com/exelix11/dotnet_runtime> | Original Mono runtime port to the Switch homebrew toolchain (interpreter, AOT, launcher, SDK, write-ups). Source of both forks (MIT). |
| **JohnUzoka** — `terrabuilder-nx`, `dotnet_runtime` (`terrabuilder-nx`), `mono-nx` (`fna-support`) | <https://github.com/JohnUzoka/terrabuilder-nx>, <https://github.com/JohnUzoka/dotnet_runtime/tree/terrabuilder-nx> | Universal libnx runtime fixes (POSIX rename overwrite, `fchmod` ENOSYS, fake-mmap alignment, TLS destructor semantics, AOT switch-table aliasing, interpreter unwind, Release sockets DEBUG guard), cooperative-suspend managed allocator patch, AOT ALC resolve patch (used on `libnx-v9.0.23`, reverted on `libnx-net10`), Release BCL build and LLVM AOT cross-compiler recipes. |
| **pixelomer** — `mono-nx`, `dotnet-runtime` | <https://github.com/pixelomer/mono-nx>, <https://github.com/pixelomer/dotnet-runtime> | Independent mono-nx LLVM AOT helpers; .NET 10 CoreCLR/RyuJIT + NativeAOT runtime on Horizon (context, not used here). |
| **zxkzxx** — `mono-nx`, `SVPC-NX` | <https://github.com/zxkzxx/mono-nx>, <https://github.com/zxkzxx/SVPC-NX> | Release SDK build, ARM64 JIT experiments; independent Stardew-on-Switch port confirming the constrained-heap ratio. |
| **dotnet / Mono** | <https://github.com/dotnet/runtime>, <https://github.com/mono/mono> | dotnet/runtime, Mono runtime, AOT compiler, CoreLib and BCL (MIT); v9.0.23 servicing and .NET 10.0.16 LTS base; Mono LLVM NuGet packages (`Microsoft.NETCore.Runtime.Mono.LLVM.{Sdk,Tools}`). |
| **MonoGame team**, **Sickhead Games** | <https://github.com/MonoGame/MonoGame> | MonoGame framework and DesktopVK/Vulkan backend. |
| **devkitPro / libnx / switchbrew** | <https://github.com/devkitPro>, <https://github.com/switchbrew/libnx> | devkitA64 toolchain, libnx, newlib glue. |
| **Mesa / NVK**, **SDL2**, **FAudio** | <https://gitlab.freedesktop.org/mesa/mesa>, <https://github.com/libsdl-org/SDL>, <https://github.com/FNA-XNA/FAudio> | Vulkan driver, window/input/audio and XACT audio backend used by the runtime. |
| **benhoyt** — inih | <https://github.com/benhoyt/inih> | INI parser bundled in mono-nx `native/shared/third_party/ini` (BSD-3-Clause). |
| **ocornut / cimgui** | <https://github.com/ocornut/imgui>, <https://github.com/cimgui/cimgui> | Dear ImGui / cimgui used by the upstream mono-nx DL shims and demos. |
| **Unicode / ICU** | <https://github.com/unicode-org/icu> | libicu static build + `icudt77l.dat` data (Unicode License). |
| **LLVM** | <https://llvm.org> | `opt`, `llc`, `libc++.so.1`, `libc++abi.so.1` in the Release SDK (LLVM 19.1.0; Apache-2.0 WITH LLVM-exception, from Microsoft's pinned NuGet packages). |
| **rlaphoenix (hacBrewPack)**, **SciresM (hactool)** | <https://github.com/rlaphoenix/hacBrewPack>, <https://github.com/SciresM/hactool> | NSP packaging and validation tooling (GPL-2.0 / MIT). |

Also see the README credits section for the full list of Stardew Valley / SMAPI / Harmony / emulator / modding
credits.

---

## Status summary

| Item | Status |
| --- | --- |
| `DreadLord025/mono-nx` fork created (fork of `exelix11/mono-nx`) | Done — `master` @ `31c37ea` (11 commits; `switch-improvements` merged/identical and deleted; only branch) |
| `DreadLord025/dotnet_runtime` fork created (fork of `exelix11/dotnet_runtime`) | Done - 3 branches: `libnx` @ `4c1e33df9f` (upstream + fork `README.md`/`FORK_NOTES.md`; `fork-docs` merged and deleted), `libnx-v9.0.23` @ `4ccf7cb0d`, `libnx-net10` @ `3d5179750` |
| mono-nx fork README + internal docs (`notes/launcher.md`, `notes/build.md`, `notes/aot.md`, `notes/interpreter.md`, `notes/testing.md`, config comments) | Done |
| mono-nx fork LLVM build support (`LLVM=1`, patches 0003/0004, Dockerfile/workflow) | Done (`1083f72`, docs `2a6a804`) |
| `libnx-v9.0.23` (Release + .NET 9.0.23 servicing) branch + tag `sdk-release-v9023` on `DreadLord025/dotnet_runtime` | **Done** — @ `4ccf7cb0d` |
| Release SDK `sdk-release-v9023` on `DreadLord025/mono-nx` (zip + `SHA256SUMS` + per-file manifest) | **Done** — release id `491866767`, asset digest verified |
| `libnx-net10` (.NET 10 LTS, v10.0.16) branch + tag `sdk-release-net10` on `DreadLord025/dotnet_runtime` | **Done** — @ `3d5179750` |
| Release SDK `sdk-release-net10` on `DreadLord025/mono-nx` (tar.gz + `SHA256SUMS`) | **Done** — release id `491942057`, asset digest verified |
| dotnet_runtime fork `README.md` (purpose, branches, SDKs, validation, pros/cons, credits) + `FORK_NOTES.md` updates | Done (`24349c06`, `4c1e33df9f` on `libnx`) |
| mono-nx fork README updates (both SDK releases + full-game hardware validation) | Done (`2a6a804`, `deadfb7`, `31c37ea`) |
| `DreadLord025/Switch-Smapi` fork: no-JIT host + AOT-safe Harmony facade + asset-propagation gate + clean exit logging + title-return cache narrowing | Done - `main` @ `562add0` (single branch; `work/asset-propagation-perf` merged and deleted) |
| StardewMAPI-nx merged work branches/worktrees cleanup | Done — only `main` plus the two active agent branches remain; old merged `work/*` deleted |
| Full-game LLVM AOT + dedup SMAPI NSP validated on real Switch V2 | Done — `final-builds` evidence; 60 FPS vegetation, load 15 s/10.5 s, save ~0.7 s |

Last updated: 2026-12-22.
