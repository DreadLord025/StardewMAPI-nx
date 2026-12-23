namespace StardewMAPI.Nx.Analyzer.Internal;

/// <summary>
/// Builds a deterministic DLL-name index for the mod set that contains an analyzed assembly, so the
/// resolver can find contract assemblies and dependency mods that live in sibling mod folders
/// (SMAPI loads all mods into one runtime, so cross-mod references are valid in a mod set).
/// </summary>
internal static class ModSetAssemblyIndex
{
    private const int MaxRootAscents = 6;
    private const int MaxSiblingManifestDepth = 2;

    public static IReadOnlyDictionary<string, string>? TryBuild(string assemblyPath, out string? rootKey)
    {
        rootKey = null;
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(assemblyPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        var assemblyDirectory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(assemblyDirectory) || !Directory.Exists(assemblyDirectory))
        {
            return null;
        }

        var modFolder = FindModFolder(assemblyDirectory) ?? assemblyDirectory;
        var root = FindModSetRoot(modFolder) ?? modFolder;
        rootKey = root;

        var paths = new List<string>();
        try
        {
            paths.AddRange(Directory.EnumerateFiles(root, "*.dll", SearchOption.AllDirectories));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort: fall back to whatever was enumerated before the failure.
        }

        if (paths.Count == 0)
        {
            return null;
        }

        var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(path => path, StringComparer.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (!string.IsNullOrEmpty(name))
            {
                index.TryAdd(name, path);
            }
        }

        return index;
    }

    private static string? FindModFolder(string assemblyDirectory)
    {
        var current = assemblyDirectory;
        for (var depth = 0; depth < MaxRootAscents && !string.IsNullOrEmpty(current); depth++)
        {
            if (File.Exists(Path.Combine(current, "manifest.json")))
            {
                return current;
            }

            current = Directory.GetParent(current)?.FullName;
        }

        return null;
    }

    private static string? FindModSetRoot(string modFolder)
    {
        var current = modFolder;
        for (var depth = 0; depth < MaxRootAscents; depth++)
        {
            var parent = Directory.GetParent(current)?.FullName;
            if (string.IsNullOrEmpty(parent) || !HasOtherModBranch(parent, current))
            {
                break;
            }

            current = parent;
        }

        return current;
    }

    private static bool HasOtherModBranch(string parent, string currentBranch)
    {
        try
        {
            foreach (var child in Directory.EnumerateDirectories(parent))
            {
                if (string.Equals(
                        Path.TrimEndingDirectorySeparator(Path.GetFullPath(child)),
                        Path.TrimEndingDirectorySeparator(Path.GetFullPath(currentBranch)),
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    continue;
                }

                if (ContainsManifest(child, MaxSiblingManifestDepth))
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return false;
    }

    private static bool ContainsManifest(string directory, int depth)
    {
        if (File.Exists(Path.Combine(directory, "manifest.json")))
        {
            return true;
        }

        if (depth <= 1)
        {
            return false;
        }

        try
        {
            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                var name = Path.GetFileName(child);
                if (name.StartsWith('.'))
                {
                    continue;
                }

                if (ContainsManifest(child, depth - 1))
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return false;
    }
}
