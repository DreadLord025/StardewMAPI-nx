using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Bcl;

/// <summary>
/// Disables memory-mapped file access in the mono-nx SDK <c>System.Reflection.Metadata.dll</c>.
/// <c>StreamMemoryBlockProvider.GetMemoryBlockImpl</c> maps any block larger than 16 KiB with
/// <c>MemoryMappedFile.CreateFromFile/CreateViewAccessor</c>; on Horizon that mapping fails with
/// <c>IOException</c> (observed when SpaceCore reads the embedded portable PDB of Stardew Valley.dll),
/// while the ordinary stream read path (<c>ReadMemoryBlockNoLock</c>) works. Replacing the
/// <c>_useMemoryMap</c> field load in the branch condition with <c>ldc.i4.0</c> routes every block
/// through the stream path. IL-only edit, type identity and public API unchanged.
/// </summary>
public static class SystemReflectionMetadataBclPatch
{
    public const string AssemblyName = "System.Reflection.Metadata";

    private const string ProviderTypeName = "System.Reflection.Internal.StreamMemoryBlockProvider";
    private const string MethodName = "GetMemoryBlockImpl";
    private const string UseMemoryMapFieldName = "_useMemoryMap";
    private const string StreamReadMethodName = "ReadMemoryBlockNoLock";

    public static BclPatchReport Apply(string inputAssembly, string outputAssembly)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputAssembly);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputAssembly);
        string inputPath = Path.GetFullPath(inputAssembly);
        string outputPath = Path.GetFullPath(outputAssembly);
        if (string.Equals(inputPath, outputPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return Failed(inputPath, $"Output path must differ from the input path; the input assembly is never modified: '{inputPath}'.");
        if (!File.Exists(inputPath))
            return Failed(inputPath, $"Input assembly not found: {inputPath}");

        byte[] inputBytes;
        try
        {
            inputBytes = File.ReadAllBytes(inputPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failed(inputPath, $"Failed to read '{inputPath}': {ex.Message}");
        }

        try
        {
            using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(
                new MemoryStream(inputBytes, writable: false),
                new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true, ReadSymbols = false });
            ModuleDefinition module = assembly.MainModule;
            if ((module.Attributes & ModuleAttributes.ILOnly) == 0)
                return Failed(inputPath, $"Assembly '{inputPath}' is not IL-only (Attributes={module.Attributes}); only the mono-nx SDK IL-only System.Reflection.Metadata.dll is supported.");

            TypeDefinition? provider = module.GetType(ProviderTypeName);
            if (provider is null)
                return Failed(inputPath, $"Type '{ProviderTypeName}' was not found in this assembly.");
            MethodDefinition? method = provider.Methods.FirstOrDefault(m =>
                string.Equals(m.Name, MethodName, StringComparison.Ordinal) && !m.IsStatic && m.HasBody &&
                m.Parameters.Count == 2 && m.Parameters.All(p => p.ParameterType.FullName == "System.Int32"));
            if (method is null)
                return Failed(inputPath, $"Method '{ProviderTypeName}.{MethodName}(int, int)' was not found in this assembly.");

            FieldReference? mapField = provider.Fields.FirstOrDefault(f => f.Name == UseMemoryMapFieldName);
            if (mapField is null)
                return Failed(inputPath, $"Field '{ProviderTypeName}.{UseMemoryMapFieldName}' was not found in this assembly.");

            var edits = new List<BclPatchChange>();
            var instructions = method.Body.Instructions;
            for (int i = 0; i < instructions.Count; i++)
            {
                Instruction instruction = instructions[i];
                if (instruction.Operand is FieldReference field &&
                    field.Name == UseMemoryMapFieldName &&
                    (instruction.OpCode.Code is Code.Ldfld or Code.Ldflda))
                {
                    // The condition is `if (_useMemoryMap && size > 16384)`: the ldfld is preceded by ldarg.0
                    // (this). Replacing only ldfld with ldc.i4.0 would leave `this` on the stack and produce
                    // invalid IL (mono-aot-cross then skips the method -> ExecutionEngineException at runtime),
                    // so neutralize the preceding ldarg.0 too.
                    Instruction? previous = i > 0 ? instructions[i - 1] : null;
                    bool previousIsThis = previous is not null &&
                        (previous.OpCode.Code == Code.Ldarg_0 ||
                         (previous.OpCode.Code == Code.Ldarg && previous.Operand is ParameterDefinition pd && pd.Index == 0) ||
                         (previous.OpCode.Code == Code.Ldarg && previous.Operand is int idx && idx == 0));
                    if (!previousIsThis)
                    {
                        return Failed(inputPath, $"Unexpected IL shape in '{ProviderTypeName}.{MethodName}': ldfld {UseMemoryMapFieldName} at IL_{instruction.Offset:x4} is not preceded by ldarg.0.");
                    }

                    int offset = instruction.Offset;
                    previous!.OpCode = OpCodes.Nop;
                    previous.Operand = null;
                    instruction.OpCode = OpCodes.Ldc_I4_0;
                    instruction.Operand = null;
                    edits.Add(new BclPatchChange(
                        ProviderTypeName + "." + MethodName,
                        "disable MemoryMappedFile block (force stream read path)",
                        $"replaced ldarg.0/ldfld {UseMemoryMapFieldName} at IL_{offset:x4} with nop/ldc.i4.0"));
                }
            }

            if (edits.Count == 0)
            {
                // Marker: no _useMemoryMap load remains in the method; copy and verify atomically.
                IReadOnlyList<string> alreadyErrors = BclAtomicOutput.WriteVerifiedAtomically(
                    outputPath,
                    temp => File.WriteAllBytes(temp, inputBytes),
                    Verify,
                    out byte[]? alreadyBytes);
                if (alreadyErrors.Count > 0)
                {
                    return Failed(inputPath, [.. alreadyErrors]);
                }
                return new BclPatchReport(inputPath, outputPath, BclPatchStatus.AlreadyPatched, Verified: true, ComputeSha256(alreadyBytes!), alreadyBytes!.LongLength, [], []);
            }

            using var buffer = new MemoryStream();
            assembly.Write(buffer, new WriterParameters { WriteSymbols = false });
            byte[] patchedBytes = buffer.ToArray();
            IReadOnlyList<string> verifyErrors = BclAtomicOutput.WriteVerifiedAtomically(
                outputPath,
                temp => File.WriteAllBytes(temp, patchedBytes),
                Verify,
                out byte[]? patchedOutputBytes);
            if (verifyErrors.Count > 0)
            {
                return Failed(inputPath, [.. verifyErrors]);
            }

            return new BclPatchReport(
                inputPath,
                outputPath,
                BclPatchStatus.Applied,
                Verified: true,
                ComputeSha256(patchedOutputBytes!),
                patchedOutputBytes!.LongLength,
                edits,
                []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or NotSupportedException or ArgumentException)
        {
            return Failed(inputPath, $"Failed to patch '{inputPath}': {ex.Message}");
        }
    }

    public static IReadOnlyList<string> Verify(string assemblyPath)
    {
        var errors = new List<string>();
        try
        {
            using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(assemblyPath, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true, ReadSymbols = false });
            TypeDefinition? provider = assembly.MainModule.GetType(ProviderTypeName);
            MethodDefinition? method = provider?.Methods.FirstOrDefault(m => m.Name == MethodName && m.Parameters.Count == 2);
            if (provider is null || method is null || !method.HasBody)
            {
                errors.Add($"Verify: {ProviderTypeName}.{MethodName} missing from {assemblyPath}");
                return errors;
            }
            if (method.Body.Instructions.Any(i => i.Operand is FieldReference f && f.Name == UseMemoryMapFieldName))
                errors.Add($"Verify: {ProviderTypeName}.{MethodName} still loads {UseMemoryMapFieldName}");
            if (!method.Body.Instructions.Any(i => i.Operand is MethodReference mr && mr.Name == StreamReadMethodName))
                errors.Add($"Verify: {ProviderTypeName}.{MethodName} no longer calls {StreamReadMethodName}");
        }
        catch (Exception ex)
        {
            errors.Add($"Verify: could not read '{assemblyPath}': {ex.Message}");
        }
        return errors;
    }

    private static BclPatchReport Failed(string inputPath, string error) => Failed(inputPath, [error]);

    private static BclPatchReport Failed(string inputPath, IReadOnlyList<string> errors) => new(inputPath, null, BclPatchStatus.Failed, Verified: false, null, 0, [], errors);

    private static string ComputeSha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
