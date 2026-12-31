using System.Text;

namespace StardewMAPI.Nx.Patcher;

/// <summary>
/// Canonicalizes paths for containment/collision checks: resolves junctions/symlinks at every existing path
/// component and expands Windows 8.3 short names so a directory alias cannot disguise an input target.
/// </summary>
internal static class CanonicalPath
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static string Canonicalize(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string root = Path.GetPathRoot(full) ?? string.Empty;
        string remainder = full[root.Length..];
        string current = root;
        foreach (string part in remainder.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            current = ExpandLongPath(current);
            if (Directory.Exists(current) || File.Exists(current))
            {
                try
                {
                    FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
                    FileSystemInfo? target = info.ResolveLinkTarget(returnFinalTarget: true);
                    if (target is not null)
                    {
                        current = ExpandLongPath(Path.GetFullPath(target.FullName));
                    }
                }
                catch (IOException)
                {
                    // Nonexistent/inaccessible link target: keep the lexical component.
                }
                catch (UnauthorizedAccessException)
                {
                    // Inaccessible link target: keep the lexical component.
                }
            }
        }

        return Path.TrimEndingDirectorySeparator(current);
    }

    public static bool AreEqual(string left, string right) =>
        string.Equals(Canonicalize(left), Canonicalize(right), PathComparison);

    public static bool IsStrictlyUnder(string filePath, string directory)
    {
        string canonicalDirectory = Canonicalize(directory);
        string canonicalFile = Canonicalize(filePath);
        StringComparison comparison = PathComparison;
        string prefix = canonicalDirectory + Path.DirectorySeparatorChar;
        return canonicalFile.StartsWith(prefix, comparison);
    }

    public static bool IsStrictlyUnderOrEqual(string candidate, string directory)
    {
        string canonicalDirectory = Canonicalize(directory);
        string canonicalCandidate = Canonicalize(candidate);
        StringComparison comparison = PathComparison;
        if (string.Equals(canonicalCandidate, canonicalDirectory, comparison))
        {
            return true;
        }

        string prefix = canonicalDirectory + Path.DirectorySeparatorChar;
        return canonicalCandidate.StartsWith(prefix, comparison);
    }

    private static string ExpandLongPath(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return path;
        }

        try
        {
            var buffer = new StringBuilder(Math.Max(260, path.Length + 1));
            uint length = GetLongPathNameW(path, buffer, (uint)buffer.Capacity);
            if (length == 0)
            {
                return path;
            }

            if (length >= buffer.Capacity)
            {
                buffer.EnsureCapacity((int)length + 1);
                length = GetLongPathNameW(path, buffer, (uint)buffer.Capacity);
                if (length == 0)
                {
                    return path;
                }
            }

            return buffer.ToString(0, (int)length);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return path;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathNameW(string lpszShortPath, StringBuilder lpszLongPath, uint cchBuffer);
}
