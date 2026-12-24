#!/usr/bin/env bash
# Build the Vulkan-compatible Content overlay for the vanilla Stardew effect
# Content/Effects/ShadowRemoveMG3.8.0.xnb (MonoGame 3.8.6.1 DesktopVK).
#
# The PC asset is MGFX v9 / OpenGL; MonoGame 3.8.6.1 DesktopVK (profile 80)
# rejects it in Effect.ReadHeader.  Our reconstructed pixel-shader-only
# ShadowRemove.fx (same semantics as the shipped GLSL) is compiled with the
# pinned dotnet-mgfxc 3.8.6.1 tool /Profile:Vulkan and wrapped into an
# uncompressed XNB with the 3.8.6.1 EffectReader type-creator string.
#
# Usage:
#   bash scripts/build_effect_overlay.sh [--fx PATH] [--out DIR] [--hashes CONTENT_DIR]
#
#   --fx PATH        Source .fx (default native/monogame-compat/effects/ShadowRemove.fx)
#   --out DIR        Overlay directory to (re)generate
#                    (default native/monogame-compat/effects/overlay; receives
#                    Effects/ShadowRemoveMG3.8.0.xnb, overlay root = Content/)
#   --hashes CONTENT Content directory whose ContentHashes.json should be refreshed
#                    for the overlaid file (runs scripts/refresh_content_hashes.py)
#
# Environment:
#   MGFXC   mgfxc executable or mgfxc.dll path (default: the cached
#           native/mgruntime/.cache/tools/mgfxc store, or `mgfxc` in PATH)
#
# The staging scripts (stage_nsp.sh / stage_package.sh) automatically merge
# native/monogame-compat/effects/overlay as a Content overlay (before
# --user-content overlays, so callers can override it) and refresh the MD5 in
# the staged ContentHashes.json.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
FX_DEFAULT="$REPO_ROOT/native/monogame-compat/effects/ShadowRemove.fx"
OUT_DEFAULT="$REPO_ROOT/native/monogame-compat/effects/overlay"
REL_XNB="Effects/ShadowRemoveMG3.8.0.xnb"

FX="$FX_DEFAULT"
OUT_DIR="$OUT_DEFAULT"
HASHES_CONTENT=""
while [[ $# -gt 0 ]]; do
    case "$1" in
        --fx) FX="$2"; shift 2 ;;
        --out) OUT_DIR="$2"; shift 2 ;;
        --hashes) HASHES_CONTENT="$2"; shift 2 ;;
        -h|--help) sed -n '2,30p' "$0"; exit 0 ;;
        *) echo "build_effect_overlay: unknown argument: $1" >&2; exit 2 ;;
    esac
done

require() { command -v "$1" >/dev/null 2>&1 || { echo "build_effect_overlay: missing tool: $1" >&2; exit 1; }; }
require python3
require dotnet

if [[ ! -f "$FX" ]]; then
    echo "build_effect_overlay: fx not found: $FX" >&2
    exit 1
fi

# Resolve mgfxc (pinned 3.8.6.1 tool).  Accept either the apphost or mgfxc.dll.
MGFXC_CMD=()
if [[ -n "${MGFXC:-}" ]]; then
    if [[ "$MGFXC" == *.dll ]]; then MGFXC_CMD=(dotnet "$MGFXC"); else MGFXC_CMD=("$MGFXC"); fi
else
    cached="$(find "$REPO_ROOT/native/mgruntime/.cache/tools/mgfxc" -path '*dotnet-mgfxc/3.8.6.1*/tools/*/any/mgfxc.dll' 2>/dev/null | head -n 1 || true)"
    if [[ -n "$cached" ]]; then
        MGFXC_CMD=(dotnet "$cached")
    elif command -v mgfxc >/dev/null 2>&1; then
        MGFXC_CMD=(mgfxc)
    fi
fi
if [[ ${#MGFXC_CMD[@]} -eq 0 ]]; then
    echo "build_effect_overlay: mgfxc not found (set MGFXC=... or install dotnet-mgfxc 3.8.6.1)" >&2
    exit 1
fi

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
# Compile from a neutral directory with a relative file name so the MGFX
# SourceFile string does not embed a host path (deterministic output).
cp "$FX" "$TMP/ShadowRemove.fx"
( cd "$TMP" && "${MGFXC_CMD[@]}" ShadowRemove.fx ShadowRemove.vk.mgfxo /Profile:Vulkan >/dev/null )
[[ -s "$TMP/ShadowRemove.vk.mgfxo" ]] || { echo "build_effect_overlay: mgfxc produced no output" >&2; exit 1; }

mkdir -p "$OUT_DIR/Effects"
python3 "$REPO_ROOT/native/monogame-compat/effects/wrap-effect-xnb.py" \
    "$TMP/ShadowRemove.vk.mgfxo" "$TMP/ShadowRemoveMG3.8.0.xnb"
cp "$TMP/ShadowRemoveMG3.8.0.xnb" "$OUT_DIR/$REL_XNB"

# Verify MGFX header: v11, profile 80 (Vulkan), 0x4D474658 ("MGFX").
python3 - "$OUT_DIR/$REL_XNB" <<'PY'
import struct, sys
data = open(sys.argv[1], "rb").read()
assert data[:4] == b"XNBw" and data[4] == 5 and data[5] & 0xC0 == 0, "bad XNB header"
total = struct.unpack_from("<i", data, 6)[0]
assert total == len(data), f"XNB length {total} != {len(data)}"
i = 10
def r7():
    global i
    v = shift = 0
    while True:
        b = data[i]; i += 1
        v |= (b & 0x7F) << shift
        if not b & 0x80: return v
        shift += 7
assert r7() == 1, "expected 1 reader"
slen = r7(); reader = data[i:i+slen].decode(); i += slen
assert reader == "Microsoft.Xna.Framework.Content.EffectReader, MonoGame.Framework, Version=3.8.3.1, Culture=neutral, PublicKeyToken=null", reader
assert struct.unpack_from("<i", data, i)[0] == 0; i += 4
assert r7() == 0 and r7() == 1
size = struct.unpack_from("<i", data, i)[0]; i += 4
assert size == len(data) - i, "effect data size mismatch"
mgfx = data[i:]
assert mgfx[:4] == b"MGFX" and mgfx[4] == 11 and mgfx[5] == 80, f"MGFX header {mgfx[:6].hex()}"
print(f"ShadowRemoveMG3.8.0.xnb: {len(data)} B, MGFX v{mgfx[4]} profile {mgfx[5]} (Vulkan), payload {size} B")
PY

if [[ -n "$HASHES_CONTENT" ]]; then
    python3 "$REPO_ROOT/scripts/refresh_content_hashes.py" "$HASHES_CONTENT" "$OUT_DIR"
fi

echo "build_effect_overlay: wrote $OUT_DIR/$REL_XNB"
