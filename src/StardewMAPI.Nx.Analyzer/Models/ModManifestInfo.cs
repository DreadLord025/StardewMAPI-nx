namespace StardewMAPI.Nx.Analyzer.Models;

/// <summary>Selected fields from a SMAPI manifest.json found next to an analyzed assembly.</summary>
public sealed record ModManifestInfo
{
    public required string ManifestPath { get; init; }
    public string? Name { get; init; }
    public string? Author { get; init; }
    public string? Version { get; init; }
    public string? UniqueId { get; init; }
    public string? EntryDll { get; init; }
    public string? MinimumApiVersion { get; init; }
    public string? ContentPackFor { get; init; }
    public string? ContentPackForMinimumVersion { get; init; }
    public IReadOnlyList<string> Dependencies { get; init; } = [];
}
