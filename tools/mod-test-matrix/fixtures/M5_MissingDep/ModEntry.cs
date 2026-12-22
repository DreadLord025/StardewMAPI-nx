using StardewModdingAPI;

namespace Matrix.MissingDep;

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        Monitor.Log("M5 missing dependency mod entry", LogLevel.Debug);
    }
}
