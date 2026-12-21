namespace StardewMAPI.Nx.Analyzer.Models;

/// <summary>Verdict totals across all mods in a report.</summary>
public sealed record ModVerdictCounts
{
    public int Pass { get; init; }
    public int Warn { get; init; }
    public int Fail { get; init; }
    public int Unknown { get; init; }
    public int Total => Pass + Warn + Fail + Unknown;
}

/// <summary>User-facing compatibility report for a set of analyzed mods.</summary>
public sealed record ModSetReport
{
    /// <summary>Report schema identifier.</summary>
    public string Schema { get; init; } = "stardewmapi-nx.analyzer-report/1";

    /// <summary>Overall gate verdict across all scanned mods (Fail &gt; Warn &gt; Pass &gt; Unknown).</summary>
    public GateVerdict OverallVerdict { get; init; } = GateVerdict.Unknown;

    /// <summary>Per-verdict mod counts.</summary>
    public ModVerdictCounts Counts { get; init; } = new();

    /// <summary>Mods that passed all gates and can be baked directly (sorted by display name).</summary>
    public IReadOnlyList<string> BakeableMods { get; init; } = [];

    /// <summary>Mods that are bakeable after reviewing warnings (sorted by display name).</summary>
    public IReadOnlyList<string> BakeableWithWarningsMods { get; init; } = [];

    /// <summary>Mods blocked by one or more gate errors (sorted by display name).</summary>
    public IReadOnlyList<string> BlockedMods { get; init; } = [];

    /// <summary>Mods with no AOT-compiled code: content packs and asset-only folders (sorted by display name).</summary>
    public IReadOnlyList<string> NoCodeMods { get; init; } = [];

    /// <summary>Assemblies/inputs that are not SMAPI mods (sorted by display name).</summary>
    public IReadOnlyList<string> NotModAssemblies { get; init; } = [];

    /// <summary>Deterministic suggested next steps.</summary>
    public IReadOnlyList<string> NextSteps { get; init; } = [];

    /// <summary>Full per-mod analysis reports, sorted deterministically by display name then path.</summary>
    public IReadOnlyList<ModAnalysisReport> Mods { get; init; } = [];
}
