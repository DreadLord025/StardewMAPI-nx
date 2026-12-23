namespace StardewMAPI.Nx.Analyzer.Models;

/// <summary>Structured static compatibility report for one mod DLL or manifest-only mod folder.</summary>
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
    public IReadOnlyList<ApiProxyRequest> ApiProxyRequests { get; init; } = [];

    public bool UsesReflectionEmit { get; init; }

    /// <summary>True when any System.Reflection.Emit.* type/assembly is referenced, including ILGeneration-only transpiler metadata types.</summary>
    public bool UsesReflectionEmitTypeReferences { get; init; }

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

    /// <summary>Classification of the analyzed target (code mod, content pack, asset-only folder, non-mod assembly).</summary>
    public ModKind Kind { get; init; } = ModKind.Unknown;

    /// <summary>Size/content summary of the mod folder, when a folder could be scanned.</summary>
    public ModFolderInfo? Folder { get; init; }

    public IReadOnlyList<AnalysisIssue> Issues { get; init; } = [];

    public ModManifestInfo? Manifest { get; init; }
    public bool? ManifestEntryDllMatches { get; init; }

    /// <summary>Decision-oriented verdict mapped from <see cref="CompatibilityLevel"/>.</summary>
    public GateVerdict Verdict => CompatibilityLevel switch
    {
        CompatibilityLevel.Green => GateVerdict.Pass,
        CompatibilityLevel.Amber => GateVerdict.Warn,
        CompatibilityLevel.Red => GateVerdict.Fail,
        _ => GateVerdict.Unknown,
    };

    /// <summary>What the offline bake pipeline can do with this mod.</summary>
    public BakeDecision BakeDecision => Kind switch
    {
        ModKind.SmapiCodeMod => Verdict switch
        {
            GateVerdict.Pass => BakeDecision.Bakeable,
            GateVerdict.Warn => BakeDecision.BakeableWithWarnings,
            GateVerdict.Fail => BakeDecision.Blocked,
            _ => BakeDecision.Unknown,
        },
        ModKind.ContentPack => Verdict == GateVerdict.Fail ? BakeDecision.Blocked : BakeDecision.ContentPack,
        ModKind.AssetOnly => Verdict == GateVerdict.Fail ? BakeDecision.Blocked : BakeDecision.NoCode,
        ModKind.NonModAssembly => BakeDecision.NotAMod,
        _ => Verdict == GateVerdict.Fail ? BakeDecision.Blocked : BakeDecision.Unknown,
    };

    /// <summary>Per-gate evaluation computed from <see cref="Issues"/>, in <see cref="AnalysisGates.All"/> order.</summary>
    public IReadOnlyList<GateResult> Gates => AnalysisGates.Evaluate(Issues);

    /// <summary>Number of Harmony attribute patches of the given kind.</summary>
    public int CountHarmonyPatches(HarmonyPatchKind kind) => HarmonyPatches.Count(patch => patch.Kind == kind);
}
