#!/usr/bin/env bash
# call26_colocate_check.sh - regression check for the CALL26 method-table
# mitigation (docs/research/call26-mitigation.md; toolchain image + Docker
# required).
#
# 1. Synthetic linker checks (aarch64-none-elf-as/ld/objcopy):
#    - a CALL26 relocation in a .data.rel.ro input section to a target 144 MiB
#      away fails with "relocation truncated to fit: R_AARCH64_CALL26" (GNU ld
#      only emits veneers for executable input sections);
#    - the same table renamed .text.mono_aot_tables (stage_aot's objcopy
#      step; flags/contents unchanged, so not SEC_CODE) still FAILS when its
#      target is >128 MiB away: method tables must never be linker-veneered
#      because the Mono runtime decodes method_addresses directly to code
#      (only TARGET_APPLE_MOBILE follows branch islands);
#    - a co-located layout (two modules, each .text.mono_aot_tables right
#      after its own code, with a 130 MiB .text pad in between, total .text
#      >128 MiB) links successfully with direct BL words and 0 veneers.
# 2. stage_aot.sh + stage_link.sh smoke (System.Collections.dll from the SDK
#    framework dir, ~1 min): emitted main objects carry .text.mono_aot_tables
#    (no .data.rel.ro); link-manifest.json call26 reports layout=colocated,
#    methodTablesSection=.text, veneerTargets=0, maxDisplacementBytes < 128 MiB
#    and status ok.
#
# Usage: bash tests/native/call26_colocate_check.sh
# Env: STARDEWMAPI_NX_TOOLCHAIN_IMAGE (default stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023)
#      STARDEWMAPI_NX_TEST_DIR (optional scratch dir; default mktemp -d)
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
IMAGE="${STARDEWMAPI_NX_TOOLCHAIN_IMAGE:-stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023}"
SCRATCH="${STARDEWMAPI_NX_TEST_DIR:-$(mktemp -d 2>/dev/null || mktemp -d -t call26)}"
mkdir -p "$SCRATCH"
if command -v cygpath >/dev/null 2>&1; then
    HOST_REPO="$(cygpath -m "$REPO_ROOT")"
    HOST_SCRATCH="$(cygpath -m "$SCRATCH")"
else
    HOST_REPO="$REPO_ROOT"
    HOST_SCRATCH="$SCRATCH"
fi

cat > "$SCRATCH/assert.py" <<'PYEOF'
import json, os, re, subprocess, sys
root = sys.argv[1]
aot = os.path.join(root, 'stage', 'aot')
m = json.load(open(os.path.join(aot, 'aot-manifest.json')))
b = m['budget']
assert b['status'] in ('ok', 'tight', 'colocated'), b['status']
assert 'co-located' in b['note'] or 'co-located' in ' '.join(m.get('notes', [])), 'manifest should document the co-located layout'
# every main AOT object carries .text.mono_aot_tables and no .data.rel.ro
objs = sorted(f for f in os.listdir(os.path.join(aot, 'obj')) if f.endswith('.o') and not f.endswith('-llvm.o'))
assert objs, 'no main AOT objects'
seen = 0
for f in objs:
    out = subprocess.run(['aarch64-none-elf-readelf', '-W', '-S', os.path.join(aot, 'obj', f)], capture_output=True, text=True).stdout
    names = set(re.findall(r'\]\s+(\.\S+)', out))
    assert '.text.mono_aot_tables' in names, f + ': missing .text.mono_aot_tables'
    assert '.data.rel.ro' not in names, f + ': still has .data.rel.ro'
    seen += 1
assert seen == m['totals']['modulesOk'], (seen, m['totals']['modulesOk'])
# link manifest call26
lm = json.load(open(os.path.join(root, 'stage', 'build', 'link', 'link-manifest.json')))
c = lm['call26']
assert c['windowBytes'] == 134217728
assert c['layout'] == 'colocated', c
assert c['methodTablesSection'] == '.text', c
assert c['tableEntries'] > 0 and c['maxDisplacementBytes'] > 0, c
assert c['maxDisplacementBytes'] < c['windowBytes'], c
assert c['veneerTargets'] == 0, c
assert c['headroomBytes'] == c['windowBytes'] - c['maxDisplacementBytes'], c
assert c['status'] == 'ok', c
print('CALL26-COLOCATE-ASSERT: PASS tables=%d entries=%d maxdisp=%d veneerTargets=%d' % (
    c['methodTablesBytes'], c['tableEntries'], c['maxDisplacementBytes'], c['veneerTargets']))
PYEOF

cat > "$SCRATCH/run.sh" <<'EOF'
#!/bin/bash
set -euo pipefail
AS=aarch64-none-elf-as; LD=aarch64-none-elf-ld; OC=aarch64-none-elf-objcopy
B=/work/synth
rm -rf "$B"; mkdir -p "$B/aot/obj"; cd "$B"

# --- synthetic objects -------------------------------------------------------
cat > aot/obj/low.s <<'ASM'
.section .text
.global target_low
.type target_low,%function
target_low:
    ret
ASM
cat > aot/obj/table.s <<'ASM'
.section .data.rel.ro,"aw",%progbits
.align 3
.global tab_low
tab_low:
    bl target_low
    bl far_high
ASM
cat > aot/obj/caller.s <<'ASM'
.section .text
.global _start
.type _start,%function
_start:
    bl tab_low
    ret
ASM
cat > aot/obj/high.s <<'ASM'
.section .far,"ax",%progbits
.global far_high
.type far_high,%function
far_high:
    ret
ASM
for f in low table caller high; do $AS -o "aot/obj/$f.o" "aot/obj/$f.s"; done

cat > base.ld <<'LDS'
OUTPUT_ARCH(aarch64)
ENTRY(_start)
PHDRS { code PT_LOAD FLAGS(5); rodata PT_LOAD FLAGS(4); data PT_LOAD FLAGS(6); }
SECTIONS {
  . = 0x0;
  .text : { *(.crt0) *(.text .stub .text.* .gnu.linkonce.t.*) } :code
  . = ALIGN(0x1000);
  .rodata : { *(.rodata .rodata.*) } :rodata
  .data.rel.ro : { *(.data.rel.ro .data.rel.ro.*) } :data
  .data : { *(.data) } :data
  .far 0x9010000 : { *(.far) } :code
  .bss : { *(.bss) } :data
}
LDS
LDFLAGS_COMMON="-pie --gc-sections"
ABS="$(pwd)/aot/obj"

echo "[1] legacy .data.rel.ro CALL26 to a far target must fail truncated"
if $LD $LDFLAGS_COMMON -T base.ld -o legacy.elf "$ABS/caller.o" "$ABS/table.o" "$ABS/low.o" "$ABS/high.o" > legacy.log 2>&1; then
    echo "FAIL: legacy data-section CALL26 unexpectedly linked"; exit 1
fi
grep -q 'relocation truncated to fit: R_AARCH64_CALL26' legacy.log || { cat legacy.log; exit 1; }
echo "    PASS (GNU ld does not veneer data-section CALL26)"

echo "[2] renamed .text.mono_aot_tables with a >128 MiB target must also fail (no method-table veneers)"
cp "$ABS/table.o" "$ABS/table_coloc.o"
$OC --rename-section .data.rel.ro=.text.mono_aot_tables "$ABS/table_coloc.o"
aarch64-none-elf-readelf -W -S "$ABS/table_coloc.o" | grep -q '\.text\.mono_aot_tables' || exit 1
# contents must survive the rename (first word is the original bl opcode 0x94xxxxxx)
aarch64-none-elf-objdump -s -j .text.mono_aot_tables "$ABS/table_coloc.o" | grep -q '00000094' || { aarch64-none-elf-objdump -s -j .text.mono_aot_tables "$ABS/table_coloc.o"; exit 1; }
if $LD $LDFLAGS_COMMON -T base.ld -o far.elf "$ABS/caller.o" "$ABS/table_coloc.o" "$ABS/low.o" "$ABS/high.o" > far.log 2>&1; then
    echo "FAIL: renamed method table with far target unexpectedly linked (would need a veneer)"; exit 1
fi
grep -q 'relocation truncated to fit: R_AARCH64_CALL26' far.log || { cat far.log; exit 1; }
echo "    PASS (co-located tables stay direct; no silent veneers)"

echo "[3] co-located layout with 130 MiB .text pad between two modules links (>128 MiB total .text)"
mkdir -p "$B/coloc/aot/obj"; cd "$B/coloc"
cat > aot/obj/mod_a.s <<'ASM'
.section .text
.global method_a
.type method_a,%function
method_a:
    ret
.section .data.rel.ro,"aw",%progbits
.align 3
.global method_addresses_a
method_addresses_a:
    bl method_a
ASM
cat > aot/obj/mod_b.s <<'ASM'
.section .text
.global method_b
.type method_b,%function
method_b:
    ret
.section .data.rel.ro,"aw",%progbits
.align 3
.global method_addresses_b
method_addresses_b:
    bl method_b
ASM
cat > aot/obj/pad.s <<'ASM'
.section .text.pad,"ax",%progbits
.global pad_anchor
pad_anchor:
.space 136314880
ASM
for f in mod_a mod_b pad; do $AS -o "aot/obj/$f.o" "aot/obj/$f.s"; done
$OC --rename-section .data.rel.ro=.text.mono_aot_tables aot/obj/mod_a.o
$OC --rename-section .data.rel.ro=.text.mono_aot_tables aot/obj/mod_b.o
CABS="$(pwd)/aot/obj"
$LD $LDFLAGS_COMMON -T "$B/base.ld" -e method_a -u method_addresses_a -u method_addresses_b -u pad_anchor -o coloc.elf "$CABS/mod_a.o" "$CABS/pad.o" "$CABS/mod_b.o" > coloc.log 2>&1 || { cat coloc.log; exit 1; }
tsz="$(aarch64-none-elf-size -A coloc.elf | awk '$1==".text"{print $2}')"
[ "$tsz" -gt 134217728 ] || { echo "FAIL: .text only $tsz bytes (expected > 128 MiB)"; exit 1; }
[ "$(aarch64-none-elf-nm coloc.elf | grep -cE ' [tT] __.*_veneer$' || true)" = "0" ] || { echo "FAIL: unexpected veneers"; aarch64-none-elf-nm coloc.elf | grep veneer; exit 1; }
# both table words must be direct BL to their own module method (near, no veneer)
aarch64-none-elf-objdump -d coloc.elf > coloc.dis
grep -q 'bl.*<method_a>' coloc.dis || { grep -n 'method_addresses' coloc.dis | head; exit 1; }
grep -q 'bl.*<method_b>' coloc.dis || { grep -n 'method_addresses' coloc.dis | head; exit 1; }
echo "    PASS (.text $tsz B > 128 MiB, 0 veneers, direct BL entries)"

cd /work
echo "[4] stage_aot.sh + stage_link.sh smoke (System.Collections.dll)"
SDK=/opt/mono-nx-sdk/dotnet_runtime
FW=""
for cand in "$SDK/artifacts/bin/runtime/net9.0-libnx-Release-arm64" "$SDK/artifacts/bin/runtime/net9.0-libnx-Debug-arm64"; do
    [ -d "$cand" ] && FW="$cand" && break
done
[ -n "$FW" ] || { echo "FAIL: SDK framework dir not found"; exit 1; }
rm -rf /work/stage
bash /repo/scripts/stage_aot.sh --workdir /work/stage --aot-dir /work/stage/aot \
    --assemblies-dir "$FW" --assemblies System.Collections.dll > /work/stage_aot.log 2>&1 || { tail -40 /work/stage_aot.log; exit 1; }
bash /repo/scripts/stage_link.sh --workdir /work/stage --aot-dir /work/stage/aot \
    --version 0.1.0-call26-check > /work/stage_link.log 2>&1 || { tail -40 /work/stage_link.log; exit 1; }
grep -q 'CALL26 layout: colocated' /work/stage_link.log || { grep CALL26 /work/stage_link.log; exit 1; }
python3 /work/assert.py /work
echo "CALL26-COLOCATE-CHECK: PASS"
EOF

sed -i 's/\r$//' "$SCRATCH/run.sh" "$SCRATCH/assert.py" 2>/dev/null || true
echo "[call26-colocate-check] image=$IMAGE scratch=$SCRATCH"
MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' docker run --rm --platform linux/amd64 \
    -v "$HOST_REPO:/repo:ro" -v "$HOST_SCRATCH:/work" \
    --entrypoint /bin/bash "$IMAGE" /work/run.sh
echo "[call26-colocate-check] PASS"
