namespace StardewMAPI.Nx.Analyzer.Models;

/// <summary>Attribute-based Harmony patch discovered on a patch class or method.</summary>
public sealed record HarmonyPatchInfo
{
    public required string PatchType { get; init; }
    public required string PatchMethod { get; init; }
    public string? TargetType { get; init; }
    public string? TargetMethod { get; init; }
    public HarmonyPatchKind Kind { get; init; }
    public IReadOnlyList<string> ArgumentTypes { get; init; } = [];
}
