using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Tests;

/// <summary>Creates mutated copies of the fixture assembly to exercise skipped and unsupported pass paths.</summary>
internal static class FixtureMutations
{
    /// <summary>Adds an extra parameter to KeyboardInput.Initialize so pass 3 must report Unsupported.</summary>
    public static void AddKeyboardInitializeParameter(string destinationPath)
    {
        Mutate(destinationPath, assembly =>
        {
            TypeDefinition keyboard = GetType(assembly, "StardewValley.KeyboardInput");
            MethodDefinition initialize = keyboard.Methods.Single(method => method.Name == "Initialize");
            initialize.Parameters.Add(new ParameterDefinition("extra", ParameterAttributes.None, assembly.MainModule.TypeSystem.Int32));
        });
    }

    /// <summary>Inserts a nop into Utility.controllerMapSourceRect so pass 7 must report Unsupported.</summary>
    public static void AddNopToControllerMapSourceRect(string destinationPath)
    {
        Mutate(destinationPath, assembly =>
        {
            TypeDefinition utility = GetType(assembly, "StardewValley.Utility");
            MethodDefinition method = utility.Methods.Single(candidate => candidate.Name == "controllerMapSourceRect");
            method.Body.Instructions.Insert(1, Instruction.Create(OpCodes.Nop));
        });
    }

    /// <summary>Removes the KeyboardInput type so pass 3 must report Skipped.</summary>
    public static void RemoveKeyboardInput(string destinationPath)
    {
        Mutate(destinationPath, assembly =>
        {
            TypeDefinition keyboard = GetType(assembly, "StardewValley.KeyboardInput");
            assembly.MainModule.Types.Remove(keyboard);
        });
    }

    private static TypeDefinition GetType(AssemblyDefinition assembly, string fullName) =>
        assembly.MainModule.GetType(fullName)
        ?? throw new InvalidOperationException($"Fixture type '{fullName}' was not found.");

    private static void Mutate(string destinationPath, Action<AssemblyDefinition> mutate)
    {
        byte[] bytes = File.ReadAllBytes(TestWorkspace.FixtureAssemblyPath);
        var stream = new MemoryStream(bytes, writable: false);
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(stream, new ReaderParameters
        {
            ReadingMode = ReadingMode.Immediate,
            InMemory = true,
        });
        mutate(assembly);
        assembly.Write(destinationPath);
    }
}
