using GateContracts;
using HarmonyLib;
using System.Runtime.InteropServices;
using StardewModdingAPI;

namespace GateFailFixture;

internal interface IHiddenApi
{
    void Hidden();
}

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        _ = helper.ModRegistry.GetApi<IExternalGateApi>("Gate.ContractsMod");
        _ = helper.ModRegistry.GetApi<IHiddenApi>("Gate.HiddenMod");

        dynamic value = "text";
        _ = value.Length;
        _ = SkiaTest();
        _ = AccessTools.FieldRefAccess("field");
        _ = helper.ModContent.Load<Texture2D>("assets/photo.jpg");
        _ = helper.ModContent.Load<Texture2D>("assets/anim.webp");
    }

    [DllImport("libSkiaSharp")]
    private static extern IntPtr SkiaTest();
}

internal static class GameStub
{
    internal static void Update()
    {
    }

    internal static void Other(int value)
    {
        _ = value;
    }
}

[HarmonyPatch(typeof(GameStub), nameof(GameStub.Update))]
internal static class BadPatch
{
    [HarmonyTranspiler]
    private static IEnumerable<object> Transpile()
    {
        return [];
    }

    [HarmonyPrefix]
    private static void PrefixWithArgs(object[] __args, object __bogus)
    {
        _ = __args;
        _ = __bogus;
    }

    [HarmonyPrefix]
    private static int BadReturn()
    {
        return 1;
    }

    [HarmonyReversePatch]
    private static void Reverse()
    {
    }

    private static void Postfix()
    {
    }
}

[HarmonyPatch(typeof(GameStub), nameof(GameStub.Other))]
internal sealed class BadInstancePatch
{
    [HarmonyPrefix]
    private static void OkPrefix()
    {
    }

    [HarmonyPostfix]
    private void InstancePostfix()
    {
    }
}
