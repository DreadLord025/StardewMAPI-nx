using System.ComponentModel;
using System.Diagnostics;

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

        var resolvedPath = RepoLocator.TryGetFullPath(requestedPath);
        if (resolvedPath is null)
        {
            return new GameInspection
            {
                RequestedPath = requestedPath,
                Errors = [$"Invalid game path '{requestedPath}'."],
            };
        }

        var exists = Directory.Exists(resolvedPath);
        var errors = new List<string>();
        var warnings = new List<string>();
        var checks = new List<GameCheck>();

        var stardewDll = Path.Combine(resolvedPath, "Stardew Valley.dll");
        var contentDirectory = Path.Combine(resolvedPath, "Content");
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
        checks.Add(FileCheck("StardewValley.GameData.dll", Path.Combine(resolvedPath, "StardewValley.GameData.dll"), required: false));
        checks.Add(FileCheck("MonoGame.Framework.dll", Path.Combine(resolvedPath, "MonoGame.Framework.dll"), required: false));
        checks.Add(FileCheck("xTile.dll", Path.Combine(resolvedPath, "xTile.dll"), required: false));
        checks.Add(FileCheck("BmFont.dll", Path.Combine(resolvedPath, "BmFont.dll"), required: false));
        checks.Add(new GameCheck
        {
            Name = "Launch executable",
            Kind = "file",
            Required = false,
            Present = foundExecutable is not null,
            Path = foundExecutable ?? executableCandidates[0],
            Detail = foundExecutable is null ? "Stardew Valley.exe / StardewValley not found" : null,
        });

        if (!exists)
        {
            errors.Add($"Game directory not found: {resolvedPath}");
            return new GameInspection
            {
                RequestedPath = requestedPath,
                ResolvedPath = resolvedPath,
                Exists = false,
                IsValid = false,
                Checks = checks,
                Warnings = warnings,
                Errors = errors,
            };
        }

        var hasGameAssembly = File.Exists(stardewDll);
        var hasContent = Directory.Exists(contentDirectory);
        if (!hasGameAssembly)
        {
            errors.Add($"Required file not found: {stardewDll}");
        }

        if (!hasContent)
        {
            errors.Add($"Required directory not found: {contentDirectory}");
        }

        var optionalAssemblies = new[]
        {
            "StardewValley.GameData.dll",
            "MonoGame.Framework.dll",
            "xTile.dll",
            "BmFont.dll",
        };
        var missingOptional = optionalAssemblies
            .Where(name => !File.Exists(Path.Combine(resolvedPath, name)))
            .ToArray();
        if (missingOptional.Length > 0)
        {
            warnings.Add($"Game directory is missing expected desktop assemblies: {string.Join(", ", missingOptional)}.");
        }

        if (foundExecutable is null)
        {
            warnings.Add("No launch executable found (Stardew Valley.exe / StardewValley); managed assemblies and Content are present.");
        }

        var detectedVersion = default(string);
        var versionSource = default(string);
        foreach (var candidate in new[] { stardewDll, executableCandidates[0], executableCandidates[1] })
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            try
            {
                var info = FileVersionInfo.GetVersionInfo(candidate);
                var version = FirstNonEmpty(info.ProductVersion, info.FileVersion);
                if (version is not null)
                {
                    detectedVersion = version;
                    versionSource = Path.GetFileName(candidate);
                    break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception)
            {
                // Version metadata is best-effort only.
            }
        }

        var isValid = exists && hasGameAssembly && hasContent;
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

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value))?.Trim();
}
