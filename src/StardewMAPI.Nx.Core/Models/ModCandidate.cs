using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Core;

/// <summary>A mod folder found during discovery.</summary>
public sealed record ModCandidate
{
    /// <summary>Absolute, normalized path of the mod folder.</summary>
    public required string Directory { get; init; }

    /// <summary>Absolute path of the manifest.json that was read.</summary>
    public required string ManifestPath { get; init; }

    /// <summary>Absolute path of the entry DLL inside the mod folder, when applicable.</summary>
    public string? DllPath { get; init; }

    /// <summary>Parsed manifest, or null when the manifest could not be parsed/validated.</summary>
    public ModManifest? Manifest { get; init; }

    public ModKind Kind { get; init; } = ModKind.Unknown;

    public IReadOnlyList<string> Errors { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];

    [JsonIgnore]
    public bool IsValid => Manifest is not null && Errors.Count == 0;

    [JsonIgnore]
    public string? UniqueID => Manifest?.UniqueID;

    [JsonIgnore]
    public string DisplayName =>
        !string.IsNullOrWhiteSpace(Manifest?.Name)
            ? Manifest.Name
            : Path.GetFileName(Directory);
}

/// <summary>Result of scanning one or more mod roots.</summary>
public sealed record ModDiscoveryResult
{
    public IReadOnlyList<ModCandidate> Candidates { get; init; } = [];

    /// <summary>Scan-level warnings (folders without manifests, duplicate IDs, duplicate DLL paths).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Scan-level errors (missing/invalid mod roots).</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];
}
