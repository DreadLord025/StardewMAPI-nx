namespace StardewMAPI.Nx.Gui.Core;

public enum CheckStatus
{
    Ok,
    Warn,
    Fail,
    Skipped,
}

public sealed record PreflightCheck(string Id, string Title, CheckStatus Status, string Detail, string? Fix = null);

public sealed record PreflightRequest
{
    public string RepoRoot { get; init; } = string.Empty;

    public string GameDir { get; init; } = string.Empty;

    public string ModsDir { get; init; } = string.Empty;

    public string KeysFile { get; init; } = string.Empty;

    public string OutputDir { get; init; } = string.Empty;

    public string WorkDir { get; init; } = string.Empty;

    public string IconPath { get; init; } = string.Empty;

    public string CliDll { get; init; } = string.Empty;

    public string DockerImage { get; init; } = GuiSettings.DefaultDockerImage;

    public OutputKind OutputKind { get; init; } = OutputKind.Nsp;

    public AotMode AotMode { get; init; } = AotMode.Fast;

    public DockerMode Docker { get; init; } = DockerMode.Auto;

    public bool GenerateContentReaders { get; init; } = true;

    public bool JsonSaves { get; init; } = true;

    /// <summary>Opt-in XNB LZX -> raw LZ4 transcode (<c>--lz4-xnb</c>); default off.</summary>
    public bool Lz4Xnb { get; init; }

    /// <summary>Opt-in stage_patch performance diagnostics; default off (GUI passes <c>--no-perf-logging</c>).</summary>
    public bool PerformanceLogging { get; init; }

    public ModAotMode ModAot { get; init; } = ModAotMode.Full;

    public string TitleId { get; init; } = GuiSettings.DefaultTitleId;

    public string ContentRoot { get; init; } = string.Empty;

    public string InputsDir { get; init; } = string.Empty;

    public static PreflightRequest FromSettings(GuiSettings settings, string? resolvedRepoRoot = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new PreflightRequest
        {
            RepoRoot = PathUtil.NormalizeInput(resolvedRepoRoot ?? settings.RepoRoot),
            GameDir = PathUtil.NormalizeInput(settings.GameDir),
            ModsDir = PathUtil.NormalizeInput(settings.ModsDir),
            KeysFile = PathUtil.NormalizeInput(settings.KeysFile),
            OutputDir = PathUtil.NormalizeInput(settings.OutputDir),
            WorkDir = PathUtil.NormalizeInput(settings.WorkDir) is { Length: > 0 } work ? work : GuiSettings.DefaultWorkDir(),
            IconPath = PathUtil.NormalizeInput(settings.IconPath),
            CliDll = PathUtil.NormalizeInput(settings.CliDll),
            DockerImage = string.IsNullOrWhiteSpace(settings.DockerImage) ? GuiSettings.DefaultDockerImage : settings.DockerImage.Trim(),
            OutputKind = settings.OutputKind,
            AotMode = settings.AotMode,
            Docker = settings.Docker,
            GenerateContentReaders = settings.GenerateContentReaders,
            JsonSaves = settings.JsonSaves,
            Lz4Xnb = settings.Lz4Xnb,
            PerformanceLogging = settings.PerformanceLogging,
            ModAot = settings.ModAot,
            TitleId = settings.TitleId.Trim(),
            ContentRoot = settings.ContentRoot.Trim(),
            InputsDir = PathUtil.NormalizeInput(settings.InputsDir),
        };
    }
}

public sealed record PreflightReport(IReadOnlyList<PreflightCheck> Checks, CliCapabilities Capabilities, string? RepoRoot, string? CliDll)
{
    public bool HasFailures => Checks.Any(static check => check.Status == CheckStatus.Fail);

    public int FailureCount => Checks.Count(static check => check.Status == CheckStatus.Fail);

    public int WarningCount => Checks.Count(static check => check.Status == CheckStatus.Warn);
}

/// <summary>
/// Read-only preflight ("Doctor") checks. Every check is a filesystem/light-command probe;
/// nothing is built, pulled or run heavily (no docker build, no dotnet build, no dotnet restore).
/// </summary>
public static class PreflightChecker
{
    public static readonly IReadOnlyList<string> RequiredStageScripts = ["stage_prepare.sh", "stage_patch.sh", "stage_aot.sh", "stage_link.sh", "stage_package.sh"];

    public static readonly IReadOnlyList<string> OptionalStageScripts = ["stage_bake.sh", "stage_nsp.sh"];

    /// <summary>Repo-relative path segments (display form uses '/').</summary>
    public static readonly IReadOnlyList<string> SmapiRelativeSegments = ["external", "Switch-Smapi", "upstream", "SMAPI", "src", "SMAPI", "bin", "Release", "StardewModdingAPI.dll"];

    public static readonly IReadOnlyList<string> CompatMonogameRelativeSegments = ["native", "monogame-compat", "out", "MonoGame.Framework.dll"];

    public static readonly IReadOnlyList<string> NpdmRelativeSegments = ["scripts", "nsp", "npdm.json"];

    public const string SmapiRelativePath = "external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release/StardewModdingAPI.dll";

    public const string CompatMonogameRelativePath = "native/monogame-compat/out/MonoGame.Framework.dll";

    public const string NpdmRelativePath = "scripts/nsp/npdm.json";

    public const string DefaultIconRelativePath = "scripts/nsp/icon-256.jpg";

    /// <summary>Resolves a repo-relative path using platform separators (works on Windows and Linux/macOS fake or real trees).</summary>
    public static string ResolveRepoPath(string repoRoot, IReadOnlyList<string> relativeSegments) => Path.Combine([repoRoot, .. relativeSegments]);

    public static string CompatMonogamePath(string repoRoot) => ResolveRepoPath(repoRoot, CompatMonogameRelativeSegments);

    public static string SmapiPath(string repoRoot) => ResolveRepoPath(repoRoot, SmapiRelativeSegments);

    public static string NpdmPath(string repoRoot) => ResolveRepoPath(repoRoot, NpdmRelativeSegments);

    private static readonly (string Name, string ProjectDir, string DllName)[] BuildTools =
    [
        ("GamePatcher", "StardewMAPI.Nx.GamePatcher", "StardewMAPI.Nx.GamePatcher.Cli.dll"),
        ("Patcher", "StardewMAPI.Nx.Patcher", "StardewMAPI.Nx.Patcher.Cli.dll"),
        ("NativeStubs", "StardewMAPI.Nx.NativeStubs", "stardewmapi-nx-native-stubs.dll"),
        ("Baking", "StardewMAPI.Nx.Baking", "stardewmapi-nx-baking.dll"),
        ("ContentReaders", "StardewMAPI.Nx.ContentReaders", "stardewmapi-nx-content-readers.dll"),
        ("SaveJson", "StardewMAPI.Nx.SaveSerialization", "stardewmapi-nx-save-json.dll"),
    ];

    public static PreflightReport Check(
        PreflightRequest request,
        ISystemProbe probe,
        string? environmentRepoRoot = null,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(probe);

        var getEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        var checks = new List<PreflightCheck>();
        var repoRoot = RepoLocator.FindRepoRoot(probe, request.RepoRoot, environmentRepoRoot);
        request = NormalizeRequest(request, repoRoot);
        var isNsp = request.OutputKind == OutputKind.Nsp;
        var modsPresent = HasMods(request.ModsDir, probe);
        checks.Add(CheckRepo(repoRoot, request, probe, modsPresent));

        checks.Add(CheckDotNet(probe));

        var cli = CheckCli(repoRoot, request, probe);
        checks.Add(cli.Check);
        checks.Add(CheckNspSupport(isNsp, cli.Available, cli.ProbeOk, cli.Capabilities));
        checks.Add(CheckNspTitle(isNsp, request.TitleId));
        checks.Add(CheckContentRoot(cli.Available, cli.ProbeOk, cli.Capabilities, request.ContentRoot));
        checks.Add(CheckJsonSaves(cli.Available, cli.ProbeOk, cli.Capabilities, request.JsonSaves));
        checks.Add(CheckLz4Xnb(cli.Available, cli.ProbeOk, cli.Capabilities, request.Lz4Xnb));
        checks.Add(CheckAotMode(cli.Available, cli.ProbeOk, cli.Capabilities, request.AotMode, request.Docker, request.DockerImage, probe, getEnv));
        checks.Add(CheckPerfLogging(cli.Available, cli.ProbeOk, cli.Capabilities, request.PerformanceLogging));
        checks.Add(CheckModAot(request.ModAot, modsPresent));

        checks.Add(CheckDocker(request, probe, getEnv));
        checks.Add(CheckBuildTools(repoRoot, request.GenerateContentReaders, request.JsonSaves, probe));
        checks.Add(CheckCompatMonogame(repoRoot, probe));
        checks.Add(CheckSmapi(repoRoot, modsPresent, probe));
        checks.Add(CheckGame(request, probe));
        checks.Add(CheckMods(request, probe));
        checks.Add(CheckKeys(repoRoot, isNsp, request.KeysFile, probe));
        checks.Add(CheckIconAndNpdm(repoRoot, isNsp, request.IconPath, probe));
        checks.Add(CheckInputsDir(request.InputsDir, probe));
        checks.Add(CheckOutput(repoRoot, request, probe));

        return new PreflightReport(checks, cli.Capabilities, repoRoot, cli.CliPath);
    }

    /// <summary>
    /// Filesystem-aware validation of the build inputs that the GUI runs before launching the CLI
    /// (so auto-provisioning never starts for a typo in the game folder, keys, icon or output/work
    /// paths). Reuses the same checks as preflight; returns one human-readable error per failure.
    /// </summary>
    public static IReadOnlyList<string> ValidateBuildInputs(BuildRequest request, string? resolvedRepoRoot, ISystemProbe probe)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(probe);
        var repoRoot = PathUtil.TryGetFullPath(resolvedRepoRoot) ?? resolvedRepoRoot;
        var preflight = NormalizeRequest(new PreflightRequest
        {
            RepoRoot = repoRoot ?? request.RepoRoot,
            GameDir = request.GameDir,
            ModsDir = request.ModsDir,
            KeysFile = request.KeysFile,
            OutputDir = request.OutputDir,
            WorkDir = request.WorkDir,
            IconPath = request.IconPath,
            OutputKind = request.OutputKind,
            InputsDir = request.InputsDir,
        }, repoRoot);
        var isNsp = request.OutputKind == OutputKind.Nsp;
        var errors = new List<string>();
        var modsPresent = ModScanner.HasAnyMod(preflight.ModsDir, probe);
        var checks = new List<PreflightCheck>
        {
            CheckRepo(repoRoot, preflight, probe, modsPresent),
            CheckGame(preflight, probe),
            CheckMods(preflight, probe),
            CheckKeys(repoRoot, isNsp, preflight.KeysFile, probe),
            CheckIconAndNpdm(repoRoot, isNsp, preflight.IconPath, probe),
            CheckInputsDir(preflight.InputsDir, probe),
            CheckOutput(repoRoot, preflight, probe),
        };
        foreach (var check in checks)
        {
            if (check.Status == CheckStatus.Fail)
            {
                errors.Add($"{check.Title}: {check.Detail}");
            }
        }

        var contentRoot = (request.ContentRoot ?? string.Empty).Trim();
        if (contentRoot.Length > 0 && ValidateContentRoot(contentRoot) is { } contentRootError)
        {
            errors.Add($"Content root (--content-root, optional): {contentRootError}");
        }

        return errors;
    }

    /// <summary>Mirrors the CLI/stage_patch validation for <c>--content-root</c>; returns an error message or null.</summary>
    public static string? ValidateContentRoot(string root)
    {
        if (string.IsNullOrEmpty(root))
        {
            return "--content-root requires a non-empty root (for example romfs:/Content)";
        }

        foreach (var character in root)
        {
            if (char.IsWhiteSpace(character) || char.IsControl(character))
            {
                return $"--content-root must not contain whitespace or control characters: {root}";
            }
        }

        return root.Length > 255 ? $"--content-root is too long ({root.Length} characters; maximum 255)" : null;
    }

    private static PreflightRequest NormalizeRequest(PreflightRequest request, string? repoRoot)
    {
        var workDir = PathUtil.NormalizeInput(request.WorkDir);
        return request with
        {
            RepoRoot = PathUtil.NormalizeInput(request.RepoRoot),
            GameDir = PathUtil.ResolveAgainstRoot(request.GameDir, repoRoot),
            ModsDir = PathUtil.ResolveAgainstRoot(request.ModsDir, repoRoot),
            KeysFile = PathUtil.ResolveAgainstRoot(request.KeysFile, repoRoot),
            OutputDir = PathUtil.ResolveAgainstRoot(request.OutputDir, repoRoot),
            WorkDir = workDir.Length == 0 ? GuiSettings.DefaultWorkDir() : PathUtil.ResolveAgainstRoot(workDir, repoRoot),
            IconPath = PathUtil.NormalizeInput(request.IconPath),
            InputsDir = PathUtil.ResolveAgainstRoot(request.InputsDir, repoRoot),
            TitleId = request.TitleId.Trim(),
        };
    }

    /// <summary>
    /// True when <paramref name="modsDir"/> contains at least one mod: a manifest.json at the root,
    /// in a direct child, or in a nested/grouped subfolder (same rule as the CLI's mod discovery).
    /// </summary>
    private static bool HasMods(string modsDir, ISystemProbe probe) => ModScanner.HasAnyMod(modsDir, probe);

    private sealed record CliCheckResult(PreflightCheck Check, string? CliPath, CliCapabilities Capabilities, bool Available, bool ProbeOk);

    private static PreflightCheck CheckRepo(string? repoRoot, PreflightRequest request, ISystemProbe probe, bool modsPresent)
    {
        const string title = "Repository root & stage scripts";
        if (repoRoot is null)
        {
            var configured = request.RepoRoot.Trim();
            var detail = configured.Length > 0
                ? $"Configured repo folder '{configured}' is not a StardewMAPI-nx checkout (expected StardewMAPI-nx.sln and scripts/stage_prepare.sh)."
                : "StardewMAPI-nx repository not found from the app folder, current directory or STARDEWMAPI_NX_ROOT.";
            return new PreflightCheck("repo", title, CheckStatus.Fail, detail,
                "Set the repo folder under Advanced (or set STARDEWMAPI_NX_ROOT) to the folder containing StardewMAPI-nx.sln.");
        }

        var missingRequired = RequiredStageScripts.Where(script => !probe.FileExists(Path.Combine(repoRoot, "scripts", script))).ToList();
        if (missingRequired.Count > 0)
        {
            return new PreflightCheck("repo", title, CheckStatus.Fail,
                $"Repo '{repoRoot}' is missing stage script(s): {string.Join(", ", missingRequired)}.",
                "Update/check out the full repository (scripts/stage_*.sh are required by the build pipeline).");
        }

        // Mode-specific scripts are required when the selected build actually runs them: the NSP
        // stage for NSP output and the bake stage when a mods folder with mods is selected.
        var modeRequired = new List<string>();
        if (request.OutputKind == OutputKind.Nsp)
        {
            modeRequired.Add("stage_nsp.sh");
        }

        if (modsPresent)
        {
            modeRequired.Add("stage_bake.sh");
        }

        var missingModeRequired = modeRequired.Where(script => !probe.FileExists(Path.Combine(repoRoot, "scripts", script))).ToList();
        if (missingModeRequired.Count > 0)
        {
            return new PreflightCheck("repo", title, CheckStatus.Fail,
                $"Repo '{repoRoot}' is missing stage script(s) required by this build: {string.Join(", ", missingModeRequired)}" +
                (missingModeRequired.Contains("stage_nsp.sh") ? " (NSP output needs stage_nsp.sh)." : " (mods need stage_bake.sh)."),
                "Update/check out the full repository (scripts/stage_*.sh are required by the build pipeline).");
        }

        var requiredSet = new HashSet<string>(RequiredStageScripts.Concat(modeRequired), StringComparer.Ordinal);
        var missingOptional = OptionalStageScripts.Where(script => !requiredSet.Contains(script) && !probe.FileExists(Path.Combine(repoRoot, "scripts", script))).ToList();
        if (missingOptional.Count > 0)
        {
            return new PreflightCheck("repo", title, CheckStatus.Warn,
                $"Repo '{repoRoot}' found; optional script(s) missing: {string.Join(", ", missingOptional)} (not needed for the selected build mode).",
                "Update the repository to get stage_bake.sh and stage_nsp.sh.");
        }

        var configuredOverride = request.RepoRoot.Trim();
        if (configuredOverride.Length > 0 && !SamePath(configuredOverride, repoRoot))
        {
            return new PreflightCheck("repo", title, CheckStatus.Warn,
                $"Configured repo folder '{configuredOverride}' is not a StardewMAPI-nx checkout; using the auto-detected repo '{repoRoot}' instead.",
                "Clear the repository root override under Advanced or point it at the folder containing StardewMAPI-nx.sln.");
        }

        return new PreflightCheck("repo", title, CheckStatus.Ok, $"Repo: {repoRoot} (stage scripts present).");
    }

    private static bool SamePath(string left, string right)
    {
        try
        {
            var normalizedLeft = Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var normalizedRight = Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(normalizedLeft, normalizedRight, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return false;
        }
    }

    private static PreflightCheck CheckDotNet(ISystemProbe probe)
    {
        const string title = ".NET 11 runtime / SDK";
        var dotnet = ToolResolver.ResolveDotNetExecutable();
        var result = probe.Run(dotnet, ["--list-runtimes"], 8000);
        if (!result.Started)
        {
            return new PreflightCheck("dotnet", title, CheckStatus.Fail,
                "The 'dotnet' command was not found on PATH.",
                "Install the .NET 11 SDK (global.json pins 11.0.101) from https://dotnet.microsoft.com/download and reopen the app.");
        }

        var line = result.StandardOutput
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(static text => text.StartsWith("Microsoft.NETCore.App 11.", StringComparison.Ordinal));
        if (line is not null)
        {
            var sdkResult = probe.Run(dotnet, ["--list-sdks"], 8000);
            var sdk = sdkResult.Started && sdkResult.ExitCode == 0
                ? sdkResult.StandardOutput
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault(static text => text.StartsWith("11.", StringComparison.Ordinal))
                : null;
            if (sdk is not null)
            {
                return new PreflightCheck("dotnet", title, CheckStatus.Ok, $"Found {line}; SDK {sdk}.");
            }

            var sdkDetail = sdkResult.Started
                ? (sdkResult.ExitCode == 0
                    ? "No .NET 11 SDK is installed ('dotnet --list-sdks')."
                    : $"'dotnet --list-sdks' exited with code {sdkResult.ExitCode}: {FirstLine(sdkResult.StandardError)}")
                : "'dotnet --list-sdks' could not be started.";
            return new PreflightCheck("dotnet", title, CheckStatus.Warn,
                $"Found {line}, but {sdkDetail} The SDK is needed to build the host tool CLIs and for Optimized AOT dedup (global.json pins 11.0.101).",
                "Install the .NET 11 SDK (global.json pins 11.0.101) from https://dotnet.microsoft.com/download and reopen the app.");
        }

        var detail = result.ExitCode == 0
            ? "No Microsoft.NETCore.App 11.x runtime is installed ('dotnet --list-runtimes')."
            : $"'dotnet --list-runtimes' exited with code {result.ExitCode}: {FirstLine(result.StandardError)}";
        return new PreflightCheck("dotnet", title, CheckStatus.Fail, detail,
            "Install the .NET 11 SDK/runtime (the CLI targets net11.0).");
    }

    private static CliCheckResult CheckCli(
        string? repoRoot, PreflightRequest request, ISystemProbe probe)
    {
        const string title = "StardewMAPI-nx CLI (stardewmapi-nx.dll / stardewmapi-nx.exe)";
        var location = CliLocator.FindCliDll(probe, repoRoot, request.CliDll);
        if (location.Path is null)
        {
            var missingDetail = location.ConfiguredMissing
                ? $"Configured CLI DLL was not found: {location.Source}"
                : "stardewmapi-nx.dll was not found under src/StardewMAPI.Nx.Cli/bin/{Release,Debug}/net11.0/ and no bundled bin/stardewmapi-nx(.exe) exists (or a configured path).";
            return new CliCheckResult(
                new PreflightCheck("cli", title, CheckStatus.Fail, missingDetail,
                    $"Build the CLI: {CliLocator.BuildCliHint}"),
                null, CliCapabilities.None, Available: false, ProbeOk: false);
        }

        var capabilities = CliLocator.ProbeCapabilities(probe, location.Path, out var probeError);
        if (probeError is not null)
        {
            return new CliCheckResult(
                new PreflightCheck("cli", title, CheckStatus.Warn,
                    $"CLI found at {location.Path} ({location.Source}), but running it with 'build --help' failed: {probeError}",
                    $"Rebuild the CLI: {CliLocator.BuildCliHint}"),
                location.Path, capabilities, Available: true, ProbeOk: false);
        }

        var detail = $"CLI: {location.Path} ({location.Source}); options detected: " +
            $"build --nsp: {(capabilities.SupportsNsp ? "yes" : "no")}, " +
            $"--keys: {(capabilities.SupportsKeys ? "yes" : "no")}, " +
            $"--content-root: {(capabilities.SupportsContentRoot ? "yes" : "no")}, " +
            $"--json-saves: {(capabilities.SupportsJsonSaves ? "yes" : "no")}, " +
            $"--lz4-xnb: {(capabilities.SupportsLz4Xnb ? "yes" : "no")}, " +
            $"--aot-mode: {(capabilities.SupportsAotMode ? "yes" : "no")}, " +
            $"--perf-logging: {(capabilities.SupportsPerfLogging ? "yes" : "no")}, " +
            $"--full-aot-inputs: {(capabilities.SupportsFullModAot ? "yes" : "no")}, " +
            $"--minimal-aot-inputs: {(capabilities.SupportsMinimalModAot ? "yes" : "no")}.";
        return new CliCheckResult(
            new PreflightCheck("cli", title, CheckStatus.Ok, detail),
            location.Path, capabilities, Available: true, ProbeOk: true);
    }

    private static PreflightCheck CheckNspSupport(bool isNsp, bool cliAvailable, bool probeOk, CliCapabilities capabilities)
    {
        const string title = "NSP output support (CLI build --nsp)";
        if (!isNsp)
        {
            return new PreflightCheck("nsp-support", title, CheckStatus.Skipped, "SD package (NRO) output selected; NSP flags are not needed.");
        }

        if (!cliAvailable)
        {
            return new PreflightCheck("nsp-support", title, CheckStatus.Skipped, "CLI not available; NSP flag support was not checked.");
        }

        if (!probeOk)
        {
            return new PreflightCheck("nsp-support", title, CheckStatus.Skipped,
                "CLI capability probe failed (see the CLI check); NSP flag support was not checked.",
                "Fix the CLI so 'build --help' runs, then run preflight again.");
        }

        if (!capabilities.SupportsNsp)
        {
            return new PreflightCheck("nsp-support", title, CheckStatus.Fail,
                "The installed CLI's 'build --help' does not list --nsp, so it cannot build an NSP yet.",
                "Rebuild/update the CLI (src/StardewMAPI.Nx.Cli with 'build --nsp'), or choose 'SD package (NRO)' output for now.");
        }

        var missingFlags = new List<string>();
        if (!capabilities.SupportsKeys) missingFlags.Add("--keys");
        if (!capabilities.SupportsTitleId) missingFlags.Add("--title-id");
        if (!capabilities.SupportsTitle && !capabilities.SupportsTitleName) missingFlags.Add("--title");
        if (!capabilities.SupportsIcon) missingFlags.Add("--icon");
        if (missingFlags.Count > 0)
        {
            return new PreflightCheck("nsp-support", title, CheckStatus.Warn,
                $"CLI supports --nsp, but does not advertise: {string.Join(", ", missingFlags)}. Those form fields are not forwarded (the prod.keys path is exported as {BuildArguments.ProdKeysEnvironmentVariable}).",
                "Update the CLI for full NSP option support; the NSP will use the CLI/stage defaults for the unlisted options.");
        }

        return new PreflightCheck("nsp-support", title, CheckStatus.Ok, "CLI supports build --nsp with --keys, --title-id, --title and --icon.");
    }

    private static PreflightCheck CheckNspTitle(bool isNsp, string titleId)
    {
        const string title = "NSP title ID";
        if (!isNsp)
        {
            return new PreflightCheck("nsp-title", title, CheckStatus.Skipped, "Not needed for SD package (NRO) output.");
        }

        var normalized = BuildArguments.NormalizeTitleId(titleId);
        if (!BuildArguments.IsValidTitleId(normalized))
        {
            var shown = string.IsNullOrWhiteSpace(titleId) ? "<empty>" : titleId.Trim();
            return new PreflightCheck("nsp-title", title, CheckStatus.Fail,
                $"Title ID '{shown}' is invalid; expected 16 hex digits in the homebrew range 0100000000000000-01ffffffffffffff.",
                $"Enter 16 hex digits in range 0100000000000000-01ffffffffffffff (default {GuiSettings.DefaultTitleId}).");
        }

        return new PreflightCheck("nsp-title", title, CheckStatus.Ok, $"Title ID {normalized} is valid (homebrew range).");
    }

    /// <summary>
    /// Full and Minimal are both first-class CLI options (--full-aot-inputs / --minimal-aot-inputs),
    /// so the selection never blocks a build. Without a mods folder the option has no effect and
    /// no flag is passed.
    /// </summary>
    private static PreflightCheck CheckModAot(ModAotMode modAot, bool modsPresent)
    {
        const string title = "Mod AOT inputs (Full vs Minimal)";
        if (!modsPresent)
        {
            return new PreflightCheck("mod-aot", title, CheckStatus.Ok,
                "No mods found (no folder or no manifest.json); no mods are baked and no mod AOT inputs flag is passed.");
        }

        return modAot == ModAotMode.Minimal
            ? new PreflightCheck("mod-aot", title, CheckStatus.Ok, "Minimal mod AOT inputs selected (--minimal-aot-inputs).")
            : new PreflightCheck("mod-aot", title, CheckStatus.Ok, "Full mod AOT inputs selected (--full-aot-inputs).");
    }

    private static PreflightCheck CheckInputsDir(string inputsDir, ISystemProbe probe)
    {
        const string title = "Link inputs folder (--inputs-dir, optional)";
        var value = inputsDir.Trim();
        if (value.Length == 0)
        {
            return new PreflightCheck("inputs-dir", title, CheckStatus.Skipped, "No link inputs folder set (optional).");
        }

        if (!probe.DirectoryExists(value))
        {
            return new PreflightCheck("inputs-dir", title, CheckStatus.Fail,
                $"Link inputs folder not found: {value}",
                "Browse to the folder holding mgruntime/, turbo/ and vulkan-headers/ (or clear the field).");
        }

        return new PreflightCheck("inputs-dir", title, CheckStatus.Ok, $"Found {value}.");
    }

    private static PreflightCheck CheckContentRoot(bool cliAvailable, bool probeOk, CliCapabilities capabilities, string contentRoot)
    {
        const string title = "Content root (--content-root, optional)";
        if (!cliAvailable)
        {
            return new PreflightCheck("content-root", title, CheckStatus.Skipped, "CLI not available; --content-root support was not checked.");
        }

        if (!probeOk)
        {
            return new PreflightCheck("content-root", title, CheckStatus.Skipped, "CLI capability probe failed; --content-root support was not checked.");
        }

        if (!capabilities.SupportsContentRoot)
        {
            return new PreflightCheck("content-root", title, CheckStatus.Skipped,
                "Not supported by the current CLI; the content-root field stays disabled.");
        }

        var value = contentRoot.Trim();
        return value.Length > 0
            ? new PreflightCheck("content-root", title, CheckStatus.Ok, $"Supported; '{value}' will be passed as --content-root.")
            : new PreflightCheck("content-root", title, CheckStatus.Ok, "Supported by the CLI (optional; e.g. romfs:/Content).");
    }

    private static PreflightCheck CheckJsonSaves(bool cliAvailable, bool probeOk, CliCapabilities capabilities, bool jsonSaves)
    {
        const string title = "Fast JSON saves (--json-saves)";
        if (!jsonSaves)
        {
            return new PreflightCheck("json-saves", title, CheckStatus.Skipped, "Not requested; the game keeps its legacy XML main save format.");
        }

        if (!cliAvailable)
        {
            return new PreflightCheck("json-saves", title, CheckStatus.Skipped, "CLI not available; --json-saves support was not checked.");
        }

        if (!probeOk)
        {
            return new PreflightCheck("json-saves", title, CheckStatus.Skipped,
                "CLI capability probe failed (see the CLI check); --json-saves support was not checked.",
                "Fix the CLI so 'build --help' runs, then run preflight again.");
        }

        if (!capabilities.SupportsJsonSaves)
        {
            return new PreflightCheck("json-saves", title, CheckStatus.Fail,
                "Fast JSON saves are enabled, but the installed CLI's 'build --help' does not list --json-saves.",
                "Rebuild/update the CLI (src/StardewMAPI.Nx.Cli), or uncheck 'Fast JSON saves'.");
        }

        return new PreflightCheck("json-saves", title, CheckStatus.Ok,
            "Supported by the CLI; SaveSerialization.dll is generated before the patch stage and the main save is written as SJ01 typed JSON (legacy XML saves still load).");
    }

    private static PreflightCheck CheckLz4Xnb(bool cliAvailable, bool probeOk, CliCapabilities capabilities, bool lz4Xnb)
    {
        const string title = "XNB LZX → LZ4 transcode (--lz4-xnb)";
        if (!lz4Xnb)
        {
            return new PreflightCheck("lz4-xnb", title, CheckStatus.Skipped, "Off (default); XNB content keeps its original LZX compression.");
        }

        if (!cliAvailable)
        {
            return new PreflightCheck("lz4-xnb", title, CheckStatus.Skipped, "CLI not available; --lz4-xnb support was not checked.");
        }

        if (!probeOk)
        {
            return new PreflightCheck("lz4-xnb", title, CheckStatus.Skipped,
                "CLI capability probe failed (see the CLI check); --lz4-xnb support was not checked.",
                "Fix the CLI so 'build --help' runs, then run preflight again.");
        }

        if (!capabilities.SupportsLz4Xnb)
        {
            return new PreflightCheck("lz4-xnb", title, CheckStatus.Fail,
                "XNB LZ4 transcode is enabled, but the installed CLI's 'build --help' does not list --lz4-xnb.",
                "Rebuild/update the CLI (src/StardewMAPI.Nx.Cli), or uncheck 'Transcode XNB LZX → LZ4'.");
        }

        return new PreflightCheck("lz4-xnb", title, CheckStatus.Ok,
            "Supported by the CLI; stage_package.sh / stage_nsp.sh transcode LZX XNB payloads to raw LZ4 (faster asset decoding on the Switch, larger NSP).");
    }

    private static PreflightCheck CheckAotMode(
        bool cliAvailable,
        bool probeOk,
        CliCapabilities capabilities,
        AotMode aotMode,
        DockerMode docker,
        string dockerImage,
        ISystemProbe probe,
        Func<string, string?> getEnv)
    {
        const string title = "AOT mode (Fast vs Optimized)";
        if (aotMode != AotMode.Optimized)
        {
            return new PreflightCheck("aot-mode", title, CheckStatus.Ok,
                "Fast (standard Mono AOT) selected; the aot stage runs stage_aot.sh with its default flags.");
        }

        if (!cliAvailable)
        {
            return new PreflightCheck("aot-mode", title, CheckStatus.Skipped, "CLI not available; --aot-mode support was not checked.");
        }

        if (!probeOk)
        {
            return new PreflightCheck("aot-mode", title, CheckStatus.Skipped,
                "CLI capability probe failed (see the CLI check); --aot-mode support was not checked.",
                "Fix the CLI so 'build --help' runs, then run preflight again.");
        }

        if (!capabilities.SupportsAotMode)
        {
            return new PreflightCheck("aot-mode", title, CheckStatus.Fail,
                "Optimized AOT is selected, but the installed CLI's 'build --help' does not list --aot-mode.",
                "Rebuild/update the CLI (src/StardewMAPI.Nx.Cli), or select 'Fast (standard AOT)'.");
        }

        var usesDocker = docker == DockerMode.Force || (docker == DockerMode.Auto && AutoUsesDocker(probe, getEnv));
        var image = string.IsNullOrWhiteSpace(dockerImage) ? GuiSettings.DefaultDockerImage : dockerImage.Trim();
        var llvmBundled = usesDocker && string.Equals(image, GuiSettings.DefaultDockerImage, StringComparison.Ordinal);
        return new PreflightCheck("aot-mode", title, CheckStatus.Ok, llvmBundled
            ? "Optimized (LLVM AOT + generic-instance dedup): stage_aot.sh runs with --llvm --aot-dedup; the default Release toolchain image bundles the LLVM 19 compiler. The AOT stage takes much longer and produces smaller, faster code."
            : "Optimized (LLVM AOT + generic-instance dedup): stage_aot.sh runs with --llvm --aot-dedup. The LLVM compiler must exist in the aot toolchain (bundled in the default Release SDK image; with Docker disabled or a legacy Debug SDK, install it with scripts/fetch_llvm_aot.sh or pass --llvm-aot-dir). The AOT stage takes much longer.");
    }

    private static PreflightCheck CheckPerfLogging(bool cliAvailable, bool probeOk, CliCapabilities capabilities, bool performanceLogging)
    {
        const string title = "Performance logging (--perf-logging)";
        if (!cliAvailable)
        {
            return new PreflightCheck("perf-logging", title, CheckStatus.Skipped, "CLI not available; --perf-logging support was not checked.");
        }

        if (!probeOk)
        {
            return new PreflightCheck("perf-logging", title, CheckStatus.Skipped, "CLI capability probe failed; --perf-logging support was not checked.");
        }

        if (capabilities.SupportsPerfLogging)
        {
            return new PreflightCheck("perf-logging", title, CheckStatus.Ok, performanceLogging
                ? "Supported; --perf-logging will be passed (fps-profile/save-timing diagnostics enabled)."
                : "Supported; --no-perf-logging will be passed (performance diagnostics disabled).");
        }

        return new PreflightCheck("perf-logging", title, CheckStatus.Warn,
            performanceLogging
                ? "The installed CLI's 'build --help' does not list --perf-logging; performance diagnostics follow the CLI default."
                : "The installed CLI's 'build --help' does not list --no-perf-logging; performance diagnostics cannot be disabled and follow the CLI default (older CLIs keep them enabled).",
            "Rebuild/update the CLI (src/StardewMAPI.Nx.Cli) so performance diagnostics can be controlled explicitly.");
    }

    public const string ContainerEngineEnvironmentVariable = "DOCKER";

    public const string LegacyContainerEngineEnvironmentVariable = "STARDEWMAPI_NX_ENGINE";

    /// <summary>Container engine executable: <c>DOCKER</c> → <c>STARDEWMAPI_NX_ENGINE</c> → <c>docker</c> (same precedence as the CLI).</summary>
    public static string ResolveContainerEngine(Func<string, string?>? getEnvironmentVariable = null)
    {
        var get = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        foreach (var name in new[] { ContainerEngineEnvironmentVariable, LegacyContainerEngineEnvironmentVariable })
        {
            var value = PathUtil.NormalizeInput(get(name));
            if (value.Length > 0)
            {
                return value;
            }
        }

        return "docker";
    }

    private static bool HasCompleteNativeLinuxToolchain(ISystemProbe probe, Func<string, string?> getEnv)
    {
        var devkit = !string.IsNullOrWhiteSpace(getEnv("DEVKITPRO")) || probe.DirectoryExists("/opt/devkitpro");
        var mono = !string.IsNullOrWhiteSpace(getEnv("MONO_NX_SDK")) || probe.DirectoryExists("/opt/mono-nx-sdk");
        return devkit && mono;
    }

    /// <summary>
    /// Mirrors the CLI's Docker Auto policy: Windows/macOS always wrap aot/link/nsp in Docker; Linux
    /// uses Docker unless BOTH native toolchains (devkitPro and mono-nx SDK) are present.
    /// </summary>
    public static bool AutoUsesDocker(ISystemProbe probe, Func<string, string?>? getEnvironmentVariable = null)
    {
        ArgumentNullException.ThrowIfNull(probe);
        return probe.IsWindows || probe.IsMacOS || !HasCompleteNativeLinuxToolchain(probe, getEnvironmentVariable ?? Environment.GetEnvironmentVariable);
    }

    private static PreflightCheck CheckDocker(PreflightRequest request, ISystemProbe probe, Func<string, string?> getEnv)
    {
        const string title = "Docker + toolchain image";
        if (request.Docker == DockerMode.Disable)
        {
            return new PreflightCheck("docker", title, CheckStatus.Skipped,
                "Docker disabled (--no-docker); the host must provide bash and the devkitPro toolchain for the aot/link stages.");
        }

        // CLI 'ShouldUseDocker': Auto wraps stages in Docker on Windows/macOS and on Linux unless
        // both native toolchains (devkitPro + mono-nx SDK) are installed.
        if (request.Docker == DockerMode.Auto && !AutoUsesDocker(probe, getEnv))
        {
            return new PreflightCheck("docker", title, CheckStatus.Skipped,
                "Docker is not used by 'build' in Auto mode on Linux because a complete native devkitPro + mono-nx SDK toolchain is present; the aot/link stages use the host toolchain.",
                "Select 'Force Docker (--docker)' to build the toolchain image and run the container stages, or keep Docker disabled/host toolchain.");
        }

        var engine = ResolveContainerEngine(getEnv);
        var version = probe.Run(engine, ["--version"], 5000);
        if (!version.Started)
        {
            return new PreflightCheck("docker", title, CheckStatus.Fail,
                $"Container engine '{engine}' was not found on PATH.",
                probe.IsWindows
                    ? "Install and start Docker Desktop (the aot/link stages run in the toolchain container on Windows), or use a host with devkitPro and set Docker to Disable."
                    : "Install Docker (the aot/link stages are wrapped in the toolchain container in Auto/Force Docker mode), or use the host devkitPro toolchain with Docker Disable.");
        }

        if (version.ExitCode != 0)
        {
            return new PreflightCheck("docker", title, CheckStatus.Fail,
                $"'{engine} --version' failed: {FirstLine(version.StandardError)}",
                "Start Docker Desktop / the Docker daemon and run preflight again.");
        }

        var dockerVersion = FirstLine(version.StandardOutput);
        var image = string.IsNullOrWhiteSpace(request.DockerImage) ? GuiSettings.DefaultDockerImage : request.DockerImage.Trim();
        var inspect = probe.Run(engine, ["image", "inspect", image, "--format", "{{.Id}}"], 8000);
        var imageId = inspect.StandardOutput.Trim();
        if (!inspect.Started || inspect.ExitCode != 0 || imageId.Length == 0)
        {
            if (!inspect.Started || LooksLikeDaemonFailure(inspect.StandardError))
            {
                var daemonDetail = inspect.Started && !string.IsNullOrWhiteSpace(inspect.StandardError)
                    ? FirstLine(inspect.StandardError)
                    : "the Docker daemon is not reachable";
                return new PreflightCheck("docker", title, CheckStatus.Fail,
                    $"Docker found ({dockerVersion}), but the Docker daemon is not reachable ('{engine} image inspect' failed: {daemonDetail}).",
                    "Start Docker Desktop / the Docker daemon (docker info) and run preflight again; the toolchain image is only checked after the daemon is up.");
            }

            var buildHint = string.Equals(image, GuiSettings.DefaultDockerImage, StringComparison.Ordinal)
                ? "Build the default toolchain image once from the repo root: bash scripts/docker/build_release_sdk_image.sh (Containerfile.release-sdk-net10 / Containerfile.toolchain), or run with Docker disabled."
                : $"Build or pull the toolchain image '{image}' (the default Release SDK image is built with: bash scripts/docker/build_release_sdk_image.sh), or clear the Docker image override under Advanced.";
            return new PreflightCheck("docker", title, CheckStatus.Fail,
                $"Docker found ({dockerVersion}), but the toolchain image '{image}' is not present locally.",
                buildHint);
        }

        var shortId = imageId.Length > 19 ? imageId[..19] : imageId;
        return new PreflightCheck("docker", title, CheckStatus.Ok, $"{dockerVersion} ({engine}); image '{image}' present ({shortId}).");
    }

    private static bool LooksLikeDaemonFailure(string? stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr))
        {
            return false;
        }

        var text = stderr.ToLowerInvariant();
        return text.Contains("cannot connect to the docker daemon", StringComparison.Ordinal)
            || text.Contains("is the docker daemon running", StringComparison.Ordinal)
            || text.Contains("error during connect", StringComparison.Ordinal)
            || text.Contains("failed to connect to the docker", StringComparison.Ordinal)
            || text.Contains("docker daemon is not running", StringComparison.Ordinal)
            || text.Contains("open //./pipe/docker", StringComparison.Ordinal)
            || text.Contains("dockerdesktoplinuxengine", StringComparison.Ordinal)
            || text.Contains("permission denied while trying to connect to the docker daemon socket", StringComparison.Ordinal)
            || text.Contains("docker.sock", StringComparison.Ordinal)
            || text.Contains("podman machine", StringComparison.Ordinal)
            || text.Contains("cannot connect to podman", StringComparison.Ordinal);
    }

    private static PreflightCheck CheckBuildTools(string? repoRoot, bool contentReadersEnabled, bool jsonSavesEnabled, ISystemProbe probe)
    {
        const string title = "Build tool CLIs (gamepatcher / patcher / nativestubs / baking / content-readers / save-json)";
        if (repoRoot is null)
        {
            return new PreflightCheck("tools", title, CheckStatus.Skipped, "Repository root not found; build tools were not checked.");
        }

        var missing = new List<string>();
        var checkedCount = 0;
        foreach (var (name, projectDir, dllName) in BuildTools)
        {
            if (name == "ContentReaders" && !contentReadersEnabled)
            {
                continue;
            }

            if (name == "SaveJson" && !jsonSavesEnabled)
            {
                continue;
            }

            checkedCount++;
            var binDir = Path.Combine(repoRoot, "src", projectDir, "Cli", "bin");
            var found = probe.FileExists(Path.Combine(binDir, "Release", "net11.0", dllName))
                || probe.FileExists(Path.Combine(binDir, "Debug", "net11.0", dllName))
                || probe.FindFiles(binDir, dllName, recursive: true).Count > 0;
            if (!found)
            {
                missing.Add($"{name} ({dllName})");
            }
        }

        if (missing.Count > 0)
        {
            return new PreflightCheck("tools", title, CheckStatus.Fail,
                $"Missing built tool CLI(s): {string.Join(", ", missing)}.",
                "Build the solution once: dotnet build StardewMAPI-nx.sln -c Release");
        }

        return new PreflightCheck("tools", title, CheckStatus.Ok, $"{checkedCount}/{checkedCount} required tool CLI DLLs found under src/*/Cli/bin.");
    }

    private static PreflightCheck CheckCompatMonogame(string? repoRoot, ISystemProbe probe)
    {
        const string title = "Compatible MonoGame.Framework.dll";
        if (repoRoot is null)
        {
            return new PreflightCheck("monogame-compat", title, CheckStatus.Skipped, "Repository root not found; not checked.");
        }

        var path = CompatMonogamePath(repoRoot);
        return probe.FileExists(path)
            ? new PreflightCheck("monogame-compat", title, CheckStatus.Ok, $"Found {path}.")
            : new PreflightCheck("monogame-compat", title, CheckStatus.Warn,
                $"Not found at {CompatMonogameRelativePath}; stage_patch.sh keeps the desktop MonoGame.Framework.dll without it.",
                $"Build/copy {CompatMonogameRelativePath} (see native/monogame-compat).");
    }

    private static PreflightCheck CheckSmapi(string? repoRoot, bool modsPresent, ISystemProbe probe)
    {
        const string title = "SMAPI no-JIT build (Switch-Smapi submodule)";
        if (repoRoot is null)
        {
            return new PreflightCheck("smapi", title, CheckStatus.Skipped, "Repository root not found; SMAPI was not checked.");
        }

        var path = SmapiPath(repoRoot);
        var exists = probe.FileExists(path);
        if (modsPresent)
        {
            return exists
                ? new PreflightCheck("smapi", title, CheckStatus.Ok, $"Found {path}.")
                : new PreflightCheck("smapi", title, CheckStatus.Fail,
                    $"StardewModdingAPI.dll (no-JIT Release) was not found at {SmapiRelativePath}; the bake stage needs it when mods are present.",
                    "Initialize the submodule (git submodule update --init --recursive) and build the no-JIT Release StardewModdingAPI, or pass a built DLL via the CLI.");
        }

        return exists
            ? new PreflightCheck("smapi", title, CheckStatus.Ok, $"Present ({path}); not required without a mods folder.")
            : new PreflightCheck("smapi", title, CheckStatus.Warn,
                "Not found — only needed when a mods folder with mods is selected.",
                "Initialize and build the Switch-Smapi no-JIT Release build before baking mods (git submodule update --init --recursive).");
    }

    private static PreflightCheck CheckGame(PreflightRequest request, ISystemProbe probe)
    {
        const string title = "Stardew Valley game folder";
        var gameDir = request.GameDir.Trim();
        if (gameDir.Length == 0)
        {
            return new PreflightCheck("game", title, CheckStatus.Fail, "No game folder selected.",
                "Browse to your Stardew Valley install folder (Steam: steamapps\\common\\Stardew Valley).");
        }

        if (!probe.DirectoryExists(gameDir))
        {
            return new PreflightCheck("game", title, CheckStatus.Fail, $"Game folder not found: {gameDir}",
                "Browse to your Stardew Valley install folder (Steam: steamapps\\common\\Stardew Valley).");
        }

        var missing = new List<string>();
        if (!probe.FileExists(Path.Combine(gameDir, "Stardew Valley.dll"))) missing.Add("Stardew Valley.dll");
        if (!probe.FileExists(Path.Combine(gameDir, "MonoGame.Framework.dll"))) missing.Add("MonoGame.Framework.dll");
        if (!probe.DirectoryExists(Path.Combine(gameDir, "Content"))) missing.Add("Content/");
        var hasExe = probe.FileExists(Path.Combine(gameDir, "Stardew Valley.exe"));

        if (missing.Count > 0)
        {
            return new PreflightCheck("game", title, CheckStatus.Fail,
                $"'{gameDir}' is missing: {string.Join(", ", missing)}.",
                "Select the Stardew Valley PC install folder that contains Content/, Stardew Valley.dll and MonoGame.Framework.dll.");
        }

        if (!hasExe)
        {
            return new PreflightCheck("game", title, CheckStatus.Warn,
                $"'{gameDir}' has Stardew Valley.dll, MonoGame.Framework.dll and Content/, but Stardew Valley.exe is missing (the pipeline does not need the exe, but this may not be a full PC install).",
                "Check that you selected the Stardew Valley install folder itself (not a parent or a mod folder).");
        }

        return new PreflightCheck("game", title, CheckStatus.Ok, $"'{gameDir}': Stardew Valley.exe, Stardew Valley.dll, MonoGame.Framework.dll and Content/ present.");
    }

    private static PreflightCheck CheckMods(PreflightRequest request, ISystemProbe probe)
    {
        const string title = "Mods folder (optional)";
        var modsDir = request.ModsDir.Trim();
        if (modsDir.Length == 0)
        {
            return new PreflightCheck("mods", title, CheckStatus.Ok, "No mods folder selected (vanilla build).");
        }

        if (!probe.DirectoryExists(modsDir))
        {
            return new PreflightCheck("mods", title, CheckStatus.Fail, $"Mods folder not found: {modsDir}",
                "Browse to your mods folder (each mod in its own subfolder with a manifest.json) or clear the field for a vanilla build.");
        }

        if (probe.FileExists(Path.Combine(modsDir, "manifest.json")))
        {
            return new PreflightCheck("mods", title, CheckStatus.Ok,
                $"Single mod folder selected ('{modsDir}' contains manifest.json); it will be staged under its own folder name.");
        }

        var modCount = probe.FileExists(Path.Combine(modsDir, "manifest.json"))
            ? 1
            : ModScanner.FindModDirectories(modsDir, probe).Count;
        if (modCount == 0)
        {
            return new PreflightCheck("mods", title, CheckStatus.Warn,
                $"No <mod>/manifest.json found under '{modsDir}' (empty folder).",
                "Point the mods folder at the folder whose subfolders are the mods, or at a single mod folder itself (with manifest.json).");
        }

        return new PreflightCheck("mods", title, CheckStatus.Ok, $"{modCount} mod folder(s) with manifest.json under '{modsDir}'.");
    }

    private static PreflightCheck CheckKeys(string? repoRoot, bool isNsp, string keysFile, ISystemProbe probe)
    {
        const string title = "prod.keys (NSP)";
        if (!isNsp)
        {
            return new PreflightCheck("keys", title, CheckStatus.Skipped, "Not needed for SD package (NRO) output.");
        }

        var path = keysFile.Trim();
        if (path.Length == 0)
        {
            return new PreflightCheck("keys", title, CheckStatus.Fail, "No prod.keys file selected.",
                "Select your own prod.keys (dumped from your console; never share or commit it). Contents are only checked for required key names, never displayed or copied.");
        }

        if (!probe.FileExists(path))
        {
            return new PreflightCheck("keys", title, CheckStatus.Fail, $"prod.keys file not found: {path}",
                "Browse to your prod.keys file (e.g. %USERPROFILE%\\.switch\\prod.keys).");
        }

        if (repoRoot is not null && IsInsideDirectory(path, repoRoot))
        {
            return new PreflightCheck("keys", title, CheckStatus.Fail,
                $"The selected prod.keys is inside the repository ({path}); stage_nsp.sh refuses keys inside the repo.",
                "Move prod.keys outside the repository (e.g. %USERPROFILE%\\.switch\\prod.keys) and select it there.");
        }

        var content = probe.ReadAllText(path);
        if (content is null)
        {
            return new PreflightCheck("keys", title, CheckStatus.Fail, $"prod.keys could not be read: {path}",
                "Check the file permissions and select a readable prod.keys file.");
        }

        var inspection = KeysFileInspector.Inspect(content);
        if (!inspection.IsValid)
        {
            return new PreflightCheck("keys", title, CheckStatus.Fail,
                $"prod.keys is missing required key name(s): {string.Join(", ", inspection.MissingNames)} (values are never displayed).",
                "Use a full prod.keys dump that contains header_key (or header_kek_source + header_key_source) and key_area_key_application_00 (or key_area_key_application_source + aes_kek_generation_source + aes_key_generation_source).");
        }

        return new PreflightCheck("keys", title, CheckStatus.Ok,
            $"prod.keys found; required key names present ({string.Join(", ", inspection.PresentNames)}). Contents are never copied or logged.");
    }

    private static PreflightCheck CheckIconAndNpdm(string? repoRoot, bool isNsp, string iconPath, ISystemProbe probe)
    {
        const string title = "Icon (256x256 JPEG) & NPDM template (NSP)";
        if (!isNsp)
        {
            return new PreflightCheck("icon", title, CheckStatus.Skipped, "Not needed for SD package (NRO) output.");
        }

        var problems = new List<string>();
        if (repoRoot is null)
        {
            problems.Add($"repository root not found ({NpdmRelativePath})");
        }
        else if (!probe.FileExists(NpdmPath(repoRoot)))
        {
            problems.Add($"{NpdmRelativePath} is missing");
        }

        var resolvedIcon = BuildArguments.ResolveIconPath(iconPath, repoRoot);
        var bytes = probe.ReadAllBytes(resolvedIcon);
        if (bytes is null)
        {
            problems.Add($"icon not found: {resolvedIcon}");
        }
        else
        {
            var dimensions = JpegInspector.TryGetDimensions(bytes);
            if (dimensions is null)
            {
                problems.Add($"icon is not a valid JPEG: {resolvedIcon}");
            }
            else if (dimensions.Value.Width != 256 || dimensions.Value.Height != 256)
            {
                problems.Add($"icon must be 256x256 (found {dimensions.Value.Width}x{dimensions.Value.Height}): {resolvedIcon}");
            }
        }

        if (problems.Count > 0)
        {
            return new PreflightCheck("icon", title, CheckStatus.Fail, string.Join("; ", problems) + ".",
                $"Use the default {DefaultIconRelativePath} (256x256 JPEG) or supply your own 256x256 JPEG; keep {NpdmRelativePath} in the repo.");
        }

        return new PreflightCheck("icon", title, CheckStatus.Ok, $"Icon {resolvedIcon} is a 256x256 JPEG; NPDM template present.");
    }

    private static PreflightCheck CheckOutput(string? repoRoot, PreflightRequest request, ISystemProbe probe)
    {
        const string title = "Output & work folders writable";
        var outputDir = request.OutputDir.Trim();
        if (outputDir.Length == 0)
        {
            return new PreflightCheck("output", title, CheckStatus.Fail, "No output folder selected.",
                "Choose an output folder outside the repository (e.g. Documents\\StardewMAPI-out).");
        }

        var workDir = string.IsNullOrWhiteSpace(request.WorkDir) ? GuiSettings.DefaultWorkDir() : request.WorkDir.Trim();
        var outputFull = PathUtil.TryGetFullPath(outputDir) ?? outputDir;
        var workFull = PathUtil.TryGetFullPath(workDir) ?? workDir;
        var outputOk = probe.IsWritableDirectory(outputFull);
        var workOk = probe.IsWritableDirectory(workFull);
        if (!outputOk || !workOk)
        {
            var bad = new List<string>();
            if (!outputOk) bad.Add($"output '{outputFull}'");
            if (!workOk) bad.Add($"work '{workFull}'");
            return new PreflightCheck("output", title, CheckStatus.Fail, $"Not writable: {string.Join(", ", bad)}.",
                "Choose folders under your user profile (e.g. Documents) that you can create/write.");
        }

        var outputInsideRepo = repoRoot is not null && IsInsideDirectory(outputFull, repoRoot);
        var workInsideRepo = repoRoot is not null && IsInsideDirectory(workFull, repoRoot);
        if (outputInsideRepo || workInsideRepo)
        {
            var inside = new List<string>();
            if (outputInsideRepo) inside.Add($"output '{outputFull}'");
            if (workInsideRepo) inside.Add($"work '{workFull}'");
            return new PreflightCheck("output", title, CheckStatus.Fail,
                $"The {string.Join(" and ", inside)} folder is inside the repository; the stage scripts refuse output/work paths inside the repo.",
                "Choose output and work folders outside the repository (e.g. Documents/StardewMAPI-out).");
        }

        return new PreflightCheck("output", title, CheckStatus.Ok, $"Output: {outputFull}; work: {workFull} (writable).");
    }

    private static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return line ?? string.Empty;
    }

    private static bool IsInsideDirectory(string path, string directory)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            var fullDirectory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return fullPath.StartsWith(fullDirectory + Path.DirectorySeparatorChar, comparison)
                || string.Equals(fullPath, fullDirectory, comparison);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return false;
        }
    }
}
