namespace StardewMAPI.Nx.Analyzer.Models;

/// <summary>Information about a type deriving from the SMAPI/Switch-SMAPI Mod base class.</summary>
public sealed record ModTypeInfo
{
    public required string FullName { get; init; }
    public required string Name { get; init; }
    public required string BaseType { get; init; }
    public bool IsPublic { get; init; }
    public bool IsAbstract { get; init; }
    public bool HasEntryMethod { get; init; }
    public bool HasStaticConstructor { get; init; }
    public string? EntryMethodSignature { get; init; }
}
