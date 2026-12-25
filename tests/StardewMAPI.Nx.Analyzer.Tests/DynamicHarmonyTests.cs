using StardewMAPI.Nx.Analyzer.Models;
using Xunit;

namespace StardewMAPI.Nx.Analyzer.Tests;

public sealed class DynamicHarmonyTests
{
    [Fact]
    public void Analyze_DynamicHarmonyCall_ReportsResolvedVsUnresolved()
    {
        var report = new ModAnalyzer().Analyze(TestSupport.DynamicHarmonyFixturePath);

        Assert.Equal(3, report.DynamicHarmonyCalls.Count);

        var resolved = report.DynamicHarmonyCalls.Single(call => call.Resolved && call.Resolution?.Contains("GameStub::Target", StringComparison.Ordinal) == true && !call.Resolution.Contains("transpiler", StringComparison.Ordinal));
        Assert.True(resolved.Supported);
        Assert.Contains("resolved statically", resolved.Resolution, StringComparison.Ordinal);
        Assert.Contains("DynamicHarmonyFixture.GameStub::Target", resolved.Resolution, StringComparison.Ordinal);

        var unresolved = report.DynamicHarmonyCalls.Single(call => !call.Resolved);
        Assert.False(unresolved.Supported);
        Assert.Contains("GetEnvironmentVariable", unresolved.Resolution, StringComparison.Ordinal);

        var resolvedTranspiler = report.DynamicHarmonyCalls.Single(call => call.Resolved && call.Resolution?.Contains("transpiler host", StringComparison.Ordinal) == true);
        Assert.True(resolvedTranspiler.Supported);
        Assert.Contains("transpiler", resolvedTranspiler.Resolution, StringComparison.Ordinal);

        // Unresolved manual Harmony.Patch calls are a non-fatal warning (the runtime call is a no-op and the
        // build-time Patcher may still resolve them); resolved calls are informational.
        var dynamicIssues = report.Issues
            .Where(issue => issue.Code == "DYNAMIC_HARMONY_CALL")
            .ToList();
        var warning = Assert.Single(dynamicIssues, issue => issue.Severity == IssueSeverity.Warning);
        Assert.Contains("1 unresolved", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(dynamicIssues, issue => issue.Severity == IssueSeverity.Error);
        Assert.All(dynamicIssues, issue => Assert.NotEqual(IssueSeverity.Error, issue.Severity));
    }
}
