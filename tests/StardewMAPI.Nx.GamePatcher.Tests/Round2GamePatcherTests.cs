using System.Globalization;
using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.GamePatcher;
using StardewMAPI.Nx.GamePatcher.Bcl;
using StardewMAPI.Nx.GamePatcher.Cli;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class Round2GamePatcherTests
{
    private static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private static (int ExitCode, string StdOut, string StdErr) RunCli(params string[] args)
    {
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        int exit = CliApplication.Execute(args, stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static int RunCmd(string arguments)
    {
        Type startInfoType = Type.GetType("System.Diagnostics.ProcessStartInfo, System.Diagnostics.Process")!;
        Type processType = Type.GetType("System.Diagnostics.Process, System.Diagnostics.Process")!;
        object startInfo = Activator.CreateInstance(startInfoType, "cmd.exe", "/c " + arguments)!;
        startInfoType.GetProperty("UseShellExecute")!.SetValue(startInfo, false);
        startInfoType.GetProperty("CreateNoWindow")!.SetValue(startInfo, true);
        object process = processType.GetMethod("Start", new[] { startInfoType })!.Invoke(null, new[] { startInfo })!;
        try
        {
            processType.GetMethod("WaitForExit", Type.EmptyTypes)!.Invoke(process, null);
            return (int)processType.GetProperty("ExitCode")!.GetValue(process)!;
        }
        finally
        {
            ((IDisposable)process).Dispose();
        }
    }

    private static void MutateAssembly(string path, Action<AssemblyDefinition> mutate)
    {
        string temp = path + ".mut";
        using (AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(path))
        {
            mutate(assembly);
            assembly.Write(temp, new WriterParameters { WriteSymbols = false });
        }
        File.Move(temp, path, overwrite: true);
    }

    [Fact]
    public void Cli_ReportCollidesWithPlannedOutputAssembly_IsRejectedBeforeWriting()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string gameDir = Path.GetDirectoryName(input)!;
        string inputHash = Sha(input);
        string outputDir = workspace.PathOf("out");
        string collision = Path.Combine(outputDir, "Stardew Valley.dll");

        (int exit, string stdout, string stderr) = RunCli(
            "apply", "--game-dir", gameDir, "--output-dir", outputDir, "--pass", "stub-sdk", "--json", collision);

        Assert.Equal(1, exit);
        Assert.Equal(string.Empty, stdout);
        Assert.Contains("planned output assembly", stderr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(outputDir) && File.Exists(collision) && File.ReadAllBytes(collision).Length > 0 && File.ReadAllBytes(collision)[0] == (byte)'{');
        Assert.False(File.Exists(collision));
        Assert.Equal(inputHash, Sha(input));

        // Single-file apply with the report path equal to out/<input file name>.
        string singleInput = workspace.CopyNewtonsoftFixtureToGameDirectory();
        string singleHash = Sha(singleInput);
        string singleOut = workspace.PathOf("out-single");
        string singleCollision = Path.Combine(singleOut, "Newtonsoft.Json.dll");
        (int singleExit, string _, string singleErr) = RunCli(
            "apply", "--game-dir", singleInput, "--output-dir", singleOut, "--json", singleCollision);
        Assert.Equal(1, singleExit);
        Assert.Contains("planned output assembly", singleErr, StringComparison.Ordinal);
        Assert.False(File.Exists(singleCollision));
        Assert.Equal(singleHash, Sha(singleInput));
    }

    [Fact]
    public void Cli_ExplicitConditionalPassFailure_Returns1()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string helper = workspace.CopyModContentImagesFixtureTo("helper/StardewMAPI.Nx.ModContent.dll");

        (int exit, string _, string stderr) = RunCli(
            "apply",
            "--game-dir", workspace.PathOf("game"),
            "--output-dir", workspace.PathOf("out"),
            "--pass", "content-cache",
            "--mod-content-images", helper,
            "--json", workspace.PathOf("report.json"));

        Assert.Equal(1, exit);
        Assert.Contains("required pass 'content-cache' did not apply", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void BclPatcher_JunctionAliasOfInput_IsRejectedWithoutOverwritingInput()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var workspace = new TestWorkspace();
        string inputDir = workspace.CreateDirectory("bcl-in");
        string input = Path.Combine(inputDir, "System.Diagnostics.Process.dll");
        File.Copy(TestWorkspace.SystemDiagnosticsProcessFixtureAssemblyPath, input);
        string inputHash = Sha(input);
        string alias = workspace.PathOf("bcl-alias");
        if (RunCmd($"mklink /J \"{alias}\" \"{inputDir}\"") != 0 || !Directory.Exists(alias))
        {
            return;
        }

        try
        {
            BclPatchReport report = SystemDiagnosticsProcessBclPatch.Apply(input, Path.Combine(alias, "System.Diagnostics.Process.dll"));
            Assert.Equal(BclPatchStatus.Failed, report.Status);
            Assert.NotEmpty(report.Errors);
            Assert.Equal(inputHash, Sha(input));
        }
        finally
        {
            try { Directory.Delete(alias); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void AotJitShim_MethodGroupOfExpressionCompile_IsUnsupportedAndLeavesAssemblyUntouched()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyJitEmitFixtureToGameDirectory();
        MutateAssembly(input, assembly =>
        {
            foreach (MethodDefinition method in assembly.MainModule.GetTypes().SelectMany(type => type.Methods).Where(method => method.HasBody))
            {
                foreach (Instruction instruction in method.Body.Instructions)
                {
                    if (instruction.OpCode.Code is Code.Call or Code.Callvirt
                        && instruction.Operand is MethodReference called
                        && called.Name == "Compile"
                        && (called.DeclaringType.FullName.StartsWith("System.Linq.Expressions.Expression`1", StringComparison.Ordinal)
                            || called.DeclaringType.FullName == "System.Linq.Expressions.LambdaExpression"))
                    {
                        instruction.OpCode = OpCodes.Ldftn;
                        return;
                    }
                }
            }
        });
        string inputHash = Sha(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [GamePatchCatalog.AotJitShimId] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("method group", pass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(pass.Changes);
        Assert.Equal(inputHash, report.Output!.Sha256);
        using AssemblyDefinition output = AssemblyDefinition.ReadAssembly(report.Output.AssemblyPath);
        Assert.DoesNotContain(output.MainModule.AssemblyReferences, reference => reference.Name == "StardewMAPI.Nx.JitShim");
    }

    [Fact]
    public void Xtile_PartialLegacyPatchMarker_IsNotTreatedAsAlreadyPatched_AndBlocksContentCache()
    {
        using var workspace = new TestWorkspace();
        string xtile = workspace.CopyXtileFixtureToGameDirectory();
        GamePatchReport first = GamePatcher.Apply(xtile, workspace.PathOf("xtile-full"), new GamePatcherApplyOptions { PassIds = [GamePatchCatalog.XtileDrawCacheId] });
        Assert.Empty(first.Errors);
        Assert.Equal(GamePatchStatus.Applied, Assert.Single(first.Passes).Status);

        // Remove the lazy-load/eviction helpers while keeping the legacy _lastTileSheet marker fields.
        string partialXtile = workspace.PathOf("partial/xTile.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(partialXtile)!);
        File.Copy(first.Output!.AssemblyPath, partialXtile);
        MutateAssembly(partialXtile, assembly =>
        {
            TypeDefinition device = assembly.MainModule.GetType("xTile.Display.XnaDisplayDevice")!;
            foreach (string name in new[] { "LoadTileSheetTexture", "TryLoadTexture", "GetSeasonalAlternative", "PreloadTileSheets", "GetLoadedTileSheets" })
            {
                foreach (MethodDefinition method in device.Methods.Where(m => m.Name == name).ToList())
                {
                    // Rename instead of removing: remaining methods/instructions still reference these
                    // MethodDefinitions, and the legacy shape check keys on the helper method names.
                    method.Name = "_legacy_" + name;
                }
            }
        });

        GamePatchReport second = GamePatcher.Apply(partialXtile, workspace.PathOf("xtile-out"), new GamePatcherApplyOptions { PassIds = [GamePatchCatalog.XtileDrawCacheId] });
        Assert.Empty(second.Errors);
        GamePatchResult xtilePass = Assert.Single(second.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, xtilePass.Status);
        Assert.Contains("Partially patched", xtilePass.Reason, StringComparison.OrdinalIgnoreCase);

        // Main assembly content-cache must not trust the partial xTile and is reported Unsupported.
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string partialGame = workspace.PathOf("game/xTile.dll");
        File.Copy(partialXtile, partialGame, overwrite: true);
        string modContent = workspace.CopyModContentImagesFixtureTo("helper/StardewMAPI.Nx.ModContent.dll");
        GamePatchSetReport set = GamePatcher.ApplyAssemblies(workspace.PathOf("game"), workspace.PathOf("out-set"), new GamePatcherApplyOptions { PassIds = [GamePatchCatalog.ContentCacheId], ModContentImagesPath = modContent });
        Assert.Empty(set.Errors);
        GameAssemblyPatchReport main = set.Assemblies.Single(entry => entry.TargetAssembly == "Stardew Valley");
        GamePatchResult cachePass = Assert.Single(main.Report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, cachePass.Status);
        Assert.Contains("xtile-draw-cache", cachePass.Reason, StringComparison.OrdinalIgnoreCase);
    }
}
