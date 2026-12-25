using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace StardewMAPI.Nx.Cli;

/// <summary>
/// Extracts and caches the release payload zip embedded into the published single-file CLI
/// (<c>StardewMAPI.Nx.release-payload.zip</c>, produced by scripts/build_release_macos.sh and the
/// Linux release bundle). The cache layout is <c>&lt;runtime cache root&gt;/&lt;first 12 hex chars of
/// the payload SHA-256&gt;</c>:
/// macOS <c>~/Library/Application Support/StardewMAPI-nx/runtime</c>,
/// Windows <c>%LOCALAPPDATA%\StardewMAPI-nx\runtime</c>,
/// Linux <c>$XDG_CACHE_HOME/stardewmapi-nx/runtime</c> (default <c>~/.cache/stardewmapi-nx/runtime</c>).
/// Extraction goes to a temp sibling directory first and is promoted with a directory rename after
/// the marker file is written, so an interrupted run never leaves a half-extracted runtime behind.
/// </summary>
internal static class ReleasePayloadBootstrap
{
    public const string PayloadResourceName = "StardewMAPI.Nx.release-payload.zip";
    public const string MarkerFileName = ".extracted";
    public const string ExtractRuntimeArgument = "--extract-runtime";
    public const string AppDirectoryName = "StardewMAPI-nx";

    private static readonly string[] HelpFlags = ["-h", "--help", "-?", "/?", "/h"];
    private static readonly string[] VersionFlags = ["--version", "-V"];

    /// <summary>True when <paramref name="assembly"/> carries the embedded release payload.</summary>
    public static bool HasEmbeddedPayload(Assembly assembly)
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
    public static Stream? OpenEmbeddedPayload(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return assembly.GetManifestResourceStream(PayloadResourceName);
    }

    /// <summary>Portable per-user runtime cache root for the given platform.</summary>
    public static string ResolveRuntimeCacheRoot(
        bool isMacOS,
        bool isWindows,
        string? homeDirectory,
        string? localApplicationData,
        string? xdgCacheHome)
    {
        var home = string.IsNullOrWhiteSpace(homeDirectory) ? "." : homeDirectory;
        if (isMacOS)
        {
            return Path.Combine(home, "Library", "Application Support", AppDirectoryName, "runtime");
        }

        if (isWindows)
        {
            var local = string.IsNullOrWhiteSpace(localApplicationData) ? home : localApplicationData;
            return Path.Combine(local, AppDirectoryName, "runtime");
        }

        var cache = string.IsNullOrWhiteSpace(xdgCacheHome) ? Path.Combine(home, ".cache") : xdgCacheHome;
        return Path.Combine(cache, "stardewmapi-nx", "runtime");
    }

    /// <summary>Runtime cache root for the current user on the current OS.</summary>
    public static string ResolveRuntimeCacheRoot() =>
        ResolveRuntimeCacheRoot(
            OperatingSystem.IsMacOS(),
            OperatingSystem.IsWindows(),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetEnvironmentVariable("LOCALAPPDATA"),
            Environment.GetEnvironmentVariable("XDG_CACHE_HOME"));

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

    /// <summary>
    /// True for invocations that should not pay for payload extraction (help, version, no args).
    /// </summary>
    public static bool ShouldBootstrap(string[] args)
    {
        if (args.Length == 0)
        {
            return false;
        }

        var first = args[0];
        if (first.Equals("help", StringComparison.OrdinalIgnoreCase) ||
            first.Equals("version", StringComparison.OrdinalIgnoreCase) ||
            HelpFlags.Contains(first, StringComparer.OrdinalIgnoreCase) ||
            VersionFlags.Contains(first, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        return !args.Any(static argument => HelpFlags.Contains(argument, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Hidden startup argument <c>--extract-runtime &lt;dir&gt;</c>: extracts the embedded payload into
    /// <paramref name="args"/>' directory and returns true with an exit code (0 ok, 1 extraction error
    /// or no embedded payload, 2 missing directory argument). Returns false when the argument is absent.
    /// </summary>
    public static bool TryHandleExtractRuntimeCommand(string[] args, TextWriter stdout, TextWriter stderr, out int exitCode, Assembly? assembly = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        exitCode = 0;
        var index = Array.FindIndex(args, static argument => string.Equals(argument, ExtractRuntimeArgument, StringComparison.Ordinal));
        if (index < 0)
        {
            return false;
        }

        if (index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]))
        {
            stderr.WriteLine($"error: {ExtractRuntimeArgument} requires a directory argument.");
            exitCode = 2;
            return true;
        }

        try
        {
            using var payload = OpenEmbeddedPayload(assembly ?? typeof(ReleasePayloadBootstrap).Assembly);
            if (payload is null)
            {
                stderr.WriteLine($"error: this build has no embedded runtime payload ({PayloadResourceName}).");
                exitCode = 1;
                return true;
            }

            var extracted = EnsureExtracted(payload, args[index + 1], line => stdout.WriteLine(line));
            stdout.WriteLine($"runtime: extracted root {extracted}");
            exitCode = 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            stderr.WriteLine($"error: runtime extraction failed: {ex.Message}");
            exitCode = 1;
        }

        return true;
    }

    /// <summary>
    /// Extracts the embedded payload into the portable per-user runtime cache and sets
    /// <c>STARDEWMAPI_NX_ROOT</c> to the extracted root, unless the variable is already explicitly set.
    /// Does nothing for help/version invocations or builds without an embedded payload. Returns the
    /// runtime root in effect (or null when no embedded runtime was applied).
    /// </summary>
    public static string? TryApplyEmbeddedRuntime(string[] args, Action<string>? log, Assembly? assembly = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        var environmentRoot = Environment.GetEnvironmentVariable(RepoLocator.RepoRootEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(environmentRoot))
        {
            return null;
        }

        if (!ShouldBootstrap(args))
        {
            return null;
        }

        using var payload = OpenEmbeddedPayload(assembly ?? typeof(ReleasePayloadBootstrap).Assembly);
        if (payload is null)
        {
            return null;
        }

        var extracted = EnsureExtracted(payload, ResolveRuntimeCacheRoot(), log);
        Environment.SetEnvironmentVariable(RepoLocator.RepoRootEnvironmentVariable, extracted);
        return extracted;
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
            MakeExecutableIfScript(destination, name);
        }
    }

    private static void MakeExecutableIfScript(string destination, string entryName)
    {
        // Zip payloads built on Windows carry no Unix mode bits; mark shell scripts executable so
        // extracted tools/scripts can also be launched directly on macOS/Linux.
        if (OperatingSystem.IsWindows() || !entryName.EndsWith(".sh", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            var mode = File.GetUnixFileMode(destination);
            File.SetUnixFileMode(destination, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Executable bits are a convenience; scripts are invoked through bash.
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
