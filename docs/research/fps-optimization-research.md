# FPS optimization research for Stardew Valley 1.6.15 on Switch homebrew

Date: 2026-12-26
Branch: `feat/fps-research` (from `main` `ce76313`)
Scope: research + recommendations only; no code, build or runtime changes.
Game/runtime: Stardew Valley 1.6.15 (C# / XNA / MonoGame, single-threaded `Update` → `Draw`, xTile, SMAPI mods), full static AOT via mono-nx + LLVM, no JIT, MonoGame Native (`mgruntime`) on Mesa NVK Vulkan, Horizon, Switch (Tegra X1, app cores 0–2).

Tags used below: **[local]** = measured/derived in this repo's hardware logs or source; **[ext]** = external source; **[claim]** = external project's own claim, not independently reproduced; **[est]** = engineering estimate.

> Follow-up implementation and hardware diagnostic guide for the merged render/CPU/memory work:
> [`fps-integration.md`](fps-integration.md) (`feat/perf-integrate`, with
> [`fps-render-path.md`](fps-render-path.md), [`fps-cpu-gc-threading.md`](fps-cpu-gc-threading.md) and
> [`memory-content-cache.md`](memory-content-cache.md)).

---

## 0. Baseline and the main conclusion

| Quantity | Value | Note |
|---|---:|---|
| Title screen | 60 FPS (16.6 ms) | Not CPU limited |
| In-game average | ~50 FPS, **19.9 ms/frame** | Extra ~3.2 ms/frame over 16.67 ms implies ~20 % of frames (or equivalent stalls) take a second vblank |
| `Update` average | **5.7 ms** | `GameLocation.update` ~5.0 (`loc.upd` 2.6, `obj.upd` 1.6, `loc.upd2` 1.4) |
| `Draw` average | **5.2 ms** | `world` 3.7, `loc.draw` 1.1, `obj.draw` 0.7, `tile` 0.6 |
| Worst frames | **33–43 ms** | While worst measured Update/Draw slots are only 6–7 ms |
| Outside Update+Draw | **~9.0 ms/frame on average** | `19.9 − 5.7 − 5.2`; includes waits, GC, scheduling, loop overhead, present |
| Runtime state | main affinity `0x7`, workers may pin to 1–2, `MONO_GC_PARAMS=nursery-size=16m,minor=simple-par`, AOT no-JIT | After `ce76313` / `gc-tuning` |

**The 33–43 ms worst frames and the ~9 ms average gap outside Update/Draw are the primary bug.** They are close to 2× the 16.67 ms vblank period, and the measured game work (10.9 ms average, ~12–14 ms worst) fits in one vblank. Until that gap is accounted for, game-logic micro-patches and worker threads are optimizing the smaller half of the problem.

Working order for this case:

1. **Account for the frame outside Update/Draw** (present/vsync/catch-up/GC/scheduling/pipeline creation).
2. **Remove avoidable hitches and CPU work** (pipeline cache, GC config, static/single-thread hot paths, LLVM flags).
3. **Only then parallelize**, and only read-only visual work with deterministic merge; a general parallel world update is not supported by the current profile or by the engine's ordering model.

---

## 1. Direction 1 — What Stardew Valley performance mods/forks optimize

### 1.1 Survey

| Project | What it actually does (as far as public sources show) | Applicability to our Switch build |
|---|---|---|
| **SpriteMaster** (ameisen/SV-SpriteMaster; Nexus 4922) | xBRZ upscaling plus performance work: replaces `SpriteBatcher.DrawBatch`'s `Array.Sort` with a stable sort that skips sorting for additive batches (unless `Texture` mode), pre-pins the vertex array with `GC.AllocateUninitializedArray(..., pinned: true)`, shares static 16-bit quad indices, groups snow/weather debris by source rect and submits them with `SpriteBatch.DrawMulti` + `stackalloc` instance spans, texture cache/sliced textures, `SetData`/`GetData` improvements, delegated draw calls. Heavy Harmony/reflection patching; community reports 1.6 compatibility problems. **[ext]/[claim]** | **Idea source only**, not installable (1.5-era, runtime Harmony/reflection, AOT/no-JIT). Shared static indices and fixed-pin buffer uploads are already implemented in `monogame-compat` (`fps-hotpaths.md`, `fps-hotpaths-phase2.md`). Stable-sort skip only helps additive weather/gradient batches; snow grouping has no equivalent big particle source in our profile. |
| **Clear Glasses** (Nexus 21090) | HD filter/upscaler. Its main pathfinding optimization was merged into Stardew 1.6; author notes it no longer helps performance as much. Recent work is visual/load-time. **[ext]** | No current FPS lever. Do not chase pathfinding mods: 1.6 already has the optimization. |
| **UltraSmooth** (Nexus 50971) | Broad closed-source performance/QoL mod. Changelog claims: viewport/frustum culling of off-screen crops, wild grass, trees, farm buildings, animals and ready-item bubbles; off-screen active machines paced to 7.5–15 TPS via spatial hash; cached NPC routes; critter/particle optimizations; reflection lookup caching; zero-allocation overlay delegates; a "Precision 60 FPS" mode using `IsFixedTimeStep = false` + VSync + 60 TPS simulation pacing to avoid catch-up/30 FPS drops; hitch breakdown by Update/Draw/Present/GC. **[ext]/[claim]** | Useful **diagnostic hints**, not semantics-preserving: time-slicing off-screen machines/NPCs changes when things finish; variable timestep changes `GameTime` semantics. Worth profiling: (a) 06:00–06:10 NPC wake-up/pathfinding spike, (b) off-screen terrain/building draw culling, (c) whether fixed-timestep catch-up contributes to our 33 ms frames. |
| **Stardropium** (Nexus 52803) | Performance tweaks/bug fixes: SMAPI reflection fast path (cache method handles/delegates for repeated mod calls), TMX tile-property load cleanup, "low-latency GC" (Windows-oriented), SMAPI allocation reduction, integrations with popular mods. **[ext]/[claim]** | SMAPI reflection caching and mod-side garbage reduction are sound but only matter if the 28-mod pack's calls show up in a profile; our own notes say SMAPI render hooks are cheap without render-event listeners. TMX load is a load-time cost. "GC tweak" is not portable to Mono SGen. |
| **No More Lag** (Nexus 28950) | Asset preloading, cache trimming, smart memory-pressure cleanup. 1.0.2 explicitly **moved texture loading to the main thread** after `InvalidOperationException` in Content Patcher and added a semaphore. **[ext]** | Load/transition stutter mitigation, which overlaps our XNB prefetch. Its fix confirms the rule: **never create/load `Texture2D`/graphics resources on a worker thread**; preload bytes/caches on workers, upload on the main thread. Its global cleanup heuristics/GC nudges are not for us. |
| **Location Preload** (Nexus 40517 / CurseForge) | Loads nearby map exits ahead of time to smooth door/map transitions. **[ext]/[claim]** | Load/transition hitches only. Compatible in spirit with existing XNB prefetch; not a steady 50→60 FPS fix. |
| **Performance Bundle** (Nexus 56201) | Performance/profiling bundle; notes that only SMAPI event handlers are timed and time in Harmony patches inside game code is not shown. **[ext]** | Its caveat is important for our 28 mods: a Harmony patch can be expensive without appearing in SMAPI's event metrics. Our `fps-profile`/`mg-profile` instrumentation is the right tool; per-mod A/B tests are still needed. |
| **Official console/mobile patches** | 1.6.9, 1.6.13.1 and console 1.6.15.1 shipped "performance optimizations"; console history also lists improvements for light-source-heavy locations and animal-heavy farms; mobile 1.6 needed multiple patches for memory/perf on 2 GB devices. **[ext]** | The official port proves 60 FPS is achievable on the same hardware, likely via optimized single-thread code and content-specific fixes (lights, animals). Our target is PC 1.6.15.24356, so console 1.6.15.1-specific changes are likely not in our assembly. Treat lights/animals/objects as known official hot spots. |
| **GPU frame capture of Stardew** (2018) | Render pattern: background/floor draw, depth-sorted objects, full-screen weather; most of the static scene does not change frame to frame; suggests caching/rewriting static scene geometry when the camera is still; notes large textures slightly above power-of-two waste memory. **[ext]** | Supports the **static tile-layer geometry cache** idea. Note that in our stack the win is mainly CPU draw submission, not GPU fill: GPU is at 25–28 % and `tile` is 0.6 ms. |

### 1.2 Patterns worth copying (and what they are worth here)

- **Cache/precompute per-tile data and batch identical work.** SpriteMaster's weather path groups debris by source rect and uses one multi-draw; our xTile loop already got a one-entry TileSheet→Texture cache (`xtile-draw-cache`) and still calls `SpriteBatch.Draw` per tile. Bigger win: precompute tile source rects and, for static layers, cache vertices/draw commands until camera/map/animation state changes. Effort S–M / risk L–M; **main repo** (xTile/GamePatcher + compat).
- **Don't sort when it cannot matter.** SpriteMaster skips sorting additive batches (unless `Texture`). Only consider this for weather/additive overlays, and only after `mg-profile` shows sort cost; do **not** switch `FrontToBack` to a stable sort blindly, because tie order is observable and MonoGame documents its sort as unstable. Effort S / risk M; **main repo** (MonoGame compat).
- **Off-screen culling.** UltraSmooth's viewport culling claim aligns with our `GameLocation.draw`/`drawAboveFrontLayer` grid walks, but those already test only viewport cells. The potential win is in loops over full collections (`largeTerrainFeatures`, buildings, temporary sprites, debris, animals), which our profile shows are small (`loc.draw` 1.1 incl. `obj.draw` 0.7). A compact "active/visible list" only wins if it is cheaper than the existing bounds checks. Effort M / risk M; **main repo** (GamePatcher).
- **Reflection/delegate caching.** Stardropium's SMAPI fast path is the right pattern for mod-heavy profiles, but only if a profile attributes time to reflection. [local] SMAPI render hooks are not a meaningful cost in our current pack. Effort S / risk L; mod/load-time side, **not universal runtime fork**.
- **Preload before the frame needs it.** XNB prefetch and Location Preload help transitions; they do not change steady-state frame cost. Already done (XNB prefetch); **main repo**.
- **Instrument the gaps, not only Update/Draw.** UltraSmooth's `Update` / `Draw` / `Present+External` / `GC` breakdown is the right shape for our 33–43 ms frames. Effort S / risk L; **main repo** (GamePatcher + mgruntime).

### 1.3 Patterns not to copy

- **Time-slicing simulation** (machines at 7.5–15 TPS, animations/simulation at reduced cadence): changes completion timestamps and is observable by players/mods/saves. Use only if the rule is "provably no-op", never "probably looks the same".
- **Global `GC.Collect` / heap-walk metrics in frame code**: [local] `GC.GetTotalMemory(false)` alone cost 60–75 ms per call in world; avoid any heap walk on the frame path.
- **Texture/graphics resource creation on workers** (No More Lag had to undo it): keep all `GraphicsDevice`, `SpriteBatch`, `ContentManager` and `Texture2D` work on the main thread.
- **Unbounded texture caches without invalidation**: SpriteMaster's own notes say high-memory texture cache needed SMAPI invalidation hooks; avoid.

---

## 2. Direction 2 — Parallelizing a single-threaded XNA/MonoGame loop

### 2.1 The machine we can use [local]

- App sees **3 cores (0–2)**, mask `0x7`; core 3 is the system core.
- Main thread: priority `0x2C`; libnx pthreads default to `0x3B` and process mask `0x7`.
- **Only priority `0x3B` is time-sliced.** Main at `0x2C` never yields while busy; a `0x3B` helper left on core 0 would starve. Helpers **must** pin to cores **1 and 2** (`svcSetThreadCoreMask` by the thread itself).
- Audio (SDL mixer `0x2A`, FAudio FACT `0x2B`) lives on core 2 and preempts briefly every ~21 ms. Core 1 is the clean worker core; core 2 is the second worker with short audio preemption.
- Main was just widened to `0x7`; keep that (lets it migrate if core 0 is disturbed). Do not pin the main thread back to core 0.
- `MONO_GC_PARAMS=nursery-size=16m,minor=simple-par` already creates 3 SGen worker threads (`0x3B`, mask `0x7`, asleep except during parallel minor GC).

**Hard limit:** two persistent busy helpers, pinned one to core 1 and one to core 2. The main thread is the third execution slot and should participate in every fork-join partition. No work stealing, no per-frame `Task.Run`, no ThreadPool growth.

### 2.2 Prior art and what transfers

| Source | What they did | What transfers to Stardew | What does not |
|---|---|---|---|
| **Naughty Dog, GDC 2015** (Gyrling, *Parallelizing the Naughty Dog Engine Using Fibers*) | 6 worker threads locked to cores; jobs on fibers; atomic counters; ~800–1000 jobs/frame; everything is a job including game-object updates and command-buffer generation; `FrameParams` per-frame data block per in-flight frame, with each stage taking unique ownership; "a frame is data, not a length of time". **[ext]** | Persistent pinned workers; a single fork-join per phase; per-worker buffers; keep I/O/system calls off workers; think in data ownership, not threads. | Fibers/stackful waiting are not available in C#/Horizon without a custom scheduler; jobifying arbitrary mutating object graphs requires engine-wide dependency knowledge Stardew does not have. |
| **Cyberpunk 2077 job system, GDC 2024** (Block) | "Game frame as a job graph": 180+ update systems registered into tick groups; dependencies drive scheduling. **[ext]** | Use explicit ordered phases (e.g. prepare → parallel compute → ordered apply) rather than ad-hoc tasks; make one phase's dependency boundary explicit. | Scale/engine architecture is far beyond an IL patch on 1.6.15. |
| **Unity DOTS job system** | Scheduler derives dependencies from declared read/write component access; parallel jobs cannot make structural changes; **Entity Command Buffers** record changes and play them back later; deterministic playback by sorting commands by a stable sort key (`ChunkIndexInQuery`); every sync point completes all running jobs. **[ext]** | (1) Declare read-only vs write sets explicitly; (2) workers write **commands to worker-local buffers**, main applies them in sorted key order at a defined point; (3) avoid extra sync points; (4) command order must not depend on which worker finished first. | In Stardew the "component data" is reference-heavy game objects with virtual methods and mod hooks; we cannot get automatic dependency analysis. |
| **Unreal Engine task guidance** | Game thread owns UObjects/game state; worker copies inputs, computes, hops back to game thread to apply; `ParallelFor` only for fixed independent iterations; shared writes need synchronization. **[ext]** | "Compute off, apply on main"; copy small POD inputs; never apply results straight from a worker. | Unreal's task graph/runtime is absent; we build the small two-worker fork-join ourselves. |
| **Factorio, FFF #215 and #415** | Parallelizing train/belt/electric updates was **slower** because independent objects shared cache lines and constantly invalidated each other; read-only sprite-order preparation scaled well. Later, a deterministic multithreading bug depended on the machine's CPU-core count and went unnoticed for ~7 years. **[ext]** | Don't partition mutating tiny objects without allocator/cache ownership; read-only phases first; test determinism with 1 vs 2 workers; be paranoid about schedule-dependent results. | Their chunked SIMD/data-oriented simulation is a multi-year rewrite, not an IL patch. |
| **Game Programming Patterns** (Double Buffer, Command) | Current/next buffers make "all actors update simultaneously" order-independent; command queue decouples producer/consumer; a "frame" can be represented as command data. **[ext]** | Deferred visual commands are a good fit; double-buffering **visual state** (particle positions, render commands) is plausible. | Double-buffering all world state per entity would rewrite Stardew's semantics and break mods that inspect fields mid-tick. |

### 2.3 Memory model, GC and threading rules for C# on Mono/Horizon

1. **Handoff with `Volatile`/`Interlocked`, never plain flags.** Aligned reads/writes up to pointer size are atomic but have no ordering guarantee; ARM64 is weakly ordered. Publish job inputs with a release write (`Volatile.Write` / `Interlocked`), acquire on the worker (`Volatile.Read`), and complete with `Interlocked` decrement/CAS or per-worker completion slots. Do not rely on x86 TSO or on subtle object-publication guarantees. [Mono atomics/memory model; .NET memory model]
2. **Cache-line isolation.** A57 L1D/L2 lines are 64 bytes. Put each worker's job slot, counters and result-length in separate 64-byte-aligned/padded structs. Avoid shared array-element counters or shared `List<T>.Add` on workers. A shared atomic counter on Cortex-A57 is an LL/SC loop and distorts all cores; [ext] one Switch port measured ~83k atomic counter increments/frame costing 1.1 ms, and most of those counters turned out to be single-threaded. Use plain per-worker counters and sum them once after join.
3. **No managed allocations on workers in the frame path.** SGen allocates from per-thread TLABs quickly, but every allocation adds GC pressure, write barriers, root scanning and eventual STW minor work. Use preallocated `struct[]`, `Span<T>`/arrays, and zero closures; never LINQ/lambdas/boxing on workers. A full parallel GC stops all managed threads anyway.
4. **Use dedicated persistent `Thread`s, not `ThreadPool`/`Task`.** ThreadPool hill-climbing can inject threads late and does not pin; per-frame `Task.Run`/`Parallel.For` adds allocations and unpredictable scheduling. Create two workers once, pin them via the existing `stmapi_thread_pin(1/2)` P/Invoke, reuse them. Capture worker exceptions and rethrow on main with `ExceptionDispatchInfo` (same pattern as `SaveJsonParallel`).
5. **Waiting policy.** Main (priority `0x2C`, core 0) may spin briefly for a job expected in tens of microseconds; workers (pinned 1/2, `0x3B`) should spin briefly, then block on a `ManualResetEventSlim`/`Monitor`/event, not burn a core for a whole frame. Any spin must use `Volatile.Read` and a bounded iteration/time budget; log timeout instead of hanging.
6. **Never touch on workers:** `GraphicsDevice`, `SpriteBatch`, `Texture2D`/`RenderTarget2D`, `ContentManager`, SMAPI hooks/events, `Game1.random`, shared `Dictionary`/`NetDictionary`/`NetCollection` not explicitly partitioned, anything calling `Game1` static state. Mods assume main-thread callbacks.
7. **AOT/runtime constraints.** Helper types added to `Stardew Valley.dll` by GamePatcher are AOT-compiled with it. Avoid reflection, `Expression.Compile`, dynamic code, or BCL APIs absent from the trimmed CoreLib. (Example from local work: `GC.GetTotalAllocatedBytes(false)` exists; `GC.GetAllocatedBytesForCurrentThread` does not.)
8. **Don't hold locks across joins.** Lock-free per-worker slots + one completion barrier are simpler and safer than `Monitor` around shared state; a worker taking a game lock (e.g. `objects.Lock()`) while main waits for the worker can deadlock.

### 2.4 Parallelization ideas evaluated against our hotspots

| Idea | Source / precedent | Where it could apply in Stardew | Why it could help (or not) | Effort / risk | Owner | Verdict |
|---|---|---|---|---|---|---|
| **P1. Persistent 2-worker fork-join pool** (cores 1–2) with per-worker cache-line-padded slots, main participating, ordered completion | Naughty Dog workers; local `SaveJsonParallel` | Any read-only compute phase ≥ ~0.5–1 ms | Enables all other parallel ideas; sync cost ~20–100 µs if spin-then-block is done right. Zero direct gain by itself. | M / M | Main repo (native pin helper already exists; C# helper type) | Build only when a concrete target phase is chosen; not justified by current profile alone. |
| **P2. Read-only snapshot + parallel compute + ordered main-thread apply** | Unreal "compute off, apply on"; Unity jobs | (a) Build visible/off-screen culling lists for large terrain/building/object loops; (b) generate render command structs for tile layers; (c) pure visual particle/weather update | Current `tile` is 0.6 ms and `loc.draw` 1.1 ms; even a perfect 2-worker split saves <0.5 ms before sync. Ceiling is low **now**. Re-evaluate if draw approaches 10 ms or after static-cache changes. | M–H / M–H | Main repo (GamePatcher helper + xTile/MonoGame hook) | Park; run only as a measured pilot after present/gap and single-thread work. |
| **P3. Per-worker deferred command buffers + deterministic merge by sort key** | Unity Entity Command Buffer parallel writer + sorted playback | Visual-only actions discovered during a parallel read phase: spawn temporary sprites/particles or other purely visual cues, animation requests | Decouples compute from mutation; key = tile/entity index or monotonically reserved command sequence. Structural changes to `objects`/`terrainFeatures`/characters must stay on main. | M–H / H | Main repo (helper type); not runtime fork | Plausible for visual systems only; requires a proven non-trivial section. |
| **P4. Spatial row/column partition of xTile / terrain draw-command generation** | Factorio read-only prepare phase; Unity `ChunkIndexInQuery` keying | Split screen tile rows or grid rows into contiguous bands, one per worker; each writes SoA command structs into its own buffer; merge bands in row-major order on main | Preserves vanilla draw order. Workers must not call `SpriteBatch.Draw`; they only fill arrays. False sharing avoided by separate buffers. Biggest cost is replacing per-tile `SpriteBatch` calls with a command path. | H / H | Main repo (xTile/GamePatcher + compat) | Deep option only; current tile cost 0.6 ms → max ~0.4 ms saving. |
| **P5. Parallel update of locations (`updateEvenIfFarmerIsntHere`)** | Tempting because ~80 locations × 1.4 ms total | `loc.upd2` 1.4 ms | Not safe: event polls, `netAudio`, characters/animals/buildings, `Game1.random`, static caches, SMAPI events; different locations can trigger global events. Order and global state change. | H / H | — | Reject. |
| **P6. Parallel update of objects / terrain features / NPCs** | Factorio warning; Unreal rule | `loc.upd` 2.6, `obj.upd` 1.6, `tf.upd` part of update | Objects/terrain features mutate shared tiles, RNG, net fields and call mods; they are reference-heavy, not partitioned by ownership. False sharing and order-dependent gameplay are likely. | H / H | — | Reject unless data ownership is redesigned (not an IL patch). |
| **P7. Double-buffered per-entity `current`/`next` state** | Game Programming Patterns Double Buffer | Making actor updates order-independent | Semantically invasive: every reader/writer and mod must know which buffer is current; changes same-tick interactions. Stardew is not built around it. | H / H | — | Reject; only useful as a design principle for **new** visual-only systems. |
| **P8. Parallel command-buffer recording in Vulkan/mgruntime** | Vulkan allows multi-thread recording; NVIDIA dos/don'ts | Building the native command buffer for a frame | mgruntime uses one queue, one logical command stream, and a single-threaded device; draw CPU cost is small (GPU 25–28 %). Multi-thread recording needs separate pools/secondary buffers and a redesign, for no proven gain. | H / H | Runtime fork / mgruntime | Reject for now; revisit only if `mg-profile` shows native recording dominating. |
| **P9. Parallel sort / merge sort of `FrontToBack` batches** | — | `SpriteBatch.DrawBatch` `Array.Sort` | Sort is over a few hundred items; parallel sort overhead exceeds win and would change equal-depth tie order if the algorithm changes. | M / M | Compat | Reject. |
| **P10. Off-main-thread asset/IO work** | Existing XNB prefetch, parallel JSON decode | Load phases, not gameplay | Already implemented and proven safe; the only parallel work that clearly pays in our project. Keep it off the frame path. | done / low | Main repo | Keep; do not extend to `Texture2D` creation without main-thread upload. |

**Bottom line for direction 2:** the current Update+Draw total is ~10.9 ms. With two helpers, the theoretical best for an 80 %-parallelizable ideal phase is ~1/3 of that phase plus sync; in practice Stardew's mutating update graph is mostly non-parallelizable without a redesign. A realistic read-only visual pilot targets ≤0.5–1 ms, while the unexplained frame gap is ~9 ms. **Parallelization is not the next lever.**

---

## 3. Direction 3 — Present/vsync/GPU stalls and NVK/Mesa on Switch

### 3.1 Platform facts that constrain the design

| Fact | Evidence | Consequence |
|---|---|---|
| Switch WSI offers **only `FIFO` and `IMMEDIATE`**; `MAILBOX`/`FIFO_RELAXED` are not offered (and fall back to FIFO on this stack). | mesa-switch docs (`switch-opengl.rst`); nfsmw `platform-notes.md` **[ext]** | No mailbox low-latency option. IMMEDIATE uses swap interval 0 with ≥3 NWindow buffers; FIFO queues. |
| Swapchain has **3 images**, one Vulkan queue, **one image acquired at a time**. | nfsmw `platform-notes.md`; [local] `monogame-vulkan.md` | Cannot add queues/frames to parallelize present; queue depth is not a free latency win. |
| System compositor runs at **60 Hz**; output changes only on 16.67 ms steps. nfsmw reports IMMEDIATE does not tear (it only unblocks the app) because the compositor still composes at 60 Hz. | nfsmw `platform-notes.md`, `measuring.md` **[ext]** | A 33.3 ms frame is a missed vblank, not a slower render. More swapchain images do not change cadence. Verify visual behavior on our WSI before shipping IMMEDIATE. |
| `vkAcquireNextImageKHR`/`vkQueuePresentKHR` are not guaranteed to block to meter frames; present modes only define queue behavior. | Vulkan WSI spec **[ext]** | Measure actual wait sites (`vkWaitForFences`, acquire, present, WSI dequeue) instead of assuming vsync blocks at Present. |
| NVK/Horizon CPU costs: each fence check/wait is an ioctl; each `vkQueueSubmit` is an IPC call; WSI adds an empty submission per present; pipeline creation can cost ~59 ms uncached (nfsmw, 26.2.1); dedicated GPU allocation can cost ~1.9 ms. | nfsmw `platform-notes.md`, `native-renderer.md` **[ext]** | Keep one submit per frame, avoid mid-frame readbacks/uploads, cache/prewarm pipelines, suballocate textures. |
| Pipeline creation in MonoGame: NAK compiles SPIR-V→SM50 at `vkCreateGraphicsPipelines`; in-memory `VkPipelineCache` only; [ext] ~7 ms per pipeline in turbo's benchmark, up to ~59 ms in nfsmw without cache. | [local] `monogame-vulkan.md`; turbo README; nfsmw **[ext]** | A single new pipeline during play can produce a 33–43 ms frame. Cache on disk and prewarm. |
| Mesa shader cache on SD (`sdmc:/.mesa`) duplicates an application `VkPipelineCache` and runs disk threads; nfsmw disables it with `MESA_SHADER_CACHE_DISABLE`. | nfsmw `platform-notes.md` **[ext]** | Use one pipeline cache source of truth; avoid SD churn. |
| `MESA_VK_ENABLE_SUBMIT_THREAD` is version/build-dependent: nfsmw's Mesa 26.2.1 says "no effect"; [local] analysis of turbo Mesa 26.2.3 found the env hook and submit-thread path in `libvulkan.a`. | nfsmw `platform-notes.md`; [local] `multicore-parallelism.md` | Test only on the actual linked archive; do not enable by default. |
| turbo-switch-vulkan v2/v10 claims large CPU-side gains on Switch: fence polling, submit, draw/state churn, descriptor updates, texture uploads; default-on `NVK_SWITCH_FAST_*` toggles for A/B isolation. | turbo-switch-vulkan README **[claim]** | Worth an A/B against our current driver archive; verify output on hardware and keep known-good archive. |

### 3.2 Why 33–43 ms frames happen while Update/Draw max only 6–7 ms

Average 19.9 ms with 10.9 ms of game work means a large fraction of frames miss one vblank boundary. Ranked hypotheses and the cheapest discriminating test:

| # | Hypothesis | Why plausible | Discriminating test |
|---:|---|---|---|
| 1 | **Pipeline creation during gameplay** (new blend/effect/render-target state on first use) | 7–59 ms isolated CPU hitch; Update/Draw slots stay small if `vkCreateGraphicsPipelines` runs inside `EndDraw`/Present or outside profiled slots | `mg-profile` with `pipeCreate` per frame, or add a max-per-frame `pipeCreate`/`pipeMs`; check frames >25 ms. Then disk pipeline cache + prewarm. |
| 2 | **MonoGame fixed-timestep catch-up / double pacing** (fixed timestep + vsync sleep) | MonoGame fixed timestep is documented to run extra Updates or skip Draws when late; UltraSmooth claims 60 Hz VSync + fixed timestep causes 30 FPS catch-up drops | Count Updates per Draw / `IsRunningSlowly`-equivalent; measure gap between `EndDraw` and next `Update`; diagnostic build with `IsFixedTimeStep=false` + explicit 60 TPS pacer and compare vblank misses. Do not ship variable timestep without checking simulation timestamps. |
| 3 | **GC stop-the-world pause** (minor Gen0, major Gen1/2, or parallel-minor startup/root scanning) | World allocates ~0.3–0.6 MB in periodic update bursts; `g0` roughly every 8 s with 16 MB nursery; a 10–20 ms STW lands outside Update/Draw timers | Log gap max per frame together with `gc` deltas; A/B `nursery-size=32m`, `mode=pause:12`, `no-lazy-sweep`; check whether slow frames correlate with `g0`/`g1` increments or allocation bursts. |
| 4 | **Present/acquire/fence/WSI wait or compositor backpressure** | FIFO can block on acquire or present; WSI adds an empty submit; frame queue may be 2+ deep; `mg-profile` averages hide maxima | `MGRUNTIME_PROFILE=1` with per-frame maximum of `wait`, `acquire`, `submit`, `present`, plus `NVK_SWITCH_PERF_LOG=1`. A/B IMMEDIATE + software pacer, and `MESA_VK_ENABLE_SUBMIT_THREAD=1` (if present in the archive). |
| 5 | **Thread scheduling / preemption on main** | Before `ce76313` main was pinned to core 0 (`0x1`); system/IPC/audio activity may still steal core 0; main migrated after widening | Log `sched_getcpu` at Update/Draw boundaries on slow frames; compare before/after `0x7` logs; check other app threads (SDL, FAudio, Mono worker, GC, NVK) using core 0; keep helpers off core 0. |
| 6 | **Hidden main-thread work outside timed sections** | Logging/Print line, SDL event pump, SMAPI hook, fixed-step sleep, texture uploads, save/clock bookkeeping, mod background tasks | Extend `fps-profile` with gap timestamps: `loop_before_update`, `update`, `draw`, `present`, `gap_to_next_update`; once-per-second Print must be asynchronous or excluded. |
| 7 | **GPU/driver slow on specific frames** (shader/cache misses, uploads, texture creation) | Uploads are normally load-time; mods/UI may create textures/surfaces lazily; GPU is otherwise 25–28 % | `texUp`/`texBytes` per frame, `pipeCreate`, GPU timestamp queries; log texture creation on main during play. |

**First concrete action:** one diagnostic build that records, per frame, `{update_ms, draw_ms, gap_ms, present_ms, acquire_wait_ms, fence_wait_ms, pipe_create_count, pipe_ms, gc0/1/2_delta, alloc_bytes}` and prints the **worst gap** with its slot values each second, not only averages. This directly answers whether the 33–43 ms frames are pipeline/GC/present/timestep/scheduling.

### 3.3 Present, pacing and GPU-side ideas

| Idea | Source | Why it could help our hotspots | Effort / risk | Owner |
|---|---|---|---|---|
| **3.1 Per-frame gap + native max timers** | [local] `mg-profile`; UltraSmooth breakdown **[ext]** | Attributes the ~9 ms gap and 33–43 ms frames; prevents optimizing the wrong half. | S / L (diagnostic only) | Main repo (GamePatcher + mgruntime) |
| **3.2 Present/pacing A/B matrix**: baseline FIFO+fixed timestep; FIFO+variable timestep + 60 TPS pacer (diagnostic); IMMEDIATE (swap interval 0) + 60 Hz software pacer; optionally limit in-flight frames | Vulkan present-mode semantics; nfsmw `measuring.md`; UltraSmooth changelog **[ext]** | If FIFO queue/phase or fixed-step catch-up causes 2-vblank misses, a correct pacing mode can recover most of the gap. Every frame shown must land one vblank; average FPS alone hides this. | S–M / M (simulation risk if timestep changes; verify no tearing/latency regression) | Main repo (`mgruntime` present mode/pacing, game launch config) |
| **3.3 Persist `VkPipelineCache` to SD + prewarm pipelines at load/title** | nfsmw `native-renderer.md` (113/113 pipelines ready in 0.3 s); [local] `monogame-vulkan.md` **[ext]** | Eliminates first-use 7–59 ms `vkCreateGraphicsPipelines` hitches, a direct candidate for 33–43 ms frames. | M / L | mgruntime / main repo |
| **3.4 Disable duplicate Mesa disk shader cache** (`MESA_SHADER_CACHE_DISABLE=1`) once 3.3 is in place; ensure compiler revision key invalidates cache | nfsmw `platform-notes.md`, `1.0/mesa.md` **[ext]** | Removes SD writes/disk-cache threads and duplicate cache work; make pipeline cache valid only for matching NAK revision/driver build. | S / L | mgruntime config / vendored driver |
| **3.5 One submit per frame; no mid-frame readbacks; batch uploads outside play** | nfsmw `platform-notes.md`; NVIDIA dos/don'ts **[ext]** | NVK submit is IPC; WSI adds an empty present submit. Mid-frame `GetData`/`SetData`/staging submits create waits and hitches. | M / M | mgruntime / game content paths |
| **3.6 Verify/augment NVK driver archive** (turbo-switch-vulkan current or equivalent Mesa 26.3.1 with backported fast fence/submit/descriptor paths) | turbo-switch-vulkan README; mesa-switch **[claim/ext]** | Fast fence polling/submit/draw can cut native CPU per frame and hitch duration; no game logic change. | S–M / M (experimental driver; validate rendering and stability) | Main repo / vendored driver |
| **3.7 Static tile-layer geometry cache / fewer xTile draws** | GPU frame-capture analysis; SpriteMaster multi-draw **[ext]** | `tile` is 0.6 ms, but xTile also accounts for part of `world` remainder; caching static Back layer quads removes per-tile dictionary/`SpriteBatch.Draw` work and texture switches. | M–H / M | Main repo (xTile/GamePatcher + compat) |
| **3.8 Lighting target and batch topology**: `RenderTargetUsage.DiscardContents` for the lightmap (it is cleared every frame), fewer `Begin/End` pairs and render-target switches where order-equivalent | [local] `fps-hotpaths-phase2.md`; MonoGame docs **[ext]** | Each RT switch/render pass causes pipeline/descriptor rebinds on NVK; low direct ms, low risk. `PreserveContents` is only needed if content survives a rebind. | S / L | GamePatcher/xTile or compat |
| **3.9 Sprite atlas for mod textures / texture-switch reduction** | MonoGame texture optimization docs; MonoGame forum **[ext]** | Reduces SpriteBatch flushes and descriptor work when many mod sprites/textures are visible. Load-time atlas build; must preserve source-rect semantics. | M–H / M | Content pipeline / game patcher (not runtime fork) |
| **3.10 `NVK_SWITCH_PERF_LOG=1`, `NVK_SWITCH_FAST_*=0` isolation, `NVK_SWITCH_MAPPED_COMPLETION=0` diagnostic** | mesa-switch docs; turbo README **[ext]** | Separates driver cost from game cost, validates driver patches; do not ship diagnostic knobs by default. | S / L | main repo config / diagnostics |
| **3.11 Not applicable to this 2D case**: ZCULL (no depth), FP16 shaders (NAK can't emit for SM50), variable-rate shading, mailbox | nfsmw `1.0/mesa.md`, `platform-notes.md` **[ext]** | Avoid spending time on 3D/driver features with no effect on SpriteBatch 2D. | — | — |

### 3.4 Notes on frame pacing measurement

- Report **p50/p95/p99, share of frames >20 ms and >33.3 ms, and cadence changes**, not only average FPS. On a 60 Hz compositor, 33.3/50.0/66.7 ms are the visible steps.
- Use **A/B alternation inside one session** with a runtime toggle and a "no-op" control where feasible; PC/emulator numbers and overclocked clocks mislead (nfsmw `measuring.md`).
- More swapchain images do not reduce vblank quantization; they only shift phase/latency. Do not add queue depth expecting free FPS.
- If IMMEDIATE is tried, the software pacer must leave margin before the vblank (a late frame misses the whole next vblank). Measure both missed-vblank rate and input-to-display latency.

---

## 4. Direction 4 — Mono AOT / LLVM / runtime-level generic optimizations

### 4.1 AOT / LLVM

| Idea | Source | Why it could help our hotspots | Effort / risk | Owner |
|---|---|---|---|---|
| **4.1 LLVM `llc` target tuning**: add `llvmllc=-mcpu=cortex-a57` (current pipeline uses `-march=aarch64` only) | [local] `mono-llvm-aot.md`; LLVM `llc` docs **[ext]** | Cortex-A57 scheduling/cost model can improve integer/float loops in game logic (Update 5.7 ms). No new ISA assumptions beyond the actual Switch CPU. | S / L build experiment; A/B code size + frame time | Universal runtime fork / build pipeline (`stage_aot`) |
| **4.2 LLVM optimization level**: `llvmllc=-O3` (LLVM AOT pipeline currently `opt default<O2>` + `llc -O2`) | [local] `mono-llvm-aot.md`; LLVM OptimizationLevel docs **[ext]** | O3 may speed hot managed loops at the cost of code size/I-cache pressure; A57 has 48 KB I-cache. Measure per module. `llvmopts` is prepended to built-in `-passes`, so don't blindly add conflicting `-passes`. | S / M (CALL26/NRO headroom, instruction cache) | Universal fork / build pipeline |
| **4.3 `MONO_INLINELIMIT` 30 → 60** (A/B only) | [local] `mono-llvm-aot.md`; terrabuilder data: +~4 % code, NRO +5 MB **[ext]** | More inlining across small properties/accessors in game/MonoGame hot paths; risk: code bloat and I-cache misses on A57, LLVM inliner rejects methods with `throw`. | S / M | Universal fork / build pipeline |
| **4.4 Release native runtime build** (rel-3 runtime is Debug `-O2` + checked build; terrabuilder uses Release `-O3 -DNDEBUG`) | [local] `mono-llvm-aot.md`; terrabuilder recipe **[ext]** | Native runtime code handles GC helpers, reflection metadata, string/array icalls, thread helpers; a Debug/checked runtime can add overhead outside AOT-compiled code. No game-specific change. | M / M (broad runtime surface; full smoke/boot tests) | Universal runtime fork |
| **4.5 Keep full static LLVM AOT + dedup; check every module is actually LLVM** | [local] `mono-llvm-aot.md`, `aot-size-budget.md` | LLVM already shrinks `.text` ~15–23 % and terrabuilder's tModLoader saw a meaningful median FPS gain vs non-LLVM. Any large managed module still on the non-LLVM backend is leaving gains on the table. | S check / L | Build pipeline |
| **4.6 Not practical here**: whole-program LTO across AOT modules, PGO/function ordering in Mono AOT, `--aot=llvmonly` | [local] `mono-llvm-aot.md`; Mono docs **[ext]** | Per-module bitcode is consumed immediately; no hot-function layout control like nfsmw's C++ PGO. LLVM-only mode needs clang/gsharedvt/runtime support and is experimental; our `full,static` + LLVM-where-possible path already works. | — | — |

**On `-O=all`:** Mono's general docs recommend `-O=all` for AOT, but the rel-3 cross `mono-aot-cross` does not accept `--optimize`/`-O` (only `--aot`), and the current LLVM build recipe consumes LLVM's own `default<O2>` pipeline. So the actionable codegen knobs are `llvmllc`, `MONO_INLINELIMIT`, module selection and a Release native runtime, not `-O=all`. [local `aot-size-budget.md`]

**Expected magnitude [est]:** target tuning + Release runtime + flag changes are low-single-digit % on the 10.9 ms game CPU (≈0.1–0.6 ms), not a fix for 9 ms of present/GC gap. They are cheap universal experiments and belong in the runtime fork, not in game-specific patching.

### 4.2 SGen GC parameters safe for ~1.5–1.7 GB heaps

Current: `MONO_GC_PARAMS=nursery-size=16m,minor=simple-par` (4× fewer minor GCs, 3 SGen worker threads, major allowance floor 64 MB; +12 MB reservation; setup/verification in `gc-tuning.md`).

| Candidate (one per run) | Expected effect | Risk / notes |
|---|---|---|
| `nursery-size=32m,minor=simple-par` | Half the Gen0 frequency again; allowance floor 128 MB; +16 MB more nursery (total +28 MB) | Safe against 1.5–1.7 GB split; minor pause scan time grows. |
| `remset-copy-clear-par` | Parallelizes card-table copy/clear during minor GC when `minor=simple-par` | [ext] only valid with `simple-par`; intended for large heaps/remset-heavy workloads. Low risk. |
| `...,no-lazy-sweep` | Sweeps major blocks during GC instead of lazily on allocation; removes allocation-time sweep hitches | More memory/time in GC; local docs estimated +12–28 MB; only if GC-correlated hitches remain. |
| `mode=pause:12` / `mode=pause:16` | Dynamic nursery + `simple-par` + concurrent major + pause target; adapts to workload | Cannot combine with `nursery-size=`/`minor=` (mode wins/conflict warning); dynamic nursery up to 32 MB; test load and play phases. |
| `...,major=marksweep-conc-par` | Parallel concurrent major marking on up to 3 workers | Medium risk: marking threads compete with the game on only 3 cores; try only if `g1`/major pauses still land on slow frames. |
| `soft-heap-limit=` / `max-heap-size=` | Guardrails against unbounded growth | No FPS gain by itself; avoid OOM only. |
| `MONO_GC_DEBUG=print-allowance` | Diagnostic, prints allowance/trigger once per major | stderr writes are unbuffered/logged; diagnostic only. |

Rules:
- Verify `stardewmapi-nx: env MONO_GC_PARAMS=...` appears before `mono_jit_init` and no SGen `Warning: In environment variable` line (`gc-tuning.md`).
- `GC.GetTotalMemory(false)` walks the major heap under `LOCK_GC` and cost 45–75 ms per call in world; never put it on the frame path (`allocDelta` using `GC.GetTotalAllocatedBytes(false)` is the cheap metric, but it only updates at GCs).
- Don't call `GC.Collect()` from game/mod code; use `[mono] env` config only.
- Worker threads share SGen: parallel minor stops them too; extra threads add root scanning at every stop-the-world. Keep two persistent workers max; never create per-frame threads.
- Heap budget: +16–32 MB is negligible against ~1.3 GB headroom; the risk is pause/contention, not OOM.

### 4.3 ThreadPool and runtime knobs

- Mono's default ThreadPool minimum is `mono_cpu_count() × MONO_THREADS_PER_CPU` (3 threads on Switch); it hill-climbs and injects threads on demand. Not suitable for a per-frame job system, and blocking `Task` waits can starve it. Use dedicated pinned helpers (`stmapi_thread_pin`, `SaveJsonParallel` precedent).
- `MESA_VK_ENABLE_SUBMIT_THREAD=1` and GC knobs are settable via `[mono] env = KEY=VALUE;...` (no space before `;`, values may contain commas). It is applied before `mono_jit_init`/Vulkan init.
- Any new managed helper must remain AOT-safe and trimmed-BCL-safe (no dynamic code, no new assembly/BCL type refs unless present). Existing `SaveJsonParallel` warmup pattern (`WarmupForParallel`) is required before parallel parsing because static constructors (`SaveSerializer.GetSerializer`) race otherwise.

---

## 5. Direction 5 — Determinism/order preservation and what fits GamePatcher IL passes

### 5.1 Constraints specific to Stardew 1.6.15 + SMAPI + this port

- **Order is observable.** `Game1.random`, event queues, NetFields, dictionary/list enumeration order and SMAPI hooks all assume vanilla call order. A change that is "mathematically equivalent" but reorders side effects can change gameplay, saves or mod behavior.
- **Mods are main-thread and order-coupled.** SMAPI events and Harmony patches run inside `Update`/`Draw` on the main thread; background worker code cannot invoke them.
- **Offline IL patching is version-locked.** Existing passes validate exact method shapes on 1.6.15.24356, return `Unsupported`/`Skipped` otherwise, widen short branches when inserting, and run IL verification. Any new pass must do the same.
- **AOT/no-JIT.** New helper types live in the patched game assembly and are AOT-compiled; reflection, dynamic delegates, `MakeGenericMethod`, runtime generic construction from new code are hazards (`aot-runtime-hazards.md`).
- **Current instrumentation works by call-site wrappers and helper types** (`fps-profile`), and xTile patch proves adding fields/rewriting a small method. Those are the safest archetypes.

### 5.2 Patterns that fit safe IL patching

| Pattern | Deterministic? | Fits IL patch? | Expected effect / risk | Example in repo / candidate | Owner |
|---|---|---|---|---|---|
| Read-once locals, hoisted getters, one-entry caches with invalidation | Yes, if getters are pure | **Yes** (proven) | `xtile-draw-cache`: ~0.02–0.1 ms; low risk | `XnaDisplayDevice.DrawTile`; extend precomputed tile bounds | Main repo (xTile/GamePatcher) |
| Call-site wrappers / timing | Yes | **Yes** (proven) | Diagnostic; ~20–40 µs overhead for 20 slots | `FpsProfilePass`; add gap slots | Main repo (GamePatcher + mgruntime for native gap) |
| Precomputed lookup tables (e.g., source rects, sprite dimensions, static properties) | Yes | **Yes** | Low risk, modest gain; requires invalidation on sheet/map change | xTile tile-sheet bounds; terrain/objects draw caches | Main repo (xTile/game pass) |
| Closure-free rewrites of `RemoveAll`/`RemoveWhere` lambdas and update loops | Yes, if iteration/removal order identical | **Yes** (method body replacement) | `UpdateWhenCurrentLocation` closures ≈0.5–1 kB/frame (~30–60 kB/s); small GC-pressure win, medium test effort | `GameLocation.UpdateWhenCurrentLocation`; needs behaviour test + GC counters | Main repo (GamePatcher) |
| Provable no-op early-outs (inert object types, empty locations) | Yes only if the skipped work is truly side-effect free | **Yes** (replace/prefix method body) | Target `obj.upd` 1.6 ms / `loc.upd2` 1.4 ms; medium risk because mods subclass/override and event polls/`netAudio` have side effects | Inspect concrete `Object.updateWhenCurrentLocation` and `updateEvenIfFarmerIsntHere` per type before patching; no time-slicing | Main repo (GamePatcher) |
| Static tile-layer geometry cache / command cache | Yes if key covers map, camera, zoom, tilesheet, season, animation frame and mod tile mutations | **Partially** (needs helper type and draw-path replacement) | Removes per-tile SpriteBatch calls; `tile` 0.6 ms + world remainder; medium-high effort, visual regression risk | Static Back/AlwaysFront layers; split AnimatedTile/dirty regions | Main repo (xTile/GamePatcher + compat) |
| Render-target/batch topology cleanup (lightmap `DiscardContents`, fewer Begin/End where equivalent) | Yes if order/render state identical | Partially (GamePatcher or compat) | Small but low-risk; test visual output and `mg-profile` pass/target counts | `Game1.DrawLighting` / `DrawLightmapOnScreen` | Main repo (GamePatcher/compat) |
| Per-worker command buffers + stable sort key + ordered main apply | Yes, if key is independent of scheduling and merge order is total | **No** for game logic via small IL edits; needs new helper runtime + replaced loops | Visual-only systems; medium-high effort | Possible future: parallel visual particle/weather prep; not in current top set | Main repo (new helper type; not universal runtime fork) |
| Read-only snapshot + parallel compute + ordered apply | Yes, if snapshot is immutable/partitioned and outputs are indexed | Needs new helper type and method-body replacement | Only for pure/read-only visual phases; current ceiling <1 ms | Future pilot | Main repo (new helper type) |
| Double-buffered per-entity state (current/next) | Order-independent by design | Rewrites every reader/writer; not viable with mods | Not recommended | — | — (major game redesign) |
| Parallel mutating world update | No without full ownership/dependency redesign | Not feasible via IL patch | Reject | — | — |

### 5.3 Guardrails for any new pass

- **Prove skipped work is a no-op** on 1.6.15.24356: decompile concrete types and check side effects (RNG, net fields, static caches, mod overrides). "Off-screen" does not imply "side-effect free" (machines finish, NPCs move, events fire).
- **Preserve ordering and tie behavior:** do not change `Array.Sort` to a stable/parallel sort where equal `layerDepth` values are common; preserve dictionary/`NetDictionary` enumeration; preserve RNG call order.
- **Warm static state before any parallel phase**, mirroring `SaveJsonParallel.WarmupForParallel`; if a race remains, serialize that path.
- **Determinism test with 1 vs 2 workers:** hash the ordered command/result stream (or serialized world snapshot) on both settings; any difference is a bug. Factorio's core-count-dependent desync is the cautionary tale.
- **Feature flag + clean fallback:** each pass opt-in/opt-out with CLI/stage flag; new parallel path must fall back to sequential if worker init/join fails; log which path ran.
- **AOT + trimming check:** host apply on real DLLs (`verified=True`), NeXium smoke, hardware boot; no new assembly/BCL references absent from the trimmed CoreLib; no dynamic code/reflection.
- **One runnable check behind non-trivial logic:** synthetic fixture test for IL behavior (like `XtileDrawCachePassTests`), plus one hardware A/B (same save/route/camera).

---

## 6. Prioritized top 10

Ordered by expected effect on **this** profile (19.9 ms avg, 10.9 ms Update+Draw, 33–43 ms gaps).

| # | Idea | Class | Why first / expected effect | Effort / risk | Owner | Gate / first experiment |
|---:|---|---|---|---|---|---|
| 1 | **Per-frame gap accounting** outside Update/Draw (gap max, present/acquire/wait, `pipeCreate`, GC delta, core) | Diagnostic | The ~9 ms gap and 33–43 ms frames are the main problem; without this, all other work is guessing. | S / L | Main repo (GamePatcher + mgruntime) | Correlate worst-gap frames with pipeline/GC/present/timestep/scheduling. |
| 2 | **Present/pacing resolution**: FIFO vs IMMEDIATE+60 Hz pacer, fixed-timestep catch-up check, optional submit-thread A/B | Quick win / config | If vblank misses come from pacing/step catch-up/queue phase, this can recover most of the 3.3–9 ms gap. Also test `IsFixedTimeStep` behavior diagnostically. | S–M / M | Main repo (mgruntime + game config) | Measure cadence, p99, >33 ms share, latency; preserve simulation speed. |
| 3 | **Pipeline cache persistence + startup prewarm (+ disable duplicate Mesa disk cache)** | Quick win | Removes 7–59 ms first-use pipeline hitches (a direct 33–43 ms suspect) and makes play smooth after load. | M / L | mgruntime / main repo | `pipeCreate` must be 0 on steady frames; verify cache invalidation on driver change. |
| 4 | **GC attribution + SGen config matrix** (`32m`, `remset-copy-clear-par`, `no-lazy-sweep`, `mode=pause:12`, only then `major=marksweep-conc-par`) | Quick win (config) | Cheap, reversible; eliminates GC pauses if they are on slow frames; `16m simple-par` foundation already exists. | S–M / L–M | Config + universal runtime fork | One parameter per boot; compare p99/max gap and GC counts, not average only. |
| 5 | **LLVM/runtime build flags**: `llvmllc=-mcpu=cortex-a57`, `-O3`, `MONO_INLINELIMIT=30/60`, Release native runtime | Quick/medium build | Universal, game-agnostic; likely low-single-digit % on managed CPU; also shrinks/optimizes code. | S–M / L–M | Universal fork / `stage_aot` | A/B `.text`/CALL26 headroom + p50/p99 Update/Draw on same save. |
| 6 | **Stardew update micro-patches** via GamePatcher: closure-free updates, provably no-op inert-object/empty-location early-outs, cached grid lookups | Medium | Directly targets 5.7 ms Update (`loc.upd` 2.6, `obj.upd` 1.6, `loc.upd2` 1.4); no parallel risk. | M / M | Main repo (GamePatcher) | Profile 06:00 wake-up and per-frame update bursts first; behavior tests and RNG/order equivalence. |
| 7 | **Static tile/draw caching and batch consolidation**: precomputed tile rects, cached static layer geometry, lightmap `DiscardContents`, fewer Begin/End | Medium | `tile` 0.6 ms + world remainder; frees main-thread draw time and NVK state calls; helps first-dip margin. | M–H / M | Main repo (xTile/GamePatcher/compat) | A/B `world`/`tile` + `mg-profile` draws/bind counts; visual regression test. |
| 8 | **NVK driver refresh / verification**: current turbo-switch-vulkan or backported fast fence/submit/descriptor paths; one submit/frame; no mid-frame readbacks/uploads | Medium | CPU-side native cost reductions are game-agnostic and stack on our patches; avoid duplicate SD shader cache. | S–M / M | Main repo / vendored driver | A/B with `MGRUNTIME_PROFILE=1` + `NVK_SWITCH_PERF_LOG=1`; validate rendering. |
| 9 | **Parallel pilot (only if a target phase remains ≥1 ms): 2 pinned workers + read-only command generation + deterministic row-major/ordered apply** | Deep / experimental | Ceiling on current profile is <0.5–1 ms net, with sync/correctness risk; do it as a measured pilot on visual tile/particle prep only after 1–8. | H / H | Main repo (GamePatcher helper + native pin) | Measure sequential vs 1-worker vs 2-worker; command-stream hash must match; no mutating world state on workers. |
| 10 | **Deep architectural: deterministic job graph with per-worker deferred command queues, immutable snapshots and SoA command buffers; reject parallel world update and per-entity double buffering** | Deep R&D | Only justified if Update+Draw remains >16.7 ms after present/GC/codegen/micro-patch work; a real design change, not an IL pass. | H / H | Main repo (major redesign) | Not scheduled now; revisit only with a profile where a parallelizable phase >2–3 ms dominates. |

**Summary:** items 1–4 are quick wins aimed at the ~9 ms gap and hitches; items 5–8 are safe single-thread/driver/runtime margin work; items 9–10 are deep parallelization bets that the current profile does **not** justify. The modding ecosystem's best ideas for us are precomputation, culling and caching, not time-slicing or copying their runtime patches.

---

## 7. Sources

### Stardew Valley mods, official patches, frame analysis

- SpriteMaster GitHub — https://github.com/ameisen/SV-SpriteMaster (README; `SpriteMaster/Harmonize/Patches/PSpriteBatch/Patch/StableSort.cs`; `.../PSpriteBatch/PlatformRenderBatch.cs`; `SpriteMaster-SDV/Harmonize/Patches/Game/Snow.cs`)
- SpriteMaster Nexus — https://www.nexusmods.com/stardewvalley/mods/4922
- Clear Glasses Nexus — https://www.nexusmods.com/stardewvalley/mods/21090
- UltraSmooth Nexus — https://www.nexusmods.com/stardewvalley/mods/50971 (and `?tab=changelog`)
- Stardropium Nexus — https://www.nexusmods.com/stardewvalley/mods/52803
- No More Lag Nexus — https://www.nexusmods.com/stardewvalley/mods/28950?tab=description
- Location Preload — https://www.nexusmods.com/stardewvalley/mods/40517 ; https://www.curseforge.com/stardewvalley/mods/location-preload-faster-map-loading
- Performance Bundle — https://www.nexusmods.com/stardewvalley/mods/56201
- Stardew 1.6 full changelog — https://www.stardewvalley.net/stardew-valley-1-6-update-full-changelog
- Stardew 1.6.9 changelog — https://www.stardewvalley.net/stardew-valley-1-6-9-changelog
- Stardew 1.6.15.1 console/Switch patch — https://www.stardewvalley.net/1-6-15-1-patch-for-xbox-playstation
- Console version history (wiki) — https://wiki.stardewvalley.net/Console_Version_History
- Mobile performance reports (developer replies, 1.6.13.1 improvements) — https://forums.stardewvalley.net/threads/im-experiencing-frequent-lags-on-android.34321/ ; https://forums.stardewvalley.net/threads/persistent-frame-skips.33004/
- GPU frame capture analysis of Stardew Valley (2018) — http://www.hlsl.co.uk/blog/2018/7/19/what-can-we-learn-from-gpu-frame-captures-stardew-valley
- MonoGame SpriteBatch/SpriteBatcher and texture optimization docs — https://github.com/MonoGame/MonoGame/blob/develop/MonoGame.Framework/Graphics/SpriteBatcher.cs ; https://docs.monogame.net/articles/tutorials/building_2d_games/07_optimizing_texture_rendering/index.html ; https://docs.monogame.net/api/Microsoft.Xna.Framework.Graphics.RenderTargetUsage.html
- MonoGame fixed-timestep/frame-pacing issues — https://github.com/MonoGame/MonoGame/issues/6542 ; https://github.com/MonoGame/MonoGame/issues/6526 ; https://community.monogame.net/t/win7-frame-pacing-vsync-issues/10306

### Parallelization, jobs, determinism, memory model

- Factorio FFF #215 (multithreading/cache invalidation) — https://www.factorio.com/blog/post/fff-215
- Factorio FFF #415 (deterministic multithreading bug) — https://www.factorio.com/blog/post/fff-415
- Naughty Dog, *Parallelizing the Naughty Dog Engine Using Fibers*, GDC 2015 — https://www.gdcvault.com/play/1022186/parallelizing-the-naughty-dog-engine ; slides PDF https://media.gdcvault.com/gdc2015/presentations/Gyrling_Christian_Parallelizing_The_Naughty.pdf
- *The Job System in Cyberpunk 2077*, GDC 2024 slides — https://media.gdcvault.com/gdc2024/Slides/GDC+slide+presentations/Block_David_TheJobSystem.pdf
- Unity DOTS: scheduling jobs with Entities — https://docs.unity3d.com/Packages/com.unity.entities@1.0/manual/systems-scheduling-jobs.html
- Unity DOTS: deterministic ECB playback — https://docs.unity3d.com/Packages/com.unity.entities@1.0/manual/systems-entity-command-buffer-playback.html ; sync points — https://docs.unity.cn/Packages/com.unity.entities@6.4/manual/performance-sync-points.html
- Unreal multithreading techniques — https://dev.epicgames.com/community/learning/tutorials/BdmJ/unreal-engine-multithreading-techniques
- Unreal C++ threading rules (compute off game thread, apply on it) — https://unrealdirective.com/resources/project-standards/cpp-standards/threading/
- .NET memory model — https://github.com/dotnet/runtime/blob/main/docs/design/specs/Memory-model.md
- Mono atomics and memory model — https://www.mono-project.com/docs/advanced/runtime/docs/atomics-memory-model/
- ARM false sharing / 64-byte cache lines — https://learn.arm.com/learning-paths/servers-and-cloud-computing/false-sharing-arm-spe/how-to-3/
- Cortex-A57 cache/memory characteristics (Switch) — https://chipsandcheese.com/p/cortex-a57-nintendo-switchs-cpu ; https://support.arm.com/documentation/ddi0488/h/level-2-memory-system/about-the-l2-memory-system
- libnx SVC reference (`svcSetThreadCoreMask`, thread priority, sleep/yield) — https://switchbrew.org/wiki/SVC
- nfsmw-nx platform notes (Horizon threads, NVK, presentation) — https://github.com/StevensND/nfsmw-nx/blob/main/docs/platform-notes.md
- Game Programming Patterns: Double Buffer — https://gameprogrammingpatterns.com/double-buffer.html ; Command — https://gameprogrammingpatterns.com/command.html

### Present/vsync, Vulkan, Mesa NVK on Switch

- mesa-switch README — https://github.com/danfromtico/mesa-switch
- mesa-switch runtime/presentation docs — https://raw.githubusercontent.com/danfromtico/mesa-switch/main/docs/switch-opengl.rst
- turbo-switch-vulkan README (Mesa 26.2.3 NVK, fast paths, env toggles, benchmarks) — https://github.com/kkozhelin/turbo-switch-vulkan
- nfsmw-nx performance measurement guide — https://github.com/StevensND/nfsmw-nx/blob/main/docs/measuring.md
- nfsmw-nx native renderer (pipelines, caches, one-submit, textures) — https://github.com/StevensND/nfsmw-nx/blob/main/docs/1.0/native-renderer.md
- nfsmw-nx Mesa/NVK notes (ZCULL, NAK, memory/sync) — https://github.com/StevensND/nfsmw-nx/blob/main/docs/1.0/mesa.md
- nfsmw-nx performance history — https://github.com/StevensND/nfsmw-nx/blob/main/docs/performance-history.md
- Vulkan `VkPresentModeKHR` reference — https://docs.vulkan.org/refpages/latest/refpages/source/VkPresentModeKHR.html
- Vulkan WSI chapter (acquire/present blocking semantics) — https://docs.vulkan.org/spec/latest/chapters/VK_KHR_surface/wsi.html
- libnx `native_window.h` (`nwindowSetSwapInterval`, dequeue/queue) — https://switchbrew.github.io/libnx/native__window_8h.html
- Vulkan Guide: Profiling (command recording, descriptor updates, submissions) — https://docs.vulkan.org/guide/latest/profiling.html
- Vulkan Samples: command buffer usage and multi-threaded recording — https://docs.vulkan.org/samples/latest/samples/performance/command_buffer_usage/README.html
- NVIDIA, *Tips and Tricks: Vulkan Dos and Don'ts* — https://developer.nvidia.com/blog/vulkan-dos-donts/
- Android frame pacing — https://developer.android.com/games/sdk/frame-pacing
- Mesa environment variables (`MESA_VK_ENABLE_SUBMIT_THREAD`, shader cache) — https://docs.mesa3d.org/envvars.html
- Vulkan swapchain present timing/adaptive pacing sample — https://docs.vulkan.org/samples/latest/samples/api/swapchain_present_timing/README.html

### Mono, LLVM AOT, SGen, runtime

- Mono AOT overview — https://www.mono-project.com/docs/advanced/aot/
- Mono AOT implementation notes (performance trade-offs, GOT, code layout) — https://www.mono-project.com/docs/advanced/runtime/docs/aot/
- Mono LLVM backend — https://www.mono-project.com/docs/advanced/runtime/docs/llvm-backend/ ; https://www.mono-project.com/docs/advanced/mono-llvm/
- Mono generic value-type sharing (gsharedvt) — https://www.mono-project.com/docs/advanced/runtime/docs/gsharedvt/
- `mono(1)` manual (`--aot=llvm`, `llvmopts`, `llvmllc`, `llvmonly`, `dedup`) — https://github.com/mono/mono/blob/main/man/mono.1
- .NET runtime Mono AOT design — https://github.com/dotnet/runtime/blob/main/docs/design/mono/aot.md
- Mono SGen working with SGen (nursery, parallel minor, `mode=pause`, `mode=throughput`) — https://www.mono-project.com/docs/advanced/garbage-collector/sgen/working-with-sgen/
- Mono SGen internals / write barriers — https://www.mono-project.com/docs/advanced/garbage-collector/sgen/
- Mono GC news: tuning nursery for interactive apps — https://www.mono-project.com/news/2017/05/17/concurrent-gc-news
- SGen source (`remset-copy-clear-par`, `sgen-conf.h` min parallel nursery 16 MiB) — https://github.com/mono/mono/blob/main/mono/sgen/sgen-gc.c ; https://github.com/Unity-Technologies/mono/blob/unity-main/mono/sgen/sgen-conf.h
- LLVM optimization levels / `llc` options — https://llvm.org/docs/CommandGuide/llc.html ; https://github.com/llvm/llvm-project/blob/main/llvm/include/llvm/Passes/OptimizationLevel.h
- PortMaster Unity Mono/LLVM AOT arm64 benchmark — https://github.com/wild1walker/portmaster-unity/blob/main/docs/mono-arm64.md

### Local repo sources

- `docs/research/fps-hotpaths.md`, `docs/research/fps-hotpaths-phase2.md`, `docs/research/hw2-fps-load-analysis.md`
- `docs/research/gc-tuning.md`, `docs/research/multicore-parallelism.md`
- `docs/research/monogame-vulkan.md`, `docs/research/mono-llvm-aot.md`, `docs/research/aot-size-budget.md`, `docs/research/aot-runtime-hazards.md`
- `docs/research/game-patcher-v2.md`, `docs/research/fps-counter.md`
