namespace StardewMAPI.Nx.Gui.Core;

/// <summary>Fitted window size/minimums/position (DIPs relative to the work-area origin).</summary>
public readonly record struct WindowFitResult(double Width, double Height, double MinWidth, double MinHeight, double Left, double Top);

/// <summary>Pure window-fitting math shared by the WPF and Avalonia builders so the window always fits small/high-DPI work areas.</summary>
public static class WindowSizing
{
    public const double MinimumUsableWidth = 640;
    public const double MinimumUsableHeight = 420;

    public static WindowFitResult Fit(
        double width,
        double height,
        double minWidth,
        double minHeight,
        double workLeft,
        double workTop,
        double workWidth,
        double workHeight,
        double margin = 24)
    {
        if (workWidth <= 0 || workHeight <= 0)
        {
            return new WindowFitResult(width, height, minWidth, minHeight, workLeft, workTop);
        }

        var availableWidth = Math.Max(0, workWidth - margin);
        var availableHeight = Math.Max(0, workHeight - margin);
        var fittedMinWidth = Math.Min(minWidth, Math.Max(MinimumUsableWidth, availableWidth));
        var fittedMinHeight = Math.Min(minHeight, Math.Max(MinimumUsableHeight, availableHeight));
        var fittedWidth = Math.Min(width, Math.Max(fittedMinWidth, availableWidth));
        var fittedHeight = Math.Min(height, Math.Max(fittedMinHeight, availableHeight));
        // Center when the window fits; otherwise pin to the work-area origin so the title bar stays reachable.
        var left = workLeft + Math.Max(0, (workWidth - fittedWidth) / 2);
        var top = workTop + Math.Max(0, (workHeight - fittedHeight) / 2);
        return new WindowFitResult(fittedWidth, fittedHeight, fittedMinWidth, fittedMinHeight, left, top);
    }
}
