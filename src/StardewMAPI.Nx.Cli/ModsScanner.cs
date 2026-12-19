using System.Text.Json;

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

internal static class ModsScanner
{
    private const long MaxManifestBytes = 1024 * 1024;
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    public static ModsScanResult Scan(IReadOnlyList<string> roots, CancellationToken ct = default)
    {
        var normalizedRoots = new List<string>();
        var seenRoots = new HashSet<string>(PathComparer);
        var entries = new List<ModEntry>();
        var warnings = new List<string>();
        var errors = new List<string>();

        foreach (var rawRoot in roots)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(rawRoot))
            {
                continue;
            }

            string rootFull;
            try
            {
                rootFull = Path.GetFullPath(rawRoot.Trim().Trim('"'));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
            {
                errors.Add($"Invalid mods root '{rawRoot}'.");
                continue;
            }

            if (!seenRoots.Add(rootFull))
            {
                continue;
            }

            normalizedRoots.Add(rootFull);
            if (!Directory.Exists(rootFull))
            {
                warnings.Add($"Mods root not found: {rootFull}");
                continue;
            }

            ScanRoot(rootFull, entries, warnings, ct);
        }

        var manifestCount = entries.Count(static entry => entry.HasManifest);
        var missingManifestCount = entries.Count(static entry => !entry.HasManifest);
        var invalidManifestCount = entries.Count(static entry => entry.HasManifest && !entry.ManifestValid);
        var contentPackCount = entries.Count(static entry => !string.IsNullOrEmpty(entry.ContentPackFor));
        var entryDllMissingCount = entries.Count(static entry => entry.EntryDllPresent == false);

        foreach (var duplicate in entries
                     .Where(static entry => !string.IsNullOrWhiteSpace(entry.UniqueId))
                     .GroupBy(static entry => entry.UniqueId!, StringComparer.OrdinalIgnoreCase)
                     .Where(static group => group.Count() > 1))
        {
            var directories = string.Join(", ", duplicate.Select(static entry => entry.DirectoryName));
            warnings.Add($"Duplicate mod UniqueID '{duplicate.Key}' found in: {directories}");
        }

        return new ModsScanResult
        {
            Roots = normalizedRoots,
            Mods = entries,
            TotalEntries = entries.Count,
            ManifestCount = manifestCount,
            MissingManifestCount = missingManifestCount,
            InvalidManifestCount = invalidManifestCount,
            ContentPackCount = contentPackCount,
            EntryDllMissingCount = entryDllMissingCount,
            Warnings = warnings,
            Errors = errors,
        };
    }

    private static void ScanRoot(string root, List<ModEntry> entries, List<string> warnings, CancellationToken ct)
    {
        if (File.Exists(Path.Combine(root, "manifest.json")))
        {
            entries.Add(InspectDirectory(root, root, warnings));
            return;
        }

        string[] directories;
        try
        {
            directories = Directory.EnumerateDirectories(root)
                .Where(static directory => !ShouldSkipDirectory(Path.GetFileName(directory)))
                .OrderBy(static directory => directory, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Could not enumerate mods root '{root}': {ex.Message}");
            return;
        }

        if (directories.Length == 0)
        {
            warnings.Add($"Mods root contains no mod folders or manifest.json: {root}");
            return;
        }

        foreach (var directory in directories)
        {
            ct.ThrowIfCancellationRequested();
            entries.Add(InspectDirectory(root, directory, warnings));
        }
    }

    private static bool ShouldSkipDirectory(string? name) =>
        string.IsNullOrEmpty(name) ||
        name.StartsWith('.') ||
        string.Equals(name, "__MACOSX", StringComparison.OrdinalIgnoreCase);

    private static ModEntry InspectDirectory(string root, string directory, List<string> warnings)
    {
        var directoryName = Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(directoryName))
        {
            directoryName = directory;
        }

        var manifestPath = Path.Combine(directory, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            warnings.Add($"Mod folder has no manifest.json: {directory}");
            return new ModEntry
            {
                Root = root,
                Directory = directory,
                DirectoryName = directoryName,
                HasManifest = false,
            };
        }

        try
        {
            var fileInfo = new FileInfo(manifestPath);
            if (fileInfo.Length > MaxManifestBytes)
            {
                var message = $"manifest.json exceeds {MaxManifestBytes} bytes.";
                warnings.Add($"Manifest in '{directoryName}' was skipped: {message}");
                return CreateInvalid(root, directory, directoryName, manifestPath, message);
            }

            var text = File.ReadAllText(manifestPath);
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                const string message = "manifest.json root must be a JSON object.";
                warnings.Add($"Manifest in '{directoryName}' is invalid: {message}");
                return CreateInvalid(root, directory, directoryName, manifestPath, message);
            }

            var rootElement = document.RootElement;
            var name = GetString(rootElement, "Name");
            var author = GetString(rootElement, "Author");
            var version = GetString(rootElement, "Version");
            var uniqueId = GetString(rootElement, "UniqueID");
            var entryDll = GetString(rootElement, "EntryDll");
            var minimumApiVersion = GetString(rootElement, "MinimumApiVersion");
            var contentPackFor = GetContentPackFor(rootElement);
            var dependencies = GetDependencies(rootElement);

            var missingFields = new List<string>();
            if (string.IsNullOrWhiteSpace(name))
            {
                missingFields.Add("Name");
            }

            if (string.IsNullOrWhiteSpace(version))
            {
                missingFields.Add("Version");
            }

            if (string.IsNullOrWhiteSpace(uniqueId))
            {
                missingFields.Add("UniqueID");
            }

            if (missingFields.Count > 0)
            {
                warnings.Add($"Manifest in '{directoryName}' is missing required field(s): {string.Join(", ", missingFields)}.");
            }

            bool? entryDllPresent = null;
            if (!string.IsNullOrWhiteSpace(entryDll))
            {
                entryDllPresent = IsEntryDllPresent(directory, entryDll);
                if (entryDllPresent == false)
                {
                    warnings.Add($"Mod '{name ?? directoryName}' declares EntryDll '{entryDll}' but the file is missing.");
                }
            }
            else if (string.IsNullOrWhiteSpace(contentPackFor))
            {
                warnings.Add($"Mod '{name ?? directoryName}' has no EntryDll and is not a content pack (no ContentPackFor).");
            }

            return new ModEntry
            {
                Root = root,
                Directory = directory,
                DirectoryName = directoryName,
                ManifestPath = manifestPath,
                HasManifest = true,
                ManifestValid = true,
                Name = name,
                Author = author,
                Version = version,
                UniqueId = uniqueId,
                EntryDll = entryDll,
                EntryDllPresent = entryDllPresent,
                MinimumApiVersion = minimumApiVersion,
                ContentPackFor = contentPackFor,
                Dependencies = dependencies,
            };
        }
        catch (JsonException ex)
        {
            warnings.Add($"Invalid manifest.json in '{directoryName}': {ex.Message}");
            return CreateInvalid(root, directory, directoryName, manifestPath, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Could not read manifest.json in '{directoryName}': {ex.Message}");
            return CreateInvalid(root, directory, directoryName, manifestPath, ex.Message);
        }
    }

    private static ModEntry CreateInvalid(
        string root,
        string directory,
        string directoryName,
        string manifestPath,
        string error) =>
        new()
        {
            Root = root,
            Directory = directory,
            DirectoryName = directoryName,
            ManifestPath = manifestPath,
            HasManifest = true,
            ManifestValid = false,
            ParseError = error,
        };

    private static bool IsEntryDllPresent(string directory, string entryDll)
    {
        try
        {
            var directoryFull = Path.GetFullPath(directory);
            var separator = Path.DirectorySeparatorChar;
            var prefix = directoryFull.EndsWith(separator) ? directoryFull : directoryFull + separator;
            var candidate = Path.GetFullPath(Path.Combine(directoryFull, entryDll));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!candidate.StartsWith(prefix, comparison))
            {
                return false;
            }

            return File.Exists(candidate);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? GetContentPackFor(JsonElement root)
    {
        if (!TryGetProperty(root, "ContentPackFor", out var contentPackFor) || contentPackFor.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var uniqueId = GetString(contentPackFor, "UniqueID");
        return string.IsNullOrWhiteSpace(uniqueId) ? null : uniqueId;
    }

    private static IReadOnlyList<ModDependency> GetDependencies(JsonElement root)
    {
        if (!TryGetProperty(root, "Dependencies", out var dependenciesElement) ||
            dependenciesElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var dependencies = new List<ModDependency>();
        foreach (var item in dependenciesElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var uniqueId = GetString(item, "UniqueID");
            if (string.IsNullOrWhiteSpace(uniqueId))
            {
                continue;
            }

            var minimumVersion = GetString(item, "MinimumVersion");
            var isRequired = true;
            if (TryGetProperty(item, "IsRequired", out var requiredElement))
            {
                if (requiredElement.ValueKind == JsonValueKind.False)
                {
                    isRequired = false;
                }
                else if (requiredElement.ValueKind == JsonValueKind.True)
                {
                    isRequired = true;
                }
            }

            dependencies.Add(new ModDependency
            {
                UniqueId = uniqueId,
                MinimumVersion = minimumVersion,
                IsRequired = isRequired,
            });
        }

        return dependencies;
    }

    private static string? GetString(JsonElement element, string name)
    {
        if (!TryGetProperty(element, name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return value.GetString();
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
