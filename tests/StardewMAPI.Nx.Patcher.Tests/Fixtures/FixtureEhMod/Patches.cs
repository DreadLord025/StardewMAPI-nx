using FixtureEhTarget;
using HarmonyLib;

namespace FixtureEhMod;

// Postfix on a try/catch target (return value from the catch path is also patched).
[HarmonyPatch(typeof(EhTargets), nameof(EhTargets.CatchTarget))]
public static class CatchTargetPostfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result)
    {
        __result += 1;
    }
}

// Postfix on a try/finally target (finally from a loop).
[HarmonyPatch(typeof(EhTargets), nameof(EhTargets.FinallyTarget))]
public static class FinallyTargetPostfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result)
    {
        __result += 100;
    }
}

// Postfix + finalizer on a nested try/finally inside try/catch target.
[HarmonyPatch(typeof(EhTargets), nameof(EhTargets.NestedTarget))]
public static class NestedTargetPostfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result)
    {
        __result += 1;
    }
}

[HarmonyPatch(typeof(EhTargets), nameof(EhTargets.NestedTarget))]
public static class NestedTargetFinalizer
{
    [HarmonyFinalizer]
    public static void Finalizer()
    {
    }
}

// Bool prefix + postfix: the prefix skip path must still run the postfix inside the EH-aware epilogue.
[HarmonyPatch(typeof(EhTargets), nameof(EhTargets.BranchInTryTarget))]
public static class BranchInTryPrefix
{
    [HarmonyPrefix]
    public static bool Prefix(int value, ref int __result)
    {
        if (value == 100)
        {
            __result = 999;
            return false;
        }

        return true;
    }
}

[HarmonyPatch(typeof(EhTargets), nameof(EhTargets.BranchInTryTarget))]
public static class BranchInTryPostfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result)
    {
        __result += 1;
    }
}

// Void prefix + postfix on a target with a loop inside try/finally.
[HarmonyPatch(typeof(EhTargets), nameof(EhTargets.LoopInTryTarget))]
public static class LoopInTryPrefix
{
    [HarmonyPrefix]
    public static void Prefix()
    {
        PrefixCalls++;
    }

    public static int PrefixCalls { get; set; }
}

[HarmonyPatch(typeof(EhTargets), nameof(EhTargets.LoopInTryTarget))]
public static class LoopInTryPostfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result)
    {
        __result += 1000;
    }
}

// Postfix on a target with two sequential try/finally clauses.
[HarmonyPatch(typeof(EhTargets), nameof(EhTargets.PlainTwoTryTarget))]
public static class PlainTwoTryPostfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result)
    {
        __result += 100;
    }
}

// Finalizer returning a replacement exception on a target whose original exception escapes through finally.
[HarmonyPatch(typeof(EhTargets), nameof(EhTargets.ThrowTarget))]
public static class ThrowTargetFinalizer
{
    [HarmonyFinalizer]
    public static Exception? Finalizer(Exception? __exception)
        => __exception is null ? null : new InvalidOperationException("wrapped:" + __exception.Message);
}

// Postfix on a target with an exception filter clause.
[HarmonyPatch(typeof(EhTargets), nameof(EhTargets.FilterTarget))]
public static class FilterTargetPostfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result)
    {
        __result += 1;
    }
}

// Bool prefix + postfix + void (swallowing) finalizer on one try/finally target.
[HarmonyPatch(typeof(EhTargets), nameof(EhTargets.ComboTarget))]
public static class ComboPrefix
{
    [HarmonyPrefix]
    public static bool Prefix(int v, ref int __result)
    {
        if (v == 100)
        {
            __result = 7;
            return false;
        }

        return true;
    }
}

[HarmonyPatch(typeof(EhTargets), nameof(EhTargets.ComboTarget))]
public static class ComboPostfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result)
    {
        __result += 1;
    }
}

[HarmonyPatch(typeof(EhTargets), nameof(EhTargets.ComboTarget))]
public static class ComboFinalizer
{
    [HarmonyFinalizer]
    public static void Finalizer()
    {
        FinalizerCalls++;
    }

    public static int FinalizerCalls { get; set; }
}
