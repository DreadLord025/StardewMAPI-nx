# Offline game IL patcher (`StardewMAPI.Nx.GamePatcher`)

Status: **Implemented and verified against the real desktop `Stardew Valley.dll` 1.6.15.24356** — all 8 passes report available on scan, apply into a temporary output directory, and the patched assembly re-reads with Cecil, passes post-write IL verification and is idempotent/deterministic. The patched assembly has **not** yet been run under mono-nx/Switch AOT; each pass's runtime behaviour is proven by executing patched methods of a synthetic fixture via reflection (55 test cases pass). (2026-12-19)

Related research: `docs/research/smapi-aot.md` (§1 blockers 1, 2, 7, 8; §3.1; §5.4 G1–G14) and `docs/research/switch-assets-input.md` (§4.1–4.3 controller glyph bands).

---

> **Update (2026-12-22, `work/switch-glyphs`):** pass 7 `switch-controller-glyphs` was extended after
> `docs/research/switch-glyphs-overlay.md`: `controllerMapSourceRect` now uses 66 instructions (+576 band shift
> plus A/B glyph x-remap 569↔541 / 570↔542 for y=260, 26/28 px rects), and `TooManyFarmsMenu.draw`'s direct
> `Game1.controllerMaps` rect `(542,260,26,26)` is redirected to `(570,836,26,26)`. Real-DLL apply:
> `Stardew Valley.dll` 6,268,416 → 5,394,432 B, SHA-256 `6b6c6345…a8e6`, 2 changes, verified; tests: 182.
> The historical text below describes the original 12-instruction implementation and its direct-read caveat.

## 1. What was built

| Path | Purpose |
|---|---|
| `src/StardewMAPI.Nx.GamePatcher/StardewMAPI.Nx.GamePatcher.csproj` | `net11.0` library, `Mono.Cecil` 0.11.6, nullable, `TreatWarningsAsErrors`; excludes `Cli\**`. |
| `src/StardewMAPI.Nx.GamePatcher/GamePatcher.cs` | `Scan(assemblyPath)` and `Apply(inputAssembly, outputDirectory, options)`; copies to temp file in the output dir, Cecil re-read + IL verification, then atomic `File.Move(..., overwrite: true)`; never writes to the input directory. |
| `src/StardewMAPI.Nx.GamePatcher/GamePatchCatalog.cs`, `GamePatchStatus.cs`, `GamePatchRisk.cs`, `GamePatcherJson.cs`, `Models\*.cs` | `GamePatchDefinition`, `GamePatchResult`, `GamePatchChange`, `GamePatchReport`, `GameAssemblyInfo`, `GamePatchOutput`, `GamePatcherApplyOptions`; camelCase indented JSON with string enums (like Patcher's `Json\PatcherJson.cs`). |
| `src/StardewMAPI.Nx.GamePatcher/Patching/` | `IGamePatchPass`, `GamePatchExecution` (per-pass edit recorder), `MethodEditor`, `AssemblyReader` (in-memory read, resolver = input dir + app dir), `IlFormatting`, `InstructionDiff` (Levenshtein distance of instruction text), `IlVerifier` (branch targets, exception-handler bounds, local/argument indices, evaluation-stack simulation across the CFG). |
| `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/` | The 8 built-in passes, one file each. |
| `src/StardewMAPI.Nx.GamePatcher/Cli/` | `StardewMAPI.Nx.GamePatcher.Cli` (`list`, `scan`, `apply`); `CliApplication.Execute(args, stdout, stderr)` is directly testable. |
| `tests/StardewMAPI.Nx.GamePatcher.Tests/` | xUnit 2.9.3 / xunit.runner.visualstudio 3.1.5 / Microsoft.NET.Test.Sdk 18.13.0; `Fixtures/FixtureGame/` is the synthetic game assembly (compiled by the test build); `PatchedAssembly` loads patched copies in a collectible `AssemblyLoadContext` and invokes methods by reflection. |
| `docs/research/game-patcher.md` | This document. |

No `.sln`, README or other project was modified.

### API summary

```csharp
GamePatchReport scan  = GamePatcher.Scan(assemblyPath);                 // read-only, never writes; Available/Skipped/Unsupported per pass
GamePatchReport apply = GamePatcher.Apply(inputDll, outputDir, new GamePatcherApplyOptions { PassIds = ["stub-sdk"] });
// PassIds null/empty => all passes in catalog order; unknown ids => Errors, no output written.
// apply.Output != null only when Errors is empty; Output.Verified == true after re-read verification.
```

`IGamePatchPass.Execute(GamePatchExecution)` returns `Skipped` when the target is absent/already patched and `Unsupported` when the target shape is not recognized; passes validate before committing any edit (`GamePatchExecution` enforces that `Skipped`/`Unsupported` carry no changes and `Applied` carries at least one). `Scan` runs the same passes on an in-memory copy and maps `Applied` → `Available`, so scan results match apply exactly.

### CLI

```
StardewMAPI.Nx.GamePatcher.Cli list
StardewMAPI.Nx.GamePatcher.Cli scan <gameDir|assembly.dll> [--json <out.json>]
StardewMAPI.Nx.GamePatcher.Cli apply --game-dir <dir|dll> --output-dir <dir> [--pass <id>...] [--json <report.json>]
```

* `scan` without `--json` prints the JSON report to stdout; with `--json` it writes the file and prints a human summary + per-pass changes.
* `apply` writes the report to `<output-dir>/game-patch-report.json` by default; `--pass` accepts one or more ids (separate values after `--pass`, a repeated `--pass`, or `--pass=id`). Unknown pass ids and I/O errors are reported and exit 1.
* The CLI refuses to write the report inside the game/input directory (for example when `--output-dir` equals `--game-dir`).
* Exit codes: `0` success (including skipped/unsupported passes), `1` I/O/validation/apply error, `2` usage error.

---

## 2. Real target map — `Stardew Valley.dll` 1.6.15.24356

Assembly identity: `Stardew Valley` 1.6.15.24356, file version 1.6.15.24356, `.NETCoreApp,Version=v6.0`, MVID `aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf`, size 6,268,416 bytes, SHA-256 `7f1e5b8e58d2758b78570ba771bbeb03d33522f62188bf6c32edf0cf626deaee`.

Located with `ilspycmd -il` / `ilspycmd -t` on the installed game (read-only; IL dump kept outside the repo in `%TEMP%`). Metadata tokens below are the **input** assembly's method tokens (Cecil reassigns tokens when writing the output; `GamePatchChange.MetadataToken` records the input token).

| # | Pass id | Target in 1.6.15.24356 (input token) | IL found in the input | Edit applied |
|---|---|---|---|---|
| 1 | `disable-local-multiplayer-init` | `StardewValley.LocalMultiplayer::Initialize()` (`0x06000dc0`); call site in `StardewValley.GameRunner::.ctor()` (`0x06000ddb`); `StardewValley.GameRunner::AddGameInstance(PlayerIndex)` (`0x06000de7`) | `Initialize`: `call GetStaticFieldsAndDefaults; call GenerateDynamicMethodsForStatics; ret` (3 instr). Ctor: `IL_00bc call LocalMultiplayer::Initialize()`. `AddGameInstance` (86 instr): `IL_008f ldloc.1; ldsfld StaticVarHolderType; call Activator::CreateInstance(Type); stfld staticVarHolder; ldloc.1; call SetInstanceDefaults; ldloc.1; ldc.i4.0; call LoadInstance` | `Initialize` → `ret`. Ctor: the `call Initialize` → `nop`. `AddGameInstance`: `ldsfld StaticVarHolderType` → `ldnull`; `call Activator::CreateInstance` → `nop` (leaves `staticVarHolder = null`); `call SetInstanceDefaults` → `pop` (pops its `ldloc.1` argument to keep the stack balanced). `SetInstanceDefaults` and `SaveInstance` are untouched; in single-player `SaveInstance(force:false)`/`LoadInstance` return early because `IsLocalMultiplayer()` is false (`gameInstances.Count == 1`). |
| 2 | `disable-deepcloner` | `StardewValley.GameRunner::SetInstanceDefaults(InstanceGame)` (`0x06000dee`) | 32 instr; `IL_0017 call !!0 Force.DeepCloner.DeepClonerExtensions::DeepClone<object>(!!0)` inside the defaults loop, then `SaveInstance(instance)` | `call DeepClone<object>` → `nop` (the value already on the stack is stored back and assigned to the static field). Loop, branches and `SaveInstance` are preserved; no `LambdaExpression.Compile` path is reached. |
| 3 | `disable-keyboard-dispatcher` | `StardewValley.KeyboardInput::Initialize(GameWindow)` (`0x06000d73`) | 25 instr: `initialized` guard/throw, `ldftn HookProc`, `newobj WndProc`, `callvirt GameWindow::get_Handle`, `call Marshal.GetFunctionPointerForDelegate<WndProc>`, `call SetWindowLong` (P/Invoke `user32.dll`), `call ImmGetContext` (P/Invoke `Imm32.dll`), `initialized = true` | Whole body → `ret`. `KeyboardDispatcher` construction remains harmless (`initialized` stays false; only `add_CharEntered`/`add_KeyDown` event wiring remains). |
| 4 | `disable-process-kill` | `StardewValley.GameRunner::'<.ctor>b__11_1'(object, EventArgs)` (`0x06000df2`), found by pattern (any `GameRunner` method calling `Process.GetCurrentProcess().Kill()`) | 16 instr: creates display class, calls `ExecuteForInstances(...)`, then `IL_0026 call Process.GetCurrentProcess(); IL_002b callvirt Process.Kill(); ret` | Both `call GetCurrentProcess` and `callvirt Kill` → `nop`. `ExecuteForInstances(...)` and `ret` remain. |
| 5 | `stub-sdk` | `StardewValley.Program::get_sdk()` (`0x06001404`) | 10 instr: `if (_sdk == null) { _sdk = new SteamHelper(); if (_sdk == null) _sdk = new NullSDKHelper(); } return _sdk;` | `newobj StardewValley.SDKs.Steam.SteamHelper::.ctor()` → `newobj StardewValley.SDKs.NullSDKHelper::.ctor()` (the game's own built-in null helper; `NullSDKHelper` implements the `SDKHelper` interface and derives from `System.Object`). The second `newobj NullSDKHelper` (fallback) is unchanged. |
| 6 | `disable-clipboard` | `StardewValley.DesktopClipboard::GetText(ref string)` (`0x060006b8`); `SetText(string)` (`0x060006b9`) | `GetText` 33 instr: `SdlClipboard.GetText()`, fallback `TextCopy.ClipboardService.GetText()`; `SetText` 28 instr: `SdlClipboard.SetText()`, fallback `TextCopy.ClipboardService.SetText()` | `GetText` → `ldarg.0; ldnull; stind.ref; ldc.i4.0; ret` (`output = null; return false`). `SetText` → `ldc.i4.0; ret` (`return false`). |
| 7 | `switch-controller-glyphs` | `StardewValley.Utility::controllerMapSourceRect(Rectangle)` (`0x060015db`) | 2 instr: `ldarg.0; ret` — the PC game only draws band 0 of the 841×1152 `LooseSprites/ControllerMaps` sheet | Body → `ldarg.0; ldfld Rectangle::X; ldarg.0; ldfld Rectangle::Y; ldc.i4 576; add; ldarg.0; ldfld Rectangle::Width; ldarg.0; ldfld Rectangle::Height; newobj Rectangle::.ctor(int,int,int,int); ret` (12 instr). `Microsoft.Xna.Framework.Rectangle` is resolved from the input directory (`MonoGame.Framework.dll`) and checked for int32 `X/Y/Width/Height` fields and a 4-int constructor. |
| 8 | `noop-screenshot` | `StardewValley.Game1::takeMapScreenshot(Nullable<float>, string, Action)` (`0x06000c59`, 70 instr) and `takeMapScreenshot(GameLocation, float, string, Action)` (`0x06000c5a`, 417 instr) | Public overload checks `currentLocation`, calls the private overload; private overload uses `SKSurface.Create`, `new SKBitmap`, `GetPixels`, `SKCanvas.DrawBitmap`, `Snapshot`, `SKImage.Encode`, `SKData.SaveTo` | Both instance `string`-returning overloads → `ldnull; ret`. Callers already handle null (`brfalse` before using the returned path: options page screenshot callbacks and the screenshot command). |

Additional IL facts verified in this version: `LocalMultiplayer::Initialize` has exactly one call site (`GameRunner..ctor`); `Force.DeepCloner.DeepClonerExtensions::DeepClone` has exactly one call site outside `Force.DeepCloner` itself (`GameRunner.SetInstanceDefaults`); `KeyboardInput::Initialize` has exactly one call site (`KeyboardDispatcher..ctor`, conditional on OS platform); `Process.GetCurrentProcess`/`Process.Kill` appears only in the `GameRunner` exit lambda; `newobj SteamHelper::.ctor` appears only in `Program.get_sdk`; `SdlClipboard`/`TextCopy.ClipboardService` calls appear only in `DesktopClipboard.GetText/SetText`.

---

## 3. Results on the real assembly

`GamePatcher.Scan` on the game directory (read-only) and `GamePatcher.Apply` into a temporary output directory:

| Pass | Scan on real DLL | Apply on real DLL | Changed methods (instructions before → after, edit distance) |
|---|---|---|---|
| `disable-local-multiplayer-init` | Available | **Applied** | `LocalMultiplayer.Initialize` 3 → 1 (2); `GameRunner..ctor` 74 → 74 (1); `GameRunner.AddGameInstance` 86 → 86 (3) |
| `disable-deepcloner` | Available | **Applied** | `GameRunner.SetInstanceDefaults` 32 → 32 (1) |
| `disable-keyboard-dispatcher` | Available | **Applied** | `KeyboardInput.Initialize` 25 → 1 (24) |
| `disable-process-kill` | Available | **Applied** | `GameRunner.<.ctor>b__11_1` 16 → 16 (2) |
| `stub-sdk` | Available | **Applied** | `Program.get_sdk` 10 → 10 (1) |
| `disable-clipboard` | Available | **Applied** | `DesktopClipboard.GetText` 33 → 5 (29); `DesktopClipboard.SetText` 28 → 2 (27) |
| `switch-controller-glyphs` | Available | **Applied** | `Utility.controllerMapSourceRect` 2 → 12 (10) |
| `noop-screenshot` | Available | **Applied** | `Game1.takeMapScreenshot` (3-arg) 70 → 2 (68); `Game1.takeMapScreenshot` (4-arg) 417 → 2 (415) |

Summary: **8 available / 8 applied, 0 skipped, 0 unsupported**; scan and apply reports contain no warnings or errors.

---

## 4. Verification commands and outputs

All commands were run from `C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx` with the Release build. The game directory was only read: its `Stardew Valley.dll` SHA-256 was identical before and after every run (`7f1e5b8e…deaee`). Output directories were under `%TEMP%\opencode\gp\…` (not in the repo).

### 4.1 Build and tests

```
dotnet build src\StardewMAPI.Nx.GamePatcher\StardewMAPI.Nx.GamePatcher.csproj -c Release --nologo
    Сборка успешно завершена.  Предупреждений: 0  Ошибок: 0
dotnet build src\StardewMAPI.Nx.GamePatcher\Cli\StardewMAPI.Nx.GamePatcher.Cli.csproj -c Release --nologo
    Сборка успешно завершена.  Предупреждений: 0  Ошибок: 0
dotnet test tests\StardewMAPI.Nx.GamePatcher.Tests -c Release --nologo
    Пройден!   : не пройдено     0, пройдено    55, пропущено     0, всего    55, длительность 907 ms.
```

Test coverage (44 methods / 55 cases, all xUnit):
* Catalog order/definitions; JSON round-trip of scan and apply reports; JSON file write is UTF-8 without BOM.
* Scan: all 8 passes available on the fixture with recorded changes; all 8 skipped on an assembly without game types; missing file and non-assembly file report errors without throwing; input hash unchanged.
* Apply: all passes → verified output, input untouched, output dir contains only the final DLL; selected pass edits only its method; unknown pass id rejected with no output; output directory equal to input directory rejected; missing/corrupt input leaves an existing output sentinel untouched and leaves no temp files; overwrite on success; deterministic output across two runs; second apply skips all passes (`already patched`) and copies bit-identically; missing/removed target → `Skipped` + bit-identical copy; unexpected keyboard signature and unexpected `controllerMapSourceRect` body → `Unsupported` + no edits; empty pass list = all; request order normalized to catalog order.
* Behaviour executed via reflection on patched fixtures in a collectible `AssemblyLoadContext`: `GameRunner` ctor no longer calls `LocalMultiplayer.Initialize`, `AddGameInstance` succeeds with `staticVarHolder == null`; `SetInstanceDefaults` assigns `FixtureStatics.DefaultObject` by reference with `DeepCloneCalls == 0` (unpatched fixture calls the cloner once and gets a copy); `KeyboardInput.Initialize` is a no-op (unpatched increments its counter and sets `Initialized`; a partial apply leaves it working); `ExitHandler` no longer calls `Process.Kill` (unpatched calls the fixture's safe stand-in `System.Diagnostics.Process.Kill` once); `Program.get_sdk` returns a cached `NullSDKHelper` with `SteamHelper` ctor calls 0 (unpatched returns `SteamHelper`); `DesktopClipboard.GetText/SetText` return false/null with zero `SdlClipboard`/`TextCopy` calls; `controllerMapSourceRect` maps `(10,20,32,48) → (10,596,32,48)` and `(513,260,28,28) → (513,836,28,28)`; both `takeMapScreenshot` overloads return null with zero calls to the fixture body.
* CLI: `list`; `scan` JSON to stdout; `scan <dir>` resolving `Stardew Valley.dll` and writing `--json`; missing assembly/directory → exit 1; `apply` end-to-end with default report `<output>/game-patch-report.json`; pass selection with custom `--json` path; `--name=value` syntax; unknown pass → exit 1; `--output-dir == --game-dir` refused and nothing written into the game directory; `--help`; 11 usage-error cases → exit 2.

### 4.2 Scan of the real game

```
dotnet src\StardewMAPI.Nx.GamePatcher\Cli\bin\Release\net11.0\StardewMAPI.Nx.GamePatcher.Cli.dll scan "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" --json %TEMP%\...\scan.json
```
```
Scan: Stardew Valley 1.6.15.24356, file 1.6.15.24356 (MVID aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf)
Input: C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Stardew Valley.dll
Input SHA-256: 7f1e5b8e58d2758b78570ba771bbeb03d33522f62188bf6c32edf0cf626deaee
Passes: 8 available, 0 skipped, 0 unsupported
  [Available] disable-local-multiplayer-init ... (3 changes: Initialize 3->1, .ctor 74->74, AddGameInstance 86->86)
  [Available] disable-deepcloner ... (SetInstanceDefaults 32->32)
  [Available] disable-keyboard-dispatcher ... (Initialize 25->1)
  [Available] disable-process-kill ... (<.ctor>b__11_1 16->16)
  [Available] stub-sdk ... (get_sdk 10->10)
  [Available] disable-clipboard ... (GetText 33->5, SetText 28->2)
  [Available] switch-controller-glyphs ... (controllerMapSourceRect 2->12)
  [Available] noop-screenshot ... (takeMapScreenshot 70->2, 417->2)
scanExit=0
```

### 4.3 Apply of the real game into a temporary directory

```
dotnet ...\StardewMAPI.Nx.GamePatcher.Cli.dll apply --game-dir "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" --output-dir %TEMP%\...\patched-final --json %TEMP%\...\apply-final.json
```
```
Apply: Stardew Valley 1.6.15.24356, file 1.6.15.24356 (MVID aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf)
Passes: 8 applied, 0 skipped, 0 unsupported
Output SHA-256: 3c1bfebd55991186efd4c7afecf9498e8cbe953da5617b89d68563d2f7873637 (5391360 bytes, MVID aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf, verified=True)
inputShaBefore=7F1E5B8E58D2758B78570BA771BBEB03D33522F62188BF6C32EDF0CF626DEAEE
inputShaAfter =7F1E5B8E58D2758B78570BA771BBEB03D33522F62188BF6C32EDF0CF626DEAEE   (unchanged=True)
```
Output directory contains only `Stardew Valley.dll` (no temp files).

### 4.4 Re-read, IL verification and decompilation checks

* **Post-write verification (built into `Apply`):** the temp file is re-read with Cecil; every changed method is located by `Type::Method(ParameterTypes)`, re-run through `IlVerifier`, and its canonical body SHA-256 is compared with the `AfterHash` recorded at edit time. All 12 changed methods matched (`verified=True`).
* **Whole-assembly IL verifier sweep** on input vs output: `0/17741` method bodies with findings on the original and `0/17741` on the patched output (instruction count total 1,058,804 → 1,058,251; the difference of −553 equals the sum of the recorded method edits: −2 −24 +10 −28 −26 −68 −415).
* **Structure preserved:** types 1887 → 1887, methods 18367 → 18367, bodies 17741 → 17741, fields 12801 → 12801, assembly custom attributes 13 → 13; `.rsrc` section intact (8240 bytes); MVID unchanged (`aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf`). Output is 5,391,360 bytes vs input 6,268,416: Cecil re-encodes method bodies/metadata more compactly (the original has fat/tiny header and alignment overhead); no method bodies are lost (instruction delta matches edits exactly).
* **`ilspycmd` on the patched DLL** decompiles cleanly (e.g. `GameRunner`, `Program`, `KeyboardInput`, `DesktopClipboard`); excerpts:
  * `GameRunner..ctor` – no `LocalMultiplayer.Initialize()` call; `Exiting +=` lambda contains only `ExecuteForInstances(...)` (no `Process.Kill`).
  * `GameRunner.AddGameInstance` – `game3.staticVarHolder = null;` and no `SetInstanceDefaults(game3)` call.
  * `GameRunner.SetInstanceDefaults` – `object obj = LocalMultiplayer.staticDefaults[i]; obj = ((obj != null) ? obj : null); LocalMultiplayer.staticFields[i].SetValue(null, obj);`.
  * `KeyboardInput.Initialize(GameWindow window) { }`.
  * `Program.get_sdk`: `_sdk = new NullSDKHelper();` in both construction sites (no `SteamHelper`).
  * `DesktopClipboard.GetText`: `output = null; return false;`; `SetText`: `return false;`.
  * `Utility.controllerMapSourceRect`: IL `ldarg.0; ldfld Rectangle::X; ldarg.0; ldfld Rectangle::Y; ldc.i4 576; add; ldarg.0; ldfld Rectangle::Width; ldarg.0; ldfld Rectangle::Height; newobj Rectangle::.ctor(int,int,int,int); ret`.
  * `Game1.takeMapScreenshot` both overloads: IL `ldnull; ret`.

### 4.5 Idempotency and determinism

* **Re-apply the patched output** (`apply --game-dir <temp>\patched-final\Stardew Valley.dll --output-dir <temp>\patched2`): `Passes: 0 applied, 8 skipped, 0 unsupported`, exit 0; every reason says already patched / no target call found; output SHA-256 `3c1bfebd…3637` equals input SHA-256 (bit-identical copy).
* **Scan the patched output** in the temp directory (no `MonoGame.Framework.dll` beside it): `Passes: 0 available, 8 skipped, 0 unsupported`, exit 0. (Pass 7 checks the already-patched body before resolving `Microsoft.Xna.Framework.Rectangle`, so it works outside the game directory.)
* **Determinism:** a second apply of the untouched game DLL into a different output directory produced the same output SHA-256 `3c1bfebd55991186efd4c7afecf9498e8cbe953da5617b89d68563d2f7873637` and size 5,391,360 bytes; repeated after rebuild, identical again.

---

## 5. Rewrite and safety notes

* **Input never modified.** Input is read with `File.ReadAllBytes` + in-memory Cecil; output is written to `.<name>.<guid>.tmp` inside the output dir, verified, then `File.Move(temp, final, overwrite: true)` (same-volume atomic replace on Windows). Failures delete the temp file and leave any existing output file untouched. `Apply` rejects `outputDir == input directory`.
* **No partial passes.** Each pass validates all targets and shapes before its first `CommitEdit`. `GamePatchExecution` throws if a pass reports `Skipped`/`Unsupported` after edits or `Applied` without edits, or if IL verification fails after an edit; `GamePatcher.Apply` turns any such exception into an error report and writes no output.
* **Stack-correct edits.** `call SetInstanceDefaults(game3)` (void, 1 argument) is replaced with `pop`, not `nop`: the `ldloc.1` argument that was already emitted stays balanced. This was caught by `IlVerifier` during real-assembly testing, as were the other in-place edits (`nop` for stack-neutral calls, `ldnull`+`nop` for `ldsfld Type; call CreateInstance(Type)` → one object reference).
* **Cecil metadata tokens change.** Cecil rebuilds metadata tables when writing, so method tokens in the output differ from the input (e.g. input `0x06000dc0` is not `LocalMultiplayer.Initialize` in the output). `GamePatchChange.MetadataToken` records the input token; output verification looks methods up by `Type::Method(ParameterTypes)`.
* **No PDB written** (`WriterParameters.WriteSymbols = false`); `AssemblyReader` reads with symbols disabled.
* **MVID preserved** (Cecil keeps the module MVID; helpful for identity and determinism).

---

## 6. Limitations and next steps

### Game-pass caveats

* **Single-player only.** `disable-local-multiplayer-init` leaves `LocalMultiplayer.StaticVarHolderType`, `StaticSetDefault`, `StaticSave`, `StaticLoad` and the static-field lists null/empty. Split-screen cannot work; any path that calls `SaveInstance(..., force: true)`/`LoadInstance(..., force: true)` with more than one instance, or `LocalMultiplayer.Initialize()` expecting populated statics, is unsupported. `GameRunner.SaveInstance`/`LoadInstance` still return early in single-player because `IsLocalMultiplayer()` is false.
* **`stub-sdk`:** `NullSDKHelper.Networking` is null; Steam/Galaxy features, achievements and multiplayer UI must be disabled or avoided. `SteamHelper` and the SDK networking types remain in metadata and are still referenced by unreachable SDK code paths.
* **`disable-clipboard`:** copy/paste (chat, invite code, text boxes) does nothing; `GetText` returns false with `output = null`, `SetText` returns false. `DesktopClipboard` helper methods and the `SdlClipboard` (SDL2.dll P/Invokes) / `TextCopy` references remain in the assembly metadata even though the patched entry points no longer call them.
* **`disable-process-kill`:** the exit handler returns after `ExecuteForInstances(...)`; `Program.Main` relies on MonoGame's `Game.Run()` returning and then the host/launcher performing final teardown. The pattern search is limited to `StardewValley.GameRunner` methods; no other `Process.Kill` call was found in the assembly.
* **`switch-controller-glyphs`:** only callers that draw through `Utility.controllerMapSourceRect` switch to the Switch band. Any direct read of `Game1.controllerMaps` (notably the six-glyph row at `(513, 260)` inside the emote / local-co-op join menus mentioned in `switch-assets-input.md` §4.3) would still read band 0 and must be verified in-game or handled with the asset-overlay Route A. Localized `ControllerMaps*.xnb` sheets are assumed to share the 841×1152 four-band layout; the Switch band order is Y, B, A, X, −, + and the runtime input mapping must match those labels.
* **`noop-screenshot`:** map screenshots return null (menu/option screenshot actions do nothing). SkiaSharp assembly references remain in metadata for other dead code; the game's only SkiaSharp-using method is disabled.
* **Already-applied detection is shape-based.** A future game build with different but valid code around these methods reports `Unsupported` rather than guessing. All targets were confirmed present and matching in 1.6.15.24356.

### AOT blockers still outside this patcher (from `docs/research/smapi-aot.md`)

This tool covers the **vanilla game IL passes G1–G7 and G9** (plus G6/G9 variants: screenshot and clipboard) only. Remaining work before a Switch/mono-nx boot:

1. **`Program..cctor` LZ4** (G8): `defaultCompression = new LZ4NetCompression()` → `NullNetCompression` (or managed LZ4) so `LWJGL.LZ4`/`liblwjgl_lz4` is not reached.
2. **Dead native references / linker**: `Steamworks.NET`, `GalaxyCSharp`, `SkiaSharp`, `TextCopy` and the `SDL2.dll` P/Invokes in `SdlClipboard`/`WindowsSdlClipboard` are still referenced by the patched assembly; strip or replace with metadata-only no-op stubs for AOT/static linking (G13).
3. **Newtonsoft.Json** (blocker #6): patch `JsonTypeReflector.get_ReflectionDelegateFactory` → `LateBoundReflectionDelegateFactory.Instance` in `Newtonsoft.Json.dll` (separate assembly; not handled here).
4. **Save `XmlSerializer`** (blocker #7): ensure reflection-only serialization or pre-generated serializers under mono-nx; not handled here.
5. **MonoGame 3.8.0 DesktopGL** (blocker #3): `FuncLoader`/`GetDelegateForFunctionPointer` dynamic SDL/OpenAL binding must be replaced by the static DesktopVK/static-bound build; separate assembly, not handled here.
6. **SMAPI** (blockers #4, #5, #10): `InterfaceProxyFactory`, `AssemblyLoader`, `MiniMonoModHotfix`, `GetApi<T>` proxies are not addressed by this game patcher.
7. **`MakeGenericMethod`/`MakeGenericType` sites** (`BaseContentManager.RawLoad`, `GameContentManager.ApplyEditors`, `StaticDelegateBuilder`, `Netcode.NetRefTypes.ReadType`, `NetRefBase.createType`) remain; they need the SMAPI refactors in `smapi-aot.md` §2.3 / §5.
8. **Environment paths**: `Program.GetAppDataFolder`/`GetLocalAppDataFolder` still use `Environment.GetFolderPath`; set `HOME`/`XDG_*` to writable SD paths in the launcher or add a path patch.
9. **Runtime verification on hardware/mono-nx**: boot the patched DLL to the title screen, create/load/save a single-player game, exit, and confirm no JIT/interpreter/unresolved-P/Invoke paths are hit (the `smapi-aot.md` §7 checklist). Until then, the desktop-side proof is IL verification, output re-read, decompilation, and fixture execution.

### Possible follow-ups for this tool

* Add passes for `Program..cctor` (`LZ4NetCompression` → `NullNetCompression`) and stale reference pruning (G8/G13) once the AOT toolchain confirms which references must disappear.
* Optional `--allow-partial`/pass dependency metadata if passes ever become order- or dependency-sensitive (currently every pass is independent and idempotent).
* Add a real-process CLI smoke test and a CI job that runs `scan` against a game install when available (not present in this repo's test environment).
