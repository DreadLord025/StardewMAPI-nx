namespace StardewMAPI.Nx.Patcher;

/// <summary>
/// A dynamic <c>Harmony.Patch*</c>/<c>Harmony.Unpatch*</c> call found in mod IL.
/// The prototype reports these but does not execute or offline-rewrite them.
/// </summary>
public sealed class HarmonyDynamicCallInfo
{
    public string SourceAssembly { get; set; } = "";

    public string? SourceAssemblyPath { get; set; }

    public string SourceType { get; set; } = "";

    public string SourceMethod { get; set; } = "";

    /// <summary>Name of the called <c>HarmonyLib.Harmony</c> method (Patch, PatchAll, Unpatch, ...).</summary>
    public string Api { get; set; } = "";

    /// <summary>Full Cecil name of the called method reference.</summary>
    public string MethodSignature { get; set; } = "";

    /// <summary>IL offset of the call instruction.</summary>
    public int Offset { get; set; }

    /// <summary>Formatted call instruction.</summary>
    public string Instruction { get; set; } = "";

    /// <summary>Best-effort hint about the target (nearest preceding ldstr/ldtoken).</summary>
    public string? TargetHint { get; set; }

    /// <summary>True when the call was statically resolved into one or more plan entries.</summary>
    public bool Resolved { get; set; }

    /// <summary>True only when the call was resolved and every resolved entry is applicable offline (no transpiler,
    /// static non-generic patch methods with supported return types).</summary>
    public bool Supported { get; set; }

    /// <summary>Harmony owner ID when it is statically known (<c>new Harmony("id")</c>).</summary>
    public string? OwnerId { get; set; }

    /// <summary>Resolved target signature when the call was statically resolved.</summary>
    public string? ResolvedTarget { get; set; }

    /// <summary>Number of concrete patch entries produced by a resolved call.</summary>
    public int ResolvedPatchCount { get; set; }

    public string Reason { get; set; } = "";
}
