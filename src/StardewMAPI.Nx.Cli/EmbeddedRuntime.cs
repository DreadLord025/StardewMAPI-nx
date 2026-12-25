using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace StardewMAPI.Nx.Cli;

/// <summary>
/// Extracts and caches the release payload zip embedded into a published single-file exe
/// (<c>StardewMAPI.Nx.release-payload.zip</c>). Mirrors
/// <c>StardewMAPI.Nx.Gui.Core.EmbeddedRuntime</c> (the CLI targets plain net11.0 and does not
/// reference the GUI projects). Cache layout: <c>&lt;cacheRoot&gt;/&lt;first 12 hex chars of the
/// payload SHA-256&gt;</c>. Extraction goes to a temp sibling directory, writes the
/// <c>.extracted</c> marker and is promoted with a directory rename, so an interrupted run never
/// leaves a half-extracted runtime behind.
/// </summary>
internal static class EmbeddedRuntime
{
    public const string PayloadResourceName = "StardewMAPI.Nx.release-payload.zip";

    public const string MarkerFileName = ".extracted";

    /// <summary>True when <paramref name="assembly"/> carries the embedded release payload.</summary>
    public static bool HasPayload(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return FindPayloadResourceName(assembly) is not null;
    }

    /// <summary>Returns <see cref="PayloadResourceName"/> when the assembly embeds the payload; otherwise null.</summary>
    public static string? FindPayloadResourceName(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return assembly.GetManifestResourceInfo(PayloadResourceName) is not null ? PayloadResourceName : null;
    }

    /// <summary>Opens the embedded payload stream, or null when this build has no embedded payload.</summary>
    public static Stream? OpenPayload(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return assembly.GetManifestResourceStream(PayloadResourceName);
    }

    /// <summary>
    /// Ensures the payload is extracted under <paramref name="cacheRoot"/> and returns the
    /// extracted directory. Reuses an existing complete extraction (same payload hash and marker
    /// file present). Throws <see cref="InvalidDataException"/> when a zip entry would escape the
    /// target directory.
    /// </summary>
    public static string EnsureExtracted(Stream? payload, string cacheRoot, Action<string>? log)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRoot);

        using var buffered = new MemoryStream();
        payload.CopyTo(buffered);
        if (buffered.Length == 0)
        {
            throw new InvalidDataException("Embedded runtime payload is empty.");
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(buffered.GetBuffer().AsSpan(0, (int)buffered.Length)));
        buffered.Position = 0;
        var root = Path.GetFullPath(cacheRoot);
        var target = Path.Combine(root, hash[..12]);
        var marker = Path.Combine(target, MarkerFileName);
        if (File.Exists(marker))
        {
            log?.Invoke($"runtime: reusing extracted payload {target}");
            return target;
        }

        log?.Invoke($"runtime: extracting embedded payload ({buffered.Length / (1024 * 1024)} MB) to {target} ...");
        Directory.CreateDirectory(root);
        var temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(temp);
        try
        {
            using (var archive = new ZipArchive(buffered, ZipArchiveMode.Read, leaveOpen: false))
            {
                ExtractSafe(archive, temp);
            }

            File.WriteAllText(Path.Combine(temp, MarkerFileName), hash + "\n");

            // A previous run may have died after creating the target directory but before the
            // rename; only a directory with the marker file counts as a complete extraction.
            if (Directory.Exists(target) && !File.Exists(marker))
            {
                Directory.Delete(target, recursive: true);
            }

            try
            {
                Directory.Move(temp, target);
            }
            catch (IOException) when (File.Exists(marker))
            {
                // Another instance finished the same extraction concurrently.
                TryDeleteDirectory(temp);
                log?.Invoke($"runtime: reusing extracted payload {target}");
                return target;
            }

            log?.Invoke($"runtime: extracted payload to {target}");
            return target;
        }
        catch
        {
            TryDeleteDirectory(temp);
            throw;
        }
    }

    private static void ExtractSafe(ZipArchive archive, string tempRoot)
    {
        var root = Path.GetFullPath(tempRoot);
        var rootWithSeparator = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var entry in archive.Entries)
        {
            // Zip entries always use '/', but treat '\' as a separator too so Windows-style
            // traversal names are rejected on every platform.
            var name = entry.FullName.Replace('\\', '/');
            if (name.Length == 0)
            {
                continue;
            }

            var isDirectory = name.EndsWith('/');
            var relative = name.Replace('/', Path.DirectorySeparatorChar);
            string destination;
            try
            {
                destination = Path.GetFullPath(Path.Combine(root, relative));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new InvalidDataException($"Unsafe zip entry path: '{entry.FullName}'.", ex);
            }

            if (Path.IsPathRooted(relative) || !destination.StartsWith(rootWithSeparator, comparison))
            {
                throw new InvalidDataException($"Unsafe zip entry path (escapes the target directory): '{entry.FullName}'.");
            }

            if (isDirectory)
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            var parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            entry.ExtractToFile(destination, overwrite: false);

            // Restore the executable bit stored in the zip (Unix hosts only; the Windows GUI
            // ignores permissions and runs the scripts through Git Bash). Zip payloads built on
            // Windows carry no Unix mode bits, so shell scripts are marked executable explicitly.
            if (!OperatingSystem.IsWindows())
            {
                var unixMode = (UnixFileMode)((entry.ExternalAttributes >> 16) & 0xFFFF);
                const UnixFileMode ExecuteBits = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                var permissions = (UnixFileMode)((int)unixMode & 0x1FF);
                if ((permissions & ExecuteBits) == 0 && name.EndsWith(".sh", StringComparison.OrdinalIgnoreCase))
                {
                    permissions = permissions == UnixFileMode.None ? (UnixFileMode)0x1ED : permissions | ExecuteBits;
                }

                if ((permissions & ExecuteBits) != 0)
                {
                    try
                    {
                        File.SetUnixFileMode(destination, permissions);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
                    {
                        // Permissions are best-effort; stage scripts are invoked through bash.
                    }
                }
            }
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
