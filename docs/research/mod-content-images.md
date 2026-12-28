# Mod content images: managed PNG decoder for SMAPI `ModContentManager` (NPCMapLocations 3.5.2 blocker)

**Date:** 2026-12-21
**Status:** Implemented and verified against the real desktop `Stardew Valley.dll` / no-JIT `StardewModdingAPI.dll` (4.5.2) / `SkiaSharp.dll` 2.80.0.0 / `libSkiaSharp.dll`, and ILLink + `mono-aot-cross` (mono-nx SDK net9.0-libnx) in the toolchain container. Not yet run on Switch hardware / NeXium in a full NRO (no full AOT/NRO rebuild was performed in this task; integration steps in §8).

**Update 2026-12-28:** the Switch runtime now decodes PNG through the native libpng bridge (`src/native/png_bridge.c`, linked into the launcher with `-lpng16` + portlibs zlib) straight into the pinned `Color[]`; the managed `PngDecoder` stays as the desktop/fallback decoder and for detailed malformed-input errors. Host parity: 267/267 fixture PNGs (all 22 color/depth families × filters × interlace, real `buildings.png`, trailing garbage) byte-identical to the managed decoder; 4/4 invalid fixtures rejected; the WebP bridge now also decodes straight into `Color[]` (`src/native/webp_bridge.c`). Self-check: `tests/native/content_bridges_test.c`.

Related: [`analyzer-gates.md`](analyzer-gates.md) (`MOD_CONTENT_PNG_UNSUPPORTED`), [`real-mod-test-subject.md`](real-mod-test-subject.md), [`game-patcher-v2.md`](game-patcher-v2.md), [`content-readers.md`](content-readers.md), [`native-stubs.md`](native-stubs.md), [`smapi-nojit-implementation.md`](smapi-nojit-implementation.md) §5 item 3, [`mod-bake-stage.md`](mod-bake-stage.md), [`mods-link-budget.md`](mods-link-budget.md).

---

## 1. Root cause

NPCMapLocations 3.5.2 calls `helper.ModContent.Load<Texture2D>("assets/buildings.png")` inside its `AssetRequested` handler. On desktop SMAPI 4.5.2 the `.png` branch of `ModContentManager.LoadExact<T>` is:

```csharp
// upstream/SMAPI/src/SMAPI/Framework/ContentManagers/ModContentManager.cs (unchanged by SMAPI_NO_JIT)
private IRawTextureData LoadRawImageData(FileInfo file, bool forRawData)
{
    using FileStream stream = File.OpenRead(file.FullName);
    using SKBitmap bitmap = SKBitmap.Decode(stream);
    if (bitmap is null)
        throw new InvalidDataException($"Failed to load {file.FullName}. This doesn't seem to be a valid PNG image.");
    rawPixels = SKPMColor.PreMultiply(bitmap.Pixels);
    width = bitmap.Width; height = bitmap.Height;
    // SKPMColor -> Microsoft.Xna.Framework.Color (Color.Transparent when alpha == 0)
    return new RawTextureData(width, height, pixels);   // internal record : IRawTextureData
}
```

The no-JIT SMAPI binary references **`SkiaSharp, Version=2.80.0.0, PublicKeyToken=0738eb9f132ed756`**. On the Switch build `libSkiaSharp` (the native Skia shared library) does not exist; `StardewMAPI.Nx.NativeStubs` generates 901 zero-returning C stubs for its `libSkiaSharp` P/Invokes, so `SKBitmap.Decode` returns `NULL` (or crashes in the native helper), `LoadRawImageData` throws, and `IModContentHelper.Load<Texture2D>` fails.

### 1.1 Exact SkiaSharp API surface used (Cecil scan of the real assemblies)

`StardewModdingAPI.dll` (no-JIT 4.5.2, 1,036,288 B): **one** method references SkiaSharp, `StardewModdingAPI.Framework.ContentManagers.ModContentManager::LoadRawImageData(FileInfo, Boolean)` (81 instructions), with 11 SkiaSharp instructions:

| IL call | SkiaSharp member | Managed or native? |
|---|---|---|
| `call` | `SKBitmap Decode(Stream)` | managed wrapper over `sk_codec_new_from_stream` / `sk_codec_get_pixels` (native) |
| `callvirt` | `SKColor[] SKBitmap::get_Pixels()` | managed wrapper over native `sk_bitmap_get_pixel_colors` (unpremultiplied `SKColor[]`) |
| `callvirt` | `int SKBitmap::get_Width()`, `get_Height()` | managed over native `sk_bitmap_get_info` |
| `callvirt` | `SKNativeObject::Dispose()` (on `SKBitmap`) | managed over `sk_bitmap_destructor` |
| `call` | `SKPMColor[] SKPMColor::PreMultiply(SKColor[])` | **managed wrapper over native `sk_color_premultiply_array`** |
| `call` | `SKPMColor::get_Alpha/Red/Green/Blue()` | managed bit extraction from `uint color` (0xAARRGGBB) |

`Stardew Valley.dll` 1.6.15.24356: only `StardewValley.Game1::takeMapScreenshot(GameLocation, Single, String, Action)` (417 instructions) references SkiaSharp (`SKSurface.Create`, `SKBitmap..ctor`, `SKPaint`, `SKCanvas.DrawBitmap`, `SKImage.Encode`, `SKData.SaveTo`, `SKNativeObject.Dispose`). GamePatcher pass 8 `noop-screenshot` already replaces both `takeMapScreenshot` overloads with `ldnull; ret`, so after patching **no reachable game code uses SkiaSharp** (Cecil scan of the patched game body confirms; the `SkiaSharp` assembly reference remains in metadata only).

Other game assemblies (`xTile.dll`, `TMXTile.dll`, `BmFont.dll`, `StardewValley.GameData.dll`) do **not** reference SkiaSharp (only MonoGame.Framework and BCL/`System.Xml`).

### 1.2 Desktop pixel semantics (what must be reproduced)

Desktop pipeline: `SKBitmap.Decode(stream)` → `bitmap.Pixels` (straight `SKColor[]`) → `SKPMColor.PreMultiply(...)` → `new Color(r,g,b,a)` (MonoGame `Color(byte,byte,byte,byte)` stores the four bytes as given; it does not premultiply) → `Color.Transparent` when `alpha == 0`.

Measured against the real `SkiaSharp.dll` 2.80.0.0 + `libSkiaSharp.dll` from the game folder:

* **Premultiply formula:** for all 65,536 (channel, alpha) pairs, `SKPMColor.PreMultiply` equals Skia's `SkMulDiv255Round`: `product = v*a + 128; result = (product + (product >> 8)) >> 8` (0 mismatches; alpha 0 → 0; alpha 255 → v).
* **Double conversion is lossless:** desktop does `PreMultiply(UnPreMultiply(PreMultiply(x)))`. Exhaustive check over all 65,536 premultiplied values: 0 differences, so the final desktop pixel equals a single premultiply of the decoded straight value.
* **Decode result:** `SKBitmap.Decode(stream)` yields a premultiplied platform bitmap (`Bgra8888/Premul` on Windows), and `Pixels` unpremultiplies into `SKColor`; 16-bit PNG samples are reduced to 8-bit by the high byte (`v >> 8`), and `sRGB`/`gAMA` chunks are not colour-converted (`SKBitmap.Decode(SKCodec)` clears `info.ColorSpace`).
* **Error:** an invalid file makes `SKBitmap.Decode` return `null` and SMAPI throws `InvalidDataException("Failed to load <path>. This doesn't seem to be a valid PNG image.")`.

The real NPCMapLocations asset `assets/buildings.png` (749 B, 45×7, 8-bit RGBA, non-interlaced, with `sRGB`, `gAMA`, `pHYs` chunks, SHA-256 `40d416ff…`) was used as a reference case (temporary copy only, not committed).

### 1.3 TMX / xTile path (verified, unchanged)

`ModContentManager.LoadMapFile<T>` calls `xTile.Format.FormatManager.Instance.LoadMap(file.FullName)` (TMXTile's `TmxFormat`/`TbinFormat`); neither `TMXTile`, `xTile` nor `BmFont` references SkiaSharp, and map parsing does not decode pixels. Tilesheet images are resolved to asset names by `FixTilesheetPaths` and then loaded through the same content managers: a mod-local tilesheet PNG therefore flows through `ModContentManager.LoadExact<Texture2D>` → `LoadImageFile` → `LoadRawImageData`, so it is covered by this fix automatically. No xTile/TMXTile change is needed.

---

## 2. Options considered

| Option | Assessment |
|---|---|
| **(a) Managed `SkiaSharp.dll` replacement assembly** | Must expose `SkiaSharp, Version=2.80.0.0, PublicKeyToken=0738eb9f132ed756` identity. The real assembly is strong-named with a key we do not have (signature-less/public-key spoofing depends on unverified Mono binding behaviour), and `Stardew Valley.dll` still has metadata references to other Skia types (`SKSurface`, `SKCanvas`, …) that ILLink/AOT would have to resolve. Rejected as fragile. |
| **(c) Redirect to MonoGame `Texture2D.FromStream` / `MGI.ReadRGBA`** | Compat `MonoGame.Framework.dll` implements `Texture2D.FromStream` through native `MonoGame.Interop.MGI::ReadRGBA` (C++ stb_image in `libmgruntime.a`). It returns a `Texture2D` (no `IRawTextureData` path), returns **straight** alpha (desktop SMAPI premultiplies), needs a `GraphicsDevice`, and adds a native mgruntime symbol dependency. Managed `StbImageSharp` inside the compat DLL is `internal` (not callable from another assembly). Rejected. |
| **(b) IL pass on `StardewModdingAPI.dll` + managed PNG decoder helper (chosen)** | A new `StardewMAPI.Nx.ModContent.dll` (managed PNG decode, premultiply, no native code, no P/Invoke) plus a GamePatcher pass `use-managed-mod-content-images` that rewrites `ModContentManager.LoadRawImageData`'s body to call it and build SMAPI's own `RawTextureData` record. No SMAPI source/submodule change, stays in the existing GamePatcher + `aot-inputs` + ILLink/AOT architecture, fully testable on the host. |

---

## 3. Design and implementation

### 3.1 Managed PNG decoder: `src/StardewMAPI.Nx.ModContent/`

| File | Purpose |
|---|---|
| `StardewMAPI.Nx.ModContent.csproj` | `net8.0` runtime library (same TFM as the generated `ContentReaders.csproj`), `TreatWarningsAsErrors`, deterministic, no debug dir; references only `native/monogame-compat/out/MonoGame.Framework.dll` (`Private=false`; override with `-p:MonoGameDll=<path>`). Build: `dotnet build src/StardewMAPI.Nx.ModContent/StardewMAPI.Nx.ModContent.csproj -c Release` → `bin/Release/net8.0/StardewMAPI.Nx.ModContent.dll` (23,552 B, SHA-256 `cfc8a3777a19ac46104e31edb42079175c54ba16756ed863f93c55cb2c7eae1d`). |
| `ModContentImages.cs` | Public API: `Color[] LoadRawImageData(FileInfo file, out int width, out int height)` (SMAPI-compatible error message) and `Color[] DecodePng(ReadOnlySpan<byte> png, out int width, out int height)`; straight RGBA8 → premultiplied `Color[]`. |
| `PngDecoder.cs` | Chunk parser (signature, CRC-32 on every chunk, IHDR/PLTE/tRNS/IDAT/IEND, critical-chunk rejection), `Inflater` (zlib header/Adler-32, stored/fixed/dynamic DEFLATE Huffman blocks, 32 KiB window matches), scanline unfilter (None/Sub/Up/Average/Paeth), Adam7 interlacing, color-type/bit-depth expansion, `tRNS`. |

Limits and error handling: dimensions ≤ 65,535, pixels ≤ 64M, `InvalidDataException` with a `PNG: …` reason for malformed/unsupported data (CRC mismatch, truncated chunk, missing IEND, bad zlib/Adler, invalid Huffman/distance, palette index out of range, unknown filter, oversize, unknown critical chunk). `LoadRawImageData` maps any decode error to SMAPI's exact desktop message (and lets `FileNotFoundException`/`IOException` propagate, matching `File.OpenRead`).

### 3.2 GamePatcher pass `use-managed-mod-content-images`

New/changed under `src/StardewMAPI.Nx.GamePatcher/`:

* `GamePatchCatalog.cs`: `StardewModdingApiAssemblyName = "StardewModdingAPI"`, `ModContentImagesAssemblyName = "StardewMAPI.Nx.ModContent"`, `ModContentImagesTypeName = "StardewMAPI.Nx.ModContent.ModContentImages"`, `UseManagedModContentImagesId = "use-managed-mod-content-images"`.
* `Models/ModContentImagesReference.cs`, `Models/GamePatcherApplyOptions.cs` (`ModContentImagesPath`, `ReferenceDirectories`), `Patching/IModContentImagesPatchPass.cs` (option-gated marker), `Patching/GamePatchExecution.cs` (`ModContentImages` reference).
* `Patching/Passes/UseManagedModContentImagesPass.cs`: `TargetAssembly = "StardewModdingAPI"`; option-gated like `register-baked-content-readers`.
* `GamePatcher.cs`: pass registered (13 passes total); `SelectPasses`/`SelectSingleAssemblyPasses` enable the pass only with `ModContentImagesPath` (explicit `--pass use-managed-mod-content-images` without the option is an error; a `StardewModdingAPI.dll` input with default options selects **0** passes and is copied unchanged); `Scan(string, GamePatcherApplyOptions?)` and `ScanAssemblies(string, GamePatcherApplyOptions?)` gained optional options parameters (existing callers unchanged, default scans still show only the 2 slots `Stardew Valley` + `Newtonsoft.Json`); `ApplyAssemblies` with the option adds a third slot `StardewModdingAPI` (present → patched; absent → Skipped entry, not an error); `ResolveModContentImagesReference` validates the helper (assembly name, public static `Color[] LoadRawImageData(FileInfo, out int, out int)`, SHA-256); `AddReferenceDirectories` feeds `ReferenceDirectories` to the Cecil resolver before `Write` (see §3.4).
* `Cli/CliApplication.cs`: `--mod-content-images <path>` / `--mod-content-images=<path>` and repeatable `--reference-dir <dir>` / `--reference-dir=<dir>`; help updated.

Pass logic: requires the helper reference; locates `StardewModdingAPI.Framework.ContentManagers.ModContentManager::LoadRawImageData(FileInfo, bool)`; returns `Skipped` if the type/method is absent or the body already calls `ModContentImages.LoadRawImageData` ("Already patched"); returns `Unsupported` (no edit) unless the original body contains `SkiaSharp.SKBitmap::Decode` and `SkiaSharp.SKPMColor::PreMultiply` calls and `StardewModdingAPI.Framework.Content.RawTextureData::.ctor(int, int, Color[])` exists. The replacement body (10 instructions, locals: `int width, int height, Color[] data`; `InitLocals=true`):

```il
ldarg.1
ldloca V_0
ldloca V_1
call Microsoft.Xna.Framework.Color[] [StardewMAPI.Nx.ModContent]StardewMAPI.Nx.ModContent.ModContentImages::LoadRawImageData(System.IO.FileInfo, System.Int32&, System.Int32&)
stloc V_2
ldloc V_0
ldloc V_1
ldloc V_2
newobj instance void StardewModdingAPI.Framework.Content.RawTextureData::.ctor(System.Int32, System.Int32, Microsoft.Xna.Framework.Color[])
ret
```

(`ldarg.1` because `LoadRawImageData` is an instance method: argument 0 is `this`, argument 1 is `FileInfo file`. The first implementation used `ldarg.0` and crashed the patched fixture with an access violation; the reflection execution test caught it.) Adds assembly reference `StardewMAPI.Nx.ModContent, Version=0.1.0.0, Culture=neutral, PublicKeyToken=null` if missing. All edits go through `CommitEdit` (IlVerifier + body hashes + re-read verification). The unused `forRawData` parameter is ignored exactly like upstream.

### 3.3 Pipeline wiring (`scripts/stage_bake.sh`, `scripts/aot-trim/`)

`stage_bake.sh` (SMAPI is patched **after** it is copied into `<bake>/aot-inputs`, like the Newtonsoft patch):

* New option `--mod-content-images PATH` and env `STARDEWMAPI_NX_MOD_CONTENT_IMAGES`; default auto-detects `src/StardewMAPI.Nx.ModContent/bin/{Release,Debug}/net8.0/StardewMAPI.Nx.ModContent.dll` in the repo. Explicit path missing → exit 3 (`missing_prereq`); not built → warning + `modContentImagesPatch.mode = "skipped"` (bake still succeeds, SMAPI left unpatched).
* Adds the helper to `aot-inputs/` with role `modcontent-images` (included in `--minimal-aot-inputs` too; 23,552 B).
* New `apply_modcontent_patch()`: runs `stardewmapi-nx-game-patcher apply --game-dir aot-inputs/StardewModdingAPI.dll --output-dir <tmp> --pass use-managed-mod-content-images --mod-content-images aot-inputs/StardewMAPI.Nx.ModContent.dll --reference-dir <AOT_GAME_DIR> [--reference-dir <dir of MONOGAME_DLL>] --json modcontent-patch.json`; accepts only `Applied` or `Skipped` with reason `Already patched …`; verifies the report SHA-256, stages the patched DLL atomically over `aot-inputs/StardewModdingAPI.dll`, and updates the `aotInputs` TSV line. `bake.json` gains `modContentImagesPatch { pass, mode, status, reason, helper, gamePatcherCli, inputSha256, outputSha256, outputBytes, verified, report, log }` and notes; log line `mod content patch: …`.
* `scripts/aot-trim/mod-extras-library.txt`: adds `StardewMAPI.Nx.ModContent.dll` (reference library, trimmed by reachability under `--extra-library-trim`).
* `scripts/aot-trim/mod-extras-roots.xml`: roots `StardewModdingAPI.Framework.ContentManagers.ModContentManager::LoadRawImageData` so the patched body (and through its call, the helper) survives reachability trimming even if a mod reaches `ModContentHelper.Load` only through reflection/interface paths.
* `stage_patch.sh`, `stage_aot.sh`, `stage_link.sh`, `stage_package.sh`: **no changes** — the helper travels through `aot-inputs` as an extra managed assembly; `stage_aot.sh` validates it as a managed PE, trims/AOT-compiles it and stages it to RomFS automatically; `stage_link.sh` globs `romfs/*.dll`.

### 3.4 Cecil resolver note (`--reference-dir`)

Writing the real `StardewModdingAPI.dll` with Cecil triggers `MetadataBuilder.GetConstantType` → `TypeReference.Resolve` for a parameter default constant typed by a game assembly (`Microsoft.Xna.Framework.Color` in the real SMAPI; `Color` in the fixtures): without a resolver search path Cecil fails with `Apply failed: Failed to resolve assembly: 'MonoGame.Framework, Version=3.8.0.1641…'` / `'Stardew Valley, Version=1.6.15.24356…'`. `GamePatcherApplyOptions.ReferenceDirectories` / CLI `--reference-dir` adds search directories to the Cecil resolver; `stage_bake.sh` passes the AOT game managed directory and the MonoGame directory. Cecil resolves by simple name (the compat `MonoGame.Framework` 3.8.3.1 satisfies the 3.8.0.1641 reference). This is why `aot-inputs/StardewModdingAPI.dll` cannot be patched with a bare input directory alone.

### 3.5 SkiaSharp pruning (implemented 2026-12-21 as the mod-build default in `stage_aot.sh`)

The pass only removes reachable SkiaSharp calls; `SkiaSharp.dll` stays in the patched game managed set and was
still selected as an AOT root (`-a`, all members kept; 2.44 MB `.text`, 9.87 MB object), so `NativeStubs` still
emits the 901 `libSkiaSharp` stubs. They are harmless (never called once `noop-screenshot` + this pass are
applied) and are dropped by the link once no object references them.

**Default in mod builds since 2026-12-21** (`scripts/stage_aot.sh`; evidence in
[docs/research/mods-link-budget.md](mods-link-budget.md) §8): when the `--extra-assemblies-dir`/`AOT_EXTRA_DIRS`
extras contain `StardewMAPI.Nx.ModContent.dll` (staged by `stage_bake.sh` exactly when SMAPI
`LoadRawImageData` was patched), the auto filter excludes `SkiaSharp.dll` from the game roots
(`inputFilter.skipped.defaultExcluded` + warning; no `--exclude` flag needed):

- ILLink succeeds with the remaining unused `SkiaSharp` assembly reference in `Stardew Valley.dll` /
  `StardewModdingAPI.dll` (81 trimmed DLLs, 209 warnings, 0 errors; trimmed SMAPI keeps the
  `StardewMAPI.Nx.ModContent` reference + `LoadRawImageData`, no SkiaSharp reference);
- NPCMapLocations 3.5.2 mods e2e: 83 modules with SkiaSharp → `.text` 123,922,192 B, NRO 270,306,876 B
  (1,871,420 B **over** NeXium's 256 MiB loader cap, CALL26 headroom 234,848 B); 81 modules without it →
  `.text` 121,500,256 B, NRO 266,351,552 B `86b942dc…` (2,083,904 B under the cap, CALL26 headroom
  2,657,448 B). The NRO boots in NeXium at 60 Hz with SMAPI 4.5.2 + `NPC Map Locations 3.5.2 by Bouhm` loaded;
- vanilla builds (no extras) and bakes without the helper (SMAPI left unpatched, still calling SkiaSharp) keep
  `SkiaSharp.dll`; an explicit `--assemblies`/`AOT_ASSEMBLIES` list includes it again; `--exclude SkiaSharp.dll`
  still works (`userExcluded`);
- the generated `pinvoke_stubs.c` is unchanged (the 901 `libSkiaSharp` zero-returning stubs are still emitted by
  `stage_patch.sh` from the managed set; unreferenced and garbage-collected at link);
- mods that call SkiaSharp directly (`SKIASHARP_REFERENCE` analyzer warning) remain unsupported: they would need
  `SkiaSharp.dll` in the AOT set (explicit `--assemblies`).

### 3.6 Trimmed metadata: `--keep-metadata parametername` (required for the patched SMAPI)

`stage_aot.sh` now passes `--keep-metadata parametername` to ILLink on every run. The mono-nx SDK's ILLink
removes parameter names from trimmed metadata by default, which turned `SConfig`'s constructor parameters into
`P_0…P_22` in the trimmed `StardewModdingAPI.dll`. Newtonsoft.Json's
`DefaultContractResolver.CreateConstructorParameters` matches JSON members to constructor parameters by name, so
SMAPI failed at startup (`JsonSerializationException: A member with the name '' already exists on
'StardewModdingAPI.Framework.Models.SConfig'`). With the option the config loads.
`scripts/aot-trim/mod-extras-roots.xml` additionally keeps the `SMAPI.Toolkit` mod-metadata model types
(`MetadataModel`, `ModDataModel`, `ModWarning`, `ModDataField`, `preserve="all"`), so `ModDataModel..ctor` is not
trimmed and `smapi-internal/metadata.json` loads without the "Couldn't load SMAPI's internal metadata file"
warning. Metadata only, no IL change (trimmed SMAPI 647,680 → 660,480 B, `SMAPI.Toolkit.dll` 38,400 → 43,520 B).

---

## 4. PNG support matrix

| PNG feature | Status |
|---|---|
| 8-bit RGB (color type 2), RGBA (6), grayscale (0), gray+alpha (4) | Supported (byte-identical to desktop Skia pipeline) |
| Grayscale 1/2/4-bit | Supported (scaled 0/255, ×85, ×17; `tRNS` compared on raw sample) |
| Palette (3) 1/2/4/8-bit, `PLTE`, `tRNS` (partial table, default opaque) | Supported (index out of range → error) |
| 16-bit RGB/RGBA/grayscale/gray+alpha | Supported; samples reduced to 8-bit by high byte (matches Skia/libpng strip-16) |
| `tRNS` on RGB8/RGB16/gray (incl. 1/2/4-bit) | Supported (sample equality → alpha 0) |
| Filters 0–4 (None/Sub/Up/Average/Paeth), per scanline | Supported |
| Non-interlaced and Adam7 interlaced | Supported |
| Multiple `IDAT` chunks, zero-length/empty chunks, ancillary chunks (`sRGB`, `gAMA`, `pHYs`, `tEXt`, `iCCP`, …), data after `IEND` | Supported / ignored (critical chunks must be known) |
| zlib: stored, fixed Huffman, dynamic Huffman DEFLATE | Supported (BCL-free inflater; Adler-32 + per-chunk CRC validated) |
| APNG | Extra `acTL`/`fcTL`/`fdAT` chunks are ancillary → default image decoded (first frame) |
| JPEG / WebP / BMP / GIF content | **Not supported.** Desktop `SKBitmap.Decode` sniffs other raster formats; SMAPI calls `LoadRawImageData` only for `.png` files, so this only affects a non-PNG file mislabelled `.png` (desktop decodes, Switch throws SMAPI's invalid-PNG error — tested with a 4×3 JPEG). |
| Colour management (`iCCP`, non-sRGB gamma) | Not applied (Skia's `SKBitmap.Decode` also clears the colour space; the real `buildings.png` with `sRGB`+`gAMA` matches byte-for-byte) |
| Limits | dimensions ≤ 65,535; ≤ 64 Mi pixels; full-file buffered decode (peak ≈ 2× raw size: inflated filtered bytes + `Color[]`, plus compressed input; 2048×2048 RGBA ≈ 32 MB + input). No streaming/partial decode. |

---

## 5. Verification evidence

All work ran in a temporary worktree/copies; the desktop game folder and mod folder were only read (`Stardew Valley.dll` SHA-256 `7f1e5b8e…deaee` unchanged; `NPCMapLocations.dll` `5198a381…1b5cb` unchanged; `buildings.png` `40d416ff…` unchanged). No game/mod files are in the repo.

### 5.1 Decoder parity vs real SkiaSharp + `libSkiaSharp`

Temp parity probe (net11.0, references `SkiaSharp.dll` + `libSkiaSharp.dll` 2.80.0.0 from the game install and the new library), comparing the desktop pipeline `SKBitmap.Decode` → `Pixels` → `SKPMColor.PreMultiply` → `Color` against `ModContentImages.DecodePng`:

```text
PASS 71 FAIL 0 (512x512 encode 45 ms, compare+decode 46 ms, png 122572 B)
```

71 cases: RGBA8 1×1 / 2×3 / 16×17 / 45×7 × filters {cycle,0,1,2,3,4} + interlaced + stored-block (`CompressionLevel.NoCompression`); RGB8 (+tRNS, +interlaced); gray 1/2/4/8/16 (+interlaced, +tRNS); palette 1/2/4/8 (+interlaced, +tRNS); gray+alpha 8/16; RGB16 (+tRNS); RGBA16 (+interlaced); 16-bit rounding sweep; **real `buildings.png`**; 512×512 RGBA. Exhaustive premultiply check: 0 mismatches over 65,536 pairs; round-trip `PM(UP(PM(x))) == PM(x)` over 65,536 values.

### 5.2 Unit tests

```text
dotnet test tests\StardewMAPI.Nx.ModContent.Tests -c Release
  Passed! - Failed: 0, Passed: 312, Skipped: 0, Total: 312
dotnet build src\StardewMAPI.Nx.ModContent\StardewMAPI.Nx.ModContent.csproj -c Release
  0 Warning(s), 0 Error(s)
dotnet build src\StardewMAPI.Nx.GamePatcher\Cli\StardewMAPI.Nx.GamePatcher.Cli.csproj -c Release
  0 Warning(s), 0 Error(s)
dotnet test tests\StardewMAPI.Nx.GamePatcher.Tests -c Release
  Passed! - Failed: 0, Passed: 137, Skipped: 0, Total: 137   (was 115; +15 pass tests, +3 CLI facts, +4 usage-error rows)
```

`StardewMAPI.Nx.ModContent.Tests` (312 cases): 22-family color-type matrix (RGB/RGBA/gray 1/2/4/8/16/palette 1/2/4/8/gray+alpha 8/16, `tRNS` variants) × interlaced {no, yes} × filters {cycle, 0–4} = 264 theory cases against an independent expected-pixel conversion; interlaced equals non-interlaced; multi-IDAT + trailing garbage; ancillary chunks (`tEXt`, `gAMA`, `sRGB`); stored deflate blocks; 512×512 performance sanity (< 10 s budget); 29 malformed/unsupported inputs (signature, truncation, CRC, missing IEND/PLTE, unknown critical chunk, bad color/bit depth, compression/filter/interlace method, zero/oversized dimensions, pixel limit, palette range, filter byte, empty/short zlib, bad method, preset dictionary, bad Adler-32, invalid block type, too small/large output) with `PNG: …` messages; `LoadRawImageData` valid file, exact SMAPI error text, missing file (`FileNotFoundException`), null argument.

`StardewMAPI.Nx.GamePatcher.Tests` (137 cases): new fixture projects `FixtureMonoGameStub` (`MonoGame.Framework` stub `Color`), `FixtureSkiaStub` (`SkiaSharp` stubs), `FixtureModContentImages` (`StardewMAPI.Nx.ModContent` stub), `FixtureStardewModdingApi` (`StardewModdingAPI` 4.5.2.0 mirror of the SkiaSharp `LoadRawImageData` body + `RawTextureData` record). `UseManagedModContentImagesPassTests` (15) covers: apply on the SMAPI fixture (IL re-read = exact 10-instruction body, assembly ref, helper SHA in details), **chunked-load execution** of the patched fixture via reflection returning the helper's pixels and `Calls == 1` while `Ping()` is untouched; explicit `--pass`; idempotent second apply (Skipped, bit-identical); explicit pass without option → error/no output; default options on SMAPI → 0 passes/bit-identical copy; missing/wrong helper assembly; helper without decode method; missing target type / target method → Skipped; no SkiaSharp calls → Unsupported; Scan with/without option; `ScanAssemblies`/`ApplyAssemblies` slot behaviour (with option: `StardewModdingAPI` slot applied; absent SMAPI DLL → Skipped entry, no error; without option: 2 slots as before); invalid helper option in `ScanAssemblies`. `CliTests` (+3 facts, +4 usage rows): `apply --mod-content-images` on a single SMAPI DLL and on a directory, `--pass use-managed-mod-content-images` without option → exit 1, help text, missing/empty `--mod-content-images`/`--reference-dir` → exit 2. Updated existing expectations: pass list 12 → 13 (`CatalogAndJsonTests`, `CliTests` list count).

### 5.3 Real `StardewModdingAPI.dll` apply (read-only input copy in `%TEMP%`)

```text
Input : StardewModdingAPI.dll 1,036,288 B  SHA-256 a82cce6e2af27891bbee174e78f958b0f4258901c53bf9397fa538025db89a3e
Helper: StardewMAPI.Nx.ModContent.dll 23,552 B SHA-256 cfc8a3777a19ac46104e31edb42079175c54ba16756ed863f93c55cb2c7eae1d
apply --game-dir StardewModdingAPI.dll --output-dir out --mod-content-images <helper> \
      --reference-dir <compat MonoGame dir> --reference-dir <game dir> --json <report>
Result: Applied, verified=true, 1 change (81 -> 10 instructions, 79 changed)
Output: StardewModdingAPI.dll 931,328 B  SHA-256 44d9695e67f501b1c06695483c9d83582c621c6a8b4e525f55943b62638676b9
        MVID d77d503a-e5fa-46a5-968b-3c8e712fd6e8 (preserved)
Second apply on the output: Skipped "Already patched: … already calls StardewMAPI.Nx.ModContent.ModContentImages.LoadRawImageData()",
        output bit-identical (same SHA-256)
```

Cecil re-read/ILSpy of the patched output: `ModContentManager.LoadRawImageData(FileInfo, bool)` is the 10-instruction body above (`ldarg.1 … call … newobj RawTextureData::.ctor … ret`), assembly reference `StardewMAPI.Nx.ModContent, Version=0.1.0.0` added, and a SkiaSharp-usage scan of the patched `StardewModdingAPI.dll` reports `TOTAL methods=0 instructions=0` (the `SkiaSharp` assembly reference remains in metadata, unused). Without `--reference-dir` the real apply fails clearly with `Apply failed: Failed to resolve assembly: 'MonoGame.Framework, Version=3.8.0.1641…'` and writes nothing.

### 5.4 Desktop end-to-end execution of the patched real SMAPI

Temp net11.0 probe loads the real `StardewModdingAPI.dll` (unpatched copy with desktop `MonoGame.Framework.dll` 3.8.0.1641 + `SkiaSharp.dll` + `libSkiaSharp.dll`, versus patched output with compat `MonoGame.Framework.dll` 3.8.3.1 + `StardewMAPI.Nx.ModContent.dll`), creates an uninitialized `ModContentManager`, invokes the private `LoadRawImageData(FileInfo, false)` via reflection, and hashes the returned `IRawTextureData` premultiplied pixels (`Color` RGBA bytes, alpha-0 pixels zeroed):

```text
file                        size     original SMAPI (SkiaSharp)                 patched SMAPI (managed helper)
rgba8.png                   45x7     1CBF0FA3…4B48E2B                        1CBF0FA3…4B48E2B   (identical)
rgba8-interlaced.png        45x7     1CBF0FA3…4B48E2B                        1CBF0FA3…4B48E2B   (identical)
rgb8 / rgb8-trns            17x11    C397C7E4…13796DB5 / 4C8AFD59…7ED4C5894C   identical
gray1 / gray2               17x11    37EF43A8…A605 / EDCAD5A6…5F20756          identical
gray4-interlaced            17x11    812E10FB…FBC817                          identical
gray8-trns / gray16         17x11    419A853D…BB0530 / 29332B53…02545BC        identical
palette4-trns               21x13    348521FC…4325A5                          identical
palette8-interlaced         33x17    CAFB5FEA…2C9797                          identical
grayalpha8-interlaced       33x17    E1ADF399…33E1E4                          identical
grayalpha16 / rgb16         17x11    8D821A2F…560C22 / C536D66A…32DAE00        identical
rgba16-interlaced           17x11    1AB41AF5…4ED1D9                          identical
buildings.png (real mod)    45x7     DB517666DE7DAF5C709411197DB878435E212CE820D9593610F8CDCBFCD04937  identical
broken.png (not a PNG)      —        InvalidDataException: Failed to load <path>. This doesn't seem to be a valid PNG image.   identical message
sample.jpg (4x3 JPEG)       4x3      FB4FE66D…6CD9F (decoded by Skia)         InvalidDataException: Failed to load <path>… (limitation, §6)
```

16 PNG cases (all color types/depths, `tRNS`, interlaced, 16-bit, the real `buildings.png`) plus the error case are byte-for-byte identical to the unpatched desktop SMAPI binary.

### 5.5 `stage_bake.sh` end-to-end (temp workspace, read-only prepared/patch dirs from an existing workspace)

```text
[stage_bake] AOT input: StardewModdingAPI.dll (smapi, 1036288 B, sha256 a82cce6e2af2...)
[stage_bake] AOT input: StardewMAPI.Nx.ModContent.dll (modcontent-images, 23552 B, sha256 cfc8a3777a19...)
[stage_bake] Patching aot-inputs/StardewModdingAPI.dll with GamePatcher (use-managed-mod-content-images)...
[stage_bake] Mod content patch: Applied, verified=1, 931328 B, sha256 44d9695e67f5... (input a82cce6e2af2...)
[stage_bake] Bake stage complete: …/out2
[stage_bake] mod content patch: mode=applied status=Applied verified=1 sha256=44d9695e67f501b1c06695483c9d83582c621c6a8b4e525f55943b62638676b9
[stage_bake] aot inputs: 14 file(s) in …/out2/aot-inputs (mode=full, 3355496 B)
```

exit 0; `out2/aot-inputs/` contains `StardewModdingAPI.dll` (patched, 931,328 B) and `StardewMAPI.Nx.ModContent.dll` (23,552 B) next to `BakedMods.dll`, SMAPI deps, `NPCMapLocations.dll`; `modcontent-patch.json`/`modcontent-patch.log` written; `--dry-run` (with auto-detected helper) exits 0 and prints the planned helper copy + SMAPI patch. `bash -n scripts/stage_bake.sh` exits 0; all 12 Python heredocs in the script parse (`ast.parse`). Sandbox note: in this Git Bash environment the devkitPro MSYS `python3` strips the environment, so env-driven `bake.json` fields (`tools.*`, `aotInputs.files`, `newtonsoftPatch.*` and the new `modContentImagesPatch.*`) were empty in the local run — a pre-existing environment quirk, not a script error; the bash logs reported the values and the new JSON section was syntax-checked and mirrors `newtonsoftPatch`. Re-run `stage_bake.sh` in the normal toolchain/CI to confirm the manifest values.

### 5.6 ILLink + mono-aot-cross (real toolchain container, helper + compat MonoGame roots)

```text
docker run … stardewmapi-nx-toolchain:20260219-rel3 /repo/scripts/stage_aot.sh \
  --workdir /workdir --game-dir /inputs --assemblies StardewMAPI.Nx.ModContent.dll,MonoGame.Framework.dll
Selected roots (2): StardewMAPI.Nx.ModContent.dll MonoGame.Framework.dll
ILLink produced 18 DLL(s) in 12905 ms (warnings: 21, IL2067=12, IL2026=3, IL2072=3, IL2057=1, IL2060=1, IL2100=1; errors: 0)
  MonoGame.Framework.dll: compiled 10622/10700 (skipped 78), .text 3431912 B
  StardewMAPI.Nx.ModContent.dll: compiled 2479/2479 (skipped 0), object 3760112 B, .text 969256 B, 2280 ms
RomFS validation: 18/18 SHA-256 matched, 18/18 MVID matched, 0 MVID missing
AOT stage complete; helper log: "Compiled: 2479/2479", symbol mono_aot_module_StardewMAPI_Nx_ModContent_info, 0 "Could not load signature"
```

(The helper strictly needs `MonoGame.Framework.dll` in the AOT input set for signature resolution; in the real pipeline it is always a game root. A first mini-run with a non-matching stub `MonoGame.Framework` 1.0.0.0 produced `Could not load signature … MonoGame.Framework 3.8.3.1` and skipped the three Color-signature methods — an input-set artifact, fixed by using the compat assembly.) No P/Invokes are declared in the helper; `NativeStubs` needs no new symbols for it.

---

## 6. Limitations and remaining risks

* **PNG only.** Non-PNG raster formats that desktop `SKBitmap.Decode` also accepts (JPEG/WebP/BMP/GIF) are rejected with SMAPI's invalid-PNG error; only reachable for a mislabeled `.png` extension. Mods using SkiaSharp directly (`SKIASHARP_REFERENCE` warning in the analyzer) remain unsupported.
* **NeXium-verified (2026-12-21; hardware pending).** Full `stage_bake` (helper + patched SMAPI 931,328 B `44d9695e…`) → `stage_aot` (81 modules incl. `StardewMAPI.Nx.ModContent.dll`, trimmed SMAPI 660,480 B `7cc9abbf…` keeping the `StardewMAPI.Nx.ModContent` reference + `LoadRawImageData`) → `stage_link` (`DEFAULT_ASSEMBLY=/BakedMods.dll`, NRO 266,351,552 B `86b942dc…`) boots in NeXium: SMAPI 4.5.2 no-JIT, `Using baked mod catalog (1 entry)`, `NPC Map Locations 3.5.2 by Bouhm` loaded, title loop 60 Hz, 0 errors, no `ErrorLogs/` (see `mods-link-budget.md` §8). `assets/buildings.png` is decoded lazily when the map menu opens (which NeXium cannot drive) — the on-device PNG decode / map overlay is still a hardware-test item (`SMAPI-latest.txt`).
* **ILLink reachability:** the patched `LoadRawImageData` is private; `mod-extras-roots.xml` now roots it explicitly under `--extra-library-trim`, so the method and helper survive even if interface-based reachability fails. Without `--extra-library-trim` `StardewModdingAPI.dll` stays a full root.
* **Memory / speed on Switch:** full-buffer decode; peak ≈ inflated scanlines + `Color[]` (~8 bytes/pixel plus compressed input). `ModContentManager` ignores the asset cache (desktop behaviour), so every `Load` re-decodes. Desktop 512×512 RGBA decode is ~25–45 ms; Switch ARM64 speed is unmeasured (expected slower, one-time per load). No streaming; images > 64 M pixels or > 65,535 px per side are rejected.
* **Stricter validation than Skia:** CRC-32 is checked on every chunk and the zlib Adler-32 is verified; a PNG with a corrupt checksum that Skia might accept is rejected. `tRNS` on RGBA/gray+alpha is ignored.
* **Pass shape validation:** only the SMAPI 4.5.2 `LoadRawImageData` shape (SkiaSharp `SKBitmap.Decode` + `SKPMColor.PreMultiply`, `RawTextureData(int,int,Color[])`) is patched; a changed SMAPI build yields `Unsupported` in the bake report (bake fails) instead of a silent no-op. `Scan`/`Apply` of `StardewModdingAPI.dll` with default options selects 0 passes (bit-identical copy).
* **SkiaSharp pruning:** default-excluded from the AOT roots in mod builds since 2026-12-21 (§3.5, validated end-to-end); the 901 `libSkiaSharp` stubs in `pinvoke_stubs.c` remain generated but are unreferenced/GC'd at link.
* **`bake.json` manifest values** could not be validated for env fields in the local Git Bash sandbox (§5.5); re-check on CI.
* **Cecil resolver:** manual GamePatcher CLI use on `StardewModdingAPI.dll` requires `--reference-dir` for the game managed dir / MonoGame; `stage_bake.sh` passes them.

---

## 7. Analyzer gate update recommendation (do not apply in this branch)

`MOD_CONTENT_PNG_UNSUPPORTED` (Error, gate `native`) in `src/StardewMAPI.Nx.Analyzer/Internal/ModScanSession.cs` (`EvaluateModContentLoads`, lines 1736–1747) is now a false blocker once the bake stage patches SMAPI and stages the helper. Exact suggested change:

```csharp
// ModScanSession.cs, EvaluateModContentLoads
foreach (var path in _modContentPngLoads.OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
{
    AddIssue(
        IssueSeverity.Info,
        "MOD_CONTENT_PNG_MANAGED_DECODER",
        $"Loads PNG mod content '{path}' through IModContentHelper.Load; SMAPI's ModContentManager.LoadRawImageData is rewritten by GamePatcher pass use-managed-mod-content-images to decode PNGs with StardewMAPI.Nx.ModContent.dll (managed, no SkiaSharp/libSkiaSharp).",
        "No action needed for PNG assets; the bake stage (stage_bake.sh) patches StardewModdingAPI.dll and stages StardewMAPI.Nx.ModContent.dll when src/StardewMAPI.Nx.ModContent is built (or pass --mod-content-images). Non-PNG formats (JPEG/WebP) inside a .png file are not decoded.",
        AnalysisGates.Content);
}
```

(Or delete the PNG loop entirely; keeping an Info row under `content` keeps the asset visible in reports. No analyzer test currently references `MOD_CONTENT_PNG_UNSUPPORTED`.) Also update `docs/research/analyzer-gates.md` §2.1 (`native` table), §4 (NPCMapLocations interpretation/example report: verdict becomes `Pass`/`Bakeable`, findings 1/0/4 with the Info code) and any report fixtures. NPCMapLocations 3.5.2 then passes the analyzer (remaining findings are 3 Info + optionally this new Info).

---

## 8. Integration steps (coordinator)

1. **Build the helper** (needs the compat MonoGame assembly at `native/monogame-compat/out/MonoGame.Framework.dll`, built by `bash native/monogame-compat/build.sh` if missing):
   ```powershell
   dotnet build src\StardewMAPI.Nx.ModContent\StardewMAPI.Nx.ModContent.csproj -c Release
   # -> src\StardewMAPI.Nx.ModContent\bin\Release\net8.0\StardewMAPI.Nx.ModContent.dll (23,552 B, sha256 cfc8a377…eae1d)
   dotnet build src\StardewMAPI.Nx.GamePatcher\Cli\StardewMAPI.Nx.GamePatcher.Cli.csproj -c Release
   ```
2. **`stage_bake.sh`**: no new required flag. It auto-detects the helper (or pass `--mod-content-images PATH` / `STARDEWMAPI_NX_MOD_CONTENT_IMAGES`), copies it to `aot-inputs/`, patches `aot-inputs/StardewModdingAPI.dll` (`use-managed-mod-content-images`) using `--reference-dir <aotGameDir>` (+ MonoGame dir), records `modContentImagesPatch` in `bake.json` and reports `mod content patch: mode=applied …`. If the helper is not built it warns and records `mode=skipped` (SMAPI left unpatched).
3. **`stage_patch.sh`**: unchanged (SMAPI is not in the game managed directory and is not patched by `stage_patch.sh`); keep using it for `Stardew Valley.dll`, `ContentReaders.dll`, compat MonoGame etc.
4. **`stage_aot.sh`**: no flag changes required. The helper arrives via `--extra-assemblies-dir <bake>/aot-inputs` (role `modcontent-images`); it is a managed PE, so it is selected, trimmed (reference library under `--extra-library-trim`, listed in `scripts/aot-trim/mod-extras-library.txt`; root descriptor `scripts/aot-trim/mod-extras-roots.xml` roots `ModContentManager.LoadRawImageData`), AOT-compiled and staged to RomFS. The stage always passes ILLink `--keep-metadata parametername` (§3.6) and, because the extras contain `StardewMAPI.Nx.ModContent.dll`, default-excludes `SkiaSharp.dll` from the game roots (§3.5). After AOT, check `aot-manifest.json` has `StardewMAPI.Nx.ModContent.dll` in `trimmed`/`romfs`, `illink.extraArgs` includes `--keep-metadata parametername`, `SkiaSharp.dll` is in `inputFilter.skipped.defaultExcluded`, and `logs/StardewMAPI.Nx.ModContent.log` has no `Could not load signature` / `Failed to load`.
5. **`stage_link.sh` / `stage_package.sh`**: unchanged (all AOT RomFS DLLs are linked/packaged automatically). No overlay or `stage_aot` edits were necessary.
6. **SkiaSharp exclusion (default since 2026-12-21, §3.5):** `stage_aot.sh` default-excludes `SkiaSharp.dll` from the game roots when the extras include `StardewMAPI.Nx.ModContent.dll` (no `--exclude` flag needed); ILLink succeeds and the 901 `libSkiaSharp` stubs in `pinvoke_stubs.c` remain link-only and unreachable. Pruning them out of NativeStubs output is optional cleanup.
7. **Analyzer:** apply the §7 change in the Analyzer workstream and refresh `analyzer-gates.md`; do not gate on `MOD_CONTENT_PNG_UNSUPPORTED`.
8. **Hardware/emulator spot-check:** deploy NPCMapLocations 3.5.2 with its `assets/buildings.png`; look for `ModContentManager`/PNG errors in `sdmc:/stardew/logs/SMAPI-latest.txt` and for the mod's map overlay buildings rendering.

---

## 9. Files

**Added**

* `src/StardewMAPI.Nx.ModContent/` — `StardewMAPI.Nx.ModContent.csproj`, `ModContentImages.cs`, `PngDecoder.cs`.
* `tests/StardewMAPI.Nx.ModContent.Tests/` — `StardewMAPI.Nx.ModContent.Tests.csproj`, `PngTestEncoder.cs` (test-only encoder: all color types/depths/interlace/filters/tRNS, BCL `ZLibStream`), `PngDecoderTests.cs`.
* `src/StardewMAPI.Nx.GamePatcher/Models/ModContentImagesReference.cs`, `Patching/IModContentImagesPatchPass.cs`, `Patching/Passes/UseManagedModContentImagesPass.cs`.
* `tests/StardewMAPI.Nx.GamePatcher.Tests/Fixtures/{FixtureMonoGameStub,FixtureSkiaStub,FixtureModContentImages,FixtureStardewModdingApi}/`, `tests/StardewMAPI.Nx.GamePatcher.Tests/UseManagedModContentImagesPassTests.cs`.
* `docs/research/mod-content-images.md` (this file).

**Modified**

* `src/StardewMAPI.Nx.GamePatcher/`: `GamePatchCatalog.cs`, `GamePatcher.cs`, `Models/GamePatcherApplyOptions.cs`, `Patching/GamePatchExecution.cs`, `Cli/CliApplication.cs`.
* `tests/StardewMAPI.Nx.GamePatcher.Tests/`: `StardewMAPI.Nx.GamePatcher.Tests.csproj`, `TestWorkspace.cs`, `CatalogAndJsonTests.cs`, `CliTests.cs`.
* `scripts/stage_bake.sh`, `scripts/aot-trim/mod-extras-library.txt`, `scripts/aot-trim/mod-extras-roots.xml`.
* `StardewMAPI-nx.sln` (new library + tests projects only).

**Not touched:** `docs/plans/*`, READMEs, other agents' docs, `src/StardewMAPI.Nx.Analyzer`, `src/StardewMAPI.Nx.GamePatcher/Bcl/*`, `scripts/stage_aot.sh`, `scripts/stage_patch.sh`, `external/Switch-Smapi`, `src/StardewMAPI.Nx.Cli`, `src/StardewMAPI.Nx.Baking`. No game/mod files or keys were added to the repository; all game/mod copies, reports and probes live under `%TEMP%\opencode\mod-content-images\` (worktree: `%TEMP%\opencode\wt-mod-content-images\`).
