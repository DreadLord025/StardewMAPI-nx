# AOT stage hardening — `scripts/stage_aot.sh` on Stardew Valley 1.6.15

**Date:** 2026-12-19 (container run recorded at `2026-12-19T22:20:24Z`)  
**status: implemented and end-to-end verified in `stardewmapi-nx-toolchain:20260219-rel3` — 243 game-folder DLLs scanned → 14 managed roots selected (63 non-managed, 165 .NET runtime, 1 default-excluded `CPExtBmFont.dll`); ILLink → 71 trimmed DLLs / 15.91 MiB (159 warnings, 0 errors); 71/71 trimmed DLLs AOT-compiled, 231,963/232,780 methods (817 skipped), 340.61 MiB objects, `.text` 92.63 MiB; 124.8 s total (13.6 s ILLink, 91.9 s AOT); 71/71 MVID + SHA-256 matches between `trimmed/` and `romfs/`; `mono_aot_modules.h`/`aot-modules.txt` have CoreLib first (`mono_aot_module_System_Private_CoreLib_info`).**

This report covers the hardening of [scripts/stage_aot.sh](../../scripts/stage_aot.sh) requested by
[stardew-aot-spike.md](stardew-aot-spike.md) §8. It builds on the spike's measurements and validates the real script
end-to-end against the desktop game folder (`C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley`, mounted
read-only at `/game`). No game files or binaries were written to the repository; scratch work is kept outside the repo in
`C:\Users\DreadLord\AppData\Local\Temp\opencode\aot-hardening\`. Only `scripts/stage_aot.sh`, the `stage_aot.sh` section
of `scripts/README.md` and this file changed.

---

## 1. What changed

1. **Input source + filtering** — new `--game-dir PATH` / `GAME_DIR` source alongside `--assemblies-dir` /
   `GAME_ASSEMBLIES` / `<patch>/game/managed`. An embedded `python3` PE/CLI metadata reader (`python_pe_scan`) checks
   the PE optional-header data directory 14 (CLI header) and is used to:
   - keep only managed DLLs (CLI header RVA/size non-zero): 63 native/non-managed DLLs are skipped, including native
     `GalaxyCSharpGlue.dll` (1.9 MB, no CLI metadata), `SDL2.dll`, `steam_api64.dll`, `libSkiaSharp.dll`,
     `api-ms-win-*`, `coreclr.dll`, `hostfxr.dll`, …;
   - skip .NET runtime/BCL DLLs: any file name present in the SDK CoreLib dir
     (`.../mono/libnx.arm64.Debug`) or net9.0 framework dir
     (`.../runtime/net9.0-libnx-Debug-arm64`) is skipped (covers all 165 managed .NET 6 runtime/facade DLLs in the
     game folder, including `System.Private.CoreLib.dll`, `mscorlib.dll`, `netstandard.dll`, `System.*`,
     `Microsoft.CSharp.dll`, `Microsoft.VisualBasic*.dll`, `Microsoft.Win32.*.dll`), plus a known-name fallback list
     (`api-ms-win-*`, `hostfxr`, `hostpolicy`, `coreclr`, `clrjit`, `clretwrc`, `mscordaccore*`, `mscordbi`,
     `mscorrc`, `msquic`, `dbgshim`, `ucrtbase`, `vcruntime*`, `msvcp*`, `PresentationCore/Foundation`,
     `WindowsBase`, …). `System.Data.HashFunction.*` and `Microsoft.Extensions.*` are explicitly kept as third-party
     game libraries: a blanket `System.*`/`Microsoft.*` rule would have dropped the game's real
     `System.Data.HashFunction.Core/Interfaces/xxHash.dll` and
     `Microsoft.Extensions.DependencyInjection.Abstractions.dll` dependencies (none of them is in the SDK BCL);
   - exclude `CPExtBmFont.dll` by default with a warning (it references `MonoGame.Framework.Content.Pipeline`, a
     Content Pipeline build-time assembly not shipped with the game);
   - apply `AOT_EXCLUDE` / `--exclude`.
   Selected DLLs are copied (SHA-256 compared against the source) into `<aot-dir>/inputs/`; the raw game folder is never
   used as an ILLink `-d` or `mono-aot-cross --path` directory, so .NET 6 runtime DLLs cannot shadow the SDK BCL.
   Explicit `--assemblies` / `AOT_ASSEMBLIES` bypass the automatic filter (non-managed roots fail with a clear error;
   `--exclude` still applies), preserving the documented `--assemblies System.Collections.dll` smoke test. All skipped
   names/categories are written to `logs/input-filter.log`, `input-filter.tsv` and the manifest `inputFilter`.
2. **Flags** — default remains `full,static,direct-icalls,direct-pinvoke`. `AOT_FLAGS` still overrides, but `interp`
   without `full` is now rejected (exit 1, the silent 0/0 empty-stub trap from the spike), `direct-icalls` /
   `direct-pinvoke` without `static` is rejected, and a missing `full` warns.
3. **Search paths** — CoreLib dir, net9.0 framework dir, `illink.dll` and `mono-aot-cross` use the exact rel-3 paths
   with `find` fallbacks under `$MONO_NX_SDK`. Each `mono-aot-cross` call passes exactly one `--path=` per directory,
   in the spike's order: `--path=<trimmed> --path=<SDK CoreLib> --path=<SDK net9.0 framework>`. ILLink gets
   `-d <staged inputs> -d <SDK CoreLib> -d <SDK framework>` (same order as the spike).
4. **MVID manifest + validation** — the embedded `python3` helper parses PE → CLI header → `BSJB` metadata root →
   `#GUID` stream (little-endian GUID) and the `#~` tables for MethodDef counts. For every trimmed module the
   manifest records raw provenance (`rawSource`: `game-input`/`sdk-corelib`/`sdk-framework`, `rawPath`, `rawBytes`,
   `rawSha256`, `rawMvid`, method counts), trimmed bytes/SHA-256/MVID and RomFS MVID, and validates SHA-256 + MVID
   between `trimmed/` and `romfs/` copies after staging (mismatch → exit 1; unparsable MVID → warning + SHA-256
   only). The tool was verified against the spike's MVID table for all 15 managed game DLLs (e.g. `Stardew Valley.dll`
   raw MVID `aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf`, 18,367 methods; trimmed MVID `6cefcfb9-e230-4bda-a3ca-8e0c7360c9bd`).
5. **Log parsing / 0-compiled trap** — each `mono-aot-cross` log is parsed for `Compiled: X/Y`; `skipped = Y - X`
   is recorded. A trimmed DLL with IL bodies (MethodDef rows with RVA ≠ 0, so facades/interfaces legitimately at 0/0
   are allowed) that reports 0 compiled methods fails the assembly with exit 1. If a body-bearing DLL's log has no
   parsable `Compiled:` line, the stage also fails. Per-assembly `compiled`, `total`, `skipped`, `objectBytes`,
   `textBytes` (`aarch64-none-elf-size -A`), `objectSha256`, `aotMillis`, `status` are recorded.
6. **Ordering** — trimmed DLLs are AOT-compiled CoreLib first, then alphabetically. `aot-modules.txt`,
   `aot-modules.tsv`, the manifest `symbols[]` and `mono_aot_modules.h` are emitted in that order, so
   `mono_aot_module_System_Private_CoreLib_info` is the first registration symbol (`STATIC_MONO_SYM(...)` header,
   include guard `STARDEWMAPI_NX_AOT_MODULES_H`).
7. **ILLink** — the SDK descriptors + `--trim-mode link` flow is unchanged; warnings are summarized (total and per IL
   code, e.g. `IL2075=74, IL2026=27, …`) and stored in `logs/illink-warnings.tsv` and manifest
   `illink.warnings`/`illink.warningsByCode`/`illink.errors`.

## 2. Exact commands

All container runs used the pinned image, the repo read-only at `/repo`, the game folder read-only at `/game` and a
scratch workdir outside the repo (`work` for the game run, `work-smoke` for the backward-compatible smoke test):

```powershell
# Dry run (preflight + filter summary + commands)
docker run --rm --platform linux/amd64 `
  -v "C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx:/repo:ro" `
  -v "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley:/game:ro" `
  -v "C:\Users\DreadLord\AppData\Local\Temp\opencode\aot-hardening\work:/workdir" `
  -e STARDEWMAPI_NX_WORKDIR=/workdir `
  stardewmapi-nx-toolchain:20260219-rel3 `
  /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir --game-dir /game --dry-run

# Full game run (ILLink + 71 trimmed DLLs AOT; ~2.1 min)
docker run --rm --platform linux/amd64 `
  -v "C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx:/repo:ro" `
  -v "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley:/game:ro" `
  -v "C:\Users\DreadLord\AppData\Local\Temp\opencode\aot-hardening\work:/workdir" `
  -e STARDEWMAPI_NX_WORKDIR=/workdir `
  stardewmapi-nx-toolchain:20260219-rel3 `
  /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir --game-dir /game

# Backward-compatible framework smoke test (explicit root; 5 trimmed DLLs -> 5 objects)
docker run --rm --platform linux/amd64 `
  -v "C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx:/repo:ro" `
  -v "C:\Users\DreadLord\AppData\Local\Temp\opencode\aot-hardening\work-smoke:/workdir" `
  -e STARDEWMAPI_NX_WORKDIR=/workdir `
  stardewmapi-nx-toolchain:20260219-rel3 `
  /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir `
  --assemblies-dir /opt/mono-nx-sdk/dotnet_runtime/artifacts/bin/runtime/net9.0-libnx-Debug-arm64 `
  --assemblies System.Collections.dll

# Output validation
docker run --rm --platform linux/amd64 --entrypoint /bin/bash `
  -v "C:\Users\DreadLord\AppData\Local\Temp\opencode\aot-hardening\work\build\aot:/aot:ro" `
  stardewmapi-nx-toolchain:20260219-rel3 `
  -c "python3 -m json.tool /aot/aot-manifest.json > /dev/null && echo 'json.tool OK'; wc -l /aot/mono_aot_modules.h /aot/aot-modules.txt /aot/aot-modules.tsv /aot/aot-inputs.tsv /aot/input-filter.tsv; grep -c STATIC_MONO_SYM /aot/mono_aot_modules.h; grep -n Compiled /aot/logs/Stardew_Valley.log; ls /aot/romfs | wc -l"

# Host shell syntax check (Git Bash/MSYS bash 5.3)
bash -n scripts/stage_aot.sh
```

Additional negative checks (all exit as designed): `AOT_FLAGS=static,interp,direct-icalls,direct-pinvoke` → exit 1 with
the 0/0 trap message; `--game-dir /game --assemblies GalaxyCSharpGlue.dll` → exit 1 ("not a managed PE with CLI
metadata … no-cli-header"); `--game-dir /does-not-exist` → exit 3; `--game-dir /game --assemblies-dir /game` → exit 1.

## 3. Results (desktop Stardew Valley 1.6.15, trimmed set, `full,static,direct-icalls,direct-pinvoke`)

Root selection: **243 DLLs scanned → 14 selected**; skipped `nonManaged=63`, `runtime=165`, `defaultExcluded=1`
(`CPExtBmFont.dll`), `userExcluded=0`. Selected roots (10,094,840 B): `BmFont.dll`, `GalaxyCSharp.dll`,
`Lidgren.Network.dll`, `Microsoft.Extensions.DependencyInjection.Abstractions.dll`, `MonoGame.Framework.dll`,
`SkiaSharp.dll`, `Stardew Valley.dll`, `StardewValley.GameData.dll`, `Steamworks.NET.dll`,
`System.Data.HashFunction.Core.dll`, `System.Data.HashFunction.Interfaces.dll`, `System.Data.HashFunction.xxHash.dll`,
`TextCopy.dll`, `xTile.dll`.

ILLink output: **71 DLLs / 16,686,592 B (15.91 MiB)** in 13.59 s; **159 warnings**, 0 errors (`IL2075=74, IL2026=27,
IL2070=17, IL2057=10, IL2060=8, IL2072=5, IL2067=3, IL2080=3, IL2046=2, IL2077=2, IL2091=2, IL2055/IL2059/IL2062/
IL2087/IL2090/IL2100=1 each`). AOT: **71/71 OK**, **231,963/232,780 methods** compiled (817 skipped: 23 in trimmed
`Stardew Valley.dll`, 545 in `System.Private.CoreLib.dll`, 84 in `System.Diagnostics.DiagnosticSource.dll`, 96 in
`MonoGame.Framework.dll`, 42 in `System.Runtime.Numerics.dll`, …), **357,158,608 B (340.61 MiB)** objects,
**`.text` 97,132,448 B (92.63 MiB)**, 91.93 s AOT, **124.8 s total stage**. These match the spike's trimmed-set
measurements (340.6 MiB objects, 92.63 MiB `.text`, 86.8 s AOT on a Linux-native filesystem; the +5 s here is Windows
bind-mount I/O).

| Assembly | Trimmed B | Compiled | Skipped | Object MiB | `.text` MiB | AOT s |
|---|---:|---:|---:|---:|---:|---:|
| `Stardew Valley.dll` | 5,391,360 | 46,281/46,304 | 23 | 77.97 | 23.86 | 21.56 |
| `System.Private.CoreLib.dll` | 3,115,520 | 35,020/35,565 | 545 | 48.59 | 13.36 | 12.05 |
| `System.Private.Xml.dll` | 1,580,032 | 14,232/14,232 | 0 | 20.32 | 5.51 | 4.97 |
| `MonoGame.Framework.dll` | 1,985,024 | 13,214/13,310 | 96 | 17.01 | 4.65 | 4.33 |
| `System.Text.RegularExpressions.dll` | 437,760 | 10,165/10,173 | 8 | 16.94 | 4.37 | 4.31 |
| `System.Linq.Expressions.dll` | 476,672 | 11,741/11,741 | 0 | 15.12 | 3.84 | 3.85 |
| `System.Net.Http.dll` | 539,648 | 8,683/8,684 | 1 | 13.36 | 3.44 | 3.69 |
| `SkiaSharp.dll` | 402,432 | 8,231/8,232 | 1 | 9.36 | 2.31 | 2.38 |
| `System.Net.Security.dll` | 278,528 | 6,067/6,067 | 0 | 9.27 | 2.34 | 2.29 |
| `System.Runtime.Numerics.dll` | 134,144 | 4,702/4,744 | 42 | 7.23 | 1.97 | 1.99 |
| `System.Diagnostics.DiagnosticSource.dll` | 163,840 | 4,835/4,919 | 84 | 6.92 | 1.74 | 1.90 |
| `System.Linq.dll` | 98,304 | 4,398/4,409 | 11 | 6.67 | 1.76 | 1.85 |
| `System.Net.Sockets.dll` | 152,576 | 4,576/4,576 | 0 | 6.52 | 1.66 | 1.73 |
| `System.Net.Primitives.dll` | 80,896 | 4,236/4,242 | 6 | 6.12 | 1.61 | 1.72 |
| `System.Collections.dll` | 49,152 | 4,099/4,099 | 0 | 6.02 | 1.54 | 1.64 |
| `System.Private.Uri.dll` | 91,648 | 3,992/3,992 | 0 | 6.16 | 1.72 | 1.61 |
| `System.Security.Cryptography.dll` | 132,096 | 4,344/4,344 | 0 | 6.16 | 1.54 | 1.61 |
| `System.Formats.Asn1.dll` | 61,952 | 3,889/3,889 | 0 | 5.75 | 1.51 | 1.59 |
| `StardewValley.GameData.dll` | 73,728 | 3,935/3,935 | 0 | 5.47 | 1.37 | 1.56 |
| `Lidgren.Network.dll` | 123,904 | 3,522/3,522 | 0 | 5.02 | 1.35 | 1.43 |
| `xTile.dll` | 49,152 | 3,409/3,409 | 0 | 4.87 | 1.28 | 1.34 |
| `System.Net.NameResolution.dll` | 36,864 | 3,151/3,151 | 0 | 4.57 | 1.18 | 1.38 |
| `System.Data.HashFunction.Core.dll` | 29,184 | 3,057/3,057 | 0 | 4.53 | 1.16 | 1.25 |
| `System.Collections.Concurrent.dll` | 33,280 | 2,921/2,921 | 0 | 4.41 | 1.16 | 1.24 |
| `TextCopy.dll` | 21,504 | 2,975/2,975 | 0 | 4.47 | 1.14 | 1.21 |
| `System.Threading.Channels.dll` | 29,184 | 2,990/2,990 | 0 | 4.47 | 1.16 | 1.19 |
| `System.Data.HashFunction.xxHash.dll` | 12,288 | 2,661/2,661 | 0 | 4.02 | 1.07 | 1.10 |
| `System.Console.dll` | 22,016 | 2,729/2,729 | 0 | 4.00 | 1.05 | 1.08 |
| `Steamworks.NET.dll` | 365,056 | 3,959/3,959 | 0 | 4.37 | 0.92 | 1.04 |
| `GalaxyCSharp.dll` | 383,488 | 3,270/3,270 | 0 | 4.01 | 0.93 | 0.84 |
| remaining 14 small modules (`Microsoft.Extensions.DependencyInjection.Abstractions.dll`, `BmFont.dll`, `System.Memory.dll`, …) | — | 204/204 … 3/3 | 0 | 0.25 … 0.01 | 0.04 … 0.00 | ≤0.13 |
| **Totals (71 modules)** | **16,686,592** | **231,963/232,780** | **817** | **340.61** | **92.63** | **91.93** |

The remaining **27 modules compile 0/0** and are all facade/interface assemblies with `trimmedMethodsWithBody = 0`
(`System.Runtime.dll`, `System.dll`, `System.Core.dll`, `System.Xml.XmlSerializer.dll`, `System.Xml.ReaderWriter.dll`,
`System.Reflection.Emit*.dll`, `System.Threading.Thread.dll`, `System.Buffers.dll`, `System.Numerics.dll`,
`System.Security.Cryptography.Algorithms/Csp/Primitives.dll`, `System.Data.HashFunction.Interfaces.dll`, `mscorlib.dll`,
`netstandard.dll`, `Microsoft.Win32.Primitives.dll`, …); the 0-compiled guard correctly accepts them and would reject
any body-bearing DLL that produced 0/0.

**Backward-compatible smoke test** (`--assemblies System.Collections.dll` against the SDK framework dir): 1 explicit
root, ILLink 5 DLLs (3.5 s, 4 warnings), 5/5 AOT-compiled (34,336/34,787 methods, 451 skipped, 50,567,168 B objects,
`.text` 13,277,448 B, 12.4 s), CoreLib first, 5/5 MVID + SHA-256 matched, manifest valid.

## 4. Manifest excerpt

`python3 -m json.tool` accepts `aot-manifest.json`. Key fields from the game run:

```json
{
  "schema": "stardewmapi-nx.aot/1",
  "status": "complete",
  "inputMode": "game-dir",
  "aotFlags": "full,static,direct-icalls,direct-pinvoke",
  "flags": {
    "raw": "full,static,direct-icalls,direct-pinvoke",
    "list": ["full", "static", "direct-icalls", "direct-pinvoke"],
    "full": true, "static": true, "directIcalls": true, "directPinvoke": true, "interp": false
  },
  "inputFilter": {
    "mode": "game-dir", "explicitRoots": false, "sourceDir": "/game",
    "stagedDir": "inputs", "log": "logs/input-filter.log",
    "scannedDlls": 243, "consideredDlls": 243, "selectedCount": 14, "skippedCount": 229,
    "counts": {"nonManaged": 63, "runtime": 165, "defaultExcluded": 1, "userExcluded": 0}
  },
  "illink": {
    "exitCode": 0, "log": "logs/illink.log", "trimMode": "link",
    "descriptors": ["ILLink.Descriptors.xml", "ILLink.LinkAttributes.xml"],
    "feature": "System.Resources.UseSystemResourceKeys=true",
    "outputDllCount": 71, "outputBytes": 16686592,
    "warnings": 159,
    "warningsByCode": {"IL2075": 74, "IL2026": 27, "IL2070": 17, "IL2057": 10, "IL2060": 8,
      "IL2072": 5, "IL2067": 3, "IL2080": 3, "IL2046": 2, "IL2077": 2, "IL2091": 2, "IL2055": 1,
      "IL2059": 1, "IL2062": 1, "IL2087": 1, "IL2090": 1, "IL2100": 1},
    "errors": 0, "millis": 13588
  },
  "totals": {
    "inputRoots": 14, "trimmedDlls": 71, "modulesOk": 71, "modulesFailed": 0,
    "compiledMethods": 231963, "totalMethods": 232780, "skippedMethods": 817,
    "gameInputBytes": 10094840, "rawBytesAllInputs": 25685240,
    "trimmedBytes": 16686592, "romfsDllBytes": 16686592,
    "objectBytes": 357158608, "textBytes": 97132448,
    "illinkMillis": 13588, "aotMillis": 91927, "stageMillis": 124805
  },
  "mvidValidation": {
    "checked": 71, "matched": 71, "missingMvid": 0, "sha256Matched": 71,
    "romfsDlls": 71, "coreLibFirst": true
  },
  "tools": {
    "monoAotCross": "Mono JIT compiler version 9.0.3.0 (42.42.42.42424)",
    "dotnet": "11.0.101",
    "gcc": "aarch64-none-elf-gcc (devkitA64) 15.2.0",
    "python": "Python 3.11.2",
    "devkitPro": "/opt/devkitpro",
    "illinkDllSha256": "86eb00b6e561669c89342a90b94b8b91eb411bf7eb56b86de7e284af9a7cc6ad"
  }
}
```

One `inputs[]` entry (`Stardew Valley.dll`; all 71 entries have the same 29 fields):

```json
{
  "name": "Stardew Valley.dll",
  "rawSource": "game-input", "rawPath": "inputs/Stardew Valley.dll",
  "rawBytes": 6268416, "rawSha256": "7f1e5b8e58d2758b78570ba771bbeb03d33522f62188bf6c32edf0cf626deaee",
  "rawMvid": "aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf", "rawMethodDefs": 18367, "rawMethodsWithBody": 17741,
  "trimmedPath": "trimmed/Stardew Valley.dll", "trimmedBytes": 5391360,
  "trimmedSha256": "de8252b255b0b36fe51b442a3bd1a6800e2390a43a956cf8add78da41ae030f5",
  "trimmedMvid": "6cefcfb9-e230-4bda-a3ca-8e0c7360c9bd", "trimmedMethodDefs": 18367, "trimmedMethodsWithBody": 17741,
  "compiled": 46281, "total": 46304, "skipped": 23,
  "object": "obj/Stardew_Valley.o", "objectBytes": 81761760, "textBytes": 25015056,
  "primarySymbol": "mono_aot_module_Stardew_20_Valley_info",
  "log": "logs/Stardew_Valley.log", "symbolsFile": "logs/Stardew_Valley.symbols",
  "aotMillis": 21556, "status": "ok",
  "romfsMvid": "6cefcfb9-e230-4bda-a3ca-8e0c7360c9bd",
  "mvidMatchesRomfs": true, "sha256MatchesRomfs": true
}
```

(Trimmed `Stardew Valley.dll` is 5,391,360 B and compiles 46,281/46,304 — identical to the spike's trimmed-set table;
its MVID changes after ILLink, as expected. The only difference from the spike's 72-DLL ILLink run is the absent
`CPExtBmFont.dll`.) Output checks: `mono_aot_modules.h` = 78 lines, **71** `STATIC_MONO_SYM(...)` entries, first
`STATIC_MONO_SYM(mono_aot_module_System_Private_CoreLib_info);`, last line
`#endif /* STARDEWMAPI_NX_AOT_MODULES_H */`; `aot-modules.txt` = 71 lines, first
`mono_aot_module_System_Private_CoreLib_info`; header entries and manifest `symbols[]` are identical; `aot-inputs.tsv`
= 71 rows × 29 columns; `aot-modules.tsv` = 71 rows; `input-filter.tsv` = 243 rows; `romfs/` = 72 files
(71 DLLs + `icudt77l.dat`, 31,895,376 B); `logs/Stardew_Valley.log` contains `Compiled: 46281/46304`.

## 5. Pitfalls handled

| Spike pitfall | Handling in `stage_aot.sh` |
|---|---|
| Native `GalaxyCSharpGlue.dll` aborts ILLink (`IL1012` / `BadImageFormatException`) | PE CLI-header check (data dir 14) in the embedded `python3` inspector; skipped as non-managed in auto mode, clear exit-1 error if named explicitly |
| 227 `.NET 6` runtime/native DLLs in the self-contained game folder | Filtered: 63 non-managed + 165 managed `.NET 6` runtime facades (names present in SDK CoreLib/net9.0 BCL dirs) + known runtime names; never staged; selected 14 DLLs copied to `inputs/`, which is the only game dir passed to ILLink `-d` |
| `CPExtBmFont.dll` fails on missing `MonoGame.Framework.Content.Pipeline` | Excluded by default with warning; explicit `--assemblies CPExtBmFont.dll` still overrides (and would fail at AOT, as expected) |
| Search-order shadowing by game `.NET 6` BCL | AOT uses `--path=<trimmed> --path=<SDK CoreLib> --path=<SDK net9.0 framework>` (one flag per dir, no colon list); ILLink uses `-d inputs -d CoreLib -d framework` |
| `static,interp,…` without `full` compiles 0/0 silently | Rejected up front (exit 1); plus per-assembly guard: 0 compiled with `methodsWithBody > 0` → exit 1; facades with 0 method bodies allowed |
| Trimmed DLLs have new MVIDs; RomFS must be the exact AOT-compiled bytes | Trimmed SHA-256 and MVID are computed and then re-checked against the `romfs/` copies after `cp -a`; mismatch → exit 1 (`71/71` matched in the run) |
| CoreLib must be registered first | CoreLib compiled first; ordered symbol aggregation makes `mono_aot_module_System_Private_CoreLib_info` the first `aot-modules.txt`/`mono_aot_modules.h`/manifest symbol |
| ILLink warnings hide reflection breakage | Warning total + per-code counts recorded (`159`, `IL2075=74`, …) in manifest and `logs/illink-warnings.tsv`; descriptors remain a TODO (below) |
| 23 skipped methods in `Stardew Valley.dll` | Recorded (`compiled=46281`, `total=46304`, `skipped=23`) and surfaced in manifest totals/notes; no mono-aot-cross diagnostic exists to identify them |

## 6. Remaining limitations / TODOs

- **Trimming descriptors/rooting policy are still missing.** ILLink completes with the SDK XML files only and 159
  reflection warnings (IL2075/IL2026/IL2070/IL2057/IL2060) on `Netcode.NetRefTypes`, `NetRefBase<T,TSelf>.createType`,
  `Force.DeepCloner`, `BmFont.FontLoader.Parse`/`XmlSerializer` save paths, MonoGame `ContentTypeReaderManager`,
  `Lidgren.NetBuffer`, `Galaxy.Api` SWIG callbacks, etc. The AOT build succeeds, but trimming can silently remove
  metadata needed at runtime until Stardew/MonoGame/XmlSerializer descriptors (or a partial-trim policy) are added.
- **No object `image_table` check yet.** MVID binding is validated between `trimmed/` and `romfs/` (and raw MVID is
  recorded), but the spike's terrabuilder-style check parsing `.rodata` `image_table` inside each `.o` against the
  RomFS DLL MVIDs is not implemented.
- **No LLVM.** rel-3's `mono-aot-cross` is Debug non-LLVM; LLVM AOT/sidecars/linker sections are a toolchain upgrade.
- **±128 MiB CALL26 reach.** `totals.textBytes` = 92.63 MiB for the trimmed base-game set; the spike projects
  ~97–105 MiB including runtime/launcher, leaving ~20–30 MiB headroom; mods or LLVM/partial-AOT policy remain open.
- **P/Invoke symbol wall is out of scope for this stage.** `direct-pinvoke` still requires stubbing/patching
  `GalaxyCSharpGlue` (1,117 symbols), `libSkiaSharp` (901), `steam_api64` (921), Win32/SDL clipboard, LWJGL LZ4 and
  misc before linking (2,988 unique undefined symbols for the raw 15-DLL set) or switching to the dl-shim.
- **23 skipped `Stardew Valley.dll` methods** (46,281/46,304) are compiled without diagnostic; verify/accept before
  runtime testing.
- **Runtime blockers unchanged** (`Reflection.Emit`/`LocalMultiplayer`, MonoGame `FuncLoader`, `XmlSerializer`
  dynamic mode, `Expression.Compile`, `Force.DeepCloner`, …; see [smapi-aot.md](smapi-aot.md)).
- **Launcher macro/layout TODO:** `STATIC_MONO_SYM` and the RomFS layout still need to be confirmed against
  `src/native`; `stage_link.sh` remains a placeholder.

## 7. Artifacts retained (outside the repo)

`C:\Users\DreadLord\AppData\Local\Temp\opencode\aot-hardening\`:
`work\build\aot\` (manifest, logs, `mono_aot_modules.h`, `aot-modules.txt/tsv`, `aot-inputs.tsv`, `input-filter.tsv`;
the 340 MiB `obj/*.o` and other heavy outputs were cleaned after validation), `work-smoke\build\aot\` (smoke manifest),
`peinfo.py`/`extract.py` (development helpers), `run.log`. No containers were left running (`docker run --rm`); only
`scripts/stage_aot.sh`, `scripts/README.md` and this report changed in the repository.
