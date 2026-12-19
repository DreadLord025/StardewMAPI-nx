using StardewMAPI.Nx.Core;

namespace StardewMAPI.Nx.Cli;

internal sealed record ModDependency
{
    public required string UniqueId { get; init; }

    public string? MinimumVersion { get; init; }

    public bool IsRequired { get; init; } = true;
}

internal sealed record ModEntry
{
    public required string Root { get; init; }

    public required string Directory { get; init; }

    public required string DirectoryName { get; init; }

    public string? ManifestPath { get; init; }

    public bool HasManifest { get; init; }

    public bool ManifestValid { get; init; }

    public string? ParseError { get; init; }

    public string? Name { get; init; }

    public string? Author { get; init; }

    public string? Version { get; init; }

    public string? UniqueId { get; init; }

    public string? EntryDll { get; init; }

    public bool? EntryDllPresent { get; init; }

    public string? MinimumApiVersion { get; init; }

    public string? ContentPackFor { get; init; }

    public IReadOnlyList<ModDependency> Dependencies { get; init; } = [];
}

internal sealed record ModsScanResult
{
    public required IReadOnlyList<string> Roots { get; init; }

    public required IReadOnlyList<ModEntry> Mods { get; init; }

    public int TotalEntries { get; init; }

    public int ManifestCount { get; init; }

    public int MissingManifestCount { get; init; }

    public int InvalidManifestCount { get; init; }

    public int ContentPackCount { get; init; }

    public int EntryDllMissingCount { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];

    public IReadOnlyList<string> Errors { get; init; } = [];
}

/// <summary>
/// Mod scanning adapter over the Core <see cref="StardewNxInspector"/> / <see cref="ModDiscovery"/> and
/// <see cref="ModManifestParser"/>. Keeps the CLI's legacy scan result shape and warning conventions.
/// </summary>
internal static class ModsScanner
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    public static ModDiscoveryResult DiscoverRoots(IReadOnlyList<string> roots)
    {
        var filtered = roots.Where(static root => !string.IsNullOrWhiteSpace(root)).ToArray();
        return StardewNxInspector.Create().WithModRoots(filtered).DiscoverMods();
    }

    public static ModsScanResult Scan(IReadOnlyList<string> roots, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var discovery = DiscoverRoots(roots);
        ct.ThrowIfCancellationRequested();
        return FromDiscovery(roots, discovery);
    }

    public static ModsScanResult FromDiscovery(IReadOnlyList<string> roots, ModDiscoveryResult discovery)
    {
        ArgumentNullException.ThrowIfNull(discovery);

        var normalizedRoots = NormalizeDisplayRoots(roots);
        var warnings = new List<string>();
        var warningKeys = new HashSet<string>(StringComparer.Ordinal);
        var errors = new List<string>();

        void AddWarning(string warning)
        {
            if (warningKeys.Add(warning))
            {
                warnings.Add(warning);
            }
        }

        foreach (var error in discovery.Errors)
        {
            if (TryExtractQuotedPath(error, "Mod root directory was not found:", out var missingRoot))
            {
                AddWarning($"Mods root not found: {missingRoot}");
            }
            else if (TryExtractQuotedPath(error, "Mod root path is invalid:", out var invalidRoot))
            {
                errors.Add($"Invalid mods root '{invalidRoot}'.");
            }
            else if (TryExtractQuotedPath(error, "Mod root is not a directory:", out var fileRoot))
            {
                errors.Add($"Mods root is not a directory: {fileRoot}");
            }
            else
            {
                errors.Add(error);
            }
        }

        foreach (var warning in discovery.Warnings)
        {
            AddWarning(warning);
        }

        var entries = new List<ModEntry>(discovery.Candidates.Count);
        foreach (var candidate in discovery.Candidates)
        {
            var manifest = candidate.Manifest;
            var directoryName = Path.GetFileName(candidate.Directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(directoryName))
            {
                directoryName = candidate.Directory;
            }

            var hasManifest = !string.IsNullOrWhiteSpace(candidate.ManifestPath);
            var manifestValid = manifest is not null;
            var parseError = manifest is null
                ? candidate.Errors.Count > 0 ? string.Join("; ", candidate.Errors) : "The manifest could not be loaded."
                : null;

            foreach (var warning in candidate.Warnings)
            {
                AddWarning(warning);
            }

            if (manifest is null)
            {
                AddWarning($"Manifest in '{directoryName}' is invalid: {parseError}");
                entries.Add(new ModEntry
                {
                    Root = normalizedRoots.FirstOrDefault(root => IsUnderRoot(root, candidate.Directory)) ?? normalizedRoots.FirstOrDefault() ?? string.Empty,
                    Directory = candidate.Directory,
                    DirectoryName = directoryName,
                    ManifestPath = candidate.ManifestPath,
                    HasManifest = hasManifest,
                    ManifestValid = false,
                    ParseError = parseError,
                });
                continue;
            }

            bool? entryDllPresent = null;
            if (!string.IsNullOrWhiteSpace(manifest.EntryDll))
            {
                entryDllPresent = candidate.DllPath is not null && File.Exists(candidate.DllPath);
                if (entryDllPresent == false)
                {
                    AddWarning($"Mod '{manifest.Name}' declares EntryDll '{manifest.EntryDll}' but the file is missing.");
                }
            }

            if (candidate.Errors.Count > 0 && entryDllPresent != false)
            {
                foreach (var error in candidate.Errors)
                {
                    AddWarning($"Mod '{manifest.Name}': {error}");
                }
            }

            entries.Add(new ModEntry
            {
                Root = normalizedRoots.FirstOrDefault(root => IsUnderRoot(root, candidate.Directory)) ?? normalizedRoots.FirstOrDefault() ?? string.Empty,
                Directory = candidate.Directory,
                DirectoryName = directoryName,
                ManifestPath = candidate.ManifestPath,
                HasManifest = hasManifest,
                ManifestValid = manifestValid,
                ParseError = parseError,
                Name = manifest.Name,
                Author = manifest.Author,
                Version = manifest.Version,
                UniqueId = manifest.UniqueID,
                EntryDll = manifest.EntryDll,
                EntryDllPresent = entryDllPresent,
                MinimumApiVersion = manifest.MinimumApiVersion,
                ContentPackFor = manifest.ContentPackFor?.UniqueID,
                Dependencies =
                [
                    .. manifest.Dependencies.Select(static dependency => new ModDependency
                    {
                        UniqueId = dependency.UniqueID,
                        MinimumVersion = dependency.MinimumVersion,
                        IsRequired = dependency.IsRequired,
                    }),
                ],
            });
        }

        return new ModsScanResult
        {
            Roots = normalizedRoots,
            Mods = entries,
            TotalEntries = entries.Count,
            ManifestCount = entries.Count(static entry => entry.HasManifest),
            MissingManifestCount = entries.Count(static entry => !entry.HasManifest),
            InvalidManifestCount = entries.Count(static entry => entry.HasManifest && !entry.ManifestValid),
            ContentPackCount = entries.Count(static entry => !string.IsNullOrEmpty(entry.ContentPackFor)),
            EntryDllMissingCount = entries.Count(static entry => entry.EntryDllPresent == false),
            Warnings = warnings,
            Errors = errors,
        };
    }

    private static IReadOnlyList<string> NormalizeDisplayRoots(IReadOnlyList<string> roots)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(PathComparer);
        foreach (var raw in roots)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var full = RepoLocator.TryGetFullPath(raw);
            if (full is not null && seen.Add(full))
            {
                result.Add(full);
            }
        }

        return result;
    }

    private static bool IsUnderRoot(string root, string directory)
    {
        if (string.Equals(root, directory, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            return true;
        }

        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return directory.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static bool TryExtractQuotedPath(string message, string prefix, out string path)
    {
        path = string.Empty;
        var trimmed = message.Trim();
        if (!trimmed.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var remainder = trimmed[prefix.Length..].Trim();
        var start = remainder.IndexOf('\'');
        if (start < 0)
        {
            return false;
        }

        var end = remainder.IndexOf('\'', start + 1);
        if (end < 0)
        {
            return false;
        }

        path = remainder[(start + 1)..end];
        return path.Length > 0;
    }
}
