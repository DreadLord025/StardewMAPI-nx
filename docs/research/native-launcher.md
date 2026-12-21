# Native launcher (`src/native`) + `stage_link.sh` — end-to-end hello AOT NRO

> **SD root update (2026-12-21, `work/sd-data-root`):** all SD runtime paths moved from `sdmc:/stardew/...`
> to `sdmc:/switch/StardewMAPI-nx/...` (POSIX `/switch/StardewMAPI-nx/...`), next to the NRO/NSP. Paths below
> were mechanically updated; earlier run logs and code excerpts that still show `sdmc/stardew/...` host mount
> paths or `stardew/...` payload-relative paths refer to the previous layout.

> **Per-run dated launcher logs (2026-12-21, `work/dated-logs`):** `file_io_redirect` is now the
> strftime template `sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log`, expanded
> once at start-up by `src/native/shared/log_path.c` (local time; same-second relaunch gets `-2`, `-3`, …
> before the extension; a path without `%` is used unchanged). The launcher log moved from
> `logs/launcher.log` into the `logs/launcher/` subdirectory so SMAPI's top-level `PurgeNormalLogs()`
> enumeration no longer stats the open, redirected launcher log (hardware mods-NSP crash, see §9).
> References to `sdmc:/switch/StardewMAPI-nx/logs/launcher.log` below describe the original template and
> earlier runs unless noted.

**Date:** 2026-12-20  
**status: native launcher + stage_link implemented; e2e stage_aot → stage_link NRO booted in NeXium 0.1.0 with HELLO_AOT_NX_MARKER** — `hello.dll` was trimmed/AOT-compiled with the hardened `scripts/stage_aot.sh` (7 modules, CoreLib first), linked by the real `scripts/stage_link.sh` + `src/native/Makefile` inside `stardewmapi-nx-toolchain:20260219-rel3`, and booted under `MONO_AOT_MODE_FULL`. The resulting `StardewMAPI-nx.nro` is 61,464,260 bytes (SHA-256 `94a146f9…d3b1d2a`), contains 7 AOT module symbols, has 0 undefined symbols and built with 0 compiler warnings; the SD log shows `Hello from StardewMAPI-nx Mono AOT!`, `HELLO_AOT_NX_MARKER`, the launcher completion marker and `Terminating application`.

> **Marker naming note:** the product launcher logs markers with the `stardewmapi-nx:` prefix (`stardewmapi-nx: managed Main returned`), not the hello bring-up launcher's `hello-aot:` prefix. The managed hello app still prints `Hello from StardewMAPI-nx Mono AOT!` / `HELLO_AOT_NX_MARKER`.

---

## 1. Result

| Item | Value |
|---|---|
| NRO | `<workdir>/build/link/StardewMAPI-nx.nro` (temp: `C:\Users\DreadLord\AppData\Local\Temp\opencode\link-e2e\workdir\build\link\StardewMAPI-nx.nro`) |
| NRO size / SHA-256 | 61,464,260 B / `94a146f99b51bbed2d5aa28e1c93bde7c0ba4b1342299db1054cf1230d3b1d2a` |
| NRO magic | `HOMEBREW` at 0x0, `NRO0` at 0x10 (`magic=0x304f524e`, `file_offset=16`); body 27,258,880 B, RomFS 34,188,940 B at 0x1a03038 (NeXium log) |
| ELF | 87,491,728 B / SHA-256 `7b55e5d81bc947a50aa415aaa573a11dacbbfe86b82f14d4233d00bf4b287166`; `size`: text 26,939,352 / data 313,680 / bss 621,928 / dec 27,874,960 |
| Map | 10,410,883 B / SHA-256 `c133ac7bd4cfc688dc5fd93dfe5b7acfbce431c29ff8041b2b6bc64db3d94af7` |
| NACP | 16,384 B (`nacptool --create "StardewMAPI-nx E2E" "StardewMAPI-nx contributors" "0.1.0-e2e"`) |
| RomFS contents | 9 files: 7 trimmed DLLs (`hello.dll` 5,120 B, `System.Collections.Concurrent.dll` 22,016 B, `System.Console.dll` 21,504 B, `System.Diagnostics.DiagnosticSource.dll` 95,232 B, `System.Private.CoreLib.dll` 2,136,576 B, `System.Runtime.dll` 5,632 B, `System.Runtime.Serialization.Formatters.dll` 6,144 B), `icudt77l.dat` 31,895,376 B, `aot_config.ini` 228 B (`6a157eb2…59d74ff`) |
| AOT objects / modules | 7 objects (48,261,496 B; `.text` 12,762,656 B); 7 `mono_aot_module_*_info` symbols, `mono_aot_module_System_Private_CoreLib_info` registered first (header order) |
| Link warnings / undefined symbols | 0 compiler warnings; `aarch64-none-elf-nm -u` → 0 undefined symbols |
| Build log | `build.log` 7,554 B, SHA-256 `402c6f3c237178a09a17c04e4954a90cb5bf721ca4ec92e4422a58dec9a6cc4c` |
| Link manifest | `link-manifest.json` 1,524 B, SHA-256 `c0a1d6d6556f70aad1cb1c5871c5aa95fdd83ab38518105f3996c475e18fdb5f` (changes with `generatedAt`/`title`/`version`) |
| AOT manifest SHA-256 | `b613249a998ace4d8ce3bacbcb6108ed9601074e08b6ac8a054bcde0c7a70d1f` |
| Toolchain | `stardewmapi-nx-toolchain:20260219-rel3` (devkitA64 GCC 15.2.0, GNU Make 4.3, mono-nx SDK `/opt/mono-nx-sdk` rel-3) |
| NeXium boot | NeXium 0.1.0, `NEXIUM_DATA_ROOT=...\link-e2e\nexium-data`, `NEXIUM_DIAG=lite`, `NEXIUM_LOG_LEVEL=debug`; SD log `sdmc\switch\StardewMAPI-nx\hello-link.log` (517 B, 18 lines); emulator log `logs\nexium-20261220-005234.log` (72,618 B); guest killed after `Terminating application` |

The NRO hash was identical across two consecutive `stage_link.sh` runs with the same inputs (`94a146f9…d3b1d2a`), i.e. the link is reproducible for fixed AOT inputs.

---

## 2. What changed

| Path | Change |
|---|---|
| `src/native/Makefile` | New. Compiles `main.c` + `shared/` (`-std=gnu17 -Wall -Wextra -Wpedantic`, third-party headers via `-isystem`), links AOT objects + mono-nx static runtime + libnx inside `-Wl,--start-group … --end-group`, generates/installs `aot_config.ini`, runs `nacptool` + `elf2nro`. Honours every `stage_link.sh` variable and the optional hooks below. |
| `src/native/main.c` | New Switch launcher: creates SD log dirs, `romfsInit()`, `chdir("romfs:/")`, `application_initialize("romfs:/aot_config.ini")`, registers modules from `#include "mono_aot_modules.h"` (`STATIC_MONO_SYM`), `mono_jit_set_aot_mode(MONO_AOT_MODE_FULL)`, `application_configure_mono()`, `mono_jit_init`, `mono_domain_assembly_open(domain, g_config.default_assembly)`, `mono_jit_exec`, `mono_jit_cleanup`, `romfsExit`, `application_terminate`, explicit `svcExitProcess()` only when `exit_process_on_end` is false. Derived from `native/hello/main.c` → exelix11/mono-nx (MIT). |
| `src/native/aot_config.ini` | New default template: `logging = true`, `icu = romfs:/icudt77l.dat`, `assembly_dir = /`, `config_dir = /`, `default_assembly = /Stardew Valley.dll`, `file_io_redirect = sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log` (was `logs/launcher.log`; §9), `exit_process_on_end = true`. |
| `src/native/shared/` | New verbatim copy of `native/hello/shared/` (exelix11/mono-nx MIT helpers + `third_party/ini` benhoyt/inih BSD-3-Clause, `LICENSE`, `README.md`). |
| `src/native/README.md` | New: contract table, config precedence, hook table, direct usage, evolution notes, attribution. |
| `scripts/stage_link.sh` | Replaced placeholder status/messages with the implemented flow: verifies AOT `romfs/` + `romfs/icudt77l.dat`, forwards optional hook env vars (`DEFAULT_ASSEMBLY`, `LAUNCHER_LOG`, `EXTRA_SOURCES`, `EXTRA_CFLAGS`, `EXTRA_LDFLAGS`, `EXTRA_LIBS`, `MGRUNTIME_LIB_DIR`, `MGRUNTIME_INCLUDE_DIR`, `VULKAN_LIB_DIR`, `VULKAN_HEADERS_DIR`), logs `NATIVE_OVERLAY_DIR` when present, adds `aotObjects`, `romfsFiles`, `romfsBytes`, `nroMagicOffset` to `link-manifest.json` and updates the manifest notes. CLI, exit codes and RomFS merge order (AOT → patch → prepare overlay) unchanged. |
| `scripts/README.md` | Updated the `stage_link.sh` status row, quick-start link comment and `### stage_link.sh` section only. |
| `docs/research/native-launcher.md` | This report. |

No files outside these paths were edited; `native/hello/`, `native/vk-smoke/`, `native/mgruntime/`, `.sln` and other READMEs were not touched. No game files are in the repo; all build artifacts live in `C:\Users\DreadLord\AppData\Local\Temp\opencode\link-e2e\`.

---

## 3. Launcher contract (`src/native/Makefile`)

| Variable | Default | Notes |
|---|---|---|
| `TARGET` | `StardewMAPI-nx` | Outputs `$(OUT_DIR)/$(TARGET).nro/.elf/.map`, `$(BUILD_DIR)/$(TARGET).nacp` |
| `APP_TITLE`, `APP_AUTHOR`, `APP_VERSION` | `StardewMAPI-nx`, `StardewMAPI-nx contributors`, `0.0.0-dev` | `nacptool --create` metadata |
| `MONO_NX_SDK` / `MONO_NX_ROOT` | `/opt/mono-nx-sdk` / `$(MONO_NX_SDK)/dotnet_runtime` | SDK rel-3 paths checked by `check-sdk` (mono headers, `libmonosgen-2.0.a`, 4 component stubs, 3 `libSystem.*.Native.a`, ICU headers/libs, `libz.a`, tools) |
| `AOT_DIR`, `AOT_OBJECTS`, `AOT_HEADER` | `<native>/../../build/aot`, `…/obj`, `…/mono_aot_modules.h` | `AOT_HEADER`'s directory is on `-I`; `AOT_OBJECTS/*.o` are all linked |
| `ROMFS_DIR` / `ROMFS` | `$(BUILD_DIR)/romfs` | Must contain `icudt77l.dat` (`check-romfs`); `elf2nro --romfsdir=…` |
| `OVERLAY_DIR`, `NATIVE_OVERLAY_DIR` | — | `NATIVE_OVERLAY_DIR`: `*.h` added to include path, `*.o`/`*.a` linked, `aot_config.ini` fallback config |
| `OUT_DIR`, `BUILD_DIR` | `<native>/out`, `<native>/build` | NRO/ELF/map in `OUT_DIR`; objects + `.nacp` in `BUILD_DIR` |
| `ICON` | — | Optional JPEG passed to `elf2nro --icon=` |
| `DEVKITPRO`, `PORTLIBS`, `CROSS` | `/opt/devkitpro`, `$(DEVKITPRO)/portlibs/switch`, `aarch64-none-elf-` | `-specs=$(DEVKITPRO)/libnx/switch.specs`, `-lnx`, `nacptool`, `elf2nro` |

`aot_config.ini` precedence (generated by `install-romfs-config`):
1. `$(ROMFS_DIR)/aot_config.ini` already staged from the prepare/overlay/patch RomFS — never rewritten;
2. `$(NATIVE_OVERLAY_DIR)/aot_config.ini`;
3. template `src/native/aot_config.ini`.

`DEFAULT_ASSEMBLY` and `LAUNCHER_LOG` rewrite the `default_assembly = …` and `file_io_redirect = …` lines of the generated config (template / native-overlay source only). `LAUNCHER_LOG` may contain strftime tokens such as `%Y%m%d-%H%M%S`; the launcher expands them at start-up (§9), and a fixed path without `%` is used as-is.

Optional hooks forwarded by `stage_link.sh` when set in the environment:

| Hook | Effect |
|---|---|
| `EXTRA_SOURCES` | Extra C sources compiled with `-Wall -Wextra -Wpedantic -std=gnu17` and linked (P/Invoke stubs) |
| `EXTRA_CFLAGS`, `EXTRA_LDFLAGS` | Extra compile/link flags |
| `EXTRA_LIBS` | Extra archives/flags inside the `--start-group` (e.g. turbo `switch_elf_stubs.o`) |
| `MGRUNTIME_LIB_DIR`, `MGRUNTIME_INCLUDE_DIR` | `-L`/`-I` + `libmgruntime.a`, `libSDL2.a`, `libFAudio.a` |
| `VULKAN_LIB_DIR`, `VULKAN_HEADERS_DIR` | `-L`/`-I` + `-lvulkan -lexpat -lzstd` (turbo-switch-vulkan) |
| `DEFAULT_ASSEMBLY`, `LAUNCHER_LOG` | Config line overrides above |

Link group order: AOT objects → `libSystem.IO.Compression.Native.a`, `libSystem.Globalization.Native.a`, `libSystem.Native.a` → `libicui18n.a`, `libicuuc.a`, `libicudata.a` → `libmonosgen-2.0.a`, four mono component stubs → `libz.a` → native-overlay archives → `MGRUNTIME`/Vulkan libs → `EXTRA_LIBS`; then `-pthread -lnx -lm -lstdc++` (same recipe as `native/hello/build.sh`, wrapped in `--start-group`).

---

## 4. Exact commands

### 4.1 Temp workspace

```powershell
$e2e = 'C:\Users\DreadLord\AppData\Local\Temp\opencode\link-e2e'
New-Item -ItemType Directory -Force -Path "$e2e\input","$e2e\workdir\build\prepare\overlay\romfs","$e2e\nexium-data\sdmc\switch\StardewMAPI-nx" | Out-Null
Copy-Item -Force 'C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\native\hello\App\bin\Debug\net9.0\hello.dll' "$e2e\input\hello.dll"
# overlay aot_config.ini (hello smoke): default_assembly=/hello.dll, icu=romfs:/icudt77l.dat,
# assembly_dir=/, config_dir=/, logging=true, runtime_logging=false,
# file_io_redirect=sdmc:/switch/StardewMAPI-nx/hello-link.log, exit_process_on_end=true
```

`hello.dll` was the existing Debug `net9.0` build (5,632 B, 2026-12-19 20:27) from `native/hello/App`; `native/hello` was mounted read-only and not rebuilt.

### 4.2 AOT stage (hardened `stage_aot.sh`; no edits to it)

```powershell
docker run --rm --platform linux/amd64 `
  -v "C:/Users/DreadLord/Downloads/Nintendo/StardewMAPI-nx:/repo:ro" `
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/link-e2e/workdir:/workdir" `
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/link-e2e/input:/input:ro" `
  -e STARDEWMAPI_NX_WORKDIR=/workdir `
  stardewmapi-nx-toolchain:20260219-rel3 `
  /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir --assemblies-dir /input --assemblies hello.dll
```

Observed: 1 explicit root `hello.dll` → ILLink 7 DLLs (4 warnings: `IL2026=3, IL2100=1`, 0 errors) → `mono-aot-cross` 7/7 modules, **32,841/33,287 methods** compiled (446 skipped), 48,261,496 B objects, `.text` 12,762,656 B, AOT 11,513 ms, ILLink 3,760 ms; `Registration order: CoreLib first (mono_aot_module_System_Private_CoreLib_info), 7 module symbol(s)`; `Staged ICU data: /workdir/build/aot/romfs/icudt77l.dat (31895376 bytes)`; 7/7 SHA-256 and 7/7 MVID matched between `trimmed/` and `romfs/`; `aot-manifest.json` `status=complete`, `inputs=7`, `symbols=7`, `icuData=romfs/icudt77l.dat`, `mvidValidation.coreLibFirst=true`. Exit 0.

### 4.3 Link stage (`stage_link.sh` + `src/native`)

```powershell
docker run --rm --platform linux/amd64 `
  -v "C:/Users/DreadLord/Downloads/Nintendo/StardewMAPI-nx:/repo:ro" `
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/link-e2e/workdir:/workdir" `
  -e STARDEWMAPI_NX_WORKDIR=/workdir `
  stardewmapi-nx-toolchain:20260219-rel3 `
  /bin/bash /repo/scripts/stage_link.sh --workdir /workdir --version 0.1.0-e2e --title "StardewMAPI-nx E2E"
```

Observed: `AOT objects: 7`; `RomFS stage: /workdir/build/link/romfs (9 files, 34187828 bytes)`; `make -C /repo/src/native -j 20 …` compiled `main.c` + 5 shared sources warning-clean, linked 7 AOT objects (`[native] built …/StardewMAPI-nx.elf`), `nacptool`, `elf2nro` → `[native] built /workdir/build/link/StardewMAPI-nx.nro (61464260 bytes)`; `link stage complete: … (61464260 bytes, sha256 94a146f9…d3b1d2a)`. Exit 0. Git Bash equivalent: prefix the command with `MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*'` and use `cygpath -m` for the `-v` host paths.

### 4.4 Artifact validation (container)

```powershell
docker run --rm --platform linux/amd64 `
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/link-e2e/workdir:/workdir:ro" `
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/link-e2e:/verify:ro" `
  --entrypoint /bin/bash stardewmapi-nx-toolchain:20260219-rel3 /verify/verify.sh
docker run --rm --platform linux/amd64 `
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/link-e2e/workdir:/workdir:ro" `
  -v "C:/Users/DreadLord/AppData/Local/Temp/opencode/link-e2e:/verify:ro" `
  --entrypoint /bin/bash stardewmapi-nx-toolchain:20260219-rel3 /verify/verify2.sh
```

Key output:

```text
   text    data     bss     dec     hex filename
26939352  313680  621928 27874960 1a95690 /workdir/build/link/StardewMAPI-nx.elf
NRO first 64 bytes: 20 00 00 14 f0 00 00 00 48 4f 4d 45 42 52 45 57 4e 52 4f 30 ...
ascii: .......HOMEBREWNRO0...
NRO magic at 0x8: HOMEBREW
NRO magic at 0x10: NRO0
aot module symbols (7):
00000000019f3370 D mono_aot_module_hello_info
00000000019f35e0 D mono_aot_module_System_Collections_Concurrent_info
00000000019f3850 D mono_aot_module_System_Console_info
00000000019f3ac0 D mono_aot_module_System_Diagnostics_DiagnosticSource_info
00000000019f6510 D mono_aot_module_System_Private_CoreLib_info
00000000019f6770 D mono_aot_module_System_Runtime_info
00000000019f69d0 D mono_aot_module_System_Runtime_Serialization_Formatters_info
undefined count: 0
link-manifest.json: json.tool OK
aot-manifest.json: json.tool OK
warnings in build.log: 0
```

`link-manifest.json` excerpt (final run):

```json
{
  "schema": "stardewmapi-nx.link/1",
  "status": "complete",
  "devkitpro": "/opt/devkitpro",
  "sdk": "/opt/mono-nx-sdk",
  "nativeDir": "/repo/src/native",
  "title": "StardewMAPI-nx E2E",
  "author": "StardewMAPI-nx contributors",
  "version": "0.1.0-e2e",
  "aotManifestSha256": "b613249a998ace4d8ce3bacbcb6108ed9601074e08b6ac8a054bcde0c7a70d1f",
  "aotObjects": 7,
  "romfs": "romfs",
  "romfsFiles": 9,
  "romfsBytes": 34187828,
  "nroMagicOffset": 16,
  "nro": {"path": "StardewMAPI-nx.nro", "bytes": 61464260, "sha256": "94a146f99b51bbed2d5aa28e1c93bde7c0ba4b1342299db1054cf1230d3b1d2a"},
  "elf": {"path": "StardewMAPI-nx.elf", "bytes": 87491728, "sha256": "7b55e5d81bc947a50aa415aaa573a11dacbbfe86b82f14d4233d00bf4b287166"},
  "map": {"path": "StardewMAPI-nx.map", "bytes": 10410883, "sha256": "c133ac7bd4cfc688dc5fd93dfe5b7acfbce431c29ff8041b2b6bc64db3d94af7"},
  "buildLog": "build.log",
  "notes": [
    "Native launcher src/native links the AOT objects, mono-nx static runtime libraries and libnx with aarch64-none-elf-gcc, then packages the staged RomFS with nacptool and elf2nro.",
    "End-to-end validated with hello.dll (stage_aot -> stage_link -> NRO boot in NeXium 0.1.0); a full Stardew Valley link additionally needs the MonoGame/SDL2/FAudio/Vulkan hooks and P/Invoke stubs (see docs/research/native-launcher.md)."
  ]
}
```

### 4.5 NeXium 0.1.0 boot

```powershell
$e2e  = 'C:\Users\DreadLord\AppData\Local\Temp\opencode\link-e2e'
$root = "$e2e\nexium-data"
$nro  = "$e2e\workdir\build\link\StardewMAPI-nx.nro"
New-Item -ItemType Directory -Force -Path "$root\sdmc\switch\StardewMAPI-nx" | Out-Null
if (Test-Path "$env:APPDATA\NeXium\NRO\StardewMAPI-nx.nro") { Remove-Item -Force "$env:APPDATA\NeXium\NRO\StardewMAPI-nx.nro" }
$env:NEXIUM_DATA_ROOT = $root; $env:NEXIUM_DIAG = 'lite'; $env:NEXIUM_LOG_LEVEL = 'debug'
$p = Start-Process 'C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe' -ArgumentList $nro `
  -WorkingDirectory 'C:\Users\DreadLord\Downloads\nexium-windows-x86_64' -PassThru
# waited until sdmc\switch\StardewMAPI-nx\hello-link.log contained "Terminating application" (~2.6 s), then:
Stop-Process -Id $p.Id -Force
Remove-Item -Force "$env:APPDATA\NeXium\NRO\StardewMAPI-nx.nro"   # NeXium's migration copy, cleaned after the run
```

As expected for NeXium 0.1.0 with `exit_process_on_end = true`, the guest does not exit by itself after the applet-exit IPC (it sleeps in `_appletInfiniteSleepLoop`; the debug log shows the benign `[spin-detected]` warnings, PC in `svcSleepThread`), so the emulator was killed once the SD log was complete. No `nexium.exe` processes or containers remained after the test.

---

## 5. NeXium log evidence

### 5.1 SD log `nexium-data\sdmc\switch\StardewMAPI-nx\hello-link.log` (517 B, 18 lines, complete)

```text
--- starting log ---
libnx heap: 0x400000000-0x430000000 (768 MB)
mono heap: 0x430000000-0x460000000 (768 MB)
ICU initialized successfully. Default converter: UTF-8

CLDR version: 47.0.0.0

stardewmapi-nx: registering AOT modules
stardewmapi-nx: mono_jit_init
stardewmapi-nx: Loading assembly /hello.dll
stardewmapi-nx: mono_jit_exec
Hello from StardewMAPI-nx Mono AOT!
HELLO_AOT_NX_MARKER
Are we on switch? True
Runtime: 9.0.3
Sum of squares 1..10 = 385
stardewmapi-nx: managed Main returned
Terminating application
```

Markers verified present: `Hello from StardewMAPI-nx Mono AOT!`, `HELLO_AOT_NX_MARKER`, `stardewmapi-nx: managed Main returned` (the launcher completion marker; `native/hello` prints `hello-aot: managed Main returned`), `Terminating application`.

### 5.2 Emulator debug log `nexium-data\logs\nexium-20261220-005234.log` (72,618 B)

```text
[00:52:35.484] [DEBUG] [nexium_loader::nro] NRO: magic=0x304f524e, version=0, size=27258880, file_offset=16
[00:52:35.484] [ INFO] [nexium_loader::nro] NRO: romfs (34188940 bytes) at file offset 0x1a03038 (zero-copy slice)
[00:52:35.488] [ INFO] [nexium_kernel::boot]   Writing NRO (61464260 bytes) at 0x100000000 from mmap (split at 0x19b2000)
[00:52:35.565] [ INFO] [nexium_runner::boot] Starting emulation loop
[00:52:35.700] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: stardewmapi-nx: registering AOT modules
[00:52:35.701] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: stardewmapi-nx: mono_jit_init
[00:52:35.982] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: stardewmapi-nx: Loading assembly /hello.dll
[00:52:35.989] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: stardewmapi-nx: mono_jit_exec
[00:52:36.162] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: stardewmapi-nx: managed Main returned
[00:52:36.170] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: Terminating application
```

(`Detected homebrew wrapper, NRO body starts at offset 16` also logged; managed `Console.WriteLine` lines go to the SD log via the `file_io_redirect` devoptab, not `svcOutputDebugString`.)

---

## 6. Robustness and configuration checks

All run in the same toolchain image (scripts: `verify.sh`, `verify2.sh`, `negtest.sh`, `cfgtest.sh` in `link-e2e\`):

| Check | Result |
|---|---|
| `stage_link.sh --help` | exit 0 |
| `stage_link.sh --workdir /workdir --dry-run` | exit 0; prints full `make -C /repo/src/native …` command with all contract variables |
| Dry-run with hook env (`EXTRA_SOURCES`, `EXTRA_CFLAGS`, `EXTRA_LDFLAGS`, `EXTRA_LIBS`, `MGRUNTIME_LIB_DIR`, `MGRUNTIME_INCLUDE_DIR`, `VULKAN_LIB_DIR`, `VULKAN_HEADERS_DIR`, `DEFAULT_ASSEMBLY`, `LAUNCHER_LOG`) | exit 0; all 10 hooks forwarded in the make command |
| Missing native Makefile (`--native-dir` empty dir) | exit 3, `ERROR: No launcher Makefile found at …/Makefile` + hints |
| Missing AOT stage (`--aot-dir …/nope`) | exit 3, `ERROR: AOT manifest not found: …/aot-manifest.json` |
| AOT dir with complete manifest/object/header but `romfs` without `icudt77l.dat` | exit 3, `ERROR: AOT RomFS ICU data missing: …/romfs/icudt77l.dat` |
| AOT manifest `"status": "incomplete"` | exit 1, `ERROR: AOT manifest is not complete` |
| Template config generation (no overrides) | `default_assembly = /Stardew Valley.dll`, `file_io_redirect = sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log` (originally `logs/launcher.log`, §9), `exit_process_on_end = true`, `icu = romfs:/icudt77l.dat` |
| `DEFAULT_ASSEMBLY=/hello.dll`, `LAUNCHER_LOG=sdmc:/switch/StardewMAPI-nx/default-link.log` (or a `%Y%m%d-%H%M%S` path) | both lines rewritten by `sed`, `%` tokens kept intact, rest of template unchanged |
| Staged `aot_config.ini` already in `ROMFS_DIR` | kept untouched (`[native] romfs: keeping staged aot_config.ini`) |
| `NATIVE_OVERLAY_DIR/aot_config.ini` fallback + overrides | used as source, override lines rewritten |
| Full link with no overlay config (`--prepare-dir /workdir/empty-prepare --out-dir /workdir/build/link-default`) | exit 0; default template installed (`default_assembly = /Stardew Valley.dll`), NRO 61,464,900 B, SHA-256 `85dba6c94d27f84eec58fc2368271babec315993e06beed4ccf89a686fb868af` |
| `bash -n scripts/stage_link.sh` (Git Bash) | exit 0 |

---

## 7. Limitations and next steps

1. **Full Stardew Valley link not yet run.** The E2E uses `hello.dll` with the Debug rel-3 BCL/runtime. A game link needs the 340.61 MiB / 71-module AOT object set from the hardened AOT stage plus `direct-pinvoke` stubs for ~2,988 undefined symbols (Galaxy/Skia/Steam/Win32/SDL/clipboard/…), and MonoGame/SDL2/FAudio/Vulkan static libs. The hooks (`MGRUNTIME_LIB_DIR`, `MGRUNTIME_INCLUDE_DIR`, `VULKAN_LIB_DIR`, `VULKAN_HEADERS_DIR`, `EXTRA_SOURCES`, `EXTRA_LIBS`, `EXTRA_CFLAGS`, `EXTRA_LDFLAGS`) and native-overlay `*.o`/`*.a` are implemented and their forwarding is verified, but they were not exercised with real mgruntime/turbo archives in this run.
2. **Default game config embedded but not booted.** `default_assembly = /Stardew Valley.dll`, `sdmc:/switch/StardewMAPI-nx/logs/launcher.log` and `exit_process_on_end = true` are in the template and in the `link-default` NRO; booting it requires game AOT objects (not kept in the temp AOT-hardening workspace).
3. **Hardware not tested.** `exit_process_on_end = true` is the hardware exit path (libnx applet-exit + `svcExitProcess`); NeXium 0.1.0 never finishes that path, so the launcher's `svcExitProcess()` fallback only applies to emulator configs with `exit_process_on_end = false`. Real-hardware validation (title takeover heap split, applet exit, SD log at `sdmc:/switch/StardewMAPI-nx/logs/launcher.log`) is the next step: copy the NRO to the SD card with `tools/mtp-tool` (not done here; no copy was made) and launch from hbmenu.
4. **Launcher marker prefix.** Markers are `stardewmapi-nx: …`; `native/hello`'s `hello-aot:` prefix is not emitted by the product launcher.
5. **Debug mono-nx rel-3 baseline / size.** Same as hello: Debug BCL (runtime reports 9.0.3), 31.9 MB full `icudt77l.dat`, no LLVM AOT. The link uses no `--gc-sections` by default (can be enabled with `EXTRA_LDFLAGS=-Wl,--gc-sections`); trimmed ICU/invariant culture and Release runtime/LLVM are future toolchain work.
6. **`stage_aot.sh` header comment.** The generated `mono_aot_modules.h` still contains a `/* TODO: confirm the launcher registration macro (mono-nx uses STATIC_MONO_SYM). */` comment; the macro is now confirmed (`STATIC_MONO_SYM(x)` in `src/native/main.c`), but `stage_aot.sh` was not edited per scope. The same applies to the AOT manifest note `TODO: confirm the launcher registration macro and RomFS layout against src/native`.
7. **`stage_link.sh` requires the mono-nx SDK** (rel-3 layout) in addition to devkitPro; it is designed to run inside the toolchain image (or base devkitPro image with `<workdir>/toolchain/mono-nx-sdk` / `MONO_NX_SDK`), matching `stage_aot.sh`; there is no host-side Docker re-exec.
8. **`NATIVE_OVERLAY_DIR` config/header/object collection** and the hook variables are not prefixed (`STARDEWMAPI_NX_*`) for backward compatibility; they only take effect when explicitly set.
9. **`aot_config.ini` `sed` overrides** are simple line substitutions — avoid `|`, `&` or newlines in `DEFAULT_ASSEMBLY` / `LAUNCHER_LOG` (`%` strftime tokens are fine).

---

## 8. Evidence trail (all outside the repo)

| Item | Path |
|---|---|
| Temp workspace | `C:\Users\DreadLord\AppData\Local\Temp\opencode\link-e2e\` |
| Input | `link-e2e\input\hello.dll` (5,632 B) |
| AOT stage output | `link-e2e\workdir\build\aot\` (`aot-manifest.json`, `mono_aot_modules.h`, `obj\` 7 objects, `romfs\` 7 DLLs + `icudt77l.dat`, logs) |
| Link overlay | `link-e2e\workdir\build\prepare\overlay\romfs\aot_config.ini` |
| Link output | `link-e2e\workdir\build\link\` (`StardewMAPI-nx.nro`, `.elf`, `.map`, `build.log`, `link-manifest.json`, `romfs\`, `build\StardewMAPI-nx.nacp`) |
| Default-config link | `link-e2e\workdir\build\link-default\` (NRO 61,464,900 B, SHA-256 `85dba6c9…b868af`) |
| NeXium data root | `link-e2e\nexium-data\` (`sdmc\switch\StardewMAPI-nx\hello-link.log`, `sdmc\stardew\logs\` created by launcher mkdir, `logs\nexium-20261220-004802.log` and `nexium-20261220-005234.log`) |
| Logs of checks | `link-e2e\stage_aot.log`, `stage_link.log`, `stage_link_default.log`, `verify.log`, `verify2.log`, `negtest.log`, `cfgtest.log`; scripts `probe.sh`, `verify.sh`, `verify2.sh`, `negtest.sh`, `cfgtest.sh` |
| `%APPDATA%\NeXium\NRO` | migrated `StardewMAPI-nx.nro` removed after each boot; folder left empty |

---

## 9. Per-run dated launcher logs + SMAPI `PurgeNormalLogs()` fix (2026-12-21, `work/dated-logs`)

**Hardware bug.** With the mods NSP, the launcher log ended at
`SMAPI bootstrap failed: System.IO.IOException: error : '/switch/StardewMAPI-nx/logs/launcher.log'`,
thrown from `StardewModdingAPI.Framework.SCore.PurgeNormalLogs()` →
`DirectoryInfo.EnumerateFiles()` → `FileInfo` stat on the open, actively
redirected `launcher.log` (libnx/newlib stat error on the Switch FS). SMAPI
aborted before opening the game window.

**Root cause in SMAPI (confirmed in `external/Switch-Smapi`).**
`upstream/SMAPI/src/SMAPI/Framework/SCore.cs:2708-2734`: `PurgeNormalLogs()`
builds `new DirectoryInfo(Constants.LogDir)` and iterates
`logsDir.EnumerateFiles()` (top level only, no `SearchOption.AllDirectories`),
constructing a `FileInfo` for every entry and reading `logFile.Name` **before**
the `SMAPI-` prefix filter and before the `ForceDelete` `try`/`catch`. Each
`FileInfo` needs a stat; the open launcher log fails that stat on Switch.
`Constants.LogDir` is `/switch/StardewMAPI-nx/logs`
(`upstream/SMAPI/src/SMAPI/Constants.cs:104` `PlatformHost.Current.LogDir` →
`SwitchHostPaths.LogDir`; the hardware error text `'/switch/StardewMAPI-nx/logs/launcher.log'`
confirms it at runtime) and stays unchanged so `SMAPI-latest.txt` /
`SMAPI-crash.txt` keep working.
A subdirectory is not returned by the top-level enumeration, so a launcher log
under `logs/launcher/` is never enumerated or stat'ed by `PurgeNormalLogs()`.
(If a future SMAPI starts recursing, the isolated `logs/launcher/` directory is
still the safe location.)

**Changes.**
- `src/native/shared/log_path.c/.h` (new, added to Makefile `SHARED_SOURCES`):
  `log_path_resolve(tmpl, now, out, cap)` — no `%` → unchanged; otherwise
  `strftime` with `localtime_r` (`gmtime_r` fallback); if the expanded path
  already exists (same-second relaunch) insert `-2`, `-3`, … before the
  extension of the last path component (limit 1000); returns -1 on overflow.
- `src/native/shared/core.c` `application_initialize()`: expand
  `g_config.file_io_redirect` with `time(NULL)` into a `LOG_PATH_MAX` (512)
  buffer before `io_stdio_to_file()`; on failure log the template via
  `io_debugf` and `fatal_error("Failed to expand file_io_redirect path")`;
  after the redirect log `stardewmapi-nx: log file <resolved path>` as the
  log's first marker line. `io_stdio_to_file()` is unchanged (`fopen(..., "a")`,
  unbuffered).
- `src/native/aot_config.ini`: `file_io_redirect = sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log`.
- `src/native/main.c` `launcher_ensure_sdmc_log_dirs()`: also `mkdir`
  `sdmc:/switch/StardewMAPI-nx/logs/launcher` before `application_initialize()`.
- `src/StardewMAPI.Nx.Cli/BuildOrchestrator.cs`: `LauncherLogPath` (default
  `LAUNCHER_LOG` for `--inputs-dir` links) is the dated template path;
  `tests/StardewMAPI.Nx.Cli.Tests/BuildOrchestrationTests.cs` updated.
- Docs: `src/native/README.md`, `scripts/README.md`, `scripts/stage_link.sh`
  comments, `docs/research/smapi-bootstrap.md`, `nsp-packaging.md`,
  `nsp-implementation.md`, `switch-save-compat.md`, `save-load-performance.md`,
  `cli-build-pipeline.md`, this report.

**Behaviour summary.**

| `file_io_redirect` | Result |
|---|---|
| `sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log` | `…/logs/launcher/launcher-20261221-143512.log` (local time; example for 2026-12-21 14:35:12) |
| same second, file exists | `…/launcher-20261221-143512-2.log`, then `-3.log`, … (suffix before the extension) |
| fixed path, no `%` (e.g. `LAUNCHER_LOG=.../hello-link.log`) | unchanged, appended (backward compatible; hello/overlay smoke configs unaffected) |
| expanded path > 512 B or no unique name | `fatal_error("Failed to expand file_io_redirect path")` before Mono starts |

**Verification (host + cross compile; no full link/NSP rebuild in this task).**
- Host test `tests/native/log_path_test.c` (gcc 16.2.0, `-std=gnu17 -Wall -Wextra -Wpedantic -Werror`): all checks pass — no-`%` path unchanged even when the file exists; `%Y%m%d-%H%M%S` expansion; `-2`/`-3`/`-4` collision suffixes with extension; `-2` appended without extension; overflow/invalid args return -1. With `TZ=UTC`, `now=1797863712` prints `sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-20261221-143512.log`.
- devkitA64 GCC 15.2.0 (`stardewmapi-nx-toolchain:20260219-rel3`), Makefile flags + `-Werror`: `main.c`, `switch_saves.c` (`LAUNCHER_CFLAGS`), `shared/core.c` (`SHARED_CFLAGS`), `shared/log_path.c` (`-Wall -Wextra -Wpedantic`) — 0 warnings / 0 errors. (`shared/core.c` has one pre-existing `-Wpedantic` warning at the verbatim `PTHREAD_MUTEX_INITIALIZER` line 13 when `-Wpedantic` is forced; Makefile `SHARED_CFLAGS` does not enable it.)
- Makefile `install-romfs-config` in the toolchain image: default template emits the dated `file_io_redirect`; `LAUNCHER_LOG=...run-%Y%m%d-%H%M%S.log` rewrites the line with `%` intact; fixed `LAUNCHER_LOG=...logs/launcher.log` still rewrites as-is. `stage_link.sh --dry-run` forwards a `%Y%m%d-%H%M%S` `LAUNCHER_LOG` verbatim (and `DEFAULT_ASSEMBLY=/BakedMods.dll`).
- `bash -n scripts/stage_link.sh`: clean.
- `dotnet test tests/StardewMAPI.Nx.Cli.Tests/StardewMAPI.Nx.Cli.Tests.csproj -c Release`: 117 passed, 0 failed (includes `Build_DryRun_DockerWithInputsAndMods_PlansContainerPathsAndHookEnv` asserting the new `LAUNCHER_LOG` default).
- Integration: launcher-only change → relink (`scripts/stage_link.sh`) + repackage NSP; no AOT/patch change. Hardware boot of the repackaged mods NSP is still to be confirmed.
