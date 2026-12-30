using StardewModdingAPI;

namespace SpaceShared;

public static class ModExtensions
{
    public static T? GetApi<T>(this IModHelper helper, string id)
        where T : class
        => helper.ModRegistry.GetApi<T>(id);
}
