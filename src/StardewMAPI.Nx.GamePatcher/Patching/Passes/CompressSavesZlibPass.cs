using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Compresses the main save file with the game's own <c>Ionic.Zlib.ZlibStream.CompressBuffer(byte[])</c> so saves match
/// the official Switch format (zlib main save, plain-XML <c>SaveGameInfo</c>). Inserts
/// <c>buffer1 = ZlibStream.CompressBuffer(buffer1)</c> before the single
/// <c>fstream.Write(buffer1, 0, buffer1.Length)</c> in <c>StardewValley.SaveGame/&lt;getSaveEnumerator&gt;d__*::MoveNext()</c>;
/// the reader (<c>SaveGame.TryReadSaveFile</c>) already auto-detects a <c>0x78</c> first byte and inflates with
/// <c>Ionic.Zlib.ZlibStream</c>, so plain-XML and zlib saves both load. Opt-in: not part of the default pass set until a
/// hardware save+reload round-trip passes.
/// </summary>
internal sealed class CompressSavesZlibPass : IOptInPatchPass
{
    internal const string SaveGameTypeName = "StardewValley.SaveGame";
    internal const string StateMachineTypePrefix = "<getSaveEnumerator>d__";
    internal const string MoveNextMethodName = "MoveNext";
    internal const string ZlibStreamTypeName = "Ionic.Zlib.ZlibStream";
    internal const string CompressBufferMethodName = "CompressBuffer";
    internal const string SaveSerializerTypeName = "StardewValley.SaveSerialization.SaveSerializer";
    internal const string StreamTypeName = "System.IO.Stream";
    internal const string ZlibFallbackReaderTypeName = "StardewMAPI.Nx.Diagnostics.SaveFallbackReader";
    internal const string ZlibFallbackReaderMethodName = "Deserialize";
    internal const string LoadGameMenuTypeName = "StardewValley.Menus.LoadGameMenu";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.CompressSavesZlibId,
        "Compress main save file with zlib (official Switch save format)",
        "Inserts 'buffer1 = Ionic.Zlib.ZlibStream.CompressBuffer(buffer1);' before the main-save 'fstream.Write(buffer1, 0, buffer1.Length)' in StardewValley.SaveGame/<getSaveEnumerator>d__*::MoveNext(), so the main save file is written as a zlib stream (first byte 0x78, ~30x smaller: 3.0 MB XML -> ~90 KB) like the official Switch game. SaveGameInfo, the temp-file renames and the _old backups stay unchanged (SaveGameInfo remains plain XML). SaveGame.TryReadSaveFile already peeks the first byte and inflates with Ionic.Zlib.ZlibStream when it is 120 (0x78), so plain-XML saves, _old backups and zlib saves all load.",
        "StardewValley.SaveGame/<getSaveEnumerator>d__*::MoveNext() (the single main-save fstream.Write(buffer1, 0, buffer1.Length) call site; 1.6.15: <getSaveEnumerator>d__94::MoveNext, 822 instructions, write at IL_09bf..IL_09d4)",
        GamePatchRisk.Medium,
        "Opt-in: selected only with --zlib-saves (or --pass compress-saves-zlib); left out of the default pass set until a hardware save+reload round-trip passes. CompressBuffer lives in the same assembly (AOT-compiled with it) and uses CompressionLevel 9, so the output header is 78 DA rather than the official 78 9C (level 6); both are standard zlib and the reader only checks the first byte (0x78). Existing plain-XML saves stay readable. A save written by this pass cannot be read by game builds that lack the 0x78 auto-detect (pre-1.6 Switch builds, older desktop builds); the desktop probe's LoadProbe accepts the same 0x78 branch.");

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        TypeDefinition? saveGame = module.GetType(SaveGameTypeName);
        if (saveGame is null)
        {
            return execution.Skipped($"Target type '{SaveGameTypeName}' was not found in this assembly.");
        }

        List<TypeDefinition> stateMachines = module.GetTypes()
            .Where(type => type.DeclaringType?.FullName == SaveGameTypeName
                && type.Name.StartsWith(StateMachineTypePrefix, StringComparison.Ordinal))
            .ToList();
        if (stateMachines.Count == 0)
        {
            return execution.Skipped($"Target state machine '{SaveGameTypeName}/{StateMachineTypePrefix}*' (getSaveEnumerator) was not found in this assembly.");
        }

        if (stateMachines.Count > 1)
        {
            return execution.Unsupported(
                $"Found {stateMachines.Count} '{SaveGameTypeName}/{StateMachineTypePrefix}*' state machines ({string.Join(", ", stateMachines.Select(static type => type.Name))}); expected exactly one. Refusing to patch.");
        }

        TypeDefinition stateMachine = stateMachines[0];
        MethodDefinition? moveNext = CecilMatch.FindMethod(
            stateMachine,
            MoveNextMethodName,
            static method => method.HasBody && !method.IsStatic && method.Parameters.Count == 0 && method.ReturnType.MetadataType == MetadataType.Boolean);
        if (moveNext is null || !moveNext.HasBody)
        {
            return execution.Unsupported($"State machine '{stateMachine.FullName}' has no instance bool {MoveNextMethodName}() body; refusing to patch.");
        }

        TypeDefinition? zlibStream = module.GetType(ZlibStreamTypeName);
        MethodDefinition? compressBuffer = zlibStream is null
            ? null
            : CecilMatch.FindMethod(zlibStream, CompressBufferMethodName, IsCompressBufferSignature);
        if (compressBuffer is null)
        {
            return execution.Unsupported(
                $"Target method 'public static System.Byte[] {ZlibStreamTypeName}.{CompressBufferMethodName}(System.Byte[])' was not found in this assembly; refusing to patch.");
        }

        Mono.Collections.Generic.Collection<Instruction> instructions = moveNext.Body.Instructions;
        foreach (Instruction instruction in instructions)
        {
            if (IsCompressBufferCall(instruction))
            {
                return execution.Skipped($"Already patched: {IlFormatting.MethodDisplayName(moveNext)} already calls {ZlibStreamTypeName}.{CompressBufferMethodName}(System.Byte[]).");
            }
        }

        var candidates = new List<int>();
        FieldReference? foundStreamField = null;
        FieldReference? foundBufferField = null;
        for (int i = 0; i < instructions.Count; i++)
        {
            if (MatchesWriteSite(instructions, i, stateMachine, out FieldReference? streamField, out FieldReference? bufferField))
            {
                candidates.Add(i);
                foundStreamField = streamField;
                foundBufferField = bufferField;
            }
        }

        if (candidates.Count == 0)
        {
            return execution.Unsupported(
                $"{IlFormatting.MethodDisplayName(moveNext)} does not contain the expected main-save 'ldarg.0; ldfld fstream; ldarg.0; ldfld buffer1; ldc.i4.0; ldarg.0; ldfld buffer1; ldlen; conv.i4; callvirt Stream::Write(byte[], int, int)' sequence; refusing to patch.");
        }

        if (candidates.Count > 1)
        {
            return execution.Unsupported(
                $"{IlFormatting.MethodDisplayName(moveNext)} contains {candidates.Count} candidate save writes (instruction indexes {string.Join(", ", candidates)}); expected exactly one main-save write and refusing to guess.");
        }

        int writeStartIndex = candidates[0];
        Instruction writeStart = instructions[writeStartIndex];
        FieldReference streamFieldRef = foundStreamField!;
        FieldReference bufferFieldRef = foundBufferField!;
        int writeCallIndex = writeStartIndex + 9;

        // The LoadGameMenu fallback reader (used when SaveGameInfo is missing/corrupt) calls
        // SaveSerializer.Deserialize<SaveGame>(Stream) directly via a delegate and therefore lacks the vanilla
        // 0x78 zlib auto-detect of SaveGame.TryReadSaveFile. Redirect that ldftn to a helper in this assembly
        // that peeks the first byte, wraps a zlib stream in Ionic.Zlib.ZlibStream(Decompress) and then calls
        // the XML serializer, so zlib main saves are still listed when SaveGameInfo is unreadable.
        bool hasLoadGameMenu = module.GetType("StardewValley.Menus.LoadGameMenu") is not null;
        var fallbackSites = FindFallbackLdftnSites(module);
        if (fallbackSites.Count > 1)
        {
            return execution.Unsupported(
                $"Found {fallbackSites.Count} fallback 'ldftn {SaveSerializerTypeName}.Deserialize<{SaveGameTypeName}>(Stream)' sites; expected at most one. Refusing to patch.");
        }

        if (hasLoadGameMenu && fallbackSites.Count == 0)
        {
            return execution.Unsupported(
                $"Type 'StardewValley.Menus.LoadGameMenu' exists but no fallback 'ldftn {SaveSerializerTypeName}.Deserialize<{SaveGameTypeName}>(Stream)' site was found; refusing to patch (zlib saves with a corrupt/missing SaveGameInfo would stay hidden).");
        }

        MethodDefinition? fallbackHelper = null;
        if (fallbackSites.Count == 1)
        {
            fallbackHelper = TryAddZlibFallbackHelper(module, saveGame, out string helperError);
            if (fallbackHelper is null)
            {
                return execution.Unsupported(helperError);
            }
        }

        string editDescription =
            $"Insert buffer1 = {ZlibStreamTypeName}.{CompressBufferMethodName}(buffer1) (ldarg.0; ldarg.0; ldfld {bufferFieldRef.Name}; call {CompressBufferMethodName}(byte[]); stfld {bufferFieldRef.Name}) "
            + $"before fstream.Write(buffer1, 0, buffer1.Length), so the main save file is written zlib-compressed; SaveGameInfo stays plain XML.";

        execution.CommitEdit(moveNext, editDescription, editor =>
        {
            IList<Instruction> live = editor.Instructions;
            int start = -1;
            for (int i = 0; i < live.Count; i++)
            {
                if (ReferenceEquals(live[i], writeStart))
                {
                    start = i;
                    break;
                }
            }

            if (start < 0)
            {
                throw new InvalidOperationException($"{IlFormatting.MethodDisplayName(moveNext)} no longer contains the located save write instruction.");
            }

            Instruction[] inserted =
            [
                Instruction.Create(OpCodes.Ldarg_0),
                Instruction.Create(OpCodes.Ldarg_0),
                Instruction.Create(OpCodes.Ldfld, bufferFieldRef),
                Instruction.Create(OpCodes.Call, compressBuffer),
                Instruction.Create(OpCodes.Stfld, bufferFieldRef),
            ];
            for (int i = 0; i < inserted.Length; i++)
            {
                live.Insert(start + i, inserted[i]);
            }

            // The inserted sequence peaks at stack depth 2 (this, buffer1), below the method's existing maxstack (6 in 1.6.15).
            if (editor.Method.Body.MaxStackSize < 4)
            {
                editor.Method.Body.MaxStackSize = 4;
            }
        });

        if (fallbackSites.Count == 1 && fallbackHelper is not null)
        {
            (MethodDefinition fallbackMethod, Instruction fallbackInstruction) = fallbackSites[0];
            execution.CommitEdit(
                fallbackMethod,
                $"Redirect LoadGameMenu fallback delegate ldftn {SaveSerializerTypeName}.Deserialize<{SaveGameTypeName}>(Stream) to {ZlibFallbackReaderTypeName}.{ZlibFallbackReaderMethodName}(Stream) (0x78 zlib auto-detect) in {IlFormatting.MethodDisplayName(fallbackMethod)}",
                editor =>
                {
                    Instruction? target = null;
                    foreach (Instruction candidate in editor.Instructions)
                    {
                        if (ReferenceEquals(candidate, fallbackInstruction))
                        {
                            target = candidate;
                            break;
                        }
                    }

                    if (target is null)
                    {
                        throw new InvalidOperationException($"{IlFormatting.MethodDisplayName(fallbackMethod)} no longer contains the located fallback ldftn.");
                    }

                    target.Operand = fallbackHelper;
                });
        }

        execution.AddDetail(
            $"Inserted 5 instructions before instruction index {writeStartIndex} in {IlFormatting.MethodDisplayName(moveNext)} (state machine '{stateMachine.Name}'): "
            + $"ldarg.0; ldarg.0; ldfld {bufferFieldRef.Name}; call System.Byte[] {ZlibStreamTypeName}::{CompressBufferMethodName}(System.Byte[]); stfld {bufferFieldRef.Name}, "
            + $"immediately before the Stream::Write at index {writeCallIndex} (fstream field {streamFieldRef.Name}).");
        if (fallbackSites.Count == 1)
        {
            execution.AddDetail(
                $"Redirected the LoadGameMenu fallback ldftn {SaveSerializerTypeName}.Deserialize<{SaveGameTypeName}>(Stream) in {IlFormatting.MethodDisplayName(fallbackSites[0].Method)} to {ZlibFallbackReaderTypeName}.{ZlibFallbackReaderMethodName}(Stream), which inflates a 0x78 zlib main save with Ionic.Zlib.ZlibStream before XML deserialization.");
        }

        return execution.Applied(
            "StardewValley.SaveGame.getSaveEnumerator() now compresses the main save buffer with Ionic.Zlib.ZlibStream.CompressBuffer before fstream.Write(buffer1, 0, buffer1.Length); "
            + "the main save file is written as a zlib stream (first byte 0x78, like the official Switch save) while SaveGameInfo, temp renames and _old backups stay plain XML.");
    }

    private static bool IsCompressBufferSignature(MethodDefinition method) =>
        method.IsStatic
        && method.IsPublic
        && method.Parameters.Count == 1
        && method.Parameters[0].ParameterType.FullName == "System.Byte[]"
        && method.ReturnType.FullName == "System.Byte[]";

    private static bool IsCompressBufferCall(Instruction instruction)
    {
        if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt))
        {
            return false;
        }

        return instruction.Operand is MethodReference method
            && method.DeclaringType.FullName == ZlibStreamTypeName
            && method.Name == CompressBufferMethodName;
    }

    /// <summary>
    /// Matches the compiler-generated main-save write sequence
    /// <c>ldarg.0; ldfld Stream fstream; ldarg.0; ldfld byte[] buffer; ldc.i4.0; ldarg.0; ldfld byte[] buffer; ldlen; conv.i4; callvirt Stream::Write(byte[], int, int)</c>
    /// where both fields belong to the state machine type.
    /// </summary>
    private static bool MatchesWriteSite(IList<Instruction> instructions, int index, TypeDefinition stateMachine, out FieldReference? streamField, out FieldReference? bufferField)
    {
        streamField = null;
        bufferField = null;
        if (index + 9 >= instructions.Count)
        {
            return false;
        }

        if (instructions[index].OpCode.Code != Code.Ldarg_0
            || !IsStateMachineFieldLoad(instructions[index + 1], stateMachine, "System.IO.Stream", out streamField)
            || instructions[index + 2].OpCode.Code != Code.Ldarg_0
            || !IsStateMachineFieldLoad(instructions[index + 3], stateMachine, "System.Byte[]", out bufferField)
            || instructions[index + 4].OpCode.Code != Code.Ldc_I4_0
            || instructions[index + 5].OpCode.Code != Code.Ldarg_0
            || !IsStateMachineFieldLoad(instructions[index + 6], stateMachine, "System.Byte[]", out FieldReference? bufferFieldAgain)
            || bufferFieldAgain!.FullName != bufferField!.FullName
            || instructions[index + 7].OpCode.Code != Code.Ldlen
            || instructions[index + 8].OpCode.Code != Code.Conv_I4
            || instructions[index + 9].OpCode.Code != Code.Callvirt)
        {
            streamField = null;
            bufferField = null;
            return false;
        }

        if (instructions[index + 9].Operand is not MethodReference write
            || write.DeclaringType.FullName != "System.IO.Stream"
            || write.Name != "Write"
            || write.ReturnType.MetadataType != MetadataType.Void
            || write.Parameters.Count != 3
            || write.Parameters[0].ParameterType.FullName != "System.Byte[]"
            || write.Parameters[1].ParameterType.MetadataType != MetadataType.Int32
            || write.Parameters[2].ParameterType.MetadataType != MetadataType.Int32)
        {
            streamField = null;
            bufferField = null;
            return false;
        }

        return true;
    }

    private static List<(MethodDefinition Method, Instruction Instruction)> FindFallbackLdftnSites(ModuleDefinition module)
    {
        var sites = new List<(MethodDefinition, Instruction)>();
        foreach (TypeDefinition type in module.GetTypes())
        {
            foreach (MethodDefinition method in type.Methods)
            {
                if (!method.HasBody)
                {
                    continue;
                }

                foreach (Instruction instruction in method.Body.Instructions)
                {
                    if (instruction.OpCode.Code == Code.Ldftn
                        && instruction.Operand is GenericInstanceMethod generic
                        && generic.ElementMethod.DeclaringType.FullName == SaveSerializerTypeName
                        && generic.ElementMethod.Name == "Deserialize"
                        && generic.GenericArguments.Count == 1
                        && generic.GenericArguments[0].FullName == SaveGameTypeName)
                    {
                        sites.Add((method, instruction));
                    }
                }
            }
        }

        return sites;
    }

    private static MethodDefinition? TryAddZlibFallbackHelper(ModuleDefinition module, TypeDefinition saveGame, out string error)
    {
        error = "";
        if (module.GetType(ZlibFallbackReaderTypeName) is not null)
        {
            error = $"Module already contains '{ZlibFallbackReaderTypeName}' but the LoadGameMenu fallback ldftn is not patched; refusing to continue.";
            return null;
        }

        TypeDefinition? zlibStreamType = module.GetType(ZlibStreamTypeName);
        TypeDefinition? compressionModeType = module.GetType("Ionic.Zlib.CompressionMode");
        TypeDefinition? serializerType = module.GetType(SaveSerializerTypeName);
        MethodDefinition? zlibCtor = zlibStreamType?.Methods.FirstOrDefault(static method => method.IsConstructor
            && !method.IsStatic
            && method.Parameters.Count == 2
            && method.Parameters[0].ParameterType.FullName == StreamTypeName
            && method.Parameters[1].ParameterType.FullName == "Ionic.Zlib.CompressionMode");
        MethodDefinition? serializerDeserialize = serializerType?.Methods.FirstOrDefault(static method => method.IsStatic
            && method.Name == "Deserialize"
            && method.HasGenericParameters
            && method.GenericParameters.Count == 1
            && method.Parameters.Count == 1
            && method.Parameters[0].ParameterType.FullName == StreamTypeName);
        if (zlibCtor is null || compressionModeType is null || serializerDeserialize is null)
        {
            error = $"Could not locate the '{(zlibStreamType is null ? ZlibStreamTypeName : "Ionic.Zlib.ZlibStream::.ctor(Stream, CompressionMode)")}' / '{SaveSerializerTypeName}.Deserialize<T>(Stream)' shape required for the LoadGameMenu zlib fallback helper; refusing to patch.";
            return null;
        }

        IMetadataScope coreLibrary = module.TypeSystem.CoreLibrary;
        TypeReference streamType = module.GetTypeReferences().FirstOrDefault(reference => reference.FullName == StreamTypeName)
            ?? new TypeReference("System.IO", "Stream", module, coreLibrary);
        var helperType = new TypeDefinition(
            "StardewMAPI.Nx.Diagnostics",
            "SaveFallbackReader",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
            module.TypeSystem.Object);
        var deserialize = new MethodDefinition(
            ZlibFallbackReaderMethodName,
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
            saveGame);
        deserialize.Parameters.Add(new ParameterDefinition("stream", ParameterAttributes.None, streamType));
        deserialize.Body = new MethodBody(deserialize) { InitLocals = true, MaxStackSize = 4 };
        var firstByte = new VariableDefinition(module.TypeSystem.Int32);
        deserialize.Body.Variables.Add(firstByte);

        var readByte = new MethodReference("ReadByte", module.TypeSystem.Int32, streamType) { HasThis = true };
        var setPosition = new MethodReference("set_Position", module.TypeSystem.Void, streamType) { HasThis = true };
        setPosition.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int64));
        var genericDeserialize = new GenericInstanceMethod(serializerDeserialize);
        genericDeserialize.GenericArguments.Add(saveGame);

        ILProcessor il = deserialize.Body.GetILProcessor();
        Instruction plain = Instruction.Create(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, readByte);
        il.Emit(OpCodes.Stloc, firstByte);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Callvirt, setPosition);
        il.Emit(OpCodes.Ldloc, firstByte);
        il.Emit(OpCodes.Ldc_I4_S, (sbyte)120);
        il.Emit(OpCodes.Bne_Un, plain);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4_1); // CompressionMode.Decompress
        il.Emit(OpCodes.Newobj, zlibCtor);
        il.Emit(OpCodes.Starg, deserialize.Parameters[0]);
        il.Append(plain);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, genericDeserialize);
        il.Emit(OpCodes.Ret);

        helperType.Methods.Add(deserialize);
        module.Types.Add(helperType);
        IReadOnlyList<string> errors = IlVerifier.Verify(deserialize);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException($"Generated zlib fallback helper '{deserialize.FullName}' failed IL verification: {string.Join("; ", errors)}");
        }

        _ = compressionModeType;
        return deserialize;
    }

    private static bool IsStateMachineFieldLoad(Instruction instruction, TypeDefinition stateMachine, string fieldTypeFullName, out FieldReference? field)
    {
        field = null;
        if (instruction.OpCode.Code != Code.Ldfld || instruction.Operand is not FieldReference candidate)
        {
            return false;
        }

        if (candidate.DeclaringType.FullName != stateMachine.FullName
            || candidate.FieldType.FullName != fieldTypeFullName)
        {
            return false;
        }

        field = candidate;
        return true;
    }
}
