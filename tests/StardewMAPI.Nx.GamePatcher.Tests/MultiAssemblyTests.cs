using System.Text;
using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class MultiAssemblyTests
{
    [Fact]
    public void ScanAssemblies_BothFixtures_ReportsPerAssemblyAvailability()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyNewtonsoftFixtureToGameDirectory();
        string gameDirectory = workspace.PathOf("game");

        GamePatchSetReport report = GamePatcher.ScanAssemblies(gameDirectory);

        Assert.Equal("scan", report.Operation);
        Assert.Equal(gameDirectory, report.GameDirectory);
        Assert.Null(report.OutputDirectory);
        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        Assert.True(report.Succeeded);
        Assert.Equal(3, report.Assemblies.Count);

        GameAssemblyPatchReport main = report.Assemblies[0];
        Assert.Equal("Stardew Valley", main.TargetAssembly);
        Assert.True(main.Present);
        Assert.Equal(Path.Combine(gameDirectory, "Stardew Valley.dll"), main.AssemblyPath);
        Assert.Equal("FixtureGame", main.Report.Game!.AssemblyName);
        Assert.Equal(11, main.Report.Passes.Count);
        Assert.All(main.Report.Passes, pass => Assert.Equal(GamePatchStatus.Available, pass.Status));

        GameAssemblyPatchReport newtonsoft = report.Assemblies[1];
        Assert.Equal("Newtonsoft.Json", newtonsoft.TargetAssembly);
        Assert.True(newtonsoft.Present);
        Assert.Equal(Path.Combine(gameDirectory, "Newtonsoft.Json.dll"), newtonsoft.AssemblyPath);
        Assert.Equal("Newtonsoft.Json", newtonsoft.Report.Game!.AssemblyName);
        GamePatchResult newtonsoftPass = Assert.Single(newtonsoft.Report.Passes);
        Assert.Equal("disable-newtonsoft-dynamic-delegates", newtonsoftPass.Id);
        Assert.Equal(GamePatchStatus.Available, newtonsoftPass.Status);
        Assert.Equal(5, newtonsoftPass.Changes.Count);

        GameAssemblyPatchReport xtile = report.Assemblies[2];
        Assert.Equal("xTile", xtile.TargetAssembly);
        Assert.False(xtile.Present);
        GamePatchResult xtilePass = Assert.Single(xtile.Report.Passes);
        Assert.Equal("xtile-draw-cache", xtilePass.Id);
        Assert.Equal(GamePatchStatus.Skipped, xtilePass.Status);

        Assert.Equal(new GamePatchSummary(3, 2, 0, 12, 0, 1, 0), report.Summary);
    }

    [Fact]
    public void ScanAssemblies_OnlyMain_ReportsNewtonsoftTargetSkippedWithoutError()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");

        GamePatchSetReport report = GamePatcher.ScanAssemblies(workspace.PathOf("game"));

        Assert.Empty(report.Errors);
        Assert.Equal(3, report.Assemblies.Count);
        GameAssemblyPatchReport newtonsoft = report.Assemblies[1];
        Assert.Equal("Newtonsoft.Json", newtonsoft.TargetAssembly);
        Assert.False(newtonsoft.Present);
        Assert.Null(newtonsoft.AssemblyPath);
        Assert.Null(newtonsoft.Report.Game);
        GamePatchResult skipped = Assert.Single(newtonsoft.Report.Passes);
        Assert.Equal(GamePatchStatus.Skipped, skipped.Status);
        Assert.Contains("Target assembly 'Newtonsoft.Json' was not found", skipped.Reason, StringComparison.Ordinal);
        GameAssemblyPatchReport xtile = report.Assemblies[2];
        Assert.Equal("xTile", xtile.TargetAssembly);
        Assert.False(xtile.Present);
        Assert.Equal(GamePatchStatus.Skipped, Assert.Single(xtile.Report.Passes).Status);
        Assert.Equal(new GamePatchSummary(3, 1, 0, 11, 0, 2, 0), report.Summary);
    }

    [Fact]
    public void ScanAssemblies_MissingDirectory_ReportsError()
    {
        using var workspace = new TestWorkspace();

        GamePatchSetReport report = GamePatcher.ScanAssemblies(workspace.PathOf("missing"));

        Assert.False(report.Succeeded);
        Assert.Empty(report.Assemblies);
        Assert.Contains(report.Errors, error => error.Contains("Game directory not found", StringComparison.Ordinal));
        Assert.Equal(new GamePatchSummary(0, 0, 0, 0, 0, 0, 0), report.Summary);
    }

    [Fact]
    public void ApplyAssemblies_AllPasses_PatchesBothAssembliesAtomically_AndLeavesInputUntouched()
    {
        using var workspace = new TestWorkspace();
        string gameInput = workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string newtonsoftInput = workspace.CopyNewtonsoftFixtureToGameDirectory();
        string gameHashBefore = TestWorkspace.Sha256OfFile(gameInput);
        string newtonsoftHashBefore = TestWorkspace.Sha256OfFile(newtonsoftInput);
        string gameDirectory = workspace.PathOf("game");
        string outputDirectory = workspace.PathOf("out");

        GamePatchSetReport report = GamePatcher.ApplyAssemblies(gameDirectory, outputDirectory);

        Assert.Equal("apply", report.Operation);
        Assert.Equal(gameDirectory, report.GameDirectory);
        Assert.Equal(outputDirectory, report.OutputDirectory);
        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        Assert.True(report.Succeeded);
        Assert.Equal(3, report.Assemblies.Count);
        Assert.All(report.Assemblies.Where(assembly => assembly.Present), assembly =>
        {
            Assert.True(assembly.Present);
            Assert.NotNull(assembly.Report.Output);
            Assert.True(assembly.Report.Output!.Verified);
            Assert.Equal(assembly.Report.Game!.ModuleVersionId, assembly.Report.Output.ModuleVersionId);
            Assert.Equal(TestWorkspace.Sha256OfFile(assembly.Report.Output.AssemblyPath), assembly.Report.Output.Sha256);
        });
        Assert.False(report.Assemblies[2].Present);
        Assert.Equal("xTile", report.Assemblies[2].TargetAssembly);
        Assert.Equal(11, report.Assemblies[0].Report.Passes.Count);
        Assert.All(report.Assemblies[0].Report.Passes, pass => Assert.Equal(GamePatchStatus.Applied, pass.Status));
        GamePatchResult newtonsoftPass = Assert.Single(report.Assemblies[1].Report.Passes);
        Assert.Equal(GamePatchStatus.Applied, newtonsoftPass.Status);
        Assert.Equal(new GamePatchSummary(3, 2, 2, 0, 12, 1, 0), report.Summary);

        Assert.Equal(
            ["Newtonsoft.Json.dll", "Stardew Valley.dll"],
            Directory.GetFiles(outputDirectory).Select(file => Path.GetFileName(file)!).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        Assert.Equal(gameHashBefore, TestWorkspace.Sha256OfFile(gameInput));
        Assert.Equal(newtonsoftHashBefore, TestWorkspace.Sha256OfFile(newtonsoftInput));
    }

    [Fact]
    public void ApplyAssemblies_IsDeterministic_AndSecondRunSkipsAllPasses()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyNewtonsoftFixtureToGameDirectory();
        string gameDirectory = workspace.PathOf("game");
        string firstOutput = workspace.PathOf("out1");
        string secondOutput = workspace.PathOf("out2");

        GamePatchSetReport first = GamePatcher.ApplyAssemblies(gameDirectory, firstOutput);
        GamePatchSetReport second = GamePatcher.ApplyAssemblies(gameDirectory, secondOutput);

        Assert.Empty(first.Errors);
        Assert.Empty(second.Errors);
        foreach (string fileName in new[] { "Stardew Valley.dll", "Newtonsoft.Json.dll" })
        {
            Assert.Equal(
                TestWorkspace.Sha256OfFile(Path.Combine(firstOutput, fileName)),
                TestWorkspace.Sha256OfFile(Path.Combine(secondOutput, fileName)));
        }

        string thirdOutput = workspace.PathOf("out3");
        GamePatchSetReport third = GamePatcher.ApplyAssemblies(firstOutput, thirdOutput);

        Assert.Empty(third.Errors);
        Assert.Equal(3, third.Assemblies.Count);
        Assert.All(third.Assemblies.Where(assembly => assembly.Present), assembly => Assert.All(assembly.Report.Passes, pass =>
        {
            Assert.Equal(GamePatchStatus.Skipped, pass.Status);
            Assert.Contains("already patched", pass.Reason, StringComparison.OrdinalIgnoreCase);
        }));
        Assert.False(third.Assemblies[2].Present);
        Assert.Equal(new GamePatchSummary(3, 2, 2, 0, 0, 13, 0), third.Summary);
        foreach (string fileName in new[] { "Stardew Valley.dll", "Newtonsoft.Json.dll" })
        {
            Assert.Equal(
                TestWorkspace.Sha256OfFile(Path.Combine(firstOutput, fileName)),
                TestWorkspace.Sha256OfFile(Path.Combine(thirdOutput, fileName)));
        }
    }

    [Fact]
    public void ApplyAssemblies_PassSelection_ProcessesOnlyRelevantAssemblies()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyNewtonsoftFixtureToGameDirectory();
        string gameDirectory = workspace.PathOf("game");

        string mainOnlyOutput = workspace.PathOf("out-main");
        GamePatchSetReport mainOnly = GamePatcher.ApplyAssemblies(
            gameDirectory,
            mainOnlyOutput,
            new GamePatcherApplyOptions { PassIds = ["stub-sdk"] });
        Assert.Empty(mainOnly.Errors);
        GameAssemblyPatchReport main = Assert.Single(mainOnly.Assemblies);
        Assert.Equal("Stardew Valley", main.TargetAssembly);
        Assert.Equal("stub-sdk", Assert.Single(main.Report.Passes).Id);
        Assert.Equal(["Stardew Valley.dll"], Directory.GetFiles(mainOnlyOutput).Select(file => Path.GetFileName(file)!).ToArray());

        string newtonsoftOnlyOutput = workspace.PathOf("out-newtonsoft");
        GamePatchSetReport newtonsoftOnly = GamePatcher.ApplyAssemblies(
            gameDirectory,
            newtonsoftOnlyOutput,
            new GamePatcherApplyOptions { PassIds = ["disable-newtonsoft-dynamic-delegates"] });
        Assert.Empty(newtonsoftOnly.Errors);
        GameAssemblyPatchReport newtonsoft = Assert.Single(newtonsoftOnly.Assemblies);
        Assert.Equal("Newtonsoft.Json", newtonsoft.TargetAssembly);
        Assert.Equal(GamePatchStatus.Applied, Assert.Single(newtonsoft.Report.Passes).Status);
        Assert.Equal(["Newtonsoft.Json.dll"], Directory.GetFiles(newtonsoftOnlyOutput).Select(file => Path.GetFileName(file)!).ToArray());
    }

    [Fact]
    public void ApplyAssemblies_CorruptCompanion_LeavesOtherAssemblyAndExistingCompanionOutputUntouched()
    {
        using var workspace = new TestWorkspace();
        string gameInput = workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string corruptCompanion = workspace.CopyNewtonsoftFixtureToGameDirectory(bytes: Encoding.UTF8.GetBytes("not a PE image"));
        string gameHashBefore = TestWorkspace.Sha256OfFile(gameInput);
        string corruptHashBefore = TestWorkspace.Sha256OfFile(corruptCompanion);
        string outputDirectory = workspace.CreateOutputDirectory("out");
        string sentinel = Path.Combine(outputDirectory, "Newtonsoft.Json.dll");
        File.WriteAllText(sentinel, "sentinel-companion-output");

        GamePatchSetReport report = GamePatcher.ApplyAssemblies(workspace.PathOf("game"), outputDirectory);

        Assert.False(report.Succeeded);
        Assert.Contains(report.Errors, error => error.Contains("[Newtonsoft.Json]", StringComparison.Ordinal));
        Assert.Contains(report.Errors, error => error.Contains("Failed to read assembly", StringComparison.Ordinal));
        Assert.Equal(3, report.Assemblies.Count);

        GameAssemblyPatchReport main = report.Assemblies[0];
        Assert.Equal("Stardew Valley", main.TargetAssembly);
        Assert.NotNull(main.Report.Output);
        Assert.True(main.Report.Output!.Verified);
        Assert.Empty(main.Report.Errors);

        GameAssemblyPatchReport companion = report.Assemblies[1];
        Assert.Equal("Newtonsoft.Json", companion.TargetAssembly);
        Assert.True(companion.Present);
        Assert.Null(companion.Report.Output);
        Assert.NotEmpty(companion.Report.Errors);
        Assert.Empty(companion.Report.Passes);

        Assert.Equal("sentinel-companion-output", File.ReadAllText(sentinel));
        Assert.True(File.Exists(Path.Combine(outputDirectory, "Stardew Valley.dll")));
        Assert.Equal(
            ["Newtonsoft.Json.dll", "Stardew Valley.dll"],
            Directory.GetFiles(outputDirectory).Select(file => Path.GetFileName(file)!).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        Assert.Equal(gameHashBefore, TestWorkspace.Sha256OfFile(gameInput));
        Assert.Equal(corruptHashBefore, TestWorkspace.Sha256OfFile(corruptCompanion));
        Assert.Equal(new GamePatchSummary(3, 2, 1, 0, 11, 1, 0), report.Summary);
    }

    [Fact]
    public void ApplyAssemblies_CompanionAssemblyNameMismatch_ReportsErrorAndDoesNotWriteCompanion()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        // Same fixture bytes under the Newtonsoft.Json.dll file name: metadata name is FixtureGame, not Newtonsoft.Json.
        workspace.CopyFixtureToGameDirectory("Newtonsoft.Json.dll");
        string outputDirectory = workspace.PathOf("out");

        GamePatchSetReport report = GamePatcher.ApplyAssemblies(workspace.PathOf("game"), outputDirectory);

        Assert.False(report.Succeeded);
        Assert.Contains(report.Errors, error => error.Contains("Assembly name mismatch", StringComparison.Ordinal));
        GameAssemblyPatchReport main = report.Assemblies[0];
        Assert.NotNull(main.Report.Output);
        GameAssemblyPatchReport companion = report.Assemblies[1];
        Assert.Equal("Newtonsoft.Json", companion.TargetAssembly);
        Assert.True(companion.Present);
        Assert.Null(companion.Report.Output);
        GamePatchResult pass = Assert.Single(companion.Report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("target assembly 'Newtonsoft.Json' was expected", pass.Reason, StringComparison.Ordinal);
        Assert.Equal(["Stardew Valley.dll"], Directory.GetFiles(outputDirectory).Select(file => Path.GetFileName(file)!).ToArray());
    }

    [Fact]
    public void ApplyAssemblies_OutputDirectoryEqualsInput_IsRejected()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyNewtonsoftFixtureToGameDirectory();
        string gameDirectory = workspace.PathOf("game");
        string gameHash = TestWorkspace.Sha256OfFile(Path.Combine(gameDirectory, "Stardew Valley.dll"));
        string newtonsoftHash = TestWorkspace.Sha256OfFile(Path.Combine(gameDirectory, "Newtonsoft.Json.dll"));

        GamePatchSetReport report = GamePatcher.ApplyAssemblies(gameDirectory, gameDirectory);

        Assert.False(report.Succeeded);
        Assert.Contains(report.Errors, error => error.Contains("Output directory must differ", StringComparison.Ordinal));
        Assert.Empty(report.Assemblies);
        Assert.Equal(
            ["Newtonsoft.Json.dll", "Stardew Valley.dll"],
            Directory.GetFiles(gameDirectory).Select(file => Path.GetFileName(file)!).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        Assert.Equal(gameHash, TestWorkspace.Sha256OfFile(Path.Combine(gameDirectory, "Stardew Valley.dll")));
        Assert.Equal(newtonsoftHash, TestWorkspace.Sha256OfFile(Path.Combine(gameDirectory, "Newtonsoft.Json.dll")));
    }

    [Fact]
    public void ApplyAssemblies_UnknownPass_IsRejectedWithoutWritingOutput()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string outputDirectory = workspace.PathOf("out");

        GamePatchSetReport report = GamePatcher.ApplyAssemblies(
            workspace.PathOf("game"),
            outputDirectory,
            new GamePatcherApplyOptions { PassIds = ["no-such-pass"] });

        Assert.False(report.Succeeded);
        Assert.Contains(report.Errors, error => error.Contains("Unknown pass id 'no-such-pass'", StringComparison.Ordinal));
        Assert.Empty(report.Assemblies);
        Assert.False(Directory.Exists(outputDirectory));
    }

    [Fact]
    public void ApplyAssemblies_MissingDirectory_ReportsError()
    {
        using var workspace = new TestWorkspace();
        string outputDirectory = workspace.PathOf("out");

        GamePatchSetReport report = GamePatcher.ApplyAssemblies(workspace.PathOf("missing"), outputDirectory);

        Assert.False(report.Succeeded);
        Assert.Contains(report.Errors, error => error.Contains("Game directory not found", StringComparison.Ordinal));
        Assert.Empty(report.Assemblies);
        Assert.False(Directory.Exists(outputDirectory));
    }

    [Fact]
    public void ApplyAssemblies_MissingMain_ProcessesPresentCompanionAndReportsMainError()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyNewtonsoftFixtureToGameDirectory();
        string outputDirectory = workspace.PathOf("out");

        GamePatchSetReport report = GamePatcher.ApplyAssemblies(workspace.PathOf("game"), outputDirectory);

        Assert.False(report.Succeeded);
        Assert.Contains(report.Errors, error => error.Contains("[Stardew Valley]", StringComparison.Ordinal));
        Assert.Equal(3, report.Assemblies.Count);
        GameAssemblyPatchReport main = report.Assemblies[0];
        Assert.False(main.Present);
        Assert.NotEmpty(main.Report.Errors);
        GameAssemblyPatchReport companion = report.Assemblies[1];
        Assert.True(companion.Present);
        Assert.NotNull(companion.Report.Output);
        Assert.Equal(GamePatchStatus.Applied, Assert.Single(companion.Report.Passes).Status);
        Assert.Equal(["Newtonsoft.Json.dll"], Directory.GetFiles(outputDirectory).Select(file => Path.GetFileName(file)!).ToArray());
        Assert.Equal(new GamePatchSummary(3, 1, 1, 0, 1, 12, 0), report.Summary);
    }

    [Fact]
    public void ApplyAssemblies_MainOnlyDirectory_ReportsNewtonsoftSkippedAndWritesMain()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string outputDirectory = workspace.PathOf("out");

        GamePatchSetReport report = GamePatcher.ApplyAssemblies(workspace.PathOf("game"), outputDirectory);

        Assert.True(report.Succeeded);
        Assert.Empty(report.Errors);
        Assert.Equal(3, report.Assemblies.Count);
        Assert.NotNull(report.Assemblies[0].Report.Output);
        GameAssemblyPatchReport companion = report.Assemblies[1];
        Assert.Equal("Newtonsoft.Json", companion.TargetAssembly);
        Assert.False(companion.Present);
        GamePatchResult skipped = Assert.Single(companion.Report.Passes);
        Assert.Equal(GamePatchStatus.Skipped, skipped.Status);
        Assert.Contains("Target assembly 'Newtonsoft.Json' was not found", skipped.Reason, StringComparison.Ordinal);
        Assert.Equal("xTile", report.Assemblies[2].TargetAssembly);
        Assert.False(report.Assemblies[2].Present);
        Assert.Equal(GamePatchStatus.Skipped, Assert.Single(report.Assemblies[2].Report.Passes).Status);
        Assert.Equal(["Stardew Valley.dll"], Directory.GetFiles(outputDirectory).Select(file => Path.GetFileName(file)!).ToArray());
        Assert.Equal(new GamePatchSummary(3, 1, 1, 0, 11, 2, 0), report.Summary);
    }
}
