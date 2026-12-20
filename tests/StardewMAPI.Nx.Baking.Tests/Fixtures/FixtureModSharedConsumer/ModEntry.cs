using FixtureContracts;
using StardewModdingAPI;

namespace FixtureSharedConsumer;

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        ISharedContractApi? api = helper.ModRegistry.GetApi<ISharedContractApi>("fixture.shared");
        _ = api;
    }
}
