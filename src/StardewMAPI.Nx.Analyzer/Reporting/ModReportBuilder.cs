using StardewMAPI.Nx.Analyzer.Models;

namespace StardewMAPI.Nx.Analyzer.Reporting;

/// <summary>Supported user-report output formats.</summary>
public enum ReportFormat
{
    Markdown,
    Text,
    Json,
}

/// <summary>Builds the deterministic <see cref="ModSetReport"/> aggregate from per-mod analysis reports.</summary>
public static class ModReportBuilder
{
    /// <summary>Report schema identifier.</summary>
    public const string Schema = "stardewmapi-nx.analyzer-report/1";

    /// <summary>Deterministic display label for a mod report.</summary>
    public static string GetDisplayName(ModAnalysisReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var manifest = report.Manifest;
        if (!string.IsNullOrWhiteSpace(manifest?.Name))
        {
            var name = manifest.Name.Trim();
            if (!string.IsNullOrWhiteSpace(manifest.Version))
            {
                name += " " + manifest.Version.Trim();
            }

            if (!string.IsNullOrWhiteSpace(manifest.UniqueId))
            {
                name += $" [{manifest.UniqueId.Trim()}]";
            }

            return name;
        }

        return !string.IsNullOrWhiteSpace(report.AssemblyName)
            ? report.AssemblyName
            : Path.GetFileName(report.AssemblyPath) ?? report.AssemblyPath;
    }

    /// <summary>Build the aggregate user report from per-mod reports.</summary>
    public static ModSetReport Build(IReadOnlyList<ModAnalysisReport> reports)
    {
        ArgumentNullException.ThrowIfNull(reports);

        var sorted = reports
            .OrderBy(GetDisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(GetDisplayName, StringComparer.Ordinal)
            .ThenBy(report => report.AssemblyPath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(report => report.AssemblyPath, StringComparer.Ordinal)
            .ToList();

        var counts = new ModVerdictCounts
        {
            Pass = sorted.Count(report => report.Verdict == GateVerdict.Pass),
            Warn = sorted.Count(report => report.Verdict == GateVerdict.Warn),
            Fail = sorted.Count(report => report.Verdict == GateVerdict.Fail),
            Unknown = sorted.Count(report => report.Verdict == GateVerdict.Unknown),
        };

        var overall = GateVerdict.Unknown;
        if (sorted.Any(report => report.Verdict == GateVerdict.Fail))
        {
            overall = GateVerdict.Fail;
        }
        else if (sorted.Any(report => report.Verdict == GateVerdict.Warn))
        {
            overall = GateVerdict.Warn;
        }
        else if (sorted.Any(report => report.Verdict == GateVerdict.Pass))
        {
            overall = GateVerdict.Pass;
        }

        var bakeable = sorted
            .Where(report => report.BakeDecision == BakeDecision.Bakeable)
            .Select(GetDisplayName)
            .ToList();
        var bakeableWithWarnings = sorted
            .Where(report => report.BakeDecision == BakeDecision.BakeableWithWarnings)
            .Select(GetDisplayName)
            .ToList();
        var blocked = sorted
            .Where(report => report.BakeDecision == BakeDecision.Blocked)
            .Select(GetDisplayName)
            .ToList();
        var noCode = sorted
            .Where(report => report.BakeDecision is BakeDecision.ContentPack or BakeDecision.NoCode)
            .Select(GetDisplayName)
            .ToList();
        var notMods = sorted
            .Where(report => report.BakeDecision == BakeDecision.NotAMod)
            .Select(GetDisplayName)
            .ToList();

        return new ModSetReport
        {
            Schema = Schema,
            OverallVerdict = overall,
            Counts = counts,
            BakeableMods = bakeable,
            BakeableWithWarningsMods = bakeableWithWarnings,
            BlockedMods = blocked,
            NoCodeMods = noCode,
            NotModAssemblies = notMods,
            NextSteps = BuildNextSteps(sorted),
            Mods = sorted,
        };
    }

    private static IReadOnlyList<string> BuildNextSteps(IReadOnlyList<ModAnalysisReport> sorted)
    {
        var steps = new List<string>();

        if (sorted.Count == 0)
        {
            steps.Add("No mods were analyzed; pass a mod DLL path or a mods directory.");
            return steps;
        }

        var blocked = sorted.Where(report => report.BakeDecision == BakeDecision.Blocked).ToList();
        var withWarnings = sorted.Where(report => report.BakeDecision == BakeDecision.BakeableWithWarnings).ToList();

        foreach (var report in blocked)
        {
            var codes = report.Issues
                .Where(issue => issue.Severity == IssueSeverity.Error)
                .Select(issue => issue.Code)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(code => code, StringComparer.Ordinal);
            steps.Add($"Fix or exclude {GetDisplayName(report)} before baking: {string.Join(", ", codes)}.");
        }

        foreach (var report in withWarnings)
        {
            var codes = report.Issues
                .Where(issue => issue.Severity == IssueSeverity.Warning)
                .Select(issue => issue.Code)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(code => code, StringComparer.Ordinal);
            steps.Add($"Review warnings for {GetDisplayName(report)}: {string.Join(", ", codes)}.");
        }

        if (blocked.Count == 0 && withWarnings.Count == 0)
        {
            steps.Add("All mods passed compatibility gates; run `stardewmapi-nx plan` / `build` to bake the catalog, API proxies and Harmony patch plan.");
        }
        else if (blocked.Count > 0)
        {
            steps.Add("Re-run the analyzer after fixing blockers; do not run `stardewmapi-nx build` with blocked mods.");
        }

        var requestCount = sorted.Sum(report => report.ApiProxyRequests.Count);
        if (requestCount > 0)
        {
            steps.Add($"Bake {requestCount} GetApi<T> request(s) with StardewMAPI.Nx.Proxies (automatic in `stardewmapi-nx-baking` / build); unresolved or non-public interfaces block proxy generation.");
        }

        var offlinePatches = sorted.Sum(report => report.HarmonyPatches.Count(patch =>
            patch.Kind is HarmonyPatchKind.Prefix or HarmonyPatchKind.Postfix or HarmonyPatchKind.Finalizer));
        if (offlinePatches > 0)
        {
            steps.Add("Generate and apply the offline Harmony plan with StardewMAPI.Nx.Patcher (`stardewmapi-nx-baking`/`stage_bake.sh` do this automatically); only static attribute prefix/postfix/finalizer patches are supported offline.");
        }

        if (sorted.Any(report => report.Kind == ModKind.ContentPack))
        {
            steps.Add("Content packs are catalogued without AOT compilation; they are data-only and loaded by their framework mod at runtime, so confirm the framework mod is included and compatible.");
        }

        steps.Add("After baking and deploying, check the Switch/SMAPI log for runtime errors and missing APIs.");
        return steps;
    }
}
