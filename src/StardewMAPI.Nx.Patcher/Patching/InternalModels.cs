using Mono.Cecil;

namespace StardewMAPI.Nx.Patcher;

/// <summary>A target assembly loaded for patching, plus per-run bookkeeping.</summary>
internal sealed class TargetContext
{
    public required string SourcePath { get; init; }

    public AssemblyDefinition? Assembly { get; set; }

    public ModuleDefinition? Module { get; set; }

    public string? LoadError { get; set; }

    public string OutputPath { get; set; } = "";

    public bool Dirty { get; set; }

    public bool Failed { get; set; }

    public string? FailureReason { get; set; }

    public List<PatchApplicationEntry> AppliedEntries { get; } = [];
}

/// <summary>A patch whose target assembly/type/method has been successfully resolved.</summary>
internal sealed class ResolvedPatch
{
    public required ScannedPatch ScannedPatch { get; init; }

    public required TargetContext Target { get; init; }

    public required TypeDefinition TargetType { get; init; }

    public required MethodDefinition TargetMethod { get; init; }

    public required PatchApplicationEntry Entry { get; init; }

    public HarmonyPatchInfo Info => ScannedPatch.Info;
}

internal enum InjectionParameterKind
{
    Instance,
    Result,
    Field,
    Argument,
}

/// <summary>How one patch-method parameter is supplied at the injection site.</summary>
internal sealed class ParameterBinding
{
    public required ParameterDefinition PatchParameter { get; init; }

    public required InjectionParameterKind Kind { get; init; }

    /// <summary>Zero-based index into the target method's declared parameter list (Argument kind).</summary>
    public int ArgumentIndex { get; init; } = -1;

    public FieldDefinition? Field { get; init; }
}

/// <summary>Validated injection plan for one prefix or postfix patch.</summary>
internal sealed class PatchInjectionPlan
{
    public required ResolvedPatch Resolved { get; init; }

    public required bool PrefixReturnsBool { get; init; }

    public required bool UsesResult { get; init; }

    public required List<ParameterBinding> Bindings { get; init; }
}
