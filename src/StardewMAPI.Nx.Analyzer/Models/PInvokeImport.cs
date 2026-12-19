namespace StardewMAPI.Nx.Analyzer.Models;

/// <summary>A native P/Invoke import declared by a mod method.</summary>
public sealed record PInvokeImport
{
    public required string MethodName { get; init; }
    public required string DeclaringType { get; init; }
    public required string ModuleName { get; init; }
    public string? EntryPoint { get; init; }
}
