using System.Text.RegularExpressions;

namespace StardewMAPI.Nx.Gui.Core;

/// <summary>
/// Pipeline stages shown in the GUI progress row: prepare → patch → bake → aot → link → package
/// for SD-package builds, plus the trailing nsp stage when <c>--nsp</c> is selected.
/// </summary>
public enum BuildStage
{
    Prepare,
    Patch,
    Bake,
    Aot,
    Link,
    Nsp,
    Package,
}

public enum StageStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Skipped,
    Cancelled,
}

public sealed record StageUpdate(BuildStage Stage, StageStatus Status);

/// <summary>
/// Parses <c>stardewmapi-nx build</c> console output into per-stage progress. Recognised lines
/// (ANSI stripped): <c>info: stage 'prepare': ...</c>, <c>error: stage 'aot' failed with exit
/// code N ...</c>, <c>error: stage 'aot' could not be started: ...</c>, and optional
/// <c>stage 'x' completed</c> markers. Per-stage script output is written by the CLI to
/// <c>&lt;workdir&gt;/logs/&lt;stage&gt;.log</c>, so stage boundaries come from the orchestrator lines.
/// </summary>
public sealed class StageProgressParser
{
    private static readonly Regex AnsiRegex = new(@"\x1B\[[0-9;?]*[A-Za-z]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex StartRegex = new(@"stage '(?<stage>[a-z]+)'\s*:", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex FailRegex = new(@"stage '(?<stage>[a-z]+)'\s+(?:failed\b|could not be started\b)", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex CompleteRegex = new(@"stage '(?<stage>[a-z]+)'\s+(?:completed\b|succeeded\b)", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex AuxiliaryFailureRegex = new(@"^\s*error:\s", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private readonly List<BuildStage> _stages;
    private readonly Dictionary<BuildStage, StageStatus> _statuses = [];

    public StageProgressParser(bool nspMode = false)
    {
        NspMode = nspMode;
        _stages = nspMode
            ? [BuildStage.Prepare, BuildStage.Patch, BuildStage.Bake, BuildStage.Aot, BuildStage.Link, BuildStage.Package, BuildStage.Nsp]
            : [BuildStage.Prepare, BuildStage.Patch, BuildStage.Bake, BuildStage.Aot, BuildStage.Link, BuildStage.Package];
        foreach (var stage in _stages)
        {
            _statuses[stage] = StageStatus.Pending;
        }
    }

    public bool NspMode { get; }

    public IReadOnlyList<BuildStage> Stages => _stages;

    /// <summary>
    /// True when the CLI printed a non-stage <c>error:</c> line (e.g. SaveSerialization generation
    /// failed after prepare). The last Running stage completed in that case and must not be
    /// mislabeled as failed.
    /// </summary>
    public bool HadAuxiliaryFailure { get; private set; }

    /// <summary>Last non-stage error line seen, if any.</summary>
    public string? AuxiliaryFailureLine { get; private set; }

    public StageStatus this[BuildStage stage] => _statuses.TryGetValue(stage, out var status) ? status : StageStatus.Skipped;

    /// <summary>Feeds one output line and returns the stage status changes it caused.</summary>
    public IReadOnlyList<StageUpdate> Feed(string? line)
    {
        var updates = new List<StageUpdate>();
        if (string.IsNullOrWhiteSpace(line))
        {
            return updates;
        }

        var text = AnsiRegex.Replace(line, string.Empty);

        var fail = FailRegex.Match(text);
        if (fail.Success && TryParseStage(fail.Groups["stage"].Value, out var failedStage))
        {
            Set(failedStage, StageStatus.Failed, updates);
            return updates;
        }

        var complete = CompleteRegex.Match(text);
        if (complete.Success && TryParseStage(complete.Groups["stage"].Value, out var completedStage))
        {
            Set(completedStage, StageStatus.Completed, updates);
            return updates;
        }

        var start = StartRegex.Match(text);
        if (start.Success && TryParseStage(start.Groups["stage"].Value, out var startedStage) && _statuses.ContainsKey(startedStage))
        {
            foreach (var stage in _stages)
            {
                if (stage != startedStage && _statuses[stage] == StageStatus.Running)
                {
                    Set(stage, StageStatus.Completed, updates);
                }
            }

            if (_statuses[startedStage] != StageStatus.Completed)
            {
                Set(startedStage, StageStatus.Running, updates);
            }

            return updates;
        }

        if (AuxiliaryFailureRegex.IsMatch(text))
        {
            HadAuxiliaryFailure = true;
            AuxiliaryFailureLine = text.Trim();
        }

        return updates;
    }

    /// <summary>
    /// Called once the CLI process exits. Successful exit: the running stage completes and
    /// unvisited stages are marked skipped. Failure: the running stage fails. Cancel: the running
    /// stage is marked cancelled.
    /// </summary>
    public IReadOnlyList<StageUpdate> Finish(int exitCode, bool cancelled)
    {
        var updates = new List<StageUpdate>();
        if (cancelled)
        {
            foreach (var stage in _stages)
            {
                if (_statuses[stage] == StageStatus.Running)
                {
                    Set(stage, StageStatus.Cancelled, updates);
                }
            }

            return updates;
        }

        var anyFailed = _statuses.Values.Contains(StageStatus.Failed);
        var success = exitCode == 0 && !anyFailed;
        var auxiliaryFailure = exitCode != 0 && !anyFailed && HadAuxiliaryFailure;
        foreach (var stage in _stages)
        {
            var status = _statuses[stage];
            if (status == StageStatus.Running)
            {
                // A non-stage error (e.g. SaveSerialization after prepare) means the stage itself
                // completed; do not label the previous stage as failed.
                Set(stage, success || auxiliaryFailure ? StageStatus.Completed : StageStatus.Failed, updates);
            }
            else if (status == StageStatus.Pending)
            {
                Set(stage, StageStatus.Skipped, updates);
            }
        }

        return updates;
    }

    public static string DisplayName(BuildStage stage) => stage switch
    {
        BuildStage.Prepare => "prepare",
        BuildStage.Patch => "patch",
        BuildStage.Bake => "bake",
        BuildStage.Aot => "aot",
        BuildStage.Link => "link",
        BuildStage.Nsp => "nsp",
        BuildStage.Package => "package",
        _ => stage.ToString().ToLowerInvariant(),
    };

    private static bool TryParseStage(string name, out BuildStage stage)
    {
        switch (name.Trim().ToLowerInvariant())
        {
            case "prepare": stage = BuildStage.Prepare; return true;
            case "patch": stage = BuildStage.Patch; return true;
            case "bake": stage = BuildStage.Bake; return true;
            case "aot": stage = BuildStage.Aot; return true;
            case "link": stage = BuildStage.Link; return true;
            case "nsp": stage = BuildStage.Nsp; return true;
            case "package": stage = BuildStage.Package; return true;
            default: stage = default; return false;
        }
    }

    private void Set(BuildStage stage, StageStatus status, List<StageUpdate> updates)
    {
        if (!_statuses.TryGetValue(stage, out var current) || current == status)
        {
            return;
        }

        _statuses[stage] = status;
        updates.Add(new StageUpdate(stage, status));
    }
}
