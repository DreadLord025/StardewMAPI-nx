# Smoke NRO for the NeXium emulator test loop

Minimal libnx homebrew application used to verify that the NeXium test loop can
load and run a homebrew NRO built by our devkitPro toolchain.

## What it does

`native/smoke/source/main.c`:

1. Initializes the libnx text console (`consoleInit(NULL)`).
2. Prints `StardewMAPI-nx smoke OK` on the console and calls `consoleUpdate(NULL)`
   so the text is flushed to the screen.
3. Sends `StardewMAPI-nx smoke OK\n` to the Horizon debug output with
   `svcOutputDebugString`, so the emulator/log capture can detect the marker even
   without reading the framebuffer.
4. Loops on `appletMainLoop()` / `padUpdate()` and exits when **PLUS**
   (`HidNpadButton_Plus`) is pressed. While running, it keeps calling
   `consoleUpdate(NULL)`.
5. On exit sends `StardewMAPI-nx smoke exiting\n` to the debug output and calls
   `consoleExit(NULL)`.

Only `libnx` is linked (`LIBS := -lnx`); there are no other dependencies.

## Files

| Path | Purpose |
|---|---|
| `native/smoke/source/main.c` | Smoke test application source |
| `native/smoke/Makefile` | Standard devkitPro Switch homebrew template (NRO output) |
| `native/smoke/build.sh` | Docker build wrapper, produces `native/smoke/out/stardewmapi-smoke.nro` |
| `native/smoke/out/stardewmapi-smoke.nro` | Build output (git-ignored) |

## Build

Requirements: Docker Desktop (Linux containers) with the
`devkitpro/devkita64:latest` image available (pulled automatically if missing),
and bash (Git Bash on Windows).

From the repository root:

```sh
bash native/smoke/build.sh
```

From PowerShell on Windows:

```powershell
& 'C:\Program Files\Git\bin\bash.exe' native/smoke/build.sh
```

The image is configurable via `DEVKITPRO_IMAGE` (for example to pin a specific
devkitPro release tag):

```sh
DEVKITPRO_IMAGE=devkitpro/devkita64:latest bash native/smoke/build.sh
```

The script mounts `native/smoke` at `/work` in the container (using `cygpath -m`
on Git Bash so Docker Desktop receives a Windows path), sources
`/opt/devkitpro/devkita64.sh`, runs `make clean && make`, and copies
`stardewmapi-smoke.nro` to `native/smoke/out/stardewmapi-smoke.nro`.

Build output observed on 2026-12-19 with `devkitpro/devkita64:latest`:

```text
clean ...
main.c
built ... stardewmapi-smoke.nacp
linking stardewmapi-smoke.elf
built ... stardewmapi-smoke.nro
-rw-r--r-- 1 root root 166085 Dec 19 16:39 out/stardewmapi-smoke.nro
```

Resulting NRO: **166,085 bytes**, `NRO0` magic at offset `0x10`.

## Run in NeXium

From `cmd.exe` / PowerShell:

```powershell
C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\native\smoke\out\stardewmapi-smoke.nro
```

In PowerShell, quote the paths if needed:

```powershell
& 'C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe' 'C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\native\smoke\out\stardewmapi-smoke.nro'
```

## Expected result and notes

- The NeXium window should show a black libnx console with the text
  `StardewMAPI-nx smoke OK`.
- The svc debug output (emulator log) should contain
  `StardewMAPI-nx smoke OK`, and after exiting `StardewMAPI-nx smoke exiting`.
- Press **PLUS** on the emulated controller to exit cleanly back to the
  homebrew menu / close the NRO; closing the emulator window also ends the test.
- NeXium's README describes loading `.nro` homebrew by passing the path as the
  first argument (or via its desktop UI). Homebrew `.nro` files are the main
  supported target; no game dump or keys are needed for this test.
- The NRO embeds the libnx default icon and a NACP with title
  `StardewMAPI-nx Smoke`, author `StardewMAPI-nx`, version `1.0.0`.
- If a rebuild is needed after changing toolchain/image versions, re-run
  `build.sh`; it always does a clean build.
