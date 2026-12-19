using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

/// <summary>Shared assertion helpers for game patch reports and Cecil inspection.</summary>
internal static class TestAssert
{
    public static GamePatchResult Pass(GamePatchReport report, string passId)
    {
        GamePatchResult[] matches = report.Passes.Where(pass => pass.Id == passId).ToArray();
        Assert.True(matches.Length == 1, $"Expected exactly one pass '{passId}' in the report but found {matches.Length}.");
        return matches[0];
    }

    public static IReadOnlyList<string> ReadMethodBody(string assemblyPath, string typeFullName, string methodName, int parameterCount)
    {
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(assemblyPath, new ReaderParameters
        {
            ReadingMode = ReadingMode.Immediate,
            InMemory = true,
        });
        TypeDefinition type = assembly.MainModule.GetType(typeFullName)
            ?? throw new InvalidOperationException($"Type '{typeFullName}' was not found in '{assemblyPath}'.");
        MethodDefinition method = type.Methods.Single(candidate => candidate.Name == methodName && candidate.Parameters.Count == parameterCount);

        // The body must be materialized while the assembly is alive (Cecil reads lazily).
        Mono.Collections.Generic.Collection<Instruction> instructions = method.Body.Instructions;
        var lines = new List<string>(instructions.Count);
        foreach (Instruction instruction in instructions)
        {
            lines.Add(instruction.Operand is null
                ? instruction.OpCode.Name
                : $"{instruction.OpCode.Name} {instruction.Operand}");
        }

        return lines;
    }

    public static bool IsRetOnly(IReadOnlyList<string> body) => body.Count == 1 && body[0] == "ret";

    public static bool IsLdNullRetOnly(IReadOnlyList<string> body) => body.Count == 2 && body[0] == "ldnull" && body[1] == "ret";
}
