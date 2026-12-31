#!/usr/bin/env bash
# build_hacbrewpack.sh - fetch and build hacbrewpack v3.05 into the workdir toolchain.
#
# Builds the pinned rlaphoenix/hacBrewPack mirror (commit
# 745b16ecfc9ce055743067d200572204cb2aac6c, source tarball SHA-256 verified)
# with the container's gcc/make and installs the binary to
# <workdir>/toolchain/hacbrewpack (default). scripts/stage_nsp.sh finds it there
# when the toolchain image does not already provide
# /opt/devkitpro/tools/bin/hacbrewpack (the updated Containerfile.toolchain
# installs the same build system-wide).
#
# hacbrewpack is GPL-2.0 (vendored mbedtls); the source tarball contains
# LICENSE and LICENSES/ (hactool ISC, switch-tools ISC). The binary is build
# tooling and is never redistributed by this repository.
#
# Run inside the toolchain image:
#   /repo/scripts/build_hacbrewpack.sh --workdir /workdir
# On a host with Docker the script re-executes itself in the toolchain image
# (repo read-only at /repo, workdir rw at /workdir) unless --no-docker is set.

set -euo pipefail

STARDEWMAPI_NX_LOG_TAG="build_hacbrewpack"
# shellcheck source=common.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

# Keep in sync with scripts/docker/Containerfile.toolchain and
# docs/research/nsp-packaging.md.
HACBREWPACK_VERSION="v3.05"
HACBREWPACK_COMMIT="745b16ecfc9ce055743067d200572204cb2aac6c"
HACBREWPACK_URL="https://github.com/rlaphoenix/hacBrewPack/archive/745b16ecfc9ce055743067d200572204cb2aac6c.tar.gz"
HACBREWPACK_SHA256="73e1d7473ec7a744f2b39425392bad6de64d725f8bbbe6671f7c5ed2d1eb6817"

usage() {
    cat <<'EOF'
Usage: scripts/build_hacbrewpack.sh [options]

Builds hacbrewpack v3.05 (pinned commit + source tarball SHA-256) and installs
the binary to <workdir>/toolchain/hacbrewpack.

Options:
  --workdir PATH        Work/cache root (default: $STARDEWMAPI_NX_WORKDIR or
                        ~/.cache/stardewmapi-nx)
  --out PATH            Output binary path (default:
                        <workdir>/toolchain/hacbrewpack)
  --source-dir PATH     Use an existing hacBrewPack source tree at commit
                        745b16ecfc9ce055743067d200572204cb2aac6c instead of
                        downloading the pinned tarball (offline builds)
  --force               Rebuild even if --out already exists
  --toolchain-image IMG Docker image used when re-executing on a host without
                        devkitPro (default: stardewmapi-nx-toolchain:20260219-rel3-sdk-net10
                        or $STARDEWMAPI_NX_TOOLCHAIN_IMAGE)
  --no-docker           Build with the local gcc/make/curl instead of
                        re-executing in the toolchain image
  --dry-run             Print what would be done and exit
  -h, --help            Show this help

Environment:
  STARDEWMAPI_NX_WORKDIR, STARDEWMAPI_NX_TOOLCHAIN_DIR,
  STARDEWMAPI_NX_TOOLCHAIN_IMAGE, STARDEWMAPI_NX_JOBS

Exit status:
  0  success (or --dry-run / already built)
  1  invalid input, download/checksum mismatch or build failure
  3  required tool (gcc, make, curl, tar, docker) not available
EOF
}

WORKDIR=""
OUT=""
OUT_SET=0
SOURCE_DIR=""
SOURCE_SET=0
FORCE=0
NO_DOCKER=0
DRY_RUN=0
TOOLCHAIN_IMAGE="${STARDEWMAPI_NX_TOOLCHAIN_IMAGE:-$STARDEWMAPI_NX_TOOLCHAIN_IMAGE_DEFAULT}"

while [[ $# -gt 0 ]]; do
    case "$1" in
        --workdir)
            [[ $# -ge 2 ]] || die "--workdir requires a path"
            WORKDIR="$2"; shift 2 ;;
        --workdir=*)
            WORKDIR="${1#*=}"; shift ;;
        --out)
            [[ $# -ge 2 ]] || die "--out requires a path"
            OUT="$2"; OUT_SET=1; shift 2 ;;
        --out=*)
            OUT="${1#*=}"; OUT_SET=1; shift ;;
        --source-dir)
            [[ $# -ge 2 ]] || die "--source-dir requires a path"
            SOURCE_DIR="$2"; SOURCE_SET=1; shift 2 ;;
        --source-dir=*)
            SOURCE_DIR="${1#*=}"; SOURCE_SET=1; shift ;;
        --force)
            FORCE=1; shift ;;
        --no-docker)
            NO_DOCKER=1; shift ;;
        --toolchain-image)
            [[ $# -ge 2 ]] || die "--toolchain-image requires a value"
            TOOLCHAIN_IMAGE="$2"; shift 2 ;;
        --toolchain-image=*)
            TOOLCHAIN_IMAGE="${1#*=}"; shift ;;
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
if (( OUT_SET )); then
    OUT="$(abspath "$OUT")"
else
    OUT="$(abspath "$(toolchain_dir_for "$WORKDIR")/hacbrewpack")"
fi
ensure_outside_repo "$OUT" "hacbrewpack output" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO
if (( SOURCE_SET )); then
    SOURCE_DIR="$(abspath "$SOURCE_DIR")"
    require_dir "$SOURCE_DIR" "hacbrewpack source directory not found"
fi

# Inside the toolchain image (or with --no-docker) build locally. Otherwise
# re-execute in the toolchain image with the repo read-only and the workdir
# mounted read-write, so <workdir>/toolchain/hacbrewpack lands on the host.
in_image=0
if (( NO_DOCKER )) || [[ "${STARDEWMAPI_NX_IN_TOOLCHAIN_IMAGE:-0}" == "1" ]]; then
    in_image=1
elif [[ -d /opt/devkitpro && -f /etc/profile.d/devkit-env.sh && -x /usr/bin/gcc ]]; then
    in_image=1
fi

if (( ! in_image )); then
    CONTAINER_ENGINE="$(resolve_container_engine)"
    if ! command -v "$CONTAINER_ENGINE" >/dev/null 2>&1; then
        die "hacbrewpack build needs the toolchain image ($CONTAINER_ENGINE not found). Run inside ${TOOLCHAIN_IMAGE}: /repo/scripts/build_hacbrewpack.sh --workdir /workdir (or set DOCKER/STARDEWMAPI_NX_ENGINE)"
    fi
    if (( OUT_SET )) && ! path_is_within "$OUT" "$WORKDIR"; then
        die "--out on a host must be inside --workdir ($WORKDIR) so it is visible in the container; omit --out or use $WORKDIR/toolchain/hacbrewpack"
    fi
    if (( ! OUT_SET )) && ! path_is_within "$OUT" "$WORKDIR"; then
        die "STARDEWMAPI_NX_TOOLCHAIN_DIR ($(toolchain_dir_for "$WORKDIR")) must be inside --workdir ($WORKDIR) on a Docker host so hacbrewpack is visible in the container"
    fi
    host_repo="$STARDEWMAPI_NX_REPO_ROOT"
    host_work="$WORKDIR"
    host_src="$SOURCE_DIR"
    if command -v cygpath >/dev/null 2>&1; then
        host_repo="$(cygpath -m "$host_repo")"
        host_work="$(cygpath -m "$host_work")"
        [[ -n "$host_src" ]] && host_src="$(cygpath -m "$host_src")"
    fi
    docker_args=(
        run --rm --platform linux/amd64
        -v "$host_repo:/repo:ro"
        -v "$host_work:/workdir"
        -e STARDEWMAPI_NX_WORKDIR=/workdir
        -e STARDEWMAPI_NX_IN_TOOLCHAIN_IMAGE=1
    )
    inner_args=(--workdir /workdir)
    if (( SOURCE_SET )); then
        docker_args+=(-v "$host_src:/src/hbp-src:ro")
        inner_args+=(--source-dir /src/hbp-src)
    fi
    if (( OUT_SET )); then
        container_out="/workdir/${OUT#"$WORKDIR/"}"
        inner_args+=(--out "$container_out")
    elif [[ -n "${STARDEWMAPI_NX_TOOLCHAIN_DIR:-}" ]]; then
        canonical_tc_dir="$(abspath "$(toolchain_dir_for "$WORKDIR")")"
        container_out="${canonical_tc_dir#"$WORKDIR/"}/hacbrewpack"
        inner_args+=(--out "/workdir/$container_out")
    fi
    [[ -n "${STARDEWMAPI_NX_JOBS:-}" ]] && docker_args+=(-e "STARDEWMAPI_NX_JOBS=$STARDEWMAPI_NX_JOBS")
    (( FORCE )) && inner_args+=(--force)
    (( DRY_RUN )) && inner_args+=(--dry-run)
    cmd=("$CONTAINER_ENGINE" "${docker_args[@]}" "$TOOLCHAIN_IMAGE" /bin/bash /repo/scripts/build_hacbrewpack.sh "${inner_args[@]}")
    if (( DRY_RUN )); then
        log "dry-run: would run in ${TOOLCHAIN_IMAGE}:"
        printf '  '
        printf '%q ' "${cmd[@]}"
        printf '\n'
        exit 0
    fi
    log "Re-executing hacbrewpack build in ${TOOLCHAIN_IMAGE}"
    MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' exec "${cmd[@]}"
fi

source_devkit_env
for tool in gcc make tar; do
    cmd_name="$tool"
    if ! command -v "$cmd_name" >/dev/null 2>&1; then
        error "required build tool '$cmd_name' was not found in PATH"
        log "Toolchain prerequisites for build_hacbrewpack are not available (exit 3)."
        exit 3
    fi
done
if (( ! SOURCE_SET )) && ! command -v curl >/dev/null 2>&1; then
    error "curl is required to download the pinned hacbrewpack source tarball (or pass --source-dir)"
    log "Toolchain prerequisites for build_hacbrewpack are not available (exit 3)."
    exit 3
fi

if [[ -x "$OUT" ]] && (( ! FORCE )); then
    log "hacbrewpack already present: $OUT ($(file_size "$OUT") bytes, sha256 $(sha256 "$OUT"))"
    log "(pass --force to rebuild)"
    exit 0
fi

if (( DRY_RUN )); then
    log "dry-run: would build hacbrewpack ${HACBREWPACK_VERSION} (commit ${HACBREWPACK_COMMIT})"
    if (( SOURCE_SET )); then
        log "dry-run: from source directory $SOURCE_DIR -> $OUT"
    else
        log "dry-run: from $HACBREWPACK_URL (sha256 $HACBREWPACK_SHA256) -> $OUT"
    fi
    exit 0
fi

TMP="$(mktemp -d "${TMPDIR:-/tmp}/build-hacbrewpack.XXXXXX")"
trap 'rm -rf "$TMP"' EXIT
SRC="$TMP/src"

if (( SOURCE_SET )); then
    require_file "$SOURCE_DIR/Makefile" "hacbrewpack source directory has no Makefile"
    require_file "$SOURCE_DIR/version.h" "hacbrewpack source directory has no version.h"
    if ! grep -q "HACBREWPACK_VERSION \"${HACBREWPACK_VERSION}\"" "$SOURCE_DIR/version.h"; then
        die "$SOURCE_DIR is not hacbrewpack ${HACBREWPACK_VERSION} (version.h mismatch)"
    fi
    log "Using hacbrewpack source tree: $SOURCE_DIR"
    mkdir -p "$SRC"
    cp -a "$SOURCE_DIR/." "$SRC/"
else
    log "Downloading hacbrewpack ${HACBREWPACK_VERSION} source (commit ${HACBREWPACK_COMMIT})"
    curl -fsSL "$HACBREWPACK_URL" -o "$TMP/hacbrewpack.tar.gz" || die "failed to download $HACBREWPACK_URL"
    actual_sha="$(sha256 "$TMP/hacbrewpack.tar.gz")"
    if [[ "$actual_sha" != "$HACBREWPACK_SHA256" ]]; then
        die "hacbrewpack source tarball SHA-256 mismatch: got $actual_sha, expected $HACBREWPACK_SHA256"
    fi
    log "Source tarball SHA-256 verified: $actual_sha"
    mkdir -p "$SRC"
    tar -xzf "$TMP/hacbrewpack.tar.gz" -C "$SRC" --strip-components=1
fi

jobs="${STARDEWMAPI_NX_JOBS:-}"
if [[ -z "$jobs" ]]; then
    jobs="$(nproc 2>/dev/null || printf '2')"
fi

log "Building hacbrewpack with gcc/make (-j $jobs)"
cp "$SRC/config.mk.template" "$SRC/config.mk"
if ! (cd "$SRC" && make -j "$jobs") > "$TMP/build.log" 2>&1; then
    error "hacbrewpack make failed (tail of $TMP/build.log):"
    tail -n 40 "$TMP/build.log" >&2 || true
    exit 1
fi
if [[ ! -x "$SRC/hacbrewpack" ]]; then
    die "hacbrewpack build finished without a hacbrewpack binary"
fi

mkdir -p "$(dirname "$OUT")"
install -m 0755 "$SRC/hacbrewpack" "$OUT"
log "Built hacbrewpack ${HACBREWPACK_VERSION}: $OUT ($(file_size "$OUT") bytes, sha256 $(sha256 "$OUT"))"
