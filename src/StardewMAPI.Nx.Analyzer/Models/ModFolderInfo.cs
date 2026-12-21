namespace StardewMAPI.Nx.Analyzer.Models;

/// <summary>Size/content summary of the folder containing an analyzed mod.</summary>
public sealed record ModFolderInfo
{
    /// <summary>Absolute folder path that was scanned.</summary>
    public string? DirectoryPath { get; init; }

    /// <summary>Number of files under the folder (recursive).</summary>
    public int FileCount { get; init; }

    /// <summary>Total size of all files under the folder in bytes.</summary>
    public long TotalBytes { get; init; }

    /// <summary>Size of the largest file in bytes.</summary>
    public long LargestFileBytes { get; init; }

    /// <summary>Path of the largest file relative to the folder (forward slashes), when any file exists.</summary>
    public string? LargestFile { get; init; }

    /// <summary>True when a top-level Content Patcher <c>content.json</c> exists in the folder.</summary>
    public bool HasContentJson { get; init; }
}
