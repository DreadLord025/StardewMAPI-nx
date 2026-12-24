using System.Reflection;
using System.Reflection.Emit;

namespace StardewMAPI.Nx.JitShim;

/// <summary>Stand-in for <see cref="System.Reflection.Emit.Label"/> (rewritten by the aot-jit-shim pass).</summary>
public struct ShimLabel
{
    internal int Id;
}

/// <summary>Stand-in for <see cref="System.Reflection.Emit.LocalBuilder"/>.</summary>
public sealed class ShimLocal
{
    internal ShimLocal(Type localType, int index)
    {
        LocalType = localType;
        LocalIndex = index;
    }

    /// <summary>Gets the declared local type.</summary>
    public Type LocalType { get; }

    /// <summary>Gets the local slot index.</summary>
    public int LocalIndex { get; }

    /// <summary>LocalBuilder-compatible alias.</summary>
    public bool IsPinned { get; internal set; }

    /// <inheritdoc />
    public override string ToString() => $"Local {LocalIndex} ({LocalType})";
}

/// <summary>Stand-in for <see cref="System.Reflection.Emit.ParameterBuilder"/> returned by <see cref="ShimDynamicMethod.DefineParameter"/>.</summary>
public sealed class ShimParameter
{
    internal ShimParameter(int position, ParameterAttributes attributes, string? name)
    {
        Position = position;
        Attributes = attributes;
        Name = name;
    }

    /// <summary>Gets the 1-based parameter position.</summary>
    public int Position { get; }

    /// <summary>Gets the parameter attributes.</summary>
    public ParameterAttributes Attributes { get; }

    /// <summary>Gets the parameter name.</summary>
    public string? Name { get; }
}

/// <summary>Recorded instruction.</summary>
internal sealed class ShimInstruction
{
    internal ShimInstruction(OpCode opCode, object? operand)
    {
        OpCode = opCode;
        Operand = operand;
    }

    internal OpCode OpCode { get; }

    internal object? Operand { get; }

    /// <summary>Resolved branch target (instruction index), or -1.</summary>
    internal int Target = -1;

    /// <summary>Resolved switch targets.</summary>
    internal int[]? SwitchTargets;
}

/// <summary>Records opcodes emitted through the ILGenerator API for later interpretation.</summary>
public sealed class ShimILGenerator
{
    private readonly List<ShimInstruction> _instructions = [];
    private readonly Dictionary<int, int> _labelPositions = [];
    private readonly List<ShimLocal> _locals = [];
    private int _nextLabel = 1;

    internal ShimILGenerator()
    {
    }

    internal IReadOnlyList<ShimInstruction> Instructions => _instructions;

    internal IReadOnlyList<ShimLocal> Locals => _locals;

    internal IReadOnlyDictionary<int, int> LabelPositions => _labelPositions;

    /// <summary>Declares a local variable.</summary>
    public ShimLocal DeclareLocal(Type localType)
    {
        ArgumentNullException.ThrowIfNull(localType);
        var local = new ShimLocal(localType, _locals.Count);
        _locals.Add(local);
        return local;
    }

    /// <summary>Declares a local variable.</summary>
    public ShimLocal DeclareLocal(Type localType, bool pinned)
    {
        ShimLocal local = DeclareLocal(localType);
        local.IsPinned = pinned;
        return local;
    }

    /// <summary>Declares a label.</summary>
    public ShimLabel DefineLabel() => new() { Id = _nextLabel++ };

    /// <summary>Marks a label at the current instruction position.</summary>
    public void MarkLabel(ShimLabel loc)
    {
        _labelPositions[loc.Id] = _instructions.Count;
    }

    /// <summary>Records an instruction without operand.</summary>
    public void Emit(OpCode opcode) => Add(opcode, null);

    /// <summary>Records an instruction.</summary>
    public void Emit(OpCode opcode, byte arg) => Add(opcode, (int)arg);

    /// <summary>Records an instruction.</summary>
    public void Emit(OpCode opcode, sbyte arg) => Add(opcode, (int)arg);

    /// <summary>Records an instruction.</summary>
    public void Emit(OpCode opcode, short arg) => Add(opcode, (int)arg);

    /// <summary>Records an instruction.</summary>
    public void Emit(OpCode opcode, int arg) => Add(opcode, arg);

    /// <summary>Records an instruction.</summary>
    public void Emit(OpCode opcode, long arg) => Add(opcode, arg);

    /// <summary>Records an instruction.</summary>
    public void Emit(OpCode opcode, float arg) => Add(opcode, arg);

    /// <summary>Records an instruction.</summary>
    public void Emit(OpCode opcode, double arg) => Add(opcode, arg);

    /// <summary>Records an instruction.</summary>
    public void Emit(OpCode opcode, string? str) => Add(opcode, str);

    /// <summary>Records an instruction.</summary>
    public void Emit(OpCode opcode, Type cls) => Add(opcode, cls);

    /// <summary>Records an instruction.</summary>
    public void Emit(OpCode opcode, FieldInfo field) => Add(opcode, field);

    /// <summary>Records an instruction.</summary>
    public void Emit(OpCode opcode, MethodInfo meth) => Add(opcode, meth);

    /// <summary>Records an instruction.</summary>
    public void Emit(OpCode opcode, ConstructorInfo con) => Add(opcode, con);

    /// <summary>Records an instruction.</summary>
    public void Emit(OpCode opcode, ShimLabel label) => Add(opcode, label);

    /// <summary>Records an instruction.</summary>
    public void Emit(OpCode opcode, ShimLabel[] labels) => Add(opcode, labels);

    /// <summary>Records an instruction.</summary>
    public void Emit(OpCode opcode, ShimLocal local) => Add(opcode, local);

    /// <summary>Records an instruction; SignatureHelper operands are not interpreted.</summary>
    public void Emit(OpCode opcode, SignatureHelper signature) =>
        throw new NotSupportedException("JitShim: ILGenerator.Emit(OpCode, SignatureHelper) is not supported.");

    /// <summary>Captures a snapshot of the emitted program for interpretation.</summary>
    internal ShimProgram BuildProgram(Type returnType, Type[] parameterTypes)
    {
        var instructions = _instructions.ToArray();
        var locals = _locals.ToArray();
        var labelPositions = new Dictionary<int, int>(_labelPositions);
        for (int i = 0; i < instructions.Length; i++)
        {
            ShimInstruction instruction = instructions[i];
            if (instruction.Operand is ShimLabel label)
            {
                instruction.Target = ResolveLabel(labelPositions, label);
            }
            else if (instruction.Operand is ShimLabel[] labels)
            {
                var targets = new int[labels.Length];
                for (int j = 0; j < labels.Length; j++)
                {
                    targets[j] = ResolveLabel(labelPositions, labels[j]);
                }

                instruction.SwitchTargets = targets;
            }
        }

        return new ShimProgram(instructions, locals, returnType, parameterTypes);
    }

    private static int ResolveLabel(Dictionary<int, int> positions, ShimLabel label)
    {
        // A label never marked still resolves to the end of the program (a ret-less fall-through ends the call).
        return positions.TryGetValue(label.Id, out int target) ? target : int.MaxValue;
    }

    private void Add(OpCode opcode, object? operand)
    {
        _instructions.Add(new ShimInstruction(opcode, operand));
    }
}
