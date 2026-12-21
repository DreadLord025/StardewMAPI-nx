# AOT runtime hazard inventory: dynamic code, reflection and trimming on mono-nx full AOT

**Status (2026-12-20): inventory complete, docs-only.** Static scan (Mono.Cecil 0.11.6) of the desktop
Stardew Valley 1.6.15.24356 assemblies, the stock companion libraries, the `SMAPI_NO_JIT=true` SMAPI build
(commit `c3eaa12`), the 0Harmony stub facade, the baked mod set and Newtonsoft.Json 13.0.4, plus a
trimmed-vs-input comparison against what `scripts/stage_aot.sh` actually AOT-compiles. No code, scripts or
game files were changed; no commit/push. Scratch: `...\Temp\opencode\aot-hazards\`.

**Scan set.** The newest AOT input snapshot on disk: `...\Temp\opencode\mod-link\work\build\aot\inputs\`
(pre-ILLink, copied to `...\aot-hazards\inputs\`) and `...\mod-link\work\build\aot\trimmed\` (post-ILLink,
81 modules, AOT manifest `...\mod-link\work\build\aot\aot-manifest.json`). Snapshot caveat in SS1.4.

---

## 0. TL;DR

**Counts (pre-trim inputs; `Stardew Valley.dll` = patched 1.6.15.24356, SHA-256 `98340d0f...335a6e`).**

| Category (call/ctor sites) | Stardew Valley | GameData | xTile | BmFont | SMAPI (input -> trimmed) | SMAPI.Toolkit | 0Harmony | NPCMapLocations | BakedMods | TMXTile | MonoGame.Framework | Newtonsoft.Json (input -> trimmed) |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `Expression.Compile` / `CompileToMethod` | 8 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 7 -> 0 |
| `System.Reflection.Emit` / `DynamicMethod` / `AssemblyBuilder` | 39 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 111 -> 111 |
| `Delegate.CreateDelegate` / `MethodInfo.CreateDelegate` | 13 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 7 -> 7 |
| `MethodInfo.MakeGenericMethod` | 6 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 1 | 0 | 1 | 4 -> 4 |
| `Type.MakeGenericType` | 5 | 0 | 0 | 0 | 1 -> 0 | 0 | 0 | 0 | 0 | 0 | 0 | 29 -> 28 |
| `Activator.CreateInstance<T>()` (generic) | 10 | 0 | 0 | 0 | 2 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Activator.CreateInstance(Type[, object[]])` | 17 | 0 | 0 | 0 | 2 | 0 | 2 | 0 | 0 | 0 | 3 | 6 -> 2 |
| `Type.GetType(string)` / `Assembly.GetType` / `GetTypes()` | 16 | 0 | 0 | 0 | 1 -> 0 | 0 | 7 | 0 | 0 | 0 | 1 | 20 -> 14 |
| `AppDomain.GetAssemblies()` | 2 | 0 | 0 | 0 | 1 -> 0 | 0 | 2 | 0 | 0 | 0 | 0 | 1 -> 1 |
| `XmlSerializer` ctor / member calls | 8 / 5 | 0 | 0 | 1 / 1 | 0 | 0 | 0 | 0 | 0 | 2 / 2 | 0 | 0 |
| `RegexOptions.Compiled` (ctor with options bit 0x8) | 1 | 0 | 0 | 0 | 0 | 3 -> 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| plain `Regex` call (no `Compiled`) | 18 | 0 | 0 | 0 | 3 | 5 -> 3 | 0 | 0 | 0 | 0 | 4 | 6 -> 2 |
| Newtonsoft.Json calls | 0 | 0 | 0 | 0 | 34 -> 33 | 53 -> 30 | 0 | 6 | 0 | 0 | 0 | (self) |
| `RuntimeFeature.IsDynamicCode*` reads | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 1 (untrimmed JsonTypeReflector) |

**Clean across all 22 scanned inputs (0 hits, searched explicitly):** `calli`; `Marshal.GetFunctionPointer*` /
`GetDelegateForFunctionPointer` (the one historical site, `KeyboardInput.Initialize`, is already a `ret` stub in
the patched `Stardew Valley.dll`); `BinaryFormatter` / `NetDataContractSerializer` / `DataContractSerializer` /
`JavaScriptSerializer` / `System.Text.Json`; direct `XmlReflectionImporter` / `XmlAttributeOverrides`;
`FormatterServices` / `GetUninitializedObject`; `RuntimeHelpers.PrepareMethod`; `DispatchProxy`;
`Assembly.Load*` (only Newtonsoft's `DefaultSerializationBinder`, off the default path); dynamic scripting
(`DynamicExpresso`, Roslyn, IronPython, Jint, NCalc, ClearScript); `TypeDescriptor` / `PropertyDescriptor`
calls in game/SMAPI (only Newtonsoft + MonoGame design-time `TypeConverter`s); `System.ComponentModel` calls in
game/SMAPI (0); `LambdaExpression.CompileToMethod` anywhere; `MakeGenericMethod` in game code outside the dead
`Force.DeepCloner.*` types (0).

**Key conclusions**

1. **No `Expression.Compile` crash class on mono-nx.** mono-nx's BCL is dotnet/runtime .NET 9
   (`xmlserializer-aot.md` SS5.1). In that code base `LambdaExpression.Compile()` / `Expression<T>.Compile()`
   fall back to the managed interpreter (`LightCompiler`) when `RuntimeFeature.IsDynamicCodeSupported` is
   false - **not** `PlatformNotSupportedException` (decompiled .NET 8 and .NET 10 `System.Linq.Expressions.dll`,
   SS2.2). `System.Linq.Expressions.dll` is AOT-compiled 13260/13260. The 8 game `Compile` sites are inside
   `Force.DeepCloner.*`, whose only entry point (`GameRunner.SetInstanceDefaults` -> `DeepClone<object>`) is
   nopped by patch 2, so they are dead; the 6 `MakeGenericMethod` and 4 `MakeGenericType` sites in the same
   types are dead with them.
2. **`RegexOptions.Compiled` is neutralised by the BCL.** The .NET 8/10 `Regex` ctor only runs the emit compiler
   when `RuntimeFeature.IsDynamicCodeCompiled` is true (SS2.3); on mono-nx that is false
   (`xmlserializer-aot.md` probe: `IsDynamicCodeSupported=False IsDynamicCodeCompiled=False`), so the compiled
   flag is ignored and the interpreted runner is used. Game: only `StardewValley.Util.ProfanityFilter..ctor`
   (`RegexOptions` 9 = IgnoreCase|Compiled) has no callers in `Stardew Valley.dll` at all. SMAPI.Toolkit
   `ModScanner..ctor` x3 is trimmed out of the no-JIT build. **No `RegexOptions.Compiled` exists in NPC dialogue,
   events, mail or any reachable game path.**
3. **The real failure mode for reachable hazards is `ExecutionEngineException: Attempting to JIT compile method
   '...' while running in aot-only mode.`** (observed in `bringup-v2\boot-vanilla-v2.log:28` and
   `...\ErrorLogs\NullPlayer_457405637_203180.txt`). It hits when a method or generic instantiation is invoked
   (via `MakeGenericType`, `MakeGenericMethod`, `Activator.CreateInstance`, `Delegate.CreateDelegate`, or a
   reflection-invoked member) that `mono-aot-cross --aot=full` did not compile. `--aot=full` compiles every
   instantiation referenced in a module's IL, which covers every statically-named type in the game and mod roots
   (`content-readers.md`, `stardew-aot-spike.md` SS4); runtime-constructed types from *data* or *network* strings
   are the exposure.
4. **The only runtime generic construction in the game proper is multiplayer netcode**: `Netcode.NetRefTypes.
   ReadType` (`Type.MakeGenericType`, IL_0041), `NetRefTypes.GetType` (`AppDomain.GetAssemblies` +
   `Assembly.GetType(string)`, IL_0016/0024), `NetRefBase<T,TSelf>.createType` (`Activator.CreateInstance(Type)`,
   IL_0097). Call chain: `NetRefBase.readBaseValue`/`writeBaseValue` (IL_0013) -> `ReadType`/`WriteType` ->
   `NetFields.ReadFull`/`WriteFull`/`NetRoot.Clone`/`GameServer.sendAvailableFarmhands`/`NetSynchronizer.sendVar`
   (binary net sync). The XML save/load path does not use it (SS4). Single-player with `stub-sdk`: unreachable.
5. **The save flow's immediate next hazard is not a new reflection site - it is more `XmlSerializer` reflection
   writer work in the same call**: right after `SaveSerializer.Serialize<SaveGame>` (`<getSaveEnumerator>d__94::
   MoveNext` IL_0968) the same state machine calls `SaveSerializer.Serialize<Farmer>` for `SaveGameInfo` (IL_0a80)
   through `SaveGame.farmerSerializer` (`new XmlSerializer(typeof(Farmer), new[]{ typeof(Item) })`). Then the title
   screen reads `SaveGameInfo` back with `SaveSerializer.Deserialize<Farmer>` through the reflection **reader**
   (`ReflectionXmlSerializationReader`, which does a runtime `MakeGenericMethod` + `CreateDelegate` per member,
   SS4.3) and loading reads `Deserialize<SaveGame>`. None of those three is covered by the xml-probe patterns beyond
   a toy graph.
6. **`Delegate.CreateDelegate` static registries are reachable in normal play and are the first "new" sites
   after save/load**: `TokenParser..cctor` + `GameStateQuery..cctor` (first dialogue/mail/buff/recipe text),
   `Event.SetupEventCommandsIfNeeded` (`Event..ctor` IL_00a7, first event), `ItemQueryResolver..cctor` (first
   garbage can / fishing cast / artifact spot), `TriggerActionManager..cctor` (`Game1.OnDayStarted` IL_000a ->
   `TriggerActionManager.Raise`). All are `Type.GetMethods(24)` + `Delegate.CreateDelegate(Type, MethodInfo)` on
   public static methods of the game's own assembly, which is an ILLink root with all members kept
   (SS3.2, SS5.1) and `--aot=full`-compiled, so they are expected to work - but none is exercised until those
   features are reached and each is a one-shot static constructor (a throw poisons the type for the session).
7. **Mitigation gaps found**
   * `disable-newtonsoft-dynamic-delegates` is **not applied** to the Switch AOT inputs: `inputs\Newtonsoft.Json.dll`
     is the stock unpatched net6.0 13.0.4 (SHA-256 `a28c251d...efe05b`, identical to SMAPI's bin copy). It happens
     to be safe because net6.0 `JsonTypeReflector.get_DynamicCodeGeneration()` reads
     `RuntimeFeature.IsDynamicCodeCompiled` (IL_000c) and selects `LateBoundReflectionDelegateFactory` /
     `ReflectionValueProvider` when it is false (SS5.6). Action: apply the pass to the copy staged into
     `aot-inputs` (defence in depth; zero cost) or document the runtime dependency.
   * `--extra-library-trim` **broke the 0Harmony <-> `HarmonyPlanRegistry` reflection bridge**: ILLink removed
     `HarmonyPlanRegistry.CheckRuntimePatch`, `TryGetEntry`, `Entries`, `Reset`, `Count*` and every property setter
     of `HarmonyPatchPlanEntry` from the trimmed `StardewModdingAPI.dll` (they are only reached by reflection from
     0Harmony and Newtonsoft; trimmed `HarmonyPatchPlanEntry` keeps 5 getters, 0 setters and **0 constructors**).
     `0Harmony.dll` is not in the trimmed set at all in the current build (no root references it;
     `patch-plan.json` is `[]`). With a Harmony-using mod: the facade's `HarmonyPlanReflectionFallback.CheckPatch`
     returns `NotPlanned` for every request, so `HarmonyRuntimePatcher.HandlePatch` logs "runtime Harmony patch is
     not supported in this no-JIT build (not planned)" instead of "already applied offline; skipped runtime
     patch" (the offline patch is still in the game IL; only the diagnostic is wrong); and a non-empty plan JSON
     makes `JsonConvert.DeserializeObject<List<HarmonyPatchPlanEntry>>` fail (no ctor) -> caught in
     `LoadFromJson` -> "Failed to parse the baked Harmony patch plan; no patches are registered" + empty plan.
     Today's plan `[]` deserialises without constructing an entry, so nothing fails at startup (SS5.4, SS6).
   * The scanned `mod-link` AOT input snapshot has only **9** GamePatcher passes on `Stardew Valley.dll` (no
     `register-baked-content-readers`, no `ContentReaders.dll` in `aot\inputs`): it predates the pass and would
     regress XNB loading to the pre-v5 failure unless re-staged with `--content-readers` (SS1.4, SS6).
8. **Runtime behaviour facts used below** are grounded in: the NeXium probe (`IsDynamicCodeSupported=False`),
   the bringup-v2 `ExecutionEngineException` log, decompiled dotnet/runtime .NET 8/.NET 10 BCL sources (same source
   tree as the .NET 9 libnx BCL - labelled as inference where it matters), the ILLink log/manifest of this build,
   and the xml-probe source. Anything not directly observed on mono-nx hardware is labelled **[inferred]** or
   **[unverified]**.

---

## 1. Method and inputs

### 1.1 Scanner

`...\Temp\opencode\aot-hazards\scanner\` (`scanner.csproj` net11.0 + Mono.Cecil 0.11.6, `Program.cs`). One CIL
walk over every method body; each `call`/`callvirt`/`newobj`/`ldsfld`/`ldsflda`/`calli` operand is classified by
declaring type + member name and recorded with `assembly | type::method | IL_xxxx | instruction | +-context
instructions` (`-context` around the site, resolving `ldstr` literals and signatures). Commands: `scan` (TSV out),
`dumpil`, `xref` (all references to a substring), `iface` (interface implementors), `fields`, `types`,
`membernames` (for input-vs-trimmed diffs), `strings`, `typerefs`.

```powershell
$exe = "...\aot-hazards\scanner\bin\Release\net11.0\scanner.exe"
& $exe scan out\inputs  inputs\*.dll        # 17 assemblies -> out\inputs.summary.tsv / .hits.tsv
& $exe scan out\trimmed <mod-link trimmed>  # 9 trimmed assemblies -> out\trimmed.*.tsv
```

Category -> pattern map (exact): `expr-compile` = call to `System.Linq.Expressions.*::Compile|CompileToMethod|
CompileDynamic`; `reflection-emit` = any member of `System.Reflection.Emit.*`, `AssemblyBuilder`,
`ModuleBuilder`, `ILGenerator`, `DynamicMethod`, `TypeBuilder`, `MethodBuilder`, `FieldBuilder`, `EnumBuilder`,
`DefineDynamicAssembly`; `delegate-createdelegate` = `System.Delegate|MulticastDelegate|MethodInfo|DynamicMethod::
CreateDelegate`; `make-generic-method` / `make-generic-type` = `MakeGenericMethod` / `MakeGenericType`;
`activator-genericT` / `activator-type` = `System.Activator::CreateInstance` (generic `CreateInstance<T>` vs
`Type` argument overloads); `type-gettype-string` = `System.Type::GetType` and
`System.Reflection.Assembly|Module::GetType(s)`; `xmlserializer-ctor` / `-member` = `XmlSerializer` ctor/other;
`xml-importer` = `XmlReflectionImporter`/`XmlAttributeOverrides`; `runtime-serialization` = any member of
`System.Runtime.Serialization.*`; `regex-compiled` / `regex-call` = `Regex` ctor/factory with an `ldc.i4` carrying
bit 0x8 nearby / all other `Regex.*` calls; `marshal-funcptr` = `Marshal.Get*FunctionPointer*|GetDelegate*`,
`RuntimeMethodHandle.*FunctionPointer`; `componentmodel` = `System.ComponentModel.*Descriptor|TypeConverter|
Convert*`; `runtimefeature` = `RuntimeFeature.get_IsDynamicCode*` (call or field load); `newtonsoft` = any member
of `Newtonsoft.Json.*`; `assembly-load` = `Assembly.Load*`/`AssemblyLoadContext.Load*`; `appdomain` =
`AppDomain.GetAssemblies`/`add_AssemblyResolve`; `unsafe-misc` = `FormatterServices`, `RuntimeHelpers.PrepareMethod`,
`DispatchProxy`, `GetUninitializedObject`; `scripting` = DynamicExpresso / `Microsoft.CSharp.RuntimeBinder` /
Roslyn / IronPython / Jint / NCalc / Jurassic / ClearScript; `calli` = `calli` opcode.

Limitations: this is an IL-pattern inventory, not a data-flow proof. Reachability labels come from call-site
xrefs (`xref`), static-constructor triggers known from the IL (first use of the type/method), and the hardware
log (`bringup-hw1\sd2\*`: vanilla NRO reached Spring 1 Y1 06:00 FarmHouse, crashed at first save). "Executed at
startup/new game" is only asserted where the call chain is evident from IL; otherwise the trigger is named.

### 1.2 Inputs scanned (SHA-256)

| File (`...\mod-link\work\build\aot\inputs\`) | Bytes | SHA-256 | Notes |
|---|---:|---|---|
| `Stardew Valley.dll` | 5,390,848 | `98340d0fe587dd1c45f9bd4d0d6378c9293f3b5709a63dec8454616a22335a6e` | patched 1.6.15.24356, 9 passes (SS1.4) |
| `StardewValley.GameData.dll` | 96,768 | (stock) | 170 types, all kept by ILLink |
| `xTile.dll` | 67,072 | (stock) | 0 hazard hits |
| `BmFont.dll` | 19,968 | (stock) | 10 types, all kept |
| `StardewModdingAPI.dll` | 1,036,288 | `a82cce6e2af27891bbee174e78f958b0f4258901c53bf9397fa538025db89a3e` | no-JIT build, commit `c3eaa12`; trimmed to 642,048 B / 387 types |
| `SMAPI.Toolkit.dll` | 157,184 | - | trimmed to 36,864 B / 46 types |
| `Newtonsoft.Json.dll` | 723,368 | `a28c251dfe36d881e9e2462e171441b8b0ec156fe3f452602c9149b1b9efe05b` | **stock net6.0 13.0.4, not G11-patched**; trimmed to 351,232 B |
| `0Harmony.dll` | 74,752 | `fdf06cc813ea2062a4b1836f5ddf545cccb95eaa3ce780329099c432d6150d51` | facade (c3eaa12); **absent from trimmed set/romfs** |
| `NPCMapLocations.dll` | 161,792 | - | mod root; all 63 types/649 methods kept |
| `BakedMods.dll` | 26,624 | - | generated host/catalog/proxies root; all kept |
| `TMXTile.dll` | 52,224 | - | trimmed 37,376 B |
| `MonoGame.Framework.dll` | 766,976 | - | compat 3.8.6.1; all 616 types kept |
| `Lidgren.Network`, `Steamworks.NET`, `SkiaSharp`, `TextCopy`, `GalaxyCSharp`, `System.Data.HashFunction.*`, `Microsoft.Extensions.DependencyInjection.Abstractions` | - | - | no relevant hits except Lidgren 1 (`Type.GetType("Mono.Runtime")`) and TextCopy 2 (dead clipboard path) |

### 1.3 AOT build facts (`...\mod-link\work\build\aot\aot-manifest.json`, `.log`s)

* 81 trimmed modules, all AOT-compiled (`modulesOk 81`), 281,988/282,786 methods compiled (798 skipped, 0.28 %);
  `Stardew_Valley.log`: `Compiled: 46423/46446` (23 skipped); `StardewModdingAPI.log`: `12842/12844` (1 listed
  failure: `CoreAssetPropagator:PropagateTexture`, missing `Texture2D.CopyFromTexture` in the compat MonoGame);
  `Newtonsoft.Json.log`: `6984/6984`; `BakedMods.log`: `2764/2764`; `NPCMapLocations.log`: `5722/5722`;
  `System.Private.Xml.log`: `14897/14897`; `System.Linq.Expressions.log`: `13260/13260`;
  `System.Text.RegularExpressions.log`: `10339/10347`; `System.Private.CoreLib.log`: `36600/37145`.
* The skipped-target identities are not printed by `mono-aot-cross`; they remain an open residual risk for
  reflection-only targets (test T8 in SS7).
* ILLink (`logs\illink.log`): `--trim-mode link`, roots = 14 game inputs + `BakedMods.dll` + `NPCMapLocations.dll`;
  reference libraries (`scripts/aot-trim/mod-extras-library.txt`): StardewModdingAPI, SMAPI.Toolkit,
  SMAPI.Toolkit.CoreInterfaces, Newtonsoft.Json, TMXTile, 0Harmony, Mono.Cecil* etc.;
  descriptor `scripts/aot-trim/mod-extras-roots.xml` roots only `StardewModdingAPI.Hosting.EmbeddedEntry.Run`;
  substitutions `scripts/aot-trim/mod-extras-substitutions.xml` stub Newtonsoft `DynamicUtils/BinderWrapper.Init`,
  `DataSetConverter`, `DataTableConverter`, `XmlNodeConverter`. 206 warnings (IL2075 77, IL2026 60, IL2067 14,
  IL2070 13, IL2057 10, IL2060 10, IL2072 9, IL2080 3, IL2046 2, IL2091 2, IL2055/IL2059/IL2062/IL2077/IL2090/
  IL2100 1 each), 0 errors.
* **Root assemblies keep 100 % of members** (verified with `membernames` diff: `Stardew Valley.dll` 1,887 types /
  18,367 methods / 12,801 fields / 1,341 properties identical input vs trimmed; GameData 170/539/1,354/194; BmFont
  10/96/43/43; xTile 35/380/96/101; NPCMapLocations 63/649/386/121; BakedMods 17/97/39/25; MonoGame 616/5,662/
  3,047/1,194 all identical). Only the reference libraries shrink: SMAPI 623->387 types (3,881->2,063 methods),
  SMAPI.Toolkit 132->46, Newtonsoft 501->272. **So reflection metadata for game/BmFont/TMXTile?/mod types is
  intact; Trimmed SMAPI family is where reflection-visible members can vanish.**
* Trampoline pools (`scripts/stage_aot.sh` defaults, `aot-trampolines.md` SS9): `ntrampolines=65536` (type 0),
  `nrgctx-trampolines=16384` (type 1), `nimt-trampolines=65536` (type 2), `ngsharedvt-trampolines=4096` (type 3),
  `nftnptr-arg-trampolines=2048` (type 4), `nrgctx-fetch-trampolines=2048`, `nunbox-arbitrary-trampolines=4096`
  (type 5 only with interp). Exhaustion is a fatal `g_error` abort (`Ran out of trampolines of type N in
  'romfs:/System.Private.CoreLib.dll' (limit M)`), not a catchable exception.

### 1.4 Snapshot caveat (`mod-link` inputs vs bringup-v5)

`...\mod-link\work\build\patch\game-patch-report.json` lists **9 applied passes** for `Stardew Valley.dll`
(`disable-local-multiplayer-init`, `disable-deepcloner`, `disable-keyboard-dispatcher`, `disable-process-kill`,
`stub-sdk`, `disable-clipboard`, `switch-controller-glyphs`, `noop-screenshot`, `disable-lz4-compression`; the
Newtonsoft slot is `Skipped` because the raw game dir has no Newtonsoft). `register-baked-content-readers` is
**not** applied in this snapshot and `aot\inputs` has no `ContentReaders.dll`; `Game1..ctor()` has no
`ContentReaderRegistration.Register()` call and the assembly has no `ContentReaders` reference. The hardware
NRO (`bringup-v5\work\build\patch\game-patch-report.json`) has 10 passes including `register-baked-content-readers`.
Hazard counts are identical between the two `Stardew Valley.dll` builds (148 hits, same 13 categories;
`out\v5.summary.tsv` vs `out\inputs.summary.tsv`), so the *hazard inventory* is unaffected, but if the next
modded NRO is staged from a `patch\` directory like the scanned one it will lack the baked XNB readers and
regress content loading. Re-run `stage_patch.sh --content-readers` before staging the modded build.

---

## 2. How each hazard class behaves on mono-nx full AOT

Legend: **SAFE-AOT** = AOT-compatible metadata reflection, works when target code/metadata is AOT-compiled and
preserved; **SAFE-FALLBACK** = BCL/dependency checks `RuntimeFeature.IsDynamicCode*` and takes a managed
fallback on mono-nx; **DEAD** = neutralised/unreachable; **RISK-EE** = can throw
`ExecutionEngineException: Attempting to JIT compile method ... while running in aot-only mode.` if the target
is not AOT-compiled; **RISK-NRE/RISK-OTHER** = other failure mode.

### 2.1 Runtime capability values (observed)

`xmlserializer-aot.md` SS1 (NeXium 0.1.0, mono-nx SDK rel-3 full AOT):
`XMLPROBE_INFO IsDynamicCodeSupported=False IsDynamicCodeCompiled=False appContextSwitchDefined=False`.
`RuntimeFeature.IsDynamicCodeSupported`/`IsDynamicCodeCompiled` are Mono runtime intrinsics. Consequence: every
BCL/dependency branch that keys on these flags takes the non-dynamic path.

### 2.2 `Expression.Compile` -> managed interpreter fallback (SAFE-FALLBACK) [inferred for .NET 9 libnx from .NET 8/.NET 10 decompiles]

Decompiled `System.Linq.Expressions.LambdaExpression` (.NET 8.0.31 and .NET 10.0.12 `System.Linq.Expressions.dll`,
identical logic):

```csharp
public static bool CanCompileToIL => RuntimeFeature.IsDynamicCodeSupported;
public static bool CanInterpret => true;
public Delegate Compile()
{
    if (CanCompileToIL) return LambdaCompiler.Compile(this);
    return new LightCompiler().CompileTop(this).CreateDelegate();
}
public Delegate Compile(bool preferInterpretation)
{
    if (CanInterpret & preferInterpretation) return new LightCompiler().CompileTop(this).CreateDelegate();
    return Compile();
}
```

`Expression<TDelegate>.Compile()` (decompiled .NET 10) has the same `CanCompileToIL` branch. So on mono-nx
(`CanCompileToIL == false`) `Compile()` runs the managed interpreter (`System.Linq.Expressions.Interpreter.*`).
`System.Linq.Expressions.log` in this build reports `Compiled: 13260/13260`, i.e. both `LambdaCompiler` (never
reached at runtime when dynamic code is unsupported) and the interpreter are in the AOT image. `CompileToMethod`
is not used by any scanned assembly. **[inferred]** the libnx .NET 9 sources are the same files; no mono-nx run
of `Expression.Compile` was found in the logs, so whether a specific expression shape would throw from the
interpreter path (e.g. unsupported node types) is unverified. The only game callers are dead DeepCloner code.

### 2.3 `RegexOptions.Compiled` -> ignored when dynamic code is not compiled (SAFE-FALLBACK)

Decompiled `System.Text.RegularExpressions.Regex` (.NET 8 and .NET 10 `System.Text.RegularExpressions.dll`):

```csharp
if (RuntimeFeature.IsDynamicCodeCompiled && (options & RegexOptions.Compiled) != 0)
{
    factory = Compile(pattern, regexTree, options, matchTimeout != InfiniteMatchTimeout);
}
if (factory == null) { factory = new RegexInterpreterFactory(regexTree); }
```

(`[UnconditionalSuppressMessage("AotAnalysis", "IL3050", ... "Compiled Regex is only used when
RuntimeFeature.IsDynamicCodeCompiled is true")]`.) On mono-nx `IsDynamicCodeCompiled == false` -> interpreted
runner; no emit, no failure. `Regex` construction is slower but functionally identical.

### 2.4 Missing AOT code: `MakeGenericType` / `MakeGenericMethod` / `Activator` / `Delegate.CreateDelegate` on uncompiled targets (RISK-EE)

Observed on this runtime (`...\Temp\opencode\bringup-v2\boot-vanilla-v2.log:28`):

```
System.ExecutionEngineException: Attempting to JIT compile method 'void StardewValley.GameRunner:.ctor ()'
while running in aot-only mode. See https://learn.microsoft.com/xamarin/ios/internals/limitations for more information.
```

`mono-nx.md` "Reflection / generics (AOT)": reflection lookups work against metadata, but invoking a method that
was not AOT-compiled works only with the interpreter fallback (not enabled; `--aot=full,static,...`, no `interp`).
`--aot=full` compiles every method of the module plus every generic instantiation referenced from its IL
(`stardew-aot-spike.md` SS4); `full` on `Stardew Valley.dll` -> 46,423/46,446 targets. So:

* A type/method **named statically anywhere** in the game or a mod root (every game class, `NetRef<Inventory>`,
  `NetArray<Item, NetRef<Item>>`, etc.) is compiled -> reflection based construction works (SAFE-AOT).
* A generic instantiation built from a **runtime string** (netcode type names) or an **unreferenced
  value-type/reference-type combination** has no compiled target. Whether Mono's generic sharing (rgctx for
  reference-type args, gsharedvt for value-type args, pools type 1/3) can serve it depends on whether the
  `--aot=full` image contains the shared/gsharedvt variant; when it cannot, the failure is the
  `ExecutionEngineException` above (or a trampoline-pool abort if a pool fills first). Empirically the
  `XmlSerializer` reflection reader's runtime `MakeGenericMethod` helper works for the xml-probe's member types
  (SS4.3), which is the same mechanism; the SaveGame graph is simply larger.

### 2.5 `Activator.CreateInstance<T>()` (SAFE-AOT when the ctor is compiled)

Decompiled .NET 10 `System.Activator.CreateInstance<T>()`:

```csharp
RuntimeType runtimeType = (RuntimeType)typeof(T);
if (!runtimeType.IsValueType) { object source = runtimeType.CreateInstanceOfT(); return Unsafe.As<object, T>(ref source); }
T source2 = default; runtimeType.CallDefaultStructConstructor(ref Unsafe.As<T, byte>(ref source2)); return source2;
```

It is an intrinsic over the concrete `T` (no reflection emit); needs the generic instantiation and `T`'s
parameterless ctor to be AOT-compiled. For game/mod types referenced from compiled IL this is satisfied by
`--aot=full` on the roots. **[inferred]** .NET 9 libnx has the same code (the `CreateInstanceOfT` intrinsic
landed in .NET 8). `Activator.CreateInstance(Type)` / `(Type, object[])` go through
`RuntimeType.CreateInstanceDefaultCtor` / `Invoke` on the ctor `MethodInfo` -> same requirement (ctor compiled).

### 2.6 `Type.GetType(string)` / `Assembly.GetType` / `GetTypes()` (SAFE-AOT with metadata)

Works against loaded assemblies' metadata (mono-nx keeps DLL metadata next to the AOT image). Returns `null` for
names that are wrong/trimmed/missing; callers in game code handle `null` by throwing their own error or
degrading. Risk is *name drift*, not dynamic code. Game assemblies are ILLink roots (all types kept); trimmed
SMAPI/Newtonsoft can lose types (SS5.4, SS5.6).

### 2.7 `Delegate.CreateDelegate(Type, MethodInfo)` (SAFE-AOT when the target method is compiled)

AOT-compatible; binds to the compiled method entry (or a specific trampoline, pool type 0, 65,536 entries).
Works for static methods of roots compiled with `--aot=full`. For `Delegate.CreateDelegate(Type, target, method)`
on instance methods same. No emit needed.

### 2.8 ILLink and reflection

* Root assemblies (`-a`: game inputs, `BakedMods.dll`, mod DLLs): member sets untouched (SS1.3) -> game,
  GameData, BmFont, xTile, MonoGame compat and mod types keep every type/method/field/property for reflection
  and `XmlSerializer`.
* Reference libraries: reachability-based; reflection-only members (Newtonsoft-bound record setters/ctors,
  0Harmony-reflection-bound registry methods) are removed unless a descriptor/substitution preserves them.
  Current gaps: SS5.4 (`HarmonyPlanRegistry`/`HarmonyPatchPlanEntry`), and TMXTile (reference library not a root:
  `TMXParser..ctor`/`Parse`/`Export`, `TMXTileset..ctor` raise ILLink IL2026 "members from serialized types may
  be trimmed"; its `TMXMap`/`TMXTileset` model types live in TMXTile.dll itself, so a TMX-using mod is exposed
  to trim damage; mod path only). `SConfig` setters were kept (23 `set_*` in trimmed, same as input, because
  SCore reads/writes them statically).

---

## 3. `Stardew Valley.dll` hits by category (148 sites, 13 categories; DeepCloner excluded unless noted)

All offsets are IL offsets in the patched assembly (`...\aot-hazards\inputs\Stardew Valley.dll`, identical counts
in `mod-link\...\trimmed\Stardew Valley.dll` and `bringup-v5\...\trimmed\Stardew Valley.dll`).

### 3.1 Dynamic code generation

| Site (type::method) | Call @ IL | Reachable? | Runtime behaviour | Action |
|---|---|---|---|---|
| `Force.DeepCloner.Helpers.ClonerToExprGenerator::GenerateProcessMethod` x1, `GenerateProcessArrayMethod` x3; `DeepClonerExprGenerator::GenerateProcessMethod` x1, `GenerateProcessArrayMethod` x2; `ShallowObjectCloner/ShallowSafeObjectCloner::.cctor` x1 | `LambdaExpression.Compile()` / `Expression<T>.Compile()` (8) | **DEAD** - only caller of `DeepClone` was `GameRunner.SetInstanceDefaults` (IL_0017), nopped by pass `disable-deepcloner`; `SetInstanceDefaults` itself patched (`inputs` IL_0000.. loops the empty `staticDefaults` list). | Would run via interpreter (SS2.2) if ever reached; does not throw. | none (optional G14 strip) |
| same DeepCloner generators | `MethodInfo.MakeGenericMethod` (6), `Type.MakeGenericType` (4) | **DEAD** | same | none |
| `StardewValley.LocalMultiplayer.*` (`GenerateDynamicMethodsForStatics`, `GetStaticFieldsAndDefaults`) | `AssemblyBuilder.DefineDynamicAssembly`/`DefineDynamicModule`/`TypeBuilder`/`ILGenerator`/`DynamicMethod`/`MethodInfo.CreateDelegate(Type)` x3 (39 `reflection-emit` + 3 `delegate-createdelegate`) | **DEAD** - `LocalMultiplayer.Initialize` is `ret` (pass 1); `GenerateDynamicMethodsForStatics`/`GetStaticFieldsAndDefaults` have no other callers (`xref LocalMultiplayer::` shows only `IsLocalMultiplayer(bool)` checks from game code and `Initialize`). `GameRunner.AddGameInstance`/`SaveInstance` static-holder activation already skipped by pass 1. | would throw `PlatformNotSupportedException`/`ExecutionEngineException` if called | none |
| `StardewValley.Util.ProfanityFilter::.ctor(String)` (single-string ctor called at IL_0006 by its array ctor) | `new Regex(pattern, RegexOptions)` @ IL_0034 with preceding `ldc.i4.s 9` (IgnoreCase\|Compiled) | **DEAD in vanilla**: no caller of `ProfanityFilter` anywhere in `Stardew Valley.dll` (`xref ProfanityFilter` shows only its own members; not in SMAPI/NPCMapLocations). | SAFE-FALLBACK if ever called (SS2.3) | none |

Plain `Regex` calls (no `Compiled`): `Event::setUpFestivalMainEvent` (6 `new Regex` + 6 `Regex.Replace`),
`Game1::.cctor` (`asianSpacingRegex`, options 256 = ECMAScript), `Game1::parseText` (`Matches`),
`Utility::SanitizeName` (`Regex.Replace`), `ProfanityFilter::Filter`, `Tests.SyntaxAbstractor::ExtractSyntaxFor`,
`BellsAndWhistles.SpriteText::positionOfNextSpace`. All interpreter-only, SAFE-AOT.

### 3.2 `Delegate.CreateDelegate` (13 sites)

| Site | Call @ IL | Reachable when | Notes | Action |
|---|---|---|---|---|
| `StardewValley.TokenizableStrings.TokenParser::.cctor` | `Delegate.CreateDelegate(Type, MethodInfo)` @ IL_005b | First token parse: `Dialogue::parseDialogueString` -> `TokenParser.ParseText`, `Buff..ctor` IL_0061/0075, `CraftingRecipe..ctor` IL_0196, NPC dialogue/mail/letter text. | scans `TokenParser/DefaultParsers` public static methods by reflection, builds `TokenParserDelegate`. | monitor (test T3) |
| `StardewValley.GameStateQuery::.cctor` | `Delegate.CreateDelegate(Type, MethodInfo)` @ IL_00e5 | First condition check: `Dialogue::parseDialogueString` IL_05b8, `Event::addActor` IL_0056, `Crop::TryGrowGiantCrop` IL_00c7, `FarmAnimal..GetProduceID` IL_0044, `GameLocation`/`Object` data conditions. | `GameStateQuery/DefaultQuery` methods -> `GameStateQueryDelegate` | monitor (test T3) |
| `StardewValley.Event::SetupEventCommandsIfNeeded` | `Delegate.CreateDelegate(Type, MethodInfo)` @ IL_0036 (commands), IL_00f8 (preconditions) | `Event::.ctor` @ IL_00a7 (called for every `Event` object; first scripted event, incl. festivals/intro/day events); also `RegisterCommand`/`TryGetPreconditionHandler`. | `Event/DefaultCommands` + `DefaultPreconditions` public static methods via `Type.GetMethods(24)` + `OtherNamesAttribute` (`GetCustomAttributes`) -> `EventCommandDelegate`/`EventPreconditionDelegate`. | monitor (test T5) |
| `StardewValley.Internal.ItemQueryResolver::.cctor` | `Delegate.CreateDelegate(Type, MethodInfo)` @ IL_0034 | First item query: `GameLocation::TryGetGarbageItem` (garbage cans), `GetFishFromLocationData` (fishing cast), `tryGetRandomArtifactFromThisLocation`/`digUpArtifactSpot`, shop/quest/machine item queries, `Game1` new-day monster/quest rewards. | `ItemQueryResolver/DefaultResolvers` -> `ResolveItemQueryDelegate` | monitor (test T4) |
| `StardewValley.Triggers.TriggerActionManager::.cctor` | `Delegate.CreateDelegate(Type, MethodInfo)` @ IL_00a7 | `Game1::OnDayStarted` IL_000a -> `TriggerActionManager.Raise(...)` (first day start; also `Event.skipEvent` IL_00f7, `Dialogue.parseDialogueString` b__0 IL_000a, `Event/DefaultCommands::Action`). | same pattern -> `TriggerActionDelegate` | monitor (test T4/T3) |
| `StardewValley.Internal.StaticDelegateBuilder::TryCreateDelegate<TDelegate>` | `Type.GetType(string)` @ IL_00db + `GetMethod(name, 60)` @ IL_010c + `Delegate.CreateDelegate(Type, object, MethodInfo)` @ IL_01d5 | Data-driven delegates: `MachineDataUtility::GetOutputItem` IL_0089 (machine output), `Object::CheckForActionOnMachine` IL_025d (machine interact), `Game1::PerformPassiveFestivalSetup` IL_003d, `Game1/<_newDayAfterFade>d__784::MoveNext` IL_1ad6 (passive festival cleanup). | string is `"Type::Method"` split, rewritten to `", Stardew Valley"` when `Game1.GameAssemblyName != "Stardew Valley"` (it is), then `Type.GetType` (metadata lookup in game assembly) -> `GetMethod` -> `Delegate.CreateDelegate`. Failure path returns `false` + message (no exception). | monitor |
| `StardewValley.DebugCommands::.cctor` | `Delegate.CreateDelegate(Type, MethodInfo)` @ IL_0050 | debug console commands only (`DebugCommands` handlers) | `DebugCommandHandlerDelegate` | none (desktop/debug only) |
| `Sickhead.Engine.Util.MemberInfoExtensions::CreateDelegate` | `Delegate.CreateDelegate(Type, MethodInfo)` @ IL_0002 and `(Type, object, MethodInfo)` @ IL_0003 | helper used by `Sickhead` reflection binding (`ReflectionExtensions.TrySetValueFromString` etc., data/parse helpers in `Sickhead.Engine.Util`); no dynamic code. | generic helper over `MethodInfo` | monitor (SAFE-AOT) |
| `StardewValley.LocalMultiplayer::GenerateDynamicMethodsForStatics` | `MethodInfo.CreateDelegate(Type)` @ IL_0213/032c/0445 | **DEAD** (SS3.1) | | none |

### 3.3 Generics, activation, type lookup, assembly scan

**`MakeGenericMethod` (game): 6 sites, all `Force.DeepCloner` (DEAD).**
**`MakeGenericType` (game): 5 sites = 4 `Force.DeepCloner` (DEAD) + 1 `Netcode.NetRefTypes::ReadType` IL_0041.**

| Site | Call @ IL | Reachable when | Behaviour on mono-nx | Action |
|---|---|---|---|---|
| `Netcode.NetRefTypes::ReadType(BinaryReader)` | `Type.MakeGenericType(Type[])` @ IL_0041 | **Multiplayer/netcode binary path only**: `NetRefBase<T,TSelf>.readBaseValue` IL_0013 -> `ReadType` when `Serializer == null`; callers of `ReadFull`/`WriteFull`: `NetFields`, `NetArray`, `NetDictionary.ReadFieldFull/WriteFieldFull`, `NetRoot<T>.Clone`/`CreateConnectionPacket`, `NetSynchronizer.sendVar`, `GameServer.sendAvailableFarmhands`, `NetEvent1Field`. Not on the XML save path. Single player + `stub-sdk`: unreachable. | Runtime-constructed generic `NetRef` types from net strings. Instantiations that also appear in game IL resolve; others hit SS2.4. | none for single player; document MP unsupported |
| `Netcode.NetRefTypes::GetType(string)` | `AppDomain.GetAssemblies` @ IL_0016, `Assembly.GetType(string)` @ IL_0024 | same as above (called from `ReadGenericType` IL_0012) | scans loaded assemblies' metadata; returns `null` -> `InvalidOperationException` (`ReadGenericType` IL_0020) for unknown names | as above |
| `Netcode.NetRefBase<T,TSelf>::createType(Type)` | `Activator.CreateInstance(Type)` @ IL_0097 | same as above (called from `ReadType` IL_0007) | type must be AOT-compiled; anonymous/invalid types throw `InvalidCastException`/`ExecutionEngineException` | as above |

**`Activator.CreateInstance<T>()` (generic, 10) - Netcode/net-field plumbing, all executed in single player at startup/new game (working):**

| Site | Call @ IL | Reachable when | Notes |
|---|---|---|---|
| `Netcode.NetArray<T,TField>::createField` | IL_0000 | constructing NetArrays from save/load/new game | `TField` e.g. `NetRef<Item>`, `NetRef<...>` - instantiations appear in game IL; exercised (new farm worked) |
| `Netcode.NetDictionary<TKey,TValue,TField,TSerialDict,TSelf>::createField` | IL_0000 | dictionary field creation | same |
| `Netcode.NetDictionary<...>::ReadFieldFull` | IL_0000 | `NetFields.ReadFull` (net load/netcode; single-player world load also uses `loadDataToLocations`) | same |
| `Netcode.NetDictionary<...>::set_Item` / `::GetEnumerator` | IL_0017 / IL_0000 | save/load/new game (`Add`, `set_Item`, `GetEnumerator` allocating `TSerialDict`) | executed during new game (x2) |
| `Netcode.NetEvent1<T>::readEventArg`, `NetEvent1Field<T,TField>::readEventArg` / `writeEventArg` | IL_0000 / IL_0000 / IL_0000 | net events (multiplayer message sync) | single player: not serialized over a network |
| `StardewValley.NetSynchronizer::sendVar<T,TField>` | IL_000d | net sync (`NetSynchronizer`) | multiplayer |
| `StardewValley.Network.NetPausableField<T,TField,TSelf>::.ctor` | IL_0001 | field construction (world state) | executed at startup |

**`Activator.CreateInstance(Type[, object[]])` (17):**

| Site | Call @ IL | Reachable when | Type source | Behaviour / action |
|---|---|---|---|---|
| `StardewValley.Game1::CreateGameLocation` | IL_004b | location creation from `Data/Locations` (`CreateLocationData.Type`) - at new game already, later for every new location | `Type.GetType(string)` IL_0013 (type name from data) | game types in metadata, compiled -> SAFE-AOT (worked in new farm) |
| `StardewValley.ItemTypeDefinitions.ToolDataDefinition::CreateToolInstance` | IL_0035 | creating tools from `Data/Tools` (`ToolData.ClassName`) - new-game starter tools | `Assembly.GetType("StardewValley.Tools." + className)` IL_0025 | SAFE-AOT (game assembly is `Tools`' assembly) |
| `StardewValley.SaveMigrations.SaveMigrator::GetAllMigrators(bool)` | IL_0046 | every save load (`SaveMigrator.ApplySaveFixes` IL_0028 -> `GetAllMigrators(true)`) **only if** `Game1.lastAppliedSaveFix < SaveMigrator.LatestSaveFix` (new games set it to `LatestSaveFix`, `Game1.loadForNewGame` IL_0124/0129; fresh 1.6.15 saves skip); old-save loads always run it | `typeof(ISaveMigrator).Assembly.GetTypes()` IL_0015 + `IsAssignableFrom` | 4 migrator classes in game assembly, compiled -> SAFE-AOT; ILLink IL2062 warning informational |
| `StardewValley.Buildings.Building::CreateInstanceFromId` / `::createIndoors` | IL_005e/007c, IL_00ef/0108 | constructing a building from `BuildingData.BuildingType` (placing a building / loading a save with buildings); entering a building interior (`IndoorMapType`) | `Type.GetType(string)` IL_0029 / IL_0036 (data) | SAFE-AOT when type exists; monitor (first building placed) |
| `StardewValley.SpecialOrders.SpecialOrder::GetSpecialOrder` | IL_031d/03f1 | creating a special order from `Data/SpecialOrders` (`ObjectiveData.Type` + "Objective", `RewardData.Type` + "Reward") | `Type.GetType(string)` IL_02f7/03cb | SAFE-AOT; monitor (first special order drawn) |
| `StardewValley.Game1::ResetIslandLocations` | IL_0221/023f | Ginger Island reset (late game) | `Type.GetType`/`GetType()` of existing location | SAFE-AOT |
| `StardewValley.Minigames.MineCart::AddObstacle` | IL_0023 | MineCart minigame obstacle spawn | enum-driven type (game types) | SAFE-AOT; monitor (minigame) |
| `StardewValley.Objects.Trinkets.Trinket::GetEffect` | IL_0066 | first trinket effect (late game items) | `Type.GetType(TrinketData.TrinketEffectClass)` IL_004b | SAFE-AOT; monitor |
| `StardewValley.Enchantments.BaseEnchantment::GetOne` | IL_0006 | cloning an enchantment instance (`Activator.CreateInstance(GetType())`) | own runtime type | SAFE-AOT |
| `StardewValley.GameRunner::SaveInstance` | IL_001a | **DEAD** split-screen only (`force \|\| IsLocalMultiplayer()`; single game instance) | `LocalMultiplayer.StaticVarHolderType` (null) | none |
| `StardewValley.DebugCommands/DefaultHandlers::Monster` | IL_00e8 | debug console `monster` command only | `Type.GetType("StardewValley.Monsters." + name)` IL_004b | none (debug) |
| `Netcode.NetRefBase<T,TSelf>::createType` | IL_0097 | netcode (above) | | none (MP) |

**`Type.GetType(string)` / `Assembly.GetType` / `GetTypes()` (16):** the 14 game-path sites are listed in the
tables above (`CreateGameLocation`, `CreateToolInstance`, `Building` x2, `SpecialOrder` x2, `Trinket`,
`StaticDelegateBuilder`, `NetRefTypes.GetType`, `SaveMigrator.GetAllMigrators`, `LocalMultiplayer` dead,
`DebugCommands` x3 debug-only: `Monster`, `PrintOpenAlInfo` (`Assembly.GetType("Microsoft.Xna.Framework.Audio.
OpenALSoundController")` on MonoGame's assembly), `SdlVersion` (`Assembly.GetType("Sdl")`)). All are metadata
lookups with null handling on the game path; the types live in root assemblies with full metadata.

### 3.4 `XmlSerializer` (8 ctor sites + 5 member-call sites) and `IXmlSerializable`

| Site | Call @ IL | Reachable | Notes | Action |
|---|---|---|---|---|
| `StardewValley.SaveGame::.cctor` | `new XmlSerializer(Type, Type[])` @ IL_0051, 0x0078, 0x00b9, 0x00ed, 0x012e | Type initializer; triggered by first save/load/title-screen read (worker threads: `Game1.InitializeSerializers` is scheduled from `Game1.Initialize` via `DoThreadedInitTask(new ThreadStart(InitializeSerializers))` (`game-patcher-v2.md` SS4.1) and calls `GetSerializer(typeof(Farmer))`/`GetSerializer(typeof(StartupPreferences))`; `Options..ctor` IL_035e calls `GetSerializer(typeof(Options))`) | `saveGame.serializer = XmlSerializer(SaveGame, {Character, GameLocation, Item, Quest, TerrainFeature})`; `farmerSerializer = XmlSerializer(Farmer, {Item})`; `locationSerializer = XmlSerializer(GameLocation, {Character, Item, TerrainFeature})`; `descriptionElementSerializer = XmlSerializer(Quests.DescriptionElement, {Character, Item})`; `legacyDescriptionElementSerializer = XmlSerializer(SaveMigrator_1_6/LegacyDescriptionElement, {DescriptionElement, Character, Item})` | probe shape covered; real graph not (test T1) |
| `StardewValley.SaveSerialization.SaveSerializer::GetSerializer(Type)` | `new XmlSerializer(Type)` @ IL_008b (other branches return the 5 cctors' serializers) | any other root type: `Options` (`Options..ctor` IL_035e), `StartupPreferences` (`Game1.InitializeSerializers` IL_002a; `StartupPreferences.readSettings/writeSettings`), `SerializableDictionary<,>` key/value types (`.cctor` IL_000a/001e), `Quests.DescriptionElement` (`.cctor` IL_000a), `NetRootDictionary<long,Farmer>.Serializer` (`Game1.InitializeSerializers` IL_000f), `NetFarmerRoot..ctor` IL_0011/0012, `GameServer.sendAvailableFarmhands` IL_01c2 | `_serializerLookup` caches by `Type` | SAFE-AOT (reflection importer) |
| `StardewValley.SaveSerialization.Vector2Serializer::.ctor` | base ctor call `XmlSerializer(Type)` @ IL_0021 | `Vector2` in save/options/startup prefs | probe pattern `vector2-subclass` | verified by probe |
| `StardewValley.SaveMigrations.SaveMigrator_1_6/<>c::<ApplySaveFix>b__3_25` (lazy) | `new XmlSerializer(Type, Type[])` @ IL_0037 | **old saves only** (1.6 migration, `ApplySaveFix` IL_2410-242f); skipped for 1.6.15 saves via `lastAppliedSaveFix >= LatestSaveFix` early return at `SaveMigrator::ApplySaveFixes` IL_0018-0022 | `LegacyDescriptionElement` serializer | monitor for old-save import |
| `SaveSerializer::SerializeFast` / `DeserializeFast` | `XmlSerializer.Serialize(XmlWriter\|Stream, object)` @ IL_0003, `Deserialize(XmlReader\|Stream)` @ IL_0002 | all save serialization through `SaveSerializer.Serialize<T>/Deserialize<T>` (`GetSerializer(typeof(T))` + `SerializeFast/DeserializeFast`) | goes to `ReflectionXmlSerializationWriter/Reader` (probe: `Mode == ReflectionOnly` because `!RuntimeFeature.IsDynamicCodeSupported`; `xmlserializer-aot.md` SS5.2) | known writer NRE (other agent) |
| `BmFont.FontLoader::Parse(string)` | `new XmlSerializer(typeof(FontFile))` @ IL_000a, `Deserialize(TextReader)` @ IL_0017 | `StardewValley.BellsAndWhistles.SpriteText::loadFont` IL_0010 (first `SpriteText`: billboard/movie/junimo/festival text) | creates a new serializer per call; `FontFile` is `[XmlRoot("font")]` + `[XmlElement]`/`[XmlAttribute]`/`[XmlArray]`/`[XmlArrayItem]`; probe `simple-attributes` shape passes; BmFont untrimmed (10/96/43/43) | monitor (test T6) |
| `TMXTile.TMXParser::.ctor` / `TMXTileset::.ctor` | `new XmlSerializer(typeof(TMXMap))` @ IL_000b / `typeof(TMXTileset)` @ IL_000b; `Parse`/`Export` @ IL_0011/0044/0038 | **mod path only**: SMAPI registers `TMXTile.TMXFormat` in SCore; only touched if a baked mod loads/exports `.tmx` assets (`IAssetDataForMap`/TMX) | TMXTile is an ILLink **reference library** (not root): trimmed 52,224 -> 37,376 B; ILLink IL2026 warns the serialized members may be trimmed. `TMXMap`/`TMXTileset` live inside TMXTile.dll so this is a real trim exposure | monitor mod path; add descriptor if TMX mods are baked |
| `IXmlSerializable` implementors (game): `StardewValley.SerializableDictionary<TKey,TValue>`, `SerializableDictionaryWithCaseInsensitiveKeys<T>`, `StatsDictionary<T>`, `StardewValley.Inventories.Inventory` | `Inventory.WriteXml` IL_0018 `SaveSerializer.Serialize<Item>`; `Inventory.ReadXml` IL_0011 `Deserialize<Item>`; `SerializableDictionary<,>.WriteXml` IL_0038/0062 `SerializeFast`, `ReadXml` IL_0072/00c7/011b/0145 `Deserialize<int>`/`DeserializeFast` via per-type serializer (`SerializableDictionary<,>..cctor` IL_000a/001e `GetSerializer`) | save/load (Inventory appears in Farmer.items, GameLocation objects/chests, `SaveGame.junimoChest` is `List<Item>` etc.) | recursion into `SaveSerializer.Serialize<Item>` inside the outer writer - this is the frame in the current crash | see SS4 |

`NetRefBase<T,TSelf>` is **not** `IXmlSerializable`; its `Serializer` field is only assigned for `Farmer` and
`DescriptionElement` refs (`NetRefBase<T,TSelf>::serializer` call sites: `Game1.InitializeSerializers` IL_0014,
`NetDescriptionElementRef..ctor` IL_000c/000d, `GameServer.sendAvailableFarmhands` IL_01c7/01da,
`NetFarmerRoot..ctor` IL_0016/0017, `NetRoot.Clone` IL_002c/0031, `NetRootDictionary.Add` IL_0009/000e); its
`serialize`/`deserialize` calls `SaveSerializer.SerializeFast/DeserializeFast(Serializer, MemoryStream, value)`.

---

## 4. Save / load serialization trace (write path, read path, migrators) and what to verify next

### 4.1 Write path (`SaveGame.Save` -> `getSaveEnumerator`)

Stack from the hardware crash (`bringup-hw1\sd2\asdfg_457438077_142000.txt`): `SaveGameMenu.update` ->
`SaveGame.Save()` (`<Save>d__92.MoveNext`, suspends via `<>c__DisplayClass92_0.<Save>b__0` `Task.Run` ->
`getSaveEnumerator`) -> `getSaveEnumerator` `<getSaveEnumerator>d__94::MoveNext`:

1. IL_0107 `new SaveGame()` snapshot (player, farmhands, locations lists built at IL_0131/0141, `locationWeather`,
   `farmerFriendships`, `junimoChest`, ... mapped in IL_00f5..07dd lambdas `<>c.<getSaveEnumerator>b__94_0..6`).
2. IL_0834/0857 opens `<save>_STARDEWVALLEYSAVETMP`; IL_08dd/08ed `MemoryStream mstream1/mstream2`;
   IL_0925 "Saving without compression..."; IL_093e `XmlWriterSettings`; IL_0956 `XmlWriter.Create(mstream1, settings)`;
   **IL_0968 `SaveSerializer.Serialize<SaveGame>(XmlWriter, T)`** -> `GetSerializer(typeof(SaveGame))` returns
   `SaveGame.serializer` (`XmlSerializer(SaveGame, {Character, GameLocation, Item, Quest, TerrainFeature})`) ->
   `SerializeFast` -> `XmlSerializer.Serialize(XmlWriter, object)` -> `ReflectionXmlSerializationWriter`
   (`WriteStructMethod`/`WriteDerivedTypes`/`WriteMember` -> ... -> `Inventory.WriteXml` ->
   `SaveSerializer.Serialize<Item>` -> ... **current NRE**).
3. IL_0985 `mstream1.ToArray()`; IL_09d4 writes bytes to the file; closes.
4. IL_0a04..0a38 opens the `SaveGameInfo` temp file (`SaveGameInfo` @ IL_0834, `_STARDEWVALLEYSAVETMP` @ IL_0857/086d);
   IL_0a6f `XmlWriter.Create`; **IL_0a80 `SaveSerializer.Serialize<Farmer>(XmlWriter, T)`** ->
   `SaveGame.farmerSerializer = XmlSerializer(Farmer, {Item})` -> same reflection writer over the Farmer graph
   (`Farmer.items` `Inventory` -> `Inventory.WriteXml` -> `Serialize<Item>`; `Item` derived types via
   `extraTypes`). **This is the immediate next call after the SaveGame write and is not yet fixed/tested.**
5. IL_0aaf..0b79 rename temp files, move old save to `_old` (backup).

### 4.2 Title-screen save list (read of `SaveGameInfo`)

`StardewValley.Menus.LoadGameMenu::FindSaveGames(string)` -> local functions
`<FindSaveGames>g__TryReadFile|45_0` -> **`TryReadSaveInfo|45_1` IL_000e** (`ldftn
SaveSerializer::Deserialize<Farmer>(Stream)`) -> `SaveSerializer.Deserialize<Farmer>` -> `SaveGame.farmerSerializer`
-> `XmlSerializer.Deserialize(Stream)` -> **`ReflectionXmlSerializationReader`**. Also `TryReadSaveData|45_2`
IL_000e -> `Deserialize<SaveGame>` (used for the selected save preview / swap). Runs for every save in the list
(on Task/worker; probe `background-thread` passed for serializer construction, not for this graph).
The reflection reader is where the runtime generic construction lives (SS4.3).

### 4.3 Reader specifics (the `MakeGenericMethod` inside `System.Private.Xml`)

`ReflectionXmlSerializationReader` (decompiled libnx BCL, `...\xml-probe\ilspy-rxreader.cs`) per member does:

```csharp
MethodInfo method = typeof(ReflectionXmlSerializationReaderHelper).GetMethod("GetSetMemberValueDelegateWithType",
    BindingFlags.Static | BindingFlags.Public);
MethodInfo methodInfo = method.MakeGenericMethod(o.GetType(), type2);          // runtime types (class, member type)
Func<MemberInfo, ReflectionXmlSerializationReaderHelper.SetMemberValueDelegate> func =
    methodInfo.CreateDelegate<Func<MemberInfo, ReflectionXmlSerializationReaderHelper.SetMemberValueDelegate>>();
obj = func(effectiveSetInfo);
```

* `MakeGenericMethod` is called with the runtime member's declaring type and member type - unknown to the AOT
  compiler. The xml-probe nevertheless deserialized `ProbeSave`/`ProbeOptions`/`ProbeSave` graphs (int, string,
  bool, float, double, enum, nullable, `List<T>`, arrays, derived types, `SerializableDictionary`, struct)
  on mono-nx AOT (`XMLPROBE_OK` lines), so the runtime resolves these inflated helper instantiations through
  Mono's generic sharing / gsharedvt (they cannot be individually in the image; `System.Private.Xml.dll`
  compiled 14,897/14,897 including `ReflectionXmlSerializationReaderHelper`). **[inferred]** the mechanism is
  shared generic code (rgctx for reference types, gsharedvt for value types), not per-instantiation AOT output.
* Trim check: the trimmed `System.Private.Xml.dll` (1,652,736 B vs 3,985,920 B full libnx) still contains all 299
  members of `ReflectionXmlSerializationReader`/`Writer`/`ReaderHelper` (diff = 0 missing).
* Extra types per serializer: the reader must resolve derived types passed via `extraTypes` for every
  `Character`/`GameLocation`/`Item`/`Quest`/`TerrainFeature` base-typed member; the writer's `WriteDerivedTypes`
  is where the current crash stack recurses (`WriteStructMethod -> WriteDerivedTypes -> WriteDerivedTypes ->
  WriteStructMethod`). The same dispatch exists on the reader side. Verify real graphs, not toy ones.

### 4.4 Load path (`SaveGame.Load(path)`)

1. `SaveGame::TryReadSaveFile(string, string, out string)` (IL_0000..): `File.ReadAllBytes`, first byte `0x78`
   ('x' = zlib header) -> `new Ionic.Zlib.ZlibStream(stream, CompressionMode.Decompress)` (IL_0086; managed
   DotNetZip, no native zlib), then **IL_0092 `SaveSerializer.Deserialize<SaveGame>(Stream)`** ->
   `SaveGame.serializer` -> reflection reader -> `GameLocation` derived types, `Inventory.ReadXml` ->
   `Deserialize<Item>`, `SerializableDictionary<,>.ReadXml`, `NetRef` member values.
2. `<getLoadEnumerator>d__101::MoveNext` (1,957 instructions; `SaveGame::Load` IL_0000 -> `getLoadEnumerator`):
   `loadDataToFarmer` (IL_00xx; calls `SaveMigrator_1_3::MigrateFriendshipData` IL_01a9), `loadDataToLocations`
   (IL_0742 `SaveMigrator_1_6::ConvertBuildingsToData`), `StandardizeBundleFields` (IL_0535),
   `MigrateFarmhands` (IL_07ed), **IL_1a0f `SaveMigrator::ApplySaveFixes()`**, IL_1a16
   `SaveMigrator_1_4::RecalculateLostBookCount()`, trinket loop IL_1a66.., logging.
3. `SaveMigrator::ApplySaveFixes` IL_0000-0022: if `hasApplied1_3_UpdateChanges` / `hasApplied1_4_UpdateChanges`
   false -> `SaveMigrator_1_3/1_4::ApplyLegacyChanges`; then `if (Game1.lastAppliedSaveFix >=
   SaveMigrator::LatestSaveFix) return;` - **new 1.6.15 saves return here**. Otherwise IL_0028
   `GetAllMigrators(true)` (IL_0015 `Assembly.GetTypes()`, IL_0046 `Activator.CreateInstance(Type)` for each
   `ISaveMigrator`), then for each defined `SaveFixes` value from `lastAppliedSaveFix+1`: `IsDefined` + call
   `ISaveMigrator.ApplySaveFix(SaveFix)` until one returns true. Old saves only: `SaveMigrator_1_6::ApplySaveFix`
   includes the lazy `XmlSerializer(LegacyDescriptionElement, ...)` (`b__3_25` IL_2410-242f) and
   `MigrateLegacyDescriptionElement` (`Deserialize(XmlReader)` IL_0093).
4. `Game1.loadForNewGame` IL_0124/0129 sets `Game1.lastAppliedSaveFix = SaveMigrator.LatestSaveFix` for new games.

### 4.5 Verification list for save/load (in order of when gameplay reaches it)

1. `Serialize<SaveGame>` completes (known NRE fix) - confirm XML file size / no `InvalidOperationException` in
   log, and that `SaveGame.serializer` covered: `locations` (GameLocation derived types), `player`/`farmhands` (Farmer
   -> `Inventory.WriteXml` -> `Serialize<Item>`), `locationWeather` (`SerializableDictionary<string,LocationWeather>`),
   `farmerFriendships`, `mine_permanentMineChanges` (`SaveablePair<int,MineInfo>[]`), `specialOrders` (Quest/DescriptionElement),
   `junimoChest` (`List<Item>`).
2. **Immediately after: `Serialize<Farmer>` / `SaveGameInfo`** (`farmerSerializer = XmlSerializer(Farmer,{Item})`):
   `Farmer.items` (`Inventory` -> `WriteXml` -> `Serialize<Item>`), `Farmer` `NetRef`-backed fields serialized via
   their XML shape, `friendshipData` (`SerializableDictionary<...>`), `dialogueFriends` (`StatsDictionary<T>`),
   `tailoredItems`/`cookingRecipes` etc. dictionaries (`SerializableDictionaryWithCaseInsensitiveKeys<T>`).
3. Day end / next day save (same two `Serialize<...>` calls again with a larger graph: crops, objects, fences,
   animals, buildings, `TerrainFeature` derived types); plus `Game1::OnDayStarted` -> `TriggerActionManager.Raise`
   (`TriggerActionManager..cctor`).
4. Return to title / reopen load list: `LoadGameMenu.FindSaveGames` -> `Deserialize<Farmer>` (reflection reader +
   `Inventory.ReadXml` -> `Deserialize<Item>`) for the saved file; check for `ExecutionEngineException`/NRE in
   `ReflectionXmlSerializationReader`.
5. Load the save: `Deserialize<SaveGame>`; `loadDataToFarmer`/`loadDataToLocations`; `ApplySaveFixes` early-out;
   check no `MissingMethodException`/`TypeLoadException` in `SerializableDictionary<,>.ReadXml`.
6. Old-save compatibility (optional): a 1.5/1.6.0-era save exercises the migrators, `GetAllMigrators`
   (`Assembly.GetTypes` + `Activator.CreateInstance`), `LegacyDescriptionElement` `XmlSerializer` and
   `MigrateLegacyDescriptionElement`.

---

## 5. Other assemblies

### 5.1 `StardewValley.GameData.dll`, `xTile.dll` - 0 hits
No dynamic code, reflection, serializers or regex in either (`scan` summary: 0 hits in 0 categories; 170 and 35
types, all members kept by ILLink).

### 5.2 `BmFont.dll` (2 hits) and `TMXTile.dll` (4 hits)
See SS3.4 rows (`BmFont.FontLoader::Parse` XmlSerializer; `TMXTile.TMXParser`/`TMXTileset`). BmFont: root assembly,
10 types/96 methods/43 fields/43 props identical trimmed. TMXTile: reference library, trimmed 52,224 -> 37,376 B,
604/604 compiled, ILLink IL2026 x4.

### 5.3 MonoGame compat `MonoGame.Framework.dll` (29 hits) and `Lidgren.Network.dll` (1)

| Site | Call @ IL | Reachable | Behaviour / action |
|---|---|---|---|
| `Microsoft.Xna.Framework.Content.ContentTypeReaderManager::LoadAssetReaders` | `Type.GetType(string)` IL_007d (after `PrepareType` IL_0071; `typeCreators.TryGetValue` IL_004b first) | every XNB load, *if the reader type name is not pre-registered* | registered creator wins at IL_004b-005c; otherwise `Type.GetType` (name from XNB header, regex-normalised) and on null throws the "PublishAot ... reflection-based serializer" `ContentLoadException` (IL_0087) - **this is exactly what `register-baked-content-readers` prevents** (SS6). With the pass: reader-table names hit `typeCreators` (333/333 mapped per `content-readers.md`). |
| `ContentTypeReaderManager::PrepareType` | `Regex.Replace` x2 IL_002b/0051 | only on the unregistered path | interpreter-only, fine |
| `ContentTypeReaderManager::LoadAssetReaders` (rest) | `Activator.CreateInstance(readerType)` / `GetDefaultConstructor` via `ReflectiveReader<T>` (`ReflectiveReader<T>::Read` `Activator.CreateInstance(Type)` IL_0037) | if an XNB references a reader type not registered | `ReflectiveReader<T>` is the reflection fallback for content types without a reader: `Activator.CreateInstance(Type)` + property/field reflection; would work only for AOT-compiled types; avoid by keeping readers registered |
| `ContentManager::ReloadGraphicsAssets` | `MethodInfo.MakeGenericMethod(Type[])` IL_0070 | graphics-device reset/reload (`ContentManager.ReloadContent` / GraphicsDevice reset event) - not triggered on Switch in normal play | monitor; `ContentManager.ReloadGraphicsAssets` on the AOT-compiled `ContentManager<AssetType>` instantiations built statically |
| `Design.VectorConversion::ConvertToFromVector4` IL_00bf, `Graphics.VertexDeclaration::FromType` IL_0032 | `Activator.CreateInstance(Type)` | design-time/custom-vertex reflection helpers; not called by game | DEAD |
| `Design.*TypeConverter` (20 `componentmodel` hits) | `TypeConverter` base calls | design-time only | DEAD |
| `MonoGame.Framework.Utilities.FileHelpers::TrimPath` IL_004d/005f | `Regex.Replace` | asset-name normalisation | interpreter-only |
| `Lidgren.Network.NetUtility::.cctor` IL_0005 | `Type.GetType("Mono.Runtime")` | Lidgren init (multiplayer) | returns the Mono runtime type; harmless |

### 5.4 SMAPI no-JIT engine (`StardewModdingAPI.dll`, input 44 hits / trimmed 40 hits; trimmed AOT 12,842/12,844)

Trimmed hits: `activator-genericT` 2, `activator-type` 2, `regex-call` 3, `newtonsoft` 33. Removed by
`--extra-library-trim`: `AppDomain.GetAssemblies` in `AssemblyLoader::ResolveAssembly` (AssemblyResolve
subscription compiled out under `SMAPI_NO_JIT`), `ReplaceReferencesRewriter::Handle` `MakeGenericType` (offline
rewriter, unreachable at runtime under no-JIT because `AssemblyLoader.Load` throws `NotSupportedException`),
`RewriteHelper::GetCSharpType` `Type.GetType` (offline rewriter). Those three are DEAD.

| Site (trimmed SMAPI) | Call @ IL | Reachable | Runtime behaviour / action |
|---|---|---|---|
| `StardewModdingAPI.Framework.SCore::TryLoadModEntry` | `Activator.CreateInstance(Type)` @ IL_00bf | startup, per baked mod (`entry.ModType` of `NPCMapLocations`, mod root compiled 5,722/5,722) | ctor compiled -> SAFE-AOT. `ModType` comes from the generated catalog (root) |
| `StardewModdingAPI.Framework.ModHelpers.ModHelper::ReadConfig<TConfig>` | `Activator.CreateInstance<TConfig>()` @ IL_0019 | mod calls `Helper.ReadConfig<TConfig>()` (e.g. `NPCMapLocations` config) when config file is absent / deserialises to null | generic instantiation `ReadConfig<ModConfig>` is referenced in NPCMapLocations root IL; `.ctor` of `ModConfig` compiled -> SAFE-AOT (SS2.5) |
| `StardewModdingAPI.Framework.Singleton<T>::.cctor` | `Activator.CreateInstance<T>()` @ IL_0000 | SMAPI singletons (`Singleton<...>` static instances) | types statically referenced; SAFE-AOT |
| `StardewModdingAPI.Framework.ContentManagers.ModContentManager::HandleUnknownFileType` | `Activator.CreateInstance(Type)` @ IL_0029 | a mod loads a content file whose type is not mapped (e.g. unknown extension resolved to a type) | type from mod content path; ILLink IL2067; if type not compiled -> RISK-EE; otherwise SAFE-AOT. `ModContentManager.LoadRawImageData` (SkiaSharp PNG) is the known separate native blocker |
| `Framework.Serialization.RectangleConverter::ReadString` IL_0015; `Internal.ExceptionHelper::SimplifyExtensionMessage` IL_000b; `Translation::FormatText` IL_0031 | `Regex.Match/Replace` (no `Compiled`: options 1 = IgnoreCase) | JSON config rectangle parsing; exception formatting; translation `{{token}}` | SAFE-AOT |
| `newtonsoft` 33 calls (`JsonConvert.DeserializeObject<SConfig>`, `PopulateObject`, `SerializeObject`, `JToken.ToObject<T>`, `HarmonyPlanRegistry.LoadFromJson`, `JsonSettingsWrapper.*`, `ModMessageReceivedEventArgs.ReadAs<TModel>`, `SMultiplayer.BroadcastModMessage`) | `Newtonsoft.Json.*` | startup (`ReloadSettings` SConfig; `HarmonyPlanRegistry.LoadFromJson("[]")`), mod config read/write (`JsonHelper`), mod messages | LateBound/ReflectionValueProvider because `IsDynamicCodeCompiled == false` (SS5.6); mod config types are roots (all kept) -> SAFE-AOT. The ILLink IL2026 warnings on these call sites flag that SMAPI types reached only by this reflection (e.g. `HarmonyPatchPlanEntry`) lose members when SMAPI is trimmed (SS5.4) |

**Trimming finding (Harmony bridge):** the trimmed `StardewModdingAPI.dll` keeps `EmbeddedEntry.Run`,
`IBakedModCatalog`/`IBakedHarmonyPlanProvider`/`IBakedProxyProvider`, `BakedApiProxyRegistry.Register/TryCreate`,
`HarmonyPlanRegistry.SetDiagnosticSink/Load/LoadFromJson/GetSummary/WriteDiagnostic` and the
`HarmonyPlanRegistry/<>c` lambdas used by `GetSummary`, but **drops** `HarmonyPlanRegistry.TryGetEntry`,
`CheckRuntimePatch`, `Entries`, `CountApplied`, `CountUnsupported`, `CountSkipped`, `Reset`, and the enum
`HarmonyRuntimePatchResult`; `HarmonyPatchPlanEntry` keeps only getters `ModId`, `Target`, `Kind`, `Status`,
`EffectiveOwner` (**no setters, no constructors, no other properties** - input has 14 properties, 13 setters, a
parameterless ctor and a copy ctor). Cause: those members are reached only from `0Harmony.dll` via
`HarmonyPlanReflectionFallback` (`Type.GetType("StardewModdingAPI.Hosting.HarmonyPlanRegistry, StardewModdingAPI")`
IL_0006, `assembly.GetType("...HarmonyPatchStatus")` IL_0043/00aa/003c, `GetMethod("CheckRuntimePatch")` IL_0387,
`GetProperty("Entries")` IL_0394/0407, `entryType.GetProperty("Status"/"ModId"/...)`) and from Newtonsoft
(reflection), neither visible to ILLink. Consequences when a Harmony-using mod is baked:
`HarmonyPlanReflectionFallback.CheckPatch` returns `NotPlanned` for every request, so
`HarmonyRuntimePatcher.HandlePatch` logs "runtime Harmony patch is not supported in this no-JIT build (not
planned)" instead of "already applied offline; skipped runtime patch" (the offline-applied patch still runs; the
diagnostic is wrong); and `HarmonyPlanRegistry.LoadFromJson(json)` with a non-empty array throws inside
`JsonConvert.DeserializeObject<List<HarmonyPatchPlanEntry>>` (no ctor to instantiate) -> caught by `LoadFromJson`
-> diagnostic "Failed to parse the baked Harmony patch plan; no patches are registered" + empty plan. Today's
`patch-plan.json` is `[]`, so no entry is constructed and startup succeeds; `0Harmony.dll` is not in the trimmed
set/romfs at all because no root references it. Fix: add to
`scripts/aot-trim/mod-extras-roots.xml` a keep-all for `StardewModdingAPI.Hosting.HarmonyPlanRegistry`,
`HarmonyPatchPlanEntry`, `HarmonyPatchKind`, `HarmonyPatchStatus`, `HarmonyRuntimePatchResult` (or exclude the
`Hosting` namespace from trimming).

### 5.5 0Harmony facade (`0Harmony.dll`, 11 hits; 74,752 B; absent from trimmed set)

| Site | Call @ IL | Reachable | Notes |
|---|---|---|---|
| `HarmonyLib.AccessTools::.cctor` | `Type.GetType("Mono.Runtime")` @ IL_001b | facade load | detection only (`IsMonoRuntime`); metadata lookup |
| `HarmonyLib.AccessTools::TypeByName` | `Type.GetType(name, false)` @ IL_000d then assembly scan (`<AllAssemblies>d__11::MoveNext` `AppDomain.GetAssemblies` IL_001d, `GetTypesFromAssembly` `Assembly.GetTypes` IL_000c) | mod code calling `AccessTools.TypeByName`/`TypeByName`-based helpers | SAFE-AOT with metadata; game/mod roots kept |
| `HarmonyLib.AccessTools::CreateInstance(Type)` | `Activator.CreateInstance(Type)` @ IL_0030 | mod code calling `AccessTools.CreateInstance` | requires ctor compiled |
| `HarmonyLib.AccessTools::GetDefaultValue(Type)` | `Activator.CreateInstance(Type)` @ IL_0022 | struct defaults for patch arg filling | value types |
| `HarmonyLib.HarmonyPlanReflectionFallback::*` | `Type.GetType(..., false)` IL_0006; `GetAssemblies` IL_0016; `Assembly.GetType` IL_0043/00aa/003c | every `Harmony.Patch`/plan check in the facade | see trimming finding (SS5.4) |

The facade has 0 `Reflection.Emit`/`DynamicMethod`/`Expression`/`MakeGeneric*`/`Assembly.Load` sites
(`harmony-stub-facade.md`), so it is AOT-safe apart from the trimmed reflection target above.

### 5.6 Newtonsoft.Json 13.0.4 (unpatched net6.0 build; input hits: expr-compile 7, emit 111, Delegate 7, MGM 4, MGT 29, activator 6, appdomain 1, assembly-load 1, componentmodel 18, runtime-serialization 27, runtimefeature 1, regex 6, type-gettype 20, newtonsoft 10,203; trimmed: 6,199 hits, 13 categories)

**Is the unpatched build safe on mono-nx?** On the net6.0 build the decision is runtime-gated:

* `JsonTypeReflector::get_DynamicCodeGeneration()`: `RuntimeFeature.get_IsDynamicCodeCompiled()` cached in
  `Nullable<bool>` (IL_000c), returns it.
* `JsonTypeReflector::get_ReflectionDelegateFactory()`: branches -> `DynamicReflectionDelegateFactory.get_Instance()`
  (IL_0007) vs `LateBoundReflectionDelegateFactory.get_Instance()` (IL_000d).
* `DefaultContractResolver::CreateMemberValueProvider(MemberInfo)`: `get_DynamicCodeGeneration()` (IL_0001) ->
  `new DynamicValueProvider` (IL_0009) vs `new ReflectionValueProvider` (IL_0012).

mono-nx probe: `IsDynamicCodeCompiled=False` -> late-bound + reflection value provider; `DynamicValueProvider`/
`ExpressionValueProvider`/`ExpressionReflectionDelegateFactory`/`DynamicReflectionDelegateFactory` are not on the
default path (only reached if a caller constructs them explicitly; `ExpressionValueProvider.GetValue/SetValue`
would call `ExpressionReflectionDelegateFactory.get_Instance()` -> interpreter fallback, not a crash).
`ConvertUtils.TryConvertInternal` and `JsonSerializerInternalWriter.TryConvertToString` call
`TypeDescriptor.GetConverter(type)` (SS5.3 group) - reflection over metadata; `System.ComponentModel.TypeConverter.dll`
is in the trimmed set (103,936 B). Trimming substitutions stub `DynamicUtils/BinderWrapper.Init`, DataSet/DataTable
and XmlNode converters; `dynamic`/DLR in a mod would need `Microsoft.CSharp` (not linked; out of scope).
**Recommendation:** the `disable-newtonsoft-dynamic-delegates` pass should still be applied to the copy of
Newtonsoft.Json.dll staged into the AOT inputs (see SS6) so correctness does not depend on the runtime flag.

### 5.7 Baked mod (`NPCMapLocations.dll`, 6 hits) and `BakedMods.dll` (1 hit)

* `NPCMapLocations.Framework.ModCustomizations::LoadCustomLocations` IL_002c/0039 and `LoadCustomNpcs`
  IL_0055/0062/008e/00a4: `JObject.GetValue(string)` + `JToken.op_Explicit` (string) - Newtonsoft LINQ parsing of
  JSON files; no reflection/dynamic code. SAFE. No other hazard hits (no regex, no MakeGeneric*, no Type.GetType,
  no XmlSerializer). No Harmony usage (`patch-plan.json` = `[]`).
* `BakedMods.dll` (root, 2,764/2,764 AOT): `StardewMAPI.Nx.Baked.GeneratedApiProxyRuntime::InvokeMethod` IL_0109
  `MethodInfo.MakeGenericMethod(genericArguments)` (when `genericArguments.Length > 0`; ILLink IL2060/IL2070
  warnings). All 16 `InvokeMethod(...)` calls in the generated `GeneratedApiProxies.g.cs` pass `null`
  genericArguments today, so the site is **not reachable with the current baked mod set**. Latent risk for a mod
  that calls a generic method on a proxied API: the proxy resolves the generic method definition by
  `FindMethod` (`Type.GetMethods` IL, reflection over the provider type - provider types are game/SMAPI roots)
  and then `MakeGenericMethod(types)`. If the instantiation is not AOT-compiled -> SS2.4. Action: bake-time
  reject/document generic API methods, or root the needed instantiations.

---

## 6. Mitigation matrix (does the mitigation cover the hits?)

| Mitigation | Intended hazard | Coverage on the scanned inputs | Verified on device? | Gaps / action |
|---|---|---|---|---|
| `register-baked-content-readers` (pass 10, `ContentReaders.dll` + `Game1..ctor` call) | `ContentTypeReaderManager.LoadAssetReaders` `Type.GetType(readerName)` IL_007d and `ReflectiveReader<T>`/ctor path for every XNB | Covers the `Type.GetType` and reader-ctor reflection for all 333 reader strings in the PC content (323 registered, 10 built-in; `content-readers.md`); bringup-v5 hardware loaded content through it | Yes for vanilla (bringup-v5/hw1 reached in-game) | **Not applied in the scanned `mod-link` AOT input snapshot** (9 passes, no `ContentReaders.dll`): re-stage with `stage_patch.sh --content-readers`. A mod XNB with an unregistered reader name still reaches `Type.GetType` + `ReflectiveReader<T>` |
| `disable-newtonsoft-dynamic-delegates` (G11, `Newtonsoft.Json` target) | Newtonsoft `Expression.Compile`/`DynamicMethod`/`DynamicValueProvider` | **Not applied** to `inputs\Newtonsoft.Json.dll` (stock SHA `a28c251d...`; `stage_bake.sh` copies SMAPI's bin copy into `aot-inputs`; the patch pass is only executed by GamePatcher on a directory that contains Newtonsoft, which the bake flow does not run for aot-inputs). Runtime safe anyway because net6.0 `JsonTypeReflector.get_DynamicCodeGeneration()` -> `IsDynamicCodeCompiled == false` -> `LateBound`/`ReflectionValueProvider` | No (only desktop x64 round-trip in `game-patcher-v2.md`) | Apply the pass to the staged copy (or add a bake step) so the selection is unconditional; keep `mod-extras-substitutions.xml` for `DynamicUtils/BinderWrapper.Init` |
| `disable-local-multiplayer-init` + `disable-deepcloner` (+ `AddGameInstance` skip) | `LocalMultiplayer` 39 `Reflection.Emit` sites + `Force.DeepCloner` 8 `Expression.Compile` + 6 `MakeGenericMethod` + 4 `MakeGenericType` | Applied (patched IL: `LocalMultiplayer.Initialize` = `ret`; `SetInstanceDefaults` no DeepClone call; `DeepClone` call count 0 outside DeepCloner) -> 39+3 and 22 sites unreachable | Reach past startup on device (new game) implies the calls no longer execute | Dead methods remain in the AOT image; optional strip; no runtime risk |
| `stub-sdk` / `disable-clipboard` / `disable-keyboard-dispatcher` / `noop-screenshot` / `disable-lz4-compression` / `disable-process-kill` | P/Invoke + dynamic function pointers (`KeyboardInput` `Marshal.GetFunctionPointerForDelegate`, TextCopy `MakeGenericMethod`, `Sdl` `Assembly.GetType`, SkiaSharp) | Applied; `scan` finds 0 `marshal-funcptr` and 0 sites in `KeyboardInput`/`DesktopClipboard`/`takeMapScreenshot` | Yes (booted) | TextCopy's `MakeGenericMethod` (2) is in `TextCopy.dll` but `DesktopClipboard` no longer calls it (dead) |
| 0Harmony stub facade + `--extra-library-trim` | Harmony `DynamicMethod`/emit; interface proxies (`InterfaceProxyFactory` compiled out; `NoJitInterfaceProxyFactory` + `BakedApiProxyRegistry`) | Facade has 0 emit/Expression sites. **But** `--extra-library-trim` dropped `HarmonyPlanRegistry.CheckRuntimePatch`/`Entries`/`TryGetEntry` + `HarmonyPatchPlanEntry` setters that the facade reads by reflection; `0Harmony.dll` not in trimmed set today | No (no Harmony mod baked; plan `[]`) | Add ILLink descriptor keep-all for `StardewModdingAPI.Hosting.HarmonyPlanRegistry`, `HarmonyPatchPlanEntry`, `HarmonyPatchKind`, `HarmonyPatchStatus`, `HarmonyRuntimePatchResult`; re-test with a Harmony mod |
| `XmlSerializer` ReflectionOnly path (BCL, no game patch) | `XmlSerializer` dynamic assembly / `TempAssembly` / `XmlSerializationILGen` | Works for probe shapes and for serializer construction; writer NRE on real `SaveGame` graph being fixed (other agent); reader path (`MakeGenericMethod` helper) proven only on toy graph. Trimmed `System.Private.Xml.dll` keeps all 299 ReflectionXmlSerialization* members | Partly (probe + new-game serializers constructed on device) | Verify real `SaveGame`/`Farmer`/`GameLocation` graphs on write, title-list read and load (SS4.5 / tests T1-T2) |
| ILLink roots (`-a` game inputs + mods) | metadata loss for reflection/serialization | Root member counts byte-identical input vs trimmed (SS1.3): game, GameData, BmFont, xTile, MonoGame, mods, BakedMods all fully kept | n/a | Keep game/BmFont/mod assemblies as roots; never move them to the reference-library list |
| Trampoline pools (`ntrampolines=65536`, `nrgctx=16384`, `nimt=65536`, `ngsharedvt=4096`, ...) | trampoline exhaustion abort | Raised from mono defaults; `aot-trampolines.md` SS9 | IMT fix is in the hardware build (new game works); not re-exhausted yet | Monitor for `Ran out of trampolines of type N ...` in logs; map N via `aot-trampolines.md` SS1 and raise via `AOT_TRAMPOLINE_OPTIONS` |
| `aot-trim/mod-extras-substitutions.xml` | Newtonsoft optional converters pulling BCL (DataSet/XmlNode/DLR) | Stubs `DynamicUtils/BinderWrapper.Init`, DataSet/DataTable/XmlNode converters; `Microsoft.CSharp` not linked | Build-time (trimmed 501->272 types) | A mod using `dynamic` against `JObject` will fail (documented limitation) |

---

## 7. Prioritized risk table (top 10) and next verification tests

Priority = likelihood x proximity to the next hardware session after the save-writer fix. "Expected failure" is
what the runtime would raise per SS2.

| # | Risk (hazard class) | Where (evidence) | When reached | Expected failure on mono-nx | Confidence | Next test |
|---|---|---|---|---|---|---|
| 1 | Reflection **writer** on `SaveGameInfo` = `Farmer` graph with `extraTypes` `Item` (`WriteDerivedTypes`, `Inventory.WriteXml` -> `Serialize<Item>`) | `SaveGame/<getSaveEnumerator>d__94::MoveNext` IL_0a80 `Serialize<Farmer>`; `SaveGame.farmerSerializer` = `XmlSerializer(Farmer,{Item})` (`SaveGame..cctor` IL_0078) | In the same first-save action, immediately after `Serialize<SaveGame>` succeeds | same `InvalidOperationException`/NRE in `ReflectionXmlSerializationWriter.WriteStructMethod` if the fix is narrower than the general derived-type/IXmlSerializable writer path | High | T1 + T2: re-run first save; confirm both `SaveGame` and `SaveGameInfo` written; desktop ReflectionOnly rehearsal of `Serialize<Farmer>` |
| 2 | Reflection **reader** on `SaveGameInfo` (`Deserialize<Farmer>`) when the title screen lists saves / `FindSaveGames` | `LoadGameMenu.<FindSaveGames>g__TryReadSaveInfo\|45_1` IL_000e; `ReflectionXmlSerializationReader` `MakeGenericMethod(o.GetType(), memberType)`+`CreateDelegate` per member (SS4.3) | First return to title or reopen load list after a save exists | `ExecutionEngineException` (missing instantiation of `ReflectionXmlSerializationReaderHelper.GetSetMemberValueDelegateWithType`) or NRE/`InvalidOperationException` in the reader on the real `Farmer` graph; probe only proves toy types | Medium-High | T1 (desktop forced ReflectionOnly) + T2: save, exit to title, re-enter Load menu |
| 3 | Reflection **reader** on `SaveGame` load (`Deserialize<SaveGame>`) incl. `GameLocation` derived types, `Inventory.ReadXml`, `SerializableDictionary<,>.ReadXml`, zlib branch | `SaveGame::TryReadSaveFile` IL_0092; `getLoadEnumerator::MoveNext` IL_1a0f `ApplySaveFixes` | First load of the saved game | same as #2 on the larger graph; also `Ionic.Zlib.ZlibStream` path if the file is zlib-compressed (first byte 0x78) | Medium-High | T1 + T2: load the save; capture first exception frame |
| 4 | First-dialogue static registries: `TokenParser..cctor` (`Delegate.CreateDelegate` IL_005b), `GameStateQuery..cctor` (IL_00e5) | `Dialogue::parseDialogueString` (`TokenParser.ParseText`, `GameStateQuery.CheckConditions` IL_05b8); `Buff..ctor`; `CraftingRecipe..ctor` | First NPC dialogue, mail/letter, buff, recipe text (day 1-2) | `TypeInitializationException` wrapping `ExecutionEngineException`/`ArgumentException` from `Delegate.CreateDelegate` if any target method is not compiled or attribute scan fails; one-shot per process | Low-Medium (methods are in the root game assembly, compiled) | T3: talk to an NPC / read mail on device; watch log for `TypeInitializationException` |
| 5 | First `Event`: `Event.SetupEventCommandsIfNeeded` (`Delegate.CreateDelegate` IL_0036/00f8, `GetCustomAttributes(OtherNamesAttribute)`) via `Event..ctor` IL_00a7 | `Event::SetupEventCommandsIfNeeded` | First scripted event (intro/festival/day event) | same as #4 in `Event..ctor` -> `TypeInitializationException` | Low-Medium | T5: trigger an event (festival, sleep to a day with a cutscene) |
| 6 | First item query: `ItemQueryResolver..cctor` (`Delegate.CreateDelegate` IL_0034 over `DefaultResolvers` `GetMethods(24)` IL_001b) | `GameLocation::TryGetGarbageItem` IL_01e3, `GetFishFromLocationData` IL_051e, `digUpArtifactSpot`, `tryGetRandomArtifactFromThisLocation`; shops | First garbage can, fishing cast, artifact spot, shop stock (day 2+) | same as #4 | Low-Medium | T4: check a garbage can / cast a fishing rod |
| 7 | Data-driven delegates: `StaticDelegateBuilder.TryCreateDelegate<T>` (`Type.GetType` IL_00db + `Delegate.CreateDelegate` IL_01d5) | `MachineDataUtility::GetOutputItem` IL_0089, `Object::CheckForActionOnMachine` IL_025d, `Game1::PerformPassiveFestivalSetup` IL_003d, `Game1/<_newDayAfterFade>d__784` IL_1ad6 | First machine with a content-defined output/interact delegate, passive festival day setup/cleanup | graceful `false` + error string if type/method missing; `ExecutionEngineException` only if target not compiled | Low | T4/T5: process a machine with a Data/Machines delegate entry; passive festival day |
| 8 | `BmFont.FontLoader::Parse` -> `new XmlSerializer(typeof(FontFile))` (IL_000a/0017) via `SpriteText::loadFont` IL_0010 | BmFont.dll (root, untrimmed 10/96/43/43) | First `SpriteText` (billboard/movie/junimo/festival text) | `InvalidOperationException`/NRE in reflection writer/reader if `FontFile` shape differs from probe; probe `simple-attributes` passes -> low | Low | T6: trigger a `SpriteText` (e.g. Movie Theater / billboard / Junimo text) |
| 9 | Data-driven type activation: `Building.CreateInstanceFromId`/`createIndoors` (`Type.GetType` IL_0029/0036 + `Activator.CreateInstance` IL_005e/007c/00ef/0108), `SpecialOrder.GetSpecialOrder` (IL_02f7/03cb + 031d/03f1), `MineCart::AddObstacle` IL_0023, `Trinket::GetEffect` IL_004b/0066 | as listed | Placing/entering a building (carpenter), special-order board, MineCart minigame, trinket effect | `Type.GetType` null -> caller-specific exception / fallback; `Activator` on uncompiled type -> `ExecutionEngineException` (types are in root game assembly, compiled -> low) | Low | T7: place a building / open special orders |
| 10 | SMAPI/mod path: (a) trimmed `HarmonyPlanRegistry` reflection bridge (0Harmony fallback gets `NotPlanned`, `LoadFromJson` cannot populate entries); (b) `GeneratedApiProxyRuntime.InvokeMethod` `MakeGenericMethod` IL_0109 for generic API calls (unreachable today, 16 proxies pass `null`); (c) unpatched Newtonsoft in AOT inputs (safe only via `IsDynamicCodeCompiled=false`); (d) `ModContentManager.HandleUnknownFileType` `Activator` IL_0029; `ModHelper.ReadConfig<T>` `Activator.CreateInstance<T>` IL_0019 | SS5.4, SS5.6, SS5.7 | When a Harmony/generic-API/mod-content mod is baked (not the current NPCMapLocations-only set) | (a) silent wrong diagnostics/empty plan; (b) `ExecutionEngineException` on uncompiled generic API instantiation; (c) would emit/compile if the runtime flag ever differs; (d) `ExecutionEngineException` for uncompiled mod type | Medium (a, c), Low (b, d) | T9: add ILLink keep-all descriptor for `StardewModdingAPI.Hosting.*` plan types; apply G11 to staged Newtonsoft; bake a Harmony mod and a generic-API mod; re-check `GetSummary()` and diagnostics |

**Watch list (not in top 10):** trampoline pool exhaustion during heavy save/load reflection (`Ran out of
trampolines of type 1/3` - pools were raised, monitor logs; `aot-trampolines.md` SS9); MonoGame
`ContentTypeReaderManager.LoadAssetReaders` fallback for any XNB whose reader name is not in the baked 333 set
e.g. a mod XNB (test T10); `ContentManager.ReloadGraphicsAssets` `MakeGenericMethod` (device reset only);
`ModContentManager` SkiaSharp PNG (native, separate); `NetRefTypes` netcode path if multiplayer/split-screen is
ever enabled; 23 skipped AOT targets in `Stardew Valley.dll` (798 total) whose identities are not logged;
`StackFrame.GetMethod()` in `ModRegistry.GetFrom` (metadata may be missing on AOT; attribution only).

### Proposed next verification tests

* **T1 (host, no hardware) - desktop ReflectionOnly rehearsal.** Two options: (a) copy the game dir to temp and
  add `"System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported": false` to `configProperties` in
  `Stardew Valley.runtimeconfig.json` (same AppContext switch as xml-probe W2, verified on .NET 9; **caveat**:
  the game's desktop runtime is .NET 6 and it is unverified whether its `RuntimeFeature.IsDynamicCodeSupported`
  honours the switch - check with a one-line probe first); or (b) a small .NET 9 harness (xml-probe pattern)
  that sets the switch / forces `XmlSerializer.Mode = ReflectionOnly`, loads the game DLLs and round-trips a
  real graph (`Farmer`/`SaveGame` captured from the game or constructed from a save file's XML). Then run the
  real game path: new game -> save -> return to title -> load. This runs the same
  `ReflectionXmlSerializationWriter/Reader` code as mono-nx (dotnet/runtime has the reflection
  serializer since .NET 6; mono-nx uses .NET 9 - close but not identical) and should reproduce the known writer
  NRE and expose #1/#2/#3 quickly without SD/MTP cycles. Compare stack traces to the hardware log.
* **T2 (hardware) - save/load cycle.** After the writer fix: save -> wait for SaveGameInfo write -> title ->
  Load list -> load -> confirm the game resumes; capture logs (`launcher.log`, `ErrorLogs`) and check for
  `ReflectionXmlSerialization*`, `ExecutionEngineException`, `Ran out of trampolines`.
* **T3 (hardware) - dialogue/mail.** Talk to an NPC, read the mailbox letter (next morning), open a buff tooltip
  (e.g. eat a foraged item): exercises `TokenParser..cctor` and `GameStateQuery..cctor`.
* **T4 (hardware) - item queries/day start.** Sleep to day 2 and 3 (day start title, mailbox, weather, TV,
  garbage cans), check garbage, cast fishing rod, open Pierre's stock: exercises `ItemQueryResolver..cctor`,
  `TriggerActionManager..cctor`, `OnDayStarted`.
* **T5 (hardware) - event.** Sleep to a day-start or festival event: exercises `Event.SetupEventCommandsIfNeeded`.
* **T6 (hardware) - BmFont.** Trigger a `SpriteText` (Movie Theater intro / billboard / Junimo text).
* **T7 (hardware) - data-driven activation.** Place a coop/building and enter it; open the Special Orders board.
* **T8 (host) - skipped-target audit.** Parse `logs/*.log`/`aot-manifest.json` for the 23 skipped
  `Stardew Valley.dll` targets and check whether any is a reflection-instantiated type ctor or a method used by
  `Delegate.CreateDelegate` registries (requires the symbol list from the AOT object or a re-run with
  `print-skipped`/verbose if supported by the rel-3 `mono-aot-cross`).
* **T9 (host/build) - SMAPI/mod mitigations.** Add the ILLink descriptor for `StardewModdingAPI.Hosting.
  HarmonyPlanRegistry`/`HarmonyPatchPlanEntry`/enums; apply `disable-newtonsoft-dynamic-delegates` to the
  Newtonsoft copy staged into `aot-inputs`; bake a Harmony-using mod and a generic-API-consuming mod; re-run
  `ScanAssemblies`/`ApplyAssemblies`; verify trimmed SMAPI keeps `CheckRuntimePatch`/`Entries`/setters and the
  facade reports plan hits.
* **T10 (hardware, modded) - modded NRO staging.** Re-run `stage_patch.sh --content-readers` for the modded
  build (the scanned `mod-link` snapshot lacks pass 10 and `ContentReaders.dll`), then boot with
  NPCMapLocations + SMAPI and verify content load + `Helper.ReadConfig<ModConfig>` config read.

---

## 8. Evidence trail

| Item | Path |
|---|---|
| Scratch root | `C:\Users\DreadLord\AppData\Local\Temp\opencode\aot-hazards\` (`inputs\` copied from `mod-link\work\build\aot\inputs`; `out\` scan outputs; `scanner\` Cecil tool; `out\members\` input/trimmed member lists) |
| Scan outputs | `out\inputs.summary.tsv`, `out\inputs.hits.tsv` (17 assemblies), `out\trimmed.summary.tsv`, `out\trimmed.hits.tsv` (9 trimmed assemblies), `out\v5.summary.tsv` (bringup-v5 trimmed `Stardew Valley.dll`) |
| AOT input snapshot | `...\mod-link\work\build\aot\inputs\`, `...\mod-link\work\build\aot\trimmed\`, `...\mod-link\work\build\aot\aot-manifest.json`, `...\mod-link\work\build\aot\logs\*.log`, `logs\illink.log`, `logs\illink-warnings.tsv` |
| Patch reports | `...\mod-link\work\build\patch\game-patch-report.json` (9 passes applied, no `register-baked-content-readers`), `...\mod-link\work\build\patch\patch.json`; `...\bringup-v5\work\build\patch\game-patch-report.json` (10 passes incl. `register-baked-content-readers`) |
| Hardware crash log | `...\bringup-hw1\sd2\asdfg_457438077_142000.txt` (`ReflectionXmlSerializationWriter.WriteStructMethod` NRE via `WriteDerivedTypes` -> `Inventory.WriteXml` -> `SaveSerializer.Serialize<Item>`), `sd2\launcher.log`, `sd2\asdff_457438391_624.txt` |
| AOT-only failure evidence | `...\bringup-v2\boot-vanilla-v2.log:28`, `...\bringup-v2\nexium-vanilla-data\sdmc\stardew\home\.local\share\StardewValley\ErrorLogs\NullPlayer_457405637_203180.txt` (`ExecutionEngineException: Attempting to JIT compile method ... while running in aot-only mode.`) |
| BCL behaviour evidence | `...\xml-probe\sdk-dlls\System.Private.Xml.dll` (full libnx BCL), `...\xml-probe\ilspy-rxreader.cs` (`MakeGenericMethod` + `CreateDelegate`), `...\xml-probe\final-xml-probe.log` (`IsDynamicCodeSupported=False IsDynamicCodeCompiled=False`, 8/10 patterns OK); decompiles `out\LambdaExpression.cs`, `out\LambdaExpression8.cs`, `out\ExpressionT.cs`, `out\Regex8.cs`, `out\Regex10.cs`, `out\Activator.cs` (from `C:\Program Files\dotnet\shared\Microsoft.NETCore.App\{8.0.31,10.0.12}`) |
| Prior docs | `game-patcher-v2.md` SS1.1 pass catalog, SS4.1 XmlSerializer sites, SS4.2 reflection table; `xmlserializer-aot.md` SS5.2/SS8/SS9; `content-readers.md`; `smapi-nojit-implementation.md` SS2.2/SS4.4; `smapi-aot.md` SS3.1/SS3.5; `aot-trampolines.md` SS9; `mono-nx.md` Reflection/generics; `stardew-aot-spike.md` SS4; `bringup-hw1` logs |
| Source (read-only) | `external\Switch-Smapi\upstream\SMAPI\src\0Harmony\HarmonyRuntimeBridge.cs` (`HarmonyPlanReflectionFallback`), `HarmonyRuntimePatcher.cs`; `src\StardewMAPI.Nx.GamePatcher\GamePatchCatalog.cs`; `scripts\aot-trim\mod-extras-{roots.xml,substitutions.xml,library.txt}`; `scripts\stage_aot.sh`, `scripts\stage_bake.sh` |

No commit/push; the only repository file created is this document.

---

## 9. Mitigation addendum (2026-12-20): Harmony keep, Newtonsoft patch, ContentReaders extras AOT

Status: **three of the SS0.7 / SS5.4 / SS5.6 mitigation gaps are closed and verified end-to-end with
a real ILLink + AOT + link + NeXium boot run**; the save-XML and gameplay-delegate risks remain as
listed in SS7. Scope: `scripts/aot-trim/mod-extras-roots.xml`, `scripts/stage_bake.sh`,
`scripts/stage_aot.sh` (docs/notes only), `scripts/README.md`, `docs/research/mods-link-budget.md`
(SS7), this addendum. Scratch: `C:\Users\DreadLord\AppData\Local\Temp\opencode\hazard-fix\`. No
`src/` changes; no commit/push.

### 9.1 Harmony bridge: kept by descriptor (descriptor-only fix)

`scripts/aot-trim/mod-extras-roots.xml` now contains, next to the `EmbeddedEntry.Run` root, ILLink
`preserve="all"` entries for:

- `StardewModdingAPI.Hosting.HarmonyPlanRegistry`
- `StardewModdingAPI.Hosting.HarmonyPatchPlanEntry`
- `StardewModdingAPI.Hosting.HarmonyPatchKind`
- `StardewModdingAPI.Hosting.HarmonyPatchStatus`
- `StardewModdingAPI.Hosting.HarmonyRuntimePatchResult`

Why these five (checked against the real no-JIT `StardewModdingAPI.dll`, SHA-256 `a82cce6e…`, and
the `0Harmony.dll` facade IL, not only the C# source):

- **`0Harmony.dll` `HarmonyLib.HarmonyPlanReflectionFallback`** resolves
  `StardewModdingAPI.Hosting.HarmonyPlanRegistry` via `Type.GetType(name + ", StardewModdingAPI")`,
  enumerates `Type.GetMethods(Public|Static)` for `CheckRuntimePatch` (3+ parameters),
  `GetProperty("Entries", Public|Static)`, `Assembly.GetType("...HarmonyPatchStatus")` +
  `Enum.Parse(..., "Applied")`, and reads public instance properties/fields `EffectiveOwner`,
  `Owner`, `ModId`, `Status` on each entry. `CheckPatch` parses the `kind` string into
  `HarmonyPatchKind` (`Enum.Parse(parameters[2].ParameterType, kind, ignoreCase: true)`) and
  converts the `HarmonyRuntimePatchResult` return value to `int` (`AlreadyApplied=0`, `Skipped=1`,
  `Unsupported=2`, `NotPlanned=3`).
- **Newtonsoft deserialization in `HarmonyPlanRegistry.LoadFromJson`**
  (`JsonConvert.DeserializeObject<List<HarmonyPatchPlanEntry>>(json, JsonSettings)`) constructs
  `HarmonyPatchPlanEntry` via its parameterless ctor and sets the 13 init properties (`ModId`,
  `Owner`, `Target`, `TargetAssembly`, `Kind`, `PatchMethod`, `Priority`, `Before`, `After`,
  `Category`, `Discovery`, `Status`, `Reason`) and needs `HarmonyPatchKind`/`HarmonyPatchStatus`
  names (including the `StringEnumConverter` string forms); `Before`/`After` are typed
  `IReadOnlyList<string>` and round-trip as JSON arrays.
- **`HarmonyRuntimeIntegration.ConfigureBridge`** (current source
  `src/SMAPI/Hosting/HarmonyRuntimeIntegration.cs`, `#if SMAPI_NO_JIT`): **not present in the
  shipped no-JIT `StardewModdingAPI.dll` used by this build** (the input's `StardewModdingAPI.Hosting`
  types are only the five kept types + `<>c`; no `HarmonyRuntimeIntegration` type exists in the
  input or the 81-module trimmed DLL). It was added to the
  source after that SMAPI build. If a rebuilt SMAPI contains it, `EmbeddedEntry.Run` calls it
  statically so ILLink keeps it, and its static calls (`Enum.TryParse<HarmonyPatchKind>`,
  `HarmonyPlanRegistry.CheckRuntimePatch`, `HarmonyPlanRegistry.Entries`, `entry.Status`,
  `entry.EffectiveOwner`, `entry.ModId`, `HarmonyPatchStatus`) are all satisfied by the same five
  kept types. This addendum did not rebuild SMAPI to test that variant.

Trimmed-member check on the actual 82-module run (`work/build/aot/trimmed/StardewModdingAPI.dll`,
648,192 B vs 642,048 B before; ILLink warnings unchanged at 206, errors 0; SMAPI AOT `.text`
4,779,968 B, +17,680 B):

- `HarmonyPlanRegistry`: `get_Entries`, `get_CountApplied`, `get_CountUnsupported`,
  `get_CountSkipped`, `Reset`, `TryGetEntry(..., out HarmonyPatchPlanEntry, string)`,
  `CheckRuntimePatch(string, string, HarmonyPatchKind, string)` (plus `SetDiagnosticSink`, `Load`,
  `LoadFromJson`, `GetSummary`, `WriteDiagnostic`, `.cctor`, fields) and the compiler helpers
  `HarmonyPlanRegistry/<>c` (new lambdas `<get_CountApplied>b__8_0`, `<get_CountUnsupported>b__10_0`,
  `<get_CountSkipped>b__12_0`, `<TryGetEntry>b__17_2`) and `<>c__DisplayClass17_0`;
- `HarmonyPatchPlanEntry`: all 14 properties (`get_`/`set_`, 13 `init` setters with
  `modreq(IsExternalInit)`), parameterless ctor and copy ctor, `<Clone>$`, `Equals`, `GetHashCode`,
  `ToString`, `PrintMembers`, `op_Equality`/`op_Inequality`, `get_EffectiveOwner`, backing fields;
- `HarmonyPatchKind` (Prefix, Postfix, Transpiler, Finalizer), `HarmonyPatchStatus` (Applied,
  Skipped, Unsupported), `HarmonyRuntimePatchResult` (AlreadyApplied, Skipped, Unsupported,
  NotPlanned) with `value__` and all literal fields.

`0Harmony.dll` is still dropped when no mod root references it (the 82-module set; NPCMapLocations
has no Harmony usage). An ILLink-only test adding a synthetic `SyntheticHarmonyMod.dll` root
referencing `HarmonyLib.Harmony`/`PatchAll` produced 83 DLLs including `0Harmony.dll` (18,040,832 B
total, 219 warnings, 0 errors) with `HarmonyRuntimeBridge` (`CheckPatch`, `CheckPatchCore`,
`Report`) and `HarmonyPlanReflectionFallback` (`CheckPatch`, `GetCheckRuntimePatchMethod`,
`FindRegistryType`) kept.

Behavioural probe (desktop .NET 11, loading the **trimmed** `StardewModdingAPI.dll`, the **patched**
`Newtonsoft.Json.dll` and `0Harmony.dll`): `HarmonyPlanRegistry.LoadFromJson` on a 2-entry plan
(Applied prefix, Skipped postfix with `Before`/`After` arrays) produced 2 entries, summary
"Pre-applied 1 Harmony patch from 1 mod; 1 skipped.", no diagnostic; `CheckRuntimePatch` returned
`AlreadyApplied` for the applied prefix and `NotPlanned` for missing kind/unknown targets;
`TryGetEntry` returned the entry; the 0Harmony `HarmonyRuntimeBridge.CheckPatchCore` reflection
fallback returned 0 (`AlreadyApplied`) / 1 (`Skipped`) / 3 (`NotPlanned`) for plan-hit /
skipped-owner / unknown requests with `usedBridge=false`, and `HasAnyPatchesCore` returned
true/false for known/unknown owners. (The reflection fallback is the path in this binary, because
the shipped SMAPI has no `HarmonyRuntimeIntegration`; the 0Harmony bridge static `CheckPatch`
property stayed null as expected.)

### 9.2 Newtonsoft dynamic delegates: patched in `stage_bake.sh`

`stage_bake.sh` now applies GamePatcher's `disable-newtonsoft-dynamic-delegates` pass to
`<bake>/aot-inputs/Newtonsoft.Json.dll` **by default when the GamePatcher CLI is found**
(`--patch-newtonsoft` / `--no-patch-newtonsoft` / `--gamepatcher-dll PATH` /
`STARDEWMAPI_NX_GAMEPATCHER_DLL`; missing CLI warns and records `mode: "skipped"`, explicit
`--patch-newtonsoft` exits 3). The pass runs single-file with
`StardewMAPI.Nx.GamePatcher.Cli apply --game-dir <bake>/aot-inputs/Newtonsoft.Json.dll --output-dir
<bake>/.stage_bake-newtonsoft-out --pass disable-newtonsoft-dynamic-delegates --json
<bake>/newtonsoft-patch.json`; the staged file is replaced only after the report has the pass
`Applied` (5 edits) or `Skipped`, `output.verified: true` and a matching output SHA-256; the
`aotInputs` file entry is updated and `newtonsoftPatch` is recorded in `bake.json`
(`mode: "applied"`, `status: "Applied"`, `inputSha256 a28c251d…e05b`, `outputSha256 84608be2…7ae1`,
`outputBytes 708096`, `verified: true`).

Verification:

- Real SMAPI `Newtonsoft.Json.dll` (13.0.4, net6.0, 723,368 B `a28c251d…e05b`): GamePatcher CLI
  reported `[Applied] disable-newtonsoft-dynamic-delegates: 5 edit(s)` and `verified=True`; output
  708,096 B SHA-256 `84608be2…7ae1` (MVID unchanged `00b3a5ef…`). Edits:
  `JsonTypeReflector.get_ReflectionDelegateFactory` → `LateBoundReflectionDelegateFactory.Instance`;
  `JsonTypeReflector.get_DynamicCodeGeneration` → `return false`; `DefaultContractResolver.CreateMemberValueProvider`
  → `new ReflectionValueProvider`; `ExpressionValueProvider.GetValue/SetValue` →
  `LateBoundReflectionDelegateFactory.Instance`.
- Runtime probe with the patched DLL: `JsonConvert.DeserializeObject<Dictionary<string,int>>`
  `{"a":1}` OK, POCO round-trip `{"Name":"n","Count":7}` OK, plus the plan deserialization in
  SS9.1 — i.e. the patched build works with the no-JIT SMAPI path; the selection no longer depends
  on `RuntimeFeature.IsDynamicCodeCompiled` (net6.0 `get_DynamicCodeGeneration` now unconditionally
  false, the old flag read removed from the default path).
- Trim/AOT effect: ILLink trimmed `Newtonsoft.Json.dll` 351,232 → 345,600 B; compiled 6,947/6,947
  (was 6,984/6,984); AOT `.text` 2,527,760 → 2,511,984 B (−15,776 B). `mod-extras-substitutions.xml`
  is unchanged (DataSet/XML/dynamic converters still stubbed; `BinaryConverter` intact).
- Note: the GamePatcher CLI binary used from `src/StardewMAPI.Nx.GamePatcher/Cli/bin/Release/net11.0`
  was the build current at run time (it lists 12 passes including the other agent's
  `add-item-should-serialize-overrides`); `src/StardewMAPI.Nx.GamePatcher/*` was not modified or
  rebuilt here. A future rebuild without this pass would make `stage_bake.sh` fail with the report
  error (exit 1) rather than silently staging stock.

### 9.3 ContentReaders in the mod extras AOT + budget + boot

No script change was required for `ContentReaders.dll`: with the bringup-v5 10-pass
`patch/game/managed` directory (contains `ContentReaders.dll` 176,640 B `f5387c8f…2022` and the
pass-10 `Stardew Valley.dll` 5,390,848 B `013d50cf…7592`), `stage_aot.sh
--extra-library-trim` selected **23 staged roots** (15 game roots incl. `ContentReaders.dll` + 8
extras: 2 `-a` roots `BakedMods.dll`, `NPCMapLocations.dll`; 6 reference libraries) and produced
**82 trimmed DLLs / 17,540,096 B / 206 warnings / 0 errors**; `trimRoots` marks
`ContentReaders.dll` `root: true`. `stage_bake.sh`'s default `--game-dir` is `<patch>/game/managed`
and the CLI orchestrator's `stage_aot.sh --game-dir <patch>/game/managed` includes it as well.

- AOT: **82/82 modules, 285,732/286,530 methods** (798 skipped), objects 455,804,688 B,
  **`.text` 122,776,960 B** (previous 81-module set: 121,296,128 B; +1,480,832 B = +ContentReaders
  1,478,448 B − Newtonsoft 15,776 + SMAPI 17,680 + BakedMods 928 + Stardew Valley 16 − CoreLib 464).
  `ContentReaders.dll` 3,739/3,739 compiled, 1,478,448 B `.text`; `StardewModdingAPI.dll`
  12,886/12,888 (2 skipped; was 12,842/12,844), 4,779,968 B `.text`; `Newtonsoft.Json.dll`
  6,947/6,947, 2,511,984 B; `Stardew Valley.dll` 46,423/46,446 (23 skipped, unchanged);
  `BakedMods.dll` 2,766/2,766, 1,138,088 B (re-baked by current built baking CLI, 27,648 B
  `adb16cc1…0715` vs 26,624 B in the earlier snapshot). 82/82 MVID + SHA-256 matched to RomFS.
- Link (stock GNU ld hooks, `stage_link.sh`, `DEFAULT_ASSEMBLY=/BakedMods.dll`, overlay
  `aot_config.ini` pins `/Stardew Valley.dll`): exit 0; `StardewMAPI-nx.nro` **268,237,676 B**
  SHA-256 `147a40dad7ea54bc7e362b2883a9f48fb19abf7b330398e046836891fa18511e`; ELF 427,131,128 B
  `d2c01c96…8a30`; map 17,541,854 B `1c2452e7…7e89`; `nm -u` 0; 82 module symbols; RomFS 84 files /
  49,435,671 B. ELF `.text` 133,518,480 B (`0x7f55490`), `.mono_aot_method_tables` 1,229,324 B
  (`0x12c20c`) at `0x7f58d00` ending `0x8084f0c` (nominal `0x8000000` boundary exceeded by
  544,524 B). **CALL26 check:** decoding the BL-encoded words in `.mono_aot_method_tables`
  (307,300 words; the section also holds non-call data words, so this is an upper bound) gives a
  max displacement of **132,839,568 B (126.686 MiB)** (first table entry `0x7f58d00` → `0xa9470`,
  the first AOT method; the native launcher `.text` prefix is 693,360 B), so the real margin is
  at least **1,378,156 B (1.31 MiB)** below the ±128 MiB BL limit, and GNU ld's exit 0 confirms
  0 out-of-range `R_AARCH64_CALL26` relocations. The naive `0x8000000 - tables_end` metric is
  negative because it assumes a method target at address 0; the first AOT method sits at `0xa9470`.
- Boot (patched NeXium `nexium-patched-dynarmic.exe`, 1632+1632 MB heap, isolated data root with
  the 3,561-file Content tree, stale `<root>/NRO/*.nro` deleted, 60 s): NRO image size
  `0xd57f000` (223,866,880 B) fits the 256 MiB code region; `presented=300 … 1800` steady at 60 Hz;
  **83 Content opens** (Data/Objects, BigCraftables, Crops, Characters, Pants, XACT, …); **0 error
  lines**; no `ErrorLogs/`; no AOT mismatch/trampoline abort.

### 9.4 Remaining risks / follow-ups

1. **Save XML graphs (`Serialize<Farmer>` / `Deserialize<Farmer>`, `Deserialize<SaveGame>`,
   title-screen `LoadGameMenu`) are untouched here** — the xml-save agent is still editing
   GamePatcher (pass `add-item-should-serialize-overrides` + `patch-bcl` for the .NET 9 reflection
   writer); SS7 risks #1–#3 stand until that lands and a save/load hardware run passes.
2. **Gameplay `Delegate.CreateDelegate` registries** (`TokenParser`, `GameStateQuery`, `Event`,
   `ItemQueryResolver`, `TriggerActionManager`) remain untested on hardware (SS7 #4–#6); nothing in
   this mitigation changes them.
3. **Budget is tight:** the 82-module NRO (268,237,676 B) is only **197,780 B (0.19 MiB)** under
   NeXium 0.1.0's fixed 268,435,456 B NRO loader region, and the measured CALL26 headroom is
   **1.31 MiB**. Adding another module/mod will need lower default trampoline pools
   (`AOT_TRAMPOLINE_OPTIONS`/defaults; ~4.4 MB of `.text` is in the extra default pools per
   `mods-link-budget.md` SS1) or further trimming. Only the patched NeXium binary was booted here;
   stock NeXium was not re-tested (file size is under its cap).
4. **CLI orchestrator flags:** `src/StardewMAPI.Nx.Cli/BuildOrchestrator.cs` (out of scope) still
   invokes `stage_bake.sh` without `--minimal-aot-inputs` and `stage_aot.sh` without
   `--extra-library-trim`, so that path stages the full extras closure rather than the 82-module
   set; its `stage_aot` command does pass `--game-dir <patch>/game/managed` (ContentReaders
   included) and `stage_bake.sh` now patches Newtonsoft by default there.
5. **Other trimmed SMAPI/Newtonsoft exposures unchanged:** `TMXTile` is still a reference library
   with `TMXParser`/`TMXTileset` IL2026 warnings (TMX mods only); Newtonsoft `DataSet`/XML/dynamic
   converters are still stubbed; `GeneratedApiProxyRuntime.InvokeMethod` `MakeGenericMethod` for
   generic proxied API calls remains latent (unreachable with current mods); `0Harmony.dll` is
   only kept when a mod root references it; `HarmonyRuntimeIntegration` (source-only in this
   binary) was not built/tested.
6. **The Harmony keep is descriptor-only and reflection-visible:** if SMAPI renames/removes any of
   the five types or their members, `mod-extras-roots.xml` must be updated; ILLink may then warn
   IL2008/IL2075 (this run: 206 warnings, the same set as the 81-module run, 0 errors).
7. **Update 2026-12-21 (mods e2e, `mods-link-budget.md` §8):** three trimmed-SMAPI issues were found
   and fixed in `scripts/stage_aot.sh` / `scripts/aot-trim/mod-extras-roots.xml` when the
   BakedMods bootstrap (`DEFAULT_ASSEMBLY=/BakedMods.dll`) was booted for the first time:
   (a) the mono-nx SDK ILLink strips parameter names from trimmed metadata unless
   `--keep-metadata parametername` is passed, which renamed `SConfig`'s constructor parameters to
   `P_0…` and broke Newtonsoft.Json constructor deserialization at SMAPI startup (`A member with the
   name '' already exists on 'StardewModdingAPI.Framework.Models.SConfig'`); `stage_aot.sh` now always
   passes the option; (b) `ModDataModel..ctor` was trimmed from `SMAPI.Toolkit.dll` (non-fatal
   "Couldn't load SMAPI's internal metadata file" warning) — the four `SMAPI.Toolkit` `ModData.*`
   model types are now kept in `mod-extras-roots.xml`; (c) `SkiaSharp.dll` (dead once
   `noop-screenshot` + `use-managed-mod-content-images` are applied) is now default-excluded from
   the AOT roots in mod builds whose extras include `StardewMAPI.Nx.ModContent.dll`. The current
   mods set (NPCMapLocations 3.5.2 + ContentReaders + ModContent helper + patched SMAPI/Newtonsoft)
   is **81 modules, 280,273/281,070 methods, `.text` 121,500,256 B**, and links to a
   **266,351,552 B** NRO (`86b942dc…`) — **2,083,904 B under** NeXium's 256 MiB loader cap with
   **2,657,448 B (2.53 MiB)** CALL26 headroom — which boots at 60 Hz with SMAPI 4.5.2 (no-JIT),
   `Using baked mod catalog (1 entry)`, `NPC Map Locations 3.5.2 by Bouhm` loaded and 0 SMAPI
   warnings/errors. The CLI orchestrator
   (`src/StardewMAPI.Nx.Cli/BuildOrchestrator.cs`) now passes `stage_bake.sh
   --minimal-aot-inputs` and `stage_aot.sh --extra-assemblies-dir <bake>/aot-inputs
   --extra-library-trim` for mod builds, so the trimmed flow and the SkiaSharp default apply to the
   orchestrator path too (vanilla builds keep `SkiaSharp.dll`).
