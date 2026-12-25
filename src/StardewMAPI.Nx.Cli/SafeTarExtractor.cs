using System.Formats.Tar;
using System.IO.Compression;

namespace StardewMAPI.Nx.Cli;

/// <summary>
/// Safe <c>.tar.gz</c> extraction for auto-provisioned portable tools (managed, no external
/// <c>tar</c> needed). Every entry path and every link target must stay inside the destination
/// directory: absolute paths and <c>..</c> traversal are rejected with
/// <see cref="InvalidDataException"/>. Unix permission bits and symlinks inside the destination are
/// preserved.
/// </summary>
internal static class SafeTarExtractor
{
    public static void ExtractTarGz(string archivePath, string destinationRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationRoot);

        Directory.CreateDirectory(destinationRoot);
        using var file = File.OpenRead(archivePath);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        while (reader.GetNextEntry() is { } entry)
        {
            ExtractEntry(reader, entry, destinationRoot);
        }
    }

    private static void ExtractEntry(TarReader reader, TarEntry entry, string destinationRoot)
    {
        var root = Path.GetFullPath(destinationRoot);
        var rootWithSeparator = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        var name = entry.Name.Replace('\\', '/');
        while (name.StartsWith("./", StringComparison.Ordinal))
        {
            name = name[2..];
        }

        if (name.Length == 0 || name == ".")
        {
            return;
        }

        switch (entry.EntryType)
        {
            case TarEntryType.GlobalExtendedAttributes:
            case TarEntryType.ExtendedAttributes:
            case TarEntryType.LongLink:
            case TarEntryType.LongPath:
                return;
        }

        var relative = name.Replace('/', Path.DirectorySeparatorChar);
        var destination = ResolveInside(root, rootWithSeparator, comparison, relative, entry.Name);

        switch (entry.EntryType)
        {
            case TarEntryType.Directory:
                Directory.CreateDirectory(destination);
                ApplyMode(destination, entry.Mode, isDirectory: true);
                return;

            case TarEntryType.RegularFile:
            case TarEntryType.V7RegularFile:
            case TarEntryType.ContiguousFile:
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                entry.ExtractToFile(destination, overwrite: true);
                ApplyMode(destination, entry.Mode, isDirectory: false);
                return;

            case TarEntryType.SymbolicLink:
            {
                var linkName = entry.LinkName ?? string.Empty;
                if (linkName.Length == 0)
                {
                    throw new InvalidDataException($"Tar symlink entry '{entry.Name}' has no target.");
                }

                if (Path.IsPathRooted(linkName))
                {
                    throw new InvalidDataException($"Unsafe tar symlink target (absolute): '{entry.Name}' -> '{linkName}'.");
                }

                // The link target is relative to the link's own directory and must stay inside the root.
                var parent = Path.GetDirectoryName(destination)!;
                var resolvedTarget = Path.GetFullPath(Path.Combine(parent, linkName.Replace('/', Path.DirectorySeparatorChar)));
                if (!resolvedTarget.StartsWith(rootWithSeparator, comparison) && !string.Equals(resolvedTarget.TrimEnd(Path.DirectorySeparatorChar), root, comparison))
                {
                    throw new InvalidDataException($"Unsafe tar symlink target (escapes the destination): '{entry.Name}' -> '{linkName}'.");
                }

                Directory.CreateDirectory(parent);
                if (File.Exists(destination) || Directory.Exists(destination))
                {
                    File.Delete(destination);
                }

                File.CreateSymbolicLink(destination, linkName);
                return;
            }

            case TarEntryType.HardLink:
            {
                var linkName = (entry.LinkName ?? string.Empty).Replace('\\', '/');
                if (linkName.Length == 0 || Path.IsPathRooted(linkName))
                {
                    throw new InvalidDataException($"Unsafe tar hard link target: '{entry.Name}' -> '{entry.LinkName}'.");
                }

                var target = ResolveInside(root, rootWithSeparator, comparison, linkName.Replace('/', Path.DirectorySeparatorChar), entry.Name);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(target, destination, overwrite: true);
                return;
            }

            default:
                throw new InvalidDataException($"Unsupported tar entry type '{entry.EntryType}' for '{entry.Name}'.");
        }
    }

    private static string ResolveInside(string root, string rootWithSeparator, StringComparison comparison, string relative, string entryName)
    {
        string destination;
        try
        {
            destination = Path.GetFullPath(Path.Combine(root, relative));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidDataException($"Unsafe tar entry path: '{entryName}'.", ex);
        }

        if (Path.IsPathRooted(relative) || !destination.StartsWith(rootWithSeparator, comparison))
        {
            throw new InvalidDataException($"Unsafe tar entry path (escapes the destination directory): '{entryName}'.");
        }

        return destination;
    }

    private static void ApplyMode(string path, UnixFileMode mode, bool isDirectory)
    {
        if (OperatingSystem.IsWindows() || mode == UnixFileMode.None)
        {
            return;
        }

        var permissions = (UnixFileMode)((int)mode & 0x1FF);
        if (permissions == UnixFileMode.None)
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(path, permissions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Best-effort; executables installed by provisioning are also chmod-ed by the caller.
        }
    }
}
