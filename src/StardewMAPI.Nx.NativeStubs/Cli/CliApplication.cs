using System.Globalization;

namespace StardewMAPI.Nx.NativeStubs.Cli;

/// <summary>
/// Testable text front-end for the P/Invoke scanner and C stub generator:
/// <code>
/// scan --game-dir &lt;dir&gt; [--json &lt;out&gt;|-] [--policy &lt;file&gt;]
/// generate --game-dir &lt;dir&gt; --output-dir &lt;dir&gt; [--policy &lt;file&gt;] [--json &lt;out&gt;|-]
/// </code>
/// </summary>
public static class CliApplication
{
    /// <summary>Exit code for a successful operation.</summary>
    public const int ExitSuccess = 0;

    /// <summary>Exit code for an I/O, validation or generation error.</summary>
    public const int ExitError = 1;

    /// <summary>Exit code for invalid command line usage.</summary>
    public const int ExitUsage = 2;

    /// <summary>Executes the CLI against explicit output writers and returns the process exit code.</summary>
    /// <param name="args">Command line arguments.</param>
    /// <param name="stdout">Standard output writer for reports and summaries.</param>
    /// <param name="stderr">Standard error writer for diagnostics and usage errors.</param>
    /// <returns>0 on success, 1 on I/O/validation error, 2 on usage error.</returns>
    public static int Execute(string[] args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        if (args.Length == 0)
        {
            return UsageError(stderr, "No command specified.");
        }

        return args[0] switch
        {
            "-h" or "--help" or "help" => ShowHelp(stdout),
            "scan" => RunScan(args[1..], stdout, stderr),
            "generate" => RunGenerate(args[1..], stdout, stderr),
            _ => UsageError(stderr, $"Unknown command '{args[0]}'."),
        };
    }

    private static int ShowHelp(TextWriter output)
    {
        PrintUsage(output);
        return ExitSuccess;
    }

    private static int RunScan(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (!TryParseOptions(args, allowOutputDir: false, stderr, out ParsedOptions options))
        {
            return ExitUsage;
        }

        if (string.IsNullOrWhiteSpace(options.GameDir))
        {
            return UsageError(stderr, "scan requires --game-dir <dir>.");
        }

        PInvokePolicy policy = PInvokePolicy.Default;
        if (options.PolicyPath is not null)
        {
            PolicyLoadResult load = PInvokePolicyLoader.LoadFile(options.PolicyPath);
            if (load.Policy is not { } loadedPolicy)
            {
                stderr.WriteLine(Invariant($"error: {load.Error}"));
                return ExitError;
            }

            policy = loadedPolicy;
        }

        if (!TryGetFullPath(options.GameDir, "game directory", stderr, out string fullGameDir))
        {
            return ExitError;
        }

        if (!Directory.Exists(fullGameDir))
        {
            stderr.WriteLine(Invariant($"error: Game directory not found: '{fullGameDir}'."));
            return ExitError;
        }

        string? jsonPath = options.JsonPath;
        string? fullJsonPath = null;
        if (jsonPath is not null && jsonPath != "-")
        {
            if (!TryGetFullPath(jsonPath, "JSON report path", stderr, out fullJsonPath))
            {
                return ExitError;
            }

            if (IsInsideDirectory(fullJsonPath, fullGameDir))
            {
                stderr.WriteLine(Invariant($"error: refusing to write the JSON report inside the game directory ('{fullJsonPath}')."));
                return ExitError;
            }
        }

        try
        {
            PInvokeScanReport report = PInvokeScanner.ScanDirectory(fullGameDir, new PInvokeScanOptions { Policy = policy });
            if (jsonPath == "-")
            {
                stdout.WriteLine(NativeStubsJson.Serialize(report));
            }
            else
            {
                if (fullJsonPath is not null)
                {
                    NativeStubsJson.WriteFile(fullJsonPath, report);
                }

                CliReportPrinter.PrintScan(report, stdout);
                if (fullJsonPath is not null)
                {
                    stdout.WriteLine(Invariant($"Report: {fullJsonPath}"));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            stderr.WriteLine(Invariant($"error: {ex.Message}"));
            return ExitError;
        }

        return ExitSuccess;
    }

    private static int RunGenerate(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (!TryParseOptions(args, allowOutputDir: true, stderr, out ParsedOptions options))
        {
            return ExitUsage;
        }

        if (string.IsNullOrWhiteSpace(options.GameDir))
        {
            return UsageError(stderr, "generate requires --game-dir <dir>.");
        }

        if (string.IsNullOrWhiteSpace(options.OutputDir))
        {
            return UsageError(stderr, "generate requires --output-dir <dir>.");
        }

        PInvokePolicy policy = PInvokePolicy.Default;
        if (options.PolicyPath is not null)
        {
            PolicyLoadResult load = PInvokePolicyLoader.LoadFile(options.PolicyPath);
            if (load.Policy is not { } loadedPolicy)
            {
                stderr.WriteLine(Invariant($"error: {load.Error}"));
                return ExitError;
            }

            policy = loadedPolicy;
        }

        if (!TryGetFullPath(options.GameDir, "game directory", stderr, out string fullGameDir))
        {
            return ExitError;
        }

        if (!Directory.Exists(fullGameDir))
        {
            stderr.WriteLine(Invariant($"error: Game directory not found: '{fullGameDir}'."));
            return ExitError;
        }

        if (!TryGetFullPath(options.OutputDir, "output directory", stderr, out string fullOutputDir))
        {
            return ExitError;
        }

        if (IsInsideDirectory(fullOutputDir, fullGameDir))
        {
            stderr.WriteLine(Invariant($"error: refusing to write generated files inside the game directory ('{fullOutputDir}')."));
            return ExitError;
        }

        string? jsonPath = options.JsonPath;
        string? fullJsonPath = null;
        if (jsonPath is not null && jsonPath != "-")
        {
            if (!TryGetFullPath(jsonPath, "JSON report path", stderr, out fullJsonPath))
            {
                return ExitError;
            }

            if (IsInsideDirectory(fullJsonPath, fullGameDir))
            {
                stderr.WriteLine(Invariant($"error: refusing to write the JSON report inside the game directory ('{fullJsonPath}')."));
                return ExitError;
            }
        }

        try
        {
            PInvokeScanReport report = PInvokeScanner.ScanDirectory(fullGameDir, new PInvokeScanOptions { Policy = policy });
            StubGenerationResult result = StubGenerator.Generate(report, fullOutputDir, new StubGenerationOptions { Policy = policy });
            if (jsonPath == "-")
            {
                stdout.WriteLine(NativeStubsJson.Serialize(result));
            }
            else
            {
                if (fullJsonPath is not null)
                {
                    NativeStubsJson.WriteFile(fullJsonPath, result);
                }

                CliReportPrinter.PrintGeneration(fullGameDir, result, stdout);
                if (fullJsonPath is not null)
                {
                    stdout.WriteLine(Invariant($"JSON: {fullJsonPath}"));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            stderr.WriteLine(Invariant($"error: {ex.Message}"));
            return ExitError;
        }

        return ExitSuccess;
    }

    private static bool TryParseOptions(string[] args, bool allowOutputDir, TextWriter stderr, out ParsedOptions options)
    {
        options = new ParsedOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (!arg.StartsWith('-'))
            {
                stderr.WriteLine(Invariant($"error: Unexpected argument '{arg}'."));
                PrintUsage(stderr);
                return false;
            }

            string name = arg;
            string? inlineValue = null;
            int equals = arg.IndexOf('=');
            if (equals > 0)
            {
                name = arg[..equals];
                inlineValue = arg[(equals + 1)..];
            }

            switch (name)
            {
                case "--game-dir":
                    if (!TryReadOptionValue(args, ref i, name, inlineValue, allowDashOnly: false, stderr, out string gameDir))
                    {
                        return false;
                    }

                    options.GameDir = gameDir;
                    break;

                case "--output-dir" when allowOutputDir:
                    if (!TryReadOptionValue(args, ref i, name, inlineValue, allowDashOnly: false, stderr, out string outputDir))
                    {
                        return false;
                    }

                    options.OutputDir = outputDir;
                    break;

                case "--json":
                    if (!TryReadOptionValue(args, ref i, name, inlineValue, allowDashOnly: true, stderr, out string jsonPath))
                    {
                        return false;
                    }

                    options.JsonPath = jsonPath;
                    break;

                case "--policy":
                    if (!TryReadOptionValue(args, ref i, name, inlineValue, allowDashOnly: false, stderr, out string policyPath))
                    {
                        return false;
                    }

                    options.PolicyPath = policyPath;
                    break;

                default:
                    stderr.WriteLine(Invariant($"error: Unknown option '{arg}'."));
                    PrintUsage(stderr);
                    return false;
            }
        }

        return true;
    }

    private static bool TryReadOptionValue(
        string[] args,
        ref int index,
        string option,
        string? inlineValue,
        bool allowDashOnly,
        TextWriter stderr,
        out string value)
    {
        if (inlineValue is not null)
        {
            if (string.IsNullOrWhiteSpace(inlineValue))
            {
                stderr.WriteLine(Invariant($"error: {option} requires a non-empty value."));
                PrintUsage(stderr);
                value = string.Empty;
                return false;
            }

            value = inlineValue;
            return true;
        }

        if (index + 1 >= args.Length
            || (args[index + 1].StartsWith('-') && !(allowDashOnly && args[index + 1] == "-")))
        {
            stderr.WriteLine(Invariant($"error: {option} requires a value."));
            PrintUsage(stderr);
            value = string.Empty;
            return false;
        }

        index++;
        value = args[index];
        return true;
    }

    private static bool TryGetFullPath(string path, string description, TextWriter stderr, out string fullPath)
    {
        try
        {
            fullPath = Path.GetFullPath(path);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            stderr.WriteLine(Invariant($"error: Invalid {description} '{path}': {ex.Message}"));
            fullPath = string.Empty;
            return false;
        }
    }

    private static bool IsInsideDirectory(string path, string directory)
    {
        string normalizedDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        string normalizedPath = Path.GetFullPath(path);
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(normalizedPath, normalizedDirectory, comparison))
        {
            return true;
        }

        string prefix = normalizedDirectory + Path.DirectorySeparatorChar;
        return normalizedPath.StartsWith(prefix, comparison);
    }

    private static int UsageError(TextWriter stderr, string message)
    {
        stderr.WriteLine(Invariant($"error: {message}"));
        PrintUsage(stderr);
        return ExitUsage;
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("Usage:");
        writer.WriteLine("  stardewmapi-nx-native-stubs scan --game-dir <dir> [--json <out>|-] [--policy <file>]");
        writer.WriteLine("  stardewmapi-nx-native-stubs generate --game-dir <dir> --output-dir <dir> [--policy <file>] [--json <out>|-]");
        writer.WriteLine();
        writer.WriteLine("Commands:");
        writer.WriteLine("  scan      Scan managed assemblies under --game-dir for DllImport imports and print a summary");
        writer.WriteLine("            (libraries, symbols, importers, collisions, warnings). With --json the report is");
        writer.WriteLine("            written to <out> (or stdout when '-'), and the summary is printed otherwise.");
        writer.WriteLine("  generate  Also write pinvoke_stubs.c, pinvoke_stubs.h and pinvoke-report.json into --output-dir.");
        writer.WriteLine("            --json <out> additionally writes the generation JSON report ('-' = stdout only).");
        writer.WriteLine();
        writer.WriteLine("Exit codes: 0 success, 1 I/O or validation error, 2 usage error.");
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private sealed class ParsedOptions
    {
        public string? GameDir { get; set; }

        public string? OutputDir { get; set; }

        public string? JsonPath { get; set; }

        public string? PolicyPath { get; set; }
    }
}
