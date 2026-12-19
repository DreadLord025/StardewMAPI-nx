# `native/mgruntime` — MonoGame DesktopVK (Vulkan) runtime for Switch homebrew

Phase 2 item 3 spike: builds the MonoGame `v3.8.6.1` **DesktopVK** native runtime
(`mgruntime`, a static `libmgruntime.a` on Switch) against the NVK
`VK_NN_vi_surface` Vulkan driver, plus a patched SDL2 with a Switch Vulkan WSI,
a static FAudio and a minimal MonoGame Vulkan smoke NRO (`mg-smoke.nro`).

**Hardware verified:** `mg-smoke.nro` passed on Nintendo Switch V2 (Mariko, HOS 23.6.0,
UltraNX 3.1 R4) — solid CornflowerBlue 1280×720 for ~5 s (300 frames), then a clean
return to the console menu; `sdmc:/switch/StardewMAPI-nx/mg-smoke.log` ends with
`mg-smoke: PASSED managed Main end rc=0` (see
`docs/research/monogame-mgruntime-build.md` §6.2).

Everything is reproducible from pinned, SHA-256-verified upstream sources. See
[`docs/research/monogame-mgruntime-build.md`](../../docs/research/monogame-mgruntime-build.md)
for the full engineering log, patch rationale, verification output and next steps.

## Build

From the repository root (Git Bash / any bash on Windows or Linux):

```sh
bash native/mgruntime/build.sh
```

The script re-executes itself inside the pinned toolchain image
`stardewmapi-nx-toolchain:20260219-rel3` (`devkitpro/devkita64:20260219` +
.NET SDK 9/11 + `/opt/mono-nx-sdk`) with this directory mounted at `/work`.
Docker Desktop, Git Bash and internet access (GitHub + nuget.org) are required.
A clean build takes roughly 5–8 minutes.

Environment overrides:

| Variable | Where | Default | Meaning |
|---|---|---|---|
| `MGRUNTIME_TOOLCHAIN_IMAGE` | host | `stardewmapi-nx-toolchain:20260219-rel3` | Docker image |
| `MGRUNTIME_BUILD_SMOKE` | host/container | `1` | `0` builds only the native libraries (skips the smoke NRO) |
| `MGRUNTIME_CLEAN_SRC` | host/container | `0` | `1` re-copies + re-patches `build/src` from `.cache/src` |

Outputs (all git-ignored):

| File | Size (this build) | SHA-256 |
|---|---|---|
| `out/libmgruntime.a` | 10,341,798 B | `bfd1f96d5c909e53b9d31bdec72e97213cdc96d17dc2bccab4c11cc718552e79` |
| `out/libSDL2.a` | 9,492,286 B | `37381ab8d79c6c9053c3a86840cbdc7fa06aa34d8e8e91e213c12f58130e1e81` |
| `out/libFAudio.a` | 1,771,018 B | `5ce9607cc69140e201fea22332c5c2e637a9cb698a08920c3b5822165804e88b` |
| `out/mg-smoke.nro` | 75,252,016 B | `b977476ab56fbe4916ffdc66517c681a44b93163894c1574c0a6a232a83ef0e3` |
| `build/smoke/mg-smoke.elf` | 118,320,008 B (text 40,170,237 / data 724,736 / bss 622,392) | `523100e120f266254dde9da572134594ccb51020df2b93e11eb14b67e8eeabe0` |

`out/include/mgruntime/` holds the MonoGame native C ABI headers.

### What the build does

1. Downloads the pinned sources into `.cache/dl/`, verifies every SHA-256,
   extracts them into `.cache/src/` (MonoGame v3.8.6.1, its pinned submodule
   revisions: volk, VMA, Vulkan-Headers, FAudio, stb, StbImageSharp,
   StbImageWriteSharp; plus devkitPro/SDL branch `switch-sdl-2.28`).
2. Stages `build/src/` and applies `patches/sdl2-vulkan.patch` and
   `patches/monogame-switch.patch`.
3. Builds SDL2 static (Switch video/audio/joystick drivers, `SDL_VIDEO_VULKAN`
   enabled, `SDL_SWITCH_VULKAN_ONLY` so no Mesa 20.1 EGL symbols are referenced)
   → `out/libSDL2.a`.
4. Builds FAudio static with the SDL2 backend (`Switch.cmake`,
   `-DBUILD_SDL3=OFF -DBUILD_SHARED_LIBS=OFF`) → `out/libFAudio.a`.
5. Generates the six Vulkan stock-effect headers (`*.vk.mgfxo.h`) from the
   pinned `.fx` sources with the MonoGame Effect Compiler `dotnet-mgfxc`
   NuGet tool `3.8.6.1` (`/Profile:Vulkan`, DXC → SPIR-V).
6. Compiles the MonoGame native runtime sources (`common/*.cpp`, `sdl/MGP_sdl.cpp`,
   `vulkan/MGG_Vulkan.cpp`, `faudio/MGA_faudio.cpp`) with devkitA64 GCC 15.2
   (`-std=gnu++17`, C++17, `-O2`, `-D__SWITCH__ -DMG_SDL2 -DMG_VULKAN -DMG_FAUDIO
   -DDLL_EXPORT -DNDEBUG`) → `out/libmgruntime.a` (173 exported `MG_*`/`MGG_*`/
   `MGP_*`/`MGM_*`/`MGA_*`/`MGI_*` API symbols).
7. Smoke NRO (`smoke/build_smoke.sh`): builds `MonoGame.Framework.Native.csproj`
   (netstandard2.1) → `MonoGame.Framework.dll`; builds `smoke/App` (net9.0,
   SDK 9.0.102 via `smoke/global.json`) → `mg-smoke.dll`; ILLink-trims both with
   the mono-nx SDK BCL; `mono-aot-cross --aot=full,static,direct-icalls,direct-pinvoke`
   on all 13 trimmed DLLs; stages RomFS (DLLs + `icudt77l.dat` + `aot_config.ini`);
   compiles `smoke/main.c` + `smoke/shared/`; links with `libmgruntime.a`,
   `libSDL2.a`, `libFAudio.a`, turbo-switch-vulkan `libvulkan.a` (+ libelf stubs),
   Mono/ICU/zlib → `out/mg-smoke.nro`.

### Layout

| Path | Purpose |
|---|---|
| `build.sh` | Host/container dual-mode build script (pins + steps above) |
| `patches/sdl2-vulkan.patch` | SDL2 2.28.5 Switch Vulkan WSI + `SDL_SWITCH_VULKAN_ONLY` |
| `patches/monogame-switch.patch` | MonoGame native runtime fixes (no volk on Switch, `MG_Storage`, `MGP_Platform_StartRunLoop`) |
| `smoke/` | MonoGame Vulkan smoke NRO: `App/` (C# `Game`), `main.c`, `aot_config.ini`, `global.json`, `shared/` (mono-nx launcher subset), `build_smoke.sh` |
| `.cache/` | Downloads + extracted pinned sources + mgfxc tool (git-ignored) |
| `build/` | Staged/patch trees, SDL2/FAudio install prefixes, objects, smoke trim/AOT/romfs (git-ignored) |
| `out/` | Final `libmgruntime.a`, `libSDL2.a`, `libFAudio.a`, `mg-smoke.nro`, headers (git-ignored) |

### Smoke NRO (`out/mg-smoke.nro`)

`mg-smoke` is a minimal MonoGame DesktopVK game: `Game` +
`GraphicsDeviceManager` at 1280×720, `GraphicsDevice.Clear(Color.CornflowerBlue)`
for 300 presented frames (~5 s at 60 Hz FIFO) then `Exit()`. No shaders,
textures or audio are used.

* **NeXium 0.1.0**: verified PASS — 300 clears, 300 presents through the NVK
  `VK_NN_vi_surface` WSI, 60.0 Hz pacing, `mg-smoke: PASSED`, 0 error lines.
  NeXium acknowledges the applet-exit IPC but never terminates the guest
  (`svcSleepThread` loop, as with `native/hello`): kill the emulator after the
  `PASSED` line. See the research report for the exact log.
* **Hardware**: copy `out/mg-smoke.nro` to `sdmc:/switch/StardewMAPI-nx/mg-smoke.nro`
  (it is currently deployed there) and launch from hbmenu in **full-memory /
  title-takeover mode** (hold **R** while starting a title, or UltraNX's
  full-memory homebrew entry) — NVK needs more memory than the album applet
  profile. Expected: solid CornflowerBlue screen for ~5 s, then a clean return
  to hbmenu via the applet-exit path (no error dialog). Log:
  `sdmc:/switch/StardewMAPI-nx/mg-smoke.log` (appended; also
  `svcOutputDebugString`), ends with `mg-smoke: PASSED managed Main end rc=0`.
  The libnx console is never initialised (stdio is redirected to the SD log
  file), so the NVK WSI owns the default `NWindow`.

### Known limitations / next steps

* The smoke path only exercises clear + present (no pipeline/shader compile,
  no `SpriteBatch`, no input, no audio). Next rungs: stock-effect
  `SpriteBatch` draw (exercises mgfxc-generated SPIR-V + NAK pipeline compile),
  SDL gamepad input, FAudio mastering voice (`nx_audio.c` wrap flags from the
  research are not yet applied).
* SDL2 is built with `SDL_SWITCH_VULKAN_ONLY`: Switch SDL OpenGL/GLES is
  compiled out (the devkitPro `switch-mesa` 20.1 `libEGL.a` collides with the
  Mesa 26.2 symbols in turbo's `libvulkan.a`). The Vulkan path is unaffected.
* `MG_Storage_GetTotalSpace`/`GetFreeSpace` return 0 on Switch (no `statvfs`).
* `MGP_Platform_StartRunLoop` is a no-op stub (the native platform forces
  `Synchronous`; the managed `Game.Run()` uses `Platform.RunLoop()`).
* Only NeXium was exercised by the building agent; the on-hardware run of
  `mg-smoke.nro` is left to the user (see above).
* `MonoGame.Framework.dll` from this build is the DesktopVK (`NATIVE`) flavour;
  swapping it into PC Stardew is a later Phase 3 task (XNB custom-effect audit,
  docking/undocking resize handling, async asset-load limitations of DesktopVK).

### Attribution / licenses

Only build scripts, patches and a small smoke app live here; the third-party
sources are downloaded at build time and are not vendored. Upstream components
and their licenses (for `THIRD_PARTY_NOTICES.md`, updated by the coordinator):

| Component | Revision | License |
|---|---|---|
| MonoGame (`MonoGame.Framework.Native` + `native/monogame`) | tag `v3.8.6.1` (`dac6605f…c925` tarball) | MS-PL |
| dotnet-mgfxc (MonoGame Effect Compiler tool, NuGet 3.8.6.1) | 3.8.6.1 | MS-PL |
| devkitPro/SDL (SDL 2.28.5 `switch-sdl-2.28` @ `0738d3c9…`) | `0738d3c9f6993875e2f3dd0e8cc0bb4ae4440b4e` | zlib |
| FAudio | `8a87fdc9242a7b507cf5c96c539334a1760c1ec7` (MonoGame's submodule pin) | zlib |
| turbo-switch-vulkan v2.0 (Mesa 26.2.3 NVK `libvulkan.a`, loaderless `VK_NN_vi_surface` WSI) | release `v2.0` standard | MIT (see turbo `THIRD_PARTY_NOTICES.md` for Mesa/NVK/NAK notices) |
| Khronos Vulkan-Headers (MonoGame submodule pin) | `eaa319dade959cb61ed2229c8ea42e307cc8f8b3` | Apache-2.0 |
| volk | `3a8068a57417940cf2bf9d837a7bb60d015ca2f1` | MIT |
| VulkanMemoryAllocator (VMA) | `0e89587db3ebee4d463f191bd296374c5fafc8ea` | MIT |
| stb (`stb_image.h`, `stb_image_write.h`) | `f58f558c120e9b32c217290b80bad1a0729fbb2c` | MIT / public domain |
| StbImageSharp, StbImageWriteSharp (managed, csproj only) | `0ec6394b…`, `c14f96af…` | MIT |
| exelix11/mono-nx `native/shared` (copied into `smoke/shared/`, MIT — see `smoke/shared/LICENSE`, `native/hello/shared/README.md`) | `285b277de16711344126cd90c2a21cfbd0d5d714` | MIT |
| inih (`smoke/shared/third_party/ini`, BSD-3-Clause) | via mono-nx | BSD-3-Clause |

MonoGame's own `AGENTS.md` forbids AI-generated upstream submissions: this port
is a local fork patch set in our repository; do not send the patches upstream.
