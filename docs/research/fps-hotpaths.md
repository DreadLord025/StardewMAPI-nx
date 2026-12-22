# CPU hot paths of the Stardew Valley frame (update / draw / MonoGame / native Vulkan) and the `fps-profile` + `mg-profile` work

Date: 2026-12-22
Author: research/implementation subagent (Tier C), branch `work/fps-hotpaths` (from main `dee0f7e`)
Scope: real Switch V2 (Mariko, HOS 23.6.0) 60→45–50 FPS dips in vegetation scenes; the main-thread CPU
work of the game frame (`Game1.Update` / `Game1.Draw` / `GameLocation` draw+update), the managed
`MonoGame.Framework.dll` (compat build) and the native `libmgruntime.a` (MonoGame DesktopVK / NVK) path.
Status: instrumentation (`fps-profile` GamePatcher pass, `MGRUNTIME_PROFILE=1` native profiler) and
safe native + managed optimizations implemented and verified on host/NeXium; **not yet measured on real
hardware** (build recipe in §6). No full AOT/NSP build was run by this agent (the coordinator does the
final build); no game files or keys committed.

> **Phase 2 report:** [`fps-hotpaths-phase2.md`](fps-hotpaths-phase2.md) (branch `work/fps-hotpaths-2`):
> `fps-profile` v2 (20 slots + `fps-profile-max` line), the `xtile-draw-cache` GamePatcher pass for
> `xTile.dll` and compat patch 2 (`fixed`-pointer buffer uploads). Follow-up (branch `work/perf-logging`):
> `fps-profile` Print no longer calls `GC.GetTotalMemory(false)` (which walked the major heap under the GC
> lock, 60–75 ms once per second in world); the line now reports `allocDelta=<KiB>kB` from
> `GC.GetTotalAllocatedBytes(false)`. See `fps-hotpaths-phase2.md` §2.8. The phase-1 text below is otherwise unchanged.

---

## 0. TL;DR

* The console data (Core0 97–99 %, Core1 0 %, Core2 6–7 %, Core3 33–36 %, GPU 25–28 %) says the frame is
  **main-thread CPU bound**, not GPU bound. The GPU has ~3× headroom, Core2 is the SDL/FAudio mixer thread,
  Core1 is idle (see the multicore agent's map for using it).
* Static analysis of the real 1.6.15.24356 code shows a **texture-rich 2D frame built from many
  `SpriteBatch` Begin/End pairs and texture switches**: `Game1.DrawWorld` alone opens/closes 17 batches
  (13 `Deferred`, 2 `Texture`, 2 `FrontToBack`), xTile draws every visible tile as its own
  `SpriteBatch.Draw` (dictionary lookup + full 9-arg `Draw` per tile), `GameLocation.draw` /
  `drawAboveFrontLayer` / `drawFloorDecorations` / `drawWater` walk viewport tile grids with dictionary
  lookups, and `DrawLighting` renders a lightmap render target. Every `SpriteBatch` texture switch is one
  `GraphicsDevice.DrawUserIndexedPrimitives` → one managed `Buffer_SetData` pair (vertex **and the same
  static index array again**) → one native draw with a set of Vulkan state calls.
* The native path had **provable per-draw redundancy**: the source constant buffer's native `dirty` flag
  was never cleared after its data was consumed, so **every** draw re-hashed its descriptor state,
  re-copied the same 64-byte uniform matrix into the frame uniform buffer and issued
  `vmaFlushAllocation` (`vkFlushMappedMemoryRanges` on NVK/Tegra non-coherent memory) — plus
  `vkCmdBindDescriptorSets` — and every draw re-bound the index buffer, and every vertex/index write
  issued its own mapped-memory flush.
* Implemented (all local patches in the repo, no upstream contribution):
  * `native/mgruntime/patches/monogame-hotpath-perf.patch` — native hot-path fixes in `MGG_Vulkan.cpp`
    (clear consumed uniform dirty flag + reuse cached frame-uniform offset, skip unchanged
    descriptor/vertex/index/texture/sampler/scissor state calls, **defer mapped-buffer flushes to one
    batch right before `vkQueueSubmit`**) and the opt-in `MGRUNTIME_PROFILE=1` native profiler
    (`MGG_Profile.{h,cpp}`).
  * `native/monogame-compat/patches/monogame-stardew-hotpath.patch` — managed `SpriteBatch` fast path
    with a shared static quad index buffer (no per-flush index re-upload) and `SpriteEffect.OnApply()`
    only uploading the transform matrix when it changed.
  * `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/FpsProfilePass.cs` (+ catalog/CLI/`stage_patch.sh`
    `--fps-profile`) — diagnostic-only per-frame section profiler printing one `fps-profile:` line per
    second (update/draw/world/lighting/lightmap/weather/hud/location draws+updates + GC counts).
* Verified: `libmgruntime.a` builds (default and profile, deterministic), `mg-smoke2` **PASS in NeXium**
  with the profiler build (300 frames, 0 errors, 5 `mg-profile:` lines emitted with real counters),
  `fps-profile` applies to the real game DLL (15/15 methods instrumented, IL verified; synthetic
  execution test prints the exact line format), GamePatcher tests 179/179 pass, compat
  `MonoGame.Framework.dll` builds (0 errors) and `verify-refs.sh` reports 0 missing refs.
* **Expected gain (estimate, hardware measurement pending)**: removing several NVK/driver calls per draw
  and per flush plus per-Begin/End work should recover low single-digit milliseconds per frame in
  vegetation (the 16.7→20 ms gap at 50 FPS is 3.3 ms); the instrumentation counters (`mg-profile`:
  `unifCopy`, `descUpdate`, `bindDS`, `bindIB`, `mappedFlushes`; `fps-profile`: section µs) are designed
  to prove or disprove it on the console.
* Not touched (deliberately): game logic code (no evidence yet which section to optimise — the
  instrumentation tells), xTile.dll (separate assembly, tile-draw loop), any gameplay/save semantics,
  worker-thread parallelisation (multicore agent's map), AOT codegen (LLVM/dedup agent).

---

## 1. The hardware symptom and what it implies

Measured by the user on a Switch V2 with the Release+JSON SMAPI NSP (`e152df40…`):

| Observation | Reading |
|---|---|
| FPS | 60 mostly; 45–50 dips (FPSGraph range 28–68.8) |
| Vegetation scenes (farm: trees, rocks, bushes) | average 50–53 FPS |
| Core0 | 97–99 % |
| Core1 | 0 % |
| Core2 | 6–7 % |
| Core3 | 33–36 % |
| GPU | 25–28 % |

Interpretation:

* The game main loop is `Game1.Update` → `Game1.Draw` → `GraphicsDevice.Present` on **Core0**; a single
  core pegged at ~100 % while the GPU sits at ~27 % is the classic **CPU-bound** signature. At 50 FPS
  the main thread has 20 ms per frame instead of 16.7 ms, i.e. it is over budget by ≈3.3 ms.
* Core2 is the SDL audio / FAudio mixer thread (pinned to core 2 by `sdl2-audio.patch`), Core3 is the
  rest (NVK worker / system / present path), Core1 is unused.
* Vanilla + one light mod (NPCMapLocations) is already CPU-bound, so the dominant cost is in the
  base frame, not mods. NPCMapLocations only draws its map overlay while the map menu is open; its
  per-frame SMAPI hooks are the same no-op hooks every mod goes through (§2.5).
* The fix must reduce **main-thread CPU work per frame**; the instrumentation in §5 exists to attribute
  that work between game logic (`update`), game drawing (`draw` → xTile layers, `GameLocation`,
  lighting, weather, HUD) and the MonoGame managed+native rendering stack.

---

## 2. Static analysis of the real code (what the frame does)

Decompiled sources used for the analysis (scratch, not committed): original
`Stardew Valley.dll` 1.6.15.24356 (SHA-256 `7f1e5b8e…deaee`) and `xTile.dll` from the game's
`managed/` directory, `ilspycmd 11.2.0.10050`.

### 2.1 Frame structure (`Game1`)

`Game1.Draw` → `_draw` (sections guarded by SMAPI `hooks.OnRendering/OnRendered`) →
`DrawWorld(gameTime, target_screen)` → HUD batch → dialogue/overlays/menus. `_draw` also does
`GraphicsDevice.Clear(bgColor)` and `base.Draw(gameTime)` (which presents the frame).

`Game1.DrawWorld` (decompiled `Game1.cs` 13605–13875) — the world batch pattern per frame:

| Step | Batch |
|---|---|
| `DrawLighting(time, target)` (when `drawLighting`) | `SetRenderTarget(lightmap)`, `Clear`, `Begin(NonPremultiplied, PointClamp, transform = scale)` → full-screen ambient quad + `foreach currentLightSources → LightSource.Draw` → `End`, `SetRenderTarget(target)` |
| `Clear(bgColor)`; background | `Begin(Deferred)` → `background.draw`, `currentLocation.drawBackground` → `End` |
| background layers | per layer `Begin(Texture)` → `Layer.Draw(mapDisplayDevice, …)` (xTile tile loop) → `End` |
| water | `Begin(Deferred)` → `drawWater` → `End` |
| floor decorations | `Begin(FrontToBack)` → `drawFloorDecorations` (sorted by layer depth) → `End` |
| shadows + building layers | `Begin(Deferred)` → character/farmer `DrawShadow`, building layers via xTile; `Map.RequireLayer("Buildings")`; → `End` |
| **sorted world** | `Begin(FrontToBack)` → `currentLocation.draw(spriteBatch)` (objects, temporary sprites, terrain features, buildings, furniture, light glows …), front layers (xTile), `drawAboveFrontLayer` → `End` (this batch is `Array.Sort`ed on layer depth) |
| always-front layers | per layer `Begin(Texture)` → xTile layer → `End` |
| overlays | `Begin(Deferred)` → `fadeToBlackRect` / `screenGlow` → `End`; `Begin(Deferred)` → `drawAboveAlwaysFrontLayer`; `drawWeather` … |
| lightmap composite | `DrawLightmapOnScreen`: `Begin(lightingBlend, LinearClamp)`, viewport switch, draws `lightmap` scaled by `options.lightingQuality / 2` → `End` |
| map edge fixes, rain tint, etc. | more `Begin(Deferred)`/`End` pairs |

That is **17 `SpriteBatch.Begin/End` pairs in `DrawWorld`** (13 × `SpriteSortMode.Deferred`,
2 × `SpriteSortMode.Texture`, 2 × `SpriteSortMode.FrontToBack`) plus the HUD/dialogue/overlay batches in
`_draw`, plus `DrawLighting`/`DrawLightmapOnScreen`.

### 2.2 Where the sprites come from

* **xTile tile layers** — `xTile.Layers.Layer.Draw` → `DrawNormal`: loops the visible tile rectangle and
  calls `displayDevice.DrawTile(tile, location, layerDepth)` for every non-null tile.
  `XnaDisplayDevice.DrawTile` does `tile.TileSheet.GetTileImageBounds(tile.TileIndex)` (a modulo and a
  division), a `Dictionary<TileSheet,Texture2D>.TryGetValue` per tile and then
  `SpriteBatch.Draw(texture, pos, srcRect, color, 0, Vector2.Zero, Layer.zoom, None, layerDepth)` —
  the full 9-argument overload. For a 1280×720 viewport (≈20×12 64-px tiles, plus the layers' row
  margins) and the Back/Buildings/Front/alwaysFront layers this is on the order of a thousand tile
  sprites per frame, with the **Buildings and Front layers inside the `FrontToBack` sorted batch** and the
  Back layer in the `Texture`-sorted batch (`SpriteBatch` then has to sort them by `SortKey`).
* **`GameLocation.draw`** (decompiled `GameLocation.cs` 15581–15733), called inside the `FrontToBack`
  batch:
  * objects: `for l = viewport.Y/64 - 1 .. (viewport.Y+height)/64 + 3`, `for m = …` →
    `objects.TryGetValue(key, out value)` → `value.draw(b, x, y)` for every object on screen (rocks,
    twigs, weeds, crops, … vegetation clutter);
  * `TemporarySprites` loop (particles etc.), `interiorDoors`, `largeTerrainFeatures` (bounds test +
    draw), `buildings` (bounds test), `fishSplashAnimation`, `orePanAnimation`, `furniture`,
    `lightGlows` (`drawLightGlows`, per-glow layer-depth cache + `SpriteBatch.Draw`);
  * farmers/characters/critters/debris drawing first.
* **`GameLocation.drawAboveFrontLayer`** (still inside the `FrontToBack` batch): a viewport grid loop
  with `+7` extra rows that does `terrainFeatures.TryGetValue(key, out value)` per tile and
  `value.draw(b)` for every non-`Flooring` terrain feature (trees, grass, bushes, tilled dirt, …).
  **This is the vegetation path.** Trees/grass are `TerrainFeature`s in 1.6.15, so the farm's trees,
  bushes and grass all flow through this grid loop + `Object.draw` for rocks/twigs/weeds.
* **`drawFloorDecorations`** and **`drawWater`**: further viewport tile-grid loops (floor decorations
  render in their own `FrontToBack` batch).
* **`Game1.drawWeather`**: rain/debris particles drawn in their own batches (weather dependent).

Each `SpriteBatch.Draw` in the managed layer does: `CheckValid(texture)` →
`_batcher.CreateBatchItem()` (array bounds check + count++) → `item.Texture = texture` → sort-key
switch → source-rect → texel math (`TexelWidth/TexelHeight` are precomputed properties, plus
`_TuckTextureCoordinates` because 1.6.15 sets `SpriteBatch.TextureTuckAmount = 0.001f`) → `item.Set(...)`
(writes 4 × 24-byte `VertexPositionColorTexture`) → `FlushIfNeeded()` (one `_sortMode == Immediate`
check). This per-sprite part is lean; the cost is in the **texture switches/flushes** and the
**per-draw native work** below.

### 2.3 Managed MonoGame path per flush and per Begin/End (compat `MonoGame.Framework.dll`, 3.8.6.1 + compat patch)

`SpriteBatch.End()` → `Setup()` (state setters; `_spritePass.Apply()`) → `SpriteBatcher.DrawBatch`:

1. `Array.Sort` for `FrontToBack`/`BackToFront`/`Texture` modes (no sort for `Deferred`).
2. Walk batch items; **on every texture change** `FlushVertexArray(start, end, effect, tex)`:
   * `_device.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, _vertexArray, 0, vertexCount,
     _index, 0, (vertexCount/4)*2, VertexPositionColorTexture.VertexDeclaration)`.
3. `GraphicsDevice.DrawUserIndexedPrimitives<T>` → parameter checks → `PlatformDrawUserIndexedPrimitives`:
   * `SetUserVertexBuffer(...)`: `DynamicVertexBuffer.SetData(...)` → `PlatformSetData` →
     `GCHandle.Alloc(data, Pinned)` + `MGG.Buffer_SetData(device, ref handle, offset, ptr,
     elementCount, stride, elementSize, discard)` → `_userVertexBuffers[hash]` lookup, 2000-vertex
     buffer, `SetDataOptions.NoOverwrite` while it fits, `Discard` when full → `SetVertexBuffer(buffer)`.
   * `SetUserIndexBuffer(...)`: `DynamicIndexBuffer.SetData(...)` → **another `GCHandle.Alloc` +
     `MGG.Buffer_SetData` of `_index` (the same static quad-index pattern every flush)** →
     `Indices = buffer`.
   * `ApplyState(true)`: `PlatformApplyState` — when the vertex buffer changed
     (`_vertexBuffersDirty`): `_vertexShader.GetOrCreateLayout(_vertexBuffers)` (dictionary
     lookup/hash of the vertex declarations) + `MGG.GraphicsDevice_SetInputLayout`, then
     `MGG.GraphicsDevice_SetVertexBuffer` per slot; then `_vertexConstantBuffers.SetConstantBuffers`
     + `_pixelConstantBuffers.SetConstantBuffers` (**each buffer's `PlatformApply` calls
     `MGG.Buffer_SetData` if dirty and always calls `MGG.GraphicsDevice_SetConstantBuffer`**);
     `VertexTextures/VertexSamplerStates/Textures/SamplerStates` dirty walks; clears the dirty flags.
   * `MGG.GraphicsDevice_DrawIndexed(Handle, TriangleList, primitiveCount, startIndex, startVertex)`.

`SpriteBatch.Setup()` (once per Begin/End pair) sets `BlendState`/`DepthStencilState`/
`RasterizerState` (setters early-out when the same instance) and `SamplerStates[0]`, then
`_spritePass.Apply()` → `EffectPass.Apply()`:
* `SpriteEffect.OnApply()`: computes `_projection` only when the viewport size changed, then
  **unconditionally `_matrixParam.SetValue(projection)`** → `EffectParameter.StateKey = NextStateKey++`.
* `SetShaderSamplers` (SpriteEffect has no samplers), `ConstantBuffer.Update(parameters)`: sees the new
  `StateKey` → `_dirty = true` + `BlockCopy` of the 64-byte matrix.
* `device.SetConstantBuffer(Pixel, 0, cb)` → `_pixelConstantBuffers[0] = cb`.
* Next `ApplyState` → `ConstantBuffer.PlatformApply` → `MGG.Buffer_SetData(...)` (push buffer memcpy,
  sets native `dirty = true`) → `_dirty = false`; **always** `MGG.GraphicsDevice_SetConstantBuffer`.

So each Begin/End pair re-uploads the 64-byte matrix even when nothing changed, and every draw after it
calls `SetConstantBuffer` again.

### 2.4 Native Vulkan path (`libmgruntime.a`, `MGG_Vulkan.cpp` 216 KB, single command buffer per swapchain frame)

`MGG_GraphicsDevice_DrawIndexed` (and `Draw`/`DrawIndexedInstanced`):
`MGVK_UpdateRenderPass` (early-out while in the render pass) → topology check → `MGVK_UpdatePipeline` →
`MGVK_TouchDrawBuffers` → `vkCmdBindIndexBuffer` → `vkCmdDrawIndexed`.

`MGVK_UpdatePipeline(commandBuffer, currentFrame)`:
* `shaderDirty` / `pipelineStateDirty`: on a pipeline change → `vkCmdBindPipeline`, `scissorDirty`,
  `uniformsDirty = 0xFFFFFFFF`, `textureSamplerDirty = 0xFFFFFFFF`, `descriptorSets = nullptr`,
  `vertexBuffersDirty = 0xFFFFFFFF`, `blendFactorDirty`, `vkCmdSetViewport`. (At the start of each
  frame the managed `BeginFrame` calls `SetRenderTargets`/`SetViewport`, so the first draw re-applies
  everything; also true after `SetRenderTarget(lightmap)` / back — that is why the lighting pass and RT
  switches are relatively expensive in pipeline binds, which is expected.)
* `scissorDirty` / `blendFactorDirty` blocks.
* **`if (uniformsDirty || textureSamplerDirty)`** → `MGVK_UpdateDescriptors` per shader stage:
  * early-out check `(uniformsDirty & shader->uniformSlots) == 0 && (textureSamplerDirty & …) == 0`;
  * hash of `uniformSlots`, texture ids, sampler ids, `frameIndex`; lookup in `shader->usedSets`
    (`std::map<uint32_t, MGVK_DescriptorInfo*>`), on miss pop from `freeSets` (refilled in batches of
    16384 descriptor sets), fill the `VkWriteDescriptorSet`s and call `vkUpdateDescriptorSets`;
  * **then, unconditionally when `shader->uniformSlots != 0`**: copy `src->push` (the constant buffer's
    CPU data) into `frame.uniforms` at `frame.uniformOffset` (`MGVK_BufferCopyAndFlush` → `memcpy` +
    `vmaFlushAllocation(allocator, alloc, offset, 64)`), advance the offset by the aligned size,
    `*dynamicOffset = offset`;
  * `info->frame = currentFrame; *current = info->set;`
* `if (vertexBuffersDirty)` → `vkCmdBindVertexBuffers`.
* After the calls, the caller does **`vkCmdBindDescriptorSets`**.

The smoking gun: `MGG_GraphicsDevice_SetConstantBuffer` marks `uniformsDirty |= 1 << stage` when the
buffer changed **or `buffer->dirty`**. Constant buffers are "push" buffers
(`MGG_Buffer_Create(type=Constant, dynamic=true)` → `buffer->push = new mgbyte[size]`).
`MGG_Buffer_SetData` sets `buffer->dirty = true` before copying into `push` — and **nothing ever clears
`dirty` on the push buffer** (`MGVK_BufferCopyAndFlush` clears `dirty` on the destination
`frame.uniforms`, not on the source). Therefore after the first upload:

* every `ApplyState` (i.e. every draw flush) calls `SetConstantBuffer` → `uniformsDirty |= pixel`;
* `MGVK_UpdateDescriptors` does **not** early-out on every draw: hash + `std::map` lookup (hit) +
  `memcpy` 64 B + `vmaFlushAllocation`/`vkFlushMappedMemoryRanges` + writes the dynamic offset;
* `vkCmdBindDescriptorSets` is issued **on every draw**;
* `vkCmdBindIndexBuffer` is issued **on every draw** (comment `// TODO: Detect if we need to rebind the
  same index buffer?`);
* `MGG_Buffer_SetData` (vertex **and** index, every flush) → `MGVK_BufferCopyAndFlush` →
  `vmaFlushAllocation` per write; `Discard` every 2000 vertices / 6000 indices →
  `MGVK_BufferDiscard` walks the free list (`(device->frame - currBuf->frame) >= freeFrames`,
  `freeFrames = swapchainCount + 1`) and otherwise `vmaCreateBuffer`s a new buffer;
* non-redundant per-draw work that stays: `MGVK_UpdateRenderPass` early-out, `MGVK_UpdatePipeline`
  bookkeeping, `MGVK_TouchDrawBuffers` (8 slots), `vkCmdDrawIndexed`.

`MGG_GraphicsDevice_Present`: `vkEndCommandBuffer` → `vkQueueSubmit` → `vkQueuePresentKHR` (→
`MGG_SwitchFps_OnPresent` on Switch) → cleanup transfers → rotate `pending`/`discarded` buffer lists →
`++frame` → `MGVK_PrepareFrame`: `vkWaitForFences` (only if that frame slot is still rendering) +
`vkAcquireNextImageKHR` + `MGVK_ProcessDescriptorCaches` (loops **all shaders × all used descriptor
sets** each frame, erasing entries older than `freeFrames`) + `MGVK_DestroyFrameResources` + reset
`uniformOffset = 0` + `vkResetCommandBuffer`/`vkBeginCommandBuffer`.

### 2.5 SMAPI per-frame hooks

`Game1._draw`/`DrawWorld` call `hooks.OnRendering(step, …)` / `hooks.OnRendered(step, …)` around each
section (~20 calls per frame, `SModHooks.OnRendering` → `SCore.OnRenderingStep`). Each call:
`if (LastRenderEventTick.Value != SCore.TicksElapsed) { RaiseRenderEvent(events.Rendering, …); … }`,
a `switch (step)` raising the specific event and `if (events.RenderingStep.HasListeners)`. With no
rendering-event mods `RaiseRenderEvent` returns at `if (!@event.HasListeners) return;` — no allocation,
a handful of static reads. NPCMapLocations does not subscribe per-frame render events (its map is drawn
in the map menu). **SMAPI rendering hooks are not a meaningful per-frame cost** in this setup; the cost
would only show if a mod subscribed to `RenderingStep`/`Rendering`/`RenderingWorld`/`RenderingHud`.

### 2.6 Update path (`Game1.Update`)

* `Game1.Update` (106 IL instructions, one big dispatcher with many inline calls) → `UpdateLocations`
  → `Utility.ForEachLocation(location => _UpdateLocation(location, time))` — **every loaded location**:
  `location.UpdateWhenCurrentLocation(time)` only when inhabited, then
  `location.updateEvenIfFarmerIsntHere(time)` for **all** locations.
* `GameLocation.UpdateWhenCurrentLocation` (965 IL): `updateMap()`, `wasUpdated` guard, furniture
  updates, `AmbientLocationSounds.update`, critters, `updateWater`, **`Map.Update(ms)`** (xTile animated
  tiles), debris/projectiles `RemoveWhere`, `_activeTerrainFeatures` `tickUpdate` loop,
  `largeTerrainFeatures.RemoveWhere`, `resourceClumps.tickUpdate`, event update,
  **`objects.Lock(); foreach (objects.Values) updateWhenCurrentLocation(time); objects.Unlock()`** — all
  objects of the location, not only visible ones — then player-adjacent tile lookups (9 neighbours +
  sign checks), animals and buildings.
* `updateEvenIfFarmerIsntHere` (121 IL): `netAudio.Update()`, three event polls, `updateCharacters`,
  temporary sprite loop, `building.updateWhenFarmNotCurrentLocation`, animal updates for non-current
  locations.
* `GameLocation.draw`/`update` run through `NetDictionary`/`NetCollection` fields for objects,
  terrain features and characters (net-field `.Value` reads).

Whether `update` or `draw` dominates on the console is **exactly what the `fps-profile` slots measure**
(§5); static reading alone cannot split them.

### 2.7 GC / allocations

The hot draw loops themselves are allocation-free (`Rectangle`, `Vector2` are structs; `SpriteBatchItem`
is pooled; `_currentLocationFarmersForDisambiguating` reuses a list; `drawLightGlows` caches layers in
`lightGlowLayerCache`). Per-frame allocations that can exist are in game logic (particles, `TemporarySprites`,
lambdas/closures in update handlers, `Debris`/`Projectile` `RemoveWhere` predicates, string building for
HUD text). The `fps-profile` line reports `gc=<gen0>/<gen1>/<gen2>` and `allocDelta=<KiB>kB` per printed
window so a GC/allocation problem would be visible (since the 2026-12-22 follow-up `allocDelta` replaces the
old `heapDelta`, whose `GC.GetTotalMemory(false)` call itself stalled one frame per second; see
`fps-hotpaths-phase2.md` §2.8).

---

## 3. Hotspot ranking (static evidence)

| Rank | Hotspot (main thread, Core0) | Kind | Evidence | Covered by |
|---:|---|---|---|---|
| 1 | Native per-draw Vulkan state: descriptor hash/lookup, uniform re-copy + `vmaFlushAllocation` + `vkCmdBindDescriptorSets` on every draw; `vkCmdBindIndexBuffer` on every draw | driver calls / NVK command recording | §2.4 `src->dirty` never cleared; `static int MGVK_UpdateDescriptors` | **fixed** (native patch) + `mg-profile` counters |
| 2 | Native per-flush upload: vertex + index `MGG_Buffer_SetData` → 2 × `memcpy` + 2 × `vmaFlushAllocation`; discards/new VMA buffers | driver calls | §2.4 `MGVK_BufferCopyAndFlush`, `MGVK_BufferDiscard` | **fixed** (deferred batch flush + static index buffer) + `mg-profile` |
| 3 | Managed per-flush work: index buffer re-upload (`GCHandle` + `P/Invoke` + memcpy), `ApplyState` walks, layout dictionary lookup on buffer changes | managed (AOT) | §2.3 | **partly fixed** (static index buffer); rest is small |
| 4 | Managed per-Begin/End: `SpriteBatch.Setup` + `EffectPass.Apply` + `SpriteEffect.OnApply` always `SetValue` + `ConstantBuffer.Update` + `Buffer_SetData` push copy | managed (AOT) | §2.3, 17 pairs in `DrawWorld` | **fixed** (SpriteEffect skip) + native dirty clear |
| 5 | Game draw work: xTile tile loop (dictionary lookup + `SpriteBatch.Draw` per tile), `GameLocation.draw` objects/terrain-feature grid loops, layer-depth sort of `FrontToBack` batches | managed (AOT) | §2.1–2.2 | measured by `fps-profile` slots `world`, `loc.draw`, `loc.above`, … (remainder = xTile layers) |
| 6 | Game update work: `UpdateWhenCurrentLocation` (all objects + active terrain features + `Map.Update`), `updateEvenIfFarmerIsntHere` over all locations | managed (AOT) | §2.6 | measured by `update`, `upd.loc`, `loc.upd`, `loc.upd2` |
| 7 | Lighting: extra render target (`SetRenderTarget(lightmap)` → pipeline/descriptor rebind) + clear + full-screen ambient quad + per-light draws + composite pass | both | §2.1 | measured by `lighting`, `lightmap` |
| 8 | `FrontToBack` sort (`Array.Sort` over `SpriteBatchItem`, `IComparable<SpriteBatchItem>.CompareTo` per comparison) | managed | §2.3 | measured in `world`/`loc.above` remainder; not changed (low risk of being dominant with a few hundred items) |
| 9 | SMAPI `OnRendering/OnRendered` hooks | managed | §2.5 | measured in `draw` remainder; not a cost without render-event mods |
| 10 | Texture uploads (`MGG_Texture_SetData`: staging buffer alloc + copy + transfer cmd + fence per upload) | driver | `MGG_Texture_SetData` | not per frame (asset load only); counted by `mg-profile` `texUp`/`texBytes` |
| 11 | Present: `vkQueueSubmit`/`vkQueuePresentKHR`/`vkEndCommandBuffer`/fence wait | driver | §2.4 | timed by `mg-profile` `cpu endCB/submit/present/wait` |

Expected effect of the implemented fixes on the native counters (should be confirmed on hardware,
numbers are per frame in a vegetation scene):

* `unifCopy`: was ≈ number of draws × stages with uniforms (every draw after the matrix was re-uploaded);
  should drop to ≈ (uniform changes = roughly the number of `SpriteBatch.Begin/End` pairs whose batch
  actually drew something, ~17–25) + pipeline changes, with the rest counted as `unifReuse`.
* `descUpdate` / `descDirty`: from ≈ draws to ≈ texture switches + uniform changes.
* `bindDS`: from ≈ draws to ≈ `descUpdate` (only when the cached set or its dynamic offset changed).
* `bindIB`: from ≈ draws to a handful per frame (static SpriteBatch index buffer + render pass changes).
* `mappedFlushes`: from (draws + 2 × texture flushes) `vkFlushMappedMemoryRanges` calls to a handful
  (one per distinct dynamic buffer touched + the frame uniform buffer).

---

## 4. Implemented optimizations

### 4.1 Native: `native/mgruntime/patches/monogame-hotpath-perf.patch` (34,350 B, SHA-256 `f7e210c2…65ad27`)

Applies after `monogame-salty-fps.patch` on `native/monogame/vulkan/MGG_Vulkan.cpp`; adds
`native/monogame/vulkan/MGG_Profile.h` and `MGG_Profile.cpp`. Build: `native/mgruntime/build.sh`
(patch hash list, apply list, `vulkan/MGG_Profile.cpp` in `MGRUNTIME_SRCS`, `MGRUNTIME_PROFILE` env).

1. **Consume the uniform dirty flag + reuse the cached frame-uniform offset** (`MGVK_UpdateDescriptors`):
   * the source constant buffer's `dirty` is cleared (`src->dirty = false`) once its `push` bytes have
     been copied into `frame.uniforms` — so `MGG_GraphicsDevice_SetConstantBuffer` no longer sets
     `uniformsDirty` on every draw while the constant data is unchanged (a new `Buffer_SetData` sets
     `dirty = true` again, a changed buffer pointer or pipeline change sets `uniformsDirty` as before);
   * `MGVK_DescriptorInfo` gets `uint32_t uniformOffset` and `uint32_t uniformGeneration`; uniform data is
     only appended to the frame uniform buffer when `(uniformsDirty & shader->uniformSlots) != 0`, the
     descriptor set is a fresh / recycled one (`created`), the cached entry was last used in an earlier
     frame (`info->frame != currentFrame`, because `frame.uniformOffset` resets to 0 in
     `MGVK_PrepareFrame`), or the stage's uniform data changed since this entry was uploaded
     (`info->uniformGeneration != device->uniformGeneration[stage]`; the generation is bumped whenever
     `SetConstantBuffer` marks a stage dirty and on pipeline changes). On a same-frame cache hit with
     unchanged uniform data the cached offset is reused (`*dynamicOffset = info->uniformOffset`) — no
     copy, no flush.
   * Semantics: the frame uniform buffer is append-only within a frame; old offsets stay valid, so
     reusing an offset whose content is unchanged (and whose only consumer is this frame's command
     buffer) is safe. `malloc`-style offset exhaustion is unchanged from upstream (asserts if
     `offset + size >= buffer->dataSize`).
2. **Deferred mapped-buffer flush** (`MGVK_MarkBufferFlush` / `MGVK_FlushPendingBufferWrites`,
   `MGG_GraphicsDevice::pendingFlushes`): `MGVK_BufferCopyAndFlush` (both overloads) now only `memcpy`s
   and records a `(allocation, offset, size)` entry, coalesced per allocation (min offset, max end).
   The recorded ranges are flushed with `vmaFlushAllocation` once per frame in
   `MGG_GraphicsDevice_Present` right before `vkQueueSubmit`, and before the other submits that can
   consume recorded draw work (`MGVK_FlushCommands`, `MGG_GraphicsDevice_GetBackBufferData`,
   `MGG_OcclusionQuery_GetResult`). The GPU only reads these buffers after a queue submit, so flushing
   at submit time is equivalent; on NVK/Tegra (non-coherent `CPU_TO_GPU` memory) this replaces one
   `vkFlushMappedMemoryRanges` per vertex/index write and per uniform copy with one per distinct
   buffer per frame. Staging uploads (`MGG_Texture_SetData`) keep their own immediate flush/submit.
3. **Redundant state-call elimination**:
   * `MGG_GraphicsDevice_SetVertexBuffer`: no dirty bit when the same buffer + offset is already
     pending/bound for this command buffer (`PrepareFrame` resets `vertexBuffersDirty = 0xFFFFFFFF` and
     the pipeline-change branch keeps doing so, so a new command buffer always rebinds).
   * index buffer: `MGG_GraphicsDevice::indexBufferDirty` (set in `SetIndexBuffer`, `PrepareFrame` and on
     pipeline change); `DrawIndexed`/`DrawIndexedInstanced` only call `vkCmdBindIndexBuffer` when it is
     set — this alone removes one driver call per draw in the SpriteBatch path (same index buffer).
   * descriptor sets: `boundDescriptorSets[2]` / `boundDynamicOffsets[2]` / `boundDescriptorSetOffset`
     / `boundDescriptorSetCount` track what was last bound in this command buffer; identical binds are
     skipped; invalidated on `PrepareFrame` and on pipeline change. `MGG_GraphicsDevice_SetTexture` /
     `SetSamplerState` skip the dirty flag for an unchanged pointer; `SetScissorRectangle` skips the
     dirty flag for an unchanged rectangle.
4. **Optional native profiler** (`MGRUNTIME_PROFILE=1`, `-DMGRUNTIME_PROFILE=1`): `MGG_Profile.{h,cpp}`
   + counters at the call sites (§5.2). Compiles to nothing in normal builds (`MGG_Profile.cpp` is an
   empty TU, archive still has 157 exported symbols).

No change to rendering order, geometry, shader state semantics or present pacing.

### 4.2 Managed: `native/monogame-compat/patches/monogame-stardew-hotpath.patch` (6,471 B, SHA-256 `3a4e4e60…6230e`)

Applies after `monogame-stardew-compat.patch` (compat `MonoGame.Framework.dll` build only; no public API
change, no new `[DllImport]`). Files: `Graphics/SpriteBatcher.cs`,
`Platform/Native/GraphicsDevice.Native.cs`, `Graphics/Effect/SpriteEffect.cs`.

1. **Shared static quad index buffer for SpriteBatch flushes** — `SpriteBatcher.FlushVertexArray` now
   calls a new `internal GraphicsDevice.DrawSpriteBatch(VertexPositionColorTexture[] vertexData, int
   vertexCount)` (both the default and the custom-effect paths). It binds the user vertex buffer
   (`SetUserVertexBuffer`, exactly as before), lazily creates one `IndexBuffer(IndexElementSize.SixteenBits,
   short.MaxValue/6*6, BufferUsage.WriteOnly)` per device filled with the same `0,1,2, 1,3,2, …` quad
   pattern as `SpriteBatcher._index`, sets `Indices = _spriteIndexBuffer` (managed setter early-outs
   when unchanged), `ApplyState(true)` and `MGG.GraphicsDevice_DrawIndexed(TriangleList,
   vertexCount/4*2, 0, startVertex)`. It disposes the index buffer in `PlatformDispose`. Removes one
   `GCHandle` + `P/Invoke` (`MGG_Buffer_SetData`) + memcpy + mapped-memory flush per texture flush.
   Other `DrawUserIndexedPrimitives` callers keep the original path; `SetIndexBuffer` switches back
   automatically (`_indexBufferDirty`).
2. **`SpriteEffect.OnApply()` only uploads a changed transform** — remembers `_lastMatrix` /
   `_hasLastMatrix` and calls `_matrixParam.SetValue(...)` only when the resulting matrix (projection
   or `TransformMatrix * projection`) differs from the last one. Unchanged `SpriteBatch.Begin/End`
   pairs no longer bump the `EffectParameter.StateKey`, so `ConstantBuffer.Update` leaves `_dirty`
   false and `ConstantBuffer.PlatformApply` skips `MGG.Buffer_SetData` — which, together with native
   fix 1, is what makes `uniformsDirty` stay clear between matrix changes.

### 4.3 Game-level (GamePatcher): diagnostic only

`fps-profile` (§5.1) is diagnostic and opt-in; **no game logic/rendering pass was changed** in this
branch. Rationale: the game-side split (update vs draw vs which section) is unknown until the
`fps-profile` line exists on hardware; changing game code without that evidence would be guesswork and
risk gameplay semantics. Likely follow-up candidates once data exists: caching per-frame lookups in
`GameLocation.drawAboveFrontLayer` / `draw` grid loops, avoiding `Map.Update` or object loops for
non-visible work if `loc.upd`/`upd.loc` dominates, or a `FrontToBack` sort fast path if sorting shows up.

---

## 5. Instrumentation (profiling build for real hardware)

Two complementary, opt-in layers; both print to stdout, which on the Switch launcher is captured in
`sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-YYYYMMDD-HHMMSS.log`.

### 5.1 `fps-profile` GamePatcher pass — managed section timers + GC counts

Files: `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/FpsProfilePass.cs`,
`GamePatchCatalog.FpsProfileId = "fps-profile"`, `GamePatcher.cs`, `Models/GamePatcherApplyOptions.cs`
(`FpsProfile`), `Cli/CliApplication.cs` (`--fps-profile`), `scripts/stage_patch.sh` (`--fps-profile`,
`patch.json` `fpsProfile`), tests `tests/StardewMAPI.Nx.GamePatcher.Tests/FpsProfilePassTests.cs`,
`CatalogAndJsonTests.cs`/`CliTests.cs`/`ZlibSavesPassTests.cs`/`JsonSavesPassTests.cs` (pass count 18).

What it adds to `Stardew Valley.dll`: a new type `StardewMAPI.Nx.Diagnostics.FpsProfile` (same technique
as the proven `save-timing` helper: no new assembly reference, only members the game already references
– `System.Diagnostics.Stopwatch.GetTimestamp/Frequency`, `System.GC.CollectionCount` (and, since the
follow-up, `System.GC.GetTotalAllocatedBytes(bool)` added as a member ref on the existing `System.GC`
type reference instead of `GC.GetTotalMemory`), `System.Console.WriteLine`,
`System.String.Concat(string,string)`, `System.Int64.ToString()`; it is
AOT-compiled with the game assembly):

* `Begin(int slot)` / `End(int slot)` — `beg[slot] = Stopwatch.GetTimestamp()`, `acc[slot] += now - beg[slot]`;
  no allocation, no I/O.
* `Frame()` — called once per frame at the end of `Game1.Draw`; counts frames and the frame period
  (`now - lastFrame`), and once per second prints one line and resets the window.
* `Init()`, `Print(long now)`, `Scale(long ticks, long freq)` — helpers.

If a method's return is on an exception-handler boundary the ret is left untimed (the next `Begin`
overwrites the start tick, so no corruption); an entry/every-ret conflict drops a non-core slot with a
detail note; a missing target method fails the pass cleanly (`Unsupported`, no output written).
`InsertSequences` retargets both branch operands and exception-handler `TryStart/TryEnd/
HandlerStart/HandlerEnd/FilterStart` references to the first inserted instruction; `HandlerStart`/
`FilterStart` anchors are treated as unsafe and never inserted before.

Slots and methods on Stardew Valley 1.6.15.24356 (all 15 instrumented, verified):

| Slot | Label | Method (entry → every `ret`) |
|---:|---|---|
| 0 | `update` | `Game1.Update(GameTime)` |
| 1 | `draw` | `Game1.Draw(GameTime)` (+ `Frame()` after `End(1)`) |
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

Log line (one per second, stdout → launcher log):

```
fps-profile: frames=60 avg=16800us update=4300us draw=12100us world=11400us lighting=300us lightmap=200us weather=150us hud=250us upd.loc=3500us loc.draw=6200us loc.water=80us loc.floor=200us loc.above=700us loc.front=150us loc.upd=1800us loc.upd2=400us gc=3/0/0 allocDelta=123kB
```

* All times are **microseconds per frame** averaged over the printed window; `avg` is the mean interval
  between `Frame()` calls (the frame period including present/vsync) — compare it with 16667 µs.
* Slots are cumulative and nest: `update` includes `upd.loc` (which includes the inhabited location's
  `loc.upd` + every location's `loc.upd2`); `draw` includes `world` (`world` includes `lighting`,
  `loc.draw`, `loc.water`, `loc.floor`, `loc.above`, `lightmap`, `weather`); `loc.above` / `loc.upd` are
  current-location only.
* Not covered by a slot (stays in the parent's remainder): **xTile layer tile draws** (background,
  building, front and always-front layers, drawn from `Game1.DrawWorld` through xTile `Layer.Draw`),
  menus, SMAPI rendering hook callbacks, `SpriteBatch` work itself. So `world` minus the slots ≈ xTile
  tile layers + batch setup/End; `draw` minus `world` ≈ HUD/menus/dialogue/overlays + SMAPI hooks.
* `gc` = `GC.CollectionCount(0/1/2)` over the window; `allocDelta` = allocated bytes in KiB from
  `GC.GetTotalAllocatedBytes(false)` since the previous print (O(1) read of the Mono sgen allocation
  counter that is refreshed at each collection; 0 in a window without a GC). It replaces the original
  `heapDelta` (`GC.GetTotalMemory(false)`), which walked the whole major heap under the GC lock and cost
  60–75 ms once per second in world on hardware (see `fps-hotpaths-phase2.md` §2.8).

### 5.2 `mg-profile` native profiler (`MGRUNTIME_PROFILE=1`)

`MGG_Profile.{h,cpp}` + `MGP_PROF_*` call sites in `MGG_Vulkan.cpp` (all compiled out unless
`-DMGRUNTIME_PROFILE=1`). Uses `clock_gettime(CLOCK_MONOTONIC)` (works on hardware and in NeXium; note
`armGetSystemTick()`'s `cntpct_el0` read is not emulated by NeXium, and native stdout is not captured by
NeXium — the line is also mirrored with `svcOutputDebugString` so it shows up in NeXium/nxlink logs).

One line per second to stdout (launcher log) and the debug output, integer microseconds per frame:

```
mg-profile: frames=61 interval=16665us | cpu endCB=7 flush=103 submit=95 present=0 wait=2us | draws=122 (draw=61 indexed=61 inst=0) bindVB=122 bindIB=61 bindDS=122 descDirty=122 descUpdate=183 descHit=183 descMiss=0 descVkUpdate=0 unifCopy=122 unifReuse=0 | mappedWrites=305 mappedFlushes=244 discards=1 bufCreates=1 | passes=61 clears=61 setTargets=61 viewports=122 scissors=122 pipeCreate=0 | texUp=0 texBytes=0
```

(this is the real line from the NeXium `mg-smoke2` run, 2 draws/frame.)

| Field | Meaning |
|---|---|
| `frames`, `interval` | presents in the window / mean present interval (µs) |
| `cpu endCB`, `flush`, `submit`, `present`, `wait` | µs per frame in `vkEndCommandBuffer`, `MGVK_FlushPendingBufferWrites`, `vkQueueSubmit`, `vkQueuePresentKHR`, `vkWaitForFences` (in `MGVK_TryAcquireSwap`) |
| `draws (draw indexed inst)` | calls to `MGG_GraphicsDevice_Draw` / `DrawIndexed` / `DrawIndexedInstanced` |
| `bindVB`, `bindIB`, `bindDS` | `vkCmdBindVertexBuffers` / `vkCmdBindIndexBuffer` / `vkCmdBindDescriptorSets` issued |
| `descDirty` | times the `uniformsDirty || textureSamplerDirty` descriptor block ran in `MGVK_UpdatePipeline` |
| `descUpdate` | `MGVK_UpdateDescriptors` calls that passed the early-out check |
| `descHit`, `descMiss`, `descVkUpdate` | used-descriptor cache hits / misses (new or recycled set) / `vkUpdateDescriptorSets` calls |
| `unifCopy`, `unifReuse` | uniform pushes copied into the frame uniform buffer / cached offset reused without copying |
| `mappedWrites`, `mappedFlushes` | `MGVK_MarkBufferFlush` calls / `vmaFlushAllocation` calls in the per-frame batch |
| `discards`, `bufCreates` | `MGVK_BufferDiscard` calls / `MGVK_Buffer_Create` calls (VMA allocations) |
| `passes`, `clears`, `setTargets`, `viewports`, `scissors`, `pipeCreate` | `vkCmdBeginRenderPass`, `MGG_GraphicsDevice_Clear`, `SetRenderTargets`, `vkCmdSetViewport`, `vkCmdSetScissor`, `vkCreateGraphicsPipelines` |
| `texUp`, `texBytes` | `MGG_Texture_SetData` calls / bytes (asset loads, streaming) |

How to read it for the FPS problem: in the vegetation scene compare `draws` with `unifCopy`/`descUpdate`/
`bindDS`/`bindIB`/`mappedFlushes`. Before the native patch these track `draws` (≈1:1); after it
`unifCopy`/`descUpdate`/`bindDS` should be only a fraction (texture switches + Begin/End pairs) and
`mappedFlushes` a small constant. `submit`/`present`/`wait` say how much of the frame is driver submit
vs. game CPU; `draws` is the draw-call count (multiply by the per-call delta to estimate the saving).

### 5.3 Profiling build recipe (hardware)

All from the branch worktree; no release flags change.

```sh
# 1. Native runtime (default optimizations, no profiler) — for a perf build:
bash native/mgruntime/build.sh                      # -> out/libmgruntime.a (10,532,908 B, sha256 077f6614…)

# Optional: native profiler build (adds mg-profile: lines; use for A/B diagnosis only):
MGRUNTIME_PROFILE=1 MGRUNTIME_BUILD_SMOKE=0 bash native/mgruntime/build.sh
#   -> out/libmgruntime.a (10,573,756 B, sha256 33acdedb…)

# 2. Managed compat MonoGame.Framework.dll (includes monogame-stardew-hotpath.patch):
bash native/monogame-compat/build.sh                # -> out/MonoGame.Framework.dll (769,024 B, sha256 ce915a76…)
bash native/monogame-compat/verify-refs.sh --game-dir <game managed dir>   # optional, host-only

# 3. Patch the game (add --fps-profile for the diagnostic build; keep it off for release):
bash scripts/stage_patch.sh --workdir <work> ... --monogame-dll <compat out/MonoGame.Framework.dll> \
     --fps-profile --content-root romfs:/Content --zlib-saves ...   # (same other flags as the normal NSP build)
# 4. scripts/stage_aot.sh ... ; scripts/stage_link.sh ... with native/mgruntime/out/libmgruntime.a ;
#    scripts/stage_nsp.sh ... — unchanged, the coordinator's normal build chain.
```

The final NSP is built by the coordinator; for the profiling NSP add `--fps-profile` to the
`stage_patch.sh` invocation (the pass adds a new type to the patched `Stardew Valley.dll`; AOT compiles
it like `SaveTiming`; no new assembly). If the native profiler build is used, point
`MGRUNTIME_LIB_DIR` / copy `out/libmgruntime.a` from the `MGRUNTIME_PROFILE=1` build into
`native/mgruntime/out/libmgruntime.a` before `stage_link.sh`.

In-game: walk to the farm among trees/rocks/bushes, let it run ~10 s, then read
`sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-*.log`:

```sh
grep -E 'fps-profile:|mg-profile:' logs/launcher/launcher-*.log
```

With only the managed diagnostic NSP (no native profiler): `fps-profile:` lines only. With the native
profiler `libmgruntime.a`: both line kinds (plus the lines appear in NeXium/nxlink debug output).
Report the lines from (a) standing still on the farm, (b) walking through the vegetation, and (c) a
60-FPS scene for contrast; `avg` vs `update`+`draw` tells whether the frame period is CPU or present
bound, and the slot split decides the next game-side optimization.

---

## 6. Verification performed (this branch)

| Check | Result |
|---|---|
| `MGRUNTIME_BUILD_SMOKE=0 bash native/mgruntime/build.sh` (default) | 12 sources, `out/libmgruntime.a` **10,532,908 B** sha256 `077f6614a19df825f5d7300837706d2c1d227c5ed2385985a1ae602afbcab425`, 157 exported `MGG_/MGP_/MGM_/MGA_/MGI_` symbols; `MGG_Vulkan.cpp`/`MGG_Profile.cpp` compile with no new warnings (only the pre-existing VMA header warnings) |
| `MGRUNTIME_PROFILE=1 MGRUNTIME_BUILD_SMOKE=1 bash native/mgruntime/build.sh` | 12 sources, `out/libmgruntime.a` **10,573,756 B** sha256 `33acdedb0f1fbe6d8a649ac21f35b593b09d2de1bdfcf12f2acb57745850a66` (161 exported symbols = +4 `MGG_Profile_*`); `out/mg-smoke2.nro` **72,619,332 B** sha256 `1c3813cb9ef68890d6e350ce7290e3691eb43846f60c1a9417be8ea5acd3ed39` |
| NeXium 0.1.0 (Dynarmic) `mg-smoke2.nro` (profile build) | **PASS**: `PASSED managed Main end rc=0`, 300 frames, `presented=300`, 0 error-ish lines; **5 `mg-profile:` lines** with real counters (see §5.2 sample) — validates all native hot-path changes on the smoke's SpriteBatch + BasicEffect + texture upload + present path. Log: `%TEMP%\opencode\fps-hotpaths\nexium-run\nexium-smoke-profile.log` |
| NeXium smoke before the `svcOutputDebugString` mirror (first profile build) | PASSED 300 frames, 0 errors (no `mg-profile:` visible because NeXium does not capture native stdout) |
| `bash native/monogame-compat/build.sh` | 0 errors, 29 unique warnings (upstream baseline), `out/MonoGame.Framework.dll` **769,024 B** sha256 `ce915a768538da61ee300b327ee73a5e0206cb8a438b1a94bd7ea2ba9b70fe2c`; patches applied: switch, compat, `monogame-stardew-hotpath.patch` |
| `bash native/monogame-compat/verify-refs.sh --game-dir <orig managed> --extra-ref <SMAPI dll>` | 135 MonoGame type refs / 559 member refs across 5 assemblies; missing 0 / kind mismatches 0 / members 0 |
| `dotnet test tests/StardewMAPI.Nx.GamePatcher.Tests -c Release` | **179/179 pass** (incl. 6 new `FpsProfilePassTests`: opt-in selection, CLI help/list, synthetic `Game1`/`GameLocation` apply + helper method presence + balanced `Begin(id)`/`End(id)` pairs + `Frame()` only after `Game1.Draw`, and an execution test that loads the patched synthetic assembly, runs Begin/End/Frame for >1 s and matches the exact printed line) |
| `GamePatcher.Cli apply --pass fps-profile` on the real `Stardew Valley.dll` 1.6.15.24356 | **Applied**, 15/15 methods (table §5.1), each `verified=True`, `IL verification` OK, output 5,397,504 B sha256 `26c5c668…066d2` (diagnostic-only apply; real build applies the default passes too); helper decompiles to the intended C# (`ilspycmd -t StardewMAPI.Nx.Diagnostics.FpsProfile`) |
| `bash -n scripts/stage_patch.sh`, `--help` | syntax OK, `--fps-profile` documented |
| Determinism | default `libmgruntime.a` rebuilt twice → identical sha256; mgruntime patch applies cleanly after `monogame-salty-fps.patch` |

Not verified here: real Switch hardware (no console/SD access from this agent) — the A/B FPS and
counter comparison is the pending hardware step (§5.3/§7). No full AOT/NSP build was run on this branch.

Artifacts kept in scratch `%TEMP%\opencode\fps-hotpaths\` (not committed; outputs are gitignored):
`libmgruntime.a` (default, `077f6614…`), `libmgruntime-profile.a` (`33acdedb…`),
`mg-smoke2-profile.nro` (`1c3813cb…`), `nexium-run/nexium-smoke-profile.log`, `patchtest/` (real-DLL
`fps-profile` apply + report), `decomp/` (decompiled game + xTile sources), `out-native.patch`,
`out-managed.patch`.

### 6.1 Branch changes

```
docs/research/fps-hotpaths.md                                         (this report)
native/mgruntime/patches/monogame-hotpath-perf.patch                  (new; native hot-path fixes + MGG_Profile)
native/mgruntime/build.sh                                              (apply new patch; MGRUNTIME_PROFILE env; MGG_Profile.cpp source)
native/mgruntime/README.md                                             (patch/env docs)
native/monogame-compat/patches/monogame-stardew-hotpath.patch          (new; SpriteBatch static index buffer + SpriteEffect skip)
native/monogame-compat/build.sh                                        (apply new patch; hash stamp; reject check)
native/monogame-compat/README.md                                       (patch docs)
src/StardewMAPI.Nx.GamePatcher/GamePatchCatalog.cs                     (FpsProfileId)
src/StardewMAPI.Nx.GamePatcher/GamePatcher.cs                          (register FpsProfilePass, opt-in switch)
src/StardewMAPI.Nx.GamePatcher/Models/GamePatcherApplyOptions.cs       (FpsProfile bool)
src/StardewMAPI.Nx.GamePatcher/Cli/CliApplication.cs                   (--fps-profile option + help)
src/StardewMAPI.Nx.GamePatcher/Patching/Passes/FpsProfilePass.cs       (new pass)
scripts/stage_patch.sh                                                 (--fps-profile, patch.json fpsProfile, docs)
tests/StardewMAPI.Nx.GamePatcher.Tests/FpsProfilePassTests.cs          (new tests)
tests/StardewMAPI.Nx.GamePatcher.Tests/CatalogAndJsonTests.cs          (catalog list + filter)
tests/StardewMAPI.Nx.GamePatcher.Tests/{CliTests,ZlibSavesPassTests,JsonSavesPassTests}.cs  (pass count 17 → 18)
```

---

## 7. Risks, limitations, what remains

**Native patch**
* *Deferred flush*: correctness relies on the GPU reading these buffers only after a queue submit, and
  on every submit path that can consume them flushing first. Covered: `MGG_GraphicsDevice_Present`,
  `MGVK_FlushCommands` (used by `MGG_Texture_GetData` mid-frame readback), `GetBackBufferData`,
  `OcclusionQuery_GetResult`. Staging uploads are unchanged (own immediate flush + transfer submit).
  Buffers are queued (not freed) for `freeFrames` frames after discard/destroy, so pending entries
  remain valid until the flush at Present. NeXium smoke (draw + texture + basic effect + 300 presents)
  passed; hardware visual check (no tearing/stale uniforms) still required.
* *Uniform dirty clearing / offset reuse*: assumes one dynamic uniform binding per shader (the existing
  designer already writes only one `*dynamicOffset` per shader). Each `MGVK_DescriptorInfo` records the
  `uniformGeneration` of the stage data it was uploaded with; `device->uniformGeneration[stage]` is bumped
  by `MGG_GraphicsDevice_SetConstantBuffer` whenever it marks a stage's uniforms dirty and by the
  pipeline-change branch. The cached offset is reused only when `info->frame == currentFrame` **and**
  `info->uniformGeneration == device->uniformGeneration[stage]` — i.e. the offset still holds the current
  constant data. (Without the generation check, a cached descriptor set from an earlier batch in the same
  frame would be reused with the previous batch's uniform contents after a mid-frame constant change such
  as the lighting batch's transform matrix.) Pipeline changes additionally set `uniformsDirty = 0xFFFFFFFF`,
  forcing fresh copies. If a shader had two `UNIFORM_BUFFER_DYNAMIC` bindings, the last offset wins as before.
* *Bind-state dedupe*: per-command-buffer state is reset in `MGVK_PrepareFrame` and on pipeline change;
  `indexBufferDirty` is also set by `SetIndexBuffer`. Multi-window/multi-device or mid-frame command
  buffer restarts (`GetBackBufferData`, `OcclusionQuery_GetResult`, `Texture_GetData`) set
  `renderTargetDirty`/`pipelineStateDirty`, which re-applies everything.
* *Profiler*: `MGRUNTIME_PROFILE=1` adds 4 exported symbols and one `clock_gettime` + a few counter adds
  per draw/present; use it only for diagnosis. `svcOutputDebugString` mirror is harmless on hardware.
* *Not measured on hardware yet*: FPS gain is an estimate. If `submit`/`present` or `wait` dominate the
  `mg-profile` line instead of the per-draw counters, the bottleneck is elsewhere (NVK submit/present or
  vsync pacing), not the per-draw overhead targeted here.

**Managed compat patch**
* `DrawSpriteBatch` duplicates the SpriteBatcher index pattern (kept in sync by comment; both are the
  same 6-indices-per-quad layout). `_spriteIndexBuffer` is created lazily on the render thread, disposed
  in `PlatformDispose`. If a `SpriteBatch` is drawn after the device is recreated, both are recreated
  together (device-lifetime state). `verify-refs.sh` reports 0 missing refs; AOT compile of
  `MonoGame.Framework.dll` will include the new method (it is referenced from `SpriteBatcher`).
* `SpriteEffect` skip compares `Matrix.Equals(Matrix)` (all 16 floats); `TransformMatrix` changes or
  viewport size changes still upload. No behavioural change.

**GamePatcher `fps-profile`**
* Diagnostic only (one type + ~15 call pairs; `Stopwatch.GetTimestamp()` per Begin/End; one
  `Console.WriteLine` per second). Do not ship in release builds. Added type increases the AOT'd
  `Stardew Valley.dll` by a few KB; `--fps-profile` must be passed to both `stage_patch.sh` and hence
  GamePatcher (the AOT stage just compiles the patched assembly).
* Slots do not cover xTile layer draws directly (xTile is a separate assembly) — the `world` remainder
  covers them; a `FrontToBack` sort can show up inside `loc.draw`/`world`.

**What remains (out of scope here)**
* Real-hardware A/B measurement with the recipe in §5.3 (FPS + `fps-profile:` + `mg-profile:` lines):
  the first thing to do with the next profiling NSP.
* Game-side optimizations (only after the slot split says where): e.g. per-frame caching in
  `GameLocation.draw` / `drawAboveFrontLayer` grid loops, reducing `UpdateWhenCurrentLocation`'s work on
  non-visible objects/terrain features, `Map.Update` cost, `FrontToBack` sort fast path. `xTile.dll` tile
  draw loop could be optimised with a separate xTile-targeting pass (GamePatcher currently targets the
  main assembly / declared targets only).
* Using Core1: parallelisable candidates are the CPU vertex generation/prep in `SpriteBatch` (splitting
  a large batch's `SpriteBatchItem.Set` work), independent per-chunk light/particle/weather updates, or
  offloading xTile tile-rect computation — all need the multicore agent's thread map + AOT-thread
  constraints; not attempted here.
* `MONO_GC_PARAMS` / GC tuning: only if `fps-profile` shows `gc`/`allocDelta` spikes; nothing indicates a
  GC problem in the static analysis.
* NVK/Mesa environment tuning: NVK is linked statically (`libvulkan.a` from turbo-switch-vulkan), so
  driver env knobs are not a practical lever here; not changed.
* LLVM/dedup AOT codegen speedups: separate agent.

---

## 8. References

* Hardware FPS/cores report and the Release+JSON NSP: user-provided (2026-12-22); previous perf/zlib
  evidence: `%TEMP%\opencode\final-builds\EVIDENCE-perf.md`.
* `docs/research/fps-counter.md` — SaltyNX NX-FPS publisher in `MGG_GraphicsDevice_Present`
  (`monogame-salty-fps.patch`, unchanged, still applied before the new patch).
* `docs/research/monogame-managed-compat.md`, `monogame-mgruntime-build.md`, `monogame-vulkan.md`,
  `monogame-smoke-ladder.md` — MonoGame compat / runtime / smoke background.
* `docs/research/save-load-performance.md` / `SaveTimingPass.cs` — pattern of the `save-timing` helper
  pass that `fps-profile` mirrors.
* Decompiled `Stardew Valley.dll` 1.6.15.24356 (`Game1.cs`, `GameLocation.cs`) and `xTile.dll`
  (`Layer.cs`, `XnaDisplayDevice.cs`, `TileSheet.cs`) in `%TEMP%\opencode\fps-hotpaths\decomp\`.
* MonoGame 3.8.6.1 sources staged by the two builds (`SpriteBatch.cs`, `SpriteBatcher.cs`,
  `GraphicsDevice.(Native.)cs`, `EffectPass.cs`, `SpriteEffect.cs`, `ConstantBuffer*.cs`,
  `MGG_Vulkan.cpp`).
