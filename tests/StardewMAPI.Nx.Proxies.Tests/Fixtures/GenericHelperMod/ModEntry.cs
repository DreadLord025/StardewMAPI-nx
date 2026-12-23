using FixtureContracts;
using StardewModdingAPI;

namespace FixtureGenericHelperMod;

public abstract class BaseIntegration<TApi>
    where TApi : class
{
    private readonly IModHelper _helper;

    protected BaseIntegration(IModHelper helper)
    {
        _helper = helper;
    }

    public TApi? GetValidatedApi() => _helper.ModRegistry.GetApi<TApi>("fixture.shared");
}

public sealed class SharedIntegration : BaseIntegration<ISharedContractApi>
{
    public SharedIntegration(IModHelper helper)
        : base(helper)
    {
    }
}

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        _ = new SharedIntegration(helper);
    }
}
