using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace StardewMAPI.Nx.Gui.Core;

public enum OutputStreamKind
{
    StandardOutput,
    StandardError,
}

public sealed record OutputLine(OutputStreamKind Stream, string Text);

/// <summary>Outcome of one <see cref="BuildProcessRunner.RunAsync"/> call.</summary>
public sealed record BuildProcessResult(int ExitCode, bool Cancelled, bool Started, string? Error, TimeSpan Duration);

/// <summary>
/// Runs the CLI process with live stdout/stderr streaming and kills the whole process tree on
/// cancellation (dotnet -> bash/docker -> stage scripts). Any Docker/Podman container name printed
/// by the CLI (<c>--name &lt;container&gt;</c>) is remembered, and on cancellation the runner removes
/// those containers with the resolved engine so daemon-side containers do not survive a hard kill.
/// The <c>onLine</c> callback may be invoked concurrently from the stdout and stderr pumps.
/// </summary>
public sealed class BuildProcessRunner
{
    private static readonly Regex ContainerNamePattern = new(
        @"(?:^|\s)--name\s+([A-Za-z0-9][A-Za-z0-9_.-]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<BuildProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        IReadOnlyDictionary<string, string>? environment,
        Action<OutputLine> onLine,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(onLine);

        var stopwatch = Stopwatch.StartNew();
        if (cancellationToken.IsCancellationRequested)
        {
            return new BuildProcessResult(-1, Cancelled: true, Started: false, Error: null, stopwatch.Elapsed);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        if (environment is not null)
        {
            foreach (var (key, value) in environment)
            {
                startInfo.Environment[key] = value;
            }
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new BuildProcessResult(-1, Cancelled: false, Started: false, Error: $"Failed to start '{fileName}'.", stopwatch.Elapsed);
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException)
        {
            return new BuildProcessResult(-1, Cancelled: false, Started: false, Error: ex.Message, stopwatch.Elapsed);
        }

        using var registration = cancellationToken.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or ObjectDisposedException)
            {
                // Process exited between the check and the kill.
            }
        });

        var containerNames = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        void OnProcessLine(OutputLine line)
        {
            if (line.Text.Contains("--name", StringComparison.Ordinal))
            {
                var match = ContainerNamePattern.Match(line.Text);
                if (match.Success)
                {
                    containerNames.TryAdd(match.Groups[1].Value, 0);
                }
            }

            onLine(line);
        }

        var stdoutPump = PumpAsync(process.StandardOutput, OutputStreamKind.StandardOutput, OnProcessLine);
        var stderrPump = PumpAsync(process.StandardError, OutputStreamKind.StandardError, OnProcessLine);
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        await Task.WhenAll(stdoutPump, stderrPump).ConfigureAwait(false);
        if (cancellationToken.IsCancellationRequested && !containerNames.IsEmpty)
        {
            RemoveContainers([.. containerNames.Keys], ResolveContainerEngine(environment), environment, onLine);
        }

        stopwatch.Stop();
        return new BuildProcessResult(process.ExitCode, cancellationToken.IsCancellationRequested, Started: true, Error: null, stopwatch.Elapsed);
    }

    /// <summary>Container engine executable: environment overrides (DOCKER → STARDEWMAPI_NX_ENGINE) → process env → "docker".</summary>
    public static string ResolveContainerEngine(IReadOnlyDictionary<string, string>? environment = null)
    {
        foreach (var name in new[] { PreflightChecker.ContainerEngineEnvironmentVariable, PreflightChecker.LegacyContainerEngineEnvironmentVariable })
        {
            if (environment is not null && environment.TryGetValue(name, out var overridden) && !string.IsNullOrWhiteSpace(overridden))
            {
                return overridden.Trim().Trim('"');
            }

            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim().Trim('"');
            }
        }

        return "docker";
    }

    /// <summary>
    /// Stops the containers started by a cancelled CLI run. Runs with its own 15 s timeout (not the
    /// cancelled build token) so <c>docker/podman rm -f</c> can finish after the local tree is killed.
    /// </summary>
    private static void RemoveContainers(
        IReadOnlyList<string> names,
        string engine,
        IReadOnlyDictionary<string, string>? environment,
        Action<OutputLine> onLine)
    {
        if (names.Count == 0)
        {
            return;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            var arguments = new List<string> { "rm", "-f" };
            arguments.AddRange(names);
            ConfigureCommand(startInfo, engine, arguments);
            if (environment is not null)
            {
                foreach (var (key, value) in environment)
                {
                    startInfo.Environment[key] = value;
                }
            }

            using var cleanup = Process.Start(startInfo);
            if (cleanup is null)
            {
                onLine(new OutputLine(OutputStreamKind.StandardError, $"[cancelled] could not start '{engine} rm -f' to remove container(s): {string.Join(", ", names)}"));
                return;
            }

            var stdoutTask = cleanup.StandardOutput.ReadToEndAsync();
            var stderrTask = cleanup.StandardError.ReadToEndAsync();
            if (!cleanup.WaitForExit(15000))
            {
                try
                {
                    cleanup.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                }
            }

            Task.WaitAll([stdoutTask, stderrTask], 2000);
            var output = ($"{stdoutTask.Result}\n{stderrTask.Result}").Trim();
            if (cleanup.HasExited && cleanup.ExitCode == 0)
            {
                onLine(new OutputLine(OutputStreamKind.StandardOutput, $"[cancelled] removed container(s): {string.Join(", ", names)}"));
            }
            else
            {
                var detail = output.Length > 0 ? ": " + output.Replace('\n', ' ').Replace('\r', ' ').Trim() : string.Empty;
                onLine(new OutputLine(OutputStreamKind.StandardError, $"[cancelled] container cleanup for {string.Join(", ", names)} failed{detail}"));
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException or AggregateException)
        {
            onLine(new OutputLine(OutputStreamKind.StandardError, $"[cancelled] container cleanup failed: {ex.Message}"));
        }
    }

    private static void ConfigureCommand(ProcessStartInfo startInfo, string fileName, IReadOnlyList<string> arguments)
    {
        if (OperatingSystem.IsWindows()
            && (fileName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)))
        {
            // Batch wrappers (e.g. a custom docker.cmd shim) must run through cmd.exe.
            // Use a raw command line: ArgumentList would escape the quotes cmd /c needs.
            startInfo.FileName = "cmd.exe";
            var command = new StringBuilder();
            command.Append('"').Append(fileName).Append('"');
            foreach (var argument in arguments)
            {
                var safe = argument.Length > 0 && argument.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or ':' or '/' or '\\');
                command.Append(' ').Append(safe ? argument : "\"" + argument.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"");
            }

            startInfo.Arguments = $"/d /s /c \"{command}\"";
            return;
        }

        startInfo.FileName = fileName;
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
    }

    private static async Task PumpAsync(StreamReader reader, OutputStreamKind stream, Action<OutputLine> onLine)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                try
                {
                    onLine(new OutputLine(stream, line));
                }
                catch (Exception)
                {
                    // A faulty listener must not stop the output pump.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Process was killed while reading; the pipes are closed.
        }
    }
}
