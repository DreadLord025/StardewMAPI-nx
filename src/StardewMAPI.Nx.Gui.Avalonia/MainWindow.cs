using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using StardewMAPI.Nx.Gui.Core;

namespace StardewMAPI.Nx.Gui.Avalonia;

/// <summary>
/// Cross-platform Builder window: mirrors the Windows WPF Builder (same settings, build arguments,
/// preflight checker, mod scan, stage progress, log classifier and process runner from Gui.Core).
/// Manual "Run preflight" first runs the CLI <c>provision</c> command (missing tools are downloaded
/// and configured automatically); Build runs the bundled CLI <c>build</c>, which auto-provisions.
/// </summary>
public sealed partial class MainWindow : Window
{
    private const int MaxLogLines = 5000;
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(600);

    private readonly BuildProcessRunner _runner = new();
    private readonly LogClassifier _logClassifier = new();
    private readonly OperationGate _operations = new();
    private readonly List<LogEntry> _logEntries = [];
    private readonly List<PreflightRowVm> _preflightRows = [];
    private readonly List<StageChipVm> _stageChips = [];
    private readonly Stopwatch _buildStopwatch = new();

    private readonly GuiSettings _settings;
    private readonly string? _loadError;
    private readonly IReadOnlyList<string> _startupLog;
    private readonly DispatcherTimer _preflightDebounceTimer;
    private readonly DispatcherTimer _modScanTimer;
    private readonly DispatcherTimer _statusTimer;

    private Palette _palette = Palette.For(false);
    private CliCapabilities _capabilities = CliCapabilities.None;
    private bool _capabilitiesKnown;
    private CancellationTokenSource? _operationCts;
    private CancellationTokenSource? _modScanCts;
    private StageProgressParser _stageParser = new();
    private bool _running;
    private int _buildGeneration;
    private PreflightRequest? _pendingPreflightRequest;
    private PreflightRequest? _lastAppliedPreflightRequest;
    private bool _preflightRunning;
    private bool _preflightManual;
    private bool _preflightQuiet;
    private bool _preflightForce;
    private int _preflightVersion;
    private string _lastPreflightSummary = string.Empty;
    private string _lastPreflightStatus = string.Empty;
    private bool _loaded;
    private bool _loadingControls;
    private bool _closingAfterSaveFailure;
    private string _lastOutputDir = string.Empty;
    private string _resolvedRepoRoot = string.Empty;
    private string? _settingsSaveError;
    private Task<BuildProcessResult>? _activeRunTask;
    private int _modScanVersion;

    public MainWindow(GuiSettings settings, string? loadError, IReadOnlyList<string> startupLog)
    {
        _settings = settings;
        _loadError = loadError;
        _startupLog = startupLog;
        BuildUi();

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statusTimer.Tick += (_, _) => UpdateElapsedStatus();
        _preflightDebounceTimer = new DispatcherTimer { Interval = DebounceDelay };
        _preflightDebounceTimer.Tick += (_, _) =>
        {
            _preflightDebounceTimer.Stop();
            FireAndForget(RunPreflightLoopAsync, "preflight");
        };
        _modScanTimer = new DispatcherTimer { Interval = DebounceDelay };
        _modScanTimer.Tick += (_, _) =>
        {
            _modScanTimer.Stop();
            FireAndForget(RunModScanAsync, "mods scan");
        };

        Opened += OnWindowOpened;
        Closing += OnWindowClosing;
        ActualThemeVariantChanged += (_, _) =>
        {
            if (_loaded && _settings.Theme == AppTheme.System)
            {
                UpdatePalette();
            }
        };
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        try
        {
            // Clamp to the available work area (like the WPF Builder) so the action dock and
            // status bar stay reachable on small/high-DPI displays, and reposition the clamped
            // window inside the work area (CenterScreen only centered the pre-clamp size).
            var screen = Screens.Primary;
            if (screen is not null)
            {
                var scaling = screen.Scaling > 0 ? screen.Scaling : 1.0;
                var work = screen.WorkingArea;
                var fit = WindowSizing.Fit(Width, Height, MinWidth, MinHeight, 0, 0, work.Width / scaling, work.Height / scaling);
                MinWidth = fit.MinWidth;
                MinHeight = fit.MinHeight;
                Width = fit.Width;
                Height = fit.Height;
                Position = new PixelPoint(
                    work.X + Math.Max(0, (int)Math.Round(fit.Left * scaling)),
                    work.Y + Math.Max(0, (int)Math.Round(fit.Top * scaling)));
            }

            _loaded = true;
            _resolvedRepoRoot = RepoLocator.FindRepoRoot(new SystemProbe(), _settings.RepoRoot, Environment.GetEnvironmentVariable(RepoLocator.RootEnvironmentVariable)) ?? string.Empty;
            LoadControlsFromSettings(_settings);
            _stageParser = new StageProgressParser(nspMode: _outputKindBox.SelectedIndex == 0);
            RebuildStageRows();
            ApplyTheme();
            foreach (var line in _startupLog)
            {
                AppendLog(line);
            }

            if (_loadError is not null)
            {
                SetStatus($"Settings could not be loaded ({_loadError}); defaults restored.");
            }

            UpdateActionButtons();
            // Quiet initial preflight: fills the panel without logging, saving or provisioning.
            RequestPreflight(immediate: true, logDetails: false, quiet: true);
        }
        catch (Exception ex)
        {
            AppendLog("error: startup failed: " + ex.Message);
            SetStatus("Startup failed: " + ex.Message);
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_loaded)
        {
            CaptureSettings();
            try
            {
                SettingsStore.Save(SettingsStore.DefaultPath, _settings);
                _closingAfterSaveFailure = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppendLog("error: could not save settings to " + SettingsStore.DefaultPath + ": " + ex.Message);
                SetStatus("Settings could not be saved: " + ex.Message + " — close again to discard your changes.");
                if (!_closingAfterSaveFailure)
                {
                    // Keep the window open once so the non-blocking warning is visible; a second
                    // close request proceeds (user chose to discard).
                    _closingAfterSaveFailure = true;
                    e.Cancel = true;
                    return;
                }
            }
        }

        _preflightDebounceTimer.Stop();
        _modScanTimer.Stop();
        _statusTimer.Stop();
        _pendingPreflightRequest = null;
        _preflightVersion++;
        _modScanVersion++;

        try
        {
            _modScanCts?.Cancel();
            _operationCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        // Let the cancelled runner finish killing its process tree and removing any Docker/Podman
        // container before the app exits (the run task completes without the UI dispatcher).
        try
        {
            _activeRunTask?.Wait(TimeSpan.FromSeconds(6));
        }
        catch (Exception ex) when (ex is AggregateException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    // ---- Theme ----

    private void ApplyTheme()
    {
        RequestedThemeVariant = _settings.Theme switch
        {
            AppTheme.Light => ThemeVariant.Light,
            AppTheme.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
        UpdatePalette();
    }

    private void UpdatePalette()
    {
        var systemDark = ActualThemeVariant == ThemeVariant.Dark;
        _palette = Palette.For(Palette.IsDark(_settings.Theme, systemDark));
        foreach (var binding in _themed)
        {
            binding.Apply(_palette);
        }

        RestyleLogEntries();
        RestylePreflightRows();
        RestyleStageChips();
    }

    private void OnThemeChanged()
    {
        if (!_loaded || _loadingControls)
        {
            return;
        }

        CaptureSettings();
        ApplyTheme();
        SaveSettingsQuietly();
    }

    // ---- Settings <-> controls ----

    private void LoadControlsFromSettings(GuiSettings settings)
    {
        _loadingControls = true;
        try
        {
            _gameDirBox.Text = settings.GameDir;
            _modsDirBox.Text = settings.ModsDir;
            _keysFileBox.Text = settings.KeysFile;
            _outputDirBox.Text = settings.OutputDir;
            _workDirBox.Text = string.IsNullOrWhiteSpace(settings.WorkDir) ? GuiSettings.DefaultWorkDir() : settings.WorkDir;
            _titleIdBox.Text = settings.TitleId;
            _titleNameBox.Text = settings.TitleName;
            _versionBox.Text = settings.Version;
            _iconPathBox.Text = settings.IconPath;
            _contentRootBox.Text = settings.ContentRoot;
            _inputsDirBox.Text = settings.InputsDir;
            _dockerImageBox.Text = settings.DockerImage;
            _cliDllBox.Text = settings.CliDll;
            _repoRootBox.Text = settings.RepoRoot;
            _outputKindBox.SelectedIndex = settings.OutputKind == OutputKind.SdPackage ? 1 : 0;
            _modAotBox.SelectedIndex = settings.ModAot == ModAotMode.Minimal ? 1 : 0;
            _aotModeBox.SelectedIndex = settings.AotMode == AotMode.Optimized ? 1 : 0;
            _dockerBox.SelectedIndex = Math.Clamp((int)settings.Docker, 0, 2);
            _themeBox.SelectedIndex = Math.Clamp((int)settings.Theme, 0, 2);
            _contentReadersCheck.IsChecked = settings.GenerateContentReaders;
            _jsonSavesCheck.IsChecked = settings.JsonSaves;
            _freshCheck.IsChecked = settings.Fresh;
            _lz4XnbCheck.IsChecked = settings.Lz4Xnb;
            _perfLoggingCheck.IsChecked = settings.PerformanceLogging;
        }
        finally
        {
            _loadingControls = false;
        }

        UpdateOptionStates();
        UpdateActionButtons();
    }

    private GuiSettings CaptureSettings()
    {
        _settings.GameDir = _gameDirBox.Text?.Trim() ?? string.Empty;
        _settings.ModsDir = _modsDirBox.Text?.Trim() ?? string.Empty;
        _settings.KeysFile = _keysFileBox.Text?.Trim() ?? string.Empty;
        _settings.OutputDir = _outputDirBox.Text?.Trim() ?? string.Empty;
        _settings.WorkDir = _workDirBox.Text?.Trim() ?? string.Empty;
        _settings.TitleId = _titleIdBox.Text?.Trim() ?? string.Empty;
        _settings.TitleName = _titleNameBox.Text?.Trim() ?? string.Empty;
        _settings.Version = _versionBox.Text?.Trim() ?? string.Empty;
        _settings.IconPath = _iconPathBox.Text?.Trim() ?? string.Empty;
        _settings.ContentRoot = _contentRootBox.Text?.Trim() ?? string.Empty;
        _settings.InputsDir = _inputsDirBox.Text?.Trim() ?? string.Empty;
        _settings.DockerImage = _dockerImageBox.Text?.Trim() ?? string.Empty;
        _settings.CliDll = _cliDllBox.Text?.Trim() ?? string.Empty;
        _settings.RepoRoot = _repoRootBox.Text?.Trim() ?? string.Empty;
        _settings.OutputKind = _outputKindBox.SelectedIndex == 1 ? OutputKind.SdPackage : OutputKind.Nsp;
        _settings.ModAot = _modAotBox.SelectedIndex == 1 ? ModAotMode.Minimal : ModAotMode.Full;
        _settings.AotMode = _aotModeBox.SelectedIndex == 1 ? AotMode.Optimized : AotMode.Fast;
        _settings.Docker = (DockerMode)Math.Clamp(_dockerBox.SelectedIndex, 0, 2);
        _settings.Theme = _themeBox.SelectedIndex switch
        {
            1 => AppTheme.Light,
            2 => AppTheme.Dark,
            _ => AppTheme.System,
        };
        _settings.GenerateContentReaders = _contentReadersCheck.IsChecked == true;
        _settings.JsonSaves = _jsonSavesCheck.IsChecked == true;
        _settings.Fresh = _freshCheck.IsChecked == true;
        _settings.Lz4Xnb = _lz4XnbCheck.IsChecked == true;
        _settings.PerformanceLogging = _perfLoggingCheck.IsChecked == true;
        return _settings;
    }

    private void OnOptionEdited(bool immediate)
    {
        if (!_loaded || _loadingControls)
        {
            return;
        }

        if (!_running)
        {
            ClearErrorBanner();
        }

        UpdateOptionStates();
        UpdateActionButtons();
        RequestPreflight(immediate, logDetails: false);
    }

    private void OnModsDirChanged()
    {
        OnOptionEdited(immediate: false);
        if (!_loaded || _loadingControls)
        {
            return;
        }

        CancelModScan();
        _modScanTimer.Stop();
        _modScanTimer.Start();
    }

    /// <summary>Invalidates any in-flight mod scan and cancels its CLI process (latest inputs win).</summary>
    private void CancelModScan()
    {
        _modScanVersion++;
        try
        {
            _modScanCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OnPathPicked(TextBox source)
    {
        if (ReferenceEquals(source, _modsDirBox))
        {
            _modScanTimer.Stop();
            FireAndForget(RunModScanAsync, "mods scan");
        }

        OnOptionEdited(immediate: true);
    }

    private async Task RunModScanAsync()
    {
        var modsDir = _modsDirBox.Text?.Trim() ?? string.Empty;
        if (modsDir.Length == 0)
        {
            CancelModScan(); // cleared by the user: invalidate any in-flight scan, no log noise
            return;
        }

        CancelModScan(); // supersede any older scan (cancels its CLI process)
        var version = _modScanVersion;
        var cts = new CancellationTokenSource();
        _modScanCts = cts;
        var repoRootOverride = _repoRootBox.Text?.Trim() ?? string.Empty;
        var cliDllOverride = _cliDllBox.Text?.Trim() ?? string.Empty;
        ModScanResult result;
        try
        {
            result = await Task.Run(() =>
            {
                var probe = new SystemProbe();
                var repoRoot = RepoLocator.FindRepoRoot(probe, repoRootOverride, Environment.GetEnvironmentVariable(RepoLocator.RootEnvironmentVariable));
                var resolvedModsDir = PathUtil.ResolveAgainstRoot(modsDir, repoRoot);
                var location = CliLocator.FindCliDll(probe, repoRoot, cliDllOverride);
                return location.Path is null
                    ? ModScanner.Scan(resolvedModsDir, probe, cts.Token)
                    : ModScanner.ScanWithCli(resolvedModsDir, location.Path, probe, cancellationToken: cts.Token);
            }, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (version == _modScanVersion)
            {
                AppendLog("mods scan: failed: " + ex.Message);
            }

            return;
        }
        finally
        {
            if (ReferenceEquals(_modScanCts, cts))
            {
                _modScanCts = null;
            }

            cts.Dispose();
        }

        if (version != _modScanVersion || !string.Equals((_modsDirBox.Text ?? string.Empty).Trim(), modsDir, StringComparison.Ordinal))
        {
            return;
        }

        foreach (var line in result.FormatLogLines())
        {
            AppendLog(line);
        }
    }

    // ---- Preflight ----

    private void RequestPreflight(bool immediate, bool logDetails, bool quiet = false, bool force = false)
    {
        if (!_loaded || _running || _loadingControls)
        {
            return;
        }

        CaptureSettings();
        var request = PreflightRefresh.Snapshot(_settings);
        if (!logDetails)
        {
            if (!force && _pendingPreflightRequest is null && !PreflightRefresh.ShouldRefresh(_lastAppliedPreflightRequest, request))
            {
                return;
            }

            if (!force && _pendingPreflightRequest is not null && _pendingPreflightRequest.Equals(request))
            {
                if (_preflightRunning)
                {
                    return;
                }

                if (_preflightDebounceTimer.IsEnabled)
                {
                    _preflightDebounceTimer.Stop();
                    if (immediate)
                    {
                        FireAndForget(RunPreflightLoopAsync, "preflight");
                    }
                    else
                    {
                        _preflightDebounceTimer.Start();
                    }

                    return;
                }
            }
        }

        _pendingPreflightRequest = request;
        _preflightManual |= logDetails;
        _preflightQuiet |= quiet;
        _preflightForce |= force;
        _preflightVersion++;
        _preflightDebounceTimer.Stop();
        if (immediate)
        {
            FireAndForget(RunPreflightLoopAsync, "preflight");
        }
        else
        {
            _preflightDebounceTimer.Start();
        }
    }

    private async void FireAndForget(Func<Task> operation, string what)
    {
        try
        {
            await operation();
        }
        catch (Exception ex)
        {
            AppendLog($"error: {what} failed: " + ex.Message);
            SetStatus($"{what} failed: " + ex.Message);
        }
    }

    private async Task RunManualPreflightAsync()
    {
        if (_running)
        {
            return;
        }

        try
        {
            RequestPreflight(immediate: true, logDetails: true);
            await Task.CompletedTask;
        }
        catch (Exception ex)
        {
            AppendLog("error: preflight failed: " + ex.Message);
            SetStatus("Preflight failed: " + ex.Message);
        }
    }

    private async Task RunPreflightLoopAsync()
    {
        if (_preflightRunning)
        {
            return;
        }

        _preflightRunning = true;
        var statusOwned = false;
        try
        {
            while (true)
            {
                var request = _pendingPreflightRequest;
                if (request is null)
                {
                    break;
                }

                var version = _preflightVersion;
                var logDetails = _preflightManual;
                var quiet = _preflightQuiet;
                var force = _preflightForce;
                _preflightManual = false;
                _preflightQuiet = false;
                _preflightForce = false;
                if (!logDetails && !force && !PreflightRefresh.ShouldRefresh(_lastAppliedPreflightRequest, request))
                {
                    RestorePreflightStatus(restoreStatus: !_running && statusOwned);
                    break;
                }

                _preflightSummaryText.Text = "Checking...";
                var buildGeneration = _buildGeneration;
                var updateStatus = !_running && !quiet;
                if (updateStatus)
                {
                    SetStatus("Running preflight checks (read-only)...");
                    statusOwned = true;
                }

                if (logDetails)
                {
                    // Manual "Run preflight": provision missing host tools first (streams the CLI
                    // provision log into the build log), then run the read-only checks.
                    await RunProvisionBeforePreflightAsync(updateStatus);
                    if (version != _preflightVersion)
                    {
                        continue;
                    }

                    if (updateStatus)
                    {
                        SetStatus("Running preflight checks (read-only)...");
                    }
                }

                var environmentRoot = Environment.GetEnvironmentVariable(RepoLocator.RootEnvironmentVariable);
                PreflightReport report;
                try
                {
                    report = await Task.Run(() => PreflightChecker.Check(request, new SystemProbe(), environmentRoot));
                }
                catch (Exception ex)
                {
                    if (version != _preflightVersion)
                    {
                        continue;
                    }

                    _lastPreflightSummary = "Preflight error.";
                    _preflightSummaryText.Text = _lastPreflightSummary;
                    AppendLog("error: preflight failed: " + ex.Message);
                    if (!_running)
                    {
                        _lastPreflightStatus = "Preflight failed: " + ex.Message;
                        SetStatus(_lastPreflightStatus);
                    }

                    break;
                }

                if (version != _preflightVersion)
                {
                    continue;
                }

                var updateStatusForReport = !_running && !quiet && buildGeneration == _buildGeneration;
                ApplyPreflightReport(report, request, logDetails, updateStatusForReport, persist: !quiet);
                break;
            }
        }
        catch (Exception ex)
        {
            // Never leave status/summary stuck on "Provisioning/Running preflight..." or lose the error.
            _lastPreflightSummary = "Preflight error.";
            _preflightSummaryText.Text = _lastPreflightSummary;
            AppendLog("error: preflight failed: " + ex.Message);
            if (!_running)
            {
                _lastPreflightStatus = "Preflight failed: " + ex.Message;
                SetStatus(_lastPreflightStatus);
            }
        }
        finally
        {
            _pendingPreflightRequest = null;
            _preflightRunning = false;
        }
    }

    /// <summary>
    /// Runs the CLI <c>provision --no-color</c> command for a manual preflight and streams its
    /// output lines into the build log (missing tools are downloaded and configured automatically;
    /// installed tools are exposed to this process so the following preflight checks see them).
    /// Skipped when <c>STARDEWMAPI_NX_NO_PROVISION=1</c> or when no CLI is available.
    /// </summary>
    private async Task RunProvisionBeforePreflightAsync(bool showStatus)
    {
        string? repoRoot;
        string? cliPath;
        try
        {
            (repoRoot, cliPath) = await Task.Run(() =>
            {
                var probe = new SystemProbe();
                var root = RepoLocator.FindRepoRoot(probe, _settings.RepoRoot, Environment.GetEnvironmentVariable(RepoLocator.RootEnvironmentVariable));
                var location = CliLocator.FindCliDll(probe, root, _settings.CliDll);
                return (root, location.Path);
            });
        }
        catch (Exception ex)
        {
            AppendLog("error: provision failed: " + ex.Message);
            return;
        }

        var plan = ProvisioningPolicy.PlanManualPreflight(cliPath, cliPath is not null);
        if (!plan.ShouldRun)
        {
            if (ProvisioningPolicy.IsDisabled())
            {
                AppendLog("provision: skipped (STARDEWMAPI_NX_NO_PROVISION=1).");
            }
            else if (cliPath is null)
            {
                AppendLog("provision: skipped (StardewMAPI-nx CLI not found; build it with: " + CliLocator.BuildCliHint + ").");
            }

            return;
        }

        // Provisioning is a tracked busy operation: same single-operation gate as a build.
        if (!TryBeginOperation("Cancel provision", isBuild: false))
        {
            AppendLog("provision: skipped (another operation is already running).");
            return;
        }

        var cts = _operationCts!;
        try
        {
            var invocation = CliLocator.ResolveInvocation(cliPath!);
            var args = invocation.WithArguments(plan.Arguments);
            var environment = new Dictionary<string, string>(StringComparer.Ordinal);
            if (repoRoot is not null)
            {
                environment[RepoLocator.RootEnvironmentVariable] = repoRoot;
            }

            if (showStatus)
            {
                SetStatus("Provisioning host tools (missing tools are downloaded and configured automatically)...");
            }

            AppendLog("> " + invocation.FileName + " " + BuildArguments.FormatForDisplay(args));
            AppendLog("provision: checking host tools; missing tools are downloaded and configured automatically (set STARDEWMAPI_NX_NO_PROVISION=1 to skip).");
            var runTask = _runner.RunAsync(
                invocation.FileName,
                args,
                repoRoot,
                environment,
                line => Dispatcher.UIThread.Post(() => AppendLog(line.Text)),
                cts.Token);
            _activeRunTask = runTask;
            BuildProcessResult result;
            try
            {
                result = await runTask;
            }
            finally
            {
                if (ReferenceEquals(_activeRunTask, runTask))
                {
                    _activeRunTask = null;
                }
            }

            if (result.Cancelled)
            {
                AppendLog("provision: cancelled.");
                return;
            }

            if (!result.Started)
            {
                AppendLog("error: provision failed to start: " + (result.Error ?? "process did not start"));
                return;
            }

            ProvisionedTools.ApplyToProcess(UserDataPaths.ResolveToolsRoot());
            if (result.ExitCode == 0)
            {
                AppendLog("provision: finished (all required tools ready).");
            }
            else if (result.ExitCode == 3)
            {
                AppendLog("provision: finished with manual action required (exit code 3) \u2014 see the items above; preflight below reflects the current tools.");
            }
            else
            {
                AppendLog($"provision: finished with exit code {result.ExitCode} \u2014 see the provision log above; preflight below reflects the current tools.");
            }
        }
        catch (Exception ex)
        {
            AppendLog("error: provision failed: " + ex.Message);
        }
        finally
        {
            EndOperation(cts, refreshPreflight: false);
        }
    }

    private void ApplyPreflightReport(PreflightReport report, PreflightRequest request, bool logDetails, bool updateStatus, bool persist)
    {
        _capabilities = report.Capabilities;
        _capabilitiesKnown = true;
        if (report.RepoRoot is not null)
        {
            _resolvedRepoRoot = report.RepoRoot;
        }

        RebuildPreflightRows(report);

        var okCount = report.Checks.Count(static check => check.Status == CheckStatus.Ok);
        var skippedCount = report.Checks.Count(static check => check.Status == CheckStatus.Skipped);
        _lastPreflightSummary = $"{okCount} ok, {report.WarningCount} warning(s), {report.FailureCount} failure(s), {skippedCount} skipped";
        _preflightSummaryText.Text = _lastPreflightSummary;
        UpdateOptionStates();
        var settingsSaved = true;
        if (persist)
        {
            settingsSaved = SaveSettingsQuietly();
        }

        _lastAppliedPreflightRequest = request;

        if (logDetails)
        {
            AppendLog($"preflight: {report.FailureCount} failure(s), {report.WarningCount} warning(s)" + (report.CliDll is null ? string.Empty : $"; CLI: {report.CliDll}") + (report.RepoRoot is null ? string.Empty : $"; repo: {report.RepoRoot}"));
            foreach (var check in report.Checks.Where(static check => check.Status is CheckStatus.Fail or CheckStatus.Warn))
            {
                var status = check.Status == CheckStatus.Fail ? "FAIL" : "WARN";
                AppendLog($"  {status}: {check.Title} \u2014 {check.Detail}" + (string.IsNullOrWhiteSpace(check.Fix) ? string.Empty : $" | Fix: {check.Fix}"));
            }
        }

        if (!logDetails && !persist && report.HasFailures)
        {
            AppendLog($"preflight: {report.FailureCount} blocker(s) found \u2014 see the Preflight panel. Missing host tools (.NET SDK, Python, Docker/container engine, toolchain image) are downloaded and configured automatically when you press Run preflight or Build (set STARDEWMAPI_NX_NO_PROVISION=1 to disable).");
        }

        _lastPreflightStatus = report.HasFailures
            ? $"Preflight: {report.FailureCount} blocker(s) found \u2014 see the Preflight panel."
            : $"Preflight OK ({report.WarningCount} warning(s)). Ready to build.";
        if (updateStatus)
        {
            SetStatus(_lastPreflightStatus);
            if (!settingsSaved)
            {
                // Keep the settings-save failure visible instead of hiding it behind the preflight status.
                SetStatus(_settingsSaveError ?? "Settings could not be saved.");
            }
        }
    }

    private void RestorePreflightStatus(bool restoreStatus)
    {
        if (_lastPreflightSummary.Length > 0)
        {
            _preflightSummaryText.Text = _lastPreflightSummary;
        }

        if (restoreStatus && _lastPreflightStatus.Length > 0)
        {
            SetStatus(_lastPreflightStatus);
        }
    }

    private void RebuildPreflightRows(PreflightReport report)
    {
        _preflightStack.Children.Clear();
        _preflightRows.Clear();
        // Release the themed bindings of the discarded rows so old controls can be collected and
        // palette updates do not keep walking dead rows (unbounded leak on every refresh).
        foreach (var binding in _preflightRowBindings)
        {
            _themed.Remove(binding);
        }

        _preflightRowBindings.Clear();
        _themedSink = _preflightRowBindings;
        try
        {
            foreach (var check in report.Checks)
            {
                var badgeText = new TextBlock
                {
                    Text = check.Status switch
                    {
                        CheckStatus.Ok => "OK",
                        CheckStatus.Warn => "WARN",
                        CheckStatus.Fail => "FAIL",
                        _ => "SKIP",
                    },
                    FontSize = 10,
                    FontWeight = FontWeight.Bold,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                Themed(badgeText, TextBlock.ForegroundProperty, p => p.BadgeText);

                var badgeBox = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 2),
                    VerticalAlignment = VerticalAlignment.Top,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 1, 8, 0),
                    Child = badgeText,
                };

                var title = ThemedText(check.Title, p => p.Text, 12, semibold: true, wrap: true);
                var detail = ThemedText(check.Detail, p => p.Muted, 11, wrap: true);
                detail.Margin = new Thickness(0, 1, 0, 0);
                var fix = ThemedText(string.IsNullOrWhiteSpace(check.Fix) ? string.Empty : "Fix: " + check.Fix, p => p.FixText, 11, wrap: true);
                fix.Margin = new Thickness(0, 2, 0, 0);
                fix.IsVisible = !string.IsNullOrWhiteSpace(check.Fix);

                var textStack = new StackPanel();
                textStack.Children.Add(title);
                textStack.Children.Add(detail);
                textStack.Children.Add(fix);

                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("48,*") };
                Grid.SetColumn(badgeBox, 0);
                Grid.SetColumn(textStack, 1);
                grid.Children.Add(badgeBox);
                grid.Children.Add(textStack);

                var root = new Border
                {
                    Child = grid,
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(9, 6),
                    Margin = new Thickness(0, 0, 0, 2),
                };

                var vm = new PreflightRowVm(check.Status, root, badgeBox, fix);
                _preflightRows.Add(vm);
                _preflightStack.Children.Add(root);
            }
        }
        finally
        {
            _themedSink = null;
        }

        RestylePreflightRows();
    }

    private void RestylePreflightRows()
    {
        foreach (var row in _preflightRows)
        {
            row.Root.Background = _palette.RowTint(row.Status);
            row.BadgeBox.Background = _palette.BadgeBg(row.Status);
        }
    }

    // ---- Option states, buttons ----

    private void UpdateOptionStates()
    {
        if (!_loaded)
        {
            return;
        }

        var isNsp = _outputKindBox.SelectedIndex == 0;
        _keysFileBox.IsEnabled = isNsp;
        _browseKeysButton.IsEnabled = isNsp;
        _titleIdBox.IsEnabled = isNsp;
        _iconPathBox.IsEnabled = isNsp;
        _browseIconButton.IsEnabled = isNsp;
        _contentRootBox.IsEnabled = _capabilitiesKnown && _capabilities.SupportsContentRoot;
        _nspHintText.Text = isNsp
            ? "NSP: one installable file (stage_nsp.sh runs after package) built from the link outputs + Content; needs prod.keys, title ID/name and a 256x256 JPEG icon."
            : "SD package: NRO + sdcard/ layout + package manifest (stage_package.sh).";

        var hasMods = (_modsDirBox.Text ?? string.Empty).Trim().Length > 0;
        _modsControls.IsEnabled = hasMods;
        _modsControls.Opacity = hasMods ? 1.0 : 0.55;
        _modsHintText.Text = hasMods
            ? "Mods are baked into the build. Mod AOT inputs chooses which mod assemblies reach the AOT stage."
            : "Select a Mods folder above to enable these options. Without a Mods folder, mod baking is skipped.";

        var notices = new List<string>();
        if (isNsp && _capabilitiesKnown && !_capabilities.SupportsNsp)
        {
            notices.Add("This CLI build does not advertise 'build --nsp' yet, so NSP output is unavailable. Rebuild/update the CLI with NSP support, or select 'SD package (NRO)' output.");
        }

        if (isNsp && _capabilitiesKnown && _capabilities.SupportsNsp)
        {
            var missing = new List<string>();
            if (!_capabilities.SupportsKeys) missing.Add("--keys");
            if (!_capabilities.SupportsTitleId) missing.Add("--title-id");
            if (!_capabilities.SupportsTitle && !_capabilities.SupportsTitleName) missing.Add("--title");
            if (!_capabilities.SupportsIcon) missing.Add("--icon");
            if (missing.Count > 0)
            {
                notices.Add("CLI note: build --nsp does not advertise " + string.Join(", ", missing) + "; those fields are not forwarded (the prod.keys path is exported as " + BuildArguments.ProdKeysEnvironmentVariable + ").");
            }
        }

        if (_aotModeBox.SelectedIndex == 1 && _capabilitiesKnown && !_capabilities.SupportsAotMode)
        {
            notices.Add("'Optimized (LLVM AOT + dedup)' is not supported by the current CLI (build --help does not list --aot-mode). Update/rebuild the CLI or select 'Fast (standard AOT)'.");
        }

        if ((_contentRootBox.Text ?? string.Empty).Trim().Length > 0 && _capabilitiesKnown && !_capabilities.SupportsContentRoot)
        {
            notices.Add("The installed CLI does not support --content-root; the content-root value is ignored.");
        }

        if (_jsonSavesCheck.IsChecked == true && _capabilitiesKnown && !_capabilities.SupportsJsonSaves)
        {
            notices.Add("The installed CLI does not support --json-saves; update/rebuild the CLI or uncheck 'Fast JSON saves'.");
        }

        if (_lz4XnbCheck.IsChecked == true && _capabilitiesKnown && !_capabilities.SupportsLz4Xnb)
        {
            notices.Add("The installed CLI does not support --lz4-xnb; update/rebuild the CLI or uncheck 'Transcode XNB LZX -> LZ4'.");
        }

        if (_perfLoggingCheck.IsChecked != true && _capabilitiesKnown && !_capabilities.SupportsPerfLogging)
        {
            notices.Add("The installed CLI does not advertise --no-perf-logging; performance diagnostics cannot be disabled and may stay enabled (CLI default). Rebuild/update the CLI to control them explicitly.");
        }

        _capabilityNoticeText.Text = string.Join("\n", notices);
        _capabilityNoticeBorder.IsVisible = notices.Count > 0;
    }

    /// <summary>Shows a non-blocking inline error banner (e.g. rejected Build inputs/validation).</summary>
    private void ShowErrorBanner(IEnumerable<string> lines)
    {
        var text = string.Join("\n", lines.Where(static line => !string.IsNullOrWhiteSpace(line)));
        _buildErrorText.Text = text;
        _buildErrorBorder.IsVisible = text.Length > 0;
    }

    private void ClearErrorBanner()
    {
        _buildErrorText.Text = string.Empty;
        _buildErrorBorder.IsVisible = false;
    }

    private void UpdateActionButtons()
    {
        _btnBuild.IsEnabled = !_running;
        _btnPreflight.IsEnabled = !_running;
        _btnCancel.IsEnabled = _running;
        _btnOpenOutput.IsEnabled = !_running && OutputDirectoryExists();
        _btnOpenLogs.IsEnabled = !_running && Directory.Exists(GetLogsDirectory());
        _btnCopyOutput.IsEnabled = !_running && CurrentOutputPath().Length > 0;
    }

    private void SetRunningState(bool running)
    {
        if (!running)
        {
            _btnCancel.Content = "Cancel build";
        }

        _busyBar.IsVisible = running;
        UpdateActionButtons();
    }

    // ---- Build ----

    /// <summary>
    /// Claims the single-operation slot synchronously on the UI thread before the first await so
    /// a second Build/Preflight click can never start a concurrent build or provisioning run.
    /// </summary>
    private bool TryBeginOperation(string cancelLabel, bool isBuild = true)
    {
        if (!_operations.TryEnter())
        {
            return false;
        }

        _running = true;
        if (isBuild)
        {
            _buildGeneration++;
        }

        _operationCts = new CancellationTokenSource();
        _preflightDebounceTimer.Stop();
        _btnCancel.Content = cancelLabel;
        SetRunningState(true);
        return true;
    }

    private void EndOperation(CancellationTokenSource cts, bool refreshPreflight)
    {
        if (!ReferenceEquals(_operationCts, cts))
        {
            cts.Dispose();
            return;
        }

        _operationCts = null;
        _statusTimer.Stop();
        _buildStopwatch.Stop();
        _running = false;
        _operations.Exit();
        cts.Dispose();
        SetRunningState(false);
        if (refreshPreflight && _loaded)
        {
            // Tools auto-provisioned by the build (or edited paths) may have changed while
            // building: expose <data>/tools to this process and refresh the preflight panel
            // quietly without overriding the build result in the status bar.
            ProvisionedTools.ApplyToProcess(UserDataPaths.ResolveToolsRoot());
            RequestPreflight(immediate: true, logDetails: false, quiet: true, force: true);
        }
    }

    private async Task OnBuildClickedAsync()
    {
        if (!TryBeginOperation("Cancel build"))
        {
            return;
        }

        ClearErrorBanner();
        var cts = _operationCts!;
        try
        {
            await StartBuildAsync(cts);
        }
        catch (Exception ex)
        {
            AppendLog("error: " + ex);
            SetStatus("Build failed: " + ex.Message);
        }
        finally
        {
            EndOperation(cts, refreshPreflight: true);
        }
    }

    private async Task StartBuildAsync(CancellationTokenSource cts)
    {
        CaptureSettings();
        SaveSettingsQuietly();

        // Immutable click-time snapshot so edits during the capability probe cannot mix configs.
        var settings = _settings.Clone();
        var (repoRoot, cliDll, capabilities, capabilityError) = await Task.Run(() =>
        {
            var probe = new SystemProbe();
            var root = RepoLocator.FindRepoRoot(probe, settings.RepoRoot, Environment.GetEnvironmentVariable(RepoLocator.RootEnvironmentVariable));
            var location = CliLocator.FindCliDll(probe, root, settings.CliDll);
            var caps = CliCapabilities.None;
            string? error = null;
            if (location.Path is not null)
            {
                caps = CliLocator.ProbeCapabilities(probe, location.Path, out error);
            }

            return (root, location.Path, caps, error);
        });

        if (cts.IsCancellationRequested)
        {
            SetStatus("Build cancelled.");
            return;
        }

        if (cliDll is null)
        {
            AppendLog("error: StardewMAPI-nx CLI (stardewmapi-nx.dll, stardewmapi-nx or stardewmapi-nx.exe) was not found.");
            AppendLog("  Fix: " + CliLocator.BuildCliHint + " (or set the CLI path under Advanced).");
            SetStatus("Build not started: CLI not found.");
            return;
        }

        _capabilities = capabilities;
        _capabilitiesKnown = true;
        if (repoRoot is not null)
        {
            _resolvedRepoRoot = repoRoot;
        }

        UpdateOptionStates();
        if (capabilityError is not null)
        {
            AppendLog("warning: CLI capability probe: " + capabilityError);
        }

        if (capabilityError is not null && capabilities == CliCapabilities.None)
        {
            // Unknown capabilities are not "old CLI without flags": report the real probe failure.
            var probeMessage = "CLI capability probe failed: " + capabilityError;
            AppendLog("error: " + probeMessage);
            ShowErrorBanner([probeMessage + " — fix the CLI so 'build --help' runs, then build again."]);
            SetStatus("Build not started: " + probeMessage);
            return;
        }

        var request = BuildRequest.FromSettings(settings, repoRoot);
        var modsPresent = await Task.Run(() => ModScanner.HasAnyMod(request.ModsDir, new SystemProbe()));
        if (cts.IsCancellationRequested)
        {
            SetStatus("Build cancelled.");
            return;
        }

        request = request with { ModsPresent = modsPresent };
        var built = BuildArguments.Build(request, capabilities);
        if (!built.IsValid)
        {
            foreach (var error in built.Errors)
            {
                AppendLog("error: " + error);
            }

            ShowErrorBanner(built.Errors);
            SetStatus("Build not started: fix the errors shown in the log.");
            return;
        }

        // Filesystem-aware validation before launching the CLI (and its auto-provisioner).
        var inputErrors = await Task.Run(() => PreflightChecker.ValidateBuildInputs(request, repoRoot, new SystemProbe()));
        if (cts.IsCancellationRequested)
        {
            SetStatus("Build cancelled.");
            return;
        }

        if (inputErrors.Count > 0)
        {
            foreach (var error in inputErrors)
            {
                AppendLog("error: " + error);
            }

            ShowErrorBanner(inputErrors);
            SetStatus("Build not started: fix the input errors shown in the log.");
            return;
        }

        ClearErrorBanner();

        ClearLog();
        _buildNoteText.Text = string.Join("\n", built.Warnings);
        _buildNoteText.IsVisible = built.Warnings.Count > 0;
        foreach (var warning in built.Warnings)
        {
            AppendLog("warning: " + warning);
        }

        var invocation = CliLocator.ResolveInvocation(cliDll);
        var fullArgs = new List<string>();
        fullArgs.AddRange(invocation.PrefixArguments);
        fullArgs.AddRange(built.Arguments);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in built.Environment)
        {
            environment[key] = value;
        }

        if (repoRoot is not null)
        {
            environment[RepoLocator.RootEnvironmentVariable] = repoRoot;
        }

        ProvisioningPolicy.ApplyAutoProvisionEnvironment(environment, "1");

        _stageParser = new StageProgressParser(nspMode: request.OutputKind == OutputKind.Nsp);
        RebuildStageRows();
        _lastOutputDir = string.Empty;
        _buildStopwatch.Restart();
        _statusTimer.Start();

        AppendLog("> " + invocation.FileName + " " + BuildArguments.FormatForDisplay(fullArgs));
        foreach (var (key, value) in environment)
        {
            AppendLog($"  env {key}={value}");
        }

        if (!ProvisioningPolicy.IsDisabled())
        {
            AppendLog("note: before building, missing host tools (.NET SDK, Python, container engine, toolchain image) are downloaded and configured automatically; their log lines appear below (set STARDEWMAPI_NX_NO_PROVISION=1 to disable).");
        }

        SetStatus("Building...");

        var runTask = _runner.RunAsync(
            invocation.FileName,
            fullArgs,
            repoRoot,
            environment,
            line => Dispatcher.UIThread.Post(() => HandleOutputLine(line)),
            cts.Token);
        _activeRunTask = runTask;
        BuildProcessResult result;
        try
        {
            result = await runTask;
        }
        finally
        {
            if (ReferenceEquals(_activeRunTask, runTask))
            {
                _activeRunTask = null;
            }
        }

        _statusTimer.Stop();
        _buildStopwatch.Stop();

        var outputDir = CliLocator.TryGetFullPath(request.OutputDir) ?? request.OutputDir;
        if (Directory.Exists(outputDir))
        {
            _lastOutputDir = outputDir;
        }

        foreach (var update in _stageParser.Finish(result.ExitCode, result.Cancelled))
        {
            ApplyStageUpdate(update);
        }

        if (result.Cancelled)
        {
            AppendLog("build cancelled by user (process tree killed).");
            SetStatus("Build cancelled.");
            return;
        }

        if (!result.Started)
        {
            var message = result.Error ?? "process did not start";
            AppendLog($"error: failed to start {invocation.FileName}: " + message);
            SetStatus("Build failed to start: " + message);
            return;
        }

        AppendLog(string.Empty);
        if (result.ExitCode == 0)
        {
            AppendLog($"build succeeded (exit code 0) in {result.Duration.TotalSeconds:0.0} s.");
            ReportOutputs(request.OutputDir);
            SetStatus($"Build succeeded in {result.Duration.TotalSeconds:0.0} s \u2014 output: {_lastOutputDir}");
        }
        else
        {
            var logs = string.IsNullOrWhiteSpace(request.WorkDir) ? string.Empty : $" Per-stage logs: {Path.Combine(request.WorkDir, "logs")}";
            AppendLog($"error: build failed with exit code {result.ExitCode} in {result.Duration.TotalSeconds:0.0} s.{logs}");
            if (_lastOutputDir.Length > 0)
            {
                ReportManifestErrors(_lastOutputDir);
            }

            SetStatus($"Build failed (exit code {result.ExitCode}) \u2014 see the log above.");
        }
    }

    private void OnCancelClicked()
    {
        if (!_running || _operationCts is null)
        {
            return;
        }

        AppendLog("cancelling... stopping the build and removing its containers.");
        SetStatus("Cancelling...");
        _btnCancel.IsEnabled = false;
        _btnCancel.Content = "Cancelling...";
        try
        {
            _operationCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void HandleOutputLine(OutputLine line)
    {
        AppendLog(line.Text);
        if (!_running)
        {
            return;
        }

        foreach (var update in _stageParser.Feed(line.Text))
        {
            ApplyStageUpdate(update);
        }
    }

    // ---- Stage chips ----

    private void RebuildStageRows()
    {
        _stagePanel.Children.Clear();
        _stageChips.Clear();
        foreach (var stage in _stageParser.Stages)
        {
            var label = new TextBlock { Text = string.Empty, FontSize = 11, FontWeight = FontWeight.SemiBold };
            var chip = new Border
            {
                Child = label,
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 5),
                Margin = new Thickness(0, 0, 6, 6),
            };
            var vm = new StageChipVm(stage, _stageParser[stage], chip, label);
            _stageChips.Add(vm);
            _stagePanel.Children.Add(chip);
            StyleStageChip(vm);
        }
    }

    private void ApplyStageUpdate(StageUpdate update)
    {
        foreach (var chip in _stageChips)
        {
            if (chip.Stage == update.Stage)
            {
                chip.Status = update.Status;
                StyleStageChip(chip);
                return;
            }
        }
    }

    private void RestyleStageChips()
    {
        foreach (var chip in _stageChips)
        {
            StyleStageChip(chip);
        }
    }

    private void StyleStageChip(StageChipVm chip)
    {
        var name = StageProgressParser.DisplayName(chip.Stage);
        var (bg, border, fg) = _palette.Stage(chip.Status);
        chip.Root.Background = bg;
        chip.Root.BorderBrush = border;
        chip.Label.Foreground = fg;
        switch (chip.Status)
        {
            case StageStatus.Running:
                chip.Label.Text = $"{name} \u00b7 running";
                Tooltip(chip.Root, $"Stage '{name}' is running.");
                break;
            case StageStatus.Completed:
                chip.Label.Text = $"{name} \u00b7 done";
                Tooltip(chip.Root, $"Stage '{name}' completed.");
                break;
            case StageStatus.Failed:
                chip.Label.Text = $"{name} \u00b7 failed";
                Tooltip(chip.Root, $"Stage '{name}' failed; see the log and <workdir>/logs/{name}.log.");
                break;
            case StageStatus.Skipped:
                chip.Label.Text = $"{name} \u00b7 skipped";
                Tooltip(chip.Root, $"Stage '{name}' was not run.");
                break;
            case StageStatus.Cancelled:
                chip.Label.Text = $"{name} \u00b7 cancelled";
                Tooltip(chip.Root, $"Stage '{name}' was cancelled.");
                break;
            default:
                chip.Label.Text = $"{name} \u00b7 pending";
                Tooltip(chip.Root, $"Stage '{name}' has not started.");
                break;
        }
    }

    // ---- Output / log tools ----

    private string ResolveAgainstRepoRoot(string path) =>
        PathUtil.ResolveAgainstRoot(path, _resolvedRepoRoot.Length > 0 ? _resolvedRepoRoot : null);

    private string CurrentOutputPath() => _lastOutputDir.Length > 0 ? _lastOutputDir : ResolveAgainstRepoRoot(_outputDirBox.Text ?? string.Empty);

    private bool OutputDirectoryExists()
    {
        var directory = CurrentOutputPath();
        return directory.Length > 0 && Directory.Exists(directory);
    }

    private string GetLogsDirectory()
    {
        var work = string.IsNullOrWhiteSpace(_workDirBox.Text) ? GuiSettings.DefaultWorkDir() : _workDirBox.Text!.Trim();
        return Path.Combine(ResolveAgainstRepoRoot(work), "logs");
    }

    private void OpenDirectory(string directory, string what)
    {
        if (directory.Length == 0 || !Directory.Exists(directory))
        {
            AppendLog($"note: {what} does not exist yet: {directory}");
            SetStatus($"The {what} does not exist yet.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = directory, UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException)
        {
            AppendLog($"error: could not open {what}: " + ex.Message);
            SetStatus($"Could not open the {what}.");
        }
    }

    private async Task CopyOutputPathAsync()
    {
        var directory = CurrentOutputPath();
        if (directory.Length == 0)
        {
            SetStatus("No output folder set yet.");
            return;
        }

        if (await TrySetClipboardTextAsync(directory))
        {
            SetStatus("Copied output path: " + directory);
        }
    }

    private async Task<bool> TrySetClipboardTextAsync(string text)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                AppendLog("error: clipboard is unavailable.");
                SetStatus("Clipboard is unavailable.");
                return false;
            }

            await clipboard.SetTextAsync(text);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException or PlatformNotSupportedException or ObjectDisposedException)
        {
            AppendLog("error: clipboard is unavailable: " + ex.Message);
            SetStatus("Clipboard is unavailable \u2014 try again.");
            return false;
        }
    }

    private void OnClearLogClicked()
    {
        ClearLog();
        SetStatus("Log cleared.");
    }

    private async Task CopyLogAsync()
    {
        if (_logEntries.Count == 0)
        {
            SetStatus("Log is empty.");
            return;
        }

        if (await TrySetClipboardTextAsync(string.Join(Environment.NewLine, _logEntries.Select(static entry => entry.Text))))
        {
            SetStatus($"Copied {_logEntries.Count} log line(s) to the clipboard.");
        }
    }

    private async Task SaveLogAsync()
    {
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save build log",
                SuggestedFileName = $"stardewmapi-nx-build-{DateTime.Now:yyyyMMdd-HHmmss}.log",
                DefaultExtension = "log",
                FileTypeChoices =
                [
                    new FilePickerFileType("Log files") { Patterns = ["*.log"] },
                    new FilePickerFileType("Text files") { Patterns = ["*.txt"] },
                ],
            });
            if (file is null)
            {
                return;
            }

            // Point-in-time snapshot before any await: the live list keeps growing during a build.
            var lines = _logEntries.Select(static entry => entry.Text).ToArray();
            await using (var stream = await file.OpenWriteAsync())
            await using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)))
            {
                foreach (var line in lines)
                {
                    await writer.WriteLineAsync(line);
                }
            }

            var name = file.TryGetLocalPath() ?? file.Name;
            AppendLog("note: log saved to " + name);
            SetStatus("Saved log: " + name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            AppendLog("error: could not save log: " + ex.Message);
            SetStatus("Could not save log: " + ex.Message);
        }
    }

    private async Task PickFolderAsync(TextBox box)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Select folder", AllowMultiple = false });
            var path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
            if (!string.IsNullOrEmpty(path))
            {
                box.Text = path;
                OnPathPicked(box);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            AppendLog("error: folder picker failed: " + ex.Message);
        }
    }

    private async Task PickFileAsync(TextBox box, string title, FilePickerFileType[] types)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = false, FileTypeFilter = types });
            var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            if (!string.IsNullOrEmpty(path))
            {
                box.Text = path;
                OnPathPicked(box);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            AppendLog("error: file picker failed: " + ex.Message);
        }
    }

    // ---- Manifest reporting (same as the WPF Builder) ----

    private void ReportOutputs(string outputDirectory)
    {
        var full = CliLocator.TryGetFullPath(outputDirectory) ?? outputDirectory;
        if (Directory.Exists(full))
        {
            _lastOutputDir = full;
        }

        var manifest = BuildManifestReader.TryRead(full);
        if (manifest is null)
        {
            AppendLog("note: build-manifest.json was not found in the output folder; listing its contents:");
            ListOutputFiles(full);
            return;
        }

        AppendLog($"manifest: {Path.Combine(full, BuildManifestReader.FileName)} (success={manifest.Success})");
        foreach (var stage in manifest.Stages)
        {
            AppendLog($"  stage {stage.Name}: {stage.Status}");
        }

        if (manifest.Artifacts.Count > 0)
        {
            AppendLog("artifacts:");
            foreach (var artifact in manifest.Artifacts)
            {
                var size = artifact.Bytes is { } bytes ? $" ({bytes:N0} bytes)" : string.Empty;
                var sha = string.IsNullOrEmpty(artifact.Sha256) ? string.Empty : $" sha256 {ShortHash(artifact.Sha256)}";
                AppendLog($"  {artifact.Name}: {artifact.Path ?? "(no path)"}{size}{sha}");
            }

            var outputs = manifest.Artifacts
                .Where(static artifact => artifact.Path is not null && artifact.Name is "nsp" or "nsp-manifest" or "package-manifest" or "sdcard-nro" or "sdcard-version")
                .Select(static artifact => artifact.Path!)
                .ToArray();
            if (outputs.Length > 0)
            {
                AppendLog("output files:");
                foreach (var path in outputs)
                {
                    AppendLog("  " + path);
                }
            }
        }
        else
        {
            ListOutputFiles(full);
        }
    }

    private void ReportManifestErrors(string outputDirectory)
    {
        var manifest = BuildManifestReader.TryRead(outputDirectory);
        if (manifest is null)
        {
            return;
        }

        foreach (var stage in manifest.Stages.Where(static stage => stage.Status == "failed"))
        {
            AppendLog($"failed stage: {stage.Name}");
        }

        foreach (var error in manifest.Errors)
        {
            AppendLog("error: " + error);
        }
    }

    private void ListOutputFiles(string directory)
    {
        if (!Directory.Exists(directory))
        {
            AppendLog("output folder does not exist: " + directory);
            return;
        }

        try
        {
            foreach (var file in Directory.GetFiles(directory))
            {
                var info = new FileInfo(file);
                AppendLog($"  {info.Name} ({info.Length:N0} bytes)");
            }

            foreach (var child in Directory.GetDirectories(directory))
            {
                AppendLog($"  [dir] {Path.GetFileName(child)}{Path.DirectorySeparatorChar}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppendLog("note: could not list output folder: " + ex.Message);
        }
    }

    private static string ShortHash(string hash) => hash.Length <= 16 ? hash : hash[..16] + "...";

    // ---- Log view ----

    private void ClearLog()
    {
        _logClassifier.Reset();
        _logEntries.Clear();
        _logStack.Children.Clear();
        UpdateLogPlaceholder();
    }

    private void UpdateLogPlaceholder()
    {
        if (_logPlaceholder is not null)
        {
            _logPlaceholder.IsVisible = _logEntries.Count == 0;
        }
    }

    private void AppendLog(string? text)
    {
        if (text is null)
        {
            AppendLogLine(string.Empty);
            return;
        }

        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (var line in normalized.Split('\n'))
        {
            AppendLogLine(line);
        }
    }

    private void AppendLogLine(string line)
    {
        var kind = _logClassifier.ClassifyStateful(line);
        var block = new TextBlock
        {
            Text = line,
            FontFamily = MonoFont,
            FontSize = 12,
            Foreground = _palette.LogColor(kind),
            TextWrapping = TextWrapping.NoWrap,
        };
        var entry = new LogEntry(line, kind, block);
        _logEntries.Add(entry);
        _logStack.Children.Add(block);
        while (_logEntries.Count > MaxLogLines)
        {
            _logStack.Children.Remove(_logEntries[0].Block);
            _logEntries.RemoveAt(0);
        }

        UpdateLogPlaceholder();
        Dispatcher.UIThread.Post(() => _logScroll?.ScrollToEnd(), DispatcherPriority.Background);
    }

    private void RestyleLogEntries()
    {
        foreach (var entry in _logEntries)
        {
            entry.Block.Foreground = _palette.LogColor(entry.Kind);
        }
    }

    // ---- Status / settings persistence ----

    private void SetStatus(string text)
    {
        _statusText.Text = text;
        Tooltip(_statusText, string.IsNullOrEmpty(text) ? "Status" : text);
    }

    private void UpdateElapsedStatus()
    {
        if (_running)
        {
            SetStatus($"Building... {_buildStopwatch.Elapsed.TotalSeconds:0} s");
        }
    }

    private bool SaveSettingsQuietly()
    {
        try
        {
            SettingsStore.Save(SettingsStore.DefaultPath, _settings);
            _settingsSaveError = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _settingsSaveError = "Settings could not be saved to " + SettingsStore.DefaultPath + ": " + ex.Message;
            AppendLog("warning: could not save settings: " + ex.Message);
            SetStatus(_settingsSaveError);
            return false;
        }
    }
}

internal sealed record LogEntry(string Text, LogLineKind Kind, TextBlock Block);

internal sealed class PreflightRowVm
{
    public PreflightRowVm(CheckStatus status, Border root, Border badgeBox, TextBlock fix)
    {
        Status = status;
        Root = root;
        BadgeBox = badgeBox;
        Fix = fix;
    }

    public CheckStatus Status { get; }

    public Border Root { get; }

    public Border BadgeBox { get; }

    public TextBlock Fix { get; }
}

internal sealed class StageChipVm
{
    public StageChipVm(BuildStage stage, StageStatus status, Border root, TextBlock label)
    {
        Stage = stage;
        Status = status;
        Root = root;
        Label = label;
    }

    public BuildStage Stage { get; }

    public StageStatus Status { get; set; }

    public Border Root { get; }

    public TextBlock Label { get; }
}
