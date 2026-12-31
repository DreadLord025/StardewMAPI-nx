using System.Reflection;
using HarmonyLib;

namespace AuditHarmonyFixture;

public static class Target
{
    public static void Run()
    {
    }

    public static void Other()
    {
    }
}

[HarmonyPatch("AuditHarmonyFixture.Target, AuditHarmonyFixture", "Run")]
public static class TwoStringPatch
{
    [HarmonyPrefix]
    public static void Prefix()
    {
    }
}

[HarmonyPatch]
public static class TargetMethodsPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Target), nameof(Target.Run))!;
        yield return typeof(Target).GetMethod(nameof(Target.Other))!;
    }

    [HarmonyPrefix]
    public static void Prefix()
    {
    }
}

[HarmonyPatch]
public static class TargetMethodPatch
{
    private static MethodBase TargetMethod()
    {
        return AccessTools.Method(typeof(Target), nameof(Target.Other))!;
    }

    [HarmonyPostfix]
    public static void Postfix()
    {
    }
}

[HarmonyPatch(typeof(Target), nameof(Target.Run), MethodType.Enumerator)]
public static class EnumeratorPatch
{
    [HarmonyPrefix]
    public static void Prefix()
    {
    }
}
