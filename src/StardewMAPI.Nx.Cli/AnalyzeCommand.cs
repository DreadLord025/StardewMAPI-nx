using System.Globalization;

namespace StardewMAPI.Nx.Cli;

internal static class AnalyzeCommand
{
    public static Task<int> ExecuteAsync(CommandOptions options, ConsoleUi ui, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var warnings = new List<string>();
        var warningKeys = new HashSet<string>(StringComparer.Ordinal);
        var errors = new List<string>();
        var errorKeys = new HashSet<string>(StringComparer.Ordinal);

        void AddWarning(string warning)
        {
            if (warningKeys.Add(warning))
            {
                warnings.Add(warning);
            }
        }

        void AddError(string error)
        {
            if (errorKeys.Add(error))
            {
                errors.Add(error);
            }
        }

        var assemblyInputs = new List<string>();
        if (options.ModsPaths.Count > 0)
        {
            var discovery = ModsScanner.DiscoverRoots(options.ModsPaths);
            foreach (var warning in discovery.Warnings)
            {
                AddWarning(warning);
            }

            foreach (var error in discovery.Errors)
            {
                AddError(error);
            }

            foreach (var candidate in discovery.Candidates)
            {
                foreach (var warning in candidate.Warnings)
                {
                    AddWarning(warning);
                }

                foreach (var error in candidate.Errors)
                {
                    AddWarning($"Mod '{candidate.DisplayName}' in '{candidate.Directory}': {error}");
                }

                if (!string.IsNullOrWhiteSpace(candidate.DllPath))
                {
                    assemblyInputs.Add(candidate.DllPath);
                }
            }

            if (discovery.Candidates.Count == 0 && discovery.Errors.Count == 0)
            {
                AddWarning("No mod folders with manifest.json were discovered under the supplied mod roots.");
            }
        }

        assemblyInputs.AddRange(options.AssemblyPaths);

        var reports = ModAnalysisService.AnalyzeAssemblies(assemblyInputs, options.Verbose, ct);
        foreach (var report in reports)
        {
            if (!ModAnalysisService.HasIoError(report))
            {
                continue;
            }

            foreach (var issue in report.Issues.Where(ModAnalysisService.IsIoErrorIssue))
            {
                AddError($"{DtoMapper.GetAnalysisDisplayName(report)}: {issue.Message}");
            }
        }

        var summary = DtoMapper.ToSummaryDto(reports);
        var reportDtos = reports.Select(DtoMapper.ToDto).ToArray();
        var ioError = errors.Count > 0;

        if (options.Json)
        {
            var document = new AnalyzeDocument
            {
                Success = !ioError,
                IncludeInformationalIssues = options.Verbose,
                Summary = summary,
                Reports = reportDtos,
                Warnings = [.. warnings],
                Errors = [.. errors],
            };
            var json = CliJson.Serialize(document);
            if (options.JsonOutputPath is null)
            {
                ui.WriteJson(json);
                return Task.FromResult(ioError ? 1 : 0);
            }

            if (!JsonReportFile.TryWrite(options.JsonOutputPath, json, ui, out var writtenPath))
            {
                return Task.FromResult(1);
            }

            PrintAnalyze(ui, options, reportDtos, summary, warnings, errors, writtenPath);
            return Task.FromResult(ioError ? 1 : 0);
        }

        PrintAnalyze(ui, options, reportDtos, summary, warnings, errors, jsonWrittenPath: null);
        return Task.FromResult(ioError ? 1 : 0);
    }

    private static void PrintAnalyze(
        ConsoleUi ui,
        CommandOptions options,
        IReadOnlyList<AnalysisReportDto> reports,
        AnalysisSummaryDto summary,
        IReadOnlyList<string> warnings,
        IReadOnlyList<string> errors,
        string? jsonWrittenPath)
    {
        var subtitle = $"{reports.Count} assembly(ies) analyzed; informational issues {(options.Verbose ? "included" : "excluded")}";
        ui.Title($"{CliInfo.Name} analyze", subtitle);

        if (reports.Count > 0)
        {
            var rows = new List<string[]>(reports.Count);
            foreach (var report in reports)
            {
                var errorCount = report.Issues.Count(static issue => issue.Severity == "Error");
                var warningCount = report.Issues.Count(static issue => issue.Severity == "Warning");
                var infoCount = report.Issues.Count(static issue => issue.Severity == "Info");
                var usesDynamicCode = report.UsesReflectionEmit || report.UsesDynamicMethod || report.UsesTypeBuilder || report.UsesAssemblyBuilder;
                rows.Add(
                [
                    report.CompatibilityLevel,
                    report.AssemblyName ?? Path.GetFileName(report.AssemblyPath),
                    report.Manifest?.Name ?? "-",
                    report.HarmonyPatches.Length.ToString(CultureInfo.InvariantCulture),
                    report.DynamicHarmonyCalls.Length.ToString(CultureInfo.InvariantCulture),
                    usesDynamicCode ? "yes" : "no",
                    report.PInvokeImports.Length.ToString(CultureInfo.InvariantCulture),
                    report.UnsupportedApis.Length.ToString(CultureInfo.InvariantCulture),
                    $"{errorCount}/{warningCount}/{infoCount}",
                ]);
            }

            ui.Section("Compatibility");
            ui.Table(
                ["COMPAT", "ASSEMBLY", "MOD", "HARMONY", "DYN HARMONY", "REFLECT.EMIT", "PINVOKE", "UNSUPPORTED", "ISSUES E/W/I"],
                rows,
                [8, 28, 28, 7, 11, 12, 7, 11, 12],
                (rowIndex, columnIndex) => columnIndex == 0
                    ? AnalysisOutput.CompatibilityStyle(rowIndex < rows.Count ? rows[rowIndex][0] : null)
                    : null);
        }
        else
        {
            ui.Section("Compatibility");
            ui.Line($"  {ui.Dim("No assemblies were analyzed.")}");
        }

        AnalysisOutput.PrintIssueDetails(ui, reports);
        AnalysisOutput.PrintSummary(ui, summary);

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

        if (jsonWrittenPath is not null)
        {
            ui.Section("JSON");
            ui.KeyValue("Report", jsonWrittenPath);
        }

        ui.Blank();
        if (errors.Count > 0)
        {
            ui.Line(ui.Red($"Analysis finished with {errors.Count} I/O error(s)."));
        }
        else
        {
            ui.Success(
                $"Analysis completed: {summary.Total} assembly(ies) - {summary.Green} Green, {summary.Amber} Amber, {summary.Red} Red, {summary.Unknown} Unknown (findings are informational; exit code 0).");
        }
    }
}
