namespace StardewMAPI.Nx.NativeStubs;

/// <summary>Composes report counts and merged warning lists shared by the scanner and the generator.</summary>
internal static class PInvokeReportComposer
{
    public static PInvokeReportCounts CreateCounts(
        int dllFiles,
        int scannedAssemblies,
        int skippedFiles,
        int skippedNotManaged,
        int skippedRuntimeAssemblies,
        PInvokeAnalysis analysis,
        int warningCount) =>
        new(
            dllFiles,
            scannedAssemblies,
            skippedFiles,
            skippedNotManaged,
            skippedRuntimeAssemblies,
            analysis.ImportSites,
            analysis.UniqueSymbols,
            analysis.Libraries.Count,
            analysis.StubLibraries,
            analysis.RealLibraries,
            analysis.ExcludedLibraries,
            analysis.UnmatchedLibraries,
            analysis.StubbedSymbols,
            analysis.RealLibrarySymbols,
            analysis.RealLibraryCollisionSymbols,
            analysis.ExcludedSymbols,
            analysis.ExcludedLibrarySymbols,
            analysis.UnmatchedSymbols,
            analysis.ReservedSymbols,
            analysis.InvalidSymbolNames,
            warningCount);

    public static int CountSkipped(IReadOnlyList<PInvokeSkippedFile> skipped, string reason) =>
        skipped.Count(file => string.Equals(file.Reason, reason, StringComparison.Ordinal));
}
