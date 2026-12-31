#!/bin/bash
# Host check for src/native/Makefile:
#   - install-romfs-config keeps a staged custom aot_config.ini on a second
#     incremental make with overrides (round-2 L1-F28);
#   - overlay/template generation still refreshes when the source changes;
#   - APP_TITLE/APP_AUTHOR/APP_VERSION are validated without expanding crafted
#     $(shell ...) values (round-2 L7-F09).
# Run: bash tests/native/makefile_native_check.sh
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
MAKE="${MAKE:-make}"
WORK="$(mktemp -d "${TMPDIR:-/tmp}/native-mk-check.XXXXXX")"
trap 'rm -rf "$WORK"' EXIT

fail() { echo "FAIL: $*" >&2; exit 1; }
pass() { echo "PASS: $*"; }

run_make() {
    "$MAKE" --no-print-directory -f "$ROOT/src/native/Makefile" "$@"
}

# --- A: staged custom config survives a second make with overrides ---
ROMFS="$WORK/a/romfs"
BUILD="$WORK/a/build"
mkdir -p "$ROMFS" "$BUILD"
cat > "$ROMFS/aot_config.ini" <<'EOF'
[mono]
runtime_logging = false
; custom = keepme
default_assembly = /Custom.dll
[nx]
file_io_redirect = custom.log
EOF
out1="$(run_make install-romfs-config ROMFS_DIR="$ROMFS" BUILD_DIR="$BUILD" DEFAULT_ASSEMBLY=/X.dll)"
echo "$out1" | grep -q "generating aot_config.ini" || fail "first staged run did not regenerate: $out1"
grep -q "default_assembly = /X.dll" "$ROMFS/aot_config.ini" || fail "override not applied to staged config"
grep -q "; custom = keepme" "$ROMFS/aot_config.ini" || fail "custom line lost on first run"
out2="$(run_make install-romfs-config ROMFS_DIR="$ROMFS" BUILD_DIR="$BUILD" DEFAULT_ASSEMBLY=/X.dll)"
echo "$out2" | grep -q "up to date" || fail "second staged run not up to date: $out2"
grep -q "default_assembly = /X.dll" "$ROMFS/aot_config.ini" || fail "override lost on second run"
grep -q "; custom = keepme" "$ROMFS/aot_config.ini" || fail "custom line lost on second run"
grep -q "file_io_redirect = custom.log" "$ROMFS/aot_config.ini" || fail "custom redirect lost on second run"
# A third run with the same overrides must also stay stable.
out3="$(run_make install-romfs-config ROMFS_DIR="$ROMFS" BUILD_DIR="$BUILD" DEFAULT_ASSEMBLY=/X.dll)"
echo "$out3" | grep -q "up to date" || fail "third staged run not up to date: $out3"
pass "staged custom aot_config.ini survives repeated make with overrides"

# --- A2: staged custom config without overrides is kept and not stamped ---
ROMFS2="$WORK/a2/romfs"
BUILD2="$WORK/a2/build"
mkdir -p "$ROMFS2" "$BUILD2"
cp "$ROOT/src/native/aot_config.ini" "$ROMFS2/aot_config.ini"
echo "; staged-custom = yes" >> "$ROMFS2/aot_config.ini"
out="$(run_make install-romfs-config ROMFS_DIR="$ROMFS2" BUILD_DIR="$BUILD2")"
echo "$out" | grep -q "keeping staged aot_config.ini" || fail "staged config without overrides not kept: $out"
grep -q "; staged-custom = yes" "$ROMFS2/aot_config.ini" || fail "staged custom config overwritten"
pass "staged aot_config.ini without overrides kept"

# --- B: overlay source generation refreshes when the overlay changes ---
ROMFS3="$WORK/b/romfs"
BUILD3="$WORK/b/build"
OVERLAY3="$WORK/b/overlay"
mkdir -p "$ROMFS3" "$BUILD3" "$OVERLAY3"
cp "$ROOT/src/native/aot_config.ini" "$OVERLAY3/aot_config.ini"
out="$(run_make install-romfs-config ROMFS_DIR="$ROMFS3" BUILD_DIR="$BUILD3" NATIVE_OVERLAY_DIR="$OVERLAY3")"
echo "$out" | grep -q "generating aot_config.ini" || fail "overlay generation did not run: $out"
grep -q "^\[mono\]" "$ROMFS3/aot_config.ini" || fail "generated config missing template content"
out="$(run_make install-romfs-config ROMFS_DIR="$ROMFS3" BUILD_DIR="$BUILD3" NATIVE_OVERLAY_DIR="$OVERLAY3")"
echo "$out" | grep -q "up to date" || fail "second overlay run not up to date: $out"
echo "; overlay-change = yes" >> "$OVERLAY3/aot_config.ini"
out="$(run_make install-romfs-config ROMFS_DIR="$ROMFS3" BUILD_DIR="$BUILD3" NATIVE_OVERLAY_DIR="$OVERLAY3")"
echo "$out" | grep -q "generating aot_config.ini" || fail "overlay change did not regenerate: $out"
grep -q "; overlay-change = yes" "$ROMFS3/aot_config.ini" || fail "overlay change missing after regeneration"
pass "overlay-generated config regenerates when overlay changes"

# --- C: metadata injection is rejected without executing $(shell ...) ---
ROMFS4="$WORK/c/romfs"
BUILD4="$WORK/c/build"
MARKER="$WORK/c/pwned"
mkdir -p "$ROMFS4" "$BUILD4"
for var in APP_VERSION APP_TITLE APP_AUTHOR; do
    rm -f "$MARKER"
    if run_make install-romfs-config ROMFS_DIR="$ROMFS4" BUILD_DIR="$BUILD4" \
        "$var=1\$(shell touch $MARKER)" >/dev/null 2>&1; then
        fail "$var injection was accepted"
    fi
    if [ -e "$MARKER" ]; then
        fail "$var injection executed touch"
    fi
done
# Allowed punctuation still parses.
if ! run_make install-romfs-config ROMFS_DIR="$ROMFS4" BUILD_DIR="$BUILD4" \
    "APP_VERSION=1.2.3-rc1+git&x" >/dev/null 2>&1; then
    fail "safe APP_VERSION value was rejected"
fi
if [ -e "$MARKER" ]; then
    fail "safe make run executed marker"
fi
pass "APP_* metadata injection rejected without command execution"

echo "makefile_native_check: ALL PASS"
