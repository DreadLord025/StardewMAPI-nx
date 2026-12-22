# CPU hot paths of the Stardew Valley frame — phase 2 (`fps-profile` v2, xTile draw-cache pass, compat buffer-pin patch)

Date: 2026-12-22
Author: research/implementation subagent (Tier C), branch `work/fps-hotpaths-2` (from main `02af8b6`; base already contains phase 1)
Scope: continue phase 1 (`docs/research/fps-hotpaths.md`) with a deeper analysis of the per-frame cost of the
main thread — xTile tile loop, `GameLocation.draw` / `drawAboveFrontLayer` grid loops, lighting, the
`UpdateWhenCurrentLocation` / `updateEvenIfFarmerIsntHere` update path, allocations — and ship the safe,
low-risk optimisations and profiling improvements that follow from it.
Status: `fps-profile` v2 (20 slots + max line), the new `xtile-draw-cache` GamePatcher pass (target `xTile.dll`)
and compat patch 2 (fixed-pointer buffer uploads) are implemented and verified on host with the real 1.6.15.24356
assemblies; **not yet measured on hardware**. No full AOT/NSP build was run by this agent. Nothing in `main`
was touched, and nothing was loaded from the save/content/GUI/OSK paths.

> **Follow-up (branch `work/perf-logging`, 2026-12-22):** the hardware logs pinned the periodic 1 Hz 40–90 ms frame
> stall on `FpsProfile.Print`'s `GC.GetTotalMemory(false)` call (major-heap walk under `LOCK_GC`, 60–75 ms in world,
> every window). It is replaced by `GC.GetTotalAllocatedBytes(false)`, printed as `allocDelta=<KiB>kB` (see §2.8,
> §3.1.1); the launcher log writer was also made asynchronous on the same branch (`launcher-log-buffering.md`).

---

## 0. TL;DR

* **Where the time goes (phase 2 static result).** The frame is still main-thread CPU bound (Core0 97–99 %).
  Inside `DrawWorld` the *managed game-side* draw cost is dominated by two families of per-tile grid loops:
  1. **xTile**: 4 layers × `Layer.DrawNormal` visible-tile rectangle (≈ 21 × 12 ≈ 250 cells/layer at
     `pixelZoom = 4`, so up to ≈ 1 000 `XnaDisplayDevice.DrawTile` calls per frame when all 4 layers are
     populated). Each `DrawTile` previously evaluated `Tile.TileSheet` and `Tile.TileIndex` **3–5 times**
     (each getter is a virtual call; on animated tiles it re-computes the animation frame with a modulo and a
     division every time), then hashed the tile sheet in
     `Dictionary<TileSheet,Texture2D>.TryGetValue`, per tile.
  2. **`GameLocation.draw` / `drawAboveFrontLayer`**: viewport tile-grid walks over
     `NetDictionary<Vector2, Object>` (≈ 20 × 11 `TryGetValue` per frame) and
     `NetDictionary<Vector2, TerrainFeature>` (≈ 24 × 19 lookups per frame), each hit calling a virtual
     `draw`.
* **What phase 2 implements.**
  1. **`fps-profile` v2** — the diagnostic pass now has **20 slots** (the 15 method slots of phase 1 plus 5
     *call-site* slots: `tile`, `obj.draw`, `tf.draw`, `obj.upd`, `tf.upd`), a **max line**
     (`fps-profile-max: frame=..us …`) next to the average line, and widens short branches before inserting so
     large methods cannot overflow a 1-byte branch offset. This is the instrument that will tell us, on
     hardware, whether the frame is `tile`, `obj.draw`, `loc.draw` or `update` bound.
  2. **`xtile-draw-cache`** — a new default GamePatcher pass for the `xTile` target slot that rewrites
     `xTile.Display.XnaDisplayDevice.DrawTile` to read `TileSheet`/`TileIndex` once per call and to keep a
     one-entry `_lastTileSheet` → `_lastTexture` cache (cleared by `LoadTileSheet`/`DisposeTileSheet`), so
     consecutive tiles of the same sheet skip the dictionary lookup and animated-tile frame math is done
     once per tile instead of 3–5 times.
  3. **Compat patch 2** (`monogame-stardew-hotpath2.patch`) — `VertexBuffer`/`IndexBuffer` `PlatformSetData`
     pin the caller array with a `fixed` pointer instead of `GCHandle.Alloc`/`Free` on every dynamic buffer
     upload (one pin-handle allocation + free removed per `SpriteBatch` flush).
  4. Tooling/docs: CLI `--help`, `scripts/stage_patch.sh` (header, usage, `patch.json` note) and the compat
     README updated for the new pass/flags.
* **Expected hardware impact (honest numbers).** Phase 2 is deliberately conservative: the xTile cache saves
  roughly a few tens of nanoseconds per tile (≈ 0.03–0.15 ms/frame at ≈ 1 000 tiles), the `fixed` pin saves a
  few µs/frame, and the diagnostic build adds ≈ 20–40 µs/frame of Stopwatch work. **The large win on the
  console is expected from the phase-1 native/compat patches, which the currently measured v2 NSP does not
  contain yet** (`fps-hotpaths.md` §4–5). Phase 2's main deliverables are the *deeper map of the frame* and
  the *instrumentation* that will show the next real target on hardware.
* **The 1 Hz 40–90 ms stall was the profiler itself (fixed in the `work/perf-logging` follow-up).** Every
  in-world window in the `final2` hardware log had a ≥ 40 ms worst frame (237/237; p10 71.7 ms, median 83 ms,
  p90 93 ms) while the profiled slots were tiny on that frame; the FPS analysis attributed it to
  `FpsProfile.Print`'s `GC.GetTotalMemory(false)`, which on Mono walks the whole major heap under `LOCK_GC`
  (0.24–3.6 ms on the title-screen heap, 60–75 ms in world). It is now `GC.GetTotalAllocatedBytes(false)`
  (`allocDelta=<KiB>kB`), an O(1) cached-counter read. Removing the ~70 ms/60-frame stall predicts
  `avg` ≈ 16.3–16.4 ms (the measured in-world median of 17.53 ms minus ~1.17 ms/frame) at a steady 60 fps,
  with no periodic max-frame spike (§2.8).
* **No native (`libmgruntime.a`) rebuild is needed** for any phase-2 change: the native library hashes from
  phase 1 stay (`077f6614…` default, `33acdedb…` with `MGRUNTIME_PROFILE=1`).

---

## 1. Hardware context and baseline

| Item | Value |
|---|---|
| Console | Switch v2 (Mariko), HOS 23.6.0, NVK Vulkan, Mono LLVM AOT + dedup, NPCMapLocations enabled |
| Currently measured NSP | `7d53334f…` — **does not include** the phase-1 hot-path patches (native, compat or GamePatcher) |
| Measured FPS | avg ≈ 60, range 44.3–68.4, dips in vegetation-heavy scenes |
| Core use | Core0 (main/game) 97–99 %, Core1 idle, Core2 (SDL/FAudio) ≈ 6–7 %, GPU ≈ 25–28 % |
| Available cores | 3 (Core0–2). Worker offload for game logic was investigated and **not** attempted: game state and
  Mono arrays are not safe to touch from another thread without a redesign, and the only idle core (Core1) is
  already a better fit for the existing `[mono]`/`MESA_VK_ENABLE_SUBMIT_THREAD` knobs (multicore branch). |
| Branch rule | `work/fps-hotpaths-2` only; `main` untouched; no AOT/NSP build |

What this means for prioritisation: a change is worth shipping only if it is (a) provably semantics-preserving
on the exact 1.6.15 assemblies, (b) cheap to verify by tests on the host, and (c) measurable with
`fps-profile`/`mg-profile` on hardware. Phase 2 follows that filter.

---

## 2. Deeper static analysis of the frame (real 1.6.15.24356 IL, decompiled with `ilspycmd`)

### 2.1 xTile: `Layer.Draw` → `XnaDisplayDevice.DrawTile`

`Game1.DrawWorld` calls `Layer.Draw` exactly 4 times (background, building, front, always-front layers;
`Game1.cs` 13931, 14002, 14073, 14084), always with `pixelZoom = 4`. `Layer.Draw` → `DrawNormal`:

```csharp
int tilePx = pixelZoom * 16;                         // 64
Location origin = new Location(Wrap(viewport.X, 64), Wrap(viewport.Y, 64));
int rows = 1 + (viewport.Height - 1) / 64;           // +1 more if origin.Y != 0
int cols = 1 + (viewport.Width  - 1) / 64;           // +1 more if origin.X != 0
// _skipMap[col,row] = number of consecutive empty tiles (re-baked only for dirty rows)
for (int j = top; j < bottom; j++) {
    for (int k = left; k < right; k += skip) {
        skip = _skipMap[k, j];
        Tile tile = m_tiles[k, j];
        if (tile != null) {
            float layerDepth = sort_offset >= 0 ? ((j * 64 + 64) + sort_offset) / 10000f : 0f;
            displayDevice.DrawTile(tile, location, layerDepth);   // interface call → XnaDisplayDevice.DrawTile
        }
        location.X += 64 * skip;
    }
    location.Y += 64;
}
```

Per visible non-null tile, the original `XnaDisplayDevice.DrawTile` (67 IL instructions) did:

```csharp
if (tile != null) {
    Rectangle r = tile.TileSheet.GetTileImageBounds(tile.TileIndex);   // getter ×2
    if (!m_tileSheetTextures.TryGetValue(tile.TileSheet, out var tex)) {  // getter again (3rd)
        LoadTileSheet(tile.TileSheet);                                 // 4th getter
        tex = m_tileSheetTextures[tile.TileSheet];                     // 5th getter
    }
    if (!tex.IsDisposed) {
        m_tilePosition.X = location.X; m_tilePosition.Y = location.Y;
        m_sourceRectangle.X/Y/Width/Height = r.X/Y/Width/Height;
        DrawImpl(tile, location, layerDepth, tex);                     // virtual → SpriteBatch.Draw
    }
}
```

Cost per tile in the original code:

* `Tile.TileSheet` / `Tile.TileIndex` are virtual properties. `StaticTile` returns a field; **`AnimatedTile`
  computes the current frame from `TileTile.ElapsedTime` with a modulo and a division on every read**, so
  every tile sheet / index read re-does that arithmetic (2 getter calls × 2–3 reads = up to 5× the animation
  math per tile).
* `TileSheet.GetTileImageBounds(int)` performs `16 * (idx % SheetWidth)` and `16 * (idx / SheetWidth)` —
  two integer divisions per tile on ARM64 (`sdiv`, ~20 cycles each, not cheap even when `SheetWidth` is a
  loop-invariant runtime value).
* `Dictionary<TileSheet,Texture2D>.TryGetValue` per tile: reference-hash (`RuntimeHelpers.GetHashCode`),
  bucket probe and `EqualityComparer<TileSheet>.Default.Equals` (virtual `Equals`) — a dictionary lookup for
  a value that is almost always the same tile sheet as the previous tile (sprite sheets are 16–32 tiles wide;
  a map row of 20 tiles mostly shares 1–3 sheets).
* `GraphicsResource.IsDisposed` is a virtual call per tile and stays (behaviour must be preserved: a disposed
  texture is not drawn).

### 2.2 `GameLocation.draw(SpriteBatch)` (slot `loc.draw`, wrapper slots `obj.draw`)

Decompiled `GameLocation.cs` 16034–16190 (657 IL instructions, 78–… branches). Per frame:

* `objects` walk: for `l = viewport.Y/64 - 1 … (viewport.Y+Height)/64 + 3` and
  `m = viewport.X/64 - 1 … (viewport.X+Width)/64 + 1` (≈ 20 × 11 cells at 1280×720):
  `objects.TryGetValue(new Vector2(m, l), out Object obj)` — `NetDictionary<Vector2, Object>` lookup with a
  `Vector2` key per cell — and `obj.draw(b, m, l)` for each hit (two call sites → wrapped as `obj.draw`).
* separate loops for `temporarySprites`, `furniture`, `largeTerrainFeatures` (virtual `draw`),
  `critters`, `resourceClumps`, buildings, `interiorDoors`, debris, and the player.
* No per-frame allocations in this path itself (`Vector2` key is a reused local struct; enumerators are
  structs).

### 2.3 `GameLocation.drawAboveFrontLayer(SpriteBatch)` (slot `loc.above`, wrapper slot `tf.draw`)

Decompiled `GameLocation.cs` 16192–16210 (69 IL): grid
`i = viewport.Y/64 - 1 … (viewport.Y+Height)/64 + 7`,
`j = viewport.X/64 - 1 … (viewport.X+Width)/64 + 3` (≈ 24 × 19 = 456 cells) →
`terrainFeatures.TryGetValue(key, out TerrainFeature f) && !(f is Flooring)` → `f.draw(b)` (virtual:
`Grass.draw`, `Tree.draw`, `Bush.draw`, `HoeDirt.draw`, …). `Grass.draw` can draw up to `numberOfWeeds`
(3 default, more when overgrown) rotated blades; `Tree.draw` draws 2–3 sprites plus a shadow and reads
`Tree.TryGetData`.

### 2.4 Lighting (`DrawLighting` slot `lighting`, `DrawLightmapOnScreen` slot `lightmap`)

* `allocateLightmap(width, height)`: `lightmapW = (width/zoom + 64) / (lightingQuality/2)`,
  `lightmapH = (height/zoom + 64) / (lightingQuality/2)`; at 1280×720, zoom 1, quality 4 → **672 × 392**
  `RenderTarget2D` (`PreserveContents`), allocated only when the size changes.
* `DrawLighting` per frame: `SetRenderTarget(lightmap)` → `Clear` → `Begin(NonPremultiplied, PointClamp,
  transform)` → full-screen ambient quad + `foreach currentLightSources → LightSource.Draw` → `End` →
  `SetRenderTarget(target)`: one extra render pass and pipeline/descriptor re-binds per frame (counted by
  `mg-profile` draw/state counters).
* `DrawLightmapOnScreen`: `Begin(lightingBlend, LinearClamp)` with a viewport switch, draws `lightmap`
  scaled by `lightingQuality/2`, `End`.

### 2.5 Update path (`update` slot, `upd.loc`, `loc.upd`, `loc.upd2`, `obj.upd`, `tf.upd`)

`Game1.Update` → `UpdateLocations` → `Utility.ForEachLocation(location => _UpdateLocation(location, time))`:
`UpdateWhenCurrentLocation(time)` only for the current/inhabited location, `updateEvenIfFarmerIsntHere(time)`
for **every loaded location** (~80 in a farm save). `GameLocation.UpdateWhenCurrentLocation` (965 IL,
244 decompiled lines):

* `updateMap()`, `wasUpdated` guard, `_mapSeatsDirty` → `UpdateMapSeats()`;
* `furnitureToRemove.Update(this)` + `furniture[i].updateWhenCurrentLocation(time)` loop;
* `AmbientLocationSounds.update(time)`;
* `critters?.RemoveAll((Critter c) => c.update(time, this))`;
* `debris.RemoveWhere((Debris d) => d.updateChunks(time, this))`;
* `projectiles.RemoveWhere((Projectile p) => p.update(time, this))`;
* `_activeTerrainFeatures` reverse loop (an `InternalTickDelegate` per feature) ;
* `largeTerrainFeatures?.RemoveWhere((LargeTerrainFeature f) => f.tickUpdate(time))`;
* `resourceClumps` loop;
* `objects.Lock(); foreach (Object o in objects.Values) o.updateWhenCurrentLocation(time); objects.Unlock()`
  — **every object in the location, not only visible ones** (two call sites → `obj.upd`);
* `terrainFeatures` tick loop (`tickUpdate` returns bool → two call sites → `tf.upd`);
* player-adjacent 3×3 tile probes and sign checks, animals, buildings.

Allocation note: the four `RemoveAll`/`RemoveWhere` lambdas above capture `this`/`time`, so each call
allocates a display-class closure + two delegates (≈ 12 small objects ≈ 0.5–1 kB per frame for the current
location). That is ~30–60 kB/s at 60 fps — visible in `allocDelta`/`gc` if it mattered, but not a per-frame
GC trigger by itself; it is listed as a candidate, **not** changed in phase 2 (game-logic edit, needs a
behaviour test and a profile showing GC pressure).

### 2.6 Draw-path allocations

The hot draw loops are allocation-free: struct rectangles/vectors, pooled `SpriteBatchItem`, `_skipMap`
int[,] reused. `Game1.drawHUD` only walks `objects.Pairs` when the player has profession 17 (Tracker) and is
outdoors — one of the heaviest HUD paths when active. `renderScreenBuffer` does `spriteBatch.Draw(target_screen,
…)` (BlendState.Opaque) then `Begin(AlphaBlend) → Draw(uiScreen) → End` every frame: two more flushes and a
blend-state rebind; `uiScreen` is a full-screen render target composite. No change made (it is rendering
topology, needs hardware measurement).

### 2.7 Where phase 2 acts, and what it leaves alone

| Hotspot (phase 2 finding) | Instrumentation | Phase 2 change | Left for later |
|---|---|---|---|
| xTile `DrawTile`: 3–5 virtual getter calls + `GetTileImageBounds` div/mod + `Dictionary.TryGetValue` per tile, ×≈ 1 000 tiles/frame | slot `tile` (×4 `Layer.Draw` calls) + `fps-profile-max` | **`xtile-draw-cache`** pass: read once + one-entry sheet→texture cache | batching tiles into fewer `SpriteBatch.Draw` calls; `Layer.DrawNormal` IL changes |
| `GameLocation.draw` object grid + `Object.draw` | slots `loc.draw`, `obj.draw` | none (measured only) | cache `objects.TryGetValue` misses; object draw caching is game logic, not safe blind |
| `drawAboveFrontLayer` terrain-feature grid + `TerrainFeature.draw`/`tickUpdate` | slots `loc.above`, `tf.draw`, `tf.upd` | none (measured only) | grass/tree internals are game logic |
| `UpdateWhenCurrentLocation` closure allocations, `objects.Values` loop | slots `loc.upd`, `obj.upd`, `gc`/`allocDelta` | none (measured only) | closure-free rewrite is a game-logic edit; revisit if hardware shows GC |
| Lighting/lightmap RT + extra pass | slots `lighting`, `lightmap` | none | render-target topology changes need hardware A/B |
| Dynamic buffer upload per `SpriteBatch` flush | `mg-profile` counters | **compat patch 2**: `fixed` pin instead of `GCHandle.Alloc/Free` | the vertex upload itself is inherent to the API |
| Worker offload | — | **not done** (not safe: main-thread game state, 3 usable cores, Core1/Core2 reserved for GC/audio) | `[mono] env` + `MESA_VK_ENABLE_SUBMIT_THREAD=1` (multicore branch) |

---

### 2.8 The 1 Hz 40–90 ms frame stall: `GC.GetTotalMemory` in `FpsProfile.Print` (hardware finding)

The `final2` hardware log (`build-final/hw-logs2/launcher-20261222-184815.log`, `--fps-profile` build) shows a
worst-frame spike of ~70–90 ms in **every** in-world window, once per second, with the profiled slots small on
that frame (e.g. `fps-profile-max: frame=69749us update=2277us draw=2193us world=1524us`). Across the 237
in-world windows (index ≥ 60) the max frame is ≥ 40 ms in all 237 (p10 71.7 ms, median 83.0 ms, p90 93.0 ms)
and the per-window average has median 17.53 ms; the title screen before any load has no such spike.

The FPS analysis traced it to the diagnostic itself: `FpsProfile.Print` called `GC.GetTotalMemory(false)` for
`heapDelta`. On Mono that is `ves_icall_System_GC_GetTotalMemory` → `mono_gc_get_used_size()` →
`sgen_gc_get_used_size()` (`src/mono/mono/sgen/sgen-gc.c`), which takes `LOCK_GC` and calls
`sgen_major_collector.get_used_size()` — a `major_iterate_objects(SWEEP_ALL)` walk over the whole major heap.
Measured cost: 0.24–3.6 ms on the small title-screen heap, **60–75 ms in world**, once per second.

**Fix.** The per-second `Print` must not sample the heap. `GC.GetAllocatedBytesForCurrentThread()` (O(1)
thread-local counter) exists in the full desktop `System.Private.CoreLib.dll` and its runtime icall
`ves_icall_System_GC_GetAllocatedBytesForCurrentThread` is linked, **but it is absent from the trimmed BCL
CoreLib actually used by the AOT build** (`build-final/.../aot/trimmed/System.Private.CoreLib.dll`, 2.76 MB,
has no `GetAllocatedBytesForCurrentThread`). The trimmed CoreLib does have
`GC.GetTotalAllocatedBytes(bool precise = false)`, so the pass uses that with `precise = false`:

```
GC.GetTotalAllocatedBytes(false)
  -> ves_icall_System_GC_GetTotalAllocatedBytes(false)   [in StardewMAPI-nx.elf]
  -> mono_gc_get_total_allocated_bytes(false)
  -> sgen_get_total_allocated_bytes(false)
  -> bytes_allocated_attached + bytes_allocated_detached  [two cached globals, no lock, no heap walk]
```

Semantics: `bytes_allocated_attached` is refreshed by `sgen_clear_tlabs()` at each minor/major GC
(`sgen-gc.c`), so `allocDelta = (now - last)/1024` advances in windows that contain a collection and is 0 in
windows without one (`gc=g0/g1/g2` shows the collections); it is still an allocation-pressure signal over GC
intervals and costs nanoseconds instead of 60–75 ms. The pass samples it at the start and end of `Print` (the
second sample right after the last `Console.WriteLine`), so `Print`'s own line-building string allocations are
excluded from the next window. The field is renamed `heapDelta` → `allocDelta`.

---

## 3. Implemented changes

### 3.1 `fps-profile` v2 — `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/FpsProfilePass.cs`

Still an **opt-in, diagnostic-only** pass (`--fps-profile` / `--pass fps-profile`); the default pass set is
unchanged (10 main-assembly passes). What changed against phase 1:

* **20 slots** in `StardewMAPI.Nx.Diagnostics.FpsProfile` (arrays `acc`, `beg`, `max` are `long[20]`):

  | id | label | how |
  |---:|---|---|
  | 0 | `update` | `Game1.Update(GameTime)` entry/returns |
  | 1 | `draw` | `Game1.Draw(GameTime)` entry/returns + `Frame()` before the return |
  | 2 | `world` | `Game1.DrawWorld(GameTime, RenderTarget2D)` |
  | 3 | `lighting` | `Game1.DrawLighting(GameTime, RenderTarget2D)` |
  | 4 | `lightmap` | `Game1.DrawLightmapOnScreen(GameTime, RenderTarget2D)` |
  | 5 | `weather` | `Game1.drawWeather(GameTime, RenderTarget2D)` |
  | 6 | `hud` | `Game1.drawHUD()` |
  | 7 | `upd.loc` | `Game1.UpdateLocations(GameTime)` |
  | 8 | `loc.draw` | `GameLocation.draw(SpriteBatch)` |
  | 9 | `loc.water` | `GameLocation.drawWater(SpriteBatch)` |
  | 10 | `loc.floor` | `GameLocation.drawFloorDecorations(SpriteBatch)` |
  | 11 | `loc.above` | `GameLocation.drawAboveFrontLayer(SpriteBatch)` |
  | 12 | `loc.front` | `GameLocation.drawAboveAlwaysFrontLayer(SpriteBatch)` |
  | 13 | `loc.upd` | `GameLocation.UpdateWhenCurrentLocation(GameTime)` |
  | 14 | `loc.upd2` | `GameLocation.updateEvenIfFarmerIsntHere(GameTime, bool)` |
  | 15 | `tile` | **call-site wrapper** ×4: `xTile.Layers.Layer::Draw(IDisplayDevice, Rectangle, Location, bool, int, float)` in `Game1.DrawWorld` |
  | 16 | `obj.draw` | **call-site wrapper** ×2: `StardewValley.Object::draw(SpriteBatch, int, int, float)` in `GameLocation.draw` |
  | 17 | `tf.draw` | **call-site wrapper** ×1: `StardewValley.TerrainFeatures.TerrainFeature::draw(SpriteBatch)` in `GameLocation.drawAboveFrontLayer` |
  | 18 | `obj.upd` | **call-site wrapper** ×2: `StardewValley.Object::updateWhenCurrentLocation(GameTime)` in `GameLocation.UpdateWhenCurrentLocation` |
  | 19 | `tf.upd` | **call-site wrapper** ×2: `StardewValley.TerrainFeatures.TerrainFeature::tickUpdate(GameTime)` (returns `bool`) in `GameLocation.UpdateWhenCurrentLocation` |

* **Call-site wrappers.** For each call-site target a **public** static wrapper (public because Mono's AOT runtime enforces access checks: a private wrapper failed with `MethodAccessException: FpsProfile.Wrap_15 is inaccessible from Game1.DrawWorld` on hardware; fixed 2026-12-22)
  `FpsProfile.Wrap_<slot>(<receiving type> target, <original params…>) → <original return type>` is added to
  the helper type: `Begin(slot); callvirt <original>; End(slot); return result` (the original result is kept
  in a local for the `bool` `tickUpdate`). Every matching call instruction in the host method is rewritten
  from `callvirt <callee>` to `call FpsProfile::Wrap_<slot>` — same receiver, arguments, virtual dispatch
  target, return value and exception behaviour; only the timing calls are added around it. The slot totals
  therefore sum every individual object/terrain-feature/layer call of the frame (e.g. `tf.draw` is the whole
  frame's terrain-feature drawing), and `fps-profile-max` reports the worst single call.
* **Max line.** `End(id)` stores `elapsed` in `long max[id]` when larger; `Frame()` tracks `frameMax` (worst
  frame period between `Frame()` calls); `Print(now)` prints the existing average line **and** a second line
  per window:

  ```
  fps-profile: frames=60 avg=16800us update=4300us draw=12500us world=12200us lighting=300us lightmap=200us weather=150us hud=250us upd.loc=3500us loc.draw=6200us loc.water=80us loc.floor=200us loc.above=700us loc.front=120us loc.upd=1800us loc.upd2=400us tile=3100us obj.draw=900us tf.draw=1200us obj.upd=500us tf.upd=700us gc=3/0/0 allocDelta=123kB
  fps-profile-max: frame=24000us update=9000us draw=17000us world=16500us lighting=400us lightmap=300us weather=200us hud=400us upd.loc=6000us loc.draw=9000us loc.water=120us loc.floor=300us loc.above=1500us loc.front=200us loc.upd=3500us loc.upd2=800us tile=4200us obj.draw=60us tf.draw=400us obj.upd=40us tf.upd=90us
  ```

  Semantics: average line = microseconds per frame over the window (`avg` is the mean `Frame()` interval,
  i.e. the frame period including present); max line = the largest single occurrence in the window (`frame` =
  worst frame period; slots that run once per frame = worst frame; per-call slots 8/15–19 = worst single
  call). Both lines reset the window (`acc`, `max`, `frameCount`, `frameTicks`, `frameMax`).

#### 3.1.1 `fps-profile` follow-up: `allocDelta` replaces `heapDelta` (branch `work/perf-logging`)

* `Print` no longer calls `GC.GetTotalMemory(false)`; `Init`/`Print` call
  `GC.GetTotalAllocatedBytes(false)` instead (member ref added against the existing `System.GC` type reference
  — no new assembly reference; the real game does not reference it directly, and `ProfileReferences` falls back
  to constructing the member ref when the game has no call to it).
* Static field `heapLast` → `allocLast`; locals/print field `heapDelta=<KiB>kB` → `allocDelta=<KiB>kB`
  (non-negative). `gc=<gen0>/<gen1>/<gen2>` stays.
* `allocDelta` is sampled at the start of `Print` (before the line strings are built) and `allocLast` is
  re-sampled after the second `Console.WriteLine`, so the helper's own ~140 string concats per print are not
  counted in the next window. The metric semantics/caveat (updates at GC) are in §2.8.
* The old `heapDelta`/`GC.GetTotalMemory` member ref is no longer required by the pass, so the helper contains
  zero `GetTotalMemory` calls. The pass `Definition`, `--help`, `GamePatchCatalog`/`GamePatcherApplyOptions`
  xmldocs, `scripts/stage_patch.sh` comments/usage and the XML docs/detail string were updated to
  `allocDelta=..kB`.
* `Print` still builds its two lines with `string.Concat` (~140 small transient strings, ~40–60 kB/s once per
  second). Reducing that with `System.Text.StringBuilder` was considered and skipped: the game assembly has no
  `System.Text.StringBuilder` reference, so it would add a new BCL type reference for a once-per-second burst
  that is now excluded from `allocDelta`; it is not on the per-frame path.
* `FpsProfilePassTests` (fixture now mirrors the real game by not referencing the GC allocation method):
  asserts the helper has the `allocLast` field (not `heapLast`), calls
  `System.GC::GetTotalAllocatedBytes`, has zero `GetTotalMemory` calls, and prints
  `gc=g0/g1/g2 allocDelta=<n>kB` (no `heapDelta`); `--help` and the `Definition` text mention `allocDelta`.
* **Branch widening.** Inserting 10–15 bytes at entry/returns shifts branch distances; a short branch
  (`br.s`…`leave.s`) near the 127-byte limit could overflow (e.g. `Game1.DrawWorld` is a 1 293-instruction
  method whose IsDisposed checks at the end branch back to the entry). `InsertSequences` now converts every
  short-form branch in the edited method to its long form before inserting (`WidenShortBranches`); semantics
  are identical. `RetargetAnchor` retargets branch operands, `switch` tables and EH boundaries to the first
  inserted instruction.
* CLI `--help`, `scripts/stage_patch.sh` (header, `--fps-profile` section, `patch.json` note) and the fenced
  description in the pass `Definition` were updated for the 20 labels and the max line.

### 3.2 `xtile-draw-cache` — `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/XtileDrawCachePass.cs`

* **Catalog:** `GamePatchCatalog.XtileDrawCacheId = "xtile-draw-cache"`, `XtileAssemblyName = "xTile"`,
  registered in `GamePatcher.PassImplementations`. `TargetAssembly = "xTile"` makes it a **default** (not
  opt-in) pass in the new `xTile` target slot (`xTile.dll`); it never runs on `Stardew Valley.dll`, and
  `--pass xtile-draw-cache` can patch a single `xTile.dll`. Risk: Low.
  In multi-assembly mode the slot is handled like the Newtonsoft companion: absent `xTile.dll` = *skipped*
  (not an error); `ApplyAssemblies` writes the patched `xTile.dll` into the output directory, and
  `scripts/stage_patch.sh` overlays every `gamepatcher-output/*.dll`, so the patched `xTile.dll` replaces the
  original before AOT/link.
* **Edit 1 — `xTile.Display.XnaDisplayDevice.DrawTile`** (67 → 82 IL instructions, 32 changed). The body is
  rewritten (locals: original `Rectangle bounds` (0) and `Texture2D tex` (1) are kept, plus new `TileSheet
  sheet` and `int tileIndex`):

  ```csharp
  public virtual void DrawTile(Tile tile, Location location, float layerDepth)
  {
      if (tile == null) return;
      TileSheet sheet = tile.TileSheet;        // read once (was 3–5 times)
      int tileIndex = tile.TileIndex;          // read once (was 1–2 times; animated-tile frame math once)
      Texture2D tex;
      if (sheet == _lastTileSheet) {           // reference compare, no dictionary lookup
          tex = _lastTexture;
      } else {
          if (!m_tileSheetTextures.TryGetValue(sheet, out tex)) {
              LoadTileSheet(sheet);
              tex = m_tileSheetTextures[sheet];
          }
          _lastTileSheet = sheet;
          _lastTexture = tex;
      }
      if (!tex.IsDisposed) {                  // unchanged
          xTile.Dimensions.Rectangle bounds = sheet.GetTileImageBounds(tileIndex);  // unchanged args
          m_tilePosition.X = location.X; m_tilePosition.Y = location.Y;             // unchanged stores
          m_sourceRectangle.X/Y/Width/Height = bounds.X/Y/Width/Height;
          DrawImpl(tile, location, layerDepth, tex);                                // same virtual call
      }
  }
  ```

  Two new **private** fields are added to `XnaDisplayDevice`: `TileSheet _lastTileSheet`,
  `Texture2D _lastTexture` (same types as `Tile.TileSheet` and the dictionary value; attached to the type
  before the edit is committed so IL formatting/verification resolves them).
* **Edit 2/3 — `LoadTileSheet(TileSheet)` (12 → 15 instr) and `DisposeTileSheet(TileSheet)` (6 → 9 instr):**
  insert `this._lastTileSheet = null;` as the first statement (retargeting any branch/EH boundary of the old
  first instruction, though these tiny methods have none). Effect: a reloaded sheet, or a sheet whose texture
  was removed and later reloaded, is never served from the one-entry cache. The reverse transition
  (`TryGetValue` miss with a non-null `_lastTileSheet`) overwrites both cache fields on the next draw, and a
  texture marked `IsDisposed` still skips drawing because the `IsDisposed` check is preserved.
* **Invariants checked before editing:** all three methods exist with the xTile 1.0.0.0 shape (no EH; the
  `get_IsDisposed` branch is `brtrue` to the final `ret`; `m_tileSheetTextures` is the dictionary field;
  locals `Rectangle`/`Texture2D` exist; the tail block after the `IsDisposed` branch contains no branches);
  otherwise the pass returns **Unsupported** without writing. If `_lastTileSheet` already exists the pass
  returns **Skipped — already patched** (idempotent).
* **Test fixture:** `tests/StardewMAPI.Nx.GamePatcher.Tests/Fixtures/FixtureXtile/` (net11.0, `AssemblyName xTile`)
  mirrors the original `XnaDisplayDevice.DrawTile`/`LoadTileSheet`/`DisposeTileSheet`/`DrawImpl` plus
  `TileSheet`/`StaticTile`/`AnimatedTile` (counting getter reads) and the minimal MonoGame types.

### 3.3 Compat patch 2 — `native/monogame-compat/patches/monogame-stardew-hotpath2.patch`

3,804 B, SHA-256 `7f24fd5a8d2ff141aefd8b549bcee232d601407d74cdfe56d2cc92e06d67ca86`, applied after
`monogame-stardew-hotpath.patch` in `build.sh`:

* `Platform/Native/VertexBuffer.Native.cs` — `PlatformSetData<T>(…, T[] data, int startIndex, …)`: replace
  `GCHandle.Alloc(data, GCHandleType.Pinned)` / `AddrOfPinnedObject()` / `dataHandle.Free()` with
  `fixed (void* dataPtr = data) { … (byte*)dataPtr + startBytes … }`. Same bytes, same offset, same
  `discard` flag reach `MGG.Buffer_SetData`; the Span overload in the same file already uses a fixed
  pointer.
* `Platform/Native/IndexBuffer.Native.cs` — same change in `PlatformSetData<T>(…, T[] data, int startIndex,
  int elementCount, SetDataOptions options)`.
* Effect: no `GCHandle` allocation/free per dynamic buffer upload (one per `SpriteBatch` vertex flush →
  ≈ 17–25+ per frame; index uploads reuse the phase-1 static quad index buffer so they are rare).
* **Evaluated and not included:** replacing `Array.Sort(_batchItemList, 0, _batchItemCount)` in
  `SpriteBatcher.DrawBatch` with a dedicated `IComparer<SpriteBatchItem>` (still an interface call per
  comparison; only matters for `Texture`/`FrontToBack`/`BackToFront` sort modes and the phase-1 native/compat
  fixes already removed the per-draw overhead) — not worth a patch for a non-measurable difference.
* `build.sh`: `HOTPATH2_PATCH` added to the required-patch list, to `PATCH_HASH` (so a changed patch
  re-stages `build/src`) and to the apply sequence; header comment updated.

---

## 4. Verification performed (this branch)

### 4.1 Tests

`dotnet test tests/StardewMAPI.Nx.GamePatcher.Tests -c Release` → **184 passed, 0 failed, 0 skipped** (was 167
before phase 2). New/updated coverage:

* `XtileDrawCachePassTests` (new, 5 tests): definition/risk/target `xTile`; CLI `list`/`--help`; scan with
  `xTile.dll` absent (Skipped) and present (Available, only in the xTile slot); **behaviour test** applying the
  pass to the `xTile` fixture and executing the patched `DrawTile`: first draw loads the sheet once and passes
  source rect/position/depth/tile through; same-sheet hit reuses the texture without reloading; other sheet
  loads once; returning to the first sheet is a dictionary hit (no reload, same texture instance);
  `LoadTileSheet`/`DisposeTileSheet` invalidate so the next draw sees the new texture; a disposed texture skips
  drawing; `AnimatedTile` getters read exactly once per call and bounds follow the frame; null tile is a no-op;
  second apply is Skipped (already patched).
* `FpsProfilePassTests` (updated, 6 tests): 20 changes (15 methods + 11 call sites / 5 wrappers); helper fields
  `max` + `Wrap_15..19`; balanced Begin/End at entry/returns and `Frame()` only in `Game1.Draw`; wrapped call
  counts per host (4+2+1+2+2); executed helper prints a valid `fps-profile:` line with all 20 labels and a
  valid `fps-profile-max:` line; `--help` mentions `fps-profile-max: frame=` and `tf.upd=`.
* Existing suites updated for the new `xTile` target slot and the 19-pass catalog (`MultiAssemblyTests`,
  `CliTests`, `CatalogAndJsonTests`, `UseManagedModContentImagesPassTests`, `RegisterBakedContentReadersPassTests`,
  `ZlibSavesPassTests`, `JsonSavesPassTests`).

Follow-up (`work/perf-logging`): `FpsProfilePassTests` extended for `allocDelta`/`GetTotalAllocatedBytes`
(6/6 pass); full solution build and tests run (all pass except the pre-existing unrelated Windows-CRLF
`Proxies.Tests.GeneratorTests.Generate_SourceIsDeterministic`, see §4.4).

### 4.2 Real 1.6.15.24356 assemblies (host apply, `verified=True`)

Inputs (from the desktop game managed set, unchanged): `Stardew Valley.dll` `7f1e5b8e…deaee` (6,268,416 B,
MVID `aa1f513a…`), `xTile.dll` `a7c0a758…e7df1` (67,072 B, MVID `026ad2ed…`), `Newtonsoft.Json.dll` `a28c251d…`.

| Command | Result |
|---|---|
| `apply --pass fps-profile` (main only) | 20 changes (15 methods + 5 wrappers / 11 call sites), `verified=True` |
| `apply` default (`Stardew Valley.dll` + `Newtonsoft.Json.dll` + `xTile.dll` present) | 3 targeted, 3 present, 3 written; **12 applied, 0 skipped, 0 unsupported**; `Stardew Valley.dll` 5,391,360 B `24f90ea0323d1f5d80a6c81008835c48a8dd0b01c74e419d1b8066c1bdbf6a3a`; `xTile.dll` 49,664 B `d3885a4c54f2d462c1dcc7d96ef9983d868596f9890a2d472aeb780755755884`; `Newtonsoft.Json.dll` 708,096 B `84608be2…` — all `verified=True`, MVIDs unchanged |
| `apply --fps-profile` (diagnostic) | **13 applied, 0 skipped**; `Stardew Valley.dll` 5,399,552 B `d76e8d9d7efa127462039ff212c03949cdd40a76541b26014331df7e13169da8` (`verified=True`) + same `xTile.dll` |
| `apply --pass xtile-draw-cache` on `xTile.dll` alone | 3 edits (`DrawTile` 67→82 instr, `LoadTileSheet` 12→15, `DisposeTileSheet` 6→9), `verified=True`, 49,664 B `d3885a4c…` |

Decompiled output checked with `ilspycmd`:

* patched `xTile.Display.XnaDisplayDevice.DrawTile` = the source shown in §3.2 (cache branch, dictionary
  fallback, `LoadTileSheet`, bounds/position/source-rect stores, `DrawImpl`); `LoadTileSheet` and
  `DisposeTileSheet` start with `_lastTileSheet = null;`.
* patched `FpsProfile` helper: `acc/beg/max = new long[20]`, `End` updates `acc` and `max`, `Print` emits
  both lines and resets; `Wrap_19` is `ldc.i4 19; call Begin; ldarg.0; ldarg.1; callvirt tickUpdate; stloc;
  ldc.i4 19; call End; ldloc; ret`; `Game1.DrawWorld` contains 4 × `call FpsProfile::Wrap_15(Layer, …)`,
  `GameLocation.draw` 2 × `Wrap_16`, `drawAboveFrontLayer` 1 × `Wrap_17`, `UpdateWhenCurrentLocation`
  2 × `Wrap_18` + 2 × `Wrap_19`.

### 4.3 Compat DLL

`bash native/monogame-compat/build.sh` (container `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`) →
`out/MonoGame.Framework.dll` **769,024 B**, SHA-256
**`f59ff4b6ca6708941bb9d16118b1738db456da72b9f5b1c15a67ca48be65eb74`**, 0 errors, 31 unique warnings
(upstream baseline 29 + 2 × CS8500 on the two new `fixed (void* … = data)` lines — the same warning the
pre-existing `Span<T>` overload in `VertexBuffer.Native.cs` already produces). Decompiled
`VertexBuffer.PlatformSetData<T>(… T[] data …)` shows `fixed (T* ptr = data)` and no `GCHandle`.
`bash native/monogame-compat/verify-refs.sh` (with `--extra-ref` prebuilt `StardewModdingAPI.dll`):
**135 MonoGame type refs / 559 member refs across 5 assemblies, 0 missing types, 0 kind mismatches, 0 missing
members.**

### 4.4 Follow-up: 1 Hz stall fix verification (`work/perf-logging`)

* Real input `Stardew Valley.dll` `7f1e5b8e58d2758b78570ba771bbeb03d33522f62188bf6c32edf0cf626deaee` (6,268,416 B,
  `build-final/final/work/build/prepare/game/managed`), command:
  `dotnet StardewMAPI.Nx.GamePatcher.Cli.dll apply --game-dir <scratch>/game --output-dir <scratch>/out --pass fps-profile --reference-dir <prepare>/game/managed`
  → `Passes overall: 1 applied, 0 skipped, 0 unsupported`, 20 changes, **output 5,402,112 B SHA-256
  `2c461f7e8a4fd365c53d5aa215ca58135eccffe555e4689bcafc08a53b0a559d`**, MVID `aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf`,
  `verified=True`. (The combined full-pass hashes in §4.2 change accordingly; this single-pass hash is the one
  checked here.)
* Cecil check on the output (checkwrap style): `FpsProfile` fields `acc, beg, max, lastPrint, frameCount,
  frameTicks, frameMax, lastFrame, allocLast`; `Init` calls `System.GC::GetTotalAllocatedBytes(System.Boolean)`
  once, `Print` twice (start/end), **`helper GetTotalMemory calls=0`**; the member ref's scope is the existing
  `System.Runtime, Version=6.0.0.0` type ref (same as `GC.CollectionCount`; no new assembly reference).
* `ilspycmd -t StardewMAPI.Nx.Diagnostics.FpsProfile` shows `allocLast = GC.GetTotalAllocatedBytes();` in `Init`;
  in `Print`: `long totalAllocatedBytes = GC.GetTotalAllocatedBytes(); long num2 = (totalAllocatedBytes - allocLast) / 1024L;`,
  `text += " allocDelta="; ... Console.WriteLine(text);` (avg line), the max line, then
  `allocLast = GC.GetTotalAllocatedBytes(); acc[0] = 0L; ...` — no `GetTotalMemory`, no `heapDelta`.
* Runtime/BCL availability: `GC.GetTotalAllocatedBytes(bool)` is in the trimmed CoreLib the AOT build uses
  (`build-final/.../aot/trimmed/System.Private.CoreLib.dll`, 2,764,288 B) and its runtime icall
  `ves_icall_System_GC_GetTotalAllocatedBytes` plus `sgen_get_total_allocated_bytes` are in
  `build-final/.../link/StardewMAPI-nx.elf` / `.map`. `GC.GetAllocatedBytesForCurrentThread` is present only in
  the full desktop `System.Private.CoreLib.dll` (10,637,576 B), **not** in the trimmed CoreLib, hence the
  `GetTotalAllocatedBytes(false)` fallback.
* Synthetic execution test (`FpsProfilePassTests.Apply_OnSyntheticGameLoop_HelperExecutesAndPrintsProfileLines`)
  executes the generated IL on the host and matches `gc=\d+/\d+/\d+ allocDelta=\d+kB`.

---

## 5. Hardware expectations and how to read the new output

### 5.1 Build recipe (unchanged from phase 1 except the optional flags)

```bash
# 1. Native runtime: unchanged by phase 2 (no mgruntime rebuild needed).
#    default:  out/libmgruntime.a  10,532,908 B  sha256 077f6614…   (phase 1 artifact)
#    profiler: out/libmgruntime.a  10,573,756 B  sha256 33acdedb…   (MGRUNTIME_PROFILE=1 build, phase 1)
# 2. Managed compat MonoGame.Framework.dll (now with hotpath + hotpath2):
bash native/monogame-compat/build.sh        # -> 769,024 B  f59ff4b6…
# 3. Patch the game managed set (release: no flags; diagnostic: --fps-profile):
#    scripts/stage_patch.sh ... [--fps-profile]   (GamePatcher now also patches xTile.dll by default)
# 4. AOT / link / NSP as usual (coordinator); launch with launcher.log captured.
#    For a native-profile diagnostic run also set MGRUNTIME_PROFILE=1 in the launcher environment.
```

For a hardware A/B of the phase-2 changes specifically: build two diagnostic NSPs that differ only in
(a) `xTile.dll` patched vs unpatched (`--pass ...` list excluding `xtile-draw-cache`, or keep the original
`xTile.dll`) and (b) the compat DLL with/without hotpath2; read `tile` (and `tile` max) from `fps-profile`
and the `mappedFlushes`/`descUpdate`/`bindIB`/`unifCopy` counters from `mg-profile`.

### 5.2 What the logs should look like on hardware

`fps-profile:` and `fps-profile-max:` — one pair per second on stdout (launcher log). For orientation, the
expected *shape* in a farm/outdoor scene at 60 fps (~16.7 ms): `update` + `draw` ≈ `avg`; inside `draw`,
`world` ≈ 70–85 % and `hud`/`lightmap`/`weather` small; inside `world`, `tile` + `loc.draw` + `loc.above` +
`obj.draw` + `tf.draw` + `lighting` fill most of the remainder; `loc.upd` + `upd.loc` + `obj.upd` + `tf.upd`
dominate `update`. In a vegetation scene expect `tf.draw` and `tf.upd` maxima to be the largest per-call
entries and `tile` the largest call-site total (≈ 1 000 calls/frame across the 4 layers). The max line's
`frame` should sit near 16.7–22.6 ms at 60–44 fps and show which slot spikes on a dip frame (e.g. `tf.draw` or
`update`).

With the `work/perf-logging` follow-up (`allocDelta` instead of `GC.GetTotalMemory`, §2.8) the periodic
~70–90 ms max-frame spike of the v2 diagnostic build should be gone: `fps-profile-max: frame` should sit in the
normal 16.7–22.6 ms range and `fps-profile:` `avg` near 16.3–16.4 ms (60 fps) in world instead of the measured
17.53 ms median.

`mg-profile:` (native, `MGRUNTIME_PROFILE=1`) is unchanged by phase 2; phase-1 expectations (`unifCopy` from
≈ draws to ≈ uniform changes, `descUpdate`/`bindDS` to ≈ texture switches, `bindIB` to a handful,
`mappedFlushes` from draws+2×flushes to a handful) still hold and are the main lever for the frame time.

### 5.3 Expected effect of the phase-2 optimisations

| Change | Mechanism | Expected magnitude (honest estimate, to be confirmed on device) |
|---|---|---|
| `xtile-draw-cache` | per tile: 2–4 fewer virtual getter calls, animated-tile frame math once instead of up to 5×, dictionary lookup replaced by one reference compare for same-sheet tiles | ≈ 15–40 ns/tile saved → **≈ 0.02–0.1 ms/frame** at 1 000 tiles (0.1–0.6 % of 16.7 ms); larger in animated-sheet-heavy maps (e.g. beach/water anim tiles) |
| compat hotpath2 (`fixed` pin) | one `GCHandle` alloc/free pair removed per dynamic buffer upload | ≈ 20–25 flushes × ~50–100 ns → **≈ 1–3 µs/frame**; a little less GC-handle table churn |
| `fps-profile` v2 (diagnostic build only) | 20 slots, 11 per-call wrappers (≈ 500 wrapper calls/frame) | adds ≈ 20–40 µs/frame (≈ 0.1–0.3 %); **leave `--fps-profile` off for the release build** |
| `fps-profile` follow-up (diagnostic build only) | `GC.GetTotalMemory(false)` (major-heap walk under `LOCK_GC`) → `GC.GetTotalAllocatedBytes(false)` (O(1) cached counters) once per second | removes the 1 Hz 60–75 ms frame stall: `avg` 17.53 ms → ≈ 16.3–16.4 ms (60 fps), `fps-profile-max: frame` 70–90 ms → normal 17–23 ms |
| **Phase 1** native + compat patches (already on `main`, not in the measured `7d53334f…` NSP) | see `fps-hotpaths.md` §4–5 | the large expected gain (per-draw descriptor/uniform/upload work removed); phase 2 exists to measure and extend it |

If, on hardware, `tile` is a large share of `world` (say > 20 %), the next step is batching
`XnaDisplayDevice` tiles or changing `Layer.Draw` IL (e.g. hoisting `layerDepth`, which the compiler already
likely hoists); if `loc.draw`/`loc.above` dominate, the dictionary grid probes and `Object.draw`/terrain
feature draws are the targets; if `loc.upd`/`obj.upd` dominate, the closure-free update rewrite is the
target. That decision needs the hardware `fps-profile`/`fps-profile-max` numbers from this build.

---

## 6. Risks, limitations, what remains

* **xtile-draw-cache semantics.** The only observable behavioural difference is that `Tile.TileSheet` and
  `Tile.TileIndex` are invoked once per `DrawTile` call instead of 3–5 times. For the stock `StaticTile` and
  `AnimatedTile` the getters are pure functions of fields and `AnimatedTile.ElapsedTime` (which does not
  change inside `DrawTile`), so the drawn bounds/texture are identical; for a custom modded `Tile` whose
  getters have side effects or return different values on consecutive reads inside one call, behaviour would
  differ — no such tile exists in the vanilla game, but this is the reason the pass reports *Unsupported* on
  any xTile build that does not match the exact 1.0.0.0 shape. The cached `_lastTexture` reference is one
  extra field until the next miss; `DisposeTileSheet`/`LoadTileSheet` clear the cache, and a texture whose
  `IsDisposed` is set is still not drawn (and on the next miss is replaced by the dictionary's current
  texture).
* **xTile output overlays.** `stage_patch.sh` overlays the patched `xTile.dll` into the patched managed set;
  AOT compiles the patched `xTile.dll` (as before, just different IL). `xTile.dll` is not a mod assembly and
  is not touched by the mod Harmony patcher.
* **fps-profile v2.** Diagnostic only. `End(slot)` with the max bookkeeping adds one compare per call. The
  wrapper timing is cumulative across calls (`tf.draw` etc. are sums, max line gives the worst single call).
  Short branches in the edited methods are widened to long form (slightly larger IL, no semantic change).
  `pixelZoom` etc. are untouched.
* **fps-profile `allocDelta` (follow-up).** `GC.GetTotalAllocatedBytes(false)` is an O(1) lock-free read on
  Mono sgen, but the underlying counters are refreshed only at a GC (`sgen_clear_tlabs`), so `allocDelta` is 0
  in windows without a collection and jumps by the bytes allocated since the previous collection in windows
  with one; `gc=` shows the collections. It is an allocation-pressure signal (aggregate over GC intervals), not
  a per-window live-heap measurement like the old `heapDelta`. `GC.GetAllocatedBytesForCurrentThread` (per-thread,
  exact) would be preferable but is not in the trimmed BCL CoreLib the AOT build uses; switch to it if that BCL
  is rebuilt with the method. `Print` still allocates its transient line strings (~40–60 kB/s once per second)
  but they are excluded from `allocDelta` and are off the per-frame path.
* **Not done / remaining:** game-logic caches for `GameLocation.draw`/`drawAboveFrontLayer` grid probes or
  `Object.draw`, the closure-free `UpdateWhenCurrentLocation` rewrite (measured first with
  `gc`/`allocDelta`/`loc.upd`), layout changes for `renderScreenBuffer`/`drawWeather`, xTile tile batching,
  and any worker-thread offload (unsafe for game state; use the multicore `[mono] env` /
  `MESA_VK_ENABLE_SUBMIT_THREAD=1` knobs in `aot_config` instead). None of these is justified without the
  hardware numbers from this instrumentation.
* **Hardware validation outstanding** for every phase-2 change (as for phase 1): FPS in the vegetation scene,
  `fps-profile`/`fps-profile-max` slot split, `mg-profile` counters, no rendering artefacts (tile cache),
  no crash.
* **Working-tree notes:** in this branch the compat build was produced on the host with the toolchain image;
  `native/monogame-compat/README.md`'s output hash was updated from the stale pre-hotpath value to
  `f59ff4b6…` (and lists `ce915a76…` hotpath-only / `bd2c83f8…` compat-only for reference).

---

## 7. Files changed (branch `work/fps-hotpaths-2`)

| Path | Change |
|---|---|
| `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/FpsProfilePass.cs` | v2: 20 slots, call-site wrappers, max line, branch widening, updated docs/definition text |
| `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/XtileDrawCachePass.cs` | **new**: `xtile-draw-cache` pass (xTile target) |
| `src/StardewMAPI.Nx.GamePatcher/GamePatchCatalog.cs` | `XtileDrawCacheId`, `XtileAssemblyName`; `FpsProfileId` doc updated |
| `src/StardewMAPI.Nx.GamePatcher/GamePatcher.cs` | register `XtileDrawCachePass` |
| `src/StardewMAPI.Nx.GamePatcher/Cli/CliApplication.cs` | `--fps-profile` help text (20 slots, max line) |
| `scripts/stage_patch.sh` | header/usage/`patch.json` notes: 11 default passes (10 + xTile), xTile companion overlay, fps-profile v2 labels + max line |
| `native/monogame-compat/patches/monogame-stardew-hotpath2.patch` | **new**: fixed-pointer `PlatformSetData` in `VertexBuffer.Native.cs` + `IndexBuffer.Native.cs` (3,804 B, SHA-256 `7f24fd5a…`) |
| `native/monogame-compat/build.sh` | `HOTPATH2_PATCH` required + hashed + applied |
| `native/monogame-compat/README.md` | hotpath2 row; current output hash/size (`f59ff4b6…`, 769,024 B) |
| `tests/StardewMAPI.Nx.GamePatcher.Tests/Fixtures/FixtureXtile/{FixtureXtile.csproj,XtileTypes.cs}` | **new**: synthetic `xTile.dll` fixture |
| `tests/StardewMAPI.Nx.GamePatcher.Tests/XtileDrawCachePassTests.cs` | **new**: 5 tests incl. patched-IL behaviour test |
| `tests/StardewMAPI.Nx.GamePatcher.Tests/FpsProfilePassTests.cs` | updated synthetic game loop with the 5 call-site targets; 20-change / wrapper / max-line assertions |
| `tests/StardewMAPI.Nx.GamePatcher.Tests/{StardewMAPI.Nx.GamePatcher.Tests.csproj,TestWorkspace.cs,MultiAssemblyTests.cs,CliTests.cs,CatalogAndJsonTests.cs,UseManagedModContentImagesPassTests.cs,RegisterBakedContentReadersPassTests.cs,ZlibSavesPassTests.cs,JsonSavesPassTests.cs}` | fixture project reference + xTile slot / 19-pass expectations |
| `docs/research/fps-hotpaths-phase2.md` | this report |
| `docs/research/fps-hotpaths.md`, `README{,.ru,.uk,.zh}.md` | link/pointer to phase 2 (phase-1 text unchanged) |

Follow-up branch `work/perf-logging` (on top of `main`, 1 Hz stall + async launcher log):

| Path | Change |
|---|---|
| `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/FpsProfilePass.cs` | `heapDelta`/`GC.GetTotalMemory(false)` → `allocDelta`/`GC.GetTotalAllocatedBytes(false)` (synth member ref on existing `System.GC` type ref, sampled start/end of `Print`); docs/detail/Definition updated |
| `src/StardewMAPI.Nx.GamePatcher/GamePatchCatalog.cs` | `FpsProfileId` doc: `allocDelta=..kB` |
| `src/StardewMAPI.Nx.GamePatcher/Models/GamePatcherApplyOptions.cs` | `FpsProfile` doc: `allocDelta=..kB` |
| `src/StardewMAPI.Nx.GamePatcher/Cli/CliApplication.cs` | `--fps-profile` help: `allocDelta=..kB` |
| `scripts/stage_patch.sh` | header/usage: `allocDelta=..kB` |
| `tests/StardewMAPI.Nx.GamePatcher.Tests/FpsProfilePassTests.cs` | fixture without a GC allocation ref; asserts `allocLast`, `get_TotalAllocatedBytes`, zero `get_TotalMemory`, `allocDelta` line regex; `--help`/definition checks |
| `docs/research/fps-hotpaths.md` | `allocDelta` metric + pointer to §2.8 |
| `docs/research/fps-hotpaths-phase2.md` | §2.8 finding, §3.1.1 change, §4.4 verification, §5.2/5.3 expected effect, risks |
| `docs/research/launcher-log-buffering.md` | notes the SD-write fix and that the 1 Hz stall was mostly `GC.GetTotalMemory` in `Print` (fixed here) |

Integration notes: only the **managed** artifacts change in phase 2 — the patched `xTile.dll` (written by
GamePatcher, overlaid by `stage_patch.sh`), the patched `Stardew Valley.dll` (default 10 passes; the
`--fps-profile` diagnostic adds the 11th), and the compat `MonoGame.Framework.dll` (`f59ff4b6…`). No
`libmgruntime.a` rebuild (phase-1 native library `077f6614…` default / `33acdedb…` profiler unchanged).
No new public game API, no save-format, content, GUI, OSK or load-phase change.
