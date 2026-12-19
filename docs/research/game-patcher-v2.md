# Offline game IL patcher v2 (`StardewMAPI.Nx.GamePatcher`)

Status: **Implemented and verified against the real desktop `Stardew Valley.dll` 1.6.15.24356 and Newtonsoft.Json 13.0.4 (net6.0 and netstandard2.0 copies of the NuGet package SMAPI references)** — 10 passes (9 targeting `Stardew Valley.dll`, 1 targeting `Newtonsoft.Json.dll`), multi-assembly directory scan/apply, 93 xUnit tests pass (was 55), both Release builds have 0 warnings/0 errors, real patched outputs pass the post-write re-read verification and a whole-assembly IL verifier sweep with 0 findings, a second apply is bit-identical and skips every pass as already patched, and a real Newtonsoft.Json serialize/deserialize round-trip works on the patched late-bound path. The patched assemblies have **not** yet been run under mono-nx/Switch AOT; each pass's runtime behaviour is additionally proven by executing patched fixture methods via reflection. (2026-12-20)

Related research: [`game-patcher.md`](game-patcher.md) (v1: passes 1–8, API, safety model), [`smapi-aot.md`](smapi-aot.md) (§1 blockers, §3.1 `Stardew Valley.dll` dynamic-code table, §3.4 Newtonsoft.Json, §5.4 G8/G11/G14), [`switch-assets-input.md`](switch-assets-input.md).

---

## 1. What changed in v2

| Path | Change |
|---|---|
| `src/StardewMAPI.Nx.GamePatcher/Models/GamePatchDefinition.cs` | Added optional `TargetAssembly` (`null` = main/default assembly, else simple assembly name such as `Newtonsoft.Json`). Existing 6-argument construction is unchanged. |
| `src/StardewMAPI.Nx.GamePatcher/Models/GameAssemblyPatchReport.cs`, `GamePatchSetReport.cs`, `GamePatchSummary.cs` | New immutable report types for multi-assembly directory operations (per-assembly reports, aggregate summary, overall errors/warnings). |
| `src/StardewMAPI.Nx.GamePatcher/GamePatchCatalog.cs` | Added `DisableLz4CompressionId`, `DisableNewtonsoftDynamicDelegatesId`, `NewtonsoftJsonAssemblyName`. |
| `src/StardewMAPI.Nx.GamePatcher/GamePatcher.cs` | Added `ScanAssemblies(gameDirectory)` / `ApplyAssemblies(inputDirectory, outputDirectory, options)`; single-assembly `Scan`/`Apply` stay and now evaluate only passes applicable to the assembly (a declared companion target such as `Newtonsoft.Json.dll` runs only its pass; a main assembly runs the main passes). Shared pass execution/atomic write engine. |
| `src/StardewMAPI.Nx.GamePatcher/Patching/GamePatchExecution.cs`, `MethodEditor.cs` | `CommitEdit` accepts P/Invoke declarations as edit sources (records `pinvoke <lib>::<entry>` before state) and `MethodEditor.ReplacePInvokeBody(...)` converts a P/Invoke into a managed method body (clears `PInvokeInfo` + `PInvokeImpl`). |
| `src/StardewMAPI.Nx.GamePatcher/Patching/CecilMatch.cs` | Helpers for pass-through body shapes (`IsLdarg1Ret`, `IsFalseNullOutRet`, `IsLdcI4ZeroRet`), `DerivesFrom`, `ImplementsInterface`, safe `TryResolve`. |
| `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/DisableLz4CompressionPass.cs` | **New pass** `disable-lz4-compression` (G8). |
| `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/DisableNewtonsoftDynamicDelegatesPass.cs` | **New pass** `disable-newtonsoft-dynamic-delegates`, `TargetAssembly = "Newtonsoft.Json"` (G11). |
| `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/DisableDeepClonerPass.cs` | Extended from `GameRunner.SetInstanceDefaults` only to a module-wide scan of game code (all `Force.DeepCloner.DeepClonerExtensions.DeepClone<T>` call sites outside `Force.DeepCloner.*`). Real 1.6.15 still has exactly 1 call site, so behaviour on the real assembly is unchanged. |
| `src/StardewMAPI.Nx.GamePatcher/Cli/CliApplication.cs` | Directory `scan`/`apply` now use the multi-assembly API and print per-assembly + overall summary; `list` shows each pass's target assembly; help/usage updated for multi-assembly and exit codes. File arguments keep the single-assembly report format. |
| `tests/StardewMAPI.Nx.GamePatcher.Tests/` | Fixture additions (`FixtureGame` LZ4/compression mirror; new `FixtureNewtonsoft` project producing `Newtonsoft.Json.dll` mirroring 13.0.4 net6.0 shape), new tests for both passes, multi-assembly API/CLI, set-report JSON, deep-cloner module-wide patch; existing count/CLI assertions updated. 93 tests total. |
| `docs/research/game-patcher-v2.md` | This document. |

No `.sln`, root README, other projects or the game installation were modified. There is no `src/StardewMAPI.Nx.GamePatcher/README.md`; `CliApplication` help text is the project's CLI documentation.

### 1.1 Pass catalog (real-assembly status)

Real-assembly status is from a temporary copy in `%TEMP%\opencode\gp-v2\real`; the installed game directory was only read (`Stardew Valley.dll` SHA-256 `7f1e5b8e…deaee` before and after). Tokens are **input** metadata tokens (Cecil reassigns output tokens).

| # | Pass id | Target assembly | Real 1.6.15.24356 / Newtonsoft 13.0.4 status | Evidence / summary |
|---|---|---|---|---|
| 1 | `disable-local-multiplayer-init` | main (`Stardew Valley`) | **Applied** (unchanged) | `LocalMultiplayer.Initialize` 3→1, `GameRunner..ctor` 74→74, `GameRunner.AddGameInstance` 86→86; see v1 report. |
| 2 | `disable-deepcloner` | main | **Applied** (module-wide scan; still 1 site) | `GameRunner.SetInstanceDefaults` 32→32 (token `0x06000dee`); module-wide scan found `1` `DeepClone` call in game code. 8 `LambdaExpression.Compile` instructions remain only inside unreachable `Force.DeepCloner.*`. |
| 3 | `disable-keyboard-dispatcher` | main | **Applied** (unchanged) | `KeyboardInput.Initialize` 25→1. |
| 4 | `disable-process-kill` | main | **Applied** (unchanged) | `GameRunner.<.ctor>b__11_1` 16→16. |
| 5 | `stub-sdk` | main | **Applied** (unchanged) | `Program.get_sdk` 10→10. |
| 6 | `disable-clipboard` | main | **Applied** (unchanged) | `DesktopClipboard.GetText` 33→5, `SetText` 28→2. |
| 7 | `switch-controller-glyphs` | main | **Applied** (unchanged) | `Utility.controllerMapSourceRect` 2→12. |
| 8 | `noop-screenshot` | main | **Applied** (unchanged) | `Game1.takeMapScreenshot` 70→2 and 417→2. |
| 9 | `disable-lz4-compression` | main | **Applied** | 7 edits, see §1.2; native `liblwjgl_lz4` module reference removed. |
| 10 | `disable-newtonsoft-dynamic-delegates` | `Newtonsoft.Json` | **Applied** on both Newtonsoft.Json 13.0.4 builds tested; **Skipped** when `Newtonsoft.Json.dll` is absent from the input directory (game dir 1.6.15 has none) | 5 edits, see §1.3. |

`GamePatcher.Scan`/`Apply` on the single `Stardew Valley.dll` report 9 main passes; on a single `Newtonsoft.Json.dll` report 1 pass. `ScanAssemblies`/`ApplyAssemblies` on a directory always report both slots (`Stardew Valley` first, `Newtonsoft.Json` second): with Newtonsoft present overall is **10 available / 10 applied, 0 skipped, 0 unsupported**; with only the game DLL present overall is **9 available / 9 applied, 1 skipped, 0 unsupported** (Newtonsoft slot: `Target assembly 'Newtonsoft.Json' was not found in '<dir>'`).

### 1.2 `disable-lz4-compression` (report G8)

**Findings in `Stardew Valley.dll` 1.6.15.24356:**

* `StardewValley.Program::.cctor()` (`0x0600140D`, 13 instr): `IL_0019 newobj LZ4NetCompression::.ctor(); stsfld Program::defaultCompression; ldsfld defaultCompression; stsfld Program::netCompression; ret`.
* `StardewValley.Network.Compress.INetCompression` declares `byte[] CompressAbove(byte[], int)`, `byte[] DecompressBytes(byte[])`, `bool TryDecompressStream(Stream, out byte[])`. The game already ships `NullNetCompression` implementing the same interface as a no-compression fallback (`CompressAbove`/`DecompressBytes` return `arg1`; `TryDecompressStream` sets `out = null` and returns `false`). `DebugCommands.DefaultHandlers.ToggleNetCompression` switches `Program.netCompression` between `Program.defaultCompression` and `new NullNetCompression()`.
* `StardewValley.Network.Compress.LZ4NetCompression` (tokens `0x060022EB`–`0x060022ED`): `CompressAbove` (57 instr) uses `Marshal.AllocHGlobal`, `LWJGL.LZ4.CompressBound`/`CompressDefault` and builds a 9-byte header (`127`, compressed length, original length); `DecompressBytes` (11 instr) checks header byte `127` then calls `DecompressImpl` (which calls `LWJGL.LZ4.DecompressSafe` with unsafe pointer math); `TryDecompressStream` (60 instr) seeks/reads the 9-byte header and calls `DecompressImpl`.
* `LWJGL.LZ4` declares three P/Invokes in native `liblwjgl_lz4`: `lwjgl_compressBound` (`0x06000420` — `liblwjgl_lz4!Java_org_lwjgl_util_lz4_LZ4_LZ4_1compressBound`), `lwjgl_compress_default` (`0x06000421`), `lwjgl_decompress_safe` (`0x06000422`), all `CallConvCdecl`, plus public managed wrappers `CompressBound`/`CompressDefault`/`DecompressSafe`.
* `Program.defaultCompression`/`netCompression` are read by `Netcode/LidgrenMessageUtils.WriteMessage`/`ReadStreamToMessage`, Steam/Galaxy socket helpers, and the debug toggle. In 1.6.15 `LZ4NetCompression` is constructed only in `Program..cctor`.

**Pass edit (all validated before any commit):**

1. `Program..cctor`: replace operand of `newobj LZ4NetCompression::.ctor()` with `newobj NullNetCompression::.ctor()` (validates that `NullNetCompression` implements `INetCompression`, has a parameterless `.ctor`, and the newobj is stored into `Program.defaultCompression`).
2. `LZ4NetCompression.CompressAbove` → `ldarg.1; ret` (returns input unchanged).
3. `LZ4NetCompression.DecompressBytes` → `ldarg.1; ret`.
4. `LZ4NetCompression.TryDecompressStream` → `ldarg.2; ldnull; stind.ref; ldc.i4.0; ret`.
5. Each `LWJGL.LZ4.lwjgl_*` P/Invoke declaration → managed `ldc.i4.0; ret`, clearing `PInvokeInfo`/`PInvokeImpl`; the `liblwjgl_lz4` `ModuleReference` is removed from the assembly when no P/Invoke uses it anymore.

**Real result:** `Applied`, 7 changed methods, 3 P/Invoke bodies added; patched output has **no** `HasPInvokeInfo` method for `liblwjgl_lz4` and no `liblwjgl_lz4` module reference (`inspect pinvoke` lists only 6 remaining P/Invokes: `KeyboardInput` → `Imm32.dll` ×2, `user32.dll` ×2; `WindowsSdlClipboard` → `SDL2.dll` ×2 — all unreachable dead code from other passes). `LWJGL.LZ4` public wrappers remain and call only managed stubs returning 0; private `LZ4NetCompression.DecompressImpl` remains but is unreachable because both public callers were replaced. `NullNetCompression` pass-through semantics match the game's own debug toggle, so messages are sent uncompressed; single-player works without compression. Multiplayer/SDK sockets are out of scope (SDK is stubbed by `stub-sdk`).

### 1.3 `disable-newtonsoft-dynamic-delegates` (report G11)

**Where Newtonsoft.Json comes from.** The game directory 1.6.15.24356 has **no** `Newtonsoft.Json.dll` and `Stardew Valley.deps.json`/`Stardew Valley.dll` assembly references contain no Newtonsoft (the game uses `System.Xml.Serialization` for saves). Upstream SMAPI (`external/Switch-Smapi/upstream/SMAPI/src/SMAPI/SMAPI.csproj`) has `<PackageReference Include="Newtonsoft.Json" />` with `Directory.Packages.props` pinning **`Newtonsoft.Json` 13.0.4**; the `external/Switch-Smapi` submodule is source-only and contains no built `Newtonsoft.Json.dll`. The binary SMAPI's release ships is therefore the NuGet package assembly `newtonsoft.json/13.0.4/lib/net6.0/Newtonsoft.Json.dll` (SMAPI targets `net6.0`); verification used that copy (file version 13.0.4.30916, MVID `00b3a5ef-dbc3-4c2f-9c39-8fe4911d40e8`, 723,368 bytes, SHA-256 `a28c251d…efe05b`) and also the `lib/netstandard2.0` copy (MVID `2f72b062-75e2-4aec-894e-a87479424e21`, 717,736 bytes, SHA-256 `12246aa5…47eee`) because that is the shape the original `smapi-aot.md` report described and another SMAPI packaging could use it. `external` and the game dir were only read; copies were made under `%TEMP%`.

**Findings in Newtonsoft.Json 13.0.4:**

* **net6.0 build (what SMAPI's `net6.0` build restores):** `JsonTypeReflector.get_ReflectionDelegateFactory()` (`0x06000820`, 6 instr) calls `get_DynamicCodeGeneration()` and branches between `DynamicReflectionDelegateFactory::get_Instance()` and `LateBoundReflectionDelegateFactory::get_Instance()`. `JsonTypeReflector.get_DynamicCodeGeneration()` (`0x0600081E`, 9 instr) caches `RuntimeFeature.IsDynamicCodeCompiled` in a nullable bool. `DefaultContractResolver.CreateMemberValueProvider` (`0x06000655`, 12 instr) branches on `DynamicCodeGeneration` between `new DynamicValueProvider(memberInfo)` (which uses `DynamicReflectionDelegateFactory`, i.e. `DynamicMethod`/IL emit) and `new ReflectionValueProvider(memberInfo)`. `ExpressionValueProvider.GetValue/SetValue` call `ExpressionReflectionDelegateFactory::get_Instance()` and compile expressions.
* **netstandard2.0 build:** `JsonTypeReflector.get_ReflectionDelegateFactory()` (`0x0600081D`, 2 instr) unconditionally returns `ExpressionReflectionDelegateFactory.Instance`; `get_DynamicCodeGeneration()` (`0x0600081B`, 9 instr) hardcodes false; `DefaultContractResolver.CreateMemberValueProvider` (`0x06000655`, 3 instr) unconditionally constructs `ExpressionValueProvider`. `ExpressionValueProvider.GetValue` (`0x06000681`) / `SetValue` (`0x06000680`) call `ExpressionReflectionDelegateFactory::get_Instance()`.
* `ExpressionReflectionDelegateFactory` itself has 7 `LambdaExpression.Compile()` call sites; `DynamicReflectionDelegateFactory` has 10 `Reflection.Emit` `DynamicMethod` call sites. Neither is safe on a no-JIT runtime if selected.

**Pass edit (validates every shape first, supports both builds):**

1. `JsonTypeReflector.get_ReflectionDelegateFactory()` → `call LateBoundReflectionDelegateFactory::get_Instance(); ret` (accepts netstandard2.0's 2-instruction shape, the net6.0 `get_DynamicCodeGeneration` branch in either `brfalse`/`brtrue` polarity, or the already-patched body; anything else → `Unsupported`).
2. `JsonTypeReflector.get_DynamicCodeGeneration()` (when present, static bool, 0 params) → `ldc.i4.0; ret` (already `ldc.i4.0; ret` counts as patched).
3. `DefaultContractResolver.CreateMemberValueProvider(MemberInfo)` → replace the `newobj DynamicValueProvider::.ctor` / `newobj ExpressionValueProvider::.ctor` operand with `newobj ReflectionValueProvider::.ctor` (validates `ReflectionValueProvider(MemberInfo)` exists and that the original shape is the known Dynamic/Reflection or Expression shape).
4. `ExpressionValueProvider.GetValue/SetValue` → replace `call ExpressionReflectionDelegateFactory::get_Instance()` with `call LateBoundReflectionDelegateFactory::get_Instance()` so even direct use of the public `ExpressionValueProvider` is late-bound.

**Real result:** `Applied` on both builds, 5 changed methods each. Re-read IL confirms the getter is `call LateBoundReflectionDelegateFactory::get_Instance; ret`, `get_DynamicCodeGeneration` is `ldc.i4.0; ret`, `CreateMemberValueProvider` has only `newobj ReflectionValueProvider::.ctor`, and `ExpressionValueProvider.GetValue/SetValue` call the late-bound getter. Re-apply reports `Skipped` ("Already patched: Newtonsoft.Json uses LateBoundReflectionDelegateFactory, ReflectionValueProvider and no expression/dynamic delegate factory on the default path.").

**Real round-trip verification** (small .NET 11 host loading each DLL in a collectible `AssemblyLoadContext`, calling `JsonConvert.SerializeObject` then `DeserializeObject<RtConfig>` with a config containing a string with `"` and `\`, int, bool and `List<string>`):

```
original net6.0      factory=DynamicReflectionDelegateFactory      provider=DynamicValueProvider      roundtrip ok=True
patched  net6.0      factory=LateBoundReflectionDelegateFactory    provider=ReflectionValueProvider   roundtrip ok=True  json identical
original netstandard2.0 factory=ExpressionReflectionDelegateFactory provider=ExpressionValueProvider roundtrip ok=True
patched  netstandard2.0 factory=LateBoundReflectionDelegateFactory provider=ReflectionValueProvider  roundtrip ok=True  json identical
```

The fixture tests prove the same on synthetic mirrors: the unpatched fixture uses `DynamicReflectionDelegateFactory`/`DynamicValueProvider` and increments `ExpressionReflectionDelegateFactory.CompileCalls`; after patching, factory = `LateBoundReflectionDelegateFactory`, provider = `ReflectionValueProvider`, `CompileCalls == 0`, dynamic/expression provider create counters are 0, late-bound create calls > 0, and the round-trip succeeds for both the net6.0-like and mutated netstandard2.0-like shapes. `ExpressionReflectionDelegateFactory`/`DynamicReflectionDelegateFactory` remain in metadata as unreachable dead code (see §5 G14).

### 1.4 `disable-deepcloner` extension (task 2e)

Cecil scan of the real `Stardew Valley.dll`:

* `Force.DeepCloner.DeepClonerExtensions::DeepClone` call sites in game code: **1** — `StardewValley.GameRunner::SetInstanceDefaults(InstanceGame)` (`0x06000dee`, 32 instr, `call !!0 DeepClonerExtensions::DeepClone<object>(!!0)` at `IL_0017`). No other type outside `Force.DeepCloner.*` references `DeepCloner` or `System.Linq.Expressions` (`scanrefs` for `DeepCloner` and `System.Linq.Expressions` filtered to non-`Force.DeepCloner` returned only that single call site / nothing).
* `LambdaExpression.Compile` call sites: **8**, all inside `Force.DeepCloner.*` — `ClonerToExprGenerator.GenerateProcessMethod` ×1, `ClonerToExprGenerator.GenerateProcessArrayMethod` ×3, `DeepClonerExprGenerator.GenerateProcessMethod` ×1, `DeepClonerExprGenerator.GenerateProcessArrayMethod` ×1, `DeepClonerExprGenerator.GenerateProcessTupleMethod` ×1, `ShallowObjectCloner/ShallowSafeObjectCloner::.cctor` ×1 (`Expression<Func<object,object>>::Compile`).
* `MakeGenericMethod` (6), `MakeGenericType` (4 of 5), `DynamicMethod`/`Reflection.Emit` inside DeepCloner are all inside these same unreachable `Force.DeepCloner` types.

The pass was generalized to scan the whole module (excluding `Force.DeepCloner.*`) and nop every `DeepClone<T>(T)` call, keeping the `GameRunner.SetInstanceDefaults` validation and "already patched" detection. On 1.6.15.24356 it still reports `Applied` with 1 change. A fixture test adds a second call site in a new type (`FixtureDeepCloneProbe.CloneTwice`) and verifies both are nopped, the call returns the same reference with `DeepCloneCalls == 0`, and a second apply skips. No additional DeepClone call sites exist to patch in the real assembly.

---

## 2. Multi-assembly patch sets

### 2.1 Model

* Each `GamePatchDefinition` now carries `TargetAssembly` (`string?`): `null` means the main/default game assembly; a non-null value is the simple assembly name (`Newtonsoft.Json`) and the expected file is `<TargetAssembly>.dll` in the input directory.
* Target slots are derived deterministically from the catalog: **`Stardew Valley`** (`Stardew Valley.dll`, passes with `TargetAssembly == null`) first, then additional target assemblies in first-catalog-appearance order (`Newtonsoft.Json.dll`, passes with that `TargetAssembly`).
* `GameAssemblyPatchReport(TargetAssembly, AssemblyPath, Present, Report)` holds one slot's assembly-level `GamePatchReport`.
* `GamePatchSetReport(Operation, GameDirectory, OutputDirectory, Assemblies, Warnings, Errors, Summary)` holds the per-assembly reports in slot order plus an overall `GamePatchSummary(AssembliesTargeted, AssembliesPresent, AssembliesWritten, PassesAvailable, PassesApplied, PassesSkipped, PassesUnsupported)`. Overall `Warnings`/`Errors` aggregate per-assembly messages prefixed with `[<TargetAssembly>]`; a skipped absent companion is not an error.
* `GamePatcherJson` (same camelCase, indented, camelCase string enums, `WhenWritingNull`) serializes the new types; `GamePatchSetReport.Succeeded` is `[JsonIgnore]` so JSON stays data-only.

### 2.2 Library API

```csharp
// v1 single-assembly API (unchanged shape, still supported):
GamePatchReport scan  = GamePatcher.Scan(assemblyPath);
GamePatchReport apply = GamePatcher.Apply(inputAssembly, outputDirectory, options);

// v2 multi-assembly directory API:
GamePatchSetReport scanSet  = GamePatcher.ScanAssemblies(gameDirectory);
GamePatchSetReport applySet = GamePatcher.ApplyAssemblies(inputDirectory, outputDirectory, options);
```

* **Single-assembly applicability:** if the input assembly's simple metadata name matches a pass's non-null `TargetAssembly`, only that target's passes are evaluated (e.g. `Newtonsoft.Json.dll` → 1 pass); otherwise all main passes (`TargetAssembly == null`) are evaluated (e.g. `Stardew Valley.dll`, `FixtureGame.dll`). Explicit `PassIds` are always executed as requested (so requesting a Newtonsoft pass on another assembly yields `Skipped` "target type not found"). Missing input file/directory; output directory equal to input directory; unknown pass ids; and pass exceptions keep the v1 error messages and abort without writing.
* **Directory `ScanAssemblies`:** read-only. For each slot: look for exact `<file>` then a case-insensitive top-level file name match. Absent main slot → per-assembly error `Game assembly 'Stardew Valley.dll' was not found in '<dir>'.` aggregated into set `Errors`; absent additional slot → `Present=false`, `AssemblyPath=null`, each of its passes `Skipped` with `Target assembly '<name>' was not found in '<dir>'.` (no error). Present additional slot whose metadata simple name does not equal the slot target → `Unsupported` for each pass plus per-assembly error `Assembly name mismatch for target assembly ...`. Present unreadable/corrupt assembly → per-assembly error `Failed to read assembly '<path>': ...`.
* **Directory `ApplyAssemblies`:** validates unknown pass ids, input directory existence, and `outputDir != inputDir` before touching anything. Only slots that have at least one selected pass are processed: with all passes (default) → main + `Newtonsoft.Json`; with `--pass stub-sdk` → main only; with `--pass disable-newtonsoft-dynamic-delegates` → `Newtonsoft.Json` only. For each such slot: absent main → error entry; absent companion → `Skipped` entry (not an error); present → read, check identity (additional slots only), run that slot's selected passes, and if no error write a temp file `.<file>.<guid>.tmp` in the output directory, re-read with Cecil, run `IlVerifier` + body-hash verification for every edit, then `File.Move(temp, final, overwrite: true)`. When every pass is skipped the input bytes are copied bit-identically into the temp file and moved. Failures delete the temp file and leave existing output for that assembly untouched; other assemblies are still processed independently and atomically, and overall `Errors` is non-empty if any assembly failed. The input directory is never written.
* Output directory contains only the target assemblies processed in that invocation (plus whatever the caller writes, e.g. the CLI report); other game files (e.g. `MonoGame.Framework.dll`, content paths) are not copied.

### 2.3 CLI

```
StardewMAPI.Nx.GamePatcher.Cli list
StardewMAPI.Nx.GamePatcher.Cli scan <gameDir|assembly.dll> [--json <out.json>]
StardewMAPI.Nx.GamePatcher.Cli apply --game-dir <dir|dll> --output-dir <dir> [--pass <id>...] [--json <report.json>]
```

* `list` prints every pass (10) with `assembly:` (`Stardew Valley (main)` or `Newtonsoft.Json`), title, risk, target, description.
* `scan <file>` keeps the single-assembly `GamePatchReport` JSON/summary format (back-compat for the v1 CLI tests); `scan <dir>` resolves `Stardew Valley.dll` (error exit 1 with no stdout if missing) and writes/prints a `GamePatchSetReport`, with summary lines `Assemblies: N targeted, M present, 0 written`, `Passes overall: ...`, then per-assembly blocks and per-pass changes/skips.
* `apply --game-dir <dir>` writes a `GamePatchSetReport` to `--json` or `<output-dir>/game-patch-report.json`; `apply --game-dir <file.dll>` keeps the single `GamePatchReport` flow. `--pass` accepts one or more ids after the flag, repeated flags, or `--pass=id`. Default report path inside the game/input directory is refused (e.g. `--output-dir == --game-dir`) and the report JSON is printed to stdout with exit 1.
* Exit codes unchanged: `0` success including skipped/unsupported passes, `1` I/O/validation/apply error (including a per-assembly error in a set report), `2` usage error.
* CLI help text documents the directory multi-assembly behavior, absent companion skip, `Newtonsoft.Json.dll` example, and exit codes.

---

## 3. Real-assembly verification (temp copies only)

All work was under `%TEMP%\opencode\gp-v2\real`; the installed game directory was only read and its `Stardew Valley.dll` SHA-256 stayed `7f1e5b8e58d2758b78570ba771bbeb03d33522f62188bf6c32edf0cf626deaee`. Input copies: `Stardew Valley.dll`, `StardewValley.GameData.dll`, `MonoGame.Framework.dll`, `xTile.dll`, `BmFont.dll` plus (for `input-ms` / `input-ns2`) the two NuGet Newtonsoft.Json 13.0.4 builds. `input-mainonly` mirrors the real game dir (no Newtonsoft).

### 3.1 Build and tests

```
dotnet build src\StardewMAPI.Nx.GamePatcher\StardewMAPI.Nx.GamePatcher.csproj -c Release
    Сборка успешно завершена.  Предупреждений: 0  Ошибок: 0
dotnet build src\StardewMAPI.Nx.GamePatcher\Cli\StardewMAPI.Nx.GamePatcher.Cli.csproj -c Release
    Сборка успешно завершена.  Предупреждений: 0  Ошибок: 0
dotnet test tests\StardewMAPI.Nx.GamePatcher.Tests -c Release
    Пройден!   : не пройдено     0, пройдено    93, пропущено     0, всего    93
```

Test coverage added (55 → 93 cases): both new passes' scan/apply, skip (already patched / missing type) and unsupported shape paths, IL re-read checks, Cecil P/Invoke/module-reference removal, reflection behaviour on patched fixtures (LZ4 stubs and `NullNetCompression`, Newtonsoft late-bound factory + provider + zero `CompileCalls` + JSON round-trip for net6.0-like and netstandard2.0-like shapes), module-wide deep-cloner second call site, multi-assembly `ScanAssemblies`/`ApplyAssemblies` (both fixtures, main-only, missing dir, atomic corrupt-companion with sentinel, assembly-name mismatch, same-dir rejection, unknown pass, missing main with companion still processed, pass selection), set-report JSON round-trip/no extra `succeeded` property, CLI directory set-report scan/apply/idempotency/Newtonsoft-only selection/single-file back-compat/help.

### 3.2 Scan (real copies)

```
scan input-ms (Stardew + Newtonsoft net6.0):
Assemblies: 2 targeted, 2 present, 0 written
Passes overall: 10 available, 0 skipped, 0 unsupported
  [Stardew Valley] Stardew Valley 1.6.15.24356, file 1.6.15.24356 (MVID aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf)
    Passes: 9 available, 0 skipped, 0 unsupported
  [Newtonsoft.Json] Newtonsoft.Json 13.0.0.0, file 13.0.4.30916 (MVID 00b3a5ef-dbc3-4c2f-9c39-8fe4911d40e8)
    Passes: 1 available, 0 skipped, 0 unsupported
scan input-mainonly (game dir copy without Newtonsoft):
Assemblies: 2 targeted, 1 present, 0 written
Passes overall: 9 available, 1 skipped, 0 unsupported
  [Newtonsoft.Json] not found
    Passes: 0 available, 1 skipped, 0 unsupported
      [Skipped] disable-newtonsoft-dynamic-delegates: Target assembly 'Newtonsoft.Json' was not found in '<dir>'.
```

### 3.3 Apply (real copies)

```
apply input-ms -> out-ms (all passes):
Assemblies: 2 targeted, 2 present, 2 written
Passes overall: 10 applied, 0 skipped, 0 unsupported
  [Stardew Valley]  Passes: 9 applied, 0 skipped, 0 unsupported
    Output SHA-256: 98340d0fe587dd1c45f9bd4d0d6378c9293f3b5709a63dec8454616a22335a6e (5390848 bytes, MVID aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf, verified=True)
  [Newtonsoft.Json] Passes: 1 applied, 0 skipped, 0 unsupported
    Output SHA-256: 84608be2c7a4d65ad83ba9aa72c3ed85e9d213b7e75ebfde7e88167b8af37ae1 (708096 bytes, MVID 00b3a5ef-dbc3-4c2f-9c39-8fe4911d40e8, verified=True)

apply input-ns2 -> out-ns2 (all passes):
  Stardew Valley.dll  -> 98340d0f…a6e (5390848 bytes)  [same output as input-ms]
  Newtonsoft.Json.dll -> c5bcd99a6c401a9ec5eab12c1bbfddf32fd0982a5c0e616d6eb665c975336669 (702464 bytes, MVID 2f72b062-75e2-4aec-894e-a87479424e21, verified=True)

apply input-mainonly -> out-mainonly (all passes):
Assemblies: 2 targeted, 1 present, 1 written
Passes overall: 9 applied, 1 skipped, 0 unsupported   [output only Stardew Valley.dll, verified=True]

apply out-ms -> out-ms-2 (re-apply patched output):
Passes overall: 0 applied, 10 skipped, 0 unsupported
  disable-lz4-compression: [Skipped] Already patched: Program..cctor uses NullNetCompression, ...
  disable-newtonsoft-dynamic-delegates: [Skipped] Already patched: Newtonsoft.Json uses LateBoundReflectionDelegateFactory, ...
  Stardew Valley.dll and Newtonsoft.Json.dll in out-ms-2 are bit-identical to out-ms (same SHA-256, sizes).
```

Every output directory contained only the patched DLLs (no `.tmp` files); input copies were unchanged.

### 3.4 IL verifier sweep and structure (real assemblies)

`IlVerifier.Verify` on every method body via reflection (`IlVerifier` is internal; temp tool loaded the built library):

| Assembly | Types | Methods | Bodies | Fields | Instructions | Findings |
|---|---|---|---|---|---|---|
| `Stardew Valley.dll` input | 1887 | 18367 | 17741 | 12801 | 1,058,804 | 0 / 17741 |
| `Stardew Valley.dll` patched (`out-ms`/`out-ns2`) | 1887 | 18367 | 17744 | 12801 | 1,058,138 | 0 / 17744 |
| `Newtonsoft.Json.dll` 13.0.4 net6.0 input | 501 | 4228 | 4107 | 2214 | 100,104 | 0 / 4107 |
| `Newtonsoft.Json.dll` 13.0.4 net6.0 patched | 501 | 4228 | 4107 | 2214 | 100,093 | 0 / 4107 |
| `Newtonsoft.Json.dll` 13.0.4 ns2.0 input | 507 | 4222 | 4101 | 2232 | 99,068 | 0 / 4101 |
| `Newtonsoft.Json.dll` 13.0.4 ns2.0 patched | 507 | 4222 | 4101 | 2232 | 99,061 | 0 / 4101 |

The 3 new method bodies in `Stardew Valley.dll` are the three converted `LWJGL.LZ4.lwjgl_*` P/Invoke stubs (bodies 17741→17744). Instruction delta −666 = v1 passes −553 (recorded: `-2,0,-24,0,0,-28,-26,+10,-68,-415`) + LZ4 method edits −119 (`Program..cctor` 0, `CompressAbove` −55, `DecompressBytes` −9, `TryDecompressStream` −55) + 3 new stub bodies ×2 = +6. Note the change report records `InstructionsBefore = 1` placeholder line (`pinvoke liblwjgl_lz4::<entry>`) for a method that had no IL body; the sum of recorded change deltas is therefore −669 while the assembly-level instruction delta is −666. Newtonsoft net6.0 delta −11 = −4 (getter 6→2) −7 (`get_DynamicCodeGeneration` 9→2) +0 +0 +0; ns2.0 delta −7 = 0 (getter 2→2) −7 +0 +0 +0. Output MVIDs are preserved; changed methods' re-read body hashes matched all recorded `AfterHash` values (`verified=True`).

### 3.5 P/Invoke / native references after patching

`liblwjgl_lz4` is gone from the patched `Stardew Valley.dll` (no P/Invoke info referencing it; module reference removed; `scanrefs` finds only `LWJGL.LZ4` managed wrapper calls to the managed stubs and the unreachable private `LZ4NetCompression.DecompressImpl` call). Remaining P/Invokes in the patched game assembly: 6 — `KeyboardInput.ImmGetContext`, `KeyboardInput.ImmAssociateContext` (`Imm32.dll`), `KeyboardInput.CallWindowProc`, `KeyboardInput.SetWindowLong` (`user32.dll`), `WindowsSdlClipboard.SDL_GetClipboardText`, `WindowsSdlClipboard.SDL_SetClipboardText` (`SDL2.dll`); the corresponding public entry points were already disabled by v1 passes, but these declarations remain metadata/linker blockers (G13).

---

## 4. Reflection-hotspot inventory (task 2c)

Cecil call-site scan of `Stardew Valley.dll` 1.6.15.24356 (input assembly). "Startup" = reached during `Program.Main`/`GameRunner`/`Game1.Initialize`; "Save" = save/load path; "Data" = content/data-driven path; "Dead" = only inside a type unreachable from game code once the named pass is applied.

| API / category | Count | Containing type + method | Path | Decision (and why if not patched) |
|---|---|---|---|---|
| `MakeGenericMethod` | 6 | `Force.DeepCloner.Helpers.ClonerToExprGenerator::GenerateProcessMethod` (1), `GenerateProcessArrayMethod` (2); `Force.DeepCloner.Helpers.DeepClonerExprGenerator::GenerateProcessMethod` (1), `GenerateProcessArrayMethod` (2) | Dead (after `disable-deepcloner`) | **Not patched** — only inside `Force.DeepCloner.*`, unreachable because the single `DeepClone` call site is nopped. Dead methods remain for optional G14 strip. |
| `MakeGenericType` | 5 | `Netcode.NetRefTypes::ReadType(BinaryReader)` (1); 4 × `Force.DeepCloner` generators | Save/Net (NetRef deserialization); Dead (DeepCloner) | **Not patched.** `NetRefTypes.ReadType` reconstructs generic NetField types from saved type names via `MakeGenericType`; changing it would break save/net format compatibility. AOT must supply/compile the known NetField instantiations (generic sharing / explicit roots); verify on device and reject unknown runtime types. |
| `GetFunctionPointer` (`RuntimeMethodHandle`/`MethodBase`) | 0 | — | — | Nothing to patch in the game assembly (SMAPI's `BaseContentManager.RawLoad` is a separate SMAPI blocker). |
| `GetDelegateForFunctionPointer` | 0 | — | — | None in the game assembly (MonoGame `FuncLoader` is a separate assembly, G12). |
| `Marshal.GetFunctionPointerForDelegate` | 1 | `StardewValley.KeyboardInput::Initialize(GameWindow)` | Startup | **Covered** by `disable-keyboard-dispatcher` (method body → `ret`). |
| `DynamicMethod` (newobj/get_ILGenerator) | 6 | `StardewValley.LocalMultiplayer::GenerateDynamicMethodsForStatics()` | Startup (ported by pass 1) | **Covered** by `disable-local-multiplayer-init` (`Initialize` → `ret`, ctor call nopped). |
| `Reflection.Emit` (`AssemblyBuilder`, `ModuleBuilder`, `TypeBuilder`, `FieldBuilder`, `ILGenerator`, `DynamicMethod`, `LocalBuilder`) | 39 | `StardewValley.LocalMultiplayer::GenerateDynamicMethodsForStatics()` (all 39) | Startup (disabled by pass 1) | **Covered** by `disable-local-multiplayer-init`; no other type in `Stardew Valley.dll` references `System.Reflection.Emit`. |
| `Delegate.CreateDelegate` | 10 | `Sickhead.Engine.Util.MemberInfoExtensions::CreateDelegate` (2 helper methods; called by `ReflectionExtensions.TrySetValueFromString` etc.); `StardewValley.DebugCommands::.cctor` (1); `StardewValley.Event::SetupEventCommandsIfNeeded` (2); `StardewValley.GameStateQuery::.cctor` (1); `StardewValley.Triggers.TriggerActionManager::.cctor` (1); `StardewValley.TokenizableStrings.TokenParser::.cctor` (1); `StardewValley.Internal.ItemQueryResolver::.cctor` (1); `StardewValley.Internal.StaticDelegateBuilder::TryCreateDelegate` (1) | Startup/Content/Data (static registries for event commands, state queries, trigger actions, tokens, item queries; `StaticDelegateBuilder` resolves content-specified `Type::Method` strings); `Sickhead` helper for reflection formatting/binding | **Not patched.** These bind static game methods to game delegate types for data-driven registries; there is no code emission, and reflection `Delegate.CreateDelegate(Type, MethodInfo)` is supported by AOT when metadata and delegate instantiations are preserved (keep all game types/methods; test trigger actions/event commands on device). Patching would require replacing the registries with generated tables (future work if the runtime probe shows failures). |
| `LambdaExpression.Compile` / `Expression<T>::Compile` | 8 | 7 in `Force.DeepCloner.Helpers.ClonerToExprGenerator`/`DeepClonerExprGenerator`; 1 in `Force.DeepCloner.Helpers.ShallowObjectCloner/ShallowSafeObjectCloner::.cctor` | Dead (after `disable-deepcloner`) | **Covered** by `disable-deepcloner` from game code; types remain in metadata. Optional dead-code strip (G14) if the AOT toolchain rejects dead `Expression.Compile` references. |
| `Force.DeepCloner` call sites in game code | 1 | `StardewValley.GameRunner::SetInstanceDefaults(InstanceGame)` `call DeepClone<object>` | Startup (single-player `GameRunner` path) | **Patched** (`disable-deepcloner`, now module-wide). All `DeepCloner` refs outside `Force.DeepCloner.*` = this single call site. |
| `Type.GetType(string)` | 10 | `Force.DeepCloner.Helpers.DeepClonerSafeTypes::.cctor` (2, dead); `DebugCommands/DefaultHandlers::Monster` (1); `Game1::CreateGameLocation` (1); `SpecialOrder::GetSpecialOrder` (2); `Trinket::GetEffect` (1); `StaticDelegateBuilder::TryCreateDelegate` (1); `Building::CreateInstanceFromId` (1); `Building::createIndoors` (1) | Data (save/content-driven type IDs) + dead | **Not patched.** Reflection lookup of game types by data ID; not codegen. AOT-safe as long as type metadata is preserved; verify game creation paths on device. |
| `Assembly.GetTypes` | 2 | `StardewValley.LocalMultiplayer::GetStaticFieldsAndDefaults` (dead after pass 1); `StardewValley.SaveMigrations.SaveMigrator::GetAllMigrators(bool)` | Dead; Save (migration discovery) | **Not patched.** `SaveMigrator` reflects over game assembly types to find `ISaveMigrator`s; no codegen, works with preserved metadata. |
| `AppDomain.GetAssemblies` | 2 | `Netcode.NetRefTypes::GetType(string)` (Save/Net type-name lookup); `StardewValley.LocalMultiplayer::GetStaticFieldsAndDefaults` (Dead) | Save/Net; Dead | **Not patched.** `NetRefTypes.GetType` scans loaded assemblies for a NetField type name; AOT metadata must be preserved; unknown/mod-defined NetField types are an AOT limitation to verify (SMAPI report: precompile known NetFields). |
| `Activator.CreateInstance` (incl. generic `CreateInstance<T>`) | 28 | Netcode: `NetArray<T>.createField`, `NetDictionary<TKey,TValue>` (4), `NetEvent1<T>.readEventArg`, `NetEvent1Field<T,TField>` (2), `NetRefBase<T,TSelf>.createType(Type)`, `NetSynchronizer.sendVar<T,TField>`, `NetPausableField<T,TField,TField>` (generic activation on net/save paths); `Game1.CreateGameLocation`, `Game1.ResetIslandLocations` (3), `SpecialOrder.GetSpecialOrder` (2), `Trinket.GetEffect`, `ToolDataDefinition.CreateToolInstance`, `BaseEnchantment.GetOne`, `Building.CreateInstanceFromId`/`createIndoors` (4), `SaveMigrator.GetAllMigrators`, `DebugCommands.Monster`, `GameRunner.AddGameInstance`/`SaveInstance` | Startup (`GameRunner.AddGameInstance` activation of `LocalMultiplayer.StaticVarHolderType` is patched by pass 1), Save/Net, Data | **Not patched** (except the pass-1 edit). `Activator.CreateInstance(Type)` is AOT-compatible with preserved metadata; generic `CreateInstance<T>` requires the instantiation to exist (AOT roots). `SaveInstance` still contains `Activator.CreateInstance(StaticVarHolderType)` but runs only when `force || IsLocalMultiplayer()`; single-player has one game instance, so it is not reached (split-screen unsupported). Test net/save paths on device. |
| `XmlSerializer` constructions | 8 | See §4.1 | Startup + Save | **Not patched** — no safe game-side IL switch; see §4.1. |
| `Assembly.Load`/`LoadFrom`/`UnsafeLoadFrom` | 0 | — | — | None in `Stardew Valley.dll` (SMAPI runtime mod loading is separate, §5). |

`Reflection.Emit`/`Expression.Compile` total counts for reference: `Reflection.Emit` 39 (all `LocalMultiplayer`), `Expression.Compile` 8 (all `Force.DeepCloner`), `MakeGenericMethod` 6 (all `Force.DeepCloner`), `MakeGenericType` 5 (1 `NetRefTypes`, 4 `Force.DeepCloner`), `Marshal.GetFunctionPointerForDelegate` 1 (`KeyboardInput`). No `Calli`, `DispatchProxy`, `RuntimeHelpers.PrepareMethod`, `GetDelegateForFunctionPointer` or `Assembly.Load` in the game assembly.

### 4.1 `XmlSerializer` creation sites (task 2d)

| # | Site (input) | Constructor / settings | Path | Notes |
|---|---|---|---|---|
| 1 | `StardewValley.SaveGame::.cctor()` | `new XmlSerializer(typeof(SaveGame), new[]{ Character, GameLocation, Item, Quest, TerrainFeature })` | Save (also triggered by `SaveSerializer.GetSerializer` for known types; `Game1.Initialize` starts `InitializeSerializers` via `DoThreadedInitTask`) | 5 sers in one static ctor: `serializer`, `farmerSerializer`, `locationSerializer`, `descriptionElementSerializer`, `legacyDescriptionElementSerializer`. |
| 2 | same | `new XmlSerializer(typeof(Farmer), new[]{ Item })` | Save/Startup | Farmer root serializer. |
| 3 | same | `new XmlSerializer(typeof(GameLocation), new[]{ Character, Item, TerrainFeature })` | Save/Startup | Location serializer. |
| 4 | same | `new XmlSerializer(typeof(Quests.DescriptionElement), new[]{ Character, Item })` | Save/Startup | Description element serializer. |
| 5 | same | `new XmlSerializer(typeof(SaveMigrations.SaveMigrator_1_6/LegacyDescriptionElement), new[]{ Quests.DescriptionElement, Character, Item })` | Save/Startup | Legacy description element serializer. |
| 6 | `StardewValley.SaveSerialization.SaveSerializer::GetSerializer(Type)` | `new XmlSerializer(Type)` for any type not among the five above; cached in `_serializerLookup` | Startup + Save | `Game1.InitializeSerializers` (scheduled from `Game1.Initialize` via `DoThreadedInitTask(new ThreadStart(InitializeSerializers))`) calls `GetSerializer(typeof(Farmer))` and lazily `GetSerializer(typeof(StartupPreferences))`; `Options::.ctor` (called from `Game1.Initialize`) calls `GetSerializer(typeof(Options))`; `SerializableDictionary<TKey,TValue>::.cctor` calls it for key/value types; `SaveSerializer.Serialize/Deserialize<T>`, `GameServer.sendAvailableFarmhands`, `NetFarmerRoot..ctor` also use it. `SaveSerializer.SerializeFast/DeserializeFast` just call `XmlSerializer.Serialize/Deserialize`. |
| 7 | `StardewValley.SaveSerialization.Vector2Serializer::.ctor()` | calls `base(typeof(Vector2))` + custom `Vector2Reader`/`Vector2Writer` (subclass supplies `CreateReader`/`CreateWriter`/`Serialize`/`Deserialize`) | Save/Net (`NetRefBase<T,TSelf>.Serializer` for `Vector2`) | Serializer type is `Microsoft.Xna.Framework.Vector2` with custom overrides. |
| 8 | `StardewValley.SaveMigrations.SaveMigrator_1_6/<>c::<ApplySaveFix>b__3_25()` | `new XmlSerializer(typeof(LegacyDescriptionElement), new[]{ DescriptionElement, Character, ... })` | Save (migration only, version upgrade) | Used during old-save migration. |

`StartupPreferences.serializer` is initialized to `null` in `StartupPreferences..cctor` and set via `SaveSerializer.GetSerializer(typeof(StartupPreferences))` in `Game1.InitializeSerializers`. There are no `XmlSerializer(Type, XmlRootAttribute)` or `XmlAttributeOverrides` constructions in 1.6.15.

**Mono BCL implications and decision.** On the desktop .NET 6 BCL shipped with the game (`System.Private.Xml.dll`/`System.Xml.XmlSerializer.dll`), `XmlSerializer` generates a serializer assembly with `Reflection.Emit` (`XmlSerializationILGen`/`CodeGenerator`) when `RuntimeFeature.IsDynamicCodeSupported` is true, and switches to a reflection-only reader/writer (`ReflectionXmlSerializationReader/Writer`) when it is false. mono-nx replaces the BCL with Mono's own class libraries, whose `XmlSerializer` implementation differs (and on Mono AOT may use CodeDom/Reflection.Emit paths or AOT-specific generation); this cannot be proven from the desktop game files. There is **no game-side IL patch** that cleanly forces reflection-only mode: the mode is chosen inside BCL `XmlSerializer` from runtime capability, not by an argument at these 8 call sites. Forcing it by patching `System.Private.Xml` is out of scope for this game patcher (it targets game/companion assemblies, and mono-nx ships Mono's BCL). Therefore no speculative pass was added; instead:

1. Probe on mono-nx early: `RuntimeFeature.IsDynamicCodeSupported`/`IsDynamicCodeCompiled`, construct `new XmlSerializer(typeof(SaveGame))` (and `Options`/`StartupPreferences`, `GameLocation`, `Farmer`) and run a serialize/deserialize round-trip of a small save-like graph with the real runtime BCL; watch for `PlatformNotSupportedException`/CodeDom failures.
2. If Mono emits IL or fails under no-JIT: pre-generate serializers (Mono `sgen` / `XmlSerializers.dll` pregen mode) or replace save serialization with a custom managed serializer; keep all serialized types/private fields/properties in metadata (no trimming) because even reflection mode needs them.
3. The startup path is affected (`Options..ctor` + `InitializeSerializers` thread during `Game1.Initialize`), not only save/load, so this must be validated before first boot completes.

---

## 5. Remaining blockers and next steps

From the v1 report (§6) and `smapi-aot.md`, still outside this patcher:

1. **MonoGame 3.8.0 DesktopGL dynamic native binding (G12):** `MonoGame.Framework.Utilities.FuncLoader` loads `SDL2.dll`/`libSDL2-2.0.so.0` and resolves SDL/OpenAL through `Marshal.GetDelegateForFunctionPointer<T>` (15 hits). Separate assembly; needs DesktopVK/static-binding build. Not addressed by GamePatcher v2.
2. **Dead native references / linker (G13):** `Stardew Valley.dll` still has 6 P/Invokes (`KeyboardInput` → `Imm32.dll` ×2, `user32.dll` ×2; `WindowsSdlClipboard` → `SDL2.dll` ×2) and references to `Steamworks.NET`, `GalaxyCSharp`, `SkiaSharp`, `TextCopy`, `System.Reflection.Emit*`; `Newtonsoft.Json.dll` still references `System.Linq.Expressions` and dead `ExpressionReflectionDelegateFactory`/`DynamicReflectionDelegateFactory`. None of the disabled paths execute on single-player startup after these passes, but an AOT/static linker may reject or require stubs for the remaining P/Invokes/Unresolved imports. Next step: generate metadata-compatible no-op stub assemblies (G13) or strip dead types/methods (G14) once the toolchain confirms what is required.
3. **SMAPI core (blockers #4, #5, #10):** `InterfaceProxyFactory`/Pintail dynamic assembly, `MiniMonoModHotfix`/Harmony, `AssemblyLoader.Load`/`UnsafeLoadFrom`, `GetApi<T>` proxies, `BaseContentManager.RawLoad` (`MakeGenericMethod` + `MethodHandle.GetFunctionPointer` + function-pointer delegate), `GameContentManager.ApplyEditors` (`MakeGenericMethod`), `ModContentManager` SkiaSharp PNG decode. These are SMAPI source refactors for `SMAPI_NO_JIT`, not game IL.
4. **Save `XmlSerializer` under mono-nx BCL:** see §4.1 — runtime probe required; pre-generated serializers or custom serializer if Mono's implementation generates IL/CodeDom.
5. **AOT generic instantiations / reflection metadata:** `Netcode.NetRefTypes.ReadType` (`MakeGenericType`), `NetRefBase.createType` (`Activator.CreateInstance(Type)`), `NetRefTypes.GetType` (`AppDomain.GetAssemblies` + `Type.GetType`), `Type.GetType` data-driven creation sites, `Delegate.CreateDelegate` static registries, and generic `Activator.CreateInstance<T>` in Netcode need preserved metadata and AOT-compiled generic instantiations (especially value-type generic arguments). Verify with the mono-nx AOT compiler; precompile known NetField instantiations or add dummy generic roots; reject unknown runtime/mod types.
6. **SMAPI's bundled Newtonsoft.Json binary in the build pipeline:** game dir 1.6.15 has no `Newtonsoft.Json.dll`; the pipeline must copy SMAPI's `Newtonsoft.Json.dll` 13.0.4 (net6.0) into the input directory to have `ApplyAssemblies` patch it together with `Stardew Valley.dll`, or run `GamePatcher.Apply` on it separately and place both outputs in the AOT image. Both net6.0 and netstandard2.0 shapes are supported.
7. **Environment paths:** `Program.GetAppDataFolder`/`GetLocalAppDataFolder` and SMAPI paths still rely on `Environment.GetFolderPath`; set `HOME`/`XDG_*` in the launcher or add a future path pass.
8. **Runtime verification on hardware/mono-nx:** boot patched `Stardew Valley.dll` (+ patched `Newtonsoft.Json.dll` if SMAPI is used) to the title screen, create/load/save a single-player game, exit, and confirm no JIT/interpreter/unresolved-P/Invoke/linker paths are hit (the `smapi-aot.md` §7 checklist). Desktop-side proof so far: IL verification of every body (0 findings), re-read body-hash verification, decompilation/IL re-reads, fixture behaviour execution, real Newtonsoft round-trip.

### Pass caveats added in v2

* **`disable-lz4-compression`:** all net compression becomes pass-through (`NullNetCompression` semantics: `CompressAbove`/`DecompressBytes` return input; `TryDecompressStream` returns false/null). Single-player is unaffected; multiplayer/Lidgren/Steam/Galaxy socket compression is unavailable (multiplayer is already out of scope with `stub-sdk`). `LWJGL.LZ4` public wrappers remain and return 0 from managed stubs; `LZ4NetCompression.DecompressImpl` remains private/unreachable. `liblwjgl_lz4` P/Invoke import and module reference are removed, so the native DLL is not required.
* **`disable-newtonsoft-dynamic-delegates`:** JSON serialization uses reflection (`MethodBase.Invoke`, `FieldInfo`/`PropertyInfo` get/set) instead of compiled expression/dynamic delegates — slower, no dynamic code generation. Both 13.0.4 builds are supported; any other Newtonsoft version with a different getter/provider shape is reported `Unsupported` (nothing changed) rather than guessed. `ExpressionValueProvider`/`DynamicValueProvider`/factories remain in metadata as dead code.
* **`disable-deepcloner`:** remains single-player oriented: `DeepClone` no longer copies static default objects; if any future game build calls `DeepClone` elsewhere, the pass now nops every game-code call site (returns the original value) rather than only `SetInstanceDefaults`. On 1.6.15.24356 there is still only the one `SetInstanceDefaults` call site.
* **Multi-assembly:** a companion target that is absent is reported as `Skipped` (exit 0); a companion file whose metadata name does not match its target slot is an error (`Unsupported` passes + per-assembly error, exit 1). `apply` with a `--pass` subset only copies/patches the target assemblies required by those passes; other assemblies in `--game-dir` (including the main DLL when only a Newtonsoft pass is selected) are not copied to `--output-dir`.
