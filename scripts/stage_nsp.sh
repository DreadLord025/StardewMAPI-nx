#!/usr/bin/env bash
# stage_nsp.sh - package the linked runtime, AOT RomFS and game Content into a
# single installable homebrew NSP.
#
# STATUS: implemented (unsigned homebrew NSP: PFS0 with Program / Control /
# Meta NCAs, no ticket, no cert; needs ES/FS/loader signature patches such as
# the sys-patch module shipped in UltraNX). Builds inside the toolchain image
# (devkitPro switch-tools elf2nso/npdmtool/nacptool/hactool + hacbrewpack).
# See docs/research/nsp-packaging.md and docs/research/nsp-implementation.md.
#
# Pipeline (all intermediate files live under <workdir>/build/nsp, outside the
# repository; game Content and keys are read-only inputs and never copied into
# the repo):
#   1. preflight: ELF/romfs/NACP/Content/icon/keys (names only), free space
#   2. elf2nso link/StardewMAPI-nx.elf -> exefs/main (NSO0)
#   3. npdmtool scripts/nsp/npdm.json (title id substituted) -> exefs/main.npdm
#   4. control.nacp (nacptool, or the link NACP) + icon_AmericanEnglish.dat
#   5. RomFS = link/romfs + Content (prepare/game/Content -> overlay/content ->
#      patch/content-overlay -> --user-content) + optional smapi-internal/ and
#      mod data under Mods/ (non-DLL files) from the bake/prepare stages
#   6. hacbrewpack -k <keys> --nologo --keygeneration N --titleid <id>
#   7. validate PFS0 structure (python3) and, when hactool is available,
#      extract + verify every NCA (IVFC hashes, NPDM signature, title id)
#   8. publish <out-dir>/StardewMAPI-nx-<version>.nsp + nsp-manifest.json
#
# Run inside the pinned toolchain image:
#   docker run --rm --platform linux/amd64 \
#     -v "$REPO:/repo:ro" -v "$WORKDIR:/workdir" -v "$KEYS_DIR:/keys:ro" \
#     -e STARDEWMAPI_NX_WORKDIR=/workdir \
#     stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 \
#     /bin/bash /repo/scripts/stage_nsp.sh --workdir /workdir --keys /keys/prod.keys
#
# hacbrewpack is installed at /opt/devkitpro/tools/bin/hacbrewpack by
# scripts/docker/Containerfile.toolchain, or built into
# <workdir>/toolchain/hacbrewpack by scripts/build_hacbrewpack.sh.

set -euo pipefail

STARDEWMAPI_NX_LOG_TAG="stage_nsp"
# shellcheck source=common.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

usage() {
    cat <<'EOF'
Usage: scripts/stage_nsp.sh --workdir PATH [options]

Builds a single installable homebrew NSP (Program + Control + Meta NCAs,
unsigned/no ticket/no cert) from the link stage outputs plus game Content.

Options:
  --workdir PATH           Work/cache root (default: $STARDEWMAPI_NX_WORKDIR or
                           ~/.cache/stardewmapi-nx)
  --link-dir PATH          Link stage (default: <workdir>/build/link):
                           StardewMAPI-nx.elf, romfs/, build/StardewMAPI-nx.nacp,
                           link-manifest.json
  --prepare-dir PATH       Prepare stage (default: <workdir>/build/prepare):
                           game/Content, overlay/content, mods/, prepare.json
  --patch-dir PATH         Patch stage (default: <workdir>/build/patch):
                           content-overlay/
  --bake-dir PATH          Bake stage (default: <workdir>/build/bake):
                           smapi-internal/, bake.json (optional)
  --content-dir PATH       Content/ directory to embed (default:
                           <prepare-dir>/game/Content; required unless
                           --no-content)
  --no-content             Do not embed Content (structure/debug NSP)
  --user-content PATH      Extra Content overlay merged after the patch stage
                           (repeatable)
  --lz4-xnb                Opt-in build-time XNB transcode: rewrite LZX/LZ4-compressed XNB
                           files in the embedded Content as raw LZ4 streams (MonoGame flag 0x40;
                           decoded by Lz4DecoderStream instead of the managed LzxDecoder).
                           Same tool as stage_package.sh --lz4-xnb; see that script's help for
                           size numbers (all XNBs +153 MB, the 373 save-load assets +14 MB).
  --lz4-xnb-categories LIST  Comma list of top-level Content folders to transcode with
                           --lz4-xnb (default: all)
  --xnb-cli PATH           StardewMAPI.Nx.Xnb.Cli.dll for --lz4-xnb (default: built from
                           src/StardewMAPI.Nx.Xnb/Cli/bin/Release/net11.0)
  --dotnet PATH            dotnet executable (default: $DOTNET or "dotnet")
  --smapi-internal-dir PATH  SMAPI internal files embedded at romfs:/smapi-internal
                           (default: <bake-dir>/smapi-internal when present)
  --mods-dir PATH          Mod folders whose non-DLL data files are embedded at
                           romfs:/Mods/<folder> (default: <prepare-dir>/mods
                           when present)
  --no-mod-data            Do not embed smapi-internal/ or Mods/ data
  --keys PATH              prod.keys (or $STARDEWMAPI_NX_PROD_KEYS /
                           $STARDEWMAPI_NX_KEYS / ~/.switch/prod.keys). Read-only;
                           never copied into the repo/workdir; only key NAMES are
                           checked and logged
  --title-id HEX           16 hex digit title id (default: 0100535444570000,
                           valid range 0100000000000000-01ffffffffffffff)
  --title NAME             NACP title name (default: link-manifest title or
                           StardewMAPI-nx)
  --author AUTHOR          NACP author (default: DreadLord025)
  --version VERSION        Package version (default: $STARDEWMAPI_NX_VERSION,
                           prepare.json, link-manifest, 1.00)
  --icon PATH              256x256 JPEG without EXIF (default:
                           <repo>/scripts/nsp/icon-256.jpg)
  --key-generation N       1..32 (default 1 -> key_area_key_application_00)
  --hacbrewpack PATH       hacbrewpack binary (default: $STARDEWMAPI_NX_HACBREWPACK,
                           PATH, <workdir>/toolchain/hacbrewpack,
                           /opt/devkitpro/tools/bin/hacbrewpack)
  --hactool PATH           hactool binary for NCA verification (default:
                           $STARDEWMAPI_NX_HACTOOL, PATH; validation is skipped
                           with a warning when absent)
  --out-dir PATH           Output directory (default: $STARDEWMAPI_NX_OUT_DIR or
                           <workdir>/dist); receives
                           StardewMAPI-nx-<version>.nsp and nsp-manifest.json
  --keep-work, --keep-intermediate
                           Keep the staged exefs/control/romfs/nca/temp trees
                           under <workdir>/build/nsp
  --dry-run                Preflight and print the planned commands only
  --clean                  Accepted for symmetry (the NSP stage is always rebuilt)
  -h, --help               Show this help

Environment:
  STARDEWMAPI_NX_WORKDIR, STARDEWMAPI_NX_OUT_DIR,
  STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO=1, STARDEWMAPI_NX_ALLOW_OUT_IN_REPO=1,
  STARDEWMAPI_NX_PROD_KEYS, STARDEWMAPI_NX_KEYS, STARDEWMAPI_NX_VERSION,
  STARDEWMAPI_NX_HACBREWPACK, STARDEWMAPI_NX_HACTOOL

Outputs:
  <out-dir>/StardewMAPI-nx-<version>.nsp   published NSP (the raw
                                           <title-id>.nsp is produced by
                                           hacbrewpack under <workdir>/build/nsp)
  <out-dir>/nsp-manifest.json              same as <workdir>/build/nsp/nsp-manifest.json
  <workdir>/build/nsp/                     npdm.json, hacbrewpack.log,
                                           validation/, nsp-manifest.json and
                                           (with --keep-work) the staged trees

Exit status:
  0  success (or --dry-run)
  1  invalid input, missing/invalid prod.keys, or a tool/validation failure
  3  required toolchain tool (devkitPro elf2nso/npdmtool, python3, hacbrewpack)
     is not available
EOF
}

WORKDIR=""
LINK_DIR=""
PREPARE_DIR=""
PATCH_DIR=""
BAKE_DIR=""
CONTENT_DIR=""
CONTENT_SET=0
NO_CONTENT=0
LZ4_XNB=0
LZ4_XNB_CATEGORIES=""
XNB_CLI=""
DOTNET_BIN="${STARDEWMAPI_NX_DOTNET:-${DOTNET:-dotnet}}"
USER_CONTENT_DIRS=()
SMAPI_INTERNAL_DIR=""
SMAPI_INTERNAL_SET=0
MODS_DIR=""
MODS_SET=0
MOD_DATA=1
KEYS=""
TITLE_ID="0100535444570000"
TITLE=""
AUTHOR="DreadLord025"
VERSION=""
ICON=""
ICON_SET=0
KEYGEN="1"
OUT_DIR=""
HACBREWPACK_ARG=""
HACTOOL_ARG=""
KEEP_WORK=0
DRY_RUN=0

while [[ $# -gt 0 ]]; do
    case "$1" in
        --workdir)
            [[ $# -ge 2 ]] || die "--workdir requires a path"
            WORKDIR="$2"; shift 2 ;;
        --workdir=*)
            WORKDIR="${1#*=}"; shift ;;
        --link-dir)
            [[ $# -ge 2 ]] || die "--link-dir requires a path"
            LINK_DIR="$2"; shift 2 ;;
        --link-dir=*)
            LINK_DIR="${1#*=}"; shift ;;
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
        --bake-dir)
            [[ $# -ge 2 ]] || die "--bake-dir requires a path"
            BAKE_DIR="$2"; shift 2 ;;
        --bake-dir=*)
            BAKE_DIR="${1#*=}"; shift ;;
        --content-dir)
            [[ $# -ge 2 ]] || die "--content-dir requires a path"
            CONTENT_DIR="$2"; CONTENT_SET=1; shift 2 ;;
        --content-dir=*)
            CONTENT_DIR="${1#*=}"; CONTENT_SET=1; shift ;;
        --no-content)
            NO_CONTENT=1; shift ;;
        --user-content)
            [[ $# -ge 2 ]] || die "--user-content requires a path"
            USER_CONTENT_DIRS+=("$2"); shift 2 ;;
        --user-content=*)
            USER_CONTENT_DIRS+=("${1#*=}"); shift ;;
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
        --smapi-internal-dir)
            [[ $# -ge 2 ]] || die "--smapi-internal-dir requires a path"
            SMAPI_INTERNAL_DIR="$2"; SMAPI_INTERNAL_SET=1; shift 2 ;;
        --smapi-internal-dir=*)
            SMAPI_INTERNAL_DIR="${1#*=}"; SMAPI_INTERNAL_SET=1; shift ;;
        --mods-dir)
            [[ $# -ge 2 ]] || die "--mods-dir requires a path"
            MODS_DIR="$2"; MODS_SET=1; shift 2 ;;
        --mods-dir=*)
            MODS_DIR="${1#*=}"; MODS_SET=1; shift ;;
        --no-mod-data)
            MOD_DATA=0; shift ;;
        --keys)
            [[ $# -ge 2 ]] || die "--keys requires a path"
            KEYS="$2"; shift 2 ;;
        --keys=*)
            KEYS="${1#*=}"; shift ;;
        --title-id)
            [[ $# -ge 2 ]] || die "--title-id requires a value"
            TITLE_ID="$2"; shift 2 ;;
        --title-id=*)
            TITLE_ID="${1#*=}"; shift ;;
        --title)
            [[ $# -ge 2 ]] || die "--title requires a value"
            TITLE="$2"; shift 2 ;;
        --title=*)
            TITLE="${1#*=}"; shift ;;
        --author)
            [[ $# -ge 2 ]] || die "--author requires a value"
            AUTHOR="$2"; shift 2 ;;
        --author=*)
            AUTHOR="${1#*=}"; shift ;;
        --version)
            [[ $# -ge 2 ]] || die "--version requires a value"
            VERSION="$2"; shift 2 ;;
        --version=*)
            VERSION="${1#*=}"; shift ;;
        --icon)
            [[ $# -ge 2 ]] || die "--icon requires a path"
            ICON="$2"; ICON_SET=1; shift 2 ;;
        --icon=*)
            ICON="${1#*=}"; ICON_SET=1; shift ;;
        --key-generation)
            [[ $# -ge 2 ]] || die "--key-generation requires a value"
            KEYGEN="$2"; shift 2 ;;
        --key-generation=*)
            KEYGEN="${1#*=}"; shift ;;
        --hacbrewpack)
            [[ $# -ge 2 ]] || die "--hacbrewpack requires a path"
            HACBREWPACK_ARG="$2"; shift 2 ;;
        --hacbrewpack=*)
            HACBREWPACK_ARG="${1#*=}"; shift ;;
        --hactool)
            [[ $# -ge 2 ]] || die "--hactool requires a path"
            HACTOOL_ARG="$2"; shift 2 ;;
        --hactool=*)
            HACTOOL_ARG="${1#*=}"; shift ;;
        --out-dir)
            [[ $# -ge 2 ]] || die "--out-dir requires a path"
            OUT_DIR="$2"; shift 2 ;;
        --out-dir=*)
            OUT_DIR="${1#*=}"; shift ;;
        --keep-work|--keep-intermediate)
            KEEP_WORK=1; shift ;;
        --dry-run)
            DRY_RUN=1; shift ;;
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
LINK_DIR="${LINK_DIR:-$(stage_dir_for "$WORKDIR" link)}"
LINK_DIR="$(abspath "$LINK_DIR")"
PREPARE_DIR="${PREPARE_DIR:-$(stage_dir_for "$WORKDIR" prepare)}"
PREPARE_DIR="$(abspath "$PREPARE_DIR")"
PATCH_DIR="${PATCH_DIR:-$(stage_dir_for "$WORKDIR" patch)}"
PATCH_DIR="$(abspath "$PATCH_DIR")"
BAKE_DIR="${BAKE_DIR:-$(stage_dir_for "$WORKDIR" bake)}"
BAKE_DIR="$(abspath "$BAKE_DIR")"
OUT_DIR="${OUT_DIR:-${STARDEWMAPI_NX_OUT_DIR:-$WORKDIR/dist}}"
OUT_DIR="$(abspath "$OUT_DIR")"
ensure_outside_repo "$OUT_DIR" "NSP output directory" STARDEWMAPI_NX_ALLOW_OUT_IN_REPO
NSP_ROOT="$(stage_dir_for "$WORKDIR" nsp)"
NSP_ROOT="$(abspath "$NSP_ROOT")"
ensure_outside_repo "$NSP_ROOT" "NSP stage directory" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO

source_devkit_env

# ---------------------------------------------------------------------------
# Small helpers
# ---------------------------------------------------------------------------

# Free space in KiB on the filesystem that holds (or will hold) <path>.
free_kb_for() {
    local p="$1"
    while [[ ! -e "$p" ]]; do
        local parent
        parent="$(dirname "$p")"
        [[ "$parent" == "$p" ]] && break
        p="$parent"
    done
    df -Pk "$p" 2>/dev/null | awk 'NR==2 {print $4}' || true
}

# check_magic <file> <offset> <expected-ascii-or-empty>:
check_magic() {
    python3 - "$1" "$2" "$3" <<'PY'
import sys
path, off, exp = sys.argv[1], int(sys.argv[2], 0), sys.argv[3].encode()
with open(path, "rb") as f:
    f.seek(off)
    got = f.read(len(exp))
if got != exp:
    print(f"{path}: expected {exp!r} at offset {off:#x}, got {got!r}", file=sys.stderr)
    sys.exit(1)
PY
}

# Resolve an executable from an explicit value, env var, PATH and fallback paths.
# Returns 0 and prints the path; returns 2 when an explicit/env value is invalid;
# returns 1 when nothing was found.
find_tool() {
    local explicit="$1" env_value="$2" name="$3"
    shift 3
    local candidate
    if [[ -n "$explicit" ]]; then
        candidate="$(abspath "$explicit")"
        [[ -x "$candidate" ]] || return 2
        printf '%s\n' "$candidate"
        return 0
    fi
    if [[ -n "$env_value" ]]; then
        candidate="$(abspath "$env_value")"
        [[ -x "$candidate" ]] || return 2
        printf '%s\n' "$candidate"
        return 0
    fi
    candidate="$(command -v "$name" 2>/dev/null || true)"
    if [[ -n "$candidate" ]]; then
        printf '%s\n' "$candidate"
        return 0
    fi
    for candidate in "$@"; do
        if [[ -x "$candidate" ]]; then
            printf '%s\n' "$candidate"
            return 0
        fi
    done
    return 1
}

missing_toolchain() {
    error "$*"
    log "Toolchain prerequisites for stage_nsp are not available (exit 3)."
    log "Run inside the toolchain image and mount prod.keys read-only, for example:"
    log "  docker run --rm --platform linux/amd64 -v \"$STARDEWMAPI_NX_REPO_ROOT:/repo:ro\" -v \"$WORKDIR:/workdir\" -v \"<keys-dir>:/keys:ro\" -e STARDEWMAPI_NX_WORKDIR=/workdir ${STARDEWMAPI_NX_TOOLCHAIN_IMAGE_DEFAULT} /bin/bash /repo/scripts/stage_nsp.sh --workdir /workdir --keys /keys/prod.keys"
    exit 3
}

# copy_mod_data_dir <src> <dest>: copy mod folders/files without compiled
# assemblies or debug symbols (same rule as scripts/stage_package.sh). If src
# itself is a single mod folder (manifest.json at its root), nest it under its
# folder name so the destination layout is Mods/<folder>/... like SMAPI expects.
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

# ---------------------------------------------------------------------------
# Argument validation
# ---------------------------------------------------------------------------

if ! [[ "$KEYGEN" =~ ^[0-9]+$ ]] || (( KEYGEN < 1 || KEYGEN > 32 )); then
    die "--key-generation must be an integer 1..32 (got: $KEYGEN)"
fi
TITLE_ID="$(printf '%s' "$TITLE_ID" | tr 'A-F' 'a-f')"
TITLE_ID="${TITLE_ID#0x}"
if ! [[ "$TITLE_ID" =~ ^01[0-9a-f]{14}$ ]]; then
    die "--title-id must be 16 hex digits in 0100000000000000..01ffffffffffffff (got: ${TITLE_ID:-<empty>})"
fi

# Keys: explicit --keys > $STARDEWMAPI_NX_PROD_KEYS > $STARDEWMAPI_NX_KEYS > ~/.switch/prod.keys.
if [[ -z "$KEYS" ]]; then
    KEYS="${STARDEWMAPI_NX_PROD_KEYS:-${STARDEWMAPI_NX_KEYS:-}}"
fi
if [[ -z "$KEYS" && -n "${HOME:-}" && -f "$HOME/.switch/prod.keys" ]]; then
    KEYS="$HOME/.switch/prod.keys"
fi
if [[ -z "$KEYS" ]]; then
    error "prod.keys not found: pass --keys PATH or set STARDEWMAPI_NX_PROD_KEYS"
    log "Use a read-only copy of your console prod.keys (for example --keys /keys/prod.keys in Docker)."
    log "The key file is never copied into the work directory or repository, and key values are never printed."
    exit 1
fi
KEYS="$(abspath "$KEYS")"
if path_is_within "$KEYS" "$STARDEWMAPI_NX_REPO_ROOT"; then
    die "prod.keys must not live inside the repository ($KEYS); keep it outside the repo and pass --keys PATH read-only"
fi
if [[ ! -f "$KEYS" || ! -r "$KEYS" ]]; then
    error "prod.keys not found or not readable: $KEYS"
    log "Provide your console prod.keys read-only via --keys PATH or STARDEWMAPI_NX_PROD_KEYS; it is never copied or printed."
    exit 1
fi

# Check key NAMES only (never values). hacbrewpack reads:
#   header_key (or header_kek_source + header_key_source)
#   key_area_key_application_XX for the chosen key generation (or the derivation sources).
key_names="$(sed -n 's/^[[:space:]]*\([A-Za-z0-9_]*\)[[:space:]]*=.*/\1/p' "$KEYS" | tr '[:upper:]' '[:lower:]')"
has_key_name() {
    printf '%s\n' "$key_names" | grep -qx "$1"
}
gen_key="$(printf 'key_area_key_application_%02x' "$(( KEYGEN - 1 ))")"
if ! has_key_name "header_key" \
    && ! { has_key_name "header_kek_source" && has_key_name "header_key_source"; }; then
    die "prod.keys lacks header_key (and the header_kek_source + header_key_source derivation pair): $KEYS"
fi
if ! has_key_name "$gen_key" \
    && ! { has_key_name "key_area_key_application_source" && has_key_name "aes_kek_generation_source" && has_key_name "aes_key_generation_source"; }; then
    die "prod.keys lacks $gen_key for --key-generation $KEYGEN (and the key_area_key_application_source + aes_kek_generation_source + aes_key_generation_source derivation triple)"
fi
used_keys=()
if has_key_name "header_key"; then
    used_keys+=("header_key")
else
    used_keys+=("header_kek_source" "header_key_source")
fi
if has_key_name "$gen_key"; then
    used_keys+=("$gen_key")
    gen_key_state="present"
else
    used_keys+=("key_area_key_application_source" "aes_kek_generation_source" "aes_key_generation_source")
    gen_key_state="derived from sources"
fi

# ---------------------------------------------------------------------------
# Toolchain checks
# ---------------------------------------------------------------------------

for tool in elf2nso npdmtool python3; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        missing_toolchain "required tool '$tool' was not found in PATH (DEVKITPRO=${DEVKITPRO:-unset})"
    fi
done
ELF2NSO="$(command -v elf2nso)"
NPDMTOOL="$(command -v npdmtool)"
NACPTool="$(command -v nacptool 2>/dev/null || true)"

hacbrewpack_status=0
HACBREWPACK="$(find_tool "$HACBREWPACK_ARG" "${STARDEWMAPI_NX_HACBREWPACK:-}" hacbrewpack \
    "$(toolchain_dir_for "$WORKDIR")/hacbrewpack" \
    "/opt/devkitpro/tools/bin/hacbrewpack")" || hacbrewpack_status=$?
if (( hacbrewpack_status == 2 )); then
    die "explicit hacbrewpack not found or not executable: ${HACBREWPACK_ARG:-$STARDEWMAPI_NX_HACBREWPACK}"
elif (( hacbrewpack_status != 0 )); then
    error "hacbrewpack not found (looked for --hacbrewpack, \$STARDEWMAPI_NX_HACBREWPACK, PATH, $(toolchain_dir_for "$WORKDIR")/hacbrewpack and /opt/devkitpro/tools/bin/hacbrewpack)"
    log "Build it into the workdir: /repo/scripts/build_hacbrewpack.sh --workdir /workdir (or scripts/build_hacbrewpack.sh --workdir <workdir> on a host with Docker),"
    log "or rebuild the toolchain image from scripts/docker/Containerfile.toolchain (installs hacbrewpack v3.05 at /opt/devkitpro/tools/bin/hacbrewpack)."
    exit 3
fi

HACTOOL=""
hactool_status=0
HACTOOL="$(find_tool "$HACTOOL_ARG" "${STARDEWMAPI_NX_HACTOOL:-}" hactool "/opt/devkitpro/tools/bin/hactool")" || hactool_status=$?
if (( hactool_status == 2 )); then
    die "explicit hactool not found or not executable: ${HACTOOL_ARG:-$STARDEWMAPI_NX_HACTOOL}"
elif (( hactool_status != 0 )); then
    HACTOOL=""
    warn "hactool not found; NCA verification will be skipped (PFS0 structure is still checked with python3)"
fi

HACBREWPACK_VERSION="$(grep -a -o -m1 'v3\.[0-9][0-9]' "$HACBREWPACK" 2>/dev/null || true)"
[[ -n "$HACBREWPACK_VERSION" ]] || HACBREWPACK_VERSION="unknown"
HACTOOL_BUILD=""
if [[ -n "$HACTOOL" ]]; then
    HACTOOL_BUILD="$("$HACTOOL" 2>&1 | sed -n 's/^Built: //p' | head -n 1 || true)"
fi

# ---------------------------------------------------------------------------
# Input validation
# ---------------------------------------------------------------------------

require_dir "$LINK_DIR" "link stage directory not found; run scripts/stage_link.sh first"
LINK_ELF="$LINK_DIR/StardewMAPI-nx.elf"
LINK_ROMFS="$LINK_DIR/romfs"
LINK_NACP="$LINK_DIR/build/StardewMAPI-nx.nacp"
require_file "$LINK_ELF" "linked ELF not found (run scripts/stage_link.sh first)"
require_dir "$LINK_ROMFS" "link RomFS directory not found (run scripts/stage_link.sh first)"
require_file "$LINK_NACP" "link NACP not found (run scripts/stage_link.sh first)"
[[ -s "$LINK_ELF" ]] || die "linked ELF is empty: $LINK_ELF"
check_magic "$LINK_ELF" 0 $'\x7fELF' || die "input is not an ELF file: $LINK_ELF"
if [[ -z "$(find "$LINK_ROMFS" -type f -print -quit 2>/dev/null)" ]]; then
    die "link RomFS directory is empty: $LINK_ROMFS"
fi

# Title / author / version / title-id defaults from link-manifest.json (required, fail-closed).
link_manifest="$LINK_DIR/link-manifest.json"
if [[ ! -f "$link_manifest" ]]; then
    die "link-manifest.json not found: $link_manifest (re-run scripts/stage_link.sh)"
fi
if ! command -v python3 >/dev/null 2>&1; then
    die "python3 is required to validate $link_manifest"
fi
_lm_out="$(python3 - "$link_manifest" <<'PY'
import json
import sys

try:
    with open(sys.argv[1], encoding="utf-8") as handle:
        data = json.load(handle)
    if not isinstance(data, dict):
        raise ValueError("not a JSON object")
except Exception as exc:  # noqa: BLE001
    sys.exit(f"invalid link-manifest.json: {exc}")


def require_field(name):
    value = data.get(name)
    if not isinstance(value, str) or not value.strip():
        sys.exit(f"link-manifest.json is missing required string field {name!r}")
    return value.strip()


print("\t".join([require_field("version"), require_field("title"), require_field("author"), require_field("titleId")]))
PY
)" || die "link-manifest.json is missing or invalid ($link_manifest); re-run scripts/stage_link.sh"
IFS=$'\t' read -r link_manifest_version link_manifest_title link_manifest_author link_manifest_title_id <<< "$_lm_out"

if [[ -z "$TITLE" ]]; then
    TITLE="$link_manifest_title"
fi
[[ -n "$TITLE" ]] || TITLE="StardewMAPI-nx"
AUTHOR="${AUTHOR:-$link_manifest_author}"
[[ -n "$AUTHOR" ]] || AUTHOR="DreadLord025"
if [[ -z "$VERSION" ]]; then
    VERSION="${STARDEWMAPI_NX_VERSION:-}"
fi
if [[ -z "$VERSION" ]]; then
    VERSION="$link_manifest_version"
fi
if [[ -z "$VERSION" && -f "$PREPARE_DIR/prepare.json" ]]; then
    VERSION="$(sed -n 's/^  "version": "\(.*\)",$/\1/p' "$PREPARE_DIR/prepare.json" | head -n 1)"
fi
if [[ -z "$VERSION" ]]; then
    VERSION="1.00"
fi
SAFE_VERSION="$(safe_version "$VERSION")"

# Metadata validation (must stay inert when passed to nacptool / shell / make).
if ! [[ "$VERSION" =~ ^[A-Za-z0-9._+-]+$ ]]; then
    die "invalid version '$VERSION': use ASCII letters, digits and . _ + - only"
fi
if [[ "$TITLE" =~ [[:cntrl:]] || "$TITLE" == *'$'* || "$TITLE" == *'`'* || "$TITLE" == *'"'* || "$TITLE" == *\\* ]]; then
    die "invalid title '$TITLE': must not contain control characters, quotes, backslashes, '\$' or backticks"
fi
if [[ "$AUTHOR" =~ [[:cntrl:]] || "$AUTHOR" == *'$'* || "$AUTHOR" == *'`'* || "$AUTHOR" == *'"'* || "$AUTHOR" == *\\* ]]; then
    die "invalid author '$AUTHOR': must not contain control characters, quotes, backslashes, '\$' or backticks"
fi

# Control NACP metadata must match the linked NRO/link-manifest metadata.
_norm_title_id() {
    local _v="${1,,}"
    _v="${_v#0x}"
    printf '%s' "$_v"
}
if [[ "$VERSION" != "$link_manifest_version" ]]; then
    die "version '$VERSION' does not match link-manifest.json version '$link_manifest_version'; rebuild stage_link.sh with --version '$VERSION' (or omit --version)"
fi
if [[ "$TITLE" != "$link_manifest_title" ]]; then
    die "title '$TITLE' does not match link-manifest.json title '$link_manifest_title'; rebuild stage_link.sh with --title '$TITLE' (or omit --title)"
fi
if [[ "$AUTHOR" != "$link_manifest_author" ]]; then
    die "author '$AUTHOR' does not match link-manifest.json author '$link_manifest_author'; rebuild stage_link.sh with --author '$AUTHOR'"
fi
if [[ "$(_norm_title_id "$TITLE_ID")" != "$(_norm_title_id "$link_manifest_title_id")" ]]; then
    die "title id '$(_norm_title_id "$TITLE_ID")' does not match link-manifest.json titleId '$(_norm_title_id "$link_manifest_title_id")'; rebuild stage_link.sh with --title-id '$(_norm_title_id "$TITLE_ID")'"
fi

# Content source and overlays.
if (( NO_CONTENT )); then
    if (( CONTENT_SET )); then
        warn "--content-dir ignored because --no-content is set"
    fi
    CONTENT_DIR=""
else
    if (( ! CONTENT_SET )); then
        CONTENT_DIR="$PREPARE_DIR/game/Content"
    fi
    CONTENT_DIR="$(abspath "$CONTENT_DIR")"
    if [[ ! -d "$CONTENT_DIR" ]]; then
        error "Content directory not found: $CONTENT_DIR"
        log "Pass --content-dir PATH, run scripts/stage_prepare.sh first, or pass --no-content for a structure-only NSP."
        exit 1
    fi
    require_file "$CONTENT_DIR/ContentHashes.json" "Content/ContentHashes.json missing in $CONTENT_DIR; a complete Content directory is required (or pass --no-content)"
fi
resolved_user_content=()
for dir in "${USER_CONTENT_DIRS[@]}"; do
    dir="$(abspath "$dir")"
    require_dir "$dir" "user content directory not found"
    resolved_user_content+=("$dir")
done
overlay_dirs=()
# Reusable repo content overlay (rebuilt Vulkan ShadowRemove effect; see
# scripts/build_effect_overlay.sh). Merged before --user-content so callers can override it.
EFFECT_OVERLAY_DIR="$STARDEWMAPI_NX_REPO_ROOT/native/monogame-compat/effects/overlay"
for dir in "$PREPARE_DIR/overlay/content" "$PATCH_DIR/content-overlay" "$EFFECT_OVERLAY_DIR" "${resolved_user_content[@]}"; do
    if [[ -n "$dir" && -d "$dir" ]]; then
        overlay_dirs+=("$dir")
    fi
done

# Optional SMAPI internal / mod data (embedded in RomFS when present).
SMAPI_INTERNAL_SRC=""
if (( MOD_DATA )); then
    if (( SMAPI_INTERNAL_SET )); then
        SMAPI_INTERNAL_SRC="$(abspath "$SMAPI_INTERNAL_DIR")"
        require_dir "$SMAPI_INTERNAL_SRC" "smapi-internal directory not found"
    elif [[ -f "$BAKE_DIR/bake.json" && -d "$BAKE_DIR/smapi-internal" ]]; then
        SMAPI_INTERNAL_SRC="$BAKE_DIR/smapi-internal"
    fi
    MODS_SRC=""
    if (( MODS_SET )); then
        MODS_SRC="$(abspath "$MODS_DIR")"
        require_dir "$MODS_SRC" "mods directory not found"
    elif [[ -d "$PREPARE_DIR/mods" ]]; then
        MODS_SRC="$PREPARE_DIR/mods"
    fi
else
    MODS_SRC=""
fi

# Icon (256x256 JPEG, no EXIF recommended).
if (( ICON_SET )); then
    ICON="$(abspath "$ICON")"
    require_file "$ICON" "icon file not found"
    ICON_SOURCE="user"
else
    ICON="$STARDEWMAPI_NX_REPO_ROOT/scripts/nsp/icon-256.jpg"
    require_file "$ICON" "default NSP icon missing (expected <repo>/scripts/nsp/icon-256.jpg; pass --icon PATH)"
    ICON_SOURCE="default"
fi
icon_info="$(python3 - "$ICON" <<'PY'
import struct, sys
path = sys.argv[1]
with open(path, "rb") as f:
    data = f.read()
if data[:2] != b"\xff\xd8":
    sys.exit(f"{path}: not a JPEG file")
i = 2
size = None
while i + 4 <= len(data):
    if data[i] != 0xFF:
        sys.exit(f"{path}: malformed JPEG marker at {i}")
    marker = data[i + 1]
    if marker in (0xD8, 0xD9) or 0xD0 <= marker <= 0xD7:
        i += 2
        continue
    seg_len = struct.unpack(">H", data[i + 2:i + 4])[0]
    if marker in (0xC0, 0xC1, 0xC2, 0xC3, 0xC5, 0xC6, 0xC7, 0xC9, 0xCA, 0xCB, 0xCD, 0xCE, 0xCF):
        h, w = struct.unpack(">HH", data[i + 5:i + 9])
        size = (w, h)
        break
    i += 2 + seg_len
if size is None:
    sys.exit(f"{path}: JPEG has no SOF marker")
if size != (256, 256):
    sys.exit(f"{path}: icon must be 256x256, got {size[0]}x{size[1]}")
exif = b"Exif\x00\x00" in data[:4096]
print("exif" if exif else "clean")
PY
)" || die "invalid icon: $ICON"
if [[ "$icon_info" == "exif" ]]; then
    warn "icon contains EXIF metadata; Horizon OS may reject or mis-handle icons with EXIF: $ICON"
fi

NPDM_TEMPLATE="$STARDEWMAPI_NX_REPO_ROOT/scripts/nsp/npdm.json"
require_file "$NPDM_TEMPLATE" "NPDM template missing (expected <repo>/scripts/nsp/npdm.json)"

# Fail early if the link RomFS tree is a debug tree with backup files.
shopt -s nullglob
svc_bak=("$LINK_ROMFS"/*.svc-bak)
shopt -u nullglob
if (( ${#svc_bak[@]} > 0 )); then
    warn "link RomFS contains leftover bring-up backup file(s): ${svc_bak[*]} (a clean stage_link build does not produce these)"
fi

# ---------------------------------------------------------------------------
# Size estimate and free-space preflight
# ---------------------------------------------------------------------------
link_romfs_bytes="$(dir_byte_count "$LINK_ROMFS")"
content_src_bytes=0
if (( ! NO_CONTENT )); then
    content_src_bytes="$(dir_byte_count "$CONTENT_DIR")"
    for dir in "${overlay_dirs[@]}"; do
        content_src_bytes=$(( content_src_bytes + $(dir_byte_count "$dir") ))
    done
fi
mod_src_bytes=0
if [[ -n "$SMAPI_INTERNAL_SRC" ]]; then
    mod_src_bytes=$(( mod_src_bytes + $(dir_byte_count "$SMAPI_INTERNAL_SRC") ))
fi
if [[ -n "$MODS_SRC" ]]; then
    mod_src_bytes=$(( mod_src_bytes + $(dir_byte_count "$MODS_SRC") ))
fi
expected_staged_bytes=$(( link_romfs_bytes + content_src_bytes + mod_src_bytes ))
work_need_bytes=$(( expected_staged_bytes * 5 / 2 ))
out_need_bytes=$(( expected_staged_bytes * 3 / 2 ))

work_free_kb="$(free_kb_for "$NSP_ROOT")"
out_free_kb="$(free_kb_for "$OUT_DIR")"
if [[ -n "$work_free_kb" ]] && (( work_free_kb * 1024 < work_need_bytes )); then
    die "insufficient free space for the NSP staging tree at $NSP_ROOT: need ~$(( work_need_bytes / 1048576 )) MiB (2.5x the ~$(( expected_staged_bytes / 1048576 )) MiB staged tree), have ~$(( work_free_kb / 1024 )) MiB"
fi
if [[ -n "$out_free_kb" ]] && (( out_free_kb * 1024 < out_need_bytes )); then
    die "insufficient free space for the NSP output at $OUT_DIR: need ~$(( out_need_bytes / 1048576 )) MiB (1.5x the ~$(( expected_staged_bytes / 1048576 )) MiB tree), have ~$(( out_free_kb / 1024 )) MiB"
fi

# ---------------------------------------------------------------------------
# Plan (dry-run prints and exits before any writes)
# ---------------------------------------------------------------------------
NSP_NAME="StardewMAPI-nx-${SAFE_VERSION}.nsp"
NSP_PATH="$OUT_DIR/$NSP_NAME"
MANIFEST_NSP="$NSP_ROOT/nsp-manifest.json"

log "Work directory: $WORKDIR"
log "Link stage: $LINK_DIR"
log "NSP stage: $NSP_ROOT"
log "Output directory: $OUT_DIR"
log "Title: $TITLE / $AUTHOR / version $VERSION / title id $TITLE_ID"
log "Key generation: $KEYGEN ($gen_key $gen_key_state; $(basename "$KEYS"), read-only)"
log "ELF: $LINK_ELF ($(file_size "$LINK_ELF") bytes)"
log "RomFS inputs: link romfs $link_romfs_bytes bytes; Content $content_src_bytes bytes ($( (( NO_CONTENT )) && echo "disabled" || echo "$CONTENT_DIR" )); mod data $mod_src_bytes bytes"
log "Icon: $ICON ($ICON_SOURCE, 256x256 JPEG)"
log "Tools: elf2nso=$ELF2NSO npdmtool=$NPDMTOOL nacptool=${NACPTool:-<none, copy link NACP>} hacbrewpack=$HACBREWPACK ($HACBREWPACK_VERSION) hactool=${HACTOOL:-<none, validation skipped>}"

hbp_cmd=(
    "$HACBREWPACK" -k "$KEYS"
    --exefsdir "$NSP_ROOT/exefs"
    --romfsdir "$NSP_ROOT/romfs"
    --controldir "$NSP_ROOT/control"
    --nologo
    --keygeneration "$KEYGEN"
    --titleid "$TITLE_ID"
    --nspdir "$NSP_ROOT/out"
    --ncadir "$NSP_ROOT/nca"
    --tempdir "$NSP_ROOT/temp"
    --backupdir "$NSP_ROOT/backup"
)

if (( DRY_RUN )); then
    log "dry-run: would stage under $NSP_ROOT: npdm.json, exefs/{main,main.npdm}, control/{control.nacp,icon_AmericanEnglish.dat}, romfs/, out/, nca/, temp/, backup/, validation/"
    log "dry-run: elf2nso $LINK_ELF $NSP_ROOT/exefs/main"
    log "dry-run: npdmtool $NSP_ROOT/npdm.json $NSP_ROOT/exefs/main.npdm"
    if [[ -n "$NACPTool" ]]; then
        log "dry-run: nacptool --create \"$TITLE\" \"$AUTHOR\" \"$VERSION\" $NSP_ROOT/control/control.nacp --titleid=$TITLE_ID"
    else
        log "dry-run: cp $LINK_NACP $NSP_ROOT/control/control.nacp"
    fi
    log "dry-run: cp $ICON $NSP_ROOT/control/icon_AmericanEnglish.dat"
    log "dry-run: hacbrewpack command:"
    printf '  '
    printf '%q ' "${hbp_cmd[@]}"
    printf '\n'
    log "dry-run: publish $NSP_PATH + $OUT_DIR/nsp-manifest.json"
    exit 0
fi

# ---------------------------------------------------------------------------
# Stage
# ---------------------------------------------------------------------------
T0="$(date +%s)"
rm -rf "$NSP_ROOT"
mkdir -p "$NSP_ROOT"/{exefs,control,romfs,nca,temp,out,backup,validation}
mkdir -p "$OUT_DIR"

# 1. exefs/main = NSO (elf2nso, LZ4-compressed segments)
log "Running elf2nso -> exefs/main"
elf2nso "$LINK_ELF" "$NSP_ROOT/exefs/main" || die "elf2nso failed"
require_file "$NSP_ROOT/exefs/main" "elf2nso did not produce exefs/main"
[[ -s "$NSP_ROOT/exefs/main" ]] || die "elf2nso produced an empty exefs/main"
check_magic "$NSP_ROOT/exefs/main" 0 "NSO0" || die "exefs/main is not an NSO0 file"

# 2. exefs/main.npdm from the pinned template with the requested title id.
sed "s/\"title_id\": \"0x[0-9a-fA-F]*\"/\"title_id\": \"0x$TITLE_ID\"/" "$NPDM_TEMPLATE" > "$NSP_ROOT/npdm.json"
grep -q "\"title_id\": \"0x$TITLE_ID\"" "$NSP_ROOT/npdm.json" || die "failed to substitute title_id in NPDM template ($NPDM_TEMPLATE)"
log "Running npdmtool -> exefs/main.npdm"
if ! npdmtool "$NSP_ROOT/npdm.json" "$NSP_ROOT/exefs/main.npdm" > "$NSP_ROOT/validation/npdmtool.log" 2>&1; then
    error "npdmtool failed (see $NSP_ROOT/validation/npdmtool.log)"
    tail -n 20 "$NSP_ROOT/validation/npdmtool.log" >&2 || true
    exit 1
fi
require_file "$NSP_ROOT/exefs/main.npdm" "npdmtool did not produce exefs/main.npdm"
check_magic "$NSP_ROOT/exefs/main.npdm" 0 "META" || die "exefs/main.npdm is not an NPDM (META) file"
# npdmtool warns about absent optional JSON fields (system_resource_size,
# process_category, ...); those are expected for the minimal template.

# 3. control/control.nacp + icon.
if [[ -n "$NACPTool" ]]; then
    log "Running nacptool -> control/control.nacp"
    "$NACPTool" --create "$TITLE" "$AUTHOR" "$VERSION" "$NSP_ROOT/control/control.nacp" --titleid="$TITLE_ID" \
        || die "nacptool failed"
else
    # nacptool absent: the link NACP is reused only because the metadata checks above proved
    # title/author/version/title-id match the link-manifest.json and requested metadata.
    warn "nacptool not found; copying link NACP $LINK_NACP (title/author/version/title-id match the requested metadata and link-manifest.json)"
    cp "$LINK_NACP" "$NSP_ROOT/control/control.nacp"
fi
require_file "$NSP_ROOT/control/control.nacp" "control.nacp was not produced"
if (( $(file_size "$NSP_ROOT/control/control.nacp") < 0x4000 )); then
    die "control.nacp is too small ($(file_size "$NSP_ROOT/control/control.nacp") bytes; expected a NACP, usually 16384 bytes)"
fi
cp "$ICON" "$NSP_ROOT/control/icon_AmericanEnglish.dat"

# 4. RomFS: link romfs -> Content (+ overlays) -> optional smapi-internal/Mods data.
log "Staging RomFS from $LINK_ROMFS"
cp -a "$LINK_ROMFS/." "$NSP_ROOT/romfs/"

content_files=0
content_bytes=0
content_embedded="false"
hashes_json_sha=""
if (( ! NO_CONTENT )); then
    mkdir -p "$NSP_ROOT/romfs/Content"
    log "Copying Content from $CONTENT_DIR"
    cp -a "$CONTENT_DIR/." "$NSP_ROOT/romfs/Content/"
    for dir in "${overlay_dirs[@]}"; do
        log "Applying Content overlay: $dir"
        cp -a "$dir/." "$NSP_ROOT/romfs/Content/"
    done
    # Keep ContentHashes.json MD5s in sync with overlaid files (same overlay convention).
    if (( ${#overlay_dirs[@]} > 0 )) && command -v python3 >/dev/null 2>&1; then
        python3 "$STARDEWMAPI_NX_REPO_ROOT/scripts/refresh_content_hashes.py" \
            "$NSP_ROOT/romfs/Content" "${overlay_dirs[@]}"
    fi
    # Optional offline XNB LZX->LZ4 transcode of the staged RomFS Content (see --lz4-xnb in usage()).
    if (( LZ4_XNB )); then
        xnb_cli="$XNB_CLI"
        if [[ -z "$xnb_cli" ]]; then
            xnb_cli="$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.Xnb/Cli/bin/Release/net11.0/StardewMAPI.Nx.Xnb.Cli.dll"
        fi
        [[ -f "$xnb_cli" ]] || die "--lz4-xnb: XNB CLI not found: $xnb_cli (build it with: dotnet build src/StardewMAPI.Nx.Xnb/Cli/StardewMAPI.Nx.Xnb.Cli.csproj -c Release, or pass --xnb-cli PATH)"
        lz4_xnb_args=("$xnb_cli" lz4 "$NSP_ROOT/romfs/Content" --apply)
        if [[ -n "$LZ4_XNB_CATEGORIES" ]]; then
            lz4_xnb_args+=(--categories "$LZ4_XNB_CATEGORIES")
        fi
        log "Transcoding staged Content XNBs LZX -> LZ4${LZ4_XNB_CATEGORIES:+ (categories: $LZ4_XNB_CATEGORIES)}..."
        if ! DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "$DOTNET_BIN" "${lz4_xnb_args[@]}"; then
            die "--lz4-xnb: XNB transcode failed"
        fi
        # Transcoding rewrote XNB bytes in place: resync every manifest entry against the final Content.
        python3 "$STARDEWMAPI_NX_REPO_ROOT/scripts/refresh_content_hashes.py" \
            "$NSP_ROOT/romfs/Content" --sync-all \
            || die "--lz4-xnb: ContentHashes.json resync failed"
    fi
    require_file "$NSP_ROOT/romfs/Content/ContentHashes.json" "Content/ContentHashes.json missing after staging; provide a complete Content directory or pass --no-content"
    content_files="$(dir_file_count "$NSP_ROOT/romfs/Content")"
    content_bytes="$(dir_byte_count "$NSP_ROOT/romfs/Content")"
    hashes_json_sha="$(sha256 "$NSP_ROOT/romfs/Content/ContentHashes.json")"
    content_embedded="true"
    log "Content staged: $content_files files, $content_bytes bytes"
fi

smapi_internal_files=0
smapi_internal_bytes=0
if [[ -n "$SMAPI_INTERNAL_SRC" ]]; then
    mkdir -p "$NSP_ROOT/romfs/smapi-internal"
    cp -a "$SMAPI_INTERNAL_SRC/." "$NSP_ROOT/romfs/smapi-internal/"
    smapi_internal_files="$(dir_file_count "$NSP_ROOT/romfs/smapi-internal")"
    smapi_internal_bytes="$(dir_byte_count "$NSP_ROOT/romfs/smapi-internal")"
    log "Staged smapi-internal/ in RomFS: $smapi_internal_files files, $smapi_internal_bytes bytes (the launcher mirrors romfs:/smapi-internal to sdmc:/switch/StardewMAPI-nx/smapi-internal at startup)"
fi
mod_data_files=0
mod_data_bytes=0
if [[ -n "$MODS_SRC" ]]; then
    copy_mod_data_dir "$MODS_SRC" "$NSP_ROOT/romfs/Mods"
    mod_data_files="$(dir_file_count "$NSP_ROOT/romfs/Mods")"
    mod_data_bytes="$(dir_byte_count "$NSP_ROOT/romfs/Mods")"
    log "Staged mod data in RomFS Mods/ (non-DLL files): $mod_data_files files, $mod_data_bytes bytes (the launcher mirrors romfs:/Mods to sdmc:/switch/StardewMAPI-nx/Mods at startup)"
fi

romfs_files="$(dir_file_count "$NSP_ROOT/romfs")"
romfs_bytes="$(dir_byte_count "$NSP_ROOT/romfs")"
icu_sha=""
if [[ -f "$NSP_ROOT/romfs/icudt77l.dat" ]]; then
    icu_sha="$(sha256 "$NSP_ROOT/romfs/icudt77l.dat")"
elif [[ "${STARDEWMAPI_NX_ALLOW_MISSING_ICU:-0}" == "1" ]]; then
    warn "romfs/icudt77l.dat is missing from the link RomFS (allowed by STARDEWMAPI_NX_ALLOW_MISSING_ICU=1)"
else
    die "romfs/icudt77l.dat is missing from the link RomFS (the launcher config expects icu = romfs:/icudt77l.dat); fix the link stage or set STARDEWMAPI_NX_ALLOW_MISSING_ICU=1 for a structure-only build"
fi
aot_config_sha=""
if [[ -f "$NSP_ROOT/romfs/aot_config.ini" ]]; then
    aot_config_sha="$(sha256 "$NSP_ROOT/romfs/aot_config.ini")"
fi
log "RomFS staged: $romfs_files files, $romfs_bytes bytes"

# 5. hacbrewpack: Program + Control + Meta NCAs into a PFS0 NSP.
log "Running hacbrewpack -k $(basename "$KEYS") --nologo --keygeneration $KEYGEN --titleid $TITLE_ID (log: $NSP_ROOT/hacbrewpack.log)"
HBP_T0="$(date +%s)"
set +e
"${hbp_cmd[@]}" > "$NSP_ROOT/hacbrewpack.log" 2>&1
hbp_status=$?
set -e
HBP_SECONDS=$(( $(date +%s) - HBP_T0 ))
if (( hbp_status != 0 )); then
    error "hacbrewpack failed with exit code $hbp_status (see $NSP_ROOT/hacbrewpack.log)"
    exit 1
fi
NSP_RAW="$NSP_ROOT/out/$TITLE_ID.nsp"
require_file "$NSP_RAW" "hacbrewpack succeeded but did not produce $NSP_RAW"
[[ -s "$NSP_RAW" ]] || die "hacbrewpack produced an empty NSP: $NSP_RAW"
log "hacbrewpack finished in ${HBP_SECONDS}s: $NSP_RAW ($(file_size "$NSP_RAW") bytes)"

# Keep the validated NSP under the NSP stage root; publish it to OUT_DIR only after validation.
nsp_bytes="$(file_size "$NSP_RAW")"
nsp_sha="$(sha256 "$NSP_RAW")"
log "Built NSP: $NSP_RAW ($nsp_bytes bytes, sha256 $nsp_sha); validating before publish"

# 6. Validate the PFS0 container structure with python3 and write pfs0.json.
log "Validating PFS0 structure"
python3 - "$NSP_RAW" "$NSP_ROOT/validation/pfs0.json" <<'PY' || die "PFS0 validation failed: $NSP_RAW"
import json, os, struct, sys

path, out = sys.argv[1], sys.argv[2]
file_size = os.path.getsize(path)
with open(path, "rb") as f:
    header = f.read(0x10)
    if len(header) != 0x10 or header[:4] != b"PFS0":
        sys.exit(f"{path}: not a PFS0 file (magic {header[:4]!r})")
    file_count, string_table_size, reserved = struct.unpack_from("<III", header, 4)
    if file_count != 3:
        sys.exit(f"{path}: expected 3 NCA entries in PFS0 (no ticket/cert), found {file_count}")
    header_size = 0x10 + 0x18 * file_count + string_table_size
    raw_entries = []
    for _ in range(file_count):
        ent = f.read(0x18)
        if len(ent) != 0x18:
            sys.exit(f"{path}: truncated PFS0 file entry table")
        offset, size, name_offset, _ = struct.unpack("<QQII", ent)
        raw_entries.append((offset, size, name_offset))
    strtab = f.read(string_table_size)
    if len(strtab) != string_table_size:
        sys.exit(f"{path}: truncated PFS0 string table")
entries = []
total = 0
for offset, size, name_offset in raw_entries:
    end = strtab.find(b"\0", name_offset)
    if name_offset >= len(strtab) or end < 0:
        sys.exit(f"{path}: invalid PFS0 name offset {name_offset}")
    name = strtab[name_offset:end].decode("utf-8")
    if not name.endswith(".nca") or "/" in name or "\\" in name or len(name) > 256:
        sys.exit(f"{path}: unexpected PFS0 entry name {name!r}")
    if size == 0:
        sys.exit(f"{path}: PFS0 entry {name} is empty")
    entries.append({"name": name, "offset": offset, "size": size})
    total += size
if not any(e["name"].endswith(".cnmt.nca") for e in entries):
    sys.exit(f"{path}: PFS0 has no Meta (.cnmt.nca) entry")
if header_size + total != file_size:
    sys.exit(f"{path}: PFS0 size mismatch (header {header_size} + entries {total} != file {file_size})")
for e in entries:
    print(f"  {e['name']}  {e['size']} bytes (offset {e['offset']})")
with open(out, "w", encoding="utf-8", newline="\n") as f:
    json.dump({"magic": "PFS0", "headerSize": header_size, "files": entries}, f, indent=2)
    f.write("\n")
PY

# 7. Optional hactool verification: extract the NCAs, then -i/-y each one.
validation_status="skipped"
nca_json_path="$NSP_ROOT/validation/ncas.json"
printf '{"ncas": []}\n' > "$nca_json_path"
if [[ -n "$HACTOOL" ]]; then
    log "Validating NCAs with hactool (logs: $NSP_ROOT/validation/)"
    VAL_DIR="$NSP_ROOT/nca-extract"
    rm -rf "$VAL_DIR"
    mkdir -p "$VAL_DIR"
    if ! "$HACTOOL" --disablekeywarns -k "$KEYS" -t pfs0 -i "$NSP_RAW" > "$NSP_ROOT/validation/pfs0-info.txt" 2>&1; then
        die "hactool PFS0 info failed (see $NSP_ROOT/validation/pfs0-info.txt)"
    fi
    if ! "$HACTOOL" --disablekeywarns -k "$KEYS" -t pfs0 -x --outdir="$VAL_DIR" "$NSP_RAW" > "$NSP_ROOT/validation/pfs0-extract.txt" 2>&1; then
        die "hactool PFS0 extraction failed (see $NSP_ROOT/validation/pfs0-extract.txt)"
    fi
    python3 - "$NSP_ROOT/validation/pfs0-info.txt" "$NSP_ROOT/validation/pfs0.json" <<'PY' || die "hactool PFS0 info does not match the python3 PFS0 parse"
import json, re, sys
text = open(sys.argv[1], encoding="utf-8", errors="replace").read()
pfs0 = json.load(open(sys.argv[2], encoding="utf-8"))
if "Number of files:" not in text:
    sys.exit("hactool pfs0 info has no file count")
for e in pfs0["files"]:
    if e["name"] not in text:
        sys.exit(f"hactool pfs0 info does not list {e['name']}")
PY
    nca_entries_json=""
    for nca in "$VAL_DIR"/*.nca; do
        [[ -f "$nca" ]] || die "hactool did not extract any NCA files into $VAL_DIR"
        base="$(basename "$nca")"
        info_log="$NSP_ROOT/validation/$base.info.txt"
        verify_log="$NSP_ROOT/validation/$base.verify.txt"
        "$HACTOOL" --disablekeywarns -k "$KEYS" -t nca -i "$nca" > "$info_log" 2>&1 \
            || die "hactool NCA info failed for $base (see $info_log)"
        "$HACTOOL" --disablekeywarns -k "$KEYS" -t nca -y "$nca" > "$verify_log" 2>&1 \
            || die "hactool NCA verify failed for $base (see $verify_log)"
        # The NCA header is encrypted on disk (header_key); hactool -i decrypts and reports NCA3.
        grep -q '^Magic:[[:space:]]*NCA3' "$info_log" || die "extracted NCA is not NCA3: $base (see $info_log)"
        grep -q '^Title ID:.*'"$TITLE_ID" "$info_log" \
            || die "NCA $base does not report title id $TITLE_ID (see $info_log)"
        if grep -q 'NPDM Signature (GOOD)' "$verify_log"; then
            grep -q 'Level 5 (GOOD)' "$verify_log" \
                || die "NCA $base: NPDM signature is GOOD but the IVFC RomFS hash levels did not verify (see $verify_log)"
        fi
        if [[ "$base" == *.cnmt.nca ]]; then
            role="meta"
        elif grep -q '^Content Type:[[:space:]]*Program' "$info_log"; then
            role="program"
        elif grep -q '^Content Type:[[:space:]]*Control' "$info_log"; then
            role="control"
        elif grep -q '^Content Type:[[:space:]]*Meta' "$info_log"; then
            role="meta"
        else
            role="other"
        fi
        log "  NCA verified: $base ($(file_size "$nca") bytes, role $role)"
        if [[ -n "$nca_entries_json" ]]; then nca_entries_json="$nca_entries_json,"; fi
        nca_entries_json="$nca_entries_json{\"name\":$(python3 -c 'import json,sys; print(json.dumps(sys.argv[1]))' "$base"),\"role\":\"$role\",\"bytes\":$(file_size "$nca")}"
    done
    printf '{"ncas": [%s]}\n' "$nca_entries_json" > "$nca_json_path"
    python3 - "$NSP_ROOT/validation" "$nca_json_path" <<'PY' || die "NCA verification gate failed (expected Program NCA with NPDM Signature (GOOD), IVFC levels GOOD and matching title id)"
import glob, json, os, sys
valdir, ncas_path = sys.argv[1], sys.argv[2]
ncas = json.load(open(ncas_path, encoding="utf-8"))["ncas"]
programs = [n for n in ncas if n["role"] == "program"]
if not programs:
    sys.exit("no Program NCA identified")
for nca in programs:
    verify = open(os.path.join(valdir, nca["name"] + ".verify.txt"), encoding="utf-8", errors="replace").read()
    if "NPDM Signature (GOOD)" not in verify:
        sys.exit(f"{nca['name']}: NPDM Signature not GOOD")
    for lvl in range(0, 6):
        if f"Level {lvl} (GOOD)" not in verify:
            sys.exit(f"{nca['name']}: IVFC Level {lvl} not GOOD")
PY
    rm -rf "$VAL_DIR"
    validation_status="passed"
else
    warn "hactool unavailable: skipped NCA (NPDM signature / IVFC hash) verification; PFS0 structure was validated"
fi

# 8. Manifest (no key material: only key names and hashes).
link_manifest_sha=""
if [[ -f "$link_manifest" ]]; then link_manifest_sha="$(sha256 "$link_manifest")"; fi
prepare_manifest_sha=""
if [[ -f "$PREPARE_DIR/prepare.json" ]]; then prepare_manifest_sha="$(sha256 "$PREPARE_DIR/prepare.json")"; fi
bake_manifest_sha=""
if [[ -f "$BAKE_DIR/bake.json" ]]; then bake_manifest_sha="$(sha256 "$BAKE_DIR/bake.json")"; fi

# Record the content-root mode from the patch stage manifest (optional: older patch
# stages have no contentRoot block). An NSP with embedded Content needs the linked
# ELF to carry the GamePatcher nsp-content-root pass (stage_patch.sh --content-root).
# Refuse to package an NSP when the link stage reported a CALL26 layout the Mono runtime
# cannot execute (over/veneered), unless explicitly allowed for diagnostics. Fail closed when
# link-manifest.json is unreadable or lacks the call26 block.
_link_c26="$(python3 - "$link_manifest" <<'PY'
import json
import sys

try:
    with open(sys.argv[1], encoding="utf-8") as handle:
        data = json.load(handle)
except Exception as exc:  # noqa: BLE001
    sys.exit(f"invalid link-manifest.json: {exc}")
if not isinstance(data, dict):
    sys.exit("link-manifest.json is not a JSON object")
call26 = data.get("call26")
if not isinstance(call26, dict):
    sys.exit("link-manifest.json has no call26 block")
status = call26.get("status")
if not isinstance(status, str) or not status:
    sys.exit("link-manifest.json call26.status is missing")
print(status)
PY
)" || die "link-manifest.json is missing a valid call26 block ($link_manifest); re-run scripts/stage_link.sh"
if [[ "$_link_c26" == "over" || "$_link_c26" == "veneered" ]] && [[ "${CALL26_ALLOW_OVER:-0}" != "1" ]]; then
    die "link-manifest call26.status is '${_link_c26}': refusing to package an ELF whose method tables exceed the CALL26 window or use linker veneers (set CALL26_ALLOW_OVER=1 only for diagnostics; see docs/research/call26-mitigation.md)"
fi

patch_content_root_mode=""
patch_content_root_root=""
if [[ -f "$PATCH_DIR/patch.json" ]]; then
    patch_content_root_info="$(python3 - "$PATCH_DIR/patch.json" <<'PY' 2>/dev/null || true
import json, sys
try:
    data = json.load(open(sys.argv[1], encoding="utf-8"))
    block = data.get("contentRoot") or {}
    print("%s\t%s" % (block.get("mode") or "skipped", block.get("root") or ""))
except Exception:
    pass
PY
)"
    if [[ -n "$patch_content_root_info" ]]; then
        IFS=$'\t' read -r patch_content_root_mode patch_content_root_root <<< "$patch_content_root_info" || true
    fi
fi
if (( ! NO_CONTENT )) && [[ "$patch_content_root_mode" != "romfs" ]] && [[ "${STARDEWMAPI_NX_ALLOW_CONTENT_ROOT_MISMATCH:-0}" != "1" ]]; then
    die "patch manifest contentRoot.mode is '${patch_content_root_mode:-not-recorded}' (expected 'romfs'): the linked ELF was built without 'stage_patch.sh --content-root romfs:/Content' and would ignore the embedded Content (set STARDEWMAPI_NX_ALLOW_CONTENT_ROOT_MISMATCH=1 only for structure/debug builds)"
fi
build_seconds=$(( $(date +%s) - T0 ))
install_hint="Install with DBI MTP: paste $NSP_NAME into the MTP storage '5: SD Card install' or '6: NAND install' (Explorer). Fallback: copy to the SD card and use DBI > Browse SD Card > Install. The NSP is unsigned and ticket-less; ES/FS/loader signature patches (UltraNX sys-patch) are required. Saves/logs stay on the SD card under /switch/StardewMAPI-nx."

log "Writing $MANIFEST_NSP"
M_SCHEMA="stardewmapi-nx.nsp/1" \
M_GENERATED_AT="$(utc_now)" \
M_VERSION="$VERSION" \
M_TITLE_ID="$TITLE_ID" \
M_TITLE="$TITLE" \
M_AUTHOR="$AUTHOR" \
M_KEYGEN="$KEYGEN" \
M_KEYS_NAMES="${used_keys[*]}" \
M_CONTENT_EMBEDDED="$content_embedded" \
M_CONTENT_FILES="$content_files" \
M_CONTENT_BYTES="$content_bytes" \
M_CONTENT_HASHES_SHA="$hashes_json_sha" \
M_OVERLAY_COUNT="${#overlay_dirs[@]}" \
M_CONTENT_ROOT_MODE="$patch_content_root_mode" \
M_CONTENT_ROOT_ROOT="$patch_content_root_root" \
M_SMAPI_FILES="$smapi_internal_files" \
M_SMAPI_BYTES="$smapi_internal_bytes" \
M_MOD_FILES="$mod_data_files" \
M_MOD_BYTES="$mod_data_bytes" \
M_ROMFS_FILES="$romfs_files" \
M_ROMFS_BYTES="$romfs_bytes" \
M_ICU_SHA="$icu_sha" \
M_AOT_CONFIG_SHA="$aot_config_sha" \
M_NSP_PATH="$NSP_PATH" \
M_NSP_NAME="$NSP_NAME" \
M_NSP_BYTES="$nsp_bytes" \
M_NSP_SHA="$nsp_sha" \
M_INPUT_LINK_MANIFEST_SHA="$link_manifest_sha" \
M_INPUT_PREPARE_MANIFEST_SHA="$prepare_manifest_sha" \
M_INPUT_BAKE_MANIFEST_SHA="$bake_manifest_sha" \
M_INPUT_ELF_BYTES="$(file_size "$LINK_ELF")" \
M_INPUT_ELF_SHA="$(sha256 "$LINK_ELF")" \
M_INPUT_NACP_BYTES="$(file_size "$LINK_NACP")" \
M_INPUT_NACP_SHA="$(sha256 "$LINK_NACP")" \
M_INPUT_CONTROL_NACP_SHA="$(sha256 "$NSP_ROOT/control/control.nacp")" \
M_INPUT_ICON_SOURCE="$ICON_SOURCE" \
M_INPUT_ICON_SHA="$(sha256 "$ICON")" \
M_TOOL_HACBREWPACK="$(abspath "$HACBREWPACK")" \
M_TOOL_HACBREWPACK_VERSION="$HACBREWPACK_VERSION" \
M_TOOL_HACBREWPACK_BYTES="$(file_size "$HACBREWPACK")" \
M_TOOL_HACBREWPACK_SHA="$(sha256 "$HACBREWPACK")" \
M_TOOL_ELF2NSO="$(abspath "$ELF2NSO")" \
M_TOOL_ELF2NSO_SHA="$(sha256 "$ELF2NSO")" \
M_TOOL_NPDMTOOL="$(abspath "$NPDMTOOL")" \
M_TOOL_NPDMTOOL_SHA="$(sha256 "$NPDMTOOL")" \
M_TOOL_NACTOOL="${NACPTool:+$(abspath "$NACPTool")}" \
M_TOOL_NACTOOL_SHA="${NACPTool:+$(sha256 "$(abspath "$NACPTool")")}" \
M_TOOL_HACTOOL="${HACTOOL:+$(abspath "$HACTOOL")}" \
M_TOOL_HACTOOL_SHA="${HACTOOL:+$(sha256 "$(abspath "$HACTOOL")")}" \
M_TOOL_HACTOOL_BUILD="$HACTOOL_BUILD" \
M_VALIDATION_STATUS="$validation_status" \
M_BUILD_SECONDS="$build_seconds" \
M_HBP_SECONDS="$HBP_SECONDS" \
M_INSTALL_HINT="$install_hint" \
python3 - "$MANIFEST_NSP" "$NSP_ROOT/validation/pfs0.json" "$nca_json_path" <<'PY'
import json, os, sys

manifest_path, pfs0_path, ncas_path = sys.argv[1], sys.argv[2], sys.argv[3]
e = os.environ

def int_env(name, default=0):
    try:
        return int(e.get(name, "") or default)
    except ValueError:
        return default

def str_or_none(name):
    v = e.get(name, "")
    return v if v else None

pfs0 = json.load(open(pfs0_path, encoding="utf-8"))
ncas = json.load(open(ncas_path, encoding="utf-8"))["ncas"]
hactool = str_or_none("M_TOOL_HACTOOL")
nacptool = str_or_none("M_TOOL_NACTOOL")

manifest = {
    "schema": e["M_SCHEMA"],
    "status": "complete",
    "generatedAt": e["M_GENERATED_AT"],
    "version": e["M_VERSION"],
    "titleId": e["M_TITLE_ID"],
    "title": e["M_TITLE"],
    "author": e["M_AUTHOR"],
    "keyGeneration": int_env("M_KEYGEN", 1),
    "keys": {
        "source": "read-only prod.keys (not copied; values never logged)",
        "namesUsed": [k for k in e.get("M_KEYS_NAMES", "").split() if k],
    },
    "content": {
        "embedded": e.get("M_CONTENT_EMBEDDED") == "true",
        "romfsRoot": "romfs:/Content" if e.get("M_CONTENT_EMBEDDED") == "true" else None,
        "files": int_env("M_CONTENT_FILES"),
        "bytes": int_env("M_CONTENT_BYTES"),
        "contentHashesJsonSha256": str_or_none("M_CONTENT_HASHES_SHA"),
        "overlaysApplied": int_env("M_OVERLAY_COUNT"),
    },
    "contentRoot": {
        "patchMode": str_or_none("M_CONTENT_ROOT_MODE"),
        "patchRoot": str_or_none("M_CONTENT_ROOT_ROOT"),
        "envVar": "STARDEWMAPI_NX_CONTENT_ROOT",
        "sdManifestMirror": "sdmc:/switch/StardewMAPI-nx/Content/ContentHashes.json",
    },
    "modData": {
        "smapiInternal": {"embedded": int_env("M_SMAPI_FILES") > 0, "romfsPath": "smapi-internal", "sdPath": "sdmc:/switch/StardewMAPI-nx/smapi-internal", "files": int_env("M_SMAPI_FILES"), "bytes": int_env("M_SMAPI_BYTES")},
        "mods": {"embedded": int_env("M_MOD_FILES") > 0, "romfsPath": "Mods", "sdPath": "sdmc:/switch/StardewMAPI-nx/Mods", "files": int_env("M_MOD_FILES"), "bytes": int_env("M_MOD_BYTES")},
    },
    "romfs": {
        "files": int_env("M_ROMFS_FILES"),
        "bytes": int_env("M_ROMFS_BYTES"),
        "icuSha256": str_or_none("M_ICU_SHA"),
        "aotConfigSha256": str_or_none("M_AOT_CONFIG_SHA"),
    },
    "nsp": {
        "path": e["M_NSP_PATH"],
        "fileName": e["M_NSP_NAME"],
        "bytes": int_env("M_NSP_BYTES"),
        "sha256": e["M_NSP_SHA"],
        "format": "PFS0 (3 NCAs: Program, Control, Meta; unsigned, no ticket, no cert)",
    },
    "pfs0": pfs0,
    "ncas": ncas,
    "inputs": {
        "linkManifestSha256": str_or_none("M_INPUT_LINK_MANIFEST_SHA"),
        "prepareManifestSha256": str_or_none("M_INPUT_PREPARE_MANIFEST_SHA"),
        "bakeManifestSha256": str_or_none("M_INPUT_BAKE_MANIFEST_SHA"),
        "elf": {"path": "StardewMAPI-nx.elf", "bytes": int_env("M_INPUT_ELF_BYTES"), "sha256": e["M_INPUT_ELF_SHA"]},
        "linkNacp": {"path": "build/StardewMAPI-nx.nacp", "bytes": int_env("M_INPUT_NACP_BYTES"), "sha256": e["M_INPUT_NACP_SHA"]},
        "controlNacpSha256": e["M_INPUT_CONTROL_NACP_SHA"],
        "icon": {"source": e["M_INPUT_ICON_SOURCE"], "sha256": e["M_INPUT_ICON_SHA"]},
    },
    "tools": {
        "hacbrewpack": {"path": e["M_TOOL_HACBREWPACK"], "version": e["M_TOOL_HACBREWPACK_VERSION"], "bytes": int_env("M_TOOL_HACBREWPACK_BYTES"), "sha256": e["M_TOOL_HACBREWPACK_SHA"]},
        "elf2nso": {"path": e["M_TOOL_ELF2NSO"], "sha256": e["M_TOOL_ELF2NSO_SHA"]},
        "npdmtool": {"path": e["M_TOOL_NPDMTOOL"], "sha256": e["M_TOOL_NPDMTOOL_SHA"]},
        "nacptool": {"path": nacptool, "sha256": str_or_none("M_TOOL_NACTOOL_SHA")} if nacptool else None,
        "hactool": {"path": hactool, "sha256": str_or_none("M_TOOL_HACTOOL_SHA"), "built": str_or_none("M_TOOL_HACTOOL_BUILD")} if hactool else None,
    },
    "validation": {
        "status": e.get("M_VALIDATION_STATUS", "skipped"),
        "pfs0Structure": "passed",
        "hactool": bool(hactool),
        "logs": "validation/" if e.get("M_VALIDATION_STATUS") == "passed" else None,
    },
    "timings": {
        "buildSeconds": int_env("M_BUILD_SECONDS"),
        "hacbrewpackSeconds": int_env("M_HBP_SECONDS"),
    },
    "installHint": e["M_INSTALL_HINT"],
    "notes": [
        "Unsigned homebrew NSP: NCA header sig1 is zero, the NPDM/ACID is self-signed by hacbrewpack; installing/launching requires ES/FS/loader signature patches (UltraNX sys-patch).",
        "Content is embedded at romfs:/Content in the Program NCA RomFS; the launcher sets STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content and mirrors Content/ContentHashes.json to sdmc:/switch/StardewMAPI-nx/Content, and the game loads Content from romfs:/Content when the linked ELF carries the GamePatcher nsp-content-root pass (stage_patch.sh --content-root romfs:/Content).",
        "smapi-internal/ and Mods/ data are embedded only when present; the launcher mirrors romfs:/smapi-internal and romfs:/Mods to sdmc:/switch/StardewMAPI-nx/smapi-internal and sdmc:/switch/StardewMAPI-nx/Mods at startup (SD files with identical bytes are skipped, missing/changed files are copied, existing SD config.json/config.user.json/SMAPI-config.json are kept, and SD files absent from the RomFS are never touched).",
        "No key material is recorded here: only key names and file hashes.",
    ],
}

if e.get("M_CONTENT_EMBEDDED") != "true":
    manifest["notes"].append("Content was not embedded (--no-content): this NSP is a structure/debug package.")

with open(manifest_path + ".tmp", "w", encoding="utf-8", newline="\n") as f:
    json.dump(manifest, f, indent=2)
    f.write("\n")
with open(manifest_path + ".tmp", encoding="utf-8") as f:
    json.load(f)
os.replace(manifest_path + ".tmp", manifest_path)
PY
PUBLISH_NSP_TMP="$OUT_DIR/.$NSP_NAME.tmp-$$"
PUBLISH_MANIFEST_TMP="$OUT_DIR/nsp-manifest.json.tmp-$$"
# Prune stale publish temporaries left behind by a hard-killed previous run.
for _stale_tmp in "$OUT_DIR"/."$NSP_NAME".tmp-* "$OUT_DIR"/nsp-manifest.json.tmp-*; do
    [[ -e "$_stale_tmp" ]] || continue
    _stale_pid="${_stale_tmp##*-}"
    if [[ "$_stale_pid" =~ ^[0-9]+$ ]] && kill -0 "$_stale_pid" 2>/dev/null; then
        continue
    fi
    rm -f "$_stale_tmp"
done
cleanup_publish_tmp() {
    rm -f "$PUBLISH_NSP_TMP" "$PUBLISH_MANIFEST_TMP" "$MANIFEST_NSP.tmp"
}
trap cleanup_publish_tmp EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
trap 'exit 129' HUP
cp -f "$MANIFEST_NSP" "$PUBLISH_MANIFEST_TMP"
python3 -c 'import json,sys; json.load(open(sys.argv[1], encoding="utf-8"))' "$PUBLISH_MANIFEST_TMP" \
    || die "manifest JSON validation failed: $PUBLISH_MANIFEST_TMP"
python3 -c 'import json,sys; json.load(open(sys.argv[1], encoding="utf-8"))' "$MANIFEST_NSP" \
    || die "manifest JSON validation failed: $MANIFEST_NSP"
cp -f "$NSP_RAW" "$PUBLISH_NSP_TMP"
mv -f "$PUBLISH_NSP_TMP" "$NSP_PATH"
[[ -s "$NSP_PATH" ]] || die "published NSP is missing or empty: $NSP_PATH"
log "Published NSP: $NSP_PATH ($nsp_bytes bytes, sha256 $nsp_sha)"
mv -f "$PUBLISH_MANIFEST_TMP" "$OUT_DIR/nsp-manifest.json"

# 9. Cleanup intermediates unless --keep-work.
if (( ! KEEP_WORK )); then
    rm -rf "$NSP_ROOT/exefs" "$NSP_ROOT/control" "$NSP_ROOT/romfs" "$NSP_ROOT/nca" "$NSP_ROOT/temp" "$NSP_ROOT/backup" "$NSP_ROOT/out" "$NSP_ROOT/npdm.json" "$NSP_ROOT/hacbrewpack.log" "$NSP_ROOT/nca-extract"
else
    log "Keeping NSP stage intermediates under $NSP_ROOT (--keep-work)"
fi

log "NSP stage complete: $NSP_PATH"
log "  bytes: $nsp_bytes  sha256: $nsp_sha"
log "  Content: $( (( NO_CONTENT )) && echo "not embedded" || echo "$content_files files / $content_bytes bytes" )  RomFS: $romfs_files files / $romfs_bytes bytes"
log "  validation: $validation_status  build: ${build_seconds}s (hacbrewpack ${HBP_SECONDS}s)"
log "  manifest: $OUT_DIR/nsp-manifest.json"
log "Install: $install_hint"
