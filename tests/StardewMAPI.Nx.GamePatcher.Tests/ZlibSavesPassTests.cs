using System.Collections;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.GamePatcher;
using StardewMAPI.Nx.GamePatcher.Cli;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class ZlibSavesPassTests
{
    private const string PassId = GamePatchCatalog.CompressSavesZlibId;
    private const string SaveGameType = "StardewValley.SaveGame";
    private const string StateMachineType = "StardewValley.SaveGame/<getSaveEnumerator>d__7";

    [Fact]
    public void Scan_DefaultPassSet_ExcludesZlibPass_AndZlibSavesOptionIncludesIt()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        GamePatchReport without = GamePatcher.Scan(input);
        Assert.Empty(without.Errors);
        Assert.Equal(10, without.Passes.Count);
        Assert.DoesNotContain(without.Passes, pass => pass.Id == PassId);

        GamePatchReport with = GamePatcher.Scan(input, new GamePatcherApplyOptions { ZlibSaves = true });
        Assert.Empty(with.Errors);
        Assert.Equal(11, with.Passes.Count);
        GamePatchResult pass = TestAssert.Pass(with, PassId);
        Assert.Equal(GamePatchStatus.Available, pass.Status);
        GamePatchChange change = Assert.Single(pass.Changes);
        Assert.Equal($"{StateMachineType}::MoveNext()", change.Method);
        Assert.Equal(change.InstructionsBefore + 5, change.InstructionsAfter);
        Assert.Contains("CompressBuffer", change.Edit, StringComparison.Ordinal);
        Assert.Contains(pass.Details, detail => detail.Contains("Inserted 5 instructions", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_ExplicitPassId_CompressesMainSave_LeavesSaveGameInfoPlain_AndBothFormatsLoad()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(PassId, pass.Id);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        GamePatchChange change = Assert.Single(pass.Changes);
        Assert.Equal($"{StateMachineType}::MoveNext()", change.Method);
        Assert.Equal(change.InstructionsBefore + 5, change.InstructionsAfter);
        Assert.NotNull(report.Output);
        Assert.True(report.Output!.Verified);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
        Assert.NotEqual(inputHash, report.Output.Sha256);

        string outputPath = report.Output.AssemblyPath;
        List<string> body = TestAssert.ReadMethodBody(outputPath, StateMachineType, "MoveNext", 0).ToList();
        int compressIndex = body.FindIndex(line => line.Contains("Ionic.Zlib.ZlibStream::CompressBuffer(System.Byte[])", StringComparison.Ordinal));
        int writeIndex = body.FindIndex(line => line.Contains("System.IO.Stream::Write(System.Byte[],System.Int32,System.Int32)", StringComparison.Ordinal));
        Assert.True(compressIndex > 0);
        Assert.True(writeIndex > compressIndex);
        Assert.StartsWith("call System.Byte[] Ionic.Zlib.ZlibStream::CompressBuffer(System.Byte[])", body[compressIndex], StringComparison.Ordinal);
        Assert.StartsWith("stfld System.Byte[] " + StateMachineType + "::<buffer1>", body[compressIndex + 1], StringComparison.Ordinal);
        Assert.StartsWith("ldfld System.Byte[] " + StateMachineType + "::<buffer1>", body[compressIndex - 1], StringComparison.Ordinal);
        Assert.Equal("ldarg.0", body[compressIndex - 2]);
        Assert.Equal("ldarg.0", body[compressIndex - 3]);
        Assert.Equal("ldarg.0", body[compressIndex + 2]);
        Assert.Contains("::<fstream>", body[compressIndex + 3], StringComparison.Ordinal);
        Assert.Equal("callvirt System.Void System.IO.Stream::Write(System.Byte[],System.Int32,System.Int32)", body[writeIndex]);

        // Execute the patched fixture save path: main file is zlib, SaveGameInfo stays plain XML.
        using PatchedAssembly patched = PatchedAssembly.Load(outputPath);
        string zlibRoot = workspace.PathOf("saves-zlib");
        SetSaveStatics(patched, zlibRoot, "zlib_1", "<day>3</day>");
        RunSave(patched, "zlib_1");
        Assert.Equal(1, patched.GetStaticInt(SaveGameType, "SaveCompletions"));
        Assert.Equal(1, patched.GetStaticInt("Ionic.Zlib.ZlibStream", "CompressBufferCalls"));

        string zlibMain = Path.Combine(zlibRoot, "zlib_1", "zlib_1");
        string zlibInfo = Path.Combine(zlibRoot, "zlib_1", "SaveGameInfo");
        byte[] mainBytes = File.ReadAllBytes(zlibMain);
        byte[] infoBytes = File.ReadAllBytes(zlibInfo);
        Assert.False(File.Exists(zlibMain + "_STARDEWVALLEYSAVETMP"));
        Assert.False(File.Exists(zlibInfo + "_STARDEWVALLEYSAVETMP"));
        Assert.Equal(0x78, mainBytes[0]);
        Assert.Equal(0, ((mainBytes[0] * 256) + mainBytes[1]) % 31);
        Assert.True(mainBytes.Length < 300, $"fixture main save should be compressed (was {mainBytes.Length} bytes)");
        Assert.NotEqual(0x78, infoBytes[0]);
        string infoText = Encoding.UTF8.GetString(infoBytes);
        Assert.StartsWith("<?xml", infoText.TrimStart('\uFEFF'), StringComparison.Ordinal);
        Assert.Contains("<Farmer>", infoText, StringComparison.Ordinal);

        string mainXml;
        using (var z = new ZLibStream(new MemoryStream(mainBytes, writable: false), CompressionMode.Decompress))
        using (var reader = new StreamReader(z))
        {
            mainXml = reader.ReadToEnd();
        }

        Assert.Contains("<SaveGame>", mainXml, StringComparison.Ordinal);
        Assert.Contains("&lt;day&gt;3&lt;/day&gt;", mainXml, StringComparison.Ordinal);

        // SaveGame.TryReadSaveFile auto-detects the 0x78 first byte and inflates the save.
        SaveGameSnapshot zlibLoaded = ReadSave(patched, "zlib_1");
        Assert.Equal("SaveGame", zlibLoaded.Root);
        Assert.True(zlibLoaded.UsedZlib);
        Assert.Null(zlibLoaded.Error);
        Assert.Equal(1, patched.GetStaticInt(SaveGameType, "ZlibLoads"));
        Assert.Equal(1, patched.GetStaticInt("Ionic.Zlib.ZlibStream", "DecompressStreamCalls"));

        // The original (unpatched) fixture still writes plain XML through the same write site; the patched reader accepts it.
        string originalFixture = workspace.PathOf("original/FixtureGame.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(originalFixture)!);
        File.Copy(TestWorkspace.FixtureAssemblyPath, originalFixture);
        using PatchedAssembly unpatched = PatchedAssembly.Load(originalFixture);
        string plainRoot = workspace.PathOf("saves-plain");
        SetSaveStatics(unpatched, plainRoot, "plain_1", "<day>4</day>");
        RunSave(unpatched, "plain_1");
        byte[] plainMain = File.ReadAllBytes(Path.Combine(plainRoot, "plain_1", "plain_1"));
        Assert.Equal(0xEF, plainMain[0]);
        Assert.NotEqual(0x78, plainMain[0]);
        Assert.Contains("<?xml", Encoding.UTF8.GetString(plainMain), StringComparison.Ordinal);

        patched.SetStaticField(SaveGameType, "SaveDirectory", plainRoot);
        SaveGameSnapshot plainLoaded = ReadSave(patched, "plain_1");
        Assert.Equal("SaveGame", plainLoaded.Root);
        Assert.False(plainLoaded.UsedZlib);
        Assert.Null(plainLoaded.Error);
    }

    [Fact]
    public void Apply_ZlibSaves_PlusDefaultPasses_RunsElevenPasses_AndIsIdempotent()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { ZlibSaves = true });

        Assert.Empty(report.Errors);
        Assert.Equal(11, report.Passes.Count);
        Assert.All(report.Passes, pass => Assert.Equal(GamePatchStatus.Applied, pass.Status));
        Assert.Equal(PassId, report.Passes[^1].Id);
        Assert.True(report.Output!.Verified);
        string outputPath = report.Output.AssemblyPath;
        string outputHash = TestWorkspace.Sha256OfFile(outputPath);

        // Second apply with the same options: the zlib pass reports Skipped (already patched); output is copied bit-identically.
        GamePatchReport second = GamePatcher.Apply(outputPath, workspace.PathOf("out2"), new GamePatcherApplyOptions { ZlibSaves = true });
        Assert.Empty(second.Errors);
        Assert.Equal(11, second.Passes.Count);
        GamePatchResult secondZlib = TestAssert.Pass(second, PassId);
        Assert.Equal(GamePatchStatus.Skipped, secondZlib.Status);
        Assert.Contains("already patched", secondZlib.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(secondZlib.Changes);
        Assert.True(second.Output!.Verified);
        Assert.Equal(outputHash, second.Output.Sha256);
        Assert.Equal(outputHash, TestWorkspace.Sha256OfFile(second.Output.AssemblyPath));

        // Explicit pass list without ZlibSaves stays plain: the pass is not selected unless asked for.
        GamePatchReport plain = GamePatcher.Apply(input, workspace.PathOf("out-plain"), new GamePatcherApplyOptions { PassIds = ["stub-sdk"] });
        Assert.Empty(plain.Errors);
        Assert.Equal(["stub-sdk"], plain.Passes.Select(pass => pass.Id).ToArray());
    }

    [Fact]
    public void Scan_AssemblyWithoutSaveGame_ReportsZlibPassSkipped()
    {
        GamePatchReport report = GamePatcher.Scan(TestWorkspace.LibraryAssemblyPath, new GamePatcherApplyOptions { ZlibSaves = true });

        Assert.Empty(report.Errors);
        Assert.Equal(11, report.Passes.Count);
        GamePatchResult pass = TestAssert.Pass(report, PassId);
        Assert.Equal(GamePatchStatus.Skipped, pass.Status);
        Assert.Contains("StardewValley.SaveGame", pass.Reason, StringComparison.Ordinal);
        Assert.Contains("not found", pass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(pass.Changes);
    }

    [Fact]
    public void Apply_UnexpectedWriteShape_ReportsUnsupported_AndCopiesInputBitIdentically()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        MutateMoveNext(input, static instructions =>
        {
            int write = FindWriteCall(instructions);
            instructions.Insert(write - 5, Instruction.Create(OpCodes.Nop));
        });
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("does not contain the expected main-save", pass.Reason, StringComparison.Ordinal);
        Assert.Empty(pass.Changes);
        Assert.NotNull(report.Output);
        Assert.Equal(inputHash, report.Output!.Sha256);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(report.Output.AssemblyPath));
    }

    [Fact]
    public void Apply_TwoCandidateWriteSites_ReportsUnsupported()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        MutateMoveNext(input, static instructions =>
        {
            int write = FindWriteCall(instructions);
            var copy = instructions.Skip(write - 9).Take(10).Select(CloneWithSameOperand).ToArray();
            for (int i = 0; i < copy.Length; i++)
            {
                instructions.Insert(write + 1 + i, copy[i]);
            }
        });

        GamePatchReport report = GamePatcher.Scan(input, new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("2 candidate save writes", pass.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_MissingCompressBuffer_ReportsUnsupported()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        MutateFixture(input, assembly =>
        {
            TypeDefinition zlib = assembly.MainModule.GetType("Ionic.Zlib.ZlibStream")!;
            MethodDefinition compress = zlib.Methods.Single(method => method.Name == "CompressBuffer");
            compress.Parameters.Add(new ParameterDefinition("extra", ParameterAttributes.None, assembly.MainModule.TypeSystem.Int32));
        });

        GamePatchReport report = GamePatcher.Scan(input, new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("Ionic.Zlib.ZlibStream.CompressBuffer(System.Byte[])", pass.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_ZlibSavesFlag_SelectsPassInAdditionToDefaultPasses_AndHelpDocumentsIt()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        (int helpExit, string helpOut, string helpErr) = RunCli("--help");
        Assert.Equal(0, helpExit);
        Assert.Equal(string.Empty, helpErr);
        Assert.Contains("--zlib-saves", helpOut, StringComparison.Ordinal);
        Assert.Contains(PassId, helpOut, StringComparison.Ordinal);

        (int listExit, string listOut, _) = RunCli("list");
        Assert.Equal(0, listExit);
        Assert.Contains("Available game patch passes (21):", listOut, StringComparison.Ordinal);
        Assert.Contains(PassId, listOut, StringComparison.Ordinal);

        string reportPath = workspace.PathOf("reports/zlib.json");
        (int exitCode, string stdout, string stderr) = RunCli("apply", "--game-dir", input, "--output-dir", workspace.PathOf("out"), "--zlib-saves", "--json", reportPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("Passes: 11 applied, 0 skipped, 0 unsupported", stdout, StringComparison.Ordinal);
        GamePatchReport? report = GamePatcherJson.Deserialize<GamePatchReport>(File.ReadAllText(reportPath));
        Assert.NotNull(report);
        Assert.Equal(11, report!.Passes.Count);
        Assert.Equal(GamePatchStatus.Applied, TestAssert.Pass(report, PassId).Status);
        Assert.True(report.Output!.Verified);

        // --zlib-saves combined with an explicit --pass list adds the zlib pass to that list.
        string reportPath2 = workspace.PathOf("reports/zlib-pass.json");
        (int exitCode2, string stdout2, string stderr2) = RunCli("apply", "--game-dir", input, "--output-dir", workspace.PathOf("out2"), "--pass", "stub-sdk", "--zlib-saves", "--json", reportPath2);
        Assert.Equal(0, exitCode2);
        Assert.Equal(string.Empty, stderr2);
        Assert.Contains("Passes: 2 applied, 0 skipped, 0 unsupported", stdout2, StringComparison.Ordinal);
        GamePatchReport? report2 = GamePatcherJson.Deserialize<GamePatchReport>(File.ReadAllText(reportPath2));
        Assert.NotNull(report2);
        Assert.Equal(["stub-sdk", PassId], report2!.Passes.Select(pass => pass.Id).ToArray());

        // Without the flag the default pass set does not include the zlib pass.
        string reportPath3 = workspace.PathOf("reports/plain.json");
        (int exitCode3, string stdout3, string stderr3) = RunCli("apply", "--game-dir", input, "--output-dir", workspace.PathOf("out3"), "--json", reportPath3);
        Assert.Equal(0, exitCode3);
        Assert.Equal(string.Empty, stderr3);
        Assert.Contains("Passes: 10 applied, 0 skipped, 0 unsupported", stdout3, StringComparison.Ordinal);
        GamePatchReport? report3 = GamePatcherJson.Deserialize<GamePatchReport>(File.ReadAllText(reportPath3));
        Assert.NotNull(report3);
        Assert.DoesNotContain(report3!.Passes, pass => pass.Id == PassId);
    }

    private static (int ExitCode, string StdOut, string StdErr) RunCli(params string[] args)
    {
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        int exitCode = CliApplication.Execute(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    private static void SetSaveStatics(PatchedAssembly assembly, string directory, string name, string payload)
    {
        assembly.SetStaticField(SaveGameType, "SaveDirectory", directory);
        assembly.SetStaticField(SaveGameType, "SaveName", name);
        assembly.SetStaticField(SaveGameType, "Payload", payload);
    }

    private static void RunSave(PatchedAssembly assembly, string name)
    {
        var enumerator = (IEnumerator)assembly.InvokeStatic(SaveGameType, "getSaveEnumerator")!;
        int steps = 0;
        while (enumerator.MoveNext())
        {
            steps++;
        }

        Assert.True(steps > 0);
        Assert.True(File.Exists(Path.Combine(assembly.GetStaticField(SaveGameType, "SaveDirectory")!.ToString()!, name, name)));
    }

    private static SaveGameSnapshot ReadSave(PatchedAssembly assembly, string name)
    {
        object?[] args = [name, null!, null!];
        object? loaded = PatchedAssembly.InvokeMethod(assembly.Type(SaveGameType), "TryReadSaveFile", isStatic: true, instance: null, args);
        if (loaded is null)
        {
            return new SaveGameSnapshot(string.Empty, false, args[2] as string ?? "(no error)");
        }

        Type type = loaded.GetType();
        return new SaveGameSnapshot(
            type.GetField("LoadedRoot")!.GetValue(loaded) as string ?? string.Empty,
            (bool)type.GetField("LoadedWithZlib")!.GetValue(loaded)!,
            args[2] as string);
    }

    private static int FindWriteCall(IList<Instruction> instructions) =>
        instructions.ToList().FindIndex(instruction => instruction.OpCode.Code == Code.Callvirt && instruction.Operand is MethodReference method && method.DeclaringType.FullName == "System.IO.Stream" && method.Name == "Write");

    private static Instruction CloneWithSameOperand(Instruction instruction) => instruction.Operand switch
    {
        FieldReference field => Instruction.Create(instruction.OpCode, field),
        MethodReference method => Instruction.Create(instruction.OpCode, method),
        null => Instruction.Create(instruction.OpCode),
        _ => throw new NotSupportedException($"Unsupported operand {instruction.Operand.GetType().Name} in fixture clone."),
    };

    private static void MutateMoveNext(string fixturePath, Action<IList<Instruction>> mutate)
    {
        MutateFixture(fixturePath, assembly =>
        {
            TypeDefinition stateMachine = assembly.MainModule.GetTypes().Single(type =>
                type.DeclaringType?.FullName == SaveGameType && type.Name.StartsWith("<getSaveEnumerator>d__", StringComparison.Ordinal));
            MethodDefinition moveNext = stateMachine.Methods.Single(method => method.Name == "MoveNext" && method.Parameters.Count == 0);
            mutate(moveNext.Body.Instructions);
        });
    }

    private static void MutateFixture(string fixturePath, Action<AssemblyDefinition> mutate)
    {
        byte[] bytes = File.ReadAllBytes(TestWorkspace.FixtureAssemblyPath);
        using var stream = new MemoryStream(bytes, writable: false);
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(stream, new ReaderParameters
        {
            ReadingMode = ReadingMode.Immediate,
            InMemory = true,
        });
        mutate(assembly);
        assembly.Write(fixturePath);
    }

    private sealed record SaveGameSnapshot(string Root, bool UsedZlib, string? Error);
}
