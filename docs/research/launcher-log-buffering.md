# Launcher log buffering — non-blocking SD log writer (`io_util.c`)

**Status:** implemented on branch `work/perf-logging` (base `main` @ a09d4aa). Native code compile-checked with the
toolchain image (`aarch64-none-elf-gcc`, `-Wall -Wextra -Wpedantic -Werror`), buffering logic covered by a host test
(`tests/native/log_sink_test.c`, PASS), full solution builds; hardware verification is pending the next NSP build
(see §7).

Evidence log from the `final2` NSP build:
`C:\Users\DreadLord\Downloads\Nintendo\build-final\hw-logs2\launcher-20261222-184815.log`
(14,053 lines, 889,997 bytes, `save-timing` + `fps-profile` enabled).

---

## 1. Root cause

`src/native/shared/io_util.c` redirected newlib stdout/stderr to `file_log_write()`, which calls `fwrite()` on a
log `FILE*` set to **`_IONBF`** (unbuffered). The `_IONBF` choice was deliberate: the libnx exit path
(`svcExitProcess` / `__libnx_exit`), `abort()` and Mono's `g_error()` do not flush stdio streams, so a default
4 KiB-buffered `FILE*` lost the last partial block on every abnormal exit. The cost on Switch is that **every
`printf` / `Console.WriteLine` line is one write syscall to the SD card (~1 ms each)** on the calling thread.

The `final2` run quantifies it:

| measurement (from `launcher-20261222-184815.log`) | value |
|---|---:|
| `save-timing:` lines in 3 loads | **13,237** (~4,412 per load) |
| log time attributable to those lines at ~1 ms/write | **~13 s** over the run |
| `load.newgame.addlocations` (load 1 / load 2 / load 3) | **8,255 ms / 8,672 ms / 6,784 ms** (v2 baseline 1.97 s) |
| `load.locations.characters` (load 1 / load 2) | **6,755 ms / 7,352 ms** (v2 baseline 3.14 s) |
| `load.begin` → `load.done` (load 1 / load 2) | **22,655 ms / 22,068 ms** (v2 reload ~10 s) |
| `fps-profile:` / `fps-profile-max:` lines (2 pairs/s) | 297 + 297 = 594 lines (~297 s) |
| worst frame per window, in world after load (237 windows, index ≥ 60) | **median 83 ms** (p10 72 ms, p90 93 ms; 237/237 ≥ 40 ms) |
| worst frame per window, title screen before any load (no `save-timing`, 2 lines/s) | **~20 ms** (`frame=20119–22071us`) |
| main thread priority / core mask (logged at startup) | `prio=0x2C`, `core=0`, `mask=0x1` |

Inside `addlocations` and `characters` the dense per-location / per-NPC detail marks (`gm.create.*`,
`gm.season.*`, `npc.schedraw.*`, …) are far more frequent than 4.4 k lines/load suggests: load windows average
~200–400 `save-timing` lines/s, i.e. the game thread spends a large part of those phases blocked in SD write
syscalls. In world the two `fps-profile` lines/s were accompanied by a ~70–90 ms frame every second whose time was
spent *after* the profiled slots. The log writer batching removes the two unbuffered `Console.WriteLine` SD
writes; a follow-up analysis on this branch found the dominant part of that frame was actually
`FpsProfile.Print`'s `GC.GetTotalMemory(false)` (`heapDelta`): on Mono it walks the whole major heap under
`LOCK_GC` (60–75 ms in world; see `fps-hotpaths-phase2.md` §2.8). That call was replaced with the O(1)
`GC.GetTotalAllocatedBytes(false)` (`allocDelta`), so the 1 Hz stall is fixed by the two changes together, not
by the log writer alone. Title screen before load had no spike.

Note also that the launcher's own `io_debugf`/`printf` and SMAPI/launcher console output go through the same
unbuffered `write`, so the fix applies to all of them.

---

## 2. Design

All in `src/native/shared/io_util.c` plus the new header-only `src/native/shared/log_sink.h` (header-only because the
native `Makefile` has a fixed `SHARED_SOURCES` list owned by another change; no Makefile edit is needed).

```
printf / Console.WriteLine
  └─ newlib stdout (_IOLBF, own FILE lock, unchanged)
       └─ file_log_write()               [game / mono / launcher threads]
            └─ mutexLock(log_buf_mutex)
                 log_sink_put(): memcpy into the active 32 KiB buffer (sub-µs, never waits on SD)
                 (overflow only: flush synchronously under log_io_mutex, then append)
            └─ mutexUnlock(log_buf_mutex)
       └─ (background) log_writer_main() [low-priority libnx Thread, prio 0x2F]
            every 100 ms: lock log_buf_mutex → swap active <-> spare, spare_busy = true → unlock
                         lock log_io_mutex → fwrite(spare) → unlock log_io_mutex
                         lock log_buf_mutex → spare_busy = false → unlock log_buf_mutex
```

- **Double buffer:** two static 32 KiB buffers (`log_buf_mem[2][32 KiB]`, 64 KiB static BSS total), each wrapped in
  a `log_sink` (`log_active`, `log_spare`; `log_sink.h` holds `buf/cap/len` + write callback). Producers append to
  `log_active` under `log_buf_mutex` (memcpy + length update only). The writer swaps the buffers under
  `log_buf_mutex` and writes the detached `log_spare` holding only `log_io_mutex`. **The game thread never waits for
  the writer's SD write on the normal path** — only for the short `log_buf_mutex` critical section.
- **Thread:** created in `io_stdio_to_file()` — which runs from `application_initialize()` in `main()`, after libnx
  has started its thread/scheduler services (and before stdio is redirected, so no output can arrive while the
  buffers/mutexes are half-initialised). `threadCreate(&log_writer, log_writer_main, NULL, NULL, 16 KiB, prio 0x2F,
  cpuid -2)` and then **`threadStart(&log_writer)`** — libnx `threadCreate` only creates the thread in a paused state (`threadStart` -> `svcStartThread` is required; without it the writer never ran, the log stayed at the 21-byte header and `io_stdio_finish()` hung forever in `threadWaitForExit` — hardware bug found and fixed 2026-12-23); `stack_mem == NULL` makes libnx allocate the stack + TLS/reent (verified in this SDK's
  `switch/kernel/thread.h`). Main thread priority is 0x2C on hardware; 0x2F runs below it (higher number = lower
  priority) and only gets CPU when nothing else needs it; `-2` = default core. The thread is joined in
  `io_stdio_finish()` (`log_writer_stop = true`, `threadWaitForExit`, `threadClose`).
- **Flush triggers:**
  1. background thread every **100 ms** if the active buffer is non-empty (latency bound: ≤100 ms behind);
  2. producer-side synchronous flush when the active buffer would overflow (hard bound: 32 KiB per half;
     backpressure keeps line order). A `printf` larger than 32 KiB is written directly in one call after flushing
     pending data. Overflow needs > 32 KiB produced in one 100 ms tick (320 KiB/s; the `final2` load burst peaks
     around ~25–30 KiB/s), or a starved writer (≥100 ms without CPU);
  3. `io_stdio_finish()` (called from `application_terminate()`): stop + join writer, then under both locks flush
     both buffers, `fflush`, `fclose`, `file_log_handle = NULL` — a late `printf` on another thread either lands
     before the flush or sees `NULL` and returns `-1`;
  4. `atexit(log_flush_all)` registered when the writer starts: flushes under both locks on `exit()` paths that skip
     `io_stdio_finish` (if the writer owns `log_spare` at that instant, `log_spare_busy` is true and that in-flight
     buffer is left to the writer; see §3).
- **Header:** `--- starting log ---\n` is written synchronously to the fresh unbuffered `FILE*` before stdio is
  redirected and before the writer starts, so the file always exists on disk from the start and the header is first.
  After redirect, one line `stardewmapi-nx: log writer thread started (prio 0x2F)` (or `... failed, log writes are
  synchronous` on the fallback) is logged so hardware runs can confirm which path is active.
- **Concurrency / locks:** two libnx `Mutex`es, fixed order **`log_buf_mutex` → `log_io_mutex`**. `log_active`,
  `log_spare`, `log_spare_busy`, `log_writer_stop` are under `log_buf_mutex`; every `fwrite` on `file_log_handle` is
  serialised by `log_io_mutex` (only one writer at a time; the `FILE*` itself is `_IONBF`). The writer never holds
  `log_io_mutex` while locking `log_buf_mutex` (it releases the I/O lock before clearing `log_spare_busy`), so the
  order cannot deadlock. The writer does not touch stdout/stderr. newlib gives each `FILE` its own recursive lock
  (`sys/stdio.h`: `_flockfile(fp)` → `__lock_acquire_recursive((fp)->_lock)`), so the game thread holding stdout's
  lock while entering `file_log_write` cannot deadlock with the writer locking `file_log_handle`'s lock.
- **Fallback:** if `threadCreate`/`threadStart` fails, `log_writer_started` stays false and `file_log_write` writes through
  synchronously under `log_buf_mutex` — the old `_IONBF` behaviour, no data loss.
- **Managed side unchanged:** `SaveTiming.Mark` and `FpsProfile.Print` (`Console.WriteLine` through newlib's
  `_IOLBF` stdout) still deliver each line to `file_log_write`; the line format/labels are untouched and all
  `save-timing` detail marks stay enabled by default. Their per-line cost on the game thread is now a mutex lock
  + `memcpy` instead of a ~1 ms SD write. `FpsProfile.Print`'s ~80 small string concats/s are negligible and were
  left as-is (no format/IL churn).

### Files

| file | change |
|---|---|
| `src/native/shared/log_sink.h` | new: header-only batching buffer (`log_sink_init/put/flush/pending`), host-testable, not thread-safe by itself; `log_sink_put` reports a failed overflow flush |
| `src/native/shared/io_util.c` | double 32 KiB buffer + `log_buf_mutex`/`log_io_mutex`; `file_log_write` appends to the active buffer, overflow flushes synchronously; background writer thread swaps and flushes every 100 ms; `io_stdio_finish` stops the writer, flushes both buffers and closes under both locks; `atexit` flush; header written first; fallback sync writes |
| `src/native/shared/io_util.h` | comments on `io_stdio_to_file` (batched) and `io_stdio_finish` (stops writer, flushes) |
| `tests/native/log_sink_test.c` | new host self-check (7 cases: buffering, exact capacity, overflow ordering, >capacity bypass, write failure/drop, empty ops, failed overflow flush + oversized write) |
| `docs/research/launcher-log-buffering.md` | this document |

No changes to `src/native/main.c`, `switch_saves.c`, `Makefile`, `scripts/*`, or the managed passes (`SaveTimingPass.cs`,
`FpsProfilePass.cs` and their tests are untouched).

---

## 3. Crash-tail trade-off

The old `_IONBF` choice guaranteed that every line already printed was on SD even if the process died via
`svcExitProcess`/`abort()`/`g_error()` without flushing stdio. Batched logging trades that for speed:

| exit path | log tail loss (new) |
|---|---|
| normal `application_terminate` → `io_stdio_finish()` | none (writer joined, both buffers flushed and closed) |
| `exit()` (`atexit` runs) | none for the active buffer; an in-flight `log_spare` owned by the writer completes if the writer runs before teardown; at most one 32 KiB buffer otherwise |
| hard crash / `svcExitProcess` / `abort` / power loss | **≤ 64 KiB (both buffers) or ≤ 100 ms of output** (whichever is smaller) |

On the `final2` log, 100 ms of the heaviest `save-timing` burst is a few KB and an in-world second is ~2 lines
(~250 B), so the practical in-world loss is ~2 lines; during a crash inside `addlocations` at most ~32–64 KiB
(~1,000 `save-timing` lines) could be missing. For a diagnostic log that is an acceptable trade for removing seconds
of stall and the per-second frame hitch. If the tail is ever needed around a known crash point, the three constants
(`LOG_BUF_CAPACITY`, `LOG_FLUSH_INTERVAL_NS`, `LOG_WRITER_PRIORITY` at the top of the writer block in `io_util.c`)
are the only knobs.

---

## 4. Expected hardware effect

- **Load:** the ~1 ms/line write cost disappears from `load.newgame.addlocations` and
  `load.locations.characters`. From the log, `addlocations` (8.3–8.7 s now vs 1.97 s in v2) and `characters`
  (6.8–7.4 s vs 3.14 s, load 1) carry most of the 13,237 writes; removing them should bring total load from ~22 s
  back toward the ~10 s v2 reload, and possibly below it if the remaining detail marks have any residual cost (they
  are now ~microseconds each). `save-timing` detail marks stay enabled by default.
- **In world:** the 2 `fps-profile` lines/s no longer block the frame on SD, and `FpsProfile.Print` no longer
  calls `GC.GetTotalMemory(false)` (replaced by `allocDelta` from `GC.GetTotalAllocatedBytes(false)` — the
  follow-up on this branch, `fps-hotpaths-phase2.md` §2.8). The measured in-world median `avg` of 17.53 ms
  (with the ~70–90 ms stall in every window) should drop to ~16.3–16.4 ms / 60 fps, and the worst frame back to
  the title-screen/normal range (~17–23 ms) — leaving only the background writer's SD writes on the
  low-priority thread (and an occasional 1 SD write on the game thread only if the game produces > 32 KiB/100 ms
  of log, which nothing does in normal play).
- **All other logging** (SMAPI, launcher, mods) gets the same batching.

---

## 5. Host / build verification (done)

Host self-check (no framework, same style as `tests/native/log_path_test.c`):

```
cc -std=gnu17 -Wall -Wextra -Wpedantic -Werror -I src/native/shared \
   tests/native/log_sink_test.c -o log_sink_test
./log_sink_test
# log_sink_test: PASS
```

Toolchain image `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`, devkitA64 `aarch64-none-elf-gcc` with the
`Makefile`'s `SHARED_CFLAGS` (`-Wall -Wextra -Wno-unused-parameter`) plus `-Wpedantic -Werror`:

```
aarch64-none-elf-gcc -g -O2 -std=gnu17 -ffunction-sections -fdata-sections \
  -march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE \
  -D__SWITCH__ -DU_DISABLE_RENAMING=1 -DDLSHIM_DISABLE=1 \
  -Wall -Wextra -Wpedantic -Wno-unused-parameter -Werror \
  -I src/native -I src/native/shared \
  -isystem /opt/mono-nx-sdk/dotnet_runtime/artifacts/bin/mono/libnx.arm64.Release/include/mono-2.0 \
  -isystem /opt/mono-nx-sdk/icu/libnx/include \
  -isystem /opt/devkitpro/libnx/include -isystem /opt/devkitpro/portlibs/switch/include \
  -c src/native/shared/io_util.c -o /tmp/io_util.o
# IO_UTIL_OK  (0 warnings)
# size: text=4927 data=260 bss=65758 (64 KiB buffers + ~222 B sink/mutex/thread state)
```

`nm` on the object shows `threadCreate`, `threadWaitForExit`, `threadClose`, `mutexLock`/`mutexUnlock` and
`svcSleepThread` referenced from libnx, `fwrite` from newlib, and `log_sink_*` inlined into `io_util.o`.

libnx API note: this SDK's libnx has `threadCreate(t, entry, arg, stack_mem, stack_sz, prio, cpuid)` (7 args, creates the thread paused — call `threadStart(t)` to run it),
`stack_mem = NULL` + size for libnx-allocated stack) and `threadWaitForExit(Thread*)` (one arg).

---

## 6. Full solution build / tests

Run in the worktree with the `external\Switch-Smapi` junction (removed again before commit):

```
dotnet build StardewMAPI-nx.sln -c Release
dotnet test  StardewMAPI-nx.sln -c Release --no-build
```

Result: build clean (0 warnings, 0 errors). Tests: all projects pass except one pre-existing Windows-checkout
failure unrelated to this branch: `StardewMAPI.Nx.Proxies.Tests.GeneratorTests.Generate_SourceIsDeterministic`
(`Assert.DoesNotContain("\r\n")`, CRLF in the generated source; no managed or generator files changed here).
`StardewMAPI.Nx.GamePatcher.Tests` (194 tests, including `SaveTimingPassTests` and `FpsProfilePassTests`) passes,
confirming the log labels and `Console.WriteLine` calls are unchanged.

---

## 7. Hardware verification (pending)

Build an NSP with `--save-timing` (and `--fps-profile` for the stutter check), load a save twice, return to title,
load again, then check the launcher log:

1. The log starts with `--- starting log ---` followed by `stardewmapi-nx: log writer thread started (prio 0x2F)`
   (if the second line says `... failed, log writes are synchronous`, the thread was not created and the old
   synchronous path was used — report it).
2. `save-timing: load.newgame.addlocations.begin/end`: duration back to ~2 s or lower (was 8.3–8.7 s).
   `load.locations.characters.begin/end`: back to ~3 s or lower (was 6.8–7.4 s). `load.begin`→`load.done`: ~10 s
   or less (was ~22 s), for both the reload and a fresh boot load.
3. `fps-profile-max: frame=…us` per second in world: no repeated 40–90 ms spike (was 237/237 in-world windows);
   the median worst frame should be ~17–23 ms, and the `fps-profile:` average should sit at ~16.3–16.7 ms
   (60 fps) in world. The `fps-profile:` line ends with `gc=g0/g1/g2 allocDelta=<n>kB` (no `heapDelta`; `allocDelta`
   updates only in windows with a GC and is 0 otherwise).
4. Log completeness: the same number of `save-timing` labels is present as before (e.g. `gm.create.*`,
   `npc.schedraw.*` counts unchanged); the tail after `Terminating application` / clean shutdown is present, and
   lines are in order with no lost or split lines.
5. Optional: `time` a hard power-off mid-load and confirm at most ~64 KiB of tail is missing (expected).
6. Regressions: run a log with only SMAPI/launcher output (no diagnostic passes) and confirm normal startup/shutdown
   logs are complete and ordered.

---

## 8. Remaining risks / follow-ups

- **Crash tail** (§3): bounded data loss on abnormal exit; not the unbuffered guarantee of before.
- **Shutdown latency:** `io_stdio_finish()` waits for the writer's 100 ms sleep tick (≤100 ms) before joining the
  thread. Acceptable at process exit; could be shortened with a libnx event/UEvent if it ever matters.
- **Overflow backpressure:** when the active 32 KiB buffer fills, the producer flushes synchronously while holding
  both locks (one SD write on the game thread, and other producers wait for it). This requires > 32 KiB of log in
  one 100 ms tick or a writer starved for ≥100 ms; the observed load burst is an order of magnitude below that.
  Under normal play the game thread only ever takes `log_buf_mutex` for a memcpy.
- **Thread priority `0x2F` / stack 16 KiB** are assumptions tuned for this launcher (main thread 0x2C on hardware,
  core 0). If the writer is starved on hardware (overflow visible as load still slow), lower the priority number
  (e.g. 0x2D) or raise `LOG_BUF_CAPACITY`. If the thread cannot be created, the code falls back to synchronous
  writes and logs `log writer thread failed, log writes are synchronous`.
- **`atexit` on libnx:** only helpful on `exit()` paths; the libnx abnormal exit paths still skip it, hence the
  ≤64 KiB / ≤100 ms bound stands for those.
