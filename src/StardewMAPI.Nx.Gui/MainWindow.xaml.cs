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
    private static readonly string[] FromStageValues = [string.Empty, "prepare", "patch", "bake", "aot", "link", "package", "nsp"];

    private const int MaxLogLines = 5000;

    private static readonly Brush LogNeutralBrush = MakeLogBrush(0xE6, 0xE6, 0xE6);
    private static readonly Brush LogSuccessBrush = MakeLogBrush(0x89, 0xD1, 0x85);
    private static readonly Brush LogWarningBrush = MakeLogBrush(0xE5, 0xC0, 0x7B);
    private static readonly Brush LogErrorBrush = MakeLogBrush(0xF4, 0x87, 0x71);

    private readonly BuildProcessRunner _runner = new();
    private readonly LogClassifier _logClassifier = new();
    private readonly ObservableCollection<PreflightRow> _preflightRows = [];
    private readonly ObservableCollection<StageRow> _stageRows = [];
    private static readonly TimeSpan PreflightDebounceDelay = TimeSpan.FromMilliseconds(600);

    private readonly List<string> _logLines = [];
    private readonly Stopwatch _buildStopwatch = new();
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _preflightDebounceTimer;

    private GuiSettings _settings = GuiSettings.CreateDefault();
    private CliCapabilities _capabilities = CliCapabilities.None;
    private bool _capabilitiesKnown;
    private CancellationTokenSource? _buildCts;
    private StageProgressParser _stageParser = new();
    private bool _running;
    private int _buildGeneration;
    private PreflightRequest? _pendingPreflightRequest;
    private PreflightRequest? _lastAppliedPreflightRequest;
    private bool _preflightRunning;
    private bool _preflightManual;
    private int _preflightVersion;
    private string _lastPreflightSummary = string.Empty;
    private string _lastPreflightStatus = string.Empty;
    private bool _loaded;
    private bool _loadingControls;
    private string _lastOutputDir = string.Empty;

    public MainWindow()
    {
        InitializeComponent();
        // Fit the window on smaller / high-DPI displays (e.g. 1080p at 125% = 1536x864 DIPs) and center it.
        var workArea = SystemParameters.WorkArea;
        Width = Math.Min(Width, Math.Max(MinWidth, workArea.Width - 32));
        Height = Math.Min(Height, Math.Max(MinHeight, workArea.Height - 32));
        LogBox.Document.PagePadding = new Thickness(4);
        LogBox.Document.TextAlignment = TextAlignment.Left;
        LogBox.Document.FontFamily = new FontFamily("Consolas");
        LogBox.Document.FontSize = 12;
        LogBox.Document.Foreground = LogNeutralBrush;
        LogBox.Document.Blocks.Clear();
        PreflightList.ItemsSource = _preflightRows;
        StageList.ItemsSource = _stageRows;
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statusTimer.Tick += (_, _) => UpdateElapsedStatus();
        _preflightDebounceTimer = new DispatcherTimer { Interval = PreflightDebounceDelay };
        _preflightDebounceTimer.Tick += async (_, _) =>
        {
            _preflightDebounceTimer.Stop();
            await RunPreflightLoopAsync();
        };
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            SettingsStore.TryLoad(SettingsStore.DefaultPath, out var loaded, out var loadError);
            _settings = loaded;
            _loaded = true;
            LoadControlsFromSettings(_settings);
            _stageParser = new StageProgressParser(nspMode: OutputKindBox.SelectedIndex == 0);
            RebuildStageRows(_stageParser);
            AppendLog("StardewMAPI-nx Builder ready. Settings: " + SettingsStore.DefaultPath);
            if (loadError is not null)
            {
                AppendLog($"warning: could not load settings ({loadError}); using defaults.");
            }

            UpdateActionButtons();
            RequestPreflight(immediate: true, logDetails: true);
        }
        catch (Exception ex)
        {
            AppendLog("error: startup failed: " + ex.Message);
            SetStatus("Startup failed: " + ex.Message);
        }
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        _preflightDebounceTimer.Stop();
        _pendingPreflightRequest = null;
        _preflightVersion++;

        if (_loaded)
        {
            CaptureSettings();
            try
            {
                SettingsStore.Save(SettingsStore.DefaultPath, _settings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Nothing else to do while closing.
            }
        }

        try
        {
            _buildCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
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
            AuthorBox.Text = settings.Author;
            VersionBox.Text = settings.Version;
            IconPathBox.Text = settings.IconPath;
            ContentRootBox.Text = settings.ContentRoot;
            InputsDirBox.Text = settings.InputsDir;
            DockerImageBox.Text = settings.DockerImage;
            CliDllBox.Text = settings.CliDll;
            RepoRootBox.Text = settings.RepoRoot;
            OutputKindBox.SelectedIndex = settings.OutputKind == OutputKind.SdPackage ? 1 : 0;
            ModAotBox.SelectedIndex = settings.ModAot == ModAotMode.Full ? 1 : 0;
            AotModeBox.SelectedIndex = settings.AotMode == AotMode.Optimized ? 1 : 0;
            DockerBox.SelectedIndex = Math.Clamp((int)settings.Docker, 0, 2);
            var fromStage = settings.FromStage.Trim().ToLowerInvariant();
            var fromStageIndex = Array.IndexOf(FromStageValues, fromStage);
            FromStageBox.SelectedIndex = fromStageIndex >= 0 ? fromStageIndex : 0;
            BakeModsCheck.IsChecked = settings.BakeMods;
            ContentReadersCheck.IsChecked = settings.GenerateContentReaders;
            JsonSavesCheck.IsChecked = settings.JsonSaves;
            ZipCheck.IsChecked = settings.Zip;
            FreshCheck.IsChecked = settings.Fresh;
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
        _settings.Author = AuthorBox.Text.Trim();
        _settings.Version = VersionBox.Text.Trim();
        _settings.IconPath = IconPathBox.Text.Trim();
        _settings.ContentRoot = ContentRootBox.Text.Trim();
        _settings.InputsDir = InputsDirBox.Text.Trim();
        _settings.DockerImage = DockerImageBox.Text.Trim();
        _settings.CliDll = CliDllBox.Text.Trim();
        _settings.RepoRoot = RepoRootBox.Text.Trim();
        _settings.OutputKind = OutputKindBox.SelectedIndex == 1 ? OutputKind.SdPackage : OutputKind.Nsp;
        _settings.ModAot = ModAotBox.SelectedIndex == 1 ? ModAotMode.Full : ModAotMode.Minimal;
        _settings.AotMode = AotModeBox.SelectedIndex == 1 ? AotMode.Optimized : AotMode.Fast;
        _settings.Docker = (DockerMode)Math.Clamp(DockerBox.SelectedIndex, 0, 2);
        var fromStageIndex = FromStageBox.SelectedIndex;
        _settings.FromStage = fromStageIndex > 0 && fromStageIndex < FromStageValues.Length ? FromStageValues[fromStageIndex] : string.Empty;
        _settings.BakeMods = BakeModsCheck.IsChecked == true;
        _settings.GenerateContentReaders = ContentReadersCheck.IsChecked == true;
        _settings.JsonSaves = JsonSavesCheck.IsChecked == true;
        _settings.Zip = ZipCheck.IsChecked == true;
        _settings.Fresh = FreshCheck.IsChecked == true;
        return _settings;
    }

    private void Options_Changed(object sender, SelectionChangedEventArgs e) => OnOptionEdited(immediate: true);

    private void Options_CheckChanged(object sender, RoutedEventArgs e) => OnOptionEdited(immediate: true);

    private void Options_TextChanged(object sender, TextChangedEventArgs e) => OnOptionEdited(immediate: false);

    /// <summary>Called after a folder/file picker wrote a new path into its text box.</summary>
    private void OnPathPicked() => OnOptionEdited(immediate: true);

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
    private void RequestPreflight(bool immediate, bool logDetails)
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
            if (_pendingPreflightRequest is null && !PreflightRefresh.ShouldRefresh(_lastAppliedPreflightRequest, request))
            {
                return;
            }

            if (_pendingPreflightRequest is not null && _pendingPreflightRequest.Equals(request))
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
                        _ = RunPreflightLoopAsync();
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
        _preflightVersion++;
        _preflightDebounceTimer.Stop();
        if (immediate)
        {
            _ = RunPreflightLoopAsync();
        }
        else
        {
            _preflightDebounceTimer.Start();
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
                _preflightManual = false;
                if (!logDetails && !PreflightRefresh.ShouldRefresh(_lastAppliedPreflightRequest, request))
                {
                    // Inputs changed back to what is already displayed (or a run for the same snapshot finished first).
                    RestorePreflightStatus(restoreStatus: !_running && statusOwned);
                    break;
                }

                PreflightSummaryText.Text = "Checking...";
                var buildGeneration = _buildGeneration;
                var updateStatus = !_running;
                if (updateStatus)
                {
                    SetStatus("Running preflight checks (read-only)...");
                    statusOwned = true;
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

                var updateStatusForReport = !_running && buildGeneration == _buildGeneration;
                ApplyPreflightReport(report, request, logDetails, updateStatusForReport);
                break;
            }
        }
        finally
        {
            _pendingPreflightRequest = null;
            _preflightRunning = false;
        }
    }

    private void ApplyPreflightReport(PreflightReport report, PreflightRequest request, bool logDetails, bool updateStatus)
    {
        _capabilities = report.Capabilities;
        _capabilitiesKnown = true;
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
        SaveSettingsQuietly();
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

        _lastPreflightStatus = report.HasFailures
            ? $"Preflight: {report.FailureCount} blocker(s) found — see the Preflight panel."
            : $"Preflight OK ({report.WarningCount} warning(s)). Ready to build.";
        if (updateStatus)
        {
            SetStatus(_lastPreflightStatus);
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
        TitleNameBox.IsEnabled = isNsp;
        AuthorBox.IsEnabled = isNsp;
        IconPathBox.IsEnabled = isNsp;
        BrowseIconButton.IsEnabled = isNsp;
        ContentRootBox.IsEnabled = _capabilitiesKnown && _capabilities.SupportsContentRoot;
        ZipCheck.IsEnabled = true;
        NspHintText.Text = isNsp
            ? "NSP: one installable file (stage_nsp.sh runs after package) built from the link outputs + Content; needs prod.keys, title ID/name and a 256x256 JPEG icon. With zip checked the CLI can also add StardewMAPI-nx-<version>-nsp.zip."
            : "SD package: NRO + sdcard/ layout + package manifest (stage_package.sh); optionally zipped with --zip.";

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
            if (!_capabilities.SupportsAuthor) missing.Add("--author");
            if (!_capabilities.SupportsIcon) missing.Add("--icon");
            if (missing.Count > 0)
            {
                notices.Add("CLI note: build --nsp does not advertise " + string.Join(", ", missing) + "; those fields are not forwarded (the prod.keys path is exported as " + BuildArguments.ProdKeysEnvironmentVariable + ").");
            }
        }

        if (ModAotBox.SelectedIndex == 1 && _capabilitiesKnown && !_capabilities.SupportsFullModAot)
        {
            notices.Add("'Full' mod AOT inputs are not supported by the current CLI (bake always uses minimal AOT inputs). Select 'Minimal' to build.");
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

        CapabilityNotice.Text = string.Join("\n", notices);
        CapabilityNoticeBorder.Visibility = notices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void BtnBuild_Click(object sender, RoutedEventArgs e)
    {
        if (_running)
        {
            return;
        }

        try
        {
            await StartBuildAsync();
        }
        catch (Exception ex)
        {
            AppendLog("error: " + ex);
            SetStatus("Build failed: " + ex.Message);
            ResetRunningState();
        }
    }

    private async Task StartBuildAsync()
    {
        CaptureSettings();
        SaveSettingsQuietly();

        // Refresh repo + CLI + capabilities right before building (cheap: locate + `build --help`).
        var settings = _settings;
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

        if (cliDll is null)
        {
            AppendLog("error: StardewMAPI-nx CLI DLL (stardewmapi-nx.dll) was not found.");
            AppendLog("  Fix: " + CliLocator.BuildCliHint + " (or set the CLI DLL path under Advanced).");
            SetStatus("Build not started: CLI DLL not found.");
            return;
        }

        _capabilities = capabilities;
        _capabilitiesKnown = true;
        UpdateOptionStates();
        if (capabilityError is not null)
        {
            AppendLog("warning: CLI capability probe: " + capabilityError);
        }

        var request = BuildRequest.FromSettings(settings, repoRoot);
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

        ClearLog();
        BuildNoteText.Text = string.Join("\n", built.Warnings);
        BuildNoteText.Visibility = built.Warnings.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var warning in built.Warnings)
        {
            AppendLog("warning: " + warning);
        }

        var fullArgs = new List<string> { cliDll };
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

        _stageParser = new StageProgressParser(nspMode: request.OutputKind == OutputKind.Nsp);
        RebuildStageRows(_stageParser);
        _lastOutputDir = string.Empty;
        _buildStopwatch.Restart();
        _statusTimer.Start();

        _running = true;
        _buildGeneration++;
        _preflightDebounceTimer.Stop();
        using var cts = new CancellationTokenSource();
        _buildCts = cts;
        SetRunningState(true);
        AppendLog("> dotnet " + BuildArguments.FormatForDisplay(fullArgs));
        foreach (var (key, value) in environment)
        {
            AppendLog($"  env {key}={value}");
        }

        SetStatus("Building...");

        try
        {
            var result = await _runner.RunAsync(
                "dotnet",
                fullArgs,
                repoRoot,
                environment,
                line => Dispatcher.BeginInvoke(new Action(() => HandleOutputLine(line))),
                cts.Token);

            _statusTimer.Stop();
            _buildStopwatch.Stop();
            _running = false;
            _buildCts = null;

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
                SetRunningState(false);
                SetStatus("Build cancelled.");
                return;
            }

            if (!result.Started)
            {
                var message = result.Error ?? "process did not start";
                AppendLog("error: failed to start dotnet: " + message);
                SetRunningState(false);
                SetStatus("Build failed to start: " + message);
                return;
            }

            AppendLog(string.Empty);
            if (result.ExitCode == 0)
            {
                AppendLog($"build succeeded (exit code 0) in {result.Duration.TotalSeconds:0.0} s.");
                ReportOutputs(request.OutputDir);
                SetRunningState(false);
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

                SetRunningState(false);
                SetStatus($"Build failed (exit code {result.ExitCode}) — see the log above.");
            }
        }
        finally
        {
            if (ReferenceEquals(_buildCts, cts))
            {
                _buildCts = null;
                if (_running)
                {
                    ResetRunningState();
                }
            }
        }
    }

    private void ResetRunningState()
    {
        _statusTimer.Stop();
        _buildStopwatch.Stop();
        _running = false;
        _buildCts = null;
        SetRunningState(false);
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
        if (!_running || _buildCts is null)
        {
            return;
        }

        AppendLog("cancelling... killing the build process tree.");
        SetStatus("Cancelling...");
        BtnCancel.IsEnabled = false;
        BtnCancel.Content = "Cancelling...";
        try
        {
            _buildCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private string CurrentOutputPath() => _lastOutputDir.Length > 0 ? _lastOutputDir : OutputDirBox.Text.Trim();

    private bool OutputDirectoryExists()
    {
        var directory = CurrentOutputPath();
        return directory.Length > 0 && Directory.Exists(directory);
    }

    private string GetLogsDirectory()
    {
        var work = string.IsNullOrWhiteSpace(WorkDirBox.Text) ? GuiSettings.DefaultWorkDir() : WorkDirBox.Text.Trim();
        return Path.Combine(work, "logs");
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
            OnPathPicked();
        }
    }

    private void BrowseKeys_Click(object sender, RoutedEventArgs e) =>
        BrowseFile(KeysFileBox, "Select your prod.keys (never copied into the repo)", "Keys file|prod.keys;*.keys|All files|*.*");

    private void BrowseIcon_Click(object sender, RoutedEventArgs e) =>
        BrowseFile(IconPathBox, "Select a 256x256 JPEG icon", "JPEG image|*.jpg;*.jpeg|All files|*.*");

    private void BrowseCli_Click(object sender, RoutedEventArgs e) =>
        BrowseFile(CliDllBox, "Select stardewmapi-nx.dll", "CLI DLL|stardewmapi-nx.dll|DLL files|*.dll|All files|*.*");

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
            OnPathPicked();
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
                .Where(static artifact => artifact.Path is not null && artifact.Name is "nsp" or "nsp-manifest" or "nsp-zip" or "zip" or "package-manifest" or "sdcard-nro" or "sdcard-version")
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

    private static Brush MakeLogBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static Brush BrushForLogKind(LogLineKind kind) => kind switch
    {
        LogLineKind.Success => LogSuccessBrush,
        LogLineKind.Warning => LogWarningBrush,
        LogLineKind.Error => LogErrorBrush,
        _ => LogNeutralBrush,
    };

    private void ClearLog()
    {
        _logClassifier.Reset();
        _logLines.Clear();
        LogBox.Document.Blocks.Clear();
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

    private void SaveSettingsQuietly()
    {
        try
        {
            SettingsStore.Save(SettingsStore.DefaultPath, _settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppendLog("warning: could not save settings: " + ex.Message);
        }
    }
}

internal sealed class PreflightRow
{
    private static readonly Brush FailBackground = MakeRowBrush(0xFF, 0xF1, 0xF1);
    private static readonly Brush WarnBackground = MakeRowBrush(0xFF, 0xFA, 0xEB);

    public string StatusText { get; init; } = string.Empty;

    public Brush StatusBrush { get; init; } = Brushes.Gray;

    public Brush RowBackground { get; init; } = Brushes.Transparent;

    public string Title { get; init; } = string.Empty;

    public string Detail { get; init; } = string.Empty;

    public string FixText { get; init; } = string.Empty;

    public Visibility FixVisibility { get; init; } = Visibility.Collapsed;

    public static PreflightRow FromCheck(PreflightCheck check) => new()
    {
        StatusText = check.Status switch
        {
            CheckStatus.Ok => "OK",
            CheckStatus.Warn => "WARN",
            CheckStatus.Fail => "FAIL",
            _ => "SKIP",
        },
        StatusBrush = check.Status switch
        {
            CheckStatus.Ok => Brushes.ForestGreen,
            CheckStatus.Warn => Brushes.DarkGoldenrod,
            CheckStatus.Fail => Brushes.Firebrick,
            _ => Brushes.Gray,
        },
        RowBackground = check.Status switch
        {
            CheckStatus.Fail => FailBackground,
            CheckStatus.Warn => WarnBackground,
            _ => Brushes.Transparent,
        },
        Title = check.Title,
        Detail = check.Detail,
        FixText = string.IsNullOrWhiteSpace(check.Fix) ? string.Empty : "Fix: " + check.Fix,
        FixVisibility = string.IsNullOrWhiteSpace(check.Fix) ? Visibility.Collapsed : Visibility.Visible,
    };

    private static Brush MakeRowBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}

internal sealed class StageRow : INotifyPropertyChanged
{
    private static readonly SolidColorBrush PendingBackground = MakeBrush(0xF2, 0xF2, 0xF2);
    private static readonly SolidColorBrush PendingBorder = MakeBrush(0xBD, 0xBD, 0xBD);
    private static readonly SolidColorBrush PendingForeground = MakeBrush(0x61, 0x61, 0x61);
    private static readonly SolidColorBrush RunningBackground = MakeBrush(0xE3, 0xF2, 0xFD);
    private static readonly SolidColorBrush RunningBorder = MakeBrush(0x15, 0x65, 0xC0);
    private static readonly SolidColorBrush RunningForeground = MakeBrush(0x0D, 0x47, 0xA1);
    private static readonly SolidColorBrush CompletedBackground = MakeBrush(0xE8, 0xF5, 0xE9);
    private static readonly SolidColorBrush CompletedBorder = MakeBrush(0x2E, 0x7D, 0x32);
    private static readonly SolidColorBrush CompletedForeground = MakeBrush(0x1B, 0x5E, 0x20);
    private static readonly SolidColorBrush FailedBackground = MakeBrush(0xFF, 0xEB, 0xEE);
    private static readonly SolidColorBrush FailedBorder = MakeBrush(0xC6, 0x28, 0x28);
    private static readonly SolidColorBrush FailedForeground = MakeBrush(0xB7, 0x1C, 0x1C);
    private static readonly SolidColorBrush SkippedBackground = MakeBrush(0xFA, 0xFA, 0xFA);
    private static readonly SolidColorBrush SkippedBorder = MakeBrush(0xE0, 0xE0, 0xE0);
    private static readonly SolidColorBrush SkippedForeground = MakeBrush(0x9E, 0x9E, 0x9E);
    private static readonly SolidColorBrush CancelledBackground = MakeBrush(0xFF, 0xF3, 0xE0);
    private static readonly SolidColorBrush CancelledBorder = MakeBrush(0xEF, 0x6C, 0x00);
    private static readonly SolidColorBrush CancelledForeground = MakeBrush(0xE6, 0x51, 0x00);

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

    public Brush Background { get; private set; } = PendingBackground;

    public Brush BorderBrush { get; private set; } = PendingBorder;

    public Brush Foreground { get; private set; } = PendingForeground;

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
        OnPropertyChanged(nameof(Background));
        OnPropertyChanged(nameof(BorderBrush));
        OnPropertyChanged(nameof(Foreground));
        OnPropertyChanged(nameof(ToolTip));
    }

    private void Apply()
    {
        var name = StageProgressParser.DisplayName(Stage);
        switch (_status)
        {
            case StageStatus.Running:
                Label = $"{name} · running";
                Background = RunningBackground;
                BorderBrush = RunningBorder;
                Foreground = RunningForeground;
                ToolTip = $"Stage '{name}' is running.";
                break;
            case StageStatus.Completed:
                Label = $"{name} · done";
                Background = CompletedBackground;
                BorderBrush = CompletedBorder;
                Foreground = CompletedForeground;
                ToolTip = $"Stage '{name}' completed.";
                break;
            case StageStatus.Failed:
                Label = $"{name} · failed";
                Background = FailedBackground;
                BorderBrush = FailedBorder;
                Foreground = FailedForeground;
                ToolTip = $"Stage '{name}' failed; see the log and <workdir>\\logs\\{name}.log.";
                break;
            case StageStatus.Skipped:
                Label = $"{name} · skipped";
                Background = SkippedBackground;
                BorderBrush = SkippedBorder;
                Foreground = SkippedForeground;
                ToolTip = $"Stage '{name}' was not run.";
                break;
            case StageStatus.Cancelled:
                Label = $"{name} · cancelled";
                Background = CancelledBackground;
                BorderBrush = CancelledBorder;
                Foreground = CancelledForeground;
                ToolTip = $"Stage '{name}' was cancelled.";
                break;
            default:
                Label = $"{name} · pending";
                Background = PendingBackground;
                BorderBrush = PendingBorder;
                Foreground = PendingForeground;
                ToolTip = $"Stage '{name}' has not started.";
                break;
        }
    }

    private static SolidColorBrush MakeBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
