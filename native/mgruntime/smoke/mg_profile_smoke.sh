#!/usr/bin/env bash
# Host smoke check for the runtime-gated native profiler (MGG_Profile.{h,cpp}).
# Run inside the toolchain image after `bash native/mgruntime/build.sh' has staged build/src:
#   docker run --rm --platform linux/amd64 -v "$PWD/native/mgruntime:/work" -w /work \
#     stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 bash smoke/mg_profile_smoke.sh
set -e
VK=build/src/MonoGame-3.8.6.1/native/monogame/vulkan
g++ -std=gnu++17 -O1 -Wall -Wextra -Wno-extern-initialized -I "$VK" smoke/mg_profile_smoke.cpp "$VK/MGG_Profile.cpp" -o /tmp/mg_profile_smoke
OUT=$(/tmp/mg_profile_smoke)
echo "$OUT"
LINES=$(printf '%s\n' "$OUT" | grep -c '^mg-profile: ' || true)
[ "$LINES" = "1" ] || { echo "FAIL expected 1 mg-profile line, got $LINES"; exit 1; }
printf '%s\n' "$OUT" | grep -q 'frames=3 interval=[0-9]*us swap=3 | cpu endCB=100 flush=66 submit=166 present=233 wait=0 acquire=1770 prepare=166 nxfps=6 xfer=10 total=1466us |' || { echo "FAIL cpu section"; exit 1; }
printf '%s\n' "$OUT" | grep -q '| draws=17 (draw=17 indexed=0 inst=0)' || { echo "FAIL draw counters"; exit 1; }
printf '%s\n' "$OUT" | grep -q '| max endCB=100 flush=100 submit=200 present=300 wait=0 acquire=4000 prepare=500 nxfps=20 xfer=30 pipe=7000 total=3000us' || { echo "FAIL max section"; exit 1; }
printf '%s\n' "$OUT" | grep -q '| pacing intervalMax=[0-9]*us slow20=1 slow30=1 slow40=1 acquire=1770 prepare=166 presentAll=1466us pipeUs=7222 pipeMaxUs=7000' || { echo "FAIL pacing section"; exit 1; }
echo "PASS mg_profile_smoke"
