using System.Globalization;
using StardewMAPI.Nx.Xnb;

namespace StardewMAPI.Nx.ContentReaders.Cli;

/// <summary>
/// Testable text front-end for the content-reader generator:
/// <code>
/// generate --game-dir &lt;dir&gt; --monogame-dll &lt;MonoGame.Framework.dll&gt; --output &lt;dir&gt;
///          [--content-dir &lt;dir&gt; | --scan-report &lt;scan.json&gt;] [--compile] [--json &lt;report.json&gt;]
///          [--tfm &lt;tfm&gt;] [--configuration &lt;cfg&gt;]
/// version
/// </code>
/// </summary>
public static class CliApplication
{
    /// <summary>Exit code for a successful operation.</summary>
    public const int ExitSuccess = 0;

    /// <summary>Exit code for an I/O, scan, generation or compilation error.</summary>
    public const int ExitError = 1;

    /// <summary>Exit code for invalid command line usage.</summary>
    public const int ExitUsage = 2;

    private static readonly string[] GameReferenceFileNames =
    [
        "StardewValley.GameData.dll",
        "xTile.dll",
        "BmFont.dll",
        "Stardew Valley.dll",
    ];

    /// <summary>Executes the CLI against explicit output writers and returns the process exit code.</summary>
    /// <param name="args">The command line arguments (without the executable name).</param>
    /// <param name="stdout">The writer for the human-readable summary.</param>
    /// <param name="stderr">The writer for warnings, errors and usage errors.</param>
    /// <returns>0 success, 1 I/O/scan/generation/compile error, 2 usage error.</returns>
    public static int Execute(string[] args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        if (args.Length == 0)
        {
            return UsageError(stderr, "No command specified.");
        }

        return args[0].ToLowerInvariant() switch
        {
            "-h" or "--help" or "help" => ShowHelp(stdout),
            "version" or "--version" => ShowVersion(stdout),
            "generate" => RunGenerate(args[1..], stdout, stderr),
            _ => UsageError(stderr, $"Unknown command '{args[0]}'."),
        };
    }

    private static int ShowHelp(TextWriter writer)
    {
        PrintUsage(writer);
        return ExitSuccess;
    }

    private static int ShowVersion(TextWriter writer)
    {
        writer.WriteLine(Invariant($"{ContentReadersGenerator.GeneratorName} {ContentReadersGenerator.GeneratorVersion}"));
        return ExitSuccess;
    }

    private static int RunGenerate(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? gameDir = null;
        string? contentDir = null;
        string? scanReport = null;
        string? monoGameDll = null;
        string? outputDir = null;
        string? jsonPath = null;
        string? targetFramework = null;
        string? configuration = null;
        bool compile = false;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "-h" or "--help")
            {
                PrintUsage(stdout);
                return ExitSuccess;
            }

            if (arg == "--compile")
            {
                compile = true;
                continue;
            }

            if (!TrySplitOption(arg, out string option, out string? inlineValue))
            {
                return UsageError(stderr, $"Unknown option or unexpected argument '{arg}' for generate.");
            }

            if (!TryReadValue(args, ref i, inlineValue, option, stderr, out string value))
            {
                PrintUsage(stderr);
                return ExitUsage;
            }

            switch (option)
            {
                case "--game-dir":
                    gameDir = value;
                    break;
                case "--content-dir":
                    contentDir = value;
                    break;
                case "--scan-report":
                    scanReport = value;
                    break;
                case "--monogame-dll":
                    monoGameDll = value;
                    break;
                case "--output":
                    outputDir = value;
                    break;
                case "--json":
                    jsonPath = value;
                    break;
                case "--tfm":
                    targetFramework = value;
                    break;
                case "--configuration":
                    configuration = value;
                    break;
                default:
                    return UsageError(stderr, $"Unknown option '{option}' for generate.");
            }
        }

        if (string.IsNullOrWhiteSpace(gameDir))
        {
            return UsageError(stderr, "generate requires --game-dir <dir>.");
        }

        if (string.IsNullOrWhiteSpace(monoGameDll))
        {
            return UsageError(stderr, "generate requires --monogame-dll <path>.");
        }

        if (string.IsNullOrWhiteSpace(outputDir))
        {
            return UsageError(stderr, "generate requires --output <dir>.");
        }

        if (scanReport is not null && contentDir is not null)
        {
            return UsageError(stderr, "--content-dir and --scan-report are mutually exclusive; supply one input source.");
        }

        string fullGameDir;
        string fullMonoGameDll;
        string fullOutputDir;
        try
        {
            fullGameDir = Path.GetFullPath(gameDir);
            fullMonoGameDll = Path.GetFullPath(monoGameDll);
            fullOutputDir = Path.GetFullPath(outputDir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            stderr.WriteLine(Invariant($"error: invalid path: {ex.Message}"));
            return ExitError;
        }

        if (!Directory.Exists(fullGameDir))
        {
            stderr.WriteLine(Invariant($"error: Game directory not found: {fullGameDir}"));
            return ExitError;
        }

        if (!File.Exists(fullMonoGameDll))
        {
            stderr.WriteLine(Invariant($"error: MonoGame assembly not found: {fullMonoGameDll}"));
            return ExitError;
        }

        Result<XnbContentReport> scan;
        if (scanReport is not null)
        {
            scan = ContentReadersInput.ReadScanReport(scanReport);
        }
        else
        {
            scan = ContentReadersInput.ScanContentDirectory(contentDir ?? Path.Combine(fullGameDir, "Content"));
        }

        if (scan.IsFailure)
        {
            stderr.WriteLine(Invariant($"error: {scan.Error}"));
            return ExitError;
        }

        XnbContentReport contentReport = scan.Value;
        var warnings = new List<string>();
        var referencePaths = new List<string>();
        foreach (string fileName in GameReferenceFileNames)
        {
            string candidate = Path.Combine(fullGameDir, fileName);
            if (File.Exists(candidate))
            {
                referencePaths.Add(candidate);
            }
            else
            {
                warnings.Add($"Reference assembly '{fileName}' was not found in '{fullGameDir}'; reader strings that depend on it will be left unmapped.");
            }
        }

        var options = new ContentReaderGenerationOptions
        {
            ReaderStrings = contentReport.ReaderStrings.Select(static entry => entry.Key).ToArray(),
            MonoGameAssemblyPath = fullMonoGameDll,
            ReferenceAssemblyPaths = referencePaths,
            OutputDirectory = fullOutputDir,
            TargetFramework = string.IsNullOrWhiteSpace(targetFramework) ? "net8.0" : targetFramework.Trim(),
            TextureFormats = contentReport.TextureFormats,
            ContentRoot = contentReport.ContentRoot,
        };

        ContentReadersGenerationResult result = ContentReadersGenerator.Generate(options);
        if (!result.Success || result.Report is null)
        {
            foreach (string error in result.Errors)
            {
                stderr.WriteLine(Invariant($"error: {error}"));
            }

            return ExitError;
        }

        ContentReadersCompileResult? compileResult = null;
        ContentReadersCompiledAssembly? compiledAssembly = null;
        if (compile)
        {
            compileResult = ContentReadersProjectBuilder.Compile(
                result.ProjectPath!,
                options.TargetFramework,
                "ContentReaders",
                string.IsNullOrWhiteSpace(configuration) ? "Release" : configuration.Trim());
            if (compileResult.Success && compileResult.AssemblyPath is not null && compileResult.Sha256 is not null)
            {
                compiledAssembly = new ContentReadersCompiledAssembly
                {
                    Path = compileResult.AssemblyPath,
                    FileName = Path.GetFileName(compileResult.AssemblyPath),
                    SizeBytes = compileResult.SizeBytes,
                    Sha256 = compileResult.Sha256,
                    TargetFramework = options.TargetFramework,
                    Configuration = string.IsNullOrWhiteSpace(configuration) ? "Release" : configuration.Trim(),
                };
            }
            else
            {
                foreach (string line in compileResult.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    stderr.WriteLine(Invariant($"build: {line}"));
                }

                stderr.WriteLine(Invariant($"error: compilation of '{result.ProjectPath}' failed with exit code {compileResult.ExitCode}."));
            }
        }

        IReadOnlyList<string> allWarnings = [.. result.Warnings, .. warnings];
        ContentReadersReport finalReport = result.Report with
        {
            Warnings = allWarnings,
            CompiledAssembly = compiledAssembly,
        };
        string reportPath = jsonPath is not null ? Path.GetFullPath(jsonPath) : Path.Combine(fullOutputDir, ContentReadersGenerator.ReportFileName);
        try
        {
            ContentReadersJson.WriteFile(reportPath, finalReport);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            stderr.WriteLine(Invariant($"error: failed to write report '{reportPath}': {ex.Message}"));
            return ExitError;
        }

        foreach (string warning in allWarnings)
        {
            stderr.WriteLine(Invariant($"warning: {warning}"));
        }

        stdout.WriteLine(Invariant($"Content readers: {finalReport.ReaderStringsTotal} distinct reader strings ({finalReport.RegisteredReaderStrings} registered, {finalReport.PreRegisteredReaderStrings} pre-registered by MonoGame, {finalReport.UnmappedReaderStrings} unmapped); {finalReport.ReaderTypeNamesTotal} distinct reader type names ({finalReport.MappedReaderTypeNames} mapped, {finalReport.UnmappedReaderTypeNames} unmapped)."));
        stdout.WriteLine(Invariant($"Source:  {finalReport.SourcePath}"));
        stdout.WriteLine(Invariant($"Project: {finalReport.ProjectPath}"));
        if (compiledAssembly is not null)
        {
            stdout.WriteLine(Invariant($"Assembly: {compiledAssembly.Path} ({compiledAssembly.SizeBytes} bytes, SHA-256 {compiledAssembly.Sha256})"));
        }
        else if (compileResult is not null)
        {
            stdout.WriteLine("Assembly: compilation failed");
        }

        stdout.WriteLine(Invariant($"Report:  {reportPath}"));
        return compileResult is { Success: false } ? ExitError : ExitSuccess;
    }

    private static bool TrySplitOption(string arg, out string option, out string? inlineValue)
    {
        option = string.Empty;
        inlineValue = null;
        if (!arg.StartsWith('-'))
        {
            return false;
        }

        int equals = arg.IndexOf('=');
        if (equals < 0)
        {
            option = arg;
            return true;
        }

        option = arg[..equals];
        inlineValue = arg[(equals + 1)..];
        return true;
    }

    private static bool TryReadValue(string[] args, ref int index, string? inlineValue, string option, TextWriter stderr, out string value)
    {
        if (inlineValue is not null)
        {
            if (string.IsNullOrWhiteSpace(inlineValue))
            {
                stderr.WriteLine(Invariant($"error: {option} requires a non-empty value."));
                value = string.Empty;
                return false;
            }

            value = inlineValue;
            return true;
        }

        if (index + 1 >= args.Length || args[index + 1].StartsWith('-'))
        {
            stderr.WriteLine(Invariant($"error: {option} requires a value."));
            value = string.Empty;
            return false;
        }

        index++;
        value = args[index];
        return true;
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
        writer.WriteLine("  stardewmapi-nx-content-readers generate --game-dir <dir> --monogame-dll <MonoGame.Framework.dll> --output <dir>");
        writer.WriteLine("      [--content-dir <dir> | --scan-report <scan.json>] [--compile] [--json <report.json>]");
        writer.WriteLine("      [--tfm <tfm>] [--configuration <Release|Debug>]");
        writer.WriteLine("  stardewmapi-nx-content-readers version");
        writer.WriteLine();
        writer.WriteLine("Options:");
        writer.WriteLine("  --game-dir <dir>        Game install directory containing Content/ and the game managed assemblies.");
        writer.WriteLine("  --content-dir <dir>     Content directory to scan (default: <game-dir>/Content).");
        writer.WriteLine("  --scan-report <json>    Use a saved 'xnb-scan scan --json' report instead of scanning --content-dir.");
        writer.WriteLine("  --monogame-dll <path>   Managed MonoGame.Framework.dll to compile and validate against (3.8.6.1 compat build).");
        writer.WriteLine("  --output <dir>          Output directory for GeneratedContentReaders.g.cs and ContentReaders.csproj.");
        writer.WriteLine("  --compile               Run 'dotnet build' on the emitted project and copy ContentReaders.dll next to it.");
        writer.WriteLine("  --json <path>           Report path (default: <output>/content-readers.json).");
        writer.WriteLine("  --tfm <tfm>             Target framework of the emitted project (default: net8.0).");
        writer.WriteLine("  --configuration <cfg>   Build configuration used with --compile (default: Release).");
        writer.WriteLine();
        writer.WriteLine("Exit codes: 0 success, 1 I/O/scan/generation/compilation error, 2 usage error.");
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
