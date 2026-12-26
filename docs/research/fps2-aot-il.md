# FPS2 AOT IL failures after offline transpilers (bp41) - root cause and fix

## Symptom (bp41 hardware run)

Loading an older save triggered an event cutscene and crashed with repeated:

```text
[ERROR SMAPI] An error occurred in the game's draw loop: ExecutionEngineException:
Attempting to JIT compile method 'void StardewValley.NPC:draw (SpriteBatch, single)' ...
  at StardewValley.Character.draw(SpriteBatch b)
  at StardewValley.Event.draw(SpriteBatch b)
```

`work/build/aot/logs/Stardew_Valley.log` reported `Compiled: 46281/46304` with exactly two failures:

```text
Unable to compile method 'void StardewValley.NPC:draw (SpriteBatch,single)' due to:
  'Invalid IL code in StardewValley.NPC:draw ... IL_008c: mul ...'
Unable to compile method 'void StardewValley.TerrainFeatures.HoeDirt:dayUpdate ()' due to:
  'Invalid IL code in ... IL_00b1: brtrue IL_00d7 ...'
```

The same run also failed to compile the generated forwarders
`StardewMAPI.Nx.PatchForwarders:F_060005F9(bool)` and `F_06000456(bool)` in
`SpaceCore.log` / `aot-instances.log` with `Invalid IL code ... call 0x060005f9`.

Both game methods are targets of real SpaceCore transpilers applied by the offline Patcher:

| Plan entry | Patch | Target |
|---|---|---|
| 118 | `SpaceCore.Patches.AnimatedSpriteDrawExtrasPatch3:Transpiler` | `StardewValley.NPC::draw(SpriteBatch,System.Single)` |
| 140 | `SpaceCore.Patches.HoeDirtPatcher:Transpile_DayUpdate` | `StardewValley.TerrainFeatures.HoeDirt::dayUpdate()` |

## Root causes

1. **The importer only checked stack depth, not stack types.** `TranspilerIlImporter` ran the
   shared `CecilIl.IlVerifier`, which verifies branch targets, exception handlers and evaluation
   stack *depth*, but not operand types. Two transpiler outputs passed depth verification while
   emitting IL that Mono AOT rejects:

   - **NPC.draw**: `AnimatedSpriteDrawExtrasPatch3.Transpiler` inserts
     `ldloc V_7 (float32); mul` after `ldc.i4.4; mul` in width/height calculations, producing
     `int32 * float32` at `IL_008c` (`mul`), and the resulting `float32` values are passed to
     `Rectangle(int,int,int,int)` (arguments 2-4). Desktop Mono is lax about 32-bit stack types;
     Mono AOT's verifier rejects the method.
   - **HoeDirt.dayUpdate**: `HoeDirtPatcher.Transpile_DayUpdate` uses Harmony's
     `Transpilers.MethodReplacer` to replace the instance method `HoeDirt::destroyCrop(bool)`
     with SpaceCore's instance method `HoeDirtPatcher::DestroyCrop(bool)`. The emitted
     `call instance void HoeDirtPatcher::DestroyCrop(bool)` consumes the `HoeDirt` `this` value
     as a `HoeDirtPatcher` instance. Stack depth is consistent (2 pops, 0 pushes), but `this` has
     an incompatible type; desktop Mono tolerates it because `DestroyCrop` ignores `this`.

2. **Forwarders for non-public instance mod methods dropped `this`.** `PatchForwarders` generated
   static forwarders from `patchMethod.Parameters` only. For an instance method it emitted
   `static void F(bool)` whose body called `instance void DestroyCrop(bool)` without a `this`
   argument; `RedirectNonPublicModCalls` then replaced the instance call site with `call F(bool)`
   (leaving the original `HoeDirt` on the evaluation stack - which later showed up as the
   "orphan" `brtrue`/stack use) and did not rewrite `callvirt` to `call` for the static target.
   The generated forwarders themselves (`F_060005F9`, `F_06000456`) were invalid IL too.

## Fix

### 1. Type-aware verifier and targeted IL repair

- New `src/StardewMAPI.Nx.CecilIl/IlTypeVerifier.cs`: conservative evaluation-stack type dataflow
  over the control-flow graph (primitives, enums via their underlying integer type, object refs,
  value types, managed pointers, arguments/locals/fields/arrays, calls with argument and `this`
  compatibility, branches/comparisons, exception handler seeds, generic/array/subtype resolution
  with "unknown or unresolvable is compatible" leniency to avoid false positives). It returns
  structured `IlTypeIssue`s, including mixed int/float arithmetic (`CanRepairNumeric` with both
  operand kinds) and convertible mixed int/float call arguments (`CanRepairCallArgument` with the
  call's argument/parameter kinds).
- New `src/StardewMAPI.Nx.Patcher/Patching/TranspilerIlRepair.cs`:
  - mixed `int32/float32` or `int64/float64` binary arithmetic: inserts `conv.r4`/`conv.r8`
    (when the integer is below the float on the stack, spills the float to a temporary local,
    converts the integer, reloads the float);
  - call/newobj arguments where a float is passed to an int parameter (or vice versa): spills the
    higher arguments to typed temporary locals, converts each mismatched argument in place with
    `conv.i4`/`conv.i8`/`conv.i`/`conv.r4`/`conv.r8`, and reloads them;
  - redirects branch/switch/exception-handler references that pointed at the rewritten
    instruction to the first inserted instruction.
- `TranspilerIlImporter` runs the depth verifier first, then the type verifier, attempts the
  conversion repair when possible, and re-runs both verifiers. Any remaining type violation
  (such as HoeDirt's incompatible `this`) fails the import and restores the snapshot, so the
  transpiler chain is skipped in degraded mode (original valid method stays) with a clear warning.
  `TranspilerImportResult` / `TranspilerRunInfo` record `RepairedConversions`, shown in the
  entry reason.

Result on the real pack:
- `NPC.draw`: SpaceCore's `AnimatedSpriteDrawExtrasPatch3` is applied; 7 mixed-type conversions
  are inserted (arithmetic + Rectangle constructor arguments) and the method type-verifies.
- `HoeDirt.dayUpdate`: `HoeDirtPatcher` is rejected by type verification
  (`instance call ... has an incompatible 'this': expected SpaceCore.Patches.HoeDirtPatcher, got
  StardewValley.TerrainFeatures.HoeDirt`); the original `destroyCrop` call is kept.

### 2. Forwarder generation/cleanup

- `PatchForwarders.EnsureForwarder` now includes a `this` parameter (declaring type, byref for
  value types) for instance methods, emits `call`/`callvirt` for the instance target, and
  `IsForwarderFor` validates staticness, `this` parameter, parameter types and call kind.
- `RedirectNonPublicModCalls` rewrites a static-forwarder target with `call` (not `callvirt`) and
  leaves `ldftn` on instance methods alone (its signature is not that of the static forwarder).
- `PatchForwarders.SanitizeForwarders` runs when a mod assembly is loaded and removes stale or
  invalid generated forwarders left by earlier Patcher runs (for example `F_060005F9(bool)` on a
  reused `prepare/mods/SpaceCore.dll`), keeping valid forwarders; unmodified valid entries are
  reused.
- Resolver determinism: `HarmonyAwareAssemblyResolver` no longer searches the process-relative
  `.`/`bin` directories; `PatchApplier` adds target/mod directories before runtime/tool
  directories so a fixture stand-in next to the tool cannot shadow a real dependency.

### 3. Build-time guards

- Patcher CLI prints `warning: transpiler '<patch>' on '<target>' was skipped (original method
  kept): ...` for rejected transpilers and includes them in `report.warnings`; `stage_patch.sh`
  logs a summary warning when any transpiler warning was emitted.
- `stage_aot.sh` scans all `aot/logs/*.log` after compilation (including the dedup pool log) for
  `Unable to compile method|Invalid IL code` and writes `aot/logs/compile-failures.log`:
  - any `Invalid IL code` or game-method failure (`StardewValley.*` / `Stardew_Valley.log`) is
    fatal by default (`AOT_ALLOW_COMPILE_FAILURES=1` downgrades to a warning);
  - failures in other assemblies' own mod methods (for example the known `showFishInWater`
    `Method not found` copies present in bp41) are reported as a clear warning and do not fail the
    stage.

## Tests and evidence

- `TranspilerImporterTests`: int*float and float*int repair + reflection execution; 4 float->int
  call-argument repair + execution; incompatible `this` call rejected with body restored.
- `PatchForwarderTests`: instance forwarder has `this` + valid IL; stale instance forwarder
  replaced; `SanitizeForwarders` removes stale entries and keeps valid ones; `callvirt` instance
  call site becomes static `call` with a type-valid stack.
- `AotIlRealDllTests` (skips if desktop game / SpaceCore / SMAPI probe are unavailable): applies
  SpaceCore to a temp copy of the real game managed set and asserts:
  - NPC.draw transpiler applied with `RepairedConversions > 0`, `IlVerifier` and `IlTypeVerifier`
    empty, contains inserted `conv.r4`/`conv.i4` and still calls SpaceCore's getExtraValues;
  - HoeDirtPatcher unsupported with `failed type verification` / `incompatible 'this'`,
    dayUpdate passes both verifiers, keeps `destroyCrop`, contains no HoeDirtPatcher/forwarder
    call; report warning present;
  - all generated `StardewMAPI.Nx.PatchForwarders` methods pass both verifiers.

Local verification (2026-12-26):
- `dotnet build StardewMAPI-nx.sln -c Release`: 0 warnings, 0 errors.
- `dotnet test StardewMAPI-nx.sln -c Release --no-build`: 15/15 test assemblies green
  (1715 tests, incl. Patcher 75).
- Full-pack Patcher CLI on a copy of the prepared game managed set + 20 mod DLLs with
  `--transpilers`: before `Applied: 200, Transpilers applied: 17` with invalid IL in NPC.draw,
  HoeDirt.dayUpdate and forwarders; after `Applied: 199, Skipped: 6, Unsupported: 5, Transpilers:
  applied 16, skipped 1, unsupported 4` (HoeDirtPatcher now rejected by type verification; the
  only new warning besides the pre-existing DestroyableBushes/CraftingPage/AnswerDialogueAction
  failures is HoeDirt). Re-running on a fresh copy of `prepare/mods` rewrote SpaceCore.dll
  (513024 -> 511488 bytes), removing/replacing stale forwarders.
- GamePatcher CLI (default passes) on the same prepared game managed set followed by the Patcher
  CLI on the overlaid managed set: exit 0, same 199/16 counts.
- Quick `mono-aot-cross` (Docker toolchain image, `full,static,direct-icalls,direct-pinvoke,nodebug`)
  on the Patcher output `Stardew Valley.dll`: `Compiled: 48802/48829` (the 4 failures are only
  the intentionally unmounted `StardewMAPI.Nx.ModContent` assembly), **zero `Invalid IL code`
  lines**, and neither `NPC:draw` nor `HoeDirt:dayUpdate` appears in `Unable to compile method`
  (both are AOT-compiled). `mono-aot-cross` on the pristine SpaceCore mod patched by the new
  Patcher: `Compiled: 13923/13923` with no failures, including all generated forwarders.

## Coordinator notes for bp42

- Rebuild the Patcher CLI (`StardewMAPI.Nx.Patcher.Cli`/`Patcher`/`CecilIl`) and the solution
  (`dotnet build StardewMAPI-nx.sln -c Release`); `TranspilerHost` and GamePatcher code are
  unchanged. The updated `scripts/stage_patch.sh` and `scripts/stage_aot.sh` come from this
  branch.
- Stage scripts do not need extra flags. A fresh `stage_prepare` is recommended (it restores
  pristine mod DLLs); if `prepare/mods` already contains bp41 forwarders, the Patcher sanitizes
  and rewrites `SpaceCore.dll` automatically.
- Expected `stage_patch` output: `Transpilers: enabled (applied: 16, skipped: 1, unsupported: 4)`
  with a warning that `SpaceCore.Patches.HoeDirtPatcher:Transpile_DayUpdate` was skipped due to
  `failed type verification` (`incompatible 'this'`). NPC.draw remains patched with repaired
  conversions (7 on SpaceCore's patch).
- Expected `stage_aot` guard: no `Invalid IL code` lines in any log; Stardew_Valley.log has no
  `Unable to compile method` lines (NPC.draw and HoeDirt.dayUpdate compile); SpaceCore.log has no
  forwarder failures; the only remaining warning is for third-party mod-method failures (bp41 had
  2 `showFishInWater.VanillaMethods` methods with `Method not found`, not `Invalid IL code`,
  logged in `showFishInWater.log` and duplicated in `aot-instances.log` = 4 lines), which the
  guard classifies as non-game mod failures and reports as a warning without failing.
