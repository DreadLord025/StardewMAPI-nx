using StardewMAPI.Nx.Analyzer.Models;

namespace StardewMAPI.Nx.Analyzer.Internal;

internal static class IssueOrdering
{
    /// <summary>Deterministic finding order: severity descending, then gate, code, message, recommendation.</summary>
    public static List<AnalysisIssue> Sort(IEnumerable<AnalysisIssue> issues) =>
        issues
            .OrderByDescending(issue => issue.Severity)
            .ThenBy(issue => issue.Gate ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(issue => issue.Code, StringComparer.Ordinal)
            .ThenBy(issue => issue.Message, StringComparer.Ordinal)
            .ThenBy(issue => issue.Recommendation ?? string.Empty, StringComparer.Ordinal)
            .ToList();
}
