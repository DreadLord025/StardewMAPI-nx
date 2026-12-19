namespace StardewMAPI.Nx.Plugins.Abstractions;

/// <summary>A build plugin that can probe the environment and contribute to a build plan.</summary>
public interface IGameBuildPlugin
{
    string Id { get; }

    string DisplayName { get; }

    string Version { get; }

    string Description { get; }

    Task<PluginProbeResult> ProbeAsync(PluginProbeContext ctx, CancellationToken ct = default);

    Task<IReadOnlyList<BuildContribution>> ContributeAsync(PluginBuildContext ctx, CancellationToken ct = default);
}

/// <summary>Lightweight plugin metadata for listings without running a probe.</summary>
public sealed record PluginDescriptor
{
    public required string Id { get; init; }

    public required string DisplayName { get; init; }

    public required string Version { get; init; }

    public required string Description { get; init; }
}
