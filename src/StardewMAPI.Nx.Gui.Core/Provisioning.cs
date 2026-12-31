namespace StardewMAPI.Nx.Gui.Core;

/// <summary>Decision for the provisioning step that runs before manual preflight checks.</summary>
public sealed record PreflightProvisionPlan(bool ShouldRun, IReadOnlyList<string> Arguments, string? SkipReason)
{
    public string? CliPath { get; init; }
}

/// <summary>
/// Shared GUI rules for automatic tool provisioning: both GUIs run the CLI <c>provision</c>
/// command before a manual preflight, and let <c>build</c> auto-provision (forcing the CLI hook
/// with <c>STARDEWMAPI_NX_PROVISION=1</c> so bundled plain CLI binaries provision too).
/// <c>STARDEWMAPI_NX_NO_PROVISION=1</c> disables automatic provisioning everywhere.
/// </summary>
public static class ProvisioningPolicy
{
    public const string SkipEnvironmentVariable = "STARDEWMAPI_NX_NO_PROVISION";

    public const string ForceEnvironmentVariable = "STARDEWMAPI_NX_PROVISION";

    public static bool IsTruthy(string? value) =>
        value is not null && (value.Equals("1", StringComparison.Ordinal) ||
                              value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                              value.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                              value.Equals("on", StringComparison.OrdinalIgnoreCase));

    public static bool IsDisabled(Func<string, string?>? getEnvironmentVariable = null) =>
        IsTruthy((getEnvironmentVariable ?? Environment.GetEnvironmentVariable)(SkipEnvironmentVariable));

    /// <summary>
    /// Decides whether "Run preflight" should first invoke <c>cli provision --no-color</c>.
    /// Disabled by <c>STARDEWMAPI_NX_NO_PROVISION=1</c>; skipped when no CLI is available.
    /// </summary>
    public static PreflightProvisionPlan PlanManualPreflight(
        string? cliPath,
        bool cliExists,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        var get = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        if (IsTruthy(get(SkipEnvironmentVariable)))
        {
            return new PreflightProvisionPlan(false, [], $"{SkipEnvironmentVariable}=1 (automatic tool provisioning disabled)");
        }

        if (!cliExists || string.IsNullOrWhiteSpace(cliPath))
        {
            return new PreflightProvisionPlan(false, [], "StardewMAPI-nx CLI was not found; cannot run 'provision'");
        }

        return new PreflightProvisionPlan(true, ["provision", "--no-color"], null) { CliPath = cliPath };
    }

    /// <summary>
    /// Adds <c>STARDEWMAPI_NX_PROVISION=1</c> to a child-process environment unless the user
    /// already set the variable, so the CLI's auto-provision hook runs for <c>build</c>/<c>doctor</c>
    /// even when the bundled CLI binary carries no embedded payload. The CLI still honours
    /// <c>STARDEWMAPI_NX_NO_PROVISION=1</c> first.
    /// </summary>
    public static void ApplyAutoProvisionEnvironment<T>(
        IDictionary<string, T> environment,
        T forcedValue,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var get = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        if (!environment.ContainsKey(ForceEnvironmentVariable) && string.IsNullOrWhiteSpace(get(ForceEnvironmentVariable)))
        {
            environment[ForceEnvironmentVariable] = forcedValue;
        }
    }
}

/// <summary>Environment variables and PATH entries for tools installed under <c>&lt;data&gt;/tools</c>.</summary>
public sealed record ProvisionedToolEnvironment(
    IReadOnlyDictionary<string, string> Variables,
    IReadOnlyList<string> PathDirectories)
{
    public static ProvisionedToolEnvironment Empty { get; } = new(
        new Dictionary<string, string>(StringComparer.Ordinal),
        []);
}

/// <summary>
/// Discovers the portable tools that <c>stardewmapi-nx provision</c> installed under
/// <c>&lt;data root&gt;/tools</c> and exposes them to the GUI process so preflight checks see
/// them right after provisioning (the CLI child process cannot change its parent's PATH).
/// Explicitly set user variables (<c>DOTNET</c>, <c>STARDEWMAPI_NX_DOTNET</c>, ...) are never
/// overwritten and missing PATH entries are appended so the user's PATH order is preserved.
/// </summary>
public static class ProvisionedTools
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// Pure discovery over <paramref name="toolsRoot"/>. Layouts: <c>dotnet/&lt;ver&gt;/dotnet(.exe)</c>,
    /// <c>python/&lt;ver&gt;/python/bin/python3</c> (Unix) or <c>python/&lt;ver&gt;/python/python.exe</c>
    /// (Windows), <c>engine/bin/docker</c> (Podman shim on Unix) and
    /// <c>podman/&lt;ver&gt;/podman-linux-*/usr/local/bin/podman</c>.
    /// </summary>
    public static ProvisionedToolEnvironment Discover(
        string toolsRoot,
        bool isWindows,
        Func<string, bool>? fileExists = null,
        Func<string, IReadOnlyList<string>>? getDirectories = null)
    {
        fileExists ??= File.Exists;
        getDirectories ??= SafeGetDirectories;
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        var pathDirs = new List<string>();

        if (string.IsNullOrWhiteSpace(toolsRoot))
        {
            return ProvisionedToolEnvironment.Empty;
        }

        // .NET SDK: tools/dotnet/<version>/dotnet(.exe), or the unversioned macOS layout
        // tools/dotnet/dotnet(.exe) (MacOsProvisioning installs DotnetRoot = tools/dotnet).
        var dotnetExeName = isWindows ? "dotnet.exe" : "dotnet";
        string? dotnetDir = null;
        string? dotnetExe = null;
        foreach (var versionDir in Descending(getDirectories(Path.Combine(toolsRoot, "dotnet"))))
        {
            var exe = Path.Combine(versionDir, dotnetExeName);
            if (!fileExists(exe))
            {
                continue;
            }

            dotnetDir = versionDir;
            dotnetExe = exe;
            break;
        }

        if (dotnetExe is null)
        {
            var unversionedDir = Path.Combine(toolsRoot, "dotnet");
            var exe = Path.Combine(unversionedDir, dotnetExeName);
            if (fileExists(exe))
            {
                dotnetDir = unversionedDir;
                dotnetExe = exe;
            }
        }

        if (dotnetExe is not null && dotnetDir is not null)
        {
            variables["DOTNET_ROOT"] = dotnetDir;
            variables["DOTNET"] = dotnetExe;
            variables["STARDEWMAPI_NX_DOTNET"] = dotnetExe;
            variables["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            variables["DOTNET_NOLOGO"] = "1";
            AddUnique(pathDirs, dotnetDir);
        }

        // Python: tools/python/<version>/python/bin/python3 (Unix) or .../python/python.exe (Windows),
        // or the unversioned macOS layout tools/python/bin/python3 (PythonRoot = tools/python).
        string? pythonExe = null;
        foreach (var versionDir in Descending(getDirectories(Path.Combine(toolsRoot, "python"))))
        {
            var root = Path.Combine(versionDir, "python");
            var candidates = isWindows
                ? new[] { Path.Combine(root, "python.exe"), Path.Combine(root, "python3.exe") }
                : new[] { Path.Combine(root, "bin", "python3"), Path.Combine(root, "python3") };
            var exe = candidates.FirstOrDefault(fileExists);
            if (exe is null)
            {
                continue;
            }

            pythonExe = exe;
            break;
        }

        if (pythonExe is null)
        {
            var root = Path.Combine(toolsRoot, "python");
            var candidates = isWindows
                ? new[] { Path.Combine(root, "python.exe"), Path.Combine(root, "python3.exe") }
                : new[] { Path.Combine(root, "bin", "python3"), Path.Combine(root, "python3") };
            pythonExe = candidates.FirstOrDefault(fileExists);
        }

        if (pythonExe is not null)
        {
            variables["STARDEWMAPI_NX_PYTHON"] = pythonExe;
            AddUnique(pathDirs, Path.GetDirectoryName(pythonExe)!);
        }

        if (!isWindows)
        {
            // Podman-based docker shim: tools/engine/bin/docker
            var shimDir = Path.Combine(toolsRoot, "engine", "bin");
            var shim = Path.Combine(shimDir, "docker");
            if (fileExists(shim))
            {
                variables["DOCKER"] = shim;
                AddUnique(pathDirs, shimDir);
            }

            // Portable rootless Podman: tools/podman/<version>/podman-linux-<arch>/usr/local/bin
            foreach (var versionDir in Descending(getDirectories(Path.Combine(toolsRoot, "podman"))))
            {
                var bundleBin = getDirectories(versionDir)
                    .Select(static dir => Path.Combine(dir, "usr", "local", "bin"))
                    .FirstOrDefault(dir => fileExists(Path.Combine(dir, "podman")));
                if (bundleBin is not null)
                {
                    AddUnique(pathDirs, bundleBin);
                    break;
                }
            }
        }

        return new ProvisionedToolEnvironment(variables, pathDirs);
    }

    /// <summary>Discover the provisioned tools for the current host and expose them in this process.</summary>
    public static ProvisionedToolEnvironment ApplyToProcess(string toolsRoot) =>
        ApplyToProcess(
            toolsRoot,
            OperatingSystem.IsWindows(),
            Environment.GetEnvironmentVariable,
            Environment.SetEnvironmentVariable);

    /// <summary>Testable core of <see cref="ApplyToProcess(string)"/>: never overwrites user-set variables.</summary>
    public static ProvisionedToolEnvironment ApplyToProcess(
        string toolsRoot,
        bool isWindows,
        Func<string, string?> getEnvironmentVariable,
        Action<string, string?> setEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);
        ArgumentNullException.ThrowIfNull(setEnvironmentVariable);
        var discovered = Discover(toolsRoot, isWindows);
        // A user-configured dotnet (any of DOTNET / DOTNET_ROOT / STARDEWMAPI_NX_DOTNET) wins: do not
        // inject a conflicting higher-priority alias or the portable SDK's PATH entry.
        var userDotnetConfigured = new[] { "DOTNET", "STARDEWMAPI_NX_DOTNET", "DOTNET_ROOT" }
            .Any(name => !string.IsNullOrWhiteSpace(getEnvironmentVariable(name)));
        var dotnetDir = discovered.Variables.TryGetValue("DOTNET_ROOT", out var dotnetRoot)
            ? dotnetRoot
            : discovered.Variables.TryGetValue("DOTNET", out var dotnetExecutable) ? Path.GetDirectoryName(dotnetExecutable) : null;
        foreach (var (key, value) in discovered.Variables)
        {
            if (userDotnetConfigured && key is "DOTNET" or "STARDEWMAPI_NX_DOTNET" or "DOTNET_ROOT")
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(getEnvironmentVariable(key)))
            {
                setEnvironmentVariable(key, value);
            }
        }

        if (discovered.PathDirectories.Count == 0)
        {
            return discovered;
        }

        var currentRaw = getEnvironmentVariable("PATH") ?? string.Empty;
        var current = currentRaw
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .ToList();
        var changed = false;
        foreach (var directory in discovered.PathDirectories)
        {
            if (userDotnetConfigured && dotnetDir is not null
                && PathComparer.Equals(directory.TrimEnd(Path.DirectorySeparatorChar), dotnetDir.TrimEnd(Path.DirectorySeparatorChar)))
            {
                continue;
            }

            if (!current.Any(entry => PathComparer.Equals(entry.TrimEnd(Path.DirectorySeparatorChar), directory.TrimEnd(Path.DirectorySeparatorChar))))
            {
                current.Add(directory);
                changed = true;
            }
        }

        if (changed)
        {
            setEnvironmentVariable("PATH", string.Join(Path.PathSeparator, current));
        }

        return discovered;
    }

    /// <summary>
    /// Orders version directories by semantic version (newest first) so "11.0.101" beats
    /// "9.0.100" and "3.12.16" beats "3.9.0"; non-version names fall back to ordinal sort.
    /// </summary>
    private static IEnumerable<string> Descending(IReadOnlyList<string> directories) =>
        directories
            .OrderByDescending(static dir => TryParseVersion(Path.GetFileName(dir)) is not null)
            .ThenByDescending(static dir => TryParseVersion(Path.GetFileName(dir)))
            .ThenByDescending(static dir => Path.GetFileName(dir), StringComparer.OrdinalIgnoreCase);

    private static Version? TryParseVersion(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var text = name.Trim().TrimStart('v', 'V');
        return Version.TryParse(text, out var version) ? version : null;
    }

    private static void AddUnique(List<string> list, string directory)
    {
        if (!list.Any(existing => PathComparer.Equals(existing, directory)))
        {
            list.Add(directory);
        }
    }

    private static IReadOnlyList<string> SafeGetDirectories(string path)
    {
        try
        {
            return Directory.Exists(path) ? Directory.GetDirectories(path) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }
}
