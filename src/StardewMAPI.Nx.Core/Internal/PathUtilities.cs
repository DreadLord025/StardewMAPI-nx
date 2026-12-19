using System.Security;

namespace StardewMAPI.Nx.Core;

/// <summary>
/// Path normalization and case-aware resolution helpers shared by the inspector components.
/// </summary>
internal static class PathUtilities
{
    public static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static StringComparer NameComparer => StringComparer.OrdinalIgnoreCase;

    /// <summary>
    /// Normalizes a user supplied path: trims quotes/whitespace, expands environment variables and
    /// <c>~</c>, normalizes separators for the current platform, and makes the path absolute.
    /// </summary>
    public static bool TryNormalize(string? path, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var text = path.Trim().Trim('"').Trim();
        if (text.Length == 0)
        {
            return false;
        }

        try
        {
            text = Environment.ExpandEnvironmentVariables(text);
        }
        catch (ArgumentException)
        {
            // Leave the text as-is; Path.GetFullPath below will reject truly invalid input.
        }

        if (text == "~" ||
            text.StartsWith("~/", StringComparison.Ordinal) ||
            text.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home))
            {
                text = text.Length == 1 ? home : Path.Combine(home, text[2..]);
            }
        }

        // Normalize both separator styles to the current platform's directory separator.
        if (Path.DirectorySeparatorChar == '\\')
        {
            text = text.Replace('/', '\\');
        }
        else
        {
            text = text.Replace('\\', '/');
        }

        try
        {
            normalized = Path.GetFullPath(text);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
        {
            return false;
        }

        normalized = Path.TrimEndingDirectorySeparator(normalized);
        return true;
    }

    /// <summary>
    /// Resolves a file directly inside <paramref name="directory"/>, using a case-insensitive
    /// fallback on Windows only.
    /// </summary>
    public static string? ResolveFile(string directory, string relativeFile)
    {
        string combined;
        try
        {
            combined = Path.Combine(directory, relativeFile);
        }
        catch (ArgumentException)
        {
            return null;
        }

        if (File.Exists(combined))
        {
            return combined;
        }

        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            var parent = Path.GetDirectoryName(combined);
            if (parent is null || !Directory.Exists(parent))
            {
                return null;
            }

            var fileName = Path.GetFileName(combined);
            foreach (var candidate in Directory.EnumerateFiles(parent))
            {
                if (string.Equals(Path.GetFileName(candidate), fileName, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }

        return null;
    }

    /// <summary>
    /// Resolves a directory directly inside <paramref name="directory"/>, using a case-insensitive
    /// fallback on Windows only.
    /// </summary>
    public static string? ResolveDirectory(string directory, string name)
    {
        string combined;
        try
        {
            combined = Path.Combine(directory, name);
        }
        catch (ArgumentException)
        {
            return null;
        }

        if (Directory.Exists(combined))
        {
            if (!OperatingSystem.IsWindows())
            {
                return combined;
            }

            try
            {
                foreach (var candidate in Directory.EnumerateDirectories(directory))
                {
                    if (string.Equals(Path.GetFileName(candidate), name, StringComparison.OrdinalIgnoreCase))
                    {
                        return candidate;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Fall back to the direct path that already exists.
            }

            return combined;
        }

        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            foreach (var candidate in Directory.EnumerateDirectories(directory))
            {
                if (string.Equals(Path.GetFileName(candidate), name, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }

        return null;
    }

    /// <summary>
    /// Returns true when <paramref name="candidatePath"/> is strictly inside <paramref name="directory"/>.
    /// Both paths are expected to be full paths.
    /// </summary>
    public static bool IsWithinDirectory(string directory, string candidatePath)
    {
        var dir = Path.TrimEndingDirectorySeparator(directory);
        var prefix = dir.EndsWith(Path.DirectorySeparatorChar)
            ? dir
            : dir + Path.DirectorySeparatorChar;

        return candidatePath.Length > prefix.Length &&
               candidatePath.StartsWith(prefix, PathComparison);
    }

    /// <summary>
    /// Resolves a manifest-relative path (e.g. EntryDll) and rejects rooted paths or paths that escape
    /// the mod directory. Returns the full path when it is safe, even if the file does not exist.
    /// </summary>
    public static string? ResolveContainedPath(string directory, string relativePath, out string? error)
    {
        error = null;

        var trimmed = relativePath.Trim();
        if (trimmed.Length == 0)
        {
            error = "Path is empty.";
            return null;
        }

        var normalizedRelative = Path.DirectorySeparatorChar == '\\'
            ? trimmed.Replace('/', '\\')
            : trimmed.Replace('\\', '/');

        var looksLikeWindowsDrivePath = trimmed.Length >= 2 && trimmed[1] == ':' && char.IsAsciiLetter(trimmed[0]);
        if (Path.IsPathRooted(normalizedRelative) ||
            looksLikeWindowsDrivePath ||
            normalizedRelative.StartsWith(Path.DirectorySeparatorChar))
        {
            error = $"Path '{relativePath}' must be relative to the mod directory.";
            return null;
        }

        string baseDir;
        string fullPath;
        try
        {
            baseDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            fullPath = Path.GetFullPath(Path.Combine(baseDir, normalizedRelative));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
        {
            error = $"Path '{relativePath}' is not a valid relative path.";
            return null;
        }

        if (!IsWithinDirectory(baseDir, fullPath))
        {
            error = $"Path '{relativePath}' escapes the mod directory.";
            return null;
        }

        return fullPath;
    }
}
