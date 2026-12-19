namespace StardewMAPI.Nx.Patcher;

/// <summary>The kind of patch recorded in the offline Harmony patch plan (mirrors SMAPI no-JIT <c>HarmonyPatchKind</c>).</summary>
public enum HarmonyPlanPatchKind
{
    /// <summary>A prefix which runs before the original method.</summary>
    Prefix,

    /// <summary>A postfix which runs after the original method.</summary>
    Postfix,

    /// <summary>A transpiler which rewrites the original method's IL.</summary>
    Transpiler,

    /// <summary>A finalizer which wraps the original method in a try/catch.</summary>
    Finalizer,
}

/// <summary>Whether an offline-planned Harmony patch was applied to the baked assemblies (mirrors SMAPI no-JIT <c>HarmonyPatchStatus</c>).</summary>
public enum HarmonyPlanPatchStatus
{
    /// <summary>The patch was applied to the baked IL.</summary>
    Applied,

    /// <summary>The patch was discovered but deliberately skipped by the baker.</summary>
    Skipped,

    /// <summary>The patch was discovered but couldn't be applied offline.</summary>
    Unsupported,
}

/// <summary>
/// One Harmony patch recorded in the offline patch plan (the <c>patch-plan.json</c>
/// entry shape consumed by SMAPI no-JIT <c>HarmonyPlanRegistry.LoadFromJson</c>).
/// </summary>
public sealed record HarmonyPatchPlanEntry
{
    /// <summary>Unique ID of the mod which owns the patch (defaults to the source assembly name).</summary>
    public string ModId { get; init; } = "";

    /// <summary>Harmony instance/owner ID recorded for the patch (same as <see cref="ModId"/> by default).</summary>
    public string Owner { get; init; } = "";

    /// <summary>The patched target, for example <c>StardewValley.Game1::Update(Microsoft.Xna.Framework.GameTime)</c>.</summary>
    public string Target { get; init; } = "";

    /// <summary>Simple name of the assembly containing the target, if known.</summary>
    public string? TargetAssembly { get; init; }

    /// <summary>The patch kind.</summary>
    public HarmonyPlanPatchKind Kind { get; init; }

    /// <summary>Full name of the patch method (for example <c>Author.Mod.Patches:Update_Prefix</c>).</summary>
    public string PatchMethod { get; init; } = "";

    /// <summary>Harmony priority used to order patches on the same target.</summary>
    public int Priority { get; init; } = 400;

    /// <summary>Harmony owner IDs this patch must run before.</summary>
    public IReadOnlyList<string> Before { get; init; } = [];

    /// <summary>Harmony owner IDs this patch must run after.</summary>
    public IReadOnlyList<string> After { get; init; } = [];

    /// <summary>Harmony patch category, if any.</summary>
    public string? Category { get; init; }

    /// <summary>How the patch was discovered (for example <c>attribute</c>).</summary>
    public string Discovery { get; init; } = "";

    /// <summary>Whether the patch was applied offline.</summary>
    public HarmonyPlanPatchStatus Status { get; init; } = HarmonyPlanPatchStatus.Applied;

    /// <summary>Reason the patch was skipped or unsupported, if applicable.</summary>
    public string? Reason { get; init; }

    /// <summary>Target type full name (extra diagnostic field; ignored by the no-JIT registry).</summary>
    public string? TargetType { get; init; }

    /// <summary>Target method name (extra diagnostic field; ignored by the no-JIT registry).</summary>
    public string? TargetMethod { get; init; }

    /// <summary>Target parameter types supplied by <c>[HarmonyPatch]</c>, if any (extra diagnostic field).</summary>
    public IReadOnlyList<string> TargetParameters { get; init; } = [];

    /// <summary>Patch method parameter names, including Harmony arguments such as <c>__state</c> (extra diagnostic field).</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];
}

/// <summary>A dynamic <c>Harmony.Patch*</c>/<c>Unpatch*</c> call found in mod IL; never planned as applied offline.</summary>
public sealed record HarmonyPlanDynamicCall
{
    /// <summary>Unique ID of the mod which owns the call (defaults to the source assembly name).</summary>
    public string ModId { get; init; } = "";

    /// <summary>Full name of the type that contains the dynamic call.</summary>
    public string SourceType { get; init; } = "";

    /// <summary>Name of the method that contains the dynamic call.</summary>
    public string SourceMethod { get; init; } = "";

    /// <summary>Name of the called <c>HarmonyLib.Harmony</c> method (Patch, PatchAll, Unpatch, ...).</summary>
    public string Api { get; init; } = "";

    /// <summary>Best-effort hint about the target (nearest preceding ldstr/ldtoken).</summary>
    public string? TargetHint { get; init; }

    /// <summary>Always <see cref="HarmonyPlanPatchStatus.Unsupported"/> for dynamic calls.</summary>
    public HarmonyPlanPatchStatus Status { get; init; } = HarmonyPlanPatchStatus.Unsupported;

    /// <summary>Why the dynamic call is not planned/applied offline.</summary>
    public string Reason { get; init; } = "";
}

/// <summary>Full patch plan: registry entries plus the dynamic Harmony calls that are not planned.</summary>
public sealed record HarmonyPatchPlan
{
    /// <summary>Attribute patch entries in the <c>patch-plan.json</c> shape expected by <c>HarmonyPlanRegistry</c>.</summary>
    public IReadOnlyList<HarmonyPatchPlanEntry> Entries { get; init; } = [];

    /// <summary>Dynamic Harmony calls detected in the scanned mods (unsupported/not planned).</summary>
    public IReadOnlyList<HarmonyPlanDynamicCall> DynamicCalls { get; init; } = [];
}
