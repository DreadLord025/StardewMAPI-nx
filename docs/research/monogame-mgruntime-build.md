# MonoGame DesktopVK (`mgruntime`) on Switch homebrew — build, patches, smoke NRO

**Date:** 2026-12-19 / 2026-12-20
**Phase:** 2, item 3
**Status: STAGE 3 REACHED** — `libmgruntime.a` (MonoGame v3.8.6.1 DesktopVK native
runtime), patched `libSDL2.a` (Switch Vulkan WSI), `libFAudio.a`, a managed
`MonoGame.Framework.dll`, and a MonoGame Vulkan smoke NRO `mg-smoke.nro` are
built reproducibly from pinned upstream sources. The smoke NRO is **verified
PASS in NeXium 0.1.0** (300 CornflowerBlue frames at 60 Hz through the NVK
`VK_NN_vi_surface` WSI, 0 error lines) and **verified PASS on a real Switch V2
(Mariko, HOS 23.6.0, UltraNX 3.1 R4)** — solid CornflowerBlue 1280×720 for
~5 s (300 frames), then a clean return to the console menu with no error
(§6.2).

Sources live in `native/mgruntime/` (new, self-contained; no other repo files
were touched by this task). Nothing was committed or pushed.

---

## 1. Result summary

| Item | Value |
|---|---|
| Output | `native/mgruntime/out/mg-smoke.nro` (git-ignored) |
| NRO size | **75,252,016 bytes** (71.8 MiB; 31.9 MB of it is `icudt77l.dat`, 31.6 MB is the CoreLib AOT object) |
| NRO SHA-256 | `b977476ab56fbe4916ffdc66517c681a44b93163894c1574c0a6a232a83ef0e3` (final clean build) |
| ELF | `native/mgruntime/build/smoke/mg-smoke.elf`, 118,320,008 B, SHA-256 `523100e120f266254dde9da572134594ccb51020df2b93e11eb14b67e8eeabe0`; text 40,170,237 / data 724,736 / bss 622,392 (dec 41,517,365) |
| Undefined symbols in ELF | **0** |
| `out/libmgruntime.a` | 10,341,798 B, SHA-256 `bfd1f96d5c909e53b9d31bdec72e97213cdc96d17dc2bccab4c11cc718552e79`; 173 exported `MG_*`/`MGG_*`/`MGP_*`/`MGM_*`/`MGA_*`/`MGI_*` API symbols |
| `out/libSDL2.a` | 9,492,286 B, SHA-256 `37381ab8d79c6c9053c3a86840cbdc7fa06aa34d8e8e91e213c12f58130e1e81` |
| `out/libFAudio.a` | 1,771,018 B, SHA-256 `5ce9607cc69140e201fea22332c5c2e637a9cb698a08920c3b5822165804e88b` |
| `MonoGame.Framework.dll` (Native/DesktopVK) | 762,368 B (Release build) → ILLink trimmed 154,624 B |
| AOT modules | 13 (CoreLib + `mg-smoke` + `MonoGame.Framework` + 10 BCL DLLs), `MONO_AOT_MODE_FULL`, `direct-icalls`, `direct-pinvoke` |
| Driver | turbo-switch-vulkan v2.0 `libvulkan.a` (Mesa 26.2.3 NVK, loaderless, `VK_NN_vi_surface` WSI), SHA-256 `0490c878…75a8` |
| NeXium 0.1.0 | **PASS**: `mg-smoke: PASSED managed Main end rc=0`, 300 `mw3d clears`, 300 buffer-queue presents, 60.0 Hz, 0 error lines |
| Hardware | NRO deployed to `switch/StardewMAPI-nx/mg-smoke.nro` via `mtp-tool`; user launch pending (§6) |
| Toolchain | `stardewmapi-nx-toolchain:20260219-rel3` (devkitA64 GCC 15.2.0, libnx, .NET SDK 9.0.102/11.0.101, `/opt/mono-nx-sdk`) |
| Clean build | `rm -rf build out .cache/{src,tools}` then `bash native/mgruntime/build.sh` → exit 0, ~7.6 min (warm `.cache/dl`) |

Byte-level output is not perfectly reproducible across full rebuilds (two
clean-ish builds produced identical sizes with different ELF/NRO SHA-256,
likely timestamps in the managed build / AOT objects); the hashes above are
from the final clean build whose NRO was re-verified in NeXium.

---

## 2. Stage 1 — sources fetched and pinned

`native/mgruntime/build.sh` downloads into `.cache/dl/`, verifies every SHA-256
and extracts into `.cache/src/`:

| Input | Pin | SHA-256 of tarball |
|---|---|---|
| MonoGame (`MonoGame/MonoGame`) | tag `v3.8.6.1` exactly | `dac6605f7a4fbd278f39ca2ef3ee345b4a3d88b03eda060e402973191547c925` |
| devkitPro/SDL (`switch-sdl-2.28`, SDL 2.28.5 + Switch drivers) | commit `0738d3c9f6993875e2f3dd0e8cc0bb4ae4440b4e` | `888b7641c08b878d7b856bae87ac85ac0a6235d73e375ca024449e14bd497412` |
| volk (MonoGame submodule) | `3a8068a57417940cf2bf9d837a7bb60d015ca2f1` | `d3ef910747001d583e2025927595cea2acf5c9fff1b443a8bb5bd96331f3a2e2` |
| VMA (MonoGame submodule) | `0e89587db3ebee4d463f191bd296374c5fafc8ea` | `26f8029743343a73d3f9c456fcf44cd79efd36c1bb4a88b717fbddcf68209e68` |
| Vulkan-Headers (MonoGame submodule) | `eaa319dade959cb61ed2229c8ea42e307cc8f8b3` | `700dcd2aeb3a7f7986998eae69a6a712bfaabf2524879328fe086c7132941411` |
| FAudio (MonoGame submodule pin, not terrabuilder's `41bfee9`) | `8a87fdc9242a7b507cf5c96c539334a1760c1ec7` | `250ce60de23b00285352d2eb797e2701fe34ba6deff19ffeef79e854bf64a80c` |
| stb (MonoGame submodule) | `f58f558c120e9b32c217290b80bad1a0729fbb2c` | `be1a5dad9ac38f42ef8abf00bd7db776101661b77603f832fcc0bae843d82846` |
| StbImageSharp (submodule, csproj only) | `0ec6394bb7184e0576a3fa2e382a487c7ee82e9b` | `24cfef1285cb5aeb38195c5f59df3cb13a8393b36185ac857a1163cb993047b7` |
| StbImageWriteSharp (submodule, csproj only) | `c14f96af618175c73c1cbedbf613c6a0d3c996ee` | `bbd51c9f0f8f7a46f846f9293d9d4eba75a659f8435ddce7aa892b6ff3ba668f` |
| turbo-switch-vulkan v2.0 standard (zip) | release `v2.0` | `c3eb5c64e343fa65edbe2705c315f1de103a42e6c6e9c31ed990388f876d22c5` (inner `libvulkan.a` `0490c878…75a8`) |
| dotnet-mgfxc (NuGet tool) | version `3.8.6.1` (matches tag; **not hash-pinned**, NuGet package restore) | — |

Submodule revisions were read from the GitHub git-tree API for the `v3.8.6.1`
tag (`76ed1c24…`); the GitHub tarball contains empty submodule directories, so
each pinned submodule is downloaded separately and overlaid into the staged
tree (`native/monogame/external/{volk,vma,vulkan-headers,faudio}`,
`external/stb`, `ThirdParty/StbImage{Sharp,WriteSharp}`).

Inspection of the v3.8.6.1 native runtime confirmed the research report's
layout (`premake5.lua` `desktopvk` = common + sdl + vulkan + faudio; C ABI
headers `api_MG*.h`; 172 `[DllImport("mgruntime", EntryPoint = "MGP_*" …)]`
P/Invoke entry points across the compiled Native platform sources). Two
differences from the research report surfaced during the build (see §4):
the `.vk.mgfxo.h` stock-effect headers are **not** in the tag (generated by
`mgfxc /Profile:Vulkan`), and `MGP_Platform_StartRunLoop` is declared and
P/Invoked but not implemented in v3.8.6.1.

---

## 3. Stage 2 — native libraries

### 3.1 SDL2 with Switch Vulkan WSI (`patches/sdl2-vulkan.patch`)

Built from `devkitPro/SDL` `switch-sdl-2.28` @ `0738d3c9…` (SDL 2.28.5 with the
devkitPro Switch video/audio/joystick/timer drivers) using the devkitPro
PKGBUILD configure flags (`--host=aarch64-none-elf --disable-shared --enable-static
--enable-audio --enable-joystick --disable-power --disable-filesystem
--enable-cpuinfo --enable-pthreads --enable-timers --enable-video`). Configure
summary: `Audio drivers: switch`, `Video drivers: switch_opengles2 switch_vulkan`.

Patch contents (7 KB + new files, `w` files):

| File | Change |
|---|---|
| `configure.ac`, `configure` | Switch host block defines `SDL_VIDEO_VULKAN 1` (the generic Vulkan check disables it when `have_loadso != yes`), reports `switch_vulkan` in the summary, and adds `-DSDL_SWITCH_VULKAN_ONLY` to `EXTRA_CFLAGS` |
| `src/video/SDL_vulkan_internal.h` | Allows `SDL_LOADSO_DISABLED`/`SDL_LOADSO_DUMMY` when `SDL_VIDEO_DRIVER_SWITCH` (there is no loader/`dlopen` on Horizon); defines `VK_USE_PLATFORM_VI_NN` for the Switch driver so SDL's bundled `vulkan.h` includes `vulkan_vi.h` |
| `src/video/switch/SDL_switchvulkan.c/.h` (new) | `SWITCH_Vulkan_LoadLibrary` (no-op for the statically linked loaderless `libvulkan.a`; sets `vkGetInstanceProcAddr` to the strong `vkGetInstanceProcAddr` symbol from `libvulkan.a`, resolves `vkEnumerateInstanceExtensionProperties` via it, sets `loader_loaded`), `SWITCH_Vulkan_UnloadLibrary`, `SWITCH_Vulkan_GetInstanceExtensions` (returns `VK_KHR_surface` + `VK_NN_vi_surface`, accepts `window == NULL` as MonoGame calls it), `SWITCH_Vulkan_CreateSurface` (calls the strong `vkCreateViSurfaceNN(instance, VkViSurfaceCreateInfoNN{ .window = nwindowGetDefault() })`) |
| `src/video/switch/SDL_switchvideo.c` | Registers the four `Vulkan_*` device callbacks; `SWITCH_CreateWindow` has a Vulkan branch that does not require `_this->egl_data` and does not create an EGL surface (still calls `nwindowSetDimensions`); EGL destroy/recreate paths only run when `egl_surface != EGL_NO_SURFACE` (calloc zero = `EGL_NO_SURFACE`). `#ifndef SDL_SWITCH_VULKAN_ONLY` guards around GL function-pointer registration and every `SDL_EGL_*` call (see §4.6) |

SDL's always-compiled `SDL_Vulkan_*` public API (`src/video/SDL_video.c`,
`src/video/SDL_vulkan_utils.c`) then dispatches to the Switch driver. The
Switch SDL window is never EGL-backed for `SDL_WINDOW_VULKAN`; the NVK WSI owns
the default `NWindow` from `vkCreateSwapchainKHR` onwards (the launcher never
initialises the libnx console — §4.7).

Pinned devkitPro `switch-sdl2` 2.28.5 package (portlibs `libSDL2.a`) was **not**
used: it has no Vulkan window path and its `SWITCH_CreateWindow` requires EGL.

### 3.2 FAudio (`out/libFAudio.a`)

Built from the MonoGame-pinned FAudio source (`external/faudio`) with
`$DEVKITPRO/cmake/Switch.cmake`:

```
cmake -S .../faudio -B build/faudio -DCMAKE_TOOLCHAIN_FILE=$DEVKITPRO/cmake/Switch.cmake \
  -DCMAKE_BUILD_TYPE=Release -DCMAKE_INSTALL_PREFIX=build/faudio-install \
  -DBUILD_SHARED_LIBS=OFF -DBUILD_SDL3=OFF -DBUILD_UTILS=OFF -DBUILD_TESTS=OFF \
  -DSDL2_INCLUDE_DIRS="<sdl2-prefix>/include;<sdl2-prefix>/include/SDL2" \
  -DSDL2_LIBRARIES=<sdl2-prefix>/lib/libSDL2.a
```

Clean build with GCC 15.2, no errors; `libFAudio.a` = 1,771,018 B (target
`FAudio-static`, SDL2 backend, CMake target name `FAudio-static`).
`MGA_faudio.cpp` compiled against it unchanged. Audio is **not** exercised by
the smoke NRO; terrabuilder's `nx_audio.c` SDL audio wrap flags are not applied
yet.

### 3.3 Vulkan stock-effect headers

`MGG_Vulkan.cpp` `#include`s six `*.vk.mgfxo.h` headers that are generated at
MonoGame build time by `BuildShadersVulkanTask` via `mgfxc <fx> <out> /Profile:Vulkan`
(`Tools/MonoGame.Effect.Compiler`, DXC → SPIR-V). They are not in the git tag.
`build.sh` installs the pinned NuGet tool `dotnet-mgfxc 3.8.6.1` into
`.cache/tools/mgfxc` and compiles the six `MonoGame.Framework/Platform/Graphics/Effect/Resources/*.fx`
files (`AlphaTestEffect`, `BasicEffect`, `DualTextureEffect`,
`EnvironmentMapEffect`, `SkinnedEffect`, `SpriteEffect`) into
`build/src/MonoGame-3.8.6.1/native/monogame/vulkan/*.vk.mgfxo.h`. All six
compiled cleanly (e.g. `SpriteEffect.vk.mgfxo.h` 16,972 B, `BasicEffect` 574,984 B).

### 3.4 `libmgruntime.a` (`patches/monogame-switch.patch`)

Sources compiled: `common/{MGI,MGM,MG_Asset,mg_audio,mg_hash,mg_library,MG_Storage}.cpp`,
`sdl/MGP_sdl.cpp`, `vulkan/MGG_Vulkan.cpp`, `faudio/MGA_faudio.cpp` with
`aarch64-none-elf-g++ -std=gnu++17 -O2 -g -ffunction-sections -fdata-sections
-march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE -D__SWITCH__ -DMG_SDL2
-DMG_VULKAN -DMG_FAUDIO -DDLL_EXPORT -DNDEBUG -Wall -Wextra -Wno-unused-parameter
-Wno-missing-field-initializers` and the SDL2/FAudio/Vulkan-Headers/volk/VMA/stb
include dirs. No compile errors; the warnings are the pre-existing upstream
MonoGame ones (sign-compare, unused variable, `-Wreturn-type` in upstream
branches; nothing new from the patches).

Patch (`patches/monogame-switch.patch`, 2.8 KB):

1. **`vulkan/MGG_Vulkan.cpp` — no volk on Switch.** With `__SWITCH__`, include
   `vulkan/vulkan.h` with prototypes enabled (no `VK_NO_PROTOTYPES`), skip
   `VOLK_IMPLEMENTATION`/`<volk.h>`, skip `volkInitialize()`, and skip
   `volkLoadInstance(instance)`. All `vk*` calls resolve directly to the strong
   symbols exported by turbo's `libvulkan.a` (the same mechanism `native/vk-smoke`
   uses). See §4.1 for why `volkInitializeCustom` was not workable.
2. **`common/MG_Storage.cpp`** — guard `<sys/statvfs.h>`, `<fts.h>`, `<ftw.h>` with
   `#ifndef __SWITCH__` (newlib/libnx has no `fts.h`/`ftw.h`; the POSIX code only
   uses `opendir/readdir`), and make `MG_Storage_GetTotalSpace`/`GetFreeSpace`
   return 0 on `__SWITCH__` (no `statvfs` symbol in newlib or libnx).
3. **`sdl/MGP_sdl.cpp`** — add a no-op `MGP_Platform_StartRunLoop(MGP_Platform*)`
   definition. The function is declared in `api_MGP.h` and P/Invoked by
   `GamePlatform.Native.cs:306` for `GameRunBehavior.Asynchronous`, but v3.8.6.1
   has no definition anywhere in `native/monogame/` (the prebuilt Linux
   `libmgruntime.so` would have an unresolved symbol too). `MGP_Platform_Create`
   forces `behavior = MGGameRunBehavior::Synchronous`, so the managed `Game.Run()`
   drives `Platform.RunLoop()` and never calls it; the definition is only needed
   because `direct-pinvoke` AOT requires every referenced P/Invoke symbol to be
   linked.

Archive: `aarch64-none-elf-ar rcsD out/libmgruntime.a` (10,341,798 B; 173 exported
API functions, matching the 172 `EntryPoint` names found in the compiled managed
sources plus `MGP_Window_RecreateForGraphicsRetry`). Checked programmatically:
**0 of the 172 MonoGame P/Invoke entry points are missing from the archive**.

### 3.5 Build verification excerpts (final clean build)

```text
[mgruntime] toolchain: aarch64-none-elf-g++ (devkitA64) 15.2.0
[mgruntime] sha256 ok: all pinned sources
[mgruntime] patching MonoGame (patches/monogame-switch.patch)
[mgruntime] patching SDL2 (patches/sdl2-vulkan.patch)
[mgruntime]   Audio drivers   : switch
[mgruntime]   Video drivers   : switch_opengles2 switch_vulkan
[mgruntime] SDL2: 9492286 bytes
[mgruntime] FAudio: 1771018 bytes
[mgruntime] mgfxc SpriteEffect.fx (/Profile:Vulkan)
[mgruntime] compiling libmgruntime (10 sources)
[mgruntime] libmgruntime: 10341798 bytes, 155 exported API symbols
```

Key ELF symbols (`aarch64-none-elf-nm build/smoke/mg-smoke.elf | grep -wE …`):

```text
0000000000b993d0 T MGG_GraphicsDevice_Clear
0000000000ba5970 T MGG_GraphicsDevice_Present
0000000000ba2c50 T MGG_GraphicsSystem_Create
0000000000ba6aa0 T MGP_Platform_Create
0000000000ba6c10 T MGP_Platform_StartRunLoop
0000000000b91a50 T mg_smoke_log
00000000026f0260 D mono_aot_module_mg_smoke_info
00000000026f04d0 D mono_aot_module_MonoGame_Framework_info
0000000000d579f0 t nvk_switch_get_scanout_layout
0000000000bef7a0 T SWITCH_Vulkan_CreateSurface
0000000000bef780 T SWITCH_Vulkan_GetInstanceExtensions
0000000000ca83f0 T vkCreateViSurfaceNN
0000000000d110c0 t wsi_switch_init_wsi
```

`undefined symbols in final ELF: 0`; NRO contains the strings `VK_NN_vi_surface`,
`mg-smoke: PASSED`, `MGP_Platform_Create`.

---

## 4. Obstacles found and how they were solved

| # | Obstacle | Evidence | Resolution |
|---|---|---|---|
| 1 | **volk's global function pointers collide with turbo's static `vulkan-dispatch.o`.** The research recommended `volkInitializeCustom(&vkGetInstanceProcAddr)`, but `volk.c` (included via `#define VOLK_IMPLEMENTATION` in `MGG_Vulkan.cpp`) defines global variables named `vkCreateInstance`, `vkGetInstanceProcAddr`, … (`PFN_vk* vk*;`). turbo's `libvulkan.a` member `vulkan-dispatch.o` defines the same names as strong `T` functions. As soon as any `vulkan-dispatch.o` symbol is pulled in (e.g. `vkCreateViSurfaceNN` from the SDL WSI), the link fails with multiple definitions, and inside the TU `vkGetInstanceProcAddr` is the variable, not the function. | `nm -A libvulkan.a`: `vulkan-dispatch.o: T vkCreateInstance/vkGetInstanceProcAddr/vkCreateViSurfaceNN/…`; volk `volk.c:2256` `PFN_vkGetInstanceProcAddr vkGetInstanceProcAddr;` | On `__SWITCH__`, bypass volk entirely and call the `vk*` entry points directly (prototypes enabled, `VK_NO_PROTOTYPES` not defined); VMA's `VMA_STATIC_VULKAN_FUNCTIONS=1` path also uses the declared symbols. Cross-checked all 91 `vk*` identifiers in `MGG_Vulkan.cpp` and 45 in `vk_mem_alloc.h` against the archive's `T vk*` symbols: all present. |
| 2 | **`MGP_Platform_StartRunLoop` missing in v3.8.6.1** (declared in `api_MGP.h:35`, P/Invoked at `GamePlatform.Native.cs:306`, no definition in `native/monogame/`). | recursive grep of `native/monogame` → only `api_MGP.h`; `nm out/libmgruntime.a` before fix: absent | Added a no-op stub in `MGP_sdl.cpp` (patch hunk 3). `MGP_Platform_Create` forces `Synchronous` (`MGP_sdl.cpp:231`), so `Game.Run()` uses `Platform.RunLoop()` and never calls it; the symbol is needed for `direct-pinvoke` linking. |
| 3 | **`MG_Storage.cpp` POSIX branch**: `<fts.h>`/`<ftw.h>` missing in newlib; `statvfs` missing in newlib + libnx. | compile error `fts.h: No such file`; `aarch64-none-elf-nm libc.a/libnx.a` has only libnx-internal `fsdev_statvfs` (not exported) | Guard the includes; `GetTotalSpace`/`GetFreeSpace` return 0 on `__SWITCH__` (patch hunk 2). |
| 4 | **`-std=c++17` breaks upstream code on newlib**: `minivorbis.h` uses `alloca()` and `MGA_faudio.cpp` uses `M_PI`; newlib hides both under `__STRICT_ANSI__` (its `stdlib.h` includes `<alloca.h>` only `#ifndef __STRICT_ANSI__`, `math.h` has `M_PI` under `__BSD_VISIBLE \|\| __XSI_VISIBLE`). | compile errors `'alloca' was not declared`, `'M_PI' was not declared`; probing `-std=gnu++17` fixes both without source changes | Build with `-std=gnu++17` (C++17 with GNU visibility). |
| 5 | **`.vk.mgfxo.h` stock-effect headers not in the source tarball** — generated by `BuildShadersVulkanTask` (mgfxc `/Profile:Vulkan`, DXC → SPIR-V). | `MGG_Vulkan.cpp:9-14` includes them; not found in the tag | `build.sh` installs the pinned NuGet `dotnet-mgfxc 3.8.6.1` tool and compiles the six `.fx` files in the staged tree before compiling `MGG_Vulkan.cpp`. |
| 6 | **devkitPro `switch-sdl2` has no Vulkan** (`SWITCH_CreateWindow` requires EGL; `SDL_VIDEO_VULKAN` disabled without loadso; `SDL_vulkan_internal.h` `#error`s on `SDL_LOADSO_DUMMY`). | `src/video/switch/SDL_switchvideo.c` (portlibs 2.28.5 / devkitPro/SDL) | Patched SDL2: define `SDL_VIDEO_VULKAN 1` for the Switch host, relax the loadso `#error`, add `SDL_switchvulkan.c` (`vkCreateViSurfaceNN(nwindowGetDefault())`, extensions `VK_KHR_surface` + `VK_NN_vi_surface`, accepts `window == NULL`), Vulkan branch in `SWITCH_CreateWindow`, register the four `Vulkan_*` callbacks. SDL's `SDL_Vulkan_*` entry points are compiled unconditionally in `SDL_video.c`/`SDL_vulkan_utils.c` and dispatch through those pointers. |
| 7 | **Mesa 20.1 `libEGL.a` (switch-mesa portlib) collides with Mesa 26.2 `libvulkan.a` (turbo)** — linking `-lEGL -lglapi -ldrm_nouveau` fails with dozens of `multiple definition of _mesa_double_add_rtz / util_copy_rect / util_format_*` (both are Mesa util/softfloat code). Without `-lEGL`, SDL's `SDL_egl.o` leaves `egl*` undefined because `SDL_switchvideo.o` references `SWITCH_GLES_*`/`SDL_EGL_*` (only `SDL_switchvideo.o` and `SDL_switchopengles.o` reference them). | first link attempt: multiple-definition list; second: `SDL_egl.o: undefined reference to eglGetDisplay…`; `nm -A libSDL2.a` shows only `SDL_switchvideo.o`/`SDL_switchopengles.o` reference `SDL_EGL_*` | Added `SDL_SWITCH_VULKAN_ONLY` (configure `EXTRA_CFLAGS -DSDL_SWITCH_VULKAN_ONLY`) guarding GL callback registration and EGL calls in `SDL_switchvideo.c`. Then `SDL_switchopengles.o`/`SDL_egl.o` are not pulled in and no EGL library is linked; Mesa 26.2 `libvulkan.a` is the only Mesa in the NRO. |
| 8 | **SDL Vulkan window creation path**: `SDL_CreateWindow(SDL_WINDOW_HIDDEN\|SDL_WINDOW_VULKAN)` calls `SDL_Vulkan_LoadLibrary(NULL)` and checks `_this->Vulkan_CreateSurface`; `SWITCH_CreateWindow` previously required EGL. | `src/video/SDL_video.c:1656-1664`; `SDL_switchvideo.c` | `SWITCH_CreateWindow` Vulkan branch calls only `nwindowSetDimensions(nwindowGetDefault(), w, h)` (no EGL); `SWITCH_Vulkan_LoadLibrary` returns 0 without dlopen (sets `loader_loaded`, `vkGetInstanceProcAddr` = strong `libvulkan.a` symbol). |
| 9 | **libnx console vs NVK WSI on the default `NWindow`.** vk-smoke had to `consoleExit()` before `vkCreateSwapchainKHR` (and crashed when logging to stdout afterwards). | `docs/research/vk-smoke-nro.md` §5.1/§4.2.1 | The mg-smoke launcher never calls `consoleInit()`: mono-nx `file_io_redirect` replaces the stdout/stderr devoptabs with a file writer (`io_util.c:152-172`), so `printf`/`std::cout`/stderr in mgruntime/SDL/MonoGame go to `sdmc:/switch/StardewMAPI-nx/mg-smoke.log` and the console framebuffer is never registered on the `NWindow`. The WSI takes the NWindow at swapchain creation (NeXium log: `IGBP::RequestBuffer/SetPreallocatedBuffer` 3 slots of 1280×720, `QueueBuffer swap_interval=1`). |
| 10 | **Clean exit on hardware**: bare `svcExitProcess()` shows an app error dialog; NeXium never terminates after the applet-exit IPC. | `docs/research/hello-aot-nro.md` §4.3/§5.2 | `aot_config.ini`: `exit_process_on_end = true` → `application_terminate()` → `application_force_exit()` (`__nx_applet_exit_mode = 1; exit(0);`). Under NeXium the guest then sleeps in `_appletInfiniteSleepLoop` (log: `spin-detected … svcSleepThread`), so the emulator is killed after the `PASSED` line. |
| 11 | **ILLink / AOT of the managed Native platform** | see §5 | Trimmed 13 DLLs with the mono-nx SDK descriptors, 4 benign framework warnings (IL2026 ×3 in CoreLib, IL2100 in the SDK XML); `MonoGame.Framework.dll` 762,368 → 154,624 B; no descriptors needed for the smoke. `mono-aot-cross --aot=full,static,direct-icalls,direct-pinvoke`: `MonoGame.Framework.dll` 1986/1991 methods, `mg-smoke.dll` 8/8, CoreLib 21634/22003, 13 modules total. |

---

## 5. Stage 3 — managed MonoGame + smoke NRO

`native/mgruntime/smoke/`:

| File | Purpose |
|---|---|
| `App/App.csproj`, `App/Program.cs` | net9.0 Exe `mg-smoke`: `Program.Main` → `new SmokeGame()` + `Run()`; `SmokeGame : Game` with `GraphicsDeviceManager` 1280×720, `PreferredDepthStencilFormat = None`, fixed 60 Hz step, `Draw()` → `GraphicsDevice.Clear(Color.CornflowerBlue)`; logs markers through `[DllImport("__Internal")] mg_smoke_log(string)`; exits after 300 draws (`Exit()`). |
| `global.json` | pins .NET SDK 9.0.102 (same as `native/hello`) |
| `main.c` | adapted from `native/hello/main.c` (exelix11/mono-nx MIT): `mkdir("sdmc:/switch/StardewMAPI-nx")`, `romfsInit`, `chdir("romfs:/")`, `application_initialize("romfs:/aot_config.ini")`, register 13 AOT modules (`mono_symbols.h`, CoreLib first), `MONO_AOT_MODE_FULL`, `mono_jit_init`, `mono_domain_assembly_open("/mg-smoke.dll")`, `mono_jit_exec`, `mono_jit_cleanup`, `romfsExit`, `application_terminate`. `u32 __nx_applet_type = AppletType_Application; size_t __nx_heap_size = 0;` (full-memory profile, as in vk-smoke). Defines `mg_smoke_log()` → `io_debugf("%s", msg)` (svcOutputDebugString + log file). |
| `aot_config.ini` | ICU `romfs:/icudt77l.dat`, `assembly_dir = /`, `default_assembly = /mg-smoke.dll`, `file_io_redirect = sdmc:/switch/StardewMAPI-nx/mg-smoke.log`, `exit_process_on_end = true` |
| `shared/` | verbatim copy of `native/hello/shared/` (exelix11/mono-nx `native/shared` + inih; MIT/BSD-3-Clause; see `shared/LICENSE`, `shared/README.md`) |
| `build_smoke.sh` | container-side build called by `../build.sh` (9 steps below) |

`smoke/build_smoke.sh` steps (all run inside `stardewmapi-nx-toolchain:20260219-rel3`):

1. `dotnet build MonoGame.Framework/MonoGame.Framework.Native.csproj -c Release`
   (`netstandard2.1`, `NATIVE` defined) → `build/mgmanaged/bin/Release/MonoGame.Framework.dll`
   (762,368 B; 29 upstream nullable/doc warnings, 0 errors), copied to
   `smoke/App/lib/` (git-ignored).
2. `dotnet build smoke/App/App.csproj -c Debug` (SDK 9.0.102 via `smoke/global.json`)
   → `smoke/App/bin/Debug/net9.0/mg-smoke.dll` (7,168 B).
3. ILLink trim with the SDK descriptors/attributes and
   `--feature System.Resources.UseSystemResourceKeys true`, search dirs mono-nx SDK
   `mono/libnx.arm64.Debug` + `runtime/net9.0-libnx-Debug-arm64` + `smoke/App/lib`
   → 13 trimmed DLLs (`mg-smoke`, `MonoGame.Framework` 154,624 B, CoreLib, Console
   not pulled because the app uses `mg_smoke_log`, Collections, Concurrent,
   ComponentModel(+TypeConverter), DiagnosticSource, Linq, ObjectModel, Runtime,
   Serialization.Formatters/Primitives). 4 warnings only (IL2026 ×3 from CoreLib
   features / IL2100 from the SDK link-attributes wildcard).
4. `mono-aot-cross --aot=full,static,direct-icalls,direct-pinvoke,tool-prefix=aarch64-none-elf-`
   for every trimmed DLL with `--path=` for trimmed/BCL/Mono dirs. Module sizes:
   CoreLib 31,638,952 B, DiagnosticSource 5,321,256 B, Collections.Concurrent
   3,827,536 B, MonoGame.Framework 2,393,720 B, mg-smoke 39,808 B, rest tiny.
5. RomFS: 13 trimmed DLLs + `icudt77l.dat` (31,895,376 B) + `aot_config.ini`.
6. `build/smoke/mono_symbols.h` generated from `Linking symbol:` lines (CoreLib first).
7. Compile `main.c` (our C: `-Wall -Wextra` clean), `shared/{core,heap,io_shims,io_util}.c`,
   `shared/third_party/ini/ini.c` (`-Wno-unused-parameter`), turbo
   `stubs/switch_elf_stubs.c`, all with `-g -O2 -ffunction-sections -fdata-sections
   -march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE -D__SWITCH__
   -DU_DISABLE_RENAMING=1 -DDLSHIM_DISABLE=1`.
8. Link (single `--start-group`): `build/smoke/aot/*.o` + `objs/*.o` +
   `out/libmgruntime.a`, `out/libSDL2.a`, `out/libFAudio.a`, `-lvulkan -lexpat
   -lzstd -lz -lnx -lstdc++ -lm -pthread` (from `.cache/turbo/lib`), Turbo's
   `switch_elf_stubs.o`, the three `libSystem.*.Native.a`, `libicui18n.a`,
   `libicuuc.a`, `libicudata.a`, `libmonosgen-2.0.a`, the four mono component
   stub libs, `libz.a`, with `-specs=$DEVKITPRO/libnx/switch.specs`,
   `-Wl,--gc-sections`. **No EGL/glapi/drm_nouveau** (see §4.7). **0 undefined
   symbols.**
9. `nacptool --create "StardewMAPI-nx MonoGame Vulkan Smoke" …` + `elf2nro …
   --romfsdir=build/smoke/romfs` → `out/mg-smoke.nro` (75,252,016 B).

Direct-pinvoke coverage: `MonoGame.Framework.dll` + `mg-smoke.dll` P/Invokes are
resolved at AOT time to direct calls; every one of the 172 `mgruntime` entry
points exists in `out/libmgruntime.a` and `mg_smoke_log` in `main.o`, so the
link succeeds with no `dlshim` (`-DDLSHIM_DISABLE=1`).

---

## 6. Runtime verification

### 6.1 NeXium 0.1.0 — PASS (final clean-build NRO)

Harness (isolated data root, fresh dir; kill own PID after 22 s because the
applet-exit path sleeps under NeXium; delete the migrated
`%APPDATA%\NeXium\NRO\mg-smoke.nro` before and after):

```powershell
$env:NEXIUM_DATA_ROOT = 'C:\Users\DreadLord\AppData\Local\Temp\opencode\mgruntime\nexium-data-final'
$env:NEXIUM_DIAG = 'lite'; $env:NEXIUM_LOG_LEVEL = 'debug'
$p = Start-Process 'C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe' `
  -ArgumentList 'C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\native\mgruntime\out\mg-smoke.nro' `
  -WorkingDirectory 'C:\Users\DreadLord\Downloads\nexium-windows-x86_64' -PassThru
Start-Sleep -Seconds 22; Stop-Process -Id $p.Id -Force
```

Log: `...\mgruntime\nexium-data-final\logs\nexium-20261220-002316.log`
(420,199 B); SD trace `...\nexium-data-final\sdmc\switch\StardewMAPI-nx\mg-smoke.log`
(56 lines, full trace below).

`mg-smoke.log` (MonoGame's `printf`s and `mg_smoke_log`/`io_debugf` both land
here through mono-nx's file devoptab):

```text
--- starting log ---
libnx heap: 0x400000000-0x430000000 (768 MB)
mono heap: 0x430000000-0x460000000 (768 MB)
ICU initialized successfully. Default converter: UTF-8
CLDR version: 47.0.0.0
mg-smoke: registering AOT modules
mg-smoke: mono_jit_init
mg-smoke: Loading assembly /mg-smoke.dll
mg-smoke: mono_jit_exec
mg-smoke: managed Main start (args=0)
mg-smoke: SmokeGame constructed (SDL platform created)
Found 15 Vulkan instance extensions.
… (all 15 listed, including VK_KHR_get_physical_device_properties2, VK_EXT_debug_utils, VK_NN_vi_surface)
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
mg-smoke: LoadContent (no assets)
mg-smoke: Initialize: backbuffer 1280x720 format=Color depth=None
mg-smoke: update 1
mg-smoke: first frame cleared (CornflowerBlue)
mg-smoke: update 60
mg-smoke: draw 60/300
mg-smoke: update 120
mg-smoke: draw 120/300
mg-smoke: update 180
mg-smoke: draw 180/300
mg-smoke: update 240
mg-smoke: draw 240/300
mg-smoke: update 300
mg-smoke: draw 300/300
mg-smoke: 300 frames drawn, calling Exit()
mg-smoke: PASSED managed Main end rc=0
mg-smoke: managed Main returned
Terminating application
```

NeXium log `OutputDebugString` lines (timestamped; `io_debugf` also emits every
`mg-smoke:` marker to `svcOutputDebugString`):

```text
[00:23:18.372] OutputDebugString: mg-smoke: managed Main start (args=0)
[00:23:18.523] OutputDebugString: mg-smoke: SmokeGame constructed (SDL platform created)
[00:23:19.290] OutputDebugString: mg-smoke: LoadContent (no assets)
[00:23:19.309] OutputDebugString: mg-smoke: Initialize: backbuffer 1280x720 format=Color depth=None
[00:23:19.362] OutputDebugString: mg-smoke: first frame cleared (CornflowerBlue)
[00:23:24.346] OutputDebugString: mg-smoke: draw 300/300
[00:23:24.346] OutputDebugString: mg-smoke: 300 frames drawn, calling Exit()
[00:23:24.571] OutputDebugString: mg-smoke: PASSED managed Main end rc=0
[00:23:24.572] OutputDebugString: mg-smoke: managed Main returned
[00:23:24.581] OutputDebugString: Terminating application
```

Pacing: first clear at `00:23:19.362`, draw 300 at `00:23:24.346` → **4.98 s
for 300 frames = 60.2 Hz**; frames 60..300 are logged 1.000 s apart.

NeXium-side GPU/buffer-queue evidence (1 Hz counters; excerpt):

```text
[00:23:19.963] [gpu] gpfifo_submits=52 (+48/s) … mw3d draws=0 clears=37 (+37) | fences=51 (+48)
[00:23:19.963] [fb]  rb=3 deq=37 q=36 submit=36 drain=35 vsync=0 | nvmaps create=38 alloc=38
[00:23:20.963] [gpu] gpfifo_submits=112 (+59/s) … clears=98 (+61) | fences=112 (+61)
…
[00:23:37.978] [gpu] gpfifo_submits=315 (+0/s) … clears=301 (+0/s) | fences=315 (+0/s)
[00:23:37.978] [fb]  rb=3 deq=301 q=300 submit=300 drain=300 vsync=0 | nvmaps create=38 alloc=38 | frame_q_depth=0
```

i.e. one `mw3d` render-pass clear + one `vkQueueSubmit` per frame, and the NVK
WSI's `NWindow` buffer queue dequeued/queued/presented 300 1280×720 images
(`IGBP::SetPreallocatedBuffer binder=256 slot=0/1/2 nvmap_id=29/30/31`,
`IGBP::QueueBuffer binder=256 swap_interval=1`,
`ordered present falling back to guest bytes #0/#1/#2`). Error lines
(`unknown ioctl`, `NotImplemented`, `UNHANDLED`, `[ERROR]`, `FAILED`,
`Fatal :`): **0**. After `Terminating application` the guest sleeps in libnx's
applet-exit path (`[spin-detected] … svcSleepThread`), exactly like
`native/hello` under NeXium; the emulator was killed after the `PASSED` line.
`%APPDATA%\NeXium\NRO\mg-smoke.nro` was deleted after the run (folder empty).

An earlier run of the pre-clean build (same code, NRO SHA-256 `311bb98c…`) also
produced the identical PASS sequence and 300/60 Hz counters
(`...\mgruntime\nexium-data\logs\nexium-20261220-001127.log`).

### 6.2 Hardware — VERIFIED PASS (Switch V2 Mariko, HOS 23.6.0, UltraNX 3.1 R4)

`out/mg-smoke.nro` (75,252,016 B, SHA-256 `b977476a…ef0e3`) was copied with
`tools/mtp-tool` to the SD card as `/switch/StardewMAPI-nx/mg-smoke.nro` and
launched from hbmenu in **full-memory / title-takeover mode** (hold R).

**Result: PASS.** The screen showed a solid CornflowerBlue (1280×720) for about
5 seconds, then the app exited **cleanly back to the console menu with no error
dialog**. `sdmc:/switch/StardewMAPI-nx/mg-smoke.log` read back over MTP
(1,979 B):

```text
--- starting log ---
libnx heap: 0x225819a000-0x22ba800000 (1574 MB)
mono heap: 0x22ba800000-0x231ca00000 (1570 MB)
ICU initialized successfully. Default converter: UTF-8

CLDR version: 47.0.0.0

mg-smoke: registering AOT modules
mg-smoke: mono_jit_init
mg-smoke: Loading assembly /mg-smoke.dll
mg-smoke: mono_jit_exec
mg-smoke: managed Main start (args=0)
mg-smoke: SmokeGame constructed (SDL platform created)
Found 15 Vulkan instance extensions.
...
Found 2 Vulkan instance extensions required by SDL.
- VK_KHR_surface
- VK_NN_vi_surface
Vulkan instance version: 1.4.354
WARNING: NVK is not a conformant Vulkan implementation, testing use only.
Selected GPU: NVIDIA Tegra X1 (GM20B) (NVK GM20B)
Supported Vulkan API version: 1.4.354
[nvk] c186 per-part measurement and draw improvements: available (NVK_SWITCH_DRAW) (clock 19200000 Hz)
[nvk] set 4 by differences (port): available (NVK_SWITCH_DYN_UBO_DELTA)
mg-smoke: LoadContent (no assets)
mg-smoke: Initialize: backbuffer 1280x720 format=Color depth=None
mg-smoke: update 1
mg-smoke: first frame cleared (CornflowerBlue)
mg-smoke: update 60
mg-smoke: draw 60/300
mg-smoke: update 120
mg-smoke: draw 120/300
mg-smoke: update 180
mg-smoke: draw 180/300
mg-smoke: update 240
mg-smoke: draw 240/300
mg-smoke: update 300
mg-smoke: draw 300/300
mg-smoke: 300 frames drawn, calling Exit()
mg-smoke: PASSED managed Main end rc=0
mg-smoke: managed Main returned
Terminating application
```

The SD payload (`mg-smoke.nro`, `mg-smoke.log`) was deleted with
`tools/mtp-tool` after verification (`/switch/StardewMAPI-nx/` is empty). All
hardware-only risks from the pre-run draft passed: NVK drives the real display
through its `VK_NN_vi_surface` WSI (block-linear scanout), the full-memory heap
is active (libnx 1574 MB + mono 1570 MB), SDL window creation succeeds, and the
applet-exit cleanup (`mono_jit_cleanup` → `vkDestroyDevice`) returns to the
menu cleanly.

---

## 7. Next steps

1. **`mg-smoke.nro` confirmed on hardware** — PASS as in §6.2.
2. **Stock-effect pipeline rung**: draw with `SpriteBatch`/`BasicEffect` using
   the mgfxc-generated `.vk.mgfxo.h` bytecode so `vkCreateGraphicsPipelines` +
   NAK shader compile runs on target (vk-smoke and mg-smoke only exercised
   clear; `MGG_Shader_Create` already embeds the SPIR-V).
3. **Input & audio rungs**: SDL GameController events → MonoGame `Input`
   (`MGP_sdl.cpp`); FAudio mastering voice (`MGA_System_Create`) and apply
   terrabuilder-style `nx_audio.c` wraps (`SDL_OpenAudioDevice` period 1024,
   core-2 thread priority, `audrenWaitFrame`) — not yet ported/needed for clear.
4. **MonoGame.Framework.dll DesktopVK + Stardew**: the built Native assembly is
   the replacement candidate for Stardew's MonoGame; plan XNB custom-effect
   audit (`ShaderProfile.Vulkan` requires recompiling `.fx`), docked/undocked
   swapchain resize, DesktopVK no-worker-thread asset loads, pipeline-cache
   persistence (`VK_PIPELINE_CACHE` save/load; NAK ~7 ms/pipeline on GM20B).
5. **Build hygiene**: consider pinning the `dotnet-mgfxc` NuGet package hash or
   building `Tools/MonoGame.Effect.Compiler` from the pinned tree instead of
   `dotnet tool install`; determinism of ELF/NRO hashes across rebuilds;
   apply `nx_audio.c` and evaluate a `dlshim` (`DLSHIM_DISABLE=0`) variant if a
   managed P/Invoke to a non-`mgruntime` library ever appears (remaining
   candidates: `libc`, `dl`, Steam stubs, etc. — none compiled into this
   Native build except the 172 `mgruntime` entry points + `mg_smoke_log`).
6. **Coordinator**: add the attribution entries from `native/mgruntime/README.md`
   (MonoGame Ms-PL, dotnet-mgfxc Ms-PL, SDL2 zlib, FAudio zlib, turbo/Mesa MIT,
   Vulkan-Headers Apache-2.0, volk MIT, VMA MIT, stb, StbImageSharp/
   StbImageWriteSharp, mono-nx MIT, inih BSD-3-Clause) to
   `THIRD_PARTY_NOTICES.md`.

---

## 8. Evidence trail

| Item | Path |
|---|---|
| Sources | `native/mgruntime/{build.sh,README.md,.gitignore}`, `patches/{sdl2-vulkan,monogame-switch}.patch`, `smoke/{main.c,aot_config.ini,global.json,build_smoke.sh,App/App.csproj,App/Program.cs,shared/}` |
| Build cache (git-ignored) | `native/mgruntime/.cache/{dl,src,tools,turbo}` |
| Build outputs (git-ignored) | `native/mgruntime/build/{src,sdl2-install,faudio-install,faudio,mgmanaged,mgobj,sdl2-*.log,faudio-*.log,mgfxc-*.log,smoke/}`, `native/mgruntime/out/{libmgruntime.a,libSDL2.a,libFAudio.a,mg-smoke.nro,include/mgruntime/}` |
| Clean build log | `C:\Users\DreadLord\AppData\Local\Temp\opencode\mgruntime\clean-build.log` |
| NeXium logs (isolated) | `...\mgruntime\nexium-data-final\logs\nexium-20261220-002316.log` (final), `...\mgruntime\nexium-data\logs\nexium-20261220-001127.log` (first build) |
| SD log in NeXium data root | `...\mgruntime\nexium-data-final\sdmc\switch\StardewMAPI-nx\mg-smoke.log` |
| Scratch scripts | `...\mgruntime\{mkpatch.py,check_ep.py,verify_artifacts.sh,try_*.sh,probe*.sh}` |
| SD card | `/switch/StardewMAPI-nx/mg-smoke.nro` (75,252,016 B) |
| `%APPDATA%\NeXium` | `NRO\mg-smoke.nro` migrated on each run and deleted afterwards; `NRO\` empty |
