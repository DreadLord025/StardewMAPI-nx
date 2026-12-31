using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using StardewMAPI.Nx.Gui.Core;

namespace StardewMAPI.Nx.Gui;

public partial class MainWindow : Window
{
    private const int MaxLogLines = 5000;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private readonly BuildProcessRunner _runner = new();
    private readonly LogClassifier _logClassifier = new();
    private readonly OperationGate _operations = new();
    private readonly ObservableCollection<PreflightRow> _preflightRows = [];
    private readonly ObservableCollection<StageRow> _stageRows = [];
    private static readonly TimeSpan PreflightDebounceDelay = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan ModScanDebounceDelay = TimeSpan.FromMilliseconds(600);

    private readonly List<string> _logLines = [];
    private readonly Stopwatch _buildStopwatch = new();
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _preflightDebounceTimer;
    private readonly DispatcherTimer _modScanTimer;

    private GuiSettings _settings = GuiSettings.CreateDefault();
    private readonly GuiSettings _startupSettings;
    private readonly string? _startupLoadError;
    private string _resolvedRepoRoot = string.Empty;
    private string? _settingsSaveError;
    private Task<BuildProcessResult>? _activeRunTask;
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
    private string _lastOutputDir = string.Empty;
    private int _modScanVersion;

    public MainWindow(GuiSettings settings, string? loadError)
    {
        _startupSettings = settings;
        _startupLoadError = loadError;
        InitializeComponent();
        // Fit the window on smaller / high-DPI displays (e.g. 1080p at 150% has ~672 DIPs of work
        // height, less than the 680 minimum) and center it inside the work area.
        var workArea = SystemParameters.WorkArea;
        var fit = WindowSizing.Fit(Width, Height, MinWidth, MinHeight, workArea.Left, workArea.Top, workArea.Width, workArea.Height);
        MinWidth = fit.MinWidth;
        MinHeight = fit.MinHeight;
        Width = fit.Width;
        Height = fit.Height;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = fit.Left;
        Top = fit.Top;
        LogBox.Document.PagePadding = new Thickness(12, 10, 12, 10);
        LogBox.Document.TextAlignment = TextAlignment.Left;
        LogBox.Document.FontFamily = (FontFamily)FindResource("MonoFont");
        LogBox.Document.FontSize = 12;
        LogBox.Document.Foreground = ResourceBrush("LogTextBrush");
        LogBox.Document.Blocks.Clear();
        UpdateLogPlaceholder();
        PreflightList.ItemsSource = _preflightRows;
        StageList.ItemsSource = _stageRows;
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statusTimer.Tick += (_, _) => UpdateElapsedStatus();
        _preflightDebounceTimer = new DispatcherTimer { Interval = PreflightDebounceDelay };
        _preflightDebounceTimer.Tick += (_, _) =>
        {
            _preflightDebounceTimer.Stop();
            FireAndForget(RunPreflightLoopAsync, "preflight");
        };
        _modScanTimer = new DispatcherTimer { Interval = ModScanDebounceDelay };
        _modScanTimer.Tick += (_, _) =>
        {
            _modScanTimer.Stop();
            RunModScan();
        };
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            // Tools installed by an earlier provision run live in <data>/tools; expose them to
            // this process so the startup preflight sees them without another manual preflight.
            ProvisionedTools.ApplyToProcess(UserDataPaths.ResolveToolsRoot());
            _settings = _startupSettings;
            _loaded = true;
            _resolvedRepoRoot = RepoLocator.FindRepoRoot(new SystemProbe(), _settings.RepoRoot, Environment.GetEnvironmentVariable(RepoLocator.RootEnvironmentVariable)) ?? string.Empty;
            LoadControlsFromSettings(_settings);
            _stageParser = new StageProgressParser(nspMode: OutputKindBox.SelectedIndex == 0);
            RebuildStageRows(_stageParser);
            if (App.StartupNotice.Length > 0)
            {
                AppendLog(App.StartupNotice);
            }

            if (_startupLoadError is not null)
            {
                // Startup keeps the log empty; report the settings problem in the status bar instead.
                SetStatus($"Settings could not be loaded ({_startupLoadError}); defaults restored.");
            }

            Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            ApplyTitleBarTheme(ThemeSupport.IsDark(_settings.Theme, ThemeSupport.IsSystemLightTheme()));
            UpdateActionButtons();
            // Quiet initial preflight: fills the panel without logging, saving or changing the status line.
            RequestPreflight(immediate: true, logDetails: false, quiet: true);
        }
        catch (Exception ex)
        {
            AppendLog("error: startup failed: " + ex.Message);
            SetStatus("Startup failed: " + ex.Message);
        }
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (_loaded)
        {
            CaptureSettings();
            try
            {
                SettingsStore.Save(SettingsStore.DefaultPath, _settings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppendLog("error: could not save settings to " + SettingsStore.DefaultPath + ": " + ex.Message);
                SetStatus("Settings could not be saved: " + ex.Message);
                var choice = MessageBox.Show(
                    this,
                    "Your settings could not be saved to:\n" + SettingsStore.DefaultPath + "\n\n" + ex.Message + "\n\nClose anyway and lose the changes made this session?",
                    "StardewMAPI.nx Builder — settings not saved",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (choice != MessageBoxResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
            }
        }

        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _preflightDebounceTimer.Stop();
        _modScanTimer.Stop();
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

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color) || _settings.Theme != AppTheme.System)
        {
            return;
        }

        var dark = ThemeSupport.IsDark(AppTheme.System, ThemeSupport.IsSystemLightTheme());
        Dispatcher.BeginInvoke(new Action(() =>
        {
            ThemeManager.Apply(dark);
            ApplyTitleBarTheme(dark);
        }));
    }

    /// <summary>Matches the native title bar to the active theme (Windows 10 1809+ / Windows 11).</summary>
    private void ApplyTitleBarTheme(bool dark)
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var value = dark ? 1 : 0;
        try
        {
            if (DwmSetWindowAttribute(handle, 20, ref value, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(handle, 19, ref value, sizeof(int));
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Older Windows builds: keep the default title bar.
        }
    }

    private void LoadControlsFromSettings(GuiSettings settings)
    {
        _loadingControls = true;
        try
        {
            GameDirBox.Text = settings.GameDir;
            ModsDirBox.Text = settings.ModsDir;
            KeysFileBox.Text = settings.KeysFile;
            OutputDirBox.Text = settings.OutputDir;
            WorkDirBox.Text = string.IsNullOrWhiteSpace(settings.WorkDir) ? GuiSettings.DefaultWorkDir() : settings.WorkDir;
            TitleIdBox.Text = settings.TitleId;
            TitleNameBox.Text = settings.TitleName;
            VersionBox.Text = settings.Version;
            IconPathBox.Text = settings.IconPath;
            ContentRootBox.Text = settings.ContentRoot;
            InputsDirBox.Text = settings.InputsDir;
            DockerImageBox.Text = settings.DockerImage;
            CliDllBox.Text = settings.CliDll;
            RepoRootBox.Text = settings.RepoRoot;
            OutputKindBox.SelectedIndex = settings.OutputKind == OutputKind.SdPackage ? 1 : 0;
            ModAotBox.SelectedIndex = settings.ModAot == ModAotMode.Minimal ? 1 : 0;
            AotModeBox.SelectedIndex = settings.AotMode == AotMode.Optimized ? 1 : 0;
            DockerBox.SelectedIndex = Math.Clamp((int)settings.Docker, 0, 2);
            ThemeBox.SelectedIndex = Math.Clamp((int)settings.Theme, 0, 2);
            ContentReadersCheck.IsChecked = settings.GenerateContentReaders;
            JsonSavesCheck.IsChecked = settings.JsonSaves;
            FreshCheck.IsChecked = settings.Fresh;
            Lz4XnbCheck.IsChecked = settings.Lz4Xnb;
            PerfLoggingCheck.IsChecked = settings.PerformanceLogging;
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
        _settings.GameDir = GameDirBox.Text.Trim();
        _settings.ModsDir = ModsDirBox.Text.Trim();
        _settings.KeysFile = KeysFileBox.Text.Trim();
        _settings.OutputDir = OutputDirBox.Text.Trim();
        _settings.WorkDir = WorkDirBox.Text.Trim();
        _settings.TitleId = TitleIdBox.Text.Trim();
        _settings.TitleName = TitleNameBox.Text.Trim();
        _settings.Version = VersionBox.Text.Trim();
        _settings.IconPath = IconPathBox.Text.Trim();
        _settings.ContentRoot = ContentRootBox.Text.Trim();
        _settings.InputsDir = InputsDirBox.Text.Trim();
        _settings.DockerImage = DockerImageBox.Text.Trim();
        _settings.CliDll = CliDllBox.Text.Trim();
        _settings.RepoRoot = RepoRootBox.Text.Trim();
        _settings.OutputKind = OutputKindBox.SelectedIndex == 1 ? OutputKind.SdPackage : OutputKind.Nsp;
        _settings.ModAot = ModAotBox.SelectedIndex == 1 ? ModAotMode.Minimal : ModAotMode.Full;
        _settings.AotMode = AotModeBox.SelectedIndex == 1 ? AotMode.Optimized : AotMode.Fast;
        _settings.Docker = (DockerMode)Math.Clamp(DockerBox.SelectedIndex, 0, 2);
        _settings.Theme = ThemeBox.SelectedIndex switch
        {
            1 => AppTheme.Light,
            2 => AppTheme.Dark,
            _ => AppTheme.System,
        };
        _settings.GenerateContentReaders = ContentReadersCheck.IsChecked == true;
        _settings.JsonSaves = JsonSavesCheck.IsChecked == true;
        _settings.Fresh = FreshCheck.IsChecked == true;
        _settings.Lz4Xnb = Lz4XnbCheck.IsChecked == true;
        _settings.PerformanceLogging = PerfLoggingCheck.IsChecked == true;
        return _settings;
    }

    private void Options_Changed(object sender, SelectionChangedEventArgs e) => OnOptionEdited(immediate: true);

    private void Options_CheckChanged(object sender, RoutedEventArgs e) => OnOptionEdited(immediate: true);

    private void Options_TextChanged(object sender, TextChangedEventArgs e) => OnOptionEdited(immediate: false);

    private void ModsDir_TextChanged(object sender, TextChangedEventArgs e)
    {
        Options_TextChanged(sender, e);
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

    private void Theme_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || _loadingControls)
        {
            return;
        }

        CaptureSettings();
        var dark = ThemeSupport.IsDark(_settings.Theme, ThemeSupport.IsSystemLightTheme());
        ThemeManager.Apply(dark);
        ApplyTitleBarTheme(dark);
        SaveSettingsQuietly();
    }

    private void BtnAdvanced_Click(object sender, RoutedEventArgs e)
    {
        var show = AdvancedCard.Visibility != Visibility.Visible;
        AdvancedCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        BtnAdvanced.Content = show ? "Hide advanced options ▾" : "Show advanced options ▸";
    }

    /// <summary>Scans the selected mods folder (debounced) with the CLI when available and logs a concise summary.</summary>
    private async void RunModScan()
    {
        var modsDir = ModsDirBox.Text.Trim();
        if (modsDir.Length == 0)
        {
            CancelModScan(); // cleared by the user: invalidate any in-flight scan, no log noise
            return;
        }

        CancelModScan(); // supersede any older scan (cancels its CLI process)
        var version = _modScanVersion;
        var cts = new CancellationTokenSource();
        _modScanCts = cts;
        var repoRootOverride = RepoRootBox.Text.Trim();
        var cliDllOverride = CliDllBox.Text.Trim();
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

        if (version != _modScanVersion || !string.Equals(ModsDirBox.Text.Trim(), modsDir, StringComparison.Ordinal))
        {
            return;
        }

        foreach (var line in result.FormatLogLines())
        {
            AppendLog(line);
        }
    }

    /// <summary>Called after a folder/file picker wrote a new path into its text box.</summary>
    private void OnPathPicked(TextBox source)
    {
        if (ReferenceEquals(source, ModsDirBox))
        {
            _modScanTimer.Stop();
            RunModScan();
        }

        OnOptionEdited(immediate: true);
    }

    /// <summary>
    /// Any form control edit: refreshes dependent control state/buttons immediately, then queues a preflight
    /// refresh when the preflight-relevant inputs differ from the report currently shown (discrete edits run
    /// at once; typed text is debounced).
    /// </summary>
    private void OnOptionEdited(bool immediate)
    {
        if (!_loaded || _loadingControls)
        {
            return;
        }

        UpdateOptionStates();
        UpdateActionButtons();
        RequestPreflight(immediate, logDetails: false);
    }

    /// <summary>
    /// Queues a preflight refresh when the preflight-relevant inputs differ from the report currently shown
    /// (or when <paramref name="logDetails"/> forces a manual rerun). Stale queued/running snapshots are
    /// superseded by the latest one.
    /// </summary>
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
            // Nothing preflight-relevant changed since the displayed report and nothing is queued.
            if (!force && _pendingPreflightRequest is null && !PreflightRefresh.ShouldRefresh(_lastAppliedPreflightRequest, request))
            {
                return;
            }

            if (!force && _pendingPreflightRequest is not null && _pendingPreflightRequest.Equals(request))
            {
                if (_preflightRunning)
                {
                    return; // the active run already checks this exact snapshot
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

    /// <summary>
    /// Single serialized preflight worker: checks the latest requested snapshot, discards results that
    /// were superseded while the checks were running (latest inputs win) and never runs two checks at once.
    /// </summary>
    private async Task RunPreflightLoopAsync()
    {
        if (_preflightRunning)
        {
            return; // the active loop picks up the newest request/version when its current check returns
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
                    // Inputs changed back to what is already displayed (or a run for the same snapshot finished first).
                    RestorePreflightStatus(restoreStatus: !_running && statusOwned);
                    break;
                }

                PreflightSummaryText.Text = "Checking...";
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
                        continue; // stale failure: retry with the latest inputs
                    }

                    _lastPreflightSummary = "Preflight error.";
                    PreflightSummaryText.Text = _lastPreflightSummary;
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
                    continue; // inputs changed while checking: discard this report and rerun with the latest snapshot
                }

                var updateStatusForReport = !_running && !quiet && buildGeneration == _buildGeneration;
                ApplyPreflightReport(report, request, logDetails, updateStatusForReport, persist: !quiet);
                break;
            }
        }
        catch (Exception ex)
        {
            // Never leave the status bar stuck on "Running preflight..." or lose the error.
            _lastPreflightSummary = "Preflight error.";
            PreflightSummaryText.Text = _lastPreflightSummary;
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

        // Provisioning is a tracked busy operation: it claims the same single-operation gate as a
        // build (disables Build/Preflight, shows the busy bar, Cancel/close stop the child process).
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
                line => Dispatcher.BeginInvoke(new Action(() => AppendLog(line.Text))),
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
                AppendLog("provision: finished with manual action required (exit code 3) — see the items above; preflight below reflects the current tools.");
            }
            else
            {
                AppendLog($"provision: finished with exit code {result.ExitCode} — see the provision log above; preflight below reflects the current tools.");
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

        _preflightRows.Clear();
        foreach (var check in report.Checks)
        {
            _preflightRows.Add(PreflightRow.FromCheck(check));
        }

        var okCount = report.Checks.Count(static check => check.Status == CheckStatus.Ok);
        var skippedCount = report.Checks.Count(static check => check.Status == CheckStatus.Skipped);
        _lastPreflightSummary = $"{okCount} ok, {report.WarningCount} warning(s), {report.FailureCount} failure(s), {skippedCount} skipped";
        PreflightSummaryText.Text = _lastPreflightSummary;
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
                AppendLog($"  {status}: {check.Title} — {check.Detail}" + (string.IsNullOrWhiteSpace(check.Fix) ? string.Empty : $" | Fix: {check.Fix}"));
            }
        }

        if (!logDetails && !persist && report.HasFailures)
        {
            AppendLog($"preflight: {report.FailureCount} blocker(s) found — see the Preflight panel. Missing host tools (.NET SDK, Python, Docker/container engine, toolchain image) are downloaded and configured automatically when you press Run preflight or Build (set STARDEWMAPI_NX_NO_PROVISION=1 to disable).");
        }

        _lastPreflightStatus = report.HasFailures
            ? $"Preflight: {report.FailureCount} blocker(s) found — see the Preflight panel."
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
            PreflightSummaryText.Text = _lastPreflightSummary;
        }

        if (restoreStatus && _lastPreflightStatus.Length > 0)
        {
            SetStatus(_lastPreflightStatus);
        }
    }

    private void BtnPreflight_Click(object sender, RoutedEventArgs e)
    {
        if (_running)
        {
            return;
        }

        try
        {
            RequestPreflight(immediate: true, logDetails: true);
        }
        catch (Exception ex)
        {
            AppendLog("error: preflight failed: " + ex.Message);
            SetStatus("Preflight failed: " + ex.Message);
        }
    }

    private void UpdateOptionStates()
    {
        if (!_loaded)
        {
            return;
        }

        var isNsp = OutputKindBox.SelectedIndex == 0;
        KeysFileBox.IsEnabled = isNsp;
        BrowseKeysButton.IsEnabled = isNsp;
        TitleIdBox.IsEnabled = isNsp;
        IconPathBox.IsEnabled = isNsp;
        BrowseIconButton.IsEnabled = isNsp;
        ContentRootBox.IsEnabled = _capabilitiesKnown && _capabilities.SupportsContentRoot;
        NspHintText.Text = isNsp
            ? "NSP: one installable file (stage_nsp.sh runs after package) built from the link outputs + Content; needs prod.keys, title ID/name and a 256x256 JPEG icon."
            : "SD package: NRO + sdcard/ layout + package manifest (stage_package.sh).";

        // Mods options stay visible but non-interactive until a Mods folder is selected.
        var hasMods = ModsDirBox.Text.Trim().Length > 0;
        ModsControls.IsEnabled = hasMods;
        ModsControls.Opacity = hasMods ? 1.0 : 0.55;
        ModsHintText.Text = hasMods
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

        if (AotModeBox.SelectedIndex == 1 && _capabilitiesKnown && !_capabilities.SupportsAotMode)
        {
            notices.Add("'Optimized (LLVM AOT + dedup)' is not supported by the current CLI (build --help does not list --aot-mode). Update/rebuild the CLI or select 'Fast (standard AOT)'.");
        }

        if (ContentRootBox.Text.Trim().Length > 0 && _capabilitiesKnown && !_capabilities.SupportsContentRoot)
        {
            notices.Add("The installed CLI does not support --content-root; the content-root value is ignored.");
        }

        if (JsonSavesCheck.IsChecked == true && _capabilitiesKnown && !_capabilities.SupportsJsonSaves)
        {
            notices.Add("The installed CLI does not support --json-saves; update/rebuild the CLI or uncheck 'Fast JSON saves'.");
        }

        if (Lz4XnbCheck.IsChecked == true && _capabilitiesKnown && !_capabilities.SupportsLz4Xnb)
        {
            notices.Add("The installed CLI does not support --lz4-xnb; update/rebuild the CLI or uncheck 'Transcode XNB LZX → LZ4'.");
        }

        if (PerfLoggingCheck.IsChecked != true && _capabilitiesKnown && !_capabilities.SupportsPerfLogging)
        {
            notices.Add("The installed CLI does not advertise --no-perf-logging; performance diagnostics cannot be disabled and may stay enabled (CLI default). Rebuild/update the CLI to control them explicitly.");
        }

        CapabilityNotice.Text = string.Join("\n", notices);
        CapabilityNoticeBorder.Visibility = notices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void BtnBuild_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBeginOperation("Cancel build"))
        {
            return;
        }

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
        BtnCancel.Content = cancelLabel;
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

    private async Task StartBuildAsync(CancellationTokenSource cts)
    {
        CaptureSettings();
        SaveSettingsQuietly();

        // Refresh repo + CLI + capabilities right before building (cheap: locate + `build --help`).
        // Work on an immutable click-time snapshot so edits during the probe cannot mix configs.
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
            AppendLog("error: StardewMAPI-nx CLI (stardewmapi-nx.dll or stardewmapi-nx.exe) was not found.");
            AppendLog("  Fix: " + CliLocator.BuildCliHint + " (or set the CLI DLL/EXE path under Advanced).");
            SetStatus("Build not started: CLI DLL not found.");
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
            SetStatus("Build not started: " + probeMessage);
            MessageBox.Show(this, probeMessage + "\n\nFix the CLI so 'build --help' runs successfully, then build again.", "StardewMAPI.nx Builder — cannot start build", MessageBoxButton.OK, MessageBoxImage.Warning);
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

            SetStatus("Build not started: fix the errors shown in the log.");
            MessageBox.Show(this, string.Join("\n\n", built.Errors), "StardewMAPI.nx Builder — cannot start build", MessageBoxButton.OK, MessageBoxImage.Warning);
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

            SetStatus("Build not started: fix the input errors shown in the log.");
            MessageBox.Show(this, string.Join("\n\n", inputErrors), "StardewMAPI.nx Builder — cannot start build", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ClearLog();
        BuildNoteText.Text = string.Join("\n", built.Warnings);
        BuildNoteText.Visibility = built.Warnings.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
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

        // Let the CLI build auto-provision missing host tools even when the CLI binary itself
        // carries no embedded payload (release bundle: the payload lives in this GUI exe).
        ProvisioningPolicy.ApplyAutoProvisionEnvironment(environment, "1");

        _stageParser = new StageProgressParser(nspMode: request.OutputKind == OutputKind.Nsp);
        RebuildStageRows(_stageParser);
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
            line => Dispatcher.BeginInvoke(new Action(() => HandleOutputLine(line))),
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
            SetStatus($"Build succeeded in {result.Duration.TotalSeconds:0.0} s — output: {_lastOutputDir}");
        }
        else
        {
            var logs = string.IsNullOrWhiteSpace(request.WorkDir) ? string.Empty : $" Per-stage logs: {Path.Combine(request.WorkDir, "logs")}";
            AppendLog($"error: build failed with exit code {result.ExitCode} in {result.Duration.TotalSeconds:0.0} s.{logs}");
            if (_lastOutputDir.Length > 0)
            {
                ReportManifestErrors(_lastOutputDir);
            }

            SetStatus($"Build failed (exit code {result.ExitCode}) — see the log above.");
        }
    }

    private void SetRunningState(bool running)
    {
        if (!running)
        {
            BtnCancel.Content = "Cancel build";
        }

        BusyBar.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        UpdateActionButtons();
    }

    private void UpdateActionButtons()
    {
        BtnBuild.IsEnabled = !_running;
        BtnPreflight.IsEnabled = !_running;
        BtnCancel.IsEnabled = _running;
        BtnOpenOutput.IsEnabled = !_running && OutputDirectoryExists();
        BtnOpenLogs.IsEnabled = !_running && Directory.Exists(GetLogsDirectory());
        BtnCopyOutput.IsEnabled = !_running && CurrentOutputPath().Length > 0;
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        if (!_running || _operationCts is null)
        {
            return;
        }

        AppendLog("cancelling... stopping the build and removing its containers.");
        SetStatus("Cancelling...");
        BtnCancel.IsEnabled = false;
        BtnCancel.Content = "Cancelling...";
        try
        {
            _operationCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private string ResolveAgainstRepoRoot(string path) =>
        PathUtil.ResolveAgainstRoot(path, _resolvedRepoRoot.Length > 0 ? _resolvedRepoRoot : null);

    private string CurrentOutputPath() => _lastOutputDir.Length > 0 ? _lastOutputDir : ResolveAgainstRepoRoot(OutputDirBox.Text);

    private bool OutputDirectoryExists()
    {
        var directory = CurrentOutputPath();
        return directory.Length > 0 && Directory.Exists(directory);
    }

    private string GetLogsDirectory()
    {
        var work = string.IsNullOrWhiteSpace(WorkDirBox.Text) ? GuiSettings.DefaultWorkDir() : WorkDirBox.Text.Trim();
        return Path.Combine(ResolveAgainstRepoRoot(work), "logs");
    }

    private void BtnOpenOutput_Click(object sender, RoutedEventArgs e) => OpenDirectory(CurrentOutputPath(), "output folder");

    private void BtnOpenLogs_Click(object sender, RoutedEventArgs e) => OpenDirectory(GetLogsDirectory(), "stage logs folder");

    private void BtnCopyOutput_Click(object sender, RoutedEventArgs e)
    {
        var directory = CurrentOutputPath();
        if (directory.Length == 0)
        {
            SetStatus("No output folder set yet.");
            return;
        }

        if (TrySetClipboardText(directory))
        {
            SetStatus("Copied output path: " + directory);
        }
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
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            AppendLog($"error: could not open {what}: " + ex.Message);
            SetStatus($"Could not open the {what}.");
        }
    }

    private bool TrySetClipboardText(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            AppendLog("error: clipboard is unavailable: " + ex.Message);
            SetStatus("Clipboard is unavailable — try again.");
            return false;
        }
    }

    private void BtnClearLog_Click(object sender, RoutedEventArgs e)
    {
        ClearLog();
        SetStatus("Log cleared.");
    }

    private void BtnCopyLog_Click(object sender, RoutedEventArgs e)
    {
        if (_logLines.Count == 0)
        {
            SetStatus("Log is empty.");
            return;
        }

        if (TrySetClipboardText(string.Join(Environment.NewLine, _logLines)))
        {
            SetStatus($"Copied {_logLines.Count} log line(s) to the clipboard.");
        }
    }

    private void BtnSaveLog_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save build log",
            Filter = "Log files (*.log)|*.log|Text files (*.txt)|*.txt|All files|*.*",
            FileName = $"stardewmapi-nx-build-{DateTime.Now:yyyyMMdd-HHmmss}.log",
            AddExtension = true,
            DefaultExt = ".log",
        };
        var outputDir = CurrentOutputPath();
        if (outputDir.Length > 0 && Directory.Exists(outputDir))
        {
            dialog.InitialDirectory = outputDir;
        }

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            File.WriteAllLines(dialog.FileName, _logLines);
            AppendLog("note: log saved to " + dialog.FileName);
            SetStatus("Saved log: " + dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            AppendLog("error: could not save log: " + ex.Message);
            SetStatus("Could not save log: " + ex.Message);
            MessageBox.Show(this, "Could not save the log file:\n\n" + ex.Message, "StardewMAPI.nx Builder — save log", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string target } || FindName(target) is not TextBox box)
        {
            return;
        }

        var dialog = new OpenFolderDialog { Title = "Select folder" };
        var current = box.Text.Trim();
        if (current.Length > 0 && Directory.Exists(current))
        {
            dialog.InitialDirectory = current;
        }

        if (dialog.ShowDialog(this) == true)
        {
            box.Text = dialog.FolderName;
            OnPathPicked(box);
        }
    }

    private void BrowseKeys_Click(object sender, RoutedEventArgs e) =>
        BrowseFile(KeysFileBox, "Select your prod.keys (never copied into the repo)", "Keys file|prod.keys;*.keys|All files|*.*");

    private void BrowseIcon_Click(object sender, RoutedEventArgs e) =>
        BrowseFile(IconPathBox, "Select a 256x256 JPEG icon", "JPEG image|*.jpg;*.jpeg|All files|*.*");

    private void BrowseCli_Click(object sender, RoutedEventArgs e) =>
        BrowseFile(CliDllBox, "Select stardewmapi-nx.dll or stardewmapi-nx.exe", "CLI|stardewmapi-nx.dll;stardewmapi-nx.exe|DLL files|*.dll|Executable files|*.exe|All files|*.*");

    private void BrowseFile(TextBox box, string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        var current = box.Text.Trim();
        if (current.Length > 0)
        {
            var directory = Path.GetDirectoryName(current);
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
            {
                dialog.InitialDirectory = directory;
            }
        }

        if (dialog.ShowDialog(this) == true)
        {
            box.Text = dialog.FileName;
            OnPathPicked(box);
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

    private void RebuildStageRows(StageProgressParser parser)
    {
        _stageRows.Clear();
        foreach (var stage in parser.Stages)
        {
            _stageRows.Add(new StageRow(stage, parser[stage]));
        }
    }

    private void ApplyStageUpdate(StageUpdate update)
    {
        foreach (var row in _stageRows)
        {
            if (row.Stage == update.Stage)
            {
                row.SetStatus(update.Status);
                return;
            }
        }
    }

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

    private Brush ResourceBrush(string key) => TryFindResource(key) as Brush ?? Brushes.Transparent;

    private Brush BrushForLogKind(LogLineKind kind) => kind switch
    {
        LogLineKind.Success => ResourceBrush("LogSuccessBrush"),
        LogLineKind.Warning => ResourceBrush("LogWarnBrush"),
        LogLineKind.Error => ResourceBrush("LogErrorBrush"),
        _ => ResourceBrush("LogTextBrush"),
    };

    private void ClearLog()
    {
        _logClassifier.Reset();
        _logLines.Clear();
        LogBox.Document.Blocks.Clear();
        UpdateLogPlaceholder();
    }

    private static string ShortHash(string hash) => hash.Length <= 16 ? hash : hash[..16] + "...";

    private void UpdateLogPlaceholder()
    {
        if (LogPlaceholder is not null)
        {
            LogPlaceholder.Visibility = _logLines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void AppendLog(string text)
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
        var paragraph = new Paragraph(new Run(line) { Foreground = BrushForLogKind(kind) })
        {
            Margin = new Thickness(0),
            Padding = new Thickness(0),
            TextAlignment = TextAlignment.Left,
        };
        LogBox.Document.Blocks.Add(paragraph);
        _logLines.Add(line);
        while (_logLines.Count > MaxLogLines)
        {
            _logLines.RemoveAt(0);
        }

        while (LogBox.Document.Blocks.Count > MaxLogLines && LogBox.Document.Blocks.FirstBlock is { } firstBlock)
        {
            LogBox.Document.Blocks.Remove(firstBlock);
        }

        UpdateLogPlaceholder();
        LogBox.ScrollToEnd();
    }

    private void SetStatus(string text) => StatusText.Text = text;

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

internal sealed class PreflightRow
{
    public string StatusName { get; init; } = "Skipped";

    public string StatusText { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public string Detail { get; init; } = string.Empty;

    public string FixText { get; init; } = string.Empty;

    public Visibility FixVisibility { get; init; } = Visibility.Collapsed;

    public static PreflightRow FromCheck(PreflightCheck check) => new()
    {
        StatusName = check.Status switch
        {
            CheckStatus.Ok => "Ok",
            CheckStatus.Warn => "Warn",
            CheckStatus.Fail => "Fail",
            _ => "Skipped",
        },
        StatusText = check.Status switch
        {
            CheckStatus.Ok => "OK",
            CheckStatus.Warn => "WARN",
            CheckStatus.Fail => "FAIL",
            _ => "SKIP",
        },
        Title = check.Title,
        Detail = check.Detail,
        FixText = string.IsNullOrWhiteSpace(check.Fix) ? string.Empty : "Fix: " + check.Fix,
        FixVisibility = string.IsNullOrWhiteSpace(check.Fix) ? Visibility.Collapsed : Visibility.Visible,
    };
}

internal sealed class StageRow : INotifyPropertyChanged
{
    private StageStatus _status;

    public StageRow(BuildStage stage, StageStatus status)
    {
        Stage = stage;
        _status = status;
        Apply();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public BuildStage Stage { get; }

    public string Label { get; private set; } = string.Empty;

    public string StatusName { get; private set; } = "Pending";

    public string ToolTip { get; private set; } = string.Empty;

    public void SetStatus(StageStatus status)
    {
        if (status == _status)
        {
            return;
        }

        _status = status;
        Apply();
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(StatusName));
        OnPropertyChanged(nameof(ToolTip));
    }

    private void Apply()
    {
        var name = StageProgressParser.DisplayName(Stage);
        StatusName = _status.ToString();
        switch (_status)
        {
            case StageStatus.Running:
                Label = $"{name} · running";
                ToolTip = $"Stage '{name}' is running.";
                break;
            case StageStatus.Completed:
                Label = $"{name} · done";
                ToolTip = $"Stage '{name}' completed.";
                break;
            case StageStatus.Failed:
                Label = $"{name} · failed";
                ToolTip = $"Stage '{name}' failed; see the log and <workdir>\\logs\\{name}.log.";
                break;
            case StageStatus.Skipped:
                Label = $"{name} · skipped";
                ToolTip = $"Stage '{name}' was not run.";
                break;
            case StageStatus.Cancelled:
                Label = $"{name} · cancelled";
                ToolTip = $"Stage '{name}' was cancelled.";
                break;
            default:
                Label = $"{name} · pending";
                ToolTip = $"Stage '{name}' has not started.";
                break;
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
