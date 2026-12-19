using System.Reflection;
using System.Runtime.InteropServices;
using StardewMAPI.Nx.Analyzer;
using StardewMAPI.Nx.Core;

namespace StardewMAPI.Nx.Cli;

internal static class VersionCommand
{
    public static int Execute(CommandOptions options, ConsoleUi ui)
    {
        var manager = BuiltInPlugins.CreateManager();
        var plugins = manager.Describe().Select(DtoMapper.ToDto).ToArray();
        var libraries = new[]
        {
            new LibraryInfoDto
            {
                Id = "core",
                Name = typeof(StardewNxInspector).Assembly.GetName().Name ?? "StardewMAPI.Nx.Core",
                Version = GetAssemblyVersion(typeof(StardewNxInspector).Assembly),
            },
            new LibraryInfoDto
            {
                Id = "analyzer",
                Name = typeof(ModAnalyzer).Assembly.GetName().Name ?? "StardewMAPI.Nx.Analyzer",
                Version = GetAssemblyVersion(typeof(ModAnalyzer).Assembly),
            },
        };

        if (options.Json)
        {
            var document = new VersionDocument
            {
                Runtime = RuntimeInformation.FrameworkDescription,
                OS = RuntimeInformation.OSDescription,
                Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                Libraries = libraries,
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

        ui.Section("Libraries");
        var libraryRows = libraries
            .Select(static library => new[] { library.Id, library.Version, library.Name })
            .ToList();
        ui.Table(["ID", "VERSION", "ASSEMBLY"], libraryRows, [12, 12, 40]);

        ui.Section("Plugins");
        var rows = plugins
            .Select(static plugin => new[] { plugin.Id, plugin.Version, plugin.DisplayName, plugin.Description })
            .ToList();
        ui.Table(["ID", "VERSION", "NAME", "DESCRIPTION"], rows, [16, 9, 30, 90]);
        return 0;
    }

    private static string GetAssemblyVersion(Assembly assembly)
    {
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plusIndex = informational.IndexOf('+', StringComparison.Ordinal);
            return plusIndex >= 0 ? informational[..plusIndex] : informational;
        }

        return assembly.GetName().Version?.ToString() ?? "unknown";
    }
}
