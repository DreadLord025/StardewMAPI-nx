using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.CecilIl;
using StardewMAPI.Nx.GamePatcher;
using StardewMAPI.Nx.GamePatcher.Bcl;
using StardewMAPI.Nx.GamePatcher.Cli;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class AuditRegressionTests
{
    private static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static int RunCmd(string arguments)
    {
        // Reflection avoids CS0433: the test output references the fixture assemblies that also define
        // System.Diagnostics.Process/ProcessStartInfo.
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

    private static (int ExitCode, string StdOut, string StdErr) RunCli(params string[] args)
    {
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        int exitCode = CliApplication.Execute(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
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
    public void Apply_BlockedByJunctionAlias_IsRejectedWithoutOverwritingInput()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string gameDir = Path.GetDirectoryName(input)!;
        string inputHash = Sha(input);
        string alias = workspace.PathOf("alias");
        if (!Directory.Exists(alias))
        {
            int exit = RunCmd($"mklink /J \"{alias}\" \"{gameDir}\"");
            if (exit != 0 || !Directory.Exists(alias))
            {
                return;
            }
        }

        try
        {
            GamePatchReport report = GamePatcher.Apply(input, alias, new GamePatcherApplyOptions { PassIds = ["stub-sdk"] });
            Assert.Contains(report.Errors, error => error.Contains("Output directory must differ", StringComparison.Ordinal));
            Assert.Null(report.Output);
            Assert.Equal(inputHash, Sha(input));
        }
        finally
        {
            try { Directory.Delete(alias); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void BclPatch_FailedVerification_LeavesExistingOutputSentinelUntouched()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.PathOf("in/System.Diagnostics.Process.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(input)!);
        File.Copy(TestWorkspace.SystemDiagnosticsProcessFixtureAssemblyPath, input);
        MutateAssembly(input, assembly =>
        {
            TypeDefinition process = assembly.MainModule.GetType("System.Diagnostics.Process")!;
            // Marker field present but GetCurrentProcess is still the PlatformNotSupportedException stub,
            // so Verify must fail. The pre-existing output sentinel must survive unchanged.
            process.Fields.Add(new FieldDefinition("s_currentProcess", FieldAttributes.Private | FieldAttributes.Static, process));
        });
        string output = workspace.PathOf("out/System.Diagnostics.Process.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output, "sentinel-output");

        BclPatchReport report = SystemDiagnosticsProcessBclPatch.Apply(input, output);

        Assert.Equal(BclPatchStatus.Failed, report.Status);
        Assert.NotEmpty(report.Errors);
        Assert.Equal("sentinel-output", File.ReadAllText(output));
    }

    [Fact]
    public void JsonSaves_HalfPatchedLoadPath_ReportsUnsupportedInsteadOfSkipped()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.PathOf("half/FixtureJsonHalf.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(input)!);
        using (AssemblyDefinition assembly = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("FixtureJsonHalf", new Version(1, 0, 0, 0)),
            "FixtureJsonHalf",
            ModuleKind.Dll))
        {
            ModuleDefinition module = assembly.MainModule;
            TypeDefinition saveGame = new("StardewValley", "SaveGame", TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
            module.Types.Add(saveGame);
            var tryRead = new MethodDefinition("TryReadSaveFile", MethodAttributes.Public | MethodAttributes.Static, saveGame);
            tryRead.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
            tryRead.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
            tryRead.Parameters.Add(new ParameterDefinition(new ByReferenceType(module.TypeSystem.String)));
            ILProcessor readIl = tryRead.Body.GetILProcessor();
            readIl.Emit(OpCodes.Ldnull);
            var codecRef = new TypeReference("StardewMAPI.Nx.SaveSerialization", "SaveJsonCodec", module, new AssemblyNameReference("SaveSerialization", new Version(0, 1, 0, 0)));
            var deserialize = new MethodReference("Deserialize", saveGame, codecRef) { HasThis = false };
            deserialize.Parameters.Add(new ParameterDefinition(new TypeReference("System.IO", "Stream", module, module.TypeSystem.CoreLibrary)));
            readIl.Emit(OpCodes.Call, deserialize);
            readIl.Emit(OpCodes.Ret);
            saveGame.Methods.Add(tryRead);
            var stateMachine = new TypeDefinition("StardewValley", "<getSaveEnumerator>d__1", TypeAttributes.NestedPrivate | TypeAttributes.Class, module.TypeSystem.Object)
            {
                DeclaringType = saveGame,
            };
            saveGame.NestedTypes.Add(stateMachine);
            var moveNext = new MethodDefinition("MoveNext", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.NewSlot, module.TypeSystem.Boolean);
            ILProcessor moveIl = moveNext.Body.GetILProcessor();
            moveIl.Emit(OpCodes.Ldc_I4_0);
            moveIl.Emit(OpCodes.Ret);
            stateMachine.Methods.Add(moveNext);
            assembly.Write(input, new WriterParameters { WriteSymbols = false });
        }
        string inputHash = Sha(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [GamePatchCatalog.JsonSavesId] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("Partially patched", pass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(pass.Changes);
        Assert.Equal(inputHash, report.Output!.Sha256);
        Assert.Equal(inputHash, Sha(report.Output.AssemblyPath));
    }

    [Fact]
    public void RequiredPass_MissingAnchorReportsUnsupported_AndCliFails()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        MutateAssembly(input, assembly =>
        {
            ModuleDefinition module = assembly.MainModule;
            foreach (MethodDefinition method in module.GetTypes().SelectMany(type => type.Methods).Where(method => method.HasBody))
            {
                foreach (Instruction instruction in method.Body.Instructions)
                {
                    if (instruction.Operand is MethodReference called
                        && called.DeclaringType.FullName == "Force.DeepCloner.DeepClonerExtensions"
                        && called.Name == "DeepClone")
                    {
                        instruction.OpCode = OpCodes.Nop;
                        instruction.Operand = null;
                    }
                }
            }
        });

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [GamePatchCatalog.DisableDeepClonerId] });
        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("No Force.DeepCloner.DeepClone call", pass.Reason, StringComparison.Ordinal);

        string gameDir = Path.GetDirectoryName(input)!;
        (int exitCode, _, string stderr) = RunCli("apply", "--game-dir", gameDir, "--output-dir", workspace.PathOf("out-cli"), "--pass", "disable-deepcloner", "--json", workspace.PathOf("report.json"));
        Assert.Equal(1, exitCode);
        Assert.Contains("required pass 'disable-deepcloner' did not apply", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void AddItemOverrides_ForwardToNearestIntermediateOverride_AndIgnoreSameNameHelpers()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        MutateAssembly(input, assembly =>
        {
            ModuleDefinition module = assembly.MainModule;
            TypeDefinition item = module.GetType("StardewValley.Item")!;
            var mid = new TypeDefinition("StardewValley", "FixtureAuditMid", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Class, item);
            var midOverride = new MethodDefinition("ShouldSerializeparentSheetIndex", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig, module.TypeSystem.Boolean);
            ILProcessor midIl = midOverride.Body.GetILProcessor();
            midIl.Emit(OpCodes.Ldc_I4_0);
            midIl.Emit(OpCodes.Ret);
            mid.Methods.Add(midOverride);
            module.Types.Add(mid);
            var leaf = new TypeDefinition("StardewValley", "FixtureAuditLeaf", TypeAttributes.Public | TypeAttributes.Class, mid);
            module.Types.Add(leaf);

            TypeDefinition fixtureObject = module.GetType("StardewValley.FixtureObject")!;
            var helper = new MethodDefinition("ShouldSerializeparentSheetIndex", MethodAttributes.Private | MethodAttributes.HideBySig, module.TypeSystem.Boolean);
            helper.Parameters.Add(new ParameterDefinition("index", ParameterAttributes.None, module.TypeSystem.Int32));
            ILProcessor helperIl = helper.Body.GetILProcessor();
            helperIl.Emit(OpCodes.Ldc_I4_1);
            helperIl.Emit(OpCodes.Ret);
            fixtureObject.Methods.Add(helper);
        });

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [GamePatchCatalog.AddItemShouldSerializeOverridesId] });

        Assert.Empty(report.Errors);
        Assert.Equal(GamePatchStatus.Applied, Assert.Single(report.Passes).Status);
        using AssemblyDefinition patched = AssemblyDefinition.ReadAssembly(report.Output!.AssemblyPath);
        TypeDefinition leafPatched = patched.MainModule.GetType("StardewValley.FixtureAuditLeaf")!;
        MethodDefinition leafOverride = leafPatched.Methods.Single(method => method.Name == "ShouldSerializeparentSheetIndex" && method.Parameters.Count == 0);
        MethodReference forwarded = leafOverride.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().Single();
        Assert.Equal("StardewValley.FixtureAuditMid", forwarded.DeclaringType.FullName);
        TypeDefinition objectPatched = patched.MainModule.GetType("StardewValley.FixtureObject")!;
        Assert.Contains(objectPatched.Methods, method => method.Name == "ShouldSerializeparentSheetIndex" && method.Parameters.Count == 0 && method.IsPublic && method.IsVirtual);
    }

    [Fact]
    public void Cli_NestedOutputDirectoryUnderGameDir_WritesOutputAndReport()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string gameDir = Path.GetDirectoryName(input)!;
        string inputHash = Sha(input);
        string outputDir = Path.Combine(gameDir, "out");

        (int exitCode, string stdout, string stderr) = RunCli("apply", "--game-dir", gameDir, "--output-dir", outputDir, "--pass", "stub-sdk");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.True(File.Exists(Path.Combine(outputDir, "Stardew Valley.dll")));
        Assert.True(File.Exists(Path.Combine(outputDir, "game-patch-report.json")));
        Assert.Contains("Report:", stdout, StringComparison.Ordinal);
        Assert.Equal(inputHash, Sha(input));
    }

    [Fact]
    public void DiagnosticPassHelpers_WrapConsoleWriteInTryCatch()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string outputDirectory = workspace.PathOf("out");

        GamePatchReport report = GamePatcher.Apply(input, outputDirectory, new GamePatcherApplyOptions { PassIds = [GamePatchCatalog.NpcUpdateLodId] });
        Assert.Empty(report.Errors);
        Assert.Equal(GamePatchStatus.Applied, Assert.Single(report.Passes).Status);
        using AssemblyDefinition patched = AssemblyDefinition.ReadAssembly(report.Output!.AssemblyPath);
        MethodDefinition maybeLog = patched.MainModule.GetType("StardewMAPI.Nx.Diagnostics.NpcUpdateLod")!.Methods.Single(method => method.Name == "MaybeLog");
        Assert.Contains(maybeLog.Body.ExceptionHandlers, handler => handler.HandlerType == ExceptionHandlerType.Catch);
    }

}
