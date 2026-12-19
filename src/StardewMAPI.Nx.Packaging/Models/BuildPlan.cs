namespace StardewMAPI.Nx.Packaging;

/// <summary>Reproducible description of a StardewMAPI-nx build plan.</summary>
public sealed record BuildPlan
{
    /// <summary>Plan schema version.</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>UTC timestamp at which the plan was created.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Version of the StardewMAPI-nx tooling that produced the plan.</summary>
    public string ToolVersion { get; init; } = "";

    /// <summary>User-provided desktop game location and version info.</summary>
    public GameInfo Game { get; init; } = new();

    /// <summary>Renderer selected for the build.</summary>
    public Renderer Renderer { get; init; } = Renderer.Vulkan;

    /// <summary>Directories that act as mod roots.</summary>
    public IReadOnlyList<string> ModRoots { get; init; } = [];

    /// <summary>Mods in load/bake order.</summary>
    public IReadOnlyList<PlannedMod> Mods { get; init; } = [];

    /// <summary>Selected build plug-ins (for example the embedded Switch-Smapi plugin).</summary>
    public IReadOnlyList<string> SelectedPlugins { get; init; } = [];

    /// <summary>Ordered build stages and their states.</summary>
    public IReadOnlyList<BuildStage> Stages { get; init; } = [];

    /// <summary>Non-fatal diagnostics collected while planning.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Fatal diagnostics collected while planning.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>Destination directory for the SD payload.</summary>
    public string OutputDir { get; init; } = "";
}

/// <summary>Information about the user's desktop game installation.</summary>
public sealed record GameInfo
{
    /// <summary>Path to the desktop game directory.</summary>
    public string Path { get; init; } = "";

    /// <summary>Detected or supplied game version.</summary>
    public string Version { get; init; } = "";
}

/// <summary>A single mod ordered into a build plan.</summary>
public sealed record PlannedMod
{
    /// <summary>Unique SMAPI mod id.</summary>
    public string Id { get; init; } = "";

    /// <summary>Display name.</summary>
    public string Name { get; init; } = "";

    /// <summary>Mod version string.</summary>
    public string Version { get; init; } = "";

    /// <summary>Entry DLL path relative to the mod root or absolute, when present.</summary>
    public string? Dll { get; init; }

    /// <summary>True when the entry describes a SMAPI content pack.</summary>
    public bool ContentPack { get; init; }
}
