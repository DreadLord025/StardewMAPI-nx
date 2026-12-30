#!/usr/bin/env bash
# Build a Stardew Valley 1.6.15-compatible MonoGame.Framework.dll from pinned
# MonoGame v3.8.6.1 sources + patches/monogame-stardew-compat.patch.
#
# Run from the host (Git Bash on Windows or Linux), from anywhere:
#   bash native/monogame-compat/build.sh
#
# Host side: re-executes this script inside the pinned toolchain image
# (stardewmapi-nx-toolchain:20260219-rel3) with native/monogame-compat mounted
# at /work. Container side:
#   1. downloads + SHA-256-verifies MonoGame v3.8.6.1 and the two managed
#      submodule sources the Native project compiles (StbImageSharp,
#      StbImageWriteSharp) into .cache/
#   2. stages the tree into build/src/ and applies
#      patches/mgruntime/monogame-switch.patch (vendored native patch snapshot,
#      applied for parity with native/mgruntime; it does not touch managed code),
#      patches/monogame-stardew-compat.patch and
#      patches/monogame-stardew-hotpath.patch (SpriteBatch / SpriteEffect CPU
#      hot-path optimizations) and patches/monogame-stardew-hotpath2.patch
#      (fixed-pointer buffer uploads: no GCHandle.Alloc/Free per SetData),
#      patches/monogame-vorbis-audio.patch,
#      patches/monogame-audio-lazy.patch (lazy XACT WaveBank entries with an
#      LRU budget + evictable lazily-decoded Ogg Vorbis PCM buffers) and
#      patches/monogame-content-eviction.patch (ContentManager idle-asset
#      eviction + deferred main-thread texture finalizer disposal) and
#      patches/monogame-stardew-catchup.patch (bounded fixed-step catch-up in
#      Game.Tick: stop catch-up Updates once this Tick spent its DoUpdate
#      budget / step cap, then drop the leftover whole-step backlog;
#      STARDEWMAPI_MG_CATCHUP=0 disables, *_BUDGET_MS default 8, *_MAX default 32)
#      and patches/monogame-stardew-hotpath3.patch (draw hot-path: inline
#      SpriteBatcher sort over float SortKeys, dedicated sprite vertex buffer
#      with unvalidated upload, skip redundant native SetConstantBuffer calls
#      for an unchanged constant buffer, cached EffectPass sampler parameters,
#      cached SpriteEffect transform matrix; STARDEWMAPI_MG_FASTSORT=0 restores
#      the upstream Array.Sort)
#   3. dotnet build MonoGame.Framework/MonoGame.Framework.Native.csproj -c Release
#      -> out/MonoGame.Framework.dll (+ out/MonoGame.Framework.dll.sha256)
#
# The managed build needs no native rebuild for the compatibility/hotpath APIs:
# every added API except `MGA_Buffer_InitializeVorbis` is implemented on top of
# the existing mgruntime P/Invoke entry points. `monogame-vorbis-audio.patch`
# uses `MGA_Buffer_InitializeVorbis` from
# native/mgruntime/patches/monogame-vorbis-and-depth-clear.patch, so the link
# stage needs an `out/libmgruntime.a` built with that patch.
#
# Environment overrides (host side):
#   MONOGAME_COMPAT_TOOLCHAIN_IMAGE   default stardewmapi-nx-toolchain:20260219-rel3
# Environment overrides (container side):
#   MONOGAME_COMPAT_CLEAN_SRC         1 to re-copy + re-patch build/src
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

# The host may itself have devkitPro in PATH (Git Bash MSYS2 maps C:\devkitPro
# to /opt/devkitpro), so use an explicit marker set on the docker run instead
# of probing for /opt/devkitpro to tell host from container.
if [ "${MONOGAME_COMPAT_IN_CONTAINER:-0}" != "1" ]; then
    if command -v cygpath >/dev/null 2>&1; then
        HOST_DIR="$(cygpath -m "$SCRIPT_DIR")"
    else
        HOST_DIR="$SCRIPT_DIR"
    fi
    IMAGE="${MONOGAME_COMPAT_TOOLCHAIN_IMAGE:-${MGRUNTIME_TOOLCHAIN_IMAGE:-stardewmapi-nx-toolchain:20260219-rel3-sdk-net10}}"

    # Attribution/sync note: patches/mgruntime/monogame-switch.patch is a
    # vendored snapshot of native/mgruntime/patches/monogame-switch.patch.
    LIVE_SWITCH="$(dirname "$SCRIPT_DIR")/mgruntime/patches/monogame-switch.patch"
    VEND_SWITCH="$SCRIPT_DIR/patches/mgruntime/monogame-switch.patch"
    if [ -f "$LIVE_SWITCH" ] && [ -f "$VEND_SWITCH" ]; then
        live_hash="$(sha256sum "$LIVE_SWITCH" | awk '{print $1}')"
        vend_hash="$(sha256sum "$VEND_SWITCH" | awk '{print $1}')"
        if [ "$live_hash" != "$vend_hash" ]; then
            echo "[monogame-compat] NOTE: native/mgruntime/patches/monogame-switch.patch differs from the vendored snapshot (native-only; does not affect the managed DLL)."
        fi
    fi

    echo "[monogame-compat] host: launching $IMAGE with $HOST_DIR mounted at /work"
    DOCKER_ENV=(-e MONOGAME_COMPAT_IN_CONTAINER=1)
    if [ -n "${MONOGAME_COMPAT_CLEAN_SRC:-}" ]; then
        DOCKER_ENV+=(-e "MONOGAME_COMPAT_CLEAN_SRC=$MONOGAME_COMPAT_CLEAN_SRC")
    fi
    if ! MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' docker run --rm --platform linux/amd64 \
        "${DOCKER_ENV[@]}" \
        -v "$HOST_DIR:/work" -w /work "$IMAGE" \
        /bin/bash /work/build.sh; then
        echo "[monogame-compat] ERROR: container build failed" >&2
        exit 1
    fi
    dll="$SCRIPT_DIR/out/MonoGame.Framework.dll"
    if [ ! -f "$dll" ]; then
        echo "[monogame-compat] ERROR: expected output not found: $dll" >&2
        exit 1
    fi
    echo "[monogame-compat] built: out/MonoGame.Framework.dll ($(wc -c < "$dll" | tr -d '[:space:]') bytes)"
    echo "[monogame-compat] sha256: $(sha256sum "$dll" | awk '{print $1}')"
    exit 0
fi

# ---------------------------------------------------------------------------
# Container side.
# ---------------------------------------------------------------------------
cd "$SCRIPT_DIR"

export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

CACHE="$SCRIPT_DIR/.cache"
DL="$CACHE/dl"
SRC="$CACHE/src"
BUILD="$SCRIPT_DIR/build"
OUT="$SCRIPT_DIR/out"
PATCHES="$SCRIPT_DIR/patches"

mkdir -p "$CACHE" "$DL" "$SRC" "$BUILD" "$OUT"

verify_sha256() {
    # $1 = file, $2 = expected sha256 (lowercase hex)
    local actual
    actual="$(sha256sum "$1" | awk '{print $1}')"
    if [ "$actual" != "$2" ]; then
        echo "[monogame-compat] ERROR: SHA-256 mismatch for $1" >&2
        echo "[monogame-compat]   expected $2" >&2
        echo "[monogame-compat]   actual   $actual" >&2
        exit 2
    fi
}

fetch_pinned() {
    # $1 = url, $2 = destination file, $3 = sha256
    local dest="$2"
    if [ ! -f "$dest" ]; then
        echo "[monogame-compat] downloading $(basename "$dest")"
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

# ---------------------------------------------------------------------------
# Pinned sources (same MonoGame tag + submodule commits as native/mgruntime).
# ---------------------------------------------------------------------------
MONOGAME_VERSION="3.8.6.1"
MONOGAME_URL="https://github.com/MonoGame/MonoGame/archive/refs/tags/v3.8.6.1.tar.gz"
MONOGAME_SHA256="dac6605f7a4fbd278f39ca2ef3ee345b4a3d88b03eda060e402973191547c925"

# MonoGame v3.8.6.1 submodule revisions (managed source compiled by
# MonoGame.Framework.Native.csproj):
#   ThirdParty/StbImageSharp      0ec6394bb7184e0576a3fa2e382a487c7ee82e9b
#   ThirdParty/StbImageWriteSharp c14f96af618175c73c1cbedbf613c6a0d3c996ee
STB_IMAGE_SHARP_URL="https://github.com/StbSharp/StbImageSharp/archive/0ec6394bb7184e0576a3fa2e382a487c7ee82e9b.tar.gz"
STB_IMAGE_SHARP_SHA256="24cfef1285cb5aeb38195c5f59df3cb13a8393b36185ac857a1163cb993047b7"
STB_IMAGE_WRITE_SHARP_URL="https://github.com/StbSharp/StbImageWriteSharp/archive/c14f96af618175c73c1cbedbf613c6a0d3c996ee.tar.gz"
STB_IMAGE_WRITE_SHARP_SHA256="bbd51c9f0f8f7a46f846f9293d9d4eba75a659f8435ddce7aa892b6ff3ba668f"

echo "[monogame-compat] dotnet: $(dotnet --version)"

fetch_pinned "$MONOGAME_URL" "$DL/MonoGame-$MONOGAME_VERSION.tar.gz" "$MONOGAME_SHA256"
extract_pinned "$DL/MonoGame-$MONOGAME_VERSION.tar.gz" "$SRC/MonoGame-$MONOGAME_VERSION" "MonoGame.Framework/MonoGame.Framework.Native.csproj"

MG_SRC="$SRC/MonoGame-$MONOGAME_VERSION"
fetch_pinned "$STB_IMAGE_SHARP_URL" "$DL/StbImageSharp.tar.gz" "$STB_IMAGE_SHARP_SHA256"
extract_pinned "$DL/StbImageSharp.tar.gz" "$MG_SRC/ThirdParty/StbImageSharp" "src/StbImage.cs"
fetch_pinned "$STB_IMAGE_WRITE_SHARP_URL" "$DL/StbImageWriteSharp.tar.gz" "$STB_IMAGE_WRITE_SHARP_SHA256"
extract_pinned "$DL/StbImageWriteSharp.tar.gz" "$MG_SRC/ThirdParty/StbImageWriteSharp" "src/StbImageWrite.cs"
echo "[monogame-compat] sha256 ok: all pinned sources"

# ---------------------------------------------------------------------------
# Stage + patch sources into build/src.
# ---------------------------------------------------------------------------
STAGE="$BUILD/src/MonoGame-$MONOGAME_VERSION"
SWITCH_PATCH="$PATCHES/mgruntime/monogame-switch.patch"
COMPAT_PATCH="$PATCHES/monogame-stardew-compat.patch"
HOTPATH_PATCH="$PATCHES/monogame-stardew-hotpath.patch"
HOTPATH2_PATCH="$PATCHES/monogame-stardew-hotpath2.patch"
ASSET_LOAD_PATCH="$PATCHES/monogame-asset-load.patch"
VORBIS_PATCH="$PATCHES/monogame-vorbis-audio.patch"
LAZY_PATCH="$PATCHES/monogame-audio-lazy.patch"
EVICTION_PATCH="$PATCHES/monogame-content-eviction.patch"
CATCHUP_PATCH="$PATCHES/monogame-stardew-catchup.patch"
HOTPATH3_PATCH="$PATCHES/monogame-stardew-hotpath3.patch"
RUNTIME_FIXES_PATCH="$PATCHES/monogame-runtime-fixes.patch"
for p in "$SWITCH_PATCH" "$COMPAT_PATCH" "$HOTPATH_PATCH" "$HOTPATH2_PATCH" "$ASSET_LOAD_PATCH" "$VORBIS_PATCH" "$LAZY_PATCH" "$EVICTION_PATCH" "$CATCHUP_PATCH" "$HOTPATH3_PATCH" "$RUNTIME_FIXES_PATCH"; do
    if [ ! -f "$p" ]; then
        echo "[monogame-compat] ERROR: missing patch: $p" >&2
        exit 2
    fi
done
PATCH_HASH="$(cat "$SWITCH_PATCH" "$COMPAT_PATCH" "$HOTPATH_PATCH" "$HOTPATH2_PATCH" "$ASSET_LOAD_PATCH" "$VORBIS_PATCH" "$LAZY_PATCH" "$EVICTION_PATCH" "$CATCHUP_PATCH" "$HOTPATH3_PATCH" "$RUNTIME_FIXES_PATCH" | sha256sum | awk '{print $1}')"
if [ "${MONOGAME_COMPAT_CLEAN_SRC:-0}" = "1" ] || [ ! -f "$STAGE/MonoGame.Framework/MonoGame.Framework.Native.csproj" ] \
    || [ "$(cat "$STAGE/.monogame-compat-patch" 2>/dev/null || true)" != "$PATCH_HASH" ]; then
    rm -rf "$STAGE"
    mkdir -p "$BUILD/src"
    cp -a "$MG_SRC" "$STAGE"
    # The GitHub tag tarball mixes CRLF (e.g. Game.cs, SoundEffect.cs) and LF
    # files. Normalize the managed sources to LF so the unified diff applies
    # identically with every GNU patch (2.7.6 on Debian and 2.8.1 on MSYS2).
    find "$STAGE/MonoGame.Framework" -type f -name '*.cs' -print0 | xargs -0 sed -i 's/\r$//'
    echo "[monogame-compat] patching MonoGame (patches/mgruntime/monogame-switch.patch)"
    ( cd "$STAGE" && patch -p1 --no-backup-if-mismatch < "$SWITCH_PATCH" )
    echo "[monogame-compat] patching MonoGame (patches/monogame-stardew-compat.patch)"
    ( cd "$STAGE" && patch -p1 --no-backup-if-mismatch < "$COMPAT_PATCH" )
    echo "[monogame-compat] patching MonoGame (patches/monogame-stardew-hotpath.patch)"
    ( cd "$STAGE" && patch -p1 --no-backup-if-mismatch < "$HOTPATH_PATCH" )
    echo "[monogame-compat] patching MonoGame (patches/monogame-stardew-hotpath2.patch)"
    ( cd "$STAGE" && patch -p1 --no-backup-if-mismatch < "$HOTPATH2_PATCH" )
    echo "[monogame-compat] patching MonoGame (patches/monogame-asset-load.patch)"
    ( cd "$STAGE" && patch -p1 --no-backup-if-mismatch < "$ASSET_LOAD_PATCH" )
    echo "[monogame-compat] patching MonoGame (patches/monogame-vorbis-audio.patch)"
    ( cd "$STAGE" && patch -p1 --no-backup-if-mismatch < "$VORBIS_PATCH" )
    echo "[monogame-compat] patching MonoGame (patches/monogame-audio-lazy.patch)"
    ( cd "$STAGE" && patch -p1 --no-backup-if-mismatch < "$LAZY_PATCH" )
    echo "[monogame-compat] patching MonoGame (patches/monogame-content-eviction.patch)"
    ( cd "$STAGE" && patch -p1 --no-backup-if-mismatch < "$EVICTION_PATCH" )
    echo "[monogame-compat] patching MonoGame (patches/monogame-stardew-catchup.patch)"
    ( cd "$STAGE" && patch -p1 --no-backup-if-mismatch < "$CATCHUP_PATCH" )
    echo "[monogame-compat] patching MonoGame (patches/monogame-stardew-hotpath3.patch)"
    ( cd "$STAGE" && patch -p1 --no-backup-if-mismatch < "$HOTPATH3_PATCH" )
    echo "[monogame-compat] patching MonoGame (patches/monogame-runtime-fixes.patch)"
    ( cd "$STAGE" && patch -p1 --no-backup-if-mismatch < "$RUNTIME_FIXES_PATCH" )
    if find "$STAGE" -name '*.rej' | grep -q .; then
        echo "[monogame-compat] ERROR: patch left reject files:" >&2
        find "$STAGE" -name '*.rej' >&2
        exit 1
    fi
    printf '%s\n' "$PATCH_HASH" > "$STAGE/.monogame-compat-patch"
fi

# ---------------------------------------------------------------------------
# Managed MonoGame.Framework.dll (Native/DesktopVK platform).
# ---------------------------------------------------------------------------
MG_OUT="$BUILD/mgmanaged"
mkdir -p "$OUT" "$MG_OUT"
echo "[monogame-compat] dotnet build MonoGame.Framework.Native.csproj -c Release"
if ! dotnet build "$STAGE/MonoGame.Framework/MonoGame.Framework.Native.csproj" -c Release -nologo -v:m \
    -p:BaseOutputPath="$MG_OUT/bin/" -p:BaseIntermediateOutputPath="$MG_OUT/obj/" \
    > "$BUILD/monogame-build.log" 2>&1; then
    echo "[monogame-compat] ERROR: MonoGame.Framework.Native build failed" >&2
    tail -40 "$BUILD/monogame-build.log" >&2
    exit 1
fi
if grep -qE "error [A-Z]+[0-9]+" "$BUILD/monogame-build.log"; then
    echo "[monogame-compat] ERROR: build log reports errors:" >&2
    grep -E "error [A-Z]+[0-9]+" "$BUILD/monogame-build.log" | head -20 >&2
    exit 1
fi
grep -E "warning [A-Z]+[0-9]+" "$BUILD/monogame-build.log" | sort -u > "$BUILD/monogame-warnings.txt" || true
warnings="$(wc -l < "$BUILD/monogame-warnings.txt" | tr -d '[:space:]')"
echo "[monogame-compat] build ok: 0 errors, $warnings unique warnings (upstream baseline: 29)"

MG_DLL="$MG_OUT/bin/Release/MonoGame.Framework.dll"
if [ ! -f "$MG_DLL" ]; then
    echo "[monogame-compat] ERROR: built DLL not found: $MG_DLL" >&2
    exit 1
fi
cp "$MG_DLL" "$OUT/MonoGame.Framework.dll"
( cd "$OUT" && sha256sum MonoGame.Framework.dll > MonoGame.Framework.dll.sha256 )
echo "[monogame-compat] built: out/MonoGame.Framework.dll ($(wc -c < "$OUT/MonoGame.Framework.dll" | tr -d '[:space:]') bytes)"
echo "[monogame-compat] sha256: $(awk '{print $1}' "$OUT/MonoGame.Framework.dll.sha256")"
echo "[monogame-compat] done"
