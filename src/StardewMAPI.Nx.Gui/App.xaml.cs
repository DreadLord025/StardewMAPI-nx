using System.Windows;
using StardewMAPI.Nx.Gui.Core;

namespace StardewMAPI.Nx.Gui;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        SettingsStore.TryLoad(SettingsStore.DefaultPath, out var settings, out _);
        ThemeManager.Apply(ThemeSupport.IsDark(settings.Theme, ThemeSupport.IsSystemLightTheme()));
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }
}

/// <summary>Swaps the palette resource dictionary (first merged dictionary) between Light.xaml and Dark.xaml.</summary>
internal static class ThemeManager
{
    public static void Apply(bool dark)
    {
        var merged = Application.Current.Resources.MergedDictionaries;
        var palette = new ResourceDictionary
        {
            Source = new Uri(dark ? "pack://application:,,,/Themes/Dark.xaml" : "pack://application:,,,/Themes/Light.xaml", UriKind.Absolute),
        };

        if (merged.Count > 0)
        {
            merged[0] = palette;
        }
        else
        {
            merged.Add(palette);
        }
    }
}
