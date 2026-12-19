using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching;

/// <summary>Mutation helpers passed to a pass inside <see cref="GamePatchExecution.CommitEdit"/>.</summary>
public sealed class MethodEditor
{
    internal MethodEditor(MethodDefinition method)
    {
        Method = method;
    }

    /// <summary>Gets the method being edited.</summary>
    public MethodDefinition Method { get; }

    /// <summary>Gets the live instruction collection of <see cref="Method"/>.</summary>
    public IList<Instruction> Instructions => Method.Body.Instructions;

    /// <summary>Replaces the whole method body with a <c>ret</c> instruction.</summary>
    public void ReplaceBodyWithRet() => ReplaceBody(Instruction.Create(OpCodes.Ret));

    /// <summary>Replaces the whole method body, clearing locals and exception handlers.</summary>
    public void ReplaceBody(params Instruction[] instructions) => ReplaceBody((IEnumerable<Instruction>)instructions);

    /// <summary>Replaces the whole method body, clearing locals and exception handlers.</summary>
    public void ReplaceBody(IEnumerable<Instruction> instructions)
    {
        ArgumentNullException.ThrowIfNull(instructions);
        if (!Method.HasBody)
        {
            throw new InvalidOperationException("Cannot replace the body of a method without IL body.");
        }

        List<Instruction> replacement = instructions.ToList();
        if (replacement.Count == 0)
        {
            throw new ArgumentException("A replacement method body must contain at least one instruction.", nameof(instructions));
        }

        MethodBody body = Method.Body;
        body.ExceptionHandlers.Clear();
        body.Variables.Clear();
        body.Instructions.Clear();
        foreach (Instruction instruction in replacement)
        {
            body.Instructions.Add(instruction);
        }

        body.InitLocals = false;
        body.MaxStackSize = 8;
    }

    /// <summary>
    /// Converts a P/Invoke declaration into a managed method with the given body, clearing the native import
    /// (<c>ImplMap</c> row and <c>PInvokeImpl</c> flag) so no native library reference remains on the method.
    /// </summary>
    public void ReplacePInvokeBody(params Instruction[] instructions)
    {
        ArgumentNullException.ThrowIfNull(instructions);
        if (instructions.Length == 0)
        {
            throw new ArgumentException("A replacement method body must contain at least one instruction.", nameof(instructions));
        }

        if (!Method.HasPInvokeInfo)
        {
            throw new InvalidOperationException($"Method '{IlFormatting.MethodDisplayName(Method)}' is not a P/Invoke declaration.");
        }

        // Clear the cached P/Invoke info first, then the PInvokeImpl flag (the order Cecil expects).
        Method.PInvokeInfo = null;
        Method.IsPInvokeImpl = false;
        Method.ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed | MethodImplAttributes.PreserveSig;
        if (!Method.HasBody)
        {
            Method.Body = new MethodBody(Method);
        }

        ReplaceBody(instructions);
    }

    /// <summary>Turns an existing instruction into a <c>nop</c>, keeping its position and branches intact.</summary>
    public void SetNop(Instruction instruction)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        instruction.OpCode = OpCodes.Nop;
        instruction.Operand = null;
    }

    /// <summary>Changes the opcode and operand of an existing instruction in place.</summary>
    public void Set(Instruction instruction, OpCode opCode, object? operand = null)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        instruction.OpCode = opCode;
        instruction.Operand = operand;
    }

    /// <summary>Changes only the operand of an existing instruction.</summary>
    public void SetOperand(Instruction instruction, object? operand)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        instruction.Operand = operand;
    }
}
