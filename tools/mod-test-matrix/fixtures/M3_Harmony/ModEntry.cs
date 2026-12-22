using HarmonyLib;
using StardewModdingAPI;

namespace MatrixHarmony;

/// <summary>Attribute-patch mod entry: on Entry it calls Harmony.PatchAll() (the real-world pattern).</summary>
public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        var harmony = new Harmony(ModManifest.UniqueID);
        harmony.PatchAll();
        Monitor.Log("M3 harmony patches applied", LogLevel.Debug);
    }
}
