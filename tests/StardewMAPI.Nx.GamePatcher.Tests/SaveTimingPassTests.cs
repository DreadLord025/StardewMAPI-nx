using System.Globalization;
using StardewMAPI.Nx.GamePatcher;
using StardewMAPI.Nx.GamePatcher.Cli;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class SaveTimingPassTests
{
    private const string PassId = GamePatchCatalog.SaveTimingId;

    private static (int ExitCode, string StdOut, string StdErr) Run(params string[] args)
    {
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        int exitCode = CliApplication.Execute(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void Scan_DefaultPassSet_ExcludesSaveTiming_AndEachOptInOptionEnablesOnlyItsOwnPass()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        GamePatchReport without = GamePatcher.Scan(input);
        Assert.Empty(without.Errors);
        Assert.Equal(12, without.Passes.Count);
        Assert.DoesNotContain(without.Passes, pass => pass.Id == PassId);

        // The zlib option must not pull in the diagnostic pass (each opt-in pass has its own switch).
        GamePatchReport withZlib = GamePatcher.Scan(input, new GamePatcherApplyOptions { ZlibSaves = true });
        Assert.Empty(withZlib.Errors);
        Assert.Equal(13, withZlib.Passes.Count);
        Assert.Contains(withZlib.Passes, pass => pass.Id == GamePatchCatalog.CompressSavesZlibId);
        Assert.DoesNotContain(withZlib.Passes, pass => pass.Id == PassId);

        // The save-timing option selects only the save-timing pass; the small fixture has no save/load state machines,
        // so the pass reports Unsupported (its targets are validated before any edit).
        GamePatchReport withTiming = GamePatcher.Scan(input, new GamePatcherApplyOptions { SaveTiming = true });
        Assert.Empty(withTiming.Errors);
        Assert.Equal(13, withTiming.Passes.Count);
        Assert.DoesNotContain(withTiming.Passes, pass => pass.Id == GamePatchCatalog.CompressSavesZlibId);
        GamePatchResult timing = TestAssert.Pass(withTiming, PassId);
        Assert.Equal(GamePatchStatus.Unsupported, timing.Status);
        Assert.Contains("refusing to patch", timing.Reason, StringComparison.Ordinal);

        GamePatchReport withBoth = GamePatcher.Scan(input, new GamePatcherApplyOptions { ZlibSaves = true, SaveTiming = true });
        Assert.Empty(withBoth.Errors);
        Assert.Equal(14, withBoth.Passes.Count);
        Assert.Contains(withBoth.Passes, pass => pass.Id == GamePatchCatalog.CompressSavesZlibId);
        Assert.Contains(withBoth.Passes, pass => pass.Id == PassId);
    }

    [Fact]
    public void Apply_ExplicitSaveTimingOnFixtureWithoutTargets_FailsCleanlyWithoutWritingBrokenOutput()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        GamePatchResult pass = TestAssert.Pass(report, PassId);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Empty(pass.Changes);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
    }

    [Fact]
    public void Cli_HelpAndUsage_MentionSaveTiming()
    {
        (int exitCode, string stdout, string stderr) = Run("--help");
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("--save-timing", stdout, StringComparison.Ordinal);
        Assert.Contains("save-timing: <label> t=<ms>ms", stdout, StringComparison.Ordinal);

        (int listExit, string listOut, _) = Run("list");
        Assert.Equal(0, listExit);
        Assert.Contains(PassId, listOut, StringComparison.Ordinal);
        Assert.Contains("save/load phase timings", listOut, StringComparison.Ordinal);
    }

    [Fact]
    public void Definition_IsLowRiskOptIn_WithDocumentedLabels()
    {
        GamePatchDefinition definition = GamePatcher.Passes.Single(pass => pass.Id == PassId);
        Assert.Equal(GamePatchRisk.Low, definition.Risk);
        Assert.Null(definition.TargetAssembly);
        Assert.Contains("save-timing: <label> t=<ms>ms", definition.Description, StringComparison.Ordinal);
        Assert.Contains("Opt-in", definition.Notes, StringComparison.Ordinal);
    }
}
