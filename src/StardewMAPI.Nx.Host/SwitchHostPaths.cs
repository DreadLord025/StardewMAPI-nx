#nullable enable
using System;
using System.IO;

namespace StardewMAPI.Nx.Host;

/// <summary>The Switch/AOT embedded SMAPI host paths (SD/NRO layout and NSP/RomFS content root).</summary>
/// <remarks>
/// <para>
/// The SD paths are POSIX-rooted without a device prefix: the native launcher sets <c>HOME=/stardew/home</c>
/// and <c>XDG_*</c> under it, moves the current directory to <c>sdmc:/stardew</c> before <c>mono_jit_exec</c> and
/// newlib resolves device-less rooted paths on the current directory's device (the SD card). .NET's Unix
/// <c>Path.GetFullPath</c> treats <c>sdmc:/...</c> strings as relative paths and mangles them, so the host uses
/// <c>/stardew/...</c> strings: the game root is <c>/stardew</c>, the game's <c>LocalApplicationData</c>
/// directory (<c>XDG_DATA_HOME</c>) is <c>/stardew/home/.local/share/StardewValley</c> (ErrorLogs, SMAPI data), the
/// game's <c>ApplicationData</c> directory (<c>XDG_CONFIG_HOME</c>) is <c>/stardew/home/.config/StardewValley</c>
/// (the game's <c>Saves</c> folder and <c>startup_preferences</c>), the launcher log and SMAPI log directory is
/// <c>/stardew/logs</c>, SMAPI's internal files are <c>/stardew/smapi-internal</c> and baked mod data directories
/// live under <c>/stardew/Mods/&lt;folder&gt;</c>.
/// </para>
/// <para>
/// <see cref="ContentPath"/> resolves to <c>romfs:/Content</c> for NSP builds: the launcher detects the embedded
/// Program NCA RomFS Content (<c>romfs:/Content/ContentHashes.json</c>) and exports
/// <see cref="ContentRootEnvVar"/> (<c>STARDEWMAPI_NX_CONTENT_ROOT=romfs:/Content</c>), which native
/// <c>fopen</c> paths (MonoGame's content manager) read through libnx's <c>romfs:</c> devoptab. NRO/SD builds have
/// no RomFS Content and fall back to the SD copy at <see cref="SdContentPath"/>.
/// </para>
/// </remarks>
public static class SwitchHostPaths
{
    /// <summary>The SD-card game root (<c>sdmc:/stardew</c> on the cwd device).</summary>
    public const string GamePath = "/stardew";

    /// <summary>The SD-card <c>Content</c> directory (NRO/SD layout and fallback).</summary>
    public const string SdContentPath = "/stardew/Content";

    /// <summary>The embedded Program NCA RomFS <c>Content</c> root used by NSP builds.</summary>
    public const string RomfsContentPath = "romfs:/Content";

    /// <summary>Environment variable set by the launcher to <see cref="RomfsContentPath"/> when RomFS Content is present.</summary>
    public const string ContentRootEnvVar = "STARDEWMAPI_NX_CONTENT_ROOT";

    /// <summary>The content manifest file name probed under <see cref="RomfsContentPath"/>.</summary>
    public const string ContentHashesFile = "ContentHashes.json";

    /// <summary>The game's Content directory: <see cref="RomfsContentPath"/> for NSP builds when available, else <see cref="SdContentPath"/>.</summary>
    public static string ContentPath => ResolveContentPath();

    /// <summary>The directory holding SMAPI's internal files (<c>config.json</c>, <c>metadata.json</c>, <c>i18n/</c>).</summary>
    public const string InternalFilesPath = "/stardew/smapi-internal";

    /// <summary>Stardew Valley's app-data directory (<c>HOME=/stardew/home</c>, <c>XDG_DATA_HOME=/stardew/home/.local/share</c>).</summary>
    public const string DataPath = "/stardew/home/.local/share/StardewValley";

    /// <summary>The launcher and SMAPI log directory.</summary>
    public const string LogDir = "/stardew/logs";

    /// <summary>The root of the baked mod data directories referenced by <c>BakedModEntry.DirectoryPath</c>.</summary>
    public const string ModsPath = "/stardew/Mods";

    /// <summary>
    /// The game's saves directory: <c>Program.GetSavesFolder()</c> resolves <c>SpecialFolder.ApplicationData</c>
    /// on Unix to <c>XDG_CONFIG_HOME</c> (<c>/stardew/home/.config</c>), so saves live in the config folder next
    /// to <c>startup_preferences</c>, not under <see cref="DataPath"/> (<c>XDG_DATA_HOME</c>, used for ErrorLogs).
    /// </summary>
    public const string SavesPath = "/stardew/home/.config/StardewValley/Saves";

    /// <summary>Resolve the content root: the launcher's RomFS override, a <c>romfs:/Content/ContentHashes.json</c> probe, or <see cref="SdContentPath"/>.</summary>
    /// <returns><see cref="RomfsContentPath"/> when the launcher reported NSP RomFS Content (or the manifest exists on <c>romfs:</c>), otherwise <see cref="SdContentPath"/>.</returns>
    public static string ResolveContentPath()
    {
        string? root = Environment.GetEnvironmentVariable(ContentRootEnvVar);
        if (!string.IsNullOrWhiteSpace(root))
            return root.Trim();

        try
        {
            if (File.Exists(RomfsContentPath + "/" + ContentHashesFile))
                return RomfsContentPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // A path probe must never fail host construction; fall back to the SD Content directory.
        }

        return SdContentPath;
    }

    /// <summary>Get the host data directory for a mod folder under <see cref="ModsPath"/> (for example <c>NPCMapLocations</c>).</summary>
    /// <param name="folderName">The mod folder name relative to <see cref="ModsPath"/>.</param>
    /// <returns>The host directory <c>/stardew/Mods/&lt;folderName&gt;</c>.</returns>
    /// <exception cref="ArgumentException"><paramref name="folderName"/> is <c>null</c>, empty or whitespace.</exception>
    public static string ModDirectory(string folderName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderName);
        return ModsPath + "/" + folderName.Trim().Trim('/');
    }
}
