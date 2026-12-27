# fps2: NPC update LOD + bounded fixed-step catch-up (gameplay Update / render FPS)

> **Superseded for the NPC LOD policy by `docs/research/fps4-lod.md` (pass v2):** bp42 showed v1's
> idle-only throttling left walking NPCs/monsters at 60 Hz (`loc.upd2` still 8.1 ms). v2 throttles all
> non-current-location NPCs/monsters with scaled elapsed time + temporarily scaled `Character.speed`, adds
> `STARDEWMAPI_NPC_LOD_MOVING=0` (old v1 policy) and SD-card `/switch/StardewMAPI-nx/managed.env` overrides.
> The bounded fixed-step catch-up section (§3) is unchanged.

Hardware context (bp41, `launcher-20261226-215329.log`, SVE Grandpa's Farm new save): per `Game1.Update`
`update` ≈ 7.8–9.5 ms of which `loc.upd2` (`GameLocation.updateEvenIfFarmerIsntHere`) = 6.2–6.4 ms;
`runner.upd - update` (SMAPI Harmony wrapper around `Game1.Update`) = 5.6–6.1 ms. Frame avg 52–82 ms
(12–19 FPS) because MonoGame's fixed-step catch-up runs 3–4 `Game1.Update` calls per Draw
(`updCalls` 61 vs `frames` 13–18). Old save: avg 22 ms (45 FPS). Title screen is solid 60 FPS.

## 1. Is `updateCharacters` (NPC.update) the dominant part of `loc.upd2`?

Yes — from the existing logs without another hardware run:

* `GameLocation.updateEvenIfFarmerIsntHere` runs `netAudio.Update()`, three `NetEvent.Poll()` calls,
  `updateCharacters(time)`, the `temporarySprites` loop, `building.updateWhenFarmNotCurrentLocation`
  and the non-current-location `animals` loop (decompiled 1.6.15: `GameLocation.decomp.cs` 4364–4398).
* `updateCharacters` only calls `NPC.update(time, this)` for each character when `Game1.shouldTimePass()`
  is true; the other branches (`updateFaceTowardsFarmer`, `updateEmote`) are tiny. `netAudio`, the polls,
  `temporarySprites`, buildings and animals run **also while paused**.
* Hardware: with the pause menu open (time paused) `loc.upd2` drops to 1.1–1.2 ms and FPS jumps to 53;
  during normal time-passing gameplay it is 6.2–6.4 ms. The 5.1–5.2 ms delta is therefore the
  time-passing-only `NPC.update` work (SVE adds ~40 NPCs to vanilla's ~35, all updated in every loaded
  location on every Update), not temporary sprites/buildings/animals (~1.1 ms together).

## 2. `npc-update-lod` GamePatcher pass (default, low risk)

File: `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/NpcUpdateLodPass.cs`
(id `npc-update-lod`, catalog `GamePatchCatalog.NpcUpdateLodId`, helper type
`StardewMAPI.Nx.Diagnostics.NpcUpdateLod` in `Stardew Valley.dll`, no new assembly reference).

### What it changes

In `StardewValley.GameLocation.updateCharacters(GameTime)` the single
`callvirt StardewValley.Character::update(GameTime, GameLocation)` (inside the character loop) is
redirected to the generated static wrapper
`StardewMAPI.Nx.Diagnostics.NpcUpdateLod.Update(Character npc, GameTime time, GameLocation location)`.
The stack layout `[npc, time, location]` is identical to a static method taking the instance as arg 0;
the wrapper calls the original `Character::update` virtually, so mod subclasses/Harmony patches still run.

The wrapper keeps **full 60 Hz updates** (original `GameTime`, original call) whenever any of these holds:

* `location == Game1.currentLocation`, `Game1.currentLocation == null`, or `location.farmers.Count > 0`
  (covers split-screen/other farmers);
* `Game1.eventUp`, `Game1.isFestival()`, `location.currentEvent != null`, `location.IsTemporary`;
* `npc is Monster`, `npc is Horse`, `npc.forceUpdateTimer > 0`;
* `npc.controller != null` (every `checkSchedule` path set by `addMinute`/`addHour`), or for `NPC`:
  `temporaryController != null`, `currentScheduleDelay > 0`, `IsWalkingInSquare`,
  `DirectionsToNewLocation != null`;
* `npc.isMoving()`;
* `!Game1.shouldTimePass(false)` (paused: `updateCharacters` only calls force-updated NPCs/Horse anyway,
  the wrapper takes the full path so paused behaviour is byte-for-byte the original).

Only **idle NPCs of non-current locations** are time-sliced: `phase = (Game1.ticks + (npc.GetHashCode()
& 0x7fffffff)) % N`; when `phase == 0` (one in every `N` game ticks, staggered per NPC by identity hash)
`npc.update` runs with a reused static `GameTime` whose `ElapsedGameTime` is `time.ElapsedGameTime * N`
(TotalGameTime/IsRunningSlowly copied; the caller's `GameTime` is never mutated); on the other ticks the
call is skipped entirely. Timers (schedule delay, movement pause, speech/emote timers, animation clocks)
still advance at the same **game-time** rate; the call count drops by `N`×.

### Why schedules/warps/events stay safe

* Schedule changes are triggered globally in `Game1.addMinute`/`addHour` (`checkSchedule` on every
  location's characters), not in `NPC.update`; `checkSchedule` sets `controller`, and any NPC with a
  controller is excluded from throttling and updated every frame (movement is per-call pixels in
  `PathFindController.moveCharacter`/`Character.MovePosition`, so walking NPCs must — and do — keep 60 Hz).
* Warps/handoffs (`DirectionsToNewLocation`, `temporaryController`, square walking) are full-rate.
* Events/festivals/temporary (mine) locations and the current location are full-rate.
* Mod Harmony patches on `Character.update`/`NPC.update` still run for throttled NPCs, just at 1/N cadence
  with elapsed time scaled by N (time-based mod logic keeps game-time pacing). SVE's only location patch in
  the bp41 plan is a postfix on `UpdateWhenCurrentLocation`, untouched; SpaceCore's `UpdateLocations`
  postfix is untouched.

### Knobs (read once on first call, per process)

| env | meaning |
|---|---|
| `STARDEWMAPI_NPC_LOD=0` (also `off`/`false`/`1`) | kill switch: original 60 Hz path for every NPC, no repatch needed |
| `STARDEWMAPI_NPC_LOD=N` (2..8) | idle non-current cadence; default **3** (≈20 Hz at 60 Updates/s) |
| `STARDEWMAPI_NPC_LOD_DIAG=1` | print `npc-lod: ticks=<n> full=<n> lod=<n> skipped=<n>` every 300 game ticks to stdout (launcher log) |

### Risks / limits

* A mod NPC subclass that relies on its overridden `update` running on **every** frame while idle in a
  non-current location (or stores the `GameTime` reference for identity comparison) sees it at ~20 Hz with
  a scaled/reused `GameTime`. Kill switch `STARDEWMAPI_NPC_LOD=0` disables the pass at runtime.
* Walking NPCs stay at 60 Hz; if a save has most NPC cost in walking NPCs the saving is proportionally
  smaller. `STARDEWMAPI_NPC_LOD_DIAG=1` + `fps-profile` `loc.upd2` on hardware measure the actual split.
* No save data, net fields or rendering changes. Idle NPC timers are accurate to ±N ticks (≤50 ms at N=3).

### Expected impact

`loc.upd2` 6.2 ms → ~2.5–2.7 ms if idle NPCs are ~2/3 of the 5.1 ms NPC part (walking NPCs + 1.1 ms non-NPC
remainder), i.e. `Game1.Update` 9.1 ms → ~5.5 ms. Combined with the catch-up safeguard below, one Update +
Draw fits the 16.67 ms frame at ~57–60 FPS instead of 3–4 Updates per Draw at 12–19 FPS.

## 3. Bounded fixed-step catch-up in compat MonoGame `Game.Tick()`

Patch: `native/monogame-compat/patches/monogame-stardew-catchup.patch` (applied by `build.sh` after
`monogame-content-eviction.patch`; only touches `MonoGame.Framework/Game.cs`).

* Before the fixed-step `while (_accumulatedElapsedTime >= TargetElapsedTime)` catches up, it records
  `Stopwatch` ticks (`_gameTimer.ElapsedTicks`).
* After each `DoUpdate`, if more whole steps are pending and either `stepCount >= _catchupMaxSteps`
  (default 32) or the elapsed real time since the loop start ≥ `_catchupBudgetMs` (default **8 ms**), it
  breaks out and drops the remaining whole-step backlog to `< TargetElapsedTime`
  (`_accumulatedElapsedTime %= TargetElapsedTime`), keeping only the sub-frame remainder. At least one
  Update always runs when a Tick starts with a full step pending.
* Cheap updates (loading coroutines, paused/menu sparse frames) still catch up until the 8 ms budget;
  expensive gameplay updates (SMAPI wrapper ~5.8 ms + `Game1.Update`; ~11 ms after the LOD pass) stop after
  one Update, so Draw runs at the render rate instead of the frame being filled with 3–4 Updates. The
  game clock then runs slightly slower than wall time when a single Update cannot fit the frame
  (intentional trade-off: smooth/high render FPS over real-time catch-up; with the LOD pass Update+Draw
  should fit ~16.7 ms so the clock stays ~1:1).
* Knobs (read once): `STARDEWMAPI_MG_CATCHUP=0` (also `off`/`false`) disables the safeguard (upstream
  behaviour); `STARDEWMAPI_MG_CATCHUP_BUDGET_MS` (default 8); `STARDEWMAPI_MG_CATCHUP_MAX` (default 32).
  A tiny budget (e.g. 4) makes gameplay updates always single-step; a larger budget (e.g. 12) lets
  loading catch up more aggressively at the cost of occasionally double-stepping updates that cost <12 ms.
  These can be set in `aot_config.ini` `[mono] env` (e.g.
  `env = STARDEWMAPI_NPC_LOD=0;STARDEWMAPI_MG_CATCHUP=0;MONO_GC_PARAMS=...`).

### Expected impact

* Without LOD: per-frame cost becomes 1 × `runner.upd` (~15 ms) + Draw (~5 ms) + outside ≈ 21 ms → ~47 FPS
  (from 12–19 FPS), game time ~0.8× real.
* With LOD: `runner.upd` ≈ 11 ms + Draw ~5 ms + ~1 ms ≈ 17 ms → ~57–60 FPS, game time ≈ real.

## 4. Verification

* `dotnet build StardewMAPI-nx.sln -c Release`: 0 warnings, 0 errors.
* `dotnet test StardewMAPI-nx.sln -c Release --no-build`: all 15 test projects green (GamePatcher 219
  incl. 8 new `NpcUpdateLodPassTests`; ModContent 322 against the rebuilt compat DLL; Cli 214; …).
* Real game DLL apply (`Stardew Valley.dll` 1.6.15.24356, Steam install, sha256
  `7f1e5b8e…deaee`): `npc-update-lod` → Applied, 1 change, output verified. Full default pass set on the
  Steam game dir → 14 applied (13 main + Newtonsoft), 1 skipped, 0 unsupported, verified.
* Compat rebuild (`bash native/monogame-compat/build.sh`): 0 errors, 31 unique warnings (same as main
  baseline; no new warnings), output `native/monogame-compat/out/MonoGame.Framework.dll` 794112 bytes,
  sha256 `4a26e47e7505373840e7db69df6282d05e13b49c22963289ee6c374aa6c1ae79`
  (previous main: 793088 bytes `d2e4d1449ee3195f9480e4d82c55290b9630865dd1f3198edd63aaf850149bde`).
  `libmgruntime` / native changes: none.
* Tests added: `tests/StardewMAPI.Nx.GamePatcher.Tests/NpcUpdateLodPassTests.cs` (IL redirect on
  `FixtureNpcLod`, fixture apply, skipped on assemblies without game types, behavior: idle non-current
  throttled 1/3 with 3× elapsed time, current location/event/festival/temporary/farmers/walking/monster/
  horse/force/moving/controller/square/directions/schedule-delay stay 60 Hz, paused path, kill switch,
  custom period, original `GameTime` not mutated, real DLL apply when present). Synthetic shapes were
  added to `FixtureGame` (`NpcLod.cs`, `Support.cs` `GameTime`, `Game1`/`GameLocation` members) so the
  default pass is Available/Applied on the standard fixture like the other default passes; hardcoded
  default pass counts in GamePatcher tests were bumped (12→13, 23→24 pass list).

## 5. Hardware follow-up

1. Rebuild with the new compat `MonoGame.Framework.dll` (path/sha above) and re-patch
   `Stardew Valley.dll` via GamePatcher (the default pass set now includes `npc-update-lod`).
2. Run SVE farm gameplay with `--fps-profile`; optional `STARDEWMAPI_NPC_LOD_DIAG=1` in `aot_config.ini`
   `[mono] env` to see `npc-lod:` counts. Expect `loc.upd2` ~2–3 ms (down from 6.2), `updCalls ≈ frames`
   (1 Update per Draw) and frame avg ≈ 17–22 ms.
3. A/B: `STARDEWMAPI_NPC_LOD=0` and `STARDEWMAPI_MG_CATCHUP=0` isolate each change; check town schedules
   and NPC arrival positions in the morning/afternoon; if a mod NPC misbehaves, lower the period
   (`STARDEWMAPI_NPC_LOD=2`) or disable.
