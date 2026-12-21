# XML save LOAD crash (hw3: every save silently returns to the main menu) — root cause, fix, hw4 NRO

**Status: ROOT CAUSE FOUND + FIXED in `SystemPrivateXmlBclPatch` (desktop reflection-only probe loads both real
saves end to end; hw4 NRO built and NeXium-booted; real-hardware load test pending).**
Working tree at the time of writing: `577949c` + other agents' in-progress changes (see §9). No commit/push; changed
paths are listed in §8.

Scratch: `C:\Users\DreadLord\AppData\Local\Temp\opencode\xml-load\` (`probe/`, `tools/`, `hw4/`, `dotroot/`,
`*.log`). No game files or keys in the repo.

---

## 1. Symptom (hardware, hw3 NRO `15aa9dd6…` / unified `f9ad8d51…`)

- Saving works: fresh save `saves/sdfghjkl_457467913` (3,066,741 B, plain UTF-8 BOM XML).
- Loading fails for **every** save — the fresh one and the imported official Switch save `Deepland_457105222`
  (`SaveGameInfo` 67,567 B plain XML; main file 120,045 B zlib `78 9C` → 3,511,691 B XML, version 1.6.15).
- The Load menu lists the saves (so `SaveGameInfo` → `SaveSerializer.Deserialize<Farmer>` succeeds), but selecting
  one returns to the main menu with no `ErrorLogs` entry.
- Why it is silent: `SaveGame.TryReadSaveFile` (`SaveGame.game.cs:605-643`) wraps
  `SaveSerializer.Deserialize<SaveGame>(stream)` in `try/catch (Exception ex2) { error = ex2.Message; return null; }`
  and `getSaveEnumerator` then sets `Game1.gameMode = 9; Game1.debugOutput = Game1.parseText(error); yield break;`
  — the exception text is never logged or written to `ErrorLogs`. `launcher.log` shows a clean run (no managed
  exception reaches the launcher).

## 2. Root cause — three reflection-reader bugs in .NET 9/10 `System.Private.Xml`

On mono-nx full AOT `RuntimeFeature.IsDynamicCodeSupported == false`, so `XmlSerializer` runs
`ReflectionXmlSerializationReader` (see `xmlserializer-aot.md` §5.2). Its handling of array-like members is broken
for Stardew's `NetDictionary`-derived collections and for get-only collection properties. All three bugs reproduce
identically on **desktop .NET 10.0.12** with `AppContext.SetSwitch("System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported", false)`
— they are plain BCL logic bugs, not AOT-specific. Each one fails at the first element that reaches it, for every
save (all saves contain the same `<GameLocation …>` sequence):

| # | Reader method | Failing call | Trigger in every save | Exception |
|---|---|---|---|---|
| 1 (already fixed in hw3) | `AddObjectsIntoTargetCollection` | `targetCollectionType.GetMethod("Add")` | `NetDescriptionElementList` / `NetDictionary` members of `Farmer` (`SaveGameInfo`): 2–3 public `Add` overloads | `AmbiguousMatchException` |
| 2 (new) | `WriteLiteralStructMethod` (member-map setup for add-only properties) | `mapping.TypeDesc.Type.GetMethod("Add")` | `Farm.Animals` / `GameLocation.Animals` (get-only `NetLongDictionary<FarmAnimal, NetRef<FarmAnimal>>`, 3 `Add` overloads) while building the member map of the first `<GameLocation xsi:type="Farm">` | `AmbiguousMatchException` at (1,16874) new / (1,67038) official |
| 3 (new) | `WriteLiteralStructMethod` (post-read collection materialization) | `ReflectionCreateObject(mapping.TypeDesc.Type)` then setter delegate `PropertyInfo.SetValue` | (a) `GameLocation.objects` (readonly `OverlaidDictionary`, no parameterless ctor → `MissingMethodException`, end of Farm `<objects>`); (b) `LibraryMuseum.museumPieces` (get-only `NetVector2Dictionary<string,NetString>` → `ArgumentException: Property set method not found.`) | see §4 progression |

Notes:

- **Ruled out: the earlier `MakeGenericMethod` suspicion** (`aot-runtime-hazards.md` §4.3, `xmlserializer-aot.md`
  §5.4). In `ReflectionXmlSerializationReader.GetSetMemberValueDelegate` the branch condition is
  `if (V_8) goto reflection; else goto dynamic;` with `V_8 = o.GetType().IsValueType || !RuntimeFeature.IsDynamicCodeSupported`.
  The `GetMember("GetSetMemberValueDelegateWithType", 24)` + `MakeGenericMethod` + `CreateDelegate<Func<…>>` block
  (IL_012a…) therefore runs **only when `!IsValueType && IsDynamicCodeSupported`** — i.e. on desktop JIT. Under
  mono-nx AOT (`IsDynamicCodeSupported == false`) the reader takes the plain `PropertyInfo.SetValue` /
  `FieldInfo.SetValue` delegate path (a delegate over the BCL reflection method), which works on AOT. The earlier
  mono-nx `xml-probe` passed for the same reason; hw3's `SaveGameInfo` parse on hardware also succeeded.
- **Reader detail for bug 2/3**: `WriteLiteralStructMethod` builds a `Member` per member. For an array-like
  non-array member whose single element mapping is not an `ArrayMapping` (`V_41` in the IL), it sets
  `member.Collection = new CollectionMember()`, `member.Source = b__2` (append to `member.Collection.List`) and
  skips the "read-only property → resolve `Add` and add into the existing value" branch (`b__7`). After the struct is
  read, the post-loop (IL_093d-09cf) runs for every member with `Collection != null`:
  `object value = null; SetCollectionObjectWithCollectionMember(ref value, member.Collection, member.Mapping.TypeDesc.Type);`
  which calls `ReflectionCreateObject(type)` whenever `value == null` (always), adds the items, then calls
  `GetSetMemberValueDelegate(o, member.Name)(o, value)`. `GameLocation.objects` (`OverlaidDictionary`: only a
  2-arg ctor `(NetVector2Dictionary, OverlayDictionary)`) and `LibraryMuseum.museumPieces`
  (get-only property → `PropertyInfo.SetValue` throws) both die there. Both are normally handled by generated
  serializers on desktop, so only reflection-only mode is affected.

## 3. Fix — extended `SystemPrivateXmlBclPatch` (4 edits, per-edit idempotent)

`src/StardewMAPI.Nx.GamePatcher/Bcl/SystemPrivateXmlBclPatch.cs` (`patch-bcl`; `stage_aot.sh` applies it to the SDK
`System.Private.Xml.dll` before ILLink and restores the SDK on exit):

1. **Writer** (unchanged): `ReflectionXmlSerializationWriter.WriteStructMethod` — clear `BindingFlags.DeclaredOnly`
   (62 → 60) on both `ShouldSerialize{Name}` `Type.GetMethod` lookups.
2. **Reader R1** (unchanged): `AddObjectsIntoTargetCollection` — `GetMethod("Add")` → new private static
   `ResolveAddMethod(Type, List<object>)` (picks the single-parameter public instance `Add` whose parameter accepts
   the first item's runtime type; first single-parameter `Add` for an empty list; falls back to `GetMethod("Add")`).
3. **Reader R2** (new): `WriteLiteralStructMethod` — `mapping.TypeDesc.Type.GetMethod("Add")` → new private static
   `ResolveAddMethod(Type)` overload: returns the first public instance `Add` with exactly one parameter (for
   `NetDictionary` that is `Add(TSerialDict)`, the same method R1 picks for its one-`TSerialDict`-per-`<item>` XML),
   else falls back to `Type.GetMethod("Add")`.
4. **Reader R3** (new): `WriteLiteralStructMethod` post-loop collection materialization:
   - `object value = null;` (the `ldnull` before `stloc` feeding `SetCollectionObjectWithCollectionMember`) →
     `object value = GetExistingCollection(o, memberInfo, member.Mapping.TypeDesc.Type);`
     - new helper `GetExistingCollection(object o, MemberInfo memberInfo, Type collectionType)`: returns the current
       member value (`GetMemberValue`) when the collection type is not an array/value type and has **no**
       parameterless ctor (`GetConstructor(54, null, new Type[0], null) == null`, e.g. `OverlaidDictionary`), or when
       the member is a `PropertyInfo` with `SetMethod == null` (get-only property, e.g. `museumPieces`); otherwise
       returns `null` (original create-a-fresh-collection behaviour preserved for ordinary members).
     - `SetCollectionObjectWithCollectionMember(ref value, …)` then adds the parsed items into the existing instance
       (`AddObjectsIntoTargetCollection` → `ResolveAddMethod(Type, List<object>)` → e.g. `OverlaidDictionary.Add(SerializableDictionary<Vector2,Object>)`).
   - Before the post-loop setter call (`GetSetMemberValueDelegate(...).Invoke(o, value)`): new helper
     `IsReadOnlyPropertyMember(MemberInfo)` (`memberInfo is PropertyInfo p && p.SetMethod == null`); when true the
     setter call is skipped (the existing instance was already updated in place).
   - **Short-branch widening**: the inserted sequences grow `WriteLiteralStructMethod` past `+127 B`; Cecil keeps the
     short branch opcodes as read, so an existing `brfalse.s`/`br.s` would overflow (symptom: desktop
     `InvalidProgramException` at the first reader call). The patch widens every short branch in that method to its
     long form (`Br_S→Br`, `Brfalse_S→Brfalse`, …, `Leave_S→Leave`).
5. Idempotency is per edit (a pre-patched DLL without the new edits, e.g. hw3's `4d887053…`, gets only R2+R3 and
   converges to the same bytes as patching the pristine SDK DLL); `VerifyOutput` re-reads the written assembly and
   checks both `ResolveAddMethod` overloads + `GetExistingCollection` + `IsReadOnlyPropertyMember`, that
   `AddObjectsIntoTargetCollection` calls `ResolveAddMethod(Type, List<object>)`, that `WriteLiteralStructMethod` calls
   `ResolveAddMethod(Type)` / `GetExistingCollection` / `IsReadOnlyPropertyMember` and has no `ldstr "Add"` +
   `GetMethod` site left.

Verified on the real SDK BCL (IL-only `net9.0-libnx-Debug-arm64/System.Private.Xml.dll`, 85ba52b7…):
`patch-bcl` → **Applied, verified=True**, all 4 edits (writer IL_0247/IL_0350 62→60; R1 IL_0051, 81-instr helper;
R2 IL_0635, 42-instr helper; R3 IL_0988, 34+12-instr helpers), output 3,986,432 B SHA-256
`f35d1dc1bc1ed743838844beccf422def828c668792e3920184a51a47364ab7c`; second run `AlreadyPatched, verified=True`;
old hw3-patched `4d887053…` → Applied with only R2+R3 → identical `f35d1dc1…`.

## 4. Evidence — desktop reflection-only probe on the two real hardware saves

Probe: `xml-load\probe\` (`LoadProbe`, net9.0 target rolling forward to .NET 10.0.12) references the desktop
`Stardew Valley.dll` and calls the game's own `SaveSerializer.Deserialize<Farmer>` / `Deserialize<SaveGame>`
(`AppContext` switch `…RuntimeFeature.IsDynamicCodeSupported=false` unless `PROBE_DYNAMIC=1`). Desktop
`System.Private.Xml.dll` (10.0.12, ReadyToRun) is rewritten to IL-only (`tools\r2rstrip`), patched with the real
`patch-bcl` CLI and run from a private dotnet root (`xml-load\dotroot`, DOTNET_ROOT/DOTNET_MULTILEVEL_LOOKUP=0).

| BCL state | SaveGameInfo (Farmer) | SaveGame main |
|---|---|---|
| unpatched 10.0.12 (`run-orig-net10.log`) | FAIL `AmbiguousMatchException` `NetDescriptionElementList.Add(String)` (1,2530) / `NetDictionary'5[…].Add(String,String)` (1,1708) | not reached |
| hw3 patch (writer + R1) (`run-patched-desktop10.log`) | **OK** new 1868 ms, official 110 ms | FAIL `AmbiguousMatchException` `NetLongDictionary'2[FarmAnimal,NetRef'1[FarmAnimal]] Add(Int64,FarmAnimal)` in `WriteLiteralStructMethod` at `<GameLocation xsi:type="Farm">` (1,16874) / (1,67038) |
| + R2 (`run-patched2-desktop10.log`) | OK | new: FAIL `MissingMethodException: Cannot dynamically create an instance of type 'StardewValley.Network.OverlaidDictionary'. Reason: No parameterless constructor defined.` in `ReflectionCreateObject` ← `SetCollectionObjectWithCollectionMember` ← `WriteLiteralStructMethod` at end of Farm `<objects>` (1,413,502). official: probe content first (`Fence..ctor` → `ItemRegistry.RequireTypeDefinition("(O)")`, 89,074) |
| + R3 GetExistingCollection only (`run-patched10-desktop10.log` after probe content seeding) | OK | FAIL `ArgumentException: Property set method not found.` at `RuntimePropertyInfo.SetValue` ← `WriteLiteralStructMethod` at end of `LibraryMuseum` (get-only `museumPieces`): new (2,387,593), official (2,474,977) |
| + R3 guard `IsReadOnlyPropertyMember` (`run-patched16-desktop10.log`) | OK | **MAIN_OK** both saves: new `ms=1751 year=1 season=spring day=1 farm=0 locs=80 player=asdf`; official `ms=3579 year=1 season=spring day=27 farm=0 locs=83 player=********ker` |

Probe-only environment shims needed to get past constructor-time game-content lookups (not product changes; the
on-device game has content loaded):
- `Program.cs` seeds `Game1.buildingData/petData/objectData/bigCraftableData/weaponData/toolData/farmAnimalData/cropData/characterData/locationData/fruitTreeData/floorPathData`
  (empty, case-insensitive), calls `ItemRegistry.RegisterItemTypes()` (reflection), sets `Game1._player` to an
  uninitialized `Farmer` with `stats = new Stats()`, sets `Game1.netWorldState = new NetRoot<NetWorldState>(new NetWorldState())`
  and seeds one `netBundleData` entry + empty `_bundleData` + `_bundleDataDirty=false` (so `BundleData` does not read
  `Data/Bundles`).
- Probe copy of desktop `Stardew Valley.dll` (`probe\gamelibs\Stardew Valley.dll`, pristine backup `.orig`): void
  methods no-op'ed (`ShippingBin.initLid`, `Farm..cctor`, `Item.ResetParentSheetIndex`, `Fence.ResetHealth`,
  `Options.setToDefaults`), `AdventureGuild..ctor()` replaced by `GameLocation::.ctor()` (its field initializer loads
  a texture from `Game1.content`).
- Desktop dynamic mode (`PROBE_DYNAMIC=1`) cannot deserialize even with these shims because generated serializers call
  `MeleeWeapon.ReloadData` → `ItemRegistry` → `DataLoader.Furniture` (`Data\Furniture` content) — a probe-only limit;
  the reflection-only run is the mode our Switch build uses.
- Logs: `xml-load\run-orig-net10.log`, `run-patched*-desktop10.log` (progression), `run-patched16-desktop10.log`
  (final MAIN_OK both saves), `run-patched17-save-time.log`.

## 5. hw4 NRO (built with the fixed BCL patch)

Work dir `xml-load\hw4\` (`work` = copy of `xml-save\bringup-hw3\work`, `inputs` = copy of `bringup-hw3\inputs` with
mgruntime refreshed from `native\mgruntime\out`: `libmgruntime.a` 10,406,784 B `67fbed76…` (rebuilt since hw3),
`libSDL2.a` 9,507,956 B `a2c125e6…`, `libFAudio.a` 1,771,018 B `5ce9607c…`; `cr-out\ContentReaders.dll` `f5387c8f…` reused).

**CRLF workaround (do not repeat on hardware builds once fixed):** `scripts\stage_patch.sh` in the shared working
tree had CRLF line endings (915 CR; checkout under `core.autocrlf=true`; `stage_bake.sh`/`stage_nsp.sh` too) →
`/bin/bash: $'\r': command not found`. Without editing `scripts\*`, the staged LF copy `xml-load\hw4-lfscripts\`
(CR stripped) was mounted at `/scripts:ro` with `STARDEWMAPI_NX_REPO_ROOT=/repo`; `stage_aot.sh`/`stage_link.sh`
were already LF. **Repo-side fix needed:** renormalize `scripts/*.sh` to LF (or add `*.sh text eol=lf` to
`.gitattributes`).

1. `stage_patch.sh --clean` (explicit `--gamepatcher-dll/--patcher-dll/--nativestubs-dll` from host
   `bin\Release\net11.0`, `--monogame-dll native\monogame-compat\out\MonoGame.Framework.dll`,
   `--content-readers /workdir/cr-out/ContentReaders.dll`): `Passes overall: 11 applied, 1 skipped`;
   `Stardew Valley.dll` 5,391,360 B `a142b6ae1101691600f446341904670abfbb8afef6617ff4812281dfaa21ffb7`
   (`verified=True`); compat `MonoGame.Framework.dll` 768,000 B `b294607dceb2160f67efd86df9aed846039443696d7fad65fcf2c0a461119d83`;
   `ContentReaders.dll` `f5387c8f…`; 244 managed DLLs; 2,963 native stubs (`pinvoke_stubs.c` 454,174 B `c507a953…`).
   Log: `xml-load\hw4-stage_patch.log`.
2. `stage_aot.sh --workdir /workdir --bcl-patch --gamepatcher-dll /repo/src/…/StardewMAPI.Nx.GamePatcher.Cli.dll`:
   CLI SHA-256 `815e8b7edd5ca0f6f1e659d559aa4aaf9455a48c67f2a9a84209aecc8e62a985`; SDK original `85ba52b7…` →
   patched `f35d1dc1…` (`restored original SDK` on exit); 72 modules, **235,615 / 236,411** methods compiled (796
   skipped; hw3 235,603 → +12 = 3 new helpers + 9 related), objects 380,686,472 B, **`.text` 104,224,000 B**
   (hw3 104,222,256, +1,744), ILLink 42.4 s, AOT 263.2 s; trimmed `System.Private.Xml.dll` 1,581,056 B SHA-256
   `c1f8a9f6b5eb4b987cbd206de2edcd6fcb7e2031426c05d30cd4fd5bfd2803f2`, AOT `Compiled: 14301/14301`;
   `Stardew_Valley.log` `Compiled: 46311/46334`. Logs: `xml-load\hw4-stage_aot.log`,
   `hw4\work\build\aot\logs\bcl-patch.log`, `aot-manifest.json` (`bclPatch.status = applied`, `cliSha256 815e8b7e…`,
   `originalSha256 85ba52b7…`, `patchedSha256 f35d1dc1…`, `sdk /opt/mono-nx-sdk`). (Later `dotnet test` rebuilds of
   the host CLI in the shared tree produce a different CLI binary hash — `8c89736b…` at the time of writing, other
   agents' changes — but `patch-bcl` from it still outputs the byte-identical `f35d1dc1…`.)
3. `stage_link.sh --version 0.1.0-bringup-hw4` (`MGRUNTIME_LIB_DIR=/inputs/mgruntime`, `VULKAN_LIB_DIR=/inputs/turbo/lib`,
   `DEFAULT_ASSEMBLY=/Stardew Valley.dll`, `LAUNCHER_LOG=sdmc:/stardew/logs/launcher.log`,
   `EXTRA_SOURCES=/inputs/turbo/stubs/switch_elf_stubs.c`, plus a redundant `EXTRA_LIBS=/inputs/turbo/lib/libvulkan.a`
   — the link line also has `-lvulkan` from `VULKAN_LIB_DIR`; harmless): 0 warnings, `aotObjects 72`, `romfsFiles 75`,
   `romfsBytes 47,551,355`. Log: `xml-load\hw4-stage_link.log`.

| Artifact | Bytes | SHA-256 |
|---|---:|---|
| `xml-load\StardewMAPI-nx-vanilla-hw4.nro` (= `hw4\work\build\link\StardewMAPI-nx.nro`) | **234,920,144** | **`91cfe3dffdc8614f90b80c6d3fc74c693eb7cd502f3e947ca35eeb54539b3304`** |

(hw3 was 234,914,512 B `15aa9dd6…`; delta +5,632 B. Deploy as `sdmc:/switch/StardewMAPI-nx/StardewMAPI-nx.nro`,
delete stale copies/hbmenu cache first.)

## 6. NeXium sanity boot (hw4 NRO) — title loop only

`hw-display\boot_nro.ps1 -Nro xml-load\StardewMAPI-nx-vanilla-hw4.nro -DataRoot xml-load\nexium-data-hw4 -OutDir xml-load\nexium-boot-hw4 -Tag hw4 -WaitSeconds 70`
(patched `nexium-patched-dynarmic.exe`, isolated data root copy of `unified\nexium-data`, NRO cache deleted,
`NEXIUM_DIAG=lite`, `NEXIUM_LOG_LEVEL=debug`, `NEXIUM_CPU_BACKEND=dynarmic`, own PID killed after 70 s, no residual
process):
- `nexium-hw4.log` 1,779,056 B: `presented=300` at 07:46:18.798 → `presented=600` (+5 s) → … → `presented=2400` at
  07:46:53.798 = **60 Hz**, **0 error-ish lines** (Fatal/VK_ERROR/Assertion/null-deref/Unhandled/PANIC), no
  `ErrorLogs/` dir.
- `launcher-hw4.log` 3,562 B: `switch-saves: start` → 0 entries (fresh data root), `mg-display`/`mg-audio` init lines,
  `nvk` selected GPU; no managed exception.
- NeXium cannot drive the Load menu here, so the actual load is a hardware test (§10).

## 7. Tests

- `dotnet test tests\StardewMAPI.Nx.GamePatcher.Tests\StardewMAPI.Nx.GamePatcher.Tests.csproj -c Release --nologo --filter "FullyQualifiedName~SystemPrivateXmlBclPatchTests"`
  → **6 passed, 0 failed**. New/updated tests in `SystemPrivateXmlBclPatchTests.cs` + `Fixtures\FixtureSystemPrivateXml\BclFixture.cs`:
  - `Apply_PatchesWriterAndReader_AndVerifyReReadsOutput`: 4 changes, helper shapes (both `ResolveAddMethod` overloads,
    `GetExistingCollection` 3 params, `IsReadOnlyPropertyMember` 1 param), `WriteLiteralStructMethod` calls all three,
    no `ldstr "Add"` left, no short branches left, `Verify(output)` empty, input untouched.
  - `UnpatchedFixture_ReproducesWriterNreAndReaderAmbiguousMatch_PatchedFixtureWorks` (existing witness + still
    passes).
  - `WriteLiteralStructMethod_UnpatchedFailsOnGetOnlyAndNoDefaultCtorCollections_PatchedAddsIntoExistingInstance`:
    unpatched fixture throws `AmbiguousMatchException` (add-only property lookup on `MultiAddCollection`),
    `ArgumentException` "Property set method not found." (get-only collection property on default-ctor collection
    type) and `MissingMethodException` (get-only property of a collection type without a parameterless ctor);
    patched fixture resolves `ResolveAddMethod(Type)`, adds into the ctor-created instances for both get-only shapes,
    skips the setter for them, keeps create-fresh behaviour for a settable property, and the direct helpers
    (`IsReadOnlyPropertyMember`, `GetExistingCollection`, `ResolveAddMethod`) behave as specified.
  - `Apply_Twice_…`, `Apply_InvalidInputs_…`, `Cli_PatchBcl_…` (updated for new summary lines).
- Full suite `dotnet test tests\StardewMAPI.Nx.GamePatcher.Tests\StardewMAPI.Nx.GamePatcher.Tests.csproj -c Release --nologo`:
  **153 passed, 1 failed** — the failure is `NspContentRootRealDllTests.Apply_RealGameAssembly_PatchesBothTargets_AndIsIdempotent`
  (`Mono.Cecil.ResolutionException: Failed to resolve Microsoft.Xna.Framework.PlayerIndex` while writing metadata in
  `GamePatcher.RunAndWriteAssembly`); it is in another agent's in-progress NSP/content-root + merge area, not in
  `Bcl\*` or the CLI `patch-bcl` path. Log: `xml-load\gamepatcher-tests-full.log`.

## 8. Changed paths (this task, not committed)

- `src/StardewMAPI.Nx.GamePatcher/Bcl/SystemPrivateXmlBclPatch.cs` (R2, R3 + helpers, per-edit idempotency, branch widening, verify).
- `tests/StardewMAPI.Nx.GamePatcher.Tests/Fixtures/FixtureSystemPrivateXml/BclFixture.cs` (fixture mirrors for
  `WriteLiteralStructMethod` add-only-property lookup, collection materialization post-loop, `GetExistingCollection`/
  `IsReadOnlyPropertyMember`/`ResolveAddMethod(Type)` and witness types).
- `tests/StardewMAPI.Nx.GamePatcher.Tests/SystemPrivateXmlBclPatchTests.cs` (updated + new witness test).
- `docs/research/xml-load-crash.md` (this file) + addendum in `docs/research/xml-save-crash.md`.

No changes to `src\StardewMAPI.Nx.Cli\*`, `scripts\*`, `src\native\*` or other agents' passes. If the pipeline
needs anything: renormalize `scripts\stage_patch.sh` (and `stage_bake.sh`, `stage_nsp.sh`) to LF (§5); the CLI
`patch-bcl` command and `stage_aot.sh --bcl-patch` wiring already carry the extended patch.

## 9. Remaining uncertainty / what still needs hardware verification

- **Hardware test of hw4** (coordinator/user): boot, Load `asdf_sdfghjkl_457467913` (plain XML) → expect the game
  enters the world (no bounce to title); Load `Deepland_457105222` (imported official save) → same; then save again,
  exit to title, reload. Check `sdmc:/stardew/home/.local/share/StardewValley/ErrorLogs/` and `launcher.log`.
- The three reader fixes are runtime-independent (same reflection-reader code on device and desktop), but the
  on-device path additionally uses mono-nx AOT reflection (`PropertyInfo.SetValue`/`FieldInfo.SetValue` delegates,
  `Activator.CreateInstance(Type)` on compiled game ctors, `Type.GetMethods(20)`, `Type.GetConstructor(54,…)`).
  Those primitives are already exercised by the working hw3 `SaveGameInfo` deserialization and the earlier
  `xml-probe`; the new helpers only use the same primitives (`MemberInfo.Name`, `MethodBase.GetParameters`,
  `Type.IsAssignableFrom/IsValueType/IsArray`, `PropertyInfo.SetMethod`, `ReflectionXmlSerializationReader.GetMemberValue`),
  all compiled into the AOT image (`System.Private.Xml` 14,301/14,301).
- Not covered by the two real saves: legacy/migrator saves (`SaveMigrator_1_3/1_4/1_6` lazy `XmlSerializer`s),
  multiplayer, modded saves, `WriteEncodedStructMethod`/SOAP paths, and `SaveGame.Load` itself after deserialization
  (the probe stops at `Deserialize<SaveGame>`; the game's `loadDataToLocations`/`ApplySaveFixes` run on device only).
- Probe-only game-state shims (§4) are not representative of the real game; they exist only because the desktop
  probe has no content/graphics device.
- Working tree is mid-merge (`git status` shows `UU` entries and staged NSP/mod-content work by other agents); the
  hw4 build used the CLI binary built at that state (`815e8b7e…`) whose `patch-bcl` output is byte-identical
  (`f35d1dc1…`) to the one verified here.
- `NspContentRootRealDllTests` failure (§7) is unrelated but will keep the full suite red until its owner fixes it.

## 10. Secondary: zlib-compressed save output + where save time goes

**Reading both formats already exists in game code.** `SaveGame.TryReadSaveFile` peeks the first byte and wraps the
stream in `Ionic.Zlib.ZlibStream(stream, CompressionMode.Decompress)` when it is `0x78` ('x'), otherwise parses the
plain XML stream directly; `SaveGameInfo` is plain XML on Switch too (official save: main `78 9C` 120,045 B ↔
3,511,691 B XML; info 67,567 B plain). So:
- The earlier note that the official zlib main file "must be inflated by the launcher" (`switch-save-compat.md` §11)
  was a misdiagnosis of the pre-fix load failure: `Ionic.Zlib` is compiled into `Stardew Valley.dll`
  (`Ionic.Zlib.ZlibStream`, pure managed DotNetZip) and the reader path exists. Whether `Ionic.Zlib` decompress works
  under mono-nx AOT is **untested** (hw3 always imported inflated XML; our `switch_saves.c` inflation stays as the
  safe path and produces plain XML that the game reads without `Ionic.Zlib`).
- Auto-detect read means switching our writer to zlib does not break existing plain-XML saves, `_old` backups or the
  probe (`LoadProbe` has the same `0x78` check).

**Smallest change to write zlib like the official format** (not implemented; design only): a GamePatcher pass on
`Stardew Valley.dll`:
- `SaveGame.getSaveEnumerator`'s compiler-generated state machine (`SaveGame/<getSaveEnumerator>d__…::MoveNext`) writes
  the main save as: `XmlWriter` → `MemoryStream mstream1` → `byte[] buffer1 = mstream1.ToArray()` →
  `fstream.Write(buffer1, 0, buffer1.Length)` (then `SaveGameInfo` plain XML to `tempFarmerPath`, renames, `_old`
  backups — unchanged).
- `Ionic.Zlib.ZlibStream.CompressBuffer(byte[])` is a public static one-call zlib compressor already in
  `Stardew Valley.dll` (same assembly → `--aot=full` compiles it; the decompress sibling is already used by
  `TryReadSaveFile`). Patch: replace `fstream.Write(buffer1, 0, buffer1.Length)` with
  `buffer1 = Ionic.Zlib.ZlibStream.CompressBuffer(buffer1); fstream.Write(buffer1, 0, buffer1.Length);` (or call a
  small injected static helper `WriteZlib(Stream, byte[])`), i.e. 2 IL edits in `MoveNext` (call `CompressBuffer`,
  stloc `buffer1` before the existing `Write`), no change to `TryReadSaveFile`, `SaveGameInfo`, temp/rename logic.
- Expected result: main file 3.0–3.5 MB XML → ~100–150 KB (official: 120,045 B = 3.4%), auto-detected on read by our
  build (and by the official Switch game, which expects zlib); verify header byte `0x78`, that
  `System.IO.Compression.ZLibStream`/Python `zlib.decompress` inflates it to byte-identical XML, and that the
  desktop probe loads the compressed file through the same `0x78` branch. Keep plain-XML writing as the default
  until a hardware load+save round-trip passes.

**Where the ~20–30 s fresh save on hardware goes (assessment; not profiled on device):**
- `SaveGame.getSaveEnumerator` runs on a worker `Task` (`Game1.hooks.StartTask`, `SaveGame.Save` tight
  `MoveNext` loop), so the `yield return 2` progress steps are **not** frame waits — no 60 fps throttling cost.
- The three expensive phases, in order: (1) `SaveSerializer.Serialize(xmlWriter, saveData)` — reflection writer
  (`ReflectionXmlSerializationWriter`) over the entire `SaveGame` graph, plus `Inventory.WriteXml` → per-inventory
  `SaveSerializer.Serialize<Item>`; produces 3.0–3.5 MB of XML; (2) `fstream.Write(buffer1)` — raw 3 MB to SD via
  the FS service; (3) `SaveSerializer.Serialize(xmlWriter2, Game1.player)` — `SaveGameInfo` Farmer graph (17 KB, small
  but another full inventory pass). Renames/`_old` backups are metadata-only.
- Anchor: on desktop x64 with the **patched reflection reader** (`IsDynamicCodeSupported=false`) deserializing the
  same graphs takes 1.8–3.6 s per save (`run-patched16-desktop10.log`: new 1751 ms, official 3579 ms; the writer
  walks the same members with the same reflection primitives, so it is the same order). On Switch ARM cores that is
  likely several times slower → the reflection XML writer dominates, with the 3 MB SD write second; zlib output
  (§ above) removes ~97% of the SD bytes but not the writer time.
- To attribute precisely on device: add timestamps around (1) main `Serialize`, (2) `fstream.Write`, (3)
  `SaveGameInfo` `Serialize`, (4) renames in a diagnostic build (or log from `SaveGame.Save`/`getSaveEnumerator`
  via launcher log). A probe timing run (`run-patched17-save-time.log`) could not serialize `Farmer` members because
  the probe's `Game1._player` is an uninitialized stub (`Farmer.get_UniqueMultiplayerID` NRE) — probe-only artifact.

## 11. Reproduction quick reference

- Patch desktop BCL for the probe: `tools\r2rstrip` (R2R → IL-only) on
  `%ProgramFiles%\dotnet\shared\Microsoft.NETCore.App\10.0.12\System.Private.Xml.dll` → `patch-bcl` → copy over
  `xml-load\dotroot\shared\Microsoft.NETCore.App\10.0.12\System.Private.Xml.dll`; run `xml-load\dotroot\dotnet.exe
  exec LoadProbe.dll` from `xml-load\probe\bin\Release\net9.0` with `DOTNET_ROOT=xml-load\dotroot`,
  `DOTNET_MULTILEVEL_LOOKUP=0`, `DOTNET_ROLL_FORWARD=Major`.
- Patch the SDK BCL: `dotnet <GamePatcher.Cli.dll> patch-bcl --input <sdk>/…/net9.0-libnx-Debug-arm64/System.Private.Xml.dll --output out.dll`
  (expected `Status: Applied, verified=True`, 4 change lines, SHA-256 `f35d1dc1…` from the unpatched SDK DLL).
- Tools used (scratch): `tools\r2rstrip`, `tools\addscan`, `tools\ildump`, `tools\nopprobe`, `tools\ctorstrip`,
  `tools\memberdump`, `tools\reflprobe`, `tools\mapdump`.
