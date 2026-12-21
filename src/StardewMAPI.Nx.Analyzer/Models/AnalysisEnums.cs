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

/// <summary>Decision-oriented gate verdict (Pass/Warn/Fail) mapped from <see cref="CompatibilityLevel"/>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GateVerdict>))]
public enum GateVerdict
{
    /// <summary>The gate could not be evaluated (not a mod, analysis failure, or unknown input).</summary>
    Unknown = 0,

    /// <summary>All evaluated gates passed (informational findings are allowed).</summary>
    Pass = 1,

    /// <summary>At least one gate warning requires review, but no hard blocker was detected.</summary>
    Warn = 2,

    /// <summary>At least one gate error blocks baking the mod for the offline AOT / Switch target.</summary>
    Fail = 3,
}

/// <summary>What an analyzed assembly / folder represents in the offline SMAPI bake pipeline.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ModKind>))]
public enum ModKind
{
    /// <summary>Kind could not be determined (failed analysis or invalid metadata).</summary>
    Unknown = 0,

    /// <summary>SMAPI code mod: defines a Mod subclass and references SMAPI.</summary>
    SmapiCodeMod = 1,

    /// <summary>Content pack: manifest declares ContentPackFor and no EntryDll.</summary>
    ContentPack = 2,

    /// <summary>Manifest declares neither EntryDll nor ContentPackFor; only raw assets/i18n would be staged.</summary>
    AssetOnly = 3,

    /// <summary>Assembly is not a SMAPI mod (library or unrelated managed assembly).</summary>
    NonModAssembly = 4,
}

/// <summary>What the offline bake pipeline can do with a mod.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BakeDecision>))]
public enum BakeDecision
{
    /// <summary>Bake outcome is unknown (analysis failed or kind unknown).</summary>
    Unknown = 0,

    /// <summary>Gate verdict passed; catalog, API proxies and optional patch plan can be baked.</summary>
    Bakeable = 1,

    /// <summary>Gate verdict has warnings; bakeable after review of the findings.</summary>
    BakeableWithWarnings = 2,

    /// <summary>Blocked by one or more gate errors; fix or exclude the mod before baking.</summary>
    Blocked = 3,

    /// <summary>Content pack: catalogued without AOT compilation, but requires a supported framework mod.</summary>
    ContentPack = 4,

    /// <summary>No code mod (asset-only folder); nothing to bake.</summary>
    NoCode = 5,

    /// <summary>Not a SMAPI mod assembly; ignored by the baker.</summary>
    NotAMod = 6,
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
