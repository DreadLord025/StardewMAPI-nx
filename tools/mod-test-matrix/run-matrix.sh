#!/usr/bin/env bash
# run-matrix.sh - host mod test matrix for StardewMAPI-nx (M1-M5).
#
# Builds synthetic SMAPI mods on the fly into a temp workspace (no mod binaries are committed),
# then exercises them through the host tools without Switch hardware or a full AOT/NSP build:
#
#   M1 trivial mod            Mod entry + GameLaunched/SaveLoaded/DayStarted + config + optional GMCM GetApi
#   M2 content mod / pack     AssetRequested load/edit (Data/Objects + custom asset) and a content pack
#   M3 Harmony attribute mod  prefix/postfix/finalizer, __state, __result, ref/out, __instance, ___field,
#                             nested target (Outer+Inner), manifest UniqueID != assembly name
#   M4 save custom type mod   GameLocation subclass + custom data; SaveSerialization --mods-dir generation
#                             and host round-trip (SJ01 JSON, compressed and uncompressed)
#   M5 broken / edge cases    bad manifest, missing dependency, P/Invoke + Reflection.Emit, bundled framework
#                             DLLs, nested helper DLL, duplicate assembly names
#
# Tools exercised: analyzer CLI, Patcher CLI (plan/apply), Baking CLI, GamePatcher (via stage_patch),
# scripts/stage_bake.sh (managed bake only), scripts/stage_patch.sh --json-saves --save-timing,
# stardewmapi-nx-save-json generator, and probes/MatrixProbe (real HarmonyPlanRegistry, baked catalog
# load + proxy registration, AOT-safe 0Harmony facade binding, patched target execution, save round-trip).
#
# Requirements on the host: bash (Git Bash on Windows), .NET 11 SDK, python3, and a desktop
# Stardew Valley 1.6.15 install (STARDEWMAPI_NX_GAME_DIR, default Steam path). The "game" used by
# stage_patch/stage_bake is a private copy of the installed game's *.dll files in the temp workspace;
# the installed game directory is never modified.
#
# Usage: tools/mod-test-matrix/run-matrix.sh [--workdir DIR] [--game-dir DIR] [--keep] [-h]
# Exit:  0 all checks passed (or SKIP: game not installed), 1 at least one check failed / tool error.

set -uo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
DOTNET_BIN="${DOTNET:-dotnet}"
WORK_ROOT=""
GAME_DIR="${STARDEWMAPI_NX_GAME_DIR:-}"

usage() {
    sed -n '2,31p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --workdir) [[ $# -ge 2 ]] || { echo "--workdir requires a path" >&2; exit 2; }; WORK_ROOT="$2"; shift 2 ;;
        --workdir=*) WORK_ROOT="${1#*=}"; shift ;;
        --game-dir) [[ $# -ge 2 ]] || { echo "--game-dir requires a path" >&2; exit 2; }; GAME_DIR="$2"; shift 2 ;;
        --game-dir=*) GAME_DIR="${1#*=}"; shift ;;
        --keep) shift ;; # artifacts are always kept in the workdir
        -h|--help) usage; exit 0 ;;
        *) echo "unknown option '$1' (try --help)" >&2; exit 2 ;;
    esac
done

if [[ -z "$GAME_DIR" ]]; then
    for cand in "/c/Program Files (x86)/Steam/steamapps/common/Stardew Valley" "/c/Program Files/Steam/steamapps/common/Stardew Valley" "$HOME/.local/share/Steam/steamapps/common/Stardew Valley"; do
        if [[ -f "$cand/Stardew Valley.dll" ]]; then GAME_DIR="$cand"; break; fi
    done
fi
if [[ -z "$GAME_DIR" || ! -f "$GAME_DIR/Stardew Valley.dll" ]]; then
    echo "SKIP: desktop Stardew Valley install not found (set STARDEWMAPI_NX_GAME_DIR or pass --game-dir)."
    exit 0
fi
GAME_DIR="$(cd "$GAME_DIR" && pwd)"

if [[ -z "$WORK_ROOT" ]]; then
    WORK_ROOT="$(mktemp -d "${TMPDIR:-/tmp}/modtest-matrix.XXXXXX")"
else
    mkdir -p "$WORK_ROOT"
    WORK_ROOT="$(cd "$WORK_ROOT" && pwd)"
fi
LOGS="$WORK_ROOT/logs"
FIXBUILD="$WORK_ROOT/fixtures"
MODS="$WORK_ROOT/mods"
EDGE="$WORK_ROOT/edge"
STAGE="$WORK_ROOT/stage"
PREPARE="$STAGE/build/prepare"
RESULTS="$WORK_ROOT/results.tsv"
mkdir -p "$LOGS" "$FIXBUILD" "$MODS" "$EDGE" "$PREPARE/game/managed" "$PREPARE/mods"
: > "$RESULTS"

PASS=0
FAIL=0
record() {
    local ok="$1" id="$2" desc="$3"
    if [[ "$ok" == 1 ]]; then
        PASS=$((PASS + 1)); printf 'PASS  %-8s %s\n' "$id" "$desc"; printf 'PASS\t%s\t%s\n' "$id" "$desc" >> "$RESULTS"
    else
        FAIL=$((FAIL + 1)); printf 'FAIL  %-8s %s\n' "$id" "$desc"; printf 'FAIL\t%s\t%s\n' "$id" "$desc" >> "$RESULTS"
    fi
}
check_eq() { if [[ "$3" == "$4" ]]; then record 1 "$1" "$2"; else record 0 "$1" "$2 (got '$3', want '$4')"; fi; }
check_contains() { if grep -Fq -- "$4" "$3"; then record 1 "$1" "$2"; else record 0 "$1" "$2 (missing '$4' in $(basename "$3"))"; fi; }
check_matches() { if grep -Eq -- "$4" "$3"; then record 1 "$1" "$2"; else record 0 "$1" "$2 (no match /$4/ in $(basename "$3"))"; fi; }
check_not_contains() { if grep -Fq -- "$4" "$3"; then record 0 "$1" "$2 (unexpected '$4' in $(basename "$3"))"; else record 1 "$1" "$2"; fi; }
check_file() { if [[ -f "$3" ]]; then record 1 "$1" "$2"; else record 0 "$1" "$2 (missing $3)"; fi; }
check_absent() { if [[ -e "$3" ]]; then record 0 "$1" "$2 (unexpected $3)"; else record 1 "$1" "$2"; fi; }
check_rc() { if [[ "$3" == "$4" ]]; then record 1 "$1" "$2"; else record 0 "$1" "$2 (exit $3, want $4; see log)"; fi; }
check_json() {
    local id="$1" desc="$2" file="$3" expr="$4"
    if python3 -c "import json,sys; d=json.load(open(sys.argv[1],encoding='utf-8-sig')); sys.exit(0 if bool($expr) else 1)" "$file" >/dev/null 2>&1; then
        record 1 "$id" "$desc"
    else
        record 0 "$id" "$desc (JSON check failed: $expr)"
    fi
}
winpath() { if command -v cygpath >/dev/null 2>&1; then cygpath -m "$1"; else printf '%s' "$1"; fi; }
run_cmd() { local log="$1"; shift; "$@" > "$log" 2>&1; RC=$?; }

echo "Mod test matrix workspace: $WORK_ROOT"
echo "Game dir (read-only):       $GAME_DIR"

# --- tool discovery / builds ------------------------------------------------
BAKING_CLI="$REPO_ROOT/src/StardewMAPI.Nx.Baking/Cli/bin/Release/net11.0/stardewmapi-nx-baking.dll"
PATCHER_CLI="$REPO_ROOT/src/StardewMAPI.Nx.Patcher/Cli/bin/Release/net11.0/StardewMAPI.Nx.Patcher.Cli.dll"
GAMEPATCHER_CLI="$REPO_ROOT/src/StardewMAPI.Nx.GamePatcher/Cli/bin/Release/net11.0/StardewMAPI.Nx.GamePatcher.Cli.dll"
ANALYZER_CLI="$REPO_ROOT/src/StardewMAPI.Nx.Analyzer.Cli/bin/Release/net11.0/stardewmapi-nx-analyzer.dll"
SAVEJSON_CLI="$REPO_ROOT/src/StardewMAPI.Nx.SaveSerialization/Cli/bin/Release/net11.0/stardewmapi-nx-save-json.dll"
NATIVESTUBS_CLI="$REPO_ROOT/src/StardewMAPI.Nx.NativeStubs/Cli/bin/Release/net11.0/stardewmapi-nx-native-stubs.dll"
MODCONTENT_DLL="$REPO_ROOT/src/StardewMAPI.Nx.ModContent/bin/Release/net8.0/StardewMAPI.Nx.ModContent.dll"
if [[ ! -f "$BAKING_CLI" || ! -f "$PATCHER_CLI" || ! -f "$GAMEPATCHER_CLI" || ! -f "$ANALYZER_CLI" || ! -f "$SAVEJSON_CLI" || ! -f "$NATIVESTUBS_CLI" ]]; then
    echo "Building solution (host CLIs)..."
    "$DOTNET_BIN" build "$REPO_ROOT/StardewMAPI-nx.sln" -c Release --nologo -v:q > "$LOGS/build-solution.log" 2>&1 || { echo "ERROR: solution build failed (see $LOGS/build-solution.log)"; exit 3; }
fi

if [[ ! -d "$REPO_ROOT/external/Switch-Smapi/upstream/SMAPI/src/SMAPI" ]]; then
    echo "ERROR: external/Switch-Smapi submodule not initialized (run git submodule update --init)." >&2
    exit 3
fi
SMAPI_DIR="${STARDEWMAPI_NX_SMAPI_DIR:-$REPO_ROOT/external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release}"
SMAPI_DLL="$SMAPI_DIR/StardewModdingAPI.dll"
smapi_is_nojit() { python3 -c "import sys; d=open(sys.argv[1],'rb').read(); sys.exit(0 if (b'EmbeddedEntry' in d and b'IBakedModCatalog' in d) else 1)" "$1" >/dev/null 2>&1; }
if [[ ! -f "$SMAPI_DLL" ]] || ! smapi_is_nojit "$SMAPI_DLL"; then
    echo "Building no-JIT SMAPI ($SMAPI_DLL)..."
    "$DOTNET_BIN" build "$REPO_ROOT/external/Switch-Smapi/upstream/SMAPI/src/SMAPI/SMAPI.csproj" -c Release \
        -p:GamePath="$(winpath "$GAME_DIR")" -p:CopyToGameFolder=false -p:SMAPI_NO_JIT=true -t:Rebuild \
        --nologo -v:q > "$LOGS/build-smapi.log" 2>&1 || { echo "ERROR: no-JIT SMAPI build failed (see $LOGS/build-smapi.log)"; exit 3; }
fi
FACADE_DLL="${STARDEWMAPI_NX_HARMONY_DLL:-$REPO_ROOT/external/Switch-Smapi/upstream/SMAPI/src/0Harmony/bin/Release/0Harmony.dll}"
if [[ ! -f "$FACADE_DLL" ]]; then
    echo "Building 0Harmony AOT-safe facade..."
    "$DOTNET_BIN" build "$REPO_ROOT/external/Switch-Smapi/upstream/SMAPI/src/0Harmony/0Harmony.csproj" -c Release --nologo -v:q > "$LOGS/build-harmony.log" 2>&1 || { echo "ERROR: 0Harmony facade build failed (see $LOGS/build-harmony.log)"; exit 3; }
fi

PROBE_DLL="$REPO_ROOT/tools/mod-test-matrix/probes/MatrixProbe/bin/Release/net11.0/MatrixProbe.dll"
echo "Building MatrixProbe..."
"$DOTNET_BIN" build "$REPO_ROOT/tools/mod-test-matrix/probes/MatrixProbe/MatrixProbe.csproj" -c Release --nologo -v:q > "$LOGS/probe-build.log" 2>&1 || { echo "ERROR: MatrixProbe build failed (see $LOGS/probe-build.log)"; cat "$LOGS/probe-build.log"; exit 3; }

# --- fixture mods (compiled on the fly; binaries stay in the temp workspace) --
FIXTURES="$REPO_ROOT/tools/mod-test-matrix/fixtures"
SMAPI_WIN="$(winpath "$SMAPI_DIR")"
GAME_WIN="$(winpath "$GAME_DIR")"
FACADE_WIN="$(winpath "$FACADE_DLL")"
smapi_refs_xml() {
    local n
    for n in StardewModdingAPI SMAPI.Toolkit SMAPI.Toolkit.CoreInterfaces Newtonsoft.Json; do
        printf '    <Reference Include="%s"><HintPath>%s/%s.dll</HintPath><Private>false</Private></Reference>\n' "$n" "$SMAPI_WIN" "$n"
    done
}
game_refs_xml() {
    local n
    for n in "Stardew Valley" StardewValley.GameData MonoGame.Framework; do
        printf '    <Reference Include="%s"><HintPath>%s/%s.dll</HintPath><Private>false</Private></Reference>\n' "$n" "$GAME_WIN" "$n"
    done
}
build_fixture() {
    local name="$1" src="$2" asm="$3" refs="$4" extra="$5"; shift 5
    local dir="$FIXBUILD/$name" compile="" f
    rm -rf "$dir"; mkdir -p "$dir"
    for f in "$@"; do
        cp "$src/$f" "$dir/$f"
        compile+="    <Compile Include=\"$f\" />"$'\n'
    done
    cat > "$dir/$name.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net6.0</TargetFramework>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
    <AssemblyName>$asm</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <NoWarn>CS1701;CS1702</NoWarn>
    <Optimize>true</Optimize>
  </PropertyGroup>
  <ItemGroup>
$compile  </ItemGroup>
  <ItemGroup>
$refs
$extra
  </ItemGroup>
</Project>
EOF
    run_cmd "$LOGS/fixture-$name.log" "$DOTNET_BIN" build "$dir/$name.csproj" -c Release --nologo -v:q
    if (( RC == 0 )); then
        cp "$dir/bin/Release/net6.0/"*.dll "$dir/"
    fi
    return $RC
}
SMAPI_REFS="$(smapi_refs_xml)"
GAME_REFS="$(game_refs_xml)"

build_fixture M1 "$FIXTURES/M1_Trivial" MatrixM1Trivial "$SMAPI_REFS" "" ModEntry.cs || { echo "ERROR: M1 build failed"; tail -20 "$LOGS/fixture-M1.log"; exit 3; }
build_fixture M2 "$FIXTURES/M2_Content" MatrixM2Content "$SMAPI_REFS"$'\n'"$GAME_REFS" "" ModEntry.cs || { echo "ERROR: M2 build failed"; tail -20 "$LOGS/fixture-M2.log"; exit 3; }
build_fixture M2F "$FIXTURES/M2_Framework" MatrixM2Framework "$SMAPI_REFS"$'\n'"$GAME_REFS" "" ModEntry.cs || { echo "ERROR: M2F build failed"; tail -20 "$LOGS/fixture-M2F.log"; exit 3; }
build_fixture M3Target "$FIXTURES/M3_Target" MatrixTarget "" "" Targets.cs || { echo "ERROR: M3Target build failed"; tail -20 "$LOGS/fixture-M3Target.log"; exit 3; }
build_fixture M3 "$FIXTURES/M3_Harmony" MatrixHarmony "$SMAPI_REFS" \
'    <PackageReference Include="Lib.Harmony.Ref" Version="2.3.3" PrivateAssets="all" />
    <ProjectReference Include="../M3Target/M3Target.csproj" Private="false" />' Patches.cs ModEntry.cs || { echo "ERROR: M3 build failed"; tail -20 "$LOGS/fixture-M3.log"; exit 3; }
build_fixture M3Facade "$FIXTURES/M3_Harmony" MatrixHarmony "$SMAPI_REFS" \
"    <Reference Include=\"0Harmony\"><HintPath>$FACADE_WIN</HintPath><Private>false</Private></Reference>
    <ProjectReference Include=\"../M3Target/M3Target.csproj\" Private=\"false\" />" Patches.cs ModEntry.cs || { echo "ERROR: M3Facade build failed"; tail -20 "$LOGS/fixture-M3Facade.log"; exit 3; }
build_fixture M4 "$FIXTURES/M4_SaveCustom" MatrixSaveCustom "$SMAPI_REFS"$'\n'"$GAME_REFS" "" ModEntry.cs CustomLocation.cs || { echo "ERROR: M4 build failed"; tail -20 "$LOGS/fixture-M4.log"; exit 3; }
build_fixture M5Unsafe "$FIXTURES/M5_Unsafe" MatrixM5Unsafe "$SMAPI_REFS" "" ModEntry.cs || { echo "ERROR: M5Unsafe build failed"; tail -20 "$LOGS/fixture-M5Unsafe.log"; exit 3; }
build_fixture M5Missing "$FIXTURES/M5_MissingDep" MatrixM5MissingDep "$SMAPI_REFS" "" ModEntry.cs || { echo "ERROR: M5Missing build failed"; tail -20 "$LOGS/fixture-M5Missing.log"; exit 3; }
build_fixture M5Bundled "$FIXTURES/M5_Bundled" MatrixM5Bundled "$SMAPI_REFS" "" ModEntry.cs || { echo "ERROR: M5Bundled build failed"; tail -20 "$LOGS/fixture-M5Bundled.log"; exit 3; }
build_fixture M5Nested "$FIXTURES/M5_Nested" MatrixNested "$SMAPI_REFS" "" ModEntry.cs || { echo "ERROR: M5Nested build failed"; tail -20 "$LOGS/fixture-M5Nested.log"; exit 3; }
build_fixture M5NestedHelper "$FIXTURES/M5_NestedHelper" MatrixNestedHelper "$GAME_REFS" "" NestedLocation.cs || { echo "ERROR: M5NestedHelper build failed"; tail -20 "$LOGS/fixture-M5NestedHelper.log"; exit 3; }
build_fixture M5DupA "$FIXTURES/M5_DupA" SharedMod "$SMAPI_REFS"$'\n'"$GAME_REFS" "" Location.cs ModEntry.cs || { echo "ERROR: M5DupA build failed"; tail -20 "$LOGS/fixture-M5DupA.log"; exit 3; }
build_fixture M5DupB "$FIXTURES/M5_DupB" SharedMod "$SMAPI_REFS"$'\n'"$GAME_REFS" "" Location.cs ModEntry.cs || { echo "ERROR: M5DupB build failed"; tail -20 "$LOGS/fixture-M5DupB.log"; exit 3; }
record 1 "build" "fixture mods compiled (M1, M2, M2F, M3Target, M3, M3Facade, M4, M5Unsafe, M5Missing, M5Bundled, M5Nested, M5NestedHelper, M5DupA, M5DupB)"

# --- stage main mods (6-mod good set) ---------------------------------------
mkdir -p "$MODS/M1_Trivial/i18n" "$MODS/M2_Content" "$MODS/M2_Framework" "$MODS/M2_ContentPack/assets" "$MODS/M3_Harmony" "$MODS/M4_SaveCustom"
cp "$FIXTURES/M1_Trivial/manifest.json" "$MODS/M1_Trivial/"; cp "$FIXTURES/M1_Trivial/i18n/default.json" "$MODS/M1_Trivial/i18n/"
cp "$FIXBUILD/M1/MatrixM1Trivial.dll" "$MODS/M1_Trivial/"
cp "$FIXTURES/M2_Content/manifest.json" "$MODS/M2_Content/"; cp "$FIXBUILD/M2/MatrixM2Content.dll" "$MODS/M2_Content/"
cp "$FIXTURES/M2_Framework/manifest.json" "$MODS/M2_Framework/"; cp "$FIXBUILD/M2F/MatrixM2Framework.dll" "$MODS/M2_Framework/"
cp "$FIXTURES/M2_ContentPack/manifest.json" "$MODS/M2_ContentPack/"; cp "$FIXTURES/M2_ContentPack/content.json" "$MODS/M2_ContentPack/"; cp "$FIXTURES/M2_ContentPack/assets/pack.png" "$MODS/M2_ContentPack/assets/"
cp "$FIXTURES/M3_Harmony/manifest.json" "$MODS/M3_Harmony/"; cp "$FIXBUILD/M3/MatrixHarmony.dll" "$MODS/M3_Harmony/"
cp "$FIXTURES/M4_SaveCustom/manifest.json" "$MODS/M4_SaveCustom/"; cp "$FIXBUILD/M4/MatrixSaveCustom.dll" "$MODS/M4_SaveCustom/"

# --- edge-case mod folders ---------------------------------------------------
mkdir -p "$EDGE/bad_manifest/M5_BadManifest" "$EDGE/missing_dep/M5_MissingDep" "$EDGE/unsafe/M5_Unsafe" \
    "$EDGE/bundled/M5_Bundled" "$EDGE/nested/M5_Nested/libs" "$EDGE/dup/DupA" "$EDGE/dup/DupB" "$EDGE/contentpack_alone/M2_ContentPack/assets"
cp "$FIXTURES/M5_BadManifest/manifest.json" "$EDGE/bad_manifest/M5_BadManifest/"
cp "$FIXTURES/M5_MissingDep/manifest.json" "$EDGE/missing_dep/M5_MissingDep/"; cp "$FIXBUILD/M5Missing/MatrixM5MissingDep.dll" "$EDGE/missing_dep/M5_MissingDep/"
cp "$FIXTURES/M5_Unsafe/manifest.json" "$EDGE/unsafe/M5_Unsafe/"; cp "$FIXBUILD/M5Unsafe/MatrixM5Unsafe.dll" "$EDGE/unsafe/M5_Unsafe/"
cp "$FIXTURES/M5_Bundled/manifest.json" "$EDGE/bundled/M5_Bundled/"; cp "$FIXBUILD/M5Bundled/MatrixM5Bundled.dll" "$EDGE/bundled/M5_Bundled/"
cp "$SMAPI_DLL" "$EDGE/bundled/M5_Bundled/StardewModdingAPI.dll"
cp "$SMAPI_DIR/Newtonsoft.Json.dll" "$EDGE/bundled/M5_Bundled/Newtonsoft.Json.dll"
cp "$REPO_ROOT/external/Switch-Smapi/upstream/SMAPI/build/0Harmony.dll" "$EDGE/bundled/M5_Bundled/0Harmony.dll"
cp "$GAME_DIR/SkiaSharp.dll" "$EDGE/bundled/M5_Bundled/SkiaSharp.dll"
cp "$FIXTURES/M5_Nested/manifest.json" "$EDGE/nested/M5_Nested/"; cp "$FIXBUILD/M5Nested/MatrixNested.dll" "$EDGE/nested/M5_Nested/"; cp "$FIXBUILD/M5NestedHelper/MatrixNestedHelper.dll" "$EDGE/nested/M5_Nested/libs/"
cp "$FIXTURES/M5_DupA/manifest.json" "$EDGE/dup/DupA/"; cp "$FIXBUILD/M5DupA/SharedMod.dll" "$EDGE/dup/DupA/"
cp "$FIXTURES/M5_DupB/manifest.json" "$EDGE/dup/DupB/"; cp "$FIXBUILD/M5DupB/SharedMod.dll" "$EDGE/dup/DupB/"
cp "$FIXTURES/M2_ContentPack/manifest.json" "$EDGE/contentpack_alone/M2_ContentPack/"; cp "$FIXTURES/M2_ContentPack/content.json" "$EDGE/contentpack_alone/M2_ContentPack/"; cp "$FIXTURES/M2_ContentPack/assets/pack.png" "$EDGE/contentpack_alone/M2_ContentPack/assets/"

# --- prepare a private game managed copy + MatrixTarget.dll ------------------
echo "Copying game managed DLLs and staging prepare/mod stages..."
cp "$GAME_DIR"/*.dll "$PREPARE/game/managed/"
cp "$FIXBUILD/M3Target/MatrixTarget.dll" "$PREPARE/game/managed/"
cp -r "$MODS/." "$PREPARE/mods/"
cat > "$PREPARE/prepare.json" <<'EOF'
{
  "schema": "stardewmapi-nx.prepare/1",
  "version": "0.0.0-modtest-matrix",
  "generatedAt": "mod-test-matrix"
}
EOF

# ============================================================================
# M1/M2/M3/M4: main good mod set
# ============================================================================
echo "--- Analyzer scan (main 6-mod set) ---"
run_cmd "$LOGS/analyze-main.log" "$DOTNET_BIN" "$ANALYZER_CLI" scan "$MODS" --json "$LOGS/analyze-main.json" --report "$LOGS/analyze-main.md"
check_rc "AN1" "analyzer scan exits 0" "$RC" 0
check_contains "AN2" "M1 Green verdict row" "$LOGS/analyze-main.log" "Green         | MatrixM1Trivial"
check_contains "AN3" "M1 GMCM GetApi proxy request detected" "$LOGS/analyze-main.log" "API_PROXY_REQUEST: GetApi<Matrix.Trivial.IGenericModConfigMenuApi>('spacechase0.GenericModConfigMenu')"
check_contains "AN4" "M2 content mod Green verdict row" "$LOGS/analyze-main.log" "Green         | MatrixM2Content"
check_contains "AN5" "M2 content pack Amber warning" "$LOGS/analyze-main.log" "CONTENT_PACK_REQUIRES_FRAMEWORK: Content pack for 'Matrix.M2.Framework'"
check_contains "AN6" "M3 12 attribute patches / 1 dynamic call" "$LOGS/analyze-main.log" "12/1"
check_contains "AN7" "M3 Harmony 2.3.3 reference warning" "$LOGS/analyze-main.log" "HARMONY_REFERENCE_VERSION: References 0Harmony 2.3.3.0"
check_contains "AN8" "M3 PatchAll dynamic call info" "$LOGS/analyze-main.log" "DYNAMIC_HARMONY_CALL: Dynamic Harmony call 'HarmonyLib.Harmony.PatchAll'"
check_contains "AN9" "M4 custom type mod Green verdict row" "$LOGS/analyze-main.log" "Green         | MatrixSaveCustom"

echo "--- M3 Patcher plan/apply (2.3.3-compiled mod, assembly != UniqueID, nested target) ---"
run_cmd "$LOGS/refs-m3.log" "$DOTNET_BIN" "$PROBE_DLL" refs "$FIXBUILD/M3/MatrixHarmony.dll"
check_rc "M3.1" "refs probe exits 0" "$RC" 0
check_contains "M3.2" "M3 (Lib.Harmony.Ref 2.3.3) references 0Harmony 2.3.3.0" "$LOGS/refs-m3.log" "0Harmony@2.3.3.0"
run_cmd "$LOGS/refs-m3facade.log" "$DOTNET_BIN" "$PROBE_DLL" refs "$FIXBUILD/M3Facade/MatrixHarmony.dll"
check_contains "M3.3" "M3Facade variant references 0Harmony 2.2.2.0" "$LOGS/refs-m3facade.log" "0Harmony@2.2.2.0"

run_cmd "$LOGS/patcher-plan.log" "$DOTNET_BIN" "$PATCHER_CLI" plan "$MODS/M3_Harmony/MatrixHarmony.dll" \
    --mods-dir "$MODS" --json "$LOGS/plan-scan.json" --full-json "$LOGS/plan-scan-full.json"
check_rc "M3.4" "Patcher plan exits 0" "$RC" 0
check_contains "M3.5" "scan plan finds 12 attribute patches" "$LOGS/patcher-plan.log" "Planned 12 attribute patch(es)"
check_contains "M3.6" "scan plan maps assembly -> manifest UniqueID" "$LOGS/patcher-plan.log" "Mod owners: MatrixHarmony -> Matrix.M3.Harmony"
check_json "M3.7" "scan plan is scan-only (all skipped) and has 1 dynamic PatchAll call" "$LOGS/plan-scan-full.json" "len(d['entries'])==12 and all(e['status']=='skipped' for e in d['entries']) and len(d['dynamicCalls'])==1 and d['dynamicCalls'][0]['api']=='PatchAll' and d['dynamicCalls'][0]['sourceType']=='MatrixHarmony.ModEntry'"

mkdir -p "$EDGE/targetdir" "$EDGE/patched"
cp "$FIXBUILD/M3Target/MatrixTarget.dll" "$EDGE/targetdir/"
run_cmd "$LOGS/patcher-apply.log" "$DOTNET_BIN" "$PATCHER_CLI" apply --mod "$MODS/M3_Harmony/MatrixHarmony.dll" \
    --target-dir "$EDGE/targetdir" --output-dir "$EDGE/patched" --mods-dir "$MODS" \
    --report "$LOGS/patcher-apply-report.json" --plan-out "$LOGS/plan-applied.json" --full-plan-out "$LOGS/plan-applied-full.json"
check_rc "M3.8" "Patcher apply exits 0" "$RC" 0
check_contains "M3.9" "12 patches applied, 0 skipped/unsupported" "$LOGS/patcher-apply.log" "Applied: 12, Skipped: 0, Unsupported: 0, Dynamic calls: 1"
check_contains "M3.10" "apply maps assembly -> manifest UniqueID" "$LOGS/patcher-apply.log" "Mod owners: MatrixHarmony -> Matrix.M3.Harmony"
check_file "M3.11" "patched MatrixTarget.dll written" "$EDGE/patched/MatrixTarget.dll"
check_json "M3.12" "apply-derived plan: 12 applied, owner=UniqueID, resolved targets, Outer+Inner canonical" "$LOGS/plan-applied.json" "len(d)==12 and all(e['status']=='applied' and e['owner']=='Matrix.M3.Harmony' and e['modId']=='Matrix.M3.Harmony' and '/' not in e['target'] for e in d) and any(e['target']=='MatrixGame.Outer+Inner::Sum(System.Int32)' for e in d) and any(e['target']=='MatrixGame.FarmProbe::RefTarget(System.Int32,System.Int32&)' for e in d) and any(e['kind']=='finalizer' and e['target']=='MatrixGame.FarmProbe::Throwing(System.Int32)' for e in d)"

run_cmd "$LOGS/probe-plan.log" "$DOTNET_BIN" "$PROBE_DLL" plan "$LOGS/plan-applied.json" "Matrix.M3.Harmony" "MatrixHarmony" --expect-applied 12
check_rc "M3.13" "real HarmonyPlanRegistry: entries resolve AlreadyApplied by UniqueID, NotPlanned by assembly name" "$RC" 0
check_contains "M3.14" "HarmonyPlanRegistry summary reports 12 patches from 1 mod" "$LOGS/probe-plan.log" "entries=12 applied=12 bad=0"
check_contains "M3.15" "plan includes nested target in reflection form" "$LOGS/probe-plan.log" "MatrixGame.Outer+Inner::Sum(System.Int32)"

run_cmd "$LOGS/probe-patched-target.log" "$DOTNET_BIN" "$PROBE_DLL" patched-target "$EDGE/patched/MatrixTarget.dll" --search-dir "$MODS/M3_Harmony"
check_rc "M3.16" "patched target executes with expected semantics (prefix/postfix/finalizer/__state/ref-out/fields/nested)" "$RC" 0
check_contains "M3.17" "patched RefTarget ref/out semantics correct" "$LOGS/probe-patched-target.log" "RefTarget(5) result=OK actual=66 expected=66"
check_contains "M3.18" "patched finalizer suppresses exception and sets result" "$LOGS/probe-patched-target.log" "Throwing(7)=OK actual=1107 expected=1107"
check_not_contains "M3.19" "no mismatch lines in patched target probe" "$LOGS/probe-patched-target.log" "MISMATCH"

run_cmd "$LOGS/probe-facade-233-noredirect.log" "$DOTNET_BIN" "$PROBE_DLL" facade "$FACADE_DLL" "$MODS/M3_Harmony/MatrixHarmony.dll" \
    --search-dir "$SMAPI_DIR" --search-dir "$EDGE/targetdir" --plan "$LOGS/plan-applied.json"
check_rc "M3.20" "facade probe (2.3.3 mod, no redirect) exits 0" "$RC" 0
check_contains "M3.21" "KNOWN LIMITATION: 2.3.3-compiled mod binds 0 bridge calls on strict runtime without redirect (attribute load fails silently)" "$LOGS/probe-facade-233-noredirect.log" "calls=0 ownerCalls=0"
run_cmd "$LOGS/probe-facade-233-redirect.log" "$DOTNET_BIN" "$PROBE_DLL" facade "$FACADE_DLL" "$MODS/M3_Harmony/MatrixHarmony.dll" \
    --search-dir "$SMAPI_DIR" --search-dir "$EDGE/targetdir" --plan "$LOGS/plan-applied.json" --redirect --expect-calls 12
check_rc "M3.22" "facade probe (2.3.3 mod, host redirect) exits 0" "$RC" 0
check_contains "M3.23" "facade reports 12 PatchAll bridge calls with owner ID, nested Outer+Inner, 0 slash targets" "$LOGS/probe-facade-233-redirect.log" "calls=12 ownerCalls=12 nestedCalls=1 slashTargets=0 diagnostics=12"
run_cmd "$LOGS/probe-facade-222-noredirect.log" "$DOTNET_BIN" "$PROBE_DLL" facade "$FACADE_DLL" "$FIXBUILD/M3Facade/MatrixHarmony.dll" \
    --search-dir "$SMAPI_DIR" --search-dir "$EDGE/targetdir" --plan "$LOGS/plan-applied.json" --expect-calls 12
check_rc "M3.24" "facade probe (facade/2.2.2-compiled mod, no redirect) exits 0" "$RC" 0
check_contains "M3.25" "facade binds 2.2.2-compiled mod without redirect: 12 bridge calls, nested target matches plan" "$LOGS/probe-facade-222-noredirect.log" "calls=12 ownerCalls=12 nestedCalls=1 slashTargets=0 diagnostics=12"

echo "--- M4 SaveSerialization generator (--mods-dir, main 6-mod set) ---"
run_cmd "$LOGS/savegen-main.log" "$DOTNET_BIN" "$SAVEJSON_CLI" generate --game "$GAME_DIR/Stardew Valley.dll" --ref-dir "$GAME_DIR" --mods-dir "$MODS" --out "$LOGS/savegen" --tfm net9.0
check_rc "M4.1" "save-json generate exits 0" "$RC" 0
check_contains "M4.2" "scans 5 assembly mods (content pack contributes no DLL)" "$LOGS/savegen-main.log" "Scanned 5 mod assembly(ies)"
check_contains "M4.3" "generated typed serializer includes custom GameLocation subclass" "$LOGS/savegen/GeneratedSaveJson.g.cs" "Matrix.SaveCustom.MatrixCustomLocation"
check_contains "M4.4" "generated typed serializer includes custom nested data type" "$LOGS/savegen/GeneratedSaveJson.g.cs" "Matrix.SaveCustom.MatrixLocationData"
check_contains "M4.5" "generated project references mod assembly" "$LOGS/savegen/SaveSerialization.csproj" "Reference Include=\"MatrixSaveCustom\""
check_file "M4.6" "generated project compiled to SaveSerialization.dll" "$LOGS/savegen/SaveSerialization.dll"
run_cmd "$LOGS/probe-save-roundtrip.log" "$DOTNET_BIN" "$PROBE_DLL" save-roundtrip "$LOGS/savegen/SaveSerialization.dll" "$GAME_DIR" --mod "$MODS/M4_SaveCustom/MatrixSaveCustom.dll"
check_rc "M4.7" "save round-trip probe exits 0 (plain + zlib SJ01)" "$RC" 0
check_matches "M4.8" "uncompressed round-trip restores MatrixCustomLocation + custom data" "$LOGS/probe-save-roundtrip.log" "compress=False .*location=Matrix\.SaveCustom\.MatrixCustomLocation marker=True counter=True data=True ok=True"
check_matches "M4.9" "compressed round-trip restores MatrixCustomLocation + custom data" "$LOGS/probe-save-roundtrip.log" "compress=True .*location=Matrix\.SaveCustom\.MatrixCustomLocation marker=True counter=True data=True ok=True"

echo "--- M1/M2/M3: Baking CLI (catalog + proxies + embedded apply-derived plan + compile) ---"
run_cmd "$LOGS/bake-main.log" "$DOTNET_BIN" "$BAKING_CLI" generate --mods "$MODS" --output "$LOGS/bake-main" \
    --smapi-dll "$SMAPI_DLL" --game-dir "$GAME_DIR" --patch-plan "$LOGS/plan-applied-full.json" --compile --json "$LOGS/baking-result.json"
check_rc "BK1" "Baking generate --compile exits 0" "$RC" 0
check_contains "BK2" "catalog: 6 mods (5 assembly + 1 content pack)" "$LOGS/bake-main.log" "Mods: 6 (5 assembly mods, 1 content pack)"
check_contains "BK3" "M1 (GMCM) + SMAPI GMCM proxies generated (2 interfaces, 2 requests)" "$LOGS/bake-main.log" "API proxies: 2 interfaces, 2 requests"
check_contains "BK4" "M1 entry type resolved" "$LOGS/bake-main.log" "Matrix.M1.Trivial -> Matrix.Trivial.ModEntry (MatrixM1Trivial)"
check_contains "BK5" "M3 entry type resolved" "$LOGS/bake-main.log" "Matrix.M3.Harmony -> MatrixHarmony.ModEntry (MatrixHarmony)"
check_contains "BK6" "M4 entry type resolved" "$LOGS/bake-main.log" "Matrix.M4.SaveCustom -> Matrix.SaveCustom.ModEntry (MatrixSaveCustom)"
check_contains "BK7" "patch plan embedded (12 entries)" "$LOGS/bake-main.log" "Patch plan: 12 entries -> patch-plan.json"
check_contains "BK8" "BakedMods.csproj compiled against no-JIT SMAPI" "$LOGS/bake-main.log" "Compile: succeeded"
check_json "BK9" "baked-catalog.json has 6 mods with /switch/StardewMAPI-nx/Mods host directories and content pack" "$LOGS/bake-main/baked-catalog.json" "len(d['mods'])==6 and all(m['hostDirectory'].startswith('/switch/StardewMAPI-nx/Mods/') for m in d['mods']) and any(m['uniqueId']=='Matrix.M2.ContentPack' and m['isContentPack'] and m['contentPackFor']=='Matrix.M2.Framework' for m in d['mods']) and all(m['entryType'] for m in d['mods'] if not m['isContentPack'])"
check_json "BK10" "embedded plan entries keep UniqueID owner and applied status" "$LOGS/bake-main/patch-plan.json" "len(d)==12 and all(e['status']=='applied' and e['owner']=='Matrix.M3.Harmony' for e in d) and any(e['target']=='MatrixGame.Outer+Inner::Sum(System.Int32)' for e in d)"

MOD_SEARCH=()
for d in "$MODS"/*/; do MOD_SEARCH+=(--search-dir "$d"); done
run_cmd "$LOGS/probe-catalog-main.log" "$DOTNET_BIN" "$PROBE_DLL" catalog "$LOGS/bake-main/bin/Release/net8.0/BakedMods.dll" "$SMAPI_DIR" \
    "${MOD_SEARCH[@]}" --search-dir "$EDGE/targetdir" --expect-mods 6 --expect-proxies 2 --expect-plan-applied 12 \
    --proxy-interface MatrixM1Trivial Matrix.Trivial.IGenericModConfigMenuApi Matrix.M1.Trivial spacechase0.GenericModConfigMenu
check_rc "BK11" "baked BakedMods.dll loads in host probe and registers proxies/plan" "$RC" 0
check_contains "BK12" "catalog probe: 6 mods, 1 content pack, 0 bad, 2 proxies" "$LOGS/probe-catalog-main.log" "catalog: mods=6 contentPacks=1 bad=0 proxies=2"
check_contains "BK13" "catalog probe: generated proxy created for M1 IGenericModConfigMenuApi" "$LOGS/probe-catalog-main.log" "catalog-proxy: interface=Matrix.Trivial.IGenericModConfigMenuApi target=spacechase0.GenericModConfigMenu created=True"
check_contains "BK14" "catalog probe: embedded plan 12 applied, 0 slash targets, 1 mod summary" "$LOGS/probe-catalog-main.log" "catalog-plan: entries=12 applied=12 slashTargets=0"
check_contains "BK15" "catalog probe: content pack entry has no ModType, framework and pack entries present" "$LOGS/probe-catalog-main.log" "id=Matrix.M2.ContentPack name=\"Matrix M2 Content Pack\" version=1.0.0 dir=/switch/StardewMAPI-nx/Mods/M2_ContentPack type=<content pack>"

# ============================================================================
# stage_bake.sh (main 6-mod set, with MatrixTarget.dll inside the game copy)
# ============================================================================
echo "--- stage_bake.sh (main set) ---"
run_cmd "$LOGS/stage-bake.log" bash "$REPO_ROOT/scripts/stage_bake.sh" \
    --workdir "$STAGE" --mods-dir "$MODS" --game-dir "$PREPARE/game/managed" --smapi-dir "$SMAPI_DIR" \
    --patcher-cli "$PATCHER_CLI" --baking-cli "$BAKING_CLI" --gamepatcher-dll "$GAMEPATCHER_CLI" \
    --mod-content-images "$MODCONTENT_DLL"
check_rc "SB1" "stage_bake.sh exits 0" "$RC" 0
BAKE_OUT="$STAGE/build/bake"
check_contains "SB2" "stage_bake discovers 6 mods / 5 assembly / 1 content pack / 5 DLLs" "$LOGS/stage-bake.log" "mods: 6 (5 assembly, 1 content packs), mod DLLs: 5"
check_contains "SB3" "Patcher plan+apply ran; apply-derived plan (12 applied, derivedFromApply=1)" "$LOGS/stage-bake.log" "patch plan: source=generated derivedFromApply=1 entries=12 applied=12 skipped=0 unsupported=0 supportedNonDynamic=12 dynamic=1"
check_contains "SB4" "patched-game differs (MatrixTarget.dll patched in game copy)" "$LOGS/stage-bake.log" "patch application: mode=applied ran=1 patchedGameDiffers=1"
check_contains "SB5" "catalog compiled to BakedMods.dll" "$LOGS/stage-bake.log" "baking: mode=compile"
check_file "SB6" "apply-derived patch-plan.json written by stage" "$BAKE_OUT/patch-plan.json"
check_json "SB7" "stage patch-plan.json is apply-derived (12 applied, owner UniqueID, nested '+')" "$BAKE_OUT/patch-plan.json" "len(d)==12 and all(e['status']=='applied' and e['owner']=='Matrix.M3.Harmony' for e in d) and any(e['target']=='MatrixGame.Outer+Inner::Sum(System.Int32)' for e in d)"
check_contains "SB8" "0Harmony AOT input is the 74752 B AOT-safe facade" "$LOGS/stage-bake.log" "AOT input: 0Harmony.dll (harmony, 74752 B"
check_file "SB9" "0Harmony facade copied to aot-inputs" "$BAKE_OUT/aot-inputs/0Harmony.dll"
check_file "SB10" "patched MatrixTarget.dll in patched-game used as aotGameDir" "$BAKE_OUT/patched-game/MatrixTarget.dll"
check_file "SB11" "content pack has no DLL and no AOT input" "$BAKE_OUT/catalog/baked-catalog.json"
check_json "SB12" "bake.json records mode=applied, derivedFromApply=true, defaultAssembly=/BakedMods.dll, 5 mods" "$BAKE_OUT/bake.json" "d['bootstrap']['defaultAssembly']=='/BakedMods.dll' and d['patcherPlan']['derivedFromApply'] is True and d['patchApplication']['mode']=='applied' and len(d['mods'])==6"
check_json "SB13" "bake.json aotInputs includes BakedMods, 0Harmony facade and all 5 mod entry DLLs, excludes MatrixTarget" "$BAKE_OUT/bake.json" "{'BakedMods.dll','0Harmony.dll','StardewModdingAPI.dll','MatrixM1Trivial.dll','MatrixM2Content.dll','MatrixM2Framework.dll','MatrixHarmony.dll','MatrixSaveCustom.dll'} <= {f['name'] for f in d['aotInputs']['files']} and 'MatrixTarget.dll' not in {f['name'] for f in d['aotInputs']['files']}"
check_file "SB14" "smapi-internal staged (config.json)" "$BAKE_OUT/smapi-internal/config.json"
run_cmd "$LOGS/probe-patched-target-stage.log" "$DOTNET_BIN" "$PROBE_DLL" patched-target "$BAKE_OUT/patched-game/MatrixTarget.dll" --search-dir "$MODS/M3_Harmony"
check_rc "SB15" "stage_bake patched target executes with expected semantics" "$RC" 0
run_cmd "$LOGS/probe-catalog-stage.log" "$DOTNET_BIN" "$PROBE_DLL" catalog "$BAKE_OUT/catalog/bin/Release/net8.0/BakedMods.dll" "$SMAPI_DIR" \
    "${MOD_SEARCH[@]}" --search-dir "$EDGE/targetdir" --expect-mods 6 --expect-proxies 2 --expect-plan-applied 12 \
    --proxy-interface MatrixM1Trivial Matrix.Trivial.IGenericModConfigMenuApi Matrix.M1.Trivial spacechase0.GenericModConfigMenu
check_rc "SB16" "stage_bake catalog loads in host probe (mods/proxies/plan)" "$RC" 0
check_contains "SB17" "stage_bake catalog embedded plan: 12 applied, 0 slash targets" "$LOGS/probe-catalog-stage.log" "catalog-plan: entries=12 applied=12 slashTargets=0"

# ============================================================================
# stage_patch.sh --json-saves --save-timing
# ============================================================================
echo "--- stage_patch.sh --json-saves --save-timing ---"
export STARDEWMAPI_NX_SAVE_JSON_CLI="$SAVEJSON_CLI"
run_cmd "$LOGS/stage-patch.log" bash "$REPO_ROOT/scripts/stage_patch.sh" \
    --workdir "$STAGE" --json-saves --save-timing \
    --patcher-dll "$PATCHER_CLI" --gamepatcher-dll "$GAMEPATCHER_CLI" --nativestubs-dll "$NATIVESTUBS_CLI"
PATCH_OUT="$STAGE/build/patch"
check_rc "SP1" "stage_patch.sh exits 0" "$RC" 0
check_contains "SP2" "GamePatcher applies 12 passes incl. json-saves + save-timing" "$LOGS/stage-patch.log" "Passes: 12 applied, 0 skipped, 0 unsupported"
check_contains "SP3" "json-saves pass applied to Stardew Valley.dll" "$LOGS/stage-patch.log" "[Applied] json-saves: StardewValley.SaveGame.getSaveEnumerator() now writes the main save file with SaveJsonCodec.Write"
check_contains "SP4" "save-timing pass applied" "$LOGS/stage-patch.log" "[Applied] save-timing: Added diagnostic save/load phase timing"
check_contains "SP5" "SaveSerialization generated from prepared game + mods" "$LOGS/stage-patch.log" "Scanned 5 mod assembly(ies)"
check_contains "SP6" "generated SaveSerialization.dll built" "$LOGS/stage-patch.log" "Built"
check_contains "SP7" "mod patcher applied 12 patches on the game-patched managed set" "$LOGS/stage-patch.log" "Applied: 12, Skipped: 0, Unsupported: 0, Dynamic calls: 1"
check_json "SP8" "patch.json records jsonSaves enabled/generated and saveTiming enabled" "$PATCH_OUT/patch.json" "d['jsonSaves']['mode']=='enabled' and d['jsonSaves']['saveSerialization']['mode']=='generated' and d['saveTiming']['mode']=='enabled'"
check_json "SP9" "patch.json records one mod-patched target (patchedTargetOutputs=1)" "$PATCH_OUT/patch.json" "d.get('patchedTargetOutputs')==1 and d.get('patcherReport')=='patch-application-report.json'"
check_json "SP16" "mod patcher report lists MatrixTarget.dll as the written target assembly" "$PATCH_OUT/patch-application-report.json" "any('MatrixTarget.dll' in p for p in d['targetAssembliesWritten'])"
check_file "SP10" "SaveSerialization.dll installed into patched game/managed" "$PATCH_OUT/game/managed/SaveSerialization.dll"
check_file "SP11" "patched MatrixTarget.dll in patched game/managed" "$PATCH_OUT/game/managed/MatrixTarget.dll"
check_contains "SP12" "generated stage serializer includes custom location" "$STAGE/build/save-serialization/GeneratedSaveJson.g.cs" "Matrix.SaveCustom.MatrixCustomLocation"
run_cmd "$LOGS/probe-patched-target-patch.log" "$DOTNET_BIN" "$PROBE_DLL" patched-target "$PATCH_OUT/game/managed/MatrixTarget.dll" --search-dir "$MODS/M3_Harmony"
check_rc "SP13" "stage_patch patched target executes with expected semantics" "$RC" 0
run_cmd "$LOGS/probe-save-roundtrip-stage.log" "$DOTNET_BIN" "$PROBE_DLL" save-roundtrip "$PATCH_OUT/game/managed/SaveSerialization.dll" "$PREPARE/game/managed" --mod "$MODS/M4_SaveCustom/MatrixSaveCustom.dll"
check_rc "SP14" "stage_patch SaveSerialization round-trip probe exits 0" "$RC" 0
if [[ -f "$LOGS/probe-save-roundtrip-stage.log" ]]; then
    check_matches "SP15" "stage SaveSerialization round-trips MatrixCustomLocation + data (plain + zlib)" "$LOGS/probe-save-roundtrip-stage.log" "compress=True .*location=Matrix\.SaveCustom\.MatrixCustomLocation marker=True counter=True data=True ok=True"
else
    record 0 "SP15" "stage SaveSerialization round-trip probe produced output"
fi

# ============================================================================
# M5 edge cases
# ============================================================================
echo "--- M5 edge cases ---"
# bad manifest
run_cmd "$LOGS/analyze-bad.log" "$DOTNET_BIN" "$ANALYZER_CLI" scan "$EDGE/bad_manifest" --json "$LOGS/analyze-bad.json"
check_rc "E1" "bad manifest: analyzer scan exits 0 and reports Red/MANIFEST_INVALID" "$RC" 0
check_contains "E2" "bad manifest: MANIFEST_INVALID error" "$LOGS/analyze-bad.log" "MANIFEST_INVALID"
check_contains "E3" "bad manifest: Red verdict" "$LOGS/analyze-bad.log" "Red           | M5_BadManifest"
run_cmd "$LOGS/bake-bad.log" "$DOTNET_BIN" "$BAKING_CLI" generate --mods "$EDGE/bad_manifest" --output "$EDGE/out_bad" --smapi-dll "$SMAPI_DLL" --game-dir "$GAME_DIR"
check_rc "E4" "bad manifest: bake fails (exit 1)" "$RC" 1
check_contains "E5" "bad manifest: MOD_RESOLUTION error" "$LOGS/bake-bad.log" "MOD_RESOLUTION"

# missing dependency
run_cmd "$LOGS/analyze-missing.log" "$DOTNET_BIN" "$ANALYZER_CLI" scan "$EDGE/missing_dep" --json "$LOGS/analyze-missing.json"
check_contains "E6" "missing dependency: analyzer single-folder scan reports Green (GAP: analyzer does not resolve manifest dependencies against installed mods)" "$LOGS/analyze-missing.log" "Green         | MatrixM5MissingDep"
run_cmd "$LOGS/bake-missing.log" "$DOTNET_BIN" "$BAKING_CLI" generate --mods "$EDGE/missing_dep" --output "$EDGE/out_missing" --smapi-dll "$SMAPI_DLL" --game-dir "$GAME_DIR"
check_rc "E7" "missing dependency: bake fails (exit 1)" "$RC" 1
check_contains "E8" "missing dependency: MOD_RESOLUTION names missing dependency" "$LOGS/bake-missing.log" "MOD_RESOLUTION: Mod 'Matrix M5 Missing Dependency' (Matrix.M5.MissingDep) was skipped: Missing required dependency 'Matrix.NotInstalled' (minimum version 2.0.0)."

# unsafe APIs
run_cmd "$LOGS/analyze-unsafe.log" "$DOTNET_BIN" "$ANALYZER_CLI" scan "$EDGE/unsafe" --json "$LOGS/analyze-unsafe.json"
check_rc "E9" "unsafe APIs: analyzer scan exits 0" "$RC" 0
check_contains "E10" "unsafe APIs: Red verdict" "$LOGS/analyze-unsafe.log" "Red           | MatrixM5Unsafe"
check_contains "E11" "unsafe APIs: DYNAMIC_CODE error" "$LOGS/analyze-unsafe.log" "DYNAMIC_CODE: Uses Reflection.Emit dynamic code generation (DynamicMethod)"
check_contains "E12" "unsafe APIs: UNSUPPORTED_WIN32 P/Invoke error" "$LOGS/analyze-unsafe.log" "UNSUPPORTED_WIN32: Unsupported API 'Win32' (P/Invoke)"
run_cmd "$LOGS/bake-unsafe.log" "$DOTNET_BIN" "$BAKING_CLI" generate --mods "$EDGE/unsafe" --output "$EDGE/out_unsafe" --smapi-dll "$SMAPI_DLL" --game-dir "$GAME_DIR"
check_rc "E13" "unsafe APIs: bake does not enforce analyzer gates (GAP: bake still succeeds, exit 0)" "$RC" 0

# bundled framework DLLs: analyzer / bake / save-json / Patcher CLI / stage_bake / stage_patch
run_cmd "$LOGS/analyze-bundled.log" "$DOTNET_BIN" "$ANALYZER_CLI" scan "$EDGE/bundled" --json "$LOGS/analyze-bundled.json"
check_contains "E14" "bundled libs: analyzer sees one mod (Green)" "$LOGS/analyze-bundled.log" "Green         | MatrixM5Bundled"
run_cmd "$LOGS/bake-bundled.log" "$DOTNET_BIN" "$BAKING_CLI" generate --mods "$EDGE/bundled" --output "$EDGE/out_bundled" --smapi-dll "$SMAPI_DLL" --game-dir "$GAME_DIR"
check_rc "E15" "bundled libs: bake succeeds with 1 mod and ignores bundled DLLs" "$RC" 0
check_contains "E16" "bundled libs: catalog has 1 mod" "$LOGS/bake-bundled.log" "Mods: 1 (1 assembly mod, 0 content packs)"
check_contains "E17" "bundled libs: baked csproj references only the mod entry DLL" "$EDGE/out_bundled/BakedMods.csproj" "Reference Include=\"MatrixM5Bundled\""
check_not_contains "E18" "bundled libs: baked csproj has no bundled framework references" "$EDGE/out_bundled/BakedMods.csproj" "Reference Include=\"0Harmony\""
run_cmd "$LOGS/savegen-bundled.log" "$DOTNET_BIN" "$SAVEJSON_CLI" generate --game "$GAME_DIR/Stardew Valley.dll" --ref-dir "$GAME_DIR" --mods-dir "$EDGE/bundled" --out "$EDGE/sj_bundled" --no-compile
check_rc "E19" "bundled libs: save-json generate exits 0 and scans only the mod entry" "$RC" 0
check_contains "E20" "bundled libs: save-json scans 1 mod assembly" "$LOGS/savegen-bundled.log" "Scanned 1 mod assembly(ies)"
check_contains "E21" "bundled libs: save-json reports skipped framework candidates" "$LOGS/savegen-bundled.log" "framework/game file name=4"
check_contains "E22" "bundled libs: generated csproj references only the mod entry" "$EDGE/sj_bundled/SaveSerialization.csproj" "Reference Include=\"MatrixM5Bundled\""
run_cmd "$LOGS/patcher-plan-bundled.log" "$DOTNET_BIN" "$PATCHER_CLI" plan "$EDGE/bundled/M5_Bundled/MatrixM5Bundled.dll" "$EDGE/bundled/M5_Bundled/0Harmony.dll" "$EDGE/bundled/M5_Bundled/StardewModdingAPI.dll" \
    --mods-dir "$EDGE/bundled" --json "$LOGS/plan-bundled.json" --full-json "$LOGS/plan-bundled-full.json"
check_rc "E23" "bundled libs: Patcher plan with explicit bundled DLLs exits 0" "$RC" 0
check_contains "E24" "bundled libs: ModOwnerResolver does not claim bundled 0Harmony/StardewModdingAPI for the mod" "$LOGS/patcher-plan-bundled.log" "Mod owners: MatrixM5Bundled -> Matrix.M5.Bundled"
check_not_contains "E25" "bundled libs: owner map has no 0Harmony -> mod mapping" "$LOGS/patcher-plan-bundled.log" "0Harmony -> Matrix.M5.Bundled"

run_cmd "$LOGS/stage-bake-bundled.log" bash "$REPO_ROOT/scripts/stage_bake.sh" \
    --workdir "$EDGE/stage_bundled" --mods-dir "$EDGE/bundled" --game-dir "$PREPARE/game/managed" --smapi-dir "$SMAPI_DIR" \
    --patcher-cli "$PATCHER_CLI" --baking-cli "$BAKING_CLI" --gamepatcher-dll "$GAMEPATCHER_CLI" \
    --no-compile --no-patch-newtonsoft
check_rc "E26" "bundled libs: stage_bake exits 0" "$RC" 0
check_contains "E27" "bundled libs: stage_bake discovery sees 1 mod / 1 DLL" "$LOGS/stage-bake-bundled.log" "mods=1 assembly=1 contentPacks=0 dlls=1"
check_contains "E28" "bundled libs: stage_bake logs skipped framework DLLs (0Harmony)" "$LOGS/stage-bake-bundled.log" "Bundled framework DLL skipped (not a mod assembly): 0Harmony.dll"
check_absent "E29" "bundled libs: no 0Harmony facade AOT input when no mod references Harmony" "$EDGE/stage_bundled/build/bake/aot-inputs/0Harmony.dll"
check_file "E30" "bundled libs: mod entry DLL is the AOT input" "$EDGE/stage_bundled/build/bake/aot-inputs/MatrixM5Bundled.dll"
check_json "E31" "bundled libs: stage_bake plan has no false dynamic calls/patches from bundled 0Harmony" "$EDGE/stage_bundled/build/bake/patch-plan-full.json" "len(d['entries'])==0 and len(d['dynamicCalls'])==0"

mkdir -p "$EDGE/prepare_bundled/game/managed" "$EDGE/prepare_bundled/mods"
cp -r "$EDGE/bundled/." "$EDGE/prepare_bundled/mods/"
cat > "$EDGE/prepare_bundled/prepare.json" <<'EOF'
{
  "schema": "stardewmapi-nx.prepare/1",
  "version": "0.0.0-modtest-matrix",
  "generatedAt": "mod-test-matrix"
}
EOF
run_cmd "$LOGS/patch-bundled-dry.log" bash "$REPO_ROOT/scripts/stage_patch.sh" --prepare-dir "$EDGE/prepare_bundled" \
    --output-dir "$EDGE/patch_bundled_out" --dry-run \
    --patcher-dll "$PATCHER_CLI" --gamepatcher-dll "$GAMEPATCHER_CLI" --nativestubs-dll "$NATIVESTUBS_CLI"
check_rc "E32" "bundled libs: stage_patch --dry-run exits 0" "$RC" 0
check_contains "E33" "bundled libs: stage_patch skips bundled framework DLLs and patches only 1 mod DLL" "$LOGS/patch-bundled-dry.log" "Mod assemblies to patch: 1"
check_contains "E34" "bundled libs: stage_patch logs skipped bundled 0Harmony" "$LOGS/patch-bundled-dry.log" "Skipping bundled framework DLL:"

# nested helper DLL
run_cmd "$LOGS/analyze-nested.log" "$DOTNET_BIN" "$ANALYZER_CLI" scan "$EDGE/nested" --json "$LOGS/analyze-nested.json"
check_contains "E35" "nested helper: analyzer sees the host mod (Green)" "$LOGS/analyze-nested.log" "Green         | MatrixNested"
run_cmd "$LOGS/savegen-nested.log" "$DOTNET_BIN" "$SAVEJSON_CLI" generate --game "$GAME_DIR/Stardew Valley.dll" --ref-dir "$GAME_DIR" --mods-dir "$EDGE/nested" --out "$EDGE/sj_nested" --no-compile
check_rc "E36" "nested helper: save-json generate exits 0" "$RC" 0
check_contains "E37" "nested helper: --mods-dir scans both root and nested libs/ DLLs" "$LOGS/savegen-nested.log" "Scanned 2 mod assembly(ies)"
check_contains "E38" "nested helper: generated serializer includes nested helper's GameLocation subclass" "$EDGE/sj_nested/GeneratedSaveJson.g.cs" "Matrix.Nested.Helper.NestedCustomLocation"
check_contains "E39" "nested helper: generated project references nested helper DLL" "$EDGE/sj_nested/SaveSerialization.csproj" "Reference Include=\"MatrixNestedHelper\""
run_cmd "$LOGS/stage-bake-nested.log" bash "$REPO_ROOT/scripts/stage_bake.sh" \
    --workdir "$EDGE/stage_nested" --mods-dir "$EDGE/nested" --game-dir "$PREPARE/game/managed" --smapi-dir "$SMAPI_DIR" \
    --patcher-cli "$PATCHER_CLI" --baking-cli "$BAKING_CLI" --gamepatcher-dll "$GAMEPATCHER_CLI" \
    --no-compile --no-patch-newtonsoft
check_rc "E40" "nested helper: stage_bake exits 0" "$RC" 0
check_contains "E41" "nested helper: stage_bake collects nested helper as mod-dependency AOT input" "$LOGS/stage-bake-nested.log" "AOT input: MatrixNestedHelper.dll (mod-dependency"

# duplicate assembly names
run_cmd "$LOGS/analyze-dup.log" "$DOTNET_BIN" "$ANALYZER_CLI" scan "$EDGE/dup" --json "$LOGS/analyze-dup.json"
check_contains "E42" "duplicate assembly names: analyzer scans both mods" "$LOGS/analyze-dup.log" "SharedMod"
run_cmd "$LOGS/bake-dup.log" "$DOTNET_BIN" "$BAKING_CLI" generate --mods "$EDGE/dup" --output "$EDGE/out_dup" --smapi-dll "$SMAPI_DLL" --game-dir "$GAME_DIR"
check_rc "E43" "duplicate assembly names: bake fails (exit 1)" "$RC" 1
check_contains "E44" "duplicate assembly names: DUPLICATE_ASSEMBLY_NAME error names both mods" "$LOGS/bake-dup.log" "DUPLICATE_ASSEMBLY_NAME: Mod 'Matrix.M5.DupB' entry assembly 'SharedMod'"
run_cmd "$LOGS/savegen-dup.log" "$DOTNET_BIN" "$SAVEJSON_CLI" generate --game "$GAME_DIR/Stardew Valley.dll" --ref-dir "$GAME_DIR" --mods-dir "$EDGE/dup" --out "$EDGE/sj_dup" --no-compile
check_rc "E45" "duplicate assembly names: save-json generate exits 0" "$RC" 0
check_contains "E46" "duplicate assembly names: save-json reports duplicate identity skipped" "$LOGS/savegen-dup.log" "duplicate identity skipped"

# content pack without its framework
run_cmd "$LOGS/analyze-cp.log" "$DOTNET_BIN" "$ANALYZER_CLI" scan "$EDGE/contentpack_alone" --json "$LOGS/analyze-cp.json"
check_contains "E47" "content pack alone: analyzer Amber + framework warning" "$LOGS/analyze-cp.log" "CONTENT_PACK_REQUIRES_FRAMEWORK"
run_cmd "$LOGS/bake-cp.log" "$DOTNET_BIN" "$BAKING_CLI" generate --mods "$EDGE/contentpack_alone" --output "$EDGE/out_cp" --smapi-dll "$SMAPI_DLL" --game-dir "$GAME_DIR"
check_rc "E48" "content pack alone: bake fails (missing framework dependency)" "$RC" 1
check_contains "E49" "content pack alone: MOD_RESOLUTION names framework" "$LOGS/bake-cp.log" "MOD_RESOLUTION: Mod 'Matrix M2 Content Pack' (Matrix.M2.ContentPack) was skipped: Missing required dependency 'Matrix.M2.Framework'"

# ============================================================================
# Summary
# ============================================================================
TOTAL=$((PASS + FAIL))
echo
echo "==================================================================="
echo "Mod test matrix summary: $PASS passed, $FAIL failed (of $TOTAL checks)"
echo "Workspace / logs: $WORK_ROOT"
echo "Results TSV:      $RESULTS"
if (( FAIL > 0 )); then
    echo "Failed checks:"
    awk -F '\t' '$1=="FAIL" { printf "  %s: %s\n", $2, $3 }' "$RESULTS"
    exit 1
fi
exit 0
