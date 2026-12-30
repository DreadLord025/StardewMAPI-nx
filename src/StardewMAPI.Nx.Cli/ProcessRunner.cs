using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace StardewMAPI.Nx.Cli;

internal sealed record ProcessResult
{
    public bool Started { get; init; }

    public bool TimedOut { get; init; }

    public int ExitCode { get; init; }

    public string StandardOutput { get; init; } = string.Empty;

    public string StandardError { get; init; } = string.Empty;

    public string? Error { get; init; }

    public bool Success => Started && !TimedOut && ExitCode == 0;
}

internal static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken ct = default,
        string? workingDirectory = null,
        Encoding? outputEncoding = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // Give children a valid (empty) stdin: GUI-spawned CLIs have no console stdin,
            // and MSYS2/Git-Bash coreutils fail with "Bad file descriptor" otherwise.
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        if (outputEncoding is not null)
        {
            startInfo.StandardOutputEncoding = outputEncoding;
            startInfo.StandardErrorEncoding = outputEncoding;
        }

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (environment is not null)
        {
            foreach (var pair in environment)
            {
                startInfo.Environment[pair.Key] = pair.Value;
            }
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
            try
            {
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // child exited immediately; ignore
            }
        }
        catch (Win32Exception ex)
        {
            return new ProcessResult { Started = false, Error = ex.Message };
        }
        catch (InvalidOperationException ex)
        {
            return new ProcessResult { Started = false, Error = ex.Message };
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
        catch (OperationCanceledException)
        {
            if (ct.IsCancellationRequested)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        using var killWait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        try
                        {
                            await process.WaitForExitAsync(killWait.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                        }
                    }
                }
                catch (InvalidOperationException)
                {
                }
                catch (Win32Exception)
                {
                }
                catch (NotSupportedException)
                {
                }

                ct.ThrowIfCancellationRequested();
            }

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

        var stdout = await ReadSafelyAsync(stdoutTask).ConfigureAwait(false);
        var stderr = await ReadSafelyAsync(stderrTask).ConfigureAwait(false);

        return new ProcessResult
        {
            Started = true,
            TimedOut = timedOut,
            ExitCode = timedOut ? -1 : process.ExitCode,
            StandardOutput = stdout,
            StandardError = stderr,
        };
    }

    public static string FirstMeaningfulLine(string? text, int maxLength = 120)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var cleaned = text.Replace("\0", string.Empty, StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal);
        foreach (var rawLine in cleaned.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.Length > maxLength)
            {
                line = line[..(maxLength - 1)] + "\u2026";
            }

            return line;
        }

        return string.Empty;
    }

    private static async Task<string> ReadSafelyAsync(Task<string> readTask)
    {
        try
        {
            return await readTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return string.Empty;
        }
        catch (ObjectDisposedException)
        {
            return string.Empty;
        }
        catch (InvalidOperationException)
        {
            return string.Empty;
        }
    }
}
