namespace StardewMAPI.Nx.NativeStubs;

/// <summary>Options controlling <see cref="PInvokeScanner"/>.</summary>
public sealed record PInvokeScanOptions
{
    /// <summary>Gets the classification policy applied to the scan. Defaults to <see cref="PInvokePolicy.Default"/>.</summary>
    public PInvokePolicy Policy { get; init; } = PInvokePolicy.Default;

    /// <summary>
    /// Gets a value indicating whether managed assemblies listed as .NET runtime-pack assets in a <c>*.deps.json</c>
    /// manifest are scanned. Defaults to <see langword="false"/>: in a self-contained desktop publish the ~165
    /// <c>System.*</c>/<c>Microsoft.*</c> runtime assemblies are skipped so only game/third-party assemblies are scanned.
    /// </summary>
    public bool IncludeRuntimeAssemblies { get; init; }
}
