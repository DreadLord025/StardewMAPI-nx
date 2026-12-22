namespace StardewMAPI.Nx.Gui.Core;

/// <summary>
/// Pure trigger logic for the GUI's automatic preflight refresh: a refresh is needed whenever the
/// <see cref="PreflightRequest"/> snapshot derived from the current form settings differs from the
/// snapshot whose report is currently displayed (or when there is no report yet / a manual rerun is forced).
/// </summary>
public static class PreflightRefresh
{
    /// <summary>Snapshot of the form settings as the preflight checker sees them (trimmed/defaulted values).</summary>
    public static PreflightRequest Snapshot(GuiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return PreflightRequest.FromSettings(settings);
    }

    /// <summary>True when any preflight-relevant input differs between the two settings snapshots.</summary>
    public static bool HasRelevantChanges(GuiSettings previous, GuiSettings current)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        return !Snapshot(previous).Equals(Snapshot(current));
    }

    /// <summary>
    /// True when the report for <paramref name="current"/> is stale or missing. <paramref name="force"/>
    /// requests a rerun even when the inputs match the last applied report (manual "Run Preflight").
    /// </summary>
    public static bool ShouldRefresh(PreflightRequest? lastApplied, PreflightRequest current, bool force = false)
    {
        ArgumentNullException.ThrowIfNull(current);
        return force || lastApplied is null || !lastApplied.Equals(current);
    }
}
