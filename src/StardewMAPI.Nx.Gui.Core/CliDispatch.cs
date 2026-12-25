namespace StardewMAPI.Nx.Gui.Core;

/// <summary>How the cross-platform single-file binary should start.</summary>
public enum GuiStartMode
{
    /// <summary>No arguments: open the GUI window.</summary>
    Gui,

    /// <summary>CLI arguments: extract the runtime (if needed) and delegate to the bundled CLI.</summary>
    Cli,

    /// <summary>Hidden headless switch <c>--extract-runtime &lt;dir&gt;</c>: extract and exit.</summary>
    ExtractRuntime,

    /// <summary><c>--help</c>/<c>help</c>: print help without extracting the runtime.</summary>
    Help,

    /// <summary><c>--version</c>/<c>version</c>: print the version without extracting the runtime.</summary>
    Version,
}

public sealed record CliDispatchDecision(GuiStartMode Mode, IReadOnlyList<string> Arguments);

/// <summary>
/// Argument dispatch for the cross-platform GUI release binary: no arguments opens the Avalonia
/// GUI; CLI subcommands and flags are delegated to the bundled plain CLI binary under
/// <c>bin/stardewmapi-nx</c>; <c>--extract-runtime</c>, help and version are handled in-process
/// (help/version never extract the payload).
/// </summary>
public static class CliDispatch
{
    public const string ExtractRuntimeArgument = "--extract-runtime";

    public const string CliVersion = "1.00";

    private static readonly string[] HelpArgs = ["help", "-h", "--help", "-?", "/?", "/h"];

    private static readonly string[] VersionArgs = ["version", "--version", "-V"];

    public static CliDispatchDecision Classify(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count == 0)
        {
            return new CliDispatchDecision(GuiStartMode.Gui, []);
        }

        if (args.Any(static arg => string.Equals(arg, ExtractRuntimeArgument, StringComparison.OrdinalIgnoreCase)))
        {
            return new CliDispatchDecision(GuiStartMode.ExtractRuntime, args);
        }

        var first = args[0];
        if (HelpArgs.Contains(first, StringComparer.OrdinalIgnoreCase) && (args.Count == 1 || !first.Equals("help", StringComparison.OrdinalIgnoreCase)))
        {
            return new CliDispatchDecision(GuiStartMode.Help, args);
        }

        if (VersionArgs.Contains(first, StringComparer.OrdinalIgnoreCase) && args.Count == 1)
        {
            return new CliDispatchDecision(GuiStartMode.Version, args);
        }

        return new CliDispatchDecision(GuiStartMode.Cli, args);
    }

    public static string BundledCliRelativePath(bool isWindows) =>
        isWindows ? Path.Combine("bin", "stardewmapi-nx.exe") : Path.Combine("bin", "stardewmapi-nx");

    /// <summary>Returns the bundled plain CLI binary under <paramref name="runtimeRoot"/>, or null when absent.</summary>
    public static string? FindBundledCli(string? runtimeRoot, Func<string, bool> fileExists, bool isWindows)
    {
        ArgumentNullException.ThrowIfNull(fileExists);
        if (string.IsNullOrWhiteSpace(runtimeRoot))
        {
            return null;
        }

        var candidate = Path.Combine(runtimeRoot.Trim(), BundledCliRelativePath(isWindows));
        return fileExists(candidate) ? candidate : null;
    }

    /// <summary>Short general help printed for <c>--help</c>/<c>help</c> without extracting the runtime.</summary>
    public static string GeneralHelp(string version) =>
        string.Join('\n',
        [
            $"stardewmapi-nx {version} - Stardew Valley mod AOT toolchain for Nintendo Switch homebrew (GUI + CLI).",
            string.Empty,
            "Usage:",
            "  stardewmapi-nx-linux-x64                    open the GUI (Builder window)",
            "  stardewmapi-nx-linux-x64 <command> [opts]   run the CLI (same options as 'stardewmapi-nx build --help')",
            string.Empty,
            "CLI commands:",
            "  build       build a Switch NRO / NSP (auto-provisions missing host tools first)",
            "  doctor      host/environment checks (auto-provisions missing host tools first)",
            "  provision   download and configure missing portable tools (.NET SDK, Python, container engine, toolchain image)",
            "  plan        print the build plan without running stages",
            "  version     print version and library information",
            "  help        show this help (use 'help <command>' for command options)",
            string.Empty,
            $"Hidden: {ExtractRuntimeArgument} <dir>  extract the embedded runtime payload and exit (used by release verification).",
            string.Empty,
            "On first CLI use the embedded runtime payload is extracted to the per-user data dir",
            "(Linux: $XDG_DATA_HOME/StardewMAPI-nx or ~/.local/share/StardewMAPI-nx; macOS: ~/Library/Application Support/StardewMAPI-nx).",
        ]);

    public static string VersionText(string version) => $"stardewmapi-nx {version}";
}
