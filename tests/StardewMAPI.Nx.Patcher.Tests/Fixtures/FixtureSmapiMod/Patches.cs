using FixtureSmapiTarget.Framework.ContentManagers;
using HarmonyLib;

namespace FixtureSmapiMod;

/// <summary>Mod patch targeting the SMAPI assembly itself (the StardewUI ModContentManager patch shape).</summary>
[HarmonyPatch(typeof(ModContentManager), nameof(ModContentManager.HandleUnknownFileType))]
public static class HandleUnknownFileTypePatch
{
    [HarmonyPostfix]
    public static void Postfix(ref string __result)
    {
        __result += "+patched";
    }
}
