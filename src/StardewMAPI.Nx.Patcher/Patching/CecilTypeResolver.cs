using Mono.Cecil;

namespace StardewMAPI.Nx.Patcher;

/// <summary>
/// Resolves the reflection-style type and member names emitted by the transpiler host
/// (Cecil full-name syntax, for example <c>System.Collections.Generic.List`1&lt;System.Int32&gt;</c> or
/// <c>Ns.Outer/Inner</c>) into Mono.Cecil references imported into the target module. Backed by the
/// Patcher's assembly resolver (target dirs, mod dirs, runtime dir) plus the modules already loaded
/// for this run, so operands may reference the target assembly, mod helper types or BCL types.
/// </summary>
internal sealed class CecilTypeResolver
{
    private readonly ModuleDefinition _targetModule;
    private readonly IAssemblyResolver _assemblyResolver;
    private readonly Func<IReadOnlyList<ModuleDefinition>> _knownModules;
    private readonly List<ModuleDefinition> _resolvedModules = [];
    private readonly Dictionary<string, ModuleDefinition?> _moduleCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _loading = new(StringComparer.OrdinalIgnoreCase);
    private ModuleDefinition? _coreLibModule;
    private bool _coreLibProbed;

    public CecilTypeResolver(ModuleDefinition targetModule, IAssemblyResolver assemblyResolver, Func<IReadOnlyList<ModuleDefinition>> knownModules)
    {
        _targetModule = targetModule ?? throw new ArgumentNullException(nameof(targetModule));
        _assemblyResolver = assemblyResolver ?? throw new ArgumentNullException(nameof(assemblyResolver));
        _knownModules = knownModules ?? throw new ArgumentNullException(nameof(knownModules));
    }

    public bool TryResolveType(string friendlyName, string? assemblyHint, out TypeReference? type, out string error) =>
        TryResolveTypeWithDefinition(friendlyName, assemblyHint, out type, out _, out error);

    public bool TryResolveTypeWithDefinition(
        string friendlyName,
        string? assemblyHint,
        out TypeReference? type,
        out TypeDefinition? definition,
        out string error)
    {
        type = null;
        definition = null;
        error = "";
        string text = (friendlyName ?? "").Trim();
        if (text.Length == 0)
        {
            error = "empty type name";
            return false;
        }

        if (text.EndsWith("&", StringComparison.Ordinal))
        {
            if (!TryResolveTypeWithDefinition(text[..^1], assemblyHint, out TypeReference? element, out _, out error))
            {
                return false;
            }

            type = new ByReferenceType(element!);
            return true;
        }

        if (text.EndsWith("*", StringComparison.Ordinal))
        {
            if (!TryResolveTypeWithDefinition(text[..^1], assemblyHint, out TypeReference? element, out _, out error))
            {
                return false;
            }

            type = new PointerType(element!);
            return true;
        }

        if (text.EndsWith("]", StringComparison.Ordinal))
        {
            int open = text.LastIndexOf('[');
            if (open > 0)
            {
                string suffix = text[(open + 1)..^1];
                if (suffix.All(static c => c == ','))
                {
                    if (!TryResolveTypeWithDefinition(text[..open], assemblyHint, out TypeReference? element, out _, out error))
                    {
                        return false;
                    }

                    type = new ArrayType(element!, suffix.Length + 1);
                    return true;
                }
            }
        }

        // Try the literal name first: compiler-generated nested types contain '<'/'>' in their name
        // (for example 'Outer/<>c__DisplayClass1_0') and are not generic instantiations.
        if (TryResolveCoreType(text, assemblyHint, out type, out definition, out error))
        {
            return true;
        }

        int genericStart = text.IndexOf('<');
        if (genericStart >= 0 && text.EndsWith(">", StringComparison.Ordinal))
        {
            string definitionName = text[..genericStart];
            if (!TryResolveCoreType(definitionName, assemblyHint, out TypeReference? definitionReference, out TypeDefinition? elementDefinition, out error))
            {
                return false;
            }

            if (elementDefinition is null || !elementDefinition.HasGenericParameters)
            {
                error = $"type '{definitionName}' is not a generic type definition";
                return false;
            }

            List<string> argumentNames = SplitTopLevel(text[(genericStart + 1)..^1]);
            if (argumentNames.Count != elementDefinition.GenericParameters.Count)
            {
                error = $"generic type '{definitionName}' expects {elementDefinition.GenericParameters.Count} argument(s) but got {argumentNames.Count}";
                return false;
            }

            var instance = new GenericInstanceType(definitionReference!);
            foreach (string argumentName in argumentNames)
            {
                // Argument types carry no assembly hint in the wire format; search all known modules.
                if (!TryResolveTypeWithDefinition(argumentName, null, out TypeReference? argument, out _, out error))
                {
                    return false;
                }

                instance.GenericArguments.Add(argument!);
            }

            type = instance;
            definition = elementDefinition;
            return true;
        }

        return false;
    }

    public bool TryResolveMethod(TranspilerOperand operand, out MethodReference? method, out string error)
    {
        method = null;
        error = "";
        if (operand.Type is null || operand.Name is null)
        {
            error = "method operand is missing a declaring type or member name";
            return false;
        }

        if (!TryResolveTypeWithDefinition(operand.Type, operand.Assembly, out TypeReference? declaringReference, out TypeDefinition? declaringDefinition, out error))
        {
            return false;
        }

        if (declaringDefinition is null)
        {
            error = $"declaring type '{operand.Type}' of method '{operand.Name}' could not be resolved to a definition";
            return false;
        }

        MethodReference reference;
        if (declaringReference is GenericInstanceType genericDeclaring)
        {
            MethodDefinition? definitionMethod = FindMethodDefinition(declaringDefinition, operand, genericDeclaring.GenericArguments, out error);
            if (definitionMethod is null)
            {
                return false;
            }

            // A MemberRef whose parent is a TypeSpecification (generic instance) must keep the
            // generic definition's signature (!0/!!0) exactly as written by the C# compiler.
            // Substituting the concrete type arguments here inflates the signature (for example
            // `bool NetFieldBase`2<bool,NetBool>::get_Value()`), which mono-aot-cross cannot
            // resolve ("Method not found") and skips the calling method, causing
            // ExecutionEngineException at runtime when that method is invoked.
            MethodReference importedDefinition = _targetModule.ImportReference(definitionMethod);
            var instanceReference = new MethodReference(
                importedDefinition.Name,
                importedDefinition.ReturnType,
                genericDeclaring)
            {
                HasThis = importedDefinition.HasThis,
                ExplicitThis = importedDefinition.ExplicitThis,
                CallingConvention = importedDefinition.CallingConvention,
            };
            foreach (ParameterDefinition parameter in importedDefinition.Parameters)
            {
                instanceReference.Parameters.Add(new ParameterDefinition(parameter.ParameterType));
            }

            reference = instanceReference;
        }
        else
        {
            MethodDefinition? definitionMethod = FindMethodDefinition(declaringDefinition, operand, genericTypeArguments: null, out error);
            if (definitionMethod is null)
            {
                return false;
            }

            reference = _targetModule.ImportReference(definitionMethod);
        }

        if (operand.GenericArguments is { Count: > 0 })
        {
            var genericMethod = new GenericInstanceMethod(reference);
            foreach (string argumentName in operand.GenericArguments)
            {
                if (!TryResolveType(argumentName, null, out TypeReference? argumentType, out error))
                {
                    return false;
                }

                genericMethod.GenericArguments.Add(argumentType!);
            }

            reference = genericMethod;
        }

        method = reference;
        return true;
    }

    public bool TryResolveField(TranspilerOperand operand, out FieldReference? field, out string error)
    {
        field = null;
        error = "";
        if (operand.Type is null || operand.Name is null)
        {
            error = "field operand is missing a declaring type or member name";
            return false;
        }

        if (!TryResolveTypeWithDefinition(operand.Type, operand.Assembly, out TypeReference? declaringReference, out TypeDefinition? declaringDefinition, out error))
        {
            return false;
        }

        if (declaringDefinition is null)
        {
            error = $"declaring type '{operand.Type}' of field '{operand.Name}' could not be resolved to a definition";
            return false;
        }

        FieldDefinition? definitionField = null;
        if (operand.Token is int token && MatchesModule(operand.Module, declaringDefinition))
        {
            definitionField = declaringDefinition.Fields.FirstOrDefault(candidate => candidate.MetadataToken.ToInt32() == token && candidate.Name == operand.Name);
        }

        definitionField ??= declaringDefinition.Fields.FirstOrDefault(candidate => candidate.Name == operand.Name);
        if (definitionField is null)
        {
            error = $"field '{operand.Name}' was not found on type '{declaringDefinition.FullName}'";
            return false;
        }

        if (declaringReference is GenericInstanceType genericDeclaring)
        {
            // Same rule as methods: the MemberRef signature stays the definition's generic
            // field type (!0/!!0); only the declaring type is the generic instance. Import the
            // field definition as a whole first so Cecil resolves its generic parameter context
            // (importing the bare field type of a generic definition throws NullReferenceException).
            FieldReference importedField = _targetModule.ImportReference(definitionField);
            field = new FieldReference(importedField.Name, importedField.FieldType, genericDeclaring);
            return true;
        }

        field = _targetModule.ImportReference(definitionField);
        return true;
    }

    private MethodDefinition? FindMethodDefinition(
        TypeDefinition type,
        TranspilerOperand operand,
        IList<TypeReference>? genericTypeArguments,
        out string error)
    {
        error = "";
        string name = operand.Name!;
        List<MethodDefinition> candidates = type.Methods.Where(candidate => candidate.Name == name).ToList();
        if (candidates.Count == 0)
        {
            error = $"method '{name}' was not found on type '{type.FullName}'";
            return null;
        }

        if (operand.Token is int token && MatchesModule(operand.Module, type))
        {
            MethodDefinition? byToken = candidates.FirstOrDefault(candidate => candidate.MetadataToken.ToInt32() == token);
            if (byToken is not null)
            {
                return byToken;
            }
        }

        IReadOnlyList<string> expectedParameters = operand.Parameters ?? [];
        List<MethodDefinition> byCount = candidates.Where(candidate => candidate.Parameters.Count == expectedParameters.Count).ToList();
        if (byCount.Count == 0)
        {
            error = $"no overload of '{type.FullName}::{name}' has {expectedParameters.Count} parameter(s) (candidates: {candidates.Count})";
            return null;
        }

        if (byCount.Count == 1)
        {
            return byCount[0];
        }

        List<MethodDefinition> matching = byCount
            .Where(candidate => ParametersMatch(candidate, expectedParameters, genericTypeArguments, operand.GenericArguments))
            .ToList();
        if (matching.Count == 1)
        {
            return matching[0];
        }

        error = matching.Count == 0
            ? $"no overload of '{type.FullName}::{name}' matches parameter types ({string.Join(", ", expectedParameters)})"
            : $"method '{type.FullName}::{name}({string.Join(", ", expectedParameters)})' is ambiguous ({matching.Count} overloads)";
        return null;
    }

    private static bool ParametersMatch(
        MethodDefinition candidate,
        IReadOnlyList<string> expectedParameters,
        IList<TypeReference>? genericTypeArguments,
        IReadOnlyList<string>? genericMethodArguments)
    {
        for (int i = 0; i < expectedParameters.Count; i++)
        {
            string actual = DescribeType(candidate.Parameters[i].ParameterType, genericTypeArguments, genericMethodArguments);
            if (!string.Equals(actual, expectedParameters[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string DescribeType(TypeReference type, IList<TypeReference>? genericTypeArguments, IReadOnlyList<string>? genericMethodArguments)
    {
        switch (type)
        {
            case GenericParameter parameter when parameter.Type == GenericParameterType.Type:
                return genericTypeArguments is not null && parameter.Position < genericTypeArguments.Count
                    ? genericTypeArguments[parameter.Position].FullName
                    : parameter.FullName;
            case GenericParameter parameter:
                return genericMethodArguments is not null && parameter.Position < genericMethodArguments.Count
                    ? genericMethodArguments[parameter.Position]
                    : "!!" + parameter.Position;
            case GenericInstanceType instance:
                return instance.ElementType.FullName + "<" +
                       string.Join(",", instance.GenericArguments.Select(argument => DescribeType(argument, genericTypeArguments, genericMethodArguments))) + ">";
            case ArrayType array:
                return DescribeType(array.ElementType, genericTypeArguments, genericMethodArguments) + "[" + new string(',', array.Rank - 1) + "]";
            case ByReferenceType byReference:
                return DescribeType(byReference.ElementType, genericTypeArguments, genericMethodArguments) + "&";
            case PointerType pointer:
                return DescribeType(pointer.ElementType, genericTypeArguments, genericMethodArguments) + "*";
            default:
                return type.FullName;
        }
    }

    private bool TryResolveCoreType(string fullName, string? assemblyHint, out TypeReference? type, out TypeDefinition? definition, out string error)
    {
        type = null;
        definition = null;
        error = "";
        string name = fullName.Replace('+', '/');
        if (name.StartsWith('!'))
        {
            error = $"generic parameter type '{fullName}' cannot be resolved statically";
            return false;
        }

        var seen = new HashSet<ModuleDefinition>();
        var candidates = new List<ModuleDefinition>();
        if (!string.IsNullOrWhiteSpace(assemblyHint))
        {
            ModuleDefinition? hinted = GetModule(assemblyHint!);
            if (hinted is not null && seen.Add(hinted))
            {
                candidates.Add(hinted);
            }
        }

        foreach (ModuleDefinition module in _knownModules())
        {
            if (module is not null && seen.Add(module))
            {
                candidates.Add(module);
            }
        }

        ModuleDefinition? coreLib = GetCoreLibModule();
        if (coreLib is not null && seen.Add(coreLib))
        {
            candidates.Add(coreLib);
        }

        foreach (ModuleDefinition module in _resolvedModules)
        {
            if (seen.Add(module))
            {
                candidates.Add(module);
            }
        }

        foreach (ModuleDefinition module in candidates)
        {
            TypeDefinition? found = module.GetType(name);
            if (found is not null)
            {
                definition = found;
                type = _targetModule.ImportReference(found);
                return true;
            }
        }

        error = $"type '{fullName}' was not found{(string.IsNullOrWhiteSpace(assemblyHint) ? "" : $" (assembly hint '{assemblyHint}')")} in {candidates.Count} known/loaded module(s)";
        return false;
    }

    private ModuleDefinition? GetCoreLibModule()
    {
        if (_coreLibProbed)
        {
            return _coreLibModule;
        }

        _coreLibProbed = true;
        string? coreLibraryName = _targetModule.TypeSystem.CoreLibrary?.Name;
        if (!string.IsNullOrEmpty(coreLibraryName))
        {
            _coreLibModule = GetModule(coreLibraryName!);
        }

        _coreLibModule ??= GetModule("System.Private.CoreLib");
        return _coreLibModule;
    }

    private ModuleDefinition? GetModule(string simpleName)
    {
        if (_moduleCache.TryGetValue(simpleName, out ModuleDefinition? cached))
        {
            return cached;
        }

        if (!_loading.Add(simpleName))
        {
            return null;
        }

        try
        {
            foreach (ModuleDefinition module in _knownModules())
            {
                if (module?.Assembly is not null &&
                    string.Equals(module.Assembly.Name.Name, simpleName, StringComparison.OrdinalIgnoreCase))
                {
                    _moduleCache[simpleName] = module;
                    return module;
                }
            }

            try
            {
                AssemblyDefinition? assembly = _assemblyResolver.Resolve(new AssemblyNameReference(simpleName, new Version(0, 0, 0, 0)));
                ModuleDefinition? module = assembly?.MainModule;
                if (module is not null)
                {
                    _resolvedModules.Add(module);
                    _moduleCache[simpleName] = module;
                    return module;
                }
            }
            catch (Exception ex) when (ex is AssemblyResolutionException or IOException or BadImageFormatException)
            {
                // Not resolvable from the search directories.
            }

            _moduleCache[simpleName] = null;
            return null;
        }
        finally
        {
            _loading.Remove(simpleName);
        }
    }

    private static bool MatchesModule(string? moduleSimpleName, TypeDefinition type) =>
        !string.IsNullOrEmpty(moduleSimpleName) &&
        string.Equals(moduleSimpleName, type.Module.Assembly?.Name.Name, StringComparison.OrdinalIgnoreCase);

    private static List<string> SplitTopLevel(string text)
    {
        var parts = new List<string>();
        int depth = 0;
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '<' || c == '[')
            {
                depth++;
            }
            else if (c == '>' || c == ']')
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                parts.Add(text[start..i].Trim());
                start = i + 1;
            }
        }

        parts.Add(text[start..].Trim());
        return parts;
    }

    private static TypeReference Substitute(TypeReference type, IList<TypeReference> typeArguments)
    {
        switch (type)
        {
            case GenericParameter parameter when parameter.Type == GenericParameterType.Type && parameter.Position < typeArguments.Count:
                return typeArguments[parameter.Position];
            case GenericInstanceType instance:
                var substitutedInstance = new GenericInstanceType(instance.ElementType);
                foreach (TypeReference argument in instance.GenericArguments)
                {
                    substitutedInstance.GenericArguments.Add(Substitute(argument, typeArguments));
                }

                return substitutedInstance;
            case ArrayType array:
                return new ArrayType(Substitute(array.ElementType, typeArguments), array.Rank);
            case ByReferenceType byReference:
                return new ByReferenceType(Substitute(byReference.ElementType, typeArguments));
            case PointerType pointer:
                return new PointerType(Substitute(pointer.ElementType, typeArguments));
            case RequiredModifierType required:
                return new RequiredModifierType(required.ModifierType, Substitute(required.ElementType, typeArguments));
            case OptionalModifierType optional:
                return new OptionalModifierType(optional.ModifierType, Substitute(optional.ElementType, typeArguments));
            default:
                return type;
        }
    }
}
