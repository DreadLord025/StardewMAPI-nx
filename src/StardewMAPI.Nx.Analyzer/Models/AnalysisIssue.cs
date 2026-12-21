namespace StardewMAPI.Nx.Analyzer.Models;

/// <summary>A single structured finding produced by the analyzer.</summary>
/// <param name="Severity">Finding severity (Error fails the mod gate, Warning warns, Info is advisory).</param>
/// <param name="Code">Stable machine-readable finding code.</param>
/// <param name="Message">Human-readable explanation of what was detected and why it matters.</param>
/// <param name="Recommendation">Optional actionable fix or next step.</param>
/// <param name="Gate">Compatibility gate id (see <see cref="AnalysisGates"/>) this finding belongs to.</param>
public sealed record AnalysisIssue(
    IssueSeverity Severity,
    string Code,
    string Message,
    string? Recommendation = null,
    string? Gate = null);
