namespace StardewMAPI.Nx.SwitchAssets;

/// <summary>
/// Compares a desktop Stardew Valley Content directory with an already-extracted Switch
/// RomFS Content directory using relative paths and SHA-256 hashes.
/// </summary>
public static class ContentDiffService
{
    /// <summary>
    /// Compares the two Content directories.
    /// </summary>
    /// <param name="pcContentDir">Desktop Stardew Content directory.</param>
    /// <param name="switchContentDir">Extracted Switch RomFS Content directory.</param>
    /// <param name="options">Optional comparison options.</param>
    /// <returns>The complete diff report.</returns>
    /// <exception cref="ArgumentException">A directory path is null or whitespace.</exception>
    /// <exception cref="DirectoryNotFoundException">Either directory does not exist.</exception>
    public static ContentDiffReport Compare(
        string pcContentDir,
        string switchContentDir,
        ContentDiffOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pcContentDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(switchContentDir);
        options ??= ContentDiffOptions.Default;

        string pcRoot = NormalizeDirectory(pcContentDir, "PC Content");
        string switchRoot = NormalizeDirectory(switchContentDir, "Switch Content");

        var ignoredLocalePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, FileRecord> pcFiles = IndexDirectory(pcRoot, options.IgnoreLocaleVariants, ignoredLocalePaths);
        Dictionary<string, FileRecord> switchFiles = IndexDirectory(switchRoot, options.IgnoreLocaleVariants, ignoredLocalePaths);

        var added = new List<FileRecord>();
        var removed = new List<FileRecord>();
        var same = new List<(FileRecord Pc, FileRecord Switch)>();
        var different = new List<(FileRecord Pc, FileRecord Switch)>();
        var candidates = new List<AssetCandidate>();

        foreach (FileRecord switchFile in switchFiles.Values)
        {
            bool presentOnPc = pcFiles.TryGetValue(switchFile.RelativePath, out FileRecord? pcFile);
            if (!presentOnPc)
            {
                added.Add(switchFile);
            }
            else if (string.Equals(pcFile!.Sha256, switchFile.Sha256, StringComparison.Ordinal))
            {
                same.Add((pcFile, switchFile));
            }
            else
            {
                different.Add((pcFile, switchFile));
            }

            IReadOnlyList<string> reasons = AssetPathHeuristics.GetMatchReasons(switchFile.RelativePath);
            if (reasons.Count > 0)
            {
                FileDiffStatus status = !presentOnPc
                    ? FileDiffStatus.Added
                    : string.Equals(pcFile!.Sha256, switchFile.Sha256, StringComparison.Ordinal)
                        ? FileDiffStatus.Same
                        : FileDiffStatus.Different;

                candidates.Add(new AssetCandidate(
                    switchFile.RelativePath,
                    switchFile.SizeBytes,
                    switchFile.Sha256,
                    status,
                    reasons));
            }
        }

        foreach (FileRecord pcFile in pcFiles.Values)
        {
            if (!switchFiles.ContainsKey(pcFile.RelativePath))
            {
                removed.Add(pcFile);
            }
        }

        var folders = new Dictionary<string, FolderAccumulator>(StringComparer.OrdinalIgnoreCase);

        foreach (FileRecord file in added)
        {
            FolderAccumulator accumulator = GetFolder(folders, file.RelativePath);
            accumulator.AddedFiles++;
            accumulator.AddedBytes += file.SizeBytes;
        }

        foreach (FileRecord file in removed)
        {
            FolderAccumulator accumulator = GetFolder(folders, file.RelativePath);
            accumulator.RemovedFiles++;
            accumulator.RemovedBytes += file.SizeBytes;
        }

        foreach ((_, FileRecord switchFile) in same)
        {
            FolderAccumulator accumulator = GetFolder(folders, switchFile.RelativePath);
            accumulator.SameFiles++;
            accumulator.SameBytes += switchFile.SizeBytes;
        }

        foreach ((FileRecord pcFile, FileRecord switchFile) in different)
        {
            FolderAccumulator accumulator = GetFolder(folders, switchFile.RelativePath);
            accumulator.DifferentFiles++;
            accumulator.DifferentPcBytes += pcFile.SizeBytes;
            accumulator.DifferentSwitchBytes += switchFile.SizeBytes;
        }

        List<FolderDiffSummary> folderSummaries = folders.Values
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.Name, StringComparer.Ordinal)
            .Select(f => new FolderDiffSummary(
                f.Name,
                f.AddedFiles,
                f.RemovedFiles,
                f.SameFiles,
                f.DifferentFiles,
                f.AddedBytes,
                f.RemovedBytes,
                f.SameBytes,
                f.DifferentPcBytes,
                f.DifferentSwitchBytes))
            .ToList();

        return new ContentDiffReport
        {
            PcContentDirectory = pcRoot,
            SwitchContentDirectory = switchRoot,
            Options = options,
            AddedFiles = SortPaths(added.Select(f => f.RelativePath)),
            RemovedFiles = SortPaths(removed.Select(f => f.RelativePath)),
            CommonFiles = SortPaths(same.Select(pair => pair.Switch.RelativePath).Concat(different.Select(pair => pair.Switch.RelativePath))),
            SameFiles = SortPaths(same.Select(pair => pair.Switch.RelativePath)),
            DifferentFiles = SortPaths(different.Select(pair => pair.Switch.RelativePath)),
            Candidates = candidates
                .OrderBy(c => c.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.RelativePath, StringComparer.Ordinal)
                .ToList(),
            Folders = folderSummaries,
            TotalPcBytes = pcFiles.Values.Sum(f => f.SizeBytes),
            TotalSwitchBytes = switchFiles.Values.Sum(f => f.SizeBytes),
            AddedBytes = added.Sum(f => f.SizeBytes),
            RemovedBytes = removed.Sum(f => f.SizeBytes),
            SameBytes = same.Sum(pair => pair.Switch.SizeBytes),
            DifferentPcBytes = different.Sum(pair => pair.Pc.SizeBytes),
            DifferentSwitchBytes = different.Sum(pair => pair.Switch.SizeBytes),
            IgnoredLocaleFileCount = ignoredLocalePaths.Count,
        };
    }

    private static string NormalizeDirectory(string path, string label)
    {
        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Directory.Exists(fullPath))
        {
            throw new DirectoryNotFoundException($"{label} directory not found: {fullPath}");
        }

        return fullPath;
    }

    private static Dictionary<string, FileRecord> IndexDirectory(
        string root,
        bool ignoreLocaleVariants,
        HashSet<string> ignoredLocalePaths)
    {
        var files = new Dictionary<string, FileRecord>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> fullPaths = Directory
            .EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal);

        foreach (string fullPath in fullPaths)
        {
            string relativePath = Path.GetRelativePath(root, fullPath).Replace('\\', '/');
            if (ignoreLocaleVariants && AssetPathHeuristics.IsLocaleVariant(relativePath))
            {
                ignoredLocalePaths.Add(relativePath);
                continue;
            }

            (long sizeBytes, string sha256) = FileHashing.Compute(fullPath);
            files[relativePath] = new FileRecord(relativePath, fullPath, sizeBytes, sha256);
        }

        return files;
    }

    private static List<string> SortPaths(IEnumerable<string> paths) =>
        paths
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.Ordinal)
            .ToList();

    private static FolderAccumulator GetFolder(Dictionary<string, FolderAccumulator> folders, string relativePath)
    {
        int slash = relativePath.IndexOf('/');
        string name = slash < 0 ? ContentDiffReport.RootFolderName : relativePath[..slash];
        if (!folders.TryGetValue(name, out FolderAccumulator? accumulator))
        {
            accumulator = new FolderAccumulator(name);
            folders[name] = accumulator;
        }

        return accumulator;
    }

    private sealed record FileRecord(string RelativePath, string FullPath, long SizeBytes, string Sha256);

    private sealed class FolderAccumulator(string name)
    {
        public string Name { get; } = name;
        public int AddedFiles { get; set; }
        public int RemovedFiles { get; set; }
        public int SameFiles { get; set; }
        public int DifferentFiles { get; set; }
        public long AddedBytes { get; set; }
        public long RemovedBytes { get; set; }
        public long SameBytes { get; set; }
        public long DifferentPcBytes { get; set; }
        public long DifferentSwitchBytes { get; set; }
    }
}
