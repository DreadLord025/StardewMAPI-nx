using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Text;

namespace StardewMAPI.Nx.Gui.Core;

/// <summary>Result of a short, synchronous probe command (never used for long build steps).</summary>
public sealed record ProcessProbeResult(bool Started, int ExitCode, string StandardOutput, string StandardError)
{
    public static ProcessProbeResult NotFound { get; } = new(false, -1, string.Empty, string.Empty);
}

/// <summary>
/// Filesystem and short-command probes used by <see cref="PreflightChecker"/>. Injected so the
/// preflight logic can be tested headlessly with a fake probe.
/// </summary>
public interface ISystemProbe
{
    bool IsWindows { get; }

    bool IsMacOS { get; }

    bool FileExists(string path);

    bool DirectoryExists(string path);

    IReadOnlyList<string> GetDirectories(string path);

    IReadOnlyList<string> FindFiles(string directory, string searchPattern, bool recursive);

    /// <summary>
    /// True when <paramref name="path"/> already exists and a probe file can be written/deleted
    /// inside it, or when it does not exist yet but its nearest existing ancestor directory is
    /// writable. Never creates directories (preflight stays read-only).
    /// </summary>
    bool IsWritableDirectory(string path);

    string? ReadAllText(string path);

    byte[]? ReadAllBytes(string path);

    ProcessProbeResult Run(string fileName, IReadOnlyList<string> arguments, int timeoutMs = 8000, CancellationToken cancellationToken = default);
}

/// <summary>Real filesystem/process probe. Commands are short (<c>dotnet --list-runtimes</c>, <c>docker image inspect</c>, ...).</summary>
public sealed class SystemProbe : ISystemProbe
{
    public bool IsWindows => OperatingSystem.IsWindows();

    public bool IsMacOS => OperatingSystem.IsMacOS();

    public bool FileExists(string path)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        }
        catch (Exception ex) when (IsPathException(ex))
        {
            return false;
        }
    }

    public bool DirectoryExists(string path)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);
        }
        catch (Exception ex) when (IsPathException(ex))
        {
            return false;
        }
    }

    public IReadOnlyList<string> GetDirectories(string path)
    {
        try
        {
            return Directory.Exists(path) ? Directory.GetDirectories(path) : [];
        }
        catch (Exception ex) when (IsPathException(ex))
        {
            return [];
        }
    }

    public IReadOnlyList<string> FindFiles(string directory, string searchPattern, bool recursive)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return [];
            }

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = recursive,
                IgnoreInaccessible = true,
                ReturnSpecialDirectories = false,
            };
            return Directory.GetFiles(directory, searchPattern, options);
        }
        catch (Exception ex) when (IsPathException(ex))
        {
            return [];
        }
    }

    public bool IsWritableDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            // Read-only probe: never create the requested directory. If it does not exist yet,
            // verify that the nearest existing ancestor exists and accepts a probe file.
            var full = Path.GetFullPath(path.Trim().Trim('"').Trim());
            var existing = full;
            while (!string.IsNullOrEmpty(existing) && !Directory.Exists(existing))
            {
                if (File.Exists(existing))
                {
                    return false;
                }

                existing = Path.GetDirectoryName(existing);
            }

            if (string.IsNullOrEmpty(existing) || !Directory.Exists(existing))
            {
                return false;
            }

            var probeFile = Path.Combine(existing, ".stardewmapi-nx-write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probeFile, string.Empty);
            File.Delete(probeFile);
            return true;
        }
        catch (Exception ex) when (IsPathException(ex))
        {
            return false;
        }
    }

    public string? ReadAllText(string path)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (IsPathException(ex))
        {
            return null;
        }
    }

    public byte[]? ReadAllBytes(string path)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch (Exception ex) when (IsPathException(ex))
        {
            return null;
        }
    }

    public ProcessProbeResult Run(string fileName, IReadOnlyList<string> arguments, int timeoutMs = 8000, CancellationToken cancellationToken = default)
    {
        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return ProcessProbeResult.NotFound;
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

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return ProcessProbeResult.NotFound;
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
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or ObjectDisposedException)
                {
                    // Process already gone.
                }
            });

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            var exited = process.WaitForExit(timeoutMs);
            if (!exited || cancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or ObjectDisposedException)
                {
                    // Process already gone.
                }

                process.WaitForExit(2000);
            }

            try
            {
                Task.WaitAll([stdoutTask, stderrTask], 2000);
            }
            catch (AggregateException)
            {
                // Output pumps faulted after the process was killed; report what completed.
            }

            var stdout = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : string.Empty;
            var stderr = stderrTask.IsCompletedSuccessfully ? stderrTask.Result : string.Empty;
            var exitCode = exited && process.HasExited ? process.ExitCode : -1;
            return new ProcessProbeResult(true, exitCode, stdout, stderr);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            return new ProcessProbeResult(false, -1, string.Empty, ex.Message);
        }
    }

    private static bool IsPathException(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException or SecurityException;
}
