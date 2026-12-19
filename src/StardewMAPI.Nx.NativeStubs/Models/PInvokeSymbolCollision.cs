namespace StardewMAPI.Nx.NativeStubs;

/// <summary>A native entry point declared by more than one raw library module name (same C symbol across libraries).</summary>
/// <param name="Symbol">The shared entry point / C symbol name.</param>
/// <param name="Libraries">Declaring library module names, sorted ordinally.</param>
/// <param name="Importers">Distinct importer identities (<c>Assembly!Type::Method</c>) in deterministic order.</param>
/// <param name="Disposition">What the active policy/options do with the shared symbol.</param>
public sealed record PInvokeSymbolCollision(
    string Symbol,
    IReadOnlyList<string> Libraries,
    IReadOnlyList<string> Importers,
    PInvokeSymbolDisposition Disposition);
