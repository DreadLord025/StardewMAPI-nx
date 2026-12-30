using System.Text.Json;
using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Gui.Core;

/// <summary>What the build produces: a single installable NSP or the SD-card package/NRO layout.</summary>
public enum OutputKind
{
    Nsp,
    SdPackage,
}

/// <summary>How mod DLLs are collected for AOT: <c>--full-aot-inputs</c> (default) or <c>--minimal-aot-inputs</c>.</summary>
public enum ModAotMode
{
    Full,
    Minimal,
}

/// <summary>GUI colour theme; <see cref="System"/> follows the Windows app theme (light/dark).</summary>
public enum AppTheme
{
    System,
    Light,
    Dark,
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

    /// <summary>
    /// Fixed NACP author. The CLI no longer accepts <c>--author</c>: it always writes this value
    /// into the NSP metadata, so the GUI has no author field and never passes the flag.
    /// </summary>
    public const string FixedAuthor = "DreadLord025";

    public const string DefaultVersion = "1.00";

    /// <summary>Version default saved by earlier GUI builds; migrated to <see cref="DefaultVersion"/> on load.</summary>
    public const string LegacyDefaultVersion = "0.1.0";

    public const string DefaultDockerImage = "stardewmapi-nx-toolchain:20260219-rel3-sdk-net10";

    /// <summary>Previous default Docker image tag (v9.0.23 Release SDK); migrated to <see cref="DefaultDockerImage"/> on load.</summary>
    public const string LegacyV9023DockerImage = "stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023";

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

    public string Version { get; set; } = DefaultVersion;

    public string IconPath { get; set; } = DefaultIconRelativePath;

    public OutputKind OutputKind { get; set; } = OutputKind.Nsp;

    public ModAotMode ModAot { get; set; } = ModAotMode.Full;

    public AotMode AotMode { get; set; } = AotMode.Fast;

    public bool GenerateContentReaders { get; set; } = true;

    public bool JsonSaves { get; set; } = true;

    /// <summary>Opt-in XNB LZX -> raw LZ4 transcode (<c>--lz4-xnb</c>); default off, persisted; absent in older settings files = false.</summary>
    public bool Lz4Xnb { get; set; }

    /// <summary>Enable stage_patch performance diagnostics (<c>--fps-profile</c> + <c>--save-timing</c>); default off because the per-second/per-save marks bloat the hardware log. The GUI passes <c>--no-perf-logging</c> unless checked.</summary>
    public bool PerformanceLogging { get; set; }

    public bool Fresh { get; set; }

    public AppTheme Theme { get; set; } = AppTheme.System;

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

    /// <summary>Copies the settings so a build can use an immutable click-time snapshot across awaits.</summary>
    public GuiSettings Clone() => (GuiSettings)MemberwiseClone();
}

/// <summary>Loads/saves <see cref="GuiSettings"/> as JSON (default: %APPDATA%\StardewMAPI-nx\gui-settings.json).</summary>
public static class SettingsStore
{
    private static readonly object SaveLock = new();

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
                error = "settings file contains no settings" + DescribeQuarantine(path);
                return false;
            }

            settings = Normalize(loaded);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            error = ex.Message + DescribeQuarantine(path);
            return false;
        }
    }

    /// <summary>
    /// Moves an unreadable/malformed settings file aside so the next save does not destroy the
    /// user's previous values. Best-effort: on IO/permission failure the original error is kept.
    /// </summary>
    private static string DescribeQuarantine(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return string.Empty;
            }

            var backup = path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];
            File.Move(path, backup, overwrite: false);
            return $"; corrupt settings backed up to {backup}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return string.Empty;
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
        settings.Version = string.IsNullOrWhiteSpace(settings.Version)
            || string.Equals(settings.Version.Trim(), GuiSettings.LegacyDefaultVersion, StringComparison.Ordinal)
            ? GuiSettings.DefaultVersion
            : settings.Version.Trim();
        settings.IconPath ??= GuiSettings.DefaultIconRelativePath;
        if (!Enum.IsDefined(settings.Theme))
        {
            settings.Theme = AppTheme.System;
        }

        if (!Enum.IsDefined(settings.ModAot))
        {
            settings.ModAot = ModAotMode.Full;
        }

        if (!Enum.IsDefined(settings.AotMode))
        {
            settings.AotMode = AotMode.Fast;
        }

        if (!Enum.IsDefined(settings.OutputKind))
        {
            settings.OutputKind = OutputKind.Nsp;
        }

        if (!Enum.IsDefined(settings.Docker))
        {
            settings.Docker = DockerMode.Auto;
        }

        var legacyImage = settings.DockerImage?.Trim();
        settings.DockerImage = string.IsNullOrEmpty(legacyImage)
            || string.Equals(legacyImage, GuiSettings.LegacyDefaultDockerImage, StringComparison.Ordinal)
            || string.Equals(legacyImage, GuiSettings.LegacyV9023DockerImage, StringComparison.Ordinal)
            ? GuiSettings.DefaultDockerImage
            : legacyImage;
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

        // Unique temp sibling per save so two GUI instances never share/corrupt one .tmp file;
        // flush to disk before the atomic replace and always clean up a failed temp file.
        var tempPath = fullPath + "." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, settings, JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            // In-process saves are serialized; cross-process replace races are retried briefly
            // (Windows returns sharing/access violations while another instance replaces the file).
            lock (SaveLock)
            {
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        File.Move(tempPath, fullPath, overwrite: true);
                        break;
                    }
                    catch (Exception ex) when (attempt < 20 && ex is IOException or UnauthorizedAccessException)
                    {
                        Thread.Sleep(10 + attempt * 5);
                    }
                }
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
