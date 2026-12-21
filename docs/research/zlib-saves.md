# zlib-compressed save output (`compress-saves-zlib` pass): official Switch save format

**Status: implemented as an opt-in GamePatcher pass + GamePatcher CLI flag + `stage_patch.sh --zlib-saves`; real-DLL
apply/verify/idempotency tests and a desktop x64 probe pass; NOT enabled by default and NOT yet hardware-verified.**
Branch: `work/zlib-saves` (based on `main` @ `7ff5787`). No game files or keys in the repo.

Scratch (not committed): `C:\Users\DreadLord\AppData\Local\Temp\opencode\wt-zlib-saves-probe\` (`inspect/` Cecil dumper,
`probe/` ZlibProbe, `cli/` CLI runs on a temp copy of the game dir, `stage/` stage_patch.sh run, `*.il.txt`, `*.log`).

---

## 1. What changes and why

On hardware the game wrote the main save as plain UTF-8 BOM XML (new save `sdfghjkl_457467913`: 3,066,741 B), while the
official Switch save is zlib (`Deepland_457105222`: main 120,045 B starting `78 9C`, `SaveGameInfo` 67,567 B plain XML).
The desktop `Stardew Valley.dll` 1.6.15.24356 already contains both halves of the official format:

- **Writer (desktop = plain XML):** `StardewValley.SaveGame/<getSaveEnumerator>d__94::MoveNext()` logs
  `"Saving without compression..."` and writes `fstream.Write(buffer1, 0, buffer1.Length)` where `buffer1` is the full
  `SaveSerializer.Serialize<SaveGame>` XML. `SaveGameInfo` is written separately (plain XML, no buffer).
- **Compressor already in the assembly:** `Ionic.Zlib.ZlibStream.CompressBuffer(byte[])` — `public static`, same
  assembly (pure managed DotNetZip), IL: `new MemoryStream(); new ZlibStream(ms, CompressionMode.Compress (0),
  CompressionLevel 9); ZlibBaseStream.CompressBuffer(b, z); return ms.ToArray();`. Before this pass nothing in
  `Stardew Valley.dll` called it, so the new game-code call is also what makes `CompressBuffer`/`ZlibBaseStream.CompressBuffer`
  reachable for `--aot=full`.
- **Reader already auto-detects zlib:** `StardewValley.SaveGame::TryReadSaveFile` peeks the first byte (`ReadByte()`,
  `Position--`) and when it is `120` (`0x78`) wraps the stream in `new Ionic.Zlib.ZlibStream(stream,
  CompressionMode.Decompress (1))` before `SaveSerializer.Deserialize<SaveGame>(stream)` (see §3). Plain XML (BOM `EF`
  or `<` `3C`) takes the unwrapped path. This is in the desktop 1.6.15 DLL itself, so the same reader accepts zlib and
  plain saves on desktop and on our build.

The pass therefore only changes the **writer**: insert `buffer1 = ZlibStream.CompressBuffer(buffer1)` before the single
main-save `fstream.Write(buffer1, 0, buffer1.Length)`. The XML content, `SaveGameInfo`, the temp-file names, the renames
and the `_old` backups are untouched.

## 2. Real assembly evidence (`Stardew Valley.dll` 1.6.15.24356)

| Item | Value |
|---|---|
| Path | `C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Stardew Valley.dll` |
| Size / SHA-256 | 6,268,416 B / `7f1e5b8e58d2758b78570ba771bbeb03d33522f62188bf6c32edf0cf626deaee` |
| Identity | `Stardew Valley, Version=1.6.15.24356`, `.NETCoreApp,Version=v6.0`, MVID `aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf` |
| Save type | `StardewValley.SaveGame` (namespace `StardewValley`; `StardewValley.SaveSerialization` only holds `SaveSerializer`) |
| State machine | `StardewValley.SaveGame/<getSaveEnumerator>d__94` (nested private), fields `<fstream>5__7` (`System.IO.Stream`), `<buffer1>5__10` (`System.Byte[]`), `<mstream1>5__8`, `<tempDataPath>5__6`, `<tempFarmerPath>5__5`, … |
| `MoveNext()` | 822 instructions, maxstack 6, initlocals, 10 locals, 6 exception handlers; the write site sits at instruction index 662, outside every try/handler range (try ranges 28–36, 50–58, 558–565, 693–700, 762–771, 786–794); the only branch into the region is the state `switch` target `IL_09b8` before it |
| `Ionic.Zlib.ZlibStream.CompressBuffer(byte[])` | `Public, Static, HideBySig System.Byte[] …CompressBuffer(System.Byte[])`, same module, `hasBody=True`; only caller in the assembly is DotNetZip itself (`ZlibStream.CompressBuffer` → `ZlibBaseStream.CompressBuffer`), i.e. no game caller before this pass |

### 2.1 Original write site (`MoveNext`, IL_09bf–IL_09d4)

```
IL_09bf: ldarg.0
IL_09c0: ldfld        System.IO.Stream StardewValley.SaveGame/<getSaveEnumerator>d__94::<fstream>5__7
IL_09c5: ldarg.0
IL_09c6: ldfld        System.Byte[] StardewValley.SaveGame/<getSaveEnumerator>d__94::<buffer1>5__10
IL_09cb: ldc.i4.0
IL_09cc: ldarg.0
IL_09cd: ldfld        System.Byte[] StardewValley.SaveGame/<getSaveEnumerator>d__94::<buffer1>5__10
IL_09d2: ldlen
IL_09d3: conv.i4
IL_09d4: callvirt     System.Void System.IO.Stream::Write(System.Byte[],System.Int32,System.Int32)
```

This is the only `Stream::Write(byte[], int, int)` in `MoveNext` (and the only main-save write in `SaveGame`). The
`SaveGameInfo` write later in the same method is `XmlWriter.Create(stream, settings)` → `SaveSerializer.Serialize<Farmer>`
(direct XML, no byte buffer), so it is never matched and stays plain XML.

### 2.2 The edit (`MoveNext`, 822 → 827 instructions)

Inserted before `IL_09bf`, using the `ldfld` operands found at the write site (no hard-coded field names) and the
`MethodDefinition` of `Ionic.Zlib.ZlibStream.CompressBuffer(byte[])` from the same module:

```
IL_09bf: ldarg.0
IL_09c0: ldarg.0
IL_09c1: ldfld        System.Byte[] StardewValley.SaveGame/<getSaveEnumerator>d__94::<buffer1>5__10
IL_09c6: call         System.Byte[] Ionic.Zlib.ZlibStream::CompressBuffer(System.Byte[])
IL_09cb: stfld        System.Byte[] StardewValley.SaveGame/<getSaveEnumerator>d__94::<buffer1>5__10
IL_09d0: ldarg.0
IL_09d1: ldfld        System.IO.Stream StardewValley.SaveGame/<getSaveEnumerator>d__94::<fstream>5__7
IL_09d6: ldarg.0
IL_09d7: ldfld        System.Byte[] StardewValley.SaveGame/<getSaveEnumerator>d__94::<buffer1>5__10
IL_09dc: ldc.i4.0
IL_09dd: ldarg.0
IL_09de: ldfld        System.Byte[] StardewValley.SaveGame/<getSaveEnumerator>d__94::<buffer1>5__10
IL_09e3: ldlen
IL_09e4: conv.i4
IL_09e5: callvirt     System.Void System.IO.Stream::Write(System.Byte[],System.Int32,System.Int32)
```

Stack in the inserted sequence: `ldarg.0` (1), `ldarg.0` (2), `ldfld` (2: this, buffer1), `call` (2: this, compressed),
`stfld` (0) — peak +2 at a point where the original depth is 0; the existing maxstack (6) is unchanged. No exception
handler or branch target is modified (all are instruction references; inserted instructions are before the state-3
resume block's `fstream` load). `IlVerifier` (stack simulation across the full CFG, EH validation) passes, and
`GamePatcher`'s output re-read verification (`VerifyOutputAssembly`: re-read IL hash equals the verified edit) passes.

CLI output (single pass, temp copy of the game dir):

```
[Applied] compress-saves-zlib: … StardewValley.SaveGame/<getSaveEnumerator>d__94::MoveNext(): Insert buffer1 =
Ionic.Zlib.ZlibStream.CompressBuffer(buffer1) (ldarg.0; ldarg.0; ldfld <buffer1>5__10; call CompressBuffer(byte[]);
stfld <buffer1>5__10) before fstream.Write(buffer1, 0, buffer1.Length), … (822 -> 827 instr, 19 changed)
Output SHA-256: 556f685233ae5c48ec0193a204eb71dfe9aa9e0c354780e6d97f62f33d5f7ee4 (5393920 bytes, MVID
aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf, verified=True)
```

(`InstructionsChanged` is 19 rather than 5 because `IlFormatting` renders branch targets as instruction indexes, which
shift by 5 for every branch after index 662.)

### 2.3 Shape validation and idempotency (`CompressSavesZlibPass`)

| Situation | Result |
|---|---|
| `StardewValley.SaveGame` missing | `Skipped` ("Target type … was not found") |
| no nested `<getSaveEnumerator>d__*` state machine | `Skipped` |
| more than one `<getSaveEnumerator>d__*` state machine | `Unsupported` |
| `MoveNext()` missing / wrong shape | `Unsupported` |
| `Ionic.Zlib.ZlibStream.CompressBuffer(byte[])` missing or not `public static byte[] (byte[])` | `Unsupported` |
| no write site matching the exact 10-instruction sequence (ldarg.0; ldfld `System.IO.Stream` field; ldarg.0; ldfld `System.Byte[]` field; ldc.i4.0; ldarg.0; ldfld same field; ldlen; conv.i4; callvirt `System.IO.Stream::Write(byte[], int, int)`; both fields declared on the state machine type) | `Unsupported` |
| more than one matching write site | `Unsupported` (refuses to guess between main save / other buffers) |
| method already calls `Ionic.Zlib.ZlibStream.CompressBuffer` | `Skipped` ("Already patched"); output copied bit-identically with `verified=True` |

All validation happens before `CommitEdit`, so an `Unsupported`/`Skipped` result leaves the assembly untouched
(GamePatcher copies the input bit-identically when nothing was applied).

## 3. Reader auto-detect evidence (`TryReadSaveFile`)

`StardewValley.SaveGame::TryReadSaveFile(string file, string fileNameSuffix, out string error)` (81 instructions):

```
IL_005e: callvirt     System.Int32 System.IO.Stream::ReadByte()
IL_0063: conv.u1
IL_0064: stloc.s      V_4
IL_0066: ldloc.0
IL_0067: dup
IL_0068: callvirt     System.Int64 System.IO.Stream::get_Position()
IL_006d: ldc.i4.1
IL_006e: conv.i8
IL_006f: sub
IL_0070: callvirt     System.Void System.IO.Stream::set_Position(System.Int64)
IL_0075: ldloc.s      V_4
IL_0077: ldc.i4.s     120
IL_0079: bne.un.s     IL_008d
IL_007b: ldstr        "zlib stream detected..."
IL_0080: call         System.Void StardewValley.SaveGame::LogVerbose(System.String)
IL_0085: ldloc.0
IL_0086: ldc.i4.1                                  // CompressionMode.Decompress
IL_0087: newobj       System.Void Ionic.Zlib.ZlibStream::.ctor(System.IO.Stream,Ionic.Zlib.CompressionMode)
IL_008c: stloc.0
IL_008d: nop
IL_008e: ldarg.2
IL_008f: ldnull
IL_0090: stind.ref
IL_0091: ldloc.0
IL_0092: call         T StardewValley.SaveSerialization.SaveSerializer::Deserialize<StardewValley.SaveGame>(System.IO.Stream)
```

So a save whose first byte is `0x78` is inflated with `Ionic.Zlib.ZlibStream`; any other first byte (plain XML with UTF-8
BOM `EF`, or `<` `3C`) is parsed directly. The pass does not edit `TryReadSaveFile` (the real-DLL test compares its
whole formatted body before/after). Each fallback file (`_old`, `_STARDEWVALLEYSAVETMP`) goes through the same
`TryReadSaveFile` call in `TryReadSaveFileWithFallback`, so plain-XML `_old` backups keep working next to zlib saves.

## 4. Desktop probe (x64, .NET 11.0.1, no game content)

`ZlibProbe` loads the real assembly (or the patched output) with `AssemblyLoadContext` on desktop x64 and calls
`Ionic.Zlib.ZlibStream.CompressBuffer(byte[])` and `UncompressBuffer(byte[])` / `new ZlibStream(Stream, Decompress)` by
reflection. Inputs: the new-save main XML `sdfghjkl_457467913` (3,066,741 B, SHA-256
`4755790a5b2bd179a57c0303d2b72a87019a15f6cdbf28f07eff9a4495a99249`) and the inflated official save XML (3,511,691 B,
SHA-256 `d3da591677a8db2c425b034b984c041316507e5b11fb7036a094dd3c2861977a`).

| Input XML | Assembly | Output | Header (first 4 bytes) | Ratio | Round-trip |
|---|---|---|---|---|---|
| new-save 3,066,741 B | original (`7f1e5b8e…`) | 90,047 B, SHA-256 `017c777aeaee0e1c0c8b2205132124805c0f1972edd93a20a4f37c2ad523da6f` | `78 DA EC BD` (CMF `0x78`, FLG `0xDA` → FLEVEL 3 = level 9) | 34.06× (2.94 %) | BCL `ZLibStream`: identical; `Ionic.Zlib.ZlibStream(Stream, Decompress)`: identical; `UncompressBuffer`: identical; Python 3.15.2 zlib 1.4 `zlib.decompress`: identical, CMF/FLG check true |
| new-save 3,066,741 B | patched single-pass (`556f6852…`) | 90,047 B, SHA-256 `017c777a…` (same) | `78 DA EC BD` | 34.06× | same probe results (the patched DLL loads and runs on x64) |
| official XML 3,511,691 B | original | 112,384 B, SHA-256 `07623b49b166451a32fd214ad00c62be506031677cbccfc1732ad8290d89cca1` | `78 DA EC 7D` | 31.25× (3.20 %) | all identical |
| official Switch file (for reference) | — | 120,045 B | `78 9C EC 7D 5B 73 E3 C8` (FLEVEL 2 = level 6) | 29.25× | inflates to 3,511,691 B |

- **Header vs official:** `CompressBuffer` uses `CompressionLevel 9` (BestCompression), so the zlib header is `78 DA`
  (FLEVEL 3), not the official `78 9C` (FLEVEL 2). Both are standard zlib (CMF/FLG checksum valid, no preset dictionary);
  `SaveGame.TryReadSaveFile` only tests the first byte `0x78`; the game's own `Ionic.Zlib.ZlibStream` inflates our
  output bit-identically (probe row 1). The output is slightly smaller than the official file (90,047 B vs 120,045 B on
  comparable XML; 112,384 B vs 120,045 B on the same official XML). Matching `78 9C` would require calling the
  `ZlibStream(Stream, CompressionMode, CompressionLevel)` constructor with level 6 instead of the one-call
  `CompressBuffer`; not done (the design chose `CompressBuffer`).
- **Timing (desktop x64 .NET 11 JIT, 5 runs after warm-up, one call per run):** new-save XML: 117.8, 129.0, 76.9,
  78.4, 96.3 ms; official XML: 184.5, 154.2, 123.2, 89.2, 102.5 ms.
- Reference: BCL `System.IO.Compression.ZLibStream` on the new-save XML: SmallestSize 90,158 B `78 DA`, Optimal
  99,221 B `78 9C`, Fastest 161,147 B `78 01`.

## 5. Pass, options, CLI and stage wiring

- **Pass id:** `compress-saves-zlib` (`GamePatchCatalog.CompressSavesZlibId`), implementation
  `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/CompressSavesZlibPass.cs`, marker interface `IOptInPatchPass`
  (`Patching/IOptInPatchPass.cs`). Registered last in `GamePatcher.PassImplementations` (catalog position 15 of 15).
  Risk: `Medium` (changes the on-disk save format).
- **Opt-in selection:** `GamePatcherApplyOptions.ZlibSaves` (bool, default `false`). `false` → the pass is left out of
  the default pass set of `Scan`/`Apply`/`ScanAssemblies`/`ApplyAssemblies` (main-assembly default set stays 10 passes,
  unchanged output hashes). `true` → the pass is added to the default set. Listing the id in `PassIds`
  (`--pass compress-saves-zlib`) runs it regardless of `ZlibSaves`.
- **GamePatcher CLI:** `apply … --zlib-saves` (GamePatcher.Cli `--help` updated; `list` now prints 15 passes).
  With `--pass` it adds the pass to the explicit list; without `--pass` it joins the default pass set.
- **`scripts/stage_patch.sh --zlib-saves`:** appends `--zlib-saves` to the GamePatcher command, logs it in `--dry-run`,
  and writes `patch.json`:
  ```json
  "zlibSaves": { "mode": "enabled", "pass": "compress-saves-zlib" }
  ```
  (`"mode": "skipped"`, `"pass": null` when the flag is absent; two notes lines describe the pass). `--help` updated.
- **Top-level `stardewmapi-nx` CLI / GUI:** not changed in this branch (no `--zlib-saves` passthrough yet) — see §8.

Verified CLI and stage runs on a temp copy of the real game directory:

| Run | Result |
|---|---|
| `GamePatcher.Cli apply --pass compress-saves-zlib` | 1 applied, 0 errors, `verified=True`, output 5,393,920 B, SHA-256 `556f685233ae5c48ec0193a204eb71dfe9aa9e0c354780e6d97f62f33d5f7ee4` |
| re-apply `--pass compress-saves-zlib` on that output | `Skipped` "Already patched: … already calls Ionic.Zlib.ZlibStream.CompressBuffer(System.Byte[])", output copied bit-identically (`verified=True`, same SHA) |
| `GamePatcher.Cli apply` (default, no flag) | 10 applied (main), `verified=True`, 5,391,360 B, SHA-256 `24f90ea0323d1f5d80a6c81008835c48a8dd0b01c74e419d1b8066c1bdbf6a3a`; no `compress-saves-zlib` in report |
| `GamePatcher.Cli apply --zlib-saves` | 11 applied (main), `verified=True`, 5,391,360 B, SHA-256 `54ef32cc6101a7dcd186992be337a07e1155b532f82d85a77b10882982ff62b4` |
| `GamePatcher.Cli scan <dll>` (default) | no `compress-saves-zlib` entry (opt-in is not evaluated) |
| `stage_patch.sh --zlib-saves` (temp prepare dir with the game's 243 managed DLLs, worktree-built CLIs) | exit 0; `passesApplied=11`, `passesSkipped=1` (Newtonsoft.Json absent); zlib pass `Applied`; output `verified=True`, SHA `54ef32cc…`; `patch.json` `zlibSaves={"mode":"enabled","pass":"compress-saves-zlib"}`; native stubs 3,723 stubs / 38 libraries |
| `stage_patch.sh` without flag | exit 0; `zlibSaves={"mode":"skipped","pass":null}`; output SHA `24f90ea0…`; zlib pass not in the report |

## 6. Save time and performance notes

- `SaveGame.getSaveEnumerator` runs on a worker `Task` (`Game1.hooks.StartTask`, tight `MoveNext` loop), so the inserted
  compression is a one-shot CPU cost inside the save task, not frame-loop work (same reasoning as `xml-load-crash.md`
  §10). It runs after the main XML serialization and before `fstream.Write`, so it does not overlap the writer.
- Costs on the save path (desktop x64 anchors): reflection XML writer ≈1.75 s (new save) / ≈3.58 s (official save)
  (`xml-load-crash.md` §10); `CompressBuffer` ≈77–130 ms for 3.07 MB (≈89–184 ms for 3.51 MB) on desktop x64 JIT.
  So compression adds roughly 4–10 % on desktop next to the writer, and removes ~97 % of the main-file SD write
  (3.0–3.5 MB → 90–112 KB). On Switch ARM cores the managed DotNetZip deflate at level 9 is unmeasured (likely several
  times the desktop time, still small next to the reflection writer); the savings on SD I/O and on save size remain.
- `CompressBuffer` is pure managed DotNetZip inside `Stardew Valley.dll` and allocates a `MemoryStream` + compressor;
  no native zlib dependency is introduced and no new assembly reference is added (same module `MethodDefinition`).
- The compressed bytes are the zlib stream of the exact same `buffer1` XML, so the save payload format is unchanged.

## 7. Tests (all in `tests/StardewMAPI.Nx.GamePatcher.Tests`)

New: `ZlibSavesPassTests.cs` (fixture + CLI) and `ZlibSavesRealDllTests.cs` (real DLL; no-op when the desktop game is
not installed, override with `STARDEWMAPI_NX_GAME_DLL`; the game assembly is copied to a temp workspace). Fixture
additions: `Fixtures/FixtureGame/SaveGame.cs` (synthetic `Ionic.Zlib.ZlibStream` with `CompressBuffer` +
`(Stream, CompressionMode)` ctor, `StardewValley.SaveGame.getSaveEnumerator` with the 1.6.15 write IL shape and
`TryReadSaveFile` with the `0x78` branch). Updated: `CatalogAndJsonTests.cs` (pass catalog now 15 ids; default scan
still 10), `CliTests.cs` (`list` prints 15 passes).

- Fixture: default scan/apply excludes the pass; `ZlibSaves=true` scan lists it (Available, 1 change, +5 instructions);
  explicit `PassIds=[compress-saves-zlib]` applies only that pass; re-apply → Skipped "already patched", output SHA
  unchanged; mutated shapes → `Unsupported` (nop in write site, duplicated write site, `CompressBuffer` signature
  changed); assembly without `SaveGame` → `Skipped`; CLI `--help`/`list`/`apply --zlib-saves`/`--pass X --zlib-saves`
  /plain apply.
- Fixture behavior (patched fixture executed via `PatchedAssembly`): main save file is 120 bytes-ish, first byte `0x78`,
  CMF/FLG checksum valid, BCL `ZLibStream` inflates it to the XML; `SaveGameInfo` stays plain XML (`<?xml` after BOM,
  `<Farmer>`); temp files renamed away; `TryReadSaveFile` loads the zlib save through `Ionic.Zlib.ZlibStream`
  (`LoadedWithZlib=true`, `ZlibLoads=1`) and also loads a plain-XML save written by the unpatched fixture.
- Real DLL: `Scan` default (10 passes, no zlib) vs `ZlibSaves=true` (11 passes, zlib Available, change
  `StardewValley.SaveGame/<getSaveEnumerator>d__94::MoveNext()`, 822 → 827); single-pass `Apply` → Applied,
  `verified=True`, input untouched, output SHA recorded; re-read output IL: exactly one `CompressBuffer` call in the
  whole module, preceded by `ldarg.0; ldarg.0; ldfld <buffer1>5__10` and followed by `stfld <buffer1>5__10` then the
  original `ldarg.0; ldfld <fstream>5__7; ldarg.0; ldfld <buffer1>5__10; ldc.i4.0; ldarg.0; ldfld <buffer1>5__10;
  ldlen; conv.i4; callvirt Stream::Write`, `Close()` after it, exactly one 3-arg `Stream::Write` in `MoveNext`,
  `Serialize<Farmer>` (`SaveGameInfo`) still after it, `TryReadSaveFile` body byte-identical with its `ldc.i4.s 120` +
  `newobj Ionic.Zlib.ZlibStream::.ctor(Stream, CompressionMode)` intact; second apply → Skipped, bit-identical output;
  `Apply` with `ZlibSaves=true` → 11 Applied, `verified=True`.

Results (Release, .NET 11.0.101 SDK):

- `dotnet build tests/StardewMAPI.Nx.GamePatcher.Tests/StardewMAPI.Nx.GamePatcher.Tests.csproj -c Release`: 0 warnings, 0 errors.
- `dotnet test … --filter "FullyQualifiedName~ZlibSaves"`: 11 passed, 0 failed (≈10 s).
- `dotnet test …` (whole GamePatcher.Tests): 165 passed, 0 failed (≈19 s).

## 8. Integration steps (coordinator)

1. Merge/cherry-pick `work/zlib-saves` into `main` (not pushed). Changed paths:
   - `src/StardewMAPI.Nx.GamePatcher/Patching/IOptInPatchPass.cs` (new)
   - `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/CompressSavesZlibPass.cs` (new)
   - `src/StardewMAPI.Nx.GamePatcher/GamePatchCatalog.cs`
   - `src/StardewMAPI.Nx.GamePatcher/GamePatcher.cs`
   - `src/StardewMAPI.Nx.GamePatcher/Models/GamePatcherApplyOptions.cs`
   - `src/StardewMAPI.Nx.GamePatcher/Cli/CliApplication.cs`
   - `scripts/stage_patch.sh`
   - `tests/StardewMAPI.Nx.GamePatcher.Tests/Fixtures/FixtureGame/SaveGame.cs` (new)
   - `tests/StardewMAPI.Nx.GamePatcher.Tests/ZlibSavesPassTests.cs` (new)
   - `tests/StardewMAPI.Nx.GamePatcher.Tests/ZlibSavesRealDllTests.cs` (new)
   - `tests/StardewMAPI.Nx.GamePatcher.Tests/CatalogAndJsonTests.cs`, `CliTests.cs`
   - `docs/research/zlib-saves.md` (new)
2. Keep the pass **off by default** until the hardware test in §9 passes. To try it now: `stage_patch.sh --zlib-saves`
   (or `GamePatcher.Cli apply … --zlib-saves`), then build/link/package as usual. `patch.json` records
   `zlibSaves.mode` and the GamePatcher report lists `compress-saves-zlib` as `Applied`.
3. Optional for the top-level `stardewmapi-nx build` / GUI (not in this branch): add a `--zlib-saves` passthrough
   (`BuildOptions`, `ArgumentParser`, `HelpText`, `StageScripts` inputs → `stage_patch.sh --zlib-saves`) mirroring
   `--content-root`, and a `BuildArguments`/preflight capability check in `Gui.Core` if it should be exposed there.
4. After the hardware round-trip passes, enable by default in `scripts/stage_patch.sh` (append `--zlib-saves` to
   `gamepatcher_cmd` unconditionally or flip the `ZLIB_SAVES` default) and/or drop the `IOptInPatchPass` gating, and
   update the related docs (`switch-save-compat.md`, `xml-load-crash.md` §10, READMEs) — not edited here.

## 9. Hardware test plan (next step; not yet run)

1. Build a test NRO/NSP with `scripts/stage_patch.sh --zlib-saves`; confirm `patch.json` `zlibSaves.mode == "enabled"`
   and `game-patch-report.json` has `compress-saves-zlib` `Applied` on `Stardew Valley.dll` with `verified: true`.
2. On device, boot and load an existing plain-XML save (hw `sdfghjkl_457467913`): must still load (reader takes the
   non-`0x78` branch). This re-checks that `Ionic.Zlib` code presence changed nothing for plain saves.
3. Save in-game, then inspect the SD card save folder (`saves/<name>_<id>/`):
   - main file `<name>_<id>`: first bytes `78 DA` (at least first byte `0x78`), size ≈90–150 KB (official Switch file
     is 120,045 B), no `_STARDEWVALLEYSAVETMP` file left, `_old` backup still plain XML (old format) on the first save;
   - `SaveGameInfo` unchanged (plain XML, starts `EF BB BF 3C`).
4. Reload the new zlib save from the title screen (fresh boot) → must load; this is the first hardware exercise of
   `Ionic.Zlib.ZlibStream(Decompress)` (untested under mono-nx AOT until now) and of `CompressBuffer` under AOT.
5. Load the official Switch save (`Deepland_457105222`), save again, confirm the file is rewritten as our zlib format
   and reloads. Confirm `_old` fallback works (e.g. delete/corrupt the main file with a previous plain `_old` present
   or keep the plain backup) — `TryReadSaveFileWithFallback` uses the same `TryReadSaveFile`.
6. Record save duration (title/clock) with and without the pass; optional: log timestamps around `CompressBuffer`/write
   in a diagnostic build to attribute time on device.
7. Rollback is safe: a plain build (without `--zlib-saves`) still reads zlib saves (same `TryReadSaveFile`), so no data
   migration is needed if the pass is disabled again.
8. Optional, not required: the desktop 1.6.15 `Stardew Valley.dll` has the same `TryReadSaveFile` `0x78` branch, so
   the desktop game's reader should also accept our zlib saves (the desktop writer still emits plain XML); not
   smoke-tested with the full desktop game here (only the shared-DLL IL and the `Ionic.Zlib` decompress probe).

## 10. Remaining risks / open items

- **Not hardware-verified:** everything here is host tests, real-DLL Cecil verification and a desktop x64 probe; no
  Switch save+reload round-trip yet (hence opt-in / default off).
- **`Ionic.Zlib` under mono-nx full AOT:** `CompressBuffer` (writer) and `ZlibStream(Decompress)` (reader, already
  present in `TryReadSaveFile` but never exercised on device because hw saves were plain XML) are pure managed DotNetZip
  in the game assembly. The patch adds the first game-code call to `CompressBuffer`, making it and
  `ZlibBaseStream.CompressBuffer` reachable from `SaveGame/<getSaveEnumerator>d__94::MoveNext` for `--aot=full`.
  Runtime behaviour under AOT is unverified until §9 step 4. Fallback if decompress fails on device: keep plain-XML
  output (pass off) — the official zlib save would then need the launcher-side inflation that `switch_saves.c` already
  does.
- **Header difference:** output is `78 DA` (level 9) vs official `78 9C` (level 6). Standard zlib and accepted by the
  game's own `Ionic.Zlib.ZlibStream` (probe-verified); only a hard-coded `78 9C` check would notice, and
  `TryReadSaveFile` checks only `0x78`.
- **`SaveGameInfo` untouched:** verified by IL (one `CompressBuffer` call in the module, in `MoveNext`; the Farmer XML
  path is a separate `XmlWriter` to `tempFarmerPath`) and by the fixture behaviour test (`SaveGameInfo` plain XML).
  Save-folder listing/loading still reads `SaveGameInfo` as plain XML on both desktop and Switch.
- **Reader for older builds:** saves written with this pass are zlib; game builds without the `0x78` auto-detect
  (pre-1.6-style readers, non-Stardew tooling that assumes XML) cannot read them. Desktop 1.6.15 and Switch official
  readers accept them.
- **Not exercised:** multiplayer/host-client transfer of a zlib save, mods that parse the raw main save file
  themselves, and cloud/platform save services (not used on Switch homebrew). `stage_patch.sh` was validated by a
  real run in a temp prepare dir, not through the top-level `stardewmapi-nx build` CLI (no `--zlib-saves` flag there
  yet).
- **Pre-existing, unrelated:** a failed `assembly.Write` (e.g. missing reference assemblies) leaves a 0-byte
  `.Stardew Valley.dll.<guid>.tmp` in the output directory because `tempExists` is set after the write; the normal
  path uses the full prepared managed directory and is unaffected.
