#!/usr/bin/env bash
# Build the StardewMAPI-nx Vulkan (NVK) smoke-test NRO.
#
# Run from the host (Git Bash on Windows or Linux):
#   bash native/vk-smoke/build.sh
#
# Host side: re-executes this script inside the devkitPro devkitA64 image with
# this directory mounted at /work. Container side: downloads the pinned
# turbo-switch-vulkan v2.0 archive (Mesa 26.2.3 NVK libvulkan.a) and the pinned
# Khronos Vulkan-Headers into .cache/, verifies their SHA-256, compiles
# main.c + turbo's libelf stubs, links against libvulkan.a and packages
# out/vk-smoke.nro with nacptool + elf2nro.
#
# Environment overrides (host side):
#   VK_SMOKE_TOOLCHAIN_IMAGE   default devkitpro/devkita64:latest
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

# ---------------------------------------------------------------------------
# Pinned downloads
# ---------------------------------------------------------------------------
TURBO_VERSION="v2.0"
TURBO_URL="https://github.com/kkozhelin/turbo-switch-vulkan/releases/download/v2.0/turbo-switch-vulkan-v2.0-standard.zip"
TURBO_ZIP_SHA256="c3eb5c64e343fa65edbe2705c315f1de103a42e6c6e9c31ed990388f876d22c5"
# lib/libvulkan.a inside the zip (VALIDATION.json prebuilt_reference.libvulkan_a_standard)
TURBO_LIBVULKAN_SHA256="0490c8780d04253e03c2af5cc14465680f60d9e2fab00ccbba3cbb2a92fc75a8"

VULKAN_HEADERS_VERSION="v1.3.296"
VULKAN_HEADERS_URL="https://github.com/KhronosGroup/Vulkan-Headers/archive/refs/tags/v1.3.296.tar.gz"
VULKAN_HEADERS_SHA256="e204e0b3c19f622d197df945737f5db913d6621830999b8578d34e80a7c90585"

# The host may itself have devkitPro installed (Git Bash MSYS2 maps C:\devkitPro
# to /opt/devkitpro), so use an explicit marker set on the docker run instead of
# probing /opt/devkitpro to tell host from container.
if [ "${VK_SMOKE_IN_CONTAINER:-0}" != "1" ]; then
    # Host side: run inside the devkitPro image.
    if command -v cygpath >/dev/null 2>&1; then
        HOST_DIR="$(cygpath -m "$SCRIPT_DIR")"
    else
        HOST_DIR="$SCRIPT_DIR"
    fi
    IMAGE="${VK_SMOKE_TOOLCHAIN_IMAGE:-devkitpro/devkita64:latest}"
    echo "[vk-smoke] host: launching $IMAGE with $HOST_DIR mounted at /work"
    MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' docker run --rm --platform linux/amd64 \
        -e VK_SMOKE_IN_CONTAINER=1 \
        -v "$HOST_DIR:/work" -w /work "$IMAGE" \
        /bin/bash /work/build.sh
    status=$?
    if [ "$status" -ne 0 ]; then
        echo "[vk-smoke] ERROR: container build failed (exit $status)" >&2
        exit "$status"
    fi
    NRO_PATH="$SCRIPT_DIR/out/vk-smoke.nro"
    if [ ! -f "$NRO_PATH" ]; then
        echo "[vk-smoke] ERROR: expected output not found: $NRO_PATH" >&2
        exit 1
    fi
    echo "[vk-smoke] built: $NRO_PATH ($(wc -c < "$NRO_PATH" | tr -d '[:space:]') bytes)"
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

CACHE="$SCRIPT_DIR/.cache"
TURBO_DIR="$CACHE/turbo"
TURBO_ZIP="$CACHE/turbo-switch-vulkan-v2.0-standard.zip"
HEADERS_TARBALL="$CACHE/Vulkan-Headers-1.3.296.tar.gz"
HEADERS_DIR="$CACHE/vulkan-headers"

verify_sha256() {
    # $1 = file, $2 = expected sha256 (lowercase hex)
    local actual
    actual="$(sha256sum "$1" | awk '{print $1}')"
    if [ "$actual" != "$2" ]; then
        echo "[vk-smoke] ERROR: SHA-256 mismatch for $1" >&2
        echo "[vk-smoke]   expected $2" >&2
        echo "[vk-smoke]   actual   $actual" >&2
        exit 2
    fi
    echo "[vk-smoke] sha256 ok: $(basename "$1") ($actual)"
}

fetch() {
    # $1 = url, $2 = destination file (atomic: .part then mv)
    echo "[vk-smoke] downloading $1"
    curl -fL --retry 3 --retry-delay 2 -o "$2.part" "$1"
    mv "$2.part" "$2"
}

mkdir -p "$CACHE"

echo "[vk-smoke] toolchain: $(aarch64-none-elf-gcc --version | head -1)"

# --- 1/6 pinned turbo-switch-vulkan v2.0 (Mesa 26.2.3 NVK libvulkan.a) ------
if [ ! -f "$TURBO_DIR/lib/libvulkan.a" ] || [ ! -f "$TURBO_DIR/stubs/switch_elf_stubs.c" ]; then
    if [ ! -f "$TURBO_ZIP" ]; then
        fetch "$TURBO_URL" "$TURBO_ZIP"
    fi
    verify_sha256 "$TURBO_ZIP" "$TURBO_ZIP_SHA256"
    echo "[vk-smoke] extracting turbo-switch-vulkan $TURBO_VERSION into .cache/turbo"
    rm -rf "$TURBO_DIR"
    mkdir -p "$TURBO_DIR"
    unzip -q "$TURBO_ZIP" -d "$TURBO_DIR"
fi
verify_sha256 "$TURBO_DIR/lib/libvulkan.a" "$TURBO_LIBVULKAN_SHA256"

# --- 2/6 pinned Khronos Vulkan-Headers (Apache-2.0, includes vulkan_vi.h) ---
if [ ! -f "$HEADERS_DIR/include/vulkan/vulkan.h" ] || [ ! -f "$HEADERS_DIR/include/vulkan/vulkan_vi.h" ]; then
    if [ ! -f "$HEADERS_TARBALL" ]; then
        fetch "$VULKAN_HEADERS_URL" "$HEADERS_TARBALL"
    fi
    verify_sha256 "$HEADERS_TARBALL" "$VULKAN_HEADERS_SHA256"
    echo "[vk-smoke] extracting Khronos Vulkan-Headers $VULKAN_HEADERS_VERSION into .cache/vulkan-headers"
    rm -rf "$HEADERS_DIR"
    mkdir -p "$HEADERS_DIR"
    tar -xzf "$HEADERS_TARBALL" -C "$HEADERS_DIR" --strip-components=1
fi
if [ ! -f "$HEADERS_DIR/include/vulkan/vulkan_vi.h" ]; then
    echo "[vk-smoke] ERROR: $HEADERS_DIR/include/vulkan/vulkan_vi.h missing after extract" >&2
    exit 2
fi

rm -rf build out
mkdir -p build out

ARCH=(-march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE)
CFLAGS=(
    -g -Wall -Wextra -O2 -ffunction-sections -fdata-sections
    "${ARCH[@]}" -D__SWITCH__
    -I"$DEVKITPRO/libnx/include" -I"$PORTLIBS/include" -I"$HEADERS_DIR/include"
)

echo "[vk-smoke] 3/6 compiling main.c"
aarch64-none-elf-gcc "${CFLAGS[@]}" -c main.c -o build/main.o

echo "[vk-smoke] 4/6 compiling turbo libelf stubs"
aarch64-none-elf-gcc "${CFLAGS[@]}" -c "$TURBO_DIR/stubs/switch_elf_stubs.c" -o build/switch_elf_stubs.o

echo "[vk-smoke] 5/6 linking build/vk-smoke.elf"
aarch64-none-elf-gcc \
    -specs="$DEVKITPRO/libnx/switch.specs" -g "${ARCH[@]}" \
    -Wl,-Map,build/vk-smoke.map -Wl,--gc-sections \
    -L"$PORTLIBS/lib" -L"$DEVKITPRO/libnx/lib" \
    build/main.o build/switch_elf_stubs.o \
    -Wl,--start-group -L"$TURBO_DIR/lib" -lvulkan -lexpat -lzstd -lz -lnx -lstdc++ -lm -Wl,--end-group \
    -o build/vk-smoke.elf

echo "[vk-smoke] 6/6 packaging out/vk-smoke.nro"
nacptool --create "StardewMAPI-nx Vulkan Smoke" "StardewMAPI-nx" "1.0.0" build/vk-smoke.nacp
elf2nro build/vk-smoke.elf out/vk-smoke.nro --nacp=build/vk-smoke.nacp

aarch64-none-elf-size build/vk-smoke.elf
ls -l build/vk-smoke.elf build/vk-smoke.nacp out/vk-smoke.nro
sha256sum build/vk-smoke.elf out/vk-smoke.nro
echo "[vk-smoke] done: out/vk-smoke.nro ($(wc -c < out/vk-smoke.nro | tr -d '[:space:]') bytes)"
