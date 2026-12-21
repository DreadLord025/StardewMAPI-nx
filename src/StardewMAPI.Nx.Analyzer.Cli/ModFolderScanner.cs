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
        var seenInputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var manifestPaths = Directory
            .EnumerateFiles(fullDirectory, "manifest.json", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.Ordinal)
            .ToList();

        if (manifestPaths.Count == 0)
        {
            foreach (var dllPath in Directory
                         .EnumerateFiles(fullDirectory, "*.dll", SearchOption.AllDirectories)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(path => path, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (seenInputs.Add(Path.GetFullPath(dllPath)))
                {
                    reports.Add(analyzer.Analyze(dllPath, options, cancellationToken));
                }
            }

            return reports;
        }

        foreach (var manifestPath in manifestPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var report = analyzer.AnalyzeManifest(manifestPath, options, cancellationToken);
            if (seenInputs.Add(report.AssemblyPath))
            {
                reports.Add(report);
            }
        }

        return reports;
    }
}
