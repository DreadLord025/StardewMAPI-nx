using Avalonia.Media;
using StardewMAPI.Nx.Gui.Core;

namespace StardewMAPI.Nx.Gui.Avalonia;

/// <summary>Brush set for one effective (light or dark) theme.</summary>
internal sealed record Palette(
    string Name,
    IBrush WindowBg,
    IBrush CardBg,
    IBrush CardBorder,
    IBrush Text,
    IBrush Muted,
    IBrush Subtle,
    IBrush Divider,
    IBrush HeaderBg,
    IBrush HeaderBorder,
    IBrush HeaderTitle,
    IBrush HeaderSubtitle,
    IBrush HeaderLabel,
    IBrush Accent,
    IBrush AccentText,
    IBrush LogBg,
    IBrush LogBorder,
    IBrush LogText,
    IBrush LogSuccess,
    IBrush LogWarn,
    IBrush LogError,
    IBrush LogPlaceholder,
    IBrush OkBadgeBg,
    IBrush WarnBadgeBg,
    IBrush FailBadgeBg,
    IBrush SkipBadgeBg,
    IBrush BadgeText,
    IBrush FailTint,
    IBrush WarnTint,
    IBrush FixText,
    IBrush NoticeBg,
    IBrush NoticeBorder,
    IBrush NoticeText,
    IBrush StatusBg,
    IBrush StatusBorder,
    IBrush IconBg,
    IBrush IconBorder,
    IBrush StagePendingBg,
    IBrush StagePendingBorder,
    IBrush StagePendingFg,
    IBrush StageRunningBg,
    IBrush StageRunningBorder,
    IBrush StageRunningFg,
    IBrush StageDoneBg,
    IBrush StageDoneBorder,
    IBrush StageDoneFg,
    IBrush StageFailedBg,
    IBrush StageFailedBorder,
    IBrush StageFailedFg,
    IBrush StageSkippedBg,
    IBrush StageSkippedBorder,
    IBrush StageSkippedFg,
    IBrush StageCancelledBg,
    IBrush StageCancelledBorder,
    IBrush StageCancelledFg)
{
    public IBrush LogColor(LogLineKind kind) => kind switch
    {
        LogLineKind.Success => LogSuccess,
        LogLineKind.Warning => LogWarn,
        LogLineKind.Error => LogError,
        _ => LogText,
    };

    public IBrush BadgeBg(CheckStatus status) => status switch
    {
        CheckStatus.Ok => OkBadgeBg,
        CheckStatus.Warn => WarnBadgeBg,
        CheckStatus.Fail => FailBadgeBg,
        _ => SkipBadgeBg,
    };

    public IBrush RowTint(CheckStatus status) => status switch
    {
        CheckStatus.Fail => FailTint,
        CheckStatus.Warn => WarnTint,
        _ => Brushes.Transparent,
    };

    public (IBrush Bg, IBrush Border, IBrush Fg) Stage(StageStatus status) => status switch
    {
        StageStatus.Running => (StageRunningBg, StageRunningBorder, StageRunningFg),
        StageStatus.Completed => (StageDoneBg, StageDoneBorder, StageDoneFg),
        StageStatus.Failed => (StageFailedBg, StageFailedBorder, StageFailedFg),
        StageStatus.Skipped => (StageSkippedBg, StageSkippedBorder, StageSkippedFg),
        StageStatus.Cancelled => (StageCancelledBg, StageCancelledBorder, StageCancelledFg),
        _ => (StagePendingBg, StagePendingBorder, StagePendingFg),
    };

    public static Palette For(bool dark) => dark ? Dark : Light;

    /// <summary>Effective theme using the shared <see cref="ThemeSupport"/> switch for explicit choices.</summary>
    public static bool IsDark(AppTheme theme, bool systemIsDark) => theme switch
    {
        AppTheme.Dark => ThemeSupport.IsDark(AppTheme.Dark, true),
        AppTheme.Light => ThemeSupport.IsDark(AppTheme.Light, false),
        _ => systemIsDark,
    };

    private static IBrush B(string hex) => new SolidColorBrush(Color.Parse(hex));

    private static Palette From(string name, string[] c) => new(
        name,
        B(c[0]), B(c[1]), B(c[2]), B(c[3]), B(c[4]), B(c[5]), B(c[6]),
        B(c[7]), B(c[8]), B(c[9]), B(c[10]), B(c[11]), B(c[12]), B(c[13]),
        B(c[14]), B(c[15]), B(c[16]), B(c[17]), B(c[18]), B(c[19]), B(c[20]),
        B(c[21]), B(c[22]), B(c[23]), B(c[24]), B(c[25]), B(c[26]), B(c[27]), B(c[28]),
        B(c[29]), B(c[30]), B(c[31]), B(c[32]), B(c[33]), B(c[34]), B(c[35]),
        B(c[36]), B(c[37]), B(c[38]), B(c[39]), B(c[40]), B(c[41]), B(c[42]), B(c[43]), B(c[44]),
        B(c[45]), B(c[46]), B(c[47]), B(c[48]), B(c[49]), B(c[50]), B(c[51]), B(c[52]), B(c[53]));

    private static readonly Palette Light = From("Light",
    [
        "#F4F1E8", "#FBF9F2", "#DDD5C2", "#22201B", "#5E594E", "#857E70", "#E3DCCB",
        "#23402F", "#1B3325", "#F7F2E4", "#C7D6C9", "#D9E3D9", "#2F6B4A", "#FFFFFF",
        "#1B211D", "#2C3A31", "#DCE5DC", "#9BD8A8", "#F0C674", "#F28B82", "#7E8F82",
        "#2E7D4F", "#C98A16", "#C0392B", "#7A847C", "#FFFFFF", "#FBE9E7", "#FDF3DC", "#8A5A12",
        "#FFF6DC", "#E8C878", "#6B4E12", "#ECE7DA", "#D8D0BE", "#2B4C3B", "#41654F",
        "#EFEADF", "#D5CDBB", "#5A5548", "#E3EEF9", "#8FB6DD", "#1F4E79", "#E2F2E6", "#8CC59D", "#1E5A33",
        "#FBE5E2", "#E3998F", "#8E2418", "#EEEDE9", "#D2CFC7", "#7B776E", "#F6E7F1", "#D5A5C5", "#7A3360",
    ]);

    private static readonly Palette Dark = From("Dark",
    [
        "#171A18", "#202521", "#333B35", "#E6E9E4", "#A7AFA6", "#7F887F", "#2E3630",
        "#16271D", "#0F1B14", "#F1F5EE", "#A9BCAE", "#C3D2C6", "#4FA474", "#08130D",
        "#0F1310", "#27302A", "#D6E0D7", "#8FD6A0", "#EBC46D", "#F08A80", "#66756A",
        "#2F7D50", "#A97412", "#B3392C", "#616B63", "#FFFFFF", "#3A211E", "#3A2F18", "#E8C27A",
        "#332B15", "#6B5A2A", "#EAD9A6", "#121512", "#2A312B", "#2B4C3B", "#41654F",
        "#242A25", "#363E38", "#A5AEA5", "#1C2C3B", "#3C6A94", "#9CC6EC", "#1B2F22", "#3C7D53", "#9AD8AE",
        "#36201D", "#8F4338", "#F0A198", "#222622", "#343934", "#8B938B", "#2F1F2B", "#7C4A6C", "#DEA8CE",
    ]);
}
