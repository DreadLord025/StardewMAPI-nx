# Stardew save crash on mono-nx: .NET 9 reflection `XmlSerializer` bugs (writer NRE + reader AmbiguousMatch) and fix

**Date:** 2026-12-20  
**status: ROOT CAUSE FOUND + FIXED (desktop verified; hw3 NRO built, hardware run pending)**

Hardware run `hw2` crashed on the first save of a new game in mono-nx with
`System.InvalidOperationException: There was an error generating the XML document.` ->
`System.NullReferenceException` in `ReflectionXmlSerializationWriter.WriteStructMethod` called from
`WriteDerivedTypes` (`bringup-hw1/sd2/asdff_457438391_624.txt`). The root cause is a **real .NET 9 BCL bug**
(not mono-specific and not ILLink/AOT-specific): the reflection XML writer, selected on mono-nx because
`RuntimeFeature.IsDynamicCodeSupported == false`, looks up `ShouldSerialize{Name}` with
`BindingFlags.DeclaredOnly` on the runtime type. Stardew's `Item.ShouldSerializeparentSheetIndex()` is virtual on
the abstract `Item` base and inherited by all 46 concrete item types, so the lookup returns `null` and the
unchecked `method.Invoke(...)` throws `NullReferenceException` on the first saved item.

While probing deserialization of the written XML (the load path) we found a **second .NET 9 reflection-reader bug**
in the same save graph: `ReflectionXmlSerializationReader.AddObjectsIntoTargetCollection` resolves the add method
with `targetCollectionType.GetMethod("Add")`, which throws `AmbiguousMatchException` for every `NetDictionary`-derived
member (three public `Add` overloads): `Item.modDataForSerialization` on every item, the 14 `NetDictionary` fields on
`Farmer` (`cookingRecipes`, `friendshipData`, ...), `GameLocation.animals`/`terrainFeatures`, `NetWorldState`,
`SpecialOrder`, `Chest.separateWalletItems`, plus `OverlaidDictionary` (`GameLocation.objects`) and
`NetDescriptionElementList` (quests). **Fixing only the writer lets a save complete but loading any save would still
crash.**

Two fixes were implemented:

1. **GamePatcher pass `add-item-should-serialize-overrides`** (in `src/StardewMAPI.Nx.GamePatcher/`, applied
   automatically by the existing `scripts/stage_patch.sh`; no script change): adds a 3-instruction
   `public override bool ShouldSerializeparentSheetIndex()` forwarding to `Item.ShouldSerializeparentSheetIndex()`
   to every concrete `Item`-derived type that does not declare it (46 types in 1.6.15.24356). Save XML is
   byte-identical to the desktop dynamic serializer.
2. **`SystemPrivateXmlBclPatch` + CLI `patch-bcl`** (new `src/StardewMAPI.Nx.GamePatcher/Bcl/`): patches the IL-only
   .NET 9 `System.Private.Xml.dll` from the mono-nx SDK (net9.0-libnx) to (a) drop `DeclaredOnly` (BindingFlags
   62 -> 60) on both writer lookups and (b) replace the reader's `GetMethod("Add")` with an added
   `ResolveAddMethod(Type, List<object>)` helper that picks the single-parameter public `Add` matching the
   collection element type. This fixes **save and load**, all collection/member shapes, and mod-defined `Item`
   subclasses. The patched DLL is used by building with `stage_aot.sh --sdk <SDK copy with patched System.Private.Xml.dll>`
   (verified in the hw3 build below). Until `stage_aot.sh` is wired to do this automatically, a plain pipeline run
   gets fix (1) only (save works, load still hits the reader bug).

Artifacts: probe/scratch in `C:\Users\DreadLord\AppData\Local\Temp\opencode\xml-save\`, hw3 NRO in
`...\xml-save\bringup-hw3\StardewMAPI-nx-vanilla-hw3.nro` (234,914,512 B, SHA-256
`15aa9dd632cdc0175ee7ba922e3ff921f6973e1dd81b4ad16248329b9de25e98`).

---

## 1. Root cause 1: writer NRE (`ReflectionXmlSerializationWriter.WriteStructMethod`)

Source: dotnet/runtime **v9.0.0** `src/libraries/System.Private.Xml/src/System/Xml/Serialization/ReflectionXmlSerializationWriter.cs`
(fetched to `xml-save/src/`; identical in `System.Private.Xml.dll` of the mono-nx SDK, built from dotnet/runtime .NET 9):

```csharp
// WriteStructMethod, lines 598-603 (and the same pattern again at lines 630-635)
if (m.CheckShouldPersist)
{
    string methodInvoke = $"ShouldSerialize{m.Name}";
    MethodInfo method = o!.GetType().GetMethod(methodInvoke, BindingFlags.Public |
        BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)!;
    shouldPersist = (bool)method.Invoke(o, Array.Empty<object>())!;
}
```

- `[XmlInclude]` on `Item` (`Boots, Clothing, Hat, ModDataDictionary, Object, Ring, SpecialItem, Tool`) plus
  `[XmlInclude]` on `Tool` and `Object` gives the `Item` mapping its derived `StructMapping`s (`Tool` subclasses such
  as `Axe` are at depth 2: `Item -> Tool -> Axe`; `Object` at depth 1).
- `Item` declares `[XmlElement("parentSheetIndex")] public readonly NetInt parentSheetIndex` and
  `public virtual bool ShouldSerializeparentSheetIndex() { return parentSheetIndex.Value != -1; }`. No derived type
  overrides it. At import time `FieldModel(MemberInfo, ...)` (`Models.cs` line 300) looks up
  `memberInfo.DeclaringType.GetMethod("ShouldSerialize" + Name, Type.EmptyTypes)` -> finds the method on `Item` ->
  sets `CheckShouldPersist = true` on the `parentSheetIndex` `MemberMapping` for **every** derived mapping.
- At write time the writer looks the method up on the **runtime type** with `BindingFlags.DeclaredOnly`: for
  `StardewValley.Object` (1 `WriteDerivedTypes` frame) and `Axe`/`Pickaxe`/`Hoe`/`WateringCan` (2 `WriteDerivedTypes`
  frames) `GetMethod(...)` returns `null`, and `method.Invoke` throws `NullReferenceException`. The stack shape
  matches the hardware log exactly: `GenerateTypeElement -> WriteMember -> WriteElements -> WriteElement ->
  WriteStructMethod -> WriteDerivedTypes -> [WriteDerivedTypes ->] WriteStructMethod [NRE]`, called from
  `SaveSerializer.Serialize<Item>` inside `Inventory.WriteXml`.
- libnx SDK `System.Private.Xml.dll` IL (`ilspy`/Cecil dump): `WriteStructMethod` has
  `IL_0247: ldc.i4.s 62; IL_0249: callvirt Type::GetMethod(string, BindingFlags)` and the same at
  `IL_0350: ldc.i4.s 62` (62 = Public|NonPublic|Instance|Static|DeclaredOnly). The runtime `System.Private.Xml.dll`
  is dotnet/runtime .NET 9 (same code as desktop .NET 9.0.1).

**Upstream status.** dotnet/runtime PR **#126035** (commit `932247a470`, merged 2026-04-25, shipped in .NET 11)
replaced both lookups with `m.CheckShouldPersistMethodInfo!.Invoke(o, ...)`. Checked raw files: **v9.0.1, v9.0.10,
v10.0.0 and v10.0.1 still contain the buggy `GetMethod(...DeclaredOnly)` code**; `main` has the fix. The game's
desktop .NET 6 runtime is also affected in reflection-only mode; it does not show on desktop only because
`IsDynamicCodeSupported` is `true` there and the dynamic IL serializer calls `CheckShouldPersistMethodInfo` directly
(`XmlSerializationWriterILGen.cs` lines 1093/1126).

### 1.1 Desktop reproduction (probe)

Probe: `xml-save\probe\` (`XmlSaveProbe.csproj`, `Program.cs`), net9.0, runs in the toolchain container's x64
.NET 9.0.1 runtime with `AppContext.SetSwitch("System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported", false)` (same switch as
`native/xml-probe`; `PROBE_DYNAMIC=1` runs the normal dynamic baseline). It references the real desktop
`Stardew Valley.dll` 1.6.15.24356 + MonoGame/StardewValley.GameData/etc. (copied to `probe\gamelibs`, temp only),
builds starter items (`Object` Parsnip Seeds 472 x15, `Axe`, `Pickaxe`, `Hoe`, `WateringCan`, `Chest`, `Hat`, `Ring`,
`Boots`, `Clothing`, `CombinedRing`, `MeleeWeapon`, `FishingRod`, `Shears`, `Pan`, `Slingshot`, `Wand`, `MilkPail`,
`ColoredObject`, `Furniture`, `SpecialItem`) and calls `SaveSerializer.Serialize<Item>` / `new
XmlSerializer(typeof(Inventory)).Serialize` / `SaveSerializer.Deserialize<Item>`.

Original game DLL, reflection-only (`probe\run-original.log`):

```text
PROBE_INFO runtime=9.0.1 fx=.NET 9.0.1 IsDynamicCodeSupported=False IsDynamicCodeCompiled=False
TYPE StardewValley.Fence abstract=False declared=False inherited=StardewValley.Item
TYPE StardewValley.Object abstract=False declared=False inherited=StardewValley.Item
...
TYPE StardewValley.Tools.Axe abstract=False declared=False inherited=StardewValley.Item
...
TYPE_SUMMARY derived=48 missingDeclared=47 concreteMissingDeclared=46
SERIALIZE_FAIL Object(ParsnipSeeds): ... System.NullReferenceException ... WriteStructMethod <- WriteDerivedTypes <- WriteStructMethod ...
SERIALIZE_FAIL Axe: ... System.NullReferenceException ... WriteStructMethod <- WriteDerivedTypes <- WriteDerivedTypes <- WriteStructMethod ...
SERIALIZE_SUMMARY ok=0 fail=19
INVENTORY_SERIALIZE_FAIL: ... System.NullReferenceException ...
```

`derived=48` = `Item` + abstract `Tool` + 46 concrete classes (all 46 concrete classes lack a declared
`ShouldSerializeparentSheetIndex`). Dynamic desktop baseline (`probe\run-dynamic-orig.log`):
`SERIALIZE_SUMMARY ok=19 fail=0`, `ROUNDTRIP_SUMMARY ok=19 fail=0`.

`Inventory.WriteXml` called directly on a root `XmlWriter` fails with a `WriteStartElement` state error
(`StartElement in state EndRootElement`) for both dynamic and reflection; that is a probe artifact (the method
expects to be called inside `<items>`), not a bug — `new XmlSerializer(typeof(Inventory)).Serialize` is the real path.

---

## 2. Root cause 2 (sibling): reader AmbiguousMatchException on collection `Add`

Source: dotnet/runtime **v9.0.0** `ReflectionXmlSerializationReader.cs` lines 593-618 (identical in
`main` as of 2026-12):

```csharp
private static void AddObjectsIntoTargetCollection(object targetCollection, List<object?> sourceCollection,
    Type targetCollectionType)
{
    if (targetCollection is IList targetList) { foreach (...) targetList.Add(item); }
    else
    {
        MethodInfo? addMethod = targetCollectionType.GetMethod("Add");   // line 605
        if (addMethod == null) throw new InvalidOperationException(SR.XmlInternalError);
        object?[] arguments = new object?[1];
        foreach (object? item in sourceCollection) { arguments[0] = item; addMethod.Invoke(targetCollection, arguments); }
    }
}
```

Stardew 1.6 serializes `NetDictionary<TKey,TValue,TField,TSerialDict,TSelf>`-derived members as collections:
`NetDictionary` implements `IEnumerable<TSerialDict>` (`GetEnumerator()` yields one populated
`SerializableDictionary<TKey,TValue>` copy; `public void Add(TSerialDict dict) => Set(dict)`). `TypeScope` sees
`IEnumerable<SerializableDictionary<K,V>>` and maps the member as a collection whose element type is
`SerializableDictionary<K,V>` (which is `IXmlSerializable` and writes the `<item><key>..</key><value>..</value></item>`
children). The reflection writer handles this (calls `GetEnumerator()`), but the reflection reader calls
`targetCollectionType.GetMethod("Add")` on the concrete dictionary type, which has **three public `Add` overloads**
declared on `NetDictionary<TKey,TValue,TField,TSerialDict,TSelf>`:

```text
ModDataDictionary.GetMethod("Add") throws System.Reflection.AmbiguousMatchException:
  Ambiguous match found for 'Netcode.NetDictionary`5[...] Void Add(System.String, System.String)'.
MODDATA_ADD Void Add(System.String, System.String)
MODDATA_ADD Void Add(System.String, Netcode.NetString)
MODDATA_ADD Void Add(StardewValley.SerializableDictionary`2[System.String,System.String])
```

This fails even for an empty `<modData />` (the reader always calls `AddObjectsIntoTargetCollection` after reading,
with an empty list). It affects every serialized `NetDictionary`-derived member: properties
`modDataForSerialization` on `Character`, `Crop`, `Item`, `GameLocation`, `TerrainFeature`, `Quest`, `Projectile`,
`Building`; `Farmer` fields `cookingRecipes`, `craftingRecipes`, `activeDialogueEvents`,
`previousActiveDialogueEvents`, `basicShipped`, `mineralsFound`, `recipesCooked`, `fishCaught`,
`archaeologyFound`, `callsReceived`, `tailoredItems`, `friendshipData`, `chestConsumedMineLevels`; `FarmerTeam`
(`individualMoney`, `cellarAssignments`, `globalInventories`, `globalInventoryMutexes`, `limitedNutDrops`,
`friendshipData`, `calicoStatueEffects`); `GameLocation.animals`/`terrainFeatures`; `NetWorldState` (`farmhandData`,
`builders`, `LocationWeather`, `BundleRewards`, `MuseumPieces`, `Builders`); `SpecialOrder` (`preSelectedItems`,
`selectedRandomElements`, `seenParticipants`, `participants`, `unclaimedRewards`); `Chest.separateWalletItems`;
`Trinket.trinketMetadata`; `DecoratableLocation.appliedWallpaper`/`appliedFloor`; `LibraryMuseum.museumPieces`;
`CommunityCenter` bundles; `Pet.lastPetDay`; `Building.modDataForSerialization`; etc. Also other collection types
with >1 public `Add`: `OverlaidDictionary` (`GameLocation.objects`: `Add(Vector2,Object)` + `Add(SerializableDictionary)`),
`NetDescriptionElementList` (quest `parts`/`dialogueparts`: `Add(string)` + inherited `Add(DescriptionElement)`),
`NetNullableEnum<T>` (`Object.preserve`), `NetRootDictionary<T>`.

Probe (patched game DLL, unpatched BCL reflection-only):

```text
SERIALIZE_SUMMARY ok=19 fail=0
ROUNDTRIP_FAIL Object(ParsnipSeeds): ...
  [1] System.Reflection.AmbiguousMatchException: Ambiguous match found for 'Netcode.NetDictionary`5[...] Void Add(System.String, System.String)'.
     at System.Type.GetMethod(String, BindingFlags)
     at System.Xml.Serialization.ReflectionXmlSerializationReader.AddObjectsIntoTargetCollection(...)
     at System.Xml.Serialization.ReflectionXmlSerializationReader.WriteLiteralStructMethod(...)
ROUNDTRIP_SUMMARY ok=0 fail=19
--- DICTHOLDER (class DictHolder { NetStringDictionary<int, NetInt> cookingRecipes; }) ---
DICTHOLDER_XML len=334 ...<cookingRecipes><item><key><string>1</string></key><value><int>5</int></value></item>...
DICTHOLDER_ROUNDTRIP_FAIL: ... AmbiguousMatchException ...
```

So on the current mono-nx runtime, **loading any 1.6 save would crash** (the first item's `<modData />` or
`Farmer.cookingRecipes` would throw `AmbiguousMatchException` wrapped in `InvalidOperationException`).
The dynamic desktop serializer generates direct `Add(SerializableDictionary<K,V>)` calls and works.

---

## 3. Fix design

### 3.1 GamePatcher pass `add-item-should-serialize-overrides` (writer fix for vanilla items; in the existing pipeline)

New files/changes in `src/StardewMAPI.Nx.GamePatcher/`:

- `Patching/Passes/AddItemShouldSerializeOverridesPass.cs` (new): locates `StardewValley.Item` and its public
  virtual instance `bool ShouldSerializeparentSheetIndex()`; enumerates all concrete `Item`-derived types
  (`module.GetTypes()` + base-chain walk); skips types that already declare any `ShouldSerializeparentSheetIndex`
  method (already-patched or custom override) and abstract/intermediate types; adds for each remaining concrete type:
  ```il
  .method public hidebysig virtual instance bool ShouldSerializeparentSheetIndex() cil managed
  { ldarg.0; call instance bool StardewValley.Item::ShouldSerializeparentSheetIndex(); ret }
  ```
  (`MethodAttributes.Public | HideBySig | Virtual`, no `NewSlot` -> implicit override; explicit non-virtual call to
  `Item`'s implementation; `MethodBody` `InitLocals=false`, `MaxStackSize=8`). 1.6.15.24356: **46** methods added
  (`FixtureGame` fixture: 2 added, `FixtureSpecialItem` skipped).
- `Patching/GamePatchExecution.cs`: new `CommitMethodAddition(TypeDefinition, MethodDefinition, string edit)`:
  verifies the new body with `IlVerifier` before attaching, attaches it, and records a `GamePatchChange`
  (`MetadataToken=0`, `InstructionsBefore=0`, `InstructionsAfter=3`, `Before="(method not present)"`,
  `BeforeHash=""`, `AfterHash=SHA256(body lines)`), so `VerifyOutputAssembly` re-reads the written assembly and
  re-verifies the added method body/hash. Idempotent: second run finds all concrete types already declare the method
  -> `Skipped("Already patched: all 46 concrete 'StardewValley.Item'-derived type(s) already declare ...")`.
- `GamePatchCatalog.cs`: `AddItemShouldSerializeOverridesId = "add-item-should-serialize-overrides"`.
- `GamePatcher.cs`: pass registered before `register-baked-content-readers` (order preserved for the gated pass).
- No script change needed: `stage_patch.sh` runs GamePatcher with all passes and overlays `Stardew Valley.dll`.

Why not make this the only fix: the pass cannot fix the reader `AmbiguousMatchException`, and patching
`NetDictionary.Add` visibility/naming on the game side would break external callers (vanilla has 91 `Add(TKey,TValue)`
call sites in `Stardew Valley.dll`, mods call it too) or change XML mapping. A BCL patch fixes both bugs and all
item/collection types with no game-API change.

### 3.2 `SystemPrivateXmlBclPatch` + CLI `patch-bcl` (writer + reader fix; widest coverage)

New files/changes:

- `src/StardewMAPI.Nx.GamePatcher/Bcl/SystemPrivateXmlBclPatch.cs` (+ `BclPatchReport.cs` with `BclPatchStatus`
  `{Applied, AlreadyPatched, Failed}`, `BclPatchChange`): Mono.Cecil IL patch of an **IL-only** `System.Private.Xml.dll`
  (assembly name must be `System.Private.Xml`; the mono-nx SDK `net9.0-libnx-Debug-arm64/System.Private.Xml.dll` is
  IL-only, 3,985,920 B, SHA-256 `85ba52b7...a2ac43`):
  1. **Writer:** `ReflectionXmlSerializationWriter.WriteStructMethod`: at every `callvirt Type.GetMethod(string,
     BindingFlags)` (2 sites), walk back to the `ldc.i4.s 62` flags load and change 62 -> **60** (drop
     `BindingFlags.DeclaredOnly`). `o.GetType().GetMethod("ShouldSerialize"+name, Public|NonPublic|Instance|Static)`
     now finds the inherited `Item.ShouldSerializeparentSheetIndex` (or any override), and `method.Invoke(o, ...)`
     dispatches virtually — same behavior as the dynamic serializer and as the .NET 11 upstream fix in PR #126035.
  2. **Reader:** `ReflectionXmlSerializationReader.AddObjectsIntoTargetCollection`: replace
     `ldarg.2; ldstr "Add"; callvirt Type.GetMethod(string)` with `ldarg.2; ldarg.1; call ResolveAddMethod(Type,
     List<object>)`, and add a new `private static MethodInfo ResolveAddMethod(Type targetCollectionType,
     List<object> sourceCollection)` (81 IL instructions) that iterates
     `targetCollectionType.GetMethods(BindingFlags.Public | BindingFlags.Instance)`, picks the first public
     single-parameter `Add` whose parameter type `IsAssignableFrom(itemType)` where `itemType` is
     `sourceCollection[0].GetType()` when non-empty, else remembers the first single-parameter `Add` as a fallback
     (never invoked for an empty collection), else falls back to `targetCollectionType.GetMethod("Add")` for the old
     behavior. It reuses existing MethodReferences in the module (List<object>.get_Count/get_Item,
     Type.GetMethods/IsAssignableFrom/GetMethod, MemberInfo.get_Name, MethodBase.GetParameters,
     ParameterInfo.get_ParameterType, string.op_Inequality, object.GetType) and constructs fallbacks when absent.
     Writes to a temp file, re-reads it and verifies (writer flags no longer 62, helper + call present), then moves
     over the output; input is never modified. Idempotent: a patched input returns `AlreadyPatched` and copies bytes.
- `src/StardewMAPI.Nx.GamePatcher/Cli/CliApplication.cs`: new `patch-bcl --input <System.Private.Xml.dll> --output
  <System.Private.Xml.dll>` command (help updated).
- Patched libnx SDK DLL: `xml-save\bringup-hw3\bcl\System.Private.Xml.dll` = **3,985,920 B, SHA-256
  `4d887053f1af2c2521d8ee2ecc1c5f8c7061cee54d3f4cab6e14caca4a8ba74a`** (from the SDK's
  `85ba52b7...a2ac43`; CLI output: `Status: Applied, verified=True`, `IL_0247: 62 -> 60, IL_0350: 62 -> 60`,
  `patched IL_0051; helper has 81 instructions`).

**Where the BCL patch applies.** `stage_aot.sh` trims game roots against the SDK BCL (`ILLINK -d "$INPUT_DIR" -d
"$MONO_DLL_DIR" -d "$RUNTIME_DLL_DIR"`, `RUNTIME_DLL_DIR=$SDK/dotnet_runtime/artifacts/bin/runtime/net9.0-libnx-Debug-arm64`);
`INPUT_DIR` only receives the selected game DLLs (`is_runtime_name` skips `System.*`), and the AOT stage `rm -rf`s its
directory, so dropping a patched DLL into the game managed dir or `aot/inputs` does **not** work. The trimmed
`System.Private.Xml.dll` must come from a patched SDK copy. Verified mechanism (used for hw3):

```bash
# inside the toolchain container with the work dir mounted at /workdir and patched DLL at /workdir/bcl/System.Private.Xml.dll
rm -rf /tmp/sdk && cp -a /opt/mono-nx-sdk /tmp/sdk
cp /workdir/bcl/System.Private.Xml.dll /tmp/sdk/dotnet_runtime/artifacts/bin/runtime/net9.0-libnx-Debug-arm64/System.Private.Xml.dll
/repo/scripts/stage_aot.sh --workdir /workdir --sdk /tmp/sdk
```

For a permanent pipeline, `stage_aot.sh` (or a prepare step) needs to create that patched SDK copy (or accept a
`--bcl-dll`/overlay SDK dir) using `StardewMAPI.Nx.GamePatcher.Cli patch-bcl`; `scripts/*` were out of scope for
this task.

---

## 4. Verification

### 4.1 Desktop probe matrix (real `Stardew Valley.dll` 1.6.15.24356, x64 .NET 9.0.1, reflection-only)

| Run | Game DLL | `System.Private.Xml.dll` | Serialize 19 items | Inventory serialize | Round-trip 19 items | DictHolder (NetStringDictionary<int,NetInt>) |
|---|---|---|---|---|---|---|
| `run-original.log` | original | original | 0/19 (NRE, hw stack shape) | FAIL (NRE) | — | — |
| `run-patched.log` (game pass) | pass-patched | original | **19/19 OK** | OK (`len=19445`) | 0/19 (AmbiguousMatch, ModDataDictionary) | FAIL (AmbiguousMatch) |
| `run-bcl-x64.log` (BCL patch only) | **original** | x64 .NET 9.0.1 patched by the same patcher IL (IL-only rewrite) | **19/19 OK** | OK (`len=19540`) | **19/19 OK** | **OK** (`elements=1 values=1=5,2=7`) |
| `run-dynamic-orig.log` | original | original (dynamic codegen) | 19/19 OK | OK | 19/19 OK | OK |

- XML equality: all 20 XML files (19 items + inventory) from the dynamic run and the BCL-patched reflection run are
  **identical after normalizing `<swingTicker>N</swingTicker>`** (a per-run random `Tool` value): `normalized
  identical 20 diff 0`. The game-pass reflection run produces the same XML as well.
- The BCL-only run proves the BCL patch alone fixes both save and load without touching the game; the game-pass run
  proves the GamePatcher pass fixes save with the unmodified mono-nx BCL.
- Probe logs/outputs: `xml-save\probe\{run-original.log, run-dynamic-orig.log, run-patched.log, run-bcl-x64.log,
  out\, out-dynamic\}`.

### 4.2 Repo tests and build

- `dotnet test tests/StardewMAPI.Nx.GamePatcher.Tests/StardewMAPI.Nx.GamePatcher.Tests.csproj -c Release`:
  **115 passed, 0 failed** (104 previous + 11 new: `AddItemShouldSerializeOverridesPassTests` x6,
  `SystemPrivateXmlBclPatchTests` x5; existing pass-count expectations updated for the 12th pass; `ScanTests`
  allows added-method changes with `InstructionsBefore=0`/`BeforeHash=""`). New fixture
  `Fixtures/FixtureSystemPrivateXml` reproduces the buggy writer (`DeclaredOnly` flags = 62) and reader
  (`GetMethod("Add")`) shapes: unpatched fixture throws `NullReferenceException` / `AmbiguousMatchException`,
  patched fixture succeeds; CLI `patch-bcl` tested.
- `dotnet build StardewMAPI-nx.sln -c Release`: **0 warnings, 0 errors** (the solution file is named
  `StardewMAPI-nx.sln`, not `StardewMAPI.Nx.sln`).
- Real-assembly apply (`GamePatcher.Cli apply` over a copy of `bringup-v5/work/build/prepare/game/managed`):
  `Passes overall: 10 applied, 1 skipped` (Newtonsoft absent), `add-item-should-serialize-overrides`: 46 changes,
  output `Stardew Valley.dll` 5,391,360 B, SHA-256 `24f90ea0323d1f5d80a6c81008835c48a8dd0b01c74e419d1b8066c1bdbf6a3a`,
  `verified=True`; second run: `0 applied, 11 skipped` (`Already patched: all 46 concrete ...`), bit-identical copy.

### 4.3 Hardware test NRO (`hw3`) — built, hardware run pending

Work dir: `C:\Users\DreadLord\AppData\Local\Temp\opencode\xml-save\bringup-hw3\` (copy of `bringup-v5` `prepare/`
and `inputs/`; no game files inside the repo). Steps and results:

1. `patch-bcl` on the container SDK `System.Private.Xml.dll` (`85ba52b7...`) -> `bcl/System.Private.Xml.dll`
   (`4d887053...`, verified=True).
2. `bash scripts/stage_patch.sh --workdir .../bringup-hw3/work --clean --monogame-dll
   .../native/monogame-compat/out/MonoGame.Framework.dll --content-readers .../bringup-hw3/cr-out/ContentReaders.dll`
   -> exit 0, `Passes overall: 11 applied, 1 skipped`, `Stardew Valley.dll` 5,391,360 B SHA-256
   `a142b6ae1101691600f446341904670abfbb8afef6617ff4812281dfaa21ffb7` (10 hw2 passes + content readers + 46
   `ShouldSerializeparentSheetIndex` overrides), `verified=True`; native stubs 2,963, `pinvoke_stubs.c` 454,174 B
   `ae797433...` (same as hw2); 244 managed DLLs.
3. `stage_aot.sh --workdir /workdir --sdk /tmp/sdk` (patched SDK copy, see 3.2) -> exit 0:
   `72 trimmed/AOT modules`, `235,603 / 236,399` methods compiled (hw2: 235,556 / 236,352 = **+47**: 46 overrides in
   `Stardew Valley.dll` + 1 `ResolveAddMethod` in `System.Private.Xml.dll`), 0 failures, ILLink 166 warnings (same
   warning set as hw2), AOT 155.6 s. Self-check of the **trimmed** DLLs (`work/build/aot/trimmed`, hashes equal to
   `work/build/link/romfs`):
   - `System.Private.Xml.dll` 1,580,544 B (hw2 1,580,032, +512) SHA-256
     `7b9f39d46a30918955bd8943f26accba60cb3c5bfcdf5a701a3db9234f5df0fc`; `WriteStructMethod` has
     `IL_0247: ldc.i4.s 60`, `IL_0350: ldc.i4.s 60`; `AddObjectsIntoTargetCollection` calls
     `ResolveAddMethod(System.Type, List<object>)`; `ResolveAddMethod` present (81 instr) and AOT compiled
     (`System.Private.Xml.log`: `Compiled: 14298/14298`).
   - `Stardew Valley.dll` 5,388,288 B (hw2 5,387,776, +512) SHA-256
     `ab6a3a97afa793ca60f874c99dcb773e3cc78466a166e718d9f7b2c51d726849`; e.g.
     `StardewValley.Tools.Axe::ShouldSerializeparentSheetIndex()` = `ldarg.0; call bool
     StardewValley.Item::ShouldSerializeparentSheetIndex(); ret`; `Stardew_Valley.log`: `Compiled: 46311/46334`.
4. `stage_link.sh --workdir /workdir --version 0.1.0-bringup-hw3` (same env/mounts as hw2: `MGRUNTIME_LIB_DIR=/inputs/mgruntime`,
   `MGRUNTIME_INCLUDE_DIR=/inputs/mgruntime/include`, `VULKAN_LIB_DIR=/inputs/turbo/lib`,
   `VULKAN_HEADERS_DIR=/inputs/vulkan-headers`, `DEFAULT_ASSEMBLY=/Stardew Valley.dll`,
   `LAUNCHER_LOG=sdmc:/stardew/logs/launcher.log`, `EXTRA_SOURCES=/inputs/turbo/stubs/switch_elf_stubs.c`) -> exit 0:

| Artifact | Bytes | SHA-256 |
|---|---:|---|
| `xml-save/bringup-hw3/StardewMAPI-nx-vanilla-hw3.nro` | **234,914,512** | **`15aa9dd632cdc0175ee7ba922e3ff921f6973e1dd81b4ad16248329b9de25e98`** |
| `work/build/link/StardewMAPI-nx.elf` | 371,759,928 | — |
| `work/build/link/StardewMAPI-nx.map` | 17,528,413 | — |
| `work/build/aot/aot-manifest.json` SHA-256 | — | `8e9250fdca85cf869c23dd9990bb5681b19d4dd764d4fe83880383fdbfa14dd3` |

(`link-manifest.json`: `aotObjects 72`, `romfsFiles 75`, `romfsBytes 47,549,819`; NRO header `HOMEBREW` at 0x8,
`NRO0` at 0x10. hw2 was 234,897,104 B `18d79caa...`; delta +17,408 B. Note: `stage_patch/aot/link` ran with the
repo scripts as present at build time; other agents had concurrent edits in `scripts/*` and `src/native/*` that
were mounted read-only and are included in this build.)

**Deploy for hardware test:** copy `StardewMAPI-nx-vanilla-hw3.nro` to the SD card as
`sdmc:/switch/StardewMAPI-nx/StardewMAPI-nx.nro` (delete any stale copy in the same folder / hbmenu cache first, as
in hw2). Expect: new game -> save completes (no `ErrorLogs`/crash), then exit to title and load the save (exercises
`Inventory.ReadXml` + `Farmer`/`GameLocation` `NetDictionary` members) and re-save.

---

## 5. Remaining risks / follow-ups

- **Hardware verification pending:** the hw3 NRO was built and statically verified (patched trimmed IL, AOT compile
  counts, romfs=MVID/SHA) but not run on the Switch by this task. Save + reload + re-save need a hardware run.
- **Pipeline wiring for the BCL patch:** without changing `stage_aot.sh` (out of scope here), a normal pipeline run
  applies only the GamePatcher pass, so **save works but loading a save on mono-nx still throws
  `AmbiguousMatchException`**. Needed: have `stage_aot.sh` (or a prepare/aot wrapper) build a patched SDK copy via
  `StardewMAPI.Nx.GamePatcher.Cli patch-bcl --input <SDK>/.../System.Private.Xml.dll --output <sdk-copy>/.../System.Private.Xml.dll`
  and run with `--sdk <sdk-copy>` (or add a `--bcl-dll` option). **(Resolved in the §6 addendum: `stage_aot.sh` now
  applies the BCL patch automatically in its default auto mode and records it in `aot-manifest.json` `bclPatch`.)**
- **Mods:** the GamePatcher override pass covers the 46 vanilla `Item` types only; a mod-defined `Item` subclass that
  does not override `ShouldSerializeparentSheetIndex` still triggers the writer NRE unless the BCL patch is active
  (with the BCL patch, the inherited method is found — no override needed). Recommend always shipping the BCL patch.
- **Full save graph not round-tripped on desktop:** the probe covers the `Inventory`/`Item` graph (19 concrete types,
  `NetInt`/`NetString`/`NetRef`/`NetList`/`SerializableDictionary`/`Vector2`/`Color`/etc.)
  and one `NetStringDictionary<int,NetInt>` member; it does not construct a full `SaveGame`/`Farmer`/`GameLocation`.
  `ResolveAddMethod` was designed for every `NetDictionary`/collection shape found by a Cecil scan of all public
  non-`[XmlIgnore]` fields/properties in 1.6.15.24356 (60 members across vanilla save types + `OverlaidDictionary`,
  `NetDescriptionElementList`, `NetNullableEnum`), but other reflection-reader/writer edge cases in the full graph
  (quests, legacy save migration, localization-specific strings, `NetBundles`, etc.) remain untested until a real
  load on hardware/NeXium.
- **BCL patcher scope:** accepts only IL-only assemblies (the SDK libnx `System.Private.Xml.dll` is IL-only; the
  desktop x64 R2R copy needed an IL-only rewrite and is not supported by the repo tool). The patch is tied to the
  .NET 9 `System.Private.Xml` shape (MethodReferences for `List<object>.get_Count/get_Item` must exist); it fails
  cleanly (`Status: Failed`) if a different build does not match.
- **Other agents' files untouched:** repo edits are limited to `src/StardewMAPI.Nx.GamePatcher/**`,
  `tests/StardewMAPI.Nx.GamePatcher.Tests/**` and this doc. Scratch/probe/hw3 files live under
  `C:\Users\DreadLord\AppData\Local\Temp\opencode\xml-save\` only; no game files were copied into the repo.

---

## 6. Addendum (2026-12-20 follow-up): automatic `stage_aot.sh` BCL patch, CLI wiring, unified NRO

The BCL patch is now part of the normal pipeline: `scripts/stage_aot.sh` patches the SDK `System.Private.Xml.dll`
automatically before ILLink, the CLI `build` orchestrator forwards the GamePatcher CLI to it (and the mod-build
budget flags), and the unified vanilla NRO (`audio + display + saves import + XML save fix`) was built and booted in
NeXium.

### 6.1 `scripts/stage_aot.sh`

New options/flags: `--gamepatcher-dll PATH` (env `STARDEWMAPI_NX_GAMEPATCHER_DLL`),
`--bcl-patch` / `--no-bcl-patch` (env `AOT_BCL_PATCH=1` / `0`; unset = **auto**). CLI resolution:
`--gamepatcher-dll` -> `STARDEWMAPI_NX_GAMEPATCHER_DLL` -> repo default
`$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.GamePatcher/Cli/bin/Release/net11.0/StardewMAPI.Nx.GamePatcher.Cli.dll`
(inside the toolchain container with the repo mounted at `/repo`, that is `/repo/src/...`).

- **auto (default):** patch when the CLI and the SDK target exist; when the repo-default CLI is absent (e.g.
  hello/framework smoke runs without GamePatcher built) warn and record `bclPatch.status = "skipped"` (the rest of the
  AOT stage runs unchanged). An explicit `--gamepatcher-dll`/env path that does not exist exits **3** even in auto.
- **`--bcl-patch` / `AOT_BCL_PATCH=1`:** require the patch; missing CLI or missing SDK target exits **3**.
- **`--no-bcl-patch` / `AOT_BCL_PATCH=0`:** skip and record `skipped` (`reason: "disabled by --no-bcl-patch
  (AOT_BCL_PATCH=0)"`). Any other `AOT_BCL_PATCH` value exits 1.
- **Execution** (non-dry-run, after the AOT dirs are created, before ILLink): runs
  `dotnet <cli> patch-bcl --input <sdk>/.../net9.0-libnx-Debug-arm64/System.Private.Xml.dll --output
  <workdir>/build/aot/bcl/System.Private.Xml.dll` (CLI output in `logs/bcl-patch.log`). The CLI prints a text report
  (`Status: Applied, verified=True` or `Status: AlreadyPatched, verified=True`).
  - `Applied`: the patched SHA-256 must differ from the SDK original; the SDK DLL is backed up to
    `<aot>/bcl/System.Private.Xml.sdk-orig.dll`, the patched DLL is installed over the SDK file used by ILLink
    (`-d <SDK framework dir>`) and the installed SHA-256 is verified. An `EXIT` trap restores the original SDK file
    when the stage ends (`BCL patch: restored original SDK ...`). Because the patched SDK DLL is in place until exit,
    `inputs[System.Private.Xml.dll].rawSha256` in `aot-manifest.json` is the **patched** SDK SHA-256 fed to ILLink.
  - `AlreadyPatched`: the SDK DLL already contains the fix; the output SHA-256 must equal the input and the SDK is
    left untouched.
  - Non-zero CLI exit, missing output file, a patched==original SHA on `Applied`, or an unrecognized status line all
    exit **1** (no silent unpatched BCL).
- **Dry-run:** validates the CLI (required mode still exits 3 when missing) and prints
  `dry-run: BCL patch command: dotnet ... patch-bcl --input <sdk dll> --output <aot>/bcl/System.Private.Xml.dll; then
  install ... (original sha256 <sha>, restored on exit)` or `dry-run: BCL patch skipped: <reason>`.
- **Logs:** `BCL patch CLI: <path> (<source>, sha256 <sha>)`, `BCL patch: running ...`, `BCL patch applied: <sdk dll>
  (<original sha> -> <patched sha>; backup ...)`, `BCL patch already present in <sdk dll> (sha256 ...)`, `BCL patch:
  restored original SDK ...`, `BCL patch skipped: ...`.
- **Manifest (`aot-manifest.json`):** new top-level `bclPatch` object
  `{ status, cli, cliSha256, originalSha256, patchedSha256, reason }` (`status` `applied`/`already-patched`/`skipped`;
  `cli`/`cliSha256` null for disabled/no-CLI skips; `originalSha256` is the SDK DLL SHA-256 before patching, `null`
  when missing; `patchedSha256` equals `originalSha256` for `already-patched`), plus a `notes` entry. Validated by
  `python3 -m json.tool`.
- **Dry-run matrix verified in the toolchain container (tiny `ContentReaders.dll` input):** auto + repo CLI ->
  exit 0, planned command printed; `--no-bcl-patch` -> exit 0, skipped; `--bcl-patch --gamepatcher-dll
  /workdir/missing.dll` -> exit 3 with build hint; auto with `STARDEWMAPI_NX_REPO_ROOT=/tmp/fakerepo` (default CLI
  missing) -> exit 0, warning + planned skip; `AOT_BCL_PATCH=1` + missing env CLI -> exit 3; `AOT_BCL_PATCH=yes` ->
  exit 1. `bash -n scripts/stage_aot.sh` clean.
- **AlreadyPatched branch exercised** with a pre-patched SDK copy (`/tmp/sdk2` with `System.Private.Xml.dll` =
  `4d887053...`): `BCL patch already present in ... (sha256 4d887053f1af...ba74a)`, ILLink then produced 7 DLLs
  from the reduced `--assemblies ContentReaders.dll` root set (that reduced-root AOT run then failed on
  `mono-aot-cross` for `ContentReaders.dll` because the game/MonoGame assemblies were not part of the root set -
  unrelated to the BCL patch; the full unified build below covers the normal `applied` path end-to-end).

### 6.2 CLI `build` orchestrator (`src/StardewMAPI.Nx.Cli/BuildOrchestrator.cs`)

- `stage_aot` arguments now include `--gamepatcher-dll <path>` from the same resolved GamePatcher CLI used by
  `stage_patch` (`tools.GamePatcherDll`). For Docker-wrapped AOT stages the path is translated to
  `/repo/<relative>` when it is inside the repository (the normal built-CLI case) and omitted when it is outside the
  repository (the container only sees `/repo`; `stage_aot.sh` then uses its default `/repo/src/...` candidate).
  Helper: `BuildOrchestrator.ResolveAotGamePatcherPath`.
- Mod builds (`bakeUsed`): `stage_bake` gets `--minimal-aot-inputs`; `stage_aot` gets `--extra-library-trim` (alongside
  the existing `--extra-assemblies-dir <bake>/aot-inputs`).
- Tests updated in `tests/StardewMAPI.Nx.Cli.Tests/BuildOrchestrationTests.cs` (mod/no-mod/from-stage/dry-run/docker
  assertion updates + `ResolveAotGamePatcherPath_TranslatesRepoPathsOnlyForDocker`). `dotnet test
  tests/StardewMAPI.Nx.Cli.Tests -c Release`: **70 passed, 0 failed**; `dotnet build StardewMAPI-nx.sln -c Release`:
  **0 warnings, 0 errors**.

### 6.3 Unified vanilla NRO (`C:\Users\DreadLord\AppData\Local\Temp\opencode\unified\`)

Inputs: `prepare` copied from `bringup-v5\work\build\prepare`; `inputs` copied from `bringup-v5\inputs` with the
mgruntime libs replaced by `native\mgruntime\out` (**libmgruntime.a 10,385,982 B
`fce3a6346d7b65a9322813ce53cd220c4a273b37f5029d4ddced77a04bf3b1f8`, libSDL2.a 9,507,956 B
`a2c125e66dde840a4fb5cc72cbe1f557004e3cb25d6b57d252bf84c1dd5416f7`, libFAudio.a 1,771,018 B
`5ce9607cc69140e201fea22332c5c2e637a9cb698a08920c3b5822165804e88b`**, headers refreshed from
`native\mgruntime\out\include`); compatibility `native\monogame-compat\out\MonoGame.Framework.dll` 766,976 B
SHA-256 `e4e08ccfa98a6c09e58f7527d9bdf91615eda0f6d1ef8d356ab7999bf90bfa39` (display-fix build);
`ContentReaders.dll` regenerated with the current ContentReaders CLI + the new compat DLL (scan report
`bringup-v5\xnb-scan.json`): 176,640 B SHA-256 `f5387c8f0810dea3ddad6168c7fe6a37c81fc912416d4e79f8ca2f599ba62022`
(byte-identical to the v5 build); repo `src/native` current (launcher `main.c` with NSP ContentHashes mirror +
`switch_saves.c` saves import).

1. `stage_patch.sh --clean --gamepatcher-dll ... --patcher-dll ... --nativestubs-dll ... --monogame-dll <compat dll>
   --content-readers <ContentReaders.dll>`: 11 passes applied, 1 skipped (Newtonsoft absent), `Stardew Valley.dll`
   5,391,360 B SHA-256 `a142b6ae1101691600f446341904670abfbb8afef6617ff4812281dfaa21ffb7` (`verified=True`), 244
   managed DLLs, 2,963 native stubs (`pinvoke_stubs.c` 454,174 B `ae797433...`).
2. `stage_aot.sh --workdir /workdir` (Docker, default auto BCL patch): `bclPatch.status = "applied"`, CLI
   `/repo/src/StardewMAPI.Nx.GamePatcher/Cli/bin/Release/net11.0/StardewMAPI.Nx.GamePatcher.Cli.dll` SHA-256
   `350547678804de95f34081db80786c8806d4464017b4828eca67d832f8834261`, SDK original
   `85ba52b7255984badc21fcc8cbb7fb32fd0d584defc7dba5c5b38e5f31a2ac43` -> patched
   `4d887053f1af2c2521d8ee2ecc1c5f8c7061cee54d3f4cab6e14caca4a8ba74a` (restored on exit). 15 roots -> 72 trimmed/AOT
   modules, 72/72 ok, **235,603 / 236,399 methods** compiled (796 skipped), objects 380,674,592 B, **`.text`
   104,222,256 B**, ILLink 166 warnings / 0 errors, AOT 334.9 s. Self-checks: trimmed `System.Private.Xml.dll`
   1,580,544 B SHA-256 `7b9f39d46a30918955bd8943f26accba60cb3c5bfcdf5a701a3db9234f5df0fc` (`WriteStructMethod`
   `IL_0247: ldc.i4.s 60`, `IL_0350: ldc.i4.s 60`; `AddObjectsIntoTargetCollection` calls `ResolveAddMethod`; AOT
   14,298/14,298); trimmed `Stardew Valley.dll` 5,388,288 B SHA-256
   `ab6a3a97afa793ca60f874c99dcb773e3cc78466a166e718d9f7b2c51d726849` (`StardewValley.Tools.Axe::
   ShouldSerializeparentSheetIndex` = `ldarg.0; call Item::ShouldSerializeparentSheetIndex(); ret`; AOT 46,311/46,334);
   trimmed `MonoGame.Framework.dll` 763,392 B (raw `e4e08ccf...`, AOT 12,237/12,315). `aot-manifest.json` SHA-256
   `f3f8c5902a1e83e7427a90def0382fb3a62fb1fe16f62619a05b7137f822d3cf`.
3. `stage_link.sh --version 0.1.0-unified` (same env/hook layout as `vanilla-nro-bringup-v5.md`: `MGRUNTIME_*`/
   `VULKAN_*`/`EXTRA_SOURCES`, `DEFAULT_ASSEMBLY=/Stardew Valley.dll`, `LAUNCHER_LOG=sdmc:/stardew/logs/launcher.log`):
   exit 0, `switch_saves.o` linked.

| Artifact (`unified/`) | Bytes | SHA-256 |
|---|---:|---|
| `StardewMAPI-nx-vanilla-unified.nro` | **234,922,704** | **`f9ad8d51203b157ad0009c019d5f108cf1f4bc6079ef7b2c0d43a9f78a27b4c6`** |
| `work/build/link/StardewMAPI-nx.elf` | 371,782,632 | `571b740a37920d29ada0eae0f9f808714d9ca9f03425bd9d6ed1713a39d2eb72` |
| `work/build/link/StardewMAPI-nx.map` | 17,534,058 | `56d4666c0ddb5041cab359c96da86944b8906784670e358d574afb27a8afb95e` |

(`link-manifest.json`: `version 0.1.0-unified`, `aotObjects 72`, `romfsFiles 75`, `romfsBytes 47,549,819`,
`aotManifestSha256 f3f8c590...`. hw3 was 234,914,512 B; delta +8,192 B.)

4. **NeXium 0.1.0 sanity boot** (patched `nexium-patched-dynarmic.exe`, isolated data root
   `unified\nexium-data` = copy of `bringup-v5\nexium-data`, stale NRO cache deleted, 75 s, own PID only, killed):
   **60 Hz presents** (`presented=300/600/900/1200`, 300 per 5 s), **0 error-ish log lines** (Fatal/VK_ERROR/
   Assertion/null-deref/Unhandled/PANIC), **no `ErrorLogs/`** directory, no residual process. `launcher.log` has
   5 `mg-audio:` lines (`SDL switch audio device opened: 48000 Hz, 2 ch, 1024 frames`, `thread mixer -> core 2`,
   `FAudio system created: 2 ch @ 48000 Hz`, `XACT buffer initialized ...`, `first voice play ok`) and the
   `switch-saves:` sequence (`start`, `fsOpenSaveDataInfoReader(-1/1)`, `reader ... 0 entries, 0 official-title
   candidate(s)`, `done (console mirror=no, imported=0, kept=0, failed=0)`) and continues. Note: first present was at
   ~50 s after launch in this run (v5 reported ~13 s); not investigated.

### 6.4 Remaining / risks after the addendum

- **`nsp-content-root` GamePatcher pass is not implemented yet** (skipped in this build); the launcher's NSP
  ContentHashes mirror in `main.c` is present and harmless; NSP packaging was not rebuilt here.
- **Hardware test of the unified NRO is pending:** save + exit + reload + re-save with the XML fix (writer overrides
  + patched SDK BCL reader/writer), saves import, audio and display fixes. NeXium only exercised boot to the title
  loop, not save/load.
- **Mods unified build:** the CLI now wires `--minimal-aot-inputs` (bake) + `--extra-library-trim` + `--gamepatcher-dll`
  (aot), so mod pipelines also get the BCL patch in stage_aot; a full mods unified NRO was not rebuilt here.
- **SDK mutation window:** while stage_aot runs, the SDK `System.Private.Xml.dll` is replaced in place and restored by
  an `EXIT` trap; a custom `--sdk` directory must be writable. If the script is killed with SIGKILL mid-run the SDK
  DLL stays patched (the next run reports `AlreadyPatched`; the original is in
  `<aot>/bcl/System.Private.Xml.sdk-orig.dll`). Restoring happens before the process ends, so after a normal exit
  (including failures after the patch step) the SDK is pristine.
- **Full `SaveGame`/`Farmer`/`GameLocation` round-trip** remains untested until hardware/NeXium; see §5.

## 7. Addendum (2026-12-21): save LOAD failure root cause + extended BCL patch (hw4)

The hw3 hardware run showed the XML writer fix works (fresh save `sdfghjkl_457467913` = 3,066,741 B plain XML) but
**every** save load bounced silently back to the main menu. That failure was **not** the writer fix and **not** the
`GetSetMemberValueDelegate` `MakeGenericMethod` path (that block only runs when `!IsValueType && IsDynamicCodeSupported`,
i.e. on desktop JIT; under mono-nx AOT the reader uses `PropertyInfo.SetValue`/`FieldInfo.SetValue` delegates). It was
two more reflection-reader bugs in `ReflectionXmlSerializationReader.WriteLiteralStructMethod`, both reproduced on
desktop .NET 10.0.12 with `IsDynamicCodeSupported=false` and real saves:

1. `mapping.TypeDesc.Type.GetMethod("Add")` (member-map setup for add-only properties) throws `AmbiguousMatchException`
   on `Farm.Animals` / `GameLocation.Animals` (`NetLongDictionary<FarmAnimal, NetRef<FarmAnimal>>`, 3 `Add` overloads)
   as soon as the first `<GameLocation xsi:type="Farm">` is read.
2. The post-loop collection materialization does `object value = null; SetCollectionObjectWithCollectionMember(ref
   value, …)` (→ `ReflectionCreateObject(type)` → `MissingMethodException` for `GameLocation.objects`,
   `OverlaidDictionary` has no parameterless ctor) and then calls the member's setter delegate (→ `ArgumentException:
   Property set method not found.` for get-only collection properties such as `LibraryMuseum.museumPieces`).

Fix (extended `SystemPrivateXmlBclPatch`, 4 edits, per-edit idempotent, SDK output now `f35d1dc1…` from pristine
`85ba52b7…`): new `ResolveAddMethod(Type)` helper for the `WriteLiteralStructMethod` lookup; new
`GetExistingCollection(object, MemberInfo, Type)` + `IsReadOnlyPropertyMember(MemberInfo)` helpers that seed the
collection temporary with the existing member value when the collection type has no parameterless ctor or the member
is a get-only property, and skip the setter call for get-only properties; short branches in `WriteLiteralStructMethod`
are widened to long forms (Cecil does not widen them when the body grows). Verified: desktop reflection-only probe
deserializes both real saves end to end (`SaveGameInfo` + `SaveGame` with 80/83 locations); libnx SDK DLL patch
`Applied, verified=True`; hw4 NRO `xml-load\StardewMAPI-nx-vanilla-hw4.nro` 234,920,144 B SHA-256
`91cfe3dffdc8614f90b80c6d3fc74c693eb7cd502f3e947ca35eeb54539b3304` (+5,632 B vs hw3) booted in NeXium (60 Hz, 0
errors, no `ErrorLogs`); GamePatcher BCL tests 6/6, full suite 153/154 (the one failure is `NspContentRootRealDllTests`,
another agent's in-progress pass). Also: `SaveGame.TryReadSaveFile` already wraps a `0x78` first byte in
`Ionic.Zlib.ZlibStream(Decompress)`, so the game code auto-detects plain XML/zlib on read (the hw3 failure was the
reader bugs, not the official zlib file); a zlib writer pass (`Ionic.Zlib.ZlibStream.CompressBuffer` in
`getSaveEnumerator`) is designed but not implemented.

Details, evidence, hardware checklist and the zlib/save-time assessment: **`docs/research/xml-load-crash.md`**.