# Docked/handheld display scaling, dock transitions and Display C v3 polish

Status (2026-12-22): **patches + libs + compat DLL built in scratch, host policy check and
NeXium docked/handheld smoke runs PASS; runtime dock/undock and the full game matrix on hardware
still pending.** Branch `work/docked-display` (based on `main` @ `14f5e9e`; `main` later moved to
`2fb2987` with GUI/CLI/README-only changes, no overlap with the files touched here).

Touches: `native/mgruntime/patches/monogame-switch.patch` (and its vendored copy in
`native/monogame-compat/patches/mgruntime/monogame-switch.patch`),
`native/monogame-compat/patches/monogame-stardew-compat.patch`,
`tests/native/switch_display_policy_check.sh`, this document.

No full game NRO / AOT / NSP build was run for this branch (per scope); the coordinator relinks the
unified NRO from the rebuilt libs + compat DLL (section 7).

---

## 1. What was still open after Display C v2 (`577949c`)

Design C v2 made the game logical size 1920x1080 in every window mode and added a physical switchchain
output controlled by `MGG_GraphicsDevice_SetOutputResolution` (1280x720 default, 1920x1080 when
Stardew requests Full HD). What it did **not** handle:

1. **No dock/undock awareness.** Output was chosen only from the resolution the game requested
   (1280x720 default, 1920x1080 Full HD). Docked on a 1080p TV with the default request the game
   presented a 1280x720 NWindow, so the VI layer (`ViScalingMode_FitToLayer`) upscaled 720p to 1080p
   (softer TV image) and never switched to native 1080p on its own. Dock/undock at runtime did not
   change the output at all.
2. **Docked auto-Full-HD would have been made sticky by `Window.ClientBounds`.** In v2
   `ClientBounds` returned the *effective* output in fullscreen so Stardew's borderless
   `toggleFullscreen()` copies it into `PreferredBackBufferWidth/Height`. If docked auto-promotes
   1280x720 -> 1920x1080, that copy would turn the temporary docked output into an explicit
   "Full HD" request (1920x1080) that survives undocking (handheld would stay 1080p).
3. **No operation-mode plumbing.** mgruntime exposed no dock state to managed code; the SDL Switch
   video driver has no resize event for dock/undock (`sdl2-vulkan.patch` correctly removed the old
   `SWITCH_PumpEvents` `SDL_SetWindowSize` hack in v1); libnx only updates its cached
   `appletGetOperationMode()` value inside `appletMainLoop()` (called from `SWITCH_PumpEvents`).
4. **Latent use-after-free on the `VK_ERROR_OUT_OF_DATE_KHR` recreate path.** `MGVK_CleanupSwapChain`
   freed the swapchain textures but left `device->targets.targets[]` pointing at them. The
   `MGVK_RecreateSwapChain(device)` wrapper calls `SetRenderTargets(nullptr)` while
   `frame.image_index == -1`, which returns early, so the next managed `BeginFrame()` ->
   `MGG_GraphicsDevice_SetViewport()` read `device->targets.targets[0]->isSwapchain` on freed memory
   before `PlatformApplyDefaultRenderTarget()` ran. A dock/undock transition is exactly when
   `OUT_OF_DATE` can fire.
5. **Diagnostics gaps.** No compat-side `mg-display:` lines (mode, requested vs effective output,
   ignored SDL resize events), no `mg-display:` line on the `OUT_OF_DATE` recreate, no viewport log
   when scaling returns to 1.0 after going back to a 1080p output.

---

## 2. How dock/undock and VI scaling work on Switch (analysis)

* **libnx operation mode.** `appletGetOperationMode()` (libnx 4.12.0 in
  `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`) is a simple load of the BSS byte
  `g_appletOperationMode` (verified by disassembling `applet.o`); `appletProcessMessage()` refreshes
  it via IPC cmd 5, and `appletMainLoop()` (called once per SDL pump in `SWITCH_PumpEvents`) drives
  `appletProcessMessage()`. Values: `AppletOperationMode_Handheld = 0`, `AppletOperationMode_Console = 1`.
  `init.o` calls `appletInitialize()` during libnx startup, so the value is valid before
  `GraphicsDevice` creation.
* **SDL Switch driver.** Virtual display is fixed at 1920x1080 in both modes
  (`SWITCH_VideoInit`); dock/undock produces no SDL window event. `SDL_PollEvent()` pumps SDL
  (`SWITCH_PumpEvents` -> `appletMainLoop()`), so polling `MGP_Platform_GetOperationMode()` after the
  event loop drains sees a dock/undock on the same or next frame.
* **WSI / VI layer.** `nwindowSetDimensions` is called by the turbo NVK WSI inside
  `vkCreateSwapchainKHR` with the physical extent; the libnx default layer uses
  `ViScalingMode_FitToLayer`, so:
  * handheld + 1280x720 output: NWindow 1280x720 -> 720p panel 1:1 (no VI scaling);
  * docked + 1920x1080 output: NWindow 1920x1080 -> 1080p TV 1:1;
  * handheld + explicit Full HD 1920x1080: NWindow 1920x1080 -> VI downscales to the 720p panel;
  * docked + 1280x720 (only possible if forced, not the v3 policy): VI upscales to 1080p.
* **Stardew 1.6.15 managed flow** (decompiled `Game1.cs`, `Options.cs`, `TitleMenu.cs`,
  `GameRunner.cs`):
  * `GameRunner` ctor sets `PreferredBackBufferWidth/Height = 1280/720`;
    `TitleMenu.applyPreferences()` copies `fullscreenResolutionX/Y` into
    `options.preferredResolutionX/Y` only when `windowMode == 2`;
    `GameRunner.LoadContent()` sets 1280x720 again and `ApplyChanges()`.
  * `Options.setToDefaults()` picks `SupportedDisplayModes.Last()`; `DisplayModeCollection` is
    reversed to `[1920x1080, 1280x720]`, so the default request is 1280x720 and the Fullscreen
    resolution dropdown lists `1920 x 1080` then `1280 x 720`.
  * `changeDropDownOption(6)` (resolution dropdown, only enabled in non-borderless Fullscreen) sets
    `PreferredBackBufferWidth/Height` to the parsed `W x H` and saves `fullscreenResolutionX/Y`.
  * Borderless `toggleFullscreen()` sets `IsFullScreen = true`, calls `ApplyChanges()`, then copies
    `Window.ClientBounds.Width/Height` into `PreferredBackBufferWidth/Height` (no immediate
    `ApplyChanges`; the next `ApplyChanges()` picks it up).
  * `toggleNonBorderlessWindowedFullscreen()` starts from `options.preferredResolutionX/Y`
    (`PreferredBackBufferWidth/Height = preferredResolution`), sets `HardwareModeSwitch` and calls
    `ApplyChanges()`.
  * `Window_ClientSizeChanged` uses `PreferredBackBufferWidth/Height` while fullscreen (compat getters
    return logical 1920x1080) and `Window.ClientBounds` while windowed (compat returns logical
    1920x1080), so `localMultiplayerWindow`, `screen`, `uiScreen`, `viewport` stay 1920x1080 in
    every mode and across dock transitions (UI scale/alignment unchanged).
  * `GameRunner.Draw()` clamps the per-instance viewport to `min(localMultiplayerWindow, pp.BackBuffer)`.
  * `GameRunner.SubscribeClientSizeChange()`/`OnWindowSizeChange()` listen to
    `Window.ClientSizeChanged`; on Switch `NativeGameWindow.ClientResize()` is ignored, so only the
    direct `OnWindowSizeChange(null, null)` calls in the toggle paths mark `_windowSizeChanged`.
    The hardware log line `Window.ClientSizeChanged(); Window.ClientBounds=...` is Stardew's verbose
    log from `Window_ClientSizeChanged` and is expected on window mode toggles; its `X:560 Y:300` is
    the initial centered 800x480 SDL window position and is not used by Stardew.

---

## 3. Design v3: mode-aware output policy

`SwitchDisplay` now separates **requested** (what the game asked for: 1280x720 by default,
1920x1080 for Full HD) from **output** (physical swapchain size actually applied):

| Operation mode | Game request | Effective output | Notes |
| --- | --- | --- | --- |
| handheld (0) | 1280x720 (default) | **1280x720** | 1:1 with 720p panel; viewport scale 0.6667 from 1920x1080 logical |
| handheld (0) | 1920x1080 (Full HD selected) | **1920x1080** | user choice preserved; VI downscales to panel |
| docked (1) | 1280x720 (default) | **1920x1080** | automatic Full HD on TV; 1:1, no viewport scaling |
| docked (1) | 1920x1080 | **1920x1080** | unchanged |
| either | other (e.g. 1600x900) | 1280x720 handheld / 1920x1080 docked | only the two console modes exist; `>= 1920x1080` clamps to logical |

Logical size (`Screen`, `uiScreen`, viewport, UI scale, world zoom) is always 1920x1080. The
policy is the pure function `SwitchDisplay.ComputeOutputSize(requestedW, requestedH, logicalW,
logicalH, mode, out outputW, out outputH)`.

**Dock/undock handling.** `NativeGamePlatform.PollEvents()` ends with
`SwitchDisplay.Poll(Game.GraphicsDevice)` (under `#if STARDEWMAPI_NX`). `Poll()` reads
`MGP.Platform_GetOperationMode()`; when the mode changed and the effective output changed, it calls
`MGG.GraphicsDevice_SetOutputResolution(handle, w, h)` and then
`MGG.GraphicsDevice_ResizeSwapchain(handle, pp.DeviceWindowHandle, pp.BackBufferWidth,
pp.BackBufferHeight, pp.BackBufferFormat, pp.DepthStencilFormat, pp.MultiSampleCount,
pp.PresentationInterval.GetSyncInterval())` with the unchanged logical 1920x1080
`PresentationParameters`. This runs between frames (previous frame was presented and
`_currentFrame == -1`), the same state as `ClientResize`/`OnPresentationChanged` after Present: the
native call waits idle, recreates the swapchain at the new physical extent (WSI calls
`nwindowSetDimensions`), calls `MGVK_PrepareFrame` (acquires the first image of the new swapchain)
and re-binds the default render target; the next managed `BeginFrame()` re-applies viewport/scissor
from the new scaling state. If the requested size is already 1920x1080 (Full HD), a dock/undock
does not recreate the swapchain (output stays 1920x1080).

**`Window.ClientBounds`.** In fullscreen it now returns the **requested** size
(`SwitchDisplay.RequestedWidth/Height`, 1280x720 by default or 1920x1080 for Full HD), not the
effective output. Stardew's borderless `toggleFullscreen()` therefore copies back the same request
it had: docked auto-1080p stays an auto request (undocking returns to 720p), an explicit Full HD
choice stays 1920x1080. In windowed mode `ClientBounds` stays the logical 1920x1080.

**Native API addition.** `mgint MGP_Platform_GetOperationMode()` (`api_MGP.h`, `MGP_sdl.cpp`) returns
`(mgint)appletGetOperationMode()` on `__SWITCH__` (1 elsewhere). P/Invoked from
`Platform.Interop.cs` as `MGP.Platform_GetOperationMode()`.

**Native robustness fix.** `MGVK_CleanupSwapChain` now nulls any `device->targets.targets[i]` whose
`isSwapchain` is set before destroying the swapchain textures (the flag is still valid at that
point), so `MGG_GraphicsDevice_SetViewport`'s `MGVK_GetSwapchainOutputScale` sees `nullptr` instead
of a freed texture between the `OUT_OF_DATE` recreate and the next `PlatformApplyDefaultRenderTarget`.
`MGG_GraphicsDevice_SetViewport` logs the output scaling state once when the swapchain backbuffer scale changes (`scale=0.6667` when
handheld 720p output, `scale=1.0000` when back to 1080p / logical output); offscreen render-target viewports
always use 1.0 and alternate with the backbuffer every frame, so they never drive the log (per-frame `fflush` logging stalled the SD write and cost ~8 ms/frame on hardware); initial unscaled viewports (e.g. `mg-smoke2`) do not log. The `OUT_OF_DATE` recreate logs
`mg-display: native swapchain out-of-date logical=... output_req=...`.

**Untouched behavior.** `AllowUserResizing` stays false on Switch, `ClientResize` still ignores SDL
resize events (now logs each distinct size once via `SwitchDisplay.NoteIgnoredSdlResize`), the SDL
Switch driver (`sdl2-vulkan.patch`) is unchanged, `DisplayModeCollection` still lists
`[1920x1080, 1280x720]`, and non-Switch code paths are unchanged (`#if STARDEWMAPI_NX` /
`#if defined(__SWITCH__)`).

---

## 4. Files changed

| File | Change |
| --- | --- |
| `native/mgruntime/patches/monogame-switch.patch` | 23,398 B, sha256 `0c29623c5e656dd3a4138caadfd71a54d152f593cc9d1af3027ca9b17a9074f0`. Adds `MGP_Platform_GetOperationMode` (`api_MGP.h`, `MGP_sdl.cpp`, `<switch.h>`), `MGVK_CleanupSwapChain` dangling-target nulling, `SetViewport` scale transition logging (fields initialised to 1.0f), `OUT_OF_DATE` mg-display log. (Existing v2 Design C content and the joystick mapping / `MGP_Platform_StartRunLoop` / storage changes are kept verbatim.) |
| `native/monogame-compat/patches/mgruntime/monogame-switch.patch` | byte-identical vendored copy (`0c29623c...`). |
| `native/monogame-compat/patches/monogame-stardew-compat.patch` | 79,551 B, sha256 `dde94a82387eaa01df8ab37aca84f9eb7bf4023a7f26cbb3b38b22d98424bcd8`. `SwitchDisplay.cs` rewritten (mode-aware policy, `Poll`, `RequestedWidth/Height`, logging); `GamePlatform.Native.cs` new hunk calling `SwitchDisplay.Poll` at the end of `PollEvents`; `Platform.Interop.cs` new hunk `Platform_GetOperationMode`; `GameWindow.Native.cs` `ClientBounds` fullscreen -> requested size and `ClientResize` logs ignored SDL resizes. Other v2 hunks unchanged (`GraphicsDeviceManager.cs`, `GraphicsDevice.Native.cs`, `Graphics.Interop.cs`, `DisplayModeCollection.cs`, ...). |
| `tests/native/switch_display_policy_check.sh` | new host self-check (no Docker/game files): extracts the real `SwitchDisplay.cs` from the compat patch, compiles it against stubs with `net11.0` and asserts the policy table + dock/undock state machine + swapchain recreate counts. |
| `docs/research/docked-display.md` | this document. |
| `docs/research/hw-defect-ui-scaling.md` | one-line pointer to this document in section 9. |

Scratch patch regeneration: pristine MonoGame 3.8.6.1 under
`%TEMP%\opencode\docked-scratch\mg-base` / `compat-base` (compat `.cs` LF-normalized like
`compat/build.sh`) vs edited `mg-edit` / `compat-edit`; both new patches were applied with GNU
`patch` to pristine trees inside the toolchain image and the results `cmp`-equal to the edited
sources (`check_switch.sh`, `check_compat.sh`; logs in `docked-scratch`).

---

## 5. Builds and artifacts (scratch worktree `wt-docked-display`)

Image `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`; caches copied from the main worktree
(`native/mgruntime/.cache`, `native/monogame-compat/.cache`).

Recipe (from the worktree):
```
bash native/mgruntime/build.sh            # default MGRUNTIME_BUILD_SMOKE=1 -> libSDL2/libmgruntime/mg-smoke2
bash native/monogame-compat/build.sh      # -> out/MonoGame.Framework.dll
bash native/monogame-compat/verify-refs.sh
bash tests/native/switch_display_policy_check.sh
```
Logs: `%TEMP%\opencode\docked-scratch\build-mgruntime.log`,
`build-mgruntime-smoke.log`, `build-compat.log`.

| Artifact (in worktree) | Bytes | SHA-256 |
| --- | ---: | --- |
| `native/mgruntime/out/libmgruntime.a` | 10,535,174 | `a3f04dcf3efadad4cdc339370826c3cb49dc998f42c3063c3c0b3c74e714c3eb` |
| `native/mgruntime/out/libSDL2.a` | 9,526,540 | `c772a43f883b30847c45757b1209ee99c1bbee93e59c92a0c5534e593edff750` |
| `native/mgruntime/out/libFAudio.a` | 1,771,018 | `ef3a895d228b0f417967fe516677d7335ce2584b1195a33b837e52dbe194518e` |
| `native/monogame-compat/out/MonoGame.Framework.dll` | 772,096 | `0a9bb12de1eda622ecd7191d2b8fd3ca0c840a10d2c1a013b073f0d90c8a837e` |
| `native/mgruntime/out/mg-smoke2.nro` | 72,615,236 | `ddbf2c6f890c96fce56ad4cade1b12ab721e4994eb9d047b622ff6bcff4ecda0` |
| scratch `docked-scratch/mg-smoke2-compat-display.nro` (not committed) | 73,609,088 | `342e716b3e18b095b319f88dc0565d46bb1dbb21dc989b80e3bc1726c61ea48a` |

* `libmgruntime.a`: 12 sources, 158 exported API symbols, includes `MGP_Platform_GetOperationMode`
  and `MGG_GraphicsDevice_SetOutputResolution` (verified with `aarch64-none-elf-nm -g --defined-only`).
* `libSDL2.a` / `libFAudio.a`: rebuilt from unchanged SDL/FAudio patches (SDL configure/make and
  CMake paths are not bit-reproducible run to run; functionally identical to v2's libs).
* compat build: `0 errors, 29 unique warnings (upstream baseline: 29)`.
* `mg-smoke2-compat-display.nro`: the standard `smoke/build_smoke.sh` pipeline run with
  `build/mgmanaged/bin/Release/MonoGame.Framework.dll` = the rebuilt **compat** DLL (same smoke app,
  `MonoGame.Framework.Native.csproj` build step skipped), used only for the NeXium display smoke
  below. The standard `out/mg-smoke2.nro` was restored afterwards (`ddbf2c6f...`).

---

## 6. Validation

### 6.1 Host managed-logic check (`tests/native/switch_display_policy_check.sh`)

Extracts `SwitchDisplay.cs` from the compat patch, compiles with `net11.0` stubs for
`MGP`/`MGG`/`GraphicsDevice` and runs the state machine. Result: **`PASS: SwitchDisplay dock/handheld
output policy (0 failures)`** (exit 0). Covers: pure policy table (handheld/docked x default/Full HD/
other/clamp), handheld boot `1280x720`, dock -> `1920x1080` with one `ResizeSwapchain` at logical
1920x1080 and `SetOutputResolution` called before it, undock -> `1280x720`, explicit 1920x1080 request
preserved in handheld and dock does not recreate, 1600x900 -> 720p, ignored SDL resize events change
nothing. Log lines emitted by `SwitchDisplay` in the run match the documented hardware lines below.

### 6.2 `verify-refs.sh` on the new compat DLL

`RefCheck result: 96 MonoGame type refs and 454 MonoGame member refs across 4 assemblies; missing: 0
types, 0 kind mismatches, 0 members.` (Stardew Valley.dll / StardewValley.GameData.dll / xTile.dll /
BmFont.dll + SMAPI not present -> skipped or checked, same verdict).

### 6.3 `mg-smoke2` in NeXium (patched Dynarmic, `%TEMP%\opencode\nexium-mem\nexium-patched-dynarmic.exe`, `NEXIUM_CPU_BACKEND=dynarmic`, isolated `NEXIUM_DATA_ROOT`)

Logs: `docked-scratch/nexium-smoke2-docked.log` + `nexium-smoke-docked/sdmc/switch/StardewMAPI-nx/mg-smoke2.log`
(and `*-handheld`). Runner: `docked-scratch/run_smoke_nexium.ps1` (`NEXIUM_DOCKED=1` docked, `=0`
handheld).

| Run | NeXium console mode | Key lines | Result |
| --- | --- | --- | --- |
| `mg-smoke2.nro` docked | `console mode initialized as Docked` | `mg-display: native ResizeSwapchain apply logical=1280x720 output=0x0`; `swapchain extent=1280x720 logical=1280x720 output_req=1280x720`; `Initialize: backbuffer 1280x720`; 300 frames; `PASSED managed Main end rc=0`; mw3d draws=600 clears=301 | PASS, 0 error lines |
| `mg-smoke2.nro` handheld | `console mode initialized as Handheld` | identical display lines (`output=0x0`, 1280x720); 300 frames; `PASSED managed Main end rc=0`; draws=600 clears=301 | PASS, 0 error lines |

Non-compat smoke path is unchanged (it never calls `SetOutputResolution`; `output=0x0` -> no scaling).

### 6.4 Compat-DLL display smoke in NeXium (`mg-smoke2-compat-display.nro`)

The smoke app built against the rebuilt compat `MonoGame.Framework.dll` (so `STARDEWMAPI_NX` is
active: logical 1920x1080, `SwitchDisplay` + `MGP_Platform_GetOperationMode` P/Invoke, `Poll` every
frame). Logs: `docked-scratch/nexium-compat-smoke-{docked,handheld}.log` + `nexium-compat-{docked,handheld}/sdmc/switch/StardewMAPI-nx/mg-smoke2.log`;
summary `docked-scratch/evidence-compat-smoke.txt`.

| Run | Key `mg-display:` / renderer evidence | Result |
| --- | --- | --- |
| docked (`console mode initialized as Docked`) | `mg-display: compat initial logical=1920x1080 mode=docked(1) requested=1280x720 output=1920x1080 ...`; `native setOutputResolution output=1920x1080 logical=0x0 swapchain=none`; `ResizeSwapchain apply logical=1920x1080 output=1920x1080`; `swapchain extent=1920x1080 logical=1920x1080 output_req=1920x1080`; (no viewport scale line = unscaled); `sdl resize event 1920x1080 ignored ... output=1920x1080`; `Initialize: backbuffer 1920x1080`; NeXium `IGBP::SetPreallocatedBuffer ... 1920x1080` x3; `[vulkan-present] source=19:1920x1080`; 300 frames; `PASSED managed Main end rc=0`; draws=600 clears=301 | PASS, 0 error lines |
| handheld (`console mode initialized as Handheld`) | `mg-display: compat initial logical=1920x1080 mode=handheld(0) requested=1280x720 output=1280x720 ...`; `native setOutputResolution output=1280x720 logical=0x0 swapchain=none`; `ResizeSwapchain apply logical=1920x1080 output=1280x720`; `swapchain extent=1280x720 logical=1920x1080 output_req=1280x720`; `native viewport logical=1920x1080 physical=1280x720 scale=0.6667`; `sdl resize event 1920x1080 ignored ... output=1280x720`; `Initialize: backbuffer 1920x1080` (logical stays 1080p); NeXium `IGBP::SetPreallocatedBuffer ... 1280x720` x3; `[vulkan-present] source=19:1280x720`; 300 frames; `PASSED managed Main end rc=0`; draws=600 clears=301 | PASS, 0 error lines |

This confirms in NeXium that the rebuilt native libs + compat DLL pick **1920x1080 output + NWindow
when docked** and **1280x720 output + NWindow + 0.6667 viewport scaling when handheld**, while the
logical backbuffer stays 1920x1080. What NeXium could not exercise: runtime dock<->undock
transitions (mode is fixed at boot), Full HD resolution selection through the game's Options UI,
and TV/VI scan-out quality.

---

## 7. Integration notes (coordinator)

1. Apply the three patch files (or cherry-pick the branch commit; `main` @ `2fb2987` differs from the
   branch base `14f5e9e` only in GUI/CLI/README/docs, no conflicts expected):
   * `native/mgruntime/patches/monogame-switch.patch`
   * `native/monogame-compat/patches/mgruntime/monogame-switch.patch` (same content)
   * `native/monogame-compat/patches/monogame-stardew-compat.patch`
   No `build.sh` changes. Patch order in both build scripts is unchanged; both new patches were
   verified to apply with GNU `patch` with 0 rejects / 0 fuzz in the toolchain image.
2. Rebuild `native/mgruntime` and `native/monogame-compat` (section 5) or reuse the worktree outputs
   (`wt-docked-display/native/*/out`) for the unified relink. `libSDL2.a` / `libFAudio.a` may be
   taken from the worktree build or kept from v2 (SDL/FAudio patches unchanged; only
   `libmgruntime.a` + `MonoGame.Framework.dll` + `include/mgruntime` are functionally new).
3. Relink the unified NRO with the new `libmgruntime.a`, `include/mgruntime`, and compat
   `MonoGame.Framework.dll` (normal `stage_patch --clean --monogame-dll ...` -> `stage_aot` ->
   `stage_link`). **New P/Invoke symbol:** `MGP_Platform_GetOperationMode` is exported by the new
   `libmgruntime.a`; `pinvoke_stubs` keeps mgruntime P/Invokes real, so no stub entry is needed, but
   the new DLL must not be paired with an older `libmgruntime.a` (the device init `ApplyOutputResolution`
   call already required `MGG_GraphicsDevice_SetOutputResolution`; the new `MGP_Platform_GetOperationMode`
   call is wrapped in `try/catch` and falls back to the v2 720p output if missing).
4. Optional: run `bash tests/native/switch_display_policy_check.sh` (host, .NET 11) and
   `bash native/monogame-compat/verify-refs.sh`.

---

## 8. Expected hardware behavior and `mg-display:` diagnostics

Native `mg-display:` lines are unchanged from v2 except the additions below; compat lines are
prefixed `mg-display: compat`. Managed `Console.WriteLine` lines go to the same stdout/launcher log
as native `printf` in the unified launcher (SMAPI may also capture them in its log).

**Boot handheld (default request 1280x720):**
```
mg-display: native adapter current=1920x1080 modes=2
mg-display: native mode[0]=1920x1080
mg-display: native mode[1]=1280x720
mg-display: native setOutputResolution output=1280x720 logical=0x0 swapchain=none
mg-display: compat initial logical=1920x1080 mode=handheld(0) requested=1280x720 output=1280x720 (handheld=720p, docked=1080p, Full HD request preserved)
mg-display: native ResizeSwapchain apply logical=1920x1080 output=1280x720
mg-display: native swapchain extent=1280x720 logical=1920x1080 output_req=1280x720
mg-display: native viewport logical=1920x1080 physical=1280x720 scale=0.6667
```
(NWindow/IGBP buffers 1280x720, ZCULL 1280x720; UI/layout still 1920x1080.)

**Boot docked (default request):**
```
mg-display: native setOutputResolution output=1920x1080 logical=0x0 swapchain=none
mg-display: compat initial logical=1920x1080 mode=docked(1) requested=1280x720 output=1920x1080 (handheld=720p, docked=1080p, Full HD request preserved)
mg-display: native ResizeSwapchain apply logical=1920x1080 output=1920x1080
mg-display: native swapchain extent=1920x1080 logical=1920x1080 output_req=1920x1080
```
(NWindow/IGBP 1920x1080, ZCULL 1920x1080, no viewport-scale line = 1:1 on the TV.)

**Undock while playing (default request, docked 1080p -> handheld 720p):**
```
mg-display: sdl resize event 1920x1080 ignored (logical=1920x1080 requested=1280x720 output=1920x1080)   [if SDL posts one]
mg-display: compat mode docked(1)->handheld(0) output=1920x1080->1280x720 logical=1920x1080 requested=1280x720 -> recreate swapchain
mg-display: native setOutputResolution output=1280x720 logical=1920x1080 swapchain=created
mg-display: native ResizeSwapchain apply logical=1920x1080 output=1280x720
mg-display: native swapchain extent=1280x720 logical=1920x1080 output_req=1280x720
mg-display: native viewport logical=1920x1080 physical=1280x720 scale=0.6667
```
**Re-dock (handheld 720p -> docked 1080p):**
```
mg-display: compat mode handheld(0)->docked(1) output=1280x720->1920x1080 logical=1920x1080 requested=1280x720 -> recreate swapchain
mg-display: native setOutputResolution output=1920x1080 logical=1920x1080 swapchain=created
mg-display: native ResizeSwapchain apply logical=1920x1080 output=1920x1080
mg-display: native swapchain extent=1920x1080 logical=1920x1080 output_req=1920x1080
mg-display: native viewport logical=1920x1080 physical=1920x1080 scale=1.0000
```
(One or two frames of black/recreated swapchain during the transition are expected; the Switch
itself blanks the screen while switching output devices. The image must come back full-screen with
the same UI scale.)

**Full HD selected in Fullscreen resolution dropdown (Options -> Graphics -> Fullscreen, then
`1920 x 1080`):**
```
mg-display: compat requested=1920x1080 effective=1920x1080 logical=1920x1080 mode=handheld(0)   [or docked(1)]
mg-display: native setOutputResolution output=1920x1080 logical=1920x1080 swapchain=created
mg-display: native ResizeSwapchain apply logical=1920x1080 output=1920x1080
mg-display: native swapchain extent=1920x1080 logical=1920x1080 output_req=1920x1080
```
On handheld the image stays 1920x1080 logical (VI downscales to the 720p panel); on docked it is
native 1080p. Selecting `1280 x 720` logs `requested=1280x720 effective=<mode-dependent>`; on
handheld it recreates at 720p, on docked the effective output remains 1920x1080 (auto Full HD).
With a Full HD request, a dock/undock logs:
```
mg-display: compat mode handheld(0)->docked(1) output=1920x1080 unchanged (Full HD requested) logical=1920x1080
```
(no swapchain recreate).

**Window mode toggles** (Windowed / Windowed Borderless / Fullscreen): no output change under the
default request; expect the usual `mg-display: sdl EnterFullScreen(...)/ExitFullScreen ...`,
`SetClientSize req=1920x1080 ... -> window=1920x1080` and possibly
`mg-display: compat sdl resize event 1920x1080 ignored (...)`. The SDL resize event line is emitted
at most once per distinct size (deduplicated), so repeated toggles do not spam the log.
`Window_ClientSizeChanged(); Window.ClientBounds={X:... Y:... Width:1920 Height:1080}` verbose game
lines are harmless (logical size unchanged).

**If the `OUT_OF_DATE` path fires** (e.g. during the dock output transition):
```
Swapchain out of date. Recreating swapchain...
mg-display: native swapchain out-of-date logical=1920x1080 output_req=1920x1080
mg-display: native swapchain extent=... logical=... output_req=...
```

---

## 9. Hardware test checklist

Use the coordinator's unified NRO relinked with the rebuilt `libmgruntime.a` +
`MonoGame.Framework.dll` (or a scratch NRO built the same way). Capture
`sdmc:/switch/StardewMAPI-nx/logs/launcher.log` (or nxlink stdout) and check no `ErrorLogs/`.

1. **Boot handheld** (no dock): expect `compat initial ... mode=handheld(0) requested=1280x720
   output=1280x720`, swapchain extent 1280x720, `viewport ... scale=0.6667`, image full-screen with
   the official 1920x1080 layout (same proportions as v2).
2. **Boot docked** (console in dock, TV 1080p): expect `compat initial ... mode=docked(1)
   requested=1280x720 output=1920x1080`, swapchain extent 1920x1080, no `viewport ... scale=` line,
   IGBP 1920x1080; TV image sharp, full-screen, same UI scale/alignment as handheld.
3. **Live dock while playing (default profile)**: expect `compat mode handheld(0)->docked(1)
   output=1280x720->1920x1080 ... -> recreate swapchain` + `setOutputResolution output=1920x1080` +
   `ResizeSwapchain apply ... output=1920x1080` + `swapchain extent=1920x1080`. Image returns
   full-screen on TV with unchanged UI scale; no crash, no frozen frame, no constant re-creation
   loop (a single dock event = one recreate).
4. **Live undock while playing**: expect `compat mode docked(1)->handheld(0)
   output=1920x1080->1280x720 ... -> recreate swapchain`, `swapchain extent=1280x720`,
   `viewport ... scale=0.6667`. Image returns to the 720p panel full-screen, unchanged layout.
5. **Full HD setting** (Options -> Graphics -> Windowed mode = Fullscreen, Fullscreen resolution =
   `1920 x 1080`): both options present (`1920 x 1080`, `1280 x 720`); selecting Full HD logs
   `compat requested=1920x1080 effective=1920x1080 ...` + `setOutputResolution output=1920x1080` +
   `ResizeSwapchain apply logical=1920x1080 output=1920x1080`; switching back to `1280 x 720`
   logs `requested=1280x720 effective=1280x720` on handheld (recreates at 720p) or
   `effective=1920x1080` on docked (stays Full HD). With Full HD selected, docking/undocking keeps
   1920x1080 (`output=1920x1080 unchanged (Full HD requested)`), and a handheld boot with saved
   Full HD stays 1920x1080 (VI downscale).
6. **Window mode combos** (docked and handheld): Windowed <-> Windowed Borderless <-> Fullscreen
   toggles keep the same layout and effective output; no letterboxed/shrunk image; resize events
   are logged once as ignored; no swapchain recreate for mode toggles under the default request.
7. **UI scale / alignment**: compare menu boxes/text and world tiles docked (1080p output) vs
   handheld (720p output) vs Full HD output - proportions must be identical (1920x1080 logical);
   docked 1080p should be the sharpest (1:1) image.
8. **`startup_preferences`**: fresh/handheld/docked default profiles keep `fullscreenResolution`
   1280x720; an explicit Full HD choice persists as 1920x1080 (no migration marker, same as v2).
   `Window.ClientSizeChanged(); Window.ClientBounds={X:560 Y:300 Width:1920 Height:1080}` verbose
   lines during toggles are expected/harmless.
9. **Regression spot-check**: toggle Fullscreen + Full HD in handheld (v2 matrix combos) still works;
   rumble/audio/gameplay unaffected; exit cleanly.

---

## 10. Risks / untested cases / notes

* **Not validated on real hardware or in NeXium:** runtime dock<->undock swapchain recreation, TV/VI
  scan-out of 1920x1080 docked vs 1280x720 handheld, live Full HD dropdown switching through the
  game UI, and the full game NRO matrix (no game NRO was relinked/AOT'd on this branch). The policy
  + swapchain-recreate call sequence are covered by the host state-machine test; boot-time docked
  and handheld outputs are covered by the compat-DLL NeXium smoke; native `SetOutputResolution` live
  1280<->1920 recreation was already hardware-verified in v2.
* **Docked output is always 1920x1080** (auto Full HD). The `1280 x 720` dropdown option is not
  honored while docked (it cannot be distinguished from the default 1280x720 request); it applies in
  handheld. If a docked 720p choice for performance is ever wanted, expose a separate user flag in
  `SwitchDisplay` (policy lives in `ComputeOutputSize`).
* **Full HD request persistence:** once Stardew saves `preferredResolution = 1920x1080` (user chose
  Full HD in exclusive Fullscreen), handheld keeps 1080p output (VI downscales) until the user picks
  `1280 x 720` again in Fullscreen resolution. This is deliberate ("preserve user Full HD choice") and
  matches v2, but is Stardew's own persistent preference, not a dock-derived state.
* **Dock detection latency:** `Poll()` runs once per `PollEvents()` loop (every frame) and relies on
  `SDL_PollEvent()` -> `SWITCH_PumpEvents()` -> `appletMainLoop()` refreshing
  `g_appletOperationMode`. If SDL ever stops pumping on a frame, the change is picked up on a later
  frame; there is no polling inside native Present, so `mg-smoke2`/non-compat apps are unaffected.
* **Brief black frame** on output change (swapchain recreation + Switch output switch) is expected;
  if `VK_ERROR_OUT_OF_DATE_KHR` fires during the transition the native path recreates once more with
  the preserved logical + output settings (now safe against the dangling-target read).
* **`MGP_Platform_GetOperationMode` fallback:** P/Invoke is wrapped in `try/catch`; if missing or
  failing it resolves to docked (1) once and the policy then behaves like v2 for handheld (output
  1280x720 when request is 720p) — but a mismatched old `libmgruntime.a` already lacks
  `MGG_GraphicsDevice_SetOutputResolution` required by v2, so always relink libs + DLL together.
* **`mg-display: compat` output visibility:** compat writes with `Console.WriteLine` + flush; if
  the unified launcher/SMAPI setup captures only native stdout on a given hardware path, the
  native lines (`setOutputResolution`, `ResizeSwapchain apply`, `swapchain extent`, `viewport ...`)
  still identify the effective output/scale; compat lines are a convenience.
* **`Window.ClientBounds` X/Y** remains the SDL window position (560,300 on a 1920x1080 desktop from
  the initial centered 800x480 SDL window) in windowed mode; only Width/Height matter to Stardew.
  In fullscreen `Position` is already (0,0).
* **No other platforms affected:** all compat changes are under `#if STARDEWMAPI_NX` (which is only
  defined for the compat Native csproj), and the native additions are guarded by `__SWITCH__` or
  only compiled in the Switch mgruntime build. DesktopVK/NeXium `mg-smoke2` output is unchanged
  (`output=0x0`, 1280x720).
