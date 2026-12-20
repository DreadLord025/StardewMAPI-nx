using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.ContentReaders;

/// <summary>How one XNB reader-table string is handled by the generated <c>ContentReaders.dll</c>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ContentReaderStrategy>))]
public enum ContentReaderStrategy
{
    /// <summary>The string exactly matches a key MonoGame 3.8.6.1 pre-registers in its own static constructor; nothing is emitted.</summary>
    MonoGamePreRegistered,

    /// <summary>The string names a public MonoGame generic reader; a closed <c>new Reader&lt;...&gt;()</c> creator is emitted.</summary>
    MonoGameGenericReader,

    /// <summary>The string names a MonoGame reader whose real class is internal; a public baked replacement reader is emitted.</summary>
    BakedMonoGameReader,

    /// <summary>The string names a public external reader (xTile, BmFont, game or mod); a direct <c>new Reader()</c> creator is emitted.</summary>
    DirectReader,

    /// <summary>The string could not be mapped safely and is left to MonoGame's reflection fallback.</summary>
    Unmapped,
}

/// <summary>One distinct XNB reader-table string and how the generator handles it.</summary>
public sealed record ContentReaderMapping
{
    /// <summary>Gets the exact reader string stored in the XNB file (the <c>ContentTypeReaderManager.typeCreators</c> lookup key).</summary>
    public required string ReaderString { get; init; }

    /// <summary>Gets the reader type name with the assembly qualification stripped (for example <c>Microsoft.Xna.Framework.Content.DictionaryReader`2</c>).</summary>
    public required string ReaderTypeName { get; init; }

    /// <summary>Gets how the reader string is handled.</summary>
    public required ContentReaderStrategy Strategy { get; init; }

    /// <summary>Gets the emitted creation expression (for example <c>new global::Microsoft.Xna.Framework.Content.DictionaryReader&lt;string, string&gt;()</c>), or <see langword="null"/> when nothing is emitted.</summary>
    public string? CreationExpression { get; init; }

    /// <summary>Gets the rendered C# type arguments of a generic reader, when any.</summary>
    public IReadOnlyList<string> TypeArguments { get; init; } = [];

    /// <summary>Gets the reason a reader string was left unmapped; otherwise <see langword="null"/>.</summary>
    public string? Reason { get; init; }
}

/// <summary>A named count used in content-reader generation reports.</summary>
/// <param name="Key">The counted category (for example a reader strategy name).</param>
/// <param name="Count">How many entries matched the category.</param>
public sealed record ContentReaderCountEntry(string Key, int Count);

/// <summary>Metadata about the compiled <c>ContentReaders.dll</c> produced with <c>--compile</c>.</summary>
public sealed record ContentReadersCompiledAssembly
{
    /// <summary>Gets the absolute path of the copied assembly next to the generated project.</summary>
    public required string Path { get; init; }

    /// <summary>Gets the assembly file name (<c>ContentReaders.dll</c>).</summary>
    public required string FileName { get; init; }

    /// <summary>Gets the assembly size in bytes.</summary>
    public required long SizeBytes { get; init; }

    /// <summary>Gets the lowercase SHA-256 hash of the assembly bytes.</summary>
    public required string Sha256 { get; init; }

    /// <summary>Gets the target framework the project was built for.</summary>
    public required string TargetFramework { get; init; }

    /// <summary>Gets the build configuration (for example <c>Release</c>).</summary>
    public required string Configuration { get; init; }
}
