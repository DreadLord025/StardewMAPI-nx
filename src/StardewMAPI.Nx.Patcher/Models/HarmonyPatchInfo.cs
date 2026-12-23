namespace StardewMAPI.Nx.Patcher;

/// <summary>
/// Description of one Harmony attribute patch discovered in a mod assembly
/// (a patch method plus the merged <c>[HarmonyPatch]</c> metadata targeting it).
/// </summary>
public sealed class HarmonyPatchInfo
{
    /// <summary>Simple name of the assembly that declares the patch method.</summary>
    public string SourceAssembly { get; set; } = "";

    /// <summary>Path of the mod assembly that was scanned, when known.</summary>
    public string? SourceAssemblyPath { get; set; }

    /// <summary>Full name of the type that declares the patch method.</summary>
    public string SourceType { get; set; } = "";

    /// <summary>Name of the patch method.</summary>
    public string SourceMethod { get; set; } = "";

    /// <summary>Whether the patch method is static. Only static patch methods are applied offline.</summary>
    public bool PatchMethodIsStatic { get; set; }

    public PatchKind PatchKind { get; set; }

    /// <summary>Effective Harmony priority (defaults to <c>Priority.Normal</c> = 400).</summary>
    public int Priority { get; set; } = 400;

    /// <summary>Harmony owner IDs this patch must run before (<c>[HarmonyBefore]</c>).</summary>
    public List<string> Before { get; set; } = [];

    /// <summary>Harmony owner IDs this patch must run after (<c>[HarmonyAfter]</c>).</summary>
    public List<string> After { get; set; } = [];

    /// <summary>True when the patch role came from a <c>[HarmonyPrefix/Postfix/Transpiler/Finalizer]</c> attribute;
    /// false when it was inferred from the conventional method name (<c>Prefix</c>/<c>Postfix</c>/...).</summary>
    public bool HasRoleAttribute { get; set; } = true;

    /// <summary>Harmony patch category from <c>[HarmonyPatchCategory]</c>, if any.</summary>
    public string? Category { get; set; }

    /// <summary>Target type full name from <c>typeof(...)</c> or a <c>TypeName</c> string.</summary>
    public string? TargetTypeName { get; set; }

    /// <summary>Simple assembly name of the target type when it is known from metadata.</summary>
    public string? TargetAssembly { get; set; }

    /// <summary>Assembly-qualified target type name when it is known from metadata.</summary>
    public string? TargetAssemblyQualifiedName { get; set; }

    /// <summary>Target method name (or property/constructor name for those MethodTypes).</summary>
    public string? TargetMethodName { get; set; }

    /// <summary>Harmony <c>MethodType</c>: Normal, Getter, Setter, Constructor, or StaticConstructor.</summary>
    public string TargetMethodType { get; set; } = "Normal";

    /// <summary>Parameter types supplied to <c>[HarmonyPatch(..., argumentTypes)]</c>, if any.</summary>
    public List<string> TargetParameterTypes { get; set; } = [];

    /// <summary>Parameter names of the patch method, in declaration order.</summary>
    public List<string> ParameterNames { get; set; } = [];

    /// <summary>Patch parameter names that are Harmony-injected arguments (e.g. __instance, __result, ___field, __0).</summary>
    public List<string> ArgumentNames { get; set; } = [];

    /// <summary>Full name of the patch method's return type.</summary>
    public string PatchReturnType { get; set; } = "System.Void";

    /// <summary>Full names of the patch method's parameter types.</summary>
    public List<string> PatchParameterTypes { get; set; } = [];

    /// <summary>
    /// IL instructions of the patch method as emitted in the source assembly
    /// (one entry per instruction, formatted as <c>IL_0000: opcode operand</c>).
    /// </summary>
    public List<string> OriginalInstructions { get; set; } = [];
}
