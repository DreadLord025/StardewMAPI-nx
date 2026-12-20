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
        var plan = root.GetProperty("Plan");
        Assert.Equal(1, plan.GetProperty("Analysis").GetProperty("Summary").GetProperty("Red").GetInt32());
        Assert.True(plan.GetProperty("Mods").GetProperty("Resolved").GetBoolean());
        Assert.Equal("scripts/stage_*.sh", plan.GetProperty("StageScripts").GetString());
        Assert.False(string.IsNullOrWhiteSpace(plan.GetProperty("Workdir").GetString()));
        var stages = plan.GetProperty("Stages").EnumerateArray().ToArray();
        Assert.Equal(5, stages.Length);
        Assert.All(stages, static stage => Assert.False(stage.GetProperty("Placeholder").GetBoolean()));
        Assert.Contains(stages, static stage => stage.GetProperty("CanonicalScript").GetString() == "scripts/stage_prepare.sh");
    }

    [Fact]
    public async Task Build_DryRun_ShowsPreparePlanWithoutGamePath()
    {
        using var temp = new TemporaryDirectory();
        var outputDir = temp.PathOf("workspace");

        var result = await CliRunner.RunAsync(
            "build",
            "--output",
            outputDir,
            "--allow-missing-overlay",
            "--dry-run",
            "--no-docker",
            "--no-content-readers",
            "--json",
            "-");

        Assert.Equal(0, result.ExitCode);
        Assert.False(Directory.Exists(outputDir));
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.True(root.GetProperty("Success").GetBoolean());
        var manifest = root.GetProperty("Manifest");
        Assert.True(manifest.GetProperty("DryRun").GetBoolean());
        var prepare = manifest.GetProperty("Stages").EnumerateArray()
            .Single(static stage => stage.GetProperty("Name").GetString() == "prepare");
        var prepareArguments = prepare.GetProperty("Arguments").EnumerateArray().Select(static argument => argument.GetString()).ToArray();
        Assert.DoesNotContain("--game-dir", prepareArguments);
        Assert.Contains("--allow-missing-overlay", prepareArguments);
        Assert.Contains("--version", prepareArguments);
        Assert.Equal("planned", prepare.GetProperty("Status").GetString());
        Assert.Equal("skipped", manifest.GetProperty("Stages").EnumerateArray()
            .Single(static stage => stage.GetProperty("Name").GetString() == "bake").GetProperty("Status").GetString());

        var planStages = root.GetProperty("Plan").GetProperty("Stages").EnumerateArray().ToArray();
        Assert.Equal(5, planStages.Length);
        Assert.All(planStages, static stage => Assert.NotEmpty(stage.GetProperty("Arguments").EnumerateArray()));
    }

    [Fact]
    public async Task Build_DryRun_MissingOverlay_EmitsOverlayNotFoundWarning()
    {
        using var temp = new TemporaryDirectory();
        var game = TestFixtures.CreateGameInstall(temp, version: "1.6.15");
        var outputDir = temp.PathOf("workspace");
        var missingOverlay = temp.PathOf("missing-overlay");

        var result = await CliRunner.RunAsync(
            "build",
            "--game",
            game,
            "--output",
            outputDir,
            "--overlay",
            missingOverlay,
            "--dry-run",
            "--no-docker",
            "--no-content-readers",
            "--json",
            "-");

        Assert.Equal(0, result.ExitCode);
        Assert.False(Directory.Exists(outputDir));
        using var document = result.ParseJson();
        var warnings = document.RootElement.GetProperty("Plan").GetProperty("Warnings").EnumerateArray().ToArray();
        Assert.Contains(
            warnings,
            static warning => warning.GetProperty("Code").GetString() == "OVERLAY_NOT_FOUND");
    }

    [Fact]
    public void StageScripts_BuildStages_RecordsCanonicalOrderAndArguments()
    {
        var inputs = new StageScriptInputs(
            RepositoryRoot: @"C:\repo",
            GamePath: @"C:\Game",
            ModsRoots: [@"C:\Mods"],
            Workdir: @"C:\work",
            Version: "1.2.3",
            OverlayDir: @"C:\overlay",
            AllowMissingOverlay: true,
            Zip: true,
            PatcherDll: null);
        var warnings = new List<(string Code, string Message, string? Path)>();
        var stages = StageScripts.BuildStages(
            inputs,
            [],
            (code, message, path) => warnings.Add((code, message, path)));

        Assert.Equal(["prepare", "patch", "aot", "link", "package"], stages.Select(static stage => stage.Name).ToArray());
        Assert.Equal([1, 2, 3, 4, 5], stages.Select(static stage => stage.Order).ToArray());
        Assert.All(stages, static stage => Assert.False(stage.Placeholder));
        Assert.Equal("scripts/stage_prepare.sh", stages[0].CanonicalScript);
        Assert.Contains("--overlay", stages[0].Arguments);
        Assert.Contains(@"C:\overlay", stages[0].Arguments);
        Assert.Contains("--allow-missing-overlay", stages[0].Arguments);
        Assert.DoesNotContain("--zip", stages[0].Arguments);
        Assert.Contains(stages[1].Notes, static note => note.Contains("--patcher-dll", StringComparison.Ordinal));
        Assert.Contains("--zip", stages[4].Arguments);
        Assert.Empty(warnings);

        var plan = new BuildPlanDto
        {
            RepoRoot = @"C:\repo",
            Contributions = [],
        };
        var wrapper = StageScripts.RenderWrapper(plan, stages[0]);
        Assert.StartsWith("#!/usr/bin/env bash", wrapper);
        Assert.Contains("set -euo pipefail", wrapper);
        Assert.Contains("STARDEWMAPI_NX_REPO_ROOT", wrapper);
        Assert.Contains("exec bash \"$STAGE_SCRIPT\"", wrapper);
        Assert.Contains("--allow-missing-overlay", wrapper);
        Assert.Contains("--version \"1.2.3\"", wrapper);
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
