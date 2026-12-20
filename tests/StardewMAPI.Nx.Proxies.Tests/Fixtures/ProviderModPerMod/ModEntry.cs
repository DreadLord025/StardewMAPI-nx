using StardewModdingAPI;

namespace FixtureProviderModPerMod;

/// <summary>A public API interface exposed per consumer via GetApi(IModInfo).</summary>
public interface IPerModApi
{
    string GetName();
}

internal sealed class PerModApi : IPerModApi
{
    public string GetName() => "per-mod";
}

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
    }

    public override object? GetApi(IModInfo mod) => new PerModApi();
}
