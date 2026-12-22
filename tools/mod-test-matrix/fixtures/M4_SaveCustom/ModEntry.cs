using StardewModdingAPI;
using StardewModdingAPI.Events;

namespace Matrix.SaveCustom;

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        helper.Events.GameLoop.SaveLoaded += (_, _) =>
        {
            Monitor.Log($"M4 custom location type: {typeof(MatrixCustomLocation).FullName}", LogLevel.Trace);
        };
    }
}
