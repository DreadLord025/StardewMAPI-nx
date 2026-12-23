using Mono.Cecil;

namespace StardewMAPI.Nx.Analyzer.Internal;

/// <summary>
/// Resolver that only probes the configured mod directory, explicit search directories and the
/// mod-set DLL index (not the process working directory or the host's default assembly probing
/// paths), so analysis results are deterministic in-process. Unresolved Harmony references
/// (<c>0Harmony</c> and its aliases) fall back to an in-memory metadata stub, because SMAPI
/// provides Harmony at runtime and mods do not ship it.
/// </summary>
internal sealed class ModAssemblyResolver : BaseAssemblyResolver
{
    private readonly string? _directory;
    private readonly IReadOnlyList<string> _searchDirectories;
    private readonly IReadOnlyDictionary<string, string>? _modSetAssemblies;
    private AssemblyDefinition? _harmonyStub;

    public ModAssemblyResolver(
        string? directory,
        IReadOnlyList<string>? searchDirectories = null,
        IReadOnlyDictionary<string, string>? modSetAssemblies = null)
    {
        _directory = string.IsNullOrWhiteSpace(directory) ? null : directory;
        _searchDirectories = searchDirectories ?? [];
        _modSetAssemblies = modSetAssemblies;
    }

    public override AssemblyDefinition Resolve(AssemblyNameReference name) =>
        Resolve(name, new ReaderParameters { AssemblyResolver = this });

    public override AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_directory is not null)
        {
            var candidate = Path.Combine(_directory, name.Name + ".dll");
            if (File.Exists(candidate))
            {
                return ReadAssembly(candidate);
            }
        }

        foreach (var directory in _searchDirectories)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                continue;
            }

            var candidate = Path.Combine(directory, name.Name + ".dll");
            if (File.Exists(candidate))
            {
                return ReadAssembly(candidate);
            }
        }

        if (_modSetAssemblies is not null
            && _modSetAssemblies.TryGetValue(name.Name, out var modSetPath)
            && !string.IsNullOrEmpty(modSetPath))
        {
            return ReadAssembly(modSetPath);
        }

        if (IsHarmonyAssembly(name))
        {
            return _harmonyStub ??= HarmonyStubFactory.Create();
        }

        throw new AssemblyResolutionException(name);
    }

    private AssemblyDefinition ReadAssembly(string candidate) =>
        AssemblyDefinition.ReadAssembly(
            candidate,
            new ReaderParameters
            {
                AssemblyResolver = this,
                ReadingMode = ReadingMode.Deferred,
                ReadSymbols = false,
                InMemory = true,
            });

    private static bool IsHarmonyAssembly(AssemblyNameReference name) =>
        name.Name is "0Harmony" or "HarmonyLib" or "Lib.Harmony" or "Harmony";
}
