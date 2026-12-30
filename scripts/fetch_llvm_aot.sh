#!/usr/bin/env bash
# fetch_llvm_aot.sh - fetch and verify the pinned LLVM-enabled Mono AOT compiler
# component (mono-aot-cross + opt + llc + libc++ runtime) for opt-in LLVM AOT.
#
# NOTE: the default Release mono-nx SDK (stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 /
# mono-nx-sdk-net10-linux-x64-release.tar.gz, docs/research/dotnet10-status.md; legacy
# stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023 /
# mono-nx-sdk-linux-x64-release.zip, docs/research/mono-sdk-release.md) already bundles an
# LLVM 19-enabled mono-aot-cross with opt/llc/libc++.so.1/libc++abi.so.1 in its
# cross-compiler directory, and `stage_aot.sh --llvm` uses that bundled compiler
# automatically. This script is only needed for the legacy rel-3 Debug SDK
# (stardewmapi-nx-toolchain:20260219-rel3), whose mono-aot-cross has no LLVM backend.
#
# The component is extracted from the terrabuilder-nx prebuilt toolchain bundle
# (toolchain-2026-11-01): only toolchain/aot-compiler/* and toolchain/notices/*
# are unpacked (the rest of the 1.5 GB toolchain is not). Every extracted file
# is SHA-256 verified against the values recorded in the bundle manifest; the
# 287 MB archive is cached under <workdir>/.cache/llvm-aot/ and nothing is
# committed to the repository.
#
# Installed layout (default <workdir>/toolchain/llvm-aot-compiler/):
#   mono-aot-cross  opt  llc  libc++.so.1  libc++abi.so.1
#   notices/THIRD_PARTY_NOTICES.md  notices/licenses/{LLVM-LICENSE.txt,dotnet-runtime-LICENSE.txt,...}
#   llvm-aot-compiler.json   (provenance stamp: bundle URL/SHA-256, component
#                             digest, per-file SHA-256, tool versions)
#
# Licensing: the binaries are built from dotnet/runtime (MIT) and LLVM 19
# (Apache-2.0 WITH LLVM-exception); the bundle's notice/license texts are
# installed next to them. The terrabuilder-nx repository itself publishes no
# license; see docs/research/mono-llvm-aot.md (a clean-room from-source build
# of the same component is documented there for shipping toolchains).
#
# Usage (inside the toolchain image, or any Linux host with curl+tar+xz):
#   /repo/scripts/fetch_llvm_aot.sh --workdir /workdir
#   /repo/scripts/fetch_llvm_aot.sh --workdir /workdir --archive /path/to/terrabuilder-toolchain-2026-11-01.tar.xz
#
# Its output directory is what `scripts/stage_aot.sh --llvm` uses by default for
# the legacy rel-3 Debug SDK (the Release SDK prefers its own bundled LLVM
# compiler); override with --out DIR or AOT_LLVM_DIR.

set -euo pipefail

STARDEWMAPI_NX_LOG_TAG="fetch_llvm_aot"
# shellcheck source=common.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

# Keep in sync with docs/research/mono-llvm-aot.md §3A and the release asset
# https://github.com/JohnUzoka/terrabuilder-nx/releases/tag/toolchain-2026-11-01.
LLVM_AOT_BUNDLE_URL_DEFAULT="https://github.com/JohnUzoka/terrabuilder-nx/releases/download/toolchain-2026-11-01/terrabuilder-toolchain-2026-11-01.tar.xz"
LLVM_AOT_BUNDLE_SHA256_DEFAULT="952ef74b0e346e635c10bf58dde64ab66235eeb78ce1dc670d06dfc749802a87"
LLVM_AOT_BUNDLE_BYTES_DEFAULT="287313340"
LLVM_AOT_BUNDLE_ARCHIVE_NAME="terrabuilder-toolchain-2026-11-01.tar.xz"
LLVM_AOT_COMPONENT_DIGEST_DEFAULT="5331a8bce8aa60b4c5a3b76bd8b45d28d9353045d666fa005f53a3ee252c5d5a"
LLVM_AOT_COMPONENT_BYTES_DEFAULT="141351456"
# name|bytes|sha256 (values from the bundle manifest aot-compiler component)
LLVM_AOT_COMPONENT_FILES=(
    "mono-aot-cross|18565352|0c8cb50d7bba1aa9cd6caa06ea8643a11c3b1cbeca390996073385c5c1bdf97f"
    "opt|60531280|ac8785bb358d424dd181050bbffcae34e73bcacdd849737b59c032c35439597a"
    "llc|60548136|7c4173be37b39f1dc2caea6494e64297ff8164708c04e5cb5d97590c5fa94abb"
    "libc++.so.1|1401400|9233ff02fd30aba191b9a936eeb351d78682616fce2db29c08bbd1c3a581ca9c"
    "libc++abi.so.1|305288|80bef63649f325c706768ecf9f29598429c712721b58c990117e86c826dbe534"
)

usage() {
    cat <<'EOF'
Usage: scripts/fetch_llvm_aot.sh [options]

Downloads the pinned terrabuilder-nx toolchain bundle (cached under the workdir),
verifies its SHA-256 and extracts+verifies the LLVM-enabled Mono AOT compiler
component (mono-aot-cross, opt, llc, libc++.so.1, libc++abi.so.1 + notices).

Options:
  --workdir PATH     Work/cache root (default: $STARDEWMAPI_NX_WORKDIR or
                     ~/.cache/stardewmapi-nx). Archive cache:
                     <workdir>/.cache/llvm-aot/<bundle>.tar.xz
  --out DIR          Install directory (default: <workdir>/toolchain/llvm-aot-compiler)
  --archive FILE     Use an existing local copy of the pinned bundle instead of
                     downloading it (still SHA-256 verified)
  --check            Only verify an existing installation / archive; do not
                     download or extract
  --force            Re-extract even when a verified installation exists
  --dry-run          Print what would be done and exit
  -h, --help         Show this help

Environment:
  STARDEWMAPI_NX_WORKDIR, STARDEWMAPI_NX_TOOLCHAIN_DIR,
  AOT_LLVM_DIR (default install directory when --out is omitted),
  AOT_LLVM_BUNDLE_URL, AOT_LLVM_BUNDLE_SHA256 (mirror overrides; the defaults
  are the pinned upstream asset)

Exit status:
  0  installed/verified
  1  verification failure or bad archive
  3  required host tools (curl/tar/xz/python3) missing
EOF
}

WORKDIR=""
OUT_DIR=""
ARCHIVE_ARG=""
FORCE=0
CHECK_ONLY=0
DRY_RUN=0
while [[ $# -gt 0 ]]; do
    case "$1" in
        --workdir)
            [[ $# -ge 2 ]] || die "--workdir requires a path"
            WORKDIR="$2"; shift 2 ;;
        --workdir=*)
            WORKDIR="${1#*=}"; shift ;;
        --out)
            [[ $# -ge 2 ]] || die "--out requires a path"
            OUT_DIR="$2"; shift 2 ;;
        --out=*)
            OUT_DIR="${1#*=}"; shift ;;
        --archive)
            [[ $# -ge 2 ]] || die "--archive requires a path"
            ARCHIVE_ARG="$2"; shift 2 ;;
        --archive=*)
            ARCHIVE_ARG="${1#*=}"; shift ;;
        --check)
            CHECK_ONLY=1; shift ;;
        --force)
            FORCE=1; shift ;;
        --dry-run)
            DRY_RUN=1; shift ;;
        -h|--help)
            usage; exit 0 ;;
        *)
            usage >&2
            die "unknown argument: $1" ;;
    esac
done

WORKDIR="$(resolve_workdir "$WORKDIR")"
ensure_outside_repo "$WORKDIR" "work directory" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO
if [[ -n "$OUT_DIR" ]]; then
    OUT_DIR="$(abspath "$OUT_DIR")"
elif [[ -n "${AOT_LLVM_DIR:-}" ]]; then
    OUT_DIR="$(abspath "$AOT_LLVM_DIR")"
else
    OUT_DIR="$(toolchain_dir_for "$WORKDIR")/llvm-aot-compiler"
fi
ensure_outside_repo "$OUT_DIR" "LLVM AOT compiler directory" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO
CACHE_DIR="$WORKDIR/.cache/llvm-aot"
if [[ -n "$ARCHIVE_ARG" ]]; then
    ARCHIVE="$(abspath "$ARCHIVE_ARG")"
else
    ARCHIVE="$CACHE_DIR/$LLVM_AOT_BUNDLE_ARCHIVE_NAME"
fi
BUNDLE_URL="${AOT_LLVM_BUNDLE_URL:-$LLVM_AOT_BUNDLE_URL_DEFAULT}"
BUNDLE_SHA256="${AOT_LLVM_BUNDLE_SHA256:-$LLVM_AOT_BUNDLE_SHA256_DEFAULT}"

# Prints the missing/wrong file descriptions; returns 0 when the installation
# at $1 has all five component files with the pinned SHA-256 values.
verify_component_dir() {
    local _dir="$1" _spec _name _bytes _sha _path _have_bytes _have_sha _bad=0
    for _spec in "${LLVM_AOT_COMPONENT_FILES[@]}"; do
        IFS='|' read -r _name _bytes _sha <<< "$_spec"
        _path="$_dir/$_name"
        if [[ ! -f "$_path" ]]; then
            echo "missing $_name"
            _bad=1
            continue
        fi
        _have_bytes="$(file_size "$_path")"
        if [[ "$_have_bytes" != "$_bytes" ]]; then
            echo "size mismatch $_name: $_have_bytes != $_bytes"
            _bad=1
            continue
        fi
        _have_sha="$(sha256 "$_path")"
        if [[ "$_have_sha" != "$_sha" ]]; then
            echo "sha256 mismatch $_name: $_have_sha != $_sha"
            _bad=1
        fi
    done
    return "$_bad"
}

verify_archive() {
    local _file="$1" _bytes _sha
    [[ -f "$_file" ]] || return 1
    _bytes="$(file_size "$_file")"
    if [[ "$_bytes" != "$LLVM_AOT_BUNDLE_BYTES_DEFAULT" ]]; then
        warn "bundle archive size mismatch: $_file has $_bytes bytes, expected $LLVM_AOT_BUNDLE_BYTES_DEFAULT"
        return 1
    fi
    _sha="$(sha256 "$_file")"
    if [[ "$_sha" != "$BUNDLE_SHA256" ]]; then
        warn "bundle archive SHA-256 mismatch: $_file has $_sha, expected $BUNDLE_SHA256"
        return 1
    fi
    return 0
}

if [[ "$CHECK_ONLY" == "1" ]]; then
    if [[ -d "$OUT_DIR" ]] && _verify_msg="$(verify_component_dir "$OUT_DIR" 2>&1)"; then
        log "LLVM AOT compiler present and verified: $OUT_DIR"
        exit 0
    fi
    error "LLVM AOT compiler not installed/verified at $OUT_DIR: ${_verify_msg:-not found}"
    log "Run scripts/fetch_llvm_aot.sh --workdir $WORKDIR"
    exit 1
fi

if [[ "$FORCE" != "1" && -d "$OUT_DIR" ]]; then
    if _verify_msg="$(verify_component_dir "$OUT_DIR" 2>&1)"; then
        log "LLVM AOT compiler already present and verified: $OUT_DIR"
        exit 0
    fi
    log "existing $OUT_DIR is incomplete or stale ($_verify_msg); reinstalling"
fi

for _tool in tar xz python3; do
    if ! command -v "$_tool" >/dev/null 2>&1; then
        error "required tool '$_tool' not found in PATH"
        exit 3
    fi
done

if [[ "$DRY_RUN" == "1" ]]; then
    log "dry-run: workdir=$WORKDIR out=$OUT_DIR archive=$ARCHIVE url=$BUNDLE_URL sha256=$BUNDLE_SHA256"
    log "dry-run: would verify/cache the bundle archive, extract toolchain/aot-compiler + toolchain/notices, verify 5 component files + run '"'"'mono-aot-cross --version'"'"' (expect LLVM: yes)"
    exit 0
fi

# 1. Obtain the bundle archive (cache or --archive), always SHA-256 verified.
if [[ -f "$ARCHIVE" ]] && verify_archive "$ARCHIVE"; then
    log "bundle archive cached and verified: $ARCHIVE ($(file_size "$ARCHIVE") bytes, sha256 $BUNDLE_SHA256)"
else
    if [[ -n "$ARCHIVE_ARG" ]]; then
        error "local bundle archive failed verification: $ARCHIVE"
        exit 1
    fi
    if ! command -v curl >/dev/null 2>&1; then
        error "required tool 'curl' not found in PATH (needed to download $BUNDLE_URL)"
        exit 3
    fi
    rm -f "$ARCHIVE" "$ARCHIVE.part"
    mkdir -p "$CACHE_DIR"
    log "downloading bundle archive (287 MB): $BUNDLE_URL"
    if ! curl -fsSL --retry 3 --retry-delay 2 -o "$ARCHIVE.part" "$BUNDLE_URL"; then
        rm -f "$ARCHIVE.part"
        error "download failed: $BUNDLE_URL"
        exit 1
    fi
    if ! verify_archive "$ARCHIVE.part"; then
        rm -f "$ARCHIVE.part"
        error "downloaded bundle archive failed SHA-256/size verification"
        exit 1
    fi
    mv "$ARCHIVE.part" "$ARCHIVE"
    log "bundle archive verified: $ARCHIVE ($(file_size "$ARCHIVE") bytes, sha256 $BUNDLE_SHA256)"
fi

# 2. Extract only the aot-compiler component and its notices into a staging dir.
mkdir -p "$(dirname "$OUT_DIR")"
PARTIAL="${OUT_DIR}.partial"
rm -rf "$PARTIAL"
mkdir -p "$PARTIAL"
log "extracting toolchain/aot-compiler + toolchain/notices from $ARCHIVE"
if ! tar -xJf "$ARCHIVE" -C "$PARTIAL" toolchain/aot-compiler toolchain/notices; then
    rm -rf "$PARTIAL"
    error "failed to extract toolchain/aot-compiler from $ARCHIVE"
    exit 1
fi
if [[ ! -d "$PARTIAL/toolchain/aot-compiler" || ! -d "$PARTIAL/toolchain/notices" ]]; then
    rm -rf "$PARTIAL"
    error "bundle archive does not contain toolchain/aot-compiler and toolchain/notices"
    exit 1
fi
# Flatten: <out>/{mono-aot-cross,opt,llc,libc++.so.1,libc++abi.so.1,notices/}
mv "$PARTIAL/toolchain/aot-compiler"/* "$PARTIAL/" 2>/dev/null || true
mv "$PARTIAL/toolchain/notices" "$PARTIAL/notices"
rm -rf "$PARTIAL/toolchain"

if _verify_msg="$(verify_component_dir "$PARTIAL" 2>&1)"; then
    :
else
    rm -rf "$PARTIAL"
    error "extracted component failed verification: $_verify_msg"
    exit 1
fi
chmod 0755 "$PARTIAL/mono-aot-cross" "$PARTIAL/opt" "$PARTIAL/llc"
# Component byte count (5 files only, as in the bundle manifest).
_comp_bytes=0
for _spec in "${LLVM_AOT_COMPONENT_FILES[@]}"; do
    IFS='|' read -r _name _bytes _sha <<< "$_spec"
    _comp_bytes=$(( _comp_bytes + _bytes ))
done

# 3. Verify the compiler really has LLVM enabled (and LLVM 19 opt/llc run).
_aot_version="$(LD_LIBRARY_PATH="$PARTIAL${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}" "$PARTIAL/mono-aot-cross" --version 2>&1 || true)"
if ! printf '%s\n' "$_aot_version" | grep -Eq 'LLVM:[[:space:]]+yes'; then
    rm -rf "$PARTIAL"
    error "extracted mono-aot-cross is not LLVM-enabled: $(printf '%s' "$_aot_version" | grep -E 'LLVM:' || echo '<no LLVM line>')"
    exit 1
fi
_aot_version_line="$(printf '%s\n' "$_aot_version" | head -n 1)"
_llvm_line="$(printf '%s\n' "$_aot_version" | grep -E 'LLVM:[[:space:]]' | head -n 1 | sed 's/^[[:space:]]*//')"
_opt_version="$(LD_LIBRARY_PATH="$PARTIAL${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}" "$PARTIAL/opt" --version 2>&1 | grep -m1 'LLVM version' | sed 's/^[[:space:]]*//' || true)"
_llc_version="$(LD_LIBRARY_PATH="$PARTIAL${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}" "$PARTIAL/llc" --version 2>&1 | grep -m1 'LLVM version' | sed 's/^[[:space:]]*//' || true)"
_installed_at="$(utc_now)"
_archive_sha="$BUNDLE_SHA256"
# files list for the stamp: name, bytes, sha256
_files_json=""
for _spec in "${LLVM_AOT_COMPONENT_FILES[@]}"; do
    IFS='|' read -r _name _bytes _sha <<< "$_spec"
    _entry="$(printf '    {"name": "%s", "bytes": %s, "sha256": "%s"}' "$_name" "$_bytes" "$_sha")"
    if [[ -z "$_files_json" ]]; then _files_json="$_entry"; else _files_json="$_files_json,"$'\n'"$_entry"; fi
done
cat > "$PARTIAL/llvm-aot-compiler.json" <<EOF
{
  "schema": "stardewmapi-nx.llvm-aot-compiler/1",
  "installedAt": "$_installed_at",
  "source": {
    "bundleUrl": "$(json_escape "$BUNDLE_URL")",
    "bundleSha256": "$_archive_sha",
    "bundleBytes": $LLVM_AOT_BUNDLE_BYTES_DEFAULT,
    "bundleMember": "toolchain/aot-compiler",
    "componentDigest": "$LLVM_AOT_COMPONENT_DIGEST_DEFAULT",
    "componentBytes": $_comp_bytes
  },
  "compiler": {
    "monoAotCrossVersion": "$(json_escape "$_aot_version_line")",
    "llvmLine": "$(json_escape "$_llvm_line")",
    "optVersion": "$(json_escape "$_opt_version")",
    "llcVersion": "$(json_escape "$_llc_version")"
  },
  "files": [
$_files_json
  ],
  "notices": ["notices/THIRD_PARTY_NOTICES.md", "notices/licenses/LLVM-LICENSE.txt", "notices/licenses/dotnet-runtime-LICENSE.txt"]
}
EOF

# 4. Swap into place.
OLD="${OUT_DIR}.old"
rm -rf "$OLD"
if [[ -d "$OUT_DIR" ]]; then
    mv "$OUT_DIR" "$OLD"
fi
mv "$PARTIAL" "$OUT_DIR"
rm -rf "$OLD"

log "installed LLVM AOT compiler: $OUT_DIR"
log "  mono-aot-cross: $_aot_version_line ($_llvm_line)"
log "  opt/llc: ${_opt_version:-?} / ${_llc_version:-?}"
log "  files: 5 ($_comp_bytes bytes) + notices/ + llvm-aot-compiler.json (source bundle sha256 $BUNDLE_SHA256)"
log "use with: scripts/stage_aot.sh --workdir $WORKDIR --llvm [--llvm-aot-dir $OUT_DIR]"
