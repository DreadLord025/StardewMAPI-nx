namespace StardewMAPI.Nx.Analyzer.Models;

/// <summary>Result of one compatibility gate for a single mod.</summary>
public sealed record GateResult
{
    /// <summary>Gate id (see <see cref="AnalysisGates"/>).</summary>
    public required string Gate { get; init; }

    /// <summary>Gate verdict derived from the gate's findings.</summary>
    public GateVerdict Verdict { get; init; } = GateVerdict.Pass;

    /// <summary>Number of findings assigned to this gate.</summary>
    public int FindingCount { get; init; }

    /// <summary>Distinct finding codes assigned to this gate, sorted ordinally.</summary>
    public IReadOnlyList<string> Codes { get; init; } = [];
}

/// <summary>Gate identifiers and deterministic gate evaluation.</summary>
public static class AnalysisGates
{
    public const string Input = "input";
    public const string ModEntry = "mod-entry";
    public const string Manifest = "manifest";
    public const string Framework = "framework";
    public const string Dependencies = "dependencies";
    public const string DynamicCode = "dynamic-code";
    public const string Harmony = "harmony";
    public const string Native = "native";
    public const string UnsupportedApi = "unsupported-api";
    public const string ApiProxy = "api-proxy";
    public const string Content = "content";
    public const string Assets = "assets";
    public const string Runtime = "runtime";

    /// <summary>All gates in deterministic report order.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        Input,
        ModEntry,
        Manifest,
        Framework,
        Dependencies,
        DynamicCode,
        Harmony,
        Native,
        UnsupportedApi,
        ApiProxy,
        Content,
        Assets,
        Runtime,
    ];

    /// <summary>Evaluate every gate from the given findings in <see cref="All"/> order.</summary>
    public static IReadOnlyList<GateResult> Evaluate(IReadOnlyList<AnalysisIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);

        var results = new List<GateResult>(All.Count);
        foreach (var gate in All)
        {
            var gateIssues = issues
                .Where(issue => string.Equals(issue.Gate, gate, StringComparison.Ordinal))
                .ToList();
            var verdict = GateVerdict.Pass;
            if (gateIssues.Any(issue => issue.Severity == IssueSeverity.Error))
            {
                verdict = GateVerdict.Fail;
            }
            else if (gateIssues.Any(issue => issue.Severity == IssueSeverity.Warning))
            {
                verdict = GateVerdict.Warn;
            }

            results.Add(new GateResult
            {
                Gate = gate,
                Verdict = verdict,
                FindingCount = gateIssues.Count,
                Codes = [.. gateIssues
                    .Select(issue => issue.Code)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(code => code, StringComparer.Ordinal)],
            });
        }

        return results;
    }
}
