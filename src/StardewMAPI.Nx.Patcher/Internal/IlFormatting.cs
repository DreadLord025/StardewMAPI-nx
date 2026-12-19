using System.Globalization;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.Patcher;

/// <summary>Small IL text formatting helpers used by scanner output/reports.</summary>
internal static class IlFormatting
{
    public static string FormatInstruction(Instruction instruction)
    {
        var sb = new StringBuilder();
        sb.Append("IL_").Append(instruction.Offset.ToString("x4", CultureInfo.InvariantCulture));
        sb.Append(": ").Append(instruction.OpCode.Name);
        var operand = FormatOperand(instruction.Operand);
        if (operand.Length > 0)
        {
            sb.Append(' ').Append(operand);
        }

        return sb.ToString();
    }

    public static string FormatOperand(object? operand) => operand switch
    {
        null => "",
        Instruction target => "IL_" + target.Offset.ToString("x4", CultureInfo.InvariantCulture),
        Instruction[] targets => string.Join(", ", targets.Select(t => "IL_" + t.Offset.ToString("x4", CultureInfo.InvariantCulture))),
        string s => "\"" + s + "\"",
        MethodReference mr => mr.FullName,
        FieldReference fr => fr.FullName,
        TypeReference tr => tr.FullName,
        ParameterDefinition pd => pd.Name,
        VariableDefinition vd => "V_" + vd.Index.ToString(CultureInfo.InvariantCulture),
        _ => operand.ToString() ?? "",
    };

    public static List<string> DumpInstructions(Mono.Cecil.Cil.MethodBody body)
    {
        var result = new List<string>(body.Instructions.Count);
        foreach (var instruction in body.Instructions)
        {
            result.Add(FormatInstruction(instruction));
        }

        return result;
    }
}
