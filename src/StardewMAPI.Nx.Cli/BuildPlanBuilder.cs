using StardewMAPI.Nx.Analyzer.Models;
using StardewMAPI.Nx.Plugins.Abstractions;
using StardewMAPI.Nx.Plugins.SwitchSmapi;

namespace StardewMAPI.Nx.Cli;

internal static class PathSafety
{
    public static bool TryNormalizeRelative(string? relativePath, out string normalized, out string error)
    {
        normalized = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            error = "Target path is empty.";
            return false;
        }

        var trimmed = relativePath.Trim();
        if (Path.IsPathRooted(trimmed) ||
            trimmed.StartsWith('/') ||
            trimmed.StartsWith('\\') ||
            trimmed.Contains(':', StringComparison.Ordinal))
        {
            error = $"Target path must be relative and stay inside the output directory: '{relativePath}'.";
            return false;
        }

        var segments = trimmed.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        var parts = new List<string>(segments.Length);
        foreach (var segment in segments)
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                error = $"Target path must not contain '..': '{relativePath}'.";
                return false;
            }

            parts.Add(segment);
        }

        if (parts.Count == 0)
        {
            error = $"Target path does not name a file: '{relativePath}'.";
            return false;
        }

        normalized = string.Join('/', parts);
        return true;
    }

    public static bool TryResolveUnderRoot(string root, string relativePath, out string fullPath, out string error)
    {
        fullPath = string.Empty;
        if (!TryNormalizeRelative(relativePath, out var normalized, out error))
        {
            return false;
        }

        var rootFull = Path.GetFullPath(root);
        var prefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(rootFull, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!candidate.StartsWith(prefix, comparison))
        {
            error = $"Target path escapes the output directory: '{relativePath}'.";
            return false;
        }

        fullPath = candidate;
        return true;
    }
}

internal static class BuildPlanBuilder
{
    private static readonly BuildStage[] StageOrder =
    [
        BuildStage.Prepare,
        BuildStage.Patch,
        BuildStage.Aot,
        BuildStage.Link,
        BuildStage.Package,
    ];

    public static BuildPlanDto Build(
        CommandOptions options,
        CommandPaths paths,
        string outputDir,
        string command,
        PluginManager manager,
        IReadOnlyList<PluginProbeResult> probes,
        IReadOnlyList<BuildContribution> contributions,
        ModsScanResult modsScan,
        ModsResolution modsResolution,
        IReadOnlyList<ModAnalysisReport> analysisReports)
    {
        var warnings = new List<WarningDto>();
        var errors = new List<WarningDto>();
        var warningKeys = new HashSet<string>(StringComparer.Ordinal);
        var errorKeys = new HashSet<string>(StringComparer.Ordinal);

        void AddDiagnostic(PluginWarning warning)
        {
            var dto = DtoMapper.ToDto(warning);
            var key = string.Join('\u001f', dto.Severity, dto.Code, dto.Message, dto.Path ?? string.Empty);
            if (dto.Severity == "error")
            {
                if (errorKeys.Add(key))
                {
                    errors.Add(dto);
                }
            }
            else if (warningKeys.Add(key))
            {
                warnings.Add(dto);
            }
        }

        void AddWarning(string code, string message, string? path = null) =>
            AddDiagnostic(PluginWarning.Warn(code, message, path));

        void AddError(string code, string message, string? path = null) =>
            AddDiagnostic(PluginWarning.Error(code, message, path));

        foreach (var probe in probes)
        {
            foreach (var warning in probe.Warnings)
            {
                AddDiagnostic(warning);
            }

            foreach (var error in probe.Errors)
            {
                AddDiagnostic(error);
            }
        }

        if (options.GamePath is null)
        {
            AddWarning("GAME_PATH_NOT_PROVIDED", "No --game path was supplied; game inspection was skipped.");
        }

        if (paths.Game is not null)
        {
            foreach (var warning in paths.Game.Warnings)
            {
                AddWarning("GAME_WARNING", warning, paths.Game.ResolvedPath);
            }

            foreach (var error in paths.Game.Errors)
            {
                AddError("GAME_INVALID", error, paths.Game.ResolvedPath);
            }
        }

        foreach (var warning in modsScan.Warnings)
        {
            AddWarning(modsScan.Warnings.Count > 0 && warning.StartsWith("Mods root not found:", StringComparison.Ordinal) ? "MODS_ROOT_NOT_FOUND" : "MODS_WARNING", warning);
        }

        foreach (var error in modsScan.Errors)
        {
            AddError("MODS_ERROR", error);
        }

        if (modsScan.MissingManifestCount > 0)
        {
            AddWarning("MOD_MANIFEST_MISSING", $"{modsScan.MissingManifestCount} mod folder(s) in the scanned roots have no manifest.json.");
        }

        foreach (var warning in modsResolution.Resolution.Warnings)
        {
            AddWarning("MOD_DEPENDENCY_WARNING", warning);
        }

        foreach (var error in modsResolution.Resolution.Errors)
        {
            AddWarning("MOD_DEPENDENCY_ERROR", error);
        }

        foreach (var report in analysisReports)
        {
            if (report.CompatibilityLevel != CompatibilityLevel.Red)
            {
                continue;
            }

            var name = DtoMapper.GetAnalysisDisplayName(report);
            var blockers = report.Issues
                .Where(static issue => issue.Severity == IssueSeverity.Error)
                .Select(static issue => issue.Code)
                .Distinct(StringComparer.Ordinal)
                .Take(6)
                .ToArray();
            var detail = blockers.Length > 0 ? $" ({string.Join(", ", blockers)})" : string.Empty;
            AddWarning(
                "MOD_COMPATIBILITY_RED",
                $"Mod '{name}' has Red compatibility: unsupported APIs or AOT blockers detected{detail}.",
                report.AssemblyPath);
        }

        var contributionDtos = new List<BuildContributionDto>(contributions.Count);
        foreach (var contribution in contributions)
        {
            if (string.IsNullOrWhiteSpace(contribution.Id))
            {
                AddError("CONTRIBUTION_INVALID", $"Plugin '{contribution.PluginId}' returned a contribution with an empty id.");
            }

            if (string.IsNullOrWhiteSpace(contribution.PluginId))
            {
                AddError("CONTRIBUTION_INVALID", $"Contribution '{contribution.Id}' has an empty plugin id.");
            }

            var dto = DtoMapper.ToDto(contribution);
            ValidateContribution(dto, AddError);
            contributionDtos.Add(dto);

            foreach (var warning in contribution.Warnings)
            {
                AddDiagnostic(warning);
            }
        }

        var stageDtos = new List<BuildStageDto>(StageOrder.Length);
        foreach (var stage in StageOrder)
        {
            var stageName = DtoMapper.ToStageName(stage);
            var stageContributions = contributionDtos
                .Where(contribution => string.Equals(contribution.Stage, stageName, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var plannedActions = new List<string>();
            foreach (var contribution in stageContributions)
            {
                plannedActions.AddRange(SummarizeContribution(contribution));
            }

            stageDtos.Add(new BuildStageDto
            {
                Name = stageName,
                ScriptPath = $"stages/{stageName}.sh",
                Placeholder = true,
                ContributionIds = [.. stageContributions.Select(static contribution => contribution.Id)],
                PlannedActions = [.. plannedActions],
            });
        }

        var switchSmapiPlugin = manager.Find(SwitchSmapiPlugin.PluginId) as SwitchSmapiPlugin;
        var embeddedPluginMode = switchSmapiPlugin is not null
            ? DtoMapper.ToEmbeddedPluginModeDto(switchSmapiPlugin)
            : new EmbeddedPluginModeDto
            {
                Enabled = false,
                Mode = "none",
                Summary = "No embedded plugin mode configuration is available for the registered plugins.",
            };

        var resolvedSwitchRoot = probes
            .Select(static probe => probe.SwitchSmapiRoot)
            .FirstOrDefault(static root => !string.IsNullOrWhiteSpace(root)) ?? options.SwitchSmapiRoot;

        var gameDto = paths.Game is not null ? DtoMapper.ToDto(paths.Game) : new GameInspectionDto();
        var modsDto = DtoMapper.ToDto(modsScan) with
        {
            Resolved = modsResolution.Report.Ok,
            Counts = DtoMapper.ToDto(modsResolution.Report.Counts),
            DependencyErrors = [.. modsResolution.Resolution.Errors],
            DependencyWarnings = [.. modsResolution.Resolution.Warnings],
        };

        return new BuildPlanDto
        {
            Command = command,
            DryRun = options.DryRun,
            OutputDir = outputDir,
            Renderer = ArgumentParser.ToRendererName(options.Renderer),
            GamePath = paths.Game?.ResolvedPath ?? options.GamePath,
            ModsRoots = [.. paths.ModsRoots],
            SwitchSmapiRoot = resolvedSwitchRoot,
            SwitchSmapiBinDir = options.SwitchSmapiBinDir,
            Success = errors.Count == 0,
            Game = gameDto,
            Mods = modsDto,
            Analysis = new BuildAnalysisDto
            {
                Summary = DtoMapper.ToSummaryDto(analysisReports),
            },
            Plugins = [.. probes.Select(probe => DtoMapper.ToDto(probe, manager.Find(probe.PluginId)))],
            EmbeddedPluginMode = embeddedPluginMode,
            Contributions = [.. contributionDtos],
            Stages = [.. stageDtos],
            Warnings = [.. warnings],
            Errors = [.. errors],
        };
    }

    private static void ValidateContribution(BuildContributionDto contribution, Action<string, string, string?> addError)
    {
        for (var index = 0; index < contribution.Files.Length; index++)
        {
            var file = contribution.Files[index];
            if (string.IsNullOrWhiteSpace(file.Id))
            {
                addError("CONTRIBUTION_INVALID", $"Contribution '{contribution.Id}' has a file with an empty id.", null);
            }

            if (!PathSafety.TryNormalizeRelative(file.TargetPath, out var normalized, out var pathError))
            {
                addError("CONTRIBUTION_INVALID_TARGET", $"Contribution '{contribution.Id}' file '{file.Id}': {pathError}", file.TargetPath);
            }
            else
            {
                contribution.Files[index] = file with { TargetPath = normalized };
                file = contribution.Files[index];
            }

            if (file.Kind == "generate")
            {
                if (file.Content is null)
                {
                    addError("CONTRIBUTION_INVALID_GENERATE", $"Contribution '{contribution.Id}' file '{file.Id}' is a generate entry without content.", file.TargetPath);
                }
            }
            else if (file.Available && string.IsNullOrWhiteSpace(file.SourcePath))
            {
                addError("CONTRIBUTION_INVALID_COPY", $"Contribution '{contribution.Id}' file '{file.Id}' is an available copy entry without a source path.", file.TargetPath);
            }
        }

        foreach (var tool in contribution.Tools)
        {
            if (string.IsNullOrWhiteSpace(tool.Executable))
            {
                addError("CONTRIBUTION_INVALID_TOOL", $"Contribution '{contribution.Id}' has a tool invocation without an executable.", null);
            }
        }

        foreach (var invocation in contribution.MsBuildInvocations)
        {
            if (string.IsNullOrWhiteSpace(invocation.ProjectPath))
            {
                addError("CONTRIBUTION_INVALID_MSBUILD", $"Contribution '{contribution.Id}' has an MSBuild invocation without a project path.", null);
            }
        }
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
}
