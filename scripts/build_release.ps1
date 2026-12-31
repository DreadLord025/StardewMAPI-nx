#Requires -Version 5.1
<#
.SYNOPSIS
Builds the single-file Windows release bundle dist\StardewMAPI.nx.Builder.exe.

.DESCRIPTION
1. Builds StardewMAPI-nx.sln in Release.
2. Publishes the CLI as a self-contained single-file stardewmapi-nx.exe.
3. Assembles a repo-like runtime payload (scripts, tool DLLs, native launcher sources,
   MonoGame compat DLL, no-JIT SMAPI outputs, link inputs) and zips it.
4. Publishes the WPF Builder GUI as a self-contained single-file exe with the payload zip
   embedded as the StardewMAPI.Nx.release-payload.zip resource.
5. Verifies the embedded payload headlessly via "StardewMAPI.nx.Builder.exe --extract-runtime <dir>".

.PARAMETER InputsDir
Link inputs directory copied to payload\inputs. Default: <repo>\inputs.
Pass -InputsDir explicitly when the inputs live elsewhere.

.PARAMETER OutDir
Output directory for the final exe (default: <repo>\dist).

.EXAMPLE
powershell -ExecutionPolicy Bypass -File scripts\build_release.ps1
#>
[CmdletBinding()]
param(
    [string]$InputsDir = '',
    [string]$OutDir = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$script:Step = 0

function Write-Step {
    param([string]$Message)
    $script:Step++
    Write-Host ''
    Write-Host ("[{0}] {1}" -f $script:Step, $Message)
}

function Join-Parts {
    param([string]$Base, [string[]]$Parts)
    $path = $Base
    foreach ($part in $Parts) {
        $path = [System.IO.Path]::Combine($path, $part)
    }
    return $path
}

function Invoke-Dotnet {
    param([string[]]$Arguments)
    Write-Host ("> dotnet " + ($Arguments -join ' '))
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw ("dotnet {0} failed with exit code {1}" -f $Arguments[0], $LASTEXITCODE)
    }
}

function Copy-Tree {
    param([string]$Source, [string]$Destination, [switch]$Required)
    if (-not (Test-Path -LiteralPath $Source -PathType Container)) {
        if ($Required) {
            throw "Required directory not found: $Source"
        }
        Write-Warning "skip (missing): $Source"
        return $false
    }
    $null = New-Item -ItemType Directory -Force -Path $Destination
    Get-ChildItem -LiteralPath $Source -Force | Copy-Item -Destination $Destination -Recurse -Force
    return $true
}

function Copy-FileIfExists {
    param([string]$Source, [string]$Destination)
    if (-not (Test-Path -LiteralPath $Source -PathType Leaf)) {
        return $false
    }
    $parent = Split-Path -Parent $Destination
    if ($parent -and -not (Test-Path -LiteralPath $parent -PathType Container)) {
        $null = New-Item -ItemType Directory -Force -Path $parent
    }
    Copy-Item -LiteralPath $Source -Destination $Destination -Force
    return $true
}

function Copy-GitSnapshot {
    # Copies the tracked files of a git checkout (no .git, bin, obj or untracked build junk).
    param([string]$SourceRoot, [string]$Destination)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $topLevel = (& git -C $SourceRoot rev-parse --show-toplevel 2>$null | Select-Object -First 1)
        if ($LASTEXITCODE -ne 0 -or -not $topLevel) {
            throw "git rev-parse --show-toplevel failed in $SourceRoot"
        }
        if ([System.IO.Path]::GetFullPath($topLevel).TrimEnd('\','/') -ne [System.IO.Path]::GetFullPath($SourceRoot).TrimEnd('\','/')) {
            throw "$SourceRoot is not a git repository top level (got $topLevel)"
        }
        # core.quotePath=false returns raw UTF-8 names instead of C-quoted escapes.
        $files = & git -C $SourceRoot -c core.quotePath=false ls-files
        $gitExit = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previous
    }
    if ($gitExit -ne 0) {
        throw "git ls-files failed in $SourceRoot (exit code $gitExit)"
    }
    $missing = 0
    $count = 0
    foreach ($relative in $files) {
        if (-not $relative) {
            continue
        }
        $from = Join-Path $SourceRoot ($relative -replace '/', '\')
        if (-not (Test-Path -LiteralPath $from -PathType Leaf)) {
            Write-Warning "tracked file missing from working tree: $relative"
            $missing++
            continue
        }
        $to = Join-Path $Destination ($relative -replace '/', '\')
        $parent = Split-Path -Parent $to
        if (-not (Test-Path -LiteralPath $parent -PathType Container)) {
            $null = New-Item -ItemType Directory -Force -Path $parent
        }
        Copy-Item -LiteralPath $from -Destination $to -Force
        $count++
    }
    return $count
}

$sln = Join-Path $repoRoot 'StardewMAPI-nx.sln'
if (-not (Test-Path -LiteralPath $sln -PathType Leaf)) {
    throw "StardewMAPI-nx.sln not found under $repoRoot; run this script from a repository checkout."
}

if ($OutDir) {
    if (-not [System.IO.Path]::IsPathRooted($OutDir)) {
        $OutDir = Join-Path $repoRoot $OutDir
    }
} else {
    $OutDir = Join-Path $repoRoot 'dist'
}
$OutDir = [System.IO.Path]::GetFullPath($OutDir)

$repoInputs = Join-Path $repoRoot 'inputs'
if ($InputsDir) {
    if (-not [System.IO.Path]::IsPathRooted($InputsDir)) {
        $InputsDir = Join-Path $repoRoot $InputsDir
    }
} elseif (Test-Path -LiteralPath $repoInputs -PathType Container) {
    $InputsDir = $repoInputs
} else {
    throw "Link inputs not found at $repoInputs. Pass -InputsDir <dir> containing mgruntime, turbo\lib and vulkan-headers."
}
if (-not (Test-Path -LiteralPath $InputsDir -PathType Container)) {
    throw "Link inputs directory not found: $InputsDir"
}
foreach ($requiredInput in @('mgruntime', 'turbo\lib', 'vulkan-headers')) {
    if (-not (Test-Path -LiteralPath (Join-Path $InputsDir $requiredInput) -PathType Container)) {
        throw "Link inputs incomplete under ${InputsDir}: missing $requiredInput (required: mgruntime, turbo\lib, vulkan-headers)."
    }
}

$stage = Join-Path ([System.IO.Path]::GetTempPath()) ("stardewmapi-nx-release-" + [Guid]::NewGuid().ToString('N'))
$payload = Join-Path $stage 'payload'
$cliPublish = Join-Path $stage 'cli'
$payloadZip = Join-Path $stage ('stardewmapi-nx-payload-' + [Guid]::NewGuid().ToString('N') + '.zip')
$verifyDir = Join-Path $stage 'verify'

# Tool outputs copied under their repo-relative paths; the CLI, stage scripts and the GUI
# preflight look them up at exactly these locations.
$requiredOutputTrees = @(
    'src\StardewMAPI.Nx.GamePatcher\Cli\bin\Release',
    'src\StardewMAPI.Nx.Patcher\Cli\bin\Release',
    'src\StardewMAPI.Nx.NativeStubs\Cli\bin\Release',
    'src\StardewMAPI.Nx.Baking\Cli\bin\Release',
    'src\StardewMAPI.Nx.ContentReaders\Cli\bin\Release',
    'src\StardewMAPI.Nx.SaveSerialization\Cli\bin\Release',
    'src\StardewMAPI.Nx.ModContent\bin\Release\net8.0'
)

# Stage helpers used when present (XNB/LZ4 transcode tools, optional transpiler host and JIT shim).
$optionalOutputTrees = @(
    'src\StardewMAPI.Nx.Xnb\Cli\bin\Release',
    'src\StardewMAPI.Nx.TranspilerHost\bin\Release\net8.0',
    'src\StardewMAPI.Nx.JitShim\bin\Release\net8.0'
)

try {
    Write-Step "Build solution (Release)"
    Invoke-Dotnet @('build', $sln, '-c', 'Release', '--nologo')

    Write-Step "Publish self-contained CLI (win-x64)"
    $cliProject = Join-Path $repoRoot 'src\StardewMAPI.Nx.Cli\StardewMAPI.Nx.Cli.csproj'
    # IL3000: the Patcher library reads Assembly.Location with empty-string fallbacks (single-file
    # safe); the pipeline itself runs the Patcher/Baking tool DLLs through "dotnet" from the payload.
    Invoke-Dotnet @(
        'publish', $cliProject, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
        '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true', '-p:DebugType=none', '-p:NoWarn=IL3000', '-o', $cliPublish
    )
    $cliExe = Join-Path $cliPublish 'stardewmapi-nx.exe'
    if (-not (Test-Path -LiteralPath $cliExe -PathType Leaf)) {
        throw "CLI publish did not produce $cliExe"
    }

    Write-Step "Assemble runtime payload"
    $null = New-Item -ItemType Directory -Force -Path $payload

    # Stage scripts, common.sh, Python helpers, aot-trim, docker and nsp resources.
    $null = Copy-Tree (Join-Path $repoRoot 'scripts') (Join-Path $payload 'scripts') -Required
    $scriptsPayload = Join-Path $payload 'scripts'
    Get-ChildItem -LiteralPath $scriptsPayload -Recurse -Directory -Force -Filter '__pycache__' |
        Remove-Item -Recurse -Force
    Get-ChildItem -LiteralPath $scriptsPayload -Recurse -File -Force -Filter '*.pyc' |
        Remove-Item -Force

    # The CLI is run directly from payload\bin by the GUI (CliLocator checks <root>\bin\stardewmapi-nx.exe).
    $binDir = Join-Path $payload 'bin'
    $null = New-Item -ItemType Directory -Force -Path $binDir
    Copy-Item -LiteralPath $cliExe -Destination (Join-Path $binDir 'stardewmapi-nx.exe') -Force

    foreach ($relative in $requiredOutputTrees) {
        $null = Copy-Tree (Join-Path $repoRoot $relative) (Join-Path $payload $relative) -Required
    }
    foreach ($relative in $optionalOutputTrees) {
        $null = Copy-Tree (Join-Path $repoRoot $relative) (Join-Path $payload $relative)
    }

    # Native launcher sources (stage_link.sh defaults to <repo>/src/native).
    $null = Copy-Tree (Join-Path $repoRoot 'src\native') (Join-Path $payload 'src\native') -Required

    # Compatible MonoGame.Framework.dll (stage_patch.sh / CLI ResolveMonogameDll default path).
    $compatDll = Join-Parts $repoRoot @('native', 'monogame-compat', 'out', 'MonoGame.Framework.dll')
    $compatTarget = Join-Parts $payload @('native', 'monogame-compat', 'out', 'MonoGame.Framework.dll')
    if (-not (Copy-FileIfExists $compatDll $compatTarget)) {
        throw "Missing compatible MonoGame.Framework.dll at $compatDll (build native/monogame-compat first)."
    }
    Copy-FileIfExists (Join-Parts $repoRoot @('native', 'monogame-compat', 'out', 'MonoGame.Framework.dll.sha256')) `
        (Join-Parts $payload @('native', 'monogame-compat', 'out', 'MonoGame.Framework.dll.sha256')) | Out-Null
    # Optional effect overlay consumed by stage_package.sh / stage_nsp.sh when present.
    $null = Copy-Tree (Join-Parts $repoRoot @('native', 'monogame-compat', 'effects')) `
        (Join-Parts $payload @('native', 'monogame-compat', 'effects'))

    # Switch-SMAPI:
    #  - source snapshot (README, upstream/README.md, upstream/SMAPI sources): the CLI build plan
    #    validates the embedded switch-smapi plugin against it (versions, upstream snapshot);
    #  - no-JIT SMAPI build outputs: stage_bake.sh / stage_patch.sh read them from the default
    #    paths under upstream/SMAPI/src/SMAPI/bin/Release and src/0Harmony/bin/Release.
    # The snapshot and no-JIT build outputs must come from the worktree submodule only.
    $smapiBuildRelative = 'upstream\SMAPI\src\SMAPI\bin\Release\StardewModdingAPI.dll'
    $worktreeSmapiRoot = Join-Path $repoRoot 'external\Switch-Smapi'
    $smapiArtifactRoot = $worktreeSmapiRoot
    if (-not (Test-Path -LiteralPath (Join-Path $worktreeSmapiRoot $smapiBuildRelative) -PathType Leaf)) {
        throw "No-JIT SMAPI build outputs not found under $worktreeSmapiRoot. Build external/Switch-Smapi with -p:SMAPI_NO_JIT=true -p:StardewMapiModContentPath=<repo>\src\StardewMAPI.Nx.ModContent\bin\Release\net6.0\StardewMAPI.Nx.ModContent.dll first (git submodule update --init --recursive)."
    }
    $smapiSourceRoot = $worktreeSmapiRoot
    if (-not ((Test-Path -LiteralPath (Join-Path $worktreeSmapiRoot 'README.md') -PathType Leaf) -and
              (Test-Path -LiteralPath (Join-Path $worktreeSmapiRoot 'src\managed\SwitchSMAPI\SwitchSMAPI.csproj') -PathType Leaf))) {
        throw "Switch-Smapi source snapshot is not present in this worktree's submodule ($worktreeSmapiRoot). Run 'git submodule update --init --recursive' first."
    }
    $smapiTargetRoot = Join-Path $payload 'external\Switch-Smapi'
    $snapshotCount = Copy-GitSnapshot $smapiSourceRoot $smapiTargetRoot
    Write-Host ("Switch-Smapi source snapshot: {0} files from {1}" -f $snapshotCount, $smapiSourceRoot)
    foreach ($relative in @(
        'upstream\SMAPI\src\SMAPI\bin\Release',
        'upstream\SMAPI\src\0Harmony\bin\Release',
        'src\managed\SwitchSMAPI\bin\Release\netstandard2.0',
        'src\compat\StardewModdingAPI\bin\Release\netstandard2.0',
        'sdk'
    )) {
        $null = Copy-Tree (Join-Path $smapiArtifactRoot $relative) (Join-Path $smapiTargetRoot $relative)
    }
    foreach ($relative in @('upstream\SMAPI\build\0Harmony.dll', 'upstream\SMAPI\build\0Harmony.xml')) {
        Copy-FileIfExists (Join-Path $smapiArtifactRoot $relative) (Join-Path $smapiTargetRoot $relative) | Out-Null
    }

    # Optional Switch assets overlay (prepare stage default <repo>/assets/switch).
    $assetsDir = Join-Path $repoRoot 'assets'
    if (Test-Path -LiteralPath (Join-Path $assetsDir 'switch') -PathType Container) {
        $null = Copy-Tree $assetsDir (Join-Path $payload 'assets') -Required
    } else {
        Write-Warning "assets\switch overlay not found; the prepare stage will ask for --overlay or --allow-missing-overlay."
    }

    # Link inputs (mgruntime, turbo libs, vulkan headers) -> payload\inputs.
    Write-Host "Link inputs: $InputsDir"
    $null = Copy-Tree $InputsDir (Join-Path $payload 'inputs') -Required

    Write-Step "Zip runtime payload"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($payload, $payloadZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
    $zipInfo = Get-Item -LiteralPath $payloadZip
    Write-Host ("Payload zip: {0:N1} MB" -f ($zipInfo.Length / 1MB))

    Write-Step "Publish Builder GUI with embedded payload (win-x64)"
    $null = New-Item -ItemType Directory -Force -Path $OutDir
    $guiProject = Join-Path $repoRoot 'src\StardewMAPI.Nx.Gui\StardewMAPI.Nx.Gui.csproj'
    $guiPublish = Join-Path $stage 'gui'
    # WPF on .NET 11 cannot load the mixed-mode DirectWriteForwarder.dll from an in-memory
    # single-file bundle (BadImageFormatException at startup), so the GUI uses the extract-all
    # single-file mode (NETSDK1244 is the expected, harmless SDK warning for that switch).
    # Publish into the temp stage and copy only the exe into OutDir, so other release artifacts
    # already present in dist/ (Linux/macOS bundles) are left untouched.
    Invoke-Dotnet @(
        'publish', $guiProject, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
        '-p:PublishSingleFile=true', '-p:IncludeAllContentForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true', '-p:DebugType=none', '-p:NoWarn=NETSDK1244',
        ("-p:StardewMapiEmbeddedPayload=" + $payloadZip), '-o', $guiPublish
    )
    $publishedExe = Join-Path $guiPublish 'StardewMAPI.nx.Builder.exe'
    if (-not (Test-Path -LiteralPath $publishedExe -PathType Leaf)) {
        throw "GUI publish did not produce $publishedExe"
    }
    $finalExe = Join-Path $OutDir 'StardewMAPI.nx.Builder.exe'
    Copy-Item -LiteralPath $publishedExe -Destination $finalExe -Force

    Write-Step "Verify embedded payload extraction headlessly"
    $extractArgs = @('--extract-runtime', ('"' + $verifyDir + '"'))
    $proc = Start-Process -FilePath $finalExe -ArgumentList $extractArgs -Wait -PassThru
    if ($proc.ExitCode -ne 0) {
        throw ("headless embedded payload extraction failed with exit code {0}" -f $proc.ExitCode)
    }
    $extracted = Get-ChildItem -LiteralPath $verifyDir -Directory -ErrorAction SilentlyContinue |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName '.extracted') } |
        Select-Object -First 1
    if ($null -eq $extracted) {
        throw "embedded payload was not extracted under $verifyDir"
    }
    if (-not (Test-Path -LiteralPath (Join-Path $extracted.FullName 'bin\stardewmapi-nx.exe') -PathType Leaf)) {
        throw "extracted payload has no bin\stardewmapi-nx.exe"
    }
    Write-Host ("Headless extraction OK: {0}" -f $extracted.FullName)

    $exeInfo = Get-Item -LiteralPath $finalExe
    $sha256 = (Get-FileHash -LiteralPath $finalExe -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host ''
    Write-Host 'Release bundle ready.'
    Write-Host ("  File:   {0}" -f $finalExe)
    Write-Host ("  Size:   {0:N1} MB ({1} bytes)" -f ($exeInfo.Length / 1MB), $exeInfo.Length)
    Write-Host ("  SHA256: {0}" -f $sha256)
} finally {
    if (Test-Path -LiteralPath $stage) {
        Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
    }
}
