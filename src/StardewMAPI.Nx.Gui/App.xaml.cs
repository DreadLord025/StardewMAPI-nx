using System.IO;
using System.Windows;
using StardewMAPI.Nx.Gui.Core;

namespace StardewMAPI.Nx.Gui;

public partial class App : Application
{
    private const string ExtractRuntimeArgument = "--extract-runtime";

    /// <summary>One startup line for the build log (embedded runtime extraction status).</summary>
    internal static string StartupNotice { get; private set; } = string.Empty;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var assembly = typeof(App).Assembly;
        var args = e.Args ?? [];

        // Hidden headless mode for build verification: extract the embedded payload to <dir> and exit.
        var extractIndex = Array.FindIndex(args, static arg => string.Equals(arg, ExtractRuntimeArgument, StringComparison.OrdinalIgnoreCase));
        if (extractIndex >= 0)
        {
            var targetRoot = extractIndex + 1 < args.Length ? args[extractIndex + 1] : string.Empty;
            var exitCode = ExtractRuntimeHeadless(assembly, targetRoot);
            Shutdown(exitCode);
            return;
        }

        StartupNotice = EnsureEmbeddedRuntime(assembly);
        SettingsStore.TryLoad(SettingsStore.DefaultPath, out var settings, out _);
        ThemeManager.Apply(ThemeSupport.IsDark(settings.Theme, ThemeSupport.IsSystemLightTheme()));
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    /// <summary>
    /// Extracts the embedded release payload (if any) into %LOCALAPPDATA%\StardewMAPI-nx\runtime and
    /// points STARDEWMAPI_NX_ROOT at it, so repo/CLI resolution falls back to the bundled runtime.
    /// Development builds without an embedded payload leave the environment untouched.
    /// </summary>
    private static string EnsureEmbeddedRuntime(System.Reflection.Assembly assembly)
    {
        if (!EmbeddedRuntime.HasPayload(assembly))
        {
            return string.Empty;
        }

        try
        {
            var cacheRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "StardewMAPI-nx",
                "runtime");
            var lastLine = string.Empty;
            using var payload = EmbeddedRuntime.OpenPayload(assembly);
            var extracted = EmbeddedRuntime.EnsureExtracted(payload, cacheRoot, line => lastLine = line);
            Environment.SetEnvironmentVariable(RepoLocator.RootEnvironmentVariable, extracted);
            return lastLine.Length > 0 ? lastLine + "; using it as repo root." : $"runtime: bundled release payload at {extracted}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            return "error: embedded runtime extraction failed: " + ex.Message;
        }
    }

    private static int ExtractRuntimeHeadless(System.Reflection.Assembly assembly, string targetRoot)
    {
        if (string.IsNullOrWhiteSpace(targetRoot))
        {
            return 2;
        }

        try
        {
            using var payload = EmbeddedRuntime.OpenPayload(assembly);
            EmbeddedRuntime.EnsureExtracted(payload, Path.GetFullPath(targetRoot), null);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            return 1;
        }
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
