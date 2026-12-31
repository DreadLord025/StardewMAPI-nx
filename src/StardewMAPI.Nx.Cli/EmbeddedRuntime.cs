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
        Directory.CreateDirectory(root);
        using var cacheLock = AcquireExtractionLock(root);
        if (File.Exists(marker) && IsCacheComplete(target, marker, hash))
        {
            log?.Invoke($"runtime: reusing extracted payload {target}");
            PruneCache(root, target, log);
            return target;
        }

        if (File.Exists(marker))
        {
            log?.Invoke("runtime: damaged runtime cache detected; re-extracting");
            TryDeleteDirectory(target);
        }

        log?.Invoke($"runtime: extracting embedded payload ({buffered.Length / (1024 * 1024)} MB) to {target} ...");
        var temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(temp);
        try
        {
            var manifest = new List<string> { hash };
            using (var archive = new ZipArchive(buffered, ZipArchiveMode.Read, leaveOpen: false))
            {
                ExtractSafe(archive, temp, manifest);
            }

            // The .extracted marker stays "<sha256>\n" (compat); the file manifest lives next to it.
            File.WriteAllText(Path.Combine(temp, MarkerFileName), hash + "\n");
            File.WriteAllText(Path.Combine(temp, MarkerFileName + ".files"), string.Join('\n', manifest.Skip(1)) + "\n");

            // A previous run may have died after creating the target directory but before the
            // rename; only a directory with the marker file counts as a complete extraction.
            if (Directory.Exists(target))
            {
                if (File.Exists(marker) && IsCacheComplete(target, marker, hash))
                {
                    TryDeleteDirectory(temp);
                    log?.Invoke($"runtime: reusing extracted payload {target}");
                    return target;
                }

                TryDeleteDirectory(target);
            }

            try
            {
                Directory.Move(temp, target);
            }
            catch (IOException) when (File.Exists(marker) && IsCacheComplete(target, marker, hash))
            {
                // Another instance finished the same extraction concurrently.
                TryDeleteDirectory(temp);
                log?.Invoke($"runtime: reusing extracted payload {target}");
                return target;
            }

            log?.Invoke($"runtime: extracted payload to {target}");
            PruneCache(root, target, log);
            return target;
        }
        catch
        {
            TryDeleteDirectory(temp);
            throw;
        }
    }

    private static bool IsCacheComplete(string target, string marker, string expectedHash)
    {
        try
        {
            var markerText = File.ReadAllText(marker).Trim();
            if (!string.Equals(markerText, expectedHash, StringComparison.Ordinal))
            {
                return false;
            }

            var root = Path.GetFullPath(target);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var rootWithSeparator = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
            var manifestPath = marker + ".files";
            if (!File.Exists(manifestPath))
            {
                // Legacy caches without the per-file manifest cannot prove payload completeness:
                // treat them as damaged and re-extract instead of counting the marker as payload.
                return false;
            }

            var lines = File.ReadAllLines(manifestPath);
            var entries = 0;
            foreach (var line in lines)
            {
                if (line.Length == 0)
                {
                    continue;
                }

                entries++;
                var fields = line.Split('\t', 3);
                if (fields.Length < 2 || !long.TryParse(fields[0], out var size))
                {
                    return false;
                }

                string relative;
                string? expectedSha = null;
                if (fields.Length == 3)
                {
                    expectedSha = fields[1];
                    relative = fields[2];
                }
                else
                {
                    relative = fields[1];
                }

                var full = Path.GetFullPath(Path.Combine(root, relative));
                if (!full.StartsWith(rootWithSeparator, comparison))
                {
                    return false;
                }

                var info = new FileInfo(full);
                if (!info.Exists || info.Length != size)
                {
                    return false;
                }

                if (expectedSha is not null)
                {
                    using var stream = File.OpenRead(full);
                    var actualSha = Convert.ToHexStringLower(SHA256.HashData(stream));
                    if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
            }

            return entries > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return false;
        }
    }

    private static FileStream AcquireExtractionLock(string root)
    {
        var lockPath = Path.TrimEndingDirectorySeparator(root) + ".lock";
        var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(2);
        while (true)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(100);
            }
        }
    }

    // Removes stale extraction temp directories. Other hash directories are intentionally kept:
    // an older running GUI/CLI instance may still use them (README documents no automatic cleanup).
    private static void PruneCache(string root, string currentTarget, Action<string>? log)
    {
        _ = currentTarget;
        _ = log;
        try
        {
            var currentName = Path.GetFileName(currentTarget);
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                var name = Path.GetFileName(directory);
                if (string.Equals(name, currentName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!name.Contains(".tmp-", StringComparison.Ordinal))
                {
                    continue;
                }

                var age = DateTime.UtcNow - Directory.GetLastWriteTimeUtc(directory);
                if (age < TimeSpan.FromHours(1))
                {
                    continue;
                }

                TryDeleteDirectory(directory);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void ExtractSafe(ZipArchive archive, string tempRoot, List<string> manifest)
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
            string fileSha;
            using (var extracted = File.OpenRead(destination))
            {
                fileSha = Convert.ToHexStringLower(SHA256.HashData(extracted));
            }

            manifest.Add($"{entry.Length}\t{fileSha}\t{name}");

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
