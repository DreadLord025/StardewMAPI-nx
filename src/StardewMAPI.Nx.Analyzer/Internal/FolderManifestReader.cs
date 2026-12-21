using System.Text.Json;
using StardewMAPI.Nx.Analyzer.Models;

namespace StardewMAPI.Nx.Analyzer.Internal;

internal sealed record ManifestReadResult(
    ModManifestInfo? Manifest,
    bool? EntryDllMatches,
    IReadOnlyList<AnalysisIssue> Issues);

internal static class FolderManifestReader
{
    public const string ManifestFileName = "manifest.json";

    /// <summary>Read manifest.json next to an analyzed assembly and check EntryDll matching.</summary>
    public static ManifestReadResult TryRead(string assemblyPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var directory = Path.GetDirectoryName(assemblyPath);
        if (string.IsNullOrEmpty(directory))
        {
            return Empty;
        }

        var manifestPath = Path.Combine(directory, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            return Empty;
        }

        var result = ReadFile(manifestPath, IssueSeverity.Warning, cancellationToken);
        if (result.Manifest is null)
        {
            return result;
        }

        var manifest = result.Manifest;
        var issues = new List<AnalysisIssue>(result.Issues);
        bool? matches = null;
        if (string.IsNullOrWhiteSpace(manifest.EntryDll))
        {
            issues.Add(new AnalysisIssue(
                IssueSeverity.Warning,
                "MANIFEST_NO_ENTRY_DLL",
                $"Manifest '{manifestPath}' does not declare an EntryDll; this is probably a content pack or an incomplete manifest.",
                "Add EntryDll for a code mod, or declare ContentPackFor for a content pack.",
                AnalysisGates.Manifest));
        }
        else
        {
            var assemblyFileName = Path.GetFileName(assemblyPath);
            var manifestEntryName = Path.GetFileName(manifest.EntryDll.Trim().Replace('\\', '/'));
            matches = string.Equals(assemblyFileName, manifestEntryName, StringComparison.OrdinalIgnoreCase);
            if (matches is false)
            {
                issues.Add(new AnalysisIssue(
                    IssueSeverity.Warning,
                    "ENTRY_DLL_MISMATCH",
                    $"Manifest EntryDll '{manifest.EntryDll}' does not match analyzed assembly '{assemblyFileName}'.",
                    "Set manifest EntryDll to the analyzed DLL file name.",
                    AnalysisGates.Manifest));
            }
        }

        return new ManifestReadResult(manifest, matches, issues);
    }

    /// <summary>Read a manifest.json file on its own (without an analyzed assembly context).</summary>
    public static ManifestReadResult ReadManifestFile(
        string manifestPath,
        IssueSeverity errorSeverity,
        CancellationToken cancellationToken) =>
        ReadFile(manifestPath, errorSeverity, cancellationToken);

    private static ManifestReadResult ReadFile(
        string manifestPath,
        IssueSeverity errorSeverity,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string json;
        try
        {
            json = File.ReadAllText(manifestPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var issue = new AnalysisIssue(
                errorSeverity,
                "MANIFEST_UNREADABLE",
                $"Could not read manifest '{manifestPath}': {ex.Message}",
                "Check file permissions and encoding for manifest.json.",
                AnalysisGates.Manifest);
            return new ManifestReadResult(null, null, [issue]);
        }

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using var document = JsonDocument.Parse(
                json,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });
            var root = document.RootElement;
            if (root.ValueKind is not JsonValueKind.Object)
            {
                var issue = new AnalysisIssue(
                    errorSeverity,
                    "MANIFEST_INVALID",
                    $"Manifest '{manifestPath}' is not a JSON object.",
                    "Fix manifest.json so its root is a JSON object.",
                    AnalysisGates.Manifest);
                return new ManifestReadResult(null, null, [issue]);
            }

            var entryDll = GetString(root, "EntryDll");
            var dependencies = ReadDependencies(root);
            var (contentPackFor, contentPackForMinimumVersion) = ReadContentPackFor(root);
            var manifest = new ModManifestInfo
            {
                ManifestPath = manifestPath,
                Name = GetString(root, "Name"),
                Author = GetString(root, "Author"),
                Version = GetString(root, "Version"),
                UniqueId = GetString(root, "UniqueID"),
                EntryDll = entryDll,
                MinimumApiVersion = GetString(root, "MinimumApiVersion"),
                ContentPackFor = contentPackFor,
                ContentPackForMinimumVersion = contentPackForMinimumVersion,
                Dependencies = dependencies,
            };

            return new ManifestReadResult(manifest, null, []);
        }
        catch (JsonException ex)
        {
            var issue = new AnalysisIssue(
                errorSeverity,
                "MANIFEST_INVALID",
                $"Manifest '{manifestPath}' contains invalid JSON: {ex.Message}",
                "Fix manifest.json syntax (valid JSON object).",
                AnalysisGates.Manifest);
            return new ManifestReadResult(null, null, [issue]);
        }
    }

    private static ManifestReadResult Empty { get; } = new(null, null, []);

    private static string? GetString(JsonElement element, string propertyName)
    {
        if (!TryGetProperty(element, propertyName, out var value) || value.ValueKind is not JsonValueKind.String)
        {
            return null;
        }

        return value.GetString();
    }

    private static (string? UniqueId, string? MinimumVersion) ReadContentPackFor(JsonElement root)
    {
        if (!TryGetProperty(root, "ContentPackFor", out var contentPackFor))
        {
            return (null, null);
        }

        if (contentPackFor.ValueKind == JsonValueKind.Object)
        {
            return (GetString(contentPackFor, "UniqueID"), GetString(contentPackFor, "MinimumVersion"));
        }

        return contentPackFor.ValueKind == JsonValueKind.String
            ? (contentPackFor.GetString(), null)
            : (null, null);
    }

    private static IReadOnlyList<string> ReadDependencies(JsonElement root)
    {
        if (!TryGetProperty(root, "Dependencies", out var dependencies) || dependencies.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<string>();
        foreach (var item in dependencies.EnumerateArray())
        {
            var id = item.ValueKind switch
            {
                JsonValueKind.String => item.GetString(),
                JsonValueKind.Object => GetString(item, "UniqueID"),
                _ => null,
            };

            if (!string.IsNullOrWhiteSpace(id))
            {
                result.Add(id);
            }
        }

        return result;
    }

    private static bool TryGetProperty(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.TryGetProperty(propertyName, out value))
        {
            return true;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
