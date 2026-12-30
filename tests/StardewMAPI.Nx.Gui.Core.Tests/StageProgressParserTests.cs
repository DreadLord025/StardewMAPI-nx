using StardewMAPI.Nx.Gui.Core;
using Xunit;

namespace StardewMAPI.Nx.Gui.Core.Tests;

public sealed class StageProgressParserTests
{
    [Fact]
    public void Stages_DependOnOutputMode()
    {
        var sd = new StageProgressParser(nspMode: false);
        Assert.Equal(
            [BuildStage.Prepare, BuildStage.Patch, BuildStage.Bake, BuildStage.Aot, BuildStage.Link, BuildStage.Package],
            sd.Stages);
        Assert.All(sd.Stages, stage => Assert.Equal(StageStatus.Pending, sd[stage]));

        var nsp = new StageProgressParser(nspMode: true);
        Assert.Equal(
            [BuildStage.Prepare, BuildStage.Patch, BuildStage.Bake, BuildStage.Aot, BuildStage.Link, BuildStage.Package, BuildStage.Nsp],
            nsp.Stages);
        Assert.Equal(StageStatus.Pending, nsp[BuildStage.Nsp]);
    }

    [Fact]
    public void Feed_StageStartLines_MarkPreviousCompletedAndCurrentRunning()
    {
        var parser = new StageProgressParser();

        var first = parser.Feed("info: stage 'prepare': \"C:\\repo\\scripts\\stage_prepare.sh\" --workdir C:\\work");
        Assert.Equal([new StageUpdate(BuildStage.Prepare, StageStatus.Running)], first);

        var second = parser.Feed("info: stage 'patch': \"C:\\repo\\scripts\\stage_patch.sh\" --workdir C:\\work --clean");
        Assert.Equal(
            [new StageUpdate(BuildStage.Prepare, StageStatus.Completed), new StageUpdate(BuildStage.Patch, StageStatus.Running)],
            second);
        Assert.Equal(StageStatus.Completed, parser[BuildStage.Prepare]);
        Assert.Equal(StageStatus.Running, parser[BuildStage.Patch]);
    }

    [Fact]
    public void Feed_FailureLines_MarkStageFailed()
    {
        var parser = new StageProgressParser();
        parser.Feed("info: stage 'aot': docker run ...");

        var failed = parser.Feed("error: stage 'aot' failed with exit code 7 (log: C:\\work\\logs\\aot.log).");
        Assert.Equal([new StageUpdate(BuildStage.Aot, StageStatus.Failed)], failed);
        Assert.Equal(StageStatus.Failed, parser[BuildStage.Aot]);

        var notStarted = parser.Feed("error: stage 'bake' could not be started: No such file or directory");
        Assert.Equal([new StageUpdate(BuildStage.Bake, StageStatus.Failed)], notStarted);
    }

    [Fact]
    public void Feed_CompletedMarkerAndUnknownLines_AndSummaryLineIgnored()
    {
        var parser = new StageProgressParser();
        parser.Feed("info: stage 'link': docker run ...");

        Assert.Empty(parser.Feed("Build failed with exit code 7 (stage 'link' exited 7)."));
        Assert.Empty(parser.Feed("info: ContentReaders: generating C:\\work\\ContentReaders.dll"));
        Assert.Empty(parser.Feed("stage 'unknown': whatever"));
        Assert.Equal(StageStatus.Running, parser[BuildStage.Link]);

        var completed = parser.Feed("ok: stage 'link' completed");
        Assert.Equal([new StageUpdate(BuildStage.Link, StageStatus.Completed)], completed);

        var again = parser.Feed("info: stage 'link': repeated line");
        Assert.Empty(again);
        Assert.Equal(StageStatus.Completed, parser[BuildStage.Link]);
    }

    [Fact]
    public void Feed_StripsAnsiEscapes()
    {
        var parser = new StageProgressParser();
        var updates = parser.Feed("\u001b[36minfo:\u001b[0m stage \u001b[1m'patch'\u001b[0m: bash stage_patch.sh");
        Assert.Equal([new StageUpdate(BuildStage.Patch, StageStatus.Running)], updates);

        var second = new StageProgressParser();
        var updates2 = second.Feed("\u001b[36minfo:\u001b[0m stage '\u001b[1mpatch\u001b[0m': bash");
        Assert.Equal([new StageUpdate(BuildStage.Patch, StageStatus.Running)], updates2);
    }

    [Fact]
    public void Feed_NspStage_OnlyTrackedInNspMode()
    {
        var sd = new StageProgressParser(nspMode: false);
        Assert.Empty(sd.Feed("info: stage 'nsp': bash stage_nsp.sh --workdir /workdir"));

        var nsp = new StageProgressParser(nspMode: true);
        var updates = nsp.Feed("info: stage 'nsp': bash stage_nsp.sh --workdir /workdir");
        Assert.Equal([new StageUpdate(BuildStage.Nsp, StageStatus.Running)], updates);
    }

    [Fact]
    public void Finish_Success_CompletesRunningAndSkipsPending()
    {
        var success = new StageProgressParser(nspMode: false);
        success.Feed("info: stage 'link': bash stage_link.sh");
        var updates = success.Finish(0, cancelled: false);

        Assert.Contains(new StageUpdate(BuildStage.Link, StageStatus.Completed), updates);
        Assert.Contains(new StageUpdate(BuildStage.Package, StageStatus.Skipped), updates);
        Assert.Equal(StageStatus.Completed, success[BuildStage.Link]);
        Assert.Equal(StageStatus.Skipped, success[BuildStage.Prepare]);
        Assert.Equal(StageStatus.Skipped, success[BuildStage.Package]);
    }

    [Fact]
    public void Finish_SuccessWithoutExplicitStart_LeavesAllSkipped()
    {
        var parser = new StageProgressParser();
        var updates = parser.Finish(0, cancelled: false);

        Assert.Equal(6, updates.Count);
        Assert.All(updates, update => Assert.Equal(StageStatus.Skipped, update.Status));
    }

    [Fact]
    public void Finish_Failure_FailsRunningStage_AndKeepsEarlierFailures()
    {
        var parser = new StageProgressParser();
        parser.Feed("info: stage 'patch': bash");
        parser.Feed("info: stage 'bake': bash");
        var updates = parser.Finish(4, cancelled: false);

        Assert.Contains(new StageUpdate(BuildStage.Bake, StageStatus.Failed), updates);
        Assert.Contains(new StageUpdate(BuildStage.Aot, StageStatus.Skipped), updates);
        Assert.Equal(StageStatus.Failed, parser[BuildStage.Bake]);
        Assert.Equal(StageStatus.Skipped, parser[BuildStage.Aot]);
    }

    [Fact]
    public void Finish_Cancelled_MarksRunningStageCancelled()
    {
        var parser = new StageProgressParser(nspMode: true);
        parser.Feed("info: stage 'aot': docker run ...");
        var updates = parser.Finish(-1, cancelled: true);

        Assert.Equal([new StageUpdate(BuildStage.Aot, StageStatus.Cancelled)], updates);
        Assert.Equal(StageStatus.Cancelled, parser[BuildStage.Aot]);
        Assert.Equal(StageStatus.Pending, parser[BuildStage.Link]);
    }

    [Fact]
    public void Finish_AuxiliaryFailureAfterStage_DoesNotMarkPreviousStageFailed()
    {
        var parser = new StageProgressParser(nspMode: true);
        parser.Feed("info: stage 'prepare': bash stage_prepare.sh --workdir /w");
        Assert.Empty(parser.Feed("error: SaveSerialization generation failed with exit code 1 (log: /w/logs/save-json.log)."));
        Assert.True(parser.HadAuxiliaryFailure);
        Assert.Contains("SaveSerialization", parser.AuxiliaryFailureLine);

        var updates = parser.Finish(1, cancelled: false);

        Assert.Equal(StageStatus.Completed, parser[BuildStage.Prepare]);
        Assert.NotEqual(StageStatus.Failed, parser[BuildStage.Prepare]);
        Assert.Contains(new StageUpdate(BuildStage.Prepare, StageStatus.Completed), updates);
        Assert.Equal(StageStatus.Skipped, parser[BuildStage.Patch]);
    }

    [Fact]
    public void Finish_ExplicitStageFailure_StillFailsStageEvenAfterAuxiliaryError()
    {
        var parser = new StageProgressParser();
        parser.Feed("info: stage 'aot': docker run ...");
        parser.Feed("error: something auxiliary failed");
        parser.Feed("error: stage 'aot' failed with exit code 7 (log: /w/logs/aot.log).");

        var updates = parser.Finish(7, cancelled: false);

        Assert.Equal(StageStatus.Failed, parser[BuildStage.Aot]);
        Assert.Equal(StageStatus.Skipped, parser[BuildStage.Link]);
        Assert.DoesNotContain(updates, update => update.Stage == BuildStage.Aot && update.Status != StageStatus.Failed);
    }

    [Fact]
    public void DisplayName_IsLowercaseStageName()
    {
        Assert.Equal("prepare", StageProgressParser.DisplayName(BuildStage.Prepare));
        Assert.Equal("nsp", StageProgressParser.DisplayName(BuildStage.Nsp));
        Assert.Equal("package", StageProgressParser.DisplayName(BuildStage.Package));
    }
}
