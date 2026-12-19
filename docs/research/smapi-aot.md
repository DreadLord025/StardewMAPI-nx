# SMAPI 4.5.2 / Stardew Valley 1.6.15 on Mono AOT (no JIT, no interpreter)

Date: 2026-12-19  
Target: StardewMAPI-nx homebrew NRO (PC Stardew Valley 1.6.15.x under Mono AOT + LLVM, ARM64 Horizon, static P/Invoke, no runtime JIT/interpreter).

## Sources and method

| Source | Version / identity |
|---|---|
| Upstream SMAPI | `external/Switch-Smapi/upstream/SMAPI`, tag 4.5.2, commit `821167e5c511bf3a2d98f604e5e838561c469219`; `Constants.cs:52` = `4.5.2` |
| Patched Switch-Smapi fork | `external/Switch-Smapi`, commit `c76f385` (submodule of `StardewMAPI-nx`) |
| Desktop Stardew Valley | `C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley`; `Stardew Valley.dll` FileVersion `1.6.15.24356`, .NET 6.0.32, `win-x64` |
| Game-managed dependencies | MonoGame.Framework.DesktopGL `3.8.0.1641`, SkiaSharp `2.80.3-preview.93`, Steamworks.NET `20.0.0.0`, GalaxyCSharp `3.133.7.0`, TextCopy `4.3.1`, xTile, BmFont, Lidgren.Network, StardewValley.GameData |
| SMAPI dependencies | Mono.Cecil `0.11.6`, MonoMod.Common `22.3.5.1`, Newtonsoft.Json `13.0.4`, Pintail `2.9.1`, Pathoschild.Http.FluentClient `4.4.2`, Platonymous.TMXTile `1.5.9`, bundled `0Harmony.dll` `2.2.2.0` |

Method: static source inspection of upstream SMAPI and the fork, plus `ilspycmd 11.2.0.10050` decompilation/IL dump of the desktop game and dependency DLLs. No Switch/NeXium runtime execution was performed for this report; runtime claims below are marked as risks or required tests. Note that the **official Switch 1.6.15.13 title is BRUTE-compiled native C++ with no Mono** (fork `docs/AUDIT.md:9-39`); this report is about running the **desktop** managed game/mod stack under mono-nx as planned by StardewMAPI-nx. The fork's Atmosphere `subsdk9`/Mono bootstrap and its `GamePatcher` are not the target architecture.

Commands used for the binary evidence (outputs kept outside the repo):

```powershell
ilspycmd -il "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Stardew Valley.dll" > $env:TEMP\StardewValley.il
ilspycmd -t StardewValley.GameRunner "...\Stardew Valley.dll"
ilspycmd -t StardewValley.LocalMultiplayer "...\Stardew Valley.dll"
ilspycmd -t StardewValley.Mods.ModHooks "...\Stardew Valley.dll"
ilspycmd -t StardewValley.SaveSerialization.SaveSerializer "...\Stardew Valley.dll"
ilspycmd -il "...\MonoGame.Framework.dll" > $env:TEMP\MonoGame.Framework.il
ilspycmd -il "$env:USERPROFILE\.nuget\packages\newtonsoft.json\13.0.4\lib\netstandard2.0\Newtonsoft.Json.dll" > $env:TEMP\Newtonsoft.Json.il
```

---

## 1. Executive summary: blockers

| # | Blocker | Evidence | Consequence / required direction |
|---|---|---|---|
| 1 | **Vanilla game codegen in startup path** | `GameRunner..ctor` calls `LocalMultiplayer.Initialize()` (`StardewValley.il:356483`); `LocalMultiplayer.GenerateDynamicMethodsForStatics()` calls `AssemblyBuilder.DefineDynamicAssembly` (`:355483`), 3x `new DynamicMethod` (`:355545,355663,355751`), `ILGenerator`, `.CreateDelegate`; `GameRunner.AddGameInstance` calls `Activator.CreateInstance(LocalMultiplayer.StaticVarHolderType)` (`:357000`); `GameRunner.SetInstanceDefaults` calls `Force.DeepCloner.DeepClone<object>` (`:357667`) whose `ClonerToExprGenerator`/`DeepClonerExprGenerator` call `LambdaExpression.Compile()` 7 times | **Critical.** Desktop Stardew cannot reach the title screen on a no-JIT runtime without offline IL patches (or a substantial replacement of LocalMultiplayer). |
| 2 | **Win32 keyboard hook in startup path** | `Game1.Initialize` constructs `KeyboardDispatcher` (`StardewValley.il:280546`); `KeyboardDispatcher..ctor` calls `KeyboardInput.Initialize` (`:351712`); it P/Invokes `Imm32.dll`/`user32.dll` (`:351327-351353`) and calls `Marshal.GetFunctionPointerForDelegate` (`:351387`) | **Critical on Switch.** Patch `KeyboardInput.Initialize` to no-op and replace text input with SDL2/libnx. |
| 3 | **MonoGame 3.8.0 dynamic native binding** | `MonoGame.Framework.Utilities.FuncLoader` P/Invokes `kernel32`/`libdl.so.2`/`libSystem.dylib` (`MonoGame.Framework.il:106730-106807`), loads `"SDL2.dll"`/`"libSDL2-2.0.so.0"`/`"sdl2"` at runtime (`:6529-6550`) and resolves every SDL/OpenAL entry point through `Marshal.GetDelegateForFunctionPointer<T>` (`:78828,107044`; 15 hits) | **High.** DesktopGL MonoGame is not usable with static-only P/Invoke. Must move to a MonoGame DesktopVK build (project plan) with static DllImport/static-linked SDL2/Vulkan/FAudio, or rewrite the binding layer. |
| 4 | **SMAPI's own dynamic proxy assembly is built unconditionally** | `SCore.LoadMods` creates `new InterfaceProxyFactory()` (`SCore.cs:1961`); constructor calls `AssemblyBuilder.DefineDynamicAssembly` (`InterfaceProxyFactory.cs:23`) and constructs Pintail `ProxyManager` (`:25`) | **High.** SMAPI fails during mod loading even if no mod calls `GetApi<T>`. Replace with direct casts + build-time generated proxies. |
| 5 | **SMAPI's Harmony self-patch + runtime mod loading** | `SCore.RunInteractively` calls `MiniMonoModHotfix.Apply()` by default (`SCore.cs:287-288`; `MiniMonoModHotfix.cs:53-68`) which Harmony-patches two MonoMod methods. `AssemblyLoader.Load` uses `Assembly.Load(bytes, ...)` (`AssemblyLoader.cs:172`) or `Assembly.UnsafeLoadFrom` (`:178`) after Cecil rewriting | **High.** Set `FixHarmony=false`/compile out; move rewriting/loading offline and bake mod assemblies into the AOT image. |
| 6 | **Newtonsoft.Json always uses expression compilation** | `Newtonsoft.Json.Utilities.JsonTypeReflector.ReflectionDelegateFactory => ExpressionReflectionDelegateFactory.Instance`; `ExpressionReflectionDelegateFactory` calls `LambdaExpression.Compile()` (6 IL sites, `Newtonsoft.Json.il:80246-81089`); `LateBoundReflectionDelegateFactory` exists as a pure-reflection alternative | **High for manifests/config/Content Patcher/SpaceCore JSON.** Patch `JsonTypeReflector.get_ReflectionDelegateFactory` to `LateBoundReflectionDelegateFactory.Instance` (or fork/replace Json.NET) and test all JSON paths. |
| 7 | **Save `XmlSerializer` can emit IL at runtime** | `SaveGame..cctor` constructs 5 `XmlSerializer`s (`StardewValley.il:551912-551981`); `SaveSerializer.GetSerializer` does `new XmlSerializer(type)` (`:716071`); `System.Private.Xml` uses Reflection.Emit `CodeGenerator`/`TempAssembly` unless `RuntimeFeature.IsDynamicCodeSupported == false`, in which case it uses `ReflectionXmlSerializationReader/Writer` (`XmlSerializer_impl.cs:105-116,460,564`) | **High / must verify.** If mono-nx reports `IsDynamicCodeSupported == true`, save/load will fail generating serializers. Force reflection mode or pre-generate serializers; preserve metadata for save types. |
| 8 | **Unavailable native libraries / desktop APIs** | `Steamworks.NET` → `steam_api64`; `GalaxyCSharp` → `GalaxyCSharpGlue`/`Galaxy64`; `SkiaSharp` → `libSkiaSharp` (game `Game1.takeMapScreenshot`, SMAPI mod PNG loading); `LWJGL.LZ4` → `liblwjgl_lz4`; `TextCopy` → `user32.dll`; `Process.GetCurrentProcess().Kill()` in `GameRunner` ctor exit handler (`StardewValley.il:357835-357836`) | **High.** Stub/replace every one; details in §3. |
| 9 | **Runtime mod loading cannot work under full AOT** | SMAPI `SCore.LoadMods` → `AssemblyLoader.Load` (`SCore.cs:1951-2035, 2134-2140`); fork `ModLoader.LoadMods` scans SD and calls `Assembly.LoadFrom` (`ModLoader.cs:116,313,375,404`) | **Architectural.** No JIT/interpreter means arbitrary mod DLLs copied at runtime cannot execute. Mods must be AOT-compiled into the NRO and registered via a generated static catalog; mod data/content packs can remain on SD. |
| 10 | **`GetApi<T>` needs runtime interface proxies** | `ModRegistryHelper.GetApi<T>` falls back to `ProxyFactory.CreateProxy<TInterface>` (`ModRegistryHelper.cs:172-173`); SMAPI's own GMCM integration does `GetApi<IGenericModConfigMenuApi>` (`GenericModConfigMenuIntegration.cs:293`) | **High for inter-mod integrations** (GMCM, SpaceCore, PyTK, CP APIs). Generate proxy classes offline from `GetApi<T>` call sites, or those integrations return null. |
| 11 | **Content frameworks are not “bake the result” mods** | CP/SpaceCore/PyTK runtime asset edits are event handlers + tokens depending on runtime state; not present locally to scan | **Design constraint.** Bake their **code** and offline Harmony patches; keep content packs and runtime asset patching. Do not attempt to evaluate CP tokens at build time. See §6. |

---

## 2. SMAPI 4.5.2 architecture: where JIT/Reflection.Emit/Harmony are actually needed

### 2.1 Startup, game hooks, and events

Upstream SMAPI 4.5.2 no longer has a Harmony-based `GamePatcher`. `rg GamePatcher` over `external/Switch-Smapi/upstream/SMAPI/src` returns no hits. Instead:

- **Game subclassing.** `SGameRunner : GameRunner` (`Framework/SGameRunner.cs:15`) overrides `CreateGameInstance` (`:105`), `AddGameInstance` (`:126`), `RemoveGameInstance` (`:135`), `OnExiting` (`:161`), `Update` (`:168`). `SGame : Game1` (`Framework/SGame.cs:25`) overrides `LoadContent` (`:147`), `ShouldDrawOnBuffer` (`:155`), `CreateContentManager` (`:173`), `CreateDisplayDevice` (`:183`), `Initialize` (`:189`), `loadForNewGame` (`:206`), `Update` (`:220`), `_draw` (`:245`), `CleanupReturningToTitle` (`:288`). `SGame` sets `Game1.hooks = modHooks` (`SGame.cs:122`).
- **Game-provided `ModHooks`.** `ModHooks` in `Stardew Valley.dll` exposes 11 virtual hooks (`OnGame1_PerformTenMinuteClockUpdate`, `OnGame1_NewDayAfterFade`, `OnGame1_ShowEndOfNightStuff`, `OnGame1_UpdateControlInput`, `OnGameLocation_ResetForPlayerEntry`, `OnGameLocation_CheckAction`, `OnUtility_PickFarmEvent`, `AfterNewDayBarrier`, `CreatedInitialLocations`, `SaveAddedLocations`, `OnRendering`, `OnRendered`, `StartTask`, `TryDrawMenu`). `SModHooks : DelegatingModHooks` (`Framework/SModHooks.cs:17`) forwards these to SMAPI events/callbacks (overrides at `:59-110`). `Game1` calls these hooks directly (e.g., `Game1.cs` decompiled references at lines ~3388, 3795, 5868, 7714, 11492, 13557-14383).
- **Polling/watchers for most events.** `SCore.OnPlayerInstanceUpdating` (`SCore.cs:661`) raises input, menu, world, player, load/save, locale, and tick events from `WatcherCore` snapshots each tick (see `SCore.cs:663-1150`). `SCore.OnGameUpdating` (`:561`) wraps `runGameUpdate`, pending commands, and logs. `GameLaunched` is raised on the first game tick (`SCore.cs:1120`).
- **Save events** are derived from `Context.IsSaving()` and loader state in `OnPlayerInstanceUpdating` (e.g., `SaveCreating`/`Saving` around `SCore.cs:780-806`, `Saved`/`SaveLoaded` around `:830-878`), not from patching `SaveGame.Save`.
- **Rendering events** come from `Game1`'s `hooks.OnRendering/OnRendered/TryDrawMenu` calls into `SModHooks`, which calls `SCore.OnRenderingStep/OnRenderedStep`; `SGame._draw` adds `OnRendered`.

Consequences: **SMAPI core event plumbing requires no Harmony detours and no runtime IL generation.** It does rely on subclassing and the game's `ModHooks` virtual calls already present in desktop 1.6.15. That part is AOT-friendly once the game's own codegen/native blockers are fixed.

The only Harmony use inside upstream SMAPI itself:

| Location | Behavior | No-JIT action |
|---|---|---|
| `SCore.cs:286-288` | if `Settings.FixHarmony` (default `true`, `SConfig.cs:30,90-91`) calls `MiniMonoModHotfix.Apply()` | Disable `FixHarmony` and compile out/remove `MiniMonoModHotfix` in no-JIT mode. This hotfix only addresses a .NET Framework `GetFields` ordering bug, not Mono/Switch. |
| `Framework/TemporaryHacks/MiniMonoModHotfix.cs:53-68` | `new Harmony("MiniMonoModHotfix")` then `harmony.Patch(...transpiler: ResolveTokenFix)` on `HarmonyLib.MethodBodyReader.ReadOperand` and `MonoMod.Utils.DynamicMethodDefinition+<>c__DisplayClass3_0.<_CopyMethodToDefinition>g__ResolveTokenAs\|1` | Remove; it cannot run without IT generation and is unnecessary on Mono. |
| `SCore.cs:593-596` | `HarmonyLib.Harmony.DEBUG` check/assignment each tick | Replace with no-op or remove under `SMAPI_NO_JIT`. |
| `Framework/Commands/HarmonySummaryCommand.cs:109-123` | Calls `Harmony.GetAllPatchedMethods()`, `Harmony.GetPatchInfo` | Replace implementation under no-JIT with a reader of the baked patch plan (no live Harmony). |
| `Framework/ModLoading/Rewriters/StardewValley_1_5/HarmonyRewriter.cs:20-27` | Detects references to `0Harmony` and flags `PatchesGame` warning | Keep for offline scan diagnostics; not a runtime detour. |
| `Framework/Reflection/InterfaceProxyFactory.cs:23-27` | `AssemblyBuilder.DefineDynamicAssembly` + Pintail `ProxyManager` (Reflection.Emit/TypeBuilder/ILGenerator via Pintail) | Replace with direct cast + build-time generated proxies (§5). |

### 2.2 How SMAPI loads mods and validates manifests

Flow in upstream 4.5.2:

1. **Scanning.** `SCore.InitializeBeforeFirstAssetLoaded` (`SCore.cs:405`) loads `ModToolkit`, mod database and blacklist, then calls `resolver.ReadManifests(...)` (`SCore.cs:480`). `ModResolver.ReadManifests` (`ModResolver.cs:30-75`) loops `toolkit.GetModFolders(...)` from `ModScanner.GetModFolders` (`ModScanner.cs:103,113,205`), checks the blacklist, applies mod-database defaults, and creates `ModMetadata`.
   - `ModScanner.ReadFolder` (`ModScanner.cs:128`) finds `manifest.json` (optionally case-insensitively), parses it with `JsonHelper.ReadJsonFileIfExists<Manifest>` into `Manifest` model, classifies `ContentPack` vs `Smapi` vs invalid (`:166-184`), and handles dot-folders, XNB-only folders, Vortex folders, empty folders, and installer folders.
2. **Validation.** `ModResolver.ValidateManifests` (`ModResolver.cs:88-190`): applies mod-database status (`Obsolete`/`AssumeBroken`), checks `MinimumApiVersion` (`:137`) and `MinimumGameVersion` (`:144`), calls `ManifestValidator.TryValidateFields` (`:151`; implementation `SMAPI.Toolkit/Framework/ManifestValidator.cs:17-110`: mutually exclusive `EntryDll`/`ContentPackFor`, required `Name`/`Version`/`UniqueID`, slug format, dependency fields), checks `EntryDll` exists (`:158-166`), and rejects duplicate `UniqueID`s (`:170-188`).
   - `ManifestValidator` lines 29-48 validate `EntryDll` vs `ContentPackFor`; lines 55-76 required fields; lines 79-82 ID format; lines 85-108 dependency format.
   - These checks are pure managed data logic and do not need JIT; they can run offline (recommended) or at runtime over a static manifest list.
3. **Ordering.** `ApplyLoadOrderOverrides` (`ModResolver.cs:193`) and `ProcessDependencies` (`:223-385`) do cycle detection, required/optional dependency resolution, minimum versions, and mod-database `IgnoreDependencies` handling. `SCore.cs:494-510` applies early/late overrides and dependency ordering.
4. **Assembly loading/rewriting.** `SCore.LoadMods` (`SCore.cs:1951`) creates `AssemblyLoader` (`:1957`) and `InterfaceProxyFactory` (`:1961`), then `TryLoadMod` for each mod (`:2053`). For an assembly mod, `modAssembly = assemblyLoader.Load(mod, assemblyFile, assumeCompatible)` (`:2134-2138`).
   - `AssemblyLoader.Load` (`AssemblyLoader.cs:111-186`) recursively reads the mod and local dependency DLLs with Mono.Cecil (`:253-305`), runs `RewriteAssembly` (`:326-414`) with handlers from `InstructionMetadata.GetHandlers` (`Metadata/InstructionMetadata.cs:45-360`), optionally writes the rewritten assembly to a `MemoryStream` and calls `Assembly.Load(bytes, symbols)` (`AssemblyLoader.cs:172`), or `Assembly.UnsafeLoadFrom(path)` (`:178`).
   - Rewriters (`InstructionMetadata.cs:45-310`): `ReplaceReferencesRewriter` for game 1.5/1.6 type/member moves and facade methods (many `StardewValley_1_6/*Facade` classes), XNA→MonoGame facade, heuristic field/method rewriters, 32→64-bit rewriter, and 1.5 `HarmonyDetector`. This is **offline-compatible Cecil rewriting** and should be reused by the build tool instead of executed at runtime on Switch.
   - Platform map (`Constants.cs:299-328`): maps `SMAPI.Toolkit.CoreInterfaces`→current SMAPI assembly, XNA assemblies→MonoGame, `Netcode`/`StardewValley`→game assembly; removes old assembly refs.
5. **Instantiation.** `TryLoadModEntry` (`SCore.cs:2300-2323`) scans `modAssembly.DefinedTypes` for exactly one non-abstract `Mod` subclass, then `modAssembly.CreateInstance(typeName)`. `SCore.LoadMods` builds all helpers (`ModHelper`, `ModEvents`, `GameContentHelper`, `ModContentHelper`, `ContentPackHelper`, `DataHelper`, `ReflectionHelper`, `ModRegistryHelper`, `MultiplayerHelper`, `TranslationHelper`; `:2192-2206`), then calls `mod.Entry(helper)` and `mod.GetApi()` (`:2005-2035`).
6. **Content packs.** `TryLoadMod` (`SCore.cs:2110-2124`) creates `ContentPack` from the folder + manifest, with `ModContentManager`/`TranslationHelper`; no assembly is loaded. `SCore.CreateFakeContentPack` (`:2265-2295`) allows mods to create in-memory content packs.
7. **Post-load.** `CheckForUpdatesAsync` (`SCore.cs:517,1653`) uses `HttpClient`/SMAPI web API; `GenericModConfigMenuIntegration.Register` (`:521`) calls `GetApi<IGenericModConfigMenuApi>`.

Runtime-specific blockers in this flow: `InterfaceProxyFactory` (unconditional), `AssemblyLoader.Load` (`Assembly.Load(byte[])`/`UnsafeLoadFrom`), `AppDomain.AssemblyResolve` (`SCore.cs:250`; `Program.cs:40,65-100`), and `InterfaceProxyFactory`/Pintail. Manifest scanning/validation/ordering itself is AOT-safe data logic.

### 2.3 Dynamic-code / reflection surface in upstream SMAPI source

| Area | File(s) and line evidence | Why it fails under no-JIT | AOT-safe replacement |
|---|---|---|---|
| Interface proxies | `Framework/Reflection/InterfaceProxyFactory.cs:2,23-27` (`using System.Reflection.Emit`; `AssemblyBuilder.DefineDynamicAssembly`; `new ProxyManager<string>(moduleBuilder, ...)`) | Pintail emits a dynamic proxy assembly/type at runtime. Also constructed unconditionally in `SCore.LoadMods` (`SCore.cs:1961`). | `NoJitInterfaceProxyFactory`: try `api as TInterface`; else look up a build-time generated proxy type for `TInterface` (generated by Cecil into a baked assembly); else log and return `null`. Remove Pintail at runtime. |
| Content base load proxy | `Framework/ContentManagers/BaseContentManager.cs:322-337`, esp. `:329` `method.MakeGenericMethod(typeof(T))`, `:330` `method.MethodHandle.GetFunctionPointer()`, `:331` `Activator.CreateInstance(typeof(Func<string,T>), this, pointer)` | Runtime generic method instantiation + function-pointer delegate construction over the base `ContentManager.Load<T>`. Full AOT cannot JIT missing instantiations, and `GetFunctionPointer`/function-pointer delegate ctor is unsupported/risky on static AOT. | Replace `RawLoad<T>` cache branch with direct protected `ReadAsset<T>` + `LoadedAssets` access (both accessible from `BaseContentManager : LocalizedContentManager : ContentManager`): normalize key, check `LoadedAssets`, call `ReadAsset<T>(assetName.Name, ...)`, store `LoadedAssets[key]`. See decompiled `ContentManager.cs` (`Load<T>` at line 195, `ReadAsset<T>` at 242, `LoadedAssets` at 37) and `LocalizedContentManager.cs:373`. No reflection/function pointer. |
| Editor recursion | `Framework/ContentManagers/GameContentManager.cs:217-226`, esp. `:223-224` `GetMethod(nameof(this.ApplyEditors), NonPublic|Instance)!.MakeGenericMethod(actualType).Invoke(...)` | Runtime `MakeGenericMethod` for actual asset type (`Dictionary<,>`, `List<>`, `Texture2D`, `Map`). | Refactor `ApplyEditors<T>` to call a non-generic `ApplyEditorsCore(info, asset, ops, typeof(T))`; on the actual-type special case call `ApplyEditorsCore(..., actualType)`; validate with `expectedType.IsAssignableFrom(asset.Data.GetType())` instead of `is T`. Removes `MakeGenericMethod` entirely. |
| Mod PNG loading via native Skia | `Framework/ContentManagers/ModContentManager.cs:10,227-247`, esp. `:231` `SKBitmap.Decode(stream)`, `:236` `SKPMColor.PreMultiply(bitmap.Pixels)` | `SkiaSharp.dll` P/Invokes `libSkiaSharp`. | Replace with managed PNG decode (e.g., pure-managed PNG reader using `System.IO.Compression.DeflateStream` + unpack filters, or a pure-managed image library) and premultiply in C#; keep `RawTextureData`. |
| Harmony hotfix | `SCore.cs:287-288`; `TemporaryHacks/MiniMonoModHotfix.cs:53-68` | Uses Harmony/MonoMod IL rewriting and Reflection.Emit through Harmony. | Compile out in no-JIT mode; set `FixHarmony=false`. |
| Harmony summary | `Commands/HarmonySummaryCommand.cs:109-123` | Calls live Harmony patch registry. | Read baked patch-plan JSON instead (`HarmonyPlanRegistry`); no `Harmony` runtime. |
| `Assembly.Load` / runtime mods | `Framework/ModLoading/AssemblyLoader.cs:146-179` (`Assembly.Load(bytes)` at `:172`, `UnsafeLoadFrom` at `:178`); `Program.cs:95` (`Assembly.LoadFrom`); `SCore.cs:250` `AssemblyResolve` | Loaded IL requires JIT/interpreter; AOT images cannot compile new mods. | Offline Cecil rewriting + AOT compilation + generated static mod catalog. |
| Reflection property delegates | `Framework/Reflection/ReflectedProperty.cs:59-61` (`Delegate.CreateDelegate` for `get_`/`set_`) | Usually works in Mono AOT if delegate types/methods are preserved, but can fail for generic/inherited/value-type cases. | Wrap in try/catch and fall back to `PropertyInfo.GetValue/SetValue`; or use direct reflection always. Low risk but test. |
| `AppDomain`/console/process | `Program.cs:36,40,170-186,264-265`; `LogManager.cs:77-94,130,160-161,207,219`; `SCore.cs:397,534,1614-1621`; `LowLevelEnvironmentUtility.cs:21-23,88-130` | `Console.Title`/`ReadKey`/`ReadLine`/colored console, `Environment.Exit`, Windows registry, `Process.Start("getprop")`, `[DllImport("libc")] uname` (Switch is not Linux/Windows and has no terminal). | Host mode: file logging only, no console thread, no `Environment.Exit` (return to host), compile out Windows registry, compile-time platform `Switch`, no `uname` P/Invoke. |

Outside SMAPI's own source, `Newtonsoft.Json` is used pervasively for manifests, config, content packs and `IModContentHelper` (`Toolkit/Serialization/JsonHelper.cs:25-152`) and brings the `Expression.Compile` issue from §1 row 6.

### 2.4 Fork's current architecture vs upstream

The fork does **not** currently use upstream SMAPI's engine; it has a separate shim/engine (`src/managed/SwitchSMAPI`, `src/compat/StardewModdingAPI`):

- `Core/Program.cs:57` calls `GamePatcher.Apply(...)`; `:74-76` creates a `Harmony("switch.smapi.platform")` and applies `EnvironmentEmulator`/`ProcessEmulator`; `:93` calls `ModLoader.LoadMods(MODS_ROOT)`.
- `Framework/Patching/HarmonyPatcher.cs` (`class GamePatcher` at `:15`) creates `new Harmony("com.switch-smapi.core")` (`:33`) and calls `s_harmony.Patch(...)` for Update/Draw/NewDay/Save/LoadSave/ExitToTitle/ActiveMenuChanged/TimePassed (`:43-50,75,107,130,152,184,247`). This duplicates a subset of events that upstream 4.5.2 gets from subclassing/polling/`ModHooks`; it should be retired for the no-JIT route.
- `Core/ModLoader.cs:52-114` hooks `AppDomain.AssemblyResolve` and calls `Assembly.LoadFrom`; `:116-131` scans `SMAPI/Mods`; `:313` `Assembly.LoadFrom(candidate.DllPath)`; `:375/:424` `Activator.CreateInstance`; `:404/:514` invokes `Entry`. Runtime loading cannot work in an AOT-only NRO.
- `PlatformEmulation/EnvironmentEmulator.cs:23-34` and `ProcessEmulator.cs:12-24` are Harmony patches of BCL/game methods; replace with host environment/path setup and offline/game-level no-op (or compile-time wrappers), not runtime detours.
- `SwitchSMAPI.csproj` targets `netstandard2.0`, references `Lib.Harmony 2.3.3` at compile time while copying upstream `0Harmony.dll` 2.2.2 at runtime (`AUDIT.md:77`); neither version can work under no-JIT.

The fork `GamePatcher` groups map onto upstream mechanisms without Harmony: `Update` → `SCore.OnGameUpdating`/`OnPlayerInstanceUpdating` polling (`SCore.cs:561,661`); `Draw` → `SGame._draw` (`SGame.cs:245`) and `ModHooks.OnRendering/OnRendered`; `NewDay` → `SModHooks.OnGame1_NewDayAfterFade` (`SModHooks.cs:59`) raising `DayEnding` before and `DayStarted` via polling after save; `Save`/`LoadSave` → `Context.IsSaving()`/loader-state polling (`SCore.cs:711-878`); `ActiveMenuChanged` → `WatcherCore` active-menu snapshot; `TimePassed` → `TimeChanged` polling (`SCore.cs:1055-1062`); `ExitToTitle` → `SGame.CleanupReturningToTitle` (`SGame.cs:288`) and `LoadStage`/`ReturnedToTitle`. **No pre-applied Harmony patches are required for SMAPI's own event system in 4.5.2** — only mods' Harmony patches need the offline applier.

**Recommendation:** make the no-JIT path use the full upstream SMAPI 4.5.2 engine (net6.0) built with `SMAPI_NO_JIT`/`SMAPI_FOR_SWITCH`, and keep the fork only as the source of the public API shim if needed. The partial `netstandard2.0` shim cannot compile the upstream engine (it already had to replace many C# 12/net6 features and stub `SCore`/`Constants`/events; `AUDIT.md:53-77`).

---

## 3. Desktop Stardew Valley 1.6.15, MonoGame and dependencies under no-JIT

### 3.1 Managed dynamic code in `Stardew Valley.dll`

Verified by IL scan (counts across the assembly: `Reflection.Emit` 79, `DynamicMethod` 21, `AssemblyBuilder` 2, `DefineDynamicAssembly` 1, `ILGenerator` 32, `TypeBuilder` 4, `LambdaExpression.Compile` 7, `Marshal.GetFunctionPointerForDelegate` 1, `GetDelegateForFunctionPointer` 0, `pinvokeimpl` 9, `MakeGenericMethod` 6, `MakeGenericType` 5).

| Type / method | Evidence | Behavior / no-JIT impact | Offline fix |
|---|---|---|---|
| `StardewValley.GameRunner..ctor` → `LocalMultiplayer.Initialize` → `GenerateDynamicMethodsForStatics` | `StardewValley.il:356483` (call in ctor), `:355241` (`Initialize` calls `GenerateDynamicMethodsForStatics`), `:355483` `AssemblyBuilder.DefineDynamicAssembly(RunAndCollect)`, `:355485` `DefineDynamicModule`, `:355488/355511` `DefineType/DefineField`, `:355530` `CreateType()`, `:355545/355663/355751` `new DynamicMethod(..., typeof(Game1).Module, skipVisibility: true)`, `:355548...` `ILGenerator.Emit`, `:355649/355737/355825` `CreateDelegate` | Generates a runtime `StardewValley.StaticInstanceVars` type and three dynamic methods (`SetStaticVarsToDefault`, `SaveStaticVars`, `LoadStaticVars`) over every `[InstancedStatic]`/`[InstanceStatics]` static field in game/mod assemblies. Called from the `GameRunner` constructor **before any game loop**; fatal on no-JIT. | Patch `LocalMultiplayer.Initialize` to `ret`; patch `GameRunner.AddGameInstance` to skip `Activator.CreateInstance(LocalMultiplayer.StaticVarHolderType)` (`:357000`); patch `GameRunner.SetInstanceDefaults` to `ret`; `SaveInstance`/`LoadInstance` are no-ops unless `LocalMultiplayer.IsLocalMultiplayer()` (gameInstances.Count > 1) except `LoadInstance` sets `Game1.game1` first (`:357720-357763`), so single-player is safe. Split-screen is unsupported. |
| `GameRunner.SetInstanceDefaults` → `Force.DeepCloner.DeepClone<object>` | `StardewValley.il:357667` call; `GameRunner.cs` decompiled line 403; `Force.DeepCloner.Helpers.ClonerToExprGenerator` calls `LambdaExpression.Compile()` at IL `:51361,51481,51538,51588`; `DeepClonerExprGenerator` at `:53434,53581,53717`; `DeepClonerGenerator`/`ShallowClonerGenerator` also use `MakeGenericMethod`/`MakeGenericType` | Deep-clones static field defaults for split-screen; expression compilation produces dynamic methods at runtime. | Made unreachable by `SetInstanceDefaults` no-op; optionally strip `Force.DeepCloner.*` types from the AOT image to avoid compiling dead `Expression.Compile` calls. |
| `StardewValley.KeyboardInput.Initialize` / `KeyboardDispatcher..ctor` | `Game1.Initialize` IL `:280546` `new KeyboardDispatcher`; `KeyboardDispatcher..ctor` `:351712` calls `KeyboardInput.Initialize`; `KeyboardInput` P/Invoke `Imm32.dll` (`:351327,351334`), `user32.dll` (`:351342,351353`); `:351387` `Marshal.GetFunctionPointerForDelegate<WndProc>`; `:351389` `SetWindowLong`; `:351394` `ImmGetContext` | **Unconditional** Win32 IME/window-proc hook at game initialization. P/Invoke libraries do not exist on Horizon and dynamic function-pointer delegate construction is not AOT-safe. | Patch `KeyboardInput.Initialize` to `ret` (or `KeyboardDispatcher..ctor` to skip the call). Keep MonoGame SDL text input; optionally implement Switch on-screen keyboard via libnx `swkbd`. |
| `StardewValley.GameRunner` exit lambda | `StardewValley.il:357835-357836` `Process.GetCurrentProcess().Kill()` inside `Exiting += ...` lambda in ctor | `System.Diagnostics.Process` unsupported/stubbed; killing process bypasses SMAPI/host cleanup. | Replace with `Environment.Exit(0)`/host quit callback, or rely on MonoGame exit path. |
| `StardewValley.Game1.takeMapScreenshot` | `StardewValley.il:326095` `SKSurface.Create`, `:326335` `new SKBitmap`, `:326338` `GetPixels`, `:326420` `new SKPaint`, `:326423-326437` `SKCanvas.DrawBitmap`, `:326470` `Snapshot`, `:326473` `SKImage.Encode`, `:326477` `SKData.SaveTo` | Only SkiaSharp usage in game code; linked to map screenshot feature. Calls native `libSkiaSharp`. | Patch method to return `null` (or implement PNG encode with a managed encoder). Remove `SkiaSharp` native dependency if SMAPI PNG path is also replaced. |
| `StardewValley.SaveGame..cctor` and `SaveSerializer.GetSerializer` | `StardewValley.il:551912-551981` five `new XmlSerializer(typeof(...), extraTypes)` calls (SaveGame, Farmer, GameLocation, DescriptionElement, LegacyDescriptionElement); `:716071` `new XmlSerializer(type)` in `SaveSerializer.GetSerializer`; custom `Vector2Serializer/Reader/Writer` at `:716241-716520` manually handle `Vector2`; `NetRefBase<T,TSelf>.Serializer` used in save/net serialization (e.g., `:812724`, `:821082`) | The game-folder .NET 6 `System.Private.Xml.XmlSerializer` uses `System.Xml.Serialization.Compiler`/`TempAssembly`/Reflection.Emit `CodeGenerator` when dynamic code is supported (`XmlSerializer_impl.cs:240,340-363,460`; `Xml_TempAssembly.cs:7,421`). When `RuntimeFeature.IsDynamicCodeSupported` is false, it switches to `SerializationMode.ReflectionOnly` (`XmlSerializer_impl.cs:105-116`) and uses `ReflectionXmlSerializationReader/Writer` (`:460,564`). **Caveat:** mono-nx uses Mono's own class libraries, not the game-folder .NET 6 runtime DLLs; Mono's `XmlSerializer` may lack that reflection fallback and emit IL/CodeDom differently. Verify on the actual runtime. | Test `RuntimeFeature.IsDynamicCodeSupported` and `new XmlSerializer(typeof(SaveGame))` on mono-nx early. If dynamic mode is selected: force `SerializationMode.ReflectionOnly` if Mono supports it, or pre-generate serializers (sgen/Mono `XmlSerializers.dll` loaded via `TempAssembly.LoadGeneratedAssembly`/`XmlSerializer` pregen mode), or replace with a custom save serializer. Reflection mode is slower and needs all serialized types/private fields preserved (no trimming). |
| `StardewValley.Internal.StaticDelegateBuilder.TryCreateDelegate<TDelegate>` | Decompiled `StaticDelegateBuilder.cs`: `Type.GetType(text)`, `type.GetMethod(text2, BindingFlags...)`, `(TDelegate)Delegate.CreateDelegate(typeof(TDelegate), null, method)` | Used for config-driven static method delegates (trigger actions etc.). No codegen, but reflection + `Delegate.CreateDelegate` requires target methods/metadata preserved and delegate generic instantiations compiled. | Keep; ensure all mod/game methods can be AOT-compiled and metadata kept. Test trigger actions from baked mods. |
| `Netcode.NetRefTypes.ReadType/WriteType` | `StardewValley.il:47734` `Type.MakeGenericType`; `:47791-47795` scans `AppDomain.CurrentDomain.GetAssemblies()` and `Assembly.GetType(typeName)` | Used by Netcode for generic reference types in network/save serialization; runtime generic construction can fail if instantiation was not AOT-compiled. | Identify types actually passed; force AOT instantiations (dummy generic references) for mod-defined NetFields; reject dynamic types not known at build time. |
| `StardewValley.Program.get_sdk` / `SteamHelper` | `StardewValley.il:543034-543053` getter: `new SteamHelper()` at `:543044`, fallback `new NullSDKHelper()` at `:543049`; `SteamHelper.Initialize` calls `SteamAPI.Init()` (`:703351`), `GalaxyInstance.Init` (`:703424`); `Update` calls `SteamAPI.RunCallbacks` (`:703998`); `Shutdown` calls `SteamAPI.Shutdown` (`:704032`) | Hard-coded Steam build. `Steamworks.NET` P/Invokes `steam_api64`; `GalaxyCSharp` P/Invokes `GalaxyCSharpGlue`; shutdown is unguarded. `Program.sdk` is used at `GameRunner..ctor` (`:356444-356445`), `GameRunner.Initialize` (`:356772-356773`), etc. | Patch `Program.get_sdk` IL to construct `NullSDKHelper` instead of `SteamHelper` (`:543044` `newobj` change). Verify title/connection flow with `NullSDKHelper` (`ConnectionFinished=true`, no networking); single-player only. If `SteamHelper` types remain referenced, provide managed no-op stub assemblies for `Steamworks.NET`/`GalaxyCSharp` generated from metadata (no P/Invoke) or exclude/rewrite the SDK types. |
| `LWJGL.LZ4` / `LZ4NetCompression` | P/Invoke `liblwjgl_lz4` at `StardewValley.il:50727,50736,50748`; `Program..cctor` sets `defaultCompression = new LZ4NetCompression()` at `:543775`; `LZ4NetCompression` at `:835381` (compress/decompress via `Marshal.AllocHGlobal`, `LZ4.*`) | Native Windows `liblwjgl_lz4.dll` is not available on Switch; P/Invoke calls occur when net messages are compressed/decompressed (multiplayer) and static linking may require symbols. | Patch `Program..cctor` to use existing `NullNetCompression` (`:93328-93340` references it) or replace `LWJGL.LZ4` body with managed LZ4. Single-player needs no network compression; multiplayer is out of scope. |
| `DesktopClipboard` / `NativeClipboard` / `TextCopy` | `StardewValley.il:119429` `SdlClipboard.GetText`, `:119446` `TextCopy.ClipboardService.GetText`, `:119487/:119498` SetText; `WindowsSdlClipboard` P/Invoke `"SDL2.dll"` at `:837042,837047`; `SdlClipboard` selects platform via `RuntimeInformation.IsOSPlatform` | On Switch, platform detection falls to `PlatformClipboard = null`; `DesktopClipboard.GetText/SetText` then calls TextCopy (P/Invoke `user32.dll`) unguarded -> failure when copy/paste is used. | Patch `DesktopClipboard.GetText/SetText` to no-op/empty or route to a Switch clipboard implementation; strip TextCopy/native path. |
| `Environment.GetFolderPath` / save paths | `Program.GetAppDataFolder` / `GetLocalAppDataFolder` (decompiled `Program.cs` ~lines 80-120) use `Environment.GetFolderPath(ApplicationData/LocalApplicationData)`; SMAPI `Constants.DataPath` (`Constants.cs:89,92,95`) does the same | On Horizon, Mono likely has no `$HOME`/XDG env and returns empty/cwd-relative paths, breaking saves/data. | Set `HOME`, `XDG_DATA_HOME`, `XDG_CONFIG_HOME` to writable SD paths in native launcher before Mono init, and/or offline-patch game/SMAPI path methods to a host-provided root. Do not rely on runtime Harmony `EnvironmentEmulator`. |
| `System.Reflection.Emit` type references in `System.Private.Xml`/`System.Linq.Expressions` | `System.Private.Xml` contains `XmlSerializationILGen`/`CodeGenerator`/`TempAssembly`; `System.Linq.Expressions` contains `LambdaExpression.Compile` | These framework implementations are AOT-compiled; calls into dynamic-code paths must be avoided (XmlSerializer mode; no `Expression.Compile`). Merely referencing `Expression.Compile` in dead code is fine unless AOT compiler/linker rejects it; verify. |

Other IL scan facts for `Stardew Valley.dll`: no `Calli`, no `GetDelegateForFunctionPointer`, no `DispatchProxy`, no `Assembly.Load`, no `AssemblyLoadContext`, no `FormatterServices`/`GetUninitializedObject`, no `RuntimeHelpers.PrepareMethod`. `Activator.CreateInstance` appears in many places (e.g., `LocalMultiplayer` static holder, `NetRefBase.createType`); reflection creation itself is AOT-compatible if types/metadata are preserved.

### 3.2 Native dependencies and P/Invoke inventory

| Native library / P/Invoke | Managed caller(s) | Evidence | Strategy |
|---|---|---|---|
| `steam_api64` | `Steamworks.NET.dll` (67 types, many `pinvokeimpl("steam_api64" cdecl)` e.g. `Steamworks.NET.il:30060+`) called by `StardewValley.SDKs.Steam.SteamHelper`, `SteamNetClient/Server` | P/Invoke scan; `Program.get_sdk` `:543044`; `SteamHelper.Initialize` `:703351` | No Steam on Switch. Patch `Program.get_sdk` to `NullSDKHelper`; provide metadata-preserving no-op stub `Steamworks.NET.dll` (or strip/rewrite methods). Disable multiplayer UI. |
| `GalaxyCSharpGlue` (+ `Galaxy64.dll`) | `GalaxyCSharp.dll` (231 types, `pinvokeimpl("GalaxyCSharpGlue" ...)` e.g. `GalaxyCSharp.il:896,2976+`), used by `GalaxyHelper` and `SteamHelper.Initialize` (`:703424`) | P/Invoke scan | Not needed once `SteamHelper` is bypassed. Stub `GalaxyCSharp.dll` (metadata-only/no-op P/Invoke) or remove SDK types; never ship `GalaxyCSharpGlue`/`Galaxy64`. |
| `libSkiaSharp` | `SkiaSharp.dll` (155 types, many `pinvokeimpl("libSkiaSharp" cdecl)` e.g. `SkiaSharp.il:53536+`); game `Game1.takeMapScreenshot` (`:326095+`); SMAPI `ModContentManager` (`:231,236`) | P/Invoke scan + SMAPI source | Remove calls: patch `takeMapScreenshot`; replace SMAPI PNG decode with managed decoder. Then `SkiaSharp.dll` can be excluded/stubbed. Building SkiaSharp native for Horizon is a large port and not recommended for v1. |
| `liblwjgl_lz4` | `LWJGL.LZ4` in `Stardew Valley.dll` (`StardewValley.il:50727-50748`) | P/Invoke scan | Switch `Program.defaultCompression` to `NullNetCompression`, or managed LZ4. Do not link Windows DLL. |
| `SDL2.dll` (via P/Invoke) | `StardewValley.NativeClipboard.WindowsSdlClipboard` (`:837042,837047`) | P/Invoke scan | Patch `DesktopClipboard`; SDL clipboard not needed. Note: MonoGame's SDL use is dynamic, not DllImport (next row). |
| `Imm32.dll`, `user32.dll` | `StardewValley.KeyboardInput` (`:351327-351353`) | P/Invoke scan | No-op `KeyboardInput.Initialize`; strip Win32 methods/attributes or ensure AOT/linker doesn't need unresolved imports. |
| `user32.dll` | `TextCopy.dll` (strings `User32.dll`/`user32.dll`, `TextCopy_ProcessedByFody`) used by `DesktopClipboard` (`:119446,119498`) | Strings + IL | Patch `DesktopClipboard`; remove TextCopy path. |
| `kernel32`, `libdl.so.2`, `/usr/lib/libSystem.dylib`, `libc` | MonoGame `FuncLoader` (`MonoGame.Framework.il:106560-106807`); `CurrentPlatform` `libc`; SMAPI `LowLevelEnvironmentUtility.uname` (`LowLevelEnvironmentUtility.cs:21-23`) | P/Invoke scan | Replace MonoGame loader with static binding; compile out `LowLevelEnvironmentUtility` platform probing on Switch. |
| SDL2 / OpenAL / soft_oal (dynamic lookup, not DllImport) | MonoGame 3.8.0 `Sdl` (`MonoGame.Framework.il:6529-6550`, `Sdl.cs:388+`), `OpenAL` (`Marshal.GetDelegateForFunctionPointer` hits in `XRamExtension`, `EffectsExtension`, etc.) | IL scan | Use a MonoGame build with static DllImport/static linking (`DesktopVK` plan + statically linked SDL2/FAudio/Vulkan/NVK), or rewrite MonoGame bindings to `[DllImport("SDL2")]`/`__Internal` and link. Verify every `FuncLoader` call is gone. |
| Vulkan/NVK, SDL2, FAudio (future runtime) | Not in current game dependencies except desktop `SDL2.dll`/`soft_oal.dll`/OpenAL dylibs | Game dir listing | Must be cross-compiled/static for ARM64 Horizon by the StardewMAPI-nx toolchain; not a game-managed DLL. Keep in milestone 1/2, separate from mod AOT work. |

Pure-managed dependencies (no P/Invoke/Reflection.Emit found in IL scan): `xTile.dll`, `Lidgren.Network.dll`, `BmFont.dll`, `CPExtBmFont.dll`, `StardewValley.GameData.dll`; `System.Data.HashFunction.xxHash` is managed. `BmFont`/`xTile`/`XMLExt` should still be checked for dynamic code/reflection via scanner (none found in their IL).

### 3.3 MonoGame 3.8.0 DesktopGL details

- `Stardew Valley.deps.json` pins `MonoGame.Framework.DesktopGL/3.8.0.1641` (and runtime pack .NET 6.0.32 win-x64). Current MonoGame uses SDL2 + OpenGL (DesktopGL), not Vulkan.
- `MonoGame.Framework.Utilities.FuncLoader.LoadLibraryExt` searches `Path.GetDirectoryName(Assembly.Location)`, `runtimes/<rid>/native`, etc., calls `LoadLibraryW`/`dlopen`, `GetProcAddress`/`dlsym`, then `Marshal.GetDelegateForFunctionPointer<T>`.
- `Sdl.GetNativeLibrary` chooses `"SDL2.dll"`, `"libSDL2-2.0.so.0"`, `"libSDL2-2.0.0.dylib"`, or `"sdl2"` based on `CurrentPlatform.OS`. On Switch, `CurrentPlatform` returns unknown/Windows/Linux depending on Mono's `OperatingSystem`; either way no matching dynamic loader exists.
- OpenAL bindings similarly use dynamic loading and function pointer delegates (`XRamExtension`, `EffectsExtension`).
- The StardewMAPI-nx design specifies MonoGame `DesktopVK` 3.8.5+ with SDL2 + Vulkan + FAudio and NVK. That is a **different managed assembly** than the game's 3.8.0 DesktopGL. Plan for API compatibility testing against Stardew 1.6.15 (built against 3.8.0) and verify DesktopVK's own P/Invoke strategy under mono-nx; do not assume replacing `MonoGame.Framework.dll` is drop-in until tested.

### 3.4 Newtonsoft.Json 13.0.4 details

- `Newtonsoft.Json.Utilities.JsonTypeReflector.ReflectionDelegateFactory` returns `ExpressionReflectionDelegateFactory.Instance` unconditionally (decompiled `NJson_TypeReflector.cs:77`).
- `ExpressionReflectionDelegateFactory` builds expression trees and calls `LambdaExpression.Compile()` in `CreateParameterizedConstructor`, `CreateMethodCall`, `CreateDefaultConstructor`, `CreateGet`, `CreateSet` (`Newtonsoft.Json.il:80246,80321,80662,80772,80963,81089`). Some field/property setter overloads fall back to `LateBoundReflectionDelegateFactory.Instance` (`NJson_ExprFactory.cs:178,194`), but the default path is dynamic code.
- `LateBoundReflectionDelegateFactory` uses `MethodBase.Invoke`/`ConstructorInfo.Invoke`/`FieldInfo.GetValue/SetValue` (no expression compile). Patching the getter at `JsonTypeReflector.get_ReflectionDelegateFactory` to return `LateBoundReflectionDelegateFactory.Instance` is the minimal offline fix, or use a custom contract resolver/Json.NET fork.
- Json.NET is used for every manifest (`ModScanner.cs:162`), config (`SCore.cs:1412-1431`), content pack data, `helper.Data`, and `ModContentManager.LoadDataFile<T>` (`ModContentManager.cs:187-195`). If it fails, SMAPI cannot even load manifests. Test both reflection-based and many generic `DeserializeObject<T>` calls under AOT; keep metadata for all data model types.

### 3.5 .NET runtime / BCL APIs to watch on mono-nx

| API | Where | Risk under mono-nx | Mitigation |
|---|---|---|---|
| `System.Reflection.Emit`/`DynamicMethod`/`AssemblyBuilder` | LocalMultiplayer, Harmony, Pintail, `System.Private.Xml` dynamic mode | No dynamic code generation in no-JIT profile. | Offline patches; disable features; force reflection modes. |
| `System.Linq.Expressions.Compile` | Force.DeepCloner, Newtonsoft.Json, mods | No JIT; usually throws `PlatformNotSupportedException`/`ExecutionEngineException` unless interpreter enabled. | Remove calls or swap to reflection (Json.NET LateBound; disable DeepCloner path). |
| `MakeGenericMethod`/`MakeGenericType` at runtime | SMAPI `BaseContentManager`, `GameContentManager`, `ReplaceReferencesRewriter`; game `NetRefTypes`; mods | AOT needs precompiled generic instantiations; reference-type generics may share, value-type/generic-method instantiations may be missing. | Refactor SMAPI calls out; precompile known instantiations; scanner reports `MakeGeneric*` in mods; reject unsupported dynamic generics. |
| `RuntimeMethodHandle.GetFunctionPointer` / `Activator.CreateInstance(delegateType, target, ptr)` | SMAPI `BaseContentManager.cs:330-331` | Static-AOT function pointers/unmanaged calli and delegate-from-pointer are unreliable/unsupported. | Refactor `RawLoad` (see §2.3). |
| `Marshal.GetFunctionPointerForDelegate` / `GetDelegateForFunctionPointer` | Game `KeyboardInput`; MonoGame `FuncLoader`/OpenAL | Dynamic native calling conventions/pointers not supported reliably with static P/Invoke. | No-op/patch; static DllImport bindings. |
| `Assembly.Load`/`Assembly.UnsafeLoadFrom`/`Assembly.LoadFrom` | SMAPI `AssemblyLoader`/`Program`; fork `ModLoader` | Loads IL needing JIT; AOT assemblies must be linked/registered ahead of time. | Offline bake; static catalog; no runtime `.dll` loading. |
| `Assembly.GetExecutingAssembly().Location`, `AppDomain` assembly scanning | SMAPI `EarlyConstants.GamePath` (`Constants.cs:34`), `LocalMultiplayer`, `NetRefTypes`, fork `ModLoader` (`Assembly.Location`) | In AOT/NRO, `Location` may be empty; `GetAssemblies` may work but `LoadFrom` paths do not. | Host-provided `GamePath`/mod root; avoid `Location`; keep metadata. |
| `Environment.GetFolderPath`/`Environment.GetEnvironmentVariable`/`OSVersion` | Game `Program.GetAppDataFolder`, SMAPI `Constants.DataPath`, `LowLevelEnvironmentUtility.DetectPlatform` | Empty/wrong values on Horizon. | Launcher sets env (`HOME`, XDG dirs) or offline-patch path methods; compile-time platform constant. |
| `XmlSerializer` | Game save/serialization | .NET 6 desktop has a reflection fallback when dynamic code is unsupported, but mono-nx runs Mono's own class libraries; verify Mono's implementation. If it generates IL/CodeDom, save/load fails. | Verify with a save-type probe; force reflection/ref-safe mode if available, pre-generate serializers, or custom serializer; preserve metadata. |
| `System.Net.Http` / `WebClient` / HTTPS | SMAPI `CheckForUpdatesAsync`, blacklist update | Mono TLS/CA store, curl/network stack may be absent/limited; update checks are non-essential. | Disable `CheckForUpdates`, `CheckForBlacklistUpdates`; compile out network code under `SMAPI_NO_JIT`. |
| `Console`, `Process`, `Registry`, `Environment.Exit`, `Console.ReadKey` | SMAPI Program/LogManager/SCore, game `Process.Kill`, `LowLevelEnvironmentUtility` | No terminal/registry/process spawning on Horizon; blocking `ReadKey` would hang. | Host logging; no console input thread; offline patch/kill replacement; compile out Windows-only code. |
| `System.Diagnostics.StackTrace`/`StackFrame` in SMAPI | `ModRegistry.GetFrom(StackFrame)`, `DeprecationManager`, `IMonitor` caller detection | May return incomplete frames on AOT without debug info, but does not require JIT. | Low risk; test error attribution; optional disable. |
| Threads/Tasks/Timers/locks | SMAPI logging/console/update tasks; MonoGame/SDL | Basic threading works under Mono; avoid `Thread.Abort`, `Task.Run` fire-and-forget if unobserved exceptions. | Disable console/update tasks; keep tick/event code single-threaded; verify Mono GC/threads under Horizon. |
| `System.Text.RegularExpressions` (RegexOptions.Compiled) | SMAPI `ModScanner` etc. | `RegexOptions.Compiled` uses Reflection.Emit on .NET; Mono may fall back/interpreted. | Prefer non-compiled regex under `SMAPI_NO_JIT` (replace `RegexOptions.Compiled`); test mod scan. |
| Unsafe code/pointers (`fixed`, `Marshal.AllocHGlobal`) | `ModContentManager.LoadRawImageData` (removed), `LZ4NetCompression`, MonoGame | Unsafe managed code itself is AOT-fine; native calls are the issue. | Keep unsafe only for managed memory when needed. |
| Network/TLS (`HttpClient`, `WebClient`, `SslStream`, `X509Store`) | SMAPI `CheckForUpdatesAsync`/blacklist (`SCore.cs:1653-1840`); mods with update/download features | Horizon homebrew has no guaranteed CA store/TLS backend; certificate validation may fail or block. SMAPI update checks are non-essential. | Disable SMAPI network tasks under `SMAPI_NO_JIT`; classify mods requiring HTTPS/online services as unsupported unless a tested Mono TLS stack and CA bundle are supplied. |
| Cryptography (`MD5`/`SHA`/`RandomNumberGenerator`) | SMAPI content integrity hashes (`SCore.cs:1846-1900`); mods | Managed hashing generally works; cert/keystore-backed APIs may not; FIPS/native crypto differences. | Skip `CheckContentIntegrity` or precompute offline; test mod uses only managed primitives. |
| Compression (`System.IO.Compression`, `ZipFile`, zlib P/Invoke) | Mods/extractors; .NET/Mono class libraries; game has embedded pure-managed `Ionic.Zlib` | Mono may use native zlib or a native shim (`System.IO.Compression.Native`/libz); verify linked in mono-nx. | Prefer game's embedded `Ionic.Zlib` or pure-managed deflate; test `DeflateStream`/`GZipStream` in M1. |
| Globalization/ICU (`CultureInfo`, sorting, `DateTime` parsing) | Game `InvariantCulture` (game `Program.Main` sets invariant; SMAPI `Program.Main` sets invariant), mods may use cultures | Mono ICU/globalization data may be absent or invariant-only; culture-dependent mod code may behave differently. | Run game/SMAPI with invariant culture; document mod limitation; test `DateTime`/number/string comparisons in manifest/version parsing (SMAPI `SemanticVersion` uses invariant). |
| Desktop-only frameworks (`System.Drawing`, WinForms, WPF, Registry, Process.Start`, shell, `Microsoft.Win32`) | Mods; SMAPI's Windows-only registry conflict check is compiled under `#if SMAPI_FOR_WINDOWS` (`SCore.cs:1602-1647`) | Not present/supported on Horizon. | Scanner flags type references; stub/no-op or exclude mod; ensure no `SMAPI_FOR_WINDOWS` define. |

Additional no-JIT notes: Mono AOT requires metadata for game/SMAPI/mod types used by reflection (`AccessTools`, `Json.NET` LateBound, `XmlSerializer` reflection mode, `ReflectionHelper`, `GetCustomAttribute` in `ManagedEvent.Add`, `EventPriorityAttribute`). Do not trim/link away methods or private fields of baked assemblies. AOT compiler decisions on dead `Expression.Compile`/Reflection.Emit references should be verified in M1; if linking rejects them, strip or compile out the dead methods (DeepCloner, `takeMapScreenshot`, runtime update code).

---

## 4. Offline Harmony patch scanner/applier design

### 4.1 Goal and boundary

Build-time tool (runs on desktop .NET with JIT available) that takes the user's game DLLs + mod DLLs + load order and:

1. Applies SMAPI's Cecil compatibility rewriters to mod DLLs offline (reuse `InstructionMetadata` handlers / `AssemblyLoader.RewriteAssembly` logic without `Assembly.Load`).
2. Discovers Harmony patches in mod/SMAPI/MonoGame-source assemblies (and patches targeting mod DLLs).
3. Applies supported patches to IL using Mono.Cecil, producing patched assemblies for Mono AOT compilation.
4. Emits a patch plan JSON + a runtime `0Harmony` facade/plan registry so mods that still call `Harmony.PatchAll`/`Patch`/`Unpatch` at runtime can no-op safely and report status.

Target scope for patching: `Stardew Valley.dll`, SMAPI assemblies, baked mod assemblies, and optionally MonoGame if built from source. **Do not patch BCL/System.* or runtime `.dll`s that are not rebuilt/AOT-compiled**.

### 4.2 Discovery

Use Mono.Cecil with a resolver seeded like `Constants.ConfigureAssemblyResolver` (`Constants.cs:277-296`): game dir, SMAPI internal dir, each mod dir, dependency dirs; map `Stardew Valley`/`StardewValley`/`Netcode` to the game assembly; resolve SMAPI API types to the full SMAPI assemblies (or the fork's shims if kept). Detect Harmony by attribute/type namespace/full name, not by strong assembly version, so both `0Harmony` 2.2.2 and 2.3.x consumers match.

**A. Attribute patches**

- Scan all types and methods for `HarmonyLib.HarmonyPatch` / `HarmonyPatchAttribute` and the role attributes (`HarmonyPrefix`, `HarmonyPostfix`, `HarmonyTranspiler`, `HarmonyFinalizer`, `HarmonyPrepare`, `HarmonyCleanup`, `HarmonyTargetMethod`, `HarmonyTargetMethods`, `HarmonyReversePatch`, `HarmonyArgument`, `HarmonyPriority`, `HarmonyBefore`, `HarmonyAfter`, `HarmonyDelegate`, `HarmonyPatchCategory`, `HarmonyPatchAll`).
- Decode Cecil `CustomAttribute` constructor/named args:
  - class-level `[HarmonyPatch(typeof(T))]`, `[HarmonyPatch("MethodName")]`, `[HarmonyPatch(typeof(T), "MethodName")]`, `[HarmonyPatch(Type, string, Type[] argumentTypes)]`, `[HarmonyPatch(Type, string, MethodType)]` (`Normal`, `Getter`, `Setter`, `Constructor`, `StaticConstructor`), `[HarmonyPatch(Type[] argumentTypes)]`, named properties `Type`, `MethodName`, `MethodType`, `ArgumentTypes`, `Category`, `Priority`, `Before`, `After`.
  - method-level attributes merge with class-level (method-level overrides/narrows target). Infer role from `[HarmonyPrefix]` etc. or conventional method name (`Prefix`, `Postfix`, `Transpiler`, `Finalizer`) when no role attribute is present (Harmony supports both; validate).
  - `[HarmonyPrepare]`/`[HarmonyCleanup]`/target-method methods: record and attempt constant evaluation; if they cannot be statically evaluated, reject the patch class with a clear diagnostic (do not execute mod code blindly).
- `PatchAll` semantics:
  - Find calls to `Harmony.PatchAll()`, `PatchAll(Assembly)`, `PatchAll(Type)` and `Harmony.CreateClassProcessor(Type).Patch()` (and `PatchCategory` variants if Harmony version supports).
  - Resolve the target assembly/type from the call argument:
    - `PatchAll()` (no args): the assembly containing the calling method (usually the mod assembly).
    - `PatchAll(Assembly)`: resolve `typeof(X).Assembly` / constant Assembly value; if unknown, reject/flag.
    - `PatchAll(Type)`: type's assembly (Harmony applies all attributed patch classes in that assembly).
  - Enforce reachability: apply attributed classes in the target assembly only if a `PatchAll` call exists; if a mod has attributed classes but never calls `PatchAll`/manual `Patch`, do not apply them (unless explicitly overridden in build config).
  - Conditional calls (inside `if`/config/version check): IL flow analysis or simple block check flags them; default policy applies the patches and logs a warning (or allows a build-plan override `disabledPatchClasses`/`assumeEnabled`). Harmony categories/unpatch at runtime are not reproduced unless the runtime fallback (4.6) is enabled.
  - Replace/neutralize the `PatchAll` call in the compiled mod IL? Runtime `0Harmony` stub can no-op `PatchAll`; alternatively leave it (stub returns). Do not run real Harmony at runtime.

**B. Manual `Harmony.Patch` calls**

- Scan every method for `callvirt HarmonyLib.Harmony::Patch(...)` (and overloads / `PatchCategory` etc.). Track the `Harmony` owner ID: `new Harmony("id")`, static/instance field initialized with a constant, or `HarmonyMethod` owner names. Owner ID is needed for `[HarmonyBefore]`/`[HarmonyAfter]`/priority ordering; if unknown, synthesize `modId:patchSiteHash` and warn.
- Resolve the `original` `MethodBase` argument using a small abstract stack interpreter over the call-site basic block:
  - `ldtoken`/`typeof`/string constants/`ldc.i4`/arrays/well-known `BindingFlags` values.
  - `AccessTools.Method(Type|string type, string name, Type[] parameters?, Type[] generics?)`, `AccessTools.DeclaredMethod`, `AccessTools.PropertyGetter/Setter`, `AccessTools.PropertyIndexGetter/Setter`, `AccessTools.Constructor`, `AccessTools.TypeByName`, `AccessTools.Field`, `AccessTools.FirstMethod`, `AccessTools.MethodDelegate` (reject delegate wrappers as targets).
  - `Type.GetMethod(string, BindingFlags?, Binder?, Type[]?, ParameterModifier[]?)`, `Type.GetProperty(...).GetGetMethod/GetSetMethod`, `Type.GetConstructor(...)`, `MethodBase.GetMethodFromHandle(ldtoken)`.
  - Simple helper methods called with constants (inline a small evaluator or resolve to a target object at build time using Cecil metadata; if helper is complex, try host reflection evaluator against loaded game/mod assemblies — see 4.4).
  - `[HarmonyTargetMethod]`/`[HarmonyTargetMethods]`: run the same evaluator on the target method's IL if it is a simple return; otherwise mark unsupported (or evaluate in host sandbox as an opt-in).
- Resolve patch method arguments from the `HarmonyMethod` construction:
  - `new HarmonyMethod(Type, string)` / `new HarmonyMethod(MethodInfo)` / `HarmonyMethod` static factory; map stack/local/variable values through simple constant propagation. Harmony 2 `Harmony.Patch(original, prefix, postfix, transpiler, finalizer)` positional; 1.x `HarmonyMethod` overloads may differ — reject 1.x or map explicitly.
  - Patch class methods may also be referenced via `ldftn`/delegates? Harmony.Patch takes `HarmonyMethod`, not `MethodInfo` directly; support `HarmonyMethod.op_Implicit(MethodInfo)` if present.
- Record manual patch site and validate at build time. Replace/manual calls can remain in IL (runtime stub logs/no-ops) or be removed; keeping them lets runtime diagnostics report unexpected calls.

**C. Unsupported discovery patterns (must be reported, not silently ignored)**

- `Harmony.Patch` target computed from runtime config/file/reflection/string concatenation, loops, or unresolved helper return values.
- `HarmonyMethod` built dynamically from runtime lookup, patch methods found via reflection, generic patch methods selected at runtime.
- `Harmony.Unpatch*`/`UnpatchAll`/`UnpatchCategory` (unless using the static conditional dispatcher from 4.6), `Harmony.ReversePatch` (`[HarmonyReversePatch]`) unless explicitly implemented as call-original stub.
- `HarmonyDelegate`/patch factories (`[HarmonyPatch]` on methods returning `HarmonyMethod`/`MethodInfo`), `HarmonyPrepare`/`HarmonyCleanup` with non-trivial logic, `PatchAll` of dynamically loaded assembly.
- Patches targeting BCL/framework methods, native/internal runtime methods, or types not in the build inputs.
- 0Harmony 1.x (`HarmonyInstance` old API) — SMAPI's `HarmonyDetector` flags `0Harmony`; old API can be rejected with the same warning (SMAPI release notes 4.1.0 note Harmony 1.x mods are not rewritten).

### 4.3 Resolving targets and signatures precisely

- Build a Cecil type/member model and compare with Harmony's lookup semantics:
  - `AccessTools.Method` finds public/non-public static/instance, walks base types/interfaces; `AccessTools.DeclaredMethod` only declared type. Match overloads by parameter count/types (using type full names, byref/generic parameter positions, `Type[]` arguments). `nameof`/string names are exact.
  - Property getter/setter: `get_<Name>`/`set_<Name>` with `MethodType.Getter`/`Setter`, including indexers if supported; constructors `.ctor`/`.cctor`.
  - If multiple overloads match and no `ArgumentTypes`, Harmony itself may fail/ambiguous; record error.
  - Type resolution must run **after** SMAPI's `ReplaceReferencesRewriter` so mod references to old 1.5/1.6 names map to 1.6.15 types/facades; also resolve string type names against rewritten metadata (`AccessTools.TypeByName` across all input assemblies).
- Generic targets:
  - `[HarmonyPatch(typeof(Foo<>), "Bar")]` / `AccessTools.Method(typeof(Foo<>), ...)` resolves to the open generic type definition/method. Patch the generic definition body so all instantiations pick up the wrapper. This is broader than Harmony's runtime behavior if the mod only patched one closed instantiation; log a warning.
  - Closed generic targets (`typeof(Foo<int>)`, `MakeGenericType`/`MakeGenericMethod` with constants): resolving to the instantiated `MethodInfo` and patching the definition would alter all instantiations. Options: (a) reject in v1 with diagnostic; (b) with analyzer support, patch definition + emit an instantiation guard (`if (typeof(T) == typeof(int))` for definition-level patch) — complex; or (c) rewrite call sites of that closed instantiation to call a generated wrapper. Start with reject + explicit opt-in.
  - Patch methods that are themselves generic or whose parameter types involve unbound generic parameters: support only when they can be mapped to the target's generic parameters (`!!0`/`!0`); otherwise reject.
- Private members:
  - Target private fields/methods are fine because final injected IL lives **inside the target type's method**, so `ldfld`/`stfld`/`ldflda`/`ldsflda` and `call` to private members are legal (no `IgnoresAccessChecksTo` needed at runtime).
  - Patch class methods live in the mod assembly; their own IL cannot directly access another assembly's private members (C# wouldn't compile that without reflection). They receive private field values/refs via generated bindings (`___field`/`ref` parameters) or use reflection/AccessTools in their own code. This matches Harmony's parameter-binding model.
  - If a patch method uses `AccessTools.FieldRefAccess`/traverse/reflection, it works if target metadata is preserved; verify AOT delegate creation.

### 4.4 Patch model and execution

Data model (serialize to `patch-plan.json`):

```json
{
  "modId": "Author.Mod",
  "owner": "Author.Mod",
  "target": "StardewValley.Game1::Update(Microsoft.Xna.Framework.GameTime)",
  "targetAssembly": "Stardew Valley",
  "kind": "prefix|postfix|transpiler|finalizer",
  "patchMethod": "Author.Mod.Patches:Update_Prefix",
  "priority": 400,
  "before": ["Other.Mod"],
  "after": [],
  "category": null,
  "discovery": "attribute+PatchAll|manual",
  "status": "applied|skipped|unsupported",
  "reason": "..."
}
```

Ordering: group by target method; order patches using Harmony's `PatchSorter` rules (priority numeric descending/ascending semantics as Harmony defines, then `before`/`after` owner graph, then deterministic discovery order/mod load order/owner ID). Port or reuse Harmony's `PatchSorter` source for offline; check against host Harmony for fixtures. `Transpiler`s execute in sorted order on the original instruction list; prefixes/postfixes/finalizers wrap the transpiled original. Patches from multiple mods targeting the same method are all applied in the global order; conflicts are logged.

**Transpilers (must execute code):**

- Transpilers are arbitrary C# methods taking `IEnumerable<CodeInstruction>` and returning instructions. They cannot be evaluated by Cecil alone. Run them in an isolated **build-host transpiler process** (desktop .NET, JIT available, no game window):
  1. Load the rewritten mod assembly + dependency assemblies (via a collectible `AssemblyLoadContext`/isolated process), plus game/SMAPI reference assemblies. Load the matching `0Harmony.dll` version for the mod's reference (SMAPI's bundled 2.2.2 or 2.3.x; use separate load contexts for different versions) so `CodeInstruction`, `CodeMatcher`, `AccessTools`, `Transpilers` have real semantics on the host JIT.
  2. Convert the target method's original (or already transpiled) Cecil IL to `List<CodeInstruction>` preserving opcodes, operands, labels, exception blocks; use Harmony's `MethodBodyReader` logic ported to Cecil instructions. For subsequent transpilers in the chain, feed the previous output list.
  3. Invoke the transpiler `MethodInfo` via reflection (static only; instance patch class requires a default ctor or reject). Catch/log exceptions per transpiler; a failing transpiler means the target mod is unsupported (do not apply partial patch).
  4. Convert the returned `CodeInstruction` list back to Cecil IL:
     - map `OpCode` values; operands: null/primitives/string → constants; `MethodBase`/`MethodInfo` → Cecil `MethodReference` (including generic instances); `FieldInfo` → `FieldReference`; `Type` → `TypeReference`; `Instruction`/labels → remap branch targets and build Cecil instruction map; avoid branch targets pointing outside the method; recompute macro opcodes (`SimplifyMacros`/`OptimizeMacros`).
     - `CodeInstruction.CallClosure`/`EmitDelegate`/expression-based helpers produce dynamic methods/closures on the host (`CodeInstruction.cs:143-183` uses `DynamicMethodDefinition` and a host-only `State.closureCache`). Intercept/recognize these operands before conversion:
       - static method group (`Target == null`): convert to a direct `Call`/`Newobj` to the underlying method (or generated static bridge if signature differs);
       - compiler-cached stateless lambda: if underlying method is static and target state is not captured, same;
       - captured closure with fields/state or a runtime `DynamicMethod`: **reject** in v1 (or generate a constant holder class initialized with serialized state only if build config provides it).
     - Branch/exception-region transformations: rebuild Cecil exception handlers from `CodeInstruction.blocks` (Harmony `ExceptionBlock` maps to try/catch/finally/filter); if the transpiler produces unstructured invalid exception blocks, verify with Cecil + IL verification and reject.
- Alternative for unsupported host loading: an opt-in "full Harmony host dump" could run real Harmony `MethodPatcher` on host JIT and transplant the resulting method using MonoMod dump, but the generated body references Harmony's dynamic delegates/closures and helper types; it is more complex than the direct converter and not recommended for v1.
- Security: transpilers/prepare methods are mod code; run the host in a separate process with working directory sandbox and no network; do not give it access to credentials. It is a build-time trusted-by-user operation similar to compiling/running MSBuild tasks.

**Prefix / postfix / finalizer injection (no mod code execution needed):**

Rewrite each target method body in place (same type → private access works):

1. **Original body**: preserve parameter list, attributes, calling convention, generic parameters and custom attributes (optionally strip `MethodImplOptions.NoInlining`/`AggressiveInlining` or keep; offline patch before AOT means no runtime detour/inlining issue). For transpilers, replace original instructions with transpiled instruction list; else keep original as the core block. Convert `ret` instructions in the core to `stloc __result; br END_ORIGINAL` when postfixes/finalizers/prefix-skip control flow need a single exit; for `void`, just `br END`. (Preserve exception handlers around original instructions; branch targets remapped.)
2. **Locals**: add needed locals before rewriting: `__result` (target return type if non-void), `__state` per prefix patch that declares one, `__exception` (System.Exception), `__runOriginal` (bool), `__args` (object[]) if supported, any temporaries for by-ref/out binding.
3. **Prefix calls** (in sorted order, before original):
   - Bind each patch parameter per Harmony rules: `__instance` (`ldarg.0`, null check for static), positional `__0`, `__1`, … (target parameter index; by value or `ref`/`out`), named parameters matching target parameter names (by value/ref; `ref`/`out` pass address of argument, copying back if patch modifies), `__result` (by ref for prefix; initialized default(T) before prefixes; prefix can set it and return false), `__state` (local), `___fieldName` (instance/static field load or `ldflda`/`ldsflda`; private access legal in same type), `__exception` (not for prefix), `__runOriginal` (read), `__originalMethod` (supported via `ldtoken`+`GetMethodFromHandle` or reject), `__args` (object[] pack/unpack; v1 optional).
   - Return handling: `void` prefix → call; `bool` prefix → `if (!ret) { __runOriginal = false; goto SKIP_ORIGINAL; }` and skip subsequent prefixes (verify exact Harmony semantics with host fixture); other return types are invalid for prefix. If skipped and `__result` not set by a ref parameter, initialize default result.
   - Unsupported parameter names/types → reject patch with reason; do not guess.
4. **Core block** (original/transpiled), wrapped in a `try` if any finalizer exists. For prefixes that may skip, branch around the core to postfix region.
5. **Postfix calls** (sorted order after core / SKIP target):
   - Bind `__instance`, `__0`…, target named args (read-only unless `ref`), `ref __result`, `__state` (matching prefix state), `___fieldName` (load/store/address), `__runOriginal`, `__args`.
   - Postfix may be `void` or return a value replacing result (Harmony supports return value/ref result; support both or reject unsupported return conventions).
6. **Finalizers**: if any, wrap prefixes+core+postfixes in try/catch; on normal path run finalizers with `__exception = null`, then if a non-void finalizer returned an exception, throw it; on exception path store exception, run finalizers (catch exceptions thrown by finalizer), if resulting `__exception` is null **suppress** (fall through to return default `__result`), otherwise rethrow/replace. This matches Harmony `MethodPatcher.AddFinalizers` (`Harmony_MethodPatcher.cs:972-1020` and around `:206-238`): non-void finalizer return replaces `__exception`; catch block rethrows if non-null / `rethrow` is possible else `throw __exception`; null falls through. Verify against real Harmony tests.
   - Finalizers run on success too; if finalizer has `ref __result`, write back.
7. **Debug symbols**: Cecil write with symbols optional; symbols don't matter for AOT. Keep method names/attributes; emit marker custom attribute or plan JSON mapping (avoid new public types in game assembly unless needed).

**Generic method details:** inject locals/field refs using the target method's `GenericParameter` objects (`TypeReference` with `GenericParameterType.Method/Type`); for a field on a generic declaring type, construct `GenericInstanceType` from declaring type's generic parameters. Never import a closed `TypeReference` from the patch method for a generic target; validate assignability by Cecil/reflection metadata. Open generic methods with prefix/postfix signatures using `object`/concrete types work; generic patch methods rejected.

**Private members:** as above, direct field access works. For a private **method** target with `base.`/recursive calls, all original instructions stay in the same type so tokens remain valid. If original method is virtual and overrides/inherited, patching the declaring method body affects all virtual dispatches to it (normal Harmony behavior for a target method; if Harmony patched a base/override differently, report conflict).

**Properties/constructors:** resolve getter/setter/ctor MethodDef; inject into `.ctor` carefully: prefixes/postfixes run around base ctor call? Harmony patches constructor normally; injecting before base ctor call has verifier restrictions on using `this` before base ctor in C# but IL allows `ldarg.0` fields? Accessing `this` fields before base ctor may violate verifier; safer: for constructor targets, place prefixes after base `.ctor` call? Harmony itself runs prefixes before original ctor (including base call); uninitialized `this` usage can be invalid. v1: support postfix on constructors; prefixes on constructors only if they do not access `__instance`/fields before base call, or reject; test with fixtures.

### 4.5 What subset works offline

| Feature | Offline support | Notes |
|---|---|---|
| `[HarmonyPatch]` attribute classes + `PatchAll`/`PatchAll(Assembly/Type)` | **Yes** | Primary target; resolves class/method attributes; conditional calls flagged. |
| Manual `Harmony.Patch` with constant `AccessTools`/`typeof`/reflection targets | **Yes** | Simple stack evaluator; unresolved expressions flagged. |
| Prefix / postfix / finalizer binding (`__instance`, `__result`, `ref` args, `__state`, `___field`, `__exception`, named/positional args) | **Yes (defined subset)** | Reject unsupported `__args`/`__originalMethod`/`__returnRef` initially or add iteratively. |
| Private fields/methods | **Yes** | Injected IL in target type; `___field` binding handles private access. |
| Transpilers using `CodeInstruction`/`CodeMatcher`/`AccessTools` | **Yes, via host executor** | Host JIT runs transpiler; pure operand transformations convert back. |
| Static `CodeInstruction.Call`/`CallClosure`/delegates | **Partial** | Static method groups and stateless cached lambdas materialize as direct calls; captured closures/dynamic methods rejected. |
| Open generic target definitions (`typeof(Foo<>)`) | **Partial/yes** | Patch generic definition; semantics broader than closed-instantiation Harmony patch; warn. |
| Closed generic targets / `MakeGenericMethod`/`MakeGenericType` | **No in v1** | Reject/diagnose; requires call-site wrapper or guarded generic definition. |
| Patch to BCL/System.* | **No** | Not rebuilt/AOT-compiled by toolchain. |
| `HarmonyPrepare`/`HarmonyCleanup`/`HarmonyTargetMethod(s)` | **Simple constant forms only** | Complex methods need sandboxed host eval (opt-in) or reject. |
| Runtime `Patch`/`Unpatch` decided after Entry/config/events | **Plan-time only** | Not discovered unless static; conditional static patches can use runtime dispatcher if generated (4.6). |
| Reverse patches / patch factories / Harmony 1.x | **No** | Flag and exclude mod or require port. |
| Multiple mods patching same target / ordering | **Yes** | Port Harmony priority/before/after ordering; deterministic mod load order tie-break. |

### 4.6 Runtime stub and fallback patch engine

- **AOT-safe `0Harmony` facade** (assembly name `0Harmony`, matching version 2.2.2 or 2.3.3 as required for metadata/type identity):
  - Keep attribute types and enums (`HarmonyPatch`, `HarmonyPrefix`, `HarmonyPostfix`, `HarmonyTranspiler`, `HarmonyFinalizer`, `HarmonyPrepare`, `HarmonyCleanup`, `HarmonyTargetMethod(s)`, `HarmonyPriority`, `HarmonyBefore`, `HarmonyAfter`, `HarmonyArgument`, `HarmonyDelegate`, `HarmonyReversePatch`, `HarmonyPatchCategory`, `MethodType`, `Priority`, `HarmonyMethod`).
  - `Harmony` class: ctor/ID, `Patch`, `PatchAll`, `Unpatch*`, `GetAllPatchedMethods`, `GetPatchInfo`, `DEBUG`. In no-JIT mode these do **not** emit code; `PatchAll`/`Patch` consult `HarmonyPlanRegistry`:
    - if the requested patch(es) match already-applied plan entries → no-op and log debug;
    - if not in plan → log warning "runtime Harmony patch not pre-applied; unsupported in no-JIT build" and return;
    - `Unpatch*`: v1 log unsupported (or flip runtime enable flags in 4.7 generated dispatcher).
  - `AccessTools`, `Traverse`, `CodeInstruction`, `CodeMatcher`, `Transpilers`, `SymbolExtensions`: implement reflection-based helpers usable by mods outside patching; transpiler-only members can throw `NotSupportedException` if called at runtime. (A mod may call `AccessTools.Method` in its non-patch logic; keep that working.)
  - `HarmonyMethod`/attributes are data-only; no MonoMod dependency.
- **Plan registry**: generated static class or JSON loaded at startup listing owner, target, kind, status; used by `HarmonySummaryCommand` replacement and startup log (`Pre-applied 17 Harmony patches from 4 mods; 1 unsupported`).
- **Fallback dispatcher (optional M4)**: For statically discovered patches whose `PatchAll`/`Patch` call is conditional (config/version), the applier can still emit the inline binding thunk + a runtime `AotPatchGate.IsEnabled(patchId)` check (default true or initial state from plan); runtime `Harmony.Patch`/`Unpatch` no-ops toggle these flags to support enable/disable of already-baked patch sites. It cannot add new targets or transpilers at runtime. Unknown runtime patches remain unsupported.
- **Fork's `GamePatcher`**: remove from the no-JIT path; leave it only for the legacy Atmosphere route or delete `ISwitchSMAPI` Harmony patching. Do not ship real `0Harmony.dll`/`MonoMod.Common.dll` in the NRO; ship the stub `0Harmony` facade plus generated proxy assembly.

### 4.7 Scanner/applier outputs and failure policy

For each mod produce:
- `manifest` (validated), `baked` flag and exclusion reason if unsupported;
- discovered patches by kind/target/status; unresolved dynamic calls; transpiler host logs;
- generated proxy types list; AOT generic instantiation hints;
- `patch-plan.json` and `bake-report.md`.

Failure policy: a mod with **zero** blockers is baked; a mod with unsupported Harmony patches is either (a) excluded with clear reason, or (b) baked with those patch sites omitted **only if** user opts in (`--allow-partial-patches`) and the report marks it degraded. Never silently drop a patch.

---

## 5. Concrete SMAPI fork changes for no-JIT mode

### 5.1 Build shape and host boundary

1. **Promote upstream SMAPI engine as the NRO runtime.** Add `SMAPI_NO_JIT` (and `SMAPI_FOR_SWITCH`) to a new build configuration/project in the fork; target `net6.0` (matching upstream) instead of the `netstandard2.0` shim for the NRO engine. Keep `SMAPI.Toolkit.CoreInterfaces`/`StardewModdingAPI` assembly names and version `4.5.2.0` so PC mods bind without rewriting. Keep the fork's `compat` shim only as an API contract reference/fallback for the old route.
   - Source to modify: upstream copies under the fork's `upstream/SMAPI/src/SMAPI` and `SMAPI.Toolkit`, plus a new `src/managed/StardewMAPI.Host` in the fork or the parent repo. Avoid duplicating the engine into the fork shim.
2. **Host abstraction (`IModHost` / `SwitchHost`).** Provide, before any `Constants` static initialization:
   - `GamePath` (NRO/RomFS root), `ContentPath`, `DataPath`/`SavesPath`/`LogDir`, `ModsPath`, `InternalFilesPath`;
   - `LogSink` (file/debug output; no console);
   - `ExitGame()` (return to libnx/launcher; no `Environment.Exit`/`Process.Kill`);
   - optional `IUpdateService` (disabled/null), `IClipboard`, `ITextInput`.
3. **Startup entry.** Replace `Program.Main` as the entry for NRO builds:
   - New `SCore.RunEmbedded(host, BakedModCatalog catalog)` (or overload of `RunInteractively`) that performs the initialization currently in `SCore.RunInteractively` (`SCore.cs:218-315`) without `Program.AssertGamePresent/AssertGameVersion/AssertDepsJson` (`Program.cs:39-44,105-188`), without `Console.Title`, without `Environment.Exit`, and without the console input thread (`SCore.cs:529-547`).
   - Host launcher constructs `SGameRunner` through SMAPI (as SMAPI does) or lets `SCore` own it; do not call `StardewValley.Program.Main`/`GameRunner` directly because that bypasses SMAPI's content manager overrides and calls `LocalMultiplayer.Initialize` unless game patches are applied.
4. **Settings forced in no-JIT mode** (`SConfig` defaults at `SConfig.cs:20-33`): `FixHarmony=false`, `CheckForUpdates=false`, `CheckForBlacklistUpdates=false`, `CheckContentIntegrity=false` (or bake/precompute), `ListenForConsoleInput=false`, `EnableConfigMenu=false` unless generated GMCM proxy is present, `RewriteMods=false` (offline), `ParanoidWarnings=false`; `UseCaseInsensitivePaths` can be `true` (FAT/SD), but prefer exact paths.
5. **Remove/guard desktop code paths under `SMAPI_NO_JIT`**:
   - `SCore.cs:250` `AppDomain.AssemblyResolve` → return registered/baked assembly or null; no `Assembly.LoadFrom`.
   - `SCore.cs:257` `Task.Run(LogContentIntegrityIssues)` → skip or run offline.
   - `SCore.cs:286-288` `MiniMonoModHotfix.Apply` → skip/compile out; remove `MiniMonoModHotfix.cs`, `HarmonySummaryCommand` live calls, `Harmony.DEBUG` check.
   - `SCore.cs:517` `CheckForUpdatesAsync` → skip; `SCore.cs:1614-1621` Windows registry → compile out; `SCore.cs:397` `Environment.Exit` → host callback.
   - `LogManager.cs:74-94,118-162,190-220` → file-only logging; no `Console.Title`/`ReadKey`/`ReadLine`/`Environment.Exit`; `Monitor.cs:127` `Console.WriteLine` guard.
   - `Program.cs` → not used in NRO; keep only for desktop builds.
   - `Constants.cs:34,89-95` → host-set paths (`EarlyConstants.GamePath` cannot be a static initializer based on `Assembly.Location`; make it settable before use or move path root to host).
   - `LowLevelEnvironmentUtility.cs:21-23,34-80` → compile-time `Platform.Switch`/`GamePlatform.Switch` (fork's shim already adds a Switch value), no `uname` P/Invoke/`Process` probing.

### 5.2 Static mod list and baked mod catalog

Add a build step (in StardewMAPI-nx CLI, not runtime) producing:

- `baked-modlist.json`: validated manifests, unique IDs, versions, dependencies, resolved load order, content-pack parent IDs, relative content directory, entry class full name/assembly name, and per-mod patch/proxy/AOT-hints report. Use SMAPI Toolkit's `ModResolver`/`ManifestValidator` logic offline so semantics match `ModResolver.cs:88-190,223-385` and `ManifestValidator.cs:17-110`.
- `BakedModCatalog.g.cs` compiled into the host assembly:
  - direct `typeof(ModEntryType)`/factory entries for each assembly mod (keeps AOT roots and avoids `Assembly.Load` and runtime type-name resolution);
  - static manifest data (or manifest JSON path on SD) for `IModInfo`/dependency/console display;
  - content-pack directories list.

Runtime changes:

- Add `IBakedModCatalog` consumed by `SCore.InitializeBeforeFirstAssetLoaded`/`LoadMods`. On no-JIT path, replace the `ModToolkit.GetModFolders`/`ReadManifests` scan (`SCore.cs:480`) and blacklist file scan (`:425-475`) with the catalog; either trust bake-time validation (and still run pure-data version/dependency checks) or run `ModResolver.ValidateManifests` over catalog manifests (no filesystem DLL probing: `validateFilesExist: false`; catalog guarantees EntryDll was baked). `ProcessDependencies` can run over the static manifests or be precomputed.
- `SCore.TryLoadMod` (`SCore.cs:2053`): for assembly mods, replace `assemblyLoader.Load` with `catalog.CreateModInstance(mod)` / `catalog.GetModType(mod)`; no `AssemblyLoader`, no `Assembly.Load(bytes)`, no `UnsafeLoadFrom`, no `DefinedTypes` scan. Instantiate via generated factory or `Activator.CreateInstance(type)`; set `ModManifest`/`Helper`/`Monitor` exactly as upstream (`:2207-2216`).
- Content packs (`SCore.cs:2110-2124`): construct `ContentPack` using host-resolved directory on SD/romfs (content pack files are data, not AOT-compiled). Copy pack files to payload; `DirectoryPath` should be the host path so `IModContentHelper`/translations/config work.
- Mod data/translation files: copy each baked mod's non-DLL files (`manifest.json`, `i18n/`, `config.json` defaults, assets) to host mod root; DLLs are not loaded from SD. `helper.Data` writes config next to the baked mod directory; ensure writable location (SD copy) rather than read-only RomFS.
- `IModMetadata`/`ModMetadata` (`ModMetadata.cs:32-115`) can remain; `ModRegistry.TrackAssemblies` must use the baked `Assembly` object (from `typeof(Entry).Assembly`) rather than dynamic load.

### 5.3 Disable dynamic assemblies and replace interface proxies

1. **`InterfaceProxyFactory`** (`Framework/Reflection/InterfaceProxyFactory.cs:23-27`):
   - Remove `AssemblyBuilder.DefineDynamicAssembly` and Pintail `ProxyManager` from the NRO build under `SMAPI_NO_JIT`.
   - Implement `NoJitInterfaceProxyFactory : IInterfaceProxyFactory`:
     - `if (instance is TInterface typed) return typed;` (preserves direct API implementations);
     - look up `BakedApiProxyRegistry.Create<TInterface>(instance)` generated at build time; if absent log a warning (with interface/mod IDs) and return `null` (SMAPI's caller catches/handles; see `ModRegistryHelper.cs:161-180`).
   - Build-time scanner finds all `IModRegistry.GetApi<T>` call sites in baked mods (generic method spec `T`) and SMAPI itself (`GenericModConfigMenuIntegration.cs:293` `IGenericModConfigMenuApi`). Generate `StardewMAPI.BakedProxies.dll` (Cecil) with one proxy class per `T`:
     - class implements interface `T`; holds `object target`; explicit interface methods forward via cached `MethodInfo.Invoke` (unwrap `TargetInvocationException`), copy back `ref`/`out` args, cast/unbox returns; properties/events forward to accessor methods; generic methods on interfaces either generate per-closed instantiation if call sites known, or mark unsupported. Generated registry references each proxy `typeof(...)` so AOT compiles them.
   - Remove `Pintail` package from NRO runtime.
2. **AOT-safe content managers** (see §2.3):
   - `BaseContentManager.RawLoad<T>`: replace lines 322-337 with direct `ReadAsset<T>` + `LoadedAssets` logic; remove `BaseLoadProxyCache`/`using System.Reflection` if no longer needed. Check cache behavior against upstream tests (`SMAPI.Tests` if any).
   - `GameContentManager.ApplyEditors<T>`/`ApplyEditorsCore`: remove `MakeGenericMethod` at `:223-224`; keep behavior via runtime `Type expectedType`; add tests for `Texture2D`, `Map`, `Dictionary<,>`, `List<>` editors.
   - `ModContentManager.LoadRawImageData` (`:227-247`): replace `SKBitmap.Decode`/`SKPMColor.PreMultiply` with a managed PNG decoder (or `ImageSharp` source compiled into the NRO if compatible). Preserve `RawTextureData(width, height, Color[])` and premultiplied-alpha behavior.
   - `ModContentManager.HandleUnknownFileType` uses `Activator.CreateInstance(assetType)` only for value types (`:299-303`); low risk, but prefer `Activator.CreateInstance` fallback or default(T).
3. **`0Harmony` facade**: ship stub assembly (§4.6) instead of real `0Harmony.dll`; exclude `MonoMod.Common.dll` and `System.Reflection.Emit` runtime package from NRO if possible; compile out `MiniMonoModHotfix` and live Harmony references in SMAPI.
4. **ReflectedProperty** (`ReflectedProperty.cs:59-61`): catch `ArgumentException`/`NotSupportedException` from `Delegate.CreateDelegate` and fall back to `PropertyInfo.GetValue/SetValue`. Optionally always use reflection for static/inherited edge cases.
5. **Regex**: replace `RegexOptions.Compiled` in SMAPI Toolkit/ModScanner with default interpreted regex under no-JIT (`ModScanner.cs:22-27` etc.) to avoid `Regex.CompileToAssembly`/Reflection.Emit behavior.

### 5.4 Offline game patches applied by the build tool

Apply with Mono.Cecil before AOT (separate from mod Harmony patches; order: game base patches → SMAPI/mod patches → compile):

| Patch | Target | Change |
|---|---|---|
| G1 | `StardewValley.LocalMultiplayer.Initialize` | Replace body with `ret`. |
| G2 | `StardewValley.GameRunner.AddGameInstance` | Skip/replace `Activator.CreateInstance(LocalMultiplayer.StaticVarHolderType)` (`IL` around `:357000`) so no null type activation; leave `staticVarHolder = null` or use `typeof(object)` placeholder. |
| G3 | `StardewValley.GameRunner.SetInstanceDefaults` | Replace body with `ret`. |
| G4 | `StardewValley.GameRunner` exit lambda | Replace `Process.GetCurrentProcess().Kill()` (`:357835-357836`) with `Environment.Exit(0)` or host quit. |
| G5 | `StardewValley.KeyboardInput.Initialize` | Replace body with `ret`; leave `KeyboardDispatcher` construction harmless. |
| G6 | `StardewValley.Game1.takeMapScreenshot(GameLocation,float,string,Action)` (private) and/or public overload | Return `null` (or managed screenshot implementation). Removes SkiaSharp calls. |
| G7 | `StardewValley.Program.get_sdk` | Replace `newobj SteamHelper` (`:543044`) with `newobj NullSDKHelper`. Verify title/single-player; disable multiplayer UI if `Networking` null causes issues. |
| G8 | `StardewValley.Program..cctor` / `LWJGL.LZ4` | Use `NullNetCompression` instead of `LZ4NetCompression` (`:543775`) or replace LZ4 methods with managed implementation; remove `liblwjgl_lz4` P/Invoke. |
| G9 | `StardewValley.DesktopClipboard.GetText/SetText` / `SdlClipboard` | No-op/empty or host clipboard; remove TextCopy/user32 and `SDL2.dll` P/Invoke. |
| G10 | Mono's `System.Xml` `XmlSerializer` implementation (or `System.Private.Xml` if that is the runtime BCL) | If serializer generation uses Reflection.Emit/CodeDom under mono-nx, force a reflection/ref-safe mode if available, use pre-generated serializers, or custom serializer; preserve save metadata. |
| G11 | `Newtonsoft.Json` `JsonTypeReflector.get_ReflectionDelegateFactory` (or equivalent 13.0.4 version) | Return `LateBoundReflectionDelegateFactory.Instance` instead of `ExpressionReflectionDelegateFactory.Instance`; re-sign/keep assembly identity. |
| G12 | `MonoGame.Framework.dll` | Replace 3.8.0 DesktopGL with DesktopVK/static-binding build (or rewrite `FuncLoader`/SDL/AL bindings); ensure no `dlopen`/`LoadLibrary`/`GetDelegateForFunctionPointer`. |
| G13 | `Steamworks.NET.dll`, `GalaxyCSharp.dll`, `SkiaSharp.dll`, `TextCopy.dll` | If still referenced by AOT-compiled types, replace with metadata-compatible no-op stubs generated at build time from the user's own DLLs (strip P/Invoke bodies) or remove types/call sites via Cecil. Never ship native Windows libs. |
| G14 | Optional dead-code strip | Remove `Force.DeepCloner.*` and `LocalMultiplayer` dynamic-method locals if Cecil/IL linker supports; otherwise harmless dead code once G1-G3 applied. |

Environment/path setup (launcher, no IL patch needed if env works): set `HOME`, `XDG_DATA_HOME`, `XDG_CONFIG_HOME` to writable SD directories before Mono starts; set working directory/content root; ensure `Stardew Valley` content is readable (RomFS or SD). If Mono's `GetFolderPath` ignores env on Horizon, patch `StardewValley.Program.GetAppDataFolder`/`GetLocalAppDataFolder` and SMAPI host paths.

Build-config requirements for this stage: compile with `SMAPI_NO_JIT` and a Switch platform symbol (not `SMAPI_FOR_WINDOWS`); use `Platform.Switch`/`GamePlatform.Switch` consistently; statically link SDL2/FAudio/Vulkan/NVK (and any selected P/Invoke libraries) into the NRO and map DllImport names to linked symbols (`__Internal` or mono-nx's static P/Invoke registration) because there is no `dlopen`; disable ILLink trimming or preserve all metadata; force AOT compilation of all baked mod/game methods and needed generic instantiations. Do not ship `.pdb`/debug-only dependencies unless needed. Note that `SMAPI.Tests` should be updated/added for `RawLoad`, `ApplyEditorsCore`, `NoJitInterfaceProxyFactory`, and patch applier fixtures so behavior matches desktop SMAPI.

### 5.5 Milestones

| Milestone | Scope | Exit checks |
|---|---|---|
| **M0 — Feasibility & scanner baseline** | Implement Cecil scanner CLI (no applier yet) in StardewMAPI-nx; scan game + SMAPI + representative mods (including CP/SpaceCore/PyTK once obtained, plus small Harmony fixtures). | Report lists every dynamic-code/P/Invoke/generic/GetApi use; fixture expectations match known patches; no unsupported API silently ignored. |
| **M1 — Vanilla game boots under Mono AOT (no SMAPI)** | Apply G1–G14 (minimal set needed), MonoGame static/Vulkan path, mono-nx AOT+LLVM NRO, libnx launcher, env paths, stubs; no mods. | NRO boots in NeXium to title screen; new game/load/save/exit works with no JIT/interpreter; `RuntimeFeature.IsDynamicCodeSupported` and XmlSerializer mode confirmed; no unresolved P/Invoke/dlopen. |
| **M2 — SMAPI no-JIT core + one baked trivial mod** | Full upstream SMAPI engine with `SMAPI_NO_JIT`, host adapter, static catalog/generated entry, no `InterfaceProxyFactory`/Harmony/Cecil runtime, file logging, `RawLoad`/`ApplyEditors` fixes, managed PNG decoder. Baked `SampleMod` (events: GameLaunched, UpdateTicked, ButtonPressed, Content.AssetRequested string/data). | SMAPI log written to SD/debug; manifest validation/load order matches upstream tests; trivial mod `Entry` runs, events fire, no dynamic assemblies/Harmony; `GetApi` direct-cast case works. |
| **M3 — Offline Harmony applier v1** | Attribute/PatchAll + manual Patch discovery, prefix/postfix/finalizer IL injection, private/ref/result/state bindings, host transpiler executor for pure `CodeInstruction`/`CodeMatcher`, `0Harmony` facade + plan registry, open-generic support, diagnostics/reports. | Fixture mods: attribute patch, manual Patch, private field prefix, result postfix, finalizer suppress/replace, CodeMatcher transpiler, multi-mod priority/before/after; runtime `PatchAll`/`Patch` no-ops; unsupported dynamic patch reported and mod excluded. |
| **M4 — Ecosystem & proxies** | Generated `GetApi<T>` proxies (GMCM, SpaceCore/PyTK/CP API interfaces), Content Patcher runtime with a config/content pack, SMAPI GMCM integration, Skia-free PNG, CP token/config tests; triage SpaceCore/PyTK with scanner+real fixtures; optional runtime patch gate/unpatch for statically discovered conditional patches. | CP content pack loads/edits string/data/image/map assets at runtime; GMCM integration resolves `IGenericModConfigMenuApi` through generated proxy; no Reflection.Emit/Expression.Compile executed; report classifies every tested ecosystem mod. |
| **M5 — Hardware hardening & packaging** | Switch hardware/CFW test pass, SD/RomFS paths, saves/config/data, memory/GC/threads, logging, deterministic build, docs/limitations/release packaging. | Repeated cold boot/save/load with multiple mods; no JIT code paths hit; performance acceptable; documented unsupported mod classes. |

---

## 6. Content Patcher, SpaceCore, PyTK-style runtime asset patching

No Content Patcher, SpaceCore or PyTK DLLs are present in the local sources (only `mods/SampleMod`), so this section is an architectural analysis of how these frameworks interact with SMAPI; the M0/M4 scanner must be run on the actual DLLs/content packs to confirm exact patch lists and hidden dynamic code.

### 6.1 Two different things called “patching”

1. **Code patching (Harmony):** mods rewrite game/SMAPI/mod methods (prefix/postfix/transpiler/finalizer). Under no-JIT this must be discovered and applied **offline** to IL before AOT (or rejected).
2. **Runtime asset patching (SMAPI content events):** mods subscribe to `helper.Events.Content.AssetRequested` and edit/load assets when the game requests them; this is ordinary managed event code plus data. It needs **no JIT and no Harmony** at runtime. It cannot generally be “baked” into static assets because it depends on runtime state.

Content Patcher, SpaceCore and PyTK use both, in different proportions.

### 6.2 Content Patcher

- **Architecture:** Content pack framework: `content.json` (and included files/i18n) contain patches (`Load`, `EditData`, `EditImage`, `EditMap`, `Include`, dynamic tokens, config schema). Its mod assembly registers SMAPI content events (`AssetRequested`/`AssetsInvalidated`/`AssetReady`, plus game-loop/config events) and evaluates patches when each asset is requested. It heavily uses SMAPI `IAssetData`, `IAssetDataForImage`, `IAssetDataForMap`, `IAssetName`, `IModContentHelper`, `IModRegistry.GetApi` (GMCM integration), and JSON config/data.
- **What runs at runtime:** CP's C# assembly (AOT-compiled into NRO) + content pack files on SD (data). The engine reads JSON, evaluates tokens against live game state (date/weather/time, player/hearts, config, mod presence, query expressions, dynamic tokens, random, etc.), merges `Data/*` dictionaries, edits maps/tilesheets, and patches images via pixel operations. Asset invalidation and propagation are handled by SMAPI (`ContentCoordinator`, `GameContentManager`, `ContentManager`).
- **What can be baked offline:**
  - **Yes:** CP assembly AOT compilation; content pack files copied to payload; any Harmony patches **if** CP uses them (scanner will tell; CP is largely content-API based); GMCM/API proxy generation for CP's `GetApi<T>` call sites; managed PNG decoder replacement.
  - **No (in general):** evaluating CP's patches/tokens at build time into vanilla assets. Tokens depend on runtime state, config, other mods' tokens, random, query expressions, and order of asset invalidation/reload; `EditImage`/`EditMap` results depend on runtime assets. A static subset (unconditional `Load` replacements with no tokens/config) could be pre-applied as an optional optimization, but it duplicates CP semantics and risks divergence. Keep CP runtime engine.
- **AOT blockers/checks for CP:** Json.NET (`Expression.Compile`), `GetApi<T>` proxy (GMCM), `ModContentManager` PNG decode via SkiaSharp, `BaseContentManager`/`ApplyEditors` generics, `IModContentHelper`/translation file paths on SD, reflection helpers, `AssetRequested` generic `T` instantiations (`Texture2D`, `Map`, `Dictionary<string,string>`, `List<...>`, `string`, `Data/*` models) must be AOT-compiled (mostly known game types). If CP has any Harmony transpilers/patches, they go through §4. `EditImage` CPU/memory cost on Switch needs profiling.

### 6.3 SpaceCore

- **Architecture:** SMAPI framework mod adding custom data/assets, custom items/crops/NPCs/etc., API surface for other mods. Typically combines:
  - Harmony attribute/manual patches to game code (common for custom item/object/save/NPC/crafting/trigger behavior) — scanner must resolve targets and patch offline; expect transpilers and private member access in some patches.
  - `AssetRequested` handlers and custom data models (JSON), custom serializers/converters, generic data loading.
  - `GetApi<ISpaceCoreApi>` (consumer mods declare their own copy of the interface, so generated proxies are required).
  - reflection/`AccessTools`/generic types for extensibility.
- **Offline bake:** AOT-compile SpaceCore assembly after applying its Harmony patches offline; keep its data/content assets on SD; generate proxies for `GetApi<T>` interfaces; ensure `Json.NET` patched, custom data types preserved, and all generic instantiations/AOT roots included. Simple constant `HarmonyTargetMethod`/Prepare can be handled by §4; complex dynamic registration will be flagged. Runtime asset/data APIs continue to work through SMAPI events.
- **Cannot bake offline:** runtime API calls/events between mods, dynamic custom data generated during play, runtime-asset operations. If scanner finds reflection-based type generation/`MakeGenericMethod` for mod-defined types, each case needs precompilation or is rejected.

### 6.4 PyTK

- **Architecture:** older, large toolkit/framework (maps, tilesheets, content/image/sprite APIs, custom drawing/render hooks, Harmony patches, reflection, game internals, API for mods). It is expected to have:
  - a significant number of Harmony patches (possibly transpilers/manual patches) spread across its assembly — offline applier capability and generic/private support will determine feasibility;
  - heavy runtime `AssetRequested` / `AssetsInvalidated` / content and map manipulation;
  - `GetApi<IPyTKApi>`-style interop requiring generated proxies;
  - rendering/graphics assumptions tied to MonoGame internals / DesktopGL; must be validated on DesktopVK/NVK (sprite batching, render targets, texture formats, shaders);
  - reflection/private member access to game internals, possibly dynamic code.
- **Recommendation:** treat PyTK as **high risk / Tier C** until scanned and tested. Run the M0 scanner first; count patch kinds/targets, unsupported transpilers, closed generic targets, `MakeGenericMethod`/`Reflection.Emit`, API proxies, and rendering hooks. Many PyTK features are superseded by CP/SpaceCore on 1.6; excluding PyTK from the first supported-mod set is reasonable. Do not attempt offline evaluation of its runtime map/content changes.

### 6.5 Bake vs runtime matrix

| Artifact | Offline bake | Runtime |
|---|---|---|
| Mod C# code | Yes — after SMAPI rewriters + offline Harmony patches + AOT | No JIT loading |
| Harmony patches to game/SMAPI/mod code | Yes — scanner/applier (§4) | Only static plan/no-op stub; unknown patches unsupported |
| Harmony patches to BCL | No | No |
| Content pack files (`content.json`, images, maps, i18n, data JSON) | Copy to payload (do not evaluate) | Read by CP/engine |
| CP/SpaceCore/PyTK runtime asset edits (`AssetRequested`, tokens, data merges, image/map edits) | No (state-dependent) | Yes, via SMAPI content pipeline |
| `GetApi<T>` interface proxies (GMCM/SpaceCore/PyTK/CP) | Yes — generated proxy classes from call-site scan | Registry lookup, no Reflection.Emit |
| Static config/data defaults, manifests, load order | Yes — bake/modlist | Logged/validated/used by SMAPI |
| Saves, player config, runtime data | No | Writable SD/host path |
| Mods dynamically added after build | No | Rebuild NRO required (design non-goal) |

---

## 7. Verification checklist and open questions

### Tests that must exist before claiming support

1. **Runtime capability probe on mono-nx:** log `RuntimeFeature.IsDynamicCodeSupported`, `RuntimeFeature.IsDynamicCodeCompiled`, `Type.GetType("System.Reflection.Emit.AssemblyBuilder")`, `Expression.Compile` behavior, `XmlSerializer` reflection path, `Assembly.GetExecutingAssembly().Location`, `Environment.GetFolderPath` values. This single probe resolves several “verify” items above.
2. **Vanilla boot/save:** title screen → new game (intro) → save → exit → reload save → sleep/next day → options/config; verify no `PlatformNotSupportedException`, no missing P/Invoke, correct save path.
3. **Offline patch fixtures:** each supported Harmony feature (attribute class, class+method merge, `PatchAll(Assembly/Type)`, manual `Patch` with `AccessTools.Method/PropertyGetter`, prefix skip + result, ref args, `__state`, private `___field`, finalizer suppress/replace, simple transpiler, CodeMatcher, static `CodeInstruction.Call`, multi-mod priority/before/after, open generic). Compare behavior with the same fixture running under real Harmony on desktop SMAPI.
4. **Failure fixtures:** dynamic target, `MakeGenericMethod` closed generic, captured closure transpiler, `HarmonyPrepare` nontrivial, runtime `Patch` in event handler, BCL target — verify report marks unsupported and build policy excludes/flags.
5. **Proxy fixture:** two mods where consumer declares its own `IApi` and calls `GetApi<IApi>`; verify generated proxy forwards methods/properties/ref args and SMAPI GMCM integration succeeds.
6. **Content fixture:** CP content pack editing `Data/Objects` (data), a string asset, an image (`EditImage`), a map (`EditMap`); config token + dynamic token; invalidation; verify with managed PNG decoder and on-device memory.
7. **Ecosystem scan:** run scanner on real Content Patcher, SpaceCore, PyTK DLLs (user-supplied) and record patch/blocker counts in `docs/research` or build report.

### Open questions

- What does mono-nx report for `RuntimeFeature.IsDynamicCodeSupported` (and does `System.Private.Xml` reflection serializer work with game save types)? If true, patching `System.Private.Xml`/`XmlSerializer` or pre-generating serializers is mandatory.
- Which Mono AOT generic-instantiation policy applies (full generic sharing vs missing `MakeGeneric*` failures)? Need a small AOT fixture using `MakeGenericType/MakeGenericMethod` on value/reference types.
- Does the chosen MonoGame `DesktopVK` build use static DllImport or its own dynamic loader? Confirm before M1.
- Can Mono's `Assembly.Load("ModName")` resolve AOT-linked assemblies in the NRO, or must all mod references be direct generated `typeof`/factory references? Plan assumes direct references (safer).
- How are `HOME`/XDG/SD/RomFS paths exposed inside an NRO under the target CFW/NeXium? Verify with M1.
- What exact APIs do the current releases of Content Patcher/SpaceCore/PyTK use (run scanner; do not rely on this architecture summary)?
- Official Switch title (BRUTE 1.6.15.13) remains out of scope for this managed route (`AUDIT.md:9-39`).

---

## Appendix A — Notable file/line index

### Upstream SMAPI (`external/Switch-Smapi/upstream/SMAPI/src/SMAPI`)

- `Constants.cs:34` `GamePath = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)`; `:52` version 4.5.2; `:83-95` game/data/log/save paths; `:277-296` Cecil resolver setup; `:299-328` platform assembly map.
- `Program.cs:36-44` console/AssemblyResolve/assertions; `:65-100` `AssemblyResolve` + `Assembly.LoadFrom`; `:170-188` deps.json copy + exit; `:196-265` args/console/Environment.Exit/ReadKey.
- `Framework/SCore.cs:247-250` exception/resolver subscriptions; `:257` `Task.Run(LogContentIntegrityIssues)`; `:261` `SGame.CreateContentManagerImpl`; `:286-288` `MiniMonoModHotfix.Apply`; `:313` `Game.Run`; `:397` `Environment.Exit`; `:405-521` `InitializeBeforeFirstAssetLoaded` (manifests at `:480`, validation `:488`, overrides/dependencies `:493-510`, `LoadMods` `:511`, `CheckForUpdatesAsync` `:517`, GMCM `:521`); `:529-547` console thread; `:561-650` `OnGameUpdating`; `:661-1150` event polling; `:1120` `GameLaunched`; `:1653` update/network; `:1951-2035` `LoadMods`; `:2053-2230` `TryLoadMod`; `:2300-2323` `TryLoadModEntry`.
- `Framework/SGame.cs:25` class; `:122` `Game1.hooks = modHooks`; `:147-292` overrides. `Framework/SGameRunner.cs:15,105-171`.
- `Framework/SModHooks.cs:17,59-110`.
- `Framework/ModLoading/ModResolver.cs:30-75,88-190,193-385`.
- `Framework/ModLoading/AssemblyLoader.cs:111-186,253-305,326-414`.
- `Metadata/InstructionMetadata.cs:45-360` rewriter/detector handler list.
- `Toolkit/Framework/ModScanning/ModScanner.cs:103,113,128-184,205-245`; `Toolkit/Framework/ManifestValidator.cs:17-110`.
- `Framework/Reflection/InterfaceProxyFactory.cs:23-27`; `Framework/ModHelpers/ModRegistryHelper.cs:161-180`; `Integrations/GenericModConfigMenu/GenericModConfigMenuIntegration.cs:293`.
- `Framework/ContentManagers/BaseContentManager.cs:322-337`; `GameContentManager.cs:217-226`; `ModContentManager.cs:90-124,187-247,299-303`.
- `Framework/TemporaryHacks/MiniMonoModHotfix.cs:53-68,71-101`; `Framework/Commands/HarmonySummaryCommand.cs:109-123`; `Framework/Logging/LogManager.cs:74-94,118-162,190-220`.
- `Framework/Reflection/ReflectedProperty.cs:59-61`; `Framework/SCore.cs:593-596` Harmony debug.

### Fork (`external/Switch-Smapi`)

- `docs/AUDIT.md:9-39` BRUTE/no-Mono finding; `:77` 0Harmony compile/runtime mismatch; `:97-111` limitations.
- `src/managed/SwitchSMAPI/Core/Program.cs:57,69,74-76,93`.
- `src/managed/SwitchSMAPI/Framework/Patching/HarmonyPatcher.cs:15,33,43-50,75-247`.
- `src/managed/SwitchSMAPI/Core/ModLoader.cs:52-114,116-131,148,215,313,375,404,424,449,478,514`.
- `src/managed/SwitchSMAPI/PlatformEmulation/EnvironmentEmulator.cs:23-34`; `ProcessEmulator.cs:12-24`; `RegistryEmulator.cs` (in-memory stub only); `SwitchSMAPI.csproj` (netstandard2.0, Lib.Harmony 2.3.3, upstream 0Harmony 2.2.2 copy).

### Desktop game / dependencies (decompiled evidence; build `1.6.15.24356`)

- `StardewValley.il` `GameRunner..ctor` → `LocalMultiplayer.Initialize` (`:356483`); `LocalMultiplayer.GenerateDynamicMethodsForStatics` (`:355460-355827`: `DefineDynamicAssembly :355483`, `DynamicMethod :355545,355663,355751`); `GameRunner.AddGameInstance` `Activator.CreateInstance(StaticVarHolderType)` (`:357000`); `SetInstanceDefaults` `DeepClone<object>` (`:357667`); `SaveInstance/LoadInstance` (`:357719-357763`); exit lambda `Process.Kill` (`:357835-357836`).
- `StardewValley.il` `Force.DeepCloner` `LambdaExpression.Compile` (`:51361,51481,51538,51588,53434,53581,53717`).
- `StardewValley.il` `Game1.Initialize` `new KeyboardDispatcher` (`:280546`); `KeyboardDispatcher..ctor` → `KeyboardInput.Initialize` (`:351712`); P/Invoke `Imm32/user32` (`:351327-351353`); `GetFunctionPointerForDelegate` (`:351387`).
- `StardewValley.il` `Game1.takeMapScreenshot` Skia calls (`:326095,326335,326338,326420,326423-326437,326470,326473,326477`).
- `StardewValley.il` `SaveGame..cctor` `new XmlSerializer` (`:551912-551981`); `SaveSerializer.GetSerializer` (`:716071`); `Vector2Serializer/Reader/Writer` (`:716241-716520`); `System.Private.Xml` `XmlSerializer_impl.cs:105-116,460,564`; `Xml_TempAssembly.cs:7,421`.
- `StardewValley.il` `Program.get_sdk` (`:543034-543053`, `SteamHelper` `:543044`, `NullSDKHelper` `:543049`); `SteamHelper.Initialize` (`:703351,703424`); `Update` (`:703998`); `Shutdown` (`:704032`).
- `StardewValley.il` `LWJGL.LZ4` P/Invoke (`:50727,50736,50748`); `Program..cctor` LZ4 default (`:543775`); `NullNetCompression` refs (`:93328-93340`).
- `StardewValley.il` `DesktopClipboard` (`:119429,119446,119487,119498`); `WindowsSdlClipboard` P/Invoke `"SDL2.dll"` (`:837042,837047`).
- `StardewValley.il` `NetRefTypes.ReadType` `MakeGenericType` (`:47734`); `StaticDelegateBuilder.TryCreateDelegate` (decompiled `StaticDelegateBuilder.cs`: `Delegate.CreateDelegate`).
- `MonoGame.Framework.il`: `FuncLoader` P/Invokes (`:106560,106730,106764,106799`); `Sdl.GetNativeLibrary` names (`:6529-6550`); `GetDelegateForFunctionPointer` 15 hits (`:71893,72597-72696,78828,107044`).
- `Newtonsoft.Json.il`: `ExpressionReflectionDelegateFactory` compile sites (`:80246,80321,80662,80772,80963,81089`); `NJson_TypeReflector.cs:77`; `NJson_ExprFactory.cs:178,194`.
- `Steamworks.NET.il`: `pinvokeimpl("steam_api64" ...)` (`:30060+`). `GalaxyCSharp.il`: `pinvokeimpl("GalaxyCSharpGlue" ...)` (`:896,2976+`). `SkiaSharp.il`: `pinvokeimpl("libSkiaSharp" ...)` (`:53536+`).
- `0Harmony.dll` 2.2.2: `DelegateTypeFactory` `DefineDynamicAssembly` (`0Harmony.il:121-225`), `FastAccess`/`MethodInvoker` using `MonoMod.Utils.DynamicMethodDefinition` and `ILGenerator` (`:403-412,446-495,838+`), `MethodPatcher` IL emission/finalizers (`Harmony_MethodPatcher.cs:67-238,972-1020`).
