# Save/load performance on mono-nx AOT — root cause, BCL reflection-cache patch, hardware timing pass

**Status: implemented on branch `work/save-perf` (based on `main` @ `e171867`), host-verified on the real saves
(desktop reflection-only probe, byte-identical output to the pre-patch run) and applied + verified on the real SDK
libnx `System.Private.Xml.dll` (hw4 patched state); hardware timing numbers are NOT measured yet — the opt-in
`save-timing` pass and the `--bcl-patch` flow are ready for the coordinator's next NRO build.**

No game files or keys in the repo. Scratch (not committed):
`C:\Users\DreadLord\AppData\Local\Temp\opencode\save-perf\` (`probe/`, `saves/`, `dotroot*/`, `bcl*`, `tools/`,
`*.log`).

---

## 1. Symptom and what was already known

| | desktop x64 .NET 10.0.12 reflection-only, 4-edit BCL patch (`xml-load-crash.md` §4) | Switch V2 hardware (unified NRO `947e4463…`, hardware saves load/save OK) |
|---|---|---|
| load one save | `Deserialize<SaveGame>` 0.33–0.9 s (measured here), earlier 1.75 s (new) / 3.58 s (official) | **~60 s or more** |
| save | `Serialize<SaveGame>` 0.05–0.15 s (measured here) | **~20–30 s** |

The official Switch port loads/saves almost instantly. On mono-nx full AOT (`RuntimeFeature.IsDynamicCodeSupported
== false`) `XmlSerializer` uses `ReflectionXmlSerializationReader`/`Writer`
(`docs/research/xmlserializer-aot.md` §5); the correctness bugs of that path are fixed by
`SystemPrivateXmlBclPatch` (4 edits: writer `ShouldSerialize` flags, reader `ResolveAddMethod`, `GetExistingCollection`,
`IsReadOnlyPropertyMember`).

---

## 2. Method: where the time goes (call counts on the real saves)

### 2.1 Desktop probe (reproduction)

`save-perf\probe\` (copy of the `xml-load` LoadProbe, rebuilt): loads the probe copy of the desktop
`Stardew Valley.dll` (only the probe's void no-op shims and `LocalMultiplayer.IsLocalMultiplayer` stubbed to
`false`), seeds the minimal `Game1` content tables / `netWorldState` / `_player` (probe-only), deserializes and
serializes the **real hardware saves** with `AppContext.SetSwitch("System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported",
false)`:

- new-save `sdfghjkl_457467913`: main plain XML 3,066,741 B (135,323 elements, 18,882 struct objects), `SaveGameInfo`
  16,978 B;
- official-save `Deepland_457105222`: main zlib 120,045 B → 3,511,691 B XML (155,565 elements, 21,224 struct
  objects), `SaveGameInfo` 67,567 B.

`SaveGameInfo` (Farmer) serialize needs `Game1._player` set to the deserialized Farmer and, for `<questTitle>`,
`Quest._loadedTitle=true` (the getter would otherwise call `Game1.content`); both are probe-only shims.
The serialized XML differs from the original files only in probe-runtime values (not this task), but the
**baseline and perf-patched runs produce byte-identical output** (SHA-256 prefixes below), which is the correctness
check for the patch.

Run (baseline): `DOTNET_ROOT=save-perf\xml-load-backup\dotroot` (patched 4-edit desktop BCL),
`dotnet.exe exec save-perf\probe\bin\Release\net9.0\LoadProbe.dll` (probe targets net9.0, rolls forward to 10.0.12),
`PROBE_SAVES=save-perf\saves`.

### 2.2 Call-count instrumentation (`save-perf\tools\BclCount`)

A small Cecil tool injected a `System.Xml.Serialization.PerfCounters.Hit(int)` call at the start of 62 hot methods of
the 4-edit patched desktop BCL (non-atomic `long[]` counters, read back through reflection by the probe with
`PROBE_COUNTS=1`). Counts for **one new-save** deserialize + serialize (`run-counts.log` / `run-counts-perf.log`):

| operation (new-save, 18,882 struct objects, 107,263 primitive elements) | baseline (4-edit BCL) | with perf cache edits |
|---|---:|---:|
| **writer** `GetMemberValue(o, string)` calls | 142,257 | 142,257 (served by `GetEffectiveGetInfoCached`) |
| → real `Type.GetMember(string)` metadata searches (`ReflectionXmlSerializationHelper.GetEffectiveGetInfo`/`GetMember`) | **142,257** | **2,598** (cache misses = unique `(Type, name)` pairs; 2,946 across both saves) |
| writer `ShouldSerialize{Name}` lookups: `Type.GetMethod(name, BindingFlags)` + `Invoke` | 3,876 | 3,876 (helper hits; `GetMethod` only on misses) |
| writer `PropertyInfo/FieldInfo.GetValue` (via `GetMemberValue(o, MemberInfo)`) | 142,257 | 142,257 (unchanged) |
| writer `TypeScope.GetAllMembers(StructMapping)` (`List<MemberMapping>` + `ToArray` per call) | 17,336 | 17,336 (cache hits; rebuilt once per StructMapping) |
| **reader** `WriteLiteralStructMethod` struct objects | 18,882 | 18,882 |
| → `ReflectionCreateObject` | 107,223 | 107,223 |
| → `GetDefaultConstructor` → `Type.GetConstructor(54, …)` | **107,073** | 107,073 (cache hits; `GetConstructor` only on misses) |
| → `GetExistingCollection` → `Type.GetConstructor(54, …)` | **87,786** | 87,786 (cache hits; `GetConstructor` only on misses) |
| → real `Type.GetConstructor(54, …)` calls (both sites) | **194,859** | only on cache misses (one per unique Type) |
| → post-loop `o2.GetType().GetMember(name)[0]` | **87,786** | 87,786 (helper hits; `Type.GetMember` only on misses: 2,108 first-time resolutions incl. `GetEffectiveSetInfo`) |
| → `AddObjectsIntoTargetCollection` → `ResolveAddMethod(Type, List<object>)` → `Type.GetMethods(20)` (+ `GetParameters` scan) | **89,428** | 89,428 (helper hits; `GetMethods(20)` only on cache misses = one per unique collection Type) |
| → `GetSetMemberValueDelegate` (already cached: `ContextAwareTables` + `Hashtable[name]`) | 142,174 | 142,174 (unchanged) |
| → `SetCollectionObjectWithCollectionMember` / `AddObjectsIntoTargetCollection` | 89,595 / 89,445 | unchanged |
| → `TypeScope.GetSettableMembers(StructMapping)` | 17,336 | 17,336 (cache hits) |
| XML layer: `XmlReader.ReadElementContentAsString` / `MoveToContent` / `ReadNull` | 107,263 / 202,611 / 7,242 | unchanged |

Official-save counts are ~13–17 % higher (e.g. writer `GetMemberValue(string)` 163,066; reader
`WriteLiteralStructMethod` 21,224; `GetDefaultConstructor` 121,989; `ResolveAddMethod` 102,153;
`GetExistingCollection` 100,452; `ShouldSerialize` helper hits 4,494; `H.GetEffectiveGetInfo` only 348 extra
first-time misses).

### 2.3 Root cause

Every one of the bold rows above is a **reflection metadata search repeated per member of every serialized object**:

- `ReflectionXmlSerializationWriter.WriteStructMethod` calls `GetMemberValue(object, string)` for each member of each
  object; that calls `ReflectionXmlSerializationHelper.GetEffectiveGetInfo(type, name)` →
  `ReflectionXmlSerializationHelper.GetMember(type, name, …)` → `Type.GetMember(string)` (+ base-type walk when the
  member is hidden). Nothing is cached.
- `ReflectionXmlSerializationReader.WriteLiteralStructMethod` calls `GetDefaultConstructor(type)` →
  `Type.GetConstructor(54, null, Type.EmptyTypes, null)` for every struct object **and** every materialized collection
  (107k + 88k = 195k calls), `o.GetType().GetMember(name)[0]` in the post-loop for every array-like member (87.8k),
  `AddObjectsIntoTargetCollection` → `ResolveAddMethod` → `Type.GetMethods(20)` (allocates the full public method
  array and scans it with `GetParameters()`) for every materialized collection value (89.4k), and
  `TypeScope.GetSettableMembers` rebuilds a `List<MemberMapping>` + `ToArray()` for every struct object (17.3k; the
  writer's `GetAllMembers` does the same).
- `ReflectionXmlSerializationWriter.WriteStructMethod` resolves `ShouldSerialize{Name}` with `Type.GetMethod(name, 60)`
  for every Item object (3,876 per save).

These APIs are fast on CoreCLR (a large part of the desktop 0.3–0.9 s), but on mono-nx full AOT each string-keyed
metadata search walks the Mono class metadata with locks and (for `GetMethods`) allocates and filters method arrays;
the code itself is unoptimized AOT ARM. 100–200× slower than CoreCLR per call is consistent with the observed
60 s load and 20–30 s save (the desktop probes already use the patched reader, so the slowdown is not a failure-retry
path). Note this is also why the earlier `ResolveAddMethod` fix (R1) did not speed things up: R1 replaced one
`GetMethod("Add")` (throwing) with a `GetMethods(20)` scan executed 89k times per load.

Remaining per-element work that is **not** a metadata search (and is left for next steps, see §7): 142k
`PropertyInfo/FieldInfo.GetValue` (writer), ~54k+ post-loop `PropertyInfo/FieldInfo.SetValue` via setter delegates,
107k `ConstructorInfo.Invoke(Array.Empty<object>())`, 142k `GetSetMemberValueDelegate` cache lookups and per-member
closure/`Member` allocations, and the XML reader/writer + `XmlConvert` parsing/formatting of 3–3.5 MB.

---

## 3. Implemented optimization — `SystemPrivateXmlPerfPatch` (part of `patch-bcl`)

`src/StardewMAPI.Nx.GamePatcher/Bcl/SystemPrivateXmlPerfPatch.cs` (partial class of `SystemPrivateXmlBclPatch`, called
from `Apply` after the 4 correctness edits and checked by `VerifyOutput`). It adds static `Hashtable` caches to the BCL
itself (the same pattern the BCL already uses for setter delegates in `s_setMemberValueDelegateCache`): unlocked reads,
writes under `Monitor`, empty-string sentinel for cached `null`, first-use race is harmless (duplicate computation only).
The cache keys are pure functions of `Type` (and member name) and the member maps are immutable after import, so
observable behaviour is unchanged. No dynamic code, no new assembly references.

| # | Target | Change |
|---|---|---|
| 1 | Writer `GetMemberValue(object, string)` | rewritten to call new `GetEffectiveGetInfoCached(Type, string)` (two-level `Hashtable`: Type → name → effective `MemberInfo`) instead of `ReflectionXmlSerializationHelper.GetEffectiveGetInfo` on every call |
| 2 | Writer `WriteStructMethod` (2 `ShouldSerialize` sites) | `Type.GetMethod(name, 60)` → `GetShouldSerializeMethodCached(Type, string)` (two-level `Hashtable`, `GetMethod` flags unchanged) |
| 3 | Reader `GetDefaultConstructor(Type)` | rewritten: cached `ConstructorInfo` per Type (`s_perfDefaultCtorCache`; value types still return `null` immediately); `Type.GetConstructor(54, …)` only on miss |
| 4 | Reader `GetExistingCollection(o, memberInfo, collectionType)` | the inline `collectionType.GetConstructor(54, null, Type.EmptyTypes, null)` sequence → `call GetDefaultConstructor(collectionType)` (in place, 6 instructions nop'ed, no offsets move) |
| 5 | Reader `ResolveAddMethod(Type, List<object>)` | rewritten to call new `GetSingleParamAddMethodsCached(Type)` (single `Hashtable`: Type → `MethodInfo[]` of public instance 1-parameter `Add` methods in metadata order); returns `candidates[0]` immediately when there is exactly one candidate (every Stardew `NetDictionary` type); otherwise the previous first-assignable / first-candidate / `GetMethod("Add")` logic over the cached array |
| 6 | Reader `WriteLiteralStructMethod` post-loop | `callvirt Type.GetMember(string); ldc.i4.0; ldelem.ref` (`.NET 10` shape) or `…; stloc; ldloc; ldc.i4.0; ldelem.ref` (`.NET 9` libnx shape) → `call GetMemberInfoCached(Type, string)` (two-level `Hashtable`; miss = `type.GetMember(name)[0]` so the missing-member exception behaviour is preserved) |
| 7 | `TypeScope.GetSettableMembers(StructMapping)` and `GetAllMembers(StructMapping)` | cache the `MemberMapping[]` per `StructMapping` in static `Hashtable`s (`s_perfSettableMembersCache`, `s_perfAllMembersCache`); `GetAllMembers` keeps its `BaseMapping == null → Members` fast path |

Notes:

- Per-edit idempotency: each edit is detected independently (`CallsHelper` / helper presence), so a DLL already patched
  by hw4 (`f35d1dc1…`, 4 edits) receives only the 7 perf edits, and a second run reports `AlreadyPatched, verified=True`
  with bit-identical output.
- `TryPatchWriter` and `VerifyOutput` were adjusted so the writer `ShouldSerialize` check accepts either the old
  flag-patched `GetMethod` sites or the two `GetShouldSerializeMethodCached` calls.
- The synthetic `FixtureSystemPrivateXml` test fixture has no `TypeScope`; the perf edits are therefore skipped for it
  (documented in `TryPatchPerf`), keeping the existing fixture/behaviour tests unchanged.
- All helper IL is emitted with Cecil (`EmitLock`, `EmitStoreWithSentinel`, etc.); on the desktop BCL the whole
  patched assembly was executed by the probe (see §4), and on the libnx SDK DLL the output re-reads cleanly with all
  call sites verified (`VerifyOutput`).

### 3.1 Real SDK BCL evidence (`patch-bcl` runs)

| input | result | output |
|---|---|---|
| desktop 10.0.12 `System.Private.Xml.il.dll` (IL-only) | `Applied, verified=True`, 4 + 7 changes | 3,103,232 B, SHA-256 `d79fe9c022fc7cc3c40916c36953d17009d79f99163471a3bdd5166d03f547f0`; re-apply → `AlreadyPatched, verified=True`, same SHA |
| libnx SDK `System.Private.Xml.dll` in hw4-patched state (`f35d1dc1…`, 4 edits) — `xml-load-backup\libnx-patched.dll` | `Applied, verified=True`, 7 perf changes (4 correctness edits detected as already applied) | 3,988,992 B, SHA-256 `e1c7316fa0bc7fc0e59f407965853448c6815e53a49240c121cdc686237aa31f`; re-apply → `AlreadyPatched, verified=True`, same SHA |

Command: `dotnet <worktree>\src\StardewMAPI.Nx.GamePatcher\Cli\bin\Release\net11.0\StardewMAPI.Nx.GamePatcher.Cli.dll
patch-bcl --input <in.dll> --output <out.dll>`. Patching the pristine SDK DLL inside `stage_aot.sh --bcl-patch`
produces the same result as patching from the hw4 state (same edits, same helper IL).

---

## 4. Host verification (correctness + desktop benchmark)

### 4.1 Correctness (desktop reflection-only probe, real saves)

Same probe binary, two BCLs: baseline = `xml-load-backup\dotroot` (4-edit patched desktop 10.0.12 `System.Private.Xml.dll`),
perf = `save-perf\dotroot-perf` (perf-patched `d79fe9c0…`):

| output | baseline SHA-256 prefix | perf-patched SHA-256 prefix | identical |
|---|---|---|---|
| new-save → `Serialize<SaveGame>` | `6ddf4e6c70fcd987` (3,106,389 B) | `6ddf4e6c70fcd987` (3,106,389 B) | yes |
| new-save → `Serialize<Farmer>` (`SaveGameInfo`) | `1854dd14c9ea12bf` (17,337 B) | `1854dd14c9ea12bf` (17,337 B) | yes |
| official-save → `Serialize<SaveGame>` | `63ffd218abbe8027` (3,554,103 B) | `63ffd218abbe8027` (3,554,103 B) | yes |
| official-save → `Serialize<Farmer>` | `2d235f4224bf7bd4` (68,056 B) | `2d235f4224bf7bd4` (68,056 B) | yes |

Both saves deserialize and re-serialize without exceptions on the perf-patched BCL (`run-baseline3.log`,
`run-perf3.log`). Exit marks / log line counts were also re-measured on the perf-patched BCL with the counting
instrumentation (`run-counts-perf.log`): the same 18,882/21,224 struct objects and 142,257/163,066 member gets occur,
now served by the caches with only 2,598 + 348 real `GetEffectiveGetInfo` searches (both saves in one process).

### 4.2 Desktop benchmark (ms; median of 7 alternating rounds after warm-up; `PROBE_BENCH=7`)

| save (operation) | baseline 4-edit BCL | perf-patched BCL | delta (median / min) |
|---|---|---|---|
| new-save deserialize | 361 / min 264 | 324 / min 176 | −10 % / −33 % |
| new-save serialize | 146 / min 42 | 132 / min 45 | −10 % / +7 % |
| official-save deserialize | 327 / min 308 | 271 / min 199 | −17 % / −35 % |
| official-save serialize | 52 / min 42 | 41 / min 29 | −21 % / −31 % |

Desktop numbers are noisy (GC, shared host) and **understate the Switch effect**: on CoreCLR the metadata searches
being cached are cheap (tens of ns to a few µs), while on mono-nx AOT they are the expensive part (§2.3, §5).
The desktop delta nonetheless shows the cache adds negligible overhead and removes real work.

### 4.3 GamePatcher tests

`dotnet test tests\StardewMAPI.Nx.GamePatcher.Tests -c Release`: **169 passed, 0 failed** (165 pre-existing +
`SaveTimingPassTests` 4 new; fixture assertions updated for 16 passes / `list` output). The existing 6
`SystemPrivateXmlBclPatchTests` pass unchanged (fixture path: 4 changes, idempotent, behaviour tests).

---

## 5. Expected Switch improvement (estimate — confirm with §6)

Per new-save the perf edits replace ~407k reflection metadata searches per load (87.8k reader `GetMember`, 194.9k
`GetConstructor`, 89.4k `GetMethods(20)` + scan, 34.7k member-list rebuilds) and ~181k per save (142.3k
`GetMember`, 3.9k `GetMethod` + `Invoke`, 34.7k member-list rebuilds; official save ≈ +15 %) with 1–2 plain
`Hashtable` lookups each (a few hundred thousand hashes). All remaining reflection metadata lookups collapse to the
unique `(Type[, name])` pairs (2.6–2.9k writer, ~2.1–2.3k reader for both saves) and unique collection/struct types.

- If the metadata searches dominate the reflection time (the call-count and AOT-cost evidence in §2 strongly suggests
  they do), expect the deserialize/serialize CPU to drop by roughly **3–8×** on hardware (load `load.xml.deserialize`
  from ~40–60 s toward low single-digit–~15 s; save serialization similarly), with the XML parse/serialize, remaining
  reflection invokes and the SD write setting the new floor.
- If hardware `load.xml.deserialize` is still far above ~10 s after this patch, the remaining cost is in the rows that
  were intentionally not changed (reflection `GetValue`/`SetValue`/`ctor.Invoke`, allocations, XML parse) — see §7 for
  the concrete next step (generated typed serializer).
- The zlib save writer (`--zlib-saves`) is orthogonal: it removes ~97 % of the SD bytes but adds managed deflate CPU;
  measure `save.main.write.begin/end` (includes `CompressBuffer` when that pass is on) to compare.

---

## 6. Hardware timing instrumentation — opt-in `save-timing` pass

`src/StardewMAPI.Nx.GamePatcher/Patching/Passes/SaveTimingPass.cs` (`IOptInPatchPass`, catalog id `save-timing`,
`GamePatcherApplyOptions.SaveTiming`, independent from `ZlibSaves`). It adds one static class to `Stardew Valley.dll`:

```csharp
namespace StardewMAPI.Nx.Diagnostics
{
    public static class SaveTiming
    {
        // prints: save-timing: <label> t=<ms>ms
        // t = (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency)  (monotonic ms since boot)
        public static void Mark(string label);
    }
}
```

and inserts `ldstr label; call SaveTiming.Mark(string)` at stack-empty, control-flow-safe points (branch targets
landing on an insertion point are retargeted to the mark; exception-handler boundaries are kept intact). It changes no
save format or game logic. `Mark` only uses `System.Console.WriteLine(string)` and `System.Diagnostics.Stopwatch`
(`GetTimestamp`, `Frequency` field), both already referenced by the game assembly (no new assembly reference).

### 6.1 Mark points and expected log lines

Save (`StardewValley.SaveGame/<getSaveEnumerator>d__94::MoveNext`):

| label | where | measures |
|---|---|---|
| `save.main.xml.begin` | after the resume block, before `LogVerbose("Saving without compression...")` / `XmlWriter.Create` / `SaveSerializer.Serialize<SaveGame>` | start of main save XML |
| `save.main.xml.end` | after `Stream::Close()` of the main `MemoryStream` (after `Flush`/`Close`) | main `Serialize<SaveGame>` + XmlWriter flush |
| `save.main.write.begin` | after the resume block before the `CompressBuffer` (if zlib pass applied) / `fstream.Write` sequence | start of compress+write |
| `save.main.write.end` | after `fstream.Close()` following `Stream::Write(buffer1, 0, buffer1.Length)` | compression (if enabled) + SD write |
| `save.info.xml.begin` | after the `File.Open(tempFarmerPath)` stream is stored, before `XmlWriter.Create` | start of SaveGameInfo |
| `save.info.xml.end` | after the SaveGameInfo stream `Close()` | `Serialize<Farmer>` + write |
| `save.rename.end` | after the last `LegacyShims.MoveFileWithOverwrite` | `_old` rotation + renames |

Load (`SaveGame/<getLoadEnumerator>d__101::MoveNext`, its read task `<>c__DisplayClass101_0::<getLoadEnumerator>b__1`,
`SaveGame.TryReadSaveFile`, phase methods):

| label | where |
|---|---|
| `load.begin` | `getLoadEnumerator` MoveNext, right after the `Stopwatch` local is created |
| `load.task.begin` / `load.task.end` | start / void `ret` of the `Load_ReadSave` task lambda (`TryReadSaveFileWithFallback`) |
| `load.file.read.begin` / `load.file.read.end` | before `File.ReadAllBytes` / after the `MemoryStream` is stored (inside `TryReadSaveFile`) |
| `load.xml.deserialize.begin` / `load.xml.deserialize.end` | before `SaveSerializer.Deserialize<SaveGame>` (after the zlib peek/wrap) / after its result is stored (inside `TryReadSaveFile`) |
| `load.newgame.begin` / `load.newgame.end` | entry / void `ret` of `Game1.loadForNewGame(bool)` |
| `load.farmer.begin` / `load.farmer.end` | entry / void `ret` of `SaveGame.loadDataToFarmer(Farmer)` |
| `load.locations.begin` / `load.locations.end` | entry / void `ret` of `SaveGame.loadDataToLocations(List<GameLocation>)` |
| `load.done` | after the final resume block of `getLoadEnumerator` (before its `ldc.i4.0; ret`) |
| `load.menu.info.begin` / `load.menu.info.end` | `LoadGameMenu.<FindSaveGames>g__TryReadSaveInfo|45_1` entry / after `TryReadFile<Farmer>` (SaveGameInfo parse when listing saves; skipped with a note if the shape differs) |

Expected `launcher.log` lines for one load (order of task/main lines follows real concurrency):

```text
save-timing: load.begin t=812345ms
save-timing: load.task.begin t=812360ms
save-timing: load.file.read.begin t=812360ms
save-timing: load.file.read.end t=812420ms
save-timing: load.xml.deserialize.begin t=812421ms
save-timing: load.xml.deserialize.end t=871904ms      <- XML deserialize + zlib inflate
save-timing: load.task.end t=871905ms
save-timing: load.newgame.begin t=871950ms
save-timing: load.newgame.end t=872300ms
save-timing: load.farmer.begin t=872310ms
save-timing: load.farmer.end t=872500ms
save-timing: load.locations.begin t=872520ms
save-timing: load.locations.end t=874900ms
save-timing: load.done t=876000ms
```

and for one save:

```text
save-timing: save.main.xml.begin t=900000ms
save-timing: save.main.xml.end t=918000ms
save-timing: save.main.write.begin t=918010ms
save-timing: save.main.write.end t=918400ms
save-timing: save.info.xml.begin t=918420ms
save-timing: save.info.xml.end t=918450ms
save-timing: save.rename.end t=918470ms
```

`t` is absolute monotonic milliseconds since boot, so duration = `t(later label) - t(earlier label)`; interleaved
lines from the read task, the main thread and the save task are still comparable. The passes were applied to a copy of
the real 1.6.15 game DLL (`Stardew Valley.dll`, MVID `aa1f513a-…`): `Applied, verified=True` (IlVerifier passes on all 7
methods), re-apply → `Skipped "Already patched: 'StardewMAPI.Nx.Diagnostics.SaveTiming' is already present"` with
bit-identical output, and `SaveTiming.Mark` was invoked on desktop (`save-timing: smoke.a t=72682421ms` /
`smoke.b t=72682452ms`).

### 6.2 How to enable

- `scripts/stage_patch.sh --save-timing` (adds `--save-timing` to the GamePatcher command and records
  `"saveTiming": {"mode": "enabled", "pass": "save-timing"}` in `patch.json`; default `skipped`/`null`);
  combine with `--zlib-saves` to also measure the compressed-save path.
- Or directly: `GamePatcher.Cli apply --game-dir <dir> --output-dir <out> --save-timing` (equals
  `--pass save-timing`); `list` now prints 16 passes and the `save-timing` entry documents the labels.
- Then build the diagnostic NRO/NSP as usual (`stage_aot.sh --bcl-patch` picks up the perf-patched BCL automatically);
  on device load a save and save once; read the `save-timing:` lines from the launcher stdout log (the per-run
  `sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-<YYYYMMDD-HHMMSS>.log`; `LAUNCHER_LOG` as configured by the build). Remove
  `--save-timing` for release builds.

---

## 7. Integration steps (coordinator)

1. Merge/cherry-pick `work/save-perf` (do not push). Changed paths:
   - `src/StardewMAPI.Nx.GamePatcher/Bcl/SystemPrivateXmlBclPatch.cs` (partial class, perf hook in `Apply`,
     `VerifyPerf` in `VerifyOutput`, writer `ShouldSerialize` detection tolerates the cached helper)
   - `src/StardewMAPI.Nx.GamePatcher/Bcl/SystemPrivateXmlPerfPatch.cs` (new: 7 perf cache edits)
   - `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/SaveTimingPass.cs` (new: opt-in `save-timing` pass)
   - `src/StardewMAPI.Nx.GamePatcher/GamePatchCatalog.cs`, `GamePatcher.cs` (per-pass opt-in selection),
     `Models/GamePatcherApplyOptions.cs` (`SaveTiming`), `Cli/CliApplication.cs` (`--save-timing`, help)
   - `scripts/stage_patch.sh` (`--save-timing`, `saveTiming` in `patch.json`, notes)
   - `tests/StardewMAPI.Nx.GamePatcher.Tests/SaveTimingPassTests.cs` (new),
     `CatalogAndJsonTests.cs` / `CliTests.cs` / `ZlibSavesPassTests.cs` (pass count 16, `save-timing` in catalog)
   - `docs/research/save-load-performance.md` (this file)
2. Normal AOT build: `stage_aot.sh --bcl-patch` runs `patch-bcl` on the SDK `System.Private.Xml.dll`; expect
   `Status: Applied, verified=True` with 4 correctness + 7 performance changes on a pristine/pre-hw4 DLL, or 7 changes
   on an already hw4-patched SDK DLL; `aot-manifest.json` `bclPatch.status=applied`. No ILLink/root/descriptor change
   is needed: the cache helpers are called from the patched hot methods, and all referenced BCL members
   (`Hashtable`, `Monitor`, `Type.GetMember/GetConstructor/GetMethods`, `List<MemberMapping>`, …) are already in
   the trimmed `System.Private.Xml` graph.
3. Build one diagnostic NRO/NSP with `stage_patch.sh --save-timing` (optionally `--zlib-saves`) to capture the
   phase timings in §6 on hardware; compare with a build without `--save-timing` (the pass only adds ~14
   `Console.WriteLine` calls per save and ~16 per load, negligible).
4. After the hardware numbers: if the load is still slow, the `save-timing` labels show whether the remaining time is
   in `load.xml.deserialize` (go to §8 next step) or in `load.newgame`/`load.farmer`/`load.locations` (non-XML code).

---

## 8. Remaining bottlenecks / next steps if still slow

After the cache patch the remaining `load.xml.deserialize` / save CPU is expected to be:

1. **Per-member reflection invokes that Mono AOT cannot inline**: writer `PropertyInfo.GetValue`/`FieldInfo.GetValue`
   (142k/163k per save), reader setter delegates over `PropertyInfo.SetValue`/`FieldInfo.SetValue` (~54k scalar
   members + settable collections) and `ConstructorInfo.Invoke(Array.Empty<object>())` (107k–122k). The BCL already
   caches the delegate objects; the cost is inside Mono's runtime invoke.
2. **XML parsing/writing**: 107k–123k `ReadElementContentAsString` + `XmlConvert.To*` / `XmlConvert.ToString` +
   `XmlEncodedRawTextWriter` for 3–3.5 MB.
3. **Allocations in the reflection reader**: `new Member(mapping)` per member per object (~142k), `Action`
   closures per member/object, `Member[]`/`List` temporaries, boxing of every primitive value.
4. **`GetSetMemberValueDelegate` cache lookups** (142k × `ContextAwareTables` + `Hashtable[name]`) and
   `GetExistingCollection`/`IsReadOnlyPropertyMember` per array-like member (87.8k).

If hardware `load.xml.deserialize.end - load.xml.deserialize.begin` is still > ~5–10 s, the concrete next step is a
**build-time generated typed serializer** for the save graph (the only way to remove the reflection invokes without
runtime codegen):

- Generate (in `GamePatcher`/`Baking`, host-side C# compiled into a helper assembly or IL emitted into
  `Stardew Valley.dll`) static `void Write(XmlWriter, T)` / `T Read(XmlReader)` methods with direct field/property
  access for the ~700 save types, driven by the `XmlReflectionImporter` mapping (member order, element names,
  `[XmlArray]`/`[XmlElement]`/`xsi:type` derivation, `ShouldSerialize*`, `IXmlSerializable` custom types like
  `Vector2Serializer`/`SerializableDictionary`/`Inventory.WriteXml`). Hook points without changing game code:
  replace `SaveSerializer.SerializeFast`/`DeserializeFast` (or `XmlSerializer.Serialize/Deserialize` for the
  `SaveGame`/`Farmer`/`GameLocation`/`DescriptionElement` mappings) with a dispatcher calling generated typed writers
  per runtime type; fall back to the reflection reader/writer for unmapped types/members. Validate by comparing the
  generated output byte-for-byte against the current save XML and the official save (as the probe does in §4.1).
  This is a multi-day task; the cache patch in this branch removes the metadata-lookup portion first and is a
  prerequisite (it also gives a correct reference XML).
- Smaller follow-ups (low risk, modest gain): pre-create the reader's per-`StructMapping` `Member[]`/setter delegate
  closures once instead of per object; replace `Func<object,string>` closure in `WriteElement` with a static cached
  delegate over `(XmlReader)`; cache `GetSetMemberValueDelegate` per `(Type, name)` directly in the mapping member.

---

## 9. Evidence trail (scratch, not committed)

| item | path |
|---|---|
| probe source/build | `save-perf\probe\Program.cs`, `save-perf\probe\bin\Release\net9.0\LoadProbe.dll` |
| baseline / perf logs | `save-perf\run-baseline3.log`, `run-perf3.log`, `bench-baseline.log`, `bench-perf.log` |
| call-count logs | `save-perf\run-counts.log` (4-edit BCL), `run-counts-perf.log` (perf-patched BCL), `counters.txt`/`counters-perf.txt` |
| BCL patch outputs | `save-perf\bcl-perf-desktop.dll` (`d79fe9c0…`), `bcl-perf-libnx.dll` (`e1c7316f…`), `bcl-count-base.dll` |
| BCL header tool | `save-perf\tools\BclCount`, `save-perf\tools\DllScan` (IL/callers/refs dumper) |
| decompiled BCL | `save-perf\bcl\*.decompiled.cs` (libnx), `save-perf\bcl-desktop\*` (desktop 10.0.12) |
| game DLL pass test | `save-perf\applytest\` (`game` input copy, `out` patched, `game-patch-report.json`), `tools\TimingSmoke` |
| private dotnet roots | `save-perf\xml-load-backup\dotroot` (baseline BCL), `save-perf\dotroot-perf` (perf BCL), `dotroot-perf-count` |
| saves | `save-perf\saves\` (copied from `hw3-saves`) |

Reference docs: `docs/research/xml-load-crash.md` (correctness fixes, §10 save-path assessment),
`docs/research/xmlserializer-aot.md` (§5 reflection-only mode), `docs/research/zlib-saves.md` (`--zlib-saves`),
`docs/research/switch-save-compat.md`.

---

## 10. Review of the "hybrid JSON + LZ4 + Roslyn source generator" research brief

The brief proposes: (1) import vanilla Switch saves with `XmLReader` + a Roslyn source generator `ReadFromXml` and
LZ4 decompression (`K4os.Compression.LZ4` / native `liblz4`); (2) port's own saves as UTF-8 JSON via
`System.Text.Json` source generation (`JsonSerializerContext`, `[JsonDerivedType]`, `NetField` converters,
`ArrayBufferWriter` → LZ4 → `fsdevCommitDevice("save")`) with a projected 3.5–5× speedup and 15–25 % smaller files.
Each claim was checked against this project; the brief is directionally right that hand/typed-generated serialization
beats reflection under AOT, but several facts do not match this port and the proposed stack does not fit.

### 10.1 Falsified / inaccurate brief claims

| Brief claim | What is true in this project (evidence) |
|---|---|
| "Native AOT via devkitPro, .NET 11" | **Mono full AOT** (`mono-aot-cross`, mono-nx SDK, Mono `libmonosgen`) of the **.NET 9** BCL and game assemblies (`Stardew Valley.dll` 1.6.15 targets .NET 6, BCL `System.Private.Xml` 9.x); only the host builder runs on .NET 11. `RuntimeFeature.IsDynamicCodeSupported == false` selects the reflection `XmlSerializer` path (`xmlserializer-aot.md` §5; `RuntimeFeature` is a Mono intrinsic). |
| Official Switch save is LZ4-compressed | **Official main save is zlib (RFC 1950, header `78 9C`)** + plain XML `SaveGameInfo`: measured `Deepland_457105222` = 120,045 B `78 9C` ↔ 3,511,691 B XML; `docs/research/zlib-saves.md` §1–3; `src/native/switch_saves.c:25-27,206-210,242` (`#include <zlib.h>`, `save_is_zlib_header`, "official Switch 1.6.15.13 main save file starts 78 9C"). No LZ4 anywhere in the save path. |
| Saves live in console `save:/`, written with `fsdevCommitDevice("save")` | Saves live on the SD card under `/switch/StardewMAPI-nx/...` via mono-nx file APIs (project SD data layout rule); official console save data (NAND) is imported read-only by the native launcher (`switch_saves.c`), which inflates the zlib main file and stages plain XML into the SD saves folder. `Game1`/`SaveGame` call `File.Open`/`File.ReadAllBytes`/`File.Write`; there is no `fsdevCommitDevice` call to replace. |
| "Standard `XmlSerializer` is incompatible with Native AOT (codegen + runtime reflection)" | It **works** here: reflection-only mode (`ReflectionXmlSerializationReader/Writer`, no `Reflection.Emit`, no `TempAssembly`) passed the probes and is what loads/saves real hardware saves today; the only problems are the 4 correctness bugs already patched in `SystemPrivateXmlBclPatch` and the per-member metadata-search cost fixed in §3. |
| Baseline "~500–1100 ms" and "3.5–5× speedup → 90–250 ms" | Desktop reflection-only is 0.33–0.9 s deserialize / 0.05–0.15 s serialize (this doc §4.2), Switch is ~60 s load / 20–30 s save. A 3.5–5× JSON gain would still leave a Switch load far above "instant"; the dominant cost is the ~400–500k per-member reflection metadata searches per load (§2.2) plus runtime reflection invokes, not XML syntax overhead. |
| Add `[GenerateSerde]`/`[JsonDerivedType]`/`[XmlCls]` attributes to game classes | Game types are prebuilt in `Stardew Valley.dll` (**no source**); mods are prebuilt assemblies baked by `StardewMAPI.Nx.Baking` (Cecil-based). Any source generator or attribute approach needs generated code/DTOs/converters produced by Cecil/build tooling over ~700 game save types + every baked mod subclass, and those types are trimmed (`ILLink`) with no `DynamicallyAccessedMembers` annotations. |
| Extra serializers are free | AOT image is budget-bound: 72-module AOT `.text`/CALL26 headroom is ~1.3–2.5 MiB and the NRO is close to the NeXium loader cap (`aot-delegate-sites.md:419`, `aot-runtime-hazards.md:953`, project CALL26 budget 121.5 MB used / ~2.53 MiB headroom). `System.Text.Json` is **not** in the game's trimmed/AOT module set today; adding STJ + generated type info + DTO graph is a large `.text`/size risk. |

### 10.2 Brief ideas evaluated — decision per item

| Idea | Verdict | Why |
|---|---|---|
| Binary serializers (MemoryPack/MessagePack/Protobuf) | **Rejected** (agreed with brief) | Text format required; positional schemas break on mod add/remove; breaks official save interchange. |
| Import contour: stream official save through `XmlReader` + LZ4 | **Adapted / LZ4 rejected** | Official file is zlib, not LZ4; the launcher already inflates it (`switch_saves.c`, zlib) and `SaveGame.TryReadSaveFile` auto-detects `0x78` and inflates with in-assembly `Ionic.Zlib.ZlibStream`. File size (120 KB compressed / 3.5 MB XML) is not the bottleneck; the `load.file.read.begin/end` and `load.xml.deserialize.begin/end` marks measure both on hardware. No new native lib or NuGet package needed. |
| Port-own format: UTF-8 JSON via `System.Text.Json` source generation (`JsonSerializerContext`, `[JsonDerivedType]`, `NetField` converters, `SkipValidation`) | **Not adopted in this effort** | (1) Source-gen metadata needs compile-time C# types; game types are prebuilt and mods are baked assemblies → would need a generated DTO mirror for the whole graph (or Cecil-emitted `JsonTypeInfo` + converters), a project comparable in size to a typed XML serializer but with a new schema; (2) changes the on-SD format: official Switch saves could no longer be dropped in/out unchanged, `_old` backups/desktop game readability/`switch_saves.c` import/`SaveGameInfo` and the `LoadGameMenu` `Deserialize<Farmer>` path all need translation layers (dual read/write); (3) `System.Text.Json` is not currently in the game's trimmed BCL/AOT set — new modules and `.text` growth against a ~2.5 MiB CALL26 headroom; (4) expected gain over a *typed* serializer is only the XML-vs-JSON syntax share (tag names vs braces, no closing tags); the big win over today's code is removing reflection, which a typed XML serializer achieves without changing format. |
| StackXML / XmlSerDe / Serde.NET / SpanJson etc. | **Rejected** | All require annotating/replacing every serialized type (no game source; baked mod assemblies; `NetField`/`NetDictionary`/`SerializableDictionary`/`xsi:type` polymorphism and `IXmlSerializable` types `Vector2Serializer`, `SerializableDictionary`, `Inventory.WriteXml` must be reproduced exactly); external NuGet dependencies add AOT size and unproven mono-nx AOT support; XmlSerDe is alpha. |
| Streaming LZ4 compression for port saves | **Rejected** | Current opt-in zlib writer (`Ionic.Zlib.ZlibStream.CompressBuffer`, already in `Stardew Valley.dll`) produces ~90–112 KB (≈3 % of XML); compression CPU is ~77–130 ms desktop for 3.07 MB (measured in `zlib-saves.md` §4), small next to serialization and measured separately by `save.main.write.begin/end`. LZ4 would break the `0x78` auto-detect/official interop and add a dependency for a secondary cost. |
| Generated typed `ReadFromXml` for the reflection graph (the brief's best idea) | **Adopted as the next step, adapted** | Keep the **vanilla XML format** (official interop, `_old` backups, `SaveGameInfo`, desktop compatibility, ErrorItem/mod-version tolerance unchanged) and generate typed reader/writer code for the ~700-type graph at build time via Cecil (same technique as `StardewMAPI.Nx.Baking`/`GamePatcher`), hooked through `SaveSerializer.SerializeFast/DeserializeFast` with reflection fallback. No game source needed, no new dependency, small `.text` footprint, byte-compatible output checkable against the reference XML from §4.1. Design sketch and required coverage are in §8 item 4. Implement it only if the hardware `save-timing` numbers show `load.xml.deserialize.*` still dominates after the cache patch. |
| `NetField` converter / primitive-inline idea | **Adapted** | The XML writer already serializes `NetInt`/`NetString`/`NetDictionary` via their `.Value`/`NetFields` members; any generated serializer must special-case the same members. Nothing to do for the current format. |

### 10.3 Bottom line

The brief's premise (reflection serialization is slow under AOT; typed code generation is the fix) matches our
measurements, but its specific stack (Native AOT/.NET 11, LZ4 official saves, `System.Text.Json` source-gen with
attribute annotations, `save:/`, 500–1100 ms baseline) does not fit this port. This branch therefore fixes the
reflection path in place first — seven BCL metadata-cache edits removing ~400k (load) / ~180k (save) per-member
metadata searches per operation, no format change, verified byte-identical output and applied to the real SDK BCL —
plus the opt-in `save-timing` instrumentation to measure the breakdown on hardware. If hardware numbers still show
XML (de)serialization dominating, the next step is the build-time generated typed **XML** serializer (§8/#4 above),
not a format switch.
