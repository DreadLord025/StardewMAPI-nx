# Forks and upstream projects

StardewMAPI-nx builds on the Mono runtime port to the Switch homebrew toolchain and on a set of open homebrew
components. Our improvements to the foundation are published as proper GitHub forks that keep the original authors'
history, attribution and licenses intact.

This page lists the forks, what changed and why, how they relate to this repository, and the credits/upstream links.

---

## Our published forks

| Fork | Upstream | Branch / commit | What it contains |
| --- | --- | --- | --- |
| [`DreadLord025/mono-nx`](https://github.com/DreadLord025/mono-nx) | [`exelix11/mono-nx`](https://github.com/exelix11/mono-nx) (MIT) `master` @ `285b277` | `master` = `switch-improvements` @ `18b0df1` (6 commits on top of upstream) | Fork README and notes; constrained-heap split; unbuffered file log and non-truncating `io_debugf`; `strftime` templates + collision suffix for `file_io_redirect` (`log_path.c/.h`); INI fixes (`enable_debug_server`, `runtime_logging`); `CONFIGURATION=Debug|Release` build (scripts, Makefiles, `build_aot.sh`, workflow); `patches/runtime/` for `dotnet_runtime`. |
| [`DreadLord025/dotnet_runtime`](https://github.com/DreadLord025/dotnet_runtime) | [`exelix11/dotnet_runtime`](https://github.com/exelix11/dotnet_runtime) (which forks [`dotnet/runtime`](https://github.com/dotnet/runtime), MIT) | `libnx` @ `289cdaa5` (unchanged from upstream, default branch); `fork-docs` @ `3c10796a7` (`FORK_NOTES.md`) | Fork notes for the `libnx` Mono port: architecture, runtime fixes, Release/.NET 9.0.23/.NET 10 status, LLVM AOT recipe, limitations, credits. Branch `fork-docs` adds only `FORK_NOTES.md`; `libnx` stays identical to upstream. |

### `DreadLord025/mono-nx` — fork of `exelix11/mono-nx`

- **URL:** <https://github.com/DreadLord025/mono-nx>
- **PR-ready branch:** `switch-improvements` (also pushed as `master` so the fork landing page shows the fork README) —
  compare: <https://github.com/exelix11/mono-nx/compare/master...DreadLord025:mono-nx:switch-improvements>
- **Commits (oldest first):**
  1. `dd43c83` `native: give libnx 2/3 of constrained heaps (<= 2 GiB)` — on a full-memory heap (~3.1 GiB) the upstream
     50/50 split is kept; on constrained heaps (`<= 2 GiB`: applet mode, hbmenu heap override, emulators) newlib/libnx
     gets 2/3 and Mono 1/3 so native graphics/audio memory (Mesa/NVK, FAudio, SDL) fits.
  2. `6a01c27` `native: unbuffered file log and non-truncating io_debugf` — `setvbuf(_IONBF)` on the redirected log
     so the tail survives `svcExitProcess`/`abort`/`g_error`; `io_debugf` grows to a heap buffer instead of
     truncating at 512 bytes.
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
  6. `18b0df1` `docs: fork README and launcher/build/AOT notes` — fork README (fork notice, change table,
     compatibility/migration notes, layout, architecture, supported configurations, build instructions, known
     limitations, credits) and `notes/launcher.md`, `notes/build.md`, refreshed `notes/aot.md`,
     `notes/interpreter.md`, `notes/testing.md`.
- **How it relates to this repo:** `src/native/shared/` in StardewMAPI-nx (`heap.c`, `io_util.c`, `core.c`,
  `log_path.c/.h`) carries the same launcher fixes; `src/native/aot_config.ini` uses a dated
  `file_io_redirect` template. The fork is the upstreamable, generalized home of those changes (plus the
  Release build and the runtime patch queue). The upstream `notes/writeup*.md` remain in the fork, marked as
  historical upstream documentation.

### `DreadLord025/dotnet_runtime` — fork of `exelix11/dotnet_runtime`

- **URL:** <https://github.com/DreadLord025/dotnet_runtime>
- **Default branch `libnx`** @ `289cdaa5` — identical to `exelix11/dotnet_runtime` `libnx` (the .NET 9.0.3-era Mono
  port: base `release/9.0` @ 2025-02-11 `c97d3a41` + 16 libnx commits).
- **Notes branch `fork-docs`** @ `3c10796a7` — adds `FORK_NOTES.md` only (compare:
  <https://github.com/DreadLord025/dotnet_runtime/compare/libnx...fork-docs>):
  branch map, what the `libnx` port is (8 added files, build glue, outputs, build commands), the runtime fixes
  (JohnUzoka/terrabuilder-nx + our newlib `strftime` fix + pending AOT/GC fixes), Release / .NET 9.0.23 / .NET 10 LTS
  status, LLVM AOT cross-compiler recipe, supported configurations, what works / does not work, port caveats,
  migration notes, credits and license.
- **Pending branches (work in progress, to be pushed to this fork when validated):**
  - `libnx-v9.0.23` — Release SDK + .NET 9.0.23 servicing merge (rebase measured conflict-free) + the six runtime
    fixes from JohnUzoka/terrabuilder-nx + the newlib `strftime` fix + follow-up AOT/GC fixes.
  - `libnx-net10` — .NET 10 LTS rebase (70/89 files clean, 18 trivial conflicts, `offsets-tool.py` moved upstream).
- **How it relates to this repo:** the two patches in the `mono-nx` fork's `patches/runtime/` apply to the `libnx`
  branch (Release sockets-console DEBUG guard; `mono-log-libnx.c` strftime). The six terrabuilder-nx runtime fixes
  (POSIX `rename()` overwrite + `fchmod` `ENOSYS` in `pal_io.c`, fake-mmap absolute-address alignment, emulated TLS
  NULL-value destructor semantics, AOT-only switch-table codeman aliasing, interpreter unwind across
  compiled/interpreter boundaries) are listed with file references in `FORK_NOTES.md`.

---

## Credits and upstream links

The full third-party license list is in [`THIRD_PARTY_NOTICES.md`](../THIRD_PARTY_NOTICES.md); this section names
the projects and people behind the foundation we forked or borrowed from.

| Project / person | Link | Role / credit |
| --- | --- | --- |
| **exelix11** — `mono-nx`, `dotnet_runtime` (`libnx`) | <https://github.com/exelix11/mono-nx>, <https://github.com/exelix11/dotnet_runtime> | Original Mono runtime port to the Switch homebrew toolchain (interpreter, AOT, launcher, SDK, write-ups). Source of both forks (MIT). |
| **JohnUzoka** — `terrabuilder-nx`, `dotnet_runtime` (`terrabuilder-nx`), `mono-nx` (`fna-support`) | <https://github.com/JohnUzoka/terrabuilder-nx>, <https://github.com/JohnUzoka/dotnet_runtime/tree/terrabuilder-nx> | Universal libnx runtime fixes (POSIX rename overwrite, fake-mmap alignment, TLS destructor semantics, AOT switch-table aliasing, interpreter unwind, Release sockets DEBUG guard), Release BCL build and LLVM AOT cross-compiler recipes. |
| **pixelomer** — `mono-nx`, `dotnet-runtime` | <https://github.com/pixelomer/mono-nx>, <https://github.com/pixelomer/dotnet-runtime> | Independent mono-nx LLVM AOT helpers; .NET 10 CoreCLR/RyuJIT + NativeAOT runtime on Horizon (context, not used here). |
| **zxkzxx** — `mono-nx`, `SVPC-NX` | <https://github.com/zxkzxx/mono-nx>, <https://github.com/zxkzxx/SVPC-NX> | Release SDK build, ARM64 JIT experiments; independent Stardew-on-Switch port confirming the constrained-heap ratio. |
| **dotnet / Mono** | <https://github.com/dotnet/runtime>, <https://github.com/mono/mono> | dotnet/runtime, Mono runtime, AOT compiler, CoreLib and BCL (MIT). |
| **MonoGame team**, **Sickhead Games** | <https://github.com/MonoGame/MonoGame> | MonoGame framework and DesktopVK/Vulkan backend. |
| **devkitPro / libnx / switchbrew** | <https://github.com/devkitPro>, <https://github.com/switchbrew/libnx> | devkitA64 toolchain, libnx, newlib glue. |
| **Mesa / NVK**, **SDL2**, **FAudio** | <https://gitlab.freedesktop.org/mesa/mesa>, <https://github.com/libsdl-org/SDL>, <https://github.com/FNA-XNA/FAudio> | Vulkan driver, window/input/audio and XACT audio backend used by the runtime. |
| **benhoyt** — inih | <https://github.com/benhoyt/inih> | INI parser bundled in mono-nx `native/shared/third_party/ini` (BSD-3-Clause). |
| **ocornut / cimgui** | <https://github.com/ocornut/imgui>, <https://github.com/cimgui/cimgui> | Dear ImGui / cimgui used by the upstream mono-nx DL shims and demos. |
| **Unicode / ICU** | <https://github.com/unicode-org/icu> | libicu static build + `icudt77l.dat` data (Unicode License). |
| **rlaphoenix (hacBrewPack)**, **SciresM (hactool)** | <https://github.com/rlaphoenix/hacBrewPack>, <https://github.com/SciresM/hactool> | NSP packaging and validation tooling (GPL-2.0 / MIT). |

Also see the README credits section for the full list of Stardew Valley / SMAPI / Harmony / emulator / modding
credits.

---

## Status summary

| Item | Status |
| --- | --- |
| `DreadLord025/mono-nx` fork created (fork of `exelix11/mono-nx`) | Done — `master` = `switch-improvements` @ `18b0df1` |
| `DreadLord025/dotnet_runtime` fork created (fork of `exelix11/dotnet_runtime`) | Done — default `libnx` @ `289cdaa5` (unchanged), `fork-docs` @ `3c10796a7` (`FORK_NOTES.md`) |
| mono-nx fork README + internal docs (`notes/launcher.md`, `notes/build.md`, `notes/aot.md`, `notes/interpreter.md`, `notes/testing.md`, config comments) | Done |
| dotnet_runtime `FORK_NOTES.md` | Done (`fork-docs` branch) |
| `libnx-v9.0.23` (Release + .NET 9.0.23 servicing) branch | Pending — push when the Release/v9.0.23 validation completes |
| `libnx-net10` (.NET 10 LTS) branch | Pending — push when the .NET 10 rebase validation completes |
| LLVM-enabled `mono-aot-cross` build support in the mono-nx fork | Not included (recipe referenced in README/`FORK_NOTES.md`; see `terrabuilder-nx` / `pixelomer/mono-nx`) |

Last updated: 2026-12-21.
