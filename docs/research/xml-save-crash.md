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
  and run with `--sdk <sdk-copy>` (or add a `--bcl-dll` option).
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
