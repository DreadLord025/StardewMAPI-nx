# Draw path: MonoGame compat SpriteBatch flush/sort hot-path 3 + xTile tile-sheet bounds table and row-depth hoist

Date: 2026-12-27
Author: `wt-fps3-draw` subagent (branch `feat/fps3-draw`, from `main` `762939c`).
Scope: generic (no Stardew-specific code) reduction of the draw CPU cost measured on bp41: `Game1.Draw`
4.7-5.4 ms/frame, `DrawWorld` 3.6 ms, `loc.draw` 1.1 ms (`obj.draw` 0.8 ms), xTile `tile` 0.58 ms, with
~67.5 `SpriteBatch` flushes (`mg-profile draws`) per frame. Touches `native/monogame-compat` (new
`monogame-stardew-hotpath3.patch`) and the existing `xtile-draw-cache` GamePatcher pass (`xTile.dll`).
No game logic, save data, rendering order or mod API was changed.

Status: implemented, built and host-tested (including real `xTile.dll` 1.6.15 pass application and
patched-fixture execution); **no console run by this agent** - bp43 does the hardware A/B with the
artifacts in §5. The static tile-layer geometry cache (the next, larger step) is analysed in §7 but
deliberately **not** implemented here (it needs a cross-assembly compat API and a cache-invalidation
contract for mod tile edits; see §7).

---

## 0. TL;DR

* **Evidence (bp41 farm steady window, `fps-profile` + `mg-profile`, 57 frames):** `draw` 4.74 ms,
  `world` 3.59 ms = `tile` 0.58 + `loc.draw` 1.16 (`obj.draw` 0.84 + `loc.water/floor/front` 0.27) +
  `loc.above` 0.20 + `tf.draw` 0.08 + `weather` 0.06 + **world remainder 1.51 ms**; outside `DrawWorld`
  there is another **1.15 ms** (`hud` 0.08 + menus/dialogue/overlay batches + `renderScreenBuffer` +
  SMAPI hooks). `mg-profile`: `draws=3849` = **67.5 SpriteBatch flushes/frame**, `bindDS=3849` (one
  descriptor bind per draw), `descUpdate=descHit=4134` (72.5/frame), `mappedWrites=4134`,
  `mappedFlushes=2/frame`, `bindVB=bindIB=passes=viewports=scissors=5/frame`, `clears=4`,
  `setTargets=14/frame`, Present only 0.6 ms.
* **What dominates the draw CPU:** per-sprite managed math (`SpriteBatch.Draw`/`XnaDisplayDevice.DrawTile`)
  in `tile`/`loc.draw`, and per-frame batch work in the two remainders (FrontToBack/Texture
  `SpriteBatcher.DrawBatch` sorting, `SpriteBatch.End` Setup/`EffectPass.Apply`, 67.5 flush paths).
  The `lighting`/`lightmap` profile slots read 0 in these windows because those wrappers were dropped
  (`Core: false`) - `DrawLighting`/`DrawLightmapOnScreen` still run and are part of the world remainder.
* **Implemented in this branch**
  1. **`monogame-stardew-hotpath3.patch`** (managed `MonoGame.Framework.dll`, generic):
     inline float-key `SpriteBatcher` sort (`STARDEWMAPI_MG_FASTSORT=0` kill-switch), dedicated
     `_spriteVertexBuffer` + unvalidated `fixed` upload for `DrawSpriteBatch`, skip redundant native
     `SetConstantBuffer` P/Invoke when the same clean constant buffer is already bound, cached
     `EffectPass` sampler parameters, cached `SpriteEffect` transform matrix multiply.
  2. **`xtile-draw-cache` pass parts 4-5** (`xTile.dll`, generic xTile API, default pass):
     `TileSheet.GetTileImageBounds(int)` bounds-table cache (cleared by `SheetSize`/`SheetWidth`/
     `SheetHeight` setters; arithmetic fallback for out-of-range/oversized/empty sheets) and
     `Layer.DrawNormal` row-depth hoist (the per-tile `layerDepth` multiplies + branch + float `/10000`
     are computed once per row).
* **Expected draw CPU saved (honest estimate, host analysis, to be confirmed on bp43):**
  **~0.25-0.55 ms/frame** total (`draw` 4.7-5.4 -> ~4.3-5.0 ms): sort ~0.10-0.30 ms, per-flush path
  ~0.05-0.12 ms, xTile ~0.05-0.10 ms, EffectPass/SpriteEffect ~0.01-0.03 ms. This is a
  low-risk incremental step, **not** the full tile-layer cache.
* **Artifacts for bp43:** rebuild `MonoGame.Framework.dll` with `bash native/monogame-compat/build.sh`
  (now applies `hotpath3` last; host-built copy in the worktree `out/`, §5) and patch `xTile.dll`
  with the (unchanged, default) `xtile-draw-cache` pass via the normal `stage_patch.sh`/CLI flow
  (`xTile.dll` output 51,200 B, SHA-256 `d036c920…bd6c`). **No `libmgruntime.a` rebuild is needed**
  (only existing `MGG_Buffer_SetData`/`MGG_GraphicsDevice_SetConstantBuffer` P/Invokes are used).

---

## 1. Evidence: where the Draw time is

### 1.1 `fps-profile` v3, farm steady window (`launcher-20261226-215329.log`, window 78: 57 frames)

| slot | per frame | notes |
|---|---:|---|
| `draw` (whole `Game1.Draw`) | **4.74 ms** | `270274 us / 57` |
| `world` (`DrawWorld`) | **3.59 ms** | `204456 / 57` |
| `tile` (4 xTile `Layer.Draw` call sites) | 0.58 ms | `32864 / 57` |
| `loc.draw` (`GameLocation.draw`) | 1.16 ms | `66337 / 57`; includes `obj.draw` 0.84 ms (`47911 / 57`), `loc.floor` 0.17, `loc.water` 0.06, `loc.front` 0.04 |
| `loc.above` (`drawAboveFrontLayer`) | 0.20 ms | includes `tf.draw` 0.08 ms (`4474 / 57`) |
| `weather` | 0.06 ms | |
| `hud` (`drawHUD`) | 0.08 ms | drawn in `_draw` after `DrawWorld` |
| `lighting` / `lightmap` | 0 (not instrumented) | wrappers dropped as non-core in this build; `DrawLighting` + `DrawLightmapOnScreen` still execute every frame |
| **world remainder** | **~1.51 ms** | `world - tile - loc.draw - loc.above - weather` |
| **outside-world remainder** | **~1.15 ms** | `draw - world` = `hud` 0.08 + menu/dialogue/overlay batches + `renderScreenBuffer` + hooks + `debugTimings` |

Windows 74-78 are stable (`draw` 4.70-4.76 ms, `world` 3.59-3.72 ms, `tile` 0.58-0.73 ms,
`obj.draw` 0.62-0.85 ms); the 4.7-5.4 ms spread comes from the later (heavier `update`) windows.

### 1.2 `mg-profile` v2 (same window, 57 frames -> per frame)

| counter | total | per frame | reading |
|---|---:|---:|---|
| `draws` (`indexed`) | 3849 | **67.5** | real `SpriteBatch` flush/`vkCmdDrawIndexed` count |
| `bindDS` | 3849 | 67.5 | one `vkCmdBindDescriptorSets` per draw |
| `descUpdate` = `descHit` | 4134 | 72.5 | 67.5 draws + 5 pipeline changes; descriptor cache hits, `descMiss=0`, `descVkUpdate=0` |
| `mappedWrites` | 4134 | 72.5 | pending mapped-buffer flushes recorded (`MGVK_MarkBufferFlush`) |
| `mappedFlushes` | 114 | 2.0 | actual `vmaFlushAllocation` per frame (deferred to submit) |
| `unifCopy` / `unifReuse` | 285 / 0 | 5 / 0 | uniform copies only on pipeline changes (good: SpriteEffect matrix is stable within a frame) |
| `bindVB` / `bindIB` / `passes` / `viewports` / `scissors` | 285 each | 5 | one pipeline change per batch-state change (why `bindVB` is 5, not 67.5: `_vertexBuffers.Set(buffer, offset 0)` is unchanged between flushes of the same streaming buffer, so the native side skips rebinding) |
| `clears` / `setTargets` | 228 / 798 | 4 / 14 | `_draw` clear, lightmap clear, world clear, UI/screen clear; render-target switches (lightmap, uiScreen/screen, backbuffer) |
| `cpu` (`endCB/flush/submit/present/wait`) | | ~0.6 ms total | present path is not the draw CPU cost |

Control comparison: title screen (12.2 draws/frame, 3 pipeline binds/frame) and loading screen have
proportionally fewer draws, confirming `draws` tracks `SpriteBatch` texture flushes + batch ends.

### 1.3 Cost model (what the 4.7 ms is spent on)

`Game1.DrawWorld` opens/closes ~17 `SpriteBatch` Begin/End pairs per frame (see
`fps-hotpaths.md` §2.2): background layers in `SpriteSortMode.Texture`, the shadows + building layers in
`Deferred`, the big `currentLocation.draw` + front layers + `drawAboveFrontLayer` in `FrontToBack`, the
always-front layers in `Texture`, plus several small Deferred batches (fade/glow, rain, map edges,
farm event, grid, flash). `SpriteBatch.End` runs `Setup()` (states + `EffectPass.Apply`) and
`SpriteBatcher.DrawBatch`:

* `Texture`/`FrontToBack`/`BackToFront` sort `_batchItemList[0.._batchItemCount]` with
  `Array.Sort<T>(array, 0, count)`. Every comparison goes `Comparer<T>.Default` ->
  `IComparable<SpriteBatchItem>.CompareTo` (interface call) -> `float.CompareTo` (another call). The
  FrontToBack world batch holds hundreds of sprites and the background layers ~hundreds of tiles, so this
  is thousands of comparisons per frame - a large part of the world remainder.
* Each flush (67.5/frame) calls `SpriteBatcher.FlushVertexArray` -> `GraphicsDevice.DrawSpriteBatch`:
  `SetUserVertexBuffer` (`vertexDecl.GetHashCode()` + dictionary probe + generic `SetData` validation +
  `fixed` upload -> `MGG.Buffer_SetData`), `Indices = _spriteIndexBuffer` (no-op when unchanged),
  `ApplyState(true)` -> `PlatformApplyState` -> **`ConstantBufferCollection.SetConstantBuffers` calls
  `MGG.GraphicsDevice_SetConstantBuffer` twice (vertex + pixel) on every flush even though the
  SpriteEffect constant buffer is unchanged and already bound**, `Textures.SetTextures` (one P/Invoke on
  texture switch), then `MGG.GraphicsDevice_DrawIndexed` (native descriptor update + bind + draw).
* `SpriteBatch.End` -> `Setup()` -> `_spritePass.Apply()`: `EffectPass.Apply` resolves the pixel sampler
  parameter via an `EffectParameters["Texture"]` string-keyed dictionary lookup on every Apply and calls
  `SpriteEffect.OnApply()`, which (when `TransformMatrix` is set, e.g. the lightmap batch) recomputes
  `TransformMatrix * projection` with a 4x4 matrix multiply every Apply.
* xTile: `XnaDisplayDevice.DrawTile` (already patched by `xtile-draw-cache` in phase 2: TileSheet/
  TileIndex read once, one-entry `TileSheet -> Texture2D` cache) still calls
  `TileSheet.GetTileImageBounds(tileIndex)`, which does `tileIndex % SheetWidth` and `tileIndex /
  SheetWidth` (two integer divisions on ARM64) per tile. `Layer.DrawNormal` computes
  `((float)(j * 16 * pixelZoom + 16 * pixelZoom) + sort_offset) / 10000f` inside the inner tile loop
  for every drawn tile although it only depends on the row index `j`, `pixelZoom` and `sort_offset`.

`obj.draw` (0.84 ms) and most of `loc.draw` are Stardew gameplay code (`Object.draw`, terrain features,
buildings); they are not part of this generic change.

---

## 2. Implemented: `monogame-stardew-hotpath3.patch` (managed MonoGame compat, generic)

File: `native/monogame-compat/patches/monogame-stardew-hotpath3.patch` (20,606 B, SHA-256
`4db9475cd4f28cf3c87e22b2b2c480604822691ff70429e648f8cc782e63d4d0`), applied **last** in
`native/monogame-compat/build.sh` (after `hotpath2`, `asset-load`, `audio-lazy`, `content-eviction`,
`catchup`). No public API change; no new `[DllImport]`.

### 2.1 Inline float-key `SpriteBatcher` sort (`Graphics/SpriteBatcher.cs`, `Graphics/SpriteBatchItem.cs`)

`DrawBatch` sorts with `SortBatchItems(_batchItemList, _batchItemCount)` (introspective sort:
quicksort with median-of-three, insertion sort for partitions <= 16, heapsort fallback at
`2*log2(n)` depth so the worst case stays `O(n log n)`), comparing `item.SortKey` floats directly:
no `Array.Sort` helper, no `Comparer<T>.Default`/`IComparable` dispatch, no `float.CompareTo` call.
`SpriteBatchItem.CompareTo` also compares `SortKey` directly (faster for the legacy path; same ordering
for non-NaN keys, `SortKey` is a layer depth or texture sorting key and never NaN).
**Kill-switch:** `STARDEWMAPI_MG_FASTSORT=0|off|false` (read once) falls back to the upstream
`Array.Sort(_batchItemList, 0, _batchItemCount)`. Tie order between equal keys is unspecified in both
algorithms (upstream `Array.Sort` is itself an unstable introsort).

### 2.2 Dedicated sprite vertex buffer + unvalidated upload (`Platform/Native/GraphicsDevice.Native.cs`, `Platform/Native/VertexBuffer.Native.cs`)

`GraphicsDevice.DrawSpriteBatch` (the only caller is `SpriteBatcher.FlushVertexArray`) now streams the
quad vertices through a dedicated `_spriteVertexBuffer` (same `DynamicVertexBuffer`/`UserOffset`/discard
contract as `SetUserVertexBuffer`, buffer size `Math.Max(vertexCount, 2000)`, disposed in
`PlatformDispose`). The upload uses `VertexBuffer.SetSpriteBatchData(offset, data, count, stride,
options)`: a `fixed (VertexPositionColorTexture*)` + `MGG.Buffer_SetData` with the 24-byte
`VertexPositionColorTexture` layout, skipping `vertexDecl.GetHashCode()` + `_userVertexBuffers`
dictionary probe, the generic `SetData` validation/FastSizeOf and the virtual
`DynamicVertexBuffer.SetData` hop on every flush. `Indices = _spriteIndexBuffer` keeps its existing
reference early-out (`SetIndexBuffer`).

### 2.3 Skip redundant native `SetConstantBuffer` (`Graphics/Shader/ConstantBuffer.cs`, `ConstantBufferCollection.cs`)

`ConstantBuffer.Dirty` is now `internal`; `ConstantBufferCollection` remembers the buffer last sent to
the native device for its stage (`_applied`, reset by `Clear()`, which runs on device reset). In
`SetConstantBuffers`, `buffer.PlatformApply(device, _stage, i)` (the `MGG.GraphicsDevice_SetConstantBuffer`
P/Invoke, plus `Buffer_SetData` when `_dirty`) is only called when `_applied != buffer` or
`buffer.Dirty`. The native side keeps one uniform buffer per stage (`device->uniforms[stage]`); re-sending
the same clean buffer only re-set `uniformsDirty`/bumped `uniformGeneration`. Semantics are unchanged:
* a changed constant buffer (`SetValue` -> `_dirty`) or a different buffer is applied as before;
* a pipeline change in the native runtime sets `uniformsDirty = 0xFFFFFFFF` and bumps
  `uniformGeneration` itself, so the descriptor update still copies the uniforms;
* multi-slot collections track one `_applied` per stage, matching the native single-buffer-per-stage
  behaviour (the last slot applied is the one the native side holds; it is re-sent when the slot order
  changes on a later pass).
Effect: zero `SetConstantBuffer` P/Invokes per `SpriteBatch` flush in steady state (previously 2 per
flush; only matrix/viewport changes trigger one).

### 2.4 Cached `EffectPass` sampler parameters (`Graphics/Effect/EffectPass.cs`)

`SetShaderSamplers` resolves `_effect.Parameters[sampler.parameter]` once per pass
(`_vertexSamplerParams`/`_pixelSamplerParams`, lazily built on first `Apply` from that pass's
`_effect`) and then indexes the array; `null` parameters are handled. Removes the string-keyed
dictionary lookup from every `SpriteBatch.End` -> `Setup()` -> `_spritePass.Apply()`.

### 2.5 Cached `SpriteEffect` transform matrix (`Graphics/Effect/SpriteEffect.cs`)

`OnApply` remembers the `TransformMatrix` value and viewport used for `_lastMatrix`; when
`TransformMatrix` and the projection (viewport size) are unchanged since the last Apply, it returns
without recomputing `TransformMatrix * _projection`. `_matrixParam.SetValue` is still only called when
the resulting matrix actually changes (phase-1 hotpath behaviour kept).

---

## 3. Implemented: `xtile-draw-cache` pass parts 4-5 (xTile.dll, generic)

File: `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/XtileDrawCachePass.cs` (existing default xTile
pass; parts 1-3 - DrawTile lookup cache, lazy tilesheets + seasonal fallback, preload/loaded-sheet
helpers - are unchanged). Both additions are **optional/best-effort**: if the xTile shape does not match
they are skipped and the rest of the pass still applies.

### 3.1 `TileSheet.GetTileImageBounds(int)` bounds-table cache

Adds `private Rectangle[] _tileBoundsCache` to `xTile.Tiles.TileSheet` and rewrites
`GetTileImageBounds(int)`:
* on first use, builds a `Rectangle[SheetWidth * SheetHeight]` table
  (`cache[y * width + x] = new Rectangle(16 * x, 16 * y, 16, 16)`) when `width >= 1`, `height >= 1` and
  `width * height <= 16384`; stores it in `_tileBoundsCache`; subsequent calls return
  `cache[tileIndex]` for `(uint)tileIndex < (uint)cache.Length` (one array load instead of two integer
  divisions per tile, no `%`/`/`);
* out-of-range indices, empty/oversized sheets keep the original
  `new Rectangle(16 * (tileIndex % m_sheetSize.Width), 16 * (tileIndex / m_sheetSize.Width), 16, 16)`
  arithmetic (including the `DivideByZeroException` for width 0);
* the `SheetSize`, `SheetWidth` and `SheetHeight` setters clear `_tileBoundsCache` (one
  `this._tileBoundsCache = null` before `ret`), so a mod/game changing sheet dimensions after a draw
  rebuilds the table.
Memory: 16 B per tile, bounded to 16384 entries (256 KiB) per TileSheet instance; the table dies with
the sheet (content eviction already disposes non-current sheets).

### 3.2 `Layer.DrawNormal` row-depth hoist

The original `DrawNormal` inner tile loop contains (verified on the real `xTile.dll` 1.0.0.0 IL):

```
IL_020c: ldc.r4 0.0 ; stloc.s layerDepth
IL_0213: ldarg.s sort_offset ; ldc.r4 0.0 ; blt.un.s afterDepth
IL_021c: ldloc.s row ; ldc.i4.s 16 ; ldarg.s pixelZoom ; mul ; mul
         ldc.i4.s 16 ; ldarg.s pixelZoom ; mul ; add ; conv.r4
         ldarg.s sort_offset ; add ; [conv.r4] ; ldc.r4 10000 ; div ; stloc.s layerDepth
IL_0237: ldarg.1 ; ldloc.s tile ; ldloc.s location ; ldloc.s layerDepth ; callvirt DrawTile
```

The pass adds one float local `rowDepth` (V_18) and:
* inserts the same computation **once per outer (row) loop iteration**, right before the inner-loop init
  branch (`ldloc startColumn; stloc innerColumn; br innerHead`), using the row local `j`, `pixelZoom`
  and `sort_offset` (`ldarg.s`/`ldloc` forms and the optional redundant `conv.r4` after the float add
  are both accepted: xTile 1.0.0.0 has it, Roslyn net11 does not);
* replaces the per-tile depth block with `ldloc rowDepth; stloc layerDepth` + `nop`s.

Result: identical `(tile, x, y, layerDepth)` sequence (same `blt.un` NaN/negative semantics, same
per-row depth), but the integer multiplies, branch and float division run once per visible row instead
of once per drawn tile. The edit is matched instruction-by-instruction; any unexpected IL leaves
`DrawNormal` untouched. `BeforeDraw`/`AfterDraw` events, `_skipMap`/dirty rows, `Wrap`, negative
viewports, `location2` advance and `DrawTile` virtual/interface calls are untouched.

---

## 4. Verification performed (host only; no console run)

| Check | Result |
|---|---|
| Patch apply order on clean MonoGame v3.8.6.1 (`switch` -> `compat` -> `hotpath` -> `hotpath2` -> `asset-load` -> `vorbis` -> `audio-lazy` -> `content-eviction` -> `catchup` -> `hotpath3`) with GNU patch (Git Bash) | **PASS**, 0 rejects |
| Host `dotnet build MonoGame.Framework.Native.csproj -c Release` (net11 SDK, clean tree + all patches) | **PASS**, 0 errors, same warning set as baseline (31 unique: upstream + CS8500 x2); DLL **796,160 B** (baseline without hotpath3: 794,112 B), SHA-256 `7bce64922d8b8b821bc962681af89bae620f2801a4c88a232ec4d4d495ee52f6` (host build; container hash differs because of the PDB path) |
| `dotnet run --project native/monogame-compat/tests/SortCheck -c Release -- <built DLL>` | **PASS**: 108 sort cases (sizes 0,1,2,3,4,5,15,16,17,18,31,32,33,64,100,257,1000,4096; random/duplicates/all-equal/sorted/reversed/two-values) + `CompareTo` ordering |
| `GamePatcher.Cli apply --game-dir xTile.dll --pass xtile-draw-cache` on real desktop `xTile.dll` (game 1.6.15) | **Applied, verified=True**, 9 edits: DrawTile 67->80 instr, LoadTileSheet 12->9, DisposeTileSheet 6->9, GetTileImageBounds 18->108 (+ set_SheetSize 4->7, set_SheetWidth 5->8, set_SheetHeight 5->8), Layer.DrawNormal 297->317 (19 locals, one `/10000f` left); output `xTile.dll` **51,200 B**, SHA-256 `d036c9209b9f1ded8f406ddfe1ebcaad2240d96061227bbab081a88550abbd6c`, MVID unchanged |
| `dotnet test tests/StardewMAPI.Nx.GamePatcher.Tests -c Release` | **221/221 pass** (includes the updated `XtileLazyRealDllTests` real-DLL assertions for `_tileBoundsCache`/setters/`DrawNormal` and the new `XtileLayerHotpathTests` fixture behaviour tests: bounds table for in-range/out-of-range indices, invalidation via SheetWidth/SheetHeight/SheetSize, oversized-sheet fallback, zero-width DivideByZero, and 15 viewport/offset/sort_offset cases comparing every `DrawTile` call with the original algorithm) |
| `dotnet build StardewMAPI-nx.sln -c Release` | **PASS**, 0 warnings, 0 errors |
| Solution tests | only `GamePatcher.Tests` is affected by this branch (fixture xTile + pass); other test projects do not reference the changed code. Two captured partial runs (72 KB logs, runner output truncated by the harness) showed `Patcher.Tests` 75/75 and `Cli.Tests` 214/214 passed; the authoritative full run of the affected project is `GamePatcher.Tests` 221/221 |

Not verified here: Switch AOT compile/link (coordinator build), hardware visual/A-B (bp43), and actual
ms savings (need bp43 `fps-profile`/`mg-profile`).

---

## 5. Artifacts for bp43

| Artifact | Where | Size | SHA-256 | Action |
|---|---|---:|---|---|
| `monogame-stardew-hotpath3.patch` | `native/monogame-compat/patches/` (committed) | 20,606 B | `4db9475cd4f28cf3c87e22b2b2c480604822691ff70429e648f8cc782e63d4d0` | `build.sh` applies it automatically (list/hash/patch step updated) |
| `MonoGame.Framework.dll` (all patches incl. hotpath3) | worktree `native/monogame-compat/out/MonoGame.Framework.dll` (+ `.sha256`, git-ignored) | 796,160 B | `7bce64922d8b8b821bc962681af89bae620f2801a4c88a232ec4d4d495ee52f6` (host build) | copy into the bp43 stage **or** rebuild with `bash native/monogame-compat/build.sh` in the pinned container (canonical hash; `.cache/src` clean tree + all 10 patches was verified on host) |
| patched `xTile.dll` | produced by `stage_patch.sh` / `GamePatcher.Cli apply` (`xtile-draw-cache`, default pass) | 51,200 B | `d036c9209b9f1ded8f406ddfe1ebcaad2240d96061227bbab081a88550abbd6c` | normal apply flow; pass code changed, so re-run apply (previous bp42 xTile.dll was 49,664 B) |
| `libmgruntime.a` | unchanged | - | - | **no rebuild required** (no native API/counter changes; uses existing `MGG_Buffer_SetData`/`MGG_GraphicsDevice_SetConstantBuffer`) |
| `StardewMAPI.Nx.GamePatcher(.Cli).dll` | host build of solution / CLI | - | - | rebuild via normal solution build (pass code changed) |

bp43 A/B reading: compare `fps-profile` `draw`/`world`/`tile` and `mg-profile` `draws`/`descUpdate`
with bp42. Expected: `draws` unchanged (~67/frame; same texture flushes), `descUpdate` unchanged
(67.5 + 5) but per-flush CPU lower; `world`/`draw` lower by ~0.25-0.55 ms; `tile` max lower by
~0.03-0.08 ms. Kill-switch A/B without rebuilding: add `STARDEWMAPI_MG_FASTSORT=0` to the `[mono] env =`
line in `aot_config.ini` to restore only the upstream `Array.Sort` and isolate the sort contribution.
The xTile changes can be A/B'd by applying `--pass` list without `xtile-draw-cache` on `xTile.dll`.

---

## 6. Risks and limitations

* **Sort tie order.** Equal `SortKey` items (same layer depth / same texture key in `Texture` mode) may
  come out in a different order than with the upstream unstable `Array.Sort` - the same class of
  unspecified order as before, but not bit-identical for overlapping equal-depth sprites. Kill-switch
  `STARDEWMAPI_MG_FASTSORT=0`. Sorting keys/thresholds: partitions <= 16 use insertion sort, heapsort
  fallback at `2*floor(log2(n))` depth.
* **Constant-buffer skip.** Mirrors the native single-uniform-buffer-per-stage model (the native
  `SetConstantBuffer` already ignores the slot index, TODO in `MGG_Vulkan.cpp`); `_applied` is reset by
  `Clear()` on device reset. A constant buffer that changed bytes (`Dirty`) or a different buffer is
  always sent; pipeline changes in the native runtime still force uniform copies. Only SpriteEffect's
  matrix constant buffer is affected in vanilla play (no per-flush P/Invokes).
* **Sprite vertex buffer.** Dedicated 2000-vertex (48 KB) dynamic buffer per device, disposed with the
  device; the same `UserOffset`/discard behaviour and 24-byte layout as before. The fixed stride 24 is
  the `VertexPositionColorTexture` layout (`StructLayout(Sequential, Pack=1)`: 12 + 4 + 8 bytes).
* **xTile bounds table.** Adds one private field to `TileSheet` (no public API change); memory bounded
  to 256 KiB per sheet; cleared by all sheet-size setters; out-of-range indices and empty/oversized
  sheets use the original arithmetic. A mod that mutates `m_sheetSize` fields directly via reflection
  would bypass the setters (not a supported pattern).
* **xTile row-depth hoist.** Pure code motion of a deterministic float expression per row (same
  operand order and types, `blt.un` on `sort_offset` preserved, including NaN -> depth 0); affects
  only `Layer.DrawNormal` (non-wrapped layers; `DrawWrapped` is untouched). `BeforeDraw`/`AfterDraw` and
  the virtual `DrawTile` call are unchanged. If another xTile build differs in shape the edit is
  skipped (no failure). The method grows by 20 instructions (nops kept at the old block); Mono AOT/LLVM
  removes nops.
* **Not touched (still open):** `obj.draw`/`loc.draw` game-side work, `DrawLighting`/`DrawLightmapOnScreen`
  render-target topology, `renderScreenBuffer` blend/depth states, SMAPI hook overhead.
* **Diagnostic note:** in bp41 `fps-profile` the `lighting`/`lightmap` slots were dropped (0), so the
  1.5 ms world remainder mixes batch/sort/flush cost with lighting passes; bp43 will not separate them
  until those wrappers are restored or new slots are added.

---

## 7. Not implemented: static xTile layer geometry cache (analysis for the next step)

Why not done here: the win is real (`tile` 0.58 ms + `world` remainder flush/vertex overhead), but it
needs (a) a **new compat API** for xTile to draw cached layer geometry (xTile cannot touch
`SpriteBatcher`/`SpriteEffect` internals), and (b) a cache-invalidation contract for tile edits, which
mods (Content Patcher at load time; mods/events changing `StaticTile.TileIndex` at runtime) can perform
through xTile APIs that do not all notify the layer (`TileArray` setter calls `MarkRowDirty` only for
non-null values; direct `StaticTile.TileIndex` sets do not notify at all).

Sketch that fits the existing architecture:
1. Compat (`SpriteBatch`): add a generic bulk API, e.g. `DrawCachedQuads(Texture2D texture,
   VertexBuffer vertices, int quadCount)` for direct draws (bind cached static VB + shared quad index
   buffer, `ApplyState(true)`, `MGG.GraphicsDevice_DrawIndexed`) and `DrawQuads(Texture2D, quad array,
   quadCount, depth)` for enqueuing into the current sorted batch.
2. xTile pass (extend `xtile-draw-cache` or a follow-up pass): per `Layer` (small LRU on the device,
   4-8 layers, VBs disposed on eviction) cache visible static-tile quads grouped by tilesheet texture
   with `Layer.DrawNormal` fast path when `displayDevice` is exactly `XnaDisplayDevice` and no
   BeforeDraw/AfterDraw handlers are attached: background/alwaysFront layers (drawn alone in `Texture`
   mode batches) and building layers (last items of the `Deferred` batch) can flush pending items and
   draw cached VBs directly; the front layer (inside `FrontToBack` with objects) can only enqueue
   cached quads. `AnimatedTile`s stay on the dynamic `DrawTile` path. Invalidate on viewport/offset/zoom/
   sort_offset, a layer geometry version bumped by `Layer.MarkRowDirty`/`TileArray` setter/
   `StaticTile.TileIndex` setter/`Layer.LayerSize` setter, a device texture-binding version bumped by
   `LoadTileSheet`/`DisposeTileSheet`/`LoadTileSheetTexture`, and a TileSheet geometry epoch bumped by the
   sheet-size setters. Kill-switch env e.g. `STARDEWMAPI_XTILE_LAYERCACHE=0`.
3. Expected gain (estimate): standing still near-full hit rate -> `tile` 0.58 ms -> ~0.1-0.2 ms and
   ~0.1-0.2 ms less flush/sort work (~0.5-0.7 ms/frame); walking rebuilds the visible window per frame
   and is roughly neutral-to-slightly-better. Risk: medium-high (visual correctness under mods,
   Harmony-patched `DrawTile`/layer hooks, seasonal tilesheets, split-screen); needs hardware A/B and a
   mod-edit test plan.

---

## 8. Files changed (branch `feat/fps3-draw`, from `main` `762939c`)

| Path | Change |
|---|---|
| `native/monogame-compat/patches/monogame-stardew-hotpath3.patch` | **new**: managed draw hot-path 3 (inline SpriteBatcher sort + kill-switch, dedicated sprite vertex buffer + unvalidated upload, constant-buffer apply skip, EffectPass sampler parameter cache, SpriteEffect transform matrix cache) |
| `native/monogame-compat/build.sh` | apply/hash/validate `monogame-stardew-hotpath3.patch` last; header docs |
| `native/monogame-compat/README.md` | hotpath3 row, `tests/SortCheck` row, kill-switch note |
| `native/monogame-compat/tests/SortCheck/{SortCheck.csproj,Program.cs}` | **new**: runnable self-check of the built DLL's sort (108 cases + CompareTo) |
| `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/XtileDrawCachePass.cs` | parts 4-5: `TileSheet.GetTileImageBounds` bounds-table cache (+ setters invalidation, fallback arithmetic), `Layer.DrawNormal` row-depth hoist (best-effort, pattern-validated); description/notes updated |
| `tests/StardewMAPI.Nx.GamePatcher.Tests/Fixtures/FixtureXtile/XtileTypes.cs` | fixture: `Size` struct, `TileSheet` backed by `m_sheetSize` with SheetSize/SheetWidth/SheetHeight setters, `xTile.Layers.Layer` mirroring `Draw`/`DrawNormal`, `IDisplayDevice` + `RecordingDisplayDevice` |
| `tests/StardewMAPI.Nx.GamePatcher.Tests/XtileLayerHotpathTests.cs` | **new**: fixture behaviour tests for the bounds cache and the DrawNormal hoist (positions/depths vs original algorithm) |
| `tests/StardewMAPI.Nx.GamePatcher.Tests/XtileLazyRealDllTests.cs` | real-DLL assertions for `_tileBoundsCache`, setters, `DrawNormal` 19 locals / single `/10000f` |
| `docs/research/fps3-draw.md` | this report |
