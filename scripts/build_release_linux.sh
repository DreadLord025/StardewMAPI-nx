#!/usr/bin/env bash
# Builds the single-file Linux release bundles dist/stardewmapi-nx-linux-<rid>.
#
# 1. Builds StardewMAPI-nx.sln in Release.
# 2. Assembles a repo-like runtime payload (scripts, tool DLLs, native launcher sources,
#    MonoGame compat DLL, no-JIT SMAPI outputs, link inputs) and, per RID, publishes the plain
#    self-contained CLI into payload/bin/stardewmapi-nx and zips the payload.
# 3. Publishes src/StardewMAPI.Nx.Gui.Avalonia (cross-platform Avalonia GUI) as a self-contained
#    single-file executable with the payload zip embedded as StardewMAPI.Nx.release-payload.zip.
#    With no arguments the binary opens the GUI; CLI subcommands (doctor/build/provision/...) are
#    delegated to the bundled bin/stardewmapi-nx CLI; --extract-runtime/help/version are handled
#    in-process (help/version never extract the payload).
# 4. Verifies the embedded payload headlessly via "<binary> --extract-runtime <dir>", a "version"
#    run and "provision --dry-run" with an isolated XDG_DATA_HOME (native on Linux; through Docker
#    with the toolchain image when the script runs under Git Bash on a non-Linux host).
# 5. Prints path, size and SHA-256 of every binary.
#
# Options:
#   --inputs-dir DIR                  Link inputs copied to payload/inputs
#                                     (default: $INPUTS_DIR, <repo>/inputs, else <repo>/../build-final/inputs)
#   --out-dir DIR                     Output directory (default: <repo>/dist)
#   --rids "linux-x64 linux-arm64"    RIDs to publish (default: host arch; x86_64 -> linux-x64)
#   --switch-smapi-dir DIR            Switch-Smapi source checkout (default: <repo>/external/Switch-Smapi)
#   --switch-smapi-artifact-dir DIR   Switch-Smapi build outputs (default: same as source)
#   -h, --help                        Show this help
#
# Environment:
#   DOTNET                            dotnet command (default: dotnet)
#   RIDS, INPUTS_DIR, OUT_DIR, SWITCH_SMAPI_DIR, SWITCH_SMAPI_ARTIFACT_DIR
#   STARDEWMAPI_NX_RELEASE_SKIP_VERIFY=1            skip the headless verification step
#   STARDEWMAPI_NX_RELEASE_VERIFY_IMAGE=<image>     Docker image used for verification on non-Linux hosts
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
DOTNET_BIN="${DOTNET:-dotnet}"

log() { printf '==> %s\n' "$*"; }
warn() { printf 'warning: %s\n' "$*" >&2; }
die() { printf 'error: %s\n' "$*" >&2; exit 1; }

usage() { awk 'NR > 1 && /^#/ { sub(/^# ?/, ""); print; next } NR > 1 { exit }' "${BASH_SOURCE[0]}"; }

INPUTS_DIR_ARG=""
OUT_DIR_ARG=""
RIDS_ARG=""
SMAPI_DIR_ARG=""
SMAPI_ARTIFACT_DIR_ARG=""

while (( $# > 0 )); do
    case "$1" in
        --inputs-dir) [[ $# -ge 2 ]] || die "--inputs-dir needs a value"; INPUTS_DIR_ARG="$2"; shift 2 ;;
        --inputs-dir=*) INPUTS_DIR_ARG="${1#*=}"; shift ;;
        --out-dir) [[ $# -ge 2 ]] || die "--out-dir needs a value"; OUT_DIR_ARG="$2"; shift 2 ;;
        --out-dir=*) OUT_DIR_ARG="${1#*=}"; shift ;;
        --rids) [[ $# -ge 2 ]] || die "--rids needs a value"; RIDS_ARG="$2"; shift 2 ;;
        --rids=*) RIDS_ARG="${1#*=}"; shift ;;
        --switch-smapi-dir) [[ $# -ge 2 ]] || die "--switch-smapi-dir needs a value"; SMAPI_DIR_ARG="$2"; shift 2 ;;
        --switch-smapi-dir=*) SMAPI_DIR_ARG="${1#*=}"; shift ;;
        --switch-smapi-artifact-dir) [[ $# -ge 2 ]] || die "--switch-smapi-artifact-dir needs a value"; SMAPI_ARTIFACT_DIR_ARG="$2"; shift 2 ;;
        --switch-smapi-artifact-dir=*) SMAPI_ARTIFACT_DIR_ARG="${1#*=}"; shift ;;
        -h|--help) usage; exit 0 ;;
        *) die "unknown argument: $1 (try --help)" ;;
    esac
done

abspath_from_repo() {
    local p="$1"
    if [[ "$p" != /* && "$p" != [A-Za-z]:[\\/]* ]]; then
        p="$REPO_ROOT/$p"
    fi
    printf '%s\n' "$p"
}

# Default RID follows the host architecture.
host_arch="$(uname -m)"
case "$host_arch" in
    x86_64|amd64) default_rid="linux-x64" ;;
    aarch64|arm64) default_rid="linux-arm64" ;;
    *) default_rid="linux-x64" ;;
esac
RIDS="${RIDS_ARG:-${RIDS:-$default_rid}}"

if [[ -n "$OUT_DIR_ARG" ]]; then
    out_dir="$(abspath_from_repo "$OUT_DIR_ARG")"
elif [[ -n "${OUT_DIR:-}" ]]; then
    out_dir="$(abspath_from_repo "$OUT_DIR")"
else
    out_dir="$REPO_ROOT/dist"
fi

sln="$REPO_ROOT/StardewMAPI-nx.sln"
[[ -f "$sln" ]] || die "StardewMAPI-nx.sln not found under $REPO_ROOT; run this script from a repository checkout."

# Link inputs: explicit option/env, <repo>/inputs, else the sibling build-final/inputs checkout
# (resolved relative to the repository root, never an absolute developer path).
if [[ -n "$INPUTS_DIR_ARG" ]]; then
    inputs_dir="$(abspath_from_repo "$INPUTS_DIR_ARG")"
elif [[ -n "${INPUTS_DIR:-}" ]]; then
    inputs_dir="$(abspath_from_repo "$INPUTS_DIR")"
elif [[ -d "$REPO_ROOT/inputs" ]]; then
    inputs_dir="$REPO_ROOT/inputs"
elif [[ -d "$REPO_ROOT/../build-final/inputs" ]]; then
    inputs_dir="$REPO_ROOT/../build-final/inputs"
else
    inputs_dir=""
fi

smapi_source="${SMAPI_DIR_ARG:-${SWITCH_SMAPI_DIR:-$REPO_ROOT/external/Switch-Smapi}}"
smapi_source="$(abspath_from_repo "$smapi_source")"
smapi_artifacts="${SMAPI_ARTIFACT_DIR_ARG:-${SWITCH_SMAPI_ARTIFACT_DIR:-$smapi_source}}"
smapi_artifacts="$(abspath_from_repo "$smapi_artifacts")"

run_dotnet() {
    log "> $DOTNET_BIN $*"
    "$DOTNET_BIN" "$@" || die "dotnet $1 failed with exit code $?"
}

copy_tree() {
    # copy_tree <source> <destination> <required 0|1>
    local src="$1" dst="$2" required="$3"
    if [[ ! -d "$src" ]]; then
        if [[ "$required" == "1" ]]; then
            die "Required directory not found: $src"
        fi
        warn "skip (missing): $src"
        return 0
    fi
    mkdir -p "$dst"
    cp -a "$src/." "$dst/"
}

copy_file_if_exists() {
    local src="$1" dst="$2"
    if [[ -f "$src" ]]; then
        mkdir -p "$(dirname "$dst")"
        cp -f "$src" "$dst"
        return 0
    fi
    return 1
}

stage="$(mktemp -d "${TMPDIR:-/tmp}/stardewmapi-nx-release-XXXXXX")"
cleanup() {
    if [[ -n "${stage:-}" && -d "$stage" ]]; then
        rm -rf "$stage" || true
    fi
}
trap cleanup EXIT

payload="$stage/payload"
verify_dir=""

# ---------------------------------------------------------------------------
log "Build solution (Release)"
run_dotnet build "$sln" -c Release --nologo

# ---------------------------------------------------------------------------
log "Assemble runtime payload"
mkdir -p "$payload"

# Stage scripts, common.sh, Python helpers, aot-trim, docker and nsp resources.
copy_tree "$REPO_ROOT/scripts" "$payload/scripts" 1
find "$payload/scripts" -type d -name '__pycache__' -prune -exec rm -rf {} +
find "$payload/scripts" -type f -name '*.pyc' -delete

# Tool outputs copied under their repo-relative paths; the CLI, stage scripts and wrappers look
# them up at exactly these locations.
required_trees=(
    "src/StardewMAPI.Nx.GamePatcher/Cli/bin/Release"
    "src/StardewMAPI.Nx.Patcher/Cli/bin/Release"
    "src/StardewMAPI.Nx.NativeStubs/Cli/bin/Release"
    "src/StardewMAPI.Nx.Baking/Cli/bin/Release"
    "src/StardewMAPI.Nx.ContentReaders/Cli/bin/Release"
    "src/StardewMAPI.Nx.SaveSerialization/Cli/bin/Release"
    "src/StardewMAPI.Nx.ModContent/bin/Release/net8.0"
)
optional_trees=(
    "src/StardewMAPI.Nx.Xnb/Cli/bin/Release"
    "src/StardewMAPI.Nx.TranspilerHost/bin/Release/net8.0"
    "src/StardewMAPI.Nx.JitShim/bin/Release/net8.0"
)
for rel in "${required_trees[@]}"; do
    copy_tree "$REPO_ROOT/$rel" "$payload/$rel" 1
done
for rel in "${optional_trees[@]}"; do
    copy_tree "$REPO_ROOT/$rel" "$payload/$rel" 0
done

# Native launcher sources (stage_link.sh defaults to <repo>/src/native).
copy_tree "$REPO_ROOT/src/native" "$payload/src/native" 1

# Compatible MonoGame.Framework.dll (stage_patch.sh / CLI ResolveMonogameDll default path).
compat_dll="$REPO_ROOT/native/monogame-compat/out/MonoGame.Framework.dll"
if [[ ! -f "$compat_dll" ]]; then
    die "Missing compatible MonoGame.Framework.dll at $compat_dll (build native/monogame-compat first)."
fi
mkdir -p "$payload/native/monogame-compat/out"
cp -f "$compat_dll" "$payload/native/monogame-compat/out/MonoGame.Framework.dll"
copy_file_if_exists "$REPO_ROOT/native/monogame-compat/out/MonoGame.Framework.dll.sha256" \
    "$payload/native/monogame-compat/out/MonoGame.Framework.dll.sha256" || true
# Optional effect overlay consumed by stage_package.sh / stage_nsp.sh when present.
copy_tree "$REPO_ROOT/native/monogame-compat/effects" "$payload/native/monogame-compat/effects" 0

# Switch-Smapi: tracked source snapshot + no-JIT SMAPI build outputs (stage_bake.sh /
# stage_patch.sh read them from upstream/SMAPI/src/SMAPI/bin/Release and
# upstream/SMAPI/src/0Harmony/bin/Release; the CLI build plan validates the plugin against the
# snapshot). Nothing here falls back to a machine-specific path.
smapi_target="$payload/external/Switch-Smapi"
smapi_build_dll="upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll"
if [[ ! -f "$smapi_artifacts/$smapi_build_dll" ]]; then
    die "No-JIT SMAPI build outputs not found at $smapi_artifacts/$smapi_build_dll. Build external/Switch-Smapi with -p:SMAPI_NO_JIT=true first (or pass --switch-smapi-artifact-dir)."
fi
if [[ ! -f "$smapi_source/README.md" || ! -f "$smapi_source/src/managed/SwitchSMAPI/SwitchSMAPI.csproj" ]]; then
    die "Switch-Smapi source snapshot not found under $smapi_source. Run 'git submodule update --init --recursive' first (or pass --switch-smapi-dir)."
fi
mkdir -p "$smapi_target"
smapi_top="$(git -C "$smapi_source" rev-parse --show-toplevel 2>/dev/null || true)"
if [[ -n "$smapi_top" ]] && command -v cygpath >/dev/null 2>&1; then
    smapi_top="$(cygpath -u "$smapi_top" 2>/dev/null || printf '%s' "$smapi_top")"
fi
if [[ -n "$smapi_top" && "$smapi_top" == "$(cd "$smapi_source" && pwd)" && "$(git -C "$smapi_source" rev-parse --is-inside-work-tree 2>/dev/null || true)" == "true" ]]; then
    smapi_count=0
    while IFS= read -r -d '' rel; do
        [[ -n "$rel" ]] || continue
        src="$smapi_source/$rel"
        [[ -f "$src" ]] || continue
        dst="$smapi_target/$rel"
        mkdir -p "$(dirname "$dst")"
        cp -p "$src" "$dst"
        smapi_count=$((smapi_count + 1))
    done < <(git -C "$smapi_source" ls-files -z)
    log "Switch-Smapi source snapshot: $smapi_count files from $smapi_source"
else
    warn "Switch-Smapi at $smapi_source is not its own git checkout; copying the working tree (without .git/obj) instead of tracked files."
    cp -a "$smapi_source/." "$smapi_target/"
    rm -rf "$smapi_target/.git" "$smapi_target/.gitmodules"
    find "$smapi_target" -type d \( -name obj -o -name __pycache__ \) -prune -exec rm -rf {} +
    find "$smapi_target" -type f -name '*.pyc' -delete
fi
for rel in \
    "upstream/SMAPI/src/SMAPI/bin/Release" \
    "upstream/SMAPI/src/0Harmony/bin/Release" \
    "src/managed/SwitchSMAPI/bin/Release/netstandard2.0" \
    "src/compat/StardewModdingAPI/bin/Release/netstandard2.0" \
    "sdk"; do
    copy_tree "$smapi_artifacts/$rel" "$smapi_target/$rel" 0
done
for rel in "upstream/SMAPI/build/0Harmony.dll" "upstream/SMAPI/build/0Harmony.xml"; do
    copy_file_if_exists "$smapi_artifacts/$rel" "$smapi_target/$rel" || true
done

# Optional Switch assets overlay (prepare stage default <repo>/assets/switch).
if [[ -d "$REPO_ROOT/assets/switch" ]]; then
    copy_tree "$REPO_ROOT/assets" "$payload/assets" 1
else
    warn "assets/switch overlay not found; the prepare stage will ask for --overlay or --allow-missing-overlay."
fi

# Link inputs (mgruntime, turbo libs, vulkan headers) -> payload/inputs.
if [[ -n "$inputs_dir" && -d "$inputs_dir" ]]; then
    log "Link inputs: $inputs_dir"
    copy_tree "$inputs_dir" "$payload/inputs" 1
else
    warn "Link inputs not found (pass --inputs-dir or place them under <repo>/inputs or <repo>/../build-final/inputs); payload/inputs will be empty."
    mkdir -p "$payload/inputs"
fi
inputs_payload_present=0
if [[ -d "$payload/inputs/mgruntime" ]]; then
    inputs_payload_present=1
fi

# ---------------------------------------------------------------------------
# Creates <payload_zip> from $payload. Called per RID after that RID's plain CLI has been placed
# in payload/bin/stardewmapi-nx (each payload zip carries the arch-specific CLI binary).
create_payload_zip() {
    local payload_zip="$1"
    if command -v zip >/dev/null 2>&1; then
        (cd "$payload" && zip -r -q -y "$payload_zip" .)
    elif command -v python3 >/dev/null 2>&1; then
        local zip_root_arg="$payload"
        local zip_out_arg="$payload_zip"
        if command -v cygpath >/dev/null 2>&1; then
            # Git Bash on Windows: pass drive-letter paths so MSYS/native Python agree on /tmp paths.
            zip_root_arg="$(cygpath -m "$payload")"
            zip_out_arg="$(cygpath -m "$payload_zip")"
        fi
        python3 - "$zip_root_arg" "$zip_out_arg" <<'PY'
import os
import stat
import sys
import zipfile

root, out = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
    for dirpath, dirnames, filenames in os.walk(root):
        dirnames.sort()
        filenames.sort()
        for name in filenames:
            full = os.path.join(dirpath, name)
            rel = os.path.relpath(full, root).replace(os.sep, "/")
            info = zipfile.ZipInfo.from_file(full, rel, strict_timestamps=False)
            info.compress_type = zipfile.ZIP_DEFLATED
            if stat.S_ISLNK(os.lstat(full).st_mode):
                archive.writestr(info, os.readlink(full))
            else:
                with open(full, "rb") as handle:
                    archive.writestr(info, handle.read(), compresslevel=6)
PY
    else
        die "Neither 'zip' nor 'python3' is available to create the payload archive."
    fi
}

# ---------------------------------------------------------------------------
cli_project="$REPO_ROOT/src/StardewMAPI.Nx.Cli/StardewMAPI.Nx.Cli.csproj"
gui_project="$REPO_ROOT/src/StardewMAPI.Nx.Gui.Avalonia/StardewMAPI.Nx.Gui.Avalonia.csproj"

mkdir -p "$out_dir"
built_binaries=()

for rid in $RIDS; do
    log "Publish plain self-contained CLI for payload bin/stardewmapi-nx ($rid)"
    cli_publish_dir="$stage/cli-$rid"
    # IL3000: the Patcher library reads Assembly.Location with empty-string fallbacks (single-file
    # safe); the pipeline itself runs the Patcher/Baking tool DLLs through "dotnet" from the payload.
    run_dotnet publish "$cli_project" -c Release -r "$rid" --self-contained true \
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
        -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:NoWarn=IL3000 \
        -o "$cli_publish_dir"
    cli_built="$cli_publish_dir/stardewmapi-nx"
    [[ -f "$cli_built" ]] || die "CLI publish did not produce $cli_built"
    mkdir -p "$payload/bin"
    cp -f "$cli_built" "$payload/bin/stardewmapi-nx"
    chmod +x "$payload/bin/stardewmapi-nx" 2>/dev/null || true

    log "Zip runtime payload ($rid, includes bin/stardewmapi-nx)"
    payload_zip="$stage/stardewmapi-nx-payload-$rid.zip"
    create_payload_zip "$payload_zip"
    payload_bytes="$(wc -c < "$payload_zip" | tr -d ' ')"
    log "Payload zip: $((payload_bytes / 1024 / 1024)) MB ($payload_bytes bytes)"
    rm -f "$payload/bin/stardewmapi-nx"

    log "Publish self-contained Avalonia GUI with embedded payload ($rid)"
    publish_dir="$stage/publish-$rid"
    if command -v cygpath >/dev/null 2>&1; then
        payload_zip_arg="$(cygpath -m "$payload_zip")"
    else
        payload_zip_arg="$payload_zip"
    fi
    run_dotnet publish "$gui_project" -c Release -r "$rid" --self-contained true \
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
        -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:NoWarn=IL3000 \
        "-p:StardewMapiEmbeddedPayload=$payload_zip_arg" -o "$publish_dir"
    built="$publish_dir/StardewMAPI.Nx.Gui.Avalonia"
    [[ -f "$built" ]] || die "Avalonia GUI publish did not produce $built"
    target="$out_dir/stardewmapi-nx-$rid"
    cp -f "$built" "$target"
    chmod +x "$target" 2>/dev/null || true
    built_binaries+=("$rid:$target")
done

# ---------------------------------------------------------------------------
check_extracted() {
    local root="$1" rid="$2"
    [[ -f "$root/.extracted" ]] || die "extracted payload for $rid has no .extracted marker: $root"
    [[ -f "$root/bin/stardewmapi-nx" ]] || die "extracted payload for $rid has no bundled CLI at bin/stardewmapi-nx"
    [[ -f "$root/scripts/stage_patch.sh" ]] || die "extracted payload for $rid has no scripts/stage_patch.sh"
    [[ -f "$root/scripts/docker/build_release_sdk_image.sh" ]] || die "extracted payload for $rid has no scripts/docker/build_release_sdk_image.sh"
    [[ -f "$root/src/StardewMAPI.Nx.Patcher/Cli/bin/Release/net11.0/StardewMAPI.Nx.Patcher.Cli.dll" ]] || die "extracted payload for $rid has no Patcher CLI DLL"
    [[ -f "$root/native/monogame-compat/out/MonoGame.Framework.dll" ]] || die "extracted payload for $rid has no MonoGame compat DLL"
    [[ -f "$root/external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll" ]] || die "extracted payload for $rid has no no-JIT SMAPI build outputs"
    if [[ "$inputs_payload_present" == "1" && ! -d "$root/inputs/mgruntime" ]]; then
        die "extracted payload for $rid has no inputs/mgruntime"
    fi
}

run_release_binary() {
    # run_release_binary <rid> <mode> <staged binary> <rel binary> <stdout file> <stderr file> <args...>
    local rid="$1" mode="$2" staged="$3" rel="$4" out_file="$5" err_file="$6"
    shift 6
    if [[ "$mode" == "native" ]]; then
        XDG_DATA_HOME="$stage/xdg-$rid" "$staged" "$@" > "$out_file" 2> "$err_file"
    else
        local image="${mode#docker:}"
        local mount_src="$stage"
        if command -v cygpath >/dev/null 2>&1; then
            mount_src="$(cygpath -m "$stage")"
        fi
        MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' docker run --rm --platform linux/amd64 \
            -v "$mount_src:/stage" -e "XDG_DATA_HOME=/stage/xdg-$rid" "$image" "/stage/$rel" "$@" > "$out_file" 2> "$err_file"
    fi
}

verify_rid() {
    local rid="$1" binary="$2"
    local host_os host_arch mode=""
    host_os="$(uname -s)"
    host_arch="$(uname -m)"
    if [[ "$host_os" == "Linux" ]]; then
        if [[ ( "$rid" == "linux-x64" && ( "$host_arch" == "x86_64" || "$host_arch" == "amd64" ) ) || ( "$rid" == "linux-arm64" && ( "$host_arch" == "aarch64" || "$host_arch" == "arm64" ) ) ]]; then
            mode="native"
        fi
    fi
    if [[ -z "$mode" && "$rid" == "linux-x64" ]]; then
        local image="${STARDEWMAPI_NX_RELEASE_VERIFY_IMAGE:-stardewmapi-nx-toolchain:20260219-rel3-sdk-net10}"
        if command -v docker >/dev/null 2>&1 && docker image inspect "$image" >/dev/null 2>&1; then
            mode="docker:$image"
        fi
    fi
    if [[ -z "$mode" ]]; then
        warn "Verification skipped for $rid: cannot execute a $rid binary on $host_os/$host_arch and no local Docker image is available (set STARDEWMAPI_NX_RELEASE_SKIP_VERIFY=1 to silence)."
        return 0
    fi

    local verify_root="$stage/verify-$rid"
    local xdg_root="$stage/xdg-$rid"
    local staged_binary="$stage/verify-bin-$rid"
    local rel_bin="verify-bin-$rid"
    rm -rf "$verify_root" "$xdg_root"
    mkdir -p "$verify_root" "$xdg_root"
    cp -f "$binary" "$staged_binary"
    chmod +x "$staged_binary" 2>/dev/null || true

    if [[ "$mode" == "native" ]]; then
        "$staged_binary" --extract-runtime "$verify_root" > "$stage/verify-$rid.out" 2> "$stage/verify-$rid.err" || {
            cat "$stage/verify-$rid.err" >&2
            die "headless embedded payload extraction failed for $rid"
        }
    else
        local image="${mode#docker:}"
        local mount_src="$stage"
        if command -v cygpath >/dev/null 2>&1; then
            mount_src="$(cygpath -m "$stage")"
        fi
        MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' docker run --rm --platform linux/amd64 \
            -v "$mount_src:/stage" "$image" "/stage/$rel_bin" --extract-runtime "/stage/verify-$rid" \
            > "$stage/verify-$rid.out" 2> "$stage/verify-$rid.err" || {
            cat "$stage/verify-$rid.err" >&2
            die "headless embedded payload extraction failed for $rid (docker $image)"
        }
    fi

    local extracted_printed extracted
    extracted_printed="$(head -n 1 "$stage/verify-$rid.out" | tr -d '\r')"
    [[ -n "$extracted_printed" ]] || die "--extract-runtime for $rid printed no extracted root"
    extracted="$verify_root/$(basename "$extracted_printed")"
    [[ -d "$extracted" ]] || die "--extract-runtime for $rid did not extract under $verify_root ($extracted_printed)"
    check_extracted "$extracted" "$rid"
    log "Headless extraction OK ($rid): $extracted"

    # "version" must not extract or provision anything.
    if ! run_release_binary "$rid" "$mode" "$staged_binary" "$rel_bin" "$stage/version-$rid.out" "$stage/version-$rid.err" version; then
        cat "$stage/version-$rid.err" >&2
        die "'$binary version' failed for $rid"
    fi

    # First "provision --dry-run": extracts the embedded runtime into the default per-user path
    # ($XDG_DATA_HOME/StardewMAPI-nx/runtime/<hash12>) and prints the plan without downloading.
    if ! run_release_binary "$rid" "$mode" "$staged_binary" "$rel_bin" "$stage/provision-$rid.out" "$stage/provision-$rid.err" provision --dry-run; then
        cat "$stage/provision-$rid.err" >&2
        die "'$binary provision --dry-run' failed for $rid"
    fi
    grep -q 'provision: ' "$stage/provision-$rid.err" || die "provision --dry-run for $rid printed no provision log lines"
    grep -q 'runtime: extracting embedded payload' "$stage/provision-$rid.err" || die "provision --dry-run for $rid did not extract the runtime into XDG_DATA_HOME"
    local default_runtime="$xdg_root/StardewMAPI-nx/runtime"
    [[ -d "$default_runtime" ]] || die "release binary for $rid did not extract the runtime into XDG_DATA_HOME ($default_runtime)"
    local default_hash_dir
    default_hash_dir="$(find "$default_runtime" -mindepth 1 -maxdepth 1 -type d -name '????????????' | head -n 1)"
    [[ -n "$default_hash_dir" && -f "$default_hash_dir/.extracted" && -f "$default_hash_dir/scripts/stage_patch.sh" ]] || die "default runtime cache for $rid is incomplete ($default_runtime)"
    log "XDG_DATA_HOME runtime extraction OK ($rid): $default_hash_dir"

    # Second run must reuse the cached extraction (no re-extract, single cache dir).
    if ! run_release_binary "$rid" "$mode" "$staged_binary" "$rel_bin" "$stage/provision2-$rid.out" "$stage/provision2-$rid.err" provision --dry-run; then
        cat "$stage/provision2-$rid.err" >&2
        die "second 'provision --dry-run' failed for $rid"
    fi
    grep -q 'runtime: reusing extracted payload' "$stage/provision2-$rid.err" || die "second run for $rid did not reuse the extracted runtime"
    local cache_count
    cache_count="$(find "$default_runtime" -mindepth 1 -maxdepth 1 -type d -name '????????????' | wc -l | tr -d ' ')"
    [[ "$cache_count" == "1" ]] || die "runtime cache for $rid has $cache_count extracted payload dirs instead of 1"
    log "provision --dry-run OK ($rid), runtime cache reused"
}

if [[ "${STARDEWMAPI_NX_RELEASE_SKIP_VERIFY:-0}" != "1" ]]; then
    # Shellcheck-friendly loop over "rid:path" pairs (paths never contain ':' on Linux hosts).
    for entry in "${built_binaries[@]}"; do
        verify_rid "${entry%%:*}" "${entry#*:}"
    done
fi

# ---------------------------------------------------------------------------
log "Release bundle ready."
for entry in "${built_binaries[@]}"; do
    rid="${entry%%:*}"
    target="${entry#*:}"
    bytes="$(wc -c < "$target" | tr -d ' ')"
    sha="$(sha256sum "$target" | awk '{print $1}')"
    printf '  RID:    %s\n' "$rid"
    printf '  File:   %s\n' "$target"
    printf '  Size:   %s MB (%s bytes)\n' "$((bytes / 1024 / 1024))" "$bytes"
    printf '  SHA256: %s\n' "$sha"
done
