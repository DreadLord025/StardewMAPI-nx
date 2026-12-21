# Hardware defect: no rumble/vibration on Switch (Stardew Valley 1.6.15 -> MonoGame Native -> devkitPro SDL2 -> libnx HID)

Status: root cause found, fix built and smoke-verified in NeXium (Docked + Handheld emulation) on
top of `main` @ `577949c`; real-controller vibration is still to be confirmed on hardware.
Artifacts: `C:\Users\DreadLord\AppData\Local\Temp\opencode\hw-rumble\out\` (see its `README.md`).
Related: `switch-assets-input.md` §5.2/§6 (predicted the SDL driver defects), `monogame-smoke-ladder.md`
§rumble ("rumble caps report false"), `hw-defect-audio.md`, `hw-defect-ui-scaling.md`.

## 1. Summary

Stardew's rumble path on our build is completely ordinary and runs on every frame:

```
StardewValley.Rumble.update(ms)            (called from Game1.Update every frame)
  -> GamePad.SetVibration(playerOneIndex, num, num)          [managed MonoGame, clamps 0..1]
  -> GamePad.Native.cs PlatformSetVibration
  -> MGP_GamePad_SetVibration (MGP_sdl.cpp)
  -> SDL_GameControllerRumble(ctrl, left*0xFFFF, right*0xFFFF, INT_MAX)
  -> SDL_JoystickRumble -> driver->Rumble
  -> SWITCH_JoystickRumble (devkitPro SDL2 src/joystick/switch/SDL_sysjoystick.c)
  -> hidSendVibrationValues (libnx, HID cmd 206)
```

The failure is entirely in the stock devkitPro SDL2 Switch joystick driver (SDL 2.28.5 fork
`devkitPro/SDL@0738d3c9`, `src/joystick/switch/SDL_sysjoystick.c`, sha256 `B94EB73F…`):

| # | Defect in upstream driver | Effect |
| --- | --- | --- |
| A | Vibration handles are initialised as `hidInitializeVibrationDevices(&handles, 1, HidNpadIdType_No1 + i, state[i].pad_style)` where `pad_style = hidGetNpadStyleSet(No1 + i)`. In **handheld mode** the Joy-Cons live on `HidNpadIdType_Handheld` (0x20, style `NpadHandheld` 0x2) and `hidGetNpadStyleSet(No1)` is **0**. | libnx `_hidGetVibrationDeviceHandles()` returns `LibnxError_BadInput` (0x1759) for style 0 before writing any handle; `state[0].vibrationDeviceHandles` stays 0 -> every `hidSendVibrationValues(handle 0)` does nothing. Pads 1..7 also get style 0. |
| B | `SWITCH_JoystickRumble()` sets `amp_low = amp_high = 320.0f` when active and `freq_low/freq_high = raw / 204.0f` (0..321 Hz). | `HidVibrationValue` amplitude is 0.0..1.0 (1.0 = max); low band 80-160 Hz, high band 160-320 Hz. 320.0 / out-of-band frequencies are rejected or clamped by the HID service/firmware -> wrong or no vibration even where a handle exists (docked Pro Controller, No1 style 1). |
| C | `SWITCH_JoystickGetCapabilities()` returns 0. | `SDL_GameControllerHasRumble()` / `SDL_JoystickHasRumble()` false -> MonoGame `GamePadCapabilities.HasLeft/RightVibrationMotor` false. (`SDL_JoystickRumble` itself does not check caps, so this alone is not fatal, but it is wrong and hides the motor from capability queries.) |
| D | Only 1 handle requested (`total_handles = 1`). | Handheld / FullKey / JoyDual pads expose **two** vibration devices (left + right actuator); only the left actuator could ever be driven, and for `NpadJoyRight` libnx sets `device_idx = 1` anyway. |

Defect A explains "no vibration at all" in handheld play (the common case); B explains why even a
docked Pro Controller (where the No1 style happens to be 1 and the handle does initialise) would
not get a proper rumble.

`SWITCH_JoystickRumbleTriggers()` returning `SDL_Unsupported()` is **not** on our path: our build uses
MonoGame's Native backend (`Platform/Input/GamePad.Native.cs` -> `MGP_GamePad_SetVibration` ->
`SDL_GameControllerRumble`), not `GamePad.SDL.cs` (which ANDs trigger rumble and would fail).
The game's DLL calls only `GamePad.SetVibration` (no `GetCapabilities`, no Switch-native vibration
P/Invoke), so nothing in managed code or the compat `MonoGame.Framework.dll` needs to change.

## 2. Evidence: the path that actually runs

### 2.1 Stardew Valley.dll 1.6.15.24356 (PC Steam, `C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Stardew Valley.dll`)

* `StardewValley.Rumble.update(float milliseconds)` (decompiled `StardewValley.Rumble.decompiled.cs`):
  computes `num` from `rumbleStrength`/timers, clamps to `[0,1]`, forces `0` when
  `!Game1.options.gamepadControls || !Game1.options.rumble`, then calls
  `GamePad.SetVibration(Game1.playerOneIndex, num, num)` when `Game1.playerOneIndex != (PlayerIndex)(-1)`.
  So the game sends `SetVibration(0,0)` every frame while idle and `SetVibration(n,n)` during a pulse.
* `Game1.Update` calls `Rumble.update(gameTime.ElapsedGameTime.Milliseconds)` (IL `IL_00f1: call
  System.Void StardewValley.Rumble::update(System.Single)`); `FishingGame.tick` also calls it.
* `Game1.CheckGamepadMode()` sets `options.gamepadControls = true` when
  `input.GetGamePadState().IsConnected` flips to true (i.e. as soon as MonoGame sees the pad).
* `Options..ctor`: `rumble = true` by default (Options screen toggle index 16 `Options.toggleRumble`,
  greyed out without gamepad controls).
* `Game1.playerOneIndex` comes from `Game1(PlayerIndex player_index, int index)`; `InputState.UpdateStates`
  only queries `GamePad.GetState(playerOneIndex)` when `playerOneIndex >= PlayerIndex.One`, and
  `InputState.GetGamePadState()` returns default when it is `-1`. Gamepad input already works in the
  game on hardware, so it is `PlayerIndex.One`.
* Cecil scan of the whole assembly (`ilscan`: operands containing `Rumble::rumble`, `Rumble::rumbleAndFade`,
  `Rumble::update`, `Rumble::stopRumbling`, `GamePad::SetVibration`) = 46 hits; call sites of the rumble
  API include: `Farmer.takeDamage` (`rumble(0.75f, 150f)`), `Farmer.Update` (`rumbleAndFade(0.75f, 1500f)`),
  `GameLocation.damageMonster`, `GameLocation.performAction` (x3), `GameLocation.lockedDoorWarp`,
  `GameLocation.answerDialogueAction` (x2), `GameLocation.performRumbleAndFade`, `Tool.DoFunction`,
  `FishingRod.tickUpdate` (`rumble(0.95f, 200f)`) / `doStartCasting`, `BobberBar.update`
  (`rumble(0.1f, 1000f)`) + `stopRumbling`, `MovieTheater.OnStartMovieEvent`, `Town.checkAction`,
  `Horse.PerformDefaultHorseFootstep` (x3).
* Scan for `GetCapabilities`, `Vibration`, `hidSend`, `HidVibration`, `SwitchSdk` found **only**
  `Microsoft.Xna.Framework.Input.GamePad::SetVibration(PlayerIndex, Single, Single)` — no capability
  gating, no native Switch vibration call in the game assembly.

### 2.2 MonoGame 3.8.6.1 native backend (`native/mgruntime/.cache/src/MonoGame-3.8.6.1`)

* `MonoGame.Framework/Input/GamePad.cs`: `SetVibration(index,left,right[,leftT,rightT])` clamps all four
  to `[0,1]`, checks index < `PlatformGetMaxNumberOfGamePads()` (16), calls `PlatformSetVibration`.
* `MonoGame.Framework/Platform/Native/GamePad.Native.cs` (this is the backend the DesktopVK Switch build
  compiles; `Platform/Input/GamePad.SDL.cs` is not used): `PlatformSetVibration` returns false if no
  controller state for `index`, else `MGP.GamePad_SetVibration(Handle, state.Identifier, left, right,
  leftTrigger, rightTrigger) == 0 ? false : true`. `state.Identifier` is the value passed to
  `MGP_GamePad_GetCaps` / added via `GamePad.AddDevice(identifier)`.
* `native/monogame/sdl/MGP_sdl.cpp`: on `SDL_CONTROLLERDEVICEADDED`,
  `SDL_GameControllerOpen(ev.cdevice.which)` then `instanceId = SDL_JoystickInstanceID(...)` ->
  `platform->controllers[instanceId]`. `MGP_GamePad_SetVibration` looks up `platform->controllers[identifer]`
  and calls `SDL_GameControllerRumble(ctrl, (mgushort)(left*0xFFFF), (mgushort)(right*0xFFFF), INT_MAX)`.
  `MGP_GamePad_GetCaps` sets `HasLeft/RightVibrationMotor = SDL_GameControllerHasRumble(ctrl)`.
* `MGP_Platform_Create` (Switch-only block from `monogame-switch.patch`) registers the
  `"Switch Controller"` mapping for the driver's name-derived GUID before `SDL_Init(SDL_INIT_GAMECONTROLLER)`;
  boot log shows `Switch GameController mapping 000038f853776974636820436f6e7400: updated (0)` and
  `INPUT: GamePad[0] connected name='Switch Controller' ... type=GamePad`.
* SDL Switch driver instance id: `SWITCH_JoystickGetDeviceInstanceID()` returns `device_index` and
  `SWITCH_JoystickOpen` sets `joystick->instance_id = device_index`, so `identifer == 0` for pad 0, and
  `SDL_JoystickInstanceID` == `SWITCHJoystickState` index. Pad 0 = `padInitializeDefault` = `No1` + `Handheld`.

### 2.3 SDL 2.28.5 devkitPro fork (`build.sh` pins `devkitPro/SDL` `0738d3c9…`, SDL 2.28.5)

* `SDL_GameControllerRumble` -> `SDL_JoystickRumble` (`src/joystick/SDL_joystick.c`):
  calls `joystick->driver->Rumble(joystick, low, high)` when the values **change** (no capability check,
  no `rumble` pointer check for this driver); if driver returns 0, caches the values, sets
  `rumble_expiration = now + min(duration_ms, SDL_MAX_RUMBLE_DURATION_MS)` (`0xFFFF` ms; MonoGame's
  `INT_MAX` is clamped to 65.5 s) and `rumble_resend = now + 2000 ms`.
  `SDL_JoystickUpdate()` (called from event pumping) expires rumble by calling `SDL_JoystickRumble(0,0,0)`
  and resends `driver->Rumble(cachedLow, cachedHigh)` every 2 s.
* `SDL_JoystickHasRumble` -> `(driver->GetCapabilities(joystick) & SDL_JOYCAP_RUMBLE) != 0`
  (`SDL_sysjoystick.h`: `SDL_JOYCAP_RUMBLE 0x02`).
* `src/joystick/switch/SDL_sysjoystick.c` (upstream, 370 lines, sha256 `B94EB73F38E2…`):
  * `SWITCHJoystickState` has single `HidVibrationDeviceHandle vibrationDeviceHandles` and
    `HidVibrationValue vibrationValues`;
  * `SWITCH_JoystickInit()`: `padConfigureInput(8, HidNpadStyleSet_NpadStandard)`, pad 0 =
    `padInitializeDefault`, pads 1..7 = `padInitialize(No1+i)`; then
    `hidInitializeVibrationDevices(&state[i].vibrationDeviceHandles, 1, HidNpadIdType_No1 + i,
    state[i].pad_style)` with `state[i].pad_style = hidGetNpadStyleSet(No1+i)`;
  * `SWITCH_JoystickRumble()`: `amp_low = amp_high = low==0 ? 0.0f : 320.0f`,
    `freq_low = low==0 ? 160 : low/204`, `freq_high = high==0 ? 320 : high/204`,
    `hidSendVibrationValues(&handles, &values, 1)` (return value ignored, always returns 0);
  * `SWITCH_JoystickGetCapabilities()` returns 0;
  * `SWITCH_UpdateControllerSupport()` re-runs the same broken init and never handles Handheld.
* The devkitPro SDL **3.4** branch has the same rumble code (`amp = 320.0f`, `low/204`,
  `hidInitializeVibrationDevices(..., No1+i, pad_style)`) — upstream never fixed it.

### 2.4 libnx 4.12.0 (toolchain `stardewmapi-nx-toolchain:20260219-rel3`; verified against
`libnx.a` disassembly and libnx source)

* `hidInitializeVibrationDevices(handles, total_handles, id, style)` (`hid.h` line 2071):
  `_hidGetVibrationDeviceHandles` accepts `total_handles` 1 or 2 and checks **one** style tag:
  `FullKey` -> style_index 3 (2 handles), `Handheld` -> 4 (2), `JoyDual` -> 5 (2), `JoyLeft` -> 6 (1),
  `JoyRight` -> 7 (device_idx 1, 1), `Gc` -> 8 (ERM, needs `hidSendVibrationGcErmCommand`),
  `SystemExt`/`System` -> 0x20/0x21 (2). `style == 0` (or unknown bit) -> `LibnxError_BadInput`
  (`0x1759`; disassembly returns at `+0x288` before touching `handles`). Then it lazily creates the
  `IActiveVibrationDeviceList` sub-session (hid cmd 203) and sends `ActivateVibrationDevice(handle)`
  (sub-session cmd 0) for each handle, returning the first failure. `HidVibrationDeviceHandle` is
  `{ npad_style_index:8, player_number:8, device_idx:8, pad:8 }`.
* `hidSendVibrationValues(handles, values, count)` (`hid.h` line 2115) = hid cmd 206 with
  `AppletResourceUserId` + handle/value buffers. `hidSendVibrationValue(handle, value)` = cmd 201.
* `hidGetNpadStyleSet(id)` reads the HID shared-memory entry for `id`: entries 0..7 = `No1..No8`,
  entry 8 = `HidNpadIdType_Handheld` (0x20). In handheld mode the attached Joy-Cons are the Handheld
  entry with `HidNpadStyleTag_NpadHandheld` (0x2); the `No1` entry has `style_set == 0`.
* `HidVibrationValue` (`hid.h` line 1439): `amp_low` "Low Band amplitude. 1.0f: Max amplitude",
  `freq_low` Hz, `amp_high`, `freq_high`; bands: low 80-160 Hz, high 160-320 Hz.
* libnx example `examples/switch/hid/vibration/source/main.c`: initialises 2 handles for
  `(HidNpadIdType_Handheld, NpadHandheld)` **and** 2 handles for `(No1, NpadJoyDual)` ("first one for
  left-joycon, second one for right-joycon"); sends `hidSendVibrationValues(handles, values, 2)`;
  stop value = zero amplitudes with `freq_low = 160.0f`, `freq_high = 320.0f`; "calling
  hidSendVibrationValues is really only needed when sending new VibrationValue(s)" (the value persists
  in the controller until changed).

## 3. Root cause

A. **Handheld pad 0 never gets a vibration handle.** `SWITCH_JoystickInit()` runs
`hidGetNpadStyleSet(HidNpadIdType_No1)` for pad 0. In handheld mode that is 0 (the Joy-Cons are the
`HidNpadIdType_Handheld` entry). `hidInitializeVibrationDevices(..., 1, No1, 0)` returns
`LibnxError_BadInput` immediately; `vibrationDeviceHandles` is left 0. `SWITCH_JoystickRumble()` then
sends cmd 206 with handle 0 (ignoring the error) -> no vibration. `SWITCH_UpdateControllerSupport()`
repeats the same buggy init. Pads 1..7 are initialised with style 0 as well.
B. **Invalid vibration values.** Even where upstream's handle is valid (docked, No1 style 1 = Pro
Controller), `SWITCH_JoystickRumble()` sends `amp_low = amp_high = 320.0f` (allowed 0..1) and
frequencies `raw / 204` (0..321 Hz; outside the 80-160 / 160-320 Hz bands) -> HID rejects/clamps;
no usable mapping of SDL `low/high` amplitudes.
C. **Rumble capability reported as none.** `GetCapabilities` returns 0, so
`SDL_GameControllerHasRumble` / MonoGame `HasLeftVibrationMotor`/`HasRightVibrationMotor` are false.
D. **Only one actuator handle** is requested even for styles that have two (left + right).

The game itself calls `GamePad.SetVibration` every frame (set + stop), MonoGame's Native backend passes
it straight to `SDL_GameControllerRumble` (no caps gate, no trigger-rumble AND), and SDL calls the
driver on every value change and every 2 s resend — so the only broken layer is the driver's libnx HID
usage.

## 4. Fix

Deliverables in `...\opencode\hw-rumble\out\` (all relative to `main` @ `577949c`):

### 4.1 `patches\sdl2-rumble.patch` (new `native/mgruntime/patches/sdl2-rumble.patch`)

Only file: `src/joystick/switch/SDL_sysjoystick.c` (staged/patched after `sdl2-vulkan.patch` and
`sdl2-audio.patch`, 0 rejects, 13,350 bytes):

* State: `vibrationDeviceHandles[2]`, `vibrationValues[2]`, `vibrationCount` (0/1/2),
  `vibrationStyleSet` + `vibrationChecked` snapshot, `rumbleLow/High` (last SDL request),
  `rumbleLogged`.
* `SWITCH_StyleCandidates[]`: single style tags in priority order (FullKey, Handheld, JoyDual, JoyLeft,
  JoyRight, SystemExt, System; `NpadGc` omitted — ERM motors need `hidSendVibrationGcErmCommand`).
* `SWITCH_GetVibrationStyleSet(idx)`: pad 0 snapshot = `hidGetNpadStyleSet(No1) |
  (hidGetNpadStyleSet(Handheld) << 8)`; pads 1..7 = `hidGetNpadStyleSet(No1 + idx)`.
* `SWITCH_UpdateVibration(idx, force)`: rebuilds handles when the snapshot changes (or forced):
  pad 0 tries `HidNpadIdType_Handheld` first when its style set is non-zero, then `No1`; pads 1..7 use
  `No1 + idx`; for each id picks the first style bit that `hidInitializeVibrationDevices()` accepts,
  requesting **2 handles** for FullKey/Handheld/JoyDual/SystemExt/System and falling back to 1 if the
  two-handle init fails (single Joy-Cons always 1). Logs `mg-rumble: init pad=… id=0x… style=0x…
  handles=… h0=0x… h1=0x…` when the snapshot changes; logs `mg-rumble: init pad=… failed (styleSet=0x…)`
  if a non-empty style set yields no handle. Re-sends stored non-zero rumble after a rebuild.
* `SWITCH_FillVibrationValue`: `amp_low = low / 65535.0f`, `amp_high = high / 65535.0f`,
  `freq_low = 160.0f`, `freq_high = 320.0f` (canonical top-of-band / muted frequencies; zero amplitude =
  stop). `SWITCH_SendRumble` sends `hidSendVibrationValues(handles, values, vibrationCount)`.
* `SWITCH_JoystickRumble`: validates instance id; stores `rumbleLow/High`; lazy
  `SWITCH_UpdateVibration(idx, SDL_FALSE)` (so pads 1..7 and pads connected after boot get handles on
  first use); returns 0 for a (0,0) request without a device, `-1` + `SDL_SetError` for a non-zero
  request with no usable controller; on send failure rebuilds once (stale handle after reconnect) and
  retries; first successful non-zero send logs `mg-rumble: send pad=… handles=… low=… high=… amp=(…)`.
* `SWITCH_JoystickGetCapabilities` returns `SDL_JOYCAP_RUMBLE`.
* `SWITCH_JoystickUpdate`: calls `SWITCH_UpdateVibration(index, SDL_FALSE)` after the style/type-change
  block, so handheld <-> console transitions and controller swaps rebuild handles even though the No1
  style read for pad 0 does not change in handheld mode.
* `SWITCH_UpdateControllerSupport`: `SWITCH_UpdateVibration(i, SDL_TRUE)` instead of the broken init.
* `SWITCH_JoystickInit`: no more per-pad init with the wrong style; calls
  `SWITCH_UpdateVibration(0, SDL_FALSE)` once; pads 1..7 are lazy.
* `SWITCH_JoystickClose` / `SWITCH_JoystickQuit`: send a zero-amplitude value if a pad is closed/quit
  while rumbling.

### 4.2 `patches\monogame-rumble.patch` (new `native/mgruntime/patches/monogame-rumble.patch`)

Only file: `native/monogame/sdl/MGP_sdl.cpp` (applied after the four existing MonoGame patches,
0 rejects, 2,585 bytes). Diagnostics only, `#if defined(__SWITCH__)`, flushed:
* `MGP_GamePad_GetCaps`: one-shot `mg-rumble: GetCaps id=%d hasRumble=%d`;
* `MGP_GamePad_SetVibration`: `mg-rumble: SetVibration id=%d left=%.3f right=%.3f -> %d ok|err=…`
  on the first call, the first non-zero call and the first failure (Stardew calls `SetVibration(0,0)`
  every idle frame, so a plain "first call" log would never show real rumble on hardware).

### 4.3 `diffs\build.sh.diff` (`native/mgruntime/build.sh`)

Adds `monogame-rumble.patch` to `MG_PATCH_HASH`, the echo line and the `patch -p1` line, and
`sdl2-rumble.patch` to `SDL_PATCH_HASH`, the echo line and the `patch -p1` line (identical pattern to
the existing `monogame-faudio-xact.patch` / `sdl2-audio.patch`).

### 4.4 `patches\smoke-rumble.patch` (optional test)

`native/mgruntime/smoke/App/Program.cs`: at frame 120 `GamePad.SetVibration(PlayerIndex.One, 1, 1)`,
at frame 180 `SetVibration(0, 0)`, logs `mg-smoke2: RUMBLE: frame N SetVibration(…) -> true|false`,
and adds `RumbleL=… RumbleR=…` to the `INPUT: GamePad[0] connected` line.

### 4.5 Managed layer

No change. `native/monogame-compat` (and `MonoGame.Framework.dll` 768,000 B `b294607d…`) is untouched.

## 5. Artifacts / build

`work\mgruntime` = copy of repo `native/mgruntime` (sources, patches, smoke) + the patches above;
`MGRUNTIME_BUILD_SMOKE=1 MGRUNTIME_CLEAN_SRC=1 bash build.sh` (toolchain
`stardewmapi-nx-toolchain:20260219-rel3`, libnx 4.12.0, devkitA64 gcc/g++ 15.2.0, aarch64-none-elf).
Log: `out\logs\build-rumble.log`, `BUILD_EXIT=0`; staged patch application shows
`patching file native/monogame/sdl/MGP_sdl.cpp` (5th MonoGame patch) and
`patching file src/joystick/switch/SDL_sysjoystick.c` (3rd SDL2 patch), no rejects/failed hunks.

| File (`out\`) | Bytes | SHA-256 |
| --- | ---: | --- |
| `libmgruntime.a` | 10411160 | `79f6d7e2ddcb580acc656a96a700459a66ef01a0c1a524fdbc0d2376bde96d32` |
| `libSDL2.a` | 9526540 | `fdd2c6e2f16fe1d5ff99be9c688fbea08a247fa5fcb3a1f9567eaef094ad7bf6` |
| `libFAudio.a` | 1771018 | `97dd6b7921bbb2945eff6315a450469e8cf6572b3d4057d5166b456d0b14a06f` |
| `mg-smoke2.nro` | 77737268 | `13538d5a79db28f82dc4a77106db93bd54f3a8fc6bce13fd3fa2530629c408dd` |
| `patches\sdl2-rumble.patch` | 13350 | `6763f2826b08abe46fcf2687ff2f8a59a420cc88802de653fff76230c45172fb` |
| `patches\monogame-rumble.patch` | 2585 | `f4b387ce1e90e5ab87c52d61d700e0817e874715aff557f9031e685b97587f28` |
| `patches\smoke-rumble.patch` | 2452 | `b2422d0c9a6e7ea0ed1ce04d8592440faa7cf4584586c316beb484cfb7269588` |
| `diffs\build.sh.diff` | 3210 | `48cf77dae36bc3b197a85f92d79cd9f31d17818aeef1235e9f349aa657a46810` |
| `logs\compile-check.txt` | 1208 | (standalone compile transcript, see §6) |
| `logs\smoke-summary.txt` | — | key lines of both NeXium runs |
| `include\mgruntime\*.h` | — | headers from the rebuilt tree (API unchanged, 156 exported `MGG_/MGP_/MGM_/MGA_/MGI_` symbols) |

Non-reproducibility: `libFAudio.a` has the same size as repo main (1,771,018 B) but a different hash
(`97dd6b79…` vs repo `5ce9607c…`) and `libSDL2.a` grew 9,507,956 -> 9,526,540 B (`SDL_sysjoystick.o`
+2,245 B of code/bss debug data, 92,216 vs 73,632 B object); SDL/FAudio archive builds embed
timestamps/debug info, so only sizes/symbols are comparable. `libmgruntime.a` grew 10,406,784 ->
10,411,160 B (diagnostics + recompiled `MGP_sdl.o`).

No `StardewMAPI-nx.nro` was relinked here (coordinator's AOT/NSP step).

## 6. Verification

### 6.1 Patch application and compile

* `build.sh` staged and patched both trees with 0 rejects (`out\logs\build-rumble.log`);
  `out\logs\patch-dryrun.txt` re-checks with GNU patch 2.8.1 on pristine sources:
  `sdl2-rumble.patch` on `SDL_sysjoystick.c`, `monogame-rumble.patch` on `MGP_sdl.cpp` after the
  repo `monogame-switch.patch`, `smoke-rumble.patch` on repo `Program.cs` and `build.sh.diff` on
  repo `build.sh` — all `patching file ...`, 0 rejects, patched sha256 == the files used in the build.
* Standalone compile of the patched `SDL_sysjoystick.c` with the exact SDL2 Makefile flags
  (`-g -O3 -Wall -Wno-unused-local-typedefs -fno-strict-aliasing -fPIC -D__SWITCH__
  -march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -ftls-model=local-exec -isystem
  /opt/devkitpro/libnx/include -I/opt/devkitpro/portlibs/switch/include -DSDL_SWITCH_VULKAN_ONLY
  -Wdeclaration-after-statement -Werror=declaration-after-statement -D_REENTRANT …`), and again with
  `-Wextra -Wno-unused-parameter`: **rc=0, 0 errors, 0 warnings** (`out\logs\compile-check.txt`;
  `.text` 5,371 B vs 3,126 B upstream). The `sdl2-make.log` has no `joystick/switch` warnings (only a
  pre-existing `SDL_egl.c` unused-variable warning).
* `MGP_sdl.cpp` (compiled by `build.sh` with `-Wall -Wextra -Wno-unused-parameter
  -Wno-missing-field-initializers`): stderr (`out\logs\MGP_sdl.cpp.stderr.txt`) contains only the 3
  pre-existing `-Wempty-body` / `-Wmisleading-indentation` warnings at `MGP_Window_Destroy`
  (lines 1038/1041); nothing from the added lines (1365+, 1412+).

### 6.2 NeXium 0.1.0 (patched Dynarmic, `nexium-patched-dynarmic.exe`)

`mg-smoke2.nro` built from `work\mgruntime\out` (includes `sdl2-rumble` + `monogame-rumble` +
`smoke-rumble`). Runner: `scripts\run_smoke2.ps1` (sets `NEXIUM_DATA_ROOT=hw-rumble\nexium-data`,
`NEXIUM_CPU_BACKEND=dynarmic`, `NEXIUM_VIBRATION_TRACE=1`, `NEXIUM_RUMBLE_TRACE=1`; kills the process
after the run). Full logs: `out\logs\mg-smoke2-{docked,handheld}.log`, `out\logs\nexium-{docked,handheld}.log`,
plus `out\logs\smoke-summary.txt`. No NeXium process left running afterwards (`Get-Process nexium` = 0).

* **Docked/default** (`smoke-runs\v2-hh1`, 21.8 s, `console mode initialized as Docked`):
  * `mg-rumble: init pad=0 id=0x0 style=0x1 handles=2 h0=0x00000003 h1=0x00010003`
  * `mg-rumble: GetCaps id=0 hasRumble=1`
  * `INPUT: GamePad[0] connected name='Switch Controller' id=000038f853776974636820436f6e7400 type=GamePad
    A=True B=True X=True Y=True Start=True Back=True LeftStick=True RumbleL=True RumbleR=True`
  * `mg-rumble: send pad=0 handles=2 low=65535 high=65535 amp=(1.000, 1.000)`
  * `mg-rumble: SetVibration id=0 left=1.000 right=1.000 -> 0 ok`
  * `RUMBLE: frame 120 SetVibration(1,1) -> true`, `RUMBLE: frame 180 SetVibration(0,0) -> true`
  * `PASSED managed Main end rc=0`; NeXium log: hid cmd 203 (CreateActiveVibrationDeviceList),
    `IActiveVibrationDeviceList` cmd 0 (ActivateVibrationDevice), hid cmd 206 rc=0 (SendVibrationValues),
    0 `[ERROR]` lines.
* **Handheld** (`-Docked 0`, `smoke-runs\v2-handheld`, 33.7 s, `console mode initialized as Handheld`):
  * `mg-rumble: init pad=0 id=0x20 style=0x2 handles=2 h0=0x00002004 h1=0x00012004` — this is exactly
    the path upstream broke (Handheld id 0x20 + NpadHandheld style 0x2; upstream asked No1 with style 0).
  * same caps (`hasRumble=1`, `RumbleL=True RumbleR=True`), send, `SetVibration(1,1) -> true`,
    `SetVibration(0,0) -> true`, `PASSED managed Main end rc=0`; NeXium log 203 / IActiveVibrationDeviceList
    cmd 0 / hid cmd 206 rc=0, 0 `[ERROR]` lines.

NeXium has no rumble hardware; it validates the IPC sequence and values handed to HID, not the feel.

## 7. Coordinator integration steps

1. Apply `out\diffs\build.sh.diff` to `native/mgruntime/build.sh` and copy
   `out\patches\sdl2-rumble.patch` + `out\patches\monogame-rumble.patch` into
   `native/mgruntime/patches/` (optionally also `smoke-rumble.patch` -> `smoke/App/Program.cs`:
   `patch -p1 < smoke-rumble.patch` from `native/mgruntime`).
2. Rebuild: `MGRUNTIME_BUILD_SMOKE=1 bash build.sh` (or copy `out\libmgruntime.a`, `out\libSDL2.a`,
   `out\libFAudio.a`, `out\include\mgruntime\*` if using the scratch artifacts directly).
3. Relink with the coordinator's current unified build (stage_aot/stage_link as in
   `hw-defect-ui-scaling.md` §6): `inputs/mgruntime` gets the new `libmgruntime.a`, `libSDL2.a`,
   `libFAudio.a` (or leave FAudio if unchanged) and `include/mgruntime`, then `stage_link.sh`.
   No `MonoGame.Framework.dll` (compat) change; no IL/BCL/compat-patch change.
4. Keep `libSDL2.a` and `libmgruntime.a` from the same build (the SDL library carries the driver fix;
   `libmgruntime.a` carries only the diagnostics, so a mismatch would only lose logs, not rumble).

## 8. Hardware test checklist / expected result

Before testing: System Settings -> Controllers -> **Controller Vibration = ON**; in Stardew
Options -> **Controller Rumble = ON** (default ON; the option is greyed out until a gamepad is
detected); play with gamepad controls (Stardew enables `options.gamepadControls` automatically when
`GamePad.GetState` reports connected; press a pad button/move a stick if needed).

1. Start the relinked NRO (hbmenu applet mode or installed), load a save.
2. Boot log (nxlink / launcher log) should contain one of:
   * handheld, Joy-Cons attached: `mg-rumble: init pad=0 id=0x20 style=0x2 handles=2 h0=0x00002004 h1=0x00012004`
   * docked, Pro Controller: `mg-rumble: init pad=0 id=0x0 style=0x1 handles=2 h0=0x00000003 h1=0x00010003`
   * docked, Joy-Cons in grip: `mg-rumble: init pad=0 id=0x0 style=0x4 handles=2 h0=0x00000005 h1=0x00010005`
   * followed by `mg-rumble: GetCaps id=0 hasRumble=1` and `RumbleL=True RumbleR=True` in
     `mg-smoke2`-style logs.
3. Trigger rumble — easiest: hit a rock/tree/weed with a tool (`Tool.DoFunction`), or let a slime/
   monster hit you (`Farmer.takeDamage` -> `rumble(0.75, 150 ms)`), or reel a fish (`FishingRod`
   -> `rumble(0.95, 200 ms)`). The first real request logs
   `mg-rumble: send pad=0 handles=2 low=… high=… amp=(…)` and
   `mg-rumble: SetVibration id=0 left=… right=… -> 0 ok`.
4. Expected feel: a short dual-actuator buzz on both Joy-Cons / both Pro Controller grips, lasting
   the pulse (150-200 ms for damage/fishing, fade for `rumbleAndFade`), then silence. While idle,
   Stardew calls `SetVibration(0,0)` every frame (SDL skips repeated identical values, so no log
   spam and no IPC spam).
5. Undock/re-dock while the game is running, or turn the controller off/on: the style snapshot changes
   -> `mg-rumble: init pad=0 id=… style=…` again; rumble should follow the new controller.
6. Troubleshooting by log:
   * no `mg-rumble: init` line at all -> old `libSDL2.a`/`libmgruntime.a` linked (or stdout not captured);
   * `init pad=0 failed (styleSet=0x…)` -> `ActivateVibrationDevice` rejected every candidate (check
     system vibration setting, controller is genuinely connected/active for the applet, firmware);
   * `SetVibration … -> -1 err=…` / `send` then failure -> `hidSendVibrationValues` rejected the handle
     (see `nexium`/`sd` log for `No vibration-capable Switch controller on pad 0` -> `GetNpadStyleSet`
     empty at that moment: controller not connected to the app's supported npad ids, e.g. applet-mode
     controller assignment);
   * `hasRumble=0` -> the patched SDL2 driver is not the one linked.

## 9. Caveats / remaining uncertainty

* **No real-controller confirmation yet.** NeXium exercises the exact IPC (203 / IActiveVibrationDeviceList
  cmd 0 / 206 rc=0) for both `(No1, FullKey)` and `(Handheld, Handheld)` with 2 handles, but cannot
  confirm the actuator feel or that hardware HID accepts the two-handle `ActivateVibrationDevice` for
  the active style; that is the main open item.
* **Intensity/frequency mapping is a choice.** SDL low/high are mapped linearly to `amp_low`/`amp_high`
  (0..1) with fixed `freq_low = 160 Hz`, `freq_high = 320 Hz`. If rumble feels too strong/weak or
  buzzy on hardware, tune the scale (e.g. `amp = 0.6f * raw/65535`) or frequencies in
  `SWITCH_FillVibrationValue` — a one-line change, no logic impact. Stardew passes `left == right == n`
  (0.1..1.0), so both actuators get the same value.
* **Two handles on third-party pads.** Styles FullKey/Handheld/JoyDual/SystemExt/System request 2
  handles with fallback to 1; a pad that reports a 2-handle style but lacks the second actuator falls
  back to 1 handle. Single Joy-Cons use 1 handle. `NpadGc` (GameCube, ERM motors) is intentionally not
  handled — it needs `hidSendVibrationGcErmCommand`, out of scope.
* **Persistence / duration.** libnx docs and the official example say a vibration value persists until
  changed; Stardew sends `(0,0)` every frame when idle and after each pulse, SDL additionally expires
  after `0xFFFF` ms and resends every 2 s, and `SWITCH_JoystickClose/Quit` send a zero value. If
  hardware turns out to auto-stop vibration after a timeout, the 2 s SDL resend is slower than a
  pulse; a driver-side periodic resend is not implemented (would only matter if the HID service does
  not persist values — libnx's example relies on persistence).
* **Applet mode / permissions.** `padConfigureInput(8, NpadStandard)` advertises No1..No8 + Handheld
  and libnx's own vibration example uses the same calls in an applet-capable NRO. If an applet-mode
  NRO in docked mode is restricted to a different Npad id/style than `No1`, the snapshot-driven retry
  will not find a style set and logs `init failed (styleSet=…)` (or nothing if the style set is 0).
* **System setting.** Controller Vibration OFF in System Settings makes the HID service refuse
  vibration; the driver does not check `hidIsVibrationPermitted()`.
* **Multiplayer.** Stardew's PC `Rumble.update` only drives `Game1.playerOneIndex` (Player One); pads
  2..8 are supported by the driver (`No2..No8` ids, lazy init) but the game never calls them.
* **Archives are not bit-reproducible** (`libSDL2.a`, `libFAudio.a` hashes differ from repo main at the
  same source state); compare sizes/symbols, or rebuild via `build.sh`.
* **`MonoGame.Framework.dll` (smoke copy)** built by `build_smoke.sh` is unchanged (same as repo main
  apart from nothing); only `smoke/App/Program.cs` differs by the optional smoke patch.

## 10. Evidence index (paths / commands)

* Game IL/decomp: `hw-rumble\decomp\StardewValley.{Rumble,InputState,Game1,Options,Menus.OptionsPage}.decompiled.cs`;
  `ilscan` (`hw-rumble\scripts\ilscan`, Mono.Cecil 0.11.6) outputs `hw-rumble\scripts\rumble-refs.txt`
  (46 hits) and `rumble-refs2.txt` (only `GamePad.SetVibration`).
* MonoGame: repo `native\mgruntime\.cache\src\MonoGame-3.8.6.1\MonoGame.Framework\Input\GamePad.cs`,
  `Platform\Native\GamePad.Native.cs`, `native\monogame\sdl\MGP_sdl.cpp`.
* SDL2: repo `native\mgruntime\.cache\src\SDL2\src\joystick\switch\SDL_sysjoystick.c`,
  `src\joystick\SDL_joystick.c` (`SDL_JoystickRumble`/`SDL_JoystickUpdate`), `SDL_gamecontroller.c`.
* libnx 4.12.0: `docker run --rm --entrypoint bash stardewmapi-nx-toolchain:20260219-rel3` reading
  `/opt/devkitpro/libnx/include/switch/services/hid.h` (lines 1422-1445, 2063-2135, 215-245) and
  disassembling `hid.o` from `/opt/devkitpro/libnx/lib/libnx.a` (`hidInitializeVibrationDevices`,
  `hidSendVibrationValues`); libnx source clone `...\opencode\libnx\nx\source\services\hid.c` (line
  1118+, 1282+), `nx\source\runtime\pad.c`, `nx\include\switch\runtime\pad.h` (padInitializeDefault);
  example `C:\UnityProjects\DevKitPro\examples\switch\hid\vibration\source\main.c`.
* Build/verify: `hw-rumble\work\mgruntime\build-rumble.log`, `hw-rumble\out\logs\*`,
  `hw-rumble\scripts\{run_smoke2.ps1,mgp_prep.sh}`.
