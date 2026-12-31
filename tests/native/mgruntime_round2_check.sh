#!/usr/bin/env bash
# Audit 112 round-2 checks for native/mgruntime:
#  1) host-side assert for the mono pan matrix sign (MGA_Voice_CalculatePanMatrix);
#  2) full MonoGame patch chain applies cleanly to a pristine .cache/src copy and
#     matches the staged build/src tree (when the pinned cache + patch exist).
set -euo pipefail
REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
MG="$REPO/native/mgruntime"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

cat > "$WORK/pan_test.cpp" <<'EOF'
#include <cmath>
#include <cstdio>
#include <cstdlib>
float* MGA_Voice_CalculatePanMatrix(float pan, float scale, float* matrix, int srcChannels);
static void check(float pan, float l, float r) {
    float m[4] = { -9, -9, -9, -9 };
    MGA_Voice_CalculatePanMatrix(pan, 1.0f, m, 1);
    if (std::fabs(m[0] - l) > 1e-6f || std::fabs(m[1] - r) > 1e-6f) {
        std::fprintf(stderr, "pan %.2f: got L=%.3f R=%.3f expected %.3f/%.3f\n", pan, m[0], m[1], l, r);
        std::exit(1);
    }
}
int main() {
    check(-1.0f, 1.0f, 0.0f);
    check(-0.5f, 1.0f, 0.5f);
    check(0.0f, 1.0f, 1.0f);
    check(0.5f, 0.5f, 1.0f);
    check(1.0f, 0.0f, 1.0f);
    std::puts("pan matrix OK");
    return 0;
}
EOF
if command -v g++ >/dev/null 2>&1; then
    g++ -std=c++17 "$WORK/pan_test.cpp" "$MG/build/src/MonoGame-3.8.6.1/native/monogame/common/mg_audio.cpp" -o "$WORK/pan_test"
    "$WORK/pan_test"
else
    echo "SKIP pan test (no host g++)"
fi

PATCH_BIN="$(command -v patch || true)"
if [ -z "$PATCH_BIN" ] && [ -x "/c/Program Files/Git/usr/bin/patch.exe" ]; then
    PATCH_BIN="/c/Program Files/Git/usr/bin/patch.exe"
fi
if [ -d "$MG/.cache/src/MonoGame-3.8.6.1" ] && [ -n "$PATCH_BIN" ]; then
    cp -r "$MG/.cache/src/MonoGame-3.8.6.1" "$WORK/MG"
    (
        cd "$WORK/MG"
        for p in monogame-switch.patch monogame-buffer-sync.patch monogame-vma-errors.patch monogame-faudio-xact.patch monogame-rumble.patch monogame-salty-fps.patch monogame-hotpath-perf.patch monogame-vorbis-and-depth-clear.patch monogame-profile-pacing.patch monogame-profile-guard.patch monogame-audit-fixes.patch monogame-audit-fixes-round2.patch; do
            "$PATCH_BIN" -p1 --no-backup-if-mismatch --silent < "$MG/patches/$p"
        done
    )
    for f in native/monogame/common/MGM.cpp native/monogame/common/mg_audio.cpp native/monogame/faudio/MGA_faudio.cpp native/monogame/include/api_MGA.h native/monogame/vulkan/MGG_Vulkan.cpp; do
        cmp -s "$WORK/MG/$f" "$MG/build/src/MonoGame-3.8.6.1/$f" || { echo "MISMATCH $f"; exit 1; }
    done
    echo "patch chain OK"
else
    echo "SKIP patch chain test (no .cache/src or patch tool)"
fi
