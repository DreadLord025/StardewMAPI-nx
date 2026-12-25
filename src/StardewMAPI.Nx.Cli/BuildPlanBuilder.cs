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

        var workdir = paths.Workdir;
        var version = string.IsNullOrWhiteSpace(options.Version) ? CliInfo.Version : options.Version.Trim();
        var overlayDir = CommandSupport.ResolveOptionalPath(options.OverlayDir);
        var allowMissingOverlay = options.AllowMissingOverlay;
        var patcherDll = StageScripts.FindPatcherDll(paths.RepositoryRoot);
        var nspRequested = options.Nsp;
        var contentRoot = NspSupport.ResolveContentRoot(options, nspRequested);
        if (contentRoot is not null)
        {
            var contentRootError = NspSupport.ValidateContentRoot(contentRoot);
            if (contentRootError is not null)
            {
                AddWarning("CONTENT_ROOT_INVALID", contentRootError, contentRoot);
            }
        }

        if (overlayDir is not null && !Directory.Exists(overlayDir) && !options.AllowMissingOverlay)
        {
            AddWarning(
                "OVERLAY_NOT_FOUND",
                $"Switch assets overlay not found at '{overlayDir}'; stages/prepare.sh exits 1 unless --overlay <dir> exists or --allow-missing-overlay is passed.",
                overlayDir);
        }
        else if (overlayDir is null && !options.AllowMissingOverlay && paths.RepositoryRoot is not null)
        {
            var defaultOverlay = Path.Combine(paths.RepositoryRoot, "assets", "switch");
            if (!Directory.Exists(defaultOverlay))
            {
                // The Switch assets overlay is an optional user-supplied asset (switch glyphs,
                // custom art); a checkout without it must still build, like the bigpack pipeline
                // always did with --allow-missing-overlay. Keep a non-fatal warning.
                allowMissingOverlay = true;
                AddWarning(
                    "OVERLAY_NOT_FOUND",
                    $"Default Switch assets overlay not found at '{defaultOverlay}'; continuing without an overlay (pass --overlay <dir> to include one).",
                    defaultOverlay);
            }
        }

        var stageScriptsPattern = StageScripts.CanonicalScriptsPattern;
        var stageDtos = StageScripts.BuildStages(
            new StageScriptInputs(
                paths.RepositoryRoot,
                paths.Game?.ResolvedPath ?? options.GamePath,
                paths.ModsRoots,
                workdir,
                version,
                overlayDir,
                allowMissingOverlay,
                patcherDll,
                contentRoot,
                options.Lz4Xnb,
                string.IsNullOrWhiteSpace(options.Lz4XnbCategories) ? null : options.Lz4XnbCategories.Trim()),
            contributionDtos,
            AddWarning);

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
            RepoRoot = paths.RepositoryRoot,
            Workdir = workdir,
            Version = version,
            StageScripts = stageScriptsPattern,
            OverlayDir = overlayDir,
            AllowMissingOverlay = allowMissingOverlay,
            PatcherDll = patcherDll,
            ContentRoot = contentRoot,
            AotMode = options.AotMode,
            Lz4Xnb = options.Lz4Xnb,
            Lz4XnbCategories = string.IsNullOrWhiteSpace(options.Lz4XnbCategories) ? null : options.Lz4XnbCategories.Trim(),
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
            Stages = stageDtos,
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
}
