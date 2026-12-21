namespace StardewMAPI.Nx.Patcher;

/// <summary>
/// Canonicalizes type and member names for the offline Harmony patch plan.
/// Mono.Cecil formats nested types with <c>/</c> (<c>Ns.Outer/Inner</c>) while the
/// no-JIT 0Harmony facade formats reflection names with <c>+</c> (<c>Ns.Outer+Inner</c>);
/// the plan must use the reflection form so runtime target lookups match.
/// </summary>
public static class HarmonyTypeNames
{
    /// <summary>Normalize a type name to the reflection nested-type format (<c>/</c> → <c>+</c>).</summary>
    /// <param name="name">Full type name (for example <c>StardewValley.Event/DefaultCommands</c>).</param>
    public static string NormalizeTypeName(string? name) => Normalize(name);

    /// <summary>Normalize a target string (<c>Type::Method(Param1,Param2)</c>) to the reflection nested-type format.</summary>
    /// <param name="target">Target string built from Cecil or reflection type names.</param>
    public static string NormalizeTarget(string? target) => Normalize(target);

    /// <summary>Normalize a patch method string (<c>Type:Method</c>) to the reflection nested-type format.</summary>
    /// <param name="patchMethod">Patch method string built from Cecil or reflection type names.</param>
    public static string NormalizePatchMethod(string? patchMethod) => Normalize(patchMethod);

    // Target ("Type::Method(Params)") and patch method ("Type:Method") syntax has no other use of '/',
    // so a single separator replacement canonicalizes type names and nested parameter types alike.
    private static string Normalize(string? value) => value is null ? "" : value.Replace('/', '+');
}
