using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class LoadingScreenPassTests
{
    private const string PassId = GamePatchCatalog.LoadingScreenId;
    private const string HelperTypeName = "StardewMAPI.Nx.ModContent.LoadingScreen";

    [Fact]
    public void Apply_LoadingScreenPass_InjectsShowAndHideAtEntry_AndSecondApplyIsSkipped()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        var options = new GamePatcherApplyOptions { PassIds = [PassId] };

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out1"), options);

        Assert.Empty(report.Errors);
        GamePatchResult pass = TestAssert.Pass(report, PassId);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.Equal(4, pass.Changes.Count);
        Assert.Contains(pass.Changes, change => change.Method == "StardewValley.Game1::LoadContent()");
        Assert.Contains(pass.Changes, change => change.Method == "StardewValley.Game1::loadForNewGame(System.Boolean)");
        Assert.Contains(pass.Changes, change => change.Method == "StardewValley.Game1::Draw(Microsoft.Xna.Framework.GameTime)");
        Assert.Equal(2, pass.Changes.Count(change => change.Method == "StardewValley.Game1::Draw(Microsoft.Xna.Framework.GameTime)"));
        Assert.NotNull(report.Output);
        Assert.True(report.Output!.Verified);
        string outputPath = report.Output.AssemblyPath;

        using (AssemblyDefinition output = AssemblyDefinition.ReadAssembly(outputPath, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true }))
        {
            TypeDefinition game1 = output.MainModule.GetType("StardewValley.Game1")!;
            AssertShowAtEntry(game1, "LoadContent", 0, "LOADING STARDEW VALLEY");
            AssertShowAtEntry(game1, "loadForNewGame", 1, "LOADING FARM");
            AssertHideAtEntry(game1, "Draw", 1);
        }

        GamePatchReport second = GamePatcher.Apply(outputPath, workspace.PathOf("out2"), options);

        Assert.Empty(second.Errors);
        GamePatchResult secondPass = TestAssert.Pass(second, PassId);
        Assert.Equal(GamePatchStatus.Skipped, secondPass.Status);
        Assert.Empty(secondPass.Changes);
        Assert.Equal(TestWorkspace.Sha256OfFile(outputPath), TestWorkspace.Sha256OfFile(second.Output!.AssemblyPath));
    }

    private static void AssertShowAtEntry(TypeDefinition game1, string methodName, int parameterCount, string expectedTitle)
    {
        MethodDefinition method = game1.Methods.Single(candidate =>
            candidate.Name == methodName && !candidate.IsStatic && candidate.Parameters.Count == parameterCount);
        IList<Instruction> body = method.Body.Instructions;
        Assert.True(body.Count >= 6);

        Assert.Equal(Code.Ldsfld, body[0].OpCode.Code);
        Assert.Equal("graphics", Assert.IsAssignableFrom<FieldReference>(body[0].Operand).Name);
        Assert.Equal(Code.Callvirt, body[1].OpCode.Code);
        Assert.Equal("get_GraphicsDevice", Assert.IsType<MethodReference>(body[1].Operand).Name);
        Assert.Equal(Code.Ldstr, body[2].OpCode.Code);
        Assert.Equal(expectedTitle, body[2].Operand);
        Assert.Equal(Code.Ldstr, body[3].OpCode.Code);
        Assert.Equal(Code.Call, body[4].OpCode.Code);

        var show = Assert.IsType<MethodReference>(body[4].Operand);
        Assert.Equal(HelperTypeName, show.DeclaringType.FullName);
        Assert.Equal("Show", show.Name);
        Assert.False(show.HasThis);
        Assert.Equal(
            ["Microsoft.Xna.Framework.Graphics.GraphicsDevice", "System.String", "System.String"],
            show.Parameters.Select(parameter => parameter.ParameterType.FullName));
        Assert.Equal(Code.Ret, body[body.Count - 1].OpCode.Code);
    }

    private static void AssertHideAtEntry(TypeDefinition game1, string methodName, int parameterCount)
    {
        MethodDefinition method = game1.Methods.Single(candidate =>
            candidate.Name == methodName && !candidate.IsStatic && candidate.Parameters.Count == parameterCount);
        IList<Instruction> body = method.Body.Instructions;
        Assert.Equal(5, body.Count);
        Assert.Equal(Code.Call, body[0].OpCode.Code);

        var hide = Assert.IsType<MethodReference>(body[0].Operand);
        Assert.Equal(HelperTypeName, hide.DeclaringType.FullName);
        Assert.Equal("Hide", hide.Name);
        Assert.False(hide.HasThis);
        Assert.Empty(hide.Parameters);

        // End-of-Draw overlays the toast queue: LoadingScreen.DrawOverlay(Game1.graphics.GraphicsDevice) right before ret.
        Assert.Equal(Code.Ldsfld, body[1].OpCode.Code);
        Assert.Equal("graphics", Assert.IsAssignableFrom<FieldReference>(body[1].Operand).Name);
        Assert.Equal(Code.Callvirt, body[2].OpCode.Code);
        Assert.Equal("get_GraphicsDevice", Assert.IsType<MethodReference>(body[2].Operand).Name);
        Assert.Equal(Code.Call, body[3].OpCode.Code);
        var overlay = Assert.IsType<MethodReference>(body[3].Operand);
        Assert.Equal(HelperTypeName, overlay.DeclaringType.FullName);
        Assert.Equal("DrawOverlay", overlay.Name);
        Assert.False(overlay.HasThis);
        Assert.Equal(
            ["Microsoft.Xna.Framework.Graphics.GraphicsDevice"],
            overlay.Parameters.Select(parameter => parameter.ParameterType.FullName));
        Assert.Equal(Code.Ret, body[4].OpCode.Code);
    }

    [Theory]
    [InlineData("Draw")]
    [InlineData("loadForNewGame")]
    public void Apply_LoadingScreenPass_MissingRequiredMethod_ReportsUnsupportedWithoutEdits(string missingMethod)
    {
        using var workspace = new TestWorkspace();
        byte[] mutated = MutateFixture(assembly =>
        {
            TypeDefinition game1 = assembly.MainModule.GetType("StardewValley.Game1")!;
            MethodDefinition method = game1.Methods.Single(candidate => candidate.Name == missingMethod && !candidate.IsStatic);
            game1.Methods.Remove(method);
        });
        string input = workspace.CopyFixtureToGameDirectory(bytes: mutated);
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = TestAssert.Pass(report, PassId);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Empty(pass.Changes);
        Assert.Contains("refusing to patch", pass.Reason, StringComparison.Ordinal);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
    }

    [Fact]
    public void Apply_LoadingScreenPass_AlreadyHasShowCallsButNoDrawHooks_StillPatchesDraw()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        var options = new GamePatcherApplyOptions { PassIds = [PassId] };

        GamePatchReport first = GamePatcher.Apply(input, workspace.PathOf("out1"), options);
        GamePatchResult firstPass = TestAssert.Pass(first, PassId);
        Assert.Equal(GamePatchStatus.Applied, firstPass.Status);

        // Simulate an older/partial build where Show is present in both load methods but Draw was never patched.
        string partiallyPatched = first.Output!.AssemblyPath;
        RewriteAssembly(partiallyPatched, assembly =>
        {
            TypeDefinition game1 = assembly.MainModule.GetType("StardewValley.Game1")!;
            MethodDefinition draw = game1.Methods.Single(candidate => candidate.Name == "Draw" && candidate.Parameters.Count == 1);
            draw.Body.ExceptionHandlers.Clear();
            draw.Body.Variables.Clear();
            draw.Body.Instructions.Clear();
            draw.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            draw.Body.MaxStackSize = 8;
            draw.Body.InitLocals = false;
        });

        GamePatchReport second = GamePatcher.Apply(partiallyPatched, workspace.PathOf("out2"), options);

        Assert.Empty(second.Errors);
        GamePatchResult secondPass = TestAssert.Pass(second, PassId);
        Assert.Equal(GamePatchStatus.Applied, secondPass.Status);
        Assert.Equal(2, secondPass.Changes.Count);
        Assert.All(secondPass.Changes, change => Assert.Equal("StardewValley.Game1::Draw(Microsoft.Xna.Framework.GameTime)", change.Method));
        Assert.True(second.Output!.Verified);

        using AssemblyDefinition output = AssemblyDefinition.ReadAssembly(second.Output.AssemblyPath, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true });
        TypeDefinition patchedGame1 = output.MainModule.GetType("StardewValley.Game1")!;
        AssertHideAtEntry(patchedGame1, "Draw", 1);
    }

    [Fact]
    public void Apply_LoadingScreenPass_RetargetsBranchesThatTargetTheFinalReturn()
    {
        using var workspace = new TestWorkspace();
        byte[] mutated = MutateFixture(assembly =>
        {
            TypeDefinition game1 = assembly.MainModule.GetType("StardewValley.Game1")!;
            MethodDefinition draw = game1.Methods.Single(candidate => candidate.Name == "Draw" && candidate.Parameters.Count == 1);
            Instruction ret = draw.Body.Instructions.Last(instruction => instruction.OpCode.Code == Code.Ret);
            draw.Body.Instructions.Insert(0, Instruction.Create(OpCodes.Ldc_I4_0));
            draw.Body.Instructions.Insert(1, Instruction.Create(OpCodes.Brtrue, ret));
            draw.Body.MaxStackSize = Math.Max(draw.Body.MaxStackSize, 1);
        });
        string input = workspace.CopyFixtureToGameDirectory(bytes: mutated);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = TestAssert.Pass(report, PassId);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.True(report.Output!.Verified);

        using AssemblyDefinition output = AssemblyDefinition.ReadAssembly(report.Output.AssemblyPath, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true });
        TypeDefinition game1 = output.MainModule.GetType("StardewValley.Game1")!;
        MethodDefinition draw = game1.Methods.Single(candidate => candidate.Name == "Draw" && candidate.Parameters.Count == 1);
        IList<Instruction> body = draw.Body.Instructions;
        int overlayCallIndex = body.ToList().FindIndex(instruction => instruction.OpCode.Code == Code.Call && instruction.Operand is MethodReference reference && reference.Name == "DrawOverlay");
        Assert.True(overlayCallIndex >= 0);
        Instruction overlayFirst = body[overlayCallIndex - 2];
        Assert.Equal(Code.Ldsfld, overlayFirst.OpCode.Code);

        Instruction branch = body.Single(instruction => instruction.OpCode.Code == Code.Brtrue);
        Assert.Same(overlayFirst, branch.Operand);
    }

    private static byte[] MutateFixture(Action<AssemblyDefinition> mutate)
    {
        using var input = new MemoryStream(File.ReadAllBytes(TestWorkspace.FixtureAssemblyPath), writable: false);
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(input, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true });
        mutate(assembly);
        using var output = new MemoryStream();
        assembly.Write(output);
        return output.ToArray();
    }

    private static void RewriteAssembly(string path, Action<AssemblyDefinition> mutate)
    {
        byte[] mutated = MutateFromPath(path, mutate);
        File.WriteAllBytes(path, mutated);
    }

    private static byte[] MutateFromPath(string path, Action<AssemblyDefinition> mutate)
    {
        using var input = new MemoryStream(File.ReadAllBytes(path), writable: false);
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(input, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true });
        mutate(assembly);
        using var output = new MemoryStream();
        assembly.Write(output);
        return output.ToArray();
    }
}
