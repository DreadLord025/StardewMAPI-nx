using System.Globalization;
using StardewMAPI.Nx.ContentReaders.Cli;
using Xunit;
using static StardewMAPI.Nx.ContentReaders.Tests.ReaderStringFixtures;

namespace StardewMAPI.Nx.ContentReaders.Tests;

public sealed class CliTests
{
    private static (int ExitCode, string StdOut, string StdErr) Run(params string[] args)
    {
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        int exitCode = CliApplication.Execute(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    private static string CreateFakeGameDirectory(TestWorkspace workspace)
    {
        workspace.CopyFile(TestWorkspace.ReferenceStubsAssemblyPath, "game/StardewValley.GameData.dll");
        workspace.CopyFile(TestWorkspace.ReferenceStubsAssemblyPath, "game/xTile.dll");
        workspace.CopyFile(TestWorkspace.ReferenceStubsAssemblyPath, "game/BmFont.dll");
        workspace.CopyFile(TestWorkspace.ReferenceStubsAssemblyPath, "game/Stardew Valley.dll");
        return workspace.PathOf("game");
    }

    private static string CreateScanReport(TestWorkspace workspace, string relativePath = "scan.json") => workspace.CreateFile(
        relativePath,
        $$"""
        {
          "ContentRoot": "C:\\scan\\Content",
          "TotalXnbFiles": 3,
          "ParsedFiles": 3,
          "TotalXnbBytes": 100,
          "TotalDecompressedPayloadBytes": 200,
          "Failures": [],
          "Platforms": [],
          "Versions": [],
          "Flags": [],
          "ReaderStrings": [
            { "Key": "{{TideReader}}", "Count": 1 },
            { "Key": "{{DictionaryStringString}}", "Count": 2 },
            { "Key": "{{StringReaderKey}}", "Count": 5 }
          ],
          "ReaderTypeNames": [],
          "PrimaryReaderStrings": [],
          "PrimaryReaderTypeNames": [],
          "ReaderAssemblies": [],
          "TextureFormats": [ { "Key": "Color", "Count": 3 } ],
          "Effects": []
        }
        """);

    [Fact]
    public void Version_PrintsGeneratorNameAndReturns0()
    {
        (int exitCode, string stdout, string stderr) = Run("version");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("StardewMAPI.Nx.ContentReaders 0.1.0", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_WithScanReport_WritesSourceProjectReportAndSummary()
    {
        using var workspace = new TestWorkspace();
        string gameDir = CreateFakeGameDirectory(workspace);
        string scanPath = CreateScanReport(workspace);
        string outputDir = workspace.PathOf("out");
        string reportPath = workspace.PathOf("reports/custom-report.json");

        (int exitCode, string stdout, string stderr) = Run(
            "generate",
            "--game-dir",
            gameDir,
            "--scan-report",
            scanPath,
            "--monogame-dll",
            TestWorkspace.ReferenceStubsAssemblyPath,
            "--output",
            outputDir,
            "--json",
            reportPath);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("Content readers: 3 distinct reader strings (2 registered, 1 pre-registered by MonoGame, 0 unmapped); 3 distinct reader type names (3 mapped, 0 unmapped).", stdout, StringComparison.Ordinal);
        Assert.Contains("Source:", stdout, StringComparison.Ordinal);
        Assert.Contains("Project:", stdout, StringComparison.Ordinal);
        Assert.Contains("Report:", stdout, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(outputDir, "GeneratedContentReaders.g.cs")));
        Assert.True(File.Exists(Path.Combine(outputDir, "ContentReaders.csproj")));
        Assert.True(File.Exists(reportPath));

        ContentReadersReport? report = ContentReadersJson.Deserialize(File.ReadAllText(reportPath));
        Assert.NotNull(report);
        Assert.Equal(3, report!.ReaderStringsTotal);
        Assert.Equal(3, report.ReaderTypeNamesTotal);
        Assert.Equal(2, report.RegisteredReaderStrings);
        Assert.Equal(1, report.PreRegisteredReaderStrings);
        Assert.Equal(0, report.UnmappedReaderStrings);
        Assert.Equal(0, report.UnmappedReaderTypeNames);
        Assert.Equal(@"C:\scan\Content", report.ContentRoot);
        Assert.Null(report.CompiledAssembly);
        Assert.Empty(report.Warnings);
        Assert.Equal(
            ["ReferenceStubs", "StardewValley.GameData", "xTile", "BmFont", "Stardew Valley"],
            report.ReferencedAssemblies.ToArray());
        string source = File.ReadAllText(Path.Combine(outputDir, "GeneratedContentReaders.g.cs"));
        Assert.Contains("AddTypeCreator(\"" + TideReader + "\", static () => new global::xTile.Pipeline.TideReader());", source, StringComparison.Ordinal);
        Assert.Contains("new global::Microsoft.Xna.Framework.Content.DictionaryReader<string, string>()", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_DefaultReportPath_IsContentReadersJsonInsideOutput()
    {
        using var workspace = new TestWorkspace();
        string gameDir = CreateFakeGameDirectory(workspace);
        string scanPath = CreateScanReport(workspace);
        string outputDir = workspace.PathOf("out");

        (int exitCode, string stdout, string stderr) = Run(
            "generate",
            "--game-dir=" + gameDir,
            "--scan-report=" + scanPath,
            "--monogame-dll=" + TestWorkspace.ReferenceStubsAssemblyPath,
            "--output=" + outputDir);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.True(File.Exists(Path.Combine(outputDir, "content-readers.json")));
        Assert.Contains(Path.Combine(outputDir, "content-readers.json"), stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_MissingGameReferenceAssemblies_WarnsAndStillGenerates()
    {
        using var workspace = new TestWorkspace();
        string gameDir = workspace.CreateDirectory("game");
        string scanPath = CreateScanReport(workspace);
        string outputDir = workspace.PathOf("out");

        (int exitCode, string stdout, string stderr) = Run(
            "generate",
            "--game-dir",
            gameDir,
            "--scan-report",
            scanPath,
            "--monogame-dll",
            TestWorkspace.ReferenceStubsAssemblyPath,
            "--output",
            outputDir);

        Assert.Equal(0, exitCode);
        Assert.Contains("warning: Reference assembly 'StardewValley.GameData.dll' was not found", stderr, StringComparison.Ordinal);
        Assert.Contains("warning: Reference assembly 'xTile.dll' was not found", stderr, StringComparison.Ordinal);
        Assert.Contains("2 registered, 1 pre-registered by MonoGame, 0 unmapped", stdout, StringComparison.Ordinal);
        ContentReadersReport? report = ContentReadersJson.Deserialize(File.ReadAllText(Path.Combine(outputDir, "content-readers.json")));
        Assert.NotNull(report);
        Assert.Equal(0, report!.UnmappedReaderStrings);
        Assert.Equal(4, report.Warnings.Count);
        Assert.Contains(report.Warnings, warning => warning.Contains("BmFont.dll", StringComparison.Ordinal));
    }

    [Fact]
    public void Generate_ErrorPaths_Return1WithMessage()
    {
        using var workspace = new TestWorkspace();
        string gameDir = CreateFakeGameDirectory(workspace);
        string scanPath = CreateScanReport(workspace);

        (int missingGameExit, _, string missingGameErr) = Run(
            "generate", "--game-dir", workspace.PathOf("missing-game"), "--scan-report", scanPath, "--monogame-dll", TestWorkspace.ReferenceStubsAssemblyPath, "--output", workspace.PathOf("out1"));
        Assert.Equal(1, missingGameExit);
        Assert.Contains("Game directory not found", missingGameErr, StringComparison.Ordinal);

        (int missingMonoExit, _, string missingMonoErr) = Run(
            "generate", "--game-dir", gameDir, "--scan-report", scanPath, "--monogame-dll", workspace.PathOf("missing/MonoGame.Framework.dll"), "--output", workspace.PathOf("out2"));
        Assert.Equal(1, missingMonoExit);
        Assert.Contains("MonoGame assembly not found", missingMonoErr, StringComparison.Ordinal);

        (int missingScanExit, _, string missingScanErr) = Run(
            "generate", "--game-dir", gameDir, "--scan-report", workspace.PathOf("missing-scan.json"), "--monogame-dll", TestWorkspace.ReferenceStubsAssemblyPath, "--output", workspace.PathOf("out3"));
        Assert.Equal(1, missingScanExit);
        Assert.Contains("Scan report not found", missingScanErr, StringComparison.Ordinal);

        string emptyContent = workspace.CreateDirectory("empty-content");
        (int emptyContentExit, _, string emptyContentErr) = Run(
            "generate", "--game-dir", gameDir, "--content-dir", emptyContent, "--monogame-dll", TestWorkspace.ReferenceStubsAssemblyPath, "--output", workspace.PathOf("out4"));
        Assert.Equal(1, emptyContentExit);
        Assert.Contains("At least one XNB reader string is required", emptyContentErr, StringComparison.Ordinal);

        Assert.False(Directory.Exists(workspace.PathOf("out1")));
        Assert.False(Directory.Exists(workspace.PathOf("out2")));
        Assert.False(Directory.Exists(workspace.PathOf("out3")));
        Assert.False(Directory.Exists(workspace.PathOf("out4")));
    }

    [Theory]
    [InlineData]
    [InlineData("bogus")]
    [InlineData("generate")]
    [InlineData("generate", "--game-dir", "g")]
    [InlineData("generate", "--game-dir", "g", "--monogame-dll", "m")]
    [InlineData("generate", "--game-dir", "g", "--monogame-dll", "m", "--output")]
    [InlineData("generate", "--game-dir", "g", "--monogame-dll", "m", "--output", "o", "--content-dir", "c", "--scan-report", "s")]
    [InlineData("generate", "--game-dir", "g", "--monogame-dll", "m", "--output", "o", "--unknown")]
    public void UsageErrors_Return2(params string[] args)
    {
        (int exitCode, string stdout, string stderr) = Run(args);

        Assert.Equal(2, exitCode);
        Assert.Equal(string.Empty, stdout);
        Assert.Contains("Usage:", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Help_PrintsUsageAndReturns0()
    {
        (int exitCode, string stdout, string stderr) = Run("--help");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("Usage:", stdout, StringComparison.Ordinal);
        Assert.Contains("--monogame-dll", stdout, StringComparison.Ordinal);
        Assert.Contains("--compile", stdout, StringComparison.Ordinal);
    }
}
