using StardewMAPI.Nx.Plugins.Abstractions;
using StardewMAPI.Nx.Plugins.SwitchSmapi;

namespace StardewMAPI.Nx.Cli;

internal static class PluginCommands
{
    public static Task<int> ExecuteListAsync(CommandOptions options, ConsoleUi ui, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var manager = BuiltInPlugins.CreateManager();
        var descriptors = manager.Describe();

        if (options.Json)
        {
            var document = new PluginListDocument
            {
                Plugins = [.. descriptors.Select(DtoMapper.ToDto)],
            };
            ui.WriteJson(CliJson.Serialize(document));
            return Task.FromResult(0);
        }

        ui.Title($"{CliInfo.Name} plugin list", "Built-in plugins (static registration, no dynamic assembly loading)");
        ui.Section("Plugins");
        var rows = descriptors
            .Select(static descriptor => new[] { descriptor.Id, descriptor.DisplayName, descriptor.Version, descriptor.Description })
            .ToList();
        ui.Table(["ID", "NAME", "VERSION", "DESCRIPTION"], rows, [16, 30, 9, 90]);
        return Task.FromResult(0);
    }

    public static async Task<int> ExecuteProbeAsync(CommandOptions options, ConsoleUi ui, CancellationToken ct)
    {
        var manager = BuiltInPlugins.CreateManager();
        var paths = CommandSupport.ResolvePaths(options, inspectGame: false);
        var logs = new LogCollector();
        var context = CommandSupport.CreateProbeContext(options, paths, paths.OutputDir, logs);

        IReadOnlyList<PluginProbeResult> results;
        if (options.PluginId is not null)
        {
            var probe = await manager.ProbeAsync(options.PluginId, context, ct).ConfigureAwait(false);
            if (!probe.IsSuccess)
            {
                var error = probe.Error ?? "Unknown plugin.";
                ui.Error(error);
                if (options.Json)
                {
                    ui.WriteJson(CliJson.Serialize(new ErrorDocument
                    {
                        Success = false,
                        Errors = [new WarningDto { Code = "PLUGIN_NOT_FOUND", Message = error, Severity = "error" }],
                    }));
                }

                return 1;
            }

            results = [probe.GetValueOrThrow()];
        }
        else
        {
            results = await manager.ProbeAllAsync(context, ct).ConfigureAwait(false);
        }

        var success = results.All(static result => result.Status != ProbeStatus.Unavailable && result.Errors.Count == 0);

        if (options.Json)
        {
            var document = new PluginProbeDocument
            {
                Probes = [.. results.Select(result => DtoMapper.ToDto(result, manager.Find(result.PluginId)))],
                Logs = [.. logs.Entries.Select(DtoMapper.ToDto)],
            };
            ui.WriteJson(CliJson.Serialize(document));
            return success ? 0 : 1;
        }

        ui.Title($"{CliInfo.Name} plugin probe", $"{results.Count} plugin(s) probed");
        foreach (var result in results)
        {
            PrintProbe(ui, result, manager.Find(result.PluginId), options.Verbose);
        }

        if (options.Verbose)
        {
            DoctorCommand.WriteLogs(ui, logs);
        }

        return success ? 0 : 1;
    }

    internal static void PrintProbe(ConsoleUi ui, PluginProbeResult result, IGameBuildPlugin? plugin, bool verbose)
    {
        ui.Section($"Plugin: {result.DisplayName} ({result.PluginId}) v{result.PluginVersion}");
        if (!string.IsNullOrEmpty(plugin?.Description))
        {
            ui.Line(ui.Dim(plugin.Description));
        }

        var statusText = result.Status switch
        {
            ProbeStatus.Ready => "ready",
            ProbeStatus.Degraded => "degraded",
            ProbeStatus.Unavailable => "unavailable",
            _ => "unknown",
        };
        var statusColor = result.Status switch
        {
            ProbeStatus.Ready => "32",
            ProbeStatus.Degraded => "33",
            _ => "31",
        };

        var pairs = new List<(string Key, string? Value)>
        {
            ("Status", ui.Style(statusText, statusColor)),
            ("Is ready", result.IsReady ? ui.Green("yes") : ui.Red("no")),
            ("Artifacts complete", result.ArtifactsComplete ? ui.Green("yes") : ui.Yellow("no")),
            ("Switch-Smapi root", result.SwitchSmapiRoot ?? ui.Dim("<not found>")),
            ("Switch-Smapi version", result.DetectedSwitchSmapiVersion ?? ui.Dim("<unknown>")),
            ("Upstream SMAPI version", result.UpstreamSmapiVersion ?? ui.Dim("<unknown>")),
        };
        if (result.UpstreamCommit is not null)
        {
            pairs.Add(("Upstream commit", result.UpstreamCommit));
        }

        if (plugin is SwitchSmapiPlugin switchSmapiPlugin)
        {
            var config = switchSmapiPlugin.EmbeddedConfig;
            pairs.Add(("Embedded plugin mode", config.EmbeddedPluginMode.Enabled
                ? $"{config.EmbeddedPluginMode.Mode} (RequiresAtmosphereExefs={config.RequiresAtmosphereExefs.ToString().ToLowerInvariant()}, RequiresSubsdk9={config.RequiresSubsdk9.ToString().ToLowerInvariant()})"
                : "disabled"));
        }

        ui.KeyValues(pairs);

        if (result.RequiredArtifacts.Count > 0)
        {
            ui.Section("Required artifacts");
            var rows = new List<string[]>();
            foreach (var artifact in result.RequiredArtifacts)
            {
                var status = artifact.IsPresent ? "OK" : artifact.Required ? "MISSING" : "OPTIONAL";
                rows.Add(
                [
                    status,
                    artifact.Name,
                    DtoMapper.ToRoleName(artifact.Role),
                    artifact.Version ?? string.Empty,
                    ConsoleUi.FormatBytes(artifact.SizeBytes),
                    artifact.Location ?? artifact.Note ?? string.Empty,
                ]);
            }

            ui.Table(
                ["STATUS", "ARTIFACT", "ROLE", "VERSION", "SIZE", "LOCATION / NOTE"],
                rows,
                [8, 38, 18, 10, 9, 85],
                (rowIndex, columnIndex) => columnIndex == 0 ? ConsoleUi.StatusStyle(rowIndex < rows.Count ? rows[rowIndex][0] : null) : null);
        }

        if (plugin is SwitchSmapiPlugin switchPlugin && (verbose || result.Status != ProbeStatus.Ready))
        {
            var mode = switchPlugin.EmbeddedConfig.EmbeddedPluginMode;
            ui.Section("EmbeddedPluginMode notes");
            ui.Line($"  {mode.Summary}");
            if (verbose)
            {
                foreach (var note in mode.Notes)
                {
                    ui.Bullet(note);
                }

                if (mode.DisabledAtmosphereFeatures.Count > 0)
                {
                    ui.Line(ui.Dim("  Disabled Atmosphere features:"));
                    foreach (var feature in mode.DisabledAtmosphereFeatures)
                    {
                        ui.Bullet(feature);
                    }
                }
            }
        }

        if (result.Warnings.Count > 0)
        {
            ui.Section("Warnings");
            foreach (var warning in result.Warnings)
            {
                ui.Line($"  {ui.Yellow($"warning[{warning.Code}]:")} {warning.Message}");
            }
        }

        if (result.Errors.Count > 0)
        {
            ui.Section("Errors");
            foreach (var error in result.Errors)
            {
                ui.Error($"[{error.Code}] {error.Message}");
            }
        }
    }
}
