#!/usr/bin/env bash
# stage_package.sh - assemble the SD-card layout from locally built artifacts.
#
# Final layout (under <out-dir>/sdcard by default):
#   switch/StardewMAPI-nx.nro                linked NRO from stage_link
#   switch/StardewMAPI-nx/Content/...        user-supplied Stardew Valley Content plus
#                                            overlay/content, patch/content-overlay and
#                                            optional --user-content overlays
#   switch/StardewMAPI-nx/mods-builtin.json  from overlay/sdcard/switch/StardewMAPI-nx/mods-builtin.json,
#                                            generated from <bake>/bake.json in baked-mod
#                                            mode, or a clearly marked empty placeholder
#   switch/StardewMAPI-nx/smapi-internal/... SMAPI internal files from <bake>/smapi-internal
#                                            when a bake stage is present
#   switch/StardewMAPI-nx/Mods/...           staged mods and optional --user-mods; in
#                                            baked-mod mode (bake.json present) mod folders
#                                            are staged as data only (compiled *.dll/*.pdb
#                                            live in the AOT RomFS)
#   switch/StardewMAPI-nx/version.json       generated package metadata and hashes
#   switch/... or other files                supplied by overlay/sdcard/ (switch/StardewMAPI-nx/overlay/, configs, ...)
#
# All runtime data lives under the one SD folder sdmc:/switch/StardewMAPI-nx/
# (the NRO/NSP file sits next to it as switch/StardewMAPI-nx.nro).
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
  --bake-dir PATH        Bake stage (default: <workdir>/build/bake). When
                         <bake-dir>/bake.json exists the package is in baked-mod
                         mode: mod folders are staged as data only (compiled
                         *.dll/*.pdb stay in the AOT RomFS) and
                         <bake-dir>/smapi-internal is staged to
                         switch/StardewMAPI-nx/smapi-internal
  --nro PATH             NRO to package (default: <link-dir>/StardewMAPI-nx.nro)
  --out-dir PATH         Output directory (default: $STARDEWMAPI_NX_OUT_DIR or
                         <workdir>/dist); SD staging is <out-dir>/sdcard
  --version VERSION      Package version (default: prepare manifest version / 1.00)
  --user-content PATH    Extra Content overlay directory (repeatable)
  --user-mods PATH       Directory of user mod folders copied to switch/StardewMAPI-nx/Mods/
                         as-is, including DLLs (repeatable; vanilla/unbaked mods)
  --mods-dir PATH        Directory of mod folders staged to switch/StardewMAPI-nx/Mods/ as mod
                         data only (manifest.json, assets, i18n, ...; compiled
                         *.dll/*.pdb excluded). Repeatable. In baked-mod mode
                         <prepare>/mods is used when no --mods-dir is given
  --lz4-xnb              Opt-in build-time XNB transcode: rewrite LZX/LZ4-compressed XNB files
                         in the staged Content as raw LZ4 streams (MonoGame flag 0x40) so the
                         console decodes them with Lz4DecoderStream (simple 64 KB window) instead
                         of the managed LzxDecoder (Huffman tables + per-asset decoder). Host
                         measurements: decode 1.73x faster, no per-asset LzxDecoder allocation.
                         Size: all XNBs +153 MB, save-load categories ~+100 MB, the 373 assets
                         loaded for a save +14 MB. Dry run: run `xnb-scan lz4 <content-dir>`.
  --lz4-xnb-categories LIST  Comma list of top-level Content folders to transcode with
                         --lz4-xnb (default: all). Example: Maps,Characters,Portraits,TileSheets,
                         LooseSprites,Data,Strings,Buildings,Animals,TerrainFeatures
  --xnb-cli PATH         StardewMAPI.Nx.Xnb.Cli.dll for --lz4-xnb (default:
                         src/StardewMAPI.Nx.Xnb/Cli/bin/Release/net11.0/StardewMAPI.Nx.Xnb.Cli.dll)
  --dotnet PATH          dotnet executable (default: $DOTNET or "dotnet")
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
BAKE_DIR=""
NRO_SRC=""
OUT_DIR=""
VERSION=""
LZ4_XNB=0
LZ4_XNB_CATEGORIES=""
XNB_CLI=""
DOTNET_BIN="${STARDEWMAPI_NX_DOTNET:-${DOTNET:-dotnet}}"
NO_BAKE=0
USER_CONTENT_DIRS=()
USER_MODS_DIRS=()
USER_MODS_DATA_DIRS=()

# copy_mod_data_dir <src> <dest>: copy mod folders/files without compiled
# assemblies or debug symbols (they live in the AOT RomFS). A single mod folder
# passed directly (manifest.json at src root) is nested under its basename so
# the result is Mods/<folder>/... matching BakedModCatalog DirectoryPath values.
copy_mod_data_dir() {
    local src="${1:?copy_mod_data_dir: source required}"
    local dest="${2:?copy_mod_data_dir: destination required}"
    local target="$dest"
    if [[ -n "$(manifest_file_in "$src")" ]]; then
        target="$dest/$(basename "$src")"
    fi
    local rel list
    mkdir -p "$target"
    list="$(mktemp "${TMPDIR:-/tmp}/stardewmapi-modlist.XXXXXX")" || die "copy_mod_data_dir: cannot create temp file list"
    # Materialize the file list first so a failed cd/find cannot silently produce an empty Mods/.
    if ! (cd "$src" && find . -type f ! -iname '*.dll' ! -iname '*.pdb' -print0) > "$list"; then
        rm -f "$list"
        die "copy_mod_data_dir: failed to enumerate mod files under $src"
    fi
    while IFS= read -r -d '' rel; do
        rel="${rel#./}"
        mkdir -p "$target/$(dirname "$rel")"
        cp -p "$src/$rel" "$target/$rel" || { rm -f "$list"; die "copy_mod_data_dir: failed to copy $src/$rel"; }
    done < "$list"
    rm -f "$list"
}

# copy_mod_full_dir <src> <dest>: copy all files (including DLLs); nests a single
# mod folder under its basename, otherwise merges the tree into dest.
copy_mod_full_dir() {
    local src="${1:?copy_mod_full_dir: source required}"
    local dest="${2:?copy_mod_full_dir: destination required}"
    local target="$dest"
    if [[ -n "$(manifest_file_in "$src")" ]]; then
        target="$dest/$(basename "$src")"
    fi
    mkdir -p "$target"
    cp -a "$src/." "$target/" || die "copy_mod_full_dir: failed to copy $src"
}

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
        --bake-dir)
            [[ $# -ge 2 ]] || die "--bake-dir requires a path"
            BAKE_DIR="$2"; shift 2 ;;
        --bake-dir=*)
            BAKE_DIR="${1#*=}"; shift ;;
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
        --mods-dir)
            [[ $# -ge 2 ]] || die "--mods-dir requires a path"
            USER_MODS_DATA_DIRS+=("$2"); shift 2 ;;
        --mods-dir=*)
            USER_MODS_DATA_DIRS+=("${1#*=}"); shift ;;
        --lz4-xnb)
            LZ4_XNB=1; shift ;;
        --lz4-xnb-categories)
            [[ $# -ge 2 ]] || die "--lz4-xnb-categories requires a comma-separated list"
            LZ4_XNB_CATEGORIES="$2"; shift 2 ;;
        --lz4-xnb-categories=*)
            LZ4_XNB_CATEGORIES="${1#*=}"; shift ;;
        --xnb-cli)
            [[ $# -ge 2 ]] || die "--xnb-cli requires a path"
            XNB_CLI="$2"; shift 2 ;;
        --xnb-cli=*)
            XNB_CLI="${1#*=}"; shift ;;
        --dotnet)
            [[ $# -ge 2 ]] || die "--dotnet requires a path"
            DOTNET_BIN="$2"; shift 2 ;;
        --dotnet=*)
            DOTNET_BIN="${1#*=}"; shift ;;
        --clean)
            shift ;;
        --no-bake)
            NO_BAKE=1; shift ;;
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
BAKE_DIR="${BAKE_DIR:-$(stage_dir_for "$WORKDIR" bake)}"
BAKE_DIR="$(abspath "$BAKE_DIR")"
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
resolved_user_mods_data=()
for _dir in "${USER_MODS_DATA_DIRS[@]}"; do
    _dir="$(abspath "$_dir")"
    require_dir "$_dir" "mods data directory not found"
    resolved_user_mods_data+=("$_dir")
done

BAKED=0
if (( ! NO_BAKE )) && [[ -f "$BAKE_DIR/bake.json" ]]; then
    BAKED=1
fi

if [[ -z "$VERSION" ]]; then
    VERSION="${STARDEWMAPI_NX_VERSION:-}"
fi
if [[ -z "$VERSION" ]]; then
    VERSION="$(sed -n 's/^  "version": "\(.*\)",$/\1/p' "$PREPARE_DIR/prepare.json" | head -n 1)"
fi
if [[ -z "$VERSION" ]]; then
    VERSION="1.00"
fi
SAFE_VERSION="$(safe_version "$VERSION")"

SD_FINAL="$OUT_DIR/sdcard"
SD_ROOT="$OUT_DIR/.sdcard-staging-$$"
SD_OLD="$OUT_DIR/.sdcard-old-$$"
MANIFEST_TMP="$OUT_DIR/package-manifest.json.tmp-$$"
SD_BACKUP_ACTIVE=0
PACKAGE_COMMITTED=0
log "Work directory: $WORKDIR"
log "Prepare stage: $PREPARE_DIR"
log "Link stage: $LINK_DIR"
log "Bake stage: $BAKE_DIR$( (( BAKED )) && printf ' (baked-mod mode)' || printf ' (no bake manifest)')"
log "NRO source: $NRO_SRC"
log "Output directory: $OUT_DIR"
log "SD staging root: $SD_FINAL"

# Build the SD staging tree in a temporary sibling, then swap it into place only after the
# whole package (including metadata) succeeded. The previous sdcard/ is restored on any failure
# before package-manifest.json is published; a failed build keeps the previous good output.
cleanup_package() {
    if (( ! PACKAGE_COMMITTED )) && (( SD_BACKUP_ACTIVE )) && [[ -e "$SD_OLD" ]]; then
        rm -rf "$SD_FINAL"
        if mv "$SD_OLD" "$SD_FINAL" 2>/dev/null; then
            SD_BACKUP_ACTIVE=0
        fi
    fi
    rm -rf "$SD_ROOT"
    rm -f "$MANIFEST_TMP"
    if (( PACKAGE_COMMITTED )) && (( SD_BACKUP_ACTIVE )); then
        rm -rf "$SD_OLD"
        SD_BACKUP_ACTIVE=0
    fi
}
trap cleanup_package EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
trap 'exit 129' HUP
mkdir -p "$OUT_DIR"
# Recover an orphaned previous sdcard from a hard-killed swap, then prune stale staging/backup
# trees whose owning PID is gone (hard kill leaves hundreds of MB behind otherwise).
if [[ ! -e "$SD_FINAL" ]]; then
    for _orphan_old in "$OUT_DIR"/.sdcard-old-*; do
        [[ -d "$_orphan_old" ]] || continue
        if mv "$_orphan_old" "$SD_FINAL" 2>/dev/null; then
            log "Recovered previous sdcard from an interrupted swap: $_orphan_old"
            break
        fi
    done
fi
for _stale in "$OUT_DIR"/.sdcard-staging-* "$OUT_DIR"/.sdcard-old-* "$OUT_DIR"/package-manifest.json.tmp-*; do
    [[ -e "$_stale" ]] || continue
    _stale_pid="${_stale##*-}"
    if [[ "$_stale_pid" =~ ^[0-9]+$ ]] && kill -0 "$_stale_pid" 2>/dev/null; then
        continue
    fi
    rm -rf "$_stale"
done
for _stale_manifest in "$OUT_DIR"/package-manifest.json.*.tmp; do
    [[ -e "$_stale_manifest" ]] || continue
    rm -f "$_stale_manifest"
done
rm -rf "$SD_ROOT"
mkdir -p "$SD_ROOT/switch" "$SD_ROOT/switch/StardewMAPI-nx/Content"

# 1. Files explicitly destined for the SD card (configs, icons, mods-builtin.json, etc.).
if [[ -d "$PREPARE_DIR/overlay/sdcard" ]]; then
    log "Merging overlay/sdcard/ into SD root..."
    cp -a "$PREPARE_DIR/overlay/sdcard/." "$SD_ROOT/"
fi

# 2. The linked NRO always wins over any overlay copy.
cp "$NRO_SRC" "$SD_ROOT/switch/StardewMAPI-nx.nro"

# 3. Content: game Content, then overlay Content patches, patcher overrides and user overlays.
rm -rf "$SD_ROOT/switch/StardewMAPI-nx/Content"
mkdir -p "$SD_ROOT/switch/StardewMAPI-nx/Content"
log "Copying prepared game Content..."
cp -a "$PREPARE_DIR/game/Content/." "$SD_ROOT/switch/StardewMAPI-nx/Content/"
if [[ -d "$PREPARE_DIR/overlay/content" ]]; then
    log "Merging overlay/content/ into switch/StardewMAPI-nx/Content..."
    cp -a "$PREPARE_DIR/overlay/content/." "$SD_ROOT/switch/StardewMAPI-nx/Content/"
fi
if [[ -d "$PATCH_DIR/content-overlay" ]]; then
    log "Merging patch/content-overlay/ into switch/StardewMAPI-nx/Content..."
    cp -a "$PATCH_DIR/content-overlay/." "$SD_ROOT/switch/StardewMAPI-nx/Content/"
fi
# Reusable repo content overlay (rebuilt Vulkan ShadowRemove effect; see
# scripts/build_effect_overlay.sh). Merged before --user-content so callers can override it.
EFFECT_OVERLAY_DIR="$STARDEWMAPI_NX_REPO_ROOT/native/monogame-compat/effects/overlay"
if [[ -d "$EFFECT_OVERLAY_DIR" ]]; then
    log "Merging repo effects overlay/ into switch/StardewMAPI-nx/Content..."
    cp -a "$EFFECT_OVERLAY_DIR/." "$SD_ROOT/switch/StardewMAPI-nx/Content/"
fi
for _dir in "${resolved_user_content[@]}"; do
    log "Overlaying user content from $_dir into switch/StardewMAPI-nx/Content..."
    cp -a "$_dir/." "$SD_ROOT/switch/StardewMAPI-nx/Content/"
done
# Keep ContentHashes.json MD5s in sync with overlaid files (later overlays win).
_h_overlays=()
for _dir in "$PREPARE_DIR/overlay/content" "$PATCH_DIR/content-overlay" "$EFFECT_OVERLAY_DIR" "${resolved_user_content[@]}"; do
    [[ -n "$_dir" && -d "$_dir" ]] && _h_overlays+=("$_dir")
done
if (( ${#_h_overlays[@]} > 0 )); then
    if ! command -v python3 >/dev/null 2>&1; then
        die "python3 is required to refresh ContentHashes.json for Content overlays; install Python 3 on PATH and re-run"
    fi
    python3 "$STARDEWMAPI_NX_REPO_ROOT/scripts/refresh_content_hashes.py" \
        "$SD_ROOT/switch/StardewMAPI-nx/Content" "${_h_overlays[@]}" \
        || die "refresh_content_hashes.py failed; ContentHashes.json would be stale"
fi

# 3b. Optional offline XNB LZX->LZ4 transcode of the staged Content (see --lz4-xnb in usage()).
#     Runs after every Content overlay so overlay XNBs are converted too; the XNB reader table and
#     payload are unchanged, only the container compression flag/stream (LZX -> raw LZ4 or plain).
if (( LZ4_XNB )); then
    xnb_cli="$XNB_CLI"
    if [[ -z "$xnb_cli" ]]; then
        xnb_cli="$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.Xnb/Cli/bin/Release/net11.0/StardewMAPI.Nx.Xnb.Cli.dll"
    fi
    [[ -f "$xnb_cli" ]] || die "--lz4-xnb: XNB CLI not found: $xnb_cli (build it with: dotnet build src/StardewMAPI.Nx.Xnb/Cli/StardewMAPI.Nx.Xnb.Cli.csproj -c Release, or pass --xnb-cli PATH)"
    lz4_xnb_args=("$xnb_cli" lz4 "$SD_ROOT/switch/StardewMAPI-nx/Content" --apply)
    if [[ -n "$LZ4_XNB_CATEGORIES" ]]; then
        lz4_xnb_args+=(--categories "$LZ4_XNB_CATEGORIES")
    fi
    log "Transcoding staged Content XNBs LZX -> LZ4${LZ4_XNB_CATEGORIES:+ (categories: $LZ4_XNB_CATEGORIES)}..."
    if ! DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "$DOTNET_BIN" "${lz4_xnb_args[@]}"; then
        die "--lz4-xnb: XNB transcode failed"
    fi
    # Transcoding rewrote XNB bytes in place: re-hash every manifest entry against the final Content.
    if ! command -v python3 >/dev/null 2>&1; then
        die "--lz4-xnb requires python3 to resync ContentHashes.json after transcoding"
    fi
    python3 "$STARDEWMAPI_NX_REPO_ROOT/scripts/refresh_content_hashes.py" \
        "$SD_ROOT/switch/StardewMAPI-nx/Content" --sync-all \
        || die "--lz4-xnb: ContentHashes.json resync failed"
fi

# 4. Mods and SMAPI internal files.
#    Baked-mod mode (bake.json present): mod folders are staged as data only
#    (compiled *.dll/*.pdb are AOT-compiled into the NRO RomFS and do not belong
#    on the SD card) and SMAPI's internal files go to switch/StardewMAPI-nx/smapi-internal
#    (host InternalFilesPath). Vanilla mode keeps the raw copy of prepared mods
#    and --user-mods.
if (( BAKED )); then
    if (( ${#resolved_user_mods_data[@]} > 0 )); then
        for _dir in "${resolved_user_mods_data[@]}"; do
            log "Staging mod data (no *.dll/*.pdb) from $_dir into switch/StardewMAPI-nx/Mods..."
            copy_mod_data_dir "$_dir" "$SD_ROOT/switch/StardewMAPI-nx/Mods"
        done
    elif [[ -d "$PREPARE_DIR/mods" && "$(dir_file_count "$PREPARE_DIR/mods")" != "0" ]]; then
        log "Staging prepared mod data (no *.dll/*.pdb) into switch/StardewMAPI-nx/Mods..."
        copy_mod_data_dir "$PREPARE_DIR/mods" "$SD_ROOT/switch/StardewMAPI-nx/Mods"
    fi
else
    if [[ -d "$PREPARE_DIR/mods" && "$(dir_file_count "$PREPARE_DIR/mods")" != "0" ]]; then
        log "Copying staged mods into switch/StardewMAPI-nx/Mods..."
        copy_mod_full_dir "$PREPARE_DIR/mods" "$SD_ROOT/switch/StardewMAPI-nx/Mods"
    fi
    # Forwarder-bearing patched mod copies (stage_patch.sh <patch>/patched-mods) replace the
    # original mod DLLs in unbaked packages so patched targets can resolve generated forwarders.
    if [[ -d "$PATCH_DIR/patched-mods" && -d "$SD_ROOT/switch/StardewMAPI-nx/Mods" ]]; then
        shopt -s nullglob
        _patched_overlay_count=0
        for _pm_dll in "$PATCH_DIR/patched-mods"/*.dll; do
            _pm_base="$(basename "$_pm_dll")"
            while IFS= read -r _pm_dest; do
                [[ -n "$_pm_dest" ]] || continue
                cp -f "$_pm_dll" "$_pm_dest" || die "failed to overlay patched mod copy $_pm_dll -> $_pm_dest"
                _patched_overlay_count=$((_patched_overlay_count + 1))
            done < <(find "$SD_ROOT/switch/StardewMAPI-nx/Mods" -type f -name "$_pm_base" 2>/dev/null)
        done
        shopt -u nullglob
        if (( _patched_overlay_count > 0 )); then
            log "Overlaid $_patched_overlay_count patched mod copy(ies) from $PATCH_DIR/patched-mods"
        fi
    fi
    for _dir in "${resolved_user_mods_data[@]}"; do
        log "Staging mod data (no *.dll/*.pdb) from $_dir into switch/StardewMAPI-nx/Mods..."
        copy_mod_data_dir "$_dir" "$SD_ROOT/switch/StardewMAPI-nx/Mods"
    done
fi
for _dir in "${resolved_user_mods[@]}"; do
    log "Merging user mods from $_dir into switch/StardewMAPI-nx/Mods..."
    copy_mod_full_dir "$_dir" "$SD_ROOT/switch/StardewMAPI-nx/Mods"
done

# 4b. SMAPI internal files (config.json, metadata.json, blacklist.json, i18n/*.json).
smapi_internal_present=0
smapi_internal_files=0
smapi_internal_bytes=0
if (( BAKED )) && [[ -d "$BAKE_DIR/smapi-internal" && "$(dir_file_count "$BAKE_DIR/smapi-internal")" != "0" ]]; then
    log "Copying SMAPI internal files from $BAKE_DIR/smapi-internal into switch/StardewMAPI-nx/smapi-internal..."
    mkdir -p "$SD_ROOT/switch/StardewMAPI-nx/smapi-internal"
    cp -a "$BAKE_DIR/smapi-internal/." "$SD_ROOT/switch/StardewMAPI-nx/smapi-internal/"
    smapi_internal_present=1
    smapi_internal_files="$(dir_file_count "$SD_ROOT/switch/StardewMAPI-nx/smapi-internal")"
    smapi_internal_bytes="$(dir_byte_count "$SD_ROOT/switch/StardewMAPI-nx/smapi-internal")"
elif (( BAKED )); then
    warn "Bake manifest present ($BAKE_DIR/bake.json) but $BAKE_DIR/smapi-internal is missing; switch/StardewMAPI-nx/smapi-internal will not be staged"
fi

# 5. Built-in mod manifest: prefer the overlay's curated manifest; in baked-mod
# mode derive it from bake.json; otherwise emit a clearly marked placeholder so
# users and the runtime agree on the file.
BUILTIN_MODS_PATH="$SD_ROOT/switch/StardewMAPI-nx/mods-builtin.json"
builtin_source="placeholder"
if [[ -f "$BUILTIN_MODS_PATH" ]]; then
    builtin_source="overlay"
elif (( BAKED )) && command -v python3 >/dev/null 2>&1; then
    log "Generating $BUILTIN_MODS_PATH from $BAKE_DIR/bake.json"
    python3 - "$BAKE_DIR/bake.json" "$BUILTIN_MODS_PATH" <<'PY'
import json
import sys

with open(sys.argv[1], encoding="utf-8") as handle:
    bake = json.load(handle)
mods = []
for index, mod in enumerate(bake.get("mods") or []):
    if not isinstance(mod, dict):
        continue
    entry = {
        "uniqueId": mod.get("uniqueId") or "",
        "name": mod.get("name") or "",
        "version": mod.get("version") or "",
        "entryDll": mod.get("entryDll"),
        "entryDllSha256": mod.get("entryDllSha256"),
        "orderIndex": index,
        "flags": [],
        "contentPack": bool(mod.get("isContentPack")),
        "contentPackFor": mod.get("contentPackFor"),
        "contentPacks": [],
    }
    if mod.get("hostDirectory"):
        entry["hostDirectory"] = mod.get("hostDirectory")
    mods.append(entry)
document = {
    "schemaVersion": 1,
    "status": "baked",
    "generatedBy": "scripts/stage_package.sh",
    "source": "bake.json",
    "notes": [
        "Baked mods are compiled into the NRO RomFS; their data files live under switch/StardewMAPI-nx/Mods/<folder>."
    ],
    "mods": mods,
}
with open(sys.argv[2], "w", encoding="utf-8") as out:
    json.dump(document, out, indent=2)
    out.write("\n")
PY
    builtin_source="bake.json"
else
    if (( BAKED )); then
        warn "python3 not found; cannot derive mods-builtin.json from $BAKE_DIR/bake.json; generating an empty placeholder manifest"
    else
        warn "No overlay/sdcard/switch/StardewMAPI-nx/mods-builtin.json was supplied; generating an empty placeholder manifest"
    fi
    {
        printf '{\n'
        printf '  "schemaVersion": 1,\n'
        printf '  "status": "placeholder",\n'
        printf '  "generatedBy": "scripts/stage_package.sh",\n'
        printf '  "notes": [\n'
        printf '    "TODO: replace with the real built-in mod list; supply overlay/sdcard/switch/StardewMAPI-nx/mods-builtin.json."\n'
        printf '  ],\n'
        printf '  "mods": []\n'
        printf '}\n'
    } > "$BUILTIN_MODS_PATH"
fi

content_files="$(dir_file_count "$SD_ROOT/switch/StardewMAPI-nx/Content")"
content_bytes="$(dir_byte_count "$SD_ROOT/switch/StardewMAPI-nx/Content")"
mod_folders=0
if [[ -d "$SD_ROOT/switch/StardewMAPI-nx/Mods" ]]; then
    mod_folders="$(find "$SD_ROOT/switch/StardewMAPI-nx/Mods" -mindepth 1 -maxdepth 1 -type d | wc -l | tr -d ' ')"
fi
nro_sha="$(sha256 "$SD_ROOT/switch/StardewMAPI-nx.nro")"
nro_bytes="$(file_size "$SD_ROOT/switch/StardewMAPI-nx.nro")"
builtin_sha="$(sha256 "$BUILTIN_MODS_PATH")"
builtin_bytes="$(file_size "$BUILTIN_MODS_PATH")"
prepare_sha="$(sha256 "$PREPARE_DIR/prepare.json")"
bake_sha=""
if (( BAKED )) && [[ -f "$BAKE_DIR/bake.json" ]]; then
    bake_sha="$(sha256 "$BAKE_DIR/bake.json")"
fi

log "Writing $SD_ROOT/switch/StardewMAPI-nx/version.json"
{
    printf '{\n'
    printf '  "schema": "stardewmapi-nx.sd-metadata/1",\n'
    printf '  "name": "StardewMAPI-nx",\n'
    printf '  "version": "%s",\n' "$(json_escape "$VERSION")"
    printf '  "generatedAt": "%s",\n' "$(utc_now)"
    printf '  "gameContentIncludedInRepository": false,\n'
    printf '  "modStaging": "%s",\n' "$( (( BAKED )) && printf 'baked-data-only' || printf 'vanilla-raw' )"
    printf '  "nro": {"path": "switch/StardewMAPI-nx.nro", "bytes": %s, "sha256": "%s"},\n' "$nro_bytes" "$nro_sha"
    printf '  "content": {"path": "switch/StardewMAPI-nx/Content", "files": %s, "bytes": %s},\n' "$content_files" "$content_bytes"
    printf '  "builtinMods": {"path": "switch/StardewMAPI-nx/mods-builtin.json", "bytes": %s, "sha256": "%s", "source": "%s"},\n' "$builtin_bytes" "$builtin_sha" "$builtin_source"
    printf '  "userMods": {"path": "switch/StardewMAPI-nx/Mods", "folders": %s},\n' "$mod_folders"
    if (( smapi_internal_present )); then
        printf '  "smapiInternal": {"path": "switch/StardewMAPI-nx/smapi-internal", "files": %s, "bytes": %s},\n' "$smapi_internal_files" "$smapi_internal_bytes"
    else
        printf '  "smapiInternal": null,\n'
    fi
    printf '  "prepareManifestSha256": "%s",\n' "$prepare_sha"
    if [[ -n "$bake_sha" ]]; then
        printf '  "bakeManifestSha256": "%s",\n' "$bake_sha"
    else
        printf '  "bakeManifestSha256": null,\n'
    fi
    printf '  "notes": [\n'
    printf '    "Game Content, mods and other user-supplied files were assembled locally; they are not part of the StardewMAPI-nx repository."'
    if (( BAKED )); then
        printf ',\n    "Baked-mod layout: compiled mod DLLs are AOT-compiled into the NRO RomFS; switch/StardewMAPI-nx/Mods/<folder> holds mod data files only and switch/StardewMAPI-nx/smapi-internal holds SMAPI internal files."'
    fi
    printf '\n  ]\n'
    printf '}\n'
} > "$SD_ROOT/switch/StardewMAPI-nx/version.json"

# Swap the fully assembled staging tree into the final sdcard/ only now. The previous good tree
# stays in SD_OLD until package-manifest.json is written and validated.
rm -rf "$SD_OLD"
if [[ -e "$SD_FINAL" ]]; then
    mv "$SD_FINAL" "$SD_OLD"
    SD_BACKUP_ACTIVE=1
fi
if ! mv "$SD_ROOT" "$SD_FINAL"; then
    if (( SD_BACKUP_ACTIVE )) && [[ ! -e "$SD_FINAL" && -e "$SD_OLD" ]]; then
        mv "$SD_OLD" "$SD_FINAL" || true
        SD_BACKUP_ACTIVE=0
    fi
    die "failed to publish the assembled sdcard tree to $SD_FINAL (previous package kept)"
fi

log "Writing $OUT_DIR/package-manifest.json"
{
    printf '{\n'
    printf '  "schema": "stardewmapi-nx.package/1",\n'
    printf '  "status": "complete",\n'
    printf '  "generatedAt": "%s",\n' "$(utc_now)"
    printf '  "version": "%s",\n' "$(json_escape "$VERSION")"
    printf '  "sdcardRoot": "%s",\n' "$(json_escape "$SD_FINAL")"
    printf '  "metadata": "switch/StardewMAPI-nx/version.json",\n'
    printf '  "modStaging": "%s",\n' "$( (( BAKED )) && printf 'baked-data-only' || printf 'vanilla-raw' )"
    printf '  "nro": {"path": "switch/StardewMAPI-nx.nro", "bytes": %s, "sha256": "%s"},\n' "$nro_bytes" "$nro_sha"
    printf '  "content": {"path": "switch/StardewMAPI-nx/Content", "files": %s, "bytes": %s},\n' "$content_files" "$content_bytes"
    printf '  "builtinMods": {"path": "switch/StardewMAPI-nx/mods-builtin.json", "bytes": %s, "sha256": "%s", "source": "%s"},\n' "$builtin_bytes" "$builtin_sha" "$builtin_source"
    printf '  "userMods": {"path": "switch/StardewMAPI-nx/Mods", "folders": %s},\n' "$mod_folders"
    if (( smapi_internal_present )); then
        printf '  "smapiInternal": {"path": "switch/StardewMAPI-nx/smapi-internal", "files": %s, "bytes": %s},\n' "$smapi_internal_files" "$smapi_internal_bytes"
    else
        printf '  "smapiInternal": null,\n'
    fi
    printf '  "prepareManifestSha256": "%s",\n' "$prepare_sha"
    if [[ -n "$bake_sha" ]]; then
        printf '  "bakeManifestSha256": "%s",\n' "$bake_sha"
    else
        printf '  "bakeManifestSha256": null,\n'
    fi
    printf '  "notes": [\n'
    printf '    "No game files or user content are copied into the repository by this script; copy sdcard/ contents to the SD card root."'
    if (( BAKED )); then
        printf ',\n    "Baked-mod layout: switch/StardewMAPI-nx/Mods/<folder> contains mod data files only; compiled mod DLLs are AOT-compiled into the NRO RomFS and SMAPI internal files are in switch/StardewMAPI-nx/smapi-internal."'
    fi
    printf '\n  ]\n'
    printf '}\n'
} > "$MANIFEST_TMP"
python3 -c 'import json,sys; json.load(open(sys.argv[1], encoding="utf-8"))' "$MANIFEST_TMP" >/dev/null \
    || die "package-manifest.json failed JSON validation ($MANIFEST_TMP)"
mv -f "$MANIFEST_TMP" "$OUT_DIR/package-manifest.json" || die "failed to publish package-manifest.json"
PACKAGE_COMMITTED=1
rm -rf "$SD_OLD"
SD_BACKUP_ACTIVE=0

log "packaged SD layout: $SD_FINAL"
log "  NRO: $SD_FINAL/switch/StardewMAPI-nx.nro ($nro_bytes bytes, sha256 $nro_sha)"
log "  Content: $content_files files, $content_bytes bytes"
log "  mods-builtin.json: $builtin_bytes bytes ($builtin_source)"
if (( smapi_internal_present )); then
    log "  smapi-internal: $smapi_internal_files files, $smapi_internal_bytes bytes"
else
    log "  smapi-internal: not staged"
fi
log "  mod folders: $mod_folders (staging: $( (( BAKED )) && printf 'baked data only (no *.dll/*.pdb)' || printf 'vanilla raw copies' ))"
log "manifest: $OUT_DIR/package-manifest.json"
