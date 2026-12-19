namespace StardewMAPI.Nx.Analyzer.Models;

/// <summary>Static compatibility report for one mod DLL.</summary>
public sealed record ModAnalysisReport
{
    public required string AssemblyPath { get; init; }
    public string? AssemblyName { get; init; }
    public string? TargetFrameworkAttribute { get; init; }
    public bool IsSmapiMod { get; init; }

    /// <summary>True when assembly/type references point at StardewModdingAPI or SwitchSMAPI.</summary>
    public bool ReferencesSmapi { get; init; }

    public IReadOnlyList<ModTypeInfo> ModTypes { get; init; } = [];
    public bool HasEntryMethod { get; init; }
    public string? EntryType { get; init; }
    public string? EntryMethod { get; init; }
    public IReadOnlyList<string> ReferencedAssemblies { get; init; } = [];
    public IReadOnlyList<HarmonyPatchInfo> HarmonyPatches { get; init; } = [];
    public IReadOnlyList<DynamicHarmonyCall> DynamicHarmonyCalls { get; init; } = [];

    public bool UsesReflectionEmit { get; init; }
    public bool UsesDynamicMethod { get; init; }
    public bool UsesTypeBuilder { get; init; }
    public bool UsesAssemblyBuilder { get; init; }

    public IReadOnlyList<PInvokeImport> PInvokeImports { get; init; } = [];
    public IReadOnlyList<UnsupportedApiUsage> UnsupportedApis { get; init; } = [];

    public bool UsesContentPatcher { get; init; }
    public bool UsesSpaceCore { get; init; }
    public bool UsesPyTK { get; init; }

    public bool UsesAsync { get; init; }
    public bool UsesThreads { get; init; }
    public bool UsesFileIo { get; init; }
    public bool UsesSocket { get; init; }
    public bool UsesHttp { get; init; }

    public CompatibilityLevel CompatibilityLevel { get; init; } = CompatibilityLevel.Unknown;
    public IReadOnlyList<AnalysisIssue> Issues { get; init; } = [];

    public ModManifestInfo? Manifest { get; init; }
    public bool? ManifestEntryDllMatches { get; init; }
}
