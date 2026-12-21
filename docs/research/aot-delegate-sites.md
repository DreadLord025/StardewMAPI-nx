# AOT runtime hazards audit: delegate and remaining reflection sites in `Stardew Valley.dll`

**Status (2026-12-21): audit complete, docs-only. No fix required for the default single-player pipeline; two mod-path hardening items and a few test/probe follow-ups remain.** Scope: every remaining AOT runtime hazard from
[`aot-runtime-hazards.md`](aot-runtime-hazards.md) and [`xml-save-crash.md`](xml-save-crash.md) **other than** the
`ReflectionXmlSerializationReader/Writer` save/load work owned by the load-fix agent (`docs/research/xml-load-crash.md`
was not present on disk while this audit ran; not read/depended on). Read-only: nothing outside this document was
modified; no game files were copied into the repository; no commit/push. Scratch:
`C:\Users\DreadLord\AppData\Local\Temp\opencode\aot-delegates\`.

---

## 0. TL;DR

| # | Finding | Verdict |
|---|---|---|
| 1 | `TokenParser..cctor`, `GameStateQuery..cctor`, `Event.SetupEventCommandsIfNeeded`, `ItemQueryResolver..cctor`, `TriggerActionManager..cctor` (`Type.GetMethods(24)` + `Delegate.CreateDelegate(Type, MethodInfo)`) | **Safe-AOT as built, no fix needed.** All 23/23, 115/115, 140/140 + 54/54, 17/17 and 26/26 target methods have compiled AOT symbols in `Stardew_Valley.o`; every delegate `Invoke` wrapper exists; `OtherNamesAttribute` metadata is unchanged by ILLink. `TokenParser..cctor` is already proven on hardware (hw2 scripted NPC dialogues). |
| 2 | `StaticDelegateBuilder.TryCreateDelegate<TDelegate>` (`Type.GetType` + `GetMethod` + `Delegate.CreateDelegate`) | **Safe-AOT, no fix needed.** Generic shared code (`TDelegate_REF`, `TDelegate_GSHAREDVT`), all four closed call sites' delegate wrappers and every game method name the data can reference are compiled; failure path returns `false` + message (callers log a warning, no exception). |
| 3 | BmFont bitmap-font path (`BmFont.FontLoader.Parse` -> `new XmlSerializer(typeof(FontFile))`) | **Not on the English path; reflection-only parse verified on a desktop probe; no fix.** Only reached for Japanese/Chinese/Russian/Thai/Korean/mod language (`SpriteText.LoadFontData`) or `Options.loadChineseFonts`; `FontFile` has no `ShouldSerialize*` and no multi-`Add` collection. Desktop reflection-only probe (runtime 10.0.12, `IsDynamicCodeSupported=False`) parses a full `FontFile` XML OK. |
| 4 | `NetRefTypes.ReadType` `MakeGenericType` IL_0041 / `NetRefBase<T,TSelf>.createType` `Activator.CreateInstance` IL_0097 | **Netcode/MP only for generic values; single-player `Event.LoadActors` `NetFields.CopyFrom` touches only non-generic `NetRef<AnimatedSprite|MarriageDialogueReference|Hat>` values whose types and parameterless ctors are compiled -> safe.** Single-player day end does run `NetSynchronizer.sendVar` -> generic `NetRoot.WriteFull` (`additional_shipped_items`) but that is the **write** path (`WriteType` metadata only, no `MakeGenericType`; shared REF symbols compiled). `MakeGenericType` runs only on the read side if a copied value's runtime type is generic (not possible for `Child` NetFields). Document MP unsupported. |
| 5 | Remaining scan hits in `Stardew Valley.dll` after current passes + BCL patch | **148 hits / 13 categories, identical counts to the prior inventory.** All `Expression.Compile` (8), `Reflection.Emit` (39), `MakeGenericMethod` (6), 4/5 `MakeGenericType` and 3 `Delegate.CreateDelegate` are in dead `Force.DeepCloner`/`LocalMultiplayer`; `Sickhead...CreateDelegate` helpers have 0 callers; the rest are metadata lookups/activation of root-assembly game types (all compiled) or debug-only. |
| 6 | Mods path | **Two conditional Medium items:** (a) trimmed `TMXTile.dll` lost 198 members incl. `TMXChunk` setters/ctors used by its 4 `XmlSerializer` sites (TMX mods only); (b) `BakedMods` `GeneratedApiProxyRuntime.InvokeMethod` `MakeGenericMethod` IL_0109 is latent (all 16 generated proxies pass `genericArguments: null`). Existing mitigations (Harmony keep, patched Newtonsoft, ContentReaders, root mod DLLs) still hold. |
| 7 | 23 skipped AOT targets in `Stardew Valley.dll` (`Compiled: 46311/46334`) | `mono-aot-cross` logs no identities. ELF `.symtab` of `Stardew_Valley.o` has exactly **46,311** non-`plt_` FUNC symbols (= `Compiled`); cross-checked against all **17,043** non-generic game method definitions with bodies (17,042 matched + 1 mangling false negative), all 137 `OtherNames`-attributed methods and all audited registry/NetRef/BmFont targets: **0 missing**. The 23 skipped targets are generic-instantiation/wrapper entries only and none is needed by the audited sites. |

No High-priority open item was found in scope. The save/load failure on hardware (`xml-load`) is the active root cause
elsewhere and is not re-audited here; its reflection reader path also covers old-save migration (`SaveMigrator_1_6`,
`LegacyDescriptionElement`) — no separate hazard beyond that reader was found.

---

## 1. Method and evidence set

* **Assembly snapshots (temp, read-only).** Latest complete AOT build: `...\Temp\opencode\unified\work\build\aot\`
  (72 modules, AOT `.text` 104,222,256 B, `aot-manifest.json` SHA-256
  `f3f8c5902a1e83e7427a90def0382FB3A62FB1FE16F62619A05B7137F822D3CF`). `Stardew Valley.dll`: patched input
  `a142b6ae1101691600f446341904670abfbb8afef6617ff4812281dfaa21ffb7` (11 main-assembly passes applied:
  `disable-local-multiplayer-init`, `disable-deepcloner`, `disable-keyboard-dispatcher`, `disable-process-kill`,
  `stub-sdk`, `disable-clipboard`, `switch-controller-glyphs`, `noop-screenshot`, `disable-lz4-compression`,
  `add-item-should-serialize-overrides`, `register-baked-content-readers`), trimmed
  `ab6a3a97afa793ca60f874c99dcb773e3cc78466a166e718d9f7b2c51d726849` (used for scan/IL). BCL patch applied:
  `System.Private.Xml.dll` `85ba52b7... -> 4d887053...`, AOT 14,298/14,298. `Stardew_Valley.log`:
  `Compiled: 46311/46334` (23 skipped), `.text` 25,002,968 B; `BmFont.log`: `Compiled: 99/99`;
  `Stardew_Valley.o` SHA-256 `007abcc7c9ebae7a59d04754b24dc3fcd19dfcbe6a35dd0f032349498db2499e`.
* **Tools (all in scratch, no repo build).**
  * `aot-hazards\scanner\bin\Release\net11.0\scanner.exe` (Mono.Cecil 0.11.6): `scan`, `dumpil`, `xref`, `types`,
    `fields`, `strings`. Re-ran `scan` on the current trimmed game DLL -> 148 hits in 13 categories
    (`aot-delegates\sv-scan.summary.tsv` / `.hits.tsv`), byte-for-byte same category counts as
    `aot-runtime-hazards.md` §3.
  * `aot-delegates\cecilprobe\` (`attrs`, `memberdiff`, `calls`, `genrefs`): member/attribute diffs and targeted
    instruction queries.
  * `aot-delegates\elfsyms.py`, `find_skipped3.py`, `check_registry_symbols.py`: ELF64 `.symtab` parser and
    symbol-vs-manifest cross-checks. Note `mono-aot-cross` emits one non-`plt_` `STT_FUNC` symbol per compiled
    target: `Stardew_Valley.o` has 46,311 non-`plt_` FUNC symbols (+ 26,485 `plt_*` call thunks), exactly equal to
    `Compiled: 46311`; `BmFont.o` has 99 non-`plt_` FUNC symbols = `Compiled: 99`. Attribute/visibility filters in
    `elfsyms.py` match the Mono AOT symbol naming (`.`/`/`/`` ` ``/`<`/`>`/`|` mangling; e.g.
    `StardewValley_Event_SetupEventCommandsIfNeeded`).
  * `aot-delegates\bmfontprobe\` (net10.0 console, real `BmFont.dll` + compat `MonoGame.Framework.dll`).
  * Mods view: `...\Temp\opencode\hazard-fix\work\build\aot\` (82-module extras build, BakedMods 27,648 B,
  ContentReaders + mods + patched Newtonsoft; note its game DLL is the earlier `013d50cf...` 10-pass image without
  `add-item-should-serialize-overrides`, so counts differ slightly: `Stardew Valley.dll` 46,423/46,446, still 23
  skipped).
* **Limits.** IL/static analysis + symbol-table proof + one desktop reflection-only probe. No new hardware/NeXium run
  was performed for this audit; the only runtime hardware evidence cited is the existing hw2 run (plan + SD logs).
  "Safe-AOT" below means every invoked method/ctor/wrapper is present in the AOT image with its metadata kept; the
  remaining risk for any reflection path is a runtime-constructed generic instantiation (none of the audited sites
  constructs one on the single-player path, except MP NetRef values).

---

## 2. Per-site audit

### 2.1 `StardewValley.TokenizableStrings.TokenParser::.cctor`

* **IL evidence** (`sv-trimmed.dll`, method body 52 instructions):
  * `IL_0036 ldtoken TokenParser/DefaultResolvers; IL_0040 ldc.i4.s 24; IL_0042 callvirt Type.GetMethods(BindingFlags)`
    (24 = `Public|Static`; no `FlattenHierarchy`, so only public static methods declared on the nested class).
  * Loop `IL_0050 ldtoken TokenParserDelegate; IL_005b call Delegate.CreateDelegate(Type, MethodInfo);
    IL_0060 castclass TokenParserDelegate; IL_006d callvirt MemberInfo.get_Name; IL_0074 callvirt
    Dictionary<string,TokenParserDelegate>.set_Item`.
* **Targets**: 23 public static methods in `TokenParser/DefaultResolvers` (23/23 have compiled symbols in
  `Stardew_Valley.o`, `check_registry_symbols.py`). Delegate invoke wrapper
  `wrapper_delegate_invoke__Module_invoke_bool_string___string__Random_Farmer_string___string__System_Random_StardewValley_Farmer`
  exists (the delegate has `(string[], out string, Random, Farmer)`; `out string` binding is exercised).
* **Why it could fail under full AOT**: if any target method or the delegate `Invoke` wrapper had no AOT code,
  `Delegate.CreateDelegate` / first invoke would raise `ExecutionEngineException: Attempting to JIT compile method
  '...' while running in aot-only mode` inside the type initializer -> `TypeInitializationException` (poisoning the
  type for the process session). A signature mismatch in `DefaultResolvers` would throw `ArgumentException` from the
  same cctor. None of the targets/wrappers is missing.
* **Reachability**: first token parse. `Dialogue::.ctor(NPC,string,string)` IL_0039 / IL_00c4 ->
  `Dialogue::parseDialogueString` IL_002e -> `TokenParser::ParseText`; also `Buff::.ctor` IL_0061/0075,
  `CraftingRecipe::.ctor` IL_0196, `Event::ParseCommands` IL_0042, `Game1/<performTenMinuteClockUpdate>` IL_0170+,
  `GameLocation::GetDisplayName` IL_001c, `FarmAnimal.GetDisplayName`, mail/letter text.
* **Patches**: none affect it (all 11 passes are unrelated); ILLink keeps the assembly as a `-a` root —
  `memberdiff` trimmed vs input `Stardew Valley.dll`: **34,435 = 34,435 members, only-in-a=0, only-in-b=0**.
* **Runtime evidence**: hw2 hardware run (`docs/plans/2026-12-19-initial-plan.md` hardware run 2 entry: “scripted NPC
  dialogues work”; `...\bringup-hw1\sd2\launcher.log` shows the first unhandled exception is the save XML writer
  `ReflectionXmlSerializationWriter.WriteStructMethod` NRE, not a delegate/`TypeInitializationException`) exercised
  NPC dialogues, i.e. `Dialogue..ctor -> parseDialogueString -> TokenParser.ParseText`, on mono-nx full AOT.
* **Fix**: none. Optional host guard: keep the symbol check in CI/scripts (see §4).

### 2.2 `StardewValley.GameStateQuery::.cctor`

* **IL evidence** (132 instructions): initializes `QueryTypeLookup`, `Aliases`, `ParseCache`, key sets;
  `IL_00be ldtoken GameStateQuery/DefaultResolvers; IL_00c8 ldc.i4.s 24; IL_00ca callvirt Type.GetMethods(BindingFlags)`;
  `IL_00e5 call Delegate.CreateDelegate(Type, MethodInfo); IL_00ea castclass GameStateQueryDelegate; IL_00f9 call
  GameStateQuery::Register`; alias loop `IL_0115 call CustomAttributeExtensions.GetCustomAttribute<OtherNamesAttribute>`
  -> `IL_013a call GameStateQuery::RegisterAlias`.
* **Targets**: 115/115 public static `DefaultResolvers` methods have symbols; wrapper
  `wrapper_delegate_invoke__Module_invoke_bool_string___GameStateQueryContext_string___StardewValley_Delegates_GameStateQueryContext`
  exists; `OtherNamesAttribute::.ctor(string[])` and `get_Aliases` are compiled
  (`StardewValley_Internal_OtherNamesAttribute__ctor_string__`, `_get_Aliases`). Attribute metadata on the registry
  types is present and identical input vs trimmed (Cecil `attrs`: same per-type counts, e.g.
  `GameStateQuery/DefaultResolvers` 1 aliased method, `Event/DefaultCommands` 1, `Preconditions` 48,
  `DebugCommands/DefaultHandlers` 87).
* **Why it could fail**: same `TypeInitializationException(ExecutionEngineException)` if a target or wrapper were
  uncompiled; alias attributes being trimmed would silently drop aliases (not a crash), but ILLink keeps them.
* **Reachability**: first condition check. `GameStateQuery::CheckConditions(string,GameLocation,Farmer,Item,Item,Random,HashSet<string>)`:
  `Dialogue::parseDialogueString` IL_05b8 (conditional dialogue), `Event::addActor` IL_0056, `Crop::TryGrowGiantCrop`
  IL_00c7, `FarmAnimal.GetProduceID` IL_0044, `GameLocation::CheckItemPlantRules` IL_0038,
  `performTouchAction` IL_0c0a, `performAction` IL_30f6, `TryGetGarbageItem` IL_01bf, `Game1::updatePause`
  IL_0150/01cb, `Game1::UpdatePassiveFestivalStates` IL_0071, `Game1::playMorningSong` IL_00d1.
* **Patches / runtime**: untouched by passes; not separately asserted on hardware (no conditional dialogue confirmed
  in hw2 logs), but it uses the identical `Type.GetMethods(24)` + `Delegate.CreateDelegate` shape that TokenParser
  proves on hardware, and the symbol-table check covers every target.
* **Fix**: none. Verify with a conditional dialogue / `GameLocation` condition test (T3).

### 2.3 `StardewValley.Event::SetupEventCommandsIfNeeded`

* **IL evidence** (168 instructions):
  * `IL_0000 ldsfld Event::Commands; IL_0005 get_Count; brtrue IL_00be`; then
    `IL_000f ldtoken Event/DefaultCommands; IL_0019 ldc.i4.s 24; IL_001b callvirt Type.GetMethods`;
    loop `IL_0036 call Delegate.CreateDelegate(Type, MethodInfo)` -> `castclass EventCommandDelegate` ->
    `Dictionary.Add` (`IL_004f`) + `CommandNames.Add` (`IL_005f`); alias loop
    `IL_007c GetCustomAttribute<OtherNamesAttribute>` -> `IL_00a1 RegisterCommandAlias`.
  * `IL_00be ldsfld Event::Preconditions; get_Count; brtrue IL_0171`; then
    `IL_00cd ldtoken StardewValley.Preconditions; IL_00d7 ldc.i4.s 24; IL_00d9 callvirt Type.GetMethods`;
    loop `IL_00f8 Delegate.CreateDelegate(Type, MethodInfo)` -> `EventPreconditionDelegate` -> `Preconditions.set_Item`
    (`IL_0112`); alias loop `IL_012f`/`IL_0154 RegisterPreconditionAlias`.
* **Targets**: `Event/DefaultCommands` 142 methods = 140 public static + 2 compiler-generated local functions
  (`<LoadActors>g__IsWalkableTileCheck|129_0`, `...HasClearanceCheck|129_1`, private, not returned by flags 24) —
  140/140 symbols. `StardewValley.Preconditions` 55 methods = 54 public static + ctor — 54/54 symbols. Wrappers
  `wrapper_delegate_invoke__Module_invoke_void_Event_string___EventContext_StardewValley_Event_string___StardewValley_EventContext`
  and `wrapper_delegate_invoke__Module_invoke_bool_GameLocation_string_string___StardewValley_GameLocation_string_string__`
  exist. `OtherNamesAttribute` usage preserved (Preconditions 48 aliased methods; same input vs trimmed).
* **Why it could fail**: same cctor-style `TypeInitializationException`? Note the registration happens in
  `Event..ctor` (not a static ctor), so a missing target/wrapper would throw `ExecutionEngineException` (or
  `ArgumentException` on signature mismatch) directly from `Event::.ctor` on the first `Event` created; one-shot
  failure before the `Commands` dictionary is filled.
* **Reachability**: `Event::.ctor` IL_00a7 calls `SetupEventCommandsIfNeeded`; also `Event::RegisterCommand` IL_0000,
  `RegisterCommandAlias`, `TryResolveCommandName`, `RegisterPrecondition`, `RegisterPreconditionAlias`,
  `TryGetPreconditionHandler`. First scripted event (day-start/festival/intro event) or first content registration.
* **Patches / runtime**: untouched; not confirmed in hw2 logs (first `Event` not reached before the save crash).
  Symbol/attribute/wrapper proof complete -> expected safe-AOT.
* **Fix**: none. Verify by triggering a day-start/festival event (T5).

### 2.4 `StardewValley.Internal.ItemQueryResolver::.cctor`

* **IL evidence** (35 instructions): `IL_000f ldtoken ItemQueryResolver/DefaultResolvers; IL_0019 ldc.i4.s 24;
  IL_001b callvirt Type.GetMethods(BindingFlags)`; loop `IL_0034 call Delegate.CreateDelegate(Type, MethodInfo)` ->
  `castclass ResolveItemQueryDelegate` -> `IL_0046 call ItemQueryResolver::Register`.
* **Targets**: 17/17 public static `DefaultResolvers` methods have symbols; wrapper
  `wrapper_delegate_invoke__Module_invoke_IEnumerable_1_ItemQueryResult_string_string_ItemQueryContext_bool_HashSet_1_string_Action_2_string_string_string_string_StardewValley_Internal_ItemQueryContext_bool_System_Collections_Generic_HashSet_1_string_System_Action_2_string_string`
  exists (signature `IEnumerable<ItemQueryResult>(string,string,ItemQueryContext,bool,HashSet<string>,Action<string,string>)`).
* **Why it could fail**: same as TokenParser: `TypeInitializationException` wrapping
  `ExecutionEngineException`/`ArgumentException` on first item query if a target/wrapper were uncompiled/mismatched.
* **Reachability**: first item-query resolution triggers the cctor through
  `ItemQueryResolver::TryResolve` / `TryResolveRandomItem`. Callers include:
  `GameLocation::TryGetGarbageItem` IL_01e3 (garbage cans), `GetFishFromLocationData` IL_051d (fishing),
  `tryGetRandomArtifactFromThisLocation` IL_0129, `digUpArtifactSpot` IL_0208, `GameLocation::spawnObjects` IL_02c5,
  `Utility::getTreasureFromGeode` IL_09c3, `Utility::getGiftFromNPC` IL_00f7, `Tree::TryGetDrop` IL_017b,
  `FruitTree::TryCreateFruit` IL_012f, `ShopBuilder::GetShopStock` IL_017e, `MachineDataUtility::GetOutputItem`
  IL_01a9, `Bundle::IsValidItemForThisIngredientDescription` IL_006a.
* **Patches / runtime**: untouched; not confirmed in hw logs. Symbol proof complete -> expected safe-AOT.
* **Fix**: none. Verify with garbage can / fishing / geode / shop stock (T4).

### 2.5 `StardewValley.Triggers.TriggerActionManager::.cctor`

* **IL evidence** (75 instructions): sets `ValidTriggerTypes`, `ActionHandlers`, `ActionsByTrigger`, `ActionCache`,
  `EmptyManualContext`; `IL_0082 ldtoken TriggerActionManager/DefaultActions; IL_008c ldc.i4.s 24; IL_008e callvirt
  Type.GetMethods(BindingFlags)`; loop `IL_00a7 call Delegate.CreateDelegate(Type, MethodInfo)` -> `castclass
  TriggerActionDelegate` -> `Dictionary.Add` (`IL_00be`); then builds `NullAction` from
  `ActionHandlers["Null"]` (`IL_00cd..00e8`).
* **Targets**: `TriggerActionManager/DefaultActions` 27 methods = 26 public static + 1 local function
  (`<If>g__InvalidFormatError|1_0`) — 26/26 symbols. Wrapper
  `wrapper_delegate_invoke__Module_invoke_bool_string___TriggerActionContext_string__string___StardewValley_Delegates_TriggerActionContext_string_`
  exists.
* **Why it could fail**: `TypeInitializationException(ExecutionEngineException)` on the first `Raise`/`TryRunAction`
  if a target/wrapper were uncompiled; also `NullAction` lookup would NRE if registration failed.
* **Reachability**: `Game1::OnDayStarted` IL_000a (`Raise("DayStarted",...)`), `Game1::OnLocationChanged` IL_00c3,
  `Game1/<_newDayAfterFade>d__784::MoveNext` IL_008c. First day start, or any map transition after the game loads
  (a warp/`OnLocationChanged` path can exercise it before sleeping).
* **Patches / runtime**: untouched; not confirmed in hw logs (hw2 crashed in save before day end; a location change
  may or may not have happened). Symbol/wrapper proof complete -> expected safe-AOT.
* **Fix**: none. Verify with a location change (cheap) and day start (T4).

### 2.6 `StardewValley.Internal.StaticDelegateBuilder::TryCreateDelegate<TDelegate>`

* **IL evidence** (`TryCreateDelegate` body, generic): cache lookup `IL_0018`; `SplitAndTrim(':')` `IL_005c`;
  assembly-name rewrite when `Game1.GameAssemblyName != "Stardew Valley"` `IL_0085..00d9`; `IL_00db call
  Type.GetType(string)`; `IL_010c callvirt Type.GetMethod(string, BindingFlags=60)`; static check `IL_016f callvirt
  MethodBase.get_IsStatic`; `IL_01d5 call Delegate.CreateDelegate(Type, Object, MethodInfo)` inside a
  `try`/`catch`; catch `IL_01ec..02e7` builds the error from `TDelegate.GetMethod("Invoke")` and returns `false`.
* **Call sites (closed generic instantiations in game IL)**:
  * `MachineDataUtility::GetOutputItem` IL_0089 `TryCreateDelegate<MachineOutputDelegate>(outputData.OutputMethod)` —
    runs only when `MachineItemOutput.OutputMethod` is non-empty; failure logs
    `"Machine ... has invalid item output method '...': <error>"` (`IL_0090..00fc`) and returns null.
  * `Object::CheckForActionOnMachine` IL_025d `TryCreateDelegate<MachineInteractDelegate>`.
  * `Game1::PerformPassiveFestivalSetup` IL_003d `TryCreateDelegate<FestivalDailySetupDelegate>`.
  * `Game1/<_newDayAfterFade>d__784::MoveNext` IL_1ad6 `TryCreateDelegate<FestivalCleanupDelegate>`.
* **AOT evidence**: `Stardew_Valley.o` contains
  `StardewValley_Internal_StaticDelegateBuilder_TryCreateDelegate_TDelegate_REF_string_TDelegate_REF__string_` and
  `..._TDelegate_GSHAREDVT_...` plus the compiler-generated closure shared variants
  (`StardewValley_Internal_StaticDelegateBuilder__c__1_1_TDelegate_REF__cctor`/`__ctor`) and delegate wrappers
  `wrapper_delegate_invoke__Module_invoke_string_string_Object_MachineItemOutput_Item_Farmer_string_...`,
  `wrapper_delegate_invoke__Module_invoke_bool_Object_GameLocation_Farmer_...`,
  `wrapper_delegate_invoke__Module_invoke_void` (for `FestivalDailySetupDelegate`/`FestivalCleanupDelegate`, both
  `void Invoke()`).
* **Why it could fail**: an uncompiled target method or generic instantiation would be caught by the `try/catch` if
  `Delegate.CreateDelegate` throws a managed exception, but if the target method has metadata but no AOT code the
  invoke can raise `ExecutionEngineException` (uncaught exception type; logged by caller); in practice the four
  built-in delegate types are reference types (shared `TDelegate_REF` code) and the game methods named by vanilla
  data are compiled. `Type.GetType` without an assembly qualifier searches only the calling assembly (`Stardew
  Valley.dll`); types in other assemblies need an assembly-qualified string, otherwise the lookup returns null and the
  graceful `false` path runs. Mod data can name mod-root types (mod roots are `-a` roots and `--aot=full` compiled) as
  long as the type is resolvable by `Type.GetType` (game assembly or assembly-qualified).
* **Patches / runtime**: untouched; no vanilla failure expected (failure is non-fatal + logged). No fix.
* **Fix**: none; keep the graceful failure path. If a future data set adds delegates to uncompiled generic types,
  bake-time validation/roots would be the lever.

### 2.7 BmFont `XmlSerializer` path (`BmFont.dll`, `FontLoader.Parse`)

* **What is actually used**: `CPExtBmFont.dll` is the desktop content-pipeline extension (requires
  `MonoGame.Framework.Content.Pipeline`), is not referenced by `Stardew Valley.dll` and is excluded from the AOT
  inputs (`aot-stage-hardening.md` §input filter). Runtime bitmap fonts use `BmFont.dll`:
  `BmFont.XmlSourceReader::Read` (`ldarg.1; callvirt BinaryReader::ReadString; newobj XmlSource::.ctor; ret`) is
  registered directly by ContentReaders (`ContentReaders.dll`, **not** `Type.GetType`), and the XML string is parsed
  by `BmFont.FontLoader::Parse(string)`:
  * `IL_0000 ldtoken BmFont.FontFile; IL_000a newobj XmlSerializer::.ctor(Type); IL_0010 newobj StringReader;
    IL_0017 callvirt XmlSerializer::Deserialize(TextReader); IL_001c castclass FontFile` — **no pre-generated
    serializer**; reflection mode is selected by the BCL (`RuntimeFeature.IsDynamicCodeSupported == false ->
    SerializationMode.ReflectionOnly`), new serializer per call. The mono-nx SDK has no `sgen`.
  * Game caller: `SpriteText::loadFont(string)` IL_0000 `Game1.content.Load<BmFont.XmlSource>(path)` IL_0006
    `XmlSource.get_Source` IL_0010 `FontLoader::Parse(String)`; `SpriteText::LoadFontData(LanguageCode)` is the only
    caller of `loadFont`.
* **Targets/attributes**: `BmFont.dll` is an ILLink root: 10 types / 96 methods kept, AOT 99/99 compiled, all
  ctor/getter/setter methods (`FontLoader_Parse_string`, `FontInfo_set_Padding_string`, etc.) present in `BmFont.o`.
  `FontFile` is `[XmlRoot("font")]` with property members `Info`/`Common` (`XmlElement`), `Pages`/`Chars`/`Kernings`
  (`XmlArray`+`XmlArrayItem`, `List<T>`); `FontInfo`/`FontCommon`/`FontPage`/`FontChar`/`FontKerning` map every
  `[XmlAttribute]` property (int/string), including computed `Padding`/`Spacing` string setters that split on `,`
  and store a `Rectangle`/`Point`. There is no virtual `ShouldSerialize*` method and no collection with multiple
  public `Add` overloads, so the two .NET 9 reflection-writer/reader bugs fixed by the BCL patch do not apply.
* **Reachability** (`SpriteText::LoadFontData` IL_0000..017d):
  * `IL_0040 ldarg.0; ldc.i4.1; sub; switch ...` → non-English branches call `loadFont("Fonts\\Japanese")`
    IL_0079/0084, `"Fonts\\Chinese"` (or `"Chinese_round\\"` when `Options.useChineseSmoothFont`) IL_00a9/00d6,
    `"Fonts\\Russian"` IL_00e5/00f0, `"Fonts\\Thai"` IL_0106/0111, `"Fonts\\Korean"` IL_0127/0132; language code 13
    (mod language) uses `LocalizedContentManager.CurrentModLanguage.FontFile` IL_0148/0152. The default (English, 0)
    branch falls to `IL_016d..0178: FontFile=null; fontPixelZoom=3;` and returns at IL_0182 — **no `loadFont`**.
  * `LoadFontData` runs from `SpriteText::setUpCharacterMap` (called by `drawString`/`getWidthOfString`/etc. — any
    SpriteText use), `SpriteText::OnLanguageChange`, and `Options::loadChineseFonts` (`Options::changeCheckBoxOption`
    IL_0211 and `SaveGame/<getLoadEnumerator>d__101::MoveNext` IL_160a).
  * Therefore BmFont is **not on the default English single-player path**; it is hit when the player selects
    Russian/Chinese/Japanese/Korean/Thai in Options, loads a save with such a language, or a content mod provides a
    mod language (`Data/ModLanguage` / mod font asset; `LocalizedContentManager.Load<XmlSource>` also exercises the
    content/mod path).
* **Desktop reflection-only probe** (`aot-delegates\bmfontprobe`, real `BmFont.dll` + compat MonoGame DLL, runtime
  10.0.12; `AppContext.SetSwitch("System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported", false)`):
  * dynamic: `PROBE_INFO runtime=10.0.12 IsDynamicCodeSupported=True IsDynamicCodeCompiled=True` /
    `PROBE_OK info.Face=Arial size=32 padding=0,2,0,2 spacing=1,1 common.LineHeight=38 pages=1 chars=2 firstId=65 kernings=1 amount=-1`
  * reflection-only: `PROBE_INFO runtime=10.0.12 IsDynamicCodeSupported=False IsDynamicCodeCompiled=False` /
    `PROBE_OK info.Face=Arial ...` (same values, including the `Padding`/`Spacing` string setters and `List<T>`
    `XmlArray` items). This is the same `ReflectionXmlSerializationReader` path mono-nx uses (xml-probe precedent
    `XMLPROBE_OK simple-attributes`); `.NET 10` still has the `DeclaredOnly`/`GetMethod("Add")` bugs but `FontFile`
    does not trigger either.
* **Symptom if it did fail**: `InvalidOperationException`/NRE in `ReflectionXmlSerializationReader` (or
  `ExecutionEngineException` from the reader's per-member `MakeGenericMethod` helper if a member-type instantiation
  were unavailable — xml-probe shows reference/primitive instantiations resolve via generic sharing on mono-nx).
* **Fix**: none. Optional verification T6 (language switch on NeXium/hardware; or extend the probe to a real
  `FontFile` XML payload extracted from `Content/Fonts/Russian.xnb`). Fallback only if hardware fails: replace
  `FontLoader.Parse` with a small hand-written BMFont XML parser (game-side IL pass is costly; not planned).

### 2.8 Other scan hits in `Stardew Valley.dll` after current passes + BCL patch

Re-scanned `sv-trimmed.dll`: **148 hits / 13 categories** (`sv-scan.summary.tsv`), identical counts to
`aot-runtime-hazards.md` §3. All non-dead sites:

| Category | Count | Sites / status |
|---|---:|---|
| `delegate-createdelegate` | 13 | Live-safe: `TokenParser` (1), `GameStateQuery` (1), `Event.SetupEventCommandsIfNeeded` (2), `ItemQueryResolver` (1), `TriggerActionManager` (1), `StaticDelegateBuilder` (1), `DebugCommands::.cctor` IL_0050 (1, debug console only; targets are compiled public static handlers), `Sickhead.Engine.Util.MemberInfoExtensions::CreateDelegate` overloads IL_0002/IL_0003 (2; **0 callers** in the game — `calls`/`xref` finds only `SetValue`/`GetValue` used by `ObjToStr` and `ReflectionExtensions.TrySetValueFromString`). Dead: `LocalMultiplayer` (3, after pass 1). |
| `make-generic-method` | 6 | All `Force.DeepCloner.*` — dead (`GameRunner.SetInstanceDefaults` DeepClone call nopped by `disable-deepcloner`; 0 callers of DeepClone in game code). |
| `make-generic-type` | 5 | 4 `Force.DeepCloner.*` dead + `Netcode.NetRefTypes::ReadType` IL_0041 (see 2.9). |
| `expr-compile` | 8 | All `Force.DeepCloner` (dead; would take the .NET 9 managed interpreter fallback if ever called — SAFE-FALLBACK). |
| `reflection-emit` | 39 | All `LocalMultiplayer.GenerateDynamicMethodsForStatics` (dead; `LocalMultiplayer.Initialize` is `ret`, no other callers). |
| `xmlserializer-ctor` / `-member` | 8 / 5 | Game: `SaveGame..cctor` x5, `SaveSerializer.GetSerializer` IL_008b, `Vector2Serializer..ctor` IL_0021, `SaveMigrator_1_6/<>c::<ApplySaveFix>b__3_25` IL_0037 (lazy, old saves only), `SerializeFast`/`DeserializeFast` (`Serialize`/`Deserialize` x4) and `SaveMigrator_1_6::MigrateLegacyDescriptionElement` IL_0093 — all reflection-reader/writer path owned by the save/load agent; game types are root-kept. BmFont: `FontLoader.Parse` (§2.7). TMXTile: mod path (§2.11). |
| `type-gettype-string` | 16 | Data-driven metadata lookups of game types, all in root assembly and compiled (see `aot-runtime-hazards.md` §3.3): `Game1::CreateGameLocation` IL_0013, `ToolDataDefinition::CreateToolInstance` IL_0025, `Building::CreateInstanceFromId` IL_0029 / `createIndoors` IL_0036, `SpecialOrder::GetSpecialOrder` IL_02f7/03cb, `Trinket::GetEffect` IL_004b, `StaticDelegateBuilder` IL_00db, `SaveMigrator::GetAllMigrators` `GetTypes` IL_0015 (old saves only), `NetRefTypes::GetType` IL_0024, `DebugCommands` x3 (debug), plus dead DeepCloner/LocalMultiplayer. |
| `activator-type` | 17 | `Game1::CreateGameLocation` IL_004b, `ToolDataDefinition::CreateToolInstance` IL_0035, `Building::CreateInstanceFromId` IL_005e/007c, `createIndoors` IL_00ef/0108, `SpecialOrder::GetSpecialOrder` IL_031d/03f1, `Trinket::GetEffect` IL_0066, `BaseEnchantment::GetOne` IL_0006 (`GetType()` own type), `Game1::ResetIslandLocations` IL_0221/023f, `MineCart::AddObstacle` IL_0023, `SaveMigrator::GetAllMigrators` IL_0046 (old saves only), `DebugCommands::Monster` IL_00e8 (debug), `GameRunner::SaveInstance` IL_001a (dead: split-screen only; `IsLocalMultiplayer()` false single-player), `NetRefBase::createType` IL_0097 (see 2.9). Target types are root game types with compiled ctors; activation of a missing type would be `Type.GetType` null handled by callers or `ExecutionEngineException` if a non-root/mod ctor were uncompiled (mod roots are compiled). |
| `activator-genericT` | 10 | Netcode/net-field plumbing (`NetArray.createField`, `NetDictionary.set_Item/createField/ReadFieldFull/GetEnumerator`, `NetEvent1/NetEvent1Field.readEventArg/writeEventArg`, `NetSynchronizer.sendVar`, `NetPausableField..ctor`) — instantiations statically referenced in game IL; new-game/load plumbing already worked in hw2 up to save. `NetSynchronizer.sendVar` is **not** MP-only: single-player `_newDayAfterFade` IL_08a4 calls it for `additional_shipped_items` (see §2.9); its shared `TField_REF` symbol is compiled and the serialization runs before the no-op `sendMessage`. |
| `appdomain` | 2 | `NetRefTypes::GetType` IL_0016 (metadata scan, safe when metadata kept) + dead LocalMultiplayer. |
| `regex-compiled` | 1 | `ProfanityFilter::.ctor` IL_0034; 0 callers in game; BCL ignores `Compiled` when `IsDynamicCodeCompiled == false`. |
| `regex-call` | 18 | Interpreter-only (SAFE-AOT), unchanged. |

Additional reflection note: `ToolDataDefinition::CreateItem` IL_00c9 -> `TrySetProperty` (`Type.GetProperty`/
`GetField`, then `StardewValley.Extensions.ReflectionExtensions::TrySetValueFromString` IL_0092 ->
`Sickhead.Engine.Util.MemberInfoExtensions::SetValue`) sets public properties/fields on compiled tool types; a
missing member logs an error and returns (no crash). `Sickhead...CreateDelegate` is not used there.

### 2.9 Netcode generics: `NetRefTypes` / `NetRefBase<T,TSelf>::createType` and `Event.LoadActors`

* **IL evidence**:
  * `NetRefTypes::ReadType(BinaryReader)` 39 instructions: `IL_0001 call ReadGenericType`; if the returned type
    `IsGenericTypeDefinition` (`IL_0011`), reads `GetGenericArguments().Length` args recursively via `ReadType`
    (`IL_0031`) and `IL_0041 callvirt Type::MakeGenericType(Type[])`; otherwise returns the type directly.
  * `NetRefTypes::GetType(string)` 40 instructions: dictionary cache IL_0008; miss -> `AppDomain.get_CurrentDomain`
    IL_0011 -> `GetAssemblies()` IL_0016 -> loop `Assembly.GetType(name)` IL_0024 -> cache/return; `null` on no match.
    `ReadGenericType` IL_0020 throws `InvalidOperationException` on null, `WriteType`/`WriteGenericType` write the
    runtime type name / generic type definition + args (`WriteTypeOf<T>` uses `value.GetType()`).
  * `NetRefBase<T,TSelf>::readBaseValue` IL_0001 `ldfld Serializer; brfalse.s IL_0011`; `IL_0013 call ReadType`
    (NetRefBase) -> `NetRefTypes::ReadType` + `IL_0007 createType(Type)`; `createType`: `typeof(T).IsAssignableFrom`
    IL_0018 (else `InvalidCastException` IL_0090-0095), then `IL_0097 call System.Activator::CreateInstance(Type)`.
    `writeBaseValue` mirrors it (`Serializer != null` -> XML; else `WriteType`).
  * `Serializer` is a public instance field set only for `NetRef<Farmer>` and `NetRef<DescriptionElement>`
    (`Game1::InitializeSerializers` sets `NetRootDictionary<long,Farmer>.Serializer`; `NetDescriptionElementRef..ctor`
    IL_000c/000d; `NetFarmerRoot..ctor` IL_0016/0017; `NetRoot<T>::Clone` IL_002c/0031; `NetRootDictionary.Add`
    IL_0009/000e; `GameServer.sendAvailableFarmhands` — MP).
  * `NetFields::CopyFrom(NetFields)` 82 instructions: writes source `WriteFull` into a `MemoryStream` (IL_0016),
    rewinds, reads target `ReadFull` (IL_0039/0052), catches and throws `InvalidOperationException("Failed copying
    ...")`.
  * **Single-player reachable caller**: `Event/DefaultCommands::LoadActors` for player children of age >= 3:
    `IL_04c1 newobj Child::.ctor`; `IL_04ca..04d6 child.get_NetFields().CopyFrom(oldChild.get_NetFields())`.
  * Fields added to `Character`/`NPC`/`Child` NetFields: `Character.sprite` = `NetRef<AnimatedSprite>` (IL_000c-0017),
    `whoToFace` = `NetFarmerRef` (a separate NetFields class with NetBool/NetLong, not a NetRef),
    `currentLocationRef` = `NetLocationRef` (NetString/NetBool), `NPC.marriageDefaultDialogue` =
    `NetRef<MarriageDialogueReference>`, `Child.hat` = `NetRef<Hat>`; event fields are `NetEvent1Field<int,NetInt>` /
    `NetEvent0`; `currentMarriageDialogue` is a `NetList<MarriageDialogueReference, NetRef<...>>`.
    All `NetRef<T>` fields outside generic types/arrays have **non-generic T** (Cecil field scan of the assembly:
    generic `T` only in `NetRef<NetArray<T,TField>>` inside generic `NetArray<T,TField>`, and generic `NetList<Item,
    NetRef<Item>>` in the local `NetLongDictionary<NetList<Item,NetRef<Item>>, NetRef<NetList<Item,NetRef<Item>>>>`
    used by `Game1/<_newDayAfterFade>d__784::MoveNext` — see the day-end bullet below — neither is in a `Child`'s
    NetFields).
* **Consequence**: in single-player `LoadActors` `CopyFrom`, `readBaseValue` takes the `ReadType` path for the
  three non-generic types; `NetRefTypes.GetType` finds them in `Stardew Valley.dll` via
  `Assembly.GetType("StardewValley.AnimatedSprite"|"StardewValley.MarriageDialogueReference"|"StardewValley.Objects.Hat")`
  (metadata kept), `ReadType` returns them without calling `MakeGenericType`, and `createType` runs
  `Activator.CreateInstance` on compiled public parameterless ctors: symbols `StardewValley_AnimatedSprite__ctor`,
  `StardewValley_MarriageDialogueReference__ctor`, `StardewValley_Objects_Hat__ctor` exist (and the `Hat`/etc.
  parameterless ctors are declared in IL, not only the `(string)` overloads). Null field values short-circuit to
  `default(T)` (`createType` IL_0000-000c). **Safe-AOT**.
* **Single-player day-end path (write only; no `MakeGenericType`)**: `Game1::get_IsMasterGame()` returns `true`
  for `multiplayerMode == 0` (IL_0000 `ldsfld Game1::multiplayerMode; IL_0005 brfalse.s IL_0010` -> `IL_0010
  ldc.i4.1; ret`; a non-zero mode returns `multiplayerMode == 2` at IL_000c/000d), so
  `Game1/<_newDayAfterFade>d__784::MoveNext` IL_089f/IL_08a4 always calls
  `NetSynchronizer::sendVar<NetRef<NetList<Item,NetRef<Item>>>, NetLongDictionary<NetList<Item,NetRef<Item>>,
  NetRef<NetList<Item,NetRef<Item>>>>>("additional_shipped_items", additional_shipped_items)` in single-player.
  `sendVar` IL_000d `Activator.CreateInstance<TField>()` -> `new NetRoot<TField>(...)` -> `set_Value` -> `IL_002b
  WriteFull(BinaryWriter)` execute before `IL_006e sendMessage`; `NewDaySynchronizer::sendMessage` returns without
  sending when `Game1.IsServer` and `Game1.IsClient` are both false (IL_0014/0054/0059), but the serialization runs.
  It takes `writeBaseValue` -> `NetRefTypes::WriteTypeOf<T>` -> `NetRefTypes::WriteType(BinaryWriter, Type)` with a
  generic runtime type (`NetLongDictionary<...>`): `WriteType` only does `IsGenericType`/`GetGenericTypeDefinition`/
  `FullName`/`GetGenericArguments` and recurses (no `MakeGenericType`, no `Activator.CreateInstance(Type)`). The
  shared generic code it needs is in the AOT image:
  `StardewValley_NetSynchronizer_sendVar_TField_REF_T_REF_string_T_REF`,
  `Netcode_NetRoot_1_T_REF__ctor`/`__ctor_T_REF`, `Netcode_NetRefBase_2_T_REF_TSelf_REF_WriteFull_System_IO_BinaryWriter`,
  `Netcode_NetExtendableRef_2_T_REF_TSelf_REF_WriteValueFull_System_IO_BinaryWriter`,
  `Netcode_NetDictionary_5_TKey_REF_TValue_REF_TField_REF_TSerialDict_REF_TSelf_REF_WriteFull_System_IO_BinaryWriter`,
  `Netcode_NetList_2_T_REF_TField_REF_WriteFull_System_IO_BinaryWriter`,
  `StardewValley_Network_NetLongDictionary_2_T_REF_TField_REF__ctor`,
  `Netcode_NetRefTypes_WriteTypeOf_T_REF_System_IO_BinaryWriter_T_REF` and
  `Netcode_NetRefTypes_WriteType_System_IO_BinaryWriter_System_Type`. **Safe-AOT.** (The prior inventory listed
  `NetSynchronizer.sendVar` under multiplayer; only the network send is gated, the type-name serialization runs on
  every single-player day end. All shared generic symbols above are present in `Stardew_Valley.o`.)
* **Why it fails under full AOT when generic**: `MakeGenericType` itself constructs a `RuntimeType`; the failure
  comes when a member of that closed type is invoked/activated without AOT-compiled code -> `ExecutionEngineException:
  Attempting to JIT compile method ... while running in aot-only mode` (or `MissingMethodException` if the runtime
  type lacks a public parameterless ctor). Which sites: the **read** side `NetRefTypes.ReadType` ->
  `MakeGenericType` when a written value's runtime type is generic (e.g. `NetRef<NetList<Item,NetRef<Item>>>`),
  reached by `NetRefBase::readBaseValue` from `NetFields.ReadFull` in `NetRoot<T>.CloneInto`
  (`NetWorldState::SaveFarmhand` <- `Multiplayer::saveFarmhand` <- `saveFarmhands`, which iterates
  `Game1.otherFarmers` — empty in single-player — or `playerDisconnected`), `Multiplayer::processIncomingMessage`
  (MP network messages), `NetSynchronizer.waitForVar`/`receiveMessage` (`waitForVar` only when `!IsMasterGame()`,
  not single-player; `receiveMessage` for MP messages), and `Client`/`GameServer` receive paths (MP).
  `NetFields.CopyFrom` (Child, non-generic) is safe as shown above. With `stub-sdk` single-player there is no
  network; MP is out of scope/unsupported.
* **Current patches**: `stub-sdk` (NullSDKHelper), `disable-local-multiplayer-init`, `disable-deepcloner` do not
  touch these methods; none needed for single-player.
* **Fix**: none for single-player. Document multiplayer unsupported; if MP is ever enabled, add explicit generic
  roots/precompiled NetRef instantiation table for the known NetRef value types (or replace `MakeGenericType` with a
  closed-type lookup table) and test.

### 2.10 The 23 skipped AOT targets in `Stardew Valley.dll`

* Logs: `unified\work\build\aot\logs\Stardew_Valley.log` says only `Compiled: 46311/46334`; the manifest records
  `skipped: 23`; `mono-aot-cross` prints no skipped-method names even with verbose/print-skipped
  (`stardew-aot-spike.md` §6; `aot-stage-hardening.md` §6 record the same for earlier builds). So **no log lists
  the 23 names**.
* What the object file proves (`aot-delegates\find_skipped3.py`, `check_registry_symbols.py`):
  * `.symtab` has 46,311 non-`plt_` FUNC symbols (exact match with `Compiled`) and 26,485 `plt_*` thunks.
  * Parsed all 18,413 method definitions in the trimmed assembly; 17,043 have bodies in non-generic declaring types;
    17,042 matched a compiled symbol (mangling of `NetFarmerRef/<GetEnumerator>d__15::System.Collections.Generic.
    IEnumerator<System.Int64?>.get_Current` not matched — a namer edge, not a skip; its type is a compiler-generated
    iterator and all other methods of that iterator match).
  * All public static methods of the 6 delegate-registry types, all 137 `OtherNames`-attributed methods, all
    `NetRefTypes`/`NetRefBase` methods (`NetRefBase_2_T_REF_TSelf_REF_...` and `..._T_GSHAREDVT_...` symbols), and
    all 99 `BmFont.dll` targets (`BmFont.o` 99/99) are present.
* **Conclusion**: the 23 skipped targets are **generic-instantiation/wrapper targets** (the only AOT targets not
  represented by a non-generic method definition), not any method the audited delegate/reflection sites bind or call.
  This also matches the fact that the hw2 failure was the save XML writer, never a missing-method EE from these
  registries. Residual risk remains only for a runtime generic construction (MP NetRef values) that happens to need
  one of those 23; identifying their names would require re-running `mono-aot-cross` with an instrumented/patched
  compiler (not available, and heavy builds are out of scope).

### 2.11 Mods / content path (adjacent to the game audit)

* **BakedMods** (root, 82-module build 27,648 B, AOT 2,766/2,766): scanner finds 1 hazard —
  `StardewMAPI.Nx.Baked.GeneratedApiProxyRuntime::InvokeMethod` IL_0109 `MethodInfo.MakeGenericMethod(Type[])`.
  All 16 `GeneratedApiProxyRuntime.InvokeMethod(...)` calls in `GeneratedApiProxies.g.cs` pass
  `genericArguments: null` (counted 16 in `mod-bake\work\build\bake\catalog\GeneratedApiProxies.g.cs`), so the
  MakeGenericMethod branch is not taken with the current mod set. Latent for a mod that calls a **generic** method on
  a proxied API; resolution is `FindMethod` over provider types (root metadata) then `MakeGenericMethod`; if the
  instantiation is not AOT-compiled -> `ExecutionEngineException` at invoke. Mitigation (future): reject generic API
  members at bake time with a diagnostic, or root required instantiations (adding roots costs `.text`; budget is
  tight — 82-module NRO is 0.19 MiB under NeXium's cap and CALL26 headroom ~1.31 MiB).
* **StardewModdingAPI trimmed** (40 hits): 2 `Activator.CreateInstance<T>` (`ReadConfig<TConfig>` IL_0019,
  `Singleton<T>::.cctor` IL_0000) and 2 `Activator.CreateInstance(Type)` (`SCore::TryLoadModEntry` IL_00bf —
  mod entry types are root assemblies and compiled; `ModContentManager::HandleUnknownFileType` IL_0029 — mod content
  type could be uncompiled if not in IL/mod root); 3 regex; 33 Newtonsoft calls. No `Delegate.CreateDelegate` /
  `MakeGenericMethod` / `Expression.Compile` remain after `--extra-library-trim`. The Harmony reflection bridge is
  preserved by `scripts/aot-trim/mod-extras-roots.xml` (5 types `preserve="all"`); `0Harmony.dll` is kept only when
  referenced by a mod root.
* **Newtonsoft.Json trimmed** (6,041 hits, 3,512 B smaller AOT; patched by `disable-newtonsoft-dynamic-delegates`):
  4 `MakeGenericMethod` (`FSharpUtils.CreateSeq/CreateMap`, `ImmutableCollectionsUtils.TryBuildImmutableFor*`) and
  28 `MakeGenericType` (`JsonArrayContract`/`JsonDictionaryContract` wrappers, `DefaultContractResolver`,
  `DefaultSerializationBinder`, `CollectionUtils`, `ConvertUtils`). Normal POCO / `List<T>` / `Dictionary<K,V>` mod
  configs use instantiations already referenced by mod/SMAPI IL; exotic immutable/F#/contract-wrapper generic shapes
  could construct an uncompiled instantiation (EE). Late-bound delegates are unconditional after the patch.
* **TMXTile is a reference library** (`mod-extras-library.txt`): trimmed 641 -> 443 members (-198): all `TMXChunk`
  ctors/setters/getters (e.g. `TMXChunk::set_X/Y/Width/Height/XmlTiles/BodyTiles/Tiles`, `decode/encode`, backing
  fields/properties), `TMXData` properties, `TMXMap`-side members etc. Its 4 XmlSerializer hits
  (`TMXParser::.ctor` IL_000b, `Parse` IL_0044, `Export` IL_0038, `TMXTileset::.ctor` IL_000b) are only used when a
  mod loads/exports a `.tmx` asset (`SCore` registers `TMXTile.TMXFormat` at startup, but no current mod uses it).
  Under reflection-only XmlSerializer the trimmed setters/ctors would fail (missing members/ctor). **Medium if a TMX
  mod is baked**: add an ILLink keep-all descriptor for `TMXTile.TMXMap`/`TMXTileset`/`TMXChunk`/`TMXData` etc. (or
  keep TMXTile out of the reference-library list) and retest; not needed for the current NPCMapLocations-only set.
* **ContentReaders / MonoGame**: pass 10 + `ContentReaders.dll` covers all 333 PC XNB reader strings
  (`ContentTypeReaderManager` `Type.GetType(string)` IL_007d and `ReflectiveReader<T>` avoided). A mod XNB with an
  unregistered reader name still falls back to `Type.GetType` (null -> `ContentLoadException`) / `ReflectiveReader<T>`
  (`Activator.CreateInstance` on the reader type) — mod-content-only residual, unchanged by this audit.
* **Old-save migration** (`SaveMigrator_1_6/<>c::<ApplySaveFix>b__3_25` lazy `XmlSerializer(LegacyDescriptionElement,
  {DescriptionElement,Character,Item})`, `MigrateLegacyDescriptionElement` `Deserialize(XmlReader)` IL_0093;
  `SaveMigrator::GetAllMigrators` `Assembly.GetTypes` + `Activator.CreateInstance` IL_0046): only when
  `lastAppliedSaveFix < LatestSaveFix`; new games set `LatestSaveFix` and 1.6.15 saves return early. It uses the same
  reflection reader/writer as save/load (load-fix agent); no new delegate/generic hazard.

---

## 3. Prioritized risk table

Priority = likelihood x proximity for the current single-player pipeline after current patches. None of the audited
sites is High; the active High-severity item (save/load reflection reader) is owned by the load-fix agent and
excluded by scope.

| Priority | Finding / site | Where (evidence) | When reached | Behaviour if unfixed | Current patch coverage | Minimal safe fix / next check |
|---|---|---|---|---|---|---|
| **Medium** | TMXTile trimmed model loses 198 members (setters/ctors) used by its 4 reflection `XmlSerializer` sites | `hazard-fix\...\trimmed\TMXTile.dll` 641->443 members (`memberdiff`); `TMXParser::.ctor` IL_000b, `Parse` IL_0044, `Export` IL_0038, `TMXTileset::.ctor` IL_000b | Mod loads/exports a `.tmx` asset (mod/content path only; current mod set none) | `InvalidOperationException`/NRE in reflection reader/writer (`MissingMethodException`/missing member) | ILLink reference-library trim only; TMXTile not a root | Add `preserve="all"` descriptor for TMXTile serialized model types (or exclude TMXTile from reference libraries) when a TMX mod is baked; bake+probe a TMX mod |
| **Medium** | `BakedMods` `GeneratedApiProxyRuntime::InvokeMethod` `MakeGenericMethod` IL_0109 | `bakedmods-scan.hits.tsv` (1 hit); 16 generated calls in `GeneratedApiProxies.g.cs` pass `genericArguments: null` | Future mod calling a generic method on a proxied API (not reachable today) | `ExecutionEngineException` on uncompiled generic instantiation | BakedMods is root, compiled AOT; branch not taken today | Reject generic API proxies at bake time with diagnostic, or root needed instantiations; keep `getapi-proxies.md` limitations |
| **Low** | 5 delegate registries (`TokenParser`, `GameStateQuery`, `Event.SetupEventCommandsIfNeeded`, `ItemQueryResolver`, `TriggerActionManager`) | symbols 23/23, 115/115, 140/140+54/54, 17/17, 26/26 + wrappers + attrs equal (this doc §2.1-2.5); TokenParser proven hw2 | First dialogue/condition/event/item query/day-start or location change | `TypeInitializationException`/`ExecutionEngineException` if a target/wrapper were uncompiled (none is) | Game DLL is ILLink root (memberdiff 0); `--aot=full` compiles all targets | No code fix. Verify GameStateQuery/Event/ItemQuery/TriggerAction on device/NeXium (§4); optional symbol guard |
| **Low** | `BmFont.FontLoader.Parse` reflection `XmlSerializer(FontFile)` | `BmFont.dll` root 99/99; `FontLoader.Parse` IL_000a/0017; non-English branches `SpriteText.LoadFontData` IL_0079/00a9/00e5/0106/0127/0148; probe OK reflection-only | Selecting Russian/Chinese/Japanese/Korean/Thai language, mod language, or `Options.loadChineseFonts`; **not English default** | `InvalidOperationException`/NRE or EE if FontFile shape fails reflection reader | BmFont root/kept; BCL patch reflection mode works; ContentReaders maps `BmFont.XmlSourceReader` | No code fix. Hardware/NeXium language switch test; optional probe with real `Fonts/Russian.xnb` XML |
| **Low** | `NetRefTypes.ReadType` `MakeGenericType` IL_0041 / `NetRefBase.createType` `Activator.CreateInstance` IL_0097 | `Event/DefaultCommands::LoadActors` IL_04c1/04d6 -> `NetFields.CopyFrom` IL_0016/0039/0052; Child NetRefs only non-generic (`AnimatedSprite`, `MarriageDialogueReference`, `Hat`), ctors compiled. Day end: `NetSynchronizer.sendVar` IL_08a4 (write-only; shared symbols compiled) | Single-player: events with player child age >= 3 (non-generic -> safe); day-end generic write (no MakeGenericType). Generic **read** (`NetLongDictionary<NetList<Item,NetRef<Item>>,..>` value via `NetRefTypes.ReadType` `MakeGenericType`) only via netcode/MP | MP/generic read: `ExecutionEngineException` (uncompiled instantiation) or `InvalidCastException`/`MissingMethodException` | `stub-sdk` removes network; single-player never hits `MakeGenericType` (only `WriteType` at day end) | No code fix for single-player. Document MP unsupported; if MP ever enabled root/precompute NetRef generic instantiations |
| **Low** | `StaticDelegateBuilder.TryCreateDelegate<TDelegate>` data-driven delegate | `MachineDataUtility::GetOutputItem` IL_0089, `Object::CheckForActionOnMachine` IL_025d, `Game1::PerformPassiveFestivalSetup` IL_003d, `Game1.<_newDayAfterFade>` IL_1ad6; shared symbols + wrappers present | Machine with custom `OutputMethod`/interact, passive festival setup/cleanup | Graceful `false` + warning for bad names; EE only if target uncompiled | Root game/mod assemblies compiled; `Type.GetType` unqualified only searches game assembly | No fix; document assembly-qualified names for mod types |
| **Low** | Remaining 23 skipped AOT targets (generic instantiations/wrappers only) | `Stardew_Valley.log` 46311/46334; `Stardew_Valley.o` 46,311 non-`plt_` FUNC symbols; all non-generic defs matched (17,042/17,043 + 1 namer edge) | Only runtime-constructed generic code (MP NetRef) could depend on them | EE if one of the 23 is later reflection-invoked | `--aot=full` covered every non-generic method and all audited targets | No fix now; keep as residual; instrumented mono-aot-cross rerun if MP is enabled |
| **Low** | Newtonsoft trimmed `MakeGenericMethod` (4) / `MakeGenericType` (28) contract wrappers | `mods-trimmed.summary.tsv`; `FSharpUtils`, `ImmutableCollectionsUtils`, `JsonArrayContract`/`JsonDictionaryContract`, `DefaultContractResolver` | Mod config with exotic immutable/F#/custom contract generic shapes | EE for an uncompiled generic instantiation | `disable-newtonsoft-dynamic-delegates` applied by `stage_bake.sh`; POCO/List/Dictionary configs reference their instantiations | No change for current mods; add a config-shape test when baking new mods |
| **Low** | `Sickhead...CreateDelegate` (0 callers), `DebugCommands..cctor` (debug), `ProfanityFilter` (0 callers), `ModContentManager.HandleUnknownFileType` | `sv-scan.hits.tsv`; `calls` xrefs; prior doc §5.4 | Debug console / unknown mod content file only | Debug-only / graceful (`Type.GetType` null -> content error) | Root game compiled; debug console not used on Switch | None |

---

## 4. Suggested next implementation tasks and probes

1. **Host guard (no runtime cost, recommended):** small script in the build/verify tooling that parses the trimmed
   game DLL + `Stardew_Valley.o`/`BmFont.o` `.symtab` (the `aot-delegates` Python scripts are the prototype) and
   asserts: non-`plt_` FUNC symbol count == `Compiled`, every public static method of the 6 registry types has a
   symbol, the 6 delegate-`Invoke` wrapper signatures exist, `OtherNamesAttribute` count is unchanged vs input, and
   the game scan hit list has no new live `Delegate.CreateDelegate`/`MakeGeneric*` site. Run after `stage_aot.sh`.
   *Test:* run against `unified` (must pass with 46,311 symbols) and `hazard-fix` (46,423; both with 23 skipped).
2. **Gameplay scenario probes on hardware/NeXium** (one session, log `ErrorLogs` + `launcher.log`; grep for
   `TypeInitializationException`, `ExecutionEngineException`, `Attempting to JIT`, `Ran out of trampolines`):
   * **T3 dialogue/state:** new game -> talk to an NPC with plain and conditional dialogue (TokenParser already
     proven in hw2; GameStateQuery cctor via conditional `$c` / location action), map transition
     (`Game1.OnLocationChanged` -> TriggerActionManager cctor), check a location condition.
   * **T4 item queries/day start:** check a garbage can, cast the fishing rod, break a geode, open a shop stock
     (ItemQueryResolver cctor); sleep to day 2 so `Game1.OnDayStarted` raises `DayStarted` (after the load fix) —
     day end also exercises `NetSynchronizer.sendVar` -> generic `NetRoot.WriteFull` (`additional_shipped_items`,
     write path only; no `MakeGenericType`).
   * **T5 event:** trigger a day-start/festival event (Event.SetupEventCommandsIfNeeded); if a save with a married
     player + child age >= 3 is available, trigger an event with the player's child (events `loadActors` ->
     `NetFields.CopyFrom` on `Child`; exercises `NetRefTypes.GetType`/`Activator.CreateInstance` non-generic path).
   * **T6 BmFont:** in Options switch language to Russian or Chinese (and, if a mod language pack is baked, that
     language), draw `SpriteText` (or just trigger `Options.loadChineseFonts`); confirm no
     `InvalidOperationException`/`NRE` from `BmFont.FontLoader.Parse`/`ReflectionXmlSerializationReader`. Optional
     host probe: run `bmfontprobe`-style reflection-only parse with the real XML string extracted from
     `Content/Fonts/Russian.xnb` (temp only) — the synthetic `FontFile` probe already passes.
3. **Mods hardening (when such mods are baked):**
   * TMX mod: add an ILLink descriptor keeping the `TMXTile` model types (or move `TMXTile.dll` out of
     `mod-extras-library.txt`), re-stage, and verify the 4 `TMXParser`/`TMXTileset` sites work in reflection-only
     mode; watch `.text` budget (82-module NRO has ~1.31 MiB CALL26 headroom and 0.19 MiB under NeXium's NRO cap).
   * Generic API mod: add a bake-time diagnostic in `StardewMAPI.Nx.Baking` when a proxy member is generic (currently
     all 16 proxies are non-generic), or precompile the needed instantiations and record them in the catalog.
4. **MP (out of scope):** if multiplayer is ever enabled, add precompiled NetRef generic instantiations / a closed
   type table for the known `NetRef<...>` value types and test `NetFields.ReadFull`/`WriteFull`; otherwise document
   single-player only.

---

## 5. Evidence trail

| Item | Path |
|---|---|
| Scratch root | `C:\Users\DreadLord\AppData\Local\Temp\opencode\aot-delegates\` |
| Scanned assembly | `sv-trimmed.dll` (copy of `...\unified\work\build\aot\trimmed\Stardew Valley.dll`, SHA-256 `ab6a3a97...`) |
| Scan outputs | `sv-scan.summary.tsv` (148 hits / 13 categories), `sv-scan.hits.tsv`; `mods-trimmed.summary.tsv` / `.hits.tsv` |
| ELF symbol checks | `elfsyms.py`, `find_skipped3.py`, `check_registry_symbols.py`; inputs `...\unified\work\build\aot\obj\Stardew_Valley.o` (SHA-256 `007abcc7...`), `...\BmFont.o`; `unified\work\build\aot\aot-manifest.json`, `logs\Stardew_Valley.log`, `logs\BmFont.log` |
| Cecil queries | `cecilprobe\` (`attrs`, `memberdiff`, `calls`), `sv-types.txt`, generated IL dumps `tokenparser-cctor.il`, `gsq-cctor.il`, `event-setup.il`, `itemquery-cctor.il`, `triggeraction-cctor.il`, `staticdelegatebuilder.il`, `dialogue-parse.il`, `sprite-loadfont.il`, `sprite-loadfontdata.il`, `netreftypes.il`, `readbase.il`, `netrefbase-readtype.il`, `netrefbase-createtype.il`, `netfields-copyfrom.il`, `loadactors.il`, `savefarmhands.il`, `sendvar.il`, `newday-movenext.il`, `bmfont-fontloader.il`, `bmfont-types.txt`, `bmfont-padding.il`, `othernames-{input,trimmed}.txt` |
| BmFont probe | `bmfontprobe\` (net10.0, real `BmFont.dll` + compat MonoGame; reflection-only `PROBE_OK ... padding=0,2,0,2 spacing=1,1 ... pages=1 chars=2 ... kernings=1 amount=-1`) |
| Prior docs | `aot-runtime-hazards.md` (§1-§9), `xml-save-crash.md` (§6), `xmlserializer-aot.md` (§1, §5.2-5.4), `game-patcher-v2.md` (§1.1, §4, §4.1), `vanilla-nro-bringup-v5.md`, `mod-bake-stage.md`, `mods-link-budget.md` (§1-§2, §7), `stardew-aot-spike.md`, `aot-stage-hardening.md` |
| Hardware evidence | `docs/plans/2026-12-19-initial-plan.md` hardware run 2 (“scripted NPC dialogues work”); `...\bringup-hw1\sd2\launcher.log` (first unhandled exception is `ReflectionXmlSerializationWriter.WriteStructMethod` NRE, no delegate/`TypeInitializationException`); `...\bringup-v5\work\build\patch\game-patch-report.json` (11 passes incl. ContentReaders/add-item); `...\hazard-fix\work\build\aot\` (82-module extras build) |
| Mods evidence | `...\mod-bake\work\build\bake\catalog\GeneratedApiProxies.g.cs` (16 `InvokeMethod(..., genericArguments: null, ...)` calls); `...\hazard-fix\work\build\aot\trimmed\TMXTile.dll` member diff; `scripts\aot-trim\mod-extras-{roots.xml,library.txt,substitutions.xml}` |

No file in the repository was edited except this new document. No commit or push was performed.
