# SGen GC tuning for the Switch launcher (`MONO_GC_PARAMS`)

Status (2026-12-22): config-only change on branch `work/gc-tuning` (base `main` @ `a09d4aa`).
`src/native/aot_config.ini` now sets the primary candidate
`MONO_GC_PARAMS=nursery-size=16m,minor=simple-par`; no runtime/managed code was changed and no
NRO size change is expected (only the RomFS `aot_config.ini` text differs). Hardware A/B not run yet.

Inputs: `docs/research/hw2-fps-load-analysis.md` (wrong in one detail: the runtime sees **3** usable
cores, not 4 - see 1.2), `docs/research/multicore-parallelism.md`, the HW run
`build-final/hw-logs2/launcher-20261222-184815.log`, and the mono source in
`dotnet_runtime-v9023` / `mono-nx`.

---

## 1. What this build actually supports (verified in source and in the SDK archive)

### 1.1 Compile-time SGen configuration

| fact | evidence |
| --- | --- |
| default major = **concurrent marksweep** (`SGEN_MAJOR_CONCURRENT`) | `dotnet_runtime-v9023/src/mono/CMakeLists.txt:112` (`HAVE_CONC_GC_AS_DEFAULT 1`), `src/mono/mono/sgen/sgen-conf.h:109-112` |
| default sweep = **concurrent**; default minor = **serial `simple`**; nursery = **4 MiB static** (`dynamic_nursery = FALSE`) | `sgen-conf.h:237-239`, `sgen-gc.c:248-250`, `sgen-gc.c:1012-1027`, `sgen-gc.c:3352-3359` |
| concurrent parallel major (`marksweep-conc-par`) and split nursery are **compiled in** (not `DISABLE_*`) | `sgen-gc.c:3389-3400`; `nm -A libmonosgen-2.0.a` in the SDK image lists `sgen_marksweep_conc_par_init`, `sgen_split_nursery_init`, `sgen_simple_nursery_init`, `sgen_marksweep_conc_init` (each `T`, 1 hit) |
| nursery limits: power of two, `>= 512`, `< SGEN_MAX_NURSERY_SIZE (1<<35 = 32 GiB)` on 64-bit; default min/max for dynamic = 512 KiB / 32 MiB; parallel minor needs nursery `>= 1<<24` (16 MiB); `SGEN_PARALLEL_MINOR_MIN_NURSERY_SIZE` | `sgen-conf.h:175-182, 237-239, 256`, `sgen-gc.c:3600-3628`, `sgen-gc.c:1813` |
| default pause target 30 ms, margin 0.66; allowance floor = 4.0x nursery; heap-growth allowance 0.33; save target 0.5 | `sgen-conf.h:193-216, 241-250` |
| `sgen_thread_pool` max 8 threads / 3 contexts; **one shared pool whose size is `max(num_threads)` over contexts** | `sgen-thread-pool.h:16-17`, `sgen-thread-pool.c:268-282` |
| **Switch CPU count = 3** (`mono_cpu_count()` returns 3: cores 0-2; core 3 is the system core), both in source and in the built SDK object | `src/mono/mono/utils/mono-proclib.c:77-80`; `aarch64-none-elf-objdump -d mono-proclib.c.obj` -> `<mono_cpu_count>: mov w0, #0x3; ret` |
| `DOTNET_PROCESSOR_COUNT` caps `mono_cpu_limit()` only; `minor=simple-par` creates `mono_cpu_count()` workers (not `limit`), `marksweep-conc-par` creates `mono_cpu_limit()` workers | `mono-proclib.c:209-242`, `sgen-simple-nursery.c:151,183`, `sgen-marksweep.c:2834-2835,2998-3002` |

So with the **runtime defaults** (`HAVE_CONC_GC_AS_DEFAULT`): serial `simple` minor, 4 MiB static
nursery, concurrent major with 1 old-gen worker thread, plus 1 concurrent-sweep pool context. The shared
thread pool therefore holds `max(1, 1) = 1` worker thread (plus the main thread).

With `nursery-size=16m,minor=simple-par`: the nursery worker context requests 3 threads
(`mono_cpu_count()`), the old-gen conc context 1 and the sweep context 1, so the shared pool becomes
**3 worker threads** (`max(3,1,1)`), idle except during parallel minor. `marksweep-conc-par` would also
request `mono_cpu_limit()` = 3 old-gen workers in the same 3-thread pool (no extra threads beyond 3),
but those do marking work concurrently with the game loop.

### 1.2 `MONO_GC_PARAMS` keys parsed by this source

`mono-nx` applies `[mono] env` before `mono_jit_init`; SGen reads the variable in `sgen_gc_init`
(`src/mono/mono/sgen/sgen-gc.c:3505-3527` first pass for `major=`/`minor=`/`mode=`, then
`:3553-3726` for the rest). Parsed keys:

| key | accepted values | source |
| --- | --- | --- |
| `major=` | `marksweep`, `marksweep-conc`, `marksweep-conc-par` | `parse_sgen_major` `sgen-gc.c:3315-3332` |
| `minor=` | `simple`, `simple-par`, `split` | `parse_sgen_minor` `sgen-gc.c:3297-3313` |
| `mode=` | `balanced`, `throughput`, `pause` / `pause:N`; **cannot** be combined with `major=`/`minor=` (warning + presets win) | `parse_sgen_mode` `:3334-3350`, `init_sgen_mode` `:3412-3456`, conflict check `:3544-3547` |
| `nursery-size=N` | power of two, 512 B..32 GiB, `k`/`m`/`g` suffixes (case-insensitive, `utils/parse.c:29-82`); sets `min=max=N` and **disables** the dynamic nursery | `sgen-gc.c:3600-3628` |
| `max-heap-size=N`, `soft-heap-limit=N` | bytes with suffix | `sgen-gc.c:3575-3598`; `max-heap-size` must be >= 4x nursery (`sgen-memory-governor.c:563-568`) |
| `default-allowance-ratio=R` | 1.0..10.0 (default 4.0) | `sgen-gc.c:3638-3646` |
| `save-target-ratio=R` | 0.1..2.0 (default 0.5) | `sgen-gc.c:3629-3637` |
| `cementing` / `no-cementing`, `precleaning` / `no-precleaning`, `dynamic-nursery` / `no-dynamic-nursery`, `remset-copy-clear-par` (needs `minor=simple-par`) | flags | `sgen-gc.c:3648-3686` |
| `evacuation-threshold=P` (0-100), `lazy-sweep` / `no-lazy-sweep`, `concurrent-sweep` / `no-concurrent-sweep` | major collector | `sgen-marksweep.c:2370-2402` (defaults: `lazy_sweep = TRUE`, `concurrent_sweep = DEFAULT_SWEEP_MODE` = concurrent, `sgen-marksweep.c:181-202`) |
| `alloc-ratio=P`, `promotion-age=N` | split nursery only | `sgen-split-nursery.c` `handle_gc_param` |
| `stack-mark=precise` / `conservative`, `bridge-implementation=...`, `toggleref-test` | client | `src/mono/mono/metadata/sgen-mono.c:2734-2751` |

Traps:
- The usage text (`sgen-gc.c:3707`) lists `marksweep-par`, but `parse_sgen_major` does **not** accept it
  (`Unknown major collector` warning, falls back to the default). Use `marksweep-conc-par`.
- `minor=simple-par` is gated at compile time by `#ifndef DISABLE_SGEN_MAJOR_MARKSWEEP_CONC` and
  uses `mono_cpu_limit() > 1` (`sgen-gc.c:3360-3366`, `sgen-simple-nursery.c:151-156`); with a nursery
  `< 16 MiB` the parallel path is skipped silently at runtime (`sgen-gc.c:1813`).
- Unknown keys print `Warning: In environment variable 'MONO_GC_PARAMS': ... - Ignoring.` to stderr
  (`sgen-gc.c:3697`, `:3265-3278`), which lands in the per-run launcher log - use that to catch typos.
- `mode=throughput` = `simple-par` + `concurrent` + `dynamic-nursery` + `sgen_max_pause_time = 0`;
  `mode=balanced` = `simple` + `concurrent` + `dynamic-nursery`; `mode=pause:N` = `simple-par` +
  `concurrent` + `dynamic-nursery` with pause margin 0.5 (`sgen-gc.c:3412-3456`).
- Dynamic nursery growth (`sgen_resize_nursery`, `sgen-nursery-allocator.c:918-945`): doubles only while
  `2 * nursery < major_size / 4` (i.e. `nursery < major_heap / 8`), otherwise shrinks when the last
  minor pause exceeded `max_pause_time * margin` (30 ms * 0.66 by default). Max 32 MiB.
- Major allocation allowance (`sgen-memory-governor.c:79-131`): `allowance = max(heap * 0.33, 4 *
  nursery)`, so raising the static nursery from 4 to 16 MiB raises the minimum allowance before the
  next major from 16 MiB to 64 MiB.
- `MONO_GC_DEBUG` keys (`sgen-gc.c:3736-3880`): level `0-9` (optionally `level:file`), `print-allowance`,
  `print-pinning`, `print-gchandles`, `heap-dump=...`, `binary-protocol=...`, `nursery-canaries`,
  `verify-*`, `check-*`, `disable-minor`, `disable-major`, `coop-no-stack-scan`, etc. Default level is 0
  (`sgen-gc.c:313`), and `print-allowance` logs via `SGEN_LOG (0, ...)`
  (`sgen-memory-governor.c:126-130`), so `MONO_GC_DEBUG=print-allowance` alone prints
  `Surviving sweep: ... / Allowance: ... / Trigger size: ...` once per major GC. Level `1` adds every
  minor collection and is very noisy (unbuffered SD log writes).

---

## 2. How the value reaches SGen and survives staging

1. `src/native/aot_config.ini` `[mono] env = ...` is parsed by inih
   (`src/native/shared/third_party/ini/ini.c`) in `application_initialize()`
   (`shared/core.c:222-223, 249-258`). **inih treats ` ;` (whitespace followed by `;`) as an inline
   comment** (`ini.h:121-125`, `ini.c:67-72`), so multiple variables must be separated by `;` with **no
   space before it**; values may contain commas and `=` (only the first `=` splits name/value,
   `ini.c:221-232`).
2. `application_configure_mono()` (`shared/core.c:355-393`, called from `main.c:556`) splits on `;`,
   then first `=`, and calls `setenv(item, value, 1)` and logs `stardewmapi-nx: env KEY=VALUE`. This is
   after stdio redirection (`application_initialize`, `core.c:285-303`) and before `mono_jit_init`
   (`main.c:570-571`).
3. SGen (`sgen_gc_init`, `sgen-gc.c:3505`) calls `g_getenv("MONO_GC_PARAMS")` during domain init and
   `sgen_env_var_error` warnings go to stderr -> launcher log.
4. Staging: `scripts/stage_link.sh` never rewrites `aot_config.ini`; it copies `AOT/romfs`, `patch/romfs`
   and `prepare/overlay/romfs` (`stage_link.sh:502-511`). The Makefile (`src/native/Makefile:327-348`)
   picks the first of: staged `$(ROMFS_DIR)/aot_config.ini` > `NATIVE_OVERLAY_DIR/aot_config.ini` >
   `src/native/aot_config.ini`, and applies sed **only** to `^default_assembly = ` and
   `^file_io_redirect = ` lines. An overlay `overlay/romfs/aot_config.ini` still wins over the template -
   when A/B-testing on a prepare dir with an overlay config, change that file too.
5. Verified on the host: `bash tests/native/aot_config_gc_check.sh` compiles the real `ini.c` with a
   harness mirroring `core.c`'s split, validates the `MONO_GC_PARAMS` value against the rules above,
   simulates the Makefile sed with both `DEFAULT_ASSEMBLY` and `LAUNCHER_LOG` set (env line byte-identical
   and re-parsed identically) and runs `bash -n scripts/stage_link.sh`. It runs in the pinned toolchain
   image (`gcc`/`sed` only, no SDK):

   ```sh
   docker run --rm --platform linux/amd64 -w /repo \
     -v "$PWD:/repo" stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023 \
     bash tests/native/aot_config_gc_check.sh
   # PASS aot_config env: MONO_GC_PARAMS=nursery-size=16m,minor=simple-par
   # PASS Makefile sed keeps env line (staged default_assembly/file_io_redirect rewritten)
   # PASS bash -n scripts/stage_link.sh
   # ALL PASS
   ```

   The check also accepts the commented baseline / fallbacks B, C, D and rejects `mode=` combined with
   `minor=`, `simple-par` with `< 16m`, non-power-of-two nursery, unknown keys and ` ;` in the env line.

---

## 3. Chosen candidate and rationale

```ini
env = MONO_GC_PARAMS=nursery-size=16m,minor=simple-par
```

Why this one (conservative, config-only):
- **4x fewer minor GCs**: the static nursery goes from 4 MiB to 16 MiB. In the HW2 log steady world
  windows run `g0` at ~0.5/s (a minor every ~2 s); with the same allocation rate a 16 MiB nursery should
  make that ~0.12/s (every ~8 s). Fewer stop-the-world pauses, and each one is shorter-lived in total.
- **Parallel minor is free CPU**: a minor collection is stop-the-world, so the mutator threads are paused
  anyway; the 3 SGen worker threads only run while the world is stopped and cannot steal CPU from the
  game loop. `16m` is exactly `SGEN_PARALLEL_MINOR_MIN_NURSERY_SIZE` (1<<24), so the parallel path is
  actually taken (`>=` in `sgen-gc.c:1813`). Workers = 3 (`mono_cpu_count()`).
- **Fewer majors**: the allowance floor `max(heap * 0.33, 4 * nursery)` rises from 16 MiB to 64 MiB
  (`sgen-memory-governor.c:97-99`). For a small heap (< ~192 MiB) the major trigger threshold moves out;
  the 148.5 ms `g1` pause at the warp (HW2 2.3) and the post-load -46 MB heap drop are the kind of
  major/STW tail this delays. At a large heap (> 192 MiB) `heap * 0.33` dominates and the effect shrinks.
- **Memory cost is bounded and small**: the nursery is a fixed 16 MiB reservation (was 4 MiB), i.e.
  +12 MiB out of the 1592 MB mono heap (`sgen-gc.c:1036-1052`; `scan_starts` table ~16 KiB at 8 KiB
  granularity). No dynamic growth to 32 MiB.
- **Risk is limited to the parallel-minor code path**: `simple-par` was not previously exercised on
  libnx (concurrent major already runs the same worker pool with 1 thread). Async worker threads are
  ordinary 0x3B pthreads on the app core mask 0x7; audio (higher priority) still preempts. If it is
  unstable or crackles, fallback B keeps the nursery win with zero new threads.
- **Not chosen as primary**: `major=marksweep-conc-par` (runs up to 3 marking threads concurrently with
  the game on only 3 cores -> CPU contention during play; only worth it if major STW remains dominant);
  `mode=throughput` (dynamic nursery: small early, grows to at most `major_heap/8` -> up to 32 MiB; good
  fallback if a fixed 16 MiB at the title screen is undesirable).

Expected A/B deltas vs baseline (`nursery-size` unset, 4 MiB static serial):
- `g0` count over the same world interval: ~4x lower; `g1` completions: fewer or equal (depends on heap
  size vs the 64 MiB floor); `heapDelta` net in world: ~unchanged (+12 MiB reserved nursery shows up as
  heap before load); memory headroom still ~1.3 GB.
- Stall distribution: `fps-profile-max frame` / `update` spikes that coincide with `g0`/`g1` increments
  should shrink; the periodic 44-90 ms `update` bursts with +276..585 kB `heapDelta` are application
  allocations (not GC-driven) and should not change - treat them as the P2 caller hunt.

---

## 4. Hardware A/B plan

Use the fps-profile-only build (`--fps-profile` at bake/patch time, not a release build) on the same
save, route, camera and duration for every run. Note the profiler's own caveat from HW2: `FpsProfile.Print`
calls `GC.GetTotalMemory(false)`, which walks the major heap (~45-75 ms 1 Hz stall) - apply P0-1
(drop `heapDelta` from the print) before attributing hitches to GC, or at least ignore print windows.
`heapDelta` only exists in the profiler build, so it is a diagnostic, not a release signal.

For each run, edit **one line** in `src/native/aot_config.ini`, relink (`scripts/stage_link.sh`, or just
repack the RomFS/NSP with the new `aot_config.ini`; no managed/AOT rebuild is needed), boot, and confirm
in `sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-*.log`:
- `stardewmapi-nx: env MONO_GC_PARAMS=...` appears **before** `stardewmapi-nx: mono_jit_init`;
- **no** `Warning: In environment variable` line;
- the game boots to title and loads the save; watch for SGen asserts/fatal errors in the launcher log
  and for audio crackle (parallel worker interrupt latency).

| run | `env = ...` line | what it changes | trade-off / risk |
| --- | --- | --- | --- |
| baseline | `; env =` (line commented) | runtime default: 4 MiB static, serial minor, conc major 1 worker | reference; `g0` ~0.5/s |
| **primary** | `MONO_GC_PARAMS=nursery-size=16m,minor=simple-par` | 16 MiB static, parallel minor (3 GC workers), allowance floor 64 MiB | +12 MiB; medium-low risk: parallel minor path new on libnx |
| fallback B | `MONO_GC_PARAMS=nursery-size=16m` | same nursery/allowance win, serial minor (no workers) | +12 MiB; lowest risk; minor pause stays single-threaded; pick if primary is unstable |
| fallback C | `MONO_GC_PARAMS=mode=throughput` | simple-par + conc major + dynamic nursery 0.5-32 MiB, no pause limit | memory up to 32 MiB nursery; early heap stays small/serial until nursery >= 16 MiB; most variable |
| fallback D (only if majors still hurt) | `MONO_GC_PARAMS=nursery-size=16m,minor=simple-par,major=marksweep-conc-par` | primary + parallel concurrent major (3 workers) | **medium**: marking threads run alongside the game on 3 cores -> average fps may drop; test for regressions |
| diagnostic (not for shipping) | `MONO_GC_PARAMS=nursery-size=16m,minor=simple-par;MONO_GC_DEBUG=print-allowance` | adds 3 log lines per major (`Surviving sweep`, `Allowance`, `Trigger size`) | stderr is unbuffered; one short run only |

Run order: baseline -> primary -> B -> C (stop at the first whose numbers beat baseline without
regressions); D only if `g1` pauses still dominate; use the diagnostic line once on primary and on
baseline to confirm the allowance/nursery effect (trigger size ~64 MiB higher on primary at small heap).

What to compare per run (world windows only, from the `fps-profile:` / `fps-profile-max:` pairs,
summarised like HW2 2.2-2.4):
- `gc=g0/g1/g2` deltas per world window: `g0` rate should fall from ~0.5/s to ~0.12/s on primary/B;
  `g1` count per minute and whether `g1` increments sit on a >50 ms frame;
- `fps-profile-max` `frame`/`update` for windows with a `g0`/`g1` increment vs windows without; count of
  frames > 20 ms and > 50 ms in world, average fps;
- `heapDelta` sum/net in world (expected roughly flat; nursery reservation is visible earlier);
- load phases (`xml.deserialize`, `addlocations`, `characters`, total load) - a larger nursery also cuts
  minor collections during the ~60 MB JSON decode, so expect a small load win even though in-world
  spikes are the main target;
- stability: no launcher-log assertions/fatal, no `ErrorLogs/`, audio clean.

Decision rule: adopt the candidate only if in-world `g0` drops as expected and the >20 ms frame count /
max frame improve without a memory-headroom or stability regression; otherwise revert to `; env =`
(baseline) or fall back to B. Any adopted value must keep `tests/native/aot_config_gc_check.sh` green.

## 5. Risks and rollback

- The only repo change needed to roll back is commenting out the `env =` line in
  `src/native/aot_config.ini` (or shipping an overlay `aot_config.ini` with `; env =`).
- A bad value never bricks the launcher: SGen prints a warning and falls back to the default for that
  option (`sgen-gc.c:3265-3278`); the line is still logged so the log tells which value took effect.
- `minor=simple-par` adds 3 SGen worker threads to the process at startup (they sleep when idle).
  Watch for audio underruns (audio has higher priority, cores 1-2) and for GC asserts in the log.
- `mode=throughput` can hold up to 32 MiB nursery (dynamically); `max-heap-size` is not set, as the game
  heap stays far below the 1592 MB mono heap split (`libnx heap` + `mono heap` lines at the top of the
  launcher log).
