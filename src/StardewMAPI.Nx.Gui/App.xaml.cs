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
        SettingsStore.TryLoad(SettingsStore.DefaultPath, out var settings, out var loadError);
        ThemeManager.Apply(ThemeSupport.IsDark(settings.Theme, ThemeSupport.IsSystemLightTheme()));
        var window = new MainWindow(settings, loadError);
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
        var environmentRoot = (Environment.GetEnvironmentVariable(RepoLocator.RootEnvironmentVariable) ?? string.Empty).Trim();
        var hasEnvironmentRoot = environmentRoot.Length > 0;
        if (hasEnvironmentRoot && RuntimeRootValidation.IsUsable(new SystemProbe(), environmentRoot))
        {
            // Keep the startup log empty for development checkouts without an embedded payload;
            // in a release single-file exe report that the explicit root overrides the payload.
            return EmbeddedRuntime.HasPayload(assembly)
                ? $"runtime: using {RepoLocator.RootEnvironmentVariable}='{environmentRoot}' from the environment instead of the embedded runtime."
                : string.Empty;
        }

        if (!EmbeddedRuntime.HasPayload(assembly))
        {
            return hasEnvironmentRoot
                ? $"runtime: warning: {RepoLocator.RootEnvironmentVariable}='{environmentRoot}' is not a StardewMAPI-nx checkout or CLI root."
                : string.Empty;
        }

        try
        {
            var cacheRoot = UserDataPaths.ResolveRuntimeCacheRoot();
            var lastLine = string.Empty;
            using var payload = EmbeddedRuntime.OpenPayload(assembly);
            var extracted = EmbeddedRuntime.EnsureExtracted(payload, cacheRoot, line => lastLine = line);
            Environment.SetEnvironmentVariable(RepoLocator.RootEnvironmentVariable, extracted);
            var notice = lastLine.Length > 0 ? lastLine + "; using it as repo root." : $"runtime: bundled release payload at {extracted}";
            return hasEnvironmentRoot
                ? $"runtime: ignoring {RepoLocator.RootEnvironmentVariable}='{environmentRoot}' (not a StardewMAPI-nx checkout or CLI root); {notice}"
                : notice;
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
