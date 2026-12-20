using Mono.Cecil;

namespace StardewMAPI.Nx.Proxies.Internal;

/// <summary>
/// A strict Cecil assembly resolver that only resolves from explicitly registered input assemblies and
/// explicit search directories. Unlike <see cref="DefaultAssemblyResolver"/> it never falls back to the
/// host process base directory or the <c>TRUSTED_PLATFORM_ASSEMBLIES</c> list, so a missing contract
/// assembly is reported as unresolved instead of accidentally resolving from the tooling's own bin folder.
/// </summary>
internal sealed class StrictAssemblyResolver : IAssemblyResolver
{
    private readonly List<string> _directories;
    private readonly Dictionary<string, AssemblyDefinition> _assembliesBySimpleName = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _missing = new(StringComparer.Ordinal);

    public StrictAssemblyResolver(IEnumerable<string> searchDirectories)
    {
        this._directories = searchDirectories.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Register an already-loaded input assembly so references to it resolve to the same definition.</summary>
    public void RegisterAssembly(AssemblyDefinition assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        this._assembliesBySimpleName.TryAdd(assembly.Name.Name, assembly);
    }

    /// <inheritdoc />
    public AssemblyDefinition Resolve(AssemblyNameReference name)
        => this.Resolve(name, new ReaderParameters { AssemblyResolver = this });

    /// <inheritdoc />
    public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(name);

        if (this._assembliesBySimpleName.TryGetValue(name.Name, out AssemblyDefinition? registered))
            return registered;

        string key = name.FullName ?? name.Name;
        if (this._missing.Contains(key))
            throw new AssemblyResolutionException(name);

        foreach (string directory in this._directories)
        {
            foreach (string extension in new[] { ".dll", ".exe" })
            {
                string candidate = Path.Combine(directory, name.Name + extension);
                if (!File.Exists(candidate))
                    continue;

                try
                {
                    AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(candidate, new ReaderParameters
                    {
                        AssemblyResolver = this,
                        ReadingMode = ReadingMode.Deferred,
                        InMemory = true,
                    });
                    if (!string.Equals(assembly.Name.Name, name.Name, StringComparison.OrdinalIgnoreCase))
                        continue;

                    this._assembliesBySimpleName[name.Name] = assembly;
                    return assembly;
                }
                catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
                {
                    // Try the next candidate.
                }
            }
        }

        this._missing.Add(key);
        throw new AssemblyResolutionException(name);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (AssemblyDefinition assembly in this._assembliesBySimpleName.Values)
            assembly.Dispose();
        this._assembliesBySimpleName.Clear();
        this._missing.Clear();
    }
}
