namespace StardewMAPI.Nx.Plugins.Abstractions;

/// <summary>Context passed to <see cref="IGameBuildPlugin.ContributeAsync"/>.</summary>
public sealed record PluginBuildContext
{
    public string? GamePath { get; init; }

    public IReadOnlyList<string> ModsRoots { get; init; } = [];

    public string OutputDir { get; init; } = string.Empty;

    public Renderer Renderer { get; init; } = Renderer.Vulkan;

    public string? SwitchSmapiRoot { get; init; }

    public string? SwitchSmapiBinDir { get; init; }

    public bool DryRun { get; init; }

    public ILogger Logger { get; init; } = NullLogger.Instance;

    public string? RepositoryRoot { get; init; }

    public string? WorkingDirectory { get; init; }

    /// <summary>Snapshot of every log entry captured through <see cref="Logger"/>.</summary>
    public IReadOnlyList<LogEntry> Logs => Logger is LogCollector collector ? collector.Entries : [];
}
