namespace StardewMAPI.Nx.Analyzer.Models;

/// <summary>A direct IL call to a runtime Harmony patching/unpatching method.</summary>
public sealed record DynamicHarmonyCall
{
    public required string DeclaringType { get; init; }
    public required string MethodName { get; init; }
    public string? Signature { get; init; }
    public required string CallerType { get; init; }
    public required string CallerMethod { get; init; }
    public int IlOffset { get; init; }

    /// <summary>True when the Patcher's static site evaluator resolved this call into concrete patch entries.</summary>
    public bool Resolved { get; init; }

    /// <summary>True when the call was resolved and every resolved patch entry is applicable offline (valid patch methods, plus transpilers executed by the offline transpiler host).</summary>
    public bool Supported { get; init; }

    /// <summary>Evaluator diagnostics: resolution summary for resolved calls, or the reason the call stays dynamic/unsupported.</summary>
    public string? Resolution { get; init; }
}
