namespace StardewMAPI.Nx.Patcher;

/// <summary>Options for <see cref="PatchApplier.Apply"/>.</summary>
public sealed class PatchApplyOptions
{
    public IReadOnlyList<string> ModAssemblyPaths { get; init; } = [];

    public IReadOnlyList<string> TargetDirectories { get; init; } = [];

    public string OutputDirectory { get; init; } = "";

    /// <summary>
    /// Opt-in: execute <c>[HarmonyTranspiler]</c> methods at build time in the out-of-process
    /// <c>StardewMAPI.Nx.TranspilerHost</c> worker (real Lib.Harmony 2.3.3 on the .NET 8 runtime) and
    /// import the resulting IL into the target method. When false (the default) transpilers stay
    /// <c>unsupported</c> and application behavior is unchanged.
    /// </summary>
    public bool EnableTranspilers { get; init; }

    /// <summary>Optional explicit path to <c>StardewMAPI.Nx.TranspilerHost.dll</c>.</summary>
    public string? TranspilerHostPath { get; init; }

    /// <summary>Per-target transpiler worker timeout in seconds (default 30).</summary>
    public int TranspilerTimeoutSeconds { get; init; } = 30;

    /// <summary>
    /// Extra directories probed by the transpiler host when it resolves mod dependencies of a
    /// transpiler (for example the SMAPI build directory containing <c>StardewModdingAPI.dll</c>).
    /// Target and mod assembly directories are always probed.
    /// </summary>
    public IReadOnlyList<string> TranspilerProbeDirectories { get; init; } = [];

    /// <summary>
    /// Optional mods root used to map mod assemblies to manifest UniqueIDs (Harmony owner IDs) for
    /// <c>[HarmonyBefore]</c>/<c>[HarmonyAfter]</c> ordering. When omitted, manifests found next to the
    /// mod assemblies are used.
    /// </summary>
    public string? ModsDirectory { get; init; }
}

/// <summary>One transpiler chain step recorded on an applied transpiler entry.</summary>
public sealed class TranspilerStepInfo
{
    public string Transpiler { get; set; } = "";

    public int Before { get; set; }

    public int After { get; set; }

    public bool ReturnedNull { get; set; }
}

/// <summary>Diagnostics for one transpiler host run (report-only; not part of the baked plan).</summary>
public sealed class TranspilerRunInfo
{
    public string Host { get; set; } = "";

    public string HostPath { get; set; } = "";

    public string? HarmonyVersion { get; set; }

    public string? Runtime { get; set; }

    public int InstructionsBefore { get; set; }

    public int InstructionsAfter { get; set; }

    public int ExceptionHandlers { get; set; }

    public int NewLocals { get; set; }

    /// <summary>Mixed int/float arithmetic conversions inserted to make the transpiled IL verifiable.</summary>
    public int RepairedConversions { get; set; }

    public long DurationMs { get; set; }

    public List<TranspilerStepInfo> Steps { get; set; } = [];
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

    /// <summary>Set on applied transpiler entries: worker/host diagnostics for the transpiler chain.</summary>
    public TranspilerRunInfo? TranspilerRun { get; set; }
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

    /// <summary>Patched copies of mod assemblies (with generated forwarders) written under <c>&lt;output-dir&gt;/mods</c>; input mod DLLs are never modified.</summary>
    public List<string> ModAssembliesWritten { get; set; } = [];

    /// <summary>Map of each written patched mod copy (<see cref="ModAssembliesWritten"/>) to its original input mod DLL path.</summary>
    public Dictionary<string, string> ModAssemblySources { get; set; } = [];

    public List<string> Warnings { get; set; } = [];

    public List<string> Errors { get; set; } = [];

    public int AppliedCount => Applied.Count;

    public int SkippedCount => Skipped.Count;

    public int UnsupportedCount => Unsupported.Count;

    /// <summary>Whether the offline transpiler host was enabled for this run.</summary>
    public bool TranspilersEnabled { get; set; }

    public int TranspilerAppliedCount => Applied.Count(e => e.Patch.PatchKind == PatchKind.Transpiler);

    public int TranspilerSkippedCount => Skipped.Count(e => e.Patch.PatchKind == PatchKind.Transpiler);

    public int TranspilerUnsupportedCount => Unsupported.Count(e => e.Patch.PatchKind == PatchKind.Transpiler);
}
