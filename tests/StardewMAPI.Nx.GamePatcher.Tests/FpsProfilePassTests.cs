using System.Globalization;
using System.Text.RegularExpressions;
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
        Assert.Equal(12, without.Passes.Count);
        Assert.DoesNotContain(without.Passes, pass => pass.Id == PassId);

        // The save-timing option must not pull in the fps-profile pass.
        GamePatchReport withTiming = GamePatcher.Scan(input, new GamePatcherApplyOptions { SaveTiming = true });
        Assert.Empty(withTiming.Errors);
        Assert.Equal(13, withTiming.Passes.Count);
        Assert.DoesNotContain(withTiming.Passes, pass => pass.Id == PassId);

        // The fps-profile option selects only the fps-profile pass; the small fixture has no game loop methods,
        // so the pass reports Unsupported (its targets are validated before any edit).
        GamePatchReport withProfile = GamePatcher.Scan(input, new GamePatcherApplyOptions { FpsProfile = true });
        Assert.Empty(withProfile.Errors);
        Assert.Equal(13, withProfile.Passes.Count);
        Assert.DoesNotContain(withProfile.Passes, pass => pass.Id == GamePatchCatalog.SaveTimingId);
        GamePatchResult profile = TestAssert.Pass(withProfile, PassId);
        Assert.Equal(GamePatchStatus.Unsupported, profile.Status);
        Assert.Contains("refusing to patch", profile.Reason, StringComparison.Ordinal);

        GamePatchReport withBoth = GamePatcher.Scan(input, new GamePatcherApplyOptions { SaveTiming = true, FpsProfile = true });
        Assert.Empty(withBoth.Errors);
        Assert.Equal(14, withBoth.Passes.Count);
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
        Assert.Contains("fps-profile-max: frame=", stdout, StringComparison.Ordinal);
        Assert.Contains("tf.upd=", stdout, StringComparison.Ordinal);
        Assert.Contains("allocDelta=..kB", stdout, StringComparison.Ordinal);
        Assert.Contains("gap=..us", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("heapDelta", stdout, StringComparison.Ordinal);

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
        Assert.Contains("fps-profile-max:", definition.Description, StringComparison.Ordinal);
        Assert.Contains("allocDelta=..kB", definition.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("heapDelta", definition.Description, StringComparison.Ordinal);
        Assert.Contains("Opt-in", definition.Notes, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_OnSyntheticGameLoop_AddsHelperWrappersAndBalancedBeginEndCalls()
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
        // 17 method slots + 11 wrapped call sites (4 tile + 2 obj.draw + 1 tf.draw + 2 obj.upd + 2 tf.upd).
        Assert.Equal(22, pass.Changes.Count);
        Assert.Contains(pass.Details, d => d.Contains("fps-profile: frames=", StringComparison.Ordinal));
        Assert.Contains(pass.Details, d => d.Contains("fps-profile-max: frame=", StringComparison.Ordinal));

        using ModuleDefinition output = ModuleDefinition.ReadModule(report.Output!.AssemblyPath);
        TypeDefinition helper = output.GetType(HelperTypeName) ?? throw new InvalidOperationException("helper type missing");
        Assert.NotNull(helper.Methods.SingleOrDefault(m => m.Name == "Begin" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == "System.Int32"));
        Assert.NotNull(helper.Methods.SingleOrDefault(m => m.Name == "End" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == "System.Int32"));
        Assert.NotNull(helper.Methods.SingleOrDefault(m => m.Name == "Frame" && m.Parameters.Count == 0));
        Assert.NotNull(helper.Methods.SingleOrDefault(m => m.Name == "Print" && m.Parameters.Count == 1));
        Assert.NotNull(helper.Methods.SingleOrDefault(m => m.Name == "Init" && m.Parameters.Count == 0));
        Assert.NotNull(helper.Methods.SingleOrDefault(m => m.Name == "Scale" && m.Parameters.Count == 2));
        MethodDefinition safeWrite = helper.Methods.SingleOrDefault(m => m.Name == "SafeWriteLine" && m.Parameters.Count == 1) ?? throw new InvalidOperationException("SafeWriteLine missing");
        Assert.Contains(safeWrite.Body.ExceptionHandlers, handler => handler.HandlerType == ExceptionHandlerType.Catch);
        Assert.Contains(helper.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions), i => i.OpCode.Code == Code.Call && i.Operand is MethodReference mr && mr.Name == "SafeWriteLine");
        FieldDefinition maxField = helper.Fields.SingleOrDefault(f => f.Name == "max") ?? throw new InvalidOperationException("max field missing");
        Assert.Equal("System.Int64[]", maxField.FieldType.FullName);
        Assert.NotNull(helper.Fields.SingleOrDefault(f => f.Name == "allocLast"));
        Assert.Null(helper.Fields.SingleOrDefault(f => f.Name == "heapLast"));
        List<string> helperCalls = helper.Methods
            .Where(m => m.HasBody)
            .SelectMany(m => m.Body.Instructions)
            .Where(i => i.OpCode.Code == Code.Call && i.Operand is MethodReference)
            .Select(i => ((MethodReference)i.Operand).DeclaringType.FullName + "::" + ((MethodReference)i.Operand).Name)
            .ToList();
        Assert.Contains("System.GC::GetTotalAllocatedBytes", helperCalls);
        Assert.DoesNotContain(helperCalls, call => call.Contains("GetTotalMemory", StringComparison.Ordinal));
        for (int slot = 15; slot <= 19; slot++)
        {
            MethodDefinition wrapper = helper.Methods.SingleOrDefault(m => m.Name == "Wrap_" + slot) ?? throw new InvalidOperationException($"Wrap_{slot} missing");
            Assert.True(wrapper.IsPublic, $"Wrap_{slot} must be public: game call sites are in another type and Mono enforces access (MethodAccessException on hardware with a private wrapper)");
            Assert.True(wrapper.IsStatic, $"Wrap_{slot} must be static");
        }

        var methodsByDisplayName = output.GetTypes()
            .SelectMany(type => type.Methods.Select(method => (Name: $"{type.FullName}::{method.Name}({string.Join(", ", method.Parameters.Select(p => p.ParameterType.FullName))})", Method: method)))
            .ToDictionary(pair => pair.Name, pair => pair.Method, StringComparer.Ordinal);

        // Method-slot edits: one "profile <label>: Begin(id)/End(id)..." change per method (17).
        var methodEdits = pass.Changes.Where(change => !change.Edit.Contains("wrap", StringComparison.Ordinal)).ToList();
        Assert.Equal(17, methodEdits.Count);
        foreach (GamePatchChange change in methodEdits)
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
                bool isDraw = change.Method == "StardewValley.Game1::Draw(Microsoft.Xna.Framework.GameTime)";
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

        // Call-site edits (5): the host calls are redirected to the generated wrappers.
        var wrapEdits = pass.Changes.Where(change => change.Edit.Contains("wrap", StringComparison.Ordinal)).ToList();
        Assert.Equal(5, wrapEdits.Count);
        AssertWrappedCalls(methodsByDisplayName["StardewValley.Game1::DrawWorld(Microsoft.Xna.Framework.GameTime, Microsoft.Xna.Framework.Graphics.RenderTarget2D)"], "Wrap_15", 4);
        AssertWrappedCalls(methodsByDisplayName["StardewValley.GameLocation::draw(Microsoft.Xna.Framework.Graphics.SpriteBatch)"], "Wrap_16", 2);
        AssertWrappedCalls(methodsByDisplayName["StardewValley.GameLocation::drawAboveFrontLayer(Microsoft.Xna.Framework.Graphics.SpriteBatch)"], "Wrap_17", 1);
        AssertWrappedCalls(methodsByDisplayName["StardewValley.GameLocation::UpdateWhenCurrentLocation(Microsoft.Xna.Framework.GameTime)"], "Wrap_18", 2);
        AssertWrappedCalls(methodsByDisplayName["StardewValley.GameLocation::UpdateWhenCurrentLocation(Microsoft.Xna.Framework.GameTime)"], "Wrap_19", 2);
    }

    [Fact]
    public void Apply_OnSyntheticGameLoop_HelperExecutesAndPrintsProfileLines()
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
        // slightly more than one second, and check the printed 'fps-profile:' and 'fps-profile-max:' lines.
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
                begin.Invoke(null, [15]);
                Thread.SpinWait(50);
                end.Invoke(null, [15]);
                begin.Invoke(null, [19]);
                Thread.SpinWait(50);
                end.Invoke(null, [19]);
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
        string[] lines = output.Split('\n').Select(static l => l.Trim()).ToArray();

        string avgLine = lines.FirstOrDefault(line => line.StartsWith("fps-profile: frames=", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("expected a 'fps-profile: frames=' line in: " + output);
        Assert.Contains(" avg=", avgLine, StringComparison.Ordinal);
        Assert.Contains("us update=", avgLine, StringComparison.Ordinal);
        Assert.Contains("us draw=", avgLine, StringComparison.Ordinal);
        Assert.Contains("us world=", avgLine, StringComparison.Ordinal);
        Assert.Contains("us lighting=", avgLine, StringComparison.Ordinal);
        Assert.Contains("us loc.draw=", avgLine, StringComparison.Ordinal);
        Assert.Contains("us loc.upd2=", avgLine, StringComparison.Ordinal);
        Assert.Contains("us tile=", avgLine, StringComparison.Ordinal);
        Assert.Contains("us obj.draw=", avgLine, StringComparison.Ordinal);
        Assert.Contains("us tf.draw=", avgLine, StringComparison.Ordinal);
        Assert.Contains("us obj.upd=", avgLine, StringComparison.Ordinal);
        Assert.Contains("us tf.upd=", avgLine, StringComparison.Ordinal);
        Assert.Contains("us runner.upd=", avgLine, StringComparison.Ordinal);
        Assert.Contains("us runner.draw=", avgLine, StringComparison.Ordinal);
        Assert.Contains(" gap=", avgLine, StringComparison.Ordinal);
        Assert.Contains(" gc=", avgLine, StringComparison.Ordinal);
        Assert.Contains(" allocDelta=", avgLine, StringComparison.Ordinal);
        Assert.DoesNotContain("heapDelta", avgLine, StringComparison.Ordinal);
        // Average line: avg and gap are per-frame means; slot values are window totals (us); updCalls = Game1.Update calls.
        Match avgMatch = Regex.Match(avgLine, @"^fps-profile: frames=(\d+) avg=(\d+)us gap=(\d+)us .* allocDelta=\d+kB updCalls=(\d+)$");
        Assert.True(avgMatch.Success, "unexpected average line format: " + avgLine);
        long frames = long.Parse(avgMatch.Groups[1].Value, CultureInfo.InvariantCulture);
        long avg = long.Parse(avgMatch.Groups[2].Value, CultureInfo.InvariantCulture);
        long gap = long.Parse(avgMatch.Groups[3].Value, CultureInfo.InvariantCulture);
        long updCalls = long.Parse(avgMatch.Groups[4].Value, CultureInfo.InvariantCulture);
        Assert.Equal(frames, updCalls); // one Update per Draw in this synthetic loop (no fixed-step catch-up)
        // gap = end of Frame() to next Begin(0): a per-frame mean, non-negative and within the frame period.
        Assert.InRange(gap, 0, avg + 1);

        string maxLine = lines.FirstOrDefault(line => line.StartsWith("fps-profile-max: frame=", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("expected a 'fps-profile-max: frame=' line in: " + output);
        Assert.Matches(@"fps-profile-max: frame=\d+us gap=\d+us update=\d+us draw=\d+us world=\d+us lighting=\d+us lightmap=\d+us weather=\d+us hud=\d+us upd\.loc=\d+us loc\.draw=\d+us loc\.water=\d+us loc\.floor=\d+us loc\.above=\d+us loc\.front=\d+us loc\.upd=\d+us loc\.upd2=\d+us tile=\d+us obj\.draw=\d+us tf\.draw=\d+us obj\.upd=\d+us tf\.upd=\d+us runner\.upd=\d+us runner\.draw=\d+us gcDelta=\d+/\d+/\d+$", maxLine);
        Assert.DoesNotContain("gc=", maxLine, StringComparison.Ordinal);
    }

    private static void AssertWrappedCalls(MethodDefinition method, string wrapperName, int expected)
    {
        int count = method.Body.Instructions.Count(call => call.OpCode.Code == Code.Call
            && call.Operand is MethodReference m
            && m.DeclaringType.FullName == HelperTypeName
            && m.Name == wrapperName);
        Assert.Equal(expected, count);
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
    /// instruments (with stub GameTime / RenderTarget2D / SpriteBatch parameter types), the stubbed callees and hot
    /// call sites for the 5 call-site slots (xTile.Layers.Layer.Draw, StardewValley.Object.draw,
    /// StardewValley.TerrainFeatures.TerrainFeature.draw, Object.updateWhenCurrentLocation, TerrainFeature.tickUpdate)
    /// plus the BCL member references the helper scans for (Stopwatch, GC.CollectionCount, Console, String.Concat,
    /// Int64.ToString). GC.GetTotalAllocatedBytes is deliberately absent: the pass must synthesize its member ref from
    /// the existing System.GC type reference (the real game assembly does not reference it either).
    /// </summary>
    private static class SyntheticGameLoopFixture
    {
        public static void Build(string path)
        {
            using ModuleDefinition module = ModuleDefinition.CreateModule("Stardew Valley", ModuleKind.Dll);
            TypeSystem ts = module.TypeSystem;

            TypeDefinition gameTime = AddType(module, "Microsoft.Xna.Framework", "GameTime");
            TypeDefinition renderTarget = AddType(module, "Microsoft.Xna.Framework.Graphics", "RenderTarget2D");
            TypeDefinition spriteBatch = AddType(module, "Microsoft.Xna.Framework.Graphics", "SpriteBatch");

            TypeDefinition game1 = AddType(module, "StardewValley", "Game1");
            TypeDefinition gameRunner = AddType(module, "StardewValley", "GameRunner");
            TypeDefinition location = AddType(module, "StardewValley", "GameLocation");
            TypeDefinition stardewObject = AddType(module, "StardewValley", "Object");
            TypeDefinition terrainFeature = AddType(module, "StardewValley.TerrainFeatures", "TerrainFeature");

            TypeDefinition displayDevice = AddType(module, "xTile.Display", "IDisplayDevice");
            TypeDefinition xtileRectangle = AddType(module, "xTile.Dimensions", "Rectangle");
            TypeDefinition xtileLocation = AddType(module, "xTile.Dimensions", "Location");
            TypeDefinition layer = AddType(module, "xTile.Layers", "Layer");

            // Callees (instance virtual methods, called with callvirt from the host methods).
            MethodDefinition layerDraw = AddVirtual(module, layer, "Draw", ts.Void, displayDevice, xtileRectangle, xtileLocation, ts.Boolean, ts.Int32, ts.Single);
            MethodDefinition objectDraw = AddVirtual(module, stardewObject, "draw", ts.Void, spriteBatch, ts.Int32, ts.Int32, ts.Single);
            MethodDefinition objectUpdate = AddVirtual(module, stardewObject, "updateWhenCurrentLocation", ts.Void, gameTime);
            MethodDefinition terrainDraw = AddVirtual(module, terrainFeature, "draw", ts.Void, spriteBatch);
            MethodDefinition terrainTickUpdate = AddVirtual(module, terrainFeature, "tickUpdate", ts.Boolean, gameTime);

            AddBody(module, game1, "Update", [gameTime]);
            AddBody(module, game1, "Draw", [gameTime]);
            AddBody(module, game1, "DrawWorld", [gameTime, renderTarget], il =>
            {
                // 4 xTile.Layers.Layer::Draw(IDisplayDevice, Rectangle, Location, bool, int, float) calls.
                for (int i = 0; i < 4; i++)
                {
                    il.Emit(OpCodes.Ldnull); // Layer (receiver)
                    il.Emit(OpCodes.Ldnull); // IDisplayDevice
                    il.Emit(OpCodes.Ldnull); // Rectangle
                    il.Emit(OpCodes.Ldnull); // Location
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Ldc_R4, 0f);
                    il.Emit(OpCodes.Callvirt, layerDraw);
                }
            });
            AddBody(module, game1, "DrawLighting", [gameTime, renderTarget]);
            AddBody(module, game1, "DrawLightmapOnScreen", [gameTime, renderTarget]);
            AddBody(module, game1, "drawWeather", [gameTime, renderTarget]);
            AddBody(module, game1, "drawHUD", []);
            AddBody(module, game1, "UpdateLocations", [gameTime]);
            AddBody(module, gameRunner, "Update", [gameTime]);
            AddBody(module, gameRunner, "Draw", [gameTime]);

            AddBody(module, location, "draw", [spriteBatch], il =>
            {
                // 2 StardewValley.Object::draw(SpriteBatch, int, int, float) calls.
                for (int i = 0; i < 2; i++)
                {
                    il.Emit(OpCodes.Ldnull); // Object (receiver)
                    il.Emit(OpCodes.Ldarg_0); // SpriteBatch
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Ldc_R4, 0f);
                    il.Emit(OpCodes.Callvirt, objectDraw);
                }
            });
            AddBody(module, location, "drawWater", [spriteBatch]);
            AddBody(module, location, "drawFloorDecorations", [spriteBatch]);
            AddBody(module, location, "drawAboveFrontLayer", [spriteBatch], il =>
            {
                // 1 StardewValley.TerrainFeatures.TerrainFeature::draw(SpriteBatch) call.
                il.Emit(OpCodes.Ldnull); // TerrainFeature (receiver)
                il.Emit(OpCodes.Ldarg_0); // SpriteBatch
                il.Emit(OpCodes.Callvirt, terrainDraw);
            });
            AddBody(module, location, "drawAboveAlwaysFrontLayer", [spriteBatch]);
            AddBody(module, location, "UpdateWhenCurrentLocation", [gameTime], il =>
            {
                // 2 Object::updateWhenCurrentLocation(GameTime) + 2 TerrainFeature::tickUpdate(GameTime) calls.
                for (int i = 0; i < 2; i++)
                {
                    il.Emit(OpCodes.Ldnull); // Object (receiver)
                    il.Emit(OpCodes.Ldarg_0); // GameTime
                    il.Emit(OpCodes.Callvirt, objectUpdate);
                }

                for (int i = 0; i < 2; i++)
                {
                    il.Emit(OpCodes.Ldnull); // TerrainFeature (receiver)
                    il.Emit(OpCodes.Ldarg_0); // GameTime
                    il.Emit(OpCodes.Callvirt, terrainTickUpdate);
                    il.Emit(OpCodes.Pop); // bool result
                }
            });
            AddBody(module, location, "updateEvenIfFarmerIsntHere", [gameTime, ts.Boolean]);

            // A type whose body references the BCL members the pass looks up by name (the pass scans method refs).
            TypeDefinition library = AddType(module, "Fixture", "BclRefs");
            var touch = new MethodDefinition("Touch", MethodAttributes.Public | MethodAttributes.Static, ts.Void);
            touch.Body = new MethodBody(touch) { InitLocals = true, MaxStackSize = 4 };
            var local = new VariableDefinition(ts.Int64);
            touch.Body.Variables.Add(local);
            ILProcessor refIl = touch.Body.GetILProcessor();
            refIl.Emit(OpCodes.Call, module.ImportReference(typeof(System.Diagnostics.Stopwatch).GetMethod(nameof(System.Diagnostics.Stopwatch.GetTimestamp))!));
            refIl.Emit(OpCodes.Stloc, local);
            refIl.Emit(OpCodes.Ldloca, local);
            refIl.Emit(OpCodes.Call, module.ImportReference(typeof(long).GetMethod(nameof(long.ToString), Type.EmptyTypes)!));
            refIl.Emit(OpCodes.Pop);
            refIl.Emit(OpCodes.Ldsfld, module.ImportReference(typeof(System.Diagnostics.Stopwatch).GetField(nameof(System.Diagnostics.Stopwatch.Frequency))!));
            refIl.Emit(OpCodes.Pop);
            refIl.Emit(OpCodes.Ldc_I4_0);
            refIl.Emit(OpCodes.Call, module.ImportReference(typeof(GC).GetMethod(nameof(GC.CollectionCount), [typeof(int)])!));
            refIl.Emit(OpCodes.Pop);
            refIl.Emit(OpCodes.Ldstr, "a");
            refIl.Emit(OpCodes.Ldstr, "b");
            refIl.Emit(OpCodes.Call, module.ImportReference(typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string)])!));
            refIl.Emit(OpCodes.Pop);
            refIl.Emit(OpCodes.Ldstr, "c");
            refIl.Emit(OpCodes.Call, module.ImportReference(typeof(Console).GetMethod(nameof(Console.WriteLine), [typeof(string)])!));
            refIl.Emit(OpCodes.Ret);
            library.Methods.Add(touch);

            module.Write(path);
        }

        private static TypeDefinition AddType(ModuleDefinition module, string ns, string name)
        {
            var type = new TypeDefinition(ns, name, TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit, module.TypeSystem.Object);
            module.Types.Add(type);
            return type;
        }

        private static MethodDefinition AddVirtual(ModuleDefinition module, TypeDefinition type, string name, TypeReference returnType, params TypeReference[] parameters)
        {
            var method = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.HideBySig, returnType);
            foreach (TypeReference parameter in parameters)
            {
                method.Parameters.Add(new ParameterDefinition("p" + method.Parameters.Count, ParameterAttributes.None, parameter));
            }

            method.Body = new MethodBody(method) { InitLocals = true, MaxStackSize = 8 };
            ILProcessor il = method.Body.GetILProcessor();
            if (returnType.FullName != "System.Void")
            {
                il.Emit(OpCodes.Ldc_I4_0);
            }

            il.Emit(OpCodes.Ret);
            type.Methods.Add(method);
            return method;
        }

        private static void AddBody(ModuleDefinition module, TypeDefinition type, string name, TypeReference[] parameters, Action<ILProcessor>? emit = null)
        {
            var method = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
            method.Attributes |= MethodAttributes.HideBySig;
            foreach (TypeReference parameter in parameters)
            {
                method.Parameters.Add(new ParameterDefinition("p" + method.Parameters.Count, ParameterAttributes.None, parameter));
            }

            method.Body = new MethodBody(method) { InitLocals = true, MaxStackSize = 8 };
            ILProcessor il = method.Body.GetILProcessor();
            if (emit is null)
            {
                il.Emit(OpCodes.Nop);
            }
            else
            {
                emit(il);
            }

            il.Emit(OpCodes.Ret);
            type.Methods.Add(method);
        }
    }
}
