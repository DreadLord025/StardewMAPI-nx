using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.CecilIl;

/// <summary>
/// Lightweight IL verifier run on every edited method: validates branch targets, exception handler boundaries,
/// local/argument indices and evaluation-stack depth consistency across the control-flow graph.
/// </summary>
internal static class IlVerifier
{
    private enum FlowKind
    {
        FallThrough,
        Branch,
        ConditionalBranch,
        Switch,
        Leave,
        End,
    }

    /// <summary>Verifies <paramref name="method"/> and returns a list of errors (empty when valid).</summary>
    public static IReadOnlyList<string> Verify(MethodDefinition method)
    {
        ArgumentNullException.ThrowIfNull(method);
        var errors = new List<string>();
        if (!method.HasBody)
        {
            return errors;
        }

        MethodBody body = method.Body;
        Mono.Collections.Generic.Collection<Instruction> instructions = body.Instructions;
        if (instructions.Count == 0)
        {
            errors.Add("method body has no instructions");
            return errors;
        }

        var indexByInstruction = new Dictionary<Instruction, int>(instructions.Count);
        for (int i = 0; i < instructions.Count; i++)
        {
            if (!indexByInstruction.TryAdd(instructions[i], i))
            {
                errors.Add($"duplicate instruction instance at index {i}");
            }
        }

        foreach (Instruction instruction in instructions)
        {
            ValidateOperandReferences(instruction, indexByInstruction, errors);
            ValidateVariableAndArgument(method, instruction, errors);
        }

        ValidateExceptionHandlers(body, indexByInstruction, errors);
        if (errors.Count > 0)
        {
            return errors;
        }

        SimulateStack(method, instructions, indexByInstruction, errors);
        return errors;
    }

    private static void ValidateOperandReferences(
        Instruction instruction,
        Dictionary<Instruction, int> indexByInstruction,
        List<string> errors)
    {
        switch (instruction.Operand)
        {
            case Instruction target when !indexByInstruction.ContainsKey(target):
                errors.Add($"branch target of '{IlFormatting.FormatInstruction(instruction)}' is not an instruction of this method");
                break;
            case Instruction[] targets:
                foreach (Instruction target in targets)
                {
                    if (target is null || !indexByInstruction.ContainsKey(target))
                    {
                        errors.Add("switch target is not an instruction of this method");
                    }
                }

                break;
        }
    }

    private static void ValidateExceptionHandlers(
        MethodBody body,
        Dictionary<Instruction, int> indexByInstruction,
        List<string> errors)
    {
        foreach (ExceptionHandler handler in body.ExceptionHandlers)
        {
            if (handler.TryStart is null || !indexByInstruction.ContainsKey(handler.TryStart))
            {
                errors.Add("exception handler TryStart is not an instruction of this method");
            }

            if (handler.TryEnd is not null && !indexByInstruction.ContainsKey(handler.TryEnd))
            {
                errors.Add("exception handler TryEnd is not an instruction of this method");
            }

            if (handler.HandlerStart is null || !indexByInstruction.ContainsKey(handler.HandlerStart))
            {
                errors.Add("exception handler HandlerStart is not an instruction of this method");
            }

            if (handler.HandlerEnd is not null && !indexByInstruction.ContainsKey(handler.HandlerEnd))
            {
                errors.Add("exception handler HandlerEnd is not an instruction of this method");
            }

            if (handler.HandlerType == ExceptionHandlerType.Filter
                && (handler.FilterStart is null || !indexByInstruction.ContainsKey(handler.FilterStart)))
            {
                errors.Add("filter handler FilterStart is not an instruction of this method");
            }

            if (handler.TryStart is not null
                && handler.TryEnd is not null
                && indexByInstruction.TryGetValue(handler.TryStart, out int tryStart)
                && indexByInstruction.TryGetValue(handler.TryEnd, out int tryEnd)
                && tryStart >= tryEnd)
            {
                errors.Add("exception handler TryStart must precede TryEnd");
            }

            if (handler.HandlerStart is not null
                && handler.HandlerEnd is not null
                && indexByInstruction.TryGetValue(handler.HandlerStart, out int handlerStart)
                && indexByInstruction.TryGetValue(handler.HandlerEnd, out int handlerEnd)
                && handlerStart >= handlerEnd)
            {
                errors.Add("exception handler HandlerStart must precede HandlerEnd");
            }
        }

        // Handler regions must be disjoint or properly nested: partial overlap (for example an original
        // handler ending at afterTry colliding with an appended outer catch handler) is invalid IL even
        // though each boundary is a valid instruction.
        var regions = new List<(int Start, int End, int Index)>();
        for (int i = 0; i < body.ExceptionHandlers.Count; i++)
        {
            ExceptionHandler handler = body.ExceptionHandlers[i];
            Instruction? regionStart = handler.HandlerType == ExceptionHandlerType.Filter && handler.FilterStart is not null
                ? handler.FilterStart
                : handler.HandlerStart;
            if (regionStart is null || !indexByInstruction.TryGetValue(regionStart, out int startIndex))
            {
                continue;
            }

            int endIndex = body.Instructions.Count;
            if (handler.HandlerEnd is not null && indexByInstruction.TryGetValue(handler.HandlerEnd, out int explicitEnd))
            {
                endIndex = explicitEnd;
            }

            if (startIndex >= endIndex)
            {
                continue;
            }

            regions.Add((startIndex, endIndex, i));
        }

        for (int a = 0; a < regions.Count; a++)
        {
            for (int b = a + 1; b < regions.Count; b++)
            {
                (int aStart, int aEnd, int aIndex) = regions[a];
                (int bStart, int bEnd, int bIndex) = regions[b];
                bool overlaps = aStart < bEnd && bStart < aEnd;
                if (!overlaps)
                {
                    continue;
                }

                bool nested = (aStart <= bStart && bEnd <= aEnd) || (bStart <= aStart && aEnd <= bEnd);
                if (!nested)
                {
                    errors.Add($"exception handler regions #{aIndex} [{aStart},{aEnd}) and #{bIndex} [{bStart},{bEnd}) partially overlap");
                }
            }
        }
    }

    private static void ValidateVariableAndArgument(MethodDefinition method, Instruction instruction, List<string> errors)
    {
        Code code = instruction.OpCode.Code;
        MethodBody body = method.Body;
        switch (instruction.Operand)
        {
            case VariableDefinition variable when code is Code.Ldloc or Code.Ldloc_S or Code.Ldloca or Code.Ldloca_S or Code.Stloc or Code.Stloc_S:
                if (variable.Index < 0 || variable.Index >= body.Variables.Count)
                {
                    errors.Add($"local variable V_{variable.Index} is out of range (locals: {body.Variables.Count})");
                }

                break;
            case ParameterDefinition parameter when code is Code.Ldarg or Code.Ldarg_S or Code.Ldarga or Code.Ldarga_S or Code.Starg or Code.Starg_S:
                if (parameter != body.ThisParameter && (parameter.Index < 0 || parameter.Index >= method.Parameters.Count))
                {
                    errors.Add($"argument '{parameter.Name}' is out of range (parameters: {method.Parameters.Count})");
                }

                break;
        }

        int? macroLocal = code switch
        {
            Code.Ldloc_0 or Code.Stloc_0 => 0,
            Code.Ldloc_1 or Code.Stloc_1 => 1,
            Code.Ldloc_2 or Code.Stloc_2 => 2,
            Code.Ldloc_3 or Code.Stloc_3 => 3,
            _ => null,
        };
        if (macroLocal is int localIndex && localIndex >= body.Variables.Count)
        {
            errors.Add($"local variable V_{localIndex} is out of range (locals: {body.Variables.Count})");
        }

        int? macroArgument = code switch
        {
            Code.Ldarg_0 => 0,
            Code.Ldarg_1 => 1,
            Code.Ldarg_2 => 2,
            Code.Ldarg_3 => 3,
            _ => null,
        };
        if (macroArgument is int argumentIndex)
        {
            int argumentCount = method.Parameters.Count + (method.HasThis ? 1 : 0);
            if (argumentIndex >= argumentCount)
            {
                errors.Add($"argument index {argumentIndex} is out of range (arguments: {argumentCount})");
            }
        }
    }

    private static void SimulateStack(
        MethodDefinition method,
        Mono.Collections.Generic.Collection<Instruction> instructions,
        Dictionary<Instruction, int> indexByInstruction,
        List<string> errors)
    {
        int count = instructions.Count;
        var depth = new int[count];
        Array.Fill(depth, -1);
        var queue = new Queue<int>();

        void Seed(int index, int stackDepth, string origin)
        {
            if (index < 0 || index >= count)
            {
                errors.Add($"control flow from {origin} targets index {index} outside the method body");
                return;
            }

            if (depth[index] == -1)
            {
                depth[index] = stackDepth;
                queue.Enqueue(index);
            }
            else if (depth[index] != stackDepth)
            {
                errors.Add($"inconsistent stack depth at #{index} ({IlFormatting.FormatInstruction(instructions[index])}): {depth[index]} vs {stackDepth} from {origin}");
            }
        }

        Seed(0, 0, "method entry");
        foreach (ExceptionHandler handler in method.Body.ExceptionHandlers)
        {
            if (handler.HandlerStart is not null && indexByInstruction.TryGetValue(handler.HandlerStart, out int handlerStart))
            {
                int handlerDepth = handler.HandlerType is ExceptionHandlerType.Catch or ExceptionHandlerType.Filter ? 1 : 0;
                Seed(handlerStart, handlerDepth, "exception handler");
            }

            if (handler.HandlerType == ExceptionHandlerType.Filter
                && handler.FilterStart is not null
                && indexByInstruction.TryGetValue(handler.FilterStart, out int filterStart))
            {
                Seed(filterStart, 1, "exception filter");
            }
        }

        while (queue.Count > 0)
        {
            int index = queue.Dequeue();
            Instruction instruction = instructions[index];
            if (!TryGetStackEffect(method, instruction, out int pop, out int push, out FlowKind flow, out string? error))
            {
                errors.Add($"#{index} '{IlFormatting.FormatInstruction(instruction)}': {error}");
                continue;
            }

            int current = depth[index];
            if (current < pop)
            {
                errors.Add($"stack underflow at #{index} '{IlFormatting.FormatInstruction(instruction)}': needs {pop}, has {current}");
                continue;
            }

            int next = current - pop + push;
            switch (flow)
            {
                case FlowKind.FallThrough:
                    if (index + 1 < count)
                    {
                        Seed(index + 1, next, $"fallthrough from #{index}");
                    }

                    break;
                case FlowKind.Branch:
                    SeedTarget(instruction.Operand as Instruction, next, $"branch from #{index}");
                    break;
                case FlowKind.ConditionalBranch:
                    SeedTarget(instruction.Operand as Instruction, next, $"branch from #{index}");
                    if (index + 1 < count)
                    {
                        Seed(index + 1, next, $"fallthrough from #{index}");
                    }

                    break;
                case FlowKind.Switch:
                    if (instruction.Operand is Instruction[] targets)
                    {
                        foreach (Instruction target in targets)
                        {
                            SeedTarget(target, next, $"switch from #{index}");
                        }
                    }

                    if (index + 1 < count)
                    {
                        Seed(index + 1, next, $"fallthrough from #{index}");
                    }

                    break;
                case FlowKind.Leave:
                    SeedTarget(instruction.Operand as Instruction, 0, $"leave from #{index}");
                    break;
                case FlowKind.End:
                    break;
            }
        }

        void SeedTarget(Instruction? target, int stackDepth, string origin)
        {
            if (target is null)
            {
                errors.Add($"{origin}: missing branch target");
                return;
            }

            if (indexByInstruction.TryGetValue(target, out int targetIndex))
            {
                Seed(targetIndex, stackDepth, origin);
            }
        }
    }

    private static bool TryGetStackEffect(
        MethodDefinition method,
        Instruction instruction,
        out int pop,
        out int push,
        out FlowKind flow,
        out string? error)
    {
        pop = 0;
        push = 0;
        flow = FlowKind.FallThrough;
        error = null;
        OpCode opCode = instruction.OpCode;
        Code code = opCode.Code;

        switch (code)
        {
            case Code.Call:
            case Code.Callvirt:
                if (instruction.Operand is not MethodReference callTarget)
                {
                    error = "call without a method operand";
                    return false;
                }

                pop = callTarget.Parameters.Count + (callTarget.HasThis ? 1 : 0);
                push = IsVoid(callTarget.ReturnType) ? 0 : 1;
                return true;

            case Code.Newobj:
                if (instruction.Operand is not MethodReference constructor)
                {
                    error = "newobj without a constructor operand";
                    return false;
                }

                pop = constructor.Parameters.Count;
                push = 1;
                return true;

            case Code.Calli:
                if (instruction.Operand is not CallSite callSite)
                {
                    error = "calli without a call site operand";
                    return false;
                }

                pop = callSite.Parameters.Count + (callSite.HasThis ? 1 : 0) + 1;
                push = IsVoid(callSite.ReturnType) ? 0 : 1;
                return true;

            case Code.Ret:
                pop = IsVoid(method.ReturnType) ? 0 : 1;
                flow = FlowKind.End;
                return true;

            case Code.Throw:
                pop = 1;
                flow = FlowKind.End;
                return true;

            case Code.Rethrow:
            case Code.Endfinally:
                flow = FlowKind.End;
                return true;

            case Code.Endfilter:
                pop = 1;
                flow = FlowKind.End;
                return true;

            case Code.Jmp:
                flow = FlowKind.End;
                return true;

            case Code.Leave:
            case Code.Leave_S:
                flow = FlowKind.Leave;
                return true;

            case Code.Br:
            case Code.Br_S:
                flow = FlowKind.Branch;
                return true;

            case Code.Brtrue:
            case Code.Brtrue_S:
            case Code.Brfalse:
            case Code.Brfalse_S:
            case Code.Beq:
            case Code.Beq_S:
            case Code.Bge:
            case Code.Bge_S:
            case Code.Bge_Un:
            case Code.Bge_Un_S:
            case Code.Bgt:
            case Code.Bgt_S:
            case Code.Bgt_Un:
            case Code.Bgt_Un_S:
            case Code.Ble:
            case Code.Ble_S:
            case Code.Ble_Un:
            case Code.Ble_Un_S:
            case Code.Blt:
            case Code.Blt_S:
            case Code.Blt_Un:
            case Code.Blt_Un_S:
            case Code.Bne_Un:
            case Code.Bne_Un_S:
                flow = FlowKind.ConditionalBranch;
                break;

            case Code.Switch:
                flow = FlowKind.Switch;
                break;
        }

        int fixedPop = GetFixedPop(opCode.StackBehaviourPop);
        if (fixedPop < 0)
        {
            error = $"unsupported stack pop behaviour '{opCode.StackBehaviourPop}'";
            return false;
        }

        int fixedPush = GetFixedPush(opCode.StackBehaviourPush);
        if (fixedPush < 0)
        {
            error = $"unsupported stack push behaviour '{opCode.StackBehaviourPush}'";
            return false;
        }

        pop = fixedPop;
        push = fixedPush;
        return true;
    }

    private static bool IsVoid(TypeReference type) => type.MetadataType == MetadataType.Void;

    private static int GetFixedPop(StackBehaviour behaviour) => behaviour switch
    {
        StackBehaviour.Pop0 => 0,
        StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
        StackBehaviour.Pop1_pop1
            or StackBehaviour.Popi_pop1
            or StackBehaviour.Popi_popi
            or StackBehaviour.Popi_popi8
            or StackBehaviour.Popi_popr4
            or StackBehaviour.Popi_popr8
            or StackBehaviour.Popref_pop1
            or StackBehaviour.Popref_popi => 2,
        StackBehaviour.Popi_popi_popi
            or StackBehaviour.Popref_popi_popi
            or StackBehaviour.Popref_popi_popi8
            or StackBehaviour.Popref_popi_popr4
            or StackBehaviour.Popref_popi_popr8
            or StackBehaviour.Popref_popi_popref => 3,
        _ => -1,
    };

    private static int GetFixedPush(StackBehaviour behaviour) => behaviour switch
    {
        StackBehaviour.Push0 => 0,
        StackBehaviour.Push1 or StackBehaviour.Pushi or StackBehaviour.Pushi8 or StackBehaviour.Pushr4 or StackBehaviour.Pushr8 or StackBehaviour.Pushref => 1,
        StackBehaviour.Push1_push1 => 2,
        _ => -1,
    };
}
