using System.Reflection;
using System.Runtime.Loader;

namespace StardewMAPI.Nx.Patcher.Tests;

/// <summary>Collectible load context used to execute patched fixture assemblies from a temp directory.</summary>
internal sealed class TestLoadContext : AssemblyLoadContext
{
    private readonly Dictionary<string, Assembly> _assemblies = new(StringComparer.OrdinalIgnoreCase);

    public TestLoadContext()
        : base(isCollectible: true)
    {
    }

    public Assembly LoadAssembly(string path)
    {
        var name = AssemblyName.GetAssemblyName(path).Name ?? throw new InvalidOperationException($"Assembly has no name: {path}");
        byte[] bytes = File.ReadAllBytes(path);
        Assembly assembly = LoadFromStream(new MemoryStream(bytes));
        _assemblies[name] = assembly;
        return assembly;
    }

    protected override Assembly? Load(AssemblyName assemblyName) =>
        assemblyName.Name is not null && _assemblies.TryGetValue(assemblyName.Name, out Assembly? assembly)
            ? assembly
            : null;
}
