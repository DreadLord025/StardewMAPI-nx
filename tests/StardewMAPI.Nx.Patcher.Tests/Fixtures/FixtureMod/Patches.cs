using System.Collections.Generic;
using FixtureTarget;
using HarmonyLib;

namespace FixtureMod;

// Supported: static bool prefix with __instance, original args by name and ref __result.
[HarmonyPatch(typeof(Calculator), nameof(Calculator.Add))]
[HarmonyPatchCategory("fixture-category")]
public static class AddPrefixPatch
{
    [HarmonyPrefix]
    public static bool Prefix(Calculator __instance, int a, int b, ref int __result)
    {
        if (__instance is not null && a == 0 && b == 0)
        {
            __result = -1;
            return false;
        }

        return true;
    }
}

// Supported: static void postfix with __instance, injected private field, ref __result and original args.
[HarmonyPatch(typeof(Calculator), nameof(Calculator.Add))]
public static class AddPostfixPatch
{
    [HarmonyPriority(500)]
    [HarmonyPostfix]
    public static void Postfix(Calculator __instance, int ___offset, ref int __result, int a, int b)
    {
        _ = __instance;
        _ = a;
        _ = b;
        __result += ___offset;
    }
}

// Supported: static target, positional arguments __0/__1 and ref __result.
[HarmonyPatch(typeof(Calculator), nameof(Calculator.Multiply))]
public static class MultiplyPostfixPatch
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result, int __0, int __1)
    {
        __result += __0 + __1;
    }
}

// Supported: target method overload selected by parameter types.
[HarmonyPatch(typeof(Calculator), nameof(Calculator.Compute), new[] { typeof(int), typeof(int), typeof(int) })]
public static class ComputeThreePostfixPatch
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result, int __0, int __1, int __2)
    {
        __result += __0 + __1 + __2;
    }
}

// Supported: postfix on a method with two return instructions.
[HarmonyPatch(typeof(Calculator), nameof(Calculator.AddWithBranch))]
public static class BranchPostfixPatch
{
    [HarmonyPostfix]
    public static void Postfix(int __0, int __1)
    {
        _ = __0 + __1;
    }
}

// Supported: void prefix targeting by TypeName + method name strings.
[HarmonyPatch("FixtureTarget.Calculator", "Reset")]
internal static class ResetPrefixPatch
{
    [HarmonyPrefix]
    private static void Prefix()
    {
    }
}

// Supported: single-string [HarmonyPatch(string)] is a method name in Harmony; merged with the
// class-level declaring type it targets Calculator.Subtract.
[HarmonyPatch(typeof(Calculator))]
public static class TypeNameOnlyPrefixPatch
{
    [HarmonyPatch("Subtract")]
    [HarmonyPrefix]
    public static void Subtract(int a)
    {
        _ = a;
    }
}

// Supported: priority ordering test (two postfixes on the same target).
[HarmonyPatch(typeof(Calculator), nameof(Calculator.Ordered))]
public static class OrderedHighPriorityPostfix
{
    [HarmonyPriority(600)]
    [HarmonyPostfix]
    public static void Postfix(ref int __result)
    {
        __result += 1;
    }
}

[HarmonyPatch(typeof(Calculator), nameof(Calculator.Ordered))]
public static class OrderedLowPriorityPostfix
{
    [HarmonyPriority(100)]
    [HarmonyPostfix]
    public static void Postfix(ref int __result)
    {
        __result *= 2;
    }
}

// Supported: MethodType.Getter resolves the property getter rather than a method named "Total".
[HarmonyPatch(typeof(Calculator), nameof(Calculator.Total), MethodType.Getter)]
public static class TotalGetterPostfixPatch
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result)
    {
        __result += 1;
    }
}

// Supported: method-level [HarmonyPatch] metadata with no class-level annotation.
public static class MethodLevelPatch
{
    [HarmonyPatch(typeof(Calculator), nameof(Calculator.MethodLevelTarget))]
    [HarmonyPrefix]
    public static void Prefix(int value)
    {
        _ = value;
    }
}

// Supported: postfix on a void target method (no __result, no result local).
[HarmonyPatch(typeof(Calculator), nameof(Calculator.Notify))]
public static class NotifyPostfixPatch
{
    [HarmonyPostfix]
    public static void Postfix(int __0)
    {
        _ = __0;
    }
}

// Unsupported: transpilers are not applied by the prototype.
[HarmonyPatch(typeof(Calculator), nameof(Calculator.Subtract))]
internal static class SubtractTranspilerPatch
{
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => instructions;
}

// Unsupported: finalizers are not applied by the prototype.
[HarmonyPatch(typeof(Calculator), nameof(Calculator.Negate))]
internal static class NegateFinalizerPatch
{
    [HarmonyFinalizer]
    private static void Finalizer()
    {
    }
}

// Unsupported: instance patch methods are not applied by the prototype.
[HarmonyPatch(typeof(Calculator), nameof(Calculator.Negate))]
internal sealed class NegateInstancePrefixPatch
{
    [HarmonyPrefix]
    private void Prefix()
    {
    }
}

// Unsupported: __state is outside the supported parameter subset.
[HarmonyPatch(typeof(Calculator), nameof(Calculator.Negate))]
internal static class NegateStatePrefixPatch
{
    [HarmonyPrefix]
    private static void Prefix(int __state)
    {
        _ = __state;
    }
}

// Unsupported: missing private field injection target.
[HarmonyPatch(typeof(Calculator), nameof(Calculator.Negate))]
internal static class NegateMissingFieldPrefixPatch
{
    [HarmonyPrefix]
    private static void Prefix(int ___doesNotExist)
    {
        _ = ___doesNotExist;
    }
}

// Skipped: target method does not exist.
[HarmonyPatch(typeof(Calculator), "NoSuchMethod")]
internal static class MissingMethodPrefixPatch
{
    [HarmonyPrefix]
    private static void Prefix()
    {
    }
}

// Skipped: target type does not exist.
[HarmonyPatch("FixtureTarget.NoSuchType", "Anything")]
internal static class MissingTypePrefixPatch
{
    [HarmonyPrefix]
    private static void Prefix()
    {
    }
}

// Skipped: target assembly does not exist.
[HarmonyPatch("Some.Ghost.Type, GhostAssembly", "Method")]
internal static class MissingAssemblyPrefixPatch
{
    [HarmonyPrefix]
    private static void Prefix()
    {
    }
}

// Dynamic Harmony API calls (detected by the scanner, never applied offline).
internal static class DynamicPatchCalls
{
    public static void ApplyDynamic(Harmony harmony)
    {
        var target = AccessTools.Method(typeof(Calculator), nameof(Calculator.Untouched));
        harmony.Patch(target);
        harmony.PatchAll(typeof(DynamicPatchCalls).Assembly);
        harmony.UnpatchAll("fixture.mod");
    }
}
