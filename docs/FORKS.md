# Forks and upstream projects

StardewMAPI-nx builds on the Mono runtime port to the Switch homebrew toolchain and on a set of open homebrew
components. Our improvements to the foundation are published as proper GitHub forks that keep the original authors'
history, attribution and licenses intact.

This page lists the forks, what changed and why, how they relate to this repository, the SDK release we publish, and
the credits/upstream links.

---

## Our published forks and releases

| Fork / release | Upstream | Branch / commit / tag | What it contains |
| --- | --- | --- | --- |
| [`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx) | [`exelix11/mono-nx`](https://github.com/exelix11/mono-nx) (MIT) `master` @ `285b277` | `switch-improvements` @ `2a6a804` (8 commits on top of upstream); `master` @ `675bcfb` (= `switch-improvements` + README title tweak) | Fork README and notes; constrained-heap split; unbuffered file log and non-truncating `io_debugf`; `strftime` templates + collision suffix for `file_io_redirect` (`log_path.c/.h`); INI fixes (`enable_debug_server`, `runtime_logging`); `CONFIGURATION=Debug|Release` and `LLVM=1` (LLVM 19 AOT compiler) build support; `patches/runtime/0001..0004` for `dotnet_runtime`; Dockerfile/workflow updates. |
| **Release [`sdk-release-v9023`](https://github.com/DreadLord025/mono-nx/releases/tag/sdk-release-v9023)** (on `DreadLord025/mono-nx`) | — | tag `sdk-release-v9023` → `675bcfb`; built from `DreadLord025/dotnet_runtime` `libnx-v9.0.23` @ `4ccf7cb0d` | Assets: `mono-nx-sdk-linux-x64-release.zip` (119,094,436 B, SHA-256 `e195962a…`), `SHA256SUMS`, `mono-nx-sdk-linux-x64-release.files.sha256`. Release + LLVM 19 SDK (`.NET 9.0.23`, `mono-aot-cross` `LLVM: yes(1900)`, `opt`/`llc`/`libc++`). |
| [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime) | [`exelix11/dotnet_runtime`](https://github.com/exelix11/dotnet_runtime) (which forks [`dotnet/runtime`](https://github.com/dotnet/runtime), MIT) | `libnx` @ `289cdaa5` (unchanged from upstream, default branch); `libnx-v9.0.23` @ `4ccf7cb0d` (annotated tag `sdk-release-v9023`); `fork-docs` @ `6fd5fc049` (`FORK_NOTES.md`); tag `v9.0.23` = `9d2830390` | `libnx-v9.0.23`: .NET **v9.0.23** servicing merge (0 conflicts) + 7 runtime fixes from JohnUzoka/terrabuilder-nx + 3 patches (newlib `strftime`, coop managed allocator / LLVM `dmb ishst`, AOT ALC resolve). `FORK_NOTES.md`: port architecture, fixes, Release/SDK validation, .NET 10 status, LLVM recipe, limitations, credits. |

### Release SDK `sdk-release-v9023`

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
  - **not yet run:** real Switch hardware, full 81-module mods build against the Release BCL, LLVM sidecar link/boot in
    this SDK version. `src/native/Makefile` needs `MONO_NX_CONFIG=Release` for linking; `stage_aot.sh` works unchanged.

### `DreadLord025/mono-nx` — fork of `exelix11/mono-nx`

- **URL:** <https://github.com/DreadLord025/mono-nx>
- **PR-ready branch:** `switch-improvements` — compare against upstream:
  <https://github.com/exelix11/mono-nx/compare/master...DreadLord025:mono-nx:switch-improvements>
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
- **How it relates to this repo:** `src/native/shared/` in StardewMAPI-nx (`heap.c`, `io_util.c`, `core.c`,
  `log_path.c/.h`) carries the same launcher fixes; `src/native/aot_config.ini` uses a dated `file_io_redirect`
  template. The fork is the upstreamable, generalized home of those changes (plus the Release/LLVM build and the
  runtime patch queue). The upstream `notes/writeup*.md` remain in the fork, marked as historical upstream docs.

### `DreadLord025/dotnet_runtime` — fork of `exelix11/dotnet_runtime`

- **URL:** <https://github.com/DreadLord025/dotnet_runtime>
- **Default branch `libnx`** @ `289cdaa5` — identical to `exelix11/dotnet_runtime` `libnx` (the .NET 9.0.3-era Mono
  port: base `release/9.0` @ 2025-02-11 `c97d3a41` + 16 libnx commits). Never rewritten.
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
- **Notes branch `fork-docs`** @ `6fd5fc049` — adds `FORK_NOTES.md` only (compare:
  <https://github.com/DreadLord025/dotnet_runtime/compare/libnx...fork-docs>): branch map, what the `libnx` port is
  (8 added files, build glue, outputs, build commands), runtime fixes table, Release builds, .NET 9.0.23 servicing,
  .NET 10 LTS status, LLVM AOT recipe, `sdk-release-v9023` SDK details/validation, supported configurations,
  what works / does not work, port caveats, migration notes, credits and license.
- **Pending branch (not published yet):**
  - `libnx-net10` — .NET 10 LTS rebase (70/89 files clean, 18 trivial conflicts, `offsets-tool.py` moved upstream);
    work in progress, not validated.
- **How it relates to this repo:** `src/native/Makefile` links against the Release SDK paths (`MONO_NX_CONFIG=Release`);
  the toolchain image installs the `sdk-release-v9023` SDK. `mono-nx`'s `patches/runtime/0001..0004` are the same
  fixes for a plain `libnx` checkout (0001 Release sockets guard, 0002 strftime, 0003 coop managed allocator,
  0004 AOT ALC resolve); `build_mono.sh` skips them when already committed on `libnx-v9.0.23`.

---

## Credits and upstream links

The full third-party license list is in [`THIRD_PARTY_NOTICES.md`](../THIRD_PARTY_NOTICES.md); this section names
the projects and people behind the foundation we forked or borrowed from.

| Project / person | Link | Role / credit |
| --- | --- | --- |
| **exelix11** — `mono-nx`, `dotnet_runtime` (`libnx`) | <https://github.com/exelix11/mono-nx>, <https://github.com/exelix11/dotnet_runtime> | Original Mono runtime port to the Switch homebrew toolchain (interpreter, AOT, launcher, SDK, write-ups). Source of both forks (MIT). |
| **JohnUzoka** — `terrabuilder-nx`, `dotnet_runtime` (`terrabuilder-nx`), `mono-nx` (`fna-support`) | <https://github.com/JohnUzoka/terrabuilder-nx>, <https://github.com/JohnUzoka/dotnet_runtime/tree/terrabuilder-nx> | Universal libnx runtime fixes (POSIX rename overwrite, `fchmod` ENOSYS, fake-mmap alignment, TLS destructor semantics, AOT switch-table aliasing, interpreter unwind, Release sockets DEBUG guard), cooperative-suspend managed allocator patch, AOT ALC resolve patch, Release BCL build and LLVM AOT cross-compiler recipes. |
| **pixelomer** — `mono-nx`, `dotnet-runtime` | <https://github.com/pixelomer/mono-nx>, <https://github.com/pixelomer/dotnet-runtime> | Independent mono-nx LLVM AOT helpers; .NET 10 CoreCLR/RyuJIT + NativeAOT runtime on Horizon (context, not used here). |
| **zxkzxx** — `mono-nx`, `SVPC-NX` | <https://github.com/zxkzxx/mono-nx>, <https://github.com/zxkzxx/SVPC-NX> | Release SDK build, ARM64 JIT experiments; independent Stardew-on-Switch port confirming the constrained-heap ratio. |
| **dotnet / Mono** | <https://github.com/dotnet/runtime>, <https://github.com/mono/mono> | dotnet/runtime, Mono runtime, AOT compiler, CoreLib and BCL (MIT); v9.0.23 servicing; Mono LLVM NuGet packages (`Microsoft.NETCore.Runtime.Mono.LLVM.{Sdk,Tools}`). |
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
| `DreadLord025/mono-nx` fork created (fork of `exelix11/mono-nx`) | Done — `switch-improvements` @ `2a6a804` (8 commits), `master` @ `675bcfb` |
| `DreadLord025/dotnet_runtime` fork created (fork of `exelix11/dotnet_runtime`) | Done — default `libnx` @ `289cdaa5` (unchanged), `fork-docs` @ `6fd5fc049` (`FORK_NOTES.md`) |
| mono-nx fork README + internal docs (`notes/launcher.md`, `notes/build.md`, `notes/aot.md`, `notes/interpreter.md`, `notes/testing.md`, config comments) | Done |
| mono-nx fork LLVM build support (`LLVM=1`, patches 0003/0004, Dockerfile/workflow) | Done (`1083f72`, docs `2a6a804`) |
| `libnx-v9.0.23` (Release + .NET 9.0.23 servicing) branch + tag `sdk-release-v9023` on `DreadLord025/dotnet_runtime` | **Done** — @ `4ccf7cb0d` |
| Release SDK `sdk-release-v9023` on `DreadLord025/mono-nx` (zip + `SHA256SUMS` + per-file manifest) | **Done** — release id `491866767`, asset digest verified |
| dotnet_runtime `FORK_NOTES.md` update (published branch + SDK section) | Done (`6fd5fc049`) |
| `libnx-net10` (.NET 10 LTS) branch | Pending — push when the .NET 10 rebase validation completes |

Last updated: 2026-12-21.
