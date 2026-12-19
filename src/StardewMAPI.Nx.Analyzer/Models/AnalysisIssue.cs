namespace StardewMAPI.Nx.Analyzer.Models;

/// <summary>A single finding produced by the analyzer.</summary>
public sealed record AnalysisIssue(IssueSeverity Severity, string Code, string Message);
