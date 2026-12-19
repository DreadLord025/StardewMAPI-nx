# Research: porting MonoGame DesktopVK (Vulkan) to Nintendo Switch homebrew

Date: 2026-12-19
Author: research subagent (Tier C)
Scope: MonoGame 3.8.5+ DesktopVK layout and native ABI; Switch homebrew Vulkan (Mesa NVK,
`VK_NN_vi_surface`); devkitPro portlibs; terrabuilder-nx reference; recommended stack,
obstacles, and DesktopGL fallback comparison for rendering PC Stardew Valley under Mono
AOT with offline-baked SMAPI mods.

Status of evidence: all upstream files cited below were read on 2026-12-19 from the
revisions named. Two prebuilt `libvulkan.a` archives were downloaded and symbol-checked
locally (see §2.5). Several items are marked **unverified** and listed in §7.

---

## 0. Bottom line

* **MonoGame DesktopVK is a good structural fit for a static-link homebrew port.** In
  3.8.5+ the Vulkan renderer is a C++17 native runtime, `mgruntime`
  (`libmgruntime.so` / `mgruntime.dll`), behind a thin netstandard2.1, AOT-annotated C#
  layer (`MonoGame.Framework.Native.csproj`). The managed layer has no reflection/JIT
  dependency; it only P/Invokes `"mgruntime"`. The native layer is already SDL2 + Vulkan
  + FAudio and its premake script already knows `arm64`.
* **The Vulkan side is not the hard part; the platform glue is.** MonoGame calls
  `volkInitialize()` (which `dlopen`s a Vulkan loader — impossible on Horizon), obtains
  instance extensions and the surface through `SDL_Vulkan_*` (devkitPro's Switch SDL2
  2.28.5 driver is EGL/GLES-only and has no Vulkan path), and P/Invokes a shared library
  named `mgruntime` (Horizon has no `dlopen`; mono-nx resolves P/Invoke through a static
  symbol table, `dlshim`). Each of these needs a small, well-bounded patch or shim.
* **Switch NVK with real WSI exists and works.** `danfromtico/mesa-switch` (Mesa 26.3.1)
  implements `VK_NN_vi_surface` in `src/vulkan/wsi/wsi_common_switch.c` over libnx
  `NWindow`, zero-copy, FIFO + IMMEDIATE. Both `jhuz0/nvk-switch` (Mesa 25.0.7, 27 MB
  archive) and `kkozhelin/turbo-switch-vulkan` (Mesa 26.2.3, 123 MB archive) contain
  `wsi_switch_*`, `vkCreateViSurfaceNN` and `nwindowQueueBuffer` (verified with
  `strings`/`nm`, §2.5). NVK is experimental on GM20B and has a real runtime shader
  compile cost (NAK); MonoGame precompiles SPIR-V offline, so only NAK's NIR→SM50 compile
  happens at pipeline creation (~7 ms per pipeline in turbo's benchmark).
* **Recommended stack:** MonoGame `v3.8.6.1` (or `v3.8.7-preview.1`) native runtime
  rebuilt as a static `libmgruntime.a` with devkitA64 + fork of `switch-sdl2` 2.28.5
  with a small Vulkan shim + FAudio (static, SDL2 backend, terrabuilder's audio hacks) +
  NVK `libvulkan.a` from `mesa-switch`/`turbo-switch-vulkan` + mono-nx `dlshim` entry
  `"mgruntime"`. Details in §5.
* **DesktopGL fallback is materially easier** (roughly one third of the native porting
  effort): no NVK, no VI WSI, no Vulkan SDL patch, no shader-profile conversion, and it
  can reuse the game's own `MonoGame.Framework.dll`. Its risks are Mesa NVC0 desktop-GL
  EGL via SDL2's GLES-shaped Switch driver and GL performance. See §6–§7.

---

## 1. MonoGame DesktopVK (3.8.5 and later)

### 1.1 Versions

GitHub releases (tags, `MonoGame/MonoGame`):

| Tag | Published |
|---|---|
| `v3.8.5` | 2026-07-15 |
| `v3.8.6` | 2026-10-07 |
| `v3.8.6.1` | 2026-11-04 |
| `v3.8.7-preview.1` | 2026-12-05 |

The 3.8.3 changelog already says "Vulkan in preview" and "Preliminary scaffolding for
new Native platform"; the 3.8.5 release notes announce the new **DesktopVK** target
("uses SDL2, Vulkan, and FAudio"; "code that was originally developed for Google Stadia
and adapted to our new native backend graphics API") and the NuGet split:
`MonoGame.Framework.Native` + `MonoGame.Runtime.{Linux,Mac,Windows}.Vulkan`.

`develop` (2026-12-17) restructures slightly (browser-wasm runtime, `src/NuGetPackages`)
but the native runtime and `MonoGame.Framework.Native.csproj` are still present. Pin a
tag (`v3.8.6.1`), not `develop`.

### 1.2 Source layout (v3.8.6.1)

```
MonoGame.Framework/
  MonoGame.Framework.Native.csproj      netstandard2.1, LangVersion 12, DefineConstants NATIVE,
                                        IsAotCompatible=true, PackageId MonoGame.Framework.Native
  Platform/Native/*.cs                  C# surface for DesktopVK (P/Invoke -> "mgruntime")
  Platform/SDL/*.cs                     shared SDL2 window/platform code (DesktopGL binding)
  Platform/Graphics/*                   shared graphics core (Effect, Shader, states...)
native/monogame/
  premake5.lua                          builds mgruntime (desktopvk / desktopgl4 / windowsdx)
  include/api_MG[G|P|M|A|I].h           generated C ABI headers (CTypes generator)
  common/                               MGI, MGM, MG_Asset, MG_Storage, mg_audio, mg_hash, mg_library, minimp3, minivorbis
  sdl/MGP_sdl.cpp                       platform/window/input/event layer over SDL2
  vulkan/MGG_Vulkan.cpp                 full Vulkan renderer (198 KB), + *.vk.mgfxo.h stock-effect bytecode
  faudio/MGA_faudio.cpp                 FAudio wrapper (mastering/submix/source voices, F3DAudio)
  opengl/MGG_OpenGL.cpp, OpenGLContext.*   DesktopGL4 native renderer
  directx12/                            WindowsDX12 (Windows/Xbox only)
  xaudio/                               Windows/Xbox audio
  external/{sdl2,faudio,vulkan-headers,volk,vma}   submodules
Tests/MonoGame.Tests.DesktopVK.csproj   test runner (shows expected mgruntime output paths)
src/NuGetPackages/MonoGame.Runtime.{Linux,Mac,Windows}.Vulkan/   runtime asset packaging
Tools/MonoGame.Effect.Compiler/Effect/ShaderProfile.Vulkan.cs    MGFX Vulkan shader profile
build/BuildShaders/BuildShadersVulkanTask.cs                     builds stock *.vk.mgfxo.h
```

There is **no** `MonoGame.Framework.DesktopVK.csproj`; DesktopVK = `MonoGame.Framework.Native.csproj`
+ `libmgruntime`/`mgruntime.dll` built by `native/monogame/premake5.lua` (project `desktopvk`).
`Platform/Native/Graphics.Interop.cs` declares the C ABI under namespace
`MonoGame.Interop`; `Platform/Native/Platform.Interop.cs:236` defines
`public const string MonoGameNativeDLL = "mgruntime";` — every P/Invoke in the platform is
`[DllImport("mgruntime", EntryPoint = "MGP_*" | "MGG_*" | "MGM_*" | "MGA_*")]`.

### 1.3 Native runtime build (`premake5.lua`)

* `common(project)` → `kind "SharedLib"`, output name `mgruntime`, C++17, `DLL_EXPORT`,
  output `Artifacts/native/mgruntime/<project>/<system>/<arch>/<cfg>/`.
  `newoption "mg-arch"` accepts `x64` or `arm64`; non-Windows path includes the arch
  directory (`.../linux/arm64/Release/libmgruntime.so`), and
  `src/NuGetPackages/MonoGame.Runtime.Linux.Vulkan/MonoGame.Runtime.Linux.Vulkan.csproj`
  already lists `runtimes/linux-arm64/native/libmgruntime.so`. **There is no Switch OS
  target**, but nothing in the layout prevents adding one.
* `desktopvk` = `common` + `sdl2()` (`MG_SDL2`, `external/sdl2/sdl/include`, static
  `libSDL2.a`) + `vulkan()` (`MG_VULKAN`, `external/vulkan-headers`, `volk`, `vma`) +
  `faudio()` (`MG_FAUDIO`, `external/faudio/include`, static `libFAudio.a`).
* `desktopgl4` = `common` + `sdl2()` + `opengl()` + `faudio()` (C++ native OpenGL
  renderer; not the managed DesktopGL target).
* `windowsdx` = `common` + `sdl2()` + `directx12()` + `xaudio()`.
* External dependencies are git submodules and must be fetched with
  `git submodule update --init --recursive` (SDL2, FAudio, volk, VMA, Vulkan-Headers).

For Switch the practical approach is a small Makefile/CMake/Meson target (or a premake
custom system) compiling `common/*.cpp`, `sdl/MGP_sdl.cpp`, `vulkan/MGG_Vulkan.cpp`,
`faudio/MGA_faudio.cpp` with devkitA64 and producing a **static** `libmgruntime.a`.

### 1.4 What the Vulkan backend expects from the driver

From `native/monogame/vulkan/MGG_Vulkan.cpp`:

* **Bootstrap:** `volkInitialize()` (line 785) — on Linux this `dlopen`s `libvulkan.so.1`
  and resolves the loader; `volkLoadInstance(instance)` (line 937). `app_info.apiVersion =
  VK_API_VERSION_1_0` (line 797). Extensions gathered via
  `SDL_Vulkan_GetInstanceExtensions(nullptr, ...)` (line 831) — note `window == NULL`.
  Optional instance ext: `VK_KHR_get_physical_device_properties2`, `VK_EXT_debug_utils`
  (debug only, plus validation layers if present). No portability enumeration.
* **Device:** requires `VK_KHR_swapchain` (hard failure, lines 1370-1375). Optional, probed
  and enabled when present: `VK_EXT_scalar_block_layout`, `VK_EXT_custom_border_color`,
  `VK_GOOGLE_hlsl_functionality1`, `VK_GOOGLE_user_type` (lines 1351-1439). Features
  enabled if supported: `sampleRateShading`, `occlusionQueryPrecise`, `samplerAnisotropy`.
  One graphics queue (first queue family with `VK_QUEUE_GRAPHICS_BIT`, lines 1313-1336).
* **Rendering:** classic `VkRenderPass`/`VkFramebuffer` and `vkCreateGraphicsPipelines`
  (no dynamic rendering / synchronization2), `vkQueueSubmit` + binary semaphores + fences,
  `VkPipelineCache` created at device init (line ~1479, in-memory).
* **Surface/swapchain (lines 1742-2160):** creates the surface with
  `SDL_Vulkan_CreateSurface(sdl_window, device->instance, &device->surface)` (line 1771).
  Queries `vkGetPhysicalDeviceSurfaceCapabilitiesKHR`; clamps requested extent to
  `[minImageExtent, maxImageExtent]`; treats `maxImageExtent == 0` as minimized.
  `minImageCount = max(2, caps.minImageCount)`, `imageUsage =
  COLOR_ATTACHMENT|TRANSFER_DST|TRANSFER_SRC`, `imageSharingMode = EXCLUSIVE`,
  `preTransform = caps.currentTransform`, `compositeAlpha = OPAQUE`,
  `clipped = TRUE` (lines 1935-1953). Present mode: FIFO by default, IMMEDIATE when
  `syncInterval == 0` and driver offers it (lines 1911-1933). Surface format must be
  `VK_COLOR_SPACE_SRGB_NONLINEAR_KHR`; requests RGBA8 UNORM and falls back to BGRA8
  UNORM (and sRGB variants) only if the exact `vkColor` is absent (lines 1838-1884). It
  does **not** accept an arbitrary driver format (e.g. a 10-bit or RGB565 surface would
  fail with "Requested swapchain format was unsupported"). Depth formats:
  D16_UNORM, D32_SFLOAT_S8_UINT, D24_UNORM_S8_UINT (lines 616-626).
* **Frames:** swapchain images are wrapped into `MGG_Swapchain` entries; a per-frame
  uniform buffer of 32 MB is created lazily (`MGVK_Buffer_Create(..., 32*1024*1024, true)`,
  line 2291). Acquire is `vkAcquireNextImageKHR(..., UINT64_MAX, frame.imageAcquiredSemaphore,
  VK_NULL_HANDLE, &frame.image_index)` (line 2262) inside `MGVK_TryAcquireSwap`, called
  from `MGVK_PrepareFrame` at the end of `MGG_GraphicsDevice_Present`; `VK_CHECK_RESULT`
  logs and `assert`s on any failure. Present (lines 2614-2726) submits and calls
  `vkQueuePresentKHR`; `VK_ERROR_OUT_OF_DATE_KHR` triggers
  `MGVK_RecreateSwapChain(device)` (which reuses `device->window` and current size);
  `VK_SUBOPTIMAL_KHR` is ignored; any other result hits `VK_CHECK_RESULT`.
  `vkQueueSubmit`'s result is overwritten before being checked (line 2651/2659) — a
  latent bug worth knowing when debugging NVK submit failures.
* **Threading:** descriptors, transfer pool and frame state are mutex-protected; a
  transfer command pool exists for uploads (`transferPool`, `MGVK_CleanupPendingTransfers`).
  Upstream issue #9002 notes "Loading Texture/RenderTarget/Shader from thread is not
  supported" in DesktopVK — relevant because Stardew/SMAPI may load assets on worker threads.

### 1.5 Shaders / MGFX

* `Tools/MonoGame.Effect.Compiler/Effect/ShaderProfile.Vulkan.cs`: profile name
  `"Vulkan"`, id `80`, requires `vs_6_0` / `ps_6_0`, invokes **DXC** (`-spirv`) at compile
  time and parses SPIR-V reflection into the MonoGame effect header. `mgfxc <in.fx>
  <out> /Profile:Vulkan` produces a `.mgfxo` whose layout is: uniform/slot counts, texture
  slot types, a `VkDescriptorSetLayoutBinding[]` array, then SPIR-V. Stock effects
  (`SpriteEffect`, `BasicEffect`, `AlphaTestEffect`, `DualTextureEffect`,
  `EnvironmentMapEffect`, `SkinnedEffect`) are compiled to `native/monogame/vulkan/*.vk.mgfxo.h`
  and embedded in `mgruntime` at build time (`build/BuildShaders/BuildShadersVulkanTask.cs`;
  `EffectResource.Native.cs` calls `MGG_EffectResource_GetBytecode(name)`).
* At runtime `MGG_Shader_Create` (line ~5680) parses that header and calls
  `vkCreateShaderModule` on the embedded SPIR-V. **No shader compiler exists in the
  runtime**; the only GPU-driver-side compile is NVK/NAK's NIR→SM50 at
  `vkCreateGraphicsPipelines`.
* Consequence for Stardew: MonoGame stock effects work out of the box in the Native build,
  but **any game- or mod-supplied `Effect` XNB compiled for the DesktopGL (OpenGL/GLSL)
  profile cannot be used by DesktopVK** — effects must be recompiled with the Vulkan
  profile from `.fx` source (or already-Vulkan bytecode supplied). Whether Stardew 1.6.15
  ships custom effects is **unverified** (§7).

### 1.6 Platform layer (`MGP_sdl.cpp`) and FAudio (`MGA_faudio.cpp`)

* `MGP_Platform_Create` calls `SDL_Init(SDL_INIT_VIDEO|SDL_INIT_JOYSTICK|SDL_INIT_GAMECONTROLLER|SDL_INIT_HAPTIC)`
  (lines 212-224), `SDL_DisableScreenSaver`, sets hints `SDL_VIDEO_MINIMIZE_ON_FOCUS_LOSS=0`
  and `SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS=1`, and forces `Synchronous` run behavior.
* Window creation: `MGP_Window_Create` → `SDL_CreateWindow(title, UNDEFINED, UNDEFINED,
  w, h, SDL_WINDOW_HIDDEN | SDL_WINDOW_VULKAN)` (lines 791-833; `SDL_WINDOW_VULKAN` at 797,
  `SDL_CreateWindow` at 833). Display enumeration uses `SDL_GetNumDisplayModes`,
  `SDL_GetDesktopDisplayMode`, `SDL_GetClosestDisplayMode`; fullscreen uses
  `SDL_SetWindowFullscreen` / `SDL_SetWindowDisplayMode`; cursor creation uses
  `SDL_CreateSystemCursor` / `SDL_CreateColorCursor` / `SDL_LoadBMP_RW`; input is SDL
  events (`SDL_PollEvent`) including game controller open/rumble (`SDL_GameController*`),
  text input, mouse warp, `SDL_ShowMessageBox`.
* `MGP_Platform_GetPlatform()` returns `DesktopVK` when compiled with `MG_VULKAN`;
  `MGP_Window_GetNativeHandle` returns the `SDL_Window*` which `MGG_Vulkan.cpp` treats as
  `SDL_Window*` in `SDL_Vulkan_CreateSurface`.
* `MGP_Platform_MakePath` is a plain string join using `MG_PATH_SEPARATOR`; no
  `SDL_GetBasePath`/`SDL_GetPrefPath` (and devkitPro's switch-sdl2 is configured
  `--disable-filesystem` anyway).
* FAudio wrapper: `FAudio_SetDebugConfiguration`, `FAudio_CreateMasteringVoice` (line 128),
  `FAudio_CreateSubmixVoice` (164), `FAudio_CreateSourceVoice` (504, 577), streaming
  `MGM_Song_*` / `MGM_AudioDecoder_*` (minimp3/minivorbis) — it expects a **working FAudio
  platform backend**. On non-Windows FAudio uses its SDL2 backend (`FAudio_platform_sdl2.c`);
  there is no libnx/audren backend in FAudio and no FAudio package in devkitPro portlibs
  (see §3). terrabuilder builds FAudio statically with the devkitPro `Switch.cmake`
  toolchain and SDL2 (`-DBUILD_SDL3=OFF`) — the same recipe applies here.
* Portability hazards in `native/monogame/common/MG_Storage.cpp`: the POSIX branch
  includes `<sys/statvfs.h>`, `<dirent.h>`, `<unistd.h>`, **`<fts.h>` and `<ftw.h>`** and
  uses `opendir/readdir/closedir`, `stat`, `statvfs`. Newlib has no `fts.h`/`ftw.h`; those
  includes and any `fts_*` usage must be guarded for `__SWITCH__`. `mg_library.cpp` is
  Windows-only guarded (`#if defined(_WIN32)`) with a GNUC constructor/destructor branch.
  `MGM.cpp` uses `<thread>`, `<mutex>`, `<chrono>`, `<atomic>` (libnx pthreads are fine).

---

## 2. Switch homebrew Vulkan (NVK, `VK_NN_vi_surface` WSI)

### 2.1 `danfromtico/mesa-switch`

* Repo: <https://github.com/danfromtico/mesa-switch> (branch `main`, HEAD `4a04094393`,
  2026-12-02; based on **Mesa 26.3.1**). README: native EGL, OpenGL/GLES, and Vulkan
  (NVK) on Tegra X1 GM20B through Mesa Nouveau.
* `src/nouveau/horizon/` is a Horizon GPU backend written directly against libnx
  (`nouveau_horizon_{device,memory,vm,channel,gm20b,runtime}.c`, depends only on `-lnx`).
  No external `switch-libdrm_nouveau` and no patched libnx ABI needed for the mesa-switch
  stack. NVK is built **loaderless**: the app links `libvulkan.a` directly.
* Build entry points:
  * `./build-switch.sh` — NVK only, Docker (`Docker.rust`), emits static archives under
    `builddir-switch` (`libnvk.a`, `libvulkan.a`, `libnak.a`, `libnak_rs.a`, `libnil.a`,
    `libnouveau_mme.a`, `libnouveau_ws.a`, `libvulkan_util.a`, `libnir.a`, `libcompiler.a`,
    `libvtn.a`, `libxmlconfig.a`, `libnouveau_horizon.a`, etc.). Installs Nouveau headers
    to `portlibs/switch/include`, stubs `libdl.a`/`librt.a`/`libutil.a`, builds host
    `mesa_clc` and `vtn_bindgen2`, then meson cross-build with `-Dvulkan-drivers=nouveau
    -Dgallium-drivers=nouveau -Dplatforms=switch -Dllvm=disabled -Dshader-cache=true`.
  * `./build-unified.sh` — one SDK with static `libEGL.a libGL.a libGLESv1_CM.a
    libGLESv2.a libGL.a libglapi.a libvulkan.a`, Khronos headers incl. `vulkan/vulkan_vi.h`,
    pkg-config (`gl.pc`, `glesv2.pc`, `vulkan.pc`, ...) and CMake packages
    (`OpenGL::GL/EGL/GLES*`, `Vulkan::Headers`, `Vulkan::Vulkan`), ZIP in `dist/`.
    Currently **requires MSYS2** ("This unified NVK build currently requires the checked
    MSYS2 toolchain", script lines 21-28) and supports desktop GL, GLES, EGL (NVC0 default,
    Zink optional via `MESA_SWITCH_GL_DRIVER=zink`) alongside NVK in one process.
  * `./build-opengl.sh` — EGL/GL/GLES only.
  * Requirements: devkitA64 + libnx, libelf, expat, zlib, zstd, Meson, Ninja, Rust with
    `aarch64-unknown-linux-gnu` std (all inside `Docker.rust` for `build-switch.sh`).
* Platform limits (docs/switch-opengl.rst and README): no POSIX fd / DMA-BUF sharing;
  NVK does not expose `VK_KHR_external_memory_fd`, `VK_EXT_external_memory_dma_buf`,
  `VK_EXT_map_memory_placed`; EGL not Khronos-conformant yet; GPU completion "fails
  closed".

### 2.2 `VK_NN_vi_surface` WSI in mesa-switch

`src/vulkan/wsi/wsi_common_switch.c` (43 KB) is the reference implementation:

* Surface creation: `wsi_CreateViSurfaceNN(instance, pCreateInfo, alloc, pSurface)`
  (tail of file) allocates `VkIcdSurfaceVi { base.platform = VK_ICD_WSI_PLATFORM_VI;
  window = pCreateInfo->window; }`. `pCreateInfo->window` is a `NWindow*`
  (`nwindowGetDefault()`). Extension name: `VK_NN_vi_surface` (`VK_NN_VI_SURFACE_EXTENSION_NAME`),
  plus `VK_KHR_surface`; app must compile with `VK_USE_PLATFORM_VI_NN` (headers:
  `vulkan/vulkan.h` + `vulkan/vulkan_vi.h`; available in Mesa's SDK and in
  `nvk-switch` release `include/`).
* `wsi_switch_init_wsi` registers the `VK_ICD_WSI_PLATFORM_VI` interface when the
  physical device initializes (called from `wsi_common.c:285`).
* Capabilities (lines 128-167): `minImageCount = maxImageCount = 3` (NWindow allows one
  dequeued slot; "Pin imageCount == minImageCount == 3 so Vulkan's imageCount -
  minImageCount + 1 acquire allowance is one"), `currentExtent` = `nwindowGetDimensions`,
  `minImageExtent = 1x1`, `maxImageExtent = maxImageDimension2D`, identity transform,
  1 array layer, composite alpha OPAQUE | PRE_MULTIPLIED, usage = `wsi_caps_get_image_usage()`
  (TRANSFER_SRC|SAMPLED|TRANSFER_DST|STORAGE|COLOR_ATTACHMENT|INPUT_ATTACHMENT).
* Formats: `VK_FORMAT_R8G8B8A8_UNORM` and `VK_FORMAT_B8G8R8A8_UNORM`, both with
  `VK_COLOR_SPACE_SRGB_NONLINEAR_KHR` — exactly what MonoGame asks for.
* Present modes: `VK_PRESENT_MODE_FIFO_KHR` and `VK_PRESENT_MODE_IMMEDIATE_KHR` only.
  Swap interval is set with `nwindowSetSwapInterval` (IMMEDIATE uses >= 3 buffers and
  interval 0).
* Swapchain images are dedicated block-linear `VkImage`s backed by libnx `NvMap`
  memory; `nvk_switch_get_scanout_layout()` feeds nvmap id / stride / block height /
  PTE kind into the `NvGraphicBuffer` registered with `nwindowConfigureBuffer`, so the
  compositor scans out the GPU-rendered image with **no CPU copy** (header comment lines
  5-17). `create_swapchain` calls `nwindowSetDimensions(nw, extent.width, extent.height)`.
* `acquire_next_image` (lines 821-873): dequeues through `bqDequeueBuffer`/`nwindow`
  internals with timeout semantics. A second concurrent acquire returns `VK_NOT_READY` /
  `VK_TIMEOUT`; failed/retired swapchains return `VK_ERROR_OUT_OF_DATE_KHR`;
  ownership ambiguity returns `VK_ERROR_SURFACE_LOST_KHR` and poisons the NWindow.
* `queue_present` (lines 908-958): gets the render-done native fence payload from the
  WSI `VkFence`, calls `nwindowQueueBuffer(nw, slot, &multifence)` so the compositor
  waits on GPU completion; falls back to host `WaitForFences` if no native fence payload.
* Mode changes (docked/undocked 720p↔1080p) are **not** delivered as a window resize
  event by this WSI; an app that cares must poll `appletGetOperationMode()` and recreate
  the swapchain.

### 2.3 Prebuilt NVK archives

| Project | Mesa | Contents | Link notes |
|---|---|---|---|
| `jhuz0/nvk-switch` release `nvk-switch-mesa-25.0.7-r1` | 25.0.7 (from `PalindromicBreadLoaf/nxvk` `switch-mesa-25.0.7`) | `libvulkan.a` 27,235,516 bytes; `include/vulkan/`; `exported-symbols.txt`; built workflow `.github/workflows/build-nvk.yml` | Loaderless glue exports `vkGetInstanceProcAddr`, `vk_icdGetInstanceProcAddr`, `vk_icdNegotiateLoaderICDInterfaceVersion`, `vk_icdGetPhysicalDeviceProcAddr`; sets `NVK_I_WANT_A_BROKEN_VULKAN_DRIVER=1` from a constructor (GM20B is not DIS/Turing+); bundles expat and newlib gap fills (`getuid`, `getegid`, `getgid`, `sysconf`, `posix_memalign`, `regcomp/regexec/regfree`, `getrandom`); README: "no extra link flags needed beyond what you already pass". Needs `libnouveau_codegen.a` (Mesa 25.x, Maxwell still routes through `nv50_ir`). |
| `kkozhelin/turbo-switch-vulkan` release `v2.0` (standard / redirect-alloc zips) | 26.2.3 (patched `danfromtico/mesa-switch`) | zip 27.7 MB → `lib/libvulkan.a` 123,225,474 bytes, `stubs/switch_elf_stubs.c`, `VALIDATION.json` | Link `-Wl,--start-group -L<dir>/lib -lvulkan -lexpat -lzstd -lz -lnx -lstdc++ -lm -Wl,--end-group`; compile `switch_elf_stubs.c` if `elf_begin/elf_end` (from `nv_cubin.c.o`) are undefined; Vulkan headers "devkitPro / Mesa 26.2.3". Exports `vkCreateViSurfaceNN`, `vkEnumerateInstanceLayerProperties`, `vkGetDeviceProcAddr`, `vkGetInstanceProcAddr`, `vk_icd*`. |

### 2.4 Verified symbols in the downloaded archives

Commands run (local temp copies, `nm`/`strings` from the shell):

```
curl -L -o libvulkan-25.0.7.a https://github.com/jhuz0/nvk-switch/releases/download/nvk-switch-mesa-25.0.7-r1/libvulkan.a
curl -L -o turbo-v2.0-standard.zip https://github.com/kkozhelin/turbo-switch-vulkan/releases/download/v2.0/turbo-switch-vulkan-v2.0-standard.zip
7z x turbo-v2.0-standard.zip
nm -g --defined-only libvulkan-25.0.7.a | grep -E 'vkGetInstanceProcAddr|vk_icdGetInstanceProcAddr|vk_icdNegotiate'
strings -a <archive> | grep -E 'VK_NN_vi_surface|wsi_CreateViSurfaceNN|wsi_switch_init_wsi|nwindowQueueBuffer|nvk_switch_get_scanout_layout'
nm -A libvulkan-25.0.7.a | grep -i 'ViSurface|GetDeviceProcAddr'
```

Findings:

* `nvk-switch` 25.0.7: strong (`T`) exports are only the loaderless entry points plus gap
  fills (15 symbols: `vkGetInstanceProcAddr`, `vk_icdGetInstanceProcAddr`,
  `vk_icdGetPhysicalDeviceProcAddr`, `vk_icdNegotiateLoaderICDInterfaceVersion`,
  `vk_common_GetDeviceProcAddr`, `getuid/geteuid/getegid/getgid/getrandom/posix_memalign/
  regcomp/regexec/regfree/sysconf`). `vkCreateViSurfaceNN` is present but **weak/local**
  (`w nvk_CreateViSurfaceNN`, `t wsi_CreateViSurfaceNN`) — reachable through
  `vkGetInstanceProcAddr(instance, "vkCreateViSurfaceNN")`, not as a direct link symbol.
  WSI code and `nwindowQueueBuffer` references are present. `NVK_I_WANT_A_BROKEN_VULKAN_DRIVER`
  string present.
* `turbo-switch-vulkan` 2.0: strong (`T`) exports include `vkCreateViSurfaceNN`,
  `vkGetDeviceProcAddr`, `vkEnumerateInstanceLayerProperties`, `vkGetInstanceProcAddr`,
  `vk_icdGetInstanceProcAddr`, `vk_icdNegotiateLoaderICDInterfaceVersion`; also
  `nvk_switch_get_scanout_layout`, `nwindowQueueBuffer`, `wsi_switch_init_wsi`.

### 2.5 Runtime cost of the driver shader compiler (NAK)

* mesa-switch's `build-switch.sh` builds `libnak.a` + `libnak_rs.a`; all shaders are
  compiled at `vkCreateGraphicsPipelines` (NVK has no offline SPIR-V→SM50 step exposed
  to apps; pipeline caches mitigate it).
* `turbo-switch-vulkan` README benchmark table (hardware: Switch V1, `op_mode=0`,
  CPU 1020 MHz, GPU 307.2 MHz, EMC 2133 MHz):
  * `shader_compile_cold_x4`: **28,225 µs stock** vs 26,775 µs turbo (≈ 7 ms per shader
    compile, 4 shaders, cold).
  * `gpu_shader_throughput_x256` (GPU timestamp): 8,924 µs stock vs 8,907 µs turbo.
  * Turbo's v10 notes say `nak` is built with `-C target-cpu=cortex-a57` and
    `opt_uniform_instrs` capped for Maxwell SM50/SM52/SM53 to cut compile time.
* Practical impact: MonoGame creates its stock-effect pipelines lazily as effects first
  render; expect a cluster of ~7 ms hitches per distinct pipeline (vertex+pixel+layout+
  blend/depth/raster state) on first use, and again after device recreation. Use
  `VkPipelineCache` persistence if start-up hitches matter; keep the set of distinct
  render states small.

### 2.6 Examples / prior art

* **`danfromtico/vulkan-triangle-test-switch`** (`TriangleTest.cpp`, `build.sh`,
  `triangle.vert/.frag`): the canonical example. Instance enables
  `VK_KHR_SURFACE_EXTENSION_NAME` + `VK_NN_VI_SURFACE_EXTENSION_NAME`, `apiVersion =
  VK_API_VERSION_1_0`; surface = `nwindowGetDefault()` → `VkViSurfaceCreateInfoNN` →
  `vkCreateViSurfaceNN`; picks a queue family supporting present; swapchain
  `minImageCount = max(2, caps.minImageCount)`, FIFO/IMMEDIATE; renders a triangle in
  one command buffer per frame. Build uses a Docker image `ticohq/switch-nvk-vulkan`,
  `pkg-config nvk-switch-vulkan`, `nacptool` + `elf2nro`.
* **`HayatoG/switch-nvk`**: independent NVK port with its own `wsi_common_switch.c`
  (docs `PLAN_WSI_NWINDOW.md`, `RESUME_NVK.md`), booted `nvk_vi_swapchain.nro` on
  hardware (present via `vkCreateViSurfaceNN` → `vkCreateSwapchainKHR` →
  `vkAcquireNextImageKHR` → clear → `vkQueuePresentKHR` → `nwindowQueueBuffer`).
  Confirms the same API flow and documents Dawn/wgpu `SurfaceSourceSwitchNWindow`.
* Other consumers of the same NVK archives: PPSSPP, Azahar, Dolphin (per `nvk-switch`
  README: `-DSWITCH_VULKAN_LIBRARY=` / `-DMESA_NVK_DIR=`), static-recomp ports
  `gerisson1996/gow-collection-nx`, `etonedemid/mirrorsedge-nx`, `Kaays/nfscarbon-nx`
  (all topic-tagged `nvk` + `vulkan`).
* nvk-switch smoke test output quoted in its README: device
  `NVIDIA Tegra X1 (NVK gm20b) api=1.3.305 vendor=0x10de`, full submit + readback PASS
  on V1 hardware.

---

## 3. devkitPro portlibs (switch) availability

From `devkitPro/pacman-packages` `switch/` (package names) and PKGBUILDs:

| Need | devkitPro switch package | Version | Notes |
|---|---|---|---|
| SDL2 | `switch-sdl2` | 2.28.5-4 | static, `--disable-shared --enable-audio --enable-joystick --disable-power --disable-filesystem --enable-cpuinfo --enable-pthreads --enable-timers --enable-video`. Patch adds `src/video/switch/` (EGL/GLES2 via `switch-mesa`), `src/audio/switch/` (audren), joystick, swkbd, touch, mouse, keyboard. **No Vulkan:** `SWITCH_CreateWindow` requires `_this->egl_data` and always calls `SDL_EGL_CreateSurface`; `SWITCH_GLES_DefaultProfileConfig` sets `SDL_GL_CONTEXT_PROFILE_ES, 2, 0`; configure's `HAVE_VULKAN` is disabled without `SDL_LOADSO`. |
| SDL2 add-ons | `switch-sdl2_{image,gfx,mixer,net,ttf}` | present | not needed for MonoGame Native. |
| OpenAL Soft | `switch-openal-soft` | 1.21.1-5 | static, SDL2 backend (`-DALSOFT_REQUIRE_SDL2=ON -DALSOFT_BACKEND_SDL2=ON`). Relevant to the DesktopGL fallback (`DllImport("openal")`). |
| Mesa (GL/GLES/EGL) | `switch-mesa` | 20.1.0-5 | depends `switch-libdrm_nouveau`; terrabuilder calls it "OpenGL 4.3 via nouveau"; patched glthread variant used by terrabuilder. No Vulkan. |
| libdrm nouveau | `switch-libdrm_nouveau` | 1.0.1-2 | only needed by `switch-mesa` 20.1.0; mesa-switch's own Horizon backend does not use it. |
| Vulkan / NVK | **none** | — | `nvk-switch` README: "devkitPro ships no Vulkan for Switch; `switch-mesa` is OpenGL 4.3 only; devkitPro's own graphics answer is deko3d." |
| FAudio | **none** | — | must be built from source (`FNA-XNA/FAudio`, static, SDL2 backend) with `$DEVKITPRO/cmake/Switch.cmake`. |
| libelf | **none** | — | needed by Mesa's `build-switch.sh`; turbo's archive needs `elf_*` stubs (`switch_elf_stubs.c`). |
| expat, zlib, zstd, libpng, freetype, libjpeg-turbo, libwebp, bzip2, liblzma, curl, mbedtls, ... | `switch-libexpat`, `switch-zlib`, `switch-libzstd`, ... | present | NVK link deps (`-lexpat -lzstd -lz`) are available. |
| libnx | `libnx` (devkitPro) | — | WSI uses `nwindow*`, `NWindow`, `NvGraphicBuffer`, `bqDequeueBuffer`, `NvMultiFence`. |

References: <https://github.com/devkitPro/pacman-packages/tree/master/switch>, PKGBUILDs
for `SDL2`, `mesa`, `openal-soft`, `libdrm_nouveau` (fetched 2026-12-19), and the
`SDL2-2.28.5.patch` in the same directory.

---

## 4. terrabuilder-nx reference

Repo: <https://github.com/JohnUzoka/terrabuilder-nx> (main, inspected 2026-12-19).
It builds Terraria (FNA, .NET) and tModLoader NROs from the user's own files using
`JohnUzoka/dotnet_runtime` (branch `terrabuilder-nx`) + `JohnUzoka/mono-nx`
(branch `fna-support`) with static Mono AOT (+ optional LLVM), no JIT.

What it actually is (important — it does **not** use Vulkan):

* **Graphics:** FNA → FNA3D (OpenGL/MojoShader) → **Mesa 20.1.0 `switch-mesa`** patched
  with `native/patches/mesa-20.1.0-switch-glthread.patch` and `-gpu-wait.patch`, built in
  `scripts/mesa/Containerfile` (`devkitpro/devkita64:20250728`, devkitA64 r28, GCC 15.1,
  libnx 4.9.0; it notes newer r29 toolchains made the Mesa GPU path ~2x slower) via
  `scripts/mesa/build_mesa.sh` (meson cross build, output `libEGL.a`, `libglapi.a`).
  There is **no NVK/Vulkan build in terrabuilder**.
* **P/Invoke model:** every native library Mono calls (`FNA3D`, `FAudio`, `SDL2`,
  `SDL2_image`, `SDL3`, `libEGL.dll`, `glad`, `openal32.dll`, `cimgui`, `libnx`,
  `__Internal`, `libSystem.Native`, plus stub Windows/Steam libraries) is registered in
  mono-nx `native/shared/dl_shim.c` (`REGISTER_LIBRARY(name, "string", id)`), with a
  `void *getsym_<Name>(const char *name)` function generated from the static archive's
  exported symbols (`scripts/gen_dl_shim.sh`, using `aarch64-none-elf-nm` + `SYM_RESOLVE`).
  This is how `[DllImport("FNA3D")]`, `[DllImport("FAudio")]`, `[DllImport("SDL2")]`
  resolve on Horizon without `dlopen`.
* **Native deps (`scripts/build_native_deps.sh`):** FNA3D (commit `2c616bf`, OpenGL
  driver, SDL2) and FAudio (commit `41bfee9`, `-DBUILD_SDL3=OFF`, SDL2 backend) built
  static with `-DCMAKE_TOOLCHAIN_FILE=$DEVKITPRO/cmake/Switch.cmake`; portlibs supply SDL2
  and OpenGL headers.
* **Audio (`native/shared/nx_audio.c`):** wraps SDL audio for FAudio:
  `-Wl,--wrap=SDL_SetThreadPriority,--wrap=SDL_OpenAudioDevice,--wrap=audrenWaitFrame,
  --wrap=SDL_PauseAudioDevice,--wrap=SDL_CloseAudioDevice`. Moves SDL's mixer and FACT
  API threads to core 2 at higher priority (Horizon does not time-slice equal-priority
  threads on one core), raises the SDL period to `NX_AUDIO_SAMPLES=1024` (~21 ms) because
  FAudio asks for 10 ms, optionally redirects output to a native `audout` thread or null
  sink (`NX_AUDIO_OUTPUT=audout|null`), and limits `audrenWaitFrame` IPC load.
* **Input:** `native/shared/nx_input.c` (latches libnx pad state into the SDL/FNA input
  path; wraps `SDL_GameControllerGetButton`, `SDL_PollEvent`), uses `swkbdShow` for text
  input instead of SDL's Switch keyboard.
* **Link line (`scripts/tmod/launcher/link-arguments.txt`):** static Mono + CoreCLR
  native libs + ICU + `-lSDL2_image -lSDL2 -lEGL -lstdc++ -lglapi -ldrm_nouveau -lnx
  -lpthread -lpng16 -lz -lm -lz -ljpeg -lwebp -lglad -lEGL -lglapi -ldrm_nouveau
  -pthread -lm /fna-install/lib/libFNA3D.a libmojoshader.a libFAudio.a -lnx -lm -lstdc++`,
  with `-specs=/opt/devkitpro/libnx/switch.specs`, `-march=armv8-a+crc+crypto
  -mtune=cortex-a57 -mtp=soft -fPIE`, `--gc-sections`.
* **Other reusable pieces:** `scripts/native/link_nro.py` (compile launcher `main.o`
  against the generated AOT registration header, link, `nacptool`/`elf2nro`),
  `scripts/compile_terraria_aot.py` / `prepare_aot` (AOT module registration + MVID
  verification), `scripts/release_bcl/*` (building Release BCL + runtime + LLVM cross
  compiler), `scripts/tmod/launcher/mesa_guard.c` (GPU guard for the GL path).

Lessons that carry over directly to the DesktopVK port: the dlshim table approach for
`mgruntime`; the FAudio/SDL audio wrapping; the AOT/link tooling; and the caution that
Mesa/toolchain version drift can halve GPU performance.

---

## 5. Recommended concrete stack for Vulkan rendering of PC Stardew under Mono

### 5.1 Components and versions

| Layer | Choice | Repo / version | Why |
|---|---|---|---|
| Game framework | MonoGame Native (DesktopVK), AOT-built | `MonoGame/MonoGame` tag **`v3.8.6.1`** (fallback `v3.8.7-preview.1`); `MonoGame.Framework.Native.csproj` + `native/monogame` | Latest stable with DesktopVK; netstandard2.1 + `IsAotCompatible`; 3.8.7-preview.1 only adds browser-wasm/restructure. |
| Vulkan driver | NVK static `libvulkan.a` | First choice for bring-up: **`kkozhelin/turbo-switch-vulkan` v2.0 standard** (Mesa 26.2.3, contains WSI, strong exports `vkCreateViSurfaceNN`, `vkGetInstanceProcAddr`, `vkGetDeviceProcAddr`, `vkEnumerateInstanceLayerProperties`); alternative **`jhuz0/nvk-switch` nvk-switch-mesa-25.0.7-r1** (smaller, loaderless glue + `NVK_I_WANT_A_BROKEN_VULKAN_DRIVER` constructor, WSI present but `vkCreateViSurfaceNN` only via `vkGetInstanceProcAddr`); canonical source **`danfromtico/mesa-switch`** (`build-switch.sh` or `build-unified.sh`) | Turbo 26.2.3 has the newer Mesa/WSI (zero-copy scanout, `nvk_switch_get_scanout_layout`) and the fixes for fence polling/submit/draw overhead that matter for a 60 fps 2D game; nvk-switch 25.0.7 is the smallest drop-in. Build from source for reproducible releases. |
| Runtime | mono-nx AOT | `JohnUzoka/dotnet_runtime` (`terrabuilder-nx`) + `JohnUzoka/mono-nx` (`fna-support`) | Proven Mono AOT/no-JIT + dlshim + NRO launcher; same base as terrabuilder. net9.0 BCL runs netstandard2.1 `MonoGame.Framework.dll`. |
| SDL2 | patched `switch-sdl2` 2.28.5 (static) | devkitPro package + own fork patch adding the Vulkan window/surface path | Needed for `SDL_CreateWindow(..., SDL_WINDOW_VULKAN)`, `SDL_Vulkan_GetInstanceExtensions`, `SDL_Vulkan_CreateSurface`, events/controller. |
| Audio | FAudio static (SDL2 backend) + terrabuilder `nx_audio.c` wraps | `FNA-XNA/FAudio` @ `41bfee9` (same pin as terrabuilder), `Switch.cmake`, `-DBUILD_SDL3=OFF` | MonoGame Native uses FAudio, not OpenAL. |
| Shaders | MGFX `/Profile:Vulkan` (DXC, SPIR-V) on the host | `MonoGame.Effect.Compiler` 3.8.6.1 | Stock effects embedded in `mgruntime`; any custom Stardew/mod effects must be rebuilt for Vulkan. |
| Toolchain | devkitA64 + libnx | devkitPro image matching `nvk-switch`/terrabuilder (`devkitpro/devkita64:latest`; terrabuilder pins `20260219` for its GL stack) | Build `libmgruntime.a`, SDL2 fork, FAudio, link NRO. |

### 5.2 Build and integration steps

1. **Get NVK `libvulkan.a` + headers.**
   * Fast path: unzip `turbo-switch-vulkan-v2.0-standard.zip` → `lib/libvulkan.a`,
     `stubs/switch_elf_stubs.c`. Or download `nvk-switch-25.0.7.tar.xz` (`lib/libvulkan.a`,
     `include/vulkan/`).
   * Source path: `git clone https://github.com/danfromtico/mesa-switch` and run
     `./build-switch.sh` (Docker; produces `builddir-switch/src/nouveau/vulkan/libvulkan.a`
     plus its component archives and `libnouveau_horizon.a`) or `./build-unified.sh` under
     MSYS2 for the full SDK (`libvulkan.a`, `libEGL.a`, `libGL.a`, `libGLESv2.a`,
     headers incl. `vulkan/vulkan_vi.h`, pkg-config/CMake files).
2. **Fork SDL2 with a Switch Vulkan path.**
   * Apply devkitPro `SDL2-2.28.5.patch` to SDL2 2.28.5 and add:
     * `SWITCH_CreateWindow`: when `window->flags & SDL_WINDOW_VULKAN`, call
       `nwindowSetDimensions(nwindowGetDefault(), window->w, window->h)`, do **not**
       require `_this->egl_data` and do not create an EGL surface (keep the one-window
       restriction, focus calls, `operationMode`).
     * `SDL_Vulkan_GetInstanceExtensions(window, &count, names)`: return
       `VK_KHR_surface`, `VK_NN_vi_surface` (do not require a non-NULL window; MonoGame
       passes `NULL`).
     * `SDL_Vulkan_CreateSurface(window, instance, alloc, &surface)`: resolve
       `vkGetInstanceProcAddr(instance, "vkCreateViSurfaceNN")` (or use
       `SDL_Vulkan_GetVkGetInstanceProcAddr()`) and call it with
       `VkViSurfaceCreateInfoNN{ .sType = VK_STRUCTURE_TYPE_VI_SURFACE_CREATE_INFO_NN,
       .window = nwindowGetDefault() }`; register `_this->Vulkan_CreateSurface` /
       `_this->Vulkan_GetInstanceExtensions` in the video device (the core
       `SDL_vulkan.c` API is compiled only when `SDL_VIDEO_VULKAN` is defined — add it to
       the Switch config, no loader/`SDL_LOADSO` required for this path). Include
       `<vulkan/vulkan.h>` with `VK_USE_PLATFORM_VI_NN` and link nothing extra for the
       calls themselves (they go through `vkGetInstanceProcAddr`).
     * `SWITCH_DestroyWindow` already checks `egl_surface != EGL_NO_SURFACE`; make sure
       `SWITCH_SetDisplayMode`/icon/fullscreen paths also skip EGL when Vulkan.
   * Build as devkitPro does (`./configure --host=aarch64-none-elf --disable-shared
     --enable-static ...` with the patch), install static `libSDL2.a` + headers.
3. **Build `libmgruntime.a` (Switch) from MonoGame v3.8.6.1.**
   * Sources: `native/monogame/common/*.cpp`, `sdl/MGP_sdl.cpp`, `vulkan/MGG_Vulkan.cpp`,
     `faudio/MGA_faudio.cpp`; include `native/monogame/include`, patched SDL2 headers,
     NVK/Mesa Vulkan headers (`VK_USE_PLATFORM_VI_NN`).
   * Flags: `aarch64-none-elf-g++ -march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft
     -fPIE -O2 -ffunction-sections -fdata-sections -std=c++17 -D__SWITCH__ -DMG_SDL2
     -DMG_VULKAN -DMG_FAUDIO -DDLL_EXPORT` (omit `-DDEBUG`; `VK_CHECK_RESULT` asserts only
     when `NDEBUG` is absent, and `MGVK_ValidationEnabled` prints/loads layers in DEBUG).
   * Patches (minimal set):
     * `MGG_Vulkan.cpp`, `MGG_GraphicsSystem_Create`: on `__SWITCH__` call
       `volkInitializeCustom((PFN_vkGetInstanceProcAddr)&vkGetInstanceProcAddr)` (extern
       "C" from `libvulkan.a`; `volk` provides this entry point) instead of
       `volkInitialize()`; keep `volkLoadInstance(instance)`. `vkEnumerateInstanceVersion`
       and `vkEnumerateInstanceExtensionProperties` are served by the loaderless shim
       when `instance == NULL`.
     * `MGG_Vulkan.cpp`, instance creation: if using the SDL patch above, the existing
       `SDL_Vulkan_GetInstanceExtensions`/`SDL_Vulkan_CreateSurface` calls work unchanged.
       Alternatively `#ifdef __SWITCH__` push `VK_KHR_SURFACE_EXTENSION_NAME` +
       `VK_NN_VI_SURFACE_EXTENSION_NAME` and create the surface directly with
       `vkCreateViSurfaceNN(vkGetInstanceProcAddr(instance, "vkCreateViSurfaceNN"), ...)`
       using `nwindowGetDefault()`.
     * `MG_Storage.cpp`: guard `<fts.h>`/`<ftw.h>` (and any `fts_*`/`nftw` use) with
       `#ifndef __SWITCH__`; verify `statvfs` links against libnx/newlib (stub returning
       totals if absent).
     * Verify `MGP_sdl.cpp` compiles against SDL 2.28.5 headers (it uses
       `SDL_GameControllerHasRumble`/`Rumble`, `SDL_CreateColorCursor`,
       `SDL_ShowMessageBox`, `SDL_GetClosestDisplayMode` — all present in 2.28.5).
   * Create a small launcher-side `mg_library_switch.cpp` if needed (the GNUC
     constructor branch in `mg_library.cpp` already covers non-Windows).
4. **Build FAudio static (SDL2 backend).** `cmake .. -DCMAKE_TOOLCHAIN_FILE=$DEVKITPRO/cmake/Switch.cmake
   -DBUILD_SDL3=OFF -DCMAKE_BUILD_TYPE=Release` from `FNA-XNA/FAudio@41bfee9`; link
   `libFAudio.a`. Reuse terrabuilder's `native/shared/nx_audio.c` wrap flags around
   `SDL_OpenAudioDevice` / `SDL_SetThreadPriority` / `audrenWaitFrame` so FAudio's FACT
   thread and SDL's mixer run on core 2 at 0x2A/0x2B with 1024-frame periods (otherwise
   audio underruns or starves IPC on Horizon).
5. **Wire P/Invoke (`"mgruntime"` → static symbols) in mono-nx.**
   * Add `#if defined(DLSHIM_MG) REGISTER_LIBRARY(MgRuntime, "mgruntime", 0x112) #endif`
     to `native/shared/dl_shim.c`, plus `CHECK_LIB_NAME` in `dlshim_loadLibrary` and
     `CHECK_LIB_SYMBOL(MgRuntime)` in `dlshim_getSymbol`.
   * Generate `dl_shim_mgruntime.c` from `aarch64-none-elf-nm libmgruntime.a` for all
     `T` symbols matching `^(MGG_|MGP_|MGM_|MGA_|MGI_)` (same pattern as
     `terrabuilder/scripts/gen_dl_shim.sh`), using `SYM_RESOLVE(name)` so taking the
     address pulls each object out of the archive at link time.
   * The C# side keeps `DllImport("mgruntime")` unchanged (no IL patching needed).
6. **Build and AOT the managed framework and game.**
   * `dotnet build MonoGame.Framework/MonoGame.Framework.Native.csproj -c Release`
     (netstandard2.1, `NATIVE` defined, no NuGet dependencies) → `MonoGame.Framework.dll`.
   * Stage Stardew's managed files, replacing `MonoGame.Framework.dll` with this build
     (check `monodis --assemblyref Stardew\ Valley.dll` for the referenced version and
     whether strong-name/version binds; Mono binds by simple name unless strong-named).
   * Stub desktop-only native libraries through dlshim (`steam_api64`, `Galaxy64`,
     `discord_*`, `SDL2.dll`/`openal` if any stray P/Invoke remains) exactly as
     terrabuilder's `DLSHIM_STUBS` does.
   * AOT-compile `MonoGame.Framework.dll`, `Stardew Valley.dll`, SMAPI shim and mod
     assemblies with mono-nx AOT (+ optional LLVM), register modules in the launcher
     `main.c`/link script (terrabuilder `scripts/native/link_nro.py`,
     `scripts/compile_terraria_aot.py`).
7. **Link the NRO.** Link order: launcher objects + AOT objects + `libmgruntime.a` with
   `-Wl,--whole-archive` (or rely on the dlshim table's symbol references) +
   `-Wl,--start-group -lvulkan -lexpat -lzstd -lz -lnx -lstdc++ -lm -Wl,--end-group`
   (+ `switch_elf_stubs.c` when using turbo's archive; nvk-switch 25.0.7 bundles expat and
   gap fills) + static `libSDL2.a` + `libFAudio.a` + `nx_audio.o` with the wrap flags
   (`-Wl,--wrap=SDL_OpenAudioDevice -Wl,--wrap=SDL_PauseAudioDevice
   -Wl,--wrap=SDL_CloseAudioDevice -Wl,--wrap=SDL_SetThreadPriority
   -Wl,--wrap=audrenWaitFrame`) + `-specs=.../libnx/switch.specs -march=armv8-a+crc+crypto
   -mtune=cortex-a57 -mtp=soft -fPIE -Wl,--gc-sections`, then `nacptool` + `elf2nro`.
8. **Smoke ladder (matches project plan Phase 2).**
   * (a) `TriangleTest`-style raw Vulkan NRO using the chosen archive — proves NVK + WSI
     on target/emulator.
   * (b) 640×360 clear via `mgruntime` + `MonoGame.Framework.dll`: instance, device,
     `vkCreateViSurfaceNN` through patched SDL, swapchain (imageCount 3), FIFO present.
   * (c) Sprite + input (SDL gamepad → `MonoGame.Input`), then audio
     (`FAudio_CreateMasteringVoice`, `SoundEffect.Play`).
   * (d) PC Stardew to title screen (vanilla), then save/load, then SMAPI offline-baked mods.

### 5.3 Performance expectations and tuning

* NVK exposes `NVK_SWITCH_*` knobs (see mesa-switch docs and turbo README): e.g.
  `NVK_SWITCH_MAPPED_COMPLETION`, `NVK_SWITCH_CMD_MEM_CPU_UNCACHED`,
  `NVK_SWITCH_MEM_STREAM_CPU_UNCACHED` (mesa-switch), and turbo's `NVK_SWITCH_FAST_*`
  set (default-on; set to `0` to bisect rendering bugs). Turbo also sets a deterministic
  `NVK_BUILD_ID_OVERRIDE` so `VkPipelineCache` stays valid across driver updates.
* The frame path is zero-copy: NVK renders directly into NvMap-backed block-linear
  images that `nwindowQueueBuffer` scans out. MonoGame requests `TRANSFER_SRC|TRANSFER_DST`
  usage; the WSI accepts it (usage mask includes both).
* Stardew is 2D/SpriteBatch-heavy; the main GPU costs are per-draw state changes and
  texture uploads. Turbo's benchmark reports stock→turbo gains of 1.6–3.9× on draws/state
  churn and 1.57× on texture uploads, which is why turbo is the recommended archive to
  start with.

---

## 6. Known obstacles and mitigations

| # | Obstacle | Evidence | Mitigation |
|---|---|---|---|
| 1 | **`volkInitialize()` dlopens a Vulkan loader** | `MGG_Vulkan.cpp:785` | `#ifdef __SWITCH__` use `volkInitializeCustom((PFN_vkGetInstanceProcAddr)vkGetInstanceProcAddr)` with the symbol from static `libvulkan.a`; keep `volkLoadInstance`. |
| 2 | **devkitPro SDL2 has no Vulkan support and its Switch window is EGL-bound** | SDL2 2.28.5 PKGBUILD + `SDL2-2.28.5.patch`: `SWITCH_CreateWindow` returns "EGL not initialized" if `!_this->egl_data`, always creates an EGL surface; `SWITCH_GLES_DefaultProfileConfig` = ES 2.0; configure disables Vulkan without `SDL_LOADSO` | Fork SDL2 2.28.5: add `SWITCH_CreateWindow` Vulkan branch, `SDL_Vulkan_GetInstanceExtensions` (must accept `window == NULL`), `SDL_Vulkan_CreateSurface` → `vkCreateViSurfaceNN(nwindowGetDefault())`; define `SDL_VIDEO_VULKAN`. Alternative: skip SDL for surface creation inside `MGG_Vulkan.cpp` (`#ifdef __SWITCH__` path using `nwindowGetDefault()`). |
| 3 | **P/Invoke `"mgruntime"` cannot load a shared library on Horizon** | `Platform.Interop.cs:236`; mono-nx README "P/Invoke, but only with libraries that were statically linked beforehand" | Add `REGISTER_LIBRARY(MgRuntime, "mgruntime", ...)` + generated `getsym_MgRuntime` table in mono-nx `dlshim`; keep C# unchanged. |
| 4 | **WSI swapchain constraints vs MonoGame assumptions** | WSI: `minImageCount = maxImageCount = 3`, one dequeued slot; acquire with `UINT64_MAX` blocks; `VK_ERROR_OUT_OF_DATE_KHR` on retired/not-configured; MonoGame uses `minImageCount = max(2, cap)`, `UINT64_MAX` acquire, wraps acquire in `VK_CHECK_RESULT`, only handles `OUT_OF_DATE` on **present** (`MGG_Vulkan.cpp:2262-2265, 2669-2688`) | MonoGame's one-image-in-flight pattern fits one dequeued slot. Pin the surface format path (RGBA8/BGRA8 UNORM — matches WSI). Never create two swapchains/acquires concurrently. If acquire ever returns `OUT_OF_DATE` (only when swapchain retired), patch `MGVK_TryAcquireSwap` to treat it like present's recreate path instead of `assert`. Do not rely on `VK_SUBOPTIMAL`/resize notifications. |
| 5 | **Docked/undocked resolution changes** | WSI `currentExtent` = `nwindowGetDimensions`; SDL2 Switch driver has no resize event; `nwindowSetDimensions` is called inside swapchain creation | Poll `appletGetOperationMode()` in the platform pump and call `MGG_GraphicsDevice_ResizeSwapchain`/window resize when it changes; or keep a fixed 1280×720 backbuffer for both modes. |
| 6 | **Shaders: XNB effects compiled for OpenGL cannot be used** | `ShaderProfile.Vulkan.cs` (profile 80, vs_6_0/ps_6_0, DXC → SPIR-V); `MGG_Shader_Create` expects MonoGame's Vulkan header + SPIR-V; GLSL XNB has neither | Stock effects are embedded in `mgruntime` (no action). Audit Stardew's `Content/**/*.xnb` for `Effect` assets; rebuild from `.fx` with `mgfxc /Profile:Vulkan` (or extract/replace stock-effect usage). Verify early with `game inspect` on a real install (**unverified** whether any exist). |
| 7 | **NAK runtime compile cost** | turbo benchmark: `shader_compile_cold_x4` ≈ 28 ms (≈ 7 ms/pipeline) at 1020/307 MHz; turbo notes `nak -C target-cpu=cortex-a57` + `opt_uniform_instrs` tuning | Prefer fixed, few pipeline permutations; warm up stock-effect pipelines during loading; persist/restore `VkPipelineCache` (MonoGame keeps it in memory only — patch to save/load if startup hitches matter). |
| 8 | **NVK is experimental on GM20B** | nvk-switch README: "Mesa does not consider NVK conformant on this hardware… expect glitches"; nvk-switch sets `NVK_I_WANT_A_BROKEN_VULKAN_DRIVER=1`; mesa-switch: "unknown GPU completion fails closed" | Pin a known-good archive (turbo v2.0 / mesa-switch commit); keep terrabuilder's debug logging approach (`printf` from `MGG_Vulkan.cpp` goes to stdout; redirect to `sdmc:/` file in launcher); keep a DesktopGL fallback build. Test with `NVK_SWITCH_FAST_*=0` to isolate driver bugs from MonoGame bugs. |
| 9 | **FAudio has no Horizon backend and SDL's audio thread scheduling starves** | `MGA_faudio.cpp` needs FAudio SDL2 backend; no `switch-faudio`; terrabuilder `nx_audio.c` comments (core 0 equal priority, 10 ms FAudio period vs audren 5 ms ticks) | Static FAudio with SDL2 backend; reuse `nx_audio.c` wrap flags (core 2, priority 0x2A/0x2B, `NX_AUDIO_SAMPLES=1024`, `NX_AUDREN_WAIT_FRAMES=1`; `NX_AUDIO_OUTPUT=audout|null` for debugging). |
| 10 | **`MG_Storage.cpp` POSIX branch needs `fts.h`/`ftw.h`; `statvfs` availability** | `common/MG_Storage.cpp:10-24` (`<sys/statvfs.h>`, `<dirent.h>`, `<fts.h>`, `<ftw.h>`) | Guard includes for `__SWITCH__`; libnx provides `opendir/readdir/stat/mkdir/rename`; check `statvfs` symbol at link, stub if missing. |
| 11 | **DesktopVK threading limitations** | MonoGame issue #9002 "Loading Texture/RenderTarget/Shader from thread is not supported"; #9003 unload crashes; #9005/#9006 pipeline/renderpass cache issues | Audit Stardew/SMAPI asset loads on worker threads (force synchronous load in the patched assembly or preload on main thread during bring-up). Keep texture unload/lifecycle minimal while bringing up. |
| 12 | **Replacing `MonoGame.Framework.dll` in Stardew (API/version drift)** | Stardew 1.6.x ships MonoGame `DesktopGL` built earlier; DesktopVK is `MonoGame.Framework.Native` 3.8.6.1 | Test the swap on desktop Linux first (build the same `libmgruntime.so` for linux-x64 from upstream and run Stardew with the Native build), enumerating missing members; use `monodis`/Cecil scan (the project already plans a compatibility analyzer). Keep DesktopGL fallback. |
| 13 | **NVK external-memory features absent; VMA assumptions** | mesa-switch docs: no `VK_KHR_external_memory_fd`, `VK_EXT_external_memory_dma_buf`, `VK_EXT_map_memory_placed`; no fixed-address/reserved mappings | MonoGame/VMA on this path only uses plain `vkAllocateMemory` + dedicated allocations for scanout images; do not enable any external-memory path. |
| 14 | **`assert`/abort visibility on console** | `VK_CHECK_RESULT` `assert`s; `MGP_Platform_Create` asserts; default `printf` output lost on hardware unless redirected | Build `mgruntime` without `-DDEBUG` (`NDEBUG`) for release, redirect stdout/stderr to `sdmc:/` in the mono-nx launcher, and patch `VK_CHECK_RESULT` to a log-and-return path for bring-up. |
| 15 | **Input mapping** | MonoGame Native reads SDL controller/keyboard events (`MGP_sdl.cpp` gamecontroller + keyboard + mouse). SDL2 Switch joystick driver enumerates Joy-Con/Pro Controller; keyboard only via swkbd/text input | Use SDL GameController events for the pad; for text entry use `swkbdShow` bridged into `SDL_TEXTINPUT` (terrabuilder's approach in `nx_input.c`), since SDL's Switch inline keyboard has quirks. Map Stardew's keyboard/mouse expectations (cursor, tool use, menus) in the managed/patch layer or via a virtual keyboard/mouse shim. |

---

## 7. DesktopGL fallback: is it easier?

**Yes — materially easier, with different risks.** Summary comparison:

| Aspect | DesktopVK (NVK) | DesktopGL (fallback) |
|---|---|---|
| Managed assembly | New `MonoGame.Framework.Native` 3.8.6.1 build (replace game's MonoGame); API/version drift risk | Can keep Stardew's own `MonoGame.Framework.dll` (exact version it was built against) — or use MonoGame `DesktopGL` 3.8.6.1 |
| Native code | Port `native/monogame` (`mgruntime`, C++17) to devkitA64; patch volk, WSI/SDL, storage | None to port (pure C#); only rebuild managed assembly with mono-nx AOT |
| Graphics driver | Build/obtain NVK `libvulkan.a` (26–123 MB static archive); experimental on GM20B | devkitPro `switch-mesa` 20.1.0 (or mesa-switch unified SDK NVC0 GL 4.3); already exercised by terrabuilder/FNA3D |
| Window/WSI | Fork SDL2 2.28.5 to add `SDL_WINDOW_VULKAN` + `vkCreateViSurfaceNN` surface | devkitPro SDL2 works via EGL/GLES by default; needs changing the requested profile/EGL config to desktop GL, or GLES shader support |
| Shaders | MGFX `/Profile:Vulkan` (SPIR-V); custom effects need recompiling | MGFX `OpenGL` profile already emits desktop GLSL and Stardew's XNB effects match it; if forced onto GLES 2/3 they would **not** match (would need GLSL ES output) |
| Audio | FAudio static + SDL2 backend + `nx_audio.c` wraps | `switch-openal-soft` 1.21.1 (SDL2 backend) already packaged; dlshim for `openal` |
| Extra risks | NVK conformance bugs, NAK compile hitches, single-slot WSI, pipeline cache, 3-image swapchain, `TRANSFER`/`vkQueueSubmit` result bug, `mgruntime` threading limits | Mesa NVC0 GL performance (terrabuilder's Mesa 20.1.0 + glthread patch gave ~30–60 fps on Terraria at 720p; plain GL path without patch is slower); GL context profile must be desktop-GL through a driver whose SDL glue is written for GLES; `FuncLoader.Desktop.cs` `dlopen("libSDL2-2.0.so.0")`/`DllImport("openal")` must be mapped in dlshim |
| Native porting effort (rough sizing for bring-up to title screen) | Largest single work item: ~2–3 weeks for SDL Vulkan shim + `mgruntime` port + NVK integration + FAudio/audio wraps + AOT/dlshim, plus bug-fixing on NVK | ~1/3 of that: dlshim for `libSDL2-2.0.so.0`/`openal`, SDL profile patch or DesktopGL GLES work, audio via existing openal-soft, AOT; ~3–7 days for a first frame + input, then tuning |

**Recommended strategy:** keep **DesktopVK as the target renderer** (per project
direction), but de-risk in this order:

1. **DesktopGL spike first (days):** prove the Stardew managed stack (Mono AOT + game +
   `MonoGame.Framework.dll` + SMAPI shim) renders on Switch through patched SDL2 +
   Mesa/EGL desktop GL (or GLES with shader check). This validates the managed/AOT/
   dlshim/audio/input half of the system independent of NVK. Also run Stardew on desktop
   Linux with MonoGame Native x64 first to shake out the framework swap and effect XNB
   issues before any Switch-specific debugging.
2. **Raw Vulkan spike (days):** build `TriangleTest` (or a minimal clear) with turbo
   v2.0 archive + devkitA64 on hardware/NeXium to confirm the chosen NVK archive's WSI,
   present mode, and clocks. → **Done for the clear-colour** in `native/vk-smoke/`
   (NeXium 0.1.0 PASS: 1280×720 RGBA8, FIFO, 3 images, 300 frames; see
   `docs/research/vk-smoke-nro.md`); hardware run pending.
3. **DesktopVK integration (weeks):** patched SDL2 Vulkan path, `libmgruntime.a`,
   `dlshim` for `mgruntime`, FAudio + audio wraps; then the smoke ladder. Keep the
   DesktopGL build as an always-available fallback in the NRO launcher (selectable
   renderer), matching the design doc.

### 7.1 DesktopGL-specific notes

* `MonoGame.Framework.DesktopGL.csproj` (v3.8.6.1): `TargetFramework net8.0`,
  `DefineConstants OPENGL;DESKTOPGL;...`, `IsAotCompatible=true`, package refs
  `MonoGame.Library.SDL` 2.32.10.2 and `MonoGame.Library.OpenAL` 1.24.3.4 + `NVorbis`.
  Pure C#; `Platform/SDL/SDL2.cs` loads SDL via `FuncLoader.LoadLibraryExt` with names
  `SDL2.dll` / `libSDL2-2.0.so.0` / `libSDL2-2.0.0.dylib` / `sdl2`; OpenAL uses
  `[DllImport("openal")]` on non-Windows (`OpenAL.cs:196`). Both names must be registered
  in mono-nx `dlshim` (pointing at `libSDL2.a` and `libopenal.a` symbols).
* `GraphicsContext.SDL.cs` creates the GL context with `Sdl.GL.CreateContext` and
  requires "OpenGL 3.0 compatible drivers, or ARB_framebuffer_object / EXT_framebuffer_object".
  It does not set major/minor/profile itself; SDL's Switch defaults are ES 2.0. To get
  desktop GL, either call `SDL_GL_SetAttribute(SDL_GL_CONTEXT_PROFILE_MASK,
  SDL_GL_CONTEXT_PROFILE_COMPATIBILITY|CORE)` + major/minor before window/context
  creation (SDL's generic `SDL_egl.c` binds `EGL_OPENGL_API` for non-ES profiles and
  requests `EGL_OPENGL_BIT` — requires the Switch EGL/GLES driver to accept a desktop
  context; **unverified** on devkitPro's unmodified `switch-sdl2` 2.28.5, but Mesa's
  Switch port does expose desktop GL), or patch `MonoGame.Framework` to request ES 3.0
  and compile MGFX output as GLSL ES 3.00 (more work; MGFX has no GLES profile in the
  public tree — check before committing to this route).
* Stardew's own MonoGame is built for DesktopGL and ships with `libSDL2-2.0.so.0` and
  `libopenal.so.1` on Linux; using its unchanged `MonoGame.Framework.dll` avoids
  matching 3.8.6.1 internals but requires AOT-compiling that assembly (older
  netstandard2.0/net6 targeting; likely fine with mono-nx's net9.0 BCL facades, verify).

---

## 8. Open questions / unverified items

1. Which exact `MonoGame.Framework` version Stardew 1.6.15.x references and whether
   `MonoGame.Framework.Native` 3.8.6.1 is a drop-in (assembly refs, internal members used
   by SMAPI patches). Run `monodis --assemblyref` / Cecil scan on the user's install.
2. Whether Stardew 1.6.15's `Content` contains custom `Effect` XNBs compiled for the
   OpenGL profile (needs `game inspect` on a real install). Stock effects are covered.
3. Whether `turbo-switch-vulkan` v2.0's Mesa 26.2.3 WSI behaves identically to the
   `mesa-switch` `main` code read here (26.3.1); the archive has the same
   `wsi_switch_*`/`nvk_switch_*` symbols, but exact caps/present-mode differences were
   not executed on hardware.
4. Exact support of `vkGetInstanceProcAddr(NULL, "vkEnumerateInstanceVersion")` in
   `nvk-switch` 25.0.7's loaderless shim (MonoGame calls `vkEnumerateInstanceVersion` at
   `MGG_Vulkan.cpp:872`; Mesa answers `EnumerateInstance*` for NULL instance per the
   nvk-switch README, but the shim's forwarding of `EnumerateInstanceVersion`
   specifically was not executed).
5. `statvfs`/`opendir` link behaviour of `MG_Storage.cpp` with the current devkitA64
   newlib/libnx (headers `<fts.h>`/`<ftw.h>` are definitely absent from newlib).
6. Whether `switch-sdl2` 2.28.5's generic EGL path accepts a desktop-GL profile through
   `SDL_GL_CONTEXT_PROFILE_MASK` with `switch-mesa` 20.1.0 (DesktopGL fallback) — not
   executed; terrabuilder's FNA3D/OpenGL result is indirect evidence that desktop GL +
   EGL works on that Mesa build.
7. Real-hardware vs NeXium behaviour of NVK: contrary to the earlier assumption,
   NeXium 0.1.0 **does** run the NVK `VK_NN_vi_surface` clear-colour NRO
   (`native/vk-smoke`, PASS, 300 frames at 60 Hz; `docs/research/vk-smoke-nro.md`).
   Hardware validation on Switch V2 is still required for real scanout, clocks and
   docked/undocked behaviour.

---

## 9. Sources

Upstream (fetched 2026-12-19):

* MonoGame repository and releases: <https://github.com/MonoGame/MonoGame>
  * `native/monogame/premake5.lua`, `native/monogame/vulkan/MGG_Vulkan.cpp`,
    `native/monogame/sdl/MGP_sdl.cpp`, `native/monogame/faudio/MGA_faudio.cpp`,
    `native/monogame/common/MG_Storage.cpp`, `native/monogame/include/api_MGM.h`,
    `native/monogame/include/api_MGP.h` (tag `v3.8.6.1`)
  * `MonoGame.Framework/MonoGame.Framework.Native.csproj`,
    `MonoGame.Framework/Platform/Native/Platform.Interop.cs`,
    `MonoGame.Framework/Platform/Native/Graphics.Interop.cs`,
    `MonoGame.Framework/Platform/Native/EffectResource.Native.cs`,
    `MonoGame.Framework/Platform/Native/Shader.Native.cs` (tag `v3.8.6.1`)
  * `MonoGame.Framework/MonoGame.Framework.DesktopGL.csproj`,
    `MonoGame.Framework/Platform/SDL/SDL2.cs`,
    `MonoGame.Framework/Platform/Graphics/GraphicsContext.SDL.cs`,
    `MonoGame.Framework/Platform/Audio/OpenAL.cs`,
    `MonoGame.Framework/Platform/Utilities/FuncLoader.Desktop.cs` (tag `v3.8.6.1`)
  * `Tests/MonoGame.Tests.DesktopVK.csproj`,
    `src/NuGetPackages/MonoGame.Runtime.Linux.Vulkan/MonoGame.Runtime.Linux.Vulkan.csproj`
  * `Tools/MonoGame.Effect.Compiler/Effect/ShaderProfile.Vulkan.cs`,
    `build/BuildShaders/BuildShadersVulkanTask.cs`
  * `CHANGELOG.md`, GitHub tags/releases (v3.8.5 … v3.8.7-preview.1), issue #8944
    ("[DesktopVK] Road to release"), issue #8535, 3.8.5 release blog
    (<https://monogame.net/blog/2026-07-15-3.8.5-release-2026>)
* Mesa for Switch: <https://github.com/danfromtico/mesa-switch> (main `4a04094393`)
  * `README.rst`, `docs/switch-opengl.rst`, `build-switch.sh`, `build-unified.sh`,
    `VulkanConfig.cmake`, `Docker.switch-nvk`
  * `src/vulkan/wsi/wsi_common_switch.c`, `src/nouveau/vulkan/nvk_switch_wsi.h`,
    `src/nouveau/horizon/meson.build`, `src/nouveau/vulkan/nvk_wsi.c`
* NVK prebuilt archives:
  * <https://github.com/jhuz0/nvk-switch> (release `nvk-switch-mesa-25.0.7-r1`,
    `.github/workflows/build-nvk.yml`, `README.md`)
  * <https://github.com/kkozhelin/turbo-switch-vulkan> (release `v2.0`,
    `README.md`, `INSTALL.txt`, `stubs/switch_elf_stubs.c`, `VALIDATION.json`)
* Example: <https://github.com/danfromtico/vulkan-triangle-test-switch>
  (`TriangleTest.cpp`, `build.sh`, `README.md`)
* Independent NVK port + WSI notes: <https://github.com/HayatoG/switch-nvk>
  (`PLAN_WSI_NWINDOW.md`, `RESUME_NVK.md`, README)
* Vulkan `VK_NN_vi_surface` reference: <https://docs.vulkan.org/refpages/latest/refpages/source/vkCreateViSurfaceNN.html>
* devkitPro packages:
  * <https://github.com/devkitPro/pacman-packages/tree/master/switch>
  * `switch/SDL2/{PKGBUILD,SDL2-2.28.5.patch}`, `switch/mesa/PKGBUILD`,
    `switch/openal-soft/PKGBUILD`, `switch/libdrm_nouveau/PKGBUILD`
* terrabuilder-nx: <https://github.com/JohnUzoka/terrabuilder-nx> (main)
  * `README.md`, `docs/architecture.md`, `docs/porting-fna-games.md`
  * `scripts/mesa/{build_mesa.sh,Containerfile}`, `scripts/build_native_deps.sh`,
    `scripts/native/{link_nro.py,compile_main.sh}`, `scripts/gen_dl_shim.sh`,
    `scripts/tmod/launcher/link-arguments.txt`, `native/shared/{nx_audio.c,dl_shim_SDL3.c}`
* mono-nx: <https://github.com/JohnUzoka/mono-nx> (branch `fna-support`)
  * `README.md`, `native/shared/{dl_shim.c,dl_shim_base.h,dl_shim.h}`, `notes/aot.md`

Local verification commands and artifacts (temp only, not committed):

* `C:\Users\DreadLord\AppData\Local\Temp\opencode\mg\` — MonoGame raw files analysed.
* `C:\Users\DreadLord\AppData\Local\Temp\opencode\mesa-switch\` — sparse clone of
  `danfromtico/mesa-switch` (`src/vulkan/wsi`, `src/nouveau/horizon`, `src/nouveau/vulkan`, `docs`).
* `C:\Users\DreadLord\AppData\Local\Temp\opencode\nvk\libvulkan-25.0.7.a` and
  `...\nvk\turbo\lib\libvulkan.a` — downloaded release archives, checked with
  `nm -g --defined-only`, `nm -A`, `strings -a` (results in §2.4).
* `C:\Users\DreadLord\AppData\Local\Temp\opencode\tb\`, `...\mononx\`, `...\ref\`, `...\tri\` —
  terrabuilder-nx, mono-nx, devkitPro and triangle-test files analysed.
