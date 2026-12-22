using System.Globalization;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.GamePatcher;
using StardewMAPI.Nx.GamePatcher.Cli;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class FpsProfilePassTests
{
    private const string PassId = GamePatchCatalog.FpsProfileId;
    private const string HelperTypeName = "StardewMAPI.Nx.Diagnostics.FpsProfile";

    private static (int ExitCode, string StdOut, string StdErr) Run(params string[] args)
    {
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        int exitCode = CliApplication.Execute(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void Scan_DefaultPassSet_ExcludesFpsProfile_AndEachOptInOptionEnablesOnlyItsOwnPass()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        GamePatchReport without = GamePatcher.Scan(input);
        Assert.Empty(without.Errors);
        Assert.Equal(10, without.Passes.Count);
        Assert.DoesNotContain(without.Passes, pass => pass.Id == PassId);

        // The save-timing option must not pull in the fps-profile pass.
        GamePatchReport withTiming = GamePatcher.Scan(input, new GamePatcherApplyOptions { SaveTiming = true });
        Assert.Empty(withTiming.Errors);
        Assert.Equal(11, withTiming.Passes.Count);
        Assert.DoesNotContain(withTiming.Passes, pass => pass.Id == PassId);

        // The fps-profile option selects only the fps-profile pass; the small fixture has no game loop methods,
        // so the pass reports Unsupported (its targets are validated before any edit).
        GamePatchReport withProfile = GamePatcher.Scan(input, new GamePatcherApplyOptions { FpsProfile = true });
        Assert.Empty(withProfile.Errors);
        Assert.Equal(11, withProfile.Passes.Count);
        Assert.DoesNotContain(withProfile.Passes, pass => pass.Id == GamePatchCatalog.SaveTimingId);
        GamePatchResult profile = TestAssert.Pass(withProfile, PassId);
        Assert.Equal(GamePatchStatus.Unsupported, profile.Status);
        Assert.Contains("refusing to patch", profile.Reason, StringComparison.Ordinal);

        GamePatchReport withBoth = GamePatcher.Scan(input, new GamePatcherApplyOptions { SaveTiming = true, FpsProfile = true });
        Assert.Empty(withBoth.Errors);
        Assert.Equal(12, withBoth.Passes.Count);
        Assert.Contains(withBoth.Passes, pass => pass.Id == GamePatchCatalog.SaveTimingId);
        Assert.Contains(withBoth.Passes, pass => pass.Id == PassId);
    }

    [Fact]
    public void Apply_ExplicitFpsProfileOnFixtureWithoutTargets_FailsCleanlyWithoutWritingBrokenOutput()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        GamePatchResult pass = TestAssert.Pass(report, PassId);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Empty(pass.Changes);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
    }

    [Fact]
    public void Cli_HelpAndUsage_MentionFpsProfile()
    {
        (int exitCode, string stdout, string stderr) = Run("--help");
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("--fps-profile", stdout, StringComparison.Ordinal);
        Assert.Contains("fps-profile: frames=", stdout, StringComparison.Ordinal);

        (int listExit, string listOut, _) = Run("list");
        Assert.Equal(0, listExit);
        Assert.Contains(PassId, listOut, StringComparison.Ordinal);
        Assert.Contains("per-frame CPU section timings", listOut, StringComparison.Ordinal);
    }

    [Fact]
    public void Definition_IsLowRiskOptIn_WithDocumentedLabels()
    {
        GamePatchDefinition definition = GamePatcher.Passes.Single(pass => pass.Id == PassId);
        Assert.Equal(GamePatchRisk.Low, definition.Risk);
        Assert.Null(definition.TargetAssembly);
        Assert.Contains("fps-profile: frames=", definition.Description, StringComparison.Ordinal);
        Assert.Contains("Opt-in", definition.Notes, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_OnSyntheticGameLoop_AddsHelperAndBalancedBeginEndCalls()
    {
        using var workspace = new TestWorkspace();
        string gameDir = workspace.PathOf("game");
        Directory.CreateDirectory(gameDir);
        string dllPath = Path.Combine(gameDir, "Stardew Valley.dll");
        SyntheticGameLoopFixture.Build(dllPath);

        GamePatchReport report = GamePatcher.Apply(dllPath, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(report.Errors);
        GamePatchResult pass = TestAssert.Pass(report, PassId);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.Equal(15, pass.Changes.Count);
        Assert.Contains(pass.Details, d => d.Contains("fps-profile: frames=", StringComparison.Ordinal));

        using ModuleDefinition output = ModuleDefinition.ReadModule(report.Output!.AssemblyPath);
        TypeDefinition helper = output.GetType(HelperTypeName) ?? throw new InvalidOperationException("helper type missing");
        Assert.NotNull(helper.Methods.SingleOrDefault(m => m.Name == "Begin" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == "System.Int32"));
        Assert.NotNull(helper.Methods.SingleOrDefault(m => m.Name == "End" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == "System.Int32"));
        Assert.NotNull(helper.Methods.SingleOrDefault(m => m.Name == "Frame" && m.Parameters.Count == 0));
        Assert.NotNull(helper.Methods.SingleOrDefault(m => m.Name == "Print" && m.Parameters.Count == 1));
        Assert.NotNull(helper.Methods.SingleOrDefault(m => m.Name == "Init" && m.Parameters.Count == 0));
        Assert.NotNull(helper.Methods.SingleOrDefault(m => m.Name == "Scale" && m.Parameters.Count == 2));

        var methodsByDisplayName = output.GetTypes()
            .SelectMany(type => type.Methods.Select(method => (Name: $"{type.FullName}::{method.Name}({string.Join(", ", method.Parameters.Select(p => p.ParameterType.FullName))})", Method: method)))
            .ToDictionary(pair => pair.Name, pair => pair.Method, StringComparer.Ordinal);

        foreach (GamePatchChange change in pass.Changes)
        {
            MethodDefinition method = methodsByDisplayName[change.Method];
            List<int> begins = CallSlots(method, "Begin");
            List<int> ends = CallSlots(method, "End");
            Assert.Single(begins);
            Assert.NotEmpty(ends);
            Assert.All(ends, slot => Assert.Equal(begins[0], slot));

            // Begin(id) is inserted at the very entry of the method.
            Assert.Equal(Code.Ldc_I4, method.Body.Instructions[0].OpCode.Code);
            Assert.Equal(Code.Call, method.Body.Instructions[1].OpCode.Code);

            // Every ret is immediately preceded by End(id) (and Game1.Draw by Frame() before it).
            foreach (Instruction ret in method.Body.Instructions.Where(static i => i.OpCode.Code == Code.Ret))
            {
                int index = method.Body.Instructions.IndexOf(ret);
                bool isDraw = change.Method.EndsWith("::Draw(Microsoft.Xna.Framework.GameTime)", StringComparison.Ordinal);
                int endCallIndex = index - (isDraw ? 2 : 1);
                Assert.True(endCallIndex >= 2);
                Assert.Equal(OpCodes.Call, method.Body.Instructions[endCallIndex].OpCode);
                Assert.Equal("End", ((MethodReference)method.Body.Instructions[endCallIndex].Operand).Name);
            }
        }

        // Game1.Draw carries the Frame() call right after End(draw) and before the ret; the other methods do not.
        MethodDefinition draw = methodsByDisplayName["StardewValley.Game1::Draw(Microsoft.Xna.Framework.GameTime)"];
        Assert.Contains(draw.Body.Instructions, i => i.OpCode.Code == Code.Call && i.Operand is MethodReference m && m.DeclaringType.FullName == HelperTypeName && m.Name == "Frame");
        MethodDefinition update = methodsByDisplayName["StardewValley.Game1::Update(Microsoft.Xna.Framework.GameTime)"];
        Assert.DoesNotContain(update.Body.Instructions, i => i.OpCode.Code == Code.Call && i.Operand is MethodReference m && m.DeclaringType.FullName == HelperTypeName && m.Name == "Frame");
    }

    [Fact]
    public void Apply_OnSyntheticGameLoop_HelperExecutesAndPrintsProfileLine()
    {
        using var workspace = new TestWorkspace();
        string gameDir = workspace.PathOf("game");
        Directory.CreateDirectory(gameDir);
        string dllPath = Path.Combine(gameDir, "Stardew Valley.dll");
        SyntheticGameLoopFixture.Build(dllPath);

        GamePatchReport report = GamePatcher.Apply(dllPath, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(report.Errors);
        Assert.Equal(GamePatchStatus.Applied, TestAssert.Pass(report, PassId).Status);

        // Execute the generated helper IL in this process: load the patched assembly, call Begin/End/Frame for
        // slightly more than one second, and check the printed 'fps-profile:' line.
        System.Reflection.Assembly patched = System.Reflection.Assembly.LoadFrom(report.Output!.AssemblyPath);
        Type helper = patched.GetType(HelperTypeName) ?? throw new InvalidOperationException("helper type missing");
        System.Reflection.MethodInfo begin = helper.GetMethod("Begin")!;
        System.Reflection.MethodInfo end = helper.GetMethod("End")!;
        System.Reflection.MethodInfo frame = helper.GetMethod("Frame")!;

        TextWriter originalOut = Console.Out;
        using var capture = new StringWriter(CultureInfo.InvariantCulture);
        try
        {
            Console.SetOut(capture);
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            int iterations = 0;
            while (stopwatch.ElapsedMilliseconds < 1300)
            {
                begin.Invoke(null, [0]);
                Thread.SpinWait(100);
                end.Invoke(null, [0]);
                begin.Invoke(null, [1]);
                Thread.SpinWait(100);
                end.Invoke(null, [1]);
                frame.Invoke(null, null);
                iterations++;
                Thread.Sleep(0); // plenty of iterations even on a loaded machine; Frame() prints after 1 s
            }

            Assert.True(iterations > 20);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        string output = capture.ToString();
        int lineStart = output.IndexOf("fps-profile: frames=", StringComparison.Ordinal);
        Assert.True(lineStart >= 0, "expected a 'fps-profile: frames=' line in: " + output);
        string line = output[lineStart..].Split('\n')[0].Trim();
        Assert.Contains(" avg=", line, StringComparison.Ordinal);
        Assert.Contains("us update=", line, StringComparison.Ordinal);
        Assert.Contains("us draw=", line, StringComparison.Ordinal);
        Assert.Contains("us world=", line, StringComparison.Ordinal);
        Assert.Contains("us lighting=", line, StringComparison.Ordinal);
        Assert.Contains("us loc.draw=", line, StringComparison.Ordinal);
        Assert.Contains("us loc.upd2=", line, StringComparison.Ordinal);
        Assert.Contains(" gc=", line, StringComparison.Ordinal);
        Assert.Contains(" heapDelta=", line, StringComparison.Ordinal);
        Assert.EndsWith("kB", line, StringComparison.Ordinal);
        Assert.Matches(@"fps-profile: frames=\d+ avg=\d+us update=\d+us draw=\d+us world=\d+us lighting=\d+us lightmap=\d+us weather=\d+us hud=\d+us upd\.loc=\d+us loc\.draw=\d+us loc\.water=\d+us loc\.floor=\d+us loc\.above=\d+us loc\.front=\d+us loc\.upd=\d+us loc\.upd2=\d+us gc=\d+/\d+/\d+ heapDelta=-?\d+kB", line);
    }

    private static List<int> CallSlots(MethodDefinition method, string name)
    {
        var slots = new List<int>();
        for (int i = 1; i < method.Body.Instructions.Count; i++)
        {
            Instruction call = method.Body.Instructions[i];
            if (call.OpCode.Code == Code.Call
                && call.Operand is MethodReference m
                && m.DeclaringType.FullName == HelperTypeName
                && m.Name == name
                && method.Body.Instructions[i - 1].OpCode.Code == Code.Ldc_I4)
            {
                slots.Add((int)method.Body.Instructions[i - 1].Operand);
            }
        }

        return slots;
    }

    /// <summary>
    /// Builds a minimal synthetic "Stardew Valley.dll" containing the Game1/GameLocation methods the fps-profile pass
    /// instruments (with stub GameTime / RenderTarget2D / SpriteBatch parameter types) plus the BCL member references
    /// the helper scans for (Stopwatch, GC, Console, String.Concat, Int64.ToString).
    /// </summary>
    private static class SyntheticGameLoopFixture
    {
        public static void Build(string path)
        {
            using ModuleDefinition module = ModuleDefinition.CreateModule("Stardew Valley", ModuleKind.Dll);

            TypeDefinition gameTime = AddType(module, "Microsoft.Xna.Framework", "GameTime");
            TypeDefinition renderTarget = AddType(module, "Microsoft.Xna.Framework.Graphics", "RenderTarget2D");
            TypeDefinition spriteBatch = AddType(module, "Microsoft.Xna.Framework.Graphics", "SpriteBatch");

            TypeDefinition game1 = AddType(module, "StardewValley", "Game1");
            TypeDefinition location = AddType(module, "StardewValley", "GameLocation");

            AddBody(module, game1, "Update", [gameTime]);
            AddBody(module, game1, "Draw", [gameTime]);
            AddBody(module, game1, "DrawWorld", [gameTime, renderTarget]);
            AddBody(module, game1, "DrawLighting", [gameTime, renderTarget]);
            AddBody(module, game1, "DrawLightmapOnScreen", [gameTime, renderTarget]);
            AddBody(module, game1, "drawWeather", [gameTime, renderTarget]);
            AddBody(module, game1, "drawHUD", []);
            AddBody(module, game1, "UpdateLocations", [gameTime]);

            AddBody(module, location, "draw", [spriteBatch]);
            AddBody(module, location, "drawWater", [spriteBatch]);
            AddBody(module, location, "drawFloorDecorations", [spriteBatch]);
            AddBody(module, location, "drawAboveFrontLayer", [spriteBatch]);
            AddBody(module, location, "drawAboveAlwaysFrontLayer", [spriteBatch]);
            AddBody(module, location, "UpdateWhenCurrentLocation", [gameTime]);
            AddBody(module, location, "updateEvenIfFarmerIsntHere", [gameTime, module.TypeSystem.Boolean]);

            // A type whose body references the BCL members the pass looks up by name (the pass scans method refs).
            TypeDefinition library = AddType(module, "Fixture", "BclRefs");
            var touch = new MethodDefinition("Touch", MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
            touch.Body = new MethodBody(touch) { InitLocals = true, MaxStackSize = 4 };
            var local = new VariableDefinition(module.TypeSystem.Int64);
            touch.Body.Variables.Add(local);
            ILProcessor il = touch.Body.GetILProcessor();
            il.Emit(OpCodes.Call, module.ImportReference(typeof(System.Diagnostics.Stopwatch).GetMethod(nameof(System.Diagnostics.Stopwatch.GetTimestamp))!));
            il.Emit(OpCodes.Stloc, local);
            il.Emit(OpCodes.Ldloca, local);
            il.Emit(OpCodes.Call, module.ImportReference(typeof(long).GetMethod(nameof(long.ToString), Type.EmptyTypes)!));
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Ldsfld, module.ImportReference(typeof(System.Diagnostics.Stopwatch).GetField(nameof(System.Diagnostics.Stopwatch.Frequency))!));
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, module.ImportReference(typeof(GC).GetMethod(nameof(GC.CollectionCount), [typeof(int)])!));
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, module.ImportReference(typeof(GC).GetMethod(nameof(GC.GetTotalMemory), [typeof(bool)])!));
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Ldstr, "a");
            il.Emit(OpCodes.Ldstr, "b");
            il.Emit(OpCodes.Call, module.ImportReference(typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string)])!));
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Ldstr, "c");
            il.Emit(OpCodes.Call, module.ImportReference(typeof(Console).GetMethod(nameof(Console.WriteLine), [typeof(string)])!));
            il.Emit(OpCodes.Ret);
            library.Methods.Add(touch);

            module.Write(path);
        }

        private static TypeDefinition AddType(ModuleDefinition module, string ns, string name)
        {
            var type = new TypeDefinition(ns, name, TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit, module.TypeSystem.Object);
            module.Types.Add(type);
            return type;
        }

        private static void AddBody(ModuleDefinition module, TypeDefinition type, string name, TypeReference[] parameters)
        {
            var method = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
            foreach (TypeReference parameter in parameters)
            {
                method.Parameters.Add(new ParameterDefinition("p" + method.Parameters.Count, ParameterAttributes.None, parameter));
            }

            method.Body = new MethodBody(method);
            ILProcessor il = method.Body.GetILProcessor();
            il.Emit(OpCodes.Nop);
            il.Emit(OpCodes.Ret);
            type.Methods.Add(method);
        }
    }
}
