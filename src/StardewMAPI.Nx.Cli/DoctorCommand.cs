using System.Runtime.InteropServices;
using System.Text;
using StardewMAPI.Nx.Plugins.Abstractions;
using StardewMAPI.Nx.Plugins.SwitchSmapi;

namespace StardewMAPI.Nx.Cli;

internal sealed record DoctorCheck
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public required string Status { get; init; }

    public required string Details { get; init; }

    public string? Hint { get; init; }
}

internal static class DoctorCommand
{
    public const string EmulatorEnvironmentVariable = "NEXIUM_PATH";

    public const string DefaultEmulatorPath = @"C:\Users\DreadLord\Downloads\nexium-windows-x86_64\nexium.exe";

    private static readonly string[] CanonicalStageScripts =
    [
        "stage_prepare.sh",
        "stage_patch.sh",
        "stage_aot.sh",
        "stage_link.sh",
        "stage_package.sh",
    ];

    private static readonly (string RelativePath, string Label)[] NativeTestNros =
    [
        ("native/hello/out/hello.nro", "hello.nro"),
        ("native/vk-smoke/out/vk-smoke.nro", "vk-smoke.nro"),
    ];

    private static readonly string[] ToolchainImages =
    [
        "stardewmapi-nx-toolchain:20260219-rel3",
        "devkitpro/devkita64:latest",
    ];

    private static readonly string[] SourceFiles =
    [
        "README.md",
        "BUILDING.md",
        "src/managed/SwitchSMAPI.sln",
        "src/managed/SwitchSMAPI/SwitchSMAPI.csproj",
        "src/compat/StardewModdingAPI/StardewModdingAPI.csproj",
        "src/compat/SMAPI.Toolkit.CoreInterfaces/SMAPI.Toolkit.CoreInterfaces.csproj",
        "upstream/README.md",
        "upstream/SMAPI/LICENSE.txt",
        "upstream/SMAPI/src/SMAPI/Mod.cs",
        "upstream/SMAPI/build/0Harmony.dll",
    ];

    public static async Task<int> ExecuteAsync(CommandOptions options, ConsoleUi ui, CancellationToken ct)
    {
        var repositoryRoot = RepoLocator.FindRepositoryRoot();
        var paths = CommandSupport.ResolvePaths(options, inspectGame: false);
        var manager = BuiltInPlugins.CreateManager();
        var logs = new LogCollector();
        var switchRoot = SwitchSmapiPaths.ResolveRoot(options.SwitchSmapiRoot, repositoryRoot, Environment.CurrentDirectory);
        var probeContext = CommandSupport.CreateProbeContext(options, paths, paths.OutputDir, logs);

        var dotnetTask = CheckDotNetSdkAsync(ct);
        var dockerVersionTask = ProcessRunner.RunAsync("docker", ["--version"], TimeSpan.FromSeconds(4), ct);
        var dockerTask = CheckDockerAsync(dockerVersionTask);
        var dockerImagesTask = CheckDockerImagesAsync(dockerVersionTask, ct);
        var wslTask = CheckWslAsync(ct);
        var submoduleTask = CheckSubmoduleAsync(repositoryRoot, switchRoot, ct);
        var sourceFilesTask = Task.FromResult(CheckSourceFiles(switchRoot));
        var probeTask = manager.ProbeAllAsync(probeContext, ct);

        await Task.WhenAll(dotnetTask, dockerTask, dockerImagesTask, wslTask, submoduleTask, sourceFilesTask, probeTask).ConfigureAwait(false);

        var checks = new List<DoctorCheck>
        {
            CheckRepositoryRoot(repositoryRoot),
            CheckDotNetRuntime(),
            await dotnetTask.ConfigureAwait(false),
            await dockerTask.ConfigureAwait(false),
            await dockerImagesTask.ConfigureAwait(false),
            await wslTask.ConfigureAwait(false),
            await submoduleTask.ConfigureAwait(false),
            await sourceFilesTask.ConfigureAwait(false),
            CheckNexiumEmulator(options),
            CheckStageScripts(repositoryRoot),
            CheckNativeTestNros(repositoryRoot),
            CheckMtpTool(repositoryRoot),
        };

        var probes = await probeTask.ConfigureAwait(false);
        var probe = probes.Count > 0 ? probes[0] : null;
        checks.Add(CheckSwitchSmapiVersions(probe));
        checks.Add(CheckManagedAssemblies(probe));
        checks.Add(CheckEmbeddedPluginMode(manager));
        checks.Add(CheckGamePath(options, paths.Game));
        checks.Add(CheckModsRoots(paths.ModsRoots, ct));

        var okCount = checks.Count(static check => check.Status == "ok");
        var warnCount = checks.Count(static check => check.Status == "warn");
        var failCount = checks.Count(static check => check.Status == "fail");
        var skippedCount = checks.Count(static check => check.Status == "skipped");
        var success = failCount == 0;

        if (options.Json)
        {
            var document = new DoctorDocument
            {
                Runtime = RuntimeInformation.FrameworkDescription,
                OS = RuntimeInformation.OSDescription,
                Checks = [.. checks.Select(static check => new DoctorCheckDto
                {
                    Id = check.Id,
                    Title = check.Title,
                    Status = check.Status,
                    Details = check.Details,
                    Hint = check.Hint,
                })],
                Summary = new DoctorSummaryDto
                {
                    Ok = okCount,
                    Warn = warnCount,
                    Fail = failCount,
                    Skipped = skippedCount,
                    Success = success,
                },
            };
            ui.WriteJson(CliJson.Serialize(document));
            return success ? 0 : 1;
        }

        ui.Title($"{CliInfo.Name} doctor", $"{CliInfo.Description} (v{CliInfo.Version})");
        ui.Section("System checks");
        var rows = checks
            .Select(static check => new[]
            {
                check.Title,
                check.Status.ToUpperInvariant(),
                check.Hint is null ? check.Details : $"{check.Details}\nhint: {check.Hint}",
            })
            .ToList();
        ui.Table(
            ["CHECK", "STATUS", "DETAILS"],
            rows,
            [36, 7, 88],
            (rowIndex, columnIndex) =>
            {
                if (columnIndex != 1)
                {
                    return null;
                }

                return rows[rowIndex][1] switch
                {
                    "OK" => "32",
                    "WARN" => "33",
                    "FAIL" => "31",
                    "SKIP" => "90",
                    _ => null,
                };
            });

        ui.Section("Summary");
        var summaryLine = $"ok {okCount} | warn {warnCount} | fail {failCount} | skipped {skippedCount}";
        ui.Line(success ? ui.Green(summaryLine) : ui.Red(summaryLine));
        if (!success)
        {
            ui.Warning("One or more required checks failed. Fix the FAIL rows before building.");
        }

        if (options.Verbose)
        {
            WriteLogs(ui, logs);
        }

        return success ? 0 : 1;
    }

    private static DoctorCheck CheckRepositoryRoot(string? repositoryRoot) =>
        repositoryRoot is not null
            ? Make("repo-root", "Repository root", "ok", repositoryRoot)
            : Make(
                "repo-root",
                "Repository root",
                "warn",
                "Not found by walking up from the working directory.",
                $"Set {RepoLocator.RepoRootEnvironmentVariable} or run from inside the StardewMAPI-nx checkout.");

    private static DoctorCheck CheckDotNetRuntime()
    {
        var runtime = Environment.Version;
        var details = $"{RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})";
        return runtime.Major >= 11
            ? Make("dotnet-runtime", ".NET runtime", "ok", details)
            : Make("dotnet-runtime", ".NET runtime", "fail", details, "StardewMAPI-nx targets net11.0; install the .NET 11 runtime.");
    }

    private static async Task<DoctorCheck> CheckDotNetSdkAsync(CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync("dotnet", ["--version"], TimeSpan.FromSeconds(6), ct).ConfigureAwait(false);
        if (!result.Started)
        {
            return Make("dotnet-sdk", ".NET SDK", "fail", result.Error ?? "dotnet CLI not found.", "Install the .NET 11 SDK (global.json pins 11.0.101).");
        }

        if (result.TimedOut)
        {
            return Make("dotnet-sdk", ".NET SDK", "warn", "dotnet --version timed out.");
        }

        if (result.ExitCode != 0)
        {
            return Make(
                "dotnet-sdk",
                ".NET SDK",
                "fail",
                ProcessRunner.FirstMeaningfulLine(result.StandardError) is { Length: > 0 } line ? line : $"dotnet --version exited with code {result.ExitCode}.");
        }

        var version = ProcessRunner.FirstMeaningfulLine(result.StandardOutput);
        return version.StartsWith("11.", StringComparison.Ordinal)
            ? Make("dotnet-sdk", ".NET SDK", "ok", $"SDK {version}")
            : Make("dotnet-sdk", ".NET SDK", "warn", $"SDK {version} found", "global.json pins .NET SDK 11.0.101.");
    }

    private static async Task<DoctorCheck> CheckDockerAsync(Task<ProcessResult> dockerVersionTask)
    {
        var result = await dockerVersionTask.ConfigureAwait(false);
        if (!result.Started)
        {
            return Make(
                "docker",
                "Docker",
                "warn",
                "Docker CLI not found (optional for devkitPro container builds).",
                "Install Docker Desktop or use a native devkitPro toolchain.");
        }

        if (result.TimedOut)
        {
            return Make("docker", "Docker", "warn", "docker --version timed out.");
        }

        if (result.ExitCode != 0)
        {
            var error = ProcessRunner.FirstMeaningfulLine(result.StandardError);
            return Make("docker", "Docker", "warn", error.Length > 0 ? error : $"docker --version exited with code {result.ExitCode}.");
        }

        return Make("docker", "Docker", "ok", ProcessRunner.FirstMeaningfulLine(result.StandardOutput));
    }

    private static async Task<DoctorCheck> CheckDockerImagesAsync(Task<ProcessResult> dockerVersionTask, CancellationToken ct)
    {
        const string Title = "Docker toolchain images";
        var docker = await dockerVersionTask.ConfigureAwait(false);
        if (!docker.Started)
        {
            return Make("docker-images", Title, "skipped", "Docker CLI not found; image presence was not checked.");
        }

        if (docker.TimedOut || docker.ExitCode != 0)
        {
            return Make("docker-images", Title, "skipped", "Docker is not ready; image presence was not checked.");
        }

        var inspectTasks = ToolchainImages
            .Select(image => ProcessRunner.RunAsync(
                "docker",
                ["image", "inspect", "--format", "{{.Id}}", image],
                TimeSpan.FromSeconds(5),
                ct))
            .ToArray();
        var results = await Task.WhenAll(inspectTasks).ConfigureAwait(false);

        var details = new List<string>(ToolchainImages.Length);
        var present = 0;
        var unavailable = 0;
        for (var index = 0; index < ToolchainImages.Length; index++)
        {
            var image = ToolchainImages[index];
            var result = results[index];
            if (result.Success)
            {
                present++;
                var id = ProcessRunner.FirstMeaningfulLine(result.StandardOutput, 80);
                details.Add($"{image} present ({(id.Length == 0 ? "?" : Shorten(id, 24))})");
                continue;
            }

            if (result.TimedOut || !result.Started || !IsImageMissing(result))
            {
                unavailable++;
                details.Add($"{image} inspect unavailable");
                continue;
            }

            details.Add($"{image} not found");
        }

        var summary = string.Join("; ", details);
        if (present == ToolchainImages.Length)
        {
            return Make("docker-images", Title, "ok", summary);
        }

        if (present == 0 && unavailable == ToolchainImages.Length)
        {
            return Make("docker-images", Title, "skipped", summary, "Docker daemon is not reachable; image presence was not checked.");
        }

        return Make(
            "docker-images",
            Title,
            "warn",
            summary,
            "docker build --platform linux/amd64 -f scripts/docker/Containerfile.toolchain -t stardewmapi-nx-toolchain:20260219-rel3 scripts/docker");
    }

    private static bool IsImageMissing(ProcessResult result)
    {
        if (result.ExitCode != 0)
        {
            var error = result.StandardError ?? string.Empty;
            if (error.Contains("No such image", StringComparison.OrdinalIgnoreCase) ||
                error.Contains("not found", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Checks the configured NeXium emulator path (read-only; missing is a warning).</summary>
    internal static DoctorCheck CheckNexiumEmulator(CommandOptions options)
    {
        var configured = !string.IsNullOrWhiteSpace(options.EmulatorPath);
        var environmentValue = Environment.GetEnvironmentVariable(EmulatorEnvironmentVariable);
        var hasEnvironment = !string.IsNullOrWhiteSpace(environmentValue);
        var rawPath = configured
            ? options.EmulatorPath!.Trim()
            : hasEnvironment ? environmentValue!.Trim() : DefaultEmulatorPath;
        var source = configured ? "--emulator" : hasEnvironment ? EmulatorEnvironmentVariable : "default path";
        var resolved = RepoLocator.TryGetFullPath(rawPath);
        if (resolved is not null && File.Exists(resolved))
        {
            long? size = null;
            try
            {
                size = new FileInfo(resolved).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Size is informational only.
            }

            var sizeText = size is null ? string.Empty : $" ({ConsoleUi.FormatBytes(size)})";
            return Make("nexium", "NeXium emulator", "ok", $"{resolved}{sizeText} [{source}]");
        }

        return Make(
            "nexium",
            "NeXium emulator",
            "warn",
            $"{rawPath} not found [{source}].",
            "Pass --emulator <path> or set NEXIUM_PATH to the NeXium executable (optional; used for runtime smoke tests).");
    }

    /// <summary>Reports whether the canonical <c>scripts/stage_*.sh</c> pipeline scripts exist in the repository.</summary>
    internal static DoctorCheck CheckStageScripts(string? repositoryRoot)
    {
        const string Title = "Canonical stage scripts";
        if (repositoryRoot is null)
        {
            return Make(
                "stage-scripts",
                Title,
                "warn",
                "Repository root not found; cannot locate scripts/stage_*.sh.",
                $"Set {RepoLocator.RepoRootEnvironmentVariable} or run from inside the StardewMAPI-nx checkout.");
        }

        var scriptsDir = Path.Combine(repositoryRoot, "scripts");
        var missing = CanonicalStageScripts.Where(name => !File.Exists(Path.Combine(scriptsDir, name))).ToArray();
        if (missing.Length == 0)
        {
            return Make("stage-scripts", Title, "ok", $"{CanonicalStageScripts.Length}/{CanonicalStageScripts.Length} present in {scriptsDir}");
        }

        return Make(
            "stage-scripts",
            Title,
            "warn",
            $"{CanonicalStageScripts.Length - missing.Length}/{CanonicalStageScripts.Length} present in {scriptsDir}; missing: {string.Join(", ", missing)}",
            "Generated stage wrappers invoke scripts/stage_*.sh; restore the canonical scripts before running the build stages.");
    }

    /// <summary>Informational check for the native test NROs; skipped when absent.</summary>
    internal static DoctorCheck CheckNativeTestNros(string? repositoryRoot)
    {
        const string Title = "Native test NROs";
        if (repositoryRoot is null)
        {
            return Make("native-test-nros", Title, "skipped", "Repository root not found; native test NROs were not checked.");
        }

        var present = new List<string>();
        var missing = new List<string>();
        foreach (var (relativePath, label) in NativeTestNros)
        {
            var fullPath = Path.Combine(repositoryRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(fullPath))
            {
                present.Add(label);
            }
            else
            {
                missing.Add(label);
            }
        }

        if (present.Count == 0)
        {
            return Make("native-test-nros", Title, "skipped", $"Not built: {string.Join(", ", missing)} (informational).");
        }

        var suffix = missing.Count == 0 ? string.Empty : $"; missing: {string.Join(", ", missing)} (informational)";
        return Make("native-test-nros", Title, "ok", $"{present.Count}/{NativeTestNros.Length} present: {string.Join(", ", present)}{suffix}");
    }

    /// <summary>Informational check for the built prompt-free MTP transfer tool.</summary>
    internal static DoctorCheck CheckMtpTool(string? repositoryRoot)
    {
        const string Title = "mtp-tool";
        if (repositoryRoot is null)
        {
            return Make("mtp-tool", Title, "skipped", "Repository root not found; tools/mtp-tool was not checked.");
        }

        string[] candidates =
        [
            Path.Combine(repositoryRoot, "tools", "mtp-tool", "bin", "Release", "net11.0", "mtp-tool.exe"),
            Path.Combine(repositoryRoot, "tools", "mtp-tool", "bin", "Debug", "net11.0", "mtp-tool.exe"),
        ];
        var found = candidates.FirstOrDefault(File.Exists);
        if (found is not null)
        {
            return Make("mtp-tool", Title, "ok", found);
        }

        return Make(
            "mtp-tool",
            Title,
            "skipped",
            "Built mtp-tool.exe not found (informational).",
            "dotnet build tools/mtp-tool/mtp-tool.csproj -c Release");
    }

    private static async Task<DoctorCheck> CheckWslAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Make("wsl", "WSL", "skipped", "Not applicable on non-Windows hosts.");
        }

        var result = await ProcessRunner.RunAsync("wsl", ["--version"], TimeSpan.FromSeconds(5), ct, outputEncoding: Encoding.Unicode).ConfigureAwait(false);
        if (!result.Started)
        {
            return Make("wsl", "WSL", "warn", "wsl.exe not found (optional; Docker or native devkitPro can be used instead).", "Install WSL with: wsl --install");
        }

        if (result.TimedOut)
        {
            return Make("wsl", "WSL", "warn", "wsl --version timed out.");
        }

        var line = ProcessRunner.FirstMeaningfulLine(result.StandardOutput);
        if (result.ExitCode == 0 && line.Length > 0)
        {
            return Make("wsl", "WSL", "ok", line);
        }

        var statusResult = await ProcessRunner.RunAsync("wsl", ["--status"], TimeSpan.FromSeconds(5), ct, outputEncoding: Encoding.Unicode).ConfigureAwait(false);
        var statusLine = ProcessRunner.FirstMeaningfulLine(statusResult.StandardOutput);
        if (statusResult.Success && statusLine.Length > 0)
        {
            return Make("wsl", "WSL", "ok", statusLine);
        }

        return Make(
            "wsl",
            "WSL",
            "warn",
            $"WSL is installed but not ready (wsl --version exited with code {result.ExitCode}).",
            "Run 'wsl --install' or 'wsl --update' if WSL-based builds are needed.");
    }

    private static async Task<DoctorCheck> CheckSubmoduleAsync(string? repositoryRoot, string? switchRoot, CancellationToken ct)
    {
        if (switchRoot is null || !Directory.Exists(switchRoot))
        {
            return Make(
                "switch-smapi-submodule",
                "Git submodule (Switch-Smapi)",
                "fail",
                switchRoot is null ? "external/Switch-Smapi not found." : $"Not found at {switchRoot}.",
                "git submodule update --init --recursive");
        }

        bool hasEntries;
        try
        {
            hasEntries = Directory.EnumerateFileSystemEntries(switchRoot).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Make("switch-smapi-submodule", "Git submodule (Switch-Smapi)", "fail", ex.Message);
        }

        if (!hasEntries)
        {
            return Make("switch-smapi-submodule", "Git submodule (Switch-Smapi)", "fail", $"Submodule directory is empty: {switchRoot}", "git submodule update --init --recursive");
        }

        if (repositoryRoot is not null)
        {
            var git = await ProcessRunner.RunAsync(
                "git",
                ["-C", repositoryRoot, "submodule", "status", "--", "external/Switch-Smapi"],
                TimeSpan.FromSeconds(4),
                ct).ConfigureAwait(false);
            if (git.Success)
            {
                var line = ProcessRunner.FirstMeaningfulLine(git.StandardOutput, 160);
                if (line.Length > 0)
                {
                    if (line.StartsWith('-'))
                    {
                        return Make("switch-smapi-submodule", "Git submodule (Switch-Smapi)", "fail", line, "git submodule update --init --recursive");
                    }

                    if (line.StartsWith('+'))
                    {
                        return Make("switch-smapi-submodule", "Git submodule (Switch-Smapi)", "warn", line, "Submodule checkout differs from the pinned commit.");
                    }

                    return Make("switch-smapi-submodule", "Git submodule (Switch-Smapi)", "ok", line);
                }
            }
        }

        return Make("switch-smapi-submodule", "Git submodule (Switch-Smapi)", "ok", switchRoot);
    }

    private static DoctorCheck CheckSourceFiles(string? switchRoot)
    {
        if (switchRoot is null || !Directory.Exists(switchRoot))
        {
            return Make("switch-smapi-files", "Switch-Smapi source files", "fail", "Switch-Smapi root is unavailable.", "git submodule update --init --recursive");
        }

        var missing = SourceFiles.Where(relative => !File.Exists(Path.Combine(switchRoot, relative))).ToArray();
        if (missing.Length == 0)
        {
            return Make("switch-smapi-files", "Switch-Smapi source files", "ok", $"{SourceFiles.Length}/{SourceFiles.Length} key files present");
        }

        return Make(
            "switch-smapi-files",
            "Switch-Smapi source files",
            "fail",
            $"{SourceFiles.Length - missing.Length}/{SourceFiles.Length} present; missing: {string.Join(", ", missing)}",
            "git submodule update --init --recursive");
    }

    private static DoctorCheck CheckSwitchSmapiVersions(PluginProbeResult? probe)
    {
        if (probe is null)
        {
            return Make("switch-smapi-versions", "Switch-Smapi versions", "fail", "No plugin probe result was produced.");
        }

        if (probe.Status == ProbeStatus.Unavailable && probe.SwitchSmapiRoot is null)
        {
            return Make("switch-smapi-versions", "Switch-Smapi versions", "fail", "Switch-Smapi root is unavailable.");
        }

        var switchVersion = probe.DetectedSwitchSmapiVersion;
        var upstreamVersion = probe.UpstreamSmapiVersion;
        if (switchVersion is not null && upstreamVersion is not null)
        {
            var commit = probe.UpstreamCommit is null ? string.Empty : $" (commit {Shorten(probe.UpstreamCommit, 12)})";
            return Make(
                "switch-smapi-versions",
                "Switch-Smapi versions",
                "ok",
                $"Switch-Smapi {switchVersion} | upstream SMAPI {upstreamVersion}{commit}");
        }

        return Make(
            "switch-smapi-versions",
            "Switch-Smapi versions",
            "warn",
            $"Switch-Smapi: {switchVersion ?? "not detected"} | upstream SMAPI: {upstreamVersion ?? "not detected"}");
    }

    private static DoctorCheck CheckManagedAssemblies(PluginProbeResult? probe)
    {
        if (probe is null)
        {
            return Make("switch-smapi-assemblies", "Switch-Smapi managed assemblies", "fail", "No plugin probe result was produced.");
        }

        var assemblies = probe.RequiredArtifacts
            .Where(static artifact => artifact.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (assemblies.Length == 0)
        {
            return Make("switch-smapi-assemblies", "Switch-Smapi managed assemblies", "warn", "No managed assembly requirements were reported.");
        }

        var present = assemblies.Count(static artifact => artifact.IsPresent);
        if (present == assemblies.Length)
        {
            return Make("switch-smapi-assemblies", "Switch-Smapi managed assemblies", "ok", $"{present}/{assemblies.Length} present");
        }

        var missing = assemblies.Where(static artifact => !artifact.IsPresent).Select(static artifact => artifact.Name).ToArray();
        var status = probe.SwitchSmapiRoot is null || !Directory.Exists(probe.SwitchSmapiRoot) ? "fail" : "warn";
        return Make(
            "switch-smapi-assemblies",
            "Switch-Smapi managed assemblies",
            status,
            $"{present}/{assemblies.Length} present; missing: {string.Join(", ", missing)}",
            "dotnet build external/Switch-Smapi/src/managed/SwitchSMAPI.sln -c Release, or pass --switch-smapi-bin <dir>.");
    }

    private static DoctorCheck CheckEmbeddedPluginMode(PluginManager manager)
    {
        var plugin = manager.Find(SwitchSmapiPlugin.PluginId) as SwitchSmapiPlugin;
        if (plugin is null)
        {
            return Make("embedded-plugin-mode", "Embedded plugin mode", "warn", "Switch-Smapi plugin is not registered.");
        }

        var config = plugin.EmbeddedConfig;
        var status = !config.RequiresAtmosphereExefs && !config.RequiresSubsdk9 && !config.RequiresMainNpdm && config.RequiresAtmosphere == false
            ? "ok"
            : "warn";
        var details = $"mode={config.EmbeddedPluginMode.Mode}; RequiresAtmosphereExefs={config.RequiresAtmosphereExefs.ToString().ToLowerInvariant()}, RequiresSubsdk9={config.RequiresSubsdk9.ToString().ToLowerInvariant()}, RequiresMainNpdm={config.RequiresMainNpdm.ToString().ToLowerInvariant()}; plugins={string.Join(", ", manager.Describe().Select(static descriptor => $"{descriptor.Id}@{descriptor.Version}"))}";
        return Make("embedded-plugin-mode", "Embedded plugin mode", status, details);
    }

    private static DoctorCheck CheckGamePath(CommandOptions options, GameInspection? game)
    {
        if (options.GamePath is null)
        {
            return Make("game-path", "Game path", "skipped", "Pass --game <dir> (or --path <dir>) to validate a reference game install.");
        }

        if (game is null)
        {
            return Make("game-path", "Game path", "skipped", "Game path was not inspected.");
        }

        if (!game.IsValid)
        {
            var details = game.Errors.Count > 0 ? string.Join("; ", game.Errors) : "Game directory validation failed.";
            return Make("game-path", "Game path", "fail", details, "Expected Stardew Valley.dll and Content/ inside the game directory.");
        }

        var version = game.DetectedVersion is null ? "version unknown" : $"version {game.DetectedVersion}";
        var warning = game.Warnings.Count > 0 ? $"; {game.Warnings.Count} warning(s)" : string.Empty;
        return Make("game-path", "Game path", "ok", $"{game.ResolvedPath} ({version}{warning})");
    }

    private static DoctorCheck CheckModsRoots(IReadOnlyList<string> modsRoots, CancellationToken ct)
    {
        if (modsRoots.Count == 0)
        {
            return Make("mods-roots", "Mods roots", "skipped", "Pass --mods <dir> to scan mod directories.");
        }

        var scan = ModsScanner.Scan(modsRoots, ct);
        if (scan.Errors.Count > 0)
        {
            return Make("mods-roots", "Mods roots", "fail", string.Join("; ", scan.Errors));
        }

        var missingRoots = scan.Warnings.Where(static warning => warning.StartsWith("Mods root not found:", StringComparison.Ordinal)).ToArray();
        if (missingRoots.Length == modsRoots.Count)
        {
            return Make("mods-roots", "Mods roots", "warn", string.Join("; ", missingRoots));
        }

        var details = $"{scan.ManifestCount} manifest(s) across {scan.TotalEntries} folder(s); missing manifests {scan.MissingManifestCount}, invalid {scan.InvalidManifestCount}, content packs {scan.ContentPackCount}";
        var status = scan.MissingManifestCount > 0 || scan.InvalidManifestCount > 0 || scan.Warnings.Count > 0 ? "warn" : "ok";
        return Make("mods-roots", "Mods roots", status, details);
    }

    private static DoctorCheck Make(string id, string title, string status, string details, string? hint = null) =>
        new()
        {
            Id = id,
            Title = title,
            Status = status,
            Details = details,
            Hint = hint,
        };

    private static string Shorten(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    internal static void WriteLogs(ConsoleUi ui, LogCollector logs)
    {
        var entries = logs.Entries;
        if (entries.Count == 0)
        {
            return;
        }

        ui.Section("Plugin logs");
        foreach (var entry in entries)
        {
            var line = $"[{entry.Level.ToString().ToLowerInvariant()}] {entry.Message}";
            ui.Line(entry.Level switch
            {
                LogLevel.Error => ui.Red(line),
                LogLevel.Warning => ui.Yellow(line),
                LogLevel.Debug => ui.Dim(line),
                _ => entry.Message,
            });
        }
    }
}
