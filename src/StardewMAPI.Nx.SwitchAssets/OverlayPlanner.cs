using System.Text;

namespace StardewMAPI.Nx.SwitchAssets;

/// <summary>
/// Creates an overlay plan from a diff report and copies the selected Switch files into
/// <c>&lt;output&gt;/switch/StardewMAPI-nx/Content/...</c>, writing <c>overlay-manifest.json</c>.
/// </summary>
public static class OverlayPlanner
{
    /// <summary>Payload-relative directory that receives the selected files.</summary>
    public const string OverlayDirectoryName = "switch/StardewMAPI-nx/Content";

    /// <summary>Name of the manifest written to the output directory root.</summary>
    public const string ManifestFileName = "overlay-manifest.json";

    /// <summary>Current overlay manifest schema version.</summary>
    public const int ManifestSchemaVersion = 1;

    /// <summary>Standard reason added for explicitly selected files.</summary>
    public const string ExplicitReason = "explicit";

    /// <summary>Builds an overlay manifest for the given diff and selection.</summary>
    public static OverlayManifest Create(ContentDiffReport diff, OverlaySelection selection)
    {
        ArgumentNullException.ThrowIfNull(diff);
        ArgumentNullException.ThrowIfNull(selection);

        if (!Enum.IsDefined(selection.Mode))
        {
            throw new ArgumentOutOfRangeException(nameof(selection), selection.Mode, "Unknown overlay mode.");
        }

        string switchRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(diff.SwitchContentDirectory));
        if (!Directory.Exists(switchRoot))
        {
            throw new DirectoryNotFoundException($"Switch Content directory not found: {switchRoot}");
        }

        var switchFiles = new Dictionary<string, SwitchFileInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in diff.AddedFiles)
        {
            switchFiles[NormalizeReportPath(path)] = new SwitchFileInfo(path);
        }

        foreach (string path in diff.CommonFiles)
        {
            switchFiles[NormalizeReportPath(path)] = new SwitchFileInfo(path);
        }

        var candidateReasons = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (AssetCandidate candidate in diff.Candidates)
        {
            candidateReasons[NormalizeReportPath(candidate.RelativePath)] = candidate.MatchReasons;
        }

        var selected = new Dictionary<string, SelectedFile>(StringComparer.OrdinalIgnoreCase);

        void Select(string relativePath, IReadOnlyList<string> reasons)
        {
            string normalized = NormalizeReportPath(relativePath);
            if (!switchFiles.TryGetValue(normalized, out SwitchFileInfo? info))
            {
                throw new ArgumentException(
                    $"Selected file is not present in the Switch Content directory: {relativePath}",
                    nameof(selection));
            }

            if (!selected.ContainsKey(normalized))
            {
                selected[normalized] = new SelectedFile(info.RelativePath, reasons);
            }
        }

        IReadOnlyList<string> GetCandidateReasons(string relativePath) =>
            candidateReasons.TryGetValue(NormalizeReportPath(relativePath), out IReadOnlyList<string>? reasons)
                ? reasons
                : Array.Empty<string>();

        switch (selection.Mode)
        {
            case OverlayMode.SwitchAssetsOnly:
                foreach (AssetCandidate candidate in diff.Candidates)
                {
                    if (candidate.Status == FileDiffStatus.Same)
                    {
                        continue;
                    }

                    IReadOnlyList<string> reasons = candidate.MatchReasons.Count > 0
                        ? candidate.MatchReasons
                        : GetCandidateReasons(candidate.RelativePath);

                    Select(candidate.RelativePath, reasons);
                }

                break;

            case OverlayMode.AllSwitchOverrides:
                foreach (string path in diff.AddedFiles.Concat(diff.DifferentFiles))
                {
                    Select(path, GetCandidateReasons(path));
                }

                break;

            case OverlayMode.ExplicitList:
                foreach (string rawPath in selection.ExplicitFiles ?? Array.Empty<string>())
                {
                    string normalized = NormalizeExplicitPath(rawPath);
                    IReadOnlyList<string> candidateMatchReasons = GetCandidateReasons(normalized);
                    IReadOnlyList<string> reasons = candidateMatchReasons.Count > 0
                        ? new[] { ExplicitReason }.Concat(candidateMatchReasons).ToArray()
                        : new[] { ExplicitReason };

                    Select(normalized, reasons);
                }

                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(selection), selection.Mode, "Unknown overlay mode.");
        }

        var entries = new List<OverlayFileEntry>(selected.Count);
        foreach (SelectedFile item in selected.Values
            .OrderBy(item => item.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.RelativePath, StringComparer.Ordinal))
        {
            string sourcePath = GetSafeFullPath(switchRoot, item.RelativePath);
            if (!File.Exists(sourcePath))
            {
                throw new FileNotFoundException(
                    $"Switch overlay source file not found: {sourcePath}",
                    sourcePath);
            }

            (long sizeBytes, string sha256) = FileHashing.Compute(sourcePath);
            entries.Add(new OverlayFileEntry(
                item.RelativePath,
                $"{OverlayDirectoryName}/{item.RelativePath}",
                sizeBytes,
                sha256,
                item.Reasons));
        }

        return new OverlayManifest
        {
            SchemaVersion = ManifestSchemaVersion,
            Mode = selection.Mode,
            SourceContentDirectory = switchRoot,
            OverlayDirectory = OverlayDirectoryName,
            Files = entries,
        };
    }

    /// <summary>Builds an overlay manifest from a mode and optional explicit file list.</summary>
    public static OverlayManifest Create(
        ContentDiffReport diff,
        OverlayMode mode,
        IEnumerable<string>? explicitFiles = null)
    {
        if (mode == OverlayMode.ExplicitList && explicitFiles is null)
        {
            throw new ArgumentException("ExplicitList mode requires explicitFiles.", nameof(explicitFiles));
        }

        var selection = new OverlaySelection
        {
            Mode = mode,
            ExplicitFiles = explicitFiles?.ToArray() ?? Array.Empty<string>(),
        };

        return Create(diff, selection);
    }

    /// <summary>
    /// Copies every file in the manifest from its Switch Content source into
    /// <c>&lt;output&gt;/switch/StardewMAPI-nx/Content/...</c> and writes <c>overlay-manifest.json</c>
    /// into the output directory root.
    /// </summary>
    public static OverlayCopyResult CopyToPayload(OverlayManifest manifest, string outputDirectory)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        if (string.IsNullOrWhiteSpace(manifest.SourceContentDirectory))
        {
            throw new ArgumentException("Manifest has no source Content directory.", nameof(manifest));
        }

        string outputRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        string sourceRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(manifest.SourceContentDirectory));
        if (!Directory.Exists(sourceRoot))
        {
            throw new DirectoryNotFoundException($"Switch Content directory not found: {sourceRoot}");
        }

        Directory.CreateDirectory(outputRoot);
        string contentRoot = GetSafeFullPath(outputRoot, OverlayDirectoryName);
        Directory.CreateDirectory(contentRoot);

        var copied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long copiedBytes = 0;

        foreach (OverlayFileEntry file in manifest.Files ?? Array.Empty<OverlayFileEntry>())
        {
            if (file is null)
            {
                throw new ArgumentException("Manifest contains a null file entry.", nameof(manifest));
            }

            string relativePath = NormalizeManifestRelativePath(file.RelativePath);
            if (!copied.Add(relativePath))
            {
                continue;
            }

            string sourcePath = GetSafeFullPath(sourceRoot, relativePath);
            if (!File.Exists(sourcePath))
            {
                throw new FileNotFoundException($"Overlay source file not found: {sourcePath}", sourcePath);
            }

            string destinationPath = GetSafeFullPath(contentRoot, relativePath);
            string? destinationDirectory = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(destinationDirectory))
            {
                Directory.CreateDirectory(destinationDirectory);
            }

            File.Copy(sourcePath, destinationPath, overwrite: true);
            copiedBytes += new FileInfo(destinationPath).Length;
        }

        string manifestPath = Path.Combine(outputRoot, ManifestFileName);
        string json = SwitchAssetsJson.Serialize(manifest) + Environment.NewLine;
        File.WriteAllText(manifestPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        return new OverlayCopyResult(outputRoot, contentRoot, manifestPath, copied.Count, copiedBytes);
    }

    /// <summary>Convenience helper that creates the manifest and immediately copies it to the payload.</summary>
    public static OverlayCopyResult PlanAndCopy(
        ContentDiffReport diff,
        OverlaySelection selection,
        string outputDirectory)
    {
        OverlayManifest manifest = Create(diff, selection);
        return CopyToPayload(manifest, outputDirectory);
    }

    private static string NormalizeReportPath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("Relative path must not be empty.", nameof(relativePath));
        }

        string normalized = relativePath.Trim().Replace('\\', '/');
        ValidateRelativePath(normalized, relativePath, nameof(relativePath));
        return normalized;
    }

    private static string NormalizeExplicitPath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("Explicit overlay paths must not be empty.", nameof(relativePath));
        }

        string original = relativePath;
        string normalized = relativePath.Trim().Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        ValidateRelativePath(normalized, original, nameof(relativePath));
        return normalized;
    }

    private static string NormalizeManifestRelativePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("Manifest file relative path must not be empty.", nameof(relativePath));
        }

        string normalized = relativePath.Replace('\\', '/');
        ValidateRelativePath(normalized, relativePath, nameof(relativePath));
        return normalized;
    }

    private static void ValidateRelativePath(string normalized, string original, string paramName)
    {
        if (normalized.StartsWith('/')
            || Path.IsPathRooted(normalized)
            || normalized.Contains('\0'))
        {
            throw new ArgumentException($"Path must be relative to the Content directory: {original}", paramName);
        }

        foreach (string segment in normalized.Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == "..")
            {
                throw new ArgumentException($"Path contains an unsafe or empty segment: {original}", paramName);
            }
        }
    }

    private static string GetSafeFullPath(string rootDirectory, string relativePath)
    {
        string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        string rootWithSeparator = Path.EndsInDirectorySeparator(rootFull)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;
        string combined = Path.GetFullPath(Path.Combine(
            rootFull,
            relativePath.Replace('/', Path.DirectorySeparatorChar)));

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!combined.StartsWith(rootWithSeparator, comparison))
        {
            throw new ArgumentException($"Path escapes its root directory: {relativePath}", nameof(relativePath));
        }

        return combined;
    }

    private sealed record SwitchFileInfo(string RelativePath);

    private sealed record SelectedFile(string RelativePath, IReadOnlyList<string> Reasons);
}
