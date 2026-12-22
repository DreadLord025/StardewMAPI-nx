# Hardware defect: UI/world ~1.5x too large + broken window-mode toggle (display sizing)

> **SD root update (2026-12-21, `work/sd-data-root`):** all SD runtime paths moved from `sdmc:/stardew/...`
> to `sdmc:/switch/StardewMAPI-nx/...` (POSIX `/switch/StardewMAPI-nx/...`), next to the NRO/NSP. Paths below
> were mechanically updated; earlier run logs and code excerpts that still show `sdmc/stardew/...` host mount
> paths or `stardew/...` payload-relative paths refer to the previous layout.

**Status (2026-12-21, v2): v1 fixed the 1920x1080 logical layout for Windowed, Borderless and
Fullscreen + Full HD (NeXium). v2 fixes the remaining Fullscreen + HD (1280x720) combo and makes
1280x720 the default output: the game always renders with a 1920x1080 logical
window/backbuffer/viewport/render targets (UI scale and world zoom proportions are identical in
every mode), while a new native output-resolution API creates a 1280x720 physical swapchain by
default (1920x1080 when Full HD is selected) and scales the dynamic viewport/scissor
(`1920x1080 -> 1280x720`, scale 0.6667). Full HD stays selectable in Graphics -> Fullscreen
resolution. See section 9 for the v2 root cause, fix, rebuilt artifacts and the NeXium 4-combo
matrix; sections 1-8 are the v1 analysis and remain valid for the logical-layout logic, except
where section 9 supersedes the expected swapchain size (v1 settled all modes at a 1920x1080
swapchain; v2 defaults to a 1280x720 swapchain with 1920x1080 logical). Not yet re-tested on the
real Switch.**

Scratch: `C:\Users\DreadLord\AppData\Local\Temp\opencode\hw-display\` (`out\` = v2 artifacts + logs,
`out-v1\` = v1 snapshot, `mgruntime\` = modified copy of `native/mgruntime`, `monogame-compat\` =
modified copy of `native/monogame-compat`, `patchgen2\` = clean pristine + switch-patch tree for
patch regeneration, `nro\work\` = stage_patch/aot/link workdir, `bootv2\` = raw NeXium runs,
`sv-decomp\` = ilspycmd decompilation of the Steam `Stardew Valley.dll`, 1.6.15.24356).

---

## 1. Stardew Valley decompiled logic (desktop `Stardew Valley.dll` 1.6.15.24356)

Paths are relative to `sv-decomp/StardewValley/` (`Game1.cs`, `Options.cs`, `GameRunner.cs`) and
`sv-decomp/StardewValley.Menus/TitleMenu.cs`.

### 1.1 UI scale

* `Options.cs:278-291`: `[XmlElement("zoomLevel")] singlePlayerBaseZoomLevel = 1f`;
  `[XmlElement("uiScale")] singlePlayerDesiredUIScale = -1f` (the "auto" sentinel);
  `baseZoomLevel = 1f`; `baseUIScale = 1f`.
* `Options.cs:466-476`: `zoomLevel => baseZoomLevel * Game1.game1.zoomModifier` (`zoomModifier` is 1
  unless split-screen, `Game1.cs:2497-2504`).
* `Options.cs:502-531`: `desiredUIScale` getter returns **`1f` whenever `Game1.gameMode != 3`**
  (title screen), otherwise `singlePlayerDesiredUIScale` (`-1` from the XML); setter only writes in
  gameMode 3.
* `Options.cs:534`: `uiScale => baseUIScale * Game1.game1.zoomModifier`.
* `Game1.cs:3743-3761` (`_update`): `if (options.baseUIScale != options.desiredUIScale) {
  if (options.desiredUIScale < 0f) options.desiredUIScale = options.desiredBaseZoomLevel;
  options.baseUIScale = options.desiredUIScale; flag = true; } ... if (flag) refreshWindowSettings();`
  So **`uiScale = -1` ("auto") resolves to `desiredBaseZoomLevel` = the `zoomLevel` option
  (default 1.0)**, not to anything derived from the display, window or backbuffer size.
* `Game1.cs:2431-2571` (`SetWindowSize`): `localMultiplayerWindow = (0,0,w,h)` (windowed) or
  `(0,0,PreferredBackBufferWidth,PreferredBackBufferHeight)` (fullscreen);
  `screen = RenderTarget2D(ceil(w/zoomLevel) x ceil(h/zoomLevel))`;
  `uiScreen = RenderTarget2D(ceil(w/uiScale) x ceil(h/uiScale))` (`Game1.cs:2517-2528`).
* `Game1.cs:14387-14409` (`renderScreenBuffer`): draws `screen` at `(0,0)` scaled by
  `options.zoomLevel` and `uiScreen` at `(0,0)` scaled by `options.uiScale` into the backbuffer
  (`SetRenderTarget(null)`), clearing with `bgColor`.

### 1.2 World zoom / viewport

* `Game1.cs:101`: `public const int pixelZoom = 4;` (16 px tiles drawn at 64 px — fixed pixel size).
* `Game1.cs:2606-2618` (`updateViewportForScreenSizeChange`):
  `width = ceil(width / options.zoomLevel); height = ceil(height / options.zoomLevel); viewport =
  Rectangle(centered, width, height)`.
* `Game1.cs:2712-2718` (`Initialize`): `viewport = Rectangle(Size(PreferredBackBufferWidth,
  PreferredBackBufferHeight))`, `screen = RenderTarget2D(GraphicsDevice.Viewport.Width/Height)`.
* Result: the world viewport is `window size / zoomLevel` world pixels. At a 1280x720 window with
  `zoomLevel = 1` the player sees 20x11.25 tiles; at 1920x1080 the player sees 30x16.9 tiles with
  the same 64-px sprite/world pixel grid on the backbuffer — i.e. the world looks **1.5x more
  zoomed out** at 1920x1080. The UI layout (`uiViewport`, `Game1.cs:11794`:
  `viewport.W*zoomLevel/uiScale x viewport.H*zoomLevel/uiScale`) becomes 1920x1080 logical with
  the same fixed pixel sizes (`TitleMenu` ctor `: base(0, 0, Game1.uiViewport.Width,
  Game1.uiViewport.Height)`, `TitleMenu.cs:252`; `IClickableMenu` children in logical pixels).
  Both UI and world scale by exactly `window / 1920`, which is the user's "1.5x" (1920/1280).

### 1.3 Display modes / preferred resolution

* `Options.cs:710-712` (`setToDefaults`): `DisplayMode displayMode =
  Game1.graphics.GraphicsDevice.Adapter.SupportedDisplayModes.Last(); preferredResolutionX =
  displayMode.Width; preferredResolutionY = displayMode.Height;` — with the shim's modes sorted
  ascending by SDL (`[1280x720, 1920x1080]`) this is **1920x1080** (matches the saved
  `startup_preferences`: `preferredResolutionX/Y 1920/1080`).
* `Options.cs:684-714`: defaults `windowedBorderlessFullscreen = true`, `fullscreen = false`,
  `vsyncEnabled = true`, `baseZoomLevel = 1f`, and calls `GameRunner.instance.OnWindowSizeChange()`.
* `Game1.cs:5447-5486` (`CheckValidFullscreenResolution`): validates against
  `SupportedDisplayModes` / `GraphicsDevice.Adapter.CurrentDisplayMode` (only used for exclusive
  fullscreen).
* `Game1.cs:5488-5528`: `toggleNonBorderlessWindowedFullscreen()` uses
  `preferredResolutionX/Y` (1920x1080) for exclusive fullscreen, or forces `1280x720` when
  `!fullscreen && !windowedBorderlessFullscreen` (the "Windowed" state);
  `toggleFullscreen()` (borderless branch) does `HardwareModeSwitch = false; IsFullScreen = true;
  ApplyChanges();` and then `PreferredBackBufferWidth/Height =
  Program.gamePtr.Window.ClientBounds.Width/Height`.
* `Options.cs:1179-1241` (`setWindowedOption`): `windowedBorderlessFullscreen =
  isCurrentlyWindowedBorderless()` (`graphics.IsFullScreen && !HardwareModeSwitch`, `:2121-2128`);
  case 0 (borderless) calls `Game1.toggleFullscreen()`; case 1 (windowed) only acts if currently
  fullscreen/borderless; saves `startupPreferences.windowMode` and `fullscreenResolutionX/Y =
  preferredResolutionX/Y`.
* `TitleMenu.cs:320`: `windowedButton` = the top-right "квадратик" at
  `(uiViewport.Width-36-16, 16)`; `TitleMenu.cs:894-911` click toggles
  `setWindowedOption("Windowed")` / `setWindowedOption("Windowed Borderless")`;
  `TitleMenu.cs:1308-1317` (first `update`): `Window.CenterOnDisplay(displayIndex)` then
  `Game1.options.setWindowedOption(startupPreferences.windowMode)`; `TitleMenu.cs:426-434`
  (`applyPreferences`): windowMode 2 copies `fullscreenResolutionX/Y` to `preferredResolutionX/Y`;
  `TitleMenu.cs:2163-2172`: `gameWindowSizeChanged` sets `width/height =
  Game1.uiViewport.Width/Height` and `setUpIcons()`.
* `StartupPreferences.cs`: `windowMode` defaults to 0; `clientOptions` is written by
  `SaveGameMenu.cs:160-162` but **never applied to `Game1.options` at boot** (only
  `FarmhandMenu.cs:302` reads it for split-screen) — so `uiScale -1`/`zoomLevel 1` in
  `startup_preferences` do not change the boot scale.

### 1.4 Window-size change handling (why Stardew trusts `PreferredBackBuffer*`)

* `GameRunner.cs:44-56` ctor: `new GraphicsDeviceManager(this)`, then hard-codes
  `PreferredBackBufferWidth = 1280; PreferredBackBufferHeight = 720; Window.AllowUserResizing =
  true;`.
* `GameRunner.cs:240-244` (`LoadContent`): again `PreferredBackBufferWidth = 1280; Height = 720;
  ApplyChanges();`.
* `GameRunner.cs:87-106`: `Window.ClientSizeChanged += OnWindowSizeChange`;
  `OnWindowSizeChange` sets `_windowSizeChanged = true`; `Draw()` runs
  `instance.Window_ClientSizeChanged()` when set.
* `Game1.cs:2409-2429` (`Window_ClientSizeChanged`): `w = graphics.IsFullScreen ?
  graphics.PreferredBackBufferWidth : Window.ClientBounds.Width;` (same for height) →
  `SetWindowSize(w, h)`.
* `Game1.cs:2445-2449` (`SetWindowSize`): only when `!graphics.IsFullScreen &&
  Window.AllowUserResizing` are `graphics.PreferredBackBufferWidth/Height = w/h` set before
  `graphics.ApplyChanges()`.
* `GameRunner.cs:96-115` (`Draw`): sets `GraphicsDevice.Viewport = Viewport(0, 0,
  min(localMultiplayerWindow.W, PresentationParameters.BackBufferWidth),
  min(localMultiplayerWindow.H, PresentationParameters.BackBufferHeight))` around each instance
  draw.

---

## 2. mgruntime / MonoGame Native / SDL shim findings

### 2.1 Current mgruntime pipeline (before this fix)

* `native/mgruntime/patches/sdl2-vulkan.patch` — SDL2 2.28.5 Switch video driver:
  * `SDL_switchvideo.c` `SWITCH_VideoInit` hard-codes `current_mode = desktop_mode = 1920x1080`
    (plus a `1280x720` mode in `SWITCH_GetDisplayModes`; SDL sorts ascending, so
    `SupportedDisplayModes.Last() == 1920x1080`).
  * `SWITCH_CreateWindow` calls `nwindowSetDimensions(nwindowGetDefault(), window->w, window->h)`
    with the requested SDL window size; `SWITCH_SetWindowSize` is a no-op in
    `SDL_SWITCH_VULKAN_ONLY`; the driver has **no `SetWindowFullscreen` and no
    `SetWindowResizable` hook**.
  * `SWITCH_PumpEvents` polled `appletGetOperationMode()` and called
    `SDL_SetWindowSize(1280,720)` on handheld / `(1920,1080)` on docked whenever
    `SDL_WINDOW_RESIZABLE` was set.
* `native/mgruntime/patches/monogame-switch.patch` — `native/monogame/sdl/MGP_sdl.cpp`:
  * `MGP_Window_CreateNativeWindowInternal` (`MGP_sdl.cpp:885`) creates
    `SDL_CreateWindow(title, UNDEFINED, UNDEFINED, width, height, SDL_WINDOW_HIDDEN|SDL_WINDOW_VULKAN)`
    and does **not** write back the actual platform size into the `mgint& width/height` refs
    (MonoGame's comment at `sdl/MGP_sdl.cpp:843` says the platform may change the size; the
    managed `NativeGameWindow.CreateWindow()` passes `ref _width, ref _height`).
  * `MGP_Window_SetAllowUserResizing` → `SDL_SetWindowResizable`; `MGP_Window_GetAllowUserResizing`
    → `SDL_GetWindowFlags(window) & SDL_WINDOW_RESIZABLE` (`MGP_sdl.cpp:1081-1099`).
  * `MGP_Window_SetClientSize` (`:1151`): if `SDL_WINDOW_FULLSCREEN` → closest display mode +
    `SetWindowSize(closest.w,h)`, else `SDL_SetWindowSize(w,h)`.
  * `MGP_Window_EnterFullScreen` (`:1188`) / `ExitFullScreen` (`:1201`) →
    `SDL_SetWindowFullscreen(FULLSCREEN_DESKTOP or FULLSCREEN)` / `0`.
  * `MGG_Vulkan.cpp:1034` `MGG_GraphicsAdapter_GetInfo` fills
    `CurrentDisplayMode` from `SDL_GetCurrentDisplayMode(0)`; display modes from
    `SDL_GetNumDisplayModes/SDL_GetDisplayMode`; `MGG_GraphicsDevice_ResizeSwapchain`
    (`MGG_Vulkan.cpp:2303`) recreates the swapchain with requested `width/height` clamped to WSI
    `min/maxImageExtent` (1…maxImageDimension2D; **not** to `currentExtent`).
* WSI (`mesa-switch` `wsi_common_switch.c`, in turbo libvulkan.a): `currentExtent =
  nwindowGetDimensions`; `create_swapchain` calls `nwindowSetDimensions(nw, extent.w, extent.h)`
  (line 1140) and registers 3 scanout images with the NWindow; `queue_present` →
  `nwindowQueueBuffer` (line 948). libnx `default_window.c:29` creates the default layer with
  `viSetLayerScalingMode(ViLayer, ViScalingMode_FitToLayer)`: the compositor scales whatever
  NWindow buffer size is presented to the current panel/output (this is why the 1920x1080
  NWindow renders correctly on the 1280x720 handheld panel and 1:1 when docked).

### 2.2 What actually happens on Switch (mapped to the hardware logs)

* `Game.Initialize` / `GameRunner.LoadContent` hard-code 1280x720. `GraphicsDevice` init creates a
  1280x720 swapchain (`MGP` device init: `MGP_Window_Create` → `SDL_CreateWindow(800x480)`,
  `GraphicsDevice.PlatformInitialize` → `ResizeSwapchain(1280,720)`, then `LoadContent`
  `ApplyChanges` → `Reset(pp 1280x720)`). This is the **3x ZCULL 1280x720** in the hardware
  launcher log.
* `Options.setToDefaults()` picks `preferredResolution = 1920x1080`, `uiScale = -1`,
  `zoomLevel = 1` → in-game `uiScale = 1.0`, `zoom = 1.0`. With `localMultiplayerWindow =
  1280x720`: `screen`/`uiScreen` = 1280x720, `viewport` = 1280x720 → **UI and world 1.5x too large
  vs the official console layout (1920x1080 logical)**.
* MonoGame Native `NativeGameWindow` (`Platform/Native/GameWindow.Native.cs`):
  * `ClientBounds` (`:139`) returns `_width/_height` (managed fields);
    `OnPresentationChanged(pp)` (`:376`) sets `_width/_height = pp.BackBufferWidth/Height`
    and calls `MGP.Window_SetClientSize(pp.BackBufferWidth/Height)`; `ClientResize(w,h)` (`:429`)
    (from SDL `WINDOWEVENT_RESIZED/SIZE_CHANGED`) sets `PresentationParameters`, resizes the
    swapchain, sets `GraphicsDevice.Viewport` and `_width/_height`, and raises
    `Window.ClientSizeChanged`.
  * `OnPresentationChanged` uses `pp.BackBufferWidth/Height` (i.e. GDM `PreferredBackBuffer*`) and
    never uses the display bounds. MonoGame DesktopGL's `SdlGameWindow.EndScreenDeviceChange`
    (`Platform/SDL/SDLGameWindow.cs:251-255`) instead sets `_width/_height = displayRect` in
    borderless fullscreen.
  * `AllowUserResizing` getter (`:53-61`) returns the native `SDL_WINDOW_RESIZABLE` flag when the
    window exists.
* Borderless toggle (windowMode 0 at boot, or clicking the top-right button from windowed):
  * `toggleFullscreen()` calls `ApplyChanges()` (pp = `PreferredBackBuffer` = 1280x720,
    `IsFullScreen=true, HardwareModeSwitch=false`) → `window.OnPresentationChanged` calls
    `MGP.Window_EnterFullScreen(0)` → `SDL_SetWindowFullscreen(FULLSCREEN_DESKTOP)`; SDL
    `SDL_UpdateFullscreenMode` (`SDL_video.c:1447-1484`) compares `window->w/h` with
    `display->desktop_mode` (1920x1080) and posts `SDL_WINDOWEVENT_RESIZED(1920,1080)`. At that
    point `_width/_height` was overwritten with `pp.BackBufferWidth/Height = 1280x720` and
    `PreferredBackBufferWidth/Height = Window.ClientBounds.Width/Height = 1280x720`.
  * Next poll: `ClientResize(1920,1080)` sets `PresentationParameters`/swapchain to 1920x1080
    (**3x ZCULL 1920x1080** in the hardware log) and `_width/_height = 1920/1080`; then
    `GameRunner.Draw` → `Window_ClientSizeChanged`: `graphics.IsFullScreen` is true so `w =
    PreferredBackBufferWidth = 1280` → `SetWindowSize(1280,720)`: `ApplyChanges()` is a no-op
    (no dirty flag), `localMultiplayerWindow` and `screen/uiScreen/viewport` stay **1280x720**
    while the backbuffer/swapchain is **1920x1080**. `renderScreenBuffer` draws the 1280x720
    `screen`/`uiScreen` at (0,0) scale 1.0 into the 1920x1080 backbuffer → the rest is `bgColor`
    (black) → **"small unscaled rectangle with black borders"** (the VI scales the whole
    1920x1080 buffer to the panel, so the 1280x720 image occupies 2/3 of the screen).
  * Toggling to "Windowed" (`toggleNonBorderlessWindowedFullscreen`: `!fullscreen &&
    !windowedBorderlessFullscreen` → `width=1280; height=720`; `ToggleFullScreen()` →
    `ApplyChanges` → swapchain 1280x720; exit fullscreen) returns to the 1280x720 logical state
    (fills screen, 1.5x too big).
* **Second, independent blocker found by instrumentation:** SDL 2.28.5
  `SDL_SetWindowResizable` (`SDL_video.c:2240-2258`) only updates `SDL_WINDOW_RESIZABLE`
  **when the video driver provides `SetWindowResizable`**. The Switch driver does not, so
  `Window.AllowUserResizing` always read back false (flags `0x10000604`/`0x10000608`, no
  `0x20`) — preventing Stardew's `SetWindowSize` from ever updating `PreferredBackBuffer*` from
  `Window.ClientBounds` (even after the compat change below). The same missing hook also meant
  `SDL_SetWindowResizable` had no effect for any MonoGame Native app on this shim.
* **Third issue:** `SWITCH_PumpEvents`' `appletGetOperationMode()` block called
  `SDL_SetWindowSize(1280,720)` on undock (when `SDL_WINDOW_RESIZABLE` was set). With the hook
  fixed this would shrink the SDL window and drive MonoGame back to 1280x720 on every undock.

---

## 3. Root cause

1. Stardew's default `uiScale = -1` / `zoomLevel = 1` is **not** display-size dependent: the game
   renders UI and world 1:1 per window pixel. The official-console look on the 1280x720 handheld
   panel corresponds to a **1920x1080 logical window/backbuffer**, downscaled by the VI layer
   (the shim's virtual display is 1920x1080; libnx default layer uses `ViScalingMode_FitToLayer`;
   the hardware log shows the game created 1920x1080 depth targets and the NeXium log shows the
   VI/NWindow path accepts them).
2. mgruntime/MonoGame Native never moved Stardew to 1920x1080:
   * `NativeGameWindow.OnPresentationChanged` used `pp.BackBufferWidth/Height` instead of the
     display bounds (MonoGame DesktopGL uses the display bounds in borderless fullscreen), and
   * the SDL Switch driver had no `SetWindowResizable` hook, so `SDL_SetWindowResizable` was a
     silent no-op and `Window.AllowUserResizing` (= `SDL_WINDOW_RESIZABLE`) was always false;
     Stardew therefore never copied `Window.ClientBounds` into `PreferredBackBufferWidth/Height`
     (`Game1.cs:2445-2449`).
3. The borderless toggle additionally mixed a 1920x1080 swapchain with a 1280x720 logical window
   (because `toggleFullscreen()` reads `Window.ClientBounds` immediately after `ApplyChanges()` and
   `Window_ClientSizeChanged` prefers `PreferredBackBuffer*` while fullscreen), producing the small
   letterboxed rectangle; and the dock/undock handler would shrink the window to 1280x720.

---

## 4. Fix

All changes are in three patch files (no `build.sh` apply-line changes: `native/mgruntime/build.sh`
already applies `patches/sdl2-vulkan.patch` + `patches/sdl2-audio.patch` and
`patches/monogame-switch.patch` + `monogame-buffer-sync.patch` + `monogame-vma-errors.patch`, and
`native/monogame-compat/build.sh` already applies `patches/monogame-stardew-compat.patch`; editing
the patch files invalidates the stage stamps automatically). Replacement patch files and unified
diffs against the repo are in `hw-display\out\patches\` and `hw-display\out\diffs\`.

### 4.1 `native/mgruntime/patches/sdl2-vulkan.patch` (SDL2 Switch driver)

`src/video/switch/SDL_switchvideo.c` + `SDL_switchvideo.h`:

* Add a no-op `SWITCH_SetWindowResizable(_THIS, SDL_Window*, SDL_bool)` hook and register
  `device->SetWindowResizable = SWITCH_SetWindowResizable;` in `SWITCH_CreateDevice`. SDL's
  `SDL_SetWindowResizable` then actually sets `SDL_WINDOW_RESIZABLE`, so
  `Window.AllowUserResizing` reads true and Stardew's `SetWindowSize` accepts
  `Window.ClientBounds` → `PreferredBackBuffer*`.
* Remove the `appletGetOperationMode()` dock/undock block in `SWITCH_PumpEvents` (and the now
  unused `operationMode` static + assignment in `SWITCH_CreateWindow`): the SDL window keeps the
  virtual 1920x1080 size; docking/undocking only changes how the VI layer (`FitToLayer`) scales
  the NWindow to the panel/output. (Previously it called `SDL_SetWindowSize(1280,720)` on undock.)
* Document in `SWITCH_VideoInit` why the virtual display is fixed at 1920x1080 in both handheld
  and docked mode instead of reporting the 1280x720 panel.

### 4.2 `native/mgruntime/patches/monogame-switch.patch` (mgruntime)

`native/monogame/vulkan/MGG_Vulkan.cpp` `MGG_GraphicsAdapter_GetInfo`: on `__SWITCH__`, report
`SDL_GetDesktopDisplayMode(displayIndex)` as `CurrentDisplayMode` instead of
`SDL_GetCurrentDisplayMode` (which SDL's `SetDisplayModeForDisplay` can overwrite on an
exclusive-fullscreen request). `GraphicsAdapter.CurrentDisplayMode` (and Stardew's
`GameWindow.GetDisplayBounds`) therefore always stay at the console's 1920x1080 virtual display.

### 4.3 `native/monogame-compat/patches/monogame-stardew-compat.patch` (compat MonoGame DLL)

* `MonoGame.Framework.Native.csproj`: add `STARDEWMAPI_NX` to `DefineConstants`.
* `Platform/Native/GameWindow.Native.cs` `OnPresentationChanged(PresentationParameters pp)`:
  under `#if STARDEWMAPI_NX`, use `GetDisplayBounds(GetDisplayIndex())` (the display mode,
  1920x1080) as the client size (`_width/_height`, `MGP.Window_SetClientSize`) in every window
  mode instead of `pp.BackBufferWidth/Height`. Stardew then sees `Window.ClientBounds` =
  1920x1080 from the first frame, copies it into `PreferredBackBuffer*` in `SetWindowSize`, and
  `ApplyChanges()` resets `PresentationParameters` + swapchain to 1920x1080. In borderless
  fullscreen `toggleFullscreen()` reads `ClientBounds` = 1920x1080 right after `ApplyChanges()`
  (DesktopGL `EndScreenDeviceChange` semantics), so both toggle modes stay at 1920x1080.
  The Switch has no window manager; the single NWindow always covers the display and the VI
  scales it, so a 1920x1080 client in "Windowed" mode is the correct console behavior (the
  windowed/borderless toggle becomes visually identical: full screen, official proportions).

Why not report 1280x720 to the game: see §1.1 — `uiScale = -1` → `zoomLevel` = 1.0 regardless of
the display mode; at 1280x720 logical the UI/world are 1.5x larger than the official console
layout. Why not force the SDL window size in native only: the missing piece was MonoGame Native
`OnPresentationChanged` (managed) not using the display bounds in fullscreen, which only the
compat DLL can change; and blindly forcing every SDL window to 1920x1080 would change `mg-smoke2`
(which legitimately runs at 1280x720).

---

## 5. Verification (scratch build + NeXium 0.1.0 patched binary, Dynarmic)

### 5.1 Builds

| Artifact | Bytes | SHA-256 | Notes |
| --- | ---: | --- | --- |
| `out/libmgruntime.a` | 10,378,518 | `8f65de873a426dcb14e31d41004425128ca1ddecf1418b0edc581d73a2d69d0d` | `MGG_Vulkan.cpp` desktop-mode change |
| `out/libSDL2.a` | 9,492,828 | `fd84459b934f315b35f0156ee8a98526635c1008c3062d782700dc0de20e27b6` | `SetWindowResizable` hook + PumpEvents block removed |
| `out/libFAudio.a` | 1,771,018 | `5ce9607cc69140e201fea22332c5c2e637a9cb698a08920c3b5822165804e88b` | unchanged (same as repo) |
| `out/MonoGame.Framework.dll` (compat) | 766,976 | `e4e08ccfa98a6c09e58f7527d9bdf91615eda0f6d1ef8d356ab7999bf90bfa39` | compat build: 0 errors, 29 unique warnings (baseline 29) |
| `out/mg-smoke2.nro` | 77,723,956 | `848fd3d8e1a50dbac9a763d7e4d6d061c20f976dbc6362ffbf2e4966ac4d04f7` | built by `mgruntime/build.sh` |
| `out/StardewMAPI-nx-hw3.nro` | 234,909,904 | `72a1cdba127aba4216bf58f417d83ca8ac67ada525afb819f57eb3b1462d0972` | linked with the v5 launcher (before the repo's `switch_saves.c` change); NeXium-verified |
| `out/StardewMAPI-nx-current.nro` | 234,918,096 | `d548b82e5e69336a23bcb2d37648b73b6cc5f1f1f5ee3ae74001579c11fcc434` | linked with the **current** repo `src/native` (now includes `switch_saves.o`); NeXium-verified |

Builds: `bash build.sh` in `hw-display\mgruntime` (patching MonoGame + SDL2, SDL2/FAudio/mgfxc/
libmgruntime/mg-smoke2: exit 0, no `error:` lines); `bash build.sh` in
`hw-display\monogame-compat` (`build ok: 0 errors, 29 unique warnings`, DLL 766,976 B).
NRO: `stage_patch.sh --clean` with `--monogame-dll` = new compat DLL and `--content-readers`
(v5 `cr-out/ContentReaders.dll`; `pinvoke_stubs.c` unchanged 454,174 B `ae797433…`), `stage_aot.sh`
(72 modules, 235,602/236,398 methods, 0 failures, 72/72 SHA+MVID), `stage_link.sh` with the
rebuilt libs in `inputs/mgruntime` (all in `hw-display\out\logs\`).

### 5.2 `mg-smoke2` in NeXium (regression)

`nexium-patched-dynarmic.exe out\mg-smoke2.nro` with an isolated `NEXIUM_DATA_ROOT`
(`hw-display\smoke-run2\data`, `<root>\NRO\mg-smoke2.nro` deleted before boot):
`mg-smoke2: Initialize: backbuffer 1280x720`, `300 frames drawn, calling Exit()`,
`PASSED managed Main end rc=0`, `managed Main returned`, `mw3d draws=600`, `clears=301`,
**0 error lines** (`out\logs\nexium-smoke2-final.log`, `out\logs\mg-smoke2-sd.log`). The smoke app
still requests and gets 1280x720 (it never calls `ApplyChanges` after init and does not set
`AllowUserResizing`), so its hardware sprite layout is unchanged.

### 5.3 Game NRO in NeXium

Harness `hw-display\boot_nro.ps1` (patched binary, `NEXIUM_CPU_BACKEND=dynarmic`, isolated data
root `hw-display\nexium-nro`, deletes `<root>\NRO\StardewMAPI-nx.nro`, kills only its own PID).
`windowMode` in the copied `startup_preferences` was set to 1 and 0:

| Run | NRO | startup `windowMode` | Result |
| --- | --- | --- | --- |
| `nexium-fix-wm1.log` | hw3 | 1 (user's SD value) | initial swapchain 1280x720 (`IGBP::SetPreallocatedBuffer … 1280x720` ×3) → first title frame: `IGBP::Connect 1280x720` + 3 buffers **1920x1080** + `ZCULL 1920x1080` ×3; `presented=3300` over 55 s (60 Hz); **0 error lines**, no `ErrorLogs/` |
| `nexium-fix-wm0.log` | hw3 | 0 (fresh default) | same: 1280x720 boot swapchain → 3 buffers **1920x1080** (`ZCULL 1920x1080` ×3) → `presented=3000` at 60 Hz; 0 errors |
| `nexium-final-wm1.log` | current | 1 | same 1920x1080 settle; `presented=1800`; 0 errors |

(On boot the guest still presents 2 transient frames on the initial 1280x720 swapchain: one from
`GraphicsDevice.Native.cs OnPresentationChanged()`'s in-progress-frame present during
`LoadContent`, one at the start of the first title draw right before the swapchain is recreated to
1920x1080. From the first title frame onward the swapchain, backbuffer, `localMultiplayerWindow`,
`viewport`, `screen` and `uiScreen` are all 1920x1080.)

Native diagnostics run during debugging (not in the final libs) confirmed the chain:
`AdapterGetInfo current=1920x1080 modes=2`;
`SetAllowUserResizing(1) flagsAfter=0x10000628` (RESIZABLE bit 0x20 now set);
`SetClientSize(1920,1080)`; `GetAllowUserResizing flags=0x10000624`;
`ResizeSwapchain req=1920x1080 cur=1280x720` → 3x `ZCULL 1920x1080`.

---

## 6. Coordinator integration steps

1. Apply the three patch files (replace the repo files with
   `hw-display\out\patches\sdl2-vulkan.patch`, `monogame-switch.patch`,
   `monogame-stardew-compat.patch`; corresponding diffs against the current repo are in
   `hw-display\out\diffs\`):
   * `native/mgruntime/patches/sdl2-vulkan.patch`
   * `native/mgruntime/patches/monogame-switch.patch`
   * `native/monogame-compat/patches/monogame-stardew-compat.patch`
   No `build.sh` changes are needed. (The repo changed `native/mgruntime/build.sh` and
   `patches/sdl2-audio.patch` and added `patches/monogame-faudio-xact.patch` after this scratch
   build; the replacement patches were re-checked against that current patch set: our
   `sdl2-vulkan.patch` + repo `sdl2-audio.patch` and our `monogame-switch.patch` + repo
   `monogame-buffer-sync.patch` + `monogame-vma-errors.patch` + `monogame-faudio-xact.patch` all
   apply with 0 rejects, and the repo `build.sh` applies the extra patches automatically.)
2. Rebuild `native/mgruntime` (`bash native/mgruntime/build.sh`) → `out/libSDL2.a`
   `fd84459b…`, `out/libmgruntime.a` `8f65de87…`, `out/mg-smoke2.nro` `848fd3d8…`.
3. Rebuild `native/monogame-compat` (`bash native/monogame-compat/build.sh`, or
   `MONOGAME_COMPAT_CLEAN_SRC=1`) → `out/MonoGame.Framework.dll` `e4e08ccf…`.
4. Re-run the NRO pipeline with the new compat DLL and the new mgruntime libs:
   `scripts/stage_patch.sh --clean --monogame-dll <new compat DLL> --content-readers <cr-out/ContentReaders.dll> …`
   → `scripts/stage_aot.sh` → `scripts/stage_link.sh` (env `MGRUNTIME_LIB_DIR`,
   `MGRUNTIME_INCLUDE_DIR`, `VULKAN_LIB_DIR`, `VULKAN_HEADERS_DIR`, `DEFAULT_ASSEMBLY`,
   `LAUNCHER_LOG`, `EXTRA_SOURCES` as in `vanilla-nro-bringup-v5.md`; note the repo's current
   `src/native` now also links `switch_saves.o`).
   Alternatively copy `hw-display\out\StardewMAPI-nx-current.nro` (`d548b82e…`, current-repo
   launcher, NeXium-verified) or `StardewMAPI-nx-hw3.nro` (`72a1cdba…`, v5 launcher) directly to the
   SD card as `switch/StardewMAPI-nx/StardewMAPI-nx.nro` (delete any stale
   `<homebrew_dir>/StardewMAPI-nx.nro` in NeXium before emulator boots).
5. `mg-smoke2` NeXium sanity: boot `out\mg-smoke2.nro` in an isolated data root after deleting
   `<root>\NRO\mg-smoke2.nro`; expect `PASSED managed Main end rc=0`, `mw3d draws=600`, 0 errors.

### SD `startup_preferences`

No reset is required. The existing file (`windowMode 1`, `uiScale -1`, `zoomLevel 1`,
`preferredResolutionX/Y 1920/1080`, `fullscreenResolutionX/Y 1920/1080`,
`windowedBorderlessFullscreen true`, `fullscreen false`) is consistent with the fix:
`uiScale -1` → 1.0, `zoomLevel 1`, and the game window/backbuffer becomes 1920x1080 via the compat
path in both window modes. Deleting `startup_preferences` is optional; a fresh file has
`windowMode = 0` (borderless), which was also verified in NeXium (`fix-wm0`) to settle at
1920x1080. The `SaveGame` XML crash seen in the hw2 log is unrelated.

---

## 7. Hardware test checklist / expected result

1. Copy `hw-display\out\StardewMAPI-nx-current.nro` (or a newly linked NRO from step 4) to the SD
   card; boot via hbmenu title takeover, handheld 1280x720.
2. **Expected visual**: title screen, in-game UI and world at the official-console proportions
   (UI boxes/text and world tiles 2/3 of the previous build's size = 1.5x more world visible,
   30x16.9 tiles instead of 20x11.25 at zoom 1). The title screen logo/buttons are laid out for
   1920x1080 logical pixels (backing `gameWindowSizeChanged` simulation).
3. Top-right window/fullscreen button ("квадратик"): pressing it toggles windowMode 0↔1; **both
   modes now fill the 1280x720 screen** with the same 1920x1080 layout and no letterboxed small
   rectangle. (One frame of resize churn on a toggle is possible — the swapchain is briefly
   recreated at 1280x720 then back to 1920x1080 before the frame is drawn.)
4. `sdmc:/switch/StardewMAPI-nx/logs/launcher.log` should show `ZCULL … 1920x1080` (3 lines) and no
   `Requested swapchain format` / `SDL_CreateWindow failed` lines; no `ErrorLogs/`.
5. Optional: dock/undock while playing; the image should stay at the same proportions and
   fill the 1920x1080 output (the fix removed the undock `SDL_SetWindowSize(1280,720)`).
6. Optional: delete `startup_preferences` before boot to check the fresh-install path
   (`windowMode 0`).

## 8. Uncertainties / notes

* The official Switch build is not available for inspection; the 1920x1080 logical layout is
  inferred from the user's 1.5x measurement (1920/1280) and from the desktop DLL having no
  display-size-dependent auto scale. Visual quality of the VI layer's 1920x1080 → 1280x720
  downscale (bilinear, 1.5x non-integer) is unverified on hardware; if it looks soft, an
  alternative is to render at native 720p with `uiScale = zoomLevel = 0.6667`, which needs
  game-option changes (out of scope here and not what the desktop auto rule does).
* The first ~2 presented frames at boot are still 1280x720 (see §5.3); this is a transient boot
  artifact before the title frame and was not visible in the user-facing flow.
* Docked mode was not tested on hardware; the shim reports 1920x1080 in both modes and the VI
  layer shows the NWindow 1:1 when docked.
* `StartupPreferences.clientOptions` is not loaded into `Game1.options` by the desktop 1.6.15 DLL
  (only split-screen FarmhandMenu uses it), so SD-side `clientOptions` edits cannot be used to
  change UI scale/zoom; that is why the fix targets the window/backbuffer size instead.
* The repo `src/native` (launcher) changed after the v5 build (new `switch_saves.c`); the NRO
  built at the end of this work (`StardewMAPI-nx-current.nro`) includes that launcher change and
  was boot-verified in NeXium.

---

## 9. v2 (2026-12-21): Fullscreen + HD fixed, 1280x720 default output with 1920x1080 logical layout

### 9.1 Root cause of the remaining Fullscreen + HD defect (decomp evidence)

* `TitleMenu.applyPreferences()` (`TitleMenu.cs:430-434`) copies
  `startupPreferences.fullscreenResolutionX/Y` into `Game1.options.preferredResolutionX/Y` only
  when `windowMode == 2`. `TitleMenu.update()` (`TitleMenu.cs:1313-1315`) then calls
  `Game1.options.setWindowedOption(startupPreferences.windowMode)`. For `windowMode == 2`
  (`setWindowedOption(2)`, `Options.cs:1200-1210`) this calls
  `Game1.toggleNonBorderlessWindowedFullscreen()`.
* `toggleNonBorderlessWindowedFullscreen()` (`Game1.cs:5487-5510`) starts from
  `options.preferredResolutionX/Y` (1280x720 for HD, 1920x1080 for Full HD), assigns
  `graphics.PreferredBackBufferWidth/Height = width/height` and calls `ApplyChanges()`.
  `Window_ClientSizeChanged()` / `SetWindowSize()` (`Game1.cs:2422-2423`, `2458-2460`) use
  `graphics.PreferredBackBufferWidth/Height` for `localMultiplayerWindow` while fullscreen, and
  `screen`/`uiScreen` are sized from `localMultiplayerWindow / zoomLevel|uiScale`
  (`Game1.cs:2500+`). With `uiScale = -1` resolving to `zoomLevel = 1.0` (section 1.1) the
  fullscreen HD combo ran with **1280x720 logical** render targets (UI/world 1.5x too large) and a
  1280x720 swapchain; Full HD ran with 1920x1080 for both.
* v1 compat forced the SDL window/client to 1920x1080 in `OnPresentationChanged()`, but GDM
  `PreferredBackBufferWidth/Height` still held Stardew's requested 1280x720 in Fullscreen+HD, so
  the native `PresentationParameters` and all game-side sizes were 1280x720. In Windowed+HD the
  enabled `Window.AllowUserResizing` made `SetWindowSize()` copy `ClientBounds` (1920x1080) into
  `PreferredBackBuffer*`, which snapped windowed HD back to 1920x1080 (so it only looked OK because
  it was actually Full HD).
* NeXium baseline before v2 (`hw-display\boot2`): `windowMode=2` + 1280x720 produced IGBP 1280x720,
  `ZCULL depth 1280x720`, no 1920 targets; `windowMode=2` + 1920x1080 produced IGBP 1920x1080,
  `ZCULL depth 1920x1080`.

### 9.2 Fix (Design C: logical 1920x1080 always, physical output independent)

**Native (`native/mgruntime/patches/monogame-switch.patch`, `MGG_Vulkan.cpp` + `api_MGG.h`):**

* New exported `MGG_GraphicsDevice_SetOutputResolution(MGG_GraphicsDevice*, mgint width, mgint height)`
  (`api_MGG.h`). 0/0 resets to the logical size. It stores `device->outputWidth/Height` and logs
  `mg-display: native setOutputResolution ...`; it takes effect on the next
  `MGG_GraphicsDevice_ResizeSwapchain` / `GraphicsDevice.Reset` (compat always calls it before the
  swapchain is created or recreated).
* `MGVK_ReCreateSwapChain`: `device->swapchainWidth/Height` stay the **logical** size (what
  MonoGame/Stardew believe the backbuffer is); the **physical** swapchain extent is
  `clamp(outputWidth ?: width, surface min/max)`. Stored in `swapchainOutputWidth/Height`,
  `swapchainExtentWidth/Height`; swapchain textures, depth textures, render pass and framebuffer
  keep using the clamped physical extent automatically. `MGVK_RecreateSwapChain` (on
  `VK_ERROR_OUT_OF_DATE_KHR`) preserves both logical and output.
* `MGG_GraphicsDevice_ResizeSwapchain`: skip-check includes the output setting so a resolution
  change recreates the swapchain; logs apply/skip with logical, output and extent.
* Viewport/scissor scaling: when the active target is a swapchain texture and its extent differs
  from the logical size (`MGVK_GetSwapchainOutputScale`), `MGG_GraphicsDevice_SetViewport` and
  `MGVK_UpdatePipeline` (viewport and scissor-test-enabled scissor) scale by
  `physical/logical` (`1920x1080 -> 1280x720` = 0.6667; full-screen NDC quads fill the output;
  sub-rectangles/split-screen scale proportionally). Scissor-disabled uses the physical target
  extent; `Clear` uses the physical target extent; non-swapchain render targets are never scaled.
* `MGP_sdl.cpp`: minimal flushed `mg-display:` lines for SDL window create, `SetAllowUserResizing`,
  `SetClientSize`, `EnterFullScreen`/`ExitFullScreen`; `MGG_Vulkan.cpp` logs adapter
  modes/current, output change, swapchain create/apply/skip and scaled viewport changes.
* Caveat: `MGG_GraphicsDevice_GetBackBufferData` still interprets `x/y/width/height` in the
  physical image coordinates; Stardew 1.6.15 never calls it (no `GetBackBufferData` references in
  the decompiled game).

**Compat (`native/monogame-compat/patches/monogame-stardew-compat.patch`):**

* New `Platform/Native/SwitchDisplay.cs` (`#if STARDEWMAPI_NX`): logical size =
  `GraphicsAdapter.DefaultAdapter.CurrentDisplayMode` (1920x1080) with 1920x1080 fallback; output
  defaults to **1280x720**; `SetRequestedSize(w,h)` maps `>=1920x1080` to Full HD (logical size)
  and everything else to 1280x720; `ApplyOutputResolution(GraphicsDevice)` calls the new P/Invoke.
* `Platform/Native/Graphics.Interop.cs`: P/Invoke `MGG_GraphicsDevice_SetOutputResolution`.
* `Platform/Native/GraphicsDevice.Native.cs`: calls `SwitchDisplay.ApplyOutputResolution(this)` in
  `PlatformInitialize()` and in `OnPresentationChanged()` before every
  `MGG.GraphicsDevice_ResizeSwapchain`.
* `GraphicsDeviceManager.cs`: under `STARDEWMAPI_NX`, `PreferredBackBufferWidth/Height` getters
  always return the logical 1920x1080 (so Stardew's `Window_ClientSizeChanged`, fullscreen
  `localMultiplayerWindow`, `toggleNonBorderlessWindowedFullscreen`, etc. stay at 1920x1080);
  setters record the requested output pair (`_switchRequestedWidth/Height`);
  `PreparePresentationParameters()` calls `SwitchDisplay.SetRequestedSize(...)` and forces
  `PresentationParameters.BackBufferWidth/Height` to the logical size. `ApplyChanges()` ->
  `GraphicsDevice.Reset()` -> native `OnPresentationChanged()` applies the output and resizes the
  swapchain when the output changed.
* `Platform/Native/GameWindow.Native.cs`: `AllowUserResizing` returns false and ignores sets on
  Switch (stops the Windowed+HD snap-back where `SetWindowSize` copied `ClientBounds` into
  `PreferredBackBuffer*`); `ClientBounds` returns logical size in windowed mode and the physical
  output size in fullscreen mode (Stardew's borderless `toggleFullscreen()` copies
  `ClientBounds.Width/Height` into `PreferredBackBuffer*` right after `ApplyChanges()`, so the
  selected output is preserved); `ClientResize` ignores SDL resize events on Switch (fullscreen
  transitions and dock changes must not overwrite the logical size or recreate the swapchain);
  `OnPresentationChanged()` keeps the v1 logical 1920x1080 client size / SDL window.
* `Graphics/DisplayModeCollection.cs`: reverses the sorted mode list under `STARDEWMAPI_NX`
  (`[1920x1080, 1280x720]`), because Stardew's `Options.setToDefaults()` uses
  `SupportedDisplayModes.Last()` as `preferredResolutionX/Y` and the dropdown lists the collection
  in order. Fresh profiles and windowed/borderless boots therefore default to 1280x720, while both
  modes stay in the list and `changeDropDownOption(6)` can select Full HD (it parses the option
  string `"1920 x 1080"`/`"1280 x 720"`, so the order does not matter).
* `sdl2-vulkan.patch`: unchanged from current repo (v1 hook/desk changes kept).

**Why not scale the game's logical sizes instead:** UI/world proportions are derived from
`window / zoomLevel` and `desiredUIScale` (sections 1.1-1.2); keeping logical at 1920x1080 keeps
the official-console layout in every mode and makes Windowed/Fullscreen/Fullscreen+HD visually
identical. The only remaining difference between 720p and Full HD output is the final composite
target, swapchain/depth memory, scan-out and VI scaling.

### 9.3 Builds and artifacts (scratch, toolchain `stardewmapi-nx-toolchain:20260219-rel3`)

Replace in repo (diffs vs current repo in `hw-display\out\diffs\`):
`native/mgruntime/patches/monogame-switch.patch` (19,539 B,
`9781e7a4a71ef955e288b2c35192d9bab5e7d4035cc1dec2a668fb2d05159cdc`),
`native/monogame-compat/patches/monogame-stardew-compat.patch` (59,117 B,
`411f6cb6b9a7762d5ec759af5de11ca467c3dd9214c4de3219e789b854ea4166`);
`sdl2-vulkan.patch` is identical to repo (18,181 B,
`fbe51a108c50486850816be2de82a90c1cf3c31579a84795376c3de255109e0f`).

| Artifact | Bytes | SHA-256 |
| --- | ---: | --- |
| `out/libmgruntime.a` | 10,406,784 | `67fbed767b1a4bbc187f87b50bb1a18eaefd5db6ec65e2e8cecb5d8b4c2a4610` |
| `out/libSDL2.a` | 9,507,956 | `25b56c3cc0934263f8861f7b1fdb37a13232cab181ac68459294ad7ba8203fdb` |
| `out/libFAudio.a` | 1,771,018 | `5ce9607cc69140e201fea22332c5c2e637a9cb698a08920c3b5822165804e88b` (same as repo) |
| `out/MonoGame.Framework.dll` | 768,000 | `b294607dceb2160f67efd86df9aed846039443696d7fad65fcf2c0a461119d83` |
| `out/mg-smoke2.nro` | 77,732,148 | `7b146f55bea6714697f84329fce8638c8ec5d5ec10f8622a430996058b927c10` |
| `out/StardewMAPI-nx-display-v2.nro` | 234,919,632 | `435383e65465108b7da385fdbf70770a24314615741e0bbf53f58bbcd5d77c56` |

Build checks: new `monogame-switch.patch` + repo `monogame-buffer-sync.patch`,
`monogame-vma-errors.patch`, `monogame-faudio-xact.patch` apply with 0 rejects;
`mgruntime/build.sh` builds libmgruntime (156 exported API symbols, includes
`MGG_GraphicsDevice_SetOutputResolution`) and `mg-smoke2.nro`; compat `build.sh` re-stages with 0
rejects and builds 0 errors / 29 unique warnings (upstream baseline 29). NRO pipeline:
`stage_patch.sh --clean` with the new compat DLL and the v5 `ContentReaders.dll` (native-stubs
policy keeps mgruntime P/Invokes real; new symbol not stubbed), `stage_aot.sh` (72 trimmed
modules, 235,612/236,408 methods, 0 failures, ILLink 0 errors), `stage_link.sh --clean` with the
rebuilt libs/include and current repo launcher (`src/native`, includes `switch_saves.c`).

### 9.4 NeXium verification matrix (patched Dynarmic, 50 s boots, isolated `nexium-nro` data root)

Every run: `mg-display: native adapter current=1920x1080 modes=2`, `mode[0]=1920x1080`,
`mode[1]=1280x720`; `presented=900` at 60 Hz after the title loop; **0 error lines**; no
`ErrorLogs/`. Logs: `out\logs\matrix-summary.txt`, `nexium-v2-*.log`, `launcher-v2-*.log`.

| Combo (startup `windowMode`, saved `fullscreenResolution`) | IGBP / ZCULL | Key `mg-display` evidence | Result |
| --- | --- | --- | --- |
| Windowed (`1`, old SD 1920x1080) | 1280x720 x3 buffers, ZCULL 1280x720 | `ResizeSwapchain apply logical=1920x1080 output=1280x720`; `swapchain extent=1280x720 logical=1920x1080 output_req=1280x720`; `viewport logical=1920x1080 physical=1280x720 scale=0.6667`; startup prefs rewritten to `fullscreenResolution 1280x720` | OK, default 720p |
| Borderless (`0`, 1920x1080 old prefs) | 1280x720 x3, ZCULL 1280x720 | same 720p output + logical 1920x1080; `EnterFullScreen(desktop) -> window=1920x1080`; prefs rewritten to 1280x720 | OK, default 720p |
| Fullscreen (`2`, 1280x720) - the broken combo | 1280x720 x3, ZCULL 1280x720 | initial 720p output; `logical=1920x1080 output=1280x720`; `viewport logical=1920x1080 physical=1280x720 scale=0.6667`; `EnterFullScreen(exclusive) -> window=1920x1080`; no 1280 logical pp anywhere | OK, fixed |
| Fullscreen (`2`, 1920x1080) - Full HD | 1920x1080 x3, ZCULL 1920x1080 | live switch: `setOutputResolution output=1920x1080 logical=1920x1080 swapchain=created` -> `ResizeSwapchain apply logical=1920x1080 output=1920x1080` -> `swapchain extent=1920x1080 logical=1920x1080`; `EnterFullScreen(exclusive)` | OK, Full HD preserved |

`mg-smoke2` (`out/mg-smoke2.nro`) in NeXium: `Initialize: backbuffer 1280x720`, 300 frames,
`PASSED managed Main end rc=0`, NeXium `mw3d draws=600`, `clears=301`, 0 errors. Its
`ResizeSwapchain apply logical=1280x720 output=0x0` -> extent 1280x720 (no output override, no
scaling) - unchanged behavior.

### 9.5 `startup_preferences` behavior

* Fresh profile (`windowMode` default 0 = borderless) and old windowed/borderless prefs
  (`windowMode` 0/1, old `fullscreenResolution` 1920x1080) boot at **1280x720 output** with
  1920x1080 logical layout. The first title update saves `fullscreenResolutionX/Y = 1280x720`
  (`Options.setWindowedOption` saves `preferredResolutionX/Y`, which now defaults to 1280x720 from
  `SupportedDisplayModes.Last()`). The user's old SD file (`windowMode=1`,
  `fullscreenResolution 1920x1080`) is therefore auto-healed; no reset is needed.
* Old exclusive-fullscreen prefs (`windowMode=2`, `fullscreenResolution 1920x1080`) apply the
  saved resolution at boot (1920x1080 output = Full HD), preserving an explicit Full HD choice.
  Selecting `1280 x 720` in Options -> Fullscreen resolution (the resolution dropdown is enabled
  in non-borderless Fullscreen) saves 1280x720 and applies 1280x720 output in the same session
  (the 1280->1920 live recreation is exercised in 9.4; the reverse uses the same path).
  Windowed/Borderless modes always default to 1280x720. There is no persisted migration marker, so
  an old profile that last saved exclusive fullscreen at 1920x1080 stays Full HD until changed
  in-game; only fresh or windowed/borderless profiles are auto-720p. `clientOptions` inside
  `startup_preferences` is not read at title boot; `default_options` is only read by
  `loadForNewGame`/SaveGame.

### 9.6 Performance guidance

The official proportions require Stardew's `screen`, `uiScreen`, lightmap and 3D render targets to
be 1920x1080 logical pixels in **both** output modes (the game derives UI scale and zoom from the
window size; changing that would need game-side `uiScale`/`zoomLevel` changes). 1280x720 output
therefore saves the final composite pass target (0.44x pixels), backbuffer/swapchain/depth memory
(ZCULL depth 65504 B vs 65760 B), present/scan-out bandwidth and the VI layer scale (1:1 on the
1280x720 handheld panel); it does **not** cut world/UI scene render cost. Recommendation:
handheld = default 1280x720 output; Full HD = optional for docked/quality. Do not claim a large
FPS win from the swapchain size alone.

### 9.7 Hardware test checklist (v2; supersedes section 7's swapchain expectation)

1. Copy `hw-display\out\StardewMAPI-nx-display-v2.nro` (or the coordinator's unified NRO relinked
   with `out\libmgruntime.a` + `out\MonoGame.Framework.dll`) to the SD card; boot handheld
   1280x720.
2. Expected: title screen/in-game UI and world at 1920x1080 proportions (as v1), image fills the
   screen. Default output is 1280x720 - `launcher.log` should show `mg-display: native swapchain
   extent=1280x720 logical=1920x1080 output_req=1280x720`, `mg-display: native viewport
   logical=1920x1080 physical=1280x720 scale=0.6667`, `ZCULL depth 1280x720` and IGBP buffers
   1280x720. No `ErrorLogs/`.
3. Graphics -> Windowed mode -> Fullscreen mode (exclusive): toggle must keep 1920x1080
   proportions and full-screen fill (this was the broken Fullscreen+HD combo). Graphics ->
   Fullscreen -> Full HD (`1920 x 1080`): `mg-display: native swapchain extent=1920x1080
   logical=1920x1080` + ZCULL 1920x1080; `1280 x 720` switches back to 1280x720 output. Both
   options must be present in the resolution dropdown (order `1920 x 1080`, `1280 x 720`).
4. Windowed vs Borderless/Fullscreen should look identical apart from the selected output
   resolution; toggling should not shrink/letterbox or change UI scale.
5. `startup_preferences` (old SD file windowMode=1) is rewritten to `fullscreenResolution 1280x720`
   on first title update; no reset required.

### 9.8 Notes / caveats

* The `sdl2-vulkan.patch` rebuild produced a byte-different but functionally identical
  `libSDL2.a` (same 9,507,956 B; SDL configure/make is not bit-reproducible). `libFAudio.a`
  matches the repo hash.
* v1's transient first-frame swapchain behavior is gone for the default path: the initial swapchain
  is created directly at 1280x720 because `SwitchDisplay.ApplyOutputResolution()` runs before the
  first `ResizeSwapchain`. The Fullscreen+Full HD boot still starts at 720p from GameRunner's
  initial 1280x720 request and switches to 1920x1080 once TitleMenu applies the saved Full HD
  preference (one live swapchain recreation, logged).
* The game window's SDL/NWindow size remains the 1920x1080 logical virtual display in every mode;
  only the Vulkan swapchain images are 1280x720 (verified working on NeXium with IGBP 1280x720
  buffers and, in v1, already accepted by hardware for Fullscreen+HD). Hardware visual check is
  still pending.

### 9.9 v3 follow-up (2026-12-22)

Docked/handheld automatic output selection (docked -> 1920x1080, handheld -> 1280x720, explicit
Full HD request preserved), runtime dock/undock polling + swapchain recreate, and the
`ClientBounds`/`OUT_OF_DATE` fixes are in `docs/research/docked-display.md` (branch
`work/docked-display`). Section 9.4's matrix remains valid for the v2 libs/DLL; v3 changes the
docked default output from 720p to 1080p and adds `mg-display: compat ...` diagnostics.
