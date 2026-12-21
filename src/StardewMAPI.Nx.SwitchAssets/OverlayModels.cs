namespace StardewMAPI.Nx.SwitchAssets;

/// <summary>Strategy used to select Switch files for the payload overlay.</summary>
public enum OverlayMode
{
    /// <summary>Only switch-specific candidates that are added or changed compared with PC.</summary>
    SwitchAssetsOnly,

    /// <summary>Every added or differing file from the Switch dump (all Switch overrides).</summary>
    AllSwitchOverrides,

    /// <summary>Only the explicitly listed relative paths.</summary>
    ExplicitList,
}

/// <summary>Overlay selection input for <see cref="OverlayPlanner.Create(ContentDiffReport, OverlaySelection)"/>.</summary>
public sealed record OverlaySelection
{
    /// <summary>Selection mode; defaults to <see cref="OverlayMode.SwitchAssetsOnly"/>.</summary>
    public OverlayMode Mode { get; init; } = OverlayMode.SwitchAssetsOnly;

    /// <summary>Relative paths used when <see cref="Mode"/> is <see cref="OverlayMode.ExplicitList"/>.</summary>
    public IReadOnlyList<string> ExplicitFiles { get; init; } = Array.Empty<string>();

    /// <summary>A selection containing every changed/added switch-specific candidate.</summary>
    public static OverlaySelection SwitchAssetsOnly { get; } = new() { Mode = OverlayMode.SwitchAssetsOnly };

    /// <summary>A selection containing every added or differing Switch file.</summary>
    public static OverlaySelection AllSwitchOverrides { get; } = new() { Mode = OverlayMode.AllSwitchOverrides };

    /// <summary>Creates an explicit-list selection.</summary>
    public static OverlaySelection Explicit(IEnumerable<string> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return new OverlaySelection
        {
            Mode = OverlayMode.ExplicitList,
            ExplicitFiles = files.ToArray(),
        };
    }

    /// <summary>Creates a selection for a mode that does not need an explicit file list.</summary>
    public static OverlaySelection ForMode(OverlayMode mode) => mode switch
    {
        OverlayMode.SwitchAssetsOnly => SwitchAssetsOnly,
        OverlayMode.AllSwitchOverrides => AllSwitchOverrides,
        OverlayMode.ExplicitList => throw new ArgumentException(
            "ExplicitList mode requires explicit files; use OverlaySelection.Explicit(...).",
            nameof(mode)),
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown overlay mode."),
    };
}

/// <summary>One file in an overlay manifest.</summary>
/// <param name="RelativePath">Path relative to the Switch Content directory, using forward slashes.</param>
/// <param name="TargetPath">Path relative to the output payload root (always <c>switch/StardewMAPI-nx/Content/...</c>).</param>
/// <param name="SizeBytes">File size in bytes.</param>
/// <param name="Sha256">Lowercase SHA-256 of the source file.</param>
/// <param name="Reasons">Why the file was selected (heuristic reasons and/or <c>explicit</c>).</param>
public sealed record OverlayFileEntry(
    string RelativePath,
    string TargetPath,
    long SizeBytes,
    string Sha256,
    IReadOnlyList<string> Reasons);

/// <summary>Serializable plan describing which Switch files to copy into the payload overlay.</summary>
public sealed record OverlayManifest
{
    /// <summary>Manifest schema version.</summary>
    public int SchemaVersion { get; init; } = OverlayPlanner.ManifestSchemaVersion;

    /// <summary>Selection mode used to create this manifest.</summary>
    public required OverlayMode Mode { get; init; }

    /// <summary>Absolute path of the extracted Switch Content directory files are copied from.</summary>
    public required string SourceContentDirectory { get; init; }

    /// <summary>Payload-relative overlay directory (<c>switch/StardewMAPI-nx/Content</c>).</summary>
    public required string OverlayDirectory { get; init; }

    /// <summary>Selected files, sorted by relative path.</summary>
    public required IReadOnlyList<OverlayFileEntry> Files { get; init; }

    /// <summary>Gets the number of files in the overlay.</summary>
    public int FileCount => Files.Count;

    /// <summary>Gets the total size in bytes of files in the overlay.</summary>
    public long TotalBytes => Files.Sum(file => file.SizeBytes);
}

/// <summary>Result of materializing an overlay into a payload output directory.</summary>
/// <param name="OutputDirectory">Absolute output directory that was written.</param>
/// <param name="ContentDirectory">Absolute overlay Content directory (<c>switch/StardewMAPI-nx/Content</c>).</param>
/// <param name="ManifestPath">Absolute path of the written <c>overlay-manifest.json</c>.</param>
/// <param name="CopiedFileCount">Number of files copied.</param>
/// <param name="CopiedBytes">Total size in bytes of copied files.</param>
public sealed record OverlayCopyResult(
    string OutputDirectory,
    string ContentDirectory,
    string ManifestPath,
    int CopiedFileCount,
    long CopiedBytes);
