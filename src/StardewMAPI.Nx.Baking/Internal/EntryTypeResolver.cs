using Mono.Cecil;

namespace StardewMAPI.Nx.Baking.Internal;

/// <summary>Outcome of resolving a mod entry type from an assembly.</summary>
/// <param name="EntryType">The resolved C# full name of the entry type (with keyword escaping), or <c>null</c> on failure.</param>
/// <param name="AssemblyName">The simple name of the assembly containing the entry type, when the assembly was read.</param>
/// <param name="Error">The error diagnostic when resolution failed; otherwise <c>null</c>.</param>
internal sealed record EntryTypeResolution(string? EntryType, string? AssemblyName, BakingDiagnostic? Error)
{
    public bool Success => this.Error is null && this.EntryType is not null;
}

/// <summary>
/// Resolves the concrete public <c>StardewModdingAPI.Mod</c> subclass (with a public parameterless constructor)
/// in a mod assembly using Mono.Cecil. Mirrors the no-JIT SMAPI requirement that the baked catalog entry type
/// can be instantiated with <c>Activator.CreateInstance(Type)</c>.
/// </summary>
internal static class EntryTypeResolver
{
    private const string ModTypeFullName = "StardewModdingAPI.Mod";
    private const string SmapiAssemblyName = "StardewModdingAPI";

    /// <summary>Resolve the entry type in <paramref name="dllPath"/>.</summary>
    /// <param name="dllPath">The entry DLL path.</param>
    /// <param name="explicitEntryType">An explicit entry type full name; when supplied, it is validated instead of scanning for candidates.</param>
    /// <param name="smapiAssemblyPath">The SMAPI assembly path used as an additional resolution directory for base types, if known.</param>
    /// <param name="modId">The mod unique ID used for diagnostics.</param>
    public static EntryTypeResolution Resolve(string dllPath, string? explicitEntryType, string? smapiAssemblyPath, string modId)
    {
        AssemblyDefinition assembly;
        try
        {
            var resolver = new DefaultAssemblyResolver();
            string? directory = Path.GetDirectoryName(Path.GetFullPath(dllPath));
            if (!string.IsNullOrEmpty(directory))
                resolver.AddSearchDirectory(directory);
            if (!string.IsNullOrWhiteSpace(smapiAssemblyPath))
            {
                string? smapiDirectory = Path.GetDirectoryName(Path.GetFullPath(smapiAssemblyPath));
                if (!string.IsNullOrEmpty(smapiDirectory))
                    resolver.AddSearchDirectory(smapiDirectory);
            }

            assembly = AssemblyDefinition.ReadAssembly(
                dllPath,
                new ReaderParameters
                {
                    AssemblyResolver = resolver,
                    ReadSymbols = false,
                    InMemory = true,
                });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or ArgumentException or NotSupportedException)
        {
            return new EntryTypeResolution(null, null, Error("ENTRY_DLL_INVALID", $"Could not read entry DLL '{dllPath}': {ex.Message}", modId));
        }

        using (assembly)
        {
            string assemblyName = assembly.Name.Name;
            TypeDefinition[] types = EnumerateTypes(assembly.MainModule)
                .OrderBy(type => type.FullName, StringComparer.Ordinal)
                .ToArray();

            if (!string.IsNullOrWhiteSpace(explicitEntryType))
            {
                string? normalized = CSharpText.RenderFullName(explicitEntryType);
                string dotName = explicitEntryType.Trim();
                if (dotName.StartsWith("global::", StringComparison.Ordinal))
                    dotName = dotName["global::".Length..];
                dotName = dotName.Replace('+', '.').Replace('/', '.');

                TypeDefinition? match = types.FirstOrDefault(type =>
                {
                    string? csharpName = ToCSharpFullName(type);
                    return (csharpName is not null && normalized is not null && string.Equals(csharpName, normalized, StringComparison.Ordinal))
                        || string.Equals(type.FullName.Replace('/', '.'), dotName, StringComparison.Ordinal);
                });

                if (match is null)
                {
                    return new EntryTypeResolution(
                        null,
                        assemblyName,
                        Error("ENTRY_TYPE_NOT_FOUND", $"Entry type '{explicitEntryType}' was not found in '{Path.GetFileName(dllPath)}'.", modId));
                }

                return Validate(match, assemblyName, modId, dllPath);
            }

            TypeDefinition[] candidates = types
                .Where(type => type.IsClass && !type.IsAbstract && !type.IsInterface && DerivesFromMod(type))
                .ToArray();

            if (candidates.Length == 0)
            {
                return new EntryTypeResolution(
                    null,
                    assemblyName,
                    Error("ENTRY_TYPE_NOT_FOUND", $"No concrete 'StardewModdingAPI.Mod' subclass was found in '{Path.GetFileName(dllPath)}'.", modId));
            }

            if (candidates.Length > 1)
            {
                string names = string.Join(", ", candidates.Select(type => type.FullName.Replace('/', '.')));
                return new EntryTypeResolution(
                    null,
                    assemblyName,
                    Error("ENTRY_TYPE_AMBIGUOUS", $"Multiple 'StardewModdingAPI.Mod' subclasses were found in '{Path.GetFileName(dllPath)}': {names}.", modId));
            }

            return Validate(candidates[0], assemblyName, modId, dllPath);
        }
    }

    private static EntryTypeResolution Validate(TypeDefinition type, string assemblyName, string modId, string dllPath)
    {
        string displayName = type.FullName.Replace('/', '.');
        string? csharpName = ToCSharpFullName(type);
        if (type.HasGenericParameters || csharpName is null)
        {
            return new EntryTypeResolution(
                null,
                assemblyName,
                Error("ENTRY_TYPE_UNSUPPORTED", $"Entry type '{displayName}' in '{Path.GetFileName(dllPath)}' has an unsupported name or generic parameters.", modId));
        }

        if (!IsEffectivelyPublic(type))
        {
            return new EntryTypeResolution(
                null,
                assemblyName,
                Error("ENTRY_TYPE_NOT_PUBLIC", $"Entry type '{displayName}' in '{Path.GetFileName(dllPath)}' must be public so Activator.CreateInstance can create it.", modId));
        }

        bool hasPublicDefaultConstructor = false;
        foreach (MethodDefinition method in type.Methods)
        {
            if (method.IsConstructor && !method.IsStatic && method.IsPublic && method.Parameters.Count == 0)
            {
                hasPublicDefaultConstructor = true;
                break;
            }
        }

        if (!hasPublicDefaultConstructor)
        {
            return new EntryTypeResolution(
                null,
                assemblyName,
                Error("ENTRY_TYPE_NO_DEFAULT_CTOR", $"Entry type '{displayName}' in '{Path.GetFileName(dllPath)}' has no public parameterless constructor.", modId));
        }

        return new EntryTypeResolution(csharpName, assemblyName, null);
    }

    private static bool DerivesFromMod(TypeDefinition type)
    {
        TypeReference? current = type.BaseType;
        for (int depth = 0; current is not null && depth < 64; depth++)
        {
            if (IsModTypeReference(current))
                return true;

            TypeDefinition? resolved;
            try
            {
                resolved = current.Resolve();
            }
            catch (Exception ex) when (ex is AssemblyResolutionException or NotSupportedException or ArgumentException or IOException)
            {
                return false;
            }

            if (resolved is null)
                return false;

            if (string.Equals(resolved.Namespace, "StardewModdingAPI", StringComparison.Ordinal)
                && string.Equals(resolved.Name, "Mod", StringComparison.Ordinal)
                && string.Equals(resolved.Module.Assembly.Name.Name, SmapiAssemblyName, StringComparison.Ordinal))
            {
                return true;
            }

            current = resolved.BaseType;
        }

        return false;
    }

    private static bool IsModTypeReference(TypeReference reference)
    {
        if (!string.Equals(reference.FullName, ModTypeFullName, StringComparison.Ordinal))
            return false;

        return reference.Scope switch
        {
            ModuleDefinition module => string.Equals(module.Assembly.Name.Name, SmapiAssemblyName, StringComparison.Ordinal),
            null => false,
            var scope => string.Equals(scope.Name, SmapiAssemblyName, StringComparison.Ordinal),
        };
    }

    private static bool IsEffectivelyPublic(TypeDefinition type)
    {
        if (type.IsNested)
        {
            return (type.IsNestedPublic || type.IsNestedFamilyOrAssembly)
                && type.DeclaringType is not null
                && IsEffectivelyPublic(type.DeclaringType);
        }

        return type.IsPublic;
    }

    private static IEnumerable<TypeDefinition> EnumerateTypes(ModuleDefinition module)
    {
        foreach (TypeDefinition type in module.Types)
        {
            foreach (TypeDefinition item in EnumerateType(type))
                yield return item;
        }
    }

    private static IEnumerable<TypeDefinition> EnumerateType(TypeDefinition type)
    {
        if (string.Equals(type.Name, "<Module>", StringComparison.Ordinal))
            yield break;

        yield return type;
        foreach (TypeDefinition nested in type.NestedTypes)
        {
            foreach (TypeDefinition item in EnumerateType(nested))
                yield return item;
        }
    }

    private static string? ToCSharpFullName(TypeDefinition type)
    {
        var typeNames = new List<string>();
        TypeDefinition root = type;
        while (root.DeclaringType is not null)
        {
            string? nestedName = CSharpText.RenderIdentifier(root.Name);
            if (nestedName is null)
                return null;
            typeNames.Insert(0, nestedName);
            root = root.DeclaringType;
        }

        string? rootName = CSharpText.RenderIdentifier(root.Name);
        if (rootName is null)
            return null;
        typeNames.Insert(0, rootName);

        var parts = new List<string>();
        if (!string.IsNullOrEmpty(root.Namespace))
        {
            foreach (string segment in root.Namespace.Split('.'))
            {
                string? rendered = CSharpText.RenderIdentifier(segment);
                if (rendered is null)
                    return null;
                parts.Add(rendered);
            }
        }

        parts.AddRange(typeNames);
        return string.Join(".", parts);
    }

    private static BakingDiagnostic Error(string code, string message, string modId) => new()
    {
        Severity = BakingSeverity.Error,
        Code = code,
        Message = message,
        ModId = modId,
    };
}
