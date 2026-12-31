#!/usr/bin/env bash
# Shared helpers for the StardewMAPI-nx build scripts.
#
# Source this file from a stage script; do not execute it directly. It does not
# change the caller's shell options (stage scripts set `set -euo pipefail`).
#
# shellcheck shell=bash

if [[ "${BASH_SOURCE[0]}" == "$0" ]]; then
    echo "scripts/common.sh is a helper library; source it from a stage script." >&2
    exit 2
fi

STARDEWMAPI_NX_COMMON_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
STARDEWMAPI_NX_SCRIPTS_DIR="$STARDEWMAPI_NX_COMMON_DIR"
STARDEWMAPI_NX_REPO_ROOT="${STARDEWMAPI_NX_REPO_ROOT:-$(cd "$STARDEWMAPI_NX_COMMON_DIR/.." && pwd)}"
export STARDEWMAPI_NX_REPO_ROOT STARDEWMAPI_NX_SCRIPTS_DIR

# Keep these pins in sync with scripts/docker/Containerfile.toolchain (base image),
# scripts/docker/Containerfile.release-sdk-net10 (default .NET 10 Release SDK overlay),
# scripts/docker/Containerfile.release-sdk (legacy v9.0.23 Release SDK overlay) and
# docs/research/mono-sdk-release.md / docs/research/dotnet10-status.md.
STARDEWMAPI_NX_DEVKITPRO_IMAGE_DEFAULT="docker.io/devkitpro/devkita64:20260219@sha256:1fc388c3a0d34bd2045a6dadcb1020e069d5f876a187fd705de14b4440c00282"
# Default toolchain image: .NET 10 LTS Release mono-nx SDK (sdk-release-net10).
STARDEWMAPI_NX_TOOLCHAIN_IMAGE_DEFAULT="stardewmapi-nx-toolchain:20260219-rel3-sdk-net10"
# Base image that the Release SDK overlays derive from (REL-3 Debug mono-nx SDK).
STARDEWMAPI_NX_TOOLCHAIN_BASE_IMAGE_DEFAULT="stardewmapi-nx-toolchain:20260219-rel3"
# Default Release mono-nx SDK: .NET 10 LTS v10.0.16 + libnx-net10 port + LLVM 19 AOT compiler,
# Release BCL/runtime (docs/research/dotnet10-status.md, docs/research/mono-dotnet10-port.md).
# Built from DreadLord025/dotnet_runtime libnx-net10 @ 3d5179750 (tag sdk-release-net10),
# packaged by DreadLord025/mono-nx tag sdk-release-net10 @ 675bcfb6.
# Published as the DreadLord025/mono-nx "sdk-release-net10" release asset (tar.gz, 127,659,627 B,
# verification 2026-12-22). scripts/docker/build_release_sdk_image.sh uses a local archive when
# present (<repo>/../mono-nx-sdk-release/<archive>, --sdk-zip or MONO_NX_SDK_RELEASE_ZIP) and
# otherwise downloads this URL (override with STARDEWMAPI_NX_MONO_NX_SDK_URL or --sdk-url).
# The legacy rel-3 Debug SDK
# (https://github.com/exelix11/mono-nx/releases/download/rel-3/mono-nx-sdk-linux-x64.zip,
# SHA-256 3248d136503e50af337b0ba373771d471fb48a85bf777b5010e570f47de2c098) stays supported via --sdk.
STARDEWMAPI_NX_MONO_NX_SDK_URL_DEFAULT="https://github.com/DreadLord025/mono-nx/releases/download/sdk-release-net10/mono-nx-sdk-net10-linux-x64-release.tar.gz"
STARDEWMAPI_NX_MONO_NX_SDK_SHA256_DEFAULT="b38c0abfaf1c79211c74188ccee32bc3ba4596a8c949c25c44c10c1257f24830"
STARDEWMAPI_NX_MONO_NX_SDK_ZIP_DEFAULT="mono-nx-sdk-net10-linux-x64-release.tar.gz"
# Aliases for the .NET 10 LTS constants (kept for callers that use the _NET10_ names).
STARDEWMAPI_NX_TOOLCHAIN_NET10_IMAGE_DEFAULT="$STARDEWMAPI_NX_TOOLCHAIN_IMAGE_DEFAULT"
STARDEWMAPI_NX_MONO_NX_SDK_NET10_URL_DEFAULT="$STARDEWMAPI_NX_MONO_NX_SDK_URL_DEFAULT"
STARDEWMAPI_NX_MONO_NX_SDK_NET10_SHA256_DEFAULT="$STARDEWMAPI_NX_MONO_NX_SDK_SHA256_DEFAULT"
STARDEWMAPI_NX_MONO_NX_SDK_NET10_ARCHIVE_DEFAULT="$STARDEWMAPI_NX_MONO_NX_SDK_ZIP_DEFAULT"
# Legacy v9.0.23 (.NET 9) Release SDK, opt-in only:
#   scripts/docker/build_release_sdk_image.sh --release v9023
# builds STARDEWMAPI_NX_TOOLCHAIN_V9023_IMAGE_DEFAULT from Containerfile.release-sdk.
# Legacy v9.0.23 servicing rebase + terrabuilder-nx runtime fixes + LLVM 19 AOT compiler,
# Release BCL/runtime (docs/research/mono-sdk-release.md). Built from DreadLord025/mono-nx
# foundation-proto @ 1592bdd + dotnet_runtime libnx-v9.0.23 @ 4ccf7cb0d (tag sdk-release-v9023).
# Published as the DreadLord025/mono-nx "sdk-release-v9023" release asset (verified 2026-12-21).
STARDEWMAPI_NX_TOOLCHAIN_V9023_IMAGE_DEFAULT="stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023"
STARDEWMAPI_NX_MONO_NX_SDK_V9023_URL_DEFAULT="https://github.com/DreadLord025/mono-nx/releases/download/sdk-release-v9023/mono-nx-sdk-linux-x64-release.zip"
STARDEWMAPI_NX_MONO_NX_SDK_V9023_SHA256_DEFAULT="e195962ae57bb8e2f69b272b33805430e3a9b691d1f56948681d1ef60553ca26"
STARDEWMAPI_NX_MONO_NX_SDK_V9023_ARCHIVE_DEFAULT="mono-nx-sdk-linux-x64-release.zip"

# Default cache/work directory on Linux, WSL and Git Bash. The CLI and wrappers
# may override this with --workdir or STARDEWMAPI_NX_WORKDIR.
: "${STARDEWMAPI_NX_WORKDIR:=${XDG_CACHE_HOME:-$HOME/.cache}/stardewmapi-nx}"

_stardewmapi_nx_tag() {
    local tag="${STARDEWMAPI_NX_LOG_TAG:-}"
    if [[ -z "$tag" ]]; then
        tag="$(basename "${BASH_SOURCE[2]:-${BASH_SOURCE[1]:-$0}}" 2>/dev/null || true)"
        tag="${tag%.sh}"
        tag="${tag:-stardewmapi-nx}"
    fi
    printf '%s' "$tag"
}

log() {
    printf '[%s] %s\n' "$(_stardewmapi_nx_tag)" "$*"
}

warn() {
    printf '[%s] WARN: %s\n' "$(_stardewmapi_nx_tag)" "$*" >&2
}

error() {
    printf '[%s] ERROR: %s\n' "$(_stardewmapi_nx_tag)" "$*" >&2
}

die() {
    error "$*"
    exit 1
}

# require <command> [hint]
require() {
    local cmd="${1:?require: command name required}"
    shift || true
    if ! command -v "$cmd" >/dev/null 2>&1; then
        if [[ -n "${1:-}" ]]; then
            die "required command '$cmd' was not found. $1"
        else
            die "required command '$cmd' was not found in PATH"
        fi
    fi
}

require_file() {
    local path="${1:?require_file: path required}"
    [[ -f "$path" ]] || die "${2:-required file is missing}: $path"
}

require_dir() {
    local path="${1:?require_dir: path required}"
    [[ -d "$path" ]] || die "${2:-required directory is missing}: $path"
}

# sha256 <file> -> lowercase hex digest on stdout.
sha256() {
    local file="${1:?sha256: file path required}"
    [[ -f "$file" ]] || die "sha256: file not found: $file"
    # </dev/null: Git Bash/MSYS2 coreutils sha256sum calls _setmode(stdin) and fails with
    # "Bad file descriptor" when the parent process (GUI/spawned CLI) has no valid stdin.
    if command -v sha256sum >/dev/null 2>&1; then
        sha256sum -- "$file" < /dev/null | awk '{print $1}'
    elif command -v shasum >/dev/null 2>&1; then
        shasum -a 256 -- "$file" < /dev/null | awk '{print $1}'
    elif command -v openssl >/dev/null 2>&1; then
        openssl dgst -sha256 -- "$file" < /dev/null | sed 's/^.*= //'
    else
        die "sha256: none of sha256sum, shasum or openssl is available"
    fi
}

# sha256_stdin -> lowercase hex digest of stdin.
sha256_stdin() {
    if command -v sha256sum >/dev/null 2>&1; then
        sha256sum | awk '{print $1}'
    elif command -v shasum >/dev/null 2>&1; then
        cat | shasum -a 256 | awk '{print $1}'
    elif command -v openssl >/dev/null 2>&1; then
        cat | openssl dgst -sha256 | sed 's/^.*= //'
    else
        die "sha256_stdin: none of sha256sum, shasum or openssl is available"
    fi
}

# tree_fingerprint <dir> [top] -> SHA-256 over sorted "relative<TAB>size<TAB>mtime" lines.
# "top" restricts the fingerprint to top-level *.dll/*.json/*.exe/*.config files.
# Mirrors BuildOrchestrator.ComputeTreeFingerprint in the CLI (prepare freshness check).
tree_fingerprint() {
    local dir="${1:?tree_fingerprint: directory required}"
    local mode="${2:-tree}"
    if [[ ! -d "$dir" ]]; then
        printf 'none'
        return 0
    fi
    if command -v python3 >/dev/null 2>&1; then
        python3 - "$dir" "$mode" <<'PY'
import hashlib
import os
import sys

root = sys.argv[1].rstrip("/\\") or sys.argv[1]
mode = sys.argv[2]
lines = []
if mode == "top":
    try:
        names = os.listdir(root)
    except OSError:
        names = []
    for name in names:
        full = os.path.join(root, name)
        if not os.path.isfile(full):
            continue
        if not name.lower().endswith((".dll", ".json", ".exe", ".config")):
            continue
        try:
            st = os.stat(full)
        except OSError:
            continue
        lines.append("%s\t%d\t%d" % (name, st.st_size, int(st.st_mtime)))
else:
    for cur, dirs, files in os.walk(root, followlinks=False):
        dirs[:] = sorted(d for d in dirs if not os.path.islink(os.path.join(cur, d)))
        for name in files:
            full = os.path.join(cur, name)
            rel = os.path.relpath(full, root).replace("\\", "/")
            try:
                st = os.stat(full)
            except OSError:
                continue
            lines.append("%s\t%d\t%d" % (rel, st.st_size, int(st.st_mtime)))
lines.sort()
digest = hashlib.sha256()
for line in lines:
    digest.update((line + "\n").encode("utf-8", "surrogateescape"))
sys.stdout.write(digest.hexdigest())
PY
        return 0
    fi

    local listing
    if [[ "$mode" == "top" ]]; then
        listing="$(cd "$dir" && for f in *.dll *.json *.exe *.config; do
            [[ -f "$f" ]] || continue
            printf '%s\n' "$f"
        done | LC_ALL=C sort)"
    else
        listing="$(cd "$dir" && find . -type f -print 2>/dev/null | sed 's|^\./||' | LC_ALL=C sort)"
    fi
    local out="" rel full size mtime
    while IFS= read -r rel; do
        [[ -n "$rel" ]] || continue
        full="$dir/$rel"
        size="$(stat -c %s -- "$full" 2>/dev/null || wc -c < "$full" | tr -d ' ')"
        mtime="$(stat -c %Y -- "$full" 2>/dev/null || stat -f %m -- "$full" 2>/dev/null || printf '0')"
        out="${out}${rel}"$'\t'"${size}"$'\t'"${mtime}"$'\n'
    done <<< "$listing"
    printf '%s' "$out" | sha256_stdin
}

# resolve_container_engine -> container engine executable: DOCKER > STARDEWMAPI_NX_ENGINE > docker.
resolve_container_engine() {
    if [[ -n "${DOCKER:-}" ]]; then
        printf '%s\n' "${DOCKER}"
    elif [[ -n "${STARDEWMAPI_NX_ENGINE:-}" ]]; then
        printf '%s\n' "${STARDEWMAPI_NX_ENGINE}"
    else
        printf '%s\n' "docker"
    fi
}

# Normalize a path into the host's canonical namespace. On MSYS/Git Bash native
# Windows paths (C:/...) and POSIX paths (/c/...) must compare identically.
abspath() {
    local p="${1:?abspath: path required}"
    if command -v cygpath >/dev/null 2>&1; then
        if cygpath -m -- "$p" >/dev/null 2>&1; then
            cygpath -m -- "$p"
            return 0
        fi
    fi
    if command -v realpath >/dev/null 2>&1 && realpath -m -- "$p" >/dev/null 2>&1; then
        realpath -m -- "$p"
    elif command -v python3 >/dev/null 2>&1; then
        python3 - "$p" <<'PY'
import os
import sys

print(os.path.realpath(os.path.abspath(os.path.expanduser(sys.argv[1]))))
PY
    else
        case "$p" in
            /*) printf '%s\n' "$p" ;;
            *) printf '%s/%s\n' "$(pwd)" "$p" ;;
        esac
    fi
}

# path_is_within <child> <parent> -> true when child is parent or below it.
path_is_within() {
    local child parent
    child="$(abspath "$1")"
    parent="$(abspath "$2")"
    # Case-insensitive comparison on Windows/macOS where the filesystem is usually so.
    if [[ "$(uname -s 2>/dev/null || true)" == MINGW* || "$(uname -s 2>/dev/null || true)" == MSYS* || "$(uname -s 2>/dev/null || true)" == CYGWIN* || "$(uname -s 2>/dev/null || true)" == Darwin ]]; then
        local child_lc parent_lc
        child_lc="$(printf '%s' "$child" | tr '[:upper:]' '[:lower:]')"
        parent_lc="$(printf '%s' "$parent" | tr '[:upper:]' '[:lower:]')"
        [[ "$child_lc" == "$parent_lc" || "$child_lc" == "$parent_lc/"* ]]
        return
    fi
    [[ "$child" == "$parent" || "$child" == "$parent/"* ]]
}

# Refuse to write game-derived output inside the source repository unless the
# caller opts in explicitly. Keeps proprietary Content/assemblies out of git.
ensure_outside_repo() {
    local path="$1"
    local label="${2:-output path}"
    local allow_var="${3:-STARDEWMAPI_NX_ALLOW_REPO_OUTPUT}"
    if [[ "${!allow_var:-0}" == "1" ]]; then
        return 0
    fi
    if path_is_within "$path" "$STARDEWMAPI_NX_REPO_ROOT"; then
        die "$label is inside the repository ($path). Game-derived files must stay outside the repo; choose a path under the work directory or set $allow_var=1 intentionally."
    fi
}

file_size() {
    local file="${1:?file_size: file required}"
    [[ -f "$file" ]] || die "file_size: file not found: $file"
    stat -c %s -- "$file" 2>/dev/null || wc -c < "$file" | tr -d ' '
}

dir_file_count() {
    local dir="${1:?dir_file_count: directory required}"
    [[ -d "$dir" ]] || { printf '0\n'; return 0; }
    find "$dir" -type f -print 2>/dev/null | wc -l | tr -d ' '
}

dir_byte_count() {
    local dir="${1:?dir_byte_count: directory required}"
    [[ -d "$dir" ]] || { printf '0\n'; return 0; }
    if find "$dir" -type f -printf '' >/dev/null 2>&1; then
        find "$dir" -type f -printf '%s\n' 2>/dev/null | awk '{ total += $1 } END { printf "%.0f\n", total + 0 }'
    else
        du -sk "$dir" 2>/dev/null | awk '{ print $1 * 1024 }'
    fi
}

utc_now() {
    date -u +%Y-%m-%dT%H:%M:%SZ
}

# Print the offset of an NRO0 magic (16 is the standard elf2nro/NroStart layout;
# 0 is tolerated for compatibility with the early in-repo packaging prototype),
# or return 1 when the file does not look like an NRO.
detect_nro_magic_offset() {
    local file="${1:?detect_nro_magic_offset: file required}"
    [[ -f "$file" ]] || return 1
    local magic
    magic="$(dd if="$file" bs=1 skip=16 count=4 2>/dev/null | tr -d '\0' || true)"
    if [[ "$magic" == "NRO0" ]]; then
        printf '16'
        return 0
    fi
    magic="$(dd if="$file" bs=1 count=4 2>/dev/null | tr -d '\0' || true)"
    if [[ "$magic" == "NRO0" ]]; then
        printf '0'
        return 0
    fi
    return 1
}

# Escape a string for embedding between double quotes in generated JSON.
json_escape() {
    local s="${1-}"
    s="${s//\\/\\\\}"
    s="${s//\"/\\\"}"
    s="${s//$'\n'/\\n}"
    s="${s//$'\r'/\\r}"
    s="${s//$'\t'/\\t}"
    printf '%s' "$s"
}

# safe_version <version> -> NSP/package filename-safe version string. Mirrors
# NspSupport.SafeVersion in the CLI (ASCII letters/digits/._- kept, any other UTF-16
# code unit replaced by '_', so non-BMP characters produce two underscores).
safe_version() {
    local version="${1-}"
    if command -v python3 >/dev/null 2>&1; then
        python3 -c 'import sys
s = sys.argv[1]
out = []
for ch in s:
    o = ord(ch)
    if o > 0xFFFF:
        out.append("__")
    elif o < 128 and (chr(o).isalnum() or ch in "._-"):
        out.append(ch)
    else:
        out.append("_")
sys.stdout.write("".join(out))' "$version"
    else
        printf '%s' "$version" | LC_ALL=C sed 's/[^A-Za-z0-9._-]/_/g'
    fi
}

# manifest_file_in <dir> -> prints the first case-insensitive manifest.json file in <dir>.
manifest_file_in() {
    local dir="${1:?manifest_file_in: directory required}"
    find "$dir" -maxdepth 1 -type f -iname 'manifest.json' -print -quit 2>/dev/null || true
}

# Work-directory layout helpers. All stage directories live under
# $STARDEWMAPI_NX_WORKDIR/build unless STARDEWMAPI_NX_BUILD_DIR overrides it.
resolve_workdir() {
    local wd="${1:-${STARDEWMAPI_NX_WORKDIR:-}}"
    [[ -n "$wd" ]] || die "work directory is not set; pass --workdir or set STARDEWMAPI_NX_WORKDIR"
    abspath "$wd"
}

build_dir_for() {
    local wd="$1"
    printf '%s\n' "${STARDEWMAPI_NX_BUILD_DIR:-$wd/build}"
}

stage_dir_for() {
    local wd="$1"
    local stage="$2"
    printf '%s\n' "$(build_dir_for "$wd")/$stage"
}

toolchain_dir_for() {
    local wd="$1"
    printf '%s\n' "${STARDEWMAPI_NX_TOOLCHAIN_DIR:-$wd/toolchain}"
}

# Resolve the extracted mono-nx SDK. Order: MONO_NX_SDK env, explicit arg,
# <workdir>/toolchain/mono-nx-sdk, then the path baked into the toolchain image.
mono_nx_sdk_for() {
    local wd="$1"
    local explicit="${2:-}"
    if [[ -n "$explicit" ]]; then
        abspath "$explicit"
        return 0
    fi
    if [[ -n "${MONO_NX_SDK:-}" ]]; then
        abspath "$MONO_NX_SDK"
        return 0
    fi
    local local_sdk
    local_sdk="$(toolchain_dir_for "$wd")/mono-nx-sdk"
    if [[ -d "$local_sdk" ]]; then
        printf '%s\n' "$local_sdk"
        return 0
    fi
    if [[ -d /opt/mono-nx-sdk ]]; then
        printf '%s\n' "/opt/mono-nx-sdk"
        return 0
    fi
    printf '%s\n' "$local_sdk"
}

# Resolve the mono-nx SDK configuration folder: Release (.NET 10 LTS default /
# legacy v9.0.23 Release+LLVM SDKs, the default when their artifacts are present)
# or Debug (legacy rel-3 SDK). MONO_NX_CONFIG=Release|Debug overrides the
# detection; unset/auto detects.
mono_nx_sdk_config_for() {
    local sdk="${1:?mono_nx_sdk_config_for: SDK dir required}"
    local cfg="${MONO_NX_CONFIG:-}"
    case "$cfg" in
        ""|auto) ;;
        Release|Debug)
            printf '%s\n' "$cfg"
            return 0
            ;;
        *)
            printf 'mono_nx_sdk_config_for: invalid MONO_NX_CONFIG=%s (expected Release, Debug or auto)\n' "$cfg" >&2
            return 2
            ;;
    esac
    if { [[ -d "$sdk/dotnet_runtime/artifacts/bin/runtime/net9.0-libnx-Release-arm64" || -d "$sdk/dotnet_runtime/artifacts/bin/runtime/net10.0-libnx-Release-arm64" ]]; } && [[ -d "$sdk/dotnet_runtime/artifacts/bin/mono/libnx.arm64.Release" ]]; then
        printf 'Release\n'
    else
        printf 'Debug\n'
    fi
}

# Resolve the managed framework TFM folder of the mono-nx SDK: net10.0 (default,
# .NET 10 LTS Release SDK) when the runtime/net10.0-libnx-<cfg>-arm64 framework
# directory is present, else net9.0 (legacy v9.0.23 Release and rel-3 SDKs).
# MONO_NX_TFM=net10.0|net9.0 forces the choice (e.g. a tree with both layouts).
mono_nx_sdk_tfm_for() {
    local sdk="${1:?mono_nx_sdk_tfm_for: SDK dir required}"
    local cfg="${2:-Release}"
    case "${MONO_NX_TFM:-}" in
        net10.0|net9.0)
            printf '%s\n' "$MONO_NX_TFM"
            return 0
            ;;
        "")
            ;;
        *)
            printf 'mono_nx_sdk_tfm_for: invalid MONO_NX_TFM=%s (expected net10.0 or net9.0)\n' "$MONO_NX_TFM" >&2
            return 2
            ;;
    esac
    if [[ -d "$sdk/dotnet_runtime/artifacts/bin/runtime/net10.0-libnx-$cfg-arm64" ]]; then
        printf 'net10.0\n'
    else
        printf 'net9.0\n'
    fi
}

# Load the devkitPro environment when the caller is inside the devkitPro image
# (or has devkitPro installed). Safe under `set -u`.
source_devkit_env() {
    if [[ -f /etc/profile.d/devkit-env.sh ]]; then
        set +u
        # shellcheck disable=SC1091
        . /etc/profile.d/devkit-env.sh
        set -u
    fi
    : "${DEVKITPRO:=/opt/devkitpro}"
    export DEVKITPRO
    local dir
    for dir in "$DEVKITPRO/devkitA64/bin" "$DEVKITPRO/tools/bin"; do
        if [[ -d "$dir" ]]; then
            case ":$PATH:" in
                *":$dir:"*) ;;
                *) export PATH="$PATH:$dir" ;;
            esac
        fi
    done
}

# Trim leading/trailing whitespace from stdin/argument.
trim() {
    local s="${1-}"
    s="${s#"${s%%[![:space:]]*}"}"
    s="${s%"${s##*[![:space:]]}"}"
    printf '%s' "$s"
}
