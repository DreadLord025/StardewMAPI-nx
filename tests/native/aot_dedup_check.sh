#!/usr/bin/env bash
# aot_dedup_check.sh - regression check for scripts/stage_aot.sh --aot-dedup and
# the default nodebug AOT flag (toolchain image + Docker required).
#
# Builds a tiny 2-assembly fixture (hello.dll + DedupLib.dll, both using
# value-type generics/Span/List and a caught exception), runs stage_aot.sh
# three times (debug flags, default nodebug, --aot-dedup + nodebug) and asserts
# the manifest/object/header contract without linking or booting:
#   - default flags include nodebug and drop .rodata (not .text) vs debug flags;
#   - --aot-dedup: dedup.enabled=true, obj/aot-instances.dll.o exists,
#     mono_aot_module_aot_instances_info is last in mono_aot_modules.h (CoreLib
#     first), aot-instances.dll is not in romfs/, totals/.text shrink, the
#     aot-instances object exists and its .text is counted in totals;
#   - non-dedup: dedup.enabled=false and aotObjectCount == modulesOk;
#   - AOT_DEDUP=bad and dedup-skip in AOT_FLAGS fail; --dry-run --aot-dedup is 0.
# Optional (env STARDEWMAPI_NX_LLVM_AOT_DIR=/path/to/llvm-aot-compiler): also
# compiles the fixture with --llvm --aot-dedup and asserts the combined LLVM +
# dedup manifest contract (llvm + dedup blocks, 12 main + 12 *-llvm.o sidecars
# incl. obj/aot-instances.dll[-llvm].o, header symbols, combined totals).
# With the default .NET 10 LTS Release mono-nx SDK image (stardewmapi-nx-toolchain:20260219-rel3-sdk-net10)
# the LLVM compiler is bundled in the SDK, so the --llvm checks run without
# STARDEWMAPI_NX_LLVM_AOT_DIR; with the legacy rel-3 image they run only when
# STARDEWMAPI_NX_LLVM_AOT_DIR is set.
#
# Usage: bash tests/native/aot_dedup_check.sh
# Env: STARDEWMAPI_NX_TOOLCHAIN_IMAGE (default stardewmapi-nx-toolchain:20260219-rel3-sdk-net10)
#      STARDEWMAPI_NX_TEST_DIR (optional scratch dir; default mktemp -d)
#      STARDEWMAPI_NX_LLVM_AOT_DIR (optional LLVM AOT compiler dir for the --llvm --aot-dedup check)
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
IMAGE="${STARDEWMAPI_NX_TOOLCHAIN_IMAGE:-stardewmapi-nx-toolchain:20260219-rel3-sdk-net10}"
SCRATCH="${STARDEWMAPI_NX_TEST_DIR:-$(mktemp -d 2>/dev/null || mktemp -d -t aot-dedup)}"
mkdir -p "$SCRATCH/src/App" "$SCRATCH/src/DedupLib"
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
cat > "$SCRATCH/src/DedupLib/DedupLib.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net9.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>disable</Nullable>
    <AssemblyName>DedupLib</AssemblyName>
    <GenerateDocumentationFile>false</GenerateDocumentationFile>
  </PropertyGroup>
  <ItemGroup><SupportedPlatform Include="libnx" /></ItemGroup>
</Project>
EOF
cat > "$SCRATCH/src/DedupLib/Gen.cs" <<'EOF'
using System;
using System.Collections.Generic;
namespace DedupLib;
public struct Pair<T> where T : IComparable<T>
{
    public T First; public T Second;
    public Pair(T a, T b) { First = a; Second = b; }
    public T Max() => First.CompareTo(Second) >= 0 ? First : Second;
}
public static class Gen
{
    public static int SumInts(IEnumerable<int> items) { int s = 0; foreach (int v in items) s += v; return s; }
    public static T MaxOf<T>(ReadOnlySpan<T> span) where T : IComparable<T>
    { T best = span[0]; for (int i = 1; i < span.Length; i++) if (span[i].CompareTo(best) > 0) best = span[i]; return best; }
    public static int FindIndex<T>(T[] a, T v) where T : IEquatable<T>
    { for (int i = 0; i < a.Length; i++) if (a[i].Equals(v)) return i; return -1; }
    public static int ThrowDepth(int d) { if (d <= 0) throw new InvalidOperationException("boom"); return ThrowDepth(d - 1) + 1; }
    public static long DirectCallSum(int n)
    {
        var list = new List<int>(); for (int i = 1; i <= n; i++) list.Add(i);
        Span<int> values = stackalloc int[] { n, 3, 9, 7 };
        int max = MaxOf<int>(values); var pair = new Pair<int>(n, max);
        return SumInts(list) + pair.Max() + FindIndex(list.ToArray(), 7) + MaxOf<int>(new[] { 1, 2, 3 });
    }
}
EOF
cat > "$SCRATCH/src/App/App.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>disable</Nullable>
    <AssemblyName>hello</AssemblyName>
    <GenerateDocumentationFile>false</GenerateDocumentationFile>
  </PropertyGroup>
  <ItemGroup>
    <SupportedPlatform Include="libnx" />
    <ProjectReference Include="..\DedupLib\DedupLib.csproj" />
  </ItemGroup>
</Project>
EOF
cat > "$SCRATCH/src/App/Program.cs" <<'EOF'
using System;
using System.Collections.Generic;
using System.Linq;
using DedupLib;
internal static class Program
{
    private static int Main()
    {
        var ints = new List<int> { 5, 3, 9, 1, 7, 2, 8 };
        Span<int> span = stackalloc int[] { 4, 11, 7, 9 };
        Span<short> shorts = stackalloc short[] { 2, 5, 1, 4 };
        int maxInt = Gen.MaxOf<int>(span);
        short maxShort = Gen.MaxOf<short>(shorts);
        var pairLong = new Pair<long>(100L, 42L);
        int idx = Gen.FindIndex(new[] { 10, 20, 30, 40, 50 }, 40);
        int linqSum = ints.Where(x => x > 2).OrderBy(x => x).Sum();
        var dict = new Dictionary<int, string> { [1] = "one", [2] = "two" };
        long direct = Gen.DirectCallSum(100);
        int[] arr = new int[64];
        for (int i = 0; i < arr.Length; i++) arr[i] = (i * 37) % 64;
        Array.Sort(arr);
        int spanSearch = ints.ToArray().AsSpan().IndexOf(9);
        string stack = "none";
        try { Gen.ThrowDepth(4); }
        catch (Exception ex) { stack = ex.GetType().Name + ":" + ex.Message + "|" + (ex.StackTrace ?? "").Replace('\n', ' '); }
        int checksum = Gen.SumInts(ints) + maxInt + maxShort + (int)pairLong.Max() + idx + linqSum + (int)direct + spanSearch + arr[0] + arr[63];
        Console.WriteLine($"joined={string.Join("|", dict.Select(kv => $"{kv.Key}={kv.Value}"))} stack={stack}");
        Console.WriteLine($"DEDUP_HELLO_OK checksum={checksum}");
        return 0;
    }
}
EOF

cat > "$SCRATCH/assert.py" <<'EOF'
import json, os, re, struct, sys
root = sys.argv[1]

def sec_size(path, want):
    d = open(path, 'rb').read()
    off = struct.unpack_from('<Q', d, 0x28)[0]
    es, n, si = struct.unpack_from('<HHH', d, 0x3a)
    sh = [struct.unpack_from('<IIQQQQIIQQ', d, off + i * es) for i in range(n)]
    stb = d[sh[si][4]:sh[si][4] + sh[si][5]]
    for nm, ty, fl, ad, o, sz, lk, inf, al, en in sh:
        e = stb.index(b'\0', nm)
        if stb[nm:e].decode() == want:
            return sz
    return 0

def manifest(w):
    return json.load(open(os.path.join(root, w, 'build', 'aot', 'aot-manifest.json')))

def objs(prefix):
    d = os.path.join(root, prefix, 'build', 'aot', 'obj')
    t = sum(sec_size(os.path.join(d, f), '.text') for f in os.listdir(d) if f.endswith('.o'))
    r = sum(sec_size(os.path.join(d, f), '.rodata') for f in os.listdir(d) if f.endswith('.o'))
    return t, r

base, debug, dedup = manifest('work-base'), manifest('work-debug'), manifest('work-dedup')
bt, br = objs('work-base'); dt, dr = objs('work-debug'); xt, xr = objs('work-dedup')
print('base(nodebug): text=%d rodata=%d' % (bt, br))
print('debug        : text=%d rodata=%d' % (dt, dr))
print('dedup+nodebug: text=%d rodata=%d' % (xt, xr))
assert base['flags']['nodebug'] is True and debug['flags']['nodebug'] is False
assert base['aotFlagsRaw'] == 'full,static,direct-icalls,direct-pinvoke,nodebug'
assert base['dedup'] == {'enabled': False, 'status': 'disabled'}
assert base['totals']['aotObjectCount'] == base['totals']['modulesOk'] == base['totals']['trimmedDlls'] == 11
assert bt == dt, 'nodebug must not change .text'
assert br < dr * 0.8, 'nodebug should cut .rodata by >20%% (got %.1f%%)' % (100 * (dr - br) / dr)
assert debug['dedup']['enabled'] is False

assert dedup['flags']['nodebug'] is True
d = dedup['dedup']
assert d['enabled'] is True and d['status'] == 'ok'
assert d['containerAssembly'] == 'aot-instances.dll'
assert d['generatedContainer']['methodDefs'] == 0 and d['generatedContainer']['romfsRequired'] is False
assert d['module']['primarySymbol'] == 'mono_aot_module_aot_instances_info'
assert d['module']['eagerLoad'] is True and d['module']['addedMethods'] > 0
assert d['module']['object'] == 'obj/aot-instances.dll.o'
assert os.path.isfile(os.path.join(root, 'work-dedup', 'build', 'aot', 'obj', 'aot-instances.dll.o'))
assert not os.path.exists(os.path.join(root, 'work-dedup', 'build', 'aot', 'romfs', 'aot-instances.dll'))
hdr = open(os.path.join(root, 'work-dedup', 'build', 'aot', 'mono_aot_modules.h')).read()
syms = re.findall(r'STATIC_MONO_SYM\(([^)]+)\);', hdr)
assert syms[0] == 'mono_aot_module_System_Private_CoreLib_info'
assert syms[-1] == 'mono_aot_module_aot_instances_info' and len(syms) == 12
assert dedup['totals']['aotObjectCount'] == 12
assert dedup['totals']['textBytes'] == dedup['totals']['moduleTextBytes'] + dedup['totals']['dedupTextBytes']
assert dedup['totals']['dedupTextBytes'] == d['module']['textBytes'] == sec_size(os.path.join(root, 'work-dedup', 'build', 'aot', 'obj', 'aot-instances.dll.o'), '.text')
assert dedup['totals']['textBytes'] == xt and xt < bt, 'dedup should reduce total .text (%d vs %d)' % (xt, bt)
assert dedup['totals']['compiledMethods'] == dedup['totals']['moduleCompiledMethods'] + dedup['totals']['dedupCompiledMethods']
assert dedup['totals']['romfsDllBytes'] == base['totals']['romfsDllBytes']
print('AOT-DEDUP-CHECK: PASS')
EOF

cat > "$SCRATCH/assert_llvm.py" <<'EOF'
import json, os, re, sys
root = sys.argv[1]
m = json.load(open(os.path.join(root, 'work-both', 'build', 'aot', 'aot-manifest.json')))
aot = os.path.join(root, 'work-both', 'build', 'aot')
assert m['flags']['nodebug'] is True
assert m['dedup']['enabled'] is True and m['dedup']['status'] == 'ok' and m['dedup']['backend'] == 'llvm'
assert m['llvm']['enabled'] is True and m['llvm']['backend'] == 'llvm'
assert m['totals']['trimmedDlls'] == 11 and m['totals']['aotObjectCount'] == 12
assert m['dedup']['module']['object'] == 'obj/aot-instances.dll.o'
assert m['dedup']['module']['llvmObject'] == 'obj/aot-instances.dll-llvm.o'
assert m['dedup']['module']['llvmTextBytes'] > 0 and m['dedup']['module']['mainTextBytes'] > 0
assert m['dedup']['module']['textBytes'] == m['dedup']['module']['mainTextBytes'] + m['dedup']['module']['llvmTextBytes']
assert m['llvm']['sidecarCount'] == 12 and m['totals']['llvmSidecars'] == 12
assert m['llvm']['dedup']['enabled'] is True and m['llvm']['dedup']['sidecar'] == 'obj/aot-instances.dll-llvm.o'
objs = [f for f in os.listdir(os.path.join(aot, 'obj')) if f.endswith('.o')]
mains = [f for f in objs if not f.endswith('-llvm.o')]
sidecars = [f for f in objs if f.endswith('-llvm.o')]
assert len(mains) == 12 and len(sidecars) == 12, (len(mains), len(sidecars))
assert 'aot-instances.dll.o' in mains and 'aot-instances.dll-llvm.o' in sidecars
for s in sidecars:
    assert s[:-len('-llvm.o')] + '.o' in mains, 'sidecar without main object: ' + s
for x in mains:
    assert x[:-len('.o')] + '-llvm.o' in sidecars, 'main object without sidecar: ' + x
assert not os.path.exists(os.path.join(aot, 'romfs', 'aot-instances.dll'))
hdr = open(os.path.join(aot, 'mono_aot_modules.h')).read()
syms = re.findall(r'STATIC_MONO_SYM\(([^)]+)\);', hdr)
assert syms[0] == 'mono_aot_module_System_Private_CoreLib_info' and syms[-1] == 'mono_aot_module_aot_instances_info' and len(syms) == 12
t = m['totals']
assert t['textBytes'] == t['moduleTextBytes'] + t['dedupTextBytes']
assert t['dedupTextBytes'] == t['dedupMainTextBytes'] + t['dedupLlvmTextBytes'] == m['dedup']['module']['textBytes']
assert t['textBytes'] == t['llvmMainTextBytes'] + t['llvmTextBytes'] == m['llvm']['textBytes']
assert t['compiledMethods'] == t['moduleCompiledMethods'] + t['dedupCompiledMethods']
assert t['objectBytes'] == t['moduleObjectBytes'] + t['dedupObjectBytes']
assert t['llvmObjectBytes'] == m['llvm']['sidecarBytes'] == m['dedup']['module']['llvmObjectBytes'] + sum(
    os.path.getsize(os.path.join(aot, 'obj', s)) for s in sidecars if s != 'aot-instances.dll-llvm.o')
print('AOT-LLVM-DEDUP-CHECK: PASS text=%d (main=%d llvm=%d) sidecars=%d' % (t['textBytes'], t['llvmMainTextBytes'], t['llvmTextBytes'], len(sidecars)))
EOF

cat > "$SCRATCH/run.sh" <<'EOF'
#!/bin/bash
set -euo pipefail
export DOTNET_CLI_HOME=/tmp/dotnet-home DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
cd /work/src
dotnet build App/App.csproj -c Debug -nologo -v:q -o /work/out > /work/build.log 2>&1 || { tail -30 /work/build.log; exit 1; }
AOT=/repo/scripts/stage_aot.sh
AOT_FLAGS=full,static,direct-icalls,direct-pinvoke bash "$AOT" --workdir /work/work-debug --assemblies-dir /work/out --no-bcl-patch > /work/debug.log 2>&1
bash "$AOT" --workdir /work/work-base --assemblies-dir /work/out --no-bcl-patch > /work/base.log 2>&1
bash "$AOT" --workdir /work/work-dedup --assemblies-dir /work/out --no-bcl-patch --aot-dedup > /work/dedup.log 2>&1
python3 /work/assert.py /work
# negative/validation checks (must fail before touching any toolchain)
if AOT_DEDUP=bad bash "$AOT" --workdir /work/nope --dry-run > /work/neg1.log 2>&1; then echo "AOT_DEDUP=bad unexpectedly succeeded"; exit 1; fi
if AOT_FLAGS=full,static,direct-icalls,direct-pinvoke,dedup-skip bash "$AOT" --workdir /work/nope --dry-run > /work/neg2.log 2>&1; then echo "dedup-skip in AOT_FLAGS unexpectedly succeeded"; exit 1; fi
AOT_DEDUP=1 bash "$AOT" --workdir /work/work-dry --assemblies-dir /work/out --no-bcl-patch --dry-run > /work/dry.log 2>&1
grep -q 'dry-run: --aot-dedup' /work/dry.log
[ ! -e /work/work-dry ]
echo "AOT-DEDUP-DRY-RUN: PASS"
# LLVM AOT compiler: mounted component (/llvm) or bundled in the SDK (Release SDK).
SDK_DT=/opt/mono-nx-sdk/dotnet_runtime
SDK_CFG=Release
[ -d "$SDK_DT/artifacts/bin/runtime/net10.0-libnx-Release-arm64" ] || [ -d "$SDK_DT/artifacts/bin/runtime/net9.0-libnx-Release-arm64" ] || SDK_CFG=Debug
SDK_LLVM="$SDK_DT/artifacts/bin/mono/linux.x64.$SDK_CFG/cross/linux-x64/libnx-arm64"
llvm_args=()
have_llvm=0
if [ -x /llvm/mono-aot-cross ]; then
  have_llvm=1
  llvm_args=(--llvm-aot-dir /llvm)
elif [ -f "$SDK_LLVM/opt" ] && [ -f "$SDK_LLVM/llc" ] && LD_LIBRARY_PATH="$SDK_LLVM" "$SDK_LLVM/mono-aot-cross" --version 2>/dev/null | grep -Eq 'LLVM:[[:space:]]+yes'; then
  have_llvm=1
  echo "LLVM AOT compiler: SDK-bundled $SDK_LLVM"
fi
if [ "$have_llvm" = 1 ]; then
  bash "$AOT" --workdir /work/work-dry-llvm --assemblies-dir /work/out --no-bcl-patch --llvm "${llvm_args[@]}" --dry-run > /work/dry-llvm.log 2>&1
  grep -q 'LLVM AOT: enabled' /work/dry-llvm.log
  [ ! -e /work/work-dry-llvm ]
  echo "AOT-LLVM-DRY-RUN: PASS"
  bash "$AOT" --workdir /work/work-both --assemblies-dir /work/out --no-bcl-patch --llvm "${llvm_args[@]}" --aot-dedup > /work/both.log 2>&1 || { tail -40 /work/both.log; exit 1; }
  python3 /work/assert_llvm.py /work
  echo "AOT-LLVM-DEDUP-CHECK: PASS"
fi
EOF

echo "[aot-dedup-check] image=$IMAGE scratch=$SCRATCH"
# The Release SDK image bundles the LLVM AOT compiler in /opt/mono-nx-sdk; the
# check below picks it up automatically. STARDEWMAPI_NX_LLVM_AOT_DIR additionally
# bind-mounts an external component at /llvm (for the legacy rel-3 image).
LLVM_DOCKER_ARGS=()
if [[ -n "${STARDEWMAPI_NX_LLVM_AOT_DIR:-}" ]]; then
    if [[ ! -f "$STARDEWMAPI_NX_LLVM_AOT_DIR/mono-aot-cross" ]]; then
        echo "[aot-dedup-check] STARDEWMAPI_NX_LLVM_AOT_DIR is not an LLVM AOT compiler dir: $STARDEWMAPI_NX_LLVM_AOT_DIR" >&2
        exit 1
    fi
    if command -v cygpath >/dev/null 2>&1; then
        HOST_LLVM="$(cygpath -m "$STARDEWMAPI_NX_LLVM_AOT_DIR")"
    else
        HOST_LLVM="$STARDEWMAPI_NX_LLVM_AOT_DIR"
    fi
    LLVM_DOCKER_ARGS=(-v "$HOST_LLVM:/llvm:ro")
    echo "[aot-dedup-check] LLVM AOT compiler: $STARDEWMAPI_NX_LLVM_AOT_DIR (also running --llvm --aot-dedup check)"
fi
# Heredocs above may carry CRLF when the script itself is checked out on Windows.
sed -i 's/\r$//' "$SCRATCH/run.sh" "$SCRATCH/assert.py" "$SCRATCH/assert_llvm.py" 2>/dev/null || true
MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' docker run --rm --platform linux/amd64 \
    -v "$HOST_REPO:/repo:ro" -v "$HOST_SCRATCH:/work" "${LLVM_DOCKER_ARGS[@]}" \
    --entrypoint /bin/bash "$IMAGE" /work/run.sh
echo "[aot-dedup-check] PASS"
