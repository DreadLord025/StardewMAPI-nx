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
        Assert.Contains("Available game patch passes (20):", stdout, StringComparison.Ordinal);
        foreach (GamePatchDefinition definition in GamePatcher.Passes)
        {
            Assert.Contains(definition.Id, stdout, StringComparison.Ordinal);
            Assert.Contains(definition.Title, stdout, StringComparison.Ordinal);
        }

        Assert.Contains("assembly:    Stardew Valley (main)", stdout, StringComparison.Ordinal);
        Assert.Contains("assembly:    Newtonsoft.Json", stdout, StringComparison.Ordinal);
        Assert.Contains("assembly:    xTile", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Scan_SingleFileWithoutJsonOption_WritesReportJsonToStdout()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        (int exitCode, string stdout, string stderr) = Run("scan", input);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        GamePatchReport? report = GamePatcherJson.Deserialize<GamePatchReport>(stdout);
        Assert.NotNull(report);
        Assert.Equal("scan", report!.Operation);
        Assert.Equal(10, report.Passes.Count);
        Assert.All(report.Passes, pass => Assert.Equal(GamePatchStatus.Available, pass.Status));
        Assert.Empty(report.Errors);
    }

    [Fact]
    public void Scan_SingleNewtonsoftFile_ReportsOnlyNewtonsoftPassAvailable()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyNewtonsoftFixtureToGameDirectory();
        string jsonPath = workspace.PathOf("reports/scan-newtonsoft.json");

        (int exitCode, string stdout, string stderr) = Run("scan", input, "--json", jsonPath);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("Passes: 1 available, 0 skipped, 0 unsupported", stdout, StringComparison.Ordinal);
        GamePatchReport? report = GamePatcherJson.Deserialize<GamePatchReport>(File.ReadAllText(jsonPath));
        Assert.NotNull(report);
        Assert.Equal("Newtonsoft.Json", report!.Game!.AssemblyName);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal("disable-newtonsoft-dynamic-delegates", pass.Id);
        Assert.Equal(GamePatchStatus.Available, pass.Status);
        Assert.Equal(5, pass.Changes.Count);
    }

    [Fact]
    public void Scan_GameDirectory_ResolvesStardewValleyDll_AndWritesSetReportJsonFile()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string gameDirectory = workspace.PathOf("game");
        string jsonPath = workspace.PathOf("reports/scan.json");

        (int exitCode, string stdout, string stderr) = Run("scan", gameDirectory, "--json", jsonPath);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.True(File.Exists(jsonPath));
        Assert.Contains("Assemblies: 3 targeted, 1 present, 0 written", stdout, StringComparison.Ordinal);
        Assert.Contains("Passes overall: 10 available, 2 skipped, 0 unsupported", stdout, StringComparison.Ordinal);
        Assert.Contains("Report:", stdout, StringComparison.Ordinal);
        GamePatchSetReport? report = GamePatcherJson.Deserialize<GamePatchSetReport>(File.ReadAllText(jsonPath));
        Assert.NotNull(report);
        Assert.Equal("scan", report!.Operation);
        Assert.Equal(3, report.Assemblies.Count);
        GameAssemblyPatchReport main = report.Assemblies[0];
        Assert.Equal("Stardew Valley", main.TargetAssembly);
        Assert.True(main.Present);
        Assert.Equal(Path.Combine(gameDirectory, "Stardew Valley.dll"), main.AssemblyPath);
        Assert.Equal(Path.Combine(gameDirectory, "Stardew Valley.dll"), main.Report.Game!.AssemblyPath);
        Assert.Equal(10, main.Report.Passes.Count);
        Assert.All(main.Report.Passes, pass => Assert.Equal(GamePatchStatus.Available, pass.Status));
        GameAssemblyPatchReport newtonsoft = report.Assemblies[1];
        Assert.Equal("Newtonsoft.Json", newtonsoft.TargetAssembly);
        Assert.False(newtonsoft.Present);
        Assert.Null(newtonsoft.AssemblyPath);
        GamePatchResult skipped = Assert.Single(newtonsoft.Report.Passes);
        Assert.Equal(GamePatchStatus.Skipped, skipped.Status);
        Assert.Contains("Target assembly 'Newtonsoft.Json' was not found", skipped.Reason, StringComparison.Ordinal);
        Assert.Empty(report.Errors);
    }

    [Fact]
    public void Scan_GameDirectory_WithoutJson_WritesSetReportJsonToStdout()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyNewtonsoftFixtureToGameDirectory();

        (int exitCode, string stdout, string stderr) = Run("scan", workspace.PathOf("game"));

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        GamePatchSetReport? report = GamePatcherJson.Deserialize<GamePatchSetReport>(stdout);
        Assert.NotNull(report);
        Assert.Equal("scan", report!.Operation);
        Assert.Equal(3, report.Assemblies.Count);
        Assert.All(report.Assemblies.Where(assembly => assembly.TargetAssembly != "xTile"), assembly => Assert.True(assembly.Present));
        Assert.Equal(11, report.Summary.PassesAvailable);
        Assert.Equal(1, report.Summary.PassesSkipped);
        Assert.Empty(report.Errors);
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
    public void Apply_EndToEnd_WritesDefaultReportAndPatchedAssemblies()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string gameDirectory = Path.GetDirectoryName(input)!;
        string inputHash = TestWorkspace.Sha256OfFile(input);
        string outputDirectory = workspace.PathOf("out");

        (int exitCode, string stdout, string stderr) = Run("apply", "--game-dir", gameDirectory, "--output-dir", outputDirectory);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("Assemblies: 3 targeted, 1 present, 1 written", stdout, StringComparison.Ordinal);
        Assert.Contains("Passes overall: 10 applied, 2 skipped, 0 unsupported", stdout, StringComparison.Ordinal);
        Assert.Contains("Passes: 10 applied, 0 skipped, 0 unsupported", stdout, StringComparison.Ordinal);
        Assert.Contains("Output SHA-256:", stdout, StringComparison.Ordinal);

        string outputAssembly = Path.Combine(outputDirectory, "Stardew Valley.dll");
        string reportPath = Path.Combine(outputDirectory, "game-patch-report.json");
        Assert.True(File.Exists(outputAssembly));
        Assert.True(File.Exists(reportPath));
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));

        GamePatchSetReport? report = GamePatcherJson.Deserialize<GamePatchSetReport>(File.ReadAllText(reportPath));
        Assert.NotNull(report);
        Assert.Equal("apply", report!.Operation);
        Assert.Empty(report.Errors);
        Assert.Equal(3, report.Assemblies.Count);
        GameAssemblyPatchReport main = report.Assemblies[0];
        Assert.Equal("Stardew Valley", main.TargetAssembly);
        Assert.True(main.Present);
        Assert.Equal(10, main.Report.Passes.Count);
        Assert.All(main.Report.Passes, pass => Assert.Equal(GamePatchStatus.Applied, pass.Status));
        Assert.NotNull(main.Report.Output);
        Assert.Equal(outputAssembly, main.Report.Output!.AssemblyPath);
        Assert.True(main.Report.Output.Verified);
        Assert.Equal(1, report.Summary.AssembliesWritten);
        Assert.Equal(10, report.Summary.PassesApplied);
        Assert.Equal(2, report.Summary.PassesSkipped);
        Assert.Equal(["Stardew Valley.dll", "game-patch-report.json"], Directory.GetFiles(outputDirectory).Select(file => Path.GetFileName(file)!).OrderBy(name => name, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Apply_DirectoryWithNewtonsoft_PatchesBothAssemblies()
    {
        using var workspace = new TestWorkspace();
        string gameInput = workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string newtonsoftInput = workspace.CopyNewtonsoftFixtureToGameDirectory();
        string gameHash = TestWorkspace.Sha256OfFile(gameInput);
        string newtonsoftHash = TestWorkspace.Sha256OfFile(newtonsoftInput);
        string outputDirectory = workspace.PathOf("out");

        (int exitCode, string stdout, string stderr) = Run("apply", "--game-dir", workspace.PathOf("game"), "--output-dir", outputDirectory);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("Assemblies: 3 targeted, 2 present, 2 written", stdout, StringComparison.Ordinal);
        Assert.Contains("Passes overall: 11 applied, 1 skipped, 0 unsupported", stdout, StringComparison.Ordinal);

        Assert.True(File.Exists(Path.Combine(outputDirectory, "Stardew Valley.dll")));
        Assert.True(File.Exists(Path.Combine(outputDirectory, "Newtonsoft.Json.dll")));
        Assert.Equal(gameHash, TestWorkspace.Sha256OfFile(gameInput));
        Assert.Equal(newtonsoftHash, TestWorkspace.Sha256OfFile(newtonsoftInput));

        GamePatchSetReport? report = GamePatcherJson.Deserialize<GamePatchSetReport>(File.ReadAllText(Path.Combine(outputDirectory, "game-patch-report.json")));
        Assert.NotNull(report);
        Assert.Empty(report!.Errors);
        Assert.Equal(3, report.Assemblies.Count);
        Assert.All(report.Assemblies.Where(assembly => assembly.Present), assembly =>
        {
            Assert.True(assembly.Present);
            Assert.NotNull(assembly.Report.Output);
            Assert.True(assembly.Report.Output!.Verified);
            Assert.All(assembly.Report.Passes, pass => Assert.Equal(GamePatchStatus.Applied, pass.Status));
        });
        Assert.False(report.Assemblies[2].Present);
        Assert.Equal(11, report.Summary.PassesApplied);
        Assert.Equal(2, report.Summary.AssembliesWritten);
    }

    [Fact]
    public void Apply_DirectoryTwice_SecondRunIsIdempotentAndBitIdentical()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyNewtonsoftFixtureToGameDirectory();
        string firstOutput = workspace.PathOf("out1");
        string secondOutput = workspace.PathOf("out2");

        (int firstExit, _, _) = Run("apply", "--game-dir", workspace.PathOf("game"), "--output-dir", firstOutput);
        (int secondExit, string secondStdout, string secondStderr) = Run("apply", "--game-dir", firstOutput, "--output-dir", secondOutput);

        Assert.Equal(0, firstExit);
        Assert.Equal(0, secondExit);
        Assert.Equal(string.Empty, secondStderr);
        Assert.Contains("Passes overall: 0 applied, 12 skipped, 0 unsupported", secondStdout, StringComparison.Ordinal);
        Assert.Equal(TestWorkspace.Sha256OfFile(Path.Combine(firstOutput, "Stardew Valley.dll")), TestWorkspace.Sha256OfFile(Path.Combine(secondOutput, "Stardew Valley.dll")));
        Assert.Equal(TestWorkspace.Sha256OfFile(Path.Combine(firstOutput, "Newtonsoft.Json.dll")), TestWorkspace.Sha256OfFile(Path.Combine(secondOutput, "Newtonsoft.Json.dll")));

        GamePatchSetReport? report = GamePatcherJson.Deserialize<GamePatchSetReport>(File.ReadAllText(Path.Combine(secondOutput, "game-patch-report.json")));
        Assert.NotNull(report);
        Assert.All(report!.Assemblies.Where(assembly => assembly.Present), assembly => Assert.All(assembly.Report.Passes, pass =>
        {
            Assert.Equal(GamePatchStatus.Skipped, pass.Status);
            Assert.Contains("already patched", pass.Reason, StringComparison.OrdinalIgnoreCase);
        }));
    }

    [Fact]
    public void Apply_SingleFileInput_StillWritesSingleAssemblyReport()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyNewtonsoftFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);
        string outputDirectory = workspace.PathOf("out");

        (int exitCode, string stdout, string stderr) = Run("apply", "--game-dir", input, "--output-dir", outputDirectory);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("Passes: 1 applied, 0 skipped, 0 unsupported", stdout, StringComparison.Ordinal);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
        GamePatchReport? report = GamePatcherJson.Deserialize<GamePatchReport>(File.ReadAllText(Path.Combine(outputDirectory, "game-patch-report.json")));
        Assert.NotNull(report);
        Assert.Equal("apply", report!.Operation);
        Assert.Equal("Newtonsoft.Json", report.Game!.AssemblyName);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal("disable-newtonsoft-dynamic-delegates", pass.Id);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.NotNull(report.Output);
        Assert.True(report.Output!.Verified);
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

        GamePatchSetReport? report = GamePatcherJson.Deserialize<GamePatchSetReport>(File.ReadAllText(reportPath));
        Assert.NotNull(report);
        Assert.Empty(report!.Errors);
        GameAssemblyPatchReport assembly = Assert.Single(report.Assemblies);
        Assert.Equal("Stardew Valley", assembly.TargetAssembly);
        Assert.Equal(["switch-controller-glyphs", "noop-screenshot"], assembly.Report.Passes.Select(pass => pass.Id).ToArray());
        Assert.All(assembly.Report.Passes, pass => Assert.Equal(GamePatchStatus.Applied, pass.Status));
    }

    [Fact]
    public void Apply_PassSelection_NewtonsoftOnly_WritesOnlyNewtonsoftAssembly()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyNewtonsoftFixtureToGameDirectory();
        string outputDirectory = workspace.PathOf("out");

        (int exitCode, string stdout, string stderr) = Run(
            "apply",
            "--game-dir",
            workspace.PathOf("game"),
            "--output-dir",
            outputDirectory,
            "--pass",
            "disable-newtonsoft-dynamic-delegates");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("Assemblies: 1 targeted, 1 present, 1 written", stdout, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(outputDirectory, "Newtonsoft.Json.dll")));
        Assert.False(File.Exists(Path.Combine(outputDirectory, "Stardew Valley.dll")));
        GamePatchSetReport? report = GamePatcherJson.Deserialize<GamePatchSetReport>(File.ReadAllText(Path.Combine(outputDirectory, "game-patch-report.json")));
        Assert.NotNull(report);
        GameAssemblyPatchReport assembly = Assert.Single(report!.Assemblies);
        Assert.Equal("Newtonsoft.Json", assembly.TargetAssembly);
        Assert.Equal("disable-newtonsoft-dynamic-delegates", Assert.Single(assembly.Report.Passes).Id);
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
        GamePatchSetReport? report = GamePatcherJson.Deserialize<GamePatchSetReport>(File.ReadAllText(reportPath));
        Assert.NotNull(report);
        Assert.Equal("stub-sdk", Assert.Single(Assert.Single(report!.Assemblies).Report.Passes).Id);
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
        Assert.Contains("Passes overall: 0 applied, 0 skipped, 0 unsupported", stdout, StringComparison.Ordinal);
        GamePatchSetReport? report = GamePatcherJson.Deserialize<GamePatchSetReport>(File.ReadAllText(Path.Combine(outputDirectory, "game-patch-report.json")));
        Assert.NotNull(report);
        Assert.NotEmpty(report!.Errors);
        Assert.Empty(report.Assemblies);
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
        GamePatchSetReport? report = GamePatcherJson.Deserialize<GamePatchSetReport>(stdout);
        Assert.NotNull(report);
        Assert.NotEmpty(report!.Errors);
        Assert.Empty(report.Assemblies);
    }

    [Fact]
    public void Apply_WithContentReadersOption_PatchesGame1CtorWithRegisterCall()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string outputDirectory = workspace.PathOf("out");
        string reportPath = workspace.PathOf("reports/apply-content-readers.json");

        (int exitCode, string stdout, string stderr) = Run(
            "apply",
            "--game-dir",
            workspace.PathOf("game"),
            "--output-dir",
            outputDirectory,
            "--pass",
            "register-baked-content-readers",
            "--content-readers",
            TestWorkspace.ContentReadersFixtureAssemblyPath,
            "--json",
            reportPath);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("[Applied] register-baked-content-readers", stdout, StringComparison.Ordinal);
        GamePatchSetReport? report = GamePatcherJson.Deserialize<GamePatchSetReport>(File.ReadAllText(reportPath));
        Assert.NotNull(report);
        Assert.Empty(report!.Errors);
        GamePatchResult pass = Assert.Single(Assert.Single(report.Assemblies).Report.Passes);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        string outputPath = Path.Combine(outputDirectory, "Stardew Valley.dll");
        Assert.Contains(
            TestAssert.ReadMethodBody(outputPath, "StardewValley.Game1", ".ctor", 0),
            line => line.Contains("ContentReaderRegistration::Register()", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_RegisterPassWithoutContentReadersOption_Returns1WithoutWritingGameAssembly()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");

        (int exitCode, string stdout, string stderr) = Run(
            "apply",
            "--game-dir",
            workspace.PathOf("game"),
            "--output-dir",
            workspace.PathOf("out"),
            "--pass",
            "register-baked-content-readers");

        Assert.Equal(1, exitCode);
        Assert.Contains("requires --content-readers", stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(workspace.PathOf("out"), "Stardew Valley.dll")));
    }

    [Fact]
    public void Apply_WithModContentImagesOption_PatchesSmapiDllWithHelperCall()
    {
        using var workspace = new TestWorkspace();
        string smapi = workspace.CopyStardewModdingApiFixtureToGameDirectory();
        string helper = workspace.CopyModContentImagesFixtureTo("helper/StardewMAPI.Nx.ModContent.dll");
        string outputDirectory = workspace.PathOf("out");
        string reportPath = workspace.PathOf("reports/apply-mod-content.json");

        (int exitCode, string stdout, string stderr) = Run(
            "apply",
            "--game-dir",
            smapi,
            "--output-dir",
            outputDirectory,
            "--mod-content-images",
            helper,
            "--json",
            reportPath);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("[Applied] use-managed-mod-content-images", stdout, StringComparison.Ordinal);
        GamePatchReport? report = GamePatcherJson.Deserialize<GamePatchReport>(File.ReadAllText(reportPath));
        Assert.NotNull(report);
        Assert.Empty(report!.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        string outputPath = Path.Combine(outputDirectory, "StardewModdingAPI.dll");
        Assert.Contains(
            TestAssert.ReadMethodBody(outputPath, "StardewModdingAPI.Framework.ContentManagers.ModContentManager", "LoadRawImageData", 2),
            line => line.Contains("StardewMAPI.Nx.ModContent.ModContentImages::LoadRawImageData", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_WithModContentImagesOptionOnDirectory_PatchesSmapiSlot()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyStardewModdingApiFixtureToGameDirectory();
        string helper = workspace.CopyModContentImagesFixtureTo("helper/StardewMAPI.Nx.ModContent.dll");
        string outputDirectory = workspace.PathOf("out");
        string reportPath = workspace.PathOf("reports/apply-mod-content-dir.json");

        (int exitCode, string stdout, string stderr) = Run(
            "apply",
            "--game-dir",
            workspace.PathOf("game"),
            "--output-dir",
            outputDirectory,
            "--mod-content-images",
            helper,
            "--json",
            reportPath);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("[Applied] use-managed-mod-content-images", stdout, StringComparison.Ordinal);
        GamePatchSetReport? report = GamePatcherJson.Deserialize<GamePatchSetReport>(File.ReadAllText(reportPath));
        Assert.NotNull(report);
        Assert.Empty(report!.Errors);
        GameAssemblyPatchReport smapi = report.Assemblies.Single(entry => entry.TargetAssembly == "StardewModdingAPI");
        Assert.True(smapi.Present);
        Assert.Equal(GamePatchStatus.Applied, Assert.Single(smapi.Report.Passes).Status);
        Assert.True(File.Exists(Path.Combine(outputDirectory, "StardewModdingAPI.dll")));
        Assert.True(File.Exists(Path.Combine(outputDirectory, "Stardew Valley.dll")));
    }

    [Fact]
    public void Apply_ModContentImagesPassWithoutOption_Returns1WithoutWritingAssembly()
    {
        using var workspace = new TestWorkspace();
        string smapi = workspace.CopyStardewModdingApiFixtureToGameDirectory();

        (int exitCode, string stdout, string stderr) = Run(
            "apply",
            "--game-dir",
            smapi,
            "--output-dir",
            workspace.PathOf("out"),
            "--pass",
            "use-managed-mod-content-images");

        Assert.Equal(1, exitCode);
        Assert.Contains("requires --mod-content-images", stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(workspace.PathOf("out"), "StardewModdingAPI.dll")));
    }

    [Fact]
    public void Help_PrintsUsageAndReturns0()
    {
        (int exitCode, string stdout, string stderr) = Run("--help");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("Usage:", stdout, StringComparison.Ordinal);
        Assert.Contains("apply --game-dir", stdout, StringComparison.Ordinal);
        Assert.Contains("Newtonsoft.Json.dll", stdout, StringComparison.Ordinal);
        Assert.Contains("--content-readers", stdout, StringComparison.Ordinal);
        Assert.Contains("--mod-content-images", stdout, StringComparison.Ordinal);
        Assert.Contains("Exit codes: 0 success", stdout, StringComparison.Ordinal);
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
    [InlineData("apply", "--game-dir", "x", "--output-dir", "y", "--content-readers")]
    [InlineData("apply", "--game-dir", "x", "--output-dir", "y", "--mod-content-images")]
    [InlineData("apply", "--game-dir", "x", "--output-dir", "y", "--mod-content-images=")]
    [InlineData("apply", "--game-dir", "x", "--output-dir", "y", "--reference-dir")]
    [InlineData("apply", "--game-dir", "x", "--output-dir", "y", "--reference-dir=")]
    [InlineData("apply", "positional")]
    public void UsageErrors_Return2(params string[] args)
    {
        (int exitCode, string stdout, string stderr) = Run(args);

        Assert.Equal(2, exitCode);
        Assert.Equal(string.Empty, stdout);
        Assert.Contains("Usage:", stderr, StringComparison.Ordinal);
    }
}
