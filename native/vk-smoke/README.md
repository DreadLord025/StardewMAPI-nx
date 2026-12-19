# vk-smoke — raw Vulkan (NVK) smoke-test NRO (Phase 2 item 2)

Minimal raw-Vulkan Nintendo Switch homebrew NRO linked against the prebuilt
`turbo-switch-vulkan` v2.0 `libvulkan.a` (Mesa 26.2.3 NVK, loaderless,
`VK_NN_vi_surface` WSI). No shaders and no graphics pipeline: it proves that
**instance → `VK_NN_vi_surface` surface → physical device → device + queue →
swapchain (3 images, FIFO) → render pass → command buffer → `vkQueuePresentKHR`**
works on the target, and that the screen can be cleared to a cycling solid
colour for 300 frames (~5 s at 60 Hz) before exiting cleanly.

Research notes, verification output and the NeXium run log are in
[`docs/research/vk-smoke-nro.md`](../../docs/research/vk-smoke-nro.md).

## Layout

| Path | Purpose |
|---|---|
| `main.c` | The whole app: Vulkan setup, 300-frame CLEAR/present loop, PLUS early-exit, cleanup, hardware-safe applet exit (`__nx_applet_exit_mode = 1; exit(0)`) |
| `build.sh` | Host/container dual-mode build (re-execs in Docker `devkitpro/devkita64:latest`); downloads + SHA-256-verifies the pinned inputs into `.cache/`; compiles, links, packages `out/vk-smoke.nro` |
| `README.md` | This file |
| `.gitignore` | Ignores `.cache/`, `out/`, `build/`, `*.nro`, `*.elf`, `*.nacp`, `*.map`, `*.lst` |
| `.cache/` | Generated (git-ignored): pinned turbo zip/extracted tree + Khronos Vulkan-Headers |
| `build/` | Generated (git-ignored): `main.o`, `switch_elf_stubs.o`, `vk-smoke.elf`, `vk-smoke.nacp`, `vk-smoke.map` |
| `out/` | Generated (git-ignored): `vk-smoke.nro` |

## What `main.c` does

1. `consoleInit(NULL)`, optional `nxlink -s` stdout/stderr redirect
   (`nxlinkConnectToHost`), pad init, `__nx_applet_type = AppletType_Application`
   + `__nx_heap_size = 0` (full-memory profile, same as
   `danfromtico/vulkan-triangle-test-switch`; NVK needs more than the applet heap).
2. Every log line goes to `svcOutputDebugString` (NeXium `NEXIUM_DIAG=lite` +
   `NEXIUM_LOG_LEVEL=debug`), to stdout (libnx console screen or nxlink socket)
   and is appended to `sdmc:/vk-smoke.log`.
3. `vkCreateInstance` with `VK_KHR_surface` + `VK_NN_vi_surface`
   (apiVersion 1.0; the two required extensions are checked against
   `vkEnumerateInstanceExtensionProperties` first).
4. `vkCreateViSurfaceNN(instance, &(VkViSurfaceCreateInfoNN){ .window = nwindowGetDefault() }, NULL, &surface)`.
5. First physical device; logs name / api / driver / vendor; picks the first
   queue family that has `VK_QUEUE_GRAPHICS_BIT` **and** present support.
6. `vkCreateDevice` with `VK_KHR_swapchain` (the full device-extension list is
   fetched — NVK reports 172 extensions and `VK_KHR_swapchain` is at index 71,
   so a fixed 64-entry buffer misses it) and one queue.
7. Logs surface caps / formats / present modes. Rejects impossible values,
   prefers `VK_FORMAT_R8G8B8A8_UNORM` then `VK_FORMAT_B8G8R8A8_UNORM` with
   `VK_COLOR_SPACE_SRGB_NONLINEAR_KHR`, prefers `VK_PRESENT_MODE_FIFO_KHR`
   (IMMEDIATE is the WSI's only other mode). Swapchain: `currentExtent`
   clamped to `[minImageExtent, maxImageExtent]` (1280×720 from
   `nwindowGetDimensions`), `minImageCount = caps.minImageCount` (WSI pins 3..3),
   `usage = COLOR_ATTACHMENT | TRANSFER_SRC | TRANSFER_DST` (0x13, same as
   MonoGame DesktopVK), `compositeAlpha` OPAQUE, `preTransform = currentTransform`,
   `clipped = TRUE`.
8. **Releases the libnx console (`consoleExit(NULL)`) before
   `vkCreateSwapchainKHR`**: libnx's console keeps a framebuffer registered on
   the default `NWindow`, and the WSI's `vkCreateSwapchainKHR` calls
   `nwindowSetDimensions()` on that same `NWindow`, which fails while buffers
   are registered. The console is restored after cleanup to show PASS/FAIL.
9. Render pass: one colour attachment (CLEAR + STORE, UNDEFINED →
   PRESENT_SRC_KHR), one subpass, external→0 dependency. One image view,
   framebuffer and render semaphore per swapchain image; one command pool with
   `RESET_COMMAND_BUFFER`, one command buffer, one acquire semaphore, one frame
   fence (created signalled).
10. 300 iterations: `appletMainLoop()` + `padGetButtonsDown()` **PLUS** exits
    early; wait fence → `vkAcquireNextImageKHR` → reset fence → record
    (`vkCmdBeginRenderPass` with `CLEAR` colour `0.5+0.5*cos(2π(t+phase))`,
    red→green→blue cycle, `vkCmdEndRenderPass`) → `vkQueueSubmit` (waits
    acquire semaphore at `COLOR_ATTACHMENT_OUTPUT`, signals per-image render
    semaphore, fence) → `vkQueuePresentKHR`. `VK_ERROR_OUT_OF_DATE_KHR` from
    acquire or present rebuilds the swapchain (handing the old one to
    `vkCreateSwapchainKHR`) and recreates the framebuffers/views/render
    pass/render semaphores; `VK_SUBOPTIMAL_KHR` continues.
11. Wait idle, destroy everything in reverse order, restore the console, print
    the PASS summary, then exit with `__nx_applet_exit_mode = 1; exit(0);` —
    (log lines during the swapchain phase go only to `svcOutputDebugString` and
    `sdmc:/vk-smoke.log`: `stdout` must not be used after `consoleExit(NULL)` —
    see `docs/research/vk-smoke-nro.md` §4.2.1 for the hardware crash this
    caused),
    libnx sends the applet-exit IPC and calls `svcExitProcess`. This is the
    hardware-verified clean exit (a bare `svcExitProcess()` shows "The software
    was closed because an error occurred" on hardware; see
    `docs/research/hello-aot-nro.md` §4.3). NeXium 0.1.0 never terminates guests
    that use the applet-exit path (they sleep in `_appletInfiniteSleepLoop`);
    kill the emulator once the `PASS` line has been logged.

## Build

Requirements: Docker Desktop and the devkitPro devkitA64 image
(`devkitpro/devkita64:latest`, image ID `1fc388c3a0d3`; devkitA64 GCC 15.2.0,
libnx, `nacptool`, `elf2nro`, portlibs `expat`/`zstd`/`zlib`) — or the same
image under another tag via `VK_SMOKE_TOOLCHAIN_IMAGE`.

From the repository root (Git Bash on Windows):

```sh
bash native/vk-smoke/build.sh
```

On the host the script re-executes itself inside

```sh
MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' docker run --rm --platform linux/amd64 \
  -e VK_SMOKE_IN_CONTAINER=1 \
  -v "<C:/.../StardewMAPI-nx/native/vk-smoke>:/work" -w /work \
  devkitpro/devkita64:latest /bin/bash /work/build.sh
```

(`VK_SMOKE_IN_CONTAINER=1` is the host/container marker; probing
`/opt/devkitpro` is not reliable because devkitPro may also be installed on the
host.)

### Pinned inputs (downloaded into `native/vk-smoke/.cache/`, SHA-256 checked)

| Input | URL | SHA-256 |
|---|---|---|
| `turbo-switch-vulkan-v2.0-standard.zip` (27,674,381 B) | `https://github.com/kkozhelin/turbo-switch-vulkan/releases/download/v2.0/turbo-switch-vulkan-v2.0-standard.zip` | `c3eb5c64e343fa65edbe2705c315f1de103a42e6c6e9c31ed990388f876d22c5` |
| `lib/libvulkan.a` inside the zip (123,225,474 B) | — | `0490c8780d04253e03c2af5cc14465680f60d9e2fab00ccbba3cbb2a92fc75a8` (matches turbo `VALIDATION.json`) |
| `Vulkan-Headers-1.3.296.tar.gz` (2,358,613 B) | `https://github.com/KhronosGroup/Vulkan-Headers/archive/refs/tags/v1.3.296.tar.gz` | `e204e0b3c19f622d197df945737f5db913d6621830999b8578d34e80a7c90585` |

Khronos Vulkan-Headers v1.3.296 includes `vulkan/vulkan_vi.h` with
`VK_NN_vi_surface`, `VkViSurfaceCreateInfoNN` and the `vkCreateViSurfaceNN`
prototype (guarded by `VK_USE_PLATFORM_VI_NN`), so no other header source is
needed. The 123 MB `libvulkan.a` is never committed.

### Steps inside the container

1. `unzip` the turbo archive to `.cache/turbo/`; verify the zip and `lib/libvulkan.a`.
2. Extract the headers to `.cache/vulkan-headers/`; check `include/vulkan/vulkan_vi.h`.
3. Compile `main.c` and turbo's `stubs/switch_elf_stubs.c` (libelf stubs for
   `nv_cubin.c.o`; linking succeeds with 0 undefined symbols):

   ```sh
   aarch64-none-elf-gcc -g -Wall -Wextra -O2 -ffunction-sections -fdata-sections \
     -march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE -D__SWITCH__ \
     -I$DEVKITPRO/libnx/include -I$PORTLIBS/include -I.cache/vulkan-headers/include \
     -c main.c -o build/main.o
   ```

4. Link (turbo `INSTALL.txt` recipe):

   ```sh
   aarch64-none-elf-gcc -specs=$DEVKITPRO/libnx/switch.specs -g \
     -march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE \
     -Wl,-Map,build/vk-smoke.map -Wl,--gc-sections \
     -L$PORTLIBS/lib -L$DEVKITPRO/libnx/lib \
     build/main.o build/switch_elf_stubs.o \
     -Wl,--start-group -L.cache/turbo/lib -lvulkan -lexpat -lzstd -lz -lnx -lstdc++ -lm -Wl,--end-group \
     -o build/vk-smoke.elf
   ```

5. Package:

   ```sh
   nacptool --create "StardewMAPI-nx Vulkan Smoke" "StardewMAPI-nx" "1.0.0" build/vk-smoke.nacp
   elf2nro build/vk-smoke.elf out/vk-smoke.nro --nacp=build/vk-smoke.nacp
   ```

Output: `out/vk-smoke.nro`, 15,114,296 bytes, SHA-256
`d127c3411dd1e1958d81c31014fc37642b86468997f5b2d17a15c6c67fd7f797`
(ELF 29,549,352 bytes; text 14,680,154 / data 411,280 / bss 32,408).

Fast-path knobs from turbo's `INSTALL.txt` are left at their defaults (fast
paths on). To bisect driver issues on hardware, set `NVK_SWITCH_FAST_*=0` env
vars or define the weak globals `p2_nvk_fast_va_cache = 0` /
`p2_nvk_fast_compute = 0` (see `.cache/turbo/INSTALL.txt`).

## NeXium 0.1.0

Observed locally: NeXium 0.1.0 boots the NRO and the whole smoke test **passes**
(300 frames presented at ~60 Hz, GPU submits + `mw3d clears` +60/s), even though
`docs/research/nexium.md` originally assumed guest NVK was not usable (it has
since been corrected). The first PASS build used a bare `svcExitProcess()`
(`Process exited`); the final build exits via the applet-exit path (NeXium
acknowledges it but does not terminate the guest — kill the emulator after the
`PASS` line). See `docs/research/vk-smoke-nro.md` §4 for the log excerpt and the
exact environment/cleanup procedure (isolated `NEXIUM_DATA_ROOT`,
`NEXIUM_DIAG=lite`, `NEXIUM_LOG_LEVEL=debug`, delete
`%APPDATA%\NeXium\NRO\vk-smoke.nro` after the run).

## Switch hardware test

Target used for the plan: Switch V2 (Mariko), HOS 23.6.0, UltraNX 3.1 R4.
**VERIFIED PASS on Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4)** — the
fixed NRO (15,114,296 B, SHA-256 `5701cad1…1488`) launched from hbmenu (title
takeover), cycled the solid colour for 300 frames, printed
`[vk-smoke] PASS: 1280x720, VK_FORMAT_R8G8B8A8_UNORM, FIFO, 3 swapchain images, 300 frames presented`
and returned cleanly to hbmenu with no error (full hardware log in
`docs/research/vk-smoke-nro.md` §4.2).

The first hardware run crashed and was fixed: the original applet-exit build
(`9717e31d…c925`) data-aborted on Switch V2 in libnx `ConsoleSwRenderer_drawChar`
because `smoke_write()` kept writing to `stdout` after `consoleExit(NULL)` (the
console framebuffer was already released; NeXium tolerated it). `smoke_write()`
now writes to the console/screen only while `g_console_active` is true and uses
`svcOutputDebugString` + `sdmc:/vk-smoke.log` while the swapchain owns the
`NWindow` (crash-report excerpt in `docs/research/vk-smoke-nro.md` §4.2.1).

1. Build on the PC: `bash native/vk-smoke/build.sh`.
2. Copy **only** `native/vk-smoke/out/vk-smoke.nro` to the SD card as
   `/switch/StardewMAPI-nx/vk-smoke.nro` (done via MTP).
3. Launch from hbmenu in **full-memory / title-takeover mode** (hold **R**
   while starting a title, or use UltraNX's full-memory homebrew launch):
   NVK needs more memory than the album-applet profile gives. Launching from
   the album applet may still boot but can fail with allocation errors.
4. Alternatively run it from the PC with devkitPro's `nxlink` (Switch and PC on
   the same network, hbmenu netloader active):

   ```sh
   nxlink -s -a <switch-ip> native/vk-smoke/out/vk-smoke.nro
   ```

   `-s` redirects stdout/stderr to the `nxlink` terminal; the app detects the
   `_NXLINK_` host and calls `nxlinkConnectToHost(true, true)` itself.
5. **Expected result:** setup lines print on the console/nxlink, then the
   screen shows a solid colour cycling smoothly red → green → blue → red for
   300 frames (~5 s at 60 Hz FIFO), pressing **PLUS** exits early, then the
   console returns with
   `[vk-smoke] PASS: 1280x720, VK_FORMAT_R8G8B8A8_UNORM, FIFO, 3 swapchain images, 300 frames presented`
   and the app exits to hbmenu. The full trace is in `sdmc:/vk-smoke.log`.
6. **If it fails:** the console is restored with `[vk-smoke] FAILED ...` lines
   and `Press + to exit.`; copy `sdmc:/vk-smoke.log` off the SD card, or run via
   `nxlink -s` to capture the same lines on the PC. Report the last `[vk-smoke]`
   line before `FAILED` together with the physical-device line (`api=… vendor=…`).

Swapchain details exercised (matches what MonoGame DesktopVK asks for in
`MGG_Vulkan.cpp`): `VK_FORMAT_R8G8B8A8_UNORM` / `VK_COLOR_SPACE_SRGB_NONLINEAR_KHR`,
`VK_PRESENT_MODE_FIFO_KHR`, `minImageCount = 3`, usage
`COLOR_ATTACHMENT | TRANSFER_SRC | TRANSFER_DST`, `compositeAlpha = OPAQUE`,
`preTransform = IDENTITY`, `clipped = TRUE`. A docked↔handheld mode change
mid-run returns `VK_ERROR_OUT_OF_DATE_KHR` from acquire/present and triggers a
swapchain rebuild (the WSI does not deliver resize events).

## License notes

- `main.c`, `build.sh`, `README.md` in this directory: the repository's MIT
  license (see the root `LICENSE`).
- **turbo-switch-vulkan v2.0** (kkozhelin, MIT; `Copyright (c) 2026 kkozhelin`)
  — provides `lib/libvulkan.a`, `stubs/switch_elf_stubs.c`, `LICENSE`,
  `THIRD_PARTY_NOTICES.md` (Mesa 26.2.3 NVK/NAK, mesa-switch, SPIRV-Tools /
  SPIRV-Headers, devkitPro/devkitA64 + libnx) and `VALIDATION.json`. The zip is
  downloaded at build time, not committed; see `.cache/turbo/LICENSE` and
  `.cache/turbo/THIRD_PARTY_NOTICES.md` after a build.
- **Khronos Vulkan-Headers v1.3.296** — Apache-2.0 (header files only; see
  `LICENSE.md` in the extracted `.cache/vulkan-headers/`).
- **devkitPro / devkitA64 / libnx** — ISC / GPL-with-GCC-runtime-exception /
  newlib licenses (toolchain and libraries are used from the Docker image, not
  redistributed here).
- Repo-level `THIRD_PARTY_NOTICES.md` does not yet list
  turbo-switch-vulkan or Vulkan-Headers; the coordinator will integrate them.
