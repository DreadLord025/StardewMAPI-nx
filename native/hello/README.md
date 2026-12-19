# Hello-world Mono AOT NRO (`native/hello`)

Minimal .NET 9 console application compiled ahead-of-time with the mono-nx SDK
(rel-3) and linked into a Nintendo Switch homebrew NRO. It is the Phase 2
bring-up test for the Mono AOT pipeline: `dotnet build` → ILLink trim →
`mono-aot-cross` (full, static, direct-icalls, direct-pinvoke) → native
launcher (`main.c`) + Mono/ICU/native static libs → `elf2nro`.

Verified booting in NeXium 0.1.0 with clean `svcExitProcess` termination; see
`docs/research/hello-aot-nro.md` for the exact log lines and build details.

## Layout

| Path | Purpose |
|---|---|
| `App/App.csproj`, `App/Program.cs` | Managed hello-world (`net9.0`, `OutputType Exe`, assembly name `hello`) |
| `global.json` | Pins .NET SDK 9.0.102 inside this folder (matches the toolchain image) |
| `main.c` | Launcher: mounts RomFS, registers the AOT modules from `build/mono_symbols.h`, runs `mono_jit_exec` in `MONO_AOT_MODE_FULL`, cleans up and calls `svcExitProcess()` |
| `aot_config.ini` | mono-nx launcher config staged into the RomFS (`svc_io_redirect = true`, `default_assembly = /hello.dll`) |
| `shared/` | Copied exelix11/mono-nx launcher helpers (MIT) + inih (BSD-3-Clause); see `shared/README.md` |
| `build.sh` | Reproducible build: re-executes itself in `stardewmapi-nx-toolchain:20260219-rel3` when run on the host |
| `out/hello.nro` | Build output (git-ignored) |

## Build

Requires Docker Desktop with `stardewmapi-nx-toolchain:20260219-rel3` (see
`scripts/docker/Containerfile.toolchain`) and Git Bash on Windows:

```sh
bash native/hello/build.sh
```

The script mounts `native/hello` at `/work` in the toolchain image and runs:

1. `dotnet build App/App.csproj` (SDK 9.0.102)
2. ILLink trim against the mono-nx SDK's Debug BCL (`libnx.arm64.Debug` + `net9.0-libnx-Debug-arm64`)
3. `mono-aot-cross --aot=full,static,direct-icalls,direct-pinvoke,...` for every trimmed DLL
4. RomFS staging: trimmed DLLs + SDK `icudt77l.dat` + `aot_config.ini`
5. `build/mono_symbols.h` generation (CoreLib first)
6. Launcher compile + static link with `libmonosgen-2.0.a`, component stubs, ICU, System.Native, zlib, libnx
7. `nacptool` + `elf2nro` → `out/hello.nro` (~61.5 MB, mostly the 32 MB ICU data + 31.8 MB CoreLib AOT object)

## Run in NeXium

```powershell
$env:NEXIUM_DATA_ROOT = 'C:\Users\DreadLord\AppData\Local\Temp\opencode\aot-hello\nexium-data'
$env:NEXIUM_DIAG = 'lite'
$env:NEXIUM_LOG_LEVEL = 'debug'
Start-Process 'C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe' `
  -ArgumentList 'C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\native\hello\out\hello.nro'
```

See `docs/research/hello-aot-nro.md` for the two NeXium 0.1.0 traps that affect
repeat runs:

- NeXium copies sibling `*.nro` files into the **real** `%APPDATA%\NeXium\NRO`
  on every boot, and serves `romfsMountSelf` (`/switch/<app>/<name>.nro`) from
  that copy — a stale copy there shadows the RomFS of a rebuilt NRO. Remove
  `%APPDATA%\NeXium\NRO\hello.nro` before booting a rebuilt `out/hello.nro`.
- libnx's `exit()` path only calls `svcExitProcess` when no applet session is
  open; otherwise it sleeps forever waiting for the OS to kill the process,
  which NeXium does not do. `main.c` therefore calls `svcExitProcess()` (SVC 7)
  explicitly after `application_terminate()`.

## Attribution

`shared/` contains code from [exelix11/mono-nx](https://github.com/exelix11/mono-nx)
(MIT, Copyright (c) 2025 exelix; `shared/LICENSE`) and
[benhoyt/inih](https://github.com/benhoyt/inih) (BSD-3-Clause). `main.c` is
derived from mono-nx's `native/aot/source/main.c`.
