using System.Text;
using System.Text.Json;
using StardewMAPI.Nx.Analyzer.Models;
using StardewMAPI.Nx.Analyzer.Reporting;

namespace StardewMAPI.Nx.Analyzer.Cli;

/// <summary>Testable entry point for the analyzer CLI.</summary>
public static class AnalyzerCli
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Run the CLI with explicit output/error writers (used by tests and Program.Main).</summary>
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        try
        {
            return RunCore(args, output, error);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static int RunCore(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0)
        {
            PrintUsage(output);
            return 2;
        }

        var command = args[0].ToLowerInvariant();
        if (command is "-h" or "--help" or "help")
        {
            PrintUsage(output);
            return 0;
        }

        if (command is not ("analyze" or "scan"))
        {
            error.WriteLine($"Unknown command '{args[0]}'.");
            PrintUsage(error);
            return 2;
        }

        var parsed = ParseArguments(args.AsSpan(1), out var parseError);
        if (parsed is null)
        {
            error.WriteLine(parseError);
            PrintUsage(error);
            return 2;
        }

        if (parsed.Help)
        {
            PrintUsage(output);
            return 0;
        }

        return command switch
        {
            "analyze" => RunAnalyze(parsed, output, error),
            "scan" => RunScan(parsed, output, error),
            _ => 2,
        };
    }

    private static int RunAnalyze(CliArguments arguments, TextWriter output, TextWriter error)
    {
        if (arguments.Targets.Count == 0)
        {
            error.WriteLine("analyze requires at least one DLL path.");
            PrintUsage(error);
            return 2;
        }

        var analyzer = new ModAnalyzer();
        var options = new AnalyzerOptions
        {
            ScanModFolder = !arguments.NoFolderScan,
        };

        var reports = new List<ModAnalysisReport>(arguments.Targets.Count);
        foreach (var target in arguments.Targets)
        {
            if (Directory.Exists(target))
            {
                error.WriteLine($"'{target}' is a directory; pass DLL paths to 'analyze' or use 'scan <mods-dir>'.");
                return 2;
            }

            reports.Add(analyzer.Analyze(target, options));
        }

        return WriteOutputs(reports, arguments, output, error, useArray: reports.Count != 1);
    }

    private static int RunScan(CliArguments arguments, TextWriter output, TextWriter error)
    {
        if (arguments.Targets.Count != 1)
        {
            error.WriteLine("scan requires exactly one mods directory.");
            PrintUsage(error);
            return 2;
        }

        var directory = arguments.Targets[0];
        if (!Directory.Exists(directory))
        {
            error.WriteLine($"Directory not found: '{directory}'.");
            return 1;
        }

        var options = new AnalyzerOptions
        {
            ScanModFolder = !arguments.NoFolderScan,
        };

        var reports = ModFolderScanner.ScanDirectory(directory, options);
        if (reports.Count == 0)
        {
            error.WriteLine($"No manifest.json or DLL files found under '{Path.GetFullPath(directory)}'.");
            return 1;
        }

        return WriteOutputs(reports, arguments, output, error, useArray: true);
    }

    private static int WriteOutputs(
        IReadOnlyList<ModAnalysisReport> reports,
        CliArguments arguments,
        TextWriter output,
        TextWriter error,
        bool useArray)
    {
        var reportFormat = arguments.ReportFormat
            ?? (arguments.ReportPath is null || arguments.ReportPath == "-"
                ? ReportFormat.Markdown
                : ModReportWriter.InferFormat(arguments.ReportPath));

        if (arguments.ReportPath == "-")
        {
            output.WriteLine(ModReportWriter.Render(reports, reportFormat).TrimEnd('\n'));
            if (arguments.JsonPath is not null && arguments.JsonPath != "-")
            {
                WriteFile(arguments.JsonPath, SerializeReports(reports, useArray));
            }

            return 0;
        }

        if (arguments.JsonPath == "-")
        {
            output.WriteLine(SerializeReports(reports, useArray));
            if (arguments.ReportPath is not null)
            {
                WriteFile(arguments.ReportPath, ModReportWriter.Render(reports, reportFormat));
            }

            return 0;
        }

        output.WriteLine(CliOutput.FormatTable(reports));
        CliOutput.WriteIssueDetails(output, reports);

        if (arguments.JsonPath is not null)
        {
            var fullJsonPath = WriteFile(arguments.JsonPath, SerializeReports(reports, useArray));
            output.WriteLine();
            output.WriteLine($"JSON report written to '{fullJsonPath}'.");
        }

        if (arguments.ReportPath is not null)
        {
            var fullReportPath = WriteFile(arguments.ReportPath, ModReportWriter.Render(reports, reportFormat));
            output.WriteLine();
            output.WriteLine($"Report written to '{fullReportPath}' ({reportFormat.ToString().ToLowerInvariant()}).");
        }

        return 0;
    }

    private static string WriteFile(string path, string content)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(fullPath, content, Utf8NoBom);
        return fullPath;
    }

    private static string SerializeReports(IReadOnlyList<ModAnalysisReport> reports, bool useArray)
    {
        if (!useArray && reports.Count == 1)
        {
            return JsonSerializer.Serialize(reports[0], JsonOptions);
        }

        return JsonSerializer.Serialize(reports, JsonOptions);
    }

    private static CliArguments? ParseArguments(ReadOnlySpan<string> args, out string? error)
    {
        error = null;
        var targets = new List<string>();
        string? jsonPath = null;
        string? reportPath = null;
        ReportFormat? reportFormat = null;
        var noFolderScan = false;
        var help = false;

        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            switch (argument)
            {
                case "--json":
                    if (!TryReadValue(args, ref index, "--json", out jsonPath, out error))
                    {
                        return null;
                    }

                    break;
                case "--report":
                    if (!TryReadValue(args, ref index, "--report", out reportPath, out error))
                    {
                        return null;
                    }

                    break;
                case "--format":
                    if (!TryReadValue(args, ref index, "--format", out var formatValue, out error))
                    {
                        return null;
                    }

                    if (!ModReportWriter.TryParseFormat(formatValue, out var parsedFormat))
                    {
                        error = $"Unsupported --format '{formatValue}'; expected markdown, text, or json.";
                        return null;
                    }

                    reportFormat = parsedFormat;
                    break;
                case "--no-folder":
                case "--no-scan-folder":
                    noFolderScan = true;
                    break;
                case "-h":
                case "--help":
                    help = true;
                    break;
                case "--":
                    for (var rest = index + 1; rest < args.Length; rest++)
                    {
                        targets.Add(args[rest]);
                    }

                    index = args.Length;
                    break;
                default:
                    if (argument.StartsWith("--json=", StringComparison.Ordinal))
                    {
                        jsonPath = argument["--json=".Length..];
                        if (string.IsNullOrWhiteSpace(jsonPath))
                        {
                            error = "--json requires a non-empty output path.";
                            return null;
                        }
                    }
                    else if (argument.StartsWith("--report=", StringComparison.Ordinal))
                    {
                        reportPath = argument["--report=".Length..];
                        if (string.IsNullOrWhiteSpace(reportPath))
                        {
                            error = "--report requires a non-empty output path.";
                            return null;
                        }
                    }
                    else if (argument.StartsWith("--format=", StringComparison.Ordinal))
                    {
                        var inlineFormatValue = argument["--format=".Length..];
                        if (!ModReportWriter.TryParseFormat(inlineFormatValue, out var inlineFormat))
                        {
                            error = $"Unsupported --format '{inlineFormatValue}'; expected markdown, text, or json.";
                            return null;
                        }

                        reportFormat = inlineFormat;
                    }
                    else if (argument.StartsWith('-'))
                    {
                        error = $"Unknown option '{argument}'.";
                        return null;
                    }
                    else
                    {
                        targets.Add(argument);
                    }

                    break;
            }
        }

        if (reportFormat.HasValue && string.IsNullOrWhiteSpace(reportPath))
        {
            error = "--format requires --report <path>.";
            return null;
        }

        if (reportPath == "-" && jsonPath == "-")
        {
            error = "Use either --json - or --report - to write to stdout, not both.";
            return null;
        }

        return new CliArguments(targets, jsonPath, reportPath, reportFormat, noFolderScan, help);
    }

    private static bool TryReadValue(
        ReadOnlySpan<string> args,
        ref int index,
        string option,
        out string? value,
        out string? error)
    {
        error = null;
        value = null;
        if (index + 1 >= args.Length)
        {
            error = $"{option} requires an output path.";
            return false;
        }

        value = args[++index];
        if (string.IsNullOrWhiteSpace(value))
        {
            error = $"{option} requires a non-empty output path.";
            return false;
        }

        return true;
    }

    private static void PrintUsage(TextWriter output)
    {
        output.WriteLine(
            """
            Usage:
              stardewmapi-nx-analyzer analyze <dll> [<dll> ...] [--json <out>] [--report <out>] [--format markdown|text|json] [--no-folder]
              stardewmapi-nx-analyzer scan <mods-dir> [--json <out>] [--report <out>] [--format markdown|text|json] [--no-folder]

            Commands:
              analyze   Analyze one or more mod DLLs and print a compatibility table (and issues).
              scan      Discover manifest.json files under a mods folder, analyze their EntryDll files
                        (classifying content packs and asset-only folders), and print a compatibility
                        table (or analyze all DLLs if no manifests are found).

            Options:
              --json <out>     Write raw analysis JSON to <out> (use '-' to print JSON to stdout instead
                               of the table). analyze writes one report object for one DLL, or an array
                               for multiple DLLs; scan always writes an array.
              --report <out>   Write a user compatibility report (mods scanned, per-mod gate verdict,
                               findings, API proxy requests, Harmony summary, bake decisions, next
                               steps) to <out> (use '-' to print the report to stdout). Parent
                               directories are created.
              --format <fmt>   Report format for --report: markdown (default), text, or json. Without
                               --format the format is inferred from the report extension (.json -> json,
                               .txt -> text, otherwise markdown).
              --no-folder      Do not read manifest.json next to analyzed assemblies (scan still
                               discovers manifests).
              -h, --help       Show this help.

            Exit codes:
              0  Analysis completed (compatibility may still be Warn/Fail or Unknown; see the report).
              1  Runtime/file error, nothing to scan, or missing scan directory.
              2  Invalid command line.
            """);
    }

    private sealed record CliArguments(
        IReadOnlyList<string> Targets,
        string? JsonPath,
        string? ReportPath,
        ReportFormat? ReportFormat,
        bool NoFolderScan,
        bool Help);
}
