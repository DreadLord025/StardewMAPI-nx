using FixtureAuditTarget;
using HarmonyLib;

namespace FixtureAuditMod;

[HarmonyPatch(typeof(Widget), nameof(Widget.Get))]
internal static class InstanceInterfacePrefix
{
    [HarmonyPrefix]
    public static void Prefix(IWidget __instance)
    {
        _ = __instance.Value;
    }
}

[HarmonyPatch(typeof(Widget), nameof(Widget.Run))]
public static class ResultInterfacePostfix
{
    [HarmonyPostfix]
    public static void Postfix(IResult __result)
    {
        _ = __result;
    }
}

[HarmonyPatch(typeof(Derived), "Foo", new[] { typeof(int) })]
public static class InheritedOverloadPrefix
{
    [HarmonyPrefix]
    public static void Prefix()
    {
    }
}

[HarmonyPatch(typeof(Derived), nameof(Derived.Baz))]
internal static class RefBasePrefix
{
    [HarmonyPrefix]
    public static void Prefix(ref Base __instance)
    {
        _ = __instance;
    }
}

[HarmonyPatch(typeof(Widget), nameof(Widget.Get))]
public static class UnsupportedArgumentPrefix
{
    [HarmonyPrefix]
    public static void Prefix(object __resultRef)
    {
        _ = __resultRef;
    }
}

[HarmonyPatch(typeof(Widget), nameof(Widget.Get))]
public static class GenericPrefix
{
    [HarmonyPrefix]
    public static void Prefix<T>()
    {
    }
}

[HarmonyPatch(typeof(Widget), nameof(Widget.Get), MethodType.Enumerator)]
public static class EnumeratorMethodTypePrefix
{
    [HarmonyPrefix]
    public static void Prefix()
    {
    }
}

[HarmonyPatch(typeof(VoidFinalizerTarget), nameof(VoidFinalizerTarget.Thrower))]
public static class PlainVoidFinalizer
{
    [HarmonyFinalizer]
    public static void Finalizer()
    {
    }
}

[HarmonyPatch(typeof(MultiCtor), MethodType.Constructor)]
public static class MultiCtorPrefix
{
    [HarmonyPrefix]
    public static void Prefix()
    {
    }
}

[HarmonyPatch(typeof(OneParamCtor), MethodType.Constructor)]
public static class OneParamCtorPrefix
{
    [HarmonyPrefix]
    public static void Prefix()
    {
    }
}

[HarmonyPatch(typeof(Overloaded), "Bar")]
public static class OverloadedBarPrefix
{
    [HarmonyPrefix]
    public static void Prefix()
    {
    }
}

[HarmonyPatch(typeof(Derived), nameof(Derived.Baz))]
public static class SharedStatePatch
{
    [HarmonyPrefix]
    public static void Prefix(int __state)
    {
        _ = __state;
    }

    [HarmonyPostfix]
    public static void Postfix(int __state)
    {
        _ = __state;
    }
}


