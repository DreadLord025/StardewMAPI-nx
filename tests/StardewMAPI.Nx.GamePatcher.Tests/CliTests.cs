using System.Globalization;
using StardewMAPI.Nx.GamePatcher.Cli;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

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
    public void List_PrintsEveryPassAndReturns0()
    {
        (int exitCode, string stdout, string stderr) = Run("list");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("Available game patch passes (8):", stdout, StringComparison.Ordinal);
        foreach (GamePatchDefinition definition in GamePatcher.Passes)
        {
            Assert.Contains(definition.Id, stdout, StringComparison.Ordinal);
            Assert.Contains(definition.Title, stdout, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Scan_WithoutJsonOption_WritesReportJsonToStdout()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        (int exitCode, string stdout, string stderr) = Run("scan", input);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        GamePatchReport? report = GamePatcherJson.Deserialize<GamePatchReport>(stdout);
        Assert.NotNull(report);
        Assert.Equal("scan", report!.Operation);
        Assert.Equal(8, report.Passes.Count);
        Assert.All(report.Passes, pass => Assert.Equal(GamePatchStatus.Available, pass.Status));
        Assert.Empty(report.Errors);
    }

    [Fact]
    public void Scan_GameDirectory_ResolvesStardewValleyDll_AndWritesJsonFile()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string gameDirectory = workspace.PathOf("game");
        string jsonPath = workspace.PathOf("reports/scan.json");

        (int exitCode, string stdout, string stderr) = Run("scan", gameDirectory, "--json", jsonPath);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.True(File.Exists(jsonPath));
        Assert.Contains("Passes: 8 available, 0 skipped, 0 unsupported", stdout, StringComparison.Ordinal);
        Assert.Contains("Report:", stdout, StringComparison.Ordinal);
        GamePatchReport? report = GamePatcherJson.Deserialize<GamePatchReport>(File.ReadAllText(jsonPath));
        Assert.NotNull(report);
        Assert.Equal(Path.Combine(gameDirectory, "Stardew Valley.dll"), report!.Game!.AssemblyPath);
        Assert.All(report.Passes, pass => Assert.Equal(GamePatchStatus.Available, pass.Status));
    }

    [Fact]
    public void Scan_MissingAssembly_Returns1WithError()
    {
        using var workspace = new TestWorkspace();

        (int exitCode, string stdout, string stderr) = Run("scan", workspace.PathOf("missing/Stardew Valley.dll"));

        Assert.Equal(1, exitCode);
        Assert.Contains("error:", stderr, StringComparison.Ordinal);
        Assert.Contains("Assembly not found", stderr, StringComparison.Ordinal);
        GamePatchReport? report = GamePatcherJson.Deserialize<GamePatchReport>(stdout);
        Assert.NotNull(report);
        Assert.NotEmpty(report!.Errors);
    }

    [Fact]
    public void Scan_DirectoryWithoutGameAssembly_Returns1()
    {
        using var workspace = new TestWorkspace();
        string empty = workspace.CreateDirectory("empty");

        (int exitCode, string stdout, string stderr) = Run("scan", empty);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, stdout);
        Assert.Contains("Stardew Valley.dll", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_EndToEnd_WritesDefaultReportAndPatchedAssembly()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string gameDirectory = Path.GetDirectoryName(input)!;
        string inputHash = TestWorkspace.Sha256OfFile(input);
        string outputDirectory = workspace.PathOf("out");

        (int exitCode, string stdout, string stderr) = Run("apply", "--game-dir", gameDirectory, "--output-dir", outputDirectory);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("Passes: 8 applied, 0 skipped, 0 unsupported", stdout, StringComparison.Ordinal);
        Assert.Contains("Output:", stdout, StringComparison.Ordinal);

        string outputAssembly = Path.Combine(outputDirectory, "Stardew Valley.dll");
        string reportPath = Path.Combine(outputDirectory, "game-patch-report.json");
        Assert.True(File.Exists(outputAssembly));
        Assert.True(File.Exists(reportPath));
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));

        GamePatchReport? report = GamePatcherJson.Deserialize<GamePatchReport>(File.ReadAllText(reportPath));
        Assert.NotNull(report);
        Assert.Equal("apply", report!.Operation);
        Assert.Empty(report.Errors);
        Assert.Equal(8, report.Passes.Count);
        Assert.All(report.Passes, pass => Assert.Equal(GamePatchStatus.Applied, pass.Status));
        Assert.NotNull(report.Output);
        Assert.Equal(outputAssembly, report.Output!.AssemblyPath);
        Assert.True(report.Output.Verified);
    }

    [Fact]
    public void Apply_PassSelection_WritesOnlySelectedPasses_AndCustomReportPath()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string gameDirectory = Path.GetDirectoryName(input)!;
        string outputDirectory = workspace.PathOf("out");
        string reportPath = workspace.PathOf("reports/custom.json");

        (int exitCode, string stdout, string stderr) = Run(
            "apply",
            "--game-dir",
            gameDirectory,
            "--output-dir",
            outputDirectory,
            "--pass",
            "switch-controller-glyphs",
            "noop-screenshot",
            "--json",
            reportPath);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("Passes: 2 applied", stdout, StringComparison.Ordinal);
        Assert.True(File.Exists(reportPath));
        Assert.False(File.Exists(Path.Combine(outputDirectory, "game-patch-report.json")));
        Assert.True(File.Exists(Path.Combine(outputDirectory, "Stardew Valley.dll")));

        GamePatchReport? report = GamePatcherJson.Deserialize<GamePatchReport>(File.ReadAllText(reportPath));
        Assert.NotNull(report);
        Assert.Equal(["switch-controller-glyphs", "noop-screenshot"], report!.Passes.Select(pass => pass.Id).ToArray());
        Assert.All(report.Passes, pass => Assert.Equal(GamePatchStatus.Applied, pass.Status));
    }

    [Fact]
    public void Apply_EqualsOptionSyntax_Works()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string gameDirectory = Path.GetDirectoryName(input)!;
        string outputDirectory = workspace.PathOf("out");
        string reportPath = workspace.PathOf("custom.json");

        (int exitCode, string stdout, string stderr) = Run(
            "apply",
            $"--game-dir={gameDirectory}",
            $"--output-dir={outputDirectory}",
            "--pass=stub-sdk",
            $"--json={reportPath}");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        GamePatchReport? report = GamePatcherJson.Deserialize<GamePatchReport>(File.ReadAllText(reportPath));
        Assert.NotNull(report);
        Assert.Equal("stub-sdk", Assert.Single(report!.Passes).Id);
        Assert.Contains("Passes: 1 applied", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_UnknownPass_Returns1()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string outputDirectory = workspace.PathOf("out");

        (int exitCode, string stdout, string stderr) = Run(
            "apply",
            "--game-dir",
            Path.GetDirectoryName(input)!,
            "--output-dir",
            outputDirectory,
            "--pass",
            "nope");

        Assert.Equal(1, exitCode);
        Assert.Contains("Unknown pass id 'nope'", stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(outputDirectory, "Stardew Valley.dll")));
        GamePatchReport? report = GamePatcherJson.Deserialize<GamePatchReport>(File.ReadAllText(Path.Combine(outputDirectory, "game-patch-report.json")));
        Assert.NotNull(report);
        Assert.NotEmpty(report!.Errors);
    }

    [Fact]
    public void Apply_OutputDirectoryEqualsGameDirectory_RefusesToWriteIntoGameDirectory()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string gameDirectory = Path.GetDirectoryName(input)!;
        string inputHash = TestWorkspace.Sha256OfFile(input);

        (int exitCode, string stdout, string stderr) = Run("apply", "--game-dir", gameDirectory, "--output-dir", gameDirectory);

        Assert.Equal(1, exitCode);
        Assert.Contains("Output directory must differ", stderr, StringComparison.Ordinal);
        Assert.Contains("refusing to write the report inside the game/input directory", stderr, StringComparison.Ordinal);
        Assert.Equal(["Stardew Valley.dll"], Directory.GetFiles(gameDirectory).Select(file => Path.GetFileName(file)!).ToArray());
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
        GamePatchReport? report = GamePatcherJson.Deserialize<GamePatchReport>(stdout);
        Assert.NotNull(report);
        Assert.NotEmpty(report!.Errors);
    }

    [Fact]
    public void Help_PrintsUsageAndReturns0()
    {
        (int exitCode, string stdout, string stderr) = Run("--help");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("Usage:", stdout, StringComparison.Ordinal);
        Assert.Contains("apply --game-dir", stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData]
    [InlineData("bogus")]
    [InlineData("scan")]
    [InlineData("list", "extra")]
    [InlineData("apply", "--game-dir", "x")]
    [InlineData("apply", "--output-dir", "y")]
    [InlineData("scan", "x", "--json")]
    [InlineData("scan", "x", "--unknown")]
    [InlineData("apply", "--game-dir", "x", "--output-dir", "y", "--unknown")]
    [InlineData("apply", "--game-dir", "x", "--output-dir", "y", "--pass")]
    [InlineData("apply", "positional")]
    public void UsageErrors_Return2(params string[] args)
    {
        (int exitCode, string stdout, string stderr) = Run(args);

        Assert.Equal(2, exitCode);
        Assert.Equal(string.Empty, stdout);
        Assert.Contains("Usage:", stderr, StringComparison.Ordinal);
    }
}
