using GateContracts;
using StardewModdingAPI;

namespace GenericApiFixture;

public abstract class BaseIntegration<TApi>
    where TApi : class
{
    private readonly IModHelper _helper;

    protected BaseIntegration(IModHelper helper)
    {
        _helper = helper;
    }

    public TApi? GetValidatedApi() => _helper.ModRegistry.GetApi<TApi>("Gate.ContractsMod");
}

public sealed class ExternalIntegration : BaseIntegration<IExternalGateApi>
{
    public ExternalIntegration(IModHelper helper)
        : base(helper)
    {
    }
}

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        _ = new ExternalIntegration(helper);
    }
}
