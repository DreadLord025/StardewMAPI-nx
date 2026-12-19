using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching;

/// <summary>Pattern helpers for locating game types, methods and instructions by metadata name.</summary>
internal static class CecilMatch
{
    /// <summary>Finds a method on <paramref name="type"/> that satisfies <paramref name="predicate"/>.</summary>
    public static MethodDefinition? FindMethod(TypeDefinition type, string name, Func<MethodDefinition, bool>? predicate = null)
    {
        ArgumentNullException.ThrowIfNull(type);
        foreach (MethodDefinition method in type.Methods)
        {
            if (method.Name == name && (predicate is null || predicate(method)))
            {
                return method;
            }
        }

        return null;
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="method"/> has a body made of a single <c>ret</c>.</summary>
    public static bool IsRetOnly(MethodDefinition method)
    {
        ArgumentNullException.ThrowIfNull(method);
        if (!method.HasBody || method.Body.ExceptionHandlers.Count != 0 || method.Body.Instructions.Count != 1)
        {
            return false;
        }

        return method.Body.Instructions[0].OpCode.Code == Code.Ret;
    }

    /// <summary>Returns <see langword="true"/> when the instruction is a call, callvirt or newobj to <c>declaringType::name</c>.</summary>
    public static bool IsMethodCall(Instruction instruction, string declaringType, string name)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt or Code.Newobj))
        {
            return false;
        }

        return instruction.Operand is MethodReference method
            && method.DeclaringType.FullName == declaringType
            && method.Name == name;
    }

    /// <summary>Returns <see langword="true"/> when the instruction is a static field load of <c>declaringType::fieldName</c>.</summary>
    public static bool IsStaticFieldLoad(Instruction instruction, string declaringType, string fieldName)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        return instruction.OpCode.Code == Code.Ldsfld
            && instruction.Operand is FieldReference field
            && field.DeclaringType.FullName == declaringType
            && field.Name == fieldName;
    }

    /// <summary>Describes an instruction with opcode and operand for diagnostics.</summary>
    public static string Describe(Instruction instruction) => IlFormatting.FormatInstruction(instruction);
}
