using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Core;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ModKind
{
    Unknown = 0,
    SourceMod = 1,
    ContentPack = 2,
}

/// <summary>Content pack target from a SMAPI manifest.</summary>
public sealed record ContentPackFor
{
    public string UniqueID { get; init; } = string.Empty;

    public string? MinimumVersion { get; init; }

    [JsonIgnore]
    public SemanticVersion? ParsedMinimumVersion { get; init; }
}

/// <summary>A dependency entry from a SMAPI manifest.</summary>
public sealed record ModDependency
{
    public string UniqueID { get; init; } = string.Empty;

    public string? MinimumVersion { get; init; }

    [JsonIgnore]
    public SemanticVersion? ParsedMinimumVersion { get; init; }

    public bool IsRequired { get; init; } = true;

    [JsonIgnore]
    public IReadOnlyDictionary<string, JsonElement> ExtraFields { get; init; } = EmptyExtraFields;

    internal static readonly IReadOnlyDictionary<string, JsonElement> EmptyExtraFields =
        new ReadOnlyDictionary<string, JsonElement>(new Dictionary<string, JsonElement>());
}

/// <summary>
/// Parsed SMAPI manifest (<c>manifest.json</c>). Required fields are always populated on manifests
/// returned by <see cref="ModManifestParser"/>.
/// </summary>
public sealed record ModManifest
{
    public string Name { get; init; } = string.Empty;

    public string Author { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    [JsonIgnore]
    public SemanticVersion ParsedVersion { get; init; }

    public string? Description { get; init; }

    public string UniqueID { get; init; } = string.Empty;

    public string? EntryDll { get; init; }

    public string? MinimumApiVersion { get; init; }

    [JsonIgnore]
    public SemanticVersion? ParsedMinimumApiVersion { get; init; }

    public string? MinimumGameVersion { get; init; }

    [JsonIgnore]
    public SemanticVersion? ParsedMinimumGameVersion { get; init; }

    public ContentPackFor? ContentPackFor { get; init; }

    public IReadOnlyList<ModDependency> Dependencies { get; init; } = [];

    public IReadOnlyList<string> UpdateKeys { get; init; } = [];

    [JsonIgnore]
    public IReadOnlyDictionary<string, JsonElement> ExtraFields { get; init; } = ModDependency.EmptyExtraFields;

    /// <summary>Classification derived from EntryDll and ContentPackFor.</summary>
    [JsonIgnore]
    public ModKind Kind
    {
        get
        {
            var hasEntryDll = !string.IsNullOrWhiteSpace(EntryDll);
            var hasContentPackFor = ContentPackFor is not null;

            if (hasContentPackFor && !hasEntryDll)
            {
                return ModKind.ContentPack;
            }

            if (hasEntryDll && !hasContentPackFor)
            {
                return ModKind.SourceMod;
            }

            return ModKind.Unknown;
        }
    }
}

/// <summary>Outcome of parsing and validating a manifest.</summary>
public sealed record ManifestParseResult
{
    public ModManifest? Manifest { get; init; }

    public IReadOnlyList<string> Errors { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];

    [JsonIgnore]
    public bool Success => Manifest is not null && Errors.Count == 0;

    public static ManifestParseResult Failed(params string[] errors) => new()
    {
        Manifest = null,
        Errors = errors,
    };
}
