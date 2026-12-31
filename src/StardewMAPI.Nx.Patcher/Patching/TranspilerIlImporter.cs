using System.Globalization;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using CecilIlVerifier = StardewMAPI.Nx.CecilIl.IlVerifier;
using CecilIlTypeVerifier = StardewMAPI.Nx.CecilIl.IlTypeVerifier;
using MethodBody = Mono.Cecil.Cil.MethodBody;

namespace StardewMAPI.Nx.Patcher;

internal sealed class TranspilerImportResult
{
    public required bool Success { get; init; }

    public string Error { get; init; } = "";

    public int Instructions { get; init; }

    public int ExceptionHandlers { get; init; }

    public int NewLocals { get; init; }

    public int RepairedConversions { get; init; }
}

/// <summary>Snapshot of a method body taken before a transpiler import so a failed import can be rolled back.</summary>
internal sealed class TranspilerBodySnapshot
{
    private readonly List<Instruction> _instructions;
    private readonly List<VariableDefinition> _variables;
    private readonly List<ExceptionHandler> _exceptionHandlers;
    private readonly bool _initLocals;

    private TranspilerBodySnapshot(MethodBody body)
    {
        _instructions = [.. body.Instructions];
        _variables = [.. body.Variables];
        _exceptionHandlers = [.. body.ExceptionHandlers];
        _initLocals = body.InitLocals;
    }

    public static TranspilerBodySnapshot Capture(MethodBody body) => new(body);

    public void Restore(MethodBody body)
    {
        body.Instructions.Clear();
        foreach (Instruction instruction in _instructions)
        {
            body.Instructions.Add(instruction);
        }

        body.Variables.Clear();
        foreach (VariableDefinition variable in _variables)
        {
            body.Variables.Add(variable);
        }

        body.ExceptionHandlers.Clear();
        foreach (ExceptionHandler handler in _exceptionHandlers)
        {
            body.ExceptionHandlers.Add(handler);
        }

        body.InitLocals = _initLocals;
    }
}

/// <summary>
/// Converts the normalized instruction list produced by the transpiler host back into a Cecil method
/// body: opcodes, operands (types/methods/fields/locals/args/strings/primitives), label targets, new
/// locals and <c>ExceptionBlock</c> markers (rebuilt into a validated exception handler table). Short
/// branches are widened to their long forms so later prefix/postfix injection cannot overflow them, and
/// the rebuilt body is checked with the shared <c>IlVerifier</c>; any failure restores the snapshot.
/// </summary>
internal static class TranspilerIlImporter
{
    private const int MaxResultInstructions = 200000;
    private const int MaxResultLocals = 4096;
    private const int MaxNewLocals = 4096;

    private static readonly Dictionary<ushort, OpCode> OpCodesByValue = BuildOpCodeTable();

    private static readonly Dictionary<Code, OpCode> LongBranchForShort = new()
    {
        [Code.Br_S] = OpCodes.Br,
        [Code.Brfalse_S] = OpCodes.Brfalse,
        [Code.Brtrue_S] = OpCodes.Brtrue,
        [Code.Beq_S] = OpCodes.Beq,
        [Code.Bge_S] = OpCodes.Bge,
        [Code.Bge_Un_S] = OpCodes.Bge_Un,
        [Code.Bgt_S] = OpCodes.Bgt,
        [Code.Bgt_Un_S] = OpCodes.Bgt_Un,
        [Code.Ble_S] = OpCodes.Ble,
        [Code.Ble_Un_S] = OpCodes.Ble_Un,
        [Code.Blt_S] = OpCodes.Blt,
        [Code.Blt_Un_S] = OpCodes.Blt_Un,
        [Code.Bne_Un_S] = OpCodes.Bne_Un,
        [Code.Leave_S] = OpCodes.Leave,
    };

    public static TranspilerImportResult Import(
        MethodDefinition method,
        ModuleDefinition targetModule,
        TranspilerResult result,
        CecilTypeResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(targetModule);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(resolver);
        if (!method.HasBody)
        {
            return new TranspilerImportResult { Success = false, Error = $"target method '{MethodInjector.FormatMethod(method)}' has no IL body" };
        }

        MethodBody body = method.Body;
        TranspilerBodySnapshot snapshot = TranspilerBodySnapshot.Capture(body);
        TranspilerImportResult Fail(string error)
        {
            snapshot.Restore(body);
            return new TranspilerImportResult { Success = false, Error = error };
        }

        List<TranspilerInstruction> instructionDtos = result.Instructions ?? [];
        if (instructionDtos.Count == 0)
        {
            return Fail("transpiler produced an empty instruction list");
        }

        if (instructionDtos.Count > MaxResultInstructions)
        {
            return Fail($"transpiler produced {instructionDtos.Count} instructions (limit {MaxResultInstructions})");
        }

        // 1. Create Cecil instructions, widening short branches to long forms. Cecil's Instruction.Create
        //    validates the operand shape, so build neutral nops and assign the opcode/operand directly.
        var instructions = new List<Instruction>(instructionDtos.Count);
        for (int i = 0; i < instructionDtos.Count; i++)
        {
            TranspilerInstruction dto = instructionDtos[i];
            int rawValue = dto.Opcode;
            if (rawValue is < 0 or > ushort.MaxValue)
            {
                return Fail($"#{i} has an invalid opcode value {rawValue}");
            }

            if (!OpCodesByValue.TryGetValue((ushort)rawValue, out OpCode opCode))
            {
                return Fail($"#{i} has an unknown IL opcode value 0x{rawValue:X4} ('{dto.OpcodeName}')");
            }

            if (LongBranchForShort.TryGetValue(opCode.Code, out OpCode longForm))
            {
                opCode = longForm;
            }

            Instruction instruction = Instruction.Create(OpCodes.Nop);
            instruction.OpCode = opCode;
            instructions.Add(instruction);
        }

        // 2. Map label ids to the instruction that carries them.
        var labelTargets = new Dictionary<int, Instruction>();
        var labelOwners = new Dictionary<int, int>();
        for (int i = 0; i < instructionDtos.Count; i++)
        {
            List<int>? labels = instructionDtos[i].Labels;
            if (labels is null)
            {
                continue;
            }

            foreach (int label in labels.Distinct())
            {
                if (labelTargets.TryGetValue(label, out Instruction? existing) && !ReferenceEquals(existing, instructions[i]))
                {
                    return Fail($"label {label} is attached to more than one instruction (#{labelOwners[label]} and #{i})");
                }

                labelTargets[label] = instructions[i];
                labelOwners[label] = i;
            }
        }

        // 3. Collect new local types (index >= original local count) and resolve them.
        int originalLocalCount = body.Variables.Count;
        var localTypes = new SortedDictionary<int, (string Type, string? Assembly)>();
        List<TranspilerLocal> declaredLocals = result.Locals ?? [];
        if (declaredLocals.Count > MaxResultLocals)
        {
            return Fail($"transpiler declared {declaredLocals.Count} locals (limit {MaxResultLocals})");
        }

        foreach (TranspilerLocal local in declaredLocals)
        {
            if (local.Index < 0)
            {
                return Fail($"transpiler declared local V_{local.Index} with a negative index");
            }

            if (string.IsNullOrEmpty(local.Type))
            {
                continue;
            }

            if (!localTypes.TryAdd(local.Index, (local.Type, local.Assembly)))
            {
                return Fail($"transpiler declared local V_{local.Index} more than once");
            }
        }

        foreach (TranspilerInstruction dto in instructionDtos)
        {
            if (dto.Operand is { Kind: "local", Int: not null, Type: not null } localOperand)
            {
                if (localOperand.Int.Value < 0 || localOperand.Int.Value > int.MaxValue)
                {
                    return Fail($"local operand V_{localOperand.Int.Value} has an invalid index");
                }

                int localIndex = (int)localOperand.Int.Value;
                if (localIndex >= originalLocalCount && localIndex - originalLocalCount >= MaxNewLocals)
                {
                    return Fail($"local V_{localIndex} exceeds the new-local limit (original locals: {originalLocalCount}, limit {MaxNewLocals} new locals)");
                }

                if (localIndex >= originalLocalCount && !localTypes.ContainsKey(localIndex))
                {
                    localTypes[localIndex] = (localOperand.Type, localOperand.Assembly);
                }
            }
        }

        var newLocals = new List<VariableDefinition>();
        if (localTypes.Count > 0)
        {
            int highestIndex = localTypes.Keys.Max();
            if ((long)highestIndex - originalLocalCount + 1 > MaxNewLocals)
            {
                return Fail($"transpiler new local index V_{highestIndex} exceeds the limit ({MaxNewLocals} new locals from original count {originalLocalCount})");
            }

            for (int localIndex = originalLocalCount; localIndex <= highestIndex; localIndex++)
            {
                if (!localTypes.TryGetValue(localIndex, out var localType))
                {
                    // Gap left by a declared-but-unused local: keep indexes stable with an object placeholder.
                    newLocals.Add(new VariableDefinition(targetModule.TypeSystem.Object));
                    continue;
                }

                if (!resolver.TryResolveType(localType.Type, localType.Assembly, out TypeReference? resolvedLocalType, out string localError))
                {
                    return Fail($"local V_{localIndex} of type '{localType.Type}' could not be resolved: {localError}");
                }

                newLocals.Add(new VariableDefinition(resolvedLocalType!));
            }
        }

        VariableDefinition? GetVariable(int localIndex)
        {
            if (localIndex < 0)
            {
                return null;
            }

            if (localIndex < originalLocalCount)
            {
                return body.Variables[localIndex];
            }

            int newIndex = localIndex - originalLocalCount;
            return newIndex < newLocals.Count ? newLocals[newIndex] : null;
        }

        // 4. Translate operands.
        for (int i = 0; i < instructionDtos.Count; i++)
        {
            if (!TryCreateOperand(instructions[i], instructionDtos[i], i, method, GetVariable, labelTargets, resolver, out object? operand, out string operandError))
            {
                return Fail(operandError);
            }

            instructions[i].Operand = operand;
        }

        // 5. Rebuild exception handlers from CodeInstruction.blocks markers.
        if (!TryBuildExceptionHandlers(instructions, instructionDtos, resolver, out List<ExceptionHandler> handlers, out string blockError))
        {
            return Fail(blockError);
        }

        // 6. Commit to the method body, then verify.
        body.Instructions.Clear();
        foreach (Instruction instruction in instructions)
        {
            body.Instructions.Add(instruction);
        }

        body.ExceptionHandlers.Clear();
        foreach (ExceptionHandler handler in handlers)
        {
            body.ExceptionHandlers.Add(handler);
        }

        foreach (VariableDefinition variable in newLocals)
        {
            body.Variables.Add(variable);
        }

        body.InitLocals = true;

        IReadOnlyList<string> verificationErrors = CecilIlVerifier.Verify(method);
        if (verificationErrors.Count > 0)
        {
            string details = string.Join("; ", verificationErrors.Take(3));
            if (verificationErrors.Count > 3)
            {
                details += $"; (+{verificationErrors.Count - 3} more)";
            }

            return Fail($"transpiled IL failed verification: {details}");
        }

        IReadOnlyList<StardewMAPI.Nx.CecilIl.IlTypeIssue> typeIssues = CecilIlTypeVerifier.Verify(method);
        int repairedConversions = 0;
        if (typeIssues.Count > 0)
        {
            repairedConversions = TranspilerIlRepair.RepairNumericConversions(method, typeIssues);
            if (repairedConversions > 0)
            {
                verificationErrors = CecilIlVerifier.Verify(method);
                if (verificationErrors.Count > 0)
                {
                    string details = string.Join("; ", verificationErrors.Take(3));
                    if (verificationErrors.Count > 3)
                    {
                        details += $"; (+{verificationErrors.Count - 3} more)";
                    }

                    return Fail($"transpiled IL failed verification after conversion repair: {details}");
                }

                typeIssues = CecilIlTypeVerifier.Verify(method);
            }

            if (typeIssues.Count > 0)
            {
                string details = string.Join("; ", typeIssues.Take(3).Select(issue => issue.Message));
                if (typeIssues.Count > 3)
                {
                    details += $"; (+{typeIssues.Count - 3} more)";
                }

                return Fail($"transpiled IL failed type verification: {details}");
            }
        }

        return new TranspilerImportResult
        {
            Success = true,
            Instructions = body.Instructions.Count,
            ExceptionHandlers = handlers.Count,
            NewLocals = newLocals.Count,
            RepairedConversions = repairedConversions,
        };
    }

    private static bool TryCreateOperand(
        Instruction instruction,
        TranspilerInstruction dto,
        int index,
        MethodDefinition method,
        Func<int, VariableDefinition?> getVariable,
        IReadOnlyDictionary<int, Instruction> labelTargets,
        CecilTypeResolver resolver,
        out object? operand,
        out string error)
    {
        operand = null;
        error = "";
        OpCode opcode = instruction.OpCode;
        TranspilerOperand? source = dto.Operand;
        string kind = source?.Kind ?? "null";
        string where = $"#{index} '{opcode.Name}'";

        if (kind == "null")
        {
            if (opcode.OperandType != OperandType.InlineNone)
            {
                error = $"{where} requires an operand but none was provided";
                return false;
            }

            return true;
        }

        if (opcode.OperandType == OperandType.InlineNone)
        {
            error = $"{where} does not take an operand (got '{kind}')";
            return false;
        }

        switch (kind)
        {
            case "int32":
            case "int64":
                if (source!.Int is not long integerValue)
                {
                    error = $"{where} '{kind}' operand has no integer value";
                    return false;
                }

                return TryCreateIntegerOperand(instruction, integerValue, where, method, getVariable, out operand, out error);

            case "single":
            case "double":
                if (source!.Float is not double floatingValue)
                {
                    error = $"{where} '{kind}' operand has no floating point value";
                    return false;
                }

                if (opcode.OperandType == OperandType.ShortInlineR)
                {
                    operand = (float)floatingValue;
                    return true;
                }

                if (opcode.OperandType == OperandType.InlineR)
                {
                    operand = floatingValue;
                    return true;
                }

                error = $"{where} does not take a floating point operand";
                return false;

            case "string":
                if (opcode.OperandType != OperandType.InlineString)
                {
                    error = $"{where} does not take a string operand";
                    return false;
                }

                operand = source!.String ?? "";
                return true;

            case "label":
                if (opcode.OperandType is not (OperandType.ShortInlineBrTarget or OperandType.InlineBrTarget))
                {
                    error = $"{where} does not take a branch target operand";
                    return false;
                }

                if (source!.Labels is not { Count: 1 })
                {
                    error = $"{where} 'label' operand must carry exactly one label id";
                    return false;
                }

                if (!labelTargets.TryGetValue(source.Labels[0], out Instruction? branchTarget))
                {
                    error = $"{where} branches to label {source.Labels[0]}, which is not attached to any instruction";
                    return false;
                }

                operand = branchTarget;
                return true;

            case "labels":
                if (opcode.OperandType != OperandType.InlineSwitch)
                {
                    error = $"{where} does not take a switch target list";
                    return false;
                }

                List<int> switchLabels = source!.Labels ?? [];
                var switchTargets = new Instruction[switchLabels.Count];
                for (int i = 0; i < switchLabels.Count; i++)
                {
                    if (!labelTargets.TryGetValue(switchLabels[i], out Instruction? switchTarget))
                    {
                        error = $"{where} switch target label {switchLabels[i]} is not attached to any instruction";
                        return false;
                    }

                    switchTargets[i] = switchTarget;
                }

                operand = switchTargets;
                return true;

            case "local":
                if (source!.Int is not long localIndexValue || localIndexValue is < 0 or > int.MaxValue)
                {
                    error = $"{where} 'local' operand has an invalid index";
                    return false;
                }

                if (!IsLocalOpcode(opcode))
                {
                    error = $"{where} does not take a local variable operand";
                    return false;
                }

                VariableDefinition? variable = getVariable((int)localIndexValue);
                if (variable is null)
                {
                    error = $"{where} references local V_{localIndexValue}, which is out of range";
                    return false;
                }

                operand = variable;
                return true;

            case "arg":
                if (source!.Int is not long argumentIndexValue || argumentIndexValue is < 0 or > int.MaxValue)
                {
                    error = $"{where} 'arg' operand has an invalid index";
                    return false;
                }

                if (!IsArgumentOpcode(opcode))
                {
                    error = $"{where} does not take an argument operand";
                    return false;
                }

                if (!TryGetArgument(method, (int)argumentIndexValue, out ParameterDefinition? argument))
                {
                    error = $"{where} references argument {argumentIndexValue}, which is out of range for '{MethodInjector.FormatMethod(method)}'";
                    return false;
                }

                operand = argument;
                return true;

            case "type":
                if (opcode.OperandType is not (OperandType.InlineType or OperandType.InlineTok))
                {
                    error = $"{where} does not take a type operand";
                    return false;
                }

                if (source!.Type is null)
                {
                    error = $"{where} type operand is missing its type name";
                    return false;
                }

                string typeError = "";
                if (!resolver.TryResolveType(source.Type, source.Assembly, out TypeReference? typeReference, out typeError))
                {
                    error = $"{where} type operand could not be resolved: {typeError}";
                    return false;
                }

                operand = typeReference;
                return true;

            case "method":
                if (opcode.OperandType is not (OperandType.InlineMethod or OperandType.InlineTok))
                {
                    error = $"{where} does not take a method operand";
                    return false;
                }

                if (!resolver.TryResolveMethod(source!, out MethodReference? methodReference, out string methodError))
                {
                    error = $"{where} method operand could not be resolved: {methodError}";
                    return false;
                }

                operand = methodReference;
                return true;

            case "field":
                if (opcode.OperandType is not (OperandType.InlineField or OperandType.InlineTok))
                {
                    error = $"{where} does not take a field operand";
                    return false;
                }

                if (!resolver.TryResolveField(source!, out FieldReference? fieldReference, out string fieldError))
                {
                    error = $"{where} field operand could not be resolved: {fieldError}";
                    return false;
                }

                operand = fieldReference;
                return true;

            case "unsupported":
                error = $"{where} uses an operand that cannot be represented as static IL ({source!.Name ?? "unsupported"})";
                return false;

            default:
                error = $"{where} has unsupported operand kind '{kind}'";
                return false;
        }
    }

    private static bool TryCreateIntegerOperand(
        Instruction instruction,
        long value,
        string where,
        MethodDefinition method,
        Func<int, VariableDefinition?> getVariable,
        out object? operand,
        out string error)
    {
        operand = null;
        error = "";
        OpCode opcode = instruction.OpCode;
        switch (opcode.Code)
        {
            case Code.Ldc_I4_S:
                if (value is < sbyte.MinValue or > sbyte.MaxValue)
                {
                    error = $"{where} value {value.ToString(CultureInfo.InvariantCulture)} does not fit in an sbyte";
                    return false;
                }

                operand = (sbyte)value;
                return true;

            case Code.Ldc_I4:
                if (value is < int.MinValue or > int.MaxValue)
                {
                    error = $"{where} value {value.ToString(CultureInfo.InvariantCulture)} does not fit in an int32";
                    return false;
                }

                operand = (int)value;
                return true;

            case Code.Ldc_I8:
                operand = value;
                return true;

            case Code.Ldarg:
            case Code.Ldarg_S:
            case Code.Ldarga:
            case Code.Ldarga_S:
            case Code.Starg:
            case Code.Starg_S:
                if (value is < 0 or > int.MaxValue)
                {
                    error = $"{where} argument index {value.ToString(CultureInfo.InvariantCulture)} is out of range";
                    return false;
                }

                if (!TryGetArgument(method, (int)value, out ParameterDefinition? argument))
                {
                    error = $"{where} references argument {value.ToString(CultureInfo.InvariantCulture)}, which is out of range for '{MethodInjector.FormatMethod(method)}'";
                    return false;
                }

                operand = argument;
                return true;

            case Code.Ldloc:
            case Code.Ldloc_S:
            case Code.Ldloca:
            case Code.Ldloca_S:
            case Code.Stloc:
            case Code.Stloc_S:
                if (value is < 0 or > int.MaxValue)
                {
                    error = $"{where} local index {value.ToString(CultureInfo.InvariantCulture)} is out of range";
                    return false;
                }

                VariableDefinition? variable = getVariable((int)value);
                if (variable is null)
                {
                    error = $"{where} references local V_{value.ToString(CultureInfo.InvariantCulture)}, which is out of range";
                    return false;
                }

                operand = variable;
                return true;

            default:
                if (opcode.OperandType == OperandType.ShortInlineI)
                {
                    if (value is < sbyte.MinValue or > sbyte.MaxValue)
                    {
                        error = $"{where} value {value.ToString(CultureInfo.InvariantCulture)} does not fit in an sbyte";
                        return false;
                    }

                    operand = (sbyte)value;
                    return true;
                }

                if (opcode.OperandType == OperandType.InlineI)
                {
                    if (value is < int.MinValue or > int.MaxValue)
                    {
                        error = $"{where} value {value.ToString(CultureInfo.InvariantCulture)} does not fit in an int32";
                        return false;
                    }

                    operand = (int)value;
                    return true;
                }

                if (opcode.OperandType == OperandType.InlineI8)
                {
                    operand = value;
                    return true;
                }

                error = $"{where} does not take an integer operand";
                return false;
        }
    }

    private static bool TryBuildExceptionHandlers(
        List<Instruction> instructions,
        List<TranspilerInstruction> dtos,
        CecilTypeResolver resolver,
        out List<ExceptionHandler> handlers,
        out string error)
    {
        handlers = [];
        error = "";
        var clauses = new List<HandlerDraft>();
        var openBlocks = new Stack<BlockState>();
        int order = 0;

        for (int i = 0; i < dtos.Count; i++)
        {
            List<TranspilerBlock>? blocks = dtos[i].Blocks;
            if (blocks is null)
            {
                continue;
            }

            foreach (TranspilerBlock block in blocks)
            {
                Instruction current = instructions[i];
                switch (block.Type)
                {
                    case "BeginExceptionBlock":
                        openBlocks.Push(new BlockState { TryStart = current, Order = order++ });
                        break;

                    case "BeginExceptFilterBlock":
                    {
                        if (openBlocks.Count == 0)
                        {
                            error = $"#{i} has BeginExceptFilterBlock without an open try block";
                            return false;
                        }

                        BlockState state = openBlocks.Peek();
                        if (state.PendingFilter is not null || state.Current?.HandlerType is ExceptionHandlerType.Finally or ExceptionHandlerType.Fault)
                        {
                            error = $"#{i} has a misplaced BeginExceptFilterBlock";
                            return false;
                        }

                        CloseCurrent(state, current, clauses);
                        if (!state.HasRegion)
                        {
                            state.FirstRegionStart = current;
                            state.HasRegion = true;
                        }

                        state.PendingFilter = new HandlerDraft
                        {
                            HandlerType = ExceptionHandlerType.Filter,
                            TryStart = state.TryStart,
                            TryEnd = state.FirstRegionStart,
                            FilterStart = current,
                            Order = state.Order,
                            Sequence = order++,
                        };
                        break;
                    }

                    case "BeginCatchBlock":
                    {
                        if (openBlocks.Count == 0)
                        {
                            error = $"#{i} has BeginCatchBlock without an open try block";
                            return false;
                        }

                        BlockState state = openBlocks.Peek();
                        if (state.PendingFilter is not null)
                        {
                            // For filters, BeginCatchBlock marks the start of the handler that follows the filter code.
                            state.PendingFilter.HandlerStart = current;
                            state.Current = state.PendingFilter;
                            state.PendingFilter = null;
                            break;
                        }

                        TypeReference? catchType = null;
                        if (block.CatchType is null)
                        {
                            error = $"#{i} has BeginCatchBlock without a catch type";
                            return false;
                        }

                        string typeError = "";
                        if (!resolver.TryResolveType(block.CatchType, block.CatchAssembly, out catchType, out typeError))
                        {
                            error = $"#{i} catch type '{block.CatchType}' could not be resolved: {typeError}";
                            return false;
                        }

                        if (state.Current?.HandlerType is ExceptionHandlerType.Finally or ExceptionHandlerType.Fault)
                        {
                            error = $"#{i} has BeginCatchBlock after a finally/fault handler";
                            return false;
                        }

                        CloseCurrent(state, current, clauses);
                        if (!state.HasRegion)
                        {
                            state.FirstRegionStart = current;
                            state.HasRegion = true;
                        }

                        state.Current = new HandlerDraft
                        {
                            HandlerType = ExceptionHandlerType.Catch,
                            TryStart = state.TryStart,
                            TryEnd = state.FirstRegionStart,
                            HandlerStart = current,
                            CatchType = catchType,
                            Order = state.Order,
                            Sequence = order++,
                        };
                        break;
                    }

                    case "BeginFinallyBlock":
                    case "BeginFaultBlock":
                    {
                        if (openBlocks.Count == 0)
                        {
                            error = $"#{i} has {block.Type} without an open try block";
                            return false;
                        }

                        BlockState state = openBlocks.Peek();
                        if (state.PendingFilter is not null)
                        {
                            error = $"#{i} has {block.Type} while a filter block has no handler start";
                            return false;
                        }

                        if (state.Current?.HandlerType is ExceptionHandlerType.Finally or ExceptionHandlerType.Fault)
                        {
                            error = $"#{i} has {block.Type} after a finally/fault handler";
                            return false;
                        }

                        CloseCurrent(state, current, clauses);
                        if (!state.HasRegion)
                        {
                            state.FirstRegionStart = current;
                            state.HasRegion = true;
                        }

                        state.Current = new HandlerDraft
                        {
                            HandlerType = block.Type == "BeginFinallyBlock" ? ExceptionHandlerType.Finally : ExceptionHandlerType.Fault,
                            TryStart = state.TryStart,

                            // A finally/fault clause protects the try body and any preceding catch handlers,
                            // so its protected region ends at its own handler start.
                            TryEnd = current,
                            HandlerStart = current,
                            Order = state.Order,
                            Sequence = order++,
                        };
                        break;
                    }

                    case "EndExceptionBlock":
                    {
                        if (openBlocks.Count == 0)
                        {
                            error = $"#{i} has EndExceptionBlock without an open try block";
                            return false;
                        }

                        BlockState state = openBlocks.Pop();
                        if (state.PendingFilter is not null)
                        {
                            error = $"#{i} has EndExceptionBlock while a filter block has no handler start";
                            return false;
                        }

                        if (state.Current is null)
                        {
                            error = $"#{i} has EndExceptionBlock without any handler";
                            return false;
                        }

                        state.Current.HandlerEnd = i + 1 < instructions.Count ? instructions[i + 1] : null;
                        clauses.Add(state.Current);
                        state.Current = null;
                        break;
                    }

                    default:
                        error = $"#{i} has unknown exception block type '{block.Type}'";
                        return false;
                }
            }
        }

        if (openBlocks.Count > 0)
        {
            error = "exception block stack is not empty at the end of the method (missing EndExceptionBlock)";
            return false;
        }

        // A handler that ends on the last instruction has no exclusive end boundary yet; append a nop
        // anchor so later prefix/postfix injection does not extend the handler over the epilogue.
        if (clauses.Any(clause => clause.HandlerEnd is null || clause.TryEnd is null))
        {
            Instruction anchor = Instruction.Create(OpCodes.Nop);
            instructions.Add(anchor);
            foreach (HandlerDraft clause in clauses)
            {
                clause.HandlerEnd ??= anchor;
                clause.TryEnd ??= anchor;
            }
        }

        var indexOf = new Dictionary<Instruction, int>(instructions.Count);
        for (int i = 0; i < instructions.Count; i++)
        {
            indexOf[instructions[i]] = i;
        }

        foreach (HandlerDraft clause in clauses)
        {
            if (clause.TryStart is null || clause.TryEnd is null || !indexOf.TryGetValue(clause.TryStart, out int tryStart) || !indexOf.TryGetValue(clause.TryEnd, out int tryEnd))
            {
                error = "exception handler has an invalid try region boundary";
                return false;
            }

            if (tryStart >= tryEnd)
            {
                error = $"exception handler try region [{tryStart}..{tryEnd}) is empty or inverted";
                return false;
            }

            if (clause.HandlerType == ExceptionHandlerType.Filter && clause.FilterStart is null)
            {
                error = "filter exception handler has no filter start";
                return false;
            }

            if (clause.HandlerStart is null || !indexOf.TryGetValue(clause.HandlerStart, out int handlerStart))
            {
                error = "exception handler has no valid handler start";
                return false;
            }

            if (!indexOf.TryGetValue(clause.HandlerEnd!, out int handlerEnd) || handlerStart >= handlerEnd)
            {
                error = $"exception handler range [{handlerStart}..{handlerEnd}) is empty or inverted";
                return false;
            }

            if (clause.HandlerType == ExceptionHandlerType.Catch && clause.CatchType is null)
            {
                error = "catch exception handler has no catch type";
                return false;
            }
        }

        // Order clauses innermost-first (nested clauses before their container), keeping sibling clauses
        // in source order: the same order Roslyn emits, accepted by the Mono AOT toolchain.
        var depths = new Dictionary<HandlerDraft, int>();
        foreach (HandlerDraft inner in clauses)
        {
            int depth = 0;
            foreach (HandlerDraft outer in clauses)
            {
                if (!ReferenceEquals(outer, inner) && Encloses(outer, inner, indexOf))
                {
                    depth++;
                }
            }

            depths[inner] = depth;
        }

        clauses.Sort((left, right) =>
        {
            int comparison = depths[right].CompareTo(depths[left]);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = indexOf[left.TryStart!].CompareTo(indexOf[right.TryStart!]);
            return comparison != 0 ? comparison : left.Sequence.CompareTo(right.Sequence);
        });

        foreach (HandlerDraft clause in clauses)
        {
            handlers.Add(new ExceptionHandler(clause.HandlerType)
            {
                TryStart = clause.TryStart,
                TryEnd = clause.TryEnd,
                HandlerStart = clause.HandlerStart,
                HandlerEnd = clause.HandlerEnd,
                FilterStart = clause.HandlerType == ExceptionHandlerType.Filter ? clause.FilterStart : null,
                CatchType = clause.HandlerType == ExceptionHandlerType.Catch ? clause.CatchType : null,
            });
        }

        return true;
    }

    private static void CloseCurrent(BlockState state, Instruction atInstruction, List<HandlerDraft> clauses)
    {
        if (state.Current is null)
        {
            return;
        }

        state.Current.HandlerEnd = atInstruction;
        clauses.Add(state.Current);
        state.Current = null;
    }

    private static bool Encloses(HandlerDraft outer, HandlerDraft inner, Dictionary<Instruction, int> indexOf)
    {
        int outerTryStart = indexOf[outer.TryStart!];
        int outerTryEnd = outer.TryEnd is not null && indexOf.TryGetValue(outer.TryEnd, out int tryEnd) ? tryEnd : int.MaxValue;
        int innerTryStart = indexOf[inner.TryStart!];

        // Nested try inside the outer try body. A strictly later start keeps sibling clauses sharing a
        // try start (multiple catches / finally of the same try) in source order.
        if (innerTryStart > outerTryStart && innerTryStart < outerTryEnd)
        {
            return true;
        }

        Instruction? regionStartReference = outer.FilterStart ?? outer.HandlerStart;
        if (regionStartReference is null || !indexOf.TryGetValue(regionStartReference, out int regionStart))
        {
            return false;
        }

        int regionEnd = outer.HandlerEnd is not null && indexOf.TryGetValue(outer.HandlerEnd, out int handlerEnd) ? handlerEnd : int.MaxValue;
        return innerTryStart >= regionStart && innerTryStart < regionEnd;
    }

    private static bool TryGetArgument(MethodDefinition method, int argumentIndex, out ParameterDefinition? parameter)
    {
        parameter = null;
        if (argumentIndex < 0)
        {
            return false;
        }

        int offset = method.HasThis ? 1 : 0;
        if (argumentIndex == 0 && method.HasThis)
        {
            parameter = method.Body.ThisParameter;
            return true;
        }

        int parameterIndex = argumentIndex - offset;
        if (parameterIndex >= 0 && parameterIndex < method.Parameters.Count)
        {
            parameter = method.Parameters[parameterIndex];
            return true;
        }

        return false;
    }

    private static bool IsLocalOpcode(OpCode opcode) => opcode.Code is
        Code.Ldloc or Code.Ldloc_S or Code.Ldloca or Code.Ldloca_S or
        Code.Stloc or Code.Stloc_S;

    private static bool IsArgumentOpcode(OpCode opcode) => opcode.Code is
        Code.Ldarg or Code.Ldarg_S or Code.Ldarga or Code.Ldarga_S or
        Code.Starg or Code.Starg_S;

    private static Dictionary<ushort, OpCode> BuildOpCodeTable()
    {
        var table = new Dictionary<ushort, OpCode>();
        foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.FieldType == typeof(OpCode) && field.GetValue(null) is OpCode opCode)
            {
                table[unchecked((ushort)opCode.Value)] = opCode;
            }
        }

        return table;
    }

    private sealed class BlockState
    {
        public required Instruction TryStart { get; init; }

        public Instruction? FirstRegionStart { get; set; }

        public bool HasRegion { get; set; }

        public HandlerDraft? Current { get; set; }

        public HandlerDraft? PendingFilter { get; set; }

        public int Order { get; init; }
    }

    private sealed class HandlerDraft
    {
        public ExceptionHandlerType HandlerType { get; init; }

        public required Instruction TryStart { get; set; }

        public Instruction? TryEnd { get; set; }

        public Instruction? HandlerStart { get; set; }

        public Instruction? HandlerEnd { get; set; }

        public Instruction? FilterStart { get; init; }

        public TypeReference? CatchType { get; init; }

        public int Order { get; init; }

        public int Sequence { get; init; }
    }
}
