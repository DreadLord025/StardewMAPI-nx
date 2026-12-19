namespace StardewMAPI.Nx.Packaging;

/// <summary>A single stage in a <see cref="BuildPlan"/>.</summary>
public sealed record BuildStage
{
    /// <summary>Stable stage identifier (for example <c>prepare</c>).</summary>
    public string Id { get; init; } = "";

    /// <summary>Human-readable stage name.</summary>
    public string Name { get; init; } = "";

    /// <summary>What the stage does.</summary>
    public string Description { get; init; } = "";

    /// <summary>Current execution state.</summary>
    public BuildStageStatus Status { get; init; } = BuildStageStatus.Pending;

    /// <summary>Inputs consumed by the stage.</summary>
    public IReadOnlyList<string> Inputs { get; init; } = [];

    /// <summary>Outputs produced by the stage.</summary>
    public IReadOnlyList<string> Outputs { get; init; } = [];

    /// <summary>Optional command that performs the stage.</summary>
    public string? Command { get; init; }

    /// <summary>Optional script hint for the stage.</summary>
    public string? ScriptHint { get; init; }
}
