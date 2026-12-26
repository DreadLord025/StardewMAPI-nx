using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class ContentCachePassTests
{
    private const string PassId = GamePatchCatalog.ContentCacheId;
    private const string HookTypeName = GamePatchCatalog.ContentCacheHookTypeName;
    private const string TuningTypeName = GamePatchCatalog.ContentCacheTuningTypeName;

    [Fact]
    public void Definition_IsLowRiskDefaultPass_OnMainAssembly()
    {
        GamePatchDefinition definition = GamePatcher.Passes.Single(pass => pass.Id == PassId);
        Assert.Equal(GamePatchRisk.Low, definition.Risk);
        Assert.Null(definition.TargetAssembly);
        Assert.Contains("ContentCacheTuning", definition.Description, StringComparison.Ordinal);
        Assert.Contains("Game1::Draw", definition.Target, StringComparison.Ordinal);
        Assert.Contains("STARDEWMAPI_CONTENT_CACHE=0", definition.Notes, StringComparison.Ordinal);
        Assert.Contains("stmapi_mem_newlib_used_mb", definition.Notes, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_OnFixture_AddsHookTypeAndCallsItAtDrawEntry()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string outputDir = workspace.PathOf("out");

        GamePatchReport report = GamePatcher.Apply(input, outputDir, new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.True(report.Errors.Count == 0, string.Join("; ", report.Errors));
        Assert.True(report.Warnings.Count == 0, string.Join("; ", report.Warnings));
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.True(pass.Status == GamePatchStatus.Applied, pass.Reason);
        Assert.Contains(pass.Changes, change => change.Method.EndsWith("StardewValley.Game1::Draw(Microsoft.Xna.Framework.GameTime)", StringComparison.Ordinal));
        Assert.True(report.Output!.Verified);

        using (AssemblyDefinition patched = AssemblyDefinition.ReadAssembly(report.Output.AssemblyPath, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true }))
        {
            ModuleDefinition module = patched.MainModule;
            TypeDefinition hook = module.GetType(HookTypeName)!;
            Assert.NotNull(hook);
            MethodDefinition tick = hook.Methods.Single(method => method.Name == "Tick");
            Assert.True(tick.IsStatic && tick.IsPublic);
            Assert.Equal("System.Void", tick.ReturnType.FullName);

            // Tick(): location = Game1.currentLocation; if (location == null) return;
            // ContentCacheTuning.Tick(location.map, Game1.mapDisplayDevice, Game1.content, Game1.gameMode);
            List<Instruction> il = tick.Body.Instructions.ToList();
            Assert.Contains(il, instruction => instruction.Operand is MethodReference method && method.Name == "get_currentLocation" && method.DeclaringType.FullName == "StardewValley.Game1");
            Assert.Contains(il, instruction => instruction.Operand is FieldReference field && field.Name == "map" && field.DeclaringType.FullName == "StardewValley.GameLocation");
            Assert.Contains(il, instruction => instruction.Operand is FieldReference field && field.Name == "mapDisplayDevice" && field.DeclaringType.FullName == "StardewValley.Game1");
            Assert.Contains(il, instruction => instruction.Operand is FieldReference field && field.Name == "content" && field.DeclaringType.FullName == "StardewValley.Game1");
            Assert.Contains(il, instruction => instruction.Operand is MethodReference method && method.Name == "get_gameMode" && !method.HasThis && method.DeclaringType.FullName == "StardewValley.Game1");
            MethodReference tuning = Assert.Single(il.Where(instruction => instruction.OpCode.Code == Code.Call && instruction.Operand is MethodReference method && method.DeclaringType.FullName == TuningTypeName).Select(instruction => (MethodReference)instruction.Operand!));
            Assert.Equal("Tick", tuning.Name);
            Assert.Equal(4, tuning.Parameters.Count);
            Assert.Equal("Microsoft.Xna.Framework.Content.ContentManager", tuning.Parameters[2].ParameterType.FullName);
            Assert.Equal("System.Int32", tuning.Parameters[3].ParameterType.FullName);
            Assert.Contains(tuning.Parameters[1].ParameterType.FullName, new[] { "System.Object", "xTile.Display.IDisplayDevice" });
            Assert.Contains(module.AssemblyReferences, reference => reference.Name == "StardewMAPI.Nx.ModContent" && reference.Version == new Version(0, 1, 0, 0));
            Assert.Contains(il, instruction => instruction.OpCode.Code == Code.Brfalse && instruction.Operand is Instruction target && target.OpCode.Code == Code.Ret);

            // Game1.Draw(GameTime) calls the hook first.
            TypeDefinition game1 = module.GetType("StardewValley.Game1")!;
            MethodDefinition draw = game1.Methods.Single(method => method.Name == "Draw" && method.Parameters.Count == 1);
            Instruction first = draw.Body.Instructions[0];
            Assert.Equal(Code.Call, first.OpCode.Code);
            var called = (MethodReference)first.Operand!;
            Assert.Equal("Tick", called.Name);
            Assert.Equal(HookTypeName, called.DeclaringType.FullName);
            Assert.Equal(2, draw.Body.Instructions.Count); // call + ret (fixture Draw body was empty)
        }

        // Second apply: skipped as already patched, output bit-identical.
        string outputHash = TestWorkspace.Sha256OfFile(report.Output.AssemblyPath);
        GamePatchReport second = GamePatcher.Apply(report.Output.AssemblyPath, workspace.PathOf("out2"), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(second.Errors);
        GamePatchResult secondPass = Assert.Single(second.Passes);
        Assert.Equal(GamePatchStatus.Skipped, secondPass.Status);
        Assert.Contains("Already patched", secondPass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(outputHash, second.Output!.Sha256);
    }

    [Fact]
    public void Apply_RealGameAssembly_AddsHookAndIsIdempotent()
    {
        string? realPath = FindRealGameAssembly();
        if (realPath is null)
        {
            return;
        }

        using var workspace = new TestWorkspace();
        string input = workspace.PathOf("game/Stardew Valley.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(input)!);
        File.Copy(realPath, input);
        CopyReferencedGameDlls(realPath, Path.GetDirectoryName(input)!);
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.True(report.Errors.Count == 0, string.Join("; ", report.Errors));
        Assert.True(report.Warnings.Count == 0, string.Join("; ", report.Warnings));
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.True(pass.Status == GamePatchStatus.Applied, pass.Reason);
        Assert.True(report.Output!.Verified);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
        GamePatchChange change = Assert.Single(pass.Changes);
        Assert.Equal("StardewValley.Game1::Draw(Microsoft.Xna.Framework.GameTime)", change.Method);

        using (AssemblyDefinition patched = AssemblyDefinition.ReadAssembly(report.Output.AssemblyPath, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true }))
        {
            ModuleDefinition module = patched.MainModule;
            TypeDefinition hook = module.GetType(HookTypeName)!;
            Assert.NotNull(hook);
            MethodReference tuning = hook.Methods.Single(method => method.Name == "Tick").Body.Instructions
                .Select(instruction => instruction.Operand)
                .OfType<MethodReference>()
                .Single(method => method.DeclaringType.FullName == TuningTypeName);
            Assert.Equal("xTile.Map", tuning.Parameters[0].ParameterType.FullName);
            Assert.Equal("xTile.Display.IDisplayDevice", tuning.Parameters[1].ParameterType.FullName);
            Assert.Equal("Microsoft.Xna.Framework.Content.ContentManager", tuning.Parameters[2].ParameterType.FullName);
            Assert.Equal("System.Int32", tuning.Parameters[3].ParameterType.FullName);

            TypeDefinition game1 = module.GetType("StardewValley.Game1")!;
            MethodDefinition draw = game1.Methods.Single(method => method.Name == "Draw" && method.Parameters.Count == 1 && method.Parameters[0].ParameterType.FullName == "Microsoft.Xna.Framework.GameTime");
            Instruction first = draw.Body.Instructions[0];
            Assert.Equal(Code.Call, first.OpCode.Code);
            Assert.Equal(HookTypeName, ((MethodReference)first.Operand!).DeclaringType.FullName);
            // The hook call is prepended before the original first instruction (LoadingScreen.Hide call from the loading-screen pass).
            Assert.DoesNotContain(draw.Body.Instructions.Skip(1), instruction => instruction.Operand is MethodReference method && method.DeclaringType.FullName == HookTypeName);
        }

        GamePatchReport second = GamePatcher.Apply(report.Output.AssemblyPath, workspace.PathOf("out2"), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(second.Errors);
        GamePatchResult secondPass = Assert.Single(second.Passes);
        Assert.Equal(GamePatchStatus.Skipped, secondPass.Status);
        Assert.Contains("Already patched", secondPass.Reason, StringComparison.OrdinalIgnoreCase);
    }

    private static void CopyReferencedGameDlls(string gameAssemblyPath, string destinationDirectory)
    {
        string gameDirectory = Path.GetDirectoryName(gameAssemblyPath)!;
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(gameAssemblyPath, new ReaderParameters
        {
            ReadingMode = ReadingMode.Deferred,
            ReadSymbols = false,
            InMemory = true,
        });
        foreach (AssemblyNameReference reference in assembly.MainModule.AssemblyReferences)
        {
            string dependency = Path.Combine(gameDirectory, reference.Name + ".dll");
            string destination = Path.Combine(destinationDirectory, reference.Name + ".dll");
            if (File.Exists(dependency) && !File.Exists(destination))
            {
                File.Copy(dependency, destination);
            }
        }
    }

    private static string? FindRealGameAssembly()
    {
        string? overridePath = Environment.GetEnvironmentVariable("STARDEWMAPI_NX_GAME_DLL");
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
        {
            return overridePath;
        }

        const string steamPath = @"C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Stardew Valley.dll";
        return File.Exists(steamPath) ? steamPath : null;
    }
}
