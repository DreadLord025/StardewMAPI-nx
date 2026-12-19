using FixtureTarget;
using HarmonyLib;

namespace FixtureMod;

// Supported __state: high-priority prefix writes 100, lower-priority ref prefix overwrites
// with value + 1 (last prefix wins), a value __state prefix reads it, postfix receives it.
[HarmonyPatch(typeof(Probe), nameof(Probe.StateTarget))]
public static class StateHighPriorityPrefix
{
    [HarmonyPriority(600)]
    [HarmonyPrefix]
    public static void Prefix(out int __state)
    {
        __state = 100;
    }
}

[HarmonyPatch(typeof(Probe), nameof(Probe.StateTarget))]
public static class StateLowPriorityPrefix
{
    [HarmonyPriority(300)]
    [HarmonyPrefix]
    public static void Prefix(int value, ref int __state)
    {
        __state = value + 1;
    }
}

[HarmonyPatch(typeof(Probe), nameof(Probe.StateTarget))]
public static class StateReadPrefix
{
    [HarmonyPriority(200)]
    [HarmonyPrefix]
    public static void Prefix(int __state)
    {
        Observed = __state;
    }

    public static int Observed { get; set; }
}

[HarmonyPatch(typeof(Probe), nameof(Probe.StateTarget))]
public static class StatePostfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result, int __state)
    {
        __result += __state;
    }
}

// Supported __state: bool prefix returns false after setting state; postfix still runs with it.
[HarmonyPatch(typeof(Probe), nameof(Probe.StateSkipTarget))]
public static class StateSkipPrefix
{
    [HarmonyPrefix]
    public static bool Prefix(int value, out int __state)
    {
        __state = value + 100;
        return false;
    }
}

[HarmonyPatch(typeof(Probe), nameof(Probe.StateSkipTarget))]
public static class StateSkipPostfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result, int __state)
    {
        __result = __state;
    }
}

// Unsupported: postfix __state type (string) is incompatible with the prefix __state type (int).
[HarmonyPatch(typeof(Probe), nameof(Probe.MismatchTarget))]
public static class StateMismatchPrefix
{
    [HarmonyPrefix]
    public static void Prefix(out int __state)
    {
        __state = 1;
    }
}

[HarmonyPatch(typeof(Probe), nameof(Probe.MismatchTarget))]
public static class StateMismatchPostfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result, string __state)
    {
        __result += __state.Length;
    }
}

// Unsupported: __exception is only available to finalizers.
[HarmonyPatch(typeof(Probe), nameof(Probe.MismatchTarget))]
public static class ExceptionInPrefix
{
    [HarmonyPrefix]
    public static void Prefix(Exception __exception)
    {
        _ = __exception;
    }
}

// Unsupported: finalizer return type must be void or System.Exception.
[HarmonyPatch(typeof(Probe), nameof(Probe.MismatchTarget))]
public static class InvalidFinalizerReturn
{
    [HarmonyFinalizer]
    public static int Finalizer() => 0;
}

// Supported ref/out binding: a ref patch parameter bound to a by-value target argument.
[HarmonyPatch(typeof(Probe), nameof(Probe.RefArgTarget))]
public static class RefArgPrefix
{
    [HarmonyPrefix]
    public static void Prefix(ref int value)
    {
        value += 1;
    }
}

// Supported ref binding: target itself takes a byref parameter; the patch receives the same byref.
[HarmonyPatch(typeof(Probe), nameof(Probe.RefParamTarget))]
public static class RefParamPrefix
{
    [HarmonyPrefix]
    public static void Prefix(ref int value)
    {
        value += 1;
    }
}

// Supported: multiple [HarmonyPatch] attributes merge (type on one, method name on another).
[HarmonyPatch(typeof(Probe))]
[HarmonyPatch(nameof(Probe.MultipleAttributeTarget))]
public static class MultipleAttributePostfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result)
    {
        __result += 10;
    }
}

// Supported finalizer: Exception-returning finalizer returns null -> swallows the exception.
[HarmonyPatch(typeof(Probe), nameof(Probe.FinalizerThrow))]
public static class FinalizerSwallowPatch
{
    [HarmonyFinalizer]
    public static Exception? Finalizer(Exception? __exception)
    {
        _ = __exception;
        return null;
    }
}

// Supported finalizer: returns a replacement exception.
[HarmonyPatch(typeof(Probe), nameof(Probe.FinalizerReplace))]
public static class FinalizerReplacePatch
{
    [HarmonyFinalizer]
    public static Exception? Finalizer(Exception? __exception) =>
        new InvalidOperationException("replaced:" + __exception?.Message);
}

// Supported finalizer: void finalizer swallows the exception.
[HarmonyPatch(typeof(Probe), nameof(Probe.FinalizerVoid))]
public static class FinalizerVoidPatch
{
    [HarmonyFinalizer]
    public static void Finalizer(Exception __exception)
    {
        _ = __exception;
    }
}

// Supported: finalizer receives __state written by a prefix.
[HarmonyPatch(typeof(Probe), nameof(Probe.FinalizerStateTarget))]
public static class FinalizerStatePrefix
{
    [HarmonyPrefix]
    public static void Prefix(int value, out int __state)
    {
        __state = value * 3;
    }
}

[HarmonyPatch(typeof(Probe), nameof(Probe.FinalizerStateTarget))]
public static class FinalizerStatePatch
{
    [HarmonyFinalizer]
    public static Exception? Finalizer(Exception? __exception, int __state) =>
        new InvalidOperationException($"state={__state};{__exception?.Message}");
}

// Supported: finalizer runs on the normal path too and can update ref __result;
// postfixes run before the finalizer.
[HarmonyPatch(typeof(Probe), nameof(Probe.FinalizerSuccess))]
public static class FinalizerSuccessPostfix
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result)
    {
        __result += 1;
    }
}

[HarmonyPatch(typeof(Probe), nameof(Probe.FinalizerSuccess))]
public static class FinalizerSuccessPatch
{
    [HarmonyFinalizer]
    public static Exception? Finalizer(Exception? __exception, ref int __result)
    {
        if (__exception is not null)
        {
            return __exception;
        }

        __result += 100;
        return null;
    }
}

// Supported: finalizer returning __exception rethrows the original exception.
[HarmonyPatch(typeof(Probe), nameof(Probe.FinalizerPassthrough))]
public static class FinalizerPassthroughPatch
{
    [HarmonyFinalizer]
    public static Exception? Finalizer(Exception? __exception) => __exception;
}

// Supported: ref Exception __exception replacement in a void finalizer.
[HarmonyPatch(typeof(Probe), nameof(Probe.FinalizerRefExceptionTarget))]
public static class FinalizerRefExceptionPatch
{
    [HarmonyFinalizer]
    public static void Finalizer(ref Exception? __exception)
    {
        if (__exception is not null)
        {
            __exception = new InvalidOperationException("refreplaced:" + __exception.Message);
        }
    }
}

// Supported: finalizers chain in priority order, each seeing the previous exception.
[HarmonyPatch(typeof(Probe), nameof(Probe.FinalizerChainTarget))]
public static class FinalizerChainHighPriority
{
    [HarmonyPriority(600)]
    [HarmonyFinalizer]
    public static Exception? Finalizer(Exception? __exception) =>
        new InvalidOperationException("A:" + __exception?.Message);
}

[HarmonyPatch(typeof(Probe), nameof(Probe.FinalizerChainTarget))]
public static class FinalizerChainLowPriority
{
    [HarmonyPriority(300)]
    [HarmonyFinalizer]
    public static Exception? Finalizer(Exception? __exception) =>
        new InvalidOperationException("B:" + __exception?.Message);
}

// Supported: finalizer wrapping a method with multiple return points and branches.
[HarmonyPatch(typeof(Probe), nameof(Probe.FinalizerOnBranchTarget))]
public static class FinalizerOnBranchPatch
{
    [HarmonyFinalizer]
    public static Exception? Finalizer(Exception? __exception, ref int __result)
    {
        if (__exception is not null)
        {
            return __exception;
        }

        __result += 100;
        return null;
    }
}

// Unsupported: targets with existing exception handlers are rejected.
[HarmonyPatch(typeof(Probe), nameof(Probe.EhTarget))]
public static class EhTargetFinalizer
{
    [HarmonyFinalizer]
    public static void Finalizer()
    {
    }
}
