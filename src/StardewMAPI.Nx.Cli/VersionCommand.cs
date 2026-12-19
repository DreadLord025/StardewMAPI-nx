using System.Runtime.InteropServices;

namespace StardewMAPI.Nx.Cli;

internal static class VersionCommand
{
    public static int Execute(CommandOptions options, ConsoleUi ui)
    {
        var manager = BuiltInPlugins.CreateManager();
        var plugins = manager.Describe().Select(DtoMapper.ToDto).ToArray();

        if (options.Json)
        {
            var document = new VersionDocument
            {
                Runtime = RuntimeInformation.FrameworkDescription,
                OS = RuntimeInformation.OSDescription,
                Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                Plugins = plugins,
            };
            ui.WriteJson(CliJson.Serialize(document));
            return 0;
        }

        ui.Title($"{CliInfo.Name} {CliInfo.Version}", CliInfo.Description);
        ui.Blank();
        ui.KeyValues(
        [
            ("Runtime", $"{RuntimeInformation.FrameworkDescription} ({Environment.Version})"),
            ("Framework", "net11.0"),
            ("OS", RuntimeInformation.OSDescription),
            ("Architecture", RuntimeInformation.ProcessArchitecture.ToString()),
        ]);

        ui.Section("Plugins");
        var rows = plugins
            .Select(static plugin => new[] { plugin.Id, plugin.Version, plugin.DisplayName, plugin.Description })
            .ToList();
        ui.Table(["ID", "VERSION", "NAME", "DESCRIPTION"], rows, [16, 9, 30, 90]);
        return 0;
    }
}
