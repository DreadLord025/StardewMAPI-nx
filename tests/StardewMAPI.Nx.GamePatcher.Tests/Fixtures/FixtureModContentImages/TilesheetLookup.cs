namespace StardewMAPI.Nx.ModContent;

/// <summary>Stub mirror of the compiled tilesheet-probe switch helper used by the smapi-lazy-tilesheet-probe fixture.</summary>
public static class TilesheetLookup
{
    public const string EnvVar = "STARDEWMAPI_SMAPI_LAZY_TILESHEETS";

    public static bool LazyExistsEnabled()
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
}
