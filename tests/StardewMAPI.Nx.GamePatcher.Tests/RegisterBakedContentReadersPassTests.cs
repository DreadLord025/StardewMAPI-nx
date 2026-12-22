using Mono.Cecil;
using StardewMAPI.Nx.GamePatcher;
using StardewMAPI.Nx.ContentReaders;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class RegisterBakedContentReadersPassTests
{
    private const string PassId = GamePatchCatalog.RegisterBakedContentReadersId;

    [Fact]
    public void Apply_WithContentReadersAssembly_InsertsRegisterCallAndAssemblyReference()
    {
        ContentReaderRegistration.RegisterCalls = 0;
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(
            input,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { PassIds = [PassId], ContentReadersPath = TestWorkspace.ContentReadersFixtureAssemblyPath });

        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        GamePatchChange change = Assert.Single(pass.Changes);
        Assert.Equal("StardewValley.Game1::.ctor()", change.Method);
        Assert.Contains("ContentReaderRegistration::Register()", change.Edit, StringComparison.Ordinal);
        Assert.Contains(pass.Details, detail => detail.Contains("ContentReaders", StringComparison.Ordinal));
        Assert.NotNull(report.Output);
        Assert.True(report.Output!.Verified);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));

        string outputPath = report.Output.AssemblyPath;
        IReadOnlyList<string> body = TestAssert.ReadMethodBody(outputPath, "StardewValley.Game1", ".ctor", 0);
        int baseCallIndex = body.ToList().FindIndex(line => line.Contains("StardewValley.InstanceGame::.ctor()", StringComparison.Ordinal));
        int registerCallIndex = body.ToList().FindIndex(line => line.Contains("ContentReaderRegistration::Register()", StringComparison.Ordinal));
        Assert.True(baseCallIndex >= 0, $"Base constructor call not found in body: {string.Join(" | ", body)}");
        Assert.True(registerCallIndex == baseCallIndex + 1, $"Register call must directly follow the base constructor call: {string.Join(" | ", body)}");
        Assert.Equal("ret", body[^1]);

        using (AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(outputPath))
        {
            AssemblyNameReference reference = Assert.Single(assembly.MainModule.AssemblyReferences, candidate => candidate.Name == "ContentReaders");
            Assert.Equal(new Version(1, 0, 0, 0), reference.Version);
        }

        using PatchedAssembly patched = PatchedAssembly.Load(outputPath);
        object game = patched.CreateInstance("StardewValley.Game1");
        Assert.NotNull(game);
        Assert.Equal(1, ContentReaderRegistration.RegisterCalls);
    }

    [Fact]
    public void Apply_AllPasses_WithContentReadersOption_SelectsAndAppliesNewPass()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        GamePatchReport report = GamePatcher.Apply(
            input,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { ContentReadersPath = TestWorkspace.ContentReadersFixtureAssemblyPath });

        Assert.Empty(report.Errors);
        Assert.Equal(11, report.Passes.Count);
        Assert.Equal(PassId, report.Passes[^1].Id);
        Assert.All(report.Passes, pass => Assert.Equal(GamePatchStatus.Applied, pass.Status));
        string outputPath = report.Output!.AssemblyPath;
        Assert.Contains(
            TestAssert.ReadMethodBody(outputPath, "StardewValley.Game1", ".ctor", 0),
            line => line.Contains("ContentReaderRegistration::Register()", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_RegisterPassWithoutContentReadersOption_ReportsErrorAndWritesNothing()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);
        string outputDirectory = workspace.PathOf("out");

        GamePatchReport report = GamePatcher.Apply(input, outputDirectory, new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Contains(report.Errors, error => error.Contains("requires --content-readers", StringComparison.Ordinal));
        Assert.Empty(report.Passes);
        Assert.Null(report.Output);
        Assert.False(Directory.Exists(outputDirectory));
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
    }

    [Fact]
    public void Apply_MissingOrWrongContentReadersAssembly_ReportsErrorAndWritesNothing()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        GamePatchReport missing = GamePatcher.Apply(
            input,
            workspace.PathOf("out-missing"),
            new GamePatcherApplyOptions { PassIds = [PassId], ContentReadersPath = workspace.PathOf("missing/ContentReaders.dll") });
        Assert.Contains(missing.Errors, error => error.Contains("ContentReaders assembly not found", StringComparison.Ordinal));
        Assert.Null(missing.Output);
        Assert.False(Directory.Exists(workspace.PathOf("out-missing")));

        GamePatchReport wrong = GamePatcher.Apply(
            input,
            workspace.PathOf("out-wrong"),
            new GamePatcherApplyOptions { PassIds = [PassId], ContentReadersPath = input });
        Assert.Contains(wrong.Errors, error => error.Contains("contains assembly 'FixtureGame' but 'ContentReaders' was expected", StringComparison.Ordinal));
        Assert.Null(wrong.Output);
        Assert.False(Directory.Exists(workspace.PathOf("out-wrong")));
    }

    [Fact]
    public void Apply_Game1ConstructorWithUnexpectedShape_ReportsSkippedAndCopiesInputBitIdentically()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        FixtureMutations.AddGame1ConstructorParameter(input);
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(
            input,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { PassIds = [PassId], ContentReadersPath = TestWorkspace.ContentReadersFixtureAssemblyPath });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Skipped, pass.Status);
        Assert.Contains("Game1..ctor()", pass.Reason, StringComparison.Ordinal);
        Assert.Empty(pass.Changes);
        Assert.Equal(inputHash, report.Output!.Sha256);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(report.Output.AssemblyPath));
    }

    [Fact]
    public void Apply_Twice_SecondRunSkipsPassAndCopiesPatchedAssemblyBitIdentically()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        var options = new GamePatcherApplyOptions { PassIds = [PassId], ContentReadersPath = TestWorkspace.ContentReadersFixtureAssemblyPath };

        GamePatchReport first = GamePatcher.Apply(input, workspace.PathOf("out1"), options);
        Assert.Empty(first.Errors);
        Assert.Equal(GamePatchStatus.Applied, Assert.Single(first.Passes).Status);

        GamePatchReport second = GamePatcher.Apply(first.Output!.AssemblyPath, workspace.PathOf("out2"), options);
        Assert.Empty(second.Errors);
        GamePatchResult pass = Assert.Single(second.Passes);
        Assert.Equal(GamePatchStatus.Skipped, pass.Status);
        Assert.Contains("already patched", pass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(pass.Changes);
        Assert.Equal(first.Output.Sha256, second.Output!.Sha256);
        Assert.Equal(first.Output.Sha256, TestWorkspace.Sha256OfFile(second.Output.AssemblyPath));

        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(second.Output.AssemblyPath);
        Assert.Single(assembly.MainModule.AssemblyReferences, candidate => candidate.Name == "ContentReaders");
    }

    [Fact]
    public void ApplyAssemblies_WithContentReadersOption_AppliesPassOnMainAssembly()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyNewtonsoftFixtureToGameDirectory();

        GamePatchSetReport report = GamePatcher.ApplyAssemblies(
            workspace.PathOf("game"),
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { ContentReadersPath = TestWorkspace.ContentReadersFixtureAssemblyPath });

        Assert.Empty(report.Errors);
        Assert.Equal(11, report.Assemblies[0].Report.Passes.Count);
        Assert.Equal(GamePatchStatus.Applied, TestAssert.Pass(report.Assemblies[0].Report, PassId).Status);
        Assert.Equal(new GamePatchSummary(3, 2, 2, 0, 12, 1, 0), report.Summary);
    }

    [Fact]
    public void ScanAssemblies_WithoutContentReadersOption_DoesNotIncludeGatedPass()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");

        GamePatchSetReport report = GamePatcher.ScanAssemblies(workspace.PathOf("game"));

        Assert.Empty(report.Errors);
        Assert.Equal(10, report.Assemblies[0].Report.Passes.Count);
        Assert.DoesNotContain(report.Assemblies[0].Report.Passes, pass => pass.Id == PassId);
    }
}
