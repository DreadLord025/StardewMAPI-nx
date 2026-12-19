using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Core;

/// <summary>Best-effort hint for where the game install came from.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GameLauncherHint
{
    Unknown = 0,
    Steam = 1,
    GOG = 2,
}

/// <summary>Describes a validated (or partially validated) Stardew Valley installation.</summary>
public sealed record GameInstallInfo
{
    /// <summary>Absolute, normalized path of the game directory.</summary>
    public required string GamePath { get; init; }

    /// <summary>Detected game version, if one could be read from the install.</summary>
    public string? Version { get; init; }

    /// <summary>Launcher/store hint derived from marker files and path segments.</summary>
    public GameLauncherHint LauncherHint { get; init; } = GameLauncherHint.Unknown;

    /// <summary>True when every required file and the Content directory are present.</summary>
    public bool RequiredFilesPresent { get; init; }

    /// <summary>Names of required files/directories that were not found.</summary>
    public IReadOnlyList<string> MissingRequiredFiles { get; init; } = [];

    public string? StardewValleyDllPath { get; init; }

    public string? StardewValleyGameDataDllPath { get; init; }

    public string? MonoGamePath { get; init; }

    public string? ContentDirPath { get; init; }

    public string? XTileDllPath { get; init; }

    public string? BmFontDllPath { get; init; }

    public string? DepsJsonPath { get; init; }
}

/// <summary>Result of locating and validating a game path.</summary>
public sealed record GameValidationResult
{
    public bool Ok => Errors.Count == 0;

    public IReadOnlyList<string> Errors { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];

    public GameInstallInfo? Game { get; init; }
}
