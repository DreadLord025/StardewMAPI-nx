using HarmonyLib;
using SwitchSMAPI.Framework;

namespace CleanModFixture;

public sealed class CleanModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        _ = helper;
    }
}

internal static class GameStub
{
    internal static void Update()
    {
    }
}

[HarmonyPatch(typeof(GameStub), nameof(GameStub.Update))]
internal static class CleanPatch
{
    [HarmonyPrefix]
    private static void Prefix()
    {
    }
}
