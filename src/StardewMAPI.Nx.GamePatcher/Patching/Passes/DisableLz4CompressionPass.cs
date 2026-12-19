using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Pass 9: removes the native LZ4 dependency (report G8). Program..cctor constructs the game's own
/// NullNetCompression instead of LZ4NetCompression, LZ4NetCompression methods become pass-through stubs
/// identical to NullNetCompression, and the LWJGL.LZ4 liblwjgl_lz4 P/Invoke declarations are converted to
/// managed stubs (and the native module reference removed), so no native LZ4 library is imported or called.
/// </summary>
internal sealed class DisableLz4CompressionPass : IGamePatchPass
{
    private const string ProgramType = "StardewValley.Program";
    private const string NetCompressionInterfaceType = "StardewValley.Network.Compress.INetCompression";
    private const string Lz4NetCompressionType = "StardewValley.Network.Compress.LZ4NetCompression";
    private const string NullNetCompressionType = "StardewValley.Network.Compress.NullNetCompression";
    private const string LwjglLz4Type = "LWJGL.LZ4";
    private const string Lz4NativeLibrary = "liblwjgl_lz4";

    private static readonly string[] NativeLz4Methods =
    [
        "lwjgl_compressBound",
        "lwjgl_compress_default",
        "lwjgl_decompress_safe",
    ];

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.DisableLz4CompressionId,
        "Disable native LZ4 network compression (use NullNetCompression)",
        "Replaces the newobj LZ4NetCompression..ctor() in StardewValley.Program..cctor with NullNetCompression..ctor() (the game's own pass-through compression), rewrites LZ4NetCompression.CompressAbove/DecompressBytes/TryDecompressStream to pass-through stubs and converts the LWJGL.LZ4 liblwjgl_lz4 P/Invoke declarations into managed ldc.i4.0 stubs, removing the liblwjgl_lz4 module reference.",
        "StardewValley.Program..cctor(); StardewValley.Network.Compress.LZ4NetCompression.CompressAbove/DecompressBytes/TryDecompressStream; LWJGL.LZ4 liblwjgl_lz4 P/Invokes",
        GamePatchRisk.Medium,
        "Network messages are sent uncompressed, matching the game's own NullNetCompression fallback (also selected by the ToggleNetCompression debug command). Single-player does not need compression; multiplayer and SDK sockets are out of scope. LZ4NetCompression and LWJGL.LZ4 remain in metadata as pass-through managed stubs; no native liblwjgl_lz4 import remains in the assembly.");

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        TypeDefinition? program = module.GetType(ProgramType);
        if (program is null)
        {
            return execution.Skipped($"Target type '{ProgramType}' was not found in this assembly.");
        }

        MethodDefinition? staticConstructor = CecilMatch.FindMethod(program, ".cctor", static method => method.IsStatic && method.Parameters.Count == 0);
        if (staticConstructor is null)
        {
            return execution.Skipped($"Target method '{ProgramType}..cctor()' was not found in this assembly.");
        }

        if (!staticConstructor.HasBody)
        {
            return execution.Unsupported("Program..cctor() has no IL body.");
        }

        TypeDefinition? lz4Type = module.GetType(Lz4NetCompressionType);
        if (lz4Type is null)
        {
            return execution.Skipped($"Target type '{Lz4NetCompressionType}' was not found in this assembly.");
        }

        TypeDefinition? nullCompressionType = module.GetType(NullNetCompressionType);
        if (nullCompressionType is null)
        {
            return execution.Unsupported($"Helper type '{NullNetCompressionType}' was not found; cannot redirect Program..cctor away from LZ4NetCompression.");
        }

        TypeDefinition? lwjglType = module.GetType(LwjglLz4Type);
        if (lwjglType is null)
        {
            return execution.Skipped($"Target type '{LwjglLz4Type}' was not found in this assembly.");
        }

        if (!CecilMatch.ImplementsInterface(nullCompressionType, NetCompressionInterfaceType))
        {
            return execution.Unsupported($"Helper type '{NullNetCompressionType}' does not implement '{NetCompressionInterfaceType}'; refusing to patch.");
        }

        MethodDefinition? nullConstructor = CecilMatch.FindMethod(
            nullCompressionType,
            ".ctor",
            static method => !method.IsStatic && method.Parameters.Count == 0);
        if (nullConstructor is null)
        {
            return execution.Unsupported($"Helper type '{NullNetCompressionType}' has no parameterless constructor; refusing to patch.");
        }

        if (!CecilMatch.ImplementsInterface(lz4Type, NetCompressionInterfaceType))
        {
            return execution.Unsupported($"Target type '{Lz4NetCompressionType}' does not implement '{NetCompressionInterfaceType}'; refusing to patch.");
        }

        // Program..cctor must construct either LZ4NetCompression (original) or NullNetCompression (already patched)
        // and store it into Program.defaultCompression.
        Mono.Collections.Generic.Collection<Instruction> cctorInstructions = staticConstructor.Body.Instructions;
        Instruction? lz4ConstructorCall = null;
        Instruction? nullConstructorCall = null;
        foreach (Instruction instruction in cctorInstructions)
        {
            if (instruction.OpCode.Code != Code.Newobj || instruction.Operand is not MethodReference constructor)
            {
                continue;
            }

            if (constructor.Parameters.Count != 0 || constructor.Name != ".ctor")
            {
                continue;
            }

            if (constructor.DeclaringType.FullName == Lz4NetCompressionType)
            {
                if (lz4ConstructorCall is not null)
                {
                    return execution.Unsupported("Program..cctor constructs LZ4NetCompression more than once; refusing to patch.");
                }

                lz4ConstructorCall = instruction;
            }
            else if (constructor.DeclaringType.FullName == NullNetCompressionType)
            {
                if (nullConstructorCall is not null)
                {
                    return execution.Unsupported("Program..cctor constructs NullNetCompression more than once; refusing to patch.");
                }

                nullConstructorCall = instruction;
            }
        }

        if (lz4ConstructorCall is not null && nullConstructorCall is not null)
        {
            return execution.Unsupported("Program..cctor constructs both LZ4NetCompression and NullNetCompression; refusing to patch the wrong one.");
        }

        Instruction? compressionConstruction = lz4ConstructorCall ?? nullConstructorCall;
        if (compressionConstruction is null)
        {
            return execution.Unsupported("Program..cctor does not construct LZ4NetCompression in the expected shape; refusing to patch.");
        }

        int constructionIndex = cctorInstructions.IndexOf(compressionConstruction);
        int storeIndex = constructionIndex + 1;
        while (storeIndex < cctorInstructions.Count && cctorInstructions[storeIndex].OpCode.Code == Code.Nop)
        {
            storeIndex++;
        }

        bool storesDefaultCompression = storeIndex < cctorInstructions.Count
            && cctorInstructions[storeIndex].OpCode.Code == Code.Stsfld
            && cctorInstructions[storeIndex].Operand is FieldReference storedField
            && storedField.DeclaringType.FullName == ProgramType
            && storedField.Name == "defaultCompression";
        if (!storesDefaultCompression)
        {
            return execution.Unsupported("Program..cctor does not store the compression instance into Program.defaultCompression in the expected shape; refusing to patch.");
        }

        bool cctorAlreadyPatched = nullConstructorCall is not null;

        MethodDefinition? compressAbove = FindLz4Method(lz4Type, "CompressAbove", static method =>
            method.ReturnType.FullName == "System.Byte[]"
            && method.Parameters.Count == 2
            && method.Parameters[0].ParameterType.FullName == "System.Byte[]"
            && method.Parameters[1].ParameterType.MetadataType == MetadataType.Int32);
        MethodDefinition? decompressBytes = FindLz4Method(lz4Type, "DecompressBytes", static method =>
            method.ReturnType.FullName == "System.Byte[]"
            && method.Parameters.Count == 1
            && method.Parameters[0].ParameterType.FullName == "System.Byte[]");
        MethodDefinition? tryDecompressStream = FindLz4Method(lz4Type, "TryDecompressStream", static method =>
            method.ReturnType.MetadataType == MetadataType.Boolean
            && method.Parameters.Count == 2
            && method.Parameters[0].ParameterType.FullName == "System.IO.Stream"
            && method.Parameters[1].ParameterType is ByReferenceType byReference
            && byReference.ElementType.FullName == "System.Byte[]");
        if (compressAbove is null || decompressBytes is null || tryDecompressStream is null)
        {
            return execution.Unsupported(
                "LZ4NetCompression does not have the expected methods CompressAbove(byte[], int), DecompressBytes(byte[]) and TryDecompressStream(Stream, out byte[]); refusing to patch.");
        }

        if (!compressAbove.HasBody || !decompressBytes.HasBody || !tryDecompressStream.HasBody)
        {
            return execution.Unsupported("An LZ4NetCompression target method has no IL body; refusing to patch.");
        }

        bool compressPatched = CecilMatch.IsLdarg1Ret(compressAbove);
        bool decompressPatched = CecilMatch.IsLdarg1Ret(decompressBytes);
        bool streamPatched = CecilMatch.IsFalseNullOutRet(tryDecompressStream);

        // Validate every expected liblwjgl_lz4 P/Invoke declaration before editing anything.
        var pendingNativeStubs = new List<(MethodDefinition Method, string EntryPoint)>();
        foreach (string nativeName in NativeLz4Methods)
        {
            MethodDefinition? nativeMethod = CecilMatch.FindMethod(
                lwjglType,
                nativeName,
                static method => method.IsStatic && method.ReturnType.MetadataType == MetadataType.Int32);
            if (nativeMethod is null)
            {
                return execution.Unsupported($"LWJGL.LZ4.{nativeName} was not found with the expected static int signature; refusing to patch.");
            }

            if (nativeMethod.HasPInvokeInfo)
            {
                string moduleName = nativeMethod.PInvokeInfo?.Module?.Name ?? string.Empty;
                if (!string.Equals(moduleName, Lz4NativeLibrary, StringComparison.OrdinalIgnoreCase))
                {
                    return execution.Unsupported($"LWJGL.LZ4.{nativeName} imports unexpected native library '{moduleName}'; refusing to patch.");
                }

                string entryPoint = nativeMethod.PInvokeInfo?.EntryPoint ?? nativeName;
                pendingNativeStubs.Add((nativeMethod, entryPoint));
            }
            else if (!CecilMatch.IsLdcI4ZeroRet(nativeMethod))
            {
                return execution.Unsupported($"LWJGL.LZ4.{nativeName} has an unexpected managed body; refusing to patch.");
            }
        }

        List<MethodDefinition> unexpectedNativePInvokes = lwjglType.Methods
            .Where(method => method.HasPInvokeInfo
                && string.Equals(method.PInvokeInfo?.Module?.Name, Lz4NativeLibrary, StringComparison.OrdinalIgnoreCase)
                && !NativeLz4Methods.Contains(method.Name, StringComparer.Ordinal))
            .ToList();
        if (unexpectedNativePInvokes.Count > 0)
        {
            return execution.Unsupported(
                $"LWJGL.LZ4 contains unexpected liblwjgl_lz4 P/Invoke method(s): {string.Join(", ", unexpectedNativePInvokes.Select(method => method.Name))}; refusing to patch.");
        }

        bool nativeModuleReferencePresent = module.ModuleReferences
            .Any(reference => string.Equals(reference.Name, Lz4NativeLibrary, StringComparison.OrdinalIgnoreCase));

        bool anyPendingMethodEdit = !cctorAlreadyPatched
            || !compressPatched
            || !decompressPatched
            || !streamPatched
            || pendingNativeStubs.Count > 0;
        if (!anyPendingMethodEdit)
        {
            return execution.Skipped(
                "Already patched: Program..cctor uses NullNetCompression, LZ4NetCompression methods are pass-through stubs and LWJGL.LZ4 has no liblwjgl_lz4 P/Invoke imports.");
        }

        int editCount = 0;
        if (!cctorAlreadyPatched && lz4ConstructorCall is not null)
        {
            execution.CommitEdit(
                staticConstructor,
                "Replace newobj LZ4NetCompression::.ctor() with newobj NullNetCompression::.ctor() so Program.defaultCompression/netCompression use the built-in pass-through compression.",
                editor => editor.SetOperand(lz4ConstructorCall, nullConstructor));
            execution.AddDetail("Program.defaultCompression and Program.netCompression are initialized to NullNetCompression (the game's own no-compression implementation).");
            editCount++;
        }

        if (!compressPatched)
        {
            execution.CommitEdit(
                compressAbove,
                "Replace LZ4NetCompression.CompressAbove(byte[], int) with 'ldarg.1; ret' (return the input buffer unchanged, no LZ4.CompressBound/CompressDefault call).",
                static editor => editor.ReplaceBody(Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Ret)));
            execution.AddDetail("LZ4NetCompression.CompressAbove returns the input array unchanged, matching NullNetCompression.CompressAbove.");
            editCount++;
        }

        if (!decompressPatched)
        {
            execution.CommitEdit(
                decompressBytes,
                "Replace LZ4NetCompression.DecompressBytes(byte[]) with 'ldarg.1; ret' (return the input buffer unchanged, no LZ4.DecompressSafe call).",
                static editor => editor.ReplaceBody(Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Ret)));
            execution.AddDetail("LZ4NetCompression.DecompressBytes returns the input array unchanged, matching NullNetCompression.DecompressBytes.");
            editCount++;
        }

        if (!streamPatched)
        {
            execution.CommitEdit(
                tryDecompressStream,
                "Replace LZ4NetCompression.TryDecompressStream(Stream, out byte[]) with 'ldarg.2; ldnull; stind.ref; ldc.i4.0; ret' (no compressed header, matching NullNetCompression).",
                static editor => editor.ReplaceBody(
                    Instruction.Create(OpCodes.Ldarg_2),
                    Instruction.Create(OpCodes.Ldnull),
                    Instruction.Create(OpCodes.Stind_Ref),
                    Instruction.Create(OpCodes.Ldc_I4_0),
                    Instruction.Create(OpCodes.Ret)));
            execution.AddDetail("LZ4NetCompression.TryDecompressStream reports no compressed payload and sets the output to null, matching NullNetCompression.");
            editCount++;
        }

        foreach ((MethodDefinition nativeMethod, string entryPoint) in pendingNativeStubs)
        {
            execution.CommitEdit(
                nativeMethod,
                $"Convert LWJGL.LZ4.{nativeMethod.Name} P/Invoke declaration ({Lz4NativeLibrary}::{entryPoint}) into a managed 'ldc.i4.0; ret' stub (removes the native import).",
                static editor => editor.ReplacePInvokeBody(
                    Instruction.Create(OpCodes.Ldc_I4_0),
                    Instruction.Create(OpCodes.Ret)));
            editCount++;
        }

        if (pendingNativeStubs.Count > 0 || nativeModuleReferencePresent)
        {
            bool stillImportsNativeLibrary = module.GetTypes().Any(type => type.Methods.Any(method =>
                method.HasPInvokeInfo
                && string.Equals(method.PInvokeInfo?.Module?.Name, Lz4NativeLibrary, StringComparison.OrdinalIgnoreCase)));
            if (!stillImportsNativeLibrary)
            {
                foreach (ModuleReference reference in module.ModuleReferences
                    .Where(reference => string.Equals(reference.Name, Lz4NativeLibrary, StringComparison.OrdinalIgnoreCase))
                    .ToList())
                {
                    module.ModuleReferences.Remove(reference);
                }

                execution.AddDetail($"Removed the '{Lz4NativeLibrary}' module reference; the assembly no longer has any P/Invoke import for native LZ4.");
            }
        }

        if (pendingNativeStubs.Count > 0)
        {
            execution.AddDetail($"{pendingNativeStubs.Count} LWJGL.LZ4 P/Invoke declaration(s) converted to managed stubs returning 0. The public LWJGL.LZ4 wrapper methods remain but only call those managed stubs.");
        }

        return execution.Applied(
            $"{editCount} edit(s): Program..cctor now uses NullNetCompression, LZ4NetCompression methods are pass-through stubs and {pendingNativeStubs.Count} liblwjgl_lz4 P/Invoke declaration(s) were converted to managed stubs. Native LZ4 is no longer imported or called.");
    }

    private static MethodDefinition? FindLz4Method(
        TypeDefinition type,
        string name,
        Func<MethodDefinition, bool> predicate)
    {
        List<MethodDefinition> candidates = type.Methods
            .Where(method => method.Name == name && !method.IsStatic && predicate(method))
            .ToList();
        return candidates.Count == 1 ? candidates[0] : null;
    }
}
