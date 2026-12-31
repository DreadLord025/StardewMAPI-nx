#!/usr/bin/env bash
# stage_prepare.sh - validate user inputs and create the prepared build workspace.
#
# Copies (never moves) the user-supplied Stardew Valley PC Content/ directory,
# top-level managed assemblies/runtime files, optional mods, and the Switch
# assets overlay into <workdir>/build/prepare. The source game directory is
# never modified and no game-derived file is written into this repository.
#
# All paths in the stage manifest are relative to the prepare stage directory
# so later stages and containers see a stable contract.

set -euo pipefail

STARDEWMAPI_NX_LOG_TAG="stage_prepare"
# shellcheck source=common.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

usage() {
    cat <<'EOF'
Usage: scripts/stage_prepare.sh --game-dir PATH [options]

Required:
  --game-dir PATH         Legal Stardew Valley PC install directory. Must contain
                          Content/ and the managed game assemblies.

Options:
  --content-dir PATH      Override the Content directory (default: GAME_DIR/Content)
  --assemblies-dir PATH   Override the managed assemblies directory (default: GAME_DIR)
  --mods-dir PATH         Directory of mod folders to stage. If omitted and
                          GAME_DIR/Mods exists, that directory is staged.
  --overlay PATH          Switch assets overlay (default: <repo>/assets/switch, or
                          $STARDEWMAPI_NX_OVERLAY_DIR)
  --allow-missing-overlay Continue without an overlay (logs a warning)
  --workdir PATH          Work/cache root (default: $STARDEWMAPI_NX_WORKDIR or
                          ~/.cache/stardewmapi-nx)
  --version VERSION       Version string recorded in the manifest (default: 1.00)
  --clean                 Remove the existing prepare stage directory first
  -h, --help              Show this help

Environment:
  STARDEWMAPI_NX_WORKDIR             Default work directory
  STARDEWMAPI_NX_OVERLAY_DIR         Default overlay directory
  STARDEWMAPI_NX_REQUIRED_ASSEMBLIES Comma-separated check list (default:
                                     "Stardew Valley.dll,MonoGame.Framework.dll")
  STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO=1  Permit a workdir inside the repo (not recommended)

Exit status:
  0  prepared successfully
  1  invalid arguments or input
EOF
}

GAME_DIR=""
CONTENT_DIR=""
ASSEMBLIES_DIR=""
MODS_DIR=""
OVERLAY_DIR=""
WORKDIR=""
VERSION=""
ALLOW_MISSING_OVERLAY=0
CLEAN=0

while [[ $# -gt 0 ]]; do
    case "$1" in
        --game-dir)
            [[ $# -ge 2 ]] || die "--game-dir requires a path"
            GAME_DIR="$2"; shift 2 ;;
        --game-dir=*)
            GAME_DIR="${1#*=}"; shift ;;
        --content-dir)
            [[ $# -ge 2 ]] || die "--content-dir requires a path"
            CONTENT_DIR="$2"; shift 2 ;;
        --content-dir=*)
            CONTENT_DIR="${1#*=}"; shift ;;
        --assemblies-dir)
            [[ $# -ge 2 ]] || die "--assemblies-dir requires a path"
            ASSEMBLIES_DIR="$2"; shift 2 ;;
        --assemblies-dir=*)
            ASSEMBLIES_DIR="${1#*=}"; shift ;;
        --mods-dir)
            [[ $# -ge 2 ]] || die "--mods-dir requires a path"
            MODS_DIR="$2"; shift 2 ;;
        --mods-dir=*)
            MODS_DIR="${1#*=}"; shift ;;
        --overlay)
            [[ $# -ge 2 ]] || die "--overlay requires a path"
            OVERLAY_DIR="$2"; shift 2 ;;
        --overlay=*)
            OVERLAY_DIR="${1#*=}"; shift ;;
        --workdir)
            [[ $# -ge 2 ]] || die "--workdir requires a path"
            WORKDIR="$2"; shift 2 ;;
        --workdir=*)
            WORKDIR="${1#*=}"; shift ;;
        --version)
            [[ $# -ge 2 ]] || die "--version requires a value"
            VERSION="$2"; shift 2 ;;
        --version=*)
            VERSION="${1#*=}"; shift ;;
        --allow-missing-overlay)
            ALLOW_MISSING_OVERLAY=1; shift ;;
        --clean)
            CLEAN=1; shift ;;
        -h|--help)
            usage; exit 0 ;;
        *)
            usage >&2
            die "unknown argument: $1" ;;
    esac
done

if [[ -z "$GAME_DIR" ]]; then
    usage >&2
    die "--game-dir is required"
fi

GAME_DIR="$(abspath "$GAME_DIR")"
require_dir "$GAME_DIR" "Stardew Valley game directory not found"
GAME_DIR="$(abspath "$GAME_DIR")"

CONTENT_DIR="${CONTENT_DIR:-$GAME_DIR/Content}"
CONTENT_DIR="$(abspath "$CONTENT_DIR")"
require_dir "$CONTENT_DIR" "Content directory not found. Expected a legal Stardew Valley PC install with Content/ (or pass --content-dir)"
if [[ "$(dir_file_count "$CONTENT_DIR")" == "0" ]]; then
    die "Content directory is empty: $CONTENT_DIR"
fi

ASSEMBLIES_DIR="${ASSEMBLIES_DIR:-$GAME_DIR}"
ASSEMBLIES_DIR="$(abspath "$ASSEMBLIES_DIR")"
require_dir "$ASSEMBLIES_DIR" "managed assemblies directory not found"

required_assemblies=()
if [[ -n "${STARDEWMAPI_NX_REQUIRED_ASSEMBLIES:-}" ]]; then
    IFS=',' read -r -a _required_raw <<< "$STARDEWMAPI_NX_REQUIRED_ASSEMBLIES"
    for _name in "${_required_raw[@]}"; do
        _name="$(trim "$_name")"
        if [[ -n "$_name" ]]; then
            required_assemblies+=("$_name")
        fi
    done
else
    required_assemblies=("Stardew Valley.dll" "MonoGame.Framework.dll")
fi

missing_assemblies=()
for _name in "${required_assemblies[@]}"; do
    if [[ ! -f "$ASSEMBLIES_DIR/$_name" ]]; then
        missing_assemblies+=("$_name")
    fi
done
if (( ${#missing_assemblies[@]} > 0 )); then
    error "missing required game assemblies in $ASSEMBLIES_DIR: ${missing_assemblies[*]}"
    log "Provide a complete legal Stardew Valley PC install, or override the check list with STARDEWMAPI_NX_REQUIRED_ASSEMBLIES (comma-separated)."
    exit 1
fi

MODS_SOURCE=""
if [[ -n "$MODS_DIR" ]]; then
    MODS_DIR="$(abspath "$MODS_DIR")"
    require_dir "$MODS_DIR" "mods directory not found"
    MODS_SOURCE="$MODS_DIR"
elif [[ -d "$GAME_DIR/Mods" ]]; then
    MODS_SOURCE="$(abspath "$GAME_DIR/Mods")"
    log "Using game directory Mods/ as the mods source: $MODS_SOURCE"
fi

OVERLAY_DIR="${OVERLAY_DIR:-${STARDEWMAPI_NX_OVERLAY_DIR:-$STARDEWMAPI_NX_REPO_ROOT/assets/switch}}"
OVERLAY_PRESENT=0
if [[ -n "$OVERLAY_DIR" ]]; then
    OVERLAY_DIR="$(abspath "$OVERLAY_DIR")"
    if [[ -d "$OVERLAY_DIR" ]]; then
        OVERLAY_PRESENT=1
    elif (( ALLOW_MISSING_OVERLAY )); then
        warn "Switch assets overlay not found: $OVERLAY_DIR (continuing because --allow-missing-overlay was passed)"
        OVERLAY_DIR=""
    else
        error "Switch assets overlay not found: $OVERLAY_DIR"
        log "Create assets/switch (see docs/research/toolchain-layout.md), pass --overlay PATH, or pass --allow-missing-overlay for a prepare-only test."
        exit 1
    fi
fi

if [[ -z "$VERSION" ]]; then
    VERSION="${STARDEWMAPI_NX_VERSION:-}"
fi
if [[ -z "$VERSION" ]]; then
    VERSION="1.00"
fi

WORKDIR="$(resolve_workdir "$WORKDIR")"
ensure_outside_repo "$WORKDIR" "work directory" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO
mkdir -p "$WORKDIR"

STAGE_DIR="$(stage_dir_for "$WORKDIR" prepare)"
STAGE_DIR="$(abspath "$STAGE_DIR")"
ensure_outside_repo "$STAGE_DIR" "prepare stage directory" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO

if (( CLEAN )); then
    rm -rf "$STAGE_DIR"
fi

# Refresh copied subtrees so removed source files never linger across runs.
rm -rf \
    "$STAGE_DIR/game/Content" \
    "$STAGE_DIR/game/managed" \
    "$STAGE_DIR/mods" \
    "$STAGE_DIR/overlay" \
    "$STAGE_DIR/prepare.json"
mkdir -p \
    "$STAGE_DIR/game/Content" \
    "$STAGE_DIR/game/managed" \
    "$STAGE_DIR/mods" \
    "$STAGE_DIR/overlay"

log "Game directory: $GAME_DIR"
log "Content directory: $CONTENT_DIR"
log "Assemblies directory: $ASSEMBLIES_DIR"
log "Work directory: $WORKDIR"
log "Prepare stage: $STAGE_DIR"

content_files="$(dir_file_count "$CONTENT_DIR")"
content_bytes="$(dir_byte_count "$CONTENT_DIR")"
log "Copying Content ($content_files files, $content_bytes bytes)..."
cp -a "$CONTENT_DIR/." "$STAGE_DIR/game/Content/"

# Copy the top-level managed/runtime files. Content/, Mods/ and native PC
# libraries are deliberately not copied; Switch-specific binaries come from the
# overlay and patcher.
assembly_files=()
shopt -s nullglob
assembly_files+=("$ASSEMBLIES_DIR"/*.dll)
assembly_files+=("$ASSEMBLIES_DIR"/*.json)
assembly_files+=("$ASSEMBLIES_DIR"/*.exe)
assembly_files+=("$ASSEMBLIES_DIR"/*.config)
shopt -u nullglob
if (( ${#assembly_files[@]} == 0 )); then
    die "no top-level *.dll, *.json, *.exe or *.config files found in $ASSEMBLIES_DIR"
fi
cp -a "${assembly_files[@]}" "$STAGE_DIR/game/managed/"
dll_count="$(find "$STAGE_DIR/game/managed" -maxdepth 1 -type f -name '*.dll' | wc -l | tr -d ' ')"
log "Copied $dll_count managed .dll files and $(( ${#assembly_files[@]} - dll_count )) runtime/config files"

if [[ -n "$MODS_SOURCE" ]]; then
    if [[ -n "$(manifest_file_in "$MODS_SOURCE")" ]]; then
        # The user pointed --mods-dir directly at a single mod folder (for example
        # ".../NPCMapLocations"). Stage it under its own folder name so the baked catalog's
        # host DirectoryPath (<hostModsPath>/<folder>) matches the mirrored romfs Mods tree.
        single_mod_name="$(basename "$MODS_SOURCE")"
        log "Copying single mod folder from $MODS_SOURCE as mods/$single_mod_name..."
        mkdir -p "$STAGE_DIR/mods/$single_mod_name"
        cp -a "$MODS_SOURCE/." "$STAGE_DIR/mods/$single_mod_name/"
    else
        log "Copying mods from $MODS_SOURCE..."
        cp -a "$MODS_SOURCE/." "$STAGE_DIR/mods/"
    fi
else
    log "No mods directory supplied; staged mods/ is empty"
fi
mod_manifest_count="$(find "$STAGE_DIR/mods" -type f -iname manifest.json 2>/dev/null | wc -l | tr -d ' ')"
mods_fingerprint="none"
if [[ -n "$MODS_SOURCE" && -d "$MODS_SOURCE" ]]; then
    mods_fingerprint="$(tree_fingerprint "$MODS_SOURCE")"
fi
game_content_fingerprint="$(tree_fingerprint "$CONTENT_DIR")"
game_assemblies_fingerprint="$(tree_fingerprint "$ASSEMBLIES_DIR" top)"

if (( OVERLAY_PRESENT )); then
    log "Copying Switch assets overlay from $OVERLAY_DIR..."
    cp -a "$OVERLAY_DIR/." "$STAGE_DIR/overlay/"
else
    warn "No Switch assets overlay was staged"
fi
overlay_files="$(dir_file_count "$STAGE_DIR/overlay")"
overlay_fingerprint="none"
if (( OVERLAY_PRESENT )); then
    overlay_fingerprint="$(tree_fingerprint "$OVERLAY_DIR")"
fi

log "Writing $STAGE_DIR/prepare.json"
PREPARE_TMP="$STAGE_DIR/prepare.json.tmp-$$"
trap 'rm -f "$PREPARE_TMP"' EXIT
{
    printf '{\n'
    printf '  "schema": "stardewmapi-nx.prepare/1",\n'
    printf '  "generatedAt": "%s",\n' "$(utc_now)"
    printf '  "version": "%s",\n' "$(json_escape "$VERSION")"
    printf '  "repository": "%s",\n' "$(json_escape "$STARDEWMAPI_NX_REPO_ROOT")"
    printf '  "workdir": "%s",\n' "$(json_escape "$WORKDIR")"
    printf '  "stageDir": "%s",\n' "$(json_escape "$STAGE_DIR")"
    printf '  "game": {\n'
    printf '    "source": "%s",\n' "$(json_escape "$GAME_DIR")"
    printf '    "content": {\n'
    printf '      "source": "%s",\n' "$(json_escape "$CONTENT_DIR")"
    printf '      "path": "game/Content",\n'
    printf '      "files": %s,\n' "$content_files"
    printf '      "bytes": %s,\n' "$content_bytes"
    printf '      "fingerprint": "%s"\n' "$(json_escape "$game_content_fingerprint")"
    printf '    },\n'
    printf '    "assemblies": {\n'
    printf '      "source": "%s",\n' "$(json_escape "$ASSEMBLIES_DIR")"
    printf '      "path": "game/managed",\n'
    printf '      "dllCount": %s,\n' "$dll_count"
    printf '      "required": [\n'
    for i in "${!required_assemblies[@]}"; do
        _name="${required_assemblies[$i]}"
        _path="$STAGE_DIR/game/managed/$_name"
        _comma=","
        if (( i == ${#required_assemblies[@]} - 1 )); then _comma=""; fi
        printf '        {"name": "%s", "path": "game/managed/%s", "bytes": %s, "sha256": "%s"}%s\n' \
            "$(json_escape "$_name")" "$(json_escape "$_name")" "$(file_size "$_path")" "$(sha256 "$_path")" "$_comma"
    done
    printf '      ],\n'
    printf '      "fingerprint": "%s"\n' "$(json_escape "$game_assemblies_fingerprint")"
    printf '    }\n'
    printf '  },\n'
    printf '  "mods": {\n'
    if [[ -n "$MODS_SOURCE" ]]; then
        printf '    "included": true,\n'
        printf '    "source": "%s",\n' "$(json_escape "$MODS_SOURCE")"
    else
        printf '    "included": false,\n'
        printf '    "source": null,\n'
    fi
    printf '    "path": "mods",\n'
    printf '    "manifestCount": %s,\n' "$mod_manifest_count"
    printf '    "fingerprint": "%s"\n' "$(json_escape "$mods_fingerprint")"
    printf '  },\n'
    printf '  "overlay": {\n'
    if (( OVERLAY_PRESENT )); then
        printf '    "included": true,\n'
        printf '    "source": "%s",\n' "$(json_escape "$OVERLAY_DIR")"
    else
        printf '    "included": false,\n'
        printf '    "source": null,\n'
    fi
    printf '    "path": "overlay",\n'
    printf '    "files": %s,\n' "$overlay_files"
    printf '    "fingerprint": "%s"\n' "$(json_escape "$overlay_fingerprint")"
    printf '  }\n'
    printf '}\n'
} > "$PREPARE_TMP"
mv -f "$PREPARE_TMP" "$STAGE_DIR/prepare.json"

log "prepare stage complete: $STAGE_DIR"
log "manifest: $STAGE_DIR/prepare.json"
