using Mono.Cecil;

namespace StardewMAPI.Nx.GamePatcher.Patching;

/// <summary>Reads assemblies in memory without locking or modifying the input file.</summary>
internal static class AssemblyReader
{
    /// <summary>Reads <paramref name="path"/> immediately into memory with symbols disabled and a directory-aware resolver.</summary>
    public static AssemblyDefinition Read(string path, IReadOnlyList<string>? referenceDirectories = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        return Read(File.ReadAllBytes(fullPath), fullPath, referenceDirectories);
    }

    /// <summary>
    /// Reads assembly bytes that were loaded from <paramref name="sourcePath"/>; the resolver searches the source
    /// directory (with precedence) and the application directory for dependent assemblies such as MonoGame.Framework.
    /// </summary>
    public static AssemblyDefinition Read(byte[] bytes, string sourcePath, IReadOnlyList<string>? referenceDirectories = null)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        string fullPath = Path.GetFullPath(sourcePath);
        string? directory = Path.GetDirectoryName(fullPath);
        var resolver = new SourceFirstResolver(directory);
        resolver.AddSearchDirectory(AppContext.BaseDirectory);
        if (referenceDirectories is not null)
        {
            foreach (string referenceDirectory in referenceDirectories)
            {
                if (!string.IsNullOrWhiteSpace(referenceDirectory) && Directory.Exists(referenceDirectory))
                {
                    resolver.AddSearchDirectory(Path.GetFullPath(referenceDirectory));
                }
            }
        }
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

    /// <summary>
    /// Resolves references from the source assembly's directory before falling back to the remaining search
    /// directories. The test output folder can contain fixture assemblies with the same simple names as game
    /// dependencies (for example a stub <c>MonoGame.Framework.dll</c>), so the source directory must always win.
    /// </summary>
    private sealed class SourceFirstResolver : DefaultAssemblyResolver
    {
        private readonly string? _sourceDirectory;

        public SourceFirstResolver(string? sourceDirectory)
        {
            _sourceDirectory = sourceDirectory;
        }

        public override AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
        {
            if (!string.IsNullOrEmpty(_sourceDirectory))
            {
                string candidate = Path.Combine(_sourceDirectory, name.Name + ".dll");
                if (File.Exists(candidate))
                {
                    parameters.AssemblyResolver ??= this;
                    return ModuleDefinition.ReadModule(candidate, parameters).Assembly;
                }
            }

            // Mod assemblies reference older SMAPI/0Harmony/library versions than the one staged for the build
            // (for example StardewModdingAPI 4.2.1.0 vs 4.5.2.0). Cecil's default resolver rejects the version
            // mismatch; accept a same-simple-name match from the search directories so passes can rewrite type
            // references in mod assemblies.
            foreach (string searchDirectory in GetSearchDirectories())
            {
                string candidate = Path.Combine(searchDirectory, name.Name + ".dll");
                if (File.Exists(candidate))
                {
                    parameters.AssemblyResolver ??= this;
                    return ModuleDefinition.ReadModule(candidate, parameters).Assembly;
                }
            }

            return base.Resolve(name, parameters);
        }
    }
}
