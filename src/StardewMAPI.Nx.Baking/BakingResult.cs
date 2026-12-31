using StardewMAPI.Nx.Proxies;

namespace StardewMAPI.Nx.Baking;

/// <summary>One resolved mod ready for source and project emission.</summary>
public sealed record BakedResolvedMod
{
    /// <summary>The input spec.</summary>
    public required BakedModSpec Spec { get; init; }

    /// <summary>The host (SD card) directory for this mod.</summary>
    public required string HostDirectory { get; init; }

    /// <summary>The resolved full path of the entry DLL, or <c>null</c> for content packs.</summary>
    public string? EntryDllPath { get; init; }

    /// <summary>The resolved C# full name of the entry type, or <c>null</c> for content packs.</summary>
    public string? EntryType { get; init; }

    /// <summary>The simple name of the assembly containing the entry type, or <c>null</c> for content packs.</summary>
    public string? AssemblyName { get; init; }

    /// <summary>The lowercase SHA-256 hash of the entry DLL bytes, or <c>null</c> for content packs.</summary>
    public string? Hash { get; init; }

    /// <summary>Whether this entry is a content pack.</summary>
    public bool IsContentPack => this.Spec.IsContentPack;
}

/// <summary>A generated C# source file emitted into the baking output directory.</summary>
/// <param name="FileName">The file name relative to the output directory.</param>
/// <param name="Content">The source text (UTF-8 without BOM, <c>\n</c> line endings).</param>
public sealed record BakedGeneratedSource(string FileName, string Content);

/// <summary>The in-memory result of <see cref="BakedModCatalogGenerator.Generate"/> (no files are written).</summary>
public sealed record BakedCatalogGenerationResult
{
    /// <summary>Whether generation succeeded without error diagnostics.</summary>
    public bool Success { get; init; }

    /// <summary>Diagnostics produced while resolving and generating.</summary>
    public IReadOnlyList<BakingDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>The generated <c>BakedModCatalog.g.cs</c> source text when <see cref="Success"/> is <c>true</c>.</summary>
    public string? Source { get; init; }

    /// <summary>The manifest describing the generated output when <see cref="Success"/> is <c>true</c>.</summary>
    public BakedCatalogManifest? Manifest { get; init; }

    /// <summary>The normalized registry-shaped patch plan JSON array, or <c>null</c> when no patch plan was supplied.</summary>
    public string? PatchPlanJson { get; init; }

    /// <summary>The resolved mods in bake-time load order.</summary>
    public IReadOnlyList<BakedResolvedMod> ResolvedMods { get; init; } = [];

    /// <summary>The generated <c>GeneratedApiProxies.g.cs</c> source text, or <c>null</c> when no proxies were generated.</summary>
    public string? ApiProxySource { get; init; }

    /// <summary>The full proxy scan/generation result (report, plan and diagnostics) when the proxy step ran; otherwise <c>null</c>.</summary>
    public ApiProxyGenerationResult? ApiProxyGeneration { get; init; }

    /// <summary>The absolute paths of additional assembly references required by the generated proxies (game assemblies and interface-declaring contract assemblies).</summary>
    public IReadOnlyList<string> ApiProxyReferences { get; init; } = [];

    /// <summary>The generated bootstrap sources (<c>BakedModBootstrap.g.cs</c> followed by the embedded host sources) in write order; empty when <see cref="BakingOptions.EnableBootstrap"/> is <c>false</c>.</summary>
    public IReadOnlyList<BakedGeneratedSource> BootstrapSources { get; init; } = [];

    /// <summary>Whether any diagnostic has <see cref="BakingSeverity.Error"/> severity.</summary>
    public bool HasErrors => this.Diagnostics.Any(diagnostic => diagnostic.Severity == BakingSeverity.Error);

    /// <summary>Modified source DLLs whose original bytes must be restored if the bake later fails or cancels.</summary>
    internal IReadOnlyList<(string Path, byte[] Original)> PublicizedFiles { get; init; } = [];
}

/// <summary>The result of invoking <c>dotnet build</c> on the emitted project.</summary>
public sealed record BakedCatalogCompileResult
{
    /// <summary>Whether the build exited with code 0 and produced the expected assembly.</summary>
    public bool Success { get; init; }

    /// <summary>The process exit code, or <c>-1</c> when the build could not be started.</summary>
    public int ExitCode { get; init; }

    /// <summary>The captured build output (stdout and stderr, normalized line endings).</summary>
    public string Output { get; init; } = string.Empty;

    /// <summary>The path of the compiled catalog assembly when the build succeeded; otherwise <c>null</c>.</summary>
    public string? AssemblyPath { get; init; }
}

/// <summary>The result of generating (and optionally compiling) a baked mod catalog.</summary>
public sealed record BakingResult
{
    /// <summary>Whether generation succeeded and, when requested, compilation succeeded.</summary>
    public bool Success { get; init; }

    /// <summary>The absolute output directory.</summary>
    public string OutputDirectory { get; init; } = string.Empty;

    /// <summary>The absolute paths of all files written, in write order.</summary>
    public IReadOnlyList<string> FilesWritten { get; init; } = [];

    /// <summary>Diagnostics produced while generating and compiling.</summary>
    public IReadOnlyList<BakingDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>The catalog manifest when generation succeeded.</summary>
    public BakedCatalogManifest? Manifest { get; init; }

    /// <summary>The absolute path of the generated catalog source file, when written.</summary>
    public string? CatalogSourcePath { get; init; }

    /// <summary>The absolute path of the generated project file, when written.</summary>
    public string? ProjectPath { get; init; }

    /// <summary>The absolute path of the generated manifest JSON file, when written.</summary>
    public string? ManifestPath { get; init; }

    /// <summary>The absolute path of the copied patch plan, when one was supplied.</summary>
    public string? PatchPlanPath { get; init; }

    /// <summary>The absolute path of the generated proxy source file (<c>GeneratedApiProxies.g.cs</c>), when written.</summary>
    public string? ApiProxySourcePath { get; init; }

    /// <summary>The absolute path of the generated proxy report (<c>api-proxies.json</c>), when written.</summary>
    public string? ApiProxyReportPath { get; init; }

    /// <summary>The absolute path of the generated bootstrap entry point source (<c>BakedModBootstrap.g.cs</c>), when written.</summary>
    public string? BootstrapSourcePath { get; init; }

    /// <summary>The absolute paths of the embedded host source files written next to the catalog, in write order; empty when the bootstrap was not emitted.</summary>
    public IReadOnlyList<string> HostSourcePaths { get; init; } = [];

    /// <summary>The compilation result when <see cref="BakingOptions.Compile"/> was set; otherwise <c>null</c>.</summary>
    public BakedCatalogCompileResult? Compile { get; init; }

    /// <summary>Whether any diagnostic has <see cref="BakingSeverity.Error"/> severity.</summary>
    public bool HasErrors => this.Diagnostics.Any(diagnostic => diagnostic.Severity == BakingSeverity.Error);

    /// <summary>Modified source DLLs whose original bytes must be restored if compilation fails or is cancelled.</summary>
    internal IReadOnlyList<(string Path, byte[] Original)> PublicizedFiles { get; init; } = [];
}
