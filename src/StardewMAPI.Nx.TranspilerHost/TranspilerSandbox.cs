namespace StardewMAPI.Nx.TranspilerHost;

/// <summary>
/// Best-effort process hardening for the worker that executes untrusted mod transpiler code: removes
/// non-essential environment variables (tokens/secrets) and moves into an isolated temporary working directory.
/// This does not replace OS sandboxing, but keeps common host secrets out of reach of mod code.
/// </summary>
internal static class TranspilerSandbox
{
    private static readonly HashSet<string> AllowedEnvironmentVariables = new(StringComparer.OrdinalIgnoreCase)
    {
        "PATH",
        "SystemRoot",
        "WINDIR",
        "COMSPEC",
        "TEMP",
        "TMP",
        "TMPDIR",
        "DOTNET_ROOT",
        "DOTNET_ROOT_X64",
        "DOTNET_ROOT_X86",
        "DOTNET_ROOT_ARM64",
        "DOTNET_SYSTEM_GLOBALIZATION_INVARIANT",
        "DOTNET_SYSTEM_GLOBALIZATION_APPLOCALICU",
        "LANG",
        "LC_ALL",
        "LC_CTYPE",
    };

    /// <summary>Environment variable marking the child process already restarted with a scrubbed environment.</summary>
    internal const string CleanEnvironmentMarker = "STARDEWMAPI_NX_TRANSPILER_CLEAN_ENV";

    /// <summary>
    /// Re-launch the worker with a minimal environment built from scratch (ProcessStartInfo.Environment.Clear()).
    /// On Linux, unsetenv after process start does not scrub the original stack environment block exposed by
    /// /proc/self/environ, so clearing the environment before exec is the only way to hide startup secrets.
    /// Returns <c>null</c> when this process was already re-executed (or re-exec is not possible), meaning the
    /// caller should continue in-process after <see cref="Harden"/>.
    /// </summary>
    internal static int? TryReexecWithCleanEnvironment(string[] args)
    {
        if (string.Equals(Environment.GetEnvironmentVariable(CleanEnvironmentMarker), "1", StringComparison.Ordinal))
            return null;

        string? processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath))
            return null;

        var startInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = processPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.Environment.Clear();

        // Keep only the runtime/toolchain bootstrap variables; never HOME/USERPROFILE or arbitrary secrets.
        foreach (string name in AllowedEnvironmentVariables)
        {
            string? value = Environment.GetEnvironmentVariable(name);
            if (value is not null)
                startInfo.Environment[name] = value;
        }

        // Give the child an empty HOME so mod code probing ~/.ssh, ~/.aws, etc. does not resolve the host home.
        string? scratchHome = null;
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                scratchHome = Path.Combine(Path.GetTempPath(), "stardewmapi-transpiler-home-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(scratchHome);
                startInfo.Environment["HOME"] = scratchHome;
                startInfo.Environment["XDG_CONFIG_HOME"] = scratchHome;
                startInfo.Environment["XDG_DATA_HOME"] = scratchHome;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                scratchHome = null;
            }
        }

        startInfo.Environment[CleanEnvironmentMarker] = "1";

        string executableName = Path.GetFileNameWithoutExtension(processPath);
        if (string.Equals(executableName, "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            string assemblyPath = typeof(TranspilerSandbox).Assembly.Location;
            if (!string.IsNullOrWhiteSpace(assemblyPath))
                startInfo.ArgumentList.Add(assemblyPath);
        }

        foreach (string arg in args)
            startInfo.ArgumentList.Add(arg);

        try
        {
            using var process = new System.Diagnostics.Process { StartInfo = startInfo };
            if (!process.Start())
                return null;
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not null) Console.Out.WriteLine(e.Data);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null) Console.Error.WriteLine(e.Data);
            };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or NotSupportedException)
        {
            return null;
        }
        finally
        {
            if (scratchHome is not null)
            {
                try { Directory.Delete(scratchHome, recursive: true); } catch { /* best effort */ }
            }
        }
    }

    internal static void Harden()
    {
        ScrubEnvironment();
        EnterIsolatedWorkingDirectory();
    }

    internal static void ScrubEnvironment()
    {
        try
        {
            var names = new List<string>();
            foreach (object key in Environment.GetEnvironmentVariables().Keys)
            {
                if (key is string name && !AllowedEnvironmentVariables.Contains(name))
                    names.Add(name);
            }

            foreach (string name in names)
            {
                try
                {
                    Environment.SetEnvironmentVariable(name, null);
                }
                catch (Exception ex) when (ex is ArgumentException or System.Security.SecurityException or PlatformNotSupportedException)
                {
                    // Best effort: one unremovable variable must not abort the job.
                }
            }
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or System.Security.SecurityException)
        {
            // Environment enumeration is not supported on this platform; keep running.
        }
    }

    private static void EnterIsolatedWorkingDirectory()
    {
        try
        {
            string directory = Path.Combine(Path.GetTempPath(), "stardewmapi-transpiler-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            Directory.SetCurrentDirectory(directory);
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                try
                {
                    Directory.SetCurrentDirectory(Path.GetTempPath());
                    Directory.Delete(directory, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    // Best-effort temp cleanup.
                }
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Keep the worker's original working directory if an isolated temp directory cannot be created.
        }
    }
}
