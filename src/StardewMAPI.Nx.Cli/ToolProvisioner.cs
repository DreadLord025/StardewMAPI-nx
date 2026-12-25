using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace StardewMAPI.Nx.Cli;

/// <summary>Portable per-user directories used for auto-provisioned tools.</summary>
internal sealed record ProvisionToolPaths(string SupportRoot, string ToolsRoot, string DownloadsRoot)
{
    public string DotnetRoot => Path.Combine(ToolsRoot, "dotnet");

    public string PythonRoot => Path.Combine(ToolsRoot, "python");
}

internal static class ProvisionPaths
{
    /// <summary>
    /// Portable per-user support directory (no admin rights required):
    /// macOS <c>~/Library/Application Support/StardewMAPI-nx</c>,
    /// Windows <c>%LOCALAPPDATA%\StardewMAPI-nx</c>,
    /// Linux <c>$XDG_DATA_HOME/stardewmapi-nx</c> (default <c>~/.local/share/stardewmapi-nx</c>).
    /// </summary>
    public static string ResolveSupportRoot(bool isMacOS, bool isWindows, string? homeDirectory, string? localApplicationData, string? xdgDataHome)
    {
        var home = string.IsNullOrWhiteSpace(homeDirectory) ? "." : homeDirectory;
        if (isMacOS)
        {
            return Path.Combine(home, "Library", "Application Support", ReleasePayloadBootstrap.AppDirectoryName);
        }

        if (isWindows)
        {
            var local = string.IsNullOrWhiteSpace(localApplicationData) ? home : localApplicationData;
            return Path.Combine(local, ReleasePayloadBootstrap.AppDirectoryName);
        }

        var data = string.IsNullOrWhiteSpace(xdgDataHome) ? Path.Combine(home, ".local", "share") : xdgDataHome;
        return Path.Combine(data, "stardewmapi-nx");
    }

    public static ProvisionToolPaths ResolveToolPaths(bool isMacOS, bool isWindows, string? homeDirectory, string? localApplicationData, string? xdgDataHome)
    {
        var support = ResolveSupportRoot(isMacOS, isWindows, homeDirectory, localApplicationData, xdgDataHome);
        return new ProvisionToolPaths(support, Path.Combine(support, "tools"), Path.Combine(support, "downloads"));
    }

    public static ProvisionToolPaths ResolveCurrent() =>
        ResolveToolPaths(
            OperatingSystem.IsMacOS(),
            OperatingSystem.IsWindows(),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetEnvironmentVariable("LOCALAPPDATA"),
            Environment.GetEnvironmentVariable("XDG_DATA_HOME"));

    /// <summary>Maps the current OS architecture to the portable tool archive arch (arm64 / x64).</summary>
    public static string CurrentArch() => RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
}

/// <summary>Pinned portable tool downloads and manual fallbacks.</summary>
internal static class ProvisionCatalog
{
    public const string DotnetSdkVersion = "11.0.101"; // pinned by global.json
    public const string PythonVersion = "3.12.16";
    public const string PythonReleaseTag = "20261215";
    public const string HomebrewInstallCommand = "/bin/bash -c \"$(curl -fsSL https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh)\"";
    public const string DockerDesktopDownloadArm64 = "https://desktop.docker.com/mac/main/arm64/Docker.dmg";
    public const string DockerDesktopDownloadX64 = "https://desktop.docker.com/mac/main/amd64/Docker.dmg";

    public static string DotnetSdkUrl(string arch) =>
        $"https://builds.dotnet.microsoft.com/dotnet/Sdk/{DotnetSdkVersion}/dotnet-sdk-{DotnetSdkVersion}-osx-{arch}.tar.gz";

    /// <summary>SHA-512 from https://builds.dotnet.microsoft.com/dotnet/release-metadata/11.0/releases.json (SDK 11.0.101).</summary>
    public static string DotnetSdkSha512(string arch) => arch == "arm64"
        ? "17157f56307df0688f6c9fc0d1ef7904288b7c61b61a05c7cd046056aa22ba6421ab4b2f8dd9ad5baba7a4292e80f4a92e0f028c6c57b62d6853d285b5fdfbd1"
        : "0cc2ad04e1f67b17f280c9cb5b7bb37baf310f92246ee4f1937804973f2c2b880a4198a5777331c83cd565223023d9f82c440bfd94db599cec9d7506f61263e8";

    public static long DotnetSdkSize(string arch) => arch == "arm64" ? 201069458 : 210524664;

    /// <summary>python-build-standalone release 20261215 (CPython 3.12.16, install_only).</summary>
    public static string PythonUrl(string arch)
    {
        var triple = arch == "arm64" ? "aarch64" : "x86_64";
        return $"https://github.com/astral-sh/python-build-standalone/releases/download/{PythonReleaseTag}/cpython-{PythonVersion}%2B{PythonReleaseTag}-{triple}-apple-darwin-install_only.tar.gz";
    }

    /// <summary>SHA-256 from the python-build-standalone 20261215 SHA256SUMS asset.</summary>
    public static string PythonSha256(string arch) => arch == "arm64"
        ? "8f49cf65aeaf5f9e412ba809c8fd298bdd062e51995dcbe68fc566d70495ead4"
        : "b97d29d167d50b9e266b853edfcf8a2ff7923fb063cdf72c7e8f62e4ea9fc2f6";

    public static long PythonSize(string arch) => arch == "arm64" ? 22885300 : 22417057;

    public static string DockerDesktopDownload(string arch) => arch == "arm64" ? DockerDesktopDownloadArm64 : DockerDesktopDownloadX64;
}

/// <summary>Result of the read-only system probe that feeds <see cref="ProvisionPlanner.BuildPlan"/>.</summary>
internal sealed record ProvisionProbe
{
    public string? DotnetPath { get; init; }

    public string? DotnetVersion { get; init; }

    public string? PythonPath { get; init; }

    public string? PythonVersion { get; init; }

    public string? DockerPath { get; init; }

    public bool DockerReady { get; init; }

    public string? ColimaPath { get; init; }

    public string? BrewPath { get; init; }

    public bool ToolchainImagePresent { get; init; }
}

internal sealed record ProvisionPlanCommand(string FileName, IReadOnlyList<string> Arguments, TimeSpan Timeout, string? WorkingDirectory = null);

internal enum ProvisionStepKind
{
    Ready,
    PortableArchive,
    RunCommands,
    Manual,
}

/// <summary>One tool/file in the provisioning plan: either present, a portable archive to unpack, commands to run, or a manual step.</summary>
internal sealed record ProvisionStep
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public ProvisionStepKind Kind { get; init; }

    public string? Current { get; init; }

    public string? MissingReason { get; init; }

    public string? TargetDir { get; init; }

    public string? StorageNote { get; init; }

    public string? DownloadUrl { get; init; }

    public string? ExpectedHash { get; init; }

    public string? HashAlgorithm { get; init; }

    public long? DownloadSizeBytes { get; init; }

    /// <summary>Executable (relative to <see cref="TargetDir"/>, '/' separated) that must exist after extraction.</summary>
    public string? ExecutableRelativePath { get; init; }

    /// <summary>Directories prepended to PATH once the step is ready; "{target}" expands to <see cref="TargetDir"/>.</summary>
    public IReadOnlyList<string> EnvironmentPaths { get; init; } = [];

    /// <summary>Environment variables set once the step is ready; "{target}" expands to <see cref="TargetDir"/>.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> EnvironmentVariables { get; init; } = [];

    public IReadOnlyList<ProvisionPlanCommand> Commands { get; init; } = [];

    public string? ManualInstructions { get; init; }

    /// <summary>True for the toolchain image step: skipped when the container runtime could not be provisioned.</summary>
    public bool DependsOnContainerRuntime { get; init; }
}

internal sealed record ProvisionContext
{
    public bool IsMacOS { get; init; }

    public bool IsWindows { get; init; }

    public string Arch { get; init; } = "x64";

    public ProvisionToolPaths Paths { get; init; } = new(string.Empty, string.Empty, string.Empty);

    public string? RuntimeRoot { get; init; }

    public string? HomeDirectory { get; init; }

    public Func<string, string?> GetEnvironmentVariable { get; init; } = Environment.GetEnvironmentVariable;

    public Action<string, string?> SetEnvironmentVariable { get; init; } = Environment.SetEnvironmentVariable;
}

/// <summary>Builds the deterministic provisioning plan from a probe (pure; no I/O besides optional runtime-root checks).</summary>
internal static class ProvisionPlanner
{
    public const string ToolchainImage = BuildOrchestrator.DefaultDockerImage;

    private static readonly (string RelativePath, bool IsDirectory)[] RequiredRuntimeFiles =
    [
        ("scripts/stage_prepare.sh", false),
        ("scripts/stage_patch.sh", false),
        ("scripts/stage_aot.sh", false),
        ("scripts/stage_link.sh", false),
        ("scripts/stage_package.sh", false),
        ("scripts/docker/build_release_sdk_image.sh", false),
        ("native/monogame-compat/out/MonoGame.Framework.dll", false),
        ("external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll", false),
        ("inputs/mgruntime", true),
    ];

    public static IReadOnlyList<string> RequiredRuntimeFileList() => [.. RequiredRuntimeFiles.Select(static item => item.RelativePath)];

    public static IReadOnlyList<ProvisionStep> BuildPlan(ProvisionProbe probe, ProvisionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(ctx);
        return
        [
            BuildDotnetStep(probe, ctx),
            BuildPythonStep(probe, ctx),
            BuildContainerStep(probe, ctx),
            BuildToolchainImageStep(probe, ctx),
            BuildRuntimeFilesStep(ctx),
        ];
    }

    private static ProvisionStep BuildDotnetStep(ProvisionProbe probe, ProvisionContext ctx)
    {
        var dotnetRoot = ctx.Paths.DotnetRoot;
        var ready = probe.DotnetVersion is { Length: > 0 } version && version.StartsWith("11.", StringComparison.Ordinal);
        if (ready)
        {
            var portable = probe.DotnetPath is { Length: > 0 } path && IsUnder(path, dotnetRoot);
            return new ProvisionStep
            {
                Id = "dotnet-sdk",
                Title = ".NET SDK",
                Kind = ProvisionStepKind.Ready,
                Current = $"SDK {probe.DotnetVersion} at {probe.DotnetPath}",
                TargetDir = portable ? dotnetRoot : null,
                EnvironmentPaths = portable ? ["{target}"] : [],
                EnvironmentVariables = portable ? DotnetEnvironment() : [],
            };
        }

        var reason = probe.DotnetPath is null
            ? "dotnet not found on PATH"
            : $"dotnet {probe.DotnetVersion ?? "unknown"} found at {probe.DotnetPath}; SDK 11.x is required";
        var title = $".NET SDK {ProvisionCatalog.DotnetSdkVersion}";
        if (ctx.IsMacOS)
        {
            return new ProvisionStep
            {
                Id = "dotnet-sdk",
                Title = title,
                Kind = ProvisionStepKind.PortableArchive,
                MissingReason = reason,
                TargetDir = dotnetRoot,
                StorageNote = $"{dotnetRoot} (portable SDK; delete this directory to undo)",
                DownloadUrl = ProvisionCatalog.DotnetSdkUrl(ctx.Arch),
                ExpectedHash = ProvisionCatalog.DotnetSdkSha512(ctx.Arch),
                HashAlgorithm = "SHA-512",
                DownloadSizeBytes = ProvisionCatalog.DotnetSdkSize(ctx.Arch),
                ExecutableRelativePath = "dotnet",
                EnvironmentPaths = ["{target}"],
                EnvironmentVariables = DotnetEnvironment(),
            };
        }

        return Manual("dotnet-sdk", title, reason, $"Install the .NET 11 SDK ({ProvisionCatalog.DotnetSdkVersion}) manually: https://dotnet.microsoft.com/download/dotnet/11.0 (portable auto-download is implemented for macOS).");
    }

    private static ProvisionStep BuildPythonStep(ProvisionProbe probe, ProvisionContext ctx)
    {
        var pythonRoot = ctx.Paths.PythonRoot;
        if (probe.PythonPath is { Length: > 0 } path)
        {
            var portable = IsUnder(path, pythonRoot);
            return new ProvisionStep
            {
                Id = "python",
                Title = "Python 3",
                Kind = ProvisionStepKind.Ready,
                Current = $"{probe.PythonVersion ?? "python3"} at {path}",
                TargetDir = portable ? pythonRoot : null,
                EnvironmentPaths = portable ? ["{target}/bin"] : [],
                EnvironmentVariables = portable ? PythonEnvironment() : [],
            };
        }

        const string reason = "python3 not found on PATH";
        if (ctx.IsMacOS)
        {
            return new ProvisionStep
            {
                Id = "python",
                Title = $"Python {ProvisionCatalog.PythonVersion}",
                Kind = ProvisionStepKind.PortableArchive,
                MissingReason = reason,
                TargetDir = pythonRoot,
                StorageNote = $"{pythonRoot} (portable python-build-standalone; delete this directory to undo)",
                DownloadUrl = ProvisionCatalog.PythonUrl(ctx.Arch),
                ExpectedHash = ProvisionCatalog.PythonSha256(ctx.Arch),
                HashAlgorithm = "SHA-256",
                DownloadSizeBytes = ProvisionCatalog.PythonSize(ctx.Arch),
                ExecutableRelativePath = "bin/python3",
                EnvironmentPaths = ["{target}/bin"],
                EnvironmentVariables = PythonEnvironment(),
            };
        }

        return Manual("python", "Python 3", reason, "Install Python 3 so that 'python3' is on PATH (package manager or python.org).");
    }

    private static ProvisionStep BuildContainerStep(ProvisionProbe probe, ProvisionContext ctx)
    {
        var pathHints = new List<string>();
        if (probe.DockerPath is { Length: > 0 } dockerPath && Path.GetDirectoryName(dockerPath) is { Length: > 0 } dockerDir)
        {
            pathHints.Add(dockerDir);
        }

        if (probe.BrewPath is { Length: > 0 } brewPath && Path.GetDirectoryName(brewPath) is { Length: > 0 } brewDir && !pathHints.Contains(brewDir))
        {
            pathHints.Add(brewDir);
        }

        if (ctx.IsMacOS)
        {
            foreach (var common in new[] { "/opt/homebrew/bin", "/usr/local/bin" })
            {
                if (!pathHints.Contains(common))
                {
                    pathHints.Add(common);
                }
            }
        }

        if (probe.DockerReady)
        {
            return new ProvisionStep
            {
                Id = "container-runtime",
                Title = "Container runtime",
                Kind = ProvisionStepKind.Ready,
                Current = $"docker at {probe.DockerPath ?? "docker"} (daemon reachable)",
                EnvironmentPaths = pathHints,
            };
        }

        var reason = probe.DockerPath is null
            ? "docker CLI not found"
            : "Docker CLI found but the daemon is not reachable (Docker Desktop / Colima is not running)";
        if (!ctx.IsMacOS)
        {
            return Manual("container-runtime", "Container runtime", reason, "Install Docker Engine / Docker Desktop (or Podman and set DOCKER=podman) and make sure 'docker info' succeeds.");
        }

        var dmgUrl = ProvisionCatalog.DockerDesktopDownload(ctx.Arch);
        if (probe.BrewPath is { Length: > 0 } brew)
        {
            var commands = new List<ProvisionPlanCommand>();
            var packages = new List<string>();
            if (probe.DockerPath is null)
            {
                packages.Add("docker");
            }

            if (probe.ColimaPath is null)
            {
                packages.Add("colima");
            }

            if (packages.Count > 0)
            {
                commands.Add(new ProvisionPlanCommand(brew, ["install", .. packages], TimeSpan.FromMinutes(20)));
            }

            // Fresh install: 4 CPU / 8 GiB so the Mono AOT/link container has headroom; existing
            // Colima profiles ignore or reject sizing flags, so plain "colima start" is used then.
            commands.Add(packages.Count > 0
                ? new ProvisionPlanCommand("colima", ["start", "--cpu", "4", "--memory", "8"], TimeSpan.FromMinutes(10))
                : new ProvisionPlanCommand("colima", ["start"], TimeSpan.FromMinutes(10)));
            return new ProvisionStep
            {
                Id = "container-runtime",
                Title = "Container runtime (Colima + Docker CLI)",
                Kind = ProvisionStepKind.RunCommands,
                MissingReason = reason,
                TargetDir = probe.BrewPath is { Length: > 0 } bp && Path.GetDirectoryName(bp) is { Length: > 0 } bd ? bd : null,
                StorageNote = "Homebrew packages (docker CLI, colima, lima) and the Colima VM disk in ~/.colima and ~/.lima; remove with 'brew uninstall colima docker' and 'colima delete'",
                EnvironmentPaths = pathHints,
                Commands = commands,
            };
        }

        var instructions = string.Join(
            '\n',
            [
                "Automatic setup needs Homebrew, which was not found on PATH, /opt/homebrew/bin/brew or /usr/local/bin/brew. Nothing was installed automatically.",
                $"Option A (no admin, recommended): install Homebrew: {ProvisionCatalog.HomebrewInstallCommand}",
                "  then run: brew install colima docker && colima start --cpu 4 --memory 8",
                $"Option B (Docker Desktop, GUI + admin): download {dmgUrl}",
                "  open the .dmg, drag Docker to Applications, start Docker Desktop and wait until it reports it is running.",
                "Afterwards re-run: stardewmapi-nx provision",
            ]);
        return new ProvisionStep
        {
            Id = "container-runtime",
            Title = "Container runtime (Docker)",
            Kind = ProvisionStepKind.Manual,
            MissingReason = reason,
            ManualInstructions = instructions,
            EnvironmentPaths = pathHints,
        };
    }

    private static ProvisionStep BuildToolchainImageStep(ProvisionProbe probe, ProvisionContext ctx)
    {
        const string Title = "Toolchain image";
        if (probe.ToolchainImagePresent)
        {
            return new ProvisionStep
            {
                Id = "toolchain-image",
                Title = Title,
                Kind = ProvisionStepKind.Ready,
                Current = $"{ToolchainImage} present",
            };
        }

        var root = ctx.RuntimeRoot;
        var script = string.IsNullOrWhiteSpace(root) ? null : Path.Combine(root, "scripts", "docker", "build_release_sdk_image.sh");
        if (!string.IsNullOrWhiteSpace(root) && script is not null && File.Exists(script))
        {
            return new ProvisionStep
            {
                Id = "toolchain-image",
                Title = Title,
                Kind = ProvisionStepKind.RunCommands,
                MissingReason = $"image {ToolchainImage} not found",
                TargetDir = root,
                StorageNote = "Docker image storage (docker image ls; with Colima the disk lives in ~/.colima); remove with 'docker image rm " + ToolchainImage + "'",
                Commands = [new ProvisionPlanCommand("bash", [script], TimeSpan.FromMinutes(60), root)],
                DependsOnContainerRuntime = true,
            };
        }

        return Manual(
            "toolchain-image",
            Title,
            $"image {ToolchainImage} not found and the runtime scripts are not available",
            $"Run from the release binary or a repository checkout, then build it: bash scripts/docker/build_release_sdk_image.sh (needs the container runtime first).");
    }

    private static ProvisionStep BuildRuntimeFilesStep(ProvisionContext ctx)
    {
        const string Title = "Runtime payload files";
        if (string.IsNullOrWhiteSpace(ctx.RuntimeRoot))
        {
            return Manual(
                "runtime-files",
                Title,
                "runtime root not found",
                $"Set {RepoLocator.RepoRootEnvironmentVariable}, run from the release binary, or run from inside the StardewMAPI-nx checkout.");
        }

        var missing = new List<string>();
        foreach (var (relativePath, isDirectory) in RequiredRuntimeFiles)
        {
            var fullPath = Path.Combine(ctx.RuntimeRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
            var present = isDirectory ? Directory.Exists(fullPath) : File.Exists(fullPath);
            if (!present)
            {
                missing.Add(relativePath);
            }
        }

        if (missing.Count == 0)
        {
            return new ProvisionStep
            {
                Id = "runtime-files",
                Title = Title,
                Kind = ProvisionStepKind.Ready,
                Current = $"{RequiredRuntimeFiles.Length}/{RequiredRuntimeFiles.Length} present in {ctx.RuntimeRoot}",
            };
        }

        return Manual(
            "runtime-files",
            Title,
            $"missing {missing.Count}/{RequiredRuntimeFiles.Length} under {ctx.RuntimeRoot}: {string.Join(", ", missing)}",
            "These files ship with the release binary's embedded runtime payload or come from a full repository checkout: rebuild/re-download the release binary, or restore the checkout (git submodule update --init --recursive; dotnet build StardewMAPI-nx.sln -c Release; native/monogame-compat/build.sh; place link inputs under <repo>/inputs).");
    }

    private static ProvisionStep Manual(string id, string title, string reason, string instructions) => new()
    {
        Id = id,
        Title = title,
        Kind = ProvisionStepKind.Manual,
        MissingReason = reason,
        ManualInstructions = instructions,
    };

    private static IReadOnlyList<KeyValuePair<string, string>> DotnetEnvironment() =>
    [
        new("STARDEWMAPI_NX_DOTNET", "{target}/dotnet"),
        new("DOTNET", "{target}/dotnet"),
        new("DOTNET_ROOT", "{target}"),
        new("DOTNET_CLI_TELEMETRY_OPTOUT", "1"),
        new("DOTNET_NOLOGO", "1"),
    ];

    private static IReadOnlyList<KeyValuePair<string, string>> PythonEnvironment() =>
    [
        new("STARDEWMAPI_NX_PYTHON", "{target}/bin/python3"),
    ];

    private static bool IsUnder(string path, string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return false;
        }

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var fullPath = Path.GetFullPath(path);
        var fullDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(fullDirectory, comparison);
    }
}

internal sealed record ProvisionStepResult(string Id, string Title, string Status, string Message);

internal sealed record ProvisionReport(IReadOnlyList<ProvisionStepResult> Steps, IReadOnlyList<string> LogLines)
{
    public bool Success => Steps.All(static step => step.Status is "present" or "provisioned" or "skipped");
}

internal interface IProvisionHost
{
    Task<ProvisionProbe> ProbeAsync(ProvisionContext ctx, CancellationToken ct);

    Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, string? workingDirectory, TimeSpan timeout, CancellationToken ct);

    Task DownloadAsync(string url, string destination, Action<string> progress, CancellationToken ct);

    Task ExtractArchiveAsync(string archivePath, string destinationDirectory, CancellationToken ct);
}

/// <summary>
/// Auto-provisions the missing host tools (portable .NET SDK, portable Python, container runtime
/// and toolchain image) into the portable per-user tools directory. Every missing item is logged
/// with what is missing, that it is configured automatically now, where it is stored and how to
/// remove it. Steps that need admin/GUI installs are logged with exact commands/URLs and skipped.
/// </summary>
internal static class ToolProvisioner
{
    public const string Tag = "[provision]";
    public const string SkipEnvironmentVariable = "STARDEWMAPI_NX_NO_PROVISION";
    public const string ForceEnvironmentVariable = "STARDEWMAPI_NX_PROVISION";

    /// <summary>
    /// Automatic provisioning runs before <c>doctor</c> and <c>build</c> only for release binaries
    /// with an embedded runtime payload (or when STARDEWMAPI_NX_PROVISION=1); help/version/dry-run
    /// and STARDEWMAPI_NX_NO_PROVISION=1 never trigger downloads. <c>provision</c> is always explicit.
    /// </summary>
    public static bool ShouldAutoProvision(string command, bool dryRun, System.Reflection.Assembly assembly, Func<string, string?>? getEnvironmentVariable = null)
    {
        if (command is not ("doctor" or "build") || dryRun)
        {
            return false;
        }

        var get = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        if (IsTrue(get(SkipEnvironmentVariable)))
        {
            return false;
        }

        return IsTrue(get(ForceEnvironmentVariable)) || ReleasePayloadBootstrap.HasEmbeddedPayload(assembly);
    }

    public static ProvisionContext CreateCurrentContext(string? runtimeRoot) => new()
    {
        IsMacOS = OperatingSystem.IsMacOS(),
        IsWindows = OperatingSystem.IsWindows(),
        Arch = ProvisionPaths.CurrentArch(),
        Paths = ProvisionPaths.ResolveCurrent(),
        RuntimeRoot = runtimeRoot,
        HomeDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
    };

    public static async Task<ProvisionReport> RunAsync(ProvisionContext ctx, IProvisionHost host, Action<string>? log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(host);
        var lines = new List<string>();
        var results = new List<ProvisionStepResult>();
        void Log(string message)
        {
            var line = $"{Tag} {message}";
            lines.Add(line);
            log?.Invoke(line);
        }

        var probe = await host.ProbeAsync(ctx, ct).ConfigureAwait(false);
        var plan = ProvisionPlanner.BuildPlan(probe, ctx);
        var containerUsable = false;

        foreach (var step in plan)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (step.DependsOnContainerRuntime && !containerUsable)
                {
                    Log($"{step.Title}: skipped - the container runtime is not available, so the toolchain image was not built.");
                    results.Add(new ProvisionStepResult(step.Id, step.Title, "skipped", "container runtime unavailable"));
                    continue;
                }

                switch (step.Kind)
                {
                    case ProvisionStepKind.Ready:
                        ApplyEnvironment(step, ctx);
                        Log($"{step.Title}: present ({step.Current})");
                        results.Add(new ProvisionStepResult(step.Id, step.Title, "present", step.Current ?? string.Empty));
                        if (step.Id == "container-runtime")
                        {
                            containerUsable = true;
                        }

                        break;

                    case ProvisionStepKind.PortableArchive:
                        var provisioned = await InstallPortableArchiveAsync(step, ctx, host, Log, ct).ConfigureAwait(false);
                        results.Add(provisioned);
                        break;

                    case ProvisionStepKind.RunCommands:
                        LogMissingCommands(step, Log);
                        ApplyEnvironment(step, ctx);
                        var (ok, message) = await RunCommandsAsync(step, ctx, host, Log, ct).ConfigureAwait(false);
                        if (ok)
                        {
                            Log($"{step.Title}: installed and configured ({step.TargetDir ?? "done"})");
                            results.Add(new ProvisionStepResult(step.Id, step.Title, "provisioned", message));
                            if (step.Id == "container-runtime")
                            {
                                containerUsable = true;
                            }
                        }
                        else
                        {
                            Log($"{step.Title}: automatic installation FAILED - {message}");
                            Log("  The remaining checks continue; fix the error above and re-run 'stardewmapi-nx provision'.");
                            results.Add(new ProvisionStepResult(step.Id, step.Title, "failed", message));
                        }

                        break;

                    case ProvisionStepKind.Manual:
                        LogMissingManual(step, Log);
                        results.Add(new ProvisionStepResult(step.Id, step.Title, "manual", step.MissingReason ?? string.Empty));
                        break;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException or OperationCanceledException or NotSupportedException or ArgumentException)
            {
                Log($"{step.Title}: automatic provisioning FAILED - {ex.Message}");
                results.Add(new ProvisionStepResult(step.Id, step.Title, "failed", ex.Message));
            }
        }

        var successCount = results.Count(static result => result.Status is "present" or "provisioned");
        Log(results.All(static result => result.Status is "present" or "provisioned")
            ? $"all {results.Count} items ready"
            : $"{successCount}/{results.Count} items ready; see the manual steps above");
        return new ProvisionReport(results, lines);
    }

    private static void LogMissingCommands(ProvisionStep step, Action<string> log)
    {
        log($"{step.Title}: MISSING - {step.MissingReason}");
        log("  It will be installed and configured automatically now (on doctor/build/provision).");
        if (!string.IsNullOrWhiteSpace(step.StorageNote))
        {
            log($"  Stored in: {step.StorageNote}");
        }

        foreach (var command in step.Commands)
        {
            log($"  Plan: {FormatCommand(command)}");
        }
    }

    private static void LogMissingManual(ProvisionStep step, Action<string> log)
    {
        log($"{step.Title}: MISSING - {step.MissingReason}");
        if (string.IsNullOrWhiteSpace(step.ManualInstructions))
        {
            return;
        }

        log("  This needs a manual/admin install; it will NOT be downloaded automatically. Continuing with the remaining checks.");
        foreach (var line in step.ManualInstructions.Split('\n'))
        {
            log($"  {line.TrimEnd('\r')}");
        }
    }

    internal static async Task<ProvisionStepResult> InstallPortableArchiveAsync(ProvisionStep step, ProvisionContext ctx, IProvisionHost host, Action<string> log, CancellationToken ct)
    {
        var url = step.DownloadUrl ?? throw new InvalidDataException($"Step '{step.Id}' has no download URL.");
        var expected = step.ExpectedHash ?? throw new InvalidDataException($"Step '{step.Id}' has no expected hash.");
        var algorithm = step.HashAlgorithm ?? throw new InvalidDataException($"Step '{step.Id}' has no hash algorithm.");
        var target = step.TargetDir ?? throw new InvalidDataException($"Step '{step.Id}' has no target directory.");
        var sizeText = step.DownloadSizeBytes is { } bytes ? $"{bytes / (1024.0 * 1024.0):0.#} MB, " : string.Empty;

        log($"{step.Title}: MISSING - {step.MissingReason}");
        log("  It will be downloaded and configured automatically now (on doctor/build/provision).");
        log($"  Stored in: {(string.IsNullOrWhiteSpace(step.StorageNote) ? $"{target} (delete this directory to undo)" : step.StorageNote)}");
        log($"  Download: {url} ({sizeText}{algorithm} verified)");

        Directory.CreateDirectory(ctx.Paths.DownloadsRoot);
        var archive = Path.Combine(ctx.Paths.DownloadsRoot, ArchiveFileName(url, step.Id));
        if (File.Exists(archive) && !HashMatches(archive, expected, algorithm))
        {
            log("  Cached archive failed verification; downloading it again.");
            File.Delete(archive);
        }

        if (!File.Exists(archive))
        {
            log($"  Downloading {step.Title} ...");
            await host.DownloadAsync(url, archive, progress => log($"  {progress}"), ct).ConfigureAwait(false);
        }
        else
        {
            log($"  Using cached archive {archive}");
        }

        log($"  Verifying {algorithm} ...");
        var actual = ComputeHash(archive, algorithm);
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(archive);
            throw new InvalidDataException($"{algorithm} mismatch for {archive}: got {actual}, expected {expected}; the download was removed.");
        }

        log($"  Verified {algorithm} {actual[..16]}...");
        Directory.CreateDirectory(ctx.Paths.ToolsRoot);
        var temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(temp);
        try
        {
            log($"  Extracting to {target} ...");
            await host.ExtractArchiveAsync(archive, temp, ct).ConfigureAwait(false);
            var executableRelative = (step.ExecutableRelativePath ?? string.Empty).Replace('/', Path.DirectorySeparatorChar);
            var executable = Path.Combine(temp, executableRelative);
            if (executableRelative.Length > 0 && !File.Exists(executable))
            {
                throw new InvalidDataException($"archive did not contain the expected executable '{step.ExecutableRelativePath}'.");
            }

            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }

            Directory.Move(temp, target);
            File.WriteAllText(Path.Combine(target, ".provisioned"), $"{step.Id}\n{url}\n{expected}\n");
        }
        catch
        {
            TryDeleteDirectory(temp);
            throw;
        }

        ApplyEnvironment(step, ctx);
        log($"  Installed {step.Title} at {target}");
        return new ProvisionStepResult(step.Id, step.Title, "provisioned", target);
    }

    private static async Task<(bool Ok, string Message)> RunCommandsAsync(ProvisionStep step, ProvisionContext ctx, IProvisionHost host, Action<string> log, CancellationToken ct)
    {
        foreach (var command in step.Commands)
        {
            log($"  > {FormatCommand(command)}");
            var result = await host.RunAsync(command.FileName, command.Arguments, command.WorkingDirectory ?? step.TargetDir, command.Timeout, ct).ConfigureAwait(false);
            if (result.Success)
            {
                continue;
            }

            if (result.TimedOut)
            {
                return (false, $"'{FormatCommand(command)}' timed out after {command.Timeout.TotalMinutes:0} min.");
            }

            if (!result.Started)
            {
                return (false, $"'{command.FileName}' could not be started: {result.Error ?? "not found"}");
            }

            var detail = ProcessRunner.FirstMeaningfulLine(result.StandardError, 200);
            if (detail.Length == 0)
            {
                detail = ProcessRunner.FirstMeaningfulLine(result.StandardOutput, 200);
            }

            return (false, $"'{FormatCommand(command)}' exited with code {result.ExitCode}{(detail.Length > 0 ? $": {detail}" : ".")}");
        }

        return (true, string.Join("; ", step.Commands.Select(FormatCommand)));
    }

    /// <summary>Applies the step's environment variables and PATH entries so child processes find the tool.</summary>
    internal static void ApplyEnvironment(ProvisionStep step, ProvisionContext ctx)
    {
        foreach (var pair in step.EnvironmentVariables)
        {
            ctx.SetEnvironmentVariable(pair.Key, Expand(pair.Value, step.TargetDir));
        }

        var directories = new List<string>();
        foreach (var raw in step.EnvironmentPaths)
        {
            var directory = Expand(raw, step.TargetDir);
            if (directory.Length > 0 && Directory.Exists(directory) && !directories.Contains(directory, PathComparer))
            {
                directories.Add(directory);
            }
        }

        if (directories.Count == 0)
        {
            return;
        }

        var current = ctx.GetEnvironmentVariable("PATH") ?? string.Empty;
        var parts = current.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var changed = false;
        for (var index = directories.Count - 1; index >= 0; index--)
        {
            if (!parts.Contains(directories[index], PathComparer))
            {
                parts.Insert(0, directories[index]);
                changed = true;
            }
        }

        if (changed)
        {
            ctx.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator, parts));
        }
    }

    internal static string Expand(string value, string? targetDir)
    {
        if (string.IsNullOrEmpty(value) || !value.Contains("{target}", StringComparison.Ordinal))
        {
            return value;
        }

        var target = targetDir ?? string.Empty;
        var template = value.Replace("{target}/", "{target}" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            .Replace('/', Path.DirectorySeparatorChar);
        return template.Replace("{target}", target, StringComparison.Ordinal);
    }

    internal static string FormatCommand(ProvisionPlanCommand command)
    {
        var parts = new List<string> { QuoteIfNeeded(command.FileName) };
        parts.AddRange(command.Arguments.Select(QuoteIfNeeded));
        return string.Join(' ', parts);
    }

    private static string QuoteIfNeeded(string value) =>
        value.Length == 0 || value.Any(static character => char.IsWhiteSpace(character) || character == '"')
            ? "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : value;

    internal static string ArchiveFileName(string url, string fallbackId)
    {
        var name = string.Empty;
        try
        {
            var path = new Uri(url, UriKind.Absolute).AbsolutePath;
            name = Uri.UnescapeDataString(Path.GetFileName(path));
        }
        catch (UriFormatException)
        {
        }

        if (name.Length == 0)
        {
            name = fallbackId + ".archive";
        }

        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        return name;
    }

    internal static string ComputeHash(string path, string algorithm)
    {
        using var stream = File.OpenRead(path);
        return algorithm.ToUpperInvariant() switch
        {
            "SHA-512" => Convert.ToHexStringLower(SHA512.HashData(stream)),
            "SHA-256" => Convert.ToHexStringLower(SHA256.HashData(stream)),
            _ => throw new InvalidDataException($"Unsupported hash algorithm '{algorithm}'."),
        };
    }

    private static bool HashMatches(string path, string expected, string algorithm)
    {
        try
        {
            return string.Equals(ComputeHash(path, algorithm), expected, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    private static bool IsTrue(string? value) => string.Equals(value, "1", StringComparison.Ordinal) || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Real probe/download/process implementation used outside tests.</summary>
internal sealed class SystemProvisionHost : IProvisionHost
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<ProvisionProbe> ProbeAsync(ProvisionContext ctx, CancellationToken ct)
    {
        var paths = ctx.Paths;
        string? dotnetPath = null;
        string? dotnetVersion = null;
        var portableDotnet = Path.Combine(paths.DotnetRoot, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        if (File.Exists(portableDotnet))
        {
            var probe = await TryVersionAsync(portableDotnet, ct).ConfigureAwait(false);
            if (probe is not null)
            {
                dotnetPath = portableDotnet;
                dotnetVersion = probe;
            }
        }

        if (dotnetVersion is null)
        {
            var version = await TryVersionAsync("dotnet", ct).ConfigureAwait(false);
            if (version is not null)
            {
                dotnetPath = FindExecutable("dotnet", ctx) ?? "dotnet";
                dotnetVersion = version;
            }
        }

        string? pythonPath = null;
        string? pythonVersion = null;
        var portablePython = Path.Combine(paths.PythonRoot, "bin", "python3");
        if (File.Exists(portablePython))
        {
            var version = await TryVersionAsync(portablePython, ct).ConfigureAwait(false);
            if (version is not null)
            {
                pythonPath = portablePython;
                pythonVersion = version;
            }
        }

        if (pythonPath is null)
        {
            var systemPython = FindExecutable("python3", ctx);
            if (systemPython is not null)
            {
                var version = await TryVersionAsync(systemPython, ct).ConfigureAwait(false);
                if (version is not null)
                {
                    pythonPath = systemPython;
                    pythonVersion = version;
                }
            }
        }

        var brewPath = FindExecutable("brew", ctx);
        var colimaPath = FindExecutable("colima", ctx);
        var dockerPath = FindExecutable("docker", ctx);
        var dockerReady = false;
        var imagePresent = false;
        if (dockerPath is not null)
        {
            var info = await RunAsync(dockerPath, ["info", "--format", "{{.ServerVersion}}"], null, TimeSpan.FromSeconds(12), ct).ConfigureAwait(false);
            dockerReady = info.Success;
            if (dockerReady)
            {
                var inspect = await RunAsync(dockerPath, ["image", "inspect", "--format", "{{.Id}}", ProvisionPlanner.ToolchainImage], null, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
                imagePresent = inspect.Success;
            }
        }

        return new ProvisionProbe
        {
            DotnetPath = dotnetPath,
            DotnetVersion = dotnetVersion,
            PythonPath = pythonPath,
            PythonVersion = pythonVersion,
            DockerPath = dockerPath,
            DockerReady = dockerReady,
            ColimaPath = colimaPath,
            BrewPath = brewPath,
            ToolchainImagePresent = imagePresent,
        };
    }

    public async Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, string? workingDirectory, TimeSpan timeout, CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // Non-interactive defaults for Homebrew and the toolchain helpers.
        startInfo.Environment["NONINTERACTIVE"] = "1";
        startInfo.Environment["HOMEBREW_NO_AUTO_UPDATE"] = "1";
        startInfo.Environment["HOMEBREW_NO_INSTALL_CLEANUP"] = "1";
        startInfo.Environment["HOMEBREW_NO_ENV_HINTS"] = "1";
        startInfo.Environment["HOMEBREW_NO_ANALYTICS"] = "1";
        startInfo.Environment["CI"] = "1";

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new ProcessResult { Started = false, Error = $"Failed to start '{fileName}'." };
            }
        }
        catch (Win32Exception ex)
        {
            return new ProcessResult { Started = false, Error = ex.Message };
        }

        try
        {
            // Close stdin immediately so nothing can block on an interactive prompt.
            process.StandardInput.Close();
        }
        catch (IOException)
        {
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            timedOut = true;
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
            catch (Win32Exception)
            {
            }
        }

        if (ct.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
        }

        return new ProcessResult
        {
            Started = true,
            TimedOut = timedOut,
            ExitCode = timedOut ? -1 : process.ExitCode,
            StandardOutput = await ReadSafelyAsync(stdoutTask).ConfigureAwait(false),
            StandardError = await ReadSafelyAsync(stderrTask).ConfigureAwait(false),
        };
    }

    public async Task DownloadAsync(string url, string destination, Action<string> progress, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(30));
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        var part = destination + ".part";
        try
        {
            await using (var input = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false))
            await using (var output = File.Create(part))
            {
                var buffer = new byte[81920];
                long read = 0;
                var lastPercent = -10;
                int count;
                while ((count = await input.ReadAsync(buffer, timeoutCts.Token).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, count), timeoutCts.Token).ConfigureAwait(false);
                    read += count;
                    if (total is > 0)
                    {
                        var percent = (int)(read * 100 / total.Value);
                        if (percent >= lastPercent + 10)
                        {
                            lastPercent = percent;
                            progress($"downloaded {percent}% ({read / (1024 * 1024)}/{total.Value / (1024 * 1024)} MB)");
                        }
                    }
                }
            }

            File.Move(part, destination, overwrite: true);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryDeleteFile(part);
            throw new TimeoutException($"download timed out after 30 minutes: {url}");
        }
        catch
        {
            TryDeleteFile(part);
            throw;
        }
    }

    public async Task ExtractArchiveAsync(string archivePath, string destinationDirectory, CancellationToken ct)
    {
        var result = await RunAsync("tar", ["-xzf", archivePath, "-C", destinationDirectory], null, TimeSpan.FromMinutes(10), ct).ConfigureAwait(false);
        if (result.Success)
        {
            return;
        }

        if (!result.Started)
        {
            throw new InvalidOperationException($"tar could not be started: {result.Error ?? "not found"}");
        }

        if (result.TimedOut)
        {
            throw new TimeoutException($"tar timed out extracting {archivePath}.");
        }

        var detail = ProcessRunner.FirstMeaningfulLine(result.StandardError, 200);
        throw new InvalidDataException($"tar exited with code {result.ExitCode}{(detail.Length > 0 ? $": {detail}" : ".")}");
    }

    private async Task<string?> TryVersionAsync(string fileName, CancellationToken ct)
    {
        var result = await RunAsync(fileName, ["--version"], null, TimeSpan.FromSeconds(12), ct).ConfigureAwait(false);
        if (!result.Success)
        {
            return null;
        }

        var line = ProcessRunner.FirstMeaningfulLine(result.StandardOutput, 80);
        return line.Length == 0 ? null : line;
    }

    private static string? FindExecutable(string name, ProvisionContext ctx)
    {
        var directories = new List<string>();
        var path = ctx.GetEnvironmentVariable("PATH") ?? string.Empty;
        directories.AddRange(path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (ctx.IsMacOS)
        {
            directories.Add("/opt/homebrew/bin");
            directories.Add("/usr/local/bin");
            directories.Add("/Applications/Docker.app/Contents/Resources/bin");
        }

        foreach (var rawDirectory in directories)
        {
            var directory = rawDirectory.Trim('"');
            if (directory.Length == 0)
            {
                continue;
            }

            try
            {
                var candidate = Path.Combine(directory, name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
            }
        }

        return null;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static async Task<string> ReadSafelyAsync(Task<string> readTask)
    {
        try
        {
            return await readTask.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            return string.Empty;
        }
    }
}
