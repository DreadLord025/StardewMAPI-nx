namespace StardewMAPI.Nx.Cli;

/// <summary>
/// Testable CLI entry point: parses arguments, dispatches commands and writes to the supplied
/// writers instead of touching <see cref="Console"/> directly.
/// </summary>
internal static class CliApplication
{
    public static async Task<int> ExecuteAsync(
        string[] args,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        CancellationToken ct = default)
    {
        var output = stdout ?? Console.Out;
        var error = stderr ?? Console.Error;
        var assembly = typeof(CliApplication).Assembly;

        // Hidden headless switch: extract the embedded release payload to <dir> and exit.
        if (RuntimeBootstrap.TryHandleExtractRuntime(args, assembly, output, error, out var extractExitCode))
        {
            return extractExitCode;
        }

        var parseResult = ArgumentParser.Parse(args);
        if (!parseResult.IsSuccess)
        {
            var noColor = args.Contains("--no-color", StringComparer.OrdinalIgnoreCase);
            var errorUi = new ConsoleUi(noColor, stdout, stderr);
            errorUi.Error(parseResult.Error ?? "Invalid arguments.");
            errorUi.Line($"Run '{CliInfo.Name} --help' for usage.");
            return 2;
        }

        var options = parseResult.GetValueOrThrow();
        var ui = new ConsoleUi(options.NoColor, stdout, stderr);

        // Single-file release exe: extract the embedded repo-like runtime payload (once, cached in
        // the per-user data dir) and use it as STARDEWMAPI_NX_ROOT. Help/version never need it.
        if (RuntimeBootstrap.ShouldBootstrap(args) && !RuntimeBootstrap.EnsureEmbeddedRuntime(assembly, error, out var runtimeError))
        {
            ui.Error(runtimeError);
            return 1;
        }

        try
        {
            return await DispatchAsync(options, ui, error, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            ui.Error("Operation cancelled.");
            return 130;
        }
        catch (Exception ex)
        {
            ui.Error($"Unexpected failure: {ex.Message}");
            if (options.Verbose)
            {
                ui.Line(ex.ToString());
            }

            if (options.Json)
            {
                var json = CliJson.Serialize(new ErrorDocument
                {
                    Success = false,
                    Errors = [new WarningDto { Code = "UNEXPECTED_ERROR", Message = ex.Message, Severity = "error" }],
                });
                if (options.JsonOutputPath is not null)
                {
                    JsonReportFile.TryWrite(options.JsonOutputPath, json, ui, out _);
                }
                else
                {
                    ui.WriteJson(json);
                }
            }

            return 1;
        }
    }

    private static async Task<int> DispatchAsync(CommandOptions options, ConsoleUi ui, TextWriter diagnostics, CancellationToken ct)
    {
        switch (options.Command)
        {
            case "help":
                ui.Line(HelpText.ForTopic(options.HelpTopic));
                return 0;
            case "version":
                return VersionCommand.Execute(options, ui);
            case "doctor":
            {
                await ProvisionBeforeAsync(options, diagnostics, needContainer: true, ct).ConfigureAwait(false);
                return await DoctorCommand.ExecuteAsync(options, ui, ct).ConfigureAwait(false);
            }
            case "provision":
            {
                var outcome = await ProvisionCommand.ExecuteAsync(options, diagnostics, ct).ConfigureAwait(false);
                return outcome.ExitCode;
            }
            case "game.inspect":
                return await GameCommands.ExecuteInspectAsync(options, ui, ct).ConfigureAwait(false);
            case "mods.inspect":
                return await GameCommands.ExecuteModsInspectAsync(options, ui, ct).ConfigureAwait(false);
            case "mods.validate":
                return await ModsValidateCommand.ExecuteAsync(options, ui, ct).ConfigureAwait(false);
            case "analyze":
                return await AnalyzeCommand.ExecuteAsync(options, ui, ct).ConfigureAwait(false);
            case "plugin.list":
                return await PluginCommands.ExecuteListAsync(options, ui, ct).ConfigureAwait(false);
            case "plugin.probe":
                return await PluginCommands.ExecuteProbeAsync(options, ui, ct).ConfigureAwait(false);
            case "plan":
                return await PlanCommands.ExecutePlanAsync(options, ui, ct).ConfigureAwait(false);
            case "build":
            {
                if (!options.DryRun)
                {
                    // Only require a container when a selected build stage will actually run inside Docker.
                    var needContainer = !string.Equals(options.DockerMode, "never", StringComparison.OrdinalIgnoreCase);
                    if (needContainer && !string.Equals(options.DockerMode, "always", StringComparison.OrdinalIgnoreCase))
                    {
                        var repoRoot = RepoLocator.FindRepositoryRoot();
                        var scriptsDir = CommandSupport.ResolveOptionalPath(options.ScriptsDir) ??
                                         (repoRoot is null ? null : Path.Combine(repoRoot, "scripts"));
                        var usesAnyDockerStage = new[] { "aot", "link", "nsp" }
                            .Where(stage => stage != "nsp" || options.Nsp)
                            .Any(stage => BuildOrchestrator.ShouldUseDocker(options, stage, repoRoot, scriptsDir));
                        needContainer = usesAnyDockerStage;
                    }

                    var outcome = await ProvisionBeforeAsync(options, diagnostics, needContainer, ct).ConfigureAwait(false);
                    if (!outcome.Succeeded)
                    {
                        ui.Error(outcome.ExitCode == 3
                            ? "Required host tools are missing and could not be provisioned automatically; fix the items above and re-run."
                            : "Automatic tool provisioning failed; fix the problem above and re-run.");
                        return outcome.ExitCode;
                    }
                }

                return await PlanCommands.ExecuteBuildAsync(options, ui, ct).ConfigureAwait(false);
            }
            case "nsp":
                return await NspCommand.ExecuteAsync(options, ui, ct).ConfigureAwait(false);
            default:
                ui.Error($"Unknown command '{options.Command}'.");
                ui.Line(HelpText.General);
                return 2;
        }
    }

    private static async Task<ProvisionOutcome> ProvisionBeforeAsync(CommandOptions options, TextWriter diagnostics, bool needContainer, CancellationToken ct)
    {
        if (options.NoProvision ||
            !ToolProvisioner.ShouldAutoProvision(options.Command, options.DryRun, typeof(CliApplication).Assembly))
        {
            return new ProvisionOutcome(0);
        }

        return await ProvisionCommand.ExecuteAsync(options, diagnostics, ct, needContainer).ConfigureAwait(false);
    }
}
