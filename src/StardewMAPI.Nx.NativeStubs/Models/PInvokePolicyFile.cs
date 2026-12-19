namespace StardewMAPI.Nx.NativeStubs;

/// <summary>JSON shape of a policy override file. Omitted (<see langword="null"/>) fields keep the <see cref="PInvokePolicy.Default"/> values.</summary>
public sealed record PInvokePolicyFile
{
    /// <summary>Gets replacement entries for <see cref="PInvokePolicy.RealLibraries"/>.</summary>
    public IReadOnlyList<string>? RealLibraries { get; init; }

    /// <summary>Gets replacement entries for <see cref="PInvokePolicy.ExcludeSymbols"/>.</summary>
    public IReadOnlyList<string>? ExcludeSymbols { get; init; }

    /// <summary>Gets replacement entries for <see cref="PInvokePolicy.ExcludeLibraries"/>.</summary>
    public IReadOnlyList<string>? ExcludeLibraries { get; init; }

    /// <summary>Gets replacement entries for <see cref="PInvokePolicy.StubLibraryPatterns"/>.</summary>
    public IReadOnlyList<string>? StubLibraryPatterns { get; init; }

    /// <summary>Creates a policy file snapshot from an effective policy.</summary>
    /// <param name="policy">Policy to copy.</param>
    /// <returns>A policy file containing all four lists.</returns>
    public static PInvokePolicyFile FromPolicy(PInvokePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return new PInvokePolicyFile
        {
            RealLibraries = [.. policy.RealLibraries],
            ExcludeSymbols = [.. policy.ExcludeSymbols],
            ExcludeLibraries = [.. policy.ExcludeLibraries],
            StubLibraryPatterns = [.. policy.StubLibraryPatterns],
        };
    }

    /// <summary>Applies the non-null fields of this file on top of <paramref name="baseline"/>.</summary>
    /// <param name="baseline">Policy supplying defaults for omitted fields.</param>
    /// <returns>The effective policy.</returns>
    public PInvokePolicy ApplyTo(PInvokePolicy baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        return baseline with
        {
            RealLibraries = RealLibraries ?? baseline.RealLibraries,
            ExcludeSymbols = ExcludeSymbols ?? baseline.ExcludeSymbols,
            ExcludeLibraries = ExcludeLibraries ?? baseline.ExcludeLibraries,
            StubLibraryPatterns = StubLibraryPatterns ?? baseline.StubLibraryPatterns,
        };
    }
}
