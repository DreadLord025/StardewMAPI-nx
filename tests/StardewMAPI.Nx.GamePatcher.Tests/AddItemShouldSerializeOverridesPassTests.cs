using System.Reflection;
using Mono.Cecil;
using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class AddItemShouldSerializeOverridesPassTests
{
    private const string PassId = GamePatchCatalog.AddItemShouldSerializeOverridesId;

    [Fact]
    public void Apply_AddsOverridesOnlyToConcreteItemTypesThatLackThem()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.Equal(2, pass.Changes.Count);
        Assert.Equal(
            ["StardewValley.FixtureAxe::ShouldSerializeparentSheetIndex()", "StardewValley.FixtureObject::ShouldSerializeparentSheetIndex()"],
            pass.Changes.Select(change => change.Method).ToArray());
        Assert.All(pass.Changes, change =>
        {
            Assert.Equal(0, change.MetadataToken);
            Assert.Equal(0, change.InstructionsBefore);
            Assert.Equal(3, change.InstructionsAfter);
            Assert.Equal(3, change.InstructionsChanged);
            Assert.Equal("(method not present)", change.Before);
            Assert.Equal("3 instr: ldarg.0; call StardewValley.Item::ShouldSerializeparentSheetIndex(); ret", change.After);
            Assert.Equal(string.Empty, change.BeforeHash);
            Assert.NotEmpty(change.AfterHash);
            Assert.Contains("StardewValley.Item.ShouldSerializeparentSheetIndex()", change.Edit, StringComparison.Ordinal);
        });
        Assert.Contains(pass.Details, detail => detail.Contains("2 concrete", StringComparison.Ordinal) && detail.Contains("FixtureSpecialItem", StringComparison.Ordinal));
        Assert.NotNull(report.Output);
        Assert.True(report.Output!.Verified);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));

        string outputPath = report.Output.AssemblyPath;
        string[] expectedBody = ["ldarg.0", "call System.Boolean StardewValley.Item::ShouldSerializeparentSheetIndex()", "ret"];
        Assert.Equal(expectedBody, TestAssert.ReadMethodBody(outputPath, "StardewValley.FixtureObject", "ShouldSerializeparentSheetIndex", 0).ToArray());
        Assert.Equal(expectedBody, TestAssert.ReadMethodBody(outputPath, "StardewValley.FixtureAxe", "ShouldSerializeparentSheetIndex", 0).ToArray());
        Assert.Equal(["ldc.i4.1", "ret"], TestAssert.ReadMethodBody(outputPath, "StardewValley.FixtureSpecialItem", "ShouldSerializeparentSheetIndex", 0).ToArray());

        using (AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(outputPath))
        {
            TypeDefinition item = assembly.MainModule.GetType("StardewValley.Item");
            Assert.Single(item.Methods, method => method.Name == "ShouldSerializeparentSheetIndex");
            Assert.DoesNotContain(assembly.MainModule.GetType("StardewValley.FixtureTool").Methods, method => method.Name == "ShouldSerializeparentSheetIndex");
            foreach (string typeName in new[] { "StardewValley.FixtureObject", "StardewValley.FixtureAxe" })
            {
                MethodDefinition added = Assert.Single(assembly.MainModule.GetType(typeName).Methods, method => method.Name == "ShouldSerializeparentSheetIndex");
                Assert.True(added.IsPublic);
                Assert.True(added.IsVirtual);
                Assert.False(added.IsNewSlot);
                Assert.False(added.IsStatic);
                Assert.False(added.IsFinal);
                Assert.Equal("System.Boolean", added.ReturnType.FullName);
                Assert.Empty(added.Parameters);
            }
        }
    }

    [Fact]
    public void Apply_PatchedOverridesResolveViaDeclaredOnlyLookupAndForwardToItem()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(report.Errors);

        using PatchedAssembly patched = PatchedAssembly.Load(report.Output!.AssemblyPath);
        foreach (string typeName in new[] { "StardewValley.FixtureObject", "StardewValley.FixtureAxe" })
        {
            Type type = patched.Type(typeName);
            MethodInfo? declared = type.GetMethod(
                "ShouldSerializeparentSheetIndex",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
            Assert.NotNull(declared);
            object instance = patched.CreateInstance(typeName);
            FieldInfo field = type.GetField("parentSheetIndex")!;
            field.SetValue(instance, -1);
            Assert.False((bool)declared!.Invoke(instance, Array.Empty<object>())!);
            field.SetValue(instance, 42);
            Assert.True((bool)declared.Invoke(instance, Array.Empty<object>())!);
        }
    }

    [Fact]
    public void Apply_Twice_SecondRunSkipsPassAndCopiesPatchedAssemblyBitIdentically()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        var options = new GamePatcherApplyOptions { PassIds = [PassId] };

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
    public void Scan_ReportsPassAvailableWithPlannedOverrides()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        GamePatchReport report = GamePatcher.Scan(input);

        Assert.Empty(report.Errors);
        GamePatchResult pass = TestAssert.Pass(report, PassId);
        Assert.Equal(GamePatchStatus.Available, pass.Status);
        Assert.Equal(2, pass.Changes.Count);
    }

    [Fact]
    public void Apply_ItemWithoutShouldSerializeMethod_ReportsSkippedAndCopiesInputBitIdentically()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        Mutate(input, assembly =>
        {
            TypeDefinition item = assembly.MainModule.GetType("StardewValley.Item");
            MethodDefinition method = item.Methods.Single(candidate => candidate.Name == "ShouldSerializeparentSheetIndex");
            item.Methods.Remove(method);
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
    public void Apply_NonVirtualBaseShouldSerializeMethod_ReportsUnsupportedAndCopiesInputBitIdentically()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        Mutate(input, assembly =>
        {
            TypeDefinition item = assembly.MainModule.GetType("StardewValley.Item");
            MethodDefinition method = item.Methods.Single(candidate => candidate.Name == "ShouldSerializeparentSheetIndex");
            method.Attributes &= ~Mono.Cecil.MethodAttributes.Virtual;
        });
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("unexpected signature", pass.Reason, StringComparison.Ordinal);
        Assert.Empty(pass.Changes);
        Assert.Equal(inputHash, report.Output!.Sha256);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(report.Output.AssemblyPath));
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
