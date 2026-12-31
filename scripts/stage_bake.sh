#!/usr/bin/env bash
# stage_bake.sh - bake mods into a managed catalog and collect AOT extra inputs.
#
# STATUS: implemented (host-side stage; also runs in the toolchain container).
# Sits after stage_prepare.sh / stage_patch.sh and before stage_aot.sh:
#
#   prepare -> patch -> bake -> aot (--extra-assemblies-dir <bake>/aot-inputs) -> link -> package
#
# The stage:
#   1. discovers mod DLLs under <prepare>/mods (the manifest EntryDll of every
#      assembly mod plus any other *.dll under non-content-pack mod folders);
#   2. runs StardewMAPI.Nx.Patcher.Cli plan <mod dlls> --mods-dir <mods>
#      to write <bake>/patch-plan.json (+ patch-plan-full.json), or uses --patch-plan;
#   3. when the plan has at least one supported non-dynamic attribute patch
#      (static prefix/postfix/finalizer, status != unsupported), copies the
#      game managed set to <bake>/patched-game and runs Patcher apply over it
#      (with --mods-dir; for a generated plan apply also rewrites
#      patch-plan.json and patch-plan-full.json from its report, so the plan
#      embedded in the baked catalog records applied patches with manifest
#      UniqueID owners and reflection-style nested type names Outer+Inner);
#      otherwise <bake>/patched-game is a passthrough copy (no Patcher apply);
#   4. runs stardewmapi-nx-baking generate against the no-JIT SMAPI build to
#      emit <bake>/catalog/{BakedModCatalog.g.cs,GeneratedApiProxies.g.cs,
#      BakedModBootstrap.g.cs,SwitchHostPaths.cs,SwitchPlatformHost.cs,
#      SwitchHostBootstrap.cs,BakedMods.csproj,baked-catalog.json,BakedMods.dll}
#      (+ api-proxies.json); BakedMods.dll is an Exe whose entry point
#      BakedModBootstrap.Main runs EmbeddedEntry.Run(host, catalog);
#   5. stages SMAPI's internal files into <bake>/smapi-internal/ (config.json,
#      metadata.json, blacklist.json, i18n/*.json; copy to
#      sdmc:/switch/StardewMAPI-nx/smapi-internal on the SD card) and records the bootstrap
#      default_assembly (/BakedMods.dll) for stage_link.sh DEFAULT_ASSEMBLY;
#   6. copies the extra managed AOT inputs into <bake>/aot-inputs/:
#      BakedMods.dll (baked catalog + executable bootstrap), the no-JIT SMAPI
#      assemblies + runtime dependency closure, the AOT-safe 0Harmony facade
#      (only when a mod references 0Harmony/HarmonyLib) and every managed mod DLL;
#   7. patches <bake>/aot-inputs/Newtonsoft.Json.dll with StardewMAPI.Nx.GamePatcher's
#      disable-newtonsoft-dynamic-delegates pass (on by default; needs the built
#      GamePatcher CLI; --no-patch-newtonsoft leaves the stock copy) so JSON
#      serialization always selects LateBoundReflectionDelegateFactory /
#      ReflectionValueProvider instead of RuntimeFeature-gated dynamic code;
#      the report is <bake>/newtonsoft-patch.json (verified output, updated
#      aotInputs file hash);
#   8. writes <bake>/bake.json (stardewmapi-nx.bake/1) with mods, plan/apply
#      counts, baking result, bootstrap info, files with SHA-256 and the
#      aotInputs list/count (plus newtonsoftPatch).
#
# The input game directory is never modified. <bake>/bake.json records
# `aotGameDir`: the complete managed directory downstream AOT should use
# (<bake>/patched-game when mod patches changed a game assembly, otherwise the
# original resolved game directory). For an NRO that loads baked mods, link
# with DEFAULT_ASSEMBLY=<bake.json.bootstrap.defaultAssembly> (default
# /BakedMods.dll) so the launcher runs BakedModBootstrap.Main instead of
# Stardew Valley.dll's Program.Main.
#
# Outputs under <workdir>/build/bake/ (or --output-dir):
#   patch-plan.json                    Patcher registry-shaped plan (apply-derived from
#                                      patch-application-report.json when Patcher apply ran on a
#                                      generated plan; scan-only in plan-only mode; --patch-plan copy)
#   patch-plan-full.json               full plan ({entries, dynamicCalls}) matching patch-plan.json (when generated)
#   patcher-plan.log                   Patcher plan stdout/stderr (when run)
#   patched-game/                      complete managed set (passthrough copy or with applied patches)
#   patch-application-report.json      Patcher apply report (only when Patcher apply ran)
#   patcher-apply.log                  Patcher apply stdout/stderr, incl. the apply-derived plan export (only when Patcher apply ran)
#   harmony-build.log                  dotnet build log of the 0Harmony facade (--build-harmony only)
#   catalog/                           stardewmapi-nx-baking output (BakedModCatalog.g.cs,
#                                      GeneratedApiProxies.g.cs, BakedModBootstrap.g.cs,
#                                      SwitchHostPaths.cs, SwitchPlatformHost.cs,
#                                      SwitchHostBootstrap.cs, BakedMods.csproj,
#                                      baked-catalog.json, api-proxies.json,
#                                      bin/Release/net8.0/BakedMods.dll, ...)
#   smapi-internal/                    SMAPI core files to copy to sdmc:/switch/StardewMAPI-nx/smapi-internal
#                                      (config.json, metadata.json, blacklist.json, i18n/*.json)
#   baking-result.json                 BakingResult JSON (--json)
#   baking.log                         baking CLI stdout/stderr
#   mods.json                          mod discovery record
#   aot-inputs/*.dll                   extra managed AOT input directory
#   newtonsoft-patch.json              GamePatcher apply report for the aot-inputs Newtonsoft pass
#   newtonsoft-patch.log               GamePatcher apply stdout/stderr
#   bake.json                          stage manifest (stardewmapi-nx.bake/1)
#
# Exit status:
#   0  bake stage completed (or --dry-run / --version / --help)
#   1  invalid input, malformed JSON or a Patcher/baking CLI failure
#   3  a required tool/CLI/SMAPI build/input directory is missing or unusable

set -euo pipefail

STARDEWMAPI_NX_LOG_TAG="stage_bake"
# shellcheck source=common.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

STAGE_BAKE_VERSION="1.0.0"

usage() {
    cat <<'EOF'
Usage: scripts/stage_bake.sh --workdir PATH [options]

Bakes mods into a managed catalog (StardewMAPI.Nx.Baking) and collects the
extra managed assemblies for scripts/stage_aot.sh --extra-assemblies-dir.

Options:
  --workdir PATH          Work/cache root (default: $STARDEWMAPI_NX_WORKDIR or
                          ~/.cache/stardewmapi-nx)
  --prepare-dir PATH      Prepare stage (default: <workdir>/build/prepare)
  --patch-dir PATH        Patch stage (default: <workdir>/build/patch)
  --mods-dir PATH         Prepared mods root (default: <prepare-dir>/mods)
  --game-dir PATH         Managed game directory used for references and as
                          the patch-apply target (default: <patch-dir>/game/managed
                          when it exists, else <prepare-dir>/game/managed)
  --smapi-dir PATH        Directory containing the no-JIT StardewModdingAPI.dll
                          and siblings SMAPI.Toolkit.dll, SMAPI.Toolkit.CoreInterfaces.dll,
                          Newtonsoft.Json.dll (default: $STARDEWMAPI_NX_SMAPI_DIR,
                          then the repo build output
                          external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release)
  --smapi-dll PATH        Explicit no-JIT StardewModdingAPI.dll (siblings are
                          read from its directory; default: $STARDEWMAPI_NX_SMAPI_DLL)
  --monogame-dll PATH     Explicit MonoGame.Framework.dll reference override
                          (default: the game directory's patched MonoGame; e.g.
                          repo native/monogame-compat/out/MonoGame.Framework.dll;
                          env: $STARDEWMAPI_NX_BAKE_MONOGAME_DLL, then
                          $STARDEWMAPI_NX_MONOGAME_DLL)
  --patch-plan PATH       Use this patch plan JSON (array or {entries:[...]})
                          instead of running the Patcher plan command
  --output-dir PATH       Bake stage output (default: <workdir>/build/bake)
  --baking-cli PATH       Built stardewmapi-nx-baking.dll (default:
                          $STARDEWMAPI_NX_BAKING_DLL, then
                          src/StardewMAPI.Nx.Baking/Cli/bin/Release/net11.0/...)
  --patcher-cli PATH      Built StardewMAPI.Nx.Patcher.Cli.dll (default:
                          $STARDEWMAPI_NX_PATCHER_DLL, then
                          src/StardewMAPI.Nx.Patcher/Cli/bin/Release/net11.0/...)
  --gamepatcher-dll PATH  Built StardewMAPI.Nx.GamePatcher.Cli.dll used for
                          --patch-newtonsoft (default:
                          $STARDEWMAPI_NX_GAMEPATCHER_DLL, then
                          src/StardewMAPI.Nx.GamePatcher/Cli/bin/Release/...)
  --patch-newtonsoft      Apply GamePatcher's disable-newtonsoft-dynamic-delegates
                          pass to aot-inputs/Newtonsoft.Json.dll (default:
                          on when the GamePatcher CLI is found). Requires the
                          GamePatcher CLI (exit 3 when missing).
  --no-patch-newtonsoft   Keep the staged Newtonsoft.Json.dll unpatched.
  --mod-content-images PATH
                          Compiled managed PNG decode helper (assembly
                          StardewMAPI.Nx.ModContent). Copied into aot-inputs and
                          passed to GamePatcher --mod-content-images so
                          aot-inputs/StardewModdingAPI.dll is patched with passes
                          use-managed-mod-content-images (ModContentManager
                          PNG decoding uses the managed helper instead of
                          SkiaSharp/libSkiaSharp) and smapi-lazy-tilesheet-probe
                          (ModContentManager.FixTilesheetPaths probes tilesheet
                          existence with DoesAssetExist instead of loading the
                          texture; runtime kill switch
                          STARDEWMAPI_SMAPI_LAZY_TILESHEETS=0). Default:
                          $STARDEWMAPI_NX_MOD_CONTENT_IMAGES, then
                          src/StardewMAPI.Nx.ModContent/bin/{Release,Debug}/net8.0/
                          StardewMAPI.Nx.ModContent.dll. When missing, SMAPI is
                          left unpatched and a warning is logged.
  --jit-shim-dll PATH     Compiled AOT JIT-conduit shim (assembly
                          StardewMAPI.Nx.JitShim). Copied into aot-inputs and
                          used with GamePatcher pass aot-jit-shim to rewrite
                          DynamicMethod/ILGenerator and Expression.Compile
                          factories in every mod assembly staged into
                          aot-inputs. Default: $STARDEWMAPI_NX_JIT_SHIM, then
                          src/StardewMAPI.Nx.JitShim/bin/Release/net8.0/
                          StardewMAPI.Nx.JitShim.dll. When missing or when the
                          GamePatcher CLI is unavailable, mod assemblies are
                          left unpatched and a warning is logged.
  --harmony-dll PATH      Explicit AOT-safe 0Harmony facade DLL (default:
                          $STARDEWMAPI_NX_HARMONY_DLL, then <smapi-dir>/0Harmony.dll,
                          then external/Switch-Smapi/upstream/SMAPI/src/0Harmony/bin/Release/0Harmony.dll)
  --build-harmony         Build the 0Harmony facade with dotnet before baking
  --transpilers           Re-plan/re-apply the patch plan with offline
                          [HarmonyTranspiler] execution enabled (Patcher apply
                          --transpilers --transpiler-host <dll>, worker
                          StardewMAPI.Nx.TranspilerHost on .NET 8 + real
                          Lib.Harmony 2.3.3); applied transpilers are marked
                          applied in the apply-derived patch-plan.json.
                          Default: enabled automatically when the host DLL and
                          the .NET 8 runtime are available (see
                          STARDEWMAPI_NX_TRANSPILERS); fails when requested but
                          unavailable.
  --no-transpilers        Leave transpiler patches unsupported (pre-M2 plan).
  --transpiler-host PATH  Built StardewMAPI.Nx.TranspilerHost.dll (default:
                          $STARDEWMAPI_NX_TRANSPILER_HOST, then
                          src/StardewMAPI.Nx.TranspilerHost/bin/Release/net8.0/...)
  --smapi-internal-dir PATH
                          Directory holding SMAPI's internal files to stage into
                          <output-dir>/smapi-internal (config.json, optional
                          metadata.json/blacklist.json, i18n/*.json). Default:
                          <smapi-dir> (SMAPI.config.json -> config.json,
                          SMAPI.metadata.json -> metadata.json,
                          SMAPI.blacklist.json -> blacklist.json) with i18n from
                          <smapi-dir>/i18n or external/Switch-Smapi/upstream/SMAPI/src/SMAPI/i18n
                          (env: $STARDEWMAPI_NX_SMAPI_INTERNAL_DIR)
  --no-compile            Pass no --compile to the baking CLI (catalog sources
                          only; BakedMods.dll is not produced and is not added
                          to aot-inputs)
  --minimal-aot-inputs    Collect only the minimal runtime set into aot-inputs:
                          BakedMods.dll, SMAPI core (StardewModdingAPI.dll,
                          SMAPI.Toolkit.dll, SMAPI.Toolkit.CoreInterfaces.dll,
                          Newtonsoft.Json.dll), TMXTile.dll (required by
                          SCore's TMX format registration), 0Harmony.dll and
                          the mod DLLs. The other optional SMAPI dependencies
                          (Mono.Cecil.dll, Mono.Cecil.Pdb.dll,
                          Pathoschild.Http.Client.dll, Markdig.dll,
                          System.Net.Http.Formatting.dll,
                          Newtonsoft.Json.Bson.dll) are not copied; use with
                          scripts/stage_aot.sh --extra-library-trim to fit
                          the +/-128 MiB CALL26 .text budget
                          (docs/research/mods-link-budget.md). Default: full
                          dependency closure.
  --dotnet PATH           dotnet executable (default: $DOTNET or "dotnet")
  --dry-run               Validate prerequisites and print the planned commands
                          without writing anything
  --clean                 Remove the bake stage output directory before running
  --version [VERSION]     Print the script version and exit (no value), or
                          record VERSION in bake.json when a value follows
                          (default: prepare manifest version / 1.00)
  -h, --help              Show this help

Environment:
  STARDEWMAPI_NX_BAKING_DLL, STARDEWMAPI_NX_PATCHER_DLL,
  STARDEWMAPI_NX_GAMEPATCHER_DLL, STARDEWMAPI_NX_MOD_CONTENT_IMAGES,
  STARDEWMAPI_NX_SMAPI_DLL, STARDEWMAPI_NX_SMAPI_DIR,
  STARDEWMAPI_NX_HARMONY_DLL, STARDEWMAPI_NX_SMAPI_INTERNAL_DIR,
  STARDEWMAPI_NX_BAKE_MONOGAME_DLL,
  STARDEWMAPI_NX_MONOGAME_DLL,
  STARDEWMAPI_NX_TRANSPILERS (auto | 1/on | 0/off),
  STARDEWMAPI_NX_TRANSPILER_HOST, DOTNET

The baked catalog assembly (BakedMods.dll) is an executable bootstrap
(BakedModBootstrap.Main -> StardewMAPI.Nx.Host.SwitchHostBootstrap.Run ->
StardewModdingAPI.Hosting.EmbeddedEntry.Run(host, catalog)). Link the NRO with
DEFAULT_ASSEMBLY=/BakedMods.dll (bake.json.bootstrap.defaultAssembly) so
mono_jit_exec runs SMAPI's embedded SGameRunner instead of Stardew Valley.dll's
Program.Main, and copy smapi-internal/ plus the mod data directories
(/switch/StardewMAPI-nx/Mods/<folder>, i.e. sdmc:/switch/StardewMAPI-nx/Mods/<folder> on the SD card) to
the SD card.

Build the CLIs once with:
  dotnet build src/StardewMAPI.Nx.Baking/Cli/StardewMAPI.Nx.Baking.Cli.csproj -c Release
  dotnet build src/StardewMAPI.Nx.Patcher/Cli/StardewMAPI.Nx.Patcher.Cli.csproj -c Release
  dotnet build src/StardewMAPI.Nx.GamePatcher/Cli/StardewMAPI.Nx.GamePatcher.Cli.csproj -c Release
  dotnet build src/StardewMAPI.Nx.ModContent/StardewMAPI.Nx.ModContent.csproj -c Release
  dotnet build external/Switch-Smapi/upstream/SMAPI/src/SMAPI/SMAPI.csproj -c Release \
    -p:GamePath="<Stardew Valley>" -p:CopyToGameFolder=false -p:SMAPI_NO_JIT=true \
    -p:StardewMapiModContentPath="<repo>/src/StardewMAPI.Nx.ModContent/bin/Release/net6.0/StardewMAPI.Nx.ModContent.dll" -t:Rebuild
  dotnet build external/Switch-Smapi/upstream/SMAPI/src/0Harmony/0Harmony.csproj -c Release

Exit status:
  0  bake stage completed (or --dry-run / --version / --help)
  1  invalid input, malformed JSON or a Patcher/baking CLI failure
  3  a required tool/CLI/SMAPI build/input directory is missing or unusable
EOF
}

print_version() {
    printf 'stage_bake.sh %s (stardewmapi-nx)\n' "$STAGE_BAKE_VERSION"
}

WORKDIR=""
PREPARE_DIR=""
PATCH_DIR=""
MODS_DIR=""
GAME_DIR=""
SMAPI_DIR=""
SMAPI_DLL=""
MONOGAME_DLL=""
PATCH_PLAN=""
OUTPUT_DIR=""
BAKING_CLI=""
PATCHER_CLI=""
GAMEPATCHER_CLI=""
HARMONY_DLL_ARG=""
TRANSPILERS_FLAG=""
TRANSPILER_HOST_ARG=""
MOD_CONTENT_IMAGES_ARG="${STARDEWMAPI_NX_MOD_CONTENT_IMAGES:-}"
JIT_SHIM_ARG="${STARDEWMAPI_NX_JIT_SHIM:-}"
SMAPI_INTERNAL_DIR_ARG="${STARDEWMAPI_NX_SMAPI_INTERNAL_DIR:-}"
DOTNET_BIN="${STARDEWMAPI_NX_DOTNET:-${DOTNET:-dotnet}}"
VERSION_ARG=""
NO_COMPILE=0
MINIMAL_AOT_INPUTS=0
PATCH_NEWTONSOFT=1
PATCH_NEWTONSOFT_EXPLICIT=0
MODCONTENT_PATCH_MODE="disabled"
MODCONTENT_PATCH_STATUS=""
MODCONTENT_PATCH_INPUT_SHA=""
MODCONTENT_PATCH_OUTPUT_SHA=""
MODCONTENT_PATCH_OUTPUT_BYTES=""
MODCONTENT_PATCH_VERIFIED=""
MODCONTENT_PATCH_REASON=""
MODCONTENT_PATCH_PASS="use-managed-mod-content-images"
SMAPI_TILESHEET_PATCH_PASS="smapi-lazy-tilesheet-probe"
BUILD_HARMONY=0
DRY_RUN=0
CLEAN=0

while [[ $# -gt 0 ]]; do
    case "$1" in
        --workdir)
            [[ $# -ge 2 ]] || die "--workdir requires a path"
            WORKDIR="$2"; shift 2 ;;
        --workdir=*)
            WORKDIR="${1#*=}"; shift ;;
        --prepare-dir)
            [[ $# -ge 2 ]] || die "--prepare-dir requires a path"
            PREPARE_DIR="$2"; shift 2 ;;
        --prepare-dir=*)
            PREPARE_DIR="${1#*=}"; shift ;;
        --patch-dir)
            [[ $# -ge 2 ]] || die "--patch-dir requires a path"
            PATCH_DIR="$2"; shift 2 ;;
        --patch-dir=*)
            PATCH_DIR="${1#*=}"; shift ;;
        --mods-dir)
            [[ $# -ge 2 ]] || die "--mods-dir requires a path"
            MODS_DIR="$2"; shift 2 ;;
        --mods-dir=*)
            MODS_DIR="${1#*=}"; shift ;;
        --game-dir)
            [[ $# -ge 2 ]] || die "--game-dir requires a path"
            GAME_DIR="$2"; shift 2 ;;
        --game-dir=*)
            GAME_DIR="${1#*=}"; shift ;;
        --smapi-dir)
            [[ $# -ge 2 ]] || die "--smapi-dir requires a path"
            SMAPI_DIR="$2"; shift 2 ;;
        --smapi-dir=*)
            SMAPI_DIR="${1#*=}"; shift ;;
        --smapi-dll)
            [[ $# -ge 2 ]] || die "--smapi-dll requires a path"
            SMAPI_DLL="$2"; shift 2 ;;
        --smapi-dll=*)
            SMAPI_DLL="${1#*=}"; shift ;;
        --monogame-dll)
            [[ $# -ge 2 ]] || die "--monogame-dll requires a path"
            MONOGAME_DLL="$2"; shift 2 ;;
        --monogame-dll=*)
            MONOGAME_DLL="${1#*=}"; shift ;;
        --patch-plan)
            [[ $# -ge 2 ]] || die "--patch-plan requires a path"
            PATCH_PLAN="$2"; shift 2 ;;
        --patch-plan=*)
            PATCH_PLAN="${1#*=}"; shift ;;
        --output-dir)
            [[ $# -ge 2 ]] || die "--output-dir requires a path"
            OUTPUT_DIR="$2"; shift 2 ;;
        --output-dir=*)
            OUTPUT_DIR="${1#*=}"; shift ;;
        --baking-cli)
            [[ $# -ge 2 ]] || die "--baking-cli requires a path"
            BAKING_CLI="$2"; shift 2 ;;
        --baking-cli=*)
            BAKING_CLI="${1#*=}"; shift ;;
        --patcher-cli)
            [[ $# -ge 2 ]] || die "--patcher-cli requires a path"
            PATCHER_CLI="$2"; shift 2 ;;
        --patcher-cli=*)
            PATCHER_CLI="${1#*=}"; shift ;;
        --gamepatcher-dll)
            [[ $# -ge 2 ]] || die "--gamepatcher-dll requires a path"
            GAMEPATCHER_CLI="$2"; shift 2 ;;
        --gamepatcher-dll=*)
            GAMEPATCHER_CLI="${1#*=}"; shift ;;
        --patch-newtonsoft)
            if [[ "${PATCH_NEWTONSOFT_EXPLICIT:-0}" == "1" && "$PATCH_NEWTONSOFT" == "0" ]]; then
                die "--patch-newtonsoft and --no-patch-newtonsoft are mutually exclusive"
            fi
            PATCH_NEWTONSOFT=1; PATCH_NEWTONSOFT_EXPLICIT=1; shift ;;
        --no-patch-newtonsoft)
            if [[ "${PATCH_NEWTONSOFT_EXPLICIT:-0}" == "1" && "$PATCH_NEWTONSOFT" == "1" ]]; then
                die "--patch-newtonsoft and --no-patch-newtonsoft are mutually exclusive"
            fi
            PATCH_NEWTONSOFT=0; PATCH_NEWTONSOFT_EXPLICIT=1; shift ;;
        --mod-content-images)
            [[ $# -ge 2 ]] || die "--mod-content-images requires a path"
            MOD_CONTENT_IMAGES_ARG="$2"; shift 2 ;;
        --mod-content-images=*)
            MOD_CONTENT_IMAGES_ARG="${1#*=}"; shift ;;
        --jit-shim-dll)
            [[ $# -ge 2 ]] || die "--jit-shim-dll requires a path"
            JIT_SHIM_ARG="$2"; shift 2 ;;
        --jit-shim-dll=*)
            JIT_SHIM_ARG="${1#*=}"; shift ;;
        --harmony-dll)
            [[ $# -ge 2 ]] || die "--harmony-dll requires a path"
            HARMONY_DLL_ARG="$2"; shift 2 ;;
        --harmony-dll=*)
            HARMONY_DLL_ARG="${1#*=}"; shift ;;
        --smapi-internal-dir)
            [[ $# -ge 2 ]] || die "--smapi-internal-dir requires a path"
            SMAPI_INTERNAL_DIR_ARG="$2"; shift 2 ;;
        --smapi-internal-dir=*)
            SMAPI_INTERNAL_DIR_ARG="${1#*=}"; shift ;;
        --build-harmony)
            BUILD_HARMONY=1; shift ;;
        --transpilers)
            if [[ "${TRANSPILERS_FLAG:-}" == "off" ]]; then
                die "--transpilers and --no-transpilers are mutually exclusive"
            fi
            TRANSPILERS_FLAG="on"; shift ;;
        --no-transpilers)
            if [[ "${TRANSPILERS_FLAG:-}" == "on" ]]; then
                die "--transpilers and --no-transpilers are mutually exclusive"
            fi
            TRANSPILERS_FLAG="off"; shift ;;
        --transpiler-host)
            [[ $# -ge 2 ]] || die "--transpiler-host requires a path"
            TRANSPILER_HOST_ARG="$2"; shift 2 ;;
        --transpiler-host=*)
            TRANSPILER_HOST_ARG="${1#*=}"; shift ;;
        --no-compile)
            NO_COMPILE=1; shift ;;
        --minimal-aot-inputs)
            MINIMAL_AOT_INPUTS=1; shift ;;
        --minimal-aot-inputs=*)
            case "${1#*=}" in
                1|true|yes) MINIMAL_AOT_INPUTS=1 ;;
                0|false|no) MINIMAL_AOT_INPUTS=0 ;;
                *) die "--minimal-aot-inputs takes no value (or 1/0): $1" ;;
            esac
            shift ;;
        --dotnet)
            [[ $# -ge 2 ]] || die "--dotnet requires a path"
            DOTNET_BIN="$2"; shift 2 ;;
        --dotnet=*)
            DOTNET_BIN="${1#*=}"; shift ;;
        --dry-run)
            DRY_RUN=1; shift ;;
        --clean)
            CLEAN=1; shift ;;
        --version)
            if [[ $# -ge 2 && "$2" != -* ]]; then
                VERSION_ARG="$2"; shift 2
            else
                print_version; exit 0
            fi ;;
        --version=*)
            VERSION_ARG="${1#*=}"; shift ;;
        -h|--help)
            usage; exit 0 ;;
        *)
            usage >&2
            die "unknown argument: $1" ;;
    esac
done

missing_prereq() {
    error "$*"
    log "Prerequisite for stage_bake is missing or unusable (exit 3)."
    exit 3
}

print_cmd() {
    printf '  '
    printf '%q ' "$@"
    printf '\n'
}

WORKDIR="$(resolve_workdir "$WORKDIR")"
ensure_outside_repo "$WORKDIR" "work directory" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO
PREPARE_DIR="${PREPARE_DIR:-$(stage_dir_for "$WORKDIR" prepare)}"
PREPARE_DIR="$(abspath "$PREPARE_DIR")"
PATCH_DIR="${PATCH_DIR:-$(stage_dir_for "$WORKDIR" patch)}"
PATCH_DIR="$(abspath "$PATCH_DIR")"
PATCHED_MODS_DIR="$PATCH_DIR/patched-mods"
OUTPUT_DIR="${OUTPUT_DIR:-$(stage_dir_for "$WORKDIR" bake)}"
OUTPUT_DIR="$(abspath "$OUTPUT_DIR")"
ensure_outside_repo "$OUTPUT_DIR" "bake stage directory" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO

if [[ -z "$MODS_DIR" ]]; then
    MODS_DIR="$PREPARE_DIR/mods"
fi
MODS_DIR="$(abspath "$MODS_DIR")"
if [[ ! -d "$MODS_DIR" ]]; then
    error "mods directory not found: $MODS_DIR"
    log "Run scripts/stage_prepare.sh first (it stages <prepare>/mods), or pass --mods-dir PATH."
    missing_prereq "mods directory not found: $MODS_DIR"
fi

GAME_DIR_MODE="explicit"
if [[ -z "$GAME_DIR" ]]; then
    if [[ -d "$PATCH_DIR/game/managed" ]]; then
        GAME_DIR="$PATCH_DIR/game/managed"
        GAME_DIR_MODE="patch"
    elif [[ -d "$PREPARE_DIR/game/managed" ]]; then
        GAME_DIR="$PREPARE_DIR/game/managed"
        GAME_DIR_MODE="prepare"
    else
        error "managed game directory not found (looked for $PATCH_DIR/game/managed and $PREPARE_DIR/game/managed)"
        log "Run scripts/stage_prepare.sh and scripts/stage_patch.sh first, or pass --game-dir PATH."
        missing_prereq "managed game directory not found"
    fi
fi
GAME_DIR="$(abspath "$GAME_DIR")"
if [[ ! -d "$GAME_DIR" ]]; then
    missing_prereq "game directory not found: $GAME_DIR"
fi
if [[ ! -f "$GAME_DIR/Stardew Valley.dll" ]]; then
    error "game directory has no Stardew Valley.dll: $GAME_DIR"
    log "Point --game-dir at <patch>/game/managed, <prepare>/game/managed or a desktop Stardew Valley install."
    missing_prereq "game directory is missing Stardew Valley.dll"
fi

# --- Tools and inputs ------------------------------------------------------
if [[ "$DOTNET_BIN" == */* || "$DOTNET_BIN" == *\\* ]]; then
    if [[ ! -x "$DOTNET_BIN" ]]; then
        missing_prereq "dotnet executable not found or not executable: $DOTNET_BIN"
    fi
else
    if ! command -v "$DOTNET_BIN" >/dev/null 2>&1; then
        missing_prereq "required command '$DOTNET_BIN' was not found in PATH; install the .NET 11 SDK or pass --dotnet PATH / set DOTNET"
    fi
fi
if ! command -v python3 >/dev/null 2>&1; then
    missing_prereq "required command 'python3' was not found in PATH; stage_bake uses it for mod discovery, PE validation and JSON manifests"
fi

# --- SMAPI (no-JIT build) --------------------------------------------------
if [[ -n "$SMAPI_DLL" && -n "$SMAPI_DIR" ]]; then
    die "pass either --smapi-dir or --smapi-dll, not both"
fi
if [[ -z "$SMAPI_DLL" && -z "$SMAPI_DIR" ]]; then
    SMAPI_DLL="${STARDEWMAPI_NX_SMAPI_DLL:-}"
    SMAPI_DIR="${STARDEWMAPI_NX_SMAPI_DIR:-}"
fi
if [[ -n "$SMAPI_DLL" ]]; then
    SMAPI_DLL="$(abspath "$SMAPI_DLL")"
    SMAPI_DIR="$(dirname "$SMAPI_DLL")"
elif [[ -n "$SMAPI_DIR" ]]; then
    SMAPI_DIR="$(abspath "$SMAPI_DIR")"
    SMAPI_DLL="$SMAPI_DIR/StardewModdingAPI.dll"
else
    SMAPI_DIR="$STARDEWMAPI_NX_REPO_ROOT/external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release"
    SMAPI_DIR="$(abspath "$SMAPI_DIR")"
    SMAPI_DLL="$SMAPI_DIR/StardewModdingAPI.dll"
fi
if [[ ! -f "$SMAPI_DLL" ]]; then
    error "no-JIT StardewModdingAPI.dll not found: $SMAPI_DLL"
    log "Build it once with:"
    log "  dotnet build external/Switch-Smapi/upstream/SMAPI/src/SMAPI/SMAPI.csproj -c Release -p:GamePath=\"<Stardew Valley>\" -p:CopyToGameFolder=false -p:SMAPI_NO_JIT=true -p:StardewMapiModContentPath=\"<repo>/src/StardewMAPI.Nx.ModContent/bin/Release/net6.0/StardewMAPI.Nx.ModContent.dll\" -t:Rebuild"
    log "Or pass --smapi-dll PATH / --smapi-dir PATH (or set STARDEWMAPI_NX_SMAPI_DLL / STARDEWMAPI_NX_SMAPI_DIR)."
    missing_prereq "no-JIT StardewModdingAPI.dll not found: $SMAPI_DLL"
fi

# --- Offline transpiler host ([HarmonyTranspiler] execution) ----------------
# Enabled when the worker DLL (net8.0 + real Lib.Harmony 2.3.3) and the .NET 8
# runtime are available; --no-transpilers / STARDEWMAPI_NX_TRANSPILERS=0 opts out.
find_transpiler_host_dll() {
    local explicit="$1"
    local candidates=()
    if [[ -n "$explicit" ]]; then
        candidates=("$explicit")
    elif [[ -n "${STARDEWMAPI_NX_TRANSPILER_HOST:-}" ]]; then
        candidates=("$STARDEWMAPI_NX_TRANSPILER_HOST")
    else
        local project_dir="$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.TranspilerHost"
        candidates=(
            "$project_dir/bin/Release/net8.0/StardewMAPI.Nx.TranspilerHost.dll"
            "$project_dir/bin/Release/net8.0/publish/StardewMAPI.Nx.TranspilerHost.dll"
            "$(toolchain_dir_for "$WORKDIR")/transpiler-host/StardewMAPI.Nx.TranspilerHost.dll"
            "$project_dir/bin/Debug/net8.0/StardewMAPI.Nx.TranspilerHost.dll"
        )
    fi
    local candidate
    for candidate in "${candidates[@]}"; do
        if [[ -f "$candidate" ]]; then
            abspath "$candidate"
            return 0
        fi
    done
    return 1
}

TRANSPILERS_SETTING="${TRANSPILERS_FLAG:-${STARDEWMAPI_NX_TRANSPILERS:-auto}}"
case "$TRANSPILERS_SETTING" in
    auto|"") TRANSPILERS_SETTING="auto" ;;
    1|on|true|yes) TRANSPILERS_SETTING="on" ;;
    0|off|false|no) TRANSPILERS_SETTING="off" ;;
    *) die "STARDEWMAPI_NX_TRANSPILERS must be auto, 1/on/true or 0/off/false: $TRANSPILERS_SETTING" ;;
esac
TRANSPILERS_ENABLED=0
TRANSPILERS_MODE="disabled"
TRANSPILER_HOST=""
TRANSPILER_DISABLED_REASON=""
if [[ "$TRANSPILERS_SETTING" != "off" ]]; then
    if ! TRANSPILER_HOST="$(find_transpiler_host_dll "$TRANSPILER_HOST_ARG")"; then
        TRANSPILER_HOST=""
        TRANSPILER_DISABLED_REASON="StardewMAPI.Nx.TranspilerHost.dll not found (build src/StardewMAPI.Nx.TranspilerHost -c Release)"
    elif ! "$DOTNET_BIN" --list-runtimes 2>/dev/null | grep -qE '^Microsoft\.NETCore\.App 8\.'; then
        TRANSPILER_DISABLED_REASON=".NET 8 runtime not installed (Lib.Harmony 2.3.3 requires Microsoft.NETCore.App 8.x)"
    else
        TRANSPILERS_ENABLED=1
        TRANSPILERS_MODE="enabled"
    fi
    if (( ! TRANSPILERS_ENABLED )); then
        if [[ "$TRANSPILERS_SETTING" == "on" ]]; then
            missing_prereq "offline transpilers requested but unavailable: $TRANSPILER_DISABLED_REASON (pass --transpiler-host PATH / STARDEWMAPI_NX_TRANSPILER_HOST, or --no-transpilers)"
        fi
        warn "Offline transpilers disabled: $TRANSPILER_DISABLED_REASON; transpiler patches stay unsupported."
    fi
fi
TRANSPILER_APPLY_ARGS=()
if (( TRANSPILERS_ENABLED )); then
    TRANSPILER_APPLY_ARGS=(--transpilers --transpiler-host "$TRANSPILER_HOST")
    if [[ -d "$SMAPI_DIR" ]]; then
        # SMAPI build directory: the host probes it for StardewModdingAPI.dll & co when a transpiler
        # references SMAPI types.
        TRANSPILER_APPLY_ARGS+=(--probe-dir "$SMAPI_DIR")
    fi
fi

smapi_has_nojit_contract() {
    python3 - "$1" <<'PY'
import sys
try:
    with open(sys.argv[1], "rb") as handle:
        data = handle.read()
except OSError:
    sys.exit(2)
# IBakedModCatalog/EmbeddedEntry prove the no-JIT SMAPI host; the ModContent bridge reference
# (toast/loading progress overlay) only compiles in with -p:StardewMapiModContentPath.
ok = b"IBakedModCatalog" in data and b"EmbeddedEntry" in data
bridge = b"StardewMAPI.Nx.ModContent" in data or b"ToastOverlay" in data
sys.exit(0 if ok and bridge else 3 if ok else 1)
PY
}
smapi_contract_status=0
smapi_has_nojit_contract "$SMAPI_DLL" || smapi_contract_status=$?
if (( smapi_contract_status == 3 )); then
    error "StardewModdingAPI.dll is a no-JIT build but lacks the StardewMAPI.Nx.ModContent error/loading bridge: $SMAPI_DLL"
    log "Rebuild with -p:SMAPI_NO_JIT=true -p:StardewMapiModContentPath=<repo>/src/StardewMAPI.Nx.ModContent/bin/Release/net6.0/StardewMAPI.Nx.ModContent.dll (see --help). Without it toasts and loading progress compile to no-ops."
    missing_prereq "StardewModdingAPI.dll has no ModContent bridge (StardewMapiModContentPath missing)"
elif (( smapi_contract_status != 0 )); then
    error "StardewModdingAPI.dll does not look like the SMAPI_NO_JIT build (missing StardewModdingAPI.Hosting.IBakedModCatalog/EmbeddedEntry): $SMAPI_DLL"
    log "Rebuild with -p:SMAPI_NO_JIT=true -p:StardewMapiModContentPath=\"<repo>/src/StardewMAPI.Nx.ModContent/bin/Release/net6.0/StardewMAPI.Nx.ModContent.dll\" (see --help). The desktop build cannot host a baked catalog."
    missing_prereq "StardewModdingAPI.dll is not a no-JIT build"
fi

# Patch-stage SMAPI target: stage_patch.sh can apply mod Harmony patches to the
# no-JIT SMAPI build assemblies and writes the patched copies to
# <patch>/smapi-patched/. Prefer those copies when staging aot-inputs (baking
# references can keep the original SMAPI). Missing files fall back to SMAPI_DIR.
SMAPI_PATCHED_DIR="$PATCH_DIR/smapi-patched"
SMAPI_PATCHED_SOURCE=""
if [[ -f "$SMAPI_PATCHED_DIR/StardewModdingAPI.dll" ]]; then
    if smapi_has_nojit_contract "$SMAPI_PATCHED_DIR/StardewModdingAPI.dll"; then
        SMAPI_PATCHED_SOURCE="$SMAPI_PATCHED_DIR/StardewModdingAPI.dll"
        log "Patched SMAPI assembly from patch stage: $SMAPI_PATCHED_SOURCE (sha256 $(sha256 "$SMAPI_PATCHED_SOURCE"))"
    else
        warn "Ignoring $SMAPI_PATCHED_DIR/StardewModdingAPI.dll: it does not look like the SMAPI_NO_JIT build"
    fi
fi
smapi_source_path() {
    local dep="$1"
    # Only use the patch-stage patched SMAPI copies when the patched main DLL passed the no-JIT +
    # ModContent bridge contract; a rejected/stale smapi-patched file must not shadow SMAPI_DIR.
    if [[ -n "$SMAPI_PATCHED_SOURCE" && -f "$SMAPI_PATCHED_DIR/$dep" ]]; then
        printf '%s\n' "$SMAPI_PATCHED_DIR/$dep"
    else
        printf '%s\n' "$SMAPI_DIR/$dep"
    fi
}

SMAPI_CORE_DLLS=(StardewModdingAPI.dll SMAPI.Toolkit.dll SMAPI.Toolkit.CoreInterfaces.dll Newtonsoft.Json.dll)
SMAPI_MISSING_CORE=()
for _dep in "${SMAPI_CORE_DLLS[@]}"; do
    if [[ ! -f "$SMAPI_DIR/$_dep" ]]; then
        SMAPI_MISSING_CORE+=("$_dep")
    fi
done
if (( ${#SMAPI_MISSING_CORE[@]} > 0 )); then
    error "SMAPI directory is missing runtime dependency(ies): ${SMAPI_MISSING_CORE[*]} (dir: $SMAPI_DIR)"
    log "The no-JIT SMAPI build output must contain StardewModdingAPI.dll plus SMAPI.Toolkit.dll, SMAPI.Toolkit.CoreInterfaces.dll and Newtonsoft.Json.dll."
    log "Build it with: dotnet build external/Switch-Smapi/upstream/SMAPI/src/SMAPI/SMAPI.csproj -c Release -p:GamePath=\"<Stardew Valley>\" -p:CopyToGameFolder=false -p:SMAPI_NO_JIT=true -p:StardewMapiModContentPath=\"<repo>/src/StardewMAPI.Nx.ModContent/bin/Release/net6.0/StardewMAPI.Nx.ModContent.dll\" -t:Rebuild"
    missing_prereq "SMAPI runtime dependency missing: ${SMAPI_MISSING_CORE[*]}"
fi
# Additional non-game SMAPI runtime dependencies shipped in the SMAPI bin folder.
SMAPI_DEPENDENCY_DLLS=(Mono.Cecil.dll Mono.Cecil.Pdb.dll Pathoschild.Http.Client.dll TMXTile.dll Markdig.dll System.Net.Http.Formatting.dll Newtonsoft.Json.Bson.dll)
# Minimal runtime subset (--minimal-aot-inputs): TMXTile.dll is referenced by
# SCore's TMX format registration; the rest are only pulled in by unreachable
# SMAPI subsystems once stage_aot.sh --extra-library-trim trims by reachability.
SMAPI_MINIMAL_DEPENDENCY_DLLS=(TMXTile.dll)

# Optional explicit SMAPI internal files directory (--smapi-internal-dir).
if [[ -n "$SMAPI_INTERNAL_DIR_ARG" ]]; then
    SMAPI_INTERNAL_DIR_ARG="$(abspath "$SMAPI_INTERNAL_DIR_ARG")"
    if [[ ! -d "$SMAPI_INTERNAL_DIR_ARG" ]]; then
        missing_prereq "--smapi-internal-dir not found: $SMAPI_INTERNAL_DIR_ARG"
    fi
fi

# Optional MonoGame reference override.
MONOGAME_DLL="${MONOGAME_DLL:-${STARDEWMAPI_NX_BAKE_MONOGAME_DLL:-${STARDEWMAPI_NX_MONOGAME_DLL:-}}}"
if [[ -n "$MONOGAME_DLL" ]]; then
    MONOGAME_DLL="$(abspath "$MONOGAME_DLL")"
    if [[ ! -f "$MONOGAME_DLL" ]]; then
        missing_prereq "--monogame-dll not found: $MONOGAME_DLL"
    fi
fi

# --- Tool discovery --------------------------------------------------------
find_baking_cli() {
    local explicit="$1"
    if [[ -n "$explicit" ]]; then
        abspath "$explicit"
        return 0
    fi
    if [[ -n "${STARDEWMAPI_NX_BAKING_DLL:-}" ]]; then
        abspath "$STARDEWMAPI_NX_BAKING_DLL"
        return 0
    fi
    local cli_dir="$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.Baking/Cli"
    local candidates=(
        "$cli_dir/bin/Release/net11.0/stardewmapi-nx-baking.dll"
        "$cli_dir/bin/Release/net11.0/StardewMAPI.Nx.Baking.Cli.dll"
        "$cli_dir/bin/Release/net11.0/publish/stardewmapi-nx-baking.dll"
        "$(toolchain_dir_for "$WORKDIR")/baking/stardewmapi-nx-baking.dll"
    )
    local candidate
    for candidate in "${candidates[@]}"; do
        if [[ -f "$candidate" ]]; then
            abspath "$candidate"
            return 0
        fi
    done
    shopt -s nullglob
    local globbed=(
        "$cli_dir"/bin/Release/*/stardewmapi-nx-baking.dll
        "$cli_dir"/bin/Release/*/publish/stardewmapi-nx-baking.dll
        "$cli_dir"/bin/Release/*/StardewMAPI.Nx.Baking.Cli.dll
        "$cli_dir"/bin/Debug/*/stardewmapi-nx-baking.dll
        "$cli_dir"/bin/Debug/*/publish/stardewmapi-nx-baking.dll
        "$cli_dir"/bin/Debug/*/StardewMAPI.Nx.Baking.Cli.dll
    )
    shopt -u nullglob
    if (( ${#globbed[@]} > 0 )); then
        abspath "${globbed[0]}"
        return 0
    fi
    return 1
}

find_patcher_cli() {
    local explicit="$1"
    if [[ -n "$explicit" ]]; then
        abspath "$explicit"
        return 0
    fi
    if [[ -n "${STARDEWMAPI_NX_PATCHER_DLL:-}" ]]; then
        abspath "$STARDEWMAPI_NX_PATCHER_DLL"
        return 0
    fi
    local cli_dir="$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.Patcher/Cli"
    local candidates=(
        "$cli_dir/bin/Release/net11.0/StardewMAPI.Nx.Patcher.Cli.dll"
        "$cli_dir/bin/Release/net11.0/publish/StardewMAPI.Nx.Patcher.Cli.dll"
        "$(toolchain_dir_for "$WORKDIR")/patcher/StardewMAPI.Nx.Patcher.Cli.dll"
    )
    local candidate
    for candidate in "${candidates[@]}"; do
        if [[ -f "$candidate" ]]; then
            abspath "$candidate"
            return 0
        fi
    done
    shopt -s nullglob
    local globbed=(
        "$cli_dir"/bin/Release/*/StardewMAPI.Nx.Patcher.Cli.dll
        "$cli_dir"/bin/Release/*/publish/StardewMAPI.Nx.Patcher.Cli.dll
        "$cli_dir"/bin/Debug/*/StardewMAPI.Nx.Patcher.Cli.dll
        "$cli_dir"/bin/Debug/*/publish/StardewMAPI.Nx.Patcher.Cli.dll
    )
    shopt -u nullglob
    if (( ${#globbed[@]} > 0 )); then
        abspath "${globbed[0]}"
        return 0
    fi
    return 1
}

find_gamepatcher_cli() {
    local explicit="$1"
    if [[ -n "$explicit" ]]; then
        abspath "$explicit"
        return 0
    fi
    if [[ -n "${STARDEWMAPI_NX_GAMEPATCHER_DLL:-}" ]]; then
        abspath "$STARDEWMAPI_NX_GAMEPATCHER_DLL"
        return 0
    fi
    local cli_dir="$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.GamePatcher/Cli"
    local candidates=(
        "$cli_dir/bin/Release/net11.0/StardewMAPI.Nx.GamePatcher.Cli.dll"
        "$cli_dir/bin/Release/net11.0/publish/StardewMAPI.Nx.GamePatcher.Cli.dll"
        "$(toolchain_dir_for "$WORKDIR")/gamepatcher/StardewMAPI.Nx.GamePatcher.Cli.dll"
    )
    local candidate
    for candidate in "${candidates[@]}"; do
        if [[ -f "$candidate" ]]; then
            abspath "$candidate"
            return 0
        fi
    done
    shopt -s nullglob
    local globbed=(
        "$cli_dir"/bin/Release/*/StardewMAPI.Nx.GamePatcher.Cli.dll
        "$cli_dir"/bin/Release/*/publish/StardewMAPI.Nx.GamePatcher.Cli.dll
        "$cli_dir"/bin/Debug/*/StardewMAPI.Nx.GamePatcher.Cli.dll
        "$cli_dir"/bin/Debug/*/publish/StardewMAPI.Nx.GamePatcher.Cli.dll
    )
    shopt -u nullglob
    if (( ${#globbed[@]} > 0 )); then
        abspath "${globbed[0]}"
        return 0
    fi
    return 1
}

# Optional: GamePatcher CLI for the aot-inputs Newtonsoft.Json pass (default on).
RESOLVED_GAMEPATCHER=""
if (( PATCH_NEWTONSOFT )); then
    if RESOLVED_GAMEPATCHER="$(find_gamepatcher_cli "$GAMEPATCHER_CLI")" && [[ -f "$RESOLVED_GAMEPATCHER" ]]; then
        :
    else
        RESOLVED_GAMEPATCHER=""
        if (( PATCH_NEWTONSOFT_EXPLICIT )); then
            error "GamePatcher CLI DLL not found; --patch-newtonsoft needs it."
            log "Build it with: dotnet build src/StardewMAPI.Nx.GamePatcher/Cli/StardewMAPI.Nx.GamePatcher.Cli.csproj -c Release"
            log "Or pass --gamepatcher-dll PATH / set STARDEWMAPI_NX_GAMEPATCHER_DLL."
            missing_prereq "GamePatcher CLI DLL not found"
        fi
        warn "GamePatcher CLI DLL not found; aot-inputs/Newtonsoft.Json.dll will stay unpatched (build StardewMAPI.Nx.GamePatcher.Cli or pass --gamepatcher-dll / --no-patch-newtonsoft)."
    fi
fi

# Managed mod content PNG decode helper (StardewMAPI.Nx.ModContent.dll) used to patch SMAPI's ModContentManager.
MOD_CONTENT_IMAGES_DLL=""
MOD_CONTENT_IMAGES_SOURCE=""
if [[ -n "$MOD_CONTENT_IMAGES_ARG" ]]; then
    MOD_CONTENT_IMAGES_DLL="$(abspath "$MOD_CONTENT_IMAGES_ARG")"
    if [[ ! -f "$MOD_CONTENT_IMAGES_DLL" ]]; then
        missing_prereq "--mod-content-images helper not found: $MOD_CONTENT_IMAGES_DLL"
    fi
    MOD_CONTENT_IMAGES_SOURCE="arg"
else
    for _mc_candidate in \
        "$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.ModContent/bin/Release/net8.0/StardewMAPI.Nx.ModContent.dll" \
        "$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.ModContent/bin/Debug/net8.0/StardewMAPI.Nx.ModContent.dll"; do
        if [[ -f "$_mc_candidate" ]]; then
            MOD_CONTENT_IMAGES_DLL="$(abspath "$_mc_candidate")"
            MOD_CONTENT_IMAGES_SOURCE="repo-build"
            break
        fi
    done
fi

# AOT JIT-conduit shim (StardewMAPI.Nx.JitShim.dll): records/interpreted DynamicMethod IL and expression trees
# for mod assemblies rewritten by GamePatcher's aot-jit-shim pass.
JIT_SHIM_DLL=""
JIT_SHIM_SOURCE=""
if [[ -n "$JIT_SHIM_ARG" ]]; then
    JIT_SHIM_DLL="$(abspath "$JIT_SHIM_ARG")"
    if [[ ! -f "$JIT_SHIM_DLL" ]]; then
        missing_prereq "--jit-shim-dll helper not found: $JIT_SHIM_DLL"
    fi
    JIT_SHIM_SOURCE="arg"
else
    for _js_candidate in \
        "$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.JitShim/bin/Release/net8.0/StardewMAPI.Nx.JitShim.dll" \
        "$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.JitShim/bin/Debug/net8.0/StardewMAPI.Nx.JitShim.dll"; do
        if [[ -f "$_js_candidate" ]]; then
            JIT_SHIM_DLL="$(abspath "$_js_candidate")"
            JIT_SHIM_SOURCE="repo-build"
            break
        fi
    done
fi

if ! RESOLVED_BAKING_CLI="$(find_baking_cli "$BAKING_CLI")"; then
    error "Baking CLI DLL not found (stardewmapi-nx-baking); stage_bake needs it."
    log "Expected DLL: $STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.Baking/Cli/bin/Release/net11.0/stardewmapi-nx-baking.dll"
    log "Build it with: dotnet build src/StardewMAPI.Nx.Baking/Cli/StardewMAPI.Nx.Baking.Cli.csproj -c Release"
    log "Or override with --baking-cli PATH / STARDEWMAPI_NX_BAKING_DLL."
    missing_prereq "Baking CLI DLL not found"
fi
if [[ ! -f "$RESOLVED_BAKING_CLI" ]]; then
    missing_prereq "baking CLI DLL not found: $RESOLVED_BAKING_CLI"
fi

resolve_patcher_or_exit() {
    local reason="${1:-plan/apply}"
    if ! RESOLVED_PATCHER="$(find_patcher_cli "$PATCHER_CLI")"; then
        error "Managed patcher CLI DLL not found (StardewMAPI.Nx.Patcher.Cli); stage_bake needs it for $reason."
        log "Expected DLL: $STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.Patcher/Cli/bin/Release/net11.0/StardewMAPI.Nx.Patcher.Cli.dll"
        log "Build it with: dotnet build src/StardewMAPI.Nx.Patcher/Cli/StardewMAPI.Nx.Patcher.Cli.csproj -c Release"
        log "Or override with --patcher-cli PATH / STARDEWMAPI_NX_PATCHER_DLL (or pass --patch-plan with no applicable patches)."
        missing_prereq "Patcher CLI DLL not found"
    fi
    if [[ ! -f "$RESOLVED_PATCHER" ]]; then
        missing_prereq "patcher CLI DLL not found: $RESOLVED_PATCHER"
    fi
    if [[ "$(basename "$RESOLVED_PATCHER")" == "StardewMAPI.Nx.Patcher.dll" ]]; then
        die "that is the patcher library, not the CLI entry point: $RESOLVED_PATCHER (use StardewMAPI.Nx.Patcher.Cli.dll)"
    fi
}

# --- Harmony facade discovery ---------------------------------------------
resolve_harmony_dll() {
    HARMONY_DLL=""
    if [[ -n "$HARMONY_DLL_ARG" ]]; then
        HARMONY_DLL="$(abspath "$HARMONY_DLL_ARG")"
        if [[ ! -f "$HARMONY_DLL" ]]; then
            missing_prereq "harmony DLL not found: $HARMONY_DLL (--harmony-dll)"
        fi
        HARMONY_SOURCE="explicit"
        return 0
    fi
    if [[ -n "${STARDEWMAPI_NX_HARMONY_DLL:-}" ]]; then
        HARMONY_DLL="$(abspath "$STARDEWMAPI_NX_HARMONY_DLL")"
        if [[ ! -f "$HARMONY_DLL" ]]; then
            missing_prereq "STARDEWMAPI_NX_HARMONY_DLL not found: $HARMONY_DLL"
        fi
        HARMONY_SOURCE="env"
        return 0
    fi
    local candidate
    local candidates=(
        "$SMAPI_DIR/0Harmony.dll"
        "$STARDEWMAPI_NX_REPO_ROOT/external/Switch-Smapi/upstream/SMAPI/src/0Harmony/bin/Release/0Harmony.dll"
        "$(toolchain_dir_for "$WORKDIR")/harmony/0Harmony.dll"
    )
    # Prefer a candidate that is the AOT-safe facade (exposes HarmonyRuntimeBridge): a SMAPI bin
    # directory that also holds the real bundled 0Harmony.dll must not shadow the facade.
    local fallback=""
    for candidate in "${candidates[@]}"; do
        if [[ -f "$candidate" ]]; then
            candidate="$(abspath "$candidate")"
            if harmony_looks_like_facade "$candidate"; then
                HARMONY_DLL="$candidate"
                HARMONY_SOURCE="discovered"
                return 0
            fi
            if [[ -z "$fallback" ]]; then
                fallback="$candidate"
            fi
        fi
    done
    shopt -s nullglob
    local globbed=(
        "$STARDEWMAPI_NX_REPO_ROOT"/external/Switch-Smapi/upstream/SMAPI/src/0Harmony/bin/Release/*/0Harmony.dll
        "$STARDEWMAPI_NX_REPO_ROOT"/external/Switch-Smapi/upstream/SMAPI/src/0Harmony/bin/Debug/0Harmony.dll
    )
    shopt -u nullglob
    for candidate in "${globbed[@]}"; do
        candidate="$(abspath "$candidate")"
        if harmony_looks_like_facade "$candidate"; then
            HARMONY_DLL="$candidate"
            HARMONY_SOURCE="discovered"
            return 0
        fi
        if [[ -z "$fallback" ]]; then
            fallback="$candidate"
        fi
    done
    if [[ -n "$fallback" ]]; then
        HARMONY_DLL="$fallback"
        HARMONY_SOURCE="discovered"
        return 0
    fi
    HARMONY_DLL=""
    HARMONY_SOURCE="missing"
    return 0
}

harmony_looks_like_facade() {
    python3 - "$1" <<'PY'
import sys
try:
    with open(sys.argv[1], "rb") as handle:
        data = handle.read()
except OSError:
    sys.exit(2)
sys.exit(0 if b"HarmonyRuntimeBridge" in data else 1)
PY
}

# --- Python helpers --------------------------------------------------------
plan_stats_from_stdin() {
    python3 -c "$(cat <<'PY'
import json
import sys

raw = sys.stdin.buffer.read().decode("utf-8-sig")
try:
    data = json.loads(raw)
except Exception as exc:  # noqa: BLE001
    sys.stderr.write("invalid patch plan JSON: %s\n" % exc)
    sys.exit(1)
if isinstance(data, list):
    entries, dynamic = data, []
elif isinstance(data, dict):
    low = {str(k).lower(): v for k, v in data.items()}
    entries = low.get("entries")
    dynamic = low.get("dynamiccalls") or []
    if entries is None:
        sys.stderr.write("patch plan object has no entries array\n")
        sys.exit(1)
    if not isinstance(entries, list):
        sys.stderr.write("patch plan entries is not an array\n")
        sys.exit(1)
else:
    sys.stderr.write("patch plan JSON root must be an array or object\n")
    sys.exit(1)


def get(entry, name):
    if not isinstance(entry, dict):
        return None
    low = {str(k).lower(): v for k, v in entry.items()}
    return low.get(name.lower())


kinds = ["prefix", "postfix", "transpiler", "finalizer"]
statuses = ["applied", "skipped", "unsupported"]


def norm_kind(value):
    if isinstance(value, bool):
        return ""
    if isinstance(value, int):
        return kinds[value] if 0 <= value < len(kinds) else ""
    text = str(value if value is not None else "").strip().lower()
    if text.isdigit():
        index = int(text)
        return kinds[index] if 0 <= index < len(kinds) else ""
    return text


def norm_status(value):
    if isinstance(value, bool):
        return "applied"
    if isinstance(value, int):
        return statuses[value] if 0 <= value < len(statuses) else str(value)
    text = str(value if value is not None else "applied").strip().lower()
    if text.isdigit():
        index = int(text)
        return statuses[index] if 0 <= index < len(statuses) else text
    return text or "applied"


counts = {"applied": 0, "skipped": 0, "unsupported": 0}
supported = 0
transpilers = 0
transpilers_applied = 0
for entry in entries:
    kind = norm_kind(get(entry, "kind"))
    status = norm_status(get(entry, "status"))
    counts[status] = counts.get(status, 0) + 1
    if kind == "transpiler":
        transpilers += 1
        if status == "applied":
            # Only an apply-derived plan marks transpilers applied; a scan-only plan keeps them
            # unsupported, so this never inflates the pre-apply "supported" count.
            transpilers_applied += 1
    if kind in ("prefix", "postfix", "finalizer") and status != "unsupported":
        supported += 1
    if kind == "transpiler" and status == "applied":
        supported += 1
print("PLAN_ENTRIES=%d" % len(entries))
print("PLAN_APPLIED=%d" % counts.get("applied", 0))
print("PLAN_SKIPPED=%d" % counts.get("skipped", 0))
print("PLAN_UNSUPPORTED=%d" % counts.get("unsupported", 0))
print("PLAN_SUPPORTED=%d" % supported)
print("PLAN_TRANSPILERS=%d" % transpilers)
print("PLAN_TRANSPILERS_APPLIED=%d" % transpilers_applied)
print("PLAN_DYNAMIC=%d" % (len(dynamic) if isinstance(dynamic, list) else 0))
PY
)" "$@"
}

PLAN_ENTRIES=0
PLAN_APPLIED=0
PLAN_SKIPPED=0
PLAN_UNSUPPORTED=0
PLAN_SUPPORTED=0
PLAN_TRANSPILERS=0
PLAN_TRANSPILERS_APPLIED=0
PLAN_DYNAMIC=0
PLAN_DERIVED_FROM_APPLY=0
load_plan_stats() {
    local _key _val
    PLAN_ENTRIES=0
    PLAN_APPLIED=0
    PLAN_SKIPPED=0
    PLAN_UNSUPPORTED=0
    PLAN_SUPPORTED=0
    PLAN_TRANSPILERS=0
    PLAN_TRANSPILERS_APPLIED=0
    PLAN_DYNAMIC=0
    while IFS='=' read -r _key _val; do
        case "$_key" in
            PLAN_ENTRIES) PLAN_ENTRIES="$_val" ;;
            PLAN_APPLIED) PLAN_APPLIED="$_val" ;;
            PLAN_SKIPPED) PLAN_SKIPPED="$_val" ;;
            PLAN_UNSUPPORTED) PLAN_UNSUPPORTED="$_val" ;;
            PLAN_SUPPORTED) PLAN_SUPPORTED="$_val" ;;
            PLAN_TRANSPILERS) PLAN_TRANSPILERS="$_val" ;;
            PLAN_TRANSPILERS_APPLIED) PLAN_TRANSPILERS_APPLIED="$_val" ;;
            PLAN_DYNAMIC) PLAN_DYNAMIC="$_val" ;;
        esac
    done <<< "$1"
}

validate_json_file() {
    local _path="$1" _label="$2"
    if ! python3 - "$_path" <<'PY'
import json
import sys
try:
    with open(sys.argv[1], "r", encoding="utf-8-sig") as handle:
        json.load(handle)
except Exception as exc:  # noqa: BLE001
    sys.stderr.write("invalid %s JSON: %s\n" % (sys.argv[1], exc))
    sys.exit(1)
PY
    then
        die "$_label is not valid JSON: $_path"
    fi
}

patch_report_stats() {
    python3 - "$1" <<'PY'
import json
import os
import sys

path = sys.argv[1]
try:
    with open(path, "r", encoding="utf-8-sig") as handle:
        data = json.load(handle)
except Exception as exc:  # noqa: BLE001
    sys.stderr.write("invalid patch application report JSON: %s\n" % exc)
    sys.exit(1)
if not isinstance(data, dict):
    sys.stderr.write("patch application report root is not an object\n")
    sys.exit(1)


def get(*names):
    low = {str(k).lower(): v for k, v in data.items()}
    for name in names:
        if name.lower() in low:
            return low[name.lower()]
    return None


def arr(name):
    value = get(name)
    return value if isinstance(value, list) else []


def base(path):
    return os.path.basename(str(path).replace("\\", "/"))


print("APPLY_APPLIED=%d" % len(arr("applied")))
print("APPLY_SKIPPED=%d" % len(arr("skipped")))
print("APPLY_UNSUPPORTED=%d" % len(arr("unsupported")))
print("APPLY_DYNAMIC=%d" % len(arr("dynamicCalls")))
for item in arr("targetAssembliesWritten"):
    print("APPLY_WRITTEN=%s" % base(item))
for item in arr("errors"):
    print("APPLY_ERROR=%s" % str(item).replace("\n", " ").replace("\r", " "))
PY
}

# Discover mods (manifests + DLLs). Emits unit-separated records on stdout and
# optionally writes a JSON discovery record (path passed as $2).
run_mod_discovery() {
    python3 - "$MODS_DIR" "${1:-}" "$STARDEWMAPI_NX_COMMON_DIR" <<'PY'
import hashlib
import json
import os
import sys

mods_dir = sys.argv[1]
json_out = sys.argv[2] if len(sys.argv) > 2 else ""
common_dir = sys.argv[3] if len(sys.argv) > 3 else ""
if common_dir:
    sys.path.insert(0, common_dir)
from mod_scan import discover_mod_manifests  # noqa: E402


def sanitize(value):
    text = "" if value is None else str(value)
    return text.replace("\x1f", " ").replace("\n", " ").replace("\r", " ")


def fld(value):
    text = sanitize(value)
    return text if text else "-"


def normkey(path):
    return os.path.normcase(os.path.normpath(path))


def inside(child, parent):
    child_key = normkey(child)
    parent_key = normkey(parent)
    if child_key == parent_key:
        return True
    sep = "/" if "/" in parent_key and "\\" not in parent_key else os.sep
    return child_key.startswith(parent_key.rstrip("/\\") + sep)

# Framework/library assemblies the pipeline supplies itself (SMAPI, Harmony facade, Newtonsoft, ...).
# Mods sometimes bundle copies of these next to their entry DLL; they must not be treated as mod
# assemblies (Patcher plan/apply, Harmony facade detection, AOT inputs) or scanned as mod code.
FRAMEWORK_DLL_NAMES = {
    "0harmony.dll", "stardewmoddingapi.dll", "smapi.toolkit.dll", "smapi.toolkit.coreinterfaces.dll",
    "newtonsoft.json.dll", "newtonsoft.json.bson.dll", "mono.cecil.dll", "mono.cecil.pdb.dll",
    "mono.cecil.mdb.dll", "mono.cecil.rocks.dll", "monomod.runtimedetour.dll", "monomod.utils.dll",
    "monomod.ilhelpers.dll", "monomod.backports.dll", "monomod.common.dll", "skiasharp.dll",
    "bakedmods.dll", "netstandard.dll", "mscorlib.dll", "tmxtile.dll", "pathoschild.http.client.dll",
    "markdig.dll", "system.net.http.formatting.dll", "htmlagilitypack.dll", "pintail.dll",
    "vdfconverter.dll",
}
framework_skips = []


def is_runtime_dll(name):
    lower = name.lower()
    if lower in FRAMEWORK_DLL_NAMES:
        return True
    if lower.startswith(("api-ms-win-", "ext-ms-win-", "msvcp", "vcruntime", "concrt")):
        return True
    if lower in ("hostfxr.dll", "hostpolicy.dll", "coreclr.dll", "clrjit.dll", "clretwrc.dll", "mscorrc.dll",
                 "msquic.dll", "dbgshim.dll", "windowsbase.dll", "presentationcore.dll",
                 "presentationframework.dll", "windowsformsintegration.dll", "microsoft.csharp.dll"):
        return True
    if lower.startswith(("mscordaccore", "mscordbi", "microsoft.visualbasic", "microsoft.win32.", "microsoft.diasymreader.native.")):
        return True
    # Third-party game libraries that happen to live under System.* / Microsoft.* stay mod DLLs.
    if lower.startswith(("system.data.hashfunction.", "microsoft.extensions.")):
        return False
    if lower.startswith(("system.", "microsoft.")):
        return True
    return False


def strip_json_noise(text):
    # SMAPI reads manifests with Newtonsoft.Json, which tolerates // and /* */ comments and trailing commas.
    # Python's json module is strict, so strip those (outside strings) before parsing: 55/137 manifests in a
    # real large pack use comments and/or trailing commas (ModManifestBuilder writes a /* ... */ header).
    out = []
    i = 0
    n = len(text)
    in_str = False
    while i < n:
        ch = text[i]
        if in_str:
            out.append(ch)
            if ch == "\\" and i + 1 < n:
                out.append(text[i + 1])
                i += 2
                continue
            if ch == '"':
                in_str = False
            i += 1
            continue
        if ch == '"':
            in_str = True
            out.append(ch)
            i += 1
            continue
        if ch == "/" and i + 1 < n and text[i + 1] == "/":
            j = text.find("\n", i)
            i = n if j < 0 else j
            continue
        if ch == "/" and i + 1 < n and text[i + 1] == "*":
            j = text.find("*/", i + 2)
            i = n if j < 0 else j + 2
            continue
        out.append(ch)
        i += 1
    cleaned = "".join(out)
    res = []
    i = 0
    n = len(cleaned)
    in_str = False
    while i < n:
        ch = cleaned[i]
        if in_str:
            res.append(ch)
            if ch == "\\" and i + 1 < n:
                res.append(cleaned[i + 1])
                i += 2
                continue
            if ch == '"':
                in_str = False
            i += 1
            continue
        if ch == '"':
            in_str = True
            res.append(ch)
            i += 1
            continue
        if ch == ",":
            j = i + 1
            while j < n and cleaned[j] in " \t\r\n":
                j += 1
            if j < n and cleaned[j] in "}]":
                i += 1
                continue
        res.append(ch)
        i += 1
    return "".join(res)

manifest_entries = []
# SMAPI-parity discovery (mod_scan.discover_mod_manifests): stop descending at mod folders so a
# stray nested mod inside another mod's folder (e.g. a DLL under a ContentPatcher pack) is not
# treated as a separate mod, matching SMAPI and the C# ModDiscovery used by the baking CLI.
for _mod_dir, _manifest_path in discover_mod_manifests(mods_dir):
    manifest_entries.append(_manifest_path)
manifest_entries.sort(key=lambda p: sanitize(p).replace("\\", "/").lower())

mods = []
cp_roots = []
claimed = set()

for manifest_path in manifest_entries:
    mod_dir = os.path.dirname(manifest_path)
    record = {
        "directory": mod_dir,
        "manifest": manifest_path,
        "uniqueId": "",
        "name": "",
        "version": "",
        "author": "",
        "entryDll": "",
        "entryDllPath": "",
        "isContentPack": False,
        "contentPackFor": "",
        "error": "",
        "dlls": [],
    }
    data = None
    try:
        with open(manifest_path, "r", encoding="utf-8-sig") as handle:
            raw_text = handle.read()
        try:
            data = json.loads(raw_text)
        except ValueError:
            data = json.loads(strip_json_noise(raw_text))
        if not isinstance(data, dict):
            raise ValueError("manifest root is not an object")
    except Exception as exc:  # noqa: BLE001
        record["error"] = "manifest parse error: %s" % sanitize(exc)
        data = None
    if data is not None:
        # SMAPI matches manifest keys case-insensitively: SMAPI's own Console Commands / Save Backup manifests
        # write "UniqueId" (not "UniqueID"); a case-sensitive lookup drops their uniqueId/entryDll/kind.
        fields = {str(key).lower(): value for key, value in data.items()}
        record["uniqueId"] = sanitize(fields.get("uniqueid") or "")
        record["name"] = sanitize(fields.get("name") or "")
        record["version"] = sanitize(fields.get("version") or "")
        record["author"] = sanitize(fields.get("author") or "")
        content_pack_for = fields.get("contentpackfor")
        if isinstance(content_pack_for, dict):
            cp_fields = {str(key).lower(): value for key, value in content_pack_for.items()}
            record["contentPackFor"] = sanitize(cp_fields.get("uniqueid") or "")
        entry = fields.get("entrydll")
        if isinstance(entry, str):
            record["entryDll"] = sanitize(entry.strip())
        record["isContentPack"] = bool(record["contentPackFor"]) and not record["entryDll"]
    if record["isContentPack"]:
        cp_roots.append(mod_dir)
    entry_path = None
    if record["entryDll"]:
        raw_entry = record["entryDll"].replace("\\", "/")
        candidate = os.path.join(mod_dir, raw_entry)
        if os.path.isabs(record["entryDll"]) or raw_entry.startswith("/") or not inside(candidate, mod_dir):
            message = "EntryDll escapes the mod directory: %s" % record["entryDll"]
            record["error"] = (record["error"] + "; " + message) if record["error"] else message
        elif not os.path.isfile(candidate):
            message = "EntryDll not found: %s" % record["entryDll"]
            record["error"] = (record["error"] + "; " + message) if record["error"] else message
        else:
            record["entryDllPath"] = candidate
            entry_path = candidate
    mod_dlls = []
    if entry_path:
        key = normkey(entry_path)
        claimed.add(key)
        mod_dlls.append({"path": entry_path, "name": os.path.basename(entry_path), "kind": "entry"})
    if not record["isContentPack"]:
        for root, dirs, files in os.walk(mod_dir):
            dirs.sort()
            if normkey(root) != normkey(mod_dir) and any(f.lower() == "manifest.json" for f in files):
                dirs[:] = []
                continue
            for name in sorted(files):
                if not name.lower().endswith(".dll"):
                    continue
                path = os.path.join(root, name)
                key = normkey(path)
                if key in claimed:
                    continue
                claimed.add(key)
                if is_runtime_dll(name):
                    framework_skips.append({"path": path, "name": name, "modDir": mod_dir, "modUniqueId": record["uniqueId"]})
                    continue
                mod_dlls.append({"path": path, "name": name, "kind": "dependency"})
    record["dlls"] = mod_dlls
    mods.append(record)

loose = []
for root, dirs, files in os.walk(mods_dir):
    dirs.sort()
    if any(inside(root, cp) for cp in cp_roots):
        dirs[:] = []
        continue
    for name in sorted(files):
        if not name.lower().endswith(".dll"):
            continue
        path = os.path.join(root, name)
        key = normkey(path)
        if key in claimed:
            continue
        claimed.add(key)
        if is_runtime_dll(name):
            framework_skips.append({"path": path, "name": name, "modDir": "", "modUniqueId": ""})
            continue
        loose.append({"path": path, "name": name, "kind": "loose"})

all_dlls = []
seen = set()
for record in mods:
    for dll in record["dlls"]:
        key = normkey(dll["path"])
        if key in seen:
            continue
        seen.add(key)
        all_dlls.append({
            "path": dll["path"],
            "name": dll["name"],
            "kind": dll["kind"],
            "modDir": record["directory"],
            "modUniqueId": record["uniqueId"],
        })
for dll in loose:
    key = normkey(dll["path"])
    if key in seen:
        continue
    seen.add(key)
    all_dlls.append({
        "path": dll["path"],
        "name": dll["name"],
        "kind": "loose",
        "modDir": "",
        "modUniqueId": "",
    })

payload = {
    "modsDir": mods_dir,
    "mods": mods,
    "dlls": all_dlls,
    "skippedFrameworkDlls": framework_skips,
    "contentPacks": [
        {"directory": record["directory"], "uniqueId": record["uniqueId"], "contentPackFor": record["contentPackFor"]}
        for record in mods if record["isContentPack"]
    ],
    "counts": {
        "mods": len(mods),
        "assemblyMods": sum(1 for record in mods if not record["isContentPack"]),
        "contentPacks": sum(1 for record in mods if record["isContentPack"]),
        "dlls": len(all_dlls),
        "skippedFrameworkDlls": len(framework_skips),
    },
}
if json_out:
    with open(json_out, "w", encoding="utf-8", newline="\n") as handle:
        json.dump(payload, handle, indent=2)
        handle.write("\n")

out = sys.stdout.buffer
for record in mods:
    fields = [
        "MOD",
        fld(record["directory"]),
        fld(record["manifest"]),
        fld(record["uniqueId"]),
        fld(record["name"]),
        fld(record["version"]),
        fld(record["entryDll"]),
        fld(record["entryDllPath"]),
        "1" if record["isContentPack"] else "0",
        fld(record["contentPackFor"]),
        fld(record["error"]),
        str(len(record["dlls"])),
    ]
    out.write(("\x1f".join(fields) + "\n").encode("utf-8", "replace"))
for dll in all_dlls:
    fields = [
        "DLL",
        fld(dll["kind"]),
        fld(dll["path"]),
        fld(dll["modDir"]),
        fld(dll["modUniqueId"]),
    ]
    out.write(("\x1f".join(fields) + "\n").encode("utf-8", "replace"))
for skip in framework_skips:
    fields = [
        "SKIP",
        fld(skip["name"]),
        fld(skip["path"]),
        fld(skip["modDir"]),
        fld(skip["modUniqueId"]),
    ]
    out.write(("\x1f".join(fields) + "\n").encode("utf-8", "replace"))
PY
}

# Reads one path per line, writes "<managed 0/1><US><path>" per line.
python_pe_managed_stdin() {
    python3 -c "$(cat <<'PY'
import struct
import sys


def is_managed(path):
    try:
        with open(path, "rb") as handle:
            data = handle.read(65536)
    except OSError:
        return False
    size = len(data)
    try:
        if size < 0x40 or data[0:2] != b"MZ":
            return False
        pe = struct.unpack_from("<I", data, 0x3C)[0]
        if pe + 24 > size or data[pe:pe + 4] != b"PE\0\0":
            return False
        opt_size = struct.unpack_from("<H", data, pe + 20)[0]
        opt = pe + 24
        if opt_size < 2 or opt + 2 > size:
            return False
        magic = struct.unpack_from("<H", data, opt)[0]
        if magic == 0x10B:
            dd_off = opt + 96
        elif magic == 0x20B:
            dd_off = opt + 112
        else:
            return False
        if opt + opt_size < dd_off + 15 * 8:
            return False
        cli_rva = struct.unpack_from("<I", data, dd_off + 14 * 8)[0]
        cli_size = struct.unpack_from("<I", data, dd_off + 14 * 8 + 4)[0]
        return cli_rva != 0 and cli_size != 0
    except Exception:  # noqa: BLE001
        return False


out = sys.stdout.buffer
raw = sys.stdin.buffer.read().decode("utf-8", "surrogateescape")
for line in raw.splitlines():
    path = line.rstrip("\r")
    if not path:
        continue
    out.write(("%d\x1f%s\n" % (1 if is_managed(path) else 0, path)).encode("utf-8", "surrogateescape"))
PY
)"
}

# Writes "HARM<US><path>" lines for mod DLLs mentioning 0Harmony/HarmonyLib.
python_harmony_refs_stdin() {
    python3 -c "$(cat <<'PY'
import sys

out = sys.stdout.buffer
raw = sys.stdin.buffer.read().decode("utf-8", "surrogateescape")
for line in raw.splitlines():
    path = line.rstrip("\r")
    if not path:
        continue
    try:
        with open(path, "rb") as handle:
            data = handle.read()
    except OSError:
        continue
    if b"0Harmony" in data or b"HarmonyLib" in data:
        out.write(("HARM\x1f%s\n" % path).encode("utf-8", "surrogateescape"))
PY
)"
}

# --- Resolve version -------------------------------------------------------
# --- SMAPI internal files staging -----------------------------------------
SMAPI_INTERNAL_TSV_LINES=()
SMAPI_INTERNAL_STATUS="missing"
SMAPI_INTERNAL_I18N_SOURCE=""
SMAPI_INTERNAL_CONFIG_SOURCE=""

# Stage SMAPI's internal files (config.json, metadata.json, blacklist.json, i18n/*.json)
# into <bake>/smapi-internal for copying to sdmc:/switch/StardewMAPI-nx/smapi-internal on the SD card.
stage_smapi_internal() {
    local dst="$OUTPUT_DIR/smapi-internal"
    local config_src="" metadata_src="" blacklist_src="" i18n_src=""
    if [[ -n "$SMAPI_INTERNAL_DIR_ARG" ]]; then
        [[ -f "$SMAPI_INTERNAL_DIR_ARG/config.json" ]] && config_src="$SMAPI_INTERNAL_DIR_ARG/config.json"
        [[ -f "$SMAPI_INTERNAL_DIR_ARG/metadata.json" ]] && metadata_src="$SMAPI_INTERNAL_DIR_ARG/metadata.json"
        [[ -f "$SMAPI_INTERNAL_DIR_ARG/blacklist.json" ]] && blacklist_src="$SMAPI_INTERNAL_DIR_ARG/blacklist.json"
        [[ -d "$SMAPI_INTERNAL_DIR_ARG/i18n" ]] && i18n_src="$SMAPI_INTERNAL_DIR_ARG/i18n"
    else
        [[ -f "$SMAPI_DIR/SMAPI.config.json" ]] && config_src="$SMAPI_DIR/SMAPI.config.json"
        [[ -f "$SMAPI_DIR/SMAPI.metadata.json" ]] && metadata_src="$SMAPI_DIR/SMAPI.metadata.json"
        [[ -f "$SMAPI_DIR/SMAPI.blacklist.json" ]] && blacklist_src="$SMAPI_DIR/SMAPI.blacklist.json"
        if [[ -d "$SMAPI_DIR/i18n" ]]; then
            i18n_src="$SMAPI_DIR/i18n"
        elif [[ -d "$STARDEWMAPI_NX_REPO_ROOT/external/Switch-Smapi/upstream/SMAPI/src/SMAPI/i18n" ]]; then
            i18n_src="$STARDEWMAPI_NX_REPO_ROOT/external/Switch-Smapi/upstream/SMAPI/src/SMAPI/i18n"
        fi
    fi

    rm -rf "$dst"
    mkdir -p "$dst"

    local copied=0
    local -a rels=(config.json metadata.json blacklist.json)
    local -a srcs=("$config_src" "$metadata_src" "$blacklist_src")
    local i rel src out bytes sha
    for i in 0 1 2; do
        rel="${rels[$i]}"
        src="${srcs[$i]}"
        if [[ -z "$src" || ! -f "$src" ]]; then
            continue
        fi
        out="$dst/$rel"
        cp -f "$src" "$out"
        if [[ "$rel" == "config.json" ]]; then
            # Switch file lookups must be case-insensitive like Windows/SD FAT. The SMAPI template ships
            # "UseCaseInsensitivePaths": null, which resolves false on the Switch platform in the prebuilt
            # no-JIT SMAPI (the SConfig.CreateNoJitDefaults()/DefaultValues change in Switch-Smapi also
            # defaults it true, but forcing the staged config covers existing SMAPI builds and user configs).
            python3 - "$out" <<'PY'
import re
import sys

path = sys.argv[1]
with open(path, "r", encoding="utf-8-sig", errors="surrogateescape") as handle:
    text = handle.read()
pattern = re.compile(r'("UseCaseInsensitivePaths"\s*:\s*)(?:true|false|null)')
if pattern.search(text):
    text = pattern.sub(lambda match: match.group(1) + "true", text, count=1)
else:
    brace = text.find("{")
    if brace >= 0:
        text = text[:brace + 1] + '\n    "UseCaseInsensitivePaths": true,' + text[brace + 1:]
with open(path, "w", encoding="utf-8", newline="\n") as handle:
    handle.write(text)
PY
        fi
        bytes="$(file_size "$out")"
        sha="$(sha256 "$out")"
        SMAPI_INTERNAL_TSV_LINES+=("$rel"$'\x1f'"$bytes"$'\x1f'"$sha"$'\x1f'"$src")
        copied=$(( copied + 1 ))
    done

    if [[ -n "$i18n_src" && -d "$i18n_src" ]]; then
        mkdir -p "$dst/i18n"
        while IFS= read -r src; do
            [[ -n "$src" ]] || continue
            rel="i18n/$(basename "$src")"
            out="$dst/$rel"
            cp -f "$src" "$out"
            bytes="$(file_size "$out")"
            sha="$(sha256 "$out")"
            SMAPI_INTERNAL_TSV_LINES+=("$rel"$'\x1f'"$bytes"$'\x1f'"$sha"$'\x1f'"$src")
            copied=$(( copied + 1 ))
        done < <(find "$i18n_src" -maxdepth 1 -type f -name '*.json' -print | LC_ALL=C sort)
    fi

    SMAPI_INTERNAL_STATUS="missing"
    if (( copied > 0 )); then
        SMAPI_INTERNAL_STATUS="partial"
    fi
    if [[ -n "$config_src" && -n "$i18n_src" ]]; then
        SMAPI_INTERNAL_STATUS="staged"
    fi
    SMAPI_INTERNAL_I18N_SOURCE="$i18n_src"
    SMAPI_INTERNAL_CONFIG_SOURCE="$config_src"

    if [[ -z "$config_src" ]]; then
        warn "SMAPI internal config.json source (SMAPI.config.json) not found; SMAPI will use SConfig.CreateNoJitDefaults() when sdmc:/switch/StardewMAPI-nx/smapi-internal/config.json is absent."
    fi
    if [[ -z "$i18n_src" ]]; then
        warn "SMAPI core i18n translation source not found; SMAPI will warn at startup until smapi-internal/i18n is staged on the SD card."
    fi
    log "SMAPI internal staging: $dst ($copied file(s), status=$SMAPI_INTERNAL_STATUS -> copy to sdmc:/switch/StardewMAPI-nx/smapi-internal)"
    if [[ -n "$i18n_src" ]]; then
        log "  SMAPI i18n source: $i18n_src"
    fi
}

if [[ -n "$VERSION_ARG" ]]; then
    VERSION_VALUE="$VERSION_ARG"
else
    VERSION_VALUE=""
    if [[ -f "$PREPARE_DIR/prepare.json" ]]; then
        VERSION_VALUE="$(sed -n 's/^  "version": "\(.*\)",$/\1/p' "$PREPARE_DIR/prepare.json" | head -n 1)"
    fi
    if [[ -z "$VERSION_VALUE" ]]; then
        VERSION_VALUE="${STARDEWMAPI_NX_VERSION:-}"
    fi
    if [[ -z "$VERSION_VALUE" ]]; then
        VERSION_VALUE="1.00"
    fi
fi

# --- Step a: discover mods -------------------------------------------------
_discovery_out="$(run_mod_discovery "")"
declare -a MOD_DIRS=() MOD_MANIFESTS=() MOD_UNIQUE_IDS=() MOD_NAMES=() MOD_VERSIONS=() MOD_ENTRY_DLLS=() MOD_ENTRY_PATHS=() MOD_IS_CP=() MOD_CP_FOR=() MOD_ERRORS=()
declare -a MOD_DLL_PATHS=() MOD_DLL_KINDS=() MOD_DLL_DIRS=() MOD_DLL_IDS=()
declare -a MOD_SKIPPED_FRAMEWORK_DLLS=()
declare -A MOD_KIND_BY_PATH=() MOD_MODDIR_BY_PATH=()
MOD_COUNT=0
ASSEMBLY_MOD_COUNT=0
CONTENT_PACK_COUNT=0
while IFS=$'\x1f' read -r _tag _f1 _f2 _f3 _f4 _f5 _f6 _f7 _f8 _f9 _f10 _f11; do
    case "$_tag" in
        MOD)
            MOD_DIRS+=("$_f1"); MOD_MANIFESTS+=("$_f2"); MOD_UNIQUE_IDS+=("$_f3"); MOD_NAMES+=("$_f4")
            MOD_VERSIONS+=("$_f5"); MOD_ENTRY_DLLS+=("$_f6"); MOD_ENTRY_PATHS+=("$_f7"); MOD_IS_CP+=("$_f8")
            MOD_CP_FOR+=("$_f9"); MOD_ERRORS+=("$_f10")
            MOD_COUNT=$(( MOD_COUNT + 1 ))
            if [[ "$_f8" == "1" ]]; then
                CONTENT_PACK_COUNT=$(( CONTENT_PACK_COUNT + 1 ))
            else
                ASSEMBLY_MOD_COUNT=$(( ASSEMBLY_MOD_COUNT + 1 ))
            fi
            ;;
        DLL)
            MOD_DLL_KINDS+=("$_f1"); MOD_DLL_PATHS+=("$_f2"); MOD_DLL_DIRS+=("$_f3"); MOD_DLL_IDS+=("$_f4")
            MOD_KIND_BY_PATH["$_f2"]="$_f1"
            MOD_MODDIR_BY_PATH["$_f2"]="$_f3"
            ;;
        SKIP)
            if [[ "$_f4" == "-" ]]; then
                MOD_SKIPPED_FRAMEWORK_DLLS+=("$_f1 ($_f2)")
            else
                MOD_SKIPPED_FRAMEWORK_DLLS+=("$_f1 ($_f2; mod $_f4)")
            fi
            ;;
    esac
done <<< "$_discovery_out"
for _err in "${MOD_ERRORS[@]}"; do
    if [[ "$_err" != "-" && -n "$_err" ]]; then
        warn "mod manifest: $_err"
    fi
done
for _skip in "${MOD_SKIPPED_FRAMEWORK_DLLS[@]}"; do
    log "Bundled framework DLL skipped (not a mod assembly): $_skip"
done
MOD_DLL_COUNT=${#MOD_DLL_PATHS[@]}

# --- Patch plan source (provided vs generated) ------------------------------
PATCH_PLAN_CONTENT=""
PLAN_SOURCE="empty"
PLAN_FULL_REL=""
PLAN_PROVIDED_PATH=""
if [[ -n "$PATCH_PLAN" ]]; then
    PATCH_PLAN="$(abspath "$PATCH_PLAN")"
    if [[ ! -f "$PATCH_PLAN" ]]; then
        missing_prereq "--patch-plan file not found: $PATCH_PLAN"
    fi
    PATCH_PLAN_CONTENT="$(cat "$PATCH_PLAN")"
    if ! _stats="$(printf '%s' "$PATCH_PLAN_CONTENT" | plan_stats_from_stdin)"; then
        die "invalid --patch-plan JSON: $PATCH_PLAN"
    fi
    load_plan_stats "$_stats"
    PLAN_SOURCE="provided"
    PLAN_PROVIDED_PATH="$PATCH_PLAN"
fi

# --- Reuse the patch stage's applied plan (no double application) -----------
# stage_patch.sh applies the same mod patches to <patch>/game/managed and writes
# patch-plan.json / patch-plan-full.json (apply-derived, incl. offline
# transpiler entries marked applied) and patch.json. Re-running Patcher apply
# over that already-patched game would inject every patch a second time and
# re-run transpilers on already-transpiled IL. When bake consumes that game
# directory and the transpiler mode matches, keep the patch stage plan and the
# already-patched game as-is.
PATCH_STAGE_REUSED=0
PATCH_STAGE_REPORT_PATH=""
if [[ -z "$PATCH_PLAN" && "$GAME_DIR" == "$PATCH_DIR/game/managed" \
      && -f "$PATCH_DIR/patch.json" && -f "$PATCH_DIR/patch-plan.json" \
      && -f "$PATCH_DIR/patch-plan-full.json" && -f "$PATCH_DIR/patch-application-report.json" ]]; then
    _patch_stage_transpilers_mode="$(python3 - "$PATCH_DIR/patch.json" <<'PY'
import json
import sys
try:
    with open(sys.argv[1], "r", encoding="utf-8-sig") as handle:
        data = json.load(handle)
    print(str((data.get("transpilers") or {}).get("mode") or "unknown"))
except Exception:  # noqa: BLE001
    print("unknown")
PY
)" || _patch_stage_transpilers_mode="unknown"
    _patch_stage_reuse_ok=0
    if [[ "$_patch_stage_transpilers_mode" == "enabled" && "$TRANSPILERS_ENABLED" == "1" ]]; then
        _patch_stage_reuse_ok=1
    elif [[ "$_patch_stage_transpilers_mode" == "disabled" && "$TRANSPILERS_ENABLED" == "0" ]]; then
        _patch_stage_reuse_ok=1
    fi
    if (( _patch_stage_reuse_ok )); then
        if ! _stats="$(plan_stats_from_stdin < "$PATCH_DIR/patch-plan-full.json")"; then
            die "invalid patch-stage patch-plan-full.json: $PATCH_DIR/patch-plan-full.json"
        fi
        load_plan_stats "$_stats"
        PATCH_STAGE_REUSED=1
        PATCH_STAGE_REPORT_PATH="$PATCH_DIR/patch-application-report.json"
        PATCH_PLAN="$PATCH_DIR/patch-plan.json"
        PATCH_PLAN_CONTENT="$(cat "$PATCH_PLAN")"
        PLAN_SOURCE="patch-stage"
        PLAN_PROVIDED_PATH="$PATCH_PLAN"
        PLAN_FULL_REL=""
        PLAN_DERIVED_FROM_APPLY=1
        log "Reusing patch-stage apply results from $PATCH_DIR (game dir already contains those patches): entries=$PLAN_ENTRIES applied=$PLAN_APPLIED skipped=$PLAN_SKIPPED unsupported=$PLAN_UNSUPPORTED supported=$PLAN_SUPPORTED transpilers=$PLAN_TRANSPILERS transpilersApplied=$PLAN_TRANSPILERS_APPLIED dynamic=$PLAN_DYNAMIC"
    elif [[ -n "$_patch_stage_transpilers_mode" && "$_patch_stage_transpilers_mode" != "unknown" ]]; then
        warn "Patch stage transpiler mode ($_patch_stage_transpilers_mode) differs from this bake's (enabled=$TRANSPILERS_ENABLED); re-planning and re-applying Patcher patches on the patch-stage game directory (which already contains the patch-stage mod patches)."
    fi
fi

# Patcher CLI is needed for plan when there is no --patch-plan and mod DLLs
# exist, and for apply when the resolved/provided plan has supported patches.
PLAN_WILL_RUN=0
if [[ "$PLAN_SOURCE" == "empty" && "$MOD_DLL_COUNT" -gt 0 ]]; then
    PLAN_WILL_RUN=1
    resolve_patcher_or_exit "plan"
fi
if [[ "$PLAN_SOURCE" == "provided" && ( "$PLAN_SUPPORTED" -gt 0 || ( TRANSPILERS_ENABLED == 1 && PLAN_TRANSPILERS -gt 0 ) ) ]]; then
    resolve_patcher_or_exit "apply"
fi

# --- Harmony facade: build (non-dry-run) and resolve -----------------------
HARMONY_PROJECT="$STARDEWMAPI_NX_REPO_ROOT/external/Switch-Smapi/upstream/SMAPI/src/0Harmony/0Harmony.csproj"
HARMONY_BUILT=0
if (( BUILD_HARMONY )); then
    if [[ ! -f "$HARMONY_PROJECT" ]]; then
        missing_prereq "0Harmony facade project not found: $HARMONY_PROJECT (initialize the external/Switch-Smapi submodule?)"
    fi
fi
HARMONY_DLL=""
HARMONY_SOURCE="missing"
if (( BUILD_HARMONY == 0 )); then
    resolve_harmony_dll
else
    # After the build, resolution checks the explicit override first, then the fresh build output.
    :
fi

mods_need_harmony=0
if (( ${#MOD_DLL_PATHS[@]} > 0 )); then
    _harmony_refs="$(printf '%s\n' "${MOD_DLL_PATHS[@]}" | python_harmony_refs_stdin)"
    if [[ -n "$_harmony_refs" ]]; then
        mods_need_harmony=1
    fi
fi

if (( BUILD_HARMONY == 0 )) && [[ -z "$HARMONY_DLL" ]]; then
    if (( mods_need_harmony == 1 )); then
        error "a mod assembly references 0Harmony/HarmonyLib but no AOT-safe 0Harmony facade DLL was found"
        log "Build it with: dotnet build external/Switch-Smapi/upstream/SMAPI/src/0Harmony/0Harmony.csproj -c Release"
        log "Then re-run, or pass --build-harmony / --harmony-dll PATH."
        missing_prereq "0Harmony facade DLL missing for Harmony-using mods"
    fi
    warn "0Harmony facade DLL not found; continuing without it (mods that reference 0Harmony will not link/AOT)."
    warn "Build it with: dotnet build external/Switch-Smapi/upstream/SMAPI/src/0Harmony/0Harmony.csproj -c Release (or pass --build-harmony)"
fi

# --- Logs before any writes ------------------------------------------------
log "Work directory: $WORKDIR"
log "Prepare stage: $PREPARE_DIR"
log "Patch stage: $PATCH_DIR"
log "Bake stage: $OUTPUT_DIR"
log "Mods dir: $MODS_DIR (mods=$MOD_COUNT assembly=$ASSEMBLY_MOD_COUNT contentPacks=$CONTENT_PACK_COUNT dlls=$MOD_DLL_COUNT)"
log "Game dir: $GAME_DIR (mode: $GAME_DIR_MODE)"
if [[ -n "$MONOGAME_DLL" ]]; then
    log "MonoGame reference override: $MONOGAME_DLL"
elif [[ -f "$GAME_DIR/MonoGame.Framework.dll" ]]; then
    log "MonoGame reference: $GAME_DIR/MonoGame.Framework.dll (from game dir)"
else
    warn "MonoGame.Framework.dll not found in $GAME_DIR and no --monogame-dll given; baking proxy references may fail."
fi
log "SMAPI dir: $SMAPI_DIR"
log "SMAPI DLL: $SMAPI_DLL"
if [[ -n "$SMAPI_PATCHED_SOURCE" ]]; then
    log "SMAPI patched DLL (staged into aot-inputs): $SMAPI_PATCHED_SOURCE"
fi
log "Baking CLI: $RESOLVED_BAKING_CLI"
if (( PATCH_NEWTONSOFT )); then
    log "Newtonsoft patch: enabled (pass disable-newtonsoft-dynamic-delegates; GamePatcher CLI: ${RESOLVED_GAMEPATCHER:-not found})"
else
    log "Newtonsoft patch: disabled (--no-patch-newtonsoft)"
fi
if (( BUILD_HARMONY )); then
    log "Harmony facade: will build $HARMONY_PROJECT"
elif [[ -n "$HARMONY_DLL" ]]; then
    log "Harmony facade: $HARMONY_DLL ($HARMONY_SOURCE)"
else
    log "Harmony facade: not found"
fi
if (( TRANSPILERS_ENABLED )); then
    log "Offline transpilers: enabled (host: $TRANSPILER_HOST, probe dir: $SMAPI_DIR)"
else
    log "Offline transpilers: disabled${TRANSPILER_DISABLED_REASON:+ ($TRANSPILER_DISABLED_REASON)}"
fi
log "Patch plan source: $PLAN_SOURCE (entries=$PLAN_ENTRIES applied=$PLAN_APPLIED skipped=$PLAN_SKIPPED unsupported=$PLAN_UNSUPPORTED supportedNonDynamic=$PLAN_SUPPORTED transpilers=$PLAN_TRANSPILERS transpilersApplied=$PLAN_TRANSPILERS_APPLIED dynamic=$PLAN_DYNAMIC)"
log "Version: $VERSION_VALUE"

# --- Dry run ---------------------------------------------------------------
if (( DRY_RUN )); then
    if (( BUILD_HARMONY )); then
        log "dry-run: would build the 0Harmony facade:"
        print_cmd "$DOTNET_BIN" build "$HARMONY_PROJECT" -c Release -v:minimal -nologo
    fi
    if [[ "$PLAN_SOURCE" == "patch-stage" ]]; then
        log "dry-run: would reuse the patch-stage plan + apply report ($PATCH_DIR/patch-plan-full.json, $PATCH_STAGE_REPORT_PATH) and the already-patched game dir; Patcher apply would not be re-run"
    elif [[ "$PLAN_SOURCE" == "provided" ]]; then
        log "dry-run: would copy --patch-plan $PLAN_PROVIDED_PATH to $OUTPUT_DIR/patch-plan.json"
    elif (( PLAN_WILL_RUN )); then
        _plan_cmd=("$DOTNET_BIN" "$RESOLVED_PATCHER" plan "${MOD_DLL_PATHS[@]}" --mods-dir "$MODS_DIR" --json "$OUTPUT_DIR/patch-plan.json" --full-json "$OUTPUT_DIR/patch-plan-full.json")
        log "dry-run: would run Patcher plan:"
        print_cmd "${_plan_cmd[@]}"
    else
        log "dry-run: no mod DLLs; would write an empty patch plan to $OUTPUT_DIR/patch-plan.json"
    fi
    if [[ "$PLAN_SOURCE" == "provided" && ( "$PLAN_SUPPORTED" -gt 0 || ( TRANSPILERS_ENABLED == 1 && PLAN_TRANSPILERS -gt 0 ) ) ]]; then
        _apply_cmd=("$DOTNET_BIN" "$RESOLVED_PATCHER" apply --mod "${MOD_DLL_PATHS[@]}" --target-dir "$GAME_DIR" --output-dir "$OUTPUT_DIR/patched-game" --report "$OUTPUT_DIR/patch-application-report.json" --mods-dir "$MODS_DIR" "${TRANSPILER_APPLY_ARGS[@]}")
        log "dry-run: plan has $PLAN_SUPPORTED supported non-dynamic patch(es) and $PLAN_TRANSPILERS transpiler entr(ies); would copy $GAME_DIR to $OUTPUT_DIR/patched-game then run:"
        print_cmd "${_apply_cmd[@]}"
        log "dry-run: the provided patch plan would be kept as-is (apply outcomes are recorded in patch-application-report.json)"
    elif (( PLAN_WILL_RUN )); then
        log "dry-run: after the generated plan, if it has >=1 supported non-dynamic patch(es) or (transpilers enabled) >=1 transpiler entry, would copy $GAME_DIR to $OUTPUT_DIR/patched-game and run:"
        print_cmd "$DOTNET_BIN" "$RESOLVED_PATCHER" apply --mod "${MOD_DLL_PATHS[@]}" --target-dir "$GAME_DIR" --output-dir "$OUTPUT_DIR/patched-game" --report "$OUTPUT_DIR/patch-application-report.json" --mods-dir "$MODS_DIR" --plan-out "$OUTPUT_DIR/patch-plan.json" --full-plan-out "$OUTPUT_DIR/patch-plan-full.json" "${TRANSPILER_APPLY_ARGS[@]}"
        log "dry-run: the apply-derived plan (applied statuses, manifest UniqueID owners, Outer+Inner type names) would replace the scan-only patch-plan.json before baking"
        log "dry-run: otherwise would copy $GAME_DIR to $OUTPUT_DIR/patched-game (passthrough, no Patcher apply; scan-only plan stays skipped)"
    else
        log "dry-run: would copy $GAME_DIR to $OUTPUT_DIR/patched-game (passthrough, no applicable patches)"
    fi
    _bake_cmd=("$DOTNET_BIN" "$RESOLVED_BAKING_CLI" generate --mods "$MODS_DIR" --output "$OUTPUT_DIR/catalog" --smapi-dll "$SMAPI_DLL" --game-dir "$GAME_DIR" --patch-plan "$OUTPUT_DIR/patch-plan.json" --json "$OUTPUT_DIR/baking-result.json" --publicize-entry-types)
    if [[ -n "$MONOGAME_DLL" ]]; then
        _bake_cmd+=(--monogame-dll "$MONOGAME_DLL")
    fi
    if (( NO_COMPILE == 0 )); then
        _bake_cmd+=(--compile)
    fi
    log "dry-run: would run baking generate:"
    print_cmd "${_bake_cmd[@]}"
    _aot_mode="full"
    if (( MINIMAL_AOT_INPUTS )); then
        _aot_mode="minimal, optional SMAPI dependencies excluded"
    fi
    log "dry-run: would collect AOT extra inputs in $OUTPUT_DIR/aot-inputs (mode: $_aot_mode; BakedMods.dll[ + SMAPI + dependencies, 0Harmony facade], ${#MOD_DLL_PATHS[@]} mod DLL(s))"
    if (( PATCH_NEWTONSOFT )); then
        if [[ -n "$RESOLVED_GAMEPATCHER" ]]; then
            log "dry-run: would patch aot-inputs/Newtonsoft.Json.dll with GamePatcher:"
            print_cmd "$DOTNET_BIN" "$RESOLVED_GAMEPATCHER" apply --game-dir "$OUTPUT_DIR/aot-inputs/Newtonsoft.Json.dll" --output-dir "$OUTPUT_DIR/.stage_bake-newtonsoft-out" --pass disable-newtonsoft-dynamic-delegates --json "$OUTPUT_DIR/newtonsoft-patch.json"
        else
            log "dry-run: GamePatcher CLI not found; aot-inputs/Newtonsoft.Json.dll would stay unpatched"
        fi
    else
        log "dry-run: Newtonsoft patch disabled (--no-patch-newtonsoft); aot-inputs/Newtonsoft.Json.dll would stay as staged"
    fi
    if [[ -n "$MOD_CONTENT_IMAGES_DLL" && -n "$RESOLVED_GAMEPATCHER" ]]; then
        log "dry-run: would copy StardewMAPI.Nx.ModContent.dll -> aot-inputs and patch aot-inputs/StardewModdingAPI.dll with GamePatcher ($MODCONTENT_PATCH_PASS $SMAPI_TILESHEET_PATCH_PASS --mod-content-images ... --reference-dir <aotGameDir> [--reference-dir <monogame-dir>])"
    else
        log "dry-run: managed mod-content PNG helper or GamePatcher CLI missing; aot-inputs/StardewModdingAPI.dll would stay unpatched"
    fi
    if [[ -n "$JIT_SHIM_DLL" && -n "$RESOLVED_GAMEPATCHER" ]]; then
        log "dry-run: would copy StardewMAPI.Nx.JitShim.dll -> aot-inputs and rewrite mod DynamicMethod/Expression.Compile factories with GamePatcher (aot-jit-shim)"
    else
        log "dry-run: JIT shim helper or GamePatcher CLI missing; mod DynamicMethod/Expression.Compile factories would stay unpatched"
    fi
    log "dry-run: baking emits BakedModBootstrap.g.cs + Switch host sources; BakedMods.dll is an Exe entry assembly (default_assembly = /BakedMods.dll)"
    log "dry-run: would stage SMAPI internal files into $OUTPUT_DIR/smapi-internal (config.json, metadata.json, blacklist.json, i18n/*.json -> sdmc:/switch/StardewMAPI-nx/smapi-internal)"
    log "dry-run: stage_link should set DEFAULT_ASSEMBLY=/BakedMods.dll (bake.json.bootstrap.defaultAssembly)"
    log "dry-run: would write $OUTPUT_DIR/bake.json; nothing was written"
    exit 0
fi

# --- Prepare output directory ----------------------------------------------
if (( CLEAN )); then
    rm -rf "$OUTPUT_DIR"
fi
rm -rf \
    "$OUTPUT_DIR/catalog" \
    "$OUTPUT_DIR/aot-inputs" \
    "$OUTPUT_DIR/patched-game" \
    "$OUTPUT_DIR/smapi-internal" \
    "$OUTPUT_DIR/.stage_bake-tmp"
rm -f \
    "$OUTPUT_DIR/patch-plan.json" \
    "$OUTPUT_DIR/patch-plan-full.json" \
    "$OUTPUT_DIR/patcher-plan.log" \
    "$OUTPUT_DIR/patch-application-report.json" \
    "$OUTPUT_DIR/patcher-apply.log" \
    "$OUTPUT_DIR/baking-result.json" \
    "$OUTPUT_DIR/baking.log" \
    "$OUTPUT_DIR/harmony-build.log" \
    "$OUTPUT_DIR/newtonsoft-patch.json" \
    "$OUTPUT_DIR/newtonsoft-patch.log" \
    "$OUTPUT_DIR/mods.json" \
    "$OUTPUT_DIR/.stage_bake-smapi-internal.tsv" \
    "$OUTPUT_DIR/bake.json"
rm -rf "$OUTPUT_DIR/.stage_bake-newtonsoft-out"
mkdir -p "$OUTPUT_DIR"

if ! run_mod_discovery "$OUTPUT_DIR/mods.json" >/dev/null; then
    die "mod discovery failed while writing $OUTPUT_DIR/mods.json"
fi

# Stage SMAPI's internal files for the SD card (sdmc:/switch/StardewMAPI-nx/smapi-internal).
stage_smapi_internal

# --- Harmony facade build (when requested) --------------------------------
if (( BUILD_HARMONY )); then
    log "Building 0Harmony facade: $HARMONY_PROJECT"
    set +e
    DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "$DOTNET_BIN" build "$HARMONY_PROJECT" -c Release -v:minimal -nologo 2>&1 | tee "$OUTPUT_DIR/harmony-build.log"
    _harmony_build_status="${PIPESTATUS[0]}"
    set -e
    if (( _harmony_build_status != 0 )); then
        error "0Harmony facade build failed with exit code $_harmony_build_status (log: $OUTPUT_DIR/harmony-build.log)"
        exit "$_harmony_build_status"
    fi
    HARMONY_BUILT=1
    resolve_harmony_dll
    if [[ -z "$HARMONY_DLL" ]]; then
        missing_prereq "0Harmony facade build succeeded but 0Harmony.dll was not found under external/Switch-Smapi/upstream/SMAPI/src/0Harmony/bin/Release"
    fi
fi
if [[ -n "$HARMONY_DLL" ]] && ! harmony_looks_like_facade "$HARMONY_DLL"; then
    warn "0Harmony DLL at $HARMONY_DLL does not expose HarmonyLib.HarmonyRuntimeBridge; it may not be the AOT-safe no-JIT facade."
fi

# --- Step b: patch plan ----------------------------------------------------
PATCHER_PLAN_LOG=""
if [[ "$PLAN_SOURCE" == "provided" || "$PLAN_SOURCE" == "patch-stage" ]]; then
    printf '%s\n' "$PATCH_PLAN_CONTENT" > "$OUTPUT_DIR/patch-plan.json"
    if [[ "$PLAN_SOURCE" == "patch-stage" ]]; then
        cp "$PATCH_DIR/patch-plan-full.json" "$OUTPUT_DIR/patch-plan-full.json"
        PLAN_FULL_REL="patch-plan-full.json"
        cp "$PATCH_STAGE_REPORT_PATH" "$OUTPUT_DIR/patch-application-report.json"
        log "Reusing patch-stage patch plan + apply report: $PATCH_DIR/patch-plan-full.json -> $OUTPUT_DIR/patch-plan-full.json (Patcher apply not re-run)"
    else
        log "Using provided patch plan: $PLAN_PROVIDED_PATH -> $OUTPUT_DIR/patch-plan.json"
    fi
elif (( PLAN_WILL_RUN )); then
    PATCHER_PLAN_LOG="patcher-plan.log"
    plan_cmd=(
        "$DOTNET_BIN" "$RESOLVED_PATCHER" plan
        "${MOD_DLL_PATHS[@]}"
        --mods-dir "$MODS_DIR"
        --json "$OUTPUT_DIR/patch-plan.json"
        --full-json "$OUTPUT_DIR/patch-plan-full.json"
    )
    log "Running Patcher plan on ${#MOD_DLL_PATHS[@]} mod DLL(s)..."
    set +e
    DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "${plan_cmd[@]}" 2>&1 | tee "$OUTPUT_DIR/$PATCHER_PLAN_LOG"
    _plan_status="${PIPESTATUS[0]}"
    set -e
    if (( _plan_status != 0 )); then
        error "Patcher plan failed with exit code $_plan_status (log: $OUTPUT_DIR/$PATCHER_PLAN_LOG)"
        exit "$_plan_status"
    fi
    if [[ ! -f "$OUTPUT_DIR/patch-plan.json" ]]; then
        error "Patcher plan succeeded but did not write $OUTPUT_DIR/patch-plan.json"
        exit 1
    fi
    validate_json_file "$OUTPUT_DIR/patch-plan.json" "patch-plan.json"
    if [[ -f "$OUTPUT_DIR/patch-plan-full.json" ]]; then
        validate_json_file "$OUTPUT_DIR/patch-plan-full.json" "patch-plan-full.json"
        PLAN_FULL_REL="patch-plan-full.json"
        if ! _stats="$(plan_stats_from_stdin < "$OUTPUT_DIR/patch-plan-full.json")"; then
            die "invalid patch-plan-full.json written by Patcher plan"
        fi
    else
        warn "Patcher plan did not write patch-plan-full.json; deriving counts from patch-plan.json"
        PLAN_FULL_REL=""
        if ! _stats="$(plan_stats_from_stdin < "$OUTPUT_DIR/patch-plan.json")"; then
            die "invalid patch-plan.json written by Patcher plan"
        fi
    fi
    load_plan_stats "$_stats"
    PLAN_SOURCE="generated"
    log "Patch plan: entries=$PLAN_ENTRIES applied=$PLAN_APPLIED skipped=$PLAN_SKIPPED unsupported=$PLAN_UNSUPPORTED supportedNonDynamic=$PLAN_SUPPORTED transpilers=$PLAN_TRANSPILERS transpilersApplied=$PLAN_TRANSPILERS_APPLIED dynamic=$PLAN_DYNAMIC"
else
    printf '[]\n' > "$OUTPUT_DIR/patch-plan.json"
    printf '{\n  "entries": [],\n  "dynamicCalls": []\n}\n' > "$OUTPUT_DIR/patch-plan-full.json"
    PLAN_FULL_REL="patch-plan-full.json"
    PLAN_ENTRIES=0
    PLAN_APPLIED=0
    PLAN_SKIPPED=0
    PLAN_UNSUPPORTED=0
    PLAN_SUPPORTED=0
    PLAN_TRANSPILERS=0
    PLAN_DYNAMIC=0
    PLAN_SOURCE="empty"
    log "No mod DLLs discovered; writing an empty patch plan"
fi
validate_json_file "$OUTPUT_DIR/patch-plan.json" "patch-plan.json"

# --- Step c: patch application (or passthrough copy) -----------------------
PATCHED_GAME_DIR="$OUTPUT_DIR/patched-game"
PATCHED_GAME_DIFFERS=0
AOT_GAME_DIR="$GAME_DIR"
APPLY_MODE="passthrough"
APPLY_REASON=""
APPLIER_RAN=0
APPLY_WRITTEN_NAMES=()

mkdir -p "$PATCHED_GAME_DIR"
cp -a "$GAME_DIR/." "$PATCHED_GAME_DIR/"

if (( PATCH_STAGE_REUSED == 1 )); then
    APPLY_MODE="reused-patch-stage"
    APPLY_REASON="patch stage already applied these patches to $GAME_DIR (entries=$PLAN_ENTRIES applied=$PLAN_APPLIED transpilersApplied=$PLAN_TRANSPILERS_APPLIED; offline transpilers: $TRANSPILERS_MODE); Patcher apply not re-run"
    APPLY_APPLIED="$PLAN_APPLIED"
    APPLY_SKIPPED="$PLAN_SKIPPED"
    APPLY_UNSUPPORTED="$PLAN_UNSUPPORTED"
    APPLY_DYNAMIC="$PLAN_DYNAMIC"
    log "Patch application reused from patch stage: $APPLY_REASON"
elif (( PLAN_SUPPORTED > 0 || ( TRANSPILERS_ENABLED == 1 && PLAN_TRANSPILERS > 0 ) )); then
    resolve_patcher_or_exit "apply"
    APPLIER_RAN=1
    _plan_supported_before_apply="$PLAN_SUPPORTED"
    # ponytail: standalone bake apply targets only the game managed set; SMAPI-target patches are
    # applied in stage_patch.sh (which stages the smapi-target dir and writes smapi-patched/).
    # Reuse the normal prepare -> patch -> bake flow, or add the same smapi-target staging here if
    # stage_bake is ever run without a prior stage_patch.
    apply_cmd=(
        "$DOTNET_BIN" "$RESOLVED_PATCHER" apply
        --mod "${MOD_DLL_PATHS[@]}"
        --target-dir "$GAME_DIR"
        --output-dir "$PATCHED_GAME_DIR"
        --report "$OUTPUT_DIR/patch-application-report.json"
        --mods-dir "$MODS_DIR"
    )
    if [[ "$PLAN_SOURCE" == "generated" ]]; then
        apply_cmd+=(--plan-out "$OUTPUT_DIR/patch-plan.json" --full-plan-out "$OUTPUT_DIR/patch-plan-full.json")
    fi
    if (( ${#TRANSPILER_APPLY_ARGS[@]} > 0 )); then
        apply_cmd+=("${TRANSPILER_APPLY_ARGS[@]}")
    fi
    log "Patch plan has $PLAN_SUPPORTED supported non-dynamic patch(es) and $PLAN_TRANSPILERS transpiler entr(ies) (offline transpilers: $TRANSPILERS_MODE); running Patcher apply..."
    set +e
    DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "${apply_cmd[@]}" 2>&1 | tee "$OUTPUT_DIR/patcher-apply.log"
    _apply_status="${PIPESTATUS[0]}"
    set -e
    if (( _apply_status != 0 )); then
        error "Patcher apply failed with exit code $_apply_status (log: $OUTPUT_DIR/patcher-apply.log)"
        exit "$_apply_status"
    fi
    if [[ ! -f "$OUTPUT_DIR/patch-application-report.json" ]]; then
        error "Patcher apply succeeded but did not write $OUTPUT_DIR/patch-application-report.json"
        exit 1
    fi
    validate_json_file "$OUTPUT_DIR/patch-application-report.json" "patch-application-report.json"
    APPLY_MODE="applied"
    APPLY_REASON="plan has $_plan_supported_before_apply supported non-dynamic attribute patch(es); Patcher apply run on a copy of the game managed set"
    APPLY_APPLIED=0
    APPLY_SKIPPED=0
    APPLY_UNSUPPORTED=0
    APPLY_DYNAMIC=0
    if ! _report_stats="$(patch_report_stats "$OUTPUT_DIR/patch-application-report.json")"; then
        die "invalid patch-application-report.json written by Patcher apply: $OUTPUT_DIR/patch-application-report.json"
    fi
    while IFS= read -r _line; do
        case "$_line" in
            APPLY_APPLIED=*) APPLY_APPLIED="${_line#*=}" ;;
            APPLY_SKIPPED=*) APPLY_SKIPPED="${_line#*=}" ;;
            APPLY_UNSUPPORTED=*) APPLY_UNSUPPORTED="${_line#*=}" ;;
            APPLY_DYNAMIC=*) APPLY_DYNAMIC="${_line#*=}" ;;
            APPLY_WRITTEN=*) APPLY_WRITTEN_NAMES+=("${_line#*=}") ;;
            APPLY_ERROR=*) error "Patcher apply report error: ${_line#*=}" ;;
        esac
    done <<< "$_report_stats"
    for _written in "${APPLY_WRITTEN_NAMES[@]}"; do
        _new_file="$PATCHED_GAME_DIR/$_written"
        _old_file="$GAME_DIR/$_written"
        if [[ ! -f "$_new_file" ]]; then
            warn "Patcher report lists a written target that is missing from patched-game: $_written"
            continue
        fi
        if [[ ! -f "$_old_file" ]] || [[ "$(sha256 "$_new_file")" != "$(sha256 "$_old_file")" ]]; then
            PATCHED_GAME_DIFFERS=1
        fi
    done
    log "Patcher apply: applied=$APPLY_APPLIED skipped=$APPLY_SKIPPED unsupported=$APPLY_UNSUPPORTED dynamic=$APPLY_DYNAMIC written=${#APPLY_WRITTEN_NAMES[@]} patchedGameDiffers=$PATCHED_GAME_DIFFERS"
    if [[ "$PLAN_SOURCE" == "generated" ]]; then
        # Patcher apply rewrote patch-plan.json / patch-plan-full.json from its report
        # (--plan-out / --full-plan-out): applied patches, resolved targets, owner IDs from
        # --mods-dir. Reload the counts so bake.json and logs describe the embedded plan.
        if [[ ! -f "$OUTPUT_DIR/patch-plan.json" || ! -f "$OUTPUT_DIR/patch-plan-full.json" ]]; then
            error "Patcher apply ran on a generated plan but did not write the apply-derived patch-plan.json / patch-plan-full.json (log: $OUTPUT_DIR/patcher-apply.log)"
            exit 1
        fi
        validate_json_file "$OUTPUT_DIR/patch-plan.json" "apply-derived patch-plan.json"
        validate_json_file "$OUTPUT_DIR/patch-plan-full.json" "apply-derived patch-plan-full.json"
        PLAN_FULL_REL="patch-plan-full.json"
        if ! _stats="$(plan_stats_from_stdin < "$OUTPUT_DIR/patch-plan-full.json")"; then
            die "invalid apply-derived patch-plan-full.json written by Patcher apply"
        fi
        load_plan_stats "$_stats"
        PLAN_DERIVED_FROM_APPLY=1
        log "Patch plan re-derived from apply report: entries=$PLAN_ENTRIES applied=$PLAN_APPLIED skipped=$PLAN_SKIPPED unsupported=$PLAN_UNSUPPORTED supportedNonDynamic=$PLAN_SUPPORTED transpilers=$PLAN_TRANSPILERS transpilersApplied=$PLAN_TRANSPILERS_APPLIED dynamic=$PLAN_DYNAMIC"
    else
        log "Provided patch plan kept as-is (apply outcomes are recorded in patch-application-report.json)"
    fi
else
    APPLY_REASON="plan has 0 supported non-dynamic patches (entries=$PLAN_ENTRIES applied=$PLAN_APPLIED skipped=$PLAN_SKIPPED unsupported=$PLAN_UNSUPPORTED dynamic=$PLAN_DYNAMIC); passthrough copy"
    log "Patch application passthrough: $APPLY_REASON"
fi
if (( PATCHED_GAME_DIFFERS )); then
    AOT_GAME_DIR="$PATCHED_GAME_DIR"
fi
log "AOT game dir: $AOT_GAME_DIR"

# --- Patched mod copies (patch forwarders / widened visibility) --------------
# Patcher apply writes modified mod assemblies under <output-dir>/mods (stage_patch.sh copies
# them to <patch>/patched-mods; standalone bake owns <bake>/patched-game/mods). AOT inputs must
# use those copies, otherwise patched targets call forwarders that do not exist in the original
# mod DLL. Fail when a report lists written mod copies that were not staged.
declare -A MOD_EFFECTIVE_PATH=()
resolve_patched_mod_path() {
    local original="$1" base
    base="$(basename "$original")"
    if [[ -f "$PATCHED_GAME_DIR/mods/$base" ]]; then
        printf '%s' "$PATCHED_GAME_DIR/mods/$base"
    elif [[ -f "$PATCHED_MODS_DIR/$base" ]]; then
        printf '%s' "$PATCHED_MODS_DIR/$base"
    else
        printf '%s' "$original"
    fi
}
_bake_report="$OUTPUT_DIR/patch-application-report.json"
if [[ -f "$_bake_report" ]]; then
    _written_mods="$(python3 - "$_bake_report" <<'PY'
import json
import sys
try:
    data = json.load(open(sys.argv[1], encoding="utf-8-sig"))
    for item in data.get("modAssembliesWritten") or []:
        if isinstance(item, str) and item:
            print(item)
except Exception:
    pass
PY
)"
    if [[ -n "$_written_mods" ]]; then
        while IFS= read -r _written_mod; do
            [[ -n "$_written_mod" ]] || continue
            _mod_base="$(basename "$_written_mod")"
            if [[ ! -f "$PATCHED_GAME_DIR/mods/$_mod_base" && ! -f "$PATCHED_MODS_DIR/$_mod_base" ]]; then
                error "Patcher wrote patched mod copy '$_written_mod' but it is not staged under $PATCHED_GAME_DIR/mods or $PATCHED_MODS_DIR; patched targets would reference missing forwarders"
                exit 1
            fi
        done <<< "$_written_mods"
    fi
fi
for _orig_mod in "${MOD_DLL_PATHS[@]}"; do
    _effective_mod="$(resolve_patched_mod_path "$_orig_mod")"
    if [[ "$_effective_mod" != "$_orig_mod" ]]; then
        MOD_EFFECTIVE_PATH["$_orig_mod"]="$_effective_mod"
        log "Using patched mod copy for AOT inputs: $_effective_mod (original: $_orig_mod)"
    fi
done

# --- Step d: bake the mod catalog -----------------------------------------
CATALOG_DIR="$OUTPUT_DIR/catalog"
BAKING_RESULT="$OUTPUT_DIR/baking-result.json"
bake_cmd=(
    "$DOTNET_BIN" "$RESOLVED_BAKING_CLI" generate
    --mods "$MODS_DIR"
    --output "$CATALOG_DIR"
    --smapi-dll "$SMAPI_DLL"
    --game-dir "$AOT_GAME_DIR"
    --patch-plan "$OUTPUT_DIR/patch-plan.json"
    --json "$BAKING_RESULT"
    --publicize-entry-types
)
if [[ -n "$MONOGAME_DLL" ]]; then
    bake_cmd+=(--monogame-dll "$MONOGAME_DLL")
fi
BAKING_MODE="generate-only"
if (( NO_COMPILE == 0 )); then
    bake_cmd+=(--compile)
    BAKING_MODE="compile"
fi
log "Running baking CLI ($BAKING_MODE)..."
set +e
DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "${bake_cmd[@]}" 2>&1 | tee "$OUTPUT_DIR/baking.log"
_bake_status="${PIPESTATUS[0]}"
set -e
if (( _bake_status != 0 )); then
    error "baking CLI failed with exit code $_bake_status (log: $OUTPUT_DIR/baking.log)"
    if [[ -f "$BAKING_RESULT" ]]; then
        log "baking result: $BAKING_RESULT"
    fi
    exit "$_bake_status"
fi
if [[ ! -f "$BAKING_RESULT" ]]; then
    error "baking CLI succeeded but did not write $BAKING_RESULT (log: $OUTPUT_DIR/baking.log)"
    exit 1
fi
validate_json_file "$BAKING_RESULT" "baking-result.json"
if [[ ! -f "$CATALOG_DIR/baked-catalog.json" ]]; then
    error "baking CLI did not write $CATALOG_DIR/baked-catalog.json (log: $OUTPUT_DIR/baking.log)"
    exit 1
fi
validate_json_file "$CATALOG_DIR/baked-catalog.json" "baked-catalog.json"

BAKED_MODS_DLL=""
BAKED_MODS_REL=""
if (( NO_COMPILE == 0 )); then
    if [[ -f "$CATALOG_DIR/bin/Release/net8.0/BakedMods.dll" ]]; then
        BAKED_MODS_DLL="$CATALOG_DIR/bin/Release/net8.0/BakedMods.dll"
    else
        _found="$(find "$CATALOG_DIR/bin" -type f -name 'BakedMods.dll' 2>/dev/null | LC_ALL=C sort | head -n 1 || true)"
        if [[ -n "$_found" ]]; then
            BAKED_MODS_DLL="$_found"
        fi
    fi
    if [[ -z "$BAKED_MODS_DLL" || ! -f "$BAKED_MODS_DLL" ]]; then
        error "baking compiled successfully but BakedMods.dll was not found under $CATALOG_DIR/bin (log: $OUTPUT_DIR/baking.log)"
        exit 1
    fi
    BAKED_MODS_REL="${BAKED_MODS_DLL#"$OUTPUT_DIR"/}"
    log "Baked catalog assembly: $BAKED_MODS_REL ($(file_size "$BAKED_MODS_DLL") B, sha256 $(sha256 "$BAKED_MODS_DLL"))"
else
    warn "Baking ran with --no-compile; BakedMods.dll is not built and will not be added to aot-inputs."
fi

# --- Bootstrap verification -------------------------------------------------
BOOTSTRAP_ENABLED=0
BOOTSTRAP_ENTRY_TYPE=""
BOOTSTRAP_ENTRY_POINT=""
BOOTSTRAP_DEFAULT_ASSEMBLY=""
BOOTSTRAP_ENTRY_SOURCE_REL=""
BOOTSTRAP_HOST_SOURCES_CSV=""
if [[ -f "$CATALOG_DIR/BakedModBootstrap.g.cs" ]]; then
    BOOTSTRAP_ENABLED=1
    BOOTSTRAP_ENTRY_SOURCE_REL="catalog/BakedModBootstrap.g.cs"
    _bootstrap_stats="$(python3 - "$CATALOG_DIR/baked-catalog.json" <<'PY'
import json
import sys

path = sys.argv[1]
bootstrap = None
try:
    with open(path, "r", encoding="utf-8-sig") as handle:
        data = json.load(handle)
    if isinstance(data, dict):
        bootstrap = data.get("bootstrap")
except Exception as exc:  # noqa: BLE001
    sys.stderr.write("bootstrap manifest parse error: %s\n" % exc)
if not isinstance(bootstrap, dict):
    bootstrap = {}

low = {str(k).lower(): v for k, v in bootstrap.items()}


def get(name):
    value = low.get(name.lower())
    if value is None:
        return ""
    return str(value).replace("\n", " ").replace("\r", " ")


host_sources = low.get("hostsources") or []
if not isinstance(host_sources, list):
    host_sources = []
print("BOOTSTRAP_ENTRY_TYPE=%s" % get("entryType"))
print("BOOTSTRAP_ENTRY_POINT=%s" % get("entryPoint"))
print("BOOTSTRAP_DEFAULT_ASSEMBLY=%s" % get("defaultAssembly"))
print("BOOTSTRAP_ENTRY_SOURCE=%s" % get("entrySourceFile"))
print("BOOTSTRAP_HOST_SOURCES=%s" % ",".join(str(item) for item in host_sources))
PY
)"
    while IFS='=' read -r _k _v; do
        case "$_k" in
            BOOTSTRAP_ENTRY_TYPE) BOOTSTRAP_ENTRY_TYPE="$_v" ;;
            BOOTSTRAP_ENTRY_POINT) BOOTSTRAP_ENTRY_POINT="$_v" ;;
            BOOTSTRAP_DEFAULT_ASSEMBLY) BOOTSTRAP_DEFAULT_ASSEMBLY="$_v" ;;
            BOOTSTRAP_ENTRY_SOURCE)
                if [[ -n "$_v" && -f "$CATALOG_DIR/$_v" ]]; then
                    BOOTSTRAP_ENTRY_SOURCE_REL="catalog/$_v"
                fi ;;
            BOOTSTRAP_HOST_SOURCES) BOOTSTRAP_HOST_SOURCES_CSV="$_v" ;;
        esac
    done <<< "$_bootstrap_stats"
    if [[ -z "$BOOTSTRAP_DEFAULT_ASSEMBLY" ]]; then
        BOOTSTRAP_DEFAULT_ASSEMBLY="/BakedMods.dll"
    fi
    if [[ -n "$BOOTSTRAP_HOST_SOURCES_CSV" ]]; then
        _old_ifs="$IFS"
        IFS=','
        read -r -a _bootstrap_host_sources <<< "$BOOTSTRAP_HOST_SOURCES_CSV"
        IFS="$_old_ifs"
        for _src in "${_bootstrap_host_sources[@]}"; do
            [[ -n "$_src" ]] || continue
            if [[ ! -f "$CATALOG_DIR/$_src" ]]; then
                error "baking bootstrap host source missing: $CATALOG_DIR/$_src"
                exit 1
            fi
        done
    fi
    if ! grep -q '"bootstrapSourcePath"' "$BAKING_RESULT"; then
        error "baking-result.json does not record bootstrapSourcePath; the Baking CLI did not emit the bootstrap"
        exit 1
    fi
    log "Baked bootstrap: ${BOOTSTRAP_ENTRY_TYPE:-BakedModBootstrap}::${BOOTSTRAP_ENTRY_POINT:-Main} default_assembly=$BOOTSTRAP_DEFAULT_ASSEMBLY hostSources=${BOOTSTRAP_HOST_SOURCES_CSV:-<none>}"
fi
if (( BOOTSTRAP_ENABLED == 0 )); then
    error "baking did not emit the executable bootstrap ($CATALOG_DIR/BakedModBootstrap.g.cs); baked mods cannot run without it"
    log "Rebuild the Baking CLI: dotnet build src/StardewMAPI.Nx.Baking/Cli/StardewMAPI.Nx.Baking.Cli.csproj -c Release (the bootstrap is emitted by default)."
    exit 1
fi

# --- Step e: collect AOT extra inputs --------------------------------------
NEWTONSOFT_PATCH_MODE="disabled"
NEWTONSOFT_PATCH_STATUS=""
NEWTONSOFT_PATCH_INPUT_SHA=""
NEWTONSOFT_PATCH_OUTPUT_SHA=""
NEWTONSOFT_PATCH_OUTPUT_BYTES=""
NEWTONSOFT_PATCH_VERIFIED=""
NEWTONSOFT_PATCH_REASON=""
NEWTONSOFT_JSON_PASS="disable-newtonsoft-dynamic-delegates"

apply_newtonsoft_patch() {
    if (( PATCH_NEWTONSOFT == 0 )); then
        NEWTONSOFT_PATCH_MODE="disabled"
        NEWTONSOFT_PATCH_REASON="disabled by --no-patch-newtonsoft"
        log "Newtonsoft patch: disabled (--no-patch-newtonsoft); aot-inputs/Newtonsoft.Json.dll stays as staged"
        return 0
    fi
    if [[ ! -f "$AOT_INPUTS_DIR/Newtonsoft.Json.dll" ]]; then
        NEWTONSOFT_PATCH_MODE="skipped"
        NEWTONSOFT_PATCH_REASON="Newtonsoft.Json.dll is not in aot-inputs"
        log "Newtonsoft patch: skipped (Newtonsoft.Json.dll is not in aot-inputs)"
        return 0
    fi
    if [[ -z "$RESOLVED_GAMEPATCHER" ]]; then
        NEWTONSOFT_PATCH_MODE="skipped"
        NEWTONSOFT_PATCH_REASON="GamePatcher CLI not found"
        warn "GamePatcher CLI not found; leaving aot-inputs/Newtonsoft.Json.dll unpatched"
        return 0
    fi

    local report="$OUTPUT_DIR/newtonsoft-patch.json"
    local patch_log="$OUTPUT_DIR/newtonsoft-patch.log"
    local outdir="$OUTPUT_DIR/.stage_bake-newtonsoft-out"
    rm -rf "$outdir" "$report" "$patch_log"
    mkdir -p "$outdir"
    local input_sha
    input_sha="$(sha256 "$AOT_INPUTS_DIR/Newtonsoft.Json.dll")"
    NEWTONSOFT_PATCH_INPUT_SHA="$input_sha"
    local patch_cmd=(
        "$DOTNET_BIN" "$RESOLVED_GAMEPATCHER" apply
        --game-dir "$AOT_INPUTS_DIR/Newtonsoft.Json.dll"
        --output-dir "$outdir"
        --pass "$NEWTONSOFT_JSON_PASS"
        --json "$report"
    )
    log "Patching aot-inputs/Newtonsoft.Json.dll with GamePatcher ($NEWTONSOFT_JSON_PASS)..."
    local patch_status
    set +e
    DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "${patch_cmd[@]}" >"$patch_log" 2>&1
    patch_status=$?
    set -e
    if (( patch_status != 0 )); then
        error "GamePatcher Newtonsoft apply failed (exit $patch_status, log: $patch_log, report: $report)"
        tail -n 25 "$patch_log" >&2 || true
        exit 1
    fi

    local parsed
    parsed="$(python3 - "$report" "$outdir/Newtonsoft.Json.dll" "$NEWTONSOFT_JSON_PASS" <<'PY'
import hashlib
import json
import os
import sys

report_path, out_path, pass_id = sys.argv[1], sys.argv[2], sys.argv[3]
try:
    with open(report_path, "r", encoding="utf-8-sig") as handle:
        report = json.load(handle)
except Exception as exc:  # noqa: BLE001
    print("ERROR\tinvalid report JSON: %s" % exc)
    sys.exit(0)
errors = report.get("errors") or []
if errors:
    print("ERROR\t" + "; ".join(str(item) for item in errors))
    sys.exit(0)
passes = [p for p in (report.get("passes") or []) if isinstance(p, dict) and p.get("id") == pass_id]
if not passes:
    print("ERROR\tpass %s is not in the GamePatcher report" % pass_id)
    sys.exit(0)
result = passes[0]
status = str(result.get("status") or "")
output = report.get("output") or {}
verified = bool(output.get("verified"))
if status not in ("Applied", "Skipped"):
    print("ERROR\tpass status %s: %s" % (status, result.get("reason") or ""))
    sys.exit(0)
if status == "Applied" and not (result.get("changes") or []):
    print("ERROR\tpass reported Applied with no changes")
    sys.exit(0)
if not verified or not os.path.isfile(out_path):
    print("ERROR\tGamePatcher output missing or not verified (verified=%s, exists=%s)" % (verified, os.path.isfile(out_path)))
    sys.exit(0)
with open(out_path, "rb") as handle:
    data = handle.read()
digest = hashlib.sha256(data).hexdigest()
want = str(output.get("sha256") or "")
if want and want.lower() != digest:
    print("ERROR\toutput SHA-256 %s does not match report %s" % (digest, want))
    sys.exit(0)
print("OK\t%s\t%s\t%d\t%s" % (status, digest, len(data), "1" if verified else "0"))
PY
)"
    if [[ "$parsed" != OK$'\t'* ]]; then
        error "Newtonsoft patch verification failed: ${parsed#ERROR$'\t'}"
        log "Report: $report; log: $patch_log"
        exit 1
    fi
    local _tag pstatus psha pbytes pverified
    IFS=$'\t' read -r _tag pstatus psha pbytes pverified <<< "$parsed"
    local staged="$AOT_INPUTS_DIR/.Newtonsoft.Json.dll.tmp"
    cp -f "$outdir/Newtonsoft.Json.dll" "$staged"
    if [[ "$(sha256 "$staged")" != "$psha" ]]; then
        rm -f "$staged"
        error "patched Newtonsoft.Json.dll copy hash mismatch"
        exit 1
    fi
    mv -f "$staged" "$AOT_INPUTS_DIR/Newtonsoft.Json.dll"
    rm -rf "$outdir"

    NEWTONSOFT_PATCH_STATUS="$pstatus"
    NEWTONSOFT_PATCH_OUTPUT_SHA="$psha"
    NEWTONSOFT_PATCH_OUTPUT_BYTES="$pbytes"
    NEWTONSOFT_PATCH_VERIFIED="$pverified"
    if [[ "$pstatus" == "Applied" ]]; then
        NEWTONSOFT_PATCH_MODE="applied"
        NEWTONSOFT_PATCH_REASON=""
    else
        NEWTONSOFT_PATCH_MODE="already-patched"
        NEWTONSOFT_PATCH_REASON="pass status $pstatus"
    fi

    # Keep bake.json's aotInputs entry in sync with the patched file.
    local _i _name _role _kind _src _bytes _sha
    for _i in "${!AOT_TSV_LINES[@]}"; do
        IFS=$'\x1f' read -r _name _role _kind _src _bytes _sha <<< "${AOT_TSV_LINES[$_i]}"
        if [[ "$_name" == "Newtonsoft.Json.dll" ]]; then
            AOT_TSV_LINES[$_i]="$_name"$'\x1f'"$_role"$'\x1f'"$_kind"$'\x1f'"$_src"$'\x1f'"$NEWTONSOFT_PATCH_OUTPUT_BYTES"$'\x1f'"$NEWTONSOFT_PATCH_OUTPUT_SHA"
        fi
    done
    log "Newtonsoft patch: $pstatus, verified=$pverified, $pbytes B, sha256 ${psha:0:12}... (input ${input_sha:0:12}...)"
}

apply_modcontent_patch() {
    if [[ -z "$MOD_CONTENT_IMAGES_DLL" || ! -f "$MOD_CONTENT_IMAGES_DLL" ]]; then
        MODCONTENT_PATCH_MODE="skipped"
        MODCONTENT_PATCH_REASON="StardewMAPI.Nx.ModContent.dll not found"
        warn "Managed mod-content PNG helper not built; leaving aot-inputs/StardewModdingAPI.dll unpatched (PNG mod content loaded through IModContentHelper.Load will call stubbed libSkiaSharp on the Switch build)."
        log "Build it with: dotnet build src/StardewMAPI.Nx.ModContent/StardewMAPI.Nx.ModContent.csproj -c Release (or pass --mod-content-images PATH)."
        return 0
    fi
    if [[ ! -f "$AOT_INPUTS_DIR/StardewModdingAPI.dll" || ! -f "$AOT_INPUTS_DIR/StardewMAPI.Nx.ModContent.dll" ]]; then
        MODCONTENT_PATCH_MODE="skipped"
        MODCONTENT_PATCH_REASON="StardewModdingAPI.dll or StardewMAPI.Nx.ModContent.dll is not in aot-inputs"
        log "Mod content patch: skipped ($MODCONTENT_PATCH_REASON)"
        return 0
    fi
    if [[ -z "$RESOLVED_GAMEPATCHER" ]]; then
        MODCONTENT_PATCH_MODE="skipped"
        MODCONTENT_PATCH_REASON="GamePatcher CLI not found"
        warn "GamePatcher CLI not found; leaving aot-inputs/StardewModdingAPI.dll unpatched (PNG mod content loaded through IModContentHelper.Load will call stubbed libSkiaSharp on the Switch build)."
        return 0
    fi

    local report="$OUTPUT_DIR/modcontent-patch.json"
    local patch_log="$OUTPUT_DIR/modcontent-patch.log"
    local outdir="$OUTPUT_DIR/.stage_bake-modcontent-out"
    rm -rf "$outdir" "$report" "$patch_log"
    mkdir -p "$outdir"
    local input_sha
    input_sha="$(sha256 "$AOT_INPUTS_DIR/StardewModdingAPI.dll")"
    MODCONTENT_PATCH_INPUT_SHA="$input_sha"
    local patch_cmd=(
        "$DOTNET_BIN" "$RESOLVED_GAMEPATCHER" apply
        --game-dir "$AOT_INPUTS_DIR/StardewModdingAPI.dll"
        --output-dir "$outdir"
        --pass "$MODCONTENT_PATCH_PASS" "$SMAPI_TILESHEET_PATCH_PASS"
        --mod-content-images "$AOT_INPUTS_DIR/StardewMAPI.Nx.ModContent.dll"
        --reference-dir "$AOT_GAME_DIR"
        --json "$report"
    )
    if [[ -n "$MONOGAME_DLL" ]]; then
        patch_cmd+=(--reference-dir "$(dirname "$MONOGAME_DLL")")
    fi
    log "Patching aot-inputs/StardewModdingAPI.dll with GamePatcher ($MODCONTENT_PATCH_PASS $SMAPI_TILESHEET_PATCH_PASS)..."
    local patch_status
    set +e
    DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "${patch_cmd[@]}" >"$patch_log" 2>&1
    patch_status=$?
    set -e
    if (( patch_status != 0 )); then
        error "GamePatcher mod content image apply failed (exit $patch_status, log: $patch_log, report: $report)"
        tail -n 25 "$patch_log" >&2 || true
        exit 1
    fi

    local parsed
    parsed="$(python3 - "$report" "$outdir/StardewModdingAPI.dll" "$MODCONTENT_PATCH_PASS" "$SMAPI_TILESHEET_PATCH_PASS" <<'PY'
import hashlib
import json
import os
import sys

report_path, out_path, pass_id, tilesheet_pass_id = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4]
try:
    with open(report_path, "r", encoding="utf-8-sig") as handle:
        report = json.load(handle)
except Exception as exc:  # noqa: BLE001
    print("ERROR\tinvalid report JSON: %s" % exc)
    sys.exit(0)
errors = report.get("errors") or []
if errors:
    print("ERROR\t" + "; ".join(str(item) for item in errors))
    sys.exit(0)
reported = [p for p in (report.get("passes") or []) if isinstance(p, dict)]
for wanted in (pass_id, tilesheet_pass_id):
    passes = [p for p in reported if p.get("id") == wanted]
    if not passes:
        print("ERROR\tpass %s is not in the GamePatcher report" % wanted)
        sys.exit(0)
    result = passes[0]
    status = str(result.get("status") or "")
    reason = str(result.get("reason") or "")
    if status == "Applied":
        if not (result.get("changes") or []):
            print("ERROR\tpass %s reported Applied with no changes" % wanted)
            sys.exit(0)
    elif not (status == "Skipped" and reason.startswith("Already patched")):
        print("ERROR\tpass %s status %s: %s" % (wanted, status, reason))
        sys.exit(0)
passes = [p for p in reported if p.get("id") == pass_id]
result = passes[0]
status = str(result.get("status") or "")
reason = str(result.get("reason") or "")
output = report.get("output") or {}
verified = bool(output.get("verified"))
if not verified or not os.path.isfile(out_path):
    print("ERROR\tGamePatcher output missing or not verified (verified=%s, exists=%s)" % (verified, os.path.isfile(out_path)))
    sys.exit(0)
with open(out_path, "rb") as handle:
    data = handle.read()
digest = hashlib.sha256(data).hexdigest()
want = str(output.get("sha256") or "")
if want and want.lower() != digest:
    print("ERROR\toutput SHA-256 %s does not match report %s" % (digest, want))
    sys.exit(0)
print("OK\t%s\t%s\t%d\t%s" % (status, digest, len(data), "1" if verified else "0"))
PY
)"
    if [[ "$parsed" != OK$'\t'* ]]; then
        error "Mod content image patch verification failed: ${parsed#ERROR$'\t'}"
        log "Report: $report; log: $patch_log"
        exit 1
    fi
    local _tag pstatus psha pbytes pverified
    IFS=$'\t' read -r _tag pstatus psha pbytes pverified <<< "$parsed"
    local staged="$AOT_INPUTS_DIR/.StardewModdingAPI.dll.tmp"
    cp -f "$outdir/StardewModdingAPI.dll" "$staged"
    if [[ "$(sha256 "$staged")" != "$psha" ]]; then
        rm -f "$staged"
        error "patched StardewModdingAPI.dll copy hash mismatch"
        exit 1
    fi
    mv -f "$staged" "$AOT_INPUTS_DIR/StardewModdingAPI.dll"
    rm -rf "$outdir"

    MODCONTENT_PATCH_STATUS="$pstatus"
    MODCONTENT_PATCH_OUTPUT_SHA="$psha"
    MODCONTENT_PATCH_OUTPUT_BYTES="$pbytes"
    MODCONTENT_PATCH_VERIFIED="$pverified"
    if [[ "$pstatus" == "Applied" ]]; then
        MODCONTENT_PATCH_MODE="applied"
        MODCONTENT_PATCH_REASON=""
    else
        MODCONTENT_PATCH_MODE="already-patched"
        MODCONTENT_PATCH_REASON="pass status $pstatus"
    fi

    # Keep bake.json's aotInputs entry in sync with the patched file.
    local _i _name _role _kind _src _bytes _sha
    for _i in "${!AOT_TSV_LINES[@]}"; do
        IFS=$'\x1f' read -r _name _role _kind _src _bytes _sha <<< "${AOT_TSV_LINES[$_i]}"
        if [[ "$_name" == "StardewModdingAPI.dll" ]]; then
            AOT_TSV_LINES[$_i]="$_name"$'\x1f'"$_role"$'\x1f'"$_kind"$'\x1f'"$_src"$'\x1f'"$MODCONTENT_PATCH_OUTPUT_BYTES"$'\x1f'"$MODCONTENT_PATCH_OUTPUT_SHA"
        fi
    done
    log "Mod content patch: $pstatus, verified=$pverified, $pbytes B, sha256 ${psha:0:12}... (input ${input_sha:0:12}...)"
}

# Rewrite runtime DynamicMethod/ILGenerator and Expression.Compile factories in every mod DLL staged into
# aot-inputs to StardewMAPI.Nx.JitShim (pass aot-jit-shim). The source mods directory is never touched; only the
# staged aot-inputs copies are patched. Unsupported/dormant assemblies (for example DynamicMethod used as a
# MethodBase) are left untouched with a warning.
JIT_SHIM_REPORT_DIR="$OUTPUT_DIR/jit-shim-reports"
JIT_SHIM_APPLIED=0
JIT_SHIM_SKIPPED=0
JIT_SHIM_UNSUPPORTED=0
apply_jit_shim_patch() {
    if [[ -z "$JIT_SHIM_DLL" ]]; then
        log "JIT shim patch: skipped (StardewMAPI.Nx.JitShim.dll not found)"
        return 0
    fi
    if [[ -z "$RESOLVED_GAMEPATCHER" ]]; then
        warn "GamePatcher CLI not found; mod DynamicMethod/Expression.Compile factories stay unpatched"
        return 0
    fi
    rm -rf "$JIT_SHIM_REPORT_DIR" "$OUTPUT_DIR/.stage-bake-jitshim"
    mkdir -p "$JIT_SHIM_REPORT_DIR" "$OUTPUT_DIR/.stage-bake-jitshim"
    local _i _name _role _kind _src _bytes _sha_mod=true
    for _i in "${!AOT_TSV_LINES[@]}"; do
        IFS=$'\x1f' read -r _name _role _kind _src _bytes _sha <<< "${AOT_TSV_LINES[$_i]}"
        case "$_role" in
            mod-entry|mod-dependency) ;;
            *) continue ;;
        esac
        local _file="$AOT_INPUTS_DIR/$_name"
        [[ -f "$_file" ]] || continue
        local _outdir="$OUTPUT_DIR/.stage-bake-jitshim/${_name%.dll}"
        local _report="$JIT_SHIM_REPORT_DIR/${_name%.dll}.json"
        local _plog="$JIT_SHIM_REPORT_DIR/${_name%.dll}.log"
        mkdir -p "$_outdir"
        local _cmd=(
            "$DOTNET_BIN" "$RESOLVED_GAMEPATCHER" apply
            --game-dir "$_file"
            --output-dir "$_outdir"
            --pass aot-jit-shim
            --json "$_report"
            --reference-dir "$AOT_INPUTS_DIR"
            --reference-dir "$AOT_GAME_DIR"
            --reference-dir "$GAME_DIR"
            --reference-dir "$SMAPI_DIR"
        )
        set +e
        DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "${_cmd[@]}" >"$_plog" 2>&1
        local _status=$?
        set -e
        if (( _status != 0 )); then
            warn "JIT shim patch: GamePatcher failed for $_name (exit $_status, report: $_report, log: $_plog); leaving unpatched"
            JIT_SHIM_UNSUPPORTED=$((JIT_SHIM_UNSUPPORTED + 1))
            continue
        fi
        local _parsed
        _parsed="$(python3 - "$_report" "$_outdir/$_name" <<'PY'
import hashlib, json, os, sys
report_path, out_path = sys.argv[1], sys.argv[2]
try:
    with open(report_path, "r", encoding="utf-8-sig") as handle:
        report = json.load(handle)
except Exception as exc:
    print("KEEP\tUnknown\t" + str(exc).replace("\t", " ").replace("\n", " "))
    sys.exit(0)
if report.get("errors"):
    print("KEEP\tError\t" + "; ".join(str(item) for item in report["errors"]).replace("\t", " ").replace("\n", " "))
    sys.exit(0)
passes = [p for p in (report.get("passes") or []) if isinstance(p, dict) and p.get("id") == "aot-jit-shim"]
if not passes:
    print("KEEP\tUnknown\tpass missing from report")
    sys.exit(0)
result = passes[0]
status = str(result.get("status") or "")
reason = str(result.get("reason") or "").replace("\t", " ").replace("\n", " ")
output = report.get("output") or {}
if status == "Applied" and bool(output.get("verified")) and os.path.isfile(out_path) and result.get("changes"):
    with open(out_path, "rb") as handle:
        data = handle.read()
    digest = hashlib.sha256(data).hexdigest()
    want = str(output.get("sha256") or "")
    if not want or want.lower() == digest:
        print("APPLY\t%d\t%s\t%s" % (len(data), digest, reason))
        sys.exit(0)
    print("KEEP\tError\toutput sha mismatch")
    sys.exit(0)
print("KEEP\t%s\t%s" % (status or "Unknown", reason))
PY
)"
        local _action _f1 _f2 _f3
        IFS=$'\t' read -r _action _f1 _f2 _f3 <<< "$_parsed"
        if [[ "$_action" == "APPLY" ]]; then
            cp -f "$_outdir/$_name" "$_file"
            local _new_sha
            _new_sha="$(sha256 "$_file")"
            if [[ "$_new_sha" != "$_f2" ]]; then
                error "JIT shim patch: copied $_name differs from verified output ($_new_sha != $_f2)"
                exit 1
            fi
            AOT_TSV_LINES[$_i]="$_name"$'\x1f'"$_role"$'\x1f'"$_kind"$'\x1f'"$_src"$'\x1f'"$_f1"$'\x1f'"$_f2"
            JIT_SHIM_APPLIED=$((JIT_SHIM_APPLIED + 1))
            log "JIT shim patch: $_name rewritten ($_f1 B, sha256 ${_f2:0:12}..., $_f3)"
        elif [[ "$_f1" == "Unsupported" || "$_f1" == "Error" ]]; then
            JIT_SHIM_UNSUPPORTED=$((JIT_SHIM_UNSUPPORTED + 1))
            warn "JIT shim patch: $_name left unpatched ($_f1: $_f2)"
        else
            JIT_SHIM_SKIPPED=$((JIT_SHIM_SKIPPED + 1))
            log "JIT shim patch: $_name unchanged ($_f1: $_f2)"
        fi
    done
    log "JIT shim patch: applied=$JIT_SHIM_APPLIED skipped=$JIT_SHIM_SKIPPED unsupported=$JIT_SHIM_UNSUPPORTED (reports: $JIT_SHIM_REPORT_DIR)"
}

AOT_INPUTS_DIR="$OUTPUT_DIR/aot-inputs"
mkdir -p "$AOT_INPUTS_DIR"
declare -A AOT_BY_LOWER=()
declare -a AOT_TSV_LINES=() AOT_SKIPPED_LINES=() AOT_MISSING_LINES=() AOT_EXCLUDED_OPTIONAL=()
declare -A AOT_SOURCE_BY_LOWER=()
declare -A GAME_DLL_NAMES=()
if [[ -d "$AOT_GAME_DIR" ]]; then
    while IFS= read -r -d '' _gfile; do
        GAME_DLL_NAMES["$(basename "$_gfile")"]=1
        GAME_DLL_NAMES["$(basename "$_gfile" | tr '[:upper:]' '[:lower:]')"]=1
    done < <(find "$AOT_GAME_DIR" -maxdepth 1 -type f -name '*.dll' -print0 2>/dev/null)
fi

aot_add_file() {
    local src="$1" role="$2" source_kind="$3" allow_game_override="${4:-0}"
    local name lower sha_src sha_dst bytes
    name="$(basename "$src")"
    lower="$(printf '%s' "$name" | tr '[:upper:]' '[:lower:]')"
    if [[ ! -f "$src" ]]; then
        warn "AOT input missing ($role): $src"
        AOT_MISSING_LINES+=("$name"$'\x1f'"$role"$'\x1f'"$src")
        return 0
    fi
    if [[ "$source_kind" == "mod" ]]; then
        case "$lower" in
            api-ms-win-*|ext-ms-win-*|msvcp*|vcruntime*|concrt*|hostfxr.dll|hostpolicy.dll|coreclr.dll|clrjit.dll|clretwrc.dll|mscordaccore*|mscordbi*|mscorrc.dll|msquic.dll|dbgshim.dll|windowsbase.dll|presentationcore.dll|presentationframework.dll|windowsformsintegration.dll|microsoft.csharp.dll|microsoft.visualbasic*|microsoft.win32.*|microsoft.diasymreader.native.*)
                log "AOT input skipped (mod, runtime/BCL assembly): $name"
                AOT_SKIPPED_LINES+=("$name"$'\x1f'"runtime"$'\x1f'"$src")
                return 0 ;;
            system.data.hashfunction.*|microsoft.extensions.*) ;;
            system.*|microsoft.*)
                log "AOT input skipped (mod, runtime/BCL assembly): $name"
                AOT_SKIPPED_LINES+=("$name"$'\x1f'"runtime"$'\x1f'"$src")
                return 0 ;;
        esac
    fi
    if [[ -n "${AOT_BY_LOWER[$lower]:-}" ]]; then
        local previous="${AOT_SOURCE_BY_LOWER[$lower]:-}"
        local sha_new sha_prev=""
        sha_new="$(sha256 "$src")"
        if [[ -n "$previous" && -f "$previous" ]]; then
            sha_prev="$(sha256 "$previous")"
        fi
        if [[ -n "$previous" && "$sha_new" == "$sha_prev" ]]; then
            log "AOT input duplicate skipped ($role): $name ($src; identical copy already added from $previous)"
            AOT_SKIPPED_LINES+=("$name"$'\x1f'"duplicate"$'\x1f'"$src")
            return 0
        fi
        error "MOD_DLL_NAME_COLLISION: two different assemblies share the AOT input file name '$name':"
        error "  - $previous"
        error "  - $src"
        log "Rename one of the DLL files (and its manifest.json EntryDll) or remove the duplicate mod, then re-run."
        exit 1
    fi
    if [[ -n "${GAME_DLL_NAMES[$lower]:-}" || -n "${GAME_DLL_NAMES[$name]:-}" ]]; then
        if [[ "$allow_game_override" == "1" ]]; then
            # Mod dependency stubs intentionally replace a desktop framework DLL from the game
            # managed set (for example desktop SkiaSharp.dll, which stage_aot excludes from mod
            # builds in favour of the managed SkiaSharp stub).
            log "AOT input mod-stub replaces game managed set assembly: $name ($AOT_GAME_DIR)"
        else
            log "AOT input skipped ($role): $name is provided by the game managed set ($AOT_GAME_DIR)"
            AOT_SKIPPED_LINES+=("$name"$'\x1f'"gameDuplicate"$'\x1f'"$src")
            return 0
        fi
    fi
    cp -f "$src" "$AOT_INPUTS_DIR/$name"
    sha_src="$(sha256 "$src")"
    sha_dst="$(sha256 "$AOT_INPUTS_DIR/$name")"
    if [[ "$sha_src" != "$sha_dst" ]]; then
        error "copied AOT input differs from source: $name ($sha_src != $sha_dst)"
        exit 1
    fi
    bytes="$(file_size "$AOT_INPUTS_DIR/$name")"
    AOT_BY_LOWER["$lower"]="$name"
    AOT_SOURCE_BY_LOWER["$lower"]="$src"
    AOT_TSV_LINES+=("$name"$'\x1f'"$role"$'\x1f'"$source_kind"$'\x1f'"$src"$'\x1f'"$bytes"$'\x1f'"$sha_src")
    log "AOT input: $name ($role, $bytes B, sha256 ${sha_src:0:12}...)"
}

if [[ -n "$BAKED_MODS_DLL" ]]; then
    aot_add_file "$BAKED_MODS_DLL" "baked-catalog" "baking"
    log "BakedMods.dll is the executable bootstrap entry assembly (BakedModBootstrap.Main -> EmbeddedEntry.Run); link with DEFAULT_ASSEMBLY=$BOOTSTRAP_DEFAULT_ASSEMBLY"
fi
for _dep in "${SMAPI_CORE_DLLS[@]}"; do
    aot_add_file "$(smapi_source_path "$_dep")" "smapi" "smapi"
done
if (( MINIMAL_AOT_INPUTS )); then
    AOT_DEP_LIST=("${SMAPI_MINIMAL_DEPENDENCY_DLLS[@]}")
else
    AOT_DEP_LIST=("${SMAPI_DEPENDENCY_DLLS[@]}")
fi
for _dep in "${AOT_DEP_LIST[@]}"; do
    _dep_src="$(smapi_source_path "$_dep")"
    if [[ -f "$_dep_src" ]]; then
        aot_add_file "$_dep_src" "smapi-dependency" "smapi"
    else
        log "Optional SMAPI dependency not present in SMAPI dir (skipped): $_dep"
        AOT_MISSING_LINES+=("$_dep"$'\x1f'"smapi-dependency"$'\x1f'"$_dep_src")
    fi
done
if (( MINIMAL_AOT_INPUTS )); then
    for _dep in "${SMAPI_DEPENDENCY_DLLS[@]}"; do
        if [[ " ${SMAPI_MINIMAL_DEPENDENCY_DLLS[*]} " == *" $_dep "* ]]; then
            continue
        fi
        if [[ -f "$SMAPI_DIR/$_dep" ]]; then
            log "AOT input excluded (--minimal-aot-inputs, optional SMAPI dependency): $_dep"
            AOT_EXCLUDED_OPTIONAL+=("$_dep")
        fi
    done
fi
if [[ -n "$MOD_CONTENT_IMAGES_DLL" ]]; then
    aot_add_file "$MOD_CONTENT_IMAGES_DLL" "modcontent-images" "$MOD_CONTENT_IMAGES_SOURCE"
else
    log "Mod content image helper not found (skipped): build src/StardewMAPI.Nx.ModContent (dotnet build src/StardewMAPI.Nx.ModContent/StardewMAPI.Nx.ModContent.csproj -c Release) or pass --mod-content-images PATH"
    AOT_MISSING_LINES+=("StardewMAPI.Nx.ModContent.dll"$'\x1f'"modcontent-images"$'\x1f'"src/StardewMAPI.Nx.ModContent/bin/Release/net8.0/StardewMAPI.Nx.ModContent.dll")
fi
if [[ -n "$JIT_SHIM_DLL" ]]; then
    aot_add_file "$JIT_SHIM_DLL" "jit-shim" "$JIT_SHIM_SOURCE"
else
    log "JIT shim helper not found (skipped): build src/StardewMAPI.Nx.JitShim (dotnet build src/StardewMAPI.Nx.JitShim/StardewMAPI.Nx.JitShim.csproj -c Release) or pass --jit-shim-dll PATH"
    AOT_MISSING_LINES+=("StardewMAPI.Nx.JitShim.dll"$'\x1f'"jit-shim"$'\x1f'"src/StardewMAPI.Nx.JitShim/bin/Release/net8.0/StardewMAPI.Nx.JitShim.dll")
fi
HARMONY_AOT_INCLUDED=0
if [[ -n "$HARMONY_DLL" ]]; then
    if (( mods_need_harmony == 1 )); then
        aot_add_file "$HARMONY_DLL" "harmony" "$HARMONY_SOURCE"
        HARMONY_AOT_INCLUDED=1
    else
        log "0Harmony facade found ($HARMONY_DLL) but no mod references 0Harmony/HarmonyLib; not adding it to aot-inputs (reference library only kept for Harmony-using mods; also avoids LLVM GNU-as symbols starting with a digit)"
    fi
fi

# Mod dependency stubs: API-compatible stand-ins for third-party libraries that
# some mods reference but that are absent from the pack (for example Pintail
# 2.6.1.0, referenced by BetterCrafting's base class field type but only used by
# its optional dynamic-proxy feature; SkiaSharp 2.80.0.0, referenced by StardewUI's
# AssetPreloader for PNG decode and backed by the managed PNG decoder). Without
# the assembly Mono AOT cannot set up the mod entry type hierarchy and silently
# skips the baked catalog ctor, which then fails at runtime in no-JIT mode. Keep
# the stubs in aot-inputs so the assembly identities resolve (a stub may replace
# a desktop framework DLL from the game managed set) and the catalog stays fully
# AOT compiled. Each stub project's main assembly is named after its folder.
for _stub_dir in "$STARDEWMAPI_NX_REPO_ROOT"/src/StardewMAPI.Nx.ModStubs/*/; do
    _stub_name="$(basename "$_stub_dir")"
    _stub="$_stub_dir/bin/Release/net8.0/$_stub_name.dll"
    [[ -f "$_stub" ]] || continue
    aot_add_file "$_stub" "mod-stub" "mod-stub" 1
done

if (( ${#MOD_DLL_PATHS[@]} > 0 )); then
    while IFS=$'\x1f' read -r _managed _path; do
        [[ -n "$_path" ]] || continue
        _name="$(basename "$_path")"
        _effective_path="${MOD_EFFECTIVE_PATH[$_path]:-$_path}"
        if [[ "$_managed" == "1" ]]; then
            _kind="${MOD_KIND_BY_PATH[$_path]:-dependency}"
            if [[ "$_kind" == "entry" ]]; then
                _role="mod-entry"
            else
                _role="mod-dependency"
            fi
            aot_add_file "$_effective_path" "$_role" "mod"
        else
            log "AOT input skipped (mod, non-managed PE): $_path"
            AOT_SKIPPED_LINES+=("$_name"$'\x1f'"nonManaged"$'\x1f'"$_path")
        fi
    done < <(printf '%s\n' "${MOD_DLL_PATHS[@]}" | python_pe_managed_stdin)
fi

if (( ${#AOT_TSV_LINES[@]} == 0 )); then
    warn "no AOT extra inputs were collected in $AOT_INPUTS_DIR"
fi

apply_newtonsoft_patch
apply_modcontent_patch
apply_jit_shim_patch

# Write temporary TSVs for the manifest writer (removed after bake.json).
AOT_TSV_TMP="$OUTPUT_DIR/.stage_bake-aot-inputs.tsv"
AOT_SKIPPED_TMP="$OUTPUT_DIR/.stage_bake-aot-skipped.tsv"
AOT_MISSING_TMP="$OUTPUT_DIR/.stage_bake-aot-missing.tsv"
: > "$AOT_TSV_TMP"
: > "$AOT_SKIPPED_TMP"
: > "$AOT_MISSING_TMP"
for _row in "${AOT_TSV_LINES[@]}"; do printf '%s\n' "$_row" >> "$AOT_TSV_TMP"; done
for _row in "${AOT_SKIPPED_LINES[@]}"; do printf '%s\n' "$_row" >> "$AOT_SKIPPED_TMP"; done
for _row in "${AOT_MISSING_LINES[@]}"; do printf '%s\n' "$_row" >> "$AOT_MISSING_TMP"; done

# --- Manifest (bake.json) --------------------------------------------------
export BAKE_SCHEMA="stardewmapi-nx.bake/1"
export BAKE_STATUS="complete"
export BAKE_STAGE_VERSION="$STAGE_BAKE_VERSION"
export BAKE_VERSION_VALUE="$VERSION_VALUE"
export BAKE_WORKDIR="$WORKDIR"
export BAKE_PREPARE_DIR="$PREPARE_DIR"
export BAKE_PATCH_DIR="$PATCH_DIR"
export BAKE_OUTPUT_DIR="$OUTPUT_DIR"
export BAKE_MODS_DIR="$MODS_DIR"
export BAKE_GAME_DIR="$GAME_DIR"
export BAKE_GAME_DIR_MODE="$GAME_DIR_MODE"
export BAKE_AOT_GAME_DIR="$AOT_GAME_DIR"
export BAKE_PATCHED_GAME_DIR="$PATCHED_GAME_DIR"
export BAKE_PATCHED_GAME_DIFFERS="$PATCHED_GAME_DIFFERS"
export BAKE_SMAPI_DIR="$SMAPI_DIR"
export BAKE_SMAPI_DLL="$SMAPI_DLL"
export BAKE_SMAPI_PATCHED_DLL="$SMAPI_PATCHED_SOURCE"
if [[ -n "$SMAPI_PATCHED_SOURCE" ]]; then
    export BAKE_SMAPI_PATCHED_SHA="$(sha256 "$SMAPI_PATCHED_SOURCE")"
else
    export BAKE_SMAPI_PATCHED_SHA=""
fi
export BAKE_MONOGAME_DLL="$MONOGAME_DLL"
export BAKE_DOTNET="$DOTNET_BIN"
export BAKE_BAKING_CLI="$RESOLVED_BAKING_CLI"
export BAKE_PATCHER_CLI="${RESOLVED_PATCHER:-}"
export BAKE_PLAN_SOURCE="$PLAN_SOURCE"
export BAKE_PLAN_DERIVED_FROM_APPLY="$PLAN_DERIVED_FROM_APPLY"
export BAKE_PLAN_PROVIDED_PATH="$PLAN_PROVIDED_PATH"
export BAKE_PLAN_FULL="$PLAN_FULL_REL"
export BAKE_PLAN_LOG="$PATCHER_PLAN_LOG"
export BAKE_PLAN_ENTRIES="$PLAN_ENTRIES"
export BAKE_PLAN_APPLIED="$PLAN_APPLIED"
export BAKE_PLAN_SKIPPED="$PLAN_SKIPPED"
export BAKE_PLAN_UNSUPPORTED="$PLAN_UNSUPPORTED"
export BAKE_PLAN_SUPPORTED="$PLAN_SUPPORTED"
export BAKE_PLAN_TRANSPILERS="$PLAN_TRANSPILERS"
export BAKE_PLAN_TRANSPILERS_APPLIED="$PLAN_TRANSPILERS_APPLIED"
export BAKE_TRANSPILERS_MODE="$TRANSPILERS_MODE"
export BAKE_TRANSPILER_HOST="$TRANSPILER_HOST"
export BAKE_TRANSPILER_DISABLED_REASON="$TRANSPILER_DISABLED_REASON"
export BAKE_PLAN_DYNAMIC="$PLAN_DYNAMIC"
export BAKE_APPLY_MODE="$APPLY_MODE"
export BAKE_APPLY_REASON="$APPLY_REASON"
export BAKE_APPLY_RAN="$APPLIER_RAN"
export BAKE_APPLY_APPLIED="${APPLY_APPLIED:-0}"
export BAKE_APPLY_SKIPPED="${APPLY_SKIPPED:-0}"
export BAKE_APPLY_UNSUPPORTED="${APPLY_UNSUPPORTED:-0}"
export BAKE_APPLY_DYNAMIC="${APPLY_DYNAMIC:-0}"
export BAKE_APPLY_LOG=""
if (( APPLIER_RAN )); then export BAKE_APPLY_LOG="patcher-apply.log"; fi
export BAKE_BAKING_MODE="$BAKING_MODE"
export BAKE_BAKED_MODS_DLL="$BAKED_MODS_REL"
export BAKE_BOOTSTRAP_ENABLED="$BOOTSTRAP_ENABLED"
export BAKE_BOOTSTRAP_ENTRY_TYPE="$BOOTSTRAP_ENTRY_TYPE"
export BAKE_BOOTSTRAP_ENTRY_POINT="$BOOTSTRAP_ENTRY_POINT"
export BAKE_BOOTSTRAP_DEFAULT_ASSEMBLY="$BOOTSTRAP_DEFAULT_ASSEMBLY"
export BAKE_BOOTSTRAP_ENTRY_SOURCE_REL="$BOOTSTRAP_ENTRY_SOURCE_REL"
export BAKE_BOOTSTRAP_HOST_SOURCES="$BOOTSTRAP_HOST_SOURCES_CSV"
export BAKE_SMAPI_INTERNAL_STATUS="$SMAPI_INTERNAL_STATUS"
export BAKE_SMAPI_INTERNAL_CONFIG_SOURCE="$SMAPI_INTERNAL_CONFIG_SOURCE"
export BAKE_SMAPI_INTERNAL_I18N_SOURCE="$SMAPI_INTERNAL_I18N_SOURCE"
SMAPI_INTERNAL_TSV_TMP="$OUTPUT_DIR/.stage_bake-smapi-internal.tsv"
: > "$SMAPI_INTERNAL_TSV_TMP"
for _row in "${SMAPI_INTERNAL_TSV_LINES[@]}"; do printf '%s\n' "$_row" >> "$SMAPI_INTERNAL_TSV_TMP"; done
export BAKE_SMAPI_INTERNAL_TSV="$SMAPI_INTERNAL_TSV_TMP"
export BAKE_HARMONY_FOUND="0"
export BAKE_HARMONY_INCLUDED="$HARMONY_AOT_INCLUDED"
export BAKE_HARMONY_PATH=""
export BAKE_HARMONY_BUILT="$HARMONY_BUILT"
export BAKE_HARMONY_SOURCE="$HARMONY_SOURCE"
if [[ -n "$HARMONY_DLL" ]]; then
    export BAKE_HARMONY_FOUND="1"
    export BAKE_HARMONY_PATH="$HARMONY_DLL"
fi
export BAKE_AOT_TSV="$AOT_TSV_TMP"
export BAKE_AOT_SKIPPED_TSV="$AOT_SKIPPED_TMP"
export BAKE_AOT_MISSING_TSV="$AOT_MISSING_TMP"
export BAKE_AOT_DIR_REL="aot-inputs"
export BAKE_AOT_MODE="full"
if (( MINIMAL_AOT_INPUTS )); then
    export BAKE_AOT_MODE="minimal"
fi
export BAKE_AOT_EXCLUDED_OPTIONAL=""
for _dep in "${AOT_EXCLUDED_OPTIONAL[@]}"; do
    if [[ -z "$BAKE_AOT_EXCLUDED_OPTIONAL" ]]; then
        BAKE_AOT_EXCLUDED_OPTIONAL="$_dep"
    else
        BAKE_AOT_EXCLUDED_OPTIONAL="$BAKE_AOT_EXCLUDED_OPTIONAL"$'\n'"$_dep"
    fi
done
export BAKE_AOT_EXCLUDED_OPTIONAL
export BAKE_GAMEPATCHER_CLI="${RESOLVED_GAMEPATCHER:-}"
export BAKE_NS_PATCH_MODE="$NEWTONSOFT_PATCH_MODE"
export BAKE_NS_PATCH_STATUS="$NEWTONSOFT_PATCH_STATUS"
export BAKE_NS_PATCH_REASON="$NEWTONSOFT_PATCH_REASON"
export BAKE_NS_PATCH_INPUT_SHA="$NEWTONSOFT_PATCH_INPUT_SHA"
export BAKE_NS_PATCH_OUTPUT_SHA="$NEWTONSOFT_PATCH_OUTPUT_SHA"
export BAKE_NS_PATCH_OUTPUT_BYTES="$NEWTONSOFT_PATCH_OUTPUT_BYTES"
export BAKE_NS_PATCH_VERIFIED="$NEWTONSOFT_PATCH_VERIFIED"
export BAKE_NS_PATCH_PASS="$NEWTONSOFT_JSON_PASS"
export BAKE_MODCONTENT_PATCH_MODE="$MODCONTENT_PATCH_MODE"
export BAKE_MODCONTENT_PATCH_STATUS="$MODCONTENT_PATCH_STATUS"
export BAKE_MODCONTENT_PATCH_REASON="$MODCONTENT_PATCH_REASON"
export BAKE_MODCONTENT_PATCH_INPUT_SHA="$MODCONTENT_PATCH_INPUT_SHA"
export BAKE_MODCONTENT_PATCH_OUTPUT_SHA="$MODCONTENT_PATCH_OUTPUT_SHA"
export BAKE_MODCONTENT_PATCH_OUTPUT_BYTES="$MODCONTENT_PATCH_OUTPUT_BYTES"
export BAKE_MODCONTENT_PATCH_VERIFIED="$MODCONTENT_PATCH_VERIFIED"
export BAKE_MODCONTENT_PATCH_PASS="$MODCONTENT_PATCH_PASS"
export BAKE_MODCONTENT_HELPER_PATH="${MOD_CONTENT_IMAGES_DLL:-}"
export BAKE_MODS_JSON="$OUTPUT_DIR/mods.json"

log "Writing $OUTPUT_DIR/bake.json"
# Dump the exported BAKE_* variables with bash's own env (NUL-separated) instead of relying on the
# python3 process inheriting them: on Windows Git Bash, a python3 from another MSYS2 tree (for
# example DevKitPro's) can start with a stripped environment, which silently produced an
# all-default bake.json (schema "", modCount 0). The writer reads the dump first.
BAKE_ENV_DUMP="$OUTPUT_DIR/.stage_bake-env.dump"
env -0 > "$BAKE_ENV_DUMP"
python3 - "$OUTPUT_DIR/bake.json.tmp" "$BAKE_ENV_DUMP" <<'PY'
import datetime
import hashlib
import json
import os
import sys


def load_env_dump(path):
    values = {}
    if not path or not os.path.isfile(path):
        return values
    try:
        with open(path, "rb") as handle:
            data = handle.read()
    except OSError:
        return values
    for chunk in data.split(b"\0"):
        if b"=" not in chunk:
            continue
        key, value = chunk.split(b"=", 1)
        values[key.decode("utf-8", "replace")] = value.decode("utf-8", "replace")
    return values


ENV_DUMP = load_env_dump(sys.argv[2] if len(sys.argv) > 2 else "")


def env(key, default=""):
    value = ENV_DUMP.get(key)
    if value is None:
        value = os.environ.get(key)
    return default if value is None else value


def opt(value):
    return None if value in (None, "", "-") else value


def as_int(value, default=0):
    try:
        return int(str(value))
    except (TypeError, ValueError):
        return default


def load_json(path):
    if not path or not os.path.isfile(path):
        return None
    try:
        with open(path, "r", encoding="utf-8-sig") as handle:
            return json.load(handle)
    except Exception:  # noqa: BLE001
        return None


def sha256_file(path):
    digest = hashlib.sha256()
    try:
        with open(path, "rb") as handle:
            for chunk in iter(lambda: handle.read(1024 * 1024), b""):
                digest.update(chunk)
    except OSError:
        return ""
    return digest.hexdigest()


out_dir = env("BAKE_OUTPUT_DIR")
mods_dir = env("BAKE_MODS_DIR")
game_dir = env("BAKE_GAME_DIR")
aot_game_dir = env("BAKE_AOT_GAME_DIR")
patched_game_dir = env("BAKE_PATCHED_GAME_DIR")
smapi_dir = env("BAKE_SMAPI_DIR")
smapi_dll = env("BAKE_SMAPI_DLL")
monogame_override = env("BAKE_MONOGAME_DLL")

discovery = load_json(env("BAKE_MODS_JSON")) or {}
baked_manifest = load_json(os.path.join(out_dir, "catalog", "baked-catalog.json"))
baking_result = load_json(os.path.join(out_dir, "baking-result.json"))
apply_report = load_json(os.path.join(out_dir, "patch-application-report.json"))

baked_by_id = {}
baked_mods = []
if isinstance(baked_manifest, dict):
    baked_mods = baked_manifest.get("mods") or []
    if isinstance(baked_mods, list):
        for item in baked_mods:
            if isinstance(item, dict):
                baked_by_id[str(item.get("uniqueId") or "").strip().lower()] = item

mods = []
for record in discovery.get("mods") or []:
    if not isinstance(record, dict):
        continue
    entry = {
        "uniqueId": record.get("uniqueId") or "",
        "name": record.get("name") or "",
        "version": record.get("version") or "",
        "author": record.get("author") or "",
        "directory": record.get("directory") or "",
        "manifest": record.get("manifest") or "",
        "entryDll": opt(record.get("entryDll")),
        "entryDllPath": opt(record.get("entryDllPath")),
        "isContentPack": bool(record.get("isContentPack")),
        "contentPackFor": opt(record.get("contentPackFor")),
        "error": opt(record.get("error")),
        "dlls": [],
    }
    if entry["entryDllPath"] and os.path.isfile(entry["entryDllPath"]):
        entry["entryDllBytes"] = os.path.getsize(entry["entryDllPath"])
        entry["entryDllSha256"] = sha256_file(entry["entryDllPath"])
    else:
        entry["entryDllBytes"] = None
        entry["entryDllSha256"] = None
    for dll in record.get("dlls") or []:
        if not isinstance(dll, dict):
            continue
        path = dll.get("path") or ""
        exists = bool(path) and os.path.isfile(path)
        entry["dlls"].append({
            "name": dll.get("name") or (os.path.basename(path) if path else ""),
            "path": path,
            "kind": dll.get("kind") or "",
            "bytes": os.path.getsize(path) if exists else None,
            "sha256": sha256_file(path) if exists else None,
        })
    baked = baked_by_id.get(str(entry["uniqueId"]).strip().lower())
    if baked:
        entry["baked"] = True
        entry["hostDirectory"] = baked.get("hostDirectory")
        entry["entryType"] = baked.get("entryType")
        entry["assemblyName"] = baked.get("assemblyName")
        entry["bakedHash"] = baked.get("hash")
    mods.append(entry)

mod_count = len(mods)
assembly_mod_count = sum(1 for m in mods if not m["isContentPack"])
content_pack_count = mod_count - assembly_mod_count
mod_dll_count = len(discovery.get("dlls") or [])

# patcher plan
plan = {
    "source": env("BAKE_PLAN_SOURCE"),
    "derivedFromApply": env("BAKE_PLAN_DERIVED_FROM_APPLY") == "1",
    "path": "patch-plan.json",
    "providedPath": opt(env("BAKE_PLAN_PROVIDED_PATH")),
    "fullPath": opt(env("BAKE_PLAN_FULL")),
    "log": opt(env("BAKE_PLAN_LOG")),
    "attributePatchCount": as_int(env("BAKE_PLAN_ENTRIES")),
    "appliedCount": as_int(env("BAKE_PLAN_APPLIED")),
    "skippedCount": as_int(env("BAKE_PLAN_SKIPPED")),
    "unsupportedCount": as_int(env("BAKE_PLAN_UNSUPPORTED")),
    "supportedNonDynamicCount": as_int(env("BAKE_PLAN_SUPPORTED")),
    "transpilerCount": as_int(env("BAKE_PLAN_TRANSPILERS")),
    "transpilersAppliedCount": as_int(env("BAKE_PLAN_TRANSPILERS_APPLIED")),
    "transpilersMode": env("BAKE_TRANSPILERS_MODE") or "disabled",
    "transpilerHost": opt(env("BAKE_TRANSPILER_HOST")),
    "transpilerDisabledReason": opt(env("BAKE_TRANSPILER_DISABLED_REASON")),
    "dynamicCallCount": as_int(env("BAKE_PLAN_DYNAMIC")),
}

# patch application
written = []
if isinstance(apply_report, dict):
    for item in apply_report.get("targetAssembliesWritten") or []:
        written.append(os.path.basename(str(item).replace("\\", "/")))
patch_application = {
    "mode": env("BAKE_APPLY_MODE"),
    "reason": env("BAKE_APPLY_REASON"),
    "ran": env("BAKE_APPLY_RAN") == "1",
    "applicablePatches": as_int(env("BAKE_PLAN_SUPPORTED")),
    "command": (
        "StardewMAPI.Nx.Patcher.Cli apply --mod <mod dlls> --target-dir <game-dir> --output-dir <output-dir>/patched-game --report <output-dir>/patch-application-report.json --mods-dir <mods-dir>"
        + (" --plan-out <output-dir>/patch-plan.json --full-plan-out <output-dir>/patch-plan-full.json" if env("BAKE_PLAN_DERIVED_FROM_APPLY") == "1" else "")
        + (" --transpilers --transpiler-host <transpiler-host> --probe-dir <smapi-dir>" if env("BAKE_TRANSPILERS_MODE") == "enabled" else "")
    ) if env("BAKE_APPLY_RAN") == "1" else None,
    "targetDir": game_dir,
    "outputDir": "patched-game",
    "report": "patch-application-report.json" if os.path.isfile(os.path.join(out_dir, "patch-application-report.json")) else None,
    "log": opt(env("BAKE_APPLY_LOG")),
    "patchedGameDiffers": env("BAKE_PATCHED_GAME_DIFFERS") == "1",
    "reusedFromPatchStage": env("BAKE_APPLY_MODE") == "reused-patch-stage",
    "applied": as_int(env("BAKE_APPLY_APPLIED")) if (env("BAKE_APPLY_RAN") == "1" or env("BAKE_APPLY_MODE") == "reused-patch-stage") else None,
    "skipped": as_int(env("BAKE_APPLY_SKIPPED")) if (env("BAKE_APPLY_RAN") == "1" or env("BAKE_APPLY_MODE") == "reused-patch-stage") else None,
    "unsupported": as_int(env("BAKE_APPLY_UNSUPPORTED")) if (env("BAKE_APPLY_RAN") == "1" or env("BAKE_APPLY_MODE") == "reused-patch-stage") else None,
    "dynamicCalls": as_int(env("BAKE_APPLY_DYNAMIC")) if (env("BAKE_APPLY_RAN") == "1" or env("BAKE_APPLY_MODE") == "reused-patch-stage") else None,
    "transpilersApplied": as_int(env("BAKE_PLAN_TRANSPILERS_APPLIED")) if env("BAKE_APPLY_MODE") == "reused-patch-stage" else None,
    "targetAssembliesWritten": written if (env("BAKE_APPLY_RAN") == "1" or env("BAKE_APPLY_MODE") == "reused-patch-stage") else [],
}

# patched game summary
patched_dll_count = 0
patched_bytes = 0
if os.path.isdir(patched_game_dir):
    for root, dirs, names in os.walk(patched_game_dir):
        for name in names:
            if name.lower().endswith(".dll"):
                patched_dll_count += 1
                try:
                    patched_bytes += os.path.getsize(os.path.join(root, name))
                except OSError:
                    pass

# baking
catalog_dir = os.path.join(out_dir, "catalog")
catalog_source = os.path.join(catalog_dir, "BakedModCatalog.g.cs")
proxy_source = os.path.join(catalog_dir, "GeneratedApiProxies.g.cs")
proxy_report = os.path.join(catalog_dir, "api-proxies.json")
csproj = os.path.join(catalog_dir, "BakedMods.csproj")
baked_dll_rel = opt(env("BAKE_BAKED_MODS_DLL"))
baked_dll_abs = os.path.join(out_dir, baked_dll_rel.replace("/", os.sep)) if baked_dll_rel else None
api_proxies = None
if isinstance(baked_manifest, dict) and isinstance(baked_manifest.get("apiProxies"), dict):
    ap = baked_manifest["apiProxies"]
    interfaces = ap.get("interfaces") if isinstance(ap.get("interfaces"), list) else []
    api_proxies = {
        "interfaces": len(interfaces),
        "requests": as_int(ap.get("requestCount")),
        "sourceFile": ap.get("sourceFile"),
        "reportFile": ap.get("reportFile"),
        "namespace": ap.get("namespace"),
        "registryClass": ap.get("registryClass"),
        "sourceHash": ap.get("sourceHash"),
    }
diagnostics = []
if isinstance(baking_result, dict):
    for item in baking_result.get("diagnostics") or []:
        if isinstance(item, dict):
            diagnostics.append({
                "severity": item.get("severity"),
                "code": item.get("code"),
                "message": item.get("message"),
                "modId": item.get("modId"),
            })
compile_result = None
if isinstance(baking_result, dict) and isinstance(baking_result.get("compile"), dict):
    comp = baking_result["compile"]
    compile_result = {
        "requested": True,
        "success": bool(comp.get("success")),
        "exitCode": as_int(comp.get("exitCode")),
        "assemblyPath": baked_dll_rel,
    }
elif env("BAKE_BAKING_MODE") == "generate-only":
    compile_result = {"requested": False, "success": None, "exitCode": None, "assemblyPath": None}
baking = {
    "mode": env("BAKE_BAKING_MODE"),
    "cli": env("BAKE_BAKING_CLI"),
    "log": "baking.log",
    "resultFile": "baking-result.json",
    "success": bool(baking_result.get("success")) if isinstance(baking_result, dict) else False,
    "exitCode": 0,
    "catalogDir": "catalog",
    "catalogManifest": "catalog/baked-catalog.json" if os.path.isfile(os.path.join(catalog_dir, "baked-catalog.json")) else None,
    "catalogSource": "catalog/BakedModCatalog.g.cs" if os.path.isfile(catalog_source) else None,
    "apiProxySource": "catalog/GeneratedApiProxies.g.cs" if os.path.isfile(proxy_source) else None,
    "apiProxyReport": "catalog/api-proxies.json" if os.path.isfile(proxy_report) else None,
    "project": "catalog/BakedMods.csproj" if os.path.isfile(csproj) else None,
    "assembly": baked_dll_rel,
    "assemblyBytes": os.path.getsize(baked_dll_abs) if baked_dll_abs and os.path.isfile(baked_dll_abs) else None,
    "assemblySha256": sha256_file(baked_dll_abs) if baked_dll_abs and os.path.isfile(baked_dll_abs) else None,
    "mods": len(baked_mods) if isinstance(baked_mods, list) else 0,
    "assemblyMods": sum(1 for m in (baked_mods or []) if isinstance(m, dict) and not m.get("isContentPack")),
    "contentPacks": sum(1 for m in (baked_mods or []) if isinstance(m, dict) and m.get("isContentPack")),
    "proxies": api_proxies,
    "compile": compile_result,
    "filesWritten": baking_result.get("filesWritten") if isinstance(baking_result, dict) else None,
    "diagnostics": diagnostics,
}

# aot inputs
aot_files = []
def read_tsv(path, sep):
    rows = []
    if not path or not os.path.isfile(path):
        return rows
    with open(path, "r", encoding="utf-8") as handle:
        for line in handle:
            line = line.rstrip("\n").rstrip("\r")
            if line:
                rows.append(line.split(sep))
    return rows

for parts in read_tsv(env("BAKE_AOT_TSV"), "\x1f"):
    if len(parts) < 6:
        continue
    name, role, source_kind, source_path, size, sha = parts[:6]
    aot_files.append({
        "name": name,
        "path": "aot-inputs/" + name,
        "role": role,
        "sourceKind": source_kind,
        "source": source_path,
        "bytes": as_int(size),
        "sha256": sha,
    })
skipped = {"duplicates": [], "gameDuplicates": [], "nonManaged": []}
for parts in read_tsv(env("BAKE_AOT_SKIPPED_TSV"), "\x1f"):
    if len(parts) < 3:
        continue
    name, reason, path = parts[:3]
    entry = {"name": name, "source": path}
    if reason == "duplicate":
        skipped["duplicates"].append(entry)
    elif reason == "gameDuplicate":
        skipped["gameDuplicates"].append(entry)
    elif reason == "nonManaged":
        skipped["nonManaged"].append(entry)
missing_inputs = []
for parts in read_tsv(env("BAKE_AOT_MISSING_TSV"), "\x1f"):
    if len(parts) < 3:
        continue
    missing_inputs.append({"name": parts[0], "role": parts[1], "source": parts[2]})
aot_inputs = {
    "dir": env("BAKE_AOT_DIR_REL"),
    "mode": env("BAKE_AOT_MODE", "full"),
    "count": len(aot_files),
    "totalBytes": sum(item["bytes"] for item in aot_files),
    "files": aot_files,
    "skipped": skipped,
    "missing": missing_inputs,
    "excludedOptional": [item for item in env("BAKE_AOT_EXCLUDED_OPTIONAL").splitlines() if item],
    "harmony": {
        "found": env("BAKE_HARMONY_FOUND") == "1",
        "included": env("BAKE_HARMONY_INCLUDED") == "1",
        "path": opt(env("BAKE_HARMONY_PATH")),
        "built": env("BAKE_HARMONY_BUILT") == "1",
        "source": env("BAKE_HARMONY_SOURCE"),
    },
}

# Newtonsoft dynamic-delegate patch applied to aot-inputs/Newtonsoft.Json.dll
ns_patch_report_path = os.path.join(out_dir, "newtonsoft-patch.json")
ns_patch_log_path = os.path.join(out_dir, "newtonsoft-patch.log")
newtonsoft_patch = {
    "pass": env("BAKE_NS_PATCH_PASS"),
    "mode": env("BAKE_NS_PATCH_MODE", "disabled"),
    "status": opt(env("BAKE_NS_PATCH_STATUS")),
    "reason": opt(env("BAKE_NS_PATCH_REASON")),
    "gamePatcherCli": opt(env("BAKE_GAMEPATCHER_CLI")),
    "inputSha256": opt(env("BAKE_NS_PATCH_INPUT_SHA")),
    "outputSha256": opt(env("BAKE_NS_PATCH_OUTPUT_SHA")),
    "outputBytes": as_int(env("BAKE_NS_PATCH_OUTPUT_BYTES"), None) if env("BAKE_NS_PATCH_OUTPUT_BYTES") else None,
    "verified": (env("BAKE_NS_PATCH_VERIFIED") == "1") if env("BAKE_NS_PATCH_VERIFIED") else None,
    "report": "newtonsoft-patch.json" if os.path.isfile(ns_patch_report_path) else None,
    "log": "newtonsoft-patch.log" if os.path.isfile(ns_patch_log_path) else None,
}

# Managed mod-content PNG decoder patch applied to aot-inputs/StardewModdingAPI.dll
mc_patch_report_path = os.path.join(out_dir, "modcontent-patch.json")
mc_patch_log_path = os.path.join(out_dir, "modcontent-patch.log")
modcontent_patch = {
    "pass": env("BAKE_MODCONTENT_PATCH_PASS"),
    "mode": env("BAKE_MODCONTENT_PATCH_MODE", "disabled"),
    "status": opt(env("BAKE_MODCONTENT_PATCH_STATUS")),
    "reason": opt(env("BAKE_MODCONTENT_PATCH_REASON")),
    "helper": opt(env("BAKE_MODCONTENT_HELPER_PATH")),
    "gamePatcherCli": opt(env("BAKE_GAMEPATCHER_CLI")),
    "inputSha256": opt(env("BAKE_MODCONTENT_PATCH_INPUT_SHA")),
    "outputSha256": opt(env("BAKE_MODCONTENT_PATCH_OUTPUT_SHA")),
    "outputBytes": as_int(env("BAKE_MODCONTENT_PATCH_OUTPUT_BYTES"), None) if env("BAKE_MODCONTENT_PATCH_OUTPUT_BYTES") else None,
    "verified": (env("BAKE_MODCONTENT_PATCH_VERIFIED") == "1") if env("BAKE_MODCONTENT_PATCH_VERIFIED") else None,
    "report": "modcontent-patch.json" if os.path.isfile(mc_patch_report_path) else None,
    "log": "modcontent-patch.log" if os.path.isfile(mc_patch_log_path) else None,
}

# bootstrap
bootstrap_enabled = env("BAKE_BOOTSTRAP_ENABLED") == "1"
bootstrap_host_sources = [item for item in env("BAKE_BOOTSTRAP_HOST_SOURCES").split(",") if item]
smapi_internal_entries = []
for parts in read_tsv(env("BAKE_SMAPI_INTERNAL_TSV"), "\x1f"):
    if len(parts) < 4:
        continue
    rel_name, size, sha, source_path = parts[:4]
    smapi_internal_entries.append({
        "path": "smapi-internal/" + rel_name,
        "bytes": as_int(size),
        "sha256": sha,
        "source": source_path,
    })
smapi_internal_exists = os.path.isdir(os.path.join(out_dir, "smapi-internal"))
bootstrap = {
    "enabled": bootstrap_enabled,
    "entryType": opt(env("BAKE_BOOTSTRAP_ENTRY_TYPE")),
    "entryPoint": opt(env("BAKE_BOOTSTRAP_ENTRY_POINT")),
    "defaultAssembly": opt(env("BAKE_BOOTSTRAP_DEFAULT_ASSEMBLY")),
    "entrySource": opt(env("BAKE_BOOTSTRAP_ENTRY_SOURCE_REL")),
    "hostSources": ["catalog/" + name for name in bootstrap_host_sources],
    "assembly": baked_dll_rel,
    "aotInput": ("aot-inputs/" + os.path.basename(baked_dll_rel.replace("\\", "/"))) if baked_dll_rel else None,
    "smapiInternal": {
        "dir": "smapi-internal" if smapi_internal_exists else None,
        "hostPath": "/switch/StardewMAPI-nx/smapi-internal",
        "status": env("BAKE_SMAPI_INTERNAL_STATUS", "missing"),
        "configSource": opt(env("BAKE_SMAPI_INTERNAL_CONFIG_SOURCE")),
        "i18nSource": opt(env("BAKE_SMAPI_INTERNAL_I18N_SOURCE")),
        "fileCount": len(smapi_internal_entries),
        "files": smapi_internal_entries,
    },
    "linkEnv": {
        "DEFAULT_ASSEMBLY": opt(env("BAKE_BOOTSTRAP_DEFAULT_ASSEMBLY")),
    } if bootstrap_enabled else None,
}

# output files with sha256 (aot-inputs and patched-game are summarized separately)
files = []
for root, dirs, names in os.walk(out_dir):
    dirs.sort()
    for name in sorted(names):
        full = os.path.join(root, name)
        rel = os.path.relpath(full, out_dir).replace("\\", "/")
        if rel.startswith("aot-inputs/") or rel.startswith("patched-game/"):
            continue
        if rel.startswith("catalog/obj/"):
            continue
        if rel.startswith("catalog/bin/"):
            if not rel.endswith("/BakedMods.dll") and rel != "BakedMods.dll":
                continue
        if rel in ("bake.json", "bake.json.tmp") or rel.startswith("."):
            continue
        files.append({
            "path": rel,
            "bytes": os.path.getsize(full),
            "sha256": sha256_file(full),
        })
files.sort(key=lambda item: item["path"])

smapi_info = {
    "dir": smapi_dir,
    "dll": smapi_dll,
    "dllBytes": os.path.getsize(smapi_dll) if os.path.isfile(smapi_dll) else None,
    "dllSha256": sha256_file(smapi_dll) if os.path.isfile(smapi_dll) else None,
}
monogame_info = None
if monogame_override:
    monogame_info = {
        "mode": "explicit",
        "path": monogame_override,
        "bytes": os.path.getsize(monogame_override) if os.path.isfile(monogame_override) else None,
        "sha256": sha256_file(monogame_override) if os.path.isfile(monogame_override) else None,
    }
else:
    default_monogame = os.path.join(aot_game_dir, "MonoGame.Framework.dll")
    if os.path.isfile(default_monogame):
        monogame_info = {
            "mode": "game-dir",
            "path": default_monogame,
            "bytes": os.path.getsize(default_monogame),
            "sha256": sha256_file(default_monogame),
        }

# SaveSerialization.dll (--json-saves): staged in the game managed set by stage_patch.sh, not in aot-inputs;
# recorded here so downstream tests and the build report can see whether the JSON save serializer is part of AOT.
save_serialization = {"present": False}
for _ss_dir, _ss_mode in ((patched_game_dir, "patched-game"), (aot_game_dir, "aot-game-dir"), (game_dir, "game-dir")):
    if _ss_dir and os.path.isfile(os.path.join(_ss_dir, "SaveSerialization.dll")):
        _ss_path = os.path.join(_ss_dir, "SaveSerialization.dll")
        save_serialization = {
            "present": True,
            "mode": _ss_mode,
            "source": _ss_mode,
            "path": ("patched-game/SaveSerialization.dll" if _ss_mode == "patched-game" else _ss_path),
            "bytes": os.path.getsize(_ss_path),
            "sha256": sha256_file(_ss_path),
            "aotInput": False,
        }
        break

notes = [
    "Mods are baked by stardewmapi-nx-baking into catalog/ (BakedModCatalog.g.cs, GeneratedApiProxies.g.cs, BakedModBootstrap.g.cs, SwitchHostPaths.cs, SwitchPlatformHost.cs, SwitchHostBootstrap.cs, BakedMods.csproj, baked-catalog.json, BakedMods.dll); BakedMods.dll references the no-JIT StardewModdingAPI 4.5.2 host.",
    "BakedMods.dll is an executable bootstrap (OutputType Exe): its entry point BakedModBootstrap.Main calls StardewMAPI.Nx.Host.SwitchHostBootstrap.Run, which builds the Switch IPlatformHost (sdmc:/switch/StardewMAPI-nx, Content, smapi-internal, home/.local/share/StardewValley, logs, Mods, Saves; WriteToConsole=false, LogSink=console) and calls StardewModdingAPI.Hosting.EmbeddedEntry.Run(host, catalog). Link with DEFAULT_ASSEMBLY=%s so mono_jit_exec runs the bootstrap instead of Stardew Valley.dll's Program.Main." % (env("BAKE_BOOTSTRAP_DEFAULT_ASSEMBLY") or "/BakedMods.dll"),
    "smapi-internal/ holds SMAPI's internal files (config.json, metadata.json, blacklist.json, i18n/*.json) to copy to /switch/StardewMAPI-nx/smapi-internal (sdmc:/switch/StardewMAPI-nx/smapi-internal on the SD card; an NSP embeds them at romfs:/smapi-internal and the launcher mirrors them to SD); without config.json SMAPI uses SConfig.CreateNoJitDefaults(), and without i18n/ SMAPI logs a core-translation warning at startup.",
    ("Patcher plan/apply covers static attribute prefix/postfix/finalizer patches and offline [HarmonyTranspiler] execution (%s applied of %s transpiler entries; host: %s); dynamic Harmony calls and unsupported patch shapes stay recorded in patch-plan.json as skipped/unsupported." % (env("BAKE_PLAN_TRANSPILERS_APPLIED"), env("BAKE_PLAN_TRANSPILERS"), env("BAKE_TRANSPILER_HOST"))) if env("BAKE_TRANSPILERS_MODE") == "enabled" else
     ("Patcher plan/apply covers static attribute prefix/postfix/finalizer patches only; transpilers stay unsupported (offline transpilers disabled%s) and dynamic Harmony calls and unsupported patch shapes stay recorded in patch-plan.json as skipped/unsupported." % (": " + env("BAKE_TRANSPILER_DISABLED_REASON") if env("BAKE_TRANSPILER_DISABLED_REASON") else " (--no-transpilers)")),
    ("patch-plan.json was re-derived from patch-application-report.json after Patcher apply: applied entries carry status applied, owner = mod manifest UniqueID and reflection-style type names (Outer+Inner), so the embedded HarmonyPlanRegistry reports AlreadyApplied for them." if env("BAKE_PLAN_DERIVED_FROM_APPLY") == "1" else
     ("patch-plan.json is scan-only (Patcher apply did not run for a generated plan): its entries stay skipped, so the embedded HarmonyPlanRegistry reports Skipped/NotPlanned rather than AlreadyApplied." if env("BAKE_PLAN_SOURCE") == "generated" else
      ("patch-plan.json is the provided --patch-plan copy; Patcher apply outcomes are recorded only in patch-application-report.json." if env("BAKE_PLAN_SOURCE") == "provided" else "patch-plan.json is the empty plan (no mod DLLs discovered)."))),
    "aot-inputs/ holds the extra managed assemblies for scripts/stage_aot.sh --extra-assemblies-dir (BakedMods.dll with the baked catalog and executable bootstrap, no-JIT SMAPI + runtime dependency closure, 0Harmony facade when available and the managed mod DLLs); game assemblies are not copied (aotGameDir provides them).",
    "Mod data files (manifest.json, assets/, i18n/) are not copied by this stage; BakedModCatalog DirectoryPath values point at host POSIX paths (default /switch/StardewMAPI-nx/Mods/<folder>, i.e. sdmc:/switch/StardewMAPI-nx/Mods/<folder> on the SD card) that packaging must populate.",
]
if save_serialization.get("present"):
    notes.append("SaveSerialization.dll (generated typed-JSON save serializer, --json-saves) is present in the game managed set (%s: %s bytes, sha256 %s); it is a game root assembly for stage_aot.sh (--game-dir), not an aot-inputs entry." % (save_serialization.get("mode"), save_serialization.get("bytes"), save_serialization.get("sha256")))
if env("BAKE_PATCHED_GAME_DIFFERS") == "1":
    notes.append("Patch application modified game assemblies: aotGameDir is the complete patched copy under patched-game/; pass it to stage_aot.sh as --game-dir/--assemblies-dir.")
elif env("BAKE_APPLY_MODE") == "reused-patch-stage":
    notes.append("Patch application was reused from stage_patch.sh: %s; the patch-stage plan/apply report (patch-plan.json, patch-plan-full.json, patch-application-report.json) were copied into the bake output and Patcher apply was not re-run (avoids applying every patch twice), so aotGameDir equals gameDir and patched-game/ is a passthrough copy of the already-patched game managed set." % env("BAKE_APPLY_REASON"))
else:
    notes.append("Patch application passthrough: aotGameDir equals gameDir; patched-game/ is a complete passthrough copy of the game managed set.")
if env("BAKE_HARMONY_FOUND") != "1":
    notes.append("0Harmony facade DLL was not found; build it with `dotnet build external/Switch-Smapi/upstream/SMAPI/src/0Harmony/0Harmony.csproj -c Release` (or pass --build-harmony) before AOT for Harmony-using mods.")
if env("BAKE_SMAPI_PATCHED_DLL"):
    notes.append("aot-inputs/StardewModdingAPI.dll (and any other patched SMAPI assembly in <patch>/smapi-patched) comes from the patch-stage mod-patcher target output (%s, sha256 %s): offline Harmony patches whose target assembly is StardewModdingAPI (for example StardewUI's ModContentManager.HandleUnknownFileType patch) are applied in the staged SMAPI assembly." % (
        env("BAKE_SMAPI_PATCHED_DLL"), env("BAKE_SMAPI_PATCHED_SHA") or "?"))
elif env("BAKE_HARMONY_INCLUDED") != "1":
    notes.append("0Harmony facade DLL was found but not included in aot-inputs: no mod assembly references 0Harmony/HarmonyLib (the facade is a reference library kept only for Harmony-using mods; LLVM AOT cannot emit valid GNU-as symbols for an assembly name starting with a digit).")
if env("BAKE_BAKING_MODE") == "generate-only":
    notes.append("Baking ran with --no-compile: BakedMods.dll (the executable bootstrap entry assembly) was not built and is absent from aot-inputs/.")
if env("BAKE_AOT_MODE") == "minimal":
    notes.append("aot-inputs mode is minimal (--minimal-aot-inputs): optional SMAPI dependencies excluded from aot-inputs: %s. Use with scripts/stage_aot.sh --extra-library-trim to fit the CALL26 .text budget (see docs/research/mods-link-budget.md)." % (", ".join(item for item in env("BAKE_AOT_EXCLUDED_OPTIONAL").splitlines() if item) or "(none present)"))
if env("BAKE_NS_PATCH_MODE") == "applied":
    notes.append("aot-inputs/Newtonsoft.Json.dll is patched with GamePatcher pass %s (verified output, SHA-256 %s): JSON serialization always uses LateBoundReflectionDelegateFactory/ReflectionValueProvider and does not depend on RuntimeFeature.IsDynamicCodeCompiled." % (env("BAKE_NS_PATCH_PASS"), env("BAKE_NS_PATCH_OUTPUT_SHA")))
elif env("BAKE_NS_PATCH_MODE") == "skipped":
    notes.append("aot-inputs/Newtonsoft.Json.dll was left unpatched: %s. Apply GamePatcher pass %s before AOT if the runtime-flag dependency must not be relied on." % (env("BAKE_NS_PATCH_REASON") or "unknown reason", env("BAKE_NS_PATCH_PASS")))
elif env("BAKE_NS_PATCH_MODE") == "disabled":
    notes.append("aot-inputs/Newtonsoft.Json.dll was left unpatched (--no-patch-newtonsoft).")
elif env("BAKE_MODCONTENT_PATCH_MODE") == "applied":
    notes.append("aot-inputs/StardewModdingAPI.dll is patched with GamePatcher passes %s + %s (verified output, SHA-256 %s): ModContentManager.LoadRawImageData decodes PNG mod content (IModContentHelper.Load<Texture2D>/<IRawTextureData>) through the managed StardewMAPI.Nx.ModContent.dll helper staged in aot-inputs, without SkiaSharp/libSkiaSharp; ModContentManager.TryGetTilesheetAssetName probes tilesheet existence with GameContentManager.DoesAssetExist<Texture2D> instead of LoadLocalized<Texture2D> (no eager tilesheet decode/upload for mod maps; kill switch STARDEWMAPI_SMAPI_LAZY_TILESHEETS=0). Pass the helper and StardewModdingAPI.dll to stage_aot (--extra-assemblies-dir aot-inputs); with --extra-library-trim the helper is listed in scripts/aot-trim/mod-extras-library.txt and kept by reachability." % (env("BAKE_MODCONTENT_PATCH_PASS"), env("BAKE_SMAPI_TILESHEET_PATCH_PASS", "smapi-lazy-tilesheet-probe"), env("BAKE_MODCONTENT_PATCH_OUTPUT_SHA")))
elif env("BAKE_MODCONTENT_PATCH_MODE") == "skipped":
    notes.append("aot-inputs/StardewModdingAPI.dll was left unpatched: %s. Build src/StardewMAPI.Nx.ModContent and rebuild the bake stage so GamePatcher pass %s can wire the managed PNG decoder; otherwise mod PNG content calls stubbed libSkiaSharp at runtime." % (env("BAKE_MODCONTENT_PATCH_REASON") or "unknown reason", env("BAKE_MODCONTENT_PATCH_PASS")))
if env("BAKE_SMAPI_INTERNAL_STATUS") != "staged":
    notes.append("smapi-internal staging is '%s': copy smapi-internal/ to sdmc:/switch/StardewMAPI-nx/smapi-internal; missing config.json falls back to no-JIT defaults, missing i18n logs a warning." % env("BAKE_SMAPI_INTERNAL_STATUS", "missing"))

manifest = {
    "schema": env("BAKE_SCHEMA"),
    "status": env("BAKE_STATUS"),
    "generatedAt": datetime.datetime.now(datetime.timezone.utc).replace(microsecond=0).isoformat().replace("+00:00", "Z"),
    "version": env("BAKE_VERSION_VALUE"),
    "stageVersion": env("BAKE_STAGE_VERSION"),
    "workdir": env("BAKE_WORKDIR"),
    "outputDir": out_dir,
    "prepareDir": env("BAKE_PREPARE_DIR"),
    "patchDir": env("BAKE_PATCH_DIR"),
    "modsDir": mods_dir,
    "gameDir": game_dir,
    "gameDirMode": env("BAKE_GAME_DIR_MODE"),
    "aotGameDir": aot_game_dir,
    "patchedGameDir": "patched-game",
    "patchedGameDiffers": env("BAKE_PATCHED_GAME_DIFFERS") == "1",
    "patchedGame": {
        "dir": "patched-game",
        "dllCount": patched_dll_count,
        "bytes": patched_bytes,
    },
    "saveSerialization": save_serialization,
    "paths": {
        "patchPlan": "patch-plan.json",
        "patchPlanFull": opt(env("BAKE_PLAN_FULL")),
        "patchedGame": "patched-game",
        "catalog": "catalog",
        "bakedCatalog": "catalog/baked-catalog.json",
        "bakedAssembly": baked_dll_rel,
        "bootstrapSource": opt(env("BAKE_BOOTSTRAP_ENTRY_SOURCE_REL")),
        "smapiInternal": "smapi-internal" if smapi_internal_exists else None,
        "aotInputs": "aot-inputs",
        "bakeManifest": "bake.json",
        "modsDiscovery": "mods.json",
    },
    "tools": {
        "dotnet": env("BAKE_DOTNET"),
        "bakingCli": env("BAKE_BAKING_CLI"),
        "patcherCli": opt(env("BAKE_PATCHER_CLI")),
        "gamePatcherCli": opt(env("BAKE_GAMEPATCHER_CLI")),
        "smapi": smapi_info,
        "monogame": monogame_info,
    },
    "mods": mods,
    "modCount": mod_count,
    "assemblyModCount": assembly_mod_count,
    "contentPackCount": content_pack_count,
    "modDllCount": mod_dll_count,
    "patcherPlan": plan,
    "patchApplication": patch_application,
    "baking": baking,
    "bootstrap": bootstrap,
    "newtonsoftPatch": newtonsoft_patch,
    "modContentImagesPatch": modcontent_patch,
    "aotInputs": aot_inputs,
    "files": files,
    "notes": notes,
}

tmp_path = sys.argv[1]
with open(tmp_path, "w", encoding="utf-8", newline="\n") as handle:
    json.dump(manifest, handle, indent=2)
    handle.write("\n")
# validate before the caller renames it into place
with open(tmp_path, "r", encoding="utf-8") as handle:
    json.load(handle)
PY
mv "$OUTPUT_DIR/bake.json.tmp" "$OUTPUT_DIR/bake.json"
rm -f "$BAKE_ENV_DUMP"
rm -f "$AOT_TSV_TMP" "$AOT_SKIPPED_TMP" "$AOT_MISSING_TMP" "$SMAPI_INTERNAL_TSV_TMP"
# Final validation of the manifest (defence in depth).
validate_json_file "$OUTPUT_DIR/bake.json" "bake.json"

log "Bake stage complete: $OUTPUT_DIR"
log "mods: $MOD_COUNT ($ASSEMBLY_MOD_COUNT assembly, $CONTENT_PACK_COUNT content packs), mod DLLs: $MOD_DLL_COUNT"
log "patch plan: source=$PLAN_SOURCE derivedFromApply=$PLAN_DERIVED_FROM_APPLY entries=$PLAN_ENTRIES applied=$PLAN_APPLIED skipped=$PLAN_SKIPPED unsupported=$PLAN_UNSUPPORTED supportedNonDynamic=$PLAN_SUPPORTED dynamic=$PLAN_DYNAMIC"
log "patch application: mode=$APPLY_MODE ran=$APPLIER_RAN patchedGameDiffers=$PATCHED_GAME_DIFFERS aotGameDir=$AOT_GAME_DIR"
log "baking: mode=$BAKING_MODE catalog=$CATALOG_DIR${BAKED_MODS_REL:+ assembly=$BAKED_MODS_REL}"
log "bootstrap: entry=${BOOTSTRAP_ENTRY_TYPE:-BakedModBootstrap}::${BOOTSTRAP_ENTRY_POINT:-Main} default_assembly=$BOOTSTRAP_DEFAULT_ASSEMBLY"
log "smapi-internal: $OUTPUT_DIR/smapi-internal (status=$SMAPI_INTERNAL_STATUS) -> copy to sdmc:/switch/StardewMAPI-nx/smapi-internal"
log "newtonsoft patch: mode=$NEWTONSOFT_PATCH_MODE status=${NEWTONSOFT_PATCH_STATUS:-none} verified=${NEWTONSOFT_PATCH_VERIFIED:-none}${NEWTONSOFT_PATCH_OUTPUT_SHA:+ sha256=${NEWTONSOFT_PATCH_OUTPUT_SHA}}"
log "mod content patch: mode=$MODCONTENT_PATCH_MODE status=${MODCONTENT_PATCH_STATUS:-none} verified=${MODCONTENT_PATCH_VERIFIED:-none}${MODCONTENT_PATCH_OUTPUT_SHA:+ sha256=${MODCONTENT_PATCH_OUTPUT_SHA}}"
log "aot inputs: ${#AOT_TSV_LINES[@]} file(s) in $AOT_INPUTS_DIR (mode=${BAKE_AOT_MODE}, $(dir_byte_count "$AOT_INPUTS_DIR") B)"
if (( PATCHED_GAME_DIFFERS )); then
    log "  next stage_aot: --extra-assemblies-dir $AOT_INPUTS_DIR --game-dir $AOT_GAME_DIR"
else
    log "  next stage_aot: --extra-assemblies-dir $AOT_INPUTS_DIR"
fi
log "  next stage_link env: DEFAULT_ASSEMBLY=$BOOTSTRAP_DEFAULT_ASSEMBLY"
log "manifest: $OUTPUT_DIR/bake.json"
