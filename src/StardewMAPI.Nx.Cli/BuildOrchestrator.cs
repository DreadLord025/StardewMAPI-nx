using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StardewMAPI.Nx.Cli;

/// <summary>A preflight or stage failure with the process exit code to propagate.</summary>
internal sealed record BuildError(string Code, string Message, int ExitCode);

/// <summary>Resolved tool path and the option/environment variable that supplied it.</summary>
internal sealed record ToolRef(string? Path, string? Source, string DisplayName, string Hint)
{
    public bool IsAvailable => !string.IsNullOrWhiteSpace(Path) && File.Exists(Path);

    public string MissingMessage() => Path is null
        ? $"{DisplayName} not found. {Hint}"
        : $"{DisplayName} not found at '{Path}' (from {Source ?? "discovery"}). {Hint}";
}

internal sealed record ContentReadersPlan(
    string Mode,
    string? Path,
    string? SkipReason,
    string[] Command,
    string? Error);

internal sealed record SaveSerializationPlan(
    string Mode,
    string? Path,
    string? SkipReason,
    string[] Command,
    string? Error,
    string? GameAssembly = null,
    string[]? ModsDirs = null)
{
    public string? Log { get; init; }

    public long? Bytes { get; init; }

    public string? Sha256 { get; init; }
}

internal sealed record OrchestratedStage(
    string Name,
    int Order,
    string CanonicalScript,
    string ScriptPath,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment,
    bool UseDocker,
    string? SkipReason)
{
    public IReadOnlyList<DockerMount> DockerMounts { get; init; } = [];

    /// <summary>Container name fixed at plan time so execution, cleanup and manifest use the same value.</summary>
    public string? DockerContainerName { get; init; }
}

/// <summary>Resolved work-directory layout shared with the stage scripts.</summary>
internal sealed record BuildLayout(
    string Workdir,
    string BuildDir,
    string PrepareDir,
    string PatchDir,
    string BakeDir,
    string AotDir,
    string LinkDir,
    string LogsDir,
    string ContentReadersDir,
    string SaveSerializationDir)
{
    public static BuildLayout Resolve(string workdir)
    {
        var root = Path.GetFullPath(workdir);
        var buildEnv = Environment.GetEnvironmentVariable("STARDEWMAPI_NX_BUILD_DIR");
        var buildDir = string.IsNullOrWhiteSpace(buildEnv)
            ? Path.Combine(root, "build")
            : Path.GetFullPath(buildEnv.Trim());
        return new BuildLayout(
            root,
            buildDir,
            Path.Combine(buildDir, "prepare"),
            Path.Combine(buildDir, "patch"),
            Path.Combine(buildDir, "bake"),
            Path.Combine(buildDir, "aot"),
            Path.Combine(buildDir, "link"),
            Path.Combine(root, "logs"),
            Path.Combine(buildDir, "content-readers"),
            Path.Combine(buildDir, "save-serialization"));
    }
}

/// <summary>Everything resolved before executing the canonical stage pipeline.</summary>
internal sealed class BuildExecutionPlan
{
    public required BuildLayout Layout { get; init; }

    public required string Version { get; init; }

    public required string OutputDir { get; init; }

    public string? RepoRoot { get; init; }

    public string? ScriptsDir { get; init; }

    public string? GameDir { get; init; }

    public string[] ModsRoots { get; init; } = [];

    public bool ModsPresent { get; init; }

    public bool BakeUsed { get; init; }

    public string? MonogameDll { get; init; }

    public string? Smapi { get; init; }

    public string? DockerImage { get; init; }

    public string? InputsDir { get; init; }

    public string BashPath { get; init; } = "bash";

    public ContentReadersPlan ContentReaders { get; init; } = new("skipped", null, null, [], null);

    public SaveSerializationPlan SaveSerialization { get; set; } = new("skipped", null, null, [], null);

    public bool NspRequested { get; init; }

    public string? NspKeysPath { get; init; }

    public string? NspContentDir { get; init; }

    public string NspTitleId { get; init; } = NspSupport.DefaultTitleId;

    public bool NspNoContent { get; init; }

    public string? ContentRoot { get; init; }

    public string AotMode { get; init; } = "fast";

    public bool Lz4Xnb { get; init; }

    public string? Lz4XnbCategories { get; init; }

    public string? PatchContentRootMode { get; set; }

    public List<BuildError> Errors { get; } = [];

    public List<string> Warnings { get; } = [];

    public List<OrchestratedStage> Stages { get; } = [];

    public int HighestExitCode => Errors.Count == 0 ? 0 : Errors.Max(static error => error.ExitCode);
}

/// <summary>
/// Executes the canonical <c>scripts/stage_*.sh</c> pipeline for <c>stardewmapi-nx build</c>:
/// prepare (when missing or --fresh) → patch → bake (mods) → aot → link → package.
/// </summary>
internal static class BuildOrchestrator
{
    public const string DefaultDockerImage = "stardewmapi-nx-toolchain:20260219-rel3-sdk-net10";

    public const string BakedModsAssembly = "/BakedMods.dll";

    public const string DefaultGameAssembly = "/Stardew Valley.dll";

    public const string LauncherLogPath = "sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-%Y%m%d-%H%M%S.log";

    private const string GeneratedContentReadersFileName = "ContentReaders.dll";

    private const string GeneratedSaveSerializationFileName = "SaveSerialization.dll";

    private const int TailLineCount = 40;

    private static readonly string[] StageNames = ["prepare", "patch", "bake", "aot", "link", "package"];

    /// <summary>Hook variables forwarded to <c>stage_link.sh</c> (and through Docker with <c>-e</c>).</summary>
    private static readonly string[] LinkHookVariables =
    [
        "DEFAULT_ASSEMBLY",
        "LAUNCHER_LOG",
        "EXTRA_SOURCES",
        "EXTRA_CFLAGS",
        "EXTRA_LDFLAGS",
        "EXTRA_LIBS",
        "MGRUNTIME_LIB_DIR",
        "MGRUNTIME_INCLUDE_DIR",
        "VULKAN_LIB_DIR",
        "VULKAN_HEADERS_DIR",
    ];

    /// <summary>Environment variables forwarded into the toolchain container.</summary>
    private static readonly string[] DockerForwardedVariables =
    [
        "AOT_FLAGS",
        "AOT_ALLOW_COMPILE_FAILURES",
        "AOT_BCL_PATCH",
        "AOT_LLVM",
        "AOT_LLVM_DIR",
        "MONO_INLINELIMIT",
        "AOT_TRAMPOLINES",
        "AOT_TRAMPOLINE_OPTIONS",
        "AOT_ASSEMBLIES",
        "AOT_EXCLUDE",
        "AOT_EXTRA_DIRS",
        "AOT_EXTRA_LIBRARY_TRIM",
        "AOT_DEDUP",
        "MONO_NX_SDK",
        "MONO_NX_CONFIG",
        "MONO_NX_TFM",
        "STARDEWMAPI_NX_JOBS",
        "STARDEWMAPI_NX_PINVOKE_STUBS",
        "STARDEWMAPI_NX_ALLOW_OUT_IN_REPO",
        "STARDEWMAPI_NX_ALLOW_WORKDIR_IN_REPO",
        "STARDEWMAPI_NX_ALLOW_MISSING_ICU",
        "STARDEWMAPI_NX_ALLOW_CONTENT_ROOT_MISMATCH",
        "CALL26_ALLOW_OVER",
        "CALL26_ALLOW_UNMEASURED",
        .. LinkHookVariables,
    ];

    /// <summary>Environment variables whose values are host paths and must be translated or dropped for Docker.</summary>
    private static readonly HashSet<string> DockerPathVariables = new(StringComparer.Ordinal)
    {
        "AOT_EXTRA_DIRS",
        "AOT_LLVM_DIR",
        "MONO_NX_SDK",
        "EXTRA_SOURCES",
        "MGRUNTIME_LIB_DIR",
        "MGRUNTIME_INCLUDE_DIR",
        "VULKAN_LIB_DIR",
        "VULKAN_HEADERS_DIR",
    };

    /// <summary>Forwards the documented Docker-stage environment variables from the host process.</summary>
    internal static void PopulateDockerForwardedEnvironment(Dictionary<string, string> environment)
    {
        foreach (var variable in DockerForwardedVariables)
        {
            if (environment.ContainsKey(variable))
            {
                continue;
            }

            var value = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrEmpty(value))
            {
                environment[variable] = value;
            }
        }
    }

    /// <summary>Forwards and container-translates the Docker-stage environment for standalone commands.</summary>
    internal static void PopulateDockerEnvironment(Dictionary<string, string> environment, string workdir, string? inputsDir, string? repoRoot)
    {
        PopulateDockerForwardedEnvironment(environment);
        foreach (var key in environment.Keys.Where(DockerPathVariables.Contains).ToArray())
        {
            var value = environment[key];
            if (IsContainerPath(value))
            {
                continue;
            }

            var mapped = MapDockerPathVariableValue(key, value, workdir, inputsDir, repoRoot);
            if (mapped is not null)
            {
                environment[key] = mapped;
            }
            else
            {
                environment.Remove(key);
            }
        }

        environment["STARDEWMAPI_NX_WORKDIR"] = "/workdir";
    }

    internal static string ResolveContainerEngine()
    {
        var docker = Environment.GetEnvironmentVariable("DOCKER");
        if (!string.IsNullOrWhiteSpace(docker))
        {
            return docker.Trim();
        }

        var engine = Environment.GetEnvironmentVariable("STARDEWMAPI_NX_ENGINE");
        if (!string.IsNullOrWhiteSpace(engine))
        {
            return engine.Trim();
        }

        return "docker";
    }

    private static readonly string[] PatcherBuildConfigurations = ["Release", "Debug"];

    public static BuildExecutionPlan CreatePlan(CommandOptions options, CommandPaths paths, BuildPlanDto plan, bool validate)
    {
        var layout = BuildLayout.Resolve(plan.Workdir);
        var repoRoot = paths.RepositoryRoot ?? plan.RepoRoot;
        var scriptsOption = CommandSupport.ResolveOptionalPath(options.ScriptsDir);
        var scriptsDir = scriptsOption ?? (repoRoot is null ? null : Path.Combine(repoRoot, "scripts"));
        var version = string.IsNullOrWhiteSpace(options.Version) ? CliInfo.Version : options.Version.Trim();
        var gameDir = RepoRootOrNull(plan.GamePath);
        var modsRoots = paths.ModsRoots.ToArray();
        var modsPresent = HasMods(modsRoots);
        var bakeUsed = modsPresent && !options.NoBake;
        var dockerImage = string.IsNullOrWhiteSpace(options.DockerImage) ? DefaultDockerImage : options.DockerImage.Trim();
        var inputsDir = CommandSupport.ResolveOptionalPath(options.InputsDir);
        if (inputsDir is null && repoRoot is not null)
        {
            // Release bundle: link inputs ship inside the payload at <repoRoot>/inputs.
            var bundledInputs = Path.Combine(repoRoot, "inputs");
            if (Directory.Exists(bundledInputs))
            {
                inputsDir = bundledInputs;
            }
        }

        var bashPath = ResolveBash();
        var monogameDll = ResolveMonogameDll(options, repoRoot);
        var contentReaders = new ContentReadersPlan("skipped", null, null, [], null);

        var nspRequested = options.Nsp;
        string[] stageNames = nspRequested ? [.. StageNames, "nsp"] : StageNames;

        var tools = ResolveTools(options, repoRoot);
        var smapi = ResolveSmapi(options, repoRoot);

        var stages = new List<OrchestratedStage>(stageNames.Length);
        var prepareJsonPath = Path.Combine(layout.PrepareDir, "prepare.json");
        var preparePresent = File.Exists(prepareJsonPath);
        var prepareSkip = preparePresent && !options.Fresh ? "prepare stage already present (use --fresh to rerun)" : null;
        var bakeSkip = !modsPresent ? "no mods supplied" : options.NoBake ? "disabled by --no-bake" : null;

        var planErrors = new List<BuildError>();
        var warnings = new List<string>();

        void AddError(string code, string message, int exitCode) => planErrors.Add(new BuildError(code, message, exitCode));

        // Reject an output directory inside the repository before any expensive stage runs (same
        // guard stage_package.sh/stage_nsp.sh apply) unless explicitly allowed.
        if (validate && repoRoot is not null && NspSupport.TryIsInsideRepo(Path.GetFullPath(plan.OutputDir), repoRoot) &&
            !string.Equals(Environment.GetEnvironmentVariable("STARDEWMAPI_NX_ALLOW_OUT_IN_REPO"), "1", StringComparison.Ordinal))
        {
            AddError(
                "OUTPUT_DIR_IN_REPO",
                $"Output directory is inside the repository ({Path.GetFullPath(plan.OutputDir)}); choose --output outside the repo (for example <workdir>/dist) or set STARDEWMAPI_NX_ALLOW_OUT_IN_REPO=1 intentionally.",
                1);
        }

        if (validate && modsRoots.Length > 1)
        {
            AddError(
                "MULTIPLE_MODS_ROOTS",
                $"Multiple --mods-dir/--mods roots were supplied ({string.Join(", ", modsRoots)}). Only one mods root can be staged; merge them into one folder or pass a single --mods-dir.",
                1);
        }

        if (validate)
        {
            foreach (var root in modsRoots)
            {
                if (!Directory.Exists(root))
                {
                    AddError("MODS_ROOT_NOT_FOUND", $"Mods directory not found: {root}", 1);
                }
            }
        }

        // A reused prepare stage is only safe when its recorded inputs still match this invocation.
        if (validate && prepareSkip is not null)
        {
            var mismatch = CheckPrepareFreshness(prepareJsonPath, gameDir, modsRoots, plan.OverlayDir, repoRoot);
            if (mismatch is not null)
            {
                AddError(
                    "PREPARE_INPUTS_CHANGED",
                    $"The existing prepare stage does not match the current inputs ({mismatch}); rerun with --fresh to rebuild the prepare stage.",
                    1);
            }
        }

        if (validate && string.IsNullOrWhiteSpace(options.Version) == false && !IsSafeVersionString(version))
        {
            AddError("VERSION_INVALID", $"Version '{version}' contains unsupported characters; use ASCII letters, digits and . _ + - only.", 1);
        }

        if (validate && !string.IsNullOrWhiteSpace(options.Title) && !IsSafeMetadataString(options.Title.Trim()))
        {
            AddError("TITLE_INVALID", "Title must not contain control characters, quotes, backslashes, '$' or backticks.", 1);
        }

        // ContentReaders: explicit DLL, generated via the ContentReaders CLI, or disabled.
        var explicitContentReaders = ResolveOptionalFile(options.ContentReadersDll, "STARDEWMAPI_NX_CONTENT_READERS");
        if (options.NoContentReaders)
        {
            contentReaders = new ContentReadersPlan("skipped", null, "disabled by --no-content-readers", [], null);
        }
        else if (explicitContentReaders is not null)
        {
            if (validate && !File.Exists(explicitContentReaders))
            {
                AddError(
                    "CONTENT_READERS_NOT_FOUND",
                    $"ContentReaders.dll not found at '{explicitContentReaders}' (from --content-readers/STARDEWMAPI_NX_CONTENT_READERS).",
                    3);
            }

            contentReaders = new ContentReadersPlan("explicit", explicitContentReaders, null, [], null);
        }
        else
        {
            var cli = tools.ContentReadersCli;
            if (gameDir is null)
            {
                if (prepareSkip is not null)
                {
                    contentReaders = new ContentReadersPlan("skipped", null, "prepare stage already present; pass --game-dir to regenerate ContentReaders.dll", [], null);
                    warnings.Add("ContentReaders generation needs --game-dir; keeping the prepare stage's existing assemblies instead.");
                }
                else if (validate)
                {
                    AddError(
                        "GAME_DIR_REQUIRED",
                        "ContentReaders generation requires --game-dir <dir>; pass --no-content-readers to skip it.",
                        1);
                }
            }
            else if (monogameDll is null)
            {
                if (validate)
                {
                    AddError(
                        "MONOGAME_DLL_REQUIRED",
                        "ContentReaders generation requires the compatibility MonoGame.Framework.dll (native/monogame-compat/out/MonoGame.Framework.dll); pass --monogame-dll <dll> or --no-content-readers.",
                        3);
                }
            }
            else if (validate && !cli.IsAvailable)
            {
                AddError("CONTENT_READERS_CLI_NOT_FOUND", cli.MissingMessage(), 3);
            }
            else
            {
                var outputDll = Path.Combine(layout.ContentReadersDir, GeneratedContentReadersFileName);
                var command = cli.Path is null
                    ? []
                    : BuildContentReadersCommand(bashPath, cli.Path, gameDir, monogameDll, layout.ContentReadersDir);
                contentReaders = new ContentReadersPlan("generated", outputDll, null, command, null);
            }
        }

        var contentReadersPath = contentReaders.Mode == "skipped" ? null : contentReaders.Path;

        // SaveSerialization.dll (--json-saves): explicit DLL, generated via the SaveSerialization CLI, or disabled.
        var saveSerialization = new SaveSerializationPlan("skipped", null, null, [], null);
        var explicitSaveSerialization = ResolveOptionalFile(options.SaveSerializationDll, "STARDEWMAPI_NX_SAVE_SERIALIZATION");
        var jsonSavesRequested = options.JsonSaves || explicitSaveSerialization is not null;
        if (!jsonSavesRequested)
        {
            saveSerialization = new SaveSerializationPlan("skipped", null, "not requested (pass --json-saves)", [], null);
        }
        else if (explicitSaveSerialization is not null)
        {
            if (validate && !File.Exists(explicitSaveSerialization))
            {
                AddError(
                    "SAVE_SERIALIZATION_NOT_FOUND",
                    $"SaveSerialization.dll not found at '{explicitSaveSerialization}' (from --save-serialization/STARDEWMAPI_NX_SAVE_SERIALIZATION).",
                    3);
            }

            saveSerialization = new SaveSerializationPlan("explicit", explicitSaveSerialization, null, [], null);
        }
        else
        {
            var saveJsonCli = tools.SaveJsonCli;
            var (saveGameAssembly, saveModsDir) = ResolveSaveSerializationInputs(layout, gameDir, modsRoots, prepareWillRun: prepareSkip is null);
            if (saveGameAssembly is null)
            {
                if (validate)
                {
                    AddError(
                        "GAME_DIR_REQUIRED",
                        "JSON save serializer generation (--json-saves) requires --game-dir <dir> or an existing prepare stage (prepare/game/managed/Stardew Valley.dll); pass --game-dir, --save-serialization <dll>, or drop --json-saves.",
                        1);
                }
            }
            else if (validate && !saveJsonCli.IsAvailable)
            {
                AddError("SAVE_JSON_CLI_NOT_FOUND", saveJsonCli.MissingMessage(), 3);
            }
            else
            {
                var outputDll = Path.Combine(layout.SaveSerializationDir, GeneratedSaveSerializationFileName);
                var command = saveJsonCli.Path is null
                    ? []
                    : BuildSaveSerializationCommand(bashPath, saveJsonCli.Path, saveGameAssembly, saveModsDir, layout.SaveSerializationDir);
                saveSerialization = new SaveSerializationPlan(
                    "generated",
                    outputDll,
                    null,
                    command,
                    null,
                    saveGameAssembly,
                    saveModsDir is null ? [] : [saveModsDir]);
            }
        }

        var saveSerializationPath = saveSerialization.Mode == "skipped" ? null : saveSerialization.Path;

        // Stage arguments, environment and per-stage tool preflight.
        var prepareArgs = new List<string>();
        if (gameDir is not null)
        {
            prepareArgs.AddRange(["--game-dir", gameDir]);
        }
        else if (validate && prepareSkip is null)
        {
            AddError(
                "GAME_DIR_REQUIRED",
                "build requires --game-dir <dir> (or --game/--path) to run scripts/stage_prepare.sh when the workdir has no prepare.json yet.",
                1);
        }

        if (modsRoots.Length > 0)
        {
            prepareArgs.AddRange(["--mods-dir", modsRoots[0]]);
        }

        if (plan.OverlayDir is not null)
        {
            prepareArgs.AddRange(["--overlay", plan.OverlayDir]);
        }

        if (plan.AllowMissingOverlay)
        {
            prepareArgs.Add("--allow-missing-overlay");
        }

        prepareArgs.AddRange(["--workdir", layout.Workdir, "--version", version]);
        if (options.Fresh)
        {
            prepareArgs.Add("--clean");
        }

        var patchArgs = new List<string> { "--workdir", layout.Workdir, "--clean" };
        var contentRoot = NspSupport.ResolveContentRoot(options, nspRequested);
        if (contentRoot is not null)
        {
            var contentRootError = NspSupport.ValidateContentRoot(contentRoot);
            if (contentRootError is not null)
            {
                if (validate)
                {
                    AddError("CONTENT_ROOT_INVALID", contentRootError, 1);
                }
                else
                {
                    warnings.Add($"[CONTENT_ROOT_INVALID] {contentRootError}");
                }
            }

            patchArgs.AddRange(["--content-root", contentRoot]);
        }

        if (validate)
        {
            RequirePatchTools(tools, AddError);
        }

        if (tools.GamePatcherDll.IsAvailable)
        {
            patchArgs.AddRange(["--gamepatcher-dll", tools.GamePatcherDll.Path!]);
        }

        if (tools.PatcherDll.IsAvailable)
        {
            patchArgs.AddRange(["--patcher-dll", tools.PatcherDll.Path!]);
        }

        if (tools.NativeStubsDll.IsAvailable)
        {
            patchArgs.AddRange(["--nativestubs-dll", tools.NativeStubsDll.Path!]);
        }

        if (smapi.Path is not null)
        {
            // stage_patch.sh probes the SMAPI build directory for transpiler/host resolution; an
            // explicit --smapi-dll override must drive the patch stage too (not the default tree).
            patchArgs.AddRange(["--smapi-dir", smapi.Kind == "dir" ? smapi.Path : Path.GetDirectoryName(smapi.Path)!]);
        }

        if (monogameDll is not null)
        {
            patchArgs.AddRange(["--monogame-dll", monogameDll]);
        }

        if (options.Transpilers is not null)
        {
            patchArgs.Add(options.Transpilers == "on" ? "--transpilers" : "--no-transpilers");
        }

        if (contentReadersPath is not null)
        {
            patchArgs.AddRange(["--content-readers", contentReadersPath]);
        }

        if (saveSerializationPath is not null)
        {
            patchArgs.AddRange(["--json-saves", "--save-serialization", saveSerializationPath]);
        }

        // Switch builds always route text entry through the libnx system keyboard:
        // without the opt-in switch-osk pass Game1.showTextEntry keeps showing the
        // desktop-style in-game TextEntryMenu instead of the Switch OSK.
        patchArgs.Add("--switch-osk");
        // Performance diagnostics (fps-profile prints fps-profile/fps-profile-max lines to the
        // launcher log and save-timing marks save/load phases) are on by default for direct CLI
        // builds; GUI builds pass --no-perf-logging unless the user enables "Performance logging",
        // and --perf-logging forces them back on. They bloat hardware logs substantially.
        if (!options.NoPerfLogging)
        {
            patchArgs.Add("--fps-profile");
            patchArgs.Add("--save-timing");
        }

        if (monogameDll is null)
        {
            warnings.Add(
                "MonoGame.Framework.dll compatibility build not found at native/monogame-compat/out/MonoGame.Framework.dll; stage_patch.sh keeps the desktop MonoGame unless --monogame-dll is passed.");
        }

        var bakeArgs = new List<string> { "--workdir", layout.Workdir, "--clean" };
        var smapiPath = smapi.Path;
        if (bakeSkip is null && validate)
        {
            if (!tools.BakingDll.IsAvailable)
            {
                AddError("BAKING_CLI_NOT_FOUND", tools.BakingDll.MissingMessage(), 3);
            }

            if (!tools.PatcherDll.IsAvailable)
            {
                AddError("PATCHER_CLI_NOT_FOUND", tools.PatcherDll.MissingMessage(), 3);
            }

            if (smapi.Error is not null)
            {
                AddError("SMAPI_NOT_FOUND", smapi.Error, 3);
            }
        }

        if (smapiPath is not null)
        {
            if (smapi.Kind == "dll")
            {
                bakeArgs.AddRange(["--smapi-dll", smapiPath]);
            }
            else
            {
                bakeArgs.AddRange(["--smapi-dir", smapiPath]);
            }
        }
        else if (bakeSkip is null && smapi.Error is not null)
        {
            warnings.Add(smapi.Error);
        }

        if (monogameDll is not null)
        {
            bakeArgs.AddRange(["--monogame-dll", monogameDll]);
        }

        if (options.BuildHarmony)
        {
            bakeArgs.Add("--build-harmony");
        }

        if (options.Transpilers is not null)
        {
            bakeArgs.Add(options.Transpilers == "on" ? "--transpilers" : "--no-transpilers");
        }

        if (bakeUsed && !options.FullAotInputs)
        {
            bakeArgs.Add("--minimal-aot-inputs");
        }

        var aotUsesDocker = ShouldUseDocker(options, "aot", repoRoot, scriptsDir);
        if (validate && aotUsesDocker && tools.GamePatcherDll.IsAvailable &&
            ResolveAotGamePatcherPath(tools.GamePatcherDll.Path!, useDocker: true, repoRoot) is null)
        {
            warnings.Add("The explicit --gamepatcher-dll is outside the repository and cannot be mounted into the Docker AOT stage; stage_aot.sh will fall back to its built-in repository candidate.");
        }

        var aotArgs = new List<string>
        {
            "--workdir",
            layout.Workdir,
            "--game-dir",
            Path.Combine(layout.PatchDir, "game", "managed"),
        };
        if (tools.GamePatcherDll.IsAvailable)
        {
            var aotGamePatcher = ResolveAotGamePatcherPath(tools.GamePatcherDll.Path!, aotUsesDocker, repoRoot);
            if (aotGamePatcher is not null)
            {
                aotArgs.AddRange(["--gamepatcher-dll", aotGamePatcher]);
            }
        }

        if (bakeUsed)
        {
            aotArgs.AddRange(["--extra-assemblies-dir", Path.Combine(layout.BakeDir, "aot-inputs")]);
            aotArgs.Add("--extra-library-trim");
        }

        if (string.Equals(options.AotMode, "optimized", StringComparison.Ordinal))
        {
            // Optimized profile = LLVM AOT + Mono generic-instance dedup (stage_aot.sh flags; stage_link.sh
            // detects the LLVM aot-manifest and links the sidecar objects without extra arguments).
            aotArgs.Add("--llvm");
            aotArgs.Add("--aot-dedup");
        }

        var linkTitleIdRaw = string.IsNullOrWhiteSpace(options.TitleId) ? NspSupport.DefaultTitleId : options.TitleId.Trim();
        var linkTitleId = linkTitleIdRaw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? linkTitleIdRaw[2..] : linkTitleIdRaw;
        linkTitleId = linkTitleId.ToLowerInvariant();
        if (!NspSupport.IsValidTitleId(linkTitleId))
        {
            linkTitleId = NspSupport.DefaultTitleId;
        }

        var linkArgs = new List<string> { "--workdir", layout.Workdir, "--version", version, "--title-id", linkTitleId };
        var packageArgs = new List<string>
        {
            "--workdir",
            layout.Workdir,
            "--nro",
            Path.Combine(layout.LinkDir, "StardewMAPI-nx.nro"),
            "--out-dir",
            Path.GetFullPath(plan.OutputDir),
            "--version",
            version,
        };

        if (bakeUsed)
        {
            packageArgs.AddRange(["--bake-dir", layout.BakeDir]);
            packageArgs.AddRange(["--mods-dir", Path.Combine(layout.PrepareDir, "mods")]);
        }
        else
        {
            // Never let a stale build/bake from an earlier build flip this package into baked mode.
            packageArgs.Add("--no-bake");
        }

        foreach (var userContentDir in options.UserContentDirs)
        {
            packageArgs.AddRange(["--user-content", Path.GetFullPath(userContentDir)]);
        }

        // Opt-in offline XNB LZX->LZ4 transcode of the staged Content (default off; stage_package.sh --lz4-xnb).
        if (options.Lz4Xnb)
        {
            packageArgs.Add("--lz4-xnb");
            if (!string.IsNullOrWhiteSpace(options.Lz4XnbCategories))
            {
                packageArgs.AddRange(["--lz4-xnb-categories", options.Lz4XnbCategories.Trim()]);
            }
        }

        if (inputsDir is not null && validate && !Directory.Exists(inputsDir))
        {
            AddError("INPUTS_DIR_NOT_FOUND", $"Link inputs directory not found: {inputsDir}", 1);
        }

        NspStageBuild? nspBuild = null;
        if (nspRequested)
        {
            nspBuild = NspSupport.BuildStage(
                options,
                layout.Workdir,
                Path.GetFullPath(plan.OutputDir),
                version,
                repoRoot,
                Path.Combine(layout.PrepareDir, "game", "Content"),
                ShouldUseDocker(options, "nsp", repoRoot, scriptsDir),
                validate,
                AddError,
                warnings.Add,
                contentWillBePrepared: prepareSkip is null);
        }

        // Content-root verification: NSP builds embed Content at romfs:/Content and need the
        // GamePatcher nsp-content-root pass (patch.json contentRoot.mode == "romfs").
        if (nspRequested && nspBuild is { NoContent: false })
        {
            if (contentRoot is null)
            {
                warnings.Add(
                    "[NSP_CONTENT_ROOT_DISABLED] The NSP embeds Content at romfs:/Content but --no-content-root disables stage_patch.sh --content-root; unless the linked ELF already carries the GamePatcher nsp-content-root pass the game will still read Content from SD (/switch/StardewMAPI-nx/Content).");
            }
            else if (!string.Equals(NspSupport.ContentRootMode(contentRoot), "romfs", StringComparison.Ordinal))
            {
                warnings.Add(
                    $"[NSP_CONTENT_ROOT_CUSTOM] --content-root '{contentRoot}' is not under romfs:; stage_patch.sh records contentRoot.mode 'custom' and stage_nsp.sh expects 'romfs' when Content is embedded at romfs:/Content.");
            }
        }

        foreach (var name in stageNames)
        {
            var order = Array.IndexOf(stageNames, name) + 1;
            var canonical = $"scripts/stage_{name}.sh";
            var scriptPath = scriptsDir is null ? canonical : Path.Combine(scriptsDir, $"stage_{name}.sh");
            var skip = name switch
            {
                "prepare" => prepareSkip,
                "bake" => bakeSkip,
                _ => null,
            };

            var useDocker = ShouldUseDocker(options, name, repoRoot, scriptsDir);
            IReadOnlyList<string> arguments = name switch
            {
                "prepare" => prepareArgs,
                "patch" => patchArgs,
                "bake" => bakeArgs,
                "aot" => aotArgs,
                "link" => linkArgs,
                "package" => packageArgs,
                "nsp" => nspBuild?.Arguments ?? [],
                _ => [],
            };

            var environment = new Dictionary<string, string>(StringComparer.Ordinal);
            if (name == "link")
            {
                PopulateLinkEnvironment(environment, bakeUsed, inputsDir, useDocker);
            }
            else if (useDocker)
            {
                // Every Docker-wrapped stage (aot/link/package/nsp) receives the allow/override and
                // path hook variables documented by the stage scripts.
                PopulateDockerForwardedEnvironment(environment);
            }

            if (useDocker)
            {
                foreach (var pathVariable in new[] { "STARDEWMAPI_NX_BUILD_DIR", "STARDEWMAPI_NX_TOOLCHAIN_DIR" })
                {
                    var value = Environment.GetEnvironmentVariable(pathVariable);
                    if (!string.IsNullOrEmpty(value))
                    {
                        environment[pathVariable] = value;
                    }
                }

                // Translate (or drop with a warning) host-only path hooks so the container never
                // receives unmapped Windows/macOS paths it cannot resolve.
                foreach (var key in environment.Keys.Where(DockerPathVariables.Contains).ToArray())
                {
                    var value = environment[key];
                    if (value.StartsWith("/workdir", StringComparison.Ordinal) ||
                        value.StartsWith("/inputs", StringComparison.Ordinal) ||
                        value.StartsWith("/repo", StringComparison.Ordinal))
                    {
                        // Already a container-side path mapped by PopulateLinkEnvironment.
                        continue;
                    }

                    var mapped = MapDockerPathVariableValue(key, value, layout.Workdir, inputsDir, repoRoot);
                    if (mapped is not null)
                    {
                        environment[key] = mapped;
                    }
                    else
                    {
                        environment.Remove(key);
                        if (validate)
                        {
                            warnings.Add($"Environment variable {key}={value} is a host path that is not mounted in the toolchain container; pass --inputs-dir/--extra-assemblies-dir instead.");
                        }
                    }
                }

                foreach (var pathVariable in new[] { "STARDEWMAPI_NX_BUILD_DIR", "STARDEWMAPI_NX_TOOLCHAIN_DIR" })
                {
                    if (!environment.TryGetValue(pathVariable, out var value))
                    {
                        continue;
                    }

                    var mapped = MapHostPathToContainer(value, layout.Workdir, inputsDir, repoRoot);
                    if (mapped is not null)
                    {
                        environment[pathVariable] = mapped;
                    }
                    else
                    {
                        environment.Remove(pathVariable);
                        if (validate)
                        {
                            warnings.Add($"{pathVariable}={value} is outside the work directory and is not available inside the toolchain container; Docker-wrapped stages will use <workdir>/build.");
                        }
                    }
                }

                environment["STARDEWMAPI_NX_WORKDIR"] = "/workdir";
            }

            var stage = new OrchestratedStage(name, order, canonical, scriptPath, arguments, environment, useDocker, skip)
            {
                DockerContainerName = useDocker ? $"stardewmapi-{name}-{Guid.NewGuid():N}" : null,
            };
            if (name == "nsp" && nspBuild is not null)
            {
                stage = stage with { DockerMounts = nspBuild.Mounts };
            }

            stages.Add(stage);
        }

        if (validate)
        {
            // Docker-wrapped stages only see /workdir; a build dir outside it would make the
            // container arguments unmappable.
            var buildDirEnv = Environment.GetEnvironmentVariable("STARDEWMAPI_NX_BUILD_DIR");
            if (!string.IsNullOrWhiteSpace(buildDirEnv) &&
                stages.Any(static stage => stage.UseDocker && stage.SkipReason is null) &&
                !PathsEqual(Path.GetFullPath(buildDirEnv.Trim()), layout.Workdir) &&
                !IsUnder(Path.GetFullPath(buildDirEnv.Trim()), layout.Workdir))
            {
                AddError(
                    "DOCKER_BUILD_DIR_OUTSIDE_WORKDIR",
                    $"STARDEWMAPI_NX_BUILD_DIR={buildDirEnv} is outside the work directory ({layout.Workdir}); Docker-wrapped stages only mount the work directory at /workdir. Move STARDEWMAPI_NX_BUILD_DIR under the workdir or pass --no-docker.",
                    1);
            }

            ValidateScripts(stages, repoRoot, scriptsDir, AddError);
            if (stages.Any(static stage => stage.UseDocker && stage.SkipReason is null))
            {
                if (repoRoot is null)
                {
                    AddError(
                        "DOCKER_REPO_REQUIRED",
                        "Docker-wrapped stages (aot/link/nsp) need the repository root to mount /repo; set STARDEWMAPI_NX_ROOT or run from inside the checkout.",
                        3);
                }
                else if (scriptsDir is not null && !PathsEqual(scriptsDir, Path.Combine(repoRoot, "scripts")))
                {
                    AddError(
                        "DOCKER_SCRIPTS_UNSUPPORTED",
                        "Docker-wrapped stages (aot/link/nsp) always run /repo/scripts/stage_*.sh; --scripts-dir is only supported with --no-docker.",
                        3);
                }
            }
        }
        else
        {
            foreach (var stage in stages.Where(static stage => stage.SkipReason is null))
            {
                if (!File.Exists(stage.ScriptPath))
                {
                    warnings.Add($"Stage script not found (dry run): {stage.ScriptPath}");
                }
            }
        }

        var result = new BuildExecutionPlan
        {
            Layout = layout,
            Version = version,
            OutputDir = Path.GetFullPath(plan.OutputDir),
            RepoRoot = repoRoot,
            ScriptsDir = scriptsDir,
            GameDir = gameDir,
            ModsRoots = modsRoots,
            ModsPresent = modsPresent,
            BakeUsed = bakeUsed,
            MonogameDll = monogameDll,
            Smapi = smapiPath,
            DockerImage = dockerImage,
            InputsDir = inputsDir,
            BashPath = bashPath,
            ContentReaders = contentReaders,
            SaveSerialization = saveSerialization,
            NspRequested = nspRequested,
            NspKeysPath = nspBuild?.KeysPath,
            NspContentDir = nspBuild is { NoContent: false } ? nspBuild.ContentDir : null,
            NspTitleId = nspBuild?.TitleId ?? NspSupport.DefaultTitleId,
            NspNoContent = nspBuild?.NoContent ?? false,
            ContentRoot = contentRoot,
            AotMode = options.AotMode,
            Lz4Xnb = options.Lz4Xnb,
            Lz4XnbCategories = string.IsNullOrWhiteSpace(options.Lz4XnbCategories) ? null : options.Lz4XnbCategories.Trim(),
        };
        result.Stages.AddRange(stages);
        result.Errors.AddRange(planErrors);
        result.Warnings.AddRange(warnings);
        return result;
    }

    /// <summary>Creates the dry-run manifest (planned commands, no preflight failures).</summary>
    public static BuildManifestDto CreateDryRunManifest(CommandOptions options, CommandPaths paths, BuildPlanDto plan)
    {
        var state = CreatePlan(options, paths, plan, validate: false);
        return ToManifest(state, plan, success: plan.Success, dryRun: true, stages: state.Stages.Select(static stage => ToStageDto(stage, status: stage.SkipReason is null ? "planned" : "skipped")).ToArray(), contentReaders: ToContentReadersDto(state.ContentReaders, null), artifacts: []);
    }

    /// <summary>Runs the planned stages, writing per-stage logs and <c>build-manifest.json</c>.</summary>
    public static async Task<(BuildManifestDto Manifest, int ExitCode)> ExecuteAsync(
        CommandOptions options,
        CommandPaths paths,
        BuildPlanDto plan,
        ConsoleUi ui,
        CancellationToken ct)
    {
        var state = CreatePlan(options, paths, plan, validate: true);
        var outputDir = state.OutputDir;
        var quiet = options.Json;
        var overallStart = DateTimeOffset.UtcNow;
        var overallStopwatch = Stopwatch.StartNew();

        if (plan.Errors.Length > 0 || state.Errors.Count > 0)
        {
            var allErrors = new List<string>();
            foreach (var planError in plan.Errors)
            {
                allErrors.Add($"[{planError.Code}] {planError.Message}");
            }

            foreach (var error in state.Errors)
            {
                allErrors.Add($"[{error.Code}] {error.Message}");
                ui.Error(error.Message);
            }

            var exitCode = plan.Errors.Length > 0 ? 1 : state.HighestExitCode;
            var abortedStages = state.Stages.Select(static stage => ToStageDto(stage, status: "skipped", skipReason: stage.SkipReason ?? "not run: preflight failed")).ToArray();
            var aborted = ToManifest(state, plan, success: false, dryRun: false, stages: abortedStages, contentReaders: ToContentReadersDto(state.ContentReaders, null), artifacts: []) with
            {
                Errors = [.. allErrors],
                StartedAt = overallStart.ToString("O"),
                FinishedAt = DateTimeOffset.UtcNow.ToString("O"),
                DurationMs = overallStopwatch.ElapsedMilliseconds,
            };
            // Never create/mutate a rejected output directory inside the repository; other preflight
            // failures only report the aborted manifest without clearing the previous bake cache.
            var rejectedRepoOutput = state.RepoRoot is not null &&
                NspSupport.TryIsInsideRepo(Path.GetFullPath(outputDir), state.RepoRoot) &&
                !string.Equals(Environment.GetEnvironmentVariable("STARDEWMAPI_NX_ALLOW_OUT_IN_REPO"), "1", StringComparison.Ordinal);
            if (!rejectedRepoOutput)
            {
                await TryWriteManifestAsync(outputDir, aborted, ct).ConfigureAwait(false);
            }

            return (aborted, exitCode);
        }

        try
        {
            Directory.CreateDirectory(outputDir);
            Directory.CreateDirectory(state.Layout.LogsDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            var failure = ToManifest(state, plan, success: false, dryRun: false, stages: state.Stages.Select(static stage => ToStageDto(stage, status: "skipped", skipReason: "output directory could not be created")).ToArray(), contentReaders: ToContentReadersDto(state.ContentReaders, null), artifacts: []);
            var directoryErrors = new List<string>(failure.Errors) { $"[OUTPUT_DIR_ERROR] Failed to create output directory '{outputDir}': {ex.Message}" };
            return (failure with { Errors = [.. directoryErrors] }, 1);
        }

        // Invalidate stale manifests/artifacts from an earlier build in this output dir.
        try
        {
            var existingManifest = Path.Combine(outputDir, "build-manifest.json");
            if (File.Exists(existingManifest))
            {
                File.Delete(existingManifest);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        if (state.Stages.FirstOrDefault(static stage => stage.Name == "bake")?.SkipReason is not null)
        {
            // A stale build/bake from an earlier build must never turn an unbaked package/NSP into
            // a baked-mod package; clear it when this run skips bake.
            TryDeleteDirectory(state.Layout.BakeDir);
        }

        // Keep the plan JSON next to the manifest (best effort).
        await TryWriteTextAsync(Path.Combine(outputDir, "build-plan.json"), CliJson.Serialize(plan) + "\n", ct).ConfigureAwait(false);

        var stageDtos = new List<BuildStageResultDto>(state.Stages.Count);
        BuildContentReadersDto contentReadersDto = ToContentReadersDto(state.ContentReaders, null);
        var exitCodeResult = 0;
        var contentReadersRunning = false;
        try
        {

        // Optional preparatory step: generate ContentReaders.dll before the patch stage.
        if (state.ContentReaders.Mode == "generated" && state.ContentReaders.Command.Length > 0)
        {
            var logPath = Path.Combine(state.Layout.LogsDir, "content-readers.log");
            if (!quiet)
            {
                ui.Info($"ContentReaders: generating {state.ContentReaders.Path} (log: {logPath})");
            }

            contentReadersRunning = true;
            var run = await RunLoggedAsync(
                state.ContentReaders.Command,
                new Dictionary<string, string>(StringComparer.Ordinal),
                state.RepoRoot ?? state.Layout.Workdir,
                logPath,
                ct).ConfigureAwait(false);
            contentReadersRunning = false;
            if (!run.Started || run.ExitCode != 0)
            {
                var message = run.Started
                    ? $"ContentReaders generation failed with exit code {run.ExitCode} (log: {logPath})."
                    : $"Failed to start ContentReaders generation: {run.Error}";
                contentReadersDto = contentReadersDto with { Error = message, Log = logPath };
                ui.Error(message);
                if (!quiet)
                {
                    PrintTail(ui, run.Tail);
                }

                exitCodeResult = run.Started ? run.ExitCode : 3;
                stageDtos.AddRange(state.Stages.Select(static stage => ToStageDto(stage, status: "skipped", skipReason: stage.SkipReason ?? "not run: content-readers generation failed")));
                var failedManifest = ToManifest(state, plan, success: false, dryRun: false, stages: [.. stageDtos], contentReaders: contentReadersDto, artifacts: CollectArtifacts(state, plan, outputDir)) with
                {
                    Errors = [message],
                    StartedAt = overallStart.ToString("O"),
                    FinishedAt = DateTimeOffset.UtcNow.ToString("O"),
                    DurationMs = overallStopwatch.ElapsedMilliseconds,
                };
                await TryWriteManifestAsync(outputDir, failedManifest, ct).ConfigureAwait(false);
                return (failedManifest, exitCodeResult);
            }

            var generatedDll = state.ContentReaders.Path;
            if (generatedDll is null || !File.Exists(generatedDll))
            {
                var message = $"ContentReaders generation exited 0 but '{generatedDll}' was not produced (log: {logPath}).";
                contentReadersDto = contentReadersDto with { Error = message, Log = logPath };
                ui.Error(message);
                var failedManifest = ToManifest(state, plan, success: false, dryRun: false, stages: state.Stages.Select(static stage => ToStageDto(stage, status: "skipped", skipReason: stage.SkipReason ?? "not run: content-readers assembly missing")).ToArray(), contentReaders: contentReadersDto, artifacts: CollectArtifacts(state, plan, outputDir)) with
                {
                    Errors = [message],
                    StartedAt = overallStart.ToString("O"),
                    FinishedAt = DateTimeOffset.UtcNow.ToString("O"),
                    DurationMs = overallStopwatch.ElapsedMilliseconds,
                };
                await TryWriteManifestAsync(outputDir, failedManifest, ct).ConfigureAwait(false);
                return (failedManifest, 1);
            }

            contentReadersDto = contentReadersDto with
            {
                Log = logPath,
                Bytes = new FileInfo(generatedDll).Length,
                Sha256 = ComputeSha256(generatedDll),
            };
        }

        // Optional preparatory step: generate SaveSerialization.dll after the prepare stage (--json-saves).
        // Prepare stages the current game/mod set into build/prepare/{game/managed,mods}; generating after
        // prepare guarantees the generated serializer contains only types from the same mod set that bake
        // and AOT compile next. Running it before prepare could reuse stale prepared mods from an earlier
        // build in the same workdir and leave generated writers for mods absent from AOT inputs (runtime
        // ExecutionEngineException on save in AOT-only mode).
        async Task<BuildManifestDto?> GenerateSaveSerializationAsync(int prepareOrder)
        {
            var saveSerializationLog = Path.Combine(state.Layout.LogsDir, "save-serialization.log");
            if (!quiet)
            {
                ui.Info($"SaveSerialization: generating {state.SaveSerialization.Path} (log: {saveSerializationLog})");
            }

            var run = await RunLoggedAsync(
                state.SaveSerialization.Command,
                new Dictionary<string, string>(StringComparer.Ordinal),
                state.RepoRoot ?? state.Layout.Workdir,
                saveSerializationLog,
                ct).ConfigureAwait(false);

            string? error = null;
            var failureExitCode = 1;
            if (!run.Started || run.ExitCode != 0)
            {
                error = run.Started
                    ? $"SaveSerialization generation failed with exit code {run.ExitCode} (log: {saveSerializationLog})."
                    : $"Failed to start SaveSerialization generation: {run.Error}";
                failureExitCode = run.Started ? (run.ExitCode == 0 ? 1 : run.ExitCode) : 3;
            }
            else
            {
                var generatedSaveDll = state.SaveSerialization.Path;
                if (generatedSaveDll is null || !File.Exists(generatedSaveDll))
                {
                    error = $"SaveSerialization generation exited 0 but '{generatedSaveDll}' was not produced (log: {saveSerializationLog}).";
                }
                else
                {
                    state.SaveSerialization = state.SaveSerialization with
                    {
                        Log = saveSerializationLog,
                        Bytes = new FileInfo(generatedSaveDll).Length,
                        Sha256 = ComputeSha256(generatedSaveDll),
                    };
                }
            }

            if (error is null)
            {
                return null;
            }

            state.SaveSerialization = state.SaveSerialization with { Error = error, Log = saveSerializationLog };
            ui.Error(error);
            if (!quiet)
            {
                PrintTail(ui, run.Tail);
            }

            exitCodeResult = failureExitCode;
            stageDtos.AddRange(state.Stages.Where(remaining => remaining.Order > prepareOrder).Select(static stage =>
                ToStageDto(stage, status: "skipped", skipReason: stage.SkipReason ?? "not run: save-serialization generation failed")));
            var failedManifest = ToManifest(state, plan, success: false, dryRun: false, stages: [.. stageDtos], contentReaders: contentReadersDto, artifacts: CollectArtifacts(state, plan, outputDir)) with
            {
                Errors = [error],
                StartedAt = overallStart.ToString("O"),
                FinishedAt = DateTimeOffset.UtcNow.ToString("O"),
                DurationMs = overallStopwatch.ElapsedMilliseconds,
            };
            await TryWriteManifestAsync(outputDir, failedManifest, ct).ConfigureAwait(false);
            return failedManifest;
        }

        var workingDirectory = state.RepoRoot is not null && Directory.Exists(state.RepoRoot)
            ? state.RepoRoot
            : Environment.CurrentDirectory;

        foreach (var stage in state.Stages)
        {
            ct.ThrowIfCancellationRequested();
            if (stage.SkipReason is not null)
            {
                stageDtos.Add(ToStageDto(stage, status: "skipped"));
                if (stage.Name == "prepare" && state.SaveSerialization.Mode == "generated" && state.SaveSerialization.Command.Length > 0)
                {
                    var failed = await GenerateSaveSerializationAsync(stage.Order).ConfigureAwait(false);
                    if (failed is not null)
                    {
                        return (failed, exitCodeResult);
                    }
                }

                continue;
            }

            var logPath = Path.Combine(state.Layout.LogsDir, $"{stage.Name}.log");
            var argv = BuildCommandLine(state, stage);
            if (!quiet)
            {
                ui.Info($"stage '{stage.Name}': {FormatCommand(argv)}");
            }

            var run = await RunLoggedAsync(argv, stage.Environment, workingDirectory, logPath, ct).ConfigureAwait(false);
            if (!run.Started || run.TimedOut || run.ExitCode != 0)
            {
                var message = run.Started
                    ? $"stage '{stage.Name}' failed with exit code {run.ExitCode} (log: {logPath})."
                    : $"stage '{stage.Name}' could not be started: {run.Error}";
                var failedDto = ToStageDto(stage, status: "failed") with
                {
                    Log = logPath,
                    DurationMs = run.DurationMs,
                    ExitCode = run.Started ? run.ExitCode : null,
                    StartedAt = run.StartedAt,
                    FinishedAt = run.FinishedAt,
                    Error = message,
                    Tail = run.Tail,
                };
                stageDtos.Add(failedDto);
                exitCodeResult = run.Started ? (run.ExitCode == 0 ? 1 : run.ExitCode) : 3;
                ui.Error(message);
                if (!quiet)
                {
                    PrintTail(ui, run.Tail);
                }

                foreach (var remaining in state.Stages.Where(remaining => remaining.Order > stage.Order))
                {
                    stageDtos.Add(ToStageDto(remaining, status: "skipped", skipReason: remaining.SkipReason ?? $"not run: stage '{stage.Name}' failed"));
                }

                break;
            }

            stageDtos.Add(ToStageDto(stage, status: "completed") with
            {
                Log = logPath,
                DurationMs = run.DurationMs,
                ExitCode = run.ExitCode,
                StartedAt = run.StartedAt,
                FinishedAt = run.FinishedAt,
            });

            if (stage.Name == "prepare" && state.SaveSerialization.Mode == "generated" && state.SaveSerialization.Command.Length > 0)
            {
                var failed = await GenerateSaveSerializationAsync(stage.Order).ConfigureAwait(false);
                if (failed is not null)
                {
                    return (failed, exitCodeResult);
                }
            }
        }
        }
        catch (OperationCanceledException)
        {
            if (contentReadersRunning && contentReadersDto.Error is null)
            {
                contentReadersDto = contentReadersDto with
                {
                    Error = "Build cancelled during ContentReaders generation.",
                    Log = Path.Combine(state.Layout.LogsDir, "content-readers.log"),
                };
            }

            foreach (var remaining in state.Stages.Where(remaining => !stageDtos.Any(dto => dto.Order == remaining.Order)))
            {
                stageDtos.Add(ToStageDto(remaining, status: "skipped", skipReason: "cancelled"));
            }

            var cancelledManifest = ToManifest(state, plan, success: false, dryRun: false, stages: [.. stageDtos], contentReaders: contentReadersDto, artifacts: CollectArtifacts(state, plan, outputDir, stageDtos)) with
            {
                Errors = ["Build cancelled."],
                StartedAt = overallStart.ToString("O"),
                FinishedAt = DateTimeOffset.UtcNow.ToString("O"),
                DurationMs = overallStopwatch.ElapsedMilliseconds,
            };
            await TryWriteManifestAsync(outputDir, cancelledManifest, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        // Any stage after the loop that never got a record (cancellation-free normal path) is already handled.
        var extraErrors = new List<string>();
        var nspStageCompleted = stageDtos.Any(static stage => stage.Name == "nsp" && stage.Status == "completed");
        if (exitCodeResult == 0 && state.NspRequested && nspStageCompleted)
        {
            var safeVersion = NspSupport.SafeVersion(state.Version);
            var nspPath = NspSupport.FindNspFile(outputDir, state.Version);
            if (nspPath is null)
            {
                var expectedNsp = Path.Combine(outputDir, $"StardewMAPI-nx-{safeVersion}.nsp");
                var message = $"NSP stage completed but '{expectedNsp}' was not produced.";
                extraErrors.Add($"[NSP_NOT_PRODUCED] {message}");
                ui.Error(message);
                exitCodeResult = 1;
            }
        }

        if (state.NspRequested && nspStageCompleted)
        {
            var patchCheck = NspSupport.CheckPatchContentRoot(state.Layout.PatchDir);
            state.PatchContentRootMode = patchCheck.Info.Mode;
            if (!state.NspNoContent &&
                patchCheck.Code is not null &&
                !state.Warnings.Any(static warning => warning.Contains("NSP_CONTENT_ROOT_", StringComparison.Ordinal)))
            {
                var warning = $"[{patchCheck.Code}] {patchCheck.Message}";
                state.Warnings.Add(warning);
                if (!quiet)
                {
                    ui.Warning(warning);
                }
            }
        }

        var success = exitCodeResult == 0;
        var artifacts = CollectArtifacts(state, plan, outputDir, stageDtos);
        var manifest = ToManifest(state, plan, success, dryRun: false, stages: [.. stageDtos], contentReaders: contentReadersDto, artifacts: artifacts) with
        {
            Errors = extraErrors.ToArray(),
            StartedAt = overallStart.ToString("O"),
            FinishedAt = DateTimeOffset.UtcNow.ToString("O"),
            DurationMs = overallStopwatch.ElapsedMilliseconds,
        };
        await TryWriteManifestAsync(outputDir, manifest, ct).ConfigureAwait(false);
        return (manifest, exitCodeResult);
    }

    private static void RequirePatchTools((ToolRef GamePatcherDll, ToolRef PatcherDll, ToolRef NativeStubsDll, ToolRef BakingDll, ToolRef ContentReadersCli, ToolRef SaveJsonCli) tools, Action<string, string, int> addError)
    {
        if (!tools.GamePatcherDll.IsAvailable)
        {
            addError("GAMEPATCHER_CLI_NOT_FOUND", tools.GamePatcherDll.MissingMessage(), 3);
        }

        if (!tools.PatcherDll.IsAvailable)
        {
            addError("PATCHER_CLI_NOT_FOUND", tools.PatcherDll.MissingMessage(), 3);
        }

        if (!tools.NativeStubsDll.IsAvailable)
        {
            addError("NATIVESTUBS_CLI_NOT_FOUND", tools.NativeStubsDll.MissingMessage(), 3);
        }
    }

    private static void ValidateScripts(List<OrchestratedStage> stages, string? repoRoot, string? scriptsDir, Action<string, string, int> addError)
    {
        if (scriptsDir is null)
        {
            addError(
                "SCRIPTS_DIR_NOT_FOUND",
                "Repository scripts directory was not found. Set STARDEWMAPI_NX_ROOT to the StardewMAPI-nx checkout or pass --scripts-dir <dir>.",
                3);
            return;
        }

        foreach (var stage in stages)
        {
            if (stage.SkipReason is not null)
            {
                continue;
            }

            if (!File.Exists(stage.ScriptPath))
            {
                addError(
                    "STAGE_SCRIPT_NOT_FOUND",
                    $"Canonical stage script not found: {stage.ScriptPath} (looking in {scriptsDir}; repository root: {repoRoot ?? "<unknown>"}).",
                    3);
            }
        }
    }

    private static (ToolRef GamePatcherDll, ToolRef PatcherDll, ToolRef NativeStubsDll, ToolRef BakingDll, ToolRef ContentReadersCli, ToolRef SaveJsonCli) ResolveTools(CommandOptions options, string? repoRoot)
    {
        const string gamePatcherHint = "Build it with: dotnet build src/StardewMAPI.Nx.GamePatcher/Cli/StardewMAPI.Nx.GamePatcher.Cli.csproj -c Release (or dotnet build StardewMAPI-nx.sln -c Release).";
        const string patcherHint = "Build it with: dotnet build src/StardewMAPI.Nx.Patcher/Cli/StardewMAPI.Nx.Patcher.Cli.csproj -c Release (or dotnet build StardewMAPI-nx.sln -c Release).";
        const string nativeStubsHint = "Build it with: dotnet build src/StardewMAPI.Nx.NativeStubs/Cli/StardewMAPI.Nx.NativeStubs.Cli.csproj -c Release (or dotnet build StardewMAPI-nx.sln -c Release).";
        const string bakingHint = "Build it with: dotnet build src/StardewMAPI.Nx.Baking/Cli/StardewMAPI.Nx.Baking.Cli.csproj -c Release (or dotnet build StardewMAPI-nx.sln -c Release).";
        const string contentReadersHint = "Build it with: dotnet build src/StardewMAPI.Nx.ContentReaders/Cli/StardewMAPI.Nx.ContentReaders.Cli.csproj -c Release (or dotnet build StardewMAPI-nx.sln -c Release).";
        const string saveJsonHint = "Build it with: dotnet build src/StardewMAPI.Nx.SaveSerialization/Cli/stardewmapi-nx-save-json.csproj -c Release (or dotnet build StardewMAPI-nx.sln -c Release).";

        var gamePatcher = ResolveTool(
            options.GamePatcherDll,
            "--gamepatcher-dll",
            "STARDEWMAPI_NX_GAMEPATCHER_DLL",
            FindBuiltCli(repoRoot, "src/StardewMAPI.Nx.GamePatcher/Cli/bin", "StardewMAPI.Nx.GamePatcher.Cli.dll"),
            "StardewMAPI.Nx.GamePatcher.Cli.dll",
            gamePatcherHint);
        var patcher = ResolveTool(
            options.PatcherDll,
            "--patcher-dll",
            "STARDEWMAPI_NX_PATCHER_DLL",
            StageScripts.FindPatcherDll(repoRoot),
            "StardewMAPI.Nx.Patcher.Cli.dll",
            patcherHint);
        var nativeStubs = ResolveTool(
            options.NativeStubsDll,
            "--nativestubs-dll",
            "STARDEWMAPI_NX_NATIVESTUBS_DLL",
            FindBuiltCli(repoRoot, "src/StardewMAPI.Nx.NativeStubs/Cli/bin", "stardewmapi-nx-native-stubs.dll"),
            "stardewmapi-nx-native-stubs.dll",
            nativeStubsHint);
        var baking = ResolveTool(
            options.BakingDll,
            "--baking-dll",
            "STARDEWMAPI_NX_BAKING_DLL",
            FindBuiltCli(repoRoot, "src/StardewMAPI.Nx.Baking/Cli/bin", "stardewmapi-nx-baking.dll"),
            "stardewmapi-nx-baking.dll",
            bakingHint);
        var contentReadersCli = ResolveTool(
            options.ContentReadersCli,
            "--content-readers-cli",
            "STARDEWMAPI_NX_CONTENT_READERS_CLI",
            FindBuiltCli(repoRoot, "src/StardewMAPI.Nx.ContentReaders/Cli/bin", "stardewmapi-nx-content-readers.dll"),
            "stardewmapi-nx-content-readers CLI",
            contentReadersHint);
        var saveJsonCli = ResolveTool(
            options.SaveJsonCli,
            "--save-json-cli",
            "STARDEWMAPI_NX_SAVE_JSON_CLI",
            FindBuiltCli(repoRoot, "src/StardewMAPI.Nx.SaveSerialization/Cli/bin", "stardewmapi-nx-save-json.dll"),
            "stardewmapi-nx-save-json CLI",
            saveJsonHint);
        return (gamePatcher, patcher, nativeStubs, baking, contentReadersCli, saveJsonCli);
    }

    private static ToolRef ResolveTool(string? optionValue, string optionName, string envName, string? discovered, string displayName, string hint)
    {
        if (!string.IsNullOrWhiteSpace(optionValue))
        {
            return new ToolRef(RepoLocator.TryGetFullPath(optionValue) ?? optionValue.Trim(), optionName, displayName, hint);
        }

        var environmentValue = Environment.GetEnvironmentVariable(envName);
        if (!string.IsNullOrWhiteSpace(environmentValue))
        {
            return new ToolRef(RepoLocator.TryGetFullPath(environmentValue) ?? environmentValue.Trim(), $"env {envName}", displayName, hint);
        }

        return new ToolRef(discovered, "built CLIs", displayName, hint);
    }

    private static bool TryMapHostPath(string value, string workdir, string? inputsDir, string? repoRoot, out string mapped)
    {
        mapped = string.Empty;
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathRooted(value))
        {
            return false;
        }

        foreach (var (root, target) in new[]
                 {
                     (workdir, "/workdir"),
                     (inputsDir, "/inputs"),
                     (repoRoot, "/repo"),
                 })
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            try
            {
                if (PathsEqual(value, root))
                {
                    mapped = target;
                    return true;
                }

                if (IsUnder(value, root))
                {
                    mapped = target.TrimEnd('/') + "/" + Path.GetRelativePath(root, value).Replace('\\', '/');
                    return true;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }

        return false;
    }

    private static bool IsContainerPath(string value) =>
        value.StartsWith("/workdir", StringComparison.Ordinal) ||
        value.StartsWith("/inputs", StringComparison.Ordinal) ||
        value.StartsWith("/repo", StringComparison.Ordinal);

    private static string? MapDockerPathVariableValue(string key, string value, string workdir, string? inputsDir, string? repoRoot)
    {
        if (key is "AOT_EXTRA_DIRS" or "EXTRA_SOURCES")
        {
            var isList = key == "AOT_EXTRA_DIRS";
            var parts = isList
                ? value.Split(',', StringSplitOptions.None)
                : value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (var index = 0; index < parts.Length; index++)
            {
                var part = parts[index].Trim();
                if (part.Length == 0)
                {
                    parts[index] = part;
                    continue;
                }

                if (IsContainerPath(part) || !Path.IsPathRooted(part))
                {
                    parts[index] = part;
                    continue;
                }

                var mapped = MapHostPathToContainer(part, workdir, inputsDir, repoRoot);
                if (mapped is null)
                {
                    return null;
                }

                parts[index] = mapped;
            }

            return isList ? string.Join(',', parts) : string.Join(' ', parts);
        }

        if (IsContainerPath(value) || !Path.IsPathRooted(value))
        {
            return value;
        }

        return MapHostPathToContainer(value, workdir, inputsDir, repoRoot);
    }

    private static string? MapHostPathToContainer(string value, string workdir, string? inputsDir, string? repoRoot) =>
        TryMapHostPath(value, workdir, inputsDir, repoRoot, out var mapped) ? mapped : null;

    internal static bool IsSafeVersionString(string value) =>
        value.Length > 0 && value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '+' or '-');

    internal static bool IsSafeMetadataString(string value) =>
        value.All(static c => !char.IsControl(c) && c is not ('$' or '`' or '"' or '\\'));

    private static string? EffectiveOverlayDir(string? overlayDir, string? repoRoot)
    {
        string? candidate = overlayDir;
        if (string.IsNullOrWhiteSpace(candidate))
        {
            var env = Environment.GetEnvironmentVariable("STARDEWMAPI_NX_OVERLAY_DIR");
            if (!string.IsNullOrWhiteSpace(env))
            {
                candidate = RepoLocator.TryGetFullPath(env.Trim()) ?? env.Trim();
            }
            else if (!string.IsNullOrWhiteSpace(repoRoot))
            {
                candidate = Path.Combine(repoRoot, "assets", "switch");
            }
        }

        return !string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate) ? candidate : null;
    }

    private static bool IsGameTopLevelFile(string name) =>
        name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".config", StringComparison.OrdinalIgnoreCase);

    private static string ComputeTreeFingerprint(string directory, bool topLevelOnly)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return "none";
        }

        var lines = new List<string>();
        void AddEntry(string fullPath, string relative)
        {
            try
            {
                var info = new FileInfo(fullPath);
                if (!info.Exists)
                {
                    return;
                }

                var mtime = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeSeconds();
                lines.Add($"{relative}\t{info.Length}\t{mtime}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
            }
        }

        void Walk(string current, string prefix, int depth)
        {
            if (depth > 128)
            {
                return;
            }

            string[] files;
            string[] dirs;
            try
            {
                files = Directory.GetFiles(current);
                dirs = Directory.GetDirectories(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return;
            }

            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                if (topLevelOnly && (depth > 0 || !IsGameTopLevelFile(name)))
                {
                    continue;
                }

                AddEntry(file, prefix.Length == 0 ? name : prefix + "/" + name);
            }

            if (topLevelOnly)
            {
                return;
            }

            foreach (var dir in dirs)
            {
                try
                {
                    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    continue;
                }

                var name = Path.GetFileName(dir);
                Walk(dir, prefix.Length == 0 ? name : prefix + "/" + name, depth + 1);
            }
        }

        Walk(Path.GetFullPath(directory), string.Empty, 0);
        lines.Sort(StringComparer.Ordinal);
        var builder = new StringBuilder();
        foreach (var line in lines)
        {
            builder.Append(line).Append('\n');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    private static string? CompareRecordedFingerprint(JsonElement parent, string? childProperty, string directory, bool topLevel, string label)
    {
        var block = parent;
        if (childProperty is not null)
        {
            if (!parent.TryGetProperty(childProperty, out block) || block.ValueKind != JsonValueKind.Object)
            {
                return $"prepare.json has no {label} block";
            }
        }

        var recorded = block.TryGetProperty("fingerprint", out var fingerprint) && fingerprint.ValueKind == JsonValueKind.String
            ? fingerprint.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(recorded))
        {
            return $"prepare.json has no {label} fingerprint; rerun with --fresh to refresh the prepare stage";
        }

        if (!Directory.Exists(directory))
        {
            return $"{label} directory missing: {directory}";
        }

        if (!string.Equals(recorded, ComputeTreeFingerprint(directory, topLevel), StringComparison.Ordinal))
        {
            return $"{label} contents changed in '{directory}'";
        }

        return null;
    }

    private static string? CheckPrepareFreshness(string prepareJsonPath, string? gameDir, string[] modsRoots, string? overlayDir, string? repoRoot)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllText(prepareJsonPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return $"prepare.json could not be read or parsed ({ex.Message})";
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return "prepare.json is not a JSON object";
            }

            var schema = root.TryGetProperty("schema", out var schemaElement) && schemaElement.ValueKind == JsonValueKind.String
                ? schemaElement.GetString()
                : null;
            var currentSchema = string.Equals(schema, "stardewmapi-nx.prepare/1", StringComparison.Ordinal);

            // Legacy/minimal manifests (tests, older builds) carry no source fields: keep skipping.
            var hasSourceInfo = root.TryGetProperty("game", out var gameBlock) && gameBlock.ValueKind == JsonValueKind.Object &&
                                gameBlock.TryGetProperty("source", out _);
            if (!hasSourceInfo)
            {
                return currentSchema ? "prepare.json is missing game.source" : null;
            }

            if (gameDir is not null && gameBlock.TryGetProperty("source", out var gameSource) &&
                gameSource.ValueKind == JsonValueKind.String &&
                !PathsEqual(gameSource.GetString()!, gameDir))
            {
                return $"game directory changed from '{gameSource.GetString()}' to '{gameDir}'";
            }

            if (currentSchema && gameDir is not null)
            {
                var gameMismatch = CompareRecordedFingerprint(gameBlock, "content", Path.Combine(gameDir, "Content"), topLevel: false, "game Content")
                    ?? CompareRecordedFingerprint(gameBlock, "assemblies", gameDir, topLevel: true, "game managed assemblies");
                if (gameMismatch is not null)
                {
                    return gameMismatch;
                }
            }

            if (!root.TryGetProperty("mods", out var modsBlock) || modsBlock.ValueKind != JsonValueKind.Object)
            {
                return currentSchema ? "prepare.json is missing the mods block" : null;
            }

            var recordedMods = modsBlock.TryGetProperty("source", out var modsSource) && modsSource.ValueKind == JsonValueKind.String
                ? modsSource.GetString()
                : null;
            var expectedMods = modsRoots.Length > 0
                ? modsRoots[0]
                : gameDir is not null && Directory.Exists(Path.Combine(gameDir, "Mods"))
                    ? Path.Combine(gameDir, "Mods")
                    : null;
            // Omitting both --game-dir and --mods-dir reuses the recorded prepare as-is.
            var reuseAsIs = modsRoots.Length == 0 && gameDir is null;
            if (!reuseAsIs)
            {
                if (!string.IsNullOrWhiteSpace(recordedMods) && expectedMods is not null && !PathsEqual(recordedMods!, expectedMods))
                {
                    return $"mods directory changed from '{recordedMods}' to '{expectedMods}'";
                }

                if (string.IsNullOrWhiteSpace(recordedMods) && expectedMods is not null)
                {
                    return $"mods were added ({expectedMods}) since prepare ran without mods";
                }

                if (!string.IsNullOrWhiteSpace(recordedMods) && expectedMods is null)
                {
                    return $"mods were removed since prepare ran with '{recordedMods}'";
                }
            }

            var effectiveMods = expectedMods ?? (reuseAsIs ? recordedMods : null);
            if (currentSchema && !string.IsNullOrWhiteSpace(effectiveMods))
            {
                var modsMismatch = CompareRecordedFingerprint(modsBlock, null, effectiveMods!, topLevel: false, "mods");
                if (modsMismatch is not null)
                {
                    return modsMismatch;
                }
            }

            if (!root.TryGetProperty("overlay", out var overlayBlock) || overlayBlock.ValueKind != JsonValueKind.Object)
            {
                return currentSchema ? "prepare.json is missing the overlay block" : null;
            }

            var recordedOverlay = overlayBlock.TryGetProperty("source", out var overlaySource) && overlaySource.ValueKind == JsonValueKind.String
                ? overlaySource.GetString()
                : null;
            var effectiveOverlay = EffectiveOverlayDir(overlayDir, repoRoot);
            if (string.IsNullOrWhiteSpace(recordedOverlay) && effectiveOverlay is not null)
            {
                return $"overlay was added ({effectiveOverlay}) since prepare ran without an overlay";
            }

            if (!string.IsNullOrWhiteSpace(recordedOverlay) && effectiveOverlay is null)
            {
                return $"overlay was removed since prepare ran with '{recordedOverlay}'";
            }

            if (!string.IsNullOrWhiteSpace(recordedOverlay) && effectiveOverlay is not null && !PathsEqual(recordedOverlay!, effectiveOverlay))
            {
                return $"overlay changed from '{recordedOverlay}' to '{effectiveOverlay}'";
            }

            if (currentSchema && effectiveOverlay is not null)
            {
                var overlayMismatch = CompareRecordedFingerprint(overlayBlock, null, effectiveOverlay, topLevel: false, "overlay");
                if (overlayMismatch is not null)
                {
                    return overlayMismatch;
                }
            }
        }

        return null;
    }

    private static (string? Path, string Kind, string? Error) ResolveSmapi(CommandOptions options, string? repoRoot)
    {
        // CLI options override environment variables; a conflict is only an error when both
        // options (or both environment variables, with no option) are set.
        var dllOption = !string.IsNullOrWhiteSpace(options.SmapiDll)
            ? ResolveOptionalPath(options.SmapiDll, "STARDEWMAPI_NX_SMAPI_DLL")
            : null;
        var dirOption = !string.IsNullOrWhiteSpace(options.SmapiDir)
            ? ResolveOptionalPath(options.SmapiDir, "STARDEWMAPI_NX_SMAPI_DIR")
            : null;
        if (dllOption is null && dirOption is null)
        {
            dllOption = ResolveOptionalFile(null, "STARDEWMAPI_NX_SMAPI_DLL");
            dirOption = ResolveOptionalPath(null, "STARDEWMAPI_NX_SMAPI_DIR");
        }
        if (dllOption is not null && dirOption is not null)
        {
            return (null, "dll", "Pass either --smapi-dll or --smapi-dir, not both (or the matching environment variables).");
        }

        if (dllOption is not null)
        {
            return File.Exists(dllOption)
                ? (dllOption, "dll", null)
                : (null, "dll", $"No-JIT StardewModdingAPI.dll not found at '{dllOption}' (from --smapi-dll/STARDEWMAPI_NX_SMAPI_DLL).");
        }

        if (dirOption is not null)
        {
            if (!Directory.Exists(dirOption))
            {
                return (null, "dir", $"SMAPI directory not found: '{dirOption}' (from --smapi-dir/STARDEWMAPI_NX_SMAPI_DIR).");
            }

            var dll = Path.Combine(dirOption, "StardewModdingAPI.dll");
            return File.Exists(dll)
                ? (dirOption, "dir", null)
                : (null, "dir", $"No-JIT StardewModdingAPI.dll not found in '{dirOption}'.");
        }

        var defaultDir = repoRoot is null
            ? null
            : Path.Combine(repoRoot, "external", "Switch-Smapi", "upstream", "SMAPI", "src", "SMAPI", "bin", "Release");
        if (defaultDir is not null && File.Exists(Path.Combine(defaultDir, "StardewModdingAPI.dll")))
        {
            return (defaultDir, "dir", null);
        }

        return (
            null,
            "dir",
            $"No-JIT StardewModdingAPI.dll not found at '{defaultDir ?? "external/Switch-Smapi/upstream/SMAPI/src/SMAPI/bin/Release"}'. Build Switch-Smapi's SMAPI with -p:SMAPI_NO_JIT=true or pass --smapi-dll/--smapi-dir.");
    }

    private static string? ResolveMonogameDll(CommandOptions options, string? repoRoot)
    {
        var explicitPath = ResolveOptionalFile(options.MonogameDll, "STARDEWMAPI_NX_MONOGAME_DLL");
        if (explicitPath is not null)
        {
            return explicitPath;
        }

        if (repoRoot is null)
        {
            return null;
        }

        var defaultPath = Path.Combine(repoRoot, "native", "monogame-compat", "out", "MonoGame.Framework.dll");
        return File.Exists(defaultPath) ? defaultPath : null;
    }

    private static void PopulateLinkEnvironment(
        Dictionary<string, string> environment,
        bool bakeUsed,
        string? inputsDir,
        bool useDocker)
    {
        string? HostValue(string name) => Environment.GetEnvironmentVariable(name);

        void SetDefault(string name, string value)
        {
            if (!environment.ContainsKey(name) && string.IsNullOrEmpty(HostValue(name)))
            {
                environment[name] = value;
            }
        }

        // --inputs-dir paths are explicit: they take precedence over host hook variables so the
        // container (/inputs/...) and host (<inputsDir>/...) mappings stay consistent.
        void SetMapped(string name, string value)
        {
            if (!environment.ContainsKey(name))
            {
                environment[name] = value;
            }
        }

        if (bakeUsed)
        {
            // The baked catalog bootstrap must always be the entry assembly; a host DEFAULT_ASSEMBLY
            // pointing at the vanilla game would silently disable SMAPI and all baked mods.
            environment["DEFAULT_ASSEMBLY"] = BakedModsAssembly;
        }

        if (inputsDir is not null)
        {
            var prefix = useDocker ? "/inputs" : Path.GetFullPath(inputsDir);
            string Under(string relative) => prefix.TrimEnd('/') + "/" + relative;
            if (Directory.Exists(Path.Combine(inputsDir, "mgruntime")))
            {
                SetMapped("MGRUNTIME_LIB_DIR", Under("mgruntime"));
                if (Directory.Exists(Path.Combine(inputsDir, "mgruntime", "include")))
                {
                    SetMapped("MGRUNTIME_INCLUDE_DIR", Under("mgruntime/include"));
                }
            }

            if (Directory.Exists(Path.Combine(inputsDir, "turbo", "lib")))
            {
                SetMapped("VULKAN_LIB_DIR", Under("turbo/lib"));
            }

            if (Directory.Exists(Path.Combine(inputsDir, "vulkan-headers")))
            {
                SetMapped("VULKAN_HEADERS_DIR", Under("vulkan-headers"));
            }

            if (File.Exists(Path.Combine(inputsDir, "turbo", "stubs", "switch_elf_stubs.c")))
            {
                SetMapped("EXTRA_SOURCES", Under("turbo/stubs/switch_elf_stubs.c"));
            }

            SetDefault("LAUNCHER_LOG", LauncherLogPath);
            SetDefault("DEFAULT_ASSEMBLY", bakeUsed ? BakedModsAssembly : DefaultGameAssembly);
        }

        if (useDocker)
        {
            foreach (var variable in DockerForwardedVariables)
            {
                if (environment.ContainsKey(variable))
                {
                    continue;
                }

                var value = HostValue(variable);
                if (!string.IsNullOrEmpty(value))
                {
                    environment[variable] = value;
                }
            }
        }
    }

    internal static bool HasNativeLinuxToolchain()
    {
        bool DirectoryExistsEnvOrDefault(string envName, string fallback)
        {
            var env = Environment.GetEnvironmentVariable(envName);
            if (!string.IsNullOrWhiteSpace(env))
            {
                return Directory.Exists(env.Trim());
            }

            return Directory.Exists(fallback);
        }

        return DirectoryExistsEnvOrDefault("DEVKITPRO", "/opt/devkitpro") &&
               DirectoryExistsEnvOrDefault("MONO_NX_SDK", "/opt/mono-nx-sdk");
    }

    internal static bool ShouldUseDocker(CommandOptions options, string stageName, string? repoRoot, string? scriptsDir)
    {
        if (stageName is not ("aot" or "link" or "nsp"))
        {
            return false;
        }

        if (options.DockerMode == "always")
        {
            return true;
        }

        if (options.DockerMode == "never")
        {
            return false;
        }

        if (OperatingSystem.IsLinux())
        {
            // On Linux, default to Docker unless the complete native devkitPro + mono-nx SDK
            // toolchain is actually present (both halves, existing directories).
            var hasNativeToolchain = HasNativeLinuxToolchain();
            return !hasNativeToolchain && repoRoot is not null && scriptsDir is not null &&
                   PathsEqual(scriptsDir, Path.Combine(repoRoot, "scripts"));
        }

        if (repoRoot is null || scriptsDir is null)
        {
            return false;
        }

        return PathsEqual(scriptsDir, Path.Combine(repoRoot, "scripts"));
    }

    /// <summary>
    /// Translates the resolved GamePatcher CLI path for the <c>stage_aot.sh</c> arguments. Docker-wrapped
    /// AOT stages only see the repository mounted at <c>/repo</c>, so a path inside the repository becomes
    /// <c>/repo/&lt;relative&gt;</c> and a path outside it is omitted (stage_aot.sh then falls back to its default
    /// repo candidate). Non-Docker stages receive the host path unchanged.
    /// </summary>
    internal static string? ResolveAotGamePatcherPath(string path, bool useDocker, string? repoRoot)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (!useDocker)
        {
            return path;
        }

        if (string.IsNullOrWhiteSpace(repoRoot))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(path);
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repoRoot));
        var prefix = fullRoot + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!fullPath.StartsWith(prefix, comparison))
        {
            return null;
        }

        return "/repo/" + Path.GetRelativePath(fullRoot, fullPath).Replace('\\', '/');
    }

    internal static string[] BuildCommandLine(BuildExecutionPlan state, OrchestratedStage stage)
    {
        if (!stage.UseDocker)
        {
            return [state.BashPath, stage.ScriptPath, .. stage.Arguments];
        }

        var containerName = stage.DockerContainerName ?? $"stardewmapi-{stage.Name}-{Guid.NewGuid():N}";
        var argv = new List<string>
        {
            ResolveContainerEngine(),
            "run",
            "--rm",
            "--name",
            containerName,
            "--platform",
            "linux/amd64",
            "-v",
            $"{state.RepoRoot}:/repo:ro",
            "-v",
            $"{state.Layout.Workdir}:/workdir",
        };
        if (state.InputsDir is not null)
        {
            argv.AddRange(["-v", $"{state.InputsDir}:/inputs:ro"]);
        }

        foreach (var mount in stage.DockerMounts)
        {
            argv.AddRange(["-v", $"{mount.HostPath}:{mount.ContainerPath}{(mount.ReadOnly ? ":ro" : string.Empty)}"]);
        }

        foreach (var pair in stage.Environment)
        {
            argv.AddRange(["-e", $"{pair.Key}={pair.Value}"]);
        }

        argv.Add(state.DockerImage ?? DefaultDockerImage);
        argv.Add("/bin/bash");
        argv.Add($"/repo/{stage.CanonicalScript}");
        foreach (var argument in stage.Arguments)
        {
            argv.Add(TranslatePathForContainer(argument, state, stage.DockerMounts));
        }

        return [.. argv];
    }

    private static string TranslatePathForContainer(string argument, BuildExecutionPlan state, IReadOnlyList<DockerMount> mounts)
    {
        if (state.Layout.Workdir is null || !Path.IsPathRooted(argument))
        {
            return argument;
        }

        var workdir = state.Layout.Workdir;
        if (PathsEqual(argument, workdir))
        {
            return "/workdir";
        }

        if (IsUnder(argument, workdir))
        {
            var relative = Path.GetRelativePath(workdir, argument).Replace('\\', '/');
            return "/workdir/" + relative;
        }

        if (state.InputsDir is not null)
        {
            if (PathsEqual(argument, state.InputsDir))
            {
                return "/inputs";
            }

            if (IsUnder(argument, state.InputsDir))
            {
                var relative = Path.GetRelativePath(state.InputsDir, argument).Replace('\\', '/');
                return "/inputs/" + relative;
            }
        }

        foreach (var mount in mounts)
        {
            if (IsUnder(argument, mount.HostPath))
            {
                var relative = Path.GetRelativePath(mount.HostPath, argument).Replace('\\', '/');
                return mount.ContainerPath.TrimEnd('/') + "/" + relative;
            }

            if (PathsEqual(argument, mount.HostPath))
            {
                return mount.ContainerPath;
            }
        }

        if (state.RepoRoot is not null)
        {
            if (PathsEqual(argument, state.RepoRoot))
            {
                return "/repo";
            }

            if (IsUnder(argument, state.RepoRoot))
            {
                var relative = Path.GetRelativePath(state.RepoRoot, argument).Replace('\\', '/');
                return "/repo/" + relative;
            }
        }

        return argument;
    }

    private static BuildSaveSerializationDto ToSaveSerializationDto(SaveSerializationPlan plan, string? error)
    {
        string? sha256 = plan.Sha256;
        long? bytes = plan.Bytes;
        if (sha256 is null && plan.Mode != "skipped" && !string.IsNullOrWhiteSpace(plan.Path) && File.Exists(plan.Path))
        {
            try
            {
                bytes = new FileInfo(plan.Path).Length;
                sha256 = ComputeSha256(plan.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Hashing is best effort; the manifest still records the path.
            }
        }

        return new BuildSaveSerializationDto
        {
            Mode = plan.Mode,
            Path = plan.Mode == "skipped" ? null : plan.Path,
            SkipReason = plan.SkipReason,
            Sha256 = sha256,
            Bytes = bytes,
            Command = plan.Command,
            Log = plan.Log,
            Error = error ?? plan.Error,
            GameAssembly = plan.GameAssembly,
            ModsDirs = plan.ModsDirs ?? [],
        };
    }

    private static BuildContentReadersDto ToContentReadersDto(ContentReadersPlan plan, string? error)
    {
        string? sha256 = null;
        long? bytes = null;
        if (plan.Mode != "skipped" && !string.IsNullOrWhiteSpace(plan.Path) && File.Exists(plan.Path))
        {
            try
            {
                bytes = new FileInfo(plan.Path).Length;
                sha256 = ComputeSha256(plan.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Hashing is best effort; the manifest still records the path.
            }
        }

        return new BuildContentReadersDto
        {
            Mode = plan.Mode,
            Path = plan.Mode == "skipped" ? null : plan.Path,
            SkipReason = plan.SkipReason,
            Sha256 = sha256,
            Bytes = bytes,
            Command = plan.Command,
            Error = error ?? plan.Error,
        };
    }

    private static BuildStageResultDto ToStageDto(
        OrchestratedStage stage,
        string status,
        string? skipReason = null) =>
        new()
        {
            Name = stage.Name,
            Order = stage.Order,
            Status = status,
            SkipReason = skipReason ?? stage.SkipReason,
            Script = stage.CanonicalScript,
            ScriptPath = stage.ScriptPath,
            Arguments = [.. stage.Arguments],
            Command = [],
            Docker = stage.UseDocker,
            Environment = new Dictionary<string, string>(stage.Environment, StringComparer.Ordinal),
        };

    private static BuildManifestDto ToManifest(
        BuildExecutionPlan state,
        BuildPlanDto plan,
        bool success,
        bool dryRun,
        BuildStageResultDto[] stages,
        BuildContentReadersDto contentReaders,
        IReadOnlyList<BuildArtifactDto> artifacts,
        BuildSaveSerializationDto? saveSerialization = null)
    {
        // Fill command lines now that the plan state is complete.
        var filledStages = new BuildStageResultDto[stages.Length];
        for (var index = 0; index < stages.Length; index++)
        {
            var dto = stages[index];
            var stage = state.Stages.FirstOrDefault(candidate => candidate.Order == dto.Order);
            filledStages[index] = stage is null || dto.Status == "skipped"
                ? dto
                : dto with { Command = BuildCommandLine(state, stage) };
        }

        var warnings = new List<string>();
        foreach (var warning in plan.Warnings)
        {
            warnings.Add($"[{warning.Code}] {warning.Message}");
        }

        warnings.AddRange(state.Warnings);

        BuildNspDto? nsp = null;
        if (state.NspRequested)
        {
            var nspStage = filledStages.FirstOrDefault(static stage => stage.Name == "nsp");
            var nspArtifact = artifacts.FirstOrDefault(static artifact => artifact.Name == "nsp");
            var nspManifestArtifact = artifacts.FirstOrDefault(static artifact => artifact.Name == "nsp-manifest");
            nsp = new BuildNspDto
            {
                Requested = true,
                Status = nspStage?.Status,
                TitleId = state.NspTitleId,
                NoContent = state.NspNoContent,
                ContentRoot = state.ContentRoot,
                PatchContentRootMode = state.PatchContentRootMode,
                NspPath = nspArtifact?.Path,
                Bytes = nspArtifact?.Bytes,
                Sha256 = nspArtifact?.Sha256,
                ManifestPath = nspManifestArtifact?.Path,
            };
        }

        return new BuildManifestDto
        {
            Schema = "stardewmapi-nx.build/1",
            Generator = CliInfo.Name,
            GeneratorVersion = CliInfo.Version,
            Command = "build",
            Success = success,
            DryRun = dryRun,
            Version = state.Version,
            Workdir = state.Layout.Workdir,
            OutputDir = state.OutputDir,
            RepoRoot = state.RepoRoot,
            GameDir = state.GameDir,
            ModsRoots = [.. state.ModsRoots],
            ModsPresent = state.ModsPresent,
            Bake = state.BakeUsed,
            MonogameDll = state.MonogameDll,
            Smapi = state.Smapi,
            DockerImage = state.Stages.Any(static stage => stage.UseDocker && stage.SkipReason is null) ? state.DockerImage : null,
            ContentRoot = state.ContentRoot,
            AotMode = state.AotMode,
            Lz4Xnb = state.Lz4Xnb,
            Lz4XnbCategories = state.Lz4XnbCategories,
            Warnings = [.. warnings],
            Errors = [],
            ContentReaders = contentReaders,
            SaveSerialization = saveSerialization ?? ToSaveSerializationDto(state.SaveSerialization, null),
            Nsp = nsp,
            Stages = filledStages,
            Artifacts = [.. artifacts],
        };
    }

    private static List<BuildArtifactDto> CollectArtifacts(BuildExecutionPlan state, BuildPlanDto plan, string outputDir, IReadOnlyList<BuildStageResultDto>? stages = null)
    {
        _ = plan;
        var completedStages = new HashSet<string>(
            (stages ?? []).Where(static stage => stage.Status == "completed").Select(static stage => stage.Name),
            StringComparer.OrdinalIgnoreCase);
        bool StageCompleted(string stage) => stages is not null && completedStages.Contains(stage);

        var candidates = new List<(string Name, string Path, string? Stage)>
        {
            ("content-readers", state.ContentReaders.Path ?? string.Empty, null),
            ("prepare-manifest", Path.Combine(state.Layout.PrepareDir, "prepare.json"), "prepare"),
            ("patch-manifest", Path.Combine(state.Layout.PatchDir, "patch.json"), "patch"),
            ("game-patch-report", Path.Combine(state.Layout.PatchDir, "game-patch-report.json"), "patch"),
            ("bake-manifest", Path.Combine(state.Layout.BakeDir, "bake.json"), "bake"),
            ("aot-manifest", Path.Combine(state.Layout.AotDir, "aot-manifest.json"), "aot"),
            ("link-manifest", Path.Combine(state.Layout.LinkDir, "link-manifest.json"), "link"),
            ("nro", Path.Combine(state.Layout.LinkDir, "StardewMAPI-nx.nro"), "link"),
            ("package-manifest", Path.Combine(outputDir, "package-manifest.json"), "package"),
            ("sdcard-nro", Path.Combine(outputDir, "sdcard", "switch", "StardewMAPI-nx.nro"), "package"),
            ("sdcard-version", Path.Combine(outputDir, "sdcard", "switch", "StardewMAPI-nx", "version.json"), "package"),
        };
        var safeVersion = NspSupport.SafeVersion(state.Version);
        candidates.Add(("nsp", NspSupport.FindNspFile(outputDir, state.Version) ?? Path.Combine(outputDir, $"StardewMAPI-nx-{safeVersion}.nsp"), "nsp"));
        candidates.Add(("nsp-manifest", Path.Combine(outputDir, "nsp-manifest.json"), "nsp"));

        var artifacts = new List<BuildArtifactDto>();
        foreach (var (name, path, stage) in candidates)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                continue;
            }

            if (stages is not null && stage is not null && !StageCompleted(stage))
            {
                continue;
            }

            if (stages is null && stage is not null)
            {
                // Early failure before any stage ran: don't report leftovers from a previous build.
                continue;
            }

            try
            {
                var info = new FileInfo(path);
                artifacts.Add(new BuildArtifactDto
                {
                    Name = name,
                    Path = Path.GetFullPath(path),
                    Bytes = info.Length,
                    Sha256 = ComputeSha256(path),
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Artifact hashing is best effort; the manifest still records the stages.
            }
        }

        return artifacts;
    }

    internal static async Task WriteCancelledBuildManifestAsync(string outputDir, string workdir, string version)
    {
        var now = DateTimeOffset.UtcNow.ToString("O");
        var manifest = new BuildManifestDto
        {
            Success = false,
            DryRun = false,
            Version = version,
            Workdir = workdir,
            OutputDir = Path.GetFullPath(outputDir),
            Errors = ["Build cancelled."],
            StartedAt = now,
            FinishedAt = now,
        };
        await TryWriteTextAsync(Path.Combine(outputDir, "build-manifest.json"), CliJson.Serialize(manifest) + "\n", CancellationToken.None).ConfigureAwait(false);
    }

    private static async Task TryWriteManifestAsync(string outputDir, BuildManifestDto manifest, CancellationToken ct)
    {
        try
        {
            Directory.CreateDirectory(outputDir);
            await TryWriteTextAsync(Path.Combine(outputDir, "build-manifest.json"), CliJson.Serialize(manifest) + "\n", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Best effort; the exit code still reflects the stage outcome.
        }
    }

    private static async Task TryWriteTextAsync(string path, string content, CancellationToken ct)
    {
        string? temp = null;
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Write to a unique sibling temp file and rename so a reader never sees truncated JSON.
            temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllTextAsync(temp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
            temp = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Best effort; manifest/stage records still surface the failure.
        }
        finally
        {
            if (temp is not null)
            {
                try
                {
                    if (File.Exists(temp))
                    {
                        File.Delete(temp);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal static string ComputeSha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexStringLower(hash);
    }

    private static string[] BuildContentReadersCommand(string bashPath, string cli, string gameDir, string monogameDll, string outputDir)
    {
        string[] generate = ["generate", "--game-dir", gameDir, "--monogame-dll", monogameDll, "--output", outputDir, "--compile"];
        if (cli.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            return [ResolveDotNet(), cli, .. generate];
        }

        if (cli.EndsWith(".sh", StringComparison.OrdinalIgnoreCase))
        {
            return [bashPath, cli, .. generate];
        }

        return [cli, .. generate];
    }

    private static string[] BuildSaveSerializationCommand(string bashPath, string cli, string gameAssembly, string? modsDir, string outputDir)
    {
        var generate = new List<string>
        {
            "generate",
            "--game",
            gameAssembly,
            "--ref-dir",
            Path.GetDirectoryName(gameAssembly) ?? ".",
            "--out",
            outputDir,
            "--tfm",
            "net9.0",
        };
        if (!string.IsNullOrWhiteSpace(modsDir))
        {
            generate.AddRange(["--mods-dir", modsDir]);
        }

        if (cli.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            return [ResolveDotNet(), cli, .. generate];
        }

        if (cli.EndsWith(".sh", StringComparison.OrdinalIgnoreCase))
        {
            return [bashPath, cli, .. generate];
        }

        return [cli, .. generate];
    }

    internal static string ResolveDotNet()
    {
        var dotnet = Environment.GetEnvironmentVariable("STARDEWMAPI_NX_DOTNET");
        if (string.IsNullOrWhiteSpace(dotnet))
        {
            dotnet = Environment.GetEnvironmentVariable("DOTNET");
        }

        return string.IsNullOrWhiteSpace(dotnet) ? "dotnet" : dotnet.Trim();
    }

    private static (string? GameAssembly, string? ModsDir) ResolveSaveSerializationInputs(BuildLayout layout, string? gameDir, string[] modsRoots, bool prepareWillRun)
    {
        string preparedGame = Path.Combine(layout.PrepareDir, "game", "managed", "Stardew Valley.dll");
        string preparedMods = Path.Combine(layout.PrepareDir, "mods");

        if (prepareWillRun)
        {
            // stage_prepare refreshes prepare/game/managed and prepare/mods from the current inputs
            // before SaveSerialization generation runs. Use the deterministic prepared paths so a
            // previous build's prepared mods (or game assembly) in the same workdir are never scanned.
            string? gameAssembly = null;
            if (!string.IsNullOrWhiteSpace(gameDir))
            {
                string candidate = Path.Combine(gameDir, "Stardew Valley.dll");
                if (File.Exists(candidate))
                {
                    gameAssembly = candidate;
                }
            }

            bool modsRequested = modsRoots.Any(root => !string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
                || (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(Path.Combine(gameDir, "Mods")));
            return (gameAssembly, modsRequested ? preparedMods : null);
        }

        string? existingGame = File.Exists(preparedGame) ? preparedGame : null;
        if (existingGame is null && !string.IsNullOrWhiteSpace(gameDir))
        {
            string candidate = Path.Combine(gameDir, "Stardew Valley.dll");
            if (File.Exists(candidate))
            {
                existingGame = candidate;
            }
        }

        string? existingMods = null;
        if (Directory.Exists(preparedMods) && Directory.EnumerateFiles(preparedMods, "manifest.json", SearchOption.AllDirectories).Any())
        {
            existingMods = preparedMods;
        }

        return (existingGame, existingMods);
    }

    /// <summary>
    /// Resolves the bash executable used for host stages. On Windows a bare "bash" resolves to the
    /// WSL launcher in System32 through CreateProcess search order, so PATH entries (Git Bash,
    /// MSYS2) are resolved explicitly and the known Git for Windows locations are used as fallback.
    /// </summary>
    public static string ResolveBash()
    {
        var configured = Environment.GetEnvironmentVariable("STARDEWMAPI_NX_BASH");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return RepoLocator.TryGetFullPath(configured) ?? configured.Trim();
        }

        if (!OperatingSystem.IsWindows())
        {
            return "bash";
        }

        // Git for Windows bash is the supported host shell (MSYS path translation /c/... -> C:/...);
        // prefer it before PATH, which often contains MSYS2/Cygwin bash (e.g. DevKitPro msys2)
        // whose path mapping breaks the stage scripts.
        var gitProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var gitLocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var gitCandidate in new[]
                 {
                     Path.Combine(gitProgramFiles, "Git", "bin", "bash.exe"),
                     Path.Combine(gitProgramFiles, "Git", "usr", "bin", "bash.exe"),
                     Path.Combine(gitLocalAppData, "Programs", "Git", "bin", "bash.exe"),
                     Path.Combine(gitLocalAppData, "Programs", "Git", "usr", "bin", "bash.exe"),
                 })
        {
            if (!string.IsNullOrWhiteSpace(gitCandidate) && File.Exists(gitCandidate))
            {
                return gitCandidate;
            }
        }

        var pathVariable = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var entry in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var directory = entry.Trim('"');
            if (directory.Length == 0)
            {
                continue;
            }

            try
            {
                if (directory.Contains("System32", StringComparison.OrdinalIgnoreCase) ||
                    directory.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase) ||
                    directory.Contains("msys2", StringComparison.OrdinalIgnoreCase) ||
                    directory.Contains("devkitpro", StringComparison.OrdinalIgnoreCase) ||
                    directory.Contains("cygwin", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var candidate = Path.Combine(directory, "bash.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                continue;
            }
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var candidate in new[]
                 {
                     Path.Combine(programFiles, "Git", "bin", "bash.exe"),
                     Path.Combine(programFiles, "Git", "usr", "bin", "bash.exe"),
                     Path.Combine(localAppData, "Programs", "Git", "bin", "bash.exe"),
                     Path.Combine(localAppData, "Programs", "Git", "usr", "bin", "bash.exe"),
                 })
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                return candidate;
            }
        }

        return "bash";
    }

    internal static string? FindBuiltCli(string? repositoryRoot, string relativeBinDir, string dllName)
    {
        if (string.IsNullOrWhiteSpace(repositoryRoot))
        {
            return null;
        }

        var binDir = Path.Combine(repositoryRoot, relativeBinDir.Replace('/', Path.DirectorySeparatorChar));
        foreach (var configuration in PatcherBuildConfigurations)
        {
            var configurationDir = Path.Combine(binDir, configuration);
            if (!Directory.Exists(configurationDir))
            {
                continue;
            }

            string? best = null;
            var bestWriteTime = DateTime.MinValue;
            IEnumerable<string> targetDirectories;
            try
            {
                targetDirectories = Directory.EnumerateDirectories(configurationDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var targetDirectory in targetDirectories)
            {
                var candidate = Path.Combine(targetDirectory, dllName);
                if (!File.Exists(candidate))
                {
                    continue;
                }

                DateTime writeTime;
                try
                {
                    writeTime = File.GetLastWriteTimeUtc(candidate);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                if (writeTime > bestWriteTime)
                {
                    bestWriteTime = writeTime;
                    best = candidate;
                }
            }

            if (best is not null)
            {
                return best;
            }
        }

        return null;
    }

    private static bool HasMods(IReadOnlyList<string> roots)
    {
        foreach (var root in roots)
        {
            if (DirectoryHasModManifest(root, depth: 0))
            {
                return true;
            }
        }

        return false;
    }

    // Mirrors the GUI/Core manifest-based discovery (Preflight/ModScanner.HasAnyMod): a folder is a
    // mods source only when it contains a manifest.json itself or in a nested folder, not merely
    // because it has an empty/unrelated subdirectory.
    private static bool DirectoryHasModManifest(string directory, int depth)
    {
        if (depth > 16)
        {
            return false;
        }

        try
        {
            if (!Directory.Exists(directory))
            {
                return false;
            }

            if (Directory.EnumerateFiles(directory).Any(static file => string.Equals(Path.GetFileName(file), "manifest.json", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            foreach (var subdirectory in Directory.EnumerateDirectories(directory))
            {
                try
                {
                    if ((File.GetAttributes(subdirectory) & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    continue;
                }

                if (DirectoryHasModManifest(subdirectory, depth + 1))
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ignore unreadable roots; the scanner already warned about them.
        }

        return false;
    }

    private static string? ResolveOptionalFile(string? optionValue, string envName)
    {
        var value = !string.IsNullOrWhiteSpace(optionValue) ? optionValue : Environment.GetEnvironmentVariable(envName);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return RepoLocator.TryGetFullPath(value) ?? value.Trim();
    }

    private static string? ResolveOptionalPath(string? optionValue, string envName)
    {
        var value = !string.IsNullOrWhiteSpace(optionValue) ? optionValue : Environment.GetEnvironmentVariable(envName);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return RepoLocator.TryGetFullPath(value) ?? value.Trim();
    }

    private static string? RepoRootOrNull(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : RepoLocator.TryGetFullPath(path) ?? path.Trim();

    internal static string RealPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root))
            {
                return full;
            }

            var current = root;
            var segments = full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            foreach (var segment in segments)
            {
                var next = Path.Combine(current, segment);
                try
                {
                    FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
                    if (info.Exists || Directory.Exists(next))
                    {
                        var target = info.ResolveLinkTarget(returnFinalTarget: true);
                        if (target is not null)
                        {
                            next = Path.GetFullPath(target.FullName);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                }

                current = next;
            }

            return current;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    internal static bool PathsEqual(string left, string right)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        static string Trim(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(Trim(left), Trim(right), comparison))
        {
            return true;
        }

        try
        {
            return string.Equals(Trim(RealPath(left)), Trim(RealPath(right)), comparison);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    internal static bool IsUnder(string path, string root)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var fullPath = Path.GetFullPath(path);
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(fullRoot, comparison);
    }

    /// <summary>Formats an argv array for display, quoting values that contain spaces.</summary>
    public static string FormatCommand(IReadOnlyList<string> argv)
    {
        var builder = new StringBuilder();
        foreach (var argument in argv)
        {
            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(argument.Length > 0 && argument.All(static character => !char.IsWhiteSpace(character) && character != '"' && character != '\'')
                ? argument
                : StageScripts.BashQuote(argument));
        }

        return builder.ToString();
    }

    internal static void PrintTail(ConsoleUi ui, IReadOnlyList<string> tail)
    {
        if (tail.Count == 0)
        {
            return;
        }

        ui.Line(ui.Dim($"  --- last {tail.Count} log line(s) ---"));
        foreach (var line in tail)
        {
            ui.Line($"  {line}");
        }
    }

    internal static async Task<StageRun> RunLoggedAsync(
        IReadOnlyList<string> argv,
        IReadOnlyDictionary<string, string> environment,
        string workingDirectory,
        string logPath,
        CancellationToken ct)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var stopwatch = Stopwatch.StartNew();
        var tail = new Queue<string>(TailLineCount + 1);
        var gate = new object();

        var startInfo = new ProcessStartInfo
        {
            FileName = argv[0],
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Directory.Exists(workingDirectory) ? workingDirectory : Environment.CurrentDirectory,
        };
        for (var index = 1; index < argv.Count; index++)
        {
            startInfo.ArgumentList.Add(argv[index]);
        }

        foreach (var pair in environment)
        {
            startInfo.Environment[pair.Key] = pair.Value;
        }

        StreamWriter? logWriter = null;
        try
        {
            var directory = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            logWriter = new StreamWriter(logPath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new StageRun(false, -1, false, $"could not open log file '{logPath}': {ex.Message}", [], stopwatch.ElapsedMilliseconds, startedAt.ToString("O"), DateTimeOffset.UtcNow.ToString("O"));
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                logWriter?.Dispose();
                return new StageRun(false, -1, false, $"Failed to start '{argv[0]}'.", [], stopwatch.ElapsedMilliseconds, startedAt.ToString("O"), DateTimeOffset.UtcNow.ToString("O"));
            }
        }
        catch (Win32Exception ex)
        {
            logWriter?.Dispose();
            return new StageRun(false, -1, false, ex.Message, [], stopwatch.ElapsedMilliseconds, startedAt.ToString("O"), DateTimeOffset.UtcNow.ToString("O"));
        }
        catch (InvalidOperationException ex)
        {
            logWriter?.Dispose();
            return new StageRun(false, -1, false, ex.Message, [], stopwatch.ElapsedMilliseconds, startedAt.ToString("O"), DateTimeOffset.UtcNow.ToString("O"));
        }

        var logWriteFailed = false;
        async Task PumpAsync(StreamReader reader)
        {
            try
            {
                while (true)
                {
                    var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (line is null)
                    {
                        break;
                    }

                    lock (gate)
                    {
                        if (!logWriteFailed)
                        {
                            try
                            {
                                logWriter?.WriteLine(line);
                            }
                            catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException)
                            {
                                // Never stop draining the child's pipes on a log write failure: a full
                                // pipe would block the stage forever.
                                logWriteFailed = true;
                            }
                        }

                        tail.Enqueue(line);
                        while (tail.Count > TailLineCount)
                        {
                            tail.Dequeue();
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        var stdoutTask = PumpAsync(process.StandardOutput);
        var stderrTask = PumpAsync(process.StandardError);
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
            catch (Win32Exception)
            {
            }

            // Killing the local docker/podman CLI does not stop the container it started; remove it
            // so a cancelled build stops writing into the workdir/output dir. Cleanup must not be
            // linked to the already-cancelled build token.
            await TryRemoveContainerAsync(argv, logWriter is null ? TextWriter.Null : logWriter, ct).ConfigureAwait(false);
            logWriter?.Dispose();
            throw;
        }

        await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
        logWriter?.Dispose();
        stopwatch.Stop();
        string[] tailLines;
        lock (gate)
        {
            if (logWriteFailed)
            {
                tail.Enqueue($"[log] warning: failed to write stage log '{logPath}'; continuing with stdout/stderr capture only");
                while (tail.Count > TailLineCount)
                {
                    tail.Dequeue();
                }
            }

            tailLines = [.. tail];
        }

        return new StageRun(true, process.ExitCode, false, null, tailLines, stopwatch.ElapsedMilliseconds, startedAt.ToString("O"), DateTimeOffset.UtcNow.ToString("O"));
    }

    private static async Task TryRemoveContainerAsync(IReadOnlyList<string> argv, TextWriter log, CancellationToken ct)
    {
        _ = ct; // Deliberately independent of the cancelled build token.
        if (argv.Count == 0)
        {
            return;
        }

        var nameIndex = -1;
        for (var i = 1; i + 1 < argv.Count; i++)
        {
            if (string.Equals(argv[i], "--name", StringComparison.Ordinal))
            {
                nameIndex = i + 1;
                break;
            }
        }

        if (nameIndex < 0 || nameIndex >= argv.Count || !string.Equals(argv[1], "run", StringComparison.Ordinal))
        {
            return;
        }

        var containerName = argv[nameIndex];
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = argv[0],
                UseShellExecute = false,
                RedirectStandardOutput = false,
                RedirectStandardError = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("rm");
            startInfo.ArgumentList.Add("-f");
            startInfo.ArgumentList.Add(containerName);
            using var cleanup = Process.Start(startInfo);
            if (cleanup is null)
            {
                LogContainerCleanup(log, $"[cancelled] failed to start container cleanup for {containerName}");
                return;
            }

            // Use an independent 15 s budget so cleanup runs even though the build token is cancelled.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var removed = false;
            try
            {
                await cleanup.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                removed = cleanup.ExitCode == 0;
            }
            catch (OperationCanceledException)
            {
                try
                {
                    cleanup.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                }
            }

            LogContainerCleanup(log, removed
                ? $"[cancelled] stopped container {containerName}"
                : $"[cancelled] failed to remove container {containerName} (cleanup exit code {(cleanup.HasExited ? cleanup.ExitCode.ToString() : "timeout")})");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Best effort: the container may already be gone.
            LogContainerCleanup(log, $"[cancelled] failed to remove container {containerName}: {ex.Message}");
        }
    }

    private static void LogContainerCleanup(TextWriter log, string message)
    {
        try
        {
            log.WriteLine(message);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or IOException)
        {
        }
    }

    internal sealed record StageRun(
        bool Started,
        int ExitCode,
        bool TimedOut,
        string? Error,
        string[] Tail,
        long DurationMs,
        string StartedAt,
        string FinishedAt);
}
