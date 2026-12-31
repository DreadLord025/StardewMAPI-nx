using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

/// <summary>
/// Real-assembly proof for the compress-saves-zlib pass on the desktop Stardew Valley 1.6.15 assembly.
/// The test is a no-op when the desktop game is not installed; set STARDEWMAPI_NX_GAME_DLL to override the path.
/// The game assembly is only ever read from its original location and patched as a temporary copy.
/// </summary>
public sealed class ZlibSavesRealDllTests
{
    private const string PassId = GamePatchCatalog.CompressSavesZlibId;
    private const string SaveGameType = "StardewValley.SaveGame";
    private const string MoveNextDisplayName = "StardewValley.SaveGame/<getSaveEnumerator>d__94::MoveNext()";

    [Fact]
    public void Scan_RealGameAssembly_ZlibPassIsOptIn()
    {
        string? realPath = FindRealGameAssembly();
        if (realPath is null)
        {
            return;
        }

        GamePatchReport without = GamePatcher.Scan(realPath);
        Assert.Empty(without.Errors);
        Assert.Equal(12, without.Passes.Count);
        Assert.DoesNotContain(without.Passes, pass => pass.Id == PassId);

        GamePatchReport with = GamePatcher.Scan(realPath, new GamePatcherApplyOptions { ZlibSaves = true });
        Assert.Empty(with.Errors);
        Assert.Equal(13, with.Passes.Count);
        GamePatchResult pass = TestAssert.Pass(with, PassId);
        Assert.Equal(GamePatchStatus.Available, pass.Status);
        Assert.Equal(2, pass.Changes.Count);
        GamePatchChange change = pass.Changes.Single(candidate => candidate.Method == MoveNextDisplayName);
        Assert.Equal(change.InstructionsBefore + 5, change.InstructionsAfter);
        Assert.Contains("CompressBuffer", change.Edit, StringComparison.Ordinal);
        Assert.Contains(pass.Changes, candidate => candidate.Method.Contains("LoadGameMenu", StringComparison.Ordinal) && candidate.Edit.Contains("SaveFallbackReader", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_RealGameAssembly_InsertsCompressBufferBeforeMainSaveWrite_AndIsIdempotent()
    {
        string? realPath = FindRealGameAssembly();
        if (realPath is null)
        {
            return;
        }

        using var workspace = new TestWorkspace();
        string input = CopyRealGameToWorkspace(realPath, workspace);
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(PassId, pass.Id);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.Equal(2, pass.Changes.Count);
        GamePatchChange change = pass.Changes.Single(candidate => candidate.Method == MoveNextDisplayName);
        Assert.Equal(822, change.InstructionsBefore);
        Assert.Equal(827, change.InstructionsAfter);
        Assert.Contains("CompressBuffer", change.Edit, StringComparison.Ordinal);
        Assert.Contains(pass.Details, detail => detail.Contains("Inserted 5 instructions before instruction index 662", StringComparison.Ordinal));
        Assert.Contains(pass.Details, detail => detail.Contains("SaveFallbackReader", StringComparison.Ordinal));
        Assert.NotNull(report.Output);
        Assert.True(report.Output!.Verified);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
        Assert.NotEqual(inputHash, report.Output.Sha256);

        string outputPath = report.Output.AssemblyPath;
        string outputHash = TestWorkspace.Sha256OfFile(outputPath);
        Assert.Equal(report.Output.Sha256, outputHash);

        string inputTryReadSaveFile = DescribeBody(input, SaveGameType, "TryReadSaveFile");
        using (AssemblyDefinition patched = AssemblyDefinition.ReadAssembly(outputPath, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true }))
        {
            ModuleDefinition module = patched.MainModule;

            // Exactly one CompressBuffer call in the whole game assembly, in the save state machine.
            var compressCalls = new List<(TypeDefinition Type, MethodDefinition Method, int Index)>();
            foreach (TypeDefinition type in module.GetTypes())
            {
                foreach (MethodDefinition method in type.Methods)
                {
                    if (!method.HasBody)
                    {
                        continue;
                    }

                    for (int i = 0; i < method.Body.Instructions.Count; i++)
                    {
                        Instruction instruction = method.Body.Instructions[i];
                        if (instruction.OpCode.Code == Code.Call
                            && instruction.Operand is MethodReference target
                            && target.DeclaringType.FullName == "Ionic.Zlib.ZlibStream"
                            && target.Name == "CompressBuffer")
                        {
                            compressCalls.Add((type, method, i));
                        }
                    }
                }
            }

            (TypeDefinition stateMachine, MethodDefinition moveNext, int compressIndex) = Assert.Single(compressCalls);
            Assert.Equal(SaveGameType, stateMachine.DeclaringType?.FullName);
            Assert.StartsWith("<getSaveEnumerator>d__", stateMachine.Name, StringComparison.Ordinal);
            Assert.Equal("MoveNext", moveNext.Name);

            MethodReference compressTarget = (MethodReference)moveNext.Body.Instructions[compressIndex].Operand!;
            Assert.Equal("System.Byte[]", compressTarget.ReturnType.FullName);
            ParameterDefinition compressParameter = Assert.Single(compressTarget.Parameters);
            Assert.Equal("System.Byte[]", compressParameter.ParameterType.FullName);

            // Inserted sequence: ldarg.0; ldarg.0; ldfld buffer1; call CompressBuffer(byte[]); stfld buffer1
            List<Instruction> il = moveNext.Body.Instructions.ToList();
            Assert.Equal(Code.Ldarg_0, il[compressIndex - 3].OpCode.Code);
            Assert.Equal(Code.Ldarg_0, il[compressIndex - 2].OpCode.Code);
            Assert.Equal(Code.Ldfld, il[compressIndex - 1].OpCode.Code);
            Assert.Equal(Code.Stfld, il[compressIndex + 1].OpCode.Code);
            var bufferField = (FieldReference)il[compressIndex - 1].Operand!;
            Assert.Equal("System.Byte[]", bufferField.FieldType.FullName);
            Assert.Equal(stateMachine.FullName, bufferField.DeclaringType.FullName);
            Assert.Equal(bufferField.FullName, ((FieldReference)il[compressIndex + 1].Operand!).FullName);

            // Followed by the original main-save write: ldarg.0; ldfld fstream; ldarg.0; ldfld buffer1; ldc.i4.0; ldarg.0; ldfld buffer1; ldlen; conv.i4; callvirt Stream::Write(byte[], int, int)
            Assert.Equal(Code.Ldarg_0, il[compressIndex + 2].OpCode.Code);
            Assert.Equal(Code.Ldfld, il[compressIndex + 3].OpCode.Code);
            var streamField = (FieldReference)il[compressIndex + 3].Operand!;
            Assert.Equal("System.IO.Stream", streamField.FieldType.FullName);
            Assert.Equal(Code.Ldarg_0, il[compressIndex + 4].OpCode.Code);
            Assert.Equal(Code.Ldfld, il[compressIndex + 5].OpCode.Code);
            Assert.Equal(bufferField.FullName, ((FieldReference)il[compressIndex + 5].Operand!).FullName);
            Assert.Equal(Code.Ldc_I4_0, il[compressIndex + 6].OpCode.Code);
            Assert.Equal(Code.Ldarg_0, il[compressIndex + 7].OpCode.Code);
            Assert.Equal(Code.Ldfld, il[compressIndex + 8].OpCode.Code);
            Assert.Equal(bufferField.FullName, ((FieldReference)il[compressIndex + 8].Operand!).FullName);
            Assert.Equal(Code.Ldlen, il[compressIndex + 9].OpCode.Code);
            Assert.Equal(Code.Conv_I4, il[compressIndex + 10].OpCode.Code);
            Assert.Equal(Code.Callvirt, il[compressIndex + 11].OpCode.Code);
            var writeTarget = (MethodReference)il[compressIndex + 11].Operand!;
            Assert.Equal("System.IO.Stream", writeTarget.DeclaringType.FullName);
            Assert.Equal("Write", writeTarget.Name);
            Assert.Equal(3, writeTarget.Parameters.Count);
            Assert.Equal("System.Byte[]", writeTarget.Parameters[0].ParameterType.FullName);

            // The stream is still closed right after the write and the rest of the state machine (SaveGameInfo write, renames) is intact.
            Assert.Equal(Code.Ldarg_0, il[compressIndex + 12].OpCode.Code);
            Assert.Equal(Code.Ldfld, il[compressIndex + 13].OpCode.Code);
            Assert.Equal(streamField.FullName, ((FieldReference)il[compressIndex + 13].Operand!).FullName);
            Assert.Equal(Code.Callvirt, il[compressIndex + 14].OpCode.Code);
            Assert.Equal("Close", ((MethodReference)il[compressIndex + 14].Operand!).Name);
            int serializeFarmer = il.FindIndex(instruction => instruction.OpCode.Code == Code.Call && instruction.Operand is MethodReference method && method.Name == "Serialize" && method.DeclaringType.FullName == "StardewValley.SaveSerialization.SaveSerializer" && method.Parameters.Count == 2 && method is GenericInstanceMethod generic && generic.GenericArguments[0].FullName == "StardewValley.Farmer");
            Assert.True(serializeFarmer > compressIndex + 15, "SaveGameInfo (Farmer XML) serialization must stay after the compressed main-save write and untouched.");
            int streamWrites = il.Count(instruction => instruction.OpCode.Code == Code.Callvirt && instruction.Operand is MethodReference method && method.DeclaringType.FullName == "System.IO.Stream" && method.Name == "Write" && method.Parameters.Count == 3);
            Assert.Equal(1, streamWrites);

            // The reader (SaveGame.TryReadSaveFile) is untouched and keeps its 0x78 (120) auto-detect with Ionic.Zlib.ZlibStream.
            TypeDefinition saveGame = module.GetType(SaveGameType)!;
            MethodDefinition tryRead = saveGame.Methods.Single(method => method.Name == "TryReadSaveFile");
            Assert.Equal(inputTryReadSaveFile, DescribeBody(tryRead));
            Assert.Contains(tryRead.Body.Instructions, instruction => instruction.OpCode.Code == Code.Ldc_I4_S && instruction.Operand is sbyte value && value == 120);
            Assert.Contains(tryRead.Body.Instructions, instruction => instruction.OpCode.Code == Code.Newobj && instruction.Operand is MethodReference method && method.DeclaringType.FullName == "Ionic.Zlib.ZlibStream" && method.Name == ".ctor" && method.Parameters.Count == 2 && method.Parameters[1].ParameterType.FullName == "Ionic.Zlib.CompressionMode");

            // LoadGameMenu fallback delegate points at the zlib-aware helper in this assembly; no SaveSerializer.Deserialize<SaveGame> ldftn remains.
            TypeDefinition fallbackHelper = module.GetType("StardewMAPI.Nx.Diagnostics.SaveFallbackReader")!;
            MethodDefinition helperDeserialize = fallbackHelper.Methods.Single(method => method.Name == "Deserialize");
            Assert.Contains(helperDeserialize.Body.Instructions, instruction => instruction.OpCode.Code == Code.Newobj && instruction.Operand is MethodReference ctor && ctor.DeclaringType.FullName == "Ionic.Zlib.ZlibStream");
            Assert.Single(module.GetTypes().SelectMany(type => type.Methods), method => method.HasBody && method.Body.Instructions.Any(instruction => instruction.OpCode.Code == Code.Ldftn && instruction.Operand is MethodReference m && m.DeclaringType.FullName == "StardewMAPI.Nx.Diagnostics.SaveFallbackReader"));
            Assert.DoesNotContain(module.GetTypes().Where(type => type.FullName.Contains("LoadGameMenu", StringComparison.Ordinal)).SelectMany(type => type.Methods).Where(method => method.HasBody), method => method.Body.Instructions.Any(instruction => instruction.Operand is GenericInstanceMethod generic && generic.ElementMethod.DeclaringType.FullName == "StardewValley.SaveSerialization.SaveSerializer" && generic.ElementMethod.Name == "Deserialize" && generic.GenericArguments[0].FullName == SaveGameType));
        }

        // Second apply on the already-patched output: pass skipped, output copied bit-identically.
        GamePatchReport second = GamePatcher.Apply(outputPath, workspace.PathOf("out2"), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(second.Errors);
        GamePatchResult secondPass = Assert.Single(second.Passes);
        Assert.Equal(GamePatchStatus.Skipped, secondPass.Status);
        Assert.Contains("already patched", secondPass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(secondPass.Changes);
        Assert.True(second.Output!.Verified);
        Assert.Equal(outputHash, second.Output.Sha256);
        Assert.Equal(outputHash, TestWorkspace.Sha256OfFile(second.Output.AssemblyPath));
    }

    [Fact]
    public void Apply_RealGameAssembly_WithZlibSavesOption_RunsDefaultPassesPlusZlib()
    {
        string? realPath = FindRealGameAssembly();
        if (realPath is null)
        {
            return;
        }

        using var workspace = new TestWorkspace();
        string input = CopyRealGameToWorkspace(realPath, workspace);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { ZlibSaves = true });

        Assert.Empty(report.Errors);
        Assert.Equal(13, report.Passes.Count);
        Assert.All(report.Passes, pass => Assert.Equal(GamePatchStatus.Applied, pass.Status));
        GamePatchResult zlib = TestAssert.Pass(report, PassId);
        Assert.Equal(2, zlib.Changes.Count);
        GamePatchChange change = zlib.Changes.Single(candidate => candidate.Method == MoveNextDisplayName);
        Assert.Equal(change.InstructionsBefore + 5, change.InstructionsAfter);
        Assert.True(report.Output!.Verified);
        Assert.Equal(report.Output.Sha256, TestWorkspace.Sha256OfFile(report.Output.AssemblyPath));
    }

    private static string CopyRealGameToWorkspace(string realPath, TestWorkspace workspace)
    {
        string input = workspace.PathOf("game/Stardew Valley.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(input)!);
        File.Copy(realPath, input);
        CopyReferencedGameDlls(realPath, Path.GetDirectoryName(input)!);
        return input;
    }

    private static string DescribeBody(string assemblyPath, string typeFullName, string methodName)
    {
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(assemblyPath, new ReaderParameters
        {
            ReadingMode = ReadingMode.Immediate,
            InMemory = true,
        });
        TypeDefinition type = assembly.MainModule.GetType(typeFullName)!;
        return DescribeBody(type.Methods.Single(method => method.Name == methodName));
    }

    private static string DescribeBody(MethodDefinition method)
    {
        var lines = new List<string>();
        foreach (Instruction instruction in method.Body.Instructions)
        {
            lines.Add(instruction.Operand is null
                ? instruction.OpCode.Name
                : $"{instruction.OpCode.Name} {instruction.Operand}");
        }

        return string.Join("\n", lines);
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
