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
        Assert.Contains("scripts/stage_*.sh", result.StdOut);
        Assert.Contains("scripts/stage_prepare.sh", result.StdOut);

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

        var repoRoot = RepoLocator.FindRepositoryRoot();
        Assert.False(string.IsNullOrWhiteSpace(repoRoot));
        Assert.Equal(repoRoot, plan.GetProperty("RepoRoot").GetString());
        Assert.Equal("scripts/stage_*.sh", plan.GetProperty("StageScripts").GetString());
        Assert.Equal(CliInfo.Version, plan.GetProperty("Version").GetString());
        Assert.False(plan.GetProperty("Zip").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(plan.GetProperty("Workdir").GetString()));
        var stages = plan.GetProperty("Stages").EnumerateArray().ToArray();
        Assert.Equal(["prepare", "patch", "aot", "link", "package"], stages.Select(static stage => stage.GetProperty("Name").GetString()!).ToArray());
        foreach (var stage in stages)
        {
            var name = stage.GetProperty("Name").GetString()!;
            Assert.Equal($"stages/{name}.sh", stage.GetProperty("ScriptPath").GetString());
            Assert.Equal($"scripts/stage_{name}.sh", stage.GetProperty("CanonicalScript").GetString());
            var canonicalScriptPath = stage.GetProperty("CanonicalScriptPath").GetString();
            Assert.NotNull(canonicalScriptPath);
            Assert.Contains($"scripts{Path.DirectorySeparatorChar}stage_{name}.sh", canonicalScriptPath);
            Assert.Contains($"stage_{name}.sh", stage.GetProperty("Command").GetString());
            Assert.Contains(StageScripts.BashQuote(canonicalScriptPath), stage.GetProperty("Command").GetString());
            Assert.False(stage.GetProperty("Placeholder").GetBoolean());
            Assert.NotEmpty(stage.GetProperty("Arguments").EnumerateArray().ToArray());
        }

        foreach (var stage in new[] { "prepare", "patch", "aot", "link", "package" })
        {
            var scriptPath = Path.Combine(outputDir, "stages", $"{stage}.sh");
            Assert.True(File.Exists(scriptPath), $"Missing stage script {stage}.sh");
            var script = File.ReadAllText(scriptPath);
            Assert.StartsWith("#!/usr/bin/env bash", script);
            Assert.Contains("set -euo pipefail", script);
            Assert.Contains("STARDEWMAPI_NX_REPO_ROOT", script);
            Assert.Contains($"scripts/stage_{stage}.sh", script);
            Assert.Contains("exec bash \"$STAGE_SCRIPT\"", script);
        }

        var prepareScript = File.ReadAllText(Path.Combine(outputDir, "stages", "prepare.sh"));
        Assert.Contains("--game-dir", prepareScript);
        Assert.Contains(StageScripts.BashQuote(game), prepareScript);
        Assert.Contains("--mods-dir", prepareScript);
        Assert.Contains(StageScripts.BashQuote(modsRoot), prepareScript);
        Assert.Contains("--workdir", prepareScript);
        Assert.Contains(StageScripts.BashQuote(plan.GetProperty("Workdir").GetString()!), prepareScript);
        Assert.Contains($"--version \"{CliInfo.Version}\"", prepareScript);
        Assert.DoesNotContain("--zip", prepareScript);

        var packageScript = File.ReadAllText(Path.Combine(outputDir, "stages", "package.sh"));
        Assert.Contains($"--version \"{CliInfo.Version}\"", packageScript);
        Assert.DoesNotContain("\\\n  --zip", packageScript.Replace("\r\n", "\n"));
        Assert.Contains("--zip", packageScript);

        Assert.True(Directory.Exists(Path.Combine(outputDir, "switch-smapi")));
    }

    [Fact]
    public async Task Build_WithWorkdirOverlayZip_ForwardsOptionsIntoStageScriptsAndPlan()
    {
        using var temp = new TemporaryDirectory();
        var game = TestFixtures.CreateGameInstall(temp, version: "1.6.15");
        var modsRoot = temp.CreateDirectory("mods");
        var outputDir = temp.PathOf("workspace");
        var workdir = temp.PathOf("work");
        var overlayDir = temp.CreateDirectory("overlay");

        var result = await CliRunner.RunAsync(
            "build",
            "--game",
            game,
            "--mods",
            modsRoot,
            "--output",
            outputDir,
            "--workdir",
            workdir,
            "--overlay",
            overlayDir,
            "--allow-missing-overlay",
            "--zip",
            "--json",
            "-");

        Assert.Equal(0, result.ExitCode);
        using var document = result.ParseJson();
        var plan = document.RootElement.GetProperty("Plan");
        Assert.Equal(Path.GetFullPath(workdir), plan.GetProperty("Workdir").GetString());
        Assert.Equal(Path.GetFullPath(overlayDir), plan.GetProperty("OverlayDir").GetString());
        Assert.True(plan.GetProperty("Zip").GetBoolean());
        Assert.True(plan.GetProperty("AllowMissingOverlay").GetBoolean());

        var stages = plan.GetProperty("Stages").EnumerateArray().ToArray();
        var prepare = stages.Single(static stage => stage.GetProperty("Name").GetString() == "prepare");
        var prepareArguments = prepare.GetProperty("Arguments").EnumerateArray().Select(static argument => argument.GetString()).ToArray();
        Assert.Contains("--overlay", prepareArguments);
        Assert.Contains(Path.GetFullPath(overlayDir), prepareArguments);
        Assert.Contains("--allow-missing-overlay", prepareArguments);
        Assert.Contains(Path.GetFullPath(workdir), prepareArguments);
        Assert.Contains("--version", prepareArguments);
        Assert.Contains(CliInfo.Version, prepareArguments);

        var package = stages.Single(static stage => stage.GetProperty("Name").GetString() == "package");
        var packageArguments = package.GetProperty("Arguments").EnumerateArray().Select(static argument => argument.GetString()).ToArray();
        Assert.Contains("--workdir", packageArguments);
        Assert.Contains(Path.GetFullPath(workdir), packageArguments);
        Assert.Contains("--version", packageArguments);
        Assert.Contains("--zip", packageArguments);
        Assert.Contains("--zip", package.GetProperty("Command").GetString());

        var prepareScript = File.ReadAllText(Path.Combine(outputDir, "stages", "prepare.sh"));
        Assert.Contains($"--overlay {StageScripts.BashQuote(overlayDir)}", prepareScript);
        Assert.Contains("--allow-missing-overlay", prepareScript);
        Assert.Contains($"--workdir {StageScripts.BashQuote(workdir)}", prepareScript);

        var packageScript = File.ReadAllText(Path.Combine(outputDir, "stages", "package.sh"));
        Assert.Contains($"--workdir {StageScripts.BashQuote(workdir)}", packageScript);
        Assert.Contains($"--version \"{CliInfo.Version}\"", packageScript);
        Assert.Contains("\n  --zip", packageScript.Replace("\r\n", "\n"));

        var patchScript = File.ReadAllText(Path.Combine(outputDir, "stages", "patch.sh"));
        Assert.Contains($"--workdir {StageScripts.BashQuote(workdir)}", patchScript);
        Assert.DoesNotContain("--dry-run", patchScript);

        var aotScript = File.ReadAllText(Path.Combine(outputDir, "stages", "aot.sh"));
        Assert.Contains($"--workdir {StageScripts.BashQuote(workdir)}", aotScript);
        var linkScript = File.ReadAllText(Path.Combine(outputDir, "stages", "link.sh"));
        Assert.Contains($"--workdir {StageScripts.BashQuote(workdir)}", linkScript);
    }

    [Fact]
    public async Task Build_WithoutGamePath_PrepareScriptDocumentsGameDirRequirement()
    {
        using var temp = new TemporaryDirectory();
        var outputDir = temp.PathOf("workspace");

        var result = await CliRunner.RunAsync("build", "--output", outputDir, "--allow-missing-overlay");

        Assert.Equal(0, result.ExitCode);
        var prepareScript = File.ReadAllText(Path.Combine(outputDir, "stages", "prepare.sh"));
        Assert.Contains("STARDEWMAPI_NX_GAME_DIR", prepareScript);
        Assert.Contains("--game-dir ${STARDEWMAPI_NX_GAME_DIR:?", prepareScript);
        Assert.DoesNotContain("--mods-dir", prepareScript);

        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(outputDir, "build-plan.json")));
        var stage = document.RootElement.GetProperty("Stages").EnumerateArray()
            .Single(static element => element.GetProperty("Name").GetString() == "prepare");
        Assert.Contains(
            stage.GetProperty("Arguments").EnumerateArray().Select(static argument => argument.GetString()!),
            static argument => argument.Contains("STARDEWMAPI_NX_GAME_DIR", StringComparison.Ordinal));
        Assert.Contains(stage.GetProperty("Notes").EnumerateArray().Select(static note => note.GetString()), static note => note!.Contains("STARDEWMAPI_NX_GAME_DIR", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_MissingOverlay_EmitsOverlayNotFoundWarning()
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
            missingOverlay);

        Assert.Equal(0, result.ExitCode);
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(outputDir, "build-plan.json")));
        var warnings = document.RootElement.GetProperty("Warnings").EnumerateArray().ToArray();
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
