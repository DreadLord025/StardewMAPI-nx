using System.Globalization;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.GamePatcher;
using StardewMAPI.Nx.GamePatcher.Cli;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class NspContentRootPassTests
{
    private const string PassId = GamePatchCatalog.NspContentRootId;
    private const string EnvVar = GamePatchCatalog.NspContentRootEnvVar;
    private const string DefaultRoot = GamePatchCatalog.DefaultNspContentRoot;
    private const string SdRoot = GamePatchCatalog.SdContentRoot;

    [Fact]
    public void Apply_PatchesGameRunnerCtorAndGetContentRoot()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(PassId, pass.Id);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.Equal(
            ["StardewValley.GameRunner::.ctor()", "StardewValley.LocalizedContentManager::GetContentRoot()"],
            pass.Changes.Select(change => change.Method).ToArray());
        Assert.NotNull(report.Output);
        Assert.True(report.Output!.Verified);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
        Assert.Contains(pass.Details, detail => detail.Contains(EnvVar, StringComparison.Ordinal) && detail.Contains(DefaultRoot, StringComparison.Ordinal));
        Assert.Contains(pass.Details, detail => detail.Contains(SdRoot, StringComparison.Ordinal));

        string outputPath = report.Output.AssemblyPath;
        IReadOnlyList<string> ctor = TestAssert.ReadMethodBody(outputPath, "StardewValley.GameRunner", ".ctor", 0);
        int envIndex = ctor.ToList().FindIndex(line => line == $"ldstr {EnvVar}");
        Assert.True(envIndex >= 0, "GameRunner..ctor must read the content-root environment variable.");
        Assert.Contains("GetEnvironmentVariable", ctor[envIndex + 1], StringComparison.Ordinal);
        Assert.Contains("IsNullOrEmpty", ctor[envIndex + 2], StringComparison.Ordinal);
        Assert.StartsWith("brtrue ", ctor[envIndex + 3], StringComparison.Ordinal);
        Assert.Equal($"ldstr {DefaultRoot}", ctor[envIndex + 4]);
        Assert.StartsWith("br ", ctor[envIndex + 5], StringComparison.Ordinal);
        Assert.Equal("ldstr Content", ctor[envIndex + 6]);
        Assert.Equal("callvirt System.Void Microsoft.Xna.Framework.Content.ContentManager::set_RootDirectory(System.String)", ctor[envIndex + 7]);

        Assert.Equal([$"ldstr {SdRoot}", "ret"], TestAssert.ReadMethodBody(outputPath, "StardewValley.LocalizedContentManager", "GetContentRoot", 0).ToArray());
    }

    [Fact]
    public void PatchedFixture_SelectsRomfsRootWhenEnvSet_AndSdContentOtherwise()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId], ContentRoot = "romfs:/Content" });
        Assert.Empty(report.Errors);

        string? originalEnv = Environment.GetEnvironmentVariable(EnvVar);
        try
        {
            using (PatchedAssembly original = PatchedAssembly.Load(input))
            {
                object originalRunner = original.CreateInstance("StardewValley.GameRunner");
                Assert.Equal("Content", ReadRootDirectory(originalRunner));
                object originalManager = original.CreateInstance("StardewValley.LocalizedContentManager");
                Assert.Equal("Content", original.Invoke(originalManager, "GetContentRoot"));
            }

            using (PatchedAssembly patched = PatchedAssembly.Load(report.Output!.AssemblyPath))
            {
                object patchedManager = patched.CreateInstance("StardewValley.LocalizedContentManager");
                Assert.Equal(SdRoot, patched.Invoke(patchedManager, "GetContentRoot"));

                Environment.SetEnvironmentVariable(EnvVar, "romfs:/Content");
                object romfsRunner = patched.CreateInstance("StardewValley.GameRunner");
                Assert.Equal("romfs:/Content", ReadRootDirectory(romfsRunner));

                Environment.SetEnvironmentVariable(EnvVar, null);
                object sdRunner = patched.CreateInstance("StardewValley.GameRunner");
                Assert.Equal("Content", ReadRootDirectory(sdRunner));

                Environment.SetEnvironmentVariable(EnvVar, "");
                object emptyEnvRunner = patched.CreateInstance("StardewValley.GameRunner");
                Assert.Equal("Content", ReadRootDirectory(emptyEnvRunner));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvVar, originalEnv);
        }
    }

    [Fact]
    public void PatchedFixture_WithCustomRoot_UsesEmbeddedRootWhenEnvSet()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId], ContentRoot = "romfs:/CustomContent" });
        Assert.Empty(report.Errors);
        Assert.Contains("ldstr romfs:/CustomContent", TestAssert.ReadMethodBody(report.Output!.AssemblyPath, "StardewValley.GameRunner", ".ctor", 0));

        string? originalEnv = Environment.GetEnvironmentVariable(EnvVar);
        try
        {
            Environment.SetEnvironmentVariable(EnvVar, "romfs:/Content");
            using PatchedAssembly patched = PatchedAssembly.Load(report.Output.AssemblyPath);
            object runner = patched.CreateInstance("StardewValley.GameRunner");
            Assert.Equal("romfs:/CustomContent", ReadRootDirectory(runner));
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvVar, originalEnv);
        }
    }

    [Fact]
    public void Apply_ExplicitPassWithoutContentRoot_UsesDefaultRoot()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.Contains($"ldstr {DefaultRoot}", TestAssert.ReadMethodBody(report.Output!.AssemblyPath, "StardewValley.GameRunner", ".ctor", 0));
    }

    [Fact]
    public void Apply_DefaultOptions_DoesNotSelectPass_AndContentRootOptionSelectsIt()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        GamePatchReport scan = GamePatcher.Scan(input);
        Assert.Empty(scan.Errors);
        Assert.Equal(10, scan.Passes.Count);
        Assert.DoesNotContain(scan.Passes, pass => pass.Id == PassId);

        GamePatchReport defaultApply = GamePatcher.Apply(input, workspace.PathOf("out-default"));
        Assert.Empty(defaultApply.Errors);
        Assert.Equal(10, defaultApply.Passes.Count);
        Assert.DoesNotContain(defaultApply.Passes, pass => pass.Id == PassId);
        Assert.All(defaultApply.Passes, pass => Assert.Equal(GamePatchStatus.Applied, pass.Status));

        GamePatchReport withOption = GamePatcher.Apply(input, workspace.PathOf("out-option"), new GamePatcherApplyOptions { ContentRoot = "romfs:/Content" });
        Assert.Empty(withOption.Errors);
        Assert.Equal(11, withOption.Passes.Count);
        Assert.Equal(GamePatchStatus.Applied, TestAssert.Pass(withOption, PassId).Status);
        Assert.All(withOption.Passes, pass => Assert.Equal(GamePatchStatus.Applied, pass.Status));
    }

    [Fact]
    public void Apply_EmptyContentRootOption_ReportsErrorWithoutOutput()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { ContentRoot = "  " });

        Assert.Null(report.Output);
        Assert.Empty(report.Passes);
        Assert.Contains(report.Errors, error => error.Contains("ContentRoot must not be empty", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_Twice_SecondRunSkipsAndCopiesPatchedAssemblyBitIdentically()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        var options = new GamePatcherApplyOptions { PassIds = [PassId], ContentRoot = "romfs:/Content" };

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
    }

    [Fact]
    public void Apply_AlreadyPatchedWithDifferentRoot_ReportsUnsupportedAndCopiesInputBitIdentically()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        GamePatchReport first = GamePatcher.Apply(input, workspace.PathOf("out1"), new GamePatcherApplyOptions { PassIds = [PassId], ContentRoot = "romfs:/First" });
        Assert.Empty(first.Errors);
        string patchedHash = first.Output!.Sha256;

        GamePatchReport second = GamePatcher.Apply(first.Output.AssemblyPath, workspace.PathOf("out2"), new GamePatcherApplyOptions { PassIds = [PassId], ContentRoot = "romfs:/Second" });

        Assert.Empty(second.Errors);
        GamePatchResult pass = Assert.Single(second.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("already patched with content root 'romfs:/First'", pass.Reason, StringComparison.Ordinal);
        Assert.Empty(pass.Changes);
        Assert.Equal(patchedHash, second.Output!.Sha256);
        Assert.Equal(patchedHash, TestWorkspace.Sha256OfFile(second.Output.AssemblyPath));
    }

    [Fact]
    public void Apply_UnexpectedRootStringInConstructor_ReportsUnsupportedAndCopiesInputBitIdentically()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        Mutate(input, assembly =>
        {
            MethodDefinition ctor = assembly.MainModule.GetType("StardewValley.GameRunner").Methods.Single(method => method.Name == ".ctor");
            Instruction load = ctor.Body.Instructions.Single(instruction => instruction.OpCode.Code == Code.Ldstr && (string)instruction.Operand == "Content");
            load.Operand = "OtherContent";
        });
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("unexpected string 'OtherContent'", pass.Reason, StringComparison.Ordinal);
        Assert.Empty(pass.Changes);
        Assert.Equal(inputHash, report.Output!.Sha256);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(report.Output.AssemblyPath));
    }

    [Fact]
    public void Apply_UnexpectedGetContentRootBody_ReportsUnsupportedAndCopiesInputBitIdentically()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        Mutate(input, assembly =>
        {
            MethodDefinition method = assembly.MainModule.GetType("StardewValley.LocalizedContentManager").Methods.Single(candidate => candidate.Name == "GetContentRoot");
            Instruction call = method.Body.Instructions.Single(instruction => instruction.Operand is MethodReference reference && reference.Name == "get_RootDirectory");
            call.OpCode = OpCodes.Ldstr;
            call.Operand = "fixed";
        });
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("unexpected body", pass.Reason, StringComparison.Ordinal);
        Assert.Empty(pass.Changes);
        Assert.Equal(inputHash, report.Output!.Sha256);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(report.Output.AssemblyPath));
    }

    [Fact]
    public void Apply_TargetTypeMissing_ReportsSkippedAndCopiesInputBitIdentically()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        Mutate(input, assembly =>
        {
            TypeDefinition type = assembly.MainModule.GetType("StardewValley.LocalizedContentManager");
            type.Name = "LocalizedContentManagerRemoved";
        });
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Skipped, pass.Status);
        Assert.Contains("was not found", pass.Reason, StringComparison.Ordinal);
        Assert.Empty(pass.Changes);
        Assert.Equal(inputHash, report.Output!.Sha256);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(report.Output.AssemblyPath));
    }

    [Fact]
    public void Cli_ApplyWithContentRoot_EnablesPassAndReportsIt()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string outputDirectory = workspace.PathOf("out");
        string jsonPath = workspace.PathOf("apply.json");

        (int exitCode, string stdout, string stderr) = RunCli("apply", "--game-dir", input, "--output-dir", outputDirectory, "--content-root", "romfs:/Content", "--json", jsonPath);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("nsp-content-root", stdout, StringComparison.Ordinal);
        GamePatchReport? report = GamePatcherJson.Deserialize<GamePatchReport>(File.ReadAllText(jsonPath));
        Assert.NotNull(report);
        GamePatchResult pass = TestAssert.Pass(report!, PassId);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.Equal(2, pass.Changes.Count);
        Assert.Contains($"ldstr {EnvVar}", TestAssert.ReadMethodBody(report!.Output!.AssemblyPath, "StardewValley.GameRunner", ".ctor", 0));
    }

    [Fact]
    public void Cli_ApplyWithContentRootFlagWithoutValue_UsesDefaultRoot()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string outputDirectory = workspace.PathOf("out");
        string jsonPath = workspace.PathOf("apply.json");

        (int exitCode, _, string stderr) = RunCli("apply", "--game-dir", input, "--output-dir", outputDirectory, "--pass", PassId, "--content-root", "--json", jsonPath);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        GamePatchReport? report = GamePatcherJson.Deserialize<GamePatchReport>(File.ReadAllText(jsonPath));
        Assert.NotNull(report);
        Assert.Contains($"ldstr {DefaultRoot}", TestAssert.ReadMethodBody(report!.Output!.AssemblyPath, "StardewValley.GameRunner", ".ctor", 0));
    }

    [Fact]
    public void Cli_ApplyWithEmptyInlineContentRoot_IsUsageError()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");

        (int exitCode, _, string stderr) = RunCli("apply", "--game-dir", input, "--output-dir", workspace.PathOf("out"), "--content-root=", "--json", workspace.PathOf("apply.json"));

        Assert.Equal(2, exitCode);
        Assert.Contains("--content-root requires a non-empty root", stderr, StringComparison.Ordinal);
    }

    private static object? ReadRootDirectory(object runner) =>
        runner.GetType().GetProperty("Content")!.GetValue(runner)!.GetType().GetProperty("RootDirectory")!.GetValue(runner.GetType().GetProperty("Content")!.GetValue(runner)!);

    private static (int ExitCode, string StdOut, string StdErr) RunCli(params string[] args)
    {
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        int exitCode = CliApplication.Execute(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    private static void Mutate(string path, Action<AssemblyDefinition> mutate)
    {
        string tempPath = path + ".tmp";
        using (AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(path))
        {
            mutate(assembly);
            assembly.Write(tempPath, new WriterParameters { WriteSymbols = false });
        }

        File.Move(tempPath, path, overwrite: true);
    }
}
