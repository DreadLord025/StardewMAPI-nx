namespace StardewMAPI.Nx.Analyzer.Models;

/// <summary>A desktop-only / unsupported API reference detected in metadata or IL.</summary>
public sealed record UnsupportedApiUsage
{
    public required string Api { get; init; }
    public required string Category { get; init; }
    public string? Member { get; init; }
    public string? UsedByType { get; init; }
    public string? UsedByMethod { get; init; }
    public string? Description { get; init; }
    public IssueSeverity Severity { get; init; } = IssueSeverity.Error;

    /// <summary>True when the usage is a P/Invoke declaration (native gate) rather than an API/assembly reference.</summary>
    public bool IsNativeImport { get; init; }
}
