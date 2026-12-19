using Mono.Cecil;
using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class Lz4PassTests
{
    [Fact]
    public void Scan_Lz4Pass_ReportsAvailableWithSevenChanges()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        GamePatchReport report = GamePatcher.Scan(input);

        GamePatchResult pass = TestAssert.Pass(report, "disable-lz4-compression");
        Assert.Equal(GamePatchStatus.Available, pass.Status);
        Assert.Equal(7, pass.Changes.Count);
        Assert.Contains(pass.Changes, change => change.Method == "StardewValley.Program::.cctor()");
        Assert.Contains(pass.Changes, change => change.Method.StartsWith("StardewValley.Network.Compress.LZ4NetCompression::CompressAbove(", StringComparison.Ordinal));
        Assert.Contains(pass.Changes, change => change.Method.StartsWith("StardewValley.Network.Compress.LZ4NetCompression::DecompressBytes(", StringComparison.Ordinal));
        Assert.Contains(pass.Changes, change => change.Method.StartsWith("StardewValley.Network.Compress.LZ4NetCompression::TryDecompressStream(", StringComparison.Ordinal));
        Assert.Equal(3, pass.Changes.Count(change => change.Method.StartsWith("LWJGL.LZ4::lwjgl_", StringComparison.Ordinal)));
    }

    [Fact]
    public void Apply_Lz4Pass_PatchesCctorCompressionMethodsAndRemovesNativeImport()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(
            input,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { PassIds = ["disable-lz4-compression"] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.Equal(7, pass.Changes.Count);
        Assert.Contains(pass.Details, detail => detail.Contains("NullNetCompression", StringComparison.Ordinal));
        Assert.Contains(pass.Details, detail => detail.Contains("liblwjgl_lz4", StringComparison.Ordinal));
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
        Assert.NotNull(report.Output);
        Assert.True(report.Output!.Verified);

        string outputPath = report.Output.AssemblyPath;
        Assert.Equal(
            ["ldarg.1", "ret"],
            TestAssert.ReadMethodBody(outputPath, "StardewValley.Network.Compress.LZ4NetCompression", "CompressAbove", 2).ToArray());
        Assert.Equal(
            ["ldarg.1", "ret"],
            TestAssert.ReadMethodBody(outputPath, "StardewValley.Network.Compress.LZ4NetCompression", "DecompressBytes", 1).ToArray());
        Assert.Equal(
            ["ldarg.2", "ldnull", "stind.ref", "ldc.i4.0", "ret"],
            TestAssert.ReadMethodBody(outputPath, "StardewValley.Network.Compress.LZ4NetCompression", "TryDecompressStream", 2).ToArray());
        Assert.Equal(["ldc.i4.0", "ret"], TestAssert.ReadMethodBody(outputPath, "LWJGL.LZ4", "lwjgl_compressBound", 3).ToArray());
        Assert.Equal(["ldc.i4.0", "ret"], TestAssert.ReadMethodBody(outputPath, "LWJGL.LZ4", "lwjgl_compress_default", 6).ToArray());
        Assert.Equal(["ldc.i4.0", "ret"], TestAssert.ReadMethodBody(outputPath, "LWJGL.LZ4", "lwjgl_decompress_safe", 6).ToArray());

        using AssemblyDefinition output = AssemblyDefinition.ReadAssembly(outputPath, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true });
        ModuleDefinition module = output.MainModule;
        TypeDefinition lwjgl = module.GetType("LWJGL.LZ4")!;
        Assert.DoesNotContain(lwjgl.Methods, method => method.HasPInvokeInfo);
        Assert.DoesNotContain(module.ModuleReferences, reference => reference.Name == "liblwjgl_lz4");
        Assert.Contains(module.GetType("LWJGL.LZ4")!.Methods, method => method.Name == "CompressBound" && method.HasBody);
    }

    [Fact]
    public void Apply_Lz4Pass_Twice_SecondRunSkipsAlreadyPatched()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        GamePatchReport first = GamePatcher.Apply(
            input,
            workspace.PathOf("out1"),
            new GamePatcherApplyOptions { PassIds = ["disable-lz4-compression"] });
        Assert.Empty(first.Errors);

        GamePatchReport second = GamePatcher.Apply(
            first.Output!.AssemblyPath,
            workspace.PathOf("out2"),
            new GamePatcherApplyOptions { PassIds = ["disable-lz4-compression"] });

        Assert.Empty(second.Errors);
        GamePatchResult pass = Assert.Single(second.Passes);
        Assert.Equal(GamePatchStatus.Skipped, pass.Status);
        Assert.Contains("already patched", pass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(pass.Changes);
        Assert.Equal(first.Output.Sha256, second.Output!.Sha256);
    }

    [Fact]
    public void Apply_Lz4Pass_RemovedProgramType_ReportsSkipped()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        FixtureMutations.RemoveProgramType(input);
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(
            input,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { PassIds = ["disable-lz4-compression"] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Skipped, pass.Status);
        Assert.Contains("StardewValley.Program", pass.Reason, StringComparison.Ordinal);
        Assert.Contains("not found", pass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(pass.Changes);
        Assert.Equal(inputHash, report.Output!.Sha256);
    }

    [Fact]
    public void Apply_Lz4Pass_UnexpectedCompressAboveSignature_ReportsUnsupported()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        FixtureMutations.AddLz4CompressAboveParameter(input);
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(
            input,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { PassIds = ["disable-lz4-compression"] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("LZ4NetCompression", pass.Reason, StringComparison.Ordinal);
        Assert.Empty(pass.Changes);
        Assert.Equal(inputHash, report.Output!.Sha256);
    }

    [Fact]
    public void Apply_Lz4Pass_UnexpectedNativeLibrary_ReportsUnsupported()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        FixtureMutations.ChangeLz4NativeLibrary(input);
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(
            input,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { PassIds = ["disable-lz4-compression"] });

        Assert.Empty(report.Errors);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Contains("unexpected native library", pass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(pass.Changes);
        Assert.Equal(inputHash, report.Output!.Sha256);
    }

    [Fact]
    public void OriginalFixture_ProgramUsesLz4NetCompression_AndDeclaresNativeImports()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        using PatchedAssembly fixture = PatchedAssembly.Load(input);

        object? defaultCompression = fixture.GetStaticField("StardewValley.Program", "defaultCompression");
        object? netCompression = fixture.GetStaticField("StardewValley.Program", "netCompression");
        Assert.NotNull(defaultCompression);
        Assert.Equal("StardewValley.Network.Compress.LZ4NetCompression", defaultCompression!.GetType().FullName);
        Assert.Same(defaultCompression, netCompression);

        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(input, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true });
        TypeDefinition lwjgl = assembly.MainModule.GetType("LWJGL.LZ4")!;
        Assert.Equal(3, lwjgl.Methods.Count(method => method.HasPInvokeInfo && method.PInvokeInfo!.Module.Name == "liblwjgl_lz4"));
        Assert.Contains(assembly.MainModule.ModuleReferences, reference => reference.Name == "liblwjgl_lz4");
    }

    [Fact]
    public void Patched_Lz4Pass_UsesNullNetCompressionAndManagedStubsOnly()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        GamePatchReport report = GamePatcher.Apply(
            input,
            workspace.PathOf("out"),
            new GamePatcherApplyOptions { PassIds = ["disable-lz4-compression"] });
        Assert.Empty(report.Errors);
        using PatchedAssembly patched = PatchedAssembly.Load(report.Output!.AssemblyPath);

        object? defaultCompression = patched.GetStaticField("StardewValley.Program", "defaultCompression");
        object? netCompression = patched.GetStaticField("StardewValley.Program", "netCompression");
        Assert.NotNull(defaultCompression);
        Assert.Equal("StardewValley.Network.Compress.NullNetCompression", defaultCompression!.GetType().FullName);
        Assert.Same(defaultCompression, netCompression);

        // LZ4NetCompression itself is now a pass-through stub identical to NullNetCompression.
        object lz4 = patched.CreateInstance("StardewValley.Network.Compress.LZ4NetCompression");
        byte[] payload = [1, 2, 3, 4];
        object? compressed = patched.Invoke(lz4, "CompressAbove", payload, 1);
        Assert.Same(payload, compressed);
        object? decompressed = patched.Invoke(lz4, "DecompressBytes", payload);
        Assert.Same(payload, decompressed);
        object?[] streamArgs = [null, null];
        Assert.False((bool)patched.Invoke(lz4, "TryDecompressStream", streamArgs)!);
        Assert.Null(streamArgs[1]);
        Assert.Equal(0, patched.GetStaticInt("StardewValley.Network.Compress.LZ4NetCompression", "CompressAboveCalls"));
        Assert.Equal(0, patched.GetStaticInt("StardewValley.Network.Compress.LZ4NetCompression", "DecompressBytesCalls"));
        Assert.Equal(0, patched.GetStaticInt("StardewValley.Network.Compress.LZ4NetCompression", "TryDecompressStreamCalls"));

        // The former P/Invoke declarations are managed stubs returning 0 and never reach a native library.
        Type lwjgl = patched.Type("LWJGL.LZ4");
        Assert.Equal(0, PatchedAssembly.InvokeMethod(lwjgl, "lwjgl_compressBound", isStatic: true, instance: null, args: [IntPtr.Zero, IntPtr.Zero, 16]));
        Assert.Equal(0, PatchedAssembly.InvokeMethod(lwjgl, "lwjgl_compress_default", isStatic: true, instance: null, args: [IntPtr.Zero, IntPtr.Zero, payload, IntPtr.Zero, 0, payload.Length]));
        Assert.Equal(0, PatchedAssembly.InvokeMethod(lwjgl, "lwjgl_decompress_safe", isStatic: true, instance: null, args: [IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, payload, 0, payload.Length]));
        Assert.Equal(0, patched.GetStaticInt("LWJGL.LZ4", "CompressBoundCalls"));
        Assert.Equal(0, patched.GetStaticInt("LWJGL.LZ4", "CompressDefaultCalls"));
        Assert.Equal(0, patched.GetStaticInt("LWJGL.LZ4", "DecompressSafeCalls"));

        // Public LWJGL.LZ4 wrapper methods call only the managed stubs.
        Assert.Equal(0, patched.InvokeStatic("LWJGL.LZ4", "CompressBound", 16));
        Assert.Equal(0, patched.InvokeStatic("LWJGL.LZ4", "CompressDefault", payload, IntPtr.Zero, 0, payload.Length));
        Assert.Equal(0, patched.InvokeStatic("LWJGL.LZ4", "DecompressSafe", IntPtr.Zero, payload, 0, payload.Length));
        Assert.Equal(1, patched.GetStaticInt("LWJGL.LZ4", "CompressBoundCalls"));
        Assert.Equal(1, patched.GetStaticInt("LWJGL.LZ4", "CompressDefaultCalls"));
        Assert.Equal(1, patched.GetStaticInt("LWJGL.LZ4", "DecompressSafeCalls"));
    }
}
