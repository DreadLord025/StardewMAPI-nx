namespace StardewMAPI.Nx.ContentReaders;

/// <summary>Result of generating <c>GeneratedContentReaders.g.cs</c> and <c>ContentReaders.csproj</c>.</summary>
public sealed record ContentReadersReport
{
    /// <summary>Gets the report schema identifier.</summary>
    public string Schema { get; init; } = "stardewmapi-nx.content-readers/1";

    /// <summary>Gets the generator name.</summary>
    public string Generator { get; init; } = ContentReadersGenerator.GeneratorName;

    /// <summary>Gets the generator version.</summary>
    public string GeneratorVersion { get; init; } = ContentReadersGenerator.GeneratorVersion;

    /// <summary>Gets the scanned content root, when the input came from XNB scan data.</summary>
    public string? ContentRoot { get; init; }

    /// <summary>Gets the distinct XNB reader-string count (the lookup keys checked against <c>typeCreators</c>).</summary>
    public required int ReaderStringsTotal { get; init; }

    /// <summary>Gets the distinct reader type-name count (assembly qualification and generic arguments stripped).</summary>
    public required int ReaderTypeNamesTotal { get; init; }

    /// <summary>Gets how many distinct reader strings are registered by the generated <c>Register()</c> method (generic, baked and direct readers).</summary>
    public required int RegisteredReaderStrings { get; init; }

    /// <summary>Gets how many distinct reader strings exactly match a creator MonoGame 3.8.6.1 pre-registers itself.</summary>
    public required int PreRegisteredReaderStrings { get; init; }

    /// <summary>Gets how many distinct reader strings are covered either by the generated registrations or by MonoGame's own pre-registered creators.</summary>
    public required int MappedReaderStrings { get; init; }

    /// <summary>Gets how many distinct reader strings are left to MonoGame's reflection fallback.</summary>
    public required int UnmappedReaderStrings { get; init; }

    /// <summary>Gets how many distinct reader type names are covered by a generated registration or by MonoGame's own pre-registered creators.</summary>
    public required int MappedReaderTypeNames { get; init; }

    /// <summary>Gets how many distinct reader type names are left to MonoGame's reflection fallback.</summary>
    public required int UnmappedReaderTypeNames { get; init; }

    /// <summary>Gets counts grouped by <see cref="ContentReaderStrategy"/> name.</summary>
    public IReadOnlyList<ContentReaderCountEntry> StrategyCounts { get; init; } = [];

    /// <summary>Gets every distinct reader string and its mapping, sorted by reader string (ordinal).</summary>
    public IReadOnlyList<ContentReaderMapping> Mappings { get; init; } = [];

    /// <summary>Gets a small sample of registered keys for quick inspection.</summary>
    public IReadOnlyList<string> KeySamples { get; init; } = [];

    /// <summary>Gets the reader strings that are not covered by a generated or built-in creator.</summary>
    public IReadOnlyList<ContentReaderMapping> Unmapped { get; init; } = [];

    /// <summary>Gets generation warnings (unmapped reader strings, unsupported texture formats, missing optional references).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Gets the emitted target framework.</summary>
    public required string TargetFramework { get; init; }

    /// <summary>Gets the emitted assembly name.</summary>
    public required string AssemblyName { get; init; }

    /// <summary>Gets the emitted root namespace.</summary>
    public required string Namespace { get; init; }

    /// <summary>Gets the absolute path of the emitted <c>GeneratedContentReaders.g.cs</c>.</summary>
    public string? SourcePath { get; init; }

    /// <summary>Gets the absolute path of the emitted <c>ContentReaders.csproj</c>.</summary>
    public string? ProjectPath { get; init; }

    /// <summary>Gets the referenced assemblies recorded in the emitted project, in reference order.</summary>
    public IReadOnlyList<string> ReferencedAssemblies { get; init; } = [];

    /// <summary>Gets the compiled assembly metadata when the CLI built the project; otherwise <see langword="null"/>.</summary>
    public ContentReadersCompiledAssembly? CompiledAssembly { get; init; }
}

/// <summary>In-memory result of <see cref="ContentReadersGenerator.Generate"/> (the generated files are also written to the output directory).</summary>
public sealed record ContentReadersGenerationResult
{
    /// <summary>Gets a value indicating whether generation succeeded (no errors).</summary>
    public bool Success => Errors.Count == 0;

    /// <summary>Gets fatal validation or I/O errors; generation produced no outputs when non-empty.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>Gets non-fatal warnings (also recorded in <see cref="Report"/>).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Gets the generation report, when generation reached the mapping stage.</summary>
    public ContentReadersReport? Report { get; init; }

    /// <summary>Gets the generated <c>GeneratedContentReaders.g.cs</c> source text, when generation succeeded.</summary>
    public string? Source { get; init; }

    /// <summary>Gets the generated <c>ContentReaders.csproj</c> project text, when generation succeeded.</summary>
    public string? Project { get; init; }

    /// <summary>Gets the absolute path of the written source file, when generation succeeded.</summary>
    public string? SourcePath { get; init; }

    /// <summary>Gets the absolute path of the written project file, when generation succeeded.</summary>
    public string? ProjectPath { get; init; }
}
