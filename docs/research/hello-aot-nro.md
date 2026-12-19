# Hello-world Mono AOT NRO — build and NeXium boot (Phase 2, item 1)

**Date:** 2026-12-19  
**status: verified booted in NeXium and on a real Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4)** — the Mono AOT hello-world NRO builds
reproducibly from `native/hello/`, boots in NeXium 0.1.0 under
`MONO_AOT_MODE_FULL`, prints its managed output via `svcOutputDebugString`, and
terminates cleanly (`Process exited` / `Emulation complete: 257000000 cycles,
214 SVCs`).

---

## 1. Result

| Item | Value |
|---|---|
| NRO | `native/hello/out/hello.nro` (git-ignored) |
| Size | 61,464,708 bytes (58.6 MiB) |
| SHA-256 | `1C1AAF0B4112988765729BD02420F9BEE460DB3E31E7730D9946D8F1D81B63BD` (this build) |
| Magic | `HOMEBREW` wrapper at 0x0, `NRO0` (`4e 52 4f 30`) at offset 0x10, `file_offset=16` (same layout as `native/smoke`; NeXium logs `Detected homebrew wrapper, NRO body starts at offset 16`, `magic=0x304f524e`) |
| NRO body | `size=27258880` (text `[0x80, 0x1021080)`, ro `[0x1021000, 0x19b2000)`, data `[0x19b2000, 0x19ff000)`), RomFS 34,189,388 bytes at file offset `0x1a03038` |
| RomFS contents | 7 trimmed DLLs (`hello.dll` 5,120 B, `System.Console.dll`, `System.Private.CoreLib.dll` 2,136,576 B, `System.Runtime.dll`, `System.Collections.Concurrent.dll`, `System.Diagnostics.DiagnosticSource.dll`, `System.Runtime.Serialization.Formatters.dll`), SDK `icudt77l.dat` 31,895,376 B, `aot_config.ini` |
| Runtime mode | `MONO_AOT_MODE_FULL` (no interpreter, no JIT) |
| Linked | `libmonosgen-2.0.a`, 4 mono component stubs, `libSystem.Native.a`, `libSystem.Globalization.Native.a`, `libSystem.IO.Compression.Native.a`, `libicui18n.a`/`libicuuc.a`/`libicudata.a`, `libz.a`, libnx |
| Managed runtime reported by app | `Runtime: 9.0.3` (`Environment.Version`), `Are we on switch? True` |

Size breakdown: ~31.8 MB CoreLib AOT object, ~16 MB other AOT objects, ~32 MB
ICU data file in RomFS, the rest Mono/ICU/zlib static code. This matches
exelix11's note ("a simple hello world produces a huge nro of around 60MB").

### AOT modules (7) and method counts

`build/aot/mono_aot.log`:

| Assembly | AOT object (bytes) | `Compiled:` | Registration symbol (`build/mono_symbols.h`) |
|---|---|---|---|
| `System.Private.CoreLib.dll` | 31,813,256 | 21843/22212 | `mono_aot_module_System_Private_CoreLib_info` (registered first) |
| `hello.dll` | 3,584,240 | 2379/2379 | `mono_aot_module_hello_info` |
| `System.Console.dll` | 3,703,152 | 2502/2502 | `mono_aot_module_System_Console_info` |
| `System.Collections.Concurrent.dll` | 3,827,544 | 2525/2525 | `mono_aot_module_System_Collections_Concurrent_info` |
| `System.Diagnostics.DiagnosticSource.dll` | 5,321,304 | 3591/3668 | `mono_aot_module_System_Diagnostics_DiagnosticSource_info` |
| `System.Runtime.dll` | 4,344 | 0/0 | `mono_aot_module_System_Runtime_info` |
| `System.Runtime.Serialization.Formatters.dll` | 7,656 | 1/1 | `mono_aot_module_System_Runtime_Serialization_Formatters_info` |

ILLink trimmed `App/bin/Debug/net9.0/hello.dll` against the SDK's Debug BCL to
these 7 DLLs; every trimmed DLL is AOT-compiled with
`--aot=full,static,direct-icalls,direct-pinvoke,tool-prefix=aarch64-none-elf-`
and kept in RomFS as metadata.

---

## 2. Sources added to the repo (`native/hello/`)

| Path | Purpose |
|---|---|
| `App/App.csproj` | `net9.0`, `OutputType Exe`, `AssemblyName hello`, `SupportedPlatform libnx` |
| `App/Program.cs` | Top-level hello: P/Invoke `console_ensure_init`/`console_update` (`__Internal`), prints `Hello from StardewMAPI-nx Mono AOT!`, `HELLO_AOT_NX_MARKER`, `OperatingSystem.IsOSPlatform("libnx")`, `Environment.Version`, sums squares 1..10 (385) |
| `global.json` | Pins .NET SDK `9.0.102` (nested under `native/hello`, overrides the repo root's 11.0.101 for this folder; matches the toolchain image) |
| `main.c` | Launcher derived from exelix11/mono-nx `native/aot/source/main.c`: `romfsInit()`, `chdir("romfs:/")`, `application_initialize("romfs:/aot_config.ini")`, `#include "mono_symbols.h"` + `mono_aot_register_module`, `mono_jit_set_aot_mode(MONO_AOT_MODE_FULL)`, `application_configure_mono()`, `mono_jit_init`, `mono_domain_assembly_open`, `mono_jit_exec`, `mono_jit_cleanup`, `romfsExit`, `application_terminate()`, then **`svcExitProcess()`** (see §5.2) |
| `aot_config.ini` | `logging = true`, `icu = romfs:/icudt77l.dat`, `assembly_dir = /`, `config_dir = /`, `default_assembly = /hello.dll`, `svc_io_redirect = true`, `exit_process_on_end = false` |
| `shared/` | exelix11/mono-nx `native/shared` subset (`core.c/.h`, `heap.c`, `io_shims.c`, `io_util.c/.h`, `dl_shim.h`, `dl_shim_base.h`), MIT, plus `third_party/ini/ini.c/.h` (inih, BSD-3-Clause). `LICENSE` and `shared/README.md` record origin (`master` @ `285b277d`) |
| `build.sh` | Host/container dual-mode build script (see §3) |
| `README.md`, `.gitignore` | Usage + attribution; ignores `build/`, `out/`, `App/bin`, `App/obj` |

`dl_shim*.c` is intentionally not used: the AOT build passes `direct-pinvoke`
and the launcher compiles with `-DDLSHIM_DISABLE=1`; the managed P/Invokes to
`__Internal` (`console_ensure_init`, `console_update` from `core.c`) become
direct calls to statically linked symbols.

Note: `THIRD_PARTY_NOTICES.md` at the repo root does not yet mention
exelix11/mono-nx or inih — should be added when this directory is integrated.

---

## 3. Build (reproducible)

Host (Git Bash / any bash), from the repo root:

```sh
bash native/hello/build.sh
```

On the host the script re-executes itself inside the pinned toolchain image
(mounting `native/hello` at `/work`; Docker Desktop needs the `cygpath -m`
Windows path and MSYS arg conversion disabled):

```sh
MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' docker run --rm --platform linux/amd64 \
  -v "<C:/.../StardewMAPI-nx/native/hello>:/work" -w /work \
  stardewmapi-nx-toolchain:20260219-rel3 /bin/bash /work/build.sh
```

Inside the container (`MONO_NX_SDK=/opt/mono-nx-sdk`,
`MONO_NX_ROOT=$MONO_NX_SDK/dotnet_runtime`, `ICU_NX_INSTALL_DIR=$MONO_NX_SDK/icu/libnx`;
devkitA64 env from `/opt/devkitpro/devkita64.sh`):

1. `dotnet build App/App.csproj -c Debug` (SDK **9.0.102**) →
   `App/bin/Debug/net9.0/hello.dll`.
2. ILLink trim:
   ```sh
   dotnet $MONO_NX_ROOT/artifacts/bin/Mono.Linker/Debug/net9.0/illink.dll \
     -x $MONO_NX_ROOT/src/mono/System.Private.CoreLib/src/ILLink/ILLink.Descriptors.xml \
     -x $MONO_NX_ROOT/src/mono/System.Private.CoreLib/src/ILLink/ILLink.LinkAttributes.xml \
     --feature System.Resources.UseSystemResourceKeys true \
     -d $MONO_NX_ROOT/artifacts/bin/mono/libnx.arm64.Debug/ \
     -d $MONO_NX_ROOT/artifacts/bin/runtime/net9.0-libnx-Debug-arm64/ \
     --trim-mode link -out build/trimmed -a App/bin/Debug/net9.0/hello.dll
   ```
3. For each `build/trimmed/*.dll`:
   ```sh
   $MONO_NX_ROOT/artifacts/bin/mono/linux.x64.Debug/cross/linux-x64/libnx-arm64/mono-aot-cross \
     --path=build/trimmed/ \
     --path=$MONO_NX_ROOT/artifacts/bin/mono/libnx.arm64.Debug/ \
     --path=$MONO_NX_ROOT/artifacts/bin/runtime/net9.0-libnx-Debug-arm64/ \
     --aot=full,static,direct-icalls,direct-pinvoke,outfile=build/aot/<name>.dll.o,tool-prefix=aarch64-none-elf- \
     build/trimmed/<name>.dll
   ```
   (`PATH` includes `$DEVKITPRO/devkitA64/bin` so `tool-prefix` finds
   `aarch64-none-elf-as`/`nm`/`ld`.) Each compile prints `Compiled: n/m` and
   `Linking symbol: 'mono_aot_module_<Name>_info'.` (the log format the script
   parses).
4. RomFS staging (`build/romfs`): `build/trimmed/*.dll`, SDK
   `icu/libnx/share/icu/77.1/icudt77l.dat`, `aot_config.ini`.
5. `build/mono_symbols.h` generated from the `Linking symbol:` lines,
   **CoreLib first** then the rest (`STATIC_MONO_SYM(symbol);` lines included by
   `main.c`).
6. Launcher compile: `aarch64-none-elf-gcc` with
   `-march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE -O2 -ffunction-sections -D__SWITCH__ -DU_DISABLE_RENAMING=1 -DDLSHIM_DISABLE=1`
   on `main.c shared/core.c shared/heap.c shared/io_shims.c shared/io_util.c shared/third_party/ini/ini.c`,
   linked with `-specs=$DEVKITPRO/libnx/switch.specs` and (in this order)
   `build/aot/*.o`,
   `libSystem.IO.Compression.Native.a`, `libSystem.Globalization.Native.a`,
   `libSystem.Native.a`, `libicui18n.a`, `libicuuc.a`, `libicudata.a`,
   `libmonosgen-2.0.a`, `libmono-component-debugger-stub-static.a`,
   `libmono-component-diagnostics_tracing-stub-static.a`,
   `libmono-component-hot_reload-stub-static.a`,
   `libmono-component-marshal-ilgen-static.a`, `libz.a`,
   `-pthread -lnx -lm -lstdc++` → `build/hello.elf`.
7. `nacptool --create "StardewMAPI-nx AOT Hello" "StardewMAPI-nx" "1.0.0" build/hello.nacp`
   then `elf2nro build/hello.elf out/hello.nro --nacp=build/hello.nacp --romfsdir=build/romfs`.

Observed end-to-end: `bash exit=0`, `out/hello.nro` 61,464,708 bytes, 7
trimmed DLLs, 7 AOT objects. (GCC emits a harmless
`#pragma message: dlshim disabled...` note to stderr.) Build takes ~1 minute.

---

## 4. NeXium run and observed output

Launcher used for every run (isolated data root, env vars set in the launching
PowerShell, process started with `Start-Process`, killed only by PID after the
log shows completion):

```powershell
$env:NEXIUM_DATA_ROOT = 'C:\Users\DreadLord\AppData\Local\Temp\opencode\aot-hello\nexium-data'
$env:NEXIUM_DIAG = 'lite'          # enables svcOutputDebugString logging
$env:NEXIUM_LOG_LEVEL = 'debug'    # required for OutputDebugString lines
Start-Process 'C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe' `
  -ArgumentList 'C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\native\hello\out\hello.nro' `
  -WorkingDirectory 'C:\Users\DreadLord\Downloads\nexium-windows-x86_64'
```

Log: `C:\Users\DreadLord\AppData\Local\Temp\opencode\aot-hello\nexium-data\logs\nexium-20261219-202852.log`.

### 4.1 Hello NRO — exact log lines (final in-repo build)

Boot markers:

```text
[20:28:54.939] [ INFO] [nexium_runner::boot] Booting NRO: C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\native\hello\out\hello.nro
[20:28:54.940] [DEBUG] [nexium_loader::nro] NRO: magic=0x304f524e, version=0, size=27258880, file_offset=16
[20:28:54.940] [ INFO] [nexium_loader::nro] NRO: romfs (34189388 bytes) at file offset 0x1a03038 (zero-copy slice)
[20:28:54.947] [ INFO] [nexium_kernel::boot]   Writing NRO (61464708 bytes) at 0x100000000 from mmap (split at 0x19b2000)
[20:28:55.074] [ INFO] [nexium_runner::boot] Starting emulation loop
```

`svcOutputDebugString` lines (each is preceded by
`[DEBUG] [nexium_kernel::kernel::svc] svcOutputDebugString (X0=str_ptr, X1=str_len)`):

```text
[20:28:55.231] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: Enabled print to svc redirection
[20:28:55.234] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: libnx heap: 0x400000000-0x430000000 (768 MB)
[20:28:55.234] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: mono heap: 0x430000000-0x460000000 (768 MB)
[20:28:55.268] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: ICU initialized successfully. Default converter: UTF-8
[20:28:55.281] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: CLDR version: 47.0.0.0
[20:28:55.284] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: hello-aot: registering AOT modules
[20:28:55.287] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: hello-aot: mono_jit_init
[20:28:55.682] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: hello-aot: Loading assembly /hello.dll
[20:28:55.693] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: hello-aot: mono_jit_exec
[20:28:55.855] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: Hello from StardewMAPI-nx Mono AOT!
[20:28:55.859] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: HELLO_AOT_NX_MARKER
[20:28:55.987] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: Are we on switch? True
[20:28:56.007] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: Runtime: 9.0.3
[20:28:56.015] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: Sum of squares 1..10 = 385
[20:28:56.016] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: hello-aot: managed Main returned
[20:28:56.029] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: Terminating application
[20:28:56.030] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: mono_nx_jit_force_dispose enter
[20:28:56.030] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: mono_nx_jit_force_dispose finished
[20:28:56.033] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: hello-aot: application_terminate returned, calling svcExitProcess
```

Clean termination:

```text
[20:28:56.033] [ INFO] [nexium_kernel::kernel::svc] svcExitProcess - terminating process (x0=0xa lr=0x100000b24)
[20:28:56.033] [ INFO] [nexium_runner::boot] Process exited
[20:28:56.033] [ INFO] [nexium_runner::boot] Emulation complete: 257000000 cycles, 214 SVCs
[20:28:56.036] [ INFO] [nexium_runner::boot] [core3] stopped
[20:28:56.036] [ INFO] [nexium_runner::boot] [core2] stopped
[20:28:56.036] [ INFO] [nexium_runner::boot] [core1] stopped
```

Timing: ~1.2 s from `Starting emulation loop` to `Emulation complete` (the
managed Main itself ran in ~0.6 s; CoreLib startup / `mono_jit_init` ~0.4 s).
No crash, no `svcBreak`, no missing-symbol/MVID errors, no `Fatal error` applet.

### 4.2 Existing libnx smoke NRO (harness validation)

`native/smoke/out/stardewmapi-smoke.nro` (166,085 bytes, no rebuild needed) was
booted with `NEXIUM_HID_INJECT` pointing at a file containing
`buttons=PLUS ms=4000` so the smoke loop exits on PLUS. Data root
`...\aot-hello\nexium-data-smoke`, log `nexium-20261219-201531.log`:

```text
[20:15:35.205] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: StardewMAPI-nx smoke OK
[20:15:35.208] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: StardewMAPI-nx smoke exiting
[20:15:35.219] [ INFO] [nexium_kernel::kernel::svc] svcExitProcess - terminating process (x0=0x0 lr=0x10000883c)
[20:15:35.219] [ INFO] [nexium_runner::boot] Process exited
[20:15:35.219] [ INFO] [nexium_runner::boot] Emulation complete: 202000000 cycles, 189 SVCs
```

Also observed for the smoke NRO: `NRO: ASET section present but romfs size is 0`,
GPU/Vulkan renderer init (`nexium-gpu Renderer init OK: NVIDIA GeForce RTX 4070
Laptop GPU`), `FIRST NON-BLACK FRAME seq=0 rgb_nz=926` (console text rendered),
HID injection works without window focus. The emulator harness itself is
validated: `NEXIUM_DATA_ROOT` isolation, debug-level log capture,
`NEXIUM_HID_INJECT`, `Process exited`/`Emulation complete`, kill by PID.

---

### 4.3 Real hardware verification (Switch V2 Mariko, HOS 23.6.0, UltraNX 3.1 R4)

**status: verified on hardware** — the rebuilt hardware configuration
(61,465,060 B) was copied to the SD card via MTP to
`/switch/StardewMAPI-nx/hello-hw.nro` and launched from hbmenu. It ran to
completion twice with **no error dialog** and returned cleanly to hbmenu.

Hardware changes vs the first NeXium-only build (`native/hello/aot_config.ini`,
`native/hello/main.c`):

- `file_io_redirect = sdmc:/switch/StardewMAPI-nx/hello-log.txt` (with a
  `mkdir()` of that folder before `application_initialize`) instead of
  `svc_io_redirect = true`, so the log is readable from the SD card over MTP.
- `exit_process_on_end = true`: `application_terminate()` ->
  `application_force_exit()` -> libnx applet exit + `svcExitProcess`. The first
  build called `svcExitProcess()` directly after `application_terminate()`,
  which on hardware shows the system dialog "The software was closed because an
  error occurred".
- `main.c` only calls `svcExitProcess()` itself when `exit_process_on_end` is
  false (NeXium bring-up mode).

Log read back from the SD card (`/switch/StardewMAPI-nx/hello-log.txt`, two
runs appended):

```text
--- starting log ---
libnx heap: 0x40d2c97000-0x4135800000 (1579 MB)
mono heap: 0x4135800000-0x4198200000 (1578 MB)
ICU initialized successfully. Default converter: UTF-8

CLDR version: 47.0.0.0

hello-aot: registering AOT modules
hello-aot: mono_jit_init
hello-aot: Loading assembly /hello.dll
hello-aot: mono_jit_exec
Hello from StardewMAPI-nx Mono AOT!
HELLO_AOT_NX_MARKER
Are we on switch? True
Runtime: 9.0.3
Sum of squares 1..10 = 385
hello-aot: managed Main returned
Terminating application
```

The second appended run is identical with heap addresses `0x1062097000...` /
`0x10c4c00000...`. Heap split: ~3158 MB total (1579 MB libnx + 1578 MB mono),
consistent with title-override application mode on HOS 23.6.0.

The same hardware-configured NRO was also booted in NeXium 0.1.0 with an
isolated data root: the log file under `sdmc/switch/StardewMAPI-nx/` matched the
hardware output, and NeXium did not terminate the guest after the applet exit
(as expected — kill the emulator after the log completes).

## 5. NeXium 0.1.0 behaviours discovered (important for the test loop)

### 5.1 `%APPDATA%\NeXium\NRO` migration + stale-RomFS trap

NeXium's `resolve_homebrew_dir` / `IFileSystem.OpenFile` (cmd 8, source at
`d6eb909303` `nexium-kernel/src/boot.rs:837` and
`nexium-kernel/src/kernel/svc.rs:7220`) do two things that ignore
`NEXIUM_DATA_ROOT`:

1. On every boot, sibling `*.nro` files of the booted NRO are copied into the
   **real** `%APPDATA%\NeXium\NRO\<name>.nro` if a file of that name is not
   already there (`Migrated "<src>" → "<dst>" (N bytes)`).
2. `IFileSystem.OpenFile` for any path whose basename exists in `homebrew_dir`
   maps `%APPDATA%\NeXium\NRO\<basename>` instead of the requested path.

libnx's `romfsMountSelf` (called by `romfsInit()` in `main.c`) opens
`/switch/<app>/<name>.nro`. After the first boot this resolves to the
**migrated copy**, so a rebuilt `hello.nro` boots with new code segments but
mounts the **old** RomFS (old `aot_config.ini` and old trimmed DLLs). This
exactly happened here: two rebuilds appeared to ignore `aot_config.ini` changes
because the first build's copy in `%APPDATA%\NeXium\NRO\hello.nro` was still
being mounted (`IFileSystem.OpenFile ... NRO mmap 61464340 bytes` = old size).

Mitigation for the harness: **delete `%APPDATA%\NeXium\NRO\<name>.nro` before
booting a rebuilt NRO** (NeXium then re-copies the current file), or always boot
under a fresh NRO filename. In this session `%APPDATA%\NeXium\NRO` was empty
before the runs; the two files NeXium migrated (`hello.nro`,
`stardewmapi-smoke.nro`) were deleted afterwards and the folder is empty again.
No other file under `%APPDATA%\NeXium` was changed.

### 5.2 Guest exit: libnx `exit()` sleeps on NeXium; call `svcExitProcess()`

libnx 20260219's `_appletExitProcess` (called from `exit()`):

- calls `appletInitialize()`, `appletExit()`;
- if `appletExit` sent an exit request (`g_appletExitProcessResult == 0`, the
  normal case when an applet session was opened, e.g. by
  `appletGetAppletType()` in `application_initialize`) it enters
  `_appletInfiniteSleepLoop` (`svcSleepThread` forever) **expecting the OS to
  terminate the process**;
- only calls `svcExitProcess` when that result is non-zero.

NeXium 0.1.0 acknowledges the applet exit IPC with `rc=0` but never terminates
the guest, so a launcher that returns from `main` (or uses exelix's
`application_force_exit()` → `__nx_applet_exit_mode = 1; exit(0)`) stays in
`_appletInfiniteSleepLoop` forever: NeXium logs the output, then
`[watchdog-peek] pc=0x100fdc03c` / `[spin-detected] ... no-SVC spinner` (PC
inside `svcSleepThread`) and **never** logs `Process exited`. That was observed
on the first three hello runs (the smoke NRO only reaches `svcExitProcess`
because it never opened an applet session before returning from `main`).

Fix used in `native/hello`:

- `aot_config.ini`: `exit_process_on_end = false` (so `application_terminate()`
  returns after cleanup — `mono_nx_jit_force_dispose`, `csrngExit`, ICU
  cleanup, string frees — instead of setting `__nx_applet_exit_mode = 1`);
- `main.c`: call `svcExitProcess()` (SVC 7) immediately after
  `application_terminate()`.

Result: NeXium logs `svcExitProcess - terminating process`, `Process exited`,
`Emulation complete`. For real hardware, exelix's `application_force_exit()`
(`exit_process_on_end = true`) remains the reference behaviour; the explicit
SVC 7 is the emulator-friendly variant. Note that `svcExitProcess` skips
libnx's `atexit` handlers (fine for this demo; any port wanting atexit/cleanup
must run it before the SVC).

### 5.3 Other observations

- `OutputDebugString` is only visible with both `NEXIUM_DIAG=lite` (or any
  `NEXIUM_DIAG`) **and** `NEXIUM_LOG_LEVEL=debug` (or a per-target rule). With
  `svc_io_redirect = true`, managed `Console.WriteLine` goes to fd 1 →
  `svcOutputDebugString`, so no libnx console/BMP frame dump is needed for text
  verification.
- The GUI stays open after `Process exited`; the harness kills the PID it
  started. `NEXIUM_DATA_ROOT` isolated logs, `sdmc` and `nand` correctly.
- `[stuck-cpu #1]` / `[watchdog-peek]` warnings before exit are benign
  transitional diagnostics (they also appear for the smoke NRO); `[spin-detected]`
  only appeared on the sleep-loop runs.
- The 61.5 MB NRO loads in ~0.1 s (`Writing NRO ... from mmap`, zero-copy RomFS
  slice). No `svcSetHeapSize` limit issue: heap override is 1.5 GiB → 768 MB
  libnx + 768 MB mono fake-mmap.

---

## 6. Limitations / notes for the real Stardew AOT

1. **Debug toolchain baseline.** The mono-nx SDK rel-3 contains the **Debug**
   BCL (`System.Private.CoreLib` reports 9.0.3), Debug Mono runtime libs and the
   non-LLVM Debug `mono-aot-cross`. Fine for bring-up; terrabuilder-style
   Release runtime/BCL/LLVM AOT is the eventual step for performance
   (`docs/research/mono-nx.md` §4-5).
2. **Full ICU data.** `icudt77l.dat` (31.9 MB) is the only ICU data in the SDK
   and dominates the NRO. The launcher's `io_init_libicu` requires a valid
   data file; exelix's notes mention a 2 MB trimmed ICU data + invariant mode
   (`DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`) as an untested size reduction.
   Real builds should use the invariant-culture route or a trimmed ICU file.
3. **Trimmed set = AOT set.** Everything ILLink emits is passed to
   `mono-aot-cross` and registered; the SDK descriptors
   (`ILLink.Descriptors.xml`, `ILLink.LinkAttributes.xml`) and
   `--feature System.Resources.UseSystemResourceKeys true` are required.
   Trimming kept `System.Console`, `System.Diagnostics.DiagnosticSource`,
   `System.Collections.Concurrent` and `System.Runtime.Serialization.Formatters`
   pulled in by `Console.WriteLine`; a larger app should expect more framework
   DLLs and should consider the `MONO_AOT_MODE_INTERP` fallback policy
   (`docs/research/mono-nx.md` §4.9) instead of `MONO_AOT_MODE_FULL`.
4. **`direct-pinvoke` is all-or-nothing at link time.** Any managed P/Invoke in
   AOT'd code that has no statically linked C symbol fails the link (even if
   never executed). Stardew/MonoGame native shims must be linked or stubbed;
   switching to the dl-shim (`DLSHIM_DISABLE=0`) is the fallback.
5. **Nested `global.json`.** `native/hello/global.json` pins 9.0.102 for
   `dotnet build`; the repo root pins 11.0.101 for the C# builder. Keep the
   hello app under this folder (or pass `--sdk`/absolute dotnet) so the two do
   not clash.
6. **Hardware untested.** Only NeXium 0.1.0 was exercised. On hardware,
   `exit_process_on_end = true` (exelix `application_force_exit`) is the
   expected exit path; `force_full_application` / applet mode, save/data paths
   on `sdmc:` and the MVID checks for non-Debug framework DLLs remain to be
   validated.
7. **AOT's `--path` set.** `build.sh` passes `--path=` for the trimmed dir and
   the SDK Debug BCL dirs. For game assemblies whose references are not all in
   the trimmed output, add `--path` per reference directory (never a
   colon-separated list).

---

## 7. Recommended next steps

1. Reuse `native/hello/build.sh`'s step order for the Stardew launcher
   (`scripts/stage_aot.sh` already produces the trimmed DLLs/objects/header in
   the same shape) and add the missing link step (`main.c` + static libs +
   `elf2nro`) — the recipe in §3 step 6 is a working template.
2. In the NeXium test harness (and any `doctor`/e2e runner):
   - delete `%APPDATA%\NeXium\NRO\<name>.nro` before every boot of a rebuilt
     NRO (or copy the NRO to a unique name per run) — §5.1;
   - set `NEXIUM_DATA_ROOT` to a temp dir, `NEXIUM_DIAG=lite`,
     `NEXIUM_LOG_LEVEL=debug`; wait for `Process exited`/`Emulation complete`
     or a timeout, then kill only the PID started;
   - assert on `OutputDebugString:` lines (managed stdout via
     `svc_io_redirect = true` is sufficient for text checks; `NEXIUM_PRESENT_DUMP`
     only needed for graphics).
3. Add exelix11/mono-nx (MIT) and inih (BSD-3-Clause) attribution to
   `THIRD_PARTY_NOTICES.md`.
4. Move toward the real Stardew AOT: Release runtime/BCL + LLVM AOT objects
   (terrabuilder toolchain component or self-built), `MONO_AOT_MODE_INTERP`
   module policy, and the trimmed-ICU/invariant-size reduction (item 2 above).
   Validate on the hello NRO first: e.g. switch `App.csproj` to
   `<InvariantGlobalization>true</InvariantGlobalization>` / `setenv` in
   `main.c` with trimmed ICU data and re-boot in NeXium to measure the size
   win.

---

## 8. Evidence trail

| Item | Path |
|---|---|
| Repo sources | `native/hello/` (`App/`, `shared/`, `main.c`, `aot_config.ini`, `global.json`, `build.sh`, `README.md`, `.gitignore`) |
| Built NRO | `native/hello/out/hello.nro` (61,464,708 B, SHA-256 `1C1AAF0B...1B63BD`) |
| Build log | `native/hello/build/illink.log`, `native/hello/build/aot/mono_aot.log`, `native/hello/build/hello.map`, temp copy `...\aot-hello\repo-build.log` |
| Temp workspace (scratch) | `C:\Users\DreadLord\AppData\Local\Temp\opencode\aot-hello\` (`work\` prototype, `run-nexium.ps1` harness script, `hid-plus.txt`) |
| NeXium logs (isolated) | `...\aot-hello\nexium-data\logs\nexium-20261219-202852.log` (final hello run); `...\aot-hello\nexium-data-smoke\logs\nexium-20261219-201531.log` (smoke run); earlier iterations `nexium-20261219-200446.log`, `-201243.log`, `-201803.log`, `-202227.log`, `-202504.log` |
| Hardware log (SD via MTP) | `/switch/StardewMAPI-nx/hello-log.txt` on the user's SD card (2 runs, read over MTP; test NROs and log removed after verification) |
| `%APPDATA%\NeXium` | pre-run: `app.json`, `logs\nexium-20261219-180014.log`, empty `firmware\`, `NRO\`, `sdmc\`; post-run identical (migrated `hello.nro` / `stardewmapi-smoke.nro` copies removed) |
