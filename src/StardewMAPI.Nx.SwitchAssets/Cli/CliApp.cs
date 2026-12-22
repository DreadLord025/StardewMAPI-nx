using System.Globalization;
using System.Reflection;
using System.Text;
using StardewMAPI.Nx.SwitchAssets;

namespace StardewMAPI.Nx.SwitchAssets.Cli;

/// <summary>Command-line front end for the Switch asset tools.</summary>
public static class CliApp
{
    /// <summary>Runs the CLI with explicit writers (keeps the entry point testable).</summary>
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

        if (args[0] is "-h" or "--help" or "help")
        {
            PrintUsage(stdout);
            return 0;
        }

        return args[0].ToLowerInvariant() switch
        {
            "diff" => RunDiff(args, stdout, stderr),
            "plan" => RunPlan(args, stdout, stderr),
            "xnb" => RunXnb(args, stdout, stderr),
            "nsp" => RunNsp(args, stdout, stderr),
            "glyphs" => RunGlyphs(args, stdout, stderr),
            "version" or "--version" => RunVersion(stdout),
            _ => FailUsage(stderr, $"Unknown command '{args[0]}'.", PrintUsage),
        };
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

    private static int RunDiff(string[] args, TextWriter stdout, TextWriter stderr)
    {
        Result<ArgumentBag> parse = ParseArguments(
            args,
            startIndex: 1,
            valueOptions: ["--pc", "--switch", "--json"],
            flagOptions: ["--candidates", "--ignore-locales"]);

        if (parse.IsFailure)
        {
            return FailUsage(stderr, parse.Error!, PrintDiffUsage);
        }

        ArgumentBag bag = parse.Value;
        if (bag.HasFlag("--help"))
        {
            PrintDiffUsage(stdout);
            return 0;
        }

        if (bag.Positionals.Count > 0)
        {
            return FailUsage(stderr, $"Unexpected argument '{bag.Positionals[0]}'.", PrintDiffUsage);
        }

        string? pcDirectory = bag.GetValue("--pc");
        string? switchDirectory = bag.GetValue("--switch");
        if (pcDirectory is null)
        {
            return FailUsage(stderr, "Missing required option --pc <content-dir>.", PrintDiffUsage);
        }

        if (switchDirectory is null)
        {
            return FailUsage(stderr, "Missing required option --switch <content-dir>.", PrintDiffUsage);
        }

        try
        {
            var options = new ContentDiffOptions
            {
                IgnoreLocaleVariants = bag.HasFlag("--ignore-locales"),
            };

            ContentDiffReport report = ContentDiffService.Compare(pcDirectory, switchDirectory, options);

            string? writtenJsonPath = null;
            string? jsonOption = bag.GetValue("--json");
            if (jsonOption is not null)
            {
                writtenJsonPath = Path.GetFullPath(jsonOption);
                string? jsonDirectory = Path.GetDirectoryName(writtenJsonPath);
                if (!string.IsNullOrEmpty(jsonDirectory))
                {
                    Directory.CreateDirectory(jsonDirectory);
                }

                File.WriteAllText(
                    writtenJsonPath,
                    SwitchAssetsJson.Serialize(report) + Environment.NewLine,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }

            PrintDiffReport(stdout, report, bag.HasFlag("--candidates"), writtenJsonPath);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            stderr.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    private static int RunPlan(string[] args, TextWriter stdout, TextWriter stderr)
    {
        Result<ArgumentBag> parse = ParseArguments(
            args,
            startIndex: 1,
            valueOptions: ["--pc", "--switch", "--output", "--mode", "--explicit"],
            flagOptions: ["--ignore-locales"]);

        if (parse.IsFailure)
        {
            return FailUsage(stderr, parse.Error!, PrintPlanUsage);
        }

        ArgumentBag bag = parse.Value;
        if (bag.HasFlag("--help"))
        {
            PrintPlanUsage(stdout);
            return 0;
        }

        if (bag.Positionals.Count > 0)
        {
            return FailUsage(stderr, $"Unexpected argument '{bag.Positionals[0]}'.", PrintPlanUsage);
        }

        string? pcDirectory = bag.GetValue("--pc");
        string? switchDirectory = bag.GetValue("--switch");
        string? outputDirectory = bag.GetValue("--output");
        if (pcDirectory is null)
        {
            return FailUsage(stderr, "Missing required option --pc <content-dir>.", PrintPlanUsage);
        }

        if (switchDirectory is null)
        {
            return FailUsage(stderr, "Missing required option --switch <content-dir>.", PrintPlanUsage);
        }

        if (outputDirectory is null)
        {
            return FailUsage(stderr, "Missing required option --output <dir>.", PrintPlanUsage);
        }

        string modeText = bag.GetValue("--mode") ?? nameof(OverlayMode.SwitchAssetsOnly);
        if (!TryParseMode(modeText, out OverlayMode mode))
        {
            return FailUsage(
                stderr,
                $"Unknown overlay mode '{modeText}'. Valid modes: SwitchAssetsOnly, AllSwitchOverrides, ExplicitList.",
                PrintPlanUsage);
        }

        IReadOnlyList<string> explicitFiles = bag.GetValues("--explicit");
        if (mode == OverlayMode.ExplicitList && explicitFiles.Count == 0)
        {
            return FailUsage(
                stderr,
                "ExplicitList mode requires at least one --explicit <relative-path> option.",
                PrintPlanUsage);
        }

        if (mode != OverlayMode.ExplicitList && explicitFiles.Count > 0)
        {
            return FailUsage(
                stderr,
                "--explicit can only be used with --mode ExplicitList.",
                PrintPlanUsage);
        }

        try
        {
            var options = new ContentDiffOptions
            {
                IgnoreLocaleVariants = bag.HasFlag("--ignore-locales"),
            };

            ContentDiffReport report = ContentDiffService.Compare(pcDirectory, switchDirectory, options);
            OverlaySelection selection = mode == OverlayMode.ExplicitList
                ? OverlaySelection.Explicit(explicitFiles)
                : OverlaySelection.ForMode(mode);

            OverlayManifest manifest = OverlayPlanner.Create(report, selection);
            OverlayCopyResult copy = OverlayPlanner.CopyToPayload(manifest, outputDirectory);

            stdout.WriteLine($"Mode: {manifest.Mode}");
            stdout.WriteLine(
                $"Diff: {report.AddedFiles.Count} added, {report.RemovedFiles.Count} removed, " +
                $"{report.DifferentFiles.Count} different, {report.SameFiles.Count} same");
            stdout.WriteLine($"Overlay: copied {copy.CopiedFileCount} file(s) ({FormatBytes(copy.CopiedBytes)})");
            stdout.WriteLine($"Content: {copy.ContentDirectory}");
            stdout.WriteLine($"Manifest: {copy.ManifestPath}");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            stderr.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    private static int RunXnb(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length < 2)
        {
            return FailUsage(stderr, "Missing xnb subcommand.", PrintXnbUsage);
        }

        if (args[1] is "-h" or "--help")
        {
            PrintXnbUsage(stdout);
            return 0;
        }

        if (!string.Equals(args[1], "inspect", StringComparison.OrdinalIgnoreCase))
        {
            return FailUsage(stderr, $"Unknown xnb subcommand '{args[1]}'.", PrintXnbUsage);
        }

        Result<ArgumentBag> parse = ParseArguments(args, startIndex: 2, valueOptions: [], flagOptions: []);
        if (parse.IsFailure)
        {
            return FailUsage(stderr, parse.Error!, PrintXnbUsage);
        }

        ArgumentBag bag = parse.Value;
        if (bag.HasFlag("--help"))
        {
            PrintXnbUsage(stdout);
            return 0;
        }

        if (bag.Positionals.Count == 0)
        {
            return FailUsage(stderr, "xnb inspect requires at least one XNB file.", PrintXnbUsage);
        }

        bool anyFailed = false;
        var headers = new List<XnbHeader>();

        foreach (string file in bag.Positionals)
        {
            Result<XnbHeader> result = XnbInspector.Inspect(file);
            if (result.IsFailure)
            {
                stderr.WriteLine($"error: {result.Error}");
                anyFailed = true;
            }
            else
            {
                headers.Add(result.Value);
            }
        }

        if (headers.Count > 0)
        {
            PrintXnbHeaders(stdout, headers);
        }

        return anyFailed ? 1 : 0;
    }

    private static int RunGlyphs(string[] args, TextWriter stdout, TextWriter stderr)
    {
        Result<ArgumentBag> parse = ParseArguments(
            args,
            startIndex: 1,
            valueOptions: ["--content", "--switch-content", "--output", "--report"],
            flagOptions: ["--force"]);

        if (parse.IsFailure)
        {
            return FailUsage(stderr, parse.Error!, PrintGlyphsUsage);
        }

        ArgumentBag bag = parse.Value;
        if (bag.HasFlag("--help"))
        {
            PrintGlyphsUsage(stdout);
            return 0;
        }

        if (bag.Positionals.Count > 0)
        {
            return FailUsage(stderr, $"Unexpected argument '{bag.Positionals[0]}'.", PrintGlyphsUsage);
        }

        string? content = bag.GetValue("--content");
        string? output = bag.GetValue("--output");
        if (content is null)
        {
            return FailUsage(stderr, "Missing required option --content <desktop-content-dir>.", PrintGlyphsUsage);
        }

        if (output is null)
        {
            return FailUsage(stderr, "Missing required option --output <overlay-dir>.", PrintGlyphsUsage);
        }

        try
        {
            string reportPath = Path.GetFullPath(bag.GetValue("--report") ?? ControllerGlyphsOverlay.DefaultReportPath(output));
            ControllerGlyphsReport report = ControllerGlyphsOverlay.Create(new ControllerGlyphsOptions
            {
                ContentDirectory = content,
                SwitchContentDirectory = bag.GetValue("--switch-content"),
                OutputDirectory = output,
                ReportPath = reportPath,
                Force = bag.HasFlag("--force"),
            });

            foreach (string warning in report.Warnings)
            {
                stderr.WriteLine($"warning: {warning}");
            }

            stdout.WriteLine($"Overlay: {report.OutputDirectory}");
            stdout.WriteLine($"Layout: {report.Layout}");
            stdout.WriteLine($"ControllerMaps sheets: {report.Files.Count} (uncompressed XNB, platform w/v5/0x01)");
            stdout.WriteLine($"ContentHashes.json: {report.ContentHashesEntryCount} entries");
            stdout.WriteLine($"Report: {reportPath}");
            stdout.WriteLine("Use with: --user-content <overlay-dir> (stage_package.sh, stage_nsp.sh, stardewmapi-nx build/nsp)");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            stderr.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    private static int RunNsp(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length < 2)
        {
            return FailUsage(stderr, "Missing nsp subcommand.", PrintNspUsage);
        }

        if (args[1] is "-h" or "--help")
        {
            PrintNspUsage(stdout);
            return 0;
        }

        string subcommand = args[1].ToLowerInvariant();
        if (subcommand is "extract-help" or "extract-guide" or "guide")
        {
            stdout.WriteLine(NspExtractionGuide.Text);
            return 0;
        }

        if (subcommand != "list")
        {
            return FailUsage(stderr, $"Unknown nsp subcommand '{args[1]}'.", PrintNspUsage);
        }

        Result<ArgumentBag> parse = ParseArguments(args, startIndex: 2, valueOptions: [], flagOptions: []);
        if (parse.IsFailure)
        {
            return FailUsage(stderr, parse.Error!, PrintNspUsage);
        }

        ArgumentBag bag = parse.Value;
        if (bag.HasFlag("--help"))
        {
            PrintNspUsage(stdout);
            return 0;
        }

        if (bag.Positionals.Count != 1)
        {
            return FailUsage(stderr, "nsp list requires exactly one .nsp file.", PrintNspUsage);
        }

        Result<NspInfo> result = NspPfs0Reader.Read(bag.Positionals[0]);
        if (result.IsFailure)
        {
            stderr.WriteLine($"error: {result.Error}");
            return 1;
        }

        PrintNspInfo(stdout, result.Value);
        return 0;
    }

    private static void PrintDiffReport(TextWriter stdout, ContentDiffReport report, bool showCandidates, string? jsonPath)
    {
        stdout.WriteLine($"PC Content:     {report.PcContentDirectory}");
        stdout.WriteLine($"Switch Content: {report.SwitchContentDirectory}");
        stdout.WriteLine($"Total: PC {FormatBytes(report.TotalPcBytes)} | Switch {FormatBytes(report.TotalSwitchBytes)}");
        if (report.IgnoredLocaleFileCount > 0)
        {
            stdout.WriteLine($"Ignored locale variants: {report.IgnoredLocaleFileCount}");
        }

        stdout.WriteLine($"Added:    {report.AddedFiles.Count} file(s) ({FormatBytes(report.AddedBytes)})");
        stdout.WriteLine($"Removed:  {report.RemovedFiles.Count} file(s) ({FormatBytes(report.RemovedBytes)})");
        stdout.WriteLine(
            $"Common:   {report.CommonFiles.Count} file(s) " +
            $"[same {report.SameFiles.Count} ({FormatBytes(report.SameBytes)}), " +
            $"different {report.DifferentFiles.Count} (PC {FormatBytes(report.DifferentPcBytes)} -> Switch {FormatBytes(report.DifferentSwitchBytes)})]");
        stdout.WriteLine($"Candidates: {report.Candidates.Count} switch-specific path candidate(s)");
        stdout.WriteLine();
        stdout.WriteLine("Top-level folders:");
        stdout.WriteLine($"  {"Folder",-24} {"Added",5} {"Removed",7} {"Same",5} {"Diff",5} {"AddedBytes",12} {"RemovedBytes",12} {"DiffSwitchBytes",15}");
        foreach (FolderDiffSummary folder in report.Folders)
        {
            stdout.WriteLine(
                $"  {folder.TopLevelFolder,-24} {folder.AddedFiles,5} {folder.RemovedFiles,7} {folder.SameFiles,5} {folder.DifferentFiles,5} " +
                $"{folder.AddedBytes,12} {folder.RemovedBytes,12} {folder.DifferentSwitchBytes,15}");
        }

        if (showCandidates)
        {
            stdout.WriteLine();
            stdout.WriteLine("Candidate files:");
            if (report.Candidates.Count == 0)
            {
                stdout.WriteLine("  (none)");
            }
            else
            {
                foreach (AssetCandidate candidate in report.Candidates)
                {
                    stdout.WriteLine(
                        $"  [{candidate.Status}] {candidate.RelativePath} ({candidate.SizeBytes} bytes) - " +
                        $"{string.Join(", ", candidate.MatchReasons)}");
                }
            }
        }
        else if (report.Candidates.Count > 0)
        {
            stdout.WriteLine("Use --candidates to list candidate files.");
        }

        if (jsonPath is not null)
        {
            stdout.WriteLine($"JSON report: {jsonPath}");
        }
    }

    private static void PrintXnbHeaders(TextWriter stdout, IReadOnlyList<XnbHeader> headers)
    {
        foreach (XnbHeader header in headers)
        {
            stdout.WriteLine($"File: {header.FilePath}");
            stdout.WriteLine(
                $"  Platform: {header.PlatformIdentifier} ({header.TargetGuess}) | Version: {header.Version} | " +
                $"Flags: 0x{header.Flags:X2} [{(header.IsHiDef ? "HiDef" : "Reach")}] | Compression: {header.Compression} | " +
                $"CompressedSize: {header.CompressedSize} | DecompressedSize: {header.DecompressedSize} | " +
                $"ActualSize: {header.ActualFileSize} | SizeMatches: {(header.DeclaredSizeMatchesFile ? "yes" : "no")}");
        }

        stdout.WriteLine();
        stdout.WriteLine(
            "Notes: CompressedSize is the XNB header's declared total file size (header included). " +
            "DecompressedSize is the extra uint32 field present when compressed (LZX flag 0x80 or LZ4 flag 0x40); " +
            "for uncompressed files it equals CompressedSize. PC assets usually use platform 'w' (Windows) and " +
            "Switch assets platform 'S' (Nintendo Switch); compression/platform/version differences explain why " +
            "identical asset payloads can have different SHA-256 hashes. This inspector never decompresses payloads.");
    }

    private static void PrintNspInfo(TextWriter stdout, NspInfo info)
    {
        stdout.WriteLine($"NSP: {info.FilePath}");
        stdout.WriteLine(
            $"Container: PFS0 | File size: {FormatBytes(info.FileSize)} | Data offset: {info.DataOffset} | " +
            $"String table: {info.StringTableSize} bytes | Reserved: {info.Reserved}");
        stdout.WriteLine($"Files: {info.FileCount} (NCAs: {info.NcaCount})");
        stdout.WriteLine();
        stdout.WriteLine($"{"SizeBytes",14}  {"DataOffset",14}  Type  Name");
        foreach (NspFileEntry file in info.Files)
        {
            stdout.WriteLine($"{file.Size,14}  {file.DataOffset,14}  {(file.IsNca ? "NCA " : "    ")}  {file.Name}");
        }

        stdout.WriteLine();
        stdout.WriteLine("Note: only the unencrypted PFS0 header/table is read; no keys are used and NCA contents are not decrypted.");
        stdout.WriteLine("Run 'nsp extract-help' for external hactool/nxdt extraction instructions.");
    }

    private static string FormatBytes(long bytes) =>
        $"{bytes.ToString("N0", CultureInfo.InvariantCulture)} bytes";

    private static bool TryParseMode(string value, out OverlayMode mode)
    {
        string compact = value.Replace("-", string.Empty).Replace("_", string.Empty);
        foreach (OverlayMode candidate in Enum.GetValues<OverlayMode>())
        {
            if (string.Equals(candidate.ToString(), compact, StringComparison.OrdinalIgnoreCase))
            {
                mode = candidate;
                return true;
            }
        }

        mode = default;
        return false;
    }

    private static Result<ArgumentBag> ParseArguments(
        string[] args,
        int startIndex,
        string[] valueOptions,
        string[] flagOptions)
    {
        var valueSet = new HashSet<string>(valueOptions, StringComparer.OrdinalIgnoreCase);
        var flagSet = new HashSet<string>(flagOptions, StringComparer.OrdinalIgnoreCase);
        var bag = new ArgumentBag();

        for (int i = startIndex; i < args.Length; i++)
        {
            string arg = args[i];

            if (arg == "--")
            {
                for (int j = i + 1; j < args.Length; j++)
                {
                    bag.Positionals.Add(args[j]);
                }

                break;
            }

            if (arg is "--help" or "-h")
            {
                bag.AddFlag("--help");
                continue;
            }

            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                int equalsIndex = arg.IndexOf('=');
                string name = equalsIndex >= 0 ? arg[..equalsIndex] : arg;
                string? inlineValue = equalsIndex >= 0 ? arg[(equalsIndex + 1)..] : null;

                if (valueSet.Contains(name))
                {
                    string? value = inlineValue;
                    if (value is null)
                    {
                        if (i + 1 >= args.Length)
                        {
                            return Result<ArgumentBag>.Fail($"Option '{name}' requires a value.");
                        }

                        value = args[++i];
                    }

                    if (string.IsNullOrWhiteSpace(value))
                    {
                        return Result<ArgumentBag>.Fail($"Option '{name}' requires a non-empty value.");
                    }

                    bag.AddValue(name, value);
                }
                else if (flagSet.Contains(name))
                {
                    if (inlineValue is not null)
                    {
                        return Result<ArgumentBag>.Fail($"Option '{name}' does not take a value.");
                    }

                    bag.AddFlag(name);
                }
                else
                {
                    return Result<ArgumentBag>.Fail($"Unknown option '{name}'.");
                }
            }
            else if (arg.StartsWith('-') && arg.Length > 1)
            {
                return Result<ArgumentBag>.Fail($"Unknown option '{arg}'.");
            }
            else
            {
                bag.Positionals.Add(arg);
            }
        }

        return Result<ArgumentBag>.Ok(bag);
    }

    private static int FailUsage(TextWriter stderr, string message, Action<TextWriter> printUsage)
    {
        stderr.WriteLine($"error: {message}");
        stderr.WriteLine();
        printUsage(stderr);
        return 2;
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("StardewMAPI.Nx.SwitchAssets.Cli - Switch asset diff and overlay planner");
        writer.WriteLine();
        writer.WriteLine("Usage:");
        writer.WriteLine("  diff --pc <content-dir> --switch <content-dir> [--json <file>] [--candidates] [--ignore-locales]");
        writer.WriteLine("  plan --pc <content-dir> --switch <content-dir> --output <dir>");
        writer.WriteLine("       [--mode SwitchAssetsOnly|AllSwitchOverrides|ExplicitList] [--explicit <relative-path>]... [--ignore-locales]");
        writer.WriteLine("  xnb inspect <file.xnb>...");
        writer.WriteLine("  nsp list <file.nsp>");
        writer.WriteLine("  nsp extract-help");
        writer.WriteLine("  glyphs --content <desktop-Content> --output <overlay-dir> [--switch-content <dir>] [--report <file>] [--force]");
        writer.WriteLine();
        writer.WriteLine("The tool never embeds keys or game files. Use your own legally dumped Switch RomFS Content.");
    }

    private static void PrintDiffUsage(TextWriter writer)
    {
        writer.WriteLine("Usage: diff --pc <content-dir> --switch <content-dir> [--json <file>] [--candidates] [--ignore-locales]");
        writer.WriteLine();
        writer.WriteLine("  --pc <dir>          Desktop Stardew Content directory");
        writer.WriteLine("  --switch <dir>      Extracted Switch RomFS Content directory");
        writer.WriteLine("  --json <file>       Write the full ContentDiffReport as JSON");
        writer.WriteLine("  --candidates        Print switch-specific/controller candidate files");
        writer.WriteLine("  --ignore-locales    Exclude locale variants such as Strings.de-DE.xnb");
    }

    private static void PrintPlanUsage(TextWriter writer)
    {
        writer.WriteLine("Usage: plan --pc <content-dir> --switch <content-dir> --output <dir>");
        writer.WriteLine("            [--mode SwitchAssetsOnly|AllSwitchOverrides|ExplicitList] [--explicit <relative-path>]... [--ignore-locales]");
        writer.WriteLine();
        writer.WriteLine("  --mode SwitchAssetsOnly    Changed/added switch-specific candidates only (default)");
        writer.WriteLine("  --mode AllSwitchOverrides  Every added or differing Switch file");
        writer.WriteLine("  --mode ExplicitList        Only files named by one or more --explicit <relative-path>");
        writer.WriteLine("  --output <dir>             Copies files to <dir>/switch/StardewMAPI-nx/Content/... and writes <dir>/overlay-manifest.json");
        writer.WriteLine("  --ignore-locales           Exclude locale variants during the diff");
    }

    private static void PrintXnbUsage(TextWriter writer)
    {
        writer.WriteLine("Usage: xnb inspect <file.xnb>...");
        writer.WriteLine();
        writer.WriteLine("Parses XNB headers (magic, platform, target guess, version, flags, compression, sizes) without decompressing.");
    }

    private static void PrintGlyphsUsage(TextWriter writer)
    {
        writer.WriteLine("Usage: glyphs --content <desktop-Content-dir> --output <overlay-dir> [--switch-content <dir>] [--report <file>] [--force]");
        writer.WriteLine();
        writer.WriteLine("Builds a local --user-content overlay that makes desktop Stardew show Switch controller glyphs:");
        writer.WriteLine("  --content <dir>          Desktop Content directory (ContentHashes.json + LooseSprites/ControllerMaps*.xnb)");
        writer.WriteLine("  --output <dir>           Overlay directory (outside the repo; pass it to --user-content); must be empty unless --force");
        writer.WriteLine("  --switch-content <dir>   Optional user's own extracted Switch Content; its ControllerMaps*.xnb Switch band becomes both bands");
        writer.WriteLine("  --report <file>          Report/manifest JSON (default: <output>.controller-glyphs.json, outside the overlay)");
        writer.WriteLine("  --force                  Replace a non-empty output directory");
        writer.WriteLine();
        writer.WriteLine("Output: uncompressed LooseSprites/ControllerMaps*.xnb (band 0 = Switch band with logical A/B swap; band 2 = Switch band)");
        writer.WriteLine("        plus a merged ContentHashes.json. No game assets are embedded in this tool or repository.");
    }

    private static void PrintNspUsage(TextWriter writer)
    {
        writer.WriteLine("Usage: nsp list <file.nsp>");
        writer.WriteLine("       nsp extract-help");
        writer.WriteLine();
        writer.WriteLine("  list          Lists PFS0 entries (NCAs, tickets, etc.) with sizes; no keys or decryption");
        writer.WriteLine("  extract-help  Documents extraction with external hactool/nxdt tools (not bundled)");
    }

    private sealed class ArgumentBag
    {
        private readonly Dictionary<string, List<string>> _values = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _flags = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Positionals { get; } = [];

        public void AddValue(string name, string value)
        {
            if (!_values.TryGetValue(name, out List<string>? list))
            {
                list = [];
                _values[name] = list;
            }

            list.Add(value);
        }

        public void AddFlag(string name) => _flags.Add(name);

        public string? GetValue(string name) =>
            _values.TryGetValue(name, out List<string>? list) ? list[^1] : null;

        public IReadOnlyList<string> GetValues(string name) =>
            _values.TryGetValue(name, out List<string>? list) ? list : Array.Empty<string>();

        public bool HasFlag(string name) => _flags.Contains(name);
    }
}
