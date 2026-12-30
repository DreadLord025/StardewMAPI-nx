namespace StardewMAPI.Nx.Core;

/// <summary>
/// Scans mod root directories for folders containing <c>manifest.json</c>. Mod folders may be nested
/// under grouping folders; once a folder contains a manifest its subfolders are treated as mod
/// content and are not scanned. Dot-folders are ignored. Duplicate UniqueIDs are removed
/// deterministically (the first candidate in scan order wins) and reported as warnings.
/// </summary>
public static class ModDiscovery
{
    private const string ManifestFileName = "manifest.json";
    private const string ContentJsonFileName = "content.json";

    // SMAPI ModScanner.IgnoreFileExtensions / IgnoreFilesystemNames: these files do not make a folder
    // look like a mod folder for the search-folder heuristic.
    private static readonly HashSet<string> IgnoredFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".doc", ".docx", ".md", ".rtf", ".txt",
        ".bmp", ".gif", ".ico", ".jpeg", ".jpg", ".png", ".psd", ".tif", ".xcf",
        ".rar", ".zip", ".7z", ".tar", ".gz", ".backup", ".bak", ".old", ".url", ".lnk",
    };

    private static bool IsIgnoredFilesystemName(string name)
    {
        if (name.StartsWith('.'))
            return true;
        return name.Equals("__folder_managed_by_vortex", StringComparison.OrdinalIgnoreCase)
            || name.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)
            || name.Equals("mcs", StringComparison.OrdinalIgnoreCase)
            || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasRelevantFiles(string directory)
    {
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory))
            {
                string name = Path.GetFileName(file) ?? string.Empty;
                if (IsIgnoredFilesystemName(name))
                    continue;
                if (IgnoredFileExtensions.Contains(Path.GetExtension(name)))
                    continue;
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable folder: treat as having no relevant files.
        }

        return false;
    }

    public static ModDiscoveryResult Discover(string modRoot)
    {
        ArgumentNullException.ThrowIfNull(modRoot);
        return Discover(new[] { modRoot });
    }

    public static ModDiscoveryResult Discover(IEnumerable<string> modRoots)
    {
        ArgumentNullException.ThrowIfNull(modRoots);
        return DiscoverCore(modRoots, CancellationToken.None);
    }

    public static Task<ModDiscoveryResult> DiscoverAsync(
        string modRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modRoot);
        return DiscoverAsync(new[] { modRoot }, cancellationToken);
    }

    public static Task<ModDiscoveryResult> DiscoverAsync(
        IEnumerable<string> modRoots,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modRoots);
        var roots = modRoots.ToArray();
        return Task.Run(() => DiscoverCore(roots, cancellationToken), cancellationToken);
    }

    private static ModDiscoveryResult DiscoverCore(IEnumerable<string> modRoots, CancellationToken cancellationToken)
    {
        var candidates = new List<ModCandidate>();
        var warnings = new List<string>();
        var errors = new List<string>();

        foreach (var rawRoot in modRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!PathUtilities.TryNormalize(rawRoot, out var root))
            {
                errors.Add($"Mod root path is invalid: '{rawRoot ?? "<null>"}'.");
                continue;
            }

            if (File.Exists(root))
            {
                errors.Add($"Mod root is not a directory: '{root}'.");
                continue;
            }

            if (!Directory.Exists(root))
            {
                errors.Add($"Mod root directory was not found: '{root}'.");
                continue;
            }

            ScanDirectory(root, isRoot: true, candidates, warnings, cancellationToken);
        }

        var uniqueCandidates = DeduplicateCandidates(candidates, warnings);
        CheckDuplicateEntryDllPaths(uniqueCandidates, warnings);

        return new ModDiscoveryResult
        {
            Candidates = uniqueCandidates,
            Warnings = warnings,
            Errors = errors,
        };
    }

    private static bool ScanDirectory(
        string directory,
        bool isRoot,
        List<ModCandidate> candidates,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!isRoot)
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(directory)) ?? string.Empty;
            if (name.StartsWith('.'))
            {
                return false;
            }
        }

        var manifestPath = PathUtilities.ResolveFile(directory, ManifestFileName);
        if (manifestPath is not null)
        {
            candidates.Add(CreateCandidate(directory, manifestPath));
            return true;
        }

        // SMAPI ModScanner.IsModSearchFolder: a non-root folder is only searched for mod subfolders
        // when it has relevant subfolders and no relevant top-level files. A folder with files but no
        // manifest is treated as an invalid mod folder; its subfolders are mod content, never separate
        // mods (e.g. a stray nested mod folder inside a ContentPatcher pack).
        string[] subdirectories = GetSubdirectories(directory, warnings)
            .Where(child => !IsIgnoredFilesystemName(Path.GetFileName(child) ?? string.Empty))
            .ToArray();
        if (!isRoot && subdirectories.Length > 0 && HasRelevantFiles(directory))
        {
            warnings.Add($"Folder '{directory}' has no {ManifestFileName} file but contains files; its subfolders were not scanned for mods.");
            return false;
        }

        var foundAny = false;
        foreach (var child in subdirectories)
        {
            if (IsReparsePoint(child))
            {
                continue;
            }

            foundAny |= ScanDirectory(child, isRoot: false, candidates, warnings, cancellationToken);
        }

        if (!foundAny && LooksLikeMod(directory))
        {
            warnings.Add($"Folder '{directory}' has no {ManifestFileName} file and looks like a mod; skipping.");
        }

        return foundAny;
    }

    private static IEnumerable<string> GetSubdirectories(string directory, List<string> warnings)
    {
        try
        {
            return Directory.EnumerateDirectories(directory)
                .Where(child => !(Path.GetFileName(child) ?? string.Empty).StartsWith('.'))
                .OrderBy(child => Path.GetFileName(child) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(child => child, StringComparer.OrdinalIgnoreCase)
                .ThenBy(child => child, StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Could not scan folder '{directory}': {ex.Message}");
            return [];
        }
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

    private static bool LooksLikeMod(string directory)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                var name = Path.GetFileName(file) ?? string.Empty;
                if (name.Equals(ContentJsonFileName, StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Treat unreadable folders as not looking like a mod; scan warnings already cover IO failures.
        }

        return false;
    }

    private static ModCandidate CreateCandidate(string directory, string manifestPath)
    {
        var parseResult = ModManifestParser.ParseFile(manifestPath);
        var errors = new List<string>(parseResult.Errors);
        var warnings = new List<string>(parseResult.Warnings);
        var manifest = parseResult.Manifest;
        var kind = manifest?.Kind ?? ModKind.Unknown;
        string? dllPath = null;

        if (manifest?.EntryDll is { Length: > 0 } entryDll)
        {
            var resolved = PathUtilities.ResolveContainedPath(directory, entryDll, out var pathError);
            if (resolved is null)
            {
                errors.Add($"Invalid EntryDll: {pathError}");
            }
            else
            {
                dllPath = PathUtilities.ResolveExistingPath(resolved) ?? resolved;
                if (!File.Exists(dllPath))
                {
                    errors.Add($"EntryDll file '{entryDll}' was not found in the mod directory.");
                }
            }
        }

        return new ModCandidate
        {
            Directory = directory,
            ManifestPath = manifestPath,
            DllPath = dllPath,
            Manifest = manifest,
            Kind = kind,
            Errors = errors,
            Warnings = warnings,
        };
    }

    private static List<ModCandidate> DeduplicateCandidates(List<ModCandidate> candidates, List<string> warnings)
    {
        var unique = new List<ModCandidate>();
        var firstDirectoryById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in candidates)
        {
            var uniqueId = candidate.Manifest?.UniqueID;
            if (!string.IsNullOrWhiteSpace(uniqueId))
            {
                if (firstDirectoryById.TryGetValue(uniqueId, out var firstDirectory))
                {
                    warnings.Add(
                        $"Duplicate mod UniqueID '{uniqueId}': '{candidate.Directory}' was skipped (already discovered at '{firstDirectory}').");
                    continue;
                }

                firstDirectoryById[uniqueId] = candidate.Directory;
            }

            unique.Add(candidate);
        }

        return unique;
    }

    private static void CheckDuplicateEntryDllPaths(List<ModCandidate> candidates, List<string> warnings)
    {
        var firstByDllPath = new Dictionary<string, ModCandidate>(PathUtilities.PathComparer);

        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (candidate.DllPath is null)
            {
                continue;
            }

            if (firstByDllPath.TryGetValue(candidate.DllPath, out var first))
            {
                var warning =
                    $"Duplicate EntryDll path '{candidate.DllPath}' is used by mods in '{first.Directory}' and '{candidate.Directory}'.";
                warnings.Add(warning);
                candidates[i] = candidate with { Warnings = [.. candidate.Warnings, warning] };
            }
            else
            {
                firstByDllPath[candidate.DllPath] = candidate;
            }
        }
    }
}
