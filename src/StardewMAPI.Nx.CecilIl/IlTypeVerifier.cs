using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.CecilIl;

/// <summary>Evaluation-stack value category used by the type-aware verifier.</summary>
internal enum IlValueKind
{
    Unknown,
    Int32,
    Int64,
    NativeInt,
    Float32,
    Float64,
    ObjectRef,
    ValueType,
    ByRef,
}

/// <summary>A single evaluation-stack value with an optional concrete type reference.</summary>
internal readonly struct IlValue
{
    public IlValue(IlValueKind kind, TypeReference? type = null)
    {
        Kind = kind;
        Type = type;
    }

    public IlValueKind Kind { get; }

    public TypeReference? Type { get; }

    public static IlValue Unknown => new(IlValueKind.Unknown);

    public static IlValue Int32 => new(IlValueKind.Int32, null);

    public bool IsNumeric => Kind is IlValueKind.Int32 or IlValueKind.Int64 or IlValueKind.NativeInt or IlValueKind.Float32 or IlValueKind.Float64;

    public bool IsInteger => Kind is IlValueKind.Int32 or IlValueKind.Int64 or IlValueKind.NativeInt;

    public bool IsFloat => Kind is IlValueKind.Float32 or IlValueKind.Float64;

    public bool IsReferenceLike => Kind is IlValueKind.ObjectRef or IlValueKind.ByRef;
}

/// <summary>One definite IL stack-type violation found by <see cref="IlTypeVerifier"/>.</summary>
internal sealed class IlTypeIssue
{
    public required int Index { get; init; }

    public required Instruction Instruction { get; init; }

    public required string Message { get; init; }

    /// <summary>True when the issue is a mixed int/float arithmetic operand pair that can be repaired by conv.r4/conv.r8.</summary>
    public bool CanRepairNumeric { get; init; }

    public IlValueKind LeftKind { get; init; }

    public IlValueKind RightKind { get; init; }

    /// <summary>True when an argument with a mixed int/float stack type is passed to a call and can be converted at the call site.</summary>
    public bool CanRepairCallArgument { get; init; }

    public int ArgumentIndex { get; init; }

    public IlValueKind[]? ArgumentKinds { get; init; }

    public IlValueKind[]? ParameterKinds { get; init; }
}

/// <summary>
/// Type-aware IL verifier for transpiler output (Mono AOT rejects methods that pass depth-only
/// verification but have mismatched evaluation-stack types, e.g. <c>int32 * float32</c> or an
/// instance call whose <c>this</c> has the wrong type). The verifier is deliberately conservative:
/// unknown values and unresolvable types are compatible, and branch joins widen differing types to
/// unknown, so only definite violations are reported.
/// </summary>
internal static class IlTypeVerifier
{
    private enum Flow
    {
        FallThrough,
        Branch,
        ConditionalBranch,
        Switch,
        Leave,
        End,
    }

    public static IReadOnlyList<IlTypeIssue> Verify(MethodDefinition method)
    {
        ArgumentNullException.ThrowIfNull(method);
        if (!method.HasBody || method.Body.Instructions.Count == 0)
        {
            return [];
        }

        return new Simulation(method).Run();
    }

    private sealed class Simulation
    {
        private readonly MethodDefinition _method;
        private readonly MethodBody _body;
        private readonly Mono.Collections.Generic.Collection<Instruction> _instructions;
        private readonly Dictionary<Instruction, int> _indexOf;
        private readonly IlValue[]?[] _states;
        private readonly bool[] _queued;
        private readonly Queue<int> _queue = new();
        private readonly List<IlTypeIssue> _issues = [];
        private readonly Dictionary<string, IlValue> _typeCache = new(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> _valueTypeCache = new(StringComparer.Ordinal);

        public Simulation(MethodDefinition method)
        {
            _method = method;
            _body = method.Body;
            _instructions = _body.Instructions;
            _indexOf = new Dictionary<Instruction, int>(_instructions.Count);
            for (int i = 0; i < _instructions.Count; i++)
            {
                _indexOf[_instructions[i]] = i;
            }

            _states = new IlValue[_instructions.Count][];
            _queued = new bool[_instructions.Count];
        }

        public IReadOnlyList<IlTypeIssue> Run()
        {
            Seed(0, []);
            foreach (ExceptionHandler handler in _body.ExceptionHandlers)
            {
                if (handler.HandlerStart is not null && _indexOf.TryGetValue(handler.HandlerStart, out int handlerStart))
                {
                    if (handler.HandlerType is ExceptionHandlerType.Catch or ExceptionHandlerType.Filter)
                    {
                        Seed(handlerStart, [new IlValue(IlValueKind.ObjectRef, handler.CatchType)]);
                    }
                    else
                    {
                        Seed(handlerStart, []);
                    }
                }

                if (handler.HandlerType == ExceptionHandlerType.Filter
                    && handler.FilterStart is not null
                    && _indexOf.TryGetValue(handler.FilterStart, out int filterStart))
                {
                    Seed(filterStart, [new IlValue(IlValueKind.ObjectRef, null)]);
                }
            }

            int guard = Math.Max(2000, _instructions.Count * 40);
            while (_queue.Count > 0 && guard-- > 0)
            {
                int index = _queue.Dequeue();
                _queued[index] = false;
                Process(index);
            }

            _issues.Sort((left, right) => left.Index.CompareTo(right.Index));
            return _issues;
        }

        private void Seed(int index, IReadOnlyList<IlValue> stack)
        {
            if (index < 0 || index >= _instructions.Count)
            {
                return;
            }

            if (_states[index] is null)
            {
                _states[index] = stack.ToArray();
                Enqueue(index);
                return;
            }

            IlValue[] existing = _states[index]!;
            if (existing.Length != stack.Count)
            {
                // Depth mismatch is reported by the depth verifier.
                return;
            }

            bool changed = false;
            for (int i = 0; i < existing.Length; i++)
            {
                IlValue merged = Merge(existing[i], stack[i]);
                if (!SameValue(merged, existing[i]))
                {
                    existing[i] = merged;
                    changed = true;
                }
            }

            if (changed)
            {
                Enqueue(index);
            }
        }

        private void Enqueue(int index)
        {
            if (!_queued[index])
            {
                _queued[index] = true;
                _queue.Enqueue(index);
            }
        }

        private static bool SameValue(IlValue left, IlValue right) =>
            left.Kind == right.Kind && string.Equals(left.Type?.FullName, right.Type?.FullName, StringComparison.Ordinal);

        private static IlValue Merge(IlValue left, IlValue right)
        {
            if (left.Kind == IlValueKind.Unknown || right.Kind == IlValueKind.Unknown)
            {
                return IlValue.Unknown;
            }

            if (left.Kind != right.Kind)
            {
                return IlValue.Unknown;
            }

            switch (left.Kind)
            {
                case IlValueKind.Int32:
                case IlValueKind.Int64:
                case IlValueKind.NativeInt:
                case IlValueKind.Float32:
                case IlValueKind.Float64:
                    return left;

                case IlValueKind.ObjectRef:
                    if (left.Type is null)
                    {
                        return right;
                    }

                    if (right.Type is null)
                    {
                        return left;
                    }

                    return string.Equals(left.Type.FullName, right.Type.FullName, StringComparison.Ordinal) ? left : IlValue.Unknown;

                case IlValueKind.ValueType:
                    if (left.Type is null || right.Type is null)
                    {
                        return IlValue.Unknown;
                    }

                    return string.Equals(left.Type.FullName, right.Type.FullName, StringComparison.Ordinal) ? left : IlValue.Unknown;

                case IlValueKind.ByRef:
                    if (left.Type is null || right.Type is null)
                    {
                        return IlValue.Unknown;
                    }

                    return string.Equals(left.Type.FullName, right.Type.FullName, StringComparison.Ordinal) ? left : IlValue.Unknown;

                default:
                    return IlValue.Unknown;
            }
        }

        private void Process(int index)
        {
            var stack = new List<IlValue>(_states[index]!);
            Instruction instruction = _instructions[index];
            OpCode opCode = instruction.OpCode;
            Code code = opCode.Code;
            Flow flow = Flow.FallThrough;

            switch (code)
            {
                case Code.Nop:
                case Code.Break:
                case Code.Constrained:
                case Code.Readonly:
                case Code.Tail:
                case Code.Volatile:
                case Code.Unaligned:
                case Code.No:
                    break;

                case Code.Ldarg_0:
                case Code.Ldarg_1:
                case Code.Ldarg_2:
                case Code.Ldarg_3:
                    PushArgument(stack, code - Code.Ldarg_0);
                    break;

                case Code.Ldarg:
                case Code.Ldarg_S:
                    if (instruction.Operand is ParameterDefinition argDef)
                    {
                        PushArgumentDefinition(stack, argDef);
                    }
                    else
                    {
                        Fallback(opCode, stack);
                    }

                    break;

                case Code.Ldarga:
                case Code.Ldarga_S:
                    if (instruction.Operand is ParameterDefinition argAddr)
                    {
                        stack.Add(new IlValue(IlValueKind.ByRef, ArgumentType(argAddr)));
                    }
                    else
                    {
                        Fallback(opCode, stack);
                    }

                    break;

                case Code.Starg:
                case Code.Starg_S:
                    if (instruction.Operand is ParameterDefinition argStore && TryPop(stack, out IlValue storedArg))
                    {
                        CheckAssignable(storedArg, FromType(ArgumentType(argStore)), $"store into argument '{argStore.Name}'", index, instruction);
                    }

                    break;

                case Code.Ldloc_0:
                case Code.Ldloc_1:
                case Code.Ldloc_2:
                case Code.Ldloc_3:
                    if ((code - Code.Ldloc_0) < _body.Variables.Count)
                    {
                        stack.Add(FromType(_body.Variables[code - Code.Ldloc_0].VariableType));
                    }
                    else
                    {
                        stack.Add(IlValue.Unknown);
                    }

                    break;

                case Code.Stloc_0:
                case Code.Stloc_1:
                case Code.Stloc_2:
                case Code.Stloc_3:
                    if ((code - Code.Stloc_0) < _body.Variables.Count && TryPop(stack, out IlValue storedMacro))
                    {
                        VariableDefinition macroVariable = _body.Variables[code - Code.Stloc_0];
                        CheckAssignable(storedMacro, FromType(macroVariable.VariableType), $"store into local V_{macroVariable.Index}", index, instruction);
                    }

                    break;

                case Code.Ldloc:
                case Code.Ldloc_S:
                    if (instruction.Operand is VariableDefinition localLoad)
                    {
                        stack.Add(FromType(localLoad.VariableType));
                    }
                    else
                    {
                        Fallback(opCode, stack);
                    }

                    break;

                case Code.Ldloca:
                case Code.Ldloca_S:
                    if (instruction.Operand is VariableDefinition localAddr)
                    {
                        stack.Add(new IlValue(IlValueKind.ByRef, localAddr.VariableType));
                    }
                    else
                    {
                        Fallback(opCode, stack);
                    }

                    break;

                case Code.Stloc:
                case Code.Stloc_S:
                    if (instruction.Operand is VariableDefinition localStore && TryPop(stack, out IlValue storedLocal))
                    {
                        CheckAssignable(storedLocal, FromType(localStore.VariableType), $"store into local V_{localStore.Index}", index, instruction);
                    }

                    break;

                case Code.Ldc_I4:
                case Code.Ldc_I4_S:
                case Code.Ldc_I4_M1:
                case Code.Ldc_I4_0:
                case Code.Ldc_I4_1:
                case Code.Ldc_I4_2:
                case Code.Ldc_I4_3:
                case Code.Ldc_I4_4:
                case Code.Ldc_I4_5:
                case Code.Ldc_I4_6:
                case Code.Ldc_I4_7:
                case Code.Ldc_I4_8:
                    stack.Add(IlValue.Int32);
                    break;

                case Code.Ldc_I8:
                    stack.Add(new IlValue(IlValueKind.Int64));
                    break;

                case Code.Ldc_R4:
                    stack.Add(new IlValue(IlValueKind.Float32));
                    break;

                case Code.Ldc_R8:
                    stack.Add(new IlValue(IlValueKind.Float64));
                    break;

                case Code.Ldnull:
                    stack.Add(new IlValue(IlValueKind.ObjectRef, null));
                    break;

                case Code.Ldstr:
                    stack.Add(new IlValue(IlValueKind.ObjectRef, _method.Module.TypeSystem.String));
                    break;

                case Code.Dup:
                    if (TryPop(stack, out IlValue dup))
                    {
                        stack.Add(dup);
                        stack.Add(dup);
                    }

                    break;

                case Code.Pop:
                    TryPop(stack, out _);
                    break;

                case Code.Add:
                case Code.Sub:
                case Code.Mul:
                case Code.Div:
                case Code.Rem:
                    HandleArithmetic(opCode, stack, index, instruction);
                    break;

                case Code.And:
                case Code.Or:
                case Code.Xor:
                case Code.Shl:
                case Code.Shr:
                case Code.Shr_Un:
                    HandleBitwise(opCode, stack, index, instruction);
                    break;

                case Code.Neg:
                case Code.Not:
                    if (TryPop(stack, out IlValue unary))
                    {
                        if (unary.Kind != IlValueKind.Unknown && !unary.IsNumeric)
                        {
                            AddIssue(index, instruction, $"unary operator '{opCode.Name}' requires a numeric operand, got {Describe(unary)}");
                        }

                        stack.Add(unary);
                    }

                    break;

                case Code.Ceq:
                case Code.Cgt:
                case Code.Cgt_Un:
                case Code.Clt:
                case Code.Clt_Un:
                    if (TryPop(stack, out IlValue cmpRight) && TryPop(stack, out IlValue cmpLeft))
                    {
                        CheckComparable(cmpLeft, cmpRight, opCode.Name, index, instruction);
                    }

                    stack.Add(IlValue.Int32);
                    break;

                case Code.Conv_I1:
                case Code.Conv_I2:
                case Code.Conv_I4:
                case Code.Conv_U1:
                case Code.Conv_U2:
                case Code.Conv_U4:
                case Code.Conv_Ovf_I1:
                case Code.Conv_Ovf_I2:
                case Code.Conv_Ovf_I4:
                case Code.Conv_Ovf_U1:
                case Code.Conv_Ovf_U2:
                case Code.Conv_Ovf_U4:
                case Code.Conv_Ovf_I1_Un:
                case Code.Conv_Ovf_I2_Un:
                case Code.Conv_Ovf_I4_Un:
                case Code.Conv_Ovf_U1_Un:
                case Code.Conv_Ovf_U2_Un:
                case Code.Conv_Ovf_U4_Un:
                    if (TryPop(stack, out _))
                    {
                        stack.Add(IlValue.Int32);
                    }

                    break;

                case Code.Conv_I8:
                case Code.Conv_U8:
                case Code.Conv_Ovf_I8:
                case Code.Conv_Ovf_U8:
                case Code.Conv_Ovf_I8_Un:
                case Code.Conv_Ovf_U8_Un:
                    if (TryPop(stack, out _))
                    {
                        stack.Add(new IlValue(IlValueKind.Int64));
                    }

                    break;

                case Code.Conv_I:
                case Code.Conv_U:
                case Code.Conv_Ovf_I:
                case Code.Conv_Ovf_U:
                case Code.Conv_Ovf_I_Un:
                case Code.Conv_Ovf_U_Un:
                    if (TryPop(stack, out _))
                    {
                        stack.Add(new IlValue(IlValueKind.NativeInt));
                    }

                    break;

                case Code.Conv_R4:
                case Code.Conv_R_Un:
                    if (TryPop(stack, out _))
                    {
                        stack.Add(new IlValue(code == Code.Conv_R4 ? IlValueKind.Float32 : IlValueKind.Float64));
                    }

                    break;

                case Code.Conv_R8:
                    if (TryPop(stack, out _))
                    {
                        stack.Add(new IlValue(IlValueKind.Float64));
                    }

                    break;

                case Code.Box:
                    if (TryPop(stack, out _) && instruction.Operand is TypeReference boxedType)
                    {
                        stack.Add(new IlValue(IlValueKind.ObjectRef, boxedType));
                    }
                    else if (instruction.Operand is null)
                    {
                        stack.Add(new IlValue(IlValueKind.ObjectRef, null));
                    }

                    break;

                case Code.Unbox:
                case Code.Unbox_Any:
                    if (TryPop(stack, out _) && instruction.Operand is TypeReference unboxedType)
                    {
                        stack.Add(FromType(unboxedType));
                    }
                    else
                    {
                        stack.Add(IlValue.Unknown);
                    }

                    break;

                case Code.Isinst:
                case Code.Castclass:
                    if (TryPop(stack, out IlValue castTarget))
                    {
                        if (castTarget.Kind is IlValueKind.ValueType || castTarget.IsNumeric)
                        {
                            AddIssue(index, instruction, $"'{opCode.Name}' requires an object reference (or managed pointer), got {Describe(castTarget)}");
                        }

                        if (instruction.Operand is TypeReference castType)
                        {
                            stack.Add(new IlValue(IlValueKind.ObjectRef, castType));
                        }
                        else
                        {
                            stack.Add(new IlValue(IlValueKind.ObjectRef, null));
                        }
                    }

                    break;

                case Code.Ldfld:
                    if (instruction.Operand is FieldReference loadField)
                    {
                        if (TryPop(stack, out IlValue loadFieldTarget))
                        {
                            CheckFieldTarget(loadFieldTarget, loadField, index, instruction);
                        }

                        stack.Add(FromType(loadField.FieldType));
                    }
                    else
                    {
                        Fallback(opCode, stack);
                    }

                    break;

                case Code.Ldflda:
                    if (instruction.Operand is FieldReference loadFieldAddr)
                    {
                        if (TryPop(stack, out IlValue loadFieldAddrTarget))
                        {
                            CheckFieldTarget(loadFieldAddrTarget, loadFieldAddr, index, instruction);
                        }

                        stack.Add(new IlValue(IlValueKind.ByRef, loadFieldAddr.FieldType));
                    }
                    else
                    {
                        Fallback(opCode, stack);
                    }

                    break;

                case Code.Stfld:
                    if (instruction.Operand is FieldReference storeField)
                    {
                        if (TryPop(stack, out IlValue fieldValue) && TryPop(stack, out IlValue fieldTarget))
                        {
                            CheckFieldTarget(fieldTarget, storeField, index, instruction);
                            CheckAssignable(fieldValue, FromType(storeField.FieldType), $"store into field '{storeField.FullName}'", index, instruction);
                        }
                    }
                    else
                    {
                        Fallback(opCode, stack);
                    }

                    break;

                case Code.Ldsfld:
                    if (instruction.Operand is FieldReference staticField)
                    {
                        stack.Add(FromType(staticField.FieldType));
                    }
                    else
                    {
                        Fallback(opCode, stack);
                    }

                    break;

                case Code.Ldsflda:
                    if (instruction.Operand is FieldReference staticFieldAddr)
                    {
                        stack.Add(new IlValue(IlValueKind.ByRef, staticFieldAddr.FieldType));
                    }
                    else
                    {
                        Fallback(opCode, stack);
                    }

                    break;

                case Code.Stsfld:
                    if (instruction.Operand is FieldReference staticFieldStore && TryPop(stack, out IlValue staticValue))
                    {
                        CheckAssignable(staticValue, FromType(staticFieldStore.FieldType), $"store into static field '{staticFieldStore.FullName}'", index, instruction);
                    }

                    break;

                case Code.Call:
                case Code.Callvirt:
                    if (instruction.Operand is MethodReference callTarget)
                    {
                        HandleCall(stack, callTarget, index, instruction, isNewObj: false);
                    }
                    else
                    {
                        Fallback(opCode, stack);
                    }

                    break;

                case Code.Newobj:
                    if (instruction.Operand is MethodReference ctor)
                    {
                        HandleCall(stack, ctor, index, instruction, isNewObj: true);
                    }
                    else
                    {
                        Fallback(opCode, stack);
                    }

                    break;

                case Code.Calli:
                    if (instruction.Operand is CallSite callSite)
                    {
                        if (TryPop(stack, out _))
                        {
                            for (int p = callSite.Parameters.Count - 1; p >= 0; p--)
                            {
                                if (TryPop(stack, out IlValue calliArg))
                                {
                                    CheckAssignable(calliArg, FromType(callSite.Parameters[p].ParameterType), $"argument {p + 1} of calli", index, instruction);
                                }
                            }

                            if (callSite.HasThis && TryPop(stack, out _))
                            {
                                // this of calli is unchecked (function pointer signature is dynamic).
                            }

                            if (callSite.ReturnType.MetadataType != MetadataType.Void)
                            {
                                stack.Add(FromType(callSite.ReturnType));
                            }
                        }
                    }
                    else
                    {
                        Fallback(opCode, stack);
                    }

                    break;

                case Code.Ldftn:
                    stack.Add(new IlValue(IlValueKind.NativeInt));
                    break;

                case Code.Ldvirtftn:
                    if (TryPop(stack, out _))
                    {
                        stack.Add(new IlValue(IlValueKind.NativeInt));
                    }

                    break;

                case Code.Newarr:
                    if (TryPop(stack, out _))
                    {
                        stack.Add(new IlValue(IlValueKind.ObjectRef, null));
                    }

                    break;

                case Code.Ldlen:
                    if (TryPop(stack, out _))
                    {
                        stack.Add(new IlValue(IlValueKind.NativeInt));
                    }

                    break;

                case Code.Ldelema:
                    if (TryPop(stack, out _) && TryPop(stack, out _))
                    {
                        TypeReference? elementType = instruction.Operand as TypeReference;
                        stack.Add(new IlValue(IlValueKind.ByRef, elementType));
                    }

                    break;

                case Code.Ldelem_I1:
                case Code.Ldelem_I2:
                case Code.Ldelem_I4:
                case Code.Ldelem_U1:
                case Code.Ldelem_U2:
                case Code.Ldelem_U4:
                    if (TryPop(stack, out _) && TryPop(stack, out _))
                    {
                        stack.Add(IlValue.Int32);
                    }

                    break;

                case Code.Ldelem_I8:
                    if (TryPop(stack, out _) && TryPop(stack, out _))
                    {
                        stack.Add(new IlValue(IlValueKind.Int64));
                    }

                    break;

                case Code.Ldelem_I:
                    if (TryPop(stack, out _) && TryPop(stack, out _))
                    {
                        stack.Add(new IlValue(IlValueKind.NativeInt));
                    }

                    break;

                case Code.Ldelem_R4:
                    if (TryPop(stack, out _) && TryPop(stack, out _))
                    {
                        stack.Add(new IlValue(IlValueKind.Float32));
                    }

                    break;

                case Code.Ldelem_R8:
                    if (TryPop(stack, out _) && TryPop(stack, out _))
                    {
                        stack.Add(new IlValue(IlValueKind.Float64));
                    }

                    break;

                case Code.Ldelem_Ref:
                    if (TryPop(stack, out _) && TryPop(stack, out _))
                    {
                        stack.Add(new IlValue(IlValueKind.ObjectRef, null));
                    }

                    break;

                case Code.Ldelem_Any:
                    if (TryPop(stack, out _) && TryPop(stack, out _))
                    {
                        stack.Add(instruction.Operand is TypeReference ldelemType ? FromType(ldelemType) : IlValue.Unknown);
                    }

                    break;

                case Code.Stelem_I:
                case Code.Stelem_I1:
                case Code.Stelem_I2:
                case Code.Stelem_I4:
                case Code.Stelem_I8:
                case Code.Stelem_R4:
                case Code.Stelem_R8:
                case Code.Stelem_Ref:
                case Code.Stelem_Any:
                    TryPop(stack, out _);
                    TryPop(stack, out _);
                    TryPop(stack, out _);
                    break;

                case Code.Ldobj:
                    if (TryPop(stack, out _))
                    {
                        stack.Add(instruction.Operand is TypeReference ldobjType ? FromType(ldobjType) : IlValue.Unknown);
                    }

                    break;

                case Code.Stobj:
                    TryPop(stack, out _);
                    TryPop(stack, out _);
                    break;

                case Code.Initobj:
                    TryPop(stack, out _);
                    break;

                case Code.Cpobj:
                case Code.Cpblk:
                    TryPop(stack, out _);
                    TryPop(stack, out _);
                    TryPop(stack, out _);
                    break;

                case Code.Ldind_I1:
                case Code.Ldind_U1:
                case Code.Ldind_I2:
                case Code.Ldind_U2:
                case Code.Ldind_I4:
                case Code.Ldind_U4:
                    if (TryPop(stack, out _))
                    {
                        stack.Add(IlValue.Int32);
                    }

                    break;

                case Code.Ldind_I8:
                    if (TryPop(stack, out _))
                    {
                        stack.Add(new IlValue(IlValueKind.Int64));
                    }

                    break;

                case Code.Ldind_I:
                    if (TryPop(stack, out _))
                    {
                        stack.Add(new IlValue(IlValueKind.NativeInt));
                    }

                    break;

                case Code.Ldind_R4:
                    if (TryPop(stack, out _))
                    {
                        stack.Add(new IlValue(IlValueKind.Float32));
                    }

                    break;

                case Code.Ldind_R8:
                    if (TryPop(stack, out _))
                    {
                        stack.Add(new IlValue(IlValueKind.Float64));
                    }

                    break;

                case Code.Ldind_Ref:
                    if (TryPop(stack, out _))
                    {
                        stack.Add(new IlValue(IlValueKind.ObjectRef, null));
                    }

                    break;

                case Code.Stind_I1:
                case Code.Stind_I2:
                case Code.Stind_I4:
                case Code.Stind_I8:
                case Code.Stind_R4:
                case Code.Stind_R8:
                case Code.Stind_I:
                case Code.Stind_Ref:
                    TryPop(stack, out _);
                    TryPop(stack, out _);
                    break;

                case Code.Ret:
                    if (_method.ReturnType.MetadataType == MetadataType.Void)
                    {
                        if (stack.Count > 0)
                        {
                            AddIssue(index, instruction, $"void method returns with {stack.Count} value(s) left on the evaluation stack");
                        }
                    }
                    else if (TryPop(stack, out IlValue returnValue))
                    {
                        CheckAssignable(returnValue, FromType(_method.ReturnType), "return value", index, instruction);
                        if (stack.Count > 0)
                        {
                            AddIssue(index, instruction, $"method returns with {stack.Count} extra value(s) left on the evaluation stack");
                        }
                    }

                    flow = Flow.End;
                    break;

                case Code.Throw:
                    TryPop(stack, out _);
                    flow = Flow.End;
                    break;

                case Code.Rethrow:
                case Code.Endfinally:
                    flow = Flow.End;
                    break;

                case Code.Endfilter:
                    TryPop(stack, out _);
                    flow = Flow.End;
                    break;

                case Code.Jmp:
                    flow = Flow.End;
                    break;

                case Code.Leave:
                case Code.Leave_S:
                    flow = Flow.Leave;
                    stack.Clear();
                    break;

                case Code.Br:
                case Code.Br_S:
                    flow = Flow.Branch;
                    break;

                case Code.Brtrue:
                case Code.Brtrue_S:
                case Code.Brfalse:
                case Code.Brfalse_S:
                    if (TryPop(stack, out IlValue condition))
                    {
                        if (condition.Kind is IlValueKind.Float32 or IlValueKind.Float64 or IlValueKind.ValueType)
                        {
                            AddIssue(index, instruction, $"'{opCode.Name}' requires int32 or an object reference, got {Describe(condition)}");
                        }
                    }

                    flow = Flow.ConditionalBranch;
                    break;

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
                    if (TryPop(stack, out IlValue branchRight) && TryPop(stack, out IlValue branchLeft))
                    {
                        CheckComparable(branchLeft, branchRight, opCode.Name, index, instruction);
                    }

                    flow = Flow.ConditionalBranch;
                    break;

                case Code.Switch:
                    TryPop(stack, out _);
                    flow = Flow.Switch;
                    break;

                default:
                    Fallback(opCode, stack);
                    break;
            }

            switch (flow)
            {
                case Flow.FallThrough:
                    if (index + 1 < _instructions.Count)
                    {
                        Seed(index + 1, stack);
                    }

                    break;

                case Flow.Branch:
                case Flow.ConditionalBranch:
                    if (instruction.Operand is Instruction branchTarget && _indexOf.TryGetValue(branchTarget, out int targetIndex))
                    {
                        Seed(targetIndex, stack);
                    }

                    if (flow == Flow.ConditionalBranch && index + 1 < _instructions.Count)
                    {
                        Seed(index + 1, stack);
                    }

                    break;

                case Flow.Switch:
                    if (instruction.Operand is Instruction[] switchTargets)
                    {
                        foreach (Instruction switchTarget in switchTargets)
                        {
                            if (switchTarget is not null && _indexOf.TryGetValue(switchTarget, out int switchIndex))
                            {
                                Seed(switchIndex, stack);
                            }
                        }
                    }

                    if (index + 1 < _instructions.Count)
                    {
                        Seed(index + 1, stack);
                    }

                    break;

                case Flow.Leave:
                    if (instruction.Operand is Instruction leaveTarget && _indexOf.TryGetValue(leaveTarget, out int leaveIndex))
                    {
                        Seed(leaveIndex, []);
                    }

                    break;

                case Flow.End:
                    break;
            }
        }

        private void HandleArithmetic(OpCode opCode, List<IlValue> stack, int index, Instruction instruction)
        {
            if (!TryPop(stack, out IlValue right) || !TryPop(stack, out IlValue left))
            {
                return;
            }

            if (left.Kind == IlValueKind.ByRef || right.Kind == IlValueKind.ByRef)
            {
                if (opCode.Code is Code.Add or Code.Sub)
                {
                    IlValue pointer = left.Kind == IlValueKind.ByRef ? left : right;
                    IlValue other = left.Kind == IlValueKind.ByRef ? right : left;
                    if (other.Kind is IlValueKind.Int32 or IlValueKind.NativeInt or IlValueKind.Unknown)
                    {
                        stack.Add(pointer);
                        return;
                    }

                    AddIssue(index, instruction, $"'{opCode.Name}' with a managed pointer requires an integer offset, got {Describe(other)}");
                    stack.Add(IlValue.Unknown);
                    return;
                }

                AddIssue(index, instruction, $"'{opCode.Name}' requires numeric operands, got {Describe(left)} and {Describe(right)}");
                stack.Add(IlValue.Unknown);
                return;
            }

            if (left.Kind == IlValueKind.Unknown || right.Kind == IlValueKind.Unknown)
            {
                stack.Add(IlValue.Unknown);
                return;
            }

            if (!left.IsNumeric || !right.IsNumeric)
            {
                AddIssue(index, instruction, $"'{opCode.Name}' requires numeric operands, got {Describe(left)} and {Describe(right)}");
                stack.Add(IlValue.Unknown);
                return;
            }

            if (left.Kind == right.Kind)
            {
                stack.Add(left);
                return;
            }

            if (left.IsInteger && right.IsInteger)
            {
                AddIssue(index, instruction, $"'{opCode.Name}' operand width mismatch: left is {Describe(left)}, right is {Describe(right)}");
                stack.Add(IlValue.Unknown);
                return;
            }

            IlValue floating = left.IsFloat ? left : right;
            IlValue integer = left.IsInteger ? left : right;
            if (!floating.IsFloat || !integer.IsInteger)
            {
                AddIssue(index, instruction, $"'{opCode.Name}' operand type mismatch: left is {Describe(left)}, right is {Describe(right)}");
                stack.Add(IlValue.Unknown);
                return;
            }

            IlValueKind resultKind = floating.Kind == IlValueKind.Float64 || integer.Kind == IlValueKind.Float64
                ? IlValueKind.Float64
                : IlValueKind.Float32;
            AddIssue(
                index,
                instruction,
                $"'{opCode.Name}' mixes integer and floating-point operands: left is {Describe(left)}, right is {Describe(right)}",
                canRepairNumeric: true,
                left.Kind,
                right.Kind);
            stack.Add(new IlValue(resultKind));
        }

        private void HandleBitwise(OpCode opCode, List<IlValue> stack, int index, Instruction instruction)
        {
            if (!TryPop(stack, out IlValue right) || !TryPop(stack, out IlValue left))
            {
                return;
            }

            if (left.Kind == IlValueKind.Unknown || right.Kind == IlValueKind.Unknown)
            {
                stack.Add(IlValue.Unknown);
                return;
            }

            if (!left.IsInteger || !right.IsInteger)
            {
                AddIssue(index, instruction, $"'{opCode.Name}' requires integer operands, got {Describe(left)} and {Describe(right)}");
                stack.Add(IlValue.Unknown);
                return;
            }

            if (left.Kind != right.Kind)
            {
                int narrow = left.Kind == IlValueKind.Int32 ? 1 : right.Kind == IlValueKind.Int32 ? 2 : 0;
                if (narrow == 0 || left.Kind == IlValueKind.Int64 || right.Kind == IlValueKind.Int64)
                {
                    AddIssue(index, instruction, $"'{opCode.Name}' operand width mismatch: left is {Describe(left)}, right is {Describe(right)}");
                    stack.Add(IlValue.Unknown);
                    return;
                }
            }

            stack.Add(left);
        }

        private void CheckComparable(IlValue left, IlValue right, string operation, int index, Instruction instruction)
        {
            if (left.Kind == IlValueKind.Unknown || right.Kind == IlValueKind.Unknown)
            {
                return;
            }

            if (left.Kind == right.Kind)
            {
                return;
            }

            if (left.IsInteger && right.IsInteger)
            {
                return;
            }

            if (left.IsReferenceLike && right.IsReferenceLike)
            {
                return;
            }

            if (left.IsReferenceLike || right.IsReferenceLike)
            {
                AddIssue(index, instruction, $"'{operation}' compares an object reference with a non-reference: left is {Describe(left)}, right is {Describe(right)}");
                return;
            }

            if (left.IsNumeric && right.IsNumeric)
            {
                AddIssue(index, instruction, $"'{operation}' compares mismatched numeric operand types: left is {Describe(left)}, right is {Describe(right)}");
                return;
            }

            if ((left.Kind == IlValueKind.ObjectRef && right.Kind == IlValueKind.ValueType)
                || (right.Kind == IlValueKind.ObjectRef && left.Kind == IlValueKind.ValueType))
            {
                AddIssue(index, instruction, $"'{operation}' compares an object reference with a value type: left is {Describe(left)}, right is {Describe(right)}");
            }
        }

        private void HandleCall(List<IlValue> stack, MethodReference target, int index, Instruction instruction, bool isNewObj)
        {
            int parameterCount = target.Parameters.Count;
            int required = parameterCount + (!isNewObj && target.HasThis ? 1 : 0);
            if (stack.Count < required)
            {
                // Depth mismatch is reported by the depth verifier.
                return;
            }

            var actualValues = new IlValue[parameterCount];
            for (int p = parameterCount - 1; p >= 0; p--)
            {
                actualValues[p] = Pop(stack);
            }

            IlValue[] formalValues = new IlValue[parameterCount];
            var repairable = new List<int>();
            for (int p = 0; p < parameterCount; p++)
            {
                formalValues[p] = FromType(target.Parameters[p].ParameterType);
                if (IsAssignable(actualValues[p], formalValues[p]))
                {
                    continue;
                }

                if (IsConvertibleNumericPair(actualValues[p].Kind, formalValues[p].Kind))
                {
                    repairable.Add(p);
                }
                else
                {
                    CheckAssignable(actualValues[p], formalValues[p], $"argument {p + 1} of '{(isNewObj ? ".ctor" : target.Name)}' on '{target.DeclaringType.FullName}'", index, instruction);
                }
            }

            if (repairable.Count > 0)
            {
                IlValueKind[] argumentKinds = actualValues.Select(value => value.Kind).ToArray();
                IlValueKind[] parameterKinds = formalValues.Select(value => value.Kind).ToArray();
                foreach (int p in repairable)
                {
                    AddIssue(
                        index,
                        instruction,
                        $"argument {p + 1} of '{(isNewObj ? ".ctor" : target.Name)}' on '{target.DeclaringType.FullName}' has an incompatible numeric type: expected {Describe(formalValues[p])}, got {Describe(actualValues[p])}",
                        canRepairCallArgument: true,
                        argumentIndex: p,
                        argumentKinds: argumentKinds,
                        parameterKinds: parameterKinds);
                }
            }

            if (!isNewObj && target.HasThis)
            {
                IlValue actualThis = Pop(stack);
                if (!HasConstrainedPrefix(index))
                {
                    IlValue formalThis = ThisFormal(target);
                    if (!IsThisAssignable(actualThis, formalThis))
                    {
                        AddIssue(
                            index,
                            instruction,
                            $"instance call to '{target.FullName}' has an incompatible 'this': expected {Describe(formalThis)}, got {Describe(actualThis)}");
                    }
                }
            }

            if (isNewObj)
            {
                stack.Add(FromType(target.DeclaringType));
            }
            else if (target.ReturnType.MetadataType != MetadataType.Void)
            {
                stack.Add(FromType(target.ReturnType));
            }
        }

        private bool HasConstrainedPrefix(int index)
        {
            for (int i = index - 1; i >= 0; i--)
            {
                Code code = _instructions[i].OpCode.Code;
                if (code == Code.Constrained)
                {
                    return true;
                }

                if (code is not (Code.Readonly or Code.Tail or Code.Volatile or Code.Unaligned or Code.No))
                {
                    return false;
                }
            }

            return false;
        }

        private IlValue ThisFormal(MethodReference target)
        {
            TypeReference declaring = target.DeclaringType;
            if (declaring is GenericParameter)
            {
                return IlValue.Unknown;
            }

            return IsValueType(declaring)
                ? new IlValue(IlValueKind.ByRef, declaring)
                : new IlValue(IlValueKind.ObjectRef, declaring);
        }

        private bool IsThisAssignable(IlValue actual, IlValue formal)
        {
            if (formal.Kind == IlValueKind.ByRef && formal.Type is not null
                && actual.Kind == IlValueKind.ValueType && actual.Type is not null
                && string.Equals(actual.Type.FullName, formal.Type.FullName, StringComparison.Ordinal))
            {
                // Some compilers/transpilers pass a struct value where the CLR accepts the address; be lenient.
                return true;
            }

            return IsAssignable(actual, formal);
        }

        private void CheckFieldTarget(IlValue target, FieldReference field, int index, Instruction instruction)
        {
            if (target.Kind == IlValueKind.Unknown)
            {
                return;
            }

            if (target.Kind is IlValueKind.ObjectRef or IlValueKind.ByRef)
            {
                return;
            }

            if (target.Kind == IlValueKind.ValueType && target.Type is not null && IsValueType(field.DeclaringType))
            {
                return;
            }

            AddIssue(index, instruction, $"field '{field.Name}' access has an incompatible object/address type: got {Describe(target)}");
        }

        private void CheckAssignable(IlValue actual, IlValue formal, string context, int index, Instruction instruction)
        {
            if (IsAssignable(actual, formal))
            {
                return;
            }

            AddIssue(index, instruction, $"{context}: expected {Describe(formal)}, got {Describe(actual)}");
        }

        private bool IsAssignable(IlValue actual, IlValue formal)
        {
            if (actual.Kind == IlValueKind.Unknown || formal.Kind == IlValueKind.Unknown)
            {
                return true;
            }

            if (formal.Kind == IlValueKind.ByRef)
            {
                if (actual.Kind != IlValueKind.ByRef)
                {
                    return false;
                }

                if (formal.Type is null || actual.Type is null)
                {
                    return true;
                }

                return IsTypeAssignable(actual.Type, formal.Type);
            }

            if (actual.Kind == IlValueKind.ByRef)
            {
                // A managed pointer is not implicitly an object reference or value.
                return false;
            }

            if (formal.Kind == IlValueKind.ObjectRef)
            {
                if (actual.Kind != IlValueKind.ObjectRef)
                {
                    return false;
                }

                if (formal.Type is null || actual.Type is null)
                {
                    return true;
                }

                return IsTypeAssignable(actual.Type, formal.Type);
            }

            if (formal.Kind is IlValueKind.Int32 or IlValueKind.Int64 or IlValueKind.NativeInt or IlValueKind.Float32 or IlValueKind.Float64)
            {
                if (actual.Kind == formal.Kind)
                {
                    return true;
                }

                // int32/native int interchangeability is accepted by the runtime in several opcodes.
                return (formal.Kind == IlValueKind.Int32 && actual.Kind == IlValueKind.NativeInt)
                    || (formal.Kind == IlValueKind.NativeInt && actual.Kind == IlValueKind.Int32);
            }

            if (formal.Kind == IlValueKind.ValueType)
            {
                if (actual.Kind != IlValueKind.ValueType)
                {
                    return false;
                }

                if (formal.Type is null || actual.Type is null)
                {
                    return true;
                }

                return IsTypeAssignable(actual.Type, formal.Type);
            }

            return true;
        }

        private static bool IsConvertibleNumericPair(IlValueKind actual, IlValueKind formal)
        {
            bool actualFloat = actual is IlValueKind.Float32 or IlValueKind.Float64;
            bool actualInt = actual is IlValueKind.Int32 or IlValueKind.Int64 or IlValueKind.NativeInt;
            bool formalFloat = formal is IlValueKind.Float32 or IlValueKind.Float64;
            bool formalInt = formal is IlValueKind.Int32 or IlValueKind.Int64 or IlValueKind.NativeInt;
            return (actualFloat && formalInt) || (actualInt && formalFloat);
        }

        private bool IsTypeAssignable(TypeReference actualType, TypeReference formalType)
        {
            actualType = Unwrap(actualType);
            formalType = Unwrap(formalType);
            if (actualType is GenericParameter || formalType is GenericParameter)
            {
                return true;
            }

            if (string.Equals(actualType.FullName, formalType.FullName, StringComparison.Ordinal))
            {
                return true;
            }

            if (formalType.FullName is "System.Object" or "System.ValueType" or "System.Enum")
            {
                return true;
            }

            // Generic definitions/instances and generic-nested types need signature substitution;
            // stay conservative and accept them (only definite non-generic mismatches are errors).
            if (actualType.FullName.Contains('`') || formalType.FullName.Contains('`')
                || actualType.FullName.Contains('<') || formalType.FullName.Contains('<'))
            {
                return true;
            }

            if (actualType is ArrayType actualArray)
            {
                if (formalType is ArrayType formalArray)
                {
                    if (actualArray.Rank != formalArray.Rank)
                    {
                        return false;
                    }

                    return IsTypeAssignable(actualArray.ElementType, formalArray.ElementType);
                }

                return formalType.FullName is "System.Array" or "System.Object" or "System.ICloneable" or "System.Collections.IEnumerable" or "System.Collections.ICollection" or "System.Collections.IList" or "System.Collections.IStructuralComparable" or "System.Collections.IStructuralEquatable";
            }

            if (formalType is ArrayType)
            {
                return false;
            }

            try
            {
                TypeDefinition? actualDef = actualType.Resolve();
                TypeDefinition? formalDef = formalType.Resolve();
                if (actualDef is null || formalDef is null)
                {
                    return true;
                }

                if (string.Equals(actualDef.FullName, formalDef.FullName, StringComparison.Ordinal))
                {
                    return true;
                }

                if (formalDef.IsInterface)
                {
                    return ImplementsInterface(actualDef, formalDef, new HashSet<string>(StringComparer.Ordinal), 0);
                }

                for (TypeDefinition? current = actualDef; current is not null; current = SafeResolve(current.BaseType))
                {
                    if (string.Equals(current.FullName, formalDef.FullName, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }

                return false;
            }
            catch (Exception)
            {
                // Resolution failure: cannot prove invalid, stay conservative.
                return true;
            }
        }

        private static bool ImplementsInterface(TypeDefinition actual, TypeDefinition formalInterface, HashSet<string> visited, int depth)
        {
            if (depth > 32)
            {
                return true;
            }

            if (actual.IsInterface && string.Equals(actual.FullName, formalInterface.FullName, StringComparison.Ordinal))
            {
                return true;
            }

            List<TypeDefinition> interfaces = [];
            try
            {
                foreach (InterfaceImplementation implementation in actual.Interfaces)
                {
                    TypeDefinition? resolved = SafeResolve(implementation.InterfaceType);
                    if (resolved is not null)
                    {
                        interfaces.Add(resolved);
                    }
                }
            }
            catch (Exception)
            {
                return true;
            }

            foreach (TypeDefinition iface in interfaces)
            {
                if (string.Equals(iface.FullName, formalInterface.FullName, StringComparison.Ordinal))
                {
                    return true;
                }

                if (visited.Add(iface.FullName) && ImplementsInterface(iface, formalInterface, visited, depth + 1))
                {
                    return true;
                }
            }

            TypeDefinition? baseType = SafeResolve(actual.BaseType);
            if (baseType is not null && !string.Equals(baseType.FullName, actual.FullName, StringComparison.Ordinal))
            {
                return ImplementsInterface(baseType, formalInterface, visited, depth + 1);
            }

            return false;
        }

        private static TypeDefinition? SafeResolve(TypeReference? type)
        {
            if (type is null)
            {
                return null;
            }

            try
            {
                return type.Resolve();
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static TypeReference Unwrap(TypeReference type)
        {
            while (type is TypeSpecification specification)
            {
                if (type is ByReferenceType or PointerType or ArrayType or GenericInstanceType or FunctionPointerType)
                {
                    return type;
                }

                if (specification.ElementType is null)
                {
                    return type;
                }

                type = specification.ElementType;
            }

            return type;
        }

        private void PushArgument(List<IlValue> stack, int argumentIndex)
        {
            if (_method.HasThis)
            {
                if (argumentIndex == 0)
                {
                    stack.Add(ThisValue());
                    return;
                }

                argumentIndex--;
            }

            if (argumentIndex >= 0 && argumentIndex < _method.Parameters.Count)
            {
                stack.Add(FromType(_method.Parameters[argumentIndex].ParameterType));
            }
            else
            {
                stack.Add(IlValue.Unknown);
            }
        }

        private void PushArgumentDefinition(List<IlValue> stack, ParameterDefinition parameter)
        {
            if (IsThisParameter(parameter))
            {
                stack.Add(ThisValue());
                return;
            }

            stack.Add(FromType(parameter.ParameterType));
        }

        private IlValue ThisValue()
        {
            TypeReference declaring = _method.DeclaringType;
            if (declaring is GenericParameter)
            {
                return IlValue.Unknown;
            }

            return IsValueType(declaring)
                ? new IlValue(IlValueKind.ByRef, declaring)
                : new IlValue(IlValueKind.ObjectRef, declaring);
        }

        private TypeReference ArgumentType(ParameterDefinition parameter) =>
            IsThisParameter(parameter) ? _method.DeclaringType : parameter.ParameterType;

        private bool IsThisParameter(ParameterDefinition parameter) =>
            _method.HasThis && (parameter == _method.Body.ThisParameter || parameter.Index < 0);

        private IlValue FromType(TypeReference? type)
        {
            if (type is null)
            {
                return IlValue.Unknown;
            }

            if (type is ByReferenceType byRef)
            {
                return new IlValue(IlValueKind.ByRef, byRef.ElementType);
            }

            if (type is PointerType or FunctionPointerType)
            {
                return new IlValue(IlValueKind.NativeInt);
            }

            if (type is GenericParameter)
            {
                return IlValue.Unknown;
            }

            if (type is ArrayType)
            {
                return new IlValue(IlValueKind.ObjectRef, type);
            }

            if (type is OptionalModifierType or RequiredModifierType or PinnedType or SentinelType)
            {
                type = Unwrap(type);
            }

            if (type is GenericInstanceType genericInstance)
            {
                bool valueType = IsValueType(genericInstance.ElementType);
                return valueType
                    ? new IlValue(IlValueKind.ValueType, type)
                    : new IlValue(IlValueKind.ObjectRef, type);
            }

            if (type is ArrayType)
            {
                return new IlValue(IlValueKind.ObjectRef, type);
            }

            MetadataType metadataType = type.MetadataType;
            switch (metadataType)
            {
                case MetadataType.Boolean:
                case MetadataType.Char:
                case MetadataType.SByte:
                case MetadataType.Byte:
                case MetadataType.Int16:
                case MetadataType.UInt16:
                case MetadataType.Int32:
                case MetadataType.UInt32:
                    return IlValue.Int32;

                case MetadataType.Int64:
                case MetadataType.UInt64:
                    return new IlValue(IlValueKind.Int64);

                case MetadataType.IntPtr:
                case MetadataType.UIntPtr:
                    return new IlValue(IlValueKind.NativeInt);

                case MetadataType.Single:
                    return new IlValue(IlValueKind.Float32);

                case MetadataType.Double:
                    return new IlValue(IlValueKind.Float64);

                case MetadataType.String:
                case MetadataType.Object:
                    return new IlValue(IlValueKind.ObjectRef, type);

                case MetadataType.Void:
                    return IlValue.Unknown;
            }

            string fullName = type.FullName;
            switch (fullName)
            {
                case "System.Boolean":
                case "System.Char":
                case "System.SByte":
                case "System.Byte":
                case "System.Int16":
                case "System.UInt16":
                case "System.Int32":
                case "System.UInt32":
                    return IlValue.Int32;

                case "System.Int64":
                case "System.UInt64":
                    return new IlValue(IlValueKind.Int64);

                case "System.IntPtr":
                case "System.UIntPtr":
                    return new IlValue(IlValueKind.NativeInt);

                case "System.Single":
                    return new IlValue(IlValueKind.Float32);

                case "System.Double":
                    return new IlValue(IlValueKind.Float64);

                case "System.String":
                case "System.Object":
                    return new IlValue(IlValueKind.ObjectRef, type);
            }

            if (type is TypeDefinition definition)
            {
                if (definition.IsEnum)
                {
                    return EnumValue(definition);
                }

                return definition.IsValueType
                    ? new IlValue(IlValueKind.ValueType, type)
                    : new IlValue(IlValueKind.ObjectRef, type);
            }

            if (!IsValueType(type))
            {
                return new IlValue(IlValueKind.ObjectRef, type);
            }

            try
            {
                TypeDefinition? resolved = type.Resolve();
                if (resolved is not null)
                {
                    if (resolved.IsEnum)
                    {
                        return EnumValue(resolved);
                    }

                    return new IlValue(IlValueKind.ValueType, type);
                }
            }
            catch (Exception)
            {
                // Unresolvable value type: could be an enum, so stay compatible with anything.
                return IlValue.Unknown;
            }

            return IlValue.Unknown;
        }

        private IlValue EnumValue(TypeDefinition definition)
        {
            if (_typeCache.TryGetValue("enum:" + definition.FullName, out IlValue cached))
            {
                return cached;
            }

            IlValue result = IlValue.Int32;
            FieldDefinition? underlying = definition.Fields.FirstOrDefault(field => field.IsSpecialName && field.Name == "value__");
            if (underlying is not null)
            {
                result = underlying.FieldType.MetadataType switch
                {
                    MetadataType.Int64 or MetadataType.UInt64 => new IlValue(IlValueKind.Int64),
                    MetadataType.IntPtr or MetadataType.UIntPtr => new IlValue(IlValueKind.NativeInt),
                    _ => IlValue.Int32,
                };
            }

            _typeCache["enum:" + definition.FullName] = result;
            return result;
        }

        private bool IsValueType(TypeReference type)
        {
            if (type is GenericParameter)
            {
                return false;
            }

            if (type is TypeDefinition definition)
            {
                return definition.IsValueType;
            }

            string key = type.FullName;
            if (_valueTypeCache.TryGetValue(key, out bool cached))
            {
                return cached;
            }

            bool result;
            switch (type.MetadataType)
            {
                case MetadataType.Boolean:
                case MetadataType.Char:
                case MetadataType.SByte:
                case MetadataType.Byte:
                case MetadataType.Int16:
                case MetadataType.UInt16:
                case MetadataType.Int32:
                case MetadataType.UInt32:
                case MetadataType.Int64:
                case MetadataType.UInt64:
                case MetadataType.Single:
                case MetadataType.Double:
                case MetadataType.IntPtr:
                case MetadataType.UIntPtr:
                    result = true;
                    break;

                case MetadataType.String:
                case MetadataType.Object:
                case MetadataType.Class:
                case MetadataType.Array:
                    result = false;
                    break;

                default:
                    try
                    {
                        TypeDefinition? resolved = type.Resolve();
                        result = resolved?.IsValueType ?? (type.MetadataType == MetadataType.ValueType);
                    }
                    catch (Exception)
                    {
                        result = type.MetadataType == MetadataType.ValueType;
                    }

                    break;
            }

            _valueTypeCache[key] = result;
            return result;
        }

        private static bool TryPop(List<IlValue> stack, out IlValue value)
        {
            if (stack.Count == 0)
            {
                value = IlValue.Unknown;
                return false;
            }

            value = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            return true;
        }

        private static IlValue Pop(List<IlValue> stack)
        {
            IlValue value = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            return value;
        }

        private void Fallback(OpCode opCode, List<IlValue> stack)
        {
            int pop = GetFixedPop(opCode.StackBehaviourPop);
            int push = GetFixedPush(opCode.StackBehaviourPush);
            if (pop < 0 || push < 0)
            {
                return;
            }

            for (int i = 0; i < pop && stack.Count > 0; i++)
            {
                stack.RemoveAt(stack.Count - 1);
            }

            for (int i = 0; i < push; i++)
            {
                stack.Add(opCode.StackBehaviourPush switch
                {
                    StackBehaviour.Pushr4 => new IlValue(IlValueKind.Float32),
                    StackBehaviour.Pushr8 => new IlValue(IlValueKind.Float64),
                    StackBehaviour.Pushref => new IlValue(IlValueKind.ObjectRef, null),
                    _ => IlValue.Unknown,
                });
            }
        }

        private void AddIssue(
            int index,
            Instruction instruction,
            string detail,
            bool canRepairNumeric = false,
            IlValueKind leftKind = IlValueKind.Unknown,
            IlValueKind rightKind = IlValueKind.Unknown,
            bool canRepairCallArgument = false,
            int argumentIndex = 0,
            IlValueKind[]? argumentKinds = null,
            IlValueKind[]? parameterKinds = null)
        {
            _issues.Add(new IlTypeIssue
            {
                Index = index,
                Instruction = instruction,
                Message = $"#{index} '{IlFormatting.FormatInstruction(instruction)}': {detail}",
                CanRepairNumeric = canRepairNumeric,
                LeftKind = leftKind,
                RightKind = rightKind,
                CanRepairCallArgument = canRepairCallArgument,
                ArgumentIndex = argumentIndex,
                ArgumentKinds = argumentKinds,
                ParameterKinds = parameterKinds,
            });
        }

        private static string Describe(IlValue value) => value.Kind switch
        {
            IlValueKind.Unknown => "unknown",
            IlValueKind.Int32 => "int32",
            IlValueKind.Int64 => "int64",
            IlValueKind.NativeInt => "native int",
            IlValueKind.Float32 => "float32",
            IlValueKind.Float64 => "float64",
            IlValueKind.ObjectRef => value.Type is null ? "object reference" : value.Type.FullName,
            IlValueKind.ValueType => value.Type?.FullName ?? "value type",
            IlValueKind.ByRef => value.Type is null ? "byref" : value.Type.FullName + "&",
            _ => value.Kind.ToString(),
        };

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

}
