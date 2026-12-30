using StardewModdingAPI;

namespace FixtureGenericOverapprox;

public sealed class Settings
{
}

public interface IGoodApi
{
    void Ping();
}

public interface IOtherApi
{
    void Pong();
}

public sealed class ApiHelper<TApi>
    where TApi : class
{
    public static TApi? Get(IModHelper helper, string id) => helper.ModRegistry.GetApi<TApi>(id);
}

public static class OverloadedHelper
{
    public static TApi? Fetch<TApi>(IModHelper helper, string id)
        where TApi : class
        => helper.ModRegistry.GetApi<TApi>(id);

    public static TApi? Fetch<TApi>(IModHelper helper, int id)
        where TApi : class
        => helper.ModRegistry.GetApi<TApi>(id.ToString(System.Globalization.CultureInfo.InvariantCulture));
}

public sealed class ModEntry : Mod
{
    public ApiHelper<Settings>? SettingsHelper { get; set; }

    public override void Entry(IModHelper helper)
    {
        _ = ApiHelper<IGoodApi>.Get(helper, "good.api");
        _ = ApiHelper<Settings>.Get(helper, "settings.api");
        _ = OverloadedHelper.Fetch<IGoodApi>(helper, "good.overload");
        _ = OverloadedHelper.Fetch<IOtherApi>(helper, 7);
        _ = SettingsHelper;
    }
}
