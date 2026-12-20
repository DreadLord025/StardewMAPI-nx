using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Tests;

/// <summary>Creates mutated copies of the fixture assemblies to exercise skipped and unsupported pass paths.</summary>
internal static class FixtureMutations
{
    /// <summary>Adds an extra parameter to KeyboardInput.Initialize so pass 3 must report Unsupported.</summary>
    public static void AddKeyboardInitializeParameter(string destinationPath)
    {
        MutateGame(destinationPath, assembly =>
        {
            TypeDefinition keyboard = GetType(assembly, "StardewValley.KeyboardInput");
            MethodDefinition initialize = keyboard.Methods.Single(method => method.Name == "Initialize");
            initialize.Parameters.Add(new ParameterDefinition("extra", ParameterAttributes.None, assembly.MainModule.TypeSystem.Int32));
        });
    }

    /// <summary>Inserts a nop into Utility.controllerMapSourceRect so pass 7 must report Unsupported.</summary>
    public static void AddNopToControllerMapSourceRect(string destinationPath)
    {
        MutateGame(destinationPath, assembly =>
        {
            TypeDefinition utility = GetType(assembly, "StardewValley.Utility");
            MethodDefinition method = utility.Methods.Single(candidate => candidate.Name == "controllerMapSourceRect");
            method.Body.Instructions.Insert(1, Instruction.Create(OpCodes.Nop));
        });
    }

    /// <summary>Removes the KeyboardInput type so pass 3 must report Skipped.</summary>
    public static void RemoveKeyboardInput(string destinationPath)
    {
        MutateGame(destinationPath, assembly =>
        {
            TypeDefinition keyboard = GetType(assembly, "StardewValley.KeyboardInput");
            assembly.MainModule.Types.Remove(keyboard);
        });
    }

    /// <summary>Removes StardewValley.Program from the assembly name table so the LZ4 pass must report Skipped.</summary>
    public static void RemoveProgramType(string destinationPath)
    {
        MutateGame(destinationPath, assembly =>
        {
            TypeDefinition program = GetType(assembly, "StardewValley.Program");
            program.Name = "ProgramRemovedByFixture";
            program.Namespace = "Fixture";
        });
    }

    /// <summary>Adds an extra parameter to LZ4NetCompression.CompressAbove so the LZ4 pass must report Unsupported.</summary>
    public static void AddLz4CompressAboveParameter(string destinationPath)
    {
        MutateGame(destinationPath, assembly =>
        {
            TypeDefinition lz4 = GetType(assembly, "StardewValley.Network.Compress.LZ4NetCompression");
            MethodDefinition compressAbove = lz4.Methods.Single(method => method.Name == "CompressAbove");
            compressAbove.Parameters.Add(new ParameterDefinition("extra", ParameterAttributes.None, assembly.MainModule.TypeSystem.Int32));
        });
    }

    /// <summary>Points the LWJGL.LZ4 P/Invoke declarations at a different native library so the LZ4 pass must report Unsupported.</summary>
    public static void ChangeLz4NativeLibrary(string destinationPath)
    {
        MutateGame(destinationPath, assembly =>
        {
            TypeDefinition lz4 = GetType(assembly, "LWJGL.LZ4");
            MethodDefinition nativeMethod = lz4.Methods.First(method => method.HasPInvokeInfo);
            nativeMethod.PInvokeInfo.Module.Name = "other_lz4.dll";
        });
    }

    /// <summary>Adds a second Force.DeepCloner.DeepClone call site in a new game type so the module-wide scan must patch both.</summary>
    public static void AddExtraDeepCloneCallSite(string destinationPath)
    {
        MutateGame(destinationPath, assembly =>
        {
            ModuleDefinition module = assembly.MainModule;
            TypeDefinition extensions = GetType(assembly, "Force.DeepCloner.DeepClonerExtensions");
            MethodDefinition deepClone = extensions.Methods.Single(method => method.Name == "DeepClone");
            var genericCall = new GenericInstanceMethod(deepClone);
            genericCall.GenericArguments.Add(module.TypeSystem.Object);

            var probeType = new TypeDefinition(
                "StardewValley",
                "FixtureDeepCloneProbe",
                TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
                module.TypeSystem.Object);
            var method = new MethodDefinition(
                "CloneTwice",
                MethodAttributes.Public | MethodAttributes.Static,
                module.TypeSystem.Object);
            method.Parameters.Add(new ParameterDefinition("value", ParameterAttributes.None, module.TypeSystem.Object));
            ILProcessor il = method.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, genericCall);
            il.Emit(OpCodes.Ret);
            probeType.Methods.Add(method);
            module.Types.Add(probeType);
        });
    }

    /// <summary>
    /// Rewrites the Newtonsoft fixture to the 13.0.4 netstandard2.0 shape: get_ReflectionDelegateFactory returns
    /// ExpressionReflectionDelegateFactory.Instance directly and CreateMemberValueProvider constructs ExpressionValueProvider.
    /// </summary>
    public static void MutateNewtonsoftToNetStandardShape(string destinationPath)
    {
        MutateNewtonsoft(destinationPath, assembly =>
        {
            TypeDefinition reflector = GetType(assembly, "Newtonsoft.Json.Serialization.JsonTypeReflector");
            TypeDefinition expressionFactory = GetType(assembly, "Newtonsoft.Json.Utilities.ExpressionReflectionDelegateFactory");
            MethodDefinition expressionInstance = expressionFactory.Methods.Single(method => method.Name == "get_Instance");
            MethodDefinition getter = reflector.Methods.Single(method => method.Name == "get_ReflectionDelegateFactory");
            ReplaceBody(getter, Instruction.Create(OpCodes.Call, expressionInstance), Instruction.Create(OpCodes.Ret));

            TypeDefinition resolver = GetType(assembly, "Newtonsoft.Json.Serialization.DefaultContractResolver");
            TypeDefinition expressionProvider = GetType(assembly, "Newtonsoft.Json.Serialization.ExpressionValueProvider");
            MethodDefinition expressionProviderConstructor = expressionProvider.Methods.Single(method => method.Name == ".ctor");
            MethodDefinition createMemberValueProvider = resolver.Methods.Single(method => method.Name == "CreateMemberValueProvider");
            ReplaceBody(
                createMemberValueProvider,
                Instruction.Create(OpCodes.Ldarg_1),
                Instruction.Create(OpCodes.Newobj, expressionProviderConstructor),
                Instruction.Create(OpCodes.Ret));
        });
    }

    /// <summary>Inserts a nop into JsonTypeReflector.get_ReflectionDelegateFactory so the Newtonsoft pass must report Unsupported.</summary>
    public static void InsertNopIntoNewtonsoftGetter(string destinationPath)
    {
        MutateNewtonsoft(destinationPath, assembly =>
        {
            TypeDefinition reflector = GetType(assembly, "Newtonsoft.Json.Serialization.JsonTypeReflector");
            MethodDefinition getter = reflector.Methods.Single(method => method.Name == "get_ReflectionDelegateFactory");
            getter.Body.Instructions.Insert(0, Instruction.Create(OpCodes.Nop));
        });
    }

    /// <summary>Renames JsonTypeReflector so the Newtonsoft pass must report Skipped.</summary>
    public static void RemoveJsonTypeReflector(string destinationPath)
    {
        MutateNewtonsoft(destinationPath, assembly =>
        {
            TypeDefinition reflector = GetType(assembly, "Newtonsoft.Json.Serialization.JsonTypeReflector");
            reflector.Name = "JsonTypeReflectorRemovedByFixture";
            reflector.Namespace = "Fixture";
        });
    }

    /// <summary>Adds a parameter to StardewValley.Game1's constructor so the content-readers pass must report Skipped.</summary>
    public static void AddGame1ConstructorParameter(string destinationPath)
    {
        MutateGame(destinationPath, assembly =>
        {
            TypeDefinition game1 = GetType(assembly, "StardewValley.Game1");
            MethodDefinition constructor = game1.Methods.Single(method => method.Name == ".ctor" && method.Parameters.Count == 0);
            constructor.Parameters.Add(new ParameterDefinition("extra", ParameterAttributes.None, assembly.MainModule.TypeSystem.Int32));
        });
    }

    private static TypeDefinition GetType(AssemblyDefinition assembly, string fullName) =>
        assembly.MainModule.GetType(fullName)
        ?? throw new InvalidOperationException($"Fixture type '{fullName}' was not found.");

    private static void ReplaceBody(MethodDefinition method, params Instruction[] instructions)
    {
        method.Body.ExceptionHandlers.Clear();
        method.Body.Variables.Clear();
        method.Body.Instructions.Clear();
        foreach (Instruction instruction in instructions)
        {
            method.Body.Instructions.Add(instruction);
        }

        method.Body.InitLocals = false;
        method.Body.MaxStackSize = 8;
    }

    private static void MutateGame(string destinationPath, Action<AssemblyDefinition> mutate) =>
        Mutate(TestWorkspace.FixtureAssemblyPath, destinationPath, mutate);

    private static void MutateNewtonsoft(string destinationPath, Action<AssemblyDefinition> mutate) =>
        Mutate(TestWorkspace.NewtonsoftFixtureAssemblyPath, destinationPath, mutate);

    private static void Mutate(string sourcePath, string destinationPath, Action<AssemblyDefinition> mutate)
    {
        byte[] bytes = File.ReadAllBytes(sourcePath);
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
