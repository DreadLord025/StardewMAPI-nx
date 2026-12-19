namespace StardewMAPI.Nx.Plugins.Abstractions;

public enum ArtifactRole
{
    Other,
    ManagedAssembly,
    RuntimeDependency,
    UpstreamSource,
    NativeModule,
    Tool,
    Configuration,
}

/// <summary>An artifact a plugin needs, together with its discovery state.</summary>
public sealed record RequiredArtifact
{
    public required string Name { get; init; }

    public required string Description { get; init; }

    public ArtifactRole Role { get; init; } = ArtifactRole.Other;

    public bool Required { get; init; } = true;

    public bool IsPresent { get; init; }

    public string? Location { get; init; }

    public long? SizeBytes { get; init; }

    public string? Version { get; init; }

    public string? Note { get; init; }
}
