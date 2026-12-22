# Asset-load performance: XNB prefetch + decompressed-payload cache for `addlocations` / `characters`

**Status:** implemented on branch `work/asset-load-perf` (based on `main` @ `02af8b6`), host-verified
(compat MonoGame + ContentReaders rebuilt, harness `verify` PASS, ContentReaders tests 64/64). No full
AOT/NSP build and no hardware run in this task — the on-device A/B is one flag
(`STARDEWMAPI_XNB_PREFETCH=0`) away in the same binary.

**Scope:** the managed content pipeline only — `ContentManager` / `ContentReaders` /
`ContentManager.GetContentReaderFromXnb` / the XNB compression path — plus what
`load.newgame.addlocations` and `load.locations.characters` actually request. Game-side loop splitting,
`SaveTimingPass` marks, offline `--lz4-xnb` transcoding (`XnbLz4Transcoder`) and SMAPI cache narrowing are
other branches already on `main`; this change is complementary to them (see §7).

---

## 1. Bottom line

1. `load.newgame.addlocations` (first load 4.34 s, reload 1.97 s) and `load.locations.characters`
   (first 3.76 s, reload 3.14 s) hold **two different kinds of cost**:
   * **Cold XNB work (first load only):** decompressing + allocating **~40 MB of XNB payloads**
     (28.0 MB of tilesheet textures, 7.6 MB of NPC sprite/portrait textures, 4.2 MB of maps) — this is the
     **2.37 s** first-vs-reload delta in `addlocations` plus **0.62 s** in `characters` (textures stay
     cached in `Game1.content` across reloads; SMAPI never invalidates `Texture2D`).
   * **Work repeated on every load:** `Game1.ResetGameStateOnTitleScreen` disposes and recreates
     `xTileContent`, so all **80 location maps (3.1–4.2 MB decompressed) are re-decoded from LZX + parsed
     from Tbin on every load**. The remaining reload time is game logic (map `loadObjects`/water scan/
     lights in `AddLocations`; schedule parsing + A* pathfinding for 40 NPCs in `characters`), not asset
     I/O.
2. **Implemented:** `Microsoft.Xna.Framework.Content.XnbPrefetch` in compat `MonoGame.Framework.dll`
   (new patch `native/monogame-compat/patches/monogame-asset-load.patch`):
   a single background thread warms the exact asset set of a save load — maps, then the tilesheets the
   decompressed maps reference (extracted with a tiny read-only Tbin header scan), then NPC sprites and
   portraits — **file read → XNB header → LZX/LZ4 decode → decompressed payload bytes**, entirely off the
   loading thread and without touching `GraphicsDevice`, `ContentManager` or game state.
   `ContentManager.GetContentReaderFromXnb` checks the payload cache before creating a decompressor
   stream; a ready payload of the declared size is served as a read-only `MemoryStream` and the decode is
   skipped. Map payloads (~4 MB) are retained across loads; texture payloads are released on consumption.
3. **Wiring is automatic:** the generated `ContentReaderRegistration.Register()` (already injected into
   `Game1..ctor()` by the `register-baked-content-readers` pass) now calls `LoadPrefetch.Start()`, which
   waits for `Game1.LoadContent` to populate `Game1.locationData` / `Game1.characterData` and then calls
   `XnbPrefetch.ScheduleContentLoad(root, maps, sprites+portraits, locale)`. **No new GamePatcher pass, no
   new assembly reference, no IL edit.**
4. **Safety:** decompressed bytes are identical to MonoGame's `LzxDecoderStream` output (verified
   byte-for-byte on 240 real XNBs); SMAPI load operations/edits still run on the decoded bytes exactly as
   before (payload reuse happens inside `ContentManager.GetContentReaderFromXnb`, i.e. at `RawLoad` level);
   any size mismatch, missing file, uncompressed XNB or prefetch fault falls back to the normal path.
   Kill switch `STARDEWMAPI_XNB_PREFETCH=0`; memory budget `STARDEWMAPI_XNB_CACHE_MB` (default 16 MiB).
5. **Expected hardware effect (estimate, to confirm in §9):** the ~2 s of cold XNB decode moves to a free
   core at the title screen (overlapping the title screen and, if the player loads immediately, the JSON
   parse window) and map decode is skipped on every reload. First load: roughly **−0.8 to −2.0 s**
   depending on the Switch LZX throughput (measured host decode is ~330 MB/s; at 15–25 MB/s on AOT ARM the
   same 40 MB is 1.6–2.6 s). Reload: **−0.2 to −0.5 s** (map LZX share of `addlocations`). On a build
   with `--lz4-xnb` LZ4-transcoded content the decode share is ~1.7× smaller, so the gain shrinks
   proportionally but the prefetch still removes the decode and the file reads from the load thread.
   On-device log line `xnb-prefetch: jobs=… decoded=… hitsRetained=… retainedKB=…` quantifies each run.

---

## 2. Hardware evidence this started from (v2 NSP, Release SDK, LLVM+dedup, ru-RU, spring 27 Y1)

From `%TEMP%\opencode\v2-hw1\launcher-20261222-031115.log` (`save-timing:` marks, log-phase2 build):

| phase | first load | reload | first − reload |
|---|---:|---:|---:|
| JSON deserialize (`load.xml.deserialize.*`) | 4.99 s | 4.00 s | 0.99 s |
| `load.newgame.*` | 5.17 s | 2.34 s | 2.83 s |
| — `load.newgame.addlocations.*` (`Game1.AddLocations`) | **4.34 s** | **1.97 s** | **2.37 s** |
| `load.locations.*` | 4.17 s | 3.49 s | 0.68 s |
| — `load.locations.characters.*` (`Utility.ForEachLocation` → `initializeCharacter` + `reloadSprite`) | **3.76 s** | **3.14 s** | **0.62 s** |
| total `getLoadEnumerator` | 14.8 s | 10.1 s | 4.7 s |

Also: `Instance_LoadContent()` at boot = 3.88 s, `EnsureManifestInitialized` = 52 ms. The save
(`Deepland_457105222`, 83 locations) has **40 characters** (39 `NPC` + 1 pet; 39 unique names) — the
`characters` phase is ~80 ms per NPC, so most of it is *not* XNB loading (see §3.4).

---

## 3. What the two phases request (host analysis with real PC content)

Harness: `tools/asset-load-bench/` (`analyze`, `verify`, `bench`, `decode-bench`), real
`...\Stardew Valley\Content` (3,550 XNB, 59.97 MB compressed → 898.7 MB decompressed), compat
`MonoGame.Framework.dll` + regenerated `ContentReaders.dll`, no GPU needed.

### 3.1 `Game1.loadForNewGame` → `AddLocations`

Decompiled 1.6.15 flow: `loadForNewGame` sets `season = Spring` **before** building locations →
`new Farm("Maps\\" + Farm.getMapNameFromTypeInt(whichFarm), "Farm")` → `AddLocations()` creates the
**79 `Data/Locations` entries with `CreateOnLoad`** (each `new GameLocation(mapPath, name)` →
`reloadMap()` → `loadMap()` → `getMapLoader().Load<Map>()` on **`xTileContent`**, `updateSeasonalTileSheets`,
`map.LoadTileSheets(Game1.mapDisplayDevice)` which loads `Texture2D`s through **`Game1.content`**
(`XnaDisplayDevice.LoadTileSheet`), water-tile scan, `loadLights()`, `loadObjects()`).

`tools/asset-load-bench analyze` (quiet host):

| item | value |
|---|---|
| maps requested by `loadForNewGame` | 86 assets (79 `CreateOnLoad` + 7 built-in farm maps; 80 per load), 361 KB compressed → **4.16 MB decompressed** (`Game1.loadForNewGame` always requests the authored `spring_*` sheets; the actual-season sheets of a non-spring save load later in `Game1.setGraphicsForSeason(onLoad: true)` after `loadDataToLocations`, outside `addlocations`) |
| tilesheets | **48 distinct assets**, **246 `LoadTileSheet` calls** → 198 duplicate calls are `ContentManager` cache hits; 1.60 MB compressed → **28.03 MB decompressed** |
| most requested tilesheets | `Maps\paths` ×77 (65 KB), `Maps\townInterior` ×31 (2.23 MB), `Maps\townInterior_2` ×23 (1.34 MB), `Maps\spring_outdoorsTileSheet` ×16 (2.02 MB), `Maps\spring_outdoorsTileSheet2` ×15 (1.15 MB), `Maps\island_tilesheet_1` ×8 (2.13 MB) |
| host `Load<Map>` (80–86 maps, fresh `ContentManager` each) | 150–290 ms per round; LZX decode of all maps 20–50 ms, remainder = `TideReader` `ReadBytes` copy + xTile `TbinFormat.Load` |
| host LZX decode of the 48 tilesheets (28 MB out) | 98 ms (~285 MB/s; CoreCLR x64) |

### 3.2 `SaveGame.loadDataToLocations` → `Utility.ForEachLocation` (`characters` mark)

Per NPC: `initializeCharacter` (`currentLocation`, `reloadData`, `reloadDefaultLocation`, `translateName`)
then `NPC.reloadSprite()` → `ChooseAppearance()`: loads **one** `Characters\<TextureName>` sprite and
**one** `Portraits\<TextureName>` texture (`AnimatedSprite.LoadTexture` → `Game1.content.Load<Texture2D>`;
skipped when the NPC's existing `Sprite.spriteTexture` is already that asset, which on reload is true
because the textures are still in `Game1.content`'s cache), `GameStateQuery.CheckConditions` for
`Appearance` entries, then (because `Game1.gameMode == 6`) `TryLoadSchedule()` (schedule XNB
`Characters\schedules\<Name>` + `parseMasterScheduleImpl` → `pathfindToNextScheduleLocation` →
`PathFindController.findPathForNPCSchedules` A* per schedule leg), `performSpecialScheduleChanges`,
`resetCurrentDialogue`, `updateConstructionAnimation`, `translateName`.

| item | value |
|---|---|
| save characters | 40 instances / 39 unique names (39 NPC + 1 pet) |
| default texture assets (sprites + portraits) | 76 assets, 259 KB compressed → **6.87 MB decompressed** (all present) |
| all `Data/Characters` sprites/portraits present on disk | 90 assets, 287 KB compressed → **7.57 MB decompressed** (includes seasonal/Joja/beach appearance variants that `ChooseAppearance` only loads when conditions match) |
| schedule XNBs | 29 files, 21 KB compressed → 63 KB decompressed |
| host LZX decode of the 90 character assets | 27 ms |

### 3.3 Decode cost distribution (host, `decode-bench`)

All 223 compressed assets of the prefetch set (86 maps + 48 tilesheets + 90 sprites/portraits minus the
6 missing + 1 uncompressed; **2.25 MB compressed → 39.75 MB decompressed**): reference
`LzxDecoderStream`-style decode 54–99 ms, `XnbPrefetch.DecodeXnbPayload` 53–99 ms (same LZX decoder and
chunk framing; the prefetch decoder writes straight into a `byte[]`-backed `MemoryStream`, no extra copy).
Host variance is 2× between runs on the shared machine; the ratio is 1.0 as expected. Tilesheet data
decompresses much faster per byte (~300 MB/s) than map Tbin payloads (~60 MB/s).

### 3.4 Why caching does not already eliminate this, and what is repeated

* **`xTileContent` is recreated on every return to title** (`Game1.ResetGameStateOnTitleScreen`:
  `game1.xTileContent.Dispose(); game1.xTileContent = CreateContentManager(...)`), so **all maps are
  re-decoded and re-parsed on every load** (the reload `addlocations` 1.97 s includes this; ~3.1–4.2 MB
  LZX + Tbin parse of 80 maps).
* **`Game1.content` is not unloaded on return to title**; SMAPI's `ContentCoordinator.OnReturningToTitleScreen`
  invalidates only non-`Texture2D` assets, so tilesheet / character / portrait textures decoded on the
  first load stay in the cache (`Texture2D` instances are reused; `LoadTileSheet` duplicate calls are
  cheap dictionary hits). This is exactly the 2.37 s + 0.62 s first-vs-reload delta.
* Localized lookup: in ru-RU, SMAPI resolves e.g. `Maps\spring_outdoorsTileSheet` →
  `Maps/spring_outdoorsTileSheet.ru-RU` (10–20 localized tilesheets exist in `Content/Maps`), then
  `<asset>_international`, then the base asset. Any prefetch must resolve the same way.
* `BakedTexture2DReader` (ContentReaders) copies each payload once (`input.Read` into a fresh `byte[]`)
  before `Texture2D.SetData` → native staging copy; GPU upload is `MGG_Texture_Create` (one blocking
  queue submit + fence wait per texture for the layout transition) + `MGG_Texture_SetData` (VMA staging
  buffer + copy + submit per level). That part is only measurable on hardware.

---

## 4. Implemented: `XnbPrefetch` (compat MonoGame) + `LoadPrefetch` (ContentReaders)

### 4.1 Files

| file | change |
|---|---|
| `native/monogame-compat/patches/monogame-asset-load.patch` (new, 44.8 KB) | new `MonoGame.Framework/Content/XnbPrefetch.cs` (~1000 lines, public static class) + 10-line hook in `MonoGame.Framework/Content/ContentManager.cs::GetContentReaderFromXnb` |
| `native/monogame-compat/build.sh` | applies `patches/monogame-asset-load.patch` after the switch/compat/hotpath patches (hash includes it) |
| `src/StardewMAPI.Nx.ContentReaders/Internal/GeneratedSourceWriter.cs` | generated `ContentReaderRegistration.Register()` ends with `try { global::<ns>.LoadPrefetch.Start(); } catch { }`; emits `public static class LoadPrefetch` (list builder) |
| `tests/StardewMAPI.Nx.ContentReaders.Tests/ContentReadersGeneratorTests.cs` | asserts `LoadPrefetch` class, `Start()` call in `Register()`, `ScheduleContentLoad(` emission |
| `tools/asset-load-bench/` (new) | host harness (`analyze`, `verify`, `bench`, `decode-bench`, `stats`) + README |
| `docs/research/asset-load-perf.md` | this report |

### 4.2 How it works

**ContentReaders `LoadPrefetch.Start()`** (called once from `Register()` in `Game1..ctor()`, returns
immediately):
1. If `XnbPrefetch.IsEnabled` is false → no thread.
2. Spawns a background thread that polls `Game1.content`, `Game1.locationData`, `Game1.characterData`
   every 25 ms (max 60 s) until `Game1.LoadContent` has populated them (i.e. title screen content is
   loaded).
3. Builds the asset list from game data: `"Maps\\" + Farm.getMapNameFromTypeInt(0..6)` (7 built-in farm
   maps, because `whichFarm` is only known after the save header is read) + every
   `Game1.locationData[*].CreateOnLoad.MapPath`; and for every `Game1.characterData` entry
   `Characters\<TextureName>` + `Portraits\<TextureName>`. Passes `Game1.content.RootDirectory` and
   `LocalizedContentManager.CurrentLanguageString` (locale).
4. `XnbPrefetch.ScheduleContentLoad(root, maps, extras, locale)` queues jobs and starts the `XnbPrefetch`
   worker thread.

**Worker thread** (one normal-priority 0x3B thread; on Switch it runs on an idle core 1/2 because the main
thread is 0x2C and the title screen is idle; no pinning P/Invoke needed):
* Map jobs: `File.ReadAllBytes` → validate XNB header (`XNB`, v4/v5, LZX `0x80` or LZ4 `0x40`) → decode
  into a new `byte[]` (chunk framing identical to `LzxDecoderStream`, or `Lz4DecoderStream` for LZ4) →
  publish the payload (`Ready`) → scan the `xTile.Pipeline.TideReader` payload (XNB reader table +
  `"tBIN10"` header up to the tilesheet table, ~45 µs/map on host) to get `TileSheet.ImageSource` values →
  flatten them like `Map.FlattenTileSheetPaths` (`Maps\Farm` + `spring_outdoorsTileSheet` →
  `Maps/spring_outdoorsTileSheet`) → enqueue tilesheet jobs.
* Tilesheet and extra jobs: resolve the localized name with SMAPI's precedence (`<asset>.<locale>` file
  exists → `<asset>_international` exists → base), decode, publish. Uncompressed XNBs and files that do
  not exist (e.g. `Data/Characters` entries whose sprites live in event sheets) are counted as `skipped`.
* Entry states: `Queued → Decoding → Ready` (or `Failed`/`Claimed`); bookkeeping under one lock, I/O and
  decode outside it. Payloads are immutable once published.
* When the queue drains, one diagnostic line is printed to stdout → launcher log (unless
  `STARDEWMAPI_XNB_PREFETCH_LOG=0`):
  `xnb-prefetch: jobs=230 decoded=223 failed=0 skipped=7 tilesheets=246 bytesIn=2245277 bytesOut=39754197 decodeMs=119 batchMs=123 hitsRetained=0 hitsConsumed=0 waits=0 claimed=0 misses=0 sizeMismatch=0 retainedKB=4057`

**Loading thread** (`ContentManager.GetContentReaderFromXnb`, all content managers incl. `xTileContent`
and SMAPI's `GameContentManager.RawLoad` → `ReadAsset`):
* After reading the XNB header it calls `XnbPrefetch.TakeDecompressed(RootDirectory, assetName, decompressedSize)`.
  Fast path when disabled / cache empty: one static bool + `Volatile.Read(entryCount)`.
* `Ready` + size matches → `new MemoryStream(payload, 0, len, writable:false)`; no `LzxDecoderStream`
  or `Lz4DecoderStream` is created.
* `Decoding` → waits (≤10 s) for that asset (already in flight; avoids decoding twice).
* `Queued` → **claims** the entry (`Claimed`, removed from the table) and returns `null`; the loader
  decodes that asset itself with the normal path instead of waiting behind the queue. The worker drops
  the result when it reaches a claimed job (no wasted wait, no duplicate cache entry).
* `Payload.Length != decompressedSize` → entry dropped, normal path (asset on disk differs from what was
  prefetched, e.g. patched XNB).
* Retention: map payloads stay in the table after use (`Keep = isMap`, FIFO-trimmed to the
  `STARDEWMAPI_XNB_CACHE_MB` budget, default 16 MiB; maps are ~4 MiB) → **reloads hit `hitsRetained` for
  all 80 maps**. Tilesheet/character payloads are removed when consumed (`hitsConsumed`) — their
  `Texture2D` stays cached in `Game1.content` anyway, so keeping ~36 MB of payloads would only waste RAM.

### 4.3 Why it is safe with SMAPI / mods / determinism

* The cache sits below SMAPI: `GameContentManager.LoadExact` still checks SMAPI's cache, runs mod load
  operations and editors, and only `RawLoad` → `ContentManager.ReadAsset` → `GetContentReaderFromXnb`
  touches `XnbPrefetch`. A mod replacing an asset through a load operation never reaches `RawLoad`; a mod
  editing a map/texture edits the same object as before. The payload bytes are the XNB payload that the
  built-in `TideReader`/`BakedTexture2DReader`/generic readers would have read from `LzxDecoderStream`.
* Disabling the feature (`STARDEWMAPI_XNB_PREFETCH=0`, read once at static init) restores the pre-patch
  code path exactly (the `TakeDecompressed` call returns `null`; the worker/list threads are never
  started; the register call in ContentReaders is a no-op).
* No game state is read on the worker; `Game1.locationData` / `characterData` are read only after the
  static fields are assigned by `LoadContent`; any exception in the list builder or worker is swallowed.
* No new `[DllImport]`, no new assembly reference, no GamePatcher pass; `ContentReaders.dll` is still the
  same trim/AOT root (new methods are small: list building + thread start; the worker lives in the compat
  DLL, which is already AOT-compiled).
* Stale-mix hazard: the regenerated `ContentReaders.dll` calls `XnbPrefetch.IsEnabled` /
  `ScheduleContentLoad` and the compat `ContentManager` calls `TakeDecompressed` — an old compat DLL
  without `XnbPrefetch` will fail AOT/link (missing methods) rather than misbehave at runtime, so both
  artifacts must be updated together (§8).

---

## 5. Host verification & benchmarks

All from `tools/asset-load-bench` (see its README for the `libs\` setup). Numbers are CoreCLR x64 on the
shared desktop host (noisy, 2× run-to-run); they validate correctness, hit rates and the relative shares,
not Switch timings.

### 5.1 Correctness (`verify`) — PASS

```
maps=86 scanFailures=0 sheetMismatch=0 sheetsFromScan=48 sheetsFromLoad=48
payloadCompare: assets=247 equal=240 uncompressed=1 missing=6 mismatches=0 bytesOut=63048086
RESULT: PASS
```

* For all 86 maps the Tbin header scan's flattened tilesheet names equal the tilesheets of the real
  `xTile.Map` loaded through `ContentManager` (48 distinct sheets, 0 mismatches).
* Byte-for-byte payload comparison of `XnbPrefetch.DecodeXnbPayload` against a reference
  `LzxDecoderStream`-style decode (chunk framing + MonoGame's internal `LzxDecoder` via reflection) over
  every asset of the prefetch set plus localized ru-RU / `_international` / de-DE / ja-JP variants present
  on disk: 240 compressed assets equal, 0 mismatches, 63 MB of output; 1 uncompressed asset correctly
  yields no payload; 6 assets do not exist on disk (skipped by the worker).
* Map loads with prefetch on vs off produce the same structural hash
  (`77D5D9AA14B2193F` over tilesheet ids/sources/sizes + layer ids/sizes for all 86 maps).

### 5.2 Prefetch worker (`bench`, prefetch enabled)

```
prefetch enabled: True
xnb-prefetch: jobs=230 decoded=223 failed=0 skipped=7 tilesheets=246 bytesIn=2245277 bytesOut=39754197 decodeMs=119 batchMs=123 ... retainedKB=4057
prefetch: started=True idle=True wall=123.7ms
maps=86 load r1=132.3ms r2=106.0ms r3=141.0ms structuralHash=77D5D9AA14B2193F
xnb-prefetch: ... hitsRetained=258 hitsConsumed=0 waits=0 claimed=0 misses=0 sizeMismatch=0 retainedKB=4057
```

Second run: worker wall 128.6 ms, `r1=129.7 r2=104.9 r3=162.5`, `hitsRetained=258` (= 86 maps × 3
rounds, 100 %). Baseline (`STARDEWMAPI_XNB_PREFETCH=0`):

```
prefetch enabled: False
maps=86 load r1=136.5ms r2=154.0ms r3=149.1ms structuralHash=77D5D9AA14B2193F
xnb-prefetch: jobs=0 decoded=0 ... (all counters 0)
```

So on host the retained map payloads remove ~25–35 ms per map-load round (the LZX share of map loading);
the larger win is moving the 39.75 MB of tile/texture decoding (98 ms sheets + 27 ms chars + map decode on
this host) off the loading thread before the load starts.

### 5.3 Tests

```text
dotnet test tests\StardewMAPI.Nx.ContentReaders.Tests -c Release
Пройден!  : не пройдено 0, пройдено 64, пропущено 0, всего 64
```

(`Generate_MapsEveryReaderFamily_AndWritesSourceAndProject` now also asserts the generated
`LoadPrefetch` type, the `LoadPrefetch.Start();` call in `Register()` and the
`XnbPrefetch.ScheduleContentLoad(` call. Note: this test's `DoesNotContain("\r\n")` check fails on a
Windows checkout with `core.autocrlf=true` even on unmodified `main` because raw string literals inherit
CRLF; the repo's LF checkout passes.)

Generated artifact: `ContentReaders.dll` **178,688 B**, SHA-256
**`4002a415a87ecfbfbc8f6f97c3a5e95813dc77101e69e3256cde76420869419e`** (333 reader strings, 323
registered / 10 pre-registered / 0 unmapped — identical mapping to the previous generator, plus
`LoadPrefetch`; deterministic across two runs).

Compat artifact (built in the pinned Docker image): `out/MonoGame.Framework.dll` **779,776 B**, SHA-256
**`ae254cc7bd65a6de2c359cf19de0551e46beaf48239979d83cafc34b8291f7a7`** (0 errors, 29 upstream
warnings; hashes are path-dependent for MonoGame compat builds, size is 512 B above the pre-patch DLL
because of the new type).

---

## 6. Expected effect on hardware (to be measured with §9)

Assumptions: Switch AArch64 AOT managed LZX throughput in the range 15–30 MB/s (host is ~330 MB/s, but
host LZX numbers are dominated by fast memcpy/matches; the hardware first-vs-reload deltas of 2.37 s /
0.62 s bound the whole cold decode + texture upload + first-use cost).

| phase | baseline (v2-hw1) | expected with prefetch | why |
|---|---:|---:|---|
| first load `addlocations` | 4.34 s | 4.34 s − (decode of 28 MB sheets, 0.9–1.9 s) ≈ **2.4–3.4 s** | sheet LZX done at title screen on Core 1/2; Tbin parse, texture create/upload, `loadObjects` unchanged |
| first load `characters` | 3.76 s | 3.76 s − (decode of 6.9–7.6 MB sprites/portraits, 0.25–0.5 s) ≈ **3.2–3.5 s** | NPC textures decoded in background; per-NPC logic/pathfinding unchanged |
| reload `addlocations` | 1.97 s | 1.97 s − (map LZX, ~0.2–0.5 s) ≈ **1.5–1.8 s** | retained map payloads (`hitsRetained`, 80/80) skip LZX; Tbin parse ~unchanged |
| reload `characters` | 3.14 s | ≈ unchanged (0 s) | already cache hits for textures; schedule parsing/pathfinding dominates |

Total expected: **first load −1.2 to −2.4 s**, **reload −0.2 to −0.5 s**, plus 4 MB retained RAM
(peak +~36 MB transient from title screen until the first save load completes: 39.75 MB decoded payloads,
of which only the 4 MB of maps are kept). If the player loads a save immediately after the title screen
appears, the worker overlaps the 4–5 s JSON parse instead of finishing beforehand — the same total work
still moves off the loading thread. On a `--lz4-xnb` build, the LZX terms shrink ~1.7× (the worker still
handles LZ4 payloads and removes file reads + decode from the load thread; map payloads are still
retained).

---

## 7. Alignment with the other branches already on `main`

* **`--lz4-xnb` / `XnbLz4Transcoder` (offline LZX→LZ4 transcode, merged):** orthogonal input transform.
  `XnbPrefetch.DecodeXnbPayload` handles both `0x80` (LZX) and `0x40` (LZ4, via the same
  `Lz4DecoderStream` the runtime uses), and `ContentManager.GetContentReaderFromXnb` asks the cache for
  both. With LZ4-transcoded content the decode share is smaller, so the expected prefetch delta is
  smaller; the cache/claim/fallback logic and the retained map payloads work unchanged. Recommended
  order if both are enabled: `--lz4-xnb` first (reduces the decode cost everywhere), then this prefetch
  (removes what is left from the load thread).
* **SMAPI cache narrowing on title return:** reduces SMAPI-side invalidation/coverage work; it does not
  stop `xTileContent` from being recreated (`Game1.ResetGameStateOnTitleScreen`) and maps from being
  re-decoded, which is what `XnbPrefetch` retains. SMAPI's `OnReturningToTitleScreen` invalidation only
  removes non-`Texture2D` entries from SMAPI's cache; the XnbPrefetch payload table is keyed by XNB path
  and is independent of SMAPI's cache state.
* **`SaveTimingPass` detailed `gm.*` / `npc.*` marks:** no change needed; they measure the loading-thread
  phases and will show the prefetch effect directly.
* **`work/load-phase2` / `work/multicore`:** their hooks can call
  `XnbPrefetch.ScheduleContentLoad(...)` or `LoadPrefetch.Start()` directly if they want to start the
  prefetch at `load.begin` instead of at title screen; no GamePatcher pass is added by this branch.

---

## 8. Integration steps (coordinator)

1. Merge/cherry-pick `work/asset-load-perf` (1 commit + docs/tool; do not push).
2. Rebuild compat MonoGame: `bash native/monogame-compat/build.sh` (applies `monogame-asset-load.patch`;
   expect 0 errors / 29 upstream warnings, DLL ~779,776 B; record its SHA-256 — it is path-dependent) and
   pass the new DLL to `stage_patch.sh --monogame-dll <new>` as usual. If main's
   `native/monogame-compat/patches/monogame-stardew-compat.patch` / `build.sh` changed since `02af8b6`,
   resolve only the `build.sh` patch list (add `ASSET_LOAD_PATCH` after the existing patches); the new
   patch does not touch files modified by the other patches except `ContentManager.cs` (which no other
   patch currently changes).
3. Regenerate `ContentReaders.dll` with the updated generator and stage it as usual:
   ```powershell
   dotnet build src\StardewMAPI.Nx.ContentReaders\Cli\StardewMAPI.Nx.ContentReaders.Cli.csproj -c Release
   dotnet src\StardewMAPI.Nx.ContentReaders\Cli\bin\Release\net11.0\stardewmapi-nx-content-readers.dll generate `
     --game-dir "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley" `
     --monogame-dll <worktree>\native\monogame-compat\out\MonoGame.Framework.dll `
     --output <out> --compile --json <out>\content-readers.json
   ```
   Expected: 333 reader strings (323 registered / 10 pre-registered / 0 unmapped), DLL 178,688 B SHA-256
   `4002a415…419e`. ILLink/trim roots unchanged (`ContentReaders.dll` is already `-a`/AOT root).
4. Build the NSP/NRO as usual (no new GamePatcher option, no change to `aot_config.ini`). Nothing else in
   the pipeline changes.
5. Optional knobs in `aot_config.ini` `[mono] env`: `STARDEWMAPI_XNB_PREFETCH=0` for the A/B baseline,
   `STARDEWMAPI_XNB_CACHE_MB=16` (default; 0 disables retention, 4 keeps maps only in practice),
   `STARDEWMAPI_XNB_PREFETCH_LOG=0` to silence the summary line.

---

## 9. Hardware test plan (one build, A/B through `[mono] env`)

1. Boot to the title screen, wait ~5 s, check launcher log for the drain line:
   `xnb-prefetch: jobs=230 decoded=223 failed=0 skipped=7 tilesheets=246 bytesIn=2245277 bytesOut=39754197
   decodeMs=<hw> batchMs=<hw> hitsRetained=0 … retainedKB=4057` (numbers are for the PC content;
   `batchMs` is the worker wall time on hardware and is the direct measure of the decode cost moved off
   the load thread).
2. Load the save twice (return to title, load again), with `--save-timing` (and the load-phase2 marks).
   First load: compare `load.newgame.addlocations.*`, `load.locations.characters.*` and total with the
   other build/flag. After the first load the drain line is not printed again (single batch); inspect the
   final `xnb-prefetch:` line? — the summary is printed once at drain, so on the reload check the
   *absence* of extra decode via `load.newgame.addlocations` time (maps hit `hitsRetained` silently) or add
   `STARDEWMAPI_XNB_PREFETCH_LOG=1` (default). Expected: first load 1–2 s faster, reload 0.2–0.5 s faster.
3. Baseline A/B: rebuild only `aot_config.ini` with `env = STARDEWMAPI_XNB_PREFETCH=0` (or use the
   previous NSP); repeat the same two loads.
4. Watch: `SMAPI-latest.txt` for errors (`LoadPrefetch` thread exceptions are swallowed; any
   `TypeInitializationException`/missing method would point at a stale compat DLL), heap/free memory
   before/after title→load (retained ~4 MB; transient ~36 MB), and world/map/character rendering after
   load.
5. If hardware `characters` is still 3 s: that is schedule parsing/pathfinding (`parseMasterScheduleImpl`
   → `findPathForNPCSchedules`), not asset loading; if reload `addlocations` is still >1.5 s: the
   remaining share is xTile `TbinFormat.Load` (see §11).

---

## 10. Risks / limitations

* **Peak transient memory**: between the title screen and the first save load the cache holds all decoded
  payloads (~40 MB for PC content incl. all `Data/Characters` entries; 36 MB at default content). After
  the first load only the ~4 MB of maps remain. Configurable/tunable via `STARDEWMAPI_XNB_CACHE_MB`.
* **Prefetch runs at the title screen, not at `load.begin`**: on a cold boot the worker starts as soon as
  `Game1.locationData` is populated (end of `LoadContent`); 0.1–0.3 s of that overlaps the rest of the
  title-screen load (Core 0 is busy, Core 1/2 idle). If another branch wants to defer it to `load.begin`,
  it can call `LoadPrefetch.Start()`/`XnbPrefetch.ScheduleContentLoad` itself (one-time guard).
* **Localized assets**: the worker mirrors SMAPI's `<asset>.<locale>` → `<asset>_international` →
  `<asset>` precedence using file existence; if a mod adds/removes localized files at runtime the lookup
  may prefetch the wrong variant (the loader then misses and decodes normally; the unused entry is
  released or trimmed).
* **Mods replacing `Data/Locations`/`Data/Characters` via SMAPI load operations** do not change the
  prefetch list (it is built from `Game1.locationData`/`characterData`, which already contain SMAPI
  edits); mod-added maps or character texture overrides simply miss the prefetch (no correctness impact).
* The generated `ContentReaders.dll` and compat `MonoGame.Framework.dll` must be updated together (§8);
  a stale compat DLL cannot link (`MissingMethodException` at AOT compile) because the generated
  `Register()`/`LoadPrefetch` reference `XnbPrefetch`.
* Host harness cannot measure GPU upload (`Texture2D.Create`/`SetData`) or real ARM LZX speed; the
  hardware A/B in §9 is required for the final number.

---

## 11. Remaining ideas (not implemented)

1. **xTile Tbin parse** (`TideReader` → `xTile.Format.TbinFormat.Load`) is ~100–270 ms of host map load
   for 86 maps (3× the LZX decode on host; likely ~1 s on Switch). It is in the prebuilt `xTile.dll`;
   speeding it up would need an IL/game-patch of `TbinFormat.Layer/LoadStaticTile` (tile arrays,
   `TileIndexPropertyAccessor`) or a custom reader — higher risk, second-order vs decode.
2. **GPU texture upload**: `MGG_Texture_Create` (native) does a blocking command-buffer submit + fence
   wait per texture just for the layout transition; merging that transition into the first
   `MGG_Texture_SetData` transfer would remove ~130 blocking submits per first load (native
   `MGG_Vulkan.cpp`, outside the managed scope of this branch; careful with textures never uploaded).
3. **Payload copy in `BakedTexture2DReader`**: it reads each level into a new `byte[]` before
   `SetData`; a span/`ReadOnlyMemory` read from the prefetched payload would avoid one 28 MB copy + LOH
   churn (needs a compat `ContentReader` accessor and a regenerated ContentReaders.dll).
4. **Characters phase non-asset cost**: schedule parsing + A* pathfinding for 40 NPCs (~3 s on reload)
   dominates `load.locations.characters`; prefetch only addresses the 0.6 s of cold textures.
5. **Prefetch during JSON parse** for saves loaded immediately after boot: if the title screen wait is
   shorter than the worker time, starting at `load.begin` (as the load-phase2 hooks allow) gives more
   overlap; current design already overlaps when the load starts before the queue drains (`Queued`
   entries are claimed by the loader without waiting).

---

## 12. Host harness (`tools/asset-load-bench`)

```
tools/asset-load-bench/
  AssetLoadBench.csproj   net11.0; references .\libs\*.dll (git-ignored)
  Program.cs              analyze | verify | bench [out] | decode-bench | stats
  README.md
  libs/.gitignore
```

Setup: copy into `libs\`: `MonoGame.Framework.dll` (worktree `native/monogame-compat/out`), regenerated
`ContentReaders.dll`, and from the desktop game `Stardew Valley.dll`, `StardewValley.GameData.dll`,
`xTile.dll`, `BmFont.dll`. `ASSET_BENCH_CONTENT` overrides the content directory (default Steam install).

Evidence recorded on 2026-12-22 (host):
* `analyze`: 86 maps / 48 tilesheets / 246 calls / 90 character assets / 39.75 MB decompressed payloads.
* `verify`: `maps=86 scanFailures=0 sheetMismatch=0 sheetsFromScan=48 sheetsFromLoad=48`; `payloadCompare:
  assets=247 equal=240 uncompressed=1 missing=6 mismatches=0 bytesOut=63048086`; `RESULT: PASS`.
* `bench` (prefetch): worker wall 123.7–128.6 ms, `jobs=230 decoded=223 skipped=7 bytesIn=2245277
  bytesOut=39754197 decodeMs=119–124 retainedKB=4057`, map loads `r1≈130 ms r2≈105 ms r3≈141–162 ms`,
  `hitsRetained=258` (86×3), hash `77D5D9AA14B2193F`; baseline `STARDEWMAPI_XNB_PREFETCH=0`:
  `r1=136.5 r2=154.0 r3=149.1 ms`, same hash.
* `decode-bench`: 223 compressed assets / 39.75 MB out, reference path 53.8–96.4 ms, prefetch decoder
  53.0–99.1 ms (same decoder).
