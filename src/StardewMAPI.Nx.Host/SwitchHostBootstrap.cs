#nullable enable
using System;
using System.IO;
using StardewModdingAPI.Hosting;

namespace StardewMAPI.Nx.Host;

/// <summary>Records the process exit code requested by SMAPI through <see cref="IPlatformHost.Exit"/>.</summary>
/// <remarks>
/// SMAPI's <c>SCore.Dispose(bool)</c> calls <see cref="IPlatformHost.Exit"/> with the final exit code and returns; the
/// bootstrap returns the recorded code from <c>Main</c> to <c>mono_jit_exec</c>. The most recent request wins so a crash
/// path that first calls <c>PressAnyKeyToExit()</c> (<c>Exit(0)</c>) and then disposes with <c>isError: true</c>
/// (<c>Exit(1)</c>) still reports <c>1</c>.
/// </remarks>
public sealed class HostExitState
{
    /// <summary>Synchronizes access to <see cref="exitCode"/>.</summary>
    private readonly object sync = new();

    /// <summary>The last exit code requested by SMAPI.</summary>
    private int? exitCode;

    /// <summary>The exit code requested by SMAPI, or <see langword="null"/> when SMAPI has not requested an exit yet.</summary>
    public int? ExitCode
    {
        get
        {
            lock (this.sync)
                return this.exitCode;
        }
    }

    /// <summary>Record an exit request from <see cref="IPlatformHost.Exit"/>; the most recent request wins.</summary>
    /// <param name="exitCode">The requested process exit code.</param>
    public void RequestExit(int exitCode)
    {
        lock (this.sync)
            this.exitCode = exitCode;
    }
}

/// <summary>Runs the no-JIT SMAPI engine embedded in the StardewMAPI-nx Switch/AOT launcher with a baked mod catalog.</summary>
/// <remarks>
/// <para>
/// <see cref="Run(IBakedModCatalog, string[])"/> is called by the generated bootstrap <c>Main</c>
/// (<c>BakedModBootstrap.g.cs</c>, compiled into <c>BakedMods.dll</c>). It builds a <see cref="SwitchPlatformHost"/> and
/// calls <see cref="EmbeddedEntry.Run"/>: that applies the host, registers the generated <c>GetApi&lt;T&gt;</c> proxies
/// and Harmony patch plan, then starts <c>SCore.RunEmbedded</c>, which creates SMAPI's <c>SGameRunner</c> (the game's
/// <c>GameRunner</c> subclass) and runs the game loop. The game's own <c>StardewValley.Program.Main</c> is not called.
/// </para>
/// <para>
/// SMAPI's <c>SCore.Dispose(bool)</c> invokes <see cref="IPlatformHost.Exit"/>, which records the exit code through the
/// <see cref="HostExitState"/> and returns instead of calling <c>Environment.Exit</c>; <see cref="Run(IBakedModCatalog, string[])"/>
/// then returns that code to <c>mono_jit_exec</c> so the native launcher can clean up and exit.
/// </para>
/// </remarks>
public static class SwitchHostBootstrap
{
    /// <summary>Run SMAPI with the default Switch host and return the exit code requested by SMAPI.</summary>
    /// <param name="catalog">The baked mod catalog (for example the generated <c>GeneratedBakedModCatalog</c>).</param>
    /// <param name="args">The command-line arguments passed by the launcher (currently unused; the embedded host takes its paths from <see cref="SwitchHostPaths"/>, including the NSP RomFS content root from <see cref="SwitchHostPaths.ContentRootEnvVar"/>).</param>
    /// <returns>The exit code requested through <see cref="IPlatformHost.Exit"/> (<c>0</c> when none was requested; <c>1</c> when the bootstrap caught an exception).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="catalog"/> is <see langword="null"/>.</exception>
    public static int Run(IBakedModCatalog catalog, string[]? args = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        var exitState = new HostExitState();
        SwitchPlatformHost host = SwitchPlatformHost.CreateDefault(exitState.RequestExit);
        int exitCode = Run(catalog, host, exitState, args);

        // On the embedded Switch runtime, returning from Main hands control back to mono_jit_exec() and the native
        // launcher calls mono_jit_cleanup(domain), which waits forever for every non-background managed thread
        // (a mod-created foreground thread hangs shutdown). Take the runtime's forced-exit path instead.
        // Gate on the SD host directory existing so desktop tests/custom launchers (including the explicit-host
        // overload above) still receive the return code and never terminate the test process.
        if (Path.DirectorySeparatorChar == '/' && Directory.Exists(SwitchHostPaths.GamePath))
        {
            try
            {
                Console.Error.Flush();
            }
            catch
            {
                // best-effort flush before forced exit
            }

            Environment.Exit(exitCode);
        }

        return exitCode;
    }

    /// <summary>Run SMAPI with an explicit host and exit tracker (for tests and custom launchers).</summary>
    /// <param name="catalog">The baked mod catalog.</param>
    /// <param name="host">The host passed to <see cref="EmbeddedEntry.Run"/>.</param>
    /// <param name="exitState">Receives exit codes requested through the host's <see cref="IPlatformHost.Exit"/> callback.</param>
    /// <param name="args">The command-line arguments passed by the launcher (currently unused).</param>
    /// <returns>The exit code requested through <see cref="IPlatformHost.Exit"/> (<c>0</c> when none was requested; <c>1</c> when the bootstrap caught an exception).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="catalog"/>, <paramref name="host"/> or <paramref name="exitState"/> is <see langword="null"/>.</exception>
    public static int Run(IBakedModCatalog catalog, SwitchPlatformHost host, HostExitState exitState, string[]? args = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(exitState);
        _ = args;

        try
        {
            EmbeddedEntry.Run(host, catalog);
        }
        catch (Exception ex)
        {
            ReportFailure(host, ex);
            return exitState.ExitCode is int recorded && recorded != 0 ? recorded : 1;
        }

        return exitState.ExitCode ?? 0;
    }

    /// <summary>Report an exception escaping <see cref="EmbeddedEntry.Run"/> without throwing.</summary>
    /// <param name="host">The host whose log sink receives the message.</param>
    /// <param name="exception">The exception that escaped SMAPI startup.</param>
    private static void ReportFailure(SwitchPlatformHost host, Exception exception)
    {
        string message = $"stardewmapi-nx: SMAPI bootstrap failed: {exception.GetType().FullName}: {exception.Message}";
        try
        {
            host.LogSink?.Invoke(message);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException)
        {
            // Reporting a startup failure must never throw.
        }

        // Leave a small fatal summary next to the SMAPI logs so the native launcher / user can see the reason even if the log sink was lost.
        try
        {
            string logDir = string.IsNullOrWhiteSpace(host.LogDir) ? SwitchHostPaths.LogDir : host.LogDir;
            if (Directory.Exists(logDir))
                File.WriteAllText(Path.Combine(logDir, "last-fatal.txt"), message + Environment.NewLine + exception + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            // best-effort diagnostics only
        }

        try
        {
            Console.Error.WriteLine(message);
            Console.Error.WriteLine(exception);
            Console.Error.Flush();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException)
        {
            // There is no console on some Switch builds; the log sink above already received the message.
        }
    }
}
