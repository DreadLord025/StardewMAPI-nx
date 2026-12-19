namespace StardewMAPI.Nx.NativeStubs;

/// <summary>Options for generating C link stubs from a P/Invoke scan report.</summary>
public sealed record StubGenerationOptions
{
    /// <summary>
    /// Gets the classification/generation policy. Defaults to <see cref="PInvokePolicy.Default"/>.
    /// The generator re-evaluates the report's imports with this policy, so it may differ from the policy used for the scan.
    /// </summary>
    public PInvokePolicy Policy { get; init; } = PInvokePolicy.Default;

    /// <summary>
    /// Gets a value indicating whether symbols declared by real-linked libraries are also stubbed.
    /// Defaults to <see langword="false"/>; when <see langword="true"/> real-library declarations become stub targets
    /// (useful for link experiments where the real static libraries are not linked yet).
    /// </summary>
    public bool IncludeRealLibrarySymbols { get; init; }

    /// <summary>
    /// Gets an optional free-text header comment embedded in the generated <c>pinvoke_stubs.c</c>/<c>.h</c> file headers.
    /// Multi-line text is supported; <c>*/</c> sequences are neutralized. When <see langword="null"/> a default note is used.
    /// </summary>
    public string? HeaderComment { get; init; }
}
