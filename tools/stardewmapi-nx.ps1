# stardewmapi-nx.ps1 - Windows PowerShell launcher for the StardewMAPI-nx CLI.
#
# Runs the built CLI DLL when one exists, otherwise `dotnet run` on the CLI
# project. The CLI targets .NET 11 (global.json pins SDK 11.0.101); install the
# .NET 11 SDK. Arguments are passed through unchanged and the caller's current
# directory is preserved so relative paths keep working.
#
# Environment overrides:
#   STARDEWMAPI_NX_CLI_DLL          Explicit path to the built CLI DLL
#                                   (default assembly name: stardewmapi-nx.dll)
#   STARDEWMAPI_NX_CLI_PROJECT      Explicit path to StardewMAPI.Nx.Cli.csproj
#   STARDEWMAPI_NX_CONFIGURATION    Build configuration for dotnet run (Release)
#   STARDEWMAPI_NX_USE_DOTNET_RUN   Set to 1 to always use `dotnet run`
#   STARDEWMAPI_NX_DOTNET or DOTNET dotnet executable (default: dotnet)
#
# This wrapper only runs the CLI. On Windows the CLI is responsible for
# calling Linux stage scripts through WSL or Docker (see
# docs/research/toolchain-layout.md).

$ErrorActionPreference = 'Stop'

function Fail([string]$Message) {
    [Console]::Error.WriteLine("stardewmapi-nx: ERROR: $Message")
    exit 1
}

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = (Resolve-Path (Join-Path $scriptDir '..')).Path

if (-not $env:STARDEWMAPI_NX_REPO_ROOT) {
    $env:STARDEWMAPI_NX_REPO_ROOT = $repoRoot
}
# The CLI's RepoLocator reads STARDEWMAPI_NX_ROOT.
if (-not $env:STARDEWMAPI_NX_ROOT) {
    $env:STARDEWMAPI_NX_ROOT = $repoRoot
}

if ($env:STARDEWMAPI_NX_CLI_PROJECT) {
    $project = $env:STARDEWMAPI_NX_CLI_PROJECT
} else {
    $project = Join-Path $repoRoot 'src\StardewMAPI.Nx.Cli\StardewMAPI.Nx.Cli.csproj'
}
$projectDir = Split-Path -Parent $project

if ($env:STARDEWMAPI_NX_CONFIGURATION) {
    $configuration = $env:STARDEWMAPI_NX_CONFIGURATION
} else {
    $configuration = 'Release'
}

if ($env:STARDEWMAPI_NX_DOTNET) {
    $dotnet = $env:STARDEWMAPI_NX_DOTNET
} elseif ($env:DOTNET) {
    $dotnet = $env:DOTNET
} else {
    $dotnet = 'dotnet'
}

if (-not (Get-Command $dotnet -ErrorAction SilentlyContinue)) {
    Fail "dotnet was not found. Install the .NET 11 SDK or set STARDEWMAPI_NX_DOTNET. (tried: $dotnet)"
}

if (-not $env:DOTNET_NOLOGO) { $env:DOTNET_NOLOGO = '1' }
if (-not $env:DOTNET_CLI_TELEMETRY_OPTOUT) { $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1' }
$env:STARDEWMAPI_NX_DOTNET = $dotnet

$cliDll = $null
if ($env:STARDEWMAPI_NX_CLI_DLL) {
    $cliDll = $env:STARDEWMAPI_NX_CLI_DLL
    if (-not (Test-Path -LiteralPath $cliDll -PathType Leaf)) {
        Fail "STARDEWMAPI_NX_CLI_DLL does not exist: $cliDll"
    }
} elseif ($env:STARDEWMAPI_NX_USE_DOTNET_RUN -ne '1') {
    # Prefer the DLL built for the project's current TargetFramework; never select a stale
    # older-TFM build (net10.0) just because it sorts first lexicographically.
    $tfm = $null
    if (Test-Path -LiteralPath $project -PathType Leaf) {
        $match = Select-String -LiteralPath $project -Pattern '<TargetFramework>([^<]+)</TargetFramework>' | Select-Object -First 1
        if ($match) { $tfm = $match.Matches[0].Groups[1].Value }
    }
    $projectNameDlls = @('stardewmapi-nx.dll', 'StardewMAPI.Nx.Cli.dll')
    $found = @()
    foreach ($config in @('Release', 'Debug')) {
        if ($tfm) {
            foreach ($name in $projectNameDlls) {
                foreach ($sub in @('', 'publish')) {
                    $candidate = if ($sub) { Join-Path $projectDir "bin\$config\$tfm\$sub\$name" } else { Join-Path $projectDir "bin\$config\$tfm\$name" }
                    if (Test-Path -LiteralPath $candidate -PathType Leaf) {
                        $found += Get-Item -LiteralPath $candidate
                    }
                }
            }
        } else {
            foreach ($name in $projectNameDlls) {
                foreach ($sub in @('', 'publish')) {
                    $pattern = if ($sub) { Join-Path $projectDir "bin\$config\*\$sub\$name" } else { Join-Path $projectDir "bin\$config\*\$name" }
                    $found += @(Get-ChildItem -Path $pattern -File -ErrorAction SilentlyContinue)
                }
            }
        }
    }
    $best = $found | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    if ($best) {
        $cliDll = $best.FullName
    }
}

$cliArgs = @($args)

if ($cliDll) {
    if (-not (Test-Path -LiteralPath $cliDll -PathType Leaf)) {
        Fail "built CLI DLL not found: $cliDll"
    }
    & $dotnet $cliDll @cliArgs
    if ($null -eq $LASTEXITCODE) { exit 0 } else { exit $LASTEXITCODE }
}

if (Test-Path -LiteralPath $project -PathType Leaf) {
    & $dotnet run --project $project --configuration $configuration -- @cliArgs
    if ($null -eq $LASTEXITCODE) { exit 0 } else { exit $LASTEXITCODE }
}

Fail "CLI not found. Expected project '$project' (or a built stardewmapi-nx.dll under $projectDir\bin\Release). Build src/StardewMAPI.Nx.Cli or set STARDEWMAPI_NX_CLI_PROJECT / STARDEWMAPI_NX_CLI_DLL."
