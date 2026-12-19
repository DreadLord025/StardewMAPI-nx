using System.Globalization;

namespace StardewMAPI.Nx.NativeStubs.Cli;

/// <summary>Human-readable table and summary output for scan and generate commands.</summary>
internal static class CliReportPrinter
{
    private const int WarningDetailLimit = 15;

    public static void PrintScan(PInvokeScanReport report, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(output);

        output.WriteLine(Invariant($"P/Invoke scan: {report.GameDirectory ?? "(explicit assemblies)"}"));
        PrintCounts(report, output);
        output.WriteLine(Invariant($"Policy: realLibraries=[{string.Join(", ", report.Policy.RealLibraries)}] excludeLibraries=[{string.Join(", ", report.Policy.ExcludeLibraries)}] excludeSymbols=[{string.Join(", ", report.Policy.ExcludeSymbols)}] stubLibraryPatterns=[{string.Join(", ", report.Policy.StubLibraryPatterns)}]"));
        output.WriteLine(Invariant($"Scan time: {report.ScannedAtUtc:O} ({report.ScanDurationMs.ToString("0.###", CultureInfo.InvariantCulture)} ms)"));
        output.WriteLine();
        PrintLibraryTable(report, output);
        output.WriteLine();
        PrintCollisions(report.Collisions, output);
        output.WriteLine();
        PrintWarnings(report.Warnings, output);
    }

    public static void PrintGeneration(string gameDirectory, StubGenerationResult result, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(output);

        PInvokeScanReport report = result.Report;
        output.WriteLine(Invariant($"P/Invoke stub generation: {gameDirectory} -> {result.OutputDirectory}"));
        PrintCounts(report, output);
        output.WriteLine(Invariant($"Stubs: {result.StubCount} unique symbols from {result.StubLibraryCount} libraries; {report.Counts.UniqueSymbols - result.StubCount} symbols not stubbed"));
        output.WriteLine(Invariant($"Special symbols: {result.SpecialSymbols.Count}"));
        foreach (SpecialSymbol special in result.SpecialSymbols)
        {
            output.WriteLine(Invariant($"  [{special.Kind}] {special.Symbol}: {special.Reason}"));
        }

        output.WriteLine();
        PrintCollisions(report.Collisions, output);
        output.WriteLine();
        PrintWarnings(report.Warnings, output);
        output.WriteLine();
        output.WriteLine("Files:");
        output.WriteLine(Invariant($"  {result.SourceFilePath}"));
        output.WriteLine(Invariant($"  {result.HeaderFilePath}"));
        output.WriteLine(Invariant($"  {result.ReportFilePath}"));
    }

    private static void PrintCounts(PInvokeScanReport report, TextWriter output)
    {
        PInvokeReportCounts counts = report.Counts;
        int otherSkipped = counts.SkippedFiles - counts.SkippedNotManaged - counts.SkippedRuntimeAssemblies;
        output.WriteLine(Invariant($"Assemblies: {counts.ScannedAssemblies} managed scanned, {counts.SkippedFiles} skipped of {counts.DllFiles} DLL files ({counts.SkippedNotManaged} not managed, {counts.SkippedRuntimeAssemblies} .NET runtime, {otherSkipped} other)"));
        output.WriteLine(Invariant($"Imports: {counts.ImportSites} declaration sites, {counts.UniqueSymbols} unique symbols, {counts.Libraries} libraries"));
        output.WriteLine(Invariant($"Classification: {counts.StubbedSymbols} stubbed, {counts.RealLibrarySymbols} real-library, {counts.RealLibraryCollisionSymbols} real-collision, {counts.ExcludedSymbols} excluded-symbol, {counts.ExcludedLibrarySymbols} excluded-library, {counts.UnmatchedSymbols} unmatched, {counts.ReservedSymbols} reserved, {counts.InvalidSymbolNames} invalid-name"));
    }

    private static void PrintLibraryTable(PInvokeScanReport report, TextWriter output)
    {
        if (report.Libraries.Count == 0)
        {
            output.WriteLine("Libraries (0):");
            return;
        }

        int libraryWidth = Math.Max("library".Length, report.Libraries.Max(group => group.Library.Length));
        int canonicalWidth = Math.Max("canonical".Length, report.Libraries.Max(group => group.CanonicalLibrary.Length));
        int classWidth = Math.Max("class".Length, report.Libraries.Max(group => group.Classification.ToString().Length));

        output.WriteLine(Invariant($"Libraries ({report.Libraries.Count}):"));
        output.WriteLine(Invariant($"  {"library".PadRight(libraryWidth)}  {"canonical".PadRight(canonicalWidth)}  {"class".PadRight(classWidth)}  {"importers",9}  {"symbols",7}  {"stubbed",7}"));
        foreach (PInvokeLibraryGroup group in report.Libraries
            .OrderByDescending(item => item.ImportCount)
            .ThenBy(item => item.Library, StringComparer.Ordinal))
        {
            output.WriteLine(Invariant($"  {group.Library.PadRight(libraryWidth)}  {group.CanonicalLibrary.PadRight(canonicalWidth)}  {group.Classification.ToString().PadRight(classWidth)}  {group.ImportCount,9}  {group.SymbolCount,7}  {group.StubbedSymbolCount,7}"));
        }

        PInvokeReportCounts counts = report.Counts;
        output.WriteLine(Invariant($"  {"TOTAL".PadRight(libraryWidth)}  {string.Empty.PadRight(canonicalWidth)}  {string.Empty.PadRight(classWidth)}  {counts.ImportSites,9}  {counts.UniqueSymbols,7}  {counts.StubbedSymbols,7}"));
    }

    private static void PrintCollisions(IReadOnlyList<PInvokeSymbolCollision> collisions, TextWriter output)
    {
        output.WriteLine(Invariant($"Collisions across libraries ({collisions.Count}):"));
        if (collisions.Count == 0)
        {
            output.WriteLine("  (none)");
            return;
        }

        foreach (PInvokeSymbolCollision collision in collisions)
        {
            output.WriteLine(Invariant($"  {collision.Symbol} [{collision.Disposition}] <- {string.Join(", ", collision.Libraries)}"));
        }
    }

    private static void PrintWarnings(IReadOnlyList<PInvokeWarning> warnings, TextWriter output)
    {
        output.WriteLine(Invariant($"Warnings ({warnings.Count}):"));
        if (warnings.Count == 0)
        {
            output.WriteLine("  (none)");
            return;
        }

        IEnumerable<string> counts = warnings
            .GroupBy(warning => warning.Kind)
            .OrderBy(group => group.Key)
            .Select(group => FormattableString.Invariant($"{group.Key}: {group.Count()}"));
        output.WriteLine(Invariant($"  {string.Join(", ", counts)}"));
        foreach (PInvokeWarning warning in warnings.Take(WarningDetailLimit))
        {
            output.WriteLine(Invariant($"  [{warning.Kind}] {warning.Symbol}: {warning.Message}"));
        }

        if (warnings.Count > WarningDetailLimit)
        {
            output.WriteLine(Invariant($"  ... {warnings.Count - WarningDetailLimit} more warnings (see JSON report)"));
        }
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
