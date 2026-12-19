using System.Text;
using System.Text.Json;
using StardewMAPI.Nx.Analyzer.Models;

namespace StardewMAPI.Nx.Analyzer.Cli;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    public static int Main(string[] args)
    {
        try
        {
            return Run(args);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 2;
        }

        var command = args[0].ToLowerInvariant();
        if (command is "-h" or "--help" or "help")
        {
            PrintUsage();
            return 0;
        }

        if (command is not ("analyze" or "scan"))
        {
            Console.Error.WriteLine($"Unknown command '{args[0]}'.");
            PrintUsage();
            return 2;
        }

        var parsed = ParseArguments(args.AsSpan(1), out var parseError);
        if (parsed is null)
        {
            Console.Error.WriteLine(parseError);
            PrintUsage();
            return 2;
        }

        if (parsed.Help)
        {
            PrintUsage();
            return 0;
        }

        return command switch
        {
            "analyze" => RunAnalyze(parsed),
            "scan" => RunScan(parsed),
            _ => 2,
        };
    }

    private static int RunAnalyze(CliArguments arguments)
    {
        if (arguments.Targets.Count == 0)
        {
            Console.Error.WriteLine("analyze requires at least one DLL path.");
            PrintUsage();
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
                Console.Error.WriteLine($"'{target}' is a directory; pass DLL paths to 'analyze' or use 'scan <mods-dir>'.");
                return 2;
            }

            reports.Add(analyzer.Analyze(target, options));
        }

        return WriteReports(reports, arguments.JsonPath, useArray: reports.Count != 1);
    }

    private static int RunScan(CliArguments arguments)
    {
        if (arguments.Targets.Count != 1)
        {
            Console.Error.WriteLine("scan requires exactly one mods directory.");
            PrintUsage();
            return 2;
        }

        var directory = arguments.Targets[0];
        if (!Directory.Exists(directory))
        {
            Console.Error.WriteLine($"Directory not found: '{directory}'.");
            return 1;
        }

        var options = new AnalyzerOptions
        {
            ScanModFolder = !arguments.NoFolderScan,
        };

        var reports = ModFolderScanner.ScanDirectory(directory, options);
        if (reports.Count == 0)
        {
            Console.Error.WriteLine($"No manifest.json or DLL files found under '{Path.GetFullPath(directory)}'.");
            return 1;
        }

        return WriteReports(reports, arguments.JsonPath, useArray: true);
    }

    private static int WriteReports(IReadOnlyList<ModAnalysisReport> reports, string? jsonPath, bool useArray)
    {
        if (jsonPath == "-")
        {
            Console.Out.WriteLine(SerializeReports(reports, useArray));
            return 0;
        }

        Console.Out.WriteLine(CliOutput.FormatTable(reports));
        CliOutput.WriteIssueDetails(Console.Out, reports);

        if (jsonPath is not null)
        {
            var fullOutputPath = Path.GetFullPath(jsonPath);
            var outputDirectory = Path.GetDirectoryName(fullOutputPath);
            if (!string.IsNullOrEmpty(outputDirectory))
            {
                Directory.CreateDirectory(outputDirectory);
            }

            File.WriteAllText(fullOutputPath, SerializeReports(reports, useArray), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Console.Out.WriteLine();
            Console.Out.WriteLine($"JSON report written to '{fullOutputPath}'.");
        }

        return 0;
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
        var noFolderScan = false;
        var help = false;

        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            switch (argument)
            {
                case "--json":
                    if (index + 1 >= args.Length)
                    {
                        error = "--json requires an output path (or '-' for stdout).";
                        return null;
                    }

                    jsonPath = args[++index];
                    if (string.IsNullOrWhiteSpace(jsonPath))
                    {
                        error = "--json requires a non-empty output path.";
                        return null;
                    }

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

        return new CliArguments(targets, jsonPath, noFolderScan, help);
    }

    private static void PrintUsage()
    {
        Console.Out.WriteLine(
            """
            Usage:
              stardewmapi-nx-analyzer analyze <dll> [<dll> ...] [--json <out>] [--no-folder]
              stardewmapi-nx-analyzer scan <mods-dir> [--json <out>] [--no-folder]

            Commands:
              analyze   Analyze one or more mod DLLs and print a compatibility table (and issues).
              scan      Discover manifest.json files under a mods folder, analyze their EntryDll files,
                        and print a compatibility table (or all DLLs if no manifests are found).

            Options:
              --json <out>   Write JSON to <out> (use '-' to print JSON to stdout instead of the table).
                             analyze writes one report object for one DLL, or an array for multiple DLLs;
                             scan always writes an array.
              --no-folder    Do not read manifest.json next to analyzed assemblies.
              -h, --help     Show this help.

            Exit codes:
              0  Analysis completed (compatibility may still be Amber, Red, or Unknown).
              1  Runtime/file error, nothing to scan, or missing scan directory.
              2  Invalid command line.
            """);
    }

    private sealed record CliArguments(
        IReadOnlyList<string> Targets,
        string? JsonPath,
        bool NoFolderScan,
        bool Help);
}
