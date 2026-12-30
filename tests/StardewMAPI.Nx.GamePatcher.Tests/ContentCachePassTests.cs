using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.CecilIl;
using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class ContentCachePassTests
{
    private const string PassId = GamePatchCatalog.ContentCacheId;
    private const string HookTypeName = GamePatchCatalog.ContentCacheHookTypeName;
    private const string TuningTypeName = GamePatchCatalog.ContentCacheTuningTypeName;

    [Fact]
    public void Definition_IsLowRiskOptionalPass_OnMainAssembly()
    {
        GamePatchDefinition definition = GamePatcher.Passes.Single(pass => pass.Id == PassId);
        Assert.Equal(GamePatchRisk.Low, definition.Risk);
        Assert.Null(definition.TargetAssembly);
        Assert.Contains("ContentCacheTuning", definition.Description, StringComparison.Ordinal);
        Assert.Contains("Game1::Draw", definition.Target, StringComparison.Ordinal);
        Assert.Contains("STARDEWMAPI_CONTENT_CACHE=0", definition.Notes, StringComparison.Ordinal);
        Assert.Contains("stmapi_mem_newlib_used_mb", definition.Notes, StringComparison.Ordinal);
        Assert.True(GamePatcher.IsOptionalPass(PassId));
    }

    [Fact]
    public void Apply_WithoutModContentOption_IsRejectedBeforeWriting()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Contains(report.Errors, error => error.Contains("requires --mod-content-images", StringComparison.Ordinal));
        Assert.Empty(report.Passes);
        Assert.Null(report.Output);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
    }

    [Fact]
    public void Apply_WithModContentButUnpatchedXTile_IsUnsupported()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string helper = workspace.CopyModContentImagesFixtureTo("helper/StardewMAPI.Nx.ModContent.dll");
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId], ModContentImagesPath = helper });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("xtile-draw-cache", pass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(pass.Changes);
        Assert.NotNull(report.Output);
        Assert.Equal(inputHash, report.Output!.Sha256);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(report.Output.AssemblyPath));
    }

    [Fact]
    public void ApplyAssemblies_WithPatchedXTileAndValidatedModContent_AddsHookUsingRealVersion()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyXtileFixtureToGameDirectory();
        string helper = workspace.CopyModContentImagesFixtureTo("helper/StardewMAPI.Nx.ModContent.dll");
        // Change the helper assembly version so the emitted reference must use the real version, not 0.1.0.0.
        using (AssemblyDefinition helperAssembly = AssemblyDefinition.ReadAssembly(helper, new ReaderParameters { InMemory = true }))
        {
            helperAssembly.Name.Version = new Version(1, 2, 3, 4);
            helperAssembly.Write(helper + ".tmp", new WriterParameters { WriteSymbols = false });
        }
        File.Move(helper + ".tmp", helper, overwrite: true);
        string inputGameHash = TestWorkspace.Sha256OfFile(Path.Combine(workspace.PathOf("game"), "Stardew Valley.dll"));

        GamePatchSetReport report = GamePatcher.ApplyAssemblies(workspace.PathOf("game"), workspace.PathOf("out"), new GamePatcherApplyOptions { ModContentImagesPath = helper });

        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        GameAssemblyPatchReport main = report.Assemblies.Single(entry => entry.TargetAssembly == "Stardew Valley");
        GamePatchResult pass = main.Report.Passes.Single(p => p.Id == PassId);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.Contains(pass.Changes, change => change.Method.EndsWith("StardewValley.Game1::Draw(Microsoft.Xna.Framework.GameTime)", StringComparison.Ordinal));
        Assert.True(main.Report.Output!.Verified);
        Assert.Equal(inputGameHash, TestWorkspace.Sha256OfFile(main.AssemblyPath!));

        string outputPath = main.Report.Output.AssemblyPath;
        using (AssemblyDefinition patched = AssemblyDefinition.ReadAssembly(outputPath, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true }))
        {
            ModuleDefinition module = patched.MainModule;
            TypeDefinition hook = module.GetType(HookTypeName)!;
            Assert.NotNull(hook);
            MethodDefinition tick = hook.Methods.Single(method => method.Name == "Tick");
            MethodReference tuning = tick.Body.Instructions
                .Select(instruction => instruction.Operand)
                .OfType<MethodReference>()
                .Single(method => method.DeclaringType.FullName == TuningTypeName);
            Assert.Equal("Tick", tuning.Name);
            Assert.Equal(4, tuning.Parameters.Count);
            Assert.Equal("StardewMAPI.Nx.ModContent", tuning.DeclaringType.Scope.Name);
            Assert.Contains(module.AssemblyReferences, reference => reference.Name == "StardewMAPI.Nx.ModContent" && reference.Version == new Version(1, 2, 3, 4));
            TypeDefinition game1 = module.GetType("StardewValley.Game1")!;
            MethodDefinition draw = game1.Methods.Single(method => method.Name == "Draw" && method.Parameters.Count == 1);
            Instruction first = draw.Body.Instructions[0];
            Assert.Equal(Code.Call, first.OpCode.Code);
            Assert.Equal(HookTypeName, ((MethodReference)first.Operand!).DeclaringType.FullName);
            Assert.Empty(IlVerifier.Verify(tick));
        }

        // Second apply: skipped as already patched, output bit-identical.
        string outputHash = TestWorkspace.Sha256OfFile(outputPath);
        GamePatchReport second = GamePatcher.Apply(outputPath, workspace.PathOf("out2"), new GamePatcherApplyOptions { PassIds = [PassId], ModContentImagesPath = helper });
        Assert.Empty(second.Errors);
        GamePatchResult secondPass = Assert.Single(second.Passes);
        Assert.Equal(GamePatchStatus.Skipped, secondPass.Status);
        Assert.Contains("Already patched", secondPass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(outputHash, second.Output!.Sha256);
    }

    [Fact]
    public void Apply_WithFakeModContentMissingTick_IsUnsupported()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string helper = workspace.CopyModContentImagesFixtureTo("helper/StardewMAPI.Nx.ModContent.dll");
        using (AssemblyDefinition helperAssembly = AssemblyDefinition.ReadAssembly(helper, new ReaderParameters { InMemory = true }))
        {
            TypeDefinition tuning = helperAssembly.MainModule.GetType(TuningTypeName)!;
            helperAssembly.MainModule.Types.Remove(tuning);
            helperAssembly.Write(helper + ".tmp", new WriterParameters { WriteSymbols = false });
        }
        File.Move(helper + ".tmp", helper, overwrite: true);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId], ModContentImagesPath = helper });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("ContentCacheTuning", pass.Reason, StringComparison.Ordinal);
        Assert.Empty(pass.Changes);
    }

    [Fact]
    public void Apply_RealGameAssembly_WithoutModContentOption_ReportsError()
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
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Contains(report.Errors, error => error.Contains("requires --mod-content-images", StringComparison.Ordinal));
        Assert.Null(report.Output);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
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
