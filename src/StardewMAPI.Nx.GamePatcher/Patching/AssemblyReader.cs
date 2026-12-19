using Mono.Cecil;

namespace StardewMAPI.Nx.GamePatcher.Patching;

/// <summary>Reads assemblies in memory without locking or modifying the input file.</summary>
internal static class AssemblyReader
{
    /// <summary>Reads <paramref name="path"/> immediately into memory with symbols disabled and a directory-aware resolver.</summary>
    public static AssemblyDefinition Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        return Read(File.ReadAllBytes(fullPath), fullPath);
    }

    /// <summary>
    /// Reads assembly bytes that were loaded from <paramref name="sourcePath"/>; the resolver searches the source
    /// directory and the application directory for dependent assemblies such as MonoGame.Framework.
    /// </summary>
    public static AssemblyDefinition Read(byte[] bytes, string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        string fullPath = Path.GetFullPath(sourcePath);
        var resolver = new DefaultAssemblyResolver();
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            resolver.AddSearchDirectory(directory);
        }

        resolver.AddSearchDirectory(AppContext.BaseDirectory);
        // Cecil keeps a reference to the stream for the lifetime of the module even with InMemory = true,
        // so the MemoryStream is intentionally not disposed here (it only wraps a managed byte array).
        var stream = new MemoryStream(bytes, writable: false);
        return AssemblyDefinition.ReadAssembly(stream, new ReaderParameters
        {
            ReadingMode = ReadingMode.Immediate,
            InMemory = true,
            ReadSymbols = false,
            AssemblyResolver = resolver,
        });
    }
}
