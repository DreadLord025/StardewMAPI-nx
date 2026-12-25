using System.Text.Json;

namespace StardewMAPI.Nx.Cli;

/// <summary>
/// <c>stardewmapi-nx provision</c> (alias <c>setup</c>): explicitly detects and auto-provisions the
/// missing host tools into the portable per-user tools directory. <c>doctor</c> and <c>build</c>
/// run the same provisioning automatically when started from the release binary.
/// </summary>
internal static class ProvisionCommand
{
    public static async Task<int> ExecuteAsync(CommandOptions options, ConsoleUi ui, CancellationToken ct)
    {
        var context = ToolProvisioner.CreateCurrentContext(RepoLocator.FindRepositoryRoot());
        void Log(string line)
        {
            if (!options.Json)
            {
                ui.Line(line);
            }
        }

        if (!options.Json)
        {
            ui.Title($"{CliInfo.Name} provision", "Detect and auto-provision missing host tools");
            ui.Section("Provisioning");
            ui.KeyValues(
            [
                ("Support dir", context.Paths.SupportRoot),
                ("Tools dir", context.Paths.ToolsRoot),
                ("Platform", $"{(context.IsMacOS ? "macOS" : context.IsWindows ? "Windows" : "Linux")} {context.Arch}"),
                ("Runtime root", context.RuntimeRoot ?? "(not found)"),
            ]);
            ui.Line();
        }

        var report = await ToolProvisioner
            .RunAsync(context, new SystemProvisionHost(), Log, ct)
            .ConfigureAwait(false);

        if (options.Json)
        {
            ui.WriteJson(JsonSerializer.Serialize(new
            {
                success = report.Success,
                supportDir = context.Paths.SupportRoot,
                toolsDir = context.Paths.ToolsRoot,
                steps = report.Steps,
                log = report.LogLines,
            }));
            return report.Success ? 0 : 1;
        }

        ui.Section("Summary");
        ui.Table(
            ["TOOL", "STATUS", "DETAILS"],
            [.. report.Steps.Select(static step => new[] { step.Title, step.Status.ToUpperInvariant(), step.Message })],
            [32, 12, 80],
            (rowIndex, columnIndex) => columnIndex != 1
                ? null
                : report.Steps[rowIndex].Status switch
                {
                    "present" or "provisioned" => "32",
                    "skipped" => "90",
                    "manual" => "33",
                    "failed" => "31",
                    _ => null,
                });
        ui.Line();
        ui.KeyValue("Tools dir", context.Paths.ToolsRoot);
        ui.KeyValue("Downloads", context.Paths.DownloadsRoot);
        ui.Line(report.Success
            ? ui.Green("All required tools and runtime files are ready.")
            : ui.Yellow("Some items still need attention; follow the manual steps in the log above and re-run 'provision'."));
        return report.Success ? 0 : 1;
    }
}
