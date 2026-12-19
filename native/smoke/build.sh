#!/usr/bin/env bash
# Build the StardewMAPI-nx smoke test NRO in the devkitPro devkitA64 Docker image.
#
# Usage (from the repo root or anywhere else):
#   bash native/smoke/build.sh
#
# Environment overrides:
#   DEVKITPRO_IMAGE  Docker image to use (default: devkitpro/devkita64:latest)
#
# Output:
#   native/smoke/out/stardewmapi-smoke.nro
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

# Git Bash/MSYS reports POSIX paths (/c/...); Docker Desktop needs Windows paths.
if command -v cygpath >/dev/null 2>&1; then
    HOST_DIR="$(cygpath -m "$SCRIPT_DIR")"
else
    HOST_DIR="$SCRIPT_DIR"
fi

IMAGE="${DEVKITPRO_IMAGE:-devkitpro/devkita64:latest}"
NRO_NAME="stardewmapi-smoke.nro"

echo "[smoke] image:      $IMAGE"
echo "[smoke] source dir: $SCRIPT_DIR"

MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' docker run --rm \
    -v "$HOST_DIR:/work" \
    -w /work \
    "$IMAGE" \
    bash -c '
        set -euo pipefail
        if [ -f /opt/devkitpro/devkita64.sh ]; then
            # shellcheck disable=SC1091
            . /opt/devkitpro/devkita64.sh
        fi
        make clean
        make -j"$(nproc)"
        mkdir -p out
        cp -f stardewmapi-smoke.nro out/stardewmapi-smoke.nro
        ls -l out/stardewmapi-smoke.nro
    '

NRO_PATH="$SCRIPT_DIR/out/$NRO_NAME"
if [ ! -f "$NRO_PATH" ]; then
    echo "[smoke] ERROR: expected output not found: $NRO_PATH" >&2
    exit 1
fi
echo "[smoke] built: $NRO_PATH ($(wc -c < "$NRO_PATH" | tr -d '[:space:]') bytes)"
