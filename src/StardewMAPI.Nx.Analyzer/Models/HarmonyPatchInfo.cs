namespace StardewMAPI.Nx.Analyzer.Models;

/// <summary>Attribute-based Harmony patch discovered on a patch class or method.</summary>
public sealed record HarmonyPatchInfo
{
    public required string PatchType { get; init; }
    public required string PatchMethod { get; init; }
    public string? TargetType { get; init; }
    public string? TargetMethod { get; init; }

    /// <summary>Harmony <c>MethodType</c> (Normal, Getter, Setter, Constructor, StaticConstructor, Enumerator, Async).</summary>
    public string TargetMethodType { get; init; } = "Normal";
    public HarmonyPatchKind Kind { get; init; }
    public IReadOnlyList<string> ArgumentTypes { get; init; } = [];

    /// <summary>Whether the patch method is static (the offline Patcher requires static patch methods).</summary>
    public bool IsStatic { get; init; } = true;

    /// <summary>Full return type name of the patch method, when known.</summary>
    public string? ReturnType { get; init; }

    /// <summary>Parameter names of the patch method (used to validate special Harmony arguments).</summary>
    public IReadOnlyList<string> ParameterNames { get; init; } = [];

    /// <summary>Full parameter type names of the patch method in declaration order (pass-through postfix check).</summary>
    public IReadOnlyList<string> ParameterTypes { get; init; } = [];

    /// <summary>Whether the patch method is generic or declared on a generic type (unsupported offline).</summary>
    public bool IsGeneric { get; init; }

    /// <summary>
    /// True when the patch kind came from a [HarmonyPrefix]/[HarmonyPostfix]/[HarmonyTranspiler]/[HarmonyFinalizer]/
    /// [HarmonyReversePatch] attribute; false when it was inferred only from the conventional method name.
    /// </summary>
    public bool HasRoleAttribute { get; init; } = true;
}
