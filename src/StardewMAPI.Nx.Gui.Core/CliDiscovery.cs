using System.Text.RegularExpressions;

namespace StardewMAPI.Nx.Gui.Core;

/// <summary>
/// Which optional build flags the installed CLI advertises in <c>stardewmapi-nx build --help</c>.
/// Baseline flags (--game-dir, --mods-dir, --workdir, --out-dir, --version, --no-bake,
/// --no-content-readers, --fresh, --from-stage, --zip, --inputs-dir, --docker/--no-docker,
/// --docker-image, --no-color) exist in the CLI this GUI was written against and are always
/// emitted; everything else is gated on these capabilities so a newer/older CLI never receives
/// an unknown flag.
/// </summary>
public sealed record CliCapabilities(
    bool SupportsNsp = false,
    bool SupportsKeys = false,
    bool SupportsTitleId = false,
    bool SupportsTitle = false,
    bool SupportsTitleName = false,
    bool SupportsAuthor = false,
    bool SupportsIcon = false,
    bool SupportsContentRoot = false,
    bool SupportsFullModAot = false)
{
    public static CliCapabilities None { get; } = new();

    public static CliCapabilities ParseBuildHelp(string? helpText)
    {
        if (string.IsNullOrWhiteSpace(helpText))
        {
            return None;
        }

        var text = AnsiEscapeRegex.Replace(helpText, string.Empty);
        return new CliCapabilities(
            SupportsNsp: HasFlag(text, "--nsp"),
            SupportsKeys: HasFlag(text, "--keys"),
            SupportsTitleId: HasFlag(text, "--title-id"),
            SupportsTitle: HasFlag(text, "--title"),
            SupportsTitleName: HasFlag(text, "--title-name"),
            SupportsAuthor: HasFlag(text, "--author"),
            SupportsIcon: HasFlag(text, "--icon"),
            SupportsContentRoot: HasFlag(text, "--content-root"),
            SupportsFullModAot: HasFlag(text, "--full-aot-inputs")
                || HasFlag(text, "--full-mod-aot")
                || HasFlag(text, "--no-minimal-aot-inputs"));
    }

    public static bool HasFlag(string text, string flag)
    {
        var pattern = @"(?<![\w-])" + Regex.Escape(flag) + @"(?![\w-])";
        return Regex.IsMatch(text, pattern, RegexOptions.CultureInvariant);
    }

    private static readonly Regex AnsiEscapeRegex = new(@"\x1B\[[0-9;?]*[A-Za-z]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
}

/// <summary>Result of locating the CLI DLL: <see cref="Path"/> is null when not found.</summary>
public sealed record CliDllLocation(string? Path, string? Source, bool ConfiguredMissing = false);

/// <summary>Locates the repository root and the built <c>stardewmapi-nx.dll</c>.</summary>
public static class CliLocator
{
    public const string DllFileName = "stardewmapi-nx.dll";
    public const string CliProjectRelativeDir = @"src\StardewMAPI.Nx.Cli";
    public const string BuildCliHint = @"dotnet build src\StardewMAPI.Nx.Cli\StardewMAPI.Nx.Cli.csproj -c Release";

    public static string? TryGetFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path.Trim().Trim('"'));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return null;
        }
    }

    /// <summary>Finds the CLI DLL: explicit path (absolute or repo-relative), then Release/Debug outputs under src/StardewMAPI.Nx.Cli.</summary>
    public static CliDllLocation FindCliDll(ISystemProbe probe, string? repoRoot, string? configuredDll = null)
    {
        ArgumentNullException.ThrowIfNull(probe);
        var configured = (configuredDll ?? string.Empty).Trim().Trim('"');
        if (configured.Length > 0)
        {
            string? candidate = null;
            if (Path.IsPathRooted(configured))
            {
                candidate = TryGetFullPath(configured);
            }
            else if (!string.IsNullOrWhiteSpace(repoRoot))
            {
                candidate = TryGetFullPath(Path.Combine(repoRoot, configured));
            }
            else
            {
                candidate = TryGetFullPath(configured);
            }

            if (candidate is not null && probe.FileExists(candidate))
            {
                return new CliDllLocation(candidate, "configured");
            }

            return new CliDllLocation(null, configured, ConfiguredMissing: true);
        }

        if (string.IsNullOrWhiteSpace(repoRoot))
        {
            return new CliDllLocation(null, null);
        }

        var cliProjectDir = Path.Combine(repoRoot, "src", "StardewMAPI.Nx.Cli");
        foreach (var configuration in new[] { "Release", "Debug" })
        {
            var direct = Path.Combine(cliProjectDir, "bin", configuration, "net11.0", DllFileName);
            if (probe.FileExists(direct))
            {
                return new CliDllLocation(direct, $"repo {configuration}");
            }
        }

        var publishDir = Path.Combine(cliProjectDir, "publish");
        var published = probe.FindFiles(publishDir, DllFileName, recursive: true);
        if (published.Count > 0)
        {
            return new CliDllLocation(published[0], "repo publish");
        }

        var binDir = Path.Combine(cliProjectDir, "bin");
        var any = probe.FindFiles(binDir, DllFileName, recursive: true);
        if (any.Count > 0)
        {
            return new CliDllLocation(any.OrderBy(static p => p, StringComparer.OrdinalIgnoreCase).First(), "repo bin");
        }

        return new CliDllLocation(null, null);
    }

    /// <summary>
    /// Probes <c>dotnet &lt;cli.dll&gt; build --help</c> for the CLI's optional flags. Returns
    /// <see cref="CliCapabilities.None"/> when the probe cannot run.
    /// </summary>
    public static CliCapabilities ProbeCapabilities(ISystemProbe probe, string cliDll, out string? error)
    {
        ArgumentNullException.ThrowIfNull(probe);
        error = null;
        var result = probe.Run("dotnet", [cliDll, "build", "--help"], 15000);
        if (!result.Started)
        {
            error = string.IsNullOrWhiteSpace(result.StandardError) ? "dotnet could not be started" : result.StandardError.Trim();
            return CliCapabilities.None;
        }

        var helpText = result.StandardOutput + "\n" + result.StandardError;
        if (result.ExitCode != 0)
        {
            error = $"'build --help' exited with code {result.ExitCode}";
        }

        return CliCapabilities.ParseBuildHelp(helpText);
    }
}

/// <summary>Finds the StardewMAPI-nx repository root.</summary>
public static class RepoLocator
{
    public const string RootEnvironmentVariable = "STARDEWMAPI_NX_ROOT";

    public static string? FindRepoRoot(
        ISystemProbe probe,
        string? configuredRoot = null,
        string? environmentRoot = null,
        IEnumerable<string>? startDirectories = null)
    {
        ArgumentNullException.ThrowIfNull(probe);
        foreach (var candidate in new[] { configuredRoot, environmentRoot })
        {
            var full = CliLocator.TryGetFullPath(candidate);
            if (full is not null && IsRepoRoot(probe, full))
            {
                return full;
            }
        }

        foreach (var start in startDirectories ?? [AppContext.BaseDirectory, Environment.CurrentDirectory])
        {
            var full = CliLocator.TryGetFullPath(start);
            if (full is null || !probe.DirectoryExists(full))
            {
                continue;
            }

            var current = full;
            while (!string.IsNullOrEmpty(current))
            {
                if (IsRepoRoot(probe, current))
                {
                    return current;
                }

                current = Path.GetDirectoryName(current) ?? string.Empty;
            }
        }

        return null;
    }

    public static bool IsRepoRoot(ISystemProbe probe, string directory)
    {
        ArgumentNullException.ThrowIfNull(probe);
        try
        {
            var marker = probe.FileExists(Path.Combine(directory, "StardewMAPI-nx.sln"))
                || probe.DirectoryExists(Path.Combine(directory, "external", "Switch-Smapi"));
            return marker
                && probe.DirectoryExists(Path.Combine(directory, "scripts"))
                && probe.FileExists(Path.Combine(directory, "scripts", "stage_prepare.sh"));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
