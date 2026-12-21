using System.Diagnostics;
using System.Globalization;

namespace StardewMAPI.Nx.Cli;

/// <summary>
/// Standalone <c>stardewmapi-nx nsp</c> command: runs <c>scripts/stage_nsp.sh</c> (directly or wrapped
/// in the toolchain Docker image), logs to <c>&lt;workdir&gt;/logs/nsp.log</c> and reports the published
/// NSP artifacts. Key material is never read or logged; only the resolved key path is passed through.
/// </summary>
internal static class NspCommand
{
    public static async Task<int> ExecuteAsync(CommandOptions options, ConsoleUi ui, CancellationToken ct)
    {
        var repositoryRoot = RepoLocator.FindRepositoryRoot();
        var workdir = CommandSupport.ResolveWorkdir(options.Workdir);
        var outputDir = NspSupport.ResolveOutputDir(options.OutputDir, workdir);
        var version = string.IsNullOrWhiteSpace(options.Version) ? CliInfo.Version : options.Version.Trim();
        var scriptsDir = CommandSupport.ResolveOptionalPath(options.ScriptsDir)
            ?? (repositoryRoot is null ? null : Path.Combine(repositoryRoot, "scripts"));
        var useDocker = BuildOrchestrator.ShouldUseDocker(options, "nsp", repositoryRoot, scriptsDir);
        var dockerImage = string.IsNullOrWhiteSpace(options.DockerImage) ? BuildOrchestrator.DefaultDockerImage : options.DockerImage.Trim();
        var bashPath = BuildOrchestrator.ResolveBash();
        var validate = !options.DryRun;
        var startedAt = DateTimeOffset.UtcNow;
        var stopwatch = Stopwatch.StartNew();

        var errors = new List<BuildError>();
        var warnings = new List<string>();
        void AddError(string code, string message, int exitCode) => errors.Add(new BuildError(code, message, exitCode));
        void AddWarning(string message) => warnings.Add(message);
        void Problem(string code, string message, int exitCode)
        {
            if (validate)
            {
                AddError(code, message, exitCode);
            }
            else
            {
                AddWarning($"[{code}] {message}");
            }
        }

        var layout = BuildLayout.Resolve(workdir);
        var scriptPath = scriptsDir is null ? "scripts/stage_nsp.sh" : Path.Combine(scriptsDir, "stage_nsp.sh");
        var spec = NspSupport.BuildStage(
            options,
            workdir,
            outputDir,
            version,
            repositoryRoot,
            Path.Combine(layout.PrepareDir, "game", "Content"),
            useDocker,
            validate,
            AddError,
            AddWarning);

        if (useDocker)
        {
            if (repositoryRoot is null)
            {
                Problem("DOCKER_REPO_REQUIRED", "Docker-wrapped stages (aot/link/nsp) need the repository root to mount /repo; set STARDEWMAPI_NX_ROOT or run from inside the checkout.", 3);
            }
            else if (scriptsDir is not null && !BuildOrchestrator.PathsEqual(scriptsDir, Path.Combine(repositoryRoot, "scripts")))
            {
                Problem("DOCKER_SCRIPTS_UNSUPPORTED", "Docker-wrapped stages (aot/link/nsp) always run /repo/scripts/stage_*.sh; --scripts-dir is only supported with --no-docker.", 3);
            }
        }

        if (validate)
        {
            if (scriptsDir is null)
            {
                AddError("SCRIPTS_DIR_NOT_FOUND", "Repository scripts directory was not found. Set STARDEWMAPI_NX_ROOT to the StardewMAPI-nx checkout or pass --scripts-dir <dir>.", 3);
            }
            else if (!File.Exists(scriptPath))
            {
                AddError("STAGE_SCRIPT_NOT_FOUND", $"Canonical stage script not found: {scriptPath} (looking in {scriptsDir}; repository root: {repositoryRoot ?? "<unknown>"}).", 3);
            }
        }
        else if (!File.Exists(scriptPath))
        {
            warnings.Add($"Stage script not found (dry run): {scriptPath}");
        }

        if (!spec.NoContent)
        {
            var patchCheck = NspSupport.CheckPatchContentRoot(layout.PatchDir);
            if (patchCheck.Code is not null)
            {
                warnings.Add($"[{patchCheck.Code}] {patchCheck.Message}");
            }
        }

        var state = new BuildExecutionPlan
        {
            Layout = layout,
            Version = version,
            OutputDir = outputDir,
            RepoRoot = repositoryRoot,
            ScriptsDir = scriptsDir,
            DockerImage = dockerImage,
            BashPath = bashPath,
            NspRequested = true,
            NspKeysPath = spec.KeysPath,
            NspContentDir = spec.NoContent ? null : spec.ContentDir,
            NspTitleId = spec.TitleId,
            NspNoContent = spec.NoContent,
        };
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        if (useDocker)
        {
            environment["STARDEWMAPI_NX_WORKDIR"] = "/workdir";
        }

        var stage = new OrchestratedStage("nsp", 1, "scripts/stage_nsp.sh", scriptPath, spec.Arguments, environment, useDocker, null)
        {
            DockerMounts = spec.Mounts,
        };
        var argv = BuildOrchestrator.BuildCommandLine(state, stage);

        if (options.DryRun)
        {
            var dryRunDocument = new NspResultDocument
            {
                Success = errors.Count == 0,
                DryRun = true,
                Workdir = workdir,
                OutputDir = outputDir,
                PackageVersion = version,
                TitleId = spec.TitleId,
                Title = spec.Title,
                Author = spec.Author,
                NoContent = spec.NoContent,
                Command = argv,
                Docker = useDocker,
                Warnings = [.. warnings],
                Errors = [.. errors.Select(FormatError)],
                StartedAt = startedAt.ToString("O"),
                FinishedAt = DateTimeOffset.UtcNow.ToString("O"),
                DurationMs = stopwatch.ElapsedMilliseconds,
            };
            return Emit(options, ui, dryRunDocument, () =>
            {
                ui.Title($"{CliInfo.Name} nsp", "dry run - nothing executed");
                PrintInputs(ui, spec, workdir, outputDir, scriptPath, useDocker, dockerImage);
                ui.Section("Dry run");
                ui.Line("  No files were written and no stage was executed. Planned command:");
                ui.Line($"  {BuildOrchestrator.FormatCommand(argv)}");
                PrintWarnings(ui, warnings, "NSP warnings");
            }, errors.Count == 0 ? 0 : errors.Max(static error => error.ExitCode));
        }

        if (errors.Count > 0)
        {
            foreach (var error in errors)
            {
                ui.Error(error.Message);
            }

            var exitCode = errors.Max(static error => error.ExitCode);
            var failedDocument = new NspResultDocument
            {
                Success = false,
                DryRun = false,
                Workdir = workdir,
                OutputDir = outputDir,
                PackageVersion = version,
                TitleId = spec.TitleId,
                Title = spec.Title,
                Author = spec.Author,
                NoContent = spec.NoContent,
                Command = argv,
                Docker = useDocker,
                ExitCode = exitCode,
                Error = $"preflight failed with {errors.Count} error(s)",
                Warnings = [.. warnings],
                Errors = [.. errors.Select(FormatError)],
                StartedAt = startedAt.ToString("O"),
                FinishedAt = DateTimeOffset.UtcNow.ToString("O"),
                DurationMs = stopwatch.ElapsedMilliseconds,
            };
            return Emit(options, ui, failedDocument, () => PrintWarnings(ui, warnings, "NSP warnings"), exitCode);
        }

        var logPath = Path.Combine(layout.LogsDir, "nsp.log");
        var workingDirectory = repositoryRoot is not null && Directory.Exists(repositoryRoot)
            ? repositoryRoot
            : Environment.CurrentDirectory;
        if (!options.Json)
        {
            ui.Info($"stage 'nsp': {BuildOrchestrator.FormatCommand(argv)}");
        }

        var run = await BuildOrchestrator.RunLoggedAsync(argv, environment, workingDirectory, logPath, ct).ConfigureAwait(false);
        if (!run.Started || run.ExitCode != 0)
        {
            var message = run.Started
                ? $"stage 'nsp' failed with exit code {run.ExitCode} (log: {logPath})."
                : $"stage 'nsp' could not be started: {run.Error}";
            var exitCode = run.Started ? (run.ExitCode == 0 ? 1 : run.ExitCode) : 3;
            ui.Error(message);
            if (!options.Json)
            {
                BuildOrchestrator.PrintTail(ui, run.Tail);
            }

            var failedDocument = new NspResultDocument
            {
                Success = false,
                DryRun = false,
                Workdir = workdir,
                OutputDir = outputDir,
                PackageVersion = version,
                TitleId = spec.TitleId,
                Title = spec.Title,
                Author = spec.Author,
                NoContent = spec.NoContent,
                Command = argv,
                Docker = useDocker,
                Log = logPath,
                ExitCode = exitCode,
                Error = message,
                Tail = run.Tail,
                Warnings = [.. warnings],
                Errors = [message],
                StartedAt = startedAt.ToString("O"),
                FinishedAt = DateTimeOffset.UtcNow.ToString("O"),
                DurationMs = stopwatch.ElapsedMilliseconds,
            };
            return Emit(options, ui, failedDocument, () => PrintWarnings(ui, warnings, "NSP warnings"), exitCode);
        }

        var nspPath = NspSupport.FindNspFile(outputDir, version);
        if (nspPath is null)
        {
            var expected = Path.Combine(outputDir, $"StardewMAPI-nx-{NspSupport.SafeVersion(version)}.nsp");
            var message = $"stage 'nsp' exited 0 but no NSP was produced at {expected} (log: {logPath}).";
            ui.Error(message);
            var missingDocument = new NspResultDocument
            {
                Success = false,
                DryRun = false,
                Workdir = workdir,
                OutputDir = outputDir,
                PackageVersion = version,
                TitleId = spec.TitleId,
                Title = spec.Title,
                Author = spec.Author,
                NoContent = spec.NoContent,
                Command = argv,
                Docker = useDocker,
                Log = logPath,
                ExitCode = 1,
                Error = message,
                Tail = run.Tail,
                Warnings = [.. warnings],
                Errors = [message],
                StartedAt = startedAt.ToString("O"),
                FinishedAt = DateTimeOffset.UtcNow.ToString("O"),
                DurationMs = stopwatch.ElapsedMilliseconds,
            };
            return Emit(options, ui, missingDocument, () => { }, 1);
        }

        if (options.Zip)
        {
            var manifestPath = Path.Combine(outputDir, "nsp-manifest.json");
            var zip = NspSupport.CreateNspZip(nspPath, manifestPath, version, outputDir);
            if (zip.Error is not null)
            {
                var message = $"NSP zip creation failed: {zip.Error}";
                ui.Error(message);
                var artifacts = NspSupport.CollectNspArtifacts(outputDir, version, nspPath);
                var zipFailedDocument = new NspResultDocument
                {
                    Success = false,
                    DryRun = false,
                    Workdir = workdir,
                    OutputDir = outputDir,
                    PackageVersion = version,
                    TitleId = spec.TitleId,
                    Title = spec.Title,
                    Author = spec.Author,
                    NoContent = spec.NoContent,
                    Command = argv,
                    Docker = useDocker,
                    Log = logPath,
                    ExitCode = 1,
                    Error = message,
                    Tail = run.Tail,
                    Artifacts = artifacts,
                    Warnings = [.. warnings],
                    Errors = [message],
                    StartedAt = startedAt.ToString("O"),
                    FinishedAt = DateTimeOffset.UtcNow.ToString("O"),
                    DurationMs = stopwatch.ElapsedMilliseconds,
                };
                return Emit(options, ui, zipFailedDocument, () => PrintWarnings(ui, warnings, "NSP warnings"), 1);
            }
        }

        var finalArtifacts = NspSupport.CollectNspArtifacts(outputDir, version, nspPath);
        var document = new NspResultDocument
        {
            Success = true,
            DryRun = false,
            Workdir = workdir,
            OutputDir = outputDir,
            PackageVersion = version,
            TitleId = spec.TitleId,
            Title = spec.Title,
            Author = spec.Author,
            NoContent = spec.NoContent,
            Command = argv,
            Docker = useDocker,
            Log = logPath,
            ExitCode = 0,
            Artifacts = finalArtifacts,
            Warnings = [.. warnings],
            Errors = [],
            StartedAt = startedAt.ToString("O"),
            FinishedAt = DateTimeOffset.UtcNow.ToString("O"),
            DurationMs = stopwatch.ElapsedMilliseconds,
        };
        return Emit(options, ui, document, () => PrintSuccess(ui, document, spec, nspPath, workdir, outputDir, logPath), 0);
    }

    private static string FormatError(BuildError error) => $"[{error.Code}] {error.Message}";

    private static int Emit(CommandOptions options, ConsoleUi ui, NspResultDocument document, Action printHuman, int exitCode)
    {
        if (options.Json)
        {
            var json = CliJson.Serialize(document);
            if (options.JsonOutputPath is null)
            {
                ui.WriteJson(json);
                return exitCode;
            }

            if (!JsonReportFile.TryWrite(options.JsonOutputPath, json, ui, out _))
            {
                return 1;
            }
        }

        printHuman();
        return exitCode;
    }

    private static void PrintInputs(
        ConsoleUi ui,
        NspStageBuild spec,
        string workdir,
        string outputDir,
        string scriptPath,
        bool useDocker,
        string dockerImage)
    {
        ui.Section("Inputs");
        ui.KeyValues(
        [
            ("Work directory", workdir),
            ("Output directory", outputDir),
            ("Title id", spec.TitleId),
            ("Title", spec.Title),
            ("Author", spec.Author),
            ("Content", spec.NoContent ? "not embedded (--no-content)" : spec.ContentDir),
            ("Keys", spec.KeysPath is null ? "<not found>" : $"{spec.KeysPath} [{(spec.KeysSource ?? "discovery")}] (read-only; values never printed)"),
            ("Docker", useDocker ? dockerImage : "no"),
            ("Script", scriptPath),
        ]);
    }

    private static void PrintWarnings(ConsoleUi ui, IReadOnlyList<string> warnings, string title)
    {
        if (warnings.Count == 0)
        {
            return;
        }

        ui.Section($"{title} ({warnings.Count})");
        foreach (var warning in warnings)
        {
            ui.Line($"  {ui.Yellow("warning:")} {warning}");
        }
    }

    private static void PrintSuccess(
        ConsoleUi ui,
        NspResultDocument document,
        NspStageBuild spec,
        string nspPath,
        string workdir,
        string outputDir,
        string logPath)
    {
        ui.Title($"{CliInfo.Name} nsp");
        ui.Section("Output");
        var nspArtifact = document.Artifacts.FirstOrDefault(static artifact => artifact.Name == "nsp");
        var manifestArtifact = document.Artifacts.FirstOrDefault(static artifact => artifact.Name == "nsp-manifest");
        var zipArtifact = document.Artifacts.FirstOrDefault(static artifact => artifact.Name == "nsp-zip");
        ui.KeyValues(
        [
            ("NSP", nspArtifact is null ? nspPath : $"{nspArtifact.Path} ({nspArtifact.Bytes} bytes, sha256 {nspArtifact.Sha256})"),
            ("NSP manifest", manifestArtifact?.Path),
            ("NSP zip", zipArtifact is null ? null : $"{zipArtifact.Path} ({zipArtifact.Bytes} bytes, sha256 {zipArtifact.Sha256})"),
            ("Title id", spec.TitleId),
            ("Content embedded", spec.NoContent ? "no (--no-content)" : "yes"),
            ("Output directory", outputDir),
            ("Work directory", workdir),
            ("Log", logPath),
            ("Duration", $"{document.DurationMs} ms"),
        ]);

        if (document.Artifacts.Length > 0)
        {
            ui.Blank();
            ui.Line($"  {ui.Bold("Artifacts:")}");
            foreach (var artifact in document.Artifacts)
            {
                ui.Bullet($"{artifact.Name}: {artifact.Path} ({artifact.Bytes} bytes, sha256 {artifact.Sha256})");
            }
        }

        PrintWarnings(ui, document.Warnings, "NSP warnings");
        ui.Blank();
        ui.Success($"NSP built in {document.DurationMs.ToString(CultureInfo.InvariantCulture)} ms: {nspPath}");
    }
}
