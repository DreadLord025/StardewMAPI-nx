using System.Text.Json;
using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Gui.Core;

/// <summary>What the build produces: a single installable NSP or the SD-card package/NRO layout.</summary>
public enum OutputKind
{
    Nsp,
    SdPackage,
}

/// <summary>How mod DLLs are collected for AOT (minimal is the current CLI default).</summary>
public enum ModAotMode
{
    Minimal,
    Full,
}

/// <summary>
/// AOT profile passed to the CLI as <c>--aot-mode</c>: <see cref="Fast"/> is the default
/// standard Mono AOT; <see cref="Optimized"/> is LLVM AOT plus Mono generic-instance dedup
/// (<c>--aot-mode optimized</c>; much slower to compile, smaller and faster code).
/// </summary>
public enum AotMode
{
    Fast,
    Optimized,
}

/// <summary>Docker wrapping of the aot/link stages.</summary>
public enum DockerMode
{
    Auto,
    Force,
    Disable,
}

/// <summary>
/// Persisted GUI form values. Only the <see cref="KeysFile"/> path is stored, never the
/// file contents (prod.keys never enters settings, logs or the repository).
/// </summary>
public sealed class GuiSettings
{
    public const string DefaultTitleId = "0100535444570000";
    public const string DefaultTitleName = "StardewMAPI-nx";
    public const string DefaultAuthor = "StardewMAPI-nx contributors";
    public const string DefaultVersion = "0.1.0";
    public const string DefaultDockerImage = "stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023";

    /// <summary>Base image tag earlier GUI builds saved as the default; migrated to <see cref="DefaultDockerImage"/> on load.</summary>
    public const string LegacyDefaultDockerImage = "stardewmapi-nx-toolchain:20260219-rel3";

    public const string DefaultIconRelativePath = "scripts/nsp/icon-256.jpg";

    public string GameDir { get; set; } = string.Empty;

    public string ModsDir { get; set; } = string.Empty;

    public string KeysFile { get; set; } = string.Empty;

    public string OutputDir { get; set; } = string.Empty;

    public string WorkDir { get; set; } = string.Empty;

    public string TitleId { get; set; } = DefaultTitleId;

    public string TitleName { get; set; } = DefaultTitleName;

    public string Author { get; set; } = DefaultAuthor;

    public string Version { get; set; } = DefaultVersion;

    public string IconPath { get; set; } = DefaultIconRelativePath;

    public OutputKind OutputKind { get; set; } = OutputKind.Nsp;

    public ModAotMode ModAot { get; set; } = ModAotMode.Minimal;

    public AotMode AotMode { get; set; } = AotMode.Fast;

    public bool BakeMods { get; set; } = true;

    public bool GenerateContentReaders { get; set; } = true;

    public bool JsonSaves { get; set; }

    public bool Zip { get; set; }

    public bool Fresh { get; set; }

    public string FromStage { get; set; } = string.Empty;

    public DockerMode Docker { get; set; } = DockerMode.Auto;

    public string DockerImage { get; set; } = DefaultDockerImage;

    public string InputsDir { get; set; } = string.Empty;

    public string RepoRoot { get; set; } = string.Empty;

    public string CliDll { get; set; } = string.Empty;

    public string ContentRoot { get; set; } = string.Empty;

    public static string DefaultWorkDir() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StardewMAPI-nx",
        "work");

    public static GuiSettings CreateDefault() => new() { WorkDir = DefaultWorkDir() };
}

/// <summary>Loads/saves <see cref="GuiSettings"/> as JSON (default: %APPDATA%\StardewMAPI-nx\gui-settings.json).</summary>
public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "StardewMAPI-nx",
        "gui-settings.json");

    /// <summary>
    /// Returns true when <paramref name="path"/> was read and parsed. A missing file is not
    /// an error (<paramref name="error"/> stays null, defaults are returned); an unreadable or
    /// malformed file sets <paramref name="error"/> and falls back to defaults.
    /// </summary>
    public static bool TryLoad(string path, out GuiSettings settings, out string? error)
    {
        settings = GuiSettings.CreateDefault();
        error = null;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<GuiSettings>(File.ReadAllText(path), JsonOptions);
            if (loaded is null)
            {
                error = "settings file contains no settings";
                return false;
            }

            settings = Normalize(loaded);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Repairs null strings, migrates the old default Docker image, and never lets a partial file crash callers.</summary>
    private static GuiSettings Normalize(GuiSettings settings)
    {
        settings.GameDir ??= string.Empty;
        settings.ModsDir ??= string.Empty;
        settings.KeysFile ??= string.Empty;
        settings.OutputDir ??= string.Empty;
        settings.WorkDir ??= string.Empty;
        settings.TitleId ??= GuiSettings.DefaultTitleId;
        settings.TitleName ??= GuiSettings.DefaultTitleName;
        settings.Author ??= GuiSettings.DefaultAuthor;
        settings.Version ??= GuiSettings.DefaultVersion;
        settings.IconPath ??= GuiSettings.DefaultIconRelativePath;
        settings.FromStage ??= string.Empty;
        settings.DockerImage = string.IsNullOrWhiteSpace(settings.DockerImage)
            || string.Equals(settings.DockerImage.Trim(), GuiSettings.LegacyDefaultDockerImage, StringComparison.Ordinal)
            ? GuiSettings.DefaultDockerImage
            : settings.DockerImage.Trim();
        settings.InputsDir ??= string.Empty;
        settings.RepoRoot ??= string.Empty;
        settings.CliDll ??= string.Empty;
        settings.ContentRoot ??= string.Empty;
        return settings;
    }

    public static GuiSettings Load(string path) => TryLoad(path, out var settings, out _) ? settings : GuiSettings.CreateDefault();

    public static void Save(string path, GuiSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(settings);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = fullPath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(tempPath, fullPath, overwrite: true);
    }
}
