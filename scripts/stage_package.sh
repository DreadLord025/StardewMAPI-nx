#!/usr/bin/env bash
# stage_package.sh - assemble the SD-card layout from locally built artifacts.
#
# Final layout (under <out-dir>/sdcard by default):
#   switch/StardewMAPI-nx.nro      linked NRO from stage_link
#   stardew/Content/...            user-supplied Stardew Valley Content plus
#                                  overlay/content, patch/content-overlay and
#                                  optional --user-content overlays
#   stardew/ModsBuiltin.json       from overlay/sdcard/stardew/ModsBuiltin.json,
#                                  or a clearly marked empty placeholder
#   stardew/Mods/...               staged mods and optional --user-mods
#   metadata/StardewMAPI-nx.json   generated package metadata and hashes
#   switch/... or other files      supplied by overlay/sdcard/
#
# Game files and user content are copied only from user-supplied inputs into the
# external work directory. This script refuses an output directory inside the
# repository unless STARDEWMAPI_NX_ALLOW_OUT_IN_REPO=1 is set.

set -euo pipefail

STARDEWMAPI_NX_LOG_TAG="stage_package"
# shellcheck source=common.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

usage() {
    cat <<'EOF'
Usage: scripts/stage_package.sh --workdir PATH [options]

Options:
  --workdir PATH         Work/cache root (default: $STARDEWMAPI_NX_WORKDIR or
                         ~/.cache/stardewmapi-nx)
  --prepare-dir PATH     Prepare stage (default: <workdir>/build/prepare)
  --patch-dir PATH       Patch stage (default: <workdir>/build/patch)
  --link-dir PATH        Link stage (default: <workdir>/build/link)
  --nro PATH             NRO to package (default: <link-dir>/StardewMAPI-nx.nro)
  --out-dir PATH         Output directory (default: $STARDEWMAPI_NX_OUT_DIR or
                         <workdir>/dist); SD staging is <out-dir>/sdcard
  --version VERSION      Package version (default: prepare manifest version)
  --user-content PATH    Extra Content overlay directory (repeatable)
  --user-mods PATH       Directory of user mod folders copied to stardew/Mods/
                         (repeatable)
  --zip                  Also create <out-dir>/StardewMAPI-nx-<version>.zip
  --no-zip               Do not create an archive (default)
  --clean                Accepted for symmetry (the sdcard staging dir is always rebuilt)
  -h, --help             Show this help

Environment:
  STARDEWMAPI_NX_OUT_DIR                  Default output directory
  STARDEWMAPI_NX_ALLOW_OUT_IN_REPO=1      Permit output inside the repo (not recommended)

Exit status:
  0  packaged successfully
  1  invalid input or missing prerequisite
EOF
}

WORKDIR=""
PREPARE_DIR=""
PATCH_DIR=""
LINK_DIR=""
NRO_SRC=""
OUT_DIR=""
VERSION=""
DO_ZIP=0
USER_CONTENT_DIRS=()
USER_MODS_DIRS=()

while [[ $# -gt 0 ]]; do
    case "$1" in
        --workdir)
            [[ $# -ge 2 ]] || die "--workdir requires a path"
            WORKDIR="$2"; shift 2 ;;
        --workdir=*)
            WORKDIR="${1#*=}"; shift ;;
        --prepare-dir)
            [[ $# -ge 2 ]] || die "--prepare-dir requires a path"
            PREPARE_DIR="$2"; shift 2 ;;
        --prepare-dir=*)
            PREPARE_DIR="${1#*=}"; shift ;;
        --patch-dir)
            [[ $# -ge 2 ]] || die "--patch-dir requires a path"
            PATCH_DIR="$2"; shift 2 ;;
        --patch-dir=*)
            PATCH_DIR="${1#*=}"; shift ;;
        --link-dir)
            [[ $# -ge 2 ]] || die "--link-dir requires a path"
            LINK_DIR="$2"; shift 2 ;;
        --link-dir=*)
            LINK_DIR="${1#*=}"; shift ;;
        --nro)
            [[ $# -ge 2 ]] || die "--nro requires a path"
            NRO_SRC="$2"; shift 2 ;;
        --nro=*)
            NRO_SRC="${1#*=}"; shift ;;
        --out-dir)
            [[ $# -ge 2 ]] || die "--out-dir requires a path"
            OUT_DIR="$2"; shift 2 ;;
        --out-dir=*)
            OUT_DIR="${1#*=}"; shift ;;
        --version)
            [[ $# -ge 2 ]] || die "--version requires a value"
            VERSION="$2"; shift 2 ;;
        --version=*)
            VERSION="${1#*=}"; shift ;;
        --user-content)
            [[ $# -ge 2 ]] || die "--user-content requires a path"
            USER_CONTENT_DIRS+=("$2"); shift 2 ;;
        --user-content=*)
            USER_CONTENT_DIRS+=("${1#*=}"); shift ;;
        --user-mods)
            [[ $# -ge 2 ]] || die "--user-mods requires a path"
            USER_MODS_DIRS+=("$2"); shift 2 ;;
        --user-mods=*)
            USER_MODS_DIRS+=("${1#*=}"); shift ;;
        --zip)
            DO_ZIP=1; shift ;;
        --no-zip)
            DO_ZIP=0; shift ;;
        --clean)
            shift ;;
        -h|--help)
            usage; exit 0 ;;
        *)
            usage >&2
            die "unknown argument: $1" ;;
    esac
done

WORKDIR="$(resolve_workdir "$WORKDIR")"
ensure_outside_repo "$WORKDIR" "work directory" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO
PREPARE_DIR="${PREPARE_DIR:-$(stage_dir_for "$WORKDIR" prepare)}"
PREPARE_DIR="$(abspath "$PREPARE_DIR")"
PATCH_DIR="${PATCH_DIR:-$(stage_dir_for "$WORKDIR" patch)}"
PATCH_DIR="$(abspath "$PATCH_DIR")"
LINK_DIR="${LINK_DIR:-$(stage_dir_for "$WORKDIR" link)}"
LINK_DIR="$(abspath "$LINK_DIR")"
OUT_DIR="${OUT_DIR:-${STARDEWMAPI_NX_OUT_DIR:-$WORKDIR/dist}}"
OUT_DIR="$(abspath "$OUT_DIR")"
ensure_outside_repo "$OUT_DIR" "package output directory" STARDEWMAPI_NX_ALLOW_OUT_IN_REPO

if [[ -z "$NRO_SRC" ]]; then
    NRO_SRC="$LINK_DIR/StardewMAPI-nx.nro"
fi
NRO_SRC="$(abspath "$NRO_SRC")"

require_dir "$PREPARE_DIR" "prepare stage not found; run scripts/stage_prepare.sh first"
require_dir "$PREPARE_DIR/game/Content" "prepared Content directory not found; run scripts/stage_prepare.sh first"
require_file "$PREPARE_DIR/prepare.json" "prepare manifest missing; run scripts/stage_prepare.sh first"
require_file "$NRO_SRC" "linked NRO not found: $NRO_SRC (run scripts/stage_link.sh first, or pass --nro PATH)"
if [[ ! -s "$NRO_SRC" ]]; then
    die "NRO is empty: $NRO_SRC"
fi

# Standard NRO layout (switch-tools elf2nro): 0x10-byte NroStart followed by
# NroHeader.Magic == "NRO0". Offset 0 is tolerated with a warning for
# compatibility with the early in-repo packaging prototype.
nro_magic_offset="$(detect_nro_magic_offset "$NRO_SRC" || true)"
if [[ -z "$nro_magic_offset" ]]; then
    die "input does not look like a Switch NRO (expected NRO0 at offset 0x10): $NRO_SRC"
fi
if [[ "$nro_magic_offset" == "0" ]]; then
    warn "input has NRO0 at offset 0 instead of the standard elf2nro offset 0x10; accepting for compatibility."
fi

resolved_user_content=()
for _dir in "${USER_CONTENT_DIRS[@]}"; do
    _dir="$(abspath "$_dir")"
    require_dir "$_dir" "user content directory not found"
    resolved_user_content+=("$_dir")
done
resolved_user_mods=()
for _dir in "${USER_MODS_DIRS[@]}"; do
    _dir="$(abspath "$_dir")"
    require_dir "$_dir" "user mods directory not found"
    resolved_user_mods+=("$_dir")
done

if [[ -z "$VERSION" ]]; then
    VERSION="${STARDEWMAPI_NX_VERSION:-}"
fi
if [[ -z "$VERSION" ]]; then
    VERSION="$(sed -n 's/^  "version": "\(.*\)",$/\1/p' "$PREPARE_DIR/prepare.json" | head -n 1)"
fi
if [[ -z "$VERSION" ]] && command -v git >/dev/null 2>&1; then
    VERSION="$(git -C "$STARDEWMAPI_NX_REPO_ROOT" describe --tags --always --dirty 2>/dev/null || true)"
fi
if [[ -z "$VERSION" ]]; then
    VERSION="0.0.0-dev"
fi
SAFE_VERSION="$(printf '%s' "$VERSION" | sed 's/[^A-Za-z0-9._-]/_/g')"

SD_ROOT="$OUT_DIR/sdcard"
log "Work directory: $WORKDIR"
log "Prepare stage: $PREPARE_DIR"
log "Link stage: $LINK_DIR"
log "NRO source: $NRO_SRC"
log "Output directory: $OUT_DIR"
log "SD staging root: $SD_ROOT"

# Rebuild the SD staging tree cleanly so removed files do not linger.
rm -rf "$SD_ROOT"
mkdir -p "$SD_ROOT/switch" "$SD_ROOT/stardew/Content" "$SD_ROOT/metadata"

# 1. Files explicitly destined for the SD card (configs, icons, ModsBuiltin.json, etc.).
if [[ -d "$PREPARE_DIR/overlay/sdcard" ]]; then
    log "Merging overlay/sdcard/ into SD root..."
    cp -a "$PREPARE_DIR/overlay/sdcard/." "$SD_ROOT/"
fi

# 2. The linked NRO always wins over any overlay copy.
cp "$NRO_SRC" "$SD_ROOT/switch/StardewMAPI-nx.nro"

# 3. Content: game Content, then overlay Content patches, patcher overrides and user overlays.
rm -rf "$SD_ROOT/stardew/Content"
mkdir -p "$SD_ROOT/stardew/Content"
log "Copying prepared game Content..."
cp -a "$PREPARE_DIR/game/Content/." "$SD_ROOT/stardew/Content/"
if [[ -d "$PREPARE_DIR/overlay/content" ]]; then
    log "Merging overlay/content/ into stardew/Content..."
    cp -a "$PREPARE_DIR/overlay/content/." "$SD_ROOT/stardew/Content/"
fi
if [[ -d "$PATCH_DIR/content-overlay" ]]; then
    log "Merging patch/content-overlay/ into stardew/Content..."
    cp -a "$PATCH_DIR/content-overlay/." "$SD_ROOT/stardew/Content/"
fi
for _dir in "${resolved_user_content[@]}"; do
    log "Overlaying user content from $_dir into stardew/Content..."
    cp -a "$_dir/." "$SD_ROOT/stardew/Content/"
done

# 4. Mods: staged mods from prepare, then any extra --user-mods directories.
if [[ -d "$PREPARE_DIR/mods" && "$(dir_file_count "$PREPARE_DIR/mods")" != "0" ]]; then
    log "Copying staged mods into stardew/Mods..."
    mkdir -p "$SD_ROOT/stardew/Mods"
    cp -a "$PREPARE_DIR/mods/." "$SD_ROOT/stardew/Mods/"
fi
for _dir in "${resolved_user_mods[@]}"; do
    log "Merging user mods from $_dir into stardew/Mods..."
    mkdir -p "$SD_ROOT/stardew/Mods"
    cp -a "$_dir/." "$SD_ROOT/stardew/Mods/"
done

# 5. Built-in mod manifest: prefer the overlay's curated manifest; otherwise emit
# a clearly marked placeholder so users and the runtime agree on the file.
BUILTIN_MODS_PATH="$SD_ROOT/stardew/ModsBuiltin.json"
if [[ ! -f "$BUILTIN_MODS_PATH" ]]; then
    warn "No overlay/sdcard/stardew/ModsBuiltin.json was supplied; generating an empty placeholder manifest"
    {
        printf '{\n'
        printf '  "schemaVersion": 1,\n'
        printf '  "status": "placeholder",\n'
        printf '  "generatedBy": "scripts/stage_package.sh",\n'
        printf '  "notes": [\n'
        printf '    "TODO: replace with the real built-in mod list; supply overlay/sdcard/stardew/ModsBuiltin.json."\n'
        printf '  ],\n'
        printf '  "mods": []\n'
        printf '}\n'
    } > "$BUILTIN_MODS_PATH"
fi

content_files="$(dir_file_count "$SD_ROOT/stardew/Content")"
content_bytes="$(dir_byte_count "$SD_ROOT/stardew/Content")"
mod_folders=0
if [[ -d "$SD_ROOT/stardew/Mods" ]]; then
    mod_folders="$(find "$SD_ROOT/stardew/Mods" -mindepth 1 -maxdepth 1 -type d | wc -l | tr -d ' ')"
fi
nro_sha="$(sha256 "$SD_ROOT/switch/StardewMAPI-nx.nro")"
nro_bytes="$(file_size "$SD_ROOT/switch/StardewMAPI-nx.nro")"
builtin_sha="$(sha256 "$BUILTIN_MODS_PATH")"
builtin_bytes="$(file_size "$BUILTIN_MODS_PATH")"
prepare_sha="$(sha256 "$PREPARE_DIR/prepare.json")"

log "Writing $SD_ROOT/metadata/StardewMAPI-nx.json"
{
    printf '{\n'
    printf '  "schema": "stardewmapi-nx.sd-metadata/1",\n'
    printf '  "name": "StardewMAPI-nx",\n'
    printf '  "version": "%s",\n' "$(json_escape "$VERSION")"
    printf '  "generatedAt": "%s",\n' "$(utc_now)"
    printf '  "gameContentIncludedInRepository": false,\n'
    printf '  "nro": {"path": "switch/StardewMAPI-nx.nro", "bytes": %s, "sha256": "%s"},\n' "$nro_bytes" "$nro_sha"
    printf '  "content": {"path": "stardew/Content", "files": %s, "bytes": %s},\n' "$content_files" "$content_bytes"
    printf '  "builtinMods": {"path": "stardew/ModsBuiltin.json", "bytes": %s, "sha256": "%s"},\n' "$builtin_bytes" "$builtin_sha"
    printf '  "userMods": {"path": "stardew/Mods", "folders": %s},\n' "$mod_folders"
    printf '  "prepareManifestSha256": "%s",\n' "$prepare_sha"
    printf '  "notes": [\n'
    printf '    "Game Content, mods and other user-supplied files were assembled locally; they are not part of the StardewMAPI-nx repository."\n'
    printf '  ]\n'
    printf '}\n'
} > "$SD_ROOT/metadata/StardewMAPI-nx.json"

ZIP_PATH=""
if (( DO_ZIP )); then
    if ! command -v zip >/dev/null 2>&1; then
        die "--zip was requested but the 'zip' command is not installed; install zip or omit --zip"
    fi
    ZIP_PATH="$OUT_DIR/StardewMAPI-nx-${SAFE_VERSION}.zip"
    log "Creating archive $ZIP_PATH..."
    rm -f "$ZIP_PATH"
    set +e
    ( cd "$SD_ROOT" && zip -q -r -9 "$ZIP_PATH" . )
    zip_status=$?
    set -e
    if (( zip_status != 0 )); then
        error "zip failed with exit code $zip_status"
        exit "$zip_status"
    fi
fi

log "Writing $OUT_DIR/package-manifest.json"
{
    printf '{\n'
    printf '  "schema": "stardewmapi-nx.package/1",\n'
    printf '  "status": "complete",\n'
    printf '  "generatedAt": "%s",\n' "$(utc_now)"
    printf '  "version": "%s",\n' "$(json_escape "$VERSION")"
    printf '  "sdcardRoot": "%s",\n' "$(json_escape "$SD_ROOT")"
    printf '  "metadata": "metadata/StardewMAPI-nx.json",\n'
    printf '  "nro": {"path": "switch/StardewMAPI-nx.nro", "bytes": %s, "sha256": "%s"},\n' "$nro_bytes" "$nro_sha"
    printf '  "content": {"path": "stardew/Content", "files": %s, "bytes": %s},\n' "$content_files" "$content_bytes"
    printf '  "builtinMods": {"path": "stardew/ModsBuiltin.json", "bytes": %s, "sha256": "%s"},\n' "$builtin_bytes" "$builtin_sha"
    printf '  "userMods": {"path": "stardew/Mods", "folders": %s},\n' "$mod_folders"
    printf '  "prepareManifestSha256": "%s",\n' "$prepare_sha"
    if [[ -n "$ZIP_PATH" ]]; then
        printf '  "zip": {"path": "%s", "bytes": %s, "sha256": "%s"},\n' "$(json_escape "$(basename "$ZIP_PATH")")" "$(file_size "$ZIP_PATH")" "$(sha256 "$ZIP_PATH")"
    else
        printf '  "zip": null,\n'
    fi
    printf '  "notes": [\n'
    printf '    "No game files or user content are copied into the repository by this script; copy sdcard/ contents to the SD card root."\n'
    printf '  ]\n'
    printf '}\n'
} > "$OUT_DIR/package-manifest.json"

log "packaged SD layout: $SD_ROOT"
log "  NRO: $SD_ROOT/switch/StardewMAPI-nx.nro ($nro_bytes bytes, sha256 $nro_sha)"
log "  Content: $content_files files, $content_bytes bytes"
log "  ModsBuiltin.json: $builtin_bytes bytes$( [[ -f "$PREPARE_DIR/overlay/sdcard/stardew/ModsBuiltin.json" ]] && printf ' (overlay)' || printf ' (placeholder)' )"
log "  user mod folders: $mod_folders"
log "manifest: $OUT_DIR/package-manifest.json"
if [[ -n "$ZIP_PATH" ]]; then
    log "zip: $ZIP_PATH ($(file_size "$ZIP_PATH") bytes, sha256 $(sha256 "$ZIP_PATH"))"
fi
