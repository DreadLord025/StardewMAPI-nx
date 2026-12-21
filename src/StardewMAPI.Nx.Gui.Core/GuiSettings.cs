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

            settings = loaded;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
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
