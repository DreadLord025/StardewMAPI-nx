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

    public bool Zip { get; init; }

    public bool GenerateContentReaders { get; init; } = true;

    public bool JsonSaves { get; init; }

    public bool BakeMods { get; init; } = true;

    public ModAotMode ModAot { get; init; } = ModAotMode.Minimal;

    public string TitleId { get; init; } = GuiSettings.DefaultTitleId;

    public string FromStage { get; init; } = string.Empty;

    public string ContentRoot { get; init; } = string.Empty;

    public string InputsDir { get; init; } = string.Empty;

    public static PreflightRequest FromSettings(GuiSettings settings, string? resolvedRepoRoot = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new PreflightRequest
        {
            RepoRoot = (resolvedRepoRoot ?? settings.RepoRoot ?? string.Empty).Trim(),
            GameDir = settings.GameDir.Trim(),
            ModsDir = settings.ModsDir.Trim(),
            KeysFile = settings.KeysFile.Trim(),
            OutputDir = settings.OutputDir.Trim(),
            WorkDir = string.IsNullOrWhiteSpace(settings.WorkDir) ? GuiSettings.DefaultWorkDir() : settings.WorkDir.Trim(),
            IconPath = settings.IconPath.Trim(),
            CliDll = settings.CliDll.Trim(),
            DockerImage = string.IsNullOrWhiteSpace(settings.DockerImage) ? GuiSettings.DefaultDockerImage : settings.DockerImage.Trim(),
            OutputKind = settings.OutputKind,
            AotMode = settings.AotMode,
            Docker = settings.Docker,
            Zip = settings.Zip,
            GenerateContentReaders = settings.GenerateContentReaders,
            JsonSaves = settings.JsonSaves,
            BakeMods = settings.BakeMods,
            ModAot = settings.ModAot,
            TitleId = settings.TitleId.Trim(),
            FromStage = settings.FromStage.Trim(),
            ContentRoot = settings.ContentRoot.Trim(),
            InputsDir = settings.InputsDir.Trim(),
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

    public static PreflightReport Check(PreflightRequest request, ISystemProbe probe, string? environmentRepoRoot = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(probe);

        var checks = new List<PreflightCheck>();
        var fromStage = request.FromStage.Trim().ToLowerInvariant();
        var isNsp = request.OutputKind == OutputKind.Nsp;
        var prepareRuns = fromStage.Length == 0 || fromStage == "prepare";
        var earlyStagesRun = fromStage.Length == 0 || fromStage is "prepare" or "patch" or "bake";
        var modsRequested = !string.IsNullOrWhiteSpace(request.ModsDir);

        var repoRoot = RepoLocator.FindRepoRoot(probe, request.RepoRoot, environmentRepoRoot);
        checks.Add(CheckRepo(repoRoot, request, probe));

        checks.Add(CheckDotNet(probe));

        var (cliCheck, cliPath, capabilities, cliAvailable) = CheckCli(repoRoot, request, probe);
        checks.Add(cliCheck);
        checks.Add(CheckNspSupport(isNsp, cliAvailable, capabilities));
        checks.Add(CheckNspTitle(isNsp, request.TitleId));
        checks.Add(CheckContentRoot(cliAvailable, capabilities, request.ContentRoot));
        checks.Add(CheckJsonSaves(cliAvailable, capabilities, request.JsonSaves));
        checks.Add(CheckAotMode(cliAvailable, capabilities, request.AotMode, request.Docker, request.DockerImage));
        checks.Add(CheckModAot(cliAvailable, capabilities, request.ModAot, modsRequested));

        checks.Add(CheckDocker(request, probe));
        checks.Add(CheckBuildTools(repoRoot, request.GenerateContentReaders, request.JsonSaves, earlyStagesRun, fromStage, probe));
        checks.Add(CheckCompatMonogame(repoRoot, probe));
        checks.Add(CheckSmapi(repoRoot, modsRequested, request.BakeMods, earlyStagesRun, fromStage, probe));
        checks.Add(CheckGame(request, prepareRuns, fromStage, probe));
        checks.Add(CheckMods(request, probe));
        checks.Add(CheckKeys(repoRoot, isNsp, request.KeysFile, probe));
        checks.Add(CheckIconAndNpdm(repoRoot, isNsp, request.IconPath, probe));
        checks.Add(CheckInputsDir(request.InputsDir, probe));
        checks.Add(CheckOutput(repoRoot, request, probe));
        checks.Add(CheckZip(request.Zip, probe));

        return new PreflightReport(checks, capabilities, repoRoot, cliPath);
    }

    private static PreflightCheck CheckRepo(string? repoRoot, PreflightRequest request, ISystemProbe probe)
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

        var missingOptional = OptionalStageScripts.Where(script => !probe.FileExists(Path.Combine(repoRoot, "scripts", script))).ToList();
        if (missingOptional.Count > 0)
        {
            return new PreflightCheck("repo", title, CheckStatus.Warn,
                $"Repo '{repoRoot}' found; optional script(s) missing: {string.Join(", ", missingOptional)} (bake / NSP stages unavailable).",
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
        var result = probe.Run("dotnet", ["--list-runtimes"], 8000);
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
            return new PreflightCheck("dotnet", title, CheckStatus.Ok, $"Found {line}.");
        }

        var detail = result.ExitCode == 0
            ? "No Microsoft.NETCore.App 11.x runtime is installed ('dotnet --list-runtimes')."
            : $"'dotnet --list-runtimes' exited with code {result.ExitCode}: {FirstLine(result.StandardError)}";
        return new PreflightCheck("dotnet", title, CheckStatus.Fail, detail,
            "Install the .NET 11 SDK/runtime (the CLI targets net11.0).");
    }

    private static (PreflightCheck Check, string? CliPath, CliCapabilities Capabilities, bool Available) CheckCli(
        string? repoRoot, PreflightRequest request, ISystemProbe probe)
    {
        const string title = "StardewMAPI-nx CLI (stardewmapi-nx.dll)";
        var location = CliLocator.FindCliDll(probe, repoRoot, request.CliDll);
        if (location.Path is null)
        {
            var missingDetail = location.ConfiguredMissing
                ? $"Configured CLI DLL was not found: {location.Source}"
                : "stardewmapi-nx.dll was not found under src\\StardewMAPI.Nx.Cli\\bin\\{Release,Debug}\\net11.0\\ (or a configured path).";
            return (new PreflightCheck("cli", title, CheckStatus.Fail, missingDetail,
                $"Build the CLI: {CliLocator.BuildCliHint}"), null, CliCapabilities.None, false);
        }

        var capabilities = CliLocator.ProbeCapabilities(probe, location.Path, out var probeError);
        if (probeError is not null)
        {
            return (new PreflightCheck("cli", title, CheckStatus.Warn,
                $"CLI found at {location.Path} ({location.Source}), but 'dotnet stardewmapi-nx.dll build --help' failed: {probeError}",
                $"Rebuild the CLI: {CliLocator.BuildCliHint}"), location.Path, capabilities, true);
        }

        var detail = $"CLI: {location.Path} ({location.Source}); options detected: " +
            $"build --nsp: {(capabilities.SupportsNsp ? "yes" : "no")}, " +
            $"--keys: {(capabilities.SupportsKeys ? "yes" : "no")}, " +
            $"--content-root: {(capabilities.SupportsContentRoot ? "yes" : "no")}, " +
            $"--json-saves: {(capabilities.SupportsJsonSaves ? "yes" : "no")}, " +
            $"--aot-mode: {(capabilities.SupportsAotMode ? "yes" : "no")}.";
        return (new PreflightCheck("cli", title, CheckStatus.Ok, detail), location.Path, capabilities, true);
    }

    private static PreflightCheck CheckNspSupport(bool isNsp, bool cliAvailable, CliCapabilities capabilities)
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

        if (!capabilities.SupportsNsp)
        {
            return new PreflightCheck("nsp-support", title, CheckStatus.Fail,
                "The installed CLI's 'build --help' does not list --nsp, so it cannot build an NSP yet.",
                "Rebuild/update the CLI (src\\StardewMAPI.Nx.Cli with 'build --nsp'), or choose 'SD package (NRO)' output for now.");
        }

        var missingFlags = new List<string>();
        if (!capabilities.SupportsKeys) missingFlags.Add("--keys");
        if (!capabilities.SupportsTitleId) missingFlags.Add("--title-id");
        if (!capabilities.SupportsTitle && !capabilities.SupportsTitleName) missingFlags.Add("--title");
        if (!capabilities.SupportsAuthor) missingFlags.Add("--author");
        if (!capabilities.SupportsIcon) missingFlags.Add("--icon");
        if (missingFlags.Count > 0)
        {
            return new PreflightCheck("nsp-support", title, CheckStatus.Warn,
                $"CLI supports --nsp, but does not advertise: {string.Join(", ", missingFlags)}. Those form fields are not forwarded (the prod.keys path is exported as {BuildArguments.ProdKeysEnvironmentVariable}).",
                "Update the CLI for full NSP option support; the NSP will use the CLI/stage defaults for the unlisted options.");
        }

        return new PreflightCheck("nsp-support", title, CheckStatus.Ok, "CLI supports build --nsp with --keys, --title-id, --title, --author and --icon.");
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

    private static PreflightCheck CheckModAot(bool cliAvailable, CliCapabilities capabilities, ModAotMode modAot, bool modsRequested)
    {
        const string title = "Mod AOT inputs (Minimal vs Full)";
        if (modAot != ModAotMode.Full)
        {
            return new PreflightCheck("mod-aot", title, CheckStatus.Ok,
                "Minimal mod AOT inputs selected (CLI default --minimal-aot-inputs; recommended, fits the link budget).");
        }

        if (!modsRequested)
        {
            return new PreflightCheck("mod-aot", title, CheckStatus.Warn,
                "Full mod AOT inputs are selected, but no mods folder is set; the option has no effect.",
                "Select 'Minimal' or choose a mods folder.");
        }

        if (!cliAvailable)
        {
            return new PreflightCheck("mod-aot", title, CheckStatus.Skipped, "CLI not available; full mod AOT support was not checked.");
        }

        if (!capabilities.SupportsFullModAot)
        {
            return new PreflightCheck("mod-aot", title, CheckStatus.Fail,
                "Full mod AOT inputs are selected, but the installed CLI's 'build --help' does not list --full-aot-inputs (bake always uses minimal AOT inputs).",
                "Select 'Minimal (CLI default)' or rebuild/update the CLI.");
        }

        return new PreflightCheck("mod-aot", title, CheckStatus.Ok, "Full mod AOT inputs are enabled (--full-aot-inputs) and supported by the CLI.");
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

    private static PreflightCheck CheckContentRoot(bool cliAvailable, CliCapabilities capabilities, string contentRoot)
    {
        const string title = "Content root (--content-root, optional)";
        if (!cliAvailable)
        {
            return new PreflightCheck("content-root", title, CheckStatus.Skipped, "CLI not available; --content-root support was not checked.");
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

    private static PreflightCheck CheckJsonSaves(bool cliAvailable, CliCapabilities capabilities, bool jsonSaves)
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

        if (!capabilities.SupportsJsonSaves)
        {
            return new PreflightCheck("json-saves", title, CheckStatus.Fail,
                "Fast JSON saves are enabled, but the installed CLI's 'build --help' does not list --json-saves.",
                "Rebuild/update the CLI (src\\StardewMAPI.Nx.Cli), or uncheck 'Fast JSON saves'.");
        }

        return new PreflightCheck("json-saves", title, CheckStatus.Ok,
            "Supported by the CLI; SaveSerialization.dll is generated before the patch stage and the main save is written as SJ01 typed JSON (legacy XML saves still load).");
    }

    private static PreflightCheck CheckAotMode(bool cliAvailable, CliCapabilities capabilities, AotMode aotMode, DockerMode docker, string dockerImage)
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

        if (!capabilities.SupportsAotMode)
        {
            return new PreflightCheck("aot-mode", title, CheckStatus.Fail,
                "Optimized AOT is selected, but the installed CLI's 'build --help' does not list --aot-mode.",
                "Rebuild/update the CLI (src\\StardewMAPI.Nx.Cli), or select 'Fast (standard AOT)'.");
        }

        var image = string.IsNullOrWhiteSpace(dockerImage) ? GuiSettings.DefaultDockerImage : dockerImage.Trim();
        var llvmBundled = docker != DockerMode.Disable && string.Equals(image, GuiSettings.DefaultDockerImage, StringComparison.Ordinal);
        return new PreflightCheck("aot-mode", title, CheckStatus.Ok, llvmBundled
            ? "Optimized (LLVM AOT + generic-instance dedup): stage_aot.sh runs with --llvm --aot-dedup; the default Release toolchain image bundles the LLVM 19 compiler. The AOT stage takes much longer and produces smaller, faster code."
            : "Optimized (LLVM AOT + generic-instance dedup): stage_aot.sh runs with --llvm --aot-dedup. The LLVM compiler must exist in the aot toolchain (bundled in the default Release SDK image; with Docker disabled or a legacy Debug SDK, install it with scripts/fetch_llvm_aot.sh or pass --llvm-aot-dir). The AOT stage takes much longer.");
    }

    private static PreflightCheck CheckDocker(PreflightRequest request, ISystemProbe probe)
    {
        const string title = "Docker + toolchain image";
        if (request.Docker == DockerMode.Disable)
        {
            return new PreflightCheck("docker", title, CheckStatus.Skipped,
                "Docker disabled (--no-docker); the host must provide bash and the devkitPro toolchain for the aot/link stages.");
        }

        var version = probe.Run("docker", ["--version"], 5000);
        if (!version.Started)
        {
            return new PreflightCheck("docker", title, probe.IsWindows ? CheckStatus.Fail : CheckStatus.Warn,
                "Docker CLI was not found on PATH.",
                probe.IsWindows
                    ? "Install and start Docker Desktop (the aot/link stages run in the toolchain container on Windows), or use a host with devkitPro and set Docker to Disable."
                    : "Install Docker or run on a host with devkitPro and set Docker to Disable.");
        }

        if (version.ExitCode != 0)
        {
            return new PreflightCheck("docker", title, CheckStatus.Fail,
                $"'docker --version' failed: {FirstLine(version.StandardError)}",
                "Start Docker Desktop / the Docker daemon and run preflight again.");
        }

        var dockerVersion = FirstLine(version.StandardOutput);
        var image = string.IsNullOrWhiteSpace(request.DockerImage) ? GuiSettings.DefaultDockerImage : request.DockerImage.Trim();
        var inspect = probe.Run("docker", ["image", "inspect", image, "--format", "{{.Id}}"], 8000);
        var imageId = inspect.StandardOutput.Trim();
        if (!inspect.Started || inspect.ExitCode != 0 || imageId.Length == 0)
        {
            var buildHint = string.Equals(image, GuiSettings.DefaultDockerImage, StringComparison.Ordinal)
                ? "Build the default toolchain image once from the repo root: bash scripts/docker/build_release_sdk_image.sh (Containerfile.release-sdk / Containerfile.toolchain), or run with Docker disabled."
                : $"Build or pull the toolchain image '{image}' (the default Release SDK image is built with: bash scripts/docker/build_release_sdk_image.sh), or clear the Docker image override under Advanced.";
            return new PreflightCheck("docker", title, CheckStatus.Fail,
                $"Docker found ({dockerVersion}), but the toolchain image '{image}' is not present locally.",
                buildHint);
        }

        var shortId = imageId.Length > 19 ? imageId[..19] : imageId;
        return new PreflightCheck("docker", title, CheckStatus.Ok, $"{dockerVersion}; image '{image}' present ({shortId}).");
    }

    private static PreflightCheck CheckBuildTools(string? repoRoot, bool contentReadersEnabled, bool jsonSavesEnabled, bool earlyStagesRun, string fromStage, ISystemProbe probe)
    {
        const string title = "Build tool CLIs (gamepatcher / patcher / nativestubs / baking / content-readers / save-json)";
        if (repoRoot is null)
        {
            return new PreflightCheck("tools", title, CheckStatus.Skipped, "Repository root not found; build tools were not checked.");
        }

        if (!earlyStagesRun)
        {
            return new PreflightCheck("tools", title, CheckStatus.Skipped, $"Not needed when starting from stage '{fromStage}'.");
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

        return new PreflightCheck("tools", title, CheckStatus.Ok, $"{checkedCount}/{checkedCount} required tool CLI DLLs found under src\\*\\Cli\\bin.");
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

    private static PreflightCheck CheckSmapi(string? repoRoot, bool modsRequested, bool bakeMods, bool earlyStagesRun, string fromStage, ISystemProbe probe)
    {
        const string title = "SMAPI no-JIT build (Switch-Smapi submodule)";
        if (repoRoot is null)
        {
            return new PreflightCheck("smapi", title, CheckStatus.Skipped, "Repository root not found; SMAPI was not checked.");
        }

        var path = SmapiPath(repoRoot);
        var exists = probe.FileExists(path);
        if (modsRequested && earlyStagesRun && !bakeMods)
        {
            return new PreflightCheck("smapi", title, CheckStatus.Skipped, "Baking disabled (--no-bake); SMAPI is not needed.");
        }

        if (modsRequested && earlyStagesRun)
        {
            return exists
                ? new PreflightCheck("smapi", title, CheckStatus.Ok, $"Found {path}.")
                : new PreflightCheck("smapi", title, CheckStatus.Fail,
                    $"StardewModdingAPI.dll (no-JIT Release) was not found at {SmapiRelativePath}; the bake stage needs it when mods are present.",
                    "Initialize the submodule (git submodule update --init --recursive) and build the no-JIT Release StardewModdingAPI, or pass a built DLL via the CLI.");
        }

        if (!earlyStagesRun)
        {
            return new PreflightCheck("smapi", title, CheckStatus.Skipped, $"Not needed when starting from stage '{fromStage}'.");
        }

        return exists
            ? new PreflightCheck("smapi", title, CheckStatus.Ok, $"Present ({path}); not required without a mods folder.")
            : new PreflightCheck("smapi", title, CheckStatus.Warn,
                "Not found — only needed when a mods folder with mods is selected.",
                "Initialize and build the Switch-Smapi no-JIT Release build before baking mods (git submodule update --init --recursive).");
    }

    private static PreflightCheck CheckGame(PreflightRequest request, bool prepareRuns, string fromStage, ISystemProbe probe)
    {
        const string title = "Stardew Valley game folder";
        if (!prepareRuns)
        {
            return new PreflightCheck("game", title, CheckStatus.Skipped, $"Not needed when starting from stage '{fromStage}'.");
        }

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

        var modCount = probe.GetDirectories(modsDir).Count(dir => probe.FileExists(Path.Combine(dir, "manifest.json")));
        if (modCount == 0)
        {
            return new PreflightCheck("mods", title, CheckStatus.Warn,
                $"No <mod>/manifest.json found directly under '{modsDir}' (empty folder or mods nested deeper).",
                "Point the mods folder at the folder whose direct subfolders are the mods.");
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
                "Use a full prod.keys dump that contains header_key and key_area_key_application_00 (key generation 1).");
        }

        return new PreflightCheck("keys", title, CheckStatus.Ok,
            "prod.keys found; required key names present (header_key, key_area_key_application_00). Contents are never copied or logged.");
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
        if (outputInsideRepo && request.OutputKind == OutputKind.Nsp)
        {
            return new PreflightCheck("output", title, CheckStatus.Fail,
                $"The output folder is inside the repository ({outputFull}); 'build --nsp' refuses NSP output paths inside the repo.",
                "Choose an output folder outside the repository (e.g. Documents\\StardewMAPI-out).");
        }

        if (outputInsideRepo || workInsideRepo)
        {
            return new PreflightCheck("output", title, CheckStatus.Warn,
                $"Writable, but the {(outputInsideRepo ? "output" : "work")} folder is inside the repository ({outputFull} / {workFull}).",
                "Use folders outside the repository so game/mod content is never staged or committed inside the checkout.");
        }

        return new PreflightCheck("output", title, CheckStatus.Ok, $"Output: {outputFull}; work: {workFull} (writable).");
    }

    private static PreflightCheck CheckZip(bool zipRequested, ISystemProbe probe)
    {
        const string title = "Zip tool (--zip)";
        if (!zipRequested)
        {
            return new PreflightCheck("zip", title, CheckStatus.Skipped, "Not requested.");
        }

        var result = probe.Run("zip", ["-v"], 5000);
        if (result.Started && (result.ExitCode == 0 || result.StandardOutput.Length > 0))
        {
            return new PreflightCheck("zip", title, CheckStatus.Ok, "Info-ZIP 'zip' is available on PATH.");
        }

        return new PreflightCheck("zip", title, CheckStatus.Fail, "'zip' was not found on PATH (stage_package.sh needs it for --zip).",
            "Install Info-ZIP zip on PATH (e.g. via Git for Windows/MSYS2 or a zip package) or uncheck 'Also create SD zip'.");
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
