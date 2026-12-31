using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;

namespace StardewMAPI.Nx.Gui.Avalonia;

/// <summary>Main window layout (all controls are built in code; no XAML).</summary>
public sealed partial class MainWindow
{
    private readonly List<ThemedBinding> _themed = [];
    private readonly List<ThemedBinding> _preflightRowBindings = [];
    private List<ThemedBinding>? _themedSink;

    private ComboBox _themeBox = null!;
    private TextBox _gameDirBox = null!;
    private TextBox _modsDirBox = null!;
    private TextBox _outputDirBox = null!;
    private TextBox _workDirBox = null!;
    private ComboBox _outputKindBox = null!;
    private TextBlock _nspHintText = null!;
    private TextBox _versionBox = null!;
    private ComboBox _aotModeBox = null!;
    private CheckBox _jsonSavesCheck = null!;
    private TextBlock _modsHintText = null!;
    private StackPanel _modsControls = null!;
    private ComboBox _modAotBox = null!;
    private CheckBox _contentReadersCheck = null!;
    private CheckBox _freshCheck = null!;
    private CheckBox _lz4XnbCheck = null!;

    private CheckBox _perfLoggingCheck = null!;
    private ComboBox _dockerBox = null!;
    private TextBox _contentRootBox = null!;
    private TextBox _keysFileBox = null!;
    private Button _browseKeysButton = null!;
    private TextBox _titleIdBox = null!;
    private TextBox _titleNameBox = null!;
    private TextBox _iconPathBox = null!;
    private Button _browseIconButton = null!;
    private Button _btnAdvanced = null!;
    private StackPanel _advancedPanel = null!;
    private TextBox _inputsDirBox = null!;
    private TextBox _dockerImageBox = null!;
    private TextBox _cliDllBox = null!;
    private TextBox _repoRootBox = null!;

    private Button _btnPreflight = null!;
    private Button _btnBuild = null!;
    private Button _btnCancel = null!;
    private Button _btnOpenOutput = null!;
    private Button _btnOpenLogs = null!;
    private Button _btnCopyOutput = null!;

    private Border _capabilityNoticeBorder = null!;
    private TextBlock _capabilityNoticeText = null!;
    private Border _buildErrorBorder = null!;
    private TextBlock _buildErrorText = null!;
    private TextBlock _preflightSummaryText = null!;
    private StackPanel _preflightStack = null!;
    private WrapPanel _stagePanel = null!;
    private TextBlock _buildNoteText = null!;
    private Button _btnClearLog = null!;
    private Button _btnCopyLog = null!;
    private Button _btnSaveLog = null!;
    private ScrollViewer _logScroll = null!;
    private StackPanel _logStack = null!;
    private TextBlock _logPlaceholder = null!;
    private ProgressBar _busyBar = null!;
    private TextBlock _statusText = null!;

    private sealed record ThemedBinding(AvaloniaObject Target, AvaloniaProperty Property, Func<Palette, IBrush> Brush)
    {
        public void Apply(Palette palette) => Target.SetValue(Property, Brush(palette));
    }

    private T Themed<T>(T control, AvaloniaProperty property, Func<Palette, IBrush> brush)
        where T : AvaloniaObject
    {
        var binding = new ThemedBinding(control, property, brush);
        _themed.Add(binding);
        _themedSink?.Add(binding);
        control.SetValue(property, brush(_palette));
        return control;
    }

    private static void Tooltip(Control control, string text) => ToolTip.SetTip(control, text);

    private TextBlock ThemedText(string text, Func<Palette, IBrush> brush, double fontSize = 12, bool semibold = false, bool wrap = true)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (semibold)
        {
            block.FontWeight = FontWeight.SemiBold;
        }

        return Themed(block, TextBlock.ForegroundProperty, brush);
    }

    private TextBlock SectionTitle(string text, bool topMargin = true)
    {
        var block = ThemedText(text, p => p.Text, 14, semibold: true, wrap: false);
        block.Margin = new Thickness(0, topMargin ? 14 : 0, 0, 6);
        return block;
    }

    private TextBlock Hint(string text)
    {
        var block = ThemedText(text, p => p.Subtle, 11);
        block.Margin = new Thickness(0, 3, 0, 0);
        return block;
    }

    private Border Divider()
    {
        var line = new Border { Height = 1, Margin = new Thickness(0, 14, 0, 2) };
        return Themed(line, Border.BackgroundProperty, p => p.Divider);
    }

    private StackPanel Field(string label, Control input, string? hint = null)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var labelBlock = ThemedText(label, p => p.Text, 12, semibold: true, wrap: false);
        labelBlock.Margin = new Thickness(0, 0, 0, 3);
        panel.Children.Add(labelBlock);
        panel.Children.Add(input);
        if (!string.IsNullOrEmpty(hint))
        {
            panel.Children.Add(Hint(hint));
        }

        return panel;
    }

    private StackPanel CheckField(CheckBox check, string hint)
    {
        check.Margin = new Thickness(0, 10, 0, 0);
        var panel = new StackPanel();
        panel.Children.Add(check);
        panel.Children.Add(Hint(hint));
        return panel;
    }

    private TextBox MakeTextBox(string? tooltip = null, Action? changed = null)
    {
        var box = new TextBox { FontSize = 12 };
        if (tooltip is not null)
        {
            Tooltip(box, tooltip);
        }

        if (changed is not null)
        {
            box.TextChanged += (_, _) => changed();
        }

        return box;
    }

    private Button MakeButton(string content, Action onClick, string? tooltip = null, double fontSize = 12)
    {
        var button = new Button { Content = content, FontSize = fontSize, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        if (tooltip is not null)
        {
            Tooltip(button, tooltip);
        }

        button.Click += (_, _) => onClick();
        return button;
    }

    private Button MakeBrowseButton(Action onClick, string tooltip)
    {
        var button = MakeButton("...", onClick, tooltip);
        button.Width = 34;
        button.Height = 30;
        button.Padding = new Thickness(0);
        button.Margin = new Thickness(6, 0, 0, 0);
        button.VerticalAlignment = VerticalAlignment.Center;
        return button;
    }

    private Grid PathRow(TextBox box, Button browse)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(box, 0);
        Grid.SetColumn(browse, 1);
        grid.Children.Add(box);
        grid.Children.Add(browse);
        return grid;
    }

    private ComboBox MakeCombo(string[] items, string tooltip, Action changed)
    {
        var combo = new ComboBox { ItemsSource = items, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 180 };
        Tooltip(combo, tooltip);
        combo.SelectionChanged += (_, _) => changed();
        return combo;
    }

    private CheckBox MakeCheck(string content, string tooltip, Action changed)
    {
        var check = new CheckBox { Content = content, FontSize = 12 };
        Tooltip(check, tooltip);
        check.IsCheckedChanged += (_, _) => changed();
        return check;
    }

    private Border Card(Control child, double padH = 14, double padV = 12)
    {
        var border = new Border
        {
            Child = child,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(padH, padV),
        };
        Themed(border, Border.BackgroundProperty, p => p.CardBg);
        Themed(border, Border.BorderBrushProperty, p => p.CardBorder);
        return border;
    }

    private void BuildUi()
    {
        Title = "StardewMAPI-nx Builder";
        Width = 1320;
        Height = 880;
        MinWidth = 1060;
        MinHeight = 680;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Themed(this, TemplatedControl.BackgroundProperty, p => p.WindowBg);
        Themed(this, TemplatedControl.ForegroundProperty, p => p.Text);

        try
        {
            using var iconStream = AssetLoader.Open(new Uri("avares://StardewMAPI.Nx.Gui.Avalonia/Assets/chicken.ico"));
            Icon = new WindowIcon(iconStream);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            // Window icon is optional (e.g. missing platform decoder).
        }

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        root.Children.Add(BuildHeader());
        var body = BuildBody();
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        var status = BuildStatusBar();
        Grid.SetRow(status, 2);
        root.Children.Add(status);
        Content = root;
    }

    private Control BuildHeader()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

        var iconBox = new Border
        {
            Width = 46,
            Height = 46,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 13, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Themed(iconBox, Border.BackgroundProperty, p => p.IconBg);
        Themed(iconBox, Border.BorderBrushProperty, p => p.IconBorder);
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://StardewMAPI.Nx.Gui.Avalonia/Assets/chicken.png"));
            var bitmap = new Bitmap(stream);
            var image = new Image { Source = bitmap, Width = 34, Height = 34, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
            iconBox.Child = image;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            iconBox.Child = ThemedText("chicken", p => p.HeaderLabel, 9, wrap: false);
        }

        Grid.SetColumn(iconBox, 0);
        grid.Children.Add(iconBox);

        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(ThemedText("StardewMAPI-nx Builder", p => p.HeaderTitle, 21, semibold: true, wrap: false));
        var subtitle = ThemedText("Build a Switch NRO or single-file NSP from Stardew Valley and your SMAPI mods", p => p.HeaderSubtitle, 12);
        subtitle.Margin = new Thickness(0, 1, 0, 0);
        titles.Children.Add(subtitle);
        Grid.SetColumn(titles, 1);
        grid.Children.Add(titles);

        var themeLabel = ThemedText("Theme", p => p.HeaderLabel, 12, wrap: false);
        themeLabel.Margin = new Thickness(0, 0, 8, 0);
        _themeBox = MakeCombo(["System", "Light", "Dark"], "Colour theme. System follows the operating system (light or dark).", () => OnThemeChanged());
        _themeBox.Width = 116;
        _themeBox.MinWidth = 0;
        _themeBox.VerticalAlignment = VerticalAlignment.Center;
        var themePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        themePanel.Children.Add(themeLabel);
        themePanel.Children.Add(_themeBox);
        Grid.SetColumn(themePanel, 2);
        grid.Children.Add(themePanel);

        var header = new Border { Padding = new Thickness(18, 10), BorderThickness = new Thickness(0, 0, 0, 1), Child = grid };
        Themed(header, Border.BackgroundProperty, p => p.HeaderBg);
        Themed(header, Border.BorderBrushProperty, p => p.HeaderBorder);
        return header;
    }

    private Control BuildBody()
    {
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("468,14,*"), Margin = new Thickness(16, 14, 16, 10) };

        var left = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        var scroll = new ScrollViewer
        {
            Content = BuildSettingsSheet(),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 0),
        };
        left.Children.Add(scroll);
        var actions = BuildActionDock();
        Grid.SetRow(actions, 1);
        actions.Margin = new Thickness(0, 10, 0, 0);
        left.Children.Add(actions);
        Grid.SetColumn(left, 0);
        body.Children.Add(left);

        var right = BuildRightPanel();
        Grid.SetColumn(right, 2);
        body.Children.Add(right);
        return body;
    }

    private Control BuildSettingsSheet()
    {
        var sheet = new StackPanel();
        var onText = () => OnOptionEdited(immediate: false);
        var onDiscrete = () => OnOptionEdited(immediate: true);

        // ---- Folders ----
        sheet.Children.Add(SectionTitle("Folders", topMargin: false));

        _gameDirBox = MakeTextBox("PC install folder containing 'Stardew Valley.exe', 'Stardew Valley.dll', 'MonoGame.Framework.dll' and Content/.", onText);
        sheet.Children.Add(Field("Stardew Valley game folder",
            PathRow(_gameDirBox, MakeBrowseButton(() => _ = PickFolderAsync(_gameDirBox), "Browse for the Stardew Valley game folder")),
            "PC install folder with Stardew Valley.exe, Stardew Valley.dll and Content/."));

        _modsDirBox = MakeTextBox("Folder whose subfolders are SMAPI mods (each with a manifest.json), or a single mod folder itself. Leave empty for a build without mods. Selecting a folder scans the mods and logs a summary.", () => OnModsDirChanged());
        sheet.Children.Add(Field("Mods folder (optional)",
            PathRow(_modsDirBox, MakeBrowseButton(() => _ = PickFolderAsync(_modsDirBox), "Browse for the mods folder")),
            "Subfolders are SMAPI mods (each with manifest.json). Choosing a folder scans it and writes the result to the build log. Leave empty to skip mod baking."));

        _outputDirBox = MakeTextBox("Receives the .nsp (NSP output) or sdcard/ package, plus build-manifest.json / build-plan.json. Prefer a folder outside the repository.", onText);
        sheet.Children.Add(Field("Output folder",
            PathRow(_outputDirBox, MakeBrowseButton(() => _ = PickFolderAsync(_outputDirBox), "Browse for the output folder")),
            "Receives the .nsp or sdcard/ package, manifests and build-manifest.json. Prefer a folder outside the repo."));

        _workDirBox = MakeTextBox("Stage work directory (prepare/patch/bake/aot/link/package/nsp outputs and per-stage logs under logs/). Also caches Docker/toolchain downloads.", onText);
        sheet.Children.Add(Field("Work / cache folder",
            PathRow(_workDirBox, MakeBrowseButton(() => _ = PickFolderAsync(_workDirBox), "Browse for the work/cache folder")),
            "Stage outputs and logs (logs/). Reused between builds unless 'Fresh prepare' is checked; keep it outside the repo."));

        sheet.Children.Add(Divider());

        // ---- Output ----
        sheet.Children.Add(SectionTitle("Output"));
        _outputKindBox = MakeCombo(["Single-file NSP (install from the home menu)", "SD package (NRO + sdcard/ layout)"],
            "Single-file NSP: installable from the Switch home menu (needs prod.keys, title metadata and Content). SD package: NRO + sdcard/ layout.", onDiscrete);
        sheet.Children.Add(Field("Output type", _outputKindBox));
        _nspHintText = Hint(string.Empty);
        _nspHintText.Margin = new Thickness(0, 4, 0, 0);
        sheet.Children.Add(_nspHintText);

        _versionBox = MakeTextBox("Recorded in stage manifests, the output file name and the NACP version (NSP).", onText);
        sheet.Children.Add(Field("Version string", _versionBox, "Recorded in stage manifests, the output file name and NACP (NSP). Defaults to 1.00."));

        sheet.Children.Add(Divider());

        // ---- Build profile ----
        sheet.Children.Add(SectionTitle("Build profile"));
        _aotModeBox = MakeCombo(["Fast (standard Mono AOT, shorter build)", "Optimized (LLVM AOT + generic dedup, longer build)"],
            "Fast = standard Mono AOT (aot stage takes minutes). Optimized = LLVM AOT + Mono generic-instance dedup: much longer AOT stage, smaller and faster code.", onDiscrete);
        sheet.Children.Add(Field("AOT mode", _aotModeBox,
            "Fast = default stage_aot.sh flags. Optimized passes --aot-mode optimized (stage_aot.sh --llvm --aot-dedup): the aot stage takes much longer. The Release SDK image bundles LLVM 19."));

        _jsonSavesCheck = MakeCheck("Fast JSON saves (--json-saves)",
            "Generate SaveSerialization.dll and enable the GamePatcher json-saves pass: the main save is written/read as SJ01 + zlib typed JSON. Legacy XML saves still load.", onDiscrete);
        sheet.Children.Add(CheckField(_jsonSavesCheck,
            "Generates SaveSerialization.dll before patch; the main save becomes typed JSON (SJ01 + zlib). Legacy XML saves still load; SaveGameInfo stays XML. On by default."));

        sheet.Children.Add(Divider());

        // ---- Mods ----
        sheet.Children.Add(SectionTitle("Mods"));
        _modsHintText = Hint(string.Empty);
        sheet.Children.Add(_modsHintText);
        _modsControls = new StackPanel();
        _modAotBox = MakeCombo(["Full (all mod assemblies: --full-aot-inputs)", "Minimal (trimmed set: --minimal-aot-inputs)"],
            "How mod assemblies are passed to the AOT stage. Full passes --full-aot-inputs (all mod assemblies, default); Minimal passes --minimal-aot-inputs (trimmed set).", onDiscrete);
        _modsControls.Children.Add(Field("Mod AOT inputs", _modAotBox,
            "Full passes --full-aot-inputs (default); Minimal passes --minimal-aot-inputs. Only used when a Mods folder is selected."));
        sheet.Children.Add(_modsControls);

        sheet.Children.Add(Divider());

        // ---- Build options ----
        sheet.Children.Add(SectionTitle("Build options"));
        _contentReadersCheck = MakeCheck("Generate ContentReaders.dll automatically",
            "Generate ContentReaders.dll from the game folder before patch (faster content loading). Unchecked passes --no-content-readers.", onDiscrete);
        sheet.Children.Add(CheckField(_contentReadersCheck,
            "Generates ContentReaders.dll from the game folder before patch (faster content loading). Unchecked passes --no-content-readers."));

        _freshCheck = MakeCheck("Fresh prepare: re-run stage_prepare.sh with --clean",
            "Ignore an existing prepare.json and re-run the prepare stage from scratch (--fresh).", onDiscrete);
        sheet.Children.Add(CheckField(_freshCheck,
            "Ignore an existing prepare.json and re-run the prepare stage from scratch (--fresh)."));

        _lz4XnbCheck = MakeCheck("Transcode XNB LZX \u2192 LZ4 (--lz4-xnb)",
            "Offline-transcode LZX-compressed XNB content to raw LZ4 at package/NSP time (stage_package.sh / stage_nsp.sh). Faster asset decoding on the Switch, larger NSP. Off by default.", onDiscrete);
        sheet.Children.Add(CheckField(_lz4XnbCheck,
            "Opt-in: rewrites LZX XNB payloads as raw LZ4 during package/NSP staging (faster asset decoding, larger NSP). Off by default."));

        _perfLoggingCheck = MakeCheck("Performance logging (--perf-logging)",
            "Enable stage_patch performance diagnostics: --fps-profile (1 Hz fps-profile/fps-profile-max lines in the launcher log) and --save-timing (save/load marks). Off by default: these lines bloat the hardware log.", onDiscrete);
        sheet.Children.Add(CheckField(_perfLoggingCheck,
            "Off by default: enables --fps-profile (1 Hz frame-profile lines) and --save-timing (load/save marks) in the launcher log. Unchecked passes --no-perf-logging."));

        _dockerBox = MakeCombo(["Auto (Docker unless Linux has devkitPro + mono-nx)", "Force Docker (--docker)", "Disable Docker (--no-docker)"],
            "Auto uses Docker on Windows/macOS and on Linux unless both devkitPro and the mono-nx SDK are installed; Force adds --docker; Disable adds --no-docker and uses the host bash + devkitPro toolchain.", onDiscrete);
        sheet.Children.Add(Field("Docker (aot / link / nsp stages)", _dockerBox,
            "Auto = Docker on Windows/macOS and on Linux without a complete native devkitPro + mono-nx toolchain. Disable needs host bash + devkitPro (and an LLVM-enabled SDK for Optimized AOT)."));

        _contentRootBox = MakeTextBox("Passed as --content-root when the CLI advertises it. Empty = CLI default (NSP builds default to romfs:/Content).", onText);
        sheet.Children.Add(Field("Content root (optional, e.g. romfs:/Content)", _contentRootBox,
            "Used only when the installed CLI advertises --content-root. NSP builds already default to romfs:/Content; plain NRO/SD builds omit it unless set."));

        sheet.Children.Add(Divider());

        // ---- NSP metadata ----
        sheet.Children.Add(SectionTitle("NSP metadata"));
        _keysFileBox = MakeTextBox("Path to your own prod.keys (keep it outside the repository). Only the path is remembered; contents are never shown, logged, copied or stored.", onText);
        _browseKeysButton = MakeBrowseButton(() => _ = PickFileAsync(_keysFileBox, "Select your prod.keys (never copied into the repo)",
            [new FilePickerFileType("Keys file") { Patterns = ["prod.keys", "*.keys"] }, FilePickerFileTypes.All]), "Browse for prod.keys");
        sheet.Children.Add(Field("prod.keys", PathRow(_keysFileBox, _browseKeysButton),
            "Your own prod.keys (outside the repo). Only the path is stored; contents are never shown, logged or copied."));

        _titleIdBox = MakeTextBox("Homebrew title ID range 0100000000000000-01ffffffffffffff. Default 0100535444570000.", onText);
        sheet.Children.Add(Field("Title ID (16 hex digits)", _titleIdBox, "Homebrew range 0100000000000000-01ffffffffffffff; default 0100535444570000."));

        _titleNameBox = MakeTextBox("NACP title name shown on the home menu for NSP builds.", onText);
        sheet.Children.Add(Field("Title name", _titleNameBox, "Shown on the home menu for NSP builds. The author is fixed to DreadLord025 and written by the CLI automatically."));

        _iconPathBox = MakeTextBox("256x256 JPEG icon for the NSP. Empty = repo scripts/nsp/icon-256.jpg.", onText);
        _browseIconButton = MakeBrowseButton(() => _ = PickFileAsync(_iconPathBox, "Select a 256x256 JPEG icon",
            [new FilePickerFileType("JPEG image") { Patterns = ["*.jpg", "*.jpeg"] }, FilePickerFileTypes.All]), "Browse for a 256x256 JPEG icon");
        sheet.Children.Add(Field("Icon (256x256 JPEG)", PathRow(_iconPathBox, _browseIconButton),
            "Default: repo scripts/nsp/icon-256.jpg. Used for NSP builds only."));

        _btnAdvanced = MakeButton("Show advanced options \u25b8", ToggleAdvanced, "Show or hide the advanced overrides.");
        _btnAdvanced.HorizontalAlignment = HorizontalAlignment.Left;
        _btnAdvanced.Margin = new Thickness(0, 14, 0, 0);
        sheet.Children.Add(_btnAdvanced);

        _advancedPanel = new StackPanel { IsVisible = false };
        _advancedPanel.Children.Add(Divider());
        _advancedPanel.Children.Add(SectionTitle("Advanced", topMargin: false));

        _inputsDirBox = MakeTextBox("Folder with mgruntime/, turbo/ and vulkan-headers/ mounted as /inputs for the link stage.", onText);
        _advancedPanel.Children.Add(Field("Link inputs folder (--inputs-dir, optional)",
            PathRow(_inputsDirBox, MakeBrowseButton(() => _ = PickFolderAsync(_inputsDirBox), "Browse for the link inputs folder")),
            "Folder with mgruntime/, turbo/ and vulkan-headers/ mounted as /inputs for the link stage."));

        _dockerImageBox = MakeTextBox("Toolchain image for Docker-wrapped aot/link/nsp stages. Empty field keeps the CLI default (Release SDK image with LLVM 19).", onText);
        _advancedPanel.Children.Add(Field("Docker image (--docker-image)", _dockerImageBox,
            "Default: stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 (.NET 10 LTS Release mono-nx SDK + LLVM 19; required for Optimized AOT unless LLVM is installed elsewhere). Leave empty to use the CLI default."));

        _cliDllBox = MakeTextBox("Absolute or repo-relative path to stardewmapi-nx.dll (or the bundled CLI binary). Empty = auto-discover.", onText);
        _advancedPanel.Children.Add(Field("CLI DLL override (optional)",
            PathRow(_cliDllBox, MakeBrowseButton(() => _ = PickFileAsync(_cliDllBox, "Select stardewmapi-nx.dll or the bundled CLI binary",
                [new FilePickerFileType("CLI") { Patterns = ["stardewmapi-nx.dll", "stardewmapi-nx", "stardewmapi-nx.exe"] }, FilePickerFileTypes.All]), "Browse for the CLI")),
            "Empty = auto-discover src/StardewMAPI.Nx.Cli/bin/{Release,Debug}/net11.0/stardewmapi-nx.dll or the bundled bin/stardewmapi-nx. Absolute or repo-relative."));

        _repoRootBox = MakeTextBox("Folder containing StardewMAPI-nx.sln. Empty = auto-detect from STARDEWMAPI_NX_ROOT, the app folder or the current directory.", onText);
        _advancedPanel.Children.Add(Field("Repository root override (optional)",
            PathRow(_repoRootBox, MakeBrowseButton(() => _ = PickFolderAsync(_repoRootBox), "Browse for the repository root")),
            "Empty = auto-detect (STARDEWMAPI_NX_ROOT, app folder, current directory)."));
        sheet.Children.Add(_advancedPanel);

        sheet.Margin = new Thickness(2, 2, 2, 6);
        var card = Card(sheet, padH: 16, padV: 14);
        return card;
    }

    private Control BuildActionDock()
    {
        var panel = new StackPanel();

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,1.35*") };
        _btnPreflight = MakeButton("Run preflight", () => _ = RunManualPreflightAsync(),
            "Checks host tools (missing ones are downloaded and configured automatically), repo + stage scripts, CLI capabilities, Docker image, game/mods folders, keys, icon, output folders, and the selected build options.", 13);
        _btnPreflight.Height = 36;
        _btnBuild = MakeButton("Build", () => _ = OnBuildClickedAsync(),
            "Run stardewmapi-nx build with the current settings. Missing host tools are provisioned automatically and output streams live on the right.", 13);
        _btnBuild.Height = 36;
        _btnBuild.Classes.Add("accent");
        Grid.SetColumn(_btnPreflight, 0);
        Grid.SetColumn(_btnBuild, 2);
        top.Children.Add(_btnPreflight);
        top.Children.Add(_btnBuild);
        panel.Children.Add(top);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,8,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            Margin = new Thickness(0, 8, 0, 0),
        };
        _btnCancel = MakeButton("Cancel build", OnCancelClicked, "Stop the build, remove its containers and kill its whole process tree.", 12);
        _btnOpenOutput = MakeButton("Open output folder", () => OpenDirectory(CurrentOutputPath(), "output folder"), "Open the output folder in the system file manager.", 12);
        _btnOpenLogs = MakeButton("Open stage logs", () => OpenDirectory(GetLogsDirectory(), "stage logs folder"), "Open <work folder>/logs with the per-stage build logs.", 12);
        _btnCopyOutput = MakeButton("Copy output path", () => _ = CopyOutputPathAsync(), "Copy the output folder path to the clipboard.", 12);
        _btnCancel.IsEnabled = false;
        _btnOpenOutput.IsEnabled = false;
        _btnOpenLogs.IsEnabled = false;
        _btnCopyOutput.IsEnabled = false;
        _btnOpenLogs.Margin = new Thickness(0, 6, 0, 0);
        _btnCopyOutput.Margin = new Thickness(0, 6, 0, 0);
        Grid.SetRow(_btnCancel, 0);
        Grid.SetColumn(_btnCancel, 0);
        Grid.SetRow(_btnOpenOutput, 0);
        Grid.SetColumn(_btnOpenOutput, 2);
        Grid.SetRow(_btnOpenLogs, 1);
        Grid.SetColumn(_btnOpenLogs, 0);
        Grid.SetRow(_btnCopyOutput, 1);
        Grid.SetColumn(_btnCopyOutput, 2);
        grid.Children.Add(_btnCancel);
        grid.Children.Add(_btnOpenOutput);
        grid.Children.Add(_btnOpenLogs);
        grid.Children.Add(_btnCopyOutput);
        panel.Children.Add(grid);

        return Card(panel, padH: 14, padV: 12);
    }

    private Control BuildRightPanel()
    {
        var grid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,1.25*,Auto,Auto,1.8*"),
        };

        // Inline error banner (rejected builds/validation) + capability notices
        var noticeStack = new StackPanel();
        _buildErrorText = ThemedText(string.Empty, p => p.Text, 12);
        _buildErrorBorder = new Border
        {
            Child = _buildErrorText,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8),
            Margin = new Thickness(0, 0, 0, 10),
            IsVisible = false,
        };
        Themed(_buildErrorBorder, Border.BackgroundProperty, p => p.FailTint);
        Themed(_buildErrorBorder, Border.BorderBrushProperty, p => p.FailBadgeBg);
        noticeStack.Children.Add(_buildErrorBorder);
        _capabilityNoticeText = ThemedText(string.Empty, p => p.NoticeText, 12);
        _capabilityNoticeBorder = new Border
        {
            Child = _capabilityNoticeText,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8),
            Margin = new Thickness(0, 0, 0, 10),
            IsVisible = false,
        };
        Themed(_capabilityNoticeBorder, Border.BackgroundProperty, p => p.NoticeBg);
        Themed(_capabilityNoticeBorder, Border.BorderBrushProperty, p => p.NoticeBorder);
        noticeStack.Children.Add(_capabilityNoticeBorder);
        Grid.SetRow(noticeStack, 0);
        grid.Children.Add(noticeStack);

        // Preflight header
        var preflightHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(2, 0, 2, 6) };
        preflightHeader.Children.Add(SectionTitle("Preflight", topMargin: false));
        _preflightSummaryText = ThemedText("Not run yet.", p => p.Muted, 11, wrap: false);
        _preflightSummaryText.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(_preflightSummaryText, 1);
        preflightHeader.Children.Add(_preflightSummaryText);
        Grid.SetRow(preflightHeader, 1);
        grid.Children.Add(preflightHeader);

        // Preflight list
        _preflightStack = new StackPanel { Spacing = 2 };
        var preflightScroll = new ScrollViewer
        {
            Content = _preflightStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(4),
        };
        var preflightCard = Card(preflightScroll, padH: 4, padV: 4);
        preflightCard.Margin = new Thickness(0, 0, 0, 12);
        preflightCard.MinHeight = 120;
        Grid.SetRow(preflightCard, 2);
        grid.Children.Add(preflightCard);

        // Stage chips
        var stageSection = new StackPanel { Margin = new Thickness(2, 0, 2, 10) };
        stageSection.Children.Add(SectionTitle("Stage progress", topMargin: false));
        _stagePanel = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        stageSection.Children.Add(_stagePanel);
        _buildNoteText = ThemedText(string.Empty, p => p.NoticeText, 11);
        _buildNoteText.Margin = new Thickness(0, 0, 0, 4);
        _buildNoteText.IsVisible = false;
        stageSection.Children.Add(_buildNoteText);
        Grid.SetRow(stageSection, 3);
        grid.Children.Add(stageSection);

        // Log header
        var logHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(2, 0, 2, 6) };
        logHeader.Children.Add(SectionTitle("Build log", topMargin: false));
        var logTools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var logCaption = ThemedText("live output of stardewmapi-nx build", p => p.Subtle, 11, wrap: false);
        logCaption.Margin = new Thickness(0, 0, 6, 0);
        logTools.Children.Add(logCaption);
        _btnClearLog = MakeLogToolButton("Clear", "Clear the build log view.", OnClearLogClicked);
        _btnCopyLog = MakeLogToolButton("Copy log", "Copy all log lines currently shown to the clipboard.", () => _ = CopyLogAsync());
        _btnSaveLog = MakeLogToolButton("Save log...", "Save the build log to a .log file.", () => _ = SaveLogAsync());
        logTools.Children.Add(_btnClearLog);
        logTools.Children.Add(_btnCopyLog);
        logTools.Children.Add(_btnSaveLog);
        Grid.SetColumn(logTools, 1);
        logHeader.Children.Add(logTools);
        Grid.SetRow(logHeader, 4);
        grid.Children.Add(logHeader);

        // Log panel
        _logStack = new StackPanel();
        _logScroll = new ScrollViewer
        {
            Content = _logStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(12, 10),
        };
        _logPlaceholder = ThemedText("Build output appears here. Run preflight or press Build to start.", p => p.LogPlaceholder, 12);
        _logPlaceholder.FontFamily = MonoFont;
        _logPlaceholder.Margin = new Thickness(14, 12);
        _logPlaceholder.IsHitTestVisible = false;
        _logPlaceholder.VerticalAlignment = VerticalAlignment.Top;
        _logPlaceholder.HorizontalAlignment = HorizontalAlignment.Left;
        var logGrid = new Grid();
        logGrid.Children.Add(_logScroll);
        logGrid.Children.Add(_logPlaceholder);
        var logBorder = new Border
        {
            Child = logGrid,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            MinHeight = 170,
        };
        Themed(logBorder, Border.BackgroundProperty, p => p.LogBg);
        Themed(logBorder, Border.BorderBrushProperty, p => p.LogBorder);
        Grid.SetRow(logBorder, 5);
        grid.Children.Add(logBorder);

        return grid;
    }

    private static readonly FontFamily MonoFont = new("Cascadia Mono,Consolas,Menlo,DejaVu Sans Mono,Liberation Mono,monospace");

    private Button MakeLogToolButton(string content, string tooltip, Action onClick)
    {
        var button = MakeButton(content, onClick, tooltip, 11);
        button.Padding = new Thickness(8, 3);
        button.Margin = new Thickness(4, 0, 0, 0);
        button.MinHeight = 0;
        return button;
    }

    private Control BuildStatusBar()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        _busyBar = new ProgressBar
        {
            Width = 120,
            Height = 5,
            IsIndeterminate = true,
            IsVisible = false,
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Tooltip(_busyBar, "A build or provisioning step is running.");
        Grid.SetColumn(_busyBar, 0);
        grid.Children.Add(_busyBar);

        _statusText = ThemedText("Ready.", p => p.Text, 12, wrap: false);
        _statusText.TextTrimming = TextTrimming.CharacterEllipsis;
        _statusText.HorizontalAlignment = HorizontalAlignment.Stretch;
        Tooltip(_statusText, "Status");
        Grid.SetColumn(_statusText, 1);
        grid.Children.Add(_statusText);

        var bar = new Border { Child = grid, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 7) };
        Themed(bar, Border.BackgroundProperty, p => p.StatusBg);
        Themed(bar, Border.BorderBrushProperty, p => p.StatusBorder);
        return bar;
    }

    private void ToggleAdvanced()
    {
        var show = !_advancedPanel.IsVisible;
        _advancedPanel.IsVisible = show;
        _btnAdvanced.Content = show ? "Hide advanced options \u25be" : "Show advanced options \u25b8";
    }
}
