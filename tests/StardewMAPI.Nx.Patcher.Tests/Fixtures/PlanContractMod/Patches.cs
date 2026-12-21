using System;
using System.Collections.Generic;
using ContractTarget;
using HarmonyLib;

namespace PlanContractMod;

// Applied prefix + postfix (plus a string-form prefix) on a nested target type:
// reflection formats the target type as "ContractTarget.Outer+Inner".
[HarmonyPatch(typeof(Outer.Inner), nameof(Outer.Inner.NestedAdd))]
public static class NestedPrefixPatch
{
    [HarmonyPrefix]
    public static void Prefix(int a) => _ = a;
}

[HarmonyPatch(typeof(Outer.Inner), nameof(Outer.Inner.NestedAdd))]
public static class NestedPostfixPatch
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result) => __result += 1;
}

// Applied prefix on the same nested target declared with a reflection-style '+' type name string.
[HarmonyPatch("ContractTarget.Outer+Inner", "NestedAdd")]
public static class NestedStringPrefixPatch
{
    [HarmonyPrefix]
    public static void Prefix()
    {
    }
}

// Applied finalizer on a top-level target type.
[HarmonyPatch(typeof(Outer), nameof(Outer.OuterAdd))]
public static class OuterFinalizerPatch
{
    [HarmonyFinalizer]
    public static void Finalizer(Exception? __exception) => _ = __exception;
}

// Applied prefix on a doubly nested target type: reflection "ContractTarget.Outer+Deep+Deeper".
[HarmonyPatch(typeof(Outer.Deep.Deeper), nameof(Outer.Deep.Deeper.DeepValue))]
public static class DeepPrefixPatch
{
    [HarmonyPrefix]
    public static void Prefix(int value) => _ = value;
}

// Applied prefix declared on a nested patch type: reflection patch method uses '+' in the declaring type.
public static class PatchContainer
{
    [HarmonyPatch(typeof(Outer), nameof(Outer.OuterAdd))]
    public static class NestedPrefixPatchInNestedType
    {
        [HarmonyPrefix]
        public static void Prefix()
        {
        }
    }
}

// Applied prefix on a nested target type selected by an explicit argumentTypes list: the nested
// parameter type must be canonicalized too ("ContractTarget.Outer+Inner").
[HarmonyPatch(typeof(Outer), "TakesInner", new[] { typeof(Outer.Inner) })]
public static class TakesInnerPrefixPatch
{
    [HarmonyPrefix]
    public static void Prefix()
    {
    }
}

// Unsupported: transpilers are not applied by the offline patcher.
[HarmonyPatch(typeof(Outer), nameof(Outer.OuterAdd))]
public static class OuterTranspilerPatch
{
    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => instructions;
}

// Skipped: target method does not exist.
[HarmonyPatch(typeof(Outer), "NoSuchMethod")]
public static class MissingTargetPrefixPatch
{
    [HarmonyPrefix]
    public static void Prefix()
    {
    }
}
