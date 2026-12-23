using Mono.Cecil;

namespace StardewMAPI.Nx.Analyzer.Internal;

/// <summary>
/// Builds a minimal in-memory <c>0Harmony</c> metadata stub. Cecil needs the Harmony enum and
/// attribute definitions to decode custom-attribute blobs (e.g. <c>[HarmonyPatch(typeof(T), "M", MethodType.Getter)]</c>)
/// when a mod does not ship 0Harmony.dll (SMAPI provides it at runtime). Only metadata is needed;
/// no method bodies are emitted.
/// </summary>
internal static class HarmonyStubFactory
{
    public static AssemblyDefinition Create()
    {
        var assembly = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("0Harmony", new Version(2, 2, 2, 0)),
            "HarmonyStub",
            ModuleKind.Dll);
        var module = assembly.MainModule;
        var attributeBase = new TypeReference("System", "Attribute", module, module.TypeSystem.CoreLibrary);
        var enumBase = new TypeReference("System", "Enum", module, module.TypeSystem.CoreLibrary);
        var typeType = new TypeReference("System", "Type", module, module.TypeSystem.CoreLibrary);

        var methodType = AddEnum(module, enumBase, "MethodType",
            ("Normal", 0), ("Getter", 1), ("Setter", 2), ("Constructor", 3), ("StaticConstructor", 4), ("Enumerator", 5), ("Async", 6));
        var argumentType = AddEnum(module, enumBase, "ArgumentType",
            ("Normal", 0), ("Ref", 1), ("Out", 2), ("Pointer", 3));
        AddEnum(module, enumBase, "HarmonyPatchType",
            ("All", 0), ("Prefix", 1), ("Postfix", 2), ("Transpiler", 3), ("Finalizer", 4), ("ReversePatch", 5));
        var reversePatchType = AddEnum(module, enumBase, "HarmonyReversePatchType",
            ("Original", 0), ("Snapshot", 1));
        var dispatchType = AddEnum(module, enumBase, "MethodDispatchType",
            ("VirtualCall", 0), ("Call", 1));

        var harmonyAttribute = AddClass(module, "HarmonyAttribute", attributeBase);
        AddCtor(module, harmonyAttribute);

        var typeTypeArray = new ArrayType(typeType);
        var methodTypeArray = new ArrayType(methodType);
        var argumentTypeArray = new ArrayType(argumentType);
        var stringArray = new ArrayType(module.TypeSystem.String);

        var harmonyPatch = AddClass(module, "HarmonyPatch", harmonyAttribute);
        AddCtor(module, harmonyPatch);
        AddCtor(module, harmonyPatch, typeType);
        AddCtor(module, harmonyPatch, typeType, typeTypeArray);
        AddCtor(module, harmonyPatch, typeType, module.TypeSystem.String);
        AddCtor(module, harmonyPatch, typeType, module.TypeSystem.String, typeTypeArray);
        AddCtor(module, harmonyPatch, typeType, module.TypeSystem.String, typeTypeArray, argumentTypeArray);
        AddCtor(module, harmonyPatch, typeType, methodType);
        AddCtor(module, harmonyPatch, typeType, methodType, typeTypeArray);
        AddCtor(module, harmonyPatch, typeType, methodType, typeTypeArray, argumentTypeArray);
        AddCtor(module, harmonyPatch, typeType, module.TypeSystem.String, methodType);
        AddCtor(module, harmonyPatch, module.TypeSystem.String);
        AddCtor(module, harmonyPatch, module.TypeSystem.String, typeTypeArray);
        AddCtor(module, harmonyPatch, module.TypeSystem.String, typeTypeArray, argumentTypeArray);
        AddCtor(module, harmonyPatch, module.TypeSystem.String, methodType);
        AddCtor(module, harmonyPatch, methodType);
        AddCtor(module, harmonyPatch, methodType, typeTypeArray);
        AddCtor(module, harmonyPatch, methodType, typeTypeArray, argumentTypeArray);
        AddCtor(module, harmonyPatch, typeTypeArray);
        AddCtor(module, harmonyPatch, typeTypeArray, argumentTypeArray);
        AddCtor(module, harmonyPatch, module.TypeSystem.String, module.TypeSystem.String, methodType);

        foreach (var roleName in new[]
                 {
                     "HarmonyPrefix", "HarmonyPostfix", "HarmonyTranspiler", "HarmonyFinalizer",
                     "HarmonyPrepare", "HarmonyCleanup", "HarmonyTargetMethod", "HarmonyTargetMethods",
                 })
        {
            AddCtor(module, AddClass(module, roleName, attributeBase));
        }

        AddCtor(module, AddClass(module, "HarmonyPatchCategory", harmonyAttribute), module.TypeSystem.String);
        AddCtor(module, AddClass(module, "HarmonyPriority", harmonyAttribute), module.TypeSystem.Int32);
        AddCtor(module, AddClass(module, "HarmonyBefore", harmonyAttribute), stringArray);
        AddCtor(module, AddClass(module, "HarmonyAfter", harmonyAttribute), stringArray);
        AddCtor(module, AddClass(module, "HarmonyDebug", harmonyAttribute));

        var harmonyDelegate = AddClass(module, "HarmonyDelegate", harmonyPatch);
        AddCtor(module, harmonyDelegate, typeType);
        AddCtor(module, harmonyDelegate, typeType, typeTypeArray);
        AddCtor(module, harmonyDelegate, typeType, module.TypeSystem.String);
        AddCtor(module, harmonyDelegate, typeType, module.TypeSystem.String, typeTypeArray);
        AddCtor(module, harmonyDelegate, typeType, module.TypeSystem.String, typeTypeArray, argumentTypeArray);
        AddCtor(module, harmonyDelegate, typeType, dispatchType);
        AddCtor(module, harmonyDelegate, typeType, dispatchType, typeTypeArray);
        AddCtor(module, harmonyDelegate, typeType, dispatchType, typeTypeArray, argumentTypeArray);
        AddCtor(module, harmonyDelegate, typeType, module.TypeSystem.String, dispatchType);
        AddCtor(module, harmonyDelegate, module.TypeSystem.String);
        AddCtor(module, harmonyDelegate, module.TypeSystem.String, typeTypeArray);
        AddCtor(module, harmonyDelegate, module.TypeSystem.String, typeTypeArray, argumentTypeArray);
        AddCtor(module, harmonyDelegate, module.TypeSystem.String, dispatchType);
        AddCtor(module, harmonyDelegate, dispatchType);
        AddCtor(module, harmonyDelegate, dispatchType, typeTypeArray);
        AddCtor(module, harmonyDelegate, dispatchType, typeTypeArray, argumentTypeArray);
        AddCtor(module, harmonyDelegate, typeTypeArray);
        AddCtor(module, harmonyDelegate, typeTypeArray, argumentTypeArray);

        AddCtor(module, AddClass(module, "HarmonyReversePatch", harmonyAttribute), reversePatchType);
        AddCtor(module, AddClass(module, "HarmonyPatchAll", harmonyAttribute));

        var harmonyArgument = AddClass(module, "HarmonyArgument", attributeBase);
        AddCtor(module, harmonyArgument, module.TypeSystem.String);
        AddCtor(module, harmonyArgument, module.TypeSystem.Int32);
        AddCtor(module, harmonyArgument, module.TypeSystem.String, module.TypeSystem.String);
        AddCtor(module, harmonyArgument, module.TypeSystem.Int32, module.TypeSystem.String);

        return assembly;
    }

    private static TypeDefinition AddEnum(
        ModuleDefinition module,
        TypeReference enumBase,
        string name,
        params (string FieldName, int Value)[] values)
    {
        var type = new TypeDefinition(
            "HarmonyLib",
            name,
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.AnsiClass | TypeAttributes.BeforeFieldInit,
            enumBase);
        type.Fields.Add(new FieldDefinition(
            "value__",
            FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName,
            module.TypeSystem.Int32));

        foreach (var (fieldName, value) in values)
        {
            type.Fields.Add(new FieldDefinition(
                fieldName,
                FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault,
                type)
            {
                Constant = value,
            });
        }

        module.Types.Add(type);
        return type;
    }

    private static TypeDefinition AddClass(ModuleDefinition module, string name, TypeReference baseType)
    {
        var type = new TypeDefinition(
            "HarmonyLib",
            name,
            TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.AnsiClass | TypeAttributes.BeforeFieldInit,
            baseType);
        module.Types.Add(type);
        return type;
    }

    private static void AddCtor(ModuleDefinition module, TypeDefinition type, params TypeReference[] parameters)
    {
        var ctor = new MethodDefinition(
            ".ctor",
            MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
            module.TypeSystem.Void)
        {
            HasThis = true,
        };
        foreach (var parameterType in parameters)
        {
            ctor.Parameters.Add(new ParameterDefinition(parameterType));
        }

        type.Methods.Add(ctor);
    }
}
