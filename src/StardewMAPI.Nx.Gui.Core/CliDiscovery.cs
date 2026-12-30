using System.Text.RegularExpressions;

namespace StardewMAPI.Nx.Gui.Core;

/// <summary>
/// Which optional build flags the installed CLI advertises in <c>stardewmapi-nx build --help</c>.
/// Baseline flags (--game-dir, --mods-dir, --workdir, --out-dir, --version, --fresh,
/// --no-content-readers, --inputs-dir, --docker/--no-docker, --docker-image, --no-color,
/// --full-aot-inputs/--minimal-aot-inputs) exist in the CLI this GUI was written against and
/// are always emitted; everything else is gated on these capabilities so a newer/older CLI
/// never receives an unknown flag. The NACP author is fixed by the CLI (DreadLord025) and is
/// never passed on the command line.
/// </summary>
public sealed record CliCapabilities(
    bool SupportsNsp = false,
    bool SupportsKeys = false,
    bool SupportsTitleId = false,
    bool SupportsTitle = false,
    bool SupportsTitleName = false,
    bool SupportsIcon = false,
    bool SupportsContentRoot = false,
    bool SupportsFullModAot = false,
    bool SupportsMinimalModAot = false,
    bool SupportsJsonSaves = false,
    bool SupportsAotMode = false,
    bool SupportsLz4Xnb = false,
    bool SupportsPerfLogging = false)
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
            SupportsIcon: HasFlag(text, "--icon"),
            SupportsContentRoot: HasFlag(text, "--content-root"),
            SupportsFullModAot: HasFlag(text, "--full-aot-inputs"),
            SupportsMinimalModAot: HasFlag(text, "--minimal-aot-inputs"),
            SupportsJsonSaves: HasFlag(text, "--json-saves"),
            SupportsAotMode: HasFlag(text, "--aot-mode"),
            SupportsLz4Xnb: HasFlag(text, "--lz4-xnb"),
            SupportsPerfLogging: HasFlag(text, "--perf-logging") && HasFlag(text, "--no-perf-logging"));
    }

    public static bool HasFlag(string text, string flag)
    {
        var pattern = @"(?<![\w-])" + Regex.Escape(flag) + @"(?![\w-])";
        return Regex.IsMatch(text, pattern, RegexOptions.CultureInvariant);
    }

    private static readonly Regex AnsiEscapeRegex = new(@"\x1B\[[0-9;?]*[A-Za-z]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
}

/// <summary>
/// Cross-platform path helpers. Relative paths may be written with either '/' or '\' (user input
/// / config files) and are always combined with the current platform's separator; Windows-style
/// absolute paths (drive letter or UNC) are recognized as rooted even when running on Linux/macOS.
/// </summary>
public static class PathUtil
{
    public static bool IsWindowsStyleRooted(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        if (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/'))
        {
            return true;
        }

        return path.Length >= 2 && path[0] == '\\' && path[1] == '\\';
    }

    /// <summary>True when the path is rooted on this platform or is a Windows-style absolute/UNC path.</summary>
    public static bool IsAbsolute(string? path) => !string.IsNullOrEmpty(path) && (Path.IsPathRooted(path) || IsWindowsStyleRooted(path));

    /// <summary>
    /// <see cref="CliLocator.TryGetFullPath"/> without mangling Windows-style paths on non-Windows
    /// hosts (where <c>Path.GetFullPath("C:\...")</c> would treat the drive letter as a relative segment).
    /// </summary>
    public static string? TryGetFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var trimmed = path.Trim().Trim('"');
        if (!OperatingSystem.IsWindows() && IsWindowsStyleRooted(trimmed))
        {
            return null;
        }

        return CliLocator.TryGetFullPath(trimmed);
    }

    /// <summary>Normalizes an absolute path on the current platform; a Windows-style absolute path on a non-Windows host is returned verbatim.</summary>
    public static string ResolveAbsolute(string path)
    {
        if (OperatingSystem.IsWindows() || Path.IsPathRooted(path))
        {
            return CliLocator.TryGetFullPath(path) ?? path;
        }

        return path;
    }

    /// <summary>Trims whitespace and wrapping double quotes (Windows "Copy as path" paste).</summary>
    public static string NormalizeInput(string? path) => (path ?? string.Empty).Trim().Trim('"').Trim();

    /// <summary>
    /// Normalizes a user-entered path and resolves relative values against <paramref name="root"/>
    /// (the repository root, which is also the CLI working directory) so GUI checks, build
    /// arguments and post-build output reporting all use the same absolute path.
    /// </summary>
    public static string ResolveAgainstRoot(string? path, string? root)
    {
        var normalized = NormalizeInput(path);
        if (normalized.Length == 0)
        {
            return string.Empty;
        }

        if (IsAbsolute(normalized))
        {
            return ResolveAbsolute(normalized);
        }

        if (string.IsNullOrWhiteSpace(root))
        {
            return normalized;
        }

        var combined = CombineRelative(root.Trim(), normalized);
        return CliLocator.TryGetFullPath(combined) ?? combined;
    }

    /// <summary>Splits <paramref name="relativePath"/> on both '/' and '\' and combines it under <paramref name="root"/> with the platform separator.</summary>
    public static string CombineRelative(string root, string relativePath)
    {
        var parts = relativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return Path.Combine([root, .. parts]);
    }

    /// <summary>Combines path segments with the platform separator.</summary>
    public static string Combine(string root, params string[] segments) => Path.Combine([root, .. segments]);
}

/// <summary>Result of locating the CLI DLL/exe: <see cref="Path"/> is null when not found.</summary>
public sealed record CliDllLocation(string? Path, string? Source, bool ConfiguredMissing = false);

/// <summary>
/// How to start the CLI: the executable to launch plus the fixed arguments that precede the
/// CLI arguments (<c>[]</c> for a self-contained <c>stardewmapi-nx.exe</c>, <c>[cli.dll]</c> for
/// <c>dotnet &lt;cli.dll&gt;</c>).
/// </summary>
public sealed record CliInvocation(string FileName, IReadOnlyList<string> PrefixArguments)
{
    public static CliInvocation ForExecutable(string exePath) => new(exePath, []);

    /// <summary>
    /// A <c>.dll</c> CLI is run by the dotnet host resolved from <c>STARDEWMAPI_NX_DOTNET</c> →
    /// <c>DOTNET</c> → <c>dotnet</c> (not only PATH), matching the CLI's own resolver.
    /// </summary>
    public static CliInvocation ForDotnetDll(string dllPath) =>
        new(ToolResolver.ResolveDotNetExecutable(), [dllPath]);

    public static CliInvocation ForDotnetDll(string dllPath, string dotnetExecutable) =>
        new(string.IsNullOrWhiteSpace(dotnetExecutable) ? "dotnet" : dotnetExecutable.Trim().Trim('"').Trim(), [dllPath]);

    public IReadOnlyList<string> WithArguments(IEnumerable<string> arguments) => [.. PrefixArguments, .. arguments];
}

/// <summary>Resolves host tool executables with the same precedence as the CLI.</summary>
public static class ToolResolver
{
    public const string DotNetEnvironmentVariable = "STARDEWMAPI_NX_DOTNET";
    public const string LegacyDotNetEnvironmentVariable = "DOTNET";

    /// <summary>Returns <c>STARDEWMAPI_NX_DOTNET</c> → <c>DOTNET</c> → <c>"dotnet"</c> (trimmed, quotes stripped).</summary>
    public static string ResolveDotNetExecutable(Func<string, string?>? getEnvironmentVariable = null)
    {
        var get = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        foreach (var name in new[] { DotNetEnvironmentVariable, LegacyDotNetEnvironmentVariable })
        {
            var value = PathUtil.NormalizeInput(get(name));
            if (value.Length > 0)
            {
                return value;
            }
        }

        return "dotnet";
    }
}

/// <summary>Locates the repository root and the built <c>stardewmapi-nx.dll</c> (or bundled <c>stardewmapi-nx.exe</c>).</summary>
public static class CliLocator
{
    public const string DllFileName = "stardewmapi-nx.dll";
    public const string ExeFileName = "stardewmapi-nx.exe";
    public const string CliProjectRelativeDir = @"src\StardewMAPI.Nx.Cli";
    // Forward slashes work in both cmd/PowerShell and POSIX shells (the GUI is cross-platform).
    public const string BuildCliHint = "dotnet build src/StardewMAPI.Nx.Cli/StardewMAPI.Nx.Cli.csproj -c Release";

    /// <summary>
    /// A <c>.dll</c> CLI is run as <c>dotnet &lt;path&gt;</c>; anything else (a Windows <c>.exe</c>
    /// or a self-contained Linux/macOS binary such as <c>bin/stardewmapi-nx</c>) is started directly.
    /// </summary>
    public static CliInvocation ResolveInvocation(string cliPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cliPath);
        var trimmed = cliPath.Trim().Trim('"');
        return string.Equals(Path.GetExtension(trimmed), ".dll", StringComparison.OrdinalIgnoreCase)
            ? CliInvocation.ForDotnetDll(trimmed)
            : CliInvocation.ForExecutable(trimmed);
    }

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
            string? candidate;
            if (PathUtil.IsAbsolute(configured))
            {
                candidate = PathUtil.ResolveAbsolute(configured);
            }
            else if (!string.IsNullOrWhiteSpace(repoRoot))
            {
                candidate = CliLocator.TryGetFullPath(PathUtil.CombineRelative(repoRoot.Trim(), configured));
            }
            else
            {
                candidate = CliLocator.TryGetFullPath(configured);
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
            return new CliDllLocation(published.OrderBy(static p => p, StringComparer.OrdinalIgnoreCase).First(), "repo publish");
        }

        var binDir = Path.Combine(cliProjectDir, "bin");
        var any = probe.FindFiles(binDir, DllFileName, recursive: true);
        if (any.Count > 0)
        {
            return new CliDllLocation(any.OrderBy(static p => p, StringComparer.OrdinalIgnoreCase).First(), "repo bin");
        }

        // Release bundle / extracted payload layout: no source build, just the self-contained exe
        // (Windows: bin\stardewmapi-nx.exe; Linux/macOS: bin/stardewmapi-nx).
        var bundledExe = Path.Combine(repoRoot, "bin", ExeFileName);
        if (probe.FileExists(bundledExe))
        {
            return new CliDllLocation(bundledExe, "repo bin exe");
        }

        if (!probe.IsWindows)
        {
            var bundledUnix = Path.Combine(repoRoot, "bin", "stardewmapi-nx");
            if (probe.FileExists(bundledUnix))
            {
                return new CliDllLocation(bundledUnix, "repo bin exe");
            }
        }

        return new CliDllLocation(null, null);
    }

    /// <summary>
    /// Probes <c>&lt;cli&gt; build --help</c> for the CLI's optional flags. Returns
    /// <see cref="CliCapabilities.None"/> when the probe cannot run.
    /// </summary>
    public static CliCapabilities ProbeCapabilities(ISystemProbe probe, string cliDll, out string? error)
    {
        ArgumentNullException.ThrowIfNull(probe);
        error = null;
        var invocation = ResolveInvocation(cliDll);
        var result = probe.Run(invocation.FileName, invocation.WithArguments(["build", "--help"]), 15000);
        if (!result.Started)
        {
            error = string.IsNullOrWhiteSpace(result.StandardError) ? $"{invocation.FileName} could not be started" : result.StandardError.Trim();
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
            var full = PathUtil.TryGetFullPath(candidate);
            if (full is not null && IsRepoRoot(probe, full))
            {
                return full;
            }
        }

        foreach (var start in startDirectories ?? [AppContext.BaseDirectory, Environment.CurrentDirectory])
        {
            var full = PathUtil.TryGetFullPath(start);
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
