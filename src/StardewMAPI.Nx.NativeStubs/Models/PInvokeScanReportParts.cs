namespace StardewMAPI.Nx.NativeStubs;

/// <summary>Aggregate counts of a P/Invoke scan and its policy classification.</summary>
/// <param name="DllFiles">Number of <c>*.dll</c> files found in the game directory (or supplied to <see cref="PInvokeScanner.ScanAssemblies"/>).</param>
/// <param name="ScannedAssemblies">Managed assemblies that were scanned.</param>
/// <param name="SkippedFiles">Files that were skipped (non-managed, runtime assemblies, unreadable or invalid images).</param>
/// <param name="SkippedNotManaged">Skipped files without a PE CLI metadata header.</param>
/// <param name="SkippedRuntimeAssemblies">Skipped managed assemblies listed as .NET runtime-pack assets in a <c>*.deps.json</c> manifest.</param>
/// <param name="ImportSites">Total number of <c>DllImport</c> declaration sites.</param>
/// <param name="UniqueSymbols">Distinct native entry point names (C symbols) across all libraries.</param>
/// <param name="Libraries">Number of raw library groups.</param>
/// <param name="StubLibraries">Library groups classified <see cref="PInvokeLibraryClassification.Stubbed"/>.</param>
/// <param name="RealLibraries">Library groups classified <see cref="PInvokeLibraryClassification.RealLibrary"/>.</param>
/// <param name="ExcludedLibraries">Library groups classified <see cref="PInvokeLibraryClassification.ExcludedLibrary"/>.</param>
/// <param name="UnmatchedLibraries">Library groups classified <see cref="PInvokeLibraryClassification.Unmatched"/>.</param>
/// <param name="StubbedSymbols">Unique symbols with disposition <see cref="PInvokeSymbolDisposition.Stub"/>.</param>
/// <param name="RealLibrarySymbols">Unique symbols with disposition <see cref="PInvokeSymbolDisposition.RealLibrary"/>.</param>
/// <param name="RealLibraryCollisionSymbols">Unique symbols with disposition <see cref="PInvokeSymbolDisposition.RealLibraryCollision"/>.</param>
/// <param name="ExcludedSymbols">Unique symbols with disposition <see cref="PInvokeSymbolDisposition.ExcludedSymbol"/>.</param>
/// <param name="ExcludedLibrarySymbols">Unique symbols with disposition <see cref="PInvokeSymbolDisposition.ExcludedLibrary"/>.</param>
/// <param name="UnmatchedSymbols">Unique symbols with disposition <see cref="PInvokeSymbolDisposition.Unmatched"/>.</param>
/// <param name="ReservedSymbols">Unique symbols with disposition <see cref="PInvokeSymbolDisposition.ReservedSymbol"/>.</param>
/// <param name="InvalidSymbolNames">Unique symbols with disposition <see cref="PInvokeSymbolDisposition.InvalidSymbolName"/>.</param>
/// <param name="Warnings">Number of entries in <see cref="PInvokeScanReport.Warnings"/>.</param>
public sealed record PInvokeReportCounts(
    int DllFiles,
    int ScannedAssemblies,
    int SkippedFiles,
    int SkippedNotManaged,
    int SkippedRuntimeAssemblies,
    int ImportSites,
    int UniqueSymbols,
    int Libraries,
    int StubLibraries,
    int RealLibraries,
    int ExcludedLibraries,
    int UnmatchedLibraries,
    int StubbedSymbols,
    int RealLibrarySymbols,
    int RealLibraryCollisionSymbols,
    int ExcludedSymbols,
    int ExcludedLibrarySymbols,
    int UnmatchedSymbols,
    int ReservedSymbols,
    int InvalidSymbolNames,
    int Warnings);

/// <summary>Identity and P/Invoke counts of one scanned managed assembly.</summary>
/// <param name="FileName">File name of the assembly on disk.</param>
/// <param name="AssemblyName">Simple assembly name from metadata.</param>
/// <param name="Version">Assembly version string.</param>
/// <param name="TargetFramework">Value of <c>TargetFrameworkAttribute</c> when present.</param>
/// <param name="ModuleVersionId">Module version id (MVID) string.</param>
/// <param name="FileSizeBytes">File size in bytes.</param>
/// <param name="ImportSites">Number of <c>DllImport</c> declaration sites in this assembly.</param>
/// <param name="UniqueSymbols">Number of distinct entry point names declared by this assembly.</param>
/// <param name="Libraries">Distinct library module names referenced by this assembly, sorted ordinally.</param>
public sealed record PInvokeScannedAssembly(
    string FileName,
    string AssemblyName,
    string Version,
    string? TargetFramework,
    string ModuleVersionId,
    long FileSizeBytes,
    int ImportSites,
    int UniqueSymbols,
    IReadOnlyList<string> Libraries);

/// <summary>A file that was not scanned, with the reason.</summary>
/// <param name="FileName">File name.</param>
/// <param name="Reason">One of <c>not-managed</c>, <c>dotnet-runtime-assembly</c>, <c>unreadable</c>, <c>invalid-managed-image</c> or <c>missing</c>.</param>
public sealed record PInvokeSkippedFile(
    string FileName,
    string Reason);
