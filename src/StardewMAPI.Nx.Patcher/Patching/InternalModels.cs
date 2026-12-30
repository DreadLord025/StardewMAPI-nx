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

    /// <summary>Target methods whose bodies were rewritten (transpiler/prefix/postfix/finalizer); re-verified after writing.</summary>
    public List<MethodDefinition> ModifiedMethods { get; } = [];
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
    InstanceAddress,
    InstanceNull,
    InstanceStructByValue,
    InstanceStructBoxed,
    Result,
    Field,
    Argument,
    State,
    Exception,
    Args,
    RunOriginal,
    OriginalMethod,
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

/// <summary>Validated injection plan for one prefix, postfix or finalizer patch.</summary>
internal sealed class PatchInjectionPlan
{
    public required ResolvedPatch Resolved { get; init; }

    public required bool PrefixReturnsBool { get; init; }

    public required bool UsesResult { get; init; }

    /// <summary>True when a <c>__state</c> parameter is bound (one state local per patch declaring type).</summary>
    public bool UsesState { get; init; }

    /// <summary>True when an <c>__exception</c> parameter is declared (finalizers only).</summary>
    public bool UsesException { get; init; }

    /// <summary>True when a finalizer returns <see cref="System.Exception"/> instead of <c>void</c>.</summary>
    public bool FinalizerReturnsException { get; init; }

    /// <summary>True when a finalizer declares <c>ref Exception __exception</c>.</summary>
    public bool FinalizerHasByRefException { get; init; }

    /// <summary>True for a non-void postfix whose first parameter receives the current <c>__result</c> and whose return value replaces it.</summary>
    public bool PassThroughResult { get; init; }

    /// <summary>True when the patch declares an <c>__args</c> (<c>object[]</c>) parameter.</summary>
    public bool UsesArgs { get; init; }

    /// <summary>True when the patch declares a <c>__runOriginal</c> (bool) parameter.</summary>
    public bool UsesRunOriginal { get; init; }

    /// <summary>True when the patch declares an <c>__originalMethod</c> parameter.</summary>
    public bool UsesOriginalMethod { get; init; }

    /// <summary>
    /// Mirrors Harmony's <c>PrefixAffectsOriginal</c>: a bool-returning prefix or one with byref/out or
    /// reference-type arguments is skipped when an earlier prefix already set <c>__runOriginal</c> false.
    /// </summary>
    public bool PrefixAffectsOriginal { get; init; }

    /// <summary>Type of the <c>__state</c> parameter as declared by the patch (may be a byref type).</summary>
    public TypeReference? StateParameterType { get; init; }

    /// <summary>Element type of the <c>__state</c> parameter (byref stripped).</summary>
    public TypeReference? StateElementType { get; init; }

    /// <summary>True when the patch declares <c>__state</c> as <c>ref</c>/<c>out</c>.</summary>
    public bool StateIsByReference { get; init; }

    public required List<ParameterBinding> Bindings { get; init; }
}

/// <summary>A patch rejected because its <c>__state</c> type conflicts with another <c>__state</c> in the same patch class.</summary>
internal sealed record StateRejection(PatchInjectionPlan Plan, string Reason);

/// <summary>Result of resolving one <c>__state</c> local type per patch declaring type for a target method.</summary>
internal sealed record StateResolution(IReadOnlyDictionary<string, TypeReference> StateTypesByClass, IReadOnlyList<StateRejection> Rejections)
{
    public static StateResolution None { get; } = new(new Dictionary<string, TypeReference>(StringComparer.Ordinal), []);
}
