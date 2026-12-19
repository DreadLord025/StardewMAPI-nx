namespace StardewMAPI.Nx.NativeStubs;

/// <summary>All <c>DllImport</c> declarations of one native entry point inside one library group (grouped by library + entry point).</summary>
/// <param name="Library">Module reference name exactly as stored in metadata.</param>
/// <param name="EntryPoint">Native entry point (C symbol name) called by every import in this group.</param>
/// <param name="ReturnType">Managed return type of the first declaration in <paramref name="Imports"/> (deterministic metadata order).</param>
/// <param name="ParameterTypes">Managed parameter types of the first declaration in <paramref name="Imports"/>.</param>
/// <param name="Disposition">What the active policy/options do with this native symbol.</param>
/// <param name="ImporterCount">Number of declaration sites in <paramref name="Imports"/>.</param>
/// <param name="Imports">Every declaration site for this library and entry point, in deterministic scan order.</param>
public sealed record PInvokeSymbolGroup(
    string Library,
    string EntryPoint,
    string ReturnType,
    IReadOnlyList<string> ParameterTypes,
    PInvokeSymbolDisposition Disposition,
    int ImporterCount,
    IReadOnlyList<PInvokeImport> Imports);
