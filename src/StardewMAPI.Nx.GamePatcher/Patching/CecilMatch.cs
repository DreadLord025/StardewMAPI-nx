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

    /// <summary>Returns <see langword="true"/> when <paramref name="method"/> has a body of <c>ldarg.1; ret</c> (return the first argument unchanged).</summary>
    public static bool IsLdarg1Ret(MethodDefinition method)
    {
        ArgumentNullException.ThrowIfNull(method);
        return method.HasBody
            && method.Body.ExceptionHandlers.Count == 0
            && method.Body.Instructions.Count == 2
            && method.Body.Instructions[0].OpCode.Code == Code.Ldarg_1
            && method.Body.Instructions[1].OpCode.Code == Code.Ret;
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="method"/> has a body of <c>ldarg.2; ldnull; stind.ref; ldc.i4.0; ret</c> (set the second argument to null and return false).</summary>
    public static bool IsFalseNullOutRet(MethodDefinition method)
    {
        ArgumentNullException.ThrowIfNull(method);
        if (!method.HasBody
            || method.Body.ExceptionHandlers.Count != 0
            || method.Body.Instructions.Count != 5)
        {
            return false;
        }

        Mono.Collections.Generic.Collection<Instruction> instructions = method.Body.Instructions;
        return instructions[0].OpCode.Code == Code.Ldarg_2
            && instructions[1].OpCode.Code == Code.Ldnull
            && instructions[2].OpCode.Code == Code.Stind_Ref
            && instructions[3].OpCode.Code == Code.Ldc_I4_0
            && instructions[4].OpCode.Code == Code.Ret;
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="method"/> has a body of <c>ldc.i4.0; ret</c>.</summary>
    public static bool IsLdcI4ZeroRet(MethodDefinition method)
    {
        ArgumentNullException.ThrowIfNull(method);
        return method.HasBody
            && method.Body.ExceptionHandlers.Count == 0
            && method.Body.Instructions.Count == 2
            && method.Body.Instructions[0].OpCode.Code == Code.Ldc_I4_0
            && method.Body.Instructions[1].OpCode.Code == Code.Ret;
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="type"/> derives (directly or indirectly) from <paramref name="baseTypeFullName"/>.</summary>
    public static bool DerivesFrom(TypeDefinition type, string baseTypeFullName)
    {
        ArgumentNullException.ThrowIfNull(type);
        TypeReference? currentBase = type.BaseType;
        while (currentBase is not null)
        {
            if (currentBase.FullName == baseTypeFullName)
            {
                return true;
            }

            currentBase = TryResolve(currentBase)?.BaseType;
        }

        return false;
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="type"/> implements <paramref name="interfaceFullName"/> directly or through a base type.</summary>
    public static bool ImplementsInterface(TypeDefinition type, string interfaceFullName)
    {
        ArgumentNullException.ThrowIfNull(type);
        TypeDefinition? current = type;
        while (current is not null)
        {
            if (current.BaseType?.FullName == interfaceFullName
                || current.Interfaces.Any(implementation => implementation.InterfaceType.FullName == interfaceFullName))
            {
                return true;
            }

            current = TryResolve(current.BaseType);
        }

        return false;
    }

    /// <summary>Resolves <paramref name="type"/> to a definition, returning <see langword="null"/> when it cannot be resolved.</summary>
    public static TypeDefinition? TryResolve(TypeReference? type)
    {
        if (type is null)
        {
            return null;
        }

        try
        {
            return type.Resolve();
        }
        catch (AssemblyResolutionException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}
