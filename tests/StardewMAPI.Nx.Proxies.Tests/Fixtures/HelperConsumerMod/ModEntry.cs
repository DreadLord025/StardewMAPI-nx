using SpaceShared;
using StardewModdingAPI;

namespace FixtureHelperConsumer;

public interface IConsumerApi
{
    int Ping();
}

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        IConsumerApi? api = helper.GetApi<IConsumerApi>("consumer.target");
        _ = api;
    }
}
