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
        var prePaths = CommandSupport.ResolvePaths(options, inspectGame: false);
        if (!options.DryRun)
        {
            // Never leave a previous build's success manifest readable for a cancelled new run.
            try
            {
                var staleManifest = Path.Combine(prePaths.OutputDir, "build-manifest.json");
                if (File.Exists(staleManifest))
                {
                    File.Delete(staleManifest);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        PlanComputation computation;
        try
        {
            computation = await ComputePlanAsync(options, ct, "build").ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!options.DryRun)
            {
                var version = string.IsNullOrWhiteSpace(options.Version) ? CliInfo.Version : options.Version.Trim();
                await BuildOrchestrator.WriteCancelledBuildManifestAsync(prePaths.OutputDir, prePaths.Workdir, version).ConfigureAwait(false);
            }

            throw;
        }

        var plan = computation.Plan;

        if (options.DryRun)
        {
            var report = await BuildPlanExecutor.ExecuteAsync(plan, plan.OutputDir, dryRun: true, ct).ConfigureAwait(false);
            var manifest = BuildOrchestrator.CreateDryRunManifest(options, computation.Paths, plan);
            var dryRunSuccess = report.Success && manifest.Success;
            string? writtenPath = null;
            if (options.Json)
            {
                var result = new BuildResultDocument
                {
                    Success = dryRunSuccess,
                    DryRun = true,
                    Writes = report,
                    Plan = plan,
                    Manifest = manifest,
                };
                var json = CliJson.Serialize(result);
                if (options.JsonOutputPath is null)
                {
                    ui.WriteJson(json);
                    return dryRunSuccess ? 0 : 1;
                }

                if (!JsonReportFile.TryWrite(options.JsonOutputPath, json, ui, out writtenPath))
                {
                    return 1;
                }
            }

            PrintPlan(ui, plan);
            PrintDryRun(ui, manifest, report);
            if (writtenPath is not null)
            {
                ui.Section("JSON");
                ui.KeyValue("Report", writtenPath);
            }

            if (options.Verbose)
            {
                DoctorCommand.WriteLogs(ui, computation.Logs);
            }

            return dryRunSuccess ? 0 : 1;
        }

        if (!options.Json)
        {
            PrintPlan(ui, plan);
        }

        var (executed, exitCode) = await BuildOrchestrator
            .ExecuteAsync(options, computation.Paths, plan, ui, ct)
            .ConfigureAwait(false);

        var writes = new BuildWriteReportDto
        {
            DryRun = false,
            Success = executed.Success,
            OutputDir = executed.OutputDir,
            PlanPath = File.Exists(Path.Combine(executed.OutputDir, "build-plan.json")) ? "build-plan.json" : null,
            WrittenFiles =
            [
                .. new[] { "build-plan.json", "build-manifest.json" }
                    .Where(name => File.Exists(Path.Combine(executed.OutputDir, name))),
            ],
            Errors = [.. executed.Errors],
            Warnings = [.. executed.Warnings],
        };

        string? reportPath = null;
        if (options.Json)
        {
            var result = new BuildResultDocument
            {
                Success = executed.Success,
                DryRun = false,
                Writes = writes,
                Plan = plan,
                Manifest = executed,
            };
            var json = CliJson.Serialize(result);
            if (options.JsonOutputPath is null)
            {
                ui.WriteJson(json);
                return exitCode;
            }

            if (!JsonReportFile.TryWrite(options.JsonOutputPath, json, ui, out reportPath))
            {
                return 1;
            }
        }

        PrintBuildManifest(ui, executed, exitCode);
        if (reportPath is not null)
        {
            ui.Section("JSON");
            ui.KeyValue("Report", reportPath);
        }

        if (options.Verbose)
        {
            DoctorCommand.WriteLogs(ui, computation.Logs);
        }

        return exitCode;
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
            ("Content root", plan.ContentRoot ?? "disabled"),
            ("AOT mode", FormatAotMode(plan.AotMode)),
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

    private static void PrintDryRun(ConsoleUi ui, BuildManifestDto manifest, BuildWriteReportDto report)
    {
        ui.Section("Dry run");
        ui.Line($"  No files were written and no stage was executed. {report.PlannedFiles.Length} file(s) would be created under {report.OutputDir}.");
        if (manifest.ContentReaders.Mode == "generated" && manifest.ContentReaders.Command.Length > 0)
        {
            ui.Line($"  {ui.Cyan("content-readers")} (generated): {BuildOrchestrator.FormatCommand(manifest.ContentReaders.Command)}");
        }

        if (manifest.SaveSerialization.Mode == "generated" && manifest.SaveSerialization.Command.Length > 0)
        {
            ui.Line($"  {ui.Cyan("save-serialization")} (generated): {BuildOrchestrator.FormatCommand(manifest.SaveSerialization.Command)}");
        }

        PrintStageTable(ui, manifest.Stages);

        if (manifest.Warnings.Length > 0)
        {
            ui.Section($"Build warnings ({manifest.Warnings.Length})");
            foreach (var warning in manifest.Warnings)
            {
                ui.Line($"  {ui.Yellow("warning:")} {warning}");
            }
        }

        if (!report.Success)
        {
            ui.Blank();
            ui.Line(ui.Red("Dry run reported errors; see the plan errors above."));
        }
    }

    private static void PrintBuildManifest(ConsoleUi ui, BuildManifestDto manifest, int exitCode)
    {
        ui.Section("Build stages");
        PrintStageTable(ui, manifest.Stages);

        ui.Section("Output");
        var manifestPath = Path.Combine(manifest.OutputDir, "build-manifest.json");
        var planPath = Path.Combine(manifest.OutputDir, "build-plan.json");
        var outputRows = new List<(string Key, string? Value)>
        {
            ("Output directory", manifest.OutputDir),
            ("Build manifest", File.Exists(manifestPath) ? manifestPath : null),
            ("Build plan", File.Exists(planPath) ? planPath : null),
            ("Work directory", manifest.Workdir),
            ("Stage logs", Path.Combine(manifest.Workdir, "logs")),
            ("Version", manifest.Version),
            ("AOT mode", FormatAotMode(manifest.AotMode)),
            ("Mods present", manifest.ModsPresent ? (manifest.Bake ? "yes (baked)" : "yes (no bake)") : "no"),
            ("ContentReaders", manifest.ContentReaders.Mode == "skipped"
                ? "skipped"
                : $"{manifest.ContentReaders.Mode}: {manifest.ContentReaders.Path}"),
            ("SaveSerialization", manifest.SaveSerialization.Mode == "skipped"
                ? "skipped"
                : $"{manifest.SaveSerialization.Mode}: {manifest.SaveSerialization.Path}"),
        };
        if (manifest.Nsp is { Requested: true } nspInfo)
        {
            outputRows.Add(("NSP", nspInfo.Status is null
                ? nspInfo.TitleId
                : $"{nspInfo.Status}: {(nspInfo.NoContent == true ? "without Content; " : string.Empty)}{nspInfo.NspPath ?? "<not produced>"}"));
        }

        ui.KeyValues(outputRows);

        if (manifest.Artifacts.Length > 0)
        {
            ui.Blank();
            ui.Line($"  {ui.Bold("Artifacts:")}");
            foreach (var artifact in manifest.Artifacts)
            {
                ui.Bullet($"{artifact.Name}: {artifact.Path} ({artifact.Bytes} bytes, sha256 {artifact.Sha256})");
            }
        }

        var failed = manifest.Stages.FirstOrDefault(static stage => stage.Status == "failed");
        if (failed is not null)
        {
            ui.Section("Failed stage");
            ui.Line($"  {ui.Red($"{failed.Name}:")} {failed.Error}");
            if (failed.Log is not null)
            {
                ui.Line($"  Log: {failed.Log}");
            }

            foreach (var line in failed.Tail)
            {
                ui.Line($"  {line}");
            }
        }

        var extraWarnings = manifest.Warnings;
        if (extraWarnings.Length > 0)
        {
            ui.Section($"Build warnings ({extraWarnings.Length})");
            foreach (var warning in extraWarnings)
            {
                ui.Line($"  {ui.Yellow("warning:")} {warning}");
            }
        }

        if (manifest.Errors.Length > 0)
        {
            ui.Section($"Build errors ({manifest.Errors.Length})");
            foreach (var error in manifest.Errors)
            {
                ui.Line($"  {ui.Red("error:")} {error}");
            }
        }

        ui.Blank();
        if (manifest.Success)
        {
            ui.Success($"Build completed in {manifest.DurationMs} ms: {manifest.Stages.Count(static stage => stage.Status == "completed")} stage(s) ran, output in {manifest.OutputDir}.");
        }
        else
        {
            var failingStage = failed is not null
                ? $" (stage '{failed.Name}' exited {failed.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "n/a"})"
                : string.Empty;
            ui.Line(ui.Red($"Build failed with exit code {exitCode}{failingStage}."));
        }
    }

    private static string FormatAotMode(string? aotMode) =>
        string.Equals(aotMode, "optimized", StringComparison.OrdinalIgnoreCase)
            ? "optimized (LLVM AOT + generic-instance dedup)"
            : "fast (standard Mono AOT)";

    private static void PrintStageTable(ConsoleUi ui, IReadOnlyList<BuildStageResultDto> stages)
    {
        var rows = stages
            .OrderBy(static stage => stage.Order)
            .Select(static stage => new[]
            {
                stage.Order.ToString(System.Globalization.CultureInfo.InvariantCulture),
                stage.Name,
                stage.Status,
                stage.DurationMs > 0 ? $"{stage.DurationMs} ms" : "-",
                stage.SkipReason is not null
                    ? stage.SkipReason
                    : stage.Command.Length > 0 ? BuildOrchestrator.FormatCommand(stage.Command) : stage.Script,
            })
            .ToList();
        ui.Table(["#", "STAGE", "STATUS", "TIME", "COMMAND / REASON"], rows, [2, 8, 10, 10, 110], (rowIndex, columnIndex) =>
            columnIndex == 2 ? ConsoleUi.StatusStyle(rows[rowIndex][2]) : null);
    }
}
