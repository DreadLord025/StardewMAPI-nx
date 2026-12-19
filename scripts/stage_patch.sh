#!/usr/bin/env bash
# stage_patch.sh - run the offline managed patcher over the prepared game.
#
# STATUS: scaffold-orchestration. The repository's Patcher CLI is an early
# offline Harmony scan/apply prototype (src/StardewMAPI.Nx.Patcher/Cli). This
# script locates its built DLL when present and invokes it with its real CLI;
# if the DLL has not been built it logs how to build/supply it and exits 3.
# Desktop-API stubbing and full game coverage remain TODO in the Patcher.
#
# Patcher CLI contract (src/StardewMAPI.Nx.Patcher/Cli/Program.cs):
#   dotnet StardewMAPI.Nx.Patcher.Cli.dll apply \
#       --target-dir <prepare>/game/managed \
#       --output-dir <patch>/patcher-output \
#       --report     <patch>/patch-application-report.json \
#       --mod        <mod.dll> [<mod.dll> ...]
#
# The patcher writes only the target assemblies it modified (flat files) into
# <patch>/patcher-output. This script then produces:
#   <patch>/game/managed/*.dll   complete managed set: prepared assemblies,
#                                patched outputs overwriting them, then
#                                optional overlay/managed files
#   <patch>/patcher-output/      raw patcher outputs (when the patcher ran)
#   <patch>/patch-application-report.json  patcher JSON report (when it ran)
#   <patch>/patcher.log          patcher stdout/stderr (when it ran)
#   <patch>/patch.json           stage summary consumed by later stages/docs
#
# When there are no mod DLLs in <prepare>/mods the patcher is not invoked and
# the prepared assemblies are copied through unchanged (passthrough-no-mods).
#
# Exit status 3 means the managed patcher CLI DLL is not available yet.

set -euo pipefail

STARDEWMAPI_NX_LOG_TAG="stage_patch"
# shellcheck source=common.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

usage() {
    cat <<'EOF'
Usage: scripts/stage_patch.sh --workdir PATH [options]

Options:
  --workdir PATH        Work/cache root (default: $STARDEWMAPI_NX_WORKDIR or
                        ~/.cache/stardewmapi-nx)
  --prepare-dir PATH    Prepare stage (default: <workdir>/build/prepare)
  --output-dir PATH     Patch stage output (default: <workdir>/build/patch)
  --patcher-dll PATH    Built StardewMAPI.Nx.Patcher.Cli.dll (default:
                        $STARDEWMAPI_NX_PATCHER_DLL, then
                        src/StardewMAPI.Nx.Patcher/Cli/bin/Release/*/...)
  --dotnet PATH         dotnet executable (default: $DOTNET or "dotnet")
  --dry-run             Resolve inputs and print the command without running it
  --clean               Remove the patch stage directory before running
  -h, --help            Show this help

Environment:
  STARDEWMAPI_NX_PATCHER_DLL   Path to StardewMAPI.Nx.Patcher.Cli.dll
  DOTNET                       dotnet executable to use (.NET 11 runtime for the
                               current patcher CLI; .NET 11 SDK to build it)

Build the patcher once with:
  dotnet build src/StardewMAPI.Nx.Patcher/Cli/StardewMAPI.Nx.Patcher.Cli.csproj -c Release

Exit status:
  0  patcher ran, or passthrough-no-mods completed (or --dry-run)
  1  runtime/user error or patcher failure
  3  managed patcher CLI DLL is not available (scaffold placeholder)
EOF
}

WORKDIR=""
PREPARE_DIR=""
OUTPUT_DIR=""
PATCHER_DLL=""
DOTNET_BIN="${DOTNET:-dotnet}"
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
        --output-dir)
            [[ $# -ge 2 ]] || die "--output-dir requires a path"
            OUTPUT_DIR="$2"; shift 2 ;;
        --output-dir=*)
            OUTPUT_DIR="${1#*=}"; shift ;;
        --patcher-dll)
            [[ $# -ge 2 ]] || die "--patcher-dll requires a path"
            PATCHER_DLL="$2"; shift 2 ;;
        --patcher-dll=*)
            PATCHER_DLL="${1#*=}"; shift ;;
        --dotnet)
            [[ $# -ge 2 ]] || die "--dotnet requires a path"
            DOTNET_BIN="$2"; shift 2 ;;
        --dotnet=*)
            DOTNET_BIN="${1#*=}"; shift ;;
        --dry-run)
            DRY_RUN=1; shift ;;
        --clean)
            CLEAN=1; shift ;;
        -h|--help)
            usage; exit 0 ;;
        *)
            usage >&2
            die "unknown argument: $1" ;;
    esac
done

WORKDIR="$(resolve_workdir "$WORKDIR")"
ensure_outside_repo "$WORKDIR" "work directory" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO
PREPARE_DIR="${PREPARE_DIR:-$(stage_dir_for "$WORKDIR" prepare)}"
PREPARE_DIR="$(abspath "$PREPARE_DIR")"
OUTPUT_DIR="${OUTPUT_DIR:-$(stage_dir_for "$WORKDIR" patch)}"
OUTPUT_DIR="$(abspath "$OUTPUT_DIR")"
ensure_outside_repo "$OUTPUT_DIR" "patch stage directory" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO

require_dir "$PREPARE_DIR" "prepare stage not found; run scripts/stage_prepare.sh first"
require_dir "$PREPARE_DIR/game/managed" "prepared managed assemblies directory not found"
require_file "$PREPARE_DIR/prepare.json" "prepare manifest missing; run scripts/stage_prepare.sh first"

find_patcher_dll() {
    local explicit="$1"
    if [[ -n "$explicit" ]]; then
        abspath "$explicit"
        return 0
    fi
    if [[ -n "${STARDEWMAPI_NX_PATCHER_DLL:-}" ]]; then
        abspath "$STARDEWMAPI_NX_PATCHER_DLL"
        return 0
    fi

    local patcher_dir="$STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.Patcher"
    local cli_dir="$patcher_dir/Cli"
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
        # Oldest path first; Release globs precede Debug globs.
        abspath "${globbed[0]}"
        return 0
    fi
    return 1
}

log "Work directory: $WORKDIR"
log "Prepare stage: $PREPARE_DIR"
log "Patch stage: $OUTPUT_DIR"

if ! RESOLVED_PATCHER="$(find_patcher_dll "$PATCHER_DLL")"; then
    error "Managed patcher CLI DLL not found; the patch stage is not implemented yet."
    log "Expected DLL: $STARDEWMAPI_NX_REPO_ROOT/src/StardewMAPI.Nx.Patcher/Cli/bin/Release/net11.0/StardewMAPI.Nx.Patcher.Cli.dll"
    log "Build it with: dotnet build src/StardewMAPI.Nx.Patcher/Cli/StardewMAPI.Nx.Patcher.Cli.csproj -c Release"
    log "Or override with --patcher-dll PATH / STARDEWMAPI_NX_PATCHER_DLL (must be the CLI DLL, not StardewMAPI.Nx.Patcher.dll)."
    log "TODO: desktop-API stubbing and full offline Harmony coverage live in src/StardewMAPI.Nx.Patcher."
    exit 3
fi
if [[ ! -f "$RESOLVED_PATCHER" ]]; then
    die "patcher CLI DLL not found: $RESOLVED_PATCHER"
fi
if [[ "$(basename "$RESOLVED_PATCHER")" == "StardewMAPI.Nx.Patcher.dll" ]]; then
    die "that is the patcher library, not the CLI entry point: $RESOLVED_PATCHER (use StardewMAPI.Nx.Patcher.Cli.dll)"
fi
log "Patcher CLI DLL: $RESOLVED_PATCHER"

# Collect mod entry assemblies. The current Patcher prototype scans every DLL
# under the staged mods tree; non-managed content packs simply contribute none.
mod_dlls=()
if [[ -d "$PREPARE_DIR/mods" ]]; then
    while IFS= read -r -d '' _mod_dll; do
        mod_dlls+=("$_mod_dll")
    done < <(find "$PREPARE_DIR/mods" -type f -name '*.dll' -print0 2>/dev/null | sort -z)
fi

PATCHED_MANAGED="$OUTPUT_DIR/game/managed"
PATCHER_RAW="$OUTPUT_DIR/patcher-output"
REPORT_PATH="$OUTPUT_DIR/patch-application-report.json"
PATCH_LOG="$OUTPUT_DIR/patcher.log"
SUMMARY_PATH="$OUTPUT_DIR/patch.json"

if (( ${#mod_dlls[@]} > 0 )); then
    if [[ "$DOTNET_BIN" == */* || "$DOTNET_BIN" == *\\* ]]; then
        [[ -x "$DOTNET_BIN" ]] || die "dotnet executable is not executable: $DOTNET_BIN"
    else
        require "$DOTNET_BIN" "Install the .NET 11 SDK or pass --dotnet PATH / set DOTNET."
    fi
    patcher_cmd=(
        "$DOTNET_BIN" "$RESOLVED_PATCHER" apply
        --target-dir "$PREPARE_DIR/game/managed"
        --output-dir "$PATCHER_RAW"
        --report "$REPORT_PATH"
        --mod "${mod_dlls[@]}"
    )
    patch_mode="patcher-cli"
    log "Mod assemblies to patch: ${#mod_dlls[@]}"
else
    patcher_cmd=()
    patch_mode="passthrough-no-mods"
    log "No mod DLLs found under $PREPARE_DIR/mods; patcher will not be invoked"
fi

if (( DRY_RUN )); then
    if [[ "$patch_mode" == "patcher-cli" ]]; then
        log "dry-run: would execute:"
        printf '  %q' "${patcher_cmd[@]}"; printf '\n'
    else
        log "dry-run: would copy $PREPARE_DIR/game/managed into $PATCHED_MANAGED (passthrough-no-mods)"
    fi
    exit 0
fi

if (( CLEAN )); then
    rm -rf "$OUTPUT_DIR"
fi
# Remove prior stage outputs so stale DLLs cannot leak into later stages.
rm -rf "$PATCHED_MANAGED" "$PATCHER_RAW" "$REPORT_PATH" "$PATCH_LOG" "$OUTPUT_DIR/patch.log" "$SUMMARY_PATH"
mkdir -p "$OUTPUT_DIR"

if [[ "$patch_mode" == "patcher-cli" ]]; then
    log "Running managed patcher CLI..."
    set +e
    DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "${patcher_cmd[@]}" 2>&1 | tee "$PATCH_LOG"
    patcher_status="${PIPESTATUS[0]}"
    set -e
    if (( patcher_status != 0 )); then
        error "managed patcher failed with exit code $patcher_status (log: $PATCH_LOG)"
        if [[ -f "$REPORT_PATH" ]]; then
            log "project report: $REPORT_PATH"
        fi
        exit "$patcher_status"
    fi
    if [[ ! -f "$REPORT_PATH" ]]; then
        warn "patcher succeeded but did not write the expected report: $REPORT_PATH"
    fi
fi

# Seed the complete managed set with the prepared assemblies, then overlay raw
# patched targets, then overlay any Switch-specific managed files.
mkdir -p "$PATCHED_MANAGED"
cp -a "$PREPARE_DIR/game/managed/." "$PATCHED_MANAGED/"

patched_target_count=0
if [[ "$patch_mode" == "patcher-cli" && -d "$PATCHER_RAW" ]]; then
    shopt -s nullglob
    raw_dlls=("$PATCHER_RAW"/*.dll)
    shopt -u nullglob
    patched_target_count=${#raw_dlls[@]}
    if (( patched_target_count > 0 )); then
        cp -a "${raw_dlls[@]}" "$PATCHED_MANAGED/"
        log "Overlaid $patched_target_count patched target assembly(ies) from $PATCHER_RAW"
    else
        log "Patcher emitted no modified target assemblies (no patches applied)"
    fi
fi

if [[ -d "$PREPARE_DIR/overlay/managed" ]]; then
    log "Merging overlay/managed/ into patched managed set..."
    cp -a "$PREPARE_DIR/overlay/managed/." "$PATCHED_MANAGED/"
fi

managed_dll_count="$(find "$PATCHED_MANAGED" -maxdepth 1 -type f -name '*.dll' | wc -l | tr -d ' ')"
if [[ "$managed_dll_count" == "0" ]]; then
    error "managed assembly set is empty: $PATCHED_MANAGED"
    exit 1
fi
if [[ ! -f "$PATCHED_MANAGED/Stardew Valley.dll" ]]; then
    error "patched managed set is missing Stardew Valley.dll: $PATCHED_MANAGED"
    exit 1
fi

log "Writing $SUMMARY_PATH"
{
    printf '{\n'
    printf '  "schema": "stardewmapi-nx.patch/1",\n'
    printf '  "status": "complete",\n'
    printf '  "generatedAt": "%s",\n' "$(utc_now)"
    printf '  "mode": "%s",\n' "$(json_escape "$patch_mode")"
    printf '  "patcherDll": "%s",\n' "$(json_escape "$RESOLVED_PATCHER")"
    printf '  "prepareDir": "%s",\n' "$(json_escape "$PREPARE_DIR")"
    printf '  "outputDir": "%s",\n' "$(json_escape "$OUTPUT_DIR")"
    printf '  "modDllCount": %s,\n' "${#mod_dlls[@]}"
    printf '  "patchedTargetOutputs": %s,\n' "$patched_target_count"
    printf '  "managedDllCount": %s,\n' "$managed_dll_count"
    if [[ -f "$REPORT_PATH" ]]; then
        printf '  "patcherReport": "patch-application-report.json",\n'
    else
        printf '  "patcherReport": null,\n'
    fi
    if [[ -f "$PATCH_LOG" ]]; then
        printf '  "patcherLog": "patcher.log",\n'
    else
        printf '  "patcherLog": null,\n'
    fi
    printf '  "managedDir": "game/managed",\n'
    printf '  "overlayManagedMerged": %s,\n' "$( [[ -d "$PREPARE_DIR/overlay/managed" ]] && printf 'true' || printf 'false' )"
    printf '  "notes": [\n'
    printf '    "Offline Harmony patch coverage and desktop-API stubs are implemented only partially by the prototype Patcher; unsupported patches are reported, not magically fixed.",\n'
    printf '    "Assemblies with no applied patches are copied through unchanged from the prepare stage."\n'
    printf '  ]\n'
    printf '}\n'
} > "$SUMMARY_PATH"

log "Patched managed set: $PATCHED_MANAGED ($managed_dll_count DLLs, $patched_target_count modified target(s))"
log "patch stage complete: $OUTPUT_DIR"
log "manifest: $SUMMARY_PATH"
