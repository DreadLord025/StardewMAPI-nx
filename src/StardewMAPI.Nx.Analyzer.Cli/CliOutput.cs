using System.Globalization;
using System.Text;
using StardewMAPI.Nx.Analyzer.Models;

namespace StardewMAPI.Nx.Analyzer.Cli;

internal static class CliOutput
{
    private static readonly string[] Headers =
    [
        "Compatibility",
        "Assembly",
        "Mods",
        "Entry",
        "Harmony attr/dyn",
        "Issues E/W/I",
    ];

    public static string FormatTable(IReadOnlyList<ModAnalysisReport> reports)
    {
        var rows = reports.Select(BuildRow).ToList();
        var widths = new int[Headers.Length];
        for (var column = 0; column < Headers.Length; column++)
        {
            widths[column] = Headers[column].Length;
            foreach (var row in rows)
            {
                widths[column] = Math.Max(widths[column], row[column].Length);
            }
        }

        var builder = new StringBuilder();
        AppendRow(builder, Headers, widths);
        builder.AppendLine(string.Join("-+-", widths.Select(width => new string('-', width))));
        foreach (var row in rows)
        {
            AppendRow(builder, row, widths);
        }

        return builder.ToString().TrimEnd();
    }

    public static void WriteIssueDetails(TextWriter writer, IReadOnlyList<ModAnalysisReport> reports)
    {
        foreach (var report in reports)
        {
            if (report.Issues.Count == 0)
            {
                continue;
            }

            var displayName = report.AssemblyName ?? Path.GetFileName(report.AssemblyPath);
            writer.WriteLine();
            writer.WriteLine($"{displayName} [{report.CompatibilityLevel}] - {report.AssemblyPath}");
            foreach (var issue in report.Issues)
            {
                writer.WriteLine($"  [{issue.Severity}] {issue.Code}: {issue.Message}");
            }
        }
    }

    private static string[] BuildRow(ModAnalysisReport report)
    {
        var concreteModCount = report.ModTypes.Count(type => !type.IsAbstract && !type.IsGeneric);
        var errors = report.Issues.Count(issue => issue.Severity == IssueSeverity.Error);
        var warnings = report.Issues.Count(issue => issue.Severity == IssueSeverity.Warning);
        var infos = report.Issues.Count(issue => issue.Severity == IssueSeverity.Info);

        return
        [
            report.CompatibilityLevel.ToString(),
            report.AssemblyName ?? Path.GetFileName(report.AssemblyPath),
            concreteModCount.ToString(CultureInfo.InvariantCulture),
            report.HasEntryMethod ? "yes" : "no",
            string.Create(CultureInfo.InvariantCulture, $"{report.HarmonyPatches.Count}/{report.DynamicHarmonyCalls.Count}"),
            string.Create(CultureInfo.InvariantCulture, $"{errors}/{warnings}/{infos}"),
        ];
    }

    private static void AppendRow(StringBuilder builder, string[] cells, int[] widths)
    {
        for (var column = 0; column < cells.Length; column++)
        {
            if (column > 0)
            {
                builder.Append(" | ");
            }

            builder.Append(cells[column].PadRight(widths[column]));
        }

        builder.AppendLine();
    }
}
