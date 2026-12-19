# Switch-Smapi embedded/AOT plugin analysis

Date: 2026-12-19
Submodule: `external/Switch-Smapi` (fork `https://github.com/DreadLord025/Switch-Smapi`, pinned commit `c76f385d1ca50df28c3776aecb0c34fe7c41b5b4`)
Upstream vendored snapshot: SMAPI tag `4.5.2`, commit `821167e5c511bf3a2d98f604e5e838561c469219` (`external/Switch-Smapi/upstream/SMAPI/.upstream-commit`)
Target of analysis: embedding as an **offline AOT plugin** for `StardewMAPI-nx` (desktop Stardew Valley 1.6.15.x under mono-nx AOT + MonoGame DesktopVK in a homebrew NRO), **not** as an Atmosphere `exefs/subsdk9` module.
Scope: read-only review of README/BUILDING/docs, `src/native/*`, `src/managed/SwitchSMAPI/*`, `src/compat/*`, `tools/*`, `atmosphere/*`, `.github/workflows/build.yml`. No files were modified; proposed diffs are not applied.

## 0. Executive summary

| Layer | Files | Verdict for embedded AOT |
|---|---|---|
| SMAPI 4.5.2 public API surface | `src/compat/StardewModdingAPI/` (compiles `upstream/SMAPI/src/SMAPI/{*.cs,Events/*,Enums/*,Utilities/*}` + Toolkit semver) | **Reuse** source list verbatim; drop/replace SwitchSMAPI-bound `Framework/*` adapters |
| Core interfaces | `src/compat/SMAPI.Toolkit.CoreInterfaces/` (4 upstream files, ver 4.5.2.0) | **Reuse as-is** |
| Manifest/SemVer model | `upstream/SMAPI/src/SMAPI.Toolkit/...` (Manifest, ManifestValidator, SemanticVersion, JsonHelper/converters, ModScanner) | **Prefer upstream Toolkit subset** over SwitchSMAPI internal reimplementations |
| SwitchSMAPI internal manifest/semver | `src/managed/SwitchSMAPI/Framework/{ModManifest,IManifest,SemanticVersion}.cs` | Usable as a lightweight parser only; gaps/bugs vs SMAPI (content packs, UpdateKeys, MinimumApiVersion check) |
| Mod discovery/order/registry semantics | `Core/ModLoader.cs`, `Core/ModRegistry.cs` | **Semantics reusable as a library**; runtime `Assembly.LoadFrom`/resolver/reflection must be replaced by a static pre-generated mod catalog |
| Event hub | `Framework/Events/EventManager.cs` | **Reusable** (pure managed); raise points must come from offline hooks, not runtime Harmony |
| Helpers (data/i18n/log/reflection/input) | `Framework/{Logging,Data,Translation,Reflection,Input,Content}/*` | Mostly reusable after path parameterization; ContentHelper has reflection/generic-AOT risk and stub paths |
| Patching (Harmony) | `Framework/Patching/*`, `PlatformEmulation/{Environment,Process}Emulator.cs` | **Not AOT-compatible** — replace with offline Mono.Cecil patch stage + host stubs |
| Engine entry | `Core/Program.cs` | **Replace** with host-invoked embedded entry; hardcodes `sdmc:/SMAPI` and is Harmony-first |
| Native bootstrap | `src/native/*` | **Drop from embedded build** (subsdk9 exefs, Mono export scanning, `mono_jit_init_version` hooking) |
| Atmosphere tooling | `tools/{package_mod,generate_npdm,generate_patch,install}.py`, `atmosphere/contents/*` | **Atmosphere-only**; disable/exclude in embedded profile, keep host replacements |
| Reference fetcher | `tools/fetch_reference_assemblies.py` | Still useful for compile-time references (desktop mod reference assemblies) |

Documentation itself confirms the Atmosphere/Mono-hook design is obsolete for the retail title: `README.md:6-17`, `docs/AUDIT.md:9-40` (Stardew 1.6.15.13 Switch is BRUTE native C++, no Mono, `rtld` absent), `docs/ARCHITECTURE.md:3-9`. The `StardewMAPI-nx` design spec already classifies this submodule as a plugin providing the compat shim, manifest/semver rules, mod-loading semantics and offline patch contributions (`docs/superpowers/specs/2026-12-19-stardewmapi-nx-design.md:46-48,105-119`).

---

## 1. Components usable as-is (or with light parameterization) for the embedded AOT port

### 1.1 `SMAPI.Toolkit.CoreInterfaces` — usable as-is

- Project: `external/Switch-Smapi/src/compat/SMAPI.Toolkit.CoreInterfaces/SMAPI.Toolkit.CoreInterfaces.csproj:6-22`
- Sources: `upstream/SMAPI/src/SMAPI.Toolkit.CoreInterfaces/{IManifest,IManifestContentPackFor,IManifestDependency,ISemanticVersion}.cs` (4 files, compiled verbatim).
- Output identity: `SMAPI.Toolkit.CoreInterfaces`, `AssemblyVersion 4.5.2.0` (`csproj:8,12-14`). This is the assembly identity SMAPI 4.x mods bind to; must not change.
- `netstandard2.0`, no dependencies, interfaces only → fully Mono AOT-safe.
- Keep it referenced by both the compat shim and the host/runtime adapters so `StardewModdingAPI.IManifest : SMAPI.Toolkit.CoreInterfaces.IManifest` identity matches mods.

### 1.2 `StardewModdingAPI.dll` SMAPI 4.5.2 public API surface — reusable (source-level)

- Project: `external/Switch-Smapi/src/compat/StardewModdingAPI/StardewModdingAPI.csproj`.
- Compiles verbatim from upstream:
  - `upstream/SMAPI/src/SMAPI/*.cs` (43 files) excluding `Constants.cs`, `Context.cs`, `Program.cs`, `LogLevel.cs`, `GamePlatform.cs` (`csproj:63-65`).
  - `upstream/SMAPI/src/SMAPI/Events/*.cs` (68 files) excluding `AssetsInvalidatedEventArgs.cs`, `ModMessageReceivedEventArgs.cs` (`csproj:66-68`).
  - `upstream/SMAPI/src/SMAPI/Enums/*.cs` (`csproj:69-70`).
  - `upstream/SMAPI/src/SMAPI/Utilities/*.cs` excluding `DelegatingModHooks.cs`, `Keybind.cs`, `KeybindList.cs` (`csproj:71-73`).
  - Toolkit semver/platform/path/exception: `SemanticVersion.cs`, `SemanticVersionComparer.cs`, `Framework/SemanticVersionReader.cs`, `Utilities/Platform.cs`, `Utilities/PathUtilities.cs`, `Serialization/SParseException.cs` (`csproj:76-87`).
- This is the right building block for mod binary compatibility: interfaces (`IMod`, `IModHelper`, `IModEvents`, content/data/reflection/multiplayer interfaces), `Mod`, `SButton`, `Translation`, event args, enums. No Harmony usage in the included upstream public API sources (only `IReflected*`, `Translation.cs` use `System.Reflection`, which is AOT-safe with metadata preservation).
- Replacement shims (also reusable, mostly AOT-safe):
  - `Shim/TypeShims.cs` — `LogLevel`, `GamePlatform` (adds `Switch = 4`, lines 22-28, which upstream `GamePlatform.cs` lacks), internal `SCore.TicksElapsed`, `IModMetadata`/`SimpleModMetadata`, `SGame.InputStateProvider`, `SInputState`, `AssetLoadOperation`/`AssetEditOperation` records, `VerboseLogStringHandler`, `ModMessageModel`, `JsonHelper`, `AssetsInvalidatedEventArgs`, `ModMessageReceivedEventArgs`.
  - `Shim/Polyfills.cs` — netstandard2.0 polyfills (`IsExternalInit`, interpolated-string handler attributes, nullability attributes, `IReadOnlySet<T>`, deconstruct/`TryAdd`, `ReadOnlySet<T>`). AOT-safe.
  - `Shim/Keybind.cs`, `Shim/KeybindList.cs` — upstream copies patched only for `StringSplitOptions.TrimEntries`; depend on `SGame.GetInputState` (wired by host input helper).
  - `Shim/ContextAndConstants.cs` — `Context` and `Constants` stubs. **Usable only after parameterizing paths**: `Constants.GamePath/ContentPath/DataPath/LogDir/SavesPath` hardcode `sdmc:/SMAPI` (`ContextAndConstants.cs:28,37-43`), `ApiVersion = 4.5.2`, `TargetPlatform = GamePlatform.Switch` (lines 30-35).
- **Not usable as-is** for embedded mode: the engine-bound adapters in `src/compat/StardewModdingAPI/Framework/*.cs` (7 files) because they hard-reference internal `SwitchSMAPI.*` types and `SwitchSMAPI.csproj` (`StardewModdingAPI.csproj:24`):
  - `SmapiModHelper.cs` (constructs internal ContentHelper/DataHelper/Reflector/TranslationHelper/MultiplayerHelper; `SmapiModHelper.cs:40-70`)
  - `SmapiManifestAdapter.cs` (adapts internal `SwitchSMAPI.Framework.IManifest` → upstream `IManifest`; line 12)
  - `SmapiMonitor.cs` (wraps internal `Monitor`; lines 7-10)
  - `SmapiModEvents.cs` (bridges internal `EventManager`/`InputHelper` → upstream event args; lines 23-53, 66-120; `SmapiContentEvents`/`SmapiSpecializedEvents` mostly empty, lines 407-412)
  - `SmapiContent.cs`, `SmapiInputHelper.cs`, `SmapiOtherHelpers.cs` (use internal helpers and `StardewValley`/`MonoGame`/`xTile` types).
- In an embedded build these adapters should either be excluded (host implements `IModHelper`, `IModEvents`, `IModRegistry`, etc. directly against `StardewModdingAPI` public interfaces) or refactored to depend only on public interfaces + host abstractions. Details in section 3.
### 1.3 Manifest / semantic-version / mod-semantics logic

**Preferred source: upstream Toolkit (already vendored, pristine)**
- `upstream/SMAPI/src/SMAPI.Toolkit/Serialization/Models/Manifest.cs:10-109` — full `IManifest` implementation (sanitizes fields, `[JsonExtensionData] ExtraFields`, optional `ContentPackFor`, `EntryDll`, `MinimumApiVersion`, `MinimumGameVersion`, `UpdateKeys`, dependencies).
- `.../Serialization/JsonHelper.cs`, `InternalExtensions.cs`, `SParseException.cs`, `Converters/{ManifestContentPackForConverter,ManifestDependencyArrayConverter,SemanticVersionConverter,NonStandardSemanticVersionConverter,SimpleReadOnlyConverter}.cs` — SMAPI's exact JSON parsing for manifests.
- `.../Framework/ManifestValidator.cs:17-104` — EntryDll XOR ContentPackFor, invalid filename chars, required fields (`Name`, `Version != 0.0.0`, `UniqueID`), slug validation via `PathUtilities.IsSlug`, dependency ID validation.
- `.../SemanticVersion.cs`, `SemanticVersionComparer.cs`, `Framework/SemanticVersionReader.cs` — upstream SemVer 2.0 semantics (what mods' `MinimumApiVersion`/`MinimumVersion` checks expect).
- `.../Utilities/PathUtilities.cs` (`IsSlug`; depends only on BCL + `System.Text.RegularExpressions`), `Utilities/Platform.cs`.
- `.../Framework/ModScanning/{ModScanner,ModFolder,ModParseError,ModType}.cs` — nested mod-folder scanning, content-pack detection, manifest parse diagnostics. Dependencies are BCL + `Newtonsoft.Json` + `PathLookups/{IFileLookup,CaseInsensitiveFileLookup,MinimalFileLookup}.cs` (all in upstream tree, no NuGet needed).
- `.../Framework/UpdateData/UpdateKey.cs` + `ModSiteKey.cs` — update-key parsing (no network needed).
- Optional: `Framework/ModData/*`, `Framework/ModBlacklistData/*` (depend on Json.NET only).
- **Avoid** compiling the whole `SMAPI.Toolkit.csproj` (`SMAPI.Toolkit.csproj:13-20`): it drags `HtmlAgilityPack`, `Markdig`, `Pathoschild.Http.FluentClient`, `VdfConverter`, `Microsoft.Win32.Registry` for network clients/game scanner/markdown, none needed for manifest/mod semantics. Compile a **minimal Toolkit subset project** instead (see section 3).
- Subset verification notes (from `using` directives):
  - `ManifestValidator` + `PathUtilities` + `Manifest`/converters/`JsonHelper` + `ModScanning/*` compile with only `Newtonsoft.Json`.
  - `PathUtilities` and `ModScanner` use `System.Text.RegularExpressions` (check flags; strip `RegexOptions.Compiled` for AOT — see section 4).
  - `Manifest.cs` has `#if NET6_0_OR_GREATER` guards for `NotNullIfNotNull`; compiles at netstandard2.0.

**SwitchSMAPI internal reimplementations (usable but weaker)**
- `src/managed/SwitchSMAPI/Framework/IManifest.cs:7-65` — duplicate `IManifest`/`IManifestDependency`/`ISemanticVersion` in namespace `SwitchSMAPI.Framework` (not `SMAPI.Toolkit.CoreInterfaces`). Do not expose these to mods; only useful internally if the engine is kept.
- `src/managed/SwitchSMAPI/Framework/ModManifest.cs`:
  - Requires `EntryDll` (`Required.Always`, lines 28-29) → cannot parse Content Packs (`ContentPackFor` mods without EntryDll).
  - `ExtraFields` intentionally excludes `"updatekeys"` (`ModManifest.cs:79-85`) yet `SmapiManifestAdapter.BuildUpdateKeys` reads `_inner.ExtraFields["UpdateKeys"]` (`SmapiManifestAdapter.cs:32-33,80-88`) → **UpdateKeys are always lost**. Bug.
  - No `MinimumGameVersion`/`ContentPackFor` typed fields (pushed to `ExtraFields` as `JToken`/object, re-parsed by the adapter).
  - No field normalization, no slug validation, no nested mod-folder scanning.
- `src/managed/SwitchSMAPI/Framework/SemanticVersion.cs:7-128` — independent SemVer 2.0 implementation (regex at lines 11-15 with `RegexOptions.Compiled`; prerelease numeric comparison at lines 91-106 per AUDIT #20). Correct-ish after fixes, but not assembly-identical to `StardewModdingAPI.SemanticVersion`/`ISemanticVersion`; adapter re-parses via `ToString()` (`SmapiManifestAdapter.cs:54-63`).
- Recommendation: for embedded mode use upstream `Manifest` + `ManifestValidator` + `SemanticVersion` + `ModScanner` as canonical manifest/semver semantics (host `mods validate` and runtime metadata). Keep SwitchSMAPI copies only if the legacy engine is still built.

**Mod discovery / dependency-order / registry semantics**
- `src/managed/SwitchSMAPI/Core/ModLoader.cs`:
  - Reusable *algorithm* (port to a pure library):
    - Direct-child folder scan + `manifest.json` (`ModLoader.cs:148-211`).
    - Required `UniqueID`/`EntryDll` checks, EntryDll path escape check (192-198).
    - Duplicate UniqueID detection (215-231).
    - 3-state DFS topological sort with required/optional dependency handling, `MinimumVersion` checks, cycle detection, skip propagation (236-302).
    - Sorted directory enumeration (158), per-mod exception isolation (130-137, 205-207).
  - Bugs/gaps to fix if reused:
    - `MinimumApiVersion` is compared against the **core engine assembly version 1.0.0.0** (`ModLoader.cs:181-190`, `SwitchSMAPI.csproj:14-15`), not SMAPI API version `4.5.2`. A mod declaring `"MinimumApiVersion": "4.0.0"` is rejected as requiring a newer API. Should compare against compat `Constants.ApiVersion` (4.5.2).
    - Discovery only scans immediate subdirectories (`Directory.GetDirectories(modsRoot)` + `manifest.json`), unlike upstream `ModScanner` (nested folders, content packs, zip warnings).
    - Uses `Assembly.LoadFrom`, `GetExportedTypes`, `Activator.CreateInstance`, reflection on `StardewModdingAPI.Mod`, `AppDomain.CurrentDomain.AssemblyResolve` (`ModLoader.cs:52-113,307-410,417-524`) — incompatible with no-JIT AOT / no dynamic assembly loading. Replace with build-generated static `IEmbeddedModCatalog` (section 3).
    - `Path.GetFullPath` on `sdmc:/...` devoptab paths (193-195) is risky under POSIX Mono path semantics (may prefix `/` or cwd); see section 4.
- `src/managed/SwitchSMAPI/Core/ModRegistry.cs:9-107` — usable semantics (`ModEntry`/`SmapiModEntry`, duplicate rejection, `Get`/`IsLoaded`/`GetFrom`/`LogSummary`). However the compat-facing `SmapiModRegistry` is a **stub returning empty/null** (`SmapiOtherHelpers.cs:293-303`), so cross-mod `GetApi<T>`, `IsLoaded`, `GetAll` do not work today. Embedded host must supply a real `IModRegistry` backed by this registry / generated catalog.

### 1.4 Event hub and non-Harmony helpers (reusable after path parameterization)

- `Framework/Events/EventManager.cs:7-68` — pure event aggregation (GameLoop/Display/World/Player/Input/Multiplayer groups, `Raise*` methods). Subscriber exception isolation in `EventGroupBase.Raise` (72-87); allocations skipped when no subscribers (108-135). AOT-safe. **Host/offline hooks must call the public `Raise*` methods** (`RaiseUpdateTicking/Ticked`, `RaiseGameLaunched`, `RaiseSaveLoaded`, ...) instead of `HarmonyPatcher`.
- Internal event interfaces/args in `Framework/Events/I*Events.cs` — pure managed, reusable.
- `Framework/Logging/LogManager.cs:13-132` + `Monitor.cs:7-38` — pure `System.IO` logging with 10 MB rotation and buffered flush; directory injected via constructor (`LogManager(string logDirectory)`), so host can point it at the StardewMAPI-nx SD log directory. `Console.Error.WriteLine` for Warn+ is harmless.
- `Framework/Data/DataHelper.cs` — JSON files, global/save data; `GetCurrentSaveId()` reflects `StardewValley.Game1.uniqueIDForThisGame` via `Type.GetType("StardewValley.Game1, Stardew Valley")` (106-121). Replace with host `Func<string?>` provider or direct reference to desktop `Game1`.
- `Framework/Translation/TranslationHelper.cs` — loads `i18n/default.json` + locale files; token replacement via reflection on token object properties (89-117, `RegexOptions.Compiled` at line 90 — strip `Compiled` for AOT). `GetGameLocale()` reflects `LocalizedContentManager.CurrentLanguageCode` (70-85) — prefer host provider/direct call.
- `Framework/Reflection/Reflector.cs` — pure reflection wrappers with caching; works under Mono AOT with metadata preserved (no `Reflection.Emit`). Caveat: `MethodInfo.Invoke` on generic methods/valuetypes and trimming (section 4).
- `PlatformEmulation/PathEmulator.cs:9-36`, `RegistryEmulator.cs:11-35` — pure static helpers (no Harmony). `PathEmulator.Remap` maps Windows drive/UNC paths to `sdmc:/SMAPI/Windows|UNC`; `RegistryEmulator` has hardcoded `sdmc:/atmosphere/contents/0100E65002BB8000/romfs` values (15-20) — parameterize or adapt to `/stardew/...`. Note `RegistryEmulator` is **not wired to anything** (AUDIT.md:107-108).
- `Framework/Input/InputHelper.cs:10-160` — uses MonoGame `Keyboard/GamePad/Mouse.GetState` (available via MonoGame DesktopVK/SDL2); `BeginTick()` must be called by the host each tick (previously from Harmony Update prefix, `HarmonyPatcher.cs:80-83`); gamepad map at 141-148. Could be reused or replaced by host input source (`SGame.InputStateProvider`).
- `Framework/Multiplayer/MultiplayerHelper.cs` — mostly a stub (`SendViaGame` logs "Would send message", 70-86); low priority, stub/skip.
- `Framework/Content/ContentHelper.cs` — see section 4: reflection + `MakeGenericMethod` content loading, Texture2D unsupported, content events not fired.

### 1.5 Tools — usability matrix

| Tool | Atmosphere-specific? | Embedded verdict |
|---|---|---|
| `tools/fetch_reference_assemblies.py` (lines 20-77) | No (fetches desktop `StardewModders/mod-reference-assemblies` into `src/managed/refs`, plus `smapi-internal/`) | Keep as optional compile-time reference fetcher; StardewMAPI-nx normally uses the user's game dir / own reference assemblies |
| `tools/package_mod.py` | Yes (exefs/subsdk9 + NPDM + `SMAPI/` SD layout) | Replace with StardewMAPI-nx SD payload packager |
| `tools/generate_npdm.py` | Yes (exefs `main.npdm` FsAccessFlag bits) | Disable/remove in embedded profile |
| `tools/generate_patch.py` | Yes (Atmosphere IPS for `mono_jit_init_version` in NSO) | Disable/remove; replace with Mono.Cecil offline IL patcher |
| `tools/install.py` | Yes (merges Atmosphere payload onto SD) | Disable/replace |
| `atmosphere/contents/*` | Yes (title-specific exefs/romfs placeholders + README) | Exclude from embedded payload |

---

## 2. Atmosphere-specific components and embedded replacements

| Component / file | Why it is Atmosphere/retail-specific | Embedded-mode replacement |
|---|---|---|
| `src/native/Makefile:1-107` | Builds ARM64 NSO via devkitA64 `switch_rules`, `elf2nso`, `-fPIE` for subsdk9 (31-37, 85-87) | Not built in embedded profile. Host NRO build uses devkitPro/devkitA64 linking mono-nx + MonoGame/Vulkan, not the `subsdk9` rule |
| `src/native/source/main.cpp:17-26,35-75,83-101,121-123` | `.init_array` constructor (`__attribute__((constructor(101)))`, 83-86) loaded as an extra exefs module; mounts `sdmc`, opens `sdmc:/SMAPI/logs/bootstrap.log` (40), resolves Mono exports, hooks `mono_jit_init_version`; stub `main()` for crt0 (121-123) | Host launcher (libnx NRO `main`) initialises mono-nx runtime, registers AOT modules, mounts SD via libnx, and calls managed embedded entry (`SwitchSmapi.Embedded.EmbeddedRuntime.Initialize/Start`) directly; logging goes to host logger/SD path |
| `src/native/source/mono_hook.cpp:30-44,51-52,123-179,185-208,229-305` | Scans loaded NSO modules for 23 Mono embedding exports (`mono_hook_resolve`), pattern-scans `mono_jit_init_version`, installs trampoline hook, then `mono_domain_assembly_open("sdmc:/SMAPI/SwitchSMAPI.dll")` → `mono_runtime_invoke(Program.SmapiMain)` | No export scanning/hooking: mono-nx runtime is linked directly and initialized by the launcher (`mono_jit_init_version` is a normal call, not a hook). Managed entry is called via direct AOT-callable export or `mono_runtime_invoke` on the already-registered AOT image; no `domain_assembly_open` of loose DLLs (mods compiled into the NRO) |
| `src/native/source/hook.cpp:10-38,51-60` | ARM64 absolute-branch trampolines, `svcMapProcessMemory` RW alias, stub pool in `.text.smapi_stub_pool`, `svcQueryMemory` | Not used: no runtime native code patching. Offline IL patching at build time instead |
| `src/native/source/elf_utils.cpp`, `include/elf_defs.h`, `include/elf_utils.h` | Enumerates loaded NSO modules (MOD0), scans export hash tables, pattern scan | Not used in embedded mode |
| `src/native/include/mono_api.h:5-11,29-117` | Hand-resolved function-pointer table for Mono embedding API (24 fns) via NSO export scan | Reference only: mono-nx links these (and AOT registration APIs like `mono_aot_register_module`) at link time; launcher calls `mono_jit_init_version` normally |
| `src/native/source/logger.cpp:29-91`, `include/logger.h` | libnx `Mutex` + `fopen("sdmc:/SMAPI/logs/bootstrap.log")` file logger for injected module | Replace with libnx/stdio or host logger; managed `LogManager` writes to configured SD log dir (`sdmc:/stardew/logs` or similar) |
| `tools/generate_npdm.py:1-53,91-141` | Patches retail `main.npdm` ACID/ACI0 `FsAccessFlag` bits 0 (ApplicationInfo) + 21 (SdCard) for exefs override (`atmosphere/contents/<tid>/exefs/main.npdm`) | Obsolete: NRO homebrew has normal user FS permissions via libnx `fsdevMountSdmc`; no NPDM generated or shipped |
| `tools/generate_patch.py:126-160,182-192,208-332` | Atmosphere IPS32 patch for retail NSO: heuristic ARM64 Mono 6.12 signatures (`SIGNATURES["1.6"]`), absolute trampoline to bootstrap address (ASLR-broken), writes build-id-named `.ips` + `.meta.json`; default output is an empty patch (311-314) | Replace with offline managed IL patcher in StardewMAPI-nx (Mono.Cecil): Harmony attribute scan/apply, `PatchAll`/manual `Harmony.Patch` call-site rewrite, desktop-only API stubs. No ARM64/NSO patching |
| `tools/package_mod.py:44-75,86-128,131-181` | Validates NSO (`NSO0` magic) and NPDM; layout `atmosphere/contents/<title-id>/exefs/subsdk9`, optional `main.npdm`, `SMAPI/*.dll`, `SMAPI/Mods`, `SMAPI/version.json`, `sdk/` | Replace with host packager: SD layout `/switch/StardewMAPI-nx.nro`, `/stardew/...` content/data/mods metadata, logs; artifact validation + deterministic manifest (section 5) |
| `tools/install.py:32-47,65-109,124-167` | Merges Atmosphere/SMAPI payload to SD root, checks `atmosphere/contents/.../subsdk9` and `SMAPI/SwitchSMAPI.dll` | Disable/replace with StardewMAPI-nx install/package step |
| `atmosphere/contents/0100E65002BB8000/{exefs,romfs}` and `01009DF004CBC000/...` (+ `exefs/README.txt`) | Title-specific exefs/romfs placeholders and NPDM instructions | Excluded from embedded build/payload |
| `.github/workflows/build.yml:12-35,47-133` | Builds NSO in devkitA64 container, packages Atmosphere ZIP, release text about subsdk9 | Add separate embedded CI job (managed only: build `Embedded` profile + manifest + tests); keep legacy job isolated/optional |
| Logger paths in managed code | `Core/Program.cs:16-19` (`sdmc:/SMAPI/{Mods,logs,data}`), `Shim/ContextAndConstants.cs:28,37-43`, `PlatformEmulation/*.cs:15-20,11`, `mono_hook.cpp:39-42` | Host-provided roots via `EmbeddedHostConfig`: ModsRoot, LogsRoot, DataRoot, ContentRoot; `Constants`/`Context` getters read from host config; `Program.cs` not compiled in embedded profile |
| Runtime Harmony patches | `Framework/Patching/HarmonyPatcher.cs:29-53` (core patches on `Game1.Update/Draw/newDayAfterFade/SaveGame.Save/loadForNewGame/afterLoadSave/activeClickableMenu/exitToTitle/performTenMinuteClockUpdate`), `PlatformEmulation/EnvironmentEmulator.cs:23-35`, `ProcessEmulator.cs:12-25`, `Core/Program.cs:56-80` | No runtime Harmony. Offline IL patcher inserts calls to the host event raiser / stubs at the same hook points; `HarmonyPatcher.cs` is a useful *specification* of required hook points. `Environment/Process` emulation becomes host stubs / offline call-site rewrites |

---

## 3. Concrete file-by-file changes to expose an `EmbeddedPlugin` profile

Goal: from `external/Switch-Smapi`, build a small, AOT-safe output set:

```
artifacts/embedded/
  StardewModdingAPI.dll             (SMAPI 4.5.2 public API + shims; 4.5.2.0)
  SMAPI.Toolkit.CoreInterfaces.dll  (4.5.2.0)
  SwitchSmapi.Embedded.dll          (host contract + reusable mod semantics + offline patch metadata)
  SwitchSmapi.Embedded.xml          (optional docs)
  Newtonsoft.Json.dll               (or resolved from parent)
  0Harmony.Ref.dll                  (optional metadata-only compat stub; never executed)
  embedded-manifest.json            (version/capabilities/hashes contract, section 5)
```

No `SwitchSMAPI.dll` engine, no `0Harmony.dll` runtime, no native NSO, no `atmosphere/**`.

### 3.1 `src/Directory.Build.props` — add profile switch

Minimal diff (not applied):

```xml
<PropertyGroup>
  <!-- Atmosphere (default, legacy) or Embedded (AOT plugin subset) -->
  <SwitchSmapiProfile Condition="'$(SwitchSmapiProfile)' == ''">Atmosphere</SwitchSmapiProfile>
  <DefineConstants Condition="'$(SwitchSmapiProfile)' == 'Embedded'">$(DefineConstants);SWITCHSMAPI_EMBEDDED</DefineConstants>
  <StardewReferencePath Condition="'$(StardewReferencePath)' == ''">$(GameReferencePath)</StardewReferencePath>
</PropertyGroup>
```
Also allow the reference folder to be passed as a desktop game dir (`StardewReferencePath` / existing `StardewSwitchDump`); the projects compile against `Stardew Valley.dll`, `MonoGame.Framework.dll`, `xTile.dll`, `BmFont.dll`, `StardewValley.GameData.dll` (`SwitchSMAPI.csproj:34-55`, `StardewModdingAPI.csproj:35-56`). Documenting the property as generic (not "Switch dump") avoids confusion in StardewMAPI-nx.

### 3.2 `src/compat/StardewModdingAPI/StardewModdingAPI.csproj`

Changes:
1. Remove/condition the `ProjectReference` to `SwitchSMAPI.csproj` (line 24): only needed by the engine-bound `Framework/*` adapters.
2. Conditionally exclude `Framework/{SmapiModHelper,SmapiModEvents,SmapiContent,SmapiInputHelper,SmapiOtherHelpers,SmapiManifestAdapter,SmapiMonitor}.cs` under `Embedded` (they reference internal `SwitchSMAPI.Framework.*` types).
3. Conditionally remove `Lib.Harmony` PackageReference (line 28) and `0Harmony.dll` copy item (line 31) under `Embedded`; public API sources do not use Harmony. Keep `Newtonsoft.Json` (needed by `TypeShims.cs` `JsonHelper`/`ModMessageReceivedEventArgs`; also upstream public API).
4. Keep all upstream `Compile Include` globs (lines 62-88) unchanged. Optionally add host-neutral helpers under `Framework/` if any adapter is retained.
5. Replace hardcoded `Constants` paths: refactor `Shim/ContextAndConstants.cs:28,37-43` to read from a settable `HostPaths` class, e.g.:

```csharp
public static class HostPaths {
    public static string SdRoot { get; set; } = "sdmc:/SMAPI";
    public static string ContentPath { get; set; } = SdRoot + "/Content";
    public static string DataPath { get; set; } = SdRoot;
    public static string LogDir { get; set; } = SdRoot + "/logs";
    public static string SavesPath { get; set; } = SdRoot + "/Saves";
}
// Constants.GamePath => HostPaths.SdRoot; etc.
```
(Or apply `EmbeddedHostConfig` onto `Constants` via an explicit `ApplyToConstants()` call.)

Example conditional items:

```xml
<ItemGroup Condition="'$(SwitchSmapiProfile)' == 'Embedded'">
  <Compile Remove="Framework\SmapiModHelper.cs;Framework\SmapiModEvents.cs;Framework\SmapiContent.cs;Framework\SmapiInputHelper.cs;Framework\SmapiOtherHelpers.cs;Framework\SmapiManifestAdapter.cs;Framework\SmapiMonitor.cs" />
  <PackageReference Remove="Lib.Harmony" />
  <None Remove="..\..\..\upstream\SMAPI\build\0Harmony.dll" />
</ItemGroup>
<ItemGroup Condition="'$(SwitchSmapiProfile)' != 'Embedded'">
  <ProjectReference Include="..\..\managed\SwitchSMAPI\SwitchSMAPI.csproj" />
  <PackageReference Include="Lib.Harmony" Version="2.3.3" />
  <None Include="..\..\..\upstream\SMAPI\build\0Harmony.dll" Link="0Harmony.dll" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```
(Adjust existing ItemGroups so `Newtonsoft.Json` remains; `Microsoft.CSharp` can be dropped under Embedded unless mods need `dynamic`.)

### 3.3 New: `src/compat/SMAPI.Toolkit.Minimal/SMAPI.Toolkit.Minimal.csproj`

A trimmed compile of upstream Toolkit files (`netstandard2.0`, `Newtonsoft.Json` only), `AssemblyName` e.g. `SMAPI.Toolkit.Minimal` (or fold sources into `SwitchSmapi.Embedded.dll` to avoid an extra assembly):

```xml
<ItemGroup>
  <ProjectReference Include="..\SMAPI.Toolkit.CoreInterfaces\SMAPI.Toolkit.CoreInterfaces.csproj" />
</ItemGroup>
<ItemGroup>
  <Compile Include="..\..\..\upstream\SMAPI\src\SMAPI.Toolkit\Serialization\JsonHelper.cs" Link="Serialization\JsonHelper.cs" />
  <Compile Include="..\..\..\upstream\SMAPI\src\SMAPI.Toolkit\Serialization\InternalExtensions.cs" Link="Serialization\InternalExtensions.cs" />
  <Compile Include="..\..\..\upstream\SMAPI\src\SMAPI.Toolkit\Serialization\SParseException.cs" Link="Serialization\SParseException.cs" />
  <Compile Include="..\..\..\upstream\SMAPI\src\SMAPI.Toolkit\Serialization\Converters\*.cs" Link="Serialization\Converters\%(Filename)%(Extension)" />
  <Compile Include="..\..\..\upstream\SMAPI\src\SMAPI.Toolkit\Serialization\Models\*.cs" Link="Serialization\Models\%(Filename)%(Extension)" />
  <Compile Include="..\..\..\upstream\SMAPI\src\SMAPI.Toolkit\Framework\ManifestValidator.cs" Link="Framework\ManifestValidator.cs" />
  <Compile Include="..\..\..\upstream\SMAPI\src\SMAPI.Toolkit\Framework\SemanticVersionReader.cs" Link="Framework\SemanticVersionReader.cs" />
  <Compile Include="..\..\..\upstream\SMAPI\src\SMAPI.Toolkit\SemanticVersion.cs" Link="SemanticVersion.cs" />
  <Compile Include="..\..\..\upstream\SMAPI\src\SMAPI.Toolkit\SemanticVersionComparer.cs" Link="SemanticVersionComparer.cs" />
  <Compile Include="..\..\..\upstream\SMAPI\src\SMAPI.Toolkit\Utilities\Platform.cs" Link="Utilities\Platform.cs" />
  <Compile Include="..\..\..\upstream\SMAPI\src\SMAPI.Toolkit\Utilities\PathUtilities.cs" Link="Utilities\PathUtilities.cs" />
  <Compile Include="..\..\..\upstream\SMAPI\src\SMAPI.Toolkit\Utilities\PathLookups\*.cs" Link="Utilities\PathLookups\%(Filename)%(Extension)" />
  <Compile Include="..\..\..\upstream\SMAPI\src\SMAPI.Toolkit\Framework\ModScanning\*.cs" Link="Framework\ModScanning\%(Filename)%(Extension)" />
  <Compile Include="..\..\..\upstream\SMAPI\src\SMAPI.Toolkit\Framework\UpdateData\UpdateKey.cs" Link="Framework\UpdateData\UpdateKey.cs" />
  <Compile Include="..\..\..\upstream\SMAPI\src\SMAPI.Toolkit\Framework\UpdateData\ModSiteKey.cs" Link="Framework\UpdateData\ModSiteKey.cs" />
</ItemGroup>
```
Excluded deliberately: `Clients/*` (HTTP), `GameScanning/*` (registry/Steam/GOG), `MarkdownExtensions/*` (Markdig), `ModBlacklistData`/`ModData` (optional; Json.NET only if wanted), `ModToolkit.cs` (user-agent/network wrapper), `Utilities/EnvironmentUtility.cs`/`FileUtilities.cs` (not needed by PathUtilities/ModScanner/ManifestValidator; verify on first build).

### 3.4 Extract reusable mod semantics into an embedded library

New project `src/embedded/SwitchSmapi.Embedded/SwitchSmapi.Embedded.csproj` (`netstandard2.0`; references `StardewModdingAPI`, `SMAPI.Toolkit.CoreInterfaces`, `SMAPI.Toolkit.Minimal`, `Newtonsoft.Json`; no Harmony, no game refs unless needed).

Suggested contents:
- `EmbeddedHostConfig.cs`
  ```csharp
  public sealed class EmbeddedHostConfig {
      public string ModsRoot { get; set; } = "";
      public string LogsRoot { get; set; } = "";
      public string DataRoot { get; set; } = "";
      public string ContentRoot { get; set; } = "";
      public string SavesPath { get; set; } = "";
      public Func<string?> SaveIdProvider { get; set; } = () => null;
      public Func<string> GameLocaleProvider { get; set; } = () => "en";
      public bool VerboseLogging { get; set; }
  }
  ```
- `IEmbeddedModDescriptor` / `IEmbeddedModCatalog`: build-generated static mod list replacing `Assembly.LoadFrom`:
  ```csharp
  public interface IEmbeddedModDescriptor {
      IManifest Manifest { get; }                    // SMAPI.Toolkit.CoreInterfaces.IManifest
      string ModTypeName { get; }
      Func<IModHelper, object> CreateInstance { get; } // new MyMod() without reflection
  }
  public interface IEmbeddedModCatalog {
      IReadOnlyList<IEmbeddedModDescriptor> Mods { get; }
  }
  ```
  Generated by StardewMAPI-nx build stage (or source generator) from the resolved mod list; ensures `new ModEntry()` and `Entry(helper)` are statically reachable for AOT.
- `ModResolver.cs` — pure port of `ModLoader.ResolveDependencyOrder` (`ModLoader.cs:215-303`) + validation (`ManifestValidator.TryValidateFields`) returning ordered IDs + diagnostics (missing required dep, version too old, cycle, duplicate ID, skip propagation). Usable host-side (pre-AOT `mods validate`/`build-plan.json`) and runtime-side.
- `ModDiscovery.cs` — wrapper over upstream `ModScanner`/`ModFolder` (preferred) or direct-folder scan (`ModLoader.cs:148-211`) for host validation; returns mod folders + parse errors.
- `EmbeddedModLoader.cs` — consumes `IEmbeddedModCatalog`, uses `ModResolver` + `ModRegistry` semantics, constructs helpers (host-supplied factory), sets `Mod.Helper`/`Monitor`/`ModManifest` (setters are `internal` in `StardewModdingAPI`; add `[InternalsVisibleTo("SwitchSmapi.Embedded")]` to `StardewModdingAPI.csproj` or expose an `EmbeddedModBootstrapper` in the compat assembly). Calls `Entry(helper)` in dependency order; no `Assembly.LoadFrom`, `GetExportedTypes`, `AssemblyResolve`, `Activator` reflection.
- `EmbeddedRuntime.cs` — replaces `Core/Program.cs`:
  - `public static int Initialize(EmbeddedHostConfig config, IEmbeddedModCatalog catalog, IEmbeddedHelperFactory helperFactory)` (or `Start(...)`), constructs `LogManager(config.LogsRoot)`, `EventManager`, input source, `ModRegistry`, applies config to `HostPaths`/`Constants`, loads mods via `EmbeddedModLoader`.
  - Exposes host-facing raisers for offline hooks: methods forwarding to `EventManager.RaiseUpdateTicking/Ticked`, `RaiseGameLaunched`, `RaiseSaveLoaded`, `RaiseDayStarted`, `RaiseMenuChanged`, etc. (or a public `EventManager` property). Must update `SCore.TicksElapsed` (in compat shim) so event-args `IsMultipleOf` works — expose via `InternalsVisibleTo` or move tick setter into a public host raiser.
  - No hardcoded `sdmc:/SMAPI` defaults except optional fallbacks; no `AssemblyResolve`; no Harmony/platform emulation; no `GamePatcher.Apply`.
- `OfflinePatchMetadata/` — DTOs + JSON serializer for patch contribution contract (consumed by StardewMAPI-nx analyzer/patcher):
  ```csharp
  public sealed class HarmonyPatchMetadata {
      public string Assembly { get; set; } = "";
      public string PatchType { get; set; } = "";
      public string PatchKind { get; set; } = ""; // Prefix/Postfix/Transpiler/Finalizer
      public string TargetType { get; set; } = "";
      public string TargetMember { get; set; } = "";
      public string? PatchMethod { get; set; }
      public int Priority { get; set; }
      public bool IsAttributeBased { get; set; }
      public bool RequiresRuntimeResolution { get; set; } // manual harmony.Patch / PatchAll / dynamic
      public string[]? UnsupportedReasons { get; set; }
  }
  ```
  Plus `EmbeddedCapabilities`/`EmbeddedFeatureFlags` mirrored into `embedded-manifest.json`.
- Optionally reuse pure helpers by linking existing files instead of duplicating: `PlatformEmulation/{PathEmulator,RegistryEmulator}.cs` (parameterize paths), `Framework/Events/EventManager.cs` + event interfaces/args, `Framework/Logging/{LogManager,Monitor,LogLevel,IMonitor}.cs`, `Framework/Data/{DataHelper,IDataHelper}.cs`, `Framework/Translation/{TranslationHelper,ITranslationHelper}.cs`, `Framework/Reflection/{Reflector,IReflectionHelper}.cs`, `Core/ModRegistry.cs` (semantics), `Framework/Content/ContentHelper.cs` only after fixing reflection/generic issues (or replace with host content pipeline). Linked via `<Compile Include="..\..\managed\SwitchSMAPI\Framework\...\*.cs" Link="..."/>`; keep namespaces consistent and avoid duplicate type identity conflicts with the compat `StardewModdingAPI` assembly.

### 3.5 `src/managed/SwitchSMAPI/SwitchSMAPI.csproj` — guard legacy-only pieces

Either:
- (A) Keep `SwitchSMAPI.csproj` untouched for the legacy Atmosphere profile and build `SwitchSmapi.Embedded.csproj` from linked/shared sources (least invasive), or
- (B) Add conditions to `SwitchSMAPI.csproj`:
  ```xml
  <ItemGroup Condition="'$(SwitchSmapiProfile)' == 'Embedded'">
    <Compile Remove="Core\Program.cs;Core\ModLoader.cs;Framework\Patching\HarmonyPatcher.cs;Framework\Patching\IHarmonyPatch.cs;PlatformEmulation\EnvironmentEmulator.cs;PlatformEmulation\ProcessEmulator.cs" />
    <Compile Include="Core\Embedded*.cs" />
    <PackageReference Remove="Lib.Harmony" />
    <None Remove="..\..\..\upstream\SMAPI\build\0Harmony.dll" />
  </ItemGroup>
  ```
  and add `#if !SWITCHSMAPI_EMBEDDED` around `HarmonyPatcher`/emulator call sites (all currently in `Program.cs`, which is removed).
- If refactoring in place, mark `HarmonyPatcher.cs`, `IHarmonyPatch.cs`, `EnvironmentEmulator.cs`, `ProcessEmulator.cs`, `Core/Program.cs` as legacy-only and add `Core/EmbeddedEntry.cs`, `Core/EmbeddedModLoader.cs`, `Contract/*.cs`.

### 3.6 Parameterize paths and environment (small diffs)

- `src/compat/StardewModdingAPI/Shim/ContextAndConstants.cs:28,37-43`: make `Constants.*Path`/`LogDir`/`SavesPath` settable via `HostPaths`.
- `src/managed/SwitchSMAPI/PlatformEmulation/RegistryEmulator.cs:15-20`: replace `sdmc:/atmosphere/contents/0100E65002BB8000/romfs` with configurable `HostPaths.ContentPath`.
- `src/managed/SwitchSMAPI/PlatformEmulation/EnvironmentEmulator.cs:13-21`: legacy only; embedded uses host env/stub (`HostPaths.AppData`, etc.).
- `src/compat/StardewModdingAPI/Shim/Keybind.cs:18` / `Shim/TypeShims.cs:50-55`: keep `SGame.InputStateProvider` as host bind point; host sets it during initialization (`SGame` is internal → expose a public `StardewModdingAPI.HostInput` binder or `InternalsVisibleTo`).
- `src/compat/StardewModdingAPI/Shim/ContextAndConstants.cs:6-24`: `Context.IsGameLaunched/IsWorldReady/...` setters are `internal`; host needs `[InternalsVisibleTo("SwitchSmapi.Embedded")]` or public host bind methods. Same for `SCore.TicksElapsed` (`TypeShims.cs:34-36`) and `SInputState`.
- `src/managed/SwitchSMAPI/Framework/Logging/LogManager.cs:15-17,33-47`: keep `MAX_FILE_BYTES`/rotation; host passes `config.LogsRoot`.
- Remove `RegexOptions.Compiled` under embedded (`Framework/SemanticVersion.cs:11-15`, `Framework/Translation/TranslationHelper.cs:90`; check upstream `PathUtilities`/`ModScanner` regex flags too).

### 3.7 Build/export script and solution

- Add `src/embedded/SwitchSmapi.Embedded.sln` (or add projects to `SwitchSMAPI.sln` and build with `/p:SwitchSmapiProfile=Embedded`).
- Add `tools/export_embedded.py` (manifest + copy into `artifacts/embedded/`):
  - Build: `dotnet build src/embedded/SwitchSmapi.Embedded.sln -c Release -p:SwitchSmapiProfile=Embedded -p:StardewReferencePath=<path>`
  - Copy `StardewModdingAPI.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`, `SwitchSmapi.Embedded.dll`, `Newtonsoft.Json.dll` (and optional `0Harmony.Ref.dll`) to `artifacts/embedded/`.
  - Compute SHA-256, read assembly versions, read git commit (`git rev-parse HEAD`), write `embedded-manifest.json` (section 5).
  - Do not invoke `generate_npdm.py`, `generate_patch.py`, `package_mod.py`, `install.py`, or the `src/native` Makefile.
- CI: add `build-embedded` job (managed build with `SwitchSmapiProfile=Embedded`, run `export_embedded.py`, upload artifact); leave legacy Atmosphere job intact or tag-gated.

---

## 4. Dependencies and AOT risks under mono-nx (and what to stub)

| Dependency / mechanism | Where used | Risk under Mono AOT (no JIT) | Mitigation / stub |
|---|---|---|---|
| `0Harmony.dll` (runtime from `upstream/SMAPI/build/0Harmony.dll`; compile ref `Lib.Harmony 2.3.3`) | `SwitchSMAPI.csproj:21-29`, `StardewModdingAPI.csproj:28-31`, `HarmonyPatcher.cs`, `EnvironmentEmulator.cs`, `ProcessEmulator.cs`, `Program.cs:74-77` | **Blocker if executed**: Harmony uses `MonoMod.Core`/`MonoMod.RuntimeDetour`/`MonoMod.Utils` with `System.Reflection.Emit`, `DynamicMethod`, JIT-compiled detours and runtime method-body rewriting. Full AOT has no JIT / dynamic method compilation; also needs writable executable pages (unsupported/unsafe on Horizon homebrew NRO). AUDIT.md:110-111 already warns the bundled DLL targets a newer runtime than netstandard2.0. | Never load/execute Harmony at runtime. StardewMAPI-nx patch stage uses Mono.Cecil to scan `[HarmonyPatch]`/`PatchAll`/manual `Harmony.Patch` and bake prefixes/postfixes/transpilers offline into IL (or rewrite calls to direct event raisers). Ship a **compile-time-only stub** `0Harmony` assembly (or omit real DLL from NRO); analyzer flags programmatic/dynamic patches (`RequiresRuntimeResolution`). Remove Harmony calls from `Program.cs`/platform emulation in embedded build. |
| `Newtonsoft.Json` 13.0.4 | Manifest parsing, `JsonHelper`, `DataHelper`, `ReadConfig`, `TranslationHelper`, adapters, upstream Toolkit converters | Mostly works under AOT but relies heavily on reflection, `MakeGenericMethod` for collection contracts and generic `DeserializeObject<T>`; metadata for mod config/model types must be preserved (no trimming). | Keep `Newtonsoft.Json` AOT-compiled + linked; preserve metadata (no trimming of game/shim/mod assemblies); avoid runtime-constructed generics not statically referenced. For manifest validation prefer upstream Toolkit converters compiled in. |
| `Microsoft.CSharp` 4.7.0 | `SwitchSMAPI.csproj:27`, `StardewModdingAPI.csproj:30` | Runtime C# binder for `dynamic` uses Reflection.Emit/expando; unreliable under AOT. Only needed if mods use `dynamic`. | Drop reference in embedded profile; analyzer flags `dynamic` in mods; stub/fail if encountered. |
| `Stardew Valley.dll`, `MonoGame.Framework.dll`, `xTile.dll`, `BmFont.dll`, `StardewValley.GameData.dll` | Compile-time refs (`SwitchSMAPI.csproj:34-55`, `StardewModdingAPI.csproj:35-56`); runtime `Type.GetType("..., Stardew Valley")` lookups in `ContentHelper.cs:98`, `HarmonyPatcher.cs:35,145,261`, `DataHelper.cs:109`, `TranslationHelper.cs:73`, `MultiplayerHelper.cs:90` | In StardewMAPI-nx these are the **desktop** 1.6.15.x assemblies under MonoGame DesktopVK, compiled AOT. Type identity depends on desktop assembly names (`Stardew Valley`, `MonoGame.Framework`, `xTile`, `BmFont`); `Type.GetType` string lookup requires the assembly loaded as AOT module with metadata preserved. Adapter signatures (`Game1.Update(GameTime)`, `Draw(GameTime)`, `SaveGame.Save`, `LocalizedContentManager.CurrentLanguageCode`, `LanguageCode`) must match desktop 1.6.15.x; compile against the user's game dir / reference assemblies (the fetcher targets desktop mod refs). | Compile against desktop game refs. Prefer direct typed calls (`Game1.content`, `LocalizedContentManager.CurrentLanguageCode`) over `Type.GetType` reflection; pass host delegates (`SaveIdProvider`, `GameLocaleProvider`). Ensure all game assemblies are AOT-registered modules with full metadata. |
| `ContentHelper.LoadFromGame<T>` reflection + `MakeGenericMethod` | `Framework/Content/ContentHelper.cs:75-128` | Locates `ContentManager.Load<T>` by reflection then `MakeGenericMethod(typeof(T)).Invoke(...)`. Under AOT each `Load<T>` instantiation must be pre-generated/registered; runtime `MakeGenericMethod` throws for uninstantiated types; generic virtual/interface methods add risk. `LoadFromModFolder` throws for `Texture2D` (53-57), falls back to JSON for other types; content events never fired (`SmapiModEvents.cs:407-412`). | Replace with host content manager (or statically instantiated typed dispatcher over known asset types: `Texture2D`, `Dictionary<...>`, `string`, `byte[]`, `Map`, ...); implement real `AssetRequested`/`IAssetEditor`/`IAssetLoader` pipeline or at least wire host hooks. Gate content-dependent mods via capabilities. |
| Reflection (`Reflector.cs`, `SmapiReflectionHelper`, `Translation` token props) | `Framework/Reflection/Reflector.cs:10-163`, `SmapiOtherHelpers.cs:46-96`, `TranslationHelper.cs:104-115`, upstream `Translation.cs` | Field/property/method reflection works in Mono AOT **if** metadata is present (no trimming) and no `Reflection.Emit`. `MethodInfo.Invoke` on generic methods/structs/varargs can fail; `MakeGenericMethod` only for statically known instantiations; `Type.GetType` needs registered assembly. | Preserve metadata for game/shim/mods; avoid `MakeGenericMethod`; `Reflector` caching is fine. Analyzer can warn on heavy reflection in mods. |
| `EnvironmentEmulator`/`ProcessEmulator` Harmony patches on BCL | `PlatformEmulation/EnvironmentEmulator.cs:23-35`, `ProcessEmulator.cs:12-25`, `Program.cs:72-80` | Patching `System.Environment.GetFolderPath`/`System.Diagnostics.Process.Start` at runtime needs Harmony/detours → impossible in AOT. | Remove from embedded build. Offline IL patch stage rewrites mod call sites to host stubs/no-op (`Process.Start` → no-op, `Environment.GetFolderPath` → `HostPaths`) or set Mono/Unix env vars (`HOME`, `XDG_DATA_HOME`) before runtime init. `PathEmulator`/`RegistryEmulator` remain pure helpers callable without patching. |
| `Assembly.LoadFrom`, `AppDomain.AssemblyResolve`, `GetExportedTypes`, `Activator.CreateInstance`, `Type.GetMethod().Invoke` | `Core/ModLoader.cs:52-113,307-410,417-524` | No dynamic assembly loading or JIT in full AOT; `Assembly.LoadFrom` of arbitrary mod DLLs cannot work; resolving `StardewModdingAPI` at runtime is unnecessary when statically referenced; `Activator.CreateInstance` works only for AOT-compiled types with preserved ctors. | Replace with build-generated static `IEmbeddedModCatalog` (`new Mod()` + typed entry delegate); all mods and dependency DLLs compiled/linked into the NRO; drop `AssemblyResolve`/`RegisterAssemblyResolver`. |
| Assembly identity of `StardewModdingAPI` / `SMAPI.Toolkit.CoreInterfaces` | `StardewModdingAPI.csproj:13-15` (`4.5.2.0`), `SMAPI.Toolkit.CoreInterfaces.csproj:12-14` (`4.5.2.0`) | Mods compiled for PC bind to these names/versions; changing version or public API signatures breaks binding/linking in the AOT image. | Keep `AssemblyVersion 4.5.2.0` exactly; bump only with upstream SMAPI compatibility; verify via `embedded-manifest.json`. |
| `RegexOptions.Compiled` | `Framework/SemanticVersion.cs:11-15`, `TranslationHelper.cs:90`; check upstream `PathUtilities.cs`/`ModScanner.cs`/`SemanticVersion.cs` regex flags | On Mono compiled regex may use `Reflection.Emit`/dynamic methods, unavailable/unsafe under full AOT. | Strip `RegexOptions.Compiled` in embedded profile; prefer upstream `SemanticVersionReader` (manual parser). |
| `System.Linq`, `Enum.TryParse`, generic collections | throughout adapters/helpers | Generic LINQ/collections AOT-compile fine when statically instantiated; `Enum.TryParse<TEnum>` needs enum metadata preserved; generic virtual/interface instantiations are the main AOT gap. | Keep full metadata; ensure AOT covers generic instantiations used by game/shim/mods. |
| `Path.GetFullPath` on `sdmc:/...` devoptab paths | `ModLoader.cs:193-195`; `Path.Combine` in `DataHelper`, `ContentHelper`, `TranslationHelper`, `SmapiModHelper.ReadConfig/WriteConfig` | Mono on Switch uses POSIX `System.IO`; `Path.GetFullPath("sdmc:/SMAPI/Mods/x")` prefixes cwd or `/`, breaking libnx devoptab lookup; `Path.GetInvalidFileNameChars()` differs from Windows (upstream `ManifestValidator` uses it). | Use host path abstraction; validate relative EntryDll lexically (reject `..`, rooted paths, separators) instead of `GetFullPath` on device paths; normalize separators; `Path.Combine("sdmc:/...", rel)` keeps prefix. |
| Logging / filesystem write | `LogManager.cs:97-100` (`FileStream`), `DataHelper`, `TranslationHelper` | `sdmc:` must be mounted by libnx launcher before managed code; SD writes can stutter (buffering/rotation already added, AUDIT #15). | Host mounts `sdmc` early and passes writable roots; keep buffered flush/log rotation; avoid `GetFullPath`. |
| Threading / Mono embedding | entry called from launcher; events on game thread; `LogManager` locks | Managed entry must run on a Mono-attached thread (launcher main thread after `mono_jit_init` or via `mono_thread_attach`); native threads must attach before calling managed code. | Host calls managed entry on main thread after runtime init; `mono_thread_attach` for other threads; keep managed `lock`. |
| `System.Console` / stdout | `LogManager.cs:76-78` | Homebrew NRO stdout may be invisible; harmless but silent. | Route Warn/Error to host log callback/SD file; optional nxlink console in debug. |
| `SButton` values / `Keybind` / `SGame.InputStateProvider` | `Shim/Keybind.cs:18`, `Shim/TypeShims.cs:50-55`, `SmapiInputHelper.cs:14-60`, `InputHelper.cs:141-148` | `SButton` compiled verbatim from upstream must match values mods compiled with; host input helper must set `SGame.InputStateProvider` before `Entry` so `Keybind.GetState()` works; otherwise `SGame.GetInputState` silently returns `None`. | Host sets `SGame.InputStateProvider` via exposed bind method/`InternalsVisibleTo`; calls `InputHelper.BeginTick()` per tick; maps Joy-Con via SDL2/MonoGame or host input state. |
| Events/APIs that are stubs | `SmapiContentEvents` (`SmapiModEvents.cs:407-412`), `SmapiModRegistry` (`SmapiOtherHelpers.cs:293-303`), `SmapiMultiplayerHelper` (`SmapiOtherHelpers.cs:134-179`), `MultiplayerHelper.SendViaGame` (`MultiplayerHelper.cs:70-86`), `ShimAssetData` image/map mutators (`SmapiContent.cs:157-173`), `SmapiInputHelper.Press/SuppressScrollWheel` (`SmapiInputHelper.cs:81-88`) | Mods relying on `AssetRequested`, `ModRegistry.GetApi`, multiplayer messages, synthetic input, image/map patching silently do nothing or return null. | Host embedded runtime must implement real `IModRegistry` (backed by catalog + `GetApi` invocation) and a content pipeline; otherwise declare in capabilities and let analyzer gate mods using them. |
| `SCore.TicksElapsed` / event args | `Shim/TypeShims.cs:34-36`; `SmapiModEvents.cs:69-72` updates it only when internal events fire | If host raises upstream args without updating `SCore.TicksElapsed`, `UpdateTickedEventArgs.IsMultipleOf(60)` etc. always see tick 0. | Embedded `EmbeddedRuntime` tick hook updates `SCore.TicksElapsed` (expose setter via `InternalsVisibleTo` or public host raiser). |

**What to stub (summary):**
1. `0Harmony` — compile-time-only stub or absent from NRO; runtime `Patch`/`PatchAll` calls rewritten offline.
2. `System.Diagnostics.Process.Start` — no-op stub via offline IL rewrite / host stub.
3. `Environment.GetFolderPath` / special folders — host path provider or offline rewrite (no Harmony patch).
4. `Microsoft.Win32.Registry` / Windows-only APIs — no-op stub / offline rewrite (desktop Stardew path selection on Switch); note upstream `GamePlatform` has no `Switch` (only shim `TypeShims.cs:22-28` adds it).
5. `Steamworks` / `GalaxyCSharp` / `SkiaSharp` / `Lidgren` etc. — desktop-only native interops; analyzer flags, offline stubs/no-ops.
6. `Microsoft.CSharp` `dynamic` binder — flag unsupported.
7. `AppDomain.AssemblyResolve` / `Assembly.LoadFrom` — static catalog instead.
8. Stub helpers listed above (`SmapiModRegistry`, content events, multiplayer, input injection) — real host implementations or capability-gated unsupported.

---

## 5. Submodule/plugin integration API contract for StardewMAPI-nx

### 5.1 Submodule identity and pin

- Path: `external/Switch-Smapi` (`.gitmodules:1-3`, URL `https://github.com/DreadLord025/Switch-Smapi.git`).
- Pinned commit recorded by parent git index; current submodule HEAD `c76f385d1ca50df28c3776aecb0c34fe7c41b5b4` (from `git submodule status`).
- Vendored upstream marker: `external/Switch-Smapi/upstream/SMAPI/.upstream-commit` = `821167e5c511bf3a2d98f604e5e838561c469219` (SMAPI 4.5.2); public API target is **SMAPI 4.5.2**.
- Parent plugin must verify: submodule present/non-empty; `embedded-manifest.json` `forkCommit`/`upstreamSmapiVersion` matches; API assembly versions `4.5.2.0`.

### 5.2 Expected build entry point and artifacts (to add in fork per section 3)

- Build command (host plugin invokes or runs itself):
  ```
  dotnet build external/Switch-Smapi/src/embedded/SwitchSmapi.Embedded.sln -c Release \
    -p:SwitchSmapiProfile=Embedded \
    -p:StardewReferencePath=<user-game-managed-dir-or-refs>
  ```
  (or `python3 external/Switch-Smapi/tools/export_embedded.py --refs <path> --out <dir>`).
- Canonical artifact directory: `external/Switch-Smapi/artifacts/embedded/` (git-ignored; recommended default; host may pass `--out`).
- Required files:
  - `StardewModdingAPI.dll` — assembly name `StardewModdingAPI`, version `4.5.2.0`, `netstandard2.0`; SMAPI 4.5.2 public API + shims.
  - `SMAPI.Toolkit.CoreInterfaces.dll` — assembly name `SMAPI.Toolkit.CoreInterfaces`, version `4.5.2.0`.
  - `SwitchSmapi.Embedded.dll` — host contract (`SwitchSmapi.Embedded.EmbeddedRuntime`, `EmbeddedHostConfig`, `IEmbeddedModCatalog`, `IEmbeddedModDescriptor`, `ModResolver`, `ModDiscovery`, `HarmonyPatchMetadata`, `EmbeddedCapabilities`).
  - `Newtonsoft.Json.dll` — 13.0.4 (may be unified with host copy if identical).
  - `embedded-manifest.json` — machine-readable contract (below).
  - Optional: `0Harmony.Ref.dll` (metadata-only compile-time compat; never executed), `SwitchSmapi.Embedded.xml`.
- Explicitly **not** expected/consumed: `src/native/output/*.nso`, `atmosphere/contents/**`, `tools/generate_npdm.py`, `tools/generate_patch.py`, `tools/package_mod.py`, `tools/install.py`, `sdk/**`, legacy SD `SMAPI/Mods/**` layout.

### 5.3 `embedded-manifest.json` schema (proposed)

```json
{
  "schemaVersion": 1,
  "profile": "embedded-aot",
  "plugin": "Switch-Smapi",
  "forkCommit": "c76f385d1ca50df28c3776aecb0c34fe7c41b5b4",
  "upstreamSmapi": { "version": "4.5.2", "commit": "821167e5c511bf3a2d98f604e5e838561c469219" },
  "builtAt": "2026-12-19T00:00:00Z",
  "assemblies": [
    { "name": "StardewModdingAPI", "version": "4.5.2.0", "file": "StardewModdingAPI.dll", "sha256": "..." },
    { "name": "SMAPI.Toolkit.CoreInterfaces", "version": "4.5.2.0", "file": "SMAPI.Toolkit.CoreInterfaces.dll", "sha256": "..." },
    { "name": "SwitchSmapi.Embedded", "version": "1.0.0.0", "file": "SwitchSmapi.Embedded.dll", "sha256": "..." },
    { "name": "Newtonsoft.Json", "version": "13.0.0.0", "file": "Newtonsoft.Json.dll", "sha256": "..." }
  ],
  "runtimeRequirements": {
    "targetFramework": "netstandard2.0",
    "monoAot": true,
    "noJit": true,
    "noDynamicAssemblyLoad": true,
    "noRuntimeHarmony": true,
    "preserveMetadata": true
  },
  "capabilities": {
    "publicApiSurface": true,
    "coreInterfaces": true,
    "manifestValidation": true,
    "manifestModel": true,
    "modDiscovery": true,
    "modDependencyResolver": true,
    "modRegistry": true,
    "offlinePatchMetadata": true,
    "runtimeAssemblyLoading": false,
    "runtimeHarmony": false,
    "platformEmulationHarmony": false,
    "contentEvents": false,
    "contentManager": false,
    "multiplayer": false,
    "inputHelper": true
  },
  "disabledAtmosphereComponents": [
    "exefs/subsdk9",
    "exefs/main.npdm (tools/generate_npdm.py)",
    "ips patches (tools/generate_patch.py)",
    "atmosphere/contents SD layout",
    "package_mod.py / install.py",
    "runtime platform-emulation Harmony patches"
  ],
  "hostContract": {
    "assembly": "SwitchSmapi.Embedded",
    "entryType": "SwitchSmapi.Embedded.EmbeddedRuntime",
    "configType": "SwitchSmapi.Embedded.EmbeddedHostConfig",
    "catalogInterface": "SwitchSmapi.Embedded.IEmbeddedModCatalog",
    "descriptorInterface": "SwitchSmapi.Embedded.IEmbeddedModDescriptor",
    "patchMetadataType": "SwitchSmapi.Embedded.OfflinePatchMetadata.HarmonyPatchMetadata"
  },
  "paths": {
    "defaults": "none; host supplies ModsRoot/LogsRoot/DataRoot/ContentRoot/SavesPath",
    "legacyAtmosphereDefaults": ["sdmc:/SMAPI", "sdmc:/SMAPI/Mods", "sdmc:/SMAPI/logs", "sdmc:/SMAPI/data"]
  },
  "expectedModLayout": {
    "root": "<host ModsRoot>/<ModFolder>/",
    "manifest": "manifest.json",
    "manifestFields": ["Name", "Author", "Version", "Description", "UniqueID", "EntryDll|ContentPackFor", "MinimumApiVersion?", "MinimumGameVersion?", "Dependencies?", "UpdateKeys?"],
    "entryDll": "relative file name inside mod folder; must stay within mod folder",
    "i18n": "i18n/default.json plus i18n/<locale>.json",
    "config": "config.json"
  }
}
```

### 5.4 Host ↔ fork runtime contract (`SwitchSmapi.Embedded`)

- Host launcher (NRO) provides:
  - Mono runtime init (`mono_jit_init_version`) and AOT module registration; calls `EmbeddedRuntime.Initialize(config, catalog, helperFactory)` on a Mono-attached thread after initialization.
  - `EmbeddedHostConfig` with actual Switch SD roots (e.g. `sdmc:/stardew/Mods`, `sdmc:/stardew/logs`, `sdmc:/stardew/data`, `sdmc:/stardew/Content`, `sdmc:/stardew/Saves`) plus save-id/game-locale providers.
  - `IEmbeddedModCatalog` implemented by generated code (from StardewMAPI-nx build stage / `modlist.json`): per mod, `IManifest` (parsed via upstream Toolkit `Manifest` + `ManifestValidator`), `ModTypeName`, `CreateInstance(IModHelper)` delegate.
  - `IEmbeddedHelperFactory` (or fork-provided helper implementation) creating `IModHelper` implementing SMAPI 4.5.2 `IModHelper` + sub-helpers wired to host content/input/events/registry/logging. If fork keeps its helpers, they become the default.
  - Tick/event pump: host/offline-injected hooks call `EmbeddedRuntime` raisers (or `EventManager.Raise*`) at the same points identified in `HarmonyPatcher.cs` (`Game1.Update`, `Draw`, `newDayAfterFade`, `SaveGame.Save`, `loadForNewGame`, `afterLoadSave`, `exitToTitle`, `performTenMinuteClockUpdate`, `activeClickableMenu` changes), plus `Input.BeginTick` per tick and `SCore.TicksElapsed` update.
- Host build pipeline consumes:
  - Compile-time references: `StardewModdingAPI.dll`, `SMAPI.Toolkit.CoreInterfaces.dll`, `SwitchSmapi.Embedded.dll`, `Newtonsoft.Json.dll`.
  - `ModResolver`/`ManifestValidator`/`ModScanner` for `mods validate`, `build-plan.json`, `modlist.json`.
  - `OfflinePatchMetadata.HarmonyPatchMetadata` as interchange format analyzer → offline patcher (fields in section 3.4).
  - Capabilities from `embedded-manifest.json` to gate mods (e.g. reject `AssetRequested`-dependent mods if `contentEvents=false`, or implement in host).
- Versioning rules:
  - `StardewModdingAPI`/`SMAPI.Toolkit.CoreInterfaces` assembly versions stay `4.5.2.0` for mod binding; public API changes require bumping upstream SMAPI compatibility and updating `embedded-manifest.json`.
  - `schemaVersion` increments on manifest/contract breaking changes; host rejects unknown major schema.
  - `SwitchSmapi.Embedded` version independent (fork version), reported for diagnostics.
- Failure/diagnostics contract:
  - Missing submodule/artifacts → plugin error listing expected path `external/Switch-Smapi/artifacts/embedded/embedded-manifest.json` and build command.
  - Hash/version mismatch → error with expected vs actual; never silently use stale Atmosphere `SwitchSMAPI.dll`.
  - Legacy Atmosphere components detected → report as `inactive-embedded` with host replacements: launcher NRO (libnx + mono-nx), Mono AOT toolchain (not `exefs/subsdk9`), offline Cecil IL patcher (not IPS/NSO patch), StardewMAPI-nx SD payload layout (`/switch/StardewMAPI-nx.nro`, `/stardew/...`), managed/host logging (not `sdmc:/SMAPI/logs/bootstrap.log`).

### 5.5 Mod folder contract (runtime expectations)

- Runtime mods are baked into the NRO (no dynamic loading). Host may still expose `ModsRoot` for config/i18n/data; manifests for baked mods come from generated `IEmbeddedModCatalog` (or host scans `ModsRoot` using upstream `ModScanner` for diagnostics/config listing).
- Per-mod layout expected by existing helpers: `<modFolder>/manifest.json`, `<modFolder>/<EntryDll>`, `<modFolder>/i18n/default.json` + `<locale>.json`, `<modFolder>/config.json`, content relative to mod folder (`ContentHelper.Load<T>(..., ContentSource.ModFolder)`), global data under `DataRoot/global/<UniqueID>/<key>.json`, save data under `DataRoot/save/<saveId>/<UniqueID>/<key>.json` (`DataHelper.cs:96-100`).
- API target: mods compiled against SMAPI 4.x (`StardewModdingAPI` 4.5.2.0, `SMAPI.Toolkit.CoreInterfaces` 4.5.2.0) with `Mod : StardewModdingAPI.Mod` and `Entry(IModHelper)`; `ContentPackFor` mods are recognised by upstream `ManifestValidator` even though legacy SwitchSMAPI loader did not support them — host decides content-pack support and reflects it in capabilities.

---

## 6. Open decisions for the parent project

1. Should the embedded fork expose **host helper implementations** in `SwitchSmapi.Embedded.dll` (reusing fork Data/Translation/Logging/Events helpers with fixed paths + real registry/content) or stay limited to public API + manifest/resolver/patch metadata with `IModHelper` implemented in `StardewMAPI-nx` (cleaner type identity, avoids duplicate `SwitchSMAPI.Framework` internals)?
2. Canonical manifest model: upstream `SMAPI.Toolkit` `Manifest` + `ManifestValidator` + `ModScanner` (recommended, SMAPI-faithful) vs SwitchSMAPI `ModManifest` (lighter, content-pack/UpdateKeys/MinimumApiVersion gaps).
3. How `IModRegistry.GetApi<T>` works under AOT: generated typed registry of `Mod.GetApi()` results (no reflection proxy) or offline-known API interfaces.
4. Offline patch scope: attribute-based `[HarmonyPatch]` + `PatchAll` can be applied with Cecil; programmatic/dynamic Harmony patches must be rejected or require manual patch contributions. Fork contribution = metadata model + pure semantics; IL patcher lives in StardewMAPI-nx.
5. Content pipeline (`AssetRequested`, `IAssetEditor`/`IAssetLoader`, `SmapiContentEvents`) is unimplemented in the fork; decide whether StardewMAPI-nx implements SMAPI `ContentCoordinator` semantics (needed for Content Patcher-class mods) or declares it unsupported in capabilities.