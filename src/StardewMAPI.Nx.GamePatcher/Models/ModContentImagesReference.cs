namespace StardewMAPI.Nx.GamePatcher;

/// <summary>Verified reference to a compiled <c>StardewMAPI.Nx.ModContent.dll</c> used by the <c>use-managed-mod-content-images</c> pass.</summary>
public sealed record ModContentImagesReference
{
    /// <summary>Gets the absolute path of the supplied <c>StardewMAPI.Nx.ModContent.dll</c>.</summary>
    public required string AssemblyPath { get; init; }

    /// <summary>Gets the simple assembly name of the supplied assembly (<c>StardewMAPI.Nx.ModContent</c>).</summary>
    public required string AssemblyName { get; init; }

    /// <summary>Gets the assembly version recorded in the supplied assembly.</summary>
    public required Version AssemblyVersion { get; init; }

    /// <summary>Gets the lowercase SHA-256 hash of the supplied assembly bytes.</summary>
    public required string Sha256 { get; init; }

    /// <summary>Gets the full type name of the managed image helper class (<c>StardewMAPI.Nx.ModContent.ModContentImages</c>).</summary>
    public required string TypeName { get; init; }

    /// <summary>Gets the name of the static decode method (<c>LoadRawImageData</c>).</summary>
    public required string MethodName { get; init; }
}
