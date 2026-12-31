using System.Text.RegularExpressions;

namespace StardewMAPI.Nx.Gui.Core;

/// <summary>Normalized build request derived from <see cref="GuiSettings"/>.</summary>
public sealed record BuildRequest
{
    public string RepoRoot { get; init; } = string.Empty;

    public string GameDir { get; init; } = string.Empty;

    public string ModsDir { get; init; } = string.Empty;

    public string KeysFile { get; init; } = string.Empty;

    public string OutputDir { get; init; } = string.Empty;

    public string WorkDir { get; init; } = string.Empty;

    public string TitleId { get; init; } = GuiSettings.DefaultTitleId;

    public string TitleName { get; init; } = GuiSettings.DefaultTitleName;

    public string Version { get; init; } = GuiSettings.DefaultVersion;

    public string IconPath { get; init; } = GuiSettings.DefaultIconRelativePath;

    public OutputKind OutputKind { get; init; } = OutputKind.Nsp;

    public ModAotMode ModAot { get; init; } = ModAotMode.Full;

    public AotMode AotMode { get; init; } = AotMode.Fast;

    public bool GenerateContentReaders { get; init; } = true;

    public bool JsonSaves { get; init; } = true;

    /// <summary>Opt-in XNB LZX -> raw LZ4 transcode (<c>--lz4-xnb</c>); default off.</summary>
    public bool Lz4Xnb { get; init; }

    /// <summary>Opt-in stage_patch performance diagnostics (<c>--fps-profile</c> + <c>--save-timing</c>); default off (GUI passes <c>--no-perf-logging</c>).</summary>
    public bool PerformanceLogging { get; init; }

    public bool Fresh { get; init; }

    public DockerMode Docker { get; init; } = DockerMode.Auto;

    public string DockerImage { get; init; } = GuiSettings.DefaultDockerImage;

    public string InputsDir { get; init; } = string.Empty;

    public string ContentRoot { get; init; } = string.Empty;

    /// <summary>
    /// True when the selected ModsDir actually contains at least one mod (manifest.json). The GUIs set
    /// this from <see cref="ModScanner.HasAnyMod"/>; callers that do not probe keep the default so a
    /// non-empty ModsDir still emits the AOT-inputs flag.
    /// </summary>
    public bool ModsPresent { get; init; } = true;

    public static BuildRequest FromSettings(GuiSettings settings, string? resolvedRepoRoot = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var repoRoot = PathUtil.NormalizeInput(resolvedRepoRoot ?? settings.RepoRoot);
        var workDir = PathUtil.NormalizeInput(settings.WorkDir);
        return new BuildRequest
        {
            RepoRoot = repoRoot,
            GameDir = PathUtil.ResolveAgainstRoot(settings.GameDir, repoRoot),
            ModsDir = PathUtil.ResolveAgainstRoot(settings.ModsDir, repoRoot),
            KeysFile = PathUtil.ResolveAgainstRoot(settings.KeysFile, repoRoot),
            OutputDir = PathUtil.ResolveAgainstRoot(settings.OutputDir, repoRoot),
            WorkDir = workDir.Length == 0 ? GuiSettings.DefaultWorkDir() : PathUtil.ResolveAgainstRoot(workDir, repoRoot),
            TitleId = settings.TitleId.Trim(),
            TitleName = settings.TitleName.Trim(),
            Version = settings.Version.Trim(),
            IconPath = PathUtil.NormalizeInput(settings.IconPath),
            OutputKind = settings.OutputKind,
            ModAot = settings.ModAot,
            AotMode = settings.AotMode,
            GenerateContentReaders = settings.GenerateContentReaders,
            JsonSaves = settings.JsonSaves,
            Lz4Xnb = settings.Lz4Xnb,
            PerformanceLogging = settings.PerformanceLogging,
            Fresh = settings.Fresh,
            Docker = settings.Docker,
            DockerImage = settings.DockerImage.Trim(),
            InputsDir = PathUtil.ResolveAgainstRoot(settings.InputsDir, repoRoot),
            ContentRoot = settings.ContentRoot.Trim(),
        };
    }
}

/// <summary>
/// CLI arguments (starting with <c>build</c>, i.e. everything after <c>dotnet stardewmapi-nx.dll</c>),
/// child-process environment additions, validation errors and non-fatal warnings.
/// </summary>
public sealed record BuildArgumentResult(
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings)
{
    public bool IsValid => Errors.Count == 0;
}

/// <summary>Builds the <c>stardewmapi-nx build ...</c> argument list from a <see cref="BuildRequest"/>.</summary>
public static class BuildArguments
{
    public const string ProdKeysEnvironmentVariable = "STARDEWMAPI_NX_PROD_KEYS";

    private static readonly Regex TitleIdRegex = new("^01[0-9a-f]{14}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string NormalizeTitleId(string? value)
    {
        var text = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (text.StartsWith("0x", StringComparison.Ordinal))
        {
            text = text[2..];
        }

        return text;
    }

    public static bool IsValidTitleId(string? value) => TitleIdRegex.IsMatch(NormalizeTitleId(value));

    /// <summary>
    /// Empty icon path means the repo default <c>scripts/nsp/icon-256.jpg</c>; relative paths
    /// (with '/' or '\') are resolved against the repo root with platform separators, and
    /// absolute paths (including Windows drive/UNC paths on any host) are kept as-is.
    /// </summary>
    public static string ResolveIconPath(string? iconPath, string? repoRoot)
    {
        var icon = (iconPath ?? string.Empty).Trim().Trim('"');
        if (icon.Length == 0)
        {
            icon = GuiSettings.DefaultIconRelativePath;
        }

        if (PathUtil.IsAbsolute(icon))
        {
            return PathUtil.ResolveAbsolute(icon);
        }

        var parts = icon.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return !string.IsNullOrWhiteSpace(repoRoot)
            ? Path.Combine([repoRoot.Trim(), .. parts])
            : Path.Combine(parts);
    }

    public static BuildArgumentResult Build(BuildRequest request, CliCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(capabilities);

        var args = new List<string> { "build" };
        var errors = new List<string>();
        var warnings = new List<string>();
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);

        var repoRoot = PathUtil.NormalizeInput(request.RepoRoot);
        var gameDir = PathUtil.NormalizeInput(request.GameDir);
        var modsDir = PathUtil.NormalizeInput(request.ModsDir);
        var keysFile = PathUtil.NormalizeInput(request.KeysFile);
        var outputDir = PathUtil.NormalizeInput(request.OutputDir);
        var workDir = PathUtil.NormalizeInput(request.WorkDir);
        var version = request.Version.Trim();
        var titleId = NormalizeTitleId(request.TitleId);
        var titleName = request.TitleName.Trim();
        var inputsDir = PathUtil.NormalizeInput(request.InputsDir);
        var dockerImage = request.DockerImage.Trim();
        var contentRoot = request.ContentRoot.Trim();
        var icon = PathUtil.NormalizeInput(request.IconPath);
        var isNsp = request.OutputKind == OutputKind.Nsp;
        var hasMods = modsDir.Length > 0 && request.ModsPresent;

        if (repoRoot.Length > 0)
        {
            environment[RepoLocator.RootEnvironmentVariable] = repoRoot;
        }

        if (outputDir.Length == 0)
        {
            errors.Add("Output folder is required.");
        }

        if (gameDir.Length == 0)
        {
            errors.Add("Game folder is required (choose your Stardew Valley install folder).");
        }

        if (gameDir.Length > 0)
        {
            args.AddRange(["--game-dir", gameDir]);
        }

        if (modsDir.Length > 0)
        {
            args.AddRange(["--mods-dir", modsDir]);
        }

        if (workDir.Length > 0)
        {
            args.AddRange(["--workdir", workDir]);
        }

        if (outputDir.Length > 0)
        {
            args.AddRange(["--out-dir", outputDir]);
        }

        if (version.Length > 0)
        {
            args.AddRange(["--version", version]);
        }

        if (!request.GenerateContentReaders)
        {
            args.Add("--no-content-readers");
        }

        if (request.AotMode == AotMode.Optimized)
        {
            if (capabilities.SupportsAotMode)
            {
                args.AddRange(["--aot-mode", "optimized"]);
            }
            else
            {
                errors.Add("Optimized AOT (--aot-mode optimized: LLVM AOT + generic-instance dedup) is not supported by the current CLI. Update/rebuild the CLI or select 'Fast (standard AOT)'.");
            }
        }

        if (request.JsonSaves)
        {
            if (capabilities.SupportsJsonSaves)
            {
                args.Add("--json-saves");
            }
            else
            {
                errors.Add("Fast JSON saves (--json-saves) are not supported by the current CLI. Update/rebuild the CLI or uncheck 'Fast JSON saves'.");
            }
        }

        if (request.Lz4Xnb)
        {
            if (capabilities.SupportsLz4Xnb)
            {
                args.Add("--lz4-xnb");
            }
            else
            {
                errors.Add("XNB LZ4 transcode (--lz4-xnb) is not supported by the current CLI. Update/rebuild the CLI or uncheck 'Transcode XNB LZX → LZ4'.");
            }
        }

        // Performance diagnostics (fps-profile/save-timing log lines) are opt-in for GUI
        // builds: pass --no-perf-logging unless the user enabled "Performance logging" so
        // default hardware logs stay small. Older CLIs without the flag keep their default.
        if (capabilities.SupportsPerfLogging)
        {
            args.Add(request.PerformanceLogging ? "--perf-logging" : "--no-perf-logging");
        }
        else if (!request.PerformanceLogging)
        {
            warnings.Add("This CLI does not advertise '--no-perf-logging'; performance diagnostics cannot be disabled and follow the CLI default (older CLIs keep them enabled). Update/rebuild the CLI to control them explicitly.");
        }

        if (hasMods)
        {
            args.Add(request.ModAot == ModAotMode.Minimal ? "--minimal-aot-inputs" : "--full-aot-inputs");
        }

        if (request.Fresh)
        {
            args.Add("--fresh");
        }

        switch (request.Docker)
        {
            case DockerMode.Force:
                args.Add("--docker");
                break;
            case DockerMode.Disable:
                args.Add("--no-docker");
                break;
        }

        if (inputsDir.Length > 0)
        {
            args.AddRange(["--inputs-dir", inputsDir]);
        }

        if (dockerImage.Length > 0)
        {
            args.AddRange(["--docker-image", dockerImage]);
        }

        if (contentRoot.Length > 0)
        {
            if (capabilities.SupportsContentRoot)
            {
                args.AddRange(["--content-root", contentRoot]);
            }
            else
            {
                warnings.Add("This CLI does not advertise '--content-root'; the content-root value was ignored.");
            }
        }

        if (isNsp && !capabilities.SupportsNsp)
        {
            errors.Add("NSP output requires a CLI that supports 'build --nsp', but the installed CLI's 'build --help' does not list --nsp. Rebuild/update the CLI (src/StardewMAPI.Nx.Cli), or choose 'SD package (NRO)' output.");
        }
        else if (isNsp)
        {
            args.Add("--nsp");

            if (titleId.Length == 0 || !TitleIdRegex.IsMatch(titleId))
            {
                errors.Add($"Title ID '{request.TitleId}' is invalid; expected 16 hex digits in the homebrew range 0100000000000000-01ffffffffffffff (default {GuiSettings.DefaultTitleId}).");
            }
            else if (capabilities.SupportsTitleId)
            {
                args.AddRange(["--title-id", titleId]);
            }
            else
            {
                warnings.Add("This CLI's 'build --nsp' does not advertise '--title-id'; the stage default title ID is used.");
            }

            if (titleName.Length > 0)
            {
                if (capabilities.SupportsTitle)
                {
                    args.AddRange(["--title", titleName]);
                }
                else if (capabilities.SupportsTitleName)
                {
                    args.AddRange(["--title-name", titleName]);
                }
                else
                {
                    warnings.Add("This CLI's 'build --nsp' does not advertise '--title'; the NACP title name falls back to the CLI/stage default.");
                }
            }

            if (capabilities.SupportsIcon)
            {
                args.AddRange(["--icon", ResolveIconPath(icon, repoRoot)]);
            }
            else if (icon.Length > 0)
            {
                warnings.Add("This CLI's 'build --nsp' does not advertise '--icon'; the default icon (scripts/nsp/icon-256.jpg) is used.");
            }

            if (keysFile.Length == 0)
            {
                errors.Add("prod.keys is required for NSP builds. Select your own prod.keys file (read-only; never copied into the repository or settings contents).");
            }
            else
            {
                if (capabilities.SupportsKeys)
                {
                    args.AddRange(["--keys", keysFile]);
                }
                else
                {
                    warnings.Add("This CLI's 'build --nsp' does not advertise '--keys'; the path is exported as STARDEWMAPI_NX_PROD_KEYS for stage_nsp.sh.");
                }

                environment[ProdKeysEnvironmentVariable] = keysFile;
            }
        }

        args.Add("--no-color");
        return new BuildArgumentResult(args, environment, errors, warnings);
    }

    public static string FormatForDisplay(IEnumerable<string> arguments) =>
        string.Join(' ', arguments.Select(static argument =>
            argument.Length == 0 || argument.Any(static c => char.IsWhiteSpace(c) || c == '"')
                ? "\"" + argument.Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
                : argument));
}
