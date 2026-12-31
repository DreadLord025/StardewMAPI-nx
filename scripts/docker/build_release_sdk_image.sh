#!/usr/bin/env bash
# build_release_sdk_image.sh - build the default StardewMAPI-nx toolchain image
# with the .NET 10 LTS Release mono-nx SDK (v10.0.16 + runtime fixes + LLVM 19 AOT).
#
# The default image is built by scripts/docker/Containerfile.release-sdk-net10:
# it derives from the base image stardewmapi-nx-toolchain:20260219-rel3
# (devkitA64 20260219 + .NET SDK 11.0.101/9.0.102 + hacbrewpack,
# scripts/docker/Containerfile.toolchain) and replaces /opt/mono-nx-sdk with the
# Release SDK tarball, verified by SHA-256.
#
# SDK archive resolution order:
#   1. --sdk-zip PATH
#   2. $MONO_NX_SDK_RELEASE_ZIP
#   3. <repo>/../mono-nx-sdk-release/<archive> (default local copy)
#   4. download from --sdk-url / $STARDEWMAPI_NX_MONO_NX_SDK_URL / the pinned URL
#      (DreadLord025/mono-nx release "sdk-release-net10" by default, or
#      "sdk-release-v9023" with --release v9023) into --download-dir
# The SHA-256 is always verified against --sha256 / $STARDEWMAPI_NX_MONO_NX_SDK_SHA256
# (default: STARDEWMAPI_NX_MONO_NX_SDK_SHA256_DEFAULT from scripts/common.sh).
#
# Usage:
#   scripts/docker/build_release_sdk_image.sh [options]
# Options:
#   --release NAME        SDK release to install: net10 (default, .NET 10 LTS
#                         v10.0.16 Release SDK, tar.gz; builds
#                         stardewmapi-nx-toolchain:20260219-rel3-sdk-net10)
#                         or v9023 (legacy .NET 9.0.23 Release SDK zip;
#                         builds stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023)
#   --sdk-zip PATH        Local mono-nx SDK archive (net10 tar.gz or v9023 zip;
#                         for --release net10 the file name may be anything)
#   --sdk-url URL         Download URL when no local archive is found
#   --sha256 HEX          Expected archive SHA-256 (default: pinned Release SDK hash)
#   --image TAG           Target image tag (default: $STARDEWMAPI_NX_TOOLCHAIN_IMAGE
#                         or ST.*_TOOLCHAIN_IMAGE_DEFAULT =
#                         :20260219-rel3-sdk-net10; for --release v9023
#                         ST.*_TOOLCHAIN_V9023_IMAGE_DEFAULT =
#                         :20260219-rel3-sdk-v9023)
#   --base-image TAG      Base image tag (default: ST.*_TOOLCHAIN_BASE_IMAGE_DEFAULT)
#   --download-dir DIR    Where a downloaded / staged archive is kept
#                         (default: $XDG_CACHE_HOME/stardewmapi-nx/downloads)
#   --no-build-base       Do not build the base image when it is missing
#   --force               Rebuild even when the target image already exists
#   --dry-run             Print the planned steps only
#   -h, --help            Show this help
#
# Env: STARDEWMAPI_NX_TOOLCHAIN_IMAGE, STARDEWMAPI_NX_TOOLCHAIN_BASE_IMAGE,
#      STARDEWMAPI_NX_MONO_NX_SDK_URL, STARDEWMAPI_NX_MONO_NX_SDK_SHA256,
#      MONO_NX_SDK_RELEASE_ZIP, STARDEWMAPI_NX_JOBS (docker build --memory? no),
#      DOCKER (docker/podman binary, default: docker)

set -euo pipefail

STARDEWMAPI_NX_LOG_TAG="build_release_sdk_image"
# shellcheck source=../common.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/common.sh"

usage() {
    sed -n '2,46p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
}

SDK_ZIP_ARG=""
SDK_URL=""
SDK_SHA256=""
IMAGE=""
BASE_IMAGE=""
DOWNLOAD_DIR=""
SDK_RELEASE="net10"
FORCE=0
DRY_RUN=0
BUILD_BASE=1

while (( $# > 0 )); do
    case "$1" in
        --release) SDK_RELEASE="${2:?--release needs a name}"; shift 2 ;;
        --release=*) SDK_RELEASE="${1#*=}"; shift ;;
        --sdk-zip) SDK_ZIP_ARG="${2:?--sdk-zip needs a path}"; shift 2 ;;
        --sdk-zip=*) SDK_ZIP_ARG="${1#*=}"; shift ;;
        --sdk-url) SDK_URL="${2:?--sdk-url needs a URL}"; shift 2 ;;
        --sdk-url=*) SDK_URL="${1#*=}"; shift ;;
        --sha256) SDK_SHA256="${2:?--sha256 needs a hex digest}"; shift 2 ;;
        --sha256=*) SDK_SHA256="${1#*=}"; shift ;;
        --image) IMAGE="${2:?--image needs a tag}"; shift 2 ;;
        --image=*) IMAGE="${1#*=}"; shift ;;
        --base-image) BASE_IMAGE="${2:?--base-image needs a tag}"; shift 2 ;;
        --base-image=*) BASE_IMAGE="${1#*=}"; shift ;;
        --download-dir) DOWNLOAD_DIR="${2:?--download-dir needs a path}"; shift 2 ;;
        --download-dir=*) DOWNLOAD_DIR="${1#*=}"; shift ;;
        --no-build-base) BUILD_BASE=0; shift ;;
        --force) FORCE=1; shift ;;
        --dry-run) DRY_RUN=1; shift ;;
        -h|--help) usage; exit 0 ;;
        *) die "unknown argument: $1 (try --help)" ;;
    esac
done

DOCKER_BIN="$(resolve_container_engine)"
if ! command -v "$DOCKER_BIN" >/dev/null 2>&1; then
    die "'$DOCKER_BIN' not found; Docker (or Podman with DOCKER=podman) is required to build the toolchain image"
fi

IMAGE="${IMAGE:-${STARDEWMAPI_NX_TOOLCHAIN_IMAGE:-}}"
BASE_IMAGE="${BASE_IMAGE:-${STARDEWMAPI_NX_TOOLCHAIN_BASE_IMAGE:-$STARDEWMAPI_NX_TOOLCHAIN_BASE_IMAGE_DEFAULT}}"
case "$SDK_RELEASE" in
    v9023|net9)
        SDK_RELEASE="v9023"
        SDK_URL="${SDK_URL:-${STARDEWMAPI_NX_MONO_NX_SDK_URL:-$STARDEWMAPI_NX_MONO_NX_SDK_V9023_URL_DEFAULT}}"
        SDK_SHA256="${SDK_SHA256:-${STARDEWMAPI_NX_MONO_NX_SDK_SHA256:-$STARDEWMAPI_NX_MONO_NX_SDK_V9023_SHA256_DEFAULT}}"
        SDK_ZIP_NAME="$STARDEWMAPI_NX_MONO_NX_SDK_V9023_ARCHIVE_DEFAULT"
        IMAGE="${IMAGE:-$STARDEWMAPI_NX_TOOLCHAIN_V9023_IMAGE_DEFAULT}"
        DOCKERFILE="$STARDEWMAPI_NX_REPO_ROOT/scripts/docker/Containerfile.release-sdk"
        VERIFY_ILLINK_TFM="net9.0"
        ;;
    net10|"")
        SDK_RELEASE="net10"
        SDK_URL="${SDK_URL:-${STARDEWMAPI_NX_MONO_NX_SDK_URL:-$STARDEWMAPI_NX_MONO_NX_SDK_NET10_URL_DEFAULT}}"
        SDK_SHA256="${SDK_SHA256:-${STARDEWMAPI_NX_MONO_NX_SDK_SHA256:-$STARDEWMAPI_NX_MONO_NX_SDK_NET10_SHA256_DEFAULT}}"
        SDK_ZIP_NAME="$STARDEWMAPI_NX_MONO_NX_SDK_NET10_ARCHIVE_DEFAULT"
        IMAGE="${IMAGE:-$STARDEWMAPI_NX_TOOLCHAIN_NET10_IMAGE_DEFAULT}"
        DOCKERFILE="$STARDEWMAPI_NX_REPO_ROOT/scripts/docker/Containerfile.release-sdk-net10"
        VERIFY_ILLINK_TFM="net10.0"
        ;;
    *)
        die "unknown --release '$SDK_RELEASE' (expected net10 or v9023)"
        ;;
esac
DOWNLOAD_DIR="${DOWNLOAD_DIR:-${XDG_CACHE_HOME:-$HOME/.cache}/stardewmapi-nx/downloads}"
BASE_DOCKERFILE="$STARDEWMAPI_NX_REPO_ROOT/scripts/docker/Containerfile.toolchain"

# Docker Desktop on Windows needs forward-slash host paths for -v/-f/context.
host_path() {
    if command -v cygpath >/dev/null 2>&1; then
        cygpath -m "$1"
    else
        printf '%s\n' "$1"
    fi
}

[[ "$SDK_SHA256" =~ ^[0-9a-fA-F]{64}$ ]] || die "expected SHA-256 is not a 64-digit hex digest: $SDK_SHA256"
SDK_SHA256="$(printf '%s' "$SDK_SHA256" | tr 'A-F' 'a-f')"
[[ -f "$DOCKERFILE" ]] || die "missing $DOCKERFILE"

# --- resolve the SDK zip -----------------------------------------------------
SDK_ZIP=""
if [[ -n "$SDK_ZIP_ARG" ]]; then
    [[ -f "$SDK_ZIP_ARG" ]] || die "SDK zip not found: $SDK_ZIP_ARG"
    SDK_ZIP="$(abspath "$SDK_ZIP_ARG")"
elif [[ -n "${MONO_NX_SDK_RELEASE_ZIP:-}" ]]; then
    [[ -f "$MONO_NX_SDK_RELEASE_ZIP" ]] || die "MONO_NX_SDK_RELEASE_ZIP is not a file: $MONO_NX_SDK_RELEASE_ZIP"
    SDK_ZIP="$(abspath "$MONO_NX_SDK_RELEASE_ZIP")"
else
    local_default="$(dirname "$STARDEWMAPI_NX_REPO_ROOT")/mono-nx-sdk-release/$SDK_ZIP_NAME"
    if [[ -f "$local_default" ]]; then
        SDK_ZIP="$(abspath "$local_default")"
    fi
fi

if [[ -z "$SDK_ZIP" ]]; then
    # Download (or reuse) the pinned zip. Until the fork release is published the
    # URL fails; pass --sdk-zip PATH or put the zip at <repo>/../mono-nx-sdk-release/.
    cached="$DOWNLOAD_DIR/$SDK_ZIP_NAME"
    if [[ -f "$cached" ]] && [[ "$(sha256 "$cached")" == "$SDK_SHA256" ]]; then
        SDK_ZIP="$cached"
        log "Using cached SDK zip: $SDK_ZIP"
    else
        log "SDK zip not found locally; downloading $SDK_URL"
        if (( DRY_RUN )); then
            log "dry-run: would download $SDK_URL -> $cached (SHA-256 $SDK_SHA256)"
        else
            mkdir -p "$DOWNLOAD_DIR"
            if ! curl -fsSL "$SDK_URL" -o "$cached.part"; then
                rm -f "$cached.part"
                die "could not download the Release SDK zip from $SDK_URL. Pass --sdk-zip PATH (local copy: <repo>/../mono-nx-sdk-release/$SDK_ZIP_NAME) or set MONO_NX_SDK_RELEASE_ZIP"
            fi
            mv -f "$cached.part" "$cached"
            SDK_ZIP="$cached"
        fi
    fi
fi

if [[ -n "$SDK_ZIP" ]]; then
    actual_sha="$(sha256 "$SDK_ZIP")"
    if [[ "$actual_sha" != "$SDK_SHA256" ]]; then
        die "SDK zip SHA-256 mismatch: $SDK_ZIP has $actual_sha, expected $SDK_SHA256"
    fi
    log "SDK zip: $SDK_ZIP ($(file_size "$SDK_ZIP") bytes, sha256 $actual_sha)"
fi

# --- base image --------------------------------------------------------------
base_present=0
if "$DOCKER_BIN" image inspect "$BASE_IMAGE" >/dev/null 2>&1; then
    base_present=1
fi
if (( ! base_present )); then
    if (( ! BUILD_BASE )); then
        die "base image '$BASE_IMAGE' not found and --no-build-base was given (build it: docker build --platform linux/amd64 -f \"$BASE_DOCKERFILE\" -t $BASE_IMAGE \"$STARDEWMAPI_NX_REPO_ROOT/scripts/docker\")"
    fi
    log "Base image '$BASE_IMAGE' not found; building it from $BASE_DOCKERFILE"
    if (( DRY_RUN )); then
        log "dry-run: $DOCKER_BIN build --platform linux/amd64 -f $(host_path "$BASE_DOCKERFILE") -t $BASE_IMAGE $(host_path "$STARDEWMAPI_NX_REPO_ROOT/scripts/docker")"
    else
        "$DOCKER_BIN" build --platform linux/amd64 -f "$(host_path "$BASE_DOCKERFILE")" -t "$BASE_IMAGE" "$(host_path "$STARDEWMAPI_NX_REPO_ROOT/scripts/docker")"
    fi
fi

if (( ! FORCE )) && "$DOCKER_BIN" image inspect "$IMAGE" >/dev/null 2>&1; then
    log "Image '$IMAGE' already exists (use --force to rebuild)"
    exit 0
fi

# Build context: directory containing the archive under the name the
# Containerfile COPYs. Stage a copy when the source file has another name, and
# always for net10 (Containerfile.release-sdk-net10 also needs the vendored
# shared ILLink XMLs under aot-trim/dotnet10-illink/).
context_dir=""
cleanup_context() {
    if [[ -n "$context_dir" && -d "$context_dir" ]]; then
        rm -rf "$context_dir"
    fi
}
trap cleanup_context EXIT
need_stage=1
if [[ "$SDK_RELEASE" == "v9023" && -n "$SDK_ZIP" && "$(basename "$SDK_ZIP")" == "$SDK_ZIP_NAME" ]]; then
    need_stage=0
fi
if (( need_stage )); then
    if (( DRY_RUN )); then
        log "dry-run: would stage $SDK_ZIP as $SDK_ZIP_NAME in a temporary build context"
        context_dir="<tmp>"
    elif [[ -n "$SDK_ZIP" ]]; then
        context_dir="$(mktemp -d "${TMPDIR:-/tmp}/mono-nx-sdk-ctx.XXXXXX")"
        cp -f "$SDK_ZIP" "$context_dir/$SDK_ZIP_NAME"
        if [[ "$SDK_RELEASE" == "net10" ]]; then
            mkdir -p "$context_dir/aot-trim"
            cp -R "$STARDEWMAPI_NX_REPO_ROOT/scripts/aot-trim/dotnet10-illink" "$context_dir/aot-trim/dotnet10-illink"
        fi
    fi
else
    context_dir="$(dirname "$SDK_ZIP")"
fi

build_cmd=(
    "$DOCKER_BIN" build --platform linux/amd64
    -f "$(host_path "$DOCKERFILE")"
    --build-arg "BASE_IMAGE=$BASE_IMAGE"
    --build-arg "MONO_NX_SDK_SHA256=$SDK_SHA256"
    -t "$IMAGE"
    "$(host_path "${context_dir:-<needs-sdk-zip-dir>}")"
)
if (( DRY_RUN )); then
    log "dry-run: ${build_cmd[*]}"
    exit 0
fi
[[ -n "$SDK_ZIP" ]] || die "no SDK archive resolved (pass --sdk-zip PATH)"

log "Building $IMAGE from $BASE_IMAGE + Release mono-nx SDK ($SDK_RELEASE)"
"${build_cmd[@]}"

image_id="$("$DOCKER_BIN" image inspect --format '{{.Id}}' "$IMAGE")"
log "Built $IMAGE ($image_id)"
# MSYS_NO_PATHCONV keeps Git Bash on Windows from rewriting /bin/bash and /opt/... paths.
MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' "$DOCKER_BIN" run --rm --platform linux/amd64 --entrypoint /bin/bash -e "ILLINK_TFM=$VERIFY_ILLINK_TFM" "$IMAGE" -c '
set -e
SDK=${MONO_NX_SDK:-/opt/mono-nx-sdk}
AOT="$SDK/dotnet_runtime/artifacts/bin/mono/linux.x64.Release/cross/linux-x64/libnx-arm64"
test -x "$AOT/mono-aot-cross" && test -x "$AOT/opt" && test -x "$AOT/llc"
LD_LIBRARY_PATH="$AOT" "$AOT/mono-aot-cross" --version | grep -E "Mono JIT compiler version|LLVM:"
test -f "$SDK/dotnet_runtime/artifacts/bin/Mono.Linker/Release/${ILLINK_TFM}/illink.dll"
test -f "$SDK/dotnet_runtime/artifacts/obj/mono/libnx.arm64.Release/out/lib/libmonosgen-2.0.a"
echo "Release SDK layout OK: $SDK ($ILLINK_TFM)"
' || die "image verification failed for $IMAGE"
log "done: use ${IMAGE} (or simply rerun stage scripts, it is the default)"
