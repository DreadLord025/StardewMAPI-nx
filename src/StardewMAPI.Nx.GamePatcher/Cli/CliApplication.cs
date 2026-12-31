using System.Globalization;
using StardewMAPI.Nx.GamePatcher.Bcl;

namespace StardewMAPI.Nx.GamePatcher.Cli;

/// <summary>
/// Testable text front-end for the offline game patcher:
/// <code>
/// list
/// scan &lt;gameDir|assembly.dll&gt; [--json &lt;out.json&gt;]
/// apply --game-dir &lt;dir|dll&gt; --output-dir &lt;dir&gt; [--pass &lt;id&gt;...] [--zlib-saves] [--content-readers &lt;ContentReaders.dll&gt;] [--content-root [&lt;root&gt;]] [--mod-content-images &lt;StardewMAPI.Nx.ModContent.dll&gt;] [--reference-dir &lt;dir&gt;...] [--json &lt;report.json&gt;]
/// </code>
/// </summary>
public static class CliApplication
{
    /// <summary>Exit code for a successful operation, including skipped or unsupported passes.</summary>
    public const int ExitSuccess = 0;

    /// <summary>Exit code for an I/O, validation or apply error.</summary>
    public const int ExitError = 1;

    /// <summary>Exit code for invalid command line usage.</summary>
    public const int ExitUsage = 2;

    /// <summary>Executes the CLI against explicit output writers and returns the process exit code.</summary>
    public static int Execute(string[] args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        if (args.Length == 0)
        {
            return UsageError(stderr, "No command specified.");
        }

        return args[0] switch
        {
            "-h" or "--help" or "help" => ShowHelp(stdout),
            "list" => RunList(args[1..], stdout, stderr),
            "scan" => RunScan(args[1..], stdout, stderr),
            "apply" => RunApply(args[1..], stdout, stderr),
            "patch-bcl" => RunPatchBcl(args[1..], stdout, stderr),
            _ => UsageError(stderr, $"Unknown command '{args[0]}'."),
        };
    }

    private static int ShowHelp(TextWriter output)
    {
        PrintUsage(output);
        return ExitSuccess;
    }

    private static int RunList(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length > 0)
        {
            return UsageError(stderr, $"list does not accept arguments ('{args[0]}').");
        }

        stdout.WriteLine(Invariant($"Available game patch passes ({GamePatcher.Passes.Count}):"));
        foreach (GamePatchDefinition definition in GamePatcher.Passes)
        {
            string assembly = definition.TargetAssembly is null
                ? $"{GamePatcher.DefaultGameAssemblyName} (main)"
                : definition.TargetAssembly;
            stdout.WriteLine(Invariant($"  {definition.Id}"));
            stdout.WriteLine(Invariant($"    title:       {definition.Title}"));
            stdout.WriteLine(Invariant($"    risk:        {definition.Risk.ToString().ToLowerInvariant()}"));
            stdout.WriteLine(Invariant($"    assembly:    {assembly}"));
            stdout.WriteLine(Invariant($"    target:      {definition.Target}"));
            stdout.WriteLine(Invariant($"    description: {definition.Description}"));
        }

        return ExitSuccess;
    }

    private static int RunScan(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? input = null;
        string? jsonPath = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "--json" or "-o")
            {
                if (!TryReadOptionValue(args, ref i, arg, stderr, out string value))
                {
                    return ExitUsage;
                }

                jsonPath = value;
            }
            else if (arg.StartsWith("--json=", StringComparison.Ordinal))
            {
                jsonPath = arg["--json=".Length..];
                if (string.IsNullOrWhiteSpace(jsonPath))
                {
                    return UsageError(stderr, "--json requires a non-empty output path.");
                }
            }
            else if (arg.StartsWith('-'))
            {
                return UsageError(stderr, $"Unknown option '{arg}' for scan.");
            }
            else if (input is null)
            {
                input = arg;
            }
            else
            {
                return UsageError(stderr, $"Unexpected argument '{arg}' for scan.");
            }
        }

        if (string.IsNullOrWhiteSpace(input))
        {
            return UsageError(stderr, "scan requires a game directory or assembly path.");
        }

        if (Directory.Exists(input))
        {
            if (!TryResolveGameAssemblyPath(input, out _, out string? resolveError))
            {
                stderr.WriteLine(Invariant($"error: {resolveError}"));
                return ExitError;
            }

            GamePatchSetReport setReport = GamePatcher.ScanAssemblies(input);
            if (jsonPath is null)
            {
                stdout.WriteLine(GamePatcherJson.Serialize(setReport));
            }
            else
            {
                GamePatcherJson.WriteFile(jsonPath, setReport);
                PrintSetReportSummary("Scan", setReport, stdout);
                stdout.WriteLine(Invariant($"Report: {Path.GetFullPath(jsonPath)}"));
            }

            return ReportDiagnostics(setReport, stderr) ? ExitError : ExitSuccess;
        }

        if (!TryResolveGameAssemblyPath(input, out string assemblyPath, out string? fileResolveError))
        {
            stderr.WriteLine(Invariant($"error: {fileResolveError}"));
            return ExitError;
        }

        GamePatchReport report = GamePatcher.Scan(assemblyPath);
        if (jsonPath is null)
        {
            stdout.WriteLine(GamePatcherJson.Serialize(report));
        }
        else
        {
            GamePatcherJson.WriteFile(jsonPath, report);
            PrintReportSummary("Scan", report, stdout);
            stdout.WriteLine(Invariant($"Report: {Path.GetFullPath(jsonPath)}"));
        }

        return ReportDiagnostics(report, stderr) ? ExitError : ExitSuccess;
    }

    private static int RunApply(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? gameDir = null;
        string? outputDir = null;
        string? reportPath = null;
        string? contentReadersPath = null;
        string? contentRoot = null;
        string? modContentImagesPath = null;
        var referenceDirectories = new List<string>();
        var passIds = new List<string>();
        bool zlibSaves = false;
        bool jsonSaves = false;
        bool saveTiming = false;
        bool fpsProfile = false;
        bool switchOsk = false;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--game-dir")
            {
                if (!TryReadOptionValue(args, ref i, arg, stderr, out string value))
                {
                    return ExitUsage;
                }

                gameDir = value;
            }
            else if (arg.StartsWith("--game-dir=", StringComparison.Ordinal))
            {
                gameDir = arg["--game-dir=".Length..];
            }
            else if (arg == "--output-dir")
            {
                if (!TryReadOptionValue(args, ref i, arg, stderr, out string value))
                {
                    return ExitUsage;
                }

                outputDir = value;
            }
            else if (arg.StartsWith("--output-dir=", StringComparison.Ordinal))
            {
                outputDir = arg["--output-dir=".Length..];
            }
            else if (arg == "--content-readers")
            {
                if (!TryReadOptionValue(args, ref i, arg, stderr, out string value))
                {
                    return ExitUsage;
                }

                contentReadersPath = value;
            }
            else if (arg.StartsWith("--content-readers=", StringComparison.Ordinal))
            {
                contentReadersPath = arg["--content-readers=".Length..];
                if (string.IsNullOrWhiteSpace(contentReadersPath))
                {
                    return UsageError(stderr, "--content-readers requires a non-empty path.");
                }
            }
            else if (arg == "--content-root")
            {
                // The root value is optional: "--content-root" alone enables the pass with the default
                // NSP content root (romfs:/Content), matching stage_patch.sh --content-root.
                if (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
                {
                    contentRoot = args[++i];
                }
                else
                {
                    contentRoot = GamePatchCatalog.DefaultNspContentRoot;
                }
            }
            else if (arg.StartsWith("--content-root=", StringComparison.Ordinal))
            {
                contentRoot = arg["--content-root=".Length..];
                if (string.IsNullOrWhiteSpace(contentRoot))
                {
                    return UsageError(stderr, "--content-root requires a non-empty root (for example romfs:/Content).");
                }
            }
            else if (arg == "--mod-content-images")
            {
                if (!TryReadOptionValue(args, ref i, arg, stderr, out string value))
                {
                    return ExitUsage;
                }

                modContentImagesPath = value;
            }
            else if (arg.StartsWith("--mod-content-images=", StringComparison.Ordinal))
            {
                modContentImagesPath = arg["--mod-content-images=".Length..];
                if (string.IsNullOrWhiteSpace(modContentImagesPath))
                {
                    return UsageError(stderr, "--mod-content-images requires a non-empty path.");
                }
            }
            else if (arg == "--reference-dir")
            {
                if (!TryReadOptionValue(args, ref i, arg, stderr, out string value))
                {
                    return ExitUsage;
                }

                referenceDirectories.Add(value);
            }
            else if (arg.StartsWith("--reference-dir=", StringComparison.Ordinal))
            {
                string value = arg["--reference-dir=".Length..];
                if (string.IsNullOrWhiteSpace(value))
                {
                    return UsageError(stderr, "--reference-dir requires a non-empty path.");
                }

                referenceDirectories.Add(value);
            }
            else if (arg == "--pass")
            {
                int consumed = 0;
                while (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
                {
                    passIds.Add(args[++i]);
                    consumed++;
                }

                if (consumed == 0)
                {
                    return UsageError(stderr, "--pass requires at least one pass id.");
                }
            }
            else if (arg == "--zlib-saves")
            {
                zlibSaves = true;
            }
            else if (arg == "--json-saves")
            {
                jsonSaves = true;
            }
            else if (arg == "--save-timing")
            {
                saveTiming = true;
            }
            else if (arg == "--fps-profile")
            {
                fpsProfile = true;
            }
            else if (arg == "--switch-osk")
            {
                switchOsk = true;
            }
            else if (arg.StartsWith("--pass=", StringComparison.Ordinal))
            {
                string value = arg["--pass=".Length..];
                if (string.IsNullOrWhiteSpace(value))
                {
                    return UsageError(stderr, "--pass requires a non-empty pass id.");
                }

                passIds.Add(value);
            }
            else if (arg is "--json" or "--report")
            {
                if (!TryReadOptionValue(args, ref i, arg, stderr, out string value))
                {
                    return ExitUsage;
                }

                reportPath = value;
            }
            else if (arg.StartsWith("--json=", StringComparison.Ordinal))
            {
                reportPath = arg["--json=".Length..];
                if (string.IsNullOrWhiteSpace(reportPath))
                {
                    return UsageError(stderr, "--json requires a non-empty output path.");
                }
            }
            else if (arg.StartsWith("--report=", StringComparison.Ordinal))
            {
                reportPath = arg["--report=".Length..];
                if (string.IsNullOrWhiteSpace(reportPath))
                {
                    return UsageError(stderr, "--report requires a non-empty output path.");
                }
            }
            else if (arg.StartsWith('-'))
            {
                return UsageError(stderr, $"Unknown option '{arg}' for apply.");
            }
            else
            {
                return UsageError(stderr, $"Unexpected argument '{arg}' for apply.");
            }
        }

        if (string.IsNullOrWhiteSpace(gameDir))
        {
            return UsageError(stderr, "apply requires --game-dir <dir>.");
        }

        if (string.IsNullOrWhiteSpace(outputDir))
        {
            return UsageError(stderr, "apply requires --output-dir <dir>.");
        }

        if (zlibSaves && passIds.Count > 0 && !passIds.Contains(GamePatchCatalog.CompressSavesZlibId, StringComparer.OrdinalIgnoreCase))
        {
            // --zlib-saves adds the compress-saves-zlib pass on top of an explicit --pass list; with no --pass it
            // joins the default pass set through ZlibSaves.
            passIds.Add(GamePatchCatalog.CompressSavesZlibId);
        }

        if (jsonSaves && (zlibSaves || passIds.Contains(GamePatchCatalog.CompressSavesZlibId, StringComparer.OrdinalIgnoreCase)))
        {
            return UsageError(stderr, "--json-saves and --zlib-saves (compress-saves-zlib) are mutually exclusive: the SJ01 JSON container compresses its own payload; enable only one of them.");
        }

        if (jsonSaves && passIds.Count > 0 && !passIds.Contains(GamePatchCatalog.JsonSavesId, StringComparer.OrdinalIgnoreCase))
        {
            // --json-saves adds the json-saves pass on top of an explicit --pass list; with no --pass it joins the
            // default pass set through JsonSaves.
            passIds.Add(GamePatchCatalog.JsonSavesId);
        }

        if (saveTiming && passIds.Count > 0 && !passIds.Contains(GamePatchCatalog.SaveTimingId, StringComparer.OrdinalIgnoreCase))
        {
            // --save-timing adds the diagnostic save-timing pass on top of an explicit --pass list; with no --pass
            // it joins the default pass set through SaveTiming.
            passIds.Add(GamePatchCatalog.SaveTimingId);
        }

        if (fpsProfile && passIds.Count > 0 && !passIds.Contains(GamePatchCatalog.FpsProfileId, StringComparer.OrdinalIgnoreCase))
        {
            // --fps-profile adds the diagnostic fps-profile pass on top of an explicit --pass list; with no --pass
            // it joins the default pass set through FpsProfile.
            passIds.Add(GamePatchCatalog.FpsProfileId);
        }

        if (switchOsk && passIds.Count > 0 && !passIds.Contains(GamePatchCatalog.SwitchOskId, StringComparer.OrdinalIgnoreCase))
        {
            // --switch-osk adds the switch-osk pass on top of an explicit --pass list; with no --pass it joins the
            // default pass set through SwitchOsk.
            passIds.Add(GamePatchCatalog.SwitchOskId);
        }

        var options = new GamePatcherApplyOptions
        {
            PassIds = passIds.Count == 0 ? null : passIds,
            ContentReadersPath = contentReadersPath,
            ContentRoot = contentRoot,
            ModContentImagesPath = modContentImagesPath,
            ReferenceDirectories = referenceDirectories.Count == 0 ? null : referenceDirectories,
            ZlibSaves = zlibSaves,
            JsonSaves = jsonSaves,
            SaveTiming = saveTiming,
            FpsProfile = fpsProfile,
            SwitchOsk = switchOsk,
        };
        // Validate the report destination before any patched output is written: an explicit report path inside
        // the game/input directory is refused up front, while the default report under --output-dir is allowed
        // even when --output-dir is nested inside the game directory (it belongs to the chosen output location).
        string fullOutputDir = Path.GetFullPath(outputDir);
        bool directoryInput = Directory.Exists(gameDir);
        string? singleInputAssembly = null;
        if (directoryInput)
        {
            if (!TryResolveGameAssemblyPath(gameDir, out _, out string? resolveError))
            {
                stderr.WriteLine(Invariant($"error: {resolveError}"));
                return ExitError;
            }
        }
        else if (!TryResolveGameAssemblyPath(gameDir, out string resolvedAssembly, out string? fileResolveError))
        {
            stderr.WriteLine(Invariant($"error: {fileResolveError}"));
            return ExitError;
        }
        else
        {
            singleInputAssembly = resolvedAssembly;
        }

        string inputDirectory = directoryInput
            ? Path.GetFullPath(gameDir)
            : Path.GetDirectoryName(Path.GetFullPath(singleInputAssembly!)) ?? string.Empty;
        string preReportTarget = reportPath is not null
            ? Path.GetFullPath(reportPath)
            : Path.Combine(fullOutputDir, "game-patch-report.json");
        bool outputEqualsInput = GamePatcher.CanonicalizeDirectoryPath(fullOutputDir).Equals(GamePatcher.CanonicalizeDirectoryPath(inputDirectory), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        bool reportUnderOutput = IsInsideDirectory(preReportTarget, fullOutputDir) && !outputEqualsInput;
        if (IsInsideDirectory(preReportTarget, inputDirectory) && !reportUnderOutput)
        {
            stderr.WriteLine(Invariant($"error: refusing to write the report inside the game/input directory ('{preReportTarget}')."));
            return ExitError;
        }

        // Refuse a report path that would overwrite a planned patched output assembly after a successful apply.
        foreach (string plannedOutput in GetPlannedOutputAssemblies(directoryInput, inputDirectory, fullOutputDir, singleInputAssembly))
        {
            if (string.Equals(
                    GamePatcher.CanonicalizeDirectoryPath(plannedOutput),
                    GamePatcher.CanonicalizeDirectoryPath(preReportTarget),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                stderr.WriteLine(Invariant($"error: refusing to write the report over planned output assembly '{plannedOutput}'."));
                return ExitError;
            }
        }

        if (directoryInput)
        {
            GamePatchSetReport setReport = GamePatcher.ApplyAssemblies(gameDir, outputDir, options);
            string setReportTarget = preReportTarget;
            GamePatcherJson.WriteFile(setReportTarget, setReport);
            PrintSetReportSummary("Apply", setReport, stdout);
            stdout.WriteLine(Invariant($"Report: {setReportTarget}"));
            return ReportDiagnostics(setReport, stderr) ? ExitError : ExitSuccess;
        }

        GamePatchReport report = GamePatcher.Apply(singleInputAssembly!, outputDir, options);

        string reportTarget = preReportTarget;
        GamePatcherJson.WriteFile(reportTarget, report);
        PrintReportSummary("Apply", report, stdout);
        if (report.Output is { } output)
        {
            stdout.WriteLine(Invariant($"Output: {output.AssemblyPath}"));
        }

        stdout.WriteLine(Invariant($"Report: {reportTarget}"));
        return ReportDiagnostics(report, stderr) ? ExitError : ExitSuccess;
    }

    private static int RunPatchBcl(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? input = null;
        string? output = null;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--input")
            {
                if (!TryReadOptionValue(args, ref i, arg, stderr, out string value))
                {
                    return ExitUsage;
                }

                input = value;
            }
            else if (arg.StartsWith("--input=", StringComparison.Ordinal))
            {
                input = arg["--input=".Length..];
            }
            else if (arg == "--output")
            {
                if (!TryReadOptionValue(args, ref i, arg, stderr, out string value))
                {
                    return ExitUsage;
                }

                output = value;
            }
            else if (arg.StartsWith("--output=", StringComparison.Ordinal))
            {
                output = arg["--output=".Length..];
            }
            else
            {
                return UsageError(stderr, $"Unknown option '{arg}' for patch-bcl.");
            }
        }

        if (string.IsNullOrWhiteSpace(input))
        {
            return UsageError(stderr, "patch-bcl requires --input <System.Private.Xml.dll|System.Diagnostics.Process.dll>.");
        }

        if (string.IsNullOrWhiteSpace(output))
        {
            return UsageError(stderr, "patch-bcl requires --output <System.Private.Xml.dll|System.Diagnostics.Process.dll>.");
        }

        BclPatchReport report = ResolvePatchTarget(input) switch
        {
            BclPatchTarget.Process => SystemDiagnosticsProcessBclPatch.Apply(input, output),
            BclPatchTarget.ReflectionMetadata => SystemReflectionMetadataBclPatch.Apply(input, output),
            _ => SystemPrivateXmlBclPatch.Apply(input, output),
        };
        stdout.WriteLine(Invariant($"Patch-BCL: {report.InputPath}"));
        stdout.WriteLine(Invariant($"Status: {report.Status}, verified={report.Verified}"));
        foreach (BclPatchChange change in report.Changes)
        {
            stdout.WriteLine(Invariant($"  {change.Method}: {change.Edit} ({change.Detail})"));
        }

        foreach (string error in report.Errors)
        {
            stderr.WriteLine(Invariant($"error: {error}"));
        }

        if (report is { Status: not BclPatchStatus.Failed, OutputPath: not null, OutputSha256: not null })
        {
            stdout.WriteLine(Invariant($"Output: {report.OutputPath} ({report.OutputSizeBytes} bytes, SHA-256 {report.OutputSha256})"));
        }

        return report.Succeeded ? ExitSuccess : ExitError;
    }

    private enum BclPatchTarget
    {
        PrivateXml,
        Process,
        ReflectionMetadata,
    }

    private static BclPatchTarget ResolvePatchTarget(string input)
    {
        string fileName = Path.GetFileName(input);
        if (string.Equals(fileName, "System.Diagnostics.Process.dll", StringComparison.OrdinalIgnoreCase))
            return BclPatchTarget.Process;
        if (string.Equals(fileName, "System.Reflection.Metadata.dll", StringComparison.OrdinalIgnoreCase))
            return BclPatchTarget.ReflectionMetadata;
        return BclPatchTarget.PrivateXml;
    }

    private static bool TryReadOptionValue(string[] args, ref int index, string option, TextWriter stderr, out string value)
    {
        if (index + 1 >= args.Length || args[index + 1].StartsWith('-'))
        {
            stderr.WriteLine(Invariant($"error: {option} requires a value."));
            PrintUsage(stderr);
            value = string.Empty;
            return false;
        }

        index++;
        value = args[index];
        return true;
    }

    private static bool TryResolveGameAssemblyPath(string input, out string assemblyPath, out string? error)
    {
        if (Directory.Exists(input))
        {
            string fullDirectory = Path.GetFullPath(input);
            string candidate = Path.Combine(fullDirectory, GamePatcher.DefaultGameAssemblyFileName);
            if (!File.Exists(candidate))
            {
                assemblyPath = string.Empty;
                error = $"Game assembly '{GamePatcher.DefaultGameAssemblyFileName}' was not found in '{fullDirectory}'.";
                return false;
            }

            assemblyPath = candidate;
            error = null;
            return true;
        }

        assemblyPath = Path.GetFullPath(input);
        error = null;
        return true;
    }

    private static IEnumerable<string> GetPlannedOutputAssemblies(bool directoryInput, string inputDirectory, string outputDirectory, string? singleInputAssembly)
    {
        if (!directoryInput)
        {
            if (singleInputAssembly is not null)
            {
                yield return Path.Combine(outputDirectory, Path.GetFileName(singleInputAssembly));
            }

            yield break;
        }

        var targetFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { GamePatcher.DefaultGameAssemblyFileName };
        foreach (GamePatchDefinition definition in GamePatcher.Passes)
        {
            if (!string.IsNullOrEmpty(definition.TargetAssembly))
            {
                targetFileNames.Add(definition.TargetAssembly + ".dll");
            }
        }

        foreach (string fileName in targetFileNames)
        {
            string? present = null;
            try
            {
                present = Directory.EnumerateFiles(inputDirectory, "*", SearchOption.TopDirectoryOnly)
                    .FirstOrDefault(path => string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Validation/report collision check is best-effort if the input directory cannot be enumerated.
            }

            if (present is not null)
            {
                yield return Path.Combine(outputDirectory, Path.GetFileName(present));
            }
        }
    }

    private static bool IsInsideDirectory(string filePath, string directory)
    {
        if (string.IsNullOrEmpty(directory))
        {
            return false;
        }

        string normalizedDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        string normalizedFile = Path.GetFullPath(filePath);
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string prefix = normalizedDirectory + Path.DirectorySeparatorChar;
        return normalizedFile.StartsWith(prefix, comparison)
            || string.Equals(normalizedFile, normalizedDirectory, comparison);
    }

    private static bool ReportDiagnostics(GamePatchReport report, TextWriter stderr)
    {
        foreach (string warning in report.Warnings)
        {
            stderr.WriteLine(Invariant($"warning: {warning}"));
        }

        foreach (string error in report.Errors)
        {
            stderr.WriteLine(Invariant($"error: {error}"));
        }

        bool failed = report.Errors.Count > 0;
        if (report.Operation == "apply")
        {
            failed |= ReportRequiredPassFailures(report.Passes, label: null, stderr);
        }

        return failed;
    }

    private static bool ReportDiagnostics(GamePatchSetReport report, TextWriter stderr)
    {
        foreach (string warning in report.Warnings)
        {
            stderr.WriteLine(Invariant($"warning: {warning}"));
        }

        foreach (string error in report.Errors)
        {
            stderr.WriteLine(Invariant($"error: {error}"));
        }

        bool failed = report.Errors.Count > 0;
        if (report.Operation == "apply")
        {
            foreach (GameAssemblyPatchReport assembly in report.Assemblies)
            {
                if (assembly.Present)
                {
                    failed |= ReportRequiredPassFailures(assembly.Report.Passes, assembly.TargetAssembly, stderr);
                }
            }
        }

        return failed;
    }

    private static bool ReportRequiredPassFailures(IReadOnlyList<GamePatchResult> passes, string? label, TextWriter stderr)
    {
        bool failed = false;
        foreach (GamePatchResult pass in passes)
        {
            // Every pass present in an apply report was explicitly requested (--pass / enabling flag) or
            // auto-enabled by a supplied prerequisite; opt-in/conditional passes are not emitted otherwise,
            // so a non-"already patched" Unsupported/Skipped result always fails the requested apply.
            bool alreadyPatched = pass.Status == GamePatchStatus.Skipped
                && pass.Reason.Contains("already patched", StringComparison.OrdinalIgnoreCase);
            if (pass.Status is GamePatchStatus.Applied or GamePatchStatus.Available || alreadyPatched)
            {
                continue;
            }

            string where = label is null ? "" : $" on '{label}'";
            stderr.WriteLine(Invariant($"error: required pass '{pass.Id}' did not apply{where} (status {pass.Status}): {pass.Reason}"));
            failed = true;
        }

        return failed;
    }

    private static void PrintSetReportSummary(string operation, GamePatchSetReport report, TextWriter stdout)
    {
        if (operation == "Scan")
        {
            stdout.WriteLine(Invariant($"Scan: game directory {report.GameDirectory}"));
        }
        else
        {
            stdout.WriteLine(Invariant($"Apply: game directory {report.GameDirectory} -> {report.OutputDirectory}"));
        }

        GamePatchSummary summary = report.Summary;
        stdout.WriteLine(Invariant(
            $"Assemblies: {summary.AssembliesTargeted} targeted, {summary.AssembliesPresent} present, {summary.AssembliesWritten} written"));
        if (operation == "Scan")
        {
            stdout.WriteLine(Invariant(
                $"Passes overall: {summary.PassesAvailable} available, {summary.PassesSkipped} skipped, {summary.PassesUnsupported} unsupported"));
        }
        else
        {
            stdout.WriteLine(Invariant(
                $"Passes overall: {summary.PassesApplied} applied, {summary.PassesSkipped} skipped, {summary.PassesUnsupported} unsupported"));
        }

        foreach (GameAssemblyPatchReport assembly in report.Assemblies)
        {
            GamePatchReport assemblyReport = assembly.Report;
            if (!assembly.Present)
            {
                stdout.WriteLine(Invariant($"  [{assembly.TargetAssembly}] not found"));
            }
            else if (assemblyReport.Game is { } game)
            {
                string fileVersion = game.FileVersion is null ? string.Empty : Invariant($", file {game.FileVersion}");
                stdout.WriteLine(Invariant($"  [{assembly.TargetAssembly}] {game.AssemblyName} {game.AssemblyVersion}{fileVersion} (MVID {game.ModuleVersionId})"));
                stdout.WriteLine(Invariant($"    Input: {game.AssemblyPath}"));
                stdout.WriteLine(Invariant($"    Input SHA-256: {game.Sha256}"));
            }
            else
            {
                stdout.WriteLine(Invariant($"  [{assembly.TargetAssembly}] no input assembly could be read."));
            }

            int available = assemblyReport.Passes.Count(pass => pass.Status == GamePatchStatus.Available);
            int applied = assemblyReport.Passes.Count(pass => pass.Status == GamePatchStatus.Applied);
            int skipped = assemblyReport.Passes.Count(pass => pass.Status == GamePatchStatus.Skipped);
            int unsupported = assemblyReport.Passes.Count(pass => pass.Status == GamePatchStatus.Unsupported);
            stdout.WriteLine(operation == "Scan"
                ? Invariant($"    Passes: {available} available, {skipped} skipped, {unsupported} unsupported")
                : Invariant($"    Passes: {applied} applied, {skipped} skipped, {unsupported} unsupported"));

            foreach (GamePatchResult pass in assemblyReport.Passes)
            {
                stdout.WriteLine(Invariant($"      [{pass.Status}] {pass.Id}: {pass.Reason}"));
                foreach (GamePatchChange change in pass.Changes)
                {
                    stdout.WriteLine(Invariant(
                        $"          {change.Method}: {change.Edit} ({change.InstructionsBefore} -> {change.InstructionsAfter} instr, {change.InstructionsChanged} changed)"));
                }
            }

            if (assemblyReport.Output is { } output)
            {
                stdout.WriteLine(Invariant(
                    $"    Output SHA-256: {output.Sha256} ({output.FileSizeBytes} bytes, MVID {output.ModuleVersionId}, verified={output.Verified}, path={output.AssemblyPath})"));
            }
        }
    }

    private static void PrintReportSummary(string operation, GamePatchReport report, TextWriter stdout)
    {
        if (report.Game is { } game)
        {
            string fileVersion = game.FileVersion is null ? string.Empty : Invariant($", file {game.FileVersion}");
            stdout.WriteLine(Invariant($"{operation}: {game.AssemblyName} {game.AssemblyVersion}{fileVersion} (MVID {game.ModuleVersionId})"));
            stdout.WriteLine(Invariant($"Input: {game.AssemblyPath}"));
            stdout.WriteLine(Invariant($"Input SHA-256: {game.Sha256}"));
        }
        else
        {
            stdout.WriteLine(Invariant($"{operation}: no input assembly could be read."));
        }

        int available = report.Passes.Count(pass => pass.Status == GamePatchStatus.Available);
        int applied = report.Passes.Count(pass => pass.Status == GamePatchStatus.Applied);
        int skipped = report.Passes.Count(pass => pass.Status == GamePatchStatus.Skipped);
        int unsupported = report.Passes.Count(pass => pass.Status == GamePatchStatus.Unsupported);
        stdout.WriteLine(operation == "Scan"
            ? Invariant($"Passes: {available} available, {skipped} skipped, {unsupported} unsupported")
            : Invariant($"Passes: {applied} applied, {skipped} skipped, {unsupported} unsupported"));

        foreach (GamePatchResult pass in report.Passes)
        {
            stdout.WriteLine(Invariant($"  [{pass.Status}] {pass.Id}: {pass.Reason}"));
            foreach (GamePatchChange change in pass.Changes)
            {
                stdout.WriteLine(Invariant(
                    $"      {change.Method}: {change.Edit} ({change.InstructionsBefore} -> {change.InstructionsAfter} instr, {change.InstructionsChanged} changed)"));
            }
        }

        if (report.Output is { } output)
        {
            stdout.WriteLine(Invariant(
                $"Output SHA-256: {output.Sha256} ({output.FileSizeBytes} bytes, MVID {output.ModuleVersionId}, verified={output.Verified})"));
        }
    }

    private static int UsageError(TextWriter stderr, string message)
    {
        stderr.WriteLine(Invariant($"error: {message}"));
        PrintUsage(stderr);
        return ExitUsage;
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("Usage:");
        writer.WriteLine("  StardewMAPI.Nx.GamePatcher.Cli list");
        writer.WriteLine("  StardewMAPI.Nx.GamePatcher.Cli scan <gameDir|assembly.dll> [--json <out.json>]");
        writer.WriteLine("  StardewMAPI.Nx.GamePatcher.Cli apply --game-dir <dir|dll> --output-dir <dir> [--pass <id>...] [--zlib-saves|--json-saves] [--save-timing] [--fps-profile] [--switch-osk] [--content-readers <ContentReaders.dll>] [--content-root [<root>]] [--mod-content-images <StardewMAPI.Nx.ModContent.dll>] [--reference-dir <dir>...] [--json <report.json>]");
        writer.WriteLine("  StardewMAPI.Nx.GamePatcher.Cli patch-bcl --input <System.Private.Xml.dll|System.Diagnostics.Process.dll> --output <dll>");
        writer.WriteLine();
        writer.WriteLine("Commands:");
        writer.WriteLine("  list    List the available game patch passes and the target assembly of each pass.");
        writer.WriteLine("  scan    Report whether each pass is available on the assembly (read-only; prints JSON when --json is omitted).");
        writer.WriteLine("          For a directory, scans Stardew Valley.dll plus every additional target assembly declared by a pass");
        writer.WriteLine("          (for example Newtonsoft.Json.dll): present targets report per-pass availability, absent targets report skipped.");
        writer.WriteLine("  apply   Copy and patch the selected passes (all when --pass is omitted) into --output-dir and write the report");
        writer.WriteLine("          to --json or <output-dir>/game-patch-report.json. For a directory, every target assembly required by the");
        writer.WriteLine("          selected passes (Stardew Valley.dll plus e.g. Newtonsoft.Json.dll when present) is copied and patched");
        writer.WriteLine("          atomically and independently; an absent additional target is reported as skipped, never as an error.");
        writer.WriteLine("          --content-readers <ContentReaders.dll> enables the register-baked-content-readers pass (selected by");
        writer.WriteLine("          default when this option is supplied) and adds a ContentReaders assembly reference/call to Game1..ctor.");
        writer.WriteLine("          --content-root [<root>] enables the nsp-content-root pass (selected by default when supplied; root");
        writer.WriteLine("          defaults to romfs:/Content): GameRunner..ctor uses the root when STARDEWMAPI_NX_CONTENT_ROOT is set");
        writer.WriteLine("          and keeps Content on SD otherwise; LocalizedContentManager.GetContentRoot() returns /switch/StardewMAPI-nx/Content.");
        writer.WriteLine("          --mod-content-images <StardewMAPI.Nx.ModContent.dll> enables the use-managed-mod-content-images pass");
        writer.WriteLine("          (target StardewModdingAPI; selected by default when this option is supplied) and rewrites");
        writer.WriteLine("          ModContentManager.LoadRawImageData to decode PNG mod content with the managed helper instead of SkiaSharp.");
        writer.WriteLine("          --zlib-saves enables the opt-in compress-saves-zlib pass (selected in addition to the default passes;");
        writer.WriteLine("          with --pass it is added to that list): SaveGame.getSaveEnumerator() writes the main save file");
        writer.WriteLine("          zlib-compressed (Ionic.Zlib.ZlibStream.CompressBuffer; first byte 0x78, ~30x smaller, like the");
        writer.WriteLine("          official Switch save) while SaveGameInfo stays plain XML. Off by default until hardware-verified;");
        writer.WriteLine("          SaveGame.TryReadSaveFile already auto-detects zlib (0x78) on load.");
        writer.WriteLine("          --json-saves enables the opt-in json-saves pass (selected in addition to the default passes; with");
        writer.WriteLine("          --pass it is added to that list): the main save file is written/read as a generated typed JSON");
        writer.WriteLine("          container (SJ01 magic + zlib; SaveJsonCodec.Write/Deserialize in SaveSerialization.dll, which");
        writer.WriteLine("          must sit next to Stardew Valley.dll and be AOT-compiled). SaveGameInfo stays plain XML; legacy");
        writer.WriteLine("          plain-XML and zlib-XML saves still load through the codec fallback. Mutually exclusive with --zlib-saves.");
        writer.WriteLine("          --save-timing enables the opt-in diagnostic save-timing pass (selected in addition to the default");
        writer.WriteLine("          passes; with --pass it is added to that list): adds StardewMAPI.Nx.Diagnostics.SaveTiming.Mark(string)");
        writer.WriteLine("          calls that print 'save-timing: <label> t=<ms>ms' to stdout (launcher.log) at the save/load phase");
        writer.WriteLine("          boundaries. Diagnostic builds only; never enabled by default.");
        writer.WriteLine("          --fps-profile enables the opt-in diagnostic fps-profile pass (selected in addition to the default");
        writer.WriteLine("          passes; with --pass it is added to that list): adds StardewMAPI.Nx.Diagnostics.FpsProfile.Begin/End(int)");
        writer.WriteLine("          slot timers (17 game-loop methods incl. GameRunner.Update/Draw + 5 wrapped hot call sites: xTile");
        writer.WriteLine("          Layer.Draw, Object.draw, TerrainFeature.draw, Object.updateWhenCurrentLocation, TerrainFeature.tickUpdate)");
        writer.WriteLine("          and a Frame() call that print two lines per second to stdout (launcher.log): 'fps-profile: frames=..");
        writer.WriteLine("          avg=..us gap=..us update=..us draw=..us world=..us lighting=..us lightmap=..us weather=..us hud=..us");
        writer.WriteLine("          upd.loc=..us loc.draw=..us loc.water=..us loc.floor=..us loc.above=..us loc.front=..us loc.upd=..us");
        writer.WriteLine("          loc.upd2=..us tile=..us obj.draw=..us tf.draw=..us obj.upd=..us tf.upd=..us runner.upd=..us");
        writer.WriteLine("          runner.draw=..us gc=g0/g1/g2 allocDelta=..kB updCalls=..n' (avg and gap are per-frame means; slot");
        writer.WriteLine("          values are window totals in us) and 'fps-profile-max: frame=..us gap=..us update=..us ...");
        writer.WriteLine("          runner.draw=..us gcDelta=g0/g1/g2' (worst frame / worst single gap / worst single call per slot + GC");
        writer.WriteLine("          collections of the window). gap = time from the end of Game1.Draw (after Frame()) to the next");
        writer.WriteLine("          Game1.Update entry (rest of GameRunner.Draw, EndDraw/present, event poll, fixed-timestep wait and");
        writer.WriteLine("          GameRunner.Update head); avg - runner.upd - runner.draw = time outside the GameRunner callbacks;");
        writer.WriteLine("          runner.upd/runner.draw wrap GameRunner.Update/Draw. updCalls = Game1.Update calls in the window");
        writer.WriteLine("          (fixed-timestep catch-up runs 2 Updates for 1 Draw: updCalls > frames). Pair with the native");
        writer.WriteLine("          mgruntime profiler (MGRUNTIME_PROFILE=1 or the toggle file /switch/StardewMAPI-nx/mgruntime-profile.flag");
        writer.WriteLine("          -> 'mg-profile:' lines) for draw-call / state-change / Vulkan CPU and present pacing (acquire/");
        writer.WriteLine("          prepare/presentAll) numbers. Diagnostic builds only.");
        writer.WriteLine("          --switch-osk enables the opt-in switch-osk pass (selected in addition to the default passes; with");
        writer.WriteLine("          --pass it is added to that list): adds StardewMAPI.Nx.Diagnostics.OskBridge and hooks");
        writer.WriteLine("          Game1.showTextEntry(TextBox) so text input fields open the Nintendo Switch system keyboard (libnx");
        writer.WriteLine("          swkbd applet via the launcher's stmapi_show_keyboard) instead of the in-game TextEntryMenu; OK writes");
        writer.WriteLine("          the text back and submits it, Cancel keeps the old text, and an unavailable native keyboard falls");
        writer.WriteLine("          back to the in-game keyboard unchanged. Switch builds only (needs src/native/switch_osk.c linked).");
        writer.WriteLine("          --reference-dir <dir> adds a Cecil assembly-resolver search directory (repeatable) for metadata");
        writer.WriteLine("          constants whose types live in assemblies not next to the input (e.g. MonoGame.Framework.dll when");
        writer.WriteLine("          patching StardewModdingAPI.dll outside the game directory).");
        writer.WriteLine("  patch-bcl");
        writer.WriteLine("          Patches an IL-only mono-nx SDK BCL assembly, selected by the input file name:");
        writer.WriteLine("          - System.Private.Xml.dll: makes the .NET 9/10 reflection XML serializer resolve inherited ShouldSerialize");
        writer.WriteLine("            methods and collection Add methods unambiguously (Stardew 1.6 saves under reflection-only XmlSerializer);");
        writer.WriteLine("          - System.Diagnostics.Process.dll: replaces the unsupported-OS placeholder (every member throws");
        writer.WriteLine("            PlatformNotSupportedException) with an in-process shim: cached GetCurrentProcess(), WorkingSet64/");
        writer.WriteLine("            PrivateMemorySize64 = GC.GetTotalMemory(false), zero Handle/ProcessorAffinity, Normal PriorityClass,");
        writer.WriteLine("            no-op Start/Kill/priority/affinity/ProcessStartInfo members. Both patches are idempotent.");
        writer.WriteLine("          The input file is never modified.");
        writer.WriteLine();
        writer.WriteLine("Exit codes: 0 success (skipped/unsupported passes included), 1 I/O, validation or apply error, 2 usage error.");
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
