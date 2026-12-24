using StardewModdingAPI;

namespace Duplicate.Ns
{
    public interface IApi
    {
        int Add(int a, int b);
    }
}

namespace FixtureDuplicateB
{
    public sealed class ModEntry : Mod
    {
        public override void Entry(IModHelper helper)
        {
            Duplicate.Ns.IApi? api = helper.ModRegistry.GetApi<Duplicate.Ns.IApi>("fixture.duplicate.provider");
            _ = api;
        }
    }
}
