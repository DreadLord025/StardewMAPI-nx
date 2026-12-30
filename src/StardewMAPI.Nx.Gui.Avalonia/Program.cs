using System.Diagnostics;
using Avalonia;
using StardewMAPI.Nx.Gui.Core;

namespace StardewMAPI.Nx.Gui.Avalonia;

/// <summary>
/// Entry point of the cross-platform Builder binary. With no arguments it extracts the embedded
/// runtime payload and opens the Avalonia GUI; with CLI arguments it delegates to the bundled
/// plain CLI binary (<c>bin/stardewmapi-nx</c>) with <c>STARDEWMAPI_NX_ROOT</c> pointing at the
/// extracted runtime. <c>--extract-runtime &lt;dir&gt;</c>, help and version are handled here
/// without starting Avalonia.
/// </summary>
internal static class Program
{
    internal static IReadOnlyList<string> StartupLog { get; private set; } = [];

    internal static string RuntimeRoot { get; private set; } = string.Empty;

    [STAThread]
    public static int Main(string[] args) => RunAsync(args).GetAwaiter().GetResult();

    internal static async Task<int> RunAsync(string[] args)
    {
        var assembly = typeof(Program).Assembly;
        var decision = CliDispatch.Classify(args);
        switch (decision.Mode)
        {
            case GuiStartMode.ExtractRuntime:
                return ExtractRuntimeHeadless(assembly, args);

            case GuiStartMode.Help:
                Console.Out.WriteLine(CliDispatch.GeneralHelp(CliDispatch.CliVersion));
                return 0;

            case GuiStartMode.Version:
                Console.Out.WriteLine(CliDispatch.VersionText(CliDispatch.CliVersion));
                return 0;

            case GuiStartMode.Cli:
                return await RunCliAsync(assembly, args).ConfigureAwait(false);

            default:
            {
                var (root, log) = PrepareGuiRuntime(assembly);
                RuntimeRoot = root;
                StartupLog = log;
                return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            }
        }
    }

    private static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect();

    /// <summary>Extracts the embedded payload for GUI mode and sets STARDEWMAPI_NX_ROOT.</summary>
    private static (string Root, List<string> Log) PrepareGuiRuntime(System.Reflection.Assembly assembly)
    {
        var log = new List<string>();
        var environmentRoot = (Environment.GetEnvironmentVariable(RepoLocator.RootEnvironmentVariable) ?? string.Empty).Trim();
        var hasEnvironmentRoot = environmentRoot.Length > 0;
        if (hasEnvironmentRoot && RuntimeRootValidation.IsUsable(new SystemProbe(), environmentRoot))
        {
            log.Add($"runtime: {RepoLocator.RootEnvironmentVariable} is set in the environment; using '{environmentRoot}' instead of the embedded runtime.");
            return (environmentRoot, log);
        }

        if (hasEnvironmentRoot)
        {
            log.Add($"runtime: warning: {RepoLocator.RootEnvironmentVariable}='{environmentRoot}' is not a StardewMAPI-nx checkout or CLI root; ignoring it.");
        }

        if (!EmbeddedRuntime.HasPayload(assembly))
        {
            return (hasEnvironmentRoot ? environmentRoot : string.Empty, log);
        }

        try
        {
            var cacheRoot = UserDataPaths.ResolveRuntimeCacheRoot();
            using var payload = EmbeddedRuntime.OpenPayload(assembly);
            var extracted = EmbeddedRuntime.EnsureExtracted(payload, cacheRoot, log.Add);
            Environment.SetEnvironmentVariable(RepoLocator.RootEnvironmentVariable, extracted);
            log.Add($"runtime: using {extracted} as {RepoLocator.RootEnvironmentVariable} (cache root: {cacheRoot}; delete it to undo)");
            return (extracted, log);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            log.Add("error: embedded runtime extraction failed: " + ex.Message);
            return (string.Empty, log);
        }
    }

    private static int ExtractRuntimeHeadless(System.Reflection.Assembly assembly, string[] args)
    {
        var index = Array.FindIndex(args, static arg => string.Equals(arg, CliDispatch.ExtractRuntimeArgument, StringComparison.OrdinalIgnoreCase));
        var targetRoot = index >= 0 && index + 1 < args.Length ? args[index + 1] : string.Empty;
        if (string.IsNullOrWhiteSpace(targetRoot))
        {
            Console.Error.WriteLine($"error: {CliDispatch.ExtractRuntimeArgument} requires a target directory.");
            return 2;
        }

        if (!EmbeddedRuntime.HasPayload(assembly))
        {
            Console.Error.WriteLine("error: this build has no embedded runtime payload (StardewMAPI.Nx.release-payload.zip).");
            return 2;
        }

        try
        {
            using var payload = EmbeddedRuntime.OpenPayload(assembly);
            var extracted = EmbeddedRuntime.EnsureExtracted(payload, Path.GetFullPath(targetRoot), line => Console.Error.WriteLine(line));
            Console.Out.WriteLine(extracted);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine($"error: embedded runtime extraction failed: {ex.Message}");
            return 1;
        }
    }

    /// <summary>
    /// CLI mode: make sure the runtime is extracted, locate the bundled plain CLI binary
    /// (or a repo-built CLI in a development checkout) and run it with inherited stdio.
    /// </summary>
    private static async Task<int> RunCliAsync(System.Reflection.Assembly assembly, string[] args)
    {
        var root = Environment.GetEnvironmentVariable(RepoLocator.RootEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(root) && !RuntimeRootValidation.IsUsable(new SystemProbe(), root))
        {
            Console.Error.WriteLine($"runtime: warning: {RepoLocator.RootEnvironmentVariable}='{root.Trim()}' is not a StardewMAPI-nx checkout or CLI root; ignoring it.");
            root = null;
            Environment.SetEnvironmentVariable(RepoLocator.RootEnvironmentVariable, null);
        }

        if (string.IsNullOrWhiteSpace(root))
        {
            if (!EmbeddedRuntime.HasPayload(assembly))
            {
                Console.Error.WriteLine("error: this build has no embedded runtime payload and STARDEWMAPI_NX_ROOT is not set; use a release binary or set STARDEWMAPI_NX_ROOT to a repository checkout.");
                return 1;
            }

            try
            {
                var cacheRoot = UserDataPaths.ResolveRuntimeCacheRoot();
                using var payload = EmbeddedRuntime.OpenPayload(assembly);
                root = EmbeddedRuntime.EnsureExtracted(payload, cacheRoot, line => Console.Error.WriteLine(line));
                Environment.SetEnvironmentVariable(RepoLocator.RootEnvironmentVariable, root);
                Console.Error.WriteLine($"runtime: using {root} as {RepoLocator.RootEnvironmentVariable} (cache root: {cacheRoot}; delete it to undo)");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
            {
                Console.Error.WriteLine($"error: embedded runtime extraction failed: {ex.Message}");
                return 1;
            }
        }

        root = root.Trim();
        CliInvocation invocation;
        var bundled = CliDispatch.FindBundledCli(root, File.Exists, OperatingSystem.IsWindows());
        if (bundled is not null)
        {
            EnsureExecutable(bundled);
            invocation = CliInvocation.ForExecutable(bundled);
        }
        else
        {
            var location = CliLocator.FindCliDll(new SystemProbe(), root);
            if (location.Path is null)
            {
                Console.Error.WriteLine($"error: bundled CLI binary not found under {Path.Combine(root, "bin")} (and no repository CLI DLL was discovered).");
                return 1;
            }

            invocation = CliLocator.ResolveInvocation(location.Path);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = invocation.FileName,
            UseShellExecute = false,
        };
        foreach (var argument in invocation.WithArguments(args))
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment[RepoLocator.RootEnvironmentVariable] = root;
        ProvisioningPolicy.ApplyAutoProvisionEnvironment(startInfo.Environment, "1", _ => Environment.GetEnvironmentVariable(ProvisioningPolicy.ForceEnvironmentVariable));

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                Console.Error.WriteLine($"error: failed to start {invocation.FileName}");
                return 1;
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Console.Error.WriteLine($"error: failed to start {invocation.FileName}: {ex.Message}");
            return 1;
        }

        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
            }
        };
        Console.CancelKeyPress += handler;
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode;
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }

    private static void EnsureExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var mode = File.GetUnixFileMode(path);
            const UnixFileMode ExecuteBits = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            if ((mode & ExecuteBits) != ExecuteBits)
            {
                File.SetUnixFileMode(path, mode | ExecuteBits);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
        }
    }
}
