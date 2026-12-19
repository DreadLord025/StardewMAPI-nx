# Vulkan (NVK) smoke-test NRO — build, NeXium boot, hardware test (Phase 2, item 2)

**Date:** 2026-12-19
**status: VERIFIED on real Switch V2 hardware (Mariko, HOS 23.6.0, UltraNX 3.1 R4) and in NeXium 0.1.0** — the raw Vulkan NVK `VK_NN_vi_surface` smoke NRO presents 300 frames (1280×720, RGBA8, FIFO, 3 swapchain images), prints `PASS` and exits cleanly back to hbmenu (no error dialog); see §4.2 for the hardware log. The first hardware run crashed and was diagnosed/fixed — see §4.2.1 (Data Abort in libnx `ConsoleSwRenderer_drawChar` because `smoke_write` kept writing to `stdout` after `consoleExit(NULL)`). Current NRO SHA-256 `5701cad1…1488`.

---

## 1. Result

| Item | Value |
|---|---|
| Output | `native/vk-smoke/out/vk-smoke.nro` (git-ignored) |
| NRO size | **15,114,296 bytes** (14.4 MiB) |
| NRO SHA-256 | `5701cad1d11e846c5aca69d63ae30751251e72a59e66c70ff9c4b31a50b71488` (final build: applet exit + stdout-after-consoleExit fix; earlier builds `d127c341…f797` = first NeXium PASS, `9717e31d…c925` = applet-exit build that crashed on hardware, see §4.2.1) |
| ELF | `native/vk-smoke/build/vk-smoke.elf`, 29,549,408 bytes, SHA-256 `71f84d58dda782bbf6ff744d5a2103aa2f4cb476dcc7fcb42e7287c0e5701461` |
| ELF size (`aarch64-none-elf-size`) | text 14,680,154 / data 411,280 / bss 32,408 (dec 15,123,842) |
| NACP | 16,384 bytes: title `StardewMAPI-nx Vulkan Smoke`, author `StardewMAPI-nx`, version `1.0.0` |
| Header layout | bytes `20 00 00 14 f0 00 00 00` at 0x0, ASCII `HOMEBREW` at **0x8**, `NRO0` at **0x10** (identical wrapper to `native/smoke`; NeXium: `Detected homebrew wrapper, NRO body starts at offset 16`, `magic=0x304f524e, version=0, size=15097856, file_offset=16`) |
| NRO body | size 15,097,856 (0xE66000): text `[0x0, 0x52e000)`, ro `[0x52e000, 0xe01000)`, data `[0xe01000, 0xe66000)`, bss 0x8000 |
| Assets | ASET header at file offset 0xE66000: icon 0 B, NACP 0x4000 B at 0xE66038, no RomFS (`ASET section present but romfs size is 0`) |
| Undefined symbols in ELF | **0** |
| Driver | `.cache/turbo/lib/libvulkan.a` from `turbo-switch-vulkan-v2.0-standard.zip`, 123,225,474 bytes, SHA-256 `0490c8780d04253e03c2af5cc14465680f60d9e2fab00ccbba3cbb2a92fc75a8` (matches turbo `VALIDATION.json`; Mesa 26.2.3 NVK, loaderless, `VK_NN_vi_surface` WSI) |
| Headers | Khronos Vulkan-Headers `v1.3.296` (Apache-2.0), tarball SHA-256 `e204e0b3c19f622d197df945737f5db913d6621830999b8578d34e80a7c90585`; its `include/vulkan/vulkan_vi.h` already defines `VK_NN_vi_surface`, `VkViSurfaceCreateInfoNN`, `vkCreateViSurfaceNN` |
| Toolchain | `devkitpro/devkita64:latest` (image ID `1fc388c3a0d3`), devkitA64 GCC 15.2.0, libnx, `nacptool`, `elf2nro` |

Key linked symbols (final ELF, `aarch64-none-elf-nm`): `main` (T), `vkCreateInstance`, `vkCreateViSurfaceNN`, `vkCreateSwapchainKHR`, `vkAcquireNextImageKHR`, `vkQueuePresentKHR`, `vkCmdBeginRenderPass` (all T, strong in `libvulkan.a`), `wsi_switch_init_wsi` (local t at 0x104b60), `nvk_switch_get_scanout_layout` (local t), `nwindowQueueBuffer` (T, libnx), `svcExitProcess`, `consoleInit`, `nxlinkConnectToHost`, `__nx_applet_type` (B). Strings `vk-smoke`, `VK_KHR_surface`, `VK_NN_vi_surface` are embedded in the NRO.

---

## 2. Sources added (`native/vk-smoke/`)

| Path | Purpose |
|---|---|
| `main.c` | Complete app (~1100 lines of C): logging, instance, VI surface, physical device / queue / device, swapchain + render pass + framebuffers + sync, 300-frame CLEAR + present loop with PLUS early exit and swapchain recreation, cleanup, console restore, `svcExitProcess()` |
| `build.sh` | Host/container dual-mode build (self re-exec in Docker, pinned downloads + SHA-256, compile, link, `nacptool` + `elf2nro`) |
| `README.md` | Layout, build, pins, hardware test, license notes |
| `.gitignore` | `.cache/`, `out/`, `build/`, `*.nro`, `*.elf`, `*.nacp`, `*.map`, `*.lst` |
| `docs/research/vk-smoke-nro.md` | This document |

Nothing else in the repository was modified (`THIRD_PARTY_NOTICES.md`, READMEs, solution untouched; no commit).

### 2.1 `main.c` flow (matches the plan and the `vulkan-triangle-test-switch` reference)

1. **Profile / heap**: `u32 __nx_applet_type = AppletType_Application; size_t __nx_heap_size = 0;` (as in `danfromtico/vulkan-triangle-test-switch`; NVK needs more memory than the default applet profile provides). `consoleInit(NULL)`; if `nxlinkConnectToHost(true, true)` succeeds (finite timeout; fails immediately with `ENETUNREACH` without `nxlink -s`) stdout/stderr go to the nxlink socket. Pad: `padConfigureInput(1, HidNpadStyleSet_NpadStandard)` + `padInitializeDefault`.
2. **Logging** (`smoke_log`): every line goes to `svcOutputDebugString` (NeXium with `NEXIUM_DIAG=lite` + `NEXIUM_LOG_LEVEL=debug`), to `stdout` + `consoleUpdate(NULL)` (libnx console screen, or nxlink socket), and is appended to `sdmc:/vk-smoke.log` (truncated at start) so hardware runs without a PC still leave a trace.
3. **Instance**: `vkEnumerateInstanceVersion` (logged), `vkEnumerateInstanceExtensionProperties` (all 15 listed, required names checked), `VkApplicationInfo.apiVersion = VK_API_VERSION_1_0`, extensions `VK_KHR_SURFACE_EXTENSION_NAME` + `VK_NN_VI_SURFACE_EXTENSION_NAME` (from `<vulkan/vulkan.h>` with `VK_USE_PLATFORM_VI_NN` and `<vulkan/vulkan_vi.h>`), `vkCreateInstance`.
4. **Surface**: `VkViSurfaceCreateInfoNN{ .sType = VK_STRUCTURE_TYPE_VI_SURFACE_CREATE_INFO_NN, .window = nwindowGetDefault() }` → `vkCreateViSurfaceNN` (direct strong symbol; no loader/`vkGetInstanceProcAddr` indirection needed with turbo's archive). `nwindowGetDimensions` is logged first.
5. **Physical device / queue**: device[0]; logs `deviceName`, `apiVersion`, `driverVersion` (decoded), `vendorID`, `deviceID`, `deviceType`; iterates queue families logging flags and `vkGetPhysicalDeviceSurfaceSupportKHR`; selects the first family with `VK_QUEUE_GRAPHICS_BIT` + present.
6. **Device**: checks `VK_KHR_swapchain` in `vkEnumerateDeviceExtensionProperties`. **The full list must be fetched** (NVK reports 172 device extensions; `VK_KHR_swapchain` is index 71 — a fixed 64-entry stack buffer misses it, see §5.2); the list is `malloc`'d for `total` entries. `vkCreateDevice` with one queue (priority 1.0) + `VK_KHR_swapchain`; `vkGetDeviceQueue`.
7. **Surface queries** (logged): caps, every format, every present mode. WSI returned `imageCount=3..3`, `currentExtent=1280x720`, `minExtent=1x1`, `maxExtent=16384x16384`, `currentTransform=1` (identity), `supportedCompositeAlpha=0x3` (OPAQUE\|PRE_MULTIPLIED), `supportedUsageFlags=0x8009f`; formats `VK_FORMAT_R8G8B8A8_UNORM` and `VK_FORMAT_B8G8R8A8_UNORM`, both `VK_COLOR_SPACE_SRGB_NONLINEAR_KHR`; present modes `FIFO` and `IMMEDIATE` — all exactly as `docs/research/monogame-vulkan.md` §2.2 describes.
8. **Console release**: `consoleExit(NULL)` right before `vkCreateSwapchainKHR` because libnx's console framebuffer is registered on the default `NWindow` (`framebufferCreate` → `nwindowSetDimensions`/`nwindowConfigureBuffer`) and the WSI's `vkCreateSwapchainKHR` calls `nwindowSetDimensions()` on that same `NWindow`, which fails while buffers are registered (WSI returns `VK_ERROR_INITIALIZATION_FAILED` on failure). The `vulkan-triangle-test-switch` example does the same ("Releasing console for triangle rendering...").
9. **Swapchain**: format preference RGBA8 UNORM → BGRA8 UNORM (with SRGB_NONLINEAR); present mode FIFO (IMMEDIATE only as fallback); `minImageCount = max(2, caps.minImageCount)` clamped to `maxImageCount` (→ 3 on the WSI); `imageExtent = caps.currentExtent` clamped to `[min, max]` (→ 1280×720); `imageUsage = COLOR_ATTACHMENT | TRANSFER_SRC | TRANSFER_DST` (only supported bits; 0x13 — same set MonoGame requests); `imageSharingMode = EXCLUSIVE`; `preTransform = caps.currentTransform`; `compositeAlpha = OPAQUE` (picker prefers OPAQUE → PRE_MULTIPLIED → POST_MULTIPLIED → INHERIT); `clipped = TRUE`. Fetches 3 images, creates 3 image views, 1 render pass (colour attachment `CLEAR`/`STORE`, `UNDEFINED → PRESENT_SRC_KHR`, one subpass, `SUBPASS_EXTERNAL → 0` dependency on `COLOR_ATTACHMENT_OUTPUT`/`COLOR_ATTACHMENT_WRITE`), 3 framebuffers and 3 render semaphores.
10. **Frame objects**: command pool (`RESET_COMMAND_BUFFER` flag), 1 primary command buffer, 1 acquire semaphore, 1 frame fence created `VK_FENCE_CREATE_SIGNALED_BIT`.
11. **Render loop** (300 frames): `appletMainLoop()`; `padUpdate` + `padGetButtonsDown & HidNpadButton_Plus` → early exit; wait frame fence → `vkAcquireNextImageKHR(UINT64_MAX, acquire_semaphore)` → `vkResetFences` → record (`vkResetCommandBuffer`, `vkBeginCommandBuffer(ONE_TIME_SUBMIT)`, `vkCmdBeginRenderPass` with `CLEAR` colour, `vkCmdEndRenderPass`, `vkEndCommandBuffer`) → `vkQueueSubmit` (wait acquire semaphore at `COLOR_ATTACHMENT_OUTPUT`, signal `render_semaphores[image_index]`, fence) → `vkQueuePresentKHR` (wait `render_semaphores[image_index]`). Colour per frame: `rgb = 0.5 + 0.5*cos(2π*(t + {0, 1/3, 2/3}))`, `t = frame/300` (red → green → blue → red, alpha 1.0). `VK_SUBOPTIMAL_KHR` is treated as success; `VK_ERROR_OUT_OF_DATE_KHR` (acquire or present) calls `recreate_swapchain()`: `vkDeviceWaitIdle`, destroy framebuffers/views/render pass/render semaphores, `vkCreateSwapchainKHR` with `oldSwapchain` = previous chain (destroyed after the new one succeeds), recreate everything (max 8 retries per frame). `vkDeviceWaitIdle` after the loop. Progress logged at frames 1, 60, 120, 180, 240, 300.
12. **Cleanup & exit**: destroy semaphores/fence/command pool/swapchain, surface, device, instance; `consoleInit(NULL)` to restore the console; on success print `[vk-smoke] PASS: 1280x720, VK_FORMAT_R8G8B8A8_UNORM, FIFO, 3 swapchain images, 300 frames presented`; on failure print `[vk-smoke] FAILED ...` and wait for PLUS; finally `svcExitProcess()` (SVC 7 — libnx's applet exit path sleeps waiting for the OS under NeXium, see `docs/research/hello-aot-nro.md` §5.2; SVC 7 terminates the process on hardware too).

No shaders, no pipeline, no descriptor sets: the frame is produced purely by the render pass `CLEAR`, so **no NAK shader compile** is exercised.

---

## 3. Build (reproducible)

Host (Git Bash on Windows), from the repo root:

```sh
bash native/vk-smoke/build.sh
```

Host side re-execs (see `build.sh`):

```sh
MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' docker run --rm --platform linux/amd64 \
  -e VK_SMOKE_IN_CONTAINER=1 \
  -v "C:/Users/DreadLord/Downloads/Nintendo/StardewMAPI-nx/native/vk-smoke:/work" -w /work \
  devkitpro/devkita64:latest /bin/bash /work/build.sh
```

`-e VK_SMOKE_IN_CONTAINER=1` is the host/container switch: probing `/opt/devkitpro`
is not usable here because devkitPro is also installed on the Windows host
(Git Bash maps it to `/opt/devkitpro`, where `aarch64-none-elf-gcc.exe` 16.1.0
exists and `unzip` does not).

### 3.1 Pinned downloads (into `native/vk-smoke/.cache/`, git-ignored)

| Input | URL | SHA-256 |
|---|---|---|
| `turbo-switch-vulkan-v2.0-standard.zip` (27,674,381 B) | `https://github.com/kkozhelin/turbo-switch-vulkan/releases/download/v2.0/turbo-switch-vulkan-v2.0-standard.zip` | `c3eb5c64e343fa65edbe2705c315f1de103a42e6c6e9c31ed990388f876d22c5` |
| `lib/libvulkan.a` inside (123,225,474 B) | — | `0490c8780d04253e03c2af5cc14465680f60d9e2fab00ccbba3cbb2a92fc75a8` |
| `Vulkan-Headers-1.3.296.tar.gz` (2,358,613 B) | `https://github.com/KhronosGroup/Vulkan-Headers/archive/refs/tags/v1.3.296.tar.gz` | `e204e0b3c19f622d197df945737f5db913d6621830999b8578d34e80a7c90585` |

The zip's GitHub asset digest is `sha256:c3eb5c64…22c5` (matches the
downloaded file). `unzip` and `curl`/`tar` exist in the devkitPro image; the
turbo zip extracts flat (`lib/libvulkan.a`, `stubs/switch_elf_stubs.c`,
`INSTALL.txt`, `LICENSE`, `THIRD_PARTY_NOTICES.md`, `VALIDATION.json`).
`jq`/`python` are not needed inside the container.

Cold cache prints the two downloads; warm cache skips them after the SHA-256
check. Tail of the final `bash native/vk-smoke/build.sh` run (warm cache):

```text
[vk-smoke] host: launching devkitpro/devkita64:latest with C:/Users/DreadLord/Downloads/Nintendo/StardewMAPI-nx/native/vk-smoke mounted at /work
[vk-smoke] toolchain: aarch64-none-elf-gcc (devkitA64) 15.2.0
[vk-smoke] sha256 ok: libvulkan.a (0490c8780d04253e03c2af5cc14465680f60d9e2fab00ccbba3cbb2a92fc75a8)
[vk-smoke] 3/6 compiling main.c
[vk-smoke] 4/6 compiling turbo libelf stubs
[vk-smoke] 5/6 linking build/vk-smoke.elf
[vk-smoke] 6/6 packaging out/vk-smoke.nro
   text	   data	    bss	    dec	    hex	filename
14680154	 411280	  32408	15123842	 e6c582	build/vk-smoke.elf
-rwxr-xr-x 1 root root 29549352 Dec 19 19:43 build/vk-smoke.elf
-rw-r--r-- 1 root root    16384 Dec 19 19:43 build/vk-smoke.nacp
-rw-r--r-- 1 root root 15114296 Dec 19 19:43 out/vk-smoke.nro
bd3403f7d88fe63a44a8f435a6b5eb1a1b4514a8ca95e51ad92776d6404e4764  build/vk-smoke.elf
d127c3411dd1e1958d81c31014fc37642b86468997f5b2d17a15c6c67fd7f797  out/vk-smoke.nro
[vk-smoke] done: out/vk-smoke.nro (15114296 bytes)
[vk-smoke] built: /home/DreadLord/Downloads/Nintendo/StardewMAPI-nx/native/vk-smoke/out/vk-smoke.nro (15114296 bytes)
```

No compiler warnings with `-Wall -Wextra`; linking against `libvulkan.a`
succeeded with **0 undefined symbols** using turbo's `stubs/switch_elf_stubs.c`
(no extra `elf_begin` stub was needed).

### 3.2 Compile / link flags used

```sh
# compile (main.c and .cache/turbo/stubs/switch_elf_stubs.c)
aarch64-none-elf-gcc -g -Wall -Wextra -O2 -ffunction-sections -fdata-sections \
  -march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE -D__SWITCH__ \
  -I$DEVKITPRO/libnx/include -I$PORTLIBS/include -I.cache/vulkan-headers/include \
  -c main.c -o build/main.o

# link
aarch64-none-elf-gcc -specs=$DEVKITPRO/libnx/switch.specs -g \
  -march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE \
  -Wl,-Map,build/vk-smoke.map -Wl,--gc-sections \
  -L$PORTLIBS/lib -L$DEVKITPRO/libnx/lib \
  build/main.o build/switch_elf_stubs.o \
  -Wl,--start-group -L.cache/turbo/lib -lvulkan -lexpat -lzstd -lz -lnx -lstdc++ -lm -Wl,--end-group \
  -o build/vk-smoke.elf

# package
nacptool --create "StardewMAPI-nx Vulkan Smoke" "StardewMAPI-nx" "1.0.0" build/vk-smoke.nacp
elf2nro build/vk-smoke.elf out/vk-smoke.nro --nacp=build/vk-smoke.nacp
```

(`$PORTLIBS` = `$DEVKITPRO/portlibs/switch`; all symbols used are strong
exports of `libvulkan.a`/libnx, so no `vkGetInstanceProcAddr` indirection or
`dlopen` is involved. `p2_nvk_fast_va_cache`/`p2_nvk_fast_compute` and
`NVK_SWITCH_FAST_*` remain at turbo's defaults.)

---

## 4. Runtime verification

### 4.1 NeXium 0.1.0 — full PASS (correction to earlier research)

`docs/research/nexium.md` §8 assumed guest Vulkan/NVK was not usable under
NeXium. That assumption is **wrong for this NRO**: NeXium 0.1.0's
`nvdrv`/`nvmap`/`nvhost-as-gpu`/`nvhost-gpu` + IGBP (buffer-queue) emulation is
sufficient for turbo's loaderless NVK to create the instance, surface, device,
swapchain and to present 300 frames at 60 Hz. (A real pipeline would additionally
need NeXium's Maxwell shader → SPIR-V translation and NAK compile; the clear-only
smoke test needs no shader compile.)

Harness (PowerShell, isolated data root, single instance, kill own PID):

```powershell
$env:NEXIUM_DATA_ROOT = 'C:\Users\DreadLord\AppData\Local\Temp\opencode\vk-smoke\nexium-data'
$env:NEXIUM_DIAG = 'lite'
$env:NEXIUM_LOG_LEVEL = 'debug'
$p = Start-Process 'C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe' `
  -ArgumentList 'C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\native\vk-smoke\out\vk-smoke.nro' `
  -WorkingDirectory 'C:\Users\DreadLord\Downloads\nexium-windows-x86_64' -PassThru
Start-Sleep -Seconds 15
Stop-Process -Id $p.Id -Force
```

- Window title during boot: `NeXium 0.1.0 | StardewMAPI-nx Vulkan Smoke 1.0.0 | Vulkan | NVIDIA GeForce RTX 4070 Laptop GPU | Dynarmic`
- Log: `C:\Users\DreadLord\AppData\Local\Temp\opencode\vk-smoke\nexium-data\logs\nexium-20261219-214443.log` (320,344 bytes, 52 `OutputDebugString` lines). The guest exited by itself ~6.2 s after `Booting NRO`; the still-running GUI was then killed by PID (no `nexium.exe` left; the other `nexium.exe` runs from this session were killed the same way).
- No `unknown ioctl`, `NotImplemented`, `UNHANDLED`, `[ERROR]` or `FAILED` line in the whole log (grep count 0).

Boot lines:

```text
[21:44:44.492] [DEBUG] [nexium_loader::nro] Detected homebrew wrapper, NRO body starts at offset 16
[21:44:44.492] [ INFO] [nexium_runner::boot] Booting NRO: C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\native\vk-smoke\out\vk-smoke.nro
[21:44:44.492] [DEBUG] [nexium_loader::nro] NRO: magic=0x304f524e, version=0, size=15097856, file_offset=16
[21:44:44.492] [DEBUG] [nexium_loader::nro] NRO: text=[0x80, 0x52e080), ro=[0x52e000, 0xe01000), data=[0xe01000, 0xe66000)
[21:44:44.492] [DEBUG] [nexium_loader::nro] NRO: ASET section present but romfs size is 0
[21:44:44.514] [ INFO] [nexium_kernel::boot] Migrated "...\native\vk-smoke\out\vk-smoke.nro"  "C:\Users\DreadLord\AppData\Roaming\NeXium\NRO\vk-smoke.nro" (15114296 bytes)
[21:44:44.528] [ INFO] [nexium_runner::boot] Starting emulation loop
```

`svcOutputDebugString` lines (with `NEXIUM_DIAG=lite` + `NEXIUM_LOG_LEVEL=debug`,
each preceded by `[DEBUG] [nexium_kernel::kernel::svc] svcOutputDebugString (X0=str_ptr, X1=str_len)`):

```text
21:44:44.620 | [vk-smoke] nxlink: no host (logging to console + sdmc:/vk-smoke.log)
21:44:44.839 | [vk-smoke] StardewMAPI-nx Vulkan (NVK) smoke test - Phase 2 item 2
21:44:44.850 | [vk-smoke] driver: libvulkan.a from turbo-switch-vulkan v2.0 (Mesa 26.2.3 NVK, VK_NN_vi_surface WSI)
21:44:44.862 | [vk-smoke] vkEnumerateInstanceVersion: 1.4.354
21:44:44.872 | [vk-smoke]   instance ext[0]: VK_KHR_device_group_creation (spec 1)
21:44:44.882 | [vk-smoke]   instance ext[1]: VK_KHR_external_fence_capabilities (spec 1)
21:44:44.891 | [vk-smoke]   instance ext[2]: VK_KHR_external_memory_capabilities (spec 1)
21:44:44.902 | [vk-smoke]   instance ext[3]: VK_KHR_external_semaphore_capabilities (spec 1)
21:44:44.912 | [vk-smoke]   instance ext[4]: VK_KHR_get_physical_device_properties2 (spec 2)
21:44:44.921 | [vk-smoke]   instance ext[5]: VK_KHR_get_surface_capabilities2 (spec 1)
21:44:44.930 | [vk-smoke]   instance ext[6]: VK_KHR_surface (spec 25)
21:44:44.939 | [vk-smoke]   instance ext[7]: VK_KHR_surface_maintenance1 (spec 1)
21:44:44.950 | [vk-smoke]   instance ext[8]: VK_KHR_surface_protected_capabilities (spec 1)
21:44:44.960 | [vk-smoke]   instance ext[9]: VK_EXT_debug_report (spec 10)
21:44:44.970 | [vk-smoke]   instance ext[10]: VK_EXT_debug_utils (spec 2)
21:44:44.982 | [vk-smoke]   instance ext[11]: VK_EXT_headless_surface (spec 1)
21:44:45.001 | [vk-smoke]   instance ext[12]: VK_EXT_surface_maintenance1 (spec 1)
21:44:45.016 | [vk-smoke]   instance ext[13]: VK_EXT_swapchain_colorspace (spec 5)
21:44:45.032 | [vk-smoke]   instance ext[14]: VK_NN_vi_surface (spec 1)
21:44:45.051 | [vk-smoke] vkCreateInstance(api=1.0, ext=VK_KHR_surface + VK_NN_vi_surface)
21:44:45.074 | [vk-smoke] instance created
21:44:45.084 | [vk-smoke] nwindowGetDimensions(default NWindow) -> rc=0x00000000 1280x720
21:44:45.101 | [vk-smoke] VkSurfaceKHR created via vkCreateViSurfaceNN(default NWindow)
21:44:45.154 | [vk-smoke] physical device[0]: NVIDIA Tegra X1 (GM20B) (NVK GM20B)
21:44:45.165 | [vk-smoke]   api=1.4.354 driver=0x06802003 (26.2.3) vendor=0x10de device=0x0fe0 type=1
21:44:45.175 | [vk-smoke] qf[0] flags=0x7 queues=1 graphics=yes present=yes
21:44:45.186 | [vk-smoke] selected queue family 0 (graphics + present)
21:44:45.197 | [vk-smoke] device extension VK_KHR_swapchain: present (index 71 of 172)
21:44:45.208 | [vk-smoke] vkCreateDevice(ext=VK_KHR_swapchain, 1 graphics+present queue)
21:44:45.272 | [vk-smoke] device + queue created
21:44:45.274 | [vk-smoke] releasing libnx console so the WSI can own the default NWindow
21:44:45.279 | [vk-smoke] surface caps: imageCount=3..3 currentExtent=1280x720 minExtent=1x1 maxExtent=16384x16384
21:44:45.280 | [vk-smoke]   currentTransform=1 compositeAlpha=0x3 usage=0x8009f
21:44:45.281 | [vk-smoke]   surface format[0]: VK_FORMAT_R8G8B8A8_UNORM (37) colorSpace=SRGB_NONLINEAR (0)
21:44:45.282 | [vk-smoke]   surface format[1]: VK_FORMAT_B8G8R8A8_UNORM (44) colorSpace=SRGB_NONLINEAR (0)
21:44:45.283 | [vk-smoke]   present mode[0]: FIFO (2)
21:44:45.283 | [vk-smoke]   present mode[1]: IMMEDIATE (0)
21:44:45.284 | [vk-smoke] vkCreateSwapchainKHR: 1280x720 format=VK_FORMAT_R8G8B8A8_UNORM colorSpace=SRGB_NONLINEAR presentMode=FIFO minImageCount=3 usage=0x13 compositeAlpha=0x1
21:44:45.298 | [vk-smoke] swapchain created: 3 images of 1280x720
21:44:45.306 | [vk-smoke] render pass + 3 framebuffers + 3 render semaphores created
21:44:45.310 | [vk-smoke] command pool + 1 command buffer + sync objects created
21:44:45.313 | [vk-smoke] render loop: 300 frames at FIFO, PLUS exits early
21:44:45.344 | [vk-smoke] frame 1/300 presented (image 1, clear 1.00 0.25 0.25)
21:44:46.227 | [vk-smoke] frame 60/300 presented (image 2, clear 0.66 0.01 0.83)
21:44:47.228 | [vk-smoke] frame 120/300 presented (image 2, clear 0.10 0.44 0.96)
21:44:48.230 | [vk-smoke] frame 180/300 presented (image 2, clear 0.09 0.95 0.46)
21:44:49.227 | [vk-smoke] frame 240/300 presented (image 2, clear 0.64 0.84 0.01)
21:44:50.228 | [vk-smoke] frame 300/300 presented (image 2, clear 1.00 0.26 0.24)
21:44:50.246 | [vk-smoke] render loop done: 300 frames presented, 300 submissions
21:44:50.249 | [vk-smoke] cleaning up
21:44:50.336 | [vk-smoke] PASS: 1280x720, VK_FORMAT_R8G8B8A8_UNORM, FIFO, 3 swapchain images, 300 frames presented
21:44:50.338 | [vk-smoke] exiting via svcExitProcess (ok=1)
```

(Timestamps are the NeXium log timestamps; every line is logged by NeXium as
`[<ts>] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: <text>`. The
same 52 lines are in `...\nexium-data\sdmc\vk-smoke.log` without timestamps.)

NeXium-side evidence that the frames really went through the emulated GPU and
the NWindow buffer queue (one line per second; `output3` excerpt in the
evidence trail):

```text
[21:44:45.351] [ INFO] [nexium_kernel::kernel::svc] ordered present falling back to guest bytes #0 binder=256 slot=1 nvmap=12 tiled=true searched_vas=2
[21:44:45.357] [ INFO] [nexium_kernel::kernel::svc] ordered present falling back to guest bytes #1 binder=256 slot=0 nvmap=11 tiled=true searched_vas=2
[21:44:45.363] [ INFO] [nexium_kernel::kernel::svc] ordered present falling back to guest bytes #2 binder=256 slot=2 nvmap=13 tiled=true searched_vas=2
[21:44:45.530] [ INFO] [nexium_runner::boot] [gpu] gpfifo_submits=20 (+19/s) entries=100 (+99/s) methods=4275 (+4267/s) | mw3d draws=0 (+0) clears=18 (+18) | fermi2d blits=0 (+0) | mwdma blits=0 (+0) | fences=20 (+20)
[21:44:45.530] [ INFO] [nexium_runner::boot] [fb]  rb=5 deq=49 q=49 submit=45 drain=41 vsync=0 | nvmaps create=14 alloc=14 | frame_q_depth=4
[21:44:46.530] [ INFO] [nexium_runner::boot] [gpu] gpfifo_submits=80 (+59/s) entries=400 (+299/s) methods=12195 (+7914/s) | mw3d draws=0 (+0) clears=78 (+60) | ...
[21:44:46.530] [ INFO] [nexium_runner::boot] [fb]  rb=5 deq=109 q=109 submit=105 drain=101 vsync=0 | nvmaps create=14 alloc=14 | frame_q_depth=4
[21:44:47.531] [ INFO] [nexium_runner::boot] [gpu] gpfifo_submits=140 (+59/s) entries=700 (+299/s) methods=20115 (+7913/s) | mw3d draws=0 (+0) clears=138 (+60) | ...
[21:44:47.531] [ INFO] [nexium_runner::boot] [fb]  rb=5 deq=169 q=169 submit=165 drain=161 vsync=0 | ...
[21:44:48.533] [ INFO] [nexium_runner::boot] [gpu] gpfifo_submits=200 (+59/s) ... clears=198 (+60) | ...
[21:44:48.533] [ INFO] [nexium_runner::boot] [fb]  ... deq=229 q=229 submit=225 drain=221 ...
[21:44:49.535] [ INFO] [nexium_runner::boot] [gpu] gpfifo_submits=260 (+59/s) ... clears=258 (+60) | ...
[21:44:49.535] [ INFO] [nexium_runner::boot] [fb]  ... deq=289 q=289 submit=285 drain=281 ...
[21:44:50.339] [ INFO] [nexium_kernel::kernel::svc] svcExitProcess - terminating process (x0=0x0 lr=0x100099260)
[21:44:50.339] [ INFO] [nexium_runner::boot] Process exited
[21:44:50.339] [ INFO] [nexium_runner::boot] Emulation complete: 6382000000 cycles, 6281 SVCs
```

Interpretation: `mw3d clears` +60/s = one render-pass CLEAR per frame on
Maxwell3D; `gpfifo_submits` +59/s = one `vkQueueSubmit` per frame;
`[fb] deq/q/submit/drain` +60/s = the WSI's NWindow buffer queue presenting at
60 Hz (FIFO); `[fb] nvmaps create=14 alloc=14` = the 3 dedicated block-linear
scanout `VkImage`s (nvmap ids 11–13) plus NVK channel memory. Presentation time
300/60 ≈ 5.0 s (frames 1→300 from 21:44:45.34 to 21:44:50.23), matching the
design. `ordered present falling back to guest bytes` is NeXium's presenter
using the CPU-visible scanout nvmap memory; it is informational, not an error.
After `vkDestroySwapchainKHR` the WSI released the NWindow buffers
(`IGBP::Disconnect binder=256` at 21:44:50.262) and the restored libnx console
re-registered its framebuffer (`IGBP::Connect binder=256 api=2 1280x720`,
`SetPreallocatedBuffer slot=0/1 nvmap_id=15` at 21:44:50.334) just before
`svcExitProcess`.

**Update — hardware-safe exit path (final build):** the excerpt above is from the
first PASS build, which ended with a bare `svcExitProcess()`. Hardware testing of
`native/hello` showed that a bare `svcExitProcess()` makes HOS show "The software
was closed because an error occurred" (`docs/research/hello-aot-nro.md` §4.3),
so `main.c` now ends with `__nx_applet_exit_mode = 1; exit(0);` (libnx applet
exit + `svcExitProcess`). The rebuilt NRO was re-verified in NeXium 0.1.0: identical `PASS` line after 300 frames, followed by
`[vk-smoke] exiting via applet exit (ok=1)`. NeXium acknowledges the applet exit
but never terminates the guest (it sleeps in `_appletInfiniteSleepLoop`), so the
emulator process was killed after `PASS`; `Process exited` / `Emulation complete`
in the excerpt above belong to the first (SVC-7) build. `sdmc:/vk-smoke.log`
contains the full trace in both cases.

**First-run finding (fixed):** the first build failed under NeXium at
`[vk-smoke] FAILED physical device does not advertise VK_KHR_swapchain`,
because `device_has_extension()` fetched only the first 64 device-extension
properties and NVK advertises 172 (`VK_KHR_swapchain` is index 71). After
allocating the full list the run above passes. Any future `mgruntime`/volk
code that filters device extensions must use the full count.

**NeXium `%APPDATA%\NeXium\NRO` trap:** as documented in
`docs/research/hello-aot-nro.md` §5.1, NeXium copied the NRO into the real
`%APPDATA%\NeXium\NRO\vk-smoke.nro` (`Migrated ... (15114296 bytes)`). That
file was deleted after the run; `%APPDATA%\NeXium` is back to its pre-run
state (`app.json`, `logs\nexium-20261219-180014.log`, `firmware\`, `sdmc\`,
empty `NRO\`; only the `NRO` directory mtime changed). The run itself used
`NEXIUM_DATA_ROOT=C:\Users\DreadLord\AppData\Local\Temp\opencode\vk-smoke\nexium-data`
for logs, `sdmc` (including `sdmc\vk-smoke.log` and `sdmc\.mesa\...`) and
`nand`.

### 4.2 Switch hardware — VERIFIED PASS (2026-12-19)

Target: **Switch V2 (Mariko), HOS 23.6.0, UltraNX 3.1 R4**.
**Result: PASS.** The fixed NRO (15,114,296 B, SHA-256 `5701cad1d11e846c5aca69d63ae30751251e72a59e66c70ff9c4b31a50b71488`)
was copied to `/switch/StardewMAPI-nx/vk-smoke.nro` via MTP, launched from hbmenu
(title takeover) and ran to completion: the screen cycled a solid colour
(red → green → blue, ~5 s), then the console showed `PASS` and the app returned
cleanly to hbmenu with no error. `sdmc:/vk-smoke.log` read back over MTP (2,555 B
without the header lines, excerpt):

```text
[vk-smoke] instance created
[vk-smoke] nwindowGetDimensions(default NWindow) -> rc=0x00000000 1280x720
[vk-smoke] VkSurfaceKHR created via vkCreateViSurfaceNN(default NWindow)
[vk-smoke] physical device[0]: NVIDIA Tegra X1 (GM20B) (NVK GM20B)
[vk-smoke]   api=1.4.354 driver=0x06802003 (26.2.3) vendor=0x10de device=0x0fe0 type=1
[vk-smoke] selected queue family 0 (graphics + present)
[vk-smoke] device extension VK_KHR_swapchain: present (index 71 of 172)
[vk-smoke] device + queue created
[vk-smoke] releasing libnx console so the WSI can own the default NWindow
[vk-smoke] surface caps: imageCount=3..3 currentExtent=1280x720 minExtent=1x1 maxExtent=16384x16384
[vk-smoke]   currentTransform=1 compositeAlpha=0x3 usage=0x8009f
[vk-smoke]   surface format[0]: VK_FORMAT_R8G8B8A8_UNORM (37) colorSpace=SRGB_NONLINEAR (0)
[vk-smoke]   surface format[1]: VK_FORMAT_B8G8R8A8_UNORM (44) colorSpace=SRGB_NONLINEAR (0)
[vk-smoke]   present mode[0]: FIFO (2)
[vk-smoke]   present mode[1]: IMMEDIATE (0)
[vk-smoke] vkCreateSwapchainKHR: 1280x720 format=VK_FORMAT_R8G8B8A8_UNORM colorSpace=SRGB_NONLINEAR presentMode=FIFO minImageCount=3 usage=0x13 compositeAlpha=0x1
[vk-smoke] swapchain created: 3 images of 1280x720
[vk-smoke] render pass + 3 framebuffers + 3 render semaphores created
[vk-smoke] command pool + 1 command buffer + sync objects created
[vk-smoke] render loop: 300 frames at FIFO, PLUS exits early
[vk-smoke] frame 1/300 presented (image 0, clear 1.00 0.25 0.25)
[vk-smoke] frame 60/300 presented (image 1, clear 0.66 0.01 0.83)
[vk-smoke] frame 120/300 presented (image 1, clear 0.10 0.44 0.96)
[vk-smoke] frame 180/300 presented (image 1, clear 0.09 0.95 0.46)
[vk-smoke] frame 240/300 presented (image 1, clear 0.64 0.84 0.01)
[vk-smoke] frame 300/300 presented (image 1, clear 1.00 0.26 0.24)
[vk-smoke] render loop done: 300 frames presented, 300 submissions
[vk-smoke] cleaning up
[vk-smoke] PASS: 1280x720, VK_FORMAT_R8G8B8A8_UNORM, FIFO, 3 swapchain images, 300 frames presented
[vk-smoke] exiting via applet exit (ok=1)
```

The SD trace and the NRO were removed with `tools/mtp-tool` after verification
(prompt-free MTP delete via `IFileOperation`).

Steps that were used:

1. Build on the PC: `bash native/vk-smoke/build.sh` (output
   `native/vk-smoke/out/vk-smoke.nro`, 15,114,296 bytes, SHA-256
   `5701cad1…1488`).
2. Copy **only** `vk-smoke.nro` to the SD card: `/switch/StardewMAPI-nx/vk-smoke.nro`
   (done via MTP).
3. Launch from hbmenu in **full-memory / title-takeover mode** (hold **R**
   while starting a title, then pick hbmenu; or UltraNX's full-memory homebrew
   entry). NVK needs more memory than the album-applet profile; the app also
   sets `__nx_applet_type = AppletType_Application` and `__nx_heap_size = 0`.
4. Or from the PC with devkitPro `nxlink` (same LAN, hbmenu netloader active):

   ```sh
   nxlink -s -a <switch-ip> native/vk-smoke/out/vk-smoke.nro
   ```

   (`-s` redirects stdout/stderr to the nxlink terminal; the app detects the
   `_NXLINK_` host itself and calls `nxlinkConnectToHost(true, true)`; console
   messages then go to nxlink as well as `sdmc:/vk-smoke.log`.)
5. **Expected result:** setup lines, then the screen cycles a solid colour
   red → green → blue → red for 300 frames ≈ 5 s at 60 Hz FIFO, then the
   console shows
   `[vk-smoke] PASS: 1280x720, VK_FORMAT_R8G8B8A8_UNORM, FIFO, 3 swapchain images, 300 frames presented`
   and the app exits back to hbmenu via the applet-exit path (no error dialog).
   **PLUS** exits early.
6. **Failure / log reporting:** the console is restored with
   `[vk-smoke] FAILED ...` + `Press + to exit.`; capture the screen, or pull
   `sdmc:/vk-smoke.log` from the SD card, or run via `nxlink -s` and copy the
   terminal output. Report the last `[vk-smoke]` line before `FAILED` plus the
   `physical device[0]:` / `api=... vendor=...` line and the `surface caps:` line.
   For driver bisection try `NVK_SWITCH_FAST_*=0` env vars or set the weak
   globals `p2_nvk_fast_va_cache = 0` / `p2_nvk_fast_compute = 0`
   (turbo `INSTALL.txt`).
7. Items specifically worth watching on hardware (cannot be observed under
   NeXium): console screen rendering vs `consoleExit`/re-init around the
   swapchain, actual scanout of the 3 block-linear NVK images (NeXium uses its
   guest-bytes fallback), `nwindowSetSwapInterval(1)` pacing at 60 Hz, and the
   docked↔handheld `VK_ERROR_OUT_OF_DATE_KHR` swapchain-rebuild path. An
   `IMMEDIATE` variant can be tested by flipping the present-mode preference,
   but FIFO is the default and what MonoGame uses.

---

### 4.2.1 First hardware run — crash, diagnosis and fix (2026-12-19)

The first hardware launch (`vk-smoke.nro`, SHA-256 `9717e31d…c925`) crashed on
Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4):

- launched from the album applet (hbmenu applet mode): kernel fatal screen
  `Error Code: 2168-0002 (0x4a8)`, `Program: 010000000000100D` (hbmenu/hbloader
  process that hosts the NRO), console rebooted;
- launched via title takeover (game + R, application mode): "The software was
  closed because an error occurred".

`sd:/vk-smoke.log` ended at:

```text
[vk-smoke] device + queue created
[vk-smoke] releasing libnx console so the WSI can own the default NWindow
```

so the crash was in the first `smoke_log()` inside `create_swapchain_objects()`
(`surface caps: ...`). Atmosphere wrote two crash reports on the SD card:
`atmosphere/crash_reports/01797710820_010000000000100d.log` and
`01797710885_010000000000100d.log`:

```text
Atmosphere Crash Report (v1.7):
Result:                          0x4A8 (2168-0002)
Process Name:                    hbloader
Program ID:                      010000000000100d
Exception Info:
    Type:                        Data Abort
    Address:                     0000000000000000
    PC:                          00000028f0b70380 (vk-smoke + 0x500380)
Stack Trace:
    ReturnAddress[00]:           vk-smoke + 0x4ff1e8  -> consolePrintChar      (console.c:744)
    ...                          (0x4ff2ec -> console.c:700, 0x52d0d8 -> _write_r)
                                 0x520004 -> smoke_write (main.c:118)
                                 0x529f50 -> create_swapchain_objects (main.c:547)
                                 0x520004/0x9a390 -> main (main.c:1159)
```

`aarch64-none-elf-addr2line` resolves `vk-smoke + 0x500380` to
`ConsoleSwRenderer_drawChar` (`libnx-4.12.0/nx/source/runtime/devices/console_sw.c:161`,
`strh w1, [x10, w4, uxtw #1]` with `X10 = 0`).

**Cause:** `main.c` releases the libnx console (`consoleExit(NULL)`) so the NVK
WSI can own the default `NWindow`, then keeps logging through `smoke_log()`.
`smoke_write()` always did `fputs(text, stdout)` — but `stdout` still points at
the libnx console devoptab, whose framebuffer was closed by `consoleExit`, so
the write dereferences a NULL framebuffer pointer. NeXium tolerated the stale
console write (its memory stayed mapped), which is why this only showed up on
real hardware. The kernel fatal screen in applet mode is the same Data Abort in
the hbmenu/hbloader process (`010000000000100d`), because NROs run inside that
process.

**Fix:** `smoke_write()` now writes to `stdout`/`consoleUpdate()` only while
`g_console_active` is true; `svcOutputDebugString` and the `sdmc:/vk-smoke.log`
trace (independent of the console) keep receiving every line while the
swapchain owns the window. Rebuilt NRO: 15,114,296 B, SHA-256
`5701cad1d11e846c5aca69d63ae30751251e72a59e66c70ff9c4b31a50b71488`; re-verified
in NeXium 0.1.0 (300 frames, `PASS`, `exiting via applet exit (ok=1)`), copied
to `/switch/StardewMAPI-nx/vk-smoke.nro` via MTP (old log removed). **Hardware
re-run: PASS** — see §4.2. Note: `ConsoleSwRenderer_drawChar` also implies that any
future MonoGame DesktopVK NRO must not use the libnx console/`printf` while the
WSI owns the `NWindow` (log to svc/nxlink socket/SD file instead).

## 5. Obstacles discovered (and how the code handles them)

1. **libnx console vs WSI on the default `NWindow`** — libnx's console renderer
   (`console_sw.c`) calls `framebufferCreate(&fb, nwindowGetDefault(), ...)`,
   which calls `nwindowSetDimensions()` and `nwindowConfigureBuffer()`; the
   NVK Switch WSI's swapchain creation also calls `nwindowSetDimensions()` on
   that `NWindow` and returns `VK_ERROR_INITIALIZATION_FAILED` if it fails.
   `main.c` therefore releases the console (`consoleExit(NULL)`) immediately
   before `vkCreateSwapchainKHR` and re-initialises it after `vkDestroySwapchainKHR`
   (the WSI's `swapchain_destroy` calls `nwindowReleaseBuffers()`). The same
   constraint applies to MonoGame DesktopVK: its WSI surface must be created
   with the libnx console inactive.
2. **Device extension list size** — NVK 26.2.3 advertises 172 device
   extensions; `VK_KHR_swapchain` is index 71. Fetch all `total` entries
   (`malloc`), not a fixed-size buffer. `VK_KHR_swapchain` is compiled in via
   `#ifdef NVK_USE_WSI_PLATFORM` in `nvk_physical_device.c`, i.e. it is always
   present in this archive (not runtime-gated).
3. **Loaderless entry points** — every function used (`vkCreateInstance`,
   `vkEnumerateInstanceExtensionProperties`, `vkCreateViSurfaceNN`,
   `vkCreateSwapchainKHR`, …, `vkQueuePresentKHR`) is a strong `T` export of
   `libvulkan.a`; no `vkGetInstanceProcAddr` lookup is needed. `vkCreateViSurfaceNN`
   is a direct strong symbol in turbo's archive (unlike `nvk-switch` 25.0.7,
   where it is weak and must be resolved through `vkGetInstanceProcAddr`).
4. **Host devkitPro vs Docker** — the Windows host already has devkitPro in
   Git Bash (`/opt/devkitpro` → `C:\devkitPro`, GCC 16.1.0, no `unzip`), so the
   host/container switch uses an explicit `-e VK_SMOKE_IN_CONTAINER=1` marker
   instead of probing `/opt/devkitpro` (which `native/hello/build.sh` can do
   only because its SDK exists solely in its image).
5. **WSI facts confirmed at runtime** (match `docs/research/monogame-vulkan.md`
   §2.2): `minImageCount = maxImageCount = 3`, `currentExtent = 1280x720`
   (`nwindowGetDimensions`), formats RGBA8/BGRA8 UNORM with SRGB_NONLINEAR,
   present modes FIFO + IMMEDIATE, `supportedCompositeAlpha = OPAQUE | PRE_MULTIPLIED`,
   `supportedUsageFlags = 0x8009f` (includes TRANSFER_SRC/DST, SAMPLED, STORAGE,
   COLOR_ATTACHMENT, INPUT_ATTACHMENT), identity transform, `maxExtent 16384²`.
   MonoGame's requested swapchain configuration is accepted unchanged
   (`usage = 0x13`, `minImageCount = 3`, FIFO, RGBA8 UNORM).
6. **Stdout after `consoleExit()` (hardware crash, fixed §4.2.1)** — `smoke_write()`
   must not touch `stdout` while `g_console_active == false`: the libnx console
   devoptab points at a released framebuffer and `ConsoleSwRenderer_drawChar`
   data-aborts on hardware (NeXium tolerated it). Logs use
   `svcOutputDebugString` + the SD trace file while the swapchain owns the
   `NWindow`.
7. **Exit path** — the final build sets `__nx_applet_exit_mode = 1` and calls
   `exit(0)` after cleanup, matching the hardware-verified exit of `native/hello`
   (`docs/research/hello-aot-nro.md` §4.3): libnx sends the applet-exit IPC and
   then calls `svcExitProcess`, so hbmenu/OS closes the applet without an error
   dialog. A bare `svcExitProcess()` (the first NeXium-PASS build) is not
   hardware-clean. Under NeXium 0.1.0 the applet-exit path is acknowledged but
   the guest is not terminated (`_appletInfiniteSleepLoop`), so kill the
   emulator after the `PASS` line.

---

## 6. Next steps toward MonoGame DesktopVK `mgruntime`

1. **Hardware confirmation of this NRO** (§4.2) — proves NVK instance + VI
   surface + device + swapchain + FIFO present + scanout on the target.
2. **Triangle / first pipeline** — add a SPIR-V triangle to exercise
   `vkCreateGraphicsPipelines` (NAK compile, ~7 ms) and NeXium's
   Maxwell→SPIR-V path; this is the next rung before `mgruntime`.
3. **SDL2 Vulkan shim** (or no-SDL surface path): `SWITCH_CreateWindow` with
   `SDL_WINDOW_VULKAN` must not require EGL; `SDL_Vulkan_GetInstanceExtensions(NULL)`
   returns `VK_KHR_surface` + `VK_NN_vi_surface`; `SDL_Vulkan_CreateSurface`
   calls `vkCreateViSurfaceNN(nwindowGetDefault())`
   (`docs/research/monogame-vulkan.md` §5.2 step 2). Alternative: `#ifdef __SWITCH__`
   in `MGG_Vulkan.cpp`'s `MGG_GraphicsSystem_Create` using the same calls as
   `main.c` here.
4. **`libmgruntime.a` (MonoGame v3.8.6.1)**: static build with
   `volkInitializeCustom((PFN_vkGetInstanceProcAddr)&vkGetInstanceProcAddr)`
   instead of `volkInitialize()`; link with the same `-Wl,--start-group -lvulkan
   -lexpat -lzstd -lz -lnx -lstdc++ -lm -Wl,--end-group` order plus the
   `switch_elf_stubs.c` object; add `dlshim` entries for `mgruntime`
   (`MGG_/MGP_/MGM_/MGA_/MGI_` symbols). Ensure the libnx console is released
   before `MGG_Vulkan` creates its swapchain (obstacle 1 above); MonoGame's
   `minImageCount = max(2, caps.minImageCount)`, RGBA8/BGRA8 UNORM, FIFO and
   `COLOR_ATTACHMENT|TRANSFER_DST|TRANSFER_SRC` all match what this smoke test
   proved accepted. Handle `VK_ERROR_OUT_OF_DATE_KHR` from
   `MGVK_TryAcquireSwap` as well as present (obstacle 4 in
   `monogame-vulkan.md` §6) — the recreate pattern is already in `main.c`'s
   `recreate_swapchain()`.
5. **Shaders / pipeline cache**: stock `*.vk.mgfxo.h` effects are embedded in
   `mgruntime`; persist `VkPipelineCache` (turbo sets a deterministic
   `NVK_BUILD_ID_OVERRIDE`, see `monogame-vulkan.md` §5.3/§6 item 7).
6. **Repo notices**: add turbo-switch-vulkan (MIT), Khronos Vulkan-Headers
   (Apache-2.0) and the Mesa notices from turbo's `THIRD_PARTY_NOTICES.md` to
   `THIRD_PARTY_NOTICES.md` (not modified in this task).

---

## 7. Evidence trail

| Item | Path |
|---|---|
| Sources | `native/vk-smoke/{main.c,build.sh,README.md,.gitignore}` |
| Build cache (git-ignored) | `native/vk-smoke/.cache/` (`turbo-switch-vulkan-v2.0-standard.zip`, `turbo/`, `Vulkan-Headers-1.3.296.tar.gz`, `vulkan-headers/`) |
| Build outputs (git-ignored) | `native/vk-smoke/build/{main.o,switch_elf_stubs.o,vk-smoke.elf,vk-smoke.nacp,vk-smoke.map}`, `native/vk-smoke/out/vk-smoke.nro` |
| Temp workspace | `C:\Users\DreadLord\AppData\Local\Temp\opencode\vk-smoke\` (`run-nexium.ps1`, `nexium-run-output{,2,3}.txt`, `nroinfo.py`, `dl/` reference sources) |
| NeXium isolated data root (final run) | `C:\Users\DreadLord\AppData\Local\Temp\opencode\vk-smoke\nexium-data\` (`logs\nexium-20261219-214443.log`, `sdmc\vk-smoke.log`) |
| Earlier NeXium runs | `...\vk-smoke\nexium-data\logs\nexium-20261219-213846.log` (pre-fix build: full PASS, PASS line showed `0 swapchain images`), `nexium-20261219-213032.log` (first build: failed at `VK_KHR_swapchain` missing due to the 64-entry extension buffer) |
| `%APPDATA%\NeXium` | pre-run: `app.json`, `logs\nexium-20261219-180014.log`, `firmware\`, `sdmc\`, empty `NRO\`; post-run: identical (migrated `NRO\vk-smoke.nro` deleted) |
