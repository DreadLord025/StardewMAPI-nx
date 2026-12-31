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
    /// <param name="extraSearchDirs">Additional assembly search directories (game directory, other mod folders).</param>
    public static EntryTypeResolution Resolve(string dllPath, string? explicitEntryType, string? smapiAssemblyPath, string modId, IReadOnlyList<string>? extraSearchDirs = null)
    {
        AssemblyDefinition assembly;
        try
        {
            assembly = ReadAssembly(dllPath, smapiAssemblyPath, extraSearchDirs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or ArgumentException or NotSupportedException)
        {
            return new EntryTypeResolution(null, null, Error("ENTRY_DLL_INVALID", $"Could not read entry DLL '{dllPath}': {ex.Message}", modId));
        }

        using (assembly)
        {
            string assemblyName = assembly.Name.Name;
            TypeDefinition? found = FindEntryType(assembly, explicitEntryType, assemblyName, modId, dllPath, out EntryTypeResolution? failure);
            return failure ?? Validate(found!, assemblyName, modId, dllPath);
        }
    }

    /// <summary>
    /// Make the entry type (and its declaring type chain) public when it is not already, rewriting
    /// <paramref name="dllPath"/> in place (IL unchanged). Returns the normal resolution afterwards. Assemblies
    /// whose entry type is already public, or which fail resolution for another reason, are left untouched and
    /// resolved as usual.
    /// </summary>
    /// <summary>Read the simple assembly name from <paramref name="dllPath"/> without resolving the entry type, or <c>null</c> when unreadable.</summary>
    public static string? TryGetAssemblySimpleName(string dllPath)
    {
        try
        {
            using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(
                dllPath,
                new ReaderParameters { ReadingMode = ReadingMode.Deferred, ReadSymbols = false, InMemory = true });
            return assembly.Name.Name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public static EntryTypeResolution PublicizeIfNeeded(string dllPath, string? explicitEntryType, string? smapiAssemblyPath, string modId, out byte[]? originalBytes, IReadOnlyList<string>? extraSearchDirs = null, IReadOnlyList<(string TypeName, string MethodName)>? publicPatchMethods = null)
    {
        originalBytes = null;
        string fullPath = Path.GetFullPath(dllPath);
        if (IsReparsePoint(fullPath))
        {
            return new EntryTypeResolution(
                null,
                null,
                Error("ENTRY_TYPE_PUBLICIZE_FAILED", $"Entry DLL '{Path.GetFileName(fullPath)}' is a symbolic link or reparse point and cannot be rewritten.", modId));
        }

        AssemblyDefinition assembly;
        try
        {
            assembly = ReadAssembly(fullPath, smapiAssemblyPath, extraSearchDirs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or ArgumentException or NotSupportedException)
        {
            return Resolve(fullPath, explicitEntryType, smapiAssemblyPath, modId, extraSearchDirs);
        }

        string? tempPath = null;
        try
        {
            using (assembly)
            {
                string assemblyName = assembly.Name.Name;
                TypeDefinition? found = FindEntryType(assembly, explicitEntryType, assemblyName, modId, fullPath, out EntryTypeResolution? failure);
                if (failure is not null || found is null)
                    return failure ?? Validate(found!, assemblyName, modId, fullPath);

                // Only a public parameterless constructor is required at runtime; Validate() reports other shapes.
                if (found.HasGenericParameters || ToCSharpFullName(found) is null || !HasPublicDefaultConstructor(found))
                    return Validate(found, assemblyName, modId, fullPath);

                bool changed = false;
                if (!IsEffectivelyPublic(found))
                {
                    for (TypeDefinition? type = found; type is not null; type = type.DeclaringType)
                    {
                        if (type.DeclaringType is null)
                            type.Attributes = (type.Attributes & ~TypeAttributes.VisibilityMask) | TypeAttributes.Public;
                        else if (!type.IsNestedPublic)
                            type.Attributes = (type.Attributes & ~TypeAttributes.VisibilityMask) | TypeAttributes.NestedPublic;
                    }
                    changed = true;
                }

                // Injected Harmony patch calls (e.g. SpaceCore's SaveGamePatcher.Before_GetSerializer
                // called from the generated SaveSerializer) must also be public across assemblies.
                if (publicPatchMethods is not null && publicPatchMethods.Count > 0)
                {
                    foreach ((string typeName, string methodName) in publicPatchMethods)
                    {
                        string normalized = NormalizeTypeName(typeName);
                        foreach (TypeDefinition type in EnumerateTypes(assembly.MainModule))
                        {
                            if (!string.Equals(NormalizeTypeName(type.FullName), normalized, StringComparison.Ordinal))
                                continue;
                            for (TypeDefinition? outer = type; outer is not null; outer = outer.DeclaringType)
                            {
                                if (outer.DeclaringType is null)
                                {
                                    if ((outer.Attributes & TypeAttributes.VisibilityMask) != TypeAttributes.Public)
                                    {
                                        outer.Attributes = (outer.Attributes & ~TypeAttributes.VisibilityMask) | TypeAttributes.Public;
                                        changed = true;
                                    }
                                }
                                else if (!outer.IsNestedPublic)
                                {
                                    outer.Attributes = (outer.Attributes & ~TypeAttributes.VisibilityMask) | TypeAttributes.NestedPublic;
                                    changed = true;
                                }
                            }
                            foreach (MethodDefinition method in type.Methods)
                            {
                                if (!string.Equals(method.Name, methodName, StringComparison.Ordinal))
                                    continue;
                                if ((method.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public)
                                {
                                    method.Attributes = (method.Attributes & ~MethodAttributes.MemberAccessMask) | MethodAttributes.Public;
                                    changed = true;
                                }
                            }
                        }
                    }
                }

                if (!changed)
                    return Validate(found, assemblyName, modId, fullPath);

                // Write the publicized copy to a fresh, unpredictable sibling file with CreateNew (same volume
                // so File.Move stays atomic) so a pre-planted Entry.dll.publicize.tmp symlink in the mod folder
                // cannot redirect the write to an arbitrary file.
                string parentDirectory = Path.GetDirectoryName(fullPath) ?? Path.GetTempPath();
                tempPath = Path.Combine(parentDirectory, ".stardewmapi-publicize-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        assembly.Write(stream);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
                {
                    return new EntryTypeResolution(
                        null,
                        assemblyName,
                        Error("ENTRY_TYPE_PUBLICIZE_FAILED", $"Could not rewrite '{Path.GetFileName(fullPath)}' to publicize entry type '{found.FullName}': {ex.Message}", modId));
                }
            }

            byte[] backup;
            try
            {
                backup = File.ReadAllBytes(fullPath);
                File.Move(tempPath, fullPath, overwrite: true);
                tempPath = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new EntryTypeResolution(
                    null,
                    null,
                    Error("ENTRY_TYPE_PUBLICIZE_FAILED", $"Could not replace '{fullPath}' with the publicized copy: {ex.Message}", modId));
            }

            originalBytes = backup;
            return Resolve(fullPath, explicitEntryType, smapiAssemblyPath, modId, extraSearchDirs);
        }
        finally
        {
            if (tempPath is not null)
            {
                try { File.Delete(tempPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { /* best effort */ }
            }
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return true;
            return new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return true;
        }
    }

    private static AssemblyDefinition ReadAssembly(string dllPath, string? smapiAssemblyPath, IReadOnlyList<string>? extraSearchDirs)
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

        // Mod base classes may live in another mod (BiggerBackpack -> StardewHack.HackWithConfig) and signatures
        // reference game assemblies (MonoGame.Framework, StardewValley.GameData): Cecil needs those to rewrite/write.
        if (extraSearchDirs is not null)
        {
            foreach (string extra in extraSearchDirs)
            {
                if (!string.IsNullOrWhiteSpace(extra) && Directory.Exists(extra))
                    resolver.AddSearchDirectory(extra);
            }
        }

        return AssemblyDefinition.ReadAssembly(
            dllPath,
            new ReaderParameters
            {
                AssemblyResolver = resolver,
                ReadSymbols = false,
                InMemory = true,
            });
    }

    private static TypeDefinition? FindEntryType(
        AssemblyDefinition assembly,
        string? explicitEntryType,
        string assemblyName,
        string modId,
        string dllPath,
        out EntryTypeResolution? failure)
    {
        failure = null;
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
                failure = new EntryTypeResolution(
                    null,
                    assemblyName,
                    Error("ENTRY_TYPE_NOT_FOUND", $"Entry type '{explicitEntryType}' was not found in '{Path.GetFileName(dllPath)}'.", modId));
                return null;
            }

            return match;
        }

        TypeDefinition[] candidates = types
            .Where(type => type.IsClass && !type.IsAbstract && !type.IsInterface && DerivesFromMod(type))
            .ToArray();

        if (candidates.Length == 0)
        {
            failure = new EntryTypeResolution(
                null,
                assemblyName,
                Error("ENTRY_TYPE_NOT_FOUND", $"No concrete 'StardewModdingAPI.Mod' subclass was found in '{Path.GetFileName(dllPath)}'.", modId));
            return null;
        }

        if (candidates.Length > 1)
        {
            string names = string.Join(", ", candidates.Select(type => type.FullName.Replace('/', '.')));
            failure = new EntryTypeResolution(
                null,
                assemblyName,
                Error("ENTRY_TYPE_AMBIGUOUS", $"Multiple 'StardewModdingAPI.Mod' subclasses were found in '{Path.GetFileName(dllPath)}': {names}.", modId));
            return null;
        }

        return candidates[0];
    }

    private static bool HasPublicDefaultConstructor(TypeDefinition type)
    {
        foreach (MethodDefinition method in type.Methods)
        {
            if (method.IsConstructor && !method.IsStatic && method.IsPublic && method.Parameters.Count == 0)
                return true;
        }

        return false;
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
                Error(
                    "ENTRY_TYPE_NOT_PUBLIC",
                    $"Entry type '{displayName}' in '{Path.GetFileName(dllPath)}' is not public, so the generated catalog cannot reference it (CS0122). Re-run with --publicize-entry-types to make the entry type public in place (IL unchanged).",
                    modId));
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
            // 'protected internal' (NestedFamilyOrAssembly) is only accessible to derived types in other
            // assemblies, not to the generated catalog class, so only nested public counts.
            return type.IsNestedPublic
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

    private static string NormalizeTypeName(string name) => name.Trim().Replace('/', '.').Replace('+', '.');

    private static BakingDiagnostic Error(string code, string message, string modId) => new()
    {
        Severity = BakingSeverity.Error,
        Code = code,
        Message = message,
        ModId = modId,
    };
}
