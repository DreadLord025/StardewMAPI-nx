# MonoGame smoke ladder — rung 2: SpriteBatch/SpriteEffect + BasicEffect, gamepad input, FAudio

**Date:** 2026-12-20
**Phase:** 2 (MonoGame DesktopVK `mgruntime` bring-up ladder, rung 2 after the clear-only
`mg-smoke.nro` of `docs/research/monogame-mgruntime-build.md`)
**Status: PASS in NeXium 0.1.0 and VERIFIED on real Switch V2 hardware (Mariko, HOS 23.6.0, UltraNX 3.1 R4)** — hardware run 1 confirmed input/audio/exit but exposed torn/flickering rendering; root-caused and fixed in `patches/monogame-buffer-sync.patch`; the rebuilt `out/mg-smoke2.nro` (77,723,956 B, SHA-256 `329c811c…74c6`) was **retested on hardware: PASS** (§10.8) — 4 steady corner sprites, correct gradient rectangle, movable centre sprite, short 440 Hz beep, 50 input events (A/B/X/Y, triggers, shoulders, D-pad, sticks), `PASSED managed Main end rc=0`; the SD payload was removed after the test.
NeXium 0.1.0: `mg-smoke2: PASSED managed Main end rc=0` after
300 frames, 600 `mw3d` draw calls (SpriteBatch + BasicEffect), 300 presents,
SpriteEffect + BasicEffect SPIR-V translated (`all ops covered`),
`Switch Controller` GamePad connected, 10 injected input events logged/reported,
FAudio `SoundEffect` initialized and playing a 440 Hz tone, 0 error lines,
and the BasicEffect gradient quad visible in 27/27 NeXium presentation snapshots
(`QUAD=215,6,33|28,249,5|24,6,225|219,249,5|mid=2,128,127`). The SpriteBatch
textured sprites compile and draw in NeXium but are invisible there because
NeXium's Maxwell compute engine skips NVK's 4096-invocation texture-upload
meta shader (`compute-unsupported program=0xed80`); the in-guest
`Texture2D.SetData → GetData` round-trip returns the exact quadrant colours
(`(ok)`), so this is a NeXium 0.1.0 emulation limitation, not an mgruntime bug
(§5.2). Hardware run 1 (Switch V2, Mariko, HOS 23.6.0, UltraNX 3.1 R4)
confirmed the Applet/input/audio/exit path and the texture readback, and showed
torn/skewed/flickering geometry and gradient quad on real NVK: dynamic
vertex/index/uniform buffers were written into cached, non-`HOST_COHERENT`
VMA memory without `vmaFlushAllocation()` and discarded buffers could be
reused while still in flight (§10).

---

## 1. Result summary

| Item | Value |
|---|---|
| Output | `native/mgruntime/out/mg-smoke2.nro` (git-ignored) |
| NRO size | **77,723,956 bytes** (fixed build; previous rung-2 build 77,719,860 B) |
| NRO SHA-256 | `329c811cc013a331cc60f71d58973e8e607958c34ecf1a5671c2e331859b74c6` (fixed build from `bash native/mgruntime/build.sh`; pre-fix build `b6c00763003ecf288ac480e91e11f95214259e76fc50f63e780ff0f116d29274`) |
| ELF | `native/mgruntime/build/smoke/mg-smoke2.elf`, 122,200,856 B, SHA-256 `ee300b92903a215e37a28dac9c85b78a5009f3393c0ab3923ede7f39b5b573ef`; text 42,531,438 / data 740,008 / bss 656,600 (dec 43,928,046) |
| Undefined symbols in ELF | **0** |
| `out/libmgruntime.a` | 10,348,718 B, SHA-256 `da307a49c3e83ff84b27c913524b83d4119c41701cac78139d9212ce5d1b19d4` (fixed build; includes Switch GameController mapping + `monogame-buffer-sync.patch`) |
| `out/libSDL2.a` | 9,493,806 B, SHA-256 `b2e6f37eb60037dfbdd7705b080e22a80aeadb8d84782cf32bde87db8fc271a2` (new: `patches/sdl2-audio.patch`) |
| `out/libFAudio.a` | 1,771,018 B, SHA-256 `5ce9607cc69140e201fea22332c5c2e637a9cb698a08920c3b5822165804e88b` (unchanged) |
| `mg-smoke2.dll` | 19,968 B trimmed; AOT 142/142 methods |
| `MonoGame.Framework.dll` | 223,232 B trimmed (rung 1: 154,624 B); AOT 4983/5007 methods |
| Trimmed DLLs / AOT modules | 13 / 13 (same set as rung 1) |
| Managed app build | `dotnet build smoke/App/App.csproj` → **0 warnings, 0 errors** (`build/smoke/app-build.log`) |
| Launcher / audio wrap compile | `main.c`, `nx_audio_wrap.c` compiled with `-Wall -Wextra`: no warnings |
| ILLink | 4 benign warnings (IL2026 ×3 CoreLib features, IL2100 SDK XML wildcard), same as rung 1 |
| NeXium 0.1.0 | **PASS**: `PASSED managed Main end rc=0`; 300 frames; **`mw3d draws=600`** (2/frame: SpriteBatch indexed + BasicEffect non-indexed), `clears=301`, `gpfifo_submits=318`, `fb deq=301 q=300 submit=300 drain=300`; 2 stock effects translated (`all ops covered`); 10 input events; FAudio playing; 0 error lines; 27/27 snapshots show the BasicEffect quad |
| Hardware | Run 1 (`b6c00763…`): input, audio init, texture readback and applet exit worked; rendering corrupted/flickering (torn/skewed sprites + gradient quad). Fixed NRO (77,723,956 B, `329c811c…74c6`) copied to `/switch/StardewMAPI-nx/mg-smoke2.nro` via `tools/mtp-tool` (only file in that folder, size verified over MTP); retest pending (§10) |
| Toolchain | `stardewmapi-nx-toolchain:20260219-rel3` (devkitA64 GCC 15.2.0, libnx, .NET SDK 9.0.102 via `smoke/global.json`, `/opt/mono-nx-sdk`) |

Byte-level reproducibility note (same as rung 1): two builds with identical sizes
produce different ELF/NRO SHA-256 (managed/AOT timestamps); hashes above are from
the final full `bash native/mgruntime/build.sh` run that was re-verified in
NeXium and deployed.

---

## 2. What was added (and where)

Scope: only `native/mgruntime/**` and this document.

| Path | Change |
|---|---|
| `smoke/App/Program.cs` | Rewritten as the rung-2 smoke game (`mg-smoke2`): in-memory 64×64 RGBA quadrant texture + `SpriteBatch` (`SpriteEffect`) drawing 4 static corner sprites, a moving 96×96 sprite, per-button source-rect indicators; `BasicEffect` (`VertexPositionColor`, 2 triangles, ortho 1280×720) gradient quad; `GamePad.GetState`/`Keyboard.GetState` polling with transition logs and visual reactions; FAudio `SoundEffect` 0.6 s 440 Hz PCM tone with failure fallback; texture readback self-check; still clears CornflowerBlue and auto-exits after 300 frames. |
| `smoke/App/App.csproj` | `AssemblyName mg-smoke2`, `RootNamespace MgSmoke2`, `<Nullable>enable</Nullable>`. |
| `smoke/aot_config.ini` | `default_assembly = /mg-smoke2.dll`, `file_io_redirect = sdmc:/switch/StardewMAPI-nx/mg-smoke2.log`; applet exit unchanged (`exit_process_on_end = true`). |
| `smoke/main.c` | Markers renamed `mg-smoke2:`; `fflush(stdout)` in `mg_smoke_log` so the SD log is readable live (was fully buffered until exit); same launcher flow (`mg_smoke_log` symbol and AOT module registration unchanged). |
| `smoke/nx_audio_wrap.c` | **New** (original minimal implementation of the SDL audio workaround described in `monogame-vulkan.md`/`switch-assets-input.md`; same technique as johnuzoka/terrabuilder-nx `native/shared/nx_audio.c`, which has no license file — nothing copied): `__wrap_SDL_OpenAudioDevice` raises FAudio's 10 ms period (480 frames) to `NX_AUDIO_SAMPLES` (default 1024 frames ≈ 21 ms); `__wrap_SDL_SetThreadPriority` moves SDL's mixer (TIME_CRITICAL) and FAudio's FACT (HIGH) threads to core `NX_AUDIO_CORE` (default 2) at priorities `0x2A`/`0x2B`. |
| `smoke/build_smoke.sh` | Builds `mg-smoke2.dll` → ILLink → AOT → RomFS → link → `out/mg-smoke2.nro`; compiles `nx_audio_wrap.c` (needs `build/sdl2-install/include/SDL2/SDL.h`); links with `-Wl,--wrap=SDL_OpenAudioDevice -Wl,--wrap=SDL_SetThreadPriority`; clears `smoke/App/{bin,obj}` before the app build; prints app build warnings if any. NACP title `StardewMAPI-nx MonoGame Vulkan Smoke 2`. `out/mg-smoke.nro` is no longer rebuilt (rung-1 artifact stays as-is on disk). |
| `patches/monogame-switch.patch` | New hunk in `MGP_Platform_Create` (`sdl/MGP_sdl.cpp`), `#if defined(__SWITCH__)`: two-phase SDL init — `SDL_Init(SDL_INIT_JOYSTICK)` → `SDL_JoystickGetDeviceGUID(0)` → `SDL_GameControllerAddMapping("<guid>,Switch Controller,a:b0,b:b1,x:b3,y:b2,back:b11,start:b10,leftshoulder:b6,rightshoulder:b7,leftstick:b4,rightstick:b5,lefttrigger:b8,righttrigger:b9,dpup:b13,dpdown:b15,dpleft:b12,dpright:b14,leftx:a0,lefty:a1,rightx:a2,righty:a3,")` → main `SDL_Init(... | SDL_INIT_GAMECONTROLLER | ...)`, whose `SDL_GameControllerInit()` then queues `SDL_CONTROLLERDEVICEADDED` for the already-present mapped joysticks. Logs `Switch GameController mapping <guid>: added/updated (n)`. |
| `patches/sdl2-audio.patch` | **New**: `src/audio/switch/SDL_switchaudio.c` — `SWITCHAUDIO_PlayDevice` waits are bounded (`SWITCHAUDIO_WaitWaveBufState`, 64 `audrvUpdate`/`audrenWaitFrame` iterations, then sleeps one device period) so a stubbed/wedged audren renderer cannot spin the mixer thread at 100% or hang `SDL_CloseAudioDevice()`; also fixes an out-of-bounds read (`buffer[-1]`) when neither wave buffer is Free/Done nor Playing (both Queued). |
| `build.sh` | Applies `patches/sdl2-audio.patch` after `sdl2-vulkan.patch` and `patches/monogame-buffer-sync.patch` after `monogame-switch.patch`; stages the patch hashes into `$STAGE_MG/.mgruntime-patch` / `$STAGE_SDL/.mgruntime-patch` and re-copies/re-patches (and removes `build/sdl2-install` for SDL) automatically when a patch changes, so `MGRUNTIME_CLEAN_SRC=1` is no longer required to pick up patch edits. |
| `patches/monogame-buffer-sync.patch` | **New (§10)**: `vulkan/MGG_Vulkan.cpp` — `vmaFlushAllocation()` after CPU writes to mapped dynamic buffers (`MGVK_BufferCopyAndFlush` overloads, texture staging); `MGVK_TouchDrawBuffers()` stamps vertex/index buffers with the using frame and `MGVK_BufferDiscard()` only reuses free-list buffers once `device->frame - buffer->frame >= freeFrames`, preventing reuse while an in-flight frame still reads them. |
| `README.md` | Updated rung-2 output hashes, layout, smoke description, hardware instructions, limitations. |

### 2.1 Gamepad mapping (`MGP_Platform_Create`)

devkitPro SDL2 2.28.5's Switch joystick driver (`src/joystick/switch/SDL_sysjoystick.c`)
exposes 8 raw `"Switch Controller"` joysticks (pad 0 = `No1`+`Handheld`) and
`SWITCH_JoystickGetGamepadMapping()` returns `SDL_FALSE`, so SDL never creates
game controllers and MonoGame's SDL_GameController-driven `GamePad` never sees
the pad (`docs/research/switch-assets-input.md` §5.2/§5.5). The mapping is added
**before** `SDL_Init(SDL_INIT_GAMECONTROLLER)` because
`SDL_GameControllerAddMapping()` after init does not emit controller-added
events for already-connected joysticks. The GUID is name-derived by the driver,
so it is read at runtime with `SDL_JoystickGetDeviceGUID(0)` after
`SDL_Init(SDL_INIT_JOYSTICK)`; observed GUID:
`000038f853776974636820436f6e7400` (`SDL_CreateJoystickGUIDForName("Switch Controller")`).

Switch-label mapping (same as `switch-assets-input.md` §5.5 recommended):

| SDL controller | Joystick button | Switch | MonoGame `Buttons` |
|---|---|---|---|
| `a` | b0 | A (right face) | `A` |
| `b` | b1 | B (bottom face) | `B` |
| `x` | b3 | Y (left face) | `X` |
| `y` | b2 | X (top face) | `Y` |
| `back` / `start` | b11 / b10 | Minus / Plus | `Back` / `Start` |
| `leftshoulder`/`rightshoulder` | b6 / b7 | L / R | `LeftShoulder`/`RightShoulder` |
| `leftstick`/`rightstick` | b4 / b5 | L3 / R3 | `LeftStick`/`RightStick` |
| `lefttrigger`/`righttrigger` | b8 / b9 | ZL / ZR | (button events map to `INVALID` in `MGP_sdl.cpp`; not exposed) |
| `dpup/dpdown/dpleft/dpright` | b13/b15/b12/b14 | D-pad Up/Down/Left/Right | `DPad*` |
| `leftx/lefty` `rightx/righty` | a0/a1 a2/a3 | sticks (driver pads Y down) | `ThumbSticks` (MonoGame inverts Y back to up-positive) |

NeXium log: `Switch GameController mapping 000038f853776974636820436f6e7400: updated (0)`
(the mapping is added over SDL's default table; `SDL_GameControllerInit` then
pushed controller-added events). App log:
`INPUT: GamePad[0] connected name='Switch Controller' id=000038f853776974636820436f6e7400 type=GamePad A=True B=True X=True Y=True Start=True Back=True LeftStick=True`.

### 2.2 App behaviour

* **Frame loop**: `GraphicsDevice.Clear(Color.CornflowerBlue)`; `SpriteBatch.Begin()` default
  (SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp,
  DepthStencilState.None, RasterizerState.CullCounterClockwise, stock
  `SpriteEffect`); draws 4 corner sprites (whole 64×64 texture at 128×128, 24 px
  margin), the moving 96×96 sprite (tinted by held face buttons), and up to 4
  per-button 64×64 indicator quads at bottom centre (each one solid 32×32
  quadrant drawn via a source rectangle); `SpriteBatch.End()`. Then `BasicEffect`
  (`VertexColorEnabled=true`, Texture/Lighting off, `CreateOrthographicOffCenter(0,1280,720,0,0,-1)`,
  `BlendState.AlphaBlend`, `RasterizerState.CullNone`, `DepthStencilState.None`)
  draws a 440×80 px gradient quad at (420,30)–(860,110) through
  `DrawUserPrimitives(PrimitiveType.TriangleList, 6 vertices, 2 triangles)`.
  Still auto-exits after 300 frames (~5 s at 60 Hz FIFO); `Buttons.Start`
  (Switch Plus) exits early after frame 30.
* **Texture**: 64×64 `SurfaceFormat.Color`, quadrants Red (TL), Lime (TR), Blue
  (BL), Yellow (BR). After `SetData`, `GetData` is read back and the four
  quadrant centres are logged:
  `SPRITE: texture readback TL=255,0,0,255 TR=0,255,0,255 BL=0,0,255,255 BR=255,255,0,255 (ok)`.
* **Input**: `PollInput()` reads `GamePad.GetCapabilities(PlayerIndex.One)`,
  `GamePad.GetState(PlayerIndex.One)` and `Keyboard.GetState()` each Update
  (and once at end of LoadContent). It logs connection changes, button
  press/release transitions (`pressed=`/`released=` with the full `buttons=`
  mask), left-stick changes (≥0.25 on an axis), keyboard key press/release,
  and at exit an input summary (`N input events observed` or
  `no gamepad or keyboard input events observed`). The left stick moves the
  centre sprite by 8 px/frame (clamped), held A/B/X/Y tint it and light the
  bottom indicator quads.
* **Audio**: `SoundEffect.Initialize()` → 16-bit mono 48 kHz PCM, 440 Hz,
  0.6 s, 10 ms fade in/out, amplitude 0.5 → `new SoundEffect(pcm, 48000, Mono)`
  → `CreateInstance()` → `Volume = 0.6` → `Play()`. The whole setup and the
  frame-30 state query are inside `try/catch`; failure logs
  `AUDIO: unavailable: <Type>: <message>` (and `SoundEffect` init failure never
  aborts the run). Success logs the play state at start and again at frame 30.

---

## 3. Build (reproducible commands)

From the repository root:

```sh
bash native/mgruntime/build.sh            # host re-exec in stardewmapi-nx-toolchain:20260219-rel3
```

or, for an app-only rebuild inside the toolchain (native libs already built):

```sh
docker run --rm --platform linux/amd64 \
  -v "C:/Users/DreadLord/Downloads/Nintendo/StardewMAPI-nx/native/mgruntime:/work" -w /work \
  stardewmapi-nx-toolchain:20260219-rel3 /bin/bash /work/smoke/build_smoke.sh
```

`bash -n native/mgruntime/build.sh` and `bash -n native/mgruntime/smoke/build_smoke.sh`
are clean. Patch edits now auto-restage: `build.sh` hashes
`patches/monogame-switch.patch` and `patches/sdl2-{vulkan,audio}.patch` and
re-copies/re-patches the staged trees (and drops `build/sdl2-install` so SDL2
rebuilds) when a stamp differs.

Final `bash native/mgruntime/build.sh` tail:

```text
[mgruntime] patching MonoGame (patches/monogame-switch.patch)
patching file native/monogame/vulkan/MGG_Vulkan.cpp
patching file native/monogame/common/MG_Storage.cpp
patching file native/monogame/sdl/MGP_sdl.cpp
[mgruntime] patching SDL2 (patches/sdl2-vulkan.patch, patches/sdl2-audio.patch)
...
[mgruntime] libmgruntime: 10344758 bytes, ...
[mg-smoke2] 2/9 dotnet build smoke/App
[mg-smoke2] 3/9 ILLink trim
[mg-smoke2]     trimmed DLLs: 13
[mg-smoke2] 4/9 mono-aot-cross (full,static,direct-icalls,direct-pinvoke)
...
[mg-smoke2] 7/9 compiling launcher
[mg-smoke2] 8/9 linking build/smoke/mg-smoke2.elf
[mg-smoke2] 9/9 packaging out/mg-smoke2.nro
   text	   data	    bss	    dec	    hex	filename
42530702	 740008	 656600	43927310	29e470e	/work/build/smoke/mg-smoke2.elf
-rwxr-xr-x 1 root root 122194720 Dec 20 00:36 /work/build/smoke/mg-smoke2.elf
-rw-r--r-- 1 root root     16384 Dec 20 00:36 /work/build/smoke/mg-smoke2.nacp
-rw-r--r-- 1 root root  77719860 Dec 20 00:36 /work/out/mg-smoke2.nro
9410e0f7d6ec339f1263ddf2551c246b968b92616dfe3ed76087e8413aaf3b71  /work/build/smoke/mg-smoke2.elf
b6c00763003ecf288ac480e91e11f95214259e76fc50f63e780ff0f116d29274  /work/out/mg-smoke2.nro
[mg-smoke2] done: out/mg-smoke2.nro (77719860 bytes)
```

`build/smoke/app-build.log`: `Build succeeded. 0 Warning(s) 0 Error(s)`.

AOT (`build/smoke/aot/mono_aot.log`): `mg-smoke2.dll` 142/142,
`MonoGame.Framework.dll` 4983/5007, CoreLib 2525/2525, 13 objects/modules.

ELF symbol checks (`aarch64-none-elf-nm build/smoke/mg-smoke2.elf`):
`undefined symbols: 0`; `MGG_Shader_Create`, `MGG_GraphicsDevice_DrawIndexed`,
`MGG_GraphicsDevice_Draw`, `vkCreateGraphicsPipelines`, `vkCmdDrawIndexed`,
`vkCmdDraw`, `mg_smoke_log`, `SWITCH_Vulkan_CreateSurface`,
`mono_aot_module_mg_smoke2_info`, `__wrap_SDL_OpenAudioDevice`,
`__wrap_SDL_SetThreadPriority` all `T`/`D`; disassembly shows two callers of
`__wrap_SDL_SetThreadPriority` (SDL thread startup) and two callers of
`__wrap_SDL_OpenAudioDevice` (FAudio platform). `__wrap_SDL_OpenAudioDevice`
branches to the real `SDL_OpenAudioDevice` for pass-through cases.

---

## 4. NeXium 0.1.0 harness

Isolated data root, fresh per run; `NEXIUM_DIAG=lite`, `NEXIUM_LOG_LEVEL=debug`,
`NEXIUM_HID_INJECT=<temp>\hid.txt`, `NEXIUM_SNAPSHOT_DIR=<run>\snapshots`,
`NEXIUM_SNAPSHOT_EVERY_MS=250`, `NEXIUM_HID_TRACE=1`; real
`%APPDATA%\NeXium\NRO\mg-smoke{2,}.nro` deleted before the run (stale-RomFS trap,
`docs/research/hello-aot-nro.md` §5.1) and removed afterwards; the two migrated
NRO copies and all snapshot BMPs are collected into the run directory and deleted
from `%APPDATA%` afterwards (`%APPDATA%\NeXium\NRO` empty, `logs` back to
`nexium-20261219-180014.log` only).

Input injection is synchronised on the **NeXium log** (`OutputDebugString: mg-smoke2: SPRITE: first frame drawn`),
not on the SD log: the launcher's stdout is a newlib file stream and was fully
buffered until exit in earlier runs (the final `main.c` now `fflush(stdout)`s
every `mg_smoke_log`). `NEXIUM_PRESENT_DUMP=1` produced no `present-*.bmp`
because the NVK `VK_NN_vi_surface` WSI path presents via the nvmap scanout
(`[vulkan-present] source=29:1280x720@...`) and never reaches NeXium's
`dump_present_frame()` call sites; `NEXIUM_SNAPSHOT_DIR` (presentation worker
readback) works and was used instead.

Injection script (each step wall-clock; `ms=` releases automatically):

```text
buttons=A ms=450      # A press/release (held ~0.45 s)
buttons=B ms=400      # B press/release
buttons=X,Y ms=400    # Switch X + Y
lx=1.0 ly=1.0 ms=350  # prime both stick axes (SDL consumes the first change per axis)
buttons=              # axes return to centre (primed)
lx=-1.0 ly=1.0 ms=500 # left stick left+up -> logged as (-1.00, 1.00)
keys=ENTER ms=350     # USB keyboard Enter press/release
buttons=
```

**SDL joystick note:** `SDL_PrivateJoystickAxis()` treats the first value change
of an axis as its initial-value calibration and drops the event, and the
devkitPro Switch driver only calls it on value changes. The harness therefore
moves each axis once, returns to centre, then moves again; without the prime
step only X was observed. This is an SDL behaviour, not an mgruntime bug; on
hardware the first stick motion of each axis after controller open is consumed
the same way (subsequent motion works normally).

---

## 5. NeXium verification (final run)

Run directory: `C:\Users\DreadLord\AppData\Local\Temp\opencode\mgruntime-rung2\final\`
(`nexium.log` 562,138 B, `mg-smoke2.log` 75 lines, `snapshots\snap-*.bmp` × 27).

### 5.1 SD log (`sdmc:/switch/StardewMAPI-nx/mg-smoke2.log`, full markers)

```text
--- starting log ---
libnx heap: 0x400000000-0x430000000 (768 MB)
mono heap: 0x430000000-0x460000000 (768 MB)
ICU initialized successfully. Default converter: UTF-8

CLDR version: 47.0.0.0

mg-smoke2: registering AOT modules
mg-smoke2: mono_jit_init
mg-smoke2: Loading assembly /mg-smoke2.dll
mg-smoke2: mono_jit_exec
mg-smoke2: managed Main start (args=0)
Switch GameController mapping 000038f853776974636820436f6e7400: updated (0)
mg-smoke2: SmokeGame constructed (SDL platform created)
Found 15 Vulkan instance extensions.
... (all 15, including VK_NN_vi_surface)
Found 2 Vulkan instance extensions required by SDL.
Retrieved Vulkan instance extensions required by SDL:
- VK_KHR_surface
- VK_NN_vi_surface
Vulkan instance version: 1.4.354
WARNING: NVK is not a conformant Vulkan implementation, testing use only.
Selected GPU: NVIDIA Tegra X1 (GM20B) (NVK GM20B)
Supported Vulkan API version: 1.4.354
[nvk] c186 per-part measurement and draw improvements: available (NVK_SWITCH_DRAW) (clock 19200000 Hz)
[nvk] set 4 by differences (port): available (NVK_SWITCH_DYN_UBO_DELTA)
mg-smoke2: SPRITE: texture readback TL=255,0,0,255 TR=0,255,0,255 BL=0,0,255,255 BR=255,255,0,255 (ok)
mg-smoke2: SPRITE: LoadContent: in-memory 64x64 RGBA texture (4 colour quadrants) + SpriteBatch (SpriteEffect) created
mg-smoke2: SPRITE: BasicEffect vertex-colour quad created (VertexPositionColor, 2 triangles, ortho 1280x720)
mg-audio: SDL_OpenAudioDevice 48000 Hz, 2 ch, 1024 frames (requested 480) -> device 2
mg-audio: thread mixer -> core 2 priority 0x2A (rc=0x0/0x0)
mg-smoke2: AUDIO: FAudio initialized (SoundEffect); playing 440 Hz mono 48000 Hz PCM 0.60 s (600 ms), state=Playing
mg-smoke2: Initialize: backbuffer 1280x720 format=Color depth=None
mg-smoke2: update 1
mg-smoke2: INPUT: GamePad[0] connected name='Switch Controller' id=000038f853776974636820436f6e7400 type=GamePad A=True B=True X=True Y=True Start=True Back=True LeftStick=True
mg-smoke2: SPRITE: first frame drawn (SpriteBatch/SpriteEffect: 4 corner sprites + moving sprite; BasicEffect: vertex-colour quad)
mg-smoke2: INPUT: frame 7 GamePad[0] pressed=A (buttons=A)
mg-smoke2: AUDIO: frame 30 voice state=Playing
mg-smoke2: INPUT: frame 33 GamePad[0] released=A (buttons=None)
mg-smoke2: update 60
mg-smoke2: INPUT: frame 41 GamePad[0] pressed=B (buttons=B)
mg-smoke2: draw 60/300
mg-smoke2: INPUT: frame 65 GamePad[0] released=B (buttons=None)
mg-smoke2: INPUT: frame 77 GamePad[0] pressed=X,Y (buttons=X,Y)
mg-smoke2: update 120
mg-smoke2: INPUT: frame 102 GamePad[0] released=X,Y (buttons=None)
mg-smoke2: draw 120/300
mg-smoke2: update 180
mg-smoke2: INPUT: frame 166 GamePad[0] leftStick=(-1.00, 1.00)
mg-smoke2: draw 180/300
mg-smoke2: INPUT: frame 196 GamePad[0] leftStick=(0.00, 0.00)
mg-smoke2: INPUT: frame 205 Keyboard pressed=Enter
mg-smoke2: update 240
mg-smoke2: INPUT: frame 234 Keyboard released=Enter
mg-smoke2: draw 240/300
mg-smoke2: update 300
mg-smoke2: draw 300/300
mg-smoke2: 300 frames drawn, calling Exit()
mg-smoke2: INPUT: summary: 10 input events observed (gamepad_connected=true)
mg-smoke2: PASSED managed Main end rc=0
mg-smoke2: managed Main returned
Terminating application
```

NeXium `OutputDebugString` timestamps: first frame 02:37:15.104, draw 60
16.173, 120 17.173, 180 18.174, 240 19.173, 300 20.173 → **5.07 s for 300
frames** (≈ 59.2 Hz; 60-frame marks 1.000 s apart), `PASSED` at 20.900.
`IGBP::QueueBuffer binder=256 swap_interval=1` at 15.113.

### 5.2 GPU evidence

```text
[02:37:15.116] [DEBUG] [nexium_nvdrv::gpu::vk_dispatch] shader translated: vs_addr=0x1efdf9ec30 fs_addr=0x1efdf9eab0 all ops covered   <- SpriteEffect
[02:37:15.126] [DEBUG] [nexium_nvdrv::gpu::vk_dispatch] shader translated: vs_addr=0x1efdf9e8b0 fs_addr=0x1efdf9e730 all ops covered   <- BasicEffect
[02:37:15.113] [ INFO] [nexium_kernel::kernel::svc] IGBP::QueueBuffer binder=256 swap_interval=1 (was None)
...
[02:37:20.392] [ INFO] [nexium_runner::boot] [gpu] gpfifo_submits=318 (+46/s) entries=1590 (+234/s) methods=131376 (+20195/s) | mw3d draws=600 (+94) clears=301 (+47) | fermi2d blits=0 (+0) | mwdma blits=0 (+0) | fences=318 (+47)
[02:37:21.392] [ INFO] [nexium_runner::boot] [gpu] gpfifo_submits=318 (+0/s) entries=1590 (+0/s) methods=131376 (+0/s) | mw3d draws=600 (+0) clears=301 (+0) | fermi2d blits=0 (+0) | mwdma blits=0 (+0) | fences=318 (+0)
[02:37:21.392] [ INFO] [nexium_runner::boot] [fb]  rb=3 deq=301 q=300 submit=300 drain=300 vsync=0 | nvmaps create=70 alloc=70 | frame_q_depth=0
```

`mw3d draws=600` = 2 draws per frame × 300 frames: one `vkCmdDrawIndexed`
(SpriteBatch, 20 vertices / 30 indices, 1 batch) + one `vkCmdDraw` (BasicEffect,
6 vertices / 2 triangles). `clears=301` (300 `Clear` + 1 initial). 300 present
buffer-queue dequeues/submits. Error lines (`unknown ioctl`, `NotImplemented`,
`UNHANDLED`, `[ERROR]`, `Fatal :`, case-sensitive): **0**.

An earlier heavy-diagnostic run (`NEXIUM_DIAG=1`, output not kept in the repo)
showed the stock pipeline state accepted by `vk_dispatch`: `[cbuf] draw0
vs_mask=0x2 fs_mask=0x80000 resolved=0x1efdf70000/2048`, `[vtx-dbg] ... stride=24
vlen=576 vcount=20 icount=30 itype=UINT16 attrs=[loc0:b0:R32G32B32_SFLOAT:off0,
loc1:b0:R8G8B8A8_UNORM:off12,loc2:b0:R32G32_SFLOAT:off16]`, `[bind-trace]
fs_hash=5088aef1f0a09504 ... format="A8B8G8R8"` on the 64×64 texture — i.e.
`MGG_Shader_Create` → `vkCreateShaderModule` → `vkCreateGraphicsPipelines`
(NAK compile) → `vkCmdDrawIndexed`/`vkCmdDraw` all executed through NVK 26.2.3.

### 5.3 Pixel evidence — `NEXIUM_SNAPSHOT_DIR` BMPs

`NEXIUM_SNAPSHOT_EVERY_MS=250` produced 27 1280×720 24-bit BMPs from NeXium's
presentation worker (`[snapshot] saved ...`). Programmatic inspection
(`inspect_bmp2.ps1`, C# `Add-Type` BMP reader) of all 27:

```text
snapshots=27 withVisibleQuad=27
snap-1797727035179.bmp: 1280x720 bg=100,149,237 TLspread=100,149,237|100,149,237|100,149,237|100,149,237 BR=100,149,237|100,149,237 IND=100,149,237|100,149,237|100,149,237|100,149,237 QUAD=215,6,33|28,249,5|24,6,225|219,249,5|mid=2,128,127 moving[none]
```

* `bg=100,149,237` — CornflowerBlue clear (as rung 1).
* `QUAD` samples inside the BasicEffect quad at (430,40), (850,40), (430,100),
  (850,100) and the centre (640,70): red-dominant, lime-dominant, blue-dominant,
  yellow-dominant corners and a grey/cyan midpoint `(2,128,127)` — the stock
  **BasicEffect** vertex-colour gradient rendered through a second
  `vkCreateGraphicsPipelines` pipeline and visible in NeXium's presentation.
* `TLspread`, `BR`, `IND`, `moving` all read CornflowerBlue background: the
  SpriteBatch textured quads do **not** show in NeXium. Root cause (§5.4):
  NeXium skips NVK's compute-based buffer→image copy for the 64×64 texture
  (`[texdecode] #0 A8B8G8R8 64x64 maxR=0 maxG=0 maxB=0 alpha=0..0`,
  `TEXDUMP va=0x1ef43b0000 64x64 ... raw16=[00, 00, ...]`), so the fragment
  shader samples transparent black and `BlendState.AlphaBlend` leaves the
  background unchanged. `[vtx-dbg]` confirms the SpriteBatch draw has the
  correct 20 vertices/30 indices and the BasicEffect draw is visible, so the
  draw path works; only the texture content is missing in NeXium's view.

### 5.4 Why the sprites are invisible in NeXium (and why hardware should show them)

* The app's in-guest readback immediately after `Texture2D.SetData` logs
  `SPRITE: texture readback TL=255,0,0,255 TR=0,255,0,255 BL=0,0,255,255
  BR=255,255,0,255 (ok)`: `MGG_Texture_SetData` → `vkCmdCopyBufferToImage` →
  `MGG_Texture_GetData` (`vkCmdCopyImageToBuffer`) returns the exact expected
  pixels, so the texture upload is accepted and stored by NVK/NeXium.
* At the same moment NeXium logs a new
  `[compute-unsupported] program=0xed80 invocations=4096` (4096 = 64×64; the
  rung-1 clear-only app only logged the three startup programs
  `0xf580/0xf300/0xf080`). It is a Maxwell compute shader that NeXium's
  `kepler_compute` frontend cannot recompile (`compute-recompiler-skip #11
  ... Maxwell compute frontend left 2 instruction(s) unimplemented:
  IMUL_cbuf...`) — NVK's meta copy for buffer→image uses a compute shader on
  this path. NeXium skips the dispatch; its host-side texture upload
  (`read_guest` of the image VA) therefore sees all zeros and caches that,
  while the guest's own image→buffer copy goes through a working path.
* `NEXIUM_ASYNC_GPU=0 NEXIUM_ASYNC_RENDER=0 NEXIUM_GPU_PIPELINE=0` (synchronous
  GPU config) and calling the in-guest `GetData` before the first draw did not
  change this (runs `run4`/`run3`), so it is not a timing race in the app.
* An exploratory `RenderTarget2D` 320×180 probe (draw + `GetData`) returned all
  zeros, including the clear colour, under NeXium; it was removed from the app
  (not part of rung 2) and remains an open item to re-check on hardware.

The app therefore keeps the stock SpriteBatch/SpriteEffect path unchanged (it
is standard desktop MonoGame Vulkan usage), adds BasicEffect so NeXium has a
texture-independent visible draw to verify pixels, and leaves visual
confirmation of the textured sprites to the hardware run (§7).

### 5.5 Input and audio in NeXium

* **Input**: 5 injected `NEXIUM_HID_INJECT` phases were observed by NeXium
  (`[hid-inject] status=active ...` ×5, `[hid-publish]` sample counts) and all
  produced MonoGame-visible transitions: `pressed=A` (frame 7) / `released=A`
  (33), `pressed=B` (41) / `released=B` (65), `pressed=X,Y` (77) / `released=X,Y`
  (102), `leftStick=(-1.00, 1.00)` (166) / `(0.00, 0.00)` (196),
  `Keyboard pressed=Enter` (205) / `released=Enter` (234);
  summary: `10 input events observed (gamepad_connected=true)`.
* **Audio**: `__wrap_SDL_OpenAudioDevice` logged `SDL_OpenAudioDevice 48000 Hz,
  2 ch, 1024 frames (requested 480) -> device 2`; `__wrap_SDL_SetThreadPriority`
  logged `thread mixer -> core 2 priority 0x2A (rc=0x0/0x0)` (wraps confirmed
  in ELF); `SoundEffect.Initialize()` + `CreateInstance().Play()` succeeded:
  `AUDIO: FAudio initialized (SoundEffect); playing 440 Hz mono 48000 Hz PCM
  0.60 s (600 ms), state=Playing`, and `AUDIO: frame 30 voice state=Playing`
  (the SDL audio thread keeps consuming periods via the bounded-wait patch;
  no hang at exit). Whether the tone is *audible* can only be checked on
  hardware (§7).

---

## 6. Patches and why

1. **`patches/monogame-switch.patch` (extended)** — Switch GameController
   mapping in `MGP_Platform_Create` before `SDL_Init(SDL_INIT_GAMECONTROLLER)`
   (details §2.1). Using `SDL_JoystickGetDeviceGUID(0)` after
   `SDL_Init(SDL_INIT_JOYSTICK)` avoids depending on the non-public
   `SDL_CreateJoystickGUIDForName` symbol and returns the same name-derived
   GUID the Switch driver uses (`000038f853776974636820436f6e7400`).
2. **`patches/sdl2-audio.patch` (new)** — devkitPro SDL2's `SWITCHAUDIO_PlayDevice`
   spins `audrvUpdate`/`audrenWaitFrame` until a wave buffer becomes Playing
   (never, under NeXium's audren stub; possibly wedged on Horizon audio
   glitches) and dereferenced `buffer[-1]` when neither buffer was Free/Done
   nor Playing. `SWITCHAUDIO_WaitWaveBufState` caps the wait at 64 frames and
   sleeps one device period (21 ms with the 1024-frame wrapper) as a fallback;
   the second loop is guarded. Keeps the audio thread alive and joinable
   (`SDL_CloseAudioDevice`) instead of spinning or crashing.
3. **`smoke/nx_audio_wrap.c` + link wraps** — minimal original implementation of
   the SDL audio workaround described in `monogame-vulkan.md`/`switch-assets-input.md`
   (same technique as terrabuilder's `nx_audio.c`; see the file header):
   1024-frame period instead of FAudio's 10 ms
   (480 frames at 48 kHz) so the driver's double buffer is ~42 ms instead of
   ~20 ms (10 ms asked by FAudio leaves ~5 ms per mix), and SDL mixer / FAudio
   FACT threads moved to core 2 at priorities `0x2A`/`0x2B` (Horizon does not
   time-slice equal-priority threads on one core; default is core 0/`0x2C`).
   Overridable with `NX_AUDIO_SAMPLES` (256..8192) and `NX_AUDIO_CORE` (0..2).
   The `audout`/`null` output backends and `--wrap=audrenWaitFrame` from
   terrabuilder were not ported (not needed for a short tone; documented in §8).

---

## 7. Hardware test (pending user launch)

The NRO is already on the SD card:

```text
/switch/StardewMAPI-nx/mg-smoke2.nro   77,719,860 bytes   (copied with tools/mtp-tool)
```

`tools/mtp-tool ls switch/StardewMAPI-nx` lists only `mg-smoke2.nro`.

1. Launch from hbmenu in **full-memory / title-takeover mode** (hold **R** while
   starting a title, or UltraNX's full-memory homebrew entry) — NVK needs more
   memory than the album applet profile; the app sets
   `__nx_applet_type = AppletType_Application; __nx_heap_size = 0`.
2. **Expected visible behaviour** (≈ 5 s, 1280×720, 60 Hz FIFO):
   * CornflowerBlue background.
   * Four static 128×128 sprites in the screen corners (24 px margin), each
     showing the 64×64 texture's four quadrants: **red** top-left, **green**
     top-right, **blue** bottom-left, **yellow** bottom-right.
   * A 96×96 moving sprite (same four-quadrant pattern) at centre initially;
     the left stick moves it (8 px/frame), clamped to the screen.
   * A 440×80 px gradient quad at top centre (420,30)–(860,110): **red** /
     **green** top edge, **blue** / **yellow** bottom edge (BasicEffect).
   * While a face button is held, the moving sprite is tinted and a 64×64 solid
     indicator square lights at bottom centre: MonoGame `A` (Switch A) → red,
     `B` (Switch B) → green, `X` (Switch X) → blue, `Y` (Switch Y) → yellow.
     (Mapping: Switch A→`Buttons.A`, B→`B`, X→`Y`, Y→`X`.)
   * Pressing **PLUS** (`Buttons.Start`) after the first 30 frames exits early
     (`INPUT: frame N Start (Switch PLUS) held -> early exit`); otherwise the
     app exits after 300 frames.
3. **Expected audio**: one short ~0.6 s **440 Hz beep** (mono, ≈ −6 dBFS,
   10 ms fades) at start-up. Log should show
   `mg-audio: SDL_OpenAudioDevice 48000 Hz, 2 ch, 1024 frames (requested 480) -> device N`,
   `mg-audio: thread mixer -> core 2 priority 0x2A (rc=0x0/0x0)`,
   `AUDIO: FAudio initialized (SoundEffect); playing 440 Hz ... state=Playing`
   and `AUDIO: frame 30 voice state=Playing` (or `AUDIO: unavailable: ...` if
   the audio device cannot be opened — the app still completes).
4. **Expected log**: `sdmc:/switch/StardewMAPI-nx/mg-smoke2.log` (appended;
   also `svcOutputDebugString`, flushed per managed line). Ends with
   `mg-smoke2: PASSED managed Main end rc=0`; `INPUT:` lines show any button /
   stick / key transitions you made, or
   `INPUT: summary: no gamepad or keyboard input events observed (gamepad_connected=true/false)`
   if none; `SPRITE: texture readback ... (ok)`; `SPRITE: first frame drawn ...`.
   The app should return to hbmenu cleanly (applet-exit path, no error dialog).
5. **Report if it fails**: the screen (photo/capture) and the full
   `sdmc:/switch/StardewMAPI-nx/mg-smoke2.log` pulled over MTP. For audio-only
   failure try `NX_AUDIO_SAMPLES=512`/`2048` (env is read inside the launcher
   process; not settable from hbmenu without a custom launcher, so note it in
   the report) — and see §8.

---

## 8. Known limitations and next steps

* **Hardware run pending**: everything in §5 is NeXium 0.1.0. In particular
  the textured SpriteBatch sprites (invisible under NeXium due to the skipped
  NVK compute meta-copy texture upload), actual audible output of the FAudio
  tone through SDL's audren driver, real controller mapping/rumble, and the
  scanout of the two-pipeline frame are only verified on hardware by this run.
* **NeXium texture upload limitation**: NeXium 0.1.0's `kepler_compute` skips
  NVK's 4096-invocation buffer→image copy (`compute-unsupported program=0xed80`,
  `IMUL_cbuf` unimplemented), so guest textures appear zero to NeXium's
  host-side texture reader while the guest's own readback sees the real data.
  `NEXIUM_ASYNC_GPU=0`/`NEXIUM_ASYNC_RENDER=0`/`NEXIUM_GPU_PIPELINE=0` did not
  work around it. If NeXium later implements the compute path, the existing
  sprite pixel checks (`TLspread`/`BR`/`IND`/`moving` in `inspect_bmp2.ps1`)
  become testable.
* **SDL first-axis-change quirk**: `SDL_PrivateJoystickAxis` consumes the first
  value change per axis as calibration; the harness primes each stick axis.
* **Audio on hardware**: the 1024-frame period + core-2 thread placement are
  the documented terrabuilder fixes and were exercised in NeXium (wraps
  called, mixer thread moved, FAudio voice Playing), but audible quality and
  possible underruns on Horizon are unverified. Not ported: terrabuilder's
  `NX_AUDIO_OUTPUT=audout|null` backends, `--wrap=audrenWaitFrame` frame-count
  reduction, and `SDL_PauseAudioDevice`/`SDL_CloseAudioDevice` wraps; FAudio is
  still the MonoGame-pinned commit `8a87fdc` on the SDL2 backend. If hardware
  audio is choppy/silent, port the remaining wraps from
  `native/shared/nx_audio.c` (terrabuilder) into `smoke/nx_audio_wrap.c` and
  add the matching `-Wl,--wrap=` flags.
* **RenderTarget2D `GetData`** returned zeros (even the clear colour) in the
  exploratory NeXium probe; removed from the app. Needs a hardware/desktop
  re-check before relying on render-target readback (Stardew uses
  RenderTarget2D for lighting/overlays).
* **BasicEffect** is exercised only via `VertexColorEnabled` (2 triangles, no
  lighting, no texture); `AlphaTestEffect`, `DualTextureEffect`,
  `EnvironmentMapEffect`, `SkinnedEffect` are embedded by mgfxc/build.sh but
  not yet drawn. Custom Stardew/mod XNB `.fx` effects compiled for OpenGL still
  need `mgfxc /Profile:Vulkan` recompiles (unchanged from rung 1).
* **Input**: trigger buttons ZL/ZR map to SDL buttons that `MGP_sdl.cpp`'s
  `FromSDLButton` maps to `MGControllerInput::INVALID` (so MonoGame never sees
  ZL/ZR as `LeftTrigger`/`RightTrigger`); rumble caps report false (Switch
  driver `GetCapabilities` returns 0). Rumble bridge / trigger mapping are
  later work (`switch-assets-input.md` §5.6/§6).
* **Build**: `dotnet-mgfxc` is still restored from NuGet (not hash-pinned);
  ELF/NRO bytes are not bit-reproducible across clean builds (timestamps).
  `build.sh`'s smoke build still uses the Debug mono-nx BCL/runtime (rung-1
  note).
* **Next rungs**: real Stardew DesktopVK integration (`src/native/*`), XNB
  custom-effect audit, docked/undocked swapchain resize, `VkPipelineCache`
  persistence (NAK compile is the ~2 s first-frame cost observed in NeXium),
  audio backend hardening, rumble.

---

## 9. Evidence trail

| Item | Path |
|---|---|
| Sources | `native/mgruntime/{build.sh,README.md}`, `patches/{monogame-switch,sdl2-vulkan,sdl2-audio}.patch`, `smoke/{main.c,nx_audio_wrap.c,aot_config.ini,global.json,build_smoke.sh,App/App.csproj,App/Program.cs,shared/}` |
| Build cache / outputs (git-ignored) | `native/mgruntime/.cache/`, `native/mgruntime/build/smoke/*`, `native/mgruntime/out/{mg-smoke2.nro,libmgruntime.a,libSDL2.a,libFAudio.a,include/}` |
| Final build log | `C:\Users\DreadLord\AppData\Local\Temp\opencode\mgruntime-rung2\build-final.log` |
| Final NeXium run | `...\mgruntime-rung2\final\` (`nexium.log`, `mg-smoke2.log`, `snapshots\snap-*.bmp` × 27) |
| NeXium harness / inspectors | `...\mgruntime-rung2\{run_nexium.ps1,run_nexium_debug.ps1,inspect_bmp2.ps1,container_checks.sh}` |
| Earlier runs | `...\mgruntime-rung2\{run1..run6,dbg1,dbg2}\` (run1: no input because SD log buffered; run2/run3: GetData + RT probe; run4: SyncGpu; run5/run6: BasicEffect + primed sticks) |
| SD card | `/switch/StardewMAPI-nx/mg-smoke2.nro` (77,719,860 B) — only file in that folder |
| `%APPDATA%\NeXium` | `NRO\` empty, `logs\` back to the pre-existing `nexium-20261219-180014.log`; temporary `present-*.bmp`/`snap-*.bmp` and `%TEMP%\target_*.txt` from debug runs removed |

---

## 10. Hardware run 1 + fix (2026-12-20)

### 10.1 Hardware run 1 results (user, Switch V2 Mariko, HOS 23.6.0, UltraNX 3.1 R4, hbmenu title takeover)

`sdmc:/switch/StardewMAPI-nx/mg-smoke2.log` contained three appended runs of the
pre-fix NRO (SHA-256 `b6c00763…d29274`):

* **Input works**: run 1 logged
  `GamePad[0] connected name='Switch Controller' ... A/B/X/Y/Start/Back/LeftStick=True`,
  then 10 input events (left-stick changes at frames 122, 162, 163, 166,
  194–196, 233, 257, 287) → `INPUT: summary: 10 input events observed
  (gamepad_connected=true)`. Runs 2/3: no input touched.
* **Audio initializes**: `SDL_OpenAudioDevice 48000 Hz, 2 ch, 1024 frames
  (requested 480) -> device 2`, `thread mixer -> core 2 priority 0x2A`,
  `AUDIO: FAudio initialized (SoundEffect); playing 440 Hz ... state=Playing`,
  `AUDIO: frame 30 voice state=Playing`. Audibility of the beep not yet
  confirmed by the user.
* **Exit works**: `300 frames drawn, calling Exit()`, `PASSED managed Main end
  rc=0`, `managed Main returned`, `Terminating application`; no error lines;
  `SPRITE: texture readback ... (ok)`.
* **BUG — rendering corrupted and flickers**: the four corner sprites, the
  moving centre sprite and the BasicEffect gradient quad render **torn/skewed
  and flicker/disappear**. User screenshots: the gradient quad is sometimes a
  correct rectangle but mostly a long thin skewed triangle blade across the
  top; the four-quadrant corner sprites are sometimes correct squares but often
  split diagonally into torn triangles (e.g. a red/green triangle + blue); some
  frames show sprites missing entirely. In NeXium all 27/27 BMP snapshots were
  correct (its CPU-emulated GPU is effectively synchronous), so this is a
  hardware-only timing/coherency race.

### 10.2 Root cause (`native/monogame/vulkan/MGG_Vulkan.cpp`, MonoGame v3.8.6.1)

Two independent bugs in the DesktopVK backend, both in the per-frame dynamic
buffer path:

**(1) Missing cache flush for mapped dynamic buffers (primary cause).**
`MGVK_BufferCreate()` (`MGG_Vulkan.cpp:1215-1228`) allocates vertex, index and
uniform buffers with `allocInfo.usage = VMA_MEMORY_USAGE_CPU_TO_GPU` (caller
`MGVK_Buffer_Create()` ~line 4977) and keeps them permanently mapped with
`vmaMapMemory()` (~line 4988). In the bundled VMA 3.1
(`external/vma/include/vk_mem_alloc.h`), `FindMemoryPreferences()` for
`VMA_MEMORY_USAGE_CPU_TO_GPU` requires only `HOST_VISIBLE` and prefers
`DEVICE_LOCAL`; `FindMemoryTypeIndex()` then returns the first zero-cost memory
type. NVK's memory types on Tegra (Mesa `nvk_physical_device.c`, `NV_DEVICE_TYPE_SOC`
branch) are: type 0 = `DEVICE_LOCAL | HOST_VISIBLE | HOST_CACHED` (**not**
`HOST_COHERENT`), type 1 = `DEVICE_LOCAL | HOST_VISIBLE | HOST_COHERENT`.
VMA therefore picks the **cached, non-coherent** type 0, and VMA explicitly
documents for `vmaMapMemory`/`vmaUnmapMemory`: "This function doesn't
automatically flush or invalidate caches. If the allocation is made from a
memory type that is not `HOST_COHERENT`, you also need to use
vmaFlushAllocation()". Both `MGVK_BufferCopyAndFlush()` overloads
(`MGG_Vulkan.cpp:5002-5038`) only did `memcpy(buffer->mapped + destOffset, ...)`
and `buffer->dirty = false` — **no `vmaFlushAllocation`/`vkFlushMappedMemoryRanges`
existed anywhere in the runtime** (only `vmaInvalidateAllocation` for
`MGG_GraphicsDevice_GetBackBufferData`, line 4377). Every per-frame CPU write —
dynamic vertex/index data via `MGG_Buffer_SetData()` (~line 5144) and uniform
data copied into `frame.uniforms` in `MGVK_UpdateDescriptors()` (line 3611) —
stayed dirty in the ARM CPU caches, so the GPU read stale or partially updated
vertex positions/indices and `MatrixTransform` matrices: torn/skewed triangles,
long thin blades from a stale projection matrix, missing sprites, and flicker
as cache lines were evicted. "Sometimes correct" frames occurred when the
written cache lines happened to be cleaned naturally. NeXium was unaffected
because its emulated GPU reads the same host memory synchronously/coherently.
Texture staging (`MGG_Texture_SetData`, ~line 5523) uses
`VMA_MEMORY_USAGE_CPU_ONLY`, which requires `HOST_VISIBLE | HOST_COHERENT`
(type 1) — which is why texture upload/readback worked on hardware.

**(2) Discarded dynamic buffers reused while still in flight (secondary race).**
MonoGame Native uploads user/SpriteBatch geometry through
`DynamicVertexBuffer`/`DynamicIndexBuffer`
(`MonoGame.Framework/Platform/Native/GraphicsDevice.Native.cs`
`SetUserVertexBuffer()`/`SetUserIndexBuffer()`; `SpriteBatch` →
`DrawUserIndexedPrimitives`), using `SetDataOptions.Discard` whenever the
ring buffer fills (smoke app: SpriteBatch vertex buffer every 100 frames
(2000 vertices / 20 per frame), index buffer every 200 frames; BasicEffect
6 vertices/frame fills at frame ~334; real games discard every frame).
`MGG_Buffer_SetData()` (~lines 5086-5144) with `discard=true` calls
`MGVK_BufferDiscard()` (~lines 4889-4940), which pushes the old buffer onto
`device->discarded` and takes the best-fit buffer from `device->free` with no
frame-age check. `MGG_GraphicsDevice_Present()` (~lines 2716-2719) moves
`pending → free` and `discarded → pending` every Present, so a buffer discarded
during frame F lands in `free` at Present(F+1) and can be reused during frame
F+2. But `device->frameIndex = device->frame % device->swapchainCount` with 3
swapchain slots (~lines 2713-2715) and `MGVK_PrepareFrame()` →
`MGVK_TryAcquireSwap()` (~lines 2250-2275) only waits on the `completedFence`
of the slot being started: starting frame F+2 waits for frame F-1, so frames F
and F+1 may still be in flight while the CPU overwrites a buffer frame F is
still reading. Only vertex buffers were stamped with a frame (in
`MGVK_UpdatePipeline()`, ~line 3932, and only when the binding changed); index
buffers were never stamped.

### 10.3 Fix — `patches/monogame-buffer-sync.patch`

New patch applied after `patches/monogame-switch.patch` (5 hunks, 137 lines,
`MGG_Vulkan.cpp` only; `build.sh` now hashes both MonoGame patches into the
stage stamp and applies both):

1. `MGVK_BufferCopyAndFlush(..., destOffset, data, dataBytes)`: after `memcpy`,
   call `vmaFlushAllocation(device->allocator, buffer->allocation, destOffset, dataBytes)`
   (VMA rounds offset/size to `nonCoherentAtomSize` and ignores the call for
   `HOST_COHERENT` allocations).
2. `MGVK_BufferCopyAndFlush(..., dataCount, dataBytes, dataStride)`: after the
   copies, `vmaFlushAllocation(..., destOffset, (dataCount - 1) * dataStride + dataBytes)`.
3. `MGG_Texture_SetData()`: explicit `vmaFlushAllocation(..., 0, dataBytes)`
   before `vmaUnmapMemory()` (no-op for the coherent CPU_ONLY staging buffer;
   kept for completeness).
4. New `MGVK_TouchDrawBuffers()` helper (before `MGVK_GetIndexCount`) stamps all
   bound `device->vertexBuffers[0..7]` and `device->indexBuffer` with
   `device->frame`; called after `MGVK_UpdatePipeline()` in
   `MGG_GraphicsDevice_Draw`, `MGG_GraphicsDevice_DrawIndexed` and
   `MGG_GraphicsDevice_DrawIndexedInstanced`.
5. `MGVK_BufferDiscard()`: the free-list search only accepts buffers with
   `(device->frame - currBuf->frame) >= device->freeFrames` (the same 4-frame
   age already used by `MGVK_DestroyFrameResources`), so a discarded buffer is
   not reused until the frame that last used it has completed. This also gives
   index buffers a correct `frame` stamp for delayed destruction.

`smoke/nx_audio_wrap.c` was not touched (its coordinator-updated header is
preserved).

Link verification (final ELF): GCC inlined `vmaFlushAllocation` at the call
sites into direct calls to `VmaAllocator_T::FlushOrInvalidateAllocation` from
`MGG_Buffer_SetData`, `MGG_Texture_SetData` and `MGVK_UpdateDescriptors`;
`vkFlushMappedMemoryRanges` is linked (`0xddbd30`) and invoked via VMA's
function table; `undefined symbols: 0`.

### 10.4 Build / artifacts (fixed)

`bash native/mgruntime/build.sh` → exit 0 (restaged MonoGame, applied both
patches; SDL2/FAudio unchanged):

| Item | Value |
|---|---|
| `out/mg-smoke2.nro` | **77,723,956 B**, SHA-256 `329c811cc013a331cc60f71d58973e8e607958c34ecf1a5671c2e331859b74c6` |
| `build/smoke/mg-smoke2.elf` | 122,200,856 B, SHA-256 `ee300b92903a215e37a28dac9c85b78a5009f3393c0ab3923ede7f39b5b573ef`; text 42,531,438 / data 740,008 / bss 656,600 |
| `out/libmgruntime.a` | 10,348,718 B, SHA-256 `da307a49c3e83ff84b27c913524b83d4119c41701cac78139d9212ce5d1b19d4` |
| `out/libSDL2.a` / `out/libFAudio.a` | unchanged (`b2e6f37e…271a2` / `5ce9607c…4e88b`) |
| Undefined symbols in ELF | **0** |
| App build | 0 warnings, 0 errors; ILLink 4 benign warnings; launcher/wrap compile clean; no new warnings from the patch lines (MGG_Vulkan.cpp keeps its 46 pre-existing upstream warnings) |

### 10.5 NeXium regression (fixed NRO, run `final2`)

`...\mgruntime-rung2\final2\` (`nexium.log`, `mg-smoke2.log`,
`snapshots\snap-*.bmp` × 27): **PASS**, identical behaviour to §5 —
`PASSED managed Main end rc=0`; 300 frames; `mw3d draws=600`, `clears=301`,
`gpfifo_submits=318`, `fb deq=301 q=300 submit=300 drain=300`; both effects
`shader translated ... all ops covered`; texture readback `(ok)`; FAudio
`state=Playing` at start and frame 30; 10 input events; 27/27 snapshots show
the BasicEffect quad (`QUAD=215,6,33|28,249,5|24,6,225|219,249,5|mid=2,128,127`);
0 error lines. (NeXium never reproduced the hardware bug, but the fix is
regression-free.)

### 10.6 SD card deployment (fixed NRO)

Via `tools/mtp-tool`: deleted `switch/StardewMAPI-nx/mg-smoke2.nro` and
`switch/StardewMAPI-nx/mg-smoke2.log` (fresh log for the next run), copied
`native/mgruntime/out/mg-smoke2.nro` to `switch/StardewMAPI-nx/mg-smoke2.nro`.
`mtp-tool ls switch/StardewMAPI-nx` → only `mg-smoke2.nro`; size read over MTP
(Shell COM) = **77,723,956 bytes**, matching the local NRO.

### 10.7 Hardware retest checklist

Launch `/switch/StardewMAPI-nx/mg-smoke2.nro` from hbmenu in full-memory /
title-takeover mode (hold **R**); expected for ~5 s:

* Four steady 128×128 corner sprites with red/green/blue/yellow quadrants — no
  diagonal splitting, tearing or skew, present on every frame.
* A steady moving 96×96 quadrant sprite at centre (left stick moves it;
  Switch A/B/X/Y tint it and light the solid red/green/blue/yellow indicator
  squares at bottom centre) — no missing frames.
* The 440×80 gradient quad at top centre (420,30)–(860,110), red/green top edge
  → blue/yellow bottom edge, as a correct rectangle (not a thin skewed blade).
* No flicker or disappearing sprites across the whole run.
* One short (~0.6 s) 440 Hz beep at start-up — **please confirm audibility**
  (the log already shows FAudio + 1024-frame device + mixer on core 2 playing).
* PLUS exits early after frame 30; otherwise auto-exit after 300 frames with a
  clean return to hbmenu.
* Log `sdmc:/switch/StardewMAPI-nx/mg-smoke2.log` (new file, no old runs):
  texture readback `(ok)`, `GamePad[0] connected ...`, input events, audio
  lines, `PASSED managed Main end rc=0`, no error lines.

If any tearing remains, capture a photo/screenshot and the log. Remaining
suspects would then be swapchain presentation timing (`MGVK_Present` /
`imageAcquiredSemaphore` / `completedFence`) or pipeline/descriptor caching
rather than buffer upload; the buffer writes themselves are now flushed and
frame-aged.

### 10.8 Hardware retest — PASS (2026-12-20)

The user launched the fixed `mg-smoke2.nro` (77,723,956 B, SHA-256
`329c811c…74c6`) from hbmenu in title-takeover mode on Switch V2 (Mariko,
HOS 23.6.0, UltraNX 3.1 R4):

* four steady corner quadrant sprites (red/green/blue/yellow), the gradient quad
  as a correct rectangle at top centre, and the movable centre sprite — no
  tearing, skew, flicker or missing frames ("4 квадрата по бокам, вытянутый
  прямоугольник сверху, квадрат посередине, который можно двигать");
* the short 440 Hz FAudio beep was audible;
* gamepad: A/B/X/Y, triggers (LT/RT), shoulder buttons (LB/RB), D-pad,
  left/right sticks and stick clicks all reported —
  `sdmc:/switch/StardewMAPI-nx/mg-smoke2.log` (10,341 B, two runs appended):
  **50 input events observed**, e.g. `pressed=A (buttons=A,B,X,Y)`,
  `pressed=RightTrigger`, `pressed=LeftShoulder`, `pressed=DPadDown`,
  `leftStick=(0.64, -0.39)`, `pressed=LeftStick`, ending
  `mg-smoke2: PASSED managed Main end rc=0`;
* clean auto-exit after 300 frames back to the console menu.

The SD payload (`mg-smoke2.nro`, `mg-smoke2.log`) was deleted with
`tools/mtp-tool` after the test; `/switch/StardewMAPI-nx/` is empty.

**Rung 2 is verified on hardware.** Remaining ladder notes: `TMPDIR`/stdout
rarely needed, audio wraps are the minimal subset (no audrenWaitFrame/audout),
ZL/ZR not exposed as MonoGame triggers, custom XNB effects still need Vulkan
recompiles for Stardew.
