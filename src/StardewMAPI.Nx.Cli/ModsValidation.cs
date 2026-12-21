using StardewMAPI.Nx.Analyzer.Models;
using StardewMAPI.Nx.Core;
using CoreModSetReport = StardewMAPI.Nx.Core.ModSetReport;

namespace StardewMAPI.Nx.Cli;

internal sealed record ModsResolution(
    ModDiscoveryResult Discovery,
    ModsScanResult Scan,
    DependencyResolutionResult Resolution,
    CoreModSetReport Report);

internal static class ModsValidator
{
    public static ModsResolution Resolve(IReadOnlyList<string> roots, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var discovery = ModsScanner.DiscoverRoots(roots);
        ct.ThrowIfCancellationRequested();
        var scan = ModsScanner.FromDiscovery(roots, discovery);
        var resolution = DependencyResolver.Resolve(discovery.Candidates);
        var report = CoreModSetReport.Create(resolution, scan.Warnings, discovery.Errors);
        return new ModsResolution(discovery, scan, resolution, report);
    }
}

internal static class ModsValidateCommand
{
    public static Task<int> ExecuteAsync(CommandOptions options, ConsoleUi ui, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        GameInspection? game = null;
        if (options.GamePath is not null)
        {
            game = GameInspector.Inspect(options.GamePath);
        }

        var mods = ModsValidator.Resolve(options.ModsPaths, ct);

        IReadOnlyList<ModAnalysisReport> reports = [];
        AnalysisSummaryDto? analysis = null;
        if (!options.SkipAnalyze)
        {
            reports = ModAnalysisService.AnalyzeMods(mods.Resolution.LoadOrder, options.Verbose, ct);
            analysis = DtoMapper.ToSummaryDto(reports);
        }

        var errors = new List<string>();
        if (game is not null)
        {
            errors.AddRange(game.Errors);
        }

        errors.AddRange(mods.Report.Errors);
        var warnings = new List<string>();
        if (game is not null)
        {
            warnings.AddRange(game.Warnings);
        }

        warnings.AddRange(mods.Report.Warnings);

        var distinctErrors = errors.Distinct(StringComparer.Ordinal).ToArray();
        var distinctWarnings = warnings.Distinct(StringComparer.Ordinal).ToArray();
        var success = distinctErrors.Length == 0;

        if (options.Json)
        {
            var document = new ModsValidateDocument
            {
                Success = success,
                AnalysisRan = !options.SkipAnalyze,
                Game = game is null ? null : DtoMapper.ToDto(game),
                Mods = DtoMapper.ToDto(mods.Report, mods.Scan.Roots),
                Analysis = analysis,
                Warnings = distinctWarnings,
                Errors = distinctErrors,
            };
            var json = CliJson.Serialize(document);
            if (options.JsonOutputPath is null)
            {
                ui.WriteJson(json);
                return Task.FromResult(success ? 0 : 1);
            }

            if (!JsonReportFile.TryWrite(options.JsonOutputPath, json, ui, out var writtenPath))
            {
                return Task.FromResult(1);
            }

            PrintModsValidate(ui, options, game, mods, analysis, distinctWarnings, distinctErrors, writtenPath);
            return Task.FromResult(success ? 0 : 1);
        }

        PrintModsValidate(ui, options, game, mods, analysis, distinctWarnings, distinctErrors, jsonWrittenPath: null);
        return Task.FromResult(success ? 0 : 1);
    }

    private static void PrintModsValidate(
        ConsoleUi ui,
        CommandOptions options,
        GameInspection? game,
        ModsResolution mods,
        AnalysisSummaryDto? analysis,
        IReadOnlyList<string> warnings,
        IReadOnlyList<string> errors,
        string? jsonWrittenPath)
    {
        ui.Title($"{CliInfo.Name} mods validate", $"{mods.Scan.Roots.Count} root(s), {mods.Report.Counts.TotalDiscovered} mod(s) discovered");

        if (game is not null)
        {
            ui.Section("Game");
            ui.KeyValues(
            [
                ("Path", game.ResolvedPath ?? game.RequestedPath),
                ("Valid", game.IsValid ? ui.Green("yes") : ui.Red("no")),
                ("Detected version", game.DetectedVersion ?? ui.Dim("<unknown>")),
                ("Checks", $"{game.Checks.Count(static check => check.Present)}/{game.Checks.Count} present"),
            ]);
        }

        var counts = mods.Report.Counts;
        ui.Section("Mods");
        ui.KeyValues(
        [
            ("Roots", mods.Scan.Roots.Count == 0 ? null : string.Join(", ", mods.Scan.Roots)),
            ("Discovered", counts.TotalDiscovered.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Loaded mods", counts.LoadedMods.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Content packs", counts.ContentPacks.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Skipped mods", counts.SkippedMods.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Warnings", warnings.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Errors", errors.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ]);

        if (mods.Report.LoadOrder.Count > 0)
        {
            ui.Section("Load order");
            var rows = new List<string[]>(mods.Report.LoadOrder.Count);
            for (var index = 0; index < mods.Report.LoadOrder.Count; index++)
            {
                var mod = mods.Report.LoadOrder[index];
                rows.Add(
                [
                    (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    mod.UniqueID,
                    mod.Name,
                    mod.Version,
                    DtoMapper.ToModKindName(mod.Kind),
                    Path.GetFileName(mod.Directory),
                ]);
            }

            ui.Table(["LOAD", "UNIQUE ID", "NAME", "VERSION", "KIND", "FOLDER"], rows, [4, 32, 28, 12, 13, 28]);
        }

        if (mods.Report.SkippedMods.Count > 0)
        {
            ui.Section("Skipped mods");
            var rows = mods.Report.SkippedMods
                .Select(static mod => new[]
                {
                    mod.UniqueID ?? "-",
                    mod.Name ?? "-",
                    mod.Version ?? "-",
                    Path.GetFileName(mod.Directory),
                    mod.Reason,
                })
                .ToList();
            ui.Table(["UNIQUE ID", "NAME", "VERSION", "FOLDER", "REASON"], rows, [28, 22, 10, 24, 76]);
        }

        if (warnings.Count > 0)
        {
            ui.Section($"Warnings ({warnings.Count})");
            foreach (var warning in warnings)
            {
                ui.Warning(warning);
            }
        }

        if (errors.Count > 0)
        {
            ui.Section($"Errors ({errors.Count})");
            foreach (var error in errors)
            {
                ui.Error(error);
            }
        }

        if (options.SkipAnalyze)
        {
            ui.Section("Analysis");
            ui.Line($"  {ui.Dim("Skipped (--skip-analyze).")}");
        }
        else if (analysis is not null)
        {
            AnalysisOutput.PrintSummary(ui, analysis);
        }

        if (jsonWrittenPath is not null)
        {
            ui.Section("JSON");
            ui.KeyValue("Report", jsonWrittenPath);
        }

        ui.Blank();
        if (errors.Count == 0)
        {
            ui.Success(
                $"Mods validation passed ({counts.LoadedMods} loaded, {counts.ContentPacks} content pack(s), {counts.SkippedMods} skipped, {warnings.Count} warning(s)).");
        }
        else
        {
            ui.Line(ui.Red($"Mods validation failed with {errors.Count} error(s)."));
        }
    }
}
