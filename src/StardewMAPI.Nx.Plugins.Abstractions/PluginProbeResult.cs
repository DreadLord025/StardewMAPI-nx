namespace StardewMAPI.Nx.Plugins.Abstractions;

public enum ProbeStatus
{
    Ready,
    Degraded,
    Unavailable,
}

/// <summary>Result of probing a plugin against a workspace and host environment.</summary>
public sealed record PluginProbeResult
{
    public required string PluginId { get; init; }

    public required string DisplayName { get; init; }

    public required string PluginVersion { get; init; }

    public ProbeStatus Status { get; init; } = ProbeStatus.Ready;

    public string? SwitchSmapiRoot { get; init; }

    public string? DetectedSwitchSmapiVersion { get; init; }

    public string? UpstreamSmapiVersion { get; init; }

    public string? UpstreamCommit { get; init; }

    public IReadOnlyList<RequiredArtifact> RequiredArtifacts { get; init; } = [];

    public IReadOnlyList<PluginWarning> Warnings { get; init; } = [];

    public IReadOnlyList<PluginWarning> Errors { get; init; } = [];

    public IReadOnlyDictionary<string, string> Metadata { get; init; } = PluginDefaults.EmptyMap;

    /// <summary>True when the plugin is usable at all (missing built artifacts only degrade it).</summary>
    public bool IsReady => Status != ProbeStatus.Unavailable;

    public bool ArtifactsComplete
    {
        get
        {
            foreach (var artifact in RequiredArtifacts)
            {
                if (artifact.Required && !artifact.IsPresent)
                {
                    return false;
                }
            }

            return true;
        }
    }

    public bool HasErrors => Errors.Count > 0;

    public bool HasWarnings => Warnings.Count > 0;
}
