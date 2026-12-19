namespace StardewMAPI.Nx.Plugins.SwitchSmapi;

/// <summary>Discovers the Switch-SMAPI checkout (submodule path by default).</summary>
public static class SwitchSmapiPaths
{
    public const string DefaultSubmodulePath = "external/Switch-Smapi";
    public const string RootEnvironmentVariable = "STARDEWMAPI_SWITCH_SMAPI_ROOT";

    /// <summary>
    /// Resolve the Switch-SMAPI root from an explicit override, environment,
    /// repository root or by walking up from the working/base directories.
    /// Returns a full path (possibly non-existent for explicit/repository
    /// overrides so callers can report the expected location) or null.
    /// </summary>
    public static string? ResolveRoot(string? explicitRoot, string? repositoryRoot, string? workingDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot))
        {
            return NormalizeDirectory(explicitRoot);
        }

        var environmentRoot = Environment.GetEnvironmentVariable(RootEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(environmentRoot))
        {
            return NormalizeDirectory(environmentRoot);
        }

        if (!string.IsNullOrWhiteSpace(repositoryRoot))
        {
            var normalizedRepository = NormalizeDirectory(repositoryRoot);
            if (IsSwitchSmapiRoot(normalizedRepository))
            {
                return normalizedRepository;
            }

            return Path.GetFullPath(Path.Combine(normalizedRepository, "external", "Switch-Smapi"));
        }

        foreach (var start in EnumerateStartDirectories(workingDirectory))
        {
            var found = FindUpwards(start);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    public static string NormalizeDirectory(string path)
    {
        var trimmed = path.Trim().Trim('"');
        try
        {
            return Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return trimmed;
        }
    }

    private static IEnumerable<string> EnumerateStartDirectories(string? workingDirectory)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in new[] { workingDirectory, Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            string full;
            try
            {
                full = Path.GetFullPath(candidate);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
            {
                continue;
            }

            if (Directory.Exists(full) && seen.Add(full))
            {
                yield return full;
            }
        }
    }

    private static string? FindUpwards(string startDirectory)
    {
        try
        {
            var current = new DirectoryInfo(startDirectory);
            while (current is not null)
            {
                if (IsSwitchSmapiRoot(current.FullName))
                {
                    return Path.GetFullPath(current.FullName);
                }

                var candidate = Path.Combine(current.FullName, "external", "Switch-Smapi");
                if (Directory.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }

                current = current.Parent;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }

        return null;
    }

    private static bool IsSwitchSmapiRoot(string directory) =>
        File.Exists(Path.Combine(directory, "README.md")) &&
        File.Exists(Path.Combine(directory, "src", "managed", "SwitchSMAPI", "SwitchSMAPI.csproj"));
}
