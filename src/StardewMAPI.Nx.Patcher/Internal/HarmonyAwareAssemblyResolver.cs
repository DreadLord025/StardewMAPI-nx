using Mono.Cecil;

namespace StardewMAPI.Nx.Patcher;

/// <summary>
/// Assembly resolver that resolves real assemblies first and, when a mod was
/// compiled against a Harmony reference assembly that is not shipped next to
/// it, falls back to an in-memory stub containing Harmony's enum types. Cecil
/// needs those enum definitions to decode custom attribute blobs such as
/// <c>[HarmonyPatch(typeof(T), "M")]</c>.
/// </summary>
internal sealed class HarmonyAwareAssemblyResolver : DefaultAssemblyResolver
{
    private readonly object _gate = new();
    private readonly Dictionary<string, AssemblyDefinition> _resolvedCache = new(StringComparer.Ordinal);
    private AssemblyDefinition? _harmonyStub;

    public HarmonyAwareAssemblyResolver()
    {
        // Cecil's BaseAssemblyResolver starts with the process-relative "." and "bin" directories;
        // callers add explicit target/mod/runtime directories instead, so resolution does not depend
        // on the current working directory (which may contain unrelated stand-in assemblies).
        RemoveSearchDirectory(".");
        RemoveSearchDirectory("bin");
    }

    public override AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
    {
        // Read resolved dependencies in memory: Cecil's default file-backed reader keeps the dependency
        // DLL open until the resolver is disposed, which locks mod DLLs (e.g. SpaceCore.dll) on Windows
        // and prevents writing patch forwarders / replacing them. Cache the resolved assemblies as well;
        // MetadataResolver calls Resolve for every TypeReference.Resolve() and without a cache each call
        // re-reads the whole dependency from disk (scanning BetterCrafting took >30 minutes).
        lock (_gate)
        {
            if (_resolvedCache.TryGetValue(name.FullName, out AssemblyDefinition? cached))
                return cached;
        }

        parameters ??= new ReaderParameters();
        parameters.InMemory = true;
        try
        {
            AssemblyDefinition resolved = base.Resolve(name, parameters);
            lock (_gate)
            {
                _resolvedCache[name.FullName] = resolved;
            }

            return resolved;
        }
        catch (AssemblyResolutionException) when (IsHarmonyAssembly(name))
        {
            return GetHarmonyStub();
        }
    }

    public override AssemblyDefinition Resolve(AssemblyNameReference name)
    {
        lock (_gate)
        {
            if (_resolvedCache.TryGetValue(name.FullName, out AssemblyDefinition? cached))
                return cached;
        }

        try
        {
            AssemblyDefinition resolved = base.Resolve(name, new ReaderParameters { InMemory = true, AssemblyResolver = this });
            lock (_gate)
            {
                _resolvedCache[name.FullName] = resolved;
            }

            return resolved;
        }
        catch (AssemblyResolutionException) when (IsHarmonyAssembly(name))
        {
            return GetHarmonyStub();
        }
    }

    private static bool IsHarmonyAssembly(AssemblyNameReference name) =>
        name.Name is "0Harmony" or "HarmonyLib" or "Lib.Harmony" or "Harmony";

    private AssemblyDefinition GetHarmonyStub()
    {
        lock (_gate)
        {
            if (_harmonyStub is not null)
            {
                return _harmonyStub;
            }

            var assemblyName = new AssemblyNameDefinition("0Harmony", new Version(2, 3, 3, 0));
            var assembly = AssemblyDefinition.CreateAssembly(assemblyName, "HarmonyStub", ModuleKind.Dll);
            var module = assembly.MainModule;
            var enumBase = new TypeReference("System", "Enum", module, module.TypeSystem.CoreLibrary);

            AddEnum(module, enumBase, "MethodType",
                ("Normal", 0), ("Getter", 1), ("Setter", 2), ("Constructor", 3),
                ("StaticConstructor", 4), ("Enumerator", 5), ("Async", 6));
            AddEnum(module, enumBase, "ArgumentType",
                ("Normal", 0), ("Ref", 1), ("Out", 2), ("Pointer", 3));
            AddEnum(module, enumBase, "HarmonyReversePatchType",
                ("Original", 0), ("Snapshot", 1));
            AddEnum(module, enumBase, "HarmonyPatchType",
                ("All", 0), ("Prefix", 1), ("Postfix", 2), ("Transpiler", 3), ("Finalizer", 4), ("ReversePatch", 5));

            _harmonyStub = assembly;
            return assembly;
        }
    }

    private static void AddEnum(
        ModuleDefinition module,
        TypeReference enumBase,
        string name,
        params (string FieldName, int Value)[] values)
    {
        var type = new TypeDefinition(
            "HarmonyLib",
            name,
            Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Sealed |
            Mono.Cecil.TypeAttributes.AnsiClass | Mono.Cecil.TypeAttributes.BeforeFieldInit,
            enumBase);
        type.Fields.Add(new FieldDefinition(
            "value__",
            Mono.Cecil.FieldAttributes.Public | Mono.Cecil.FieldAttributes.SpecialName | Mono.Cecil.FieldAttributes.RTSpecialName,
            module.TypeSystem.Int32));

        foreach (var (fieldName, value) in values)
        {
            type.Fields.Add(new FieldDefinition(
                fieldName,
                Mono.Cecil.FieldAttributes.Public | Mono.Cecil.FieldAttributes.Static |
                Mono.Cecil.FieldAttributes.Literal | Mono.Cecil.FieldAttributes.HasDefault,
                type)
            {
                Constant = value,
            });
        }

        module.Types.Add(type);
    }
}
