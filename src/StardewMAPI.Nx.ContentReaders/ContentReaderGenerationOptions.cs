using StardewMAPI.Nx.Xnb;

namespace StardewMAPI.Nx.ContentReaders;

/// <summary>Options controlling one <see cref="ContentReadersGenerator.Generate"/> run.</summary>
public sealed record ContentReaderGenerationOptions
{
    /// <summary>Gets the full XNB reader-table strings collected from the content (distinct duplicates are merged).</summary>
    public required IReadOnlyList<string> ReaderStrings { get; init; }

    /// <summary>Gets the absolute path of the managed <c>MonoGame.Framework.dll</c> to compile and validate against (the 3.8.6.1 compat build).</summary>
    public required string MonoGameAssemblyPath { get; init; }

    /// <summary>Gets the absolute paths of the game reference assemblies (<c>StardewValley.GameData.dll</c>, <c>xTile.dll</c>, <c>BmFont.dll</c>, <c>Stardew Valley.dll</c>).</summary>
    public IReadOnlyList<string> ReferenceAssemblyPaths { get; init; } = [];

    /// <summary>Gets the directory that receives <c>GeneratedContentReaders.g.cs</c> and <c>ContentReaders.csproj</c>.</summary>
    public required string OutputDirectory { get; init; }

    /// <summary>Gets the target framework of the emitted project (default <c>net8.0</c>, matching the game-loaded baking projects).</summary>
    public string TargetFramework { get; init; } = "net8.0";

    /// <summary>Gets the simple assembly name of the emitted project (default <c>ContentReaders</c>).</summary>
    public string AssemblyName { get; init; } = "ContentReaders";

    /// <summary>Gets the root namespace of the emitted registration class (default <c>StardewMAPI.Nx.ContentReaders</c>).</summary>
    public string Namespace { get; init; } = "StardewMAPI.Nx.ContentReaders";

    /// <summary>Gets the optional texture surface-format counts from the content scan, used to warn about formats the baked Texture2D reader cannot decode.</summary>
    public IReadOnlyList<XnbCountEntry>? TextureFormats { get; init; }

    /// <summary>Gets the optional scanned content root (informational only; recorded in the report).</summary>
    public string? ContentRoot { get; init; }
}
