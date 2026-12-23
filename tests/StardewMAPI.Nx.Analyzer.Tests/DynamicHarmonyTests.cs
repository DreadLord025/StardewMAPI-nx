using StardewMAPI.Nx.Analyzer.Models;
using Xunit;

namespace StardewMAPI.Nx.Analyzer.Tests;

public sealed class DynamicHarmonyTests
{
    [Fact]
    public void Analyze_DynamicHarmonyCall_ReportsResolvedVsUnresolved()
    {
        var report = new ModAnalyzer().Analyze(TestSupport.DynamicHarmonyFixturePath);

        Assert.Equal(2, report.DynamicHarmonyCalls.Count);

        var resolved = report.DynamicHarmonyCalls.Single(call => call.Resolved);
        Assert.True(resolved.Supported);
        Assert.Contains("resolved statically", resolved.Resolution, StringComparison.Ordinal);
        Assert.Contains("DynamicHarmonyFixture.GameStub::Target", resolved.Resolution, StringComparison.Ordinal);

        var unresolved = report.DynamicHarmonyCalls.Single(call => !call.Resolved);
        Assert.False(unresolved.Supported);
        Assert.Contains("GetEnvironmentVariable", unresolved.Resolution, StringComparison.Ordinal);

        // Only the unresolved call site stays a DYNAMIC_HARMONY_CALL error; the resolved site is informational.
        var dynamicIssues = report.Issues
            .Where(issue => issue.Code == "DYNAMIC_HARMONY_CALL")
            .ToList();
        var error = Assert.Single(dynamicIssues, issue => issue.Severity == IssueSeverity.Error);
        Assert.Contains("1 unresolved", error.Message, StringComparison.Ordinal);
        Assert.All(
            dynamicIssues.Where(issue => issue.Severity != IssueSeverity.Error),
            issue => Assert.Equal(IssueSeverity.Info, issue.Severity));
    }
}
