namespace StardewMAPI.Nx.Analyzer.Models;

/// <summary>A direct IL call to a runtime Harmony patching/unpatching method.</summary>
public sealed record DynamicHarmonyCall
{
    public required string DeclaringType { get; init; }
    public required string MethodName { get; init; }
    public string? Signature { get; init; }
    public required string CallerType { get; init; }
    public required string CallerMethod { get; init; }
    public int IlOffset { get; init; }
}
