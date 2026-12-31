using StardewModdingAPI;

namespace SpaceShared;

/// <summary>Non-interface type used only to make a closed self-call to the generic helper.</summary>
public sealed class SelfApiImpl
{
    public int Ping() => 0;
}

/// <summary>Calls the generic helper from the helper's own assembly (regression for the helper-cache key).</summary>
public static class SelfCaller
{
    public static SelfApiImpl? CallHelper(IModHelper helper)
        => helper.GetApi<SelfApiImpl>("self.target");
}
