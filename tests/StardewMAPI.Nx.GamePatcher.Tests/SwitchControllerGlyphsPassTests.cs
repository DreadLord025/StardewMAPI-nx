using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class SwitchControllerGlyphsPassTests
{
    private static string CopyDirectFixture(TestWorkspace workspace)
    {
        string directory = workspace.PathOf("game");
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, "FixtureGlyphDirectRead.dll");
        File.WriteAllBytes(target, File.ReadAllBytes(TestWorkspace.GlyphDirectReadFixtureAssemblyPath));
        return target;
    }

    private static int Field(object rectangle, Type rectangleType, string name) =>
        (int)rectangleType.GetField(name)!.GetValue(rectangle)!;

    [Fact]
    public void Apply_DirectGlyphFixture_PatchesSourceRectAndDirectDraw_AndExecutes()
    {
        using var workspace = new TestWorkspace();
        string input = CopyDirectFixture(workspace);
        string outputDirectory = workspace.PathOf("out");

        GamePatchReport report = GamePatcher.Apply(
            input,
            outputDirectory,
            new GamePatcherApplyOptions { PassIds = ["switch-controller-glyphs"] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.Equal(2, pass.Changes.Count);
        Assert.Contains(pass.Changes, change => change.Method == "StardewValley.Utility::controllerMapSourceRect(Microsoft.Xna.Framework.Rectangle)");
        Assert.Contains(pass.Changes, change => change.Method == "StardewValley.Menus.TooManyFarmsMenu::draw()");
        Assert.NotNull(report.Output);
        Assert.True(report.Output!.Verified);

        IReadOnlyList<string> drawBody = TestAssert.ReadMethodBody(report.Output.AssemblyPath, "StardewValley.Menus.TooManyFarmsMenu", "draw", 0);
        Assert.Contains("ldc.i4 570", drawBody);
        Assert.Contains("ldc.i4 576", drawBody);
        Assert.Contains("add", drawBody);
        Assert.DoesNotContain("ldc.i4 542", drawBody);
        Assert.Contains(drawBody, line => line.Contains("Rectangle::.ctor", StringComparison.Ordinal));

        using (PatchedAssembly unpatched = PatchedAssembly.Load(input))
        {
            Type rectangleType = unpatched.Type("Microsoft.Xna.Framework.Rectangle");
            object menu = unpatched.CreateInstance("StardewValley.Menus.TooManyFarmsMenu");
            object source = unpatched.Invoke(menu, "draw")!;
            Assert.Equal(542, Field(source, rectangleType, "X"));
            Assert.Equal(260, Field(source, rectangleType, "Y"));
            Assert.Equal(26, Field(source, rectangleType, "Width"));
            Assert.Equal(26, Field(source, rectangleType, "Height"));
        }

        using (PatchedAssembly patched = PatchedAssembly.Load(report.Output.AssemblyPath))
        {
            Type rectangleType = patched.Type("Microsoft.Xna.Framework.Rectangle");
            object menu = patched.CreateInstance("StardewValley.Menus.TooManyFarmsMenu");
            object source = patched.Invoke(menu, "draw")!;
            Assert.Equal(570, Field(source, rectangleType, "X"));
            Assert.Equal(260 + 576, Field(source, rectangleType, "Y"));
            Assert.Equal(26, Field(source, rectangleType, "Width"));
            Assert.Equal(26, Field(source, rectangleType, "Height"));

            object bCell = patched.InvokeStatic(
                "StardewValley.Utility",
                "controllerMapSourceRect",
                Activator.CreateInstance(rectangleType, 569, 260, 28, 28)!)!;
            Assert.Equal(541, Field(bCell, rectangleType, "X"));
            Assert.Equal(836, Field(bCell, rectangleType, "Y"));
        }
    }

    [Fact]
    public void Apply_DirectGlyphFixture_SecondApplySkipsAndCopiesBitIdentically()
    {
        using var workspace = new TestWorkspace();
        string input = CopyDirectFixture(workspace);
        var options = new GamePatcherApplyOptions { PassIds = ["switch-controller-glyphs"] };

        GamePatchReport first = GamePatcher.Apply(input, workspace.PathOf("out1"), options);
        Assert.NotNull(first.Output);
        string output1 = first.Output!.AssemblyPath;

        GamePatchReport second = GamePatcher.Apply(output1, workspace.PathOf("out2"), options);
        Assert.Empty(second.Errors);
        GamePatchResult pass = Assert.Single(second.Passes);
        Assert.Equal(GamePatchStatus.Skipped, pass.Status);
        Assert.Empty(pass.Changes);
        Assert.NotNull(second.Output);
        Assert.Equal(TestWorkspace.Sha256OfFile(output1), TestWorkspace.Sha256OfFile(second.Output!.AssemblyPath));
    }

    [Fact]
    public void Apply_UnexpectedDirectGlyphShape_ReportsUnsupportedWithoutEditsOrOutput()
    {
        using var workspace = new TestWorkspace();
        string mutated = workspace.PathOf("game/FixtureGlyphDirectRead.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(mutated)!);
        using (AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(TestWorkspace.GlyphDirectReadFixtureAssemblyPath))
        {
            MethodDefinition draw = assembly.MainModule.GetType("StardewValley.Menus.TooManyFarmsMenu")!.Methods.Single(method => method.Name == "draw");
            Instruction xConstant = draw.Body.Instructions.Single(instruction =>
                instruction.OpCode.Code == Code.Ldc_I4 && instruction.Operand is int value && value == 542);
            xConstant.Operand = 999;
            assembly.Write(mutated);
        }

        string outputDirectory = workspace.PathOf("out");
        GamePatchReport report = GamePatcher.Apply(
            mutated,
            outputDirectory,
            new GamePatcherApplyOptions { PassIds = ["switch-controller-glyphs"] });

        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Empty(pass.Changes);
        Assert.Contains("unexpected controllerMaps glyph rectangle shape", pass.Reason);
        Assert.Empty(report.Errors);
        Assert.NotNull(report.Output);
        Assert.Equal(TestWorkspace.Sha256OfFile(mutated), TestWorkspace.Sha256OfFile(report.Output!.AssemblyPath));
    }
}
