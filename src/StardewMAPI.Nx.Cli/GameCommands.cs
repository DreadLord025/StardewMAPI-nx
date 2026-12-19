namespace StardewMAPI.Nx.Cli;

internal static class GameCommands
{
    public static Task<int> ExecuteInspectAsync(CommandOptions options, ConsoleUi ui, CancellationToken ct)
    {
        var game = GameInspector.Inspect(options.GamePath);
        var modsRoots = CommandSupport.ResolveModsRoots(options.ModsPaths, game);
        ModsScanResult? modsScan = modsRoots.Count > 0 ? ModsScanner.Scan(modsRoots, ct) : null;
        var missingModsRoot = modsScan is not null &&
                              modsScan.Warnings.Any(static warning => warning.StartsWith("Mods root not found:", StringComparison.Ordinal));
        var errors = new List<string>();
        errors.AddRange(game.Errors);
        if (modsScan is not null)
        {
            errors.AddRange(modsScan.Errors);
        }

        var success = game.IsValid && !missingModsRoot && errors.Count == 0;

        if (options.Json)
        {
            var document = new GameInspectDocument
            {
                Success = success,
                Game = DtoMapper.ToDto(game),
                Mods = modsScan is null ? null : DtoMapper.ToDto(modsScan),
                Errors = [.. errors],
            };
            ui.WriteJson(CliJson.Serialize(document));
            return Task.FromResult(success ? 0 : 1);
        }

        PrintGameInspection(ui, game);
        if (modsScan is not null)
        {
            PrintModsScan(ui, modsScan, "Mods");
        }

        if (options.Verbose)
        {
            ui.Section("Details");
            ui.KeyValue("Requested path", game.RequestedPath);
            ui.KeyValue("Resolved path", game.ResolvedPath);
            ui.KeyValue("Mods roots", modsRoots.Count == 0 ? null : string.Join(", ", modsRoots));
        }

        return Task.FromResult(success ? 0 : 1);
    }

    public static Task<int> ExecuteModsInspectAsync(CommandOptions options, ConsoleUi ui, CancellationToken ct)
    {
        var roots = CommandSupport.ResolveModsRoots(options.ModsPaths, null);
        var scan = ModsScanner.Scan(roots, ct);
        var missingRoot = scan.Warnings.Any(static warning => warning.StartsWith("Mods root not found:", StringComparison.Ordinal));
        var success = scan.Errors.Count == 0 && !missingRoot;

        if (options.Json)
        {
            var document = new ModsInspectDocument
            {
                Success = success,
                Mods = DtoMapper.ToDto(scan),
                Errors = [.. scan.Errors],
            };
            ui.WriteJson(CliJson.Serialize(document));
            return Task.FromResult(success ? 0 : 1);
        }

        PrintModsScan(ui, scan, "Mods");
        return Task.FromResult(success ? 0 : 1);
    }

    internal static void PrintGameInspection(ConsoleUi ui, GameInspection game)
    {
        ui.Title($"{CliInfo.Name} game inspect", game.ResolvedPath ?? game.RequestedPath ?? "<no path>");
        if (!game.IsValid)
        {
            ui.Section("Errors");
            foreach (var error in game.Errors)
            {
                ui.Error(error);
            }
        }

        ui.Section("Game");
        ui.KeyValues(
        [
            ("Path", game.ResolvedPath ?? game.RequestedPath),
            ("Exists", game.Exists ? ui.Green("yes") : ui.Red("no")),
            ("Valid", game.IsValid ? ui.Green("yes") : ui.Red("no")),
            ("Detected version", game.DetectedVersion ?? ui.Dim("<unknown>")),
            ("Version source", game.VersionSource ?? ui.Dim("<unknown>")),
        ]);

        ui.Section("Checks");
        var rows = new List<string[]>();
        foreach (var check in game.Checks)
        {
            var status = check.Present ? "PRESENT" : check.Required ? "MISSING" : "OPTIONAL";
            rows.Add(
            [
                status,
                check.Name,
                check.Required ? "required" : "optional",
                check.Kind,
                check.SizeBytes is null ? string.Empty : ConsoleUi.FormatBytes(check.SizeBytes),
                check.Path ?? string.Empty,
            ]);
        }

        ui.Table(
            ["STATUS", "CHECK", "NEED", "KIND", "SIZE", "LOCATION"],
            rows,
            [9, 28, 8, 9, 9, 70],
            (rowIndex, columnIndex) => columnIndex == 0 ? ConsoleUi.StatusStyle(rowIndex < rows.Count ? rows[rowIndex][0] : null) : null);

        if (game.Warnings.Count > 0)
        {
            ui.Section("Warnings");
            foreach (var warning in game.Warnings)
            {
                ui.Warning(warning);
            }
        }
    }

    internal static void PrintModsScan(ConsoleUi ui, ModsScanResult scan, string heading)
    {
        ui.Section(heading);
        ui.KeyValues(
        [
            ("Roots", scan.Roots.Count == 0 ? null : string.Join(", ", scan.Roots)),
            ("Entries", scan.TotalEntries.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Manifests", scan.ManifestCount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Missing manifests", scan.MissingManifestCount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Invalid manifests", scan.InvalidManifestCount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Content packs", scan.ContentPackCount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Missing EntryDll", scan.EntryDllMissingCount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ]);

        if (scan.Mods.Count > 0)
        {
            var rows = new List<string[]>();
            foreach (var mod in scan.Mods)
            {
                var manifestStatus = !mod.HasManifest ? "MISSING" : mod.ManifestValid ? "OK" : "INVALID";
                var entryDll = mod.EntryDllPresent switch
                {
                    true => $"{mod.EntryDll} (present)",
                    false => $"{mod.EntryDll} (missing)",
                    null => string.Empty,
                };
                rows.Add(
                [
                    manifestStatus,
                    mod.DirectoryName,
                    mod.Name ?? (mod.HasManifest ? "-" : "(no manifest)"),
                    mod.Version ?? string.Empty,
                    mod.UniqueId ?? string.Empty,
                    entryDll,
                    mod.Dependencies.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ]);
            }

            ui.Table(
                ["MANIFEST", "FOLDER", "NAME", "VERSION", "UNIQUE ID", "ENTRY DLL", "DEPS"],
                rows,
                [9, 26, 26, 12, 30, 30, 5],
                (rowIndex, columnIndex) => columnIndex == 0 ? ConsoleUi.StatusStyle(rowIndex < rows.Count ? rows[rowIndex][0] : null) : null);
        }

        if (scan.Warnings.Count > 0)
        {
            ui.Section($"{heading} warnings");
            foreach (var warning in scan.Warnings)
            {
                ui.Warning(warning);
            }
        }

        if (scan.Errors.Count > 0)
        {
            ui.Section($"{heading} errors");
            foreach (var error in scan.Errors)
            {
                ui.Error(error);
            }
        }
    }
}
