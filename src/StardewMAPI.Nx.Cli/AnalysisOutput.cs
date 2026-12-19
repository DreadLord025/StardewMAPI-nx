using System.Globalization;

namespace StardewMAPI.Nx.Cli;

internal static class AnalysisOutput
{
    public static string? CompatibilityStyle(string? level) =>
        level?.Trim().ToLowerInvariant() switch
        {
            "green" => "32",
            "amber" => "33",
            "red" => "31",
            "unknown" => "90",
            _ => null,
        };

    public static void PrintSummary(ConsoleUi ui, AnalysisSummaryDto summary)
    {
        ui.Section("Analysis");
        ui.KeyValues(
        [
            ("Assemblies", summary.Total.ToString(CultureInfo.InvariantCulture)),
            ("Green", summary.Green.ToString(CultureInfo.InvariantCulture)),
            ("Amber", summary.Amber.ToString(CultureInfo.InvariantCulture)),
            ("Red", summary.Red > 0 ? ui.Red(summary.Red.ToString(CultureInfo.InvariantCulture)) : "0"),
            ("Unknown", summary.Unknown.ToString(CultureInfo.InvariantCulture)),
            ("Harmony attribute patches", summary.HarmonyPatches.ToString(CultureInfo.InvariantCulture)),
            ("Dynamic Harmony calls", summary.DynamicHarmonyCalls.ToString(CultureInfo.InvariantCulture)),
            ("Reflection.Emit", summary.ReflectionEmit.ToString(CultureInfo.InvariantCulture)),
            ("P/Invoke imports", summary.PInvokeImports.ToString(CultureInfo.InvariantCulture)),
            ("Unsupported APIs", summary.UnsupportedApis.ToString(CultureInfo.InvariantCulture)),
            ("Issues (E/W/I)", $"{summary.Errors}/{summary.Warnings}/{summary.Info}"),
        ]);

        if (summary.RedMods.Length > 0)
        {
            ui.Line($"  {ui.Red("Red mods:")}");
            foreach (var mod in summary.RedMods)
            {
                ui.Bullet(mod);
            }
        }

        if (summary.AmberMods.Length > 0)
        {
            ui.Line($"  {ui.Yellow("Amber mods:")}");
            foreach (var mod in summary.AmberMods)
            {
                ui.Bullet(mod);
            }
        }
    }

    public static void PrintIssueDetails(ConsoleUi ui, IReadOnlyList<AnalysisReportDto> reports)
    {
        var withIssues = reports.Where(static report => report.Issues.Length > 0).ToArray();
        if (withIssues.Length == 0)
        {
            return;
        }

        ui.Section("Issue summary");
        foreach (var report in withIssues)
        {
            var name = !string.IsNullOrWhiteSpace(report.Manifest?.Name)
                ? report.Manifest.Name
                : report.AssemblyName ?? Path.GetFileName(report.AssemblyPath);
            var level = report.CompatibilityLevel;
            ui.Line($"  {ui.Bold(name)} {ui.Style($"[{level}]", CompatibilityStyle(level))} {ui.Dim(report.AssemblyPath)}");
            foreach (var issue in report.Issues)
            {
                var line = $"    [{issue.Severity}] {issue.Code}: {issue.Message}";
                ui.Line(issue.Severity switch
                {
                    "Error" => ui.Red(line),
                    "Warning" => ui.Yellow(line),
                    _ => ui.Dim(line),
                });
            }
        }
    }
}
