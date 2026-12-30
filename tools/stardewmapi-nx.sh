#!/usr/bin/env bash
# stardewmapi-nx.sh - Linux/WSL/macOS launcher for the StardewMAPI-nx CLI.
#
# Runs the built CLI DLL when one exists, otherwise `dotnet run` on the CLI
# project. The CLI targets .NET 11 (global.json pins SDK 11.0.101); install the
# .NET 11 SDK. Arguments are passed through unchanged and the caller's current
# directory is preserved so relative paths in arguments keep working.
#
# Environment overrides:
#   STARDEWMAPI_NX_CLI_DLL          Explicit path to the built CLI DLL
#                                   (default assembly name: stardewmapi-nx.dll)
#   STARDEWMAPI_NX_CLI_PROJECT      Explicit path to StardewMAPI.Nx.Cli.csproj
#   STARDEWMAPI_NX_CONFIGURATION    Build configuration for dotnet run (Release)
#   STARDEWMAPI_NX_USE_DOTNET_RUN=1 Always use `dotnet run` instead of a built DLL
#   STARDEWMAPI_NX_DOTNET or DOTNET dotnet executable (default: dotnet)

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
export STARDEWMAPI_NX_REPO_ROOT="${STARDEWMAPI_NX_REPO_ROOT:-$REPO_ROOT}"
# The CLI's RepoLocator reads STARDEWMAPI_NX_ROOT.
export STARDEWMAPI_NX_ROOT="${STARDEWMAPI_NX_ROOT:-$REPO_ROOT}"

PROJECT="${STARDEWMAPI_NX_CLI_PROJECT:-$REPO_ROOT/src/StardewMAPI.Nx.Cli/StardewMAPI.Nx.Cli.csproj}"
PROJECT_DIR="$(dirname "$PROJECT")"
CONFIGURATION="${STARDEWMAPI_NX_CONFIGURATION:-Release}"
DOTNET_BIN="${STARDEWMAPI_NX_DOTNET:-${DOTNET:-dotnet}}"

fail() {
    printf 'stardewmapi-nx: ERROR: %s\n' "$*" >&2
    exit 1
}

if [[ "$DOTNET_BIN" == */* || "$DOTNET_BIN" == *\\* ]]; then
    [[ -x "$DOTNET_BIN" ]] || fail "dotnet executable not found or not executable: $DOTNET_BIN"
else
    command -v "$DOTNET_BIN" >/dev/null 2>&1 || fail "dotnet was not found in PATH. Install the .NET 11 SDK or set STARDEWMAPI_NX_DOTNET."
fi

export DOTNET_NOLOGO="${DOTNET_NOLOGO:-1}"
export DOTNET_CLI_TELEMETRY_OPTOUT="${DOTNET_CLI_TELEMETRY_OPTOUT:-1}"
export STARDEWMAPI_NX_DOTNET="$DOTNET_BIN"

CLI_DLL=""
if [[ -n "${STARDEWMAPI_NX_CLI_DLL:-}" ]]; then
    CLI_DLL="$STARDEWMAPI_NX_CLI_DLL"
    [[ -f "$CLI_DLL" ]] || fail "STARDEWMAPI_NX_CLI_DLL does not exist: $CLI_DLL"
elif [[ "${STARDEWMAPI_NX_USE_DOTNET_RUN:-0}" != "1" ]]; then
    # Prefer the DLL built for the project's current TargetFramework; never select a stale
    # older-TFM build (net10.0) just because it sorts first lexicographically.
    shopt -s nullglob
    tfm="$(sed -n 's/.*<TargetFramework>\([^<]*\)<\/TargetFramework>.*/\1/p' "$PROJECT" 2>/dev/null | head -n 1)"
    candidates=()
    if [[ -n "$tfm" ]]; then
        candidates=(
            "$PROJECT_DIR/bin/Release/$tfm/stardewmapi-nx.dll"
            "$PROJECT_DIR/bin/Release/$tfm/publish/stardewmapi-nx.dll"
            "$PROJECT_DIR/bin/Release/$tfm/StardewMAPI.Nx.Cli.dll"
            "$PROJECT_DIR/bin/Release/$tfm/publish/StardewMAPI.Nx.Cli.dll"
            "$PROJECT_DIR/bin/Debug/$tfm/stardewmapi-nx.dll"
            "$PROJECT_DIR/bin/Debug/$tfm/publish/stardewmapi-nx.dll"
            "$PROJECT_DIR/bin/Debug/$tfm/StardewMAPI.Nx.Cli.dll"
            "$PROJECT_DIR/bin/Debug/$tfm/publish/StardewMAPI.Nx.Cli.dll"
        )
    else
        candidates=(
            "$PROJECT_DIR"/bin/Release/*/stardewmapi-nx.dll
            "$PROJECT_DIR"/bin/Release/*/publish/stardewmapi-nx.dll
            "$PROJECT_DIR"/bin/Release/*/StardewMAPI.Nx.Cli.dll
            "$PROJECT_DIR"/bin/Release/*/publish/StardewMAPI.Nx.Cli.dll
            "$PROJECT_DIR"/bin/Debug/*/stardewmapi-nx.dll
            "$PROJECT_DIR"/bin/Debug/*/publish/stardewmapi-nx.dll
            "$PROJECT_DIR"/bin/Debug/*/StardewMAPI.Nx.Cli.dll
            "$PROJECT_DIR"/bin/Debug/*/publish/StardewMAPI.Nx.Cli.dll
        )
    fi
    shopt -u nullglob
    best=""
    for candidate in "${candidates[@]}"; do
        if [[ -f "$candidate" ]] && { [[ -z "$best" ]] || [[ "$candidate" -nt "$best" ]]; }; then
            best="$candidate"
        fi
    done
    if [[ -n "$best" ]]; then
        CLI_DLL="$best"
    fi
fi

if [[ -n "$CLI_DLL" ]]; then
    [[ -f "$CLI_DLL" ]] || fail "built CLI DLL not found: $CLI_DLL"
    exec "$DOTNET_BIN" "$CLI_DLL" "$@"
fi

if [[ -f "$PROJECT" ]]; then
    exec "$DOTNET_BIN" run --project "$PROJECT" --configuration "$CONFIGURATION" -- "$@"
fi

fail "CLI not found. Expected project '$PROJECT' (or a built stardewmapi-nx.dll under $PROJECT_DIR/bin/Release). Build src/StardewMAPI.Nx.Cli or set STARDEWMAPI_NX_CLI_PROJECT / STARDEWMAPI_NX_CLI_DLL."
