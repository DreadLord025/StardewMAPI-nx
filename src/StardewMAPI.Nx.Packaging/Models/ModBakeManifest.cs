namespace StardewMAPI.Nx.Packaging;

/// <summary>Manifest of mods baked into the NRO, emitted as <c>switch/StardewMAPI-nx/mods-builtin.json</c>.</summary>
public sealed record ModBakeManifest
{
    /// <summary>Manifest schema version.</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>Baked mods in deterministic load order.</summary>
    public IReadOnlyList<BakedMod> Mods { get; init; } = [];
}

/// <summary>A single mod baked into the NRO.</summary>
public sealed record BakedMod
{
    /// <summary>Unique SMAPI mod id.</summary>
    public string UniqueId { get; init; } = "";

    /// <summary>Display name.</summary>
    public string Name { get; init; } = "";

    /// <summary>Mod version string.</summary>
    public string Version { get; init; } = "";

    /// <summary>Entry DLL path, when the mod ships code.</summary>
    public string? EntryDll { get; init; }

    /// <summary>Lowercase hexadecimal SHA-256 of the entry DLL, when available.</summary>
    public string? EntryDllSha256 { get; init; }

    /// <summary>Zero-based position in the deterministic bake order.</summary>
    public int OrderIndex { get; init; }

    /// <summary>Analysis/bake flags (for example compatibility annotations).</summary>
    public IReadOnlyList<string> Flags { get; init; } = [];

    /// <summary>True when this mod is a SMAPI content pack.</summary>
    public bool ContentPack { get; init; }

    /// <summary>For content packs, the unique id of the framework mod they target.</summary>
    public string? ContentPackFor { get; init; }

    /// <summary>Content packs supplied or declared by this mod.</summary>
    public IReadOnlyList<BakedContentPack> ContentPacks { get; init; } = [];
}

/// <summary>Description of a content pack associated with a baked mod.</summary>
public sealed record BakedContentPack
{
    /// <summary>Unique content pack id.</summary>
    public string UniqueId { get; init; } = "";

    /// <summary>Display name.</summary>
    public string Name { get; init; } = "";

    /// <summary>Content pack version string.</summary>
    public string Version { get; init; } = "";

    /// <summary>Unique id of the framework mod the pack targets.</summary>
    public string? ForUniqueId { get; init; }
}
