using System.Reflection;
using FixtureM1Target;
using HarmonyLib;

namespace FixtureM1Mod2;

// Owner fallback is the assembly simple name "AFixtureM1Mod" (alphabetically before "FixtureM1Mod"),
// so without the before/after attributes this patch would tie-break ahead of FixtureM1Mod's 400 patch.

[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.OrderTarget))]
[HarmonyPriority(400)]
public static class OrderTieOtherPostfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result) => __result = (__result * 10) + 3;
}

// Priority 900 would normally run first, but [HarmonyAfter("FixtureM1Mod")] must run after all patches
// owned by FixtureM1Mod (high 600, before 400, low 100).
[HarmonyPatch(typeof(M1Targets), nameof(M1Targets.OrderTarget))]
[HarmonyPriority(900)]
[HarmonyAfter("FixtureM1Mod")]
public static class OrderAfterMod1Postfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result) => __result = (__result * 10) + 5;
}
