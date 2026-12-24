#!/usr/bin/env bash
# Host self-check for the launcher build-info log (src/native/build_info.c) and
# the one-shot staging directory cleanup (src/native/staging_cleanup.c).
# Compiles with the host C compiler; no Docker, hardware or game files needed.
#
# Usage: bash tests/native/launcher_buildinfo_cleanup_check.sh
# Env: CC (default cc), STARDEWMAPI_NX_TEST_DIR (optional scratch dir; default mktemp -d)
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
CC="${CC:-cc}"
SCRATCH="${STARDEWMAPI_NX_TEST_DIR:-$(mktemp -d 2>/dev/null || mktemp -d -t launcher-buildinfo)}"
mkdir -p "$SCRATCH"
if [[ -z "${STARDEWMAPI_NX_TEST_DIR:-}" ]]; then
    trap 'rm -rf "$SCRATCH"' EXIT
fi

CFLAGS=(-std=gnu17 -O1 -g -Wall -Wextra -Wpedantic -Werror -I"$REPO_ROOT/src/native")

# 1. build_info.c with no compile-time values: every missing component -> "unknown".
"$CC" "${CFLAGS[@]}" \
    "$REPO_ROOT/tests/native/build_info_test.c" \
    "$REPO_ROOT/src/native/build_info.c" \
    -o "$SCRATCH/build_info_test_default"
"$SCRATCH/build_info_test_default"

# 2. build_info.c with every value populated (mirrors a successful stage_link.sh).
FILLED_DEFINES=(
    '-DEXPECT_FILLED=1'
    '-DSTARDEWMAPI_BUILD_HAVE_FAUDIO=1'
    '-DSTARDEWMAPI_BUILD_APP_VERSION="9.9.9"'
    '-DSTARDEWMAPI_BUILD_MONO_NX_SDK_RELEASE="sdk-release-v9023"'
    '-DSTARDEWMAPI_BUILD_MONO_NX_SDK_CONFIG="Release"'
    '-DSTARDEWMAPI_BUILD_MONO_NX_SDK_COMMIT="1592bdd334b7baf283d5e46831345018a516605b"'
    '-DSTARDEWMAPI_BUILD_DOTNET_VERSION="9.0.23"'
    '-DSTARDEWMAPI_BUILD_DOTNET_COMMIT="4ccf7cb0dec725094c2b55ea9300c075a4ec1867"'
    '-DSTARDEWMAPI_BUILD_MONOGAME_VERSION="3.8.3.1"'
    '-DSTARDEWMAPI_BUILD_MONOGAME_SHA256="0123456789abcdef"'
    '-DSTARDEWMAPI_BUILD_SDL2_VERSION="2.28.5"'
    '-DSTARDEWMAPI_BUILD_FAUDIO_VERSION="faudio-25.9.0-fallback"'
    '-DSTARDEWMAPI_BUILD_VULKAN_VERSION="1.3.296"'
    '-DSTARDEWMAPI_BUILD_TURBO_VERSION="2.0"'
    '-DSTARDEWMAPI_BUILD_TURBO_VARIANT="Turbo v10 (non-diag)"'
    '-DSTARDEWMAPI_BUILD_MESA_VERSION="26.2.3"'
    '-DSTARDEWMAPI_BUILD_LIBNX_VERSION="4.12.0-1"'
)
"$CC" "${CFLAGS[@]}" "${FILLED_DEFINES[@]}" \
    "$REPO_ROOT/tests/native/build_info_test.c" \
    "$REPO_ROOT/src/native/build_info.c" \
    -o "$SCRATCH/build_info_test_filled"
"$SCRATCH/build_info_test_filled"

# 3. staging_cleanup.c: lazy one-shot dirs removed, persistent dirs untouched,
#    saves-import kept when files failed/were not imported.
"$CC" "${CFLAGS[@]}" \
    "$REPO_ROOT/tests/native/staging_cleanup_test.c" \
    "$REPO_ROOT/src/native/staging_cleanup.c" \
    -o "$SCRATCH/staging_cleanup_test"
"$SCRATCH/staging_cleanup_test"

# 4. content_case.c: ContentHashes.json index + case-insensitive / backslash path resolution.
"$CC" "${CFLAGS[@]}" \
    "$REPO_ROOT/tests/native/content_case_test.c" \
    "$REPO_ROOT/src/native/content_case.c" \
    -o "$SCRATCH/content_case_test"
"$SCRATCH/content_case_test"

echo "launcher_buildinfo_cleanup_check: all checks passed"
