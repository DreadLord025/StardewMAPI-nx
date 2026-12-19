using StardewMAPI.Nx.Analyzer;
using StardewMAPI.Nx.Analyzer.Models;
using StardewMAPI.Nx.Core;

namespace StardewMAPI.Nx.Cli;

/// <summary>
/// Shared adapter over the Core/Analyzer libraries used by <c>analyze</c>, <c>mods validate</c>,
/// <c>plan</c> and <c>build</c>.
/// </summary>
internal static class ModAnalysisService
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    public static AnalyzerOptions CreateOptions(bool includeInformationalIssues) =>
        new()
        {
            ScanModFolder = true,
            IncludeInformationalIssues = includeInformationalIssues,
        };

    public static IReadOnlyList<ModAnalysisReport> AnalyzeAssemblies(
        IEnumerable<string> assemblyPaths,
        bool includeInformationalIssues,
        CancellationToken ct = default)
    {
        var analyzer = new ModAnalyzer();
        var options = CreateOptions(includeInformationalIssues);
        var seen = new HashSet<string>(PathComparer);
        var reports = new List<ModAnalysisReport>();

        foreach (var rawPath in assemblyPaths)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            var fullPath = RepoLocator.TryGetFullPath(rawPath) ?? rawPath.Trim();
            if (!seen.Add(fullPath))
            {
                continue;
            }

            reports.Add(analyzer.Analyze(fullPath, options, ct));
        }

        return reports;
    }

    public static IReadOnlyList<ModAnalysisReport> AnalyzeMods(
        IEnumerable<ModCandidate> candidates,
        bool includeInformationalIssues,
        CancellationToken ct = default)
    {
        var paths = candidates
            .Select(static candidate => candidate.DllPath)
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(static path => path!)
            .ToArray();
        return AnalyzeAssemblies(paths, includeInformationalIssues, ct);
    }

    public static bool IsIoErrorIssue(AnalysisIssue issue) =>
        issue.Severity == IssueSeverity.Error &&
        issue.Code is "FILE_NOT_FOUND" or "INVALID_PATH";

    public static bool HasIoError(ModAnalysisReport report) =>
        report.Issues.Any(IsIoErrorIssue);
}
