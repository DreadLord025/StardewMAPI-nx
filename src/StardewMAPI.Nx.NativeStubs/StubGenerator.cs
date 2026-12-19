using System.Text;

namespace StardewMAPI.Nx.NativeStubs;

/// <summary>
/// Generates deterministic <c>pinvoke_stubs.c</c>, <c>pinvoke_stubs.h</c> and <c>pinvoke-report.json</c> files
/// with one no-argument <c>uintptr_t</c> stub per unique stubbed native symbol.
/// </summary>
/// <remarks>
/// Output is sorted ordinally by primary library and then by symbol, line endings are always LF, and no
/// timestamps are embedded in the C files, so identical inputs and options produce byte-identical stubs.
/// </remarks>
public static class StubGenerator
{
    /// <summary>File name of the generated C source.</summary>
    public const string SourceFileName = "pinvoke_stubs.c";

    /// <summary>File name of the generated C header with stub prototypes.</summary>
    public const string HeaderFileName = "pinvoke_stubs.h";

    /// <summary>File name of the generated JSON report.</summary>
    public const string ReportFileName = "pinvoke-report.json";

    /// <summary>
    /// Renders stub source, header and a refreshed report in memory without writing files.
    /// </summary>
    /// <param name="report">Scan report whose imports are re-evaluated with <paramref name="options"/>.</param>
    /// <param name="options">Generation options; defaults are used when <see langword="null"/>.</param>
    /// <returns>The rendered texts, stub count, special symbols and the refreshed report.</returns>
    public static StubRenderResult Render(PInvokeScanReport report, StubGenerationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        options ??= new StubGenerationOptions();

        PInvokeImport[] imports = [.. report.Libraries.SelectMany(library => library.Symbols).SelectMany(symbol => symbol.Imports)];
        PInvokeAnalysis analysis = PInvokeAnalyzer.Analyze(imports, options.Policy, options.IncludeRealLibrarySymbols);

        PInvokeWarning[] fileWarnings =
        [
            .. report.Warnings.Where(warning => warning.Kind is PInvokeWarningKind.InvalidManagedImage or PInvokeWarningKind.RuntimeManifest),
        ];
        IReadOnlyList<PInvokeWarning> warnings = PInvokeAnalyzer.SortWarnings(analysis.Warnings.Concat(fileWarnings));
        PInvokeReportCounts counts = PInvokeReportComposer.CreateCounts(
            report.Counts.DllFiles,
            report.Counts.ScannedAssemblies,
            report.Counts.SkippedFiles,
            report.Counts.SkippedNotManaged,
            report.Counts.SkippedRuntimeAssemblies,
            analysis,
            warnings.Count);
        PInvokeScanReport refreshed = report with
        {
            Policy = options.Policy,
            Counts = counts,
            Libraries = analysis.Libraries,
            Collisions = analysis.Collisions,
            Warnings = warnings,
            SpecialSymbols = analysis.SpecialSymbols,
        };

        string sourceText = CStubRenderer.RenderSource(refreshed, analysis.StubTargets, analysis.StubLibraryCount, options);
        string headerText = CStubRenderer.RenderHeader(refreshed, analysis.StubTargets, analysis.StubLibraryCount, options);

        return new StubRenderResult(
            sourceText,
            headerText,
            analysis.StubTargets.Count,
            analysis.StubLibraryCount,
            analysis.SpecialSymbols,
            refreshed);
    }

    /// <summary>
    /// Generates stubs and writes <c>pinvoke_stubs.c</c>, <c>pinvoke_stubs.h</c> and <c>pinvoke-report.json</c>
    /// into <paramref name="outputDirectory"/> (creating it when needed).
    /// </summary>
    /// <param name="report">Scan report whose imports are re-evaluated with <paramref name="options"/>.</param>
    /// <param name="outputDirectory">Directory that receives the generated files.</param>
    /// <param name="options">Generation options; defaults are used when <see langword="null"/>.</param>
    /// <returns>Paths, counts, special symbols and the refreshed report.</returns>
    /// <exception cref="ArgumentException"><paramref name="outputDirectory"/> is blank.</exception>
    public static StubGenerationResult Generate(PInvokeScanReport report, string outputDirectory, StubGenerationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);

        StubRenderResult rendered = Render(report, options);
        string fullOutputDirectory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(fullOutputDirectory);

        string sourcePath = Path.Combine(fullOutputDirectory, SourceFileName);
        string headerPath = Path.Combine(fullOutputDirectory, HeaderFileName);
        string reportPath = Path.Combine(fullOutputDirectory, ReportFileName);
        var result = new StubGenerationResult(
            fullOutputDirectory,
            sourcePath,
            headerPath,
            reportPath,
            rendered.StubCount,
            rendered.StubLibraryCount,
            rendered.SpecialSymbols,
            rendered.Report);

        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        File.WriteAllText(sourcePath, rendered.SourceText, utf8NoBom);
        File.WriteAllText(headerPath, rendered.HeaderText, utf8NoBom);
        NativeStubsJson.WriteFile(reportPath, result);
        return result;
    }
}
