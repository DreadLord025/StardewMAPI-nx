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
        "HOME",
        "USERPROFILE",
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
