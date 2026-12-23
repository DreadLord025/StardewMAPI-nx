using System.Collections.Generic;
using System.Reflection;
using FixtureTarget;
using HarmonyLib;

namespace FixtureM4Mod;

/// <summary>Patch methods referenced from dynamic Harmony.Patch call sites (no [HarmonyPatch] attributes).</summary>
public static class DynamicPatches
{
    public static bool ComputePrefix(int a, int b, ref int __result)
    {
        if (a < 0)
        {
            __result = -100;
            return false;
        }

        return true;
    }

    public static void ComputePostfix(ref int __result)
    {
        __result += 10;
    }

    public static Exception? ComputeFinalizer(Exception? __exception) =>
        __exception is null ? null : new InvalidOperationException("wrapped:" + __exception.Message);

    public static bool DoublePrefix(int value, ref int __result)
    {
        __result = value * 100;
        return false;
    }

    public static void FieldPostfix(ref int __result)
    {
        __result += 1000;
    }

    public static void HelperPostfix(ref int __result)
    {
        __result += 5;
    }

    public static void MixedPrefix(ref int value)
    {
        value += 1;
    }

    public static IEnumerable<CodeInstruction> MixedTranspiler(IEnumerable<CodeInstruction> instructions) => instructions;

    public static void ProcessorPrefix(ref int value)
    {
        value += 7;
    }

    public static void PriorityPostfix(ref int __result)
    {
        __result += 2;
    }
}

/// <summary>Inline <c>Harmony.Patch(AccessTools.Method(typeof(T), nameof(T.M)), prefix: new HarmonyMethod(...))</c>.</summary>
public static class DirectPatcher
{
    public static void Apply()
    {
        var harmony = new Harmony("FixtureM4.Owner");
        harmony.Patch(
            AccessTools.Method(typeof(DynamicTargets), nameof(DynamicTargets.Compute)),
            prefix: new HarmonyMethod(typeof(DynamicPatches), nameof(DynamicPatches.ComputePrefix)),
            postfix: new HarmonyMethod(typeof(DynamicPatches), nameof(DynamicPatches.ComputePostfix)));
        harmony.Patch(
            AccessTools.Method(typeof(DynamicTargets), nameof(DynamicTargets.Throw)),
            finalizer: new HarmonyMethod(typeof(DynamicPatches), nameof(DynamicPatches.ComputeFinalizer)));
    }
}

/// <summary>Locals: target and HarmonyMethod stored in local variables; explicit priority/before/after; stfld mutation.</summary>
public static class LocalVarPatcher
{
    public static void Apply(Harmony harmony)
    {
        var target = AccessTools.Method(typeof(DynamicTargets), nameof(DynamicTargets.Double), new[] { typeof(int) });
        var prefix = new HarmonyMethod(
            AccessTools.Method(typeof(DynamicPatches), nameof(DynamicPatches.DoublePrefix)),
            250,
            new[] { "FixtureM4.Before" },
            new[] { "FixtureM4.After" },
            null);
        harmony.Patch(target, prefix: prefix);

        var priorityPostfix = new HarmonyMethod(typeof(DynamicPatches), nameof(DynamicPatches.PriorityPostfix));
        priorityPostfix.priority = 350;
        priorityPostfix.before = new[] { "FixtureM4.PriorityBefore" };
        harmony.Patch(
            AccessTools.Method(typeof(DynamicTargets), nameof(DynamicTargets.PriorityTarget)),
            postfix: priorityPostfix);
    }
}

/// <summary>Targets stored in static readonly fields initialized in the static constructor (direct AccessTools and helper).</summary>
public static class StaticFieldPatcher
{
    private static readonly MethodInfo FieldTargetMethod =
        AccessTools.Method(typeof(DynamicTargets), nameof(DynamicTargets.FieldTarget));

    private static readonly MethodInfo HelperTargetMethod =
        RequireMethod<DynamicTargets>(nameof(DynamicTargets.HelperTarget));

    private static MethodInfo RequireMethod<T>(string name) =>
        AccessTools.Method(typeof(T), name) ?? throw new MissingMethodException(typeof(T).FullName, name);

    public static void Apply(Harmony harmony)
    {
        harmony.Patch(FieldTargetMethod, postfix: new HarmonyMethod(typeof(DynamicPatches), nameof(DynamicPatches.FieldPostfix)));
        harmony.Patch(HelperTargetMethod, postfix: new HarmonyMethod(typeof(DynamicPatches), nameof(DynamicPatches.HelperPostfix)));
    }
}

/// <summary>Simple <c>Harmony.CreateProcessor(target).AddPrefix(...).Patch()</c> chain.</summary>
public static class ProcessorPatcher
{
    public static void Apply(Harmony harmony)
    {
        var processor = harmony.CreateProcessor(AccessTools.Method(typeof(DynamicTargets), nameof(DynamicTargets.ProcessorTarget)));
        processor.AddPrefix(new HarmonyMethod(typeof(DynamicPatches), nameof(DynamicPatches.ProcessorPrefix)));
        processor.Patch();
    }
}

/// <summary>A dynamic patch with a prefix and a transpiler: the prefix applies, the transpiler entry stays unsupported.</summary>
public static class MixedPatcher
{
    public static void Apply(Harmony harmony)
    {
        harmony.Patch(
            AccessTools.Method(typeof(DynamicTargets), nameof(DynamicTargets.MixedTarget)),
            prefix: new HarmonyMethod(typeof(DynamicPatches), nameof(DynamicPatches.MixedPrefix)),
            transpiler: new HarmonyMethod(typeof(DynamicPatches), nameof(DynamicPatches.MixedTranspiler)));
    }
}

/// <summary>Unresolvable patterns: loop over runtime types, runtime string arguments and merged branches stay unsupported.</summary>
public static class UnresolvedPatcher
{
    public static void Apply(Harmony harmony)
    {
        foreach (var type in typeof(UnresolvedPatcher).Assembly.GetTypes())
        {
            var target = AccessTools.Method(type, "Whatever");
            harmony.Patch(target, postfix: new HarmonyMethod(typeof(DynamicPatches), nameof(DynamicPatches.HelperPostfix)));
        }

        var runtimeTargetName = Environment.GetEnvironmentVariable("M4_TARGET_NAME") ?? nameof(DynamicTargets.Compute);
        harmony.Patch(
            AccessTools.Method(typeof(DynamicTargets), runtimeTargetName),
            postfix: new HarmonyMethod(typeof(DynamicPatches), nameof(DynamicPatches.HelperPostfix)));

        var runtimeMethodName = Environment.GetEnvironmentVariable("M4_PATCH_NAME") ?? nameof(DynamicPatches.HelperPostfix);
        harmony.Patch(
            AccessTools.Method(typeof(DynamicTargets), nameof(DynamicTargets.HelperTarget)),
            postfix: new HarmonyMethod(typeof(DynamicPatches), runtimeMethodName));

        MethodInfo chosen;
        if (Environment.TickCount > 0)
        {
            chosen = AccessTools.Method(typeof(DynamicTargets), nameof(DynamicTargets.Compute));
        }
        else
        {
            chosen = AccessTools.Method(typeof(DynamicTargets), nameof(DynamicTargets.Double));
        }

        harmony.Patch(chosen, postfix: new HarmonyMethod(typeof(DynamicPatches), nameof(DynamicPatches.HelperPostfix)));
    }
}
