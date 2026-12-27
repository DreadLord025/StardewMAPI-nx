#!/usr/bin/env bash
# Host self-check for the launcher SD-card managed.env parser (src/native/managed_env.c,
# called from launcher_set_managed_env in src/native/main.c).
# Compiles with the host C compiler; no Docker, hardware or game files needed.
#
# Usage: bash tests/native/managed_env_check.sh
# Env: CC (default cc), STARDEWMAPI_NX_TEST_DIR (optional scratch dir; default mktemp -d)
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
CC="${CC:-cc}"
SCRATCH="${STARDEWMAPI_NX_TEST_DIR:-$(mktemp -d 2>/dev/null || mktemp -d -t launcher-managed-env)}"
mkdir -p "$SCRATCH"
if [[ -z "${STARDEWMAPI_NX_TEST_DIR:-}" ]]; then
    trap 'rm -rf "$SCRATCH"' EXIT
fi

CFLAGS=(-std=gnu17 -O1 -g -Wall -Wextra -Wpedantic -Werror -I"$REPO_ROOT/src/native")

"$CC" "${CFLAGS[@]}" \
    "$REPO_ROOT/tests/native/managed_env_test.c" \
    "$REPO_ROOT/src/native/managed_env.c" \
    -o "$SCRATCH/managed_env_test"
( cd "$SCRATCH" && ./managed_env_test )

# The launcher must compile with -Werror clean flags for our sources: syntax-check
# main.c's managed.env glue is covered by the Switch toolchain build; here make sure
# main.c still references the shared parser and the SD path.
grep -q 'LAUNCHER_SD_ROOT_DIR "/managed.env"' "$REPO_ROOT/src/native/main.c"
grep -q 'managed_env_apply_file' "$REPO_ROOT/src/native/main.c"
grep -q 'stardewmapi-nx: managed.env: applied %d override(s)' "$REPO_ROOT/src/native/main.c"
echo "PASS managed_env_check"
