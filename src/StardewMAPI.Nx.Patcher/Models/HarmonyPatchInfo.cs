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

    /// <summary>Whether the patch method itself is generic (rejected as permanently unsupported offline).</summary>
    public bool PatchMethodIsGeneric { get; set; }

    /// <summary>Whether the patch method is declared inside a generic type (rejected as permanently unsupported offline).</summary>
    public bool SourceTypeIsGeneric { get; set; }

    public PatchKind PatchKind { get; set; }

    /// <summary>Effective Harmony priority (defaults to <c>Priority.Normal</c> = 400).</summary>
    public int Priority { get; set; } = 400;

    /// <summary>Harmony owner IDs this patch must run before (<c>[HarmonyBefore]</c>).</summary>
    public List<string> Before { get; set; } = [];

    /// <summary>Harmony owner IDs this patch must run after (<c>[HarmonyAfter]</c>).</summary>
    public List<string> After { get; set; } = [];

    /// <summary>True when the patch role came from a <c>[HarmonyPrefix/Postfix/Transpiler/Finalizer]</c> attribute;
    /// false when it was inferred from the conventional method name (<c>Prefix</c>/<c>Postfix</c>/...) or from a
    /// dynamic <c>Harmony.Patch</c> call.</summary>
    public bool HasRoleAttribute { get; set; } = true;

    /// <summary>Explicit plan discovery kind (<c>dynamic</c> for statically resolved <c>Harmony.Patch</c> entries);
    /// empty/null falls back to <c>attribute</c>/<c>convention</c> from <see cref="HasRoleAttribute"/>.</summary>
    public string? Discovery { get; set; }

    /// <summary>Harmony owner ID when it was statically known (for example <c>new Harmony("id")</c> in a dynamic
    /// call); the plan owner falls back to the mod ID when null.</summary>
    public string? HarmonyOwnerId { get; set; }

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

    /// <summary>Parameter types supplied to <c>[HarmonyPatch(..., argumentTypes)]</c> or
    /// <c>AccessTools.Method(type, name, argumentTypes, ...)</c>, if any.</summary>
    public List<string> TargetParameterTypes { get; set; } = [];

    /// <summary>True when <see cref="TargetParameterTypes"/> was explicitly supplied (an explicitly empty array
    /// means "parameterless", unlike an omitted array which matches any overload).</summary>
    public bool TargetParameterTypesSpecified { get; set; }

    /// <summary>True when the target was resolved with <c>AccessTools.DeclaredMethod</c>/<c>DeclaredPropertyGetter</c>
    /// etc. and must be looked up on the declaring type only (no base-type walk).</summary>
    public bool TargetDeclaredOnly { get; set; }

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
