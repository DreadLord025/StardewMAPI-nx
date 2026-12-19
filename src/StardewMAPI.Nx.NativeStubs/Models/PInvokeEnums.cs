namespace StardewMAPI.Nx.NativeStubs;

/// <summary>How a library group is treated by the active <see cref="PInvokePolicy"/>.</summary>
public enum PInvokeLibraryClassification
{
    /// <summary>The library's imports are link-stub targets.</summary>
    Stubbed,

    /// <summary>The library resolves against a real statically linked library; its symbols are not stubbed.</summary>
    RealLibrary,

    /// <summary>The library is ignored by <see cref="PInvokePolicy.ExcludeLibraries"/>; its symbols are not stubbed.</summary>
    ExcludedLibrary,

    /// <summary>The library did not match <see cref="PInvokePolicy.StubLibraryPatterns"/> and no other rule applies.</summary>
    Unmatched,
}

/// <summary>What the scanner/generator does with one unique native entry point (C symbol).</summary>
public enum PInvokeSymbolDisposition
{
    /// <summary>A stub is emitted for the symbol.</summary>
    Stub,

    /// <summary>The symbol resolves against a real-linked library; no stub is emitted.</summary>
    RealLibrary,

    /// <summary>The symbol is declared by both a real-linked library and a stub-target library; the stub is suppressed to avoid a duplicate definition.</summary>
    RealLibraryCollision,

    /// <summary>The symbol is listed in <see cref="PInvokePolicy.ExcludeSymbols"/>; no stub is emitted.</summary>
    ExcludedSymbol,

    /// <summary>The symbol is only declared by libraries classified <see cref="PInvokeLibraryClassification.ExcludedLibrary"/>; no stub is emitted.</summary>
    ExcludedLibrary,

    /// <summary>The symbol is only declared by libraries that are not stub targets; no stub is emitted.</summary>
    Unmatched,

    /// <summary>The symbol is a launcher/CRT-critical name the generator refuses to stub.</summary>
    ReservedSymbol,

    /// <summary>The symbol name cannot be represented in an ELF/GNU as symbol table; no stub is emitted.</summary>
    InvalidSymbolName,
}
