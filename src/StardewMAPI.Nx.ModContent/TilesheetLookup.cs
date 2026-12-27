namespace StardewMAPI.Nx.ModContent;

/// <summary>
/// Runtime switch for the GamePatcher <c>smapi-lazy-tilesheet-probe</c> pass on no-JIT SMAPI's
/// <c>ModContentManager.TryGetTilesheetAssetName</c>.
/// </summary>
/// <remarks>
/// <para>
/// When a map is loaded from a mod file (Content Patcher map <c>Load</c>/<c>EditMap</c> source, custom
/// location map, ...), SMAPI's <c>ModContentManager.FixTilesheetPaths</c> resolves every tilesheet. Upstream
/// SMAPI tests whether a tilesheet that is not in the mod folder exists by <em>loading</em> the full
/// <c>Texture2D</c> through the game content manager (<c>LoadLocalized&lt;Texture2D&gt;</c>): for Content
/// Patcher tilesheets that decodes the PNG and uploads the texture, for vanilla tilesheets it decodes the
/// XNB and uploads it. On the Switch that eagerly loads every tilesheet of every modded map for maps the
/// player has not even visited yet.
/// </para>
/// <para>
/// The patched SMAPI asks the content manager whether the asset exists
/// (<c>IContentManager.DoesAssetExist&lt;Texture2D&gt;</c>: base file check + load/edit operation lookup)
/// instead, and only falls back to <c>LoadLocalized</c> when that returns false (localized-only tilesheets
/// and legacy loaders). Set <c>STARDEWMAPI_SMAPI_LAZY_TILESHEETS=0</c> (also <c>false</c>/<c>off</c>) to restore
/// the original eager <c>LoadLocalized</c> probe for an A/B run.
/// </para>
/// </remarks>
public static class TilesheetLookup
{
    private const string EnvVar = "STARDEWMAPI_SMAPI_LAZY_TILESHEETS";

    /// <summary>Whether the tilesheet existence probe should use <c>DoesAssetExist</c> instead of loading the texture.</summary>
    public static bool LazyExistsEnabled()
    {
        try
        {
            string? value = Environment.GetEnvironmentVariable(EnvVar);
            if (string.IsNullOrEmpty(value))
            {
                return true;
            }

            return !(value == "0"
                || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "off", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return true;
        }
    }
}
