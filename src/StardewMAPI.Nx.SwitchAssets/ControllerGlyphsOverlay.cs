using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using StardewMAPI.Nx.Xnb;
using XnbTextureResult = StardewMAPI.Nx.Xnb.Result<StardewMAPI.Nx.Xnb.XnbTexture2D>;

namespace StardewMAPI.Nx.SwitchAssets;

/// <summary>Options for <see cref="ControllerGlyphsOverlay.Create"/>.</summary>
public sealed record ControllerGlyphsOptions
{
    /// <summary>Desktop game <c>Content</c> directory (must contain <c>ContentHashes.json</c> and <c>LooseSprites/ControllerMaps.xnb</c>).</summary>
    public required string ContentDirectory { get; init; }

    /// <summary>Optional directory with the user's own extracted Switch <c>Content</c> (e.g. from their own NSP dump).</summary>
    public string? SwitchContentDirectory { get; init; }

    /// <summary>Directory that receives the generated <c>--user-content</c> overlay (outside the repository).</summary>
    public required string OutputDirectory { get; init; }

    /// <summary>Report/manifest path; defaults to <c>&lt;OutputDirectory&gt;.controller-glyphs.json</c> (outside the overlay).</summary>
    public string? ReportPath { get; init; }

    /// <summary>Replace an existing non-empty output directory.</summary>
    public bool Force { get; init; }
}

/// <summary>One generated ControllerMaps overlay file.</summary>
public sealed record ControllerGlyphsFileEntry
{
    /// <summary>Content-relative path, e.g. <c>LooseSprites/ControllerMaps.xnb</c>.</summary>
    public required string RelativePath { get; init; }

    /// <summary><c>desktop-switch-band</c> or <c>switch-content-band</c>.</summary>
    public required string Source { get; init; }

    /// <summary>Texture width (validated 841).</summary>
    public required int Width { get; init; }

    /// <summary>Texture height (validated 1152).</summary>
    public required int Height { get; init; }

    /// <summary>Original desktop XNB size in bytes.</summary>
    public required long DesktopSizeBytes { get; init; }

    /// <summary>Generated uncompressed XNB size in bytes.</summary>
    public required long OutputSizeBytes { get; init; }

    /// <summary>SHA-256 of the original desktop XNB.</summary>
    public required string DesktopSha256 { get; init; }

    /// <summary>SHA-256 of the generated XNB.</summary>
    public required string OutputSha256 { get; init; }

    /// <summary>MD5 of the generated XNB (stored in the merged ContentHashes.json).</summary>
    public required string OutputMd5 { get; init; }

    /// <summary>SHA-256 of rows y 260..285 in the resulting band 0 (logical A/B slot layout).</summary>
    public required string LogicalGlyphRowSha256 { get; init; }

    /// <summary>SHA-256 of rows y 260..285 in the resulting band 2 (physical Switch layout).</summary>
    public required string PhysicalGlyphRowSha256 { get; init; }

    /// <summary>True when band 2 was replaced from the user's Switch content source.</summary>
    public required bool Band2FromSwitchContent { get; init; }
}

/// <summary>Manifest/report for a generated controller-glyph overlay.</summary>
public sealed record ControllerGlyphsReport
{
    /// <summary>Report schema version.</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>Layout description: band 0 = Switch band with A/B logical-slot swap; band 2 = Switch band (physical layout).</summary>
    public required string Layout { get; init; }

    /// <summary>Desktop Content directory used as the base.</summary>
    public required string ContentDirectory { get; init; }

    /// <summary>Optional user Switch Content directory used for band 2 pixels.</summary>
    public string? SwitchContentDirectory { get; init; }

    /// <summary>Generated overlay directory to pass to <c>--user-content</c>.</summary>
    public required string OutputDirectory { get; init; }

    /// <summary>Sheet width (841).</summary>
    public required int SheetWidth { get; init; }

    /// <summary>Sheet height (1152).</summary>
    public required int SheetHeight { get; init; }

    /// <summary>Band height (288).</summary>
    public required int BandHeight { get; init; }

    /// <summary>Y offset of the Switch band in the source sheet (576).</summary>
    public required int SwitchBandY { get; init; }

    /// <summary>Band-local Y of the six-glyph row (260).</summary>
    public required int GlyphRowY { get; init; }

    /// <summary>Glyph row height (26).</summary>
    public required int GlyphRowHeight { get; init; }

    /// <summary>Human-readable slot remap description.</summary>
    public required IReadOnlyList<string> SlotRemap { get; init; }

    /// <summary>Generated overlay files (ControllerMaps variants).</summary>
    public required IReadOnlyList<ControllerGlyphsFileEntry> Files { get; init; }

    /// <summary>Number of entries in the merged ContentHashes.json.</summary>
    public required int ContentHashesEntryCount { get; init; }

    /// <summary>SHA-256 of the merged ContentHashes.json written to the overlay.</summary>
    public required string ContentHashesSha256 { get; init; }

    /// <summary>Warnings (e.g. missing locale in optional Switch content).</summary>
    public required IReadOnlyList<string> Warnings { get; init; }
}

/// <summary>
/// Builds a local <c>--user-content</c> overlay for <c>LooseSprites/ControllerMaps*.xnb</c> plus a merged
/// <c>ContentHashes.json</c>. No game assets are stored in the repository: the command reads the user's
/// desktop Content and (optionally) the user's own extracted Switch Content and writes only to the chosen output.
/// </summary>
public static class ControllerGlyphsOverlay
{
    /// <summary>Overlay layout identifier recorded in the report.</summary>
    public const string LayoutName = "switch-band-logical-ab-swap";

    /// <summary>Expected sheet width of LooseSprites/ControllerMaps*.xnb.</summary>
    public const int SheetWidth = 841;

    /// <summary>Expected sheet height (4 bands of 288 rows).</summary>
    public const int SheetHeight = 1152;

    /// <summary>Height of one platform band.</summary>
    public const int BandHeight = 288;

    /// <summary>Y offset of the Switch band in the source sheet.</summary>
    public const int SwitchBandY = 576;

    /// <summary>Band-local Y of the six-glyph row.</summary>
    public const int GlyphRowY = 260;

    /// <summary>Height of the glyph row (pixels with alpha in rows 260-285).</summary>
    public const int GlyphRowHeight = 26;

    /// <summary>Width of one glyph cell (px).</summary>
    public const int GlyphCellWidth = 28;

    /// <summary>X offset of the six-glyph row (cells start at 513, 541, 569, 597, 625, 653).</summary>
    public const int GlyphRowX = 513;

    /// <summary>Width of the six-glyph row (6 cells of 28 px).</summary>
    public const int GlyphRowWidth = 168;

    /// <summary>Band-0 logical A cell X (x=541..568); the Switch band has B at this physical position.</summary>
    public const int LogicalACellX = 541;

    /// <summary>Band-0 logical B cell X (x=569..596); the Switch band has A at this physical position.</summary>
    public const int LogicalBCellX = 569;

    private const string SheetRelativeDir = "LooseSprites";
    private const string ContentHashesFileName = "ContentHashes.json";

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    /// <summary>Creates the overlay files and report; throws on validation errors.</summary>
    public static ControllerGlyphsReport Create(ControllerGlyphsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.ContentDirectory))
        {
            throw new ArgumentException("Content directory is required.", nameof(options));
        }

        if (string.IsNullOrWhiteSpace(options.OutputDirectory))
        {
            throw new ArgumentException("Output directory is required.", nameof(options));
        }

        string contentRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.ContentDirectory));
        if (!Directory.Exists(contentRoot))
        {
            throw new DirectoryNotFoundException($"Content directory not found: {contentRoot}");
        }

        string? switchRoot = null;
        if (!string.IsNullOrWhiteSpace(options.SwitchContentDirectory))
        {
            switchRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.SwitchContentDirectory));
            if (!Directory.Exists(switchRoot))
            {
                throw new DirectoryNotFoundException($"Switch Content directory not found: {switchRoot}");
            }
        }

        string outputRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.OutputDirectory));
        string reportPath = Path.GetFullPath(options.ReportPath ?? DefaultReportPath(outputRoot));

        if (IsUnsafeOutputRoot(outputRoot))
        {
            throw new InvalidOperationException($"Refusing to use '{outputRoot}' as the overlay output directory: filesystem roots, volume roots and home/user-profile directories are not allowed.");
        }

        if (IsSameOrUnder(outputRoot, contentRoot) || IsSameOrUnder(contentRoot, outputRoot))
        {
            throw new InvalidOperationException($"Output directory '{outputRoot}' must not overlap the desktop Content directory '{contentRoot}'.");
        }

        if (switchRoot is not null && (IsSameOrUnder(outputRoot, switchRoot) || IsSameOrUnder(switchRoot, outputRoot)))
        {
            throw new InvalidOperationException($"Output directory '{outputRoot}' must not overlap the Switch Content directory '{switchRoot}'.");
        }

        if (IsSameOrUnder(reportPath, outputRoot))
        {
            throw new InvalidOperationException("Report path must be outside the overlay output directory so --user-content does not copy the report into Content/.");
        }

        if (IsSameOrUnder(reportPath, contentRoot) || (switchRoot is not null && IsSameOrUnder(reportPath, switchRoot)))
        {
            throw new InvalidOperationException("Report path must not be inside a Content source directory.");
        }

        string? repoRoot = FindEnclosingGitWorkTree(outputRoot) ?? FindEnclosingGitWorkTree(reportPath);
        if (repoRoot is not null)
        {
            throw new InvalidOperationException($"Refusing to write game-derived overlay/report inside a git work tree ({repoRoot}); choose an output outside the repository.");
        }

        string hashesPath = Path.Combine(contentRoot, ContentHashesFileName);
        if (!File.Exists(hashesPath))
        {
            throw new FileNotFoundException($"ContentHashes.json not found in {contentRoot}.", hashesPath);
        }

        string spritesDir = Path.Combine(contentRoot, SheetRelativeDir);
        if (!Directory.Exists(spritesDir))
        {
            throw new DirectoryNotFoundException($"LooseSprites directory not found in {contentRoot}.");
        }

        string[] sheetFiles = Directory.EnumerateFiles(spritesDir, "ControllerMaps*.xnb", SearchOption.TopDirectoryOnly)
            .Where(path => IsControllerMapsFileName(Path.GetFileName(path)))
            .OrderBy(path => string.Equals(Path.GetFileName(path), "ControllerMaps.xnb", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (sheetFiles.Length == 0)
        {
            throw new FileNotFoundException($"No LooseSprites/ControllerMaps*.xnb files found in {contentRoot}.", spritesDir);
        }

        if (!sheetFiles.Any(path => string.Equals(Path.GetFileName(path), "ControllerMaps.xnb", StringComparison.OrdinalIgnoreCase)))
        {
            throw new FileNotFoundException($"Base LooseSprites/ControllerMaps.xnb not found in {contentRoot}.", spritesDir);
        }

        Dictionary<string, string> hashes = ReadContentHashes(hashesPath);
        var warnings = new List<string>();
        var pending = new List<PendingFile>();

        foreach (string desktopPath in sheetFiles)
        {
            string fileName = Path.GetFileName(desktopPath);
            string relativePath = $"{SheetRelativeDir}/{fileName}";
            byte[] desktopBytes = File.ReadAllBytes(desktopPath);
            XnbTexture2D desktop = ReadValidatedSheet(desktopBytes, relativePath + " (desktop)");

            string source = "desktop-switch-band";
            XnbTexture2D switchSheet = desktop;
            bool band2FromSwitchContent = false;
            if (switchRoot is not null)
            {
                string switchPath = Path.Combine(switchRoot, SheetRelativeDir, fileName);
                if (File.Exists(switchPath))
                {
                    switchSheet = ReadValidatedSheet(File.ReadAllBytes(switchPath), relativePath + " (user Switch content)");
                    source = "switch-content-band";
                    band2FromSwitchContent = true;
                }
                else
                {
                    warnings.Add($"{relativePath}: not present in the user Switch Content directory; using the desktop sheet's built-in Switch band.");
                }
            }

            byte[] outputPixels = BuildOverlayPixels(desktop.Pixels, switchSheet.Pixels);
            byte[] outputBytes = desktop.WithPixels(outputPixels).EncodeUncompressed();

            XnbTextureResult roundTrip = XnbTexture2D.Read(outputBytes);
            if (roundTrip.IsFailure)
            {
                throw new InvalidDataException($"Generated XNB for {relativePath} failed validation: {roundTrip.Error}");
            }

            XnbTexture2D check = roundTrip.Value;
            if (check.Header.Compression != StardewMAPI.Nx.Xnb.XnbCompression.None
                || check.Width != SheetWidth
                || check.Height != SheetHeight
                || !check.Pixels.AsSpan().SequenceEqual(outputPixels))
            {
                throw new InvalidDataException($"Generated XNB for {relativePath} did not round-trip to the expected uncompressed pixels.");
            }

            string outputMd5 = Convert.ToHexString(MD5.HashData(outputBytes));
            hashes[relativePath] = outputMd5;
            pending.Add(new PendingFile(
                relativePath,
                outputBytes,
                new ControllerGlyphsFileEntry
                {
                    RelativePath = relativePath,
                    Source = source,
                    Width = SheetWidth,
                    Height = SheetHeight,
                    DesktopSizeBytes = desktopBytes.LongLength,
                    OutputSizeBytes = outputBytes.LongLength,
                    DesktopSha256 = Sha256Hex(desktopBytes),
                    OutputSha256 = Sha256Hex(outputBytes),
                    OutputMd5 = outputMd5,
                    LogicalGlyphRowSha256 = GlyphRowHash(outputPixels, bandIndex: 0),
                    PhysicalGlyphRowSha256 = GlyphRowHash(outputPixels, bandIndex: 2),
                    Band2FromSwitchContent = band2FromSwitchContent,
                }));
        }

        if (Directory.Exists(outputRoot) && Directory.EnumerateFileSystemEntries(outputRoot).Any() && !options.Force)
        {
            throw new InvalidOperationException($"Output directory '{outputRoot}' is not empty; pass --force to replace it.");
        }

        // Build the overlay in a sibling staging directory, then publish it atomically. If the
        // existing directory is not a previously generated overlay (no report + overlay layout), it
        // is moved aside to a sibling backup instead of being recursively deleted.
        byte[] hashesBytes = SerializeContentHashes(hashes);
        string staging = outputRoot + ".staging-" + Guid.NewGuid().ToString("N");
        string? backup = null;
        string? preservedBackup = null;
        try
        {
            Directory.CreateDirectory(staging);
            foreach (PendingFile file in pending)
            {
                string destination = Path.Combine(staging, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.WriteAllBytes(destination, file.Bytes);
            }

            File.WriteAllBytes(Path.Combine(staging, ContentHashesFileName), hashesBytes);

            if (Directory.Exists(outputRoot))
            {
                if (Directory.EnumerateFileSystemEntries(outputRoot).Any())
                {
                    if (LooksLikeGeneratedOverlay(outputRoot))
                    {
                        Directory.Delete(outputRoot, recursive: true);
                    }
                    else
                    {
                        backup = outputRoot + ".replaced-" + Guid.NewGuid().ToString("N");
                        Directory.Move(outputRoot, backup);
                        preservedBackup = backup;
                    }
                }
                else
                {
                    Directory.Delete(outputRoot, recursive: false);
                }
            }

            try
            {
                Directory.Move(staging, outputRoot);
            }
            catch
            {
                if (backup is not null && !Directory.Exists(outputRoot) && Directory.Exists(backup))
                {
                    try
                    {
                        Directory.Move(backup, outputRoot);
                        preservedBackup = null;
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }

                throw;
            }
        }
        catch
        {
            if (Directory.Exists(staging))
            {
                try
                {
                    Directory.Delete(staging, recursive: true);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            throw;
        }

        if (preservedBackup is not null)
        {
            warnings.Add($"Existing non-overlay output directory was preserved at '{preservedBackup}' (it was not generated by ControllerGlyphsOverlay).");
        }

        var report = new ControllerGlyphsReport
        {
            Layout = LayoutName,
            ContentDirectory = contentRoot,
            SwitchContentDirectory = switchRoot,
            OutputDirectory = outputRoot,
            SheetWidth = SheetWidth,
            SheetHeight = SheetHeight,
            BandHeight = BandHeight,
            SwitchBandY = SwitchBandY,
            GlyphRowY = GlyphRowY,
            GlyphRowHeight = GlyphRowHeight,
            SlotRemap =
            [
                "band 0 = source Switch band (rows 576-863 of the source sheet) copied to rows 0-287",
                "band 0 glyph row y=260..285: swap logical A/B cells x=541..568 <-> x=569..596 so band-0 x=542/541 (Xbox A) shows Switch A and x=569/570 (Xbox B) shows Switch B",
                "band 2 = source Switch band kept in physical slot order (Y, B, A, X, -, +) for Utility.controllerMapSourceRect +576 with A/B x-remap",
                "bands 1 and 3 and all non-glyph band-0 pixels are unchanged from the desktop sheet; localized sheets are processed independently",
            ],
            Files = pending.Select(file => file.Entry).ToArray(),
            ContentHashesEntryCount = hashes.Count,
            ContentHashesSha256 = Sha256Hex(hashesBytes),
            Warnings = warnings,
        };

        string? reportDirectory = Path.GetDirectoryName(reportPath);
        if (!string.IsNullOrEmpty(reportDirectory))
        {
            Directory.CreateDirectory(reportDirectory);
        }

        File.WriteAllText(
            reportPath,
            SwitchAssetsJson.Serialize(report) + Environment.NewLine,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return report;
    }

    /// <summary>Returns the default report path for an output directory.</summary>
    public static string DefaultReportPath(string outputDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory)) + ".controller-glyphs.json";
    }

    private static bool IsUnsafeOutputRoot(string outputRoot)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputRoot));
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetPathRoot(full) ?? full));
        if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase) || full.Length == 0)
        {
            return true;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            var homeFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(home));
            if (string.Equals(full, homeFull, StringComparison.OrdinalIgnoreCase) || IsSameOrUnder(homeFull, full))
            {
                return true;
            }
        }

        return false;
    }

    private static bool LooksLikeGeneratedOverlay(string outputRoot)
    {
        try
        {
            // A previous ControllerGlyphsOverlay run leaves the sibling report + ContentHashes.json
            // and only LooseSprites/ControllerMaps*.xnb files.
            if (!File.Exists(DefaultReportPath(outputRoot)))
            {
                return false;
            }

            if (!File.Exists(Path.Combine(outputRoot, ContentHashesFileName)))
            {
                return false;
            }

            foreach (var entry in Directory.EnumerateFileSystemEntries(outputRoot))
            {
                var name = Path.GetFileName(entry);
                if (File.Exists(entry))
                {
                    if (!string.Equals(name, ContentHashesFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
                else if (Directory.Exists(entry))
                {
                    if (!string.Equals(name, SheetRelativeDir.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    foreach (var sheet in Directory.EnumerateFileSystemEntries(entry))
                    {
                        if (!File.Exists(sheet) || !IsControllerMapsFileName(Path.GetFileName(sheet)))
                        {
                            return false;
                        }
                    }
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Builds the overlay pixels: band 0 = Switch band with A/B logical slots swapped; band 2 = Switch band.</summary>
    public static byte[] BuildOverlayPixels(byte[] desktopPixels, byte[] switchBandSourcePixels)
    {
        ArgumentNullException.ThrowIfNull(desktopPixels);
        ArgumentNullException.ThrowIfNull(switchBandSourcePixels);
        int stride = SheetWidth * 4;
        int bandBytes = BandHeight * stride;
        int expected = SheetHeight * stride;
        if (desktopPixels.Length != expected || switchBandSourcePixels.Length != expected)
        {
            throw new ArgumentException($"ControllerMaps pixel buffers must each be {SheetWidth}x{SheetHeight}x4 ({expected}) bytes.");
        }

        byte[] output = (byte[])desktopPixels.Clone();
        byte[] switchBand = new byte[bandBytes];
        Buffer.BlockCopy(switchBandSourcePixels, SwitchBandY * stride, switchBand, 0, bandBytes);
        Buffer.BlockCopy(switchBand, 0, output, 0, bandBytes);
        Buffer.BlockCopy(switchBand, 0, output, SwitchBandY * stride, bandBytes);
        SwapLogicalSlots(output, bandTopRow: 0);
        return output;
    }

    private static void SwapLogicalSlots(byte[] pixels, int bandTopRow)
    {
        int stride = SheetWidth * 4;
        for (int row = GlyphRowY; row < GlyphRowY + GlyphRowHeight; row++)
        {
            int rowOffset = (bandTopRow + row) * stride;
            for (int i = 0; i < GlyphCellWidth * 4; i++)
            {
                int a = rowOffset + LogicalACellX * 4 + i;
                int b = rowOffset + LogicalBCellX * 4 + i;
                (pixels[a], pixels[b]) = (pixels[b], pixels[a]);
            }
        }
    }

    private static XnbTexture2D ReadValidatedSheet(byte[] bytes, string label)
    {
        XnbTextureResult result = XnbTexture2D.Read(bytes);
        if (result.IsFailure)
        {
            throw new InvalidDataException($"{label} is not a readable Texture2D XNB: {result.Error}");
        }

        XnbTexture2D texture = result.Value;
        if (texture.SurfaceFormatId != 0
            || texture.Width != SheetWidth
            || texture.Height != SheetHeight)
        {
            throw new InvalidDataException(
                $"{label} must be a {SheetWidth}x{SheetHeight} Color Texture2D (found surfaceFormat={texture.SurfaceFormatId}, {texture.Width}x{texture.Height}).");
        }

        return texture;
    }

    private static bool IsControllerMapsFileName(string fileName)
    {
        if (!fileName.EndsWith(".xnb", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string stem = fileName[..^4];
        return string.Equals(stem, "ControllerMaps", StringComparison.OrdinalIgnoreCase)
            || stem.StartsWith("ControllerMaps.", StringComparison.OrdinalIgnoreCase);
    }

    private static Dictionary<string, string> ReadContentHashes(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        try
        {
            Dictionary<string, string>? hashes = JsonSerializer.Deserialize<Dictionary<string, string>>(bytes);
            if (hashes is null)
            {
                throw new InvalidDataException($"ContentHashes.json is not a JSON object of path -> MD5: {path}");
            }

            return new Dictionary<string, string>(hashes, PathComparer);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"ContentHashes.json is not valid JSON ({path}): {ex.Message}", ex);
        }
    }

    private static byte[] SerializeContentHashes(Dictionary<string, string> hashes)
    {
        var serializerOptions = new JsonSerializerOptions
        {
            WriteIndented = false,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        string json = JsonSerializer.Serialize(hashes, serializerOptions);
        return Encoding.UTF8.GetBytes(json + "\n");
    }

    private static string GlyphRowHash(byte[] pixels, int bandIndex)
    {
        int stride = SheetWidth * 4;
        int rowStart = (bandIndex * BandHeight + GlyphRowY) * stride;
        // Hash the full-width rows 260-285 of the band; neighboring art outside the glyph row is not included.
        return Sha256Hex(pixels.AsSpan(rowStart, GlyphRowHeight * stride).ToArray());
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static bool IsSameOrUnder(string path, string root)
    {
        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (string.Equals(fullPath, fullRoot, PathComparison))
        {
            return true;
        }

        string rootWithSeparator = fullRoot + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(rootWithSeparator, PathComparison);
    }

    private static string? FindEnclosingGitWorkTree(string path)
    {
        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        // An existing directory (including a work-tree root that is passed directly as the output path) must be
        // checked itself, not only its parent; a file or not-yet-created path starts at its parent directory.
        string? current = Directory.Exists(fullPath) ? fullPath : Path.GetDirectoryName(fullPath);
        while (!string.IsNullOrEmpty(current))
        {
            string dotGit = Path.Combine(current, ".git");
            if (Directory.Exists(dotGit) || File.Exists(dotGit))
            {
                return current;
            }

            current = Path.GetDirectoryName(current);
        }

        return null;
    }

    private sealed record PendingFile(string RelativePath, byte[] Bytes, ControllerGlyphsFileEntry Entry);
}
