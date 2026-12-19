using System.Text.Json;
using Xunit;

namespace StardewMAPI.Nx.Cli.Tests;

public sealed class PlanBuildTests
{
    [Fact]
    public async Task Plan_WithGameAndMods_JsonIncludesResolvedCountsAnalysisAndRedWarning()
    {
        using var temp = new TemporaryDirectory();
        var game = TestFixtures.CreateGameInstall(temp, version: "1.6.15");
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateCleanMod(modsRoot, "CleanMod", "Test.Clean", name: "Clean Mod");
        TestFixtures.CreateRichMod(modsRoot, "RichMod", "Test.Rich", name: "Rich Mod");
        var outputDir = temp.PathOf("workspace");

        var result = await CliRunner.RunAsync(
            "plan",
            "--game",
            game,
            "--mods",
            modsRoot,
            "--output",
            outputDir,
            "--json",
            "-");

        Assert.Equal(0, result.ExitCode);
        Assert.False(Directory.Exists(outputDir));
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.True(root.GetProperty("Success").GetBoolean());
        Assert.Equal("plan", root.GetProperty("Command").GetString());

        var gameElement = root.GetProperty("Game");
        Assert.True(gameElement.GetProperty("IsValid").GetBoolean());
        Assert.Equal("1.6.15", gameElement.GetProperty("DetectedVersion").GetString());

        var mods = root.GetProperty("Mods");
        Assert.True(mods.GetProperty("Resolved").GetBoolean());
        Assert.Equal(2, mods.GetProperty("Counts").GetProperty("LoadedMods").GetInt32());
        Assert.Equal(0, mods.GetProperty("Counts").GetProperty("SkippedMods").GetInt32());
        Assert.Empty(mods.GetProperty("DependencyErrors").EnumerateArray().ToArray());

        var analysis = root.GetProperty("Analysis").GetProperty("Summary");
        Assert.Equal(2, analysis.GetProperty("Total").GetInt32());
        Assert.Equal(1, analysis.GetProperty("Green").GetInt32());
        Assert.Equal(1, analysis.GetProperty("Red").GetInt32());
        Assert.Contains("Rich Mod", analysis.GetProperty("RedMods").EnumerateArray().Select(static element => element.GetString()));
        Assert.Equal(2, analysis.GetProperty("Mods").GetArrayLength());

        var warnings = root.GetProperty("Warnings").EnumerateArray().ToArray();
        Assert.Contains(
            warnings,
            static warning => warning.GetProperty("Code").GetString() == "MOD_COMPATIBILITY_RED" &&
                              warning.GetProperty("Message").GetString()!.Contains("Rich Mod", StringComparison.Ordinal));
        Assert.Empty(root.GetProperty("Errors").EnumerateArray().ToArray());
    }

    [Fact]
    public async Task Plan_WithoutMods_EmitsEmptyAnalysisSummaryAndSucceeds()
    {
        var result = await CliRunner.RunAsync("plan", "--json", "-");

        Assert.Equal(0, result.ExitCode);
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.True(root.GetProperty("Success").GetBoolean());
        var analysis = root.GetProperty("Analysis").GetProperty("Summary");
        Assert.Equal(0, analysis.GetProperty("Total").GetInt32());
        Assert.Equal(0, analysis.GetProperty("Red").GetInt32());
        Assert.Empty(analysis.GetProperty("RedMods").EnumerateArray().ToArray());
        Assert.Empty(analysis.GetProperty("AmberMods").EnumerateArray().ToArray());
        Assert.Empty(analysis.GetProperty("Mods").EnumerateArray().ToArray());
        Assert.True(root.GetProperty("Mods").GetProperty("Resolved").GetBoolean());
        Assert.Equal(0, root.GetProperty("Mods").GetProperty("Counts").GetProperty("LoadedMods").GetInt32());
    }

    [Fact]
    public async Task Build_DryRun_WritesNothingAndIncludesAnalysis()
    {
        using var temp = new TemporaryDirectory();
        var game = TestFixtures.CreateGameInstall(temp, version: "1.6.15");
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateCleanMod(modsRoot, "CleanMod", "Test.Clean", name: "Clean Mod");
        TestFixtures.CreateRichMod(modsRoot, "RichMod", "Test.Rich", name: "Rich Mod");
        var outputDir = temp.PathOf("workspace");

        var result = await CliRunner.RunAsync(
            "build",
            "--game",
            game,
            "--mods",
            modsRoot,
            "--output",
            outputDir,
            "--dry-run",
            "--json",
            "-");

        Assert.Equal(0, result.ExitCode);
        Assert.False(Directory.Exists(outputDir));
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.True(root.GetProperty("Success").GetBoolean());
        Assert.True(root.GetProperty("DryRun").GetBoolean());
        Assert.True(root.GetProperty("Writes").GetProperty("DryRun").GetBoolean());
        Assert.Empty(root.GetProperty("Writes").GetProperty("WrittenFiles").EnumerateArray().ToArray());
        Assert.Equal(1, root.GetProperty("Plan").GetProperty("Analysis").GetProperty("Summary").GetProperty("Red").GetInt32());
        Assert.True(root.GetProperty("Plan").GetProperty("Mods").GetProperty("Resolved").GetBoolean());
    }

    [Fact]
    public async Task Build_WritesPlanAndStageScriptsWithAnalysisSummary()
    {
        using var temp = new TemporaryDirectory();
        var game = TestFixtures.CreateGameInstall(temp, version: "1.6.15");
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateCleanMod(modsRoot, "CleanMod", "Test.Clean", name: "Clean Mod");
        TestFixtures.CreateRichMod(modsRoot, "RichMod", "Test.Rich", name: "Rich Mod");
        var outputDir = temp.PathOf("workspace");

        var result = await CliRunner.RunAsync(
            "build",
            "--game",
            game,
            "--mods",
            modsRoot,
            "--output",
            outputDir);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Analysis", result.StdOut);
        Assert.Contains("Build scaffold written", result.StdOut);

        var planPath = Path.Combine(outputDir, "build-plan.json");
        Assert.True(File.Exists(planPath));
        using var document = JsonDocument.Parse(File.ReadAllText(planPath));
        var plan = document.RootElement;
        Assert.True(plan.GetProperty("Success").GetBoolean());
        Assert.True(plan.GetProperty("Mods").GetProperty("Resolved").GetBoolean());
        Assert.Equal(2, plan.GetProperty("Mods").GetProperty("Counts").GetProperty("LoadedMods").GetInt32());
        Assert.Equal(1, plan.GetProperty("Analysis").GetProperty("Summary").GetProperty("Red").GetInt32());
        Assert.Contains("Rich Mod", plan.GetProperty("Analysis").GetProperty("Summary").GetProperty("RedMods").EnumerateArray().Select(static element => element.GetString()));
        Assert.Contains(
            plan.GetProperty("Warnings").EnumerateArray(),
            static warning => warning.GetProperty("Code").GetString() == "MOD_COMPATIBILITY_RED");

        foreach (var stage in new[] { "prepare", "patch", "aot", "link", "package" })
        {
            Assert.True(File.Exists(Path.Combine(outputDir, "stages", $"{stage}.sh")), $"Missing stage script {stage}.sh");
        }

        Assert.True(Directory.Exists(Path.Combine(outputDir, "switch-smapi")));
    }

    [Fact]
    public async Task Plan_JsonToFile_WritesPlanJsonAndPrintsSummary()
    {
        using var temp = new TemporaryDirectory();
        var game = TestFixtures.CreateGameInstall(temp, version: "1.6.15");
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateCleanMod(modsRoot, "CleanMod", "Test.Clean", name: "Clean Mod");
        var outputDir = temp.PathOf("workspace");
        var jsonPath = temp.PathOf("reports/plan.json");

        var result = await CliRunner.RunAsync(
            "plan",
            "--game",
            game,
            "--mods",
            modsRoot,
            "--output",
            outputDir,
            "--json",
            jsonPath);

        Assert.Equal(0, result.ExitCode);
        Assert.False(Directory.Exists(outputDir));
        Assert.True(File.Exists(jsonPath));
        Assert.Contains("read-only plan", result.StdOut);
        using var document = JsonDocument.Parse(File.ReadAllText(jsonPath));
        var root = document.RootElement;
        Assert.Equal(1, root.GetProperty("Analysis").GetProperty("Summary").GetProperty("Green").GetInt32());
    }
}
