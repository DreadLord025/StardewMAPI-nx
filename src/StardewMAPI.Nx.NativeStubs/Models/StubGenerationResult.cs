namespace StardewMAPI.Nx.NativeStubs;

/// <summary>Result of rendering stubs in memory (no files written).</summary>
/// <param name="SourceText">Contents of <c>pinvoke_stubs.c</c> (LF line endings).</param>
/// <param name="HeaderText">Contents of <c>pinvoke_stubs.h</c> (LF line endings).</param>
/// <param name="StubCount">Number of unique stub functions emitted.</param>
/// <param name="StubLibraryCount">Number of distinct libraries that contribute at least one stub.</param>
/// <param name="SpecialSymbols">Special-symbol records for the effective generation options.</param>
/// <param name="Report">Scan report refreshed with the effective policy/options so its dispositions match the rendered stubs.</param>
public sealed record StubRenderResult(
    string SourceText,
    string HeaderText,
    int StubCount,
    int StubLibraryCount,
    IReadOnlyList<SpecialSymbol> SpecialSymbols,
    PInvokeScanReport Report);

/// <summary>Result of writing the generated stub files and JSON report to an output directory.</summary>
/// <param name="OutputDirectory">Full path of the output directory.</param>
/// <param name="SourceFilePath">Full path of the written <c>pinvoke_stubs.c</c>.</param>
/// <param name="HeaderFilePath">Full path of the written <c>pinvoke_stubs.h</c>.</param>
/// <param name="ReportFilePath">Full path of the written <c>pinvoke-report.json</c>.</param>
/// <param name="StubCount">Number of unique stub functions emitted.</param>
/// <param name="StubLibraryCount">Number of distinct libraries that contribute at least one stub.</param>
/// <param name="SpecialSymbols">Special-symbol records for the effective generation options.</param>
/// <param name="Report">Scan report refreshed with the effective policy/options so its dispositions match the generated stubs.</param>
public sealed record StubGenerationResult(
    string OutputDirectory,
    string SourceFilePath,
    string HeaderFilePath,
    string ReportFilePath,
    int StubCount,
    int StubLibraryCount,
    IReadOnlyList<SpecialSymbol> SpecialSymbols,
    PInvokeScanReport Report);
