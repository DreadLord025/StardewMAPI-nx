using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace StardewMAPI.Nx.Cli;

internal sealed record ProvisionOutcome(int ExitCode)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>Download abstraction so provisioning tests can avoid any network access.</summary>
internal interface IProvisionDownloader
{
    Task DownloadAsync(Uri url, string destinationPath, Action<long, long?> progress, CancellationToken ct);
}

internal sealed class HttpProvisionDownloader : IProvisionDownloader
{
    private static readonly HttpClient Client = CreateClient();

    public async Task DownloadAsync(Uri url, string destinationPath, Action<long, long?> progress, CancellationToken ct)
    {
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var target = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, useAsync: true);
        var buffer = new byte[131072];
        long received = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            received += read;
            progress(received, total);
        }

        await target.FlushAsync(ct).ConfigureAwait(false);
        progress(received, total ?? received);
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("stardewmapi-nx/0.1");
        return client;
    }
}

/// <summary>
/// Automatic portable tool provisioning for Linux and macOS (run before <c>doctor</c>/<c>build</c>
/// in release binaries or with <c>STARDEWMAPI_NX_PROVISION=1</c>, and explicitly by
/// <c>provision</c>): detects missing required tools, downloads pinned portable distributions into
/// <c>&lt;per-user data dir&gt;/tools/&lt;tool&gt;/...</c> (no sudo) with checksum verification and
/// atomic extraction, builds the toolchain image with the available container engine, and exposes
/// everything to the host stage scripts through environment variables and PATH. The macOS
/// planner/executor lives in ToolProvisioner.MacOs.cs (partial class).
/// </summary>
internal static partial class ToolProvisioner
{
    public const string Tag = "[provision]";

    public const string SkipEnvironmentVariable = "STARDEWMAPI_NX_NO_PROVISION";

    public const string ForceEnvironmentVariable = "STARDEWMAPI_NX_PROVISION";

    public const string DotNetEnvironmentVariable = "STARDEWMAPI_NX_DOTNET";

    public const string PythonEnvironmentVariable = "STARDEWMAPI_NX_PYTHON";

    public const string EngineEnvironmentVariable = "STARDEWMAPI_NX_ENGINE";

    public const string NoProvisionEnvironmentVariable = "STARDEWMAPI_NX_NO_PROVISION";

    public const string NoPortableEngineEnvironmentVariable = "STARDEWMAPI_NX_NO_PORTABLE_ENGINE";

    public const string DownloadTimeoutEnvironmentVariable = "STARDEWMAPI_NX_PROVISION_TIMEOUT_SEC";

    public const string ImageTimeoutEnvironmentVariable = "STARDEWMAPI_NX_PROVISION_IMAGE_TIMEOUT_SEC";

    public const int DefaultDownloadTimeoutSeconds = 900;

    public const int DefaultImageBuildTimeoutSeconds = 3600;

    private const string Prefix = ProvisionPlanner.LogPrefix;

    internal sealed record EngineProbe(string Kind, string Executable, string? Version, bool DaemonReady, string? Problem);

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
        if (IsTruthy(get(SkipEnvironmentVariable)))
        {
            return false;
        }

        return IsTruthy(get(ForceEnvironmentVariable)) || EmbeddedRuntime.HasPayload(assembly);
    }

    /// <summary>
    /// Probes the host, plans and executes provisioning. macOS delegates to the macOS planner
    /// (MacOsProvisioning.cs), Windows to the Windows planner/executor (WindowsProvisioning.cs).
    /// </summary>
    public static async Task<ProvisionOutcome> RunAsync(
        string? repositoryRoot,
        bool dryRun,
        bool needContainer,
        TextWriter log,
        CancellationToken ct,
        IProvisionDownloader? downloader = null)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (OperatingSystem.IsMacOS())
        {
            return await RunMacOsAsync(repositoryRoot, dryRun, needContainer, log, ct).ConfigureAwait(false);
        }

        if (OperatingSystem.IsWindows())
        {
            return await RunWindowsAsync(repositoryRoot, dryRun, needContainer, log, ct, downloader).ConfigureAwait(false);
        }

        if (!OperatingSystem.IsLinux())
        {
            log.WriteLine($"{Prefix}automatic tool provisioning is implemented for Linux, macOS and Windows only; nothing to do on this host.");
            return new ProvisionOutcome(0);
        }

        var toolsRoot = UserDataPaths.ResolveToolsRoot();
        var allowPortableEngine = !IsTruthy(Environment.GetEnvironmentVariable(NoPortableEngineEnvironmentVariable));
        var probe = await ProbeAsync(toolsRoot, needContainer, allowPortableEngine, ct).ConfigureAwait(false);
        var plan = ProvisionPlanner.CreatePlan(probe, BuildOrchestrator.DefaultDockerImage);
        if (dryRun)
        {
            WriteLines(log, plan.LogLines);
            log.WriteLine(plan.HasWork
                ? $"{Prefix}dry-run: no downloads, installs or image builds were performed."
                : $"{Prefix}dry-run: nothing to do; all required tools are present.");
            return new ProvisionOutcome(0);
        }

        return await ExecutePlanAsync(plan, probe, repositoryRoot, toolsRoot, log, ct, downloader).ConfigureAwait(false);
    }

    /// <summary>Executes a plan produced by <see cref="ProvisionPlanner"/>.</summary>
    internal static async Task<ProvisionOutcome> ExecutePlanAsync(
        ProvisionPlan plan,
        ProvisionProbe probe,
        string? repositoryRoot,
        string toolsRoot,
        TextWriter log,
        CancellationToken ct,
        IProvisionDownloader? downloader = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(log);
        downloader ??= new HttpProvisionDownloader();

        var exitCode = 0;
        var failed = false;

        // Register tools that are already present (cached extraction or system Podman shim) so
        // child processes of this run see them even before any step executes.
        if (probe.DotNetExecutable is not null && IsUnder(probe.DotNetExecutable, toolsRoot) && IsDotNetSdk11(probe.DotNetVersion))
        {
            RegisterDotNet(probe.DotNetExecutable);
        }

        if (probe.PythonExecutable is not null && IsUnder(probe.PythonExecutable, toolsRoot))
        {
            RegisterPython(probe.PythonExecutable);
        }

        if (string.Equals(probe.EngineKind, "podman", StringComparison.Ordinal) && probe.EngineDaemonReady && !string.IsNullOrWhiteSpace(probe.EngineExecutable))
        {
            RegisterPodmanEngine(probe.EngineExecutable!, toolsRoot);
        }

        var engineKind = probe.EngineKind;
        var engineExecutable = probe.EngineExecutable;
        var engineReady = !string.IsNullOrWhiteSpace(probe.EngineKind) && probe.EngineDaemonReady;

        foreach (var step in plan.Steps)
        {
            ct.ThrowIfCancellationRequested();
            switch (step.Kind)
            {
                case ProvisionStepKind.Present:
                    WriteLines(log, step.LogLines);
                    break;

                case ProvisionStepKind.Manual:
                    WriteLines(log, step.LogLines);
                    exitCode = exitCode == 0 ? 3 : exitCode;
                    break;

                case ProvisionStepKind.Download:
                {
                    WriteLines(log, step.LogLines);
                    var effectiveRoot = await InstallArchiveAsync(step, toolsRoot, downloader, log, ct).ConfigureAwait(false);
                    if (effectiveRoot is null)
                    {
                        failed = true;
                        exitCode = exitCode == 0 ? 1 : exitCode;
                        if (step.ToolId == "container-engine")
                        {
                            WriteLines(log, step.FallbackLogLines);
                        }

                        break;
                    }

                    if (step.ToolId == "dotnet")
                    {
                        var executable = Path.Combine(effectiveRoot, "dotnet");
                        RegisterDotNet(executable);
                        log.WriteLine($"{Prefix}configured: dotnet -> {executable}");
                    }
                    else if (step.ToolId == "python")
                    {
                        var executable = Path.Combine(effectiveRoot, "bin", "python3");
                        RegisterPython(executable);
                        log.WriteLine($"{Prefix}configured: python3 -> {executable}");
                    }
                    else if (step.ToolId == "container-engine")
                    {
                        var podman = Path.Combine(effectiveRoot, "usr", "local", "bin", "podman");
                        var podmanProbe = await ProbePodmanExecutableAsync(podman, toolsRoot, log, ct).ConfigureAwait(false);
                        if (podmanProbe.DaemonReady)
                        {
                            engineKind = "podman";
                            engineExecutable = podman;
                            engineReady = true;
                            RegisterPodmanEngine(podman, toolsRoot);
                            log.WriteLine($"{Prefix}configured: container engine -> portable rootless Podman ({podman})");
                        }
                        else
                        {
                            WriteLines(log, step.FallbackLogLines);
                            exitCode = exitCode == 0 ? 3 : exitCode;
                        }
                    }

                    break;
                }

                case ProvisionStepKind.BuildImage:
                {
                    WriteLines(log, step.LogLines);
                    if (!engineReady || string.IsNullOrWhiteSpace(engineKind) || string.IsNullOrWhiteSpace(engineExecutable))
                    {
                        log.WriteLine($"{Prefix}skipped: building the toolchain image needs a working container engine (see above)");
                        exitCode = exitCode == 0 ? 3 : exitCode;
                        break;
                    }

                    var engineCommand = engineKind == "podman"
                        ? Environment.GetEnvironmentVariable("DOCKER") ?? engineExecutable!
                        : engineExecutable!;
                    var built = await BuildImageAsync(engineKind, engineCommand, repositoryRoot, log, ct).ConfigureAwait(false);
                    if (!built)
                    {
                        failed = true;
                        exitCode = exitCode == 0 ? 1 : exitCode;
                    }

                    break;
                }
            }
        }

        if (failed)
        {
            log.WriteLine($"{Prefix}finished with errors (exit code 1); no system-wide changes were made");
        }
        else if (exitCode == 3)
        {
            log.WriteLine($"{Prefix}finished; manual action required (exit code 3)");
        }
        else
        {
            log.WriteLine($"{Prefix}all required tools are ready");
        }

        return new ProvisionOutcome(exitCode);
    }

    /// <summary>
    /// Downloads (or reuses a verified cached archive), checksum-verifies, extracts and atomically
    /// installs one portable tool archive. Returns the effective root (with <c>StripRoot</c>
    /// applied) or null on failure.
    /// </summary>
    internal static async Task<string?> InstallArchiveAsync(
        ProvisionStep step,
        string toolsRoot,
        IProvisionDownloader downloader,
        TextWriter log,
        CancellationToken ct)
    {
        var archive = step.Archive ?? throw new InvalidOperationException("Download step has no archive.");
        var installDir = step.InstallDir ?? throw new InvalidOperationException("Download step has no install dir.");
        var effectiveRoot = EffectiveRoot(archive, installDir);
        var executable = Path.Combine(effectiveRoot, archive.ExecutableRelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(executable) && IsProvisionMarkerValid(installDir, archive))
        {
            log.WriteLine($"{Prefix}already installed: {step.Title} at {effectiveRoot}");
            return effectiveRoot;
        }

        if (Directory.Exists(installDir))
        {
            // Damaged/partial install without a matching .provisioned marker: reinstall from scratch.
            log.WriteLine($"{Prefix}existing installation is incomplete or does not match the pinned archive; reinstalling {step.Title}");
            TryDeleteDirectory(installDir);
        }

        var downloadsDir = Path.Combine(toolsRoot, "downloads");
        Directory.CreateDirectory(downloadsDir);
        var fileName = archive.Url[(archive.Url.LastIndexOf('/') + 1)..];
        if (fileName.Length == 0)
        {
            fileName = step.ToolId + ".tar.gz";
        }

        var archivePath = Path.Combine(downloadsDir, fileName);
        var timeoutSeconds = ReadTimeout(DownloadTimeoutEnvironmentVariable, DefaultDownloadTimeoutSeconds);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            var cached = false;
            if (File.Exists(archivePath))
            {
                var (_, cachedHash) = await ComputeChecksumAsync(archivePath, archive.ChecksumAlgorithm, timeoutCts.Token).ConfigureAwait(false);
                cached = string.Equals(cachedHash, archive.Checksum, StringComparison.OrdinalIgnoreCase);
            }

            if (cached)
            {
                log.WriteLine($"{Prefix}using cached archive: {archivePath}");
            }
            else
            {
                TryDeleteFile(archivePath);
                var tempDownload = archivePath + ".part-" + Guid.NewGuid().ToString("N");
                var promoted = false;
                try
                {
                    log.WriteLine($"{Prefix}downloading: {archive.Url}");
                    log.WriteLine($"{Prefix}save to: {archivePath} (delete it to force a fresh download)");
                    var lastPercent = -10L;
                    var nextUnboundedReport = 0L;
                    await DownloadWithRetriesAsync(
                        downloader,
                        new Uri(archive.Url),
                        tempDownload,
                        step.Title,
                        log,
                        (received, total) =>
                        {
                            if (total is > 0)
                            {
                                var percent = received * 100 / total.Value;
                                if (percent >= lastPercent + 10)
                                {
                                    lastPercent = percent;
                                    log.WriteLine($"{Prefix}downloading {step.Title}: {percent}% ({received / (1024.0 * 1024.0):F1} / {total.Value / (1024.0 * 1024.0):F1} MB)");
                                }
                            }
                            else if (received >= nextUnboundedReport)
                            {
                                nextUnboundedReport = received + (16 * 1024 * 1024);
                                log.WriteLine($"{Prefix}downloading {step.Title}: {received / (1024.0 * 1024.0):F1} MB");
                            }
                        },
                        timeoutCts.Token).ConfigureAwait(false);

                    log.WriteLine($"{Prefix}verifying {archive.ChecksumAlgorithm}: {fileName}");
                    var (algorithm, actual) = await ComputeChecksumAsync(tempDownload, archive.ChecksumAlgorithm, timeoutCts.Token).ConfigureAwait(false);
                    if (!string.Equals(actual, archive.Checksum, StringComparison.OrdinalIgnoreCase))
                    {
                        TryDeleteFile(tempDownload);
                        log.WriteLine($"{Prefix}error: {algorithm} mismatch for {step.Title}: expected {archive.Checksum}, got {actual}");
                        log.WriteLine($"{Prefix}the download was discarded; check your network/proxy and re-run");
                        return null;
                    }

                    File.Move(tempDownload, archivePath, overwrite: true);
                    promoted = true;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    log.WriteLine($"{Prefix}error: downloading {step.Title} timed out after {timeoutSeconds}s ({archive.Url})");
                    log.WriteLine($"{Prefix}check your network connection/proxy and re-run");
                    return null;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
                {
                    log.WriteLine($"{Prefix}error: downloading {step.Title} failed: {ex.Message} ({archive.Url})");
                    return null;
                }
                finally
                {
                    if (!promoted)
                    {
                        // Also covers cancellation: never leave a .part-* file in the downloads cache.
                        TryDeleteFile(tempDownload);
                    }
                }
            }

            var stagingRoot = Path.Combine(toolsRoot, ".staging");
            Directory.CreateDirectory(stagingRoot);
            var extractRoot = Path.Combine(stagingRoot, $"{step.ToolId}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(extractRoot);
            try
            {
                log.WriteLine($"{Prefix}extracting {step.Title} to {installDir} ...");
                ExtractProvisionArchive(archive, archivePath, extractRoot);
                var stagedRoot = archive.StripRoot is null ? extractRoot : Path.Combine(extractRoot, archive.StripRoot);
                var stagedExecutable = Path.Combine(stagedRoot, archive.ExecutableRelativePath.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(stagedExecutable))
                {
                    throw new InvalidDataException($"archive does not contain '{archive.ExecutableRelativePath}'");
                }

                EnsureExecutable(stagedExecutable);
                File.WriteAllText(Path.Combine(extractRoot, ".provisioned"), $"{archive.Checksum}\n{archive.Version}\n{archive.Url}\n");
                Directory.CreateDirectory(Path.GetDirectoryName(installDir)!);
                if (Directory.Exists(installDir))
                {
                    Directory.Delete(installDir, recursive: true);
                }

                Directory.Move(extractRoot, installDir);
                TryDeleteFile(archivePath);
                log.WriteLine($"{Prefix}installed: {step.Title} -> {installDir} (delete this directory to undo)");
                return effectiveRoot;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
            {
                TryDeleteDirectory(extractRoot);
                log.WriteLine($"{Prefix}error: extracting {step.Title} failed: {ex.Message}");
                return null;
            }
        }
        finally
        {
            TryDeleteEmptyDirectory(Path.Combine(toolsRoot, ".staging"));
        }
    }

    private static string EffectiveRoot(ProvisionToolArchive archive, string installDir) =>
        archive.StripRoot is null ? installDir : Path.Combine(installDir, archive.StripRoot);

    private static bool IsProvisionMarkerValid(string installDir, ProvisionToolArchive archive)
    {
        try
        {
            var marker = Path.Combine(installDir, ".provisioned");
            if (!File.Exists(marker))
            {
                return false;
            }

            var lines = File.ReadAllLines(marker);
            return lines.Length >= 2 &&
                   string.Equals(lines[0].Trim(), archive.Checksum, StringComparison.OrdinalIgnoreCase) &&
                   lines.Any(line => string.Equals(line.Trim(), archive.Version, StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private const int MaxDownloadAttempts = 3;

    /// <summary>Runs a downloader with bounded retries/backoff for transient network errors.</summary>
    internal static async Task DownloadWithRetriesAsync(
        IProvisionDownloader downloader,
        Uri url,
        string destinationPath,
        string title,
        TextWriter log,
        Action<long, long?> progress,
        CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await downloader.DownloadAsync(url, destinationPath, progress, ct).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (attempt < MaxDownloadAttempts && !ct.IsCancellationRequested &&
                                       ex is HttpRequestException or IOException)
            {
                TryDeleteFile(destinationPath);
                var delay = TimeSpan.FromSeconds(2 * attempt);
                log.WriteLine($"{Prefix}download attempt {attempt}/{MaxDownloadAttempts} for {title} failed: {ex.Message}; retrying in {delay.TotalSeconds:0}s");
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }
    }

    private static bool IsDotNetSdk11(string? version) =>
        version is not null && version.Trim().StartsWith("11.", StringComparison.Ordinal);

    /// <summary>Probes bash, dotnet, python3, the container engine and the toolchain image.</summary>
    internal static async Task<ProvisionProbe> ProbeAsync(string toolsRoot, bool needContainer, bool allowPortableEngine, CancellationToken ct)
    {
        var platform = ProvisionCatalog.CurrentPlatform();
        var bash = FindExecutableOnPath("bash") is not null || File.Exists("/bin/bash");

        string? dotNetExecutable = null;
        string? dotNetVersion = null;
        var dotNetCandidates = new List<string>();
        AddCandidate(dotNetCandidates, ProvisionedExecutablePath(toolsRoot, ProvisionToolKind.DotNet, platform));
        AddCandidate(dotNetCandidates, FindExecutableOnPath("dotnet"));
        foreach (var candidate in dotNetCandidates)
        {
            var result = await ProcessRunner.RunAsync(candidate, ["--version"], TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
            if (!result.Started || result.TimedOut)
            {
                continue;
            }

            dotNetExecutable = candidate;
            dotNetVersion = result.ExitCode == 0 ? ProcessRunner.FirstMeaningfulLine(result.StandardOutput, 40) : null;
            if (IsDotNetSdk11(dotNetVersion))
            {
                break;
            }
        }

        string? pythonExecutable = null;
        string? pythonVersion = null;
        var pythonCandidates = new List<string>();
        AddCandidate(pythonCandidates, ProvisionedExecutablePath(toolsRoot, ProvisionToolKind.Python, platform));
        AddCandidate(pythonCandidates, FindExecutableOnPath("python3"));
        foreach (var candidate in pythonCandidates)
        {
            var result = await ProcessRunner.RunAsync(candidate, ["--version"], TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            if (!result.Started || result.TimedOut || result.ExitCode != 0)
            {
                continue;
            }

            var output = result.StandardOutput.Length > 0 ? result.StandardOutput : result.StandardError;
            var version = ParsePythonVersion(output);
            if (version is not null)
            {
                pythonExecutable = candidate;
                pythonVersion = version;
                break;
            }
        }

        string? engineKind = null;
        string? engineExecutable = null;
        string? engineVersion = null;
        var engineDaemonReady = false;
        string? engineProblem = null;
        var imagePresent = false;

        if (needContainer)
        {
            EngineProbe? engine = null;
            var configuredEngine = ResolveConfiguredEngine();
            if (configuredEngine is not null)
            {
                var configured = configuredEngine.Value;
                engine = configured.Kind == "podman" && IsUnder(configured.Executable, toolsRoot)
                    ? await ProbePodmanExecutableAsync(configured.Executable, toolsRoot, null, ct).ConfigureAwait(false)
                    : await ProbeEngineAsync(configured.Kind, configured.Executable, ct, ProbeEnvironment(configured.Kind, configured.Executable, toolsRoot)).ConfigureAwait(false);
            }
            else
            {
            var provisionedPodman = ProvisionedExecutablePath(toolsRoot, ProvisionToolKind.Podman, platform);
            if (provisionedPodman is not null)
            {
                engine = await ProbePodmanExecutableAsync(provisionedPodman, toolsRoot, null, ct).ConfigureAwait(false);
            }

            if (engine is null || !engine.DaemonReady)
            {
                var docker = FindExecutableOnPath("docker");
                if (docker is not null)
                {
                    var probe = await ProbeEngineAsync("docker", docker, ct).ConfigureAwait(false);
                    if (engine is null || probe.DaemonReady)
                    {
                        engine = probe;
                    }
                }
            }

            if (engine is null || !engine.DaemonReady)
            {
                var podman = FindExecutableOnPath("podman");
                if (podman is not null)
                {
                    var probe = await ProbeEngineAsync("podman", podman, ct).ConfigureAwait(false);
                    if (engine is null || probe.DaemonReady)
                    {
                        engine = probe;
                    }
                }
            }
            }

            if (engine is not null)
            {
                engineKind = engine.Kind;
                engineExecutable = engine.Executable;
                engineVersion = engine.Version;
                engineDaemonReady = engine.DaemonReady;
                engineProblem = engine.Problem;
                if (engineDaemonReady)
                {
                    var inspect = await ProcessRunner.RunAsync(
                        engine.Executable,
                        ["image", "inspect", "--format", "{{.Id}}", BuildOrchestrator.DefaultDockerImage],
                        TimeSpan.FromSeconds(20),
                        ct,
                        environment: ProbeEnvironment(engine.Kind, engine.Executable, toolsRoot)).ConfigureAwait(false);
                    imagePresent = inspect.Success;
                }
            }
        }

        return new ProvisionProbe
        {
            Platform = platform,
            ToolsRoot = toolsRoot,
            BashAvailable = bash,
            DotNetExecutable = dotNetExecutable,
            DotNetVersion = dotNetVersion,
            PythonExecutable = pythonExecutable,
            PythonVersion = pythonVersion,
            EngineKind = engineKind,
            EngineExecutable = engineExecutable,
            EngineVersion = engineVersion,
            EngineDaemonReady = engineDaemonReady,
            EngineProblem = engineProblem,
            ImagePresent = imagePresent,
            NeedContainer = needContainer,
            AllowPortableEngine = allowPortableEngine,
        };
    }

    private sealed record PodmanLauncher(string PodmanPath, string RuntimeDir, string? ContainersConfigPath, string? StorageConfigPath, string? BundleBinDir);

    /// <summary>
    /// Probes the portable rootless Podman bundle: generates the helper/storage configuration
    /// overrides it needs outside <c>/usr</c> (conmon/helper paths, fuse-overlayfs mount program,
    /// user-writable storage root) and checks <c>podman --version</c> + <c>podman info</c>.
    /// </summary>
    internal static async Task<EngineProbe> ProbePodmanExecutableAsync(string podmanPath, string toolsRoot, TextWriter? log, CancellationToken ct)
    {
        PodmanLauncher launcher;
        IReadOnlyDictionary<string, string> env;
        try
        {
            launcher = PreparePodmanLauncher(podmanPath, toolsRoot);
            env = PodmanEnvironment(launcher);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            var message = $"portable Podman configuration failed: {ex.Message}";
            log?.WriteLine($"{Prefix}{message}");
            return new EngineProbe("podman", podmanPath, null, false, message);
        }

        log?.WriteLine($"{Prefix}checking portable rootless Podman: {launcher.PodmanPath}");
        var versionResult = await ProcessRunner.RunAsync(launcher.PodmanPath, ["--version"], TimeSpan.FromSeconds(10), ct, environment: env).ConfigureAwait(false);
        var version = ProcessRunner.FirstMeaningfulLine(
            versionResult.StandardOutput.Length > 0 ? versionResult.StandardOutput : versionResult.StandardError,
            100);
        if (!versionResult.Started || versionResult.TimedOut || versionResult.ExitCode != 0)
        {
            var problem = !versionResult.Started
                ? versionResult.Error ?? "failed to start"
                : DescribeFailure(versionResult, "podman --version");
            log?.WriteLine($"{Prefix}portable Podman did not start: {problem}");
            return new EngineProbe("podman", launcher.PodmanPath, version, false, problem);
        }

        log?.WriteLine($"{Prefix}{version}");
        var info = await ProcessRunner.RunAsync(launcher.PodmanPath, ["info"], TimeSpan.FromSeconds(25), ct, environment: env).ConfigureAwait(false);
        if (info.Success)
        {
            log?.WriteLine($"{Prefix}portable rootless Podman is usable");
            return new EngineProbe("podman", launcher.PodmanPath, version, true, null);
        }

        var failure = DescribeFailure(info, "podman info");
        log?.WriteLine($"{Prefix}portable Podman is not usable on this machine ({failure})");
        return new EngineProbe("podman", launcher.PodmanPath, version, false, failure);
    }

    private static IReadOnlyDictionary<string, string>? ProbeEnvironment(string kind, string executable, string toolsRoot)
    {
        if (!string.Equals(kind, "podman", StringComparison.Ordinal) || !IsUnder(executable, toolsRoot))
        {
            return null;
        }

        try
        {
            return PodmanEnvironment(PreparePodmanLauncher(executable, toolsRoot));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Best error line from a failed process: prefers the last <c>Error:</c> line, skips warnings.</summary>
    internal static string DescribeFailure(ProcessResult result, string what)
    {
        if (result.TimedOut)
        {
            return $"{what} timed out";
        }

        var text = (result.StandardError + "\n" + result.StandardOutput).Replace("\r", "\n", StringComparison.Ordinal);
        string? firstUseful = null;
        string? lastError = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("Error:", StringComparison.OrdinalIgnoreCase))
            {
                lastError = line;
                continue;
            }

            if (firstUseful is null &&
                !line.StartsWith("time=", StringComparison.Ordinal) &&
                !line.StartsWith("WARN", StringComparison.OrdinalIgnoreCase) &&
                !line.StartsWith("level=warning", StringComparison.OrdinalIgnoreCase) &&
                !line.StartsWith("level=error", StringComparison.OrdinalIgnoreCase))
            {
                firstUseful = line;
            }
        }

        var picked = lastError ?? firstUseful ?? result.Error;
        if (string.IsNullOrWhiteSpace(picked))
        {
            picked = $"{what} exited with code {result.ExitCode}";
        }

        picked = picked.Replace('\n', ' ').Trim();
        return picked.Length > 220 ? picked[..219] + "\u2026" : picked;
    }

    private static string PodmanRuntimeDir() =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"))
            ? Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")!
            : Path.Combine(Path.GetTempPath(), $"stardewmapi-nx-podman-run-{Environment.UserName}");

    private static string PodmanStorageDataRoot()
    {
        var xdg = Environment.GetEnvironmentVariable(UserDataPaths.XdgDataHomeVariable);
        if (!string.IsNullOrWhiteSpace(xdg) && Path.IsPathRooted(xdg.Trim()))
        {
            return xdg.Trim();
        }

        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home))
        {
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        if (string.IsNullOrWhiteSpace(home))
        {
            home = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }

        return !string.IsNullOrWhiteSpace(home)
            ? Path.Combine(home, ".local", "share")
            : Path.Combine(Path.GetTempPath(), "stardewmapi-nx-data");
    }

    private static string EscapeToml(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    /// <summary>
    /// Writes the Podman override configs for a portable bundle (helpers live under
    /// <c>&lt;tools&gt;/podman/&lt;ver&gt;/podman-linux-&lt;arch&gt;/usr/local/...</c>, so the
    /// compiled-in /usr paths must be redirected). System Podman needs no overrides.
    /// </summary>
    private static PodmanLauncher PreparePodmanLauncher(string podmanPath, string toolsRoot)
    {
        var podmanFull = Path.GetFullPath(podmanPath);
        var podmanDir = Path.GetDirectoryName(podmanFull)!;
        var runtimeDir = PodmanRuntimeDir();
        string? containersConfig = null;
        string? storageConfig = null;
        string? bundleBinDir = null;
        if (IsUnder(podmanFull, toolsRoot))
        {
            var bundleRoot = Path.GetFullPath(Path.Combine(podmanDir, "..", "..", ".."));
            bundleBinDir = podmanDir;
            var helperDir = Path.Combine(bundleRoot, "usr", "local", "lib", "podman");
            var confDir = Path.Combine(toolsRoot, "engine", "conf");
            Directory.CreateDirectory(confDir);
            containersConfig = Path.Combine(confDir, "containers.conf");
            storageConfig = Path.Combine(confDir, "storage.conf");
            const string Newline = "\n";
            var containersText =
                "# Generated by stardewmapi-nx provisioning: helper paths for the portable rootless Podman bundle.\n" +
                "[engine]\n" +
                "cgroup_manager = \"cgroupfs\"\n" +
                "events_logger = \"file\"\n" +
                $"conmon_path = [\"{EscapeToml(Path.Combine(helperDir, "conmon"))}\"]\n" +
                $"helper_binaries_dir = [\"{EscapeToml(helperDir)}\", \"{EscapeToml(bundleBinDir)}\"]\n";
            var storageText =
                "# Generated by stardewmapi-nx provisioning: portable rootless Podman storage (no system paths).\n" +
                "[storage]\n" +
                "driver = \"overlay\"\n" +
                $"runroot = \"{EscapeToml(Path.Combine(runtimeDir, "containers"))}\"\n" +
                $"graphroot = \"{EscapeToml(Path.Combine(PodmanStorageDataRoot(), "containers", "storage"))}\"\n" +
                "[storage.options.overlay]\n" +
                $"mount_program = \"{EscapeToml(Path.Combine(bundleBinDir, "fuse-overlayfs"))}\"\n" +
                "ignore_chown_errors = \"true\"\n" +
                Newline;
            File.WriteAllText(containersConfig, containersText, new UTF8Encoding(false));
            File.WriteAllText(storageConfig, storageText, new UTF8Encoding(false));
        }

        return new PodmanLauncher(podmanFull, runtimeDir, containersConfig, storageConfig, bundleBinDir);
    }

    private static Dictionary<string, string> PodmanEnvironment(PodmanLauncher launcher)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["XDG_RUNTIME_DIR"] = launcher.RuntimeDir,
        };
        try
        {
            Directory.CreateDirectory(launcher.RuntimeDir);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(launcher.RuntimeDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        if (launcher.ContainersConfigPath is not null)
        {
            env["CONTAINERS_CONF_OVERRIDE"] = launcher.ContainersConfigPath;
        }

        if (launcher.StorageConfigPath is not null)
        {
            env["CONTAINERS_STORAGE_CONF"] = launcher.StorageConfigPath;
        }

        if (launcher.BundleBinDir is not null)
        {
            env["PATH"] = launcher.BundleBinDir + Path.PathSeparator + (Environment.GetEnvironmentVariable("PATH") ?? string.Empty);
        }

        return env;
    }

    /// <summary>Resolves an explicit container engine from DOCKER → STARDEWMAPI_NX_ENGINE, if set.</summary>
    internal static (string Kind, string Executable)? ResolveConfiguredEngine()
    {
        var configured = Environment.GetEnvironmentVariable("DOCKER");
        if (string.IsNullOrWhiteSpace(configured))
        {
            configured = Environment.GetEnvironmentVariable(EngineEnvironmentVariable);
        }

        if (string.IsNullOrWhiteSpace(configured))
        {
            return null;
        }

        var value = configured.Trim();
        string resolved;
        if (File.Exists(value))
        {
            resolved = value;
        }
        else
        {
            var name = value;
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
            {
                name = Path.GetFileNameWithoutExtension(name);
            }

            resolved = FindExecutableOnPath(name) ?? value;
        }

        var kind = (value + " " + resolved).Contains("podman", StringComparison.OrdinalIgnoreCase) ? "podman" : "docker";
        return (kind, resolved);
    }

    private static async Task<EngineProbe> ProbeEngineAsync(
        string kind,
        string executable,
        CancellationToken ct,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var versionResult = await ProcessRunner.RunAsync(executable, ["--version"], TimeSpan.FromSeconds(8), ct, environment: environment).ConfigureAwait(false);
        if (!versionResult.Started)
        {
            return new EngineProbe(kind, executable, null, false, versionResult.Error ?? "failed to start");
        }

        var version = ProcessRunner.FirstMeaningfulLine(
            versionResult.StandardOutput.Length > 0 ? versionResult.StandardOutput : versionResult.StandardError,
            100);
        if (versionResult.TimedOut)
        {
            return new EngineProbe(kind, executable, version, false, "--version timed out");
        }

        var info = await ProcessRunner.RunAsync(executable, ["info"], TimeSpan.FromSeconds(15), ct, environment: environment).ConfigureAwait(false);
        if (info.Success)
        {
            return new EngineProbe(kind, executable, version, true, null);
        }

        var problem = DescribeFailure(info, $"{kind} info");
        return new EngineProbe(kind, executable, version, false, problem);
    }

    private static async Task<bool> BuildImageAsync(string engineKind, string engineCommand, string? repositoryRoot, TextWriter log, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(repositoryRoot))
        {
            log.WriteLine($"{Prefix}error: cannot build the toolchain image: repository root not found (set {RepoLocator.RepoRootEnvironmentVariable})");
            return false;
        }

        var script = Path.Combine(repositoryRoot, "scripts", "docker", "build_release_sdk_image.sh");
        if (!File.Exists(script))
        {
            log.WriteLine($"{Prefix}error: image build script not found: {script}");
            return false;
        }

        var bash = BuildOrchestrator.ResolveBash();
        if (string.IsNullOrWhiteSpace(bash))
        {
            bash = "bash";
        }

        if (OperatingSystem.IsWindows() &&
            (bash.Equals("bash", StringComparison.OrdinalIgnoreCase) ||
             bash.Contains("System32", StringComparison.OrdinalIgnoreCase) ||
             bash.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase) ||
             !File.Exists(bash)))
        {
            log.WriteLine($"{Prefix}error: Git Bash was not found (the WSL bash.exe stub in System32/WindowsApps is not supported). Install Git for Windows or set STARDEWMAPI_NX_BASH, then re-run 'stardewmapi-nx provision'");
            return false;
        }

        var timeoutSeconds = ReadTimeout(ImageTimeoutEnvironmentVariable, DefaultImageBuildTimeoutSeconds);
        log.WriteLine($"{Prefix}running: DOCKER={engineCommand} {bash} {script}");
        log.WriteLine($"{Prefix}building the toolchain image with {engineKind}; this can take a while (timeout {timeoutSeconds}s)");

        var startInfo = new ProcessStartInfo
        {
            FileName = bash,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = repositoryRoot,
        };
        startInfo.ArgumentList.Add(script);
        startInfo.Environment["DOCKER"] = engineCommand;
        startInfo.Environment["STARDEWMAPI_NX_REPO_ROOT"] = repositoryRoot;
        startInfo.Environment["PATH"] = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                log.WriteLine($"{Prefix}error: failed to start '{bash}' for the toolchain image build");
                return false;
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            log.WriteLine($"{Prefix}error: failed to start the toolchain image build: {ex.Message}");
            return false;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        async Task PumpAsync(StreamReader reader)
        {
            try
            {
                while (true)
                {
                    var line = await reader.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false);
                    if (line is null)
                    {
                        break;
                    }

                    if (line.Length > 0)
                    {
                        log.WriteLine($"  [image] {line}");
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        var stdoutTask = PumpAsync(process.StandardOutput);
        var stderrTask = PumpAsync(process.StandardError);
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
            }

            if (ct.IsCancellationRequested)
            {
                ct.ThrowIfCancellationRequested();
            }

            timedOut = true;
        }

        if (ct.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
        }

        await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
        if (timedOut)
        {
            log.WriteLine($"{Prefix}error: building the toolchain image timed out after {timeoutSeconds}s (bash {script})");
            log.WriteLine($"{Prefix}re-run 'stardewmapi-nx provision' later or raise {ImageTimeoutEnvironmentVariable}");
            return false;
        }

        if (process.ExitCode != 0)
        {
            log.WriteLine($"{Prefix}error: building the toolchain image failed with exit code {process.ExitCode} (bash {script})");
            log.WriteLine($"{Prefix}fix the error shown above, then re-run 'stardewmapi-nx provision'");
            return false;
        }

        log.WriteLine($"{Prefix}toolchain image {BuildOrchestrator.DefaultDockerImage} built");
        return true;
    }

    /// <summary>Points dotnet at a provisioned SDK: DOTNET/DOTNET_ROOT/STARDEWMAPI_NX_DOTNET + PATH.</summary>
    internal static void RegisterDotNet(string executablePath)
    {
        var full = Path.GetFullPath(executablePath);
        var root = Path.GetDirectoryName(full)!;
        Environment.SetEnvironmentVariable("DOTNET_ROOT", root);
        Environment.SetEnvironmentVariable("DOTNET", full);
        Environment.SetEnvironmentVariable(DotNetEnvironmentVariable, full);
        Environment.SetEnvironmentVariable("DOTNET_CLI_TELEMETRY_OPTOUT", "1");
        Environment.SetEnvironmentVariable("DOTNET_NOLOGO", "1");
        Environment.SetEnvironmentVariable("DOTNET_SKIP_FIRST_TIME_EXPERIENCE", "1");
        PrependPath(root);
    }

    /// <summary>Exposes a provisioned Python 3 to the host stage scripts (python3 on PATH + env var).</summary>
    internal static void RegisterPython(string executablePath)
    {
        var full = Path.GetFullPath(executablePath);
        Environment.SetEnvironmentVariable(PythonEnvironmentVariable, full);
        PrependPath(Path.GetDirectoryName(full)!);
    }

    /// <summary>
    /// Exposes a Podman engine to the CLI and stage scripts: writes a <c>docker</c> launcher shim
    /// under <c>&lt;tools&gt;/engine/bin</c> (so <c>scripts/docker/build_release_sdk_image.sh</c> and
    /// the CLI docker-wrapped stages work with Podman), sets <c>DOCKER</c>/<c>STARDEWMAPI_NX_ENGINE</c>
    /// and prepends the tool directories to PATH.
    /// </summary>
    internal static void RegisterPodmanEngine(string podmanPath, string toolsRoot)
    {
        var launcher = PreparePodmanLauncher(podmanPath, toolsRoot);
        var podmanFull = launcher.PodmanPath;
        var podmanDir = Path.GetDirectoryName(podmanFull)!;
        var shimDir = Path.Combine(toolsRoot, "engine", "bin");
        Directory.CreateDirectory(shimDir);
        var shim = Path.Combine(shimDir, "docker");
        var script = new StringBuilder();
        script.Append("#!/bin/sh\n");
        script.Append("# docker-compatible launcher for the rootless Podman engine used by StardewMAPI-nx (generated by provisioning).\n");
        script.Append("if [ -z \"${XDG_RUNTIME_DIR:-}\" ]; then XDG_RUNTIME_DIR=").Append(StageScripts.BashQuote(launcher.RuntimeDir)).Append("; fi\n");
        script.Append("export XDG_RUNTIME_DIR\n");
        script.Append("mkdir -p \"$XDG_RUNTIME_DIR\" 2>/dev/null && chmod 700 \"$XDG_RUNTIME_DIR\" 2>/dev/null\n");
        if (launcher.ContainersConfigPath is not null)
        {
            script.Append("export CONTAINERS_CONF_OVERRIDE=").Append(StageScripts.BashQuote(launcher.ContainersConfigPath)).Append('\n');
        }

        if (launcher.StorageConfigPath is not null)
        {
            script.Append("export CONTAINERS_STORAGE_CONF=").Append(StageScripts.BashQuote(launcher.StorageConfigPath)).Append('\n');
        }

        if (launcher.BundleBinDir is not null)
        {
            script.Append("export PATH=").Append(StageScripts.BashQuote(launcher.BundleBinDir)).Append(":\"$PATH\"\n");
        }

        script.Append("exec ").Append(StageScripts.BashQuote(podmanFull)).Append(" \"$@\"\n");

        var temp = shim + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(temp, script.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                temp,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }

        File.Move(temp, shim, overwrite: true);
        Environment.SetEnvironmentVariable(EngineEnvironmentVariable, podmanFull);
        Environment.SetEnvironmentVariable("DOCKER", shim);
        Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", launcher.RuntimeDir);
        if (launcher.ContainersConfigPath is not null)
        {
            Environment.SetEnvironmentVariable("CONTAINERS_CONF_OVERRIDE", launcher.ContainersConfigPath);
        }

        if (launcher.StorageConfigPath is not null)
        {
            Environment.SetEnvironmentVariable("CONTAINERS_STORAGE_CONF", launcher.StorageConfigPath);
        }

        PrependPath(shimDir);
        if (launcher.BundleBinDir is not null)
        {
            PrependPath(launcher.BundleBinDir);
        }

        if (!string.Equals(podmanDir.TrimEnd(Path.DirectorySeparatorChar), shimDir.TrimEnd(Path.DirectorySeparatorChar), StringComparison.Ordinal))
        {
            PrependPath(podmanDir);
        }
    }

    internal static void PrependPath(string directory)
    {
        var full = Path.GetFullPath(directory);
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var entry in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(entry.TrimEnd(Path.DirectorySeparatorChar), full.TrimEnd(Path.DirectorySeparatorChar), comparison))
            {
                return;
            }
        }

        Environment.SetEnvironmentVariable("PATH", full + Path.PathSeparator + path);
    }

    /// <summary>Finds an executable on PATH (requires an execute bit on Unix); returns the full path or null.</summary>
    internal static string? FindExecutableOnPath(string name, string? pathVariable = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        pathVariable ??= Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var entry in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var directory = entry.Trim('"');
            if (directory.Length == 0)
            {
                continue;
            }

            foreach (var candidateName in ExecutableNames(name))
            {
                string candidate;
                try
                {
                    candidate = Path.GetFullPath(Path.Combine(directory, candidateName));
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }

                if (!File.Exists(candidate))
                {
                    continue;
                }

                if (OperatingSystem.IsWindows())
                {
                    return candidate;
                }

                try
                {
                    var mode = File.GetUnixFileMode(candidate);
                    if ((mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0)
                    {
                        return candidate;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
                {
                }
            }
        }

        return null;

        static IEnumerable<string> ExecutableNames(string fileName)
        {
            if (OperatingSystem.IsWindows() && !fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return [fileName + ".exe", fileName + ".cmd", fileName];
            }

            return [fileName];
        }
    }

    private static string? ProvisionedExecutablePath(string toolsRoot, ProvisionToolKind kind, string platform)
    {
        var archive = ProvisionCatalog.Find(kind, platform);
        if (archive is null)
        {
            return null;
        }

        var installDir = Path.Combine(toolsRoot, archive.InstallDirectoryName);
        var executable = Path.Combine(EffectiveRoot(archive, installDir), archive.ExecutableRelativePath.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(executable) ? executable : null;
    }

    private static void AddCandidate(List<string> candidates, string? candidate)
    {
        if (candidate is null)
        {
            return;
        }

        var full = Path.GetFullPath(candidate);
        if (!candidates.Contains(full, StringComparer.Ordinal))
        {
            candidates.Add(full);
        }
    }

    private static string? ParsePythonVersion(string output)
    {
        var line = ProcessRunner.FirstMeaningfulLine(output, 80);
        const string PrefixText = "Python ";
        if (!line.StartsWith(PrefixText, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var version = line[PrefixText.Length..].Trim();
        var parts = version.Split('.');
        if (parts.Length < 2 || !int.TryParse(parts[0], out var major) || !int.TryParse(parts[1], out var minor))
        {
            return null;
        }

        return major == 3 && minor >= 8 ? version : null;
    }

    private static async Task<(string Algorithm, string Hex)> ComputeChecksumAsync(string path, string algorithm, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, useAsync: true);
        if (string.Equals(algorithm, "sha512", StringComparison.OrdinalIgnoreCase))
        {
            var hash = await SHA512.HashDataAsync(stream, ct).ConfigureAwait(false);
            return ("sha512", Convert.ToHexStringLower(hash));
        }

        var sha256 = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return ("sha256", Convert.ToHexStringLower(sha256));
    }

    private static int ReadTimeout(string variable, int defaultSeconds)
    {
        var raw = Environment.GetEnvironmentVariable(variable);
        return int.TryParse(raw, out var value) && value > 0 ? value : defaultSeconds;
    }

    internal static bool IsTruthy(string? value) =>
        value is not null && (value.Equals("1", StringComparison.Ordinal) ||
                              value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                              value.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                              value.Equals("on", StringComparison.OrdinalIgnoreCase));

    private static bool IsUnder(string path, string root)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var full = Path.GetFullPath(path);
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(fullRoot, comparison);
    }

    private static void WriteLines(TextWriter log, IReadOnlyList<string> lines)
    {
        foreach (var line in lines)
        {
            log.WriteLine(line);
        }
    }

    private static void EnsureExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var mode = File.GetUnixFileMode(path);
            File.SetUnixFileMode(path, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
        }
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

    private static void TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            {
                Directory.Delete(path, recursive: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
