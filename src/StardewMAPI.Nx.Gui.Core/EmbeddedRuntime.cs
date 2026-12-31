using System.Collections.Concurrent;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace StardewMAPI.Nx.Gui.Core;

/// <summary>
/// Extracts and caches the release payload zip embedded into the published GUI exe
/// (<c>StardewMAPI.Nx.release-payload.zip</c>). The cache layout is
/// <c>&lt;cacheRoot&gt;\&lt;first 12 hex chars of the payload SHA-256&gt;</c>. Extraction goes to a temp
/// sibling directory first, writes a marker containing the full payload SHA-256 and a
/// size/name manifest of every extracted file, and is promoted with a directory rename while
/// holding a per-cache lock, so concurrent instances never delete each other's fresh extraction
/// and a damaged/partial cache is detected and re-extracted.
/// </summary>
public static class EmbeddedRuntime
{
    public const string PayloadResourceName = "StardewMAPI.Nx.release-payload.zip";
    public const string MarkerFileName = ".extracted";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> InProcessLocks = new(StringComparer.OrdinalIgnoreCase);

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
    /// extracted directory. Reuses an existing extraction only when the marker matches the full
    /// payload SHA-256 and every manifest file exists with the recorded size; otherwise the cache
    /// is re-extracted atomically. Throws <see cref="InvalidDataException"/> when a zip entry
    /// would escape the target directory.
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

        using var extractionLock = AcquireLock(cacheRoot, root);
        // We hold the per-cache cross-process lock, so every .tmp-*/.stale-* sibling is an abandoned
        // extraction from a crashed/killed run: clean them on both the reuse and re-extract paths.
        PruneStaleTempDirectories(root, log);
        if (File.Exists(marker))
        {
            if (IsCacheComplete(target, marker, hash))
            {
                log?.Invoke($"runtime: reusing extracted payload {target}");
                return target;
            }

            log?.Invoke($"runtime: damaged runtime cache detected at {target}; re-extracting");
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

            var markerTemp = Path.Combine(temp, MarkerFileName);
            using (var stream = new FileStream(markerTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var content = Utf8NoBom.GetBytes(string.Join('\n', manifest) + "\n");
                stream.Write(content, 0, content.Length);
                stream.Flush(flushToDisk: true);
            }

            // A previous run may have died after creating the target directory but before the
            // rename. Move any leftover aside first so a failed cleanup never deletes a freshly
            // published extraction from another process (we hold the per-cache lock here).
            if (Directory.Exists(target))
            {
                var stale = target + ".stale-" + Guid.NewGuid().ToString("N");
                try
                {
                    Directory.Move(target, stale);
                    TryDeleteDirectory(stale);
                }
                catch (IOException)
                {
                    TryDeleteDirectory(target);
                }
            }

            Directory.Move(temp, target);
            log?.Invoke($"runtime: extracted payload to {target}");
            return target;
        }
        catch
        {
            TryDeleteDirectory(temp);
            throw;
        }
    }

    private sealed class ExtractionLock : IDisposable
    {
        private readonly SemaphoreSlim _semaphore;
        private readonly FileStream _stream;

        public ExtractionLock(SemaphoreSlim semaphore, FileStream stream)
        {
            _semaphore = semaphore;
            _stream = stream;
        }

        public void Dispose()
        {
            _stream.Dispose();
            _semaphore.Release();
        }
    }

    /// <summary>Serializes extraction per cache root across threads (semaphore) and processes (exclusive lock file).</summary>
    private static ExtractionLock AcquireLock(string cacheRoot, string root)
    {
        var key = Path.GetFullPath(cacheRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var semaphore = InProcessLocks.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
        semaphore.Wait();
        try
        {
            Directory.CreateDirectory(root);
            var lockPath = key + ".lock";
            var deadline = Environment.TickCount64 + 30000;
            while (true)
            {
                try
                {
                    var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    return new ExtractionLock(semaphore, stream);
                }
                catch (IOException) when (Environment.TickCount64 < deadline)
                {
                    Thread.Sleep(50);
                }
            }
        }
        catch
        {
            semaphore.Release();
            throw;
        }
    }

    private static bool IsCacheComplete(string target, string marker, string expectedHash)
    {
        try
        {
            var lines = File.ReadAllLines(marker);
            if (lines.Length < 2 || !string.Equals(lines[0].Trim(), expectedHash, StringComparison.Ordinal))
            {
                return false;
            }

            var root = Path.GetFullPath(target);
            var rootWithSeparator = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var filesChecked = 0;
            for (var i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.Length == 0)
                {
                    continue;
                }

                var firstSeparator = line.IndexOf('\t');
                var secondSeparator = firstSeparator > 0 ? line.IndexOf('\t', firstSeparator + 1) : -1;
                if (firstSeparator <= 0 || secondSeparator <= firstSeparator + 1
                    || !long.TryParse(line.AsSpan(0, firstSeparator), out var size))
                {
                    return false;
                }

                var expectedFileHash = line[(firstSeparator + 1)..secondSeparator];
                if (expectedFileHash.Length != 64)
                {
                    return false;
                }

                var relative = line[(secondSeparator + 1)..].Replace('/', Path.DirectorySeparatorChar);
                string full;
                try
                {
                    full = Path.GetFullPath(Path.Combine(root, relative));
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    return false;
                }

                if (Path.IsPathRooted(relative) || !full.StartsWith(rootWithSeparator, comparison))
                {
                    return false;
                }

                var info = new FileInfo(full);
                if (!info.Exists || info.Length != size)
                {
                    return false;
                }

                if (!string.Equals(ComputeFileSha256(full), expectedFileHash, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                filesChecked++;
            }

            return filesChecked > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return false;
        }
    }

    private static string ComputeFileSha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 81920, FileOptions.SequentialScan);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>
    /// Removes leftover extraction temp directories (never other published runtime versions).
    /// Called while holding the per-cache lock, so no live extraction can own these siblings.
    /// </summary>
    private static void PruneStaleTempDirectories(string root, Action<string>? log)
    {
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                var name = Path.GetFileName(directory);
                if (!name.Contains(".tmp-", StringComparison.Ordinal) && !name.Contains(".stale-", StringComparison.Ordinal))
                {
                    continue;
                }

                TryDeleteDirectory(directory);
                if (!Directory.Exists(directory))
                {
                    log?.Invoke($"runtime: removed stale extraction temp directory {name}");
                }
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

            long length = 0;
            string fileHash;
            using (var entryStream = entry.Open())
            using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 81920))
            using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                    hasher.AppendData(buffer, 0, read);
                    length += read;
                }

                fileHash = Convert.ToHexStringLower(hasher.GetHashAndReset());
            }

            manifest.Add($"{length}\t{fileHash}\t{name}");

            // Restore Unix execute bits (zip payloads built on Windows carry no mode bits, so
            // shell scripts and the bundled CLI under bin/ are made executable explicitly).
            if (!OperatingSystem.IsWindows())
            {
                var unixMode = (UnixFileMode)((entry.ExternalAttributes >> 16) & 0xFFFF);
                const UnixFileMode ExecuteBits = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                var permissions = (UnixFileMode)((int)unixMode & 0x1FF);
                var needsExecute = name.EndsWith(".sh", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("bin/", StringComparison.OrdinalIgnoreCase);
                if ((permissions & ExecuteBits) == 0 && needsExecute)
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

/// <summary>
/// Validates a <c>STARDEWMAPI_NX_ROOT</c> override before the embedded runtime is skipped: it must
/// be an existing directory that looks like a StardewMAPI-nx repository checkout or contains a CLI
/// (the extracted payload's <c>bin/stardewmapi-nx(.exe)</c> or a repo-built CLI).
/// </summary>
public static class RuntimeRootValidation
{
    public static bool IsUsable(ISystemProbe probe, string? root)
    {
        ArgumentNullException.ThrowIfNull(probe);
        var full = PathUtil.TryGetFullPath(root);
        if (full is null || !probe.DirectoryExists(full))
        {
            return false;
        }

        if (RepoLocator.IsRepoRoot(probe, full))
        {
            return true;
        }

        return CliLocator.FindCliDll(probe, full).Path is not null
            || CliDispatch.FindBundledCli(full, probe.FileExists, probe.IsWindows) is not null;
    }
}
