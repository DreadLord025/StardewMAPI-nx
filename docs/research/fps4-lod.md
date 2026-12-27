# fps4: NPC update LOD v2 (walkers + monsters, speed scaling) and SD-card `managed.env`

## 1. Why v1 was not enough (bp42 hardware log)

`launcher-20261227-025929.log` (SVE Grandpa's Farm, new save, gameplay with time passing):

* per frame (`frames=46`, `avg=21.9 ms`, ~45 FPS): `update/u` = 12.2 ms (560,113 / 46), of which
  `loc.upd2/u` = **8.1 ms** (372,659 / 46), `upd.loc` remainder (`UpdateWhenCurrentLocation`) = 2.1 ms;
  `runner.upd − update` (SMAPI wrapper) = 4.0 ms; `draw` = 4.5 ms; `updCalls = 46` (1 Update per Draw, the
  fps2 bounded catch-up works).
* while paused/menu: `loc.upd2/u` = 1.15 ms (69,975 / 61) — the time-passing-only `updateCharacters` work is
  ~7 ms per Update even with the v1 `npc-update-lod` pass active.

v1 (`docs/research/fps2-update-lod.md`) only throttled **idle** NPCs of non-current locations. During
morning schedules most remote NPCs are walking (`controller != null` / `isMoving()` / `IsWalkingInSquare`) or
are SVE monster NPCs (`Monster` was kept full), so the pass barely reduced the all-locations
`updateCharacters` cost in normal play. v2 time-slices those too.

## 2. `npc-update-lod` pass v2 (`NpcUpdateLodPass.cs`)

Same hook: the single `callvirt Character.update(GameTime, GameLocation)` in
`GameLocation.updateCharacters` is redirected to the generated helper
`StardewMAPI.Nx.Diagnostics.NpcUpdateLod.Update(Character, GameTime, GameLocation)` (AOT-compiled with the
game assembly). Helpers: `IsMovingDisabled`, `Configure`, `GetMode`, `IsAlwaysFull`, `IsClassicFull`,
`GetScaled`, `MaybeLog`, `Update`.

### Policy (default: `STARDEWMAPI_NPC_LOD` unset/3, `STARDEWMAPI_NPC_LOD_MOVING` unset/1)

**Always full 60 Hz** (`IsAlwaysFull`, original `GameTime`, original speed):
current location (or `Game1.currentLocation == null`), location with `farmers.Count > 0`, `Game1.eventUp`,
`Game1.isFestival()`, `location.currentEvent != null`, `location.IsTemporary`, `Horse`,
`forceUpdateTimer > 0`, `NPC.temporaryController != null`, `NPC.DirectionsToNewLocation != null` (pending
cross-location warp), and everything when `Game1.shouldTimePass(false)` is false (pause/menu; unchanged).

**Throttled** (every `N`-th game tick: `(Game1.ticks + (npc.GetHashCode() & 0x7fffffff)) % N == 0`;
default N=3 ≈ 20 Hz at 60 Updates/s) — all other non-current-location characters:
idle NPCs, `controller != null` walkers, `IsWalkingInSquare`, `currentScheduleDelay > 0`, `isMoving()`
NPCs and `Monster`s (SVE remote monster NPCs). `IsClassicFull` holds the old v1 predicate
(`Monster || controller != null || isMoving() || currentScheduleDelay > 0 || IsWalkingInSquare`).

**`STARDEWMAPI_NPC_LOD_MOVING=0`** (also `off`/`false`): `IsClassicFull` characters stay full-rate, i.e. the
previous v1 policy (only idle NPCs throttled) without repatching.

### Correct time + speed scaling for walkers

* `Character.MovePosition` adds `speed + addedSpeed` **pixels per call** (not elapsed-time based);
  `nextPosition` also steps by `get_speed() + int(addedSpeed)`. Passing only a scaled `GameTime` would make a
  throttled walker move N× slower.
* `PathFindController.update` advances `timerSinceLastCheckPoint`/`pausedTimer` by
  `ElapsedGameTime.Milliseconds`; NPC timers (`currentScheduleDelay`, `movementPause`, `shakeTimer`,
  `textAboveHead`, animation clocks) subtract elapsed ms/seconds; `Sprite.animateOnce` uses time. Those are
  driven by `GetScaled(time, N)` (reused static `GameTime`, `ElapsedGameTime * N`, TotalGameTime/Slowly
  copied, caller `GameTime` never mutated).
* Therefore in the throttle branch, around the call: `old = npc.get_speed(); scaled = min(old * N, 12);
  npc.set_speed(scaled); npc.update(GetScaled(time, N), location); npc.set_speed(old);`
  (`Character.speed` is the public `int` property backed by NetInt `netSpeed`, `get_speed`/`set_speed`).
  A walker at speed 2 with N=3 moves 6 px every 3rd tick instead of 2 px every tick: same pixels per
  game-second, 1/3 the `update` calls. `PathFindController.moveCharacter` pops waypoints when the bounding box
  is inside the tile; max step 12 px is well below the 64 px tile / 32 px character height, so containment
  still triggers (positions can differ from vanilla by up to ~speed·N px, same tile).
* `Monster`s use the same `Character.update`/`MovePosition` path; their AI timers get scaled elapsed time.
* `addedSpeed` (bonus float) is not scaled, and velocity-driven motion (`xVelocity/yVelocity` in
  `applyVelocity`, decays per call) advances 1/N as often — rare on remote characters, listed as a risk.

### Knobs (read once, first call)

| env | meaning |
|---|---|
| `STARDEWMAPI_NPC_LOD=0` (also `off`/`false`/`1`) | kill switch: original 60 Hz path for every character |
| `STARDEWMAPI_NPC_LOD=N` (2..8) | cadence: update every Nth game tick; default **3** |
| `STARDEWMAPI_NPC_LOD_MOVING=0` (also `off`/`false`) | restore v1 policy: walkers/moving/monster NPCs full-rate, only idle throttled |
| `STARDEWMAPI_NPC_LOD_DIAG=1` | log `npc-lod: ticks=<n> mode=<N> moving=<0/1> full=<n> lod=<n> lodMove=<n> skipped=<n>` every 300 game ticks to stdout (launcher log); `lodMove` = LOD updates classified by `IsClassicFull` |

All can be placed in `/switch/StardewMAPI-nx/managed.env` on the SD card (see §3) or in `aot_config.ini`
`[mono] env` (mono applies aot_config.ini later, so it wins).

### Risks

* Mod NPC/monster overrides that depend on per-frame `update` side effects in non-current locations now run at
  ~20 Hz; elapsed-time-based logic stays game-time paced, per-call (velocity/`addedSpeed`) movement is not.
* A mod reading `Character.speed` inside `update` sees the scaled value only during the throttled call.
* Harmony patches on `Character.update`/`NPC.update` run 1/N as often for throttled remote characters.
* Schedule changes (`checkSchedule` in `addMinute`/`addHour`) are global and unchanged; walking NPCs reach
  their schedule destination in the same game time because step size is scaled with the cadence. Cross-location
  warps (`DirectionsToNewLocation != null`) stay 60 Hz; `handleWarps` inside `PathFindController.moveCharacter`
  still runs on every scaled step.
* If `Character.update` throws, `speed` is not restored (the exception aborts the update/process path anyway).
* Kill switches `STARDEWMAPI_NPC_LOD=0` / `STARDEWMAPI_NPC_LOD_MOVING=0` restore behavior at runtime.

### Expected impact (bp42 numbers)

`loc.upd2` 8.1 ms = ~7 ms time-passing character updates + ~1.1 ms non-NPC (audio/polls/sprites/buildings/
animals). If 70–80 % of the 7 ms is walkers/monsters/moving NPCs, cutting all of it to 1/3 leaves
~2.4–3.2 ms for characters → `loc.upd2` ≈ 3.5–4.3 ms (save ~4–4.5 ms per Update). `update/u` 12.2 → ~7.7 ms;
frame budget: `update` 7.7 + SMAPI 4.0 + draw 4.5 ≈ 16.2 ms → ~60 FPS (from 45 FPS); if the moving share is
lower, ~50–55 FPS. `STARDEWMAPI_NPC_LOD_DIAG=1` shows `lodMove / lod` and `fps-profile` `loc.upd2` measures it.

## 3. Launcher SD-card `managed.env`

`src/native/main.c` (`launcher_set_managed_env`), parser in `src/native/managed_env.{c,h}`, linked via
`LAUNCHER_SOURCES` in `src/native/Makefile`:

* After built-in defaults (`HOME`, XDG dirs, `TMPDIR`, `MESA_SHADER_CACHE_DISABLE`) and the `*.flag` toggles,
  the launcher tries `/switch/StardewMAPI-nx/managed.env` and then
  `sdmc:/switch/StardewMAPI-nx/managed.env`; a missing file is silently skipped.
* Each non-empty, non-`#` line `KEY=VALUE` → `setenv(KEY, VALUE, 1)`. Leading/trailing whitespace, CRLF and a
  leading UTF-8 BOM are handled; the key must match `[A-Za-z_][A-Za-z0-9_]*`; the value is taken verbatim
  after trimming leading whitespace (may be empty or contain `=`). Malformed/overlong lines are ignored and
  counted. Example:

  ```
  # /switch/StardewMAPI-nx/managed.env
  STARDEWMAPI_NPC_LOD_DIAG=1
  STARDEWMAPI_NPC_LOD_MOVING=0
  STARDEWMAPI_MG_CATCHUP_BUDGET_MS=8
  ```

* On success the launcher logs `stardewmapi-nx: managed.env: applied N override(s)` (plus
  `, ignored M invalid line(s)` when any). Precedence: built-in defaults < `*.flag` files < `managed.env` <
  `aot_config.ini [mono] env` (applied later by mono, still wins).
* Host self-check: `tests/native/managed_env_test.c` + `tests/native/managed_env_check.sh`
  (`gcc -std=gnu17 -Wall -Wextra -Wpedantic -Werror …` → `PASS managed_env_check`).

## 4. Verification

* `dotnet build StardewMAPI-nx.sln -c Release`: 0 warnings, 0 errors.
* `dotnet test StardewMAPI-nx.sln -c Release --no-build`: all 15 test projects green (GamePatcher 232 incl.
  10 `NpcUpdateLodPassTests`; ModContent 331 against main's compat DLL `831e5094…`; Cli 214; Patcher 75; …).
* `StardewMAPI-nx.sln`: added `FixtureStardewModdingApi`, `FixtureNpcLod` (plus their `FixtureMonoGameStub`
  / `FixtureSkiaStub` refs) as solution projects. They were referenced by `GamePatcher.Tests` but not in the
  solution, so a solution `-c Release` build resolved them to their default Debug output and copied the
  Debug `StardewModdingAPI.dll` fixture over the Release one in the test bin, making
  `SmapiLazyTilesheetProbePassTests` fail after `dotnet build StardewMAPI-nx.sln -c Release`. With them in
  the solution the Release fixture stays in the test output and `--no-build` tests are green.
* Real `Stardew Valley.dll` 1.6.15.24356 (Steam): `npc-update-lod` Applied, 1 change (`updateCharacters`
  71 → 71 instr), output verified; full default pass set on the Steam game dir → 14 applied (13 main +
  Newtonsoft), 1 skipped, verified.
* `bash tests/native/managed_env_check.sh` (host gcc, `-Wall -Wextra -Wpedantic -Werror`):
  `PASS managed_env_test` / `PASS managed_env_check`.
* New `NpcUpdateLodPassTests` cover: IL redirect + helper method set, `Update` order
  `get_speed → set_speed → update → set_speed`, all value-type instance calls (`Int32.ToString`,
  `TimeSpan.get_Ticks`) take `ldloca`, throttling of idle/walking/square/schedule-delay/isMoving/monster at
  1/3 with 3× elapsed time and 3× speed restored each tick, always-full list (current location, farmers,
  event/festival/currentEvent, temporary location, Horse, forceUpdateTimer, temporaryController,
  DirectionsToNewLocation, pause), `STARDEWMAPI_NPC_LOD_MOVING=0/off/false` v1 policy, kill switch
  `STARDEWMAPI_NPC_LOD=0/off`, custom period 2 (4× speed), speed clamp 12 (`5*3` and `4*3`), speed 0, diag
  counters (`_full/_lod/_lodMove/_skip`), real-DLL apply.
* Note: the generated helper IL is verified by `IlVerifier` and runtime-executed in the fixture tests; the
  earlier v1 AOT issue (`Int32.ToString` on value not address) is regression-guarded for all value-type calls.

## 5. Hardware follow-up (bp43)

1. GamePatcher default pass set now produces v2 `npc-update-lod`; no compat DLL/libmgruntime change vs main
   (`MonoGame.Framework.dll` 796,160 B sha256 `831e509401565c94c1d852527d3ea522c0565a9377f1e5abfdc77a91998abe7a`).
2. Put `STARDEWMAPI_NPC_LOD_DIAG=1` (and optionally `fps-profile` already on) into
   `/switch/StardewMAPI-nx/managed.env`; expect `npc-lod:` lines showing `mode=3 moving=1` and
   `lodMove` close to `lod`, and `loc.upd2/u` falling from 8.1 ms to ~3.5–4.5 ms, `updCalls ≈ frames`,
   frame avg ≈ 16.7–18 ms.
3. A/B on the same NRO via `managed.env`: `STARDEWMAPI_NPC_LOD_MOVING=0` (v1 policy), `STARDEWMAPI_NPC_LOD=0`
   (no LOD). Check town/forest NPC arrivals in the morning and afternoon relative to vanilla timing.
