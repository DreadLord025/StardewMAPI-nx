# XNB content audit and effect conversion plan for MonoGame 3.8.6.1 DesktopVK (Stardew Valley 1.6.15 PC content)

**Status: AUDIT COMPLETE (2026-12-20).** Read-only audit of the user's PC Steam install
(`C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Content`, 3,550 XNB v5 files) against
MonoGame **v3.8.6.1** (tag `v3.8.6.1`, cached under `native/mgruntime/.cache/src/MonoGame-3.8.6.1`) and
the PC runtime MonoGame **3.8.0.1641** (`dd3a5f8fcf6177480fea5fcde4c397b1f69e478e`). No game content
was extracted into the repository. New reusable tooling: `src/StardewMAPI.Nx.Xnb/` (+ `Cli/`) and
`tests/StardewMAPI.Nx.Xnb.Tests/` (70 xUnit tests, all passing, `TreatWarningsAsErrors` 0 warnings).
No other repo files, projects, `.sln`, or `native/mgruntime` files were modified.

---

## 0. Bottom line

1. **PC content itself is MonoGame-3.8.6.1-readable at the XNB container level.** All 3,550 XNBs parse:
   version 5, platform `w` (3,549) + `d` (1), flags `0x81` (HiDef+LZX) 3,541 / `0x01` 8 / `0x00` 1.
   MonoGame 3.8.6.1 accepts platform `w` (`ContentManager.cs:37-72`), version 4/5 (`:510`), LZX and LZ4
   (`:519-537`). Decompression of all 3,550 files (898,732,270 B of payload) takes ~6.6 s with the new
   tool and matches the earlier header-only inventory.
2. **Exactly one live effect asset exists: `Effects/ShadowRemoveMG3.8.0.xnb`** (707 B, platform `d`,
   uncompressed, MGFX **v9 / profile 0 (OpenGL)**, 563-byte MGFX payload, pixel-shader-only GLSL).
   `StardewValley.Minigames.CraneGame::.ctor` loads it unconditionally via
   `content.Load<Effect>("Effects\\ShadowRemoveMG3.8.0")` and `CraneGame::draw` passes it to
   `SpriteBatch.Begin(..., effect: _effect)`. `Effects/ShadowRemove.xnb` (legacy XNA 4.0 non-MGFX) and
   `Effects/ShadowRemove.mgfxo` (legacy MGFX v8 GLSL sidecar) are **dead files**: no string in
   `Stardew Valley.dll` 1.6.15.24356 references them. There are **no stock-effect XNB assets** in
   `Content/` (stock effects live inside MonoGame).
3. **DesktopVK 3.8.6.1 cannot load the PC effect XNB at runtime.** `EffectReader` passes the payload
   straight to `new Effect(device, data)`; `Effect.ReadHeader` rejects it twice over: MGFX version
   `9 < MGFXMinVersion (10)` throws *"This MGFX effect is for an older release of MonoGame and needs to
   be rebuilt."* (`Effect.cs:175-176`), and even a v10/11 file would be rejected by
   `header.Profile != Shader.Profile` because DesktopVK reports `ShaderProfile = 80` (Vulkan)
   (`MGG_Vulkan.cpp:1733`, `Effect.cs:180-181`). There is **no name-based substitution** of stock
   effects when loading an Effect XNB: the six embedded stock effects are only reachable from the
   managed `SpriteEffect`/`BasicEffect`/… classes via `MGG_EffectResource_GetBytecode(name)`
   (`mg_effect.h:10-40`, `EffectResource.Native.cs:13-28`).
4. **Fix is small and proven offline.** Reconstruct the effect as a **pixel-shader-only** `.fx`
   (the game never sets any effect parameter; it relies on `SpriteBatch`'s built-in `SpriteEffect`
   vertex shader — see §4.4), compile it with the pinned `dotnet-mgfxc 3.8.6.1` tool
   (`mgfxc … /Profile:Vulkan`): result **1,345 B**, `MGFX v11 profile 80`, 0 constant buffers,
   1 pixel shader (1,112 B SPIR-V), `vsIndex = -1`, pass `Pass1`. Wrapped in an uncompressed XNB
   with the 3.8.6.1 reader string (`…EffectReader, MonoGame.Framework, Version=3.8.3.1, …`) the rebuilt
   asset is **1,486 B** and the new scanner reports `loadableByDesktopVk3861=True`. No LZX re-encoding
   is needed (MonoGame reads uncompressed XNB; flags `0x01`). Overlay `Content/Effects/ShadowRemoveMG3.8.0.xnb`
   and refresh its `ContentHashes.json` MD5 (old `6B7EB4622EB9FFC86CD80AAFA1DE0987`).
5. **The bigger compatibility blocker is AOT reader activation, not content formats.** All 3,550 PC
   files use XNA-4.0 / MonoGame-3.8.0.1641-qualified reader strings (332 distinct type names,
   6,584 reader-table entries). MonoGame 3.8.6.1's pre-registered `typeCreators` keys (bare type names,
   or `…, MonoGame.Framework, Version=3.8.3.1, …` for four readers) match **none of the 3,550 primary
   readers**; every XNB therefore takes the `PrepareType` → `Type.GetType` → reflection-constructor path
   (`ContentTypeReaderManager.cs:138-243`), which is unsafe under Mono full-AOT + ILLink trimming.
   Mitigation: generate `ContentTypeReaderManager.AddTypeCreator(originalString, () => new XReader…)`
   calls for the distinct reader strings, preserve metadata, AOT `xTile.dll`, `BmFont.dll` and
   `StardewValley.GameData.dll`, and verify `ReflectiveReader<T>`/`BmFont.XmlSourceReader`
   (`XmlSerializer`) on device.
6. **Texture content is trivial for NVK**: all 1,019 primary `Texture2D` assets use
   `SurfaceFormat.Color` (RGBA8, uncompressed); no DXT/S3TC/16-bit formats occur in vanilla content.
   There are **0** `SoundEffect`, `Song`, `Video`, `Model` or `Texture3D/Cube` XNBs (audio is XACT:
   `.xwb/.xsb/.xgs`), and `Stardew Valley.dll` has **no** member references to
   `Microsoft.Xna.Framework.Media.*`; `VideoReader`/`MediaPlayer` gaps do not affect Stardew.
   Adjacent API drift found while checking this: `Stardew Valley.dll` references
   `Microsoft.Xna.Framework.Audio.OggStreamSoundEffect::.ctor` (present in 3.8.0.1641 `#if DESKTOPGL`,
   removed in 3.8.6.1; used only by `AudioCueModificationManager.ApplyCueModification` for mod-injected
   OGG cues) — see §5.2.

---

## 1. Method and sources

| Evidence | Location / command |
|---|---|
| PC game (read-only) | `C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley` — `Stardew Valley.dll` 1.6.15.24356, `MonoGame.Framework.dll` 3.8.0.1641 (`dd3a5f8fcf6177480fea5fcde4c397b1f69e478e`), `StardewValley.GameData.dll` 1.6.15.24356 (170 types), `xTile.dll` 1.0.0.0 (35 types), `BmFont.dll` 1.0.0.0 (10 types) |
| MonoGame 3.8.6.1 source | `native/mgruntime/.cache/src/MonoGame-3.8.6.1/` (tag `v3.8.6.1`; line numbers below refer to this tree) |
| MonoGame 3.8.0.1641 source | GitHub `MonoGame/MonoGame` commit `dd3a5f8fcf6177480fea5fcde4c397b1f69e478e` (`Graphics/Effect/Effect.cs`, `Content/ContentTypeReaderManager.cs`, `Audio/OggStreamSoundEffect.cs`) |
| Built managed MonoGame | `MonoGame.Framework, Version=3.8.3.1, Culture=neutral, PublicKeyToken=null` (762,368 B Release build in `native/mgruntime/build/mgmanaged/bin/Release/`; informational version 3.8.6.1 — the tag does not bump `AssemblyVersion`, which sets `_assemblyName` in reader keys) |
| New scanner | `src/StardewMAPI.Nx.Xnb` + `src/StardewMAPI.Nx.Xnb/Cli` (see §8) |
| Scan | `dotnet run --project src\StardewMAPI.Nx.Xnb\Cli -- scan "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Content" --json <temp>\pc-content-report.json` → 3,550/3,550 parsed, 0 failures, 6.6 s |
| Game IL / strings | System.Reflection.Metadata dumps of `Stardew Valley.dll` (#US heap + IL token scan), `xTile.dll`, `BmFont.dll`, `StardewValley.GameData.dll` |
| Effect rebuild proof | `dotnet <mgruntime>/.cache/tools/mgfxc/.store/dotnet-mgfxc/3.8.6.1/…/tools/net8.0/any/mgfxc.dll <in.fx> <out> /Profile:Vulkan` (pinned tool from `native/mgruntime/build.sh:268-283`) |

Scratch files and rebuilt outputs were created under `%TEMP%\opencode\xnb-audit\` and removed after
the audit; the commands above reproduce every number.

---

## 2. PC Content inventory (3,550 XNB, all parsed)

### 2.1 Container headers

| Field | Distribution |
|---|---|
| Platform | `w` Windows (XNA/DirectX) **3,549**; `d` DesktopGL **1** (`Effects/ShadowRemoveMG3.8.0.xnb`) |
| Version | `v5` **3,550** |
| Flags | `0x81` HiDef+LZX **3,541**; `0x01` HiDef uncompressed **8**; `0x00` uncompressed **1** |
| On disk / decompressed | 59,965,897 B on disk; 898,732,270 B payload (+ 9 uncompressed × 10-byte header = 898,732,360 B declared decompressed) |
| Failures (LZX/LZ4 decompress + reader table parse) | **0** |

The 8 `0x01` files are the ones noted in `switch-assets-input.md`: `Characters/Farmer/skinColors.xnb`,
`Characters/Grandpa.xnb`, `Fonts/SmallFont.{fr-FR,ru-RU,tr-TR}.xnb`,
`Fonts/SpriteFont1.{fr-FR,ru-RU,tr-TR}.xnb`; the `0x00` file is `Effects/ShadowRemoveMG3.8.0.xnb`.

### 2.2 Primary object reader types (3,550 files, 57 distinct type names / 58 strings)

| Primary reader (type name, assembly stripped) | Files | Notes |
|---|---:|---|
| `Microsoft.Xna.Framework.Content.DictionaryReader`2` | **2,213** | 36 distinct strings: `String→String` **2,154**; `Int32→String` **25**; `String→StardewValley.GameData.*` **34** (one per data file, e.g. `…AudioCueData`, `…BigCraftableData`, `…ObjectData`, `…WorldMapRegionData`) |
| `Microsoft.Xna.Framework.Content.Texture2DReader` | **1,019** | all `SurfaceFormat.Color` (0) |
| `xTile.Pipeline.TideReader` | **259** | `Maps/*.xnb` map data (xTile 1.0.0.0, shipped `xTile.dll`) |
| `Microsoft.Xna.Framework.Content.SpriteFontReader` | **25** | bitmap fonts; each XNB has 8 type readers (SpriteFont + inline Texture2D + lists/readers) |
| `Microsoft.Xna.Framework.Content.ListReader`1` | **25** | 12 × `List<string>`; 13 × `List<StardewValley.GameData.*>` |
| `BmFont.XmlSourceReader` | **5** | `Fonts/Chinese.xnb`, `Japanese.xnb`, `Korean.xnb`, `Russian.xnb`, `Chinese_round/Chinese.xnb` (BmFont.dll, XML string payload) |
| `Microsoft.Xna.Framework.Content.EffectReader` | **2** | both under `Effects/` (§3) |
| `Microsoft.Xna.Framework.Content.ReflectiveReader`1` | **2** | `GarbageCanData`, `WeddingData` (primary); 182 reader-table entries overall |

Folder breakdown (from the scan):

| Folder | XNB | Primary readers |
|---|---:|---|
| Animals | 43 | 43 Texture2D |
| Buildings | 47 | 47 Texture2D |
| Characters | 872 | 657 `Dictionary<string,string>`, 215 Texture2D |
| Data | 851 | 777 `Dictionary<string,string>`, 34 `Dictionary<string,GameData>`, 25 `Dictionary<int,string>`, 13 `ListReader<GameData…>`, 2 `ReflectiveReader<GameData…>` |
| Effects | 2 | 2 EffectReader |
| Fonts | 50 | 25 SpriteFontReader, 20 Texture2DReader, 5 BmFont.XmlSourceReader |
| LooseSprites | 156 | 156 Texture2D |
| Maps | 563 | 304 Texture2D, 259 xTile.Pipeline.TideReader |
| Minigames | 53 | 53 Texture2D |
| Portraits | 101 | 101 Texture2D |
| Strings | 732 | 720 `Dictionary<string,string>`, 12 `ListReader<string>` |
| TerrainFeatures | 38 | 38 Texture2D |
| TileSheets | 41 | 41 Texture2D |
| VolcanoLayouts | 1 | 1 Texture2D |

### 2.3 Reader-table entries (6,584 entries in 3,550 files; 332 distinct type names / 333 strings)

| Reader type | Entries | Distinct strings | Where |
|---|---:|---:|---|
| `DictionaryReader`2 | 2,256 | 42 | Data, Strings, Characters (incl. `String→Object`, `String→Single`, `Int32→List<string>` sub-tables) |
| `StringReader` | 2,240 | 1 | shared stage of every dictionary |
| `Texture2DReader` | 1,044 | 1 | 1,019 primary + 25 inside SpriteFont |
| `xTile.Pipeline.TideReader` | 259 | 1 | Maps |
| `ListReader`1 | 246 | 98 | Data, Characters, Strings, SpriteFont |
| `ReflectiveReader`1 | 182 | 139 | Data (GameData classes) |
| `EnumReader`1 | 66 | 28 | Data (GameData enums) |
| `Int32Reader` 63, `BooleanReader` 37, `NullableReader`1 37 (9 strings), `RectangleReader` 33, `CharReader` 25, `SpriteFontReader` 25, `Vector3Reader` 25, `SingleReader` 20, `PointReader` 10, `Vector2Reader` 5, `DoubleReader` 3, `ArrayReader`1 1 | 284 | 21 | primitive / sprite-font support |
| `BmFont.XmlSourceReader` | 5 | 1 | Fonts |
| `EffectReader` | 2 | 2 | Effects |
| **Total** | **6,584** | **333** | |

### 2.4 Reader string qualification (critical for AOT)

* **Top-level assembly qualification** of the 6,584 reader-table entries:
  `(none)` **5,249** (bare primitive readers + generic readers whose type arguments carry the
  assemblies) · `Microsoft.Xna.Framework.Graphics, Version=4.0.0.0, Culture=neutral,
  PublicKeyToken=842cf8be1de50553` **1,070** · `xTile` **259** · `BmFont, Version=2012.1.7.0,
  Culture=neutral, PublicKeyToken=null` **5** · `MonoGame.Framework, Version=3.8.0.1641,
  Culture=neutral, PublicKeyToken=null` **1** (the `ShadowRemoveMG3.8.0.xnb` reader).
* **Assembly tokens anywhere in reader strings**: `mscorlib 4.0.0.0` ×4,584,
  `Microsoft.Xna.Framework.Graphics 4.0.0.0` ×1,070, `StardewValley.GameData 1.6.15.24356` ×404,
  `Microsoft.Xna.Framework 4.0.0.0` ×57, `BmFont 2012.1.7.0` ×5, `MonoGame.Framework 3.8.0.1641` ×1.
* **167 distinct `StardewValley.GameData.*` types** are named in reader strings (enums, data classes,
  nested `+` enums such as `QuantityModifier+ModificationType`).
* **MonoGame 3.8.6.1 lookup**: `ContentTypeReaderManager.LoadAssetReaders` first probes an exact-string
  dictionary `typeCreators` (`:138-155`); only on a miss does it call `PrepareType` (strips
  `Version=/Culture=/PublicKeyToken=` and rewrites XNA assemblies to MonoGame/System.Private.CoreLib,
  `:253-279`), `Type.GetType(readerTypeString)` (`:176`), then
  `l_readerType.GetDefaultConstructor().Invoke(null)` (`:193`).
  * Pre-registered keys are `typeof(X).FullName` for non-generic readers (bare names, e.g.
    `Microsoft.Xna.Framework.Content.StringReader`, `…Texture2DReader`, `…Int32Reader`, …,
    `:24-112`) and `typeof(X).FullName + ", " + _assemblyName` for `EffectReader` (`:64`),
    `ExternalReferenceReader`, `IndexBufferReader`, `SpriteFontReader` (`:99`), where `_assemblyName`
    is `MonoGame.Framework, Version=3.8.3.1, Culture=neutral, PublicKeyToken=null` (built 3.8.6.1 DLL;
    note **3.8.3.1**, not 3.8.6.1). Generic keys embed `System.Private.CoreLib` type-argument names.
  * In the PC content only **10 bare primitive reader strings** match a key
    (`StringReader` 2,240, `Int32Reader` 63, `BooleanReader` 37, `RectangleReader` 33, `CharReader` 25,
    `Vector3Reader` 25, `SingleReader` 20, `PointReader` 10, `Vector2Reader` 5, `DoubleReader` 3 —
    2,461 of 6,584 entries). **0 of the 3,550 primary reader strings match** (all are XNA-qualified,
    `MonoGame.Framework 3.8.0.1641`-qualified, generic, or third-party `xTile`/`BmFont`), so every file
    creates its primary reader through reflection in stock 3.8.6.1.
  * `PrepareType` was simulated against all 333 distinct strings: it produces well-formed type names
    for all of them (verified in scratch). On a JIT runtime this path works (that is how the game runs
    on PC today). On Mono full-AOT + trimming it is the main risk (§5.2): `Type.GetType` for constructed
    generics (`DictionaryReader`2[[…]]`, `ReflectiveReader`1[[…]], `EnumReader`1[[…]],
    `NullableReader`1[[…]]`, `ListReader`1[[…]], `ArrayReader`1[[…]]`), reflection constructor
    invocation, and `ReflectiveReader<T>` property/field setters (`ReflectiveReader.cs:52-84`,
    `:146-153`, `:189-209`) all require preserved metadata and AOT-compiled instantiations.

### 2.5 Texture formats

All **1,019** primary `Texture2D` XNBs report `SurfaceFormat.Color` (`0`); the 25 `SpriteFont` XNBs
embed their texture with the same reader. No DXT/S3TC/Bgr565/Alpha8/etc. appear in vanilla content,
so `Texture2DReader`'s DXT decompression fallbacks (`Texture2DReader.cs:41-65`) are never exercised and
`SupportsDxt1`/`SupportsS3tc` (reported `true` by `MGG_Vulkan.cpp:1719-1720`) are irrelevant here.

---

## 3. Effects: the three files in `Content/Effects/`

| File | Size | Header | Reader string | Payload | Status |
|---|---:|---|---|---|---|
| `Effects/ShadowRemoveMG3.8.0.xnb` | 707 B | `XNB`, platform `d`, v5, flags `0x00`, 1 reader, 0 shared, primary index 1 | `Microsoft.Xna.Framework.Content.EffectReader, MonoGame.Framework, Version=3.8.0.1641, Culture=neutral, PublicKeyToken=null` | EffectReader int32 `dataSize=563`; `MGFX` **v9**, profile **0** (OpenGL), effectKey `0xDB2B1159`; 0 constant buffers, 1 **pixel-only** shader (495 B GLSL, inline in MGFX v9), sampler `ps_s0` (2D, slot 0), 1 parameter `Texture2D s`, technique `Technique1`, pass `Pass1` (`vs=255` none, `ps=0`, no state objects) | **live** — loaded by `CraneGame` |
| `Effects/ShadowRemove.xnb` | 462 B (654 B decompressed) | `XNB`, platform `w`, v5, flags `0x81` (HiDef+LZX) | `Microsoft.Xna.Framework.Content.EffectReader, Microsoft.Xna.Framework.Graphics, Version=4.0.0.0, Culture=neutral, PublicKeyToken=842cf8be1de50553` (XNA 4.0) | EffectReader `dataSize=496`; payload does **not** start with `MGFX` (`3F 0B 3F 3F …`; XNA-era effect data) | **dead** legacy; no DLL reference |
| `Effects/ShadowRemove.mgfxo` | 962 B | raw MGFX file (not XNB) | — | `MGFX` **v8**, profile **0** (OpenGL), GLSL text includes `removeShadowFlag` uniform (`uniform vec4 ps_uniforms_vec4[1]`), discard/alpha-editor logic, `Technique1`/`Pass2` | **dead** legacy; no DLL reference |

No stock-effect XNB assets exist in `Content/` (no `SpriteEffect.xnb`, `BasicEffect.xnb`, …).

### 3.1 What `ShadowRemoveMG3.8.0.xnb` does

The embedded GLSL (recovered from the payload) is a sprite pixel shader:

```glsl
#ifdef GL_ES
precision mediump float;
precision mediump int;
#endif
const vec4 ps_c0 = vec4(-0.8, 0.0, 0.0, 0.0);
vec4 ps_r0; vec4 ps_r1;
uniform sampler2D ps_s0;
varying vec4 vFrontColor;   // SpriteBatch vertex color
varying vec4 vTexCoord0;
void main()
{
    ps_r0 = texture2D(ps_s0, ps_t0.xy);
    ps_r1.w = ps_r0.w + ps_c0.x;                      // alpha - 0.8
    ps_r0.w = ((ps_r1.w >= 0.0) ? ps_r0.w : ps_c0.y); // keep alpha, else 0.0
    ps_r0 = ps_r0 * ps_v0;                            // * vertex color
    ps_oC0 = ps_r0;
}
```

i.e. **texture alpha below 0.8 becomes 0** (removing the soft baked shadows from the crane-game art),
then normal vertex-color multiply. There are no uniforms set by game code (see below); the threshold
`-0.8` is a compile-time constant in this build.

### 3.2 Where the game uses it (IL evidence, `Stardew Valley.dll` 1.6.15.24356)

* The **only** user string in the whole DLL containing `ShadowRemove` (or `Effects\`) is
  `0x70048EC9: Effects\ShadowRemoveMG3.8.0`.
* `StardewValley.Minigames.CraneGame::.ctor` (IL):
  `ldsfld content; ldstr "Effects\ShadowRemoveMG3.8.0"; callvirt LocalizedContentManager::Load<Effect>; stfld _effect`
  — unconditional, first thing after `base()`/music calls. The class has field `Effect _effect`.
* `StardewValley.Minigames.CraneGame::draw` (IL):
  `… ldsfld BlendState::AlphaBlend; ldsfld SamplerState::PointClamp; ldfld _effect; callvirt SpriteBatch::Begin; … callvirt SpriteBatch::End`.
* No other method touches `_effect`; the strings `removeShadowFlag`, `Parameters`, `Technique` do not
  appear as user strings in game code. The game never sets effect parameters.

Consequences for the port: `CraneGame` is the Desert Festival crane minigame. If the effect fails to
load, `CraneGame::.ctor` throws and the minigame cannot start (it is not loaded at game boot; it is
constructed when the minigame begins). If the effect draws with no shadow removal, the minigame still
runs (visual difference: baked shadows visible).

---

## 4. DesktopVK (MonoGame 3.8.6.1) effect pipeline — exact findings

### 4.1 Stock effects embedded in `mgruntime`

* `MGG_Vulkan.cpp:9-14` includes six generated headers: `AlphaTestEffect.vk.mgfxo.h`,
  `BasicEffect.vk.mgfxo.h`, `DualTextureEffect.vk.mgfxo.h`, `EnvironmentMapEffect.vk.mgfxo.h`,
  `SkinnedEffect.vk.mgfxo.h`, `SpriteEffect.vk.mgfxo.h`. In `native/mgruntime` these are generated at
  build time by pinned `dotnet-mgfxc 3.8.6.1` → `mgfxc <fx> <out> /Profile:Vulkan`
  (`native/mgruntime/build.sh:268-283`); current outputs exist in
  `native/mgruntime/build/src/MonoGame-3.8.6.1/native/monogame/vulkan/` (e.g. `SpriteEffect.vk.mgfxo.h`
  holds a 2,688-byte `MGFX v11 profile 80` array; `BasicEffect.vk.mgfxo.h` 574,984 B of text).
* `native/monogame/include/mg_effect.h:10-40` defines `MGG_EffectResource_GetBytecode(const char* name, …)`
  which `strcmp`s against exactly the six names `"AlphaTestEffect"`, `"BasicEffect"`,
  `"DualTextureEffect"`, `"EnvironmentMapEffect"`, `"SkinnedEffect"`, `"SpriteEffect"` and returns the
  embedded Vulkan bytecode.
* Managed side: `EffectResource.Native.cs:13-28` holds those six string constants and calls
  `MGG.EffectResource_GetBytecode(name, …)`; `EffectResource.cs:15-20` exposes static
  `EffectResource.{AlphaTest,Basic,DualTexture,EnvironmentMap,Skinned,Sprite}Effect`;
  each stock effect class passes that bytecode to `Effect`'s constructor
  (`SpriteEffect.cs:23`, `BasicEffect.cs:346`, `AlphaTestEffect.cs:262`, `DualTextureEffect.cs:238`,
  `EnvironmentMapEffect.cs:363`, `SkinnedEffect.cs:385`).
* **Resolution is by managed class, not by asset name.** `EffectReader` (`EffectReader.cs:16-25`) reads
  `int32 dataSize` + raw bytes and calls `new Effect(GetGraphicsDevice(), data, 0, dataSize)`. There is
  no check of `input.AssetName` and no substitution table anywhere in `Content/` or `Effect.cs`. So
  loading an XNB named e.g. `Effects/SpriteEffect` would **not** substitute the embedded stock effect;
  it parses the XNB payload and fails the header checks like any other effect. (Stardew never loads
  such an asset; `SpriteBatch` gets `SpriteEffect` from its own `new SpriteEffect(graphicsDevice)`,
  `SpriteBatch.cs:58-59`.)

### 4.2 Can DesktopVK load the PC `Effects/*.xnb` at runtime? No.

1. `ContentManager.GetContentReaderFromXnb` (`ContentManager.cs:491-543`) accepts platform `d`/`w`,
   version 5, flags `0x00`/`0x81`; `EffectReader.Read` is reached and calls `new Effect(...)`.
2. `Effect` reads the 10-byte header (`ReadHeader`, `Effect.cs:164-184`: 4-byte `MGFX`, version byte,
   profile byte, 4-byte effect key) and checks, in this order:
   * signature `MGFX` (`:173-174`) — `ShadowRemove.xnb` fails here
     (`"This does not appear to be a MonoGame MGFX file!"`);
   * `Version >= MGFXMinVersion (10)` and `<= MGFXVersion (11)` (`:32,38,175-178`) — the live PC asset
     is **v9** → throws `"This MGFX effect is for an older release of MonoGame and needs to be
     rebuilt."`;
   * `Profile == Shader.Profile` (`:180-181`) — `Shader.Profile` is `PlatformProfile()` →
     `GraphicsDevice.ShaderProfile` (`Shader.Native.cs:18-21`) ← `caps.ShaderProfile` set in
     `MGG_Vulkan.cpp:1733` to **80** (`ShaderProfile.Vulkan` has `("Vulkan", 80)`,
     `ShaderProfile.Vulkan.cs:19-22`; OpenGL is 0, DirectX_11 is 1, DirectX_12 is 2) → even a v10/11
     OpenGL effect throws `"This MGFX effect was built for a different platform!"`.
3. If the checks passed, `Effect.ReadEffect` reads each `Shader` blob (`Effect.cs:312-315`,
   `Shader.cs:104-171`) and `Shader.PlatformConstruct` calls `MGG.Shader_Create(device, stage, bytecode,
   length)` (`Shader.Native.cs:23-27`). `MGG_Shader_Create` (`MGG_Vulkan.cpp:5674-5710`) parses the
   **Vulkan layout header** (uniform count, slot bitmasks, 16 texture types, `VkDescriptorSetLayoutBinding[]`)
   generated by `ShaderProfile.Vulkan.cs:511-596`, then calls `vkCreateShaderModule` on the remaining
   bytes as **SPIR-V** (`-fvk-t-shift 32`/`-fvk-s-shift 32` bindings, DXC `-spirv`). A GLSL/GLES blob
   cannot be consumed.
4. The thrown exception is a raw `System.Exception` from `ReadHeader`; `ContentManager.ReadAsset` only
   catches `ContentLoadException` (`ContentManager.cs:453-481`), so it propagates out of
   `content.Load<Effect>(...)` and aborts `CraneGame::.ctor`.

### 4.3 What rebuild/replacement requires

**A. Rebuilt `.fx` → Vulkan MGFX (recommended, no code patch).**
No `.fx` sources ship with Stardew and none are needed: the semantics are fully recoverable from the
embedded GLSL (§3.1). Important detail: **compile a pixel-shader-only effect.** Stardew never sets any
effect parameter, and a custom effect passed to `SpriteBatch.Begin` does not get its
`MatrixTransform` updated — `SpriteBatch.Begin` only sets `_spriteEffect.TransformMatrix = transformMatrix`
for the built-in `SpriteEffect` (`SpriteBatch.cs:99-100`), then `Setup()` applies that pass
(`:128-137`). During `End()`/flush with a custom effect, `SpriteBatcher.FlushVertexArray` calls only
`effect.CurrentTechnique.Passes[i].Apply()` (`SpriteBatcher.cs:250-255`), and `EffectPass.Apply`
touches the vertex shader only when `_vertexShader != null` (`EffectPass.cs:76-118`). So a PS-only
pass leaves the device's vertex shader + constant buffer at `SpriteEffect`'s VS, which is exactly how
the PC effect works (MGFX v9 pass had `vs = 255`). A full VS+PS clone would add a `MatrixTransform`
cbuffer that the game never fills (defaults to zeros in our test compile) and would render nothing.

Reconstructed `.fx` (compiled and verified in this audit):

```hlsl
// ShadowRemove.fx — reconstruction of Stardew Valley's Effects/ShadowRemoveMG3.8.0 (no source ships).
#include "Macros.fxh"            // MonoGame 3.8.6.1 Platform/Graphics/Effect/Resources/Macros.fxh
DECLARE_TEXTURE(Texture, 0);
struct VSOutput
{
    float4 position : SV_Position;
    float4 color    : COLOR0;
    float2 texCoord : TEXCOORD0;
};
float4 ShadowRemovePixelShader(VSOutput input) : SV_Target0
{
    float4 texColor = SAMPLE_TEXTURE(Texture, input.texCoord);
    texColor.a = (texColor.a >= 0.8) ? texColor.a : 0.0;
    return texColor * input.color;
}
technique Technique1 { pass Pass1 { PixelShader = compile ps_6_0 ShadowRemovePixelShader(); } }
```

Compile command (pinned tool already cached by `native/mgruntime`; run from a neutral directory so the
MGFX v11 `SourceFile` string does not embed a build path):

```
dotnet native/mgruntime/.cache/tools/mgfxc/.store/dotnet-mgfxc/3.8.6.1/dotnet-mgfxc/3.8.6.1/tools/net8.0/any/mgfxc.dll \
       ShadowRemove.fx ShadowRemove.vk.mgfxo /Profile:Vulkan
```

Observed result: `ShadowRemove.vk.mgfxo` **1,345 B**, header `4D 47 46 58 0B 50 09 F8 54 67` =
`MGFX` v11, profile 80 (0x50), effectKey `0x6754F809`; 0 constant buffers; 1 shader `isVertex=false`
(entry `ShadowRemovePixelShader`, 1,112 B payload = Vulkan layout header + SPIR-V); sampler
`TextureSampler`→param 0; parameter `Texture` (Object/Texture2D); technique `Technique1`, pass `Pass1`,
**vsIndex = -1, psIndex = 0**; tail `MGFX`. (For comparison, compiling a VS+PS clone gives 2,783 B with
a 64-byte `_MG_Globals` cbuffer and `vsIndex = 1` — not usable as explained above. `/Profile:OpenGL`
on the same `.fx` gives MGFX v11 profile 0, 1,805 B.)

**B. Wrap into an XNB (no LZX encoder needed).** MonoGame's `ContentManager` accepts uncompressed XNB
(`flags & 0xC0 == 0`): header is 10 bytes; payload layout for an Effect asset is
`7bit readerCount(1) | 7bit len + UTF8 reader string | int32 readerVersion(0) | 7bit sharedResources(0) |
7bit primaryReaderIndex(1) | int32 effectDataSize | MGFX bytes`. Use platform byte `w` (passes both
3.8.0.1641 and 3.8.6.1) and flags `0x01` (HiDef, uncompressed). Reader string: use the exact
3.8.6.1 `typeCreators` key `Microsoft.Xna.Framework.Content.EffectReader, MonoGame.Framework,
Version=3.8.3.1, Culture=neutral, PublicKeyToken=null` — it hits the fast path on the DesktopVK
build with no reflection (on a JIT 3.8.0 PC runtime the same string still resolves: `PrepareType`
reduces it to `…EffectReader, MonoGame.Framework` and `Type.GetType` succeeds). The shipped file's
string (`Version=3.8.0.1641`) would also work, but only through the reflection path we want to avoid
on AOT.

Verified in scratch: rebuilt XNB = **1,486 B** (`58 4E 42 77 05 01 CE 05 00 00 …`), MD5
`3055C5FE595FA4903E121D007C3F3CDE`; `xnb-scan inspect` reports `dataSize=1345 signature=MGFX
MGFX version=11 profile=80 (Vulkan) effectKey=0x6754F809 loadableByDesktopVk3861=True`.
Overlay path: `Content/Effects/ShadowRemoveMG3.8.0.xnb`; update `ContentHashes.json`
(`Effects/ShadowRemoveMG3.8.0.xnb`: old MD5 `6B7EB4622EB9FFC86CD80AAFA1DE0987` → new MD5). Stardew's
`LocalizedContentManager` loads `ContentHashes.json` and uses it in `DoesAssetExist`
(`_manifest.Contains(...)`); hash values are not checked on the `Load<T>` path we inspected, but the
manifest should still be refreshed to match the overlay (existing repo convention).

**C. Sidecar / ContentManager override (alternative, code patch).** MonoGame has no `.mgfxo` sidecar
lookup. To keep the original XNB untouched, intercept `LocalizedContentManager.Load<T>` / hook
`ContentManager.ReadAsset<Effect>` (e.g. via the existing managed patch layer or SMAPI content API)
and return `new Effect(GraphicsDevice, File.ReadAllBytes("ShadowRemove.vk.mgfxo"))` when the asset name
is `Effects\ShadowRemoveMG3.8.0`. This avoids XNB writing and manifest edits but needs a patch and a
graphics-device handle at load time; useful if other effects later exist.

**D. Fallback / temporary options.** (i) Wrap the **stock Vulkan `SpriteEffect` bytecode** (extract the
2,688-byte array from `SpriteEffect.vk.mgfxo.h`, already `MGFX v11 profile 80`) in an XNB with the same
name: works with zero shader compilation, at the cost of visible baked shadows in the crane game.
(ii) IL-patch `CraneGame::.ctor` to skip the load and `CraneGame::draw` to pass `effect: null`
(default `SpriteEffect`), equivalent visual fallback with no asset change. Both are acceptable bridge
options until the rebuilt effect is verified on NVK.

**E. Unverified (must be checked on NeXium/hardware).** The PS-only SPIR-V was compiled without the
`SpriteEffect` VS in the same file; interface matching relies on DXC assigning the same input
locations/semantics (`SV_Position` builtin, `COLOR0`→location 0, `TEXCOORD0`→location 1) as
`SpriteEffect`'s VS. Verify by drawing with `SpriteBatch.Begin(effect: rebuiltEffect)` in the
stock-effect smoke rung; if the PS-only link fails on NVK, compile a variant whose VS is
`SpriteEffect`'s VS with `MatrixTransform` sourced from the SpriteEffect cbuffer (not available) or
patch the game to pass the projection matrix; check before relying on it.

---

## 5. Other XNB content types: DesktopVK 3.8.6.1 compatibility risk table

### 5.1 Content-type compatibility

| Content / reader | Files (primary / table entries) | MonoGame 3.8.6.1 reader behaviour (evidence) | Verdict |
|---|---:|---|---|
| Container (XNB v5, platform `w`/`d`, flags `0x81` LZX) | 3,541 files | platform list incl. `w`, `d`, `V` (`ContentManager.cs:37-72`); v4/5 (`:510`); LZX → `LzxDecoderStream` window 16 (`:524-528`, `LzxDecoderStream.cs:18,65`) | **OK** — all 3,541 decompressed and parsed cleanly; PC LZX is raw-Chunked LZX, no platform quirks |
| Uncompressed XNB (`0x01`/`0x00`) | 9 files | direct stream (`ContentManager.cs:534-537`) | **OK** |
| `Texture2DReader` (all `Color` RGBA8) | 1,019 / 1,044 | reads format/width/height/levels (`Texture2DReader.cs:25-28`), uploads via `Texture2D.SetData` → `MGG` texture | **OK** (NVK R8G8B8A8_UNORM; DXT fallbacks unused) |
| `SpriteFontReader` (+ inline Texture2D + List<Rectangle>/List<char>/List<Vector3>) | 25 / 25 (+ support readers) | `SpriteFontReader.cs:41-47` reads `ReadObject<Texture2D>()`, glyph/cropping/charMap lists, kerning; generics are pre-registered (`ContentTypeReaderManager.cs:71-89`) except assembly-qualified XNA strings → reflection path | **OK with AOT reader fix** (register `SpriteFontReader` & co. strings via `AddTypeCreator`) |
| `DictionaryReader`2 (`String→String` 2,154, `Int32→String` 25, `String→GameData` 34) | 2,213 / 2,256 | `DictionaryReader.Read` reads count + key/value via `ReadObject`; generic reader type constructed by `Type.GetType` from string | **OK with AOT work** — generic instantiation must be AOT-compiled; `StringReader` fast path matches |
| `ListReader`1, `EnumReader`1, `NullableReader`1, `ArrayReader`1 | 25 / 394 (combined) | generic readers via reflection; element types are primitives or `StardewValley.GameData` enums/classes | **OK with AOT work** — value-type instantiations (`NullableReader<int>`, `ListReader<Vector3>`, `EnumReader<Season>`) need explicit AOT instantiation |
| `ReflectiveReader`1 (`StardewValley.GameData` classes; 182 entries, 139 distinct) | 2 / 182 | `Initialize` reflects `GetAllProperties`/`GetAllFields`/`GetDefaultConstructor` (`ReflectiveReader.cs:52-84`); `Read` invokes ctor and property/field setters (`:146-153, :189-209`) | **Needs work on AOT** — preserve metadata for all `StardewValley.GameData` types, AOT-compile getters/setters/ctors, no ILLink trimming; test `GarbageCans.xnb`/`Weddings.xnb` and Data/* |
| `xTile.Pipeline.TideReader` (Maps) | 259 / 259 | reader lives in shipped `xTile.dll` 1.0.0.0 (35 types/380 methods, references `MonoGame.Framework 3.8.0.1641` + System.Runtime 6.0); resolved as `xTile.Pipeline.TideReader, xTile` | **Needs work** — AOT-compile & ship `xTile.dll`, register `AddTypeCreator("xTile.Pipeline.TideReader, xTile", () => new xTile.Pipeline.TideReader())` |
| `BmFont.XmlSourceReader` (CJK/Russian fonts) | 5 / 5 | `BmFont.dll` 1.0.0.0 (10 types/96 methods) references `System.Xml.XmlSerializer 6.0.0.0` + MonoGame 3.8.0.1641; reader reads an XML string from the XNB (`XmlSourceReader::Read` → `XmlSource`); `XmlSerializer` on full-AOT Mono is a known risk | **Needs work** — AOT `BmFont.dll`, verify XmlSerializer path or pre-generate serializer / replace reader |
| `EffectReader` (PC assets) | 2 / 2 | MGFX header check fails for v9/profile 0 (see §4.2) | **Needs work (rebuilt effect)** — only `ShadowRemoveMG3.8.0.xnb` is live (§3.2, §4.3) |
| `SoundEffectReader` | 0 / 0 | `SoundEffectReader.cs:38-51` (WAVEFORMATEX + PCM/XACT ADPCM) exists on Native (`SoundEffect.Native.cs`) | **N/A** (not in Stardew content; audio is XACT) |
| `SongReader` / `MediaPlayer` | 0 / 0 | `SongReader.cs:17-30` resolves a path and builds `Song`; Native implements `Song` via `MGM.Song_Create` (minimp3/minivorbis decoders, `MGM.cpp:22-29`) and `MediaPlayer.Native.cs:116-123`; no WMA support | **N/A for Stardew** (0 Song XNBs, no `Microsoft.Xna.Framework.Media.*` member refs in `Stardew Valley.dll`) |
| `VideoReader` / `VideoPlayer` | 0 / 0 | `VideoReader.cs:16-33`; Native video decoder is a stub returning `nullptr` (`MGM.cpp:490-533`; `Video.Native.cs:20-26` "untested and speculative") | **Unsupported** on DesktopVK, but **N/A for Stardew** (no Video XNBs, no Media refs) |
| `ModelReader`, `Texture3D/Cube`, `EffectMaterial`, etc. | 0 / 0 | readers exist | **N/A** |

### 5.2 Cross-cutting / adjacent risks found

1. **AOT reader activation (applies to all 3,550 files)** — see §2.4. Concrete mitigation: generate a
   registration file from the scan JSON with
   `ContentTypeReaderManager.AddTypeCreator("<exact original reader string>", () => new …Reader())` for
   all 333 distinct strings (the 3,550-file JSON has them; generic ones included, e.g.
   `() => new DictionaryReader<string, AudioCueData>()`, `() => new ReflectiveReader<GarbageCanData>()`),
   which both bypasses `Type.GetType`/reflection-ctor and forces the needed generic instantiations
   into the AOT compile. Keep `MonoGame.Framework.dll` untrimmed (or preserve all content readers +
   `StardewValley.GameData` + `xTile` + `BmFont` metadata). Then test on device.
2. **`OggStreamSoundEffect` API drift** — `Stardew Valley.dll` has a MemberRef to
   `Microsoft.Xna.Framework.Audio.OggStreamSoundEffect::.ctor` in
   `StardewValley.Audio.AudioCueModificationManager::ApplyCueModification` (plus
   `SoundEffect::FromStream`). That type exists in MonoGame 3.8.0.1641 (`Audio/OggStreamSoundEffect.cs`,
   `#if DESKTOPGL`, NVorbis) but is **absent from 3.8.6.1** (`MonoGame.Framework/Audio/` has no such
   file). Under PC runtimes it is only hit when a mod injects an `.ogg` cue; under static AOT a missing
   TypeRef in a patched method usually fails at AOT time unless the method is excluded/stubbed or the
   class is reintroduced (or the method patched to fall back to `SoundEffect.FromStream`).
3. **Audio playback (XACT)** — Stardew uses `AudioEngine`, `WaveBank`, `SoundBank`, `Cue`
   (`Audio/Xact/*` managed code in 3.8.6.1). `WaveBank::.ctor(string,string)` (non-streaming; confirmed
   by MemberRef signature) parses the `.xwb` into `SoundEffect`s (`WaveBank.cs:189-276`). Streaming
   wave banks call `PlatformCreateStream`, which throws `NotSupportedException` on Native
   (`Platform/Native/WaveBank.Native.cs:9-15`; `WaveBank.cs:356-375`) — Stardew's `Wave Bank.xwb` is
   460 MB (in-memory bank path), `Wave Bank(1.4).xwb` 37 MB; `Sound Bank.xsb` 32 KB; XACT works only if
   FAudio voices + memory budget hold (not exercised by the smoke NRO yet; flag for the audio rung).
   `WaveBank.Default.cs` (`Platform/Audio/Xact/`) is the same throwing stub for other non-DX platforms.
4. **ContentHashes.json** — 3,560 entries; refresh MD5 for any overlaid file.
5. **DesktopVK thread-safety** (from `monogame-vulkan.md`, issue #9002): loading `Texture2D`/shader off
   the main thread is unsupported; Stardew loads content on the main thread in `LoadContent`, but
   verify SMAPI/mod async loads.

---

## 6. Concrete plan for effects on DesktopVK

1. **Add the reconstructed PS-only `ShadowRemove.fx`** (text in §4.3) to the port's content/tooling
   side (it is our own reconstruction, not game content) and compile it with pinned `mgfxc 3.8.6.1`
   `/Profile:Vulkan` → `ShadowRemove.vk.mgfxo` (1,345 B; check the `SourceFile` string is relative).
2. **Wrap into an uncompressed XNB** (`ShadowRemoveMG3.8.0.xnb` replacement, §4.3.B): platform `w`,
   flags `0x01`, reader string `Microsoft.Xna.Framework.Content.EffectReader, MonoGame.Framework,
   Version=3.8.3.1, Culture=neutral, PublicKeyToken=null`, payload `[1][len+reader][0][0][1][int32
   1345][mgfxo]` → 1,486 B; verify with `xnb-scan inspect` (`loadableByDesktopVk3861=True`).
3. **Overlay** `Content/Effects/ShadowRemoveMG3.8.0.xnb` in the packaged content overlay and update
   `ContentHashes.json` for that path (MD5 `6B7EB4622EB9FFC86CD80AAFA1DE0987` → new MD5).
4. **Verify on NVK** (NeXium or hardware): enter the crane minigame (or a SpriteBatch test with the
   rebuilt effect as `effect:` parameter and `SamplerState.PointClamp`, `BlendState.AlphaBlend`); check
   (a) pipeline creation/SPIR-V link with `SpriteEffect`'s VS, (b) shadows with alpha < 0.8 vanish and
   the scene renders at normal brightness, (c) `CraneGame::.ctor` no longer throws.
5. **Bridge if step 4 is not ready:** overlay the stock `SpriteEffect` Vulkan bytecode (2,688 B, from
   `SpriteEffect.vk.mgfxo.h`) under the same XNB name, or IL-patch `CraneGame` to skip the effect; both
   render the minigame with baked shadows visible.
6. **Keep `Effects/ShadowRemove.xnb` and `Effects/ShadowRemove.mgfxo` untouched** (dead legacy files;
   no need to convert or ship replacements). Do not copy the Switch `Effects/ShadowRemove.xnb` (LZ4)
   to this Vulkan build: it was compiled for the official Switch shader profile, not DesktopVK.

**Implementation (2026-12-24):** the reconstructed `ShadowRemove.fx` lives at
`native/monogame-compat/effects/ShadowRemove.fx`; `scripts/build_effect_overlay.sh` compiles it with
`dotnet-mgfxc 3.8.6.1 /Profile:Vulkan` (PS-only, 1,275 B MGFX v11 profile 80) and wraps it into
`native/monogame-compat/effects/overlay/Effects/ShadowRemoveMG3.8.0.xnb` (1,416 B, reader string
`…EffectReader, MonoGame.Framework, Version=3.8.3.1, …`; `xnb inspect` reports
`loadableByDesktopVk3861=True`). `stage_nsp.sh` and `stage_package.sh` merge that repo overlay
automatically before `--user-content` and refresh the overlaid MD5 in `ContentHashes.json`
(`scripts/refresh_content_hashes.py`). In-game NVK verification (step 4) is still pending.

---

## 7. Next steps / blockers for running Stardew on DesktopVK (beyond effects)

1. **Reader AOT registration** (§2.4, §5.2.1): generate `AddTypeCreator` registrations from the scan
   report (333 strings), disable ILLink trimming for the game build (or preserve all readers,
   `StardewValley.GameData`, `xTile`, `BmFont`), and AOT `StardewValley.GameData.dll`, `xTile.dll`,
   `BmFont.dll`. Validate on device: a Data dictionary XNB, a `ReflectiveReader` XNB
   (`Data/GarbageCans`, `Data/Weddings`), a Map (`xTile.Pipeline.TideReader`), a CJK font
   (`BmFont.XmlSourceReader`), and a SpriteFont.
2. **Re-run the AOT smoke with real content**: `SpriteBatch` + stock Vulkan effect pipeline (rung 2 in
   `monogame-mgruntime-build.md`), then a Texture2D load via `ContentManager` from PC `Content/`.
3. **Audio rung**: XACT `AudioEngine`/`WaveBank`(460 MB in-memory)/`SoundBank` through FAudio; apply
   terrabuilder `nx_audio.c` wraps; watch memory (full-memory heap on hardware was ~1.5 GB in the smoke
   log) and `OggStreamSoundEffect` drift (§5.2.2).
4. **Managed patch layer**: `CraneGame` effect override alternative if the XNB overlay route is not
   wanted; `LocalizedContentManager`/`ContentHashes` handling for overlays.
5. **Mods**: mod XNBs compiled for DesktopGL (`EffectReader` with OpenGL MGFX) will fail identically
   unless rebuilt for `/Profile:Vulkan`; any mod `Effect` must be offered Vulkan bytecode (FMOD/other
   XNBs are out of scope here).
6. **Attribution**: `src/StardewMAPI.Nx.Xnb/LzxDecoder.cs` is adapted from MonoGame 3.8.6.1's
   `LzxDecoder.cs` (dual LGPL-2.1 / MS-PL, derived from libmspack; copyright header retained in the
   file). The coordinator should add the corresponding entry to `THIRD_PARTY_NOTICES.md` (not touched
   by this task).

---

## 8. Tooling added

`src/StardewMAPI.Nx.Xnb/` (library, `net11.0`, nullable, `TreatWarningsAsErrors`, source-generated
JSON via `XnbJsonContext`):

| File | Purpose |
|---|---|
| `XnbHeader.cs` | `XnbHeader.Parse` (platform, version, flags, LZX/LZ4/size fields, flag/target helpers) |
| `LzxDecoder.cs`, `XnbPayloadDecompressor.cs` | Managed LZX decoder (window 16) with MonoGame-compatible chunk framing; raw LZ4 block decoder (XNB LZ4) |
| `XnbTypeNames.cs`, `XnbDocument.cs` | Payload reader (`7bit` ints/strings), reader table + primary reader, `Texture2D` header (format/w/h/levels), `Effect` payload → `MgfxHeader`; `Result<T>` error handling |
| `MgfxHeader.cs` | MGFX v11-header (signature/version/profile/effectKey) parsing plus `IsLoadableByDesktopVk3861` (v10–11, profile 80) |
| `XnbContentReport.cs`, `XnbContentScanner.cs` | Recursive `*.xnb` scan → counts (platforms, versions, flags, reader strings/type names/assemblies, primary readers, texture formats), per-effect reports, failures |
| `Cli/CliApp.cs` | `scan <content-dir> [--json <report.json>]`, `inspect <xnb-file> [--json]`, `version` |

Commands used for the audit:

```powershell
dotnet run --project src\StardewMAPI.Nx.Xnb\Cli -- scan "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Content" --json out.json
dotnet run --project src\StardewMAPI.Nx.Xnb\Cli -- inspect "C:\...\Content\Effects\ShadowRemoveMG3.8.0.xnb"
```

Tests: `tests/StardewMAPI.Nx.Xnb.Tests/` (xUnit; synthetic fixtures only, no game data): header parsing,
document parsing for Texture2D/SpriteFont-like/Effect payloads, MGFX loadability rules, LZX round-trip
over 1–3 chunks incl. odd lengths and 0xFF frame headers, LZ4 literal/match/overlap/error paths, type
name/assembly parsing, scanner aggregation/JSON, CLI exit codes/outputs. `dotnet test` → **70 passed,
0 failed**, Debug and Release; Release build 0 warnings.

---

## 9. Evidence index

| Claim | Evidence |
|---|---|
| PC inventory numbers (3,550 XNB, 0 failures, reader tables, assemblies, texture formats, effects) | new `xnb-scan scan` JSON produced by `src/StardewMAPI.Nx.Xnb` (reproducible with command in §1) |
| XNB header acceptance / LZX/LZ4 / platforms | `MonoGame-3.8.6.1/MonoGame.Framework/Content/ContentManager.cs:37-72, 423-543`; `Utilities/LzxStream/LzxDecoderStream.cs:18,65`; `Content/LzxDecoder.cs` |
| `EffectReader` reads payload directly, no substitution | `MonoGame.Framework/Content/ContentReaders/EffectReader.cs:16-25` |
| MGFX header layout / version / profile checks | `MonoGame.Framework/Graphics/Effect/Effect.cs:17-45, 112-162, 164-184`; `MonoGame.Framework/Graphics/Shader/Shader.cs:85, 104-171` |
| DesktopVK shader profile = 80; caps | `native/monogame/vulkan/MGG_Vulkan.cpp:1702-1733`; `Platform/Native/GraphicsDevice.Native.cs:30-33,64`; `Platform/Native/Shader.Native.cs:18-27` |
| Vulkan MGFX format + stock bytecode | `Tools/MonoGame.Effect.Compiler/Effect/ShaderProfile.Vulkan.cs:19-22, 30-43, 511-596`; `ShaderProfile.cs:81-88`; `ShaderProfile.OpenGL.cs:18-19`; `ShaderProfile.DirectX11.cs:18-19`; `EffectObject.writer.cs:15-16, 53-62, 164-175`; `native/monogame/include/mg_effect.h:10-40`; `MGG_Vulkan.cpp:9-14, 5674-5710`; `Platform/Native/EffectResource.Native.cs:13-28`; `Graphics/Effect/EffectResource.cs:15-20`; stock bytecode cached in `native/mgruntime/build/src/MonoGame-3.8.6.1/native/monogame/vulkan/*.vk.mgfxo.h` (SpriteEffect = 2,688 B `MGFX v11 profile 80`) |
| PS-only custom effect works via SpriteEffect VS | `Graphics/SpriteBatch.cs:58-59, 99-100, 125, 136`; `Graphics/SpriteBatcher.cs:152-155, 250-255`; `Graphics/Effect/EffectPass.cs:76-118` |
| Stardew game code | `StardewValley.Minigames.CraneGame::.ctor` (`ldstr 0x70048EC9 "Effects\ShadowRemoveMG3.8.0"`, `LocalizedContentManager::Load<Effect>`, `stfld _effect`), `CraneGame::draw` (`SpriteBatch::Begin` with `_effect`); only `ShadowRemove` user string in the DLL |
| PC effect payload details | `ShadowRemoveMG3.8.0.xnb` parsed: MGFX v9 profile 0, GLSL 495 B; `ShadowRemove.mgfxo` MGFX v8 profile 0 GLSL with `removeShadowFlag`; `ShadowRemove.xnb` MGFX-less payload |
| Reader table / reflection path / typeCreators / PrepareType | `MonoGame.Framework/Content/ContentTypeReaderManager.cs:24-114, 138-243, 253-279, 292-296`; 3.8.0.1641 variant (`dd3a5f8`) has the same `PrepareType` design; built 3.8.6.1 assembly name `MonoGame.Framework, Version=3.8.3.1` |
| ReflectiveReader / SpriteFont / Sound / Song / Video readers | `Content/ContentReaders/ReflectiveReader.cs:52-84, 146-153, 189-209`; `SpriteFontReader.cs:41-47`; `Texture2DReader.cs:25-28, 41-65`; `SoundEffectReader.cs:38-51`; `SongReader.cs:17-30`; `VideoReader.cs:16-33` |
| Native media/video/audio state | `Platform/Native/Song.Native.cs:20-28`; `Platform/Native/MediaPlayer.Native.cs:116-123`; `native/monogame/common/MGM.cpp:22-29, 490-533`; `Platform/Native/Video.Native.cs:20-26`; `Audio/Xact/WaveBank.cs:189-276, 356-375`; `Platform/Native/WaveBank.Native.cs:9-15` |
| Stardew audio / Ogg drift | `Stardew Valley.dll` MemberRefs to `AudioEngine`, `WaveBank(string,string)`, `SoundBank`, `Cue`, `OggStreamSoundEffect::.ctor` (in `AudioCueModificationManager::ApplyCueModification`); 3.8.0.1641 `Audio/OggStreamSoundEffect.cs` (`#if DESKTOPGL`, NVorbis) exists at `dd3a5f8`, absent in 3.8.6.1 |
| Fonts / maps readers | scan primary list; `xTile.dll` (35 types, refs MonoGame.Framework 3.8.0.1641, System.Runtime 6.0), `BmFont.dll` (10 types, refs `System.Xml.XmlSerializer 6.0.0.0`, MonoGame 3.8.0.1641), `BmFont.XmlSourceReader::Read` reads a string → `BmFont.XmlSource` |
| PC hashes / manifest | `ContentHashes.json`: `Effects/ShadowRemoveMG3.8.0.xnb = 6B7EB4622EB9FFC86CD80AAFA1DE0987`, `Effects/ShadowRemove.xnb = 9941BEDAA13194C837FCD9F8001287B1`, `Effects/ShadowRemove.mgfxo = E622AC0DB09A26B90A8DDCEA91F9D4AE`; `LocalizedContentManager::PlatformEnsureManifestInitialized` / `DoesAssetExist` (`_manifest.Contains`) |
| Rebuilt effect proof | `mgfxc 3.8.6.1 /Profile:Vulkan` on reconstructed PS-only `.fx` → 1,345 B `MGFX v11 profile 80`; wrapped uncompressed XNB 1,486 B → `xnb-scan inspect` `loadableByDesktopVk3861=True` (scratch, removed after audit) |
