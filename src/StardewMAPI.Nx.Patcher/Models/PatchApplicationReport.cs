namespace StardewMAPI.Nx.Patcher;

/// <summary>Options for <see cref="PatchApplier.Apply"/>.</summary>
public sealed class PatchApplyOptions
{
    public IReadOnlyList<string> ModAssemblyPaths { get; init; } = [];

    public IReadOnlyList<string> TargetDirectories { get; init; } = [];

    public string OutputDirectory { get; init; } = "";
}

/// <summary>One scanned patch plus the outcome of trying to apply it offline.</summary>
public sealed class PatchApplicationEntry
{
    public HarmonyPatchInfo Patch { get; set; } = new();

    public string? ResolvedTargetType { get; set; }

    public string? ResolvedTargetMethod { get; set; }

    public string? TargetAssemblyPath { get; set; }

    public string? OutputAssemblyPath { get; set; }

    public string Reason { get; set; } = "";

    public List<string> Warnings { get; set; } = [];
}

/// <summary>JSON-friendly report of one offline patch application run.</summary>
public sealed class PatchApplicationReport
{
    public DateTimeOffset GeneratedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public List<string> ModAssemblies { get; set; } = [];

    public List<string> TargetDirectories { get; set; } = [];

    public string OutputDirectory { get; set; } = "";

    public List<PatchApplicationEntry> Applied { get; set; } = [];

    public List<PatchApplicationEntry> Skipped { get; set; } = [];

    public List<PatchApplicationEntry> Unsupported { get; set; } = [];

    /// <summary>Dynamic Harmony calls detected by the scanner; never applied offline.</summary>
    public List<HarmonyDynamicCallInfo> DynamicCalls { get; set; } = [];

    public List<string> TargetAssembliesWritten { get; set; } = [];

    public List<string> Errors { get; set; } = [];

    public int AppliedCount => Applied.Count;

    public int SkippedCount => Skipped.Count;

    public int UnsupportedCount => Unsupported.Count;
}
