namespace StardewMAPI.Nx.Xnb;

/// <summary>A named count used in content-inventory reports.</summary>
/// <param name="Key">The counted category (for example a reader string or a surface format name).</param>
/// <param name="Count">How many files matched the category.</param>
public sealed record XnbCountEntry(string Key, int Count);

/// <summary>A file that could not be parsed while scanning a content directory.</summary>
/// <param name="Path">Path relative to the content root (forward slashes).</param>
/// <param name="Error">Why the file failed to parse.</param>
public sealed record XnbScanFailure(string Path, string Error);

/// <summary>Audit record for an XNB whose primary object is an <c>Effect</c>.</summary>
public sealed record XnbEffectReport
{
    /// <summary>Path relative to the content root (forward slashes).</summary>
    public required string Path { get; init; }

    /// <summary>File size on disk in bytes.</summary>
    public required long FileSize { get; init; }

    /// <summary>Platform identifier and guess (for example <c>d (DesktopGL)</c>).</summary>
    public required string Platform { get; init; }

    /// <summary>Raw flags plus decoded compression (for example <c>0x81 (HiDef, LZX)</c>).</summary>
    public required string Flags { get; init; }

    /// <summary>XNB version byte.</summary>
    public required int Version { get; init; }

    /// <summary>Full reader-table strings stored in the XNB.</summary>
    public required IReadOnlyList<string> ReaderStrings { get; init; }

    /// <summary>Size in bytes declared by the EffectReader.</summary>
    public required int DataSize { get; init; }

    /// <summary>MGFX signature (<c>MGFX</c> when valid).</summary>
    public required string MgfxSignature { get; init; }

    /// <summary>MGFX format version byte.</summary>
    public required int MgfxVersion { get; init; }

    /// <summary>MGFX profile id byte.</summary>
    public required int MgfxProfileId { get; init; }

    /// <summary>Friendly MGFX profile name.</summary>
    public required string MgfxProfileName { get; init; }

    /// <summary>MGFX effect cache key.</summary>
    public required int EffectKey { get; init; }

    /// <summary>True when MonoGame 3.8.6.1 DesktopVK would load this effect as-is.</summary>
    public required bool LoadableByDesktopVk3861 { get; init; }
}

/// <summary>Result of scanning a content directory for XNB files.</summary>
public sealed record XnbContentReport
{
    /// <summary>Full path of the scanned content root.</summary>
    public required string ContentRoot { get; init; }

    /// <summary>Number of XNB files found.</summary>
    public required int TotalXnbFiles { get; init; }

    /// <summary>Number of XNB files that parsed successfully.</summary>
    public required int ParsedFiles { get; init; }

    /// <summary>Total size on disk of the XNB files in bytes.</summary>
    public required long TotalXnbBytes { get; init; }

    /// <summary>
    /// Sum of the declared uncompressed payload sizes (for uncompressed files this is the
    /// payload after the 10-byte header).
    /// </summary>
    public required long TotalDecompressedPayloadBytes { get; init; }

    /// <summary>Files that failed to parse.</summary>
    public required IReadOnlyList<XnbScanFailure> Failures { get; init; }

    /// <summary>Counts by platform byte and target guess.</summary>
    public required IReadOnlyList<XnbCountEntry> Platforms { get; init; }

    /// <summary>Counts by XNB version byte.</summary>
    public required IReadOnlyList<XnbCountEntry> Versions { get; init; }

    /// <summary>Counts by flag byte and decoded compression.</summary>
    public required IReadOnlyList<XnbCountEntry> Flags { get; init; }

    /// <summary>Counts of every full reader string appearing in a reader table.</summary>
    public required IReadOnlyList<XnbCountEntry> ReaderStrings { get; init; }

    /// <summary>Counts of reader type names (assembly qualification stripped).</summary>
    public required IReadOnlyList<XnbCountEntry> ReaderTypeNames { get; init; }

    /// <summary>Counts of primary-object reader strings.</summary>
    public required IReadOnlyList<XnbCountEntry> PrimaryReaderStrings { get; init; }

    /// <summary>Counts of primary-object reader type names (assembly qualification stripped).</summary>
    public required IReadOnlyList<XnbCountEntry> PrimaryReaderTypeNames { get; init; }

    /// <summary>Counts of assembly qualifications found on reader strings (<c>(none)</c> when unqualified).</summary>
    public required IReadOnlyList<XnbCountEntry> ReaderAssemblies { get; init; }

    /// <summary>Counts of primary Texture2D surface formats.</summary>
    public required IReadOnlyList<XnbCountEntry> TextureFormats { get; init; }

    /// <summary>Audit records for every parsed Effect XNB.</summary>
    public required IReadOnlyList<XnbEffectReport> Effects { get; init; }
}
