#!/usr/bin/env bash
# stage_link.sh - compile the native launcher and link AOT objects into an NRO.
#
# STATUS: implemented. src/native/ contains the Switch launcher (main.c + the
# mono-nx shared helpers), aot_config.ini and the Makefile that compiles the
# launcher, links the AOT objects against the mono-nx static runtime libraries
# + libnx, and packages the RomFS with nacptool + elf2nro. This script checks
# devkitPro/the mono-nx SDK/AOT outputs, stages the RomFS directory
# (AOT romfs -> patch romfs -> prepare overlay romfs), runs the Makefile and
# validates the resulting NRO (NRO0 at offset 0x10; legacy offset 0 accepted
# with a warning), then writes link-manifest.json. Validated end-to-end with
# hello.dll in the pinned toolchain image; see docs/research/native-launcher.md.
# In LLVM AOT mode (aot-manifest.json "backend": "llvm") every main object has
# a *-llvm.o sidecar except modules listed in llvm.fallbackModules (compiled
# with the standard Mono AOT backend because LLVM's '<assembly>_<method>'
# symbols would start with a digit, e.g. 0Harmony.dll); the mixed set links
# with the same Makefile because obj/*.o is picked up as a whole.
# Without a native Makefile (e.g. a custom --native-dir without one) it
# explains exactly what is missing and exits 3.
#
# Pinned devkitPro image invocation example (run on Linux/WSL or Docker Desktop):
#   REPO_ROOT="$PWD"
#   WORKDIR="${XDG_CACHE_HOME:-$HOME/.cache}/stardewmapi-nx"
#   docker run --rm --platform linux/amd64 \
#     -v "$REPO_ROOT:/repo:ro" -v "$WORKDIR:/workdir" \
#     -e STARDEWMAPI_NX_WORKDIR=/workdir \
#     docker.io/devkitpro/devkita64:20260219@sha256:1fc388c3a0d34bd2045a6dadcb1020e069d5f876a187fd705de14b4440c00282 \
#     /bin/bash /repo/scripts/stage_link.sh --workdir /workdir
#
# Or use the combined .NET + mono-nx SDK image (recommended; same base pin):
#   docker build --platform linux/amd64 -f scripts/docker/Containerfile.toolchain \
#     -t stardewmapi-nx-toolchain:20260219-rel3 scripts/docker
#   scripts/docker/build_release_sdk_image.sh [--sdk-zip PATH]   # .NET 10 LTS Release SDK overlay (default image)
#   docker run --rm --platform linux/amd64 \
#     -v "$REPO_ROOT:/repo:ro" -v "$WORKDIR:/workdir" \
#     stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 \
#     /bin/bash /repo/scripts/stage_link.sh --workdir /workdir
#
# Launcher Makefile contract (src/native/Makefile):
#   Inputs:  AOT_DIR, AOT_OBJECTS, AOT_HEADER, ROMFS_DIR, ROMFS, MONO_NX_SDK,
#            MONO_NX_ROOT, MONO_NX_CONFIG (Release|Debug, resolved here from
#            the SDK layout), OVERLAY_DIR, NATIVE_OVERLAY_DIR, TARGET,
#            APP_TITLE, APP_AUTHOR, APP_VERSION, OUT_DIR, BUILD_DIR and optional
#            ICON.
#            Optional hooks forwarded from the environment when set:
#            DEFAULT_ASSEMBLY, LAUNCHER_LOG, EXTRA_SOURCES, EXTRA_CFLAGS,
#            EXTRA_LDFLAGS, EXTRA_LIBS, MGRUNTIME_LIB_DIR,
#            MGRUNTIME_INCLUDE_DIR, VULKAN_LIB_DIR, VULKAN_HEADERS_DIR (see
#            src/native/README.md). LAUNCHER_LOG may contain strftime tokens
#            (%Y%m%d-%H%M%S): the launcher expands them at start-up so every
#            run writes a new dated log under
#            sdmc:/switch/StardewMAPI-nx/logs/launcher/. The patch-stage
#            P/Invoke stubs written by scripts/stage_patch.sh v2
#            (<patch>/native-stubs/pinvoke_stubs.c + pinvoke_stubs.h) are picked
#            up automatically when present: appended to EXTRA_SOURCES and its
#            directory added to EXTRA_CFLAGS. STARDEWMAPI_NX_PINVOKE_STUBS=0
#            disables that.
#   Outputs: $OUT_DIR/StardewMAPI-nx.nro (or StardewMAPI-nx.nro in NATIVE_DIR),
#            ideally StardewMAPI-nx.elf and link.map next to it.
#   The Makefile compiles main.c/shared launcher sources against AOT_HEADER,
#   links AOT_OBJECTS + the mono-nx static runtime libraries + libnx with
#   aarch64-none-elf-gcc, then runs:
#     nacptool --create ... StardewMAPI-nx.nacp
#     elf2nro StardewMAPI-nx.elf StardewMAPI-nx.nro \
#       --nacp=StardewMAPI-nx.nacp --romfsdir="$ROMFS_DIR" [--icon=ICON]

set -euo pipefail

STARDEWMAPI_NX_LOG_TAG="stage_link"
# shellcheck source=common.sh
source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

usage() {
    cat <<'EOF'
Usage: scripts/stage_link.sh --workdir PATH [options]

Options:
  --workdir PATH        Work/cache root (default: $STARDEWMAPI_NX_WORKDIR or
                        ~/.cache/stardewmapi-nx)
  --aot-dir PATH        AOT stage (default: <workdir>/build/aot)
  --prepare-dir PATH    Prepare stage (default: <workdir>/build/prepare)
  --patch-dir PATH      Patch stage (default: <workdir>/build/patch)
  --native-dir PATH     Native launcher directory containing Makefile
                        (default: $STARDEWMAPI_NX_NATIVE_DIR or <repo>/src/native)
  --out-dir PATH        Link stage output (default: <workdir>/build/link)
  --sdk PATH            Extracted mono-nx SDK (default: $MONO_NX_SDK, then
                        <workdir>/toolchain/mono-nx-sdk, then /opt/mono-nx-sdk).
                        Release (.NET 10 LTS default image, legacy v9.0.23
                        Release+LLVM image, or legacy rel-3 Debug) layouts are
                        auto-detected.
  --title TITLE         NRO title (default: StardewMAPI-nx)
  --author AUTHOR       NRO author (default: DreadLord025)
  --version VERSION     NRO version (default: prepare manifest version / 1.00)
  --icon PATH           Optional 256x256 JPEG icon for elf2nro
  --dry-run             Validate inputs/tools and print the planned make command
  --clean               Remove the link stage output before building (always fresh)
  -h, --help            Show this help

Environment:
  DEVKITPRO, MONO_NX_SDK, MONO_NX_CONFIG (Release|Debug|auto; default
  auto-detect), STARDEWMAPI_NX_NATIVE_DIR, STARDEWMAPI_NX_JOBS
  Optional launcher hooks (forwarded to src/native/Makefile when set):
  DEFAULT_ASSEMBLY, LAUNCHER_LOG, EXTRA_SOURCES, EXTRA_CFLAGS, EXTRA_LDFLAGS,
  EXTRA_LIBS, MGRUNTIME_LIB_DIR, MGRUNTIME_INCLUDE_DIR, VULKAN_LIB_DIR,
  VULKAN_HEADERS_DIR (LAUNCHER_LOG may contain strftime tokens such as
  %Y%m%d-%H%M%S; the launcher expands them at start-up, local time)

  Patch-stage P/Invoke stubs: when <patch>/native-stubs/pinvoke_stubs.c exists
  (output of scripts/stage_patch.sh v2) it is appended to EXTRA_SOURCES and
  <patch>/native-stubs is added to EXTRA_CFLAGS automatically. Caller-provided
  EXTRA_SOURCES/EXTRA_CFLAGS are kept. Set STARDEWMAPI_NX_PINVOKE_STUBS=0 to
  disable this auto-detection.

Exit status:
  0  success (or --dry-run)
  1  make/link failure or invalid artifact
  3  devkitPro, mono-nx SDK, AOT stage or native launcher is not available yet
EOF
}

WORKDIR=""
AOT_DIR=""
PREPARE_DIR=""
PATCH_DIR=""
NATIVE_DIR=""
OUT_DIR=""
SDK_ARG=""
TITLE="StardewMAPI-nx"
AUTHOR="DreadLord025"
VERSION=""
ICON=""
TITLE_ID="${STARDEWMAPI_NX_TITLE_ID:-0100535444570000}"
DRY_RUN=0

while [[ $# -gt 0 ]]; do
    case "$1" in
        --workdir)
            [[ $# -ge 2 ]] || die "--workdir requires a path"
            WORKDIR="$2"; shift 2 ;;
        --workdir=*)
            WORKDIR="${1#*=}"; shift ;;
        --aot-dir)
            [[ $# -ge 2 ]] || die "--aot-dir requires a path"
            AOT_DIR="$2"; shift 2 ;;
        --aot-dir=*)
            AOT_DIR="${1#*=}"; shift ;;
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
        --native-dir)
            [[ $# -ge 2 ]] || die "--native-dir requires a path"
            NATIVE_DIR="$2"; shift 2 ;;
        --native-dir=*)
            NATIVE_DIR="${1#*=}"; shift ;;
        --out-dir)
            [[ $# -ge 2 ]] || die "--out-dir requires a path"
            OUT_DIR="$2"; shift 2 ;;
        --out-dir=*)
            OUT_DIR="${1#*=}"; shift ;;
        --sdk)
            [[ $# -ge 2 ]] || die "--sdk requires a path"
            SDK_ARG="$2"; shift 2 ;;
        --sdk=*)
            SDK_ARG="${1#*=}"; shift ;;
        --title)
            [[ $# -ge 2 ]] || die "--title requires a value"
            TITLE="$2"; shift 2 ;;
        --title=*)
            TITLE="${1#*=}"; shift ;;
        --author)
            [[ $# -ge 2 ]] || die "--author requires a value"
            AUTHOR="$2"; shift 2 ;;
        --author=*)
            AUTHOR="${1#*=}"; shift ;;
        --version)
            [[ $# -ge 2 ]] || die "--version requires a value"
            VERSION="$2"; shift 2 ;;
        --version=*)
            VERSION="${1#*=}"; shift ;;
        --title-id)
            [[ $# -ge 2 ]] || die "--title-id requires a value"
            TITLE_ID="$2"; shift 2 ;;
        --title-id=*)
            TITLE_ID="${1#*=}"; shift ;;
        --icon)
            [[ $# -ge 2 ]] || die "--icon requires a path"
            ICON="$2"; shift 2 ;;
        --icon=*)
            ICON="${1#*=}"; shift ;;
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
AOT_DIR="${AOT_DIR:-$(stage_dir_for "$WORKDIR" aot)}"
AOT_DIR="$(abspath "$AOT_DIR")"
PREPARE_DIR="${PREPARE_DIR:-$(stage_dir_for "$WORKDIR" prepare)}"
PREPARE_DIR="$(abspath "$PREPARE_DIR")"
PATCH_DIR="${PATCH_DIR:-$(stage_dir_for "$WORKDIR" patch)}"
PATCH_DIR="$(abspath "$PATCH_DIR")"
OUT_DIR="${OUT_DIR:-$(stage_dir_for "$WORKDIR" link)}"
OUT_DIR="$(abspath "$OUT_DIR")"
ensure_outside_repo "$OUT_DIR" "link stage directory" STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO
NATIVE_DIR="${NATIVE_DIR:-${STARDEWMAPI_NX_NATIVE_DIR:-$STARDEWMAPI_NX_REPO_ROOT/src/native}}"
NATIVE_DIR="$(abspath "$NATIVE_DIR")"
SDK_DIR="$(mono_nx_sdk_for "$WORKDIR" "$SDK_ARG")"
SDK_DIR="$(abspath "$SDK_DIR")"

if [[ -n "$ICON" ]]; then
    ICON="$(abspath "$ICON")"
    require_file "$ICON" "icon file not found"
fi

if [[ -z "$VERSION" ]]; then
    VERSION="${STARDEWMAPI_NX_VERSION:-}"
fi
if [[ -z "$VERSION" && -f "$PREPARE_DIR/prepare.json" ]]; then
    VERSION="$(sed -n 's/^  "version": "\(.*\)",$/\1/p' "$PREPARE_DIR/prepare.json" | head -n 1)"
fi
if [[ -z "$VERSION" ]]; then
    VERSION="1.00"
fi

TITLE_ID="$(printf '%s' "$TITLE_ID" | tr 'A-F' 'a-f')"
TITLE_ID="${TITLE_ID#0x}"
if ! [[ "$TITLE_ID" =~ ^01[0-9a-f]{14}$ ]]; then
    die "--title-id must be 16 hex digits in 0100000000000000..01ffffffffffffff (got: ${TITLE_ID:-<empty>})"
fi
if ! [[ "$VERSION" =~ ^[A-Za-z0-9._+-]+$ ]]; then
    die "invalid version '$VERSION': use ASCII letters, digits and . _ + - only"
fi
if [[ "$TITLE" =~ [[:cntrl:]] || "$TITLE" == *'$'* || "$TITLE" == *'`'* || "$TITLE" == *'"'* || "$TITLE" == *\\* ]]; then
    die "invalid title '$TITLE': must not contain control characters, quotes, backslashes, '\$' or backticks"
fi
if [[ "$AUTHOR" =~ [[:cntrl:]] || "$AUTHOR" == *'$'* || "$AUTHOR" == *'`'* || "$AUTHOR" == *'"'* || "$AUTHOR" == *\\* ]]; then
    die "invalid author '$AUTHOR': must not contain control characters, quotes, backslashes, '\$' or backticks"
fi

missing_toolchain() {
    error "$*"
    log "Toolchain prerequisites for stage_link are not available (exit 3)."
    log "Pinned devkitPro image (multi-arch index pinned by digest): ${STARDEWMAPI_NX_DEVKITPRO_IMAGE_DEFAULT}"
    log "Run inside Docker:"
    log "  docker run --rm --platform linux/amd64 -v \"$STARDEWMAPI_NX_REPO_ROOT:/repo:ro\" -v \"$WORKDIR:/workdir\" -e STARDEWMAPI_NX_WORKDIR=/workdir ${STARDEWMAPI_NX_DEVKITPRO_IMAGE_DEFAULT} /bin/bash /repo/scripts/stage_link.sh --workdir /workdir"
    log "Or build/use the combined toolchain image (.NET 10 LTS Release mono-nx SDK + LLVM AOT):"
    log "  (once) docker build --platform linux/amd64 -f \"$STARDEWMAPI_NX_REPO_ROOT/scripts/docker/Containerfile.toolchain\" -t ${STARDEWMAPI_NX_TOOLCHAIN_BASE_IMAGE_DEFAULT} \"$STARDEWMAPI_NX_REPO_ROOT/scripts/docker\""
    log "  bash \"$STARDEWMAPI_NX_REPO_ROOT/scripts/docker/build_release_sdk_image.sh\" [--sdk-zip PATH]   # builds ${STARDEWMAPI_NX_TOOLCHAIN_IMAGE_DEFAULT}"
    log "  docker run --rm --platform linux/amd64 -v \"$STARDEWMAPI_NX_REPO_ROOT:/repo:ro\" -v \"$WORKDIR:/workdir\" ${STARDEWMAPI_NX_TOOLCHAIN_IMAGE_DEFAULT} /bin/bash /repo/scripts/stage_link.sh --workdir /workdir"
    exit 3
}

source_devkit_env
if [[ ! -d "${DEVKITPRO:-/opt/devkitpro}" ]]; then
    missing_toolchain "devkitPro not found (DEVKITPRO=${DEVKITPRO:-unset}); devkitA64, libnx and switch-tools (elf2nro) are required"
fi

CROSS_PREFIX="aarch64-none-elf-"
if ! command -v "${CROSS_PREFIX}gcc" >/dev/null 2>&1; then
    missing_toolchain "'${CROSS_PREFIX}gcc' not found in PATH (DEVKITPRO=$DEVKITPRO)"
fi
if ! command -v elf2nro >/dev/null 2>&1; then
    missing_toolchain "'elf2nro' not found in PATH (DEVKITPRO=$DEVKITPRO; looked in \$DEVKITPRO/tools/bin)"
fi

if [[ ! -d "$SDK_DIR/dotnet_runtime" ]]; then
    missing_toolchain "mono-nx SDK not found or incomplete at $SDK_DIR (set MONO_NX_SDK or --sdk)"
fi
# SDK configuration folder: Release (.NET 10 LTS default / v9.0.23 Release+LLVM
# SDKs, default when present) or Debug (legacy rel-3 SDK); passed to the launcher Makefile.
if ! SDK_CONFIG="$(mono_nx_sdk_config_for "$SDK_DIR")"; then
    missing_toolchain "invalid MONO_NX_CONFIG='${MONO_NX_CONFIG:-}' for mono-nx SDK at $SDK_DIR (expected Release or Debug)"
fi

if [[ ! -f "$AOT_DIR/aot-manifest.json" ]]; then
    error "AOT manifest not found: $AOT_DIR/aot-manifest.json"
    log "Run scripts/stage_aot.sh first (inside the pinned toolchain image)."
    exit 3
fi
if ! grep -q '"status": "complete"' "$AOT_DIR/aot-manifest.json"; then
    error "AOT manifest is not complete: $AOT_DIR/aot-manifest.json"
    exit 1
fi
shopt -s nullglob
aot_all_objects=("$AOT_DIR"/obj/*.o)
aot_objects=()
llvm_sidecars=()
for _aot_obj in "${aot_all_objects[@]}"; do
    case "$_aot_obj" in
        *-llvm.o) llvm_sidecars+=("$_aot_obj") ;;
        *) aot_objects+=("$_aot_obj") ;;
    esac
done
shopt -u nullglob
if (( ${#aot_objects[@]} == 0 )); then
    error "No AOT objects found in $AOT_DIR/obj"
    log "Run scripts/stage_aot.sh first (inside the pinned toolchain image)."
    exit 3
fi
# Opt-in LLVM AOT: stage_aot.sh --llvm writes obj/<module>.o + obj/<module>-llvm.o
# sidecars and records "llvm": {"backend": "llvm", ...} in aot-manifest.json.
# Both objects are linked (the Makefile picks up obj/*.o and adds the
# .mono_llvm_rodata ld-script block when sidecars exist). Modules whose file
# name starts with a digit (e.g. 0Harmony.dll) are compiled by stage_aot.sh
# with the standard Mono AOT backend instead: LLVM static-link method symbols
# are '<assembly>_<type>_<method>' and GNU as rejects symbols starting with a
# digit. Those modules have no *-llvm.o sidecar and are listed under
# llvm.fallbackModules in aot-manifest.json; every other main object must have
# its sidecar. Refuse mismatched/stale sets.
llvm_enabled=0
if grep -q '"backend": "llvm"' "$AOT_DIR/aot-manifest.json"; then
    llvm_enabled=1
fi
LLVM_FALLBACK_OBJS=()
LLVM_FALLBACK_MODULES=()
if (( llvm_enabled )); then
    # Map llvm.fallbackModules (file names) to the main object names stage_aot.sh
    # produced, using the same stem sanitization (obj/<safe>.o). Prints one
    # "<module-file><TAB><object-basename>" line per fallback module, sorted.
    _fallback_lines="$(python3 - "$AOT_DIR/aot-manifest.json" <<'PY'
import json
import re
import sys

with open(sys.argv[1], encoding="utf-8") as handle:
    manifest = json.load(handle)
llvm = manifest.get("llvm") or {}
if llvm.get("enabled") is True:
    for item in llvm.get("fallbackModules") or []:
        name = item.get("fileName") if isinstance(item, dict) else item
        if not isinstance(name, str) or not name:
            continue
        stem = name[:-4] if name.lower().endswith(".dll") else name
        safe = re.sub(r"[^A-Za-z0-9_.-]", "_", stem)
        print("%s\t%s.o" % (name, safe))
PY
)"
    if [[ -n "$_fallback_lines" ]]; then
        while IFS=$'\t' read -r _fb_file _fb_obj; do
            [[ -n "$_fb_file" && -n "$_fb_obj" ]] || continue
            LLVM_FALLBACK_MODULES+=("$_fb_file")
            LLVM_FALLBACK_OBJS+=("$_fb_obj")
        done <<< "$_fallback_lines"
    fi
    if (( ${#LLVM_FALLBACK_MODULES[@]} > 0 )); then
        log "LLVM AOT fallback modules (standard Mono AOT backend, no *-llvm.o sidecar): ${LLVM_FALLBACK_MODULES[*]}"
    fi
    if (( ${#llvm_sidecars[@]} == 0 )); then
        error "AOT manifest says LLVM AOT is enabled but no *-llvm.o sidecars exist in $AOT_DIR/obj"
        log "Re-run scripts/stage_aot.sh --llvm to regenerate the objects and sidecars."
        exit 1
    fi
    for _sidecar in "${llvm_sidecars[@]}"; do
        if [[ ! -f "${_sidecar%-llvm.o}.o" ]]; then
            error "LLVM sidecar without its main object: $_sidecar"
            exit 1
        fi
    done
    declare -A LLVM_FALLBACK_OBJ_SET=()
    for _fb_obj in "${LLVM_FALLBACK_OBJS[@]}"; do
        LLVM_FALLBACK_OBJ_SET["$_fb_obj"]=1
        if [[ ! -f "$AOT_DIR/obj/$_fb_obj" ]]; then
            error "aot-manifest.json lists LLVM fallback module object obj/$_fb_obj but it does not exist in $AOT_DIR/obj"
            log "Re-run scripts/stage_aot.sh --llvm so obj/ and aot-manifest.json are generated together."
            exit 1
        fi
        if [[ -f "$AOT_DIR/obj/${_fb_obj%.o}-llvm.o" ]]; then
            error "module $_fb_obj is listed in llvm.fallbackModules but has an LLVM sidecar obj/${_fb_obj%.o}-llvm.o"
            log "The AOT directory mixes LLVM and fallback objects for the same module; re-run scripts/stage_aot.sh --llvm."
            exit 1
        fi
    done
    for _main_obj in "${aot_objects[@]}"; do
        if [[ ! -f "${_main_obj%.o}-llvm.o" ]]; then
            if [[ -n "${LLVM_FALLBACK_OBJ_SET[$(basename "$_main_obj")]:-}" ]]; then
                continue
            fi
            error "main AOT object without its LLVM sidecar: $_main_obj"
            log "Every LLVM-mode module emits <module>.o + <module>-llvm.o, except modules listed in llvm.fallbackModules (standard Mono AOT backend, e.g. 0Harmony.dll, which have no sidecar); re-run scripts/stage_aot.sh --llvm."
            exit 1
        fi
    done
else
    if (( ${#llvm_sidecars[@]} > 0 )); then
        error "found ${#llvm_sidecars[@]} LLVM sidecar object(s) in $AOT_DIR/obj but aot-manifest.json is not an LLVM-mode manifest"
        log "The AOT directory mixes standard and LLVM objects; re-run scripts/stage_aot.sh (standard) or scripts/stage_aot.sh --llvm."
        exit 1
    fi
fi
LLVM_FALLBACK_COUNT=${#LLVM_FALLBACK_MODULES[@]}
if [[ ! -f "$AOT_DIR/mono_aot_modules.h" ]]; then
    error "AOT registration header missing: $AOT_DIR/mono_aot_modules.h"
    log "Re-run scripts/stage_aot.sh to regenerate it."
    exit 3
fi
AOT_DEDUP_MODULE=0
if grep -q 'mono_aot_module_aot_instances_info' "$AOT_DIR/mono_aot_modules.h" 2>/dev/null; then
    AOT_DEDUP_MODULE=1
    if [[ ! -f "$AOT_DIR/obj/aot-instances.dll.o" ]]; then
        error "AOT registration header references the dedup container (mono_aot_module_aot_instances_info) but $AOT_DIR/obj/aot-instances.dll.o is missing"
        log "Re-run scripts/stage_aot.sh --aot-dedup so obj/ and mono_aot_modules.h are generated together."
        exit 1
    fi
fi
if [[ ! -d "$AOT_DIR/romfs" ]]; then
    error "AOT RomFS staging directory missing: $AOT_DIR/romfs"
    log "Run scripts/stage_aot.sh first (it stages the trimmed DLLs and ICU data there)."
    exit 3
fi
if [[ ! -f "$AOT_DIR/romfs/icudt77l.dat" ]]; then
    error "AOT RomFS ICU data missing: $AOT_DIR/romfs/icudt77l.dat"
    log "scripts/stage_aot.sh copies icudt77l.dat from the mono-nx SDK ($SDK_DIR/icu/libnx/share/icu/77.1/icudt77l.dat)."
    log "Re-run scripts/stage_aot.sh with a complete SDK; the launcher config points icu = romfs:/icudt77l.dat."
    exit 3
fi

if [[ ! -d "$NATIVE_DIR" || ! -f "$NATIVE_DIR/Makefile" ]]; then
    error "No launcher Makefile found at $NATIVE_DIR/Makefile"
    log "The default native launcher lives in src/native/ (main.c, shared/, aot_config.ini, Makefile)."
    log "Pass --native-dir PATH or set STARDEWMAPI_NX_NATIVE_DIR to use a launcher Makefile in another directory."
    log "The launcher must: include $AOT_DIR/mono_aot_modules.h, register AOT modules with mono_aot_register_module(),"
    log "link $AOT_DIR/obj/*.o plus mono-nx runtime archives and libnx, then run elf2nro --romfsdir=<romfs>."
    log "Verified so far: devkitPro at $DEVKITPRO, ${#aot_objects[@]} AOT object(s), SDK at $SDK_DIR."
    exit 3
fi

ROMS_STAGE="$OUT_DIR/romfs"
BUILD_STAGE="$OUT_DIR/build"
NATIVE_OVERLAY_STAGE="$PREPARE_DIR/overlay/native"
jobs="${STARDEWMAPI_NX_JOBS:-}"
if [[ -z "$jobs" ]]; then
    jobs="$(nproc 2>/dev/null || printf '2')"
fi

# --- Build info (logged by the launcher at start-up; src/native/build_info.c) ---
# Component versions are resolved from the staged inputs and the toolchain
# where possible; anything left empty is passed as "" and the launcher logs
# "unknown" (direct Makefile builds keep working the same way). Overrides:
# STARDEWMAPI_NX_MONO_NX_SDK_RELEASE, STARDEWMAPI_NX_MONO_NX_SDK_COMMIT,
# STARDEWMAPI_NX_DOTNET_COMMIT, STARDEWMAPI_NX_FAUDIO_VERSION.
BUILD_INFO_MONO_NX_SDK_RELEASE="${STARDEWMAPI_NX_MONO_NX_SDK_RELEASE:-}"
if [[ -z "$BUILD_INFO_MONO_NX_SDK_RELEASE" ]]; then
    if [[ "$SDK_CONFIG" == "Release" ]]; then
        BUILD_INFO_MONO_NX_SDK_RELEASE="$(printf '%s\n' "$STARDEWMAPI_NX_MONO_NX_SDK_URL_DEFAULT" | sed -n 's|.*/releases/download/\([^/]*\)/.*|\1|p')"
        BUILD_INFO_MONO_NX_SDK_RELEASE="${BUILD_INFO_MONO_NX_SDK_RELEASE:-sdk-release-net10}"
    else
        BUILD_INFO_MONO_NX_SDK_RELEASE="rel-3"
    fi
fi
BUILD_INFO_MONO_NX_SDK_COMMIT="${STARDEWMAPI_NX_MONO_NX_SDK_COMMIT:-}"
if [[ -z "$BUILD_INFO_MONO_NX_SDK_COMMIT" && "$BUILD_INFO_MONO_NX_SDK_RELEASE" == "sdk-release-v9023" ]]; then
    # mono-nx foundation-proto @ 1592bdd (docs/research/mono-sdk-release.md)
    BUILD_INFO_MONO_NX_SDK_COMMIT="1592bdd334b7baf283d5e46831345018a516605b"
fi
if [[ -z "$BUILD_INFO_MONO_NX_SDK_COMMIT" && "$BUILD_INFO_MONO_NX_SDK_RELEASE" == "sdk-release-net10" ]]; then
    # mono-nx tag sdk-release-net10 @ 675bcfb (docs/research/mono-dotnet10-port.md)
    BUILD_INFO_MONO_NX_SDK_COMMIT="675bcfb6bc62d63283e5f3e8db0e21371b683973"
fi
BUILD_INFO_DOTNET_COMMIT="${STARDEWMAPI_NX_DOTNET_COMMIT:-}"
if [[ -z "$BUILD_INFO_DOTNET_COMMIT" && "$BUILD_INFO_MONO_NX_SDK_RELEASE" == "sdk-release-v9023" ]]; then
    # dotnet_runtime libnx-v9.0.23 @ 4ccf7cb0d, tag sdk-release-v9023 (docs/research/mono-sdk-release.md)
    BUILD_INFO_DOTNET_COMMIT="4ccf7cb0dec725094c2b55ea9300c075a4ec1867"
fi
if [[ -z "$BUILD_INFO_DOTNET_COMMIT" && "$BUILD_INFO_MONO_NX_SDK_RELEASE" == "sdk-release-net10" ]]; then
    # dotnet_runtime libnx-net10 @ 3d5179750, tag sdk-release-net10 (docs/research/mono-dotnet10-port.md)
    BUILD_INFO_DOTNET_COMMIT="3d517975063c2f0ef9ba5beb3a73a25500339fd5"
fi

# .NET runtime (BCL) version: the CoreLib staged into RomFS, else the SDK's.
# mono stamps VERSION right after the fixed FULL_VERSION placeholder 42.42.42.42424.
BUILD_INFO_SDK_TFM="$(mono_nx_sdk_tfm_for "$SDK_DIR" "$SDK_CONFIG" 2>/dev/null || printf 'net9.0')"
BUILD_INFO_DOTNET_VERSION=""
_build_info_corelib=""
for _f in "$AOT_DIR/romfs/System.Private.CoreLib.dll" \
          "$SDK_DIR/dotnet_runtime/artifacts/bin/mono/libnx.arm64.$SDK_CONFIG/System.Private.CoreLib.dll" \
          "$SDK_DIR/dotnet_runtime/artifacts/bin/runtime/$BUILD_INFO_SDK_TFM-libnx-$SDK_CONFIG-arm64/System.Private.CoreLib.dll" \
          "$SDK_DIR/dotnet_runtime/artifacts/bin/runtime/net9.0-libnx-$SDK_CONFIG-arm64/System.Private.CoreLib.dll"; do
    if [[ -f "$_f" ]]; then
        _build_info_corelib="$_f"
        break
    fi
done
if [[ -n "$_build_info_corelib" ]] && command -v strings >/dev/null 2>&1; then
    BUILD_INFO_DOTNET_VERSION="$(strings -a "$_build_info_corelib" 2>/dev/null | awk 'prev == "42.42.42.42424" && !found && /^[0-9]+\.[0-9]+\.[0-9]+(\.[0-9]+)?(-[A-Za-z0-9._+-]+)?$/ { print; found = 1 } { prev = $0 }' || true)"
fi

# MonoGame compat DLL (staged RomFS, else patch stage, else the compat build).
# Its managed assembly version sits next to the "MonoGame.Framework" metadata string.
BUILD_INFO_MONOGAME_VERSION=""
BUILD_INFO_MONOGAME_SHA256=""
_build_info_monogame=""
for _f in "$AOT_DIR/romfs/MonoGame.Framework.dll" \
          "$PATCH_DIR/romfs/MonoGame.Framework.dll" \
          "$PATCH_DIR/game/managed/MonoGame.Framework.dll" \
          "$NATIVE_DIR/monogame-compat/out/MonoGame.Framework.dll"; do
    if [[ -f "$_f" ]]; then
        _build_info_monogame="$_f"
        break
    fi
done
if [[ -n "$_build_info_monogame" ]]; then
    BUILD_INFO_MONOGAME_SHA256="$(sha256 "$_build_info_monogame")"
    if command -v strings >/dev/null 2>&1; then
        BUILD_INFO_MONOGAME_VERSION="$(strings -a "$_build_info_monogame" 2>/dev/null | awk '
            /^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$/ && $0 != "42.42.42.42424" && $0 != "42.42.42.42" { cand = $0; next }
            $0 == "MonoGame.Framework" && cand != "" { print cand; found = 1; exit }
        ' || true)"
    fi
fi

# FAudio: the launcher logs FAudioLinkedVersion() at runtime; this is only
# the compile-time fallback when the runtime reports 0.
BUILD_INFO_FAUDIO_VERSION="${STARDEWMAPI_NX_FAUDIO_VERSION:-}"

# turbo-switch-vulkan (NVK/Mesa libvulkan.a): VALIDATION.json next to lib/.
BUILD_INFO_TURBO_VERSION=""
BUILD_INFO_TURBO_VARIANT=""
BUILD_INFO_MESA_VERSION=""
if [[ -n "${VULKAN_LIB_DIR:-}" ]]; then
    _build_info_validation="$(dirname "$VULKAN_LIB_DIR")/VALIDATION.json"
    if [[ ! -f "$_build_info_validation" && -f "$VULKAN_LIB_DIR/VALIDATION.json" ]]; then
        _build_info_validation="$VULKAN_LIB_DIR/VALIDATION.json"
    fi
    if [[ -f "$_build_info_validation" ]]; then
        BUILD_INFO_TURBO_VERSION="$(sed -n 's/^[[:space:]]*"version"[[:space:]]*:[[:space:]]*"\([^"]*\)".*$/\1/p' "$_build_info_validation" | head -n 1 || true)"
        BUILD_INFO_TURBO_VARIANT="$(sed -n 's/^[[:space:]]*"variant"[[:space:]]*:[[:space:]]*"\([^"]*\)".*$/\1/p' "$_build_info_validation" | head -n 1 || true)"
        BUILD_INFO_MESA_VERSION="$(sed -n 's/^[[:space:]]*"mesa_version"[[:space:]]*:[[:space:]]*"\([^"]*\)".*$/\1/p' "$_build_info_validation" | head -n 1 || true)"
    fi
fi
# Vulkan headers version (VK_HEADER_VERSION_COMPLETE VK_MAKE_API_VERSION(variant, major, minor, VK_HEADER_VERSION)).
BUILD_INFO_VULKAN_VERSION=""
if [[ -n "${VULKAN_HEADERS_DIR:-}" && -f "$VULKAN_HEADERS_DIR/include/vulkan/vulkan_core.h" ]]; then
    _build_info_vk="$VULKAN_HEADERS_DIR/include/vulkan/vulkan_core.h"
    _vk_line="$(grep -m 1 '^#define VK_HEADER_VERSION_COMPLETE ' "$_build_info_vk" || true)"
    _vk_major="$(printf '%s\n' "$_vk_line" | sed -n 's/.*VK_MAKE_API_VERSION([^,]*, *\([0-9][0-9]*\), *[0-9][0-9]*,.*/\1/p')"
    _vk_minor="$(printf '%s\n' "$_vk_line" | sed -n 's/.*VK_MAKE_API_VERSION([^,]*, *[0-9][0-9]*, *\([0-9][0-9]*\),.*/\1/p')"
    _vk_patch="$(sed -n 's/^#define VK_HEADER_VERSION \([0-9][0-9]*\).*/\1/p' "$_build_info_vk" | head -n 1 || true)"
    if [[ -n "$_vk_major" && -n "$_vk_minor" && -n "$_vk_patch" ]]; then
        BUILD_INFO_VULKAN_VERSION="$((10#$_vk_major)).$((10#$_vk_minor)).$((10#$_vk_patch))"
    fi
fi

# libnx version from the devkitPro pacman database.
BUILD_INFO_LIBNX_VERSION=""
for _f in "${DEVKITPRO:-/opt/devkitpro}"/pacman/var/lib/pacman/local/libnx-*/desc; do
    if [[ -f "$_f" ]]; then
        BUILD_INFO_LIBNX_VERSION="$(sed -n '/^%VERSION%$/{n;p;q;}' "$_f" || true)"
        break
    fi
done

make_args=(
    "TARGET=StardewMAPI-nx"
    "APP_TITLE=$TITLE"
    "APP_AUTHOR=$AUTHOR"
    "APP_VERSION=$VERSION"
    "APP_TITLE_ID=$TITLE_ID"
    "MONO_NX_SDK=$SDK_DIR"
    "MONO_NX_ROOT=$SDK_DIR/dotnet_runtime"
    "MONO_NX_CONFIG=$SDK_CONFIG"
    "AOT_DIR=$AOT_DIR"
    "AOT_OBJECTS=$AOT_DIR/obj"
    "AOT_HEADER=$AOT_DIR/mono_aot_modules.h"
    "ROMFS_DIR=$ROMS_STAGE"
    "ROMFS=$ROMS_STAGE"
    "OVERLAY_DIR=$PREPARE_DIR/overlay"
    "NATIVE_OVERLAY_DIR=$NATIVE_OVERLAY_STAGE"
    "OUT_DIR=$OUT_DIR"
    "BUILD_DIR=$BUILD_STAGE"
    "BUILD_INFO_MONO_NX_SDK_RELEASE=$BUILD_INFO_MONO_NX_SDK_RELEASE"
    "BUILD_INFO_MONO_NX_SDK_COMMIT=$BUILD_INFO_MONO_NX_SDK_COMMIT"
    "BUILD_INFO_DOTNET_VERSION=$BUILD_INFO_DOTNET_VERSION"
    "BUILD_INFO_DOTNET_COMMIT=$BUILD_INFO_DOTNET_COMMIT"
    "BUILD_INFO_MONOGAME_VERSION=$BUILD_INFO_MONOGAME_VERSION"
    "BUILD_INFO_MONOGAME_SHA256=$BUILD_INFO_MONOGAME_SHA256"
    "BUILD_INFO_FAUDIO_VERSION=$BUILD_INFO_FAUDIO_VERSION"
    "BUILD_INFO_VULKAN_VERSION=$BUILD_INFO_VULKAN_VERSION"
    "BUILD_INFO_TURBO_VERSION=$BUILD_INFO_TURBO_VERSION"
    "BUILD_INFO_TURBO_VARIANT=$BUILD_INFO_TURBO_VARIANT"
    "BUILD_INFO_MESA_VERSION=$BUILD_INFO_MESA_VERSION"
    "BUILD_INFO_LIBNX_VERSION=$BUILD_INFO_LIBNX_VERSION"
)
if [[ -n "$ICON" ]]; then
    make_args+=("ICON=$ICON")
fi
# Patch-stage P/Invoke stubs: scripts/stage_patch.sh v2 generates
# <patch>/native-stubs/{pinvoke_stubs.c,pinvoke_stubs.h}. Pick the C source up
# automatically and append it to the forwarded EXTRA_SOURCES (caller-provided
# EXTRA_SOURCES are kept), adding its directory to EXTRA_CFLAGS for the
# header. STARDEWMAPI_NX_PINVOKE_STUBS=0 disables the auto-detection.
PATCH_PINVOKE_STUBS_DIR="$PATCH_DIR/native-stubs"
PATCH_PINVOKE_STUBS="$PATCH_PINVOKE_STUBS_DIR/pinvoke_stubs.c"
patch_pinvoke_stubs_auto=0
if [[ -f "$PATCH_PINVOKE_STUBS" && "${STARDEWMAPI_NX_PINVOKE_STUBS:-1}" != "0" ]]; then
    case " ${EXTRA_SOURCES:-} " in
        *"$PATCH_PINVOKE_STUBS"*) ;;
        *)
            EXTRA_SOURCES="${EXTRA_SOURCES:-}${EXTRA_SOURCES:+ }$PATCH_PINVOKE_STUBS"
            patch_pinvoke_stubs_auto=1
            ;;
    esac
    case " ${EXTRA_CFLAGS:-} " in
        *"-I$PATCH_PINVOKE_STUBS_DIR"*) ;;
        *) EXTRA_CFLAGS="${EXTRA_CFLAGS:-}${EXTRA_CFLAGS:+ }-I$PATCH_PINVOKE_STUBS_DIR" ;;
    esac
fi
if (( patch_pinvoke_stubs_auto )); then
    log "Patch-stage P/Invoke stubs: $PATCH_PINVOKE_STUBS (auto-added to EXTRA_SOURCES; -I$PATCH_PINVOKE_STUBS_DIR)"
fi

if [[ -f "$(stage_dir_for "$WORKDIR" bake)/bake.json" || -f "$AOT_DIR/romfs/BakedMods.dll" ]]; then
    if [[ -n "${DEFAULT_ASSEMBLY:-}" && "${DEFAULT_ASSEMBLY}" != "/BakedMods.dll" ]]; then
        die "LINK_HOOK_OVERRIDES_BAKED_BOOTSTRAP: DEFAULT_ASSEMBLY=${DEFAULT_ASSEMBLY} would override /BakedMods.dll for a baked build (SMAPI and all baked mods would be skipped); unset DEFAULT_ASSEMBLY or set it to /BakedMods.dll"
    fi
    DEFAULT_ASSEMBLY="/BakedMods.dll"
fi

# Forward optional launcher hooks from the environment only when set, so the
# Makefile defaults stay in control. Documented in src/native/README.md.
for hook_var in \
    DEFAULT_ASSEMBLY LAUNCHER_LOG \
    EXTRA_SOURCES EXTRA_CFLAGS EXTRA_LDFLAGS EXTRA_LIBS \
    MGRUNTIME_LIB_DIR MGRUNTIME_INCLUDE_DIR \
    VULKAN_LIB_DIR VULKAN_HEADERS_DIR; do
    if [[ -n "${!hook_var:-}" ]]; then
        make_args+=("${hook_var}=${!hook_var}")
    fi
done
make_cmd=(make -C "$NATIVE_DIR" -j "$jobs" "${make_args[@]}")

if (( DRY_RUN )); then
    log "dry-run: would stage RomFS at $ROMS_STAGE from $AOT_DIR/romfs, $PATCH_DIR/romfs, $PREPARE_DIR/overlay/romfs"
    log "dry-run: make command:"
    printf '  '
    printf '%q ' "${make_cmd[@]}"
    printf '\n'
    exit 0
fi

rm -rf "$OUT_DIR"
mkdir -p "$OUT_DIR" "$ROMS_STAGE" "$BUILD_STAGE"

# RomFS stage = AOT-trimmed DLLs/ICU data, then patch-stage additions, then overlay.
if [[ -d "$AOT_DIR/romfs" ]]; then
    cp -a "$AOT_DIR/romfs/." "$ROMS_STAGE/"
fi
if [[ -d "$PATCH_DIR/romfs" ]]; then
    cp -a "$PATCH_DIR/romfs/." "$ROMS_STAGE/"
fi
if [[ -d "$PREPARE_DIR/overlay/romfs" ]]; then
    cp -a "$PREPARE_DIR/overlay/romfs/." "$ROMS_STAGE/"
fi

log "Work directory: $WORKDIR"
log "devkitPro: $DEVKITPRO"
log "mono-nx SDK: $SDK_DIR ($SDK_CONFIG configuration)"
if (( llvm_enabled )); then
    if (( LLVM_FALLBACK_COUNT > 0 )); then
        log "AOT objects: ${#aot_objects[@]} main + ${#llvm_sidecars[@]} LLVM sidecar(s) (LLVM AOT mode; ${LLVM_FALLBACK_COUNT} standard-backend fallback module(s) without sidecar: ${LLVM_FALLBACK_MODULES[*]})"
    else
        log "AOT objects: ${#aot_objects[@]} main + ${#llvm_sidecars[@]} LLVM sidecar(s) (LLVM AOT mode)"
    fi
else
    log "AOT objects: ${#aot_objects[@]}"
fi
if (( AOT_DEDUP_MODULE )); then
    log "AOT dedup container: aot-instances (obj/aot-instances.dll.o$( (( llvm_enabled )) && printf ' + obj/aot-instances.dll-llvm.o' || true ), registered as mono_aot_module_aot_instances_info)"
fi
log "RomFS stage: $ROMS_STAGE ($(dir_file_count "$ROMS_STAGE") files, $(dir_byte_count "$ROMS_STAGE") bytes)"
log "Native launcher: $NATIVE_DIR"
if [[ -d "$NATIVE_OVERLAY_STAGE" ]]; then
    log "Native overlay: $NATIVE_OVERLAY_STAGE ($(dir_file_count "$NATIVE_OVERLAY_STAGE") files)"
fi
log "Link stage: $OUT_DIR"

set +e
"${make_cmd[@]}" 2>&1 | tee "$OUT_DIR/build.log"
make_status="${PIPESTATUS[0]}"
set -e
if (( make_status != 0 )); then
    error "launcher make failed with exit code $make_status (log: $OUT_DIR/build.log)"
    exit "$make_status"
fi

NRO_PATH="$OUT_DIR/StardewMAPI-nx.nro"
if [[ ! -f "$NRO_PATH" && -f "$NATIVE_DIR/StardewMAPI-nx.nro" ]]; then
    cp "$NATIVE_DIR/StardewMAPI-nx.nro" "$NRO_PATH"
fi
if [[ ! -f "$NRO_PATH" ]]; then
    error "launcher make succeeded but did not produce $NRO_PATH"
    log "The Makefile contract requires \$OUT_DIR/StardewMAPI-nx.nro (or StardewMAPI-nx.nro in $NATIVE_DIR)."
    exit 1
fi
if [[ ! -s "$NRO_PATH" ]]; then
    error "NRO output is empty: $NRO_PATH"
    exit 1
fi
# Standard NRO layout (switch-tools elf2nro): 0x10-byte NroStart followed by
# NroHeader.Magic == "NRO0". Offset 0 is tolerated with a warning for
# compatibility with the early in-repo packaging prototype.
nro_magic_offset="$(detect_nro_magic_offset "$NRO_PATH" || true)"
if [[ -z "$nro_magic_offset" ]]; then
    die "output does not look like a Switch NRO (expected NRO0 at offset 0x10): $NRO_PATH"
fi
if [[ "$nro_magic_offset" == "0" ]]; then
    warn "NRO0 found at offset 0 instead of the standard elf2nro offset 0x10; accepting for compatibility."
fi

ELF_PATH="$OUT_DIR/StardewMAPI-nx.elf"
MAP_PATH="$OUT_DIR/StardewMAPI-nx.map"
if [[ ! -f "$ELF_PATH" && -f "$NATIVE_DIR/StardewMAPI-nx.elf" ]]; then
    cp "$NATIVE_DIR/StardewMAPI-nx.elf" "$ELF_PATH"
fi

# --- Mandatory Switch hooks (system OSK + SaltyNX NX-FPS publisher) -----------
# Both features are automatic in every CLI/GUI build, without toggles:
#   * switch-osk GamePatcher pass -> OskBridge -> stmapi_show_keyboard in
#     src/native/switch_osk.c (libnx swkbd = Nintendo Switch system keyboard);
#   * MGG_SwitchFps_OnPresent in libmgruntime.a (monogame-salty-fps.patch)
#     publishes every presented frame to the SaltyNX NX-FPS shared block read
#     by Status Monitor / FPS overlays (system FPS counter).
# Fail the link when a stale libmgruntime.a or a missing launcher object drops
# either symbol, so GUI/release payloads cannot silently ship without them.
if [[ -f "$ELF_PATH" ]] && command -v "${CROSS_PREFIX}nm" >/dev/null 2>&1; then
    # Capture the whole symbol list once and match with [[ ... ]] (no `... | grep -q`:
    # under `set -o pipefail` grep -q exits early, the writer gets SIGPIPE and a
    # present symbol would look missing).
    _defined_syms=$'\n'$("${CROSS_PREFIX}nm" --defined-only "$ELF_PATH" 2>/dev/null | awk 'NF >= 3 { print $3 }')$'\n'
    if [[ -n "${MGRUNTIME_LIB_DIR:-}" && "$_defined_syms" != *$'\nMGG_SwitchFps_OnPresent'$'\n'* ]]; then
        error "linked ELF lacks MGG_SwitchFps_OnPresent: libmgruntime.a was built without monogame-salty-fps.patch (SaltyNX system FPS counter would be missing)"
        exit 1
    fi
    if [[ -f "$PATCH_DIR/patch.json" ]] && grep -q '"pass": "switch-osk"' "$PATCH_DIR/patch.json" 2>/dev/null \
        && [[ "$_defined_syms" != *$'\nstmapi_show_keyboard'$'\n'* ]]; then
        error "linked ELF lacks stmapi_show_keyboard although patch.json enables switch-osk: src/native/switch_osk.c is not linked (Switch system keyboard would be missing)"
        exit 1
    fi
fi

# --- CALL26 layout (measured from the linked ELF) ----------------------------
# Mono AOT method tables hold one R_AARCH64_CALL26 branch word per method
# (method_addresses .. method_addresses_end, one table per module).
# scripts/stage_aot.sh renames the AOT .data.rel.ro table sections to
# .text.mono_aot_tables, so libnx switch.ld places each module's table next to
# its own code in .text: every entry stays a direct branch within the module's
# code span (measured max ~12 MiB, independent of total .text). Older object
# sets keep .data.rel.ro, which src/native/aot-method-tables.ld moves to
# .mono_aot_method_tables before .rodata; that layout is limited to the 128 MiB
# window. Measure the real method-table words (max displacement, targets that
# are linker veneer symbols) and report them in link-manifest.json call26.
# See docs/research/call26-mitigation.md.
CALL26_WINDOW_BYTES=134217728
CALL26_TEXT_BYTES=""
CALL26_TEXT_ADDR=""
CALL26_TABLES_SECTION=""
CALL26_TABLES_ADDR=""
CALL26_TABLES_BYTES=""
CALL26_TABLES_BYTES_TOTAL=""
CALL26_TABLES_END=""
CALL26_HEADROOM_BYTES=""
CALL26_STATUS="unknown"
CALL26_LAYOUT="unknown"
CALL26_TABLE_ENTRIES=""
CALL26_MAX_DISP=""
CALL26_VENEER_TARGETS=""
CALL26_VENEERS=""
if [[ -f "$ELF_PATH" ]] && command -v "${CROSS_PREFIX}nm" >/dev/null 2>&1; then
    CALL26_VENEERS="$("${CROSS_PREFIX}nm" "$ELF_PATH" 2>/dev/null | grep -cE ' [tT] __[^ ]*_veneer$' || true)"
    [[ "$CALL26_VENEERS" =~ ^[0-9]+$ ]] || CALL26_VENEERS=0
fi
if [[ -f "$ELF_PATH" ]] && command -v "${CROSS_PREFIX}size" >/dev/null 2>&1; then
    _size_out="$("${CROSS_PREFIX}size" -A "$ELF_PATH" 2>/dev/null || true)"
    _layout="$(printf '%s\n' "$_size_out" | awk '
        $1 == ".text" && text == "" { text = $2; textaddr = $3 }
        $1 == ".mono_aot_method_tables" && mt == "" { mt = $2; mtaddr = $3; mtsection = ".mono_aot_method_tables" }
        $1 == ".data.rel.ro" && dr == "" { dr = $2; draddr = $3 }
        END {
            if (mtsection == "" && dr != "") { mt = dr; mtaddr = draddr; mtsection = ".data.rel.ro" }
            if (text != "" && mt != "" && mtaddr != "") printf "%s %s %s %s %s\n", text, textaddr, mt, mtaddr, mtsection
        }')"
    if [[ -n "$_layout" ]]; then
        read -r CALL26_TEXT_BYTES CALL26_TEXT_ADDR CALL26_TABLES_BYTES CALL26_TABLES_ADDR CALL26_TABLES_SECTION <<< "$_layout"
    fi
fi
# Decode every method_addresses table word: BL opcode, |target - entry| and
# whether the target is a linker veneer symbol (must be 0: the Mono runtime
# decodes method_addresses entries directly to method code on libnx; only
# TARGET_APPLE_MOBILE follows linker branch islands in mono_aot_get_plt_entry /
# method_address_resolve). Modules without method bodies (method_addresses ==
# method_addresses_end) are skipped instead of aborting the whole measurement.
CALL26_MEASURED=0
if [[ -f "$ELF_PATH" ]]; then
    if ! command -v python3 >/dev/null 2>&1 || ! command -v "${CROSS_PREFIX}readelf" >/dev/null 2>&1; then
        if [[ "${CALL26_ALLOW_UNMEASURED:-0}" == "1" ]]; then
            warn "CALL26 measurement skipped (python3 or ${CROSS_PREFIX}readelf missing; allowed by CALL26_ALLOW_UNMEASURED=1)"
        else
            error "CALL26 measurement requires python3 and ${CROSS_PREFIX}readelf in PATH (or set CALL26_ALLOW_UNMEASURED=1 for a diagnostics-only link)"
            exit 1
        fi
    else
    set +e
    _c26_measure="$(python3 - "$ELF_PATH" "${CROSS_PREFIX}nm" "${CROSS_PREFIX}readelf" <<'PY'
import re, struct, subprocess, sys
elf, nm_bin, readelf_bin = sys.argv[1:4]
nm = subprocess.run([nm_bin, '-n', '--defined-only', elf], capture_output=True, text=True).stdout
starts = []; ends = []; veneers = set()
for line in nm.splitlines():
    parts = line.split()
    if len(parts) != 3:
        continue
    try:
        addr = int(parts[0], 16)
    except ValueError:
        continue
    if parts[2] == 'method_addresses':
        starts.append(addr)
    elif parts[2] == 'method_addresses_end':
        ends.append(addr)
    elif parts[2].endswith('_veneer'):
        veneers.add(addr)
starts.sort(); ends.sort()
if not starts or len(starts) != len(ends):
    print('MISSING'); raise SystemExit(0)
pairs = [(s, e) for s, e in zip(starts, ends) if e > s]
secs = []
rx = re.compile(r'^\s*\[\s*\d+\]\s+(\S+)\s+(\S+)\s+([0-9a-fA-F]+)\s+([0-9a-fA-F]+)\s+([0-9a-fA-F]+)\s+\S+\s+(\S*)')
for line in subprocess.run([readelf_bin, '-W', '-S', elf], capture_output=True, text=True).stdout.splitlines():
    m = rx.match(line)
    if not m:
        continue
    typ = m.group(2)
    addr, off, size = int(m.group(3), 16), int(m.group(4), 16), int(m.group(5), 16)
    # only allocated sections can hold runtime method-table words (skip .debug_* etc.)
    if 'A' not in m.group(6) or typ in ('NULL', 'NOBITS') or size == 0:
        continue
    secs.append((addr, addr + size, off))
secs.sort()
data = open(elf, 'rb').read()
def read_words(start, end):
    for a, b, off in secs:
        if a <= start and end <= b:
            return struct.unpack_from('<%dI' % ((end - start) // 4), data, off + (start - a))
    return None
entries = bad = maxd = vt = tbytes = 0
ok = True
for s, e in pairs:
    words = read_words(s, e)
    if words is None:
        ok = False; break
    tbytes += e - s
    for i, w in enumerate(words):
        if w == 0:
            continue
        if ((w >> 26) & 0x3f) != 0x25:
            bad += 1; continue
        addr = s + i * 4
        imm = w & 0x03ffffff
        if imm & 0x02000000:
            imm -= 0x04000000
        tgt = addr + imm * 4
        d = abs(tgt - addr)
        if d > maxd:
            maxd = d
        entries += 1
        if tgt in veneers:
            vt += 1
if not ok:
    print('MISSING'); raise SystemExit(0)
# Report total number of method-table modules plus the usable (non-empty) ones:
# OK <modules> <entries> <bad> <maxdisp> <veneertargets> <tableStart> <tableEnd> <bytes> <veneers>
table_start = min(s for s, _ in zip(starts, ends))
table_end = max(ends)
print('OK %d %d %d %d %d %d %d %d %d' % (len(starts), entries, bad, maxd, vt, table_start, table_end, tbytes, len(veneers)))
PY
)"
    _c26_rc=$?
    set -e
    if (( _c26_rc == 0 )) && [[ "$_c26_measure" == OK* ]]; then
        CALL26_MEASURED=1
        read -r _c26_tag _c26_modules CALL26_TABLE_ENTRIES _c26_bad CALL26_MAX_DISP CALL26_VENEER_TARGETS _c26_table_start _c26_table_end CALL26_TABLES_BYTES_TOTAL _c26_nveneers <<< "$_c26_measure"
    elif [[ "${CALL26_ALLOW_UNMEASURED:-0}" == "1" ]]; then
        warn "CALL26 measurement failed (${_c26_measure:-exit $_c26_rc}); continuing because CALL26_ALLOW_UNMEASURED=1"
    else
        error "CALL26 measurement failed (${_c26_measure:-exit $_c26_rc}); refusing to link without CALL26 gating (set CALL26_ALLOW_UNMEASURED=1 only for diagnostics)"
        exit 1
    fi
    fi
fi
if [[ -n "$CALL26_TEXT_BYTES" ]]; then
    if [[ -n "$CALL26_MAX_DISP" && "$CALL26_TABLES_SECTION" != ".mono_aot_method_tables" ]]; then
        # co-located layout: method tables are embedded in .text (.text.mono_aot_tables)
        CALL26_LAYOUT="colocated"
        CALL26_TABLES_SECTION=".text"
        CALL26_TABLES_ADDR="$_c26_table_start"
        CALL26_TABLES_BYTES="$CALL26_TABLES_BYTES_TOTAL"
        CALL26_TABLES_END="$_c26_table_end"
        CALL26_HEADROOM_BYTES=$(( CALL26_WINDOW_BYTES - CALL26_MAX_DISP ))
        if (( _c26_bad > 0 || CALL26_VENEER_TARGETS > 0 || CALL26_MAX_DISP > CALL26_WINDOW_BYTES )); then
            CALL26_STATUS="over"
        elif (( CALL26_HEADROOM_BYTES < 8 * 1024 * 1024 )); then
            CALL26_STATUS="tight"
        else
            CALL26_STATUS="ok"
        fi
    elif [[ -n "$CALL26_TABLES_ADDR" && -n "$CALL26_TABLES_BYTES" ]]; then
        # legacy layout: tables in .mono_aot_method_tables or .data.rel.ro
        CALL26_LAYOUT="section"
        CALL26_TABLES_END=$(( CALL26_TABLES_ADDR + CALL26_TABLES_BYTES ))
        CALL26_HEADROOM_BYTES=$(( CALL26_WINDOW_BYTES - CALL26_TABLES_END ))
        if (( CALL26_HEADROOM_BYTES < 0 )); then
            if (( ${CALL26_VENEER_TARGETS:-0} > 0 )); then CALL26_STATUS="veneered"; else CALL26_STATUS="over"; fi
        elif (( CALL26_HEADROOM_BYTES < 8 * 1024 * 1024 )); then
            CALL26_STATUS="tight"
        else
            CALL26_STATUS="ok"
        fi
    fi
fi
if [[ -n "$CALL26_HEADROOM_BYTES" ]]; then
    log "CALL26 layout: ${CALL26_LAYOUT}, ELF .text ${CALL26_TEXT_BYTES} B, method tables ${CALL26_TABLES_BYTES} B @ ${CALL26_TABLES_ADDR} (end ${CALL26_TABLES_END} B), entries ${CALL26_TABLE_ENTRIES:-?}, max displacement ${CALL26_MAX_DISP:-?} B, veneer targets ${CALL26_VENEER_TARGETS:-?}, linker veneers ${CALL26_VENEERS:-?}, headroom ${CALL26_HEADROOM_BYTES} B (~$(( CALL26_HEADROOM_BYTES / 1048576 )) MiB), status ${CALL26_STATUS}"
    if [[ "$CALL26_STATUS" == "over" || "$CALL26_STATUS" == "veneered" ]] && [[ "${CALL26_ALLOW_OVER:-0}" != "1" ]]; then
        error "CALL26 layout is '${CALL26_STATUS}': the linked ELF cannot run reliably on the Switch Mono runtime (the runtime decodes method_addresses directly and does not follow linker veneers). Re-run stage_aot.sh so method tables are co-located (.text.mono_aot_tables) with each module's code or reduce the AOT scope; see docs/research/call26-mitigation.md. Set CALL26_ALLOW_OVER=1 only for diagnostics."
        if [[ "$CALL26_STATUS" == "over" ]]; then
            error "CALL26 details: max displacement ${CALL26_MAX_DISP:-?} B, veneer targets ${CALL26_VENEER_TARGETS:-0}, layout ${CALL26_LAYOUT}"
        else
            error "CALL26 details: legacy layout, method-table entries beyond 128 MiB resolved through ${CALL26_VENEER_TARGETS:-?} linker veneer targets; layout ${CALL26_LAYOUT}"
        fi
        # Do not leave a packable NRO/ELF behind when the link is rejected.
        rm -f "$NRO_PATH" "$ELF_PATH"
        exit 1
    fi
    if [[ "$CALL26_STATUS" == "over" ]]; then
        if [[ "${CALL26_VENEER_TARGETS:-0}" != "0" ]]; then
            warn "CALL26: ${CALL26_VENEER_TARGETS} method-table entries target linker veneers; the Mono runtime decodes method_addresses directly to code and does not follow veneers on libnx (PLT resolution/unwind break). A module's own code span likely exceeds 128 MiB; see docs/research/call26-mitigation.md."
        else
            warn "CALL26 layout over the 128 MiB window (max displacement ${CALL26_MAX_DISP:-?} B). Re-run stage_aot.sh so method tables are co-located (.text.mono_aot_tables) with each module's code, or shrink AOT .text (docs/research/call26-mitigation.md)."
        fi
    elif [[ "$CALL26_STATUS" == "tight" ]]; then
        warn "CALL26 layout tight: max method-table displacement ${CALL26_MAX_DISP:-?} B leaves less than 8 MiB below 128 MiB (a module's code span is approaching the CALL26 reach); headroom ${CALL26_HEADROOM_BYTES} B (~$(( CALL26_HEADROOM_BYTES / 1048576 )) MiB). See docs/research/call26-mitigation.md."
    elif [[ "$CALL26_STATUS" == "veneered" ]]; then
        warn "CALL26 legacy layout: method-table entries beyond 128 MiB were resolved by linker veneers (${CALL26_VENEER_TARGETS:-?} targets); the Mono runtime does not expect veneers in method_addresses on libnx (PLT resolution can assert). Re-run stage_aot.sh to co-locate tables in .text (docs/research/call26-mitigation.md)."
    fi
fi

LLVM_SIDECAR_BYTES=0
if (( llvm_enabled )); then
    for _sidecar in "${llvm_sidecars[@]}"; do
        LLVM_SIDECAR_BYTES=$(( LLVM_SIDECAR_BYTES + $(file_size "$_sidecar") ))
    done
fi

log "Writing $OUT_DIR/link-manifest.json"
{
    printf '{\n'
    printf '  "schema": "stardewmapi-nx.link/1",\n'
    printf '  "status": "complete",\n'
    printf '  "generatedAt": "%s",\n' "$(utc_now)"
    printf '  "devkitpro": "%s",\n' "$(json_escape "$DEVKITPRO")"
    printf '  "devkitproImagePin": "%s",\n' "$STARDEWMAPI_NX_DEVKITPRO_IMAGE_DEFAULT"
    printf '  "sdk": "%s",\n' "$(json_escape "$SDK_DIR")"
    printf '  "sdkConfig": "%s",\n' "$SDK_CONFIG"
    printf '  "nativeDir": "%s",\n' "$(json_escape "$NATIVE_DIR")"
    printf '  "title": "%s",\n' "$(json_escape "$TITLE")"
    printf '  "author": "%s",\n' "$(json_escape "$AUTHOR")"
    printf '  "version": "%s",\n' "$(json_escape "$VERSION")"
    printf '  "titleId": "%s",\n' "$TITLE_ID"
    printf '  "aotManifestSha256": "%s",\n' "$(sha256 "$AOT_DIR/aot-manifest.json")"
    printf '  "aotObjects": %s,\n' "${#aot_objects[@]}"
    if (( AOT_DEDUP_MODULE )); then
        printf '  "aotDedup": true,\n'
    else
        printf '  "aotDedup": false,\n'
    fi
    if (( llvm_enabled )); then
        _llvm_fallback_json=""
        if (( LLVM_FALLBACK_COUNT > 0 )); then
            _llvm_fallback_json=', "fallbackModules": ['
            _fb_sep=""
            for _fb_file in "${LLVM_FALLBACK_MODULES[@]}"; do
                _llvm_fallback_json="${_llvm_fallback_json}${_fb_sep}\"$(json_escape "$_fb_file")\""
                _fb_sep=", "
            done
            _llvm_fallback_json="${_llvm_fallback_json}]"
        fi
        printf '  "llvm": {"enabled": true, "backend": "llvm", "sidecars": %s, "sidecarBytes": %s%s},\n' "${#llvm_sidecars[@]}" "$LLVM_SIDECAR_BYTES" "$_llvm_fallback_json"
    fi
    printf '  "romfs": "romfs",\n'
    printf '  "romfsFiles": %s,\n' "$(dir_file_count "$ROMS_STAGE")"
    printf '  "romfsBytes": %s,\n' "$(dir_byte_count "$ROMS_STAGE")"
    printf '  "nroMagicOffset": %s,\n' "$nro_magic_offset"
    printf '  "call26": {"windowBytes": %s, "layout": "%s", "textBytes": %s, "textAddress": %s, "methodTablesSection": "%s", "methodTablesAddress": %s, "methodTablesBytes": %s, "tablesEnd": %s, "headroomBytes": %s, "tableEntries": %s, "maxDisplacementBytes": %s, "veneerTargets": %s, "veneers": %s, "status": "%s"},\n' \
        "$CALL26_WINDOW_BYTES" "${CALL26_LAYOUT:-unknown}" "${CALL26_TEXT_BYTES:-0}" "${CALL26_TEXT_ADDR:-0}" "${CALL26_TABLES_SECTION:-unknown}" "${CALL26_TABLES_ADDR:-0}" "${CALL26_TABLES_BYTES:-0}" "${CALL26_TABLES_END:-0}" "${CALL26_HEADROOM_BYTES:-0}" "${CALL26_TABLE_ENTRIES:-0}" "${CALL26_MAX_DISP:-0}" "${CALL26_VENEER_TARGETS:-0}" "${CALL26_VENEERS:-0}" "$CALL26_STATUS"
    printf '  "nro": {"path": "StardewMAPI-nx.nro", "bytes": %s, "sha256": "%s"},\n' "$(file_size "$NRO_PATH")" "$(sha256 "$NRO_PATH")"
    if [[ -f "$ELF_PATH" ]]; then
        printf '  "elf": {"path": "StardewMAPI-nx.elf", "bytes": %s, "sha256": "%s"},\n' "$(file_size "$ELF_PATH")" "$(sha256 "$ELF_PATH")"
    else
        printf '  "elf": null,\n'
    fi
    if [[ -f "$MAP_PATH" ]]; then
        printf '  "map": {"path": "StardewMAPI-nx.map", "bytes": %s, "sha256": "%s"},\n' "$(file_size "$MAP_PATH")" "$(sha256 "$MAP_PATH")"
    else
        printf '  "map": null,\n'
    fi
    printf '  "buildLog": "build.log",\n'
    printf '  "buildInfo": {"monoNxSdkRelease": "%s", "monoNxSdkConfig": "%s", "monoNxSdkCommit": "%s", "dotnetVersion": "%s", "dotnetCommit": "%s", "monogameVersion": "%s", "monogameSha256": "%s", "vulkanHeaders": "%s", "turboSwitchVulkan": "%s", "turboVariant": "%s", "mesaVersion": "%s", "libnxVersion": "%s"},\n' \
        "$(json_escape "${BUILD_INFO_MONO_NX_SDK_RELEASE:-unknown}")" \
        "$(json_escape "$SDK_CONFIG")" \
        "$(json_escape "${BUILD_INFO_MONO_NX_SDK_COMMIT:-unknown}")" \
        "$(json_escape "${BUILD_INFO_DOTNET_VERSION:-unknown}")" \
        "$(json_escape "${BUILD_INFO_DOTNET_COMMIT:-unknown}")" \
        "$(json_escape "${BUILD_INFO_MONOGAME_VERSION:-unknown}")" \
        "$(json_escape "${BUILD_INFO_MONOGAME_SHA256:-unknown}")" \
        "$(json_escape "${BUILD_INFO_VULKAN_VERSION:-unknown}")" \
        "$(json_escape "${BUILD_INFO_TURBO_VERSION:-unknown}")" \
        "$(json_escape "${BUILD_INFO_TURBO_VARIANT:-unknown}")" \
        "$(json_escape "${BUILD_INFO_MESA_VERSION:-unknown}")" \
        "$(json_escape "${BUILD_INFO_LIBNX_VERSION:-unknown}")"
    printf '  "notes": [\n'
    printf '    "Native launcher src/native links the AOT objects, mono-nx static runtime libraries and libnx with aarch64-none-elf-gcc, then packages the staged RomFS with nacptool and elf2nro.",\n'
    printf '    "End-to-end validated with hello.dll (stage_aot -> stage_link -> NRO boot in NeXium 0.1.0) and with the full vanilla Stardew Valley AOT set (patch-stage P/Invoke stubs picked up from <patch>/native-stubs, MonoGame/SDL2/FAudio/Vulkan hooks via the environment; see docs/research/vanilla-nro-bringup-v2.md)."'
    if (( llvm_enabled )); then
        printf ',\n    "LLVM AOT: linked %s main objects + %s -llvm.o sidecar objects; src/native/Makefile appended aot-method-tables-llvm.ld (.mono_llvm_rodata writable block for the absolute .rodata pointers in LLVM objects)"\n' "${#aot_objects[@]}" "${#llvm_sidecars[@]}"
        if (( LLVM_FALLBACK_COUNT > 0 )); then
            printf ',\n    "LLVM AOT fallback: %s module(s) are linked from their main object only (standard Mono AOT backend, no -llvm.o sidecar): %s. LLVM static-link method symbols are <assembly>_<type>_<method> and GNU as rejects symbols starting with a digit (e.g. 0Harmony.dll); aot-manifest.json lists them under llvm.fallbackModules."\n' "$LLVM_FALLBACK_COUNT" "${LLVM_FALLBACK_MODULES[*]}"
        fi
    fi
    if (( AOT_DEDUP_MODULE )); then
        printf ',\n    "AOT dedup is enabled (stage_aot.sh --aot-dedup): obj/aot-instances.dll.o%s is linked with the other AOT objects and registered through mono_aot_modules.h as mono_aot_module_aot_instances_info (EAGER_LOAD container module, resolved lazily by the runtime; aot-instances.dll is not staged to RomFS)."\n' "$( (( llvm_enabled )) && printf ' + obj/aot-instances.dll-llvm.o' || true )"
    fi
    printf '\n'
    printf '  ]\n'
    printf '}\n'
} > "$OUT_DIR/link-manifest.json"

log "link stage complete: $NRO_PATH ($(file_size "$NRO_PATH") bytes, sha256 $(sha256 "$NRO_PATH"))"
log "manifest: $OUT_DIR/link-manifest.json"
