using System.Collections.Generic;
using System.Reflection;
using FixtureM1Target;
using HarmonyLib;

namespace FixtureM1Mod;

// Convention names: HarmonyLib.AttributePatch.GetPatchType accepts methods named Prefix/Postfix/
// Transpiler/Finalizer without role attributes inside a [HarmonyPatch] class. Helper is ignored.
[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.ConventionTarget))]
public static class ConventionPatch
{
    public static void Helper()
    {
    }

    public static bool Prefix(int value) => value >= 0;

    public static void Postfix(ref int __result)
    {
        __result += 5;
    }
}

[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.ConventionFinalizerTarget))]
public static class ConventionFinalizerPatch
{
    public static Exception? Finalizer(Exception? __exception) =>
        new InvalidOperationException("wrapped:" + __exception?.Message);
}

// Convention-named transpiler: recognized by the scanner, unsupported without --transpilers.
[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.MemberTarget))]
public static class ConventionTranspilerPatch
{
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => instructions;
}

// Pass-through postfix: non-void return type equal to the first parameter type; the first parameter
// receives the current result and the return value replaces it.
[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.PassThroughTarget))]
public static class PassThroughPostfixPatch
{
    [HarmonyPostfix]
    public static int Postfix(int result) => result * 10;
}

// Harmony runs every void postfix before every pass-through postfix, regardless of priority.
[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.PassThroughAndVoidTarget))]
public static class PassThroughOrderVoidPatch
{
    [HarmonyPriority(100)]
    [HarmonyPostfix]
    public static void Postfix(ref int __result)
    {
        __result += 1;
    }
}

[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.PassThroughAndVoidTarget))]
public static class PassThroughOrderPassPatch
{
    [HarmonyPriority(600)]
    [HarmonyPostfix]
    public static int Postfix(int result) => result * 10;
}

// __runOriginal: the bool prefix returning false skips the original body; the non-affecting void
// prefix and the postfix still run and observe __runOriginal == false.
[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.RunOriginalTarget))]
public static class RunOriginalPatch
{
    public static bool Observed { get; set; }

    [HarmonyPriority(600)]
    [HarmonyPrefix]
    public static bool Prefix(int value, ref int __result)
    {
        if (value < 0)
        {
            __result = 7;
            return false;
        }

        return true;
    }

    [HarmonyPriority(100)]
    [HarmonyPrefix]
    public static void Prefix2(bool __runOriginal)
    {
        Observed = __runOriginal;
    }

    [HarmonyPostfix]
    public static void Postfix(bool __runOriginal, ref int __result)
    {
        __result += __runOriginal ? 100 : 200;
    }
}

// __args: object[] snapshot at method entry; changes are written back to the argument slots after
// every patch call that declares __args.
[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.ArgsTarget))]
public static class ArgsPrefixPatch
{
    [HarmonyPrefix]
    public static void Prefix(object[] __args)
    {
        __args[0] = (int)__args[0] + 100;
    }
}

[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.ArgsTarget))]
public static class ArgsPostfixPatch
{
    [HarmonyPostfix]
    public static void Postfix(object[] __args, ref int __result)
    {
        __result += (int)__args[0];
    }
}

[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.RefArgsTarget))]
public static class RefArgsPrefixPatch
{
    [HarmonyPrefix]
    public static void Prefix(object[] __args)
    {
        __args[0] = (int)__args[0] * 2;
    }
}

// __originalMethod: ldtoken + MethodBase.GetMethodFromHandle.
[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.OriginalMethodTarget))]
public static class OriginalMethodPostfixPatch
{
    [HarmonyPostfix]
    public static void Postfix(MethodBase __originalMethod, ref int __result)
    {
        __result += __originalMethod.Name == nameof(M1Targets.OriginalMethodTarget) ? 10 : 1000;
    }
}

// [HarmonyArgument] on the parameter (by original name and by index).
[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.ArgumentTarget))]
public static class ArgumentAttributePostfixPatch
{
    [HarmonyPostfix]
    public static void Postfix(
        ref int __result,
        [HarmonyArgument("second")] string anything,
        [HarmonyArgument(0)] int byIndex)
    {
        __result += anything.Length + byIndex;
    }
}

// [HarmonyArgument(index, newName)] on the class renames original parameters by index.
[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.ArgumentNamedTarget))]
[HarmonyArgument(0, "renamedFirst")]
[HarmonyArgument(1, "renamedSecond")]
public static class ArgumentClassAttributePostfixPatch
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result, int renamedFirst, string renamedSecond)
    {
        __result += (renamedFirst * 10) + (renamedSecond.Length * 100);
    }
}

[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.OrderTarget))]
[HarmonyPriority(600)]
public static class OrderHighPostfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result) => __result = (__result * 10) + 1;
}

// Forces this 400-priority patch ahead of AFixtureM1Mod's 400-priority patch.
[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.OrderTarget))]
[HarmonyPriority(400)]
[HarmonyBefore("AFixtureM1Mod")]
public static class OrderBeforeMod2Postfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result) => __result = (__result * 10) + 2;
}

[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.OrderTarget))]
[HarmonyPriority(100)]
public static class OrderLowPostfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result) => __result = (__result * 10) + 4;
}

// __instance on a static target is null.
[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.StaticTarget))]
public static class StaticInstancePostfixPatch
{
    [HarmonyPostfix]
    public static void Postfix(M1Targets __instance, ref int __result)
    {
        __result += __instance is null ? 7 : 100;
    }
}

// By-value struct __instance (ldarg.0; ldobj T).
[HarmonyPatch(typeof(StructTarget), nameof(StructTarget.Compute))]
public static class StructByValuePostfixPatch
{
    [HarmonyPostfix]
    public static void Postfix(StructTarget __instance, ref int __result)
    {
        __result += __instance.Value * 100;
    }
}

// ref struct __instance (ldarg.0 managed pointer; mutations are visible to the target body).
[HarmonyPatch(typeof(StructTarget), nameof(StructTarget.Mutate))]
public static class StructByRefPrefixPatch
{
    [HarmonyPrefix]
    public static void Prefix(ref StructTarget __instance)
    {
        __instance.Value += 10;
    }
}

// ___N numeric field index: ___0 is the first declared field of the target type.
[HarmonyPatch(typeof(FieldIndexTarget), nameof(FieldIndexTarget.Read))]
public static class FieldIndexPostfixPatch
{
    [HarmonyPostfix]
    public static void Postfix(int ___0, ref int __result)
    {
        __result += ___0 * 10;
    }
}

// [HarmonyPatch(string)] is a method name; merged with the class-level declaring type.
[HarmonyPatch(typeof(M1Targets))]
[HarmonyPatch("StringMethodTarget")]
public static class StringMethodNamePostfixPatch
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result)
    {
        __result += 10;
    }
}
