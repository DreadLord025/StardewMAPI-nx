using StardewModdingAPI;

namespace SharedMod;

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        Monitor.Log("DupB entry", LogLevel.Debug);
    }
}
