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
        var outWriter = stdout ?? Console.Out;
        var errWriter = stderr ?? Console.Error;

        // Hidden macOS/Linux release-bundle helper: extract the embedded runtime payload and exit.
        if (ReleasePayloadBootstrap.TryHandleExtractRuntimeCommand(args, outWriter, errWriter, out var extractExitCode))
        {
            return extractExitCode;
        }

        // Release binaries with an embedded payload extract it to the portable per-user runtime cache
        // and set STARDEWMAPI_NX_ROOT before any command runs (unless the user overrode the variable).
        // Progress goes to stderr so JSON output on stdout stays parseable.
        ReleasePayloadBootstrap.TryApplyEmbeddedRuntime(args, line => errWriter.WriteLine(line));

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
        try
        {
            return await DispatchAsync(options, ui, errWriter, ct).ConfigureAwait(false);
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

    private static async Task<int> DispatchAsync(CommandOptions options, ConsoleUi ui, TextWriter errWriter, CancellationToken ct)
    {
        switch (options.Command)
        {
            case "help":
                ui.Line(HelpText.ForTopic(options.HelpTopic));
                return 0;
            case "version":
                return VersionCommand.Execute(options, ui);
            case "provision":
            case "setup":
                return await ProvisionCommand.ExecuteAsync(options, ui, ct).ConfigureAwait(false);
            case "doctor":
                await AutoProvisionAsync(options, ui, errWriter, ct).ConfigureAwait(false);
                return await DoctorCommand.ExecuteAsync(options, ui, ct).ConfigureAwait(false);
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
                await AutoProvisionAsync(options, ui, errWriter, ct).ConfigureAwait(false);
                return await PlanCommands.ExecuteBuildAsync(options, ui, ct).ConfigureAwait(false);
            case "nsp":
                return await NspCommand.ExecuteAsync(options, ui, ct).ConfigureAwait(false);
            default:
                ui.Error($"Unknown command '{options.Command}'.");
                ui.Line(HelpText.General);
                return 2;
        }
    }

    /// <summary>
    /// Runs tool provisioning before doctor/build for release binaries with an embedded payload
    /// (never for tests/checkouts unless STARDEWMAPI_NX_PROVISION=1). Failures are logged and do
    /// not abort the command; doctor/build report the remaining problems themselves.
    /// </summary>
    private static async Task AutoProvisionAsync(CommandOptions options, ConsoleUi ui, TextWriter errorWriter, CancellationToken ct)
    {
        if (!ToolProvisioner.ShouldAutoProvision(options.Command, options.DryRun, typeof(CliApplication).Assembly))
        {
            return;
        }

        var context = ToolProvisioner.CreateCurrentContext(RepoLocator.FindRepositoryRoot());
        Action<string> log = options.Json ? line => errorWriter.WriteLine(line) : ui.Line;
        if (!options.Json)
        {
            ui.Section("Tool provisioning");
        }

        try
        {
            await ToolProvisioner.RunAsync(context, new SystemProvisionHost(), log, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Net.Http.HttpRequestException)
        {
            log($"{ToolProvisioner.Tag} provisioning failed: {ex.Message}");
        }

        if (!options.Json)
        {
            ui.Line();
        }
    }
}
