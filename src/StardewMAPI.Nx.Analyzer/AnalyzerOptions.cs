namespace StardewMAPI.Nx.Analyzer;

/// <summary>Options controlling static mod analysis.</summary>
public sealed record AnalyzerOptions
{
    /// <summary>Read manifest.json from the assembly's folder and validate EntryDll.</summary>
    public bool ScanModFolder { get; init; } = true;

    /// <summary>Include additive Info issues (async, threads, file I/O, sockets, HTTP, etc.).</summary>
    public bool IncludeInformationalIssues { get; init; } = true;

    /// <summary>Allow Cecil to resolve base types from assemblies in the mod folder.</summary>
    public bool ResolveDependencies { get; init; } = true;

    /// <summary>
    /// Additional directories probed for referenced assemblies after the mod folder (before the
    /// auto-discovered mod-set DLL index); useful for cross-mod contract assemblies outside the mod set.
    /// </summary>
    public IReadOnlyList<string> SearchDirectories { get; init; } = [];

    public static AnalyzerOptions Default { get; } = new();
}
