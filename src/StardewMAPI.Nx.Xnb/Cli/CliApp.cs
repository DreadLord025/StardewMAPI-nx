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

        Result<XnbContentReport> scan = XnbContentScanner.Scan(contentRoot);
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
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
