# Stardew Valley P/Invoke import scanner and C link stubs (Mono direct-pinvoke AOT)

**Date:** 2026-12-20  
**status: scanner + C stub generator implemented (`StardewMAPI.Nx.NativeStubs`, `stardewmapi-nx-native-stubs`, 70/70 tests pass, 0 warnings); on the real 1.6.15.24356 game folder it scans the 15 managed game/third-party DLLs and finds 2,980 `DllImport` sites → 2,974 unique symbols across 19 library module names, and generates 2,969 stubs (`pinvoke_stubs.c` 455,023 B, `pinvoke_stubs.h` 416,567 B, `pinvoke-report.json` ~3.51 MB). The 2,988 unique undefined symbols of [stardew-aot-spike.md](stardew-aot-spike.md) §5.2 reconcile exactly: 2,969 stubs + 5 real-linked allowlist symbols + 14 Mono runtime/compiler-generated symbols. The generated C compiles cleanly in `devkitpro/devkita64:latest` (`aarch64-none-elf-gcc` 15.2.0, `-std=c11 -Wall -Wextra -Wpedantic -Werror`, 0 warnings) to 2,969 defined `T` symbols, 0 undefined symbols, 83,152 B `.text`; 3 cross-library collisions and 789 stub-risk warnings are reported.**

This is the follow-up to step 5 of [stardew-aot-spike.md](stardew-aot-spike.md) §8 ("resolve the direct-pinvoke symbol wall before linking").
It does **not** link an NRO or run anything: the deliverable is the toolchain that turns the AOT link-time symbol wall into a
deterministic, policy-driven C stub file plus a machine-readable risk report. No game files were modified; the game folder was
opened read-only and every generated artifact lives under `C:\Users\DreadLord\AppData\Local\Temp\opencode\native-stubs\`.

---

## 1. What was built

| Path | Purpose |
|---|---|
| `src/StardewMAPI.Nx.NativeStubs/` | Library (`net11.0`, `Mono.Cecil 0.11.6`, nullable enabled, `TreatWarningsAsErrors`, `GenerateDocumentationFile`): PE CLI-header detection, deps.json runtime-pack exclusion, `PInvokeInfo` scanner, policy/classification analyzer, C stub renderer/generator, source-generated JSON (`JsonSerializerContext`). |
| `src/StardewMAPI.Nx.NativeStubs/Cli/` | `stardewmapi-nx-native-stubs` console (`scan`, `generate`; exit codes 0/1/2). `Cli\**` is excluded from the library compile glob. |
| `tests/StardewMAPI.Nx.NativeStubs.Tests/` | xUnit 2.9.3 tests (70 cases / 41 methods) plus two fixture projects with real `[DllImport]` declarations (`FixtureNativeGame.dll`, `FixtureRuntime.dll`). |
| `docs/research/native-stubs.md` | This report. |

The `.sln`, READMEs and all other projects were left untouched (the unrelated `GamePatcher`/`src/native` working-tree changes visible in `git status` are not from this work).

Public API (namespace `StardewMAPI.Nx.NativeStubs`):

- Models: `PInvokeImport`, `PInvokeSymbolGroup`, `PInvokeLibraryGroup`, `PInvokeScanReport` (+ `PInvokeReportCounts`, `PInvokeScannedAssembly`, `PInvokeSkippedFile`), `PInvokeSymbolCollision`, `PInvokeWarning`/`PInvokeWarningKind`, `SpecialSymbol`/`SpecialSymbolKind`, `PInvokeLibraryClassification`, `PInvokeSymbolDisposition`, `PInvokePolicy`, `PInvokePolicyFile`, `StubGenerationOptions`, `StubGenerationResult`, `StubRenderResult`, `PolicyLoadResult`.
- Services: `PInvokeScanner.ScanDirectory` / `ScanAssemblies`, `StubGenerator.Render` / `Generate`, `PInvokePolicyLoader.LoadJson` / `LoadFile`, `NativeStubsJson.Serialize` / `Deserialize` / `WriteFile`, `PeImageInspector.HasCliMetadata`.

---

## 2. How the scanner and policy work

### 2.1 Input selection: 15 game DLLs out of 243

`PInvokeScanner.ScanDirectory(gameDir)` enumerates top-level `*.dll` in ordinal file-name order and treats each file as follows:

1. **PE CLI metadata header check** (`PeImageInspector.HasCliMetadata`): `MZ`, `PE\0\0`, PE32 (`0x10B`) / PE32+ (`0x20B`) optional header, `NumberOfRvaAndSizes > 14`, and data-directory entry 14 (COM descriptor) with non-zero RVA and size. Files that fail are recorded in `SkippedFiles` as `not-managed` and never fail the scan. In the real folder **63 of 243 DLLs** are native (including the misleadingly named native `GalaxyCSharpGlue.dll`, `SDL2.dll`, `coreclr.dll`, `api-ms-win-*`, `hostfxr`, …).
2. **Self-contained .NET runtime exclusion**: a self-contained desktop publish also ships **165 managed .NET 6 framework assemblies** (`System.*.dll`, `mscorlib.dll`, `netstandard.dll`, `Microsoft.CSharp.dll`, `Microsoft.Win32.*`, `Microsoft.VisualBasic*`, `WindowsBase.dll`) that have CLI metadata and their own desktop P/Invokes (kernel32/user32/`QCall`/`hostpolicy`/…). Those 165 are exactly the `runtime` assets of the `runtimepack.Microsoft.NETCore.App.Runtime.win-x64/6.0.32` library in `Stardew Valley.deps.json`; the scanner reads every `*.deps.json` runtime-pack library whose name contains `Microsoft.NETCore.App` and skips listed managed DLLs as `dotnet-runtime-assembly` (`PInvokeScanOptions.IncludeRuntimeAssemblies = true` disables this; `ScanAssemblies(paths)` never applies it). This leaves **15 scanned managed assemblies** = **243 − 63 − 165**, matching the spike's inventory in [stardew-aot-spike.md](stardew-aot-spike.md) §1.1. Without this filter the scanner would also propose stubs for desktop `System.Private.CoreLib` P/Invokes such as `ucrtbase`/`kernel32` imports — which do not exist in the mono-nx AOT objects and must not shadow newlib/libnx symbols.
3. **Safe reads**: a file with a CLI header that Cecil still rejects as corrupt is recorded as `invalid-managed-image` with an `InvalidManagedImage` warning instead of aborting; I/O failures are recorded as `unreadable`. Only a missing game directory throws (`DirectoryNotFoundException`), which the CLI maps to exit 1.

Scanned assemblies in the real folder with imports: `GalaxyCSharp.dll` 1,121 sites/1,121 symbols, `Steamworks.NET.dll` 921/921, `SkiaSharp.dll` 907/907, `TextCopy.dll` 15/12, `Stardew Valley.dll` 9/9, `MonoGame.Framework.dll` 7/5. The other 9 managed game DLLs (`Lidgren.Network`, `StardewValley.GameData`, `xTile`, `BmFont`, `CPExtBmFont`, `Microsoft.Extensions.DependencyInjection.Abstractions`, 3 × `System.Data.HashFunction.*`) declare no P/Invokes.

### 2.2 What is extracted and how it is grouped

For every `MethodDefinition` with `HasPInvokeInfo` (all types including nested types, deterministic metadata order) the scanner records a `PInvokeImport`:

`Library` = `PInvokeInfo.Module.Name` (raw module reference name), `EntryPoint` = `PInvokeInfo.EntryPoint` (falling back to the method name), `MethodName`, `AssemblyName`, `TypeName`, `ReturnType`, `ParameterTypes`, `CallingConvention` (`Winapi`/`Cdecl`/`StdCall`/`ThisCall`/`FastCall` decoded from `PInvokeAttributes.CallConvMask`), `ExactSpelling` (`NoMangle`), `SetLastError` (`SupportsLastError`), plus computed `Importer` (`Assembly!Type::Method`).

- `PInvokeLibraryGroup` = one raw library module name (for example `Kernel32.dll`, `kernel32`, `user32.dll`) with `CanonicalLibrary`, `Classification`, `ImportCount`, `SymbolCount`, `StubbedSymbolCount` and `Symbols` sorted ordinally. All collections are ordinal-sorted; identical inputs produce byte-identical reports (verified by a repeated-scan test).
- `PInvokeSymbolGroup` = library + entry point, with `ReturnType`/`ParameterTypes` of the first declaration, `ImporterCount`, all `Imports` and the global symbol `Disposition`.
- `Collisions` = entry points declared by more than one raw library module name (same C symbol across libraries).
- Unique symbols are counted by exact entry-point string (C symbols are case-sensitive); 2,974 unique entry names minus the 3 names declared by two raw libraries still gives 2,974 unique C symbols because `Collisions` already aggregates duplicates.

### 2.3 Policy and classification

`PInvokePolicy` (defaults, overridable through a JSON file):

| Field | Default | Meaning |
|---|---|---|
| `RealLibraries` | `__Internal`, `nx`, `SDL2`, `EGL`, `GLESv2`, `vulkan`, `m`, `c` | Resolve against real statically linked libraries; symbols declared only by these are **not** stubbed. |
| `ExcludeSymbols` | `[]` | Exact entry-point names never to stub (disposition `ExcludedSymbol`). |
| `ExcludeLibraries` | `[]` | Libraries ignored entirely (`ExcludedLibrary`). |
| `StubLibraryPatterns` | `["*"]` | Wildcard (`*`, `?`) patterns selecting stub targets; everything not excluded/real is stubbed by default. |

- **Precedence**: `ExcludeLibraries` → `RealLibraries` → `StubLibraryPatterns` → `Unmatched`.
- **Normalization** (`PInvokePolicy.NormalizeLibraryName`): last path segment, lowercase, strip `.dll`/`.dylib`/`.so[.N]*`, strip a leading `lib`. So `SDL2.dll`→`sdl2`, `libEGL.dll`→`egl`, `libc.so.6`→`c`, `libdl.so.2`→`dl`, `/usr/lib/libSystem.dylib`→`system`. Policy list entries are normalized the same way; patterns are matched (lowercased) against the raw file name, extension-stripped name and canonical name.
- **Per-symbol disposition**:
  - `ExcludeSymbols` match → `ExcludedSymbol`.
  - declared by a `RealLibrary` (and `IncludeRealLibrarySymbols` is false) → `RealLibrary`, or `RealLibraryCollision` when also declared by a stub-target library (stub suppressed so the real definition is not duplicated at link time);
  - otherwise if any declaring library is a stub target → check ELF name validity (`InvalidSymbolName`) and the reserved launcher/CRT list (`ReservedSymbol`, e.g. `main`, `_start`, `malloc`, `printf`), else `Stub`;
  - otherwise `ExcludedLibrary` / `Unmatched`.
- **`dl` is intentionally not in the default `RealLibraries`**: Horizon has no dynamic linker and direct-pinvoke builds disable the dl-shim, so `dlopen`/`dlsym` (imported from both `/usr/lib/libSystem.dylib` and `libdl.so.2`) are stubbed by default. If a real dl-shim is linked, put `dl` (or `libdl.so.2`, `libSystem`) in `RealLibraries`; the stub generator then suppresses `dlopen`/`dlsym` and reports the collision. The default list is also exercised by a test.
- **`StubGenerationOptions`** carries the policy, `HeaderComment` and `IncludeRealLibrarySymbols` (when `true`, real-library declarations become stub targets too — useful for a first link experiment before SDL2/EGL are linked). The generator re-evaluates the report's raw imports with the supplied policy, so `--policy` on `generate` is consistent even if the scan used another policy; the embedded report is refreshed accordingly.

### 2.4 Link-safe symbol naming

- ELF symbol names in GNU as (devkitA64 binutils, GCC 15.2.0) accept only `[A-Za-z0-9_.$]` (letters/`_`/`.`/`$` at the start, proven by compiling each candidate character in the container; `?`, `@`, `-`, `+`, `/`, `:`, `%`, … are rejected even through `__asm__`).
- A symbol that is a valid, non-reserved C identifier and does not start with `pinvoke_stub_` is emitted directly: `uintptr_t <sym>(void) { return 0; }`.
- A symbol that is ELF-encodable but not a safe C identifier (`foo.bar`, C keyword `int`, reserved identifiers such as `_sk_private_entry`, or the `pinvoke_stub_` prefix) is emitted under a deterministic mangled identifier `pinvoke_stub_<sanitized>_<first 8 hex of SHA-256(symbol)>` with a GCC asm label: `uintptr_t pinvoke_stub_... (void) __asm__("<original>");` followed by the definition, so the ELF symbol name stays exactly the original native entry point. Mapping is recorded in `SpecialSymbols` (`Kind = Aliased`, `StubIdentifier`) and in the generated comments.
- A symbol containing characters GNU as cannot encode (for example the MSVC-mangled fixture entry point `EntryPoint = "?Foo@Bar@@"`, U+003F) is **skipped and flagged**: `SpecialSymbolKind.InvalidElfName`, warning `InvalidElfName` (`character U+003F is not allowed at the start of an ELF/GNU as symbol name`). If such a name ever appears in an ELF target, `aarch64-none-elf-objcopy --add-symbol '?Foo@Bar@@=.text:0,global,function' t.o t2.o` was verified in the container to add the exact symbol as a fallback outside the C file. The real game has 0 such symbols.
- C colliding identifiers are prevented: direct identifiers never start with `pinvoke_stub_` (such symbols are aliased), and mangled identifiers are checked against the used-identifier set with a deterministic counter suffix.

### 2.5 Dangerous-to-stub warnings

Warnings are sorted by kind, symbol and library and counted in `PInvokeScanReport.Counts.Warnings`:

| `PInvokeWarningKind` | When |
|---|---|
| `PointerReturn` | A stubbed symbol returns `System.IntPtr`/`UIntPtr`/`String`/`Object`, a pointer (`T*`) or an array (`T[]`): the 0 stub yields NULL for a caller that dereferences or propagates it. |
| `SteamHandleGetter` | A stubbed `steam_api64`/`sdkencryptedappticket64` symbol returning a pointer-like type whose name is `SteamClient`, starts with `SteamInternal_`/`SteamAPI_Get`, or is `SteamAPI_ISteam*_Get*` (Steamworks.NET interface/handle getters). |
| `FloatingPointReturn` | A stubbed symbol returns `System.Single`/`System.Double`: the stub writes `x0 = 0` only; on AArch64 the floating-point result is returned in `v0` and is left undefined. |
| `RealLibraryCollision` | Symbol declared by a real-linked library and a stub-target library; stub suppressed. |
| `ReservedSymbol` | Launcher/CRT-critical name refused for stubbing. |
| `InvalidElfName` | Symbol name not encodable in ELF/GNU as; skipped. |
| `LibraryAlias` | Multiple raw module names normalize to one canonical library (`Kernel32.dll`/`kernel32`/`kernel32.dll`, `User32.dll`/`user32.dll`, `c`/`libc`). |
| `InvalidManagedImage` | File had a CLI header but Cecil could not read it; skipped. |
| `RuntimeManifest` | A `*.deps.json` manifest could not be used (none in the real folder). |

---

## 3. Real-game verification

Input (read-only): `C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley` (desktop 1.6.15.24356, 243 DLLs).
Output directory: `C:\Users\DreadLord\AppData\Local\Temp\opencode\native-stubs\out` (+ `out-run2`, `fixture-game`, `fixture-out`).

```powershell
$cli = "src\StardewMAPI.Nx.NativeStubs\Cli\bin\Release\net11.0\stardewmapi-nx-native-stubs.dll"
dotnet $cli scan --game-dir "<game>" --json "...\native-stubs\out\scan-report.json"
dotnet $cli generate --game-dir "<game>" --output-dir "...\native-stubs\out"
```

### 3.1 Scan and classification totals

```
Assemblies: 15 managed scanned, 228 skipped of 243 DLL files (63 not managed, 165 .NET runtime, 0 other)
Imports: 2980 declaration sites, 2974 unique symbols, 19 libraries
Classification: 2969 stubbed, 5 real-library, 0 real-collision, 0 excluded-symbol, 0 excluded-library, 0 unmatched, 0 reserved, 0 invalid-name
Policy: realLibraries=[__Internal, nx, SDL2, EGL, GLESv2, vulkan, m, c] excludeLibraries=[] excludeSymbols=[] stubLibraryPatterns=[*]
Scan time: 2026-12-19T22:37:01Z (239.292 ms)
```

(Scan was 202–240 ms across runs on this machine; the scan/report JSON is ~3.3 MB, the generation report ~3.5 MB, mostly because every importer/signature and every warning is listed.)

### 3.2 Per-library groups (19 raw module names, sorted by importers)

| Library (raw module name) | Canonical | Class | Importers | Symbols | Stubbed |
|---|---|---|---:|---:|---:|
| `GalaxyCSharpGlue` | `galaxycsharpglue` | Stubbed | 1,121 | 1,121 | 1,121 |
| `steam_api64` | `steam_api64` | Stubbed | 910 | 910 | 910 |
| `libSkiaSharp` | `skiasharp` | Stubbed | 901 | 901 | 901 |
| `sdkencryptedappticket64` | `sdkencryptedappticket64` | Stubbed | 11 | 11 | 11 |
| `/System/Library/Frameworks/AppKit.framework/AppKit` | `appkit` | Stubbed | 6 | 3 | 3 |
| `user32.dll` | `user32` | Stubbed | 6 | 6 | 6 |
| `Kernel32.dll` | `kernel32` | Stubbed | 3 | 3 | 3 |
| `liblwjgl_lz4` | `lwjgl_lz4` | Stubbed | 3 | 3 | 3 |
| `/usr/lib/libSystem.dylib` | `system` | Stubbed | 2 | 2 | 2 |
| `Imm32.dll` | `imm32` | Stubbed | 2 | 2 | 2 |
| `SDL2.dll` | `sdl2` | **RealLibrary** | 2 | 2 | 0 |
| `User32.dll` | `user32` | Stubbed | 2 | 2 | 2 |
| `kernel32` | `kernel32` | Stubbed | 2 | 2 | 2 |
| `kernel32.dll` | `kernel32` | Stubbed | 2 | 2 | 2 |
| `libdl.so.2` | `dl` | Stubbed | 2 | 2 | 2 |
| `ole32.dll` | `ole32` | Stubbed | 2 | 2 | 2 |
| `c` | `c` | **RealLibrary** | 1 | 1 | 0 |
| `libEGL.dll` | `egl` | **RealLibrary** | 1 | 1 | 0 |
| `libc` | `c` | **RealLibrary** | 1 | 1 | 0 |
| **TOTAL** | | | **2,980** | **2,974** | **2,969** |

### 3.3 Comparison with the spike (`stardew-aot-spike.md` §5.2)

| Spike category | Spike unique symbols | Scanner library group(s) | Code symbols in metadata | Stubbed by default |
|---|---:|---|---:|---:|
| `GalaxyCSharpGlue` | 1,117 | `GalaxyCSharpGlue` (1,121 incl. 4 SWIG callbacks the spike listed under "misc") | 1,121 | 1,121 |
| `libSkiaSharp` | 901 | `libSkiaSharp` | 901 | 901 |
| `steam_api64` | 896 + 25 | `steam_api64` (910) + `sdkencryptedappticket64` (11) = 921 | 921 | 921 |
| Win32/loader | 18 | `user32.dll` 6 + `User32.dll` 2 + `Imm32.dll` 2 + `ole32.dll` 2 + `Kernel32.dll` 3 + `kernel32` 2 + `kernel32.dll` 2 (19 sites; `GetProcAddress` deduped across `Kernel32.dll`/`kernel32`) | 18 | 18 |
| SDL2 clipboard | 2 | `SDL2.dll` | 2 | 0 — real-linked (`SDL_GetClipboardText`, `SDL_SetClipboardText`) |
| `liblwjgl_lz4` | 3 | `liblwjgl_lz4` | 3 | 3 |
| Objective-C runtime | 3 | `/System/Library/Frameworks/AppKit.framework/AppKit` | 3 | 3 |
| libc/dl/SWIG misc | 9 | SWIG/CustomException 4 (inside `GalaxyCSharpGlue`) + `dlopen`, `dlsym` (`/usr/lib/libSystem.dylib` + `libdl.so.2`) + `eglGetProcAddress` (`libEGL.dll`) + `gnu_get_libc_version` (`c`) + `uname` (`libc`) | 5 (outside Galaxy) | `dlopen`, `dlsym` stubbed; `eglGetProcAddress`, `gnu_get_libc_version`, `uname` real-linked (not stubbed) |
| Mono runtime | 14 | not P/Invokes — emitted by `mono-aot-cross` (`mono_*`, `mini_init_method_rgctx`), resolved by `libmonosgen-2.0.a` | 0 | 0 (not stubbed) |
| **Total** | **2,988** | | **2,974 unique P/Invoke symbols** | **2,969** |

Exact reconciliation of the compiled stub object against the spike's sorted symbol list
(`...\stardew-aot\work\logs\raw-undefined-symbols.txt`, 2,988 lines) versus the 2,969 symbols defined by
`pinvoke_stubs.o`: **0 stub symbols outside the spike list, 19 spike symbols not stubbed**, and those 19 are exactly:

- 14 Mono runtime/compiler-generated: `mini_init_method_rgctx`, `mono_create_corlib_exception_0/1/2`, `mono_gc_wbarrier_range_copy`, `mono_gsharedvt_value_copy`, `mono_marshal_clear_last_error`, `mono_marshal_get_type_object`, `mono_marshal_set_last_error`, `mono_monitor_enter_fast`, `mono_monitor_enter_v4_fast`, `mono_threads_detach_coop`, `mono_threads_enter_gc_safe_region_unbalanced`, `mono_threads_exit_gc_safe_region_unbalanced`.
- 5 real-linked allowlist symbols: `SDL_GetClipboardText`, `SDL_SetClipboardText`, `eglGetProcAddress`, `gnu_get_libc_version`, `uname`.

### 3.4 Collisions (same C symbol in multiple raw libraries) — 3

```
GetProcAddress [Stub] <- Kernel32.dll, kernel32
dlopen [Stub] <- /usr/lib/libSystem.dylib, libdl.so.2
dlsym [Stub] <- /usr/lib/libSystem.dylib, libdl.so.2
```

Each is emitted **once** with a combined comment, e.g.
`/* /usr/lib/libSystem.dylib!dlopen (1 importer); libdl.so.2!dlopen (1 importer) */`.
Importer multiplicity inside one library is recorded separately, e.g. `objc_msgSend (4 importers)`, `GetClipboardData (1 importer)`.

### 3.5 Special symbols (5, all real-linked) and warnings (789)

`pinvoke-report.json` → `specialSymbols`: `SDL_GetClipboardText`, `SDL_SetClipboardText`, `eglGetProcAddress`, `gnu_get_libc_version`, `uname` (all `Kind = RealLibrary`, `StubIdentifier = null`). No aliased, excluded, reserved, invalid or collision-suppressed symbols in the real game.

| Warning kind | Count | Breakdown |
|---|---:|---|
| `PointerReturn` | 702 | GalaxyCSharpGlue 384, libSkiaSharp 289, steam_api64 14, AppKit 3, Kernel32.dll 3, user32.dll 3, `/usr/lib/libSystem.dylib` 2, Imm32.dll 2, kernel32 1, sdkencryptedappticket64 1 |
| `SteamHandleGetter` | 63 | steam_api64 (`SteamAPI_ISteam*_Get*`, e.g. `SteamAPI_ISteamClient_GetISteamFriends`, `SteamAPI_ISteamApps_GetCurrentGameLanguage`) |
| `FloatingPointReturn` | 21 | libSkiaSharp 17 (`sk_font_get_metrics`, `sk_matrix44_get`, `sk_rrect_get_width`, `sk_3dview_dot_with_normal`, …), GalaxyCSharpGlue 2 (`CSharp_GalaxyfApi_IStats_GetStatFloat__SWIG_0/1___`), steam_api64 2 (`SteamAPI_ISteamMusic_GetVolume`, `SteamAPI_ISteamNetworkingUtils_GetLocalPingLocation`) |
| `LibraryAlias` | 3 | canonical `c` (`c`, `libc`), `kernel32` (`Kernel32.dll`, `kernel32`, `kernel32.dll`), `user32` (`User32.dll`, `user32.dll`) |

---

## 4. Generated artifacts and determinism

| File | Size (bytes) | SHA-256 |
|---|---:|---|
| `pinvoke_stubs.c` | 455,023 | `4EB952EC92DD36B0BDC61FBDEF71BA88A096DB3DFE7C9608DC66CE05C294938F` |
| `pinvoke_stubs.h` | 416,567 | `4FA46EBB5C017BD882D6B7C26AD5457E15AA9F7D609407F8F592DEC1A66592FF` |
| `pinvoke-report.json` | 3,510,676 | (contains scan time/duration, so its size varies by a byte and it is not byte-deterministic by design) |

Two independent `generate` runs (`out` and `out-run2`) produced identical SHA-256 hashes for both `pinvoke_stubs.c` and
`pinvoke_stubs.h` (shown above); the C text is LF-only, UTF-8 without BOM, has no timestamps, and is sorted ordinally by
primary library then symbol. Output is one `uintptr_t name(void) { return 0; }` per unique symbol with a comment
`/* <library>!<entry> (<n> importer[s]) */` (combined across libraries for collisions).

`pinvoke_stubs.c` head:

```c
/*
 * pinvoke_stubs.c - generated by stardewmapi-nx-native-stubs. Do not edit.
 *
 * Native P/Invoke link stubs for StardewMAPI-nx (Mono direct-pinvoke AOT).
 *
 * Scan: 15 assemblies, 19 libraries, 2980 DllImport sites, 2974 unique symbols.
 * Stubs: 2969 unique symbols from 15 libraries; 5 symbols are not stubbed (real-linked, excluded, reserved or invalid).
 *
 * Every stub ignores its arguments and returns 0 in x0 (AArch64), which satisfies
 * Mono direct-pinvoke link-time symbol resolution only. Stubs are not behaviour-
 * compatible implementations; see pinvoke-report.json warnings for symbols whose
 * return values callers dereference or whose floating-point results are undefined.
 */

#include "pinvoke_stubs.h"

/* /System/Library/Frameworks/AppKit.framework/AppKit!objc_getClass (1 importer) */
uintptr_t objc_getClass(void) { return 0; }

/* /System/Library/Frameworks/AppKit.framework/AppKit!objc_msgSend (4 importers) */
uintptr_t objc_msgSend(void) { return 0; }

/* /usr/lib/libSystem.dylib!dlopen (1 importer); libdl.so.2!dlopen (1 importer) */
uintptr_t dlopen(void) { return 0; }

/* GalaxyCSharpGlue!CSharp_GalaxyfApi_Apps___ (1 importer) */
uintptr_t CSharp_GalaxyfApi_Apps___(void) { return 0; }
```

`pinvoke_stubs.h` declares every stub, keeps the same order/comments, has an include guard and `extern "C"` wrapper:

```c
#ifndef PINVOKE_STUBS_H
#define PINVOKE_STUBS_H

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* libSkiaSharp!sk_test_surface_new (1 importer) */
uintptr_t sk_test_surface_new(void);
...
#endif /* PINVOKE_STUBS_H */
```

Non-identifier symbols (verified on the fixture project, which declares `EntryPoint = "foo.bar"`, `"int"`, `"_sk_private_entry"`, `"main"`, `"?Foo@Bar@@"`):

```c
/* libSkiaSharp!foo.bar (1 importer) [C identifier pinvoke_stub_foo_bar_2595d08a; __asm__ alias] */
uintptr_t pinvoke_stub_foo_bar_2595d08a(void) __asm__("foo.bar");
uintptr_t pinvoke_stub_foo_bar_2595d08a(void) { return 0; }

/* libSkiaSharp!int (1 importer) [C identifier pinvoke_stub_int_6da88c34; __asm__ alias] */
uintptr_t pinvoke_stub_int_6da88c34(void) __asm__("int");
uintptr_t pinvoke_stub_int_6da88c34(void) { return 0; }
```

`main` is refused (`SpecialSymbolKind.ReservedSymbol`, warning `ReservedSymbol`) and `?Foo@Bar@@` is skipped and flagged
(`SpecialSymbolKind.InvalidElfName`, warning `InvalidElfName`).

`pinvoke-report.json` top-level shape (`StubGenerationResult`): `outputDirectory`, `sourceFilePath`, `headerFilePath`,
`reportFilePath`, `stubCount`, `stubLibraryCount`, `specialSymbols[]`, and `report` (`PInvokeScanReport`: `gameDirectory`,
`scannedAtUtc`, `scanDurationMs`, `policy`, `counts`, `assemblies`, `skippedFiles`, `libraries[]` with `symbols[] →
imports[]`, `collisions[]`, `warnings[]`, `specialSymbols[]`). JSON is camelCase, string enums, indented, written through a
source-generated `JsonSerializerContext` (no reflection serialization); 70 tests include a full report round-trip.

---

## 5. C compilation evidence

Docker image `devkitpro/devkita64:latest` (`aarch64-none-elf-gcc (devkitA64) 15.2.0`), out dir mounted at `/work`:

```bash
. /opt/devkitpro/devkita64.sh
aarch64-none-elf-gcc -c -std=c11 -Wall -Wextra -Wpedantic -Werror -o /tmp/pinvoke_stubs.o pinvoke_stubs.c
```

Exact output (0 warnings, exit 0):

```
GCC_COMPILE_OK
aarch64-none-elf-gcc (devkitA64) 15.2.0
defined Text symbols: 2969
undefined symbols: 0
   text	   data	    bss	    dec	    hex	filename
  83152	      0	      0	  83152	  144d0	/tmp/pinvoke_stubs.o
first/last symbols:
CSharp_GalaxyfApi_Apps___
CSharp_GalaxyfApi_Chat___
CSharp_GalaxyfApi_CustomNetworking___
sk_wstream_write_text
sk_xmlstreamwriter_delete
sk_xmlstreamwriter_new
```

- `aarch64-none-elf-nm --defined-only` → 2,969 `T` symbols; set comparison with the spike list: 19 missing (the 14 Mono +
  5 real-linked names listed in §3.3), 0 extra (see §3.3).
- `.text` = 83,152 B ≈ 81.2 KiB for 2,969 stubs (28 B/stub including alignment padding) — negligible for the ±128 MiB `BL`
  reach budget; compile with `-ffunction-sections -fdata-sections` and `--gc-sections` at final link so stubs for
  patched-out/never-referenced entry points drop out.
- Fixture-generated stubs (with `__asm__` aliases) compiled with the same flags → `FIXTURE_GCC_COMPILE_OK` and 19 `T`
  symbols including the exact ELF names `_sk_private_entry`, `foo.bar`, `int` (plus `GetClipboardData`, `GetProcAddress`,
  `GlobalLock`, `Java_org_lwjgl_util_lz4_LZ4_LZ4_1compressBound`, `LoadLibraryW`, `OpenClipboard`,
  `SteamAPI_ISteamFriends_GetPersonaName`, `SteamAPI_ISteamUser_GetSteamID`, `SteamAPI_Init`, `SteamAPI_RunCallbacks`,
  `dlopen`, `dlsym`, `objc_getClass`, `sk_test_surface_delete`, `sk_test_surface_get_width`, `sk_test_surface_new`).
- GNU as character probe: only `.` and `$` are accepted among non-C-identifier characters; `@`, `?`, `-`, `+`, `/`, `~`,
  `!`, `%`, `:`, `=`, `#`, `<`, `>`, `|`, `&`, `^`, `,`, `;`, brackets/braces/parens/space fail. `objcopy --add-symbol
  '?Foo@Bar@@=.text:0,global,function'` works on the object as a fallback for truly non-ELF names.
- Real-library symbol availability in the same container: `libSDL2.a` defines `SDL_GetClipboardText` and
  `SDL_SetClipboardText`; `libEGL.a` defines `eglGetProcAddress`; `libc.a` (newlib) and `libnx.a` do **not** define
  `gnu_get_libc_version`, `uname`, `dlopen` or `dlsym` (0 matches each) — see §7.

---

## 6. CLI and policy file

```
stardewmapi-nx-native-stubs scan --game-dir <dir> [--json <out>|-] [--policy <file>]
stardewmapi-nx-native-stubs generate --game-dir <dir> --output-dir <dir> [--policy <file>] [--json <out>|-]
```

- `scan` prints the human summary (scan/assembly/import/classification counts, full library table with importers/symbols/stubbed, collisions, per-kind warning counts + first 15 warnings) to stdout. `--json <file>` writes the `PInvokeScanReport` JSON and still prints the summary; `--json -` prints only JSON to stdout.
- `generate` writes `pinvoke_stubs.c`, `pinvoke_stubs.h`, `pinvoke-report.json` into `--output-dir`, prints the generation summary (stubs, special symbols, collisions, warnings, file paths). `--json <file>` additionally writes the generation JSON; `--json -` writes only JSON to stdout.
- `--policy <file>` loads a JSON override for both commands; `--name=value` syntax is accepted. Both commands refuse to write anything inside the game directory (`--output-dir`, `--json` inside `--game-dir` → exit 1 + error), keeping the game folder read-only.
- Exit codes: `0` success, `1` I/O/validation/scan error (missing dir, unreadable/invalid policy, write inside game dir), `2` usage error (unknown command/option, missing required option or value, unexpected positional). `--help`/`help` prints usage and exits 0.

Policy override file (JSON; camelCase property names, case-insensitive reads; **a present array replaces the corresponding default list**, omitted fields keep `PInvokePolicy.Default`):

```json
{
  "realLibraries": ["__Internal", "nx", "SDL2", "EGL", "GLESv2", "vulkan", "m", "c", "dl"],
  "excludeSymbols": ["OpenClipboard"],
  "excludeLibraries": [],
  "stubLibraryPatterns": ["*"]
}
```

Example: the policy above turns `libdl.so.2` into a `RealLibrary`; because `libSystem` still declares `dlopen`/`dlsym`, both
become `RealLibraryCollision` (stub suppressed, 2 warnings, special symbols), `OpenClipboard` becomes `ExcludedSymbol`, and
the fixture stub count drops from 19 to 16 (covered end-to-end by `CliTests.Generate_WithPolicyFile_OverridesClassification`).

---

## 7. Tests

`dotnet test tests\StardewMAPI.Nx.NativeStubs.Tests\StardewMAPI.Nx.NativeStubs.Tests.csproj -c Release`:

```
Пройден!   : не пройдено     0, пройдено    70, пропущено     0, всего    70, длительность 173 ms
```

| Test class | Cases | Coverage |
|---|---:|---|
| `PeImageInspectorTests` | 8 | managed fixture → true; synthetic PE32+ with/without COM descriptor; non-PE/garbage/truncated → false |
| `ScanTests` | 8 | fixture counts; skips non-managed/invalid-managed/missing; import details (entry point fallback, calling convention, ExactSpelling, SetLastError, return/param types, importers); deps.json runtime exclusion (+ `IncludeRuntimeAssemblies`); grouping/importers/collisions; warnings/special symbols; repeated-scan determinism |
| `ClassificationTests` | 7 | default classification/canonical names; special symbols; `ExcludeSymbols`; `ExcludeLibraries`; `StubLibraryPatterns`; `RealLibraryCollision` suppression via `dl`; `IncludeRealLibrarySymbols` |
| `PolicyTests` | 18 | library-name normalization theory (12 inputs); partial/empty/invalid/missing policy files; policy JSON round-trip; default real list excludes `dl` |
| `GeneratorTests` | 6 | stub text/comments/dedupe; mangled identifiers + `__asm__` alias + special mapping; determinism/sort/LF; header prototypes/include guard/custom comment; real-library stubbing option; file writing + refreshed policy + JSON round-trip |
| `CliTests` | 23 | scan summary, `--json -`, `--json file`, `--name=value`; generate end-to-end + custom JSON + `--json -`; policy override; exit-1 error cases (missing dir, write inside game dir, invalid/missing policy); help; 16 usage-error cases → exit 2 |

Fixture projects: `FixtureNativeGame` declares 33 `DllImport` sites / 28 unique symbols across 15 libraries
(`steam_api64`, `libSkiaSharp`, `user32.dll`, `Kernel32.dll`, `kernel32`, `__Internal`, `nx`, `SDL2.dll`, `c`, `libc`,
`libEGL.dll`, `liblwjgl_lz4`, `libdl.so.2`, `/usr/lib/libSystem.dylib`, `/System/Library/Frameworks/AppKit.framework/AppKit`),
including duplicate importers and same-symbol imports across libraries, the non-identifier/ELF-valid names `foo.bar`, `int`,
`_sk_private_entry`, the refused `main`, the non-ELF `?Foo@Bar@@`, and `SetLastError`/`ExactSpelling`/`Cdecl` flags.
`FixtureRuntime` stands in for a managed runtime-pack assembly listed in a synthetic `.deps.json`.

Build results: library and CLI build with `TreatWarningsAsErrors=true` and `GenerateDocumentationFile=true` for the library
— 0 warnings, 0 errors (Release).

---

## 8. Limitations and next steps

**These stubs are link-time placeholders only.** `uintptr_t f(void) { return 0; }` returns 0 in `x0` and ignores arguments,
so it satisfies Mono `direct-pinvoke` relocations and nothing else. The 789 warnings identify the dangerous subset; the
remaining ~2,180 stubs return `void`/integers/bools where 0 is a benign error/false value. Do not ship a build that
executes the dangerous paths; patch them at IL level (as [smapi-aot.md](smapi-aot.md) §3.1–3.2 and the `GamePatcher` passes
already do) or back them with real implementations.

| Group | Symbols | Why the stub is not a usable implementation / next step |
|---|---:|---|
| `GalaxyCSharpGlue` | 1,121 | 384 `PointerReturn` + 2 `FloatingPointReturn`; SWIG wrappers dereference returned handles/pointers and copy struct/float results. Patch `Program.get_sdk` to skip Galaxy (or replace with IL-level no-op stubs); the stubs only get the link to complete. |
| `steam_api64` + `sdkencryptedappticket64` | 921 | `SteamAPI_Init` returns `false`; 63 interface/handle getters (`SteamAPI_ISteam*_Get*`, `SteamAPI_ISteamClient_GetISteam*`) + 14 other pointer returns yield NULL that Steamworks.NET dereferences; 2 float returns leave `v0` undefined. Patch `Program.get_sdk` / Steamworks.NET calls per smapi-aot.md; then these symbols disappear from the AOT objects and the stubs are GC-able. |
| `libSkiaSharp` | 901 | 289 `PointerReturn` + 17 `FloatingPointReturn`; SkiaSharp is used by the game's screenshot path (patch `Game1.takeMapScreenshot`/SkiaSharp calls); the rest are dead on the MonoGame/Vulkan path. |
| Win32/loader (`user32`, `Imm32`, `ole32`, `Kernel32.dll`, `kernel32`, `kernel32.dll`) | 18 | TextCopy clipboard (`OpenClipboard`, `GetClipboardData`, `GlobalLock`/`GlobalSize`/`GlobalUnlock`, …), `KeyboardInput` (`CallWindowProc`, `SetWindowLong`, `ImmGetContext`, `ImmAssociateContext`), MonoGame `FuncLoader` (`LoadLibraryW`, `GetProcAddress`), SkiaSharp ANGLE loader (`LoadLibrary`, `GetProcAddress`, `eglGetProcAddress` real), `CoInitializeEx`/`CoUninitialize`, `GlobalSize`. Apply the existing `GamePatcher` passes (`DisableClipboardPass`, `DisableKeyboardDispatcherPass`, etc.) / MonoGame static binding. |
| `dlopen`, `dlsym` (`libSystem` + `libdl.so.2`) | 2 | No dynamic linker on Horizon. Stub returns 0 so `FuncLoader` fails when called; MonoGame static binding removes the calls. If a real dl-shim is linked instead, add `dl` (or `libdl.so.2`/`libSystem`) to `RealLibraries` so the stub is suppressed — otherwise the stub's strong `dlopen`/`dlsym` definitions will collide with the shim at link time. |
| Real-linked allowlist — not stubbed | 5 | `SDL_GetClipboardText`/`SDL_SetClipboardText`: defined in `libSDL2.a` (verified) — resolve only when SDL2 is on the link line, otherwise IL-patch. `eglGetProcAddress`: defined in `libEGL.a` (verified) — GL path only; Vulkan target should patch/stub it. `gnu_get_libc_version` (`c`) and `uname` (`libc`): **not defined by devkitA64 `libc.a` or `libnx.a`** (verified 0 matches) — they stay unresolved unless SkiaSharp's Linux platform probe (`SkiaSharp.PlatformConfiguration.gnu_get_libc_version`) and MonoGame's `CurrentPlatform.uname` are IL-patched (preferred), a small compat definition is provided, or `c`/`libc` are dropped from `RealLibraries` so the generator stubs them (stub returns 0 → null version string / `uname` failure; still a link-time fix). |
| Objective-C (`AppKit`: `objc_getClass`, `objc_msgSend`, `sel_registerName`) | 3 | TextCopy's macOS clipboard path; never executed on Switch. Safe to keep as stubs; IL-patch TextCopy if desired. |
| `liblwjgl_lz4` | 3 | Java/LWJGL LZ4 entry points; apply the LZ4 patch/`DisableLz4CompressionPass` then the symbols vanish, or keep the (int-returning) stubs. |
| Mono runtime (`mono_*`, `mini_init_method_rgctx`) | 14 | Not P/Invokes; generated by `mono-aot-cross` and resolved by `libmonosgen-2.0.a` — do not stub. |

Other limitations / next steps:

1. **ABI caveats beyond the warnings.** Stubs take no arguments and return `uintptr_t`. On AArch64 that satisfies integer/pointer returns but (a) leaves `v0` undefined for `float`/`double` returns (21 flagged `FloatingPointReturn`), (b) does not write hidden result buffers for aggregates returned via `x8` (>16 B structs; not specifically flagged), and (c) returns 0 for `bool`/integers, which is only safe for callers that check error/false. Treat every stub as "link-only" until the corresponding call site is proven dead/patched.
2. **Non-ELF symbol names.** `?Foo@Bar@@`-style MSVC names cannot be emitted by GNU as (charset `[A-Za-z0-9_.$]`); the generator skips and flags them. None exist in the real game. If one appears, use the verified `objcopy --add-symbol` workaround or rename at IL level.
3. **Runtime-manifest exclusion is deps.json-driven.** A folder with a self-contained .NET runtime but no `*.deps.json` runtime-pack entry would have its managed framework DLLs scanned too; keep the manifest next to the game DLLs or pass an explicit assembly list / a stricter policy. `--include-runtime-assemblies` is a library option (`PInvokeScanOptions.IncludeRuntimeAssemblies`), not a CLI flag.
4. **Integrate into the AOT/link pipeline.** After ILLink + `mono-aot-cross` of the patched game assemblies, run `generate --game-dir <staged> --output-dir <out> [--policy <policy.json>]`, compile `pinvoke_stubs.c` with `-ffunction-sections -fdata-sections` (plus the repo's `switch.specs`) and add `pinvoke_stubs.o` to the NRO link. A full link of the 14 raw objects + stub object was not performed here; the expected residue is exactly the 19 symbols in §3.3 (5 real-linked + 14 Mono), which the real libraries/IL patches must cover.
5. **Shrink the stub set before link.** Apply the `GamePatcher` IL passes / smapi-aot.md patches, regenerate, and re-run `generate`: every removed P/Invoke reduces the stub count. Use `--gc-sections` and `-Wl,--trace-symbol=<name>` (or a final `nm -u` on the linked ELF) to confirm which stubs are still referenced; the link must fail loudly on any `InvalidElfName`/`ReservedSymbol`/excluded symbol that a patched object still references.
6. **Keep the policy file in the pipeline when it lands.** The default policy is tuned for this game (real allowlist `__Internal`, `nx`, `SDL2`, `EGL`, `GLESv2`, `vulkan`, `m`, `c`; stub everything else). If a real dl-shim, newlib compat layer or additional static library (FAudio, etc.) is linked, record it under `realLibraries` in a checked-in policy JSON so the collision/suppression rules stay correct.

---

## 9. Artifacts retained (outside the repo)

`C:\Users\DreadLord\AppData\Local\Temp\opencode\native-stubs\`:

- `out/` — real-game output: `scan-report.json` (3.3 MB), `scan-summary.txt`, `generate-summary.txt`, `pinvoke_stubs.c`,
  `pinvoke_stubs.h`, `pinvoke-report.json`, `compile.sh`, `pinvoke_stubs.o`, `nm-defined-symbols.txt`.
- `out-run2/` — second generate run for determinism (`pinvoke_stubs.c`/`.h` SHA-256 identical; `generate-stdout.json`).
- `fixture-game/`, `fixture-out/` — fixture assembly + generated stub files (alias syntax compile evidence).
- `alias-test/` — GNU as character probe, alias test C files and `objcopy --add-symbol` / newlib/libnx symbol scripts.
- `probe/` — throwaway Mono.Cecil inventory probes used to design the policy.
