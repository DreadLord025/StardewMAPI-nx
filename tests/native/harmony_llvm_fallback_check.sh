#!/usr/bin/env bash
# harmony_llvm_fallback_check.sh - regression check for the LLVM AOT fallback
# for modules whose file name starts with a digit (0Harmony.dll) in
# scripts/stage_aot.sh and the mixed LLVM/fallback validation in
# scripts/stage_link.sh (toolchain image + Docker required).
#
# Fixture: 0Harmony.dll (HarmonyLib-like facade with a value-type generic
# Box<T>), Mod.dll (references 0Harmony, calls Harmony.PatchAll/UseBox and the
# runtime bridge), hello.dll (console app calling Mod) and InnerAlias.dll (a
# module whose metadata assembly name is 0Inner: exercises the retry safety
# net for an assembly name that differs from its file name).
#
# stage_aot.sh --llvm --aot-dedup must:
#   - compile 0Harmony.dll with the standard Mono AOT backend: obj/0Harmony.o
#     exists, obj/0Harmony-llvm.o does NOT, aotBackend=mono, llvmFallbackReason,
#     textBytes == mainTextBytes, listed in llvm.fallbackModules and in
#     aot-llvm-fallback.tsv (no row in aot-llvm.tsv);
#   - keep LLVM + sidecars for all other modules (incl. the dedup container);
#   - keep the LLVM dedup pool pass over all trimmed DLLs: aot-instances.dll
#     has a *-llvm.o sidecar and defines aot_instances_* symbols for the
#     Box<int> instance that comes from 0Harmony.dll (valid GNU-as symbols);
#   - count the fallback main .text in llvm.mainTextBytes and keep
#     totals.textBytes == llvmMainTextBytes + llvmTextBytes;
#   - fall back via the retry path for InnerAlias.dll / assembly name 0Inner.
# stage_link.sh must link the mixed object set into an NRO and record
# llvm.fallbackModules in link-manifest.json; it must reject a missing sidecar
# for an LLVM module, a sidecar for a fallback module, and a manifest that does
# not list a sidecar-less fallback module.
#
# Usage: bash tests/native/harmony_llvm_fallback_check.sh
# Env: STARDEWMAPI_NX_TOOLCHAIN_IMAGE (default stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023)
#      STARDEWMAPI_NX_TEST_DIR (optional scratch dir; default mktemp -d)
#      STARDEWMAPI_NX_FALLBACK_BOOT=1 + STARDEWMAPI_NX_NEXIUM_EXE to also boot
#      the linked fixture NRO in NeXium (host side; prints HARMONY_LLVM_FALLBACK_OK).
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
IMAGE="${STARDEWMAPI_NX_TOOLCHAIN_IMAGE:-stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023}"
SCRATCH="${STARDEWMAPI_NX_TEST_DIR:-$(mktemp -d 2>/dev/null || mktemp -d -t harmony-llvm)}"
mkdir -p "$SCRATCH/src/Zero" "$SCRATCH/src/Mod" "$SCRATCH/src/App" "$SCRATCH/src/Odd"
if command -v cygpath >/dev/null 2>&1; then
    HOST_REPO="$(cygpath -m "$REPO_ROOT")"
    HOST_SCRATCH="$(cygpath -m "$SCRATCH")"
else
    HOST_REPO="$REPO_ROOT"
    HOST_SCRATCH="$SCRATCH"
fi

cat > "$SCRATCH/src/global.json" <<'EOF'
{ "sdk": { "version": "9.0.102", "rollForward": "latestFeature", "allowPrerelease": false } }
EOF

cat > "$SCRATCH/src/Zero/Zero.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net9.0</TargetFramework>
    <ImplicitUsings>disable</ImplicitUsings>
    <Nullable>disable</Nullable>
    <AssemblyName>0Harmony</AssemblyName>
    <RootNamespace>HarmonyLib</RootNamespace>
    <GenerateDocumentationFile>false</GenerateDocumentationFile>
  </PropertyGroup>
  <ItemGroup><SupportedPlatform Include="libnx" /></ItemGroup>
</Project>
EOF

cat > "$SCRATCH/src/Zero/Harmony.cs" <<'EOF'
using System;

namespace HarmonyLib
{
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
    public class HarmonyPatch : Attribute
    {
        public Type DeclaringType;
        public string MethodName;
        public HarmonyPatch(Type declaringType, string methodName) { DeclaringType = declaringType; MethodName = methodName; }
    }

    [AttributeUsage(AttributeTargets.Method)]
    public class HarmonyPostfix : Attribute { }

    public static class HarmonyRuntimeBridge
    {
        public static string LastCall;
        public static int Report(string owner, string target, string kind, string patch)
        {
            LastCall = owner + "|" + target + "|" + kind + "|" + patch;
            return 0;
        }
    }

    // Value-type generic defined in the digit-named assembly: its Box<int>
    // instance is deduplicated into aot-instances by the LLVM dedup pool pass.
    public struct Box<T>
    {
        public T v;
        public Box(T x) { v = x; }
        public T Get() { return v; }
    }

    public class Harmony
    {
        public string Id { get; private set; }
        public Harmony(string id) { Id = id; }
        public int PatchAll()
        {
            HarmonyRuntimeBridge.Report(Id, "FixtureMod.Target::Run()", "prefix", "FixtureMod.Patch:Prefix");
            return 1;
        }
        public int UseBox(int n)
        {
            var b = new Box<int>(n);
            return b.Get() + 1;
        }
    }
}
EOF

cat > "$SCRATCH/src/Mod/Mod.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net9.0</TargetFramework>
    <ImplicitUsings>disable</ImplicitUsings>
    <Nullable>disable</Nullable>
    <AssemblyName>Mod</AssemblyName>
    <GenerateDocumentationFile>false</GenerateDocumentationFile>
  </PropertyGroup>
  <ItemGroup>
    <SupportedPlatform Include="libnx" />
    <ProjectReference Include="..\Zero\Zero.csproj" />
  </ItemGroup>
</Project>
EOF

cat > "$SCRATCH/src/Mod/ModEntry.cs" <<'EOF'
using HarmonyLib;

namespace FixtureMod
{
    public static class ModEntry
    {
        public static int Run()
        {
            var harmony = new Harmony("fixture.mod");
            int patched = harmony.PatchAll();
            int boxed = new Harmony("fixture.box").UseBox(41);
            return patched + boxed;
        }
    }
}
EOF

cat > "$SCRATCH/src/App/App.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <ImplicitUsings>disable</ImplicitUsings>
    <Nullable>disable</Nullable>
    <AssemblyName>hello</AssemblyName>
    <GenerateDocumentationFile>false</GenerateDocumentationFile>
  </PropertyGroup>
  <ItemGroup>
    <SupportedPlatform Include="libnx" />
    <ProjectReference Include="..\Mod\Mod.csproj" />
  </ItemGroup>
</Project>
EOF

cat > "$SCRATCH/src/App/Program.cs" <<'EOF'
using System;
using System.Runtime.InteropServices;
using HarmonyLib;

internal static class Program
{
    [DllImport("__Internal")] static extern void console_ensure_init();
    [DllImport("__Internal")] static extern void console_update();

    private static int Main()
    {
        bool isSwitch = OperatingSystem.IsOSPlatform("libnx");
        if (isSwitch) console_ensure_init();
        int result = FixtureMod.ModEntry.Run();
        int box = new Harmony("fixture.probe").UseBox(41);
        Console.WriteLine($"HARMONY_LLVM_FALLBACK_OK result={result} box={box} last={HarmonyRuntimeBridge.LastCall}");
        if (isSwitch) console_update();
        return result == 43 && box == 42 ? 0 : 1;
    }
}
EOF

cat > "$SCRATCH/src/Odd/Odd.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net9.0</TargetFramework>
    <ImplicitUsings>disable</ImplicitUsings>
    <Nullable>disable</Nullable>
    <AssemblyName>0Inner</AssemblyName>
    <GenerateDocumentationFile>false</GenerateDocumentationFile>
  </PropertyGroup>
  <ItemGroup><SupportedPlatform Include="libnx" /></ItemGroup>
</Project>
EOF

cat > "$SCRATCH/src/Odd/Odd.cs" <<'EOF'
namespace FixtureOdd
{
    public static class Odd
    {
        public static int Value() { return 7; }
    }
}
EOF

cat > "$SCRATCH/assert.py" <<'PYEOF'
import json
import os
import re
import subprocess
import sys

root = sys.argv[1]
work = os.path.join(root, 'work-harmony')
aot = os.path.join(work, 'build', 'aot')
m = json.load(open(os.path.join(aot, 'aot-manifest.json'), encoding='utf-8'))

assert m['status'] == 'complete'
assert m['flags']['nodebug'] is True
assert m['llvm']['enabled'] is True and m['llvm']['backend'] == 'llvm'
assert m['dedup']['enabled'] is True and m['dedup']['status'] == 'ok' and m['dedup']['backend'] == 'llvm'

modules = {x['fileName']: x for x in m['modules']}
inputs = {x['name']: x for x in m['inputs']}
n_modules = len(modules)
fallback = m['llvm']['fallbackModules']
fallback_names = [x['fileName'] for x in fallback]
print('modules=%d fallback=%s sidecars=%d' % (n_modules, fallback_names, m['llvm']['sidecarCount']))

# 0Harmony.dll: proactive fallback (file name starts with a digit)
assert '0Harmony.dll' in modules, sorted(modules)
fb = next(x for x in fallback if x['fileName'] == '0Harmony.dll')
assert 'starts with a digit' in fb['reason'], fb['reason']
h = modules['0Harmony.dll']
assert h['aotBackend'] == 'mono', h.get('aotBackend')
assert 'starts with a digit' in h['llvmFallbackReason']
assert 'llvmObject' not in h and 'llvmTextBytes' not in h and 'llvmObjectBytes' not in h
assert h['textBytes'] is not None and h['textBytes'] > 0
assert h['primarySymbol'] == 'mono_aot_module_0Harmony_info', h['primarySymbol']
assert h['compiled'] > 0 and h['total'] >= h['compiled']
assert inputs['0Harmony.dll']['aotBackend'] == 'mono'
assert inputs['0Harmony.dll']['llvmFallbackReason'] == h['llvmFallbackReason']
assert os.path.isfile(os.path.join(aot, 'obj', '0Harmony.o'))
assert not os.path.exists(os.path.join(aot, 'obj', '0Harmony-llvm.o'))

# InnerAlias.dll (metadata assembly name 0Inner): fallback via the retry safety net
odd_name = None
for candidate in ('InnerAlias.dll', '0Inner.dll'):
    if candidate in modules and modules[candidate].get('aotBackend') == 'mono':
        odd_name = candidate
        break
assert odd_name is not None, 'InnerAlias/0Inner module missing or not fallback: %s' % sorted(modules)
odd = modules[odd_name]
assert 'metadata assembly name starts with a digit' in odd['llvmFallbackReason'], odd['llvmFallbackReason']
assert 'llvmObject' not in odd
assert os.path.isfile(os.path.join(aot, 'obj', odd_name[:-4] + '.o'))
assert not os.path.exists(os.path.join(aot, 'obj', odd_name[:-4] + '-llvm.o'))
expected_fallback = {'0Harmony.dll', odd_name}
assert set(fallback_names) == expected_fallback, fallback_names
assert m['llvm']['fallbackCount'] == len(fallback_names) == 2
assert m['totals']['llvmFallbackModules'] == 2

# Every other module stays on LLVM with main object + sidecar
for name, mod in modules.items():
    if name in expected_fallback:
        continue
    assert mod['aotBackend'] == 'llvm', name
    assert mod['llvmObject'] == 'obj/%s-llvm.o' % name[:-4], (name, mod.get('llvmObject'))
    assert os.path.isfile(os.path.join(aot, mod['object'])), mod['object']
    assert os.path.isfile(os.path.join(aot, mod['llvmObject'])), mod['llvmObject']
    assert mod['llvmTextBytes'] > 0 and mod['mainTextBytes'] > 0
    assert mod['textBytes'] == mod['mainTextBytes'] + mod['llvmTextBytes'], name
    assert mod['primarySymbol'].startswith('mono_aot_module_'), mod['primarySymbol']

# Sidecar set: every LLVM module + the dedup container, none for fallback modules
objs = os.listdir(os.path.join(aot, 'obj'))
mains = sorted(f for f in objs if f.endswith('.o') and not f.endswith('-llvm.o'))
sidecars = sorted(f for f in objs if f.endswith('-llvm.o'))
assert len(mains) == n_modules + 1, (len(mains), n_modules)  # + dedup container
llvm_module_sidecars = [x for x in sidecars if x != 'aot-instances.dll-llvm.o']
assert len(llvm_module_sidecars) == n_modules - 2, sidecars
assert m['llvm']['sidecarCount'] == len(sidecars) == n_modules - 1, (m['llvm']['sidecarCount'], len(sidecars), n_modules)
assert m['totals']['llvmSidecars'] == len(sidecars)
for s in sidecars:
    assert s[:-len('-llvm.o')] + '.o' in mains, 'sidecar without main: ' + s

# Dedup container (LLVM pooled pass kept over all trimmed DLLs incl. fallback)
d = m['dedup']
assert d['module']['object'] == 'obj/aot-instances.dll.o'
assert d['module']['llvmObject'] == 'obj/aot-instances.dll-llvm.o'
assert d['module']['addedMethods'] > 0 and d['module']['compiled'] > 0
assert d['module']['textBytes'] == d['module']['mainTextBytes'] + d['module']['llvmTextBytes']
assert os.path.isfile(os.path.join(aot, 'obj', 'aot-instances.dll.o'))
assert os.path.isfile(os.path.join(aot, 'obj', 'aot-instances.dll-llvm.o'))
assert 'aot-instances.dll' not in modules and not os.path.exists(os.path.join(aot, 'romfs', 'aot-instances.dll'))

# Totals add up: fallback main text is in llvmMainTextBytes, no LLVM text
t = m['totals']
assert t['textBytes'] == t['moduleTextBytes'] + t['dedupTextBytes']
assert t['textBytes'] == t['llvmMainTextBytes'] + t['llvmTextBytes'], (t['textBytes'], t['llvmMainTextBytes'], t['llvmTextBytes'])
assert m['llvm']['textBytes'] == t['textBytes']
assert m['llvm']['mainTextBytes'] == t['llvmMainTextBytes']
assert m['llvm']['llvmTextBytes'] == t['llvmTextBytes']
assert t['objectBytes'] == t['moduleObjectBytes'] + t['dedupObjectBytes']
assert t['compiledMethods'] == t['moduleCompiledMethods'] + t['dedupCompiledMethods']

# CALL26 budget estimate / per-extra-module size report
b = m['budget']
assert b['call26WindowBytes'] == 134217728
assert b['aotTextBytes'] == t['textBytes']
assert b['estimatedElfTextBytes'] == t['textBytes'] + b['nativeElfTextBytesAssumed']
assert b['estimatedMethodTableBytes'] == (t['compiledMethods'] * 9) // 2
assert b['estimatedHeadroomBytes'] == 134217728 - b['estimatedElfTextBytes'] - b['estimatedMethodTableBytes']
assert b['status'] == 'ok' and b['estimatedHeadroomBytes'] > 12 * 1024 * 1024
assert b['extrasTextBytes'] == t['extraTextBytes']
assert b['largestExtraModules'], 'largestExtraModules missing extras'
fb_rows = [r for r in b['largestExtraModules'] if r['fileName'] == '0Harmony.dll']
assert fb_rows and fb_rows[0]['aotBackend'] == 'mono' and 'llvmTextBytes' not in fb_rows[0], fb_rows
mod_rows = [r for r in b['largestExtraModules'] if r['fileName'] == 'Mod.dll']
assert mod_rows and mod_rows[0]['aotBackend'] == 'llvm' and mod_rows[0]['llvmTextBytes'] > 0, mod_rows

# aot-llvm.tsv / aot-llvm-fallback.tsv
tsv = [l.split('\x1f') for l in open(os.path.join(aot, 'aot-llvm.tsv'), encoding='utf-8').read().splitlines() if l]
assert all(len(r) == 9 for r in tsv)
tsv_names = [r[0] for r in tsv]
assert len(tsv_names) == n_modules - 2, tsv_names
assert '0Harmony.dll' not in tsv_names and odd_name not in tsv_names
assert 'hello.dll' in tsv_names and 'Mod.dll' in tsv_names
fb_tsv = [l.split('\x1f') for l in open(os.path.join(aot, 'aot-llvm-fallback.tsv'), encoding='utf-8').read().splitlines() if l]
assert all(len(r) == 2 for r in fb_tsv)
assert set(r[0] for r in fb_tsv) == expected_fallback

# Registration header: CoreLib first, dedup container last, 0Harmony registered
hdr = open(os.path.join(aot, 'mono_aot_modules.h'), encoding='utf-8').read()
syms = re.findall(r'STATIC_MONO_SYM\(([^)]+)\);', hdr)
assert syms[0] == 'mono_aot_module_System_Private_CoreLib_info'
assert syms[-1] == 'mono_aot_module_aot_instances_info'
assert len(syms) == n_modules + 1, len(syms)
assert 'mono_aot_module_0Harmony_info' in syms

# Object symbol evidence via nm
def nm(args):
    out = subprocess.run(['aarch64-none-elf-nm'] + args, capture_output=True, text=True)
    return out.stdout

h_syms = nm([os.path.join(aot, 'obj', '0Harmony.o')])
assert 'mono_aot_module_0Harmony_info' in h_syms, h_syms[:500]
assert re.search(r'\bmono_aot_0Harmony_', h_syms), 'standard-backend method symbols missing in 0Harmony.o'
assert '0Harmony_HarmonyLib' not in h_syms.replace('mono_aot_0Harmony_', ''), 'LLVM-style un-prefixed method symbols in 0Harmony.o'
dedup_llvm_syms = nm([os.path.join(aot, 'obj', 'aot-instances.dll-llvm.o')])
assert 'aot_instances_HarmonyLib_Box_1_T_INT_Get' in dedup_llvm_syms, dedup_llvm_syms[:2000]
assert '0Harmony_' not in dedup_llvm_syms.replace('aot_instances_', ''), 'digit-leading symbol in dedup sidecar'
mod_llvm_syms = nm([os.path.join(aot, 'obj', 'Mod-llvm.o')])
assert 'Mod_FixtureMod_ModEntry_Run' in mod_llvm_syms, mod_llvm_syms[:2000]

# Logs: no assembler failure in the final 0Harmony log; retry marker for InnerAlias only
h_log = open(os.path.join(aot, 'logs', '0Harmony.log'), encoding='utf-8', errors='replace').read()
assert 'Compiled:' in h_log and 'Error:' not in h_log and 'retrying with the standard Mono AOT backend' not in h_log, h_log[-1500:]
odd_log = open(os.path.join(aot, 'logs', odd_name[:-4] + '.log'), encoding='utf-8', errors='replace').read()
if odd_name == 'InnerAlias.dll':
    assert 'retrying with the standard Mono AOT backend' in odd_log, odd_log[-1500:]
    assert 'unexpected characters following instruction' in odd_log
assert 'Linking symbol' in odd_log or 'mono_aot_module_0Inner_info' in odd_log
print('AOT-LLVM-HARMONY-FALLBACK-CHECK: PASS text=%d (main=%d llvm=%d) sidecars=%d fallback=%s' % (
    t['textBytes'], t['llvmMainTextBytes'], t['llvmTextBytes'], len(sidecars), fallback_names))
PYEOF

cat > "$SCRATCH/assert_link.py" <<'PYEOF'
import json
import os
import sys

root = sys.argv[1]
work = os.path.join(root, 'work-harmony')
link = os.path.join(work, 'build', 'link')
aot = os.path.join(work, 'build', 'aot')
am = json.load(open(os.path.join(aot, 'aot-manifest.json'), encoding='utf-8'))
lm = json.load(open(os.path.join(link, 'link-manifest.json'), encoding='utf-8'))
assert lm['status'] == 'complete'
assert lm['aotDedup'] is True
assert lm['aotObjects'] == len(am['modules']) + 1, (lm['aotObjects'], len(am['modules']))
assert lm['llvm']['enabled'] is True and lm['llvm']['backend'] == 'llvm'
assert lm['llvm']['sidecars'] == am['llvm']['sidecarCount'], (lm['llvm']['sidecars'], am['llvm']['sidecarCount'])
fb = [x['fileName'] for x in am['llvm']['fallbackModules']]
assert lm['llvm']['fallbackModules'] == fb, (lm['llvm'].get('fallbackModules'), fb)
assert '0Harmony.dll' in fb
nro = os.path.join(link, 'StardewMAPI-nx.nro')
assert os.path.isfile(nro) and os.path.getsize(nro) > 0
magic = open(nro, 'rb').read(0x14)[0x10:0x14]
assert magic == b'NRO0', magic
elf = os.path.join(link, 'StardewMAPI-nx.elf')
mp = os.path.join(link, 'StardewMAPI-nx.map')
assert os.path.isfile(elf) and os.path.isfile(mp)
text = open(mp, encoding='utf-8', errors='replace').read()
for sym in ('mono_aot_module_0Harmony_info', 'mono_aot_module_Mod_info', 'mono_aot_module_aot_instances_info',
            'aot_instances_HarmonyLib_Box_1_T_INT_Get', 'Mod_FixtureMod_ModEntry_Run'):
    assert sym in text, 'symbol missing from link map: ' + sym
notes = ' '.join(lm.get('notes', []))
assert 'LLVM AOT fallback' in notes and '0Harmony.dll' in notes, notes
c = lm['call26']
assert c['windowBytes'] == 134217728
# Method tables are co-located with each module's code in .text
# (.text.mono_aot_tables, docs/research/call26-mitigation.md): every entry is
# a direct branch measured from the ELF method_addresses words, no veneers.
assert c['layout'] == 'colocated', c
assert c['methodTablesSection'] == '.text', c
assert c['tableEntries'] > 0 and c['maxDisplacementBytes'] > 0, c
assert c['veneerTargets'] == 0, c
assert c['headroomBytes'] == c['windowBytes'] - c['maxDisplacementBytes'], c
assert c['headroomBytes'] > 0 and c['textBytes'] > 0
assert c['status'] == 'ok', c
print('LINK-LLVM-HARMONY-FALLBACK-CHECK: PASS nro=%d bytes sidecars=%d fallback=%s call26_headroom=%d' % (
    os.path.getsize(nro), lm['llvm']['sidecars'], fb, c['headroomBytes']))
PYEOF

cat > "$SCRATCH/run.sh" <<'EOF'
#!/bin/bash
set -euo pipefail
. /opt/devkitpro/devkita64.sh
export PATH="$DEVKITPRO/devkitA64/bin:$DEVKITPRO/tools/bin:$PATH"
export DOTNET_CLI_HOME=/tmp/dotnet-home DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
cd /work/src
dotnet build App/App.csproj -c Debug -nologo -v:q -o /work/build-out > /work/build.log 2>&1 || { tail -40 /work/build.log; exit 1; }
dotnet build Odd/Odd.csproj -c Debug -nologo -v:q -o /work/build-odd > /work/build-odd.log 2>&1 || { tail -40 /work/build-odd.log; exit 1; }
mkdir -p /work/game /work/extras
cp /work/build-out/hello.dll /work/game/
cp /work/build-out/Mod.dll /work/extras/
cp /work/build-out/0Harmony.dll /work/extras/
cp /work/build-odd/0Inner.dll /work/extras/InnerAlias.dll
ls -la /work/game /work/extras

AOT=/repo/scripts/stage_aot.sh
LINK=/repo/scripts/stage_link.sh
echo "== stage_aot --llvm --aot-dedup (0Harmony.dll fallback) =="
bash "$AOT" --workdir /work/work-harmony --assemblies-dir /work/game --extra-assemblies-dir /work/extras --no-bcl-patch --llvm --aot-dedup > /work/aot.log 2>&1 || { tail -80 /work/aot.log; exit 1; }
tail -n 14 /work/aot.log
grep -E 'LLVM fallback|fallback module|standard backend' /work/aot.log | head -12 || true
python3 /work/assert.py /work

echo "== stage_link (mixed LLVM + standard-backend fallback) =="
DEFAULT_ASSEMBLY=/hello.dll bash "$LINK" --workdir /work/work-harmony --out-dir /work/work-harmony/build/link --version 0.1.0-harmony-llvm > /work/link.log 2>&1 || { tail -80 /work/link.log; exit 1; }
tail -n 10 /work/link.log
python3 /work/assert_link.py /work

echo "== stage_link negative checks =="
cd /work/work-harmony/build
# 1) missing sidecar for an LLVM module (hello.dll)
rm -rf aot-neg-missing-sidecar
cp -a aot aot-neg-missing-sidecar
rm -f aot-neg-missing-sidecar/obj/hello-llvm.o
if DEFAULT_ASSEMBLY=/hello.dll bash "$LINK" --workdir /work/work-harmony --aot-dir /work/work-harmony/build/aot-neg-missing-sidecar --out-dir /work/work-harmony/build/link-neg1 --version neg > /work/neg1.log 2>&1; then echo "missing-sidecar link unexpectedly succeeded"; exit 1; fi
grep -q 'main AOT object without its LLVM sidecar' /work/neg1.log || { cat /work/neg1.log; exit 1; }
echo "NEG-MISSING-SIDECAR: PASS"

# 2) sidecar present for a fallback module (0Harmony.dll)
rm -rf aot-neg-fallback-sidecar
cp -a aot aot-neg-fallback-sidecar
cp -a aot-neg-fallback-sidecar/obj/hello-llvm.o aot-neg-fallback-sidecar/obj/0Harmony-llvm.o
if DEFAULT_ASSEMBLY=/hello.dll bash "$LINK" --workdir /work/work-harmony --aot-dir /work/work-harmony/build/aot-neg-fallback-sidecar --out-dir /work/work-harmony/build/link-neg2 --version neg > /work/neg2.log 2>&1; then echo "fallback-sidecar link unexpectedly succeeded"; exit 1; fi
grep -q 'listed in llvm.fallbackModules but has an LLVM sidecar' /work/neg2.log || { cat /work/neg2.log; exit 1; }
echo "NEG-FALLBACK-SIDECAR: PASS"

# 3) manifest does not list the sidecar-less module as fallback
rm -rf aot-neg-unlisted
cp -a aot aot-neg-unlisted
python3 - <<'PY'
import json
p = '/work/work-harmony/build/aot-neg-unlisted/aot-manifest.json'
m = json.load(open(p))
m['llvm']['fallbackModules'] = [x for x in m['llvm']['fallbackModules'] if x['fileName'] != '0Harmony.dll']
m['llvm']['fallbackCount'] = len(m['llvm']['fallbackModules'])
json.dump(m, open(p, 'w'), indent=2)
PY
if DEFAULT_ASSEMBLY=/hello.dll bash "$LINK" --workdir /work/work-harmony --aot-dir /work/work-harmony/build/aot-neg-unlisted --out-dir /work/work-harmony/build/link-neg3 --version neg > /work/neg3.log 2>&1; then echo "unlisted-fallback link unexpectedly succeeded"; exit 1; fi
grep -q 'main AOT object without its LLVM sidecar' /work/neg3.log || { cat /work/neg3.log; exit 1; }
echo "NEG-UNLISTED-FALLBACK: PASS"

echo "HARMONY-LLVM-FALLBACK-CHECK: ALL PASS"
EOF

sed -i 's/\r$//' "$SCRATCH/run.sh" "$SCRATCH/assert.py" "$SCRATCH/assert_link.py" 2>/dev/null || true
echo "[harmony-llvm-fallback-check] image=$IMAGE scratch=$SCRATCH"
MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' docker run --rm --platform linux/amd64 \
    -v "$HOST_REPO:/repo:ro" -v "$HOST_SCRATCH:/work" \
    --entrypoint /bin/bash "$IMAGE" /work/run.sh
echo "[harmony-llvm-fallback-check] PASS"

# Optional NeXium boot of the linked fixture NRO (host side, not available inside the toolchain image).
if [[ "${STARDEWMAPI_NX_FALLBACK_BOOT:-0}" == "1" && -n "${STARDEWMAPI_NX_NEXIUM_EXE:-}" && -x "$STARDEWMAPI_NX_NEXIUM_EXE" ]]; then
    NRO="$SCRATCH/work-harmony/build/link/StardewMAPI-nx.nro"
    DATA="$SCRATCH/nexium-data"
    mkdir -p "$DATA/logs" "$DATA/NRO" "$DATA/firmware" "$DATA/nand" "$DATA/shader_cache" "$DATA/sdmc/switch/StardewMAPI-nx" "$DATA/appdata/NeXium/logs"
    rm -f "$DATA/NRO/StardewMAPI-nx.nro" "$DATA"/logs/nexium-*.log "$DATA/sdmc/switch/StardewMAPI-nx/hello.log"
    export NEXIUM_DATA_ROOT="$DATA" APPDATA="$DATA/appdata" NEXIUM_DIAG=lite NEXIUM_LOG_LEVEL=debug NEXIUM_CPU_BACKEND=dynarmic
    ( cd "$(dirname "$STARDEWMAPI_NX_NEXIUM_EXE")" && "$STARDEWMAPI_NX_NEXIUM_EXE" "$NRO" > "$SCRATCH/nexium-boot.log" 2>&1 & echo $! > "$SCRATCH/nexium.pid" )
    for _ in $(seq 1 80); do
        sleep 0.5
        if [[ -f "$DATA/sdmc/switch/StardewMAPI-nx/hello.log" ]] && grep -q 'HARMONY_LLVM_FALLBACK_OK' "$DATA/sdmc/switch/StardewMAPI-nx/hello.log"; then break; fi
    done
    kill "$(cat "$SCRATCH/nexium.pid")" 2>/dev/null || true
    wait 2>/dev/null || true
    echo "--- hello.log ---"
    cat "$DATA/sdmc/switch/StardewMAPI-nx/hello.log" 2>/dev/null || echo "(no hello.log)"
    grep -q 'HARMONY_LLVM_FALLBACK_OK result=43 box=42 last=fixture.mod|FixtureMod.Target::Run()|prefix|FixtureMod.Patch:Prefix' "$DATA/sdmc/switch/StardewMAPI-nx/hello.log"
    echo "[harmony-llvm-fallback-check] NEXIUM BOOT: PASS"
fi
