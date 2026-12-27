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
        // Resolution order: source assembly directory, explicit reference directories (in the order
        // given), AppContext.BaseDirectory, then Cecil's own fallback. Explicit reference directories
        // must win over AppContext.BaseDirectory: test hosts keep fixture stubs (for example a minimal
        // MonoGame.Framework.dll without PlayerIndex) next to the test assembly, while the real reference
        // directory (Steam game dir) carries the full dependency.
        var resolver = new SourceFirstResolver(directory, referenceDirectories);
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
        private readonly List<string> _orderedDirectories = new();

        public SourceFirstResolver(string? sourceDirectory, IReadOnlyList<string>? referenceDirectories)
        {
            if (!string.IsNullOrEmpty(sourceDirectory))
            {
                _orderedDirectories.Add(sourceDirectory);
            }

            if (referenceDirectories is not null)
            {
                foreach (string referenceDirectory in referenceDirectories)
                {
                    if (!string.IsNullOrWhiteSpace(referenceDirectory) && Directory.Exists(referenceDirectory))
                    {
                        string fullPath = Path.GetFullPath(referenceDirectory);
                        if (!_orderedDirectories.Contains(fullPath))
                        {
                            _orderedDirectories.Add(fullPath);
                        }
                    }
                }
            }

            string appDirectory = AppContext.BaseDirectory;
            if (!_orderedDirectories.Contains(appDirectory))
            {
                _orderedDirectories.Add(appDirectory);
            }

            foreach (string directory in _orderedDirectories)
            {
                AddSearchDirectory(directory);
            }
        }

        public override AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
        {
            // Mod assemblies reference older SMAPI/0Harmony/library versions than the one staged for the build
            // (for example StardewModdingAPI 4.2.1.0 vs 4.5.2.0). Cecil's default resolver rejects the version
            // mismatch; accept a same-simple-name match from the ordered directories so passes can rewrite type
            // references in mod assemblies. The order is explicit because Cecil's internal search-directory
            // ordering does not guarantee that reference directories win over the test output stubs.
            foreach (string searchDirectory in _orderedDirectories)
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
