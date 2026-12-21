using StardewMAPI.Nx.Analyzer.Models;

namespace StardewMAPI.Nx.Analyzer.Internal;

internal static class FolderContentScanner
{
    /// <summary>Single file size that triggers a large-asset warning (64 MiB).</summary>
    public const long LargeFileThresholdBytes = 64L * 1024 * 1024;

    /// <summary>Total mod folder size that triggers a large-data warning (256 MiB).</summary>
    public const long LargeTotalThresholdBytes = 256L * 1024 * 1024;

    public static (ModFolderInfo Info, List<AnalysisIssue> Issues) Scan(string? directory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return (new ModFolderInfo { DirectoryPath = directory }, []);
        }

        var issues = new List<AnalysisIssue>();
        var files = new List<(string FullPath, string RelativePath, long Size)>();
        try
        {
            foreach (var filePath in Directory
                         .EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(path => path, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                long size;
                try
                {
                    size = new FileInfo(filePath).Length;
                }
                catch (IOException)
                {
                    continue;
                }

                var relative = Path.GetRelativePath(directory, filePath).Replace('\\', '/');
                files.Add((filePath, relative, size));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            issues.Add(new AnalysisIssue(
                IssueSeverity.Warning,
                "MOD_FOLDER_UNREADABLE",
                $"Could not fully scan mod folder '{directory}': {ex.Message}",
                "Check folder permissions; the bake pipeline must read every mod file to stage it.",
                AnalysisGates.Assets));
            return (new ModFolderInfo { DirectoryPath = directory }, issues);
        }

        long totalBytes = 0;
        long largestFileBytes = 0;
        string? largestFile = null;
        foreach (var (_, relative, size) in files)
        {
            totalBytes += size;
            if (size > largestFileBytes || (size == largestFileBytes && largestFile is not null
                && string.CompareOrdinal(relative, largestFile) < 0))
            {
                largestFileBytes = size;
                largestFile = relative;
            }
        }

        bool hasContentJson = files.Any(file =>
            !file.RelativePath.Contains('/', StringComparison.Ordinal)
            && file.RelativePath.Equals("content.json", StringComparison.OrdinalIgnoreCase));

        var info = new ModFolderInfo
        {
            DirectoryPath = directory,
            FileCount = files.Count,
            TotalBytes = totalBytes,
            LargestFileBytes = largestFileBytes,
            LargestFile = largestFile,
            HasContentJson = hasContentJson,
        };

        if (largestFileBytes > LargeFileThresholdBytes)
        {
            issues.Add(new AnalysisIssue(
                IssueSeverity.Warning,
                "LARGE_MOD_FILE",
                $"Mod folder contains a large file '{largestFile}' ({FormatBytes(largestFileBytes)}, threshold {FormatBytes(LargeFileThresholdBytes)}); large assets are staged to the SD card / RomFS and loaded into the Switch guest heap.",
                "Downscale, compress or split large assets; verify memory headroom on the Switch before baking.",
                AnalysisGates.Assets));
        }

        if (totalBytes > LargeTotalThresholdBytes)
        {
            issues.Add(new AnalysisIssue(
                IssueSeverity.Warning,
                "LARGE_MOD_DATA",
                $"Mod folder data totals {FormatBytes(totalBytes)} across {files.Count} file(s) (threshold {FormatBytes(LargeTotalThresholdBytes)}); staging and loading large mods increases SD/RomFS size and memory pressure.",
                "Trim unused languages/assets or split the content; verify NSP/RomFS and guest heap budgets.",
                AnalysisGates.Assets));
        }

        return (info, issues);
    }

    internal static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        double value = bytes;
        string[] units = ["KiB", "MiB", "GiB"];
        var unitIndex = -1;
        do
        {
            value /= 1024;
            unitIndex++;
        }
        while (value >= 1024 && unitIndex < units.Length - 1);

        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{value:0.#} {units[unitIndex]}");
    }
}
