namespace StardewMAPI.Nx.Gui.Core;

/// <summary>Resolves the effective GUI theme (light/dark) from the saved selection and Windows settings.</summary>
public static class ThemeSupport
{
    public const string PersonalizeRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    public const string AppsUseLightThemeValueName = "AppsUseLightTheme";

    /// <summary>True when the resolved theme is dark. <see cref="AppTheme.System"/> follows <paramref name="systemUsesLightTheme"/>.</summary>
    public static bool IsDark(AppTheme theme, bool systemUsesLightTheme) => theme switch
    {
        AppTheme.Dark => true,
        AppTheme.Light => false,
        _ => !systemUsesLightTheme,
    };

    /// <summary>
    /// Reads HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme.
    /// Missing value, non-Windows or unreadable key → light theme.
    /// </summary>
    public static bool IsSystemLightTheme()
    {
        if (!OperatingSystem.IsWindows())
        {
            return true;
        }

        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(PersonalizeRegistryPath);
            return key?.GetValue(AppsUseLightThemeValueName) is not int value || value != 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return true;
        }
    }
}
