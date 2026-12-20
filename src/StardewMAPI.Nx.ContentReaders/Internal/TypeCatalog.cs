using Mono.Cecil;

namespace StardewMAPI.Nx.ContentReaders.Internal;

/// <summary>Read-only catalog of the public types exposed by the reference assemblies, backed by Mono.Cecil metadata.</summary>
internal sealed class TypeCatalog : IDisposable
{
    private readonly Dictionary<string, TypeDefinition> _types = new(StringComparer.Ordinal);
    private readonly List<AssemblyDefinition> _assemblies = [];

    private TypeCatalog()
    {
    }

    /// <summary>Loads the catalog from <paramref name="assemblyPaths"/>.</summary>
    /// <param name="assemblyPaths">The reference assemblies to index, in lookup priority order.</param>
    /// <param name="errors">Receives an error for every assembly that does not exist or cannot be read.</param>
    /// <returns>The loaded catalog (empty when no assembly could be read).</returns>
    public static TypeCatalog Load(IEnumerable<string> assemblyPaths, List<string> errors)
    {
        ArgumentNullException.ThrowIfNull(assemblyPaths);
        ArgumentNullException.ThrowIfNull(errors);
        var catalog = new TypeCatalog();
        foreach (string path in assemblyPaths)
        {
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                errors.Add($"Invalid reference assembly path '{path}': {ex.Message}");
                continue;
            }

            if (!File.Exists(fullPath))
            {
                errors.Add($"Reference assembly not found: {fullPath}");
                continue;
            }

            try
            {
                AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(fullPath, new ReaderParameters { ReadingMode = ReadingMode.Deferred, ReadSymbols = false });
                catalog._assemblies.Add(assembly);
                foreach (TypeDefinition type in assembly.MainModule.GetTypes())
                {
                    catalog._types.TryAdd(type.FullName, type);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or ArgumentException or NotSupportedException)
            {
                errors.Add($"Failed to read reference assembly '{fullPath}': {ex.Message}");
            }
        }

        return catalog;
    }

    /// <summary>Finds a type by its full metadata name (nested types use <c>/</c>, generic definitions keep their backtick arity).</summary>
    /// <param name="fullName">The metadata full name.</param>
    /// <returns>The type definition, or <see langword="null"/> when no loaded assembly declares it.</returns>
    public TypeDefinition? Find(string fullName)
    {
        ArgumentNullException.ThrowIfNull(fullName);
        return _types.TryGetValue(fullName.Replace('+', '/'), out TypeDefinition? type) ? type : null;
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="type"/> is public (top-level) or a public nested type whose
    /// declaring types are all public.
    /// </summary>
    /// <param name="type">The type to inspect.</param>
    public static bool IsAccessible(TypeDefinition type)
    {
        ArgumentNullException.ThrowIfNull(type);
        TypeDefinition? current = type;
        while (current is not null)
        {
            if (current.IsNested)
            {
                if (!current.IsNestedPublic)
                {
                    return false;
                }

                current = current.DeclaringType;
            }
            else
            {
                return current.IsPublic;
            }
        }

        return true;
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="type"/> is an enum.</summary>
    /// <param name="type">The type to inspect.</param>
    public static bool IsEnum(TypeDefinition type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.BaseType?.FullName == "System.Enum";
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="type"/> declares a parameterless instance constructor of any visibility
    /// (matching MonoGame's <c>GetDefaultConstructor</c> lookup used by <c>ReflectiveReader&lt;T&gt;</c>).
    /// </summary>
    /// <param name="type">The type to inspect.</param>
    public static bool HasAnyParameterlessInstanceConstructor(TypeDefinition type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Methods.Any(static method => method.IsConstructor && !method.IsStatic && method.Parameters.Count == 0);
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="type"/> declares a public parameterless instance constructor.</summary>
    /// <param name="type">The type to inspect.</param>
    public static bool HasPublicParameterlessInstanceConstructor(TypeDefinition type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Methods.Any(static method => method.IsConstructor && !method.IsStatic && method.IsPublic && method.Parameters.Count == 0);
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="type"/> derives (directly or through its base chain) from MonoGame's <c>ContentTypeReader</c>.</summary>
    /// <param name="type">The type to inspect.</param>
    public static bool DerivesFromContentTypeReader(TypeDefinition type)
    {
        ArgumentNullException.ThrowIfNull(type);
        TypeReference? current = type.BaseType;
        while (current is not null)
        {
            string baseName = current.FullName;
            if (baseName == "Microsoft.Xna.Framework.Content.ContentTypeReader"
                || baseName.StartsWith("Microsoft.Xna.Framework.Content.ContentTypeReader`", StringComparison.Ordinal))
            {
                return true;
            }

            if (current is TypeDefinition definition)
            {
                current = definition.BaseType;
            }
            else
            {
                try
                {
                    current = current.Resolve()?.BaseType;
                }
                catch (AssemblyResolutionException)
                {
                    return false;
                }
                catch (IOException)
                {
                    return false;
                }
            }
        }

        return false;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (AssemblyDefinition assembly in _assemblies)
        {
            assembly.Dispose();
        }

        _assemblies.Clear();
        _types.Clear();
    }
}
