using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Core;

/// <summary>A loaded mod or content pack in the resolved load order.</summary>
public sealed record LoadedModInfo
{
    public string UniqueID { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Author { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public ModKind Kind { get; init; } = ModKind.Unknown;

    public string Directory { get; init; } = string.Empty;

    public string ManifestPath { get; init; } = string.Empty;

    public string? EntryDll { get; init; }

    public string? DllPath { get; init; }

    public string? Description { get; init; }

    public IReadOnlyList<string> Dependencies { get; init; } = [];
}

/// <summary>Counts for a mod set report.</summary>
public sealed record ModSetCounts
{
    public int LoadedMods { get; init; }

    public int ContentPacks { get; init; }

    public int SkippedMods { get; init; }

    public int Warnings { get; init; }

    public int Errors { get; init; }

    [JsonIgnore]
    public int TotalLoaded => LoadedMods + ContentPacks;

    [JsonIgnore]
    public int TotalDiscovered => TotalLoaded + SkippedMods;
}

/// <summary>Serializable report of discovered, resolved, loaded, and skipped mods.</summary>
public sealed record ModSetReport
{
    /// <summary>All loaded entries (source mods and content packs) in dependency load order.</summary>
    public IReadOnlyList<LoadedModInfo> LoadOrder { get; init; } = [];

    /// <summary>Loaded source mods (EntryDll mods), excluding content packs.</summary>
    public IReadOnlyList<LoadedModInfo> LoadedMods { get; init; } = [];

    /// <summary>Loaded content packs (ContentPackFor without EntryDll).</summary>
    public IReadOnlyList<LoadedModInfo> ContentPacks { get; init; } = [];

    public IReadOnlyList<SkippedMod> SkippedMods { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];

    public IReadOnlyList<string> Errors { get; init; } = [];

    public ModSetCounts Counts { get; init; } = new();

    [JsonIgnore]
    public bool Ok => Errors.Count == 0;

    public static ModSetReport Create(
        DependencyResolutionResult resolution,
        IEnumerable<string>? extraWarnings = null,
        IEnumerable<string>? extraErrors = null)
    {
        ArgumentNullException.ThrowIfNull(resolution);

        var loadOrder = resolution.LoadOrder.Select(ToLoadedModInfo).ToArray();
        var loadedMods = loadOrder.Where(mod => mod.Kind != ModKind.ContentPack).ToArray();
        var contentPacks = loadOrder.Where(mod => mod.Kind == ModKind.ContentPack).ToArray();
        var warnings = (extraWarnings ?? []).Concat(resolution.Warnings).Distinct(StringComparer.Ordinal).ToArray();
        var errors = (extraErrors ?? []).Concat(resolution.Errors).Distinct(StringComparer.Ordinal).ToArray();

        return new ModSetReport
        {
            LoadOrder = loadOrder,
            LoadedMods = loadedMods,
            ContentPacks = contentPacks,
            SkippedMods = resolution.SkippedMods,
            Warnings = warnings,
            Errors = errors,
            Counts = new ModSetCounts
            {
                LoadedMods = loadedMods.Length,
                ContentPacks = contentPacks.Length,
                SkippedMods = resolution.SkippedMods.Count,
                Warnings = warnings.Length,
                Errors = errors.Length,
            },
        };
    }

    internal static LoadedModInfo ToLoadedModInfo(ModCandidate candidate)
    {
        var manifest = candidate.Manifest;
        var dependencies = new List<string>();
        if (manifest is not null)
        {
            if (manifest.ContentPackFor is { } contentPackFor &&
                !string.IsNullOrWhiteSpace(contentPackFor.UniqueID))
            {
                dependencies.Add(contentPackFor.UniqueID);
            }

            foreach (var dependency in manifest.Dependencies)
            {
                if (!dependencies.Contains(dependency.UniqueID, StringComparer.OrdinalIgnoreCase))
                {
                    dependencies.Add(dependency.UniqueID);
                }
            }
        }

        return new LoadedModInfo
        {
            UniqueID = manifest?.UniqueID ?? string.Empty,
            Name = manifest?.Name ?? string.Empty,
            Author = manifest?.Author ?? string.Empty,
            Version = manifest?.Version ?? string.Empty,
            Kind = candidate.Kind,
            Directory = candidate.Directory,
            ManifestPath = candidate.ManifestPath,
            EntryDll = manifest?.EntryDll,
            DllPath = candidate.DllPath,
            Description = manifest?.Description,
            Dependencies = dependencies,
        };
    }
}

/// <summary>Combined game validation + mod inspection report returned by the fluent facade.</summary>
public sealed record InspectionReport
{
    public GameValidationResult Game { get; init; } = new();

    public ModSetReport Mods { get; init; } = new();

    [JsonIgnore]
    public IReadOnlyList<string> Warnings => [.. Game.Warnings, .. Mods.Warnings];

    [JsonIgnore]
    public IReadOnlyList<string> Errors => [.. Game.Errors, .. Mods.Errors];

    [JsonIgnore]
    public bool Ok => Game.Ok && Mods.Errors.Count == 0;
}
