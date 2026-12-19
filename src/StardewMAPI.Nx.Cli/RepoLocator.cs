namespace StardewMAPI.Nx.Cli;

internal static class RepoLocator
{
    public const string RepoRootEnvironmentVariable = "STARDEWMAPI_NX_ROOT";

    public static string? FindRepositoryRoot(string? startDirectory = null)
    {
        var environmentRoot = Environment.GetEnvironmentVariable(RepoRootEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(environmentRoot))
        {
            var candidate = TryGetFullPath(environmentRoot);
            if (candidate is not null && Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        foreach (var start in EnumerateStarts(startDirectory))
        {
            try
            {
                var current = new DirectoryInfo(start);
                while (current is not null)
                {
                    if (Directory.Exists(Path.Combine(current.FullName, "external", "Switch-Smapi")) ||
                        File.Exists(Path.Combine(current.FullName, "StardewMAPI-nx.sln")) ||
                        (File.Exists(Path.Combine(current.FullName, ".gitmodules")) && Directory.Exists(Path.Combine(current.FullName, "src"))))
                    {
                        return current.FullName;
                    }

                    current = current.Parent;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Ignore unreadable start directories and continue searching.
            }
        }

        return null;
    }

    public static string? TryGetFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path.Trim().Trim('"'));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return null;
        }
    }

    private static IEnumerable<string> EnumerateStarts(string? startDirectory)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in new[] { startDirectory, Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            var full = TryGetFullPath(candidate);
            if (full is not null && Directory.Exists(full) && seen.Add(full))
            {
                yield return full;
            }
        }
    }
}
