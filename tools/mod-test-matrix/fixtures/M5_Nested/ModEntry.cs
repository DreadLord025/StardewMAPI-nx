using StardewModdingAPI;

namespace Matrix.Nested;

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        Monitor.Log("M5 nested helper host entry", LogLevel.Debug);
    }
}
