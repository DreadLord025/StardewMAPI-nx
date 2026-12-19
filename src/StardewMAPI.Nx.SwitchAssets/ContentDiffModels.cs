namespace StardewMAPI.Nx.SwitchAssets;

/// <summary>Options controlling how the PC and Switch Content directories are compared.</summary>
public sealed record ContentDiffOptions
{
    /// <summary>Default options (locale variants are included).</summary>
    public static ContentDiffOptions Default { get; } = new();

    /// <summary>
    /// When <see langword="true"/>, files that look like localized variants
    /// (for example <c>Strings/Strings.de-DE.xnb</c>) are excluded from the report.
    /// </summary>
    public bool IgnoreLocaleVariants { get; init; }
}

/// <summary>How a file differs between the PC Content directory and the Switch Content directory.</summary>
public enum FileDiffStatus
{
    /// <summary>Present in Switch Content only.</summary>
    Added,

    /// <summary>Present in PC Content only.</summary>
    Removed,

    /// <summary>Present in both directories with identical content.</summary>
    Same,

    /// <summary>Present in both directories with different content.</summary>
    Different,
}

/// <summary>
/// A Switch-side file whose path suggests it contains Switch/controller-specific assets
/// and is therefore a candidate for the payload overlay.
/// </summary>
/// <param name="RelativePath">Path relative to the Content directory, using forward slashes.</param>
/// <param name="SizeBytes">File size on the Switch side.</param>
/// <param name="Sha256">Lowercase SHA-256 of the Switch-side file.</param>
/// <param name="Status">Whether the candidate is added, changed or identical compared with PC.</param>
/// <param name="MatchReasons">Heuristic categories that matched the path.</param>
public sealed record AssetCandidate(
    string RelativePath,
    long SizeBytes,
    string Sha256,
    FileDiffStatus Status,
    IReadOnlyList<string> MatchReasons)
{
    /// <summary>Gets a value indicating whether selecting this candidate would change the PC content.</summary>
    public bool IsChangedFromPc => Status is FileDiffStatus.Added or FileDiffStatus.Different;
}

/// <summary>Per top-level folder summary of the comparison.</summary>
/// <param name="TopLevelFolder">First path segment, or <c>(root)</c> for files directly in Content.</param>
public sealed record FolderDiffSummary(
    string TopLevelFolder,
    int AddedFiles,
    int RemovedFiles,
    int SameFiles,
    int DifferentFiles,
    long AddedBytes,
    long RemovedBytes,
    long SameBytes,
    long DifferentPcBytes,
    long DifferentSwitchBytes)
{
    /// <summary>Gets the number of files present in both directories in this folder.</summary>
    public int CommonFiles => SameFiles + DifferentFiles;
}

/// <summary>Result of comparing a PC Content directory with an extracted Switch Content directory.</summary>
public sealed record ContentDiffReport
{
    /// <summary>Folder label used for files directly inside the Content directory.</summary>
    public const string RootFolderName = "(root)";

    /// <summary>Full path of the PC Content directory that was compared.</summary>
    public required string PcContentDirectory { get; init; }

    /// <summary>Full path of the extracted Switch Content directory that was compared.</summary>
    public required string SwitchContentDirectory { get; init; }

    /// <summary>The options used for this comparison.</summary>
    public required ContentDiffOptions Options { get; init; }

    /// <summary>Files present in Switch Content only, relative to Content and sorted.</summary>
    public required IReadOnlyList<string> AddedFiles { get; init; }

    /// <summary>Files present in PC Content only, relative to Content and sorted.</summary>
    public required IReadOnlyList<string> RemovedFiles { get; init; }

    /// <summary>Files present in both directories, relative to Content and sorted.</summary>
    public required IReadOnlyList<string> CommonFiles { get; init; }

    /// <summary>Common files whose SHA-256 hash matches, sorted.</summary>
    public required IReadOnlyList<string> SameFiles { get; init; }

    /// <summary>Common files whose SHA-256 hash differs, sorted.</summary>
    public required IReadOnlyList<string> DifferentFiles { get; init; }

    /// <summary>Switch-side files matching the Switch/controller path heuristics, sorted by path.</summary>
    public required IReadOnlyList<AssetCandidate> Candidates { get; init; }

    /// <summary>Per top-level folder counts and size totals, sorted by folder name.</summary>
    public required IReadOnlyList<FolderDiffSummary> Folders { get; init; }

    /// <summary>Total size in bytes of all included PC files.</summary>
    public long TotalPcBytes { get; init; }

    /// <summary>Total size in bytes of all included Switch files.</summary>
    public long TotalSwitchBytes { get; init; }

    /// <summary>Total bytes added on the Switch side (files present in Switch only).</summary>
    public long AddedBytes { get; init; }

    /// <summary>Total bytes removed compared with PC (files present in PC only).</summary>
    public long RemovedBytes { get; init; }

    /// <summary>Total bytes of common files with identical content.</summary>
    public long SameBytes { get; init; }

    /// <summary>Total PC-side bytes of common files with different content.</summary>
    public long DifferentPcBytes { get; init; }

    /// <summary>Total Switch-side bytes of common files with different content.</summary>
    public long DifferentSwitchBytes { get; init; }

    /// <summary>Number of distinct locale-variant files skipped because locale variants were ignored.</summary>
    public int IgnoredLocaleFileCount { get; init; }
}
