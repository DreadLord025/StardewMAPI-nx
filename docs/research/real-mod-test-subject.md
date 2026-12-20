# Real-mod test subject: NPCMapLocations 3.5.2 (Bouhm)

**Date:** 2026-12-20
**Status:** recorded as the first real mod for Phase 3 validation; mod files stay on the
user's desktop (`C:\Users\DreadLord\Desktop\NPCMapLocations`) and are **not** copied
into this repository.

## Mod under test

| Field | Value |
|---|---|
| Folder | `C:\Users\DreadLord\Desktop\NPCMapLocations` |
| Manifest | `Name: NPC Map Locations`, `Author: Bouhm`, `Version: 3.5.2`, `MinimumApiVersion: 4.1.10`, `UniqueID: Bouhm.NPCMapLocations`, `EntryDll: NPCMapLocations.dll`, `UpdateKeys: [Nexus:239]` |
| Binary | `NPCMapLocations.dll` 161,792 B |
| Data | `assets/buildings.png`, `assets/data.json`, `i18n/*.json` (20 locale files incl. `default.json`, `ru.json`, `uk.json`, `zh.json`) |
| Dependencies | none declared in the manifest |

## Tool results (2026-12-20, current repository build)

`dotnet src\StardewMAPI.Nx.Cli\bin\Release\net11.0\stardewmapi-nx.dll analyze --assembly NPCMapLocations.dll`:

```text
COMPAT: Green   HARMONY: 0   DYN HARMONY: 0   REFLECT.EMIT: no   PINVOKE: 0   UNSUPPORTED: 0   ISSUES E/W/I: 0/0/0
1 Green, 0 Amber, 0 Red, 0 Unknown
```

`StardewMAPI.Nx.Patcher.Cli scan/plan NPCMapLocations.dll`:

```text
Scanned 1 assembly(ies): 0 attribute patch(es), 0 dynamic Harmony call(s).
Planned 0 attribute patch(es) ...
```

String/reference scan of `NPCMapLocations.dll`: no `0Harmony`, `HarmonyLib` or
`Harmony` strings; references `StardewModdingAPI` (3) and `Microsoft.Xna.Framework` (2);
mentions `GetApi` (1) and `GenericModConfigMenu` (4) — it integrates with
GenericModConfigMenu **optionally** through `Helper.ModRegistry.GetApi<T>`.

## Why this is a good first subject

- **Pure SMAPI mod, no Harmony at all** — it validates the no-JIT SMAPI layer without
  the offline Harmony applier in the loop: `BakedModCatalog` entry resolution
  (`NPCMapLocations.ModEntry`), SMAPI events/API, i18n/asset files staged next to the
  mod on the SD card (`hostDirectory`), and `GetApi<IGenericModConfigMenuApi>` through
  the no-JIT `NoJitInterfaceProxyFactory`/`BakedApiProxyRegistry` (GMCM not installed →
  `GetApi` must return `null` and the mod must continue without its config menu).
- It reads/writes per-save data and draws HUD/map UI (`SpriteBatch`, textures, fonts)
  which exercises the DesktopVK `mgruntime` path once Stardew boots.
- Analyzer verdict: **Green** (0 issues, 0 P/Invoke, 0 dynamic code).

## Follow-ups

1. When the mod build pipeline is wired: run `stardewmapi-nx-baking generate --mods <folder containing NPCMapLocations>`
   and check the generated `BakedModEntry` (`Bouhm.NPCMapLocations`, `NPCMapLocations.ModEntry`,
   directory `sdmc:/stardew/Mods/NPCMapLocations`), then compile against the no-JIT
   `StardewModdingAPI.dll`.
2. Stage `NPCMapLocations.dll`, `manifest.json`, `assets/`, `i18n/` next to the baked
   catalog payload (`baked-catalog.json` host directories) — the files are user-owned
   and never committed.
3. Later, add a Harmony-using mod as the second subject (exercises the offline
   `Patcher` + `0Harmony` facade + `HarmonyPlanRegistry` path; note the
   `0Harmony 2.3.3` version-reference redirect caveat in `harmony-stub-facade.md`).

## Proxy scan (2026-12-20, `stardewmapi-nx-proxies`)

`stardewmapi-nx-proxies scan NPCMapLocations.dll` → 0 diagnostics, **2 `GetApi<T>` requests / 2 generated proxies**:

| Requested interface | Target mod UniqueID | Members |
|---|---|---|
| `Bouhm.Shared.Integrations.GenericModConfigMenu.IGenericModConfigMenuApi` | `spacechase0.GenericModConfigMenu` | 10 (`AddBoolOption`, `AddKeybind`, `AddKeybindList`, `AddNumberOption` ×2, `AddSectionTitle`, `AddTextOption`, `OpenModMenuAsChildMenu`, `Register`, `Unregister`) |
| `Bouhm.Shared.Integrations.BetterGameMenu.IBetterGameMenuApi` | `leclair.bettergamemenu` | 1 (`RegisterImplementation` with `IClickableMenu`, optional delegates) |

`generate` produced 304 lines / 22,476 B (`GeneratedApiProxies.g.cs`), compiled with 0 warnings / 0 errors against the real no-JIT `StardewModdingAPI.dll`, toolkit DLLs, `Stardew Valley.dll`, `MonoGame.Framework.dll`, `StardewValley.GameData.dll` and `NPCMapLocations.dll`. With neither GMCM nor BetterGameMenu installed, `GetApi<T>` returns `null` (desktop SMAPI semantics; no null proxy registered) and NPCMapLocations continues without those optional integrations. Details: `getapi-proxies.md`.

## Bake result (2026-12-20, `stardewmapi-nx-baking` with proxy integration)

Workspace: `C:\Users\DreadLord\AppData\Local\Temp\opencode\npcml-bake` (copy of `C:\Users\DreadLord\Desktop\NPCMapLocations`: manifest, `NPCMapLocations.dll` SHA-256 `5198a381238f10e991da70a9a06e730541711c9945e6d866b35d8dca5921b5cb` identical to the untouched desktop original, `assets/`, `i18n/`; `mods\NPCMapLocations\`).

```powershell
dotnet src\StardewMAPI.Nx.Baking\Cli\bin\Release\net11.0\stardewmapi-nx-baking.dll generate `
  --mods C:\Users\DreadLord\AppData\Local\Temp\opencode\npcml-bake\mods `
  --output C:\Users\DreadLord\AppData\Local\Temp\opencode\npcml-bake\out `
  --smapi-dll C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\external\Switch-Smapi\upstream\SMAPI\src\SMAPI\bin\Release\StardewModdingAPI.dll `
  --game-dir "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" `
  --compile --json C:\Users\DreadLord\AppData\Local\Temp\opencode\npcml-bake\result.json
```

Result: **exit 0**, one assembly mod, catalog entry `Bouhm.NPCMapLocations` v3.5.2 → `NPCMapLocations.ModEntry` (`sdmc:/stardew/Mods/NPCMapLocations`), **3 generated proxies / 3 requests**:

| Interface | Declaring assembly | Requested unique ID | Members |
|---|---|---|---|
| `Bouhm.Shared.Integrations.BetterGameMenu.IBetterGameMenuApi` | `NPCMapLocations` | `leclair.bettergamemenu` | 1 |
| `Bouhm.Shared.Integrations.GenericModConfigMenu.IGenericModConfigMenuApi` | `NPCMapLocations` | `spacechase0.GenericModConfigMenu` | 10 |
| `StardewModdingAPI.Integrations.GenericModConfigMenu.IGenericModConfigMenuApi` (SMAPI's own `GetApi` call site) | `StardewModdingAPI` | `spacechase0.GenericModConfigMenu` | 5 |

Files written: `BakedModCatalog.g.cs` (2,476 B), `GeneratedApiProxies.g.cs` (28,158 B, 361 lines, sourceHash `a6e1db87b03c8d41d0fd6dfbbb5a8e6e9834dd6d654440b9f1aa5c7d0fe99bee`), `api-proxies.json` (35,254 B), `BakedMods.csproj` (3,028 B), `baked-catalog.json` (2,915 B) and compiled `bin\Release\net8.0\BakedMods.dll` (17,920 B, SHA-256 `2ce220ea30589471d90f8654a095627928b3bcc3914c8dd72f825940aa925655`); compile output: **0 warnings / 0 errors** using the installed game's MonoGame 3.8.0.1641 (the 3.8.6.1 compat build was not needed). A second run into `out2` produced byte-identical catalog/proxy source, csproj and manifest (`GeneratedApiProxies.g.cs` `a6e1db87…`, `BakedModCatalog.g.cs` `76982fe3…`, `BakedMods.csproj` `ace75de1…`, `baked-catalog.json` `8fb55609…`).

Cecil inspection of the compiled `BakedMods.dll`: `GeneratedBakedModCatalog.RegisterInterfaceProxies()` calls `new GeneratedApiProxyRegistry().RegisterInterfaceProxies()`; `GeneratedApiProxyRegistry` implements `IBakedProxyProvider` and registers the 3 interface `typeof(…)` entries via `BakedApiProxyRegistry.Register(Type, Func<object,string,string,object>)`; the three proxy classes implement their respective interfaces.

Runtime probe (net8.0 console referencing the compiled `BakedMods.dll`, real no-JIT `StardewModdingAPI.dll`, `SMAPI.Toolkit*.dll`, `Newtonsoft.Json.dll`, `NPCMapLocations.dll` and the game/MonoGame DLLs): `GeneratedBakedModCatalog` constructs with `Mods=1` (`Bouhm.NPCMapLocations`, v3.5.2, `ModType=NPCMapLocations.ModEntry`), `HarmonyPlanJson=[]`; `RegisterInterfaceProxies()` runs without exception and `BakedApiProxyRegistry.Count == 3`; `TryCreate` returns the generated proxy for the NPCMapLocations GMCM interface, SMAPI's GMCM interface and the BetterGameMenu interface, and `Register(...)` on both GMCM proxies forwards to fake provider objects (`FakeRegisterCalls=1`, `FakeSmapiRegisterCalls=1`).

Limitations: the probe runs on the Windows .NET 8 runtime (not mono-nx/Switch, no game boot, no real GMCM/BetterGameMenu mod installed); `GeneratedApiProxyDiagnostics.Sink` is still to be wired in the host bootstrap; `api-proxies.json`/csproj embed build-machine paths. Full details: `baked-mod-catalog.md` §7.
