using System.Text;

namespace StardewMAPI.Nx.Cli;

internal sealed record StageDefinition(string Name, string CanonicalScript);

internal sealed record StageScriptInputs(
    string? RepositoryRoot,
    string? GamePath,
    IReadOnlyList<string> ModsRoots,
    string Workdir,
    string Version,
    string? OverlayDir,
    bool AllowMissingOverlay,
    string? PatcherDll,
    string? ContentRoot = null,
    bool Lz4Xnb = false,
    string? Lz4XnbCategories = null);

/// <summary>
/// Defines the canonical <c>scripts/stage_*.sh</c> pipeline order and renders the thin
/// bash wrappers written to <c>&lt;output&gt;/stages/*.sh</c>.
/// </summary>
internal static class StageScripts
{
    public const string CanonicalScriptsPattern = "scripts/stage_*.sh";

    public const string RepoRootEnvironmentVariable = "STARDEWMAPI_NX_REPO_ROOT";

    public const string GameDirPlaceholderExpression =
        "${STARDEWMAPI_NX_GAME_DIR:?No game directory was supplied; run build with --game <dir> or set STARDEWMAPI_NX_GAME_DIR}";

    private static readonly StageDefinition[] Definitions =
    [
        new("prepare", "scripts/stage_prepare.sh"),
        new("patch", "scripts/stage_patch.sh"),
        new("aot", "scripts/stage_aot.sh"),
        new("link", "scripts/stage_link.sh"),
        new("package", "scripts/stage_package.sh"),
    ];

    private static readonly string[] PatcherBuildConfigurations = ["Release", "Debug"];

    public static IReadOnlyList<StageDefinition> StageDefinitions => Definitions;

    /// <summary>Finds the newest built <c>StardewMAPI.Nx.Patcher.Cli.dll</c> under <c>src/StardewMAPI.Nx.Patcher/Cli/bin</c>.</summary>
    public static string? FindPatcherDll(string? repositoryRoot)
    {
        if (string.IsNullOrWhiteSpace(repositoryRoot))
        {
            return null;
        }

        var binDir = Path.Combine(repositoryRoot, "src", "StardewMAPI.Nx.Patcher", "Cli", "bin");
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
                var candidate = Path.Combine(targetDirectory, "StardewMAPI.Nx.Patcher.Cli.dll");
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

    /// <summary>Builds the ordered stage descriptors recorded in <c>build-plan.json</c>.</summary>
    public static BuildStageDto[] BuildStages(
        StageScriptInputs inputs,
        IReadOnlyList<BuildContributionDto> contributions,
        Action<string, string, string?> addWarning)
    {
        var stages = new List<BuildStageDto>(Definitions.Length);
        for (var index = 0; index < Definitions.Length; index++)
        {
            var definition = Definitions[index];
            var notes = new List<string>();
            var arguments = BuildArguments(definition.Name, inputs, notes, addWarning);
            var stageContributions = contributions
                .Where(contribution => string.Equals(contribution.Stage, definition.Name, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var plannedActions = new List<string>();
            foreach (var contribution in stageContributions)
            {
                plannedActions.AddRange(SummarizeContribution(contribution));
            }

            stages.Add(new BuildStageDto
            {
                Name = definition.Name,
                Order = index + 1,
                ScriptPath = $"stages/{definition.Name}.sh",
                CanonicalScript = definition.CanonicalScript,
                CanonicalScriptPath = inputs.RepositoryRoot is null
                    ? null
                    : Path.Combine(inputs.RepositoryRoot, definition.CanonicalScript.Replace('/', Path.DirectorySeparatorChar)),
                Command = BuildCommand(inputs.RepositoryRoot, definition.CanonicalScript, arguments),
                Arguments = arguments,
                Placeholder = false,
                Notes = [.. notes],
                ContributionIds = [.. stageContributions.Select(static contribution => contribution.Id)],
                PlannedActions = [.. plannedActions],
            });
        }

        return [.. stages];
    }

    /// <summary>Renders a thin bash wrapper that invokes the canonical stage script.</summary>
    public static string RenderWrapper(BuildPlanDto plan, BuildStageDto stage)
    {
        var builder = new StringBuilder();
        builder.Append("#!/usr/bin/env bash\n");
        builder.Append($"# Generated by {CliInfo.Name} {CliInfo.Version} for the '{stage.Name}' build stage.\n");
        builder.Append($"# Thin wrapper around the canonical repository script {stage.CanonicalScript}.\n");
        builder.Append("# Arguments were pre-filled from build-plan.json; set STARDEWMAPI_NX_REPO_ROOT to override the checkout.\n");
        builder.Append("set -euo pipefail\n\n");

        // On Windows a bare "bash" may resolve to the WSL launcher (System32/WindowsApps).
        // Re-exec once through the resolved Git Bash path when the CLI provides it.
        builder.Append("if [[ -z \"${STARDEWMAPI_NX_WRAPPER_REEXEC:-}\" && -n \"${STARDEWMAPI_NX_BASH:-}\" ]]; then\n");
        builder.Append("  export STARDEWMAPI_NX_WRAPPER_REEXEC=1\n");
        builder.Append("  exec \"$STARDEWMAPI_NX_BASH\" \"$0\"\n");
        builder.Append("fi\n\n");

        builder.Append($"DEFAULT_REPO_ROOT={BashQuote(plan.RepoRoot ?? ".")}\n");
        builder.Append($"REPO_ROOT=\"${{{RepoRootEnvironmentVariable}:-$DEFAULT_REPO_ROOT}}\"\n");
        builder.Append($"STAGE_SCRIPT=\"$REPO_ROOT/{stage.CanonicalScript}\"\n");
        builder.Append("if [[ ! -f \"$STAGE_SCRIPT\" ]]; then\n");
        builder.Append($"  printf '[{CliInfo.Name}] error: canonical stage script not found: %s\\n' \"$STAGE_SCRIPT\" >&2\n");
        builder.Append($"  printf '[{CliInfo.Name}] error: set {RepoRootEnvironmentVariable} to the StardewMAPI-nx checkout\\n' >&2\n");
        builder.Append("  exit 3\n");
        builder.Append("fi\n");

        if (stage.Notes.Length > 0)
        {
            builder.Append('\n');
            foreach (var note in stage.Notes)
            {
                builder.Append($"# {SanitizeComment(note)}\n");
            }
        }

        builder.Append('\n');
        builder.Append("exec bash \"$STAGE_SCRIPT\"");
        if (stage.Arguments.Length == 0)
        {
            builder.Append('\n');
            return builder.ToString();
        }

        foreach (var line in FormatArgumentLines(stage.Arguments))
        {
            builder.Append(" \\\n  ");
            builder.Append(line);
        }

        builder.Append('\n');

        var stageContributions = plan.Contributions
            .Where(contribution => string.Equals(contribution.Stage, stage.Name, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (stageContributions.Length > 0)
        {
            builder.Append("\n# Plugin contributions recorded in build-plan.json:\n");
            foreach (var contribution in stageContributions)
            {
                builder.Append($"# - [{SanitizeComment(contribution.PluginId)}] {SanitizeComment(contribution.Id)}: {SanitizeComment(contribution.Title)}\n");
                foreach (var file in contribution.Files)
                {
                    if (string.Equals(file.Kind, "generate", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.Append($"#   generate {SanitizeComment(file.TargetPath)}\n");
                    }
                    else
                    {
                        var source = file.Available && !string.IsNullOrWhiteSpace(file.SourcePath)
                            ? SanitizeComment(file.SourcePath)
                            : "<source missing>";
                        builder.Append($"#   copy {SanitizeComment(file.TargetPath)} <- {source}\n");
                    }
                }

                foreach (var tool in contribution.Tools)
                {
                    var arguments = tool.Arguments.Length == 0 ? string.Empty : " " + SanitizeComment(string.Join(' ', tool.Arguments));
                    var workingDirectory = string.IsNullOrWhiteSpace(tool.WorkingDirectory)
                        ? string.Empty
                        : $" (cwd: {SanitizeComment(tool.WorkingDirectory)})";
                    builder.Append($"#   tool: {SanitizeComment(tool.Executable)}{arguments}{workingDirectory}\n");
                }

                foreach (var invocation in contribution.MsBuildInvocations)
                {
                    builder.Append($"#   msbuild: {SanitizeComment(invocation.ProjectPath)} -t:{SanitizeComment(invocation.Target)} -p:Configuration={SanitizeComment(invocation.Configuration)}\n");
                }

                foreach (var pair in contribution.EnvironmentVariables)
                {
                    builder.Append($"#   env: {SanitizeComment(pair.Key)}={SanitizeComment(pair.Value)}\n");
                }
            }
        }

        return builder.ToString();
    }

    /// <summary>Quotes a value for a bash double-quoted string.</summary>
    public static string BashQuote(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '"':
                    builder.Append("\\\"");
                    break;
                case '$':
                    builder.Append("\\$");
                    break;
                case '`':
                    builder.Append("\\`");
                    break;
                case '\r':
                case '\n':
                    builder.Append(' ');
                    break;
                default:
                    if (!char.IsControl(character))
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    private static string[] BuildArguments(
        string stageName,
        StageScriptInputs inputs,
        List<string> notes,
        Action<string, string, string?> addWarning)
    {
        var arguments = new List<string>();
        switch (stageName)
        {
            case "prepare":
                arguments.Add("--game-dir");
                arguments.Add(inputs.GamePath ?? GameDirPlaceholderExpression);
                if (inputs.GamePath is null)
                {
                    notes.Add("No game directory was known at plan time; set STARDEWMAPI_NX_GAME_DIR or rerun build with --game <dir>.");
                }

                if (inputs.ModsRoots.Count > 0)
                {
                    arguments.Add("--mods-dir");
                    arguments.Add(inputs.ModsRoots[0]);
                    if (inputs.ModsRoots.Count > 1)
                    {
                        var message = $"scripts/stage_prepare.sh accepts a single --mods-dir; only the first of {inputs.ModsRoots.Count} mods roots is wired into stages/prepare.sh.";
                        notes.Add(message);
                        addWarning("PREPARE_MULTIPLE_MODS_ROOTS", message, inputs.ModsRoots[0]);
                    }
                }

                if (inputs.OverlayDir is not null)
                {
                    arguments.Add("--overlay");
                    arguments.Add(inputs.OverlayDir);
                }

                if (inputs.AllowMissingOverlay)
                {
                    arguments.Add("--allow-missing-overlay");
                }

                arguments.Add("--workdir");
                arguments.Add(inputs.Workdir);
                arguments.Add("--version");
                arguments.Add(inputs.Version);
                break;
            case "patch":
                arguments.Add("--workdir");
                arguments.Add(inputs.Workdir);
                if (inputs.ContentRoot is not null)
                {
                    arguments.Add("--content-root");
                    arguments.Add(inputs.ContentRoot);
                }

                if (inputs.PatcherDll is not null)
                {
                    arguments.Add("--patcher-dll");
                    arguments.Add(inputs.PatcherDll);
                }
                else
                {
                    notes.Add("StardewMAPI.Nx.Patcher.Cli.dll was not found at plan time; stage_patch.sh searches its own default locations and");
                    notes.Add("$STARDEWMAPI_NX_PATCHER_DLL, or pass --patcher-dll <path>. Build it with:");
                    notes.Add("dotnet build src/StardewMAPI.Nx.Patcher/Cli/StardewMAPI.Nx.Patcher.Cli.csproj -c Release");
                }

                break;
            case "aot":
            case "link":
                arguments.Add("--workdir");
                arguments.Add(inputs.Workdir);
                break;
            case "package":
                arguments.Add("--workdir");
                arguments.Add(inputs.Workdir);
                arguments.Add("--version");
                arguments.Add(inputs.Version);
                if (inputs.Lz4Xnb)
                {
                    arguments.Add("--lz4-xnb");
                    if (!string.IsNullOrWhiteSpace(inputs.Lz4XnbCategories))
                    {
                        arguments.Add("--lz4-xnb-categories");
                        arguments.Add(inputs.Lz4XnbCategories);
                    }
                }

                break;
        }

        return [.. arguments];
    }

    private static string BuildCommand(string? repositoryRoot, string canonicalScript, IReadOnlyList<string> arguments)
    {
        var canonicalPath = repositoryRoot is null
            ? canonicalScript
            : Path.Combine(repositoryRoot, canonicalScript.Replace('/', Path.DirectorySeparatorChar));
        var builder = new StringBuilder("bash ");
        builder.Append(BashQuote(canonicalPath));
        foreach (var argument in arguments)
        {
            builder.Append(' ');
            builder.Append(FormatArgument(argument));
        }

        return builder.ToString();
    }

    private static IEnumerable<string> FormatArgumentLines(IReadOnlyList<string> arguments)
    {
        var lines = new List<string>(arguments.Count);
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            if (argument.StartsWith("--", StringComparison.Ordinal) &&
                index + 1 < arguments.Count &&
                !arguments[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                lines.Add($"{argument} {FormatArgument(arguments[index + 1])}");
                index++;
                continue;
            }

            lines.Add(FormatArgument(argument));
        }

        return lines;
    }

    private static bool IsShellFlag(string argument) =>
        argument.StartsWith("--", StringComparison.Ordinal) &&
        argument.All(static character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    private static string FormatArgument(string argument)
    {
        if (IsShellFlag(argument))
        {
            return argument;
        }

        if (argument.StartsWith("${STARDEWMAPI_NX_", StringComparison.Ordinal))
        {
            // Keep the parameter expansion live but quoted so paths with spaces do not split.
            return $"\"{argument}\"";
        }

        return BashQuote(argument);
    }

    private static IEnumerable<string> SummarizeContribution(BuildContributionDto contribution)
    {
        yield return $"{contribution.PluginId}/{contribution.Id}: {contribution.Title}";
        foreach (var file in contribution.Files)
        {
            if (file.Kind == "generate")
            {
                yield return $"  generate {file.TargetPath}";
            }
            else
            {
                var source = file.Available && !string.IsNullOrWhiteSpace(file.SourcePath) ? file.SourcePath : "<source missing>";
                yield return $"  copy {file.TargetPath} <- {source}";
            }
        }

        foreach (var tool in contribution.Tools)
        {
            var arguments = tool.Arguments.Length == 0 ? string.Empty : " " + string.Join(' ', tool.Arguments);
            yield return $"  tool {tool.Executable}{arguments}";
        }

        foreach (var invocation in contribution.MsBuildInvocations)
        {
            yield return $"  msbuild {invocation.ProjectPath} -t:{invocation.Target} -p:Configuration={invocation.Configuration}";
        }

        foreach (var pair in contribution.EnvironmentVariables)
        {
            yield return $"  env {pair.Key}={pair.Value}";
        }
    }

    private static string SanitizeComment(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (character is '\r' or '\n' or '\t')
            {
                builder.Append(' ');
                continue;
            }

            if (!char.IsControl(character))
            {
                builder.Append(character);
            }
        }

        return builder.ToString();
    }
}
