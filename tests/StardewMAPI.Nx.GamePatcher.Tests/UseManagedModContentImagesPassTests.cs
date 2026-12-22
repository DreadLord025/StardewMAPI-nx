using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class UseManagedModContentImagesPassTests
{
    private const string PassId = GamePatchCatalog.UseManagedModContentImagesId;
    private const string HelperType = GamePatchCatalog.ModContentImagesTypeName;
    private const string ManagerType = "StardewModdingAPI.Framework.ContentManagers.ModContentManager";
    private const string RawTextureDataType = "StardewModdingAPI.Framework.Content.RawTextureData";

    [Fact]
    public void Apply_WithModContentImagesAssembly_ReplacesSkiaDecodeAndReturnsHelperPixels()
    {
        StardewMAPI.Nx.ModContent.ModContentImages.Calls = 0;
        using var workspace = new TestWorkspace();
        string input = workspace.CopyStardewModdingApiFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);
        string helper = workspace.CopyModContentImagesFixtureTo("helper/StardewMAPI.Nx.ModContent.dll");

        GamePatchReport report = GamePatcher.Apply(
            input,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { ModContentImagesPath = helper });

        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(PassId, pass.Id);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        GamePatchChange change = Assert.Single(pass.Changes);
        Assert.Equal($"{ManagerType}::LoadRawImageData(System.IO.FileInfo, System.Boolean)", change.Method);
        Assert.Contains($"{HelperType}::LoadRawImageData", change.After, StringComparison.Ordinal);
        Assert.Equal(10, change.InstructionsAfter);
        Assert.Contains(pass.Details, detail => detail.Contains(TestWorkspace.Sha256OfFile(helper), StringComparison.Ordinal));
        Assert.NotNull(report.Output);
        Assert.True(report.Output!.Verified);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));

        string outputPath = report.Output.AssemblyPath;
        IReadOnlyList<string> body = TestAssert.ReadMethodBody(outputPath, ManagerType, "LoadRawImageData", 2);
        Assert.Equal("ldarg.1", body[0]);
        Assert.Equal("ldloca V_0", body[1]);
        Assert.Equal("ldloca V_1", body[2]);
        Assert.StartsWith("call Microsoft.Xna.Framework.Color[] StardewMAPI.Nx.ModContent.ModContentImages::LoadRawImageData(", body[3], StringComparison.Ordinal);
        Assert.Contains("System.IO.FileInfo", body[3], StringComparison.Ordinal);
        Assert.Contains("System.Int32&", body[3], StringComparison.Ordinal);
        Assert.Equal("stloc V_2", body[4]);
        Assert.Equal("ldloc V_0", body[5]);
        Assert.Equal("ldloc V_1", body[6]);
        Assert.Equal("ldloc V_2", body[7]);
        Assert.StartsWith("newobj System.Void StardewModdingAPI.Framework.Content.RawTextureData::.ctor(", body[8], StringComparison.Ordinal);
        Assert.Contains("Microsoft.Xna.Framework.Color[]", body[8], StringComparison.Ordinal);
        Assert.Equal("ret", body[9]);
        Assert.Equal(10, body.Count);
        Assert.DoesNotContain(body, line => line.Contains("SkiaSharp", StringComparison.Ordinal));
        Assert.DoesNotContain(body, line => line.Contains("SKBitmap", StringComparison.Ordinal));

        using (AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(outputPath))
        {
            AssemblyNameReference reference = Assert.Single(assembly.MainModule.AssemblyReferences, candidate => candidate.Name == "StardewMAPI.Nx.ModContent");
            Assert.Equal(new Version(0, 1, 0, 0), reference.Version);
            Assert.True(reference.PublicKeyToken is null || reference.PublicKeyToken.Length == 0);
        }

        // Unrelated method untouched.
        using (PatchedAssembly patched = PatchedAssembly.Load(outputPath))
        {
            Assert.Equal(42, patched.InvokeStatic(ManagerType, "Ping"));

            string dataFile = workspace.CreateFile("data/hello.txt", "hello");
            object manager = patched.CreateInstance(ManagerType);
            object? raw = patched.Invoke(manager, "LoadForTest", new FileInfo(dataFile), false);
            Assert.NotNull(raw);
            Type rawType = raw!.GetType();
            Assert.Equal(5, (int)rawType.GetProperty("Width")!.GetValue(raw)!);
            Assert.Equal(3, (int)rawType.GetProperty("Height")!.GetValue(raw)!);
            Microsoft.Xna.Framework.Color[] pixels = (Microsoft.Xna.Framework.Color[])rawType.GetProperty("Data")!.GetValue(raw)!;
            Assert.Equal(15, pixels.Length);
            for (int i = 0; i < pixels.Length; i++)
            {
                Assert.Equal(new Microsoft.Xna.Framework.Color((byte)(5 + i), (byte)(i * 2), 7, 255), pixels[i]);
            }

            Assert.Equal(1, StardewMAPI.Nx.ModContent.ModContentImages.Calls);
        }
    }

    [Fact]
    public void Apply_UsingExplicitPassId_AppliesOnStardewModdingApiAssembly()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyStardewModdingApiFixtureToGameDirectory();
        string helper = workspace.CopyModContentImagesFixtureTo("helper/StardewMAPI.Nx.ModContent.dll");

        GamePatchReport report = GamePatcher.Apply(
            input,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { PassIds = [PassId], ModContentImagesPath = helper });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
    }

    [Fact]
    public void Apply_SecondTime_IsSkippedAndBitIdentical()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyStardewModdingApiFixtureToGameDirectory();
        string helper = workspace.CopyModContentImagesFixtureTo("helper/StardewMAPI.Nx.ModContent.dll");
        var options = new GamePatcherApplyOptions { ModContentImagesPath = helper };

        GamePatchReport first = GamePatcher.Apply(input, workspace.PathOf("out1"), options);
        Assert.Equal(GamePatchStatus.Applied, Assert.Single(first.Passes).Status);
        byte[] firstBytes = File.ReadAllBytes(first.Output!.AssemblyPath);

        GamePatchReport second = GamePatcher.Apply(first.Output.AssemblyPath, workspace.PathOf("out2"), options);

        Assert.Empty(second.Errors);
        GamePatchResult pass = Assert.Single(second.Passes);
        Assert.Equal(GamePatchStatus.Skipped, pass.Status);
        Assert.Contains("Already patched", pass.Reason, StringComparison.Ordinal);
        Assert.Empty(pass.Changes);
        Assert.True(second.Output!.Verified);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(firstBytes)), second.Output.Sha256);
        Assert.Equal(firstBytes, File.ReadAllBytes(second.Output.AssemblyPath));
    }

    [Fact]
    public void Apply_ExplicitPassWithoutOption_ReportsErrorAndWritesNothing()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyStardewModdingApiFixtureToGameDirectory();
        string outputDir = workspace.PathOf("out");

        GamePatchReport report = GamePatcher.Apply(input, outputDir, new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Contains(report.Errors, error => error.Contains("requires --mod-content-images", StringComparison.Ordinal));
        Assert.Empty(report.Passes);
        Assert.Null(report.Output);
        Assert.False(Directory.Exists(outputDir));
    }

    [Fact]
    public void Apply_DefaultOptionsWithoutOption_CopiesSmapiUnchangedWithNoPasses()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyStardewModdingApiFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"));

        Assert.Empty(report.Errors);
        Assert.Empty(report.Passes);
        Assert.NotNull(report.Output);
        Assert.True(report.Output!.Verified);
        Assert.Equal(inputHash, report.Output.Sha256);
    }

    [Fact]
    public void Apply_MissingHelperFile_ReportsErrorAndWritesNothing()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyStardewModdingApiFixtureToGameDirectory();
        string outputDir = workspace.PathOf("out");
        string missing = workspace.PathOf("nope/StardewMAPI.Nx.ModContent.dll");

        GamePatchReport report = GamePatcher.Apply(input, outputDir, new GamePatcherApplyOptions { ModContentImagesPath = missing });

        Assert.Contains(report.Errors, error => error.Contains("ModContentImages assembly not found", StringComparison.Ordinal));
        Assert.Null(report.Output);
        Assert.False(Directory.Exists(outputDir));
    }

    [Fact]
    public void Apply_WrongHelperAssembly_ReportsErrorAndWritesNothing()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyStardewModdingApiFixtureToGameDirectory();
        string outputDir = workspace.PathOf("out");
        string wrong = workspace.CreateFile("wrong/StardewMAPI.Nx.ModContent.dll", "not an assembly");

        GamePatchReport report = GamePatcher.Apply(input, outputDir, new GamePatcherApplyOptions { ModContentImagesPath = wrong });

        Assert.Contains(report.Errors, error => error.Contains("Failed to read ModContentImages assembly", StringComparison.Ordinal));
        Assert.Null(report.Output);
        Assert.False(Directory.Exists(outputDir));

        // A real assembly with the wrong name is also rejected.
        string wrongName = workspace.CopyFixtureToGameDirectory();
        string renamedDir = workspace.CreateDirectory("wrongName");
        string copied = Path.Combine(renamedDir, "StardewMAPI.Nx.ModContent.dll");
        File.Copy(wrongName, copied, overwrite: true);
        GamePatchReport report2 = GamePatcher.Apply(input, outputDir, new GamePatcherApplyOptions { ModContentImagesPath = copied });
        Assert.Contains(report2.Errors, error => error.Contains("contains assembly 'FixtureGame' but 'StardewMAPI.Nx.ModContent' was expected", StringComparison.Ordinal));
        Assert.Null(report2.Output);
        Assert.False(Directory.Exists(outputDir));
    }

    [Fact]
    public void Apply_HelperWithoutDecodeMethod_ReportsErrorAndWritesNothing()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyStardewModdingApiFixtureToGameDirectory();
        string outputDir = workspace.PathOf("out");
        string helper = workspace.CopyModContentImagesFixtureTo("helper/StardewMAPI.Nx.ModContent.dll");
        MutateAssembly(helper, module =>
        {
            TypeDefinition helperType = module.GetType(HelperType)!;
            MethodDefinition decode = helperType.Methods.Single(method => method.Name == "LoadRawImageData");
            decode.Name = "DecodeSomethingElse";
        });

        GamePatchReport report = GamePatcher.Apply(input, outputDir, new GamePatcherApplyOptions { ModContentImagesPath = helper });

        Assert.Contains(report.Errors, error => error.Contains("does not contain public static Microsoft.Xna.Framework.Color[]", StringComparison.Ordinal));
        Assert.Null(report.Output);
        Assert.False(Directory.Exists(outputDir));
    }

    [Fact]
    public void Apply_MissingTargetType_IsSkippedAndCopiesUnchanged()
    {
        using var workspace = new TestWorkspace();
        byte[] mutated = MutateBytes(workspace, TestWorkspace.StardewModdingApiFixtureAssemblyPath, module =>
        {
            module.GetType(ManagerType)!.Name = "ModContentManagerRenamed";
        });
        string input = workspace.CopyStardewModdingApiFixtureToGameDirectory(bytes: mutated);
        string helper = workspace.CopyModContentImagesFixtureTo("helper/StardewMAPI.Nx.ModContent.dll");

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { ModContentImagesPath = helper });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Skipped, pass.Status);
        Assert.Contains("Target type", pass.Reason, StringComparison.Ordinal);
        Assert.Equal(TestWorkspace.Sha256OfFile(input), report.Output!.Sha256);
    }

    [Fact]
    public void Apply_MissingTargetMethod_IsSkippedAndCopiesUnchanged()
    {
        using var workspace = new TestWorkspace();
        byte[] mutated = MutateBytes(workspace, TestWorkspace.StardewModdingApiFixtureAssemblyPath, module =>
        {
            TypeDefinition manager = module.GetType(ManagerType)!;
            manager.Methods.Single(method => method.Name == "LoadRawImageData").Name = "LoadRawImageDataOld";
        });
        string input = workspace.CopyStardewModdingApiFixtureToGameDirectory(bytes: mutated);
        string helper = workspace.CopyModContentImagesFixtureTo("helper/StardewMAPI.Nx.ModContent.dll");

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { ModContentImagesPath = helper });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Skipped, pass.Status);
        Assert.Contains("Target method", pass.Reason, StringComparison.Ordinal);
        Assert.Equal(TestWorkspace.Sha256OfFile(input), report.Output!.Sha256);
    }

    [Fact]
    public void Apply_UnknownDecodeShape_IsUnsupportedAndCopiesUnchanged()
    {
        using var workspace = new TestWorkspace();
        byte[] mutated = MutateBytes(workspace, TestWorkspace.StardewModdingApiFixtureAssemblyPath, module =>
        {
            TypeDefinition manager = module.GetType(ManagerType)!;
            MethodDefinition method = manager.Methods.Single(candidate => candidate.Name == "LoadRawImageData");
            Mono.Cecil.Cil.MethodBody body = method.Body;
            body.ExceptionHandlers.Clear();
            body.Variables.Clear();
            body.Instructions.Clear();
            body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
            body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        });
        string input = workspace.CopyStardewModdingApiFixtureToGameDirectory(bytes: mutated);
        string helper = workspace.CopyModContentImagesFixtureTo("helper/StardewMAPI.Nx.ModContent.dll");

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { ModContentImagesPath = helper });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("does not contain the expected SkiaSharp SkiaSharp.SKBitmap.Decode and SkiaSharp.SKPMColor.PreMultiply calls", pass.Reason, StringComparison.Ordinal);
        Assert.Equal(TestWorkspace.Sha256OfFile(input), report.Output!.Sha256);
    }

    [Fact]
    public void Scan_WithAndWithoutOption_SelectsPassOnlyWhenOptionSupplied()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyStardewModdingApiFixtureToGameDirectory();
        string helper = workspace.CopyModContentImagesFixtureTo("helper/StardewMAPI.Nx.ModContent.dll");

        GamePatchReport without = GamePatcher.Scan(input);
        Assert.Empty(without.Errors);
        Assert.Empty(without.Passes);

        GamePatchReport with = GamePatcher.Scan(input, new GamePatcherApplyOptions { ModContentImagesPath = helper });
        Assert.Empty(with.Errors);
        GamePatchResult pass = Assert.Single(with.Passes);
        Assert.Equal(PassId, pass.Id);
        Assert.Equal(GamePatchStatus.Available, pass.Status);
        Assert.NotEmpty(pass.Changes);
        Assert.Contains(pass.Changes, change => change.After.Contains($"{HelperType}::LoadRawImageData", StringComparison.Ordinal));
    }

    [Fact]
    public void ScanAssemblies_WithoutOption_DoesNotAddSmapiSlot()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyStardewModdingApiFixtureToGameDirectory();

        GamePatchSetReport report = GamePatcher.ScanAssemblies(workspace.PathOf("game"));

        Assert.Empty(report.Errors);
        Assert.Equal(["Stardew Valley", "Newtonsoft.Json", "xTile"], report.Assemblies.Select(entry => entry.TargetAssembly).ToArray());
    }

    [Fact]
    public void ApplyAssemblies_WithOption_PatchesSmapiSlotAndSkipsAbsentSmapiEntryWhenAbsent()
    {
        using var workspace = new TestWorkspace();
        string gameDir = workspace.PathOf("game");
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyStardewModdingApiFixtureToGameDirectory();
        string helper = workspace.CopyModContentImagesFixtureTo("helper/StardewMAPI.Nx.ModContent.dll");
        var options = new GamePatcherApplyOptions { ModContentImagesPath = helper };

        GamePatchSetReport report = GamePatcher.ApplyAssemblies(gameDir, workspace.PathOf("out"), options);

        Assert.Empty(report.Errors);
        Assert.Equal(["Stardew Valley", "Newtonsoft.Json", "StardewModdingAPI", "xTile"], report.Assemblies.Select(entry => entry.TargetAssembly).ToArray());
        GameAssemblyPatchReport smapi = report.Assemblies.Single(entry => entry.TargetAssembly == "StardewModdingAPI");
        Assert.True(smapi.Present);
        GamePatchResult pass = Assert.Single(smapi.Report.Passes);
        Assert.Equal(PassId, pass.Id);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.True(File.Exists(Path.Combine(workspace.PathOf("out"), "StardewModdingAPI.dll")));

        // ScanAssemblies with the option lists the SMAPI slot; without a SMAPI DLL present it is reported skipped, not an error.
        GamePatchSetReport scan = GamePatcher.ScanAssemblies(gameDir, options);
        Assert.Empty(scan.Errors);
        Assert.Equal(GamePatchStatus.Available, Assert.Single(scan.Assemblies.Single(entry => entry.TargetAssembly == "StardewModdingAPI").Report.Passes).Status);

        string mainOnlyDir = workspace.CreateDirectory("game-mainonly");
        File.Copy(Path.Combine(gameDir, "Stardew Valley.dll"), Path.Combine(mainOnlyDir, "Stardew Valley.dll"));
        GamePatchSetReport absentScan = GamePatcher.ScanAssemblies(mainOnlyDir, options);
        Assert.Empty(absentScan.Errors);
        GameAssemblyPatchReport absent = absentScan.Assemblies.Single(entry => entry.TargetAssembly == "StardewModdingAPI");
        Assert.False(absent.Present);
        Assert.Equal(GamePatchStatus.Skipped, Assert.Single(absent.Report.Passes).Status);
    }

    [Fact]
    public void ScanAssemblies_WithInvalidHelperOption_ReportsError()
    {
        using var workspace = new TestWorkspace();
        string gameDir = workspace.PathOf("game");
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");

        GamePatchSetReport report = GamePatcher.ScanAssemblies(gameDir, new GamePatcherApplyOptions { ModContentImagesPath = workspace.PathOf("missing.dll") });

        Assert.Contains(report.Errors, error => error.Contains("ModContentImages assembly not found", StringComparison.Ordinal));
        Assert.Empty(report.Assemblies);
    }

    private static byte[] MutateBytes(TestWorkspace workspace, string sourcePath, Action<ModuleDefinition> mutate)
    {
        string target = workspace.PathOf("mutated-" + Guid.NewGuid().ToString("N") + ".dll");
        File.Copy(sourcePath, target, overwrite: true);
        MutateAssembly(target, mutate);
        return File.ReadAllBytes(target);
    }

    private static void MutateAssembly(string path, Action<ModuleDefinition> mutate)
    {
        string temp = path + ".tmp";
        using (AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(path))
        {
            mutate(assembly.MainModule);
            assembly.Write(temp);
        }

        File.Move(temp, path, overwrite: true);
    }
}
