using System.Reflection;
using HarmonyLib;
using SwitchSMAPI.Framework;

namespace DynamicHarmonyFixture;

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        _ = helper;
        var harmony = new Harmony("DynamicFixture.Owner");
        harmony.Patch(
            AccessTools.Method(typeof(GameStub), nameof(GameStub.Target))!,
            prefix: new HarmonyMethod(typeof(DynamicPatch), nameof(DynamicPatch.Prefix)));

        harmony.Patch(
            AccessTools.Method(typeof(GameStub), Environment.GetEnvironmentVariable("DYN_TARGET") ?? "Target")!,
            postfix: new HarmonyMethod(typeof(DynamicPatch), nameof(DynamicPatch.Prefix)));

        harmony.Patch(
            AccessTools.Method(typeof(GameStub), nameof(GameStub.Target))!,
            transpiler: new HarmonyMethod(typeof(DynamicPatch), nameof(DynamicPatch.Transpiler)));
    }
}

internal static class GameStub
{
    internal static void Target()
    {
    }
}

internal static class DynamicPatch
{
    public static void Prefix()
    {
    }

    public static IEnumerable<object> Transpiler(IEnumerable<object> instructions) => instructions;
}
