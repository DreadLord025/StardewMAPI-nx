#!/usr/bin/env bash
# Build the StardewMAPI-nx MonoGame DesktopVK (Vulkan) native runtime for
# Nintendo Switch homebrew (devkitA64): libSDL2.a (with a Switch Vulkan WSI),
# libFAudio.a and libmgruntime.a (MonoGame v3.8.6.1 native runtime).
#
# Run from the host (Git Bash on Windows or Linux), from anywhere:
#   bash native/mgruntime/build.sh
#
# Host side: re-executes this script inside the pinned toolchain image
# (stardewmapi-nx-toolchain:20260219-rel3 = devkitpro/devkita64:20260219 +
# .NET SDK 9/11 + /opt/mono-nx-sdk) with native/mgruntime mounted at /work.
# Container side:
#   1. downloads + SHA-256-verifies the pinned sources into .cache/
#   2. stages and patches them into build/src/
#   3. builds SDL2 (devkitPro/SDL 2.28.5 + Switch Vulkan patch)  -> out/libSDL2.a
#   4. builds FAudio (static, SDL2 backend, Switch.cmake)         -> out/libFAudio.a
#   5. generates the Vulkan effect headers with mgfxc (pinned)    -> build/src/.../vulkan/*.vk.mgfxo.h
#   6. compiles MonoGame native/monogame (common+sdl+vulkan+faudio)
#      and archives it                                            -> out/libmgruntime.a
#   7. builds the MonoGame DesktopVK managed smoke NRO (see smoke/)
#      when MGRUNTIME_BUILD_SMOKE=1 (default 1 when the mono-nx SDK is present)
#
# Environment overrides (host side):
#   MGRUNTIME_TOOLCHAIN_IMAGE   default stardewmapi-nx-toolchain:20260219-rel3
# Environment overrides (container side):
#   MGRUNTIME_BUILD_SMOKE       1 (default) / 0 to skip the smoke NRO
#   MGRUNTIME_CLEAN_SRC         1 to re-copy + re-patch build/src (default auto)
#   MGRUNTIME_VMA_TRACE         1 to compile MGG_Vulkan.cpp with VMA allocation
#                               trace logging (-DMGRUNTIME_VMA_TRACE=1)
#   MGRUNTIME_PROFILE           1 forces the native frame profiler on by default
#                               (-DMGRUNTIME_PROFILE=1) and also emits
#                               out/libmgruntime-profile.a. The profiler
#                               (MGG_Profile.cpp) is always compiled into
#                               libmgruntime.a; at runtime MGRUNTIME_PROFILE=1
#                               (or the SD flag file
#                               /switch/StardewMAPI-nx/mgruntime-profile.flag)
#                               enables it without a rebuild and prints one
#                               'mg-profile:' line per second to stdout (counters,
#                               cpu/max timer sections and a 'pacing' section:
#                               intervalMax, slow20/30/40, acquire, prepare,
#                               presentAll, pipeUs/pipeMaxUs)
#
# Runtime environment overrides read by the patched MGVK runtime (set them with
# the launcher's '[mono] env = KEY=VALUE;...' in aot_config.ini; no rebuild):
#   MGRUNTIME_PIPELINE_CACHE=<path>|0   on-disk VkPipelineCache blob. Default on
#                               Switch: sdmc:/switch/StardewMAPI-nx/vk_pipeline_cache.bin;
#                               0/off disables it (and leaves Mesa's disk cache alone).
#                               While enabled, MESA_SHADER_CACHE_DISABLE=1 is set
#                               (unless already defined) to avoid a duplicate cache.
#   MGRUNTIME_PRESENT_MODE=fifo|immediate|mailbox   present-mode A/B override
#                               (default: FIFO, or IMMEDIATE when the game disabled
#                               vsync; unavailable modes fall back to FIFO)
#   MGRUNTIME_SWAPCHAIN_IMAGES=N   requested swapchain minImageCount override
#                               (clamped to the surface limits; default unchanged)
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

# ---------------------------------------------------------------------------
# Pinned downloads (all verified by SHA-256 before use)
# ---------------------------------------------------------------------------
# MonoGame v3.8.6.1 (Ms-PL) - source tarball of the GitHub tag
MONOGAME_VERSION="3.8.6.1"
MONOGAME_URL="https://github.com/MonoGame/MonoGame/archive/refs/tags/v3.8.6.1.tar.gz"
MONOGAME_SHA256="dac6605f7a4fbd278f39ca2ef3ee345b4a3d88b03eda060e402973191547c925"

# devkitPro/SDL branch switch-sdl-2.28 @ 0738d3c9f6993875e2f3dd0e8cc0bb4ae4440b4e
# (SDL 2.28.5 with the Switch video/audio/joystick drivers; zlib license)
SDL2_URL="https://github.com/devkitPro/SDL/archive/0738d3c9f6993875e2f3dd0e8cc0bb4ae4440b4e.tar.gz"
SDL2_SHA256="888b7641c08b878d7b856bae87ac85ac0a6235d73e375ca024449e14bd497412"

# MonoGame's pinned submodules (the same revisions as .gitmodules at v3.8.6.1)
VOLK_URL="https://github.com/zeux/volk/archive/3a8068a57417940cf2bf9d837a7bb60d015ca2f1.tar.gz"
VOLK_SHA256="d3ef910747001d583e2025927595cea2acf5c9fff1b443a8bb5bd96331f3a2e2"
VMA_URL="https://github.com/GPUOpen-LibrariesAndSDKs/VulkanMemoryAllocator/archive/0e89587db3ebee4d463f191bd296374c5fafc8ea.tar.gz"
VMA_SHA256="26f8029743343a73d3f9c456fcf44cd79efd36c1bb4a88b717fbddcf68209e68"
VULKAN_HEADERS_URL="https://github.com/KhronosGroup/Vulkan-Headers/archive/eaa319dade959cb61ed2229c8ea42e307cc8f8b3.tar.gz"
VULKAN_HEADERS_SHA256="700dcd2aeb3a7f7986998eae69a6a712bfaabf2524879328fe086c7132941411"
FAUDIO_URL="https://github.com/FNA-XNA/FAudio/archive/8a87fdc9242a7b507cf5c96c539334a1760c1ec7.tar.gz"
FAUDIO_SHA256="250ce60de23b00285352d2eb797e2701fe34ba6deff19ffeef79e854bf64a80c"
STB_URL="https://github.com/nothings/stb/archive/f58f558c120e9b32c217290b80bad1a0729fbb2c.tar.gz"
STB_SHA256="be1a5dad9ac38f42ef8abf00bd7db776101661b77603f832fcc0bae843d82846"
STB_IMAGE_SHARP_URL="https://github.com/StbSharp/StbImageSharp/archive/0ec6394bb7184e0576a3fa2e382a487c7ee82e9b.tar.gz"
STB_IMAGE_SHARP_SHA256="24cfef1285cb5aeb38195c5f59df3cb13a8393b36185ac857a1163cb993047b7"
STB_IMAGE_WRITE_SHARP_URL="https://github.com/StbSharp/StbImageWriteSharp/archive/c14f96af618175c73c1cbedbf613c6a0d3c996ee.tar.gz"
STB_IMAGE_WRITE_SHARP_SHA256="bbd51c9f0f8f7a46f846f9293d9d4eba75a659f8435ddce7aa892b6ff3ba668f"

# turbo-switch-vulkan v2.0 standard (Mesa 26.2.3 NVK libvulkan.a, VK_NN_vi_surface WSI)
TURBO_URL="https://github.com/kkozhelin/turbo-switch-vulkan/releases/download/v2.0/turbo-switch-vulkan-v2.0-standard.zip"
TURBO_ZIP_SHA256="c3eb5c64e343fa65edbe2705c315f1de103a42e6c6e9c31ed990388f876d22c5"
TURBO_LIBVULKAN_SHA256="0490c8780d04253e03c2af5cc14465680f60d9e2fab00ccbba3cbb2a92fc75a8"

# MonoGame Effect Compiler tool (matches the MonoGame tag; generates the
# embedded Vulkan stock-effect SPIR-V headers with /Profile:Vulkan).
MGFXC_VERSION="3.8.6.1"

# The host may itself have devkitPro in PATH (Git Bash MSYS2 maps C:\devkitPro
# to /opt/devkitpro), so use an explicit marker set on the docker run instead
# of probing for /opt/devkitpro to tell host from container.
if [ "${MGRUNTIME_IN_CONTAINER:-0}" != "1" ]; then
    if command -v cygpath >/dev/null 2>&1; then
        HOST_DIR="$(cygpath -m "$SCRIPT_DIR")"
    else
        HOST_DIR="$SCRIPT_DIR"
    fi
    IMAGE="${MGRUNTIME_TOOLCHAIN_IMAGE:-stardewmapi-nx-toolchain:20260219-rel3-sdk-net10}"
    DOCKER_ENV=(-e MGRUNTIME_IN_CONTAINER=1)
    if [ -n "${MGRUNTIME_BUILD_SMOKE:-}" ]; then
        DOCKER_ENV+=(-e "MGRUNTIME_BUILD_SMOKE=$MGRUNTIME_BUILD_SMOKE")
    fi
    if [ -n "${MGRUNTIME_CLEAN_SRC:-}" ]; then
        DOCKER_ENV+=(-e "MGRUNTIME_CLEAN_SRC=$MGRUNTIME_CLEAN_SRC")
    fi
    if [ -n "${MGRUNTIME_VMA_TRACE:-}" ]; then
        DOCKER_ENV+=(-e "MGRUNTIME_VMA_TRACE=$MGRUNTIME_VMA_TRACE")
    fi
    if [ -n "${MGRUNTIME_PROFILE:-}" ]; then
        DOCKER_ENV+=(-e "MGRUNTIME_PROFILE=$MGRUNTIME_PROFILE")
    fi
    echo "[mgruntime] host: launching $IMAGE with $HOST_DIR mounted at /work"
    MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' docker run --rm --platform linux/amd64 \
        "${DOCKER_ENV[@]}" \
        -v "$HOST_DIR:/work" -w /work "$IMAGE" \
        /bin/bash /work/build.sh
    status=$?
    if [ "$status" -ne 0 ]; then
        echo "[mgruntime] ERROR: container build failed (exit $status)" >&2
        exit "$status"
    fi
    for f in out/libmgruntime.a out/libSDL2.a out/libFAudio.a; do
        if [ ! -f "$SCRIPT_DIR/$f" ]; then
            echo "[mgruntime] ERROR: expected output not found: $SCRIPT_DIR/$f" >&2
            exit 1
        fi
        echo "[mgruntime] built: $f ($(wc -c < "$SCRIPT_DIR/$f" | tr -d '[:space:]') bytes)"
    done
    if [ -f "$SCRIPT_DIR/out/mg-smoke.nro" ]; then
        echo "[mgruntime] built: out/mg-smoke.nro ($(wc -c < "$SCRIPT_DIR/out/mg-smoke.nro" | tr -d '[:space:]') bytes)"
    fi
    exit 0
fi

# ---------------------------------------------------------------------------
# Container side.
# ---------------------------------------------------------------------------
cd "$SCRIPT_DIR"

if [ -f /opt/devkitpro/devkita64.sh ]; then
    # shellcheck disable=SC1091
    . /opt/devkitpro/devkita64.sh
fi
PORTLIBS="${PORTLIBS:-$DEVKITPRO/portlibs/switch}"
export PATH="$DEVKITPRO/devkitA64/bin:$DEVKITPRO/tools/bin:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

CACHE="$SCRIPT_DIR/.cache"
DL="$CACHE/dl"
SRC="$CACHE/src"
TOOLS="$CACHE/tools"
BUILD="$SCRIPT_DIR/build"
OUT="$SCRIPT_DIR/out"
PATCHES="$SCRIPT_DIR/patches"

mkdir -p "$CACHE" "$DL" "$SRC" "$TOOLS" "$BUILD" "$OUT"

verify_sha256() {
    # $1 = file, $2 = expected sha256 (lowercase hex)
    local actual
    actual="$(sha256sum "$1" | awk '{print $1}')"
    if [ "$actual" != "$2" ]; then
        echo "[mgruntime] ERROR: SHA-256 mismatch for $1" >&2
        echo "[mgruntime]   expected $2" >&2
        echo "[mgruntime]   actual   $actual" >&2
        exit 2
    fi
}

fetch_pinned() {
    # $1 = url, $2 = destination file, $3 = sha256
    local dest="$2"
    if [ ! -f "$dest" ]; then
        echo "[mgruntime] downloading $(basename "$dest")"
        curl -fsSL --retry 3 --retry-delay 2 -o "$dest.part" "$1"
        mv "$dest.part" "$dest"
    fi
    verify_sha256 "$dest" "$3"
}

extract_pinned() {
    # $1 = tarball, $2 = destination directory, $3 = marker path inside dest
    if [ ! -e "$2/$3" ]; then
        rm -rf "$2"
        mkdir -p "$2"
        tar -xzf "$1" -C "$2" --strip-components=1
    fi
}

echo "[mgruntime] toolchain: $(aarch64-none-elf-g++ --version | head -1)"

# --- 1. pinned downloads + extraction into .cache/src ----------------------
fetch_pinned "$MONOGAME_URL" "$DL/MonoGame-$MONOGAME_VERSION.tar.gz" "$MONOGAME_SHA256"
extract_pinned "$DL/MonoGame-$MONOGAME_VERSION.tar.gz" "$SRC/MonoGame-$MONOGAME_VERSION" "native/monogame/premake5.lua"

fetch_pinned "$SDL2_URL" "$DL/SDL2-devkitpro.tar.gz" "$SDL2_SHA256"
extract_pinned "$DL/SDL2-devkitpro.tar.gz" "$SRC/SDL2" "src/video/switch/SDL_switchvideo.c"

MG_EXT="$SRC/MonoGame-$MONOGAME_VERSION/native/monogame/external"
fetch_pinned "$VOLK_URL" "$DL/volk.tar.gz" "$VOLK_SHA256"
extract_pinned "$DL/volk.tar.gz" "$MG_EXT/volk" "volk.h"
fetch_pinned "$VMA_URL" "$DL/vma.tar.gz" "$VMA_SHA256"
extract_pinned "$DL/vma.tar.gz" "$MG_EXT/vma" "include/vk_mem_alloc.h"
fetch_pinned "$VULKAN_HEADERS_URL" "$DL/vulkan-headers.tar.gz" "$VULKAN_HEADERS_SHA256"
extract_pinned "$DL/vulkan-headers.tar.gz" "$MG_EXT/vulkan-headers" "include/vulkan/vulkan_vi.h"
fetch_pinned "$FAUDIO_URL" "$DL/faudio.tar.gz" "$FAUDIO_SHA256"
extract_pinned "$DL/faudio.tar.gz" "$MG_EXT/faudio" "include/FAudio.h"
fetch_pinned "$STB_URL" "$DL/stb.tar.gz" "$STB_SHA256"
extract_pinned "$DL/stb.tar.gz" "$SRC/MonoGame-$MONOGAME_VERSION/external/stb" "stb_image.h"
fetch_pinned "$STB_IMAGE_SHARP_URL" "$DL/StbImageSharp.tar.gz" "$STB_IMAGE_SHARP_SHA256"
extract_pinned "$DL/StbImageSharp.tar.gz" "$SRC/MonoGame-$MONOGAME_VERSION/ThirdParty/StbImageSharp" "src/StbImage.cs"
fetch_pinned "$STB_IMAGE_WRITE_SHARP_URL" "$DL/StbImageWriteSharp.tar.gz" "$STB_IMAGE_WRITE_SHARP_SHA256"
extract_pinned "$DL/StbImageWriteSharp.tar.gz" "$SRC/MonoGame-$MONOGAME_VERSION/ThirdParty/StbImageWriteSharp" "src/StbImageWrite.cs"

if [ ! -f "$CACHE/turbo/lib/libvulkan.a" ] || [ ! -f "$CACHE/turbo/stubs/switch_elf_stubs.c" ]; then
    fetch_pinned "$TURBO_URL" "$DL/turbo-switch-vulkan-v2.0-standard.zip" "$TURBO_ZIP_SHA256"
    rm -rf "$CACHE/turbo" && mkdir -p "$CACHE/turbo"
    unzip -q "$DL/turbo-switch-vulkan-v2.0-standard.zip" -d "$CACHE/turbo"
fi
verify_sha256 "$CACHE/turbo/lib/libvulkan.a" "$TURBO_LIBVULKAN_SHA256"
echo "[mgruntime] sha256 ok: all pinned sources"

# --- 2. stage + patch sources into build/src --------------------------------
STAGE_MG="$BUILD/src/MonoGame-$MONOGAME_VERSION"
STAGE_SDL="$BUILD/src/SDL2"
SDL_PREFIX="$BUILD/sdl2-install"
# Stamp the staged trees with the patch hashes so that editing a patch in
# patches/ re-stages (and rebuilds the affected library) even without
# MGRUNTIME_CLEAN_SRC=1.
MG_PATCH_HASH="$(cat "$PATCHES/monogame-switch.patch" "$PATCHES/monogame-buffer-sync.patch" "$PATCHES/monogame-vma-errors.patch" "$PATCHES/monogame-faudio-xact.patch" "$PATCHES/monogame-rumble.patch" "$PATCHES/monogame-salty-fps.patch" "$PATCHES/monogame-hotpath-perf.patch" "$PATCHES/monogame-vorbis-and-depth-clear.patch" "$PATCHES/monogame-profile-pacing.patch" "$PATCHES/monogame-profile-guard.patch" "$PATCHES/monogame-audit-fixes.patch" "$PATCHES/monogame-audit-fixes-round2.patch" | sha256sum | awk '{print $1}')"
SDL_PATCH_HASH="$(cat "$PATCHES/sdl2-vulkan.patch" "$PATCHES/sdl2-audio.patch" "$PATCHES/sdl2-rumble.patch" "$PATCHES/sdl2-audit-fixes.patch" | sha256sum | awk '{print $1}')"
if [ "${MGRUNTIME_CLEAN_SRC:-0}" = "1" ] || [ ! -f "$STAGE_MG/native/monogame/premake5.lua" ] \
    || [ "$(cat "$STAGE_MG/.mgruntime-patch" 2>/dev/null || true)" != "$MG_PATCH_HASH" ]; then
    rm -rf "$STAGE_MG"
    mkdir -p "$BUILD/src"
    cp -a "$SRC/MonoGame-$MONOGAME_VERSION" "$STAGE_MG"
    echo "[mgruntime] patching MonoGame (patches/monogame-switch.patch, patches/monogame-buffer-sync.patch, patches/monogame-vma-errors.patch, patches/monogame-faudio-xact.patch, patches/monogame-rumble.patch, patches/monogame-salty-fps.patch, patches/monogame-hotpath-perf.patch, patches/monogame-vorbis-and-depth-clear.patch, patches/monogame-profile-pacing.patch, patches/monogame-profile-guard.patch, patches/monogame-audit-fixes.patch, patches/monogame-audit-fixes-round2.patch)"
    ( cd "$STAGE_MG" && patch -p1 --no-backup-if-mismatch < "$PATCHES/monogame-switch.patch" )
    ( cd "$STAGE_MG" && patch -p1 --no-backup-if-mismatch < "$PATCHES/monogame-buffer-sync.patch" )
    ( cd "$STAGE_MG" && patch -p1 --no-backup-if-mismatch < "$PATCHES/monogame-vma-errors.patch" )
    ( cd "$STAGE_MG" && patch -p1 --no-backup-if-mismatch < "$PATCHES/monogame-faudio-xact.patch" )
    ( cd "$STAGE_MG" && patch -p1 --no-backup-if-mismatch < "$PATCHES/monogame-rumble.patch" )
    ( cd "$STAGE_MG" && patch -p1 --no-backup-if-mismatch < "$PATCHES/monogame-salty-fps.patch" )
    ( cd "$STAGE_MG" && patch -p1 --no-backup-if-mismatch < "$PATCHES/monogame-hotpath-perf.patch" )
    ( cd "$STAGE_MG" && patch -p1 --no-backup-if-mismatch < "$PATCHES/monogame-vorbis-and-depth-clear.patch" )
    ( cd "$STAGE_MG" && patch -p1 --no-backup-if-mismatch < "$PATCHES/monogame-profile-pacing.patch" )
    ( cd "$STAGE_MG" && patch -p1 --no-backup-if-mismatch < "$PATCHES/monogame-profile-guard.patch" )
    ( cd "$STAGE_MG" && patch -p1 --no-backup-if-mismatch < "$PATCHES/monogame-audit-fixes.patch" )
    ( cd "$STAGE_MG" && patch -p1 --no-backup-if-mismatch < "$PATCHES/monogame-audit-fixes-round2.patch" )
    printf '%s\n' "$MG_PATCH_HASH" > "$STAGE_MG/.mgruntime-patch"
fi
if [ "${MGRUNTIME_CLEAN_SRC:-0}" = "1" ] || [ ! -f "$STAGE_SDL/src/video/switch/SDL_switchvulkan.c" ] \
    || [ "$(cat "$STAGE_SDL/.mgruntime-patch" 2>/dev/null || true)" != "$SDL_PATCH_HASH" ]; then
    rm -rf "$STAGE_SDL" "$SDL_PREFIX"
    mkdir -p "$BUILD/src"
    cp -a "$SRC/SDL2" "$STAGE_SDL"
    echo "[mgruntime] patching SDL2 (patches/sdl2-vulkan.patch, patches/sdl2-audio.patch, patches/sdl2-rumble.patch, patches/sdl2-audit-fixes.patch)"
    ( cd "$STAGE_SDL" && patch -p1 --no-backup-if-mismatch < "$PATCHES/sdl2-vulkan.patch" )
    ( cd "$STAGE_SDL" && patch -p1 --no-backup-if-mismatch < "$PATCHES/sdl2-audio.patch" )
    ( cd "$STAGE_SDL" && patch -p1 --no-backup-if-mismatch < "$PATCHES/sdl2-rumble.patch" )
    ( cd "$STAGE_SDL" && patch -p1 --no-backup-if-mismatch < "$PATCHES/sdl2-audit-fixes.patch" )
    printf '%s\n' "$SDL_PATCH_HASH" > "$STAGE_SDL/.mgruntime-patch"
fi

# --- 3. SDL2 (static, Switch Vulkan WSI) ------------------------------------
if [ ! -f "$SDL_PREFIX/lib/libSDL2.a" ]; then
    echo "[mgruntime] building SDL2"
    (
        cd "$STAGE_SDL"
        ./configure --prefix="$SDL_PREFIX" --host=aarch64-none-elf \
            --disable-shared --enable-static --enable-audio --enable-joystick \
            --disable-power --disable-filesystem --enable-cpuinfo --enable-pthreads \
            --enable-timers --enable-video > "$BUILD/sdl2-configure.log" 2>&1
        make -j"$(nproc)" > "$BUILD/sdl2-make.log" 2>&1
        make install > "$BUILD/sdl2-install.log" 2>&1
    ) || { echo "[mgruntime] ERROR: SDL2 build failed"; tail -30 "$BUILD/sdl2-make.log" >&2; exit 1; }
    grep -E "Video drivers|Audio drivers" "$BUILD/sdl2-configure.log" | sed 's/^/[mgruntime]   /'
fi
if ! grep -q "SDL_VIDEO_VULKAN 1" "$STAGE_SDL/include/SDL_config.h"; then
    echo "[mgruntime] ERROR: SDL2 was configured without SDL_VIDEO_VULKAN" >&2
    exit 1
fi
cp "$SDL_PREFIX/lib/libSDL2.a" "$OUT/libSDL2.a"
echo "[mgruntime] SDL2: $(wc -c < "$OUT/libSDL2.a" | tr -d '[:space:]') bytes"

# --- 4. FAudio (static, SDL2 backend) ---------------------------------------
FAUDIO_SRC="$STAGE_MG/native/monogame/external/faudio"
FAUDIO_PREFIX="$BUILD/faudio-install"
if [ ! -f "$FAUDIO_PREFIX/lib/libFAudio.a" ]; then
    echo "[mgruntime] building FAudio"
    rm -rf "$BUILD/faudio" "$FAUDIO_PREFIX"
    cmake -S "$FAUDIO_SRC" -B "$BUILD/faudio" -G "Unix Makefiles" \
        -DCMAKE_TOOLCHAIN_FILE="$DEVKITPRO/cmake/Switch.cmake" \
        -DCMAKE_BUILD_TYPE=Release \
        -DCMAKE_INSTALL_PREFIX="$FAUDIO_PREFIX" \
        -DBUILD_SHARED_LIBS=OFF -DBUILD_SDL3=OFF -DBUILD_UTILS=OFF -DBUILD_TESTS=OFF \
        -DSDL2_INCLUDE_DIRS="$SDL_PREFIX/include;$SDL_PREFIX/include/SDL2" \
        -DSDL2_LIBRARIES="$SDL_PREFIX/lib/libSDL2.a" \
        > "$BUILD/faudio-configure.log" 2>&1
    cmake --build "$BUILD/faudio" -j"$(nproc)" > "$BUILD/faudio-build.log" 2>&1
    cmake --install "$BUILD/faudio" > "$BUILD/faudio-install.log" 2>&1
fi
cp "$FAUDIO_PREFIX/lib/libFAudio.a" "$OUT/libFAudio.a"
echo "[mgruntime] FAudio: $(wc -c < "$OUT/libFAudio.a" | tr -d '[:space:]') bytes"

# --- 5. Vulkan stock-effect headers (mgfxc /Profile:Vulkan) -----------------
MG_NATIVE="$STAGE_MG/native/monogame"
FX_DIR="$STAGE_MG/MonoGame.Framework/Platform/Graphics/Effect/Resources"
VK_DIR="$MG_NATIVE/vulkan"
if [ ! -f "$TOOLS/mgfxc/mgfxc" ]; then
    echo "[mgruntime] installing mgfxc $MGFXC_VERSION (NuGet tool)"
    mkdir -p "$TOOLS/mgfxc"
    dotnet tool install --tool-path "$TOOLS/mgfxc" dotnet-mgfxc --version "$MGFXC_VERSION" \
        > "$BUILD/mgfxc-install.log" 2>&1 || { tail -30 "$BUILD/mgfxc-install.log" >&2; exit 1; }
fi
SHADERS=(AlphaTestEffect BasicEffect DualTextureEffect EnvironmentMapEffect SkinnedEffect SpriteEffect)
for fx in "${SHADERS[@]}"; do
    if [ ! -f "$VK_DIR/$fx.vk.mgfxo.h" ]; then
        echo "[mgruntime] mgfxc $fx.fx (/Profile:Vulkan)"
        ( cd "$VK_DIR" && "$TOOLS/mgfxc/mgfxc" "$FX_DIR/$fx.fx" "$fx.vk.mgfxo.h" /Profile:Vulkan ) \
            > "$BUILD/mgfxc-$fx.log" 2>&1 || { tail -10 "$BUILD/mgfxc-$fx.log" >&2; exit 1; }
    fi
done

# --- 6. libmgruntime.a ------------------------------------------------------
CXX="${CXX:-aarch64-none-elf-g++}"
ARCH_FLAGS=(-march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE)
# -std=gnu++17: newlib only exposes alloca()/M_PI with GNU visibility.
MGRUNTIME_FLAGS=(
    -std=gnu++17 -O2 -g -ffunction-sections -fdata-sections
    "${ARCH_FLAGS[@]}"
    -D__SWITCH__ -DMG_SDL2 -DMG_VULKAN -DMG_FAUDIO -DDLL_EXPORT -DNDEBUG
    -Wall -Wextra -Wno-unused-parameter -Wno-missing-field-initializers
    -I"$MG_NATIVE/include"
    -I"$SDL_PREFIX/include" -I"$SDL_PREFIX/include/SDL2"
    -I"$MG_NATIVE/external/vulkan-headers/include"
    -I"$MG_NATIVE/external/volk"
    -I"$MG_NATIVE/external/vma/include"
    -I"$FAUDIO_PREFIX/include"
    -I"$STAGE_MG/external/stb"
    # libnx: MGG_SwitchFps.cpp uses the SaltyNX shared-memory IPC and shmem API.
    -isystem "$DEVKITPRO/libnx/include"
)
if [ "${MGRUNTIME_VMA_TRACE:-0}" = "1" ]; then
    MGRUNTIME_FLAGS+=(-DMGRUNTIME_VMA_TRACE=1)
    echo "[mgruntime] VMA allocation trace enabled (-DMGRUNTIME_VMA_TRACE=1)"
fi
if [ "${MGRUNTIME_PROFILE:-0}" = "1" ]; then
    MGRUNTIME_FLAGS+=(-DMGRUNTIME_PROFILE=1)
    echo "[mgruntime] native frame profiler forced on by default (-DMGRUNTIME_PROFILE=1, mg-profile: lines)"
fi
MGRUNTIME_SRCS=(
    common/MGI.cpp common/MGM.cpp common/MG_Asset.cpp common/mg_audio.cpp
    common/mg_hash.cpp common/mg_library.cpp common/MG_Storage.cpp
    sdl/MGP_sdl.cpp vulkan/MGG_Vulkan.cpp faudio/MGA_faudio.cpp
    vulkan/MGG_SwitchFps.cpp vulkan/MGG_Profile.cpp
)
OBJ_DIR="$BUILD/mgobj"
rm -rf "$OBJ_DIR" && mkdir -p "$OBJ_DIR"
echo "[mgruntime] compiling libmgruntime (${#MGRUNTIME_SRCS[@]} sources)"
for src in "${MGRUNTIME_SRCS[@]}"; do
    obj="$OBJ_DIR/$(basename "$src" .cpp).o"
    "$CXX" "${MGRUNTIME_FLAGS[@]}" -c "$MG_NATIVE/$src" -o "$obj" 2> "$OBJ_DIR/$(basename "$src").err" \
        || { echo "[mgruntime] ERROR compiling $src"; grep -E "error:" "$OBJ_DIR/$(basename "$src").err" | head -20 >&2; exit 1; }
done
rm -f "$OUT/libmgruntime.a"
aarch64-none-elf-ar rcsD "$OUT/libmgruntime.a" "$OBJ_DIR"/*.o
if [ "${MGRUNTIME_PROFILE:-0}" = "1" ]; then
    cp "$OUT/libmgruntime.a" "$OUT/libmgruntime-profile.a"
fi
mkdir -p "$OUT/include/mgruntime"
cp "$MG_NATIVE"/include/*.h "$OUT/include/mgruntime/"
echo "[mgruntime] libmgruntime: $(wc -c < "$OUT/libmgruntime.a" | tr -d '[:space:]') bytes, $(aarch64-none-elf-nm --defined-only -g "$OUT/libmgruntime.a" 2>/dev/null | grep -cE ' T (MGG_|MGP_|MGM_|MGA_|MGI_)' || true) exported API symbols"

# --- 7. MonoGame DesktopVK smoke NRO (managed + AOT + link) -----------------
if [ "${MGRUNTIME_BUILD_SMOKE:-1}" = "1" ] && [ -f "$SCRIPT_DIR/smoke/build_smoke.sh" ]; then
    MGRUNTIME_IN_CONTAINER=1 bash "$SCRIPT_DIR/smoke/build_smoke.sh"
fi

echo "[mgruntime] done"
