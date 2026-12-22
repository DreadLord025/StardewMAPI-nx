using System;
using HarmonyLib;
using MatrixGame;

namespace MatrixHarmony;

// Prefix writes __state + mutates a private field through ___bonus; postfix reads __state, __instance
// (through __result only here), positional __0 and ref __result.
[HarmonyPatch(typeof(FarmProbe), nameof(FarmProbe.Score))]
public static class ScorePatch
{
    [HarmonyPrefix]
    public static void Prefix(FarmProbe __instance, ref int ___bonus, int baseValue, out int __state)
    {
        __state = baseValue * 10;
        ___bonus += 1;
    }

    [HarmonyPostfix]
    public static void Postfix(FarmProbe __instance, int __state, int __0, ref int __result)
    {
        _ = __instance;
        __result += __state + __0;
    }
}

// Bool prefix returning false skips the original; postfix still runs with __state and writes __result.
[HarmonyPatch(typeof(FarmProbe), nameof(FarmProbe.Skipped))]
public static class SkippedPatch
{
    [HarmonyPrefix]
    public static bool Prefix(int value, out int __state)
    {
        __state = value + 100;
        return false;
    }

    [HarmonyPostfix]
    public static void Postfix(ref int __result, int __state)
    {
        __result = __state + 7;
    }
}

// ref/out binding on target parameters: prefix mutates the by-value argument and the out argument,
// postfix sees the final values and updates __result.
[HarmonyPatch(typeof(FarmProbe), nameof(FarmProbe.RefTarget))]
public static class RefTargetPatch
{
    [HarmonyPrefix]
    public static void Prefix(ref int value, out int doubled)
    {
        value += 10;
        doubled = -1;
    }

    [HarmonyPostfix]
    public static void Postfix(ref int __result, int value, ref int doubled)
    {
        __result += value + doubled;
    }
}

// Finalizer suppresses the original exception and returns a value derived from __state and ref __result.
[HarmonyPatch(typeof(FarmProbe), nameof(FarmProbe.Throwing))]
public static class ThrowingPatch
{
    [HarmonyPrefix]
    public static void Prefix(int value, out int __state)
    {
        __state = value + 1000;
    }

    [HarmonyPostfix]
    public static void Postfix(ref int __result)
    {
        __result += 5;
    }

    [HarmonyFinalizer]
    public static Exception? Finalizer(Exception? __exception, int __state, ref int __result)
    {
        if (__exception is not null)
        {
            __result = __state + 100;
            return null;
        }

        return null;
    }
}

// Multiple return points: postfix runs on every ret; finalizer passes the normal path through.
[HarmonyPatch(typeof(FarmProbe), nameof(FarmProbe.Branch))]
public static class BranchPatch
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result, int value)
    {
        _ = value;
        __result += 1;
    }

    [HarmonyFinalizer]
    public static Exception? Finalizer(Exception? __exception, ref int __result)
    {
        _ = __result;
        return __exception;
    }
}

// Nested target type (MatrixGame.Outer+Inner) exercises reflection-style '+' name canonicalization.
[HarmonyPatch(typeof(Outer.Inner), nameof(Outer.Inner.Sum))]
public static class InnerSumPatch
{
    [HarmonyPostfix]
    public static void Postfix(Outer.Inner __instance, int add, ref int __result)
    {
        __result += __instance.X + add;
    }
}
