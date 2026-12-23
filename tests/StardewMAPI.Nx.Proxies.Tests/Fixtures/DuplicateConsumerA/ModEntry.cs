using StardewModdingAPI;

namespace Duplicate
{
    /// <summary>A base interface copy embedded in both duplicate consumer assemblies.</summary>
    public interface IBase
    {
        string Name { get; }
    }

    /// <summary>A duplicated interface full name (identical to DuplicateConsumerB's copy, minus the extra member).</summary>
    public interface IApi : IBase
    {
        int Add(int a, int b);
    }
}

namespace DuplicateConsumerA
{
    public sealed class ModEntry : Mod
    {
        public override void Entry(IModHelper helper)
        {
            Duplicate.IApi? api = helper.ModRegistry.GetApi<Duplicate.IApi>("fixture.duplicate");
            _ = api;
        }
    }
}
