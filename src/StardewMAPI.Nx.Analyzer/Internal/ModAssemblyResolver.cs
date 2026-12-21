using Mono.Cecil;

namespace StardewMAPI.Nx.Analyzer.Internal;

/// <summary>
/// Resolver that only probes the configured mod directory (not the process working directory or the
/// host's default assembly probing paths), so analysis results are deterministic in-process.
/// </summary>
internal sealed class ModAssemblyResolver : BaseAssemblyResolver
{
    private readonly string? _directory;

    public ModAssemblyResolver(string? directory)
    {
        _directory = string.IsNullOrWhiteSpace(directory) ? null : directory;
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
                return AssemblyDefinition.ReadAssembly(
                    candidate,
                    new ReaderParameters
                    {
                        AssemblyResolver = this,
                        ReadingMode = ReadingMode.Deferred,
                        ReadSymbols = false,
                        InMemory = true,
                    });
            }
        }

        throw new AssemblyResolutionException(name);
    }
}
