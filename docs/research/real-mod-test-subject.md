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
