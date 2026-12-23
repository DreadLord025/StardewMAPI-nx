using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using StardewModdingAPI;

namespace GateWarnFixture;

public interface IGateLocalApi
{
    void Configure(string value);
}

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        _ = helper.ModRegistry.GetApi<IGateLocalApi>("Some.TargetMod");

        Expression<Func<int>> expression = () => 1;
        _ = expression.Compile();

        _ = Delegate.CreateDelegate(
            typeof(Func<int>),
            typeof(ModEntry).GetMethod(nameof(GetValue), BindingFlags.Static | BindingFlags.NonPublic)!);

        _ = typeof(List<>).MakeGenericType(typeof(int));
        _ = typeof(ModEntry).GetMethod(nameof(Generic), BindingFlags.Static | BindingFlags.NonPublic)!
            .MakeGenericMethod(typeof(int));
    }

    private static int GetValue() => 1;

    private static int Generic<T>() => 0;
}

internal class GameStub
{
    internal void Update()
    {
    }

    internal void Other(int value)
    {
        _ = value;
    }
}

[HarmonyPatch(typeof(GameStub), nameof(GameStub.Update))]
internal static class WarnPatch
{
    [HarmonyPrefix]
    private static bool Prefix()
    {
        return true;
    }

    [HarmonyPrefix]
    private static void PrefixWithSupportedArgs(GameStub __instance, ref int __result, int __state, int __0, int ___field)
    {
        _ = __instance;
        _ = __result;
        _ = __state;
        _ = __0;
        _ = ___field;
    }

    [HarmonyPostfix]
    private static void Postfix()
    {
    }
}

[HarmonyPatch(typeof(GameStub), nameof(GameStub.Other))]
internal static class WarnFinalizerPatch
{
    [HarmonyFinalizer]
    private static Exception? Finalizer(ref Exception? __exception, int __state)
    {
        _ = __exception;
        _ = __state;
        return null;
    }
}

[HarmonyPatch(typeof(GameStub), nameof(GameStub.Other))]
internal static class WarnConventionPatch
{
    // Convention-named patch methods without role attributes (supported by Harmony and the offline Patcher).
    private static void Prefix(int value)
    {
        _ = value;
    }

    // Pass-through postfix: non-void return equal to the first parameter type.
    private static int Postfix(int __result)
    {
        return __result + 1;
    }
}
