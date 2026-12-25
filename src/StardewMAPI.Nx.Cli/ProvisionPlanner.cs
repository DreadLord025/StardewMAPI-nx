namespace StardewMAPI.Nx.Cli;

internal enum ProvisionToolKind
{
    DotNet,
    Python,
    Podman,
}

/// <summary>Archive container format of a pinned portable tool download.</summary>
internal enum ProvisionArchiveFormat
{
    TarGz,
    Zip,
}

/// <summary>A pinned portable tool archive (URL + checksum + install layout).</summary>
internal sealed record ProvisionToolArchive(
    string ToolId,
    string Title,
    string Version,
    string Platform,
    string Url,
    string ChecksumAlgorithm,
    string Checksum,
    string InstallDirectoryName,
    string? StripRoot,
    string ExecutableRelativePath,
    ProvisionArchiveFormat Format = ProvisionArchiveFormat.TarGz);

/// <summary>
/// Pinned portable distributions used by automatic provisioning. All of them extract into
/// <c>&lt;per-user data dir&gt;/tools/...</c>; nothing touches system directories and no sudo is
/// needed. Keep <see cref="DotNetSdkVersion"/> in sync with <c>global.json</c>.
/// </summary>
internal static class ProvisionCatalog
{
    public const string DotNetSdkVersion = "11.0.101";

    public const string PythonVersion = "3.12.16";

    public const string PythonReleaseTag = "20261215";

    public const string PodmanVersion = "6.2.1";

    public const string PodmanReleaseTag = "v6.2.1";

    public const string HomebrewInstallCommand = "/bin/bash -c \"$(curl -fsSL https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh)\"";

    public const string DockerDesktopDownloadArm64 = "https://desktop.docker.com/mac/main/arm64/Docker.dmg";

    public const string DockerDesktopDownloadX64 = "https://desktop.docker.com/mac/main/amd64/Docker.dmg";

    /// <summary>Official Docker Desktop installer for Windows x64 (silent install needs administrator approval).</summary>
    public const string DockerDesktopWindowsInstaller = "https://desktop.docker.com/win/main/amd64/Docker%20Desktop%20Installer.exe";

    /// <summary>File name of the downloaded Docker Desktop installer on Windows.</summary>
    public const string DockerDesktopWindowsInstallerFileName = "Docker Desktop Installer.exe";

    /// <summary>macOS portable .NET SDK URL (pinned <see cref="DotNetSdkVersion"/>).</summary>
    public static string DotnetSdkUrl(string arch) =>
        Find(ProvisionToolKind.DotNet, $"osx-{arch}")?.Url
        ?? throw new ArgumentOutOfRangeException(nameof(arch), arch, "No pinned .NET SDK for this macOS architecture.");

    /// <summary>SHA-512 for the macOS .NET SDK archive (from the official releases.json).</summary>
    public static string DotnetSdkSha512(string arch) =>
        Find(ProvisionToolKind.DotNet, $"osx-{arch}")?.Checksum
        ?? throw new ArgumentOutOfRangeException(nameof(arch), arch, "No pinned .NET SDK for this macOS architecture.");

    /// <summary>macOS portable Python (python-build-standalone) URL.</summary>
    public static string PythonUrl(string arch) =>
        Find(ProvisionToolKind.Python, $"osx-{arch}")?.Url
        ?? throw new ArgumentOutOfRangeException(nameof(arch), arch, "No pinned Python build for this macOS architecture.");

    /// <summary>SHA-256 for the macOS portable Python archive.</summary>
    public static string PythonSha256(string arch) =>
        Find(ProvisionToolKind.Python, $"osx-{arch}")?.Checksum
        ?? throw new ArgumentOutOfRangeException(nameof(arch), arch, "No pinned Python build for this macOS architecture.");

    public static string DockerDesktopDownload(string arch) => arch == "arm64" ? DockerDesktopDownloadArm64 : DockerDesktopDownloadX64;

    /// <summary>Platform tag used by <see cref="ProvisionProbe.Platform"/>: "linux-x64", "linux-arm64", "osx-arm64", ...</summary>
    public static string CurrentPlatform()
    {
        var os = OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "osx" : "win";
        var arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.X64 => "x64",
            System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
            System.Runtime.InteropServices.Architecture.X86 => "x86",
            System.Runtime.InteropServices.Architecture.Arm => "arm",
            var other => other.ToString().ToLowerInvariant(),
        };
        return $"{os}-{arch}";
    }

    public static ProvisionToolArchive? Find(ProvisionToolKind kind, string platform) => kind switch
    {
        ProvisionToolKind.DotNet => FindDotNet(platform),
        ProvisionToolKind.Python => FindPython(platform),
        ProvisionToolKind.Podman => FindPodman(platform),
        _ => null,
    };

    private static ProvisionToolArchive? FindDotNet(string platform)
    {
        var sha512 = platform switch
        {
            "linux-x64" => "295c0ef8402bc44557afca3ec502aae5cff0fd3b0311e3aa617b15b04d5346bec039012c109fc27f116ab4db2b96f3af0846d72b38dfc5fd7d1aa2c0fc2d6c06",
            "linux-arm64" => "cb8d2352cd729ecfdbf77df0f4fcd35304913bf4a6ad446c07a83b88190a51ec95a643372deca51e5d5ae24a7e539f347daefb7f8b3a20daf7c84d7d6847de7e",
            "osx-arm64" => "17157f56307df0688f6c9fc0d1ef7904288b7c61b61a05c7cd046056aa22ba6421ab4b2f8dd9ad5baba7a4292e80f4a92e0f028c6c57b62d6853d285b5fdfbd1",
            "osx-x64" => "0cc2ad04e1f67b17f280c9cb5b7bb37baf310f92246ee4f1937804973f2c2b880a4198a5777331c83cd565223023d9f82c440bfd94db599cec9d7506f61263e8",
            "win-x64" => "990af75124d50732a6a9455cef83ed6bdccb47e46a0aec558cddebcc7767efb7e2d84e1464dbf14f9343d00fbbee24ab43d3a82be0752e0736103a6be73d788f",
            _ => null,
        };
        if (sha512 is null)
        {
            return null;
        }

        var version = DotNetSdkVersion;
        var isWindows = platform.StartsWith("win-", StringComparison.OrdinalIgnoreCase);
        return new ProvisionToolArchive(
            "dotnet",
            $".NET SDK {version}",
            version,
            platform,
            $"https://builds.dotnet.microsoft.com/dotnet/Sdk/{version}/dotnet-sdk-{version}-{platform}.{(isWindows ? "zip" : "tar.gz")}",
            "sha512",
            sha512,
            $"dotnet/{version}",
            StripRoot: null,
            ExecutableRelativePath: isWindows ? "dotnet.exe" : "dotnet",
            Format: isWindows ? ProvisionArchiveFormat.Zip : ProvisionArchiveFormat.TarGz);
    }

    private static ProvisionToolArchive? FindPython(string platform)
    {
        var (triple, sha256) = platform switch
        {
            "linux-x64" => ("x86_64-unknown-linux-gnu", "bcf13b51a5db1de95ae4e72498c0d46f14dd79a7fee55b58cb7f4166687b9093"),
            "linux-arm64" => ("aarch64-unknown-linux-gnu", "71bdb4f0109369e12e46517eaf12b0b665164afa7742845e7bca9344ae66e7ae"),
            "osx-x64" => ("x86_64-apple-darwin", "b97d29d167d50b9e266b853edfcf8a2ff7923fb063cdf72c7e8f62e4ea9fc2f6"),
            "osx-arm64" => ("aarch64-apple-darwin", "8f49cf65aeaf5f9e412ba809c8fd298bdd062e51995dcbe68fc566d70495ead4"),
            "win-x64" => ("x86_64-pc-windows-msvc", "b5bd28026facbca690b9bd546d98e638a1fa9351298de0896f0d31073c4e7a81"),
            _ => (null, null),
        };
        if (triple is null || sha256 is null)
        {
            return null;
        }

        var version = PythonVersion;
        var tag = PythonReleaseTag;
        var isWindows = platform.StartsWith("win-", StringComparison.OrdinalIgnoreCase);
        return new ProvisionToolArchive(
            "python",
            $"Python {version}",
            version,
            platform,
            $"https://github.com/astral-sh/python-build-standalone/releases/download/{tag}/cpython-{version}%2B{tag}-{triple}-install_only.tar.gz",
            "sha256",
            sha256,
            $"python/{version}",
            StripRoot: "python",
            ExecutableRelativePath: isWindows ? "python.exe" : "bin/python3");
    }

    private static ProvisionToolArchive? FindPodman(string platform)
    {
        var (arch, sha256) = platform switch
        {
            "linux-x64" => ("amd64", "e95435d3ad37be41ec00a6b10ea5063563c9f8b485da47fbb1cbc21eb102464f"),
            "linux-arm64" => ("arm64", "8379c337701ec827bc86916478ba8953aca9992d0a08bc6b85a9de72e352f857"),
            _ => (null, null),
        };
        if (arch is null || sha256 is null)
        {
            return null;
        }

        var version = PodmanVersion;
        var stripRoot = $"podman-linux-{arch}";
        return new ProvisionToolArchive(
            "container-engine",
            $"portable rootless Podman {version}",
            version,
            platform,
            $"https://github.com/mgoltzsche/podman-static/releases/download/{PodmanReleaseTag}/{stripRoot}.tar.gz",
            "sha256",
            sha256,
            $"podman/{version}",
            StripRoot: stripRoot,
            ExecutableRelativePath: "usr/local/bin/podman");
    }
}

/// <summary>Observed host state fed into <see cref="ProvisionPlanner"/> (pure data, unit-testable).</summary>
internal sealed record ProvisionProbe
{
    public required string Platform { get; init; }

    public required string ToolsRoot { get; init; }

    /// <summary>Where installers are downloaded on Windows (<c>&lt;data root&gt;/downloads</c>); defaults to <see cref="ToolsRoot"/>.</summary>
    public string? DownloadsRoot { get; init; }

    public bool BashAvailable { get; init; } = true;

    public string? DotNetExecutable { get; init; }

    public string? DotNetVersion { get; init; }

    public string? PythonExecutable { get; init; }

    public string? PythonVersion { get; init; }

    /// <summary>"docker" or "podman" when a CLI was found (even if the daemon is not reachable).</summary>
    public string? EngineKind { get; init; }

    public string? EngineExecutable { get; init; }

    public string? EngineVersion { get; init; }

    public bool EngineDaemonReady { get; init; }

    public string? EngineProblem { get; init; }

    public bool ImagePresent { get; init; }

    public bool NeedContainer { get; init; } = true;

    public bool AllowPortableEngine { get; init; } = true;
}

internal enum ProvisionStepKind
{
    Present,
    Download,
    BuildImage,
    InstallDockerDesktop,
    Manual,
}

internal sealed record ProvisionStep
{
    public required string ToolId { get; init; }

    public required string Title { get; init; }

    public required ProvisionStepKind Kind { get; init; }

    public string? InstallDir { get; init; }

    public ProvisionToolArchive? Archive { get; init; }

    /// <summary>Container engine kind used by <see cref="ProvisionStepKind.BuildImage"/> ("docker"/"podman").</summary>
    public string? EngineKind { get; init; }

    public IReadOnlyList<string> LogLines { get; init; } = [];

    /// <summary>Logged by the executor when a portable download/probe cannot be used on this machine.</summary>
    public IReadOnlyList<string> FallbackLogLines { get; init; } = [];
}

internal sealed record ProvisionPlan
{
    public required IReadOnlyList<ProvisionStep> Steps { get; init; }

    public IReadOnlyList<string> LogLines => [.. Steps.SelectMany(static step => step.LogLines)];

    public bool HasWork => Steps.Any(static step => step.Kind is ProvisionStepKind.Download or ProvisionStepKind.BuildImage or ProvisionStepKind.InstallDockerDesktop);

    public bool RequiresManualAction => Steps.Any(static step => step.Kind == ProvisionStepKind.Manual);
}

/// <summary>
/// Pure planner: missing-tool detection and log text for automatic provisioning. No filesystem,
/// process or network access happens here, so unit tests drive it with fabricated probes.
/// </summary>
internal static class ProvisionPlanner
{
    public const string LogPrefix = "provision: ";

    public static ProvisionPlan CreatePlan(ProvisionProbe probe, string toolchainImage)
    {
        var steps = new List<ProvisionStep>();
        AddBash(steps, probe);
        AddDotNet(steps, probe);
        AddPython(steps, probe);
        if (probe.NeedContainer)
        {
            AddContainer(steps, probe, toolchainImage);
        }

        return new ProvisionPlan { Steps = steps };
    }

    private static ProvisionStep Present(string toolId, string title, params string[] logLines) =>
        new() { ToolId = toolId, Title = title, Kind = ProvisionStepKind.Present, LogLines = logLines };

    private static ProvisionStep Manual(string toolId, string title, params string[] logLines) =>
        new() { ToolId = toolId, Title = title, Kind = ProvisionStepKind.Manual, LogLines = logLines };

    private static bool IsWindowsPlatform(ProvisionProbe probe) =>
        probe.Platform.StartsWith("win", StringComparison.OrdinalIgnoreCase);

    private static string ElevationHint(ProvisionProbe probe) =>
        IsWindowsPlatform(probe) ? "no administrator rights needed" : "no sudo needed";

    private static string DownloadsDirectory(ProvisionProbe probe) =>
        string.IsNullOrWhiteSpace(probe.DownloadsRoot) ? probe.ToolsRoot : probe.DownloadsRoot;

    private static void AddBash(List<ProvisionStep> steps, ProvisionProbe probe)
    {
        if (probe.BashAvailable)
        {
            steps.Add(Present("bash", "bash", $"{LogPrefix}ok: bash found"));
            return;
        }

        if (IsWindowsPlatform(probe))
        {
            steps.Add(Manual(
                "bash",
                "bash",
                $"{LogPrefix}missing: bash (host stages are bash scripts under scripts/stage_*.sh)",
                $"{LogPrefix}cannot install bash automatically; install Git for Windows (Git Bash), make sure 'bash' is on PATH (for example C:\\Program Files\\Git\\bin), and re-run"));
            return;
        }

        steps.Add(Manual(
            "bash",
            "bash",
            $"{LogPrefix}missing: bash (host stages are bash scripts under scripts/stage_*.sh)",
            $"{LogPrefix}cannot install bash automatically; install it with your system package manager (for example: sudo apt install bash) and re-run"));
    }

    private static bool IsDotNetSdk11(string? version) =>
        version is not null && version.Trim().StartsWith("11.", StringComparison.Ordinal);

    private static void AddDotNet(List<ProvisionStep> steps, ProvisionProbe probe)
    {
        var version = ProvisionCatalog.DotNetSdkVersion;
        var title = $".NET SDK {version}";
        if (IsDotNetSdk11(probe.DotNetVersion) && !string.IsNullOrWhiteSpace(probe.DotNetExecutable))
        {
            steps.Add(Present("dotnet", title, $"{LogPrefix}ok: .NET SDK {probe.DotNetVersion} ({probe.DotNetExecutable})"));
            return;
        }

        var missingDetail = probe.DotNetExecutable is null
            ? "dotnet not found on PATH"
            : $"found dotnet {probe.DotNetVersion ?? "unknown"} at {probe.DotNetExecutable}, need 11.x";
        var archive = ProvisionCatalog.Find(ProvisionToolKind.DotNet, probe.Platform);
        if (archive is null)
        {
            steps.Add(Manual(
                "dotnet",
                title,
                $"{LogPrefix}missing: {title} ({missingDetail}); host stages run the tool DLLs with dotnet",
                $"{LogPrefix}no portable .NET SDK download is pinned for platform '{probe.Platform}'; install the .NET 11 SDK from https://dot.net and re-run"));
            return;
        }

        var installDir = Path.Combine(probe.ToolsRoot, archive.InstallDirectoryName);
        steps.Add(new ProvisionStep
        {
            ToolId = "dotnet",
            Title = title,
            Kind = ProvisionStepKind.Download,
            InstallDir = installDir,
            Archive = archive,
            LogLines =
            [
                $"{LogPrefix}missing: {title} ({missingDetail}); host stages run the tool DLLs with dotnet",
                $"{LogPrefix}{title} will now be downloaded and configured automatically ({ElevationHint(probe)})",
                $"{LogPrefix}install dir: {installDir} (portable per-user dir; delete it to undo)",
                $"{LogPrefix}source: {archive.Url} ({archive.ChecksumAlgorithm} {archive.Checksum})",
            ],
        });
    }

    private static void AddPython(List<ProvisionStep> steps, ProvisionProbe probe)
    {
        if (!string.IsNullOrWhiteSpace(probe.PythonExecutable) && !string.IsNullOrWhiteSpace(probe.PythonVersion))
        {
            steps.Add(Present("python", "Python 3", $"{LogPrefix}ok: Python {probe.PythonVersion} ({probe.PythonExecutable})"));
            return;
        }

        var archive = ProvisionCatalog.Find(ProvisionToolKind.Python, probe.Platform);
        if (archive is null)
        {
            steps.Add(Manual(
                "python",
                "Python 3",
                $"{LogPrefix}missing: Python 3 (python3 not found on PATH; host stage scripts run scripts/*.py helpers)",
                $"{LogPrefix}no portable Python build is pinned for platform '{probe.Platform}'; install Python 3 with your package manager and re-run"));
            return;
        }

        var installDir = Path.Combine(probe.ToolsRoot, archive.InstallDirectoryName);
        steps.Add(new ProvisionStep
        {
            ToolId = "python",
            Title = archive.Title,
            Kind = ProvisionStepKind.Download,
            InstallDir = installDir,
            Archive = archive,
            LogLines =
            [
                $"{LogPrefix}missing: Python 3 (python3 not found on PATH; host stage scripts run scripts/*.py helpers)",
                $"{LogPrefix}{archive.Title} will now be downloaded and configured automatically ({ElevationHint(probe)})",
                $"{LogPrefix}install dir: {installDir} (portable per-user dir; delete it to undo)",
                $"{LogPrefix}source: {archive.Url} ({archive.ChecksumAlgorithm} {archive.Checksum})",
            ],
        });
    }

    private static void AddWindowsDocker(List<ProvisionStep> steps, ProvisionProbe probe, string toolchainImage)
    {
        var imageTitle = $"Toolchain image {toolchainImage}";
        var downloadsDir = DownloadsDirectory(probe);
        var installerPath = Path.Combine(downloadsDir, ProvisionCatalog.DockerDesktopWindowsInstallerFileName);
        steps.Add(new ProvisionStep
        {
            ToolId = "container-engine",
            Title = "Docker Desktop",
            Kind = ProvisionStepKind.InstallDockerDesktop,
            InstallDir = downloadsDir,
            EngineKind = "docker",
            LogLines =
            [
                $"{LogPrefix}missing: Docker Desktop (docker not found on PATH; the aot/link/nsp stages run in {toolchainImage})",
                $"{LogPrefix}Docker Desktop will now be downloaded and installed automatically (official installer; silent install needs administrator approval)",
                $"{LogPrefix}installer: {installerPath} (download dir; delete it to undo)",
                $"{LogPrefix}source: {ProvisionCatalog.DockerDesktopWindowsInstaller} (upstream does not publish a checksum; sha256 is computed and logged after download)",
            ],
            FallbackLogLines =
            [
                $"{LogPrefix}manual action required: install Docker Desktop from {installerPath} (run as administrator, accept the license, keep the Linux containers / WSL 2 backend)",
                $"{LogPrefix}start Docker Desktop and wait until it reports 'Docker Desktop is running', then re-run 'stardewmapi-nx provision' (or press Run preflight / Build in the GUI)",
                $"{LogPrefix}or run the host stages without a container: '--no-docker'",
            ],
        });

        if (!probe.ImagePresent)
        {
            steps.Add(new ProvisionStep
            {
                ToolId = "toolchain-image",
                Title = imageTitle,
                Kind = ProvisionStepKind.BuildImage,
                EngineKind = "docker",
                LogLines =
                [
                    $"{LogPrefix}missing: {imageTitle} (docker image inspect failed)",
                    $"{LogPrefix}after Docker Desktop is running, {imageTitle} will be built automatically with scripts/docker/build_release_sdk_image.sh using docker",
                    $"{LogPrefix}location: the Docker Desktop image store (not inside {probe.ToolsRoot}); remove with 'docker rmi {toolchainImage}' to undo",
                ],
            });
        }
    }

    private static void AddContainer(List<ProvisionStep> steps, ProvisionProbe probe, string toolchainImage)
    {
        var imageTitle = $"Toolchain image {toolchainImage}";
        if (!string.IsNullOrWhiteSpace(probe.EngineKind) && probe.EngineDaemonReady)
        {
            steps.Add(Present(
                "container-engine",
                $"Container engine ({probe.EngineKind})",
                $"{LogPrefix}ok: container engine {probe.EngineKind} {probe.EngineVersion} ({probe.EngineExecutable})"));

            if (probe.ImagePresent)
            {
                steps.Add(Present("toolchain-image", imageTitle, $"{LogPrefix}ok: {imageTitle} is present"));
                return;
            }

            steps.Add(new ProvisionStep
            {
                ToolId = "toolchain-image",
                Title = imageTitle,
                Kind = ProvisionStepKind.BuildImage,
                EngineKind = probe.EngineKind,
                LogLines =
                [
                    $"{LogPrefix}missing: {imageTitle} ({probe.EngineKind} image inspect failed)",
                    $"{LogPrefix}{imageTitle} will now be built automatically with scripts/docker/build_release_sdk_image.sh using {probe.EngineKind}",
                    $"{LogPrefix}location: the {probe.EngineKind} image store (not inside {probe.ToolsRoot}); remove with '{probe.EngineKind} rmi {toolchainImage}' to undo",
                ],
            });
            return;
        }

        if (!string.IsNullOrWhiteSpace(probe.EngineKind))
        {
            var problem = string.IsNullOrWhiteSpace(probe.EngineProblem) ? string.Empty : $": {probe.EngineProblem}";
            var fix = IsWindowsPlatform(probe)
                ? $"{LogPrefix}fix: start Docker Desktop from the Start menu and wait until it reports 'Docker Desktop is running', then re-run"
                : $"{LogPrefix}fix: start the {probe.EngineKind} daemon (for Docker Desktop open the app; on Linux try 'sudo systemctl enable --now docker'), make sure your user may use it (add yourself to the 'docker' group) or install rootless Podman, then re-run";
            steps.Add(Manual(
                "container-engine",
                $"Container engine ({probe.EngineKind})",
                $"{LogPrefix}missing: working container engine ({probe.EngineKind} CLI found at {probe.EngineExecutable}, but the daemon is not reachable{problem})",
                $"{LogPrefix}cannot configure the container engine daemon automatically; the aot/link/nsp stages run in {toolchainImage}",
                fix,
                $"{LogPrefix}or run the host stages without a container: '--no-docker'"));
            return;
        }

        if (IsWindowsPlatform(probe))
        {
            AddWindowsDocker(steps, probe, toolchainImage);
            return;
        }

        if (probe.Platform.StartsWith("osx-", StringComparison.OrdinalIgnoreCase))
        {
            var arch = probe.Platform["osx-".Length..];
            var dmgUrl = ProvisionCatalog.DockerDesktopDownload(arch);
            steps.Add(Manual(
                "container-engine",
                "Container engine",
                $"{LogPrefix}missing: container engine (neither docker nor podman found; the aot/link/nsp stages run in {toolchainImage})",
                $"{LogPrefix}macOS: install Colima + Docker CLI with Homebrew ('{ProvisionCatalog.HomebrewInstallCommand}', then 'brew install docker colima' and 'colima start --cpu 4 --memory 8'), or install Docker Desktop: {dmgUrl}",
                $"{LogPrefix}or run the host stages without a container: '--no-docker'"));
            return;
        }

        ProvisionToolArchive? archive = probe.AllowPortableEngine ? ProvisionCatalog.Find(ProvisionToolKind.Podman, probe.Platform) : null;
        if (archive is null)
        {
            steps.Add(Manual(
                "container-engine",
                "Container engine",
                $"{LogPrefix}missing: container engine (neither docker nor podman found; the aot/link/nsp stages run in {toolchainImage})",
                $"{LogPrefix}portable rootless Podman is not available for platform '{probe.Platform}' or was disabled (STARDEWMAPI_NX_NO_PORTABLE_ENGINE=1)",
                $"{LogPrefix}fix: install Docker Engine or Podman with your package manager (for example: sudo apt install docker.io, or sudo apt install podman), then re-run",
                $"{LogPrefix}or run the host stages without a container: '--no-docker'"));
            return;
        }

        var installDir = Path.Combine(probe.ToolsRoot, archive.InstallDirectoryName);
        var fallback = new[]
        {
            $"{LogPrefix}manual action required: the portable rootless Podman engine could not be used on this machine",
            $"{LogPrefix}the toolchain image build and the aot/link/nsp stages need a working container engine",
            $"{LogPrefix}fix: install Docker Engine or Podman with your package manager (for example: sudo apt install docker.io, or sudo apt install podman), start it, then re-run",
            $"{LogPrefix}or run the host stages without a container: '--no-docker'",
        };
        steps.Add(new ProvisionStep
        {
            ToolId = "container-engine",
            Title = archive.Title,
            Kind = ProvisionStepKind.Download,
            InstallDir = installDir,
            Archive = archive,
            LogLines =
            [
                $"{LogPrefix}missing: container engine (neither docker nor podman found; the aot/link/nsp stages run in {toolchainImage})",
                $"{LogPrefix}{archive.Title} will now be downloaded and configured automatically (no sudo needed)",
                $"{LogPrefix}install dir: {installDir} (portable per-user dir; delete it to undo)",
                $"{LogPrefix}source: {archive.Url} ({archive.ChecksumAlgorithm} {archive.Checksum})",
            ],
            FallbackLogLines = fallback,
        });

        if (!probe.ImagePresent)
        {
            steps.Add(new ProvisionStep
            {
                ToolId = "toolchain-image",
                Title = imageTitle,
                Kind = ProvisionStepKind.BuildImage,
                EngineKind = "podman",
                LogLines =
                [
                    $"{LogPrefix}missing: {imageTitle} (not present in the portable Podman image store)",
                    $"{LogPrefix}after portable Podman is ready, {imageTitle} will be built automatically with scripts/docker/build_release_sdk_image.sh",
                    $"{LogPrefix}location: the Podman image store under your home directory (~/.local/share/containers); remove with 'podman rmi {toolchainImage}' to undo",
                ],
            });
        }
    }
}
