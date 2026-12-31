#!/usr/bin/env bash
# build_release_macos.sh - build the single-file macOS release bundles.
#
# Outputs (default <repo>/dist):
#   stardewmapi-nx-macos-arm64   self-contained single-file Avalonia GUI for osx-arm64
#   stardewmapi-nx-macos-x64     self-contained single-file Avalonia GUI for osx-x64
# Both embed the runtime payload zip as StardewMAPI.Nx.release-payload.zip. With no arguments the
# binary opens the GUI and extracts the payload to
# ~/Library/Application Support/StardewMAPI-nx/runtime/<sha256-12>. CLI subcommands
# (doctor/build/provision/...) are delegated to the bundled bin/stardewmapi-nx CLI with
# STARDEWMAPI_NX_ROOT pointing at the extracted runtime; --extract-runtime/help/version are handled
# in-process (help/version never extract the payload).
#
# Usage:
#   scripts/build_release_macos.sh [options]
#
# Options:
#   --inputs-dir DIR   Link inputs (mgruntime, turbo, vulkan-headers) copied to payload/inputs.
#                      Default: $INPUTS_DIR, else <repo>/inputs, else <repo>/../build-final/inputs.
#                      Relative paths are resolved against the repository root.
#   --out-dir DIR      Output directory (default: <repo>/dist).
#   --arch ARCH        arm64, x64 or both (default: both).
#   --skip-build       Reuse existing Release outputs (skip 'dotnet build StardewMAPI-nx.sln').
#   --skip-verify      Skip the headless --extract-runtime check on macOS hosts.
#   --allow-unsigned   Allow cross-publishing explicitly unsigned bundles off macOS.
#   -h, --help         Show this help.
#
# Environment:
#   INPUTS_DIR         Default for --inputs-dir (the option wins).
#   DOTNET             dotnet executable (default: dotnet).
#   SMAPI_DIR          Switch-Smapi root with the source snapshot and no-JIT build outputs
#                      (default: <repo>/external/Switch-Smapi).
#   MONOGAME_DLL       Compatible MonoGame.Framework.dll
#                      (default: <repo>/native/monogame-compat/out/MonoGame.Framework.dll).
#
# The script runs on macOS and can cross-publish from Linux or Windows (Git Bash): codesign and
# the headless --extract-runtime verification require a macOS host and are skipped elsewhere
# with a note. The payload layout matches scripts/build_release.ps1 (Windows bundle).

set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DOTNET_BIN="${DOTNET:-dotnet}"
OUT_DIR="${OUT_DIR:-}"
INPUTS_ARG=""
ARCH="both"
SKIP_BUILD=0
SKIP_VERIFY=0
ALLOW_UNSIGNED=0
STEP=0
HOST_OS="$(uname -s)"
HOST_ARCH="$(uname -m)"

usage() {
    sed -n '2,38p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
}

log() { printf '%s\n' "$*"; }
step() { STEP=$((STEP + 1)); printf '\n[%s] %s\n' "$STEP" "$*"; }
warn() { printf 'WARNING: %s\n' "$*" >&2; }
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }

while (( $# > 0 )); do
    case "$1" in
        --inputs-dir) INPUTS_ARG="${2:?--inputs-dir needs a value}"; shift 2 ;;
        --inputs-dir=*) INPUTS_ARG="${1#*=}"; shift ;;
        --out-dir) OUT_DIR="${2:?--out-dir needs a value}"; shift 2 ;;
        --out-dir=*) OUT_DIR="${1#*=}"; shift ;;
        --arch) ARCH="${2:?--arch needs a value}"; shift 2 ;;
        --arch=*) ARCH="${1#*=}"; shift ;;
        --skip-build) SKIP_BUILD=1; shift ;;
        --skip-verify) SKIP_VERIFY=1; shift ;;
        --allow-unsigned) ALLOW_UNSIGNED=1; shift ;;
        -h|--help) usage; exit 0 ;;
        *) die "unknown argument: $1 (try --help)" ;;
    esac
done

case "$ARCH" in
    arm64|osx-arm64) ARCHES="arm64" ;;
    x64|osx-x64) ARCHES="x64" ;;
    both) ARCHES="arm64 x64" ;;
    *) die "--arch must be arm64, x64 or both (got '$ARCH')" ;;
esac

# Windows dotnet.exe prefers C:/... paths; MSYS/Git Bash converts POSIX paths on its own.
host_path() {
    if command -v cygpath >/dev/null 2>&1; then
        cygpath -m "$1"
    else
        printf '%s\n' "$1"
    fi
}

sha256_of() {
    if command -v sha256sum >/dev/null 2>&1; then
        sha256sum "$1" | awk '{print $1}'
    elif command -v shasum >/dev/null 2>&1; then
        shasum -a 256 "$1" | awk '{print $1}'
    else
        die "neither sha256sum nor shasum is available"
    fi
}

file_size() { wc -c < "$1" | tr -d ' '; }

abspath() {
    case "$1" in
        /*|[A-Za-z]:[\\/]*) printf '%s\n' "$1" ;;
        *) printf '%s\n' "$REPO_ROOT/$1" ;;
    esac
}

# Copies a repo-relative tree to <payload>/<relative>; required trees abort when missing.
copy_rel_tree() {
    local relative="$1" required="$2" src="$REPO_ROOT/$1" dst="$PAYLOAD/$1"
    if [ ! -d "$src" ]; then
        if [ "$required" = "1" ]; then
            die "required build output not found: $src (run 'dotnet build StardewMAPI-nx.sln -c Release')"
        fi
        warn "skip (missing): $src"
        return 0
    fi
    mkdir -p "$(dirname "$dst")"
    cp -R "$src" "$dst"
}

# Copies the Switch-Smapi source snapshot (tracked files only; no .git, bin or obj junk).
copy_smapi_snapshot() {
    local src="$1" dst="$2" count=0
    mkdir -p "$dst"
    if git -C "$src" rev-parse --is-inside-work-tree >/dev/null 2>&1; then
        local rel
        while IFS= read -r -d '' rel; do
            if [ -f "$src/$rel" ]; then
                mkdir -p "$dst/$(dirname "$rel")"
                cp "$src/$rel" "$dst/$rel"
                count=$((count + 1))
            fi
        done < <(git -C "$src" ls-files -z)
    else
        (cd "$src" && find . -type f -not -path './.git/*' -not -path '*/bin/*' -not -path '*/obj/*' -print0) |
            while IFS= read -r -d '' rel; do
                mkdir -p "$dst/$(dirname "$rel")"
                cp "$src/$rel" "$dst/$rel"
            done
        count="$(cd "$dst" && find . -type f | wc -l | tr -d ' ')"
    fi
    printf '%s\n' "$count"
}

# Zips <src> (repo-like layout, forward-slash entries) to <zip>. Uses python3/python when
# present (deterministic timestamps, max deflate) and falls back to PowerShell's ZipFile on
# Windows hosts without Python.
create_zip() {
    local src="$1" dst="$2"
    local py=""
    if command -v python3 >/dev/null 2>&1 && python3 -c 'import sys, zipfile' >/dev/null 2>&1; then
        py="python3"
    elif command -v python >/dev/null 2>&1 && python -c 'import sys, zipfile' >/dev/null 2>&1; then
        py="python"
    fi
    if [ -n "$py" ]; then
        "$py" - "$(host_path "$src")" "$(host_path "$dst")" <<'PY'
import os
import shutil
import sys
import zipfile

src, dst = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(dst, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
    for root, dirs, files in os.walk(src):
        dirs.sort()
        files.sort()
        for name in files:
            full = os.path.join(root, name)
            rel = os.path.relpath(full, src).replace(os.sep, "/")
            info = zipfile.ZipInfo(rel, (2026, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = 0o644 << 16
            with open(full, "rb") as reader, archive.open(info, "w") as writer:
                shutil.copyfileobj(reader, writer, 1 << 20)
PY
        return 0
    fi
    if command -v zip >/dev/null 2>&1; then
        (cd "$src" && zip -r -q -y "$dst" .)
        return 0
    fi
    if command -v powershell.exe >/dev/null 2>&1 || command -v powershell >/dev/null 2>&1; then
        local ps="powershell.exe"
        command -v "$ps" >/dev/null 2>&1 || ps="powershell"
        local ps_src ps_dst
        ps_src="$(host_path "$src")"
        ps_dst="$(host_path "$dst")"
        ps_src="${ps_src//\'/\'\'}"
        ps_dst="${ps_dst//\'/\'\'}"
        "$ps" -NoProfile -NonInteractive -Command \
            "Add-Type -AssemblyName System.IO.Compression.FileSystem; [System.IO.Compression.ZipFile]::CreateFromDirectory('$ps_src', '$ps_dst', [System.IO.Compression.CompressionLevel]::Optimal, \$false)"
        return 0
    fi
    die "no python3/python/zip/powershell found to create the payload zip"
}

SLN="$REPO_ROOT/StardewMAPI-nx.sln"
[ -f "$SLN" ] || die "StardewMAPI-nx.sln not found under $REPO_ROOT; run this script from a repository checkout."

if [ -z "$OUT_DIR" ]; then
    OUT_DIR="$REPO_ROOT/dist"
else
    OUT_DIR="$(abspath "$OUT_DIR")"
fi
mkdir -p "$OUT_DIR"
OUT_DIR="$(cd "$OUT_DIR" && pwd)"

STAGE="$(mktemp -d "${TMPDIR:-/tmp}/stardewmapi-nx-release.XXXXXX")"
PAYLOAD="$STAGE/payload"
PAYLOAD_ZIP="$STAGE/stardewmapi-nx-payload.zip"
cleanup() { rm -rf "$STAGE"; }
trap cleanup EXIT

if [ "$SKIP_BUILD" != "1" ]; then
    step "Build solution (Release)"
    log "> $DOTNET_BIN build $(host_path "$SLN") -c Release --nologo"
    "$DOTNET_BIN" build "$(host_path "$SLN")" -c Release --nologo
fi

step "Assemble runtime payload"
mkdir -p "$PAYLOAD"

# Stage scripts, common.sh, Python helpers, aot-trim, docker and nsp resources.
[ -d "$REPO_ROOT/scripts" ] || die "required directory not found: $REPO_ROOT/scripts"
cp -R "$REPO_ROOT/scripts" "$PAYLOAD/scripts"
find "$PAYLOAD/scripts" -type d -name '__pycache__' -prune -exec rm -rf {} + 2>/dev/null || true
find "$PAYLOAD/scripts" -type f -name '*.pyc' -delete 2>/dev/null || true

# Tool outputs copied under their repo-relative paths; the CLI, stage scripts and the generated
# wrappers look them up at exactly these locations (same list as scripts/build_release.ps1).
for relative in \
    src/StardewMAPI.Nx.GamePatcher/Cli/bin/Release \
    src/StardewMAPI.Nx.Patcher/Cli/bin/Release \
    src/StardewMAPI.Nx.NativeStubs/Cli/bin/Release \
    src/StardewMAPI.Nx.Baking/Cli/bin/Release \
    src/StardewMAPI.Nx.ContentReaders/Cli/bin/Release \
    src/StardewMAPI.Nx.SaveSerialization/Cli/bin/Release \
    src/StardewMAPI.Nx.ModContent/bin/Release/net8.0
do
    copy_rel_tree "$relative" 1
done

# Optional stage helpers (XNB/LZ4 transcode tools, transpiler host, JIT shim).
for relative in \
    src/StardewMAPI.Nx.Xnb/Cli/bin/Release \
    src/StardewMAPI.Nx.TranspilerHost/bin/Release/net8.0 \
    src/StardewMAPI.Nx.JitShim/bin/Release/net8.0
do
    copy_rel_tree "$relative" 0
done

# Native launcher sources (stage_link.sh defaults to <repo>/src/native).
copy_rel_tree "src/native" 1

# Compatible MonoGame.Framework.dll (stage_patch.sh / CLI ResolveMonogameDll default path).
MONOGAME_SRC="${MONOGAME_DLL:-$REPO_ROOT/native/monogame-compat/out/MonoGame.Framework.dll}"
[ -f "$MONOGAME_SRC" ] || die "missing compatible MonoGame.Framework.dll at $MONOGAME_SRC (build native/monogame-compat first or set MONOGAME_DLL)."
mkdir -p "$PAYLOAD/native/monogame-compat/out"
cp "$MONOGAME_SRC" "$PAYLOAD/native/monogame-compat/out/MonoGame.Framework.dll"
if [ -f "$MONOGAME_SRC.sha256" ]; then
    cp "$MONOGAME_SRC.sha256" "$PAYLOAD/native/monogame-compat/out/MonoGame.Framework.dll.sha256"
fi
if [ -d "$REPO_ROOT/native/monogame-compat/effects" ]; then
    mkdir -p "$PAYLOAD/native/monogame-compat"
    cp -R "$REPO_ROOT/native/monogame-compat/effects" "$PAYLOAD/native/monogame-compat/effects"
fi

# Switch-Smapi: source snapshot + built no-JIT SMAPI outputs (and optional managed SDK artifacts).
SMAPI_ROOT="${SMAPI_DIR:-$REPO_ROOT/external/Switch-Smapi}"
SMAPI_BUILD_DLL="upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll"
if [ ! -f "$SMAPI_ROOT/$SMAPI_BUILD_DLL" ]; then
    die "no-JIT SMAPI build outputs not found at $SMAPI_ROOT/$SMAPI_BUILD_DLL. Run 'git submodule update --init --recursive', build external/Switch-Smapi with -p:SMAPI_NO_JIT=true -p:StardewMapiModContentPath=<repo>/src/StardewMAPI.Nx.ModContent/bin/Release/net6.0/StardewMAPI.Nx.ModContent.dll, or pass SMAPI_DIR=<dir>."
fi
if [ ! -f "$SMAPI_ROOT/README.md" ] || [ ! -f "$SMAPI_ROOT/src/managed/SwitchSMAPI/SwitchSMAPI.csproj" ]; then
    die "Switch-Smapi source snapshot not found under $SMAPI_ROOT. Run 'git submodule update --init --recursive' or pass SMAPI_DIR=<dir>."
fi
SMAPI_TARGET="$PAYLOAD/external/Switch-Smapi"
SNAPSHOT_COUNT="$(copy_smapi_snapshot "$SMAPI_ROOT" "$SMAPI_TARGET")"
log "Switch-Smapi source snapshot: $SNAPSHOT_COUNT files from $SMAPI_ROOT"
for relative in \
    upstream/SMAPI/src/SMAPI/bin/Release \
    upstream/SMAPI/src/0Harmony/bin/Release \
    src/managed/SwitchSMAPI/bin/Release/netstandard2.0 \
    src/compat/StardewModdingAPI/bin/Release/netstandard2.0 \
    sdk
do
    if [ -d "$SMAPI_ROOT/$relative" ]; then
        mkdir -p "$(dirname "$SMAPI_TARGET/$relative")"
        cp -R "$SMAPI_ROOT/$relative" "$SMAPI_TARGET/$relative"
    fi
done
for relative in upstream/SMAPI/build/0Harmony.dll upstream/SMAPI/build/0Harmony.xml; do
    if [ -f "$SMAPI_ROOT/$relative" ]; then
        mkdir -p "$(dirname "$SMAPI_TARGET/$relative")"
        cp "$SMAPI_ROOT/$relative" "$SMAPI_TARGET/$relative"
    fi
done

# Optional Switch assets overlay (prepare stage default <repo>/assets/switch).
if [ -d "$REPO_ROOT/assets/switch" ]; then
    cp -R "$REPO_ROOT/assets" "$PAYLOAD/assets"
else
    warn "assets/switch overlay not found; the prepare stage will ask for --overlay or --allow-missing-overlay."
fi

# Link inputs (mgruntime, turbo libs, vulkan headers) -> payload/inputs.
# Resolution order: --inputs-dir, $INPUTS_DIR, <repo>/inputs.
INPUTS_DIR_RESOLVED=""
if [ -n "$INPUTS_ARG" ]; then
    INPUTS_DIR_RESOLVED="$(abspath "$INPUTS_ARG")"
    [ -d "$INPUTS_DIR_RESOLVED" ] || die "--inputs-dir not found: $INPUTS_DIR_RESOLVED"
elif [ -n "${INPUTS_DIR:-}" ]; then
    INPUTS_DIR_RESOLVED="$(abspath "$INPUTS_DIR")"
    [ -d "$INPUTS_DIR_RESOLVED" ] || die "INPUTS_DIR not found: $INPUTS_DIR_RESOLVED"
elif [ -d "$REPO_ROOT/inputs" ]; then
    INPUTS_DIR_RESOLVED="$REPO_ROOT/inputs"
else
    die "link inputs not found (pass --inputs-dir DIR, set INPUTS_DIR, or place them under <repo>/inputs with mgruntime, turbo/lib and vulkan-headers)"
fi
for _input_rel in mgruntime turbo/lib vulkan-headers; do
    [ -d "$INPUTS_DIR_RESOLVED/$_input_rel" ] || die "link inputs incomplete under $INPUTS_DIR_RESOLVED: missing $_input_rel (required: mgruntime, turbo/lib, vulkan-headers)"
done
log "Link inputs: $INPUTS_DIR_RESOLVED"
mkdir -p "$PAYLOAD/inputs"
cp -R "$INPUTS_DIR_RESOLVED"/. "$PAYLOAD/inputs/"

cli_project="$REPO_ROOT/src/StardewMAPI.Nx.Cli/StardewMAPI.Nx.Cli.csproj"
gui_project="$REPO_ROOT/src/StardewMAPI.Nx.Gui.Avalonia/StardewMAPI.Nx.Gui.Avalonia.csproj"

for arch in $ARCHES; do
    rid="osx-$arch"
    publish_dir="$STAGE/publish-$rid"
    product="stardewmapi-nx-macos-$arch"
    final="$OUT_DIR/$product"

    cli_publish_dir="$STAGE/cli-$rid"
    step "Publish plain self-contained single-file CLI for payload bin/stardewmapi-nx ($rid)"
    # IL3000: the Patcher library reads Assembly.Location with empty-string fallbacks (single-file
    # safe); the pipeline itself runs the Patcher/Baking tool DLLs through "dotnet" from the payload.
    log "> $DOTNET_BIN publish $(host_path "$cli_project") -c Release -r $rid --self-contained true -p:PublishSingleFile=true ..."
    "$DOTNET_BIN" publish "$(host_path "$cli_project")" -c Release -r "$rid" --self-contained true \
        -p:PublishSingleFile=true \
        -p:IncludeNativeLibrariesForSelfExtract=true \
        -p:EnableCompressionInSingleFile=true \
        -p:DebugType=none \
        -p:NoWarn=IL3000 \
        -o "$(host_path "$cli_publish_dir")"
    published_cli="$cli_publish_dir/stardewmapi-nx"
    [ -f "$published_cli" ] || die "CLI publish did not produce $published_cli"
    mkdir -p "$PAYLOAD/bin"
    cp "$published_cli" "$PAYLOAD/bin/stardewmapi-nx"
    chmod +x "$PAYLOAD/bin/stardewmapi-nx"

    step "Zip runtime payload ($rid, includes bin/stardewmapi-nx)"
    create_zip "$PAYLOAD" "$PAYLOAD_ZIP"
    log "Payload zip: $(file_size "$PAYLOAD_ZIP") bytes"
    rm -f "$PAYLOAD/bin/stardewmapi-nx"

    step "Publish self-contained single-file Avalonia GUI ($rid) with embedded payload"
    log "> $DOTNET_BIN publish $(host_path "$gui_project") -c Release -r $rid --self-contained true -p:PublishSingleFile=true ... -p:StardewMapiEmbeddedPayload=<payload zip>"
    "$DOTNET_BIN" publish "$(host_path "$gui_project")" -c Release -r "$rid" --self-contained true \
        -p:PublishSingleFile=true \
        -p:IncludeNativeLibrariesForSelfExtract=true \
        -p:EnableCompressionInSingleFile=true \
        -p:DebugType=none \
        -p:NoWarn=IL3000 \
        "-p:StardewMapiEmbeddedPayload=$(host_path "$PAYLOAD_ZIP")" \
        -o "$(host_path "$publish_dir")"
    published="$publish_dir/StardewMAPI.Nx.Gui.Avalonia"
    [ -f "$published" ] || die "Avalonia GUI publish did not produce $published"
    cp "$published" "$final"
    chmod +x "$final"

    if [ "$HOST_OS" = "Darwin" ]; then
        if ! command -v codesign >/dev/null 2>&1; then
            die "codesign is required to ad-hoc sign the macOS release bundle $final (macOS host)"
        fi
        step "Ad-hoc sign $product"
        codesign --force --sign - "$final" || die "codesign failed for $final"
        codesign --verify --strict "$final" || die "codesign verification failed for $final"
        log "codesign: $final signed ad-hoc (identity -)"
    elif [ "$ALLOW_UNSIGNED" = "1" ]; then
        warn "UNSIGNED macOS bundle: codesign is skipped on $HOST_OS (--allow-unsigned); $final is NOT ad-hoc signed."
    else
        die "cannot ad-hoc sign $final on $HOST_OS: Apple Silicon requires a valid code signature. Re-run on macOS or pass --allow-unsigned to publish explicitly unsigned bundles."
    fi

    if [ "$SKIP_VERIFY" = "1" ]; then
        log "Headless --extract-runtime check skipped (--skip-verify)."
    elif [ "$HOST_OS" != "Darwin" ]; then
        size="$(file_size "$final")"
        [ "$size" -gt 1048576 ] || die "$final is unexpectedly small ($size bytes)"
        log "Headless --extract-runtime check skipped: not a macOS host ($HOST_OS). Binary exists: $final ($size bytes)."
    else
        step "Verify embedded payload extraction headlessly ($product)"
        verify_root="$STAGE/verify-$rid"
        mkdir -p "$verify_root"
        verify_ok=0
        if "$final" --extract-runtime "$verify_root"; then
            extracted=""
            for candidate in "$verify_root"/*; do
                if [ -d "$candidate" ] && [ -f "$candidate/.extracted" ]; then
                    extracted="$candidate"
                    break
                fi
            done
            if [ -n "$extracted" ] && [ -f "$extracted/scripts/stage_prepare.sh" ] && [ -f "$extracted/native/monogame-compat/out/MonoGame.Framework.dll" ] && [ -f "$extracted/bin/stardewmapi-nx" ] && [ -d "$extracted/inputs/mgruntime" ]; then
                verify_ok=1
                log "Headless extraction OK: $extracted"
            fi
        fi
        if [ "$verify_ok" != "1" ]; then
            case "$HOST_ARCH:$arch" in
                arm64:arm64|x86_64:x64) die "headless embedded payload extraction failed for $final" ;;
                *) warn "headless check failed for $final ($HOST_ARCH host, $arch target); cannot execute the other architecture here." ;;
            esac
        fi
    fi

    size="$(file_size "$final")"
    sha="$(sha256_of "$final")"
    log "  File:   $final"
    log "  Size:   $size bytes"
    log "  SHA256: $sha"
done

log ""
log "macOS release bundles ready in $OUT_DIR."
