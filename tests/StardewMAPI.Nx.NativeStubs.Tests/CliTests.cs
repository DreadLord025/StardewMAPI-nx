using System.Globalization;
using StardewMAPI.Nx.NativeStubs.Cli;
using Xunit;

namespace StardewMAPI.Nx.NativeStubs.Tests;

public sealed class CliTests
{
    private static (int ExitCode, string StdOut, string StdErr) Run(params string[] args)
    {
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        int exitCode = CliApplication.Execute(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void Scan_Default_PrintsHumanSummary()
    {
        using var workspace = new TestWorkspace();
        string gameDirectory = workspace.CopyFixtureToGameDirectory();

        (int exitCode, string stdout, string stderr) = Run("scan", "--game-dir", gameDirectory);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("P/Invoke scan:", stdout, StringComparison.Ordinal);
        Assert.Contains("Assemblies: 1 managed scanned, 0 skipped of 1 DLL files (0 not managed, 0 .NET runtime, 0 other)", stdout, StringComparison.Ordinal);
        Assert.Contains("Imports: 33 declaration sites, 28 unique symbols, 15 libraries", stdout, StringComparison.Ordinal);
        Assert.Contains("Classification: 19 stubbed, 7 real-library, 0 real-collision, 0 excluded-symbol, 0 excluded-library, 0 unmatched, 1 reserved, 1 invalid-name", stdout, StringComparison.Ordinal);
        Assert.Contains("Libraries (15):", stdout, StringComparison.Ordinal);
        Assert.Contains("steam_api64", stdout, StringComparison.Ordinal);
        Assert.Contains("Collisions across libraries (3):", stdout, StringComparison.Ordinal);
        Assert.Contains("GetProcAddress [Stub] <- Kernel32.dll, kernel32", stdout, StringComparison.Ordinal);
        Assert.Contains("Warnings (14):", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Report:", stdout, StringComparison.Ordinal);
        Assert.False(stdout.TrimStart().StartsWith('{'));
    }

    [Fact]
    public void Scan_JsonDash_WritesOnlyJsonToStdout()
    {
        using var workspace = new TestWorkspace();
        string gameDirectory = workspace.CopyFixtureToGameDirectory();

        (int exitCode, string stdout, string stderr) = Run("scan", "--game-dir", gameDirectory, "--json", "-");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        PInvokeScanReport? report = NativeStubsJson.Deserialize<PInvokeScanReport>(stdout);
        Assert.NotNull(report);
        Assert.Equal(33, report!.Counts.ImportSites);
        Assert.Equal(28, report.Counts.UniqueSymbols);
        Assert.Equal(15, report.Counts.Libraries);
        Assert.DoesNotContain("P/Invoke scan:", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Scan_JsonFileAndEqualsSyntax_WritesReportAndPrintsSummary()
    {
        using var workspace = new TestWorkspace();
        string gameDirectory = workspace.CopyFixtureToGameDirectory();
        string jsonPath = workspace.PathOf("reports/scan.json");

        (int exitCode, string stdout, string stderr) = Run("scan", $"--game-dir={gameDirectory}", $"--json={jsonPath}");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.True(File.Exists(jsonPath));
        Assert.Contains("P/Invoke scan:", stdout, StringComparison.Ordinal);
        Assert.Contains("Report: " + Path.GetFullPath(jsonPath), stdout, StringComparison.Ordinal);
        PInvokeScanReport? report = NativeStubsJson.Deserialize<PInvokeScanReport>(File.ReadAllText(jsonPath));
        Assert.NotNull(report);
        Assert.Equal(gameDirectory, report!.GameDirectory);
        Assert.Equal(FixtureFacts.Collisions, report.Collisions.Count);
    }

    [Fact]
    public void Generate_EndToEnd_WritesStubsAndReport_AndCustomJsonPath()
    {
        using var workspace = new TestWorkspace();
        string gameDirectory = workspace.CopyFixtureToGameDirectory();
        string outputDirectory = workspace.PathOf("out");
        string jsonPath = workspace.PathOf("reports/generate.json");

        (int exitCode, string stdout, string stderr) = Run("generate", "--game-dir", gameDirectory, "--output-dir", outputDirectory, "--json", jsonPath);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("Stubs: 19 unique symbols from 9 libraries; 9 symbols not stubbed", stdout, StringComparison.Ordinal);
        Assert.Contains("Special symbols: 12", stdout, StringComparison.Ordinal);
        Assert.Contains("Collisions across libraries (3):", stdout, StringComparison.Ordinal);
        Assert.Contains("Warnings (14):", stdout, StringComparison.Ordinal);
        Assert.Contains("Files:", stdout, StringComparison.Ordinal);
        Assert.Contains("JSON: " + Path.GetFullPath(jsonPath), stdout, StringComparison.Ordinal);

        string sourcePath = Path.Combine(outputDirectory, "pinvoke_stubs.c");
        string headerPath = Path.Combine(outputDirectory, "pinvoke_stubs.h");
        string reportPath = Path.Combine(outputDirectory, "pinvoke-report.json");
        Assert.True(File.Exists(sourcePath));
        Assert.True(File.Exists(headerPath));
        Assert.True(File.Exists(reportPath));
        Assert.True(File.Exists(jsonPath));

        StubGenerationResult? custom = NativeStubsJson.Deserialize<StubGenerationResult>(File.ReadAllText(jsonPath));
        Assert.NotNull(custom);
        Assert.Equal(19, custom!.StubCount);
        Assert.Equal(9, custom.StubLibraryCount);
        Assert.Equal(Path.Combine(Path.GetFullPath(outputDirectory), "pinvoke_stubs.c"), custom.SourceFilePath);
        Assert.Equal(12, custom.SpecialSymbols.Count);
        Assert.Equal(19, custom.Report.Counts.StubbedSymbols);

        string source = File.ReadAllText(sourcePath);
        Assert.Contains("uintptr_t SteamAPI_Init(void) { return 0; }", source, StringComparison.Ordinal);
        Assert.Contains("__asm__(\"foo.bar\")", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SDL_GetClipboardText", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_JsonDash_WritesFilesAndPrintsJsonOnly()
    {
        using var workspace = new TestWorkspace();
        string gameDirectory = workspace.CopyFixtureToGameDirectory();
        string outputDirectory = workspace.PathOf("out");

        (int exitCode, string stdout, string stderr) = Run("generate", "--game-dir", gameDirectory, "--output-dir", outputDirectory, "--json", "-");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        StubGenerationResult? result = NativeStubsJson.Deserialize<StubGenerationResult>(stdout);
        Assert.NotNull(result);
        Assert.Equal(19, result!.StubCount);
        Assert.True(File.Exists(Path.Combine(outputDirectory, "pinvoke_stubs.c")));
        Assert.DoesNotContain("P/Invoke stub generation:", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_WithPolicyFile_OverridesClassification()
    {
        using var workspace = new TestWorkspace();
        string gameDirectory = workspace.CopyFixtureToGameDirectory();
        string outputDirectory = workspace.PathOf("out");
        string policyPath = workspace.CreateFile(
            "policy.json",
            """
            {
              "realLibraries": ["__Internal", "nx", "SDL2", "EGL", "GLESv2", "vulkan", "m", "c", "dl"],
              "excludeSymbols": ["OpenClipboard"],
              "excludeLibraries": [],
              "stubLibraryPatterns": ["*"]
            }
            """);

        (int exitCode, string stdout, string stderr) = Run(
            "generate",
            "--game-dir",
            gameDirectory,
            "--output-dir",
            outputDirectory,
            "--policy",
            policyPath);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("Stubs: 16 unique symbols", stdout, StringComparison.Ordinal);
        Assert.Contains("[RealLibraryCollision] dlopen", stdout, StringComparison.Ordinal);
        Assert.Contains("[ExcludedSymbol] OpenClipboard", stdout, StringComparison.Ordinal);

        StubGenerationResult? result = NativeStubsJson.Deserialize<StubGenerationResult>(File.ReadAllText(Path.Combine(outputDirectory, "pinvoke-report.json")));
        Assert.NotNull(result);
        Assert.Equal(16, result!.StubCount);
        Assert.Equal(2, result.Report.Counts.RealLibraryCollisionSymbols);
        Assert.Equal(1, result.Report.Counts.ExcludedSymbols);
        Assert.Equal(2, result.Report.Warnings.Count(warning => warning.Kind == PInvokeWarningKind.RealLibraryCollision));
        Assert.Equal(6, result.Report.Warnings.Count(warning => warning.Kind == PInvokeWarningKind.PointerReturn));
        Assert.Equal(14, result.Report.Counts.Warnings);
        Assert.Contains(result.Report.Policy.RealLibraries, name => name == "dl");
        string source = File.ReadAllText(Path.Combine(outputDirectory, "pinvoke_stubs.c"));
        Assert.DoesNotContain("uintptr_t dlopen", source, StringComparison.Ordinal);
        Assert.DoesNotContain("uintptr_t dlsym", source, StringComparison.Ordinal);
        Assert.DoesNotContain("uintptr_t OpenClipboard", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Errors_Return1WithDiagnostics()
    {
        using var workspace = new TestWorkspace();
        string gameDirectory = workspace.CopyFixtureToGameDirectory();
        string outputDirectory = workspace.PathOf("out");

        (int missingExit, _, string missingErr) = Run("scan", "--game-dir", workspace.PathOf("missing"));
        Assert.Equal(1, missingExit);
        Assert.Contains("Game directory not found", missingErr, StringComparison.Ordinal);

        string insideJson = Path.Combine(gameDirectory, "inside.json");
        (int insideExit, _, string insideErr) = Run("scan", "--game-dir", gameDirectory, "--json", insideJson);
        Assert.Equal(1, insideExit);
        Assert.Contains("refusing to write the JSON report inside the game directory", insideErr, StringComparison.Ordinal);
        Assert.False(File.Exists(insideJson));

        (int generateIntoGameExit, _, string generateIntoGameErr) = Run("generate", "--game-dir", gameDirectory, "--output-dir", gameDirectory);
        Assert.Equal(1, generateIntoGameExit);
        Assert.Contains("refusing to write generated files inside the game directory", generateIntoGameErr, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(gameDirectory, "pinvoke_stubs.c")));

        (int jsonInsideExit, _, string jsonInsideErr) = Run("generate", "--game-dir", gameDirectory, "--output-dir", outputDirectory, "--json", insideJson);
        Assert.Equal(1, jsonInsideExit);
        Assert.Contains("refusing to write the JSON report inside the game directory", jsonInsideErr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(outputDirectory));

        string invalidPolicy = workspace.CreateFile("bad-policy.json", "{ nope");
        (int invalidPolicyExit, _, string invalidPolicyErr) = Run("generate", "--game-dir", gameDirectory, "--output-dir", outputDirectory, "--policy", invalidPolicy);
        Assert.Equal(1, invalidPolicyExit);
        Assert.Contains("Invalid policy JSON", invalidPolicyErr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(outputDirectory));

        (int missingPolicyExit, _, string missingPolicyErr) = Run("scan", "--game-dir", gameDirectory, "--policy", workspace.PathOf("absent.json"));
        Assert.Equal(1, missingPolicyExit);
        Assert.Contains("Policy file not found", missingPolicyErr, StringComparison.Ordinal);
    }

    [Fact]
    public void Help_PrintsUsageAndReturns0()
    {
        (int exitCode, string stdout, string stderr) = Run("--help");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("Usage:", stdout, StringComparison.Ordinal);
        Assert.Contains("scan --game-dir", stdout, StringComparison.Ordinal);
        Assert.Contains("generate --game-dir", stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData]
    [InlineData("bogus")]
    [InlineData("scan")]
    [InlineData("scan", "--game-dir")]
    [InlineData("scan", "--game-dir", "x", "--unknown")]
    [InlineData("scan", "--game-dir", "x", "--json")]
    [InlineData("scan", "--game-dir", "x", "--json=")]
    [InlineData("scan", "--game-dir", "x", "--output-dir", "y")]
    [InlineData("scan", "--game-dir", "x", "positional")]
    [InlineData("generate", "--game-dir", "x")]
    [InlineData("generate", "--output-dir", "y")]
    [InlineData("generate", "--game-dir", "x", "--output-dir", "y", "--policy")]
    [InlineData("generate", "--game-dir", "x", "--output-dir", "y", "positional")]
    [InlineData("generate", "--game-dir", "x", "--output-dir", "y", "--unknown")]
    [InlineData("generate", "--game-dir", "x", "--output-dir")]
    [InlineData("list")]
    public void UsageErrors_Return2(params string[] args)
    {
        (int exitCode, string stdout, string stderr) = Run(args);

        Assert.Equal(2, exitCode);
        Assert.Equal(string.Empty, stdout);
        Assert.Contains("Usage:", stderr, StringComparison.Ordinal);
    }
}
