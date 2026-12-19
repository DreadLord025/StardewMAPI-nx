using StardewModdingAPI;

namespace FixtureModPrivateCtor;

public sealed class ModEntry : Mod
{
    private ModEntry()
    {
    }

    public static ModEntry Create() => new();

    public override void Entry(IModHelper helper)
    {
    }
}
