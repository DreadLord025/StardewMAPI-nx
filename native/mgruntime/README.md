# `native/mgruntime` — MonoGame DesktopVK (Vulkan) runtime for Switch homebrew

Phase 2 item 3 spike + rung 2: builds the MonoGame `v3.8.6.1` **DesktopVK** native
runtime (`mgruntime`, a static `libmgruntime.a` on Switch) against the NVK
`VK_NN_vi_surface` Vulkan driver, plus a patched SDL2 with a Switch Vulkan WSI
and bounded Switch audio waits, a static FAudio and a MonoGame Vulkan smoke NRO
(`mg-smoke2.nro`) that exercises the stock SpriteBatch/SpriteEffect pipeline,
BasicEffect, GamePad/Keyboard input and FAudio playback.

**Status:**

* **Rung 1 — `mg-smoke.nro`** (clear-only): **hardware verified** on Nintendo
  Switch V2 (Mariko, HOS 23.6.0, UltraNX 3.1 R4) and NeXium 0.1.0 — solid
  CornflowerBlue 1280×720 for ~5 s (300 frames), clean return to the console
  menu. The rung-1 NRO (`out/mg-smoke.nro`, 75,252,016 B) is the previous build
  artifact; the current smoke script builds rung 2 only.
* **Rung 2 — `mg-smoke2.nro`** (SpriteBatch + BasicEffect + input + audio):
  **PASS in NeXium 0.1.0** (`PASSED managed Main end rc=0`, 300 frames, 600
  `mw3d` draws, 2 stock effects translated, 10 injected input events, FAudio
  `SoundEffect` playing, 27/27 presentation snapshots show the BasicEffect
  gradient quad, 0 error lines). **Hardware run 1** (Switch V2 Mariko, HOS
  23.6.0, UltraNX 3.1 R4): input (10 events), audio initialization (FAudio
  playing, 1024-frame device, mixer on core 2), texture readback and clean
  applet exit all worked; rendering was torn/skewed/flickering because the
  DesktopVK backend never flushed CPU writes to non-coherent mapped dynamic
  buffers (`vmaFlushAllocation`) and could reuse discarded buffers while still
  in flight. Fixed in `patches/monogame-buffer-sync.patch`; the fixed NRO
  (77,723,956 B, SHA-256 `329c811c…74c6`) re-passed NeXium and is deployed to
  the SD card as `sdmc:/switch/StardewMAPI-nx/mg-smoke2.nro`; **hardware retest
  pending**. Under NeXium the textured SpriteBatch sprites do not appear because
  NeXium 0.1.0 skips NVK's compute-based buffer→image texture upload
  (`compute-unsupported program=0xed80`); the in-guest texture readback is
  `(ok)`. See `docs/research/monogame-smoke-ladder.md` (§10) for the hardware
  run, root cause and retest checklist.
* **Bring-up hardening (`patches/monogame-vma-errors.patch`, v4)**: a failed
  `vmaCreateBuffer`/`vmaCreateImage` (or any `VK_CHECK_RESULT` failure) now
  logs a newline-terminated, flushed message naming the VkResult and function
  (plus VMA block/allocation/heap statistics for VMA create failures) and
  aborts cleanly instead of continuing into a NULL `VmaAllocation`; the
  `VK_CHECK_RESULT` macro no longer compiles the check out under `NDEBUG`.
  `MGG_Texture_SetData` also reclaims completed transfer staging buffers
  (`MGVK_CleanupPendingTransfers`) before allocating the next staging buffer,
  so a long content-load burst (no `Present` in between) no longer keeps every
  upload's staging buffer alive until the first frame. `MGRUNTIME_VMA_TRACE=1`
  adds compile-time allocation tracing (`-DMGRUNTIME_VMA_TRACE=1`). Rebuilt
  outputs: `out/libmgruntime.a` 10,378,494 B `d5cf996d…796b`,
  `out/mg-smoke2.nro` 77,723,956 B `0cfe5e93…8379` (NeXium PASS: 600 `mw3d`
  draws, 300 presents, 0 error lines). See
  [`docs/research/vanilla-nro-bringup-v4.md`](../../docs/research/vanilla-nro-bringup-v4.md).

Everything is reproducible from pinned, SHA-256-verified upstream sources. See
[`docs/research/monogame-mgruntime-build.md`](../../docs/research/monogame-mgruntime-build.md)
(rung 1: runtime build, patch rationale, hardware PASS) and
[`docs/research/monogame-smoke-ladder.md`](../../docs/research/monogame-smoke-ladder.md)
(rung 2: sprite/effect/input/audio, verification, limitations).

## Build

From the repository root (Git Bash / any bash on Windows or Linux):

```sh
bash native/mgruntime/build.sh
```

The script re-executes itself inside the pinned toolchain image
`stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` (`devkitpro/devkita64:20260219` +
.NET SDK 9/11 + `/opt/mono-nx-sdk`) with this directory mounted at `/work`.
Docker Desktop, Git Bash and internet access (GitHub + nuget.org) are required.
A clean build takes roughly 5–8 minutes. App-only rebuild inside the toolchain
(native libraries already built):

```sh
docker run --rm --platform linux/amd64 \
  -v "C:/Users/DreadLord/Downloads/Nintendo/StardewMAPI-nx/native/mgruntime:/work" -w /work \
  stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 /bin/bash /work/smoke/build_smoke.sh
```

Environment overrides:

| Variable | Where | Default | Meaning |
|---|---|---|---|
| `MGRUNTIME_TOOLCHAIN_IMAGE` | host | `stardewmapi-nx-toolchain:20260219-rel3-sdk-net10` | Docker image |
| `MGRUNTIME_BUILD_SMOKE` | host/container | `1` | `0` builds only the native libraries (skips the smoke NRO) |
| `MGRUNTIME_CLEAN_SRC` | host/container | `0` | `1` forces re-copy + re-patch of `build/src` from `.cache/src` (otherwise automatic when a patch hash stamp changes) |
| `MGRUNTIME_VMA_TRACE` | host/container | `0` | `1` compiles `MGG_Vulkan.cpp` with `-DMGRUNTIME_VMA_TRACE=1` (stderr trace of memory heaps/memory types, every `vmaCreateImage`/`vmaCreateBuffer`, and every staging transfer freed) |
| `MGRUNTIME_PROFILE` | host/container | unset | **build-time** switch: the native frame profiler (`vulkan/MGG_Profile.{h,cpp}`, 6 exported `MGG_Profile_*` functions + `MGG_Profile_Flag`) is **always compiled** into every `libmgruntime.a` and runtime-gated by the environment variable `MGRUNTIME_PROFILE` (any non-empty value other than `0`), so no rebuild is needed to profile: set it in `aot_config.ini` `[mono] env = MGRUNTIME_PROFILE=1;...` or simply create the empty SD flag file `/switch/StardewMAPI-nx/mgruntime-profile.flag` (the launcher exports `MGRUNTIME_PROFILE=1` before `mono_jit_init`). When disabled every probe is a predictable flag check and nothing is printed. When enabled, `MGG_Profile_Present()` prints one integer-microsecond `mg-profile:` line per second to stdout (launcher log) and to the Switch debug output (NeXium/nxlink): `frames=.. interval=..us swap=N | cpu endCB=.. flush=.. submit=.. present=.. wait=.. acquire=.. prepare=.. nxfps=.. xfer=.. total=..us | draws=.. (...) bindVB=.. ... | max endCB=.. flush=.. submit=.. present=.. wait=.. acquire=.. prepare=.. nxfps=.. xfer=.. pipe=.. total=..us | pacing intervalMax=..us slow20=.. slow30=.. slow40=.. acquire=.. prepare=.. presentAll=..us pipeUs=.. pipeMaxUs=..`. `cpu` timers are per-frame averages, `max` holds the worst single occurrence of each timer in the window, `pacing` holds consecutive-present interval statistics and `vkCreateGraphicsPipelines` totals. Passing `MGRUNTIME_PROFILE=1` to `build.sh` compiles with `-DMGRUNTIME_PROFILE=1` (profiler forced on by default) and also writes `out/libmgruntime-profile.a`. See `docs/research/fps-render-path.md`, `fps-cpu-gc-threading.md` and `docs/research/fps-integration.md` for how to read it. |

Runtime environment overrides read by the patched `MGVK` runtime (no rebuild; set them with the launcher's `[mono] env = KEY=VALUE;...` in `aot_config.ini`, which calls `setenv` before `mono_jit_init`):

| Variable | Default | Meaning |
|---|---|---|
| `MGRUNTIME_PROFILE` | unset (off) | Enables the always-compiled native profiler (`mg-profile:` lines); any non-empty value other than `0`. Equivalent to creating `/switch/StardewMAPI-nx/mgruntime-profile.flag`. |
| `MGRUNTIME_PIPELINE_CACHE` | on Switch `sdmc:/switch/StardewMAPI-nx/vk_pipeline_cache.bin`; opt-in elsewhere | Path of the persisted `VkPipelineCache` blob; `0`/`off`/`false` disables persistence. The blob starts with a header (magic/version + vendor/device ids + `pipelineCacheUUID`) so a driver/device change invalidates it; it is written atomically (temp + rename) at most every 2 s after new pipelines were compiled. While persistence is active, `MESA_SHADER_CACHE_DISABLE=1` is set (unless already defined) so Mesa's duplicate on-disk shader cache does not store the same NAK shaders again. Logs `mg-display: native pipeline cache loaded=/saved=/stale` lines. |
| `MGRUNTIME_PRESENT_MODE` | unset (FIFO; IMMEDIATE only if the game disabled vsync) | `fifo`, `immediate` or `mailbox` present-mode A/B override; an unsupported mode falls back to FIFO. The chosen mode and the offered modes are logged once per swapchain creation (`mg-display: native swapchain presentMode=... requested=... supported=... images=N`). On the Switch WSI only `fifo` and `immediate` are offered. |
| `MGRUNTIME_SWAPCHAIN_IMAGES` | unset (`max(2, surface minImageCount)`) | Requested swapchain `minImageCount` (clamped to the surface min/max); diagnostic A/B knob for frames-in-flight experiments. |

Outputs (all git-ignored; unified integration build, `:20260219-rel3-sdk-net10`, `MGRUNTIME_BUILD_SMOKE=0`):

| File | Size (this build) | SHA-256 |
|---|---|---|
| `out/libmgruntime.a` (default, unified profiler always compiled + runtime-gated, pacing + pipeline cache + present/swapchain knobs) | 10,798,022 B | `32f8831aed183f6a9a987bf80b0a4bd0edcfee29b7421cb4e5c1941746990676` |
| `out/libmgruntime-profile.a` (`MGRUNTIME_PROFILE=1` build: same sources with `-DMGRUNTIME_PROFILE=1`, profiler forced on by default) | 10,797,182 B | `dbb276349ee11ffddd18811216e3bebbdcf5329e31b697a5491b6945dc1ec8c3` |
| `out/libSDL2.a` | 9,526,540 B | `e94fa0ed9376e7949b0564e7cd2aa9de90167b1bb9cd31fdd12de4112c43c007` |
| `out/libFAudio.a` | 1,771,018 B | `74bb741df49443160a803599a81e0193ca8af9389c224cd670b76ebb2771f684` |

(The default `libmgruntime.a` rebuilds deterministically: two runs produced the identical SHA-256 and 165 exported API symbols
by the build.sh `T (MGG_|MGP_|MGM_|MGA_|MGI_)` count; 7 `MGG_Profile_*` symbols are exported. The smoke NRO was not
rebuilt in the integration build (`MGRUNTIME_BUILD_SMOKE=0`); the previous render-branch hash is recorded in
`docs/research/fps-render-path.md`. The previous phase-1/2 hashes and the `mg-smoke2.nro` PASS in NeXium
are recorded in `docs/research/fps-hotpaths.md` and `fps-render-path.md`.)

`out/mg-smoke.nro` (rung 1, 75,252,016 B, SHA-256 `b977476a…ef0e3`) is left
from the rung-1 build and is not rebuilt by the current scripts.
`out/include/mgruntime/` holds the MonoGame native C ABI headers.

### What the build does

1. Downloads the pinned sources into `.cache/dl/`, verifies every SHA-256,
   extracts them into `.cache/src/` (MonoGame v3.8.6.1, its pinned submodule
   revisions: volk, VMA, Vulkan-Headers, FAudio, stb, StbImageSharp,
   StbImageWriteSharp; plus devkitPro/SDL branch `switch-sdl-2.28`).
2. Stages `build/src/` and applies the patches in the order listed in `build.sh`
   (`sdl2-vulkan`, `sdl2-audio`, `sdl2-rumble`, `monogame-switch`, `monogame-buffer-sync`,
   `monogame-vma-errors`, `monogame-faudio-xact`, `monogame-rumble`, `monogame-salty-fps`,
   `monogame-hotpath-perf`, `monogame-vorbis-and-depth-clear`, `monogame-profile-pacing`,
   `monogame-profile-guard`, `monogame-audit-fixes`, `monogame-audit-fixes-round2`;
   SDL2: `sdl2-vulkan`, `sdl2-audio`, `sdl2-rumble`, `sdl2-audit-fixes`).
   `monogame-salty-fps` adds the NX-FPS publisher (locates the shared block that SaltyNX
   Core maps into the process; no SaltySD IPC) and one-time launcher-log lines
   `mg-display: SaltyNX ...` (attach result or not-found notice).
   The staged trees are stamped with the patch hashes, so changing a patch
   re-stages (and drops `build/sdl2-install` so SDL2 rebuilds) without manual
   clean-up.
3. Builds SDL2 static (Switch video/audio/joystick drivers, `SDL_VIDEO_VULKAN`
   enabled, `SDL_SWITCH_VULKAN_ONLY` so no Mesa 20.1 EGL symbols are referenced,
   bounded `SWITCHAUDIO_PlayDevice` waits) → `out/libSDL2.a`.
4. Builds FAudio static with the SDL2 backend (`Switch.cmake`,
   `-DBUILD_SDL3=OFF -DBUILD_SHARED_LIBS=OFF`) → `out/libFAudio.a`.
5. Generates the six Vulkan stock-effect headers (`*.vk.mgfxo.h`) from the
   pinned `.fx` sources with the MonoGame Effect Compiler `dotnet-mgfxc`
   NuGet tool `3.8.6.1` (`/Profile:Vulkan`, DXC → SPIR-V).
6. Compiles the MonoGame native runtime sources (`common/*.cpp`, `sdl/MGP_sdl.cpp`,
   `vulkan/MGG_Vulkan.cpp`, `faudio/MGA_faudio.cpp`) with devkitA64 GCC 15.2
   (`-std=gnu++17`, C++17, `-O2`, `-D__SWITCH__ -DMG_SDL2 -DMG_VULKAN -DMG_FAUDIO
   -DDLL_EXPORT -DNDEBUG`) → `out/libmgruntime.a` (165 exported `MG_*`/`MGG_*`/
   `MGP_*`/`MGM_*`/`MGA_*`/`MGI_*` API symbols by the build.sh counter, including the 7
   always-compiled `MGG_Profile_*` symbols).
7. Smoke NRO (`smoke/build_smoke.sh`): builds `MonoGame.Framework.Native.csproj`
   (netstandard2.1) → `MonoGame.Framework.dll`; builds `smoke/App` (net9.0,
   nullable enabled, SDK 9.0.102 via `smoke/global.json`) → `mg-smoke2.dll`;
   ILLink-trims both with the mono-nx SDK BCL;
   `mono-aot-cross --aot=full,static,direct-icalls,direct-pinvoke` on all 13
   trimmed DLLs; stages RomFS (DLLs + `icudt77l.dat` + `aot_config.ini`);
   compiles `smoke/main.c`, `smoke/nx_audio_wrap.c` + `smoke/shared/`; links
   with `libmgruntime.a`, `libSDL2.a`, `libFAudio.a`, turbo-switch-vulkan
   `libvulkan.a` (+ libelf stubs), Mono/ICU/zlib, with
   `-Wl,--wrap=SDL_OpenAudioDevice -Wl,--wrap=SDL_SetThreadPriority` →
   `out/mg-smoke2.nro`.

### Layout

| Path | Purpose |
|---|---|
| `build.sh` | Host/container dual-mode build script (pins + steps above, patch-hash stamps) |
| `patches/sdl2-vulkan.patch` | SDL2 2.28.5 Switch Vulkan WSI + `SDL_SWITCH_VULKAN_ONLY` |
| `patches/sdl2-audio.patch` | SDL2 2.28.5 Switch audio: Switch 1024-frame device period (`NX_AUDIO_SAMPLES`), mixer thread on core 2 priorities `0x2A`/`0x2B` (`NX_AUDIO_CORE`, previously only via the smoke's `nx_audio_wrap.c`), switch-device open log, bounded wave-buffer waits + out-of-bounds guard in `SWITCHAUDIO_PlayDevice` |
| `patches/monogame-switch.patch` | MonoGame native runtime fixes (no volk on Switch, `MG_Storage`, `MGP_Platform_StartRunLoop`, Switch GameController mapping in `MGP_Platform_Create`) |
| `patches/monogame-buffer-sync.patch` | `MGG_Vulkan.cpp` buffer coherency/frame-safety fix: `vmaFlushAllocation()` after mapped dynamic buffer/uniform/staging writes; frame-age check before reusing discarded dynamic buffers (in-flight frame safety) |
| `patches/monogame-vma-errors.patch` | `MGG_Vulkan.cpp` VMA error handling + staging memory: `VK_CHECK_RESULT` prints result name/function with newline + `fflush` and aborts (no longer compiled out under `NDEBUG`); `MGVK_BufferCreate`/`mggCreateImage` log size/usage + `vmaCalculateStatistics`/`vmaGetHeapBudgets` totals before aborting (never map a NULL `VmaAllocation`); `MGG_Texture_SetData` calls `MGVK_CleanupPendingTransfers()` before allocating the next staging buffer; optional `MGRUNTIME_VMA_TRACE=1` allocation trace |
| `patches/monogame-hotpath-perf.patch` | **CPU hot-path optimizations + runtime-gated native profiler v2** (`docs/research/fps-hotpaths.md`, `docs/research/fps-cpu-gc-threading.md`): `MGG_Vulkan.cpp` no longer re-copies/re-flushes unchanged uniform data or re-binds identical state per draw (constant-buffer `dirty` is cleared once consumed, cached descriptor sets reuse their frame-uniform offset, `vkCmdBindDescriptorSets`/`vkCmdBindVertexBuffers`/`vkCmdBindIndexBuffer` and duplicate `SetTexture`/`SetSamplerState`/`SetVertexBuffer`/`SetScissorRectangle` calls are skipped when nothing changed), mapped dynamic-buffer writes (vertex/index/frame-uniform) are flushed once per frame right before `vkQueueSubmit` instead of per write, and `vulkan/MGG_Profile.{h,cpp}` adds the always-compiled, runtime-gated (`MGRUNTIME_PROFILE` or the SD flag file `mgruntime-profile.flag`) profiler with `cpu` (average per-frame timers incl. `acquire`/`prepare`/`nxfps`/`xfer`/`total`), `max` (per-window worst timer), `swap` image count and draw/state counters. No rendering or sprite output change. |
| `patches/monogame-faudio-xact.patch` | **XACT/FM playback fix** (`docs/research/hw-defect-audio.md`): `MGA_Buffer_InitializeXact` never filled the `FAudioBuffer` descriptor (empty data/size/loop), so every XACT wave-bank sound mixed silence (and looped cues failed with `FAUDIO_E_INVALID_CALL` whose result was unchecked) - Stardew audio is 100% XACT (title music, SFX) while mg-smoke2's PCM `SoundEffect` beep worked. Fills the descriptor, fixes ADPCM duration, adds flushed `mg-audio:` diagnostics (device open, XACT buffer/voice init, first voice play, failures) |
| `patches/monogame-vorbis-and-depth-clear.patch` | **Ogg Vorbis SoundEffect decode + Clear guard**: adds `MGA_Buffer_InitializeVorbis` (`api_MGA.h`, `faudio/MGA_faudio.cpp`) which decodes in-memory Ogg Vorbis to 16-bit PCM with the `minivorbis` decoder already compiled into `common/MGM.cpp` (memory `ov_callbacks`, no temp file) and hands ownership of the PCM buffer to FAudio; `MGG_Vulkan.cpp` `MGG_GraphicsDevice_Clear` returns early when `num_attachments == 0` instead of calling `vkCmdClearAttachments` with an invalid zero count (e.g. `Clear(Stencil)` on a target without a stencil aspect) |
| `patches/monogame-profile-pacing.patch` | **Profiler `pacing` section + on-disk `VkPipelineCache` + pacing A/B knobs** (`docs/research/fps-render-path.md`; applied last, after `monogame-vorbis-and-depth-clear.patch`, regenerated on top of `monogame-hotpath-perf.patch` v2): adds the `pacing` section to `MGG_Profile.cpp` (`intervalMax`, `slow20`/`slow30`/`slow40` consecutive-present interval statistics, `acquire`/`prepare`/`presentAll` averages and `pipeUs`/`pipeMaxUs` = `vkCreateGraphicsPipelines` total/worst time), supporting `-DMGRUNTIME_PROFILE=1` force-on in `MGG_Profile_EnabledSlow()`, while keeping v2's `cpu` and `max` timer sections and runtime gating. Persists the `VkPipelineCache` to disk (`MGRUNTIME_PIPELINE_CACHE`, default `sdmc:/switch/StardewMAPI-nx/vk_pipeline_cache.bin` on Switch; header with magic/version/vendor/device/driver/`pipelineCacheUUID`; atomic temp+rename save, throttled; loaded as `initialData` with empty-cache fallback; sets `MESA_SHADER_CACHE_DISABLE=1` unless the user defined it; logs `mg-display: native pipeline cache loaded/saved/stale`). Adds `MGRUNTIME_PRESENT_MODE=fifo\|immediate\|mailbox` and `MGRUNTIME_SWAPCHAIN_IMAGES=N` runtime overrides and logs the swapchain present mode / offered modes / image count. Default rendering behaviour is unchanged (FIFO, same image count) when the env vars are unset. |
| `patches/monogame-profile-guard.patch` | **Profiler present guard**: `MGG_Profile_Present()` returns immediately unless `MGG_Profile_Enabled()` (`MGRUNTIME_PROFILE` / `-DMGRUNTIME_PROFILE=1`). Previously the function printed one `mg-profile:` line per second unconditionally even when the profiler was disabled (only the timer/counter probes were gated), bloating the launcher log; the switch now also gates the launcher's 3-second `mem:` heartbeat. |
| `patches/monogame-audit-fixes.patch` | **Audit 112 native hardening** (applied last): recoverable acquire/present `VK_ERROR_OUT_OF_DATE_KHR`/`VK_ERROR_SURFACE_LOST_KHR` recreate+retry instead of `VK_CHECK_RESULT` abort; safe swapchain recreate (format/colour-space fallback, validation before cleanup, NULL-swapchain guards, `frameIndex` recompute, no dangling `frame`/`swap` references in `Present`); `texture->frame`/`writeFrame` age + slot/target unbinding in `MGG_Texture_Destroy`; `MGVK_InvalidateRecordedState` after mid-frame command-buffer restarts (`GetBackBufferData`, `Texture_GetData`, `OcclusionQuery_End`) + `GetBackBufferData` bounds clamping/dangling `all_textures` fix; `MGG_Buffer_SetData`/`GetData`/`Texture_SetData`/`GetData` runtime bounds checks, `indexBufferDirty` on discard; `MGG_Shader_Create` bytecode bounds + exception containment; enum-switch defaults return safe values; `HalfSingle` -> `VK_FORMAT_R16_SFLOAT`; pipeline-cache monotonic throttle + `VK_INCOMPLETE` retry + keep dirty on write failure; Ogg `ov_fopen` failure handling; FAudio WAV/WAVEFORMAT validation, no `throw 0`, `reverbEffect` leak, `AppendBuffer` erase `break`; `MG_Asset_Open` FILE* leak/ftell; `MGI` checked growth + `MGI_FreeBuffer`; `MGP_sdl` icon/custom-cursor surface leaks, controller map, window list iteration, null checks |
| `patches/monogame-audit-fixes-round2.patch` | **Audit 112 round-2 native fixes** (applied last): Vulkan — count-changing swapchain recreate no longer marks a fresh never-submitted frame `is_rendering` (fence hang), `GetBackBufferData` readback submit no longer consumes/signals WSI semaphores owned by `Present` (`acquirePending` tracking), every `Present` early-return path drains pending buffer flushes + rotates dynamic-buffer drop lists and `MGG_Buffer_Destroy` scrubs `pendingFlushes` (VMA UAF), `frames[]` guards in Clear/SetViewport/Draw*/ResolveRenderTargets/OcclusionQuery_End/UpdateDescriptors/GetData, `MGVK_RecreateSwapChain` validates into locals and commits swapchain state only after `vkCreateSwapchainKHR` succeeds (retry works; chosen format stored), consistent `queueMutex` -> `transferMutex` lock order (ABBA deadlock), `VK_ERROR_SURFACE_LOST_KHR` recreates the `VkSurfaceKHR`, `PrepareFrame` resets `inRenderPass`/`renderTargetDirty`, null `MGG_Shader` guarded in SetShader/UpdatePipeline/Draw (safe no-op), pipeline-cache save splits write vs rename failures (failed temp write keeps last good cache and dirty flag); Audio — MP3 decoder calls `mp3dec_ex_close` (file/index leak), streaming `MGA_RawBuffer`s reclaimed on voice destroy, `Completed` waits for queued tail drain, `MGA_Buffer_InitializeFormatEx` takes a header length (legacy `MGA_Buffer_InitializeFormat` preserved; managed call site still needs handoff), mono pan matrix sign fix, Song position baseline after seek/replay, atomic voice state + pause/play race fix, condition-variable wait/notify instead of 100 ms sleep joins, OGG Vorbis decode hard-capped at 48 MiB and returns decoded byte count |
| `patches/sdl2-audit-fixes.patch` | **SDL2 Switch audio driver leaks**: allocate `buffer_tmp` once (was leaked per open), check `pool`/`buffer_tmp` allocations, unwind partial `audren`/`audrv` init on failure, `audrvMemPoolDetach` + free `pool` on close |
| `smoke/` | MonoGame Vulkan rung-2 smoke NRO: `App/` (C# `Game`, nullable, `mg-smoke2`), `main.c`, `nx_audio_wrap.c`, `aot_config.ini`, `global.json`, `shared/` (mono-nx launcher subset), `build_smoke.sh` |
| `.cache/` | Downloads + extracted pinned sources + mgfxc tool (git-ignored) |
| `build/` | Staged/patch trees, SDL2/FAudio install prefixes, objects, smoke trim/AOT/romfs (git-ignored) |
| `out/` | Final `libmgruntime.a`, `libSDL2.a`, `libFAudio.a`, `mg-smoke2.nro`, headers (git-ignored) |

### Smoke NRO (`out/mg-smoke2.nro`) — rung 2

`mg-smoke2` is a minimal MonoGame DesktopVK game at 1280×720 that still clears
to CornflowerBlue and auto-exits after 300 frames, and additionally:

* **SpriteBatch / SpriteEffect**: creates a 64×64 RGBA texture in memory
  (red/lime/blue/yellow quadrants), verifies it with `GetData`
  (`SPRITE: texture readback ... (ok)`), and draws it every frame through
  `SpriteBatch.Begin()/Draw()/End()` — four 128×128 corner sprites, a moving
  96×96 sprite and per-button source-rectangle indicator quads. Exercises the
  embedded `SpriteEffect.vk.mgfxo.h` SPIR-V, `vkCreateGraphicsPipelines` and
  NAK compile.
* **BasicEffect**: a 440×80 px vertex-colour gradient quad (`VertexPositionColor`,
  2 triangles, `DrawUserPrimitives`), a second stock effect/pipeline.
* **GamePad / Keyboard**: `mgruntime` registers the Switch-label SDL
  GameController mapping for the driver's name-derived GUID
  (`000038f853776974636820436f6e7400`) before `SDL_Init`; `GamePad.GetState(PlayerIndex.One)`
  reports `Switch Controller` with A/B/X/Y, Start/Back, shoulders, sticks and
  D-pad; `Keyboard.GetState()` sees keys. The app logs every press/release,
  stick change and key transition, moves/tints the sprite, and exits early on
  `Buttons.Start` (Switch PLUS) after frame 30. Mapping is Switch-labelled:
  Switch A→`Buttons.A`, B→`B`, X→`Y`, Y→`X`, Plus→`Start`, Minus→`Back`.
* **Audio**: `SoundEffect.Initialize()` + `new SoundEffect(pcm, 48000, Mono)`
  plays a 0.6 s 440 Hz tone; failures are caught and logged as
  `AUDIO: unavailable: ...` without aborting. `nx_audio_wrap.c` raises the SDL
  period to 1024 frames (21 ms) and moves the mixer/FACT threads to core 2 at
  `0x2A`/`0x2B` (`NX_AUDIO_SAMPLES`, `NX_AUDIO_CORE` override).

Verification: **NeXium 0.1.0 PASS** — `mg-smoke2: PASSED managed Main end rc=0`,
300 frames, 600 `mw3d` draw calls, 301 clears, 300 presents, SpriteEffect +
BasicEffect translated (`all ops covered`), 10 injected input events (A, B,
X+Y, left stick, Enter), FAudio playing (1024-frame 48 kHz device, mixer core 2),
27/27 presentation snapshots show the BasicEffect gradient quad, 0 error lines.
NeXium 0.1.0 cannot show the textured sprites: its compute engine skips NVK's
4096-invocation buffer→image upload shader (`compute-unsupported program=0xed80`),
so the host-side texture read is all zeros while the guest readback is exact.
Under NeXium the guest sleeps after the applet-exit IPC (kill the emulator
after `PASSED`); delete `%APPDATA%\NeXium\NRO\mg-smoke2.nro` before booting a
rebuilt NRO (stale-RomFS trap) and after testing.

* **Hardware** (retest pending with the fixed NRO): copy `out/mg-smoke2.nro` to
  `sdmc:/switch/StardewMAPI-nx/mg-smoke2.nro` (done via `tools/mtp-tool`) and
  launch from hbmenu in **full-memory / title-takeover mode** (hold **R**).
  Expected for ~5 s: CornflowerBlue background; four steady corner sprites and a
  moving centre sprite with red/green/blue/yellow quadrants; a correct
  red/green→blue/yellow gradient rectangle at top centre; left stick moves the
  sprite; A/B/X/Y tint it and light solid indicator squares
  (red/green/blue/yellow); a short 440 Hz beep at start (audibility still to be
  confirmed); PLUS exits early. No tearing, skew, flicker or missing frames.
  Log: `sdmc:/switch/StardewMAPI-nx/mg-smoke2.log` (appended; flushed per managed
  line), ends with `mg-smoke2: PASSED managed Main end rc=0`; clean return to
  hbmenu. Report the screen + full log if anything differs. Details, hardware
  run 1 results, root cause and retest checklist:
  `docs/research/monogame-smoke-ladder.md` (§10).

### Known limitations / next steps

* Rung 2 **hardware retest pending** with the fixed NRO (torn/skewed rendering
  from missing `vmaFlushAllocation` + early reuse of in-flight dynamic buffers
  was fixed in `patches/monogame-buffer-sync.patch`; audible tone and real
  controller were seen/initialized in hardware run 1 but audibility/full visual
  confirmation await the retest). NeXium 0.1.0's texture-upload compute skip,
  SDL's first-axis-change calibration quirk and an exploratory
  `RenderTarget2D.GetData` zero-readback finding are documented in
  `docs/research/monogame-smoke-ladder.md` §8.
* Audio: only the 1024-frame period + core-2 thread placement wraps are applied
  (same technique as terrabuilder `nx_audio.c`); the `audout`/`null` output
  backends, `audrenWaitFrame` wrap and close/pause wraps are not ported;
  real-hardware audio quality/audibility is still unverified.
* BasicEffect is drawn with vertex colours only; AlphaTestEffect,
  DualTextureEffect, EnvironmentMapEffect and SkinnedEffect are embedded but
  not yet drawn. Custom XNB effects still need `mgfxc /Profile:Vulkan` recompiles.
* Input: ZL/ZR map to SDL buttons that `MGP_sdl.cpp` turns into `INVALID`
  (not exposed as MonoGame triggers); rumble caps report false.
* SDL2 is built with `SDL_SWITCH_VULKAN_ONLY`: Switch SDL OpenGL/GLES is
  compiled out (the devkitPro `switch-mesa` 20.1 `libEGL.a` collides with the
  Mesa 26.2 symbols in turbo's `libvulkan.a`). The Vulkan path is unaffected.
* `MG_Storage_GetTotalSpace`/`GetFreeSpace` return 0 on Switch (no `statvfs`).
* `MGP_Platform_StartRunLoop` is a no-op stub (the native platform forces
  `Synchronous`; the managed `Game.Run()` uses `Platform.RunLoop()`).
* `MonoGame.Framework.dll` from this build is the DesktopVK (`NATIVE`) flavour;
  swapping it into PC Stardew is a later Phase 3 task (XNB custom-effect audit,
  docking/undocking resize handling, async asset-load limitations of DesktopVK,
  `VkPipelineCache` persistence).
* `dotnet-mgfxc` is restored from NuGet (not hash-pinned); ELF/NRO hashes vary
  between clean builds (timestamps).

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
| exelix11/mono-nx `native/shared` (copied into `smoke/shared/`, MIT - see `smoke/shared/LICENSE`, `smoke/shared/README.md`) | `285b277de16711344126cd90c2a21cfbd0d5d714` | MIT |
| inih (`smoke/shared/third_party/ini`, BSD-3-Clause) | via mono-nx | BSD-3-Clause |
| `smoke/nx_audio_wrap.c` (minimal original implementation of the SDL audio workaround; same technique as johnuzoka/terrabuilder-nx `native/shared/nx_audio.c`, no license file there — nothing copied) | — | original |

MonoGame's own `AGENTS.md` forbids AI-generated upstream submissions: this port
is a local fork patch set in our repository; do not send the patches upstream.
