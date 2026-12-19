using System.Diagnostics;
using System.Reflection;
using System.Security;
using System.Text.Json;

namespace StardewMAPI.Nx.Core;

/// <summary>
/// Locates and validates a Stardew Valley installation from a user supplied path. This performs file
/// presence checks only; it does not inspect DRM, licenses, or store entitlements.
/// </summary>
public static class GameLocator
{
    public const string StardewValleyDllFileName = "Stardew Valley.dll";
    public const string StardewValleyGameDataDllFileName = "StardewValley.GameData.dll";
    public const string MonoGameFrameworkDllFileName = "MonoGame.Framework.dll";
    public const string ContentDirectoryName = "Content";
    public const string XTileDllFileName = "xTile.dll";
    public const string BmFontDllFileName = "BmFont.dll";
    public const string DepsJsonFileName = "Stardew Valley.deps.json";

    /// <summary>All files/directories expected in a complete install, in reporting order.</summary>
    public static readonly IReadOnlyList<string> RequiredFileNames =
    [
        StardewValleyDllFileName,
        StardewValleyGameDataDllFileName,
        MonoGameFrameworkDllFileName,
        ContentDirectoryName,
        XTileDllFileName,
        BmFontDllFileName,
    ];

    /// <summary>Alias for <see cref="Validate"/>.</summary>
    public static GameValidationResult Locate(string? gamePath) => Validate(gamePath);

    /// <summary>Alias for <see cref="ValidateAsync"/>.</summary>
    public static Task<GameValidationResult> LocateAsync(string? gamePath, CancellationToken cancellationToken = default)
        => ValidateAsync(gamePath, cancellationToken);

    /// <summary>
    /// Validates the directory at <paramref name="gamePath"/>. Any folder containing
    /// <c>Stardew Valley.dll</c> and the <c>Content</c> directory is accepted; missing secondary
    /// required files are reported as warnings and in <see cref="GameInstallInfo.MissingRequiredFiles"/>.
    /// </summary>
    public static GameValidationResult Validate(string? gamePath)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (!PathUtilities.TryNormalize(gamePath, out var normalized))
        {
            errors.Add("Game path is required.");
            return new GameValidationResult { Errors = errors };
        }

        var directory = normalized;
        if (File.Exists(directory))
        {
            var parent = Path.GetDirectoryName(directory);
            if (!string.IsNullOrEmpty(parent))
            {
                directory = Path.TrimEndingDirectorySeparator(parent);
            }
        }

        if (!Directory.Exists(directory))
        {
            errors.Add($"Game directory was not found: '{directory}'.");
            return new GameValidationResult { Errors = errors };
        }

        var dllPath = PathUtilities.ResolveFile(directory, StardewValleyDllFileName);
        var gameDataPath = PathUtilities.ResolveFile(directory, StardewValleyGameDataDllFileName);
        var monoGamePath = PathUtilities.ResolveFile(directory, MonoGameFrameworkDllFileName);
        var contentDir = PathUtilities.ResolveDirectory(directory, ContentDirectoryName);
        var xTilePath = PathUtilities.ResolveFile(directory, XTileDllFileName);
        var bmFontPath = PathUtilities.ResolveFile(directory, BmFontDllFileName);
        var depsJsonPath = PathUtilities.ResolveFile(directory, DepsJsonFileName);

        var missing = new List<string>();
        if (dllPath is null)
        {
            missing.Add(StardewValleyDllFileName);
            errors.Add(
                $"'{StardewValleyDllFileName}' was not found in '{directory}'. The folder does not look like a Stardew Valley install.");
        }

        if (gameDataPath is null)
        {
            missing.Add(StardewValleyGameDataDllFileName);
            warnings.Add($"Required file is missing: '{StardewValleyGameDataDllFileName}'.");
        }

        if (monoGamePath is null)
        {
            missing.Add(MonoGameFrameworkDllFileName);
            warnings.Add($"Required file is missing: '{MonoGameFrameworkDllFileName}'.");
        }

        if (contentDir is null)
        {
            missing.Add(ContentDirectoryName);
            errors.Add($"'{ContentDirectoryName}' directory was not found in '{directory}'.");
        }

        if (xTilePath is null)
        {
            missing.Add(XTileDllFileName);
            warnings.Add($"Required file is missing: '{XTileDllFileName}'.");
        }

        if (bmFontPath is null)
        {
            missing.Add(BmFontDllFileName);
            warnings.Add($"Required file is missing: '{BmFontDllFileName}'.");
        }

        string? version = null;
        if (depsJsonPath is not null)
        {
            version = TryReadVersionFromDepsJson(depsJsonPath, warnings);
        }

        if (version is null && dllPath is not null)
        {
            version = TryReadAssemblyVersion(dllPath) ?? TryReadFileVersion(dllPath);
        }

        var install = new GameInstallInfo
        {
            GamePath = directory,
            Version = version,
            LauncherHint = DetectLauncher(directory, directory),
            RequiredFilesPresent = missing.Count == 0,
            MissingRequiredFiles = missing,
            StardewValleyDllPath = dllPath,
            StardewValleyGameDataDllPath = gameDataPath,
            MonoGamePath = monoGamePath,
            ContentDirPath = contentDir,
            XTileDllPath = xTilePath,
            BmFontDllPath = bmFontPath,
            DepsJsonPath = depsJsonPath,
        };

        return new GameValidationResult
        {
            Errors = errors,
            Warnings = warnings,
            Game = install,
        };
    }

    public static Task<GameValidationResult> ValidateAsync(
        string? gamePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() => Validate(gamePath), cancellationToken);
    }

    private static GameLauncherHint DetectLauncher(string directory, string normalizedPath)
    {
        if (HasGogMarker(directory))
        {
            return GameLauncherHint.GOG;
        }

        if (HasSteamMarker(directory))
        {
            return GameLauncherHint.Steam;
        }

        var segments = normalizedPath.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        foreach (var segment in segments)
        {
            if (segment.Equals("steamapps", StringComparison.OrdinalIgnoreCase) ||
                segment.Equals("steam", StringComparison.OrdinalIgnoreCase) ||
                segment.Equals("steamlibrary", StringComparison.OrdinalIgnoreCase))
            {
                return GameLauncherHint.Steam;
            }

            if (segment.Contains("gog", StringComparison.OrdinalIgnoreCase))
            {
                return GameLauncherHint.GOG;
            }
        }

        return GameLauncherHint.Unknown;
    }

    private static bool HasGogMarker(string directory)
    {
        if (PathUtilities.ResolveFile(directory, "galaxy.dll") is not null ||
            PathUtilities.ResolveFile(directory, "galaxy64.dll") is not null)
        {
            return true;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                var name = Path.GetFileName(file);
                if (name.StartsWith("goggame-", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("gog.ico", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Marker detection is best-effort only.
        }

        return false;
    }

    private static bool HasSteamMarker(string directory)
        => PathUtilities.ResolveFile(directory, "steam_appid.txt") is not null ||
           PathUtilities.ResolveFile(directory, "steam_api.dll") is not null ||
           PathUtilities.ResolveFile(directory, "steam_api64.dll") is not null;

    private static string? TryReadVersionFromDepsJson(string path, List<string> warnings)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (TryGetProperty(root, "targets", out var targets) && targets.ValueKind == JsonValueKind.Object)
            {
                foreach (var target in targets.EnumerateObject())
                {
                    if (target.Value.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    foreach (var library in target.Value.EnumerateObject())
                    {
                        if (TryExtractDepsVersion(library.Name, out var version))
                        {
                            return version;
                        }
                    }
                }
            }

            if (TryGetProperty(root, "libraries", out var libraries) && libraries.ValueKind == JsonValueKind.Object)
            {
                foreach (var library in libraries.EnumerateObject())
                {
                    if (TryExtractDepsVersion(library.Name, out var version))
                    {
                        return version;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            warnings.Add($"Could not read {DepsJsonFileName}: {ex.Message}");
        }

        return null;
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryExtractDepsVersion(string libraryName, out string version)
    {
        version = string.Empty;
        foreach (var prefix in new[] { "Stardew Valley/", "StardewValley/" })
        {
            if (!libraryName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var candidate = libraryName[prefix.Length..].Trim();
            if (candidate.Length > 0 && !candidate.Contains('/'))
            {
                version = candidate;
                return true;
            }
        }

        return false;
    }

    private static string? TryReadAssemblyVersion(string dllPath)
    {
        try
        {
            var name = AssemblyName.GetAssemblyName(dllPath);
            var version = name.Version;
            return version is null || version == new Version(0, 0, 0, 0)
                ? null
                : version.ToString();
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException or ArgumentException or SecurityException)
        {
            return null;
        }
    }

    private static string? TryReadFileVersion(string dllPath)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(dllPath);
            if (!string.IsNullOrWhiteSpace(info.FileVersion) && info.FileVersion != "0.0.0.0")
            {
                return info.FileVersion.Trim();
            }

            if (!string.IsNullOrWhiteSpace(info.ProductVersion) && info.ProductVersion != "0.0.0.0")
            {
                return info.ProductVersion.Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }

        return null;
    }
}
