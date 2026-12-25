namespace StardewMAPI.Nx.Cli;

/// <summary>
/// Resolves the portable per-user data directory shared by the extracted release runtime and the
/// auto-provisioned tools. Per platform:
/// macOS <c>~/Library/Application Support/StardewMAPI-nx</c>,
/// Linux <c>$XDG_DATA_HOME/StardewMAPI-nx</c> when <c>XDG_DATA_HOME</c> is set to an absolute path,
/// else <c>~/.local/share/StardewMAPI-nx</c>,
/// Windows <c>%LOCALAPPDATA%\StardewMAPI-nx</c>. Nothing here is machine- or user-specific.
/// Layout: <c>runtime/&lt;hash12&gt;</c> (extracted embedded payload), <c>tools/</c>, <c>downloads/</c>.
/// </summary>
internal static class UserDataPaths
{
    public const string AppDirectoryName = "StardewMAPI-nx";

    public const string XdgDataHomeVariable = "XDG_DATA_HOME";

    /// <summary>Returns the per-user data root, e.g. <c>/home/alice/.local/share/StardewMAPI-nx</c>.</summary>
    public static string ResolveDataRoot() => ResolveDataRoot(
        Environment.GetEnvironmentVariable(XdgDataHomeVariable),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        OperatingSystem.IsWindows(),
        OperatingSystem.IsMacOS(),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetEnvironmentVariable("HOME"),
        Environment.CurrentDirectory);

    /// <summary>Linux/Windows overload kept for existing callers and tests.</summary>
    internal static string ResolveDataRoot(
        string? xdgDataHome,
        string? userProfile,
        bool isWindows,
        string? localAppData,
        string? home,
        string? fallbackDirectory) =>
        ResolveDataRoot(xdgDataHome, userProfile, isWindows, isMacOS: false, localAppData, home, fallbackDirectory);

    /// <summary>Pure resolver used by <see cref="ResolveDataRoot()"/> and unit tests.</summary>
    internal static string ResolveDataRoot(
        string? xdgDataHome,
        string? userProfile,
        bool isWindows,
        bool isMacOS,
        string? localAppData,
        string? home,
        string? fallbackDirectory)
    {
        if (isWindows)
        {
            var baseDir = FirstNonEmpty(localAppData, userProfile, home, fallbackDirectory) ?? ".";
            return Path.GetFullPath(Path.Combine(baseDir, AppDirectoryName));
        }

        if (isMacOS)
        {
            var homeDir = FirstNonEmpty(home, userProfile, fallbackDirectory) ?? ".";
            return Path.GetFullPath(Path.Combine(homeDir, "Library", "Application Support", AppDirectoryName));
        }

        // XDG Base Directory spec: relative $XDG_DATA_HOME values must be ignored.
        if (!string.IsNullOrWhiteSpace(xdgDataHome))
        {
            var xdg = xdgDataHome.Trim();
            if (Path.IsPathRooted(xdg))
            {
                return Path.GetFullPath(Path.Combine(xdg, AppDirectoryName));
            }
        }

        var linuxHome = FirstNonEmpty(home, userProfile, fallbackDirectory) ?? ".";
        return Path.GetFullPath(Path.Combine(linuxHome, ".local", "share", AppDirectoryName));
    }

    /// <summary>Pure runtime cache resolver: <c>&lt;data root&gt;/runtime</c>.</summary>
    internal static string ResolveRuntimeCacheRoot(
        bool isMacOS,
        bool isWindows,
        string? homeDirectory,
        string? localApplicationData,
        string? xdgDataHome) =>
        Path.Combine(
            ResolveDataRoot(xdgDataHome, homeDirectory, isWindows, isMacOS, localApplicationData, homeDirectory, fallbackDirectory: null),
            "runtime");

    /// <summary>Cache root of the extracted embedded runtime payload: <c>&lt;data root&gt;/runtime</c>.</summary>
    public static string ResolveRuntimeCacheRoot() => Path.Combine(ResolveDataRoot(), "runtime");

    /// <summary>Portable tool install root: <c>&lt;data root&gt;/tools</c> (safe for users to delete).</summary>
    public static string ResolveToolsRoot() => Path.Combine(ResolveDataRoot(), "tools");

    /// <summary>Download cache root: <c>&lt;data root&gt;/downloads</c>.</summary>
    public static string ResolveDownloadsRoot() => Path.Combine(ResolveDataRoot(), "downloads");

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }
}
