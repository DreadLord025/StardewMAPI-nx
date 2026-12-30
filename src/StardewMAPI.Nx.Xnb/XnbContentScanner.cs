namespace StardewMAPI.Nx.Xnb;

/// <summary>Scans a directory tree of XNB files and builds a content-inventory report.</summary>
public static class XnbContentScanner
{
    /// <summary>
    /// Recursively scans <paramref name="contentRoot"/> for <c>*.xnb</c> files and parses each one
    /// (decompressing LZX/LZ4 payloads as needed). Individual malformed files are reported in
    /// <see cref="XnbContentReport.Failures"/> instead of aborting the scan.
    /// </summary>
    public static Result<XnbContentReport> Scan(string contentRoot)
    {
        if (string.IsNullOrWhiteSpace(contentRoot))
        {
            return Result<XnbContentReport>.Fail("Content root directory is required.");
        }

        string fullRoot;
        try
        {
            fullRoot = Path.GetFullPath(contentRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Result<XnbContentReport>.Fail($"Invalid content root '{contentRoot}': {ex.Message}");
        }

        if (!Directory.Exists(fullRoot))
        {
            return Result<XnbContentReport>.Fail($"Content root directory not found: {fullRoot}");
        }

        string[] files;
        try
        {
            files = Directory
                .EnumerateFiles(
                    fullRoot,
                    "*",
                    new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true,
                        AttributesToSkip = 0,
                    })
                .Where(static path => string.Equals(Path.GetExtension(path), ".xnb", StringComparison.OrdinalIgnoreCase))
                .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Result<XnbContentReport>.Fail($"Unable to enumerate content root '{fullRoot}': {ex.Message}");
        }

        var platforms = new Counter();
        var versions = new Counter();
        var flags = new Counter();
        var readerStrings = new Counter();
        var readerTypeNames = new Counter();
        var primaryReaderStrings = new Counter();
        var primaryReaderTypeNames = new Counter();
        var readerAssemblies = new Counter();
        var textureFormats = new Counter();
        var failures = new List<XnbScanFailure>();
        var effects = new List<XnbEffectReport>();

        long totalXnbBytes = 0;
        long totalDecompressedBytes = 0;
        int parsedFiles = 0;

        foreach (string file in files)
        {
            string relativePath = Path.GetRelativePath(fullRoot, file).Replace('\\', '/');
            long fileSize;
            try
            {
                fileSize = new FileInfo(file).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                fileSize = 0;
            }

            totalXnbBytes += fileSize;

            Result<XnbDocument> result;
            try
            {
                result = XnbDocument.Read(file);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result = Result<XnbDocument>.Fail($"Unable to read file: {ex.Message}");
            }

            if (result.IsFailure)
            {
                failures.Add(new XnbScanFailure(relativePath, result.Error!));
                continue;
            }

            XnbDocument document = result.Value;
            parsedFiles++;
            totalDecompressedBytes += document.Header.DecompressedSize;

            platforms.Increment($"{document.Header.PlatformIdentifier} ({document.Header.TargetGuess})");
            versions.Increment($"v{document.Header.Version}");
            flags.Increment($"0x{document.Header.Flags:X2} ({XnbFormat.DescribeFlags(document.Header.Flags)})");

            foreach (XnbTypeReaderInfo reader in document.TypeReaders)
            {
                readerStrings.Increment(reader.Name);
                readerTypeNames.Increment(reader.TypeName);
                readerAssemblies.Increment(reader.AssemblyQualification ?? "(none)");
            }

            if (document.PrimaryReaderName is { } primaryName)
            {
                primaryReaderStrings.Increment(primaryName);
                primaryReaderTypeNames.Increment(XnbTypeNames.GetTypeName(primaryName));
            }
            else
            {
                primaryReaderStrings.Increment("(none)");
                primaryReaderTypeNames.Increment("(none)");
            }

            if (document.Texture is { } texture)
            {
                textureFormats.Increment(texture.SurfaceFormatName);
            }

            if (document.Effect is { } effect)
            {
                effects.Add(new XnbEffectReport
                {
                    Path = relativePath,
                    FileSize = fileSize,
                    Platform = $"{document.Header.PlatformIdentifier} ({document.Header.TargetGuess})",
                    Flags = $"0x{document.Header.Flags:X2} ({XnbFormat.DescribeFlags(document.Header.Flags)})",
                    Version = document.Header.Version,
                    ReaderStrings = document.TypeReaders.Select(static reader => reader.Name).ToArray(),
                    DataSize = effect.DataSize,
                    MgfxSignature = effect.Signature,
                    MgfxVersion = effect.Version,
                    MgfxProfileId = effect.ProfileId,
                    MgfxProfileName = effect.ProfileName,
                    EffectKey = effect.EffectKey,
                    LoadableByDesktopVk3861 = effect.IsLoadableByDesktopVk3861,
                });
            }
        }

        return Result<XnbContentReport>.Ok(new XnbContentReport
        {
            ContentRoot = fullRoot,
            TotalXnbFiles = files.Length,
            ParsedFiles = parsedFiles,
            TotalXnbBytes = totalXnbBytes,
            TotalDecompressedPayloadBytes = totalDecompressedBytes,
            Failures = failures,
            Platforms = platforms.ToSortedEntries(),
            Versions = versions.ToSortedEntries(),
            Flags = flags.ToSortedEntries(),
            ReaderStrings = readerStrings.ToSortedEntries(),
            ReaderTypeNames = readerTypeNames.ToSortedEntries(),
            PrimaryReaderStrings = primaryReaderStrings.ToSortedEntries(),
            PrimaryReaderTypeNames = primaryReaderTypeNames.ToSortedEntries(),
            ReaderAssemblies = readerAssemblies.ToSortedEntries(),
            TextureFormats = textureFormats.ToSortedEntries(),
            Effects = effects,
        });
    }

    private sealed class Counter
    {
        private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);

        public void Increment(string key) => _counts[key] = _counts.GetValueOrDefault(key) + 1;

        public IReadOnlyList<XnbCountEntry> ToSortedEntries() => _counts
            .OrderByDescending(static pair => pair.Value)
            .ThenBy(static pair => pair.Key, StringComparer.Ordinal)
            .Select(static pair => new XnbCountEntry(pair.Key, pair.Value))
            .ToArray();
    }
}
