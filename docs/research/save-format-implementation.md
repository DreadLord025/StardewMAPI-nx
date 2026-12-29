# Internal save format implementation — generated typed JSON serializer (staged, host-validated)

**Status: generator + runtime codec implemented and validated on the real hardware saves on the desktop host (full
graph round-trip, canonical XML equality); GamePatcher `json-saves` pass, CLI flag, `stage_patch.sh` wiring and
GamePatcher tests implemented and verified on the real desktop 1.6.15 DLL; pipeline wiring (`BuildOrchestrator`
`--json-saves`, `stage_patch.sh` auto-generation, `stage_bake.sh` `bake.json.saveSerialization`, CLI/GUI options and
tests) implemented and host-validated (see section 6). AOT build (`.text` size) and hardware test NOT done yet
(coordinator builds).** Branch `work/json-saves-wiring` (stacked on `main` @ `e81ff07`; original serializer branch
`work/generated-json`). Scratch: `save-perf\json-impl\` (`mapdump/`, `gen/` generated project, `roundtrip/` harness,
logs) and `save-perf\json-wire\` (pipeline host test workdir, mod test). No game files in the repo.

## 1. What was chosen and why

User hardware results (`--save-timing`, official save 3.5 MB, perf-cache build): load ~34 s (`load.xml.deserialize`
13.5 s, `load.newgame` 8.6 s, `load.locations` 10.25 s), save ~6.5 s (`save.main.xml` 5.13 s, write 0.68 s,
`save.info.xml` 0.60 s). Decision: port-internal format may be **JSON** (no bidirectional official/desktop save
interchange needed; official XML import stays; existing plain-XML/zlib-XML saves must still load; mod add/remove
robust).

Implemented: a **build-time generated typed JSON serializer** for the whole `SaveGame` graph, compiled into a helper
assembly (`SaveSerialization.dll`) with a small hand-written UTF-8 JSON writer/reader — **no System.Text.Json**
(STJ engine adds ~1.1–1.3 MB `.text`, `src/...` design doc §3.4), **no Newtonsoft**, **no runtime reflection**
(except `Enum.Parse` for enum names), no `Reflection.Emit`.

Deliverables on branch:

| path | role |
|---|---|
| `src/StardewMAPI.Nx.SaveSerialization/SaveJsonGenerator.cs` | host generator (Cecil): scans game + mod DLLs, classifies every serialized type/member (primitives, enums, nullable, structs/classes, `NetField` wrappers → `.Value`, `NetRef<T>`, collections via `ICollection<T>`/`Add(T)`/arrays, `NetDictionary`/`SerializableDictionary`/`StatsDictionary`/`OverlaidDictionary` dictionaries, polymorphic dispatch for all concrete subclasses), emits `GeneratedSaveJson.g.cs` + project; writes `SaveSerialization.csproj` |
| `src/StardewMAPI.Nx.SaveSerialization/Runtime/JsonOut.cs`, `JsonIn.cs`, `SaveJsonCodec.cs` | embedded runtime: `JsonOut` (UTF-8 writer, `Utf8Formatter`, `ArrayBufferWriter`-free growable buffer, escaping, NaN/Inf as strings), `JsonIn` (recursive-descent reader with container state stack, skip-unknown, lenient numbers), `SaveJsonCodec` container + legacy fallback |
| `src/StardewMAPI.Nx.SaveSerialization/Cli/` | CLI `stardewmapi-nx-save-json generate --game <Stardew Valley.dll> --out <dir> [--ref-dir <managed dir>] [--mod <mod dll>...] [--tfm net9.0] [--no-compile]` (generates + `dotnet build`s `SaveSerialization.dll`) |
| `tools/save-format-bench/roundtrip/` | host round-trip/benchmark harness (not built in CI) |

- **Build ordering (1.1.2-hotfix):** `SaveJsonCodec`/`SaveSerialization.dll` generation runs after `prepare`, using `prepare/mods` from the current mod set (not stale prepared mods from an earlier workdir build). `stage_aot.sh`'s compile-failure guard classifies `StardewMAPI.*` methods correctly and treats `SaveSerialization.log` failures as fatal, so a serializer generated for a different mod set cannot ship (it would throw `ExecutionEngineException` on save in AOT-only mode).

Generated against the vanilla 1.6.15 DLL: **282 types / 7,781 members**, `SaveSerialization.dll` **1.30 MB IL**
(generated file 3.3+ MB C#, `GeneratedSaveJson.g.cs`), 0 compile errors/warnings with `TreatWarningsAsErrors`.

## 2. On-disk format

- Main save file: container `"SJ01"` (4 bytes) + flags byte (bit 0 = zlib) + payload.
  - flags=1: zlib-compressed JSON; the Switch runtime uses the native portlibs zlib bridge (`src/native/zlib_bridge.c`: `stmapi_zlib_compress` / `stmapi_zlib_decompress`), falling back to `Ionic.Zlib.ZlibStream.CompressBuffer/UncompressBuffer` (level 9, pure managed DotNetZip already in `Stardew Valley.dll`) on desktop hosts
  - flags=0: raw UTF-8 JSON (for debugging / tests)
  - JSON document: `{"$type":"StardewValley.SaveGame","player":{"$type":"StardewValley.Farmer",...}}` — every struct
    object carries `$type` = CLR full type name (polymorphic dispatch, mod-removal detection), member keys = serialized
    member names (declaration order, base-first, derived hiding wins), enums by name, nullable/primitives native,
    `NetInt`/`NetBool`/`NetString`/`NetFloat`/`NetRef<T>`/… as their `.Value` (scalars/objects), collections as JSON
    arrays (null elements preserved for `xsi:nil` slots such as `Item.attachments`), dictionaries as JSON objects
    (string keys) or `[key,value]` pair arrays (Vector2/long keys), dynamic `object` slots
    (`DescriptionElement.substitutions`) as primitives or `$type` objects (writer enumerates all generated concrete
    types; reader dispatches by `$type`).
- `SaveGameInfo` stays plain XML (load menu unchanged).
- Legacy detection (`SaveJsonCodec.Deserialize(byte[]/Stream)`): bytes starting `SJ01` → new format; anything else →
  `SaveSerializer.Deserialize<SaveGame>(MemoryStream)` (plain XML, or already-inflated old zlib save — `TryReadSaveFile`
  wraps `0x78` saves in `Ionic.Zlib.ZlibStream` before the call, and the codec reads the stream to a buffer and hands
  it to the vanilla XML reader → old plain-XML and old zlib saves both load).
- Robustness on read: unknown JSON member → recursive skip; missing member → default (collections pre-created empty,
  matching the XML reader's post-loop); unknown `$type` (mod class removed) → value skipped / returns null (collections
  drop null entries, no exception); truncated/malformed JSON → `SaveJsonFormatException`; unknown/missing dynamic types →
  null/skip.
- XML-reader parity for side-effectful Net fields: members are replaced with **fresh** containers/wrappers where the XML
  reader does (`GetExistingCollection`/`ReflectionCreateObject`): settable members, and readonly fields via
  `Unsafe.AsRef(in o.field) = fresh` (fresh `NetDictionary`/`NetString`/… have no owner `addedEvent`/`cleanSet`
  listeners, avoiding game callbacks during load); `NetDictionary`-family dictionaries are filled with one
  `Add(SerializableDictionary<K,V>)` batch (same `Set` path the XML reader uses); get-only properties are filled in
  place.

## 3. Integration (implemented in this branch; AOT build / hardware run left to the coordinator)

Public API of the generated assembly (namespace `StardewMAPI.Nx.SaveSerialization`):

```csharp
static class SaveJsonCodec {
    static byte[] Serialize(SaveGame save, bool compress = true);   // SJ01 container
    static SaveGame Deserialize(byte[] data);                       // SJ01 or legacy XML/zlib-bytes
    static SaveGame Deserialize(Stream stream);                     // reads stream, then as above
    static void Write(Stream target, SaveGame save);                // Serialize(compress:true) + target.Write
}
```

Implemented in the repo (branch `work/generated-json`):

1. **Build-time generation** — `stardewmapi-nx-save-json generate --game <workdir>/build/patch/game/managed/"Stardew
   Valley.dll" --ref-dir <same dir> --mod <baked BakedMods.dll + mod dlls...> --out <workdir>/build/save-json
   --tfm net9.0` (after mods are baked; generator scans mod assemblies for subclasses of game save types and emits
   `$type` dispatch/all concrete types). Host projects `src/StardewMAPI.Nx.SaveSerialization/` and
   `src/StardewMAPI.Nx.SaveSerialization/Cli/` are in `StardewMAPI-nx.sln` (net11.0; `dotnet build` of the solution
   builds the generator CLI too). The generated csproj pins `<AssemblyVersion>0.1.0.0</AssemblyVersion>` (matches
   `GamePatchCatalog.SaveSerializationAssemblyVersion`). Stage the produced `SaveSerialization.dll` into
   `game/managed/` (same slot as `ContentReaders.dll`) and into the AOT/Ilink inputs (`--extra-assemblies-dir` /
   `aot-inputs`).
2. **GamePatcher pass `json-saves`** — `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/JsonSavesPass.cs`,
   `GamePatchCatalog.JsonSavesId`, `GamePatcherApplyOptions.JsonSaves`, CLI `--json-saves`:
   - Save hook — `StardewValley.SaveGame/<getSaveEnumerator>d__94::MoveNext`: replaces the main-save XML block
     (`ldarg.0; ldfld <mstream1>5__8` … `new XmlWriterSettings`, `XmlWriter.Create`, `WriteStartDocument`,
     `Serialize<SaveGame>`, `WriteEndDocument`, `Flush`, `Close`, `Stream::Close`; 1.6.15 IL_092f–IL_097e, 27
     instructions) with `ldarg.0; ldfld <mstream1>5__8; ldarg.0; ldfld <saveData>5__2; call
     SaveJsonCodec::Write(Stream, SaveGame)`. The `LogVerbose("Saving without compression...")`, the following
     `mstream1.ToArray() -> buffer1`, `fstream.Write(buffer1, 0, buffer1.Length)`, `SaveGameInfo` (Farmer XML),
     renames and `_old` backups are untouched. Adds/keeps `AssemblyNameReference("SaveSerialization", 0.1.0.0)`.
   - Load hook — `SaveGame.TryReadSaveFile`: replaces `call SaveSerializer::Deserialize<SaveGame>(Stream)` (1.6.15
     IL_0092) with `call SaveJsonCodec::Deserialize(Stream)`; the byte peek, 0x78 zlib wrap, try/catch,
     `TryReadSaveFileWithFallback`, `_old`/tmp fallback and error reporting are unchanged.
   - `SaveTimingPass` updated to accept the JSON build: `save.main.xml.begin/end` now bracket the
     `SaveJsonCodec.Write` call when the `Serialize<SaveGame>` call is gone (label names kept for log/tooling
     stability; the end mark sits right after `Write`, before `mstream1.ToArray()`), and `load.xml.deserialize.*`
     accepts `SaveJsonCodec.Deserialize` as the deserialize caller. `--json-saves --save-timing` therefore works.
   - Mutual exclusion: `JsonSaves && ZlibSaves` (options or explicit pass list, or CLI `--json-saves --zlib-saves`)
     is rejected with an error in both `GamePatcher.SelectPasses` and the CLI.
   - `scripts/stage_patch.sh`: `--json-saves` (+ `--save-serialization PATH` /
     `STARDEWMAPI_NX_SAVE_SERIALIZATION`): passes `--json-saves` to the GamePatcher CLI, copies
     `SaveSerialization.dll` into `<patch>/game/managed/SaveSerialization.dll` (AOT stage compiles it), rejects
     `--json-saves --zlib-saves` and `--json-saves` without a `SaveSerialization.dll`, records
     `jsonSaves: { mode, pass, saveSerialization: { mode, source, installedSha256, installedBytes } }` + note in
     `patch.json`.
   - Tests: `tests/StardewMAPI.Nx.GamePatcher.Tests/JsonSavesPassTests.cs` (real-DLL scan/apply/IL shape/idempotency/
     mutual-exclusion/CLI; no-op when the desktop game is absent, `STARDEWMAPI_NX_GAME_DLL` override) and existing
     catalog/CLI count expectations updated. **`dotnet test tests/StardewMAPI.Nx.GamePatcher.Tests` with
     `STARDEWMAPI_NX_GAME_DLL=<desktop 1.6.15 dll>`: 173/173 passed.**
   - Verified on the real desktop assembly: applied `json-saves` + `save-timing` to the 1.6.15 DLL, output verified
     (`verified=True`), IL dumped and inspected (Write call in `MoveNext` at the old IL_092f site followed by the
     timing mark and `mstream1.ToArray()`; `TryReadSaveFile` calls `SaveJsonCodec.Deserialize(Stream)` inside the
     original try/catch), and the patched DLL loaded next to `SaveSerialization.dll` runs the full round-trip harness
     unchanged.
3. **ILLink / AOT**: helper assembly references only `Stardew Valley.dll` (types, `SaveSerializer`, `Ionic.Zlib`) and
   BCL; root it like `ContentReaders.dll` (`stage_aot.sh --extra-assemblies-dir` / `mod-extras-roots.xml` when the
   mods pipeline trims it). **AOT `.text` cost of `SaveSerialization.dll` (1.30 MB IL) is not measured yet** — rough
   extrapolation from `System.Private.Xml`/`Newtonsoft.Json` (IL→`.text` ≈ 3.5×) is 3–4.5 MB, above the current mods
   CALL26 margin (0.91 MiB); LLVM AOT / dedup work in flight is expected to free headroom, otherwise reduce generated
   code (smaller runtime, shared per-kind helpers, only hot types generated with reflection fallback). Verify no
   `RequiresDynamicCode` APIs: only `Enum.Parse`, `Unsafe.AsRef` (CoreLib), `Encoding.UTF8`, `Ionic.Zlib` are used.
4. **Hardware test plan**: build SMAPI-enabled NRO/NSP with `--json-saves --save-timing`; (a) load existing plain XML
   save and imported official save (must load via legacy fallback; save once → new main file starts `SJ01`, ~85–105 KB,
   `SaveGameInfo` still plain XML, `_old` backup plain XML); (b) fresh boot reload of the `SJ01` save; (c) compare
   `load.xml.deserialize`/`save.main.*` timings against the perf build (13.5 s / 5.13 s). Note `load.newgame` +
   `load.locations` (≈ 13–14 s on hardware) are outside the serializer — separate optimization needed for total load
   time.

## 4. Host validation (desktop .NET 10.0.12, perf-patched reflection BCL 4.7 build, real hardware saves)
Harness `tools/save-format-bench/roundtrip` (scratch run `save-perf\json-impl\roundtrip-bench.log`), XML baseline =
`SaveSerializer.Deserialize<SaveGame>` then `Serialize<SaveGame>` from the vanilla XML (reflection BCL); JSON path =
`SaveJsonCodec.Serialize` → `Deserialize` → XML reserialize.

| save | XML baseline | JSON round-trip | canonical XML equality |
|---|---|---|---|
| official-save (`Deepland_457105222`, 3,511,691 B XML) | 3,554,103 B XML | 3,449,776 B raw JSON, **105,218 B** `SJ01`+zlib; reserialized XML 3,554,103 B | **identical canonical tree** (all tags/attrs/text equal; only dictionary/list order differs — `xmllint`-style canonical compare: `tag count diffs: {}`, canonical equal True) |
| new-save (`sdfghjkl_457467913`, 3,066,741 B XML) | 3,106,389 B XML | 3,018,694 B raw JSON, **84,584 B** `SJ01`+zlib; reserialized XML 3,106,389 B | **identical canonical tree** |

Robustness checks (both saves, harness output): extra unknown JSON member → parsed; unknown `$type`
(`StardewValley.Farm` → `BakedMod.MissingLocation`) → location dropped, no exception (locs 83→82 / 80→79); missing
member (`year`) → default 0; truncated JSON → `SaveJsonFormatException`; legacy plain-XML fallback → loads both saves
(official reserialized XML differs from baseline only in dictionary/list order, same canonical tree; new-save
reserialization is byte-identical); legacy zlib-XML fallback (the original zlib-compressed official file through
`Codec.Deserialize(Stream)`, i.e. the `SaveGame.TryReadSaveFile` 0x78 wrap path) → loads. Note the round trip is
order-insensitive for dictionary/repeated-collection iteration (`identicalToBaseline=False` is ordering only); the
canonical comparison (`save-perf\json-impl\cmpxml.py`) reports `canonical equal: True` and `tag count diffs: {}` for
both saves.

Desktop benchmark (median of 5 alternating rounds after warm-up, ms; noisy shared host):

| operation | XML reflection (perf BCL) | generated JSON | JSON + zlib container |
|---|---:|---:|---:|
| official-save deserialize | 653 | 522 (min 235) | 360 |
| official-save serialize | 115 | 64 | 115 |
| new-save deserialize | 597 | 402 (min 193) | 418 |
| new-save serialize | 146 | 17 | 96 |

Interpretation: on CoreCLR the perf-cached XML reflection is already relatively cheap, so the desktop gain is modest
for deserialize (1.2–2.5×) and large for serialize (4–8×); the JSON codec's own reader is a byte-by-byte recursive
parser with per-key string allocation (can be optimized: span key matching, pooled string buffer). On Switch/AOT the
XML path additionally pays Mono runtime reflection (`PropertyInfo.GetValue/SetValue`, `FieldInfo`, `ctor.Invoke`,
`MethodInfo.Invoke`) that the generated JSON code has none of — hardware timing is needed to confirm the real gain
(expected large, since 100 % of reflection invokes and `.NET` XML reader/writer overhead are removed). Sizes:
compressed main save 105 KB (official XML zlib 113–120 KB) and 84.6 KB (new-save XML zlib 90–99 KB), i.e. ≈7–12 %
smaller; JSON raw is ~0.97× XML raw (all `$type` tags and all derived-type/obsolete fields are written).

## 5. Limitations / risks / remaining work

- **Not yet AOT-built or hardware-tested** (see §3): the `json-saves` pass, CLI flag, `stage_patch.sh` wiring and
  GamePatcher tests are implemented and verified on the desktop 1.6.15 assembly (`verified=True`, IL inspected, patched
  DLL loads and runs the round-trip harness with `SaveSerialization.dll`); what remains is ILLink/AOT roots + the
  Switch build and hardware run, and orchestrator (`BuildOrchestrator`) passthrough if the pipeline should run
  `stardewmapi-nx-save-json` + `stage_patch.sh --json-saves` automatically. The generated assembly has only been
  compiled and executed on desktop CoreCLR with the probe-patched desktop game DLL (no content/graphics;
  content-dependent callbacks were avoided by matching the XML reader's fresh-collection/fresh-wrapper semantics).
- **Ordering**: dictionary and repeated-collection iteration order after JSON round-trip differs from the original
  insert order (canonical equality holds; game semantics are order-independent for these maps, but if byte-identical
  XML export ever matters, order is not preserved).
- **AOT `.text` size** unmeasured (est. 3–4.5 MB); needs LLVM/dedup headroom or generated-code slimming.
- **Skipped/unsupported shapes** (warned at generation, not present in the real saves, but possible with mods or
  legacy saves): members of non-constructible types (`VolcanoDungeon.backLayer` → skipped), read-only scalar members
  (skipped), dynamic `object` values that are BCL types not in the generated list (written `null`), wrappers whose
  collection is nested inside a collection element, dictionary values with `null` in non-batch path (skipped).
- **`SaveGameInfo`** remains reflection XML (0.6 s hardware save; load-menu read) — can later be routed to generated
  JSON or XML.
- **Mods**: generator accepts `--mod` assemblies and emits writers/readers for their subclasses (not yet exercised
  against real baked mods); a save whose object has an unknown `$type` yields null/skip (safe) but a required non-null
  scalar slot from a newer mod class could produce a later NRE in mod code; missing members use defaults.
- **`Saving without compression...` message (hardware question)**: `SaveGame/<getSaveEnumerator>d__94::MoveNext`
  unconditionally calls `LogVerbose("Saving without compression...")` before the main-save block (1.6.15 IL_0925).
  It is a static log string in vanilla 1.6.15, not a branch: the zlib pass still compresses (its
  `CompressBuffer` insertion before `fstream.Write` is independent of the message, and the message text is
  unchanged), and the JSON pass writes the `SJ01` container whose payload is zlib-compressed by `SaveJsonCodec.Write`
  (`Ionic.Zlib.ZlibStream.CompressBuffer`, flags=1) — the message remains in the log for both passes and is
  cosmetic/misleading; message left untouched to keep the patch minimal (a build with either pass is saving
  compressed). For the zlib pass `save.main.write` (0.68 s hardware) covers compress + write; the pass had run when
  the saved main file started `78 DA` (~90–112 KB). `stage_patch.sh` rejects `--zlib-saves --json-saves` (double
  compression).
- **Next steps**: (1) run generator on the baked-mods managed dir and stage `SaveSerialization.dll`; (2) measure
  `SaveSerialization.dll` AOT `.text`/CALL26 and add ILLink/AOT roots if trimmed; (3) hardware load/save test with
  `--json-saves --save-timing` (see §3 step 4); (4) optionally wire `stardewmapi-nx-save-json` + `--json-saves` into
  `BuildOrchestrator`; (5) tune JSON reader (span key matching, pre-sized buffers, fewer string allocations) and
  optionally reader-side parallelism if needed; (6) `SaveGameInfo` JSON if its 0.6 s save/load-menu XML time matters.

## 6. Pipeline wiring (automatic generation, staging, AOT, CLI/GUI)

`stardewmapi-nx build --json-saves` (and `stage_patch.sh --json-saves` standalone) now generate and stage
`SaveSerialization.dll` automatically; a manual `--save-serialization` DLL is still accepted.

### 6.1 Generator CLI (`stardewmapi-nx-save-json`)

```
stardewmapi-nx-save-json generate --game <Stardew Valley.dll> --out <dir>
    [--mods-dir <mods root>...] [--mod <mod.dll>...] [--ref-dir <managed dir>...]
    [--tfm net9.0] [--assembly-name SaveSerialization] [--no-compile]
```

- `--mods-dir` scans every `*.dll` under a folder that contains a `manifest.json` (SMAPI mod folders; subfolder
  libraries included), deduplicated by file name. Game/reference-dir DLL copies and framework names mods bundle
  (`StardewModdingAPI.dll`, `0Harmony.dll`, `Newtonsoft.Json.dll`, `MonoCecil*`, `SMAPI.Toolkit*`, ...) are skipped, the
  game assembly is loaded first and first-loaded assembly names win (a mod-bundled `Stardew Valley.dll` cannot shadow
  the real one).
- `--ref-dir` defaults to the `--game` directory. Generated `SaveSerialization.csproj` references only managed
  assemblies from the game dir (native `api-ms-win-*` etc. are skipped: no MSB3246 warnings, 0 warnings/errors).
- After `dotnet build` the DLL is copied to `<out>/SaveSerialization.dll` (`Output <path>` / `Built <path> (<bytes>
  bytes)` lines; uses `DOTNET` env if set).

### 6.2 `scripts/stage_patch.sh --json-saves`

- `--save-serialization PATH` (or env `STARDEWMAPI_NX_SAVE_SERIALIZATION`): install that prebuilt `SaveSerialization.dll`
  (`patch.json` `jsonSaves.saveSerialization.mode = "installed"`).
- `--json-saves` without `--save-serialization`: auto-generate. `find_save_json_cli` looks at
  `STARDEWMAPI_NX_SAVE_JSON_CLI`, `<repo>/src/StardewMAPI.Nx.SaveSerialization/Cli/bin/{Release,Debug}/*/stardewmapi-nx-save-json.dll`
  (and `publish/`), `<workdir>/toolchain/save-json/`, then `PATH`; runs host-side before the GamePatcher step:

  ```
  stardewmapi-nx-save-json generate --game <prepare>/game/managed/Stardew Valley.dll       --ref-dir <prepare>/game/managed --out <workdir>/build/save-serialization --tfm net9.0       [--mods-dir <prepare>/mods]
  ```

  Log: `<workdir>/build/save-serialization/generate.log`. Failure aborts the patch stage with the generator exit code.
  The DLL is copied to `<patch>/game/managed/SaveSerialization.dll` (AOT root) and `patch.json` records
  `jsonSaves.saveSerialization = { mode: "generated", source, installedSha256, installedBytes }`.
- `--json-saves --zlib-saves` stays rejected; `--dry-run` prints the generation command
  (`dry-run: would generate SaveSerialization.dll: ...`) without running it.

### 6.3 `stardewmapi-nx build --json-saves` (`BuildOrchestrator`)

- New options: `--json-saves` (opt-in, default off), `--save-serialization <dll>` (explicit prebuilt; implies
  `--json-saves`), `--save-json-cli <path>` (generator CLI override; env `STARDEWMAPI_NX_SAVE_JSON_CLI`), env
  `STARDEWMAPI_NX_SAVE_SERIALIZATION`.
- Planning (`CreatePlan`): `SaveSerializationPlan` (`skipped` / `generated` / `explicit`) resolved next to
  ContentReaders. Inputs: game DLL = `prepare/game/managed/Stardew Valley.dll` when a prepare stage exists, else
  `<game-dir>/Stardew Valley.dll`; mods dir = `prepare/mods` when it has `manifest.json` files, else the first
  `--mods-dir`. Output `<workdir>/build/save-serialization/SaveSerialization.dll`. Patch args receive
  `--json-saves --save-serialization <dll>`. Skipped when the patch stage is skipped (`--from-stage bake` etc.).
- Execution: host-side generation runs before the stage loop (after ContentReaders generation, same pattern), logs to
  `<workdir>/logs/save-serialization.log`, aborts with the generator exit code / manifest error if it fails or does not
  produce the DLL. `build-manifest.json` has a `SaveSerialization` object (`Mode`, `Path`, `Sha256`, `Bytes`, `Command`,
  `Log`, `Error`, `GameAssembly`, `ModsDirs`, `SkipReason`); dry-run prints `save-serialization (generated): <cmd>` and
  includes the command + patch args in the JSON manifest.
- HelpText documents all three options; `--build --help` text is what the GUI capability probe parses.

### 6.4 AOT / ILLink / bake

- `stage_patch.sh` installs `SaveSerialization.dll` into `patch/game/managed/`. `stage_aot.sh --game-dir
  patch/game/managed` selects **every managed DLL in the game dir** as an AOT root unless `is_runtime_name` matches
  (BCL/runtime/native patterns); `SaveSerialization.dll` is not excluded and is never in `aot-inputs/` or
  `scripts/aot-trim/mod-extras-library.txt`, so it stays an ILLink `-a` root assembly (all members kept) and is
  AOT-compiled in full. `mod-extras-library.txt` carries a comment stating it must not be listed there.
- `stage_bake.sh` copies the game managed set (including `SaveSerialization.dll`) into `bake/patched-game/` and writes
  `bake.json.saveSerialization = { present, mode: "patched-game", path: "patched-game/SaveSerialization.dll", bytes,
  sha256, aotInput: false }` plus a note when present; `aotInputs` stays unchanged (it is a game root, not an extra).
- ILLink extra-library trim (`--extra-library-trim`) is unaffected: it only classifies `--extra-assemblies-dir` entries.

### 6.5 CLI / GUI

- CLI (`ArgumentParser`, `HelpText`, `PlanCommands`, `CliJson`): `--json-saves`, `--save-serialization`,
  `--save-json-cli`; manifest `SaveSerialization`; dry-run and build-summary output show
  `SaveSerialization: generated|explicit|skipped: <path>`.
- GUI (`Gui.Core` + WPF): `GuiSettings.JsonSaves` (persisted, default false), checkbox `Fast JSON saves` on the build
  options panel (`JsonSavesCheck`), `BuildRequest.JsonSaves` -> `--json-saves` only when
  `CliCapabilities.SupportsJsonSaves` (parsed from `build --help`; error otherwise, plus a capability notice in the
  window), `PreflightRequest.JsonSaves` -> `PreflightChecker` requires `stardewmapi-nx-save-json.dll` under
  `src/StardewMAPI.Nx.SaveSerialization/Cli/bin` when enabled (skipped otherwise).

### 6.6 Host validation evidence

- Tests: `dotnet test tests/StardewMAPI.Nx.Cli.Tests` **123 passed** (new:
  `Build_JsonSaves_AutoGeneratesSaveSerialization_AndForwardsToPatch`,
  `Build_JsonSaves_WithMods_PassesModsDirToGenerator`, `Build_ExplicitSaveSerialization_IsForwardedWithoutGeneration`,
  `Build_JsonSaves_GenerationFailure_StopsBeforeStages`,
  `Build_DryRun_WithJsonSaves_PlansGenerationAndPatchArguments`,
  `Build_WithoutJsonSaves_SkipsSaveSerializationAndPassesNoFlag`);
  `dotnet test tests/StardewMAPI.Nx.Gui.Core.Tests` **182 passed** (new: `JsonSaves_IsForwardedOnlyWhenTheCliAdvertisesIt`,
  `ParseBuildHelp_DetectsJsonSavesFlag`, SaveJson preflight gating in `BuildTools_MissingToolFails_AndSkippedForLateFromStage`);
  `dotnet build StardewMAPI-nx.sln -c Release` 0 warnings / 0 errors.
- Real pipeline up to bake on host (scratch `save-perf\json-wire\work`, copied from `mod-link\work\build\prepare`:
  desktop 1.6.15 game managed dir + `NPCMapLocations` mod, bash
  `C:\UnityProjects\DevKitPro\msys2\usr\bin\bash.exe`):
  - `stage_patch.sh --workdir ... --clean --json-saves --save-timing` exit 0: generated
    `work/build/save-serialization/SaveSerialization.dll` (282 types, 7,781 members; `Scanned 1 mod assembly(ies)`;
    1,297,920 B), `[Applied] json-saves` + `[Applied] save-timing`, installed
    `patch/game/managed/SaveSerialization.dll`, `patch.json` `jsonSaves.saveSerialization.mode = "generated"`.
  - `stage_bake.sh --workdir ... --clean --minimal-aot-inputs` exit 0: `bake/patched-game/SaveSerialization.dll`
    present, `bake/aot-inputs/` has no `SaveSerialization.dll`, `bake.json.saveSerialization` = `{present: true, mode:
    "patched-game", bytes: 1297920, sha256: 300302f3..., aotInput: false}` + note.
- Mod types: fake mod `TestJsonMod` (`CustomLocation : StardewValley.GameLocation` with `int CustomCounter; string
  CustomTag`) + NPCMapLocations -> generator 283 types / 7,808 members, `SaveSerialization.dll` 1,303,552 B; host
  round-trip (`save-perf\json-wire\modrt`): JSON contains `"$type":"TestJsonMod.CustomLocation"`, `CustomCounter`,
  `hello-mod`; `SaveJsonCodec.Deserialize` returns `TestJsonMod.CustomLocation` with `CustomCounter=42`,
  `CustomTag=hello-mod`.
- Not run on host: full `stardewmapi-nx build` (needs Docker toolchain + Switch-SMAPI build artifacts) and
  `stage_aot.sh --dry-run` (needs the mono-nx SDK directory from the toolchain image); both are covered by the
  coordinator's build. AOT `.text` size of `SaveSerialization.dll` and the load/save timing on hardware remain to be
  measured.

### 6.7 Remaining risks / next steps

- Full game AOT `.text` cost of the 1.30 MB IL `SaveSerialization.dll` still unmeasured (est. 3-4.5 MB; it is a game
  root, so LLVM/dedup and CALL26 headroom apply as for the other game roots).
- Hardware test with `--json-saves --save-timing` still pending (load existing XML -> save -> `SJ01` main file, cold
  reload; compare `load.xml.deserialize` / `save.main.xml.*` with the 12-13.5 s / 5.13 s baseline).
- `build --json-saves` generation runs on the host before `stage_patch.sh`; if the host has no .NET SDK for the
  generated project build, the generator fails with `dotnet build` output in `logs/save-serialization.log` (the same
  host requirement as ContentReaders generation). Standalone `stage_patch.sh --json-saves` auto-generation requires the
  built `stardewmapi-nx-save-json` CLI (solution build) or `--save-serialization`.
- `SaveGameInfo` stays XML; legacy XML/zlib saves load through the codec fallback; mod classes removed from a save
  yield null/skip entries.

## 7. Hardware results (JSON build `e152df40...`) and follow-up fixes (`work/json-fixes`)

### 8.1 Real Switch V2 timings (launcher log `json-hw1\launcher-20261222-002712.log`)

| phase | official XML build (before) | JSON build (`SJ01` + zlib) |
|---|---:|---:|
| file read (`load.file.read`) | 0.12 s | 0.05-0.13 s |
| deserialize (`load.xml.deserialize` = JSON+zlib codec, reload) | 12.0-13.5 s | **5.8 s** (first/cold load 7.0 s) |
| `load.newgame` (`Game1.loadForNewGame`) | 4.6-8.6 s | **3.1 s** (first load 6.7 s) |
| `load.locations` (`SaveGame.loadDataToLocations`) | 9.1-10.3 s | **4.9 s** (first load 5.8 s) |
| save main (`save.main.xml` = JSON serialize+zlib, 105 KB) | 5.13 s | **0.93 s** |
| save write (`save.main.write`) | 0.68 s (zlib+write) | 0.008 s (write only; compression is inside `SaveJsonCodec.Write`) |
| `SaveGameInfo` XML save | 0.60 s | 0.19 s |
| total load, reload | ~27 s | **~14.2 s** |
| total load, first | ~34 s | **~20.2 s** |

AOT cost of the baseline `SaveSerialization.dll` (1,297,920 B IL): 13,133 methods / 7,059,424 B `.text` (82 modules;
total `.text` 102.4 MB, CALL26 headroom ~20.8 MiB).

### 8.2 Pet name bug ("Dog" instead of the saved pet name) - root cause and fix

Symptom: the imported official `Deepland_457105222` save (XML: `<characters><NPC xsi:type="Pet"><name>Зефирик</name>`
`petType=Cat`, `whichBreed=3`) showed the pet as **"Dog"** on hardware.

Root cause (reproduced on host with the desktop DLL + perf BCL, `save-perf\json-fixes\petprobe`): the pet data IS
loaded (`pet.name.Value="Зефирик"`, `pet.petType="Cat"`, `pet.whichBreed="3"`, `homeLocationName="Farm"`), but
`Character._displayName` is a **stale cached value** ("Dog"):

- `Character.displayName => _displayName ?? (_displayName = translateName())`; `Pet.translateName() => name.Value.Trim()`.
- The parameterless `Pet()` ctor sets `Name = petType` ("Dog") and then `displayName = name.Value`, caching
  `_displayName = "Dog"`.
- `Pet.initNetFields` wires `name.fieldChangeVisibleEvent += delegate { resetCachedDisplayName(); }` on the `NetString`
  instance created by the field initializer - but **both readers replace the readonly `NetString name` field with a fresh
  instance**: `XmlSerializer` treats `NetString` (implements `IEnumerable<string>` + `Add(string)`) as a collection and
  materializes a new collection for fields with a public parameterless ctor (`GetExistingCollection` returns null), and
  the generated JSON reader creates fresh `Net*` wrappers (matching the XML reader's fresh-wrapper semantics to avoid
  owner `cleanSet` callbacks). The fresh `NetString` has no handler, so `resetCachedDisplayName()` never runs.
- `Pet.reloadData()`, `Horse.reloadData()` and `Child.reloadData()` are empty overrides (while `NPC.reloadData()` sets
  `displayName` from data) and `SaveGame.initializeCharacter` only calls `reloadData()`, so nothing clears the cache
  after load. `Pet` display name is used e.g. in `PetLovesYou` ("Dog loves you").

The bug affected the legacy XML fallback path and the JSON path identically (host: `displayName=[Dog]` for both,
`name=[Зефирик]`).

Fix (`Runtime/SaveJsonCodec.cs`, generated into `SaveSerialization.dll`): after deserialization in both paths
(`SJ01` JSON and the legacy XML fallback) call `ResetCachedDisplayNames(save)`, which walks `player`, `farmhands`,
each location's `characters` (`NetCollection<NPC>`) and `animals` (`NetLongDictionary<FarmAnimal,...>` batches) and sets
`character.displayName = null` through the public setter; the getter then recomputes the name lazily via the virtual
`translateName()` (Pet: trimmed `name.Value`). Covers pets, horses, children and farm animals; cost is negligible
(< 100 characters).

Host evidence (`tools/save-format-bench/loadbench`, real `Deepland` save):
- before fix: JSON path and legacy XML path `displayName=[Dog] _displayName=[Dog]`;
- after fix: both `pet.name=[Зефирик] petType=[Cat] breed=[3] displayName=[Зефирик] _displayName=[Зефирик]`;
  XML reserialize of the JSON round trip is byte-identical to the baseline (3,554,105 B); the old-format `werty`
  `SJ01` save (enum names) still loads (`locs=80 name=asdfg farm=Farm`).

### 8.3 JSON deserialize speed-up (`Runtime/JsonIn.cs` + generator)

Hardware `load.xml.deserialize` is 5.8 s while the host took ~0.29 s (including zlib) - ~20x gap; host counters showed
the JSON payload is 3.29 MiB with 23,371 objects, 19,516 `$type` tags, **182,967 object keys** (avg 8.4 B), 27,604
strings, 68,017 ints, 47,098 bools and 54.3 MiB of allocations for parse-only (65.8 MiB with inflate). Optimization
(port-internal JSON, format-compatible with the previous `SJ01` saves):

1. **Hashed, allocation-free key dispatch**: `JsonIn.NextKeyHash()` returns an FNV-1a 32-bit hash of the key bytes
   (keeping the key span) instead of allocating a `string` per key; generated readers `switch` on the hash and verify
   with `r.KeyIs("name"u8)` (UTF-8 literals, span compare); collisions are grouped. Same for `$type`:
   `BeginTypedObj()` returns `-1` (null) / `0` (no `$type`) / hash, verified with `r.TypeIs("Full.Name"u8)`. String-keyed
   dictionaries keep `NextKey()` (the key string is the dictionary key).
2. **Enums as numbers**: the writer emits enums as JSON integers (`w.Int64((long)value)`); the reader has a generated
   per-enum helper that reads `r.ReadInt64()` directly and still accepts legacy enum-name strings via a generated
   `switch` (with `Enum.Parse` only as a fallback for flags/combined names). No `Enum.Parse`/string allocation on new
   saves; old `SJ01` saves keep loading.
3. **Fast paths**: `SkipWs()` returns immediately when the next byte is > 0x20 (compact writer); string decode has an
   ASCII fast path (`string.Create` copy) with UTF-8 fallback; `SkipObjectBody` uses `NextKeyHash`.

Host benchmark (same harness, .NET 10.0.12 perf-patched BCL, median of 5 rounds on the Deepland save):

| operation (host) | baseline | optimized |
|---|---:|---:|
| inflate (105 KB -> 3.45 MB) | 19 ms | 8-10 ms |
| JSON parse only (`JsonIn` + generated `Read`) | 263 ms | **131-148 ms** |
| full `Deserialize` (inflate + parse + fixup) | 287 ms | **102-127 ms** |
| JSON serialize (`compress:false` / with zlib) | 38 / 90 ms | **22-26 / 65-73 ms** |
| allocations parse-only / full | 54.3 / 65.8 MiB | **45.6 / 57.1 MiB** |
| container size (official save) | 105,218 B | 105,031 B (raw 3,448,730 B) |

Generated `SaveSerialization.dll` grows 1,297,920 -> 1,549,312 B IL (per-enum helpers and `u8` comparisons; AOT
`.text` delta must be measured on the next build, ~+0.3-0.6 MB estimate). Host-only numbers; expected Switch gain from
the same changes is larger than the 2-2.5x host speedup because Mono/Boehm pays more per short-lived string allocation
and the removed 222k key/type strings and `Enum.Parse` reflection are pure GC/CPU relief. Remaining host allocations
are dominated by the game object graph itself (Net* wrappers, collections and dictionary batches).

### 8.4 `load.newgame` (3.1 s) and `load.locations` (4.9 s) - outside the serializer

Both phases are pure game code (`Game1.loadForNewGame(true)` and `SaveGame.loadDataToLocations(List<GameLocation>)`).
From the decompiled 1.6.15 code:
- `loadDataToLocations`: builds a second location graph (`gameLocation.TransferDataFromSavedLocation`, `animals.MoveFrom`,
  `buildings.Set`, `characters.Set`, `furniture.Set`, `largeTerrainFeatures.Set`, `netObjects.Set`, `terrainFeatures.Set`),
  then `AddDefaultBuildings` / `building.load()`, then per-object `initializeLightSource` and `reloadSprite()` (content
  loads for every object/terrain feature) and finally a `Utility.ForEachLocation` pass calling `initializeCharacter`
  (`reloadData`) + `reloadSprite()` for every character.
- `loadForNewGame(true)`: `new Farm(...)`, `AddLocations()` (constructs all `GameLocation`s and loads their maps/tilesheets
  through the content manager), `AddDefaultBuildings` for each location, `farm.onNewGame()`,
  `WarpPathfindingCache.PopulateCache()`, `player.ConvertClothingOverrideToClothesItems()`, `RefreshQuestOfTheDay()`,
  `setGraphicsForSeason(onLoad: true)`, `updateCellarAssignments()`.
Without content/graphics these methods cannot run on the host, so this pass adds finer `save-timing` marks (GamePatcher
`save-timing`, applied and verified on the desktop 1.6.15 DLL) to split the next hardware run:
`load.newgame.addlocations.begin/end`, `load.newgame.pathcache.begin/end`, `load.newgame.season_graphics.begin/end`,
`load.locations.migrate.begin/end`, `load.locations.characters.begin/end` (existing `load.newgame.*` /
`load.locations.*` begin/end stay). Also note the first load is slower than reload (newgame 6.7 vs 3.1 s, locations 5.8
vs 4.9 s, deserialize 7.0 vs 5.8 s) - cold SD/RomFS reads, cold content/caches and heap growth; deduplicating content
loads / warming caches or reducing per-object `reloadSprite()` work are the follow-up candidates once the sub-phase
marks show the split.

### 8.5 Rebuild notes for the coordinator

- Regenerate `SaveSerialization.dll` with this branch's `stardewmapi-nx-save-json` (hash changes: hashed keys/`$type`,
  numeric enums, ASCII string fast path, display-name fixup). Host-saved `SJ01` files from the previous build still load
  (legacy enum-name strings supported).
- Rebuild `GamePatcher.Cli` for the new `save-timing` sub-phase marks (optional, diagnostic).
- AOT/build NRO/NSP as usual; measure `.text` delta of `SaveSerialization.dll` and the new `save-timing:` lines on
  hardware.