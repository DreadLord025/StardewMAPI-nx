using System.Text;
using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class ApplyTests
{
    [Fact]
    public void Apply_AllPasses_WritesVerifiedOutput_AndLeavesInputUntouched()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);
        string outputDirectory = workspace.PathOf("out");

        GamePatchReport report = GamePatcher.Apply(input, outputDirectory);

        Assert.Equal("apply", report.Operation);
        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        Assert.Equal(10, report.Passes.Count);
        Assert.All(report.Passes, pass =>
        {
            Assert.Equal(GamePatchStatus.Applied, pass.Status);
            Assert.NotEmpty(pass.Changes);
        });

        Assert.NotNull(report.Output);
        string outputPath = Path.Combine(outputDirectory, "FixtureGame.dll");
        Assert.Equal(outputPath, report.Output!.AssemblyPath);
        Assert.True(File.Exists(outputPath));
        Assert.True(report.Output.Verified);
        Assert.Equal(new FileInfo(outputPath).Length, report.Output.FileSizeBytes);
        Assert.Equal(TestWorkspace.Sha256OfFile(outputPath), report.Output.Sha256);
        Assert.Equal(report.Game!.ModuleVersionId, report.Output.ModuleVersionId);

        // The output directory contains only the final assembly: no temp files survive.
        Assert.Equal(["FixtureGame.dll"], Directory.GetFiles(outputDirectory).Select(file => Path.GetFileName(file)!).ToArray());

        // The input file is untouched.
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));

        // Re-read the written assembly and confirm the expected IL for every pass.
        Assert.True(TestAssert.IsRetOnly(TestAssert.ReadMethodBody(outputPath, "StardewValley.LocalMultiplayer", "Initialize", 0)));

        IReadOnlyList<string> ctorBody = TestAssert.ReadMethodBody(outputPath, "StardewValley.GameRunner", ".ctor", 0);
        Assert.DoesNotContain(ctorBody, line => line.Contains("LocalMultiplayer::Initialize", StringComparison.Ordinal));

        IReadOnlyList<string> addBody = TestAssert.ReadMethodBody(outputPath, "StardewValley.GameRunner", "AddGameInstance", 1);
        Assert.DoesNotContain(addBody, line => line.Contains("CreateInstance", StringComparison.Ordinal));
        Assert.DoesNotContain(addBody, line => line.Contains("SetInstanceDefaults", StringComparison.Ordinal));

        IReadOnlyList<string> defaultsBody = TestAssert.ReadMethodBody(outputPath, "StardewValley.GameRunner", "SetInstanceDefaults", 1);
        Assert.DoesNotContain(defaultsBody, line => line.Contains("DeepClone", StringComparison.Ordinal));

        Assert.True(TestAssert.IsRetOnly(TestAssert.ReadMethodBody(outputPath, "StardewValley.KeyboardInput", "Initialize", 1)));

        IReadOnlyList<string> exitBody = TestAssert.ReadMethodBody(outputPath, "StardewValley.GameRunner", "ExitHandler", 2);
        Assert.DoesNotContain(exitBody, line => line.Contains("Process::", StringComparison.Ordinal));

        IReadOnlyList<string> sdkBody = TestAssert.ReadMethodBody(outputPath, "StardewValley.Program", "get_sdk", 0);
        Assert.DoesNotContain(sdkBody, line => line.Contains("SteamHelper", StringComparison.Ordinal));
        Assert.Equal(2, sdkBody.Count(line => line.Contains("newobj", StringComparison.Ordinal) && line.Contains("NullSDKHelper", StringComparison.Ordinal)));

        Assert.Equal(
            ["ldarg.0", "ldnull", "stind.ref", "ldc.i4.0", "ret"],
            TestAssert.ReadMethodBody(outputPath, "StardewValley.DesktopClipboard", "GetText", 1).ToArray());
        Assert.Equal(
            ["ldc.i4.0", "ret"],
            TestAssert.ReadMethodBody(outputPath, "StardewValley.DesktopClipboard", "SetText", 1).ToArray());

        IReadOnlyList<string> glyphBody = TestAssert.ReadMethodBody(outputPath, "StardewValley.Utility", "controllerMapSourceRect", 1);
        Assert.Equal(66, glyphBody.Count);
        Assert.Contains(glyphBody, line => line == "ldc.i4 576");
        Assert.Contains(glyphBody, line => line == "add");
        Assert.Contains(glyphBody, line => line.Contains("Rectangle::.ctor", StringComparison.Ordinal));

        Assert.True(TestAssert.IsLdNullRetOnly(TestAssert.ReadMethodBody(outputPath, "StardewValley.Game1", "takeMapScreenshot", 3)));
        Assert.True(TestAssert.IsLdNullRetOnly(TestAssert.ReadMethodBody(outputPath, "StardewValley.Game1", "takeMapScreenshot", 4)));

        IReadOnlyList<string> programCctor = TestAssert.ReadMethodBody(outputPath, "StardewValley.Program", ".cctor", 0);
        Assert.DoesNotContain(programCctor, line => line.Contains("LZ4NetCompression", StringComparison.Ordinal));
        Assert.Contains(programCctor, line => line.Contains("newobj", StringComparison.Ordinal) && line.Contains("NullNetCompression", StringComparison.Ordinal));
        Assert.Equal(["ldarg.1", "ret"], TestAssert.ReadMethodBody(outputPath, "StardewValley.Network.Compress.LZ4NetCompression", "CompressAbove", 2).ToArray());
        Assert.Equal(["ldarg.1", "ret"], TestAssert.ReadMethodBody(outputPath, "StardewValley.Network.Compress.LZ4NetCompression", "DecompressBytes", 1).ToArray());
        Assert.Equal(
            ["ldarg.2", "ldnull", "stind.ref", "ldc.i4.0", "ret"],
            TestAssert.ReadMethodBody(outputPath, "StardewValley.Network.Compress.LZ4NetCompression", "TryDecompressStream", 2).ToArray());
        Assert.Equal(["ldc.i4.0", "ret"], TestAssert.ReadMethodBody(outputPath, "LWJGL.LZ4", "lwjgl_compressBound", 3).ToArray());
        Assert.Equal(["ldc.i4.0", "ret"], TestAssert.ReadMethodBody(outputPath, "LWJGL.LZ4", "lwjgl_compress_default", 6).ToArray());
        Assert.Equal(["ldc.i4.0", "ret"], TestAssert.ReadMethodBody(outputPath, "LWJGL.LZ4", "lwjgl_decompress_safe", 6).ToArray());
    }

    [Fact]
    public void Apply_SelectedPass_OnlyEditsSelectedMethod()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        GamePatchReport report = GamePatcher.Apply(
            input,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { PassIds = ["switch-controller-glyphs"] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal("switch-controller-glyphs", pass.Id);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);

        string outputPath = report.Output!.AssemblyPath;
        Assert.Equal(66, TestAssert.ReadMethodBody(outputPath, "StardewValley.Utility", "controllerMapSourceRect", 1).Count);
        Assert.False(TestAssert.IsRetOnly(TestAssert.ReadMethodBody(outputPath, "StardewValley.KeyboardInput", "Initialize", 1)));
        Assert.Contains(TestAssert.ReadMethodBody(outputPath, "StardewValley.KeyboardInput", "Initialize", 1),
            line => line.Contains("GetFunctionPointerForDelegate", StringComparison.Ordinal));
        Assert.Contains(TestAssert.ReadMethodBody(outputPath, "StardewValley.Program", "get_sdk", 0),
            line => line.Contains("SteamHelper", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_UnknownPassId_ReportsError_WithoutWritingOutput()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);
        string outputDirectory = workspace.PathOf("out");

        GamePatchReport report = GamePatcher.Apply(
            input,
            outputDirectory,
            new GamePatcherApplyOptions { PassIds = ["no-such-pass"] });

        Assert.NotEmpty(report.Errors);
        Assert.Contains(report.Errors, error => error.Contains("Unknown pass id 'no-such-pass'", StringComparison.Ordinal));
        Assert.Empty(report.Passes);
        Assert.Null(report.Output);
        Assert.False(Directory.Exists(outputDirectory));
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
    }

    [Fact]
    public void Apply_OutputDirectoryEqualsInputDirectory_IsRejected()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string gameDirectory = Path.GetDirectoryName(input)!;
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, gameDirectory, new GamePatcherApplyOptions { PassIds = ["stub-sdk"] });

        Assert.Contains(report.Errors, error => error.Contains("Output directory must differ", StringComparison.Ordinal));
        Assert.Null(report.Output);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
        Assert.Equal(["FixtureGame.dll"], Directory.GetFiles(gameDirectory).Select(file => Path.GetFileName(file)!).ToArray());
    }

    [Fact]
    public void Apply_MissingInput_ReportsError_AndLeavesExistingOutputUntouched()
    {
        using var workspace = new TestWorkspace();
        string outputDirectory = workspace.CreateOutputDirectory("out");
        string existingOutput = Path.Combine(outputDirectory, "FixtureGame.dll");
        File.WriteAllText(existingOutput, "sentinel-output");

        GamePatchReport report = GamePatcher.Apply(workspace.PathOf("missing/FixtureGame.dll"), outputDirectory);

        Assert.Contains(report.Errors, error => error.Contains("Input assembly not found", StringComparison.Ordinal));
        Assert.Null(report.Output);
        Assert.Equal("sentinel-output", File.ReadAllText(existingOutput));
        Assert.Equal(["FixtureGame.dll"], Directory.GetFiles(outputDirectory).Select(file => Path.GetFileName(file)!).ToArray());
    }

    [Fact]
    public void Apply_CorruptInput_ReportsError_AndLeavesExistingOutputUntouched()
    {
        using var workspace = new TestWorkspace();
        byte[] garbage = Encoding.UTF8.GetBytes("this is not a PE image");
        string input = workspace.CopyFixtureToGameDirectory(bytes: garbage);
        string outputDirectory = workspace.CreateOutputDirectory("out");
        string existingOutput = Path.Combine(outputDirectory, "FixtureGame.dll");
        File.WriteAllText(existingOutput, "sentinel-output");

        GamePatchReport report = GamePatcher.Apply(input, outputDirectory);

        Assert.NotEmpty(report.Errors);
        Assert.Null(report.Output);
        Assert.Equal("sentinel-output", File.ReadAllText(existingOutput));
        Assert.Equal(["FixtureGame.dll"], Directory.GetFiles(outputDirectory).Select(file => Path.GetFileName(file)!).ToArray());
        Assert.Equal(TestWorkspace.Sha256OfFile(input), Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(garbage)));
    }

    [Fact]
    public void Apply_OverwritesExistingOutputOnSuccess()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string outputDirectory = workspace.CreateOutputDirectory("out");
        string outputPath = Path.Combine(outputDirectory, "FixtureGame.dll");
        File.WriteAllText(outputPath, "old-output");

        GamePatchReport report = GamePatcher.Apply(input, outputDirectory, new GamePatcherApplyOptions { PassIds = ["stub-sdk"] });

        Assert.Empty(report.Errors);
        Assert.NotNull(report.Output);
        Assert.Equal(TestWorkspace.Sha256OfFile(outputPath), report.Output!.Sha256);
        Assert.NotEqual("old-output", File.ReadAllText(outputPath));
        Assert.Equal(["FixtureGame.dll"], Directory.GetFiles(outputDirectory).Select(file => Path.GetFileName(file)!).ToArray());
    }

    [Fact]
    public void Apply_IsDeterministic_AcrossRuns()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        GamePatchReport first = GamePatcher.Apply(input, workspace.PathOf("out1"));
        GamePatchReport second = GamePatcher.Apply(input, workspace.PathOf("out2"));

        Assert.Empty(first.Errors);
        Assert.Empty(second.Errors);
        Assert.Equal(first.Output!.Sha256, second.Output!.Sha256);
        Assert.Equal(TestWorkspace.Sha256OfFile(first.Output.AssemblyPath), TestWorkspace.Sha256OfFile(second.Output.AssemblyPath));
        Assert.Equal(first.Output.ModuleVersionId, second.Output.ModuleVersionId);
        Assert.Equal(first.Output.FileSizeBytes, second.Output.FileSizeBytes);
    }

    [Fact]
    public void Apply_Twice_SecondRunSkipsEveryPassAndCopiesInputBitIdentically()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        GamePatchReport first = GamePatcher.Apply(input, workspace.PathOf("out1"));
        Assert.Empty(first.Errors);

        GamePatchReport second = GamePatcher.Apply(first.Output!.AssemblyPath, workspace.PathOf("out2"));

        Assert.Empty(second.Errors);
        Assert.Equal(10, second.Passes.Count);
        Assert.All(second.Passes, pass =>
        {
            Assert.Equal(GamePatchStatus.Skipped, pass.Status);
            Assert.Contains("already patched", pass.Reason, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(pass.Changes);
        });
        Assert.NotNull(second.Output);
        Assert.Equal(first.Output.Sha256, second.Output!.Sha256);
        Assert.Equal(TestWorkspace.Sha256OfFile(first.Output.AssemblyPath), TestWorkspace.Sha256OfFile(second.Output.AssemblyPath));
    }

    [Fact]
    public void Apply_PassWithMissingTarget_ReportsSkipped_AndCopiesInputBitIdentically()
    {
        using var workspace = new TestWorkspace();
        string libraryPath = TestWorkspace.LibraryAssemblyPath;
        string libraryHash = TestWorkspace.Sha256OfFile(libraryPath);

        GamePatchReport report = GamePatcher.Apply(
            libraryPath,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { PassIds = ["disable-keyboard-dispatcher"] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Skipped, pass.Status);
        Assert.Contains("not found", pass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(pass.Changes);
        Assert.NotNull(report.Output);
        Assert.Equal(libraryHash, report.Output!.Sha256);
        Assert.Equal(libraryHash, TestWorkspace.Sha256OfFile(report.Output.AssemblyPath));
    }

    [Fact]
    public void Apply_PassWithRemovedTargetType_ReportsSkipped()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        FixtureMutations.RemoveKeyboardInput(input);
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(
            input,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { PassIds = ["disable-keyboard-dispatcher"] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Skipped, pass.Status);
        Assert.Contains("StardewValley.KeyboardInput", pass.Reason, StringComparison.Ordinal);
        Assert.Empty(pass.Changes);
        Assert.Equal(inputHash, report.Output!.Sha256);
    }

    [Fact]
    public void Apply_UnexpectedKeyboardInitializeSignature_ReportsUnsupported()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        FixtureMutations.AddKeyboardInitializeParameter(input);
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(
            input,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { PassIds = ["disable-keyboard-dispatcher"] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("unexpected signature", pass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(pass.Changes);
        Assert.NotNull(report.Output);
        Assert.Equal(inputHash, report.Output!.Sha256);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(report.Output.AssemblyPath));
    }

    [Fact]
    public void Apply_UnexpectedControllerMapBody_ReportsUnsupported()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        FixtureMutations.AddNopToControllerMapSourceRect(input);
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(
            input,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { PassIds = ["switch-controller-glyphs"] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("unexpected body", pass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(pass.Changes);
        Assert.Equal(inputHash, report.Output!.Sha256);
    }

    [Fact]
    public void Apply_EmptyPassList_AppliesAllPasses()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        GamePatchReport report = GamePatcher.Apply(
            input,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { PassIds = [] });

        Assert.Empty(report.Errors);
        Assert.Equal(10, report.Passes.Count);
        Assert.All(report.Passes, pass => Assert.Equal(GamePatchStatus.Applied, pass.Status));
    }

    [Fact]
    public void Apply_DisableDeepCloner_PatchesEveryGameCodeCallSite()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        FixtureMutations.AddExtraDeepCloneCallSite(input);

        GamePatchReport report = GamePatcher.Apply(
            input,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { PassIds = ["disable-deepcloner"] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.Equal(2, pass.Changes.Count);
        Assert.Contains(pass.Changes, change => change.Method.StartsWith("StardewValley.FixtureDeepCloneProbe::CloneTwice(", StringComparison.Ordinal));
        Assert.Contains(pass.Changes, change => change.Method.StartsWith("StardewValley.GameRunner::SetInstanceDefaults(", StringComparison.Ordinal));
        Assert.Contains(pass.Details, detail => detail.Contains("found 2 DeepClone call(s)", StringComparison.Ordinal));

        string outputPath = report.Output!.AssemblyPath;
        Assert.DoesNotContain(TestAssert.ReadMethodBody(outputPath, "StardewValley.FixtureDeepCloneProbe", "CloneTwice", 1), line => line.Contains("DeepClone", StringComparison.Ordinal));
        Assert.DoesNotContain(TestAssert.ReadMethodBody(outputPath, "StardewValley.GameRunner", "SetInstanceDefaults", 1), line => line.Contains("DeepClone", StringComparison.Ordinal));

        using PatchedAssembly patched = PatchedAssembly.Load(outputPath);
        object marker = patched.CreateInstance("StardewValley.CloneMarker", "extra");
        object? result = patched.InvokeStatic("StardewValley.FixtureDeepCloneProbe", "CloneTwice", marker);
        Assert.Same(marker, result);
        Assert.Equal(0, patched.GetStaticInt("Force.DeepCloner.DeepClonerExtensions", "DeepCloneCalls"));

        GamePatchReport second = GamePatcher.Apply(
            outputPath,
            workspace.PathOf("out2"),
            new GamePatcherApplyOptions { PassIds = ["disable-deepcloner"] });
        Assert.Empty(second.Errors);
        GamePatchResult secondPass = Assert.Single(second.Passes);
        Assert.Equal(GamePatchStatus.Skipped, secondPass.Status);
        Assert.Contains("already patched", secondPass.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Apply_PassOrderFollowsCatalogNotRequestOrder()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        GamePatchReport report = GamePatcher.Apply(
            input,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { PassIds = ["noop-screenshot", "stub-sdk", "STUB-SDK"] });

        Assert.Empty(report.Errors);
        Assert.Equal(["stub-sdk", "noop-screenshot"], report.Passes.Select(pass => pass.Id).ToArray());
        Assert.All(report.Passes, pass => Assert.Equal(GamePatchStatus.Applied, pass.Status));
    }
}
