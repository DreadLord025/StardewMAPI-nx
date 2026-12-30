using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace StardewMAPI.Nx.Xnb.Cli;

/// <summary>Command-line front end for the XNB content audit tools.</summary>
public static class CliApp
{
    /// <summary>Runs the CLI with explicit writers so the entry point stays testable.</summary>
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        if (args.Length == 0)
        {
            PrintUsage(stderr);
            return 2;
        }

        return args[0].ToLowerInvariant() switch
        {
            "-h" or "--help" or "help" => RunHelp(stdout),
            "scan" => RunScan(args, stdout, stderr),
            "inspect" => RunInspect(args, stdout, stderr),
            "lz4" => RunLz4(args, stdout, stderr),
            "version" or "--version" => RunVersion(stdout),
            _ => FailUsage(stderr, $"Unknown command '{args[0]}'."),
        };
    }

    private static int RunHelp(TextWriter stdout)
    {
        PrintUsage(stdout);
        return 0;
    }

    private static int RunVersion(TextWriter stdout)
    {
        Assembly assembly = typeof(CliApp).Assembly;
        string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "unknown";
        stdout.WriteLine($"{assembly.GetName().Name} {version}");
        return 0;
    }

    private static int RunScan(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? contentRoot = null;
        string? jsonPath = null;

        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--json":
                    if (i + 1 >= args.Length)
                    {
                        return FailUsage(stderr, "Missing value for --json <path>.");
                    }

                    jsonPath = args[++i];
                    break;
                case "-h":
                case "--help":
                    PrintScanUsage(stdout);
                    return 0;
                default:
                    if (args[i].StartsWith('-'))
                    {
                        return FailUsage(stderr, $"Unknown option '{args[i]}'.");
                    }

                    if (contentRoot is not null)
                    {
                        return FailUsage(stderr, $"Unexpected argument '{args[i]}'.");
                    }

                    contentRoot = args[i];
                    break;
            }
        }

        if (contentRoot is null)
        {
            return FailUsage(stderr, "Missing required argument <content-dir>.");
        }

        Result<XnbContentReport> scan;
        try
        {
            scan = XnbContentScanner.Scan(contentRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            stderr.WriteLine($"error: {ex.Message}");
            return 1;
        }

        if (scan.IsFailure)
        {
            stderr.WriteLine($"error: {scan.Error}");
            return 1;
        }

        XnbContentReport report = scan.Value;
        stdout.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Scanned {report.TotalXnbFiles} XNB files ({report.ParsedFiles} parsed, {report.Failures.Count} failed); {report.TotalXnbBytes} bytes on disk, {report.TotalDecompressedPayloadBytes} bytes decompressed payload."));

        PrintSection(stdout, "Platforms", report.Platforms);
        PrintSection(stdout, "Versions", report.Versions);
        PrintSection(stdout, "Flags", report.Flags);
        PrintSection(stdout, "Primary reader type names", report.PrimaryReaderTypeNames);
        PrintSection(stdout, "Reader type names", report.ReaderTypeNames);
        PrintSection(stdout, "Reader assemblies", report.ReaderAssemblies);
        PrintSection(stdout, "Texture formats", report.TextureFormats);

        stdout.WriteLine("Effects:");
        if (report.Effects.Count == 0)
        {
            stdout.WriteLine("  (none)");
        }
        else
        {
            foreach (XnbEffectReport effect in report.Effects)
            {
                stdout.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"  {effect.Path}: size={effect.FileSize} platform={effect.Platform} flags={effect.Flags} MGFX v{effect.MgfxVersion} profile={effect.MgfxProfileId} ({effect.MgfxProfileName}) dataSize={effect.DataSize} loadableByDesktopVk3861={effect.LoadableByDesktopVk3861}"));
            }
        }

        if (report.Failures.Count > 0)
        {
            stdout.WriteLine("Failures:");
            foreach (XnbScanFailure failure in report.Failures)
            {
                stdout.WriteLine($"  {failure.Path}: {failure.Error}");
            }
        }

        if (jsonPath is not null)
        {
            try
            {
                string? directory = Path.GetDirectoryName(Path.GetFullPath(jsonPath));
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllText(jsonPath, JsonSerializer.Serialize(report, XnbJsonContext.Default.XnbContentReport));
                stdout.WriteLine($"Wrote JSON report: {Path.GetFullPath(jsonPath)}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
            {
                stderr.WriteLine($"error: unable to write '{jsonPath}': {ex.Message}");
                return 1;
            }
        }

        return report.Failures.Count == 0 ? 0 : 3;
    }

    private static int RunInspect(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? file = null;
        bool json = false;

        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--json":
                    json = true;
                    break;
                case "-h":
                case "--help":
                    PrintInspectUsage(stdout);
                    return 0;
                default:
                    if (args[i].StartsWith('-'))
                    {
                        return FailUsage(stderr, $"Unknown option '{args[i]}'.");
                    }

                    if (file is not null)
                    {
                        return FailUsage(stderr, $"Unexpected argument '{args[i]}'.");
                    }

                    file = args[i];
                    break;
            }
        }

        if (file is null)
        {
            return FailUsage(stderr, "Missing required argument <xnb-file>.");
        }

        Result<XnbDocument> result = XnbDocument.Read(file);
        if (result.IsFailure)
        {
            stderr.WriteLine($"error: {result.Error}");
            return 1;
        }

        XnbDocument document = result.Value;
        if (json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(document, XnbJsonContext.Default.XnbDocument));
            return 0;
        }

        XnbHeader header = document.Header;
        stdout.WriteLine($"File: {Path.GetFullPath(file)}");
        stdout.WriteLine($"Header: platform={header.PlatformIdentifier} ({header.TargetGuess}) version={header.Version} flags=0x{header.Flags:X2} ({XnbFormat.DescribeFlags(header.Flags)}) compressed={header.IsCompressed} declaredSize={header.DeclaredSize} decompressedSize={header.DecompressedSize}");
        stdout.WriteLine($"Type readers ({document.TypeReaders.Count}):");
        for (int i = 0; i < document.TypeReaders.Count; i++)
        {
            XnbTypeReaderInfo reader = document.TypeReaders[i];
            stdout.WriteLine($"  [{i + 1}] {reader.Name} (reader version {reader.Version})");
        }

        stdout.WriteLine($"Shared resources: {document.SharedResourceCount}");
        stdout.WriteLine($"Primary reader index: {document.PrimaryReaderIndex} ({document.PrimaryReaderTypeName ?? "(none)"})");

        if (document.Texture is { } texture)
        {
            stdout.WriteLine($"Texture2D: format={texture.SurfaceFormatName} ({texture.SurfaceFormatId}) width={texture.Width} height={texture.Height} levels={texture.LevelCount}");
        }

        if (document.Effect is { } effect)
        {
            stdout.WriteLine($"Effect: dataSize={effect.DataSize} signature={effect.Signature} MGFX version={effect.Version} profile={effect.ProfileId} ({effect.ProfileName}) effectKey=0x{effect.EffectKey:X8} loadableByDesktopVk3861={effect.IsLoadableByDesktopVk3861}");
        }

        return 0;
    }

    /// <summary>
    /// Build-time transcoder: rewrites LZX/LZ4-compressed XNB files under a Content tree as raw LZ4 streams
    /// (MonoGame flag 0x40) so the Switch build decodes them with Lz4DecoderStream instead of the managed
    /// LzxDecoder. Dry run unless --apply is passed.
    /// </summary>
    private static int RunLz4(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? contentRoot = null;
        bool apply = false;
        HashSet<string>? categories = null;

        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--apply":
                    apply = true;
                    break;
                case "--categories":
                    if (i + 1 >= args.Length)
                    {
                        return FailUsage(stderr, "Missing value for --categories <name,...>.");
                    }

                    categories = new HashSet<string>(args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);
                    break;
                case "-h":
                case "--help":
                    PrintLz4Usage(stdout);
                    return 0;
                default:
                    if (args[i].StartsWith("--", StringComparison.Ordinal))
                    {
                        return FailUsage(stderr, $"Unknown option '{args[i]}'.");
                    }

                    if (contentRoot is not null)
                    {
                        return FailUsage(stderr, $"Unexpected argument '{args[i]}'.");
                    }

                    contentRoot = args[i];
                    break;
            }
        }

        if (contentRoot is null)
        {
            return FailUsage(stderr, "Missing required argument <content-dir>.");
        }

        if (!Directory.Exists(contentRoot))
        {
            stderr.WriteLine($"error: content directory not found: {contentRoot}");
            return 1;
        }

        string root;
        List<string> files;
        try
        {
            root = Path.GetFullPath(contentRoot);
            files = Directory.EnumerateFiles(
                    root,
                    "*.xnb",
                    new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true,
                        AttributesToSkip = 0,
                    })
                .OrderBy(static path => path, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            stderr.WriteLine($"error: unable to enumerate content directory '{contentRoot}': {ex.Message}");
            return 1;
        }

        var stats = new SortedDictionary<string, (int Seen, int Changed, long InBytes, long OutBytes, long PayloadBytes)>(StringComparer.OrdinalIgnoreCase);
        var failures = new List<(string Path, string Error)>();

        foreach (string file in files)
        {
            string relative = Path.GetRelativePath(root, file);
            int slash = relative.IndexOfAny(['/', '\\']);
            string category = slash > 0 ? relative[..slash] : "(root)";
            if (categories is not null && !categories.Contains(category))
            {
                continue;
            }

            byte[] input;
            try
            {
                input = File.ReadAllBytes(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add((relative, ex.Message));
                continue;
            }

            Result<XnbTranscodeResult> result;
            try
            {
                result = XnbLz4Transcoder.ToLz4(input);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failures.Add((relative, ex.Message));
                continue;
            }

            if (result.IsFailure)
            {
                // Non-compressed or unrecognised XNB files are not errors for this tool.
                if (input.Length >= 6 && input[0] == (byte)'X' && input[1] == (byte)'N' && input[2] == (byte)'B' && XnbHeader.Parse(input).IsSuccess)
                {
                    failures.Add((relative, result.Error!));
                }

                continue;
            }

            XnbTranscodeResult transcoded = result.Value;
            bool changed = transcoded.InputCompression != XnbCompression.None && !ReferenceEquals(transcoded.Bytes, input);
            stats.TryGetValue(category, out var entry);
            entry.Seen += transcoded.InputCompression == XnbCompression.None ? 0 : 1;
            entry.InBytes += input.Length;
            entry.PayloadBytes += transcoded.PayloadSize;
            if (changed)
            {
                entry.Changed++;
                entry.OutBytes += transcoded.Bytes.Length;
                if (apply)
                {
                    try
                    {
                        string temp = file + ".lz4tmp";
                        File.WriteAllBytes(temp, transcoded.Bytes);
                        File.Move(temp, file, overwrite: true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        failures.Add((relative, ex.Message));
                    }
                }
            }
            else
            {
                entry.OutBytes += input.Length;
            }

            stats[category] = entry;
        }

        long totalSeen = 0, totalChanged = 0, totalIn = 0, totalOut = 0, totalPayload = 0;
        foreach ((string category, var entry) in stats)
        {
            totalSeen += entry.Seen;
            totalChanged += entry.Changed;
            totalIn += entry.InBytes;
            totalOut += entry.OutBytes;
            totalPayload += entry.PayloadBytes;
            stdout.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  {category,-16} compressed={entry.Seen,5} rewritten={entry.Changed,5} bytes={entry.InBytes} -> {entry.OutBytes} ({(entry.OutBytes - entry.InBytes >= 0 ? "+" : "")}{entry.OutBytes - entry.InBytes}; payload {entry.PayloadBytes})"));
        }

        stdout.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"XNB->LZ4 {(apply ? "applied" : "dry run")}: {totalChanged} of {totalSeen} compressed XNB files rewritten; {totalIn} -> {totalOut} bytes ({(totalOut - totalIn >= 0 ? "+" : "")}{totalOut - totalIn}); decompressed payload {totalPayload} bytes."));

        if (failures.Count > 0)
        {
            foreach ((string path, string error) in failures)
            {
                stderr.WriteLine($"error: {path}: {error}");
            }

            return 3;
        }

        return 0;
    }

    private static void PrintLz4Usage(TextWriter writer)
    {
        writer.WriteLine("Usage: xnb-scan lz4 <content-dir> [--apply] [--categories <name,...>]");
        writer.WriteLine("  Rewrites LZX/LZ4-compressed XNB files as raw LZ4 streams (MonoGame flag 0x40) read by");
        writer.WriteLine("  Lz4DecoderStream; incompressible payloads become uncompressed XNB. Dry run without --apply.");
    }

    private static void PrintSection(TextWriter stdout, string title, IReadOnlyList<XnbCountEntry> entries)
    {
        stdout.WriteLine($"{title}:");
        foreach (XnbCountEntry entry in entries)
        {
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {entry.Count,6}  {entry.Key}"));
        }
    }

    private static int FailUsage(TextWriter stderr, string message)
    {
        stderr.WriteLine($"error: {message}");
        PrintUsage(stderr);
        return 2;
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("Usage:");
        writer.WriteLine("  xnb-scan scan <content-dir> [--json <report.json>]   Scan a Content tree and print an XNB inventory");
        writer.WriteLine("  xnb-scan inspect <xnb-file> [--json]                 Inspect one XNB file (header, readers, Texture2D/Effect info)");
        writer.WriteLine("  xnb-scan lz4 <content-dir> [--apply] [--categories <name,...>]");
        writer.WriteLine("                                                       Rewrite LZX/LZ4 XNBs as raw LZ4 streams (dry run without --apply)");
        writer.WriteLine("  xnb-scan version                                     Show the tool version");
    }

    private static void PrintScanUsage(TextWriter writer)
    {
        writer.WriteLine("Usage: xnb-scan scan <content-dir> [--json <report.json>]");
    }

    private static void PrintInspectUsage(TextWriter writer)
    {
        writer.WriteLine("Usage: xnb-scan inspect <xnb-file> [--json]");
    }
}
