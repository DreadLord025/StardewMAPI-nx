# Multicore utilisation & parallelisation on Switch (StardewMAPI-nx)

**Status:** research + prototype on branch `work/multicore` (based on `main` @ `dee0f7e`), 2026-12-22.
**Inputs:** real-hardware JSON/Release-SDK run log
`%TEMP%\opencode\json-hw1\launcher-20261222-002712.log` (user numbers: first load 21.5 s, reload 14.5 s:
JSON 5.8 s, newgame 3.1 s, locations 4.9 s, save ~1 s; in-game Core 0 97.5–99 %, Core 1 0 %, Core 2 6–7 %,
Core 3 33–36 %, GPU 25–28 %, FPS 28–68.8, mostly 60, dips 45–50 in vegetation), the probe saves
`%TEMP%\opencode\json-hw1\saves\werty_457568966` and `%TEMP%\opencode\save-perf\saves\{new,official}-save.json.sj`,
the mono-nx/libnx SDK inside `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`, the game DLL decompiled with
`ilspycmd`, and the host probe in `%TEMP%\opencode\multicore\`.
**Scratch (not committed):** `%TEMP%\opencode\multicore\` (`jsonpar\`, `gen2\`, `test2\`, `decomp\`, `*.sh`).
No game files or keys in the repo.

**Bottom line.**

1. The Switch gives an application **three cores (0–2)**; Core 3 is the system core (sysmodules + the FPS/Status
   Monitor overlay). The 33–36 % on Core 3 is not our process and cannot be used without a custom loader
   descriptor. So "all cores" = Core 0 (main loop) + **Core 1 (idle today)** + **Core 2 (~93 % idle; SDL audio
   uses 6–7 %)**.
2. Load is single-threaded by design at every phase boundary (`SaveGame.getLoadEnumerator` runs each phase in one
   `Task` on one ThreadPool thread). The biggest load item, JSON decode (5.8 s), is **98–99 % the `locations`
   array** (80–83 `GameLocation` objects; the Farm alone is 43–48 % of the JSON). A generated-coded **parallel
   slice parse of `locations` is implemented and host-verified** in this branch: same object graph (identical
   re-serialised SHA-256 for sequential vs parallel on both probe saves), expected **5.8 s → ~3.0–3.5 s** on
   hardware (host: non-GC parse CPU scales ~2×, GC STW is a fixed floor; the theoretical LPT makespan is 37 % of
   the bytes).
3. **GC is a real co-bottleneck** for the JSON phase (the reader allocates ~60 MB for a 3.4 MB JSON on the
   host probe), and SGen's default minor collector is serial; the major collector is already concurrent
   (`HAVE_CONC_GC_AS_DEFAULT`). `MONO_GC_PARAMS` can turn on parallel minor/major collection using the idle cores
   (`minor=simple-par` requires `nursery-size>=16m`). A new `[mono] env` launcher option makes these and the NVK
   knobs testable without rebuilding anything but `aot_config.ini`.
4. **FPS is a main-thread problem first.** Core 0 is saturated by the single game loop; no game work runs on the
   other cores during gameplay. Safe multicore wins for FPS are indirect: concurrent/parallel GC, the Mesa Vulkan
   **submit thread** (`MESA_VK_ENABLE_SUBMIT_THREAD=1`, present in the turbo Mesa 26.2.3 `libvulkan.a`), and
   moving any independent work (asset decode, mod work) off Core 0. `SpriteBatch`/`GraphicsDevice`/game-state
   coupling makes true draw/update parallelisation high-risk; the realistic FPS lever remains main-thread code
   generation (LLVM AOT/dedup) and hot-path/allocation reduction (other agents), with multicore removing pauses
   (GC) and driver CPU time where the profile justifies it.
5. `newgame` (3.1 s) + `locations` (4.9 s) are still sequential after this branch. Their sub-phase split is not
   instrumented yet; §6 lists the exact timing marks and the two candidate designs (prefetch Maps/tilesheets
   during JSON parse; per-location post-processing in parallel after a thread-safety audit).

---

## 1. Thread / core map (Horizon + our runtime)

### 1.1 Facts from the SDK / runtime (not guesses)

| Fact | Evidence |
|---|---|
| Application mode: process **core mask 0x7** (cores 0, 1, 2). Core 3 is the system core. | `mono-proclib.c` `mono_cpu_count()`: `#elif defined(HOST_LIBNX) // On HOS only 3 cores are available to applications. Core 3 is deidcated to sysmodules and if we use it we risk freezing the system return 3;` (`dotnet_runtime-v9023/src/mono/mono/utils/mono-proclib.c:71-76`). `Environment.ProcessorCount` → `mono_cpu_limit()` → 3 on libnx. |
| Core 3 needs a custom loader descriptor; other ports rejected using it. | `terrabuilder-nx/docs/tmodloader-optimization-runbook.md` "Horizon facts confirmed there". |
| Main thread: priority **0x2C**, runs on Core 0. | libnx `thread.h`: "`0x2C` is the usual priority of the main thread, `0x3B` is a special priority on cores 0..2 that enables preemptive multithreading". User's Core 0 97.5–99 %. |
| Every libnx pthread (SDL, FAudio, Mono ThreadPool, SGen threads, our helpers): created with `threadCreate(..., prio=0x3B, cpuid=-2)` then `svcSetThreadCoreMask(self, -1, process_core_mask=0x7)` → **0x3B, migratable across cores 0–2**. | libnx `libnx.a:newlib.o` `__syscall_thread_create` disassembly (mov w5,#0x3b; mov w6,#-2; svcSetThreadCoreMask with mask from `svcGetInfo(id=0)` = info type `CoreMask`). |
| Only priority **0x3B is time-sliced**. At any other priority a busy thread keeps its core (0x2A/0x2B audio can preempt 0x2C game; a busy 0x2C thread starves 0x3B threads on its core). | terrabuilder runbook "Horizon facts confirmed there"; audio defect analysis `docs/research/hw-defect-audio.md`. |
| A thread must set **its own** core mask; setting another running thread's mask can hang. | terrabuilder runbook; `sdl2-audio.patch` moves the calling thread itself. |
| SDL mixer thread → Core 2, priority **0x2A**; FAudio FACT API thread → Core 2, **0x2B**; 1024-frame period (~21 ms). | `native/mgruntime/patches/sdl2-audio.patch`; log `mg-audio: thread mixer -> core 2 priority 0x2A`. |
| SGen GC threads are ordinary 0x3B pthreads with mask 0x7 (load-balanced by the kernel). | `mono_cpu_count()==3`; SGen worker pools created with `mono_cpu_count()`/`mono_cpu_limit()` (§3). |
| NVK (Mesa 26.2.3, turbo) does **not** create worker threads by default: all command recording and `vkQueueSubmit` run on the calling (main) thread. `MESA_VK_ENABLE_SUBMIT_THREAD=1` starts one submit thread per queue. | `libvulkan.a` (`vulkan-dispatch.o`) disassembly: `vk_device_init` reads env `MESA_VK_ENABLE_SUBMIT_THREAD` (`os_get_option` + `debug_get_bool_option`), enables queue flag 2 → `vk_queue_start_submit_thread` → thread starts in `vk_queue_submit_thread_func`; env unset → flag 0, no thread. Mesa's `util_queue` threads are only used by `disk_cache` / `perf_u_trace` (not used here). |

### 1.2 Observed core usage (user measurement, gameplay)

| Core | Usage | Owner |
|---|---|---|
| 0 | 97.5–99 % | Game main thread (0x2C): `Game1.Update` + `Game1.Draw` (MonoGame managed + `MGG_GraphicsDevice_DrawIndexed` + NVK recording + `vkQueueSubmit`/present). |
| 1 | 0 % | **Free.** No runnable app thread was placed here: the Mono ThreadPool has no work during gameplay, SGen minor GC is stop-the-world on the allocating thread, SGen's concurrent-major GC thread and finalizer are idle, NVK has no worker thread. |
| 2 | 6–7 % | SDL audio mixer (0x2A) + FAudio FACT API (0x2B), waking every ~21 ms. ~93 % free (preempted by audio at 0x2A/0x2B). |
| 3 | 33–36 % | **Not our process**: Horizon sysmodules and the Status Monitor/SaltyNX overlay rendered on the system core. App mask is 0x7. |

Consequences:

* Two extra hardware threads are available for our code (one fully idle, one shared with ~7 % audio). Because
  helpers are 0x3B and the main thread (0x2C) never yields while busy on Core 0, helpers pinned to Cores 1 and 2
  run at full speed; the caller of a `Task` (ThreadPool worker, also 0x3B) floats on the same mask.
* Do not create more than ~2 busy helper threads pinned to Core 1 (0x3B threads time-slice there); Core 2 can host
  0x3B workers that audio preempts briefly every 21 ms.
* A 0x3B thread left on Core 0 only runs while the 0x2C main thread is blocked (e.g. vsync/present wait); it is
  not a reliable place for frame work.
* The game's own load phases **already run off the main thread**: `SaveGame.getLoadEnumerator` starts
  `new Task(...)` + `Game1.hooks.StartTask(task, ...)` (`ModHooks.StartTask` = `task.Start()` → ThreadPool, 0x3B
  thread) for `Load_ReadSave`, `Load_LoadForNewGame`, `Load_Farmer`, `Load_Locations`, and yields (`yield return
  15/19/24/...`) while the main thread keeps drawing `DrawLoadScreen`. So during load, the work thread is one
  ThreadPool thread and the main loop renders at 60 fps; the main thread is mostly idle. Our helpers add two more
  0x3B threads, which can use Cores 1–2 (+ Core 0 gaps).

### 1.3 Branch addition: observable thread facts + controllable env

* `src/native/main.c`: at startup the launcher logs
  `stardewmapi-nx: main thread core=%u prio=0x%X ideal_core=%d mask=0x%llX` (expected on hardware: `core=0
  prio=0x2C ideal_core=0 mask=0x7`).
* `src/native/main.c`: managed-callable helpers (`[DllImport("mgruntime", EntryPoint="...")]` direct P/Invoke like
  MonoGame's `MG_Asset_Open`; symbols resolved at link time from the launcher objects):
  `stmapi_sched_getcpu()`, `stmapi_thread_pin(core)`, `stmapi_thread_set_priority(prio)`,
  `stmapi_thread_info(int out[4])`.
* `src/native/shared/core.{c,h}` + `aot_config.ini`: new `[mono] env = KEY=VALUE;KEY2=VALUE2` (semicolon-separated;
  values may contain commas) exported with `setenv()` in `application_configure_mono()`, i.e. **before
  `mono_jit_init`** (GC parameters) and before Vulkan/audio init. Every knob below can be A/B-tested by editing
  `aot_config.ini` in a build.

---

## 2. Where load time goes (hardware log, JSON Release build)

From `json-hw1\launcher-20261222-002712.log` (`save-timing:` marks; `t` in ms):

| Phase | Cold-ish first load | Second load (reload) |
|---|---:|---:|
| `load.begin` → | 20,215 ms total | 14,201 ms total |
| file read (`load.file.read.*`) | 129 ms | 46 ms |
| JSON codec (`load.xml.deserialize.*` = `SaveJsonCodec.Deserialize`: zlib inflate + generated JSON parse) | 6,999 ms | **5,797 ms** |
| `load.newgame.*` (`Game1.loadForNewGame(true)`) | 6,689 ms | **3,132 ms** |
| `load.farmer.*` | 44 ms | 2 ms |
| `load.locations.*` (`SaveGame.loadDataToLocations`) | 5,760 ms | **4,922 ms** |
| tail / yields (`load.done`) | 494 ms | 227 ms |
| save (for comparison) | `save.main.xml` (JSON write + zlib) 928 ms, `write` 8 ms, `SaveGameInfo` 188 ms, rename 11 ms | |

(The first load's newgame/locations are slower than the second: cold content caches / first-use code paths.)

Each phase is one `Task` on one ThreadPool thread; nothing in load uses a second core today. Core 0 is busy only
with the loading-screen frame loop.

### 2.1 JSON codec composition (the 5.8 s phase)

Probe save `werty_457568966` (SJ01, flag 1, zlib `78 DA`): 83,943 B file → **2,992,913 B** JSON text.

| Part | Bytes | Share |
|---|---:|---:|
| whole JSON | 2,992,913 | 100 % |
| top-level `locations` array | 2,960,856 | **98.9 %** |
| top-level `player` | 12,290 | 0.4 % |
| all other 84 root members | ~19,767 | 0.7 % |
| **Farm** location (largest of 80 elements) | 1,425,535 | **47.6 %** |
| Farm `objects` array | 1,287,852 | 43.0 % |

Probe save `official-save.json.sj` (Deepland; 83 locations, 3,448,664 B JSON, locations 98.2 %): top element sizes
1,249,185 / 388,385 / 342,272 / 221,447 / 207,557 / 190,147 / 167,595 / 120,447 / 45,155 / 43,002 B. Largest location
`objects`: 1,100,361 B in **827 entries** (max entry 43,205 B, avg 1,329 B).

Greedy LPT (largest-first) assignment of location slices by byte length: **3 bins → 36.9 % of bytes in the
bottleneck bin** (ideal 2.7× CPU speed-up), 2 bins → 50.0 %.

The generated reader is pure object construction (`new` + property/field sets, `$type` switch, known-stable
statics only); the only non-thread-safe shared state found so far is static type initialisers
(`SerializableDictionary<TKey,TValue>` cctor → `SaveSerializer.GetSerializer(Type)` mutates a plain
`Dictionary<Type, XmlSerializer>`; see §4.1).

### 2.2 What `newgame` / `locations` do (source read)

`Game1.loadForNewGame(loadedGame: true)` (`StardewValley.Game1`, decompiled):

* `resetVariables()`;
* `new Farm("Maps\\" + Farm.getMapNameFromTypeInt(whichFarm), "Farm")` → `GameLocation(mapPath, name)` →
  `reloadMap()` → `loadMap()` (ContentManager load of the xTile `Map`, `OnMapLoad`, `SortLayers`,
  `updateSeasonalTileSheets`, `map.LoadTileSheets(Game1.mapDisplayDevice)` which loads tilesheet textures,
  water-tile scan over the whole map, `loadLights()`) + `loadObjects()`;
* `AddLocations()`: creates every `Data/Locations` entry with `CreateOnLoad` (~80 `GameLocation` objects; each ctor
  loads its map + tilesheets) + first `LoadTileSheets` + Cellars for split-screen limit;
* `foreach location: AddDefaultBuildings()`; `WarpPathfindingCache.PopulateCache()`;
  `player.currentLocation = RequireLocation("FarmHouse")`; `setGraphicsForSeason(onLoad: true)` (per location
  `seasonUpdate`, `updateSeasonalTileSheets`, seasonal tilesheet/weed sprite changes).

`SaveGame.loadDataToLocations(loaded.locations)`:

* loop 1 (per saved location): `Game1.getLocationFromName`, `TransferDataFromSavedLocation` (modData, jukebox,
  `SelectRandomMiniJukeboxTrack`, `UpdateMapSeats`), `MoveFrom`/`Set` for animals/buildings/characters/furniture/
  largeTerrainFeatures/`netObjects`/`terrainFeatures`, `resourceClumps`, `ConvertBuildingsToData` (if old save fix);
* loop 2 (per canonical location): `AddDefaultBuildings(false)`; per building `load()` + `GetIndoors()` +
  `addLightGlows()`; per animal `reload()`; per furniture `updateDrawPosition()`; per large terrain feature
  `loadSprite()`; per terrain feature `loadSprite()` + `HoeDirt.updateNeighbors()`; per object
  `initializeLightSource()` + `reloadSprite()`; `addLightGlows()`;
* `Utility.ForEachLocation`: per NPC `initializeCharacter` + `reloadSprite()`;
  `Game1.player.currentLocation = Utility.getHomeOfFarmer(player)`.

Without sub-phase marks we cannot say how 3.1 s / 4.9 s split between map+texture loading, xTile/tile data,
NetField copies (`netObjects.Set`, dictionaries), `reloadSprite()`/light sources and NPC init; §6 lists the marks
to add before parallelising these phases.

---

## 3. GC and the Mono runtime

Mono libmonosgen-2.0.a in the Release SDK contains **all** SGen collectors (`sgen_marksweep_conc_init`,
`sgen_marksweep_conc_par_init`, `sgen_split_nursery_init`, `sgen_simple_nursery_init`, `sgen-workers`,
`sgen-thread-pool`).

| Fact | Evidence (SDK sources `dotnet_runtime-v9023/src/mono`) |
|---|---|
| Default major collector is **concurrent** (`marksweep-conc`, one background GC thread per old-gen worker context) | `CMakeLists.txt:112 set(HAVE_CONC_GC_AS_DEFAULT 1)` → `sgen-conf.h:109-111 DEFAULT_MAJOR SGEN_MAJOR_CONCURRENT`; `sgen-marksweep.c:2998-3002` creates `sgen_workers_create_context(OLD, 1)` |
| Default minor collector is **serial** stop-the-world on the allocating thread (`simple`, non-parallel) | `sgen-gc.c:3353-3357` (`SGEN_MINOR_DEFAULT` falls into `sgen_simple_nursery_init(..., FALSE)`); default nursery 4 MiB (`sgen-conf.h:238`) |
| `minor=simple-par` gives a **parallel minor** collector using `mono_cpu_count()` workers (`sgen-workers.c` + `sgen-thread-pool.c`, normal 0x3B pthreads) but only when `sgen_nursery_size >= SGEN_PARALLEL_MINOR_MIN_NURSERY_SIZE` (**16 MiB**) | `sgen-gc.c:1813`, `sgen-conf.h:256`, `sgen-simple-nursery.c:183` |
| `major=marksweep-conc-par` uses `mono_cpu_limit()` worker threads; `mode=throughput` = `simple-par + concurrent + dynamic nursery`; `mode=balanced`/`pause:N` = simple + concurrent | `sgen-marksweep.c:2998-3002`, `sgen-gc.c:3408-3456` |
| `MONO_GC_PARAMS` is read via `g_getenv` at `sgen_gc_init` (i.e. before `mono_jit_init` completes) | `sgen-gc.c:3505-3670` |

Implications:

* The concurrent-major GC thread is one of the idle 0x3B threads; major collections already overlap mutator
  work. The **minor (nursery) collection is still single-threaded STW** and runs on whichever thread triggers it
  (the main thread during gameplay; the load task thread during JSON decode).
* Candidate settings to A/B-test on hardware via `[mono] env = MONO_GC_PARAMS=...` (the launcher
  template `src/native/aot_config.ini` now ships the first one, `nursery-size=16m,minor=simple-par`;
  full analysis, evidence lines and A/B procedure in `docs/research/gc-tuning.md`):
  `nursery-size=16m,minor=simple-par`, `nursery-size=32m,minor=simple-par`,
  `nursery-size=16m,minor=simple-par,major=marksweep-conc-par`, `mode=throughput`. A larger nursery reduces the
  number of minor GCs (the JSON reader allocates ~60 MB per parse on the host probe; allocations are the
  dominant cost of the phase after parse CPU). `minor=simple-par` with a nursery **< 16 MiB silently stays
  serial** (`sgen-gc.c:1813`).
* `MONO_GC_DEBUG=print-allowance` (or similar SGen debug options) can print nursery allowance statistics to stderr
  → launcher log if more visibility is needed.

---

## 4. Implemented prototype: parallel JSON `locations` decode (`work/multicore`)

### 4.1 Design

`SaveJsonCodec.Deserialize` → generated `SaveJsonGenerated.Read` → root reader. The root `SaveGame` reader's
`case "locations"` now calls `SaveJsonParallel.ReadLocations(r, ReadLocation)` instead of reading the array in a
loop. `ReadLocations`:

1. `r.BeginArr()` / `r.SkipValue()` / `r.NextItem()` (existing `JsonIn` API; no per-element parsing) records the
   byte range `[start,end)` of every element. Scanning is allocation-free and leaves the reader's iteration state
   correct for the root reader's next `NextKey()`.
2. Partitions element indices into `helpers + 1` bins (LPT by byte length, insertion sort over ≤ ~100 ints, ties
   by index) — default `helpers = min(2, ProcessorCount-1)` = **2** on Switch (`ProcessorCount == 3`); override
   with `STARDEWMAPI_JSON_WORKERS=0..8` (`0` = sequential baseline, same binary).
3. Starts `helpers` `Thread`s; each runs `PinWorker(wi)` (direct P/Invoke `stmapi_thread_pin(1 or 2)`; no-op on
   hosts where the DllImport is missing) and parses its bin: `new JsonIn(buffer, start, end-start)` +
   `SaveJsonGenerated.ReadLocation(slice)` (generated wrapper over the existing `$type` dispatcher
   `R_StardewValley_GameLocation_*`). The calling thread parses bin 0; then `Join()`; worker exceptions are
   rethrown on the caller via `ExceptionDispatchInfo`.
4. Returns `List<GameLocation>` in **declared element order**; `ReadLocation` handles `null` elements the same way
   as the old loop.

Thread-safety findings from the host prototype:

* **Static-constructor race (real, observed):** with 2 helpers the first run threw
  `TypeInitializationException` → `ArgumentException: An item with the same key has already been added. Key:
  Microsoft.Xna.Framework.Vector2` from `SerializableDictionary<Vector2, TerrainFeature>..cctor` →
  `SaveSerializer.GetSerializer(Type)` (plain `Dictionary<Type, XmlSerializer>` mutated without a lock). Fix in
  the generator: it now collects every `global::StardewValley.SerializableDictionary<,>` type instantiated by the
  reader and emits `SaveJsonGenerated.WarmupForParallel()`, which constructs one instance of each (19 types on
  game + NPCMapLocations). `SaveJsonCodec.Deserialize` calls it on the caller thread before `Read`. This runs
  those cctors serialised and fills `_serializerLookup`. **Belt-and-braces recommendation:** also add a `lock`
  inside `SaveSerializer.GetSerializer` (GamePatcher pass or a small IL edit in the json-saves area) because any
  other type whose cctor calls it (or a mod-added `SerializableDictionary<,>`) would still race.
* After the warmup both probe saves parse cleanly with 0–4 workers; re-serialised uncompressed JSON
  (SHA-256 prefix) is identical between sequential and parallel in every configuration:
  `official-save` `1874eb2db59de435` (3,449,776 B, 83 locations), `new-save` `b503f1063ea9880b` (3,018,694 B,
  80 locations).
* Trim/AOT notes: no LINQ/reflection; `Thread`, `ExceptionDispatchInfo`, `Environment.GetEnvironmentVariable` and
  one `DllImport` are the only BCL surface added; `SaveSerialization.dll` grew 1,297,920 → 1,302,016 B (host
  net9.0 build). `SaveSerialization` is already an AOT root, so the new methods are compiled automatically; it is
  `SaveJsonCodec`/generated code only (no change to `JsonIn` parsing semantics besides a `RawBuffer` property).
* `SaveJsonParallel.cs` is included in the embedded runtime sources and the generated csproj
  (`SaveJsonGenerator.cs`, `StardewMAPI.Nx.SaveSerialization.csproj`).

### 4.2 Host validation (CoreCLR 20 logical CPUs, shared machine — noisy, indicative)

Tool: `%TEMP%\opencode\multicore\test2\bin\Release\net9.0\JsonParTest.dll <save.json.sj>`; replay of
`sequence → locations → reserialise → SHA`. (Fresh process per worker count; 3–6 iterations, first iteration is
cold-start and excluded.)

| Run | sequential (`WORKERS=0`) best | 2 helpers (`WORKERS=2`) best | 4 helpers | GC pause per iter |
|---|---:|---:|---:|---:|
| official-save, quieter pass | 108–119 ms | 85–90 ms | — | ~60–75 ms fixed |
| official-save, busy pass | 184–206 ms | 120–121 ms | 112–113 ms | ~64–77 ms |
| new-save, quieter pass | 95–105 ms | 80–85 ms | — | — |

In the busy pass the non-GC part scales 109 ms → 53 ms (~2.05×, close to the 36.9 % LPT makespan + scan
overhead) while the GC STW floor (~65 ms) does not shrink; wall-clock speed-up is therefore ~1.5–1.7× on a
quiet machine and smaller when the heap/GC dominates. This is the key lesson for hardware: **parallel parse is
bounded by the serial GC share**; allocation reduction (other agent) and SGen parallel/minor+nursery tuning (§3)
compound with it.

### 4.3 Expected Switch impact (estimates)

* JSON codec phase 5.8 s (reload) / 7.0 s (first load). With the 3-bin LPT split (caller + 2 pinned helpers):
  non-GC parse CPU / up to 2×–2.7×. If the non-GC part is ~65–80 % of the 5.8 s (as on host) →
  **~3.0–3.6 s** (saves ~2.2–2.8 s). If SGen STW/GC dominates more, lower (3.8–4.5 s); the hardware
  A/B (`STARDEWMAPI_JSON_WORKERS=0` vs default) will show it directly in the `save-timing:` line.
* Reload total 14.2 s → **~11.4–11.9 s** from this change alone; cold load 20.2 s → ~17.4–18.0 s.
* Level-2 split (below) can bring the JSON phase to ~2.0–2.5 s: split the largest location's `objects` array
  (`[key,value]` pairs, 1.29 MB / 827 entries on the probes, each entry ≤ 43 KB) into 3–4 chunks and merge pairs
  in original order; needs one more generated wrapper (`ReadObjectPair`) and ~0.5–1.0 s additional saving.
  Not implemented; generator/SaveJsonParallel design extends naturally (treat a huge element as a list of
  sub-tasks).

---

## 5. Ranked strategies

### P0 — ship/test now (implemented in `work/multicore`, no game-logic change)

1. **Parallel JSON `locations` parse** (§4). Load: −2.3 to −2.8 s on reload. Risk: low (same object graph
   verified; fallback `STARDEWMAPI_JSON_WORKERS=0`; warmup handles the one static race found; recommend the
   `GetSerializer` lock too).
   Test on hardware: build with the branch, load JSON save twice; compare `load.xml.deserialize.*` with
   `STARDEWMAPI_JSON_WORKERS=0` vs default (2) vs maybe 1. Watch for `TypeInitializationException`/errors in
   `SMAPI-latest.txt`.
2. **Thread-fact log + `[mono] env`** (§1.3) — enables the tests below; expect launcher log
   `main thread core=0 prio=0x2C ideal_core=0 mask=0x7`.

### P1 — config knobs to A/B on hardware (no code; use `[mono] env`)

| Knob | Why | What to measure | Risk |
|---|---|---|---|
| `MONO_GC_PARAMS=nursery-size=16m,minor=simple-par` | parallel minor GC on Cores 1–2; fewer minor collections with 4× nursery | `load.xml.deserialize.*`, `load.newgame.*`, `load.locations.*`, FPS lows | low–medium: must be ≥16 MiB for parallel; more memory (16–32 MB); SGen parallel minor tested upstream on x86/ARM, not yet on libnx code path |
| `…,major=marksweep-conc-par` (with `minor=simple-par`) | parallel concurrent major marking/sweeping | same | medium: extra worker threads; watch stability |
| `mode=throughput` | simple-par + concurrent + dynamic nursery, max throughput | same | medium |
| `MESA_VK_ENABLE_SUBMIT_THREAD=1` | moves Mesa/NVK `vkQueueSubmit` processing to a worker thread (Core 1/2) | in-game FPS distribution in vegetation; `[nvk]` logs; `NVK_SWITCH_PERF_LOG=1` if available | medium: Mesa debug option on experimental NVK; WSI present waits on the submit thread's semaphore; test flicker/crash/slowdown; revert if worse |
| `NVK_SWITCH_PERF_LOG=1`, `NVK_SWITCH_FAST_*=0` | turbo driver per-frame timing / isolate driver vs game CPU | driver vs game split | diagnostic |

Also note the existing `NX_AUDIO_CORE` (0..2, default 2) / `NX_AUDIO_SAMPLES` picks in `sdl2-audio.patch`.
Keep audio on Core 2 at 0x2A/0x2B.

### P2 — load `newgame` (3.1 s) + `locations` (4.9 s): measure sub-phases, then parallelise/prefetch

**Step 1 — timing marks** (extend the existing `SaveTimingPass`; low risk, diagnostic only). Insert
`SaveTiming.Mark(...)` around these calls (all exist as distinct call instructions in the decompiled methods):

* in `Game1.loadForNewGame(bool)`: before/after `Game1.resetVariables()`, before/after the `new Farm(...)` ctor +
  `Game1.AddLocations()` (call site), before/after `WarpPathfindingCache.PopulateCache()`, before/after
  `Game1.setGraphicsForSeason(bool)`; labels `load.newgame.reset.*`, `load.newgame.locations.*`,
  `load.newgame.warpcache.*`, `load.newgame.season.*`;
* in `SaveGame.loadDataToLocations(List<GameLocation>)`: before/after `Utility.ForEachLocation(...)`;
  before/after the per-location post-processing loop (or at least around `GameLocation.AddDefaultBuildings` and
  `SaveMigrator_1_6.ConvertBuildingsToData` call sites counts); ideally a counter-based mark every N locations is
  not needed — instead mark around the two `foreach (GameLocation item in list)` loops if IL boundaries allow;
  labels `load.locations.foreach`, `load.locations.post.begin/end`, `load.locations.transfer.begin/end`.

**Step 2 — two candidate designs (choose by the marks):**

* **(a) Prefetch Maps + tilesheet textures during JSON parse** (targets `load.newgame`): while the read task
  parses JSON, a worker thread pre-loads the content `loadForNewGame` will request (`Game1.content.Load<Map>` for
  the `Data/Locations` `CreateOnLoad.MapPath` set + `Maps/Farm`, and `Texture2D` for the tilesheets those maps
  reference + seasonal variants). `loadForNewGame` later hits `ContentManager`'s cache.
  *Hazards:* `ContentManager.Load<T>` is **not** locked (`ContentManager.cs` locks only the manager list in
  Add/Remove/Reload); the main thread calls `content.LoadString` while the read task runs — either add a lock in
  `ContentManager.Load<T>` / `ReadAsset` (MonoGame compat patch) or start prefetch after the loading-message
  string loads and join before returning. `GraphicsDevice` texture creation already happens on the ThreadPool load
  task today (vanilla design), so a second thread doing it concurrently is *probably* OK with the existing
  `queueMutex`/`transferMutex`/`pendingTransfers` in `MGG_Vulkan.cpp`, but DesktopVK upstream says "loading
  Texture from thread is not supported" — restrict prefetch to one thread and keep `ContentManager` single-threaded
  by doing the prefetch *instead of* overlapping other content loads, or prefetch only file bytes + LZ4 inflate
  (no GPU objects) if texture creation on another thread turns out unsafe.
  *Expected:* up to the XNB read+LZ4 share of `newgame` (unknown until measured; est. 0.8–2 s) hidden under the
  JSON parse window (3.0–5.8 s). Wiring: a new helper type (e.g. in a small `StardewMAPI.Nx.LoadPrefetch.dll`
  AOT root, or methods emitted into the save helper) called from the `Load_ReadSave` task lambda via GamePatcher.
* **(b) Parallel per-location post-processing** (targets `load.locations`): the post-processing loop's body is
  per-`GameLocation` (`AddDefaultBuildings`, buildings `load()`/`GetIndoors()`/`addLightGlows`, animals `reload`,
  furniture `updateDrawPosition`, terrain `loadSprite`/`updateNeighbors`, objects `initializeLightSource`/
  `reloadSprite`, `addLightGlows`). Split the 80 canonical locations across 3 bins; join before
  `Utility.ForEachLocation` and `player.currentLocation`. *Thread-safety audit required:* `TransferDataFromSavedLocation`
  /`netObjects.Set` loop 1 and `Game1.getLocationFromName`/`GetIndoors` (may add to `Game1.locations`), statics
  such as `ItemRegistry` caches, `Game1.random` (used by `SelectRandomMiniJukeboxTrack`, seasonal weed changes),
  `Game1.content` lazy texture loads in `loadSprite`/`reloadSprite` (Grass `Lazy<Texture2D>`), furniture/light
  registration order. Do loop 2 first (loop 1 touches shared lookup tables and `Game1.locations`); warm any
  lazy statics on the caller thread like `WarmupForParallel`. *Expected:* if loop 2 dominates the 4.9 s and is
  thread-safe: ~4.9 → 2.4–3.2 s (save 1.7–2.5 s); if shared locks/statics serialize it, gain shrinks.
  Needs the Step-1 marks to decide.

### P2 — FPS in vegetation (28–68.8, dips 45–50; main thread 99 %, GPU 25–28 %)

What the frame does (source read): `Game1.Draw` → `Game1._draw`/`DrawWorld` → many
`spriteBatch.Begin(SpriteSortMode.Deferred|FrontToBack|Texture)…Draw…End()` blocks; `currentLocation.draw` walks
`terrainFeatures`/`objects`/`buildings`; `Grass.draw` issues up to `numberOfWeeds` rotated
`spriteBatch.Draw(texture, pos, src, color, rotation, origin, 4f, fx, depth)` calls per grass tile (each rotated
draw does `MathF.Sin`/`MathF.Cos` in `SpriteBatch.Draw`); `SpriteBatcher.DrawBatch` sorts items with
`Array.Sort` for `FrontToBack`/`Texture` and calls `FlushVertexArray` per texture change; each flush does
`DrawUserIndexedPrimitives` → copies vertex + index data into dynamic buffers (`MGG_Buffer_SetData`) + native
`MGG_GraphicsDevice_DrawIndexed` → `MGVK_UpdatePipeline` (uniform memcpy, `vkCmdBindDescriptorSets`,
`vkCmdBindVertexBuffers`, `vkCmdBindIndexBuffer`) + `vkCmdDrawIndexed` recorded on the calling thread; `Present`
submits + presents on the main thread. Texture uploads (`MGG_Texture_SetData`) are async staged transfers with
`transferMutex`/`queueMutex`.

* **Safe to move off Core 0 / parallelise:** GC work (P1 knobs); NVK queue submit via
  `MESA_VK_ENABLE_SUBMIT_THREAD=1` (test); audio (already on Core 2); any independent CPU work such as asset
  prefetch/decode to CPU memory (P2 load), mod background work, save task; *pure* per-frame data preparation only
  if it is computed into immutable snapshots that the draw reads afterwards and no game/mods state is mutated on
  workers (e.g. visibility/culling or sprite-command preparation — see sketch below).
* **Must stay on the main thread:** `GraphicsDevice`/`SpriteBatch` state machine and every Vulkan call from
  managed code (DesktopVK not thread-safe; a second thread uploading textures is only tolerable because the
  loading task already does it while the main loop draws the load screen), `Game1.Update`/world mutation, event
  and draw order, SMAPI hooks/events (mods assume the main thread), anything touching non-thread-safe statics
  (`Game1.random`, `SaveSerializer`, `ContentManager` caches).
* **Design sketch (high effort, only if profile shows managed SpriteBatch work is a large share):** replace the
  vertex-generation half of `SpriteBatch.Draw` with a command buffer: main thread appends a small struct per
  sprite (texture, dest, src, color, rotation, origin, scale, fx, depth) with no trig; a 0x3B worker pinned to
  Core 1 transforms commands into `SpriteBatchItem`/vertex arrays (sin/cos, UVs, layer depth) and sorts
  (`FrontToBack`) while the main thread records the previous batch's native draw calls; join at `End()`. Estimated
  ceiling: wall time of managed `Draw`+sort+vertex fill, which the profile has to show is worth the risk; do not
  start before `work/fps-hotpaths` data and the LLVM/GC knobs.
* **Cheaper caching candidates (IL patch in MonoGame compat or game, coordinate with `work/fps-hotpaths`):**
  per-frame allocation/GC reduction (biggest GC cause), `Grass`/`Tree` rotation sin/cos cache per frame, avoid
  redundant `Array.Sort` when sort mode is effectively ordered, `SpriteBatch.Draw` fast paths (skip
  `CheckValid`/sort switch in hot overloads), reuse of index buffer uploads, fewer texture switches (batch by
  texture where draw order allows), pooling `DrawUserIndexedPrimitives` buffers.
* **Driver knobs:** `NVK_SWITCH_PERF_LOG=1` for a driver-side breakdown; `NVK_SWITCH_FAST_*` toggles to isolate a
  driver cost (see turbo `INSTALL.txt`, all default on in v10); keep GPU clock discussion out of scope here.
* **Official Switch port comparison:** the official 1.6.15 port reaches 60 fps on the same hardware; if it uses
  the same Mono/XNA lineage its advantage is optimised main-thread code (better codegen/hot paths), not wider
  core usage. Our own data (Core 0 99 %, GPU 25–28 %, no runnable worker threads) is consistent with a
  single-threaded game loop on both; therefore main-thread speed (LLVM AOT/dedup, json-fixes, hot-path patches)
  + GC tuning is the primary FPS route, and multicore is complementary (removing GC pauses, driver submit, and
  load phases).

### P3 — other ideas evaluated

| Idea | Verdict |
|---|---|
| Parse non-location root members in parallel | No: they are 0.7 % of bytes. |
| Parallel zlib inflate | No: zlib is sequential and inflates 84–105 KB → 3 MB in a small fraction of the 5.8 s; parallel parse is the win. |
| Level-2 split of `objects` pairs inside the Farm | **Yes, phase 2** (0.5–1.0 s more, §4.3). |
| Run `loadForNewGame` concurrently with JSON parse | Risky: depends on `whichFarm`/`year`/`dayOfMonth`/`currentSeason` parsed from the save and mutates global `Game1` state; prefetch (P2a) captures most of the gain safely. |
| Parallel `loadDataToLocations` loop 1 (`getLocationFromName`/`netObjects.Set`) | No without audit: shared lookups, `Game1.locations` creation. |
| Second MonoGame SpriteBatch on a worker (separate `GraphicsDevice` state) | No: one Vulkan queue/device state; DesktopVK single-device thread-safety unknown. |
| `Task.Run` for JSON slices instead of dedicated threads | Works on host, but Mono ThreadPool growth/injection delay and unknown placement make dedicated 0x3B threads pinned to Cores 1/2 deterministic (and the new native pin helper is 15 lines). |
| `nvk`/NetCore threads on Core 3 | Impossible (core mask 0x7). |

---

## 6. Files changed in `work/multicore`

| File | Change |
|---|---|
| `src/StardewMAPI.Nx.SaveSerialization/Runtime/SaveJsonParallel.cs` | new: slice scan, LPT partition, dedicated helper threads + Core 1/2 pin, ordered results, exception propagation. |
| `src/StardewMAPI.Nx.SaveSerialization/Runtime/JsonIn.cs` | `RawBuffer` property. |
| `src/StardewMAPI.Nx.SaveSerialization/Runtime/SaveJsonCodec.cs` | calls `Generated.SaveJsonGenerated.WarmupForParallel()` before `Read`. |
| `src/StardewMAPI.Nx.SaveSerialization/SaveJsonGenerator.cs` | root `locations` case → `SaveJsonParallel.ReadLocations(r, ReadLocation)`; emits `ReadLocation`; collects `SerializableDictionary<,>` types and emits `WarmupForParallel()`; embeds/copies the new runtime file. |
| `src/StardewMAPI.Nx.SaveSerialization/StardewMAPI.Nx.SaveSerialization.csproj` | embeds `Runtime/SaveJsonParallel.cs`. |
| `src/native/main.c` | `stmapi_sched_getcpu/thread_pin/thread_set_priority/thread_info`; startup log of main thread core/prio/mask. |
| `src/native/shared/core.{c,h}`, `src/native/aot_config.ini` | `[mono] env = KEY=VALUE;...` config option (documented, commented out) + free. |

Verification done here: generator + generated `net9.0` project build with 0 errors; host probe on both saves
(§4.2); `core.c`/`main.c` compile clean with the Release SDK headers
(`aarch64-none-elf-gcc -fsyntax-only`, same flags as `src/native/Makefile`). **Not done here:** full
AOT/link/NRO/NSP build and hardware/NeXium run (other agents build; `stage_aot.sh` picks up `SaveSerialization`
automatically, the generator must be re-run and `SaveSerialization.dll` staged as in the JSON-saves evidence
doc).

## 7. Next steps for the coordinator

1. **Build the branch** (`work/multicore`): regenerate `SaveSerialization.dll` (generator CLI or pipeline), AOT
   root + link as usual. Confirm ELF resolves `stmapi_thread_pin` (it is in `main.o`, pulled by the AOT object's
   direct P/Invoke).
2. **Hardware test 1 (parallel JSON):** in one build, A/B via `aot_config.ini` (or per-build):
   `env = STARDEWMAPI_JSON_WORKERS=0` → baseline; default (2) → parallel; optionally `=1`. Load the JSON save
   twice each; compare `save-timing: load.xml.deserialize.*`, check launcher log for
   `main thread core=0 prio=0x2C ideal_core=0 mask=0x7`, check `SMAPI-latest.txt` for errors; verify world/objects
   and re-saving/reloading.
3. **Hardware test 2 (GC):** `env = MONO_GC_PARAMS=nursery-size=16m,minor=simple-par` (then `32m`;
   add `,major=marksweep-conc-par`; try `mode=throughput`). Measure load phases + in-game FPS (same save/route in
   vegetation; median/min). Also log `Environment.ProcessorCount` if desired.
4. **Hardware test 3 (NVK submit thread):** `env = MESA_VK_ENABLE_SUBMIT_THREAD=1`; measure FPS in the same
   vegetation spot and stability; combine with 2 only if both help individually. `NVK_SWITCH_PERF_LOG=1` for the
   driver breakdown if it prints.
5. **Diagnostics for `newgame`/`locations`:** add the §5 P2 marks to `SaveTimingPass` and capture timings on one
   save load; then implement (a) prefetch or (b) parallel post-processing based on the split. Also add the
   `SaveSerializer.GetSerializer` lock to the json-saves area as belt-and-braces for parallel read.
6. **FPS:** feed the `work/fps-hotpaths` findings + LLVM AOT result together with the GC/submit-thread knobs; only
   if a device profile shows managed `SpriteBatch`/sort/vertex-gen or `MathF.Sin/Cos` as a large share invest in
   the command-buffer/worker design (P2 sketch). Reduce per-frame allocations first (they drive GC pauses on the
   main thread).
7. **Level-2 JSON split** (`objects` pairs) if the level-1 JSON phase is still > 2.5 s after json-fixes.

## 8. Evidence / scratch map

| Path | Content |
|---|---|
| `%TEMP%\opencode\json-hw1\launcher-20261222-002712.log`, `SMAPI-latest.txt`, `saves\` | hardware JSON-build run used for all timings; `werty_457568966` JSON save. |
| `%TEMP%\opencode\multicore\an.py`, `an2.py`, `save.json` | JSON composition analysis (top-level members, location sizes, LPT makespans). |
| `%TEMP%\opencode\multicore\jsonpar\` | first host prototype (`gen`, `test`; trace-enabled `SaveJsonParallel`). |
| `%TEMP%\opencode\multicore\gen2\`, `test2\` | generator output from the branch and the host probe binary used for the final seq/par checks. |
| `%TEMP%\opencode\multicore\decomp\` | `Object`, `Grass`, `HoeDirt` decompiled; `Game1.decompiled.cs` (also in `multicore\`), `SaveGame` in `save-perf\json-fixes-decomp`, `GameLocation` in `save-perf\json-impl\decomp`. |
| `%TEMP%\opencode\multicore\*.sh` | docker scripts for libnx/libvulkan disassembly, SGen symbol checks, native syntax check. |
| `terrabuilder-nx/docs/tmodloader-optimization-runbook.md` §4/Horizon facts; `docs/research/hw-defect-audio.md`; `docs/research/monogame-vulkan.md`; `docs/research/content-readers.md`; `docs/research/fps-counter.md`; `native/mgruntime/patches/sdl2-audio.patch` | prior evidence referenced above. |

---

## 9. Follow-up on `work/load-phase2` (based on `e4482cc`): v2 hardware sub-phases, diagnostic fixes, SMAPI reload cache, XNB LZX -> LZ4

Trigger: v2 NSP `7d53334f…` hardware log `%TEMP%\opencode\v2-hw1\launcher-20261222-031115.log` (includes the fast JSON
reader and the first `save-timing` sub-phase marks; NOT the parallel JSON merge). Reload 10.1–10.4 s, first load
14.8–15 s, save ~0.5–0.6 s, FPS avg 60 (44.3–68.4).

### 9.1 v2 sub-phase timings (ms)

| Phase | Reload | First load |
|---|---:|---:|
| `load.file.read` | 55 | 51 |
| `load.xml.deserialize` (JSON codec) | 3,999 | 4,986 |
| `load.newgame` total | 2,336 | 5,166 |
| — before `AddLocations` (`resetVariables` + `new Farm`) | 279 | 720 |
| — `load.newgame.addlocations` | **1,969** | **4,337** |
| — `PopulateCache` (incl. `AddDefaultBuildings` loop + `farm.onNewGame`) | 55 | 60 |
| — `setGraphicsForSeason` | 11 | 13 |
| `load.locations` total | 3,486 | 4,171 |
| — before/after `MigrateLostVillagers` | 287 + 61 | 333 + 68 |
| — `load.locations.characters` (`Utility.ForEachLocation` NPC pass) | **3,136** | **3,759** |
| `load.done` tail | 159 | 151 |

`load.newgame.pathcache.begin` is missing on the two save loads (`loadedGame=true`) but present on the third
(`loadedGame=false`) load. Root cause (confirmed in the patched IL): the begin mark was inserted before the
`PopulateCache` call without retargeting branches, and the `if (!loadedGame) AddNPCs();` join `brtrue` targeted the
call instruction, jumping over the mark. Fixed in `SaveTimingPass` (see 9.2).

### 9.2 `SaveTimingPass` fixes + finer marks (`src/StardewMAPI.Nx.GamePatcher/Patching/Passes/SaveTimingPass.cs`)

* `TryAddCallBoundary` begin marks now use `Retarget: true`: branches that target the call land on the begin mark
  (fixes the missing `load.newgame.pathcache.begin`; verified in the patched `Game1.loadForNewGame` IL:
  `brtrue IL_02d5` -> `IL_02d5: ldstr "load.newgame.pathcache.begin"`).
* `CommitMarkPoints` handles a `ret` that is also an exception-handler boundary (shared exit after try/catch, e.g.
  `NPC.reloadSprite`): instructions cannot be inserted before it without falling inside the handler region, so for
  void methods the boundary `ret` becomes `br <appended block>` and `ldstr; call Mark; ret` is appended at the end
  (the handler boundaries stay on the same instruction). Non-void boundary rets are refused as before.
* Inserted marks shift branch distances: every short branch in the edited method is widened to its long form before
  writing (Cecil does not expand `*.s`; the verifier caught a truncated offset on `GameLocation.loadObjects`).
* New diagnostic marks (still `--save-timing` only; labels repeat once per location (~84x) / per NPC (~40–60x) so
  pair consecutive begin/end lines by label for sums and outliers; expect ~2,000 extra log lines per load):
  * newgame/AddLocations: `load.newgame.farm` (`new Farm`), `gm.create` (`AddLocations` -> `CreateGameLocation`),
    `gm.create.type` (`Type.GetType`), `gm.create.reflect` (`Activator.CreateInstance`), `gm.create.new`
    (`new GameLocation`), `gm.ctor` (`GameLocation(string,string)`), `gm.ctor.reloadmap`, `gm.ctor.loadobjects`,
    `gm.loadmap`, `gm.loadmap.mapload` (`xTileContent.Load<Map>`), `gm.loadmap.season`,
    `gm.loadmap.tilesheets`, `gm.loadmap.lights`, `gm.season`, `gm.season.tilesheets`, `gm.loadobjects`,
    `gm.loadobjects.warps`, `gm.loadobjects.paths`, `gm.loadobjects.spawn`, `gm.loadobjects.doors`.
  * characters pass: `char.init` (`SaveGame.initializeCharacter`), `npc.reloadsprite`, `npc.reloaddata`,
    `npc.chooseappearance`, `npc.portraits`, `npc.sprites`, `npc.schedule`, `npc.schedraw`,
    `npc.seasondialogue`, `npc.currentdialogue`, `npc.specialschedule`, `npc.constructionanim`.
* Host verification: `apply --pass save-timing` on the real 1.6.15 `Stardew Valley.dll` -> `Applied, verified=True`
  (44 edits, 24 methods; `5,401,600` B) and `apply --json-saves --save-timing` -> `verified=True` (all default passes
  + json-saves + save-timing; `5,399,040` B). `dotnet test tests\StardewMAPI.Nx.GamePatcher.Tests` 173 passed.

### 9.3 `load.newgame.addlocations` (2.0–4.3 s) and `load.locations.characters` (3.1–3.8 s): what the code does

* `AddLocations` walks `Game1.locationData` and, for every entry with `CreateOnLoad` (~84), calls
  `CreateGameLocation(id, data)`: `Type.GetType(createData.Type)` + `Activator.CreateInstance(type, mapPath, id)`
  (or `new GameLocation(mapPath, id)`); the `GameLocation(mapPath, name)` ctor runs `reloadMap()` -> `loadMap()` and
  `loadObjects()`.
* `loadMap`: `getMapLoader().Load<Map>(mapPath)` (`Game1.xTileContent`, a `LocalizedContentManager`; `Maps/*.xnb`
  hold a `TideReader` payload = xTile binary format), `OnMapLoad`, `SortLayers`, `updateSeasonalTileSheets(map)`
  (for non-Desert outdoor maps: dispose tile sheets, switch `ImageSource` to `spring_/summer_/fall_/winter_`,
  `XnaDisplayDevice.LoadTileSheet` per sheet, `map.LoadTileSheets`), `map.LoadTileSheets(mapDisplayDevice)` again,
  water-tile scan over every map tile (`doesTileHaveProperty(i, j, "Water", "Back")`), `loadLights()` (full-map scan
  for indoor maps). `loadObjects`: `updateWarps`, `"Trees"` map property, `loadPathsLayerObjectsInArea(0,0,w,h)` over
  the whole Paths layer for outdoor maps, `spawnObjects()` when the `<Season>_Objects` map property exists
  (`Utility.CreateDaySaveRandom`, forage placement, `spawnWeedsAndStones` which consumes `Game1.random`), `updateDoors`.
  *Parallelisation note:* `spawnWeedsAndStones` uses the static `Game1.random` (and `spawnObjects` mutates
  `objects`/`terrainFeatures`), so constructing locations on worker threads would change world RNG/determinism;
  `AddLocations` must stay on one thread unless the `spawnObjects` part is separated. `xTileContent` is disposed and
  recreated in `Game1.ResetGameStateOnTitleScreen`, so every reload re-reads/re-parses all maps; reusing live xTile
  `Map` objects across loads is unsafe (gameplay mutates map tiles: `DayTiles`/`NightTiles` properties, `removeTile`).
* characters pass (`SaveGame.loadDataToLocations`): `Utility.ForEachLocation` -> per location with characters ->
  `SaveGame.initializeCharacter(npc, location)` (`currentLocation = location; reloadData()`: `GetData()`,
  `reloadDefaultLocation` -> `ReadNpcHomeData` -> `GameStateQuery.CheckConditions` per home entry, `translateName` ->
  `TokenParser.ParseText(GetDisplayName)`) and `npc.reloadSprite()` -> `ChooseAppearance()` (map `UniquePortrait`/
  `UniqueSprite` properties, `CharacterData.Appearance` selection with `GameStateQuery.CheckConditions` +
  `Utility.CreateDaySaveRandom`, `TryLoadPortraits` / `TryLoadSprites` -> `content.Load<Texture2D>`); because the
  task runs while `Game1.gameMode == 6`, `reloadSprite` continues: `faceDirection`, `TryLoadSchedule()`
  (`getMasterScheduleRawData` -> `Characters/schedules/<Name>` dictionary load; `parseMasterSchedule` evaluates
  MAIL/friendship/GOTO/season keys and builds `SchedulePathDescription` routes), `performSpecialScheduleChanges`
  (Pam / BusStop), `resetSeasonalDialogue`/`resetCurrentDialogue` (cheap), `updateConstructionAnimation` (Robin),
  `translateName`.
  No per-NPC logic is shared through the content manager in a thread-safe way: SMAPI's `GameContentManager` cache
  (`LoadedAssets`/`LocalizedAssetNames`) and the game's static `LocalizedContentManager.localizedAssetNames`,
  `GameStateQuery.ParseCache`, `TokenParser`, `Game1.random` (rain schedules) are plain dictionaries/statics; and the
  load task is itself one ThreadPool thread. Parallelising this pass needs those warmed/locked first; the new marks
  show whether the time is in `npc.schedule`/`npc.chooseappearance`/texture loads before attempting it.

### 9.4 SMAPI: return-to-title invalidation wipes the non-English reload cache (`external/Switch-Smapi` submodule)

v2 SMAPI log on return to title: `Invalidated 375 asset names (129 Maps, 80 Characters, 52 Data, 39 Portraits, 25
LooseSprites, 16 TileSheets, 15 Strings, 7 Fonts, ...)` + `Propagated 0 core assets.` Source
(`upstream/SMAPI/src/SMAPI/Framework/ContentCoordinator.cs::OnReturningToTitleScreen`): when the language is not
English (the user runs `ru-RU`), SMAPI invalidates every `GameContentManager` cache entry because the game clears
its static `LocalizedContentManager.localizedAssetNames` on return to title (guards a mod-load-op localized-key edge
case). `ContentCoordinator.InvalidateCache` keeps `Texture2D` entries in cache (`if (asset is not Texture2D)`) but
removes dictionaries/objects, so the next reload re-reads Maps, `Characters/schedules/*`, `Data/*`, `Strings/*` ...
from XNB. (Textures were already cached; the characters pass still costs ~3.1 s on reload, so most of it is the
per-NPC logic above plus schedule/Data/Strings loads, not texture uploads.)

Branch change (submodule `upstream/SMAPI/src/SMAPI/Framework/ContentCoordinator.cs`): invalidate only entries that
can actually go stale — `WasAssetLoadedWithModEdits(asset)` or managed asset keys (`TryParseManagedAssetKey`).
Plain game assets are deterministic from `ContentHashes.json` + locale, and in this port's `SMAPI_NO_JIT` build
`BaseContentManager.RawLoad` serves cache hits straight from `LoadedAssets` (no base `LoadRaw` localized-key lookup
that the upstream comment is about; the original full invalidation is still required for a desktop non-NO_JIT
build). Builds clean with `-p:SMAPI_NO_JIT=true` (`StardewModdingAPI.dll` 1,040,384 B). Expected gain: modest on
reload (~0.3–0.8 s: skips ~100 small XNB reads, e.g. 28 schedules + 4 dialogue + 52 Data + 15 Strings; Maps are
unaffected because `xTileContent` is recreated anyway). Risk: mods no longer get `OnAssetsInvalidated` for plain
assets on return to title (SMAPI-internal behaviour change); needs submodule commit + gitlink update and merge with
the submodule's `main` (461070a).

### 9.5 XNB LZX compression is a major hidden cost — offline LZX -> LZ4 transcode (implemented)

All Stardew desktop XNB files are **LZX** compressed (`flags 0x81`). MonoGame's `LzxDecoderStream` allocates a
`new LzxDecoder(16)` (four Huffman tables) + a `MemoryStream(decompressedSize)` per asset and runs the managed LZX
bit decoder. The 373 assets SMAPI listed for one save are 5.28 MB on disk but **106.0 MB decompressed** (~20x; Maps
129 files 1.97 MB -> 33.0 MB, LooseSprites 1.08 -> 28.6 MB, TileSheets 0.39 -> 16.1 MB, Characters 0.37 -> 16.1 MB,
Portraits 0.13 -> 4.2 MB, Data/Strings ~1.6 MB). Whole Content: 3,541 LZX XNB, 60 MB -> 899 MB decompressed.

Host measurements (CoreCLR, 373-asset set, `%TEMP%\opencode\multicore\lp2\lzxbench` + `verify`, 3 iterations):
* MonoGame `LzxDecoder` block loop: 145 ms (730 MB/s decompressed), 106 MB of MemoryStream allocations + 373 decoder
  allocations per pass.
* MonoGame `Lz4DecoderStream` on the transcoded files: **84 ms (1,260 MB/s), 1.73x faster**, 64 KB window buffer
  per asset; on the Switch AOT C# the gap should be larger (LZX bit/Huffman code is much slower than LZ4 copies;
  ROM data suggests Switch LZX is ~15–25x slower than host, i.e. ~2–4 s for all 373 assets on first load and
  ~0.6–1.2 s for the reload maps — the hardware A/B will confirm).

Implemented on the branch:
* `src/StardewMAPI.Nx.Xnb/XnbLz4Transcoder.cs`: `ToLz4(byte[])` — decompresses LZX/LZ4 via the existing
  `XnbPayloadDecompressor`, recompresses the payload as one raw LZ4 block (hash-table LZ4 block encoder, 64 KB
  window, last-5-literals rule) and writes a normal XNB header with flag `0x40` (or flagless/uncompressed when LZ4
  would be larger). Reader table/payload are untouched; `ContentManager.ReadAsset` already selects
  `Lz4DecoderStream` from the flag, no runtime change.
* `xnb-scan lz4 <content-dir> [--apply] [--categories <name,...>]` (CLI; dry run by default): on the 370 compressed
  files of the save-load set: **5.28 MB -> 19.32 MB (+14.0 MB)**; whole Content dry run: 60.0 MB -> 212.9 MB
  (+153 MB); recommended hot categories (exclude `Fonts` +43 MB and `Minigames` +6.5 MB) ~+100 MB for all locales,
  or restrict to the 373 save-load assets (+14 MB).
* Host parity: all **373/373** transcoded files decode identically with MonoGame's real `Lz4DecoderStream` class
  compared to the original LZX payload; 7 new unit tests (`XnbLz4TranscoderTests` + CLI test), `Xnb.Tests` 77 pass.
* `stage_package.sh` and `stage_nsp.sh`: new opt-in `--lz4-xnb` (after all Content overlays, before size/count
  checks), `--lz4-xnb-categories LIST`, `--xnb-cli PATH`, `--dotnet PATH`. Default off. Caveat: if SMAPI
  `CheckContentIntegrity` were enabled, it would compare MD5 hashes from `ContentHashes.json` against the files
  (the port runs with `CheckContentIntegrity: False`, as in the v2 log; names in the manifest stay valid).

### 9.6 Expected combined effect & next hardware test plan

Reload 10.1 s (v2) = JSON 4.0 + newgame 2.34 + characters 3.49 + read/tail 0.2. With the changes already in main
(parallel JSON) + this branch:
* parallel JSON: 4.0 -> ~2.3–2.8 s (measured host non-GC scaling; A/B `STARDEWMAPI_JSON_WORKERS=0` vs 2);
* `--lz4-xnb` (Maps, Characters, Portraits, TileSheets, LooseSprites, Data, Strings, Buildings, Animals,
  TerrainFeatures or the 373-file set): LZX share of reload AddLocations (~0.6–1.2 s estimate) -> LZ4 (~0.3–0.5 s);
  first load additionally skips the big texture LooseSprites/TileSheets/Portraits/Characters decodes (~1–2 s);
* SMAPI narrowed invalidation: ~0.3–0.8 s off characters on reload (non-English); zero on first load.
Estimated reload after this branch alone + parallel JSON: **~6.5–8 s** (from 10.1 s); first load ~12–13.5 s (from
14.8 s), before any parallelisation of the remaining per-NPC logic. The characters pass on reload is then dominated
by schedule parsing/appearance logic; the new `npc.*` marks will split it and decide whether the next step is a
pre-warmed parallel NPC pass (needs locks around SMAPI cache / `LocalizedAssetNames` / `GameStateQuery.ParseCache`
or sequential pre-warm on the caller thread) or targeted caching/IL patches.

Hardware test order:
1. Build with `--save-timing` + `--lz4-xnb` (try `--lz4-xnb-categories Maps,Characters,Portraits,TileSheets,LooseSprites,Data,Strings,Buildings,Animals,TerrainFeatures` or the default all; sizes above).
2. Load a JSON save twice; compare `load.newgame.addlocations`, `load.locations.characters`, `load.xml.deserialize`
   and read the new per-location / per-NPC marks (sum pairs, look for outlier locations/NPCs and for
   `gm.loadmap.mapload` vs `gm.spawn` vs `npc.schedule` vs `npc.chooseappearance`).
3. A/B `STARDEWMAPI_JSON_WORKERS=0` vs default (parallel JSON parity already verified by the coordinator).
4. GC/NVK knobs via `[mono] env` (unchanged from section 5): first `MONO_GC_PARAMS=nursery-size=16m,minor=simple-par`,
   then `nursery-size=32m`, `,major=marksweep-conc-par`, `mode=throughput`; then `MESA_VK_ENABLE_SUBMIT_THREAD=1`.
5. `SaveSerializer.GetSerializer` lock: not added in this branch (`WarmupForParallel` covers every
   `SerializableDictionary<,>` type in the generated reader graph); a cheap belt-and-braces follow-up is a
   `Monitor.Enter/Exit(_serializerLookup)` edit in `JsonSavesPass` if mod-generated cctors ever call it in parallel.

Scratch/evidence for this follow-up: `%TEMP%\opencode\multicore\lp2\` (`assets.txt` 373-file list, `lzxbench\`
host LZX timing, `hot\` transcoded copies, `verify\` MonoGame-`Lz4DecoderStream` parity + LZX/LZ4 benchmark,
`out1\`/`out2\` patched game DLLs + `report1.json`/`report2.json`, `Game1.patched.il`).
