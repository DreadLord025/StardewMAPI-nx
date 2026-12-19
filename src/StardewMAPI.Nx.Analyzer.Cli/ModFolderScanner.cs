using System.Text.Json;
using StardewMAPI.Nx.Analyzer.Models;

namespace StardewMAPI.Nx.Analyzer.Cli;

internal static class ModFolderScanner
{
    public static IReadOnlyList<ModAnalysisReport> ScanDirectory(
        string modsDirectory,
        AnalyzerOptions options,
        CancellationToken cancellationToken = default)
    {
        var fullDirectory = Path.GetFullPath(modsDirectory);
        var analyzer = new ModAnalyzer();
        var reports = new List<ModAnalysisReport>();
        var seenAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var manifestPaths = Directory
            .EnumerateFiles(fullDirectory, "manifest.json", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (manifestPaths.Count == 0)
        {
            foreach (var dllPath in Directory
                         .EnumerateFiles(fullDirectory, "*.dll", SearchOption.AllDirectories)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (seenAssemblies.Add(Path.GetFullPath(dllPath)))
                {
                    reports.Add(analyzer.Analyze(dllPath, options, cancellationToken));
                }
            }

            return reports;
        }

        foreach (var manifestPath in manifestPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = TryReadManifest(manifestPath);
            if (result.Issue is not null)
            {
                reports.Add(CreateSyntheticReport(manifestPath, result.Issue));
                continue;
            }

            if (string.IsNullOrWhiteSpace(result.EntryDll))
            {
                var issue = new AnalysisIssue(
                    IssueSeverity.Info,
                    "MANIFEST_NO_ENTRY_DLL",
                    $"Manifest '{manifestPath}' has no EntryDll; content-only mods have no DLL to analyze.");
                reports.Add(CreateSyntheticReport(manifestPath, issue));
                continue;
            }

            var directory = Path.GetDirectoryName(manifestPath) ?? fullDirectory;
            var assemblyPath = Path.GetFullPath(Path.Combine(directory, result.EntryDll.Trim()));
            if (!seenAssemblies.Add(assemblyPath))
            {
                continue;
            }

            reports.Add(analyzer.Analyze(assemblyPath, options, cancellationToken));
        }

        return reports;
    }

    private static ManifestScanResult TryReadManifest(string manifestPath)
    {
        try
        {
            using var document = JsonDocument.Parse(
                File.ReadAllText(manifestPath),
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });
            var root = document.RootElement;
            if (root.ValueKind is not JsonValueKind.Object)
            {
                return ManifestScanResult.FromIssue(new AnalysisIssue(
                    IssueSeverity.Error,
                    "MANIFEST_INVALID",
                    $"Manifest '{manifestPath}' is not a JSON object."));
            }

            if (!TryGetProperty(root, "EntryDll", out var entryDllElement)
                || entryDllElement.ValueKind is not JsonValueKind.String)
            {
                return new ManifestScanResult(null, null);
            }

            return new ManifestScanResult(entryDllElement.GetString(), null);
        }
        catch (JsonException ex)
        {
            return ManifestScanResult.FromIssue(new AnalysisIssue(
                IssueSeverity.Error,
                "MANIFEST_INVALID",
                $"Manifest '{manifestPath}' contains invalid JSON: {ex.Message}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ManifestScanResult.FromIssue(new AnalysisIssue(
                IssueSeverity.Error,
                "MANIFEST_UNREADABLE",
                $"Could not read manifest '{manifestPath}': {ex.Message}"));
        }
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

    private static ModAnalysisReport CreateSyntheticReport(string manifestPath, AnalysisIssue issue)
    {
        var folder = Path.GetDirectoryName(manifestPath);
        var folderName = string.IsNullOrEmpty(folder) ? null : Path.GetFileName(folder);

        return new ModAnalysisReport
        {
            AssemblyPath = manifestPath,
            AssemblyName = string.IsNullOrEmpty(folderName) ? "manifest.json" : folderName,
            CompatibilityLevel = CompatibilityLevel.Unknown,
            Issues = [issue],
        };
    }

    private sealed record ManifestScanResult(string? EntryDll, AnalysisIssue? Issue)
    {
        public static ManifestScanResult FromIssue(AnalysisIssue issue) => new(null, issue);
    }
}
