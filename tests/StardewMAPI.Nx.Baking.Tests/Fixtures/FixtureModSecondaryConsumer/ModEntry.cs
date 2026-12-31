using FixtureSecondaryShared;
using StardewModdingAPI;

namespace FixtureSecondaryConsumer;

/// <summary>API interface whose member list uses a type from a secondary (lib/) assembly of the same mod.</summary>
public interface ISecondaryApi
{
    SharedPayload GetPayload();
}

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        ISecondaryApi? api = helper.ModRegistry.GetApi<ISecondaryApi>("fixture.secondary");
        _ = api;
    }
}
