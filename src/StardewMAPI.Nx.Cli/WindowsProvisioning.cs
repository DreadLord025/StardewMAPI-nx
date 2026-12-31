using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace StardewMAPI.Nx.Cli;

/// <summary>
/// Windows side of automatic tool provisioning: portable .NET SDK 11 zip and portable Python
/// (python-build-standalone) into <c>%LOCALAPPDATA%\StardewMAPI-nx\tools</c>, plus Docker Desktop
/// (official installer downloaded to the per-user downloads dir and installed silently when the
/// process has administrator rights) and the toolchain image when Docker is reachable.
/// </summary>
internal static partial class ToolProvisioner
{
    public const string DockerDesktopTimeoutEnvironmentVariable = "STARDEWMAPI_NX_PROVISION_DOCKER_TIMEOUT_SEC";

    public const int DefaultDockerInstallTimeoutSeconds = 1800;

    /// <summary>Arguments for the Docker Desktop installer's silent, non-interactive install.</summary>
    public static IReadOnlyList<string> DockerDesktopInstallArguments { get; } = ["install", "--quiet", "--accept-license"];

    /// <summary>Extracts a pinned tool archive according to its container format.</summary>
    internal static void ExtractProvisionArchive(ProvisionToolArchive archive, string archivePath, string extractRoot)
    {
        if (archive.Format == ProvisionArchiveFormat.Zip)
        {
            // ZipFile.ExtractToDirectory rejects entries that would escape extractRoot.
            ZipFile.ExtractToDirectory(archivePath, extractRoot, overwriteFiles: true);
            return;
        }

        SafeTarExtractor.ExtractTarGz(archivePath, extractRoot);
    }

    /// <summary>Windows provisioning entry point (probe, plan, execute or dry-run).</summary>
    public static async Task<ProvisionOutcome> RunWindowsAsync(
        string? repositoryRoot,
        bool dryRun,
        bool needContainer,
        TextWriter log,
        CancellationToken ct,
        IProvisionDownloader? downloader = null)
    {
        ArgumentNullException.ThrowIfNull(log);
        var toolsRoot = UserDataPaths.ResolveToolsRoot();
        var downloadsRoot = UserDataPaths.ResolveDownloadsRoot();
        var probe = await ProbeWindowsAsync(toolsRoot, downloadsRoot, needContainer, ct).ConfigureAwait(false);
        var plan = ProvisionPlanner.CreatePlan(probe, BuildOrchestrator.DefaultDockerImage);
        if (dryRun)
        {
            WriteLines(log, plan.LogLines);
            log.WriteLine(plan.HasWork
                ? $"{Prefix}dry-run: no downloads, installs or image builds were performed."
                : $"{Prefix}dry-run: nothing to do; all required tools are present.");
            return new ProvisionOutcome(0);
        }

        return await ExecuteWindowsPlanAsync(plan, probe, repositoryRoot, toolsRoot, log, ct, downloader).ConfigureAwait(false);
    }

    /// <summary>Probes bash (Git Bash), dotnet, Python, Docker Desktop and the toolchain image on Windows.</summary>
    internal static async Task<ProvisionProbe> ProbeWindowsAsync(string toolsRoot, string downloadsRoot, bool needContainer, CancellationToken ct)
    {
        var platform = ProvisionCatalog.CurrentPlatform();
        // Use the same Git Bash resolution rules as the build stages: reject the WSL launcher
        // stubs in System32/WindowsApps instead of reporting any "bash.exe" as usable.
        var resolvedBash = BuildOrchestrator.ResolveBash();
        var bash = !string.IsNullOrWhiteSpace(resolvedBash) &&
                   !resolvedBash.Equals("bash", StringComparison.OrdinalIgnoreCase) &&
                   !resolvedBash.Contains("System32", StringComparison.OrdinalIgnoreCase) &&
                   !resolvedBash.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase) &&
                   File.Exists(resolvedBash);

        string? dotNetExecutable = null;
        string? dotNetVersion = null;
        var dotNetCandidates = new List<string>();
        AddCandidate(dotNetCandidates, ProvisionedExecutablePath(toolsRoot, ProvisionToolKind.DotNet, platform));
        AddCandidate(dotNetCandidates, FindExecutableOnPath("dotnet"));
        AddCandidate(dotNetCandidates, ExistingFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe")));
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
        AddCandidate(pythonCandidates, FindExecutableOnPath("python"));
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
                engine = await ProbeEngineAsync(configured.Kind, configured.Executable, ct).ConfigureAwait(false);
            }
            else
            {
            var docker = FindWindowsDockerExecutable();
            if (docker is not null)
            {
                engine = await ProbeEngineAsync("docker", docker, ct).ConfigureAwait(false);
            }

            if (engine is null || !engine.DaemonReady)
            {
                var podman = FindExecutableOnPath("podman");
                if (podman is not null)
                {
                    var podmanProbe = await ProbeEngineAsync("podman", podman, ct).ConfigureAwait(false);
                    if (engine is null || podmanProbe.DaemonReady)
                    {
                        engine = podmanProbe;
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
                        ct).ConfigureAwait(false);
                    imagePresent = inspect.Success;
                }
            }
        }

        return new ProvisionProbe
        {
            Platform = platform,
            ToolsRoot = toolsRoot,
            DownloadsRoot = downloadsRoot,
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
            AllowPortableEngine = false,
        };
    }

    /// <summary>Executes a plan produced by <see cref="ProvisionPlanner"/> on Windows.</summary>
    internal static async Task<ProvisionOutcome> ExecuteWindowsPlanAsync(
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

        if (probe.DotNetExecutable is not null && IsUnder(probe.DotNetExecutable, toolsRoot) && IsDotNetSdk11(probe.DotNetVersion))
        {
            RegisterDotNet(probe.DotNetExecutable);
        }

        if (probe.PythonExecutable is not null && IsUnder(probe.PythonExecutable, toolsRoot))
        {
            RegisterPython(probe.PythonExecutable);
        }

        var engineReady = !string.IsNullOrWhiteSpace(probe.EngineKind) && probe.EngineDaemonReady && !string.IsNullOrWhiteSpace(probe.EngineExecutable);
        var engineKind = engineReady ? probe.EngineKind! : "docker";
        var dockerExecutable = engineReady ? probe.EngineExecutable : FindWindowsDockerExecutable();

        // Podman-only Windows hosts: hand the configured engine to the following CLI stages
        // (BuildOrchestrator.ResolveContainerEngine reads DOCKER / STARDEWMAPI_NX_ENGINE).
        if (engineReady && !string.IsNullOrWhiteSpace(dockerExecutable) &&
            string.Equals(engineKind, "podman", StringComparison.OrdinalIgnoreCase))
        {
            Environment.SetEnvironmentVariable("DOCKER", dockerExecutable);
            Environment.SetEnvironmentVariable(EngineEnvironmentVariable, dockerExecutable);
            var podmanDirectory = Path.GetDirectoryName(dockerExecutable);
            if (!string.IsNullOrWhiteSpace(podmanDirectory))
            {
                PrependPath(podmanDirectory);
            }
        }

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
                        break;
                    }

                    if (step.ToolId == "dotnet")
                    {
                        var executable = Path.Combine(effectiveRoot, "dotnet.exe");
                        RegisterDotNet(executable);
                        log.WriteLine($"{Prefix}configured: dotnet -> {executable}");
                    }
                    else if (step.ToolId == "python")
                    {
                        var executable = Path.Combine(effectiveRoot, "python.exe");
                        EnsurePython3Alias(effectiveRoot);
                        RegisterPython(executable);
                        log.WriteLine($"{Prefix}configured: python -> {executable}");
                    }

                    break;
                }

                case ProvisionStepKind.InstallDockerDesktop:
                {
                    WriteLines(log, step.LogLines);
                    var installerPath = await DownloadDockerDesktopInstallerAsync(step, downloader, log, ct).ConfigureAwait(false);
                    if (installerPath is null || !await RunDockerDesktopInstallerAsync(installerPath, log, ct).ConfigureAwait(false))
                    {
                        WriteLines(log, step.FallbackLogLines);
                        engineReady = false;
                        exitCode = exitCode == 0 ? 3 : exitCode;
                        break;
                    }

                    dockerExecutable = FindWindowsDockerExecutable();
                    if (dockerExecutable is null)
                    {
                        log.WriteLine($"{Prefix}Docker Desktop is installed, but docker.exe is not on PATH yet; start Docker Desktop (and sign out/in if it asks), then re-run 'stardewmapi-nx provision'");
                        engineReady = false;
                        exitCode = exitCode == 0 ? 3 : exitCode;
                        break;
                    }

                    var engineProbe = await ProbeEngineAsync("docker", dockerExecutable, ct).ConfigureAwait(false);
                    if (engineProbe.DaemonReady)
                    {
                        engineReady = true;
                        log.WriteLine($"{Prefix}configured: container engine -> Docker ({dockerExecutable})");
                    }
                    else
                    {
                        log.WriteLine($"{Prefix}Docker Desktop is installed at {Path.GetDirectoryName(dockerExecutable)} but the daemon is not running yet: start Docker Desktop and re-run 'stardewmapi-nx provision'");
                        engineReady = false;
                        exitCode = exitCode == 0 ? 3 : exitCode;
                    }

                    break;
                }

                case ProvisionStepKind.BuildImage:
                {
                    WriteLines(log, step.LogLines);
                    if (!engineReady || string.IsNullOrWhiteSpace(dockerExecutable))
                    {
                        log.WriteLine($"{Prefix}skipped: building the toolchain image needs a working container engine (see above)");
                        exitCode = exitCode == 0 ? 3 : exitCode;
                        break;
                    }

                    var built = await BuildImageAsync(engineKind, dockerExecutable, repositoryRoot, log, ct).ConfigureAwait(false);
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
    /// Downloads the Docker Desktop installer into the per-user downloads dir (or reuses an existing
    /// complete download) and logs its size and SHA-256. Returns the installer path or null.
    /// </summary>
    internal static async Task<string?> DownloadDockerDesktopInstallerAsync(
        ProvisionStep step,
        IProvisionDownloader downloader,
        TextWriter log,
        CancellationToken ct)
    {
        var downloadsDir = step.InstallDir ?? throw new InvalidOperationException("Docker Desktop step has no downloads dir.");
        Directory.CreateDirectory(downloadsDir);
        var installerPath = Path.Combine(downloadsDir, ProvisionCatalog.DockerDesktopWindowsInstallerFileName);
        if (File.Exists(installerPath) && new FileInfo(installerPath).Length > 0)
        {
            log.WriteLine($"{Prefix}using existing installer: {installerPath} (delete it to force a fresh download)");
            await LogFileSha256Async(installerPath, log, ct).ConfigureAwait(false);
            return installerPath;
        }

        var timeoutSeconds = ReadTimeout(DockerDesktopTimeoutEnvironmentVariable, DefaultDockerInstallTimeoutSeconds);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var tempDownload = installerPath + ".part-" + Guid.NewGuid().ToString("N");
        var promoted = false;
        try
        {
            log.WriteLine($"{Prefix}downloading: {ProvisionCatalog.DockerDesktopWindowsInstaller}");
            log.WriteLine($"{Prefix}save to: {installerPath} (delete it to force a fresh download)");
            var lastPercent = -10L;
            var nextUnboundedReport = 0L;
            await DownloadWithRetriesAsync(
                downloader,
                new Uri(ProvisionCatalog.DockerDesktopWindowsInstaller),
                tempDownload,
                "Docker Desktop",
                log,
                (received, total) =>
                {
                    if (total is > 0)
                    {
                        var percent = received * 100 / total.Value;
                        if (percent >= lastPercent + 10)
                        {
                            lastPercent = percent;
                            log.WriteLine($"{Prefix}downloading Docker Desktop: {percent}% ({received / (1024.0 * 1024.0):F1} / {total.Value / (1024.0 * 1024.0):F1} MB)");
                        }
                    }
                    else if (received >= nextUnboundedReport)
                    {
                        nextUnboundedReport = received + (32 * 1024 * 1024);
                        log.WriteLine($"{Prefix}downloading Docker Desktop: {received / (1024.0 * 1024.0):F1} MB");
                    }
                },
                timeoutCts.Token).ConfigureAwait(false);
            File.Move(tempDownload, installerPath, overwrite: true);
            promoted = true;
            log.WriteLine($"{Prefix}downloaded: {installerPath} ({new FileInfo(installerPath).Length} bytes)");
            await LogFileSha256Async(installerPath, log, ct).ConfigureAwait(false);
            return installerPath;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            log.WriteLine($"{Prefix}error: downloading Docker Desktop timed out after {timeoutSeconds}s ({ProvisionCatalog.DockerDesktopWindowsInstaller})");
            log.WriteLine($"{Prefix}check your network connection/proxy and re-run");
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            log.WriteLine($"{Prefix}error: downloading Docker Desktop failed: {ex.Message} ({ProvisionCatalog.DockerDesktopWindowsInstaller})");
            return null;
        }
        finally
        {
            if (!promoted)
            {
                TryDeleteFile(tempDownload);
            }
        }
    }

    private static async Task LogFileSha256Async(string path, TextWriter log, CancellationToken ct)
    {
        var (algorithm, hash) = await ComputeChecksumAsync(path, "sha256", ct).ConfigureAwait(false);
        log.WriteLine($"{Prefix}{Path.GetFileName(path)}: {algorithm} {hash} ({new FileInfo(path).Length} bytes)");
    }

    /// <summary>
    /// Runs <c>Docker Desktop Installer.exe install --quiet --accept-license</c>. Without
    /// administrator rights the installer fails; the caller then logs manual instructions.
    /// </summary>
    internal static async Task<bool> RunDockerDesktopInstallerAsync(string installerPath, TextWriter log, CancellationToken ct)
    {
        // Authenticate the executable before running it: an unverified/stale cached installer must
        // never be executed with the user's (possibly elevated) privileges.
        var signatureProblem = await VerifyAuthenticodeAsync(installerPath, ct).ConfigureAwait(false);
        if (signatureProblem is not null)
        {
            log.WriteLine($"{Prefix}error: Docker Desktop installer failed signature verification: {signatureProblem}");
            log.WriteLine($"{Prefix}the unverified file was not executed: {installerPath}");
            log.WriteLine($"{Prefix}delete it to re-download, or install Docker Desktop manually from https://www.docker.com/products/docker-desktop/");
            TryDeleteFile(installerPath);
            return false;
        }

        var timeoutSeconds = ReadTimeout(DockerDesktopTimeoutEnvironmentVariable, DefaultDockerInstallTimeoutSeconds);
        log.WriteLine($"{Prefix}running: \"{installerPath}\" {string.Join(' ', DockerDesktopInstallArguments)}");
        log.WriteLine($"{Prefix}installing Docker Desktop silently (needs administrator rights; timeout {timeoutSeconds}s)");

        var startInfo = new ProcessStartInfo
        {
            FileName = installerPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in DockerDesktopInstallArguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                log.WriteLine($"{Prefix}error: Docker Desktop installer did not start ({installerPath})");
                return false;
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException)
        {
            // ERROR_ELEVATION_REQUIRED (740) / ERROR_ACCESS_DENIED (5) surface here when not elevated.
            log.WriteLine($"{Prefix}error: Docker Desktop installer could not be started without administrator rights or is blocked: {ex.Message}");
            return false;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        async Task PumpAsync(StreamReader reader)
        {
            try
            {
                while (await reader.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false) is { } line)
                {
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        log.WriteLine($"{Prefix}  [docker-install] {line}");
                    }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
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

            ct.ThrowIfCancellationRequested();
        }

        await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
        if (timedOut)
        {
            log.WriteLine($"{Prefix}error: installing Docker Desktop timed out after {timeoutSeconds}s");
            return false;
        }

        if (process.ExitCode != 0)
        {
            log.WriteLine($"{Prefix}error: Docker Desktop installer exited with code {process.ExitCode} (silent install needs administrator rights)");
            return false;
        }

        log.WriteLine($"{Prefix}installed: Docker Desktop (installer exit code 0)");
        return true;
    }

    private static async Task<string?> VerifyAuthenticodeAsync(string path, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path))
        {
            return OperatingSystem.IsWindows() ? "file not found" : null;
        }

        // Query PowerShell's Authenticode verifier (no extra dependencies; works on Windows PowerShell 5.1+).
        var script = "$s = Get-AuthenticodeSignature -LiteralPath $env:STARDEWMAPI_NX_VERIFY_FILE; " +
                     "if ($s.Status -eq 'Valid') { $s.SignerCertificate.Subject } else { 'INVALID:' + $s.Status }";
        var result = await ProcessRunner.RunAsync(
            "powershell.exe",
            ["-NoProfile", "-NonInteractive", "-Command", script],
            TimeSpan.FromSeconds(30),
            ct,
            environment: new Dictionary<string, string> { ["STARDEWMAPI_NX_VERIFY_FILE"] = path }).ConfigureAwait(false);
        if (!result.Started || result.TimedOut || result.ExitCode != 0)
        {
            return $"Authenticode check could not run ({ProcessRunner.FirstMeaningfulLine(result.StandardError.Length > 0 ? result.StandardError : result.Error ?? "exit " + result.ExitCode, 160)})";
        }

        var output = ProcessRunner.FirstMeaningfulLine(result.StandardOutput.Length > 0 ? result.StandardOutput : result.StandardError, 300);
        if (output.StartsWith("INVALID:", StringComparison.OrdinalIgnoreCase))
        {
            return output;
        }

        if (output.IndexOf("Docker", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return $"unexpected signer '{output}' (expected Docker Inc.)";
        }

        return null;
    }

    private static string? FindWindowsDockerExecutable()
    {
        var onPath = FindExecutableOnPath("docker");
        if (onPath is not null)
        {
            return onPath;
        }

        return ExistingFile(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Docker",
            "Docker",
            "resources",
            "bin",
            "docker.exe"));
    }

    private static string? ExistingFile(string path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? path : null;

    /// <summary>
    /// Stage scripts call <c>python3</c>; the Windows portable Python only ships <c>python.exe</c>,
    /// so a <c>python3.exe</c> copy is placed next to it.
    /// </summary>
    private static void EnsurePython3Alias(string pythonRoot)
    {
        var python = Path.Combine(pythonRoot, "python.exe");
        var python3 = Path.Combine(pythonRoot, "python3.exe");
        if (File.Exists(python) && !File.Exists(python3))
        {
            File.Copy(python, python3);
        }
    }
}
