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
            return await DispatchAsync(options, ui, ct).ConfigureAwait(false);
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

    private static async Task<int> DispatchAsync(CommandOptions options, ConsoleUi ui, CancellationToken ct)
    {
        switch (options.Command)
        {
            case "help":
                ui.Line(HelpText.ForTopic(options.HelpTopic));
                return 0;
            case "version":
                return VersionCommand.Execute(options, ui);
            case "doctor":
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
                return await PlanCommands.ExecuteBuildAsync(options, ui, ct).ConfigureAwait(false);
            case "nsp":
                return await NspCommand.ExecuteAsync(options, ui, ct).ConfigureAwait(false);
            default:
                ui.Error($"Unknown command '{options.Command}'.");
                ui.Line(HelpText.General);
                return 2;
        }
    }
}
