using System.Security;
using System.Text;

namespace StardewMAPI.Nx.Cli;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or SecurityException)
        {
            // Keep the default console encoding when UTF-8 cannot be configured.
        }

        var parseResult = ArgumentParser.Parse(args);
        if (!parseResult.IsSuccess)
        {
            var noColor = args.Contains("--no-color", StringComparer.OrdinalIgnoreCase);
            var errorUi = new ConsoleUi(noColor);
            errorUi.Error(parseResult.Error ?? "Invalid arguments.");
            errorUi.Line($"Run '{CliInfo.Name} --help' for usage.");
            return 2;
        }

        var options = parseResult.GetValueOrThrow();
        var ui = new ConsoleUi(options.NoColor);

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cts.Cancel();
        };
        Console.CancelKeyPress += handler;
        try
        {
            return await DispatchAsync(options, ui, cts.Token).ConfigureAwait(false);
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
                ui.WriteJson(CliJson.Serialize(new ErrorDocument
                {
                    Success = false,
                    Errors = [new WarningDto { Code = "UNEXPECTED_ERROR", Message = ex.Message, Severity = "error" }],
                }));
            }

            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= handler;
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
            case "plugin.list":
                return await PluginCommands.ExecuteListAsync(options, ui, ct).ConfigureAwait(false);
            case "plugin.probe":
                return await PluginCommands.ExecuteProbeAsync(options, ui, ct).ConfigureAwait(false);
            case "plan":
                return await PlanCommands.ExecutePlanAsync(options, ui, ct).ConfigureAwait(false);
            case "build":
                return await PlanCommands.ExecuteBuildAsync(options, ui, ct).ConfigureAwait(false);
            default:
                ui.Error($"Unknown command '{options.Command}'.");
                ui.Line(HelpText.General);
                return 2;
        }
    }
}
