namespace StardewMAPI.Nx.NativeStubs;

/// <summary>Complete result of a P/Invoke scan: counts, per-library groups, cross-library collisions, warnings and special symbols.</summary>
/// <param name="GameDirectory">Full path of the scanned game directory, or <see langword="null"/> when assemblies were supplied explicitly.</param>
/// <param name="ScannedAtUtc">UTC timestamp when the scan started.</param>
/// <param name="ScanDurationMs">Scan duration in milliseconds.</param>
/// <param name="Policy">Policy used to classify libraries and symbols.</param>
/// <param name="Counts">Aggregate counts.</param>
/// <param name="Assemblies">Scanned managed assemblies in deterministic file-name order.</param>
/// <param name="SkippedFiles">Skipped files in deterministic order (file-name order for directory scans, input order for explicit lists).</param>
/// <param name="Libraries">Per-library groups sorted ordinally by raw library name.</param>
/// <param name="Collisions">Symbols declared by more than one raw library, sorted ordinally by symbol.</param>
/// <param name="Warnings">Non-fatal findings sorted by kind, symbol and library.</param>
/// <param name="SpecialSymbols">Exclusions, suppressed symbols and C-identifier rewrites, sorted ordinally by symbol.</param>
public sealed record PInvokeScanReport(
    string? GameDirectory,
    DateTimeOffset ScannedAtUtc,
    double ScanDurationMs,
    PInvokePolicy Policy,
    PInvokeReportCounts Counts,
    IReadOnlyList<PInvokeScannedAssembly> Assemblies,
    IReadOnlyList<PInvokeSkippedFile> SkippedFiles,
    IReadOnlyList<PInvokeLibraryGroup> Libraries,
    IReadOnlyList<PInvokeSymbolCollision> Collisions,
    IReadOnlyList<PInvokeWarning> Warnings,
    IReadOnlyList<SpecialSymbol> SpecialSymbols);
