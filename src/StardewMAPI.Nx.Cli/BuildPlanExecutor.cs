using System.Text;

namespace StardewMAPI.Nx.Cli;

internal static class BuildPlanExecutor
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    public static async Task<BuildWriteReportDto> ExecuteAsync(
        BuildPlanDto plan,
        string outputDir,
        bool dryRun,
        CancellationToken ct)
    {
        var root = Path.GetFullPath(outputDir);
        var reportWarnings = new List<string>();
        var reportErrors = new List<string>();
        foreach (var warning in plan.Warnings)
        {
            reportWarnings.Add($"[{warning.Code}] {warning.Message}");
        }

        foreach (var error in plan.Errors)
        {
            reportErrors.Add($"[{error.Code}] {error.Message}");
        }

        var planErrorCount = plan.Errors.Length;

        var planned = new List<string>();
        var plannedKeys = new HashSet<string>(PathComparer);
        void AddPlanned(string path)
        {
            if (plannedKeys.Add(path))
            {
                planned.Add(path);
            }
        }

        AddPlanned("build-plan.json");
        foreach (var stage in plan.Stages)
        {
            if (PathSafety.TryNormalizeRelative(stage.ScriptPath, out var scriptPath, out _))
            {
                AddPlanned(scriptPath);
            }
        }

        foreach (var contribution in plan.Contributions)
        {
            foreach (var file in contribution.Files)
            {
                if (PathSafety.TryNormalizeRelative(file.TargetPath, out var target, out _))
                {
                    AddPlanned(target);
                }
            }
        }

        var skipped = new List<SkippedFileDto>();
        if (dryRun)
        {
            foreach (var contribution in plan.Contributions)
            {
                foreach (var file in contribution.Files)
                {
                    if (file.Kind == "generate")
                    {
                        continue;
                    }

                    if (!file.Available || string.IsNullOrWhiteSpace(file.SourcePath))
                    {
                        skipped.Add(new SkippedFileDto
                        {
                            TargetPath = file.TargetPath,
                            SourcePath = file.SourcePath,
                            Reason = "source unavailable",
                        });
                    }
                }
            }

            return new BuildWriteReportDto
            {
                DryRun = true,
                Success = plan.Success,
                OutputDir = root,
                PlanPath = null,
                StageScripts = [],
                PlannedFiles = [.. planned],
                WrittenFiles = [],
                CopiedFiles = [],
                GeneratedFiles = [],
                SkippedFiles = [.. skipped],
                Warnings = [.. reportWarnings],
                Errors = [.. reportErrors],
            };
        }

        var written = new List<string>();
        var copied = new List<string>();
        var generated = new List<string>();
        var stageScripts = new List<string>();

        void AddWritten(string path)
        {
            if (!written.Contains(path, PathComparer))
            {
                written.Add(path);
            }
        }

        void AddDistinct(List<string> list, string path)
        {
            if (!list.Contains(path, PathComparer))
            {
                list.Add(path);
            }
        }

        try
        {
            Directory.CreateDirectory(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            reportErrors.Add($"Failed to create output directory '{root}': {ex.Message}");
            return BuildReport(plan, root, reportWarnings, reportErrors, planErrorCount, planned, written, copied, generated, stageScripts, skipped, planPath: null);
        }

        const string planRelativePath = "build-plan.json";
        if (await TryWriteTextAsync(Path.Combine(root, "build-plan.json"), CliJson.Serialize(plan), ct, reportErrors).ConfigureAwait(false))
        {
            AddWritten(planRelativePath);
        }

        foreach (var stage in plan.Stages)
        {
            ct.ThrowIfCancellationRequested();
            if (!PathSafety.TryResolveUnderRoot(root, stage.ScriptPath, out var scriptFullPath, out var scriptError) ||
                !PathSafety.TryNormalizeRelative(stage.ScriptPath, out var scriptRelativePath, out _))
            {
                reportErrors.Add($"Stage '{stage.Name}': {scriptError}");
                continue;
            }

            var scriptContent = StageScripts.RenderWrapper(plan, stage);
            if (await TryWriteTextAsync(scriptFullPath, scriptContent, ct, reportErrors).ConfigureAwait(false))
            {
                stageScripts.Add(scriptRelativePath);
                AddWritten(scriptRelativePath);
            }
        }

        foreach (var contribution in plan.Contributions)
        {
            foreach (var file in contribution.Files)
            {
                ct.ThrowIfCancellationRequested();
                if (!PathSafety.TryResolveUnderRoot(root, file.TargetPath, out var targetFullPath, out var targetError) ||
                    !PathSafety.TryNormalizeRelative(file.TargetPath, out var targetRelativePath, out _))
                {
                    reportErrors.Add($"Contribution '{contribution.Id}' file '{file.Id}': {targetError}");
                    continue;
                }

                if (string.Equals(file.Kind, "generate", StringComparison.OrdinalIgnoreCase))
                {
                    if (file.Content is null)
                    {
                        reportErrors.Add($"Contribution '{contribution.Id}' file '{file.Id}' is a generate entry without content.");
                        continue;
                    }

                    if (!file.Overwrite && File.Exists(targetFullPath))
                    {
                        skipped.Add(new SkippedFileDto { TargetPath = targetRelativePath, Reason = "target exists and Overwrite=false" });
                        continue;
                    }

                    if (await TryWriteTextAsync(targetFullPath, file.Content, ct, reportErrors).ConfigureAwait(false))
                    {
                        AddDistinct(generated, targetRelativePath);
                        AddWritten(targetRelativePath);
                    }

                    continue;
                }

                if (!file.Available || string.IsNullOrWhiteSpace(file.SourcePath))
                {
                    skipped.Add(new SkippedFileDto
                    {
                        TargetPath = targetRelativePath,
                        SourcePath = file.SourcePath,
                        Reason = "source unavailable",
                    });
                    continue;
                }

                var sourceFullPath = RepoLocator.TryGetFullPath(file.SourcePath) ?? file.SourcePath;
                if (!File.Exists(sourceFullPath))
                {
                    skipped.Add(new SkippedFileDto
                    {
                        TargetPath = targetRelativePath,
                        SourcePath = sourceFullPath,
                        Reason = "source file not found",
                    });
                    if (file.Required)
                    {
                        reportErrors.Add($"Required copy source not found for '{targetRelativePath}': {sourceFullPath}");
                    }
                    else
                    {
                        reportWarnings.Add($"Optional copy source not found for '{targetRelativePath}': {sourceFullPath}");
                    }

                    continue;
                }

                if (PathComparer.Equals(Path.GetFullPath(sourceFullPath), targetFullPath))
                {
                    skipped.Add(new SkippedFileDto
                    {
                        TargetPath = targetRelativePath,
                        SourcePath = sourceFullPath,
                        Reason = "source and target are the same file",
                    });
                    continue;
                }

                if (!file.Overwrite && File.Exists(targetFullPath))
                {
                    skipped.Add(new SkippedFileDto
                    {
                        TargetPath = targetRelativePath,
                        SourcePath = sourceFullPath,
                        Reason = "target exists and Overwrite=false",
                    });
                    continue;
                }

                try
                {
                    var parent = Path.GetDirectoryName(targetFullPath);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }

                    await using var sourceStream = new FileStream(sourceFullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
                    await using var targetStream = new FileStream(targetFullPath, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true);
                    await sourceStream.CopyToAsync(targetStream, ct).ConfigureAwait(false);
                    AddDistinct(copied, targetRelativePath);
                    AddWritten(targetRelativePath);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    reportErrors.Add($"Failed to copy '{sourceFullPath}' to '{targetFullPath}': {ex.Message}");
                }
            }
        }

        return BuildReport(plan, root, reportWarnings, reportErrors, planErrorCount, planned, written, copied, generated, stageScripts, skipped, planRelativePath);
    }

    private static BuildWriteReportDto BuildReport(
        BuildPlanDto plan,
        string root,
        List<string> warnings,
        List<string> errors,
        int planErrorCount,
        List<string> planned,
        List<string> written,
        List<string> copied,
        List<string> generated,
        List<string> stageScripts,
        List<SkippedFileDto> skipped,
        string? planPath) =>
        new()
        {
            DryRun = false,
            Success = plan.Success && errors.Count == planErrorCount,
            OutputDir = root,
            PlanPath = planPath,
            StageScripts = [.. stageScripts],
            PlannedFiles = [.. planned],
            WrittenFiles = [.. written],
            CopiedFiles = [.. copied],
            GeneratedFiles = [.. generated],
            SkippedFiles = [.. skipped],
            Warnings = [.. warnings],
            Errors = [.. errors],
        };

    private static async Task<bool> TryWriteTextAsync(string path, string content, CancellationToken ct, List<string> errors)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var text = content.EndsWith('\n') ? content : content + "\n";
            await File.WriteAllTextAsync(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            errors.Add($"Failed to write '{path}': {ex.Message}");
            return false;
        }
    }
}
