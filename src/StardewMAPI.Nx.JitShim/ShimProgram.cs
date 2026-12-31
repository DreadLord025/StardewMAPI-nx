using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.ExceptionServices;

namespace StardewMAPI.Nx.JitShim;

internal enum Op
{
    None, Nop, Ret,
    Ldarg0, Ldarg1, Ldarg2, Ldarg3, LdargS, Ldarg, LdargaS, Ldarga, StargS, Starg,
    Ldloc0, Ldloc1, Ldloc2, Ldloc3, LdlocS, Ldloc, LdlocaS, Ldloca, Stloc0, Stloc1, Stloc2, Stloc3, StlocS, Stloc,
    Ldnull, LdcI4M1, LdcI40, LdcI41, LdcI42, LdcI43, LdcI44, LdcI45, LdcI46, LdcI47, LdcI48, LdcI4S, LdcI4, LdcI8, LdcR4, LdcR8, Ldstr,
    Dup, Pop,
    Ldfld, Ldflda, Stfld, Ldsfld, Ldsflda, Stsfld,
    Call, Callvirt, Newobj,
    Box, UnboxAny, Unbox, Castclass, Isinst, Ldtoken,
    ConvI1, ConvI2, ConvI4, ConvI8, ConvU1, ConvU2, ConvU4, ConvU8, ConvR4, ConvR8,
    Add, Sub, Mul, Div, Rem, And, Or, Xor, Shl, Shr, ShrUn, Neg, Not,
    Ceq, Cgt, Clt, CgtUn, CltUn,
    Br, Brtrue, Brfalse, Beq, BneUn, Bge, BgeUn, Bgt, BgtUn, Ble, BleUn, Blt, BltUn, Switch,
    Ldlen, Newarr, LdelemRef, LdelemI4, LdelemI8, LdelemR4, LdelemR8, LdelemU1, LdelemU2, LdelemI1, LdelemI2, Ldelem, Ldelema,
    StelemRef, StelemI4, StelemI8, StelemR4, StelemR8, StelemI1, StelemI2, Stelem, Ldobj, Stobj, Initobj,
    LdindI, LdindI1, LdindI2, LdindI4, LdindI8, LdindR4, LdindR8, LdindRef, LdindU1, LdindU2, LdindU4,
    StindI, StindI1, StindI2, StindI4, StindI8, StindR4, StindR8, StindRef,
    Ldftn, Ldvirtftn, Throw, Rethrow, Leave, Endfinally, Endfilter, Ckfinite, Cpobj, DivUn, RemUn,
}

internal abstract class ShimSlot
{
    internal abstract object? Get();

    internal abstract void Set(object? value);
}

internal sealed class ArgSlot : ShimSlot
{
    private readonly object?[] _args;
    private readonly int _index;

    internal ArgSlot(object?[] args, int index)
    {
        _args = args;
        _index = index;
    }

    internal override object? Get() => _index < _args.Length ? _args[_index] : null;

    internal override void Set(object? value)
    {
        if (_index < _args.Length)
        {
            _args[_index] = value;
        }
    }
}

internal sealed class LocalSlot : ShimSlot
{
    private readonly object?[] _locals;
    private readonly int _index;

    internal LocalSlot(object?[] locals, int index)
    {
        _locals = locals;
        _index = index;
    }

    internal override object? Get() => _locals[_index];

    internal override void Set(object? value) => _locals[_index] = value;
}

internal sealed class FieldSlot : ShimSlot
{
    private readonly object? _target;
    private readonly FieldInfo _field;

    internal FieldSlot(object? target, FieldInfo field)
    {
        _target = target;
        _field = field;
    }

    internal override object? Get() => _field.GetValue(_field.IsStatic ? null : _target);

    internal override void Set(object? value) => _field.SetValue(_field.IsStatic ? null : _target, value);
}

internal sealed class ArraySlot : ShimSlot
{
    private readonly Array _array;
    private readonly int _index;

    internal ArraySlot(Array array, int index)
    {
        _array = array;
        _index = index;
    }

    internal override object? Get() => _array.GetValue(_index);

    internal override void Set(object? value) => _array.SetValue(value, _index);
}

internal sealed class ShimMethodPointer
{
    internal ShimMethodPointer(object? target, MethodInfo method)
    {
        Target = target;
        Method = method;
    }

    internal object? Target { get; }

    internal MethodInfo Method { get; }
}

/// <summary>Recorded IL program executed on a boxed operand stack (AOT-safe: no code generation).</summary>
internal sealed class ShimProgram
{
    private static readonly Dictionary<short, Op> s_ops = BuildOpMap();

    private readonly ShimInstruction[] _instructions;
    private readonly Type[] _parameterTypes;
    private readonly bool[] _parameterByRef;
    private readonly bool _returnsValue;
    private readonly Type _returnType;
    private readonly int _localCount;

    internal ShimProgram(ShimInstruction[] instructions, ShimLocal[] locals, Type returnType, Type[] parameterTypes)
    {
        _instructions = instructions;
        _parameterTypes = parameterTypes;
        _returnType = returnType;
        int localCount = locals.Length;
        foreach (ShimInstruction ins in instructions)
        {
            if (ins.Operand is ShimLocal local)
            {
                if (local.LocalIndex + 1 > localCount)
                {
                    localCount = local.LocalIndex + 1;
                }
            }
            else if (ins.OpCode == OpCodes.Ldloc_S || ins.OpCode == OpCodes.Stloc_S || ins.OpCode == OpCodes.Ldloca_S)
            {
                int index = IndexOf(ins.Operand) + 1;
                if (index > localCount)
                {
                    localCount = index;
                }
            }
        }

        _localCount = localCount;
        _parameterByRef = new bool[parameterTypes.Length];
        for (int i = 0; i < parameterTypes.Length; i++)
        {
            _parameterByRef[i] = parameterTypes[i].IsByRef;
        }

        _returnsValue = returnType != typeof(void);
    }

    internal object? Execute(object?[] args)
    {
        object?[] locals = new object?[_localCount];
        var stack = new List<object?>(16);
        int pc = 0;
        while (true)
        {
            if (pc < 0 || pc >= _instructions.Length)
            {
                return _returnsValue && stack.Count > 0 ? CoerceReturn(stack[^1]) : null;
            }

            ShimInstruction instruction = _instructions[pc];
            Op op = s_ops.TryGetValue(instruction.OpCode.Value, out Op mapped) ? mapped : Op.None;
            object? operand = instruction.Operand;
            int next = pc + 1;

            switch (op)
            {
                case Op.Nop:
                    break;
                case Op.Ret:
                    return _returnsValue && stack.Count > 0 ? CoerceReturn(stack[^1]) : null;
                case Op.Throw:
                {
                    object? exception = Unwrap(Pop());
                    if (exception is not Exception thrown)
                        throw new InvalidProgramException("JitShim: 'throw' operand is not an Exception.");
                    ExceptionDispatchInfo.Capture(thrown).Throw();
                    return null;
                }
                case Op.Rethrow:
                    throw new NotSupportedException("JitShim: IL opcode 'rethrow' is not interpreted.");
                case Op.Leave:
                    next = instruction.Target;
                    break;
                case Op.Endfinally:
                case Op.Endfilter:
                    return _returnsValue && stack.Count > 0 ? CoerceReturn(stack[^1]) : null;
                case Op.Ckfinite:
                {
                    object? value = Pop();
                    if (value is double d && (double.IsNaN(d) || double.IsInfinity(d)))
                        throw new ArithmeticException("JitShim: ckfinite on a non-finite double.");
                    if (value is float f && (float.IsNaN(f) || float.IsInfinity(f)))
                        throw new ArithmeticException("JitShim: ckfinite on a non-finite float.");
                    Push(value);
                    break;
                }
                case Op.Cpobj:
                {
                    object? source = Pop();
                    ShimSlot destination = PopSlot();
                    destination.Set(Unwrap(source));
                    break;
                }
                case Op.Ldftn:
                    Push(new ShimMethodPointer(null, (MethodInfo)operand!));
                    break;
                case Op.Ldvirtftn:
                {
                    object? target = Unwrap(Pop());
                    Push(new ShimMethodPointer(target, (MethodInfo)operand!));
                    break;
                }
                case Op.Ldarg0: Push(ArgValue(0)); break;
                case Op.Ldarg1: Push(ArgValue(1)); break;
                case Op.Ldarg2: Push(ArgValue(2)); break;
                case Op.Ldarg3: Push(ArgValue(3)); break;
                case Op.LdargS:
                case Op.Ldarg: Push(ArgValue(IndexOf(operand))); break;
                case Op.LdargaS:
                case Op.Ldarga: Push(new ArgSlot(args, IndexOf(operand))); break;
                case Op.StargS:
                case Op.Starg:
                {
                    int index = IndexOf(operand);
                    object? value = Pop();
                    if (index < args.Length)
                    {
                        args[index] = value is ShimSlot slot ? slot.Get() : value;
                    }

                    break;
                }
                case Op.Ldloc0: Push(locals[0]); break;
                case Op.Ldloc1: Push(locals[1]); break;
                case Op.Ldloc2: Push(locals[2]); break;
                case Op.Ldloc3: Push(locals[3]); break;
                case Op.LdlocS:
                case Op.Ldloc: Push(locals[LocalIndexOf(operand)]); break;
                case Op.LdlocaS:
                case Op.Ldloca: Push(new LocalSlot(locals, LocalIndexOf(operand))); break;
                case Op.Stloc0: locals[0] = Pop(); break;
                case Op.Stloc1: locals[1] = Pop(); break;
                case Op.Stloc2: locals[2] = Pop(); break;
                case Op.Stloc3: locals[3] = Pop(); break;
                case Op.StlocS:
                case Op.Stloc: locals[LocalIndexOf(operand)] = Pop(); break;
                case Op.Ldnull: Push(null); break;
                case Op.LdcI4M1: Push(-1); break;
                case Op.LdcI40: Push(0); break;
                case Op.LdcI41: Push(1); break;
                case Op.LdcI42: Push(2); break;
                case Op.LdcI43: Push(3); break;
                case Op.LdcI44: Push(4); break;
                case Op.LdcI45: Push(5); break;
                case Op.LdcI46: Push(6); break;
                case Op.LdcI47: Push(7); break;
                case Op.LdcI48: Push(8); break;
                case Op.LdcI4S:
                case Op.LdcI4: Push(Convert.ToInt32(operand, CultureInfo.InvariantCulture)); break;
                case Op.LdcI8: Push(Convert.ToInt64(operand, CultureInfo.InvariantCulture)); break;
                case Op.LdcR4: Push(Convert.ToSingle(operand, CultureInfo.InvariantCulture)); break;
                case Op.LdcR8: Push(Convert.ToDouble(operand, CultureInfo.InvariantCulture)); break;
                case Op.Ldstr: Push(operand); break;
                case Op.Dup: Push(Peek()); break;
                case Op.Pop: Pop(); break;
                case Op.Ldfld:
                {
                    object? receiver = Unwrap(Pop());
                    var field = (FieldInfo)operand!;
                    if (receiver is null && !field.IsStatic)
                    {
                        throw new NullReferenceException($"Null reference reading field '{field.DeclaringType?.FullName}.{field.Name}'.");
                    }

                    Push(field.GetValue(field.IsStatic ? null : receiver));
                    break;
                }
                case Op.Ldflda:
                {
                    object? receiver = Unwrap(Pop());
                    var field = (FieldInfo)operand!;
                    Push(new FieldSlot(field.IsStatic ? null : receiver, field));
                    break;
                }
                case Op.Stfld:
                {
                    object? value = Pop();
                    object? receiver = Pop();
                    var field = (FieldInfo)operand!;
                    if (receiver is ShimSlot slot)
                    {
                        object? target = field.IsStatic ? null : slot.Get();
                        if (target is null && !field.IsStatic)
                        {
                            throw new NullReferenceException($"Null reference writing field '{field.DeclaringType?.FullName}.{field.Name}'.");
                        }

                        field.SetValue(target, value);
                        slot.Set(target);
                    }
                    else
                    {
                        if (receiver is null && !field.IsStatic)
                        {
                            throw new NullReferenceException($"Null reference writing field '{field.DeclaringType?.FullName}.{field.Name}'.");
                        }

                        field.SetValue(field.IsStatic ? null : receiver, value);
                    }

                    break;
                }
                case Op.Ldsfld: Push(((FieldInfo)operand!).GetValue(null)); break;
                case Op.Ldsflda: Push(new FieldSlot(null, (FieldInfo)operand!)); break;
                case Op.Stsfld: ((FieldInfo)operand!).SetValue(null, Pop()); break;
                case Op.Call:
                case Op.Callvirt:
                {
                    var method = (MethodInfo)operand!;
                    int count = method.GetParameters().Length;
                    object?[] callArgs = PopArguments(count, out List<(ShimSlot Slot, int Index)>? writebacks);
                    object? target = null;
                    ShimSlot? thisSlot = null;
                    if (!method.IsStatic)
                    {
                        object? rawTarget = Pop();
                        if (rawTarget is ShimSlot slot)
                        {
                            thisSlot = slot;
                            target = slot.Get();
                        }
                        else
                        {
                            target = rawTarget;
                        }
                    }

                    object? result = InvokeMethod(method, target, callArgs);
                    ApplyWritebacks(writebacks, callArgs);
                    if (thisSlot is not null && target is ValueType)
                    {
                        thisSlot.Set(target);
                    }

                    if (method.ReturnType != typeof(void))
                    {
                        Push(result);
                    }

                    break;
                }
                case Op.Newobj:
                {
                    var ctor = (ConstructorInfo)operand!;
                    int count = ctor.GetParameters().Length;
                    object?[] callArgs = PopArguments(count, out List<(ShimSlot Slot, int Index)>? writebacks);
                    if (typeof(MulticastDelegate).IsAssignableFrom(ctor.DeclaringType) && count == 2 && callArgs[1] is ShimMethodPointer pointer)
                    {
                        object? delegateTarget = pointer.Method.IsStatic ? null : Unwrap(callArgs[0]) ?? pointer.Target;
                        try
                        {
                            Push(pointer.Method.IsStatic
                                ? Delegate.CreateDelegate(ctor.DeclaringType, pointer.Method)
                                : Delegate.CreateDelegate(ctor.DeclaringType, delegateTarget, pointer.Method));
                        }
                        catch (Exception ex) when (ex is ArgumentException or MethodAccessException or InvalidOperationException)
                        {
                            throw new NotSupportedException($"JitShim: cannot create delegate '{ctor.DeclaringType.FullName}' for '{pointer.Method}': {ex.Message}", ex);
                        }

                        break;
                    }

                    object? result = InvokeConstructor(ctor, callArgs);
                    ApplyWritebacks(writebacks, callArgs);
                    Push(result);
                    break;
                }
                case Op.Box:
                    break;
                case Op.UnboxAny:
                    Push(Coerce(Pop(), (Type)operand!));
                    break;
                case Op.Unbox:
                    Push(Pop());
                    break;
                case Op.Castclass:
                {
                    object? value = Pop();
                    Type type = (Type)operand!;
                    if (value is not null && !type.IsInstanceOfType(value))
                    {
                        throw new InvalidCastException($"Unable to cast object of type '{value.GetType().FullName}' to type '{type.FullName}'.");
                    }

                    Push(value);
                    break;
                }
                case Op.Isinst:
                {
                    object? value = Pop();
                    Type type = (Type)operand!;
                    Push(value is not null && type.IsInstanceOfType(value) ? value : null);
                    break;
                }
                case Op.Ldtoken:
                {
                    if (operand is Type type)
                    {
                        Push(type);
                    }
                    else if (operand is MemberInfo member)
                    {
                        Push(member.MetadataToken);
                    }
                    else
                    {
                        Push(operand);
                    }

                    break;
                }
                case Op.ConvI1: Push((sbyte)ConvertToInt64(Pop())); break;
                case Op.ConvI2: Push((short)ConvertToInt64(Pop())); break;
                case Op.ConvI4: Push((int)ConvertToInt64(Pop())); break;
                case Op.ConvI8: Push(ConvertToInt64(Pop())); break;
                case Op.ConvU1: Push((byte)ConvertToInt64(Pop())); break;
                case Op.ConvU2: Push((ushort)ConvertToInt64(Pop())); break;
                case Op.ConvU4: Push((uint)ConvertToInt64(Pop())); break;
                case Op.ConvU8: Push((ulong)ConvertToInt64(Pop())); break;
                case Op.ConvR4: Push((float)ConvertToDouble(Pop())); break;
                case Op.ConvR8: Push(ConvertToDouble(Pop())); break;
                case Op.Add: BinaryAdd(); break;
                case Op.Sub: BinarySub(); break;
                case Op.Mul: BinaryMul(); break;
                case Op.Div: BinaryDiv(unsigned: false); break;
                case Op.Rem: BinaryRem(unsigned: false); break;
                case Op.DivUn: BinaryDiv(unsigned: true); break;
                case Op.RemUn: BinaryRem(unsigned: true); break;
                case Op.And: Bitwise(0); break;
                case Op.Or: Bitwise(1); break;
                case Op.Xor: Bitwise(2); break;
                case Op.Shl: Shift(leftShift: true, unsigned: false); break;
                case Op.Shr: Shift(leftShift: false, unsigned: false); break;
                case Op.ShrUn: Shift(leftShift: false, unsigned: true); break;
                case Op.Neg:
                {
                    object? value = Pop();
                    Push(value switch
                    {
                        double d => -d,
                        float f => -f,
                        long l => unchecked(-l),
                        ulong ul => unchecked(0UL - ul),
                        uint ui => unchecked(0u - ui),
                        _ => unchecked(-(int)ConvertToInt64(value)),
                    });
                    break;
                }
                case Op.Not:
                {
                    object? value = Pop();
                    Push(value switch
                    {
                        long l => ~l,
                        ulong ul => ~ul,
                        uint ui => ~ui,
                        _ => ~unchecked((int)ConvertToInt64(value)),
                    });
                    break;
                }
                case Op.Ceq: Push(AreEqual(Pop(), Pop()) ? 1 : 0); break;
                case Op.Cgt: Push(CompareTop(unsigned: false) > 0 ? 1 : 0); break;
                case Op.Clt: Push(CompareTop(unsigned: false) < 0 ? 1 : 0); break;
                case Op.CgtUn: Push(CompareTop(unsigned: true) > 0 ? 1 : 0); break;
                case Op.CltUn: Push(CompareTop(unsigned: true) < 0 ? 1 : 0); break;
                case Op.Br: next = instruction.Target; break;
                case Op.Brtrue:
                case Op.Brfalse:
                {
                    bool truth = IsTrue(Pop());
                    if (op == Op.Brtrue ? truth : !truth)
                    {
                        next = instruction.Target;
                    }

                    break;
                }
                case Op.Beq: if (AreEqual(Pop(), Pop())) next = instruction.Target; break;
                case Op.BneUn: if (!AreEqual(Pop(), Pop())) next = instruction.Target; break;
                case Op.Bge: if (CompareTop(unsigned: false) >= 0) next = instruction.Target; break;
                case Op.Bgt: if (CompareTop(unsigned: false) > 0) next = instruction.Target; break;
                case Op.Ble: if (CompareTop(unsigned: false) <= 0) next = instruction.Target; break;
                case Op.Blt: if (CompareTop(unsigned: false) < 0) next = instruction.Target; break;
                case Op.BgeUn: if (CompareTop(unsigned: true) >= 0) next = instruction.Target; break;
                case Op.BgtUn: if (CompareTop(unsigned: true) > 0) next = instruction.Target; break;
                case Op.BleUn: if (CompareTop(unsigned: true) <= 0) next = instruction.Target; break;
                case Op.BltUn: if (CompareTop(unsigned: true) < 0) next = instruction.Target; break;
                case Op.Switch:
                {
                    int value = (int)ConvertToInt64(Pop());
                    int[]? targets = instruction.SwitchTargets;
                    if (targets is not null && value >= 0 && value < targets.Length)
                    {
                        next = targets[value];
                    }

                    break;
                }
                case Op.Ldlen: Push(((Array)Pop()!).Length); break;
                case Op.Newarr:
                {
                    int length = (int)ConvertToInt64(Pop());
                    Push(Array.CreateInstance((Type)operand!, length));
                    break;
                }
                case Op.LdelemRef:
                case Op.LdelemI4:
                case Op.LdelemI8:
                case Op.LdelemR4:
                case Op.LdelemR8:
                case Op.LdelemU1:
                case Op.LdelemU2:
                case Op.LdelemI1:
                case Op.LdelemI2:
                case Op.Ldelem:
                {
                    int index = (int)ConvertToInt64(Pop());
                    Array array = (Array)Pop()!;
                    object? value = array.GetValue(index);
                    if (op == Op.Ldelem && operand is Type elementType && value is not null && !elementType.IsInstanceOfType(value))
                    {
                        value = Coerce(value, elementType);
                    }

                    Push(value);
                    break;
                }
                case Op.Ldelema:
                {
                    int index = (int)ConvertToInt64(Pop());
                    Array array = (Array)Pop()!;
                    Push(new ArraySlot(array, index));
                    break;
                }
                case Op.StelemRef:
                case Op.StelemI4:
                case Op.StelemI8:
                case Op.StelemR4:
                case Op.StelemR8:
                case Op.StelemI1:
                case Op.StelemI2:
                case Op.Stelem:
                {
                    object? value = Pop();
                    int index = (int)ConvertToInt64(Pop());
                    Array array = (Array)Pop()!;
                    value = Coerce(value, array.GetType().GetElementType()!);
                    array.SetValue(value, index);
                    break;
                }
                case Op.Ldobj:
                    Push(Unwrap(Pop()));
                    break;
                case Op.Stobj:
                {
                    object? value = Pop();
                    ShimSlot slot = PopSlot();
                    slot.Set(Coerce(value, (Type)operand!));
                    break;
                }
                case Op.Initobj:
                {
                    ShimSlot slot = PopSlot();
                    Type type = (Type)operand!;
                    slot.Set(type.IsValueType ? DefaultValue(type) : null);
                    break;
                }
                case Op.LdindI:
                case Op.LdindI1:
                case Op.LdindI2:
                case Op.LdindI4:
                case Op.LdindI8:
                case Op.LdindR4:
                case Op.LdindR8:
                case Op.LdindRef:
                case Op.LdindU1:
                case Op.LdindU2:
                case Op.LdindU4:
                {
                    object? value = Unwrap(Pop());
                    Push(op switch
                    {
                        Op.LdindI1 => (sbyte)ConvertToInt64(value),
                        Op.LdindU1 => (byte)ConvertToInt64(value),
                        Op.LdindI2 => (short)ConvertToInt64(value),
                        Op.LdindU2 => (ushort)ConvertToInt64(value),
                        Op.LdindI4 => (int)ConvertToInt64(value),
                        Op.LdindU4 => (uint)ConvertToInt64(value),
                        Op.LdindI8 => ConvertToInt64(value),
                        Op.LdindR4 => (float)ConvertToDouble(value),
                        Op.LdindR8 => ConvertToDouble(value),
                        _ => value,
                    });
                    break;
                }
                case Op.StindI:
                case Op.StindI1:
                case Op.StindI2:
                case Op.StindI4:
                case Op.StindI8:
                case Op.StindR4:
                case Op.StindR8:
                case Op.StindRef:
                {
                    object? value = Pop();
                    ShimSlot slot = PopSlot();
                    slot.Set(op switch
                    {
                        Op.StindI1 => (sbyte)ConvertToInt64(value),
                        Op.StindI2 => (short)ConvertToInt64(value),
                        Op.StindI4 => (int)ConvertToInt64(value),
                        Op.StindI8 => ConvertToInt64(value),
                        Op.StindR4 => (float)ConvertToDouble(value),
                        Op.StindR8 => ConvertToDouble(value),
                        _ => value,
                    });
                    break;
                }
                default:
                    throw new NotSupportedException($"JitShim: IL opcode '{instruction.OpCode.Name}' is not interpreted.");
            }

            pc = next;
        }


        object? ArgValue(int index)
        {
            if (index < 0 || index >= _parameterTypes.Length)
            {
                return null;
            }

            if (_parameterByRef[index])
            {
                return new ArgSlot(args, index);
            }

            return index < args.Length ? args[index] : null;
        }

        void Push(object? value) => stack.Add(value);

        object? Pop()
        {
            if (stack.Count == 0)
            {
                throw new InvalidOperationException("JitShim interpreter stack underflow.");
            }

            object? value = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            return value;
        }

        object? Peek() => stack.Count > 0 ? stack[^1] : throw new InvalidOperationException("JitShim interpreter stack underflow.");

        ShimSlot PopSlot()
        {
            object? value = Pop();
            return value as ShimSlot ?? throw new InvalidOperationException("JitShim: expected a managed pointer operand.");
        }

        object?[] PopArguments(int count, out List<(ShimSlot Slot, int Index)>? writebacks)
        {
            if (count == 0)
            {
                writebacks = null;
                return Array.Empty<object?>();
            }

            var values = new object?[count];
            writebacks = null;
            for (int i = count - 1; i >= 0; i--)
            {
                object? value = Pop();
                if (value is ShimSlot slot)
                {
                    writebacks ??= [];
                    writebacks.Add((slot, i));
                    values[i] = slot.Get();
                }
                else
                {
                    values[i] = value;
                }
            }

            return values;
        }

        object? Unwrap(object? value) => value is ShimSlot slot ? slot.Get() : value;

        int CompareTop(bool unsigned)
        {
            object? b = Pop();
            object? a = Pop();
            return CompareValues(a, b, unsigned);
        }

        int LocalIndexOf(object? operand)
        {
            if (operand is ShimLocal local)
            {
                return local.LocalIndex;
            }

            return IndexOf(operand);
        }

        void ApplyWritebacks(List<(ShimSlot Slot, int Index)>? writebacks, object?[] callArgs)
        {
            if (writebacks is null)
            {
                return;
            }

            foreach ((ShimSlot slot, int index) in writebacks)
            {
                slot.Set(callArgs[index]);
            }
        }

        object? BinaryCombine(
            Func<double, double, double> fd,
            Func<float, float, float> ff,
            Func<long, long, long> fl,
            Func<ulong, ulong, ulong> ful,
            Func<uint, uint, uint> fu,
            Func<int, int, int> fi,
            bool allowStringConcat)
        {
            object? b = Pop();
            object? a = Pop();
            if (allowStringConcat && (a is string || b is string))
            {
                Push(string.Concat(a, b));
                return null;
            }

            if (a is double || b is double)
                return fd(ConvertToDouble(a), ConvertToDouble(b));
            if (a is float || b is float)
                return ff((float)ConvertToDouble(a), (float)ConvertToDouble(b));
            if (a is ulong || b is ulong)
                return ful(ToUInt64Bits(a), ToUInt64Bits(b));
            if (a is long || b is long)
                return fl(ConvertToInt64(a), ConvertToInt64(b));
            if (a is uint || b is uint)
                return fu(unchecked((uint)ConvertToInt64(a)), unchecked((uint)ConvertToInt64(b)));
            return fi(unchecked((int)ConvertToInt64(a)), unchecked((int)ConvertToInt64(b)));
        }

        void BinaryAdd() => Push(BinaryCombine(
            static (x, y) => x + y,
            static (x, y) => x + y,
            static (x, y) => unchecked(x + y),
            static (x, y) => unchecked(x + y),
            static (x, y) => unchecked(x + y),
            static (x, y) => unchecked(x + y),
            allowStringConcat: true));

        void BinarySub() => Push(BinaryCombine(
            static (x, y) => x - y,
            static (x, y) => x - y,
            static (x, y) => unchecked(x - y),
            static (x, y) => unchecked(x - y),
            static (x, y) => unchecked(x - y),
            static (x, y) => unchecked(x - y),
            allowStringConcat: false));

        void BinaryMul() => Push(BinaryCombine(
            static (x, y) => x * y,
            static (x, y) => x * y,
            static (x, y) => unchecked(x * y),
            static (x, y) => unchecked(x * y),
            static (x, y) => unchecked(x * y),
            static (x, y) => unchecked(x * y),
            allowStringConcat: false));

        void BinaryDiv(bool unsigned) => Push(BinaryCombine(
            static (x, y) => x / y,
            static (x, y) => x / y,
            (x, y) => unsigned ? unchecked((long)((ulong)x / (ulong)y)) : x / y,
            static (x, y) => x / y,
            static (x, y) => x / y,
            (x, y) => unsigned ? unchecked((int)((uint)x / (uint)y)) : x / y,
            allowStringConcat: false));

        void BinaryRem(bool unsigned) => Push(BinaryCombine(
            static (x, y) => x % y,
            static (x, y) => x % y,
            (x, y) => unsigned ? unchecked((long)((ulong)x % (ulong)y)) : x % y,
            static (x, y) => x % y,
            static (x, y) => x % y,
            (x, y) => unsigned ? unchecked((int)((uint)x % (uint)y)) : x % y,
            allowStringConcat: false));

        void Bitwise(int kind)
        {
            object? b = Pop();
            object? a = Pop();
            if (a is ulong || b is ulong)
            {
                ulong x = ToUInt64Bits(a);
                ulong y = ToUInt64Bits(b);
                Push(kind switch { 0 => x & y, 1 => x | y, _ => x ^ y });
                return;
            }

            if (a is long || b is long)
            {
                long x = ConvertToInt64(a);
                long y = ConvertToInt64(b);
                Push(kind switch { 0 => x & y, 1 => x | y, _ => x ^ y });
                return;
            }

            if (a is uint || b is uint)
            {
                uint x = unchecked((uint)ConvertToInt64(a));
                uint y = unchecked((uint)ConvertToInt64(b));
                Push(kind switch { 0 => x & y, 1 => x | y, _ => x ^ y });
                return;
            }

            int ix = unchecked((int)ConvertToInt64(a));
            int iy = unchecked((int)ConvertToInt64(b));
            Push(kind switch { 0 => ix & iy, 1 => ix | iy, _ => ix ^ iy });
        }

        void Shift(bool leftShift, bool unsigned)
        {
            object? b = Pop();
            object? a = Pop();
            int count = unchecked((int)ConvertToInt64(b));
            if (a is ulong)
            {
                ulong x = ToUInt64Bits(a);
                int c = count & 0x3f;
                Push(leftShift ? x << c : x >> c);
                return;
            }

            if (a is long)
            {
                long x = ConvertToInt64(a);
                int c = count & 0x3f;
                Push(leftShift ? x << c : unsigned ? unchecked((long)((ulong)x >> c)) : x >> c);
                return;
            }

            if (a is uint)
            {
                uint x = unchecked((uint)ConvertToInt64(a));
                int c = count & 0x1f;
                Push(leftShift ? x << c : x >> c);
                return;
            }

            int ix = unchecked((int)ConvertToInt64(a));
            int shift = count & 0x1f;
            if (leftShift)
                Push(ix << shift);
            else if (unsigned)
                Push(unchecked((int)((uint)ix >> shift)));
            else
                Push(ix >> shift);
        }
    }

    private static ulong ToUInt64Bits(object? value)
    {
        value = value is ShimSlot slot ? slot.Get() : value;
        return value switch
        {
            null => 0,
            ulong ul => ul,
            long l => unchecked((ulong)l),
            uint ui => ui,
            int i => unchecked((uint)i),
            ushort us => us,
            short s => unchecked((uint)s),
            byte b => b,
            sbyte sb => unchecked((uint)sb),
            char c => c,
            bool bo => bo ? 1UL : 0UL,
            Enum => Convert.ToUInt64(value, CultureInfo.InvariantCulture),
            _ => unchecked((ulong)ConvertToInt64(value)),
        };
    }

    private object? CoerceReturn(object? value)
    {
        if (value is ShimSlot slot)
            value = slot.Get();
        if (value is null)
            return null;
        return Coerce(value, _returnType);
    }

    private static int IndexOf(object? operand)
    {
        if (operand is ShimLocal local)
        {
            return local.LocalIndex;
        }

        if (operand is null)
        {
            return 0;
        }

        if (operand is int i)
        {
            return i;
        }

        return Convert.ToInt32(operand, CultureInfo.InvariantCulture);
    }

    private static bool IsTrue(object? value)
    {
        if (value is null)
        {
            return false;
        }

        if (value is bool b)
        {
            return b;
        }

        if (value is ShimSlot slot)
        {
            return IsTrue(slot.Get());
        }

        // IL brtrue/brfalse test non-null for object references (an empty string is still non-null/true)
        // and non-zero for numeric values/pointers.
        if (value is not (sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal or char))
        {
            return true;
        }

        return value switch
        {
            double d => d != 0 || double.IsNaN(d),
            float f => f != 0 || float.IsNaN(f),
            decimal m => m != 0,
            _ => ConvertToInt64(value) != 0,
        };
    }

    private static bool AreEqual(object? a, object? b)
    {
        a = a is ShimSlot sa ? sa.Get() : a;
        b = b is ShimSlot sb ? sb.Get() : b;
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        if (IsNumeric(a) && IsNumeric(b))
        {
            if (a is double || b is double || a is float || b is float)
            {
                return ConvertToDouble(a) == ConvertToDouble(b);
            }

            return ToDecimalExact(a) == ToDecimalExact(b);
        }

        // IL ceq/beq/bne.un compare object references by identity (never Equals); boxed value types
        // compare by value semantics. Strings and records overriding Equals must still compare by reference.
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        Type typeA = a.GetType();
        if (typeA != b.GetType())
        {
            return false;
        }

        return typeA.IsValueType && !(a is string) && a.Equals(b);
    }

    private static int CompareValues(object? a, object? b, bool unsigned = false)
    {
        a = a is ShimSlot sa ? sa.Get() : a;
        b = b is ShimSlot sb ? sb.Get() : b;
        if (a is null && b is null)
        {
            return 0;
        }

        if (a is null)
        {
            return -1;
        }

        if (b is null)
        {
            return 1;
        }

        if (IsNumeric(a) && IsNumeric(b))
        {
            if (a is double || b is double || a is float || b is float)
            {
                return ConvertToDouble(a).CompareTo(ConvertToDouble(b));
            }

            if (unsigned)
            {
                bool wide = a is long or ulong || b is long or ulong;
                if (wide)
                    return unchecked((ulong)ConvertToInt64(a)).CompareTo(unchecked((ulong)ConvertToInt64(b)));
                return unchecked((uint)ConvertToInt64(a)).CompareTo(unchecked((uint)ConvertToInt64(b)));
            }

            return ToDecimalExact(a).CompareTo(ToDecimalExact(b));
        }

        if (a is IComparable comparable)
        {
            return comparable.CompareTo(b);
        }

        return 0;
    }

    private static decimal ToDecimalExact(object? value)
    {
        value = value is ShimSlot slot ? slot.Get() : value;
        return value switch
        {
            null => 0m,
            decimal m => m,
            double d => (decimal)d,
            float f => (decimal)f,
            _ => Convert.ToDecimal(value, CultureInfo.InvariantCulture),
        };
    }

    private static bool IsNumeric(object? value) => value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal or char;

    private static long ConvertToInt64(object? value)
    {
        value = value is ShimSlot slot ? slot.Get() : value;
        if (value is null)
        {
            return 0;
        }

        return value switch
        {
            long l => l,
            ulong ul => unchecked((long)ul),
            int i => i,
            uint ui => ui,
            short s => s,
            ushort us => us,
            byte b => b,
            sbyte sb => sb,
            bool bo => bo ? 1 : 0,
            char c => c,
            Enum => Convert.ToInt64(Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
            double d => (long)d,
            float f => (long)f,
            decimal m => (long)m,
            _ => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        };
    }

    private static double ConvertToDouble(object? value)
    {
        value = value is ShimSlot slot ? slot.Get() : value;
        if (value is double d)
        {
            return d;
        }

        if (value is float f)
        {
            return f;
        }

        if (value is null)
        {
            return 0;
        }

        if (value is Enum)
        {
            return ConvertToInt64(value);
        }

        return Convert.ToDouble(value, CultureInfo.InvariantCulture);
    }

    private static object? Coerce(object? value, Type target)
    {
        if (value is ShimSlot slot)
        {
            value = slot.Get();
        }

        Type? nullable = Nullable.GetUnderlyingType(target);
        if (nullable is not null)
        {
            if (value is null)
                return null;
            return Coerce(value, nullable);
        }

        if (target == typeof(object) || value is null)
        {
            return value;
        }

        if (target.IsInstanceOfType(value))
        {
            return value;
        }

        if (value.GetType().IsEnum)
        {
            value = Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()), CultureInfo.InvariantCulture);
            if (target.IsInstanceOfType(value))
            {
                return value;
            }
        }

        if (target.IsEnum)
        {
            Type underlying = Enum.GetUnderlyingType(target);
            object numeric = ConvertNumericUnchecked(value, underlying);
            return Enum.ToObject(target, numeric);
        }

        if (target == typeof(bool))
        {
            return IsTrue(value);
        }

        if (IsNumeric(value) && (IsNumericType(target) || target == typeof(char)))
        {
            return ConvertNumericUnchecked(value, target);
        }

        if (target.IsAssignableFrom(value.GetType()))
        {
            return value;
        }

        if (value is IConvertible)
        {
            return Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
        }

        return value;
    }

    private static object ConvertNumericUnchecked(object value, Type target)
    {
        if (target == typeof(double))
            return ConvertToDouble(value);
        if (target == typeof(float))
            return (float)ConvertToDouble(value);
        if (target == typeof(decimal))
            return ToDecimalExact(value);
        if (value is double or float or decimal)
        {
            double d = ConvertToDouble(value);
            if (target == typeof(ulong))
                return d < 0 ? unchecked((ulong)(long)d) : (ulong)d;
            return ConvertIntegralFromLong(unchecked((long)Math.Truncate(d)), target);
        }

        if (target == typeof(ulong))
            return ToUInt64Bits(value);
        if (target == typeof(long))
            return ConvertToInt64(value);
        if (target == typeof(uint))
            return unchecked((uint)ConvertToInt64(value));
        if (target == typeof(int))
            return unchecked((int)ConvertToInt64(value));
        if (target == typeof(ushort))
            return unchecked((ushort)ConvertToInt64(value));
        if (target == typeof(short))
            return unchecked((short)ConvertToInt64(value));
        if (target == typeof(byte))
            return unchecked((byte)ConvertToInt64(value));
        if (target == typeof(sbyte))
            return unchecked((sbyte)ConvertToInt64(value));
        if (target == typeof(char))
            return unchecked((char)ConvertToInt64(value));
        return Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
    }

    private static object ConvertIntegralFromLong(long value, Type target)
    {
        if (target == typeof(ulong))
            return unchecked((ulong)value);
        if (target == typeof(long))
            return value;
        if (target == typeof(uint))
            return unchecked((uint)value);
        if (target == typeof(int))
            return unchecked((int)value);
        if (target == typeof(ushort))
            return unchecked((ushort)value);
        if (target == typeof(short))
            return unchecked((short)value);
        if (target == typeof(byte))
            return unchecked((byte)value);
        if (target == typeof(sbyte))
            return unchecked((sbyte)value);
        if (target == typeof(char))
            return unchecked((char)value);
        return unchecked((int)value);
    }

    private static bool IsNumericType(Type type) =>
        type == typeof(sbyte) || type == typeof(byte) || type == typeof(short) || type == typeof(ushort) ||
        type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong) ||
        type == typeof(float) || type == typeof(double) || type == typeof(decimal);

    private static object? DefaultValue(Type type)
    {
        if (!type.IsValueType)
        {
            return null;
        }

        if (type.IsEnum)
        {
            return Enum.ToObject(type, 0);
        }

        return type.IsPrimitive ? Convert.ChangeType(0, type, CultureInfo.InvariantCulture) : Activator.CreateInstance(type);
    }

    private static object? InvokeMethod(MethodInfo method, object? target, object?[] args)
    {
        if (method.DeclaringType == typeof(Type) && method.Name == nameof(Type.GetTypeFromHandle) && args.Length == 1)
        {
            if (args[0] is Type direct)
            {
                return direct;
            }

            if (args[0] is RuntimeTypeHandle handle)
            {
                return Type.GetTypeFromHandle(handle);
            }
        }

        if (method.ContainsGenericParameters)
        {
            throw new NotSupportedException($"JitShim: cannot invoke open generic method '{method}'.");
        }

        if (!method.IsStatic && target is null && method.DeclaringType is { IsValueType: true })
        {
            throw new NullReferenceException($"Null reference calling '{method.DeclaringType?.FullName}.{method.Name}'.");
        }

        try
        {
            return method.Invoke(method.IsStatic ? null : target, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static object? InvokeConstructor(ConstructorInfo ctor, object?[] args)
    {
        try
        {
            return ctor.Invoke(args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static Dictionary<short, Op> BuildOpMap()
    {
        var map = new Dictionary<short, Op>();
        void Add(OpCode code, Op op) => map[code.Value] = op;

        Add(OpCodes.Nop, Op.Nop);
        Add(OpCodes.Ret, Op.Ret);
        Add(OpCodes.Ldarg_0, Op.Ldarg0);
        Add(OpCodes.Ldarg_1, Op.Ldarg1);
        Add(OpCodes.Ldarg_2, Op.Ldarg2);
        Add(OpCodes.Ldarg_3, Op.Ldarg3);
        Add(OpCodes.Ldarg_S, Op.LdargS);
        Add(OpCodes.Ldarg, Op.Ldarg);
        Add(OpCodes.Ldarga_S, Op.LdargaS);
        Add(OpCodes.Ldarga, Op.Ldarga);
        Add(OpCodes.Starg_S, Op.StargS);
        Add(OpCodes.Starg, Op.Starg);
        Add(OpCodes.Ldloc_0, Op.Ldloc0);
        Add(OpCodes.Ldloc_1, Op.Ldloc1);
        Add(OpCodes.Ldloc_2, Op.Ldloc2);
        Add(OpCodes.Ldloc_3, Op.Ldloc3);
        Add(OpCodes.Ldloc_S, Op.LdlocS);
        Add(OpCodes.Ldloc, Op.Ldloc);
        Add(OpCodes.Ldloca_S, Op.LdlocaS);
        Add(OpCodes.Ldloca, Op.Ldloca);
        Add(OpCodes.Stloc_0, Op.Stloc0);
        Add(OpCodes.Stloc_1, Op.Stloc1);
        Add(OpCodes.Stloc_2, Op.Stloc2);
        Add(OpCodes.Stloc_3, Op.Stloc3);
        Add(OpCodes.Stloc_S, Op.StlocS);
        Add(OpCodes.Stloc, Op.Stloc);
        Add(OpCodes.Ldnull, Op.Ldnull);
        Add(OpCodes.Ldc_I4_M1, Op.LdcI4M1);
        Add(OpCodes.Ldc_I4_0, Op.LdcI40);
        Add(OpCodes.Ldc_I4_1, Op.LdcI41);
        Add(OpCodes.Ldc_I4_2, Op.LdcI42);
        Add(OpCodes.Ldc_I4_3, Op.LdcI43);
        Add(OpCodes.Ldc_I4_4, Op.LdcI44);
        Add(OpCodes.Ldc_I4_5, Op.LdcI45);
        Add(OpCodes.Ldc_I4_6, Op.LdcI46);
        Add(OpCodes.Ldc_I4_7, Op.LdcI47);
        Add(OpCodes.Ldc_I4_8, Op.LdcI48);
        Add(OpCodes.Ldc_I4_S, Op.LdcI4S);
        Add(OpCodes.Ldc_I4, Op.LdcI4);
        Add(OpCodes.Ldc_I8, Op.LdcI8);
        Add(OpCodes.Ldc_R4, Op.LdcR4);
        Add(OpCodes.Ldc_R8, Op.LdcR8);
        Add(OpCodes.Ldstr, Op.Ldstr);
        Add(OpCodes.Dup, Op.Dup);
        Add(OpCodes.Pop, Op.Pop);
        Add(OpCodes.Ldfld, Op.Ldfld);
        Add(OpCodes.Ldflda, Op.Ldflda);
        Add(OpCodes.Stfld, Op.Stfld);
        Add(OpCodes.Ldsfld, Op.Ldsfld);
        Add(OpCodes.Ldsflda, Op.Ldsflda);
        Add(OpCodes.Stsfld, Op.Stsfld);
        Add(OpCodes.Call, Op.Call);
        Add(OpCodes.Callvirt, Op.Callvirt);
        Add(OpCodes.Newobj, Op.Newobj);
        Add(OpCodes.Box, Op.Box);
        Add(OpCodes.Unbox_Any, Op.UnboxAny);
        Add(OpCodes.Unbox, Op.Unbox);
        Add(OpCodes.Castclass, Op.Castclass);
        Add(OpCodes.Isinst, Op.Isinst);
        Add(OpCodes.Ldtoken, Op.Ldtoken);
        Add(OpCodes.Conv_I1, Op.ConvI1);
        Add(OpCodes.Conv_I2, Op.ConvI2);
        Add(OpCodes.Conv_I4, Op.ConvI4);
        Add(OpCodes.Conv_I8, Op.ConvI8);
        Add(OpCodes.Conv_U1, Op.ConvU1);
        Add(OpCodes.Conv_U2, Op.ConvU2);
        Add(OpCodes.Conv_U4, Op.ConvU4);
        Add(OpCodes.Conv_U8, Op.ConvU8);
        Add(OpCodes.Conv_R4, Op.ConvR4);
        Add(OpCodes.Conv_R8, Op.ConvR8);
        Add(OpCodes.Add, Op.Add);
        Add(OpCodes.Sub, Op.Sub);
        Add(OpCodes.Mul, Op.Mul);
        Add(OpCodes.Div, Op.Div);
        Add(OpCodes.Rem, Op.Rem);
        Add(OpCodes.And, Op.And);
        Add(OpCodes.Or, Op.Or);
        Add(OpCodes.Xor, Op.Xor);
        Add(OpCodes.Shl, Op.Shl);
        Add(OpCodes.Shr, Op.Shr);
        Add(OpCodes.Shr_Un, Op.ShrUn);
        Add(OpCodes.Neg, Op.Neg);
        Add(OpCodes.Not, Op.Not);
        Add(OpCodes.Ceq, Op.Ceq);
        Add(OpCodes.Cgt, Op.Cgt);
        Add(OpCodes.Clt, Op.Clt);
        Add(OpCodes.Cgt_Un, Op.CgtUn);
        Add(OpCodes.Clt_Un, Op.CltUn);
        Add(OpCodes.Br, Op.Br);
        Add(OpCodes.Br_S, Op.Br);
        Add(OpCodes.Brtrue, Op.Brtrue);
        Add(OpCodes.Brtrue_S, Op.Brtrue);
        Add(OpCodes.Brfalse, Op.Brfalse);
        Add(OpCodes.Brfalse_S, Op.Brfalse);
        Add(OpCodes.Beq, Op.Beq);
        Add(OpCodes.Beq_S, Op.Beq);
        Add(OpCodes.Bne_Un, Op.BneUn);
        Add(OpCodes.Bne_Un_S, Op.BneUn);
        Add(OpCodes.Bge, Op.Bge);
        Add(OpCodes.Bge_S, Op.Bge);
        Add(OpCodes.Bge_Un, Op.BgeUn);
        Add(OpCodes.Bge_Un_S, Op.BgeUn);
        Add(OpCodes.Bgt, Op.Bgt);
        Add(OpCodes.Bgt_S, Op.Bgt);
        Add(OpCodes.Bgt_Un, Op.BgtUn);
        Add(OpCodes.Bgt_Un_S, Op.BgtUn);
        Add(OpCodes.Ble, Op.Ble);
        Add(OpCodes.Ble_S, Op.Ble);
        Add(OpCodes.Ble_Un, Op.BleUn);
        Add(OpCodes.Ble_Un_S, Op.BleUn);
        Add(OpCodes.Blt, Op.Blt);
        Add(OpCodes.Blt_S, Op.Blt);
        Add(OpCodes.Blt_Un, Op.BltUn);
        Add(OpCodes.Blt_Un_S, Op.BltUn);
        Add(OpCodes.Switch, Op.Switch);
        Add(OpCodes.Ldlen, Op.Ldlen);
        Add(OpCodes.Newarr, Op.Newarr);
        Add(OpCodes.Ldelem_Ref, Op.LdelemRef);
        Add(OpCodes.Ldelem_I4, Op.LdelemI4);
        Add(OpCodes.Ldelem_I8, Op.LdelemI8);
        Add(OpCodes.Ldelem_R4, Op.LdelemR4);
        Add(OpCodes.Ldelem_R8, Op.LdelemR8);
        Add(OpCodes.Ldelem_U1, Op.LdelemU1);
        Add(OpCodes.Ldelem_U2, Op.LdelemU2);
        Add(OpCodes.Ldelem_I1, Op.LdelemI1);
        Add(OpCodes.Ldelem_I2, Op.LdelemI2);
        Add(OpCodes.Ldelem, Op.Ldelem);
        Add(OpCodes.Ldelema, Op.Ldelema);
        Add(OpCodes.Stelem_Ref, Op.StelemRef);
        Add(OpCodes.Stelem_I4, Op.StelemI4);
        Add(OpCodes.Stelem_I8, Op.StelemI8);
        Add(OpCodes.Stelem_R4, Op.StelemR4);
        Add(OpCodes.Stelem_R8, Op.StelemR8);
        Add(OpCodes.Stelem_I1, Op.StelemI1);
        Add(OpCodes.Stelem_I2, Op.StelemI2);
        Add(OpCodes.Stelem, Op.Stelem);
        Add(OpCodes.Ldobj, Op.Ldobj);
        Add(OpCodes.Stobj, Op.Stobj);
        Add(OpCodes.Initobj, Op.Initobj);
        Add(OpCodes.Ldind_I, Op.LdindI);
        Add(OpCodes.Ldind_I1, Op.LdindI1);
        Add(OpCodes.Ldind_I2, Op.LdindI2);
        Add(OpCodes.Ldind_I4, Op.LdindI4);
        Add(OpCodes.Ldind_I8, Op.LdindI8);
        Add(OpCodes.Ldind_R4, Op.LdindR4);
        Add(OpCodes.Ldind_R8, Op.LdindR8);
        Add(OpCodes.Ldind_Ref, Op.LdindRef);
        Add(OpCodes.Ldind_U1, Op.LdindU1);
        Add(OpCodes.Ldind_U2, Op.LdindU2);
        Add(OpCodes.Ldind_U4, Op.LdindU4);
        Add(OpCodes.Stind_I, Op.StindI);
        Add(OpCodes.Stind_I1, Op.StindI1);
        Add(OpCodes.Stind_I2, Op.StindI2);
        Add(OpCodes.Stind_I4, Op.StindI4);
        Add(OpCodes.Stind_I8, Op.StindI8);
        Add(OpCodes.Stind_R4, Op.StindR4);
        Add(OpCodes.Stind_R8, Op.StindR8);
        Add(OpCodes.Stind_Ref, Op.StindRef);
        Add(OpCodes.Ldftn, Op.Ldftn);
        Add(OpCodes.Ldvirtftn, Op.Ldvirtftn);
        Add(OpCodes.Throw, Op.Throw);
        Add(OpCodes.Rethrow, Op.Rethrow);
        Add(OpCodes.Leave, Op.Leave);
        Add(OpCodes.Leave_S, Op.Leave);
        Add(OpCodes.Endfinally, Op.Endfinally);
        Add(OpCodes.Endfilter, Op.Endfilter);
        Add(OpCodes.Ckfinite, Op.Ckfinite);
        Add(OpCodes.Cpobj, Op.Cpobj);
        Add(OpCodes.Div_Un, Op.DivUn);
        Add(OpCodes.Rem_Un, Op.RemUn);
        // Prefix opcodes do not change the boxed-interpreter semantics (type is carried by the boxed value).
        Add(OpCodes.Constrained, Op.Nop);
        Add(OpCodes.Readonly, Op.Nop);
        Add(OpCodes.Volatile, Op.Nop);
        Add(OpCodes.Tailcall, Op.Nop);
        Add(OpCodes.Unaligned, Op.Nop);
        return map;
    }
}
