using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Replaces the main-save XML serializer with the generated typed JSON serializer
/// (<c>[SaveSerialization]StardewMAPI.Nx.SaveSerialization.SaveJsonCodec</c>):
/// <list type="bullet">
/// <item><description>save (<c>SaveGame/&lt;getSaveEnumerator&gt;d__*::MoveNext</c>): the main-save XML block
/// (<c>ldarg.0; ldfld mstream1</c> … <c>new XmlWriterSettings</c>, <c>XmlWriter.Create</c>, <c>Serialize&lt;SaveGame&gt;</c>,
/// <c>Flush</c>, <c>Close</c>, <c>Stream::Close</c>) is replaced by
/// <c>SaveJsonCodec.Write(mstream1, saveData)</c> (writes the <c>SJ01</c> zlib-compressed JSON container into
/// <c>mstream1</c>); the <c>mstream1.ToArray()</c> -&gt; <c>buffer1</c> copy, <c>fstream.Write(buffer1)</c>,
/// <c>SaveGameInfo</c> (Farmer XML), temp renames stay untouched; the <c>_old</c> data backup rotation is
/// redirected to <c>StardewMAPI.Nx.Diagnostics.SaveBackupRotation.MoveToBackup</c> so a legacy XML/zlib
/// <c>_old</c> backup is never overwritten by an SJ01 JSON main save (a vanilla-readable rollback survives);</description></item>
/// <item><description>load (<c>SaveGame.TryReadSaveFile</c>): the
/// <c>SaveSerializer.Deserialize&lt;SaveGame&gt;(Stream)</c> call is redirected to
/// <c>SaveJsonCodec.Deserialize(Stream)</c>, which reads <c>SJ01</c> containers itself and falls back to the vanilla
/// XML reader for plain-XML / zlib-XML saves (so existing saves and official XML imports still load). The surrounding
/// byte peek is guarded so a 0-byte main save does not throw outside the try/catch and lets the <c>_old</c>/tmp
/// fallbacks run; the try/catch and <c>_old</c>/tmp fallbacks stay untouched. The fallback reader of
/// <c>LoadGameMenu.FindSaveGames</c> (<c>ldftn SaveSerializer.Deserialize&lt;SaveGame&gt;</c>) is redirected to the
/// same codec delegate signature so a save with a missing/corrupt <c>SaveGameInfo</c> still appears in the menu.</description></item>
/// </list>
/// Opt-in: selected only with <c>--json-saves</c> (or <c>--pass json-saves</c>) and mutually exclusive with
/// <c>compress-saves-zlib</c> (the JSON codec compresses its own payload). The <c>SaveSerialization.dll</c> helper
/// must exist next to the input/output assembly (or be supplied through <c>--save-serialization</c> /
/// <c>STARDEWMAPI_NX_SAVE_SERIALIZATION</c>) and expose validated <c>Write(Stream, SaveGame)</c>/
/// <c>Deserialize(Stream)</c> signatures; the emitted assembly reference uses the helper's real version.
/// </summary>
internal sealed class JsonSavesPass : IOptInPatchPass
{
    internal const string SaveGameTypeName = "StardewValley.SaveGame";
    internal const string StateMachineTypePrefix = "<getSaveEnumerator>d__";
    internal const string MoveNextMethodName = "MoveNext";
    internal const string TryReadSaveFileMethodName = "TryReadSaveFile";
    internal const string SaveSerializerTypeName = "StardewValley.SaveSerialization.SaveSerializer";
    internal const string SaveCodecTypeName = GamePatchCatalog.SaveCodecTypeName;
    internal const string SaveCodecNamespace = "StardewMAPI.Nx.SaveSerialization";
    internal const string SaveCodecName = "SaveJsonCodec";
    internal const string WriteMethodName = "Write";
    internal const string DeserializeMethodName = "Deserialize";
    internal const string StreamTypeName = "System.IO.Stream";
    internal const string LoadGameMenuTypeName = "StardewValley.Menus.LoadGameMenu";
    internal const string SaveBackupRotationTypeName = "StardewMAPI.Nx.Diagnostics.SaveBackupRotation";
    internal const string SaveBackupRotationMethodName = "MoveToBackup";
    internal const string IsSj01MethodName = "IsSj01";
    internal const string LegacyShimsTypeName = "StardewValley.LegacyShims";
    internal const string MoveFileWithOverwriteMethodName = "MoveFileWithOverwrite";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.JsonSavesId,
        "Write/read the main save file with the generated typed JSON serializer (zlib SJ01 container)",
        "Replaces the main-save XML serializer with [SaveSerialization]StardewMAPI.Nx.SaveSerialization.SaveJsonCodec: in SaveGame/<getSaveEnumerator>d__*::MoveNext the main XML block (XmlWriterSettings/XmlWriter/SaveSerializer.Serialize<SaveGame>/Flush/Close/Stream.Close, 1.6.15 IL_092f-IL_097e) becomes SaveJsonCodec.Write(mstream1, saveData) (writes the 'SJ01' + flags=zlib compressed typed-JSON container into mstream1; mstream1.ToArray() -> buffer1, fstream.Write, SaveGameInfo XML and temp renames are unchanged), the data _old backup rotation is redirected to SaveBackupRotation.MoveToBackup so an existing legacy XML/zlib _old backup survives JSON saves, and in SaveGame.TryReadSaveFile the SaveSerializer.Deserialize<SaveGame>(Stream) call is redirected to SaveJsonCodec.Deserialize(Stream) (reads SJ01 containers, falls back to the untouched vanilla XML reader for plain-XML and zlib-XML saves) after guarding the first-byte peek for 0-byte files; the LoadGameMenu.FindSaveGames fallback reader delegate (ldftn Deserialize<SaveGame>) is redirected to the same codec. Adds the SaveSerialization assembly reference using the helper DLL's real version after validating Write(Stream,SaveGame)/Deserialize(Stream); SaveSerialization.dll must exist and be AOT-compiled.",
        "StardewValley.SaveGame/<getSaveEnumerator>d__*::MoveNext() main-save XML block (1.6.15: <getSaveEnumerator>d__94::MoveNext, IL_092f..IL_097e) + _old data backup rotation; StardewValley.SaveGame.TryReadSaveFile(string, string, string&) Deserialize call site (1.6.15: IL_0092) + byte peek (IL_005d..IL_0070); LoadGameMenu.FindSaveGames fallback TryReadSaveData ldftn Deserialize<SaveGame>",
        GamePatchRisk.Medium,
        "Opt-in: selected only with --json-saves (or --pass json-saves); mutually exclusive with compress-saves-zlib (the SJ01 container is zlib-compressed internally, never combine with --zlib-saves). Requires SaveSerialization.dll (generated by stardewmapi-nx-save-json from the patched game assembly plus any baked mod assemblies) next to Stardew Valley.dll (or via --save-serialization / STARDEWMAPI_NX_SAVE_SERIALIZATION) and included in the AOT inputs; the pass validates the helper assembly name/version and Write/Deserialize signatures before patching. Existing plain-XML and zlib-XML saves still load through SaveJsonCodec's legacy fallback; SaveGameInfo stays plain XML. A save written by this pass is SJ01 JSON and cannot be read by unpatched builds; an existing legacy _old main-save backup is preserved instead of being overwritten with SJ01.");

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

        MethodDefinition? tryReadSaveFile = CecilMatch.FindMethod(
            saveGame,
            TryReadSaveFileMethodName,
            static method => method.IsStatic && method.Parameters.Count == 3 && method.ReturnType.FullName == SaveGameTypeName);
        if (tryReadSaveFile is null || !tryReadSaveFile.HasBody)
        {
            return execution.Unsupported($"Method '{SaveGameTypeName}.{TryReadSaveFileMethodName}(string, string, out string)' was not found in this assembly; refusing to patch.");
        }

        Mono.Collections.Generic.Collection<Instruction> instructions = moveNext.Body.Instructions;
        Mono.Collections.Generic.Collection<Instruction> readInstructions = tryReadSaveFile.Body.Instructions;
        bool writePatched = instructions.Any(static instruction => IsCodecCall(instruction, WriteMethodName));
        bool readPatched = readInstructions.Any(static instruction => IsCodecCall(instruction, DeserializeMethodName));
        bool backupPatched = instructions.Any(static instruction => IsBackupHelperCall(instruction));
        bool hasLoadGameMenu = module.GetType(LoadGameMenuTypeName) is not null;
        List<(MethodDefinition Method, Instruction Instruction)> fallbackSites = FindFallbackLdftnSites(module);
        bool fallbackPatched = AnyCodecDeserializeLdftn(module);
        bool expectsFallback = hasLoadGameMenu || fallbackSites.Count > 0;
        if (writePatched || readPatched || backupPatched || fallbackPatched)
        {
            bool complete = writePatched
                && readPatched
                && backupPatched
                && (!expectsFallback || fallbackPatched);
            if (complete)
            {
                return execution.Skipped($"Already patched: {IlFormatting.MethodDisplayName(moveNext)} calls {SaveCodecTypeName}.{WriteMethodName}(Stream, SaveGame) and keeps the legacy backup rotation, {IlFormatting.MethodDisplayName(tryReadSaveFile)} calls {SaveCodecTypeName}.{DeserializeMethodName}(Stream), and the LoadGameMenu fallback delegate targets the codec.");
            }

            var missing = new List<string>();
            if (!writePatched) missing.Add("write path (MoveNext) still uses SaveSerializer.Serialize<SaveGame>");
            if (!readPatched) missing.Add("load path (TryReadSaveFile) still uses SaveSerializer.Deserialize<SaveGame>");
            if (!backupPatched) missing.Add("backup rotation still calls LegacyShims.MoveFileWithOverwrite (legacy _old backup would be overwritten)");
            if (expectsFallback && !fallbackPatched) missing.Add("LoadGameMenu fallback reader still uses ldftn SaveSerializer.Deserialize<SaveGame>");
            return execution.Unsupported(
                $"Partially patched input: {IlFormatting.MethodDisplayName(moveNext)} / {IlFormatting.MethodDisplayName(tryReadSaveFile)} carry some json-saves edits, but {string.Join("; ", missing)}; refusing to skip or half-patch, repair the input assembly first.");
        }

        if (expectsFallback && hasLoadGameMenu && fallbackSites.Count == 0)
        {
            return execution.Unsupported(
                $"Type '{LoadGameMenuTypeName}' exists but no fallback 'ldftn {SaveSerializerTypeName}.Deserialize<{SaveGameTypeName}>(Stream)' site was found; refusing to patch (saves with a corrupt/missing SaveGameInfo would stay hidden).");
        }

        if (fallbackSites.Count > 1)
        {
            return execution.Unsupported(
                $"Found {fallbackSites.Count} fallback 'ldftn {SaveSerializerTypeName}.Deserialize<{SaveGameTypeName}>(Stream)' sites ({string.Join(", ", fallbackSites.Select(static site => IlFormatting.MethodDisplayName(site.Method)))}); expected at most one. Refusing to patch.");
        }

        // --- validate the SaveSerialization helper when applying (not during read-only scan) -----------
        SaveSerializationHelper? helper = null;
        if (execution.OutputDirectory is not null)
        {
            helper = ResolveAndValidateSaveSerializationHelper(execution, out string helperError);
            if (helper is null)
            {
                return execution.Unsupported(helperError);
            }
        }

        Version helperVersion = helper?.Version ?? new Version(0, 1, 0, 0);

        // --- locate the main-save XML block in MoveNext ------------------------------------------------
        int serializeIndex = -1;
        for (int i = 0; i < instructions.Count; i++)
        {
            if (IsSaveGameSerializerCall(instructions[i], "Serialize"))
            {
                if (serializeIndex >= 0)
                {
                    return execution.Unsupported($"{IlFormatting.MethodDisplayName(moveNext)} contains more than one SaveSerializer.Serialize<SaveGame> call; refusing to patch.");
                }

                serializeIndex = i;
            }
        }

        if (serializeIndex < 0)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(moveNext)} does not contain the expected SaveSerializer.Serialize<SaveGame>(XmlWriter, SaveGame) call; refusing to patch.");
        }

        Instruction? saveDataLoad = serializeIndex >= 1 ? instructions[serializeIndex - 1] : null;
        FieldReference? saveDataField = null;
        if (saveDataLoad is not null
            && saveDataLoad.OpCode.Code == Code.Ldfld
            && saveDataLoad.Operand is FieldReference candidateSaveData
            && candidateSaveData.DeclaringType.FullName == stateMachine.FullName
            && candidateSaveData.FieldType.FullName == SaveGameTypeName)
        {
            saveDataField = candidateSaveData;
        }

        int xmlSettingsCtorIndex = -1;
        for (int i = serializeIndex - 1; i >= 0 && i >= serializeIndex - 40; i--)
        {
            if (instructions[i].OpCode.Code == Code.Newobj
                && instructions[i].Operand is MethodReference ctor
                && ctor.DeclaringType.FullName == "System.Xml.XmlWriterSettings"
                && ctor.Parameters.Count == 0)
            {
                xmlSettingsCtorIndex = i;
                break;
            }
        }

        if (xmlSettingsCtorIndex < 0)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(moveNext)}: could not locate the XmlWriterSettings constructor before SaveSerializer.Serialize<SaveGame>; refusing to patch.");
        }

        int startIndex = -1;
        FieldReference? mstream1Field = null;
        for (int i = xmlSettingsCtorIndex - 1; i >= 0 && i >= xmlSettingsCtorIndex - 16; i--)
        {
            if (instructions[i].OpCode.Code == Code.Ldfld
                && instructions[i].Operand is FieldReference candidate
                && candidate.DeclaringType.FullName == stateMachine.FullName
                && candidate.FieldType.FullName == "System.IO.MemoryStream"
                && i >= 1
                && instructions[i - 1].OpCode.Code == Code.Ldarg_0)
            {
                mstream1Field = candidate;
                startIndex = i - 1;
                if (i + 1 < xmlSettingsCtorIndex && instructions[i + 1].OpCode.Code == Code.Ldarg_0)
                {
                    break;
                }
            }
        }

        if (startIndex < 0 || mstream1Field is null)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(moveNext)}: could not locate 'ldarg.0; ldfld <mstream1>' (MemoryStream) before the main-save XML block; refusing to patch.");
        }

        int endIndex = -1;
        for (int i = serializeIndex + 1; i < instructions.Count && i <= serializeIndex + 16; i++)
        {
            if (instructions[i].OpCode.Code == Code.Callvirt
                && instructions[i].Operand is MethodReference close
                && close.DeclaringType.FullName == StreamTypeName
                && close.Name == "Close"
                && close.Parameters.Count == 0)
            {
                endIndex = i;
                break;
            }
        }

        if (endIndex < 0 || endIndex + 1 >= instructions.Count)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(moveNext)}: could not locate the Stream::Close() ending the main-save XML block; refusing to patch.");
        }

        bool sawCreate = false;
        bool sawEndDoc = false;
        bool sawFlush = false;
        bool sawWriterClose = false;
        for (int i = xmlSettingsCtorIndex; i <= endIndex; i++)
        {
            Instruction candidate = instructions[i];
            if (candidate.OpCode.Code == Code.Call && candidate.Operand is MethodReference createCall)
            {
                if (createCall.DeclaringType.FullName == "System.Xml.XmlWriter" && createCall.Name == "Create") sawCreate = true;
                if (createCall.DeclaringType.FullName == "System.Xml.XmlWriter" && createCall.Name == "Flush") sawFlush = true;
            }
            else if (candidate.OpCode.Code == Code.Callvirt && candidate.Operand is MethodReference vm)
            {
                if (vm.DeclaringType.FullName == "System.Xml.XmlWriter" && vm.Name == "WriteEndDocument") sawEndDoc = true;
                if (vm.DeclaringType.FullName == "System.Xml.XmlWriter" && vm.Name == "Flush") sawFlush = true;
                if (vm.DeclaringType.FullName == "System.Xml.XmlWriter" && vm.Name == "Close") sawWriterClose = true;
            }
        }

        if (!sawCreate || !sawEndDoc || !sawFlush || !sawWriterClose)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(moveNext)}: the located main-save XML block does not have the expected XmlWriter.Create/WriteEndDocument/Flush/Close shape; refusing to patch.");
        }

        Instruction afterClose = instructions[endIndex + 1];
        Instruction? arrayLoad = endIndex + 3 < instructions.Count ? instructions[endIndex + 3] : null;
        bool resumeIsToArray = afterClose.OpCode.Code == Code.Ldarg_0
            && endIndex + 2 < instructions.Count
            && instructions[endIndex + 2].OpCode.Code == Code.Ldarg_0
            && arrayLoad is not null
            && arrayLoad.OpCode.Code == Code.Ldfld
            && arrayLoad.Operand is FieldReference arrayField
            && arrayField.FullName == mstream1Field.FullName;
        if (!resumeIsToArray)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(moveNext)}: the instruction after the main-save XML block's Stream::Close() is not the expected mstream1.ToArray() resume; refusing to patch.");
        }

        if (saveDataField is null)
        {
            for (int i = startIndex; i < serializeIndex; i++)
            {
                if (instructions[i].OpCode.Code == Code.Ldfld
                    && instructions[i].Operand is FieldReference candidate
                    && candidate.DeclaringType.FullName == stateMachine.FullName
                    && candidate.FieldType.FullName == SaveGameTypeName)
                {
                    saveDataField = candidate;
                }
            }
        }

        if (saveDataField is null)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(moveNext)}: could not locate the SaveGame field passed to SaveSerializer.Serialize<SaveGame>; refusing to patch.");
        }

        for (int i = startIndex + 1; i <= endIndex; i++)
        {
            if (IsControlFlowTarget(moveNext, instructions[i]))
            {
                return execution.Unsupported($"{IlFormatting.MethodDisplayName(moveNext)}: instruction index {i} inside the main-save XML block is a branch target or exception-handler boundary; refusing to patch.");
            }
        }

        foreach (ExceptionHandler handler in moveNext.Body.ExceptionHandlers)
        {
            if (IsInsideRange(handler.TryStart, startIndex, endIndex, instructions)
                || IsInsideRange(handler.TryEnd, startIndex, endIndex, instructions)
                || IsInsideRange(handler.HandlerStart, startIndex, endIndex, instructions)
                || IsInsideRange(handler.HandlerEnd, startIndex, endIndex, instructions)
                || IsInsideRange(handler.FilterStart, startIndex, endIndex, instructions))
            {
                return execution.Unsupported($"{IlFormatting.MethodDisplayName(moveNext)}: an exception-handler boundary lies inside the main-save XML block; refusing to patch.");
            }
        }

        // --- locate the _old backup rotation of the main save data in MoveNext -------------------------
        if (!TryFindBackupRotationCall(instructions, stateMachine, out Instruction? backupRotationCall))
        {
            return execution.Unsupported(
                $"{IlFormatting.MethodDisplayName(moveNext)}: could not locate the main-save data '_old' backup rotation (LegacyShims.{MoveFileWithOverwriteMethodName}(finalDataPath, finalDataPath + \"_old\")); refusing to patch without legacy-backup preservation.");
        }

        // --- locate the Deserialize<SaveGame>(Stream) call and byte peek in TryReadSaveFile ------------
        int deserializeIndex = -1;
        for (int i = 0; i < readInstructions.Count; i++)
        {
            if (IsSaveGameSerializerCall(readInstructions[i], "Deserialize"))
            {
                if (deserializeIndex >= 0)
                {
                    return execution.Unsupported($"{IlFormatting.MethodDisplayName(tryReadSaveFile)} contains more than one SaveSerializer.Deserialize<SaveGame> call; refusing to patch.");
                }

                deserializeIndex = i;
            }
        }

        if (deserializeIndex < 0)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(tryReadSaveFile)} does not contain the expected SaveSerializer.Deserialize<SaveGame>(Stream) call; refusing to patch.");
        }

        Instruction callInstruction = readInstructions[deserializeIndex];
        if (callInstruction.OpCode.Code != Code.Call)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(tryReadSaveFile)}: the Deserialize<SaveGame> call site is not a direct call; refusing to patch.");
        }

        if (!TryFindPeekSequence(tryReadSaveFile, readInstructions, out PeekSequence? peek, out string peekError) || peek is null)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(tryReadSaveFile)}: {peekError}; refusing to patch (a 0-byte save would throw outside the try/catch and skip the _old/tmp fallbacks).");
        }

        for (int i = peek.StartIndex + 1; i <= peek.EndIndex; i++)
        {
            if (IsControlFlowTarget(tryReadSaveFile, readInstructions[i]))
            {
                return execution.Unsupported($"{IlFormatting.MethodDisplayName(tryReadSaveFile)}: instruction index {i} inside the first-byte peek is a branch target or exception-handler boundary; refusing to patch.");
            }
        }

        foreach (ExceptionHandler handler in tryReadSaveFile.Body.ExceptionHandlers)
        {
            if (IsInsideRange(handler.TryStart, peek.StartIndex + 1, peek.EndIndex, readInstructions)
                || IsInsideRange(handler.TryEnd, peek.StartIndex + 1, peek.EndIndex, readInstructions)
                || IsInsideRange(handler.HandlerStart, peek.StartIndex + 1, peek.EndIndex, readInstructions)
                || IsInsideRange(handler.HandlerEnd, peek.StartIndex + 1, peek.EndIndex, readInstructions)
                || IsInsideRange(handler.FilterStart, peek.StartIndex + 1, peek.EndIndex, readInstructions))
            {
                return execution.Unsupported($"{IlFormatting.MethodDisplayName(tryReadSaveFile)}: an exception-handler boundary lies inside the first-byte peek; refusing to patch.");
            }
        }

        // --- add the backup rotation helper type/methods (verified before any target edit) ------------
        if (module.GetType(SaveBackupRotationTypeName) is not null)
        {
            return execution.Unsupported($"Module already contains '{SaveBackupRotationTypeName}' but the MoveNext backup rotation is not patched; refusing to continue with a partially patched input.");
        }

        (_, MethodDefinition moveToBackupMethod) = AddBackupRotationHelper(module, out MethodDefinition isSj01Method);

        string editDescription =
            $"Replace the main-save XML block (indices {startIndex}..{endIndex}, {endIndex - startIndex + 1} instructions) in {IlFormatting.MethodDisplayName(moveNext)} with "
            + $"SaveJsonCodec.Write({mstream1Field.Name}, {saveDataField.Name}) (SJ01 zlib-compressed typed JSON container), redirect the main-save _old backup rotation to {SaveBackupRotationTypeName}.{SaveBackupRotationMethodName} (preserves an existing legacy _old backup), and redirect "
            + $"{IlFormatting.MethodDisplayName(tryReadSaveFile)} Deserialize<SaveGame>(Stream) index {deserializeIndex} to SaveJsonCodec.Deserialize(Stream) (reads SJ01, falls back to XML for legacy saves) with a 0-byte-safe first-byte peek.";

        execution.CommitEdit(moveNext, editDescription, editor =>
        {
            AssemblyNameReference assemblyReference = EnsureSaveSerializationReference(module, helperVersion);
            var codecTypeReference = new TypeReference(SaveCodecNamespace, SaveCodecName, module, assemblyReference);
            TypeReference? streamReference = FindTypeReference(module, StreamTypeName);
            if (streamReference is null)
            {
                streamReference = new TypeReference("System.IO", "Stream", module, module.TypeSystem.CoreLibrary);
            }

            var writeReference = new MethodReference(WriteMethodName, module.TypeSystem.Void, codecTypeReference)
            {
                HasThis = false,
                ExplicitThis = false,
            };
            writeReference.Parameters.Add(new ParameterDefinition("target", ParameterAttributes.None, streamReference));
            writeReference.Parameters.Add(new ParameterDefinition("save", ParameterAttributes.None, saveGame));

            IList<Instruction> live = editor.Instructions;
            int start = -1;
            int end = -1;
            for (int i = 0; i < live.Count; i++)
            {
                if (ReferenceEquals(live[i], instructions[startIndex]))
                {
                    start = i;
                }

                if (ReferenceEquals(live[i], instructions[endIndex]))
                {
                    end = i;
                }
            }

            if (start < 0 || end < 0 || end < start)
            {
                throw new InvalidOperationException($"{IlFormatting.MethodDisplayName(moveNext)} no longer contains the located main-save XML block.");
            }

            Instruction[] inserted =
            [
                Instruction.Create(OpCodes.Ldarg_0),
                Instruction.Create(OpCodes.Ldfld, mstream1Field),
                Instruction.Create(OpCodes.Ldarg_0),
                Instruction.Create(OpCodes.Ldfld, saveDataField),
                Instruction.Create(OpCodes.Call, writeReference),
            ];

            Instruction anchor = live[start];
            for (int i = 0; i < inserted.Length; i++)
            {
                live.Insert(start + i, inserted[i]);
            }

            int removeFrom = start + inserted.Length;
            for (int i = end; i >= start; i--)
            {
                live.RemoveAt(removeFrom);
            }

            foreach (Instruction instruction in live)
            {
                if (ReferenceEquals(instruction, backupRotationCall))
                {
                    instruction.Operand = moveToBackupMethod;
                }

                if (ReferenceEquals(instruction.Operand, anchor))
                {
                    instruction.Operand = inserted[0];
                }
                else if (instruction.Operand is Instruction[] targets)
                {
                    for (int t = 0; t < targets.Length; t++)
                    {
                        if (ReferenceEquals(targets[t], anchor))
                        {
                            targets[t] = inserted[0];
                        }
                    }
                }
            }

            if (!live.Any(instruction => ReferenceEquals(instruction, backupRotationCall) && ReferenceEquals(instruction.Operand, moveToBackupMethod)))
            {
                throw new InvalidOperationException($"{IlFormatting.MethodDisplayName(moveNext)} no longer contains the located _old backup rotation call.");
            }

            if (editor.Method.Body.MaxStackSize < 2)
            {
                editor.Method.Body.MaxStackSize = 2;
            }
        });

        execution.CommitEdit(tryReadSaveFile, $"Redirect SaveSerializer.Deserialize<SaveGame>(Stream) to SaveJsonCodec.Deserialize(Stream) and guard the 0-byte first-byte peek in {IlFormatting.MethodDisplayName(tryReadSaveFile)}", editor =>
        {
            AssemblyNameReference assemblyReference = EnsureSaveSerializationReference(module, helperVersion);
            var codecTypeReference = new TypeReference(SaveCodecNamespace, SaveCodecName, module, assemblyReference);
            TypeReference? streamReference = FindTypeReference(module, StreamTypeName);
            if (streamReference is null)
            {
                streamReference = new TypeReference("System.IO", "Stream", module, module.TypeSystem.CoreLibrary);
            }

            var deserializeReference = new MethodReference(DeserializeMethodName, saveGame, codecTypeReference)
            {
                HasThis = false,
                ExplicitThis = false,
            };
            deserializeReference.Parameters.Add(new ParameterDefinition("stream", ParameterAttributes.None, streamReference));

            Instruction? target = null;
            foreach (Instruction candidate in editor.Instructions)
            {
                if (ReferenceEquals(candidate, callInstruction))
                {
                    target = candidate;
                    break;
                }
            }

            if (target is null)
            {
                throw new InvalidOperationException($"{IlFormatting.MethodDisplayName(tryReadSaveFile)} no longer contains the located Deserialize<SaveGame> call.");
            }

            target.Operand = deserializeReference;
            RewritePeekSequence(editor.Instructions, peek);
        });

        if (fallbackSites.Count == 1)
        {
            (MethodDefinition fallbackMethod, Instruction fallbackInstruction) = fallbackSites[0];
            string fallbackMethodName = IlFormatting.MethodDisplayName(fallbackMethod);
            execution.CommitEdit(fallbackMethod, $"Redirect LoadGameMenu fallback delegate ldftn SaveSerializer.Deserialize<SaveGame>(Stream) to SaveJsonCodec.Deserialize(Stream) in {fallbackMethodName}", editor =>
            {
                AssemblyNameReference assemblyReference = EnsureSaveSerializationReference(module, helperVersion);
                var codecTypeReference = new TypeReference(SaveCodecNamespace, SaveCodecName, module, assemblyReference);
                TypeReference? streamReference = FindTypeReference(module, StreamTypeName);
                if (streamReference is null)
                {
                    streamReference = new TypeReference("System.IO", "Stream", module, module.TypeSystem.CoreLibrary);
                }

                var deserializeReference = new MethodReference(DeserializeMethodName, saveGame, codecTypeReference)
                {
                    HasThis = false,
                    ExplicitThis = false,
                };
                deserializeReference.Parameters.Add(new ParameterDefinition("stream", ParameterAttributes.None, streamReference));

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
                    throw new InvalidOperationException($"{fallbackMethodName} no longer contains the located fallback ldftn.");
                }

                target.Operand = deserializeReference;
            });
        }

        string helperNote = helper is null
            ? $"assembly reference '{GamePatchCatalog.SaveSerializationAssemblyName}' {helperVersion} (helper not checked during scan)."
            : $"assembly reference '{GamePatchCatalog.SaveSerializationAssemblyName}' {helperVersion} validated against '{helper.Path}' (Write(Stream,SaveGame)/Deserialize(Stream) signatures present).";
        execution.AddDetail(
            $"Replaced {IlFormatting.MethodDisplayName(moveNext)} instructions {startIndex}..{endIndex} with SaveJsonCodec.Write({mstream1Field.Name}, {saveDataField.Name}) "
            + $"(state machine '{stateMachine.Name}'), redirected the main-save data _old backup rotation to {SaveBackupRotationTypeName}.{SaveBackupRotationMethodName} (keeps an existing legacy XML/zlib _old backup when the new main save is SJ01), "
            + $"redirected instruction {deserializeIndex} in {IlFormatting.MethodDisplayName(tryReadSaveFile)} to SaveJsonCodec.Deserialize(Stream), guarded its first-byte ReadByte peek against 0-byte streams, "
            + (fallbackSites.Count == 1 ? $"redirected the LoadGameMenu fallback ldftn in {IlFormatting.MethodDisplayName(fallbackSites[0].Method)} to SaveJsonCodec.Deserialize(Stream), " : "no LoadGameMenu fallback site present, ")
            + $"added helper '{SaveBackupRotationTypeName}.{SaveBackupRotationMethodName}' (with '{IsSj01MethodName}'), "
            + $"and added/kept {helperNote}");
        return execution.Applied(
            "StardewValley.SaveGame.getSaveEnumerator() now writes the main save file with SaveJsonCodec.Write (SJ01 + zlib typed JSON container) instead of the XML serializer while preserving an existing legacy _old backup, "
            + "SaveGame.TryReadSaveFile reads SJ01 saves with SaveJsonCodec.Deserialize (falling back to the vanilla XML reader for plain-XML and zlib-XML saves) with a 0-byte-safe peek, "
            + "and the LoadGameMenu fallback reader uses the same codec; SaveGameInfo, temp renames and legacy backups stay readable.");
    }

    private sealed record SaveSerializationHelper(string Path, Version Version);

    private sealed record PeekSequence(
        int StartIndex,
        int EndIndex,
        Instruction Start,
        Instruction End,
        VariableDefinition StreamLocal,
        VariableDefinition ByteLocal,
        MethodReference ReadByteMethod,
        MethodReference GetPositionMethod,
        MethodReference SetPositionMethod);

    private static SaveSerializationHelper? ResolveAndValidateSaveSerializationHelper(GamePatchExecution execution, out string error)
    {
        error = "";
        var candidates = new List<string>();
        string fileName = GamePatchCatalog.SaveSerializationAssemblyName + ".dll";
        if (!string.IsNullOrWhiteSpace(execution.SaveSerializationPath))
        {
            candidates.Add(execution.SaveSerializationPath!.Trim());
        }
        else
        {
            string? env = Environment.GetEnvironmentVariable("STARDEWMAPI_NX_SAVE_SERIALIZATION");
            if (!string.IsNullOrWhiteSpace(env))
            {
                candidates.Add(env.Trim());
            }

            if (!string.IsNullOrWhiteSpace(execution.InputDirectory))
            {
                candidates.Add(Path.Combine(execution.InputDirectory!, fileName));
            }

            if (!string.IsNullOrWhiteSpace(execution.OutputDirectory))
            {
                candidates.Add(Path.Combine(execution.OutputDirectory!, fileName));
                string? ancestor = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(execution.OutputDirectory!)));
                for (int depth = 0; depth < 4 && !string.IsNullOrEmpty(ancestor); depth++)
                {
                    // stage_patch.sh stores the generated helper in <workdir>/save-serialization next to the
                    // patch output tree (<workdir>/patch/gamepatcher-output).
                    candidates.Add(Path.Combine(ancestor, "save-serialization", fileName));
                    ancestor = Path.GetDirectoryName(ancestor);
                }
            }

            if (execution.ReferenceDirectories is not null)
            {
                foreach (string directory in execution.ReferenceDirectories)
                {
                    if (!string.IsNullOrWhiteSpace(directory))
                    {
                        candidates.Add(Path.Combine(Path.GetFullPath(directory.Trim()), fileName));
                    }
                }
            }
        }

        string? helperPath = null;
        foreach (string candidate in candidates.Select(Path.GetFullPath).Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
        {
            if (File.Exists(candidate))
            {
                helperPath = candidate;
                break;
            }
        }

        if (helperPath is null)
        {
            error = $"Pass '{GamePatchCatalog.JsonSavesId}' requires the generated '{fileName}' helper (SaveJsonCodec.Write(Stream,SaveGame)/Deserialize(Stream)); not found next to the input/output assembly, in the reference directories, via STARDEWMAPI_NX_SAVE_SERIALIZATION, or --save-serialization. Searched: {string.Join(", ", candidates.Distinct(StringComparer.OrdinalIgnoreCase))}; refusing to emit an unresolved codec call.";
            return null;
        }

        try
        {
            using AssemblyDefinition helperAssembly = AssemblyReader.Read(helperPath);
            if (!string.Equals(helperAssembly.Name.Name, GamePatchCatalog.SaveSerializationAssemblyName, StringComparison.Ordinal))
            {
                error = $"SaveSerialization helper '{helperPath}' contains assembly '{helperAssembly.Name.Name}' but '{GamePatchCatalog.SaveSerializationAssemblyName}' was expected; refusing to patch.";
                return null;
            }

            TypeDefinition? codec = helperAssembly.MainModule.GetType(SaveCodecTypeName);
            if (codec is null)
            {
                error = $"SaveSerialization helper '{helperPath}' does not contain type '{SaveCodecTypeName}'; refusing to patch.";
                return null;
            }

            MethodDefinition? write = codec.Methods.FirstOrDefault(static method => method.IsStatic
                && method.IsPublic
                && method.Name == WriteMethodName
                && !method.HasGenericParameters
                && method.Parameters.Count == 2
                && method.Parameters[0].ParameterType.FullName == StreamTypeName
                && method.Parameters[1].ParameterType.FullName == SaveGameTypeName
                && method.ReturnType.MetadataType == MetadataType.Void);
            MethodDefinition? deserialize = codec.Methods.FirstOrDefault(static method => method.IsStatic
                && method.IsPublic
                && method.Name == DeserializeMethodName
                && !method.HasGenericParameters
                && method.Parameters.Count == 1
                && method.Parameters[0].ParameterType.FullName == StreamTypeName
                && method.ReturnType.FullName == SaveGameTypeName);
            if (write is null || deserialize is null)
            {
                error = $"SaveSerialization helper '{helperPath}' does not expose the required signatures public static void {SaveCodecTypeName}.{WriteMethodName}(System.IO.Stream, {SaveGameTypeName}) and public static {SaveGameTypeName} {SaveCodecTypeName}.{DeserializeMethodName}(System.IO.Stream); refusing to patch.";
                return null;
            }

            return new SaveSerializationHelper(helperPath, helperAssembly.Name.Version ?? new Version(0, 1, 0, 0));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            error = $"Failed to read/validate SaveSerialization helper '{helperPath}': {ex.Message}; refusing to patch.";
            return null;
        }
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
                        && IsSaveGameSerializerMethod(generic, DeserializeMethodName))
                    {
                        sites.Add((method, instruction));
                    }
                }
            }
        }

        return sites;
    }

    private static bool AnyCodecDeserializeLdftn(ModuleDefinition module)
    {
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
                        && instruction.Operand is MethodReference reference
                        && IsCodecMethod(reference, DeserializeMethodName))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool IsBackupHelperCall(Instruction instruction)
    {
        if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt))
        {
            return false;
        }

        return instruction.Operand is MethodReference method
            && method.DeclaringType.FullName == SaveBackupRotationTypeName
            && method.Name == SaveBackupRotationMethodName;
    }

    private static bool TryFindBackupRotationCall(Mono.Collections.Generic.Collection<Instruction> instructions, TypeDefinition stateMachine, out Instruction? rotationCall)
    {
        rotationCall = null;
        for (int i = 0; i < instructions.Count; i++)
        {
            if (instructions[i].OpCode.Code != Code.Ldstr || (string?)instructions[i].Operand != "_old")
            {
                continue;
            }

            if (i < 2 || i + 2 >= instructions.Count)
            {
                continue;
            }

            if (instructions[i - 2].OpCode.Code != Code.Ldarg_0
                || instructions[i - 1].OpCode.Code != Code.Ldfld
                || instructions[i - 1].Operand is not FieldReference pathField
                || pathField.DeclaringType.FullName != stateMachine.FullName
                || pathField.FieldType.FullName != "System.String"
                || (instructions[i + 1].OpCode.Code != Code.Call && instructions[i + 1].OpCode.Code != Code.Callvirt)
                || instructions[i + 1].Operand is not MethodReference concat
                || concat.DeclaringType.FullName != "System.String"
                || concat.Name != "Concat"
                || concat.Parameters.Count != 2
                || instructions[i + 2].OpCode.Code is not (Code.Stloc or Code.Stloc_S)
                || instructions[i + 2].Operand is not VariableDefinition oldPathLocal)
            {
                continue;
            }

            for (int j = i + 3; j + 3 < instructions.Count; j++)
            {
                if (instructions[j].OpCode.Code == Code.Ldarg_0
                    && instructions[j + 1].OpCode.Code == Code.Ldfld
                    && instructions[j + 1].Operand is FieldReference loadedField
                    && loadedField.FullName == pathField.FullName
                    && instructions[j + 2].OpCode.Code is Code.Ldloc or Code.Ldloc_S
                    && ReferenceEquals(instructions[j + 2].Operand, oldPathLocal)
                    && (instructions[j + 3].OpCode.Code == Code.Call || instructions[j + 3].OpCode.Code == Code.Callvirt)
                    && instructions[j + 3].Operand is MethodReference move
                    && move.DeclaringType.FullName == LegacyShimsTypeName
                    && move.Name == MoveFileWithOverwriteMethodName
                    && move.Parameters.Count == 2)
                {
                    rotationCall = instructions[j + 3];
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryFindPeekSequence(MethodDefinition method, Mono.Collections.Generic.Collection<Instruction> instructions, out PeekSequence? sequence, out string error)
    {
        sequence = null;
        error = "";
        MethodBody body = method.Body;
        for (int i = 0; i + 9 < instructions.Count; i++)
        {
            if ((instructions[i].OpCode.Code == Code.Callvirt || instructions[i].OpCode.Code == Code.Call)
                && instructions[i].Operand is MethodReference readByte
                && readByte.DeclaringType.FullName == StreamTypeName
                && readByte.Name == "ReadByte"
                && readByte.Parameters.Count == 0
                && i >= 1
                && GetLoadedLocal(body, instructions[i - 1]) is { } streamLocal
                && instructions[i + 1].OpCode.Code == Code.Conv_U1
                && TryGetStoredLocal(body, instructions[i + 2], out VariableDefinition? byteLocal)
                && byteLocal is not null
                && ReferenceEquals(GetLoadedLocal(body, instructions[i + 3]), streamLocal)
                && instructions[i + 4].OpCode.Code == Code.Dup
                && instructions[i + 5].OpCode.Code == Code.Callvirt
                && instructions[i + 5].Operand is MethodReference getPosition
                && getPosition.DeclaringType.FullName == StreamTypeName
                && getPosition.Name == "get_Position"
                && instructions[i + 6].OpCode.Code == Code.Ldc_I4_1
                && instructions[i + 7].OpCode.Code == Code.Conv_I8
                && instructions[i + 8].OpCode.Code == Code.Sub
                && instructions[i + 9].OpCode.Code == Code.Callvirt
                && instructions[i + 9].Operand is MethodReference setPosition
                && setPosition.DeclaringType.FullName == StreamTypeName
                && setPosition.Name == "set_Position")
            {
                sequence = new PeekSequence(
                    StartIndex: i - 1,
                    EndIndex: i + 9,
                    Start: instructions[i - 1],
                    End: instructions[i + 9],
                    StreamLocal: streamLocal,
                    ByteLocal: byteLocal,
                    ReadByteMethod: readByte,
                    GetPositionMethod: getPosition,
                    SetPositionMethod: setPosition);
                return true;
            }
        }

        error = "could not locate the expected Stream::ReadByte/conv.u1/stloc + get_Position/ldc.i4.1/conv.i8/sub/set_Position first-byte peek shape";
        return false;
    }

    private static VariableDefinition? GetLoadedLocal(MethodBody body, Instruction instruction)
    {
        return instruction.OpCode.Code switch
        {
            Code.Ldloc_0 => body.Variables.Count > 0 ? body.Variables[0] : null,
            Code.Ldloc_1 => body.Variables.Count > 1 ? body.Variables[1] : null,
            Code.Ldloc_2 => body.Variables.Count > 2 ? body.Variables[2] : null,
            Code.Ldloc_3 => body.Variables.Count > 3 ? body.Variables[3] : null,
            Code.Ldloc or Code.Ldloc_S => instruction.Operand as VariableDefinition,
            _ => null,
        };
    }

    private static bool TryGetStoredLocal(MethodBody body, Instruction instruction, out VariableDefinition? local)
    {
        local = instruction.OpCode.Code switch
        {
            Code.Stloc_0 => body.Variables.Count > 0 ? body.Variables[0] : null,
            Code.Stloc_1 => body.Variables.Count > 1 ? body.Variables[1] : null,
            Code.Stloc_2 => body.Variables.Count > 2 ? body.Variables[2] : null,
            Code.Stloc_3 => body.Variables.Count > 3 ? body.Variables[3] : null,
            Code.Stloc or Code.Stloc_S => instruction.Operand as VariableDefinition,
            _ => null,
        };
        return local is not null;
    }

    private static void RewritePeekSequence(IList<Instruction> live, PeekSequence peek)
    {
        int start = -1;
        int end = -1;
        for (int i = 0; i < live.Count; i++)
        {
            if (ReferenceEquals(live[i], peek.Start))
            {
                start = i;
            }

            if (ReferenceEquals(live[i], peek.End))
            {
                end = i;
            }
        }

        if (start < 0 || end < start)
        {
            throw new InvalidOperationException("TryReadSaveFile no longer contains the located first-byte peek.");
        }

        Instruction noByte = Instruction.Create(OpCodes.Pop);
        Instruction after = live[end + 1];
        Instruction[] replacement =
        [
            Instruction.Create(OpCodes.Ldloc, peek.StreamLocal),
            Instruction.Create(OpCodes.Callvirt, peek.ReadByteMethod),
            Instruction.Create(OpCodes.Dup),
            Instruction.Create(OpCodes.Ldc_I4_0),
            Instruction.Create(OpCodes.Blt, noByte),
            Instruction.Create(OpCodes.Conv_U1),
            Instruction.Create(OpCodes.Stloc, peek.ByteLocal),
            Instruction.Create(OpCodes.Ldloc, peek.StreamLocal),
            Instruction.Create(OpCodes.Dup),
            Instruction.Create(OpCodes.Callvirt, peek.GetPositionMethod),
            Instruction.Create(OpCodes.Ldc_I4_1),
            Instruction.Create(OpCodes.Conv_I8),
            Instruction.Create(OpCodes.Sub),
            Instruction.Create(OpCodes.Callvirt, peek.SetPositionMethod),
            Instruction.Create(OpCodes.Br, after),
            noByte,
            Instruction.Create(OpCodes.Ldc_I4_0),
            Instruction.Create(OpCodes.Conv_U1),
            Instruction.Create(OpCodes.Stloc, peek.ByteLocal),
        ];

        // Mutate the original start instruction in place so branch/exception anchors pointing at the
        // peek start stay valid; replace only the interior instructions.
        peek.Start.OpCode = replacement[0].OpCode;
        peek.Start.Operand = replacement[0].Operand;
        for (int i = 1; i < replacement.Length; i++)
        {
            live.Insert(start + i, replacement[i]);
        }

        int originalInterior = end - start;
        for (int i = 0; i < originalInterior; i++)
        {
            live.RemoveAt(start + replacement.Length);
        }
    }

    private static (TypeDefinition HelperType, MethodDefinition MoveToBackup) AddBackupRotationHelper(ModuleDefinition module, out MethodDefinition isSj01Method)
    {
        IMetadataScope coreLibrary = module.TypeSystem.CoreLibrary;
        var fileType = new TypeReference("System.IO", "File", module, coreLibrary);
        var fileStreamType = new TypeReference("System.IO", "FileStream", module, coreLibrary);
        TypeReference streamType = FindTypeReference(module, StreamTypeName) ?? new TypeReference("System.IO", "Stream", module, coreLibrary);
        var disposableType = new TypeReference("System", "IDisposable", module, coreLibrary);
        TypeReference stringType = module.TypeSystem.String;
        TypeReference boolType = module.TypeSystem.Boolean;
        TypeReference intType = module.TypeSystem.Int32;
        var byteArrayType = new ArrayType(module.TypeSystem.Byte);

        MethodReference Static(TypeReference declaring, string name, TypeReference returnType, params TypeReference[] parameters)
        {
            var method = new MethodReference(name, returnType, declaring) { HasThis = false, ExplicitThis = false };
            foreach (TypeReference parameter in parameters)
            {
                method.Parameters.Add(new ParameterDefinition(parameter));
            }

            return method;
        }

        MethodReference Instance(TypeReference declaring, string name, TypeReference returnType, params TypeReference[] parameters)
        {
            var method = new MethodReference(name, returnType, declaring) { HasThis = true, ExplicitThis = false };
            foreach (TypeReference parameter in parameters)
            {
                method.Parameters.Add(new ParameterDefinition(parameter));
            }

            return method;
        }

        MethodReference fileExists = Static(fileType, "Exists", boolType, stringType);
        MethodReference fileOpenRead = Static(fileType, "OpenRead", fileStreamType, stringType);
        MethodReference fileMove = Static(fileType, "Move", module.TypeSystem.Void, stringType, stringType, boolType);
        MethodReference streamReadByte = Instance(streamType, "ReadByte", intType);
        MethodReference streamRead = Instance(streamType, "Read", intType, byteArrayType, intType, intType);
        MethodReference streamDispose = Instance(disposableType, "Dispose", module.TypeSystem.Void);

        var helperType = new TypeDefinition(
            "StardewMAPI.Nx.Diagnostics",
            "SaveBackupRotation",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
            module.TypeSystem.Object);

        var isSj01 = new MethodDefinition(
            IsSj01MethodName,
            MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
            boolType);
        isSj01.Parameters.Add(new ParameterDefinition("path", ParameterAttributes.None, stringType));
        isSj01.Body = new MethodBody(isSj01) { InitLocals = true, MaxStackSize = 4 };
        VariableDefinition streamLocal = new(fileStreamType);
        VariableDefinition headerLocal = new(byteArrayType);
        VariableDefinition resultLocal = new(boolType);
        isSj01.Body.Variables.Add(streamLocal);
        isSj01.Body.Variables.Add(headerLocal);
        isSj01.Body.Variables.Add(resultLocal);

        ILProcessor il = isSj01.Body.GetILProcessor();
        Instruction open = Instruction.Create(OpCodes.Ldarg_0);
        Instruction notSj01 = Instruction.Create(OpCodes.Ldc_I4_0);
        Instruction tryStart = Instruction.Create(OpCodes.Ldc_I4_4);
        Instruction end = Instruction.Create(OpCodes.Ldloc, resultLocal);

        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, fileExists);
        il.Emit(OpCodes.Brtrue, open);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        il.Append(open);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, fileOpenRead);
        il.Emit(OpCodes.Stloc, streamLocal);

        il.Append(tryStart);
        il.Emit(OpCodes.Ldc_I4_4);
        il.Emit(OpCodes.Newarr, module.TypeSystem.Byte);
        il.Emit(OpCodes.Stloc, headerLocal);
        il.Emit(OpCodes.Ldloc, streamLocal);
        il.Emit(OpCodes.Ldloc, headerLocal);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldc_I4_4);
        il.Emit(OpCodes.Callvirt, streamRead);
        il.Emit(OpCodes.Ldc_I4_4);
        il.Emit(OpCodes.Bne_Un, notSj01);
        byte[] magic = [(byte)'S', (byte)'J', (byte)'0', (byte)'1'];
        for (int i = 0; i < magic.Length; i++)
        {
            il.Emit(OpCodes.Ldloc, headerLocal);
            il.Emit(OpCodes.Ldc_I4, i);
            il.Emit(OpCodes.Ldelem_U1);
            il.Emit(OpCodes.Ldc_I4, (int)magic[i]);
            il.Emit(OpCodes.Bne_Un, notSj01);
        }

        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stloc, resultLocal);
        Instruction leaveSuccess = Instruction.Create(OpCodes.Leave, end);
        il.Append(leaveSuccess);

        il.Append(notSj01);
        il.Emit(OpCodes.Stloc, resultLocal);
        Instruction leaveFailure = Instruction.Create(OpCodes.Leave, end);
        il.Append(leaveFailure);

        Instruction handlerStartActual = Instruction.Create(OpCodes.Ldloc, streamLocal);
        il.Append(handlerStartActual);
        il.Emit(OpCodes.Callvirt, streamDispose);
        il.Emit(OpCodes.Endfinally);
        il.Append(end);
        il.Emit(OpCodes.Ret);

        isSj01.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
        {
            TryStart = tryStart,
            TryEnd = handlerStartActual,
            HandlerStart = handlerStartActual,
            HandlerEnd = end,
        });

        MethodDefinition moveToBackup = new(
            SaveBackupRotationMethodName,
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
            module.TypeSystem.Void);
        moveToBackup.Parameters.Add(new ParameterDefinition("finalDataPath", ParameterAttributes.None, stringType));
        moveToBackup.Parameters.Add(new ParameterDefinition("oldDataPath", ParameterAttributes.None, stringType));
        moveToBackup.Body = new MethodBody(moveToBackup) { InitLocals = false, MaxStackSize = 4 };
        ILProcessor moveIl = moveToBackup.Body.GetILProcessor();
        Instruction doMove = Instruction.Create(OpCodes.Ldarg_0);
        Instruction afterBackup = Instruction.Create(OpCodes.Ret);
        moveIl.Emit(OpCodes.Ldarg_1);
        moveIl.Emit(OpCodes.Call, fileExists);
        moveIl.Emit(OpCodes.Brfalse, doMove);
        moveIl.Emit(OpCodes.Ldarg_0);
        moveIl.Emit(OpCodes.Call, isSj01);
        moveIl.Emit(OpCodes.Brfalse, doMove);
        moveIl.Emit(OpCodes.Ldarg_1);
        moveIl.Emit(OpCodes.Call, isSj01);
        moveIl.Emit(OpCodes.Brtrue, doMove);
        moveIl.Append(afterBackup);
        moveIl.Append(doMove);
        moveIl.Emit(OpCodes.Ldarg_0);
        moveIl.Emit(OpCodes.Ldarg_1);
        moveIl.Emit(OpCodes.Ldc_I4_1);
        moveIl.Emit(OpCodes.Call, fileMove);
        moveIl.Emit(OpCodes.Ret);

        helperType.Methods.Add(isSj01);
        helperType.Methods.Add(moveToBackup);
        module.Types.Add(helperType);

        foreach (MethodDefinition method in new[] { isSj01, moveToBackup })
        {
            IReadOnlyList<string> errors = IlVerifier.Verify(method);
            if (errors.Count > 0)
            {
                throw new InvalidOperationException($"Generated backup rotation helper '{method.FullName}' failed IL verification: {string.Join("; ", errors)}");
            }
        }

        isSj01Method = isSj01;
        return (helperType, moveToBackup);
    }

    private static AssemblyNameReference EnsureSaveSerializationReference(ModuleDefinition module, Version version)
    {
        foreach (AssemblyNameReference candidate in module.AssemblyReferences)
        {
            if (string.Equals(candidate.Name, GamePatchCatalog.SaveSerializationAssemblyName, StringComparison.Ordinal))
            {
                candidate.Version = version;
                return candidate;
            }
        }

        var reference = new AssemblyNameReference(GamePatchCatalog.SaveSerializationAssemblyName, version);
        module.AssemblyReferences.Add(reference);
        return reference;
    }

    private static TypeReference? FindTypeReference(ModuleDefinition module, string fullName)
    {
        foreach (TypeReference reference in module.GetTypeReferences())
        {
            if (reference.FullName == fullName)
            {
                return reference;
            }
        }

        return null;
    }

    private static bool IsCodecMethod(MethodReference method, string methodName) =>
        method.DeclaringType.FullName == SaveCodecTypeName && method.Name == methodName;

    private static bool IsCodecCall(Instruction instruction, string methodName)
    {
        if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt))
        {
            return false;
        }

        return instruction.Operand is MethodReference method && IsCodecMethod(method, methodName);
    }

    private static bool IsSaveGameSerializerMethod(MethodReference method, string methodName)
    {
        return method is GenericInstanceMethod generic
            && generic.ElementMethod.DeclaringType.FullName == SaveSerializerTypeName
            && generic.ElementMethod.Name == methodName
            && generic.GenericArguments.Count == 1
            && generic.GenericArguments[0].FullName == SaveGameTypeName;
    }

    private static bool IsSaveGameSerializerCall(Instruction instruction, string methodName)
    {
        if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt))
        {
            return false;
        }

        return instruction.Operand is MethodReference method && IsSaveGameSerializerMethod(method, methodName);
    }

    private static bool IsControlFlowTarget(MethodDefinition method, Instruction candidate)
    {
        foreach (Instruction instruction in method.Body.Instructions)
        {
            if (instruction.OpCode.Code is Code.Switch)
            {
                if (instruction.Operand is Instruction[] targets && targets.Any(target => ReferenceEquals(target, candidate)))
                {
                    return true;
                }
            }
            else if (ReferenceEquals(instruction.Operand, candidate))
            {
                return true;
            }
        }

        foreach (ExceptionHandler handler in method.Body.ExceptionHandlers)
        {
            if (ReferenceEquals(handler.TryStart, candidate)
                || ReferenceEquals(handler.TryEnd, candidate)
                || ReferenceEquals(handler.HandlerStart, candidate)
                || ReferenceEquals(handler.HandlerEnd, candidate)
                || ReferenceEquals(handler.FilterStart, candidate))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInsideRange(Instruction? candidate, int startIndex, int endIndex, Mono.Collections.Generic.Collection<Instruction> instructions)
    {
        if (candidate is null)
        {
            return false;
        }

        for (int i = startIndex; i <= endIndex; i++)
        {
            if (ReferenceEquals(instructions[i], candidate))
            {
                return true;
            }
        }

        return false;
    }
}
