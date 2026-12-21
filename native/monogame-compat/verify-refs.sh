#!/usr/bin/env bash
# Verify that every MonoGame.Framework type/member referenced by the Stardew
# Valley managed assemblies resolves in a candidate MonoGame.Framework.dll
# (Mono.Cecil metadata resolution; no game code is executed or modified).
#
# Host side only (needs the .NET SDK; no Docker):
#   bash native/monogame-compat/verify-refs.sh \
#       [--dll native/monogame-compat/out/MonoGame.Framework.dll] \
#       [--game-dir "C:/Program Files (x86)/Steam/steamapps/common/Stardew Valley"] \
#       [--extra-ref PATH]...   # e.g. the prebuilt SMAPI DLL (see below)
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DLL="$SCRIPT_DIR/out/MonoGame.Framework.dll"
GAME_DIR="${STARDEW_GAME_DIR:-C:/Program Files (x86)/Steam/steamapps/common/Stardew Valley}"
EXTRA_REFS=()

while [ "$#" -gt 0 ]; do
    case "$1" in
        --dll) [ "$#" -ge 2 ] || { echo "verify-refs: --dll requires a path" >&2; exit 2; }; DLL="$2"; shift 2 ;;
        --dll=*) DLL="${1#*=}"; shift ;;
        --game-dir) [ "$#" -ge 2 ] || { echo "verify-refs: --game-dir requires a path" >&2; exit 2; }; GAME_DIR="$2"; shift 2 ;;
        --game-dir=*) GAME_DIR="${1#*=}"; shift ;;
        --extra-ref) [ "$#" -ge 2 ] || { echo "verify-refs: --extra-ref requires a path" >&2; exit 2; }; EXTRA_REFS+=("$2"); shift 2 ;;
        --extra-ref=*) EXTRA_REFS+=("${1#*=}"); shift ;;
        -h|--help) sed -n '2,12p' "$0"; exit 0 ;;
        *) echo "verify-refs: unknown argument '$1'" >&2; exit 2 ;;
    esac
done

# SMAPI is compiled against desktop MonoGame 3.8.0.1641 too; check it by default when present
# (the prebuilt DLL lives in the Switch-Smapi submodule; e.g. Texture2D.CopyFromTexture was
# missing there and only showed up as a runtime AOT skip, see docs/research/smapi-aot-propagatetexture.md).
SMAPI_DLL="$SCRIPT_DIR/../../external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll"
if [ "${#EXTRA_REFS[@]}" -eq 0 ] && [ -f "$SMAPI_DLL" ]; then
    EXTRA_REFS+=("$SMAPI_DLL")
fi

if [ ! -f "$DLL" ]; then
    echo "verify-refs: DLL not found: $DLL (run build.sh first)" >&2
    exit 2
fi
for f in "Stardew Valley.dll" "StardewValley.GameData.dll" "xTile.dll" "BmFont.dll"; do
    if [ ! -f "$GAME_DIR/$f" ]; then
        echo "verify-refs: game assembly not found: $GAME_DIR/$f" >&2
        exit 2
    fi
done
for f in ${EXTRA_REFS[@]+"${EXTRA_REFS[@]}"}; do
    if [ ! -f "$f" ]; then
        echo "verify-refs: extra ref not found: $f" >&2
        exit 2
    fi
done

BUILD="$SCRIPT_DIR/build/refcheck"
mkdir -p "$BUILD"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
dotnet build "$SCRIPT_DIR/tools/RefCheck/RefCheck.csproj" -c Release -nologo -v:q \
    -p:BaseOutputPath="$BUILD/bin/" -p:BaseIntermediateOutputPath="$BUILD/obj/" \
    > "$BUILD/refcheck-build.log" 2>&1 || { echo "verify-refs: RefCheck build failed" >&2; tail -20 "$BUILD/refcheck-build.log" >&2; exit 1; }

dotnet "$BUILD/bin/Release/net11.0/RefCheck.dll" \
    --target "$DLL" --search-dir "$GAME_DIR" \
    --refs "$GAME_DIR/Stardew Valley.dll" "$GAME_DIR/StardewValley.GameData.dll" "$GAME_DIR/xTile.dll" "$GAME_DIR/BmFont.dll" \
    ${EXTRA_REFS[@]+"${EXTRA_REFS[@]}"}
