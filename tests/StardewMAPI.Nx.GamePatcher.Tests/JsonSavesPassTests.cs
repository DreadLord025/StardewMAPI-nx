using System.Globalization;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.GamePatcher;
using StardewMAPI.Nx.GamePatcher.Cli;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

/// <summary>
/// Real-assembly tests for the json-saves pass on the desktop Stardew Valley 1.6.15 assembly. The tests are no-ops
/// when the desktop game is not installed; set STARDEWMAPI_NX_GAME_DLL to override the path. The game assembly is
/// only ever read from its original location and patched as a temporary copy.
/// </summary>
public sealed class JsonSavesPassTests
{
    private const string PassId = GamePatchCatalog.JsonSavesId;
    private const string SaveGameType = "StardewValley.SaveGame";
    private const string MoveNextDisplayName = "StardewValley.SaveGame/<getSaveEnumerator>d__94::MoveNext()";
    private const string WriteRef = "StardewMAPI.Nx.SaveSerialization.SaveJsonCodec::Write(System.IO.Stream,StardewValley.SaveGame)";
    private const string DeserializeRef = "StardewMAPI.Nx.SaveSerialization.SaveJsonCodec::Deserialize(System.IO.Stream)";

    [Fact]
    public void Scan_RealGameAssembly_JsonPassIsOptIn()
    {
        string? realPath = FindRealGameAssembly();
        if (realPath is null)
        {
            return;
        }

        GamePatchReport without = GamePatcher.Scan(realPath);
        Assert.Empty(without.Errors);
        Assert.DoesNotContain(without.Passes, pass => pass.Id == PassId);

        GamePatchReport with = GamePatcher.Scan(realPath, new GamePatcherApplyOptions { JsonSaves = true });
        Assert.Empty(with.Errors);
        GamePatchResult pass = TestAssert.Pass(with, PassId);
        Assert.Equal(GamePatchStatus.Available, pass.Status);
        Assert.Equal(3, pass.Changes.Count);
        GamePatchChange save = pass.Changes.Single(change => change.Method == MoveNextDisplayName);
        Assert.True(save.InstructionsAfter < save.InstructionsBefore);
        Assert.True(save.InstructionsBefore - save.InstructionsAfter >= 20);
        Assert.Contains("SaveJsonCodec.Write", save.Edit, StringComparison.Ordinal);
        Assert.Contains(pass.Details, detail => detail.Contains("SaveJsonCodec.Deserialize", StringComparison.Ordinal));
        Assert.Contains(pass.Changes, change => change.Method.Contains("LoadGameMenu", StringComparison.Ordinal) && change.Edit.Contains("Deserialize", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_RealGameAssembly_ReplacesMainXmlBlockAndLoadCall_AndIsIdempotent()
    {
        string? realPath = FindRealGameAssembly();
        if (realPath is null)
        {
            return;
        }

        using var workspace = new TestWorkspace();
        string input = CopyRealGameToWorkspace(realPath, workspace);
        string helperPath = TestWorkspace.CreateSaveSerializationHelper(workspace.PathOf("game/SaveSerialization.dll"), new Version(0, 2, 5, 0));
        var applyOptions = new GamePatcherApplyOptions { PassIds = [PassId], SaveSerializationPath = helperPath };
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), applyOptions);

        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.NotNull(report.Output);
        Assert.True(report.Output!.Verified);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
        string outputPath = report.Output.AssemblyPath;

        // Save path: the main-save XML block is gone; SaveJsonCodec.Write(mstream1, saveData) sits before mstream1.ToArray() -> buffer1,
        // the file write and the SaveGameInfo (Farmer) XML block stay untouched.
        using (AssemblyDefinition patched = AssemblyDefinition.ReadAssembly(outputPath, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true }))
        {
            TypeDefinition stateMachine = patched.MainModule.GetTypes().Single(type =>
                type.DeclaringType?.FullName == SaveGameType && type.Name.StartsWith("<getSaveEnumerator>d__", StringComparison.Ordinal));
            MethodDefinition moveNext = stateMachine.Methods.Single(method => method.Name == "MoveNext" && method.Parameters.Count == 0);
            List<Instruction> body = moveNext.Body.Instructions.ToList();
            int writeIndex = body.FindIndex(instruction => instruction.Operand is MethodReference m && m.FullName.Contains("SaveJsonCodec::Write", StringComparison.Ordinal));
            Assert.True(writeIndex > 0);
            Assert.Equal("ldarg.0", body[writeIndex - 4].OpCode.Name);
            Assert.StartsWith("<mstream1>", ((FieldReference)body[writeIndex - 3].Operand).Name, StringComparison.Ordinal);
            Assert.Equal("ldarg.0", body[writeIndex - 2].OpCode.Name);
            Assert.StartsWith("<saveData>", ((FieldReference)body[writeIndex - 1].Operand).Name, StringComparison.Ordinal);
            Assert.Equal("ldarg.0", body[writeIndex + 1].OpCode.Name);
            Assert.Equal("ldarg.0", body[writeIndex + 2].OpCode.Name);
            Assert.StartsWith("<mstream1>", ((FieldReference)body[writeIndex + 3].Operand).Name, StringComparison.Ordinal);
            Assert.DoesNotContain(body, instruction => instruction.Operand is GenericInstanceMethod generic && generic.ElementMethod.DeclaringType.FullName == "StardewValley.SaveSerialization.SaveSerializer" && generic.GenericArguments[0].FullName == SaveGameType);
            Assert.Contains(body, instruction => instruction.Operand is GenericInstanceMethod generic && generic.ElementMethod.DeclaringType.FullName == "StardewValley.SaveSerialization.SaveSerializer" && generic.GenericArguments[0].FullName == "StardewValley.Farmer");
            Assert.Contains(body, instruction => instruction.OpCode.Code == Code.Callvirt && instruction.Operand is MethodReference m && m.DeclaringType.FullName == "System.IO.Stream" && m.Name == "Write" && m.Parameters.Count == 3);
            Assert.Contains(body, instruction => instruction.OpCode.Code == Code.Callvirt && instruction.Operand is MethodReference m && m.DeclaringType.FullName == "System.IO.Stream" && m.Name == "Close");

            MethodDefinition tryRead = patched.MainModule.GetType(SaveGameType)!.Methods.Single(method => method.Name == "TryReadSaveFile" && method.Parameters.Count == 3);
            Assert.Contains(tryRead.Body.Instructions, instruction => instruction.OpCode.Code == Code.Call && instruction.Operand is MethodReference m && m.FullName.Contains("SaveJsonCodec::Deserialize", StringComparison.Ordinal));
            Assert.DoesNotContain(tryRead.Body.Instructions, instruction => instruction.Operand is GenericInstanceMethod generic && generic.ElementMethod.DeclaringType.FullName == "StardewValley.SaveSerialization.SaveSerializer" && generic.GenericArguments[0].FullName == SaveGameType);
            // 0-byte-safe first-byte peek: ReadByte result is checked (< 0) before conv.u1/set_Position.
            Assert.Contains(tryRead.Body.Instructions, instruction => instruction.OpCode.Code is Code.Blt or Code.Blt_S);
            // Fallback reader delegate in LoadGameMenu uses the same codec; no SaveSerializer.Deserialize<SaveGame> ldftn remains anywhere.
            Assert.Single(patched.MainModule.GetTypes().SelectMany(type => type.Methods), method => method.HasBody && method.Body.Instructions.Any(instruction => instruction.OpCode.Code == Code.Ldftn && instruction.Operand is MethodReference m && m.DeclaringType.FullName == "StardewMAPI.Nx.SaveSerialization.SaveJsonCodec" && m.Name == "Deserialize"));
            Assert.DoesNotContain(patched.MainModule.GetTypes().SelectMany(type => type.Methods).Where(method => method.HasBody), method => method.Body.Instructions.Any(instruction => instruction.Operand is GenericInstanceMethod generic && generic.ElementMethod.DeclaringType.FullName == "StardewValley.SaveSerialization.SaveSerializer" && generic.ElementMethod.Name == "Deserialize" && generic.GenericArguments[0].FullName == SaveGameType));
            // Legacy _old backup rotation is redirected to the helper so an existing legacy _old survives JSON saves.
            Assert.Contains(body, instruction => instruction.Operand is MethodReference m && m.DeclaringType.FullName == "StardewMAPI.Nx.Diagnostics.SaveBackupRotation" && m.Name == "MoveToBackup");
            TypeDefinition backupHelper = patched.MainModule.GetType("StardewMAPI.Nx.Diagnostics.SaveBackupRotation")!;
            Assert.Contains(backupHelper.Methods, method => method.Name == "IsSj01" && method.HasBody);
            Assert.Contains(patched.MainModule.AssemblyReferences, reference => reference.Name == GamePatchCatalog.SaveSerializationAssemblyName && reference.Version.ToString() == "0.2.5.0");
        }

        // Second apply: the json-saves pass reports Skipped (already patched); output is copied bit-identically.
        string outputHash = TestWorkspace.Sha256OfFile(outputPath);
        GamePatchReport second = GamePatcher.Apply(outputPath, workspace.PathOf("out2"), applyOptions);
        Assert.Empty(second.Errors);
        GamePatchResult secondPass = TestAssert.Pass(second, PassId);
        Assert.Equal(GamePatchStatus.Skipped, secondPass.Status);
        Assert.Contains("Already patched", secondPass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(secondPass.Changes);
        Assert.Equal(outputHash, second.Output!.Sha256);
    }

    [Fact]
    public void Apply_JsonAndZlibSaves_AreMutuallyExclusive()
    {
        string? realPath = FindRealGameAssembly();
        if (realPath is null)
        {
            return;
        }

        using var workspace = new TestWorkspace();
        string input = CopyRealGameToWorkspace(realPath, workspace);

        GamePatchReport options = GamePatcher.Scan(input, new GamePatcherApplyOptions { JsonSaves = true, ZlibSaves = true });
        Assert.Contains(options.Errors, error => error.Contains("mutually exclusive", StringComparison.OrdinalIgnoreCase));

        GamePatchReport passes = GamePatcher.Scan(input, new GamePatcherApplyOptions { PassIds = [PassId, GamePatchCatalog.CompressSavesZlibId] });
        Assert.Contains(passes.Errors, error => error.Contains("mutually exclusive", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Apply_RealGameAssembly_MissingHelper_ReportsUnsupported_AndCliFailsRequiredGate()
    {
        string? realPath = FindRealGameAssembly();
        if (realPath is null)
        {
            return;
        }

        using var workspace = new TestWorkspace();
        string input = CopyRealGameToWorkspace(realPath, workspace);
        string gameDir = Path.GetDirectoryName(input)!;

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("SaveSerialization", pass.Reason, StringComparison.Ordinal);
        Assert.Empty(pass.Changes);

        (int exit, string _, string stderr) = RunCli(
            "apply", "--game-dir", input, "--output-dir", workspace.PathOf("out-cli"), "--pass", PassId, "--json", workspace.PathOf("report.json"));
        Assert.Equal(1, exit);
        Assert.Contains("required pass 'json-saves' did not apply", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_RealGameAssembly_WrongHelperSignatures_ReportsUnsupported()
    {
        string? realPath = FindRealGameAssembly();
        if (realPath is null)
        {
            return;
        }

        using var workspace = new TestWorkspace();
        string input = CopyRealGameToWorkspace(realPath, workspace);
        string helperPath = TestWorkspace.CreateSaveSerializationHelper(workspace.PathOf("game/SaveSerialization.dll"), validSignatures: false);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId], SaveSerializationPath = helperPath });
        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("Write", pass.Reason, StringComparison.Ordinal);
        Assert.Empty(pass.Changes);
    }

    [Fact]
    public void Cli_OptInPassSelectedExplicitly_FailuresExitNonZero()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        string gameDir = Path.GetDirectoryName(input)!;

        (int exit, string _, string stderr) = RunCli(
            "apply", "--game-dir", gameDir, "--output-dir", workspace.PathOf("out"), "--pass", PassId, "--json", workspace.PathOf("report.json"));

        Assert.Equal(1, exit);
        Assert.Contains("required pass 'json-saves' did not apply", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_JsonSavesFlag_IsDocumentedAndRejectsZlibCombination()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        (int helpExit, string helpOut, string helpErr) = RunCli("--help");
        Assert.Equal(0, helpExit);
        Assert.Equal(string.Empty, helpErr);
        Assert.Contains("--json-saves", helpOut, StringComparison.Ordinal);

        (int listExit, string listOut, _) = RunCli("list");
        Assert.Equal(0, listExit);
        Assert.Contains("Available game patch passes (25):", listOut, StringComparison.Ordinal);
        Assert.Contains(PassId, listOut, StringComparison.Ordinal);

        (int bothExit, _, string bothErr) = RunCli("apply", "--game-dir", input, "--output-dir", workspace.PathOf("out-both"), "--json-saves", "--zlib-saves");
        Assert.NotEqual(0, bothExit);
        Assert.Contains("mutually exclusive", bothErr, StringComparison.OrdinalIgnoreCase);
    }

    private static (int ExitCode, string StdOut, string StdErr) RunCli(params string[] args)
    {
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        int exitCode = CliApplication.Execute(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    private static string CopyRealGameToWorkspace(string realPath, TestWorkspace workspace)
    {
        string input = workspace.PathOf("game/Stardew Valley.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(input)!);
        File.Copy(realPath, input);
        CopyReferencedGameDlls(realPath, Path.GetDirectoryName(input)!);
        return input;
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
