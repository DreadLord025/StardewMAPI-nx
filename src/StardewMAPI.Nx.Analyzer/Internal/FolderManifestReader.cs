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

        cancellationToken.ThrowIfCancellationRequested();

        string json;
        try
        {
            json = File.ReadAllText(manifestPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var issue = new AnalysisIssue(
                IssueSeverity.Warning,
                "MANIFEST_UNREADABLE",
                $"Could not read manifest '{manifestPath}': {ex.Message}");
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
                    IssueSeverity.Warning,
                    "MANIFEST_INVALID",
                    $"Manifest '{manifestPath}' is not a JSON object.");
                return new ManifestReadResult(null, null, [issue]);
            }

            var entryDll = GetString(root, "EntryDll");
            var dependencies = ReadDependencies(root);
            var manifest = new ModManifestInfo
            {
                ManifestPath = manifestPath,
                Name = GetString(root, "Name"),
                Author = GetString(root, "Author"),
                Version = GetString(root, "Version"),
                UniqueId = GetString(root, "UniqueID"),
                EntryDll = entryDll,
                MinimumApiVersion = GetString(root, "MinimumApiVersion"),
                Dependencies = dependencies,
            };

            var issues = new List<AnalysisIssue>();
            bool? matches = null;
            if (string.IsNullOrWhiteSpace(entryDll))
            {
                issues.Add(new AnalysisIssue(
                    IssueSeverity.Warning,
                    "MANIFEST_NO_ENTRY_DLL",
                    $"Manifest '{manifestPath}' does not declare an EntryDll; this is probably a content pack or an incomplete manifest."));
            }
            else
            {
                var assemblyFileName = Path.GetFileName(assemblyPath);
                matches = string.Equals(assemblyFileName, entryDll.Trim(), StringComparison.OrdinalIgnoreCase);
                if (matches is false)
                {
                    issues.Add(new AnalysisIssue(
                        IssueSeverity.Warning,
                        "ENTRY_DLL_MISMATCH",
                        $"Manifest EntryDll '{entryDll}' does not match analyzed assembly '{assemblyFileName}'."));
                }
            }

            return new ManifestReadResult(manifest, matches, issues);
        }
        catch (JsonException ex)
        {
            var issue = new AnalysisIssue(
                IssueSeverity.Warning,
                "MANIFEST_INVALID",
                $"Manifest '{manifestPath}' contains invalid JSON: {ex.Message}");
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

    private static IReadOnlyList<string> ReadDependencies(JsonElement root)
    {
        if (!TryGetProperty(root, "Dependencies", out var dependencies) || dependencies.ValueKind is not JsonValueKind.Array)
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
