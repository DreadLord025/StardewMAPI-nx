using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Analyzer.Models;

/// <summary>Overall compatibility assessment for an offline AOT-baked mod.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CompatibilityLevel>))]
public enum CompatibilityLevel
{
    /// <summary>Compatibility could not be determined (not a mod, or analysis failed).</summary>
    Unknown = 0,

    /// <summary>No blocking or warning issues were found.</summary>
    Green = 1,

    /// <summary>Review or manual work is likely needed; no hard blocker was detected.</summary>
    Amber = 2,

    /// <summary>A known blocker for the offline AOT / Switch target was detected.</summary>
    Red = 3,
}

/// <summary>Severity of a single analysis finding.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<IssueSeverity>))]
public enum IssueSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
}

/// <summary>Kind of Harmony patch method.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HarmonyPatchKind>))]
public enum HarmonyPatchKind
{
    Prefix,
    Postfix,
    Transpiler,
    Finalizer,
    ReversePatch,
    Unknown,
}
