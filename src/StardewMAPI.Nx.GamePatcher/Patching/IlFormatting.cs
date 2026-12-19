using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching;

/// <summary>Deterministic formatting helpers for Cecil instructions, methods and body hashes.</summary>
internal static class IlFormatting
{
    private const int DefaultSummaryInstructions = 5;

    /// <summary>Returns a display name of the form <c>DeclaringType::Name(ParameterTypes)</c>.</summary>
    public static string MethodDisplayName(MethodReference method)
    {
        ArgumentNullException.ThrowIfNull(method);
        string parameters = string.Join(", ", method.Parameters.Select(parameter => FormatType(parameter.ParameterType)));
        return $"{FormatType(method.DeclaringType)}::{FormatMethodName(method)}({parameters})";
    }

    /// <summary>Formats a method reference as <c>DeclaringType::Name(ParameterTypes)</c>, including generic arguments.</summary>
    public static string FormatMethod(MethodReference method)
    {
        ArgumentNullException.ThrowIfNull(method);
        string parameters = string.Join(", ", method.Parameters.Select(parameter => FormatType(parameter.ParameterType)));
        return $"{FormatType(method.DeclaringType)}::{FormatMethodName(method)}({parameters})";
    }

    /// <summary>Formats a type reference using its metadata full name.</summary>
    public static string FormatType(TypeReference type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.FullName;
    }

    /// <summary>Formats a single instruction in a stable, offset-free form.</summary>
    /// <param name="instruction">Instruction to format.</param>
    /// <param name="indexByInstruction">Optional map used to render branch targets as instruction indices.</param>
    public static string FormatInstruction(Instruction instruction, IReadOnlyDictionary<Instruction, int>? indexByInstruction = null)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        string opCode = instruction.OpCode.Name;
        return instruction.Operand switch
        {
            null => opCode,
            string text => $"{opCode} \"{text}\"",
            MethodReference method => $"{opCode} {FormatMethod(method)}",
            FieldReference field => $"{opCode} {FormatType(field.DeclaringType)}::{field.Name}",
            TypeReference type => $"{opCode} {FormatType(type)}",
            ParameterDefinition parameter => $"{opCode} {parameter.Name}",
            VariableDefinition variable => $"{opCode} V_{variable.Index}",
            Instruction target => $"{opCode} -> {FormatTarget(target, indexByInstruction)}",
            Instruction[] targets => $"{opCode} -> ({string.Join(", ", targets.Select(target => FormatTarget(target, indexByInstruction)))})",
            sbyte value => $"{opCode} {value.ToString(CultureInfo.InvariantCulture)}",
            byte value => $"{opCode} {value.ToString(CultureInfo.InvariantCulture)}",
            short value => $"{opCode} {value.ToString(CultureInfo.InvariantCulture)}",
            ushort value => $"{opCode} {value.ToString(CultureInfo.InvariantCulture)}",
            int value => $"{opCode} {value.ToString(CultureInfo.InvariantCulture)}",
            uint value => $"{opCode} {value.ToString(CultureInfo.InvariantCulture)}",
            long value => $"{opCode} {value.ToString(CultureInfo.InvariantCulture)}",
            ulong value => $"{opCode} {value.ToString(CultureInfo.InvariantCulture)}",
            float value => $"{opCode} {value.ToString("R", CultureInfo.InvariantCulture)}",
            double value => $"{opCode} {value.ToString("R", CultureInfo.InvariantCulture)}",
            _ => $"{opCode} {Convert.ToString(instruction.Operand, CultureInfo.InvariantCulture)}",
        };
    }

    /// <summary>Formats every instruction of a method body, resolving branch targets to instruction indices.</summary>
    public static IReadOnlyList<string> FormatBody(MethodDefinition method)
    {
        ArgumentNullException.ThrowIfNull(method);
        var instructions = method.Body.Instructions;
        var indexByInstruction = new Dictionary<Instruction, int>(instructions.Count);
        for (int i = 0; i < instructions.Count; i++)
        {
            indexByInstruction[instructions[i]] = i;
        }

        var lines = new List<string>(instructions.Count);
        foreach (Instruction instruction in instructions)
        {
            lines.Add(FormatInstruction(instruction, indexByInstruction));
        }

        return lines;
    }

    /// <summary>Returns a lowercase hex SHA-256 hash of the canonical method body text.</summary>
    public static string HashBody(MethodDefinition method) => HashLines(FormatBody(method));

    /// <summary>Returns a lowercase hex SHA-256 hash of a canonical instruction text list.</summary>
    public static string HashLines(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines)));
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>Returns a compact one-line summary of a method body used in reports.</summary>
    public static string Summarize(IReadOnlyList<string> lines, int maxInstructions = DefaultSummaryInstructions)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0)
        {
            return "(empty body)";
        }

        int take = Math.Min(Math.Max(maxInstructions, 1), lines.Count);
        string head = string.Join("; ", lines.Take(take));
        string suffix = lines.Count > take ? $"; ... (+{lines.Count - take} more)" : string.Empty;
        return $"{lines.Count} instr: {head}{suffix}";
    }

    private static string FormatTarget(Instruction target, IReadOnlyDictionary<Instruction, int>? indexByInstruction)
    {
        if (indexByInstruction is not null && indexByInstruction.TryGetValue(target, out int index))
        {
            return $"#{index}";
        }

        return "?";
    }

    private static string FormatMethodName(MethodReference method)
    {
        if (method is GenericInstanceMethod { GenericArguments.Count: > 0 } genericInstance)
        {
            return $"{method.Name}<{string.Join(", ", genericInstance.GenericArguments.Select(FormatType))}>";
        }

        if (method.HasGenericParameters && method.GenericParameters.Count > 0)
        {
            return $"{method.Name}<{string.Join(", ", method.GenericParameters.Select(parameter => parameter.Name))}>";
        }

        return method.Name;
    }
}
