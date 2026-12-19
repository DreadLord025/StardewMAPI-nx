namespace StardewMAPI.Nx.Packaging;

/// <summary>Options for <see cref="SdPayloadBuilder.BuildAsync"/>.</summary>
public sealed record PayloadBuildOptions
{
    /// <summary>Directory where the SD-card payload layout is written.</summary>
    public string OutputDir { get; init; } = "";

    /// <summary>Path to the user's desktop game directory.</summary>
    public string GamePath { get; init; } = "";

    /// <summary>
    /// Optional override for the game Content directory. Defaults to
    /// <c>{GamePath}/Content</c>.
    /// </summary>
    public string? ContentSourceDir { get; init; }

    /// <summary>Optional path to the built native NRO (<c>NRO0</c> header required).</summary>
    public string? NativeNroPath { get; init; }

    /// <summary>Optional directory with already extracted/selected Switch assets.</summary>
    public string? SwitchOverlayDir { get; init; }

    /// <summary>Mods to bake, in input order unless <see cref="ModManifest.OrderIndex"/> says otherwise.</summary>
    public IReadOnlyList<ModManifest> ModManifest { get; init; } = [];

    /// <summary>Renderer selected for the build.</summary>
    public Renderer Renderer { get; init; } = Renderer.Vulkan;

    /// <summary>When true, validate and compute the planned layout without writing anything.</summary>
    public bool DryRun { get; init; }

    /// <summary>Optional override for the game version recorded in metadata.</summary>
    public string? GameVersion { get; init; }

    /// <summary>Optional override for the reported tool version.</summary>
    public string? ToolVersion { get; init; }

    /// <summary>Optional mono-nx/Mono version recorded in metadata.</summary>
    public string? MonoVersion { get; init; }

    /// <summary>Optional SMAPI version recorded in metadata.</summary>
    public string? SmapiVersion { get; init; }

    /// <summary>Optional mod root directories recorded in the build plan.</summary>
    public IReadOnlyList<string> ModRoots { get; init; } = [];

    /// <summary>Optional selected plug-in identifiers recorded in the build plan.</summary>
    public IReadOnlyList<string> SelectedPlugins { get; init; } = [];

    /// <summary>Optional fixed timestamp (UTC preferred) for reproducible output.</summary>
    public DateTimeOffset? BuildTimestamp { get; init; }
}
