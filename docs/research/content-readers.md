# Baked XNB content type readers (`ContentReaders.dll`) for MonoGame 3.8.6.1 on AOT

**Status: DONE (2026-12-20).** New generator library + CLI `src/StardewMAPI.Nx.ContentReaders/` (+ nested
`Cli/`), xUnit tests `tests/StardewMAPI.Nx.ContentReaders.Tests/` (64 passing), new GamePatcher pass
`register-baked-content-readers` (`src/StardewMAPI.Nx.GamePatcher/`, real-game apply verified;
GamePatcher tests 104 passing), and this report. On the user's PC content (3,550 XNB, 6,584 reader-table
entries, **333 distinct reader strings / 332 distinct type names / 21 reader definitions**), the generator
mapped **all 333 reader strings**: **323 registered** by generated `AddTypeCreator` calls (317 MonoGame generic
closed readers, 4 baked replacements for MonoGame internal readers, 2 direct `xTile`/`BmFont` readers) and
**10 already pre-registered** by MonoGame 3.8.6.1's own static constructor; **0 unmapped**. The emitted
`ContentReaders.dll` compiled to **173,568 B**, SHA-256
`b8fcf29d59e59602b14776beb5fb6968d916c90deadac6ca7b1391f86f4a8210` (net8.0 Release, 0 warnings/errors,
byte-identical across two output directories). A desktop probe loading the compat MonoGame DLL confirmed
**333/333** exact keys found in `typeCreators`, `Register()` adds **+323** creators (75 built-in → 398,
idempotent), every creator instantiates, and **10 real XNBs load** through the generated readers (including
`Data/Weapons.xnb`, the file that hit the AOT trampoline wall in `vanilla-nro-bringup-v3.md`). No game files
were added to the repository, no `.sln`/READMEs were touched, and no commit/push was made. The on-device
AOT/link/NeXium end-to-end boot was **not** run in this task (exact steps + expectations in §7).

---

## Addendum (2026-12-20): DXT3 font atlases, `BakedDxt`, and end-to-end boot

**Status: end-to-end boot works** (`docs/research/vanilla-nro-bringup-v5.md`). The first on-device boot
with the initial `ContentReaders.dll` (`b8fcf29d…`, 173,568 B) passed `Data/Weapons.xnb` (the v3 trampoline
wall) through the `AddTypeCreator` fast path and then failed on a SpriteFont atlas:

```text
System.NotSupportedException: BakedTexture2DReader supports only SurfaceFormat.Color (the format used by
Stardew Valley content); the XNB requests Dxt3.
```

The XNB scan only counts **primary** Texture2D payloads (1,019 files, all Color); a SpriteFont XNB embeds
its atlas as a nested Texture2D object. A probe of `Content/Fonts/*.xnb` showed **23 SpriteFont XNBs embed
`Dxt3`** (`SmallFont*`, `SpriteFont1*`, `tinyFont`; the four shared-resource `Chinese/Japanese/Korean/Russian.xnb`
start with a null texture index).

Changes:

* `BakedTexture2DReader` accepts `SurfaceFormat.Color`, `Dxt1`, `Dxt3`, `Dxt5` (other formats throw a clear
  `NotSupportedException`); DXT levels are decoded to `Color` (RGBA8) by a generated `BakedDxt` helper
  (`DecompressDxt1/3/5` + `ConvertRgb565ToRgb888`, mirroring MonoGame's internal `DxtUtil`, Ms-PL). The
  Switch Vulkan backend exposes no BC texture compression, so fonts are always decoded.
* Generator warning now only lists formats outside Color/Dxt1/Dxt3/Dxt5.
* Test `Generate_TextureFormats_ColorAndDxtAreSupported_OthersWarn` (replaces the old Color-only test);
  `ContentReaders.Tests` still 64 passing.
* Parity: `BakedDxt.DecompressDxt1/3/5` vs MonoGame compat DLL's internal `DxtUtil` on random data
  (sizes 4x4, 13x7, 256x260, 512x272, 1024x1108, 2048x2236; 3 trials each; 54 comparisons) — all
  byte-identical.
* Regenerated `ContentReaders.dll`: **176,640 B, SHA-256
  `f5387c8f0810dea3ddad6168c7fe6a37c81fc912416d4e79f8ca2f599ba62022`** (0 warnings/0 errors; 333 reader
  strings, 323 registered, 10 pre-registered, 0 unmapped). `scripts/stage_patch.sh --content-readers PATH`
  wires it into GamePatcher + `<patch>/game/managed/`.
* E2E: `stage_aot.sh` (15 roots, 72 modules, 235,556/236,352 methods, `ntrampolines=65536`) -> `stage_link.sh`
  -> NRO 229,931,816 B SHA-256 `f4effed3…c07d5` -> NeXium 0.1.0 (patched heap 1632+1632 MB and stock
  1024+512 MB): no trampoline abort, fonts + all content load, steady 60 Hz present loop for 4+ minutes,
  0 errors, no `ErrorLogs/`.
* Note: ILLink rewrites the MVID of the trimmed `ContentReaders.dll` (raw `09f01ee2-9918-4f48-bbe7-b9372e1c7741`
  -> trimmed `eb96a648-f2a3-4b95-8292-9dee415bef4a`); AOT and RomFS are produced from the same trimmed file.
  When booting in NeXium, delete the stale `<homebrew_dir>/<name>.nro` copy first (otherwise `romfsInit`
  serves the previous run's trimmed DLLs and Mono aborts with `doesn't match assembly`).

---

## 1. How MonoGame's `ContentTypeReaderManager` lookup works (source evidence)

Source: `native/monogame-compat/.cache/src/MonoGame-3.8.6.1/MonoGame.Framework/Content/ContentTypeReaderManager.cs`
(tag `v3.8.6.1`, identical design in 3.8.0.1641):

| What | Evidence |
|---|---|
| `typeCreators` is a plain `Dictionary<string, Func<ContentTypeReader>>` | `:282` |
| `AddTypeCreator(typeString, createFunction)` stores **`typeString` verbatim** as the key and ignores the call if the key already exists — no trimming, no `PrepareType`, no assembly normalization | `:292-296` |
| Per XNB reader table entry, `LoadAssetReaders` reads the **original XNB string** and does an exact `typeCreators.TryGetValue(originalReaderTypeString, out readerFunc)`; on hit it calls `readerFunc()` directly (no `Type.GetType`, no reflection ctor) | `:138-163` (`TryGetValue` at `:159`, `readerFunc()` at `:161`) |
| On a miss it takes `PrepareType` → `Type.GetType` → `GetDefaultConstructor().Invoke(null)` (the AOT/reflection path that consumed 4,096 specific trampolines in bring-up v3) | `:164-221` (`:169`, `:176`, `:193`) |
| `PrepareType` strips `Version=/Culture=/PublicKeyToken=`, rewrites XNA assemblies to `MonoGame.Framework` and `mscorlib` ↔ `System.Private.CoreLib` | `:253-279` |
| The static constructor pre-registers **75** keys: 46 bare non-generic reader FullNames, 4 assembly-qualified keys (`EffectReader`, `ExternalReferenceReader`, `IndexBufferReader`, `SpriteFontReader` use `typeof(X).FullName + ", " + _assemblyName` with `_assemblyName` = `MonoGame.Framework, Version=3.8.3.1, Culture=neutral, PublicKeyToken=null` from `:33`), and 25 closed generic keys whose type arguments carry `System.Private.CoreLib` names | `:29-115` (counted from the compat DLL at runtime by the probe: 75) |
| **Key format** for any XNB reader string: the **exact raw reader string** (`"<ReaderTypeName>AqName..."` as stored in the XNB, including XNA/MonoGame/`mscorlib` qualification and generic arguments) | `:156-161`, `:294-295` |

Consequences confirmed by the audit and the probe:

* Pre-registered keys match only the 10 bare primitive reader strings in PC content
  (`StringReader`, `Int32Reader`, `BooleanReader`, `RectangleReader`, `CharReader`, `Vector3Reader`,
  `SingleReader`, `PointReader`, `Vector2Reader`, `DoubleReader`); every other reader string needs an
  `AddTypeCreator` call keyed by the **exact** XNB string.
* MonoGame's generic readers (`DictionaryReader<K,V>`, `ListReader<T>`, `EnumReader<T>`,
  `NullableReader<T>`, `ArrayReader<T>`, `ReflectiveReader<T>`) are **public**, so closed C# instantiations
  can be registered directly and are AOT-compiled from our assembly.
* MonoGame's leaf readers (`Texture2DReader`, `SpriteFontReader`, `EffectReader`, `StringReader`, …) are
  **`internal`** in 3.8.6.1 (e.g. `Content/ContentReaders/Texture2DReader.cs:13`,
  `SpriteFontReader.cs:10`, `EffectReader.cs:13`) and `MonoGame.Framework` only grants
  `InternalsVisibleTo` to `MonoGame.Tests`/`MonoGame.Effect`/`Content.Pipeline`/`Net` (assembly attributes).
  The generator therefore emits **public baked replacements** for the three internal readers whose XNB
  strings appear in Stardew content (`Texture2DReader`, `SpriteFontReader`, `EffectReader`), implemented
  against public MonoGame APIs (see §3, limitations in §8). The other internal readers never need a
  qualified key because the bare pre-registered keys cover them in this content.

---

## 2. Generator library + CLI (`src/StardewMAPI.Nx.ContentReaders/`)

Library (`net11.0`, nullable, `TreatWarningsAsErrors`, XML docs, Mono.Cecil 0.11.6, project reference to
`StardewMAPI.Nx.Xnb` for scanning/report models; source-generated JSON):

| File | Purpose |
|---|---|
| `ContentReadersGenerator.cs` | Validates options, loads the reference type catalog, maps reader strings, writes `GeneratedContentReaders.g.cs` + `ContentReaders.csproj`, returns `ContentReadersGenerationResult`/`ContentReadersReport` |
| `ContentReaderMapping.cs`, `ContentReadersReport.cs` | Mapping/strategy/report/compile-result models (`ContentReaderStrategy`: `MonoGamePreRegistered`, `MonoGameGenericReader`, `BakedMonoGameReader`, `DirectReader`, `Unmapped`) |
| `ContentReaderGenerationOptions.cs` | Inputs: reader strings, MonoGame DLL, reference DLLs, output dir, TFM (`net8.0` default, same as `BakingOptions.TargetFramework`), namespace/assembly name, optional texture-format counts |
| `ContentReadersInput.cs` | Loads `xnb scan --json` reports via `XnbJsonContext` or scans a content directory with `XnbContentScanner` |
| `ContentReadersProjectBuilder.cs` | Runs `dotnet build` on the emitted project, copies `ContentReaders.dll` next to the project, computes size/SHA-256 |
| `ContentReadersJson.cs` | Source-generated camelCase report JSON (`ContentReadersJsonContext`) |
| `Internal/ReaderTypeNameParser.cs` | Recursive-descent parser for assembly-qualified/generic/nested/array type names in XNB reader strings |
| `Internal/CSharpTypeRenderer.cs` | Renders parsed type names as `global::` C# (`int`, `string`, `int[]`, `List<string>`, nested `+` → `.`), validates BCL whitelist + catalog types |
| `Internal/TypeCatalog.cs` | Mono.Cecil catalog of reference assemblies (public/accessibility, enum/value-type, parameterless ctor, `ContentTypeReader` base chain) |
| `Internal/ContentReaderMapper.cs` | Strategy table + validation; warnings for unmapped strings (never fatal) |
| `Internal/GeneratedSourceWriter.cs` | Emits `AddTypeCreator(exactKey, static () => new …())` lines (323) + baked reader helpers (`BakedTexture2DReader`, `BakedSpriteFontReader`, `BakedEffectReader`) |
| `Internal/GeneratedProjectWriter.cs` | Emits `ContentReaders.csproj` (net8.0, deterministic, `DebugType=none`, `TreatWarningsAsErrors`, relative `HintPath` refs, `Private=false`) |
| `Cli/CliApplication.cs`, `Cli/Program.cs`, `Cli/StardewMAPI.Nx.ContentReaders.Cli.csproj` | `generate --game-dir <dir> --monogame-dll <MonoGame.Framework.dll> --output <dir> [--content-dir <dir> \| --scan-report <json>] [--compile] [--json <report>] [--tfm net8.0] [--configuration Release]`; exit codes 0/1/2 |

Mapping rules:

* Exact bare keys pre-registered by MonoGame 3.8.6.1 → strategy `MonoGamePreRegistered`, nothing emitted.
* `Microsoft.Xna.Framework.Content.{DictionaryReader`2,ListReader`1,EnumReader`1,NullableReader`1,ArrayReader`1,ReflectiveReader`1}[...]` → closed `new global::Microsoft.Xna.Framework.Content.X<args>()`, with type-argument validation (enum for `EnumReader`, non-nullable value type for `NullableReader`, class with parameterless ctor for `ReflectiveReader`).
* `Texture2DReader`, `SpriteFontReader`, `EffectReader` (any assembly qualification) → baked public reader in `StardewMAPI.Nx.ContentReaders.Generated`.
* Other public `ContentTypeReader` types found in the reference assemblies with a public parameterless ctor (e.g. `xTile.Pipeline.TideReader, xTile`, `BmFont.XmlSourceReader, BmFont, Version=2012.1.7.0, …`) → `new global::…()`.
* Anything else (other internal MonoGame readers, missing/internal/non-reader types, malformed strings, arity/kind mismatches) → `Unmapped` warning with a reason, left to MonoGame's `PrepareType` reflection fallback; generation still succeeds.

### Real run on the user's content (temp output only)

```powershell
dotnet run --project src\StardewMAPI.Nx.ContentReaders\Cli -c Release -- generate `
  --game-dir "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" `
  --scan-report C:\Users\DreadLord\AppData\Local\Temp\opencode\content-readers\pc-content-scan.json `
  --monogame-dll native\monogame-compat\out\MonoGame.Framework.dll `
  --output C:\Users\DreadLord\AppData\Local\Temp\opencode\content-readers\out --compile `
  --json C:\Users\DreadLord\AppData\Local\Temp\opencode\content-readers\out\content-readers.json
```

Output:

```text
Content readers: 333 distinct reader strings (323 registered, 10 pre-registered by MonoGame, 0 unmapped);
332 distinct reader type names (332 mapped, 0 unmapped).
Assembly: ...\content-readers\out\ContentReaders.dll (173568 bytes,
SHA-256 b8fcf29d59e59602b14776beb5fb6968d916c90deadac6ca7b1391f86f4a8210)
```

| Strategy | Strings | Entries in content | Notes |
|---|---:|---:|---|
| `MonoGamePreRegistered` | 10 | 2,461 | 10 bare primitive reader strings already in `typeCreators` |
| `MonoGameGenericReader` | 317 | 2,788 | 139 `ReflectiveReader<T>` (182 entries), 98 `ListReader<T>` (246), 42 `DictionaryReader<K,V>` (2,256), 28 `EnumReader<T>` (66), 9 `NullableReader<T>` (37), 1 `ArrayReader<int>` (1) |
| `BakedMonoGameReader` | 4 | 1,071 | `Texture2DReader` (1,044 entries), `SpriteFontReader` (25), `EffectReader` ×2 strings (2) |
| `DirectReader` | 2 | 264 | `xTile.Pipeline.TideReader, xTile` (259), `BmFont.XmlSourceReader, BmFont, Version=2012.1.7.0, …` (5) |
| `Unmapped` | 0 | 0 | — |

Reading: 333 strings = 323 registered + 10 pre-registered; 332 type names = 333 strings minus the two
`EffectReader` strings (XNA 4.0 and MonoGame 3.8.0.1641) collapsing to
`Microsoft.Xna.Framework.Content.EffectReader`; 21 distinct outer reader definitions. Report:
`content-readers.json` (249,553 B, full 333-entry mapping list + 5 key samples + counts + warnings).

Generated source `GeneratedContentReaders.g.cs` (474 lines, 142,540 B, LF, UTF-8 no BOM) excerpt:

```csharp
namespace StardewMAPI.Nx.ContentReaders
{
    [global::System.CodeDom.Compiler.GeneratedCodeAttribute("StardewMAPI.Nx.ContentReaders", "0.1.0")]
    public static class ContentReaderRegistration
    {
        public static void Register()
        {
            global::Microsoft.Xna.Framework.Content.ContentTypeReaderManager.AddTypeCreator("BmFont.XmlSourceReader, BmFont, Version=2012.1.7.0, Culture=neutral, PublicKeyToken=null", static () => new global::BmFont.XmlSourceReader());
            global::Microsoft.Xna.Framework.Content.ContentTypeReaderManager.AddTypeCreator("Microsoft.Xna.Framework.Content.ArrayReader`1[[System.Int32, mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089]]", static () => new global::Microsoft.Xna.Framework.Content.ArrayReader<int>());
            // ... 323 AddTypeCreator calls in ordinal reader-string order, e.g.:
            //   DictionaryReader`2[[...String...],[...StardewValley.GameData.Objects.ObjectData...]] -> new global::Microsoft.Xna.Framework.Content.DictionaryReader<string, global::StardewValley.GameData.Objects.ObjectData>()
            //   EnumReader`1[[...QuantityModifier+ModificationType...]] -> new global::Microsoft.Xna.Framework.Content.EnumReader<global::StardewValley.GameData.QuantityModifier.ModificationType>()
            //   ReflectiveReader`1[[...WildTrees.WildTreeData...]] -> new global::Microsoft.Xna.Framework.Content.ReflectiveReader<global::StardewValley.GameData.WildTrees.WildTreeData>()
            //   xTile.Pipeline.TideReader, xTile -> new global::xTile.Pipeline.TideReader()
        }
    }
}
```

Baked reader helpers (only emitted when referenced) are public-API mirrors of MonoGame 3.8.6.1:
`BakedEffectReader` (`ReadInt32` size → `new Effect(GetGraphicsDevice(), data, 0, size)`, `effect.Name = AssetName`),
`BakedSpriteFontReader` (same `ReadObject<Texture2D>` / `List<Rectangle>` / `List<char>` / `List<Vector3>` /
`SpriteFont` ctor sequence, including the existing-instance path) and `BakedTexture2DReader`
(reads format/width/height/levelCount, then per level `ReadInt32` + bytes + `SetData(level, null, data, 0, size)`;
accepts `SurfaceFormat.Color` and throws `NotSupportedException` for any other format). Helpers call
`global::Microsoft.Xna.Framework.Content.ContentReaderExtensions.GetGraphicsDevice(input)` (public static).

Emitted `ContentReaders.csproj`: `net8.0`, `AssemblyName=ContentReaders`, `Version=0.1.0`,
`Deterministic=true`, `DebugType=none`, `DebugSymbols=false`, `EnableDefaultCompileItems=false`,
`TreatWarningsAsErrors=true`, references (relative `HintPath`, `Private=false`):
`MonoGame.Framework` (compat DLL), `StardewValley.GameData`, `xTile`, `BmFont`, `Stardew Valley`.
Compiled twice into two different output directories → identical source and identical DLL SHA-256
(`b8fcf29d…8210`); `dotnet build` output had 0 warnings / 0 errors.

---

## 3. Key-matching verification (critical correctness check)

MonoGame's lookup is exact-string equality on the raw XNB string, so the check is: **closed set of emitted
keys + MonoGame's own pre-registered keys covers every distinct reader string from the content**.

1. **xUnit** (`ContentReadersGeneratorTests.Generate_ExactKeysFromSourceCoverEveryReaderString_ReplicatingTypeCreatorsLookup`):
   parses the `AddTypeCreator("…", …)` keys back out of the generated C# source, asserts no duplicate keys,
   asserts every input reader string is either an emitted key or a bare MonoGame pre-registered key
   (46 known bare keys), and asserts every emitted key is one of the input strings (no normalization or
   invented keys). All 64 tests in `tests/StardewMAPI.Nx.ContentReaders.Tests` pass (`dotnet test -c Release`).
2. **Desktop probe against the real 333 strings** (temp project `…\content-readers\probe\Probe.csproj`, not
   committed): loads `ContentReaders.dll` + `native/monogame-compat/out/MonoGame.Framework.dll` +
   `StardewValley.GameData.dll` + `xTile.dll` + `BmFont.dll`, calls `ContentReaderRegistration.Register()`
   twice, reflects `ContentTypeReaderManager.typeCreators`, and checks all 333 keys from the scan report:

   ```text
   built-in pre-registered creators: 75
   after Register(): 398 creators (+323); after second Register(): 398 (+0)
   scan keys checked: 333, missing: 0, creator failures: 0
   ```

   Every one of the 333 keys resolves to a creator that instantiates a `ContentTypeReader` with a non-null
   `TargetType` (e.g. `BakedTexture2DReader`, `BakedSpriteFontReader`, `BakedEffectReader` ×2, `xTile.Pipeline.TideReader`,
   `BmFont.XmlSourceReader`, 317 closed generic readers, 10 built-in primitive readers).
3. **Real XNB loads through the compat MonoGame `ContentManager`** (desktop probe; `OpenStream` overridden to
   `File.OpenRead` because the Native-platform `TitleContainer` P/Invokes the console runtime; no graphics
   device needed for Data/Strings assets):

   ```text
   LOAD Strings/StringsFromMaps: Dictionary<string, String> count=367
   LOAD Data/Weapons: Dictionary<string, WeaponData> count=67 sample=0
   LOAD Data/Objects: Dictionary<string, ObjectData> count=807 sample=0
   LOAD Data/BigCraftables: Dictionary<string, BigCraftableData> count=182 sample=0
   LOAD Data/Crops: Dictionary<string, CropData> count=50 sample=472
   LOAD Data/Characters: Dictionary<string, CharacterData> count=48 sample=Abigail
   LOAD Data/Machines: Dictionary<string, MachineData> count=39 sample=(BC)90
   LOAD Data/Locations: Dictionary<string, LocationData> count=91 sample=Default
   LOAD Data/GarbageCans: StardewValley.GameData.GarbageCans.GarbageCanData
   LOAD Data/Weddings: StardewValley.GameData.Weddings.WeddingData
   PROBE RESULT: PASS
   ```

   (`Data/Weapons` is the XNB at which the v3 bring-up exhausted specific trampolines; `GarbageCans` and
   `Weddings` are the two primary `ReflectiveReader<T>` assets; the dictionary loads exercise closed
   `DictionaryReader<,>`, `ListReader<T>`, `EnumReader<T>`, `NullableReader<T>`, `ArrayReader<int>` and 139
   `ReflectiveReader<T>` instantiations.) Graphics-device readers (textures, SpriteFont, Effect, Tide map,
   BmFont XML) are verified at creator-instantiation level only; their `Read` bodies mirror MonoGame 3.8.6.1
   line-for-line using public APIs and were compiled against the compat DLL.

---

## 4. GamePatcher pass `register-baked-content-readers`

Changes in `src/StardewMAPI.Nx.GamePatcher/`:

* `GamePatchCatalog.cs`: adds `ContentReadersAssemblyName` (`ContentReaders`),
  `ContentReaderRegistrationTypeName` (`StardewMAPI.Nx.ContentReaders.ContentReaderRegistration`),
  `RegisterBakedContentReadersId` (`register-baked-content-readers`).
* `Models/GamePatcherApplyOptions.cs`: adds `ContentReadersPath` (path to compiled `ContentReaders.dll`).
* `Models/ContentReadersReference.cs`: verified reference (path, assembly name/version, SHA-256, registration type/method).
* `Patching/IContentReadersPatchPass.cs`: marker for option-gated passes.
* `Patching/GamePatchExecution.cs`: carries the optional `ContentReadersReference` (constructor parameter is optional).
* `Patching/Passes/RegisterBakedContentReadersPass.cs`: pass implementation.
* `GamePatcher.cs`:
  * `ResolveContentReadersReference` validates the option before any edit: file exists, Cecil-readable,
    assembly simple name `ContentReaders`, `public static void ContentReaderRegistration.Register()` present;
    errors abort without writing output.
  * Pass selection: without `ContentReadersPath` the gated pass is excluded from default scan/apply/scan-
    assemblies (`--pass register-baked-content-readers` without the option is an error: `requires
    --content-readers <path>`); with the option it is selected by default (10 main-assembly passes) or
    explicitly via `--pass`. Scan without an option still reports the previous 9 main passes.
  * The pass locates `StardewValley.Game1::.ctor()` (parameterless), refuses (Skipped) when the type/method is
    absent or already patched, refuses (Unsupported) when there is no IL body / no base constructor call,
    then **inserts `call void [ContentReaders]StardewMAPI.Nx.ContentReaders.ContentReaderRegistration::Register()`
    immediately after the base constructor call** (`IL_005f: call StardewValley.InstanceGame::.ctor()` →
    `IL_0064: call …Register()` in the real 1.6.15.24356 assembly; the ctor initialises fields before the base
    call, so "after base call" is the first safe, verifiable point and still precedes any content load) and
    adds `AssemblyNameReference("ContentReaders", 0.1.0.0)` once. All edits go through `CommitEdit`
    (IL verifier, before/after hashes, re-read verification on write).
* `Cli/CliApplication.cs`: `apply` accepts `--content-readers <path>` / `--content-readers=<path>`, passes
  `ContentReadersPath`; help/usage updated. `list` now prints 11 passes.

Tests (`tests/StardewMAPI.Nx.GamePatcher.Tests/`, new fixture `Fixtures/FixtureContentReaders/` compiled
with assembly name `ContentReaders` and a counting `ContentReaderRegistration.Register()`):

* `RegisterBakedContentReadersPassTests` (8 tests): single pass apply inserts base-call → Register call and
  `ContentReaders` assembly reference, verified output, executing the patched fixture's `Game1..ctor()` in a
  collectible load context calls the stub `Register()` once; all-passes with option applies 10 passes; no
  option → error and no output; missing/wrong assembly → errors and no output; `Game1` ctor shape mismatch
  (extra parameter) → Skipped + bit-identical copy; second apply → Skipped + bit-identical patched assembly;
  `ApplyAssemblies` summary 11 applied; `ScanAssemblies` without option still 9 passes.
* `CliTests` (+2 facts, +1 usage-error row): `apply … --pass register-baked-content-readers --content-readers <stub>`
  exits 0 and writes the call; without `--content-readers` exits 1 with the requirement message.
* Existing test expectations updated only where the catalog grew (pass list 10 → 11, ExpectedPassIds).

Result: **104 passed, 0 failed** (`dotnet test tests\StardewMAPI.Nx.GamePatcher.Tests -c Release`, was 93).
Release builds of library/CLI: 0 warnings, 0 errors.

### Real-assembly apply (input read-only, temp output)

```powershell
dotnet src\StardewMAPI.Nx.GamePatcher\Cli\bin\Release\net11.0\StardewMAPI.Nx.GamePatcher.Cli.dll apply `
  --game-dir "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" `
  --output-dir <temp>\content-readers\patched-single `
  --pass register-baked-content-readers --content-readers <temp>\content-readers\out\ContentReaders.dll `
  --json <temp>\content-readers\patched-single-report.json
```

* Input `Stardew Valley.dll`: 6,268,416 B, SHA-256 `7f1e5b8e58d2758b78570ba771bbeb03d33522f62188bf6c32edf0cf626deaee`,
  MVID `aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf`.
* Result: `[Applied] register-baked-content-readers`, `StardewValley.Game1::.ctor()` 50 → 51 instructions
  (2 changed), output **5,393,920 B**, SHA-256
  `a8bbe7c6198e075915117b13d6444a05bf619026135a6bf6b7be918237b4332a`, same MVID, `verified=True`
  (Cecil re-read + `IlVerifier` 0 findings + hash match).
* Cecil re-read of the output: assembly reference `ContentReaders, Version=0.1.0.0, Culture=neutral,
  PublicKeyToken=null`; `IL_005e: ldarg.0`, `IL_005f: call StardewValley.InstanceGame::.ctor()`,
  `IL_0064: call StardewMAPI.Nx.ContentReaders.ContentReaderRegistration::Register()`, then the original
  `Game1::.ctor` instructions unchanged; 1 `Register` call.
* Idempotency: second apply on the patched output → `[Skipped] register-baked-content-readers: Already
  patched…`, output SHA-256 identical (`a8bbe7c6…332a`).
* Full-apply check (`apply --content-readers <dll>` with no `--pass`, into `…\patched-all`): Stardew Valley
  **10 applied, 0 skipped, 0 unsupported** (includes the new pass), Newtonsoft.Json companion absent in this
  install → skipped, `verified=True`, output 5,390,848 B SHA-256
  `013d50cf4318834922a71d75f3de3f41954fbe43ef615f6f8d423695aeb27592`.

---

## 5. End-to-end AOT / NeXium boot

**Done in the v5 bring-up (see the addendum and `vanilla-nro-bringup-v5.md`):** 72 AOT modules, NRO 229,931,816 B, steady 60 Hz render loop in NeXium. Original note (now superseded): The pipeline scripts that would carry `ContentReaders.dll` into the patched
managed set (`scripts/stage_patch.sh`) and the AOT stage are owned by other tasks/agents (and were being
modified concurrently during this work); no repository script was changed here. Exact steps for the
coordinator are in §7.

---

## 6. Verification commands (summary)

| Check | Command | Result |
|---|---|---|
| Generator build (0 warnings) | `dotnet build src\StardewMAPI.Nx.ContentReaders\Cli\StardewMAPI.Nx.ContentReaders.Cli.csproj -c Release` | 0 warnings, 0 errors |
| Generator tests | `dotnet test tests\StardewMAPI.Nx.ContentReaders.Tests -c Release` | **64 passed**, 0 failed |
| GamePatcher build (0 warnings) | `dotnet build src\StardewMAPI.Nx.GamePatcher\Cli\StardewMAPI.Nx.GamePatcher.Cli.csproj -c Release` | 0 warnings, 0 errors |
| GamePatcher tests | `dotnet test tests\StardewMAPI.Nx.GamePatcher.Tests -c Release` | **104 passed**, 0 failed |
| Real generation + compile | CLI `generate … --scan-report … --compile` (§2) | 333 strings (323 registered / 10 pre-registered / 0 unmapped); 332 type names mapped; DLL 173,568 B SHA-256 `b8fcf29d…8210`; deterministic across output dirs |
| Key match + XNB loads | temp desktop probe (§3) | 333/333 keys, +323 creators, 0 creator failures, 10 real XNBs loaded, `PROBE RESULT: PASS` |
| Real game apply | CLI `apply … --pass register-baked-content-readers --content-readers …` (§4) | Applied, verified=True, 50→51 instr, SHA `a8bbe7c6…`, assembly ref + call confirmed; second run Skipped + identical SHA; full apply 10 applied |

---

## 7. Steps to finish the end-to-end AOT/boot (coordinator)

1. **Generate + compile `ContentReaders.dll`** (already done in temp, or reproduce):
   ```powershell
   dotnet run --project src\StardewMAPI.Nx.ContentReaders\Cli -c Release -- generate `
     --game-dir "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" `
     --monogame-dll native\monogame-compat\out\MonoGame.Framework.dll `
     --output <work>\content-readers --compile --json <work>\content-readers\content-readers.json
   ```
   (`--scan-report` can reuse an existing `xnb scan --json` report instead of scanning `Content/`.)
2. **Put `ContentReaders.dll` into the managed set before AOT**: copy
   `<work>\content-readers\ContentReaders.dll` into `<prepare>\game\managed\ContentReaders.dll` (or into
   `<patch>\game\managed\` after stage_patch). `scripts/stage_aot.sh` auto-selects any managed PE DLL in
   `patch/game/managed` (not a runtime/BCL name, not `CPExtBmFont.dll`), passes `-a` to ILLink (so it is a
   trim root, keeping its 323 creator lambdas and closed generic instantiations), AOT-compiles it with
   mono-aot-cross, and stages it into RomFS. No descriptor edits are expected for `ContentReaders.dll`;
   `StardewValley.GameData`/`xTile`/`BmFont`/`MonoGame.Framework` still need their existing preservation.
3. **Enable the pass when patching**: extend `scripts/stage_patch.sh` `gamepatcher_cmd` (around lines 425-431)
   with `--content-readers "$CONTENT_READERS_DLL"` (new CLI option), or run the GamePatcher CLI manually over
   the prepared managed directory and overlay its `Stardew Valley.dll` the same way `stage_patch.sh` does
   (lines 500-537): `apply --game-dir <prepare>/game/managed --output-dir <patch>/gamepatcher-output
   --content-readers <work>/content-readers/ContentReaders.dll --json <patch>/game-patch-report.json`
   (without `--content-readers` the pass is not selected; passing it enables all 10 passes by default).
4. **AOT** with the default flags (`full,static,direct-icalls,direct-pinvoke`; no `ntrampolines=65536`):
   `scripts/stage_aot.sh --workdir <work>` (optionally `--assemblies-dir <patch>/game/managed`). Expect one
   extra AOT module (**72**, was 71) with `ContentReaders.dll` compiled and RomFS-staged; verify in
   `aot-manifest.json` and logs that `ContentReaders.dll` is trimmed/compiled (it should compile all its
   methods — `Register`, the 323 creator lambdas and the baked readers; if the `net8.0` target surfaces a
   reference-resolution warning in mono-aot-cross, retry `generate --tfm netstandard2.1` or add the missing
   BCL reference — not yet exercised on-device).
5. **Link + boot** per `docs/research/vanilla-nro-bringup-v3.md` §1.3/§2/§3 (NeXium 0.1.0, Content staged).
   Expected: `ContentReaderRegistration.Register()` runs inside `Game1..ctor()` before `GameRunner` loads
   content; XNB `LoadAssetReaders` hits `typeCreators` for all 333 strings (no `Type.GetType`, no reflection
   ctor, no runtime generic construction). Watch for: (a) absence of `Ran out of trampolines of type 0`
   through `Data/Weapons.xnb` (the v3 abort point) and beyond; (b) remaining reflection in
   `ReflectiveReader<T>` (`PropertyInfo.SetValue`/`FieldInfo.SetValue` per GameData member) — if the
   trampoline pool still exhausts, quantify how much it dropped and consider generated direct readers for
   GameData types or `ReflectiveReader` private-setter replacement as the next step; (c) the next known v3
   failure after the trampoline wall (GPU `VK_ERROR_OUT_OF_DEVICE_MEMORY` at `Characters/Farmer/pants.xnb`
   texture upload) which is unrelated to reader registration.
6. **`stage_link.sh`** requires no change beyond picking up the extra trimmed DLL/RomFS entry automatically
   (the v3 link used `*/aot/obj/*.o` and `romfs/*.dll` globs). Keep the `stage_aot.sh` workdir path ending
   in `/aot` (v3 note).

---

## 8. Limitations and remaining work

* **Reflection inside `ReflectiveReader<T>` is not removed.** Registration now constructs
  `ReflectiveReader<T>` directly (no `Type.GetType`/`MakeGenericType`/reflection ctor for the reader), but
  MonoGame's `ReflectiveReader<T>.Initialize` still reflects over `T`'s properties/fields/ctor and `Read`
  invokes `PropertyInfo.SetValue`/`FieldInfo.SetValue`/`ConstructorInfo.Invoke` per member. That is the
  remaining AOT reflection/trampoline consumer on the Data path; a follow-up could generate direct readers
  for the 167 GameData types. The probe confirms this path works on a JIT runtime.
* **Baked Texture2D reader decodes `Color`, `Dxt1`, `Dxt3`, `Dxt5`** (see the addendum): DXT blocks are
  always decoded to `Color` because the Switch Vulkan backend (NVK on Tegra) has no BC texture compression
  (MonoGame's `SupportsDxt1`/`SupportsS3tc` check needs the internal `GraphicsCapabilities` and is not
  replicated). Any other surface format still throws `NotSupportedException`; the generator warns for
  formats other than Color/Dxt1/Dxt3/Dxt5.
* **Baked Texture2D/SpriteFont/Effect `Read` methods on a real `GraphicsDevice`**: exercised on device in
  NeXium in the v5 boot (all content including the 23 Dxt3 SpriteFont atlases loaded with 0 errors; see
  `docs/research/vanilla-nro-bringup-v5.md`). They compile against the compat DLL and mirror MonoGame
  3.8.6.1's source using public APIs; `Texture2D.SetData(level, null, data, 0, size)`, `SpriteFont` ctor
  and `Effect` ctor/`Name` are all public in the compat assembly.
* **Effect content format is unchanged.** `Effects/ShadowRemoveMG3.8.0.xnb` (MGFX v9 profile 0) still fails
  `Effect.ReadHeader` under DesktopVK 3.8.6.1; the rebuilt-effect work in `xnb-effects-audit.md` §4 is
  separate from reader registration.
* **Unmapped strings fall back to MonoGame reflection.** The current content has 0 unmapped strings; future
  or mod content with other internal MonoGame readers or unknown third-party readers gets a warning and
  takes `PrepareType` → `Type.GetType` as before.
* **`BmFont.XmlSourceReader`** still uses `XmlSerializer` inside `BmFont.dll` (unchanged); `xTile.Pipeline.TideReader`
  is constructed directly but its map parsing is unchanged.
* **Generated TFM defaults to `net8.0`** (same as `BakingOptions.TargetFramework`); it compiles and runs on
  the desktop probe's .NET 11 runtime, but loading/AOT under mono-nx's net9 BCL has not been exercised yet
  (§7 step 4). The generator accepts `--tfm` if a different target is needed.
* **No `ContentReaders.dll` is shipped in the repo**; it is a generated artifact (regenerate from the
  content scan). Tests use synthetic stub assemblies, no game files.
* `MonoGame.Framework` compat DLL and the four game assemblies remain external references only
  (`Private=false`); the patched game build must place `ContentReaders.dll` next to `Stardew Valley.dll`
  (RomFS managed set).

---

## 9. Files

**Added**

* `src/StardewMAPI.Nx.ContentReaders/` — `StardewMAPI.Nx.ContentReaders.csproj`,
  `ContentReadersGenerator.cs`, `ContentReaderGenerationOptions.cs`, `ContentReaderMapping.cs`,
  `ContentReadersReport.cs`, `ContentReadersJson.cs`, `ContentReadersInput.cs`,
  `ContentReadersProjectBuilder.cs`, `Internal/{ReaderTypeNameParser,CSharpTypeRenderer,TypeCatalog,ContentReaderMapper,GeneratedSourceWriter,GeneratedProjectWriter}.cs`,
  `Cli/{StardewMAPI.Nx.ContentReaders.Cli.csproj,CliApplication.cs,Program.cs}`.
* `tests/StardewMAPI.Nx.ContentReaders.Tests/` — project, `Fixtures/ReferenceStubs/` (stub reference
  assembly), `TestWorkspace.cs`, `ReaderStringFixtures.cs`, `ReaderTypeNameParserTests.cs`,
  `CSharpTypeRendererTests.cs`, `ContentReadersGeneratorTests.cs`, `ContentReadersJsonAndInputTests.cs`,
  `CliTests.cs`.
* `src/StardewMAPI.Nx.GamePatcher/Models/ContentReadersReference.cs`,
  `Patching/IContentReadersPatchPass.cs`, `Patching/Passes/RegisterBakedContentReadersPass.cs`.
* `tests/StardewMAPI.Nx.GamePatcher.Tests/Fixtures/FixtureContentReaders/` (stub `ContentReaders` assembly),
  `RegisterBakedContentReadersPassTests.cs`.
* `docs/research/content-readers.md` (this file).

**Modified**

* `src/StardewMAPI.Nx.GamePatcher/`: `GamePatcher.cs`, `GamePatchCatalog.cs`,
  `Models/GamePatcherApplyOptions.cs`, `Patching/GamePatchExecution.cs`, `Cli/CliApplication.cs`.
* `tests/StardewMAPI.Nx.GamePatcher.Tests/`: `StardewMAPI.Nx.GamePatcher.Tests.csproj`, `TestWorkspace.cs`,
  `FixtureMutations.cs`, `CatalogAndJsonTests.cs`, `CliTests.cs`.

**Not touched**: `.sln`, READMEs, `StardewMAPI.Nx.Xnb`, `native/mgruntime`, other projects, game files, no commit/push.
