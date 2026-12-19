namespace StardewMAPI.Nx.Packaging;

/// <summary>
/// Input description of a mod to bake, normally produced by mod discovery and
/// dependency ordering, and supplied through <c>--mods-manifest</c> on the CLI.
/// </summary>
public sealed record ModManifest
{
    /// <summary>Unique SMAPI mod id.</summary>
    public string Id { get; init; } = "";

    /// <summary>Display name.</summary>
    public string Name { get; init; } = "";

    /// <summary>Mod version string.</summary>
    public string Version { get; init; } = "";

    /// <summary>
    /// Entry DLL path. Absolute paths are used as-is; relative paths are resolved
    /// against the game directory.
    /// </summary>
    public string? Dll { get; init; }

    /// <summary>
    /// Explicit zero-based bake order. A negative value (the default) means
    /// "use the position in the input list".
    /// </summary>
    public int OrderIndex { get; init; } = -1;

    /// <summary>True when this mod is a SMAPI content pack.</summary>
    public bool ContentPack { get; init; }

    /// <summary>Analysis/bake flags carried into the bake manifest.</summary>
    public IReadOnlyList<string> Flags { get; init; } = [];

    /// <summary>For content packs, the unique id of the framework mod they target.</summary>
    public string? ContentPackFor { get; init; }

    /// <summary>Content packs supplied or declared by this mod.</summary>
    public IReadOnlyList<BakedContentPack> ContentPacks { get; init; } = [];
}

/// <summary>Object-shaped document accepted by <c>--mods-manifest</c>.</summary>
public sealed record ModManifestDocument
{
    /// <summary>Ordered mod entries.</summary>
    public IReadOnlyList<ModManifest> Mods { get; init; } = [];
}
