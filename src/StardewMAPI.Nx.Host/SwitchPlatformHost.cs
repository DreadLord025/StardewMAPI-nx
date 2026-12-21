#nullable enable
using System;
using System.IO;
using StardewModdingAPI.Hosting;

namespace StardewMAPI.Nx.Host;

/// <summary>The <see cref="IPlatformHost"/> implementation for the StardewMAPI-nx Switch/AOT launcher.</summary>
/// <remarks>
/// <para>
/// The default paths are the documented host layout in <see cref="SwitchHostPaths"/> (POSIX-rooted SD paths; for NSP
/// builds <see cref="ContentPath"/> resolves to <c>romfs:/Content</c> when the launcher set
/// <see cref="SwitchHostPaths.ContentRootEnvVar"/>). <see cref="WriteToConsole"/> and
/// <see cref="ListenForConsoleInput"/> stay <see langword="false"/> (there is no terminal; SMAPI writes its log file to
/// <c>/switch/StardewMAPI-nx/logs/SMAPI-latest.txt</c> and mirrors every fully formatted line to <see cref="LogSink"/>).
/// </para>
/// <para>
/// The optional <see cref="IPlatformHost.GamePadStateProvider"/> and <see cref="IPlatformHost.Rumble"/> hooks are not
/// overridden, so the interface defaults apply (<see langword="null"/>): SMAPI reads the gamepad through MonoGame's
/// normal input state and the host does not intercept rumble requests.
/// </para>
/// <para>
/// <see cref="IPlatformHost.Exit"/> forwards to <see cref="ExitCallback"/> and never calls <see cref="Environment.Exit"/>;
/// SMAPI's <c>SCore.Dispose(bool)</c> invokes it and returns control to the bootstrap, whose <c>Main</c> returns the
/// recorded exit code to <c>mono_jit_exec</c> and the native launcher.
/// </para>
/// </remarks>
public sealed record SwitchPlatformHost : IPlatformHost
{
    /// <inheritdoc />
    public string GamePath { get; init; } = SwitchHostPaths.GamePath;

    /// <inheritdoc />
    public string ContentPath { get; init; } = SwitchHostPaths.ContentPath;

    /// <inheritdoc />
    public string InternalFilesPath { get; init; } = SwitchHostPaths.InternalFilesPath;

    /// <inheritdoc />
    public string DataPath { get; init; } = SwitchHostPaths.DataPath;

    /// <inheritdoc />
    public string LogDir { get; init; } = SwitchHostPaths.LogDir;

    /// <inheritdoc />
    public string ModsPath { get; init; } = SwitchHostPaths.ModsPath;

    /// <inheritdoc />
    public string SavesPath { get; init; } = SwitchHostPaths.SavesPath;

    /// <inheritdoc />
    public bool WriteToConsole { get; init; }

    /// <inheritdoc />
    public bool ListenForConsoleInput { get; init; }

    /// <inheritdoc />
    public Action<string>? LogSink { get; init; }

    /// <summary>An optional callback invoked by <see cref="IPlatformHost.Exit"/>, or <see langword="null"/> to ignore exit requests.</summary>
    public Action<int>? ExitCallback { get; init; }

    /// <summary>Create the default Switch host: SD paths, a console log sink (unless overridden) and the given exit callback.</summary>
    /// <param name="exitCallback">Receives the exit code requested by SMAPI, or <see langword="null"/> to ignore exit requests.</param>
    /// <param name="logSink">Receives every formatted SMAPI log line, or <see langword="null"/> to use <see cref="SwitchHostLog.CreateConsoleSink"/>.</param>
    /// <returns>The configured host.</returns>
    public static SwitchPlatformHost CreateDefault(Action<int>? exitCallback = null, Action<string>? logSink = null)
    {
        return new SwitchPlatformHost
        {
            LogSink = logSink ?? SwitchHostLog.CreateConsoleSink(),
            ExitCallback = exitCallback,
        };
    }

    /// <inheritdoc />
    void IPlatformHost.Exit(int exitCode)
    {
        this.ExitCallback?.Invoke(exitCode);
    }
}

/// <summary>Creates <see cref="IPlatformHost.LogSink"/> implementations for the Switch host.</summary>
public static class SwitchHostLog
{
    /// <summary>Create a line sink writing each line to the current standard output (the launcher's redirected console log) and flushing it.</summary>
    /// <returns>A sink which never throws: console write failures are swallowed so SMAPI logging cannot fail the game.</returns>
    public static Action<string> CreateConsoleSink()
    {
        return line =>
        {
            try
            {
                TextWriter writer = Console.Out;
                writer.WriteLine(line);
                writer.Flush();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException)
            {
                // A failing host console must never break SMAPI logging.
            }
        };
    }

    /// <summary>Create a line sink writing each line to <paramref name="writer"/> and flushing it.</summary>
    /// <param name="writer">The text writer which receives every log line.</param>
    /// <returns>A sink which never throws: write failures are swallowed so SMAPI logging cannot fail the game.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    public static Action<string> CreateWriterSink(TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        return line =>
        {
            try
            {
                writer.WriteLine(line);
                writer.Flush();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException)
            {
                // A failing host console must never break SMAPI logging.
            }
        };
    }
}
