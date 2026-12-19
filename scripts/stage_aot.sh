#!/usr/bin/env bash
# stage_aot.sh - trim game assemblies and AOT-compile them with mono-nx.
#
# STATUS: working baseline flow, Stardew-specific hardening TODO. Implements the
# mono-nx AOT shape (ILLink trim -> mono-aot-cross for every trimmed DLL) and
# performs real preflight checks. It was smoke-tested inside the pinned
# toolchain image with a framework assembly root (5 trimmed DLLs -> 5 ARM64
# objects + registration header + manifest). It is NOT yet validated on
# Stardew Valley assemblies: Stardew-specific trimming descriptors, MVID
# binding checks, LLVM objects and the final launcher module policy remain TODO.
# If the mono-nx SDK, dotnet or devkitA64 is missing it fails early with
# instructions and exit status 3.
#
# mono-nx flow (see exelix11/mono-nx native/aot/build_aot.sh):
#   1. ILLink trims the root assemblies using the SDK's framework DLLs and
#      ILLink.Descriptors.xml / ILLink.LinkAttributes.xml.
#   2. mono-aot-cross compiles every trimmed DLL to an AArch64 object with
#      --aot=full,static,...,tool-prefix=aarch64-none-elf-.
#   3. Trimmed DLLs stay in RomFS because Mono still needs their metadata.
#   4. Each object exports a mono_aot_module_*_info symbol that the native
#      launcher registers with mono_aot_register_module().
#
# Inputs (overridable):
#   MONO_NX_SDK      extracted mono-nx SDK (default: <workdir>/toolchain/mono-nx-sdk,
#                    then /opt/mono-nx-sdk baked into the toolchain image)
#   GAME_ASSEMBLIES  directory with patched game assemblies
#                    (default: <workdir>/build/patch/game/managed)
#   AOT_ASSEMBLIES   optional comma-separated root DLL file names
#   AOT_EXCLUDE      optional comma-separated DLL file names to skip
#   AOT_FLAGS        --aot= flags without outfile/tool-prefix
#                    (default: full,static,direct-icalls,direct-pinvoke)
#
# Outputs:
#   <workdir>/build/aot/trimmed/*.dll
#   <workdir>/build/aot/obj/*.o
#   <workdir>/build/aot/romfs/*.dll + icudt77l.dat (if present in SDK)
#   <workdir>/build/aot/mono_aot_modules.h
#   <workdir>/build/aot/aot-modules.txt
#   <workdir>/build/aot/aot-manifest.json
#   <workdir>/build/aot/logs/*.log

set -euo pipefail

STARDEWMAPI_NX_LOG_TAG="stage_aot"
# shellcheck source=common.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

usage() {
    cat <<'EOF'
Usage: scripts/stage_aot.sh --workdir PATH [options]

Options:
  --workdir PATH          Work/cache root (default: $STARDEWMAPI_NX_WORKDIR or
                          ~/.cache/stardewmapi-nx)
  --patch-dir PATH        Patch stage (default: <workdir>/build/patch)
  --assemblies-dir PATH   Directory with game assemblies (default: $GAME_ASSEMBLIES
                          or <patch-dir>/game/managed)
  --aot-dir PATH          AOT output stage (default: <workdir>/build/aot)
  --sdk PATH              Extracted mono-nx SDK (default: $MONO_NX_SDK, then
                          <workdir>/toolchain/mono-nx-sdk, then /opt/mono-nx-sdk)
  --assemblies LIST       Comma-separated root DLL names to pass to ILLink
  --exclude LIST          Comma-separated DLL names to exclude
  --dotnet PATH           dotnet executable (default: $DOTNET or "dotnet")
  --dry-run               Validate prerequisites and print commands
  --clean                 Accepted for symmetry (the AOT stage is always rebuilt)
  -h, --help              Show this help

Environment:
  MONO_NX_SDK, GAME_ASSEMBLIES, AOT_ASSEMBLIES, AOT_EXCLUDE, AOT_FLAGS,
  AOT_TOOL_PREFIX (default: aarch64-none-elf-), DOTNET

Exit status:
  0  success (or --dry-run)
  1  AOT/ILLink compile failure or invalid input
  3  required toolchain/SDK/assemblies are missing (not implemented yet)
EOF
}

WORKDIR=""
PATCH_DIR=""
ASSEMBLIES_DIR=""
ASSEMBLIES_ARG=""
EXCLUDE_ARG=""
AOT_DIR=""
SDK_ARG=""
DOTNET_BIN="${DOTNET:-dotnet}"
DRY_RUN=0

while [[ $# -gt 0 ]]; do
    case "$1" in
        --workdir)
            [[ $# -ge 2 ]] || die "--workdir requires a path"
            WORKDIR="$2"; shift 2 ;;
        --workdir=*)
            WORKDIR="${1#*=}"; shift ;;
        --patch-dir)
            [[ $# -ge 2 ]] || die "--patch-dir requires a path"
            PATCH_DIR="$2"; shift 2 ;;
        --patch-dir=*)
            PATCH_DIR="${1#*=}"; shift ;;
        --assemblies-dir)
            [[ $# -ge 2 ]] || die "--assemblies-dir requires a path"
            ASSEMBLIES_DIR="$2"; shift 2 ;;
        --assemblies-dir=*)
            ASSEMBLIES_DIR="${1#*=}"; shift ;;
        --aot-dir)
            [[ $# -ge 2 ]] || die "--aot-dir requires a path"
            AOT_DIR="$2"; shift 2 ;;
        --aot-dir=*)
            AOT_DIR="${1#*=}"; shift ;;
        --sdk)
            [[ $# -ge 2 ]] || die "--sdk requires a path"
            SDK_ARG="$2"; shift 2 ;;
        --sdk=*)
            SDK_ARG="${1#*=}"; shift ;;
        --assemblies)
            [[ $# -ge 2 ]] || die "--assemblies requires a comma-separated list"
            ASSEMBLIES_ARG="$2"; shift 2 ;;
        --assemblies=*)
            ASSEMBLIES_ARG="${1#*=}"; shift ;;
        --exclude)
            [[ $# -ge 2 ]] || die "--exclude requires a comma-separated list"
            EXCLUDE_ARG="$2"; shift 2 ;;
        --exclude=*)
            EXCLUDE_ARG="${1#*=}"; shift ;;
        --dotnet)
            [[ $# -ge 2 ]] || die "--dotnet requires a path"
            DOTNET_BIN="$2"; shift 2 ;;
        --dotnet=*)
            DOTNET_BIN="${1#*=}"; shift ;;
        --dry-run)
            DRY_RUN=1; shift ;;
        --clean)
            shift ;;
        -h|--help)
            usage; exit 0 ;;
        *)
            usage >&2
            die "unknown argument: $1" ;;
    esac
done

WORKDIR="$(resolve_workdir "$WORKDIR")"
ensure_outside_repo "$WORKDIR" "work directory" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO
PATCH_DIR="${PATCH_DIR:-$(stage_dir_for "$WORKDIR" patch)}"
PATCH_DIR="$(abspath "$PATCH_DIR")"
if [[ -z "$ASSEMBLIES_DIR" ]]; then
    ASSEMBLIES_DIR="${GAME_ASSEMBLIES:-$PATCH_DIR/game/managed}"
fi
ASSEMBLIES_DIR="$(abspath "$ASSEMBLIES_DIR")"
export GAME_ASSEMBLIES="$ASSEMBLIES_DIR"
AOT_DIR="${AOT_DIR:-$(stage_dir_for "$WORKDIR" aot)}"
AOT_DIR="$(abspath "$AOT_DIR")"
ensure_outside_repo "$AOT_DIR" "AOT stage directory" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO

SDK_DIR="$(mono_nx_sdk_for "$WORKDIR" "$SDK_ARG")"
SDK_DIR="$(abspath "$SDK_DIR")"

missing_toolchain() {
    error "$*"
    log "Toolchain prerequisites for stage_aot are not available (exit 3)."
    log "Set MONO_NX_SDK or --sdk to an extracted mono-nx SDK, or use the pinned toolchain image:"
    log "  docker build --platform linux/amd64 -f \"$STARDEWMAPI_NX_REPO_ROOT/scripts/docker/Containerfile.toolchain\" -t ${STARDEWMAPI_NX_TOOLCHAIN_IMAGE_DEFAULT} \"$STARDEWMAPI_NX_REPO_ROOT/scripts/docker\""
    log "  docker run --rm --platform linux/amd64 -v \"$STARDEWMAPI_NX_REPO_ROOT:/repo:ro\" -v \"$WORKDIR:/workdir\" -e STARDEWMAPI_NX_WORKDIR=/workdir ${STARDEWMAPI_NX_TOOLCHAIN_IMAGE_DEFAULT} /bin/bash /repo/scripts/stage_aot.sh --workdir /workdir"
    log "SDK download: curl -fsSL ${STARDEWMAPI_NX_MONO_NX_SDK_URL_DEFAULT} -o mono-nx-sdk-linux-x64.zip && echo \"${STARDEWMAPI_NX_MONO_NX_SDK_SHA256_DEFAULT}  mono-nx-sdk-linux-x64.zip\" | sha256sum -c -"
    exit 3
}

if [[ ! -d "$SDK_DIR" ]]; then
    missing_toolchain "mono-nx SDK directory not found: $SDK_DIR"
fi

ILLINK_DLL="$SDK_DIR/dotnet_runtime/artifacts/bin/Mono.Linker/Debug/net9.0/illink.dll"
ILLINK_DESCRIPTORS="$SDK_DIR/dotnet_runtime/src/mono/System.Private.CoreLib/src/ILLink/ILLink.Descriptors.xml"
ILLINK_LINK_ATTRIBUTES="$SDK_DIR/dotnet_runtime/src/mono/System.Private.CoreLib/src/ILLink/ILLink.LinkAttributes.xml"
MONO_DLL_DIR="$SDK_DIR/dotnet_runtime/artifacts/bin/mono/libnx.arm64.Debug"
RUNTIME_DLL_DIR="$SDK_DIR/dotnet_runtime/artifacts/bin/runtime/net9.0-libnx-Debug-arm64"
MONO_AOT_CROSS="${MONO_AOT_CROSS:-$SDK_DIR/dotnet_runtime/artifacts/bin/mono/linux.x64.Debug/cross/linux-x64/libnx-arm64/mono-aot-cross}"
ICU_DATA="$SDK_DIR/icu/libnx/share/icu/77.1/icudt77l.dat"

missing_parts=()
for spec in \
    "ILLink: $ILLINK_DLL" \
    "ILLink.Descriptors.xml: $ILLINK_DESCRIPTORS" \
    "ILLink.LinkAttributes.xml: $ILLINK_LINK_ATTRIBUTES" \
    "mono-aot-cross: $MONO_AOT_CROSS"; do
    _label="${spec%%:*}"
    _path="${spec#*: }"
    if [[ ! -f "$_path" ]]; then
        missing_parts+=("$_label ($_path)")
    fi
done
[[ -d "$MONO_DLL_DIR" ]] || missing_parts+=("mono libnx DLL directory ($MONO_DLL_DIR)")
[[ -d "$RUNTIME_DLL_DIR" ]] || missing_parts+=("runtime libnx DLL directory ($RUNTIME_DLL_DIR)")
if (( ${#missing_parts[@]} > 0 )); then
    missing_toolchain "mono-nx SDK at $SDK_DIR is incomplete or has an unexpected layout: ${missing_parts[*]}"
fi
if [[ ! -x "$MONO_AOT_CROSS" ]]; then
    chmod +x "$MONO_AOT_CROSS" 2>/dev/null || true
fi
if [[ ! -x "$MONO_AOT_CROSS" ]]; then
    missing_toolchain "mono-aot-cross is not executable: $MONO_AOT_CROSS (chmod +x it or re-extract the SDK)"
fi

if [[ "$DOTNET_BIN" == */* || "$DOTNET_BIN" == *\\* ]]; then
    [[ -x "$DOTNET_BIN" ]] || missing_toolchain "dotnet executable not found/executable: $DOTNET_BIN"
else
    if ! command -v "$DOTNET_BIN" >/dev/null 2>&1; then
        missing_toolchain "required command '$DOTNET_BIN' was not found in PATH; install the .NET 9 SDK (required by ILLink)"
    fi
fi

if [[ ! -d "$ASSEMBLIES_DIR" ]]; then
    error "GAME_ASSEMBLIES directory not found: $ASSEMBLIES_DIR"
    log "Run scripts/stage_patch.sh first, or pass --assemblies-dir / set GAME_ASSEMBLIES."
    log "Note: stage_patch.sh is a scaffold until src/StardewMAPI.Nx.Patcher is implemented."
    exit 3
fi
shopt -s nullglob
_any_dlls=("$ASSEMBLIES_DIR"/*.dll)
shopt -u nullglob
if (( ${#_any_dlls[@]} == 0 )); then
    error "GAME_ASSEMBLIES contains no .dll files: $ASSEMBLIES_DIR"
    log "Run scripts/stage_patch.sh first or point --assemblies-dir at patched game assemblies."
    exit 3
fi

source_devkit_env
AOT_TOOL_PREFIX="${AOT_TOOL_PREFIX:-aarch64-none-elf-}"
AOT_TOOL_PREFIX="${AOT_TOOL_PREFIX%,}"
export AOT_TOOL_PREFIX
if ! command -v "${AOT_TOOL_PREFIX}gcc" >/dev/null 2>&1 || ! command -v "${AOT_TOOL_PREFIX}as" >/dev/null 2>&1; then
    missing_toolchain "devkitA64 tools '${AOT_TOOL_PREFIX}gcc' / '${AOT_TOOL_PREFIX}as' not found (DEVKITPRO=${DEVKITPRO:-unset}, PATH=$PATH). mono-aot-cross invokes the tool prefix to assemble/link its output. Run inside the pinned devkitPro toolchain image."
fi

# Build the root input list. DLL names may contain spaces ("Stardew Valley.dll"),
# so the list is comma-separated and never split on whitespace.
roots=()
if [[ -n "$ASSEMBLIES_ARG" || -n "${AOT_ASSEMBLIES:-}" ]]; then
    _list="${ASSEMBLIES_ARG:-${AOT_ASSEMBLIES:-}}"
    IFS=',' read -r -a _raw_names <<< "$_list"
    for _name in "${_raw_names[@]}"; do
        _name="$(trim "$_name")"
        [[ -n "$_name" ]] || continue
        _path="$ASSEMBLIES_DIR/$_name"
        [[ -f "$_path" ]] || die "requested AOT root assembly not found: $_path"
        roots+=("$(abspath "$_path")")
    done
else
    shopt -s nullglob
    for _path in "$ASSEMBLIES_DIR"/*.dll; do
        roots+=("$_path")
    done
    shopt -u nullglob
fi

excludes=()
_exclude_list="${EXCLUDE_ARG:-${AOT_EXCLUDE:-}}"
if [[ -n "$_exclude_list" ]]; then
    IFS=',' read -r -a _raw_excludes <<< "$_exclude_list"
    for _name in "${_raw_excludes[@]}"; do
        _name="$(trim "$_name")"
        if [[ -n "$_name" ]]; then
            excludes+=("$_name")
        fi
    done
fi
if (( ${#excludes[@]} > 0 && ${#roots[@]} > 0 )); then
    _filtered=()
    for _root in "${roots[@]}"; do
        _base="$(basename "$_root")"
        _skip=0
        for _ex in "${excludes[@]}"; do
            if [[ "$_base" == "$_ex" ]]; then _skip=1; break; fi
        done
        (( _skip )) || _filtered+=("$_root")
    done
    roots=("${_filtered[@]}")
fi
if (( ${#roots[@]} == 0 )); then
    die "no assemblies selected for AOT after applying AOT_ASSEMBLIES/AOT_EXCLUDE"
fi

AOT_FLAGS="${AOT_FLAGS:-full,static,direct-icalls,direct-pinvoke}"
TRIMMED_DIR="$AOT_DIR/trimmed"
AOT_OBJ_DIR="$AOT_DIR/obj"
AOT_LOG_DIR="$AOT_DIR/logs"
ROMFS_DIR="$AOT_DIR/romfs"

log "Work directory: $WORKDIR"
log "mono-nx SDK: $SDK_DIR"
log "GAME_ASSEMBLIES: $ASSEMBLIES_DIR"
log "AOT stage: $AOT_DIR"
log "Selected root assemblies (${#roots[@]}): $(for _r in "${roots[@]}"; do printf '%s ' "$(basename "$_r")"; done)"

illink_cmd=(
    "$DOTNET_BIN" "$ILLINK_DLL"
    -x "$ILLINK_DESCRIPTORS" -x "$ILLINK_LINK_ATTRIBUTES"
    --feature System.Resources.UseSystemResourceKeys true
    -d "$ASSEMBLIES_DIR" -d "$MONO_DLL_DIR" -d "$RUNTIME_DLL_DIR"
    --trim-mode link
    -out "$TRIMMED_DIR"
)
for _root in "${roots[@]}"; do
    illink_cmd+=(-a "$_root")
done

if (( DRY_RUN )); then
    log "dry-run: ILLink command:"
    printf '  '
    printf '%q ' "${illink_cmd[@]}"
    printf '\n'
    log "dry-run: then mono-aot-cross --path=<trimmed> --path=<libnx> --path=<runtime> --aot=${AOT_FLAGS},outfile=<obj>.pending,tool-prefix=${AOT_TOOL_PREFIX} <trimmed-dll> for every trimmed DLL"
    exit 0
fi

# The AOT stage is always rebuilt to avoid mixing objects from different inputs.
rm -rf "$AOT_DIR"
mkdir -p "$TRIMMED_DIR" "$AOT_OBJ_DIR" "$ROMFS_DIR" "$AOT_LOG_DIR"

log "Trimming $ASSEMBLIES_DIR with ILLink..."
illink_log="$AOT_LOG_DIR/illink.log"
set +e
DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 "${illink_cmd[@]}" >"$illink_log" 2>&1
illink_status=$?
set -e
if (( illink_status != 0 )); then
    error "ILLink failed with exit code $illink_status (log: $illink_log)"
    tail -n 40 "$illink_log" >&2 || true
    exit "$illink_status"
fi

shopt -s nullglob
aot_dlls=("$TRIMMED_DIR"/*.dll)
shopt -u nullglob
if (( ${#aot_dlls[@]} == 0 )); then
    error "ILLink produced no DLLs in $TRIMMED_DIR (log: $illink_log)"
    exit 1
fi
log "ILLink produced ${#aot_dlls[@]} DLL(s)"

# Unit separator (non-whitespace) keeps empty symbol fields intact when read.
SEP=$'\x1f'
INDEX_TSV="$AOT_DIR/aot-modules.tsv"
: > "$INDEX_TSV"
PATH_FLAGS=(--path="$TRIMMED_DIR" --path="$MONO_DLL_DIR" --path="$RUNTIME_DLL_DIR")

for _dll in "${aot_dlls[@]}"; do
    _base="$(basename "$_dll")"
    _stem="${_base%.dll}"
    _safe="$(printf '%s' "$_stem" | sed 's/[^A-Za-z0-9_.-]/_/g')"
    _obj="$AOT_OBJ_DIR/${_safe}.o"
    _pending="${_obj}.pending"
    _log="$AOT_LOG_DIR/${_safe}.log"
    _symbols="$AOT_LOG_DIR/${_safe}.symbols"
    _rel_trimmed="trimmed/${_base}"
    _rel_obj="obj/$(basename "$_obj")"
    _rel_log="logs/$(basename "$_log")"
    _rel_symbols="logs/$(basename "$_symbols")"

    log "mono-aot-cross: $_base -> $_rel_obj"
    rm -f "$_pending" "$_obj" "$_log" "$_symbols"
    aot_cmd=(
        "$MONO_AOT_CROSS"
        "${PATH_FLAGS[@]}"
        "--aot=${AOT_FLAGS},outfile=${_pending},tool-prefix=${AOT_TOOL_PREFIX}"
        "$_dll"
    )
    set +e
    "${aot_cmd[@]}" >"$_log" 2>&1
    aot_status=$?
    set -e
    if (( aot_status != 0 )); then
        error "mono-aot-cross failed for $_base (exit $aot_status, log: $_log)"
        tail -n 40 "$_log" >&2 || true
        exit "$aot_status"
    fi
    if [[ ! -s "$_pending" ]]; then
        error "mono-aot-cross reported success but emitted no object: $_pending (log: $_log)"
        exit 1
    fi
    mv "$_pending" "$_obj"

    sed -n "s/.*Linking symbol: '\([^']*\)'.*/\1/p" "$_log" | sort -u > "$_symbols"
    _primary_symbol="$(head -n 1 "$_symbols" || true)"
    _trimmed_sha="$(sha256 "$_dll")"
    printf '%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\x1f%s\n' \
        "$_base" "$_rel_trimmed" "$_rel_obj" "$_trimmed_sha" "$_primary_symbol" "$_rel_log" "$_rel_symbols" >> "$INDEX_TSV"
done

# Aggregate every mono_aot_module_*_info symbol and emit a registration header
# in the same shape as mono-nx's native/aot example.
SYMBOLS_TXT="$AOT_DIR/aot-modules.txt"
cat "$AOT_LOG_DIR"/*.symbols 2>/dev/null | sort -u > "$SYMBOLS_TXT" || : > "$SYMBOLS_TXT"
{
    printf '/* Generated by scripts/stage_aot.sh - do not edit. */\n'
    printf '#ifndef STARDEWMAPI_NX_AOT_MODULES_H\n'
    printf '#define STARDEWMAPI_NX_AOT_MODULES_H\n\n'
    printf '/* TODO: confirm the launcher registration macro (mono-nx uses STATIC_MONO_SYM). */\n'
    while IFS= read -r _sym; do
        if [[ -n "$_sym" ]]; then
            printf 'STATIC_MONO_SYM(%s);\n' "$_sym"
        fi
    done < "$SYMBOLS_TXT"
    printf '\n#endif /* STARDEWMAPI_NX_AOT_MODULES_H */\n'
} > "$AOT_DIR/mono_aot_modules.h"
if [[ ! -s "$SYMBOLS_TXT" ]]; then
    warn "No 'Linking symbol:' entries were found in mono-aot-cross logs; inspect $AOT_LOG_DIR before linking."
fi

# Mono still needs the trimmed assemblies as metadata in RomFS.
cp -a "$TRIMMED_DIR"/. "$ROMFS_DIR/"
ICU_STAGED=0
if [[ -f "$ICU_DATA" ]]; then
    cp "$ICU_DATA" "$ROMFS_DIR/icudt77l.dat"
    ICU_STAGED=1
    log "Staged ICU data: $ROMFS_DIR/icudt77l.dat ($(file_size "$ICU_DATA") bytes)"
else
    warn "ICU data not found at $ICU_DATA; RomFS will not include icudt77l.dat (set MONO_NX_SDK to a complete SDK)"
fi

log "Writing $AOT_DIR/aot-manifest.json"
{
    printf '{\n'
    printf '  "schema": "stardewmapi-nx.aot/1",\n'
    printf '  "status": "complete",\n'
    printf '  "generatedAt": "%s",\n' "$(utc_now)"
    printf '  "sdk": "%s",\n' "$(json_escape "$SDK_DIR")"
    printf '  "gameAssemblies": "%s",\n' "$(json_escape "$ASSEMBLIES_DIR")"
    printf '  "aotFlags": "%s",\n' "$(json_escape "$AOT_FLAGS")"
    printf '  "toolPrefix": "%s",\n' "$(json_escape "$AOT_TOOL_PREFIX")"
    printf '  "trimRoots": [\n'
    for i in "${!roots[@]}"; do
        _comma=","
        (( i == ${#roots[@]} - 1 )) && _comma=""
        printf '    {"name": "%s", "sha256": "%s"}%s\n' "$(json_escape "$(basename "${roots[$i]}")")" "$(sha256 "${roots[$i]}")" "$_comma"
    done
    printf '  ],\n'
    printf '  "modules": [\n'
    _line_no=0
    while IFS="${SEP}" read -r _base _rel_trimmed _rel_obj _trimmed_sha _primary_symbol _rel_log _rel_symbols; do
        [[ -n "$_base" ]] || continue
        _line_no=$(( _line_no + 1 ))
        _comma=","
        # Count lines in the TSV for the last-entry check.
        _total="$(wc -l < "$INDEX_TSV" | tr -d ' ')"
        (( _line_no == _total )) && _comma=""
        printf '    {"fileName": "%s", "trimmedPath": "%s", "trimmedSha256": "%s", "object": "%s", "objectSha256": "%s", "objectBytes": %s, "primarySymbol": "%s", "symbolsFile": "%s", "log": "%s"}%s\n' \
            "$(json_escape "$_base")" \
            "$(json_escape "$_rel_trimmed")" \
            "$_trimmed_sha" \
            "$(json_escape "$_rel_obj")" \
            "$(sha256 "$AOT_DIR/$_rel_obj")" \
            "$(file_size "$AOT_DIR/$_rel_obj")" \
            "$(json_escape "$_primary_symbol")" \
            "$(json_escape "$_rel_symbols")" \
            "$(json_escape "$_rel_log")" \
            "$_comma"
    done < "$INDEX_TSV"
    printf '  ],\n'
    printf '  "symbols": [\n'
    _sym_total="$(wc -l < "$SYMBOLS_TXT" | tr -d ' ')"
    _sym_no=0
    while IFS= read -r _sym; do
        [[ -n "$_sym" ]] || continue
        _sym_no=$(( _sym_no + 1 ))
        _comma=","
        (( _sym_no == _sym_total )) && _comma=""
        printf '    "%s"%s\n' "$(json_escape "$_sym")" "$_comma"
    done < "$SYMBOLS_TXT"
    printf '  ],\n'
    printf '  "header": "mono_aot_modules.h",\n'
    printf '  "romfs": "romfs",\n'
    printf '  "icuData": %s,\n' "$( (( ICU_STAGED )) && printf '"romfs/icudt77l.dat"' || printf 'null' )"
    printf '  "notes": [\n'
    printf '    "TODO: Stardew-specific ILLink descriptors and rooting policy are not implemented or validated.",\n'
    printf '    "TODO: MVID/assembly identity binding between AOT objects and RomFS DLLs is not verified by this scaffold.",\n'
    printf '    "TODO: confirm the launcher registration macro and RomFS layout against src/native before hardware testing."\n'
    printf '  ]\n'
    printf '}\n'
} > "$AOT_DIR/aot-manifest.json"

log "AOT stage complete: $AOT_DIR"
log "objects: $(find "$AOT_OBJ_DIR" -maxdepth 1 -type f -name '*.o' | wc -l | tr -d ' '), header: $AOT_DIR/mono_aot_modules.h"
log "manifest: $AOT_DIR/aot-manifest.json"
