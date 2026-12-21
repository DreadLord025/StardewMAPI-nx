using System.Diagnostics;
using System.Text;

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
/// cancellation (dotnet -> bash/docker -> stage scripts). The <c>onLine</c> callback may be
/// invoked concurrently from the stdout and stderr pumps.
/// </summary>
public sealed class BuildProcessRunner
{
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

        var stdoutPump = PumpAsync(process.StandardOutput, OutputStreamKind.StandardOutput, onLine);
        var stderrPump = PumpAsync(process.StandardError, OutputStreamKind.StandardError, onLine);
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        await Task.WhenAll(stdoutPump, stderrPump).ConfigureAwait(false);
        stopwatch.Stop();
        return new BuildProcessResult(process.ExitCode, cancellationToken.IsCancellationRequested, Started: true, Error: null, stopwatch.Elapsed);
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
