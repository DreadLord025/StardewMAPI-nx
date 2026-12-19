using StardewMAPI.Nx.Plugins.Abstractions;

namespace StardewMAPI.Nx.Cli;

internal sealed record PlanComputation(
    BuildPlanDto Plan,
    CommandPaths Paths,
    ModsScanResult ModsScan,
    LogCollector Logs);

internal static class PlanCommands
{
    public static async Task<int> ExecutePlanAsync(CommandOptions options, ConsoleUi ui, CancellationToken ct)
    {
        var computation = await ComputePlanAsync(options, ct, "plan").ConfigureAwait(false);
        var plan = computation.Plan;
        string? writtenPath = null;

        if (options.Json)
        {
            var json = CliJson.Serialize(plan);
            if (options.JsonOutputPath is null)
            {
                ui.WriteJson(json);
                return plan.Success ? 0 : 1;
            }

            if (!JsonReportFile.TryWrite(options.JsonOutputPath, json, ui, out writtenPath))
            {
                return 1;
            }
        }

        PrintPlan(ui, plan);
        if (writtenPath is not null)
        {
            ui.Section("JSON");
            ui.KeyValue("Report", writtenPath);
        }

        if (options.Verbose)
        {
            DoctorCommand.WriteLogs(ui, computation.Logs);
        }

        return plan.Success ? 0 : 1;
    }

    public static async Task<int> ExecuteBuildAsync(CommandOptions options, ConsoleUi ui, CancellationToken ct)
    {
        var computation = await ComputePlanAsync(options, ct, "build").ConfigureAwait(false);
        var plan = computation.Plan;
        var report = await BuildPlanExecutor.ExecuteAsync(plan, plan.OutputDir, options.DryRun, ct).ConfigureAwait(false);
        string? writtenPath = null;

        if (options.Json)
        {
            var result = new BuildResultDocument
            {
                Success = report.Success,
                DryRun = report.DryRun,
                Writes = report,
                Plan = plan,
            };
            var json = CliJson.Serialize(result);
            if (options.JsonOutputPath is null)
            {
                ui.WriteJson(json);
                return report.Success ? 0 : 1;
            }

            if (!JsonReportFile.TryWrite(options.JsonOutputPath, json, ui, out writtenPath))
            {
                return 1;
            }
        }

        PrintPlan(ui, plan);
        PrintBuildOutcome(ui, plan, report);
        if (writtenPath is not null)
        {
            ui.Section("JSON");
            ui.KeyValue("Report", writtenPath);
        }

        if (options.Verbose)
        {
            DoctorCommand.WriteLogs(ui, computation.Logs);
        }

        return report.Success ? 0 : 1;
    }

    private static async Task<PlanComputation> ComputePlanAsync(
        CommandOptions options,
        CancellationToken ct,
        string command)
    {
        var manager = BuiltInPlugins.CreateManager();
        var paths = CommandSupport.ResolvePaths(options, inspectGame: false);
        var modsResolution = ModsValidator.Resolve(paths.ModsRoots, ct);
        var modsScan = modsResolution.Scan;
        var logs = new LogCollector();

        var probeContext = CommandSupport.CreateProbeContext(options, paths, paths.OutputDir, logs);
        var probes = await manager.ProbeAllAsync(probeContext, ct).ConfigureAwait(false);

        var buildContext = CommandSupport.CreateBuildContext(options, paths, paths.OutputDir, logs);
        var contributions = await manager.ContributeAllAsync(buildContext, ct).ConfigureAwait(false);
        var analysisReports = ModAnalysisService.AnalyzeMods(modsResolution.Resolution.LoadOrder, options.Verbose, ct);

        var plan = BuildPlanBuilder.Build(
            options,
            paths,
            paths.OutputDir,
            command,
            manager,
            probes,
            contributions,
            modsScan,
            modsResolution,
            analysisReports);
        return new PlanComputation(plan, paths, modsScan, logs);
    }

    private static void PrintPlan(ConsoleUi ui, BuildPlanDto plan)
    {
        var subtitle = plan.Command switch
        {
            "build" => plan.DryRun ? "build plan (dry run - nothing written)" : "build plan",
            _ => "read-only plan",
        };
        ui.Title($"{CliInfo.Name} {plan.Command}", subtitle);

        ui.Section("Inputs");
        ui.KeyValues(
        [
            ("Output directory", plan.OutputDir),
            ("Work directory", plan.Workdir),
            ("Version", plan.Version),
            ("Stage scripts", $"{plan.StageScripts} (canonical repository scripts)"),
            ("Repository root", plan.RepoRoot),
            ("Renderer", plan.Renderer),
            ("Game path", plan.GamePath),
            ("Mods roots", plan.ModsRoots.Length == 0 ? null : string.Join(", ", plan.ModsRoots)),
            ("Switch-Smapi root", plan.SwitchSmapiRoot),
            ("Switch-Smapi bin", plan.SwitchSmapiBinDir),
            ("Overlay directory", plan.OverlayDir),
            ("Allow missing overlay", plan.AllowMissingOverlay ? "yes" : "no"),
            ("Zip package", plan.Zip ? "yes" : "no"),
            ("Patcher DLL", plan.PatcherDll),
            ("Dry run", plan.DryRun ? "yes" : "no"),
        ]);

        ui.Section("Game");
        if (plan.Game.RequestedPath is null)
        {
            ui.Line($"  {ui.Dim("No game path supplied.")}");
        }
        else
        {
            ui.KeyValues(
            [
                ("Path", plan.Game.ResolvedPath ?? plan.Game.RequestedPath),
                ("Valid", plan.Game.IsValid ? ui.Green("yes") : ui.Red("no")),
                ("Detected version", plan.Game.DetectedVersion ?? ui.Dim("<unknown>")),
                ("Checks", $"{plan.Game.Checks.Count(static check => check.Present)}/{plan.Game.Checks.Length} present"),
            ]);
        }

        ui.Section("Mods");
        ui.KeyValues(
        [
            ("Roots", plan.Mods.Roots.Length == 0 ? ui.Dim("<none>") : string.Join(", ", plan.Mods.Roots)),
            ("Entries", plan.Mods.TotalEntries.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Manifests", plan.Mods.ManifestCount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Missing manifests", plan.Mods.MissingManifestCount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Invalid manifests", plan.Mods.InvalidManifestCount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Content packs", plan.Mods.ContentPackCount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Resolved", plan.Mods.Resolved is null
                ? ui.Dim("<not computed>")
                : plan.Mods.Resolved.Value ? ui.Green("yes") : ui.Red("no")),
            ("Loaded mods", (plan.Mods.Counts?.LoadedMods ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Skipped mods", (plan.Mods.Counts?.SkippedMods ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Dependency errors", plan.Mods.DependencyErrors.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ]);

        AnalysisOutput.PrintSummary(ui, plan.Analysis.Summary);

        if (plan.Plugins.Length > 0)
        {
            ui.Section("Plugins");
            var rows = plan.Plugins
                .Select(static plugin =>
                {
                    var present = plugin.RequiredArtifacts.Count(static artifact => artifact.Present);
                    return new[]
                    {
                        plugin.Id,
                        plugin.Status.ToUpperInvariant(),
                        plugin.Version,
                        plugin.DetectedSwitchSmapiVersion ?? "-",
                        plugin.UpstreamSmapiVersion ?? "-",
                        $"{present}/{plugin.RequiredArtifacts.Length}",
                    };
                })
                .ToList();
            ui.Table(
                ["ID", "STATUS", "VERSION", "SWITCH-SMAPI", "UPSTREAM SMAPI", "ARTIFACTS"],
                rows,
                [16, 12, 9, 14, 14, 10],
                (rowIndex, columnIndex) => columnIndex == 1 ? ConsoleUi.StatusStyle(rowIndex < rows.Count ? rows[rowIndex][1] : null) : null);
        }

        ui.Section("EmbeddedPluginMode");
        ui.Line($"  {plan.EmbeddedPluginMode.Summary}");
        ui.KeyValues(
        [
            ("Mode", plan.EmbeddedPluginMode.Enabled ? plan.EmbeddedPluginMode.Mode : "disabled"),
            ("RequiresAtmosphereExefs", plan.EmbeddedPluginMode.RequiresAtmosphereExefs.ToString().ToLowerInvariant()),
            ("RequiresSubsdk9", plan.EmbeddedPluginMode.RequiresSubsdk9.ToString().ToLowerInvariant()),
            ("RequiresMainNpdm", plan.EmbeddedPluginMode.RequiresMainNpdm.ToString().ToLowerInvariant()),
            ("RequiresAtmosphere", plan.EmbeddedPluginMode.RequiresAtmosphere.ToString().ToLowerInvariant()),
        ]);
        foreach (var note in plan.EmbeddedPluginMode.Notes)
        {
            ui.Bullet(note);
        }

        if (plan.Contributions.Length > 0)
        {
            ui.Section("Contributions");
            foreach (var contribution in plan.Contributions)
            {
                ui.Line($"  {ui.Bold($"[{contribution.Stage}]")} {contribution.PluginId}/{contribution.Id}: {contribution.Title}");
                if (!string.IsNullOrEmpty(contribution.Description))
                {
                    ui.Line($"    {ui.Dim(contribution.Description)}");
                }

                foreach (var file in contribution.Files)
                {
                    if (file.Kind == "generate")
                    {
                        ui.Line($"    {ui.Cyan("generate")} {file.TargetPath}");
                    }
                    else
                    {
                        var source = file.Available && !string.IsNullOrWhiteSpace(file.SourcePath) ? file.SourcePath : ui.Yellow("<source missing>");
                        ui.Line($"    {ui.Cyan("copy")}     {file.TargetPath} <- {source}");
                    }
                }

                foreach (var tool in contribution.Tools)
                {
                    var arguments = tool.Arguments.Length == 0 ? string.Empty : " " + string.Join(' ', tool.Arguments);
                    ui.Line($"    {ui.Cyan("tool")}     {tool.Executable}{arguments}");
                }

                foreach (var invocation in contribution.MsBuildInvocations)
                {
                    ui.Line($"    {ui.Cyan("msbuild")}  {invocation.ProjectPath} -t:{invocation.Target} -p:Configuration={invocation.Configuration}");
                }

                foreach (var pair in contribution.EnvironmentVariables)
                {
                    ui.Line($"    {ui.Cyan("env")}      {pair.Key}={pair.Value}");
                }
            }
        }

        ui.Section("Stages");
        ui.Line($"  Wrappers invoke the canonical repository scripts ({plan.StageScripts}); see Stages[].Command in the plan JSON.");
        var stageRows = plan.Stages
            .Select(static stage => new[]
            {
                stage.Order.ToString(System.Globalization.CultureInfo.InvariantCulture),
                stage.Name,
                stage.ScriptPath,
                stage.CanonicalScript,
                stage.ContributionIds.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
                stage.Placeholder ? "placeholder" : "canonical wrapper",
            })
            .ToList();
        ui.Table(["#", "STAGE", "WRAPPER", "CANONICAL SCRIPT", "CONTRIBUTIONS", "STATUS"], stageRows, [2, 10, 18, 25, 14, 17]);

        if (plan.Warnings.Length > 0)
        {
            ui.Section($"Warnings ({plan.Warnings.Length})");
            foreach (var warning in plan.Warnings)
            {
                ui.Line($"  {ui.Yellow($"warning[{warning.Code}]:")} {warning.Message}");
            }
        }

        if (plan.Errors.Length > 0)
        {
            ui.Section($"Errors ({plan.Errors.Length})");
            foreach (var error in plan.Errors)
            {
                ui.Line($"  {ui.Red($"error[{error.Code}]:")} {error.Message}");
            }
        }

        ui.Blank();
        if (plan.Success)
        {
            ui.Success($"Plan generated successfully ({plan.Stages.Length} stages, {plan.Contributions.Length} contributions, {plan.Warnings.Length} warning(s)).");
        }
        else
        {
            ui.Line(ui.Red($"Plan failed with {plan.Errors.Length} error(s)."));
        }
    }

    private static void PrintBuildOutcome(ConsoleUi ui, BuildPlanDto plan, BuildWriteReportDto report)
    {
        if (report.DryRun)
        {
            ui.Section("Dry run");
            ui.Line($"  No files were written. {report.PlannedFiles.Length} file(s) would be created under {report.OutputDir}:");
            foreach (var file in report.PlannedFiles)
            {
                ui.Bullet(file);
            }

            if (report.SkippedFiles.Length > 0)
            {
                ui.Blank();
                ui.Line($"  {ui.Yellow("Skipped copies:")} {report.SkippedFiles.Length}");
                foreach (var skipped in report.SkippedFiles)
                {
                    ui.Bullet($"{skipped.TargetPath} ({skipped.Reason})");
                }
            }

            if (!report.Success)
            {
                ui.Blank();
                ui.Line(ui.Red("Dry run reported errors; see the plan errors above."));
            }

            return;
        }

        ui.Section("Output");
        var planFullPath = report.PlanPath is null ? null : Path.Combine(report.OutputDir, report.PlanPath);
        ui.KeyValues(
        [
            ("Output directory", report.OutputDir),
            ("Build plan", planFullPath),
            ("Stage scripts", report.StageScripts.Length == 0 ? null : string.Join(", ", report.StageScripts)),
            ("Files written", $"{report.WrittenFiles.Length} ({report.CopiedFiles.Length} copied, {report.GeneratedFiles.Length} generated)"),
        ]);

        if (report.SkippedFiles.Length > 0)
        {
            ui.Blank();
            ui.Line($"  {ui.Yellow("Skipped files:")} {report.SkippedFiles.Length}");
            foreach (var skipped in report.SkippedFiles)
            {
                ui.Bullet($"{skipped.TargetPath}: {skipped.Reason}");
            }
        }

        var extraErrors = report.Errors.Length > plan.Errors.Length
            ? report.Errors[plan.Errors.Length..]
            : [];
        if (extraErrors.Length > 0)
        {
            ui.Section("Build errors");
            foreach (var error in extraErrors)
            {
                ui.Line($"  {ui.Red("error:")} {error}");
            }
        }

        var extraWarnings = report.Warnings.Length > plan.Warnings.Length
            ? report.Warnings[plan.Warnings.Length..]
            : [];
        if (extraWarnings.Length > 0)
        {
            ui.Section("Build warnings");
            foreach (var warning in extraWarnings)
            {
                ui.Line($"  {ui.Yellow("warning:")} {warning}");
            }
        }

        ui.Blank();
        if (report.Success)
        {
            ui.Success($"Build scaffold written to {report.OutputDir} ({report.WrittenFiles.Length} file(s), {report.SkippedFiles.Length} skipped). Stage wrappers invoke {plan.StageScripts}.");
        }
        else
        {
            ui.Line(ui.Red($"Build finished with {report.Errors.Length} error(s)."));
        }
    }
}
