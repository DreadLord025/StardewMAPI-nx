# Vanilla Stardew Valley NRO bring-up v2: link workarounds + HOME fix integrated, repo-only link, NeXium boot reaches the game error handler

**Status (2026-12-20): the link workarounds and the managed home environment are integrated into the repository and the full vanilla Stardew Valley 1.6.15.24356 AOT set links with only `scripts/stage_link.sh` + documented environment variables (no temp files) into `StardewMAPI-nx.nro` 225,352,060 B, 0 undefined symbols; NeXium 0.1.0 now gets past `Environment.GetFolderPath`/`Program.WriteLog` and the game writes its own `ErrorLogs/NullPlayer_*.txt`; the first remaining failure is the known `GameRunner..ctor` MonoGame-API JIT skip (`ExecutionEngineException`), which the MonoGame managed-compat work owns.**

This report is the follow-up to [vanilla-nro-bringup.md](vanilla-nro-bringup.md) §4 items 2 and 4 and to [mono-nx.md](mono-nx.md) §3.1/§5 (the terrabuilder `HOME`/`chdir("sdmc:/")`/`mono_set_assemblies_path` pattern). `scripts/stage_patch.sh`, `native/mgruntime/`, the game files and all other out-of-scope paths were not modified; no commit/push; no game files in the repo.

---

## 1. What changed

| File | Change |
| --- | --- |
| `src/native/aot-method-tables.ld` (new, 1,254 B) | Augmenting GNU ld script placing the AOT objects' `.data.rel.ro*` in READONLY `.mono_aot_method_tables: ALIGN(8)` in `:rodata` `INSERT BEFORE .rodata;` (matches `*/aot/obj/*.o(.data.rel.ro)` / `.data.rel.ro.local*` / `.data.rel.ro.*`). |
| `src/native/aot-method-tables.specs` (new, 94 B) | GCC `-specs` wrapper template: `%rename link mono_nx_original_link` + `*link: -T @AOT_METHOD_TABLES_LD@ %(mono_nx_original_link)`. The Makefile substitutes the absolute `.ld` path into `$(BUILD_DIR)/aot-method-tables.specs` and passes `-specs=` after `-specs=switch.specs`. |
| `src/native/stubs/bcl_native_stubs.c` (new, 8,341 B) | Checked-in C11 stubs for the 105 BCL-native symbols undefined in the vanilla link (86 `CryptoNative_*`, 17 `NetSecurityNative_*`, `eglGetProcAddress`, `gnu_get_libc_version`). All definitions `__attribute__((weak))`, zero-return (except `eglGetProcAddress` → `NULL`, `gnu_get_libc_version` → `"2.0"`); compiles clean under `-Wall -Wextra -Wpedantic -std=gnu17`. |
| `src/native/Makefile` | Added `AOT_METHOD_TABLES ?= 1` (generates `$(BUILD_DIR)/aot-method-tables.specs` from the template and adds `-specs=` to `LDFLAGS` after `switch.specs`, before `EXTRA_LDFLAGS`) and `BCL_NATIVE_STUBS ?= 1` (adds `stubs/bcl_native_stubs.c` to the compiled/linked extra objects). Both documented in the header + README. |
| `src/native/main.c` | Sets `HOME=/stardew/home`, `XDG_DATA_HOME=/stardew/home/.local/share`, `XDG_CONFIG_HOME=/stardew/home/.config`, `XDG_CACHE_HOME=/stardew/home/.cache`, `TMPDIR=/stardew/tmp` before Mono starts; pre-creates the SD home tree via explicit `sdmc:` `mkdir()`; calls `mono_set_assemblies_path("romfs:/")` after `application_initialize()`; moves the cwd to `sdmc:/stardew` after opening the entry assembly and before `mono_jit_exec()`; logs `stardewmapi-nx: managed HOME=…`. |
| `src/native/README.md` | File tree, launcher step list, new "Managed home / `HOME` environment" and "Link workarounds" sections, Makefile variable/hook table rows, full vanilla link example. |
| `scripts/stage_link.sh` | Auto-detects `<patch>/native-stubs/pinvoke_stubs.c` (stage_patch v2 output) when present: appends it to the forwarded `EXTRA_SOURCES` (caller's `EXTRA_SOURCES` kept, no duplicate if already listed) and appends `-I<patch>/native-stubs` to `EXTRA_CFLAGS`; logs the auto-add; `STARDEWMAPI_NX_PINVOKE_STUBS=0` disables it. Header/usage/link-manifest note updated. All existing hook env vars still forwarded unchanged. |
| `scripts/README.md` | `stage_link.sh` status row and section updated (auto P/Invoke stubs, built-in method-table/BCL stubs, full vanilla link command + results, hello re-validation); env table row for `STARDEWMAPI_NX_PINVOKE_STUBS`. |
| `docs/research/vanilla-nro-bringup-v2.md` | This report. |

`git status --short` after the task shows only `M scripts/stage_link.sh`, `M src/native/Makefile`, `M src/native/main.c`, `?? src/native/aot-method-tables.ld`, `?? src/native/aot-method-tables.specs`, `?? src/native/stubs/`, plus the other agent's untracked `native/monogame-compat/`.

---

## 2. Integrated changes

### 2.1 AOT method tables before `.rodata` (CALL26 range fix)

`mono-aot-cross` stores method addresses as link-time `CALL26` displacements in the AOT objects' `.data.rel.ro`. libnx `switch.ld` puts `.data.rel.ro` in the RELRO data segment after `.text + .rodata`; for the vanilla set `.text` is 102.30 MiB and `.rodata` 64.6 MiB, so the tables sit ~168 MB from `.text`, past the ±128 MiB `R_AARCH64_CALL26` range (`relocation truncated to fit`).

The fix is the integration of the temp-run artifacts:

- `src/native/aot-method-tables.ld`:
  ```ld
  SECTIONS
  {
      .mono_aot_method_tables (READONLY) : ALIGN(8)
      {
          */aot/obj/*.o(.data.rel.ro)
          */aot/obj/*.o(.data.rel.ro.local*)
          */aot/obj/*.o(.data.rel.ro.*)
      } :rodata
  }
  INSERT BEFORE .rodata;
  ```
- `src/native/aot-method-tables.specs` (template; `@AOT_METHOD_TABLES_LD@` substituted by the Makefile):
  ```
  %rename link mono_nx_original_link

  *link:
  -T @AOT_METHOD_TABLES_LD@ %(mono_nx_original_link)
  ```
- Binutils 2.45 ordering: an augmenting script passed after the main script fails with `ld: .rodata not found for insert`, so the `-specs` wrapper renames the existing `link` spec (default + `switch.specs`) and prepends `-T <abs .ld>` to it. The Makefile passes `-specs=$(BUILD_DIR)/aot-method-tables.specs` in `CONDITIONAL_LDFLAGS` after `-specs=$(DEVKITPRO)/libnx/switch.specs` and before `EXTRA_LDFLAGS`; `build.log` shows the wrapper was generated with `/repo/src/native/aot-method-tables.ld` and the link succeeded.
- Why the `.ld` path is generated: the repo is mounted at an arbitrary path in the container and `-T` inside a specs file must be absolute (the working directory is the native dir, not the build dir). `aot-method-tables.ld` keeps the verified `*/aot/obj/*.o` input pattern: stage_link always passes `AOT_OBJECTS=<workdir>/build/aot/obj/*.o`; an `--aot-dir` override must keep an `aot/obj/` path suffix.
- Default on (`AOT_METHOD_TABLES=1`), automatic for any AOT set; `AOT_METHOD_TABLES=0` links without it.

### 2.2 BCL-native stubs (`src/native/stubs/bcl_native_stubs.c`)

Verified against the vanilla link objects (retained `aot/obj/*.o` + launcher/extra objects) and the linked SDK archives/newlib:

| Group | Count | Referenced by | Provided by any linked archive? |
| --- | ---: | --- | --- |
| `CryptoNative_*` (OpenSSL shim) | 86 | `System.Net.Security.o` | no (`libSystem.Security.Cryptography.Native.OpenSsl.a` not in mono-nx rel-3) |
| `NetSecurityNative_*` (GSS/Kerberos shim) | 17 | `System.Net.Security.o` | no (`libSystem.Net.Security.Native.a` not in mono-nx rel-3) |
| `eglGetProcAddress` | 1 | `SkiaSharp.o` (`SkiaSharp.PlatformConfiguration`, library libEGL) | no (EGL not linked; `libEGL.a` exists in portlibs but is not in the link) |
| `gnu_get_libc_version` | 1 | `SkiaSharp.o` (`SkiaSharp.PlatformConfiguration`, library libc) | no (devkitA64 newlib has no `gnu_get_libc_version`) |
| **Total** | **105** | | |

`uname` is **not referenced** by any link object and newlib has no `uname`; it is not stubbed (the earlier handoff list mentioning it was off by one: the 105 undefined symbols are 86+17+2).

Implementation notes:

- All stubs are `__attribute__((weak))` (macro `BCL_NATIVE_ZERO_STUB(name)` → `BCL_NATIVE_WEAK uintptr_t name(void) { return 0; }`), so a strong definition in another object cannot clash. Because a weak definition prevents static-archive member extraction for that symbol, the Makefile's `BCL_NATIVE_STUBS=0` is the switch to use if the mono-nx SDK or an added archive starts providing the real shims.
- `eglGetProcAddress` has the real prototype `void *eglGetProcAddress(const char *name)` returning `NULL`; `gnu_get_libc_version` returns `const char *` → static `"2.0"` (valid non-NULL libc version string for callers that format/compare it).
- `--gc-sections` (from `switch.specs`) drops every unused stub: the hello link keeps 0 of the 105 symbols, while the vanilla link keeps all 105 (`W` in `nm`).
- These only satisfy the static link; they are not TLS/GSS/EGL implementations. Single-player Stardew does not exercise TLS/Kerberos/EGL at start-up; any future networking/HTTPS code would need real shims or must not reach these paths.
- Default on (`BCL_NATIVE_STUBS=1`), compiles warning-clean with the launcher flags (`-Wall -Wextra -Wpedantic -std=gnu17`); the compiled object is `$(BUILD_DIR)/obj/extra/bcl_native_stubs.o`.

### 2.3 `stage_link.sh`: automatic patch-stage P/Invoke stubs

`stage_patch.sh` v2 writes `<patch>/native-stubs/{pinvoke_stubs.c,pinvoke_stubs.h}`. `stage_link.sh` now:

- if `<patch>/native-stubs/pinvoke_stubs.c` exists and `STARDEWMAPI_NX_PINVOKE_STUBS` is not `0`:
  - appends it to the forwarded `EXTRA_SOURCES` unless the caller's `EXTRA_SOURCES` already contains that path (caller's other sources are kept);
  - appends `-I<patch>/native-stubs` to the forwarded `EXTRA_CFLAGS` unless already present;
  - logs `Patch-stage P/Invoke stubs: <path> (auto-added to EXTRA_SOURCES; -I<dir>)` (also shown in `--dry-run`).
- The existing hook forwarding loop is unchanged (`DEFAULT_ASSEMBLY`, `LAUNCHER_LOG`, `EXTRA_SOURCES`, `EXTRA_CFLAGS`, `EXTRA_LDFLAGS`, `EXTRA_LIBS`, `MGRUNTIME_LIB_DIR`, `MGRUNTIME_INCLUDE_DIR`, `VULKAN_LIB_DIR`, `VULKAN_HEADERS_DIR`). With no patch stage (hello smoke), nothing is added and the link is unchanged.
- `--dry-run` evidence (before the real link):
  ```text
  [stage_link] Patch-stage P/Invoke stubs: /workdir/build/patch/native-stubs/pinvoke_stubs.c (auto-added to EXTRA_SOURCES; -I/workdir/build/patch/native-stubs)
  ... EXTRA_SOURCES=/inputs/turbo/stubs/switch_elf_stubs.c\ /workdir/build/patch/native-stubs/pinvoke_stubs.c EXTRA_CFLAGS=-I/workdir/build/patch/native-stubs ...
  ```

### 2.4 Launcher managed home / `HOME` fix

`main.c` now does, in order:

1. `launcher_ensure_sdmc_log_dirs()`: `mkdir` on `sdmc:/stardew`, `sdmc:/stardew/logs`, `sdmc:/switch/StardewMAPI-nx`, `sdmc:/stardew/home`, `…/home/.local`, `…/home/.local/share`, `…/home/.config`, `…/home/.cache`, `sdmc:/stardew/tmp`.
2. `launcher_set_managed_env()` (`setenv(..., 1)`):
   | Variable | Value |
   | --- | --- |
   | `HOME` | `/stardew/home` |
   | `XDG_DATA_HOME` | `/stardew/home/.local/share` |
   | `XDG_CONFIG_HOME` | `/stardew/home/.config` |
   | `XDG_CACHE_HOME` | `/stardew/home/.cache` |
   | `TMPDIR` | `/stardew/tmp` |
3. After `application_initialize("romfs:/aot_config.ini")`: `mono_set_assemblies_path("romfs:/")` (the mono-nx header notes `mono_set_dirs`'s `config_dir` is ignored; this is the supported search-path hook).
4. After `mono_domain_assembly_open(domain, "/Stardew Valley.dll")` (opened while cwd is `romfs:/`) and before `mono_jit_exec`: `chdir("sdmc:/stardew")`.

Why this shape (the two failed intermediate attempts are useful evidence):

1. **`HOME=sdmc:/stardew/home` (XDG likewise) fails in `Directory.CreateDirectory`.** `Environment.GetFolderPath(LocalApplicationData)` returned the `sdmc:/…` path (`Sys.Access` succeeded on the explicit device), but .NET's Unix `Path.GetFullPath("sdmc:/…")` treats it as relative (first char is not `/`), joins the cwd (`romfs:/`) → `romfs:/sdmc:/…`; `FileSystem.CreateDirectory` asserts `PathInternal.IsDirectorySeparator(fullPath[0])` in the Debug CoreLib and terminates.
2. **Rooted `/stardew/home` with the cwd still on `romfs:/` fails in `GetFolderPath`.** A launcher probe showed: `cwd=romfs:/`, `devoptab_list = [stdnull, ioredirect, ioredirect, sdmc, romfs]`, `stat("sdmc:/stardew/home/.local/share")=0`, `stat("/stardew/home/.local/share")=-1`, `stat("/aot_config.ini")=0`. newlib resolves device-less paths on the **current directory's device** (`romfs`), and `Environment.GetFolderPathCore` verifies the directory with `Sys.Access(path, R_OK)` (newlib `access` = `stat`) and returns `""` when it fails; `Program.GetLocalAppDataFolder` and `Program.GetAppDataFolder` then call `Directory.CreateDirectory(Path.Combine("", "StardewValley"))` → relative → same `Debug.Assert`.
3. **Final:** rooted env values, directories created through explicit `sdmc:` paths, RomFS kept as the assembly search path (`mono_set_assemblies_path("romfs:/")`), cwd moved to `sdmc:/stardew` before `mono_jit_exec`. `GetFolderPath` now resolves `/stardew/home/.local/share` and `/stardew/home/.config` on the SD card, and `Directory.CreateDirectory` gets rooted paths. Working cwd is the packaged content root (`sdmc:/stardew/Content` = relative `Content/...` from managed code), matching the `stage_package.sh` layout.

This mirrors the terrabuilder/mono-nx pattern recorded in `mono-nx.md` §3.1/§5 (`HOME=/switch`, `XDG_*=`, `mono_set_assemblies_path("romfs:/…")`, `chdir("sdmc:/")` before `mono_jit_exec`). `MONO_DISABLE_SHM`/other knobs were not needed and are not set.

---

## 3. Link validation (repo-only, no temp files)

Scratch dir `C:\Users\DreadLord\AppData\Local\Temp\opencode\bringup-v2\` (outside the repo): copied the retained `vanilla-e2e/work/build/aot` (71 objects, manifest SHAs `be9154ca…`), `build/patch{native-stubs,patch.json}`, a minimal `prepare/{prepare.json,overlay}` and `inputs/` (mgruntime libs, turbo libvulkan.a + switch_elf_stubs.c, vulkan-headers). No re-AOT was needed (managed inputs unchanged). Repo mounted read-only at `/repo`; work at `/workdir`; inputs at `/inputs:ro`.

```powershell
docker run --rm --platform linux/amd64 `
  -v "C:/Users/DreadLord/Downloads/Nintendo/StardewMAPI-nx:/repo:ro" `
  -v ".../bringup-v2/work:/workdir" -v ".../bringup-v2/inputs:/inputs:ro" `
  -e STARDEWMAPI_NX_WORKDIR=/workdir `
  -e MGRUNTIME_LIB_DIR=/inputs/mgruntime -e MGRUNTIME_INCLUDE_DIR=/inputs/mgruntime/include `
  -e VULKAN_LIB_DIR=/inputs/turbo/lib -e VULKAN_HEADERS_DIR=/inputs/vulkan-headers `
  -e "DEFAULT_ASSEMBLY=/Stardew Valley.dll" -e "LAUNCHER_LOG=sdmc:/stardew/logs/launcher.log" `
  -e "EXTRA_SOURCES=/inputs/turbo/stubs/switch_elf_stubs.c" `
  stardewmapi-nx-toolchain:20260219-rel3 `
  /bin/bash /repo/scripts/stage_link.sh --workdir /workdir --version 0.1.0-bringup-v2
```

No `EXTRA_LDFLAGS`, no temp `link_stubs.c`, no pinvoke path in `EXTRA_SOURCES`: the method-table script/specs and BCL stubs come from the Makefile, and `pinvoke_stubs.c` is auto-added by `stage_link.sh`.

Result: exit 0. `build.log` 19,184 B, **0** warning/error lines (only the known `dlshim disabled…` `#pragma message` note). `link-manifest.json` valid JSON (`stardewmapi-nx.link/1`, `aotObjects: 71`, `romfsFiles: 73`, `romfsBytes: 47,367,348`, `nroMagicOffset: 16`, `version: 0.1.0-bringup-v2`).

| Artifact | Bytes | SHA-256 |
| --- | ---: | --- |
| `StardewMAPI-nx.nro` | 225,352,060 | `4fca0b245fcbc7216a25c95372785b898b63dfbbef36f93bd3d0d6cc67483088` |
| `StardewMAPI-nx.elf` | 360,079,976 | `add2f3f1f059cfe168209b4f57f44af02f21467ad0e2d2a3887f76e194380139` |
| `StardewMAPI-nx.map` | 17,521,938 | `ae4aaa8d69e7c771b31137a050698b495d1612b8e88c96a6d4de83e923b20580` |
| `build.log` | 19,184 | `d5208654d474115d50f317caea06714bb6d8d69d6b69b36a8ad6514167e9cb7d` |

- NRO header: `20 00 00 14 f0 00 00 00 48 4f 4d 45 42 52 45 57 4e 52 4f 30 …` → `HOMEBREW` at 0x8, `NRO0` at 0x10 (NeXium loader: `size=177963008`, `text=[0x80,0x664d080)`, `ro=[0x664d000,0xa91c000)`, `data=[0xa91c000,0xa9b8000)`, RomFS 47,372,612 B at 0xa9bc038).
- `aarch64-none-elf-nm -u StardewMAPI-nx.elf` → **0** undefined symbols; 71 `mono_aot_module_*_info` symbols (`…BmFont_info` … `…CoreLib_info` first per header order).
- BCL stubs: 86 weak `CryptoNative_*` + 17 weak `NetSecurityNative_*` + weak `eglGetProcAddress` / `gnu_get_libc_version` defined in the ELF (`CryptoNative_SslCreate` at 0xa7ae0 `W`, etc.).
- Sections: `.text` 0x0 size 0x664c070 (107,266,160 B = 102.30 MiB, RX LOAD); **`.mono_aot_method_tables` 0x664f4f0 size 0xf4bf4 (1,002,484 B, flags `A`, in the R-only LOAD)**; `.rodata` 0x6744100 size 0x4097e40 (R-only); `.data.rel.ro` (non-AOT remainder) 0xa91c080 size 0x7bf68 in the RW LOAD. `size`: text 177,317,399 / data 634,680 / bss 2,675,000.
- `romfs/` 73 files: 71 trimmed DLLs + `icudt77l.dat` + `aot_config.ini` (`default_assembly = /Stardew Valley.dll`, `file_io_redirect = sdmc:/stardew/logs/launcher.log`).

### 3.1 Hello e2e regression check (final main.c + method-table script + BCL stubs)

Re-ran `stage_link.sh` on a copy of the retained `link-e2e` hello AOT set (7 objects, no hooks, no patch stage) with the updated `src/native`:

- `StardewMAPI-nx.nro` 61,464,260 B SHA-256 `51dddeaa4f5987f1a0fdd038fb9e98614587a76dac81bdfa7bfe421b13ba7d32`; ELF 87,503,032 B; `nm -u` **0** undefined; 7 AOT modules; `build.log` 0 warnings/errors.
- `.mono_aot_method_tables` 0x1021a18 size 0x225f0 (140,784 B) in the R-only segment before `.rodata`; **0** weak stub symbols kept (`--gc-sections` dropped all 105 unused ones).
- NeXium 0.1.0 boot (isolated `NEXIUM_DATA_ROOT=bringup-v2\nexium-hello-data`, `NEXIUM_DIAG=lite`, `NEXIUM_LOG_LEVEL=debug`): `sdmc\switch\StardewMAPI-nx\hello-link.log` 560 B with `stardewmapi-nx: managed HOME=/stardew/home`, `Hello from StardewMAPI-nx Mono AOT!`, `HELLO_AOT_NX_MARKER`, `Are we on switch? True`, `Runtime: 9.0.3`, `Sum of squares 1..10 = 385`, `stardewmapi-nx: managed Main returned`, `Terminating application`.

---

## 4. NeXium 0.1.0 boot with the repo-built NRO

Harness: `bringup-v2\boot_nexium.ps1` — fresh isolated `NEXIUM_DATA_ROOT=bringup-v2\nexium-vanilla-data`, `NEXIUM_DIAG=lite`, `NEXIUM_LOG_LEVEL=debug`, pre-created `sdmc\stardew\logs` and `sdmc\switch\StardewMAPI-nx` (the launcher creates the home tree itself), launches `C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe <nro>`, kills the emulator after the log marker/timeout, deletes `%APPDATA%\NeXium\NRO\StardewMAPI-nx.nro` before and after.

### 4.1 Result: no more `Debug.Fail`; the game's own error log is written

`sdmc\stardew\logs\launcher.log` (1,024 B, excerpt):

```text
--- starting log ---
libnx heap: 0x400000000-0x430000000 (768 MB)
mono heap: 0x430000000-0x460000000 (768 MB)
ICU initialized successfully. Default converter: UTF-8
CLDR version: 47.0.0.0
stardewmapi-nx: registering AOT modules
stardewmapi-nx: managed HOME=/stardew/home
stardewmapi-nx: mono_jit_init
stardewmapi-nx: Loading assembly /Stardew Valley.dll
stardewmapi-nx: mono_jit_exec
--- Unhandled exception ---
System.ExecutionEngineException: Attempting to JIT compile method 'void StardewValley.GameRunner:.ctor ()' while running in aot-only mode. See https://learn.microsoft.com/xamarin/ios/internals/limitations for more information.

   at StardewValley.Program.Main(String[] args)
Failed to show error applet: 00005D59
--- Fatal error ---
System.ExecutionEngineException: Attempting to JIT compile method 'void StardewValley.GameRunner:.ctor ()' while running in aot-only mode. …
```

Managed log written by `Program.handleException` → `Program.WriteLog` → `GetLocalAppDataFolder("ErrorLogs", createIfMissing: true)`:

| Path | Bytes | Content (first lines) |
| --- | ---: | --- |
| `sdmc\stardew\home\.local\share\StardewValley\ErrorLogs\NullPlayer_457405637_203180.txt` | 405 | `Message: Attempting to JIT compile method 'void StardewValley.GameRunner:.ctor ()' while running in aot-only mode. …` / `InnerException:` / `Stack Trace:    at StardewValley.Program.Main(String[] args)` / `Game Version: 1.6.15 build 24356` / `SDK Helper: NullSDKHelper` / `Game Language: en` / `GPU: Could not detect.` / `OS: Unix Unix 1.0.0.0` |

Emulator log `nexium-vanilla-v2.log` (01:07:13–01:07:17; `OutputDebugString` lines are the same markers to the SVC log):

```text
[03:07:13.747] [DEBUG] [nexium_loader::nro] NRO: magic=0x304f524e, version=0, size=177963008, file_offset=16
[03:07:13.747] [DEBUG] [nexium_loader::nro] NRO: text=[0x80, 0x664d080), ro=[0x664d000, 0xa91c000), data=[0xa91c000, 0xa9b8000)
[03:07:13.747] [ INFO] [nexium_loader::nro] NRO: romfs (47372612 bytes) at file offset 0xa9bc038 (zero-copy slice)
[03:07:14.481] … OutputDebugString: stardewmapi-nx: managed HOME=/stardew/home
[03:07:14.745] … OutputDebugString: stardewmapi-nx: Loading assembly /Stardew Valley.dll
[03:07:14.765] … OutputDebugString: stardewmapi-nx: mono_jit_exec
[03:07:17.443] … OutputDebugString: --- Unhandled exception ---
[03:07:17.445] … OutputDebugString: System.ExecutionEngineException: Attempting to JIT compile method 'void StardewValley.GameRunner:.ctor ()' while running in aot-only mode. …
[03:07:17.448] … OutputDebugString: Failed to show error applet: 00005D59
[03:07:17.448] … OutputDebugString: --- Fatal error ---
[03:07:17.449] … OutputDebugString: Press + to exit
```

Data-root tree created by the run: `sdmc\stardew\{logs, tmp, home\{.local\share\StardewValley\ErrorLogs, .config, .cache}}`, `sdmc\switch\StardewMAPI-nx`, `logs\nexium-20261220-*.log`. The guest stays in the `fatal_error()` "Press + to exit" loop (error applet unavailable in NeXium), so the harness kills the emulator; `Get-Process nexium` empty, migrated `%APPDATA%\NeXium\NRO\StardewMAPI-nx.nro` deleted after the run.

**Interpretation.** `HOME`/XDG resolution, `Program.WriteLog` and the game's own exception logging now work on the Debug mono-nx CoreLib. The underlying failure is unchanged from v1: `GameRunner..ctor` has no AOT code because `mono-aot-cross` skipped it when compiling the trimmed `Stardew Valley.dll` against the mgruntime `MonoGame.Framework.dll` (3.8.3.1) that lacks 13 Stardew 1.6.15 MonoGame 3.8.0.1641 API members (`Game.Exiting`, `GameWindow.GetDisplayIndex/CenterOnDisplay`, `Texture2D.ActualWidth/ActualHeight/SetImageSize`, `Cue.Volume/Pitch/IsPitchBeingControlledByRPC`, `CueDefinition`, `SoundBank.Exists`, `AudioEngine.GetReverbSettings/GetCategoryIndex`; see vanilla-nro-bringup.md §3.2). At `new GameRunner()` Mono throws `ExecutionEngineException`; `Program.handleException` now reports it to the SD error log and Mono's unhandled-exception hook logs it to `launcher.log`.

---

## 5. What remains

1. **MonoGame managed compat DLL + re-AOT (owner: `native/monogame-compat`).** At the time of this report `native/monogame-compat/` exists in the repo but contains only `tools/RefCheck` (no `out/MonoGame.Framework.dll`, no `docs/research/monogame-managed-compat.md` yet), so no swap was attempted. When the compat `MonoGame.Framework.dll` is available: re-run `stage_patch.sh --monogame-dll <new dll>` (regenerates `pinvoke_stubs.c` and policy), `stage_aot.sh` (~140 s; check `Stardew_Valley.log` has no `Unable to compile method … Microsoft.Xna.Framework` lines and `GameRunner..ctor` is compiled; expect the 24 MonoGame-API skips to disappear), then the same `stage_link.sh` env-var command as §3 and boot in NeXium. `pipeline` artifacts stay outside the repo.
2. **Content root.** RomFS still has no `Content/` (73 files: 71 trimmed DLLs + ICU data + config). The launcher cwd is now `sdmc:/stardew`, so managed relative `Content/...` paths resolve to `sdmc:/stardew/Content` (the `stage_package.sh` layout); stage the prepared Content there (or bring-up subset) and expect the next failures in `ContentManager`/XNB reader activation, `.mgfxo`/stock effect headers (see `xnb-effects-audit.md`), and MonoGame `ContentManager` trimming descriptors (ILLink IL2075/IL2026/IL2070 warnings).
3. **Known runtime blockers from the research reports still apply:** dynamic `XmlSerializer` generation for saves (`System.Xml.Serialization`; pre-generation or GamePatcher rewrite), `Netcode.NetRefTypes` generic/reflection creation, `Expression.Compile`/`Reflection.Emit` remnants (patched paths covered by GamePatcher), the 47 skipped methods in `Stardew Valley.dll` (23 baseline + 24 MonoGame-API skips; the compat DLL should remove the latter), the zero-return P/Invoke stubs for Galaxy/Steam/SkiaSharp/TextCopy/Win32 (calls reaching them see NULL/0; SkiaSharp screenshot path is patched out) and the new weak BCL stubs (TLS/GSS/EGL are link-only), Debug mono-nx BCL size overhead (225 MB NRO: ELF text+rodata+data ~178 MB + 47 MB RomFS), SMAPI/baked mods (not part of this vanilla run), the optional `Newtonsoft.Json.dll` companion (absent in 1.6.15), and the mod patcher path (not exercised; no mods staged).
4. **CALL26 headroom.** With the method tables before `.rodata`, `.text` is 102.30 MiB vs the ±128 MiB range (~26 MiB headroom); the AOT `.data.rel.ro` total is 1.00 MiB. Adding mods/LLVM AOT/more BCL modules can exceed the range and would need method tables split or further `.text` shrinkage. `aot-method-tables.ld`'s `*/aot/obj/*.o` pattern requires the AOT objects to stay under an `aot/obj/` path.
5. **CoreLib Debug `Debug.Fail`/`Debug.Assert` remain fatal.** The HOME path is fixed, but any other assertion in the Debug mono-nx BCL (including `PathInternal.IsDirectorySeparator` for a relative `Directory.CreateDirectory`, or `PersistedFiles` `Debug.Assert`s) still terminates the process; a Release mono-nx BCL/runtime would remove these. `STARDEWMAPI_NX_PINVOKE_STUBS=0`, `AOT_METHOD_TABLES=0`, `BCL_NATIVE_STUBS=0` are the escape hatches if a stage provides real shims/scripts.
6. **Hardware validation** (hbmenu/title takeover, `exit_process_on_end = true`, heap split, SD write permissions) still pending.

---

## 6. Verification commands run

- `bash -n scripts/stage_link.sh` → exit 0.
- `stage_link.sh --dry-run` (vanilla env) → exit 0, shows auto-added `pinvoke_stubs.c` + `-I` and forwarded hooks.
- `stage_link.sh` real run on the retained vanilla AOT set (env-var hooks only) → exit 0; NRO 225,352,060 B SHA-256 `4fca0b24…` (verify: `nm -u` 0, 71 AOT modules, 86+17 weak stubs + weak `eglGetProcAddress`/`gnu_get_libc_version`, `.mono_aot_method_tables` 1,002,484 B R-only before `.rodata`, `build.log` 0 warning/error lines, `link-manifest.json` JSON valid via `python3 -m json.tool`).
- `stage_link.sh` hello e2e relink (no hooks) → exit 0, NRO 61,464,260 B SHA-256 `51dddeaa…`, `nm -u` 0, 7 AOT modules, 0 kept stub symbols, 0 build warnings; NeXium boot writes `HELLO_AOT_NX_MARKER` / `managed Main returned` / `Terminating application`.
- NeXium 0.1.0 vanilla boot of the repo NRO (`NEXIUM_DATA_ROOT` isolated, `NEXIUM_DIAG=lite`, `NEXIUM_LOG_LEVEL=debug`) → writes `sdmc\stardew\home\.local\share\StardewValley\ErrorLogs\NullPlayer_457405637_203180.txt` (405 B) and logs the `GameRunner..ctor` `ExecutionEngineException`; no `Debug.Fail` / `Unable to get home directory` / `PathInternal` lines. Emulator killed, no `nexium` processes left, migrated NRO copy removed.

Scratch artifacts (outside the repo): `C:\Users\DreadLord\AppData\Local\Temp\opencode\bringup-v2\` — `work\` (retained AOT/patch copies + final `build\link`), `hello-work\`, `inputs\`, `nexium-vanilla-data\`, `nexium-hello-data\`, logs (`stage_link-v2.log`, `stage_link-hello-final.log`, `verify_link-final.log`, `verify_hello-final.log`, `boot-vanilla-v2.log`, `boot-hello-v2-final.log`, `launcher-*.log`, `nexium-*.log`), `boot_nexium.ps1`, and helper scripts in `scripts\`. The original `vanilla-e2e\` tree is untouched (only read/copied).
