# Internal save format for the Switch port — options research, measurements, recommendation

**Status: research/design (format change now implemented on branch `work/generated-json` — see
[`save-format-implementation.md`](save-format-implementation.md) for the generated typed JSON serializer, the
`json-saves` GamePatcher pass / stage wiring, host validation on real saves and the hardware test plan; §8 below
summarizes the decision and hardware evidence). Branch `work/save-format` (from `main` @ `eb12b2f`, which already
contains the BCL reflection-cache perf patch and the opt-in `save-timing` pass). Prototype/benchmark harness:
`tools/save-format-bench/` (committed) and scratch `C:\Users\DreadLord\AppData\Local\Temp\opencode\save-perf\format-research\`.**

Question: official Switch **import** must stay as-is (console NAND official save → launcher inflates zlib → game XML
reader), and existing port saves (plain XML and zlib-XML) must keep loading; the port's **own save/load cycle** may use
any format. Which format + serializer gives the best save/load performance, disk size and effort under this port's
real constraints? Options evaluated: keep XML, generated typed XML, System.Text.Json (source-gen / direct
Utf8JsonWriter+Reader), Newtonsoft.Json, third-party libraries, custom binary, compression layers, and the save flow
around them.

---

## 1. Constraints (hard facts of this port — they filter most options)

| Constraint | Fact / evidence |
|---|---|
| Runtime | **Mono full AOT** (`mono-aot-cross`, mono-nx SDK, `libmonosgen`), **.NET 9 BCL** (`System.Private.Xml` 9.x); game `Stardew Valley.dll` 1.6.15 targets .NET 6. Host builder is .NET 11. No JIT/interpreter, `RuntimeFeature.IsDynamicCodeSupported == false`, no `Reflection.Emit`/dynamic code. |
| Types | Game types live in the prebuilt `Stardew Valley.dll` (no C# source; full IL is readable/patchable and can be generated with Cecil — same technique as `StardewMAPI.Nx.GamePatcher`/`Baking`). Mods are baked ahead of time (SMAPI no-JIT + generated `BakedMods.dll`); mods can add subclasses (items, locations, NPCs, …) and fields. |
| Trimming / AOT size | ILLink full trim; game+mods set = 81 AOT modules, AOT `.text` 121,296,128 B, ELF `.text` 132,030,608 B, `.mono_aot_method_tables` end `0x7f162c4` → **957,756 B (0.91 MiB) below the 128 MiB CALL26 limit**; trimmed NRO 265,459,488 B is just under NeXium's 256 MiB loader cap (`docs/research/mods-link-budget.md` §2). Largest modules: `Stardew Valley` 25.03 MB `.text`, CoreLib 20.45, `System.Private.Xml` 5.85, `StardewModdingAPI` 4.76, `System.Text.RegularExpressions` 4.62, `System.Linq.Expressions` 4.58, `MonoGame.Framework` 4.12, **`Newtonsoft.Json` 2.53**, `NPCMapLocations` 2.15. **Adding a new framework assembly is not free**; the base (no-mods) 72-module set is ~104 MB `.text` and has more CALL26 room but the mods build is the binding constraint. |
| Official format | Official Switch main save = **zlib (`78 9C`) over vanilla XML** + plain-XML `SaveGameInfo` (`docs/research/xml-load-crash.md` §2/§10, `zlib-saves.md`, `src/native/switch_saves.c`). Launcher inflates official saves read-only and stages plain XML on SD; `SaveGame.TryReadSaveFile` auto-detects `0x78` and inflates with in-assembly `Ionic.Zlib.ZlibStream`. |
| SD layout | All runtime data under `/switch/StardewMAPI-nx/…` (saves, logs, Content mirror, Mods). Saves folder: `<saves>/<name>_<id>/<name>_<id>` (main), `SaveGameInfo` (plain XML, read by the Load menu), `_old` backups. |
| Requirements | existing plain-XML and zlib-XML saves must still load; official import unchanged; `SaveGameInfo` plain XML for the load menu; mod-set/version changes tolerant (missing mod classes/items degrade like ErrorItem, unknown members skipped); text format preferred for SD-card debugging; user open to binary if clearly superior. |
| Current perf | Switch hardware (pre-perf-patch): load ~60 s, save 20–30 s. Desktop reflection-only with the merged BCL caches: deserialize 0.32–0.36 s / serialize 0.04–0.15 s (new-save 3.07 MB XML; official 3.51 MB XML). Hardware timings with the perf cache + `save-timing` marks are pending (`docs/research/save-load-performance.md` §6). |

---

## 2. What the save/load flow actually does today (hook points)

- **Save** (`StardewValley.SaveGame/<getSaveEnumerator>d__94::MoveNext`): `XmlWriter.Create(MemoryStream)` →
  `SaveSerializer.Serialize<SaveGame>(xmlWriter, saveData)` → `ToArray()` → optional `Ionic.Zlib.ZlibStream.CompressBuffer`
  (`compress-saves-zlib`) → `fstream.Write` → `SaveSerializer.Serialize<Farmer>(xmlWriter2, Game1.player)` to the
  `SaveGameInfo` file → `MoveFileWithOverwrite` renames (`_old` backups) → done.
- **Load** (`SaveGame.TryReadSaveFile`): `File.ReadAllBytes` → `MemoryStream` → if first byte `0x78` wrap in
  `Ionic.Zlib.ZlibStream(Decompress)` → `SaveSerializer.Deserialize<SaveGame>(stream)` (fallback tries `_old`,
  `_STARDEWVALLEYSAVETMP`); then `Game1.loadForNewGame`, `SaveGame.loadDataToFarmer`, `SaveGame.loadDataToLocations`.
- **SaveGameInfo on the load menu**: `LoadGameMenu.<FindSaveGames>g__TryReadSaveInfo` →
  `SaveSerializer.Deserialize<Farmer>` (17–68 KB XML; small).
- **`SaveSerializer` is used elsewhere inside the serialized graph**: `Inventory.ReadXml` and
  `SerializableDictionary<TKey,TValue>.ReadXml` (IXmlSerializable types call `SaveSerializer.Serialize/Deserialize<Item>` etc.
  on the current `XmlWriter`/`XmlReader`), `NetRefBase.deserialize`, `Options.LoadDefaultOptions`,
  `StartupPreferences.readSettings`, SaveMigrations lazy `XmlSerializer`s, `Vector2Serializer : XmlSerializer`.
  A format change therefore cannot be a drop-in swap of only the outer `XmlSerializer`: the whole graph (including
  those IXmlSerializable members) must be handled by the new serializer, or a translation layer is needed.
- Polymorphism: `SaveGame.serializer` / `farmerSerializer` / `locationSerializer` / `descriptionElementSerializer` are
  created with `extraTypes` (`Character`, `GameLocation`, `Item`, `Quest`, `TerrainFeature`, …) and the XML uses
  `xsi:type="Bush"`, `xsi:type="Object"`, `xsi:type="Farm"`, etc.; get-only/ctor-less collections (`OverlaidDictionary
  objects`, `LibraryMuseum.museumPieces`, `Farm.Animals`), `NetDictionary`-derived collections, `SerializableDictionary`
  wrappers, hidden/overridden members and `ShouldSerialize*`/`*Specified` patterns are all present (the 4 BCL
  correctness fixes in `SystemPrivateXmlBclPatch` exist because of these).
- Generic hook option without touching game call sites: patch the small `SaveSerializer.SerializeFast` /
  `DeserializeFast` bodies (called by every generic `Serialize<T>`/`Deserialize<T>`) or add a GamePatcher pass that
  routes `SaveGame`/`Farmer` root calls to a helper serializer; the old XML path stays for fallback.

---

## 3. Measurements (desktop host, real hardware saves, new-save 3.07 MB XML / official 3.51 MB XML)

### 3.1 Format size and compression (`tools/save-format-bench/xml_to_json.py`)

A JSON equivalent of the real saves (repeated elements → arrays, `xsi:type` → `"$type"`, text values kept as strings;
UTF-8, no whitespace) was generated and compressed with zlib (Python zlib 1.4):

| save | format | raw B | zlib-9 | zlib-6 | zlib-1 |
|---|---|---:|---:|---:|---:|
| new-save | XML | 3,066,741 | 90,158 | 99,220 | 161,146 |
| new-save | JSON equivalent | **2,134,065 (0.696×)** | **75,217 (−17 %)** | 79,850 (−20 %) | 134,614 (−16 %) |
| official-save | XML | 3,511,691 | 113,493 | 124,781 | 203,642 |
| official-save | JSON equivalent | **2,449,753 (0.698×)** | **93,945 (−17 %)** | 100,243 (−20 %) | 168,466 (−16 %) |

Takeaways: JSON is ~30 % smaller raw (no closing tags), but after zlib-9 the main save is already 90–113 KB and JSON
only saves **~17–20 % of the compressed file** (~15–20 KB). Disk size is therefore **not** a strong reason to change
format. (Typed numeric emission would shrink JSON a little more, strings dominate.)

### 3.2 Syntax floors — XML vs UTF-8 JSON without any object mapping (`tools/save-format-bench/floors`, new-save, desktop .NET 11, median of 9)

| operation (same logical token/value stream; no object construction, no reflection) | median | allocated |
|---|---:|---:|
| `XmlReader` token+value scan over 3.07 MB XML (376,926 tokens) | 34 ms | 3.42 MB |
| `Utf8JsonReader` scan over 2.13 MB JSON (297,504 tokens) | **10 ms** | **552 B** |
| `XmlWriter` emit of the same op stream (377,769 ops → XML) | 42 ms | 3.11 MB |
| `Utf8JsonWriter` (SkipValidation) emit of the same ops → JSON | **11 ms** | 6.41 MB (buffer growth) |

Reference (same probe, same machine class): full reflection-only `Deserialize<SaveGame>` with the merged BCL caches is
~176–324 ms median (new-save) / ~199–271 ms (official), `Serialize<SaveGame>` ~45–132 ms (new) / ~29–41 ms (official).

So on desktop **reflection is ~85–90 % of XML deserialize time**; the syntactically optimal typed XML reader would be
~34–60 ms, and a typed JSON reader ~10–25 ms. JSON syntax is ~3–4× faster than XML syntax, but on the real Switch
numbers the reflection elimination dominates the format choice; whether XML syntax itself is significant on Switch
(no JIT) is exactly what the `save-timing` hardware run will show.

### 3.3 Library comparison (synthetic Stardew-shaped graph: 200 locations × 30 objects + dictionaries ≈ 36k wrapper
objects, 1.46 MB JSON; desktop .NET 10; `jsonnet-bench`)

| serializer | serialize | deserialize |
|---|---:|---:|
| Newtonsoft.Json 13.0.3 (TypeNameHandling.Auto, reflection contracts) | 72.7 ms | 133.0 ms |
| System.Text.Json reflection (desktop JIT; not available on Mono AOT without source gen) | 18.4 ms | 40.1 ms |
| System.Text.Json source-gen (`JsonSerializerContext`) | **11.1 ms** | 45.6 ms |

JSON.NET is 4–6× slower than STJ source-gen on a JIT desktop; on Mono AOT its patched late-bound delegates are even
worse, and it has none of Stardew's XML semantics (needs custom converters/contract resolver for `NetField` wrappers,
get-only collections, `xsi:type` polymorphism, `ShouldSerialize*`; `TypeNameHandling` embeds assembly-qualified type
names that break when mod assemblies change).

### 3.4 AOT size cost of adding System.Text.Json (`stj-size`)

Host publish (`net9.0`, `PublishTrimmed`, `TrimMode=full`, `JsonSerializerIsReflectionEnabledByDefault=false`, one
source-gen context using `Utf8JsonWriter`/`Utf8JsonReader`/`JsonSerializer`): trimmed **`System.Text.Json.dll`
250,880 B** + `System.Text.Encodings.Web.dll` 34,304 B + `System.Memory.dll` 24,576 B + small facades ≈ **310 KB IL**.
Using the observed IL→`.text` AOT ratios of the current set (`System.Private.Xml` 1.65 MB IL → 5.85 MB `.text` = 3.5×;
`Newtonsoft.Json` ~0.7 MB → 2.53 MB = 3.6×), the STJ engine alone adds **~1.1–1.3 MB `.text`** — more than the
**0.91 MiB CALL26 headroom** of the mods build, before any generated `JsonTypeInfo` metadata (per-type metadata for
~700 game types + mod types would add further `.text`; a hand-generated `Utf8JsonWriter`/`Utf8JsonReader` path without
`JsonSerializer` metadata would still need the STJ engine). STJ is not in the game's trimmed/AOT module set today
(SMAPI uses Newtonsoft). Fitting STJ would require freeing `.text` elsewhere (e.g. dropping modules/extras) or
switching to a tiny custom JSON writer/reader.

---

## 4. Options evaluated

Legend: **Fmt** = on-disk format; **AOT** = works under mono-nx full AOT without dynamic code; **Size** = `.text`/NRO
cost; **Interop** = official/desktop/old-port save compatibility; **Effort** = implementation + validation; **Mod
tolerance** = missing/extra types/fields.

| # | Option | Fmt | Speed (est. vs current patched XML) | Size cost | Interop | Effort | Verdict |
|---|---|---|---|---|---|---|---|
| A | **Keep XML + BCL caches** (current `main`) | XML / zlib | baseline (est. 3–8× over pre-patch, pending hardware) | 0 | perfect (official/desktop/old) | done | **Baseline; keep as fallback and for official import.** |
| B | **Build-time generated typed XML reader/writer** (Cecil codegen, same XML) | XML / zlib | removes remaining reflection invokes (~54–110k SetValue, 142–163k GetValue, 107–122k ctor.Invoke, ~142k closures/`Member` allocs); desktop floor suggests ~3–6× faster than A; ×current caches | generated IL for save graph (~0.3–1.5 MB `.text`, must measure; possibly offset by trimming unused BCL reflection paths) | **perfect** (byte-identical XML; official/desktop/old saves, `_old`, SaveGameInfo unchanged) | high (generator + full save-graph mapping) | **Recommended next step** if hardware `save-timing` shows `load.xml.deserialize` still dominates. |
| C | **Generated typed JSON** (own codegen + small custom UTF-8 JSON writer/parser, no STJ) | UTF-8 JSON + zlib/LZ4 | reflection-free + ~3× faster syntax layer than B on desktop (10 ms vs 34 ms read floor; 2.13 MB vs 3.07 MB); ~17–20 % smaller compressed | codegen IL similar to B + small JSON reader/writer (~50–150 KB IL); **plus** old XML reader must stay AOT'd for old/official saves | **changed format**: old XML/zlib loads via old reader (auto-detect magic); official import → XML → convert on first save; no desktop/official re-import of port saves without an exporter; SaveGameInfo stays XML or dual | very high (B + new format + versioning + translation + migration tests) | Only worth it if XML syntax itself is a big share on Switch *and* user accepts format change. |
| D | **System.Text.Json source-gen / generated contracts** | UTF-8 JSON | fastest JSON (Utf8JsonReader/Writer; source-gen fast path) | **~1.1–1.3 MB `.text` engine** + per-type metadata IL (over 0.91 MiB CALL26 headroom unless budget shifted) | as C | very high + needs generated C#/contracts because game types are prebuilt (STJ source-gen works on source; for IL-only types you would emit `JsonTypeInfo`/converters or generate DTO source) | **Not recommended now** (size budget + no source types). Revisit only if STJ is already pulled in for another feature or headroom is freed. |
| E | **Newtonsoft.Json** (already in mods AOT set, 2.53 MB `.text`) | JSON | slower than STJ by 4–6× on desktop, worse on AOT (patched late-bound reflection delegates); semantics mismatch (needs custom converters for all Net* wrappers/get-only collections/xsi:type; `TypeNameHandling` type binding breaks on mod changes) | 0 in mods build (already paid); +2.53 MB in base/no-mods build | as C | high | **Rejected** as save engine (speed/semantics), though its `.text` is already spent for SMAPI config. |
| F | **Binary** — MemoryPack / MessagePack-CSharp / protobuf-net / Google.Protobuf / custom tag binary | binary (+ maybe zlib/LZ4) | fastest (no text parse; typed codegen); maybe 1.5–2× over B bytes-processing, more on Switch | codegen IL similar to B; libs: MessagePack source-gen/resolver needs attributes/source on types (game prebuilt); MemoryPack needs `[MemoryPackable]` source-gen on types; protobuf-net needs runtime model/IL emit; Google.Protobuf needs `.proto`/DTOs | breaks official/desktop/old-port; positional schemas break on mod add/remove; version-tolerant tag binary (MessagePack-like) still needs a new reader/writer and migration; debugging on SD is manual | very high | **Not recommended**: compressed JSON/XML is already ~75–94 KB (zlib-9), a binary save would be maybe ~40–70 KB — negligible disk win; text requirement + mod/version tolerance + zero library fit make it a poor trade. |
| G | **Third-party text libs**: StackXML, XmlSerDe, Serde.NET, SpanJson, Utf8Json, Jil, ServiceStack, YamlDotNet/Tomlyn | XML/JSON/YAML/TOML | StackXML/XmlSerDe can be fast (allocation-free span XML) but require source generators over *your C# types* (attributes `[XmlCls]`, `[XmlField]`, `[GenerateSerde]`, partial types). Game types are prebuilt with no source and mods are baked assemblies — you would need codegen over IL anyway. StackXML throws on unknown elements (no forward/backward tolerance), has no `xsi:type`/polymorphism or Stardew's custom collections; XmlSerDe is alpha; SpanJson/Utf8Json/Jil use Reflection.Emit; Serde.NET needs its attributes/schema incompatible with vanilla XML; YAML/TOML are slower/verbose. | new packages = extra `.text` (budget) | incompatible schemas unless full mapping | high | **Rejected**: none handles prebuilt types + Stardew XML semantics + budget better than our own Cecil codegen. |
| H | **Compression layer** | — | zlib-9 (Ionic in game): 90–113 KB, desktop ~77–130 ms compress for 3.07 MB (`zlib-saves.md` §4); zlib-6 via BCL `System.IO.Compression.ZLibStream`: 99–125 KB, faster; LZ4 (~K4os or native): ~2.2–2.6× of raw (JSON ~0.85–1.0 MB, XML ~1.2–1.4 MB), compress/decompress ~2–5 ms desktop class (very fast), needs dependency or P/Invoke (not in game set; `disable-lz4-compression` pass even removes LWJGL LZ4 usage); Brotli smaller but slow/CPU heavy. | zlib: already paid; LZ4: dependency `.text` | zlib `78` = official-compatible; new magic for anything else | low–medium | **Keep zlib for the main file.** Re-evaluate LZ4 only if hardware marks show compress/decompress is a large share after serializer speedups (then a tiny pure-C# LZ4 block codec with a new magic is ~20–40 KB IL, no NuGet needed). |
| I | **Flow changes** (streaming, SaveGameInfo, backups, export) | — | file read is tiny (90 KB–3 MB; hardware `load.file.read.*` marks); SaveGameInfo 17–68 KB; `_old` rename cheap (`save.rename.end`) | 0 | — | low | Keep current flow; any new format adds a magic/header auto-detect in `TryReadSaveFile` (keep XML/zlib path first). Official **export** (XML/zlib) is free if the internal format stays XML; with JSON/binary it becomes an extra writer. |

---

## 5. Recommendation (staged)

1. **Now / already merged**: keep the vanilla XML/zlib format and the BCL reflection caches + opt-in zlib writer. Run one
   diagnostic NRO with `stage_patch.sh --save-timing` (+ `--zlib-saves`) to get the real Switch split:
   `load.xml.deserialize` (reflection XML cost) vs `load.newgame` / `load.farmer` / `load.locations` / `load.done`
   (non-serialization load work) vs `save.main.xml` / `save.main.write` / `save.info.xml`. **Decision gate:** if
   `load.newgame/farmer/locations` dominate the ~60 s, no save-format change helps the load; if
   `load.xml.deserialize` still takes more than a few seconds, proceed to step 2.
2. **Recommended format work: build-time generated typed XML serializer ("sgen-style" via Cecil, same XML format).**
   Why this wins on the actual constraints:
   - It removes what the measurements show is the dominant cost — per-member reflection invokes/allocations (the
     remaining ~40 % of patched desktop XML deserialize; larger share on Mono AOT) — without changing the on-disk
     format: official import, old port saves, `_old`, `SaveGameInfo`, desktop game readability and the launcher import
     path all keep working with zero translation. Interop with official/desktop saves is a real user-visible feature
     and is free here.
   - XML syntax vs JSON syntax is only ~24 ms desktop on 3 MB (34 ms vs 10 ms read floors) — worth far less than the
     reflection elimination, while a format switch costs the interop and a second reader/writer/migration layer.
   - No new assembly: generated IL lives in a small helper assembly (or injected into `Stardew Valley.dll`), AOT'd
     with the game; it can be trimmed/limited to the save-graph types. No `System.Text.Json` (+~1.1–1.3 MB `.text`,
     over the mods CALL26 headroom) or NuGet dependency. `Newtonsoft.Json` is rejected on speed/semantics.
   - Hook: a GamePatcher pass (or helper assembly) replaces the `SaveSerializer.Serialize<T>`/`Deserialize<T>` (or
     `SerializeFast`/`DeserializeFast`) dispatch for the save graph with a generated dispatcher keyed by runtime type,
     falling back to the existing `XmlSerializer` reflection path for anything not generated (SaveMigrations, legacy
     `Options`, BmFont, unknown mod types). Generated code uses the existing `XmlReader`/`XmlWriter` (cheap:
     `XmlReader` floor 34 ms) or writes UTF-8 XML directly; the same mapping model as `XmlReflectionImporter`
     (member order, `[XmlArray]`/`[XmlElement]`/`[XmlAttribute]`/`[XmlIgnore]`, `xsi:type` dispatch over derived
     types including baked mod types, `ShouldSerialize*`, `*Specified`, `IXmlSerializable` specials
     `Vector2Serializer`, `SerializableDictionary`, `Inventory`, get-only/ctor-less and `NetDictionary` collections,
     enums/nullables/primitives).
3. **If the user later wants to go beyond XML** (after step 2, only if hardware shows XML syntax/parse is a
   significant share): generated typed **JSON** using a tiny custom UTF-8 writer/reader (no STJ to stay within the
   CALL26 budget) with a magic header and zlib compression; keep the XML reader for old saves and official import;
   `SaveGameInfo` stays plain XML (or a separate JSON info file with a matching loader patch). Gains over step 2 are
   modest (syntax layer ~3× on desktop; compressed size −17–20 %); costs are a new format, migration, no
   official/desktop write interoperability without an exporter, and more codegen surface. **Binary formats are not
   recommended** (compressed size is already ~3 % of raw; text debugging + mod/version tolerance are worth more).
4. **Compression**: keep zlib (Ionic `CompressBuffer` L9 or BCL zlib-6 if compress CPU on Switch is high — measure with
   `save.main.write.begin/end`); no LZ4 dependency now.

### User decisions that would change the plan (flag via coordinator, do not guess)

- Is **bidirectional** save interchange with the official Switch game / desktop game required, or is "official import
  once + port reads its own saves" enough? Recommendation assumes interchange is valued (keeps XML → option B).
- If maximum speed over interop is the priority and the user accepts a port-only format + loss of desktop/official
  re-import, option C (generated JSON with custom codec) is the alternative; STJ (D) only if the CALL26/NRO budget can
  be reworked.
- Is freeing `.text` elsewhere (dropping a module/mod or trimming other framework code) acceptable? If yes, STJ-based
  generated JSON becomes more attractive; if not, avoid STJ.

---

## 6. Implementation plan for the recommended typed XML serializer (milestones, risks, effort)

| Milestone | Content | Est. |
|---|---|---|
| M0 | Dump the effective XML mapping for `SaveGame`/`Farmer`/`GameLocation`/`DescriptionElement` + `extraTypes` (from `XmlReflectionImporter` or by re-implementing the attribute rules over Cecil metadata) and measure graph size (types, members, derived types, special members). Confirm the reachable type set (~700 types) and enumerate `IXmlSerializable`/custom-serializer members. | 1–2 days |
| M1 | Generator (host C#, in `GamePatcher` or a new `StardewMAPI.Nx.SaveSerialization` tool): emits typed `Write<T>(XmlWriter, object)` per type + dispatcher with `xsi:type` tables (including baked mod subclasses from `BakedMods.dll` / compiled mod assemblies) into a helper assembly (`StardewMAPI.Nx.SaveSerialization.dll`) or injected type. | 3–5 days |
| M2 | Generated reader (`Read<T>(XmlReader)`), honouring member order independence, missing/unknown elements (skip like `UnknownNode`), collections (`NetDictionary`/`OverlaidDictionary`/get-only/ctor-less), `ShouldSerialize*`/`*Specified`, hidden members; fall back to reflection reader for unsupported members/types. | 3–5 days |
| M3 | Hook: GamePatcher pass redirecting `SaveSerializer.SerializeFast`/`DeserializeFast` (or specific `Serialize<SaveGame>`/`Deserialize<SaveGame>`/`<Farmer>` calls) to the generated dispatcher; keep reflection fallback. Old plain-XML/zlib saves and official import keep working unchanged. | 1–2 days |
| M4 | Validation: byte/XML-semantic round-trip on `new-save` and `official-save` (desktop probe as in `xml-load`/`save-load-performance.md` §4), `_old`/temp fallback, `SaveGameInfo`, and a modded save (baked mod subclass, missing mod class → ErrorItem/unknown skip). | 2–3 days |
| M5 | AOT: ILLink roots for the helper assembly, `mono-aot-cross` compile, `.text`/CALL26/NRO measurement in the mods build (target: stay within the 0.91 MiB CALL26 margin — if the generated code is too large, (a) generate only hot/root types and fall back for rare ones, (b) share per-kind reader/writer routines driven by compact descriptor tables instead of one method per member, (c) trim unused BCL reflection code only if safe). | 2–4 days |
| M6 | Hardware: rebuild diagnostic NRO with `--save-timing`, compare `load.xml.deserialize`/`save.main.xml` before/after; keep `--zlib-saves` decision data. | 0.5 day + user test |

**Risks**: (1) mapping completeness vs `XmlReflectionImporter` (hidden members, inherited `ShouldSerialize`, `*Specified`,
`XmlChoiceIdentifier`, optional/nullable structs, `TimeSpan`/`DateTime`/`Guid` formatting, enums/flags, base64/hex byte
arrays, `XmlQualifiedName`, `IXmlSerializable` members that call back into `SaveSerializer`); (2) polymorphism with
baked mod types added at build time (generator must run after mod baking/compile; mods can also add fields to base
classes via IL? — verify what `Baking`/SMAPI patches actually mutate; if mods only subclass/register types, generated
tables cover them; if mods inject fields into game types via Harmony/IL, the generator must run on the final patched
game IL, like the GamePatcher flow); (3) `.text` budget for generated code (mitigations in M5); (4) ILLink metadata
(keep member names/reflection fallback intact — existing XML reflection path still needs metadata for SaveMigrations
etc.); (5) generated code must not allocate worse than the current reader (reuse buffers, avoid per-member closures).

---

## 7. Evidence / prototype files

| item | path |
|---|---|
| XML→JSON size/compression script + results | `tools/save-format-bench/xml_to_json.py` (outputs: new-save XML 3,066,741→JSON 2,134,065; zlib-9 90,158→75,217; official 3,511,691→2,449,753; zlib-9 113,493→93,945) |
| XML vs JSON syntax-floor benchmark (XmlReader/XmlWriter vs Utf8JsonReader/Utf8JsonWriter on the real new-save) | `tools/save-format-bench/floors/` (`Program.cs`, `run.log`: 34 ms / 10 ms read; 42 ms / 11 ms write) |
| Newtonsoft vs STJ synthetic benchmark log | `tools/save-format-bench/jsonnet-bench-run.log` (72.7/133.0 vs 11.1/45.6 ms) |
| Scratch (full) | `save-perf\format-research\` (`new-save.json`, `official-save.json`, `stj-size/` trimmed publish output, `jsonnet-bench/`, `floors/`) |
| Earlier perf measurements / probe | `docs/research/save-load-performance.md`, `save-perf\probe`, `save-perf\bench-*.log` |
| Budget numbers | `docs/research/mods-link-budget.md` §2 (81 modules, AOT `.text` 121,296,128 B, tables end 0x7f162c4, 957,756 B CALL26 margin, NRO 265,459,488 B) |

## 8. Decision and implementation outcome (added with `work/generated-json`)

**Hardware baseline (Switch, perf-cache build, `--save-timing`, official save ~3.5 MB XML):** load ~34 s total —
`load.file.read` 0.12 s, `load.xml.deserialize` 13.49 s, `load.newgame` 8.60 s, `load.locations` 10.25 s; save
~6.5 s — `save.main.xml` 5.13 s, `save.main.write` 0.68 s, `save.info.xml` 0.60 s, rename 0.02 s; reload
`load.xml.deserialize` 12.02 s, `newgame` 4.62 s, `locations` 9.11 s.

**Decision (user):** the port's own save format does not need bidirectional interchange with official/desktop saves;
official XML import stays; existing plain-XML and zlib-XML port saves must keep loading; mod add/remove robustness is
desirable; SMAPI-enabled builds only. Chosen: **port-only generated typed JSON container** ("SJ01" magic + zlib flag
+ payload) written/read by a build-time generated reflection-free serializer in a helper assembly
(`SaveSerialization.dll`), hooked into `SaveGame.getSaveEnumerator`/`TryReadSaveFile` by the opt-in GamePatcher pass
`json-saves` (mutually exclusive with `compress-saves-zlib`). `SaveGameInfo` stays XML. Full details, schema,
integration and risks: [`save-format-implementation.md`](save-format-implementation.md).

**Host validation on the real hardware saves** (desktop .NET 10.0.12, perf-patched reflection BCL): official save
3,554,103 B XML base → 3,449,776 B raw JSON → **105,218 B** `SJ01`+zlib (reserialized XML identical canonical tree,
order aside); new-save 3,106,389 B XML base → 3,018,694 B raw JSON → **84,584 B** `SJ01`+zlib (identical canonical
tree). Median deserialize XML 653 ms vs JSON 522 ms (360 ms incl. zlib) official; serialize 115 ms vs 64 ms; legacy
plain-XML and zlib-XML fallbacks load; unknown members/types and missing members are tolerated. Expected Switch gain
is larger than desktop because the XML path pays Mono reflection + XmlReader/Writer per member; AOT `.text` cost of
the 1.30 MB generated assembly (~3–4.5 MB est.) and the hardware timing still need to be measured.

**`Saving without compression...`:** unconditional vanilla `LogVerbose` string in `MoveNext` (1.6.15 IL_0925), not
a flag; the zlib pass compresses independent of it and the JSON pass always writes a zlib-compressed `SJ01` payload;
the log line is cosmetic.

### Sources consulted

- StackXML (source-gen, attributes, unknown elements throw): <https://github.com/ZingBallyhoo/StackXML>
- XmlSerDe (early-stage incremental source-gen XML, .NET 9): <https://github.com/lsoft/XmlSerDe>
- System.Text.Json source generation / reflection vs source-gen / AOT guidance:
  <https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/source-generation>,
  <https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/reflection-vs-source-generation>,
  <https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/source-generation-modes>
- Project docs: `xml-load-crash.md`, `zlib-saves.md`, `xmlserializer-aot.md`, `save-load-performance.md`,
  `mods-link-budget.md`, `switch-save-compat.md`, `aot-runtime-hazards.md`.
