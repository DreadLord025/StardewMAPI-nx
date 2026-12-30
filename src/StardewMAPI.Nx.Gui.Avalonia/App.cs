using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using StardewMAPI.Nx.Gui.Core;

namespace StardewMAPI.Nx.Gui.Avalonia;

/// <summary>Avalonia application: Fluent theme (system/light/dark handled per window) and main window startup.</summary>
public sealed class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Expose tools installed by an earlier provision run (<data>/tools) before the first preflight.
            ProvisionedTools.ApplyToProcess(UserDataPaths.ResolveToolsRoot());
            SettingsStore.TryLoad(SettingsStore.DefaultPath, out var settings, out var loadError);
            desktop.MainWindow = new MainWindow(settings, loadError, Program.StartupLog);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
