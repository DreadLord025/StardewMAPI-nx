namespace StardewMAPI.Nx.Packaging;

/// <summary>Version metadata emitted as <c>switch/StardewMAPI-nx/version.json</c>.</summary>
public sealed record VersionMetadata
{
    /// <summary>Version of the StardewMAPI-nx tooling.</summary>
    public string ToolVersion { get; init; } = "";

    /// <summary>Version of the user's desktop game.</summary>
    public string GameVersion { get; init; } = "";

    /// <summary>Renderer selected for the build.</summary>
    public Renderer Renderer { get; init; } = Renderer.Vulkan;

    /// <summary>Mono runtime / mono-nx version used for AOT.</summary>
    public string MonoVersion { get; init; } = "";

    /// <summary>SMAPI compat layer version.</summary>
    public string SmapiVersion { get; init; } = "";

    /// <summary>UTC timestamp of the payload build.</summary>
    public DateTimeOffset BuildTimestamp { get; init; }

    /// <summary>Deterministic hash of the build plan critical fields.</summary>
    public string PlanHash { get; init; } = "";
}
