namespace StardewMAPI.Nx.NativeStubs;

/// <summary>Classification of a symbol that is not a plain direct stub (exclusion, collision or C identifier rewrite).</summary>
public enum SpecialSymbolKind
{
    /// <summary>The ELF symbol name is kept but the C identifier is mangled and bound with <c>__asm__("symbol")</c>.</summary>
    Aliased,

    /// <summary>Resolved by a real-linked library; not stubbed.</summary>
    RealLibrary,

    /// <summary>Declared by a real-linked library and a stub-target library; the stub is suppressed.</summary>
    RealLibraryCollision,

    /// <summary>Excluded by <see cref="PInvokePolicy.ExcludeSymbols"/>.</summary>
    ExcludedSymbol,

    /// <summary>Only declared by libraries classified <see cref="PInvokeLibraryClassification.ExcludedLibrary"/>.</summary>
    ExcludedLibrary,

    /// <summary>Only declared by libraries that did not match <see cref="PInvokePolicy.StubLibraryPatterns"/>.</summary>
    UnmatchedLibrary,

    /// <summary>A launcher/CRT-critical symbol name that is refused for stubbing.</summary>
    ReservedSymbol,

    /// <summary>A symbol name containing characters that cannot be represented in ELF/GNU as; skipped.</summary>
    InvalidElfName,
}

/// <summary>Record of a symbol that needs special handling beyond a plain C stub.</summary>
/// <param name="Symbol">Native entry point / ELF symbol name.</param>
/// <param name="StubIdentifier">Emitted C identifier for <see cref="SpecialSymbolKind.Aliased"/> symbols, otherwise <see langword="null"/>.</param>
/// <param name="Kind">Why the symbol is special.</param>
/// <param name="Libraries">Declaring library module names, sorted ordinally.</param>
/// <param name="Reason">Human-readable explanation.</param>
public sealed record SpecialSymbol(
    string Symbol,
    string? StubIdentifier,
    SpecialSymbolKind Kind,
    IReadOnlyList<string> Libraries,
    string Reason);
