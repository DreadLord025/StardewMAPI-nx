using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Core;

/// <summary>Graphics backend for the Switch build.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum Renderer
{
    Vulkan = 0,
    OpenGl = 1,
}

/// <summary>
/// Minimal build configuration for later pipeline stages. All properties are init-only so the record
/// stays immutable and can be extended without breaking callers.
/// </summary>
public sealed record BuildOptions
{
    public string? GamePath { get; init; }

    public IReadOnlyList<string> ModRoots { get; init; } = [];

    public string? OutputDir { get; init; }

    public Renderer Renderer { get; init; } = Renderer.Vulkan;

    public string? SwitchDumpPath { get; init; }

    public bool DryRun { get; init; }

    /// <summary>Free-form extension bag for options added by later stages.</summary>
    public IReadOnlyDictionary<string, string> ExtraOptions { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>A mod slot in a build plan's load order.</summary>
public sealed record PlannedMod
{
    public int LoadIndex { get; init; }

    public string UniqueID { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public ModKind Kind { get; init; } = ModKind.Unknown;

    public string Directory { get; init; } = string.Empty;

    public string? DllPath { get; init; }
}

/// <summary>Resolved, read-only build plan produced from options and an inspection report.</summary>
public sealed record BuildPlan
{
    public BuildOptions Options { get; init; } = new();

    public GameInstallInfo? Game { get; init; }

    public string? GamePath { get; init; }

    public string? OutputDir { get; init; }

    public Renderer Renderer { get; init; } = Renderer.Vulkan;

    public string? SwitchDumpPath { get; init; }

    public bool DryRun { get; init; }

    public IReadOnlyList<PlannedMod> ModLoadOrder { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];

    public IReadOnlyList<string> Errors { get; init; } = [];

    [JsonIgnore]
    public bool IsValid => Errors.Count == 0;
}
