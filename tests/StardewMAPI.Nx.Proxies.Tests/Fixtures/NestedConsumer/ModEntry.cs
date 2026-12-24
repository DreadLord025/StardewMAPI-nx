using StardewModdingAPI;

namespace FixtureNested
{
    /// <summary>A nested interface returned/out by the API; the provider returns its own different copy.</summary>
    public interface INestedResult
    {
        string Value { get; }

        int Compute(int x);
    }

    /// <summary>An API interface whose members return or write nested interface types.</summary>
    public interface INestedApi
    {
        INestedResult GetResult(string name);

        INestedResult Current { get; }

        bool TryGetResult(string name, out INestedResult result);

        IList<INestedResult> GetResultList();

        INestedResult[] GetResultArray();
    }

    public sealed class ModEntry : Mod
    {
        public override void Entry(IModHelper helper)
        {
            INestedApi? api = helper.ModRegistry.GetApi<INestedApi>("fixture.nested");
            _ = api;
        }
    }
}
