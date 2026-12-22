# HW run 2 (`final2`): load-time regression, the 1 Hz frame stall, XNB prefetch, GC knobs

Analysis of the second hardware log of the diagnostic build `0.1.0-mods-json-llvm-dedup-final2`
(LLVM AOT + dedup, `--fps-profile`, `--save-timing` with per-map/per-NPC marks, XNB prefetch, ru-RU,
save `Deepland_457105222` spring 27 Y1, NPC Map Locations 3.5.2). Documentation/analysis only: no
source edits; this file and `tools/hw-log-summary.py` are the deliverable.

All numbers below were recomputed from the raw logs by `tools/hw-log-summary.py` (this replaces an
earlier uncommitted draft whose numbers contained errors, e.g. a 68 s "new-day block" span and
`stall` min/max values that do not occur in the log). Reproduce with:

```
python tools/hw-log-summary.py build-final/hw-logs2/launcher-20261222-184815.log \
       --v2 build-final/hw-logs/launcher-20261222-031115.log
```

## 0. Inputs and log facts

| what | path / fact |
| --- | --- |
| final2 launcher log | `build-final/hw-logs2/launcher-20261222-184815.log` (14,053 lines, 890 KB; 297 `fps-profile` windows, 13,237 `save-timing:` marks) |
| final2 SMAPI log | `build-final/hw-logs2/SMAPI-latest.txt` (wall-clock timeline: load1 16:49:13-16:49:36, return to title 16:52:24, load2 16:52:34-16:52:57, return to title 16:53:25, new farm + NewDay + save 16:53:27-16:54:18, world3 to 16:54:36) |
| v2 baseline | `build-final/hw-logs/launcher-20261222-031115.log` (23 marks per load, 73 marks total; first load 14,819 ms, reload 10,110 ms) |
| broken run | `build-final/hw-logs/launcher-20261222-170749.log` (mod load failed: NPC Map Locations dir missing; 4,472 marks, no clean load - not used for numbers, only its `xnb-prefetch: ... decodeMs=942 batchMs=969` line) |

Log semantics used below:

- `save-timing: <label> t=<ms>ms`: `t` is sampled **before** the line is written
  (`SaveTimingPass.EnsureMarkHelper`: `Stopwatch.GetTimestamp()` -> string concat -> `Console.WriteLine`).
  So `t(X.end) - t(X.begin)` = write cost of the `begin` mark + work(X) + writes of all marks inside X;
  the closing `end` mark's own write is outside the span.
- stdout is redirected to an **unbuffered** `FILE*` on SD: `io_util.c:168-169` line-buffers stdout,
  `io_util.c:235` `setvbuf(file_log_handle, NULL, _IONBF, 0)`, `io_util.c:141-149` `file_log_write ->
  fwrite(file_log_handle)`. Every launcher-log line therefore costs synchronous SD write(s) (section 1.3).
- `fps-profile:` is one window per ~1 s of `Game1.Draw`; slot values are window totals, `avg` is the mean
  frame period in us. `fps-profile-max:` is the worst single value in the window: `frame` = worst frame
  period; slots that run once per frame (`update`, `draw`, `world`, ...) = worst frame's value; per-call
  slots (`loc.draw`, `tile`, `obj.draw`, ...) = worst single call. `gc=g0/g1/g2` = `GC.CollectionCount`,
  `heapDelta` = change of `GC.GetTotalMemory(false)` in KiB, both sampled at the start of `Print`
  (`FpsProfilePass.EmitPrint`, IL lines 1023-1038).
- `Frame()` is emitted **after** `End(1)` at every `ret` of `Game1.Draw`
  (`InsertSequences`: `[Ldc_I4 slot, Call end, Call frame]`). The 1 Hz `Print` therefore runs outside the
  `draw` slot; its cost lands in the *next* frame period, i.e. in the next window's single worst
  `frame`. That is why `draw` stays small while `frame` max is large.

---

## 1. Load-time regression: it is the verbose `save-timing` marks (unbuffered SD writes)

### 1.1 Mark inventory (13,237 marks)

| block | lines | marks | span |
| --- | --- | ---: | ---: |
| `load.farmer` (Find Save Games) + load 1 (`load.begin`..`load.done`) | L193-4685 | 4,466 | - |
| of which inside load 1 | L212-4685 | **4,464** | **22,655 ms** |
| in-world `npc.chooseappearance`/`reloaddata` marks (7 short blocks while walking in world 1) | L4719-5080 | 62 | 18 ms .. 9,484 ms per block |
| `load.farmer` + load 2 | L5114-9604 | 4,466 | - |
| of which inside load 2 | L5131-9604 | **4,464** | **22,068 ms** |
| world 2 `npc.chooseappearance` block | L9638-9643 | 6 | 15 ms |
| new-game creation + NewDay + save (`load.newgame.begin`..`save.rename.end`, **not** a save load) | L9749-13998 | **4,237** | **15,226 ms** (Stopwatch) |

Total 4,466 + 62 + 4,466 + 6 + 4,237 = **13,237**. The "3 loads" are two save loads
(4,464 marks each) plus a new-farm creation block (4,237 marks: `load.newgame` 2,704 marks / 7,881 ms,
NewDay `gm.season`..`npc.constructionanim` 1,526 marks / 6,199 ms, save 7 marks / 623 ms).
(The new-game block spans 16:53:27-16:54:18 wall clock but only 15.2 s of `Stopwatch` time; ~35 s
pass with stdout silent and `Stopwatch` not advancing - unexplained, probably a suspend; it does not
affect any load number.)

v2 had **23 marks per load** (load/task/file/xml/newgame/addlocations/locations/migrate/characters
boundaries). final2 adds ~14 marks per map x 164 maps (`gm.create*`, `gm.ctor*`, `gm.reloadmap`,
`gm.loadmap*`, `gm.loadobjects*`, `gm.season*`) and ~20 marks per NPC x 78 (`npc.schedraw` 696,
`char.init` 80, `npc.reloaddata/reloadsprite/chooseappearance/portraits/sprites/schedule/
specialschedule/seasondialogue/currentdialogue/constructionanim` 78 each).

### 1.2 Phase breakdown and real-time estimate

`marks` = marks whose write cost sits inside the span (`t_begin <= t < t_end`). `real@c` = span - marks x c.

| phase | v2 load 1 | v2 load 2 | final2 load 1 | marks | final2 load 2 | marks | real load 2 @2.4 / @2.7 / @2.8 ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| `file.read` | 51 | 55 | 47 | 1 | 47 | 1 | 45 / 44 / 44 |
| `xml.deserialize` (JSON codec) | 4,986 | 3,999 | 5,029 | 3 | 3,982 | 3 | 3,975 / 3,974 / 3,974 |
| `newgame` | 5,166 | 2,336 | 9,430 | 2,647 | 9,517 | 2,647 | 3,164 / 2,370 / 2,105 |
| - `farm` (`new Farm`) | - | - | 600 | 29 | 270 | 29 | 200 / 192 / 189 |
| - `addlocations` | 4,337 | 1,969 | 8,255 | 2,451 | 8,672 | 2,451 | 2,790 / 2,054 / 1,809 |
| - `pathcache` | n/a | n/a | 53 | 1 | 49 | 1 | 47 / 46 / 46 |
| - `season_graphics` | 13 | 11 | 367 | 161 | 496 | 161 | 110 / 61 / 45 |
| `farmer` | 2 | 3 | 2 | 1 | 2 | 1 | 0 / 0 / 0 |
| `locations` | 4,171 | 3,486 | 7,191 | 1,567 | 7,706 | 1,567 | 3,945 / 3,475 / 3,318 |
| - `migrate` | 7 | 5 | 6 | 1 | 4 | 1 | 2 / 1 / 1 |
| - `characters` | 3,759 | 3,136 | 6,755 | 1,557 | 7,352 | 1,557 | 3,615 / 3,148 / 2,992 |
| post-`locations.end` seasonal refresh (tail to `load.done`) | - | - | 872 | 237 | 754 | 237 | 185 / 114 / 90 |
| boundary marks outside the spans above (about 8) | - | - | - | 8 | - | 8 | ~38 |
| **`load.begin`..`load.done`** | **14,819** | **10,110** | **22,655** | **4,464** | **22,068** | **4,464** | **11,354 / 10,015 / 9,569** |

Reading the table:

- **The regression is the marks.** Phases with no new marks are unchanged: `xml.deserialize`
  5,029 vs 4,986 ms (first load), 3,982 vs 3,999 ms (reload); `file.read` 47 vs 55 ms; `farmer` 2 vs 3 ms.
  Every phase that gained ~1,500-2,500 marks grew by ~2.7 ms per added mark:
  `newgame` +7,181 ms / 2,641 extra marks = **2.72 ms/mark**; `locations` +4,220 ms / 1,562 extra marks
  = **2.70 ms/mark**; whole reload +11,958 ms / 4,441 extra marks = **2.69 ms/mark**.
- **Once logging is cheap, reload returns to ~10.0 s** (10,015 ms at c = 2.70; 9,569-11,354 ms for
  c = 2.8-2.4), i.e. equal to v2's 10,110 ms. `addlocations` reload becomes **~2.05 s** (v2 1.97 s),
  `characters` reload **~3.15 s** (v2 3.14 s), `newgame` **~2.37 s** (v2 2.34 s), `locations`
  **~3.48 s** (v2 3.49 s).
- **First load**: final2 load 1 real time ~10.6 s vs v2 first load 14.82 s -> **~4.2 s faster**
  (`addlocations` 1.64 vs 4.34 s, `characters` 2.55 vs 3.76 s). This is the XNB prefetch cold-load win
  (section 1.5); it is why the first-load delta per extra mark (1.76 ms) is lower than the reload one.

### 1.3 Cost per mark: ~2.4-2.8 ms = unbuffered SD writes

| method | value |
| --- | --- |
| reload regression `(22,068 - 10,110) / 4,441` | **2.69 ms/mark** |
| per phase, reload: `newgame` / `locations` | 2.72 / 2.70 ms/extra mark |
| consecutive mark delta distribution (load 2) | 1 ms: 342, 2 ms: 2,813, 3 ms: 939, 4 ms: 88, 5 ms: 32, >=8 ms: 204; p50 = 2, p75 = 3, p90 = 3, p99 = 44 ms |
| adjacent trivial pairs `X.begin` -> `X.end` (n = 1,383 per load) | median 2 ms, mean 3.9-4.1 ms, gaps <= 8 ms: mean 2.40-2.55 ms |
| no-mark phases (control) | xml -17 ms, file.read -8 ms, farmer -1 ms |

The gap floor (median 2 ms, 7 % at 1 ms, 57-63 % at 2 ms) shows the write latency jitters between
~1.3 ms and ~4 ms; the marginal cost from the phase regression (2.69-2.72 ms) is the reliable number
and is consistent across `newgame`, `locations` and the whole load. Absolute per-load logging cost:
**4,464 x 2.7 ms = ~12.0 s** (53-54 % of both 22 s loads). With c = 2.4-2.8 the logging share is
10.7-12.5 s.

Mechanism: `Console.WriteLine(string)` on Mono's synchronized console writer -> `file_log_write` ->
`fwrite` on a `_IONBF` FILE* -> at least one synchronous SD `write` syscall per mark (possibly two:
text + newline). Nothing else in the mark path (string concat of 4 short strings +
`Stopwatch.GetTimestamp`) can cost milliseconds: the same path is used for `fps-profile` prints that
cost 0.24-3.6 ms total at boot (section 2). The `_IONBF` was chosen deliberately so abnormal exits keep the log tail
(`io_util.c:229-235`); the fix is to restore buffering with explicit/periodic flushes (section 6).

### 1.4 What remains in the load once marks are cheap (load 2, c = 2.70)

| item | real time | note |
| --- | ---: | --- |
| `xml.deserialize` (JSON codec) | 3,974 ms | unchanged; largest single cost (~40 % of the clean load) |
| `addlocations` | 2,054 ms | 164 maps constructed; map XNB loads + tile sheets + objects |
| `characters` | 3,148 ms | 78 NPCs (39 NPC + pet etc.), schedule/dialogue/sprite work |
| `newgame` other (`farm` + `pathcache` + `season_graphics`) | ~316 ms | farm ~192, pathcache ~46, season_gfx ~61, 5 marks ~14 |
| `locations` pre-migrate (`locations.begin` -> `migrate.begin`): a location's `loadObjects` | ~266 ms | span 285 ms with 7 marks (`gm.loadobjects.*` begin/warps/doors/end); 357 ms / real ~338 ms in load 1 |
| `locations` gap `migrate.end` -> `characters.begin` | ~59 ms | span 62 ms |
| post-`locations.end` seasonal refresh (`gm.season` x 80 + `npc.seasondialogue` x 38) | ~114 ms | tail span 754 ms (872 in load 1) holds 237 marks; nearly all of that 754 ms is logging (~640 ms) |
| `file.read` + `migrate` | 46 ms | 44 + 2 |
| transitions / task / boundary marks (8 marks) | ~38 ms | `load.begin`->`task`->`file.read`, `xml.end`->`newgame`, `newgame.end`->`farmer`->`locations` |
| **total** | **~10,015 ms** | v2 10,110 ms |

Top-level timeline (load 2, relative to `load.begin`):

- `load.begin` +0 -> `load.task.begin` +6 -> `file.read.begin` +12 -> `file.read.end` +59 -> `xml.begin`
  +60 -> `xml.end` +4,042 -> `newgame.begin` +4,057 -> `addlocations.begin` +4,332 -> `addlocations.end`
  +13,004 -> `pathcache` 45 ms -> `season_graphics` 496 ms (161 marks, real ~60 ms) -> `newgame.end`
  +13,574 -> `farmer` 2 ms -> `locations.begin` +13,608.
- `locations.begin` +13,608 -> `migrate.begin` +13,893 = **285 ms** (357 ms in load 1) containing only
  7 `gm.loadobjects.*` marks -> ~266 ms real work in `loadDataToLocations` before `MigrateLostVillagers`.
- `migrate.end` +13,897 -> `characters.begin` +13,959 (62 ms), `characters` +13,959 -> +21,311
  (7,352 ms), `locations.end` +21,314.
- `locations.end` +21,314 -> `load.done` +22,068 = **754 ms** (872 ms in load 1), but it is **not**
  an unmarked gap: it holds **237 marks** (80 `gm.season` pairs + 38 `npc.seasondialogue` pairs =
  236 marks + `load.locations.end`; `load.done` closes the span) = ~640 ms logging, leaving ~114 ms
  real (season refresh of the locations + NPC seasonal dialogue after `loadDataToLocations`).
- `load.newgame.season_graphics` (161 marks) is almost pure logging: 367/496 ms vs v2 11-13 ms.
- Save path (new-game block): `save.main.xml` 438 ms, write 8 ms, `save.info.xml` 153 ms, rename 13 ms
  - unchanged, no verbose marks inside.

New-game/NewDay block (outside the two loads): 4,237 marks over 15,226 ms (Stopwatch). At 2.7 ms/mark
that is **~11.4 s logging** (75 % of the active span); real time `newgame` ~578 ms, NewDay ~2.08 s,
save ~605 ms. Any release/debug build that runs this flow pays the same per-mark tax.

### 1.5 XNB prefetch: cold win confirmed, reload win not measurable

Log line (final2, L98, 16:48:26, worker drained on the title screen; the broken-run logs show
`decodeMs=942 batchMs=969` and `947/972`):

```
xnb-prefetch: jobs=230 decoded=223 failed=0 skipped=7 tilesheets=246 bytesIn=2245277 bytesOut=39754197
  decodeMs=906 batchMs=932 hitsRetained=0 hitsConsumed=0 waits=0 claimed=0 misses=0 sizeMismatch=0 retainedKB=4057
```

- Worker: 223 XNBs (246 tilesheets, 39.75 MB out) decoded in **906 ms CPU / 932 ms wall** on a background
  thread while the title screen runs, 7 skipped, 4,057 KB retained (maps). Cost: ~0.9 s on a non-game
  thread, 4 MB RAM.
- **`hitsRetained=0 / hitsConsumed=0` at 16:48:26 is expected and proves nothing**: the only
  `GetStatsLine()` call is `Console.WriteLine(GetStatsLine())` in `WorkerLoop` when the queue drains,
  which on hardware happens on the title screen before any load (`monogame-asset-load.patch:440-458`).
  There is no second summary. `TakeDecompressed` also returns `null` silently when the key is not in
  the table (`patch:341-362`, no counter), and only counts `statMisses` for an existing entry that is
  failed (not for a key miss).
- Load evidence (real time at c = 2.70; `locations`/`characters` establish c because prefetch does not
  cover most of them):
  - **Cold first load: big win.** `addlocations` real 1,637 ms vs v2 first-load 4,337 ms (-2.7 s);
    `characters` 2,551 vs 3,759 ms (-1.2 s; sprites/portraits were prefetched, consumed on first load);
    total load 1 ~10.6 s vs 14.8 s. **Confidence high** (delta is 4x the mark-cost uncertainty).
  - **Reload: no measurable win.** `addlocations` real 2,054 ms vs v2 reload 1,969 ms (+85 ms);
    `characters` 3,148 vs 3,136 ms (+12 ms); total ~10.0 s vs 10.11 s. The host bench predicted
    -0.2 to -0.5 s on reload from retained map payloads; it is not visible here. Either the retained
    map lookups miss (key/normalisation mismatch or `Entry.State` not Ready) or the retained-map decode
    is <0.1 s. **Confidence: medium** that the reload win is 0; the counters needed to settle it do not
    exist yet (section 5).
- Keep prefetch on: clear cold-load win, small background cost.

---

## 2. Frame time: what the 1 Hz stall is, and the real FPS dips

### 2.1 Window regions (steady = `frames >= 20` and `avg < 100 ms`)

`base` = `(frames x avg - maxframe) / (frames - 1)` = frame period excluding the single worst frame;
`stall` = `maxframe - base` = cost of the one slow frame per window (the `Print` at the window start).
`cum` = running sum of `heapDelta` in kB from the first print (relative used-heap trend, not absolute).

| region (log lines) | steady rows | frames/s | avg us | base us | max frame us (min..max) | stall us (median, min..max) | max update / max draw us (median) | g0+ / g1+ | fps (1e6/avg) |
| --- | ---: | ---: | ---: | ---: | --- | --- | --- | --- | ---: |
| title-boot (<209) | 41 | 60 | 16,667 | 16,620 | 19,788 (16,906..557,099) | 3,178 (244..540,769) | 1,180 / 735 | +16 / +2 | 60.0 |
| title-boot, print-only (max update <12 ms) | 33 | 61 | 16,666 | 16,623 | 19,451 (16,906..39,398) | **2,831** (244..23,125) | 1,013 / 634 | +16 / +2 | 60.0 |
| world1 (all 166) | 166 | 58 | 17,529 | 16,363 | 78,733 (69,749..377,179) | 62,273 (53,422..359,494) | 4,570 / 3,839 | +81 / +1 | 57.0 |
| - world1 pre-warp L4697-4806 | 42 | 58 | 17,242 | 16,295 | 72,413 (69,749..86,015) | **56,135** (53,422..69,739) | 2,870 / 2,039 | +19 / 0 | 58.0 |
| - world1 warp+Gen1 L4808-4812 | 3 | 54 | 18,530 | 17,301 | 92,199 (83,667..148,529) | 75,701 (66,366..128,942) | 62,751 / 3,729 | 0 / 0 | 54.0 |
| - world1 post-warp L4814-5094 | 120 | 58 | 17,543 | 16,441 | 83,810 (74,822..270,877) | **67,446** (58,301..250,897) | 4,732 / 3,982 | +60 / 0 | 57.0 |
| title-after1 L5096-5127 | 10 | 59 | 17,231 | 16,515 | 61,208 (57,169..283,875) | **44,736** (40,628..264,268) | 1,273 / 1,044 | +2 / 0 | 58.0 |
| world2 L9614-9675 | 28 | 58 | 17,533 | 16,270 | 90,772 (85,194..222,380) | **74,528** (68,850..205,629) | 2,819 / 2,076 | +12 / 0 | 57.0 |
| title-after2 L9677-9747 | 28 | 58 | 17,532 | 16,521 | 76,264 (71,658..3,004,447) | **59,766** (55,080..2,986,726) | 1,243 / 1,602 | +3 / 0 | 57.0 |
| world3 L14008-14041 (new farm) | 17 | 57 | 17,543 | 16,395 | 83,716 (71,192..97,410) | **67,349** (53,270..80,979) | 2,562 / 2,241 | +6 / 0 | 57.0 |

Transient rows excluded from "steady": L141 (8 frames, startup), L4689 (2 frames, 22.9 s frame = load1),
L9608 (24 frames, 22.2 s frame = load2), L9699 (1 frame, 3.21 s), L12455 (42 frames, avg 206 ms, max
frame 7.91 s, update 7.89 s, heapDelta -65,730 kB), L13986 (5 frames, avg 1.32 s, max frame 6.37 s,
update 6.36 s), L14001 (17 frames, avg 59 ms, max frame 768 ms, update 679 ms).

Key structural facts:

- **In every steady window of every post-load region (10/10, 166/166, 28/28, 28/28, 17/17 - 249/249)
  exactly one frame is 40-90 ms slower than the base period, and the extra time is outside the
  `update`/`draw` slots.** In world1 pre-warp, world2 and world3 the worst `update` is 2.6-2.9 ms and
  worst `draw` 2.0-2.2 ms while `frame` max is 70-107 ms. After the warp to Farm (world1 post-warp)
  the Farm's own frame work is larger (worst update 4.7 ms, worst draw 4.0 ms, up to 25/7.5 ms) but
  still only a small part of the 84 ms worst frame.
- **Early title screen: the same 1 Hz prints cost only 0.24-3.6 ms** (33 print-only windows: median
  2.8 ms, max 23.1 ms; typical worst frame 17-20 ms). The 8 title-boot windows with a big stall all
  have a large `update` slot (15-350 ms; L135/144/152/162/176/180/197/109) - those are startup/load-menu
  hitches, not the print.
- **After the first load the print costs 41-90 ms every second, whether on title or in world**:
  title-after1 40.6-45.8 ms (8 clean rows), world1 53-70, world2 69-90, title-after2 55-71,
  world3 53-67.
- Identity: `avg = base + stall / frames` exactly (since `sum = base*(frames-1) + maxframe`). E.g.
  world2: 16.27 + 74.5/58 = 17.55 ms = 57.0 fps. The 58 fps in world is entirely `base 16.3-16.4 ms
  + one ~60-75 ms stall per ~1.03 s window`. Apart from the stall, world frame period is **16.27-16.44 ms**
  (median per region), slightly *below* the title's 16.49-16.62 ms; title-boot runs at a clean
  16.67 ms / 60.0 fps. With the stall removed the world should show avg 16.3-16.4 ms and 60-61 fps.
- Window length: `frames = ceil((1000 - stall) / base)` in the steady state (58-59 frames at 16.4-17.5 ms);
  a 0.95-1.2 s window, not a fixed 60 frames.

### 2.2 What causes the stall: `FpsProfile.Print` -> `GC.GetTotalMemory(false)` walking the major heap

The only things `Print` does: `GC.GetTotalMemory(false)` once, 3x `GC.CollectionCount`, builds two
~850-char strings with ~200 `String.Concat`/`Int64.ToString` calls, and 2x `Console.WriteLine`.
Elimination against the evidence:

1. **Not the SD write.** The same unbuffered `fwrite` path costs 2.4-2.8 ms per line during loads at
   file offsets 0-650 KB (section 1.3) and the 2x `Console.WriteLine` at boot costs 0.24-3.6 ms in
   total. A 41-75 ms stall cannot be 2 lines of `fwrite`.
2. **Not the string building.** Identical code, identical slot count and string lengths at boot
   (2.8 ms median total) and after load (45-75 ms).
3. **Not a GC pause in the window.** Every window stalls (249/249), but `g0` increments only in ~50 %
   of windows (world1 +81 in 166 windows, world2 +12 in 28, title-after1 +2 in 10) and `g1/g2` do not
   increment in steady windows. Rows with and without a `g0` increment have the same stall.
4. **The cost jumps exactly when the managed heap does**: before the first load the heap is the small
   startup heap (cumulative `heapDelta` 0-7 MB) -> 0.24-3.6 ms; after load1 the heap has grown by
   +85 MB in one window (L4689) -> 53-70 ms; every later state (title-after1, world2, title-after2,
   world3 after the new-game heap drop to ~64-77 MB) stays at 41-75 ms. Within world1 the stall steps up
   from 56 ms (pre-warp, 42 windows) to 67 ms (post-warp Farm, 120 windows) as the world allocates more.
   The 33 print-only boot windows vs 249 post-load steady windows have a ~20x cost ratio with zero
   code change.

The only heap-proportional operation in the path is `GC.GetTotalMemory(false)`:

- Mono BCL `GC.GetTotalMemory(false)` -> `ves_icall_System_GC_GetTotalMemory` ->
  `mono_gc_get_used_size()` (`dotnet_runtime-v9023/src/mono/mono/metadata/gc.c:536-541`,
  `metadata/sgen-mono.c:2383`) -> `sgen_gc_get_used_size()` (`sgen/sgen-gc.c:3242-3254`) which takes
  `LOCK_GC` and calls `sgen_major_collector.get_used_size()` -> `major_get_used_size()`
  (`sgen/sgen-marksweep.c:2313-2319`) -> `major_iterate_objects(ITERATE_OBJECTS_SWEEP_ALL, ...)`
  (`sgen-marksweep.c:912-942`).
- `major_iterate_objects` walks **every block of the major heap and every object slot in each block**
  (for size class `obj_size`, `MS_BLOCK_FREE / obj_size` slots, each tested with `MS_OBJ_ALLOCED`),
  and with `lazy_sweep` enabled (default `TRUE`, `sgen-marksweep.c:183`) it also `sweep_block()`s any
  block not yet swept. Cost scales with the reserved/allocated major-heap arena (number of blocks x
  slots), not with live bytes - which is why the 46 MB used-heap drop at L4812 (Gen1) does not reduce
  the stall, and why the stall stays high on the title screen after a load frees nothing.
- On libnx `ms_block_size = mono_valloc_granule()` (`sgen-marksweep.c:2822-2826`), so blocks are large
  and the slot loop is long. An arena of ~100 MB with a mix of 16-128 byte size classes gives
  ~1-6 M slot tests + ~1-2 M callback invocations -> tens of milliseconds; 45-75 ms matches.
- All other print calls are heap-independent: `GC.CollectionCount` -> `sgen_gc_collection_count` ->
  `mono_atomic_load_i32` (`sgen-gc.c:3236-3239`); strings allocate in the nursery (bump pointer).

**Confidence: high (~0.85)** that the 1 Hz ~45-75 ms stall is `Print`'s `GC.GetTotalMemory(false)`
heap walk. What is not provable from logs alone: that no other runtime property changed after the first
load; the discriminator is a one-line change - drop the heap sample from `Print` (or sample it every
30th window) and the worst frame should fall to <8 ms in every post-load window. Note this stall exists
only in a build with `--fps-profile`; a release build without that pass does not call `Print` at all.

Smaller caveat: the stall is not monotonic in the *used-byte* estimate (world1 post-warp ~53-60 MB
used -> 67 ms vs title-after1 ~68-74 MB -> 44 ms), which is expected for an arena/slot-count walk
(fragmentation, block size classes, lazy sweep state) but means "bigger `heapDelta` sum -> bigger
stall" is not a valid predictor.

### 2.3 Steady windows with `avg >= 18 ms` (FPS dips below ~55)

27 rows out of 290 steady windows (the other 263 windows are 16.4-17.9 ms avg). `cause` column is the
finding from the max slots and GC/heap columns.

| line | region | avg us | base us | max frame us | max update us | max draw us | heapDelta kB | g0/g1 | cause |
| ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- | --- |
| 109 | title-boot | 18,751 | 16,345 | 146,267 | 52,450 | 33,770 | +175 | 53/33 | boot first window (Instance init/load) |
| 144 | title-boot | 26,533 | 16,330 | 557,099 | 539,644 | 1,283 | -13,442 | 63/35 | title menu hitch 0.54 s (update) |
| 162 | title-boot | 18,475 | 16,698 | 114,429 | 90,231 | 780 | +2,007 | 64/35 | update 90 ms |
| 180 | title-boot | 21,756 | 16,159 | 273,611 | 127,152 | 130,429 | +6,771 | 66/35 | update 127 ms + draw 130 ms |
| 197 | title-boot | 27,039 | 17,603 | 366,724 | 349,861 | 49,661 | +6,255 | 68/35 | Find Save Games (load.farmer) hitch 0.35 s |
| 4695 | world1 | 27,401 | 17,685 | 377,179 | 2,585 | 2,602 | +323 | 151/40 | **first print after load: 359 ms stall with no CPU in slots** (heap walk on fresh heap incl. lazy sweep) |
| 4707 | world1 | 18,139 | 17,046 | 78,271 | 63,017 | 1,965 | +374 | 154/40 | update spike 63 ms + print |
| 4797 | world1 | 18,019 | 16,983 | 74,990 | 44,432 | 2,155 | +387 | 170/40 | update spike 44 ms + print |
| 4808 | world1 | 22,452 | 19,587 | 148,529 | 77,400 | 57,664 | +4,355 | **172/41** | **warp to Farm + Gen1 (g1 40->41)**, update+draw both large |
| 4812 | world1 | 18,530 | 17,301 | 83,667 | 62,751 | 3,729 | **-46,294** | 172/41 | post-Gen1 heap drop, update 63 ms |
| 4839 | world1 | 18,118 | 16,906 | 84,770 | 5,124 | 49,612 | +361 | 178/41 | draw spike 50 ms |
| 4850 | world1 | 26,583 | 19,980 | 270,877 | **248,635** | 7,338 | +1,742 | 182/41 | single 249 ms update stall (no GC) |
| 4893 | world1 | 19,239 | 17,854 | 89,881 | 70,411 | 7,082 | +281 | 193/41 | update spike 70 ms |
| 4939 | world1 | 18,528 | 17,278 | 84,771 | 60,791 | 4,314 | +585 | 202/41 | update spike 61 ms |
| 5064 | world1 | 18,885 | 17,528 | 89,423 | 70,814 | 7,476 | +276 | 226/41 | update spike 71 ms |
| 5067 | world1 | 20,032 | 18,513 | 94,459 | 71,011 | 28,131 | +332 | 227/41 | update spike 71 ms + draw 28 ms |
| 5092 | world1 | 18,820 | 17,424 | 92,827 | 71,738 | 4,717 | +302 | 232/41 | update spike 72 ms |
| 5103 | title-after1 | 26,561 | 19,607 | 283,875 | **264,008** | 3,342 | +7,783 | 235/41 | return-to-title: 264 ms update |
| 5118 | title-after1 | 19,634 | 18,046 | 99,055 | 82,441 | 51,314 | +5,242 | 236/41 | Find Save Games: update 82 ms + draw 51 ms |
| 9614 | world2 | 21,035 | 16,751 | 222,380 | 4,006 | 2,222 | +43 | 306/43 | **first print after load 2: 206 ms stall, no CPU in slots** |
| 9663 | world2 | 19,174 | 17,474 | 107,593 | 88,796 | 3,390 | +332 | 316/43 | update spike 89 ms |
| 9683 | world2 | 24,688 | 16,199 | 364,247 | **242,029** | 557 | +7,707 | 321/43 | exit-to-title: 242 ms update |
| 9691 | title-after2 | 18,531 | 17,094 | 94,692 | 34,675 | 44,044 | +3,799 | 321/43 | update 35 ms + draw 44 ms |
| 9703 | title-after2 | 76,693 | 17,628 | 2,852,727 | **2,837,610** | 6,552 | +558 | 322/43 | **2.84 s update freeze** |
| 9707 | title-after2 | 88,834 | 17,721 | 3,004,447 | **2,987,815** | 1,588 | 0 | 322/43 | **2.99 s update freeze** |
| 14008 | world3 | 18,873 | 17,922 | 71,192 | 20,702 | 13,651 | +2,120 | 354/44 | new-farm first window (update 21 ms + draw 14 ms) |
| 14033 | world3 | 18,877 | 17,378 | 96,816 | 77,793 | 2,865 | +26 | 358/44 | update spike 78 ms |

Interpretation:

- **Base rate without events is flat**: 16.3-16.4 ms in world (pre/post-warp identical `base`), with
  the 1 Hz print adding ~+1.1 ms to avg. Rows with avg 18-20 ms (50-55 fps) are not a "render load" -
  each has one 44-90 ms `update` spike (rows 4707, 4797, 4893, 4939, 5064, 5067, 5092, 9663, 14033) or
  a one-off draw/warp/GC event. Those update spikes carry `heapDelta` +276..+585 kB in the same window
  and recur irregularly in world1/2/3 (also visible below the 18 ms cut: L4727 37.7 ms/+372 kB,
  L4743 42.5/+447, L4777 41.8/+485, L4852 20.7/+317, L4856 23.9/+172, L4903 25.3/+110, L4927
  20.0/+0, L5023 21.2/+4, L5049 22.2/+104, L5081 19.4/+0, L9644 20.0/+0). Source unidentified
  (candidate: a game or mod update path, e.g. NPC Map Locations or save/clock bookkeeping); slots
  `obj.upd`/`tf.upd` are 2-4 ms max, so it is inside `update` outside the per-object wrappers.
- **Dips to ~40-45 fps** (avg 22-27 ms) are exclusively transitions/hitches, not sustained load:
  warp to Farm + Gen1 (L4808, 44.5 fps), 249 ms update stall (L4850, 37.6 fps), return-to-title
  (L5103 37.7 fps, L9683 40.5 fps), and the two 2.8-3.0 s update freezes on the title after world 2
  (L9703/L9707; the single-frame row L9699 adds a third).
- First print after each load is 2-5x more expensive than later prints (L4695: 359 ms, L9614: 206 ms,
  no CPU in slots) - consistent with the heap walk touching a freshly populated, largely unswept
  heap (lazy `sweep_block` for every unswept block).
- The 1 Hz stall alone costs 58 fps vs 60 (avg 17.52-17.54 vs 16.67 ms).

### 2.4 GC and allocation observations

- `g0` rate: world1 +81 in 166 windows = 0.49/s (Gen0 every ~2 s), world2 +12 in 28 = 0.43/s,
  world3 +6 in 17, title-after1 +2 in 10, title-boot +16 in 41. `g1/g2`: +1 in world1 (warp, 40->41),
  +1 in world2, +2 in title-boot, +1 in the new-game block (43->44). No major GC in the other steady
  world/title windows.
- Gen1 at L4808 coincides with warp to Farm (16:50:20), `hd +4,355 kB`, then L4812 `hd -46,294 kB`:
  ~46 MB of dead load data collected. `g1/g2` counters equal (concurrent major collection; 41/41).
- `heapDelta` net over world1 = +53.2 MB (dominated by the +85.1 MB load accounting at L4689 and
  the -46.3 MB Gen1 drop); world2 +35.1 MB (incl. +34.6 MB load accounting L9608); title-after2
  +12.1 MB; new-game block net -57.1 MB (L12455 -65.7 MB).
- The `fps-profile` print itself allocates a few hundred short-lived strings per second (~2 lines x
  ~100 concat results); this is small next to the game's own allocation rate (0.3-0.6 MB per update
  spike) and is absent from release builds. Do not tune GC around it.

---

## 3. Runtime knobs available in the mono-nx / dotnet_runtime-v9023 forks

### 3.1 How to set them

- `src/native/aot_config.ini`: `[mono] env = KEY=VALUE;KEY2=VALUE2` (semicolon-separated, values may
  contain commas; commented example already at lines 14-18). Parsed in `core.c:222-223`
  (`handle_ini_line`), applied with `setenv` in `application_configure_mono()` (`core.c:355-393`),
  called from `main.c:556` - after `io_stdio_to_file` (so each variable is logged as
  `stardewmapi-nx: env KEY=VALUE` into launcher.log) and **before `mono_jit_init`** (`main.c:571`), so
  SGen (`sgen_gc_init`, `g_getenv("MONO_GC_PARAMS")`, `sgen-gc.c:3505`) sees it.
- Other `[mono]` keys: `logging`, `runtime_logging`, `icu`, `assembly_dir`, `config_dir`,
  `default_assembly`, `enable_debug_server`, `env`. `[nx]` keys: `svc_io_redirect`, `udp_io_redirect`,
  `file_io_redirect`, `force_console_init`, `exit_process_on_end`, `force_full_application`
  (`core.c:202-246`). There is **no** `/mono/gc_params.txt` or config-file GC key in this launcher;
  `MONO_GC_PARAMS` / `MONO_GC_DEBUG` env is the only route (the runtime also has `--gc-params=` on the
  CLI, `mini/driver.c:1819`, not used by the embedded launcher).
- No NRO/NSP rebuild of managed code is needed for a `[mono] env` experiment - only the `aot_config.ini`
  in RomFS differs (repack NSP / overlay). NRO size is unchanged.

### 3.2 SGen configuration compiled into this fork

| fact | source |
| --- | --- |
| default major collector = **concurrent marksweep** (`HAVE_CONC_GC_AS_DEFAULT 1` set unconditionally) | `src/mono/CMakeLists.txt:112`, `sgen/sgen-conf.h:107-115` -> `DEFAULT_MAJOR SGEN_MAJOR_CONCURRENT` |
| default minor collector = **serial stop-the-world** `simple` | `parse_sgen_minor`/`init_sgen_minor`: `SGEN_MINOR_DEFAULT` -> `sgen_simple_nursery_init(..., FALSE)` (`sgen-gc.c:3352-3357`) |
| default nursery = **4 MiB static** (`dynamic_nursery = FALSE` by default; `nursery-size=N` sets min=max=N and disables dynamic; `mode=` or `dynamic-nursery` enables 512 KiB..32 MiB growth) | `sgen-gc.c:248-250, 1013-1027`, `sgen-conf.h:237-239, 256` |
| `minor=simple-par` needs `mono_cpu_limit() > 1` and nursery >= **16 MiB** (`SGEN_PARALLEL_MINOR_MIN_NURSERY_SIZE`), otherwise silently serial; worker count = `mono_cpu_count()` | `sgen-simple-nursery.c:150-152, 181-183`, `sgen-gc.c:1813` |
| `major=marksweep-conc-par` creates `mono_cpu_limit()` worker threads; plain `marksweep-conc` 1 thread; also a sweep-pool thread | `sgen-marksweep.c:2998-3007, 3023-3030` |
| `ms_block_size = mono_valloc_granule()` on `HOST_LIBNX` | `sgen-marksweep.c:2822-2826` |
| `lazy_sweep = TRUE`, `concurrent_sweep` on by default | `sgen-marksweep.c:183, 202, 2370-2406` |
| mono-nx patches touch SGen only for cooperative-suspend managed allocator + `dmb ishst` release fence | `mono-nx/patches/runtime/0003-sgen-llvm-coop-managed-allocator.patch` |

### 3.3 Supported `MONO_GC_PARAMS` keys (`sgen-gc.c:3505-3730`, `sgen-marksweep.c:2365-2408`, `metadata/sgen-mono.c:2734-2756`, `sgen-split-nursery.c:385-410`)

| key | values | effect / notes |
| --- | --- | --- |
| `major=` | `marksweep`, `marksweep-conc`, `marksweep-conc-par` | serial vs concurrent vs concurrent+parallel major; cannot be combined with `mode=` |
| `minor=` | `simple`, `simple-par`, `split` | `simple-par` = parallel minor using idle cores; needs nursery >= 16m (see 3.2); `split` is the old split nursery |
| `mode=` | `balanced`, `throughput`, `pause[:N]` | preset; cannot be combined with `major=`/`minor=`. `throughput` = simple-par + concurrent major + dynamic nursery + no pause limit; `balanced` = simple + concurrent + dynamic; `pause:N` = simple-par + concurrent + dynamic with max pause N ms |
| `nursery-size=N` | bytes with `k`/`m`/`g` suffix, power of two, 512 B..32 GiB | static nursery of exactly N; **disables dynamic nursery** |
| `dynamic-nursery` / `no-dynamic-nursery` | flags | allow nursery to grow 512 KiB..32 MiB based on GC pause time (`sgen_max_pause_time`, default `SGEN_DEFAULT_MAX_PAUSE_TIME`) |
| `max-heap-size=N`, `soft-heap-limit=N` | bytes w/ suffix | hard/soft cap applied to major allowance/heap (e.g. keep under the 1592 MB mono heap) |
| `save-target-ratio=R`, `default-allowance-ratio=R` | doubles in allowed ranges | major GC trigger heuristics |
| `cementing` / `no-cementing`, `precleaning` / `no-precleaning` | flags | pin/cement major objects, preclean cards |
| `remset-copy-clear-par` | flag | only with `minor=simple-par` |
| `evacuation-threshold=P`, `lazy-sweep` / `no-lazy-sweep`, `concurrent-sweep` / `no-concurrent-sweep` | P 0-100, flags | major collector options (see 2.2 for lazy sweep's role in the heap walk) |
| `alloc-ratio=P`, `promotion-age=N` | split nursery only | |
| `stack-mark=precise` / `conservative` | | stack scanning mode |
| `MONO_GC_DEBUG=` | `print-allowance`, `print-pinning`, `print-gchandles`, `nursery-canaries`, `heap-dump=...`, `binary-protocol=...`, level `0-9`, `no-managed-allocator` / `managed-allocator`, `disable-minor`, `disable-major`, ... | writes to stderr (also redirected into launcher.log); `print-allowance` logs the computed major allowance on each GC - useful to see what a nursery change does |

Invalid values print `Warning: In environment variable 'MONO_GC_PARAMS': ... - Using default ...` to
stderr (launcher.log), so a typo is visible.

Other environment knobs read by the runtime / launcher / managed code (settable via the same
`[mono] env` line):

| variable | where read | use |
| --- | --- | --- |
| `DOTNET_PROCESSOR_COUNT` | `mono_cpu_limit()` (`utils/mono-proclib.c:209-230`) | caps `mono_cpu_limit()` (gates parallel major workers / simple-par); default = detected cores (3 on Switch per `multicore-parallelism.md`) |
| `STARDEWMAPI_JSON_WORKERS` (default 2), `STARDEWMAPI_JSON_PIN` | `SaveJsonParallel.cs:29,48` | parallel JSON `locations` decode worker count / pinning; affects the 4.0-5.0 s `xml.deserialize` phase |
| `STARDEWMAPI_XNB_PREFETCH=0`, `STARDEWMAPI_XNB_CACHE_MB=<n>` (16), `STARDEWMAPI_XNB_PREFETCH_LOG=0` | `XnbPrefetch.cs` (`monogame-asset-load.patch:56-82`) | A/B prefetch off, cache budget, silence summary |
| `MESA_VK_ENABLE_SUBMIT_THREAD=1` | NVK (`multicore-parallelism.md` sec 2) | moves `vkQueueSubmit` to a worker thread; FPS experiment, unrelated to load |
| `MONO_LOG_LEVEL` / `MONO_LOG_MASK` | only with `[mono] runtime_logging = true` | noisy runtime tracing, not for perf runs |

No other GC/env/ini knobs were found in `mono-nx` or `dotnet_runtime-v9023` (checked
`metadata/gc.c`, `sgen/*.c`, `metadata/sgen-mono.c`, `utils/mono-proclib.c`, `core.c`).

---

## 4. Allocation reductions worth trying

| where | allocation / cost | measured evidence | proposal | expected |
| --- | --- | --- | --- | --- |
| JSON save decode (`SaveJsonCodec` generated reader), `xml.deserialize` 4.0-5.0 s | ~60 MB allocated per parse on the host probe (`multicore-parallelism.md` sec 1); 4,464/4,464 marks do not touch it; unchanged between v2 and final2 | largest real load phase (~40 % of the clean load) | first try SGen knobs (section 3.3 / P1-1) on the JSON phase; then reduce reader allocations (string/box reuse, skip constructing temporaries for skipped values) and A/B `STARDEWMAPI_JSON_WORKERS=0/1/2`; the parallel decoder prototype is already in `SaveJsonParallel.cs` | GC knobs: unknown, likely 0.2-1 s; allocation reduction: proportional to MB removed |
| periodic update bursts in world (44-90 ms, `heapDelta` +276..+585 kB per event, every ~10-20 s; also `update` 15-25 ms baseline on Farm) | ~0.3-0.6 MB per event plus unknown CPU | rows 4707/4797/4893/4939/5064/5067/5092/9663/14033 and sub-cut rows listed in 2.3 | identify the caller first: stack sample in update, or an A/B run with the NPC Map Locations mod disabled in SMAPI; check whether it is a game clock/save or mod refresh | removes the 18-20 ms avg windows and most "fps dips to ~50" if it is a mod refresh |
| `GameLocation.drawWater/drawFloorDecorations/...` `RemoveAll`/`RemoveWhere` lambdas (closure + 2 delegates per call, ~0.5-1 kB/frame = 30-60 kB/s) | per-frame garbage feeding `g0` every ~2 s | `fps-hotpaths-phase2.md` sec 2.5 (static analysis; not visible as a stall in this log) | closure-free rewrite (game-logic edit, needs behaviour test) | small alone (g0 pauses not visible as stall); do only if GC pauses show up after the profiler stall is removed |
| `UpdateWhenCurrentLocation` closures / `objects.Values` | measured only | `fps-hotpaths-phase2.md` sec 2.5 | closure-free rewrite if `loc.upd`/`obj.upd` grow after other fixes | small |
| `FpsProfile.Print` strings | ~a few hundred short strings / s | only exists with `--fps-profile` | remove `GC.GetTotalMemory` (P0), keep pass opt-in; optional single `StringBuilder`/`string.Format` if the pass stays on | removes the 1 Hz stall; string churn is secondary |
| XNB prefetch worker | 39.75 MB decoded once on a background thread, 4 MB retained | section 1.5 | keep; fix counters to see reload hits | cold load ~4 s faster |

The user accepts a larger NRO if it is faster: none of the items above requires shrinking code; the
GC/nursery experiments are config-only, the JSON/update work is managed code, and the profiler/log
fixes are small C#/C edits. No size trade-off is needed for any of them.

---

## 5. Instrumentation: keep / change / drop

| instrumentation | verdict | change |
| --- | --- | --- |
| `FpsProfilePass` (`--fps-profile`) | **keep, opt-in only; not in release** | **remove `GC.GetTotalMemory(false)` from `EmitPrint`** (IL lines 1023-1038; `heapLast`/`heapDelta` field and the `EmitInit` heap init) - or sample only on the first window / every Nth window. Optionally add a `Print` begin/end measurement slot to confirm the fix, and print `heapDelta` only as a coarse every-10-windows value. Keep everything else (20 slots, max line). |
| `SaveTimingPass` (`--save-timing`) | **keep the v2-level 23-mark set; make per-map/per-NPC marks a separate flag** | split `--save-timing-verbose` (the ~4,460-mark set: `gm.*`, `npc.*`, `char.init`, `npc.schedraw`) from the phase marks; or build them behind a separate pass id so `stage_patch.sh` cannot enable both silently. Coverage is already complete: the post-`locations.end` tail is the seasonal refresh (80 `gm.season` + 38 `npc.seasondialogue` pairs) and the pre-migrate slice has its 7 `gm.loadobjects` marks; nothing in the clean load is unmeasured. |
| `io_util.c` logging | **make the SD log buffered** | replace `_IONBF` (`:235`) with `_IOFBF` (8-16 KB buffer via `setvbuf`, or accumulate in `file_log_write` and write in >=1 KB chunks); add `fflush(file_log_handle)` in `fatal_error`, `Mono_unhandledExceptionHook`, `on_mono_log(fatal)`, `mono_nx_exit`, `application_force_exit` and `io_stdio_finish` (which already `fclose`s), plus a periodic flush (e.g. every 250-500 ms from an existing loop/thread or when the game frame runs). Warn: the reason for `_IONBF` (`io_util.c:229-234`) is that libnx exit/abort paths skip stdio flush - a pure `_IOFBF` change without those flushes reintroduces lost tails. |
| `XnbPrefetch` | keep + **make reuse measurable** | 1) print `GetStatsLine()` again at each `load.done`/save-timing end mark (or expose a call `XnbPrefetch.LogStats()` from the ContentReaders load path); 2) in `TakeDecompressed` count key-not-found and `Volatile.Read(ref entryCount)==0` calls as separate `statLookupMiss`/`statEmpty` counters, and log per-load counts; 3) log `hitsRetained`/`hitsConsumed` split per load. |
| `mg-profile` (`MGRUNTIME_PROFILE=1`) | unchanged (not used in this run) | - |

---

## 6. Prioritized recommendations

**P0-1 - Remove the heap walk from the 1 Hz print (kills the 55-75 ms/s stall).**
`FpsProfilePass.EmitPrint`: drop `GC.GetTotalMemory(false)`/`heapDelta` (or sample every 30th
window). Expected: every post-load region `avg` 16.3-16.4 ms, `fps-profile-max: frame` < 10 ms in
steady windows (only genuine update/draw hitches remain); world 60 fps instead of 57. Release builds
must simply not enable `--fps-profile`.

**P0-2 - Fix the verbose logging cost (recovers ~12 s per load and ~11 s in the new-game block).**
(a) `SaveTimingPass`: make per-map/per-NPC marks opt-in behind a separate verbose flag; keep the
23-mark phase set (~60 ms per load). (b) `io_util.c`: buffer the SD log and flush on the explicit
paths (section 5). Expected after both: load1 ~10.5-11 s, load2 ~10 s, new-game block ~4 s + save
0.6 s; with only (a) the same numbers are reached because the marks are gone (buffering additionally
speeds up anything else that logs, e.g. SMAPI, without touching mark counts).

**P0-3 - Make prefetch reuse measurable and confirm the reload verdict.**
Second `GetStatsLine()` at `load.done`, counters for every `TakeDecompressed` lookup (hit retained,
hit consumed, empty table, key miss, claimed, wait, failed). Run one A/B with
`[mono] env = STARDEWMAPI_XNB_PREFETCH=0` on the same clean save and compare `addlocations` /
`characters` after marks are cheap. Keep prefetch on either way (cold load win is real).

**P1-1 - GC knob A/B (config only, no NRO size change).** Edit `src/native/aot_config.ini`
`[mono] env = ...`, one value per boot/build, same save/route, with P0-2 applied so load phases are
readable:
1. `MONO_GC_PARAMS=nursery-size=16m,minor=simple-par` (parallel minor on 2 worker threads + 4x
   nursery; fewest moves, first choice for the 4.0-5.0 s JSON phase and load phases).
2. `MONO_GC_PARAMS=nursery-size=32m,minor=simple-par`.
3. `MONO_GC_PARAMS=nursery-size=16m,minor=simple-par,major=marksweep-conc-par`.
4. `MONO_GC_PARAMS=mode=throughput`.
5. Diagnostic only: `MONO_GC_DEBUG=print-allowance` (one line per GC in launcher.log) together with
   the above to see the allowance/nursery effect; do not ship it (stderr writes are unbuffered too).
6. Optional: `no-lazy-sweep` only if post-P0-1 frames still show GC-correlated stalls; expected
   memory cost +12-28 MB for a bigger nursery - fine against the 1592 MB mono heap.
Verify each run: log contains `stardewmapi-nx: env MONO_GC_PARAMS=...` before
`stardewmapi-nx: mono_jit_init`, no `Warning: In environment variable 'MONO_GC_PARAMS'` line,
`xml.deserialize`, `addlocations`, `characters`, total load, `g0/g1` counts and steady-window stall
distribution compared with the previous run.

**P1-2 - Re-measure the clean-load breakdown with the v2 mark set only, then confirm the prefetch A/B**
(after P0-2, with marks cheap): expect `xml.deserialize` 3.9-5.0 s, `addlocations` 1.8-2.2 s,
`characters` 2.9-3.3 s, post-locations tail 0.1-0.3 s, total 9.6-10.6 s. If `addlocations` reload is
still ~2.0 s with prefetch on, the remaining ~2 s is map tbin/tilesheet/object construction, not XNB
decode.

**P2 - Chase the remaining hitches after P0/P1:**
- periodic 44-90 ms update spikes with +0.28..+0.59 MB allocations (world1/2/3, every ~10-20 s):
  identify caller (A/B without NPC Map Locations, or a sampling profiler / targeted update marks);
- single 242-264 ms update stalls at return-to-title / warp (L5103, L9683), 249 ms at L4850, 127-350 ms
  title-menu hitches (L180, L197), 2.8-3.0 s title freezes (L9699-9707), 7.9 s/6.4 s new-game/NewDay
  update stalls (L12455, L13986);
- closure allocations in `UpdateWhenCurrentLocation` / draw lambdas if GC pauses remain after the
  above (they are not visible as stalls in this log).

---

## 7. Hardware verification checklist

Build: `final2` + P0 changes (print heap sample removed, `--save-timing` phase-only unless verbose,
buffered log with flush paths). Install NSP to SD, same save `Deepland_457105222`, ru-RU, same route
(load -> wait ~30 s -> warp to Farm -> wait ~25 s -> return to title -> load again -> wait ~15 s ->
return to title -> new farm/NewDay if needed). Pull `launcher-*.log` and run
`python tools/hw-log-summary.py <log> --v2 <v2>`.

| check | expected after P0 |
| --- | --- |
| total `save-timing:` marks with default flags | ~46-60 (2 loads x ~23 + boundaries), not 13,237 |
| load 1 `load.begin`..`load.done` | 10.3-11.2 s (was 22.6 s) |
| load 2 `load.begin`..`load.done` | 9.6-10.3 s (was 22.1 s; v2 10.1 s) |
| load 2 `addlocations` / `characters` | ~1.8-2.2 s / ~2.9-3.3 s |
| load 2 `xml.deserialize` | 3.9-4.1 s (unchanged expected) |
| new-game + NewDay block | active span ~4 s (was 15.2 s); mark count ~<30 unless verbose |
| steady world/title-after windows | 0 windows with stall > 20 ms (was 249/249 post-load); `max frame` median < 10 ms in world1 pre-warp/world2/world3 |
| steady window `avg` | 16.2-16.6 ms in world (60-61 fps), title 16.6-16.7 ms |
| `avg >= 18 ms` windows | only the update-hitch rows listed in 2.3 (no print rows); 4707/4797/4893/4939/5064/5067/5092/9663/14033 still expected until P2 |
| `xnb-prefetch:` lines | 1) title drain line as before (223 decoded, ~0.9 s, 0 failed) 2) new per-load summary showing hits/misses; reload map hits > 0 if the retained cache works |
| buffered log | log tail still present after a normal exit **and** after a forced abort/fatal path (test one) |
| per GC experiment (P1-1) | log shows `stardewmapi-nx: env MONO_GC_PARAMS=...`; no SGen `Warning: ...` line; record `xml.deserialize`, `addlocations`, `characters`, total, `g0`/`g1` counts, steady stall distribution |

---

## 8. Confidence summary

| # | finding | confidence |
| --- | --- | --- |
| 1 | Load regression 22.1/22.6 s vs v2 10.1 s is the 4,464 verbose marks per load at ~2.4-2.8 ms/mark (unbuffered SD log); clean reload returns to ~9.6-10.6 s (central 10.0 s) | **high** (regression 2.69-2.72 ms/mark consistent across phases; controls unchanged) |
| 2 | The 1 Hz 55-75 ms frame stall (and 41-45 ms on title after load) is `FpsProfile.Print` -> `GC.GetTotalMemory(false)` -> `major_iterate_objects` walking the major heap; cost at boot is 0.24-3.6 ms with the same code | **high (~0.85)**; discriminator: remove the heap sample, expect max frame <10 ms |
| 3 | World 57 fps = base 16.3-16.4 ms + one stall per window; without it avg 16.3-16.4 ms (60-61 fps) | **high** (exact identity avg = base + stall/frames) |
| 4 | FPS dips to 18-20 ms avg come from 44-90 ms update spikes allocating 0.3-0.6 MB; dips to ~40-45 fps are warp/return-to-title/2.8-3.0 s freezes | **high** for timing; **low** for the cause of the update spikes (caller not identified) |
| 5 | XNB prefetch: 223 assets/39.75 MB decoded in 906 ms on a background thread at title; cold first load ~4.2 s faster than v2; reload gain 0 (within +/-0.1-0.2 s); `hitsRetained=0` at title uninformative | **high** (cold), **medium** (reload 0 gain), counters needed to confirm |
| 6 | New-game/NewDay block spends 4,237 marks / 15.2 s active (Stopwatch), ~11.4 s of it logging | **medium-high** (Stopwatch vs wall clock 50 s discrepancy noted) |
| 7 | SGen knobs in 3.3 are parsed by this fork; defaults are concurrent major + serial 4 MiB static nursery; effect on hardware not yet measured | **high** for availability, **unknown** for gain |
