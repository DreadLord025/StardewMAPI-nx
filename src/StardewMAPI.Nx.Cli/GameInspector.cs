using StardewMAPI.Nx.Core;

namespace StardewMAPI.Nx.Cli;

internal sealed record GameCheck
{
    public required string Name { get; init; }

    public required string Kind { get; init; }

    public bool Required { get; init; } = true;

    public bool Present { get; init; }

    public string? Path { get; init; }

    public long? SizeBytes { get; init; }

    public string? Detail { get; init; }
}

internal sealed record GameInspection
{
    public string? RequestedPath { get; init; }

    public string? ResolvedPath { get; init; }

    public bool Exists { get; init; }

    public bool IsValid { get; init; }

    public string? DetectedVersion { get; init; }

    public string? VersionSource { get; init; }

    public IReadOnlyList<GameCheck> Checks { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];

    public IReadOnlyList<string> Errors { get; init; } = [];
}

/// <summary>
/// CLI-side game inspection built on the Core <see cref="StardewNxInspector"/>/<see cref="GameLocator"/>.
/// Core owns path normalization, required-file validation and version detection; the CLI keeps the
/// richer per-file check table (presence + sizes) and launch executable detection for display.
/// </summary>
internal static class GameInspector
{
    public static GameInspection Inspect(string? requestedPath)
    {
        if (string.IsNullOrWhiteSpace(requestedPath))
        {
            return new GameInspection
            {
                Errors = ["No game path was provided. Use --path <dir> or --game <dir>."],
            };
        }

        var normalizedPath = RepoLocator.TryGetFullPath(requestedPath);
        if (normalizedPath is null)
        {
            return new GameInspection
            {
                RequestedPath = requestedPath,
                Errors = [$"Invalid game path '{requestedPath}'."],
            };
        }

        var validation = StardewNxInspector.Create().WithGamePath(requestedPath).ValidateGame();
        var install = validation.Game;
        var resolvedPath = install?.GamePath ?? normalizedPath;
        var exists = Directory.Exists(resolvedPath);

        var errors = new List<string>(validation.Errors);
        var warnings = new List<string>(validation.Warnings);
        var checks = new List<GameCheck>();

        var stardewDll = install?.StardewValleyDllPath ?? Path.Combine(resolvedPath, GameLocator.StardewValleyDllFileName);
        var contentDirectory = install?.ContentDirPath ?? Path.Combine(resolvedPath, GameLocator.ContentDirectoryName);
        var executableCandidates = new[]
        {
            Path.Combine(resolvedPath, "Stardew Valley.exe"),
            Path.Combine(resolvedPath, "StardewValley"),
            Path.Combine(resolvedPath, "Stardew Valley.app"),
        };
        var foundExecutable = executableCandidates.FirstOrDefault(File.Exists) ??
                              executableCandidates.FirstOrDefault(Directory.Exists);

        checks.Add(DirectoryCheck("Game directory", resolvedPath, required: true));
        checks.Add(FileCheck("Stardew Valley.dll", stardewDll, required: true));
        checks.Add(DirectoryCheck("Content directory", contentDirectory, required: true));
        checks.Add(FileCheck(
            "StardewValley.GameData.dll",
            install?.StardewValleyGameDataDllPath ?? Path.Combine(resolvedPath, GameLocator.StardewValleyGameDataDllFileName),
            required: false));
        checks.Add(FileCheck(
            "MonoGame.Framework.dll",
            install?.MonoGamePath ?? Path.Combine(resolvedPath, GameLocator.MonoGameFrameworkDllFileName),
            required: false));
        checks.Add(FileCheck(
            "xTile.dll",
            install?.XTileDllPath ?? Path.Combine(resolvedPath, GameLocator.XTileDllFileName),
            required: false));
        checks.Add(FileCheck(
            "BmFont.dll",
            install?.BmFontDllPath ?? Path.Combine(resolvedPath, GameLocator.BmFontDllFileName),
            required: false));
        checks.Add(new GameCheck
        {
            Name = "Launch executable",
            Kind = "file",
            Required = false,
            Present = foundExecutable is not null,
            Path = foundExecutable ?? executableCandidates[0],
            Detail = foundExecutable is null ? "Stardew Valley.exe / StardewValley not found" : null,
        });

        if (exists && foundExecutable is null)
        {
            warnings.Add("No launch executable found (Stardew Valley.exe / StardewValley); managed assemblies and Content are present.");
        }

        var detectedVersion = NormalizeVersion(install?.Version);
        var versionSource = DetectVersionSource(install, detectedVersion);
        var isValid = exists && validation.Ok;

        return new GameInspection
        {
            RequestedPath = requestedPath,
            ResolvedPath = resolvedPath,
            Exists = exists,
            IsValid = isValid,
            DetectedVersion = detectedVersion,
            VersionSource = versionSource,
            Checks = checks,
            Warnings = warnings,
            Errors = errors,
        };
    }

    public static string? FindDefaultModsDirectory(GameInspection inspection)
    {
        if (inspection.ResolvedPath is null)
        {
            return null;
        }

        var mods = Path.Combine(inspection.ResolvedPath, "Mods");
        return Directory.Exists(mods) ? mods : null;
    }

    /// <summary>
    /// Normalizes a detected game version into a clean display string. Handles SemVer values
    /// (as produced by Core) and record-style/verbose values such as "1.6.15, , 24356,"
    /// by extracting the first parseable semantic version.
    /// </summary>
    internal static string? NormalizeVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        var text = version.Trim();
        if (SemanticVersion.TryParse(text, out var parsed))
        {
            return parsed.ToString();
        }

        foreach (var token in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (SemanticVersion.TryParse(token, out parsed))
            {
                return parsed.ToString();
            }
        }

        return text;
    }

    private static string? DetectVersionSource(GameInstallInfo? install, string? version)
    {
        if (install is null || version is null)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(install.DepsJsonPath) && File.Exists(install.DepsJsonPath))
        {
            try
            {
                var text = File.ReadAllText(install.DepsJsonPath);
                if (text.Contains($"Stardew Valley/{version}", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains($"StardewValley/{version}", StringComparison.OrdinalIgnoreCase))
                {
                    return Path.GetFileName(install.DepsJsonPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Version source detection is best-effort only.
            }
        }

        if (!string.IsNullOrEmpty(install.StardewValleyDllPath))
        {
            return Path.GetFileName(install.StardewValleyDllPath);
        }

        return !string.IsNullOrEmpty(install.DepsJsonPath) ? Path.GetFileName(install.DepsJsonPath) : null;
    }

    private static GameCheck FileCheck(string name, string path, bool required)
    {
        var present = File.Exists(path);
        long? size = null;
        if (present)
        {
            try
            {
                size = new FileInfo(path).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                size = null;
            }
        }

        return new GameCheck
        {
            Name = name,
            Kind = "file",
            Required = required,
            Present = present,
            Path = path,
            SizeBytes = size,
        };
    }

    private static GameCheck DirectoryCheck(string name, string path, bool required) =>
        new()
        {
            Name = name,
            Kind = "directory",
            Required = required,
            Present = Directory.Exists(path),
            Path = path,
        };
}
