namespace StardewMAPI.Nx.NativeStubs;

/// <summary>All <c>DllImport</c> declarations that reference one module reference name (library), grouped by entry point.</summary>
/// <param name="Library">Module reference name exactly as stored in metadata (for example <c>Kernel32.dll</c> or <c>steam_api64</c>).</param>
/// <param name="CanonicalLibrary">Normalized library identity used for policy matching (lowercase, path/extension/<c>lib</c> prefix removed).</param>
/// <param name="Classification">How the active <see cref="PInvokePolicy"/> classifies this library.</param>
/// <param name="ImportCount">Total number of <c>DllImport</c> declaration sites in this library group.</param>
/// <param name="SymbolCount">Number of unique entry points (<paramref name="Symbols"/>.Count).</param>
/// <param name="StubbedSymbolCount">Number of symbols in this group with disposition <see cref="PInvokeSymbolDisposition.Stub"/>.</param>
/// <param name="Symbols">Entry-point groups sorted ordinally by <see cref="PInvokeSymbolGroup.EntryPoint"/>.</param>
public sealed record PInvokeLibraryGroup(
    string Library,
    string CanonicalLibrary,
    PInvokeLibraryClassification Classification,
    int ImportCount,
    int SymbolCount,
    int StubbedSymbolCount,
    IReadOnlyList<PInvokeSymbolGroup> Symbols);
