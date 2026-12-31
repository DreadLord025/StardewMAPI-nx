using System.Text.Json;

namespace StardewMAPI.Nx.Proxies;

/// <summary>The result of discovering mod entry assemblies under one or more mod directories.</summary>
public sealed record ModAssemblyDiscoveryResult
{
    /// <summary>The discovered assembly paths (absolute, in discovery order, duplicates removed).</summary>
    public IReadOnlyList<string> AssemblyPaths { get; init; } = [];

    /// <summary>Diagnostics produced while discovering assemblies.</summary>
    public IReadOnlyList<ProxyDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>Whether no error diagnostics were produced.</summary>
    public bool Success => !this.Diagnostics.Any(diagnostic => diagnostic.Severity == ProxySeverity.Error);
}

/// <summary>
/// Discovers mod entry DLLs under mod root directories using each mod's <c>manifest.json</c> <c>EntryDll</c>.
/// Falls back to top-level <c>*.dll</c> files when a directory contains no manifests.
/// </summary>
public static class ModAssemblyDiscovery
{
    private static readonly HashSet<string> SkippedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", ".vs", "node_modules",
    };

    /// <summary>Discover mod entry assemblies under the given mod directories.</summary>
    /// <param name="modDirectories">The mod root directories to scan.</param>
    /// <param name="cancellationToken">A token to cancel the directory walk.</param>
    /// <returns>The discovered assembly paths and diagnostics.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="modDirectories"/> is <c>null</c>.</exception>
    public static ModAssemblyDiscoveryResult Discover(IReadOnlyList<string> modDirectories, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modDirectories);

        var paths = new List<string>();
        var diagnostics = new List<ProxyDiagnostic>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string rawDirectory in modDirectories)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(rawDirectory))
            {
                diagnostics.Add(Error("MOD_DIRECTORY_INVALID", "A mod directory argument was empty."));
                continue;
            }

            string fullDirectory;
            try
            {
                fullDirectory = Path.GetFullPath(rawDirectory);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                diagnostics.Add(Error("MOD_DIRECTORY_INVALID", $"Mod directory '{rawDirectory}' is invalid: {ex.Message}"));
                continue;
            }

            if (!Directory.Exists(fullDirectory))
            {
                diagnostics.Add(Error("MOD_DIRECTORY_NOT_FOUND", $"Mod directory was not found at '{fullDirectory}'."));
                continue;
            }

            bool foundAnyManifest = false;
            foreach (string manifestPath in EnumerateManifests(fullDirectory, cancellationToken))
            {
                foundAnyManifest = true;
                cancellationToken.ThrowIfCancellationRequested();
                string manifestDirectory = Path.GetDirectoryName(manifestPath)!;
                string? entryDll;
                try
                {
                    entryDll = TryReadEntryDll(manifestPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    diagnostics.Add(new ProxyDiagnostic
                    {
                        Severity = ProxySeverity.Warning,
                        Code = "MANIFEST_INVALID",
                        Message = $"Couldn't read manifest '{manifestPath}': {ex.Message}",
                    });
                    continue;
                }

                if (string.IsNullOrWhiteSpace(entryDll))
                    continue; // content pack or malformed manifest without EntryDll

                string? entryPath = ResolveEntryDllPath(manifestDirectory, entryDll);
                if (entryPath is null)
                {
                    string requestedPath = Path.GetFullPath(Path.Combine(manifestDirectory, entryDll.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
                    diagnostics.Add(new ProxyDiagnostic
                    {
                        Severity = ProxySeverity.Warning,
                        Code = "MOD_ENTRY_DLL_NOT_FOUND",
                        Message = $"The entry DLL '{entryDll}' referenced by '{manifestPath}' was not found at '{requestedPath}'.",
                    });
                    continue;
                }

                if (seen.Add(entryPath))
                    paths.Add(entryPath);
            }

            if (!foundAnyManifest)
            {
                // No manifests at all in this root: fall back to top-level DLLs in the directory.
                foreach (string dllPath in Directory.EnumerateFiles(fullDirectory, "*.dll", SearchOption.TopDirectoryOnly).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    string fullPath = Path.GetFullPath(dllPath);
                    if (seen.Add(fullPath))
                        paths.Add(fullPath);
                }
            }
        }

        if (paths.Count == 0 && !diagnostics.Any(diagnostic => diagnostic.Severity == ProxySeverity.Error))
            diagnostics.Add(Error("NO_ASSEMBLIES", "No mod entry assemblies were found in the supplied mod directories."));

        return new ModAssemblyDiscoveryResult
        {
            AssemblyPaths = paths,
            Diagnostics = diagnostics,
        };
    }

    private static IEnumerable<string> EnumerateManifests(string root, CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();

            string? manifest = FindManifest(directory);
            if (manifest is not null)
            {
                // A folder with a manifest is a mod root; its subfolders are mod content, not separate mods.
                yield return manifest;
                continue;
            }

            string[] subdirectories;
            try
            {
                subdirectories = Directory.GetDirectories(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            Array.Sort(subdirectories, StringComparer.OrdinalIgnoreCase);
            for (int i = subdirectories.Length - 1; i >= 0; i--)
            {
                string child = subdirectories[i];
                string name = Path.GetFileName(child);
                if (SkippedDirectoryNames.Contains(name) || name.StartsWith('.'))
                    continue;
                if (IsReparsePoint(child))
                    continue;
                pending.Push(child);
            }
        }
    }

    private static string? FindManifest(string directory)
    {
        try
        {
            string exact = Path.Combine(directory, "manifest.json");
            if (File.Exists(exact))
                return exact;
            foreach (string file in Directory.EnumerateFiles(directory))
            {
                if (string.Equals(Path.GetFileName(file), "manifest.json", StringComparison.OrdinalIgnoreCase))
                    return file;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        return null;
    }

    private static bool IsReparsePoint(string directory)
    {
        try
        {
            return (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static string? ResolveEntryDllPath(string modDirectory, string entryDll)
    {
        try
        {
            string normalized = entryDll.Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            string current = Path.GetFullPath(modDirectory);
            foreach (string segment in normalized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                if (segment == ".")
                    continue;
                if (segment == "..")
                    return null;
                string exact = Path.Combine(current, segment);
                if (File.Exists(exact) || Directory.Exists(exact))
                {
                    current = exact;
                    continue;
                }

                string? match = null;
                foreach (string entry in Directory.EnumerateFileSystemEntries(current))
                {
                    if (string.Equals(Path.GetFileName(entry), segment, StringComparison.OrdinalIgnoreCase))
                    {
                        match = entry;
                        break;
                    }
                }

                if (match is null)
                    return null;
                current = match;
            }

            return File.Exists(current) ? current : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string? TryReadEntryDll(string manifestPath)
    {
        using JsonDocument document = JsonDocument.Parse(
            Internal.ProxyManifestReader.ReadText(manifestPath),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, "EntryDll", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                return property.Value.GetString();
        }

        return null;
    }

    private static ProxyDiagnostic Error(string code, string message)
        => new() { Severity = ProxySeverity.Error, Code = code, Message = message };
}
